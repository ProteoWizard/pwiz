/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using System.Xml.Serialization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using pwiz.Common.Collections;
using pwiz.Common.DataBinding;
using pwiz.Common.DataBinding.Internal;
using pwiz.Common.DataBinding.Layout;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.ElementLocators;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using SkylineTool;

namespace pwiz.Skyline.Model.Tools
{
    /// <summary>
    /// Handles one request from a client of <see cref="IJsonToolService"/>, with every method that needs only the
    /// open document: reports, locations, settings lists, document settings, jobs and the MCP connection. A Skyline
    /// user interface derives from it, tells it the document (<see cref="Document"/>, <see cref="DocumentFilePath"/>,
    /// <see cref="ModeUI"/>, <see cref="HasUnsavedChanges"/>), implements <see cref="IJsonToolService"/> and adds
    /// the methods that drive its windows. <see cref="JsonRpcDispatcherBase"/> creates one for each request, and
    /// several may be running at once.
    /// </summary>
    public abstract class JsonToolService
    {
        /// <summary>
        /// Maps LlmName values to Settings property names for all settings list types.
        /// Includes PersistedViews which is not a SettingsListBase but is exposed as a list type.
        /// </summary>
        private static readonly Dictionary<string, string> LlmNameMap = BuildLlmNameMap();

        /// <summary>
        /// Returns the LlmName for a settings list class, or null if the attribute is not present.
        /// </summary>
        public static string GetSettingsListName<T>()
        {
            return typeof(T).GetCustomAttribute<LlmNameAttribute>()?.Name;
        }

        private readonly JsonRpcDispatcherBase _dispatcher;
        private readonly ToolLog _log;

        /// <param name="dispatcher">The dispatcher whose connection <see cref="StartMcpConnection"/> makes known to the
        /// AI Connector</param>
        /// <param name="cancellationToken">Cancelled when nobody is waiting for the response any more</param>
        /// <param name="log">Where to write diagnostics, or null if the request did not ask for them</param>
        protected JsonToolService(JsonRpcDispatcherBase dispatcher, CancellationToken cancellationToken, ToolLog log)
        {
            _dispatcher = dispatcher;
            CancellationToken = cancellationToken;
            _log = log;
        }

        /// <summary>
        /// Cancelled when nobody is waiting for the response any more.
        /// </summary>
        protected CancellationToken CancellationToken { get; }

        // ===== What the user interface tells the server =====

        /// <summary>The open document, or null when there is none (a start page).</summary>
        protected abstract SrmDocument Document { get; }

        /// <summary>Where the open document was last saved, or null if it never was.</summary>
        protected abstract string DocumentFilePath { get; }

        /// <summary>The UI mode the user interface shows the document in.</summary>
        protected abstract SrmDocument.DOCUMENT_TYPE ModeUI { get; }

        /// <summary>Whether the document has changes that are not saved.</summary>
        protected abstract bool HasUnsavedChanges { get; }

        /// <summary>
        /// The running Skyline, which the verbs on its windows, menus, grids and undo act through.
        /// </summary>
        protected abstract ISkylineApp App { get; }

        // ===== Windows, menus, grids and undo, the same in every user interface =====

        public FormInfo[] GetOpenForms()
        {
            return App.OpenWindows.Select(window => window.GetFormInfo()).ToArray();
        }

        public ControlInfo[] GetControls(string formId) => App.GetWindow(formId).GetControls();

        public ActionResult ClickMainMenuItem(string menuPath) => App.ClickMainMenuItem(menuPath);

        public ActionResult ClickFormButton(string formId, string button) => App.GetWindow(formId).ClickButton(button);

        public ActionResult ClickControlMenuItem(string formId, string control, string menuPath) =>
            App.GetWindow(formId).ClickMenuItem(control, menuPath);

        public ActionResult SetFormValue(string formId, string controlId, string value) =>
            App.GetWindow(formId).SetValue(controlId, value);

        public string GetFormValue(string formId, string controlId) => App.GetWindow(formId).GetValue(controlId);

        public string[] GetOptions(string formId, string controlId) => App.GetWindow(formId).GetOptions(controlId);

        public string GetGridText(string formId, string gridId) => App.GetWindow(formId).GetGridText(gridId);

        public ActionResult SetCurrentCellAddress(string formId, string controlId, int column, int row) =>
            App.GetWindow(formId).SetCurrentCellAddress(controlId, column, row);

        public ActionResult SetGridText(string formId, string controlId, string text) =>
            App.GetWindow(formId).SetGridText(controlId, text);

        public ActionResult DismissWithButton(string formId, string button) => App.GetWindow(formId).DismissWithButton(button);

        public ActionResult DismissWithAcceptButton(string formId) => App.GetWindow(formId).DismissWithAcceptButton();

        public ActionResult DismissWithCancelButton(string formId) => App.GetWindow(formId).DismissWithCancelButton();

        /// <summary>The changes undo would take back, from -1 for the latest, and those redo would make again, from 1.</summary>
        public UndoRedoEntry[] GetUndoRedo()
        {
            var app = App;
            var undo = app.UndoDescriptions;
            var redo = app.RedoDescriptions;
            return undo.Select((description, i) => new UndoRedoEntry { Index = -1 - i, Description = description })
                .Concat(redo.Select((description, i) => new UndoRedoEntry { Index = 1 + i, Description = description }))
                .ToArray();
        }

        public void SetUndoRedoPosition(int index)
        {
            var app = App;
            int available = index < 0 ? app.UndoDescriptions.Count : app.RedoDescriptions.Count;
            if (Math.Abs(index) > available)
            {
                throw new ArgumentOutOfRangeException(nameof(index), LlmInstruction.Format(
                    @"{0} index {1} is out of range. Only {2} steps are available.", index < 0 ? @"Undo" : @"Redo",
                    index, available));
            }
            app.UndoRedo(index);
        }

        /// <summary>The open document, or an error that tells the caller there is none.</summary>
        protected virtual SrmDocument RequireDocument()
        {
            return Document ?? throw new InvalidOperationException(new LlmInstruction(
                @"No document is open. Open or create a document first."));
        }

        public string GetDocumentPath()
        {
            return DocumentFilePath.ToForwardSlashPath();
        }

        public string GetVersion()
        {
            return Install.Version;
        }

        public string GetProcessId()
        {
            return Process.GetCurrentProcess().Id.ToString();
        }

        public string StartMcpConnection(string alwaysAtStartup = null)
        {
            _dispatcher.WriteConnectionInfo();
            return GetMcpConnectionStatus(@"started", alwaysAtStartup);
        }

        /// <summary>
        /// Saves whether Skyline connects to AI at startup, when <paramref name="alwaysAtStartup"/> is
        /// "true" or "false", and returns the JSON the AI Connector reads.
        /// </summary>
        public static string GetMcpConnectionStatus(string status, string alwaysAtStartup)
        {
            if (bool.TryParse(alwaysAtStartup, out bool enable))
            {
                Settings.Default.EnableMcpAutoConnect = enable;
                Settings.Default.Save();
            }

            return new JObject
            {
                [nameof(JsonToolConstants.JSON.status)] = status,
                [nameof(JsonToolConstants.JSON.auto_connect)] = Settings.Default.EnableMcpAutoConnect,
                [nameof(JsonToolConstants.JSON.version)] = Install.ProgramNameAndVersion
            }.ToString(Newtonsoft.Json.Formatting.None);
        }

