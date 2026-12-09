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
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using System.Xml.Serialization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using pwiz.Common.Collections;
using pwiz.Common.DataBinding;
using pwiz.Common.DataBinding.Internal;
using pwiz.Common.DataBinding.Layout;
using pwiz.Common.SystemUtil;
using pwiz.Common.SystemUtil.PInvoke;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.ElementLocators;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Ui;
using pwiz.Skyline.Util;
using pwiz.Skyline.Util.Extensions;
using SkylineTool;
using JSON_RPC = SkylineTool.JsonToolConstants.JSON_RPC;

namespace pwiz.Skyline.Model.Tools
{
    /// <summary>
    /// The JSON-RPC named pipe server for <see cref="IJsonToolService"/>, with every method that needs
    /// only the open document: reports, locations, settings lists, document settings and the MCP
    /// connection. A Skyline user interface derives from it, tells it the document (<see cref="Document"/>,
    /// <see cref="DocumentFilePath"/>, <see cref="ModeUI"/>, <see cref="HasUnsavedChanges"/>), implements
    /// <see cref="IJsonToolService"/> and adds the methods that drive its windows. Requests are dispatched
    /// by name to the public methods of the derived class.
    /// </summary>
    public abstract class JsonToolService : IDisposable
    {
        /// <summary>
        /// Shared Newtonsoft.Json settings configured with snake_case naming.
        /// Used for POCO serialization/deserialization in the dispatch layer so
        /// PascalCase C# properties map to snake_case JSON keys.
        /// </summary>
        private static readonly JsonSerializerSettings _snakeCaseSettings =
            new JsonSerializerSettings
            {
                ContractResolver = new DefaultContractResolver
                {
                    NamingStrategy = new SnakeCaseNamingStrategy()
                }
            };

        private static readonly JsonSerializer _snakeCaseSerializer = JsonSerializer.Create(_snakeCaseSettings);

        // ===== Client-disconnect cancellation =====

        // The cancellation of the request being served ON THIS THREAD. Thread-local, not one field for the server,
        // because the server assumes it is called in a multi-threaded way: several clients may be in flight at once,
        // and cancelling one must not touch the others. Each request installs its own source (and disposes it when it
        // finishes); everything the request builds carries the token, so the whole call tree can be abandoned when
        // that one client disconnects.
        private static readonly ThreadLocal<CancellationTokenSource> _requestCancellation =
            new ThreadLocal<CancellationTokenSource>();

        // How often the watchdog peeks the pipe while a request is in flight: free enough to run continuously, quick
        // enough that a client which gave up does not wait noticeably for the server to notice it is gone.
        private const int DISCONNECT_POLL_MILLIS = 200;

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

        private readonly string _pipeName;
        private volatile string _pipeAddress;
        private NamedPipeServerStream _firstPipe;
        private readonly Thread _serverThread;
        private readonly Dictionary<string, MethodInfo> _methods;
        private volatile bool _stopping;
        private readonly ManualResetEventSlim _responseSent = new ManualResetEventSlim(true);
        private ToolLog _currentLog;

        /// <summary>
        /// The server needs only the name the legacy tool service and it derive their pipe names from,
        /// so it can be started before any window exists.
        /// </summary>
        protected JsonToolService(string toolServiceName)
        {
            _pipeName = JsonToolConstants.GetJsonPipeName(toolServiceName);
            _serverThread = new Thread(ServerLoop) { IsBackground = true };

            // Build the method dictionary from IJsonToolService, mapped to implementations on the
            // derived class (GetType is the derived type even here). Supports typed parameters and
            // return values.
            _methods = typeof(IJsonToolService).GetMethods()
                .ToDictionary(m => m.Name, m => GetType().GetMethod(m.Name,
                    m.GetParameters().Select(p => p.ParameterType).ToArray()));
        }

        public string PipeName { get { return _pipeName; } }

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
        /// The running Skyline, which the verbs on its windows, menus, grids and undo act through. Read once per
        /// request: a user interface may hand out one bound to the request being served, so it can cancel it.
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

