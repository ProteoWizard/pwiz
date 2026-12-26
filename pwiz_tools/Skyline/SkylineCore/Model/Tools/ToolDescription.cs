/*
 * Original author: Daniel Broudy <daniel.broudy .at. gmail.com>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2012 University of Washington - Seattle, WA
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
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Xml;
using System.Xml.Schema;
using System.Xml.Serialization;
using Newtonsoft.Json;
using pwiz.Common.Collections;
using pwiz.Common.DataBinding;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Model.Tools
{

    // A common interface for returning the relevant string for Tool Macros
    public interface IToolMacroProvider
    {
        string DocumentFilePath { get; }
        string SelectedProteinName { get; }
        string SelectedPeptideSequence { get; }       
        string SelectedPrecursor { get; }
        string ResultNameCurrent { get; }
        string FindProgramPath(ProgramPathContainer programPathContainer);
    }

    [XmlRoot("ToolDescription")]
    public class ToolDescription : IXmlSerializable, IKeyContainer<string>
    {
        public const string EXT_INSTALL = ".zip";

        public static readonly ToolDescription EMPTY = new ToolDescription(string.Empty, string.Empty, string.Empty, string.Empty, false, string.Empty);

        public static bool IsWebPageCommand(string command)
        {
            return command.StartsWith(@"http:") || command.StartsWith(@"https:");
        }

        /// <summary>
        /// Supported extensions
        /// <para>Changes to this array require corresponding changes to the FileDialogFiltersAll call below</para>
        /// </summary>
        public static readonly string[] EXTENSIONS = { @".exe", @".com", @".pif", @".cmd", @".bat", @".py", @".pl" };

        public static bool CheckExtension(string path)
        {
            // Avoid Path.GetExtension() because it throws an exception for an invalid path
            return EXTENSIONS.Any(extension => PathEx.HasExtension(path, extension));
        }

        public ToolDescription(ToolDescription t)
            : this(t.Title, t.Command, t.Arguments, t.InitialDirectory, t.OutputToImmediateWindow, t.ReportTitle, t.ArgsCollectorDllPath, t.ArgsCollectorClassName, t.ToolDirPath, t.Annotations, t.PackageVersion, t.PackageIdentifier, t.PackageName, t.UpdateAvailable )
        {
            TitleTranslations = t.TitleTranslations;
            Hidden = t.Hidden;
        }

        public ToolDescription(string title, string command, string reportTitle)
            : this(title, command, string.Empty, string.Empty, false, reportTitle)
        {
        }

        public ToolDescription(string title, string command, string arguments, string initialDirectory,
                               bool outputToImmediateWindow, string reportTitle)
            : this( title,  command,  arguments,  initialDirectory,
                                outputToImmediateWindow,  reportTitle, string.Empty, string.Empty, null,new List<AnnotationDef>(), null, null, null)
        {            
        }

        public ToolDescription(string title, string command, string arguments, string initialDirectory,
                               bool outputToImmediateWindow, string reportTitle, string argsCollectorDllPath, 
                               string argsCollectorClassName, string toolDirPath, List<AnnotationDef> annotations, string packageVersion, string packageIdentifier, string packageName, bool updateAvailable = false )
        {
            Title = title;
            Command = command;
            Arguments = arguments ?? string.Empty;
            InitialDirectory = initialDirectory ?? string.Empty;
            OutputToImmediateWindow = outputToImmediateWindow;
            ReportTitle = reportTitle;
            ArgsCollectorDllPath = argsCollectorDllPath;
            ArgsCollectorClassName = argsCollectorClassName;
            ToolDirPath = toolDirPath;
            Annotations = annotations;
            PackageVersion = packageVersion;
            PackageIdentifier = packageIdentifier;
            PackageName = packageName;
            UpdateAvailable = updateAvailable;

            //Validate();  //Not immutable
        }

        public string GetKey()
        {
            return Title;
        }

        // CONSIDER: These properties get changed without being validated, which could result in an invalid ToolDescription
        public string Title { get; set; }
        public string Command { get; set; }
        public string Arguments { get; set; }
        public string InitialDirectory { get; set; }
        public bool OutputToImmediateWindow { get; set; }
        public string ReportTitle { get; set; }
        public string ArgsCollectorDllPath { get; set; }
        public string ArgsCollectorClassName { get; set; }
        public string ToolDirPath { get; set; }
        public List<AnnotationDef> Annotations { get; set; }
        public string PackageVersion { get; set; }
        public string PackageIdentifier { get; set; }
        public string PackageName { get; set; }
        public bool UpdateAvailable { get; set; }

        /// <summary>
        /// Translations of <see cref="Title"/> from an installed tool's tool.json, by culture name.
        /// The English <see cref="Title"/> stays the tool's key.
        /// </summary>
        public Dictionary<string, string> TitleTranslations { get; set; }

        /// <summary>
        /// Shown on the Tools menu only while Shift is held as the menu opens, like Help > Submit
        /// Error Report: a menu item from a tool.json for developers and testers, not for every user.
        /// </summary>
        public bool Hidden { get; set; }

        /// <summary>
        /// The text of the tool's menu item in the current user interface language.
        /// </summary>
        public string DisplayTitle
        {
            get
            {
                return new LocalizedText(Title) { Translations = TitleTranslations }.GetText(CultureInfo.CurrentUICulture);
            }
        }

        public bool IsWebPage { get { return IsWebPageCommand(Command); } }

        /// <summary>
        /// Whether the tool was installed somewhere other than the current user's Tools folder,
        /// as with a tool an administrator installed beside the shared user.config that the
        /// user's own settings merge from. The user can run such a tool but not change or remove
        /// it, because its files belong to that other installation.
        /// </summary>
        public bool IsReadOnly => !string.IsNullOrEmpty(ToolDirPath) &&
                                  !PathEx.SamePath(Path.GetDirectoryName(ToolDirPath), ToolDescriptionHelpers.GetToolsDirectory());

        // The most recent command line arguments generated by the tool
        private string _lastCommandLineArgsGenerated;

        public string PreviousCommandLineArgs
        {
            get
            {
                lock (this)
                {
                    return _lastCommandLineArgsGenerated;
                }
            }
            set
            {
                lock (this)
                {
                    _lastCommandLineArgsGenerated = value;
                }
            }
        }

        public string GetUrl(SrmDocument doc, IToolMacroProvider toolMacroProvider, IProgressMonitor progressMonitor)
        {
            if (!IsWebPage)
                return null;
            string url = Command;
            const string querySep = "?";
            const string paramSep = "&";
            if (!string.IsNullOrEmpty(Arguments))
            {
                string query = GetArguments(doc, toolMacroProvider, progressMonitor);
                if (query == null)
                    return null;

                url += (!url.Contains(querySep) ? querySep : paramSep) + query;
            }
            return url;
        }

        /// <summary>
        ///  Return a string that is the Arguments string with the macros replaced.
        /// </summary>
        /// <param name="doc"> Document for report data. </param>
        /// <param name="toolMacroProvider"> Interface to use to get the current macro values </param>
        /// <param name="progressMonitor">Progress monitor. </param>
        /// <returns> Arguments with macros replaced or null if one of the macros was missing 
        /// (eg. no selected peptide for $(SelPeptide) then the return value is null </returns>
        public string GetArguments(SrmDocument doc, IToolMacroProvider toolMacroProvider, IProgressMonitor progressMonitor)
        {
            return ToolMacros.ReplaceMacrosArguments(doc, toolMacroProvider, this, progressMonitor);
        }

        /// <summary>
        ///  Return a string that is the InitialDirectory string with the macros replaced.
        /// </summary>
        /// <param name="doc"> Document for report data. </param>
        /// <param name="toolMacroProvider"> Interface to use to get the current macro values </param>
        /// <param name="progressMonitor">Progress monitor. </param>
        /// <returns> InitialDirectory with macros replaced or null if one of the macros was missing 
        /// (eg. no document for $(DocumentDir) then the return value is null </returns>
        public string GetInitialDirectory(SrmDocument doc, IToolMacroProvider toolMacroProvider, IProgressMonitor progressMonitor)
        {
            return ToolMacros.ReplaceMacrosInitialDirectory(doc, toolMacroProvider, this, progressMonitor);
        }

        public string GetCommand(SrmDocument doc, IToolMacroProvider toolMacroProvider, IProgressMonitor progressMonitor)
        {
            return ToolMacros.ReplaceMacrosCommand(doc, toolMacroProvider, this, progressMonitor);            
        }
        

        public static bool EquivalentAnnotations(AnnotationDef existingAnnotation, AnnotationDef annotationDef)
        {
            // if both annotations are value lists, we want to ignore the values in their lists in the comparison
            if (existingAnnotation.Type.Equals(AnnotationDef.AnnotationType.value_list) &&
                annotationDef.Type.Equals(AnnotationDef.AnnotationType.value_list))
            {
                return Equals(existingAnnotation.ChangeItems(new string[0]),
                              annotationDef.ChangeItems(new string[0]));
            }

            return existingAnnotation.Equals(annotationDef);
        }

        public IWebHelpers WebHelpers { get; set; }
        public string ReportTempPath_toDelete { get; set; }

        #region Implementation of IXmlSerializable

        private  ToolDescription()
        {
        }

        public static ToolDescription Deserialize(XmlReader reader)
        {
            return reader.Deserialize(new ToolDescription());
        }

        private enum ATTR
        {
            title,
            command,
            arguments,
            initial_directory,
            output_to_immediate_window,
            report_title,
            argument_generated,
            argscollector_dll_path,
            argscollector_class_name,
            tool_dir_path,
            package_version,
            package_identifier,
            package_name,
            update_available,
            title_translations,
            hidden
        }
        
        private enum EL
        {
            annotation
        }

        private void Validate()
        {
            if (string.IsNullOrEmpty(Title))
                throw new InvalidDataException(ToolsResources.ToolDescription_Validate_Tools_must_have_a_title);
            if (string.IsNullOrEmpty(Command))
                throw new InvalidDataException(ToolsResources.ToolDescription_Validate_Tools_must_have_a_command_line);
        }

        public XmlSchema GetSchema()
        {
            return null;
        }

        public void ReadXml(XmlReader reader)
        {
            Title = reader.GetAttribute(ATTR.title);
            Command = reader.GetAttribute(ATTR.command);
            Arguments = reader.GetAttribute(ATTR.arguments) ?? string.Empty;
            InitialDirectory = reader.GetAttribute(ATTR.initial_directory) ?? string.Empty;
            OutputToImmediateWindow = reader.GetBoolAttribute(ATTR.output_to_immediate_window);
            ReportTitle = reader.GetAttribute(ATTR.report_title);
            PreviousCommandLineArgs = reader.GetAttribute(ATTR.argument_generated) ?? string.Empty;
            ArgsCollectorDllPath = reader.GetAttribute(ATTR.argscollector_dll_path) ?? string.Empty;
            ArgsCollectorClassName = reader.GetAttribute(ATTR.argscollector_class_name) ?? string.Empty;
            ToolDirPath = reader.GetAttribute(ATTR.tool_dir_path) ?? string.Empty;
            PackageVersion = reader.GetAttribute(ATTR.package_version) ?? string.Empty;
            PackageIdentifier = reader.GetAttribute(ATTR.package_identifier) ?? string.Empty;
            PackageName = reader.GetAttribute(ATTR.package_name) ?? string.Empty;
            UpdateAvailable = reader.GetBoolAttribute(ATTR.update_available);
            TitleTranslations = DeserializeTitleTranslations(reader.GetAttribute(ATTR.title_translations));
            Hidden = reader.GetBoolAttribute(ATTR.hidden);
            Annotations = new List<AnnotationDef>();
            if (!reader.IsEmptyElement)
            {
                reader.ReadStartElement();
                reader.ReadElementList(EL.annotation, Annotations);
                reader.ReadEndElement();
            }
            else
            {
                reader.Read();
            }
            Validate();
        }

        public void WriteXml(XmlWriter writer)
        {
            writer.WriteAttribute(ATTR.title, Title);
            writer.WriteAttribute(ATTR.command, Command);
            writer.WriteAttributeIfString(ATTR.arguments, Arguments);
            writer.WriteAttributeIfString(ATTR.initial_directory, InitialDirectory);
            writer.WriteAttribute(ATTR.output_to_immediate_window, OutputToImmediateWindow);
            writer.WriteAttributeIfString(ATTR.report_title, ReportTitle);
            writer.WriteAttributeIfString(ATTR.argument_generated, PreviousCommandLineArgs);
            writer.WriteAttributeIfString(ATTR.argscollector_dll_path, ArgsCollectorDllPath);
            writer.WriteAttributeIfString(ATTR.argscollector_class_name, ArgsCollectorClassName);
            writer.WriteAttributeIfString(ATTR.tool_dir_path, ToolDirPath);
            writer.WriteAttributeIfString(ATTR.package_version, PackageVersion);
            writer.WriteAttributeIfString(ATTR.package_identifier, PackageIdentifier);
            writer.WriteAttributeIfString(ATTR.package_name, PackageName);
            writer.WriteAttribute(ATTR.update_available, UpdateAvailable);
            // An attribute, not an element, because an older Skyline reading these settings
            // ignores attributes it does not know but fails on child elements.
            if (TitleTranslations != null && TitleTranslations.Count > 0)
                writer.WriteAttribute(ATTR.title_translations, JsonConvert.SerializeObject(TitleTranslations));
            // Written only when true. An older Skyline ignores it and shows the item.
            writer.WriteAttribute(ATTR.hidden, Hidden);
            writer.WriteElementList(EL.annotation, Annotations ?? new List<AnnotationDef>());
        }

        private static Dictionary<string, string> DeserializeTitleTranslations(string json)
        {
            if (string.IsNullOrEmpty(json))
                return null;
            Dictionary<string, string> translations;
            try
            {
                translations = JsonConvert.DeserializeObject<Dictionary<string, string>>(json);
            }
            catch (JsonException)
            {
                // A damaged settings file costs only the translations, and the tool keeps its English title
                return null;
            }
            if (translations == null)
                return null;
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var translation in translations.Where(translation => !string.IsNullOrEmpty(translation.Value)))
                result[translation.Key] = translation.Value;
            return result;
        }


        #endregion
        
        #region object overrides

        public override string ToString()
        {
            return Title;
        }

        public bool Equals(ToolDescription tool)
        {
            if (ReferenceEquals(null, tool)) return false;
            if (ReferenceEquals(this, tool)) return true;
            return (Equals(Title, tool.Title) &&
                    Equals(Command, tool.Command) &&
                    Equals(Arguments, tool.Arguments) &&
                    Equals(InitialDirectory, tool.InitialDirectory) &&
                    Equals(OutputToImmediateWindow, tool.OutputToImmediateWindow)) &&
                    Equals(ReportTitle, tool.ReportTitle) &&
                    Equals(ArgsCollectorDllPath, tool.ArgsCollectorDllPath) &&
                    Equals(ArgsCollectorClassName, tool.ArgsCollectorClassName) &&
                    Equals(ToolDirPath, tool.ToolDirPath) &&
                    Equals(PackageVersion, tool.PackageVersion) &&
                    Equals(PackageIdentifier, tool.PackageIdentifier) &&
                    Equals(PackageName, tool.PackageName) &&
                    Equals(Hidden, tool.Hidden) &&
                    TitleTranslationsEqual(TitleTranslations, tool.TitleTranslations);
        }

        /// <summary>
        /// No translations are the same null or empty, which is how they are saved.
        /// </summary>
        private static bool TitleTranslationsEqual(Dictionary<string, string> translations1, Dictionary<string, string> translations2)
        {
            int count = translations1?.Count ?? 0;
            if (count != (translations2?.Count ?? 0))
                return false;
            return count == 0 || translations1.All(translation =>
                translations2.TryGetValue(translation.Key, out var text) && Equals(translation.Value, text));
        }

        public override bool Equals(object obj)
        {
            return Equals(obj as ToolDescription);
        }

        public override int GetHashCode()
        {
            var hashCode = new HashCode();
            hashCode.Add(Title);
            hashCode.Add(Command);
            hashCode.Add(Arguments);
            hashCode.Add(InitialDirectory);
            hashCode.Add(OutputToImmediateWindow);
            hashCode.Add(ReportTitle);
            hashCode.Add(ArgsCollectorDllPath);
            hashCode.Add(ArgsCollectorClassName);
            hashCode.Add(ToolDirPath);
            hashCode.Add(PackageVersion);
            hashCode.Add(PackageIdentifier);
            hashCode.Add(PackageName);
            hashCode.Add(Hidden);
            hashCode.Add(TitleTranslations?.Count ?? 0);
            return hashCode.ToHashCode();
        }

        #endregion
    }

    // A ToolArgsCollector collects command line arguments for an external tool
    public interface IToolArgsCollector
    {      
        /// <summary>
        /// Returns the argument string to pass to a tool's command line
        /// </summary>
        /// <param name="report">The input report as a string</param>
        /// <param name="args">The arguments most recently generated by the tool</param>
        /// <returns></returns>
        string[] CollectArgs(string report, string[] args);
    }


    /// <summary>
    /// An exception to be thrown when a WebTool fails to open.
    /// </summary>
    public class WebToolException : UserMessageException
    {
        /// <summary>
        /// Returns an instance of WebToolException.
        /// An exception to be thrown when a WebTool fails to open.
        /// </summary>
        public WebToolException (string errorMessage, string link) : base(errorMessage)
        {
            _link = link;
            _errorMessage = errorMessage;
        }
        
        private readonly string _errorMessage;
        private readonly string _link;

        public string ErrorMessage
        {
            get { return _errorMessage; }
        }

        public string Link
        {
            get { return _link; }
        }
    }

    public class ToolExecutionException : UserMessageException
    {
        public ToolExecutionException(string message) : base(message){}

        public ToolExecutionException(string message, Exception innerException) : base(message, innerException){}
    }

    public class ToolDeprecatedException : UserMessageException
    {
        public ToolDeprecatedException(string message) : base(message) { }

        public ToolDeprecatedException(string message, Exception innerException) : base(message, innerException) { }
    }

    public static class ToolDescriptionHelpers
    {
        /// <summary>
        ///  A helper function that generates the report with reportTitle from the SrmDocument.
        ///  Throws an error if the reportSpec no longer exists in Settings.Default.
        /// </summary>
        /// <param name="doc">Document to create the report from.</param>
        /// <param name="reportTitle">Title of the reportSpec to make a report from.</param>
        /// <param name="toolTitle">Title of tool for exception error message.</param>
        /// <param name="progressMonitor">Progress monitor.</param>
        /// <param name="writer">TextWriter that the report should be written to.</param>
        /// <returns> Returns a string representation of the ReportTitle report, or throws an error that the reportSpec no longer exist. </returns>
        public static void GetReport(SrmDocument doc, string reportTitle, string toolTitle, IProgressMonitor progressMonitor, TextWriter writer)
        {
            var container = new MemoryDocumentContainer();
            container.SetDocument(doc, container.Document);
            var dataSchema = new SkylineDataSchema(container, DataSchemaLocalizer.INVARIANT);
            var rowFactories = RowFactories.GetRowFactories(CancellationToken.None, dataSchema);
            IProgressStatus status =
                new ProgressStatus(string.Format(Resources.ReportSpec_ReportToCsvString_Exporting__0__report,
                    reportTitle));
            progressMonitor.UpdateProgress(status);
            using var memoryStream = new MemoryStream();
            var rowItemExporter =
                ReportExporters.ForSeparator(DataSchemaLocalizer.INVARIANT, TextUtil.SEPARATOR_CSV);
            rowFactories.ExportReport(memoryStream, PersistedViews.ExternalToolsGroup.Id.ViewName(reportTitle), rowItemExporter, progressMonitor, ref status);
            using var reader = new StreamReader(new MemoryStream(memoryStream.ToArray()));
            writer.Write(reader.ReadToEnd());
        }

        /// <summary>
        /// Throws a <see cref="ToolExecutionException"/> if annotations the tool needs are missing, or are not used in the document.
        /// </summary>
        public static void VerifyAnnotations(ToolDescription toolDesc, SrmDocument document)
        {
            var missingAnnotations = new List<string>();
            var uncheckedAnnotations = new List<string>();
            foreach (AnnotationDef annotationDef in toolDesc.Annotations)
            {
                AnnotationDef existingAnnotation;
                if (!Settings.Default.AnnotationDefList.TryGetValue(annotationDef.GetKey(), out existingAnnotation))
                {
                    missingAnnotations.Add(annotationDef.GetKey());
                }
                else
                {
                    existingAnnotation = document.Settings.DataSettings.AnnotationDefs.FirstOrDefault(
                        a => Equals(a.GetKey(), annotationDef.GetKey()));
                    // Assume annotations are equivalent, if they exist in the document, based on the
                    // test above in the if () clause
                    if (existingAnnotation == null)
                        uncheckedAnnotations.Add(annotationDef.GetKey());
                }
            }

            if (missingAnnotations.Count != 0)
            {
                throw new ToolExecutionException(TextUtil.LineSeparate(Resources.ToolDescription_VerifyAnnotations_This_tool_requires_the_use_of_the_following_annotations_which_are_missing_or_improperly_formatted,
                                                                  string.Empty,
                                                                  TextUtil.LineSeparate(missingAnnotations),
                                                                  string.Empty,
                                                                  Resources.ToolDescription_VerifyAnnotations_Please_re_install_the_tool_and_try_again_));

            }

            if (uncheckedAnnotations.Count != 0)
            {
                throw new ToolExecutionException(TextUtil.LineSeparate(Resources.ToolDescription_VerifyAnnotations_This_tool_requires_the_use_of_the_following_annotations_which_are_not_enabled_for_this_document,
                                                                 string.Empty,
                                                                 TextUtil.LineSeparate(uncheckedAnnotations),
                                                                 string.Empty,
                                                                 Resources.ToolDescription_VerifyAnnotations_Please_enable_these_annotations_and_fill_in_the_appropriate_data_in_order_to_use_the_tool_));
            }
        }

        /// <summary>
        /// The text of a web page which, once opened, posts a report to a link.
        /// </summary>
        public static string GetPostPage(string link, string report)
        {
            return string.Format(
@"<script type=""text/javascript"">
function submitForm()
{{
    document.getElementById(""my_form"").submit();
}}
window.onload = submitForm;
</script>
<form id=""my_form"" action=""{0}"" method=""post"" style=""visibility: hidden;"">
<textarea name=""SkylineReport"">{1}</textarea>
</form>",
                link, WebUtility.HtmlEncode(report));
        }


        private static string LimitDirectoryNameLength()
        {
            // N.B. this is only unique per test and culture, not per parallel test client, and not even
            // per test: shortening means different tests can land in one directory. So the parallel work
            // queue checks a test out against the directory names it will use rather than against the
            // test itself, and hands out no two tests that would meet in one of them. See
            // QueuedTestInfo.RequiredToolsDirectories in TestRunner (issue 4447).
            return PathEx.GetTestDirectoryName(ProgramContext.TestName, Thread.CurrentThread.CurrentCulture.Name);
        }

        /// <summary>
        /// Get a name for the Skyline Tools directory - if we are running a test, make that name unique to the test in case tests are executing in parallel.
        /// It sits beside the user's settings, since those name the tools in it: beside the executable for a user who
        /// owns the installation folder, and under %LOCALAPPDATA% for one who cannot install anything there.
        /// </summary>
        public static string GetToolsDirectory()
        {
            var skylineDirPath = PortableSettingsProvider.GetDefaultConfigFolder();
            // Use a unique tools path when running tests to allow tests to run in parallel
            // ReSharper disable once AssignNullToNotNullAttribute
            var tools = GetToolsDirectoryBasis(); // Helps catch Unicode path issues on Windows
            return Path.Combine(skylineDirPath, ProgramContext.UnitTest ? $@"{tools}_{LimitDirectoryNameLength()}" : $@"{tools}");
        }

        /// <summary>
        /// The folder of what installed tools share and Skyline downloads for them from a source it
        /// trusts, such as a .NET runtime, one subfolder for each kind. Beside the Tools folder,
        /// where it is no tool's own folder.
        /// </summary>
        public static string GetSharedToolFilesDirectory()
        {
            return GetToolsDirectory() + @"Shared";
        }

        public static string GetToolsDirectoryBasis()
        {
            return (ProgramContext.UnitTest && !ProgramContext.DoNotTestUnicodeHandling) ? @"Tööls" : @"Tools"; // Helps catch Unicode path issues on Windows
        }

        /// <summary>
        /// Gets the current installation directory, where we would expect to find Tools directory etc
        /// </summary>
        public static string GetSkylineInstallationPath()
        {
            var skylinePath = Assembly.GetExecutingAssembly().Location;
            Assume.IsFalse(string.IsNullOrEmpty(skylinePath), @"Could not determine Skyline installation location");
            var skylineDirPath = Path.GetDirectoryName(skylinePath);
            Assume.IsFalse(string.IsNullOrEmpty(skylineDirPath), @"Could not determine Skyline installation directory name");
            return skylineDirPath;
        }
    }
}