        public string[] GetReplicateNames()
        {
            var measuredResults = RequireDocument().Settings.MeasuredResults;
            if (measuredResults == null)
                return Array.Empty<string>();
            return measuredResults.Chromatograms.Select(c => c.Name).ToArray();
        }

        public DocumentStatus GetDocumentStatus()
        {
            var doc = Document;
            if (doc == null)
            {
                return null;
            }
            string docPath = DocumentFilePath;

            string groupsLabel, moleculesLabel;
            if (doc.DocumentType == SrmDocument.DOCUMENT_TYPE.small_molecules)
            {
                groupsLabel = @"Lists";
                moleculesLabel = @"Molecules";
            }
            else
            {
                groupsLabel = @"Proteins/Lists";
                moleculesLabel = doc.DocumentType == SrmDocument.DOCUMENT_TYPE.mixed
                    ? @"Peptides/Molecules"
                    : @"Peptides";
            }

            return new DocumentStatus
            {
                DocumentPath = string.IsNullOrEmpty(docPath) ? null : docPath.ToForwardSlashPath(),
                DocumentType = doc.DocumentType.ToString(),
                Groups = doc.MoleculeGroupCount,
                GroupsLabel = groupsLabel,
                Molecules = doc.MoleculeCount,
                MoleculesLabel = moleculesLabel,
                Precursors = doc.MoleculeTransitionGroupCount,
                Transitions = doc.MoleculeTransitionCount,
                Replicates = doc.Settings.MeasuredResults?.Chromatograms.Count ?? 0,
                HasUnsavedChanges = HasUnsavedChanges,
            };
        }

        public ReportDocTopicSummary[] GetReportDocTopics(string dataSource = null)
        {
            var topics = GetTopicList(dataSource);
            return topics.Select(t => new ReportDocTopicSummary
            {
                Name = t.DisplayName,
                ColumnCount = t.Columns.Count,
            }).ToArray();
        }

        public ReportDocTopicDetail GetReportDocTopic(string topicName, string dataSource = null)
        {
            var topics = GetTopicList(dataSource);
            var matchedTopic = FindMatchingTopic(topicName, topics);
            if (matchedTopic == null)
                return null;

            return new ReportDocTopicDetail
            {
                Name = matchedTopic.DisplayName,
                Columns = matchedTopic.Columns.Select(col => new ColumnDefinition
                {
                    Name = col.InvariantName,
                    Description = col.Description.FlattenToSingleLine(),
                    Type = col.TypeName,
                }).ToArray(),
            };
        }