        /// <summary>Where a report export reports its progress.</summary>
        protected virtual IProgressMonitor ProgressMonitor
        {
            get { return new SilentProgressMonitor(RequestCancellation); }
        }

        /// <summary>The open document, or an error that tells the caller there is none.</summary>
        protected virtual SrmDocument RequireDocument()
        {
            return Document ?? throw new InvalidOperationException(new LlmInstruction(
                @"No document is open. Open or create a document first."));
        }

        /// <summary>The cancellation of the request being served on the calling thread, or
        /// <see cref="CancellationToken.None"/> when the caller is not a request (in-process, no client to
        /// disconnect). Every method reads this FIRST and hands it to whatever it builds, so the token travels
        /// with the work instead of being looked up from a static deep inside it.
        ///
        /// <para>Only meaningful on the thread serving the request. Read from anywhere else - a UI thread, a
        /// worker a verb spun up - it quietly returns None, and the work it guards would silently become
        /// uncancellable. Only the verbs may read it; everything deeper takes the token as a parameter.</para></summary>
        protected static CancellationToken RequestCancellation =>
            _requestCancellation.Value?.Token ?? CancellationToken.None;

        // ===== Server lifetime =====

        /// <summary>
        /// Creates the pipe before returning, so <see cref="WriteConnectionInfo"/> after it knows whether
        /// there is one. If no pipe can be created, says why on the error output and serves nothing.
        /// </summary>
        public void Start()
        {
            try
            {
                _firstPipe = JsonPipeMessages.CreateFirstServerStream(_pipeName, out string pipeAddress);
                _pipeAddress = pipeAddress;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return;
            }
            _serverThread.Start();
        }

        /// <summary>
        /// Waits until the request being served, if any, has had its response written: a request that closes
        /// Skyline, like dismissing its save-changes prompt, still gets its answer before the process ends.
        /// </summary>
        public bool WaitForResponseSent(int timeoutMillis)
        {
            return _responseSent.Wait(timeoutMillis);
        }

        public void Dispose()
        {
            _stopping = true;
            // Connect to unblock WaitForConnection, then close
            if (_pipeAddress != null)
            {
                try
                {
                    using var client = new NamedPipeClientStream(@".", _pipeAddress, PipeDirection.InOut);
                    client.Connect(500);
                }
                catch
                {
                    // Expected when shutting down
                }
            }
            DeleteConnectionInfo();
        }

        public void WriteConnectionInfo()
        {
            if (_pipeAddress == null)
                return; // No pipe for a connection to use; Start said why
            string dir = JsonToolConstants.GetConnectionDirectory();
            Directory.CreateDirectory(dir);
            var info = new
            {
                pipe_name = _pipeName,
                process_id = Process.GetCurrentProcess().Id,
                connected_at = DateTime.UtcNow.ToString(@"o"),
                skyline_version = Install.ProgramNameAndVersion
            };
            File.WriteAllText(JsonToolConstants.GetConnectionFilePath(_pipeName),
                JsonConvert.SerializeObject(info, Newtonsoft.Json.Formatting.Indented));

            // Clean up stale files from dead instances
            CleanupStaleConnectionFiles(dir);
        }

        public string HandleRequest(byte[] requestBytes)
        {
            int id = 0;
            try
            {
                string json = Encoding.UTF8.GetString(requestBytes);
                var request = JsonConvert.DeserializeObject<JsonRpcRequest>(json);
                if (request?.Method == null)
                {
                    return SerializeError(
                        new JsonRpcException(JsonToolConstants.ERROR_INVALID_REQUEST,
                            @"Invalid JSON-RPC request: missing method"),
                        id, JsonToolConstants.ERROR_INVALID_REQUEST);
                }
                id = request.Id;
                JToken[] args = request.Params ?? Array.Empty<JToken>();

                _currentLog = request.Log ? new ToolLog() : null;

                try
                {
                    object result = Dispatch(request.Method, args);
                    return SerializeResult(result, id);
                }
                finally
                {
                    _currentLog = null;
                }
            }
            catch (JsonReaderException ex)
            {
                return SerializeError(ex, id, JsonToolConstants.ERROR_PARSE);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                return SerializeError(ex.InnerException, id, GetErrorCode(ex.InnerException));
            }
            catch (Exception ex)
            {
                return SerializeError(ex, id, GetErrorCode(ex));
            }
        }

