/*
 * Original author: Brian Pratt <bspratt .at. proteinms dot net>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2020 University of Washington - Seattle, WA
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


//
// Performs custom code inspections that ReSharper can't, particularly in generated code which ReSharper ignores by design.
// 


using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using System.Xml.Linq;
using AssortResources;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.DataBinding.Controls.Editor;
using pwiz.Common.SystemUtil;
using pwiz.Common.SystemUtil.PInvoke;
using pwiz.Skyline;
using pwiz.Skyline.Controls;
using pwiz.Skyline.Controls.Databinding;
using pwiz.Skyline.Controls.Graphs;
using pwiz.Skyline.Controls.GroupComparison;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model;
using pwiz.Skyline.UtilUI;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineTestUtil;
using TestRunnerLib.PInvoke;
using Environment = System.Environment;

namespace pwiz.SkylineTest
{
    /// <summary>
    /// Inspect files by mask, searching for prohibited or required strings.
    /// </summary>
    [TestClass]
    public class CodeInspectionTest : AbstractUnitTest
    {

        [TestMethod]
        public void CodeInspection()
        {

            // Looking for uses of MessageBox where we should really be using MessageDlg
            const string runDlgOkDlgExemptionComment = @"// Purposely using RunUI instead of OkDialog here";
            AddTextInspection(@"*.cs", // Examine files with this mask
                Inspection.Forbidden, // This is a test for things that should NOT be in such files
                Level.Error, // Any failure is treated as an error, and overall test fails
                null,  // There are no parts of the codebase that should skip this check
                "AbstractFunctionalTest", // Only files containing this string get inspected for this
                @"RunUI\(.*(Ok|Cancel)Dialog[^_].*", // Forbidden pattern - match RunUI(()=>foo.OkDialog()), RunUI(foo.CancelDialog) etc
                true, // Pattern is a regular expression
                @"use OkDialog() or CancelDialog() instead of RunUI() to close dialogs in a test - this waits for the dialog to actually close, which avoids race conditions e.g. ""OkDialog(colDlg, colDlg.CancelDialog)"" instead of ""RunUI(() => colDlg.CancelDialog())"". If this really is a legitimate use (to test error handling etc) add this comment to the offending line: '" + runDlgOkDlgExemptionComment + @"'", // Explanation for prohibition, appears in report
                runDlgOkDlgExemptionComment); // There are one or two legitimate uses of this, look for this comment and ignore the violation when found

            // Looking for uses of MessageBox where we should really be using MessageDlg
            const string messageBoxExemptionComment = @"// Purposely using MessageBox here";
            AddTextInspection(@"*.cs", // Examine files with this mask
                Inspection.Forbidden, // This is a test for things that should NOT be in such files
                Level.Error, // Any failure is treated as an error, and overall test fails
                NonSkylineDirectories(), // We only care about this in Skyline code
                string.Empty, // No file content required for inspection
                @"MessageBox.Show", // Forbidden pattern
                false, // Pattern is not a regular expression
                @"use MessageDlg.Show instead - this ensures proper interaction with automated tests, small molecule interface operation, and other enhancements. If this really is a legitimate use add this comment to the offending line: '" + messageBoxExemptionComment + @"'", // Explanation for prohibition, appears in report
                messageBoxExemptionComment); // There are one or two legitimate uses of this, look for this comment and ignore the violation when found

            // Looking for model code writing to the console. The model does not know whether the Skyline window or
            // SkylineCmd is above it, so it reports through IProgressMonitor or by throwing, and its caller decides
            // how the user sees that.
            const string consoleExemptionComment = @"// Purposely using Console here";
            AddTextInspection(@"*.cs", // Examine files with this mask
                Inspection.Forbidden, // This is a test for things that should NOT be in such files
                Level.Error, // Any failure is treated as an error, and overall test fails
                null, // There are no parts of the codebase that should skip this check
                @"namespace pwiz.Skyline.Model", // Only files containing this string get inspected for this
                @"^(?!\s*//).*\bConsole\.(Write|WriteLine|Out|Error|OpenStandardOutput|OpenStandardError|SetOut|SetError)\b", // Forbidden pattern (not commented out)
                true, // Pattern is a regular expression
                @"Skyline model code must not write to the console - report through IProgressMonitor or throw an exception, and let the caller tell the user. For a message with no caller to report it, use Messages.WriteAsyncUserMessage, which reaches the Immediate Window or the SkylineCmd output. If this really is a legitimate use add this comment to the offending line: '" + consoleExemptionComment + @"'",
                consoleExemptionComment); // Test diagnostics are a legitimate use, look for this comment and ignore the violation when found

            // Looking for commented-out console output with no stated reason to stay. Most of it is left over from
            // debugging; the rest is worth keeping (the graph click handler that prints coordinates for tests),
            // and a marker says so. Product code only: tests and tools write to the console freely.
            AddTextInspection(@"*.cs", // Examine files with this mask
                Inspection.Forbidden, // This is a test for things that should NOT be in such files
                Level.Error, // Any failure is treated as an error, and overall test fails
                NonSkylineDirectories().Append(@"\Test").Append(@"\Shared\").Append(@"\obj\").ToArray(), // Skyline and SkylineCore only
                string.Empty, // No file content required for inspection
                @"^\s*//(?!/)(?!.*//\s*(DEBUGGING|TESTING)\s*$).*\bConsole\.(Write|WriteLine|Out|Error)\b", // Forbidden pattern (commented out, not a doc comment, no marker)
                true, // Pattern is a regular expression
                @"Commented-out console output looks like leftover debugging code. Delete it, or if it is worth keeping end the line with // DEBUGGING or // TESTING to say why it stays");

            // Looking for forgotten PauseTest() calls that will mess up automated tests
            AddTextInspection(@"*.cs", // Examine files with this mask
                Inspection.Forbidden, // This is a test for things that should NOT be in such files
                Level.Error, // Any failure is treated as an error, and overall test fails
                new[] { @"TestFunctional.cs" }, // Only these files should contain this
                string.Empty, // No file content required for inspection
                @"^\s*PauseTest(UI)?\(", // Forbidden pattern (uncommented PauseTest or PauseTestUI)
                true, // Pattern is a regular expression
                @"This appears to be temporary debugging code that should not be checked in. Or perhaps you meant to use PauseForManualTutorialStep()?"); // Explanation for prohibition, appears in report

            // Looking for forgotten SourceLevel.Information use that writes debug messages to console/ImmediateWindow
            AddTextInspection(@"TraceWarningListener.cs", // Examine files with this mask
                Inspection.Forbidden, // This is a test for things that should NOT be in such files
                Level.Error, // Any failure is treated as an error, and overall test fails
                null, // Only these files should contain this
                string.Empty, // No file content required for inspection
                @"SourceLevels.Information", // Forbidden pattern
                false, // Pattern is not a regular expression
                @"This appears to be temporary debugging code that should not be checked in. Normally we don't want users to see this level of Trace messages."); // Explanation for prohibition, appears in report

            // Looking for bare use of Trace calls that should be UserMessage or DebugMessage calls
            AddTextInspection(@"*.cs", // Examine files with this mask
                Inspection.Forbidden, // This is a test for things that should NOT be in such files
                Level.Error, // Any failure is treated as an error, and overall test fails
                NonSkylineDirectories().Append(@"Messages.cs").ToArray(), // Only these files should contain this
                string.Empty, // No file content required for inspection
                @"Trace.Trace", // Forbidden pattern
                false, // Pattern is not a regular expression
                @"Trace should not be used directly. The Messages class is the proper way to produce non-blocking user-facing messages, and permanent dev-facing messages."); // Explanation for prohibition, appears in report

            // Looking for new WebClient use. HttpClientWithProgress replaced it project-wide during
            // the 2025 migration; this check was promised then and never added, which is how the
            // remaining uses stayed invisible. Matches construction rather than the identifier,
            // because a good deal of code holds other download clients in a variable named
            // webClient and those are not what this is about.
            // Deliberately no inline exemption comment. Several inspections here can be waived with a
            // magic comment, which suits rules that have occasional legitimate exceptions. This one
            // does not: an inline opt-out is a silent route back to WebClient, and a silent route
            // back is how the original migration lost track of the uses it left behind. Anyone who
            // believes they have a real exception has to edit this test, which puts it in front of a
            // reviewer.
            AddTextInspection(@"*.cs", // Examine files with this mask
                Inspection.Forbidden, // This is a test for things that should NOT be in such files
                Level.Error, // Any failure is treated as an error, and overall test fails
                null, // Nothing exempted - notably not Executables, which NonSkylineDirectories would have skipped, and which is where the migration was missed
                string.Empty, // No file content required for inspection
                // Both the imported and the fully-qualified name, and both construction forms.
                // The qualified form matters here because this migration removed "using System.Net"
                // from the files it touched, so System.Net.WebClient is what the next person reaches
                // for; the brace form has no parenthesis to anchor on.
                @"new\s+(System\.Net\.)?WebClient\s*[({]", // Forbidden pattern
                true, // Pattern is a regular expression
                @"WebClient is obsolete on modern .NET (SYSLIB0014). pwiz.Common.SystemUtil.HttpClientWithProgress is the project standard for HTTP: it reports progress, supports cancellation, and is testable through its TestBehavior seam. There is no inline opt-out for this rule - if you believe you have a legitimate exception, add it to this inspection in CodeInspectionTest.cs so it gets reviewed."); // No inline opt-out - see the note above this inspection

            // Looking for WebRequest/HttpWebRequest use, obsolete on modern .NET for the same reason as
            // WebClient above. The last uses under the scan roots were migrated to HttpClient, so none are
            // tolerated, and for the same reason as above there is no inline opt-out.
            AddTextInspection(@"*.cs", // Examine files with this mask
                Inspection.Forbidden, // This is a test for things that should NOT be in such files
                Level.Error, // Any failure is treated as an error, and overall test fails
                null, // Nothing exempted
                string.Empty, // No file content required for inspection
                @"WebRequest\.Create(Http|Default)?\s*\(", // Forbidden pattern
                true, // Pattern is a regular expression
                @"WebRequest and HttpWebRequest are obsolete on modern .NET (SYSLIB0014). Use pwiz.Common.SystemUtil.HttpClientWithProgress, or plain HttpClient in a project that cannot reference it. There is no inline opt-out for this rule - if you believe you have a legitimate exception, add it to this inspection in CodeInspectionTest.cs so it gets reviewed."); // No inline opt-out - see the note above this inspection

            // Looking for forgotten "RunPerfTests=true" statements that will force running possibly unintended tests
            AddTextInspection(@"*.cs", // Examine files with this mask
                Inspection.Forbidden, // This is a test for things that should NOT be in such files
                Level.Error, // Any failure is treated as an error, and overall test fails
                null,  // There are no parts of the codebase that should skip this check
                string.Empty, // No file content required for inspection
                @"^\s*RunPerfTests\s*\=\s*true", // Forbidden pattern (uncommented enabling of perftests in IDE)
                true, // Pattern is a regular expression
                @"This appears to be temporary debugging code that should not be checked in. PerfTests are normally enabled/disabled by the automated test framework."); // Explanation for prohibition, appears in report

            // TODO: Standardize thread use throughout the project (see ai/todos/backlog/TODO-standardize_thread_use.md)
            // Looking for bare use of "new Thread()" which should use ActionUtil.RunAsync() instead
            // ActionUtil.RunAsync() provides proper exception handling and localization initialization
            // This inspection was added but commented out pending review of all existing uses.
            // We need to accept legitimate uses (e.g., ActionUtil, CommonActionUtil, BackgroundEventThreads, tests)
            // and establish proper thresholds before enabling this inspection.
            /*
            const string newThreadExemptionComment = @"// Purposely using new Thread() here";
            AddTextInspection(@"*.cs", // Examine files with this mask
                Inspection.Forbidden, // This is a test for things that should NOT be in such files
                Level.Error, // Any failure is treated as an error, and overall test fails
                NonSkylineDirectories().Append(@"ActionUtil.cs").Append(@"CommonActionUtil.cs").Append(@"BackgroundEventThreads.cs").ToArray(), // Exclude ActionUtil itself and other infrastructure
                string.Empty, // No file content required for inspection
                @"new Thread\(", // Forbidden pattern - match "new Thread("
                true, // Pattern is a regular expression
                @"use ActionUtil.RunAsync() instead - this ensures proper exception handling (exceptions are reported via ProgramContext.ReportException) and localization initialization (LocalizationHelper.InitThread). If this really is a legitimate use (e.g., in ActionUtil itself) add this comment to the offending line: '" + newThreadExemptionComment + @"'", // Explanation for prohibition, appears in report
                newThreadExemptionComment, // Exemption comment to look for
                21); // Tolerate 21 existing incidents (legitimate uses in infrastructure, tests, and other components)
            */

            // Looking for non-standard image scaling
            AddTextInspection(@"*.Designer.cs", // Examine files with this mask
                Inspection.Forbidden, // This is a test for things that should NOT be in such files
                Level.Error, // Any failure is treated as an error, and overall test fails
                null, // There are no parts of the codebase that should skip this check
                string.Empty, // No file content required for inspection
                @".ImageScalingSize = new System.Drawing.Size(", // Forbidden pattern
                false, // Pattern is not a regular expression
                @"causes blurry icon issues on HD monitors"); // Explanation for prohibition, appears in report

            // Looking for forms that haven't been declared localizable (those that have won't have direct assignments to Text in designer files)
            AddTextInspection(@"*.Designer.cs", // Examine files with this mask
                Inspection.Forbidden, // This is a test for things that should NOT be in such files
                Level.Error, // Any failure is treated as an error, and overall test fails
                NonLocalizedFiles(), // Ignore violations in files or directories we don't localize
                string.Empty, // No file content required for inspection
                new[] { ".Text = \"", ".HeaderText = \"" }, // Forbidden patterns
                false, // Patterns are not regular expressions
                @"form should be declared localizable"); // Explanation for prohibition, appears in report

            // Looking for unlocalized dialogs
            AddTextInspection(@"*.Designer.cs", // Examine files with this mask
                Inspection.Required,  // This is a test for things that MUST be in such files
                Level.Error, // Any failure is treated as an error, and overall test fails
                NonLocalizedFiles(), // Ignore violations in files or directories we don't localize
                string.Empty, // No file content required for inspection
                @".*(new global::System.Resources.ResourceManager|new System.Resources.ResourceManager|System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager).*", // Required pattern
                true, // Pattern is a regular expression
                @"ensures that every dialog is localizable"); // Explanation for requirement, appears in report

            // Looking for non-standard scaling in form designer
            AddTextInspection(@"*.resx", // Examine files with this mask
                Inspection.Required,  // This is a test for things that MUST be in such files
                Level.Error, // Any failure is treated as an error, and overall test fails
                null, // There are no parts of the codebase that should skip this check
                "<data name=\"$this.AutoScaleDimensions\" type=\"System.Drawing.SizeF, System.Drawing\">", // Only worry about it when this appears in file
                "<data name=\"$this.AutoScaleDimensions\" type=\"System.Drawing.SizeF, System.Drawing\">\n<value>6, 13</value>", // Required pattern (two lines)
                false, // Pattern is not a regular expression
                @"nonstandard {0} found instead"); // Explanation for requirement, appears in report

            // Looking for Model code depending on UI code.
            // SkylineCore types are not UI even when they share a UI-looking namespace with the UI project
            // (ClusterInput in SkylineCore and HeatMapGraph in Skyline are both in pwiz.Skyline.Controls.Clustering),
            // so references to them are not flagged: a using of a namespace SkylineCore declares (SkylineCore code
            // sees only its own types there), and a fully qualified reference to a type SkylineCore declares.
            var uiNamespacePattern = @"pwiz\.Skyline\." + SkylineCoreTypesInUINamespacesLookahead() + @"(Alerts|Controls|.*UI)";
            void AddForbiddenUIInspection(string fileMask, string cue, string why, int numberToleratedAsWarnings = 0)
            {
                AddTextInspection(fileMask, // Examine files with this mask
                    Inspection.Forbidden, // This is a test for things that should NOT be in such files
                    Level.Error, // Any failure is treated as an error, and overall test fails
                    null, // There are no parts of the codebase that should skip this check
                    cue, // If the file contains this, then check for forbidden pattern
                    @"using.*(" + uiNamespacePattern + @"|System\.Windows\.Forms|pwiz\.Common\.GUI)",
                    true, // Pattern is a regular expression
                    why, // Explanation for prohibition, appears in report
                    null, // No explicit exceptions to this rule
                    // 0); // Use this line to make all occurrences errors - for clickable file and line numbers in report
                    numberToleratedAsWarnings); // Number of existing known failures that we'll tolerate as warnings instead of errors, so no more get added while we wait to fix the rest

                // Also look for fully-qualified references to UI namespaces (no using directive present)
                AddTextInspection(fileMask, // Examine files with this mask
                    Inspection.Forbidden,
                    Level.Error,
                    null,
                    cue,
                    @"^(?!\s*///).*?\b(" + uiNamespacePattern + @"|System\.Windows\.Forms|pwiz\.Common\.GUI)\.",
                    true,
                    why);
            }

            AddForbiddenUIInspection(@"*.cs", @"namespace pwiz.Skyline.Model", @"Skyline model code must not depend on UI code");
            // Looking for CommandLine.cs and CommandArgs.cs code depending on UI code
            AddForbiddenUIInspection(@"CommandLine.cs", @"namespace pwiz.Skyline", @"CommandLine code must not depend on UI code");
            AddForbiddenUIInspection(@"CommandArgs.cs", @"namespace pwiz.Skyline", @"CommandArgs code must not depend on UI code");

            // A Skyline namespace says which side of the UI line a type is on. SkylineCore holds
            // pwiz.Skyline, pwiz.Skyline.Model.* and pwiz.Skyline.Properties, and nothing else:
            // the inspection above looks for model code by its namespace, so a type in SkylineCore
            // under a UI-style namespace would both escape it and mislead a reader.
            AddTextInspection(@"*.cs",
                Inspection.Forbidden,
                Level.Error,
                new[] { @"\obj\" }, // Generated protocol buffer code, in the namespaces its .proto files name
                null, // No cue - every other file under SkylineCore is subject to this
                @"^\s*namespace\s+(?!pwiz\.Skyline(\.(Model|Properties)(\.\w+)*)?\s*(\{|;|$))",
                true,
                @"SkylineCore declares only the namespaces pwiz.Skyline, pwiz.Skyline.Model.* and pwiz.Skyline.Properties",
                null,
                0,
                new[] { @"Skyline\SkylineCore\" });

            // pwiz.Skyline.Util was split so that model code cannot reach UI helpers through it
            AddTextInspection(@"*.cs",
                Inspection.Forbidden,
                Level.Error,
                null,
                null,
                @"^\s*(namespace|using|using\s+static)\s+pwiz\.Skyline\.Util\b",
                true,
                @"There is no pwiz.Skyline.Util. Model utilities are in pwiz.Skyline.Model.Util (SkylineCore\Model\Util) and UI utilities in pwiz.Skyline.UtilUI (Skyline\UtilUI)");

            // CommonUtil must stay WinForms-free. It is the portable half of what used to be one
            // assembly: ProteowizardWrapper depends on it, and the wrapper has to build as plain
            // net8.0 so Osprey can use it on Linux. Everything WinForms lives in CommonBaseUI now.
            //
            // Scoped by DIRECTORY, not by namespace cue, and that is the whole point. Common,
            // CommonBaseUI and CommonUtil all share the pwiz.Common.* namespace root - a deliberate
            // compatibility artifact of the original split - so "namespace pwiz.Common" would also
            // flag the two assemblies where WinForms is perfectly legal.
            AddTextInspection(@"*.cs",
                Inspection.Forbidden,
                Level.Error,
                null, // Nothing to exempt - the path filter below is the scope
                null, // No cue - every file under CommonUtil is subject to this
                @"^(?!\s*///).*?\b(System\.Windows\.Forms|System\.Drawing|pwiz\.Common\.GUI)\b",
                true,
                "CommonUtil must not depend on WinForms - ProteowizardWrapper builds against it as plain net8.0. Put UI code in CommonBaseUI (pwiz.CommonBaseUI) instead.",
                null,
                0,
                new[] { @"Shared\CommonUtil\" });

            // Check for using DataGridView.
            AddTextInspection("*.designer.cs", Inspection.Forbidden, Level.Error, NonSkylineDirectories(), null,
                "new System.Windows.Forms.DataGridView()", false,
                "Must use subclass CommonDataGridView or DataGridViewEx instead of DataGridView.");

            // CONSIDER: remove CommonAlertDlg from the exclusion list, possibly by implementing exception handling in CommonAlertDlg.CopyMessage()
            AddTextInspection("*.cs", 
                Inspection.Forbidden, 
                Level.Error,
                new[] {"TestFunctional", "TestTutorial", "TestPerf", "Executables", "UtilUIExtra.cs", "ClipboardEx.cs", "CommonAlertDlg.cs"}, 
                null,
                "Clipboard(Ex)?\\.SetText", 
                true, 
                "Use ClipboardHelper.SetClipboardText instead since it handles exceptions");

            // Looking for non-accepted uses of P/Invoke by searching for the [DllImport] attribute
            AddTextInspection(@"*.cs", // Examine files with this mask
                Inspection.Forbidden, // This is a test for things that should NOT be in such files
                Level.Error, // Any failure is treated as an error, and overall test fails
                DllImportAllowedUsageFilesAndDirectories(), // Skip this check for specific files where DllImport use is explicitly allowed
                "DllImport", // Only files containing this string get inspected for this
                @"DllImport", // Forbidden pattern - match [DllImport
                false, // Pattern is not a regular expression
                @"Use of P/Invoke is not allowed. Instead, use the interop library in pwiz.Common.SystemUtil.PInvoke."); // Explanation for prohibition, appears in report

            // Looking for uses of Encoding.UTF8 in file writing operations that will create BOM
            AddTextInspection(@"*.cs", // Examine files with this mask
                Inspection.Forbidden, // This is a test for things that should NOT be in such files
                Level.Error, // Any failure is treated as an error, and overall test fails
                null, // There are no parts of the codebase that should skip this check
                string.Empty, // No file content required for inspection
                @"(new XmlTextWriter|File\.WriteAllText|File\.WriteAllLines|\.SaveAsXml|new StreamWriter)\(.*Encoding\.UTF8[^E]", // Forbidden pattern - catches file writing with Encoding.UTF8 (but not UTF8Encoding)
                true, // Pattern is a regular expression
                @"Encoding.UTF8 includes a BOM by default. Use 'new UTF8Encoding(false)' for UTF-8 without BOM, or 'new UTF8Encoding(true)' if you explicitly need a BOM."); // Explanation for prohibition, appears in report

            // Remedy for both invisible character inspections below. Verbatim @"" strings do not process escapes, and a
            // *.Designer.cs file copies its strings from the .resx file it is generated from.
            const string invisibleCharacterRemedy = @"Delete it or replace it with its ASCII equivalent. If the character is intended, write it as a \uXXXX escape in a regular (not @"""") string or char literal, because verbatim strings do not process escapes. In a generated *.Designer.cs file, fix the source .resx file instead.";

            // Looking for invisible format characters (soft hyphen U+00AD, zero-width spaces and joiners, direction marks,
            // a BOM inside a file), which are pasted in from documents or produced by editing tools, cannot be seen in
            // review, and make strings that look identical compare unequal. A BOM at the start of a file is not seen here,
            // because File.ReadAllText removes it. The soft hyphen is listed separately because the .NET Framework regex
            // engine classifies it as a dash (Pd), so \p{Cf} alone does not match it there. The regex sees UTF-16 code
            // units, so format characters outside the Basic Multilingual Plane (e.g. the TAG characters U+E0001-E007F)
            // are not matched.
            AddTextInspection(@"*.cs", // Examine files with this mask
                Inspection.Forbidden, // This is a test for things that should NOT be in such files
                Level.Error, // Any failure is treated as an error, and overall test fails
                null, // There are no parts of the codebase that should skip this check
                string.Empty, // No file content required for inspection
                @"[\p{Cf}\xAD]", // Forbidden pattern - any BMP character in the Unicode format category, and the soft hyphen
                true, // Pattern is a regular expression
                @"Invisible format character (e.g. soft hyphen U+00AD or zero-width space U+200B). " + invisibleCharacterRemedy); // Explanation for prohibition, appears in report

            // Looking for space and line break characters other than the ASCII ones (non-breaking, ideographic and
            // typographic spaces, which come from pasted text or Japanese and Chinese input methods, and the line and
            // paragraph separators and next line character). The compiler accepts all of them, and treats the line breaks
            // as the end of a line, so code after one inside a // comment compiles but is not seen by these inspections,
            // which split lines only at '\n'.
            AddTextInspection(@"*.cs", // Examine files with this mask
                Inspection.Forbidden, // This is a test for things that should NOT be in such files
                Level.Error, // Any failure is treated as an error, and overall test fails
                null, // There are no parts of the codebase that should skip this check
                string.Empty, // No file content required for inspection
                @"[\p{Zs}\p{Zl}\p{Zp}\x85-[ ]]", // Forbidden pattern - any Unicode space, line or paragraph separator, or next line, except the ASCII space
                true, // Pattern is a regular expression
                @"Non-ASCII space or line break character (e.g. non-breaking space U+00A0, ideographic space U+3000 or line separator U+2028). " + invisibleCharacterRemedy); // Explanation for prohibition, appears in report

            FilesTreeDataModelInspection();

            // A few lines of fake tests that can be useful in development of this mechanism
            // AddInspection(@"*.Designer.cs", Inspection.Required, Level.Error, null, "Windows Form Designer generated code", @"DetectionsToolbar", @"fake, debug purposes only"); // Uncomment for debug purposes
            // AddInspection(@"*.cs", Inspection.Forbidden, Level.Error, null, string.Empty, @"DetectionsToolbar", @"fake, debug purposes only"); // Uncomment for debug purposes
            // AddInspection(@"*.xml", Inspection.Required, Level.Error, null, "xml",  @"encoding=""utf-8""", @"fake, debug purposes only"); // Uncomment for debug purposes

            PerformInspections();
        }

        private HashSet<string> TODOs = new HashSet<string>();

        /// <summary>
        /// Examine the CSV file containing the list that we use to conveniently summon run time images of forms in SkylineTester,
        /// especially for L10N development.  Look for forms that are not mentioned, and forms that are mentioned but no longer exist.
        /// </summary>
        List<string> CheckFormsWithoutTestRunnerLookups()
        {
            var lines = File.ReadAllLines(GetCodeBaseRoot(out _) + "\\TestRunnerLib\\TestRunnerFormLookup.csv");
            var missing = new List<string>();
            var declaredForms = new HashSet<string>();
            foreach (var line in lines)
            {
                // Pick out EditPeakScoringModelDlg.ModelTab from "EditPeakScoringModelDlg.ModelTab,TestPeakScoringModel"
                var parts = line.Split(',');
                var formName = parts[0].Trim();
                declaredForms.Add(formName);

                // Look for forms with no associated test, or acknowledged as TODO
                var testName = parts.Length > 1 ? parts[1].Trim() : string.Empty;
                if (string.IsNullOrEmpty(testName) || testName.StartsWith(@"TODO"))
                {
                    TODOs.Add(line);
                }
            }

            var panoramaHint = typeof(PanoramaClient.PanoramaFolderBrowser); // Bit of a hack to get the test to look in that namespace

            // Collect forms that should be exercised in tutorials
            var foundForms = FindForms(new[]
                {
                    panoramaHint, // Bit of a hack to get the test to look in that namespace
                    typeof(Form),
                    typeof(FormEx),
                    typeof(DockableFormEx),
                    typeof(DataboundGridForm),
                    typeof(FoldChangeForm),
                    typeof(CommonFormEx),
                    typeof(ModeUIInvariantFormEx),
                    typeof(CreateHandleDebugBase),
                    typeof(GraphSummary.IController),
                    typeof(GraphSummary.IControllerSplit),
                    typeof(ResultsGridForm),
                },
                new[] // Classes that get used directly as well as in derived form
                {
                    typeof(DocumentGridForm)
                });
            // Forms that we don't expect to see in any test
            var FormNamesNotExpectedInTutorialTests = new[]
            {
                panoramaHint.Name, // Bit of a hack to get the test to look in that namespace
                "DetectionsGraphController", // An intermediate type, actually exercised in DetectionsPlotTest
                "MassErrorGraphController", // An intermediate type, actually exercised in MassErrorGraphsTest 
                "PeptideSettingsUI.TabWithPage", // An intermediate type
                "BackgroundEventThreadsTestForm", // Used in tests itself, not a UI thing
                "SlowLoadingForm" // Used in TestMcpConnectorShowForm itself, not a UI thing
            };

            foreach (var formName in foundForms)
            {
                if (!declaredForms.Contains(formName))
                {
                    if (!FormNamesNotExpectedInTutorialTests.Contains(formName) &&
                        !declaredForms.Any(n => n.StartsWith(formName + ".")) && // Perhaps this is a parent to tab types
                        !declaredForms.Any(n => n.EndsWith("." + formName))) // Or perhaps lookup list declares parent.child
                    {
                        missing.Add(string.Format("Form \"{0}\" is not listed in TestRunnerLib\\TestRunnerFormLookup.csv", formName));
                    }
                }
            }

            // Sanity check - are there any names in TestRunnerLib\TestRunnerFormLookup.csv that we didn't find in forms search?
            foreach (var name in declaredForms)
            {
                if (!foundForms.Contains(name) && 
                    !FormNamesNotExpectedInTutorialTests.Contains(name) && // Known exclusion?
                    !foundForms.Any(f => name.EndsWith("." + f))) // Or perhaps lookup list declares parent.child
                {
                    missing.Add(string.Format("Form \"{0}\" referenced in TestRunnerLib\\TestRunnerFormLookup.csv is unknown or has unanticipated parent form type (maybe using Form instead of FormEx or CommonFormEx?)", name));
                }
            }

            return missing;
        }

        /// <summary>
        /// We have some code, especially in commandline, that expects certain error messages to start with CommandStatusWriter.ERROR_MESSAGE_HINT (i.e. "Error:") or the L10N equivalent
        /// </summary>
        void InspectConsistentErrorMessages(List<string> errors)
        {
            var currentCulture = Thread.CurrentThread.CurrentUICulture; // Preserve current test culture
            try
            {
                Thread.CurrentThread.CurrentCulture = Thread.CurrentThread.CurrentUICulture = new CultureInfo("en"); // We want to compare against the "en" resources
                var resourceSetEnglish = Skyline.Properties.Resources.ResourceManager.GetResourceSet(Thread.CurrentThread.CurrentUICulture, true, true);

                // Before we proceed, make sure that the hardcoded english language hint still agrees with the englsh language resource
                AssertEx.IsTrue(Skyline.Properties.Resources.CommandStatusWriter_WriteLine_Error_.StartsWith(CommandStatusWriter.ERROR_MESSAGE_HINT));

                // Now work through each resource, checking for L10N consistency of strings that, in English, start with CommandStatusWriter.ERROR_MESSAGE_HINT (i.e. "Error:")
                foreach (var resource in resourceSetEnglish)
                {
                    var pair = resource as DictionaryEntry? ?? new DictionaryEntry(); // For strings, resource object is a pair [resource name, L10N string]
                    var englishString = pair.Value as string ?? string.Empty;
                    if (englishString.StartsWith(CommandStatusWriter.ERROR_MESSAGE_HINT))
                    {
                        var resourceName = pair.Key.ToString();
                        // Now work through the other supported L10N languages, verifying that the L10N string is also properly marked as an error hint.
                        // That is, either starts with localized Skyline.Properties.Resources.CommandStatusWriter_WriteLine_Error_, or starts with
                        // the english language string constant CommandStatusWriter.ERROR_MESSAGE_HINT (i.e. hasn't been localized yet).
                        foreach (var culture in new[] {@"zh-Hans", @"ja"}) 
                        {
                            var tryCulture = new CultureInfo(culture);
                            Thread.CurrentThread.CurrentCulture = Thread.CurrentThread.CurrentUICulture = tryCulture;
                            var commandStatusWriterWriteLineError = Skyline.Properties.Resources.CommandStatusWriter_WriteLine_Error_;
                            var localized = Skyline.Properties.Resources.ResourceManager.GetString(resourceName) ?? String.Empty;
                            if (!localized.StartsWith(commandStatusWriterWriteLineError, StringComparison.CurrentCulture) &&
                                !localized.StartsWith(CommandStatusWriter.ERROR_MESSAGE_HINT, StringComparison.InvariantCulture)) // Maybe not yet localized
                            {
                                // Report mismatch
                                errors.Add(string.Format("The {0} language version of resource string {1} does not begin with the localized version of \"{2}\" (see Skyline.Properties.Resources.CommandStatusWriter_WriteLine_Error_)", 
                                    culture, resourceName, CommandStatusWriter.ERROR_MESSAGE_HINT));
                            }
                        }
                        Thread.CurrentThread.CurrentCulture = Thread.CurrentThread.CurrentUICulture = currentCulture;
                    }
                }
            }

            finally
            {
                Thread.CurrentThread.CurrentCulture = Thread.CurrentThread.CurrentUICulture = currentCulture;
            }
        }

        /// <summary>
        /// Just a quick smoke test to remind devs to add audit log tests where needed, and to catch cases where its obvious that one or
        /// more languages need updating because line counts don't agree
        /// </summary>
        void InspectTutorialAuditLogs(string root, List<string> errors)
        {
            var logsDir = Path.Combine(root, @"TestTutorial", @"TutorialAuditLogs");
            var logs = Directory.GetFiles(logsDir, "*.log", SearchOption.AllDirectories).ToList();
            var languages = logs.Select(l => l.Replace(logsDir, string.Empty).Split(Path.DirectorySeparatorChar)[1]).Distinct().ToList();
            var tests = logs.Select(l => l.Replace(logsDir, string.Empty).Split(Path.DirectorySeparatorChar)[2]).Distinct().ToList();
            foreach (var test in tests)
            {
                var results = new List<string>();
                foreach (var language in languages)
                {
                    var lPath = Path.Combine(logsDir, language, test);
                    if (!logs.Contains(lPath))
                    {
                        results.Add(string.Format("Did not find {0} version. This needs to be created and added to source control.", language));
                    }
                }

                var english = @"en";
                var enVersion = Path.Combine(logsDir, english, test);
                if (File.Exists(enVersion))
                {
                    var lines = File.ReadAllLines(enVersion);
                    var badLang = new List<string>();
                    foreach (var language in languages.Where(l => l != english))
                    {
                        var l10nVersion = Path.Combine(logsDir, language, test);
                        if (!File.Exists(l10nVersion))
                        {
                            continue; // Already noted
                        }

                        var l10nLines = File.ReadAllLines(l10nVersion);
                        if (lines.Length != l10nLines.Length)
                        {
                            badLang.Add(language);
                        }
                    }

                    if (badLang.Any())
                    {
                        results.Add(string.Format(
                            @"Line count for {0} does not match {1}. Tutorial audit logs should be regenerated.",
                            english, string.Join(@", ", badLang)));
                    }
                }

                if (results.Any())
                {
                    errors.Add(string.Format(@"{0} Error: {1}", test, string.Join(@", ", results)));
                }
            }
        }

        /// <summary>
        ///  Look for conflicts between settings.settings and app.config
        /// </summary>
        void InspectInconsistentSetting(string root, List<string> errors) 
        {
            var EMPTY_STRING_ARRAY = "</ArrayOfString>";

            // Extract key-value pairs from settings.settings
            var settingsValues = ExtractSettingsSettings();

            // Extract key-value pairs from app.config
            var configValues = ExtractAppConfigSettings();

            // Find keys that exist in both but have different values
            foreach (var key in settingsValues.Keys.Intersect(configValues.Keys).Where(k => (settingsValues[k] != configValues[k])))
            {
                var settingsValue = settingsValues[key];
                var configValue = configValues[key];
                // An empty string array in settings.settings is just empty text in app.config
                if (!(settingsValue.Equals(EMPTY_STRING_ARRAY) && string.IsNullOrEmpty(configValue)))
                {
                    NoteMismatch(key, settingsValue, configValue);
                }
            }


            // Find settings that exist only in one of the files
            foreach (var key in settingsValues.Keys.Except(configValues.Keys))
            {
                var settingsValue = settingsValues[key];
                // IDE seems to be OK with missing value in app.config if the setting is an empty string array
                if (!settingsValue.Equals(EMPTY_STRING_ARRAY))
                {
                    NoteMismatch(key, settingsValue, null);
                }
            }
            foreach (var key in configValues.Keys.Except(settingsValues.Keys))
            {
                NoteMismatch(key, null, configValues[key]);
            }

            return;


            void NoteMismatch(string name, string settingsValue, string configValue)
            {
                errors.Add($"Settings mismatch for \"{name}\": {FormatValue(settingsValue)} in Settings.settings, {FormatValue(configValue)} in app.config.");
                return;
                string FormatValue(string s) => s == null ? "not found" : $"\"{s}\"";
            }

            string CheckStringArray(string value)
            {
                if (value.Contains("<ArrayOfString"))
                {
                    var result = string.Empty;
                    foreach (var part in value.Split(new[] { "<string>" }, StringSplitOptions.None))
                    {
                        if (part.Contains("</string>"))
                        {
                            var val = part.Trim().Split(new[] { "</string>" }, StringSplitOptions.None).FirstOrDefault();
                            if (!string.IsNullOrEmpty(val))
                            {
                                // ReSharper disable once PossibleNullReferenceException
                                result += val.Trim();
                            }
                        }
                    }
                    return result;
                }
                else if (string.IsNullOrEmpty(value))
                {
                    // Special case - settings designer won't update app.config if the value is empty (that is, not even an empty description in XML - just blank text)
                    value = EMPTY_STRING_ARRAY;
                }

                return value;
            }

            Dictionary<string, string> ExtractSettingsSettings()
            {
                var settingsPath = Path.Combine(root, @"SkylineCore\Properties\Settings.settings");
                var doc = XDocument.Load(settingsPath);
                var settings = new Dictionary<string, string>();
                XNamespace settingsNamespace = "http://schemas.microsoft.com/VisualStudio/2004/01/settings";
                var settingsElements = doc.Descendants(settingsNamespace + "Settings")
                    .Descendants(settingsNamespace + "Setting")
                    .ToArray();
                AssertEx.AreNotEqual(settingsElements.Length, 0, "trouble reading settings.settings");
                foreach (var setting in settingsElements)
                {
                    var key = setting.Attribute("Name")?.Value;
                    if (key != null)
                    {
                        var value = CheckStringArray(setting.Value);
                        settings[key] = value;
                    }
                }
                return settings;
            }

            Dictionary<string, string> ExtractAppConfigSettings()
            {
                var configPath = Path.Combine(root, @"app.config");
                var doc = XDocument.Load(configPath);
                var settings = new Dictionary<string, string>();
                var appSettingsElements = doc.Descendants(@"setting").ToArray();
                AssertEx.AreNotEqual(appSettingsElements.Length, 0, "trouble reading app.config");
                foreach (var setting in appSettingsElements)
                {
                    var key = setting.Attribute("name")?.Value;
                    if (key != null)
                    {
                        var value = setting.Value;
                        settings[key] = value;
                    }
                }
                return settings;
            }
        }

        // Assert the file data model is not an IIdentityContainer. Implementing IIdentityContainer on the IFile
        // interface causes other Skyline tests (esp. tutorials) to fail with subtle errors. It would be easy
        // to implement so this inspection checks that has not happened.
        private static void FilesTreeDataModelInspection()
        {
            Assert.IsFalse(typeof(IIdentiyContainer).IsAssignableFrom(typeof(IFile)));
        }

        /// <summary>
        /// Inspect the P/Invoke API. This looks at classes inside the .PInvoke
        /// namespace to monitor for changes to which Win32 APIs are referenced,
        /// looking at both DLLs and methods. It also enforces naming conventions.
        ///
        /// See PInvokeCommon for more info.
        /// </summary>
        private static void InspectPInvokeApi(string root, List<string> errors)
        {
            var expectedPInvokeApi = new Dictionary<Type, int>
            {
                // {type, expected # of methods with DllImport attribute}
                { typeof(Advapi32), 3 },
                { typeof(Gdi32), 9 },
                { typeof(Kernel32), 12 },
                { typeof(Shell32), 1 },
                { typeof(Shlwapi), 1 },
                { typeof(User32), 50 },
                { typeof(Wintrust), 1 },

                { typeof(DwmapiTest), 6 },
                { typeof(Gdi32Test), 1 },
                { typeof(Kernel32Test), 5 },
                { typeof(Ole32Test), 1 },
                { typeof(Shell32Test), 1 },
                { typeof(User32Test), 13 }
            };

            // add types from production code. The pwiz.Common.SystemUtil.PInvoke namespace
            // spans TWO assemblies since the CommonBaseUI split - User32 and friends moved,
            // Kernel32/Gdi32/Advapi32/Shell32/Shlwapi did not - so scanning one assembly
            // silently stops checking the other half.
            var pInvokeAssemblies = new[] { typeof(User32).Assembly, typeof(Kernel32).Assembly }.Distinct();
            var types = pInvokeAssemblies.SelectMany(a => a.GetTypes())
                .Where(type => type.Namespace is "pwiz.Common.SystemUtil.PInvoke" && type.IsClass).ToList();

            // add types from test code
            types.AddRange(typeof(User32Test).Assembly.GetTypes()
                .Where(type => type.Namespace is "TestRunnerLib.PInvoke" && type.IsClass).ToList());

            // A type in the expected list that no scanned assembly produced means the scan
            // narrowed - fail loudly rather than quietly checking less.
            foreach (var expectedType in expectedPInvokeApi.Keys)
            {
                if (!types.Contains(expectedType))
                {
                    errors.Add("PInvoke type " + expectedType.FullName +
                        " is in the expected list but was not found by the assembly scan - " +
                        "add its assembly to pInvokeAssemblies.");
                }
            }

            foreach(var type in types)
            {
                var methods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                    .Where(method => method.GetCustomAttributes(typeof(DllImportAttribute), false).Length > 0).ToList();

                if (methods.Count == 0)
                {
                    continue;
                }

                // unexpected class using [DllImport] attributes
                if (!expectedPInvokeApi.ContainsKey(type))
                {
                    errors.Add($"P/Invoke error in {type.Name}. This class is not allowed to use [DllImport]. See the wiki or PInvokeCommon for more information.");
                }
                else
                {
                    // too many functions in this class marked with [DllImport] attribute
                    if (methods.Count > expectedPInvokeApi[type])
                    {
                        errors.Add(
                            $"P/Invoke error in {type.Name}. {type.FullName} has more methods marked with [DllImport] than expected. See the wiki or PInvokeCommon for more information.");
                    }
                    // too few methods in this class marked with [DllImport] attribute
                    else if (methods.Count < expectedPInvokeApi[type])
                    {
                        errors.Add(
                            $"P/Invoke error in {type.Name}. {type.FullName} has fewer methods marked with [DllImport] than expected. See the wiki or PInvokeCommon for more information.");
                    }
                }

                var expectedDllName = type.Name.EndsWith("Test") ? type.Name.Substring(0, type.Name.Length - 4) : type.Name;

                foreach (var method in methods)
                {
                    var dllImportAttribute =
                        method.GetCustomAttribute(typeof(DllImportAttribute), false) as DllImportAttribute;
                    // ReSharper disable once PossibleNullReferenceException
                    var dllName = dllImportAttribute.Value;
                    
                    if (dllName.Any(char.IsUpper))
                    {
                        errors.Add($"P/Invoke error in {type.Name} on {method.Name}. [DllImport]'s dllName parameter must be all lower case");
                    }

                    if (!dllName.EndsWith(".dll"))
                    {
                        errors.Add($"P/Invoke error in {type.Name} on {method.Name}. [DllImport]'s dllName parameter must end in '.dll'.");
                    }
                    else
                    {
                        var actualDllName = dllName.Substring(0, dllName.Length - ".dll".Length);
                        if (!actualDllName.Equals(expectedDllName, StringComparison.OrdinalIgnoreCase)) 
                        {
                            errors.Add($"P/Invoke error in {type.Name} on {method.Name}. [DllImport]'s dllName parameter '{dllName}' must match the class name and be either {expectedDllName} or {expectedDllName}Test.");
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Inspect source files for UTF-8 BOM (Byte Order Mark).
        /// Modern best practice is UTF-8 without BOM for source code.
        /// BOM causes issues with Unix/Linux tools, Git diffs, and cross-platform compatibility.
        ///
        /// This inspection automatically removes BOMs from files when found, similar to how
        /// SchemaDocumentsTest automatically creates missing schema files.
        /// </summary>
        private static void InspectUtf8Bom(string root, List<string> errors)
        {
            var utf8Bom = new byte[] { 0xEF, 0xBB, 0xBF };

            // Auto-generated files that are allowed to have BOM (regenerated by Visual Studio from COM type libraries)
            var allowedBomExtensions = new[] { ".tli", ".tlh" };

            // Directories to skip (build outputs, test results, Git submodules, etc.)
            var skipDirectories = new[] { "\\bin\\", "\\obj\\", "\\TestResults\\", "\\SkylineTester Results\\", "\\Executables\\BullseyeSharp\\", "\\Executables\\Hardklor\\", "\\Executables\\DevTools\\DocumentConverter\\" };

            // Search paths: All projects in Skyline.sln
            var searchPaths = new List<string> { root };
            string slnPath = Path.Combine(root, "Skyline.sln");
            if (File.Exists(slnPath))
            {
                // Parse solution file to get all project directories
                var projectDirs = File.ReadAllLines(slnPath)
                    .Where(line => line.Trim().StartsWith("Project(") && (line.Contains(".csproj") || line.Contains(".vcxproj")))
                    .Select(line =>
                    {
                        var parts = line.Split('"');
                        if (parts.Length >= 6)
                        {
                            var projectPath = parts[5].Replace('\\', Path.DirectorySeparatorChar);
                            try
                            {
                                var fullProjectPath = Path.GetFullPath(Path.Combine(root, projectPath));
                                if (File.Exists(fullProjectPath))
                                {
                                    return Path.GetDirectoryName(fullProjectPath);
                                }
                            }
                            catch
                            {
                                // Skip invalid paths
                            }
                        }
                        return null;
                    })
                    .Where(dir => dir != null && Directory.Exists(dir))
                    .Distinct()
                    .ToList();
                
                foreach (var projectDir in projectDirs)
                {
                    if (!searchPaths.Contains(projectDir, StringComparer.OrdinalIgnoreCase))
                    {
                        searchPaths.Add(projectDir);
                    }
                }
            }
            else
            {
                // Fallback: if solution file not found, use original approach
                var sharedCommon = Path.Combine(root, "..", "Shared", "Common");
                var sharedCommonUtil = Path.Combine(root, "..", "Shared", "CommonUtil");
                if (Directory.Exists(sharedCommon))
                    searchPaths.Add(sharedCommon);
                if (Directory.Exists(sharedCommonUtil))
                    searchPaths.Add(sharedCommonUtil);
            }

            // File types to check (including Skyline document file types)
            var fileMasks = new[] { "*.cs", "*.cpp", "*.h", "*.resx", "*.xml", "*.config", "*.csproj", "*.sln", "*.xsd", "*.sky", "*.sky.view", "*.skyl" };

            // ReSharper disable once CollectionNeverQueried.Local
            var filesWithBom = new List<string>();
            var filesFixed = new List<string>();

            foreach (var searchPath in searchPaths)
            {
                foreach (var mask in fileMasks)
                {
                    foreach (var file in Directory.GetFiles(searchPath, mask, SearchOption.AllDirectories))
                    {
                        // Skip build output directories and Git submodules
                        if (skipDirectories.Any(dir => file.Contains(dir)))
                            continue;

                        // Skip auto-generated COM type library files
                        var extension = Path.GetExtension(file);
                        if (allowedBomExtensions.Contains(extension))
                            continue;

                        try
                        {
                            var bytes = File.ReadAllBytes(file);
                            if (bytes.Length >= 3 &&
                                bytes[0] == utf8Bom[0] &&
                                bytes[1] == utf8Bom[1] &&
                                bytes[2] == utf8Bom[2])
                            {
                                filesWithBom.Add(file);

                                // Automatically remove BOM
                                var creationTime = File.GetCreationTime(file);
                                var lastWriteTime = File.GetLastWriteTime(file);
                                var lastAccessTime = File.GetLastAccessTime(file);

                                // Remove BOM (skip first 3 bytes)
                                var newBytes = new byte[bytes.Length - 3];
                                Array.Copy(bytes, 3, newBytes, 0, newBytes.Length);

                                // Write file without BOM
                                File.WriteAllBytes(file, newBytes);

                                // Restore timestamps
                                File.SetCreationTime(file, creationTime);
                                File.SetLastWriteTime(file, lastWriteTime);
                                File.SetLastAccessTime(file, lastAccessTime);

                                filesFixed.Add(file);
                            }
                        }
                        catch
                        {
                            // Skip files that can't be read or written
                        }
                    }
                }
            }

            if (filesFixed.Any())
            {
                errors.Add(string.Empty);
                errors.Add($"ERROR: Found and automatically removed UTF-8 BOM from {filesFixed.Count} file(s):");
                foreach (var file in filesFixed)
                {
                    var relativePath = file.Replace(root, string.Empty).TrimStart('\\', '/');
                    errors.Add($"  - {relativePath}");
                }
                errors.Add(string.Empty);
                errors.Add("The BOM has been automatically removed from these files.");
                errors.Add("Please review the changes with 'git diff' and commit them.");
                errors.Add(string.Empty);
                errors.Add("Modern best practice is UTF-8 without BOM for all source files.");
                errors.Add("BOM causes issues with Unix/Linux tools, Git diffs, and cross-platform compatibility.");
                errors.Add("See STYLEGUIDE.md for encoding guidelines.");
                errors.Add(string.Empty);
                errors.Add("DO NOT ignore this error - the fixed files must be committed to prevent this error");
                errors.Add("from appearing on TeamCity and in nightly test runs.");
            }
        }

        /// <summary>
        /// Look for strings which have been localized but not moved from main Resources.resx to more appropriate locations
        /// </summary>
        void InspectMisplacedResources(string root, List<string> errors) 
        {
            // The main Resources.resx is SkylineCore's. Look for any other .csproj in the immediate
            // subfolders of Skyline, and Skyline.csproj itself: strings which are referenced by these
            // other .csproj files will not get moved
            var coreRoot = Path.Combine(root, "SkylineCore");
            var otherProjectPaths = new List<string> { Path.Combine(root, "Skyline.csproj") };
            // ReSharper disable once AssignNullToNotNullAttribute
            foreach (var subfolder in Directory.GetDirectories(root))
            {
                var otherProjectPath = Path.Combine(subfolder, Path.GetFileNameWithoutExtension(subfolder) + ".csproj");
                if (File.Exists(otherProjectPath) && !Equals(subfolder, coreRoot))
                {
                    otherProjectPaths.Add(otherProjectPath);
                }
            }

            var resourceFilePath = Path.Combine(coreRoot, "Properties\\Resources.resx");
            var csProjPath = Path.Combine(coreRoot, "SkylineCore.csproj");
            var resourceAssorter = new ResourceAssorter(csProjPath, resourceFilePath, true, otherProjectPaths.ToArray());
            var initialErrors = errors.Count;
            resourceAssorter.DoWork(errors);
            if (errors.Count > initialErrors)
            {
                // Attempt self-healing by running AssortResources.exe to move non-shared resources automatically
                // Search for AssortResources.exe in several possible locations
                var assemblyDir = Path.GetDirectoryName(typeof(FormEx).Assembly.Location) ?? string.Empty;
                var searchPaths = new List<string>
                {
                    // Same directory as running assembly (e.g., bin\x64\Debug)
                    assemblyDir,
                    // Release build location (typically where it's built by Boost Build)
                    Path.Combine(root, "bin", "x64", "Release"),
                    // Debug build location
                    Path.Combine(root, "bin", "x64", "Debug"),
                    // Any platform (fallback)
                    Path.Combine(root, "bin", "Release"),
                    Path.Combine(root, "bin", "Debug")
                };

                string exePath = null;
                foreach (var searchPath in searchPaths)
                {
                    var candidate = Path.Combine(searchPath, "AssortResources.exe");
                    if (File.Exists(candidate))
                    {
                        exePath = candidate;
                        break;
                    }
                }

                bool fixSucceeded = false;
                if (exePath != null)
                {
                    try
                    {
                        var args = $"--resourcefile \"{resourceFilePath}\" --projectfile \"{csProjPath}\"";
                        var psi = new ProcessStartInfo(exePath, args)
                        {
                            WorkingDirectory = root,
                            UseShellExecute = false,
                            CreateNoWindow = true
                        };

                        var processRunner = new ProcessRunner();
                        var writer = new StringWriter();
                        IProgressStatus status = new ProgressStatus(string.Empty);
                        processRunner.Run(psi, null, null, ref status, writer);

                        // Re-run inspection to verify the fix
                        var verifyErrors = new List<string>();
                        var verifier = new ResourceAssorter(csProjPath, resourceFilePath, true, otherProjectPaths.ToArray());
                        verifier.DoWork(verifyErrors);
                        fixSucceeded = verifyErrors.Count <= initialErrors;
                        if (fixSucceeded)
                        {
                            // Replace the previously-added errors with a single actionable summary
                            errors.Add(string.Empty);
                            errors.Add($"Auto-fixed misplaced resources by running AssortResources.exe (found at {exePath}).");
                            errors.Add("Please review and commit the changes, then re-run the test.");
                        }
                        else
                        {
                            errors.Add(string.Empty);
                            errors.Add($"AssortResources.exe (found at {exePath}) was invoked but did not fully resolve the issues.");
                            errors.Add("You may need to run it manually or investigate the root cause.");
                        }
                    }
                    catch (IOException ioEx)
                    {
                        // ProcessRunner throws IOException on failure; capture the message
                        errors.Add(string.Empty);
                        errors.Add($"AssortResources.exe (found at {exePath}) was invoked automatically but encountered an error:");
                        errors.Add(ioEx.Message);
                    }
                }
                else
                {
                    // Could not find the tool
                    errors.Add(string.Empty);
                    errors.Add("AssortResources.exe was not found in any of the following locations:");
                    foreach (var searchPath in searchPaths)
                    {
                        errors.Add($"  - {Path.Combine(searchPath, "AssortResources.exe")}");
                    }
                    errors.Add(string.Empty);
                    errors.Add("AssortResources.exe is typically built by the Boost Build from the pwiz root.");
                    errors.Add("Run a full build (e.g., quickbuild.bat) to create it, or run the command manually once built:");
                }

                if (!fixSucceeded)
                {
                    // Always provide the manual instruction if auto-fix didn't succeed
                    var suggestedPath = exePath ?? Path.Combine(assemblyDir, "AssortResources.exe");
                    errors.Add(string.Empty);
                    errors.Add($"This can be done with command:");
                    errors.Add($"\"{suggestedPath}\" --resourcefile \"{resourceFilePath}\" --projectfile \"{csProjPath}\"");
                    errors.Add("Before running this command, save all your changes in the IDE.");
                }
            }
        }


        // Looking for uses of Form where we should really be using FormEx
        private static void FindIllegalForms(List<string> results) // Looks for uses of Form rather than FormEx
        {
            var bareForms = new HashSet<Type>();

            // List of classes which actually do inherit directly from Form
            var acceptableDirectUsesOfFormClass = new[]
            {
                typeof(FormEx),
                typeof(CommonFormEx),
                typeof(DockableFormEx),
                typeof(PauseAndContinueForm),
            };

            try
            {

                var assembly = Assembly.GetAssembly(typeof(FormEx));
                var types = assembly.GetTypes().Where(t => t.IsClass && !t.IsAbstract && t.IsSubclassOf(typeof(Form)) && 
                                                           !acceptableDirectUsesOfFormClass.Any(t.IsSubclassOf) &&
                                                           !acceptableDirectUsesOfFormClass.Any(t.Equals) &&
                                                           t.FullName != null && !t.FullName.StartsWith("System"));
                foreach (var type in types)
                {
                    bareForms.Add(type);
                }
            }
            catch (ReflectionTypeLoadException ex)
            {
                var errMessage = new StringBuilder();
                errMessage.AppendLine("Error in FindIllegalForms");
                errMessage.AppendLine(ex.StackTrace);
                errMessage.AppendLine();
                errMessage.AppendLine(string.Format(ex.Message));
                foreach (var loaderException in ex.LoaderExceptions)
                {
                    errMessage.AppendLine();
                    errMessage.AppendLine(loaderException.Message);
                }
                Console.WriteLine(errMessage);
                throw new Exception(errMessage.ToString(), ex);
            }

            results.AddRange(bareForms.Select(bareForm => $@"Error: class {bareForm.FullName} illegally inherits directly from Form instead of FormEx. Using FormEx ensures proper interaction with automated tests, small molecule interface operation, and other enhancements. If this really is intentional, add ""typeof({bareForm.Name})"" to the variable ""acceptableDirectUsesOfFormClass"" in method ""FindIllegalForms"" in CodeInspectionTest.cs"));
        }

        private static HashSet<string> FindForms(Type[] inUseFormTypes,
            Type[] directParentTypes) // Types directly referenced in addition to their derived types
        {
            var forms = new HashSet<string>();
            var formTypes = new HashSet<Type>(inUseFormTypes);
            foreach (var t in directParentTypes)
            {
                formTypes.Add(t);
            }

            try
            {
                foreach (var formType in formTypes)
                {
                    // Now find all forms that inherit from formType
                    // Search for forms in the same assembly as the base class with a few exceptions
                    Assembly assembly;
                    if (formType == typeof(Form))
                    {
                        assembly = typeof(SkylineWindow).Assembly;
                    }
                    else if (formType == typeof(CommonFormEx))
                    {
                        assembly = typeof(ViewEditor).Assembly;
                    }
                    else
                    {
                        assembly = formType.Assembly;
                    }
                    foreach (var form in assembly.GetTypes()
                                 .Where(t => (t.IsClass && !t.IsAbstract && 
                                              (t.IsSubclassOf(formType) || // Form type match
                                               t.IsSubclassOf(typeof(FormEx)) || t.IsSubclassOf(typeof(CommonFormEx)))) // Or acceptably subclassed Form
                                             || formType.IsAssignableFrom(t))) // Interface type match
                    {
                        var formName = form.Name;
                        // Watch out for form types which are just derived from other form types (e.g FormEx -> ModeUIInvariantFormEx)
                        if (directParentTypes.Any(ft => Equals(formName, ft.Name)) ||
                            !formTypes.Any(ft => Equals(formName, ft.Name)))
                        {
                            forms.Add(formName);
                        }

                        // Look for tabs etc
                        var typeIFormView = typeof(IFormView);
                        foreach (var nested in form.GetNestedTypes().Where(t => typeIFormView.IsAssignableFrom(t)))
                        {
                            var nestedName = formName + "." + nested.Name;
                            forms.Add(nestedName);
                        }
                    }
                }
            }
            catch (ReflectionTypeLoadException ex)
            {
                var errMessage = new StringBuilder();
                errMessage.AppendLine("Error in FindForms");
                errMessage.AppendLine("(Perhaps Visual Studio menu item \"Test | Configure Run Settings | Select Solution Wide runsettings File\" is not set to \"TestSettings_x64.runsettings\"?)");
                errMessage.AppendLine(ex.StackTrace);
                errMessage.AppendLine();
                errMessage.AppendLine(string.Format(ex.Message));
                foreach (var loaderException in ex.LoaderExceptions)
                {
                    errMessage.AppendLine();
                    errMessage.AppendLine(loaderException.Message);
                }
                Console.WriteLine(errMessage);
                throw new Exception(errMessage.ToString(), ex);
            }

            return forms;
        }

        /// <summary>
        /// Returns the pwiz_tools\Skyline folder this test was built from, or null when that
        /// source is not on disk (an install with no code in it). A source build whose folder
        /// cannot be found fails rather than silently inspecting nothing.
        /// </summary>
        private string GetCodeBaseRoot(out string thisFile)
        {
            thisFile = new StackTrace(true).GetFrame(0).GetFileName();
            if (string.IsNullOrEmpty(thisFile))
            {
                AssertEx.Fail("Could not get Skyline directory name for code inspection");
            }
            if (!File.Exists(thisFile))
            {
                return null;
            }
            for (var dir = Path.GetDirectoryName(thisFile); dir != null; dir = Path.GetDirectoryName(dir))
            {
                if (File.Exists(Path.Combine(dir, "Skyline.csproj")))
                {
                    return dir;
                }
            }
            AssertEx.Fail("Could not find the folder containing Skyline.csproj above " + thisFile);
            return null;
        }

        /// <summary>
        /// Returns a regex negative lookahead, to follow "pwiz\.Skyline\.", that keeps the
        /// Model-depends-on-UI rule from flagging SkylineCore types in namespaces it treats as UI
        /// (Alerts, Controls, *UI): a using of such a namespace, or a fully qualified reference to
        /// one of SkylineCore's types in it. SkylineCore is plain net10.0 with no WinForms, so the
        /// compiler already keeps UI types out of it. Built from the assembly so it stays current
        /// as types move into SkylineCore.
        /// </summary>
        private static string SkylineCoreTypesInUINamespacesLookahead()
        {
            const string skylinePrefix = @"pwiz.Skyline.";
            var uiNamespace = new Regex(@"^(Alerts|Controls|.*UI)(\.|$)");
            Type[] coreTypes;
            try
            {
                coreTypes = typeof(SrmDocument).Assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                // A type that cannot load is simply not exempted, which only makes the rule stricter
                coreTypes = ex.Types.Where(t => t != null).ToArray();
            }
            var alternatives = coreTypes
                .Where(t => !t.IsNested && t.Namespace != null && t.Namespace.StartsWith(skylinePrefix) && !t.Name.StartsWith(@"<"))
                .GroupBy(t => t.Namespace.Substring(skylinePrefix.Length))
                .Where(g => uiNamespace.IsMatch(g.Key))
                .OrderBy(g => g.Key)
                .Select(g => Regex.Escape(g.Key) + @"(\s*;|\.(" +
                             string.Join(@"|", g.Select(t => Regex.Escape(t.Name.Split('`')[0])).Distinct().OrderBy(n => n)) +
                             @")\b)")
                .ToList();
            return alternatives.Count == 0 ? string.Empty : @"(?!(" + string.Join(@"|", alternatives) + @"))";
        }

        private void PerformInspections()
        {
            List<string> CheckForToleratedError(PatternDetails patternDetails, List<string> errors, List<string> warnings, Dictionary<PatternDetails, int> counts,
                 out string tolerated)
            {
                var result = patternDetails.FailureType == Level.Error ? errors : warnings;
                tolerated = null;
                if (patternDetails.FailureType == Level.Error && patternDetails.NumberOfToleratedIncidents > 0)
                {
                    // Track errors that are tolerated to a degree
                    if (!counts.ContainsKey(patternDetails))
                    {
                        counts.Add(patternDetails, 1);
                    }
                    else
                    {
                        counts[patternDetails]++;
                    }

                    int count = counts[patternDetails];
                    int expected = patternDetails.NumberOfToleratedIncidents;
                    if (count <= expected)
                    {
                        result = warnings;
                        tolerated = @"This is an error, but is tolerated for the moment.";
                    }
                    else
                    {
                        tolerated =
                            TextUtil.LineSeparate(string.Format($@"Expected {expected} existing cases of this issue but found {count}."),
                                "Please fix any newly introduced cases to get back to the expected level.");
                    }
                }

                return result;
            }

            var root = GetCodeBaseRoot(out var thisFile);
            if (root == null)
            {
                return; // Don't fail, this is an install with no code in it
            }

            var results = CheckFormsWithoutTestRunnerLookups();

            // Looking for uses of Form where we should really be using FormEx
            FindIllegalForms(results);

            // Make sure that anything that should start with the L10N equivalent of CommandStatusWriter.ERROR_MESSAGE_HINT (i.e. "Error:") does so
            InspectConsistentErrorMessages(results);

            InspectTutorialAuditLogs(root, results);

            InspectMisplacedResources(root, results); // Look for strings which have been localized but not moved from main Resources.resx to more appropriate locations

            InspectInconsistentSetting(root, results); // Look for conflicts between settings.settings and app.config

            InspectPInvokeApi(root, results);

            InspectUtf8Bom(root, results); // Check for UTF-8 BOM and automatically remove it

            InspectRedundantCsprojResourcesFromSolution(root, results); // Look for images in .csproj files that are redundant with the RESX entries

            var errorCounts = new Dictionary<PatternDetails, int>();

            foreach (var fileMask in allFileMasks)
            {
                var filenames = Directory.GetFiles(root, fileMask, SearchOption.AllDirectories).ToList();
                filenames.AddRange(Directory.GetFiles(Path.Combine(root, @"..", @"Shared", @"Common"), fileMask, SearchOption.AllDirectories));
                filenames.AddRange(Directory.GetFiles(Path.Combine(root, @"..", @"Shared", @"CommonUtil"), fileMask, SearchOption.AllDirectories));
                filenames.AddRange(Directory.GetFiles(Path.Combine(root, @"..", @"Shared", @"CommonBaseUI"), fileMask, SearchOption.AllDirectories));
                filenames.AddRange(Directory.GetFiles(Path.Combine(root, @"..", @"Shared", @"CommonUI"), fileMask, SearchOption.AllDirectories));

                foreach (var filename in filenames)
                {
                    if (Equals(filename, thisFile))
                    {
                        continue; // Can't inspect yourself!
                    }

                    var content = File.ReadAllText(filename);
                    var lines = content.Split('\n');

                    var lineNum = 0;
                    var requiredPatternsObservedInThisFile = requiredPatternsByFileMask.TryGetValue(fileMask, out var value)
                        ? value.Where(kvp =>
                        {
                            // Do we need to worry about this pattern for this file?
                            var patternDetails = kvp.Value;
                            return !patternDetails.IgnorePath(filename) &&
                                   (string.IsNullOrEmpty(patternDetails.Cue) // No requirements for file content
                                    || lines.Any(l => l.Contains(patternDetails.Cue))); // File contains required cue
                        }).ToDictionary(k => k.Key, k => false)
                        : null;
                    var forbiddenPatternsForThisFile =
                        forbiddenPatternsByFileMask.TryGetValue(fileMask, out var patterns) // Are there any forbidden patterns for this filemask?
                            ? patterns.Where(kvp =>
                            {
                                // Do we need to worry about this pattern for this file?
                                var patternDetails = kvp.Value;
                                return !patternDetails.IgnorePath(filename) &&
                                       (string.IsNullOrEmpty(patternDetails.Cue) // No requirements for file content
                                        || lines.Any(l => l.Contains(patternDetails.Cue))); // File contains required cue
                            }).ToDictionary(k => k.Key, k => k.Value.Reason)
                            : null;

                    var errors = new List<string>();
                    var warnings = new List<string>();
                    // Track already reported issues for this file to avoid duplicate reports
                    var reportedMatches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    // Per-file tracking for multiline pattern faults
                    var multiLinePatternFaults = new Dictionary<Pattern, string>();
                    var multiLinePatternFaultLocations = new Dictionary<Pattern, int>();

                    foreach (var line in lines)
                    {
                        lineNum++;
                        if (forbiddenPatternsForThisFile != null)
                        {
                            foreach (var pattern in forbiddenPatternsForThisFile.Keys.Where(p => p.IsMatch(line)))
                            {
                                var parts = pattern.PatternString.Split('\n');
                                var matched = true;
                                // Watch for multi-line forbidden patterns
                                for (var i = 1; i < parts.Length; i++)
                                {
                                    if (!lines[lineNum + i - 1].Contains(parts[i].Trim()))
                                    {
                                        matched = false;
                                        break;
                                    }
                                }
                                if (matched)
                                {
                                    var patternDetails = forbiddenPatternsByFileMask[fileMask][pattern];
                                    var why = patternDetails.Reason;
                                    // Avoid reporting the same reason at the same file:line more than once
                                    var matchKey = filename + ":" + lineNum + ":" + why;
                                    if (reportedMatches.Contains(matchKey))
                                        continue;
                                    reportedMatches.Add(matchKey);
                                    var result = CheckForToleratedError(patternDetails, errors, warnings, errorCounts, out var tolerated);
                                    result.Add("Found prohibited use of");
                                    result.Add("\"" + pattern.PatternString.Replace("\n", "\\n") + "\"");
                                    result.Add("(" + why + ")");
                                    result.Add($" at {Path.GetFileName(filename)} in {filename}:line {lineNum}");
                                    result.Add(line);
                                    if (tolerated != null)
                                    {
                                        result.Add(tolerated);
                                    }
                                    result.Add(string.Empty);
                                }
                            }
                        }

                        if (requiredPatternsObservedInThisFile != null)
                        {
                            foreach (var pattern in requiredPatternsObservedInThisFile.Keys)
                            {
                                if (pattern.IsMatch(line))
                                {
                                    // Watch for multi-line patterns - we may match first line of pattern but not next, and we want to report that
                                    var parts = pattern.PatternString.Split('\n');
                                    requiredPatternsObservedInThisFile[pattern] = true;
                                    for (var i = 1; i < parts.Length; i++)
                                    {
                                        if (!lines[lineNum + i - 1].Contains(parts[i].Trim()))
                                        {
                                            multiLinePatternFaults[pattern] = lines[lineNum + i - 1].Trim();
                                            multiLinePatternFaultLocations[pattern] = lineNum + 1;
                                            requiredPatternsObservedInThisFile[pattern] = false;
                                        }
                                    }
                                    break;
                                }
                            }
                        }
                    }

                    if (requiredPatternsObservedInThisFile != null)
                    {
                        foreach (var requirement in requiredPatternsObservedInThisFile.Where(p => !p.Value))
                        {
                            var pattern = requirement.Key;
                            multiLinePatternFaults.TryGetValue(pattern, out var fault);
                            var patternDetails = requiredPatternsByFileMask[fileMask][pattern];
                            var why = string.Format(patternDetails.Reason, fault ?? String.Empty);
                            var result = CheckForToleratedError(patternDetails, errors, warnings, errorCounts, out var tolerated);

                            result.Add("Did not find required use of");
                            result.Add("\"" + pattern.PatternString.Replace("\n","\\n") + "\"");
                            if (multiLinePatternFaultLocations.TryGetValue(pattern, out var lineNumber))
                            {
                                result.Add("(" + why + ") at");
                                result.Add(filename + "(" + lineNumber + ")");
                            }
                            else
                            {
                                result.Add("(" + why + ") in");
                                result.Add(filename);
                            }

                            if (tolerated != null)
                            {
                                result.Add(tolerated);
                            }
                            result.Add(string.Empty);
                        }
                    }

                    if (errors.Any())
                    {
                        results.Add(string.Join(Environment.NewLine, errors));
                    }

                    if (warnings.Any())
                    {
                        Console.WriteLine();
                        var previousWarning = string.Empty;
                        foreach (var warning in warnings)
                        {
                            if (string.IsNullOrEmpty(previousWarning))
                            {
                                Console.Write(@"WARNING: ");
                            }
                            Console.WriteLine(previousWarning = warning);
                        }
                    }
                }
            }

            if (TODOs.Any())
            {
                Console.WriteLine();
                Console.WriteLine(@"WARNING: Found these TODO entries (forms acknowledged as not yet appearing in any test) in TestRunnerLib\TestRunnerFormLookup.csv:");
                foreach (var todo in TODOs)
                {
                    Console.WriteLine(todo);
                }
            }

            // Make sure that we tighten the restrictions as tolerated errors are resolved
            foreach (var toleratedError in errorCounts)
            {
                var pattern = toleratedError.Key;
                var incidents = toleratedError.Value;
                if (incidents < pattern.NumberOfToleratedIncidents)
                {
                    results.Add(string.Format("The inspection \"{0}\" is configured to tolerate exactly {1} existing incidents, but only {2} were encountered. To prevent new incidents, the tolerance count must be set to {2} in CodeInspectionTest.cs",
                        pattern.Reason, pattern.NumberOfToleratedIncidents, incidents));
                }
                patternsWithToleranceCounts.Remove(pattern); // This has been noted
            }
            results.AddRange(patternsWithToleranceCounts.Select(pattern => $"The inspection \"{pattern.Reason}\" is configured to tolerate exactly {pattern.NumberOfToleratedIncidents} existing incidents, but none were encountered. To prevent new incidents, the tolerance count must be removed in CodeInspectionTest.cs"));

            if (results.Any())
            {
                var commentCues = new[] // Things that may appear in error list that are not themselves errors
                {
                    "non-shared resource(s) should be moved from", 
                    "This can be done with command", 
                    "AssortResources.exe"
                };

                var resultsCount = results.Count(r => !string.IsNullOrEmpty(r) && !commentCues.Any(r.Contains));
                results.Insert(0, string.Empty);
                results.Insert(0, string.Format("{0} code inspection failures found:", resultsCount));
                results.Add(string.Empty);
                results.Add(
                    "Help may be available on the Skyline developer Wiki at https://skyline.ms/wiki/home/development/page.view?name=Skyline%20Custom%20Code%20Inspections");
                AssertEx.Fail(string.Join(Environment.NewLine, results));
            }
        }

        public class Pattern
        {
            public string PatternString;
            public Regex RegExPattern;
            public string PatternExceptionString; // Pattern does not hit if the line includes this string

            public Pattern(string patternString, bool isRegEx, string patternExceptionString)
            {
                PatternString = patternString;
                RegExPattern = isRegEx ? new Regex(patternString, RegexOptions.CultureInvariant | RegexOptions.CultureInvariant | RegexOptions.Compiled) : null;
                PatternExceptionString = patternExceptionString;
            }

            public bool IsRegEx => RegExPattern != null;

            public bool IsMatch(string s)
            {
                if (RegExPattern?.IsMatch(s) ?? s.Contains(PatternString.Split('\n')[0].Trim())) // Watch for multiline string matches
                {
                    return string.IsNullOrEmpty(PatternExceptionString) || !s.Contains(PatternExceptionString);
                }

                return false;
            }
        }

        public class PatternDetails
        {
            public string Cue; // If non-empty, pattern only applies to files containing this cue
            public string Reason; // Note to show on failure
            public string[] IgnoredFileMasks; // Don't flag on hits in files that contain these strings in their full paths
            public string[] RequiredPathMasks; // If non-empty, ONLY flag hits in files whose full path contains one of these
            public Level FailureType;  // Is failure an error, or just a warning?
            public int NumberOfToleratedIncidents; // Some inspections we won't fix yet, but we don't want to see any new ones either

            public PatternDetails(string cue,string reason, string[] ignoredFileMasks, Level failureType, int numberOfToleratedIncidents,
                string[] requiredPathMasks = null) 
            {
                Cue = cue;
                Reason = reason;
                IgnoredFileMasks = ignoredFileMasks;
                FailureType = failureType;
                NumberOfToleratedIncidents = numberOfToleratedIncidents;
                RequiredPathMasks = requiredPathMasks;
            }

            public bool IgnorePath(string path)
            {
                if (string.IsNullOrEmpty(path))
                {
                    return true;
                }

                var lowerPath = path.ToLowerInvariant();

                // A path-scoped rule applies to one directory only. This is how a rule can name a
                // DIRECTORY rather than a namespace - necessary because Common, CommonBaseUI and
                // CommonUtil all share the pwiz.Common.* namespace root, so a namespace cue cannot
                // tell them apart.
                if (RequiredPathMasks != null && !RequiredPathMasks.Any(d => lowerPath.Contains(d.ToLowerInvariant())))
                {
                    return true;
                }

                return IgnoredFileMasks != null && IgnoredFileMasks.Any(d => lowerPath.Contains(d.ToLowerInvariant()));
            }
        }
        private readonly Dictionary<string, Dictionary<Pattern, PatternDetails>> forbiddenPatternsByFileMask = new Dictionary<string, Dictionary<Pattern, PatternDetails>>();
        private readonly Dictionary<string, Dictionary<Pattern, PatternDetails>> requiredPatternsByFileMask = new Dictionary<string, Dictionary<Pattern, PatternDetails>>();
        private readonly HashSet<PatternDetails> patternsWithToleranceCounts = new HashSet<PatternDetails>();

        private enum Inspection { Forbidden, Required }
        public enum Level { Warn, Error }

        private HashSet<string> allFileMasks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Return a list of directories that we don't care about from a strictly Skyline point of view
        private string[] NonSkylineDirectories()
        {
            return new[] {@"TestRunner", @"SkylineTester", @"SkylineNightly", "Executables", "CommonTest" };
        }
        
        // Return a list of files and directories allowed to use PInvoke
        private string[] DllImportAllowedUsageFilesAndDirectories()
        {
            // Paths start in pwiz_tools\Skyline, pwiz_tools\Skyline\..\Shared\Common, or pwiz_tools\Skyline\..\Shared\CommonUtil
            return new[] {
                // PInvoke API and associated check are allowed to use [DllImport]
                @"SystemUtil\PInvoke",
                @"TestRunnerLib\PInvoke",
                @"TestUI\CodeInspectionTest.cs",
                @"Test\PlatformNeutralPInvokeTest.cs",
                
                // Classes allowed limited use of the [DllImport] attribute outside the PInvoke API.
                // To be added to this list, a class must:
                //   (1) Use methods marked with [DllImport] not already implemented in PInvoke
                //   (2) Be the only use of those methods
                //   (3) Have circumstances where adding new functions to PInvoke (even if only used once)
                //       is difficult for one or more reasons including:
                //        * Includes > 20 LOC modeling Win32 types
                //        * Uses unsafe methods
                @"Util\MemoryInfo.cs", 
                @"Util\UtilIO.cs",
                @"TestRunner\UnusedPortFinder.cs",
                @"TestRunnerLib\RunTests.cs",
                @"TestRunnerLib\MiniDump.cs",
                @"SystemUtil\FileLockingProcessFinder.cs",

                // Ignore 3rd party libraries
                @"Executables"
                // ZedGraph would also be excluded, but it lives in a directory not covered by static analysis
            };
        }

        // Prepare a list of files that we never need to deal with for L10N
        // Directories and files that are not localized. Previously parsed from KeepResx\Program.cs
        // at runtime, now maintained inline since KeepResx was removed (superseded by DevTools\ResourcesOrganizer).

        private string[] NonLocalizedFiles()
        {
            var root = GetCodeBaseRoot(out var thisFile);
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root + "\\Executables\\DevTools"))
            {
                return null; // Not an installation with code alongside
            }

            var result = new List<string>();

            // Directories and files that we don't localize (formerly maintained in KeepResx\Program.cs)
            result.Add("msconvertgui\\");
            result.Add("seems\\");
            result.Add("shared\\zedgraph\\");
            result.Add("shared\\proteomedb\\forms\\proteomedbform.resx");
            result.Add("skyline\\executables\\autoqc\\");
            result.Add("skyline\\executables\\skylinerunner\\");
            result.Add("skyline\\executables\\tools\\exampleargcollector\\");
            result.Add("skyline\\executables\\tools\\exampleinteractivetool\\");
            result.Add("skyline\\executables\\tools\\xltcalc\\c#\\skylineintegration\\properties\\resources.resx");
            result.Add("skyline\\controls\\startup\\tutoriallinkresources.resx");
            result.Add("skyline\\skylinenightly\\");
            result.Add("skyline\\skylinetester\\");
            result.Add("skyline\\testutil\\");

            // Additional files and directories that don't require L10N
            result.Add("CommandArgUsage.designer.cs");
            result.Add("ActionBoxControl.Designer.cs");
            result.Add("Model\\AuditLog\\AuditLogStrings.Designer.cs");
            result.Add("Model\\AuditLog\\EnumNames.Designer.cs");
            result.Add("Model\\AuditLog\\PropertyElementNames.Designer.cs");
            result.Add("Model\\AuditLog\\PropertyNames.Designer.cs");
            result.Add("AsyncRenderControl.Designer.cs");
            result.Add("AsyncChromatogramsGraph2.designer.cs");
            result.Add("MsGraphExtension.designer.cs");
            result.Add("QuantificationStrings.Designer.cs");
            result.Add("ColorGrid.Designer.cs");
            result.Add("ColumnCaptions.Designer.cs");
            result.Add("ColumnToolTips.Designer.cs");
            result.Add("FormulaBox.Designer.cs"); // Has special handling for L10N in FormulaBox.cs
            result.Add("GroupComparisonStrings.Designer.cs");
            result.Add("RecentFileControl.Designer.cs");
            result.Add("settings.designer.cs");
            result.Add("resources.designer.cs");
            result.Add("Executables\\Tools\\MSstats");
            result.Add("Executables\\Tools\\MS1Probe");
            result.Add("Executables\\Tools\\Skyline Gadget");
            result.Add("Executables\\Tools\\QuaSAR");
            result.Add("Executables\\Tools\\SProCoP");
            result.Add("Executables\\Tools\\TestArgCollector");
            result.Add("Executables\\Tools\\ExampleInteractiveTool");
            result.Add("Executables\\DevTools");
            result.Add("Executables\\Tools\\SkylineMcp");
            return result.ToArray();
        }

        void AddTextInspection(string fileMask, // Which files?
            Inspection inspectionType, // Required, or forbidden?
            Level failureType, // Is a failure an error, or a warning
            string[] ignoredDirectories, // Areas to disregard
            string cue, // If non-empty, only perform the inspection if file contains this cue
            string[] patterns, // What we're looking out for (may contain \n)
            bool isRegEx, // Is the pattern a regular expression?
            string reason, // Explanation on failure
            string patternException = null, // Optional string which exempts a pattern match if found in matching line
            int numberToleratedAsWarnings = 0, // Some inspections we won't fix yet, but we don't want to see any new ones either
            string[] requiredPathMasks = null) // If non-empty, restrict the inspection to these directories
        {
            foreach (var pattern in patterns)
            {
                AddTextInspection(fileMask, inspectionType, failureType, ignoredDirectories, cue, pattern, isRegEx, reason, patternException, numberToleratedAsWarnings, requiredPathMasks);
            }
        }

        void AddTextInspection(string fileMask,  // Which files?
            Inspection inspectionType, // Required, or forbidden?
            Level failureType, // Is a failure an error, or a warning
            string[] ignoredDirectories, // Areas to disregard
            string cue, // If non-empty, only perform the inspection if file contains this cue
            string pattern,  // What we're looking out for (may contain \n)
            bool isRegEx, // Is the pattern a regular expression?
            string reason, // Explanation on failure
            string patternException = null, // Optional string which exempts a pattern match if found in matching line
            int numberToleratedAsWarnings = 0, // Some inspections we won't fix yet, but we don't want to see any new ones either
            string[] requiredPathMasks = null) // If non-empty, restrict the inspection to these directories
        {
            allFileMasks.Add(fileMask);
            var rules = inspectionType == Inspection.Forbidden ? forbiddenPatternsByFileMask : requiredPatternsByFileMask;
            if (!rules.ContainsKey(fileMask))
            {
                rules.Add(fileMask, new Dictionary<Pattern, PatternDetails>());
            }
            var patterns = rules[fileMask];
            var patternDetails = new PatternDetails(cue, reason, ignoredDirectories, failureType, numberToleratedAsWarnings, requiredPathMasks);
            patterns.Add(new Pattern(pattern, isRegEx, patternException), patternDetails);
            if (numberToleratedAsWarnings > 0)
            {
                patternsWithToleranceCounts.Add(patternDetails); // Track these so we know when more are tolerated than necessary
            }
        }

        private void InspectRedundantCsprojResourcesFromSolution(string root, List<string> errors)
        {
            var redundancyExceptions = new Dictionary<string, HashSet<string>>
            {
                // The Skyline document icons need to be Content to be registered with the system
                {"Skyline.csproj", new HashSet<string>{"Skyline_Daily.ico", "Skyline.ico", "SkylineData.ico", "SkylineDoc.ico"}}
            };

            string slnPath = Path.Combine(root, "Skyline.sln");
            if (!File.Exists(slnPath))
            {
                errors.Add("Could not find Skyline.sln to inspect project resource redundancy.");
                return;
            }

            var csprojPaths = File.ReadAllLines(slnPath)
                .Where(line => line.Trim().StartsWith("Project(") && line.Contains(".csproj"))
                .Select(line =>
                {
                    var parts = line.Split('"');
                    return parts.Length >= 6 ? GetFullPath(root, parts[5].Replace('\\', Path.DirectorySeparatorChar)) : null;
                })
                .Where(File.Exists)
                .ToList();

            foreach (var csprojPath in csprojPaths)
            {
                var csprojName = Path.GetFileName(csprojPath);
                var projectDir = Path.GetDirectoryName(csprojPath);
                if (projectDir == null)
                    continue;

                var resxPath = Path.Combine(projectDir, "Properties", "Resources.resx");
                if (!File.Exists(resxPath))
                    continue;

                var resxDoc = XDocument.Load(resxPath);
                var resxDir = Path.GetDirectoryName(resxPath) ?? string.Empty;
                var resxFiles = resxDoc.Descendants("data")
                    .Where(d =>
                        d.Attribute("type")?.Value.StartsWith("System.Resources.ResXFileRef") == true &&
                        d.Element("value") != null)
                    .Select(d =>
                    {
                        var relativePath = d.Element("value")!.Value.Split(';')[0].Trim();
                        var absolutePath = GetFullPath(resxDir, relativePath);
                        return absolutePath;
                    })
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                var csprojDoc = XDocument.Load(csprojPath);
                var includedFiles = csprojDoc.Descendants()
                    .Where(e =>
                        // e.Name.LocalName == "None" ||    // Okay as a way to increase visibility in project files
                        e.Name.LocalName == "Content" ||
                        e.Name.LocalName == "EmbeddedResource")
                    .Select(e => e.Attribute("Include")?.Value)
                    // ReSharper disable once PossibleNullReferenceException
                    .Where(path => !string.IsNullOrEmpty(path) && !path.Contains("*")) // Avoid wildcard paths like *.xsd
                    .ToList();

                var redundantItems = includedFiles
                    .Select(path => new
                    {
                        Original = path,
                        Absolute = GetFullPath(projectDir, path)
                    })
                    .Where(p => resxFiles.Contains(p.Absolute))
                    .Select(p => p.Original)
                    .ToList();

                foreach (var item in redundantItems)
                {
                    if (redundancyExceptions.TryGetValue(csprojName, out var fileExceptions) && fileExceptions.Contains(item))
                        continue;

                    errors.Add($"Redundant resource declaration in {csprojName}: \"{item}\" is already embedded via Resources.resx.");
                }
            }
        }

        private string GetFullPath(string rootDir, string relativePath)
        {
            try
            {
                return Path.GetFullPath(Path.Combine(rootDir, relativePath));
            }
            catch (Exception e)
            {
                Assert.Fail($"Unexpected error creating full path from '{rootDir}' and relative path '{relativePath}'", e);
                return null;
            }
        }
    }
}