        public string[] GetSettingsListTypes()
        {
            return LlmNameMap.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        public string[] GetSettingsListNames(string listType, string groupName = null)
        {
            string propName = ResolveLlmListType(listType);
            if (propName == nameof(PersistedViews))
                return GetPersistedViewNames(groupName);

            var names = new List<string>();
            foreach (var item in GetSettingsList(propName, listType))
            {
                if (item is IKeyContainer<string> keyContainer)
                    names.Add(keyContainer.GetKey());
            }
            return names.ToArray();
        }

        public string GetSettingsListItem(string listType, string itemName)
        {
            string propName = ResolveLlmListType(listType);
            if (propName == nameof(PersistedViews))
                return GetPersistedViewItem(itemName);

            foreach (var item in GetSettingsList(propName, listType))
            {
                if (item is IKeyContainer<string> keyContainer && keyContainer.GetKey() == itemName)
                    return SerializeSettingsItem(item);
            }
            throw new ArgumentException(LlmInstruction.SpaceSeparate(@"Item not found:", itemName));
        }

        public void AddSettingsListItem(string listType, string itemXml, bool overwrite = false)
        {
            string propName = ResolveLlmListType(listType);
            if (propName == nameof(PersistedViews))
            {
                throw new ArgumentException(LlmInstruction.SpaceSeparate(
                    @"Use skyline_add_report to add reports, not AddSettingsListItem."));
            }

            var prop = typeof(Settings).GetProperty(propName);
            var value = GetSettingsList(propName, listType);

            // ReSharper disable once PossibleNullReferenceException (GetSettingsList checked the property)
            Type itemType = GetSettingsListItemType(prop.PropertyType);
            if (itemType == null)
                throw new ArgumentException(LlmInstruction.SpaceSeparate(@"Cannot determine item type for:", listType));

            object item = DeserializeSettingsItem(itemType, itemXml);
            string itemName = ((IKeyContainer<string>)item).GetKey();

            bool exists = value.Cast<object>().Any(existing => existing is IKeyContainer<string> kc && kc.GetKey() == itemName);
            if (exists && !overwrite)
            {
                throw new ArgumentException(LlmInstruction.Format(
                    @"Item {0} already exists in {1}. Set overwrite to true to replace it.",
                    itemName.SingleQuote(), listType));
            }

            // Adding replaces any item with the same key
            var changeAdd = typeof(JsonToolService).GetMethod(nameof(ChangeAdd), BindingFlags.NonPublic | BindingFlags.Static);
            // ReSharper disable once PossibleNullReferenceException
            prop.SetValue(Settings.Default, changeAdd.MakeGenericMethod(itemType).Invoke(null, new[] { value, item }));
        }

        public string[] GetSettingsListSelectedItems(string listType)
        {
            var selector = ResolveDocumentSelector(listType);
            return selector.GetSelectedItems(RequireDocument().Settings);
        }

        public LocationEntry[] GetLocations(string level, string rootLocator = null)
        {
            var document = RequireDocument();
            var elementRefs = new ElementRefs(document);

            // Parse level to target depth in the tree
            int targetDepth;
            switch (level.ToLowerInvariant())
            {
                case @"list":
                case JsonToolConstants.LEVEL_GROUP:
                    targetDepth = 1;
                    break;
                case JsonToolConstants.LEVEL_MOLECULE:
                    targetDepth = 2;
                    break;
                case JsonToolConstants.LEVEL_PRECURSOR:
                    targetDepth = 3;
                    break;
                case JsonToolConstants.LEVEL_TRANSITION:
                    targetDepth = 4;
                    break;
                default:
                    throw new ArgumentException(LlmInstruction.Format(
                        @"Invalid level '{0}'. Use: group, molecule, precursor, transition.", level));
            }

            // Resolve the root element
            IdentityPath rootPath;
            int rootDepth;
            if (string.IsNullOrEmpty(rootLocator))
            {
                rootPath = IdentityPath.ROOT;
                rootDepth = 0;
            }
            else
            {
                var elementRef = ElementRefs.FromObjectReference(ElementLocator.Parse(rootLocator));
                if (!(elementRef is NodeRef nodeRef))
                {
                    throw new ArgumentException(new LlmInstruction(
                        @"The rootLocator must refer to a document node."));
                }
                rootPath = nodeRef.ToIdentityPath(document);
                if (rootPath == null)
                {
                    throw new ArgumentException(LlmInstruction.Format(
                        @"Element not found: {0}", rootLocator));
                }
                rootDepth = rootPath.Length;
            }

            if (targetDepth <= rootDepth)
            {
                throw new ArgumentException(LlmInstruction.Format(
                    @"Level '{0}' must be deeper than the root element.", level));
            }

            var results = new List<LocationEntry>();
            EnumerateAtDepth(elementRefs, (DocNodeParent)document.FindNode(rootPath),
                rootPath, rootDepth, targetDepth, results);
            return results.ToArray();
        }

        public void AddReportFromDefinition(ReportDefinition definition)
        {
            var dataSchema = CreateDataSchema(DataSchemaLocalizer.INVARIANT);
            var viewSpecLayout = ResolveReportDefinition(definition, dataSchema);
            var viewSpec = viewSpecLayout.ViewSpec;

            if (string.IsNullOrEmpty(viewSpec.Name) || viewSpec.Name == JsonToolConstants.DEFAULT_REPORT_NAME)
            {
                throw new ArgumentException(new LlmInstruction(
                    @"The 'name' field is required when adding a report."));
            }

            var groupId = PersistedViews.MainGroup.Id;
            var viewSpecList = Settings.Default.PersistedViews.GetViewSpecList(groupId);
            viewSpecList = viewSpecList.ReplaceView(viewSpec.Name, viewSpecLayout);
            Settings.Default.PersistedViews.SetViewSpecList(groupId, viewSpecList);
            Log(string.Format(@"Saved report '{0}' to {1}", viewSpec.Name, groupId));
        }

        public ReportMetadata ExportReport(string reportName, string filePath, string culture)
        {
            var localizer = ParseCulture(culture);
            Log(string.Format(@"Exporting named report '{0}'", reportName));
            RunExportJob(reportName, job =>
            {
                var rowFactories = RowFactories.GetRowFactories(job.CancellationToken, CreateDataSchema(localizer));
                var viewName = FindReportViewName(reportName);
                WriteReport(filePath, localizer, job, (stream, exporter, monitor) =>
                {
                    IProgressStatus status = job.Status;
                    rowFactories.ExportReport(stream, viewName, exporter, monitor, ref status);
                });
            });
            return BuildReportMetadata(filePath, reportName);
        }

        public ReportMetadata ExportReportFromDefinition(ReportDefinition definition, string filePath, string culture)
        {
            var localizer = ParseCulture(culture);
            string reportName = definition.Name ?? JsonToolConstants.DEFAULT_REPORT_NAME;
            RunExportJob(reportName, job =>
            {
                var dataSchema = CreateDataSchema(localizer);
                var viewSpecLayout = ResolveReportDefinition(definition, dataSchema);
                var viewSpec = viewSpecLayout.ViewSpec;
                var layout = GetReportLayout(definition, viewSpecLayout);
                reportName = viewSpec.Name ?? JsonToolConstants.DEFAULT_REPORT_NAME;
                var rowFactories = RowFactories.GetRowFactories(job.CancellationToken, dataSchema);
                WriteReport(filePath, localizer, job, (stream, exporter, monitor) =>
                {
                    IProgressStatus status = job.Status;
                    rowFactories.ExportReport(stream, viewSpec, layout, exporter, monitor, ref status);
                });
            });
            Log(string.Format(@"Exported report to {0}", filePath));
            return BuildReportMetadata(filePath, reportName);
        }

        private static BackgroundJob StartReportJob(string reportName)
        {
            return BackgroundJobs.Start(string.Format(
                ToolsResources.JsonToolService_StartReportJob_Exporting_report___0__, reportName));
        }

        /// <summary>
        /// Exports a report to a file as a job, which goes on after the caller has disconnected: the file is still wanted.
        /// </summary>
        private void RunExportJob(string reportName, Action<BackgroundJob> export)
        {
            using var job = StartReportJob(reportName);
            try
            {
                export(job);
            }
            catch (Exception x) when (CancellationToken.IsCancellationRequested && !job.IsCancellationRequested)
            {
                // The caller has disconnected and will not see the error, so show it to the user
                job.Failed(x);
                throw;
            }
        }

        public ReportRowsResult GetReportRows(string reportName, int offset, int count,
            string[] columns, ReportFilter[] filter, bool includeMaxLength, string culture)
        {
            ValidateWindow(offset, count);
            using var job = StartReportJob(reportName);
            // Rows are of no use to anyone after the caller has disconnected
            using var cancellation =
                CancellationTokenSource.CreateLinkedTokenSource(job.CancellationToken, CancellationToken);
            var localizer = ParseCulture(culture);
            var dataSchema = CreateDataSchema(localizer);
            var rowFactories = RowFactories.GetRowFactories(cancellation.Token, dataSchema);

            var viewName = FindReportViewName(reportName);
            var viewSpecList = Settings.Default.PersistedViews.GetViewSpecList(viewName.GroupId);
            var viewSpec = viewSpecList.GetView(viewName.Name);
            var layout = viewSpecList.GetViewLayouts(viewName.Name).DefaultLayout;

            if (filter != null && filter.Length > 0)
                viewSpec = ApplyFilterToNamedReport(viewSpec, filter, dataSchema);

            return MaterializeReportRows(viewSpec, layout, rowFactories, dataSchema,
                offset, count, includeMaxLength, columns, reportName, localizer, job, cancellation.Token);
        }

        public ReportRowsResult GetReportFromDefinitionRows(ReportDefinition definition,
            int offset, int count, bool includeMaxLength, string culture)
        {
            ValidateWindow(offset, count);
            using var job = StartReportJob(definition.Name ?? JsonToolConstants.DEFAULT_REPORT_NAME);
            // Rows are of no use to anyone after the caller has disconnected
            using var cancellation =
                CancellationTokenSource.CreateLinkedTokenSource(job.CancellationToken, CancellationToken);
            var localizer = ParseCulture(culture);
            var dataSchema = CreateDataSchema(localizer);
            var rowFactories = RowFactories.GetRowFactories(cancellation.Token, dataSchema);

            var viewSpecLayout = ResolveReportDefinition(definition, dataSchema);
            var viewSpec = viewSpecLayout.ViewSpec;
            var layout = GetReportLayout(definition, viewSpecLayout);

            string reportName = viewSpec.Name ?? JsonToolConstants.DEFAULT_REPORT_NAME;
            return MaterializeReportRows(viewSpec, layout, rowFactories, dataSchema,
                offset, count, includeMaxLength, null, reportName, localizer, job, cancellation.Token);
        }

        public string GetDocumentSettings(string filePath)
        {
            return SerializeSettingsToFile(RequireDocument().Settings.ChangeMeasuredResults(null), filePath);
        }

        public string GetDefaultSettings(string filePath)
        {
            return SerializeSettingsToFile(SrmSettingsList.GetDefault(), filePath);
        }

        // ===== Helpers for derived classes =====

        /// <summary>
        /// Writes a diagnostic line to the request-scoped log, if logging is enabled.
        /// No-op when logging is not active - safe to call unconditionally.
        /// </summary>
        protected void Log(string message)
        {
            _log?.Write(message);
        }

        /// <summary>
        /// Resolves a listType parameter that may be either an LlmName or a property name.
        /// LlmName takes priority; falls back to the raw value for backward compatibility.
        /// </summary>
        protected static string ResolveLlmListType(string listType)
        {
            return LlmNameMap.TryGetValue(listType, out string propName) ? propName : listType;
        }

        protected static ISettingsListDocumentSelection ResolveDocumentSelector(string listType)
        {
            string propName = ResolveLlmListType(listType);
            var prop = typeof(Settings).GetProperty(propName);
            if (prop == null)
                throw new ArgumentException(LlmInstruction.SpaceSeparate(@"Unknown settings list type:", listType));
            var value = prop.GetValue(Settings.Default);
            if (value is ISettingsListDocumentSelection selector)
                return selector;
            throw new ArgumentException(LlmInstruction.SpaceSeparate(
                @"Selection is not supported for settings list:", listType + @".",
                @"Use skyline_get_document_settings to see the current document configuration."));
        }

        // ===== Jobs =====

        public JobInfo[] GetRunningJobs()
        {
            return BackgroundJobs.Running.Select(job => new JobInfo
            {
                Id = job.JobId.ToString(),
                Description = job.Description,
                Message = job.Message,
                PercentComplete = job.PercentComplete,
                CancelRequested = BackgroundJobs.IsCancelRequested(job.JobId)
            }).ToArray();
        }

        public ActionResult CancelJob(string jobId)
        {
            if (!Guid.TryParse(jobId, out var id))
            {
                throw new ArgumentException(LlmInstruction.Format(
                    @"{0} is not a job id. Job ids come from get_running_jobs.", (jobId ?? string.Empty).SingleQuote()));
            }

            if (BackgroundJobs.Cancel(id))
                return new ActionResult { Completed = true };

            // Not an error, because the job most likely finished after the caller listed it
            return new ActionResult
            {
                Completed = false,
                Message = LlmInstruction.Format(
                    @"No job {0} is running. It has most likely already finished.", jobId.SingleQuote())
            };
        }

        // ===== Document, report and settings helpers =====

        private SkylineDataSchema CreateDataSchema(DataSchemaLocalizer localizer)
        {
            return SkylineDataSchema.MemoryDataSchema(RequireDocument(), localizer, ModeUI);
        }

        private IList<ColumnResolver.TopicInfo> GetTopicList(string scope)
        {
            var reader = new ReportDefinitionReader(CreateDataSchema(DataSchemaLocalizer.INVARIANT));
            return reader.GetTopics(scope);
        }

        private static ColumnResolver.TopicInfo FindMatchingTopic(string topicName,
            IList<ColumnResolver.TopicInfo> topics)
        {
            string normalized = topicName.Replace(@" ", string.Empty);
            // Pass 1: exact match (ignoring spaces)
            foreach (var topic in topics)
            {
                if (string.Equals(topic.DisplayName.Replace(@" ", string.Empty),
                        normalized, StringComparison.OrdinalIgnoreCase))
                    return topic;
            }
            // Pass 2: partial match (e.g., "Peptide" matches "PeptideResult")
            foreach (var topic in topics)
            {
                string dn = topic.DisplayName.Replace(@" ", string.Empty);
                if (dn.IndexOf(normalized, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    normalized.IndexOf(dn, StringComparison.OrdinalIgnoreCase) >= 0)
                    return topic;
            }
            return null;
        }

        private static void EnumerateAtDepth(ElementRefs elementRefs,
            DocNodeParent currentNode, IdentityPath currentPath,
            int currentDepth, int targetDepth, List<LocationEntry> results)
        {
            if (currentNode == null)
                return;

            if (currentDepth + 1 == targetDepth)
            {
                // Children of currentNode are at the target depth
                foreach (var child in currentNode.Children)
                {
                    var childPath = new IdentityPath(currentPath, child.Id);
                    var nodeRef = elementRefs.GetNodeRef(childPath);
                    if (nodeRef == null)
                        continue;
                    results.Add(new LocationEntry
                    {
                        Name = nodeRef.Name,
                        Locator = nodeRef.ToString(),
                    });
                }
            }
            else
            {
                // Recurse through children to reach target depth
                foreach (var child in currentNode.Children)
                {
                    if (!(child is DocNodeParent childParent))
                        continue;
                    var childPath = new IdentityPath(currentPath, child.Id);
                    EnumerateAtDepth(elementRefs, childParent,
                        childPath, currentDepth + 1, targetDepth, results);
                }
            }
        }

        /// <summary>
        /// Writes a report to <paramref name="filePath"/> in the format its extension names (CSV by default),
        /// replacing the file only when the whole report has been written.
        /// </summary>
        private static void WriteReport(string filePath, DataSchemaLocalizer localizer, BackgroundJob job,
            Action<Stream, IReportExporter, IProgressMonitor> export)
        {
            var exporter = ReportExporters.ForFilenameExtension(localizer, Path.GetExtension(filePath), TextUtil.EXT_CSV);
            DirectoryEx.CreateForFilePath(filePath);
            using var saver = new FileSaver(filePath, true);
            if (!saver.CanSave())
                throw new IOException(LlmInstruction.SpaceSeparate(@"Cannot write to", filePath));
            export(saver.Stream, exporter, job.CreateProgressMonitor(job.CancellationToken));
            // A cancelled export stops part way through the file, so it must not be committed
            job.CancellationToken.ThrowIfCancellationRequested();
            saver.Commit();
        }

        private static DataSchemaLocalizer ParseCulture(string culture)
        {
            if (string.Equals(culture, JsonToolConstants.CULTURE_LOCALIZED, StringComparison.OrdinalIgnoreCase))
                return SkylineDataSchema.GetLocalizedSchemaLocalizer();
            return DataSchemaLocalizer.INVARIANT;
        }

        /// <summary>
        /// Returns the report and its layouts. Only a report read from ReportXml has layouts.
        /// </summary>
        private ViewSpecLayout ResolveReportDefinition(ReportDefinition definition, SkylineDataSchema dataSchema)
        {
            if (!string.IsNullOrEmpty(definition.ReportXml))
            {
                var viewSpecLayout = ReadReportXml(definition.ReportXml);
                return string.IsNullOrEmpty(definition.Name) ? viewSpecLayout : viewSpecLayout.ChangeName(definition.Name);
            }
            string reportName = definition.Name ?? JsonToolConstants.DEFAULT_REPORT_NAME;
            Log(string.Format(@"Resolving report '{0}' with {1} columns: {2}",
                reportName, definition.Select?.Length ?? 0,
                definition.Select != null ? string.Join(@", ", definition.Select) : string.Empty));

            var reader = new ReportDefinitionReader(dataSchema);
            var viewSpec = reader.CreateViewSpec(definition, definition.DataSource);
            Log(string.Format(@"Resolved via {0} row source", viewSpec.RowSource));
            return new ViewSpecLayout(viewSpec, ViewLayoutList.EMPTY);
        }

        /// <summary>
        /// Returns the layout to show the report with: the default layout of a report read from ReportXml,
        /// so that it is exported as Skyline would export the same .skyr, otherwise the sorts in the definition.
        /// A definition with totals and no sorts is sorted by its first GroupBy column, which is the order
        /// such reports have always been returned in.
        /// </summary>
        private static ViewLayout GetReportLayout(ReportDefinition definition, ViewSpecLayout viewSpecLayout)
        {
            if (!string.IsNullOrEmpty(definition.ReportXml))
            {
                return viewSpecLayout.DefaultViewLayout;
            }

            var sortSpecs = ParseSortSpecs(definition);
            var viewSpec = viewSpecLayout.ViewSpec;
            if (sortSpecs == null && viewSpec.HasTotals)
            {
                var groupByCol = viewSpec.Columns.FirstOrDefault(c => c.Total == TotalOperation.GroupBy);
                if (groupByCol != null)
                {
                    sortSpecs = new List<RowFilter.ColumnSort>
                    {
                        new RowFilter.ColumnSort(new ColumnId(groupByCol.PropertyPath.ToString()),
                            ListSortDirection.Ascending)
                    };
                }
            }
            return sortSpecs == null
                ? null
                : new ViewLayout(string.Empty).ChangeRowTransforms(new[] { RowFilter.Empty.SetColumnSorts(sortSpecs) });
        }

        /// <summary>
        /// Reads the one report in the text, which is in the XML format of a .skyr file, with its layouts.
        /// </summary>
        private ViewSpecLayout ReadReportXml(string reportXml)
        {
            using var reader = new StringReader(reportXml);
            var reports = ReportSharing.DeserializeReportList(reader);
            if (reports.Count != 1)
            {
                throw new ArgumentException(new LlmInstruction(string.Format(
                    @"The 'report_xml' field must hold exactly one report, but it has {0}.", reports.Count)));
            }
            var viewSpecLayout = reports[0].ViewSpecLayout;
            if (viewSpecLayout == null)
            {
                throw new ArgumentException(new LlmInstruction(
                    @"The 'report_xml' field uses the old report format. Use the <views> format of a .skyr file."));
            }
            var viewSpec = viewSpecLayout.ViewSpec;
            Log(string.Format(@"Read report '{0}' from XML with {1} columns, row source {2}",
                viewSpec.Name, viewSpec.Columns.Count, viewSpec.RowSource));
            return viewSpecLayout;
        }

        private static List<RowFilter.ColumnSort> ParseSortSpecs(ReportDefinition definition)
        {
            var sortItems = definition.Sort;
            if (sortItems == null || sortItems.Length == 0)
                return null;

            var sorts = new List<RowFilter.ColumnSort>();
            foreach (var item in sortItems)
            {
                string columnName = item.Column;
                if (string.IsNullOrWhiteSpace(columnName))
                {
                    throw new ArgumentException(new LlmInstruction(
                        @"Each sort item must have a 'column' field."));
                }

                var direction = ParseSortDirection(item.Direction);
                sorts.Add(new RowFilter.ColumnSort(new ColumnId(columnName), direction));
            }
            return sorts;
        }

        private static ListSortDirection ParseSortDirection(string direction)
        {
            if (string.IsNullOrWhiteSpace(direction))
                return ListSortDirection.Ascending;
            if (string.Equals(direction, JsonToolConstants.SORT_ASC, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(direction, @"ascending", StringComparison.OrdinalIgnoreCase))
                return ListSortDirection.Ascending;
            if (string.Equals(direction, JsonToolConstants.SORT_DESC, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(direction, @"descending", StringComparison.OrdinalIgnoreCase))
                return ListSortDirection.Descending;
            throw new ArgumentException(LlmInstruction.Format(
                @"Invalid sort direction {0}. Use 'asc' or 'desc'.",
                    direction.SingleQuote()));
        }

        private static ReportMetadata BuildReportMetadata(string filePath, string reportName)
        {
            var metadata = new ReportMetadata
            {
                FilePath = filePath.ToForwardSlashPath(),
                ReportName = reportName
            };

            string ext = Path.GetExtension(filePath);
            if (string.Equals(ext, TextUtil.EXT_PARQUET, StringComparison.OrdinalIgnoreCase))
            {
                metadata.Format = @"parquet";
                return metadata;
            }

            var previewLines = new string[6];
            int lineCount = 0;
            using (var reader = new StreamReader(filePath))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (lineCount < 6)
                        previewLines[lineCount] = line;
                    lineCount++;
                }
            }

            metadata.RowCount = Math.Max(0, lineCount - 1);

            if (lineCount > 0)
                metadata.Columns = previewLines[0];

            int previewCount = Math.Min(lineCount, 6);
            if (previewCount > 0)
            {
                var sb = new StringBuilder();
                for (int i = 0; i < previewCount; i++)
                {
                    if (i > 0)
                        sb.AppendLine();
                    sb.Append(previewLines[i]);
                }
                metadata.Preview = sb.ToString();
            }

            return metadata;
        }

        // --- Inline rows materialization ---

        // Cell text longer than this is truncated with an explicit "..." suffix so a
        // misjudged window cannot blow caller context on a single long-text cell.
        // internal (not const) so tests can drive the truncation path with smaller caps.
        internal static int MaxCellLength = 200;

        // Hard cap on the serialized row payload. ~4 chars/token gives a ~25K token
        // budget, matching what the LLM caller can absorb without losing context to a
        // single tool response. Rows past this cap are dropped and truncated_at is set
        // so the caller can resume at offset = truncated_at.
        internal static int MaxResponseChars = 100_000;

        // Number of rows sampled when include_max_length is requested on a large
        // dataset. Beyond this, max_length_sampled is set to true on string columns to
        // tell the caller the value is a lower bound estimate.
        internal static int MaxLengthSampleRows = 200;

        // Upper bound on count to keep a single request from materializing an
        // unbounded list of rows in memory and to avoid the (offset + count) overflow
        // that would silently shift the window to negative range.
        internal static int MaxRowCount = 10_000;

        // String marker appended to a truncated cell value so the caller can detect
        // truncation without parsing the response wrapper.
        private const string CELL_TRUNCATION_MARKER = @"...";

        // Per-cell and per-row JSON overhead constants used by the payload-size
        // estimator. Approximate, not byte-exact: the estimator only decides when
        // to drop tail rows.
        private const int PAYLOAD_PER_CELL_OVERHEAD = 4;   // "", + structural punctuation
        private const int PAYLOAD_PER_ROW_OVERHEAD = 4;    // [], + newline
        private const int PAYLOAD_PER_COLUMN_HEADER_OVERHEAD = 32; // field names + structural punctuation

        private static void ValidateWindow(int offset, int count)
        {
            if (offset < 0)
                throw new ArgumentException(new LlmInstruction(@"offset must be >= 0."));
            if (count < 0)
                throw new ArgumentException(new LlmInstruction(@"count must be >= 0. Use count = 0 for shape-only introspection."));
            if (count > MaxRowCount)
            {
                throw new ArgumentException(LlmInstruction.Format(
                    @"count {0} exceeds the per-request maximum of {1}. Paginate with offset/count.",
                    count.ToString(), MaxRowCount.ToString()));
            }
        }

        private static ViewSpec ApplyFilterToNamedReport(ViewSpec viewSpec, ReportFilter[] filters,
            SkylineDataSchema dataSchema)
        {
            // Resolve filter columns against the report's row source type. The named
            // report has fixed RowSource and viewSpec.Columns; filter columns may
            // reference any column in the data model, not just selected ones.
            if (string.IsNullOrEmpty(viewSpec.RowSource))
            {
                throw new ArgumentException(new LlmInstruction(
                    @"Cannot apply additional filters to a report without a row source."));
            }

            // Find the row source type via the registered factories.
            var rowFactories = RowFactories.GetRowFactories(CancellationToken.None, dataSchema);
            if (!rowFactories.TryGetRowSource(viewSpec.RowSource, out _, out var rowType))
            {
                throw new ArgumentException(LlmInstruction.Format(
                    @"Cannot apply additional filters: unknown row source {0}.",
                    viewSpec.RowSource.SingleQuote()));
            }

            var resolver = new ColumnResolver(dataSchema);
            var availableColumns = resolver.GetAvailableColumns(rowType);
            var columnsByName = new Dictionary<string, PropertyPath>(StringComparer.OrdinalIgnoreCase);
            foreach (var col in availableColumns)
                columnsByName[col.InvariantName] = col.PropertyPath;

            var filterSpecs = new List<FilterSpec>(viewSpec.Filters);
            foreach (var f in filters)
            {
                if (string.IsNullOrWhiteSpace(f.Column))
                {
                    throw new ArgumentException(new LlmInstruction(
                        @"Each filter must have a 'column' field."));
                }
                if (!columnsByName.TryGetValue(f.Column, out var propertyPath))
                {
                    var suggestions = ColumnResolver.FindSuggestions(f.Column, columnsByName.Keys);
                    string hint = suggestions.Count > 0
                        ? @" Did you mean: " + string.Join(@", ", suggestions.Select(s => s.SingleQuote())) + @"?"
                        : string.Empty;
                    throw new ArgumentException(LlmInstruction.Format(
                        @"Unknown filter column {0}.{1}", f.Column.SingleQuote(), hint));
                }
                if (string.IsNullOrWhiteSpace(f.Op))
                {
                    throw new ArgumentException(LlmInstruction.Format(
                        @"Filter on column {0} must have an 'op' field.", f.Column.SingleQuote()));
                }
                var operation = FilterOperations.GetOperation(f.Op);
                if (operation == null)
                {
                    throw new ArgumentException(LlmInstruction.Format(
                        @"Unknown filter operation {0}.", f.Op.SingleQuote()));
                }
                bool isUnary = operation == FilterOperations.OP_IS_BLANK ||
                               operation == FilterOperations.OP_IS_NOT_BLANK;
                if (!isUnary && string.IsNullOrEmpty(f.Value))
                {
                    throw new ArgumentException(LlmInstruction.Format(
                        @"Filter operation {0} on column {1} requires a 'value' field.",
                        f.Op.SingleQuote(), f.Column.SingleQuote()));
                }
                var predicate = FilterPredicate.FromInvariantOperandText(operation, f.Value ?? string.Empty);
                filterSpecs.Add(new FilterSpec(propertyPath, predicate));
            }
            return viewSpec.SetFilters(filterSpecs);
        }

        /// <summary>
        /// Returns a window of the report's rows. The rows are streamed when a report export would stream
        /// them, otherwise run through the report query (<see cref="SynchronousQuery"/>) as the export runs
        /// them, so the rows match the file export.
        /// </summary>
        private static ReportRowsResult MaterializeReportRows(ViewSpec viewSpec, ViewLayout layout,
            RowFactories rowFactories, SkylineDataSchema dataSchema,
            int offset, int count, bool includeMaxLength, string[] requestedColumns,
            string reportName, DataSchemaLocalizer localizer, BackgroundJob job, CancellationToken cancellationToken)
        {
            if (!rowFactories.TryGetRowSource(viewSpec.RowSource, out var rowSource, out var rowSourceType))
            {
                throw new ArgumentException(LlmInstruction.Format(
                    @"The row type {0} cannot be exported.", viewSpec.RowSource.SingleQuote()));
            }
            var viewInfo = new ViewInfo(dataSchema, rowSourceType, viewSpec);

            RowItemEnumerator enumerator = null;
            try
            {
                // Total can come from two cheap sources:
                //  - the query: it has materialized the rows already (BigList.Count is O(1)).
                //  - streaming: RowItemEnumerator.Length is populated up front for the
                //    common "no filter, at most one collection" case, so we still get
                //    O(1) total without draining the enumerator.
                // Clamp to int.MaxValue defensively; a single report past that limit is
                // well outside what the inline tools target.
                long? totalLong = null;
                if (RowFactories.CanStreamRows(layout))
                {
                    enumerator = viewInfo.GetStreamingRowItemEnumerator(cancellationToken, rowSource);
                    totalLong = enumerator?.Length;
                }
                if (enumerator == null)
                {
                    var reportResults = SynchronousQuery.GetReportResults(cancellationToken, viewInfo, layout, rowSource);
                    enumerator = new RowItemList(reportResults.RowItems)
                    {
                        ItemProperties = reportResults.ItemProperties
                    };
                    totalLong = reportResults.RowItems.Count;
                }
                layout?.ApplyFormats(enumerator.ColumnFormats);
                enumerator.SetProgressMonitor(job.CreateProgressMonitor(cancellationToken), job.Status);

                int? knownTotal = null;
                if (totalLong.HasValue)
                    knownTotal = totalLong.Value > int.MaxValue ? int.MaxValue : (int)totalLong.Value;
                var result = BuildReportRowsResult(enumerator, localizer, offset, count,
                    includeMaxLength, requestedColumns, reportName, knownTotal);
                // A cancelled read has only some of the rows
                cancellationToken.ThrowIfCancellationRequested();
                return result;
            }
            finally
            {
                enumerator?.Dispose();
            }
        }

        private static ReportRowsResult BuildReportRowsResult(RowItemEnumerator enumerator,
            DataSchemaLocalizer localizer, int offset, int count, bool includeMaxLength,
            string[] requestedColumns, string reportName, int? knownTotalRows)
        {
            var allProperties = enumerator.ItemProperties.ToList();
            // Resolve optional column projection to the indices we will return.
            // Names match against both DisplayName and InvariantName so the caller can
            // pass either the localized header value or the invariant column id that
            // get_report_doc_topic returns.
            int[] columnIndices = ResolveColumnProjection(allProperties, requestedColumns);
            int columnCount = columnIndices.Length;

            // Use a DsvWriter purely for its culture-aware GetFormattedValue path. The
            // separator is irrelevant - we never feed the writer rows - but it matches
            // what the file-export tools produce so values round-trip.
            var dsvWriter = new DsvWriter(localizer.FormatProvider, localizer.Language, ',')
            {
                ColumnFormats = enumerator.ColumnFormats
            };

            var maxLengths = new int?[columnCount];
            // Compute column types up front so the scan can target every column whose
            // serialized value is text-shaped. That covers both raw strings and the
            // entity wrappers (Peptide, Protein, Replicate, ModifiedSequence, ...) that
            // map to the "other" bucket - in named reports the latter are the common
            // case, so restricting the scan to typeof(string) would silently produce
            // null max_observed_length on most useful reports.
            string[] columnTypes = new string[columnCount];
            bool[] isTextCol = new bool[columnCount];
            for (int i = 0; i < columnCount; i++)
            {
                columnTypes[i] = GetSimpleTypeName(allProperties[columnIndices[i]].PropertyType);
                isTextCol[i] = columnTypes[i] == @"string" || columnTypes[i] == @"other";
            }

            // Shape-only fast path: when there is no window and no length scan to perform,
            // skip per-row work entirely. When the query ran we already know the total from
            // RowItems.Count; for streaming we still have to walk to count, but we avoid
            // formatting any cells.
            bool needRows = count > 0;
            bool needLengthScan = includeMaxLength;

            var capturedRows = new List<string[]>(Math.Min(count, 1024));
            // (long) cast in windowEnd guards against int overflow when a caller passes a
            // count near int.MaxValue together with a large offset.
            long windowEnd = (long)offset + count;
            int scanLimit = MaxLengthSampleRows;
            int rowIndex = 0;

            if (!needRows && !needLengthScan && knownTotalRows.HasValue)
            {
                // Shape-only call with a known total: the total is free.
                rowIndex = knownTotalRows.Value;
            }
            else
            {
                while (enumerator.MoveNext())
                {
                    bool inWindow = rowIndex >= offset && rowIndex < windowEnd;
                    bool scanThisRow = needLengthScan && rowIndex < scanLimit;
                    if (inWindow || scanThisRow)
                    {
                        var row = inWindow ? new string[columnCount] : null;
                        for (int c = 0; c < columnCount; c++)
                        {
                            var pd = allProperties[columnIndices[c]];
                            string value = dsvWriter.GetFormattedValue(enumerator.Current, pd);
                            if (inWindow)
                                row[c] = TruncateCell(value);
                            if (scanThisRow && isTextCol[c] && value != null)
                            {
                                int len = value.Length;
                                if (maxLengths[c] == null || len > maxLengths[c].Value)
                                    maxLengths[c] = len;
                            }
                        }
                        if (inWindow)
                            capturedRows.Add(row);
                    }
                    rowIndex++;
                    // Once we've passed both the window and the scan range, the only
                    // remaining work is counting rows. If the total is already known,
                    // skip the rest of the enumeration entirely. When length scanning
                    // is off, we have nothing to wait for past the window.
                    bool windowDone = rowIndex >= windowEnd;
                    bool scanDone = !needLengthScan || rowIndex >= scanLimit;
                    if (windowDone && scanDone && knownTotalRows.HasValue)
                    {
                        rowIndex = knownTotalRows.Value;
                        break;
                    }
                }
            }
            int totalRows = rowIndex;

            // Build column descriptors. Use the column's invariant caption as Name so
            // callers get the same identifier they'd pass back in the definition language
            // - this also matches what filter/projection resolution accepts.
            var resultColumns = new ReportRowsColumn[columnCount];
            for (int i = 0; i < columnCount; i++)
            {
                var pd = allProperties[columnIndices[i]];
                resultColumns[i] = new ReportRowsColumn
                {
                    Name = pd.DisplayName,
                    Type = columnTypes[i],
                };
                if (includeMaxLength && isTextCol[i])
                {
                    resultColumns[i].MaxObservedLength = maxLengths[i] ?? 0;
                    // Per the spec: max_length_sampled is set to true only when the
                    // value is approximate (we hit the sample cap). Otherwise the value
                    // is exact - the field is omitted so consumers can distinguish
                    // sampled from exact without an extra comparison.
                    if (totalRows > scanLimit)
                        resultColumns[i].MaxLengthSampled = true;
                }
            }

            // Cap total payload by dropping rows from the tail. We have already truncated
            // long cells, so this only fires when the window itself produces too much text.
            // Per-row sizes are precomputed and we subtract on drop to keep this O(N).
            int? truncatedAt = null;
            bool windowTruncated = false;
            int keptRows = capturedRows.Count;
            int headerOverhead = EstimateHeaderChars(resultColumns);
            var rowSizes = new int[capturedRows.Count];
            int approxSize = headerOverhead;
            for (int i = 0; i < capturedRows.Count; i++)
            {
                rowSizes[i] = EstimateRowChars(capturedRows[i]);
                approxSize += rowSizes[i];
            }
            while (keptRows > 0 && approxSize > MaxResponseChars)
            {
                keptRows--;
                approxSize -= rowSizes[keptRows];
            }
            if (keptRows < capturedRows.Count)
            {
                windowTruncated = true;
                truncatedAt = offset + keptRows;
                capturedRows.RemoveRange(keptRows, capturedRows.Count - keptRows);
            }

            return new ReportRowsResult
            {
                Report = reportName,
                TotalRows = totalRows,
                Columns = resultColumns,
                Rows = capturedRows.ToArray(),
                Window = new ReportRowsWindow
                {
                    Offset = offset,
                    Count = capturedRows.Count,
                    Truncated = windowTruncated
                },
                TruncatedAt = truncatedAt
            };
        }

        private static int[] ResolveColumnProjection(IList<DataPropertyDescriptor> properties,
            string[] requested)
        {
            if (requested == null || requested.Length == 0)
            {
                var all = new int[properties.Count];
                for (int i = 0; i < all.Length; i++)
                    all[i] = i;
                return all;
            }
            // Index columns by both the localized DisplayName (what the caller sees in
            // the CSV header) and the invariant column caption (what get_report_doc_topic
            // returns). Filter resolution keys by InvariantName for the same reason; this
            // keeps both surfaces consistent for the caller. Two passes so DisplayName
            // always wins - a single dict-set loop would let a later column's invariant
            // caption shadow an earlier column's display name in pivoted / localized
            // reports where the two namespaces collide.
            var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < properties.Count; i++)
                byName[properties[i].DisplayName] = i;
            for (int i = 0; i < properties.Count; i++)
            {
                string invariant = properties[i].ColumnCaption?.GetCaption(DataSchemaLocalizer.INVARIANT);
                if (!string.IsNullOrEmpty(invariant) && !byName.ContainsKey(invariant))
                    byName[invariant] = i;
            }
            var indices = new int[requested.Length];
            for (int i = 0; i < requested.Length; i++)
            {
                if (!byName.TryGetValue(requested[i], out int idx))
                {
                    throw new ArgumentException(LlmInstruction.Format(
                        @"Unknown column {0}. Available columns: {1}.",
                        requested[i].SingleQuote(),
                        string.Join(@", ", properties.Select(p => p.DisplayName.SingleQuote()))));
                }
                indices[i] = idx;
            }
            return indices;
        }

        private static string TruncateCell(string value)
        {
            if (value == null)
                return null;
            if (value.Length <= MaxCellLength)
                return value;
            return value.Substring(0, MaxCellLength) + CELL_TRUNCATION_MARKER;
        }

        private static int EstimateHeaderChars(ReportRowsColumn[] columns)
        {
            int total = 0;
            foreach (var col in columns)
                total += (col.Name?.Length ?? 0) + (col.Type?.Length ?? 0) + PAYLOAD_PER_COLUMN_HEADER_OVERHEAD;
            return total;
        }

        private static int EstimateRowChars(string[] row)
        {
            int total = PAYLOAD_PER_ROW_OVERHEAD;
            for (int c = 0; c < row.Length; c++)
            {
                total += PAYLOAD_PER_CELL_OVERHEAD;
                if (row[c] != null)
                    total += row[c].Length;
            }
            return total;
        }

        private static string GetSimpleTypeName(Type type)
        {
            Type underlying = Nullable.GetUnderlyingType(type) ?? type;
            if (underlying == typeof(string))
                return @"string";
            if (underlying == typeof(bool))
                return @"boolean";
            if (underlying == typeof(int) || underlying == typeof(long) ||
                underlying == typeof(short) || underlying == typeof(byte))
                return @"integer";
            if (underlying == typeof(double) || underlying == typeof(float) ||
                underlying == typeof(decimal))
                return @"number";
            if (underlying == typeof(DateTime) || underlying == typeof(DateTimeOffset))
                return @"datetime";
            // Unknown / unmapped types (Guid, Color, enums, custom proteomics types) get
            // a stable "other" label so callers don't see raw CLR type names that can
            // shift on refactor.
            return @"other";
        }

        private static ViewName FindReportViewName(string reportName)
        {
            var persistedViews = Settings.Default.PersistedViews;
            if (persistedViews.GetViewSpecList(PersistedViews.MainGroup.Id).GetView(reportName) != null)
                return PersistedViews.MainGroup.Id.ViewName(reportName);
            if (persistedViews.GetViewSpecList(PersistedViews.ExternalToolsGroup.Id).GetView(reportName) != null)
                return PersistedViews.ExternalToolsGroup.Id.ViewName(reportName);
            throw new ArgumentException(LlmInstruction.SpaceSeparate(@"Report not found:", reportName));
        }

        private static string SerializeSettingsToFile(SrmSettings settings, string filePath)
        {
            DirectoryEx.CreateForFilePath(filePath);
            using (var saver = new FileSaver(filePath, true))
            {
                if (!saver.CanSave())
                    throw new IOException(LlmInstruction.SpaceSeparate(@"Cannot write to", filePath));
                using (var writer = XmlWriter.Create(saver.Stream,
                           new XmlWriterSettings { Indent = true }))
                {
                    new XmlSerializer(typeof(SrmSettings)).Serialize(writer, settings);
                }
                saver.Commit();
            }
            return filePath.ToForwardSlashPath();
        }

        /// <summary>The settings list a Settings property holds, or an error naming the list type asked for.</summary>
        private static IEnumerable GetSettingsList(string propName, string listType)
        {
            var prop = typeof(Settings).GetProperty(propName);
            if (prop == null)
                throw new ArgumentException(LlmInstruction.SpaceSeparate(@"Unknown settings list type:", listType));
            var value = prop.GetValue(Settings.Default);
            if (value == null)
                throw new ArgumentException(LlmInstruction.SpaceSeparate(@"Settings list is null:", listType));
            return (IEnumerable)value;
        }

        private static SettingsListBase<TItem> ChangeAdd<TItem>(SettingsListBase<TItem> list, TItem item)
            where TItem : IKeyContainer<string>, IXmlSerializable
        {
            return list.ChangeItemsWith(items => items.Add(item));
        }

        private static Dictionary<string, string> BuildLlmNameMap()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in typeof(Settings).GetProperties())
            {
                if (GetSettingsListItemType(prop.PropertyType) == null)
                    continue;
                var attr = prop.PropertyType.GetCustomAttribute<LlmNameAttribute>();
                if (attr != null)
                    map[attr.Name] = prop.Name;
            }
            // PersistedViews is not a SettingsListBase but is handled as a settings list type
            var pvAttr = typeof(PersistedViews).GetCustomAttribute<LlmNameAttribute>();
            if (pvAttr != null)
                map[pvAttr.Name] = nameof(PersistedViews);
            return map;
        }