        // ===== IJsonToolService methods that need only the document =====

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
            WriteConnectionInfo();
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
            var rowFactories = RowFactories.GetRowFactories(CancellationToken.None, CreateDataSchema(localizer));
            var viewName = FindReportViewName(reportName);
            WriteReport(filePath, localizer, (stream, exporter, monitor) =>
            {
                IProgressStatus status = new ProgressStatus(string.Empty);
                rowFactories.ExportReport(stream, viewName, exporter, monitor, ref status);
            });
            return BuildReportMetadata(filePath, reportName);
        }

        public ReportMetadata ExportReportFromDefinition(ReportDefinition definition, string filePath, string culture)
        {
            var localizer = ParseCulture(culture);
            var dataSchema = CreateDataSchema(localizer);
            var viewSpecLayout = ResolveReportDefinition(definition, dataSchema);
            var viewSpec = viewSpecLayout.ViewSpec;
            var layout = GetReportLayout(definition, viewSpecLayout);
            var rowFactories = RowFactories.GetRowFactories(CancellationToken.None, dataSchema);
            WriteReport(filePath, localizer, (stream, exporter, monitor) =>
            {
                IProgressStatus status = new ProgressStatus(string.Empty);
                rowFactories.ExportReport(stream, viewSpec, layout, exporter, monitor, ref status);
            });
            Log(string.Format(@"Exported report to {0}", filePath));
            return BuildReportMetadata(filePath, viewSpec.Name ?? JsonToolConstants.DEFAULT_REPORT_NAME);
        }

        public ReportRowsResult GetReportRows(string reportName, int offset, int count,
            string[] columns, ReportFilter[] filter, bool includeMaxLength, string culture)
        {
            ValidateWindow(offset, count);
            var localizer = ParseCulture(culture);
            var dataSchema = CreateDataSchema(localizer);
            var rowFactories = RowFactories.GetRowFactories(CancellationToken.None, dataSchema);

            var viewName = FindReportViewName(reportName);
            var viewSpecList = Settings.Default.PersistedViews.GetViewSpecList(viewName.GroupId);
            var viewSpec = viewSpecList.GetView(viewName.Name);
            var layout = viewSpecList.GetViewLayouts(viewName.Name).DefaultLayout;

            if (filter != null && filter.Length > 0)
                viewSpec = ApplyFilterToNamedReport(viewSpec, filter, dataSchema);

            return MaterializeReportRows(viewSpec, layout, rowFactories, dataSchema,
                offset, count, includeMaxLength, columns, reportName, localizer);
        }