        private static string[] GetPersistedViewNames(string groupName)
        {
            var persistedViews = Settings.Default.PersistedViews;
            var groups = new[] { PersistedViews.MainGroup, PersistedViews.ExternalToolsGroup };
            if (groupName != null)
            {
                var match = groups.FirstOrDefault(g =>
                    string.Equals(g.Id.Name, groupName, StringComparison.OrdinalIgnoreCase));
                if (match == null)
                {
                    throw new ArgumentException(LlmInstruction.Format(
                        @"Unknown report group: {0}. Valid groups: main, external_tools", groupName));
                }
                groups = new[] { match };
            }
            var names = new List<string>();
            foreach (var group in groups)
                foreach (var viewSpec in persistedViews.GetViewSpecList(group.Id).ViewSpecs)
                    names.Add(viewSpec.Name);
            return names.ToArray();
        }

        private static string GetPersistedViewItem(string itemName)
        {
            var persistedViews = Settings.Default.PersistedViews;
            var viewSpec = persistedViews.GetViewSpecList(PersistedViews.MainGroup.Id).GetView(itemName)
                           ?? persistedViews.GetViewSpecList(PersistedViews.ExternalToolsGroup.Id).GetView(itemName);
            if (viewSpec == null)
                throw new ArgumentException(LlmInstruction.SpaceSeparate(@"View not found:", itemName));
            return SerializeViewSpec(viewSpec);
        }

        private static string SerializeViewSpec(ViewSpec viewSpec)
        {
            var sb = new StringBuilder();
            using (var writer = XmlWriter.Create(sb, new XmlWriterSettings { Indent = true, OmitXmlDeclaration = true }))
            {
                writer.WriteStartElement(@"view");
                viewSpec.WriteXml(writer);
                writer.WriteEndElement();
            }
            return sb.ToString();
        }

        private static string SerializeSettingsItem(object item)
        {
            var xmlSerializable = (IXmlSerializable)item;
            var sb = new StringBuilder();
            using (var writer = XmlWriter.Create(sb, new XmlWriterSettings { Indent = true, OmitXmlDeclaration = true }))
            {
                writer.WriteStartElement(item.GetType().Name);
                xmlSerializable.WriteXml(writer);
                writer.WriteEndElement();
            }
            return sb.ToString();
        }

        private static Type GetSettingsListItemType(Type listType)
        {
            var type = listType;
            while (type != null)
            {
                if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(SettingsListBase<>))
                    return type.GetGenericArguments()[0];
                type = type.BaseType;
            }
            return null;
        }

        private static object DeserializeSettingsItem(Type itemType, string xml)
        {
            if (!xml.TrimStart().StartsWith(@"<"))
            {
                throw new ArgumentException(LlmInstruction.SpaceSeparate(
                    @"Expected XML content but received:",
                    xml.Substring(0, Math.Min(50, xml.Length))));
            }

            using (var reader = XmlReader.Create(new StringReader(xml)))
            {
                reader.MoveToContent();
                var deserialize = itemType.GetMethod(@"Deserialize",
                    BindingFlags.Public | BindingFlags.Static,
                    null, new[] { typeof(XmlReader) }, null);
                if (deserialize == null)
                {
                    throw new InvalidOperationException(LlmInstruction.SpaceSeparate(
                        @"No static Deserialize(XmlReader) method found on:", itemType.Name));
                }
                return deserialize.Invoke(null, new object[] { reader });
            }
        }

        /// <summary>
        /// Returns the shared MCP temp directory, creating it if needed.
        /// Respects the SKYLINE_MCP_TMP_DIR environment variable.
        /// </summary>
        public static string GetMcpTmpDir()
        {
            string tmpDir = Environment.GetEnvironmentVariable(@"SKYLINE_MCP_TMP_DIR");
            if (string.IsNullOrEmpty(tmpDir))
            {
                tmpDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    @"Skyline", @"mcp", @"tmp");
            }
            Directory.CreateDirectory(tmpDir);
            return tmpDir;
        }

        /// <summary>
        /// Generates a timestamped file path in the MCP temp directory.
        /// Format: {prefix}-{sanitized_title}-{yyyyMMdd-HHmmss}{extension}
        /// </summary>
        public static string GetMcpTmpFilePath(string prefix, string title, string extension)
        {
            string safe = Regex.Replace(title ?? string.Empty, @"[^\w\-. ]", @"_").Trim();
            if (safe.Length > 50) safe = safe.Substring(0, 50);
            string timestamp = DateTime.Now.ToString(@"yyyyMMdd-HHmmss");
            return Path.Combine(GetMcpTmpDir(),
                string.Format(@"{0}-{1}-{2}{3}", prefix, safe, timestamp, extension));
        }

        /// <summary>
        /// Request-scoped diagnostic log. When enabled, tool methods can append
        /// timestamped lines that are returned to the caller in the response JSON.
        /// </summary>
        public class ToolLog
        {
            private readonly StringBuilder _sb = new StringBuilder();
            private readonly Stopwatch _stopwatch = Stopwatch.StartNew();

            public void Write(string message)
            {
                _sb.Append(_stopwatch.ElapsedMilliseconds.ToString().PadLeft(6));
                _sb.Append(@" ms  ");
                _sb.AppendLine(message);
            }

            public bool HasContent => _sb.Length > 0;

            public override string ToString()
            {
                return _sb.ToString();
            }
        }
    }
}