        public ReportRowsResult GetReportFromDefinitionRows(ReportDefinition definition,
            int offset, int count, bool includeMaxLength, string culture)
        {
            ValidateWindow(offset, count);
            var localizer = ParseCulture(culture);
            var dataSchema = CreateDataSchema(localizer);
            var rowFactories = RowFactories.GetRowFactories(CancellationToken.None, dataSchema);

            var viewSpecLayout = ResolveReportDefinition(definition, dataSchema);
            var viewSpec = viewSpecLayout.ViewSpec;
            var layout = GetReportLayout(definition, viewSpecLayout);

            string reportName = viewSpec.Name ?? JsonToolConstants.DEFAULT_REPORT_NAME;
            return MaterializeReportRows(viewSpec, layout, rowFactories, dataSchema,
                offset, count, includeMaxLength, null, reportName, localizer);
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
            _currentLog?.Write(message);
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

        // ===== Transport =====

        private void ServerLoop()
        {
            // Elsewhere than Windows the pipe is a Unix domain socket, which stops listening when its last
            // server instance is disposed, resetting a client that connected just then: one making its next
            // call right after its last. So there the next instance is created as soon as a client connects,
            // and a client that comes while another is served waits its turn.
            NamedPipeServerStream nextPipe = _firstPipe;
            _firstPipe = null;
            try
            {
                while (!_stopping)
                    ServeOneConnection(ref nextPipe);
            }
            finally
            {
                nextPipe?.Dispose();
            }
        }

        private void ServeOneConnection(ref NamedPipeServerStream nextPipe)
        {
            try
            {
                using var pipe = nextPipe ?? JsonPipeMessages.CreateServerStream(_pipeAddress);
                nextPipe = null;
                pipe.WaitForConnection();
                if (_stopping)
                    return;
                if (!OperatingSystem.IsWindows())
                    nextPipe = JsonPipeMessages.CreateServerStream(_pipeAddress);

                // Handle requests on this connection until client disconnects
                while (pipe.IsConnected && !_stopping)
                {
                    try
                    {
                        var requestBytes = JsonPipeMessages.Read(pipe, CancellationToken.None);
                        if (requestBytes.Length == 0)
                            break;

                        _responseSent.Reset();
                        try
                        {
                            var responseJson = HandleRequestWatchingForDisconnect(pipe, requestBytes);
                            var responseBytes = Encoding.UTF8.GetBytes(responseJson);
                            JsonPipeMessages.Write(pipe, responseBytes);
                        }
                        finally
                        {
                            _responseSent.Set();
                        }
                    }
                    catch (IOException)
                    {
                        break; // Client disconnected
                    }
                }
            }
            catch (Exception)
            {
                if (!_stopping)
                    Thread.Sleep(100); // Brief pause before retrying
            }
        }

        /// <summary>
        /// Serves one request with a fresh cancellation, watching the pipe for the whole call so a client that gives
        /// up and disconnects abandons it. Without this the server thread stays parked in a long verb (a document
        /// load riding its progress dialog) and - being the single instance's only thread - nothing else can get in,
        /// not even the request that would cancel the dialog.
        /// </summary>
        private string HandleRequestWatchingForDisconnect(NamedPipeServerStream pipe, byte[] requestBytes)
        {
            using var cancellation = new CancellationTokenSource();
            // The watchdog runs on ANOTHER thread, so it is given the source directly rather than reading it below.
            var watchdog = new Thread(() => WatchForDisconnect(pipe, cancellation))
            {
                Name = @"JsonToolServerDisconnectWatchdog-" + _pipeName,
                IsBackground = true
            };
            watchdog.Start();
            try
            {
                // Publish it for this thread: the verbs read it (RequestCancellation) and hand it to every element
                // they build. Set and cleared inside the try/finally, so a verb that throws leaves nothing behind.
                _requestCancellation.Value = cancellation;
                return HandleRequest(requestBytes);
            }
            finally
            {
                _requestCancellation.Value = null;
                // Cancelling is ALSO how the watchdog is told the request is over - on every path, not just a
                // disconnect. Nothing reads the token by now (the call has returned), so cancelling it costs nothing
                // and saves a second signal. Then WAIT for the watchdog before the source is disposed: it may be in
                // the middle of cancelling, and cancelling a disposed source throws, on a thread with no one to catch it.
                cancellation.Cancel();
                watchdog.Join();
            }
        }

        // Peeks the pipe until the client goes away (abandoning the request) or the request ends - which the request
        // thread signals by cancelling the source, so this parks on the token itself and wakes the moment either
        // happens. Takes the source as an argument: it runs on its own thread, so it cannot read the request thread's
        // thread-local.
        private static void WatchForDisconnect(NamedPipeServerStream pipe, CancellationTokenSource cancellation)
        {
            while (!cancellation.Token.WaitHandle.WaitOne(DISCONNECT_POLL_MILLIS))
            {
                if (IsClientConnected(pipe))
                    continue;
                cancellation.Cancel();
                return;
            }
        }

        // Reliable "client still connected" check for a server thread busy in a verb (no read in progress).
        // NamedPipeServerStream.IsConnected does not detect a disconnect without I/O, so on Windows peek the
        // pipe - PeekNamedPipe returns false once the client has closed its end. Elsewhere there is no peek,
        // and IsConnected is the best there is.
        private static bool IsClientConnected(NamedPipeServerStream pipe)
        {
            try
            {
                if (!pipe.IsConnected)
                    return false;
                if (!OperatingSystem.IsWindows())
                    return true;
                var handle = pipe.SafePipeHandle;
                if (handle.IsInvalid || handle.IsClosed)
                    return false;
                return Kernel32.PeekNamedPipe(handle.DangerousGetHandle(),
                    IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception)
            {
                return false; // A dead handle is a dead client
            }
        }

        private object Dispatch(string method, JToken[] args)
        {
            if (!_methods.TryGetValue(method, out var methodInfo) || methodInfo == null)
            {
                throw new JsonRpcException(JsonToolConstants.ERROR_METHOD_NOT_FOUND,
                    LlmInstruction.SpaceSeparate(@"Unknown method:", method));
            }

            var parameters = methodInfo.GetParameters();
            int requiredCount = parameters.Count(p => !p.HasDefaultValue);
            if (args.Length < requiredCount)
            {
                throw new JsonRpcException(JsonToolConstants.ERROR_INVALID_PARAMS,
                    LlmInstruction.Format(@"{0} requires at least {1} argument(s)",
                        method, requiredCount.ToString()));
            }

            var invokeArgs = new object[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                if (i >= args.Length)
                    invokeArgs[i] = parameters[i].DefaultValue;
                else
                    invokeArgs[i] = ConvertArg(args[i], parameters[i].ParameterType);
            }

            return methodInfo.Invoke(this, invokeArgs);
        }

        private static object ConvertArg(JToken token, Type targetType)
        {
            if (token == null || token.Type == JTokenType.Null)
                return null;
            if (targetType == typeof(string))
                return token.Type == JTokenType.String ? token.Value<string>() : token.ToString();
            return token.ToObject(targetType, _snakeCaseSerializer);
        }

        private string SerializeResult(object result, int id)
        {
            var response = new JsonRpcResponse
            {
                Result = result,
                Id = id,
                Log = _currentLog?.HasContent == true ? _currentLog.ToString() : null,
            };
            return JsonConvert.SerializeObject(response, _snakeCaseSettings);
        }

        private string SerializeError(Exception ex, int id, int code)
        {
            var response = new JsonRpcResponse
            {
                Error = new JsonRpcError { Code = code, Message = ex.Message },
                Id = id,
                Log = _currentLog?.HasContent == true ? _currentLog.ToString() : null,
            };
            return JsonConvert.SerializeObject(response);
        }

        private static int GetErrorCode(Exception ex)
        {
            if (ex is JsonRpcException rpcEx)
                return rpcEx.Code;
            if (ex is ArgumentException || ex is FormatException)
                return JsonToolConstants.ERROR_INVALID_PARAMS;
            return JsonToolConstants.ERROR_INTERNAL;
        }

        private void DeleteConnectionInfo()
        {
            try
            {
                string path = JsonToolConstants.GetConnectionFilePath(_pipeName);
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Ignore cleanup errors
            }
        }

        private static void CleanupStaleConnectionFiles(string dir)
        {
            foreach (string file in Directory.GetFiles(dir,
                JsonToolConstants.CONNECTION_FILE_PREFIX + @"*" + JsonToolConstants.CONNECTION_FILE_EXT))
            {
                try
                {
                    string json = File.ReadAllText(file);
                    var obj = JsonConvert.DeserializeAnonymousType(json, new { process_id = 0 });
                    int pid = obj.process_id;
                    if (!IsSkylineProcess(pid))
                        File.Delete(file);
                }
                catch
                {
                    // Ignore parse/access errors
                }
            }
        }

        private static bool IsSkylineProcess(int processId)
        {
            try
            {
                var process = Process.GetProcessById(processId);
                // "dotnet" is Skyline started as "dotnet SkylineAvalonia.dll", as it is on a platform its
                // build made no executable for
                return ProgramContext.FunctionalTest ||
                       process.ProcessName.StartsWith(@"Skyline", StringComparison.OrdinalIgnoreCase) ||
                       process.ProcessName.Equals(@"dotnet", StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException)
            {
                return false;
            }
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
        private void WriteReport(string filePath, DataSchemaLocalizer localizer,
            Action<Stream, IReportExporter, IProgressMonitor> export)
        {
            var exporter = ReportExporters.ForFilenameExtension(localizer, Path.GetExtension(filePath), TextUtil.EXT_CSV);
            DirectoryEx.CreateForFilePath(filePath);
            using var saver = new FileSaver(filePath, true);
            if (!saver.CanSave())
                throw new IOException(LlmInstruction.SpaceSeparate(@"Cannot write to", filePath));
            export(saver.Stream, exporter, ProgressMonitor);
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
            string reportName, DataSchemaLocalizer localizer)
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
                    enumerator = viewInfo.GetStreamingRowItemEnumerator(CancellationToken.None, rowSource);
                    totalLong = enumerator?.Length;
                }
                if (enumerator == null)
                {
                    var reportResults = SynchronousQuery.GetReportResults(CancellationToken.None, viewInfo, layout, rowSource);
                    enumerator = new RowItemList(reportResults.RowItems)
                    {
                        ItemProperties = reportResults.ItemProperties
                    };
                    totalLong = reportResults.RowItems.Count;
                }
                layout?.ApplyFormats(enumerator.ColumnFormats);

                int? knownTotal = null;
                if (totalLong.HasValue)
                    knownTotal = totalLong.Value > int.MaxValue ? int.MaxValue : (int)totalLong.Value;
                return BuildReportRowsResult(enumerator, localizer, offset, count,
                    includeMaxLength, requestedColumns, reportName, knownTotal);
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

        // ===== JSON-RPC 2.0 request/response POCOs for typed deserialization =====

        private class JsonRpcRequest
        {
            [JsonProperty(nameof(JSON_RPC.method))]
            public string Method { get; set; }
            [JsonProperty(nameof(JSON_RPC.@params))]
            public JToken[] Params { get; set; }
            [JsonProperty(nameof(JSON_RPC.id))]
            public int Id { get; set; }
            [JsonProperty(nameof(JSON_RPC._log))]
            public bool Log { get; set; }
        }

        private class JsonRpcResponse
        {
            [JsonProperty(nameof(JSON_RPC.jsonrpc))]
            public string Jsonrpc { get; set; } = JsonToolConstants.JSONRPC_VERSION;
            [JsonProperty(nameof(JSON_RPC.result))]
            public object Result { get; set; }
            [JsonProperty(nameof(JSON_RPC.error))]
            public JsonRpcError Error { get; set; }
            [JsonProperty(nameof(JSON_RPC.id))]
            public int Id { get; set; }
            [JsonProperty(nameof(JSON_RPC._log), NullValueHandling = NullValueHandling.Ignore)]
            public string Log { get; set; }

            // JSON-RPC 2.0: result present only on success, error present only on failure
            public bool ShouldSerializeResult() { return Error == null; }
            public bool ShouldSerializeError() { return Error != null; }
        }

        private class JsonRpcError
        {
            [JsonProperty(nameof(JSON_RPC.code))]
            public int Code { get; set; }
            [JsonProperty(nameof(JSON_RPC.message))]
            public string Message { get; set; }
        }

        private class JsonRpcException : Exception
        {
            public int Code { get; }
            public JsonRpcException(int code, string message) : base(message) { Code = code; }
        }

        /// <summary>
        /// Request-scoped diagnostic log. When enabled, tool methods can append
        /// timestamped lines that are returned to the caller in the response JSON.
        /// </summary>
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

        private class ToolLog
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
