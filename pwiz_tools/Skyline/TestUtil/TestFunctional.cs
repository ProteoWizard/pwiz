/*
 * Original author: Brendan MacLean <brendanx .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2009 University of Washington - Seattle, WA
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
using System.Data;
using System.Data.SQLite;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using DigitalRune.Windows.Docking;
using ExcelDataReader;
using JetBrains.Annotations;
// using Microsoft.Diagnostics.Runtime; only needed for stack dump logic, which is currently disabled
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.BiblioSpec.IO;
using pwiz.Common.Collections;
using pwiz.Common.Controls;
using pwiz.Common.DataBinding;
using pwiz.Common.GUI;
using pwiz.Common.SystemUtil;
using pwiz.CommonMsData;
using pwiz.ProteomeDatabase.Fasta;
using pwiz.ProteowizardWrapper;
using pwiz.Skyline;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Controls;
using pwiz.Skyline.Controls.Databinding;
using pwiz.Skyline.Controls.Graphs;
using pwiz.Skyline.Controls.GroupComparison;
using pwiz.Skyline.Controls.SeqNode;
using pwiz.Skyline.Controls.Startup;
using pwiz.Skyline.EditUI;
using pwiz.Skyline.FileUI;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Find;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Results.Scoring;
using pwiz.Skyline.Properties;
using pwiz.Skyline.SettingsUI;
using pwiz.Skyline.ToolsUI;
using pwiz.Skyline.Util;
using pwiz.Skyline.Util.Extensions;
using TestRunnerLib;
using ZedGraph;
using SampleType = pwiz.Skyline.Model.DocSettings.AbsoluteQuantification.SampleType;

namespace pwiz.SkylineTestUtil
{
    /// <summary>
    /// Test method attribute which excludes the test from SkylineTester's list of tutorial L10N checks.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public sealed class NoLocalizationAttribute : Attribute
    {
    }

    [AttributeUsage(AttributeTargets.Method)]
    public sealed class MinidumpLeakThresholdAttribute : Attribute
    {
        public MinidumpLeakThresholdAttribute(int thresholdMB)
        {
            ThresholdMB = thresholdMB;
        }

        public int ThresholdMB { get; private set; }
    }

    /// <summary>
    /// Test method attribute which specifies a test is not suitable for use with Unicode paths
    /// N.B. it's usually better to fix the test than to exclude it from Unicode testing
    /// The problem is that some external tool or library doesn't handle Unicode properly. We deal with
    /// that by passing windows 8.3 short paths in arguments to such tools where Skyline invokes them.
    /// 
    /// Note that the constructor expects a string explaining why a test is unsuitable for use with Unicode 
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public sealed class NoUnicodeTestingAttribute : Attribute
    {
        public string Reason { get; private set; } // Reason for declaring test as unsuitable for unicode

        public NoUnicodeTestingAttribute(string reason)
        {
            Reason = reason; // e.g. "Invokes external tool that doesn't handle unicode"
        }

    }

    /// <summary>
    /// Test method attribute which specifies a test is not suitable for parallel testing
    /// (e.g. memory hungry or writes to the filesystem outside of the test's working directory)
    /// Note that the constructor expects a string explaining why a test is unsuitable for parallel use 
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public sealed class NoParallelTestingAttribute : Attribute
    {
        public string Reason { get; private set; } // Reason for declaring test as unsuitable for parallel use

        public NoParallelTestingAttribute(string reason)
        {
            Reason = reason; // Usually one of the strings in TestExclusionReason
        }

    }

    // Some common reasons for excluding test from nightly and/or parallel testing
    //
    // CONSIDER: in future we might want more find-grained test exclusion handling
    // For example RESOURCE_INTENSIVE tests might actually work in parallel with beefier workers,
    // VENDOR_FILE_LOCKING and SHARED_DIRECTORY_WRITE might be able to run on workers so long as
    // all instances are queued on same worker
    public class TestExclusionReason
    {
        public const string RESOURCE_INTENSIVE = "Resource heavy test, best to run on server instead of worker";
        public const string EXCESSIVE_TIME = "Requires more time than can be justified in nightly tests";
        public const string VENDOR_FILE_LOCKING = "Vendor readers require exclusive read access";
        public const string SHARED_DIRECTORY_WRITE = "Requires write access to directory shared by all workers";
        public const string ZIP_INSIDE_ZIP = "ZIP inside ZIP does not seem to work on MACS2";
        public const string DOCKER_ROOT_CERTS = "Docker runners do not yet have access to the root certificates needed for Koina";
        public const string WEB_BROWSER_USE = "WebBrowser class throws UnauthorizedAccessException on Wine";
    }

    /// <summary>
    /// Test method attribute which specifies a test is not suitable for automated nightly testing
    /// (e.g. memory hungry or excessively time consuming)
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public sealed class NoNightlyTestingAttribute : Attribute
    {
        public string Reason { get; private set; } // Reason for declaring test as unsuitable for Nightly

        public NoNightlyTestingAttribute(string reason)
        {
            Reason = reason; // Usually one of the strings in TestExclusionReason
        }

    }

    /// <summary>
    /// All Skyline functional tests MUST derive from this base class.
    /// Perf tests (long running, huge-data-downloading) should be declared
    /// in the TestPerf namespace, where they receive special handling so as
    /// to not disturb the normal, frequent use of the main body of tests.
    /// </summary>
    public abstract class AbstractFunctionalTest : AbstractUnitTestEx
    {
        private const int SLEEP_INTERVAL = 100;
        public const int WAIT_TIME = 3 * 60 * 1000;    // 3 minutes (was 1 minute, but in code coverage testing that may be too impatient)

        private bool _testCompleted;
        private ScreenshotManager _shotManager;

        protected ScreenshotManager ScreenshotManager
        {
            get
            {
                Assume.IsNotNull(_shotManager); // This should be available when it is accessed, i.e. IsRecordingScreenshots
                Assume.IsTrue(IsCoverShotMode); // This should only be necessary in IsCoverShotMode for composing cover shots from multiple screenshots
                return _shotManager;
            }
        }

        public static SkylineWindow SkylineWindow { get { return Program.MainWindow; } }

        /// <summary>
        /// Scales a window size written for 100% display scale, as tests set sizes for tutorial
        /// screenshots, to the display scale the test runs at, the way the window's own contents
        /// scale: the client area by the font-based layout ratio (WinForms AutoScaleMode.Font, about
        /// 1.67 x 1.54 at 150%) and the title bar and borders as Windows draws them at the current
        /// DPI. A window the test sizes then keeps the proportions of one sized by its designer.
        /// Unchanged at 100%.
        /// </summary>
        public static Size ScaledSize(Control window, int width, int height)
        {
            if (!DpiScale.IsScaled(window))
                return new Size(width, height);
            var ratio = GetLayoutScale(window);
            float dpiFactor = DpiScale.Factor(window);
            return new Size(ScaleWindowLength(width, window.Width - window.ClientSize.Width, dpiFactor, ratio.Width),
                ScaleWindowLength(height, window.Height - window.ClientSize.Height, dpiFactor, ratio.Height));
        }

        /// <summary>
        /// Scales a window width written for 100% display scale, as <see cref="ScaledSize"/> does.
        /// </summary>
        public static int ScaledWidth(Control window, int width)
        {
            if (!DpiScale.IsScaled(window))
                return width;
            return ScaleWindowLength(width, window.Width - window.ClientSize.Width, DpiScale.Factor(window),
                GetLayoutScale(window).Width);
        }

        /// <summary>
        /// Scales a window height written for 100% display scale, as <see cref="ScaledSize"/> does.
        /// </summary>
        public static int ScaledHeight(Control window, int height)
        {
            if (!DpiScale.IsScaled(window))
                return height;
            return ScaleWindowLength(height, window.Height - window.ClientSize.Height, DpiScale.Factor(window),
                GetLayoutScale(window).Height);
        }

        /// <summary>
        /// Scales a width inside a window written for 100% display scale, like a grid column width,
        /// by the window's font-based layout scale, so that it fits the same text it fit at 100%.
        /// Unchanged at 100%.
        /// </summary>
        public static int ScaledContentWidth(Control window, int width)
        {
            if (!DpiScale.IsScaled(window))
                return width;
            return (int) Math.Round(width * GetLayoutScale(window).Width);
        }

        /// <summary>
        /// Scales a height inside a window written for 100% display scale, like a splitter distance,
        /// as <see cref="ScaledContentWidth"/> scales a width.
        /// </summary>
        public static int ScaledContentHeight(Control window, int height)
        {
            if (!DpiScale.IsScaled(window))
                return height;
            return (int) Math.Round(height * GetLayoutScale(window).Height);
        }

        /// <summary>
        /// Scales a distance in pixels written for 100% display scale, like a gap between windows,
        /// by the display scale.
        /// </summary>
        public static int Scaled(int pixels)
        {
            return DpiScale.Scale(SkylineWindow, pixels);
        }

        // Skyline forms are laid out at 96 DPI with this AutoScaleDimensions. WinForms replaces a form's
        // AutoScaleDimensions with the current dimensions once it has scaled, so a live form cannot say.
        private static readonly SizeF DESIGN_AUTOSCALE_DIMENSIONS = new SizeF(6, 13);

        private static SizeF GetLayoutScale(Control window)
        {
            // A window that does not scale by font, like a floating docking window, holds forms that do
            var form = window as ContainerControl;
            if (form == null || form.AutoScaleMode != AutoScaleMode.Font)
                form = SkylineWindow;
            var current = form.CurrentAutoScaleDimensions;
            return new SizeF(current.Width / DESIGN_AUTOSCALE_DIMENSIONS.Width,
                current.Height / DESIGN_AUTOSCALE_DIMENSIONS.Height);
        }

        private static int ScaleWindowLength(int length, int nonClient, float dpiFactor, float layoutScale)
        {
            // The client part of the 100% length, without the 100% title bar or border
            double client = length - nonClient / dpiFactor;
            return (int) Math.Round(client * layoutScale) + nonClient;
        }

        private bool _forceMzml;

        protected bool ForceMzml
        {
            get { return _forceMzml; }
            set
            {
                // Don't force mzML during screenshots
                _forceMzml = value && !IsRecordingScreenShots;
                // Unless specifically requested to force mzML even during screenshots
                _forceMzml = _forceMzml || ForceMzmlInScreenShots;
            }
        }

        protected bool ForceMzmlInScreenShots { get; set; }

        protected static bool LaunchDebuggerOnWaitForConditionTimeout { get; set; } // Use with caution - this will prevent scheduled tests from completing, so we can investigate a problem

        protected virtual bool UseRawFiles
        {
            get
            {
                return !ForceMzml &&
                    ExtensionTestContext.CanImportThermoRaw &&
                    ExtensionTestContext.CanImportAgilentRaw &&
                    ExtensionTestContext.CanImportAbWiff &&
                    ExtensionTestContext.CanImportWatersRaw;
            }
        }

        protected string ExtThermoRaw
        {
            get { return UseRawFiles ? ExtensionTestContext.ExtThermoRaw : ExtensionTestContext.ExtMzml; }
        }

        protected string ExtAbWiff
        {
            get { return UseRawFiles ? ExtensionTestContext.ExtAbWiff : ExtensionTestContext.ExtMzml; }
        }

        protected string ExtAgilentRaw
        {
            get { return UseRawFiles ? ExtensionTestContext.ExtAgilentRaw : ExtensionTestContext.ExtMzml; }
        }

        protected string ExtWatersRaw
        {
            get { return UseRawFiles ? ExtensionTestContext.ExtWatersRaw : ExtensionTestContext.ExtMzml; }
        }

        protected void RunWithOldReports(Action test)
        {
            TestContext.Properties["LiveReports"] = false.ToString();
            test();
        }

        /// <summary>
        /// For use when <see cref="ShowStartPage"/> is true to initiate audit logging when
        /// Skyline is first shown.
        /// </summary>
        protected void ShowSkyline(Action act)
        {
            ShowDialog<SkylineWindow>(act);
            SkylineWindow.DocumentChangedEvent += OnDocumentChangedLogging;
        }

        protected static TDlg ShowDialog<TDlg>(Action act, int millis = -1) where TDlg : Form
        {
            var existingDialog = FindOpenForm<TDlg>();
            if (existingDialog != null)
            {
                var messageDlg = existingDialog as CommonAlertDlg;
                if (messageDlg == null)
                    AssertEx.IsNull(existingDialog, typeof(TDlg) + " is already open");
                else
                    Assert.Fail(typeof(TDlg) + " is already open with the message: " + messageDlg.Message);
            }

            SkylineBeginInvoke(act);
            TDlg dlg;
            if (millis == -1)
                dlg = WaitForOpenForm<TDlg>();
            else
                dlg = WaitForOpenForm<TDlg>(millis);
            Assert.IsNotNull(dlg);

            return dlg;
        }

        private static void EnsureScreenshotIcon(Form dlg)
        {
            if (IsRecordingScreenShots && dlg.ShowIcon && !ReferenceEquals(dlg, SkylineWindow))
            {
                // If the form has the current Skyline resource Icon, but it is not the same
                // as the Skyline window icon, use the Skyline window icon to avoid recording
                // screenshots of the Skyline-daily icon. Above 100% the form holds that icon
                // with frames added at the scaled title bar sizes (DpiFormIcons).
                RunUI(() =>
                {
                    using var skylineIcon = Resources.Skyline;
                    var isSkylineIcon = AreIconsEqual(dlg.Icon, skylineIcon) ||
                                        AreIconsEqual(dlg.Icon, DpiFormIcons.GetIcon(dlg, skylineIcon));
                    if (isSkylineIcon && !AreIconsEqual(dlg.Icon, SkylineWindow.Icon))
                        dlg.Icon = SkylineWindow.Icon;
                });
            }
        }

        private static bool AreIconsEqual(Icon icon1, Icon icon2)
        {
            using var ms1 = new MemoryStream();
            using var ms2 = new MemoryStream();

            icon1.Save(ms1);
            icon2.Save(ms2);

            return ms1.ToArray().SequenceEqual(ms2.ToArray());
        }

        /// <summary>
        /// Brings up a dialog where the Type might be the same as a form which is already open.
        /// </summary>
        protected static TDlg ShowNestedDlg<TDlg>(Action act) where TDlg : Form
        {
            var existingDialogs = FormUtil.OpenForms.OfType<TDlg>().Select(ReferenceValue.Of).ToHashSet();
            SkylineBeginInvoke(act);
            TDlg result = null;
            WaitForCondition(() => null != (result =
                FormUtil.OpenForms.OfType<TDlg>().FirstOrDefault(form => !existingDialogs.Contains(form))));
            return result;
        }

        public static void RunUIForScreenShot([InstantHandle] Action act)
        {
            if (IsPauseForScreenShots)
                RunUI(act);
        }

        public static void RunUI([InstantHandle] Action act)
        {
            SkylineInvoke(() =>
            {
                try
                {
                    act();
                }
                catch (Exception e)
                {
                    Assert.Fail(e.ToString());
                }
            });
        }

        public static T RunUIFunc<T>([InstantHandle] Func<T> func)
        {
            T result = default;
            SkylineInvoke(() =>
            {
                try
                {
                    result = func();
                }
                catch (Exception e)
                {
                    Assert.Fail(e.ToString());
                }
            });
            return result;
        }

        /// <summary>
        /// Convenience function for getting a value from the UI thread
        /// e.g. var value = CallUI(() => control.Value);
        /// </summary>
        public T CallUI<T>([InstantHandle] Func<T> func)
        {
            T result = default;
            RunUI(() => result = func());
            return result;
        }

        protected virtual bool ShowStartPage {get { return false; }}
        protected virtual List<string> SetMru { get { return new List<string>(); } }

        /// <summary>
        /// Command-line arguments passed to <see cref="Program.Main"/> for this test
        /// run. Default null -- behave like an unargumented Skyline.exe launch.
        /// Override to exercise the Program.Main argument-parsing path (e.g. --opendoc,
        /// --start-page=true|false).
        /// </summary>
        protected virtual string[] LaunchArgs => null;

        private static void SkylineInvoke(Action act)
        {
            var form = (SkylineWindow as FormEx) ?? FindOpenForm<StartPage>();
            if (form.InvokeRequired)
            {
                HangDetection.InterruptWhenHung(()=> form.Invoke(act));
            }
            else
            {
                act(); // Already on the UI thread
            }
        }

        private static void SkylineBeginInvoke(Action act)
        {
            if (null != SkylineWindow)
            {
                SkylineWindow.BeginInvoke(act);
            }
            else
            {
                FindOpenForm<StartPage>().BeginInvoke(act);
            }
        }

        /// <summary>
        /// Shows a dialog and executes a test action on the dialog.
        /// </summary>
        /// <param name="showDlgAction">Action which causes the dialog to be shown</param>
        /// <param name="exerciseDlgAction">Action which can do some things and then must close the dialog.</param>
        protected static void RunDlg<TDlg>([InstantHandle] Action showDlgAction,
            [InstantHandle] [NotNull] Action<TDlg> exerciseDlgAction)
            where TDlg : Form
        {
            bool showDlgActionCompleted = false;
            TDlg dlg = ShowDialog<TDlg>(() =>
            {
                showDlgAction();
                showDlgActionCompleted = true;
            });
            OkDialog(dlg, () => exerciseDlgAction(dlg));
            WaitForConditionUI(() => showDlgActionCompleted);
        }

        /// <summary>
        /// Waits for a native dialog (a Win32 "#32770") of the given type to appear in this process and returns its
        /// automation wrapper -- the native-dialog analog of <see cref="WaitForOpenForm{TDlg}(int)"/>.
        /// </summary>
        protected static TDlg WaitForNativeDlg<TDlg>() where TDlg : NativeDialog
        {
            TDlg dlg = null;
            WaitForCondition(() => null != (dlg = NativeDialog.GetOpenDialogs(CancellationToken.None)
                .OfType<TDlg>().FirstOrDefault()));
            return dlg;
        }

        /// <summary>
        /// Shows a native dialog and drives it with an action that runs on the TEST thread, the way the connector
        /// drives one from the pipe thread. A native dialog is driven by thread-agnostic Win32 messages that its
        /// modal loop (running on the UI thread) pumps, so the action has to run off the UI thread, leaving that
        /// loop free to pump each step -- an action marshaled onto the UI thread would block the loop instead, and
        /// the gestures that go through the dialog-watch refuse to run there.
        /// </summary>
        protected static void RunLongNativeDlg<TDlg>([InstantHandle] Action showDlgAction,
            [InstantHandle] [NotNull] Action<TDlg> exerciseDlgAction) where TDlg : NativeDialog
        {
            bool showDlgActionCompleted = false;
            SkylineBeginInvoke(() =>
            {
                showDlgAction();
                showDlgActionCompleted = true;
            });
            var dlg = WaitForNativeDlg<TDlg>();
            // The gestures wait on the dialog with no deadline of their own (see NativeFileDialog.EnterPath), so a
            // dialog that never reaches the state one is waiting for would hang the run without a thread dump.
            HangDetection.InterruptWhenHung(() => exerciseDlgAction(dlg));
            WaitForConditionUI(() => showDlgActionCompleted);
        }

        /// <summary>
        /// Shows a dialog and tests the dialog by invoking an action on the test thread.
        /// Unlike <see cref="RunDlg{TDlg}"/>, the test action runs on the test thread instead of the
        /// event thread. This method can be used for testing dialogs which in turn bring up other dialogs,
        /// or which for other reasons cannot be tested by RunDlg.
        /// </summary>
        /// <param name="showDlgAction">Action which runs on the UI thread and causes the dialog to be shown</param>
        /// <param name="exerciseDlgAction">Action which runs on the test thread and interacts with the dialog</param>
        /// <param name="closeDlgAction">Action which runs on the UI thread and closes the dialog</param>
        protected static void RunLongDlg<TDlg>([InstantHandle] Action showDlgAction, [InstantHandle] Action<TDlg> exerciseDlgAction, Action<TDlg> closeDlgAction) where TDlg : Form
        {
            bool showDlgActionCompleted = false;
            TDlg dlg = ShowDialog<TDlg>(() =>
            {
                showDlgAction();
                showDlgActionCompleted = true;
            });
            exerciseDlgAction(dlg);
            OkDialog(dlg, ()=>closeDlgAction(dlg));
            WaitForConditionUI(() => showDlgActionCompleted);
        }

        /// <summary>
        /// Invoke an action that causes a dialog to appear, and then dismiss that dialog.
        /// This method waits for the dialog to be closed, but, unlike <see cref="RunDlg{TDlg}"/>,
        /// this does not wait until the action which displayed the dialog returns.
        /// </summary>
        /// <param name="showAction">Action which causes the dialog to appear</param>
        /// <param name="dismissAction">Action which causes the dialog to close.</param>
        protected static void ShowAndDismissDlg<TDlg>(Action showAction,
            Action<TDlg> dismissAction) where TDlg : Form
        {
            TDlg dlg = ShowDialog<TDlg>(showAction);
            OkDialog(dlg, () =>
            {
                dismissAction(dlg);
            });
        }

        /// <summary>
        /// Invoke an action which displays a dialog and then click that dialog's cancel button.
        /// </summary>
        protected static void ShowAndCancelDlg<TDlg>(Action showAction) where TDlg : Form
        {
            ShowAndDismissDlg<TDlg>(showAction, dlg=>dlg.CancelButton.PerformClick());
        }

        /// <summary>
        /// Opens a document the way a user would: by bringing up the native Open dialog via
        /// the same code path as the File &gt; Open menu command, then driving that dialog with
        /// UI Automation to type the path and click Open. Use this in place of calling
        /// <see cref="SkylineWindow"/>.OpenFile directly when a test should exercise the real
        /// open-file UI. Waits for the document to finish loading before returning.
        /// </summary>
        public static void FileOpen(string path)
        {
            RunLongNativeDlg<NativeOpenFileDialog>(SkylineWindow.ShowOpenFileDialog, dlg =>
            {
                dlg.EnterPath(path);
                dlg.Accept();
            });
        }

        protected static void FocusDocument()
        {
            RunUI(SkylineWindow.FocusDocument);
        }

        public static void JiggleSelection(bool up = false)
        {
            if (!IsPauseForScreenShots)
                return;

            // Node change apparently required to get x-axis labels in peak areas view the way they should be
            MoveSelection(up);
            WaitForGraphs();
            MoveSelection(!up);
        }

        private static void MoveSelection(bool up)
        {
            RunUI(() => SkylineWindow.SequenceTree.SelectedNode = up
                ? SkylineWindow.SelectedNode.PrevVisibleNode
                : SkylineWindow.SelectedNode.NextVisibleNode);
        }

        protected static void SelectNode(SrmDocument.Level level, int iNode)
        {
            var pathSelect = SkylineWindow.Document.GetPathTo((int)level, iNode);
            RunUI(() => SkylineWindow.SequenceTree.SelectedPath = pathSelect);
        }

        protected static void ActivateReplicate(string name)
        {
            RunUI(() => SkylineWindow.ActivateReplicate(name));
        }

        protected void ChangePeakBounds(string chromName,
            double startDisplayTime,
            double endDisplayTime)
        {
            Assert.IsTrue(startDisplayTime < endDisplayTime,
                string.Format("Start time {0} must be less than end time {1}.", startDisplayTime, endDisplayTime));

            ActivateReplicate(chromName);

            WaitForGraphs();
            WaitForConditionUI(() => SkylineWindow.GetGraphChrom(chromName).ChromGroupInfos != null);

            RunUIWithDocumentWait(() => // adjust integration
            {
                var graphChrom = SkylineWindow.GetGraphChrom(chromName);

                var nodeGroupTree = SkylineWindow.SequenceTree.GetNodeOfType<TransitionGroupTreeNode>();
                IdentityPath pathGroup;
                if (nodeGroupTree != null)
                    pathGroup = nodeGroupTree.Path;
                else
                {
                    var nodePepTree = SkylineWindow.SequenceTree.GetNodeOfType<PeptideTreeNode>();
                    pathGroup = new IdentityPath(nodePepTree.Path, nodePepTree.ChildDocNodes[0].Id);
                }
                var listChanges = new List<ChangedPeakBoundsEventArgs>
                {
                    new ChangedPeakBoundsEventArgs(pathGroup,
                        null,
                        graphChrom.NameSet,
                        graphChrom.ChromGroupInfos[0].FilePath,
                        graphChrom.GraphItems.First().GetValidPeakBoundaryTime(startDisplayTime),
                        graphChrom.GraphItems.First().GetValidPeakBoundaryTime(endDisplayTime),
                        PeakIdentification.ALIGNED,
                        PeakBoundsChangeType.both)
                };
                graphChrom.SimulateChangedPeakBounds(listChanges);
            });
            WaitForGraphs();
        }

        private void RunUIWithDocumentWait(Action act)
        {
            var doc = SkylineWindow.Document;
            RunUI(act);
            WaitForDocumentChange(doc); // make sure the action changes the document
        }

        protected void SetDocumentGridSampleTypesAndConcentrations(IDictionary<string, Tuple<SampleType, double?>> sampleTypes)
        {
            RunUI(() => SkylineWindow.ShowDocumentGrid(true));
            var documentGrid = FindOpenForm<DocumentGridForm>();
            RunUI(() => documentGrid.DataboundGridControl.ChooseView(Resources.SkylineViewContext_GetDocumentGridRowSources_Replicates));
            WaitForCondition(() => documentGrid.IsComplete);
            RunUI(() =>
            {
                var colReplicate = documentGrid.FindColumn(PropertyPath.Root);
                var colSampleType = documentGrid.FindColumn(PropertyPath.Root.Property("SampleType"));
                var colConcentration = documentGrid.FindColumn(PropertyPath.Root.Property("AnalyteConcentration"));
                for (int iRow = 0; iRow < documentGrid.RowCount; iRow++)
                {
                    var row = documentGrid.DataGridView.Rows[iRow];
                    var replicateName = row.Cells[colReplicate.Index].Value.ToString();
                    Tuple<SampleType, double?> tuple;
                    if (sampleTypes.TryGetValue(replicateName, out tuple))
                    {
                        row.Cells[colSampleType.Index].Value = tuple.Item1;
                        row.Cells[colConcentration.Index].Value = tuple.Item2;
                    }
                }
            });
        }

        /// <summary>
        /// Sets the clipboard text, failing with a useful message if the
        /// SetText() method throws an exception, invoking the UI thread first.
        /// </summary>
        protected static void SetClipboardTextUI(string text)
        {
            RunUI(() => SetClipboardText(text));
        }

        /// <summary>
        /// Sets the clipboard text, failing with a useful message if the
        /// SetText() method throws an exception.  This function must be called
        /// on the UI thread.  If the calling code is not in the UI thread,
        /// use <see cref="SetClipboardTextUI"/> instead.
        /// </summary>
        protected static void SetClipboardText(string text)
        {
            try
            {
                ClipboardEx.UseInternalClipboard();
                ClipboardEx.Clear();
                ClipboardEx.SetText(text);
            }
            catch (ExternalException)
            {
                Assert.Fail(ClipboardHelper.GetPasteErrorMessage());
            }
        }

        protected static void SetCsvFileClipboardText(string filePath)
        {
            SetClipboardText(GetCsvFileText(filePath));
        }

        protected static string GetCsvFileText(string filePath)
        {
            string resultStr;
            if (TextUtil.CsvSeparator == TextUtil.SEPARATOR_CSV)
            {
                resultStr = File.ReadAllText(filePath);
            }
            else
            {
                var sb = new StringBuilder();
                string decimalSep = CultureInfo.InvariantCulture.NumberFormat.NumberDecimalSeparator;
                string decimalIntl = CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator;
                foreach (var line in File.ReadLines(filePath))
                {
                    string[] fields = line.ParseDsvFields(TextUtil.SEPARATOR_CSV);
                    for (int i = 0; i < fields.Length; i++)
                    {
                        if (double.TryParse(fields[i], NumberStyles.Number, CultureInfo.InvariantCulture, out _))
                            fields[i] = fields[i].Replace(decimalSep, decimalIntl);
                    }
                    sb.AppendLine(fields.ToCsvLine());
                }
                resultStr = sb.ToString();
            }
            return resultStr;
        }

        protected static void SetExcelFileClipboardText(string filePath, string page, int columns, bool hasHeader)
        {
            SetClipboardText(GetExcelFileText(filePath, page, columns, hasHeader));
        }

        private static bool _excelCodePagesRegistered;

        // Modern ExcelDataReader throws NotSupportedException ("No data is available for
        // encoding 1252.") on net8 when reading legacy .xls (BIFF) files unless the code-pages
        // provider is registered first. .NET Framework registered these by default; net8 does not.
        private static void EnsureExcelCodePagesRegistered()
        {
            if (_excelCodePagesRegistered)
                return;
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            _excelCodePagesRegistered = true;
        }

        protected static string GetExcelFileText(string filePath, string page, int columns, bool hasHeader)
        {
            EnsureExcelCodePagesRegistered();
            bool[] legacyFileValues = new[] {false};
            if (filePath.EndsWith(".xls"))
            {
                legacyFileValues = new[] {true, false};
            }

            foreach (bool legacyFile in legacyFileValues)
            {
                using (var stream = File.OpenRead(filePath))
                {
                    using var newTmpDir = new TempDir(); // Causes ExcelReaderFactory to drop its tempfiles in a place that we can clean up on Dispose
                    IExcelDataReader excelDataReader;
                    if (legacyFile)
                    {
                        excelDataReader = ExcelReaderFactory.CreateBinaryReader(stream);
                    }
                    else
                    {
                        excelDataReader = ExcelReaderFactory.CreateOpenXmlReader(stream);
                    }
                    if (excelDataReader == null)
                    {
                        continue;
                    }
                    return GetExcelReaderText(excelDataReader, page, columns, hasHeader);
                }
            }
            throw new InvalidDataException("Unable to read Excel file " + filePath);
        }

        private static string GetExcelReaderText(IExcelDataReader excelDataReader, string page, int columns, bool hasHeader)
        {
            var dataSet = excelDataReader.AsDataSet();
            foreach (DataTable dataTable in dataSet.Tables)
            {
                if (dataTable.TableName != page)
                {
                    continue;
                }
                var sb = new StringBuilder();
                for (int iRow = hasHeader ? 1 : 0; iRow < dataTable.Rows.Count; iRow++)
                {
                    DataRow row = dataTable.Rows[iRow];
                    for (int i = 0; i < columns; i++)
                    {
                        if (i > 0)
                            sb.Append('\t');
                        sb.Append(row[i]);
                    }
                    sb.AppendLine();
                }
                return sb.ToString();
            }
            throw new ArgumentException("Could not find page " + page);
        }

        private static IEnumerable<Form> OpenForms
        {
            get
            {
                return FormUtil.OpenForms;
            }
        }

        public FloatingWindow FindFloatingWindow(Control control)
        {
            return ScreenshotManager.FindParent<FloatingWindow>(control);
        }

        public static TDlg FindOpenForm<TDlg>() where TDlg : Form
        {
            return (TDlg) FindOpenForm(typeof(TDlg));
        }

        /// <summary>
        /// Returns the first open form of type T without asserting uniqueness.
        /// Use only when multiple forms of the same type are expected.
        /// </summary>
        public static TDlg FindAnyOpenForm<TDlg>() where TDlg : Form
        {
            return FindOpenForms<TDlg>().FirstOrDefault();
        }

        private static string FormatFormForError(Form form)
        {
            return form is CommonAlertDlg alertDlg
                ? string.Format("{0}: {1}", form.GetType().Name, alertDlg.Message)
                : form.GetType().Name;
        }

        public static IEnumerable<TDlg> FindOpenForms<TDlg>() where TDlg : Form
        {
            foreach (var form in OpenForms)
            {
                if (form is TDlg tForm && tForm.Created)
                {
                    yield return tForm;
                }
            }
        }

        public static Form FindOpenForm(Type formType)
        {
            var forms = FindOpenForms(formType).ToArray();
            Assert.IsTrue(forms.Length <= 1,
                "Multiple {0} forms open simultaneously: [{1}]",
                formType.Name, string.Join("] and [", forms.Select(FormatFormForError)));
            return forms.FirstOrDefault();
        }

        public static IEnumerable<Form> FindOpenForms(Type formType)
        {
            foreach (var form in OpenForms)
            {
                if ((formType.IsInstanceOfType(form) || formType.DeclaringType != null && formType.DeclaringType.IsInstanceOfType(form)) && form.Created)
                {
                    yield return form;
                }
            }
        }

        private static int GetWaitCycles(int millis = WAIT_TIME)
        {
            var waitMultiplier = 1; // Various conditions may require longer timeouts

            if (Debugger.IsAttached)
            {
                // When debugger is attached, some vendor readers are S-L-O-W!
                waitMultiplier = 10;
            }
            else if (ExtensionTestContext.IsDebugMode || TryHelper.RunningResharperAnalysis)
            {
                // Wait a little longer for debug build.
                waitMultiplier = 4;
            }
            else if (Program.StressTest)
            {
                // Wait a little longer for stress test.
                waitMultiplier = 2;
            }

            // Wait longer if running multiple processes simultaneously.
            if (Program.UnitTestTimeoutMultiplier > 0)
            {
                waitMultiplier *= Program.UnitTestTimeoutMultiplier;
            }

            return  (millis * waitMultiplier) / SLEEP_INTERVAL; // Return the wait cycle count
        }

        /// <summary>
        /// Convenience function for getting a value on the UI thread
        /// </summary>
        public static T GetUIValue<T>(Func<T> act)
        {
            T result = default;
            RunUI(() => result = act() );
            return result;
        }

        private static FormLookup _formLookup;

        public static TDlg TryWaitForOpenForm<TDlg>(int millis = WAIT_TIME, Func<bool> stopCondition = null) where TDlg : Form
        {
            return (TDlg) TryWaitForOpenForm(typeof(TDlg), millis, stopCondition);
        }

        public static Form TryWaitForOpenForm(Type formType, int millis = WAIT_TIME, Func<bool> stopCondition = null) 
        {
            int waitCycles = GetWaitCycles(millis);
            for (int i = 0; i < waitCycles; i++)
            {
                Assert.IsFalse(Program.TestExceptions.Any(), "Exception while running test");

                Form tForm = FindOpenForm(formType);
                if (tForm != null)
                {
                    string formTypeName = tForm.GetType().Name;
                    var multipleViewProvider = tForm as IMultipleViewProvider;
                    if (multipleViewProvider != null)
                    {
                        // Named by the class that declares the view, as FormSeen and the form lookup do,
                        // which for views a base form declares is the base, not the form shown
                        formTypeName = FormSeen.GetViewType(GetUIValue(() => multipleViewProvider.ShowingFormView.GetType()));
                        var formName = "(" + formType.Name + ")";
                        RunUI(() =>
                        {
                            if (tForm.Text.EndsWith(formName))
                                tForm.Text = tForm.Text.Replace(formName, "(" + formTypeName + ")");
                        });
                    }

                    _formLookup ??= new FormLookup();
                    Assert.IsNotNull(_formLookup.GetTest(formTypeName),
                        formType + " must be added to TestRunnerLib\\TestRunnerFormLookup.csv");

                    if (Program.PauseForms != null && Program.PauseForms.Remove(formTypeName))
                    {
                        var formSeen = new FormSeen();
                        formSeen.Saw(formType);
                        PauseAndContinueForm.Show(string.Format("Pausing for {0}", formType));
                    }

                    EnsureScreenshotIcon(tForm);

                    return tForm;
                }

                if (stopCondition != null && stopCondition())
                    break;

                Thread.Sleep(SLEEP_INTERVAL);
            }
            return null;
        }

        // Wait for a MultiButtonMsgDlg to be shown with a message that could have been created with the given format
        public static MultiButtonMsgDlg WaitForMultiButtonMsgDlg(string messageFormat, int millis = WAIT_TIME)
        {
            // Break the message format into its constant parts
            // e.g. "foo {1} bar baz {0} hmm" => "foo ", " bar baz ", " hmm"
            var parts = messageFormat.Split('{');
            for (var i = 0; i < parts.Length; i++)
            {
                var part = parts[i];
                if (part.Contains("}"))
                {
                    parts[i] = part.Substring(part.IndexOf('}')+1);
                }
            }

            // Find an open MultiButtonMsgDlg whose message contains all the constant parts of the given format
            int waitCycles = GetWaitCycles(millis);
            for (int i = 0; i < waitCycles; i++)
            {
                Assert.IsFalse(Program.TestExceptions.Any(), "Exception while running test");
                foreach (var form in FindOpenForms<MultiButtonMsgDlg>())
                {
                    var message = form.Message;
                    if (message != null && parts.All(p => string.IsNullOrEmpty(p) || message.Contains(p)))
                    {
                        return form; // Success
                    }
                }

                Thread.Sleep(SLEEP_INTERVAL);
            }
            return null;

        }

        public static TDlg WaitForOpenForm<TDlg>(int millis = WAIT_TIME) where TDlg : Form
        {
            var result = TryWaitForOpenForm<TDlg>(millis);
            if (result == null)
            {
                int waitCycles = GetWaitCycles(millis);
                Assert.Fail(@"Timeout {0} seconds exceeded in WaitForOpenForm({1}). Open forms: {2}", waitCycles * SLEEP_INTERVAL / 1000, typeof(TDlg).Name, GetOpenFormsString());
            }
            return result;
        }

        public void PauseForForm(Type formType)
        {
            if (Program.PauseForms == null)
                return;
            var viewTypeName = FormSeen.GetViewType(formType);
            if (viewTypeName != null && Program.PauseForms.Remove(viewTypeName))
            {
                var formSeen = new FormSeen();
                formSeen.Saw(viewTypeName);
                PauseTest(string.Format("Pausing for {0}", viewTypeName));
            }
        }

        public static bool IsFormOpen(Form form)
        {
            foreach (var formOpen in OpenForms)
            {
                if (ReferenceEquals(form, formOpen))
                {
                    return true;
                }
            }
            return false;
        }

        public static void WaitForClosedForm<TDlg>() where TDlg : Form
        {
            var dlg = FindOpenForm<TDlg>();
            if (dlg != null)
                WaitForClosedForm(dlg);
        }

        public static void WaitForClosedForm(Form formClose)
        {
            int waitCycles = GetWaitCycles();
            var formDetail = string.Empty;
            for (int i = 0; i < waitCycles; i++)
            {
                Assert.IsFalse(Program.TestExceptions.Any(), "Exception while running test");

                bool isOpen = true;
                SkylineInvoke(() =>
                {
                    isOpen = IsFormOpen(formClose);
                    if (isOpen && string.IsNullOrEmpty(formDetail))
                    {
                        // Grab some details in case of eventual failure
                        var formCloseClassName = System.ComponentModel.TypeDescriptor.GetClassName(formClose);
                        string formCloseText;
                        try
                        {
                            formCloseText = formClose.Text;
                        }
                        catch
                        {
                            formCloseText = "@@(could not retrieve form text)@@";
                        }
                        formDetail = string.Format("(form class={0}, form text=\"{1}\")", 
                            string.IsNullOrEmpty(formCloseClassName) ? @"?" : formCloseClassName,
                            string.IsNullOrEmpty(formCloseText) ? @"?" : formCloseText);
                    }
                });
                if (!isOpen)
                    return;
                Thread.Sleep(SLEEP_INTERVAL);
            }

            AssertEx.Fail(@"Timeout {0} seconds exceeded in WaitForClosedForm{1}. Open forms: {2}", waitCycles * SLEEP_INTERVAL / 1000, formDetail, GetOpenFormsString());
        }

        public static void WaitForClosedAllChromatogramsGraph()
        {
            WaitForConditionUI(() =>
            {
                var acg = FindOpenForm<AllChromatogramsGraph>();
                if (acg == null)
                    return true;
                if (acg.HasErrors)
                    Assert.Fail(TextUtil.LineSeparate("Unexpected import errors:", TextUtil.LineSeparate(acg.GetErrorMessages())));
                return false;
            });
        }

        public static string GetTextForForm(Control form)
        {
            var result = form.Text;
            var threadExceptionDialog = form as ThreadExceptionDialog;
            if (threadExceptionDialog != null)
            {
                // Locate the details text box, return the contents - much more informative than the dialog title
                result = threadExceptionDialog.Controls.Cast<Control>()
                    .Where(control => control is TextBox)
                    .Aggregate(result, (current, control) => current + ": " + GetExceptionText(control));
            }
           
            FormEx formEx = form as FormEx;
            if (formEx != null)
            {
                String detailedMessage = formEx.DetailedMessage;
                if (detailedMessage != null)
                {
                    result = detailedMessage;
                }
            }
            return result;
        }

        private static string GetExceptionText(Control control)
        {
            string text = control.Text;
            int assembliesIndex = text.IndexOf("************** Loaded Assemblies **************", StringComparison.Ordinal);
            if (assembliesIndex != -1)
                text = TextUtil.LineSeparate(text.Substring(0, assembliesIndex).Trim(), "------------- End ThreadExceptionDialog Stack -------------");
            return text;
        }

        private static string GetOpenFormsString()
        {
            var result =  string.Join(", ", OpenForms.Select(form => string.Format("{0} ({1})", form.GetType().Name, GetTextForForm(form))));
            RunUI(() =>
            {
                if (SkylineWindow.DocumentUI != null)
                {
                    var state = string.Join("\", \"", SkylineWindow.DocumentUI.NonLoadedStateDescriptions);
                    if (!string.IsNullOrEmpty(state))
                        result += " Also, SkylineWindow.DocumentUI is not fully loaded: \"" + state + "\"";
                }
            });
            // Without line numbers, this isn't terribly useful.  Disable for now.
            // result += GetAllThreadsStackTraces();
            return result;
        }

        /*
         * Without line numbers, this turns out to be not all that useful, so disable for now at least.  
         * See https://github.com/Microsoft/clrmd/blob/master/src/FileAndLineNumbers/Program.cs if you want to make that work.
         * I (bspratt) stopped short of that only because it looked like it *might* introduce config issues but did not investigatge to see if that was actually a problem.
         * 
        private static string GetAllThreadsStackTraces()
        {
            // Adapted from:
            // http://stackoverflow.com/questions/2057781/is-there-a-way-to-get-the-stacktraces-for-all-threads-in-c-like-java-lang-thre
            //
            // Requires NuGet package ClrMd from Microsoft (prerelease version 0.8.31-beta as of 5/25/2016)
            //
            // N.B. this doesn't show line numbers - that apparently can be done using the techniques at
            // https://github.com/Microsoft/clrmd/blob/master/src/FileAndLineNumbers/Program.cs

            var result = "\r\nCould not get stack traces of running threads.\r\n";
            try
            {
                var pid = System.Diagnostics.Process.GetCurrentProcess().Id;

                using (var dataTarget = DataTarget.AttachToProcess(pid, 5000, AttachFlag.Passive))
                {
                    var runtime = dataTarget.ClrVersions[0].CreateRuntime();
                    if (runtime != null)
                    {
                        result = string.Empty;
                        foreach (var t in runtime.Threads)
                        {
                            result += "Thread Id " + t.ManagedThreadId + "\r\n";
                            var exception = t.CurrentException;
                            if (exception != null)
                            {
                                result += string.Format("  CurrentException: {0:X} ({1}), HRESULT={2:X}\r\n", exception.Address, exception.Type.Name, exception.HResult);
                            }
                            if (t.StackTrace.Any())
                            {
                                result += "   Stacktrace:\r\n";
                                foreach (var frame in t.StackTrace)
                                {
                                    result += String.Format("    {0,12:x} {1,12:x} {2}\r\n", frame.InstructionPointer, frame.StackPointer, frame.DisplayString);
                                }
                            }
                        }
                    }
                    result += "End of managed threads list.\r\n";
                }
            }
            catch
            {
                // ignored
            }
            return "\r\nCurrent managed thread stack traces: \r\n" + result;
        }
        */

        public static SrmDocument WaitForDocumentChange(SrmDocument docCurrent)
        {
            WaitForProteinMetadataBackgroundLoaderCompleted(); // make sure document is stable

            // Make sure the document changes on the UI thread, since tests are mostly
            // interested in interacting with the document on the UI thread.
            Assert.IsTrue(WaitForConditionUI(() => !ReferenceEquals(docCurrent, SkylineWindow.DocumentUI)));
            return SkylineWindow.Document;
        }

        /// <summary>
        /// Set SKYLINE_LOADER_TRACE=1 to dump <see cref="BackgroundLoader.GetLoaderTrace"/> after
        /// every successful document load wait. The trace exists for a failure that is rare enough
        /// to wait weeks for, and instrumentation nobody has watched work is a poor thing to be
        /// relying on when it finally happens - this makes it possible to confirm the trace
        /// records what it should against a PASSING run. Read once, so an unset run pays nothing.
        /// </summary>
        private static readonly bool LOADER_TRACE_DUMP =
            Equals(Environment.GetEnvironmentVariable(@"SKYLINE_LOADER_TRACE"), @"1");

        public static SrmDocument WaitForDocumentLoaded(int millis = WAIT_TIME)
        {
            WaitForConditionUI(millis, () =>
                {
                    var alertDlg = FindOpenForm<CommonAlertDlg>();
                    if (alertDlg != null)
                    {
                        AssertEx.Fail("Unexpected alert found: {0}{1}Open forms: {2}",
                            TextUtil.LineSeparate(alertDlg.Message, alertDlg.DetailMessage),
                            new string('\n', 3), GetOpenFormsString());
                    }

                    return SkylineWindow.DocumentUI.IsLoaded;
                },
                () => TextUtil.LineSeparate(
                    $"Expecting loaded document but still not loaded after {millis / 1000} seconds",
                    TextUtil.LineSeparate(SkylineWindow.DocumentUI.NonLoadedStateDescriptionsFull),
                    // The thread dump taken here is always empty of loader threads, because by now
                    // they have all exited - so it cannot say what the loader decided. This can.
                    string.Empty,
                    "*** Loader trace (most recent last):",
                    BackgroundLoader.GetLoaderTrace()));
            if (LOADER_TRACE_DUMP)
            {
                // Leading hash keeps SkylineTester from reading these as results.
                Console.WriteLine(TextUtil.LineSeparate(
                    "# Loader trace after a SUCCESSFUL WaitForDocumentLoaded:",
                    BackgroundLoader.GetLoaderTrace()));
            }
            WaitForProteinMetadataBackgroundLoaderCompletedUI(millis);  // make sure document is stable
            return SkylineWindow.Document;
        }

        public static SrmDocument WaitForDocumentChangeLoaded(SrmDocument docCurrent, int millis = WAIT_TIME)
        {
            WaitForDocumentChange(docCurrent);
            return WaitForDocumentLoaded(millis);
        }

        public static bool WaitForCondition([InstantHandle] Func<bool> func)
        {
            return WaitForCondition(WAIT_TIME, func);
        }

        public static bool WaitForCondition(Func<bool> func, string timeoutMessage)
        {
            return WaitForCondition(WAIT_TIME, func, timeoutMessage);
        }

        public static bool TryWaitForCondition(Func<bool> func)
        {
            return TryWaitForCondition(WAIT_TIME, func);
        }

        public static bool TryWaitForCondition(int millis, Func<bool> func)
        {
            return WaitForCondition(millis, func, null, false);
        }

        public static bool WaitForCondition(int millis, Func<bool> func, string timeoutMessage = null, bool failOnTimeout = true, bool throwOnProgramException = true)
        {
            int waitCycles = GetWaitCycles(millis);
            for (int i = 0; i < waitCycles; i++)
            {
                if (throwOnProgramException)
                    Assert.IsFalse(Program.TestExceptions.Any(), "Exception while running test");

                if (func())
                    return true;
                Thread.Sleep(SLEEP_INTERVAL);
                // Assistance in chasing down intermittent timeout problems
                if (i == waitCycles - 1 && LaunchDebuggerOnWaitForConditionTimeout)
                {
                    Debugger.Launch(); // Try again, under the debugger
                    Debugger.Break();
                    i = 0; // For debugging ease - stay in loop
                }
            }
            if (failOnTimeout)
            {
                var msg = (timeoutMessage == null)
                    ? string.Empty
                    : " (" + timeoutMessage + ")";
                AssertEx.Fail(@"Timeout {0} seconds exceeded in WaitForCondition{1}. Open forms: {2}{3}{4}",
                    waitCycles * SLEEP_INTERVAL / 1000, msg, GetOpenFormsString(),
                    Environment.NewLine, HangDetection.TryGetThreadDump());
            }
            return false;
        }

        public static bool WaitForConditionUI([InstantHandle] Func<bool> func)
        {
            return WaitForConditionUI(WAIT_TIME, func);
        }

        public static bool WaitForConditionUI(Func<bool> func, string timeoutMessage)
        {
            return WaitForConditionUI(func, () => timeoutMessage);
        }

        public static bool WaitForConditionUI(Func<bool> func, Func<string> timeoutMessage)
        {
            return WaitForConditionUI(WAIT_TIME, func, timeoutMessage);
        }

        /// <summary>
        /// Waits for a property sheet to show the expected values, since some are filled in only after
        /// asynchronous loading completes. On timeout, fails listing the differing properties and all of
        /// the actual values, in the dictionary form the tests declare their expected values in. Values
        /// shown there are formatted for the current culture, so culture-dependent expected values still
        /// need their ToString(CultureInfo.CurrentCulture) or resource form when pasted into a test.
        /// </summary>
        public static T WaitForPropertySheet<T>(Func<object> getSelectedObject, T expectedProperties) where T : GlobalizedObject
        {
            GlobalizedObject currentProperties = null;
            WaitForConditionUI(() =>
                {
                    currentProperties = getSelectedObject() as GlobalizedObject;
                    return expectedProperties.IsSameAs(currentProperties);
                },
                () => TextUtil.LineSeparate(new[] { @"Property sheet differs from expected values:" }
                    .Concat(expectedProperties.GetDifference(currentProperties))
                    .Append(@"Actual values:")
                    .Append(currentProperties?.Serialize())));
            return (T)currentProperties;
        }

        public static bool TryWaitForConditionUI(Func<bool> func)
        {
            return TryWaitForConditionUI(WAIT_TIME, func);
        }

        public static bool TryWaitForConditionUI(int millis, Func<bool> func)
        {
            return WaitForConditionUI(millis, func, null, false);
        }

        public static bool WaitForConditionUI(int millis, Func<bool> func, Func<string> timeoutMessage = null, bool failOnTimeout = true, bool throwOnProgramException = true)
        {
            int waitCycles = GetWaitCycles(millis);
            TimeSpan maxInvokeDuration = TimeSpan.FromMilliseconds(Math.Max(waitCycles * SLEEP_INTERVAL, 60_000));

            using var hangDetection = new HangDetection();
            for (int i = 0; i < waitCycles; i++)
            {
                if (throwOnProgramException)
                    Assert.IsFalse(Program.TestExceptions.Any(), "Exception while running test");

                bool isCondition = false;
                hangDetection.InterruptAfter(
                    () => Program.MainWindow.Invoke(new Action(() => isCondition = func())),
                    maxInvokeDuration);

                if (isCondition)
                    return true;
                Thread.Sleep(SLEEP_INTERVAL);

                // Assistance in chasing down intermittent timeout problems
                if (i==waitCycles-1 && LaunchDebuggerOnWaitForConditionTimeout)
                {
                    Debugger.Launch(); // Try again, under the debugger
                    Debugger.Break();
                    i = 0; // For debugging ease - stay in loop
                }
            }
            if (failOnTimeout)
            {
                var msg = string.Empty;
                if (timeoutMessage != null)
                    RunUI(() => msg = " (" + timeoutMessage() + ")");

                AssertEx.Fail(@"Timeout {0} seconds exceeded in WaitForConditionUI{1}. Open forms: {2}{3}{4}",
                    waitCycles * SLEEP_INTERVAL / 1000, msg, GetOpenFormsString(),
                    Environment.NewLine, HangDetection.TryGetThreadDump());
            }
            return false;
        }

        public static void WaitForPaneCondition<TPane>(GraphSummary summary, Func<TPane, bool> condition) where TPane : class
        {
            WaitForConditionUI(() =>
            {
                TPane pane;
                summary.TryGetGraphPane(out pane);
                return condition(pane);
            });
            WaitForGraphs();
        }

        public static void WaitForGraphs(bool throwOnProgramException = true)
        {
            WaitForConditionUI(WAIT_TIME, () => !SkylineWindow.IsGraphUpdatePending,
                () => string.Format("Graph update still pending: {0}", SkylineWindow.GraphUpdatePendingDescription),
                true, throwOnProgramException);
        }

        public static void WaitForRegression()
        {
            WaitForGraphs();
            WaitForConditionUI(() => SkylineWindow.RTGraphController != null);
            WaitForPaneCondition<RTLinearRegressionGraphPane>(SkylineWindow.RTGraphController.GraphSummary, pane => pane.IsComplete);
        }

        protected static void WaitForBackgroundLoaders()
        {
            if (!WaitForCondition(WAIT_TIME, () => !SkylineWindow.BackgroundLoaders.Any(bgl => bgl.AnyProcessing()), null, false))
            {
                var activeLoaders = new List<string>();
                foreach (var loader in SkylineWindow.BackgroundLoaders)
                {
                    if (loader.AnyProcessing())
                    {
                        activeLoaders.Add(loader.GetType().FullName);
                    }
                }
                if (activeLoaders.Any())
                {
                    activeLoaders.Add(@"Open forms: " + GetOpenFormsString());
                    Assert.Fail(@"One or more background loaders did not exit properly: " + TextUtil.LineSeparate(activeLoaders));
                }
            }
        }

        // Pause a test so we can play with the UI manually.
        public void PauseTest(string description = null)
        {
            if (!Program.SkylineOffscreen)
                PauseAndContinueForm.Show(description);
        }

        public void PauseForRecordModeInstruction(string message, Exception e)
        {
            if (!IsRecordMode)
                throw new Exception(TextUtil.LineSeparate("Run in record mode to fix this test.", message), e);
            PauseTest(message);
        }

        // We don't normally leave PauseTest() in checked in code, but there are times
        // when that's actually what's needed. For those, use this instead.
        public void PauseForManualTutorialStep(string description = null)
        {
            PauseTest(description);
        }

        // Pause a test's UI thread by posting a simple MessageBox.
        // Doesn't allow for UI manipulation, but can be handy for 
        // debugging multiline RunUI() statements.
        public static void PauseTestUI(string description = null)
        {
            if (!Program.SkylineOffscreen)
                MessageBox.Show(description ?? string.Empty, @"Test paused on UI thread", // Purposely using MessageBox here so that owner is properly set
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
        }

        protected static bool IsRecordingScreenShots => IsPauseForScreenShots || IsCoverShotMode;

        /// <summary>
        /// If true, calls to PauseForScreenShot used in the tutorial tests will pause
        /// the tests and wait until the pause form is dismissed, allowing a screenshot
        /// to be taken.
        /// </summary>
        private static bool _isPauseForScreenShots;

        public static bool IsPauseForScreenShots
        {
            // Code written to depend on IsPauseForScreenShots also applies to IsAutoScreenShotMode.
            get { return _isPauseForScreenShots || Program.PauseSeconds == -1 || IsAutoScreenShotMode; }
            set
            {
                _isPauseForScreenShots = value;
                if (_isPauseForScreenShots)
                {
                    Program.PauseSeconds = -1;
                }
            }
        }

        private static bool _isAutoScreenShotMode;

        public static bool IsAutoScreenShotMode
        {
            get { return _isAutoScreenShotMode || Program.PauseSeconds == -3; } // -3 is the magic number SkylineTester uses to indicate cover shot mode
            set
            {
                _isAutoScreenShotMode = value;
                if (_isAutoScreenShotMode)
                {
                    Program.PauseSeconds = -3; // -3 is the magic number SkylineTester uses to indicate cover shot mode
                }
            }
        }

        public static bool IsTranslationRequired => (IsAutoScreenShotMode || IsCoverShotMode) &&
                                                    !Equals("en", GetFolderNameForLanguage(CultureInfo.CurrentCulture));

        private static bool _isCoverShotMode;

        public static bool IsCoverShotMode
        {
            get { return _isCoverShotMode || Program.PauseSeconds == -2; } // -2 is the magic number SkylineTester uses to indicate cover shot mode
            set
            {
                _isCoverShotMode = value;
                if (_isCoverShotMode)
                {
                    Program.PauseSeconds = -2; // -2 is the magic number SkylineTester uses to indicate cover shot mode
                }
            }
        }

        public string CoverShotName { get; set; }

        private string GetCoverShotPath()
        {
            Assume.IsNotNull(CoverShotName);
            return Path.Combine(TutorialPath, "cover.png");
        }

        private string GetCoverShotPath([NotNull] string folderPath, [NotNull] string suffix)
        {
            Assume.IsNotNull(CoverShotName);

            string cultureSuffix = GetFolderNameForLanguage(CultureInfo.CurrentCulture);
            if (Equals(cultureSuffix, "en"))
                cultureSuffix = string.Empty;
            else
                cultureSuffix = "-" + cultureSuffix;
            return Path.Combine(folderPath, CoverShotName + suffix + cultureSuffix + ".png");
        }

        public int PauseStartingScreenshot { get; set; }

        public static bool IsPauseForAuditLog { get; set; }

        private bool IsTutorial
        {
            get { return TestContext.TestName.Contains("Tutorial"); }
        }

        /// <summary>
        /// The folder under Documentation that holds this tutorial's screenshots. Published tutorials live in
        /// "Tutorials"; a tutorial still under development overrides this to return "Tutorial-Drafts", and the
        /// override is removed when the tutorial is published.
        /// </summary>
        protected virtual string TutorialDocumentationFolder => "Tutorials";

        protected string TutorialPath
        {
            get
            {
                return IsTutorial
                    ? TestContext.GetProjectDirectory($"Documentation\\{TutorialDocumentationFolder}\\{CoverShotName}\\{GetFolderNameForLanguage(CultureInfo.CurrentCulture)}")
                    : null;
            }
        }

        public static string GetFolderNameForLanguage(CultureInfo cultureInfo)
        {
            var letters = cultureInfo.TwoLetterISOLanguageName;
            if (Equals("iv", letters))
                return "en";
            if (Equals("zh", letters))
                return "zh-CHS";
            return letters;
        }

        private int ScreenshotCounter = 1;

        public void SkipScreenshots(int numToSkip)
        {
            ScreenshotCounter += numToSkip;
        }

        public virtual bool AuditLogCompareLogs
        {
            get { return IsTutorial && !IsFullData; }   // Logs were recorded with partial data and not in Pass0
        }

        public virtual bool AuditLogConvertPathsToFileNames
        {
            get { return IsTutorial; }
        }

        public bool IsRecordAuditLogForTutorials
        {
            get { return IsTutorial && RecordAuditLogs; }
        }

        /// <summary>
        /// True for a test that does something different in each language (e.g. pastes text written
        /// in that language), so a run can only record and verify the audit log of its own language.
        /// Otherwise audit log entries are language neutral and every run writes and verifies the
        /// audit logs of all languages.
        /// </summary>
        public virtual bool AuditLogIsLanguageSpecific
        {
            get { return false; }
        }

        public bool IsTestAuditLogPlacement => false;

        public static bool IsDemoMode { get { return Program.DemoMode; } }

        public static bool IsPass0 { get { return Program.IsPassZero; } }

        public bool IsFullData { get { return IsRecordingScreenShots || IsDemoMode || IsPass0; } }

        public string LinkPdf { get; set; }


        private PauseAndContinueForm _pauseAndContinueForm;

        public void BeginDragDisplay(Control dockableForm, double xProportion, double yProportion)
        {
            if (!IsPauseForScreenShots)
                return;
            RunUI(() =>
            {
                var rect = SkylineWindow.Bounds;
                // The dock indicators scale with the display (DigitalRune.Windows.Docking,
                // issue #4599), so a proportional point reaches the same indicator at any scale.
                var ptDest = new Point((int) (rect.X + rect.Width * xProportion), (int) (rect.Y + rect.Height * yProportion));
                SkylineWindow.DockPanel.BeginDragDisplay(FindFloatingWindow(dockableForm), ptDest);
            });
        }

        public void EndDragDisplay()
        {
            if (IsPauseForScreenShots)
                RunUI(() => SkylineWindow.DockPanel.EndDragDisplay());
        }

        protected Rectangle ShowReportsDropdown(string selectText)
        {
            var rectForm = Rectangle.Empty;
            if (!IsPauseForScreenShots)
                return rectForm;

            // CONSIDER: The ShowDropDown() use below causes User+GDI handle leaks
            var documentGridForm = FindOpenForm<DocumentGridForm>();
            RunUI(() =>
            {
                documentGridForm.NavBar.ReportsButton.ShowDropDown();   // We need to expand it to determine its full size
                int ddHeight = documentGridForm.NavBar.ReportsButton.DropDown.Height;
                var formLocation = new Point(SkylineWindow.DesktopBounds.Left + 200, SkylineWindow.DesktopBounds.Top + 200);
                documentGridForm.NavBar.ReportsButton.HideDropDown();
                var originalSize = documentGridForm.Size;
                rectForm = new Rectangle(formLocation, new Size(documentGridForm.Width, ddHeight + Scaled(75)));
                // Make sure the dropdown fits into the window with some margin.
                documentGridForm.FloatingPane.FloatAt(rectForm);
                documentGridForm.NavBar.ReportsButton.ShowDropDown(); // TODO: Should deny closing until the screenshot is complete
                documentGridForm.NavBar.ReportsButton.DropDown.Closing += DenyMenuClosing;

                if (!string.IsNullOrEmpty(selectText))
                {
                    var items = documentGridForm.NavBar.ReportsButton.DropDown.Items;
                    int itemIndex = IndexOfItem(items, selectText);
                    if (itemIndex < 0)
                        Assert.Fail("Reports menu does not contain an item with the text '{0}'", selectText);
                    items[itemIndex].Select();
                }

                rectForm.Size = originalSize;
            });
            return rectForm;
        }

        protected void HideReportsDropdown()
        {
            if (!IsPauseForScreenShots)
                return;

            var documentGridForm = FindOpenForm<DocumentGridForm>();
            RunUI(() =>
            {
                documentGridForm.NavBar.ReportsButton.DropDown.Closing -= DenyMenuClosing;
                documentGridForm.NavBar.ReportsButton.HideDropDown();
            });
        }

        private static int IndexOfItem(ToolStripItemCollection items, string itemText)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (Equals(items[i].Text, itemText))
                    return i;
            }

            return -1;
        }

        protected Bitmap ClipSkylineWindowShotWithForms(Bitmap skylineWindowBmp, IList<DockableForm> dockableForms)
        {
            return ClipBitmap(skylineWindowBmp.CleanupBorder(), ComputeDockedFormsUnionRectangle(dockableForms));
        }

        private Rectangle ComputeDockedFormsUnionRectangle(IList<DockableForm> dockableForms)
        {
            return dockableForms
                .Select(ComputeDockedFormRectangle)
                .Aggregate(Rectangle.Union);
        }

        private Rectangle ComputeDockedFormRectangle(DockableForm dockableForm)
        {
            var formRectangle = ScreenshotManager.GetWindowRectangle(dockableForm, false, false);
            var skylineWindowRectangle = ScreenshotManager.GetWindowRectangle(SkylineWindow, false, false);
            formRectangle.Offset(new Point(-skylineWindowRectangle.X, -skylineWindowRectangle.Y));
            return formRectangle;
        }

        protected Bitmap ClipSelectionStatus(Bitmap skylineWindowBmp)
        {
            int clipWidth = SkylineWindow.StatusSelectionWidth;
            int clipHeight = SkylineWindow.StatusBarHeight + 1;
            var cropRect = new Rectangle(skylineWindowBmp.Width - clipWidth, skylineWindowBmp.Height - clipHeight, clipWidth, clipHeight);
            return ClipBitmap(skylineWindowBmp.CleanupBorder(), cropRect);
        }

        protected Bitmap ClipGridToolbarSelection(Bitmap documentGridBmp)
        {
            var gridForm = FindOpenForm<DocumentGridForm>();
            var gridFormRect = ScreenshotManager.GetWindowRectangle(gridForm);

            var gridToolbar = gridForm.NavBar;
            int toolsRight = gridToolbar.Separator2Position + 1;
            var toolbarLocation = gridToolbar.PointToScreen(new Point(0, -1)) * ScreenshotManager.GetScalingFactor();
            var sizeCrop = new Size(toolsRight, gridToolbar.Height + 2) * ScreenshotManager.GetScalingFactor();
            var cropRect = new Rectangle(0, toolbarLocation.Y - gridFormRect.Y, sizeCrop.Width, sizeCrop.Height);
            return ClipBitmap(documentGridBmp, cropRect);
        }

        protected Bitmap ClipTargets(Bitmap targetsBmp, int? countTargets = null, bool fromBottom = false, bool includeNewItem = false)
        {
            var sequenceTree = SkylineWindow.SequenceTree;
            // The visible part of the tree, in tree coordinates: its client area (no border or scroll bars)
            // within its parent panel, which hides the border by placing the tree at a negative offset. At
            // 150% that offset scales and the 1-pixel border does not, so the client area starts a pixel
            // left of the panel.
            var parent = sequenceTree.Parent;
            var parentInTree = sequenceTree.RectangleToClient(parent.RectangleToScreen(parent.ClientRectangle));
            var sequenceTreeRect = Rectangle.Intersect(sequenceTree.ClientRectangle, parentInTree);

            if (countTargets != null)
            {
                var topNode = (TreeNodeMS)sequenceTree.TopNode;

                int targetsRange = sequenceTree.ItemHeight * countTargets.Value;
                if (!fromBottom)
                    sequenceTreeRect.Height = targetsRange;
                else
                {
                    // Find the bottom node
                    int aboveRange = sequenceTree.ItemHeight;
                    while (topNode.NextVisibleNode != null && aboveRange < sequenceTreeRect.Height)
                    {
                        topNode = (TreeNodeMS)topNode.NextVisibleNode;
                        aboveRange += sequenceTree.ItemHeight;
                    }

                    // Skip last node if requested
                    int bottomPadding = 0;
                    if (!includeNewItem && topNode.NextVisibleNode == null)
                        topNode = (TreeNodeMS)topNode.PrevVisibleNode;
                    else
                        bottomPadding = 5;  // A little extra space below the new node

                    var lastNode = topNode;

                    // Find the top of the range
                    for (int i = 0; i < countTargets.Value - 1; i++)
                    {
                        if (ReferenceEquals(topNode, sequenceTree.TopNode))
                            break;
                        topNode = (TreeNodeMS)topNode.PrevVisibleNode;
                    }

                    sequenceTreeRect.Y = topNode.Bounds.Top;
                    int bottom = Math.Min(lastNode.Bounds.Bottom + bottomPadding, sequenceTreeRect.Bottom);
                    sequenceTreeRect.Height = bottom - sequenceTreeRect.Y;
                }

                int maxNodeRight = 0;
                for (var i = 0; topNode != null && i < countTargets; i++)
                {
                    maxNodeRight = Math.Max(maxNodeRight, topNode.BoundsMS.Right + 5);
                    topNode = (TreeNodeMS)topNode.NextVisibleNode;
                }

                sequenceTreeRect.Width = Math.Min(sequenceTreeRect.Width, maxNodeRight);
            }

            var targetsForm = FindOpenForm<SequenceTreeForm>().Pane;    // Bitmap is taken of the Pane
            sequenceTreeRect = sequenceTree.RectToScreen(sequenceTreeRect);
            sequenceTreeRect = targetsForm.RectangleToClient(sequenceTreeRect);

            return ClipBitmap(targetsBmp, sequenceTreeRect);
        }

        protected Bitmap ClipChromatograms(Bitmap bmp)
        {
            return ClipChromatograms(bmp, SkylineWindow.DocumentUI.MeasuredResults.Chromatograms.Select(c => c.Name).ToArray());
        }

        protected Bitmap ClipChromatograms(Bitmap bmp, params string[] replicateNames)
        {
            return ClipSkylineWindowShotWithForms(bmp, replicateNames.Select(name => 
                SkylineWindow.GetGraphChrom(name)).Cast<DockableForm>().ToArray());
        }

        protected static Bitmap ClipBitmap(Image bmp, Rectangle rect)
        {
            var scaledRect = rect * ScreenshotManager.GetScalingFactor();
            var croppedShot = new Bitmap(scaledRect.Width, scaledRect.Height);
            using var g = Graphics.FromImage(croppedShot);

            g.DrawImage(bmp, new Rectangle(0, 0, scaledRect.Width, scaledRect.Height),
                scaledRect, GraphicsUnit.Pixel);

            return croppedShot;
        }

        /// <summary>
        /// Clips a screen shot to a floating docking window's screen bounds, with room above
        /// it for the docking indicators.
        /// </summary>
        protected static Bitmap ClipDockingRect(Bitmap bmp, Rectangle rectFrame)
        {
            int hBorder = Scaled(20);
            int topBorder = Scaled(100);
            int bottomBorder = Scaled(10);
            var rectClip = new Rectangle(rectFrame.X - hBorder, rectFrame.Y - topBorder, rectFrame.Width + hBorder * 2,
                rectFrame.Height + topBorder + bottomBorder);
            return ClipBitmap(bmp, rectClip);
        }

        /// <summary>
        /// Returns a function which clips out the rectangle of a control from its parent form's rectangle.
        /// </summary>
        public Func<Bitmap, Bitmap> ClipControl(Control control)
        {
            return bmp => CallUI(() =>
            {
                var parentWindowRect = ScreenshotManager.GetFramedWindowBounds(control);
                var controlScreenRect = control.RectangleToScreen(new Rectangle(0, 0, control.Width, control.Height));
                return ClipBitmap(bmp,
                    new Rectangle(controlScreenRect.Left - parentWindowRect.Left,
                        controlScreenRect.Top - parentWindowRect.Top, controlScreenRect.Width,
                        controlScreenRect.Height));
            });
        }

        /// <summary>
        /// Clips a set of windows and pop-up menus from a full screen screenshot on a specified background.
        /// </summary>
        /// <param name="bmp">Full screen screenshot</param>
        /// <param name="controls">The set of controls to include in the new bitmap</param>
        /// <param name="menus">The set of pop-up menus to include in the new bitmap</param>
        /// <param name="color">The background color to user everywhere outside the controls and menus</param>
        /// <returns>A new bitmap containing only the union rectangle of the given elements</returns>
        public static Bitmap ClipRegionAndEraseBackground(Bitmap bmp, IList<Control> controls, IList<ToolStripDropDown> menus, Color color)
        {
            var rectangles = new List<Rectangle>();
            rectangles.AddRange(controls.Select(ScreenshotManager.GetFramedWindowBounds));
            rectangles.AddRange(menus.Select(m => m.Bounds));

            var unionRect = rectangles.Aggregate(Rectangle.Union);

            var newBitmap = new Bitmap(unionRect.Width, unionRect.Height);
            using var g = Graphics.FromImage(newBitmap);

            g.Clear(color);

            // Copy each rectangle from the source bitmap to the new bitmap
            foreach (var rect in rectangles)
            {
                var destRect = rect;
                destRect.Offset(new Point(-unionRect.X, -unionRect.Y));
                g.DrawImage(bmp, destRect, rect, GraphicsUnit.Pixel);
            }

            return newBitmap;
        }

        public static Bitmap DrawLArrowCursorOnBitmap(Bitmap bmp, double xRelative, double yRelative)
        {
            return DrawCursorOnBitmap(bmp, Properties.Resources.larrow_cur, xRelative, yRelative);
        }

        public static Bitmap DrawHandCursorOnBitmap(Bitmap bmp, double xRelative, double yRelative)
        {
            return DrawCursorOnBitmap(bmp, Properties.Resources.hand_cur, xRelative, yRelative);
        }

        public static Bitmap DrawHandCursorOnChromBitmap(Bitmap bmp, GraphChromatogram graphChrom, bool fullPane, double xCoordinate, double yCoordinate, PaneKey? paneKey = null)
        {
            var screenPoint = graphChrom.TransformCoordinates(xCoordinate, yCoordinate, paneKey);
            // Adjust the point a bit to put the finger-tip on the hand in the right place.
            screenPoint.X -= 3;
            screenPoint.Y += 3;
            var screenSize = graphChrom.Size;
            if (fullPane)
            {
                screenSize = graphChrom.Pane.Size;
                var originPane = graphChrom.Pane.PointToScreen(Point.Empty);
                var originGraph = graphChrom.PointToScreen(Point.Empty);
                screenPoint.X += originGraph.X - originPane.X;
                screenPoint.Y += originGraph.Y - originPane.Y;
            }
            var xRelative = screenPoint.X / screenSize.Width;
            var yRelative = screenPoint.Y / screenSize.Height;
            return DrawCursorOnBitmap(bmp, Properties.Resources.hand_cur, xRelative, yRelative);
        }

        private static Bitmap DrawCursorOnBitmap(Bitmap bmp, Bitmap cursorBitmap, double xRelative, double yRelative)
        {
            using Graphics graphics = Graphics.FromImage(bmp);
            int x = (int)(bmp.Width * xRelative);
            int y = (int)(bmp.Height * yRelative);

            cursorBitmap.MakeTransparent(Color.Red);

            // TODO: Deal with scaling the cursor bitmap

            graphics.DrawImage(cursorBitmap, x, y);

            return bmp;
        }

        protected GraphSummary FindGraphSummaryByGraphType<TGraphPane>() where TGraphPane : SummaryGraphPane
        {
            return FormUtil.OpenForms.OfType<GraphSummary>()
                .FirstOrDefault(graphSummary => graphSummary.TryGetGraphPane(out TGraphPane _));
        }

        /// <summary>
        /// When set, the next PauseForScreenShot call captures a screenshot to this
        /// path regardless of screenshot mode. Consumed (set to null) after use.
        /// </summary>
        public string NextScreenShotOverridePath { get; set; }

        /// <summary>
        /// Captures a screenshot of the Skyline main window to the specified path.
        /// </summary>
        public void TakeScreenShot(string pathToFile)
        {
            NextScreenShotOverridePath = pathToFile;
            PauseForScreenShot();
        }

        /// <summary>
        /// Captures a screenshot of a specific form/control to the specified path.
        /// </summary>
        public void TakeScreenShot(string pathToFile, Control screenshotForm)
        {
            NextScreenShotOverridePath = pathToFile;
            PauseForScreenShot(screenshotForm);
        }

        /// <summary>
        /// Captures a screenshot of an arbitrary screen rectangle to the specified path.
        /// Use <see cref="ScreenshotManager.GetWindowRectangle"/> and
        /// <see cref="Rectangle.Union"/> to compute a bounding rectangle around multiple forms.
        /// </summary>
        public void TakeScreenShot(string pathToFile, Rectangle screenRect)
        {
            if (Program.SkylineOffscreen)
            {
                Console.Error.WriteLine(
                    @"[SCREENSHOT] SKIPPED (offscreen, use -ShowUI): " + pathToFile);
                return;
            }

            _shotManager ??= new ScreenshotManager(SkylineWindow, null);
            Thread.Sleep(1500);
            _shotManager.TakeShot(screenRect, pathToFile);
            Console.WriteLine(@"[SCREENSHOT] " + pathToFile);
        }

        /// <summary>
        /// Captures a screenshot of the entire screen containing the Skyline window.
        /// </summary>
        public void TakeScreenShotFullScreen(string pathToFile)
        {
            NextScreenShotOverridePath = pathToFile;
            PauseForScreenShot<ScreenForm>(null);
        }

        public void PauseForScreenShot(string description = null, int? timeout = null, Func<Bitmap, Bitmap> processShot = null)
        {
            PauseForScreenShotInternal(description, null, null, timeout, processShot);
        }

        public void PauseForScreenShot(Control screenshotForm, string description = null, int? timeout = null, Func<Bitmap, Bitmap> processShot = null)
        {
            PauseForScreenShotInternal(description, null, screenshotForm, timeout, processShot);
        }

        public void PauseForScreenShot<TView>(string description, int? timeout = null, Func<Bitmap, Bitmap> processShot = null)
            where TView : IFormView
        {
            PauseForScreenShotInternal(description, typeof(TView), null, timeout, processShot);
        }

        public void PauseForTargetsScreenShot(string description, bool clipped = false, int? countTargets = null, bool fromBottom = false, bool includeNewItem = false)
        {
            if (!clipped)
                PauseForScreenShot<SequenceTreeForm>(description);
            else
            {
                PauseForScreenShot<SequenceTreeForm>(description, null, bmp =>
                    ClipTargets(bmp, countTargets, fromBottom, includeNewItem));
            }
        }

        public void PauseForGraphScreenShot<TForm>(string description, int? timeout = null, Func<Bitmap, Bitmap> processShot = null)
            where TForm : Form
        {
            var form = WaitForOpenForm<TForm>();
            PauseForGraphScreenShot(description, form, timeout, processShot);
        }

        public void PauseForGraphScreenShot(string description, Control graphContainer, int? timeout = null, Func<Bitmap, Bitmap> processShot = null)
        {
            if (!IsPauseForScreenShots)
                return;

            WaitForGraphs();
            var zedGraph = FindZedGraph(graphContainer);
            Assert.IsNotNull(zedGraph, "Control was not or did not contain a graph.");
            PauseForScreenShotInternal(description, null, zedGraph, timeout, processShot);
        }

        public void PauseForPeakAreaGraphScreenShot(string description, int? timeout = null, Func<Bitmap, Bitmap> processShot = null)
        {
            PauseForGraphScreenShot(description, SkylineWindow.GraphPeakArea, timeout, processShot);
        }

        public void PauseForRetentionTimeGraphScreenShot(string description, int? timeout = null, Func<Bitmap, Bitmap> processShot = null)
        {
            if (!IsPauseForScreenShots)
                return;

            var graphRt = SkylineWindow.GraphRetentionTime;
            if (graphRt.TryGetGraphPane<RTLinearRegressionGraphPane>(out _)) 
                WaitForRegression();
            PauseForGraphScreenShot(description, graphRt, timeout, processShot);
        }

        public void PauseForMassErrorGraphScreenShot(string description, int? timeout = null, Func<Bitmap, Bitmap> processShot = null)
        {
            PauseForGraphScreenShot(description, SkylineWindow.GraphMassError, timeout, processShot);
        }

        public void PauseForFullScanGraphScreenShot(string description, int? timeout = null, Func<Bitmap, Bitmap> processShot = null)
        {
            PauseForGraphScreenShot(description, SkylineWindow.GraphFullScan, timeout, processShot);
        }

        public void PauseForLibrarySpectrumGraphScreenShot(string description, int? timeout = null, Func<Bitmap, Bitmap> processShot = null)
        {
            PauseForGraphScreenShot(description, SkylineWindow.GraphSpectrum, timeout, processShot);
        }

        public void PauseForChromGraphScreenShot(string description, string replicateName = null, int? timeout = null, Func<Bitmap, Bitmap> processShot = null)
        {
            if (replicateName == null)
                RunUI(() => replicateName = SkylineWindow.SelectedGraphChromName);
            PauseForGraphScreenShot(description, SkylineWindow.GetGraphChrom(replicateName), timeout, processShot);
        }

        public void PauseForRelativeAbundanceGraphScreenShot(string description, int? timeout = null, Func<Bitmap, Bitmap> processShot = null)
        {
            var graphSummary = FindGraphSummaryByGraphType<SummaryRelativeAbundanceGraphPane>();
            Assert.IsNotNull(graphSummary, "Relative abundance graph not found");
            PauseForGraphScreenShot(description, graphSummary, timeout, processShot);
        }

        public void PauseForVolcanoPlotGraphScreenShot(string description, int? timeout = null, Func<Bitmap, Bitmap> processShot = null)
        {
            var volcanoPlot = FindOpenForm<FoldChangeVolcanoPlot>();
            Assert.IsNotNull(volcanoPlot, "Volcano plot not found");
            PauseForGraphScreenShot(description, volcanoPlot, timeout, processShot);
        }

        /// <summary>
        /// Set this value to true to have PauseForAllChromatogramsGraphScreenShot
        /// cancel the import after taking the screenshot, and then return false.
        /// The calling test should return early when false is returned from
        /// PauseForAllChromatogramsGraphScreenShot.
        /// </summary>
        protected bool IsTestingResultsProgressOnly => false;

        /// <summary>
        /// Takes a screenshot of the AllChromatogramsGraph (Importing Results form) with frozen
        /// progress display. Handles the complete freeze/wait/screenshot/release cycle.
        /// The freeze is only performed in screenshot mode - in normal test runs the screenshot
        /// is skipped and no freezing occurs.
        /// Also makes the AllChromatogramsGraph form accessible to the SkylineTester Forms tab.
        /// </summary>
        /// <param name="description">Screenshot description for the tutorial</param>
        /// <param name="totalProgress">Total progress bar percentage to display</param>
        /// <param name="elapsedTime">Elapsed time text to display (e.g., "00:00:01")</param>
        /// <param name="graphTime">Exact retention time (in minutes) where the progress line should appear.
        /// Null for SRM data that doesn't show a progress line.</param>
        /// <param name="graphIntensityMax">Y-axis maximum to lock the scale. Null to leave scale unlocked.</param>
        /// <param name="fileProgress">Dictionary mapping filename to progress percentage</param>
        /// <returns>True to continue the test, false to end early (when IsTestingResultsProgressOnly is true)</returns>
        public bool PauseForAllChromatogramsGraphScreenShot(
            string description,
            int totalProgress,
            string elapsedTime,
            float? graphTime = null,
            float? graphIntensityMax = null,
            Dictionary<string, int> fileProgress = null)
        {
            if (!IsPauseForScreenShots)
                return true;

            var allChromGraph = WaitForOpenForm<AllChromatogramsGraph>();
            allChromGraph.SetFrozenProgress(totalProgress, elapsedTime, graphTime, graphIntensityMax, fileProgress);
            try
            {
                WaitForConditionUI(() => allChromGraph.IsReadyForScreenshot());

                // Output the current intensity max to help determine what value to use
                if (!graphIntensityMax.HasValue)
                {
                    var currentMax = allChromGraph.CurrentIntensityMax;
                    Console.WriteLine($@"AllChromatogramsGraph graphIntensityMax: {currentMax:0.00e0}f");
                }

                PauseForScreenShot(allChromGraph, description,
                    processShot: bmp => bmp.CleanupBorder()
                        .FillProgressBar(allChromGraph.ProgressBarTotal)
                        .FillProgressBars(allChromGraph.GetVisibleFileProgressBars()));
            }
            finally
            {
                // Otherwise a failure leaves the import blocked behind the freeze, and every later test
                // in the same process fails waiting for its own import
                allChromGraph.ReleaseFrozenProgress();
            }

            if (IsTestingResultsProgressOnly)
            {
                RunUI(() => allChromGraph.ClickCancel());
                WaitForConditionUI(() => allChromGraph.Finished);
                OkDialog(allChromGraph, allChromGraph.Close);
                return false;
            }
            return true;
        }

        protected ZedGraphControl FindZedGraph(Control graphContainer)
        {
            var zedGraphControl = graphContainer as ZedGraphControl;
            if (zedGraphControl != null)
                return zedGraphControl;
            foreach (Control childControl in graphContainer.Controls)
            {
                zedGraphControl = FindZedGraph(childControl);
                if (zedGraphControl != null)
                    return zedGraphControl;
            }

            return null;
        }

        /// <summary>
        /// Useful for keeping a menu on screen. Assign this with += to the menu
        /// dropdown Closing event.
        /// </summary>
        protected void DenyMenuClosing(object sender, ToolStripDropDownClosingEventArgs e)
        {
            e.Cancel = true;
        }

        /// <summary>
        /// Type that indicates a full-screen screenshot should be taken.
        /// A null Type and a null Control were already reserved for a
        /// screenshot of the Skyline form.
        /// </summary>
        public class ScreenForm : IFormView
        {
        }

        private void PauseForScreenShotInternal(string description, Type formType = null, Control screenshotForm = null, int? timeout = null, Func<Bitmap, Bitmap> processShot = null)
        {
            bool fullScreen = formType == typeof(ScreenForm);

            if (formType != null)
            {
                var form = !fullScreen ? TryWaitForOpenForm(formType) : SkylineWindow;
                Assert.IsNotNull(form);
            }
            if (TakeOverrideScreenShot(formType, screenshotForm, fullScreen, processShot))
                return;

            if (Program.SkylineOffscreen)
                return;

            if (IsDemoMode)
                Thread.Sleep(3 * 1000);
            else if (Program.PauseSeconds > 0)
                Thread.Sleep(Program.PauseSeconds * 1000);
            else if ((IsPauseForScreenShots || IsAutoScreenShotMode) && Math.Max(PauseStartingScreenshot, Program.PauseStartingScreenshot) <= ScreenshotCounter)
            {
                var graphsStopwatch = Stopwatch.StartNew();
                WaitForGraphs();    // Screenshots always need graphs to be fully updated
                long graphsMillis = graphsStopwatch.ElapsedMilliseconds;
                screenshotForm = ResolveScreenShotForm(screenshotForm, formType, fullScreen);

                var formSeen = new FormSeen();
                formSeen.Saw(formType);

                if (IsAutoScreenShotMode)
                {
                    CaptureScreenShot(screenshotForm, fullScreen,
                        _shotManager.ScreenshotDestFile(ScreenshotCounter), processShot, graphsMillis);
                }
                else
                {
                    _pauseAndContinueForm ??= new PauseAndContinueForm(_shotManager);
                    _pauseAndContinueForm.Show(description, ScreenshotCounter, timeout, screenshotForm, fullScreen, processShot);
                }
            }
            else
            {
                PauseForForm(formType);
            }

            ScreenshotCounter++;
        }

        /// <summary>
        /// Handles a one-shot screenshot override. If <see cref="NextScreenShotOverridePath"/>
        /// is set, captures the screenshot and returns true. Handles the offscreen case
        /// by logging a warning and consuming the override.
        /// </summary>
        private bool TakeOverrideScreenShot(Type formType, Control screenshotForm,
            bool fullScreen, Func<Bitmap, Bitmap> processShot)
        {
            if (NextScreenShotOverridePath == null)
                return false;

            var overridePath = NextScreenShotOverridePath;
            NextScreenShotOverridePath = null; // Consume before taking shot

            if (Program.SkylineOffscreen)
            {
                Console.Error.WriteLine(
                    @"[SCREENSHOT] SKIPPED (offscreen, use -ShowUI): " + overridePath);
                return false;
            }

            _shotManager ??= new ScreenshotManager(SkylineWindow, null);
            WaitForGraphs();
            screenshotForm = ResolveScreenShotForm(screenshotForm, formType, fullScreen);
            CaptureScreenShot(screenshotForm, fullScreen, overridePath, processShot);
            Console.WriteLine(@"[SCREENSHOT] " + overridePath);
            ScreenshotCounter++;
            return true;
        }

        private Control ResolveScreenShotForm(Control screenshotForm, Type formType, bool fullScreen)
        {
            if (screenshotForm != null)
                return screenshotForm;

            if (!fullScreen && formType != null)
                screenshotForm = TryWaitForOpenForm(formType);
            screenshotForm ??= SkylineWindow;
            RunUI(() => screenshotForm.Update());
            return screenshotForm;
        }

        private void CaptureScreenShot(Control screenshotForm, bool fullScreen,
            string filePath, Func<Bitmap, Bitmap> processShot, long graphsMillis = 0)
        {
            var stopwatch = Stopwatch.StartNew();
            Thread.Sleep(ScreenshotWaits.SettleMillis); // Wait for UI to settle down
            if (ScreenshotWaits.PaintFlush)
                ScreenshotManager.WaitForPaint(screenshotForm);
            long settleMillis = stopwatch.ElapsedMilliseconds;
            _shotManager.ActivateScreenshotForm(screenshotForm);
            stopwatch.Restart();
            if (ScreenshotWaits.PaintFlush)
            {
                // Activating and painting can start more graph work, like a new label layout
                WaitForGraphs();
                ScreenshotManager.WaitForPaint(screenshotForm);
            }
            _shotManager.TakeShot(screenshotForm, fullScreen, filePath, processShot);
            ScreenshotWaits.CopyShot(TestContext.TestName, CultureInfo.CurrentCulture.Name, filePath);
            ScreenshotWaits.LogTiming(TestContext.TestName, CultureInfo.CurrentCulture.Name, ScreenshotCounter,
                graphsMillis, settleMillis, _shotManager.LastActivateMillis, _shotManager.LastRepaintMillis,
                stopwatch.ElapsedMilliseconds, _shotManager.LastCaptureRetries);
        }

        /// <summary>
        /// Saves a screenshot captured through the connector (IFormElement.CaptureImage) as the next numbered
        /// tutorial screenshot (s-NN.png), advancing the screenshot counter. The image is taken (via the passed
        /// delegate) only when recording screenshots; the counter advances either way so numbering stays stable.
        /// This is the connector-driven counterpart to <see cref="PauseForScreenShot(string,int?,Func{Bitmap,Bitmap})"/>,
        /// used by JsonTutorialTest so a tutorial can be captured through the JSON tool service rather than the
        /// screen-grab path.
        /// </summary>
        protected void SaveMcpConnectorScreenShot(Func<Bitmap> captureImage)
        {
            if (IsRecordingScreenShots)
            {
                _shotManager ??= new ScreenshotManager(SkylineWindow, TutorialPath);
                using (var bitmap = captureImage())
                {
                    // The connector returns no image data when there is no desktop to capture. Say that,
                    // rather than letting the null reach SaveToFile as a NullReferenceException.
                    AssertEx.IsNotNull(bitmap,
                        $@"No image captured for screenshot {ScreenshotCounter}. The connector returned no image data, which happens when no desktop is available to capture.");
                    ScreenCapture.SaveToFile(_shotManager.ScreenshotDestFile(ScreenshotCounter), bitmap);
                }
            }
            ScreenshotCounter++;
        }

        protected virtual Bitmap ProcessCoverShot(Bitmap bmp)
        {
            // Override to modify the cover shot before it is saved or put on the clipboard
            return bmp.CleanupBorder();
        }

        public void TakeCoverShot(Control activateControl = null)
        {
            Thread.Sleep(1000); // Give windows time to repaint
            RunUI(() =>
            {
                AssertEx.AreEqual(1.0, (new Size(1, 1) * ScreenshotManager.GetScalingFactor()).Width,
                    "Cover shots must be taken at a scale factor of 100% (96DPI)");
                var screenRect = Screen.FromControl(SkylineWindow).Bounds;
                AssertEx.IsTrue(screenRect.Width >= 1920 && screenRect.Height >= 1080,
                    "Cover shots must be taken at screen resolution of at least 1920x1080");
            });
            var coverSavePath = GetCoverShotPath();
            ScreenshotManager.ActivateScreenshotForm(activateControl ?? SkylineWindow);
            _shotManager.TakeShot(SkylineWindow, false, coverSavePath, ProcessCoverShot);
            string coverSavePath2 = null;
            if (coverSavePath != null)
            {
                // Screenshot for the StartPage
                coverSavePath2 = GetCoverShotPath(TestContext.GetProjectDirectory(@"Resources\StartPage"), "_start");
                _shotManager.TakeShot(SkylineWindow, false, coverSavePath2, ProcessCoverShot, 0.20);
            }
            if (coverSavePath == null)
            {
                PauseTest("Cover shot at 1200 x 800");
            }
            else if (coverSavePath2 != null)
            {
                Console.WriteLine(@"Cover shot at 1200 x 800 has been saved as " + coverSavePath + @" and as Start Page thumbnail " + coverSavePath2);
            }
            else
            {
                Console.WriteLine(@"Cover shot at 1200 x 800 has been saved as " + coverSavePath);
            }
        }

        public void PauseForAuditLog()
        {
            if (IsPauseForAuditLog)
            {
                RunUI(() => SkylineWindow.ShowAuditLog());
                PauseTest();
            } 
        }

        public void ExpandMenu([NotNull] ToolStrip menu, [NotNull] string path)
        {
            LinkedList<string> parsedPath = new LinkedList<string>(path.Split('>'));
            Application.DoEvents();
            ExpandMenuRecursive(menu, parsedPath.First);
        }

        private void ExpandMenuRecursive(ToolStrip menu, [NotNull] LinkedListNode<string> path)
        {
            var nextItem = menu.Items.OfType<ToolStripMenuItem>().FirstOrDefault((i) => { return (i.Text.Replace(@"&", "") == path.Value); });
            if (nextItem != null)
            {
                nextItem.Select();
                if (nextItem.HasDropDown && nextItem.HasDropDownItems)
                {
                    if (path.Next != null)
                    {
                        nextItem.ShowDropDown();
                        ExpandMenuRecursive(nextItem.DropDown, path.Next);
                    }
                }
            }
        }

        public static void CancelDialog(Form form)
        {
            RunUI(() => form.CancelButton.PerformClick());
            WaitForClosedForm(form);
        }
        
        public static void CancelDialog(Form form, Action cancelAction)
        {
            RunUI(cancelAction);
            WaitForClosedForm(form);
        }

        public static void OkDialog(Form form)
        {
            RunUI(() => form.AcceptButton.PerformClick());
            WaitForClosedForm(form);
        }
        
        public static void OkDialog(Form form, Action okAction)
        {
            RunUI(okAction);
            WaitForClosedForm(form);
        }

        /// <summary>
        /// Starts up Skyline, and runs the <see cref="DoTest"/> test method.
        /// </summary>
        protected void RunFunctionalTest(string defaultUiMode = UiModes.PROTEOMIC)
        {
            // WinForms requires an STA thread: creating a TreeView calls SetAcceptDrops, which
            // makes OLE calls and throws "DragDrop registration did not succeed" from MTA.
            // The console harness and Skyline both mark Main [STAThread], so harness runs never
            // hit this. Visual Studio / ReSharper used to match, because VSTest defaults
            // ExecutionThreadApartmentState to STA on .NET Framework - but that setting is not
            // supported on net8, so the test host thread is MTA and every functional test failed
            // there with the DragDrop error. Marshal onto an STA thread instead of requiring
            // every test class to be attributed (MSTest 3.2 has no [STATestClass] for net8).
            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            {
                RunOnStaThread(() => RunFunctionalTest(defaultUiMode));
                return;
            }

            if (IsPerfTest && !RunPerfTests)
            {
                return; // Don't want to run this lengthy test right now
            }
            if (IsTestAuditLogPlacement)
            {
                // Just testing if audit logs are where they are expected to be
                AssertAuditLogCorrectlyPlaced();
                return;
            }

            RunFunctionalTestAttempt(defaultUiMode);

            if (Program.TestExceptions.Count > 0 && RetryDataDownloads)
            {
                try
                {
                    if (FreshenTestDataDownloads())
                    {
                        // Clear exceptions and run tests again with the fresh downloads
                        Program.TestExceptions.Clear();

                        RunFunctionalTestAttempt(defaultUiMode);
                    }
                }
                catch (Exception x)
                {
                    Program.AddTestException(x); // Some trouble with data download, make a note of it
                }
            }

            if (Program.TestExceptions.Count > 0)
            {
                //Log<AbstractFunctionalTest>.Exception(@"Functional test exception", Program.TestExceptions[0]);
                const string errorSeparator = "------------------------------------------------------";
                Assert.Fail(new StringBuilder().AppendLine().AppendLine()
                    .AppendLine(errorSeparator)
                    .AppendLine(Program.TestExceptions[0].ToString())
                    .AppendLine(errorSeparator).ToString());
            }

            if (!_testCompleted)
            {
                //Log<AbstractFunctionalTest>.Fail(@"Functional test did not complete");
                Assert.Fail("Functional test did not complete");
            }
        }

        /// <summary>
        /// Runs <paramref name="action"/> on a dedicated STA thread and blocks until it finishes,
        /// rethrowing any exception with its original stack trace intact so the test framework
        /// still reports the real failure rather than a wrapper.
        /// </summary>
        private static void RunOnStaThread(Action action)
        {
            Exception pending = null;
            var thread = new Thread(() =>
            {
                try
                {
                    // This thread is about to run Skyline's message loop, and WinForms keeps the
                    // exception mode and the ThreadException subscription PER THREAD. Program.Init
                    // only establishes them once per process, so without this the second and later
                    // functional tests in a test-host process route no UI exceptions: WinForms shows
                    // its own modal dialog and Join below waits on it forever.
                    Program.InitUiThreadExceptionHandling();
                    action();
                }
                catch (Exception x)
                {
                    pending = x;
                }
            });
            thread.Name = @"Functional test STA thread";   // named so hang dumps identify it
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (pending != null)
                ExceptionDispatchInfo.Capture(pending).Throw();
        }

        private void RunFunctionalTestAttempt(string defaultUiMode)
        {
            try
            {
                RunFunctionalTestOrThrow(defaultUiMode);
            }
            catch (Exception x)
            {
                Program.AddTestException(x);
            }

            Settings.Default.SrmSettingsList[0] = SrmSettingsList.GetDefault(); // Release memory held in settings

            // Delete unzipped test files.
            if (TestFilesDirs != null)
            {
                using var traceListener = EnableTraceOutputDuringCleanup ? new ScopedConsoleTraceListener() : null;

                CleanupPersistentDir(); // Clean before checking for modifications

                foreach (var dir in TestFilesDirs.Where(d => d != null))
                {
                    try
                    {
                        dir.Cleanup();
                    }
                    catch (Exception x)
                    {
                        Program.AddTestException(x);
                        FileStreamManager.Default.CloseAllStreams();
                    }
                }
            }
        }

        protected void RunFunctionalTestOrThrow(string defaultUiMode)
        {
            Program.FunctionalTest = true;
            Program.DefaultUiMode = defaultUiMode;
            Program.TestExceptions = new List<Exception>();
            Program.GcTracker = new GcTrackerAdapter();
            LocalizationHelper.InitThread();

            UnzipTestFiles();

            // Run test in new thread (Skyline on main thread).
            Program.Init();
            InitializeSkylineSettings();
            if (Program.PauseSeconds != 0)
            {
                ForceMzml = false;
            }
            if (Program.AiConnector)
            {
                // The MCP client driving this test captures its forms: pre-approve the one-time
                // permission in this process (never saved - NoSaveSettings), as McpConnectorTest does.
                // Program.Main registers the instance when it starts the tool service.
                Settings.Default.AllowMcpScreenCapture = true;
            }

            var threadTest = new Thread(WaitForSkyline) { Name = @"Functional test thread" };
            LocalizationHelper.InitThread(threadTest);
            threadTest.Start();
            Program.Main(LaunchArgs);
            threadTest.Join();

            // Were all windows disposed?
            CommonFormEx.CheckAllFormsDisposed();
        }


        /// <summary>
        /// Reset the settings for the Skyline application before starting a test.
        /// Tests can override this method if they have have any settings that need to
        /// be set before the test's DoTest method gets called (i.e. before the SkylineWindow is created).
        /// </summary>
        protected virtual void InitializeSkylineSettings()
        {
            Settings.Default.Reset();
            Settings.Default.SettingsUpgradeRequired = false; // do not restore settings from older versions
            Settings.Default.ImportResultsAutoCloseWindow = true;
            Settings.Default.ImportResultsSimultaneousFiles = (int)MultiFileLoader.ImportResultsSimultaneousFileOptions.many;    // use maximum threads for multiple file import
            Settings.Default.SrmSettingsList[0] = SrmSettingsList.GetDefault();
            // Reset defaults with names from resources for testing different languages
            Settings.Default.BackgroundProteomeList[0] = BackgroundProteomeList.GetDefault();
            Settings.Default.DeclusterPotentialList[0] = DeclusterPotentialList.GetDefault();
            Settings.Default.RetentionTimeList[0] = RetentionTimeList.GetDefault();
            Settings.Default.ShowStartupForm = ShowStartPage;
            Settings.Default.MruList = SetMru;
            // For automated demos, start with the main window maximized
            if (IsDemoMode)
                Settings.Default.MainWindowMaximized = true;
            Settings.Default.TutorialMode = true;
        }

        private void BeginAuditLogging()
        {
            CleanupAuditLogs(); // Clean-up before to avoid appending to an existing audit log
            if (SkylineWindow != null)
                SkylineWindow.DocumentChangedEvent += OnDocumentChangedLogging;
            AuditLogEntry.ConvertPathsToFileNames = AuditLogConvertPathsToFileNames;
        }

        private void EndAuditLogging()
        {
            AuditLogEntry.ConvertPathsToFileNames = false;
            if (SkylineWindow == null)
                return;
            SkylineWindow.DocumentChangedEvent -= OnDocumentChangedLogging;
            VerifyAuditLogCorrect();
            CleanupAuditLogs(); // Clean-up after to avoid appending to an existing autid log - if passed, then it matches expected
        }

        /// <summary>
        /// The languages tutorial audit logs are kept in, one folder per two-letter language name.
        /// The same set TestRunner runs tests in.
        /// </summary>
        private static readonly string[] AUDIT_LOG_CULTURE_NAMES = { @"en-US", @"fr-FR", @"tr-TR", @"ja", @"zh-Hans" };

        /// <summary>
        /// The cultures this test renders and verifies its audit log in.
        /// </summary>
        private IEnumerable<CultureInfo> AuditLogCultures
        {
            get
            {
                if (AuditLogIsLanguageSpecific)
                    return new[] { CultureInfo.CurrentCulture };
                return AUDIT_LOG_CULTURE_NAMES.Select(CultureInfo.GetCultureInfo);
            }
        }

        private string AuditLogDir
        {
            get { return TestContext.GetTestResultsPath("AuditLog"); }
        }

        private string AuditLogTutorialDir
        {
            get { return TestContext.GetProjectDirectory(@"TestTutorial\TutorialAuditLogs"); }
        }

        /// <summary>
        /// The file this test records its audit log entries to, for tests that need to manipulate it.
        /// </summary>
        protected string RecordedAuditLogFilePath
        {
            get { return GetLogFilePath(AuditLogDir, CultureInfo.CurrentCulture); }
        }

        private readonly HashSet<AuditLogEntry> _setSeenEntries = new HashSet<AuditLogEntry>();
        private readonly Dictionary<int, AuditLogEntry> _lastLoggedEntries = new Dictionary<int, AuditLogEntry>();

        private void OnDocumentChangedLogging(object sender, DocumentChangedEventArgs e)
        {
            var log = SkylineWindow.Document.AuditLog;
            if (e.IsOpeningFile)
            {
                lock (_setSeenEntries)
                {
                    _setSeenEntries.Clear();
                    for (var entry = log.AuditLogEntries; !entry.IsRoot; entry = entry.Parent)
                        _setSeenEntries.Add(entry);
                }
                // Avoid logging newly deserialized entries
                return;
            }
            LogNewEntries(log.AuditLogEntries);
        }

        private void LogNewEntries(AuditLogEntry entry)
        {
            if (entry.IsRoot)
                return;

            AuditLogEntry lastLoggedEntry;
            lock (_setSeenEntries)
            {
                if (_setSeenEntries.Contains(entry))
                    return;
                lastLoggedEntry = GetLastLogged(entry);
                _setSeenEntries.Add(entry);
            }

            LogNewEntries(entry.Parent);
            var preparedEntry = PrepareAuditLogEntry(entry);
            var preparedLastLoggedEntry = lastLoggedEntry == null ? null : PrepareAuditLogEntry(lastLoggedEntry);
            foreach (var culture in AuditLogCultures)
            {
                var text = LocalizationHelper.CallWithCulture(culture, () => preparedLastLoggedEntry == null
                    ? AuditLogEntryToString(preparedEntry) + Environment.NewLine
                    : AuditLogEntryDiffToString(preparedEntry, preparedLastLoggedEntry));
                AppendToLogFile(GetLogFilePath(AuditLogDir, culture), text);
            }
        }

        /// <summary>
        /// Changes an audit log entry before it is written to the log of each language. A test
        /// overrides this when it knows that text in an entry depends on the language the test runs
        /// in, such as a default name Skyline gave something, and can replace that text with a token
        /// that shows it in each language (see <see cref="ReplaceAuditLogText"/>). The entry in the
        /// document is not changed.
        /// </summary>
        protected virtual AuditLogEntry PrepareAuditLogEntry(AuditLogEntry entry)
        {
            return entry;
        }

        /// <summary>
        /// Returns the entry with every occurrence of <paramref name="oldText"/> in its messages and
        /// extra info replaced by <paramref name="newText"/>.
        /// </summary>
        protected static AuditLogEntry ReplaceAuditLogText(AuditLogEntry entry, string oldText, string newText)
        {
            string Replace(string text) => text?.Replace(oldText, newText);
            MessageInfo ReplaceInMessage(LogMessage message) => new MessageInfo(message.Type, message.DocumentType,
                message.Names.Select(name => (object) Replace(name)).ToArray());

            var allInfo = entry.InsertUndoRedoIntoAllInfo ? entry.AllInfo.Skip(1) : entry.AllInfo;
            var result = entry;
            if (entry.UndoRedo != null)
                result = result.ChangeUndoRedo(ReplaceInMessage(entry.UndoRedo));
            if (entry.Summary != null)
                result = result.ChangeSummary(ReplaceInMessage(entry.Summary));
            return result
                .ChangeAllInfo(allInfo.Select(message =>
                    new DetailLogMessage(message.Level, ReplaceInMessage(message), message.Reason, message.Expanded)).ToList())
                .ChangeExtraInfo(Replace(entry.ExtraInfo));
        }

        private AuditLogEntry GetLastLogged(AuditLogEntry entry)
        {
            if (_lastLoggedEntries.TryGetValue(entry.LogIndex, out var lastLoggedEntry))
            {
                _lastLoggedEntries[entry.LogIndex] = entry;
                return lastLoggedEntry;
            }
            _lastLoggedEntries.Add(entry.LogIndex, entry);
            return null;
        }

        private void VerifyAuditLogCorrect()
        {
            if (!AuditLogCompareLogs)
                return;

            var mismatches = new List<Tuple<CultureInfo, string, string>>();
            foreach (var culture in AuditLogCultures)
            {
                var mismatch = VerifyAuditLogCorrect(culture);
                if (mismatch != null)
                    mismatches.Add(Tuple.Create(culture, mismatch.Item1, mismatch.Item2));
            }
            if (mismatches.Count == 0)
                return;

            // Show the diff for the language the test is running in, if it is one that differs,
            // and name every language that differs
            var shown = mismatches.FirstOrDefault(m => Equals(m.Item1.TwoLetterISOLanguageName,
                CultureInfo.CurrentCulture.TwoLetterISOLanguageName)) ?? mismatches[0];
            var languages = string.Join(@", ", mismatches.Select(m => m.Item1.TwoLetterISOLanguageName));
            AssertEx.NoDiff(shown.Item2, shown.Item3, string.Format(
                @"Audit log for test ""{0}"" differs from the expected log in: {1}. Diff shown for: {2}",
                TestContext.TestName, languages, shown.Item1.TwoLetterISOLanguageName));
        }

        /// <summary>
        /// Compares the audit log recorded for one culture to the expected log in the project, or
        /// copies it there in record mode. Returns the expected and actual text when they differ
        /// and the test is not recording, otherwise null.
        /// </summary>
        private Tuple<string, string> VerifyAuditLogCorrect(CultureInfo culture)
        {
            var recordedFile = GetLogFilePath(AuditLogDir, culture);

            // Ensure expected tutorial log file exists unless recording
            if (!IsRecordAuditLogForTutorials)
            {
                AssertProjectLogFileExists(culture);
            }

            // Compare file contents
            var projectFile = GetLogFilePath(AuditLogTutorialDir, culture);
            bool existsInProject = File.Exists(projectFile);
            var expected = existsInProject ? ReadTextWithNormalizedLineEndings(projectFile) : string.Empty;
            var actual = ReadTextWithNormalizedLineEndings(recordedFile);
            if (AreEquivalentAuditLogs(expected, actual))
                return null;

            if (ForceMzml)
            {
                // If the only difference is in the mention of a raw file extension, ignore that
                var extMzml = @".mzml";
                var actualParts = actual.Split(new[] {extMzml, @".mzML", @".MZML" }, StringSplitOptions.None);
                if (actualParts.Length > 1)
                {
                    var index = expected.IndexOf(actualParts[1], StringComparison.InvariantCultureIgnoreCase);
                    if (index - actualParts[0].Length > 0)
                    {
                        var extExpected =
                            expected.Substring(actualParts[0].Length, index - actualParts[0].Length); // Find the .ext that we expected to see
                        var mzmlExpected =
                            expected.Replace(extExpected, extMzml); // e.g. "read foo.raw OK"  -> "read foo.mzml OK"
                        var mzmlActual =
                            string.Join(extMzml, actualParts); // e.g. "read foo.mzML OK"  -> "read foo.mzml OK"

                        if (AreEquivalentAuditLogs(mzmlExpected, mzmlActual))
                            return null;

                        // Make sure to report the difference that causes the failure below
                        expected = mzmlExpected;
                        actual = mzmlActual;
                    }
                }
            }

            // They are not equal. So, return them for an intelligible error, or copy
            // a new expected file to the project if in record mode.
            if (!IsRecordAuditLogForTutorials)
                return Tuple.Create(expected, actual);

            // Copy the just recorded file to the project for comparison or commit
            File.Copy(recordedFile, projectFile, true);
            Console.WriteLine(existsInProject
                ? @"Successfully recorded changed tutorial audit log for {0}"
                : @"Successfully recorded tutorial audit log for {0}", culture.TwoLetterISOLanguageName);
            return null;
        }

        private void AssertAuditLogCorrectlyPlaced()
        {
            if (AuditLogCompareLogs)
            {
                foreach (var culture in AuditLogCultures)
                    AssertProjectLogFileExists(culture);

                Console.Write(@" found audit log ");
            }
            else
            {
                Console.Write(@" no audit log comparison ");
            }
        }

        private void AssertProjectLogFileExists(CultureInfo culture)
        {
            var projectFile = GetLogFilePath(AuditLogTutorialDir, culture);
            Assert.IsTrue(File.Exists(projectFile),
                "Log file for test \"{0}\" does not exist at \"{1}\", set IsRecordAuditLogForTutorials=true to create it",
                TestContext.TestName, projectFile);
        }

        private static bool AreEquivalentAuditLogs(string expected, string actual)
        {
            // First accept audit logs that differ only in tiny embedded floating-point values
            // (e.g. a regression slope) between net8 (64-bit SSE2) and net472 (32-bit x87).
            // Non-numeric text and integer tokens must still match exactly, so this only masks
            // last-few-ULP noise, never a real regression. See
            // AssertEx.AreAuditLogsEquivalentWithNumericTolerance for the exact rules.
            if (AssertEx.AreAuditLogsEquivalentWithNumericTolerance(expected, actual, out _))
                return true;
            try
            {
                // Asserts that the files are the same other than generated GUIDs and timestamps
                AssertEx.NoDiff(expected, actual);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private string ReadTextWithNormalizedLineEndings(string filePath)
        {
            // Mimic what AssertEx.NoDiff() does, which turns out to produce results
            // somewhat different from File.ReadAllLines()
            using (var reader = new StreamReader(filePath, Encoding.UTF8))
            {
                var sb = new StringBuilder();
                string line;
                while ((line = reader.ReadLine()) != null)
                    sb.AppendLine(line);
                return sb.ToString();
            }
        }

        private void CleanupAuditLogs()
        {
            foreach (var culture in AuditLogCultures)
            {
                var recordedFile = GetLogFilePath(AuditLogDir, culture);
                if (File.Exists(recordedFile))
                    TryHelper.TryTwice(() => File.Delete(recordedFile));    // Avoid appending to the same file on multiple runs
            }
            // Release audit log entries that may hold undo action closures
            // capturing SkylineWindow, preventing GC after test cleanup
            lock (_setSeenEntries)
            {
                _setSeenEntries.Clear();
            }
            _lastLoggedEntries.Clear();
        }

        private string GetLogFilePath(string folderPath, CultureInfo culture)
        {
            var path = Path.Combine(folderPath, culture.TwoLetterISOLanguageName);
            if (!Directory.Exists(path))
                Directory.CreateDirectory(path);

            return Path.Combine(path, TestContext.TestName + ".log");
        }

        private string AuditLogEntryDiffToString(AuditLogEntry entry, AuditLogEntry lastLoggedEntry)
        {
            Assert.AreEqual(lastLoggedEntry.LogIndex, entry.LogIndex);
            Assert.AreEqual(lastLoggedEntry.UndoRedo.ToString(), entry.UndoRedo.ToString());
            Assert.AreEqual(lastLoggedEntry.Summary.ToString(), entry.Summary.ToString());
            Assert.AreEqual(lastLoggedEntry.AllInfo.Count, entry.AllInfo.Count);
            var result = string.Empty;
            if (!Equals(entry.Reason, lastLoggedEntry.Reason))
                result += string.Format("Reason: '{0}' to '{1}'\r\n", lastLoggedEntry.Reason, entry.Reason);
            for (int i = 0; i < entry.AllInfo.Count; i++)
            {
                var lastReason = lastLoggedEntry.AllInfo[i].Reason;
                var newReason = entry.AllInfo[i].Reason;
                if (!Equals(lastReason, newReason))
                    result += string.Format("Detail Reason {0}: '{1}' to '{2}'\r\n", i, lastReason, newReason);
            }

            if (!string.IsNullOrEmpty(result))
                result = result.Insert(0, string.Format("Reason Changed: {0} \r\n", entry.UndoRedo)) + "\r\n";

            return result;
        }

        /// <summary>
        /// Appends to the audit log recorded for this test. The file is opened and closed once per
        /// logged entry, which invites transient sharing violations from virus scanners and file
        /// indexers, so share the file with them and retry when they get there first.
        /// </summary>
        private void AppendToLogFile(string filePath, string text)
        {
            // Write in a single call so that a retry cannot append what a partial write already recorded
            var bytes = Encoding.UTF8.GetBytes(text);
            try
            {
                // Short retry interval because this runs on the UI thread during SetDocument
                TryHelper.TryTwice(() =>
                {
                    using (var fs = File.Open(filePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                    {
                        fs.Write(bytes, 0, bytes.Length);
                    }
                }, 3, 100, nameof(AppendToLogFile));
            }
            catch (Exception x)
            {
                // This runs during SetDocument, so the exception ends up in a message box shown by
                // SkylineWindow.ModifyDocument. Name the process holding the lock while it is still known.
                var described = FileLockingProcessFinder.ToFileLockingException(x, Path.GetDirectoryName(filePath));
                if (ReferenceEquals(described, x))
                    throw;  // Nothing to add, so keep the original stack trace
                throw described;
            }
        }

        private string AuditLogEntryToString(AuditLogEntry entry)
        {
            var result = new StringBuilder(string.Format("Undo Redo : {0}\r\n", entry.UndoRedo));
            result.Append(string.Format("Summary   : {0}\r\n", entry.Summary));
            result.Append("All Info  :\r\n");

            foreach (var allInfoItem in entry.AllInfo)
                result.AppendLine(allInfoItem.ToString());

            if (entry.ExtraInfo != null)
                result.Append(string.Format("Extra Info: {0}\r\n", LogMessage.ParseLogString(entry.ExtraInfo, LogLevel.all_info, entry.DocumentType)));

            return result.ToString();
        }

        private void WaitForSkyline()
        {
            using var restoreTracking = new ScopedAction(
                FileStreamManager.Default.StartTrackingHistory,
                FileStreamManager.Default.EndTrackingHistory);
            using var restoreAnimations = IsRecordingScreenShots ? ScreenshotManager.DisableControlAnimations() : null;
            using var restoreDisplayPaths = IsRecordingScreenShots ? ShowCheckoutAsScreenshotRoot() : null;

            try
            {
                int waitCycles = GetWaitCycles();
                for (int i = 0; i < waitCycles; i++)
                {
                    if (Program.MainWindow != null && Program.MainWindow.IsHandleCreated)
                        break;
                    if (ShowStartPage && null != FindOpenForm<StartPage>())
                        break;

                    Thread.Sleep(SLEEP_INTERVAL);
                }
                if (!ShowStartPage)
                {
                    Assert.IsTrue(Program.MainWindow != null && Program.MainWindow.IsHandleCreated,
                        @"Timeout {0} seconds exceeded in WaitForSkyline", waitCycles * SLEEP_INTERVAL / 1000);
                }

                if (IsRecordingScreenShots)
                    _shotManager = new ScreenshotManager(SkylineWindow, TutorialPath);

                BeginAuditLogging();
                RunTest();
                EndAuditLogging();
                // After the audit log is finished, so a record mode run can also record tutorial audit logs
                CheckRecordMode();
            }
            catch (Exception x)
            {
                // Save exception for reporting from main thread, naming the locking process if that is the issue.
                // The exception message carries a full path here, so no containing directory is needed.
                Program.AddTestException(FileLockingProcessFinder.ToFileLockingException(x, null));
            }

            EndTest();

            Settings.Default.Reset();
        }

        /// <summary>
        /// The checkout folder a screenshot shows, whichever checkout the test actually runs in.
        /// </summary>
        public const string SCREENSHOT_CHECKOUT_ROOT = @"C:\proj\pwiz";

        /// <summary>
        /// Shows paths in this checkout as under <see cref="SCREENSHOT_CHECKOUT_ROOT"/> wherever the
        /// code uses <see cref="PathEx.DisplayPath"/>, so screenshots do not depend on the checkout.
        /// </summary>
        private static IDisposable ShowCheckoutAsScreenshotRoot()
        {
            // The project directory is <checkout>\pwiz_tools\Skyline
            var projectDir = ExtensionTestContext.GetProjectDirectory();
            var checkoutRoot = Path.GetDirectoryName(Path.GetDirectoryName(projectDir ?? string.Empty));
            if (string.IsNullOrEmpty(checkoutRoot) || !File.Exists(Path.Combine(projectDir, @"Skyline.sln")))
                return null;
            return new ScopedAction(
                initAction: () =>
                {
                    PathEx.DisplayPathRoot = checkoutRoot;
                    PathEx.DisplayPathRootShown = SCREENSHOT_CHECKOUT_ROOT;
                },
                disposeAction: () =>
                {
                    PathEx.DisplayPathRoot = null;
                    PathEx.DisplayPathRootShown = null;
                });
        }

        /// <summary>
        /// TEMPORARY diagnostic. Dumps Microsoft.Win32.SystemEvents' static handler table, naming
        /// each subscriber and its delegate target, to identify what subscribes
        /// UserPreferenceChanged with SkylineWindow as the target. Reflection rather than a
        /// reference, so TestUtil takes no new dependency. Remove once the leak is understood.
        /// </summary>
        /// <summary>
        /// TEMPORARY verifier. Set SKYLINE_FORCE_SYSEVENTS_LEAK=1 to reproduce, on demand, the
        /// framework condition that otherwise appears about once per 30,000 test executions:
        /// a SystemEvents.UserPreferenceChanged hook on SkylineWindow that outlives its disposal.
        ///
        /// <para>Adds a second, identical subscription of WinForms' own private
        /// Control.UserPreferenceChanged handler for the main window. WinForms removes one matching
        /// entry when the window is disposed, so exactly one is left behind - which is precisely
        /// the leak that has been observed in the wild.</para>
        /// </summary>
        // TEMPORARY. Roots SkylineWindow the way a real Skyline regression would - a static
        // reference that has nothing to do with SystemEvents - so the counter-case can be checked:
        // the framework-hook classification must NOT excuse this one.
        // ReSharper disable once CollectionNeverQueried.Local
        private static readonly List<object> _forcedRealLeak = new List<object>();

        private static void ForceSystemEventsLeak()
        {
            var mode = Environment.GetEnvironmentVariable(@"SKYLINE_FORCE_SYSEVENTS_LEAK");
            if (mode == null || SkylineWindow == null)
                return;
            if (mode.Contains(@"real"))
            {
                _forcedRealLeak.Add(SkylineWindow);
                Console.WriteLine(@"FORCELEAK added static reference to SkylineWindow (genuine leak)");
            }
            if (!mode.Contains(@"hook") && mode != @"1")
                return;
            try
            {
                var seType = Type.GetType(@"Microsoft.Win32.SystemEvents, Microsoft.Win32.SystemEvents");
                var controlType = typeof(Control);
                var handlerType = seType?.GetEvent(@"UserPreferenceChanged")?.EventHandlerType;
                var method = controlType.GetMethod(@"UserPreferenceChanged",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                if (handlerType == null || method == null)
                {
                    Console.WriteLine(@"FORCELEAK could not find Control.UserPreferenceChanged");
                    return;
                }
                var del = Delegate.CreateDelegate(handlerType, SkylineWindow, method);
                seType.GetEvent(@"UserPreferenceChanged").AddEventHandler(null, del);
                Console.WriteLine(@"FORCELEAK added duplicate {0}.{1} hook for SkylineWindow",
                    method.DeclaringType?.Name, method.Name);
            }
            catch (Exception e)
            {
                Console.WriteLine(@"FORCELEAK FAILED {0}: {1}", e.GetType().Name, e.Message);
            }
        }

        private void RunTest()
        {
            if (null != SkylineWindow)
            {
                // Clean-up before running the test
                RunUI(() =>
                {
                    SkylineWindow.UseKeysOverride = true;
                    SkylineWindow.AssumeNonNullModificationAuditLogging = true;
                    if (IsRecordingScreenShots)
                    {
                        // Screenshots should be taken with release icon and "Skyline" in the window title,
                        // with frames at the scaled title bar sizes above 100%
                        SkylineWindow.Icon = DpiFormIcons.GetIcon(SkylineWindow, Resources.Skyline_Release1);
                    }
                });
                 
                // Make sure the background proteome and sequence tree protein metadata loaders don't hit the web (unless they are meant to)
                bool allowInternetAccess = AllowInternetAccess; // Local copy for easy change in debugger when needed
                if (!allowInternetAccess)
                {
                    var protdbLoader = SkylineWindow.BackgroundProteomeManager;
                    protdbLoader.FastaImporter =
                        new WebEnabledFastaImporter(new WebEnabledFastaImporter.FakeWebSearchProvider());
                    var treeLoader = SkylineWindow.ProteinMetadataManager;
                    treeLoader.FastaImporter =
                        new WebEnabledFastaImporter(new WebEnabledFastaImporter.FakeWebSearchProvider());
                }
            }

            // Use internal clipboard for testing so that we don't collide with other processes
            // using the clipboard during a test run.
            ClipboardEx.UseInternalClipboard();
            ClipboardEx.Clear();

            var doClipboardCheck = TestContext.Properties.Contains(@"ClipboardCheck");
            string clipboardCheckText = doClipboardCheck ? (string)TestContext.Properties[@"ClipboardCheck"] : String.Empty;
            if (doClipboardCheck)
            {
                RunUI(() => Clipboard.SetText(clipboardCheckText));
            }

            ForceSystemEventsLeak();

            DoTest();

            if (null != SkylineWindow)
            {
                AssertEx.ValidatesAgainstSchema(SkylineWindow.Document);
            }

            if (doClipboardCheck)
            {
                RunUI(() => Assert.AreEqual(clipboardCheckText, Clipboard.GetText()));
            }
        }

        private void EndTest()
        {
            if (_pauseAndContinueForm is { IsDisposed: false })
            {
                RunUI(() => _pauseAndContinueForm.Close());
            }

            var skylineWindow = Program.MainWindow;
            if (skylineWindow == null || skylineWindow.IsDisposed || !IsFormOpen(skylineWindow))
            {
                var startWindow = Program.StartWindow;
                if (startWindow != null)
                {
                    CloseOpenForms(typeof(StartPage));
                    _testCompleted = true;
                    if (!startWindow.IsDisposed && IsFormOpen(startWindow))
                        startWindow.Invoke((Action)Program.StartWindow.Close);
                }

                return;
            }

            try
            {
                // Release all resources by setting the document to something that
                // holds no file handles.
                var docNew = new SrmDocument(SrmSettingsList.GetDefault());
                // Try twice, because this operation can fail due to active background processing
                RunUI(() => TryHelper.TryTwice(() => SkylineWindow.SwitchDocument(docNew, null)));

                WaitForGraphs(false);
                // Wait for background loaders first - CloseRemovedStreams runs inside
                // BackgroundLoaders, so the pool cannot drain until they finish
                WaitForBackgroundLoaders();

                WaitForCondition(1000, () => !FileStreamManager.Default.HasPooledStreams, string.Empty, false);
                var report = FileStreamManager.Default.ReportPooledStreams();
                if (report != null)
                {
                    var message = TextUtil.LineSeparate("Streams left open:", string.Empty, report);
                    Console.WriteLine(message);
                    Program.AddTestException(new IOException(message));
                }
                // Wait for FileSystemWatchers to be completely shut down before test cleanup
                // This prevents race conditions where watchers might access directories during cleanup
                // Note: FilesTree may be null if already destroyed, in which case watching is already complete
                WaitForConditionUI(5000, () => SkylineWindow.IsFileSystemWatchingComplete(), 
                    () => "FileSystemWatchers should be shut down before test cleanup", false);
                // Restore minimal View to close dock windows.
                RestoreMinimalView();

                if (Program.TestExceptions.Count == 0)
                {
                    // Short wait for anything else
                    WaitForConditionUI(5000, () => OpenForms.Count() == 1);
                }
            }
            catch (Exception x)
            {
                // An exception occurred outside RunTest
                Program.AddTestException(x);
            }

            CloseOpenForms(typeof(SkylineWindow));

            _testCompleted = true;

            try
            {
                // Clear the clipboard to avoid the appearance of a memory leak.
                ClipboardEx.Release();
                // Release the two net8 WinForms holds on this window (see ReleaseModalMenuFilterWindow
                // and ReleaseToolStripToolTips) before closing, so SkylineWindow and its document can be
                // collected and are not reported as a cross-test GC leak.
                RunUI(() =>
                {
                    ReleaseModalMenuFilterWindow();
                    ReleaseToolStripToolTips();
                });
                // Occasionally this causes an InvalidOperationException during stress testing.
                RunUI(SkylineWindow.Close);
            }
// ReSharper disable EmptyGeneralCatchClause
            catch (System.ComponentModel.InvalidAsynchronousStateException)
            {
                // This gets thrown a lot during nightly tests under Windows 10
            }
            catch (InvalidOperationException)
// ReSharper restore EmptyGeneralCatchClause
            {
            }
        }

        // net8 WinForms tracks the last active top-level window during menu mode via
        // ToolStripManager.ModalMenuFilter._lastActiveWindow, a HandleRef<HWND> whose Wrapper keeps
        // the Form managed-alive. Unlike net472 (which tracked a bare HWND), this survives menu-mode
        // exit, so each test's SkylineWindow (and its document) would be reported as a cross-test GC
        // leak. WinForms exposes no public reset and is not reachable via InternalsVisibleTo, so
        // clear the HandleRef fields reflectively. Must run on the UI thread - the filter instance is
        // thread-static. Field names verified against Microsoft.WindowsDesktop.App 8.0.
        private static void ReleaseModalMenuFilterWindow()
        {
            var filterType = typeof(ToolStripManager).GetNestedType(
                @"ModalMenuFilter", BindingFlags.NonPublic);
            var instance = filterType?
                .GetField(@"t_instance",
                    BindingFlags.NonPublic | BindingFlags.Static)
                ?.GetValue(null);
            if (instance == null)
                return; // no menu was shown on this thread - nothing to release
            foreach (var fieldName in new[] { @"_lastActiveWindow", @"_activeHwnd" })
            {
                var field = filterType.GetField(fieldName,
                    BindingFlags.NonPublic | BindingFlags.Instance);
                if (field != null)
                    field.SetValue(instance, Activator.CreateInstance(field.FieldType));
            }
        }

        // WinForms shows a tool tip for the drop-down item a test selects, and arms the owning ToolTip's
        // 5-second auto-pop timer to take it back down. Timer.Start() roots the timer with a GCHandle,
        // and ToolTipTimer.Host is the drop-down, whose owner item's Click handler holds one of the
        // Skyline menu classes - which holds SkylineWindow. A user's mouse leaving the item hides the
        // tool tip and stops the timer, but a test drives menus without a mouse, so nothing hides it,
        // and the UI message pump ends with the test before the timer could fire on its own. The handle
        // is never released and SkylineWindow is reported as a GC leak (TestDiaFragPipeTutorial hit this
        // whenever the document was slow enough for the tool tip to appear at all - 10 timers were still
        // armed at the end of that test). So stop them, the way ToolTip.StopTimer() would. The ToolStrip
        // list is thread-static, so this must run on the UI thread.
        // Field names verified against Microsoft.WindowsDesktop.App 8.0 AND 10.0. WinForms renamed the
        // static in .NET 10 (t_toolStripWeakArrayList -> t_activeToolStrips) AND changed its type from an
        // ArrayList-derived list to WeakRefCollection<ToolStrip>, which implements IEnumerable but NOT
        // non-generic IList - so both the lookup and the cast have to tolerate either shape, and a miss
        // has to be reported rather than silently skipped.
        private static void ReleaseToolStripToolTips()
        {
            const BindingFlags nonPublicInstance =
                BindingFlags.NonPublic | BindingFlags.Instance;
            const BindingFlags nonPublicStatic =
                BindingFlags.NonPublic | BindingFlags.Static;
            // net10 name first, then the net8 name.
            var toolStripsField =
                typeof(ToolStripManager).GetField(@"t_activeToolStrips", nonPublicStatic) ??
                typeof(ToolStripManager).GetField(@"t_toolStripWeakArrayList", nonPublicStatic);
            if (toolStripsField == null)
            {
                // Same reasoning as the ToolStrip.ToolTip / ToolTip._timer check below: a silent return
                // here is indistinguishable from "no ToolStrip on this thread", and the leak comes back.
                Program.AddTestException(new MissingMemberException(
                    @"WinForms no longer has ToolStripManager.t_activeToolStrips (or the older " +
                    @"t_toolStripWeakArrayList), so tool tip timers left armed by a test can no longer " +
                    @"be found. See ReleaseToolStripToolTips."));
                return;
            }
            var toolStripsValue = toolStripsField.GetValue(null);
            if (toolStripsValue == null)
                return; // No ToolStrip was ever created on this thread
            // net8: ArrayList-derived (IList). net10: WeakRefCollection<ToolStrip>, IEnumerable only.
            if (toolStripsValue is not System.Collections.IEnumerable toolStrips)
            {
                Program.AddTestException(new MissingMemberException(
                    @"ToolStripManager's ToolStrip list is no longer enumerable (" +
                    toolStripsValue.GetType().FullName + @"), so tool tip timers left armed by a test " +
                    @"can no longer be stopped. See ReleaseToolStripToolTips."));
                return;
            }
            var toolTipProperty = typeof(ToolStrip).GetProperty(@"ToolTip", nonPublicInstance);
            var timerField = typeof(System.Windows.Forms.ToolTip).GetField(@"_timer", nonPublicInstance);
            if (toolTipProperty == null || timerField == null)
            {
                // Say so rather than quietly doing nothing: without these the leak comes back, and a
                // GC-leak failure in some unrelated test is a long way from the rename that caused it.
                // Reported rather than thrown - this runs during teardown, which has to finish.
                Program.AddTestException(new MissingMemberException(
                    @"WinForms no longer has ToolStrip.ToolTip or ToolTip._timer, so tool tip timers " +
                    @"left armed by a test can no longer be stopped. See ReleaseToolStripToolTips."));
                return;
            }
            foreach (var entry in toolStrips)
            {
                // The collection holds weak references, so a collected ToolStrip reads as null here
                if (entry is not ToolStrip toolStrip || toolStrip.IsDisposed)
                    continue;
                var toolTip = toolTipProperty.GetValue(toolStrip);
                if (toolTip == null || timerField.GetValue(toolTip) is not System.Windows.Forms.Timer timer)
                    continue;
                // What ToolTip.StopTimer() does. Stop() releases the GCHandle Start() took out; the
                // ToolTip itself stays usable and arms a fresh timer if it is shown again.
                timer.Stop();
                timer.Dispose();
                timerField.SetValue(toolTip, null);
            }
        }

        private void CloseOpenForms(Type exceptType)
        {
            // Actually throwing an exception can cause an infinite loop in MSTest
            var openForms = OpenForms.Where(form => form.GetType() != exceptType).ToList();
            Program.TestExceptions.AddRange(
                from form in openForms
                select new AssertFailedException(
                    String.Format(@"Form of type {0} left open at end of test", form.GetType())));
            while (openForms.Count > 0)
                CloseOpenForm(openForms.First(), openForms);
        }

        private void CloseOpenForm(Form formToClose, List<Form> openForms)
        {
            try
            {
                Program.ClosingForms = true;

                openForms.Remove(formToClose);
                // Close any owned forms, since they may be pushing message loops that would keep this form
                // from closing.
                foreach (var ownedForm in formToClose.OwnedForms)
                {
                    CloseOpenForm(ownedForm, openForms);
                }

                if (formToClose.IsDisposed)
                {
                    // Already gone - skip the Close() call which would re-trigger WmClose and could
                    // hit a SafeWaitHandle race during EventWaitHandle.Set in the modal-event path.
                    return;
                }

                // ThreadExceptionDialog is a reentrant-modal form whose internal modal-event
                // SafeWaitHandle has been observed to throw ObjectDisposedException during
                // Form.Close -> WmClose -> EventWaitHandle.Set on perf-test teardown (see
                // HangDetection.DismissThreadExceptionDialogs). Dismiss via DialogResult so
                // WinForms uses the asynchronous PostMessage path, not synchronous SendMessage
                // from this stack.
                if (formToClose is ThreadExceptionDialog teDlg)
                {
                    // ReSharper disable LocalizableElement
                    Console.WriteLine("\n\nDismissing open ThreadExceptionDialog during teardown\n"); // Not L10N
                    // ReSharper restore LocalizableElement
                    Program.AddTestException(new InvalidOperationException(
                        @"ThreadExceptionDialog was open at end of test - earlier exception escaped Application.ThreadException handler"));
                    RunUI(() =>
                    {
                        try
                        {
                            if (!teDlg.IsDisposed)
                                teDlg.DialogResult = DialogResult.Cancel;
                        }
                        catch (ObjectDisposedException)
                        {
                            // Already gone - fine
                        }
                        catch (InvalidOperationException)
                        {
                            // Handle destroyed mid-close - fine
                        }
                    });
                    return;
                }

                var messageDlg = formToClose as CommonAlertDlg;
                // ReSharper disable LocalizableElement
                if (messageDlg == null)
                    Console.WriteLine("\n\nClosing open form of type {0}\n", formToClose.GetType()); // Not L10N
                else
                Console.WriteLine("\n\nClosing open MessageDlg: {0}\n", TextUtil.LineSeparate(messageDlg.Message, messageDlg.DetailMessage)); // Not L10N
                // ReSharper restore LocalizableElement

                RunUI(() =>
                {
                    try
                    {
                        if (!formToClose.IsDisposed)
                            formToClose.Close();
                    }
                    catch (ObjectDisposedException)
                    {
                        // Race: form was disposed between IsDisposed check and Close
                    }
                    catch (InvalidOperationException)
                    {
                        // Handle was destroyed mid-close
                    }
                    catch
                    {
                        // Ignore other exceptions
                    }
                });
            }
            finally
            {
                Program.ClosingForms = false;
            }
        }


        /// <summary>
        /// Restore minimal view layout in order to close extra windows. 
        /// </summary>
        private void RestoreMinimalView()
        {
            var assembly = Assembly.GetAssembly(typeof(AbstractFunctionalTest));
            var layoutStream = assembly.GetManifestResourceStream(
                typeof(AbstractFunctionalTest).Namespace + ".minimal.sky.view"); // Not L10N
            Assert.IsNotNull(layoutStream);
            RunUI(() => SkylineWindow.LoadLayout(layoutStream));
            WaitForConditionUI(WAIT_TIME, () => true, null, true, false);
        }

        /// <summary>
        /// Restores the SkylineWindow layout by loading a saved .view file named p{pageNum}.view.
        /// The page numbers were originally associated with tutorial Word documents and PDFs,
        /// but could be any numbers. Ideally they should still increase from start to finish
        /// of the tutorial.
        /// </summary>
        /// <param name="pageNum">A number originally associated with a page in a Word document and PDF</param>
        public void RestoreViewOnScreen(int pageNum)
        {
            RestoreViewNameOnScreen(string.Format(@"p{0:0#}", pageNum));
        }

        public void RestoreCoverViewOnScreen(bool hasSavedView = true)
        {
            if (hasSavedView)
                RestoreViewNameOnScreen("cover");
            // Make sure Skyline is the standard size for a cover shot - Window size and screen shot size differ
            SetSkylineWindowSize(1200, 800);
        }

        // Make the Skyline window as large as possible, without actually putting it into
        // Maximized state which prevents further resizing
        const int marginW = 14;
        const int marginH = 7;
        public void MaximizeSkylineWindow()
        {
            var screenRect = Rectangle.Empty;
            RunUI(() =>
            {
                screenRect = Screen.FromControl(SkylineWindow).Bounds;
            });
            SetSkylineWindowSize(screenRect.Width - marginW, screenRect.Height - marginH); // SetSkylineWindowSize adds a set margin
        }

        // Set the Skyline window size, and center it in the screen to have the best chance of not needing to move it before Alt-PtrSc
        public void SetSkylineWindowSize(int width, int height)
        {
            RunUI(() =>
            {
                var screenRect = Screen.FromControl(SkylineWindow).Bounds;
                AssertEx.IsTrue(screenRect.Width >=  width + marginW && screenRect.Height >= height + marginH,  // SetSkylineWindowSize adds margins, make sure that's going to fit
                    @"Screen is too small for requested Skyline window size");
                var skylineSize = new Size(width + marginW,  height + marginH);
                var skylineLocation = new Point(screenRect.Left + screenRect.Width / 2 - skylineSize.Width / 2,
                    screenRect.Top + screenRect.Height / 2 - skylineSize.Height / 2);
                SkylineWindow.Bounds = new Rectangle(skylineLocation, skylineSize);
            });
        }

        private void RestoreViewNameOnScreen(string name)
        {
            var viewsDir = TestFilesDirs.First(dir => dir.FullPath.EndsWith("Views"));
            RestoreViewOnScreen(viewsDir.GetTestPath(name + ".view"));
        }

        public void RestoreViewOnScreen(string viewFilePath)
        {
            RunUI(() =>
            {
                using (var fileStream = new FileStream(viewFilePath, FileMode.Open))
                {
                    SkylineWindow.LoadLayout(fileStream);
                }
            });
        }

        protected abstract void DoTest();

        public void FindNode(string searchText)
        {
            var findDlg = ShowDialog<FindNodeDlg>(SkylineWindow.ShowFindNodeDlg);
            RunUI(() => findDlg.FindOptions = new FindOptions().ChangeText(searchText).ChangeForward(true));
            SkylineWindow.BeginInvoke((Action) findDlg.FindNext);
            WaitForConditionUI(5*1000, () => SkylineWindow.SelectedNode.Text.Contains(searchText) || FindOpenForm<MessageDlg>() != null);
            var messageDlg = FindOpenForm<MessageDlg>();
            if (messageDlg != null)
                Assert.Fail(TextUtil.LineSeparate("Unexpected message form with the text:", messageDlg.Message));
            RunUI(() => AssertEx.Contains(SkylineWindow.SelectedNode.Text, searchText));
            OkDialog(findDlg, findDlg.Close);
        }

        protected void AdjustSequenceTreePanelWidth(bool colorLegend = false)
        {
            int newWidth = SkylineWindow.SequenceTree.WidthToEnsureAllItemsVisible();
            if (colorLegend)
                newWidth += 10;

            var seqPanel = SkylineWindow.DockPanel.Contents.OfType<SequenceTreeForm>().FirstOrDefault();
            var sequencePanel = seqPanel as DockableFormEx;
            if (sequencePanel != null)
                sequencePanel.DockPanel.DockLeftPortion = (double)newWidth / sequencePanel.Width * sequencePanel.DockPanel.DockLeftPortion;
        }

        public static void RemovePeptide(string peptideSequence, bool isDecoy = false)
        {
            RemovePeptide(new Target(peptideSequence), isDecoy);
        }

        public static void RemoveTargetByDisplayName(string targetName)
        {
            var docStart = SkylineWindow.Document;
            var nodePeptide = docStart.Molecules.FirstOrDefault(nodePep =>
                Equals(targetName, nodePep.Peptide.Target.DisplayName));

            Assert.IsNotNull(nodePeptide);
            RemovePeptide(nodePeptide.Target);
        }

        public static void RemovePeptide(Target peptideSequence, bool isDecoy = false)
        {
            var docStart = SkylineWindow.Document;
            var nodePeptide = docStart.Molecules.FirstOrDefault(nodePep =>
                Equals(peptideSequence, nodePep.Peptide.Target) &&
                isDecoy == nodePep.IsDecoy);

            Assert.IsNotNull(nodePeptide);

            RunDlg<FindNodeDlg>(SkylineWindow.ShowFindNodeDlg, findPeptideDlg =>
            {
                findPeptideDlg.SearchString = peptideSequence.DisplayName;
                findPeptideDlg.FindNext();
                while (!SkylineWindow.SequenceTree.SelectedDocNodes.Contains(nodePeptide))
                    findPeptideDlg.FindNext();
                findPeptideDlg.Close();
            });

            RunUI(SkylineWindow.EditDelete);

            Assert.IsTrue(WaitForCondition(() => !SkylineWindow.Document.Peptides.Any(nodePep =>
                Equals(peptideSequence, nodePep.Peptide.Target) &&
                isDecoy == nodePep.IsDecoy)));
            if (nodePeptide == null)
                Assert.Fail(); // Resharper
            AssertEx.IsDocumentState(SkylineWindow.Document, null,
                                     docStart.MoleculeGroupCount,
                                     docStart.MoleculeCount - 1,
                                     docStart.MoleculeTransitionGroupCount - nodePeptide.TransitionGroupCount,
                                     docStart.MoleculeTransitionCount - nodePeptide.TransitionCount);
        }

        public static SrmDocument WaitForProteinMetadataBackgroundLoaderCompletedUI(int millis = WAIT_TIME)
        {
            // In a functional test we expect the protein metadata search to at least pretend to have gone to the web
            WaitForConditionUI(millis, () => ProteinMetadataManager.IsLoadedDocument(SkylineWindow.DocumentUI));
            return SkylineWindow.Document;
        }

        public static SrmDocument WaitForProteinMetadataBackgroundLoaderCompleted(int millis = WAIT_TIME)
        {
            // In a functional test we expect the protein metadata search to at least pretend to have gone to the web
            WaitForCondition(millis, () => ProteinMetadataManager.IsLoadedDocument(SkylineWindow.Document));
            return SkylineWindow.Document;
        }

        public static void WaitForBackgroundProteomeLoaderCompleted()
        {
            WaitForCondition(() => BackgroundProteomeManager.DocumentHasLoadedBackgroundProteomeOrNone(SkylineWindow.Document, true)); 
        }

        public static void ImportAssayLibrarySkipColumnSelect(string csvPath, List<string> errorList = null, bool proceedWithErrors = true)
        {
            ImportAssayLibraryOrTransitionList(csvPath, true, errorList, proceedWithErrors);
        }

        private static SrmDocument DoSmallMoleculeListPaste(string text)
        {
            var docOrig = SkylineWindow.Document;
            if (!string.IsNullOrEmpty(text))
            {
                if (!text.Contains(Environment.NewLine) && File.Exists(text))
                {
                    text = File.ReadAllText(text); // That was a filename rather than a transition list
                }
                SetClipboardText(text);
            }
            var confirmColumnsDlg = ShowDialog<ImportTransitionListColumnSelectDlg>(SkylineWindow.Paste);
            OkDialog(confirmColumnsDlg, confirmColumnsDlg.OkDialog);
            return docOrig;
        }

        // Paste a small molecule transition list with no expectation of an offer to automanage
        public static SrmDocument PasteSmallMoleculeList(string text = null)
        {
            var docOrig = DoSmallMoleculeListPaste(text);
            return WaitForDocumentChangeLoaded(docOrig);
        }

        // Importing a small molecule transition list typically provokes a dialog asking whether or not to automatically manage the resulting transitions
        // The majority of our tests were written before this was an option, so we dismiss the dialog by default and the new nodes are automanage OFF
        public static SrmDocument PasteSmallMoleculeListNoAutoManage(string text = null)
        {
            var docOrig = DoSmallMoleculeListPaste(text);
            DismissAutoManageDialog();  // Say no to the offer to set new nodes to automanage
            return WaitForDocumentChangeLoaded(docOrig);
        }

        // Importing a small molecule transition list typically provokes a dialog asking whether or not to automatically manage the resulting transitions
        // The majority of our tests were written before this was an option, so we dismiss the dialog by default and the new nodes are automanage OFF
        public static void DismissAutoManageDialog()
        {
            var autoManageDlg = WaitForOpenForm<MultiButtonMsgDlg>();
            // Make sure it has the right message
            AssertEx.AreComparableStrings(Resources
                    .SkylineWindow_ImportMassList_Do_you_want_to_use_the_document_settings_to_automanage_these_new_transitions,
                autoManageDlg.Message, 4);
            OkDialog(autoManageDlg, autoManageDlg.ClickNo); // Just use the transitions as given in the list
        }

        private static void ImportAssayLibraryOrTransitionList(string csvPath, bool isAssayLibrary, ICollection<string> errorList, bool proceedWithErrors = true, bool expectAutoManageDialog = false)
        {
            var columnSelectDlg = isAssayLibrary ?
                ShowDialog<ImportTransitionListColumnSelectDlg>(() =>  SkylineWindow.ImportAssayLibrary(csvPath)) :
                ShowDialog<ImportTransitionListColumnSelectDlg>(() => SkylineWindow.ImportMassList(csvPath));

            VerifyExplicitUseInColumnSelect(isAssayLibrary, columnSelectDlg);
            var currentDoc = SkylineWindow.Document;
            if (errorList == null)
            {
                OkDialog(columnSelectDlg, columnSelectDlg.OkDialog);

                // When asked about automanage, decline
                if (expectAutoManageDialog)
                {
                    DismissAutoManageDialog();
                }
            }
            else
            {
                // We're expecting errors, collect them then move on
                var errDlg = ShowDialog<ImportTransitionListErrorDlg>(columnSelectDlg.OkDialog);

                // Check for a scenario discovered 7-5-23 where interaction of "check for errors" dialog results in improper
                // error handling: user isn't given the chance to cancel after OK if errors were previously reviewed
                // 
                // In column select dialog, hit OK
                // Get the error dialog, hit cancel - takes you back to column select
                // In column select, hit "Check for Errors"
                // Get the error dialog, hit OK - takes you back to column select
                // In column select dialog, hit OK - skips right over the expected error check dialog
                OkDialog(errDlg, errDlg.CancelDialog); // Cancel the error window rather than accepting - should take us back to column select dialog
                WaitForClosedForm(errDlg);
                errDlg = ShowDialog<ImportTransitionListErrorDlg>(columnSelectDlg.CheckForErrors);
                OkDialog(errDlg, errDlg.OkDialog); // Acknowledge the error should take us back to column select dialog
                WaitForClosedForm(errDlg);
                errDlg = ShowDialog<ImportTransitionListErrorDlg>(columnSelectDlg.OkDialog); // Should take us back to the error dialog that asks about proceeding with errors

                errorList.Clear();
                foreach (var err in errDlg.ErrorList)
                {
                    errorList.Add(err.ErrorMessage);
                }
                if (proceedWithErrors)
                {
                    OkDialog(errDlg, errDlg.AcceptButton.PerformClick);
                    WaitForClosedForm(columnSelectDlg);
                    // When asked about automanage, decline
                    if (expectAutoManageDialog)
                    {
                        DismissAutoManageDialog();
                    }
                }
                else
                {
                    OkDialog(errDlg, errDlg.Close);
                    OkDialog(columnSelectDlg, columnSelectDlg.CancelDialog); // Canceling the error dialog drops us back into the import dialog
                }
            }
        }

        private static void VerifyExplicitUseInColumnSelect(bool isAssayLibrary, ImportTransitionListColumnSelectDlg transitionSelectDlg)
        {
            // Verify that we don't use "Explicit*" language in dropdowns for assay library import
            var expectedHeaderTypes = ImportTransitionListColumnSelectDlg.GetKnownHeaderTypes(isAssayLibrary);
            var unexpectedHeaderTypes = ImportTransitionListColumnSelectDlg.GetKnownHeaderTypes(!isAssayLibrary);
            var forbidden = unexpectedHeaderTypes.Where(t => !expectedHeaderTypes.Contains(t)).Select(t => t.Name).ToArray();
            AssertEx.IsTrue(forbidden.Length > 0); // Headers should differ somewhat when importing assay library
            var items = transitionSelectDlg.ComboBoxes.SelectMany(c => c.Items.Select(item => item.ToString())).Distinct();
            AssertEx.IsTrue(!items.Any(forbidden.Contains));
        }

        public static void ImportTransitionListSkipColumnSelect(string csvPath, ICollection<string> errorList = null, bool proceedWithErrors = true, bool expectAutoManageDialog = false)
        {
            ImportAssayLibraryOrTransitionList(csvPath, false, errorList, proceedWithErrors, expectAutoManageDialog);
        }

        public static void PasteTransitionListSkipColumnSelect(bool expectColumnSelectDialog = true, bool expectAutoManageDialog = false)
        {
            PasteTransitionListSkipColumnSelect(SkylineWindow.Paste, expectColumnSelectDialog, expectAutoManageDialog);
        }

        public static void PasteTransitionListSkipColumnSelect(string text, bool expectColumnSelectDialog = true, bool expectAutoManageDialog = false)
        {
            PasteTransitionListSkipColumnSelect(() => SkylineWindow.Paste(text), expectColumnSelectDialog, expectAutoManageDialog);
        }

        private static void PasteTransitionListSkipColumnSelect(Action pasteAction, bool expectColumnSelectDialog, bool expectAutoManageDialog = false)
        {
            if (expectColumnSelectDialog)
            {
                var columnSelectDlg = ShowDialog<ImportTransitionListColumnSelectDlg>(pasteAction);
                WaitForConditionUI(() => columnSelectDlg.WindowShown); // Avoids possible race condition in code coverage tests
                VerifyExplicitUseInColumnSelect(false, columnSelectDlg);
                OkDialog(columnSelectDlg, columnSelectDlg.OkDialog);
            }
            else
            {
                RunUI(pasteAction);
            }
            // When asked about automanage, decline
            if (expectAutoManageDialog)
            {
                DismissAutoManageDialog();
            }
        }

        public static string ParseIrtProperties(string irtFormula, CultureInfo cultureInfo = null)
        {
            ParseIrtSlopeAndIntercept(irtFormula, cultureInfo??CultureInfo.CurrentCulture, out var slope, out var intercept);
            return $"IrtSlope = {slope},\r\nIrtIntercept = {intercept},\r\n";
        }

        public static void ParseIrtSlopeAndIntercept(string irtFormula, CultureInfo cultureInfo, out double slope, out double intercept)
        {
            var decimalSeparator = (cultureInfo ?? CultureInfo.CurrentCulture).NumberFormat.NumberDecimalSeparator;
            var match = Regex.Match(irtFormula, $@"iRT = (?<slope>\d+{decimalSeparator}\d+) \* [^+-]+? (?<sign>[+-]) (?<intercept>\d+{decimalSeparator}\d+)");
            Assert.IsTrue(match.Success);
            slope = double.Parse(match.Groups["slope"].Value, cultureInfo);
            intercept = double.Parse(match.Groups["intercept"].Value);
            if (match.Groups["sign"].Value == "-")
            {
                intercept = -intercept;
            }
        }

        /// <summary>
        /// Moves all the FloatingWindow's off the screen so they are not in the way of the
        /// main Skyline window's screenshots.
        /// </summary>
        /// <returns>A list of the original locations of the windows that were moved</returns>
        public static List<(FloatingWindow Window, Rectangle Bounds)> HideFloatingWindows()
        {
            var list = new List<(FloatingWindow Window, Rectangle Bounds)>();
            RunUI(() =>
            {
                foreach (var floatingWindow in FormUtil.OpenForms.OfType<FloatingWindow>())
                {
                    list.Add((floatingWindow, floatingWindow.Bounds));
                    floatingWindow.Location = FormEx.GetOffscreenPoint();
                }
            });
            return list;
        }
        /// <summary>
        /// Move the windows back to their original locations
        /// </summary>
        public static void RestoreFloatingWindows(List<(FloatingWindow Window, Rectangle Bounds)> list)
        {
            RunUI(() =>
            {
                foreach (var tuple in list)
                {
                    tuple.Window.Bounds = tuple.Bounds;
                }
            });
        }



        #region Modification helpers

        public static PeptideSettingsUI ShowPeptideSettings()
        {
            return ShowDialog<PeptideSettingsUI>(SkylineWindow.ShowPeptideSettingsUI);
        }

        public static PeptideSettingsUI ShowPeptideSettings(PeptideSettingsUI.TABS settingsTab)
        {
            return ShowDialog<PeptideSettingsUI>(() => SkylineWindow.ShowPeptideSettingsUI(settingsTab));
        }

        public static EditListDlg<SettingsListBase<StaticMod>, StaticMod> ShowEditStaticModsDlg(PeptideSettingsUI peptideSettingsUI)
        {
            return ShowDialog<EditListDlg<SettingsListBase<StaticMod>, StaticMod>>(peptideSettingsUI.EditStaticMods);
        }

        public static EditListDlg<SettingsListBase<StaticMod>, StaticMod> ShowEditHeavyModsDlg(PeptideSettingsUI peptideSettingsUI)
        {
            return ShowDialog<EditListDlg<SettingsListBase<StaticMod>, StaticMod>>(peptideSettingsUI.EditHeavyMods);
        }

        public static EditStaticModDlg ShowAddModDlg(EditListDlg<SettingsListBase<StaticMod>, StaticMod> editModsDlg)
        {
            return ShowDialog<EditStaticModDlg>(editModsDlg.AddItem);
        }

        public void AddStaticMod(StaticMod mod, PeptideSettingsUI peptideSettingsUI, string pauseText = null, int? pausePage = null)
        {
            var editStaticModsDlg = ShowEditStaticModsDlg(peptideSettingsUI);
            RunUI(editStaticModsDlg.SelectLastItem);
            AddMod(mod, editStaticModsDlg, pauseText, pausePage, typeof(EditStaticModDlg.StructuralModView));
        }

        public void AddHeavyMod(StaticMod mod, PeptideSettingsUI peptideSettingsUI, string pauseText = null, int? pausePage = null)
        {
            var editStaticModsDlg = ShowEditHeavyModsDlg(peptideSettingsUI);
            RunUI(editStaticModsDlg.SelectLastItem);
            AddMod(mod, editStaticModsDlg, pauseText, pausePage, typeof(EditStaticModDlg.IsotopeModView));
        }

        private void AddMod(StaticMod mod,
                            EditListDlg<SettingsListBase<StaticMod>, StaticMod> editModsDlg,
                            string pauseText,
                            int? pausePage,
                            Type viewType)
        {
            var addStaticModDlg = ShowAddModDlg(editModsDlg);
            RunUI(() => addStaticModDlg.Modification = mod);

            if (pauseText != null || pausePage.HasValue)
                PauseForScreenShotInternal(pauseText, viewType);

            OkDialog(addStaticModDlg, addStaticModDlg.OkDialog);
            OkDialog(editModsDlg, editModsDlg.OkDialog);
        }

        public static void AddStaticMod(string uniModName, PeptideSettingsUI peptideSettingsUI)
        {
            var editStaticModsDlg = ShowEditStaticModsDlg(peptideSettingsUI);
            RunUI(editStaticModsDlg.SelectLastItem);
            AddMod(uniModName, editStaticModsDlg);
        }

        public static void AddHeavyMod(string uniModName, PeptideSettingsUI peptideSettingsUI)
        {
            var editStaticModsDlg = ShowEditHeavyModsDlg(peptideSettingsUI);
            RunUI(editStaticModsDlg.SelectLastItem);
            AddMod(uniModName, editStaticModsDlg);
        }

        private static void AddMod(string uniModName, EditListDlg<SettingsListBase<StaticMod>, StaticMod> editModsDlg)
        {
            var addStaticModDlg = ShowAddModDlg(editModsDlg);
            RunUI(() => addStaticModDlg.SetModification(uniModName));
            OkDialog(addStaticModDlg, addStaticModDlg.OkDialog);

            OkDialog(editModsDlg, editModsDlg.OkDialog);
        }

        public static void SetStaticModifications(Func<IList<string>, IList<string>> changeMods)
        {
            RunDlg<PeptideSettingsUI>(SkylineWindow.ShowPeptideSettingsUI, dlg =>
            {
                dlg.PickedStaticMods = changeMods(dlg.PickedStaticMods).ToArray();
                dlg.OkDialog();
            });
        }

        #endregion

        #region Results helpers

        public void ImportResultsFile(string fileName, int waitForLoadSeconds = 420, string expectedErrorMessage = null,
            LockMassParameters lockMassParameters = null)
        {
            var docBefore = SkylineWindow.Document;
            ImportResultsDlg importResultsDlg;
            if (!SkylineWindow.ShouldPromptForDecoys(docBefore))
            {
                importResultsDlg = ShowDialog<ImportResultsDlg>(SkylineWindow.ImportResults);
            }
            else
            {
                var askDecoysDlg = ShowDialog<MultiButtonMsgDlg>(SkylineWindow.ImportResults);
                importResultsDlg = ShowDialog<ImportResultsDlg>(askDecoysDlg.ClickNo);
            }
            RunDlg<OpenDataSourceDialog>(() => importResultsDlg.NamedPathSets = importResultsDlg.GetDataSourcePathsFile(null),
               openDataSourceDialog =>
               {
                   openDataSourceDialog.SelectFile(fileName);
                   openDataSourceDialog.Open();
               });
            WaitForConditionUI(() => importResultsDlg.NamedPathSets != null);
            if (lockMassParameters == null)
            {
                OkDialog(importResultsDlg, importResultsDlg.OkDialog);
            }
            else
            {
                RunDlg<ImportResultsLockMassDlg>(importResultsDlg.OkDialog, dlg =>
                {
                    dlg.LockmassPositive = lockMassParameters.LockmassPositive ?? 0;
                    dlg.LockmassNegative = lockMassParameters.LockmassNegative ?? 0;
                    dlg.LockmassTolerance = lockMassParameters.LockmassTolerance ?? 0;
                    dlg.OkDialog();
                });
            }
            if (expectedErrorMessage != null)
            {
                var dlg = WaitForOpenForm<MessageDlg>();
                OkDialog(dlg, () =>
                {
                    StringAssert.Contains(dlg.Message, expectedErrorMessage);
                    dlg.CancelButton.PerformClick();
                });
            }
            else
            {
                WaitForDocumentChangeLoaded(docBefore, waitForLoadSeconds*1000);
                WaitForClosedAllChromatogramsGraph();
            }
        }

        public void ImportResultsReplicatesCE(string replicatesDirName, int waitForLoadSeconds = 420)
        {

            RunDlg<ImportResultsDlg>(SkylineWindow.ImportResults, importResultsDlg =>
            {
                importResultsDlg.RadioAddNewChecked = true;
                importResultsDlg.OptimizationName = ExportOptimize.CE;
                importResultsDlg.NamedPathSets = DataSourceUtil.GetDataSourcesInSubdirs(replicatesDirName).ToArray();
                string prefix = importResultsDlg.NamedPathSets.Select(ns => ns.Key).GetCommonPrefix();
                string suffix = importResultsDlg.NamedPathSets.Select(ns => ns.Key).GetCommonSuffix();
                // Rename all the replicates to remove the specified prefix and/or suffix, so those dialogs don't pop up.
                for (int i = 0; i < importResultsDlg.NamedPathSets.Length; i++)
                {
                    var namedSet = importResultsDlg.NamedPathSets[i];
                    importResultsDlg.NamedPathSets[i] = new KeyValuePair<string, MsDataFileUri[]>(
                        namedSet.Key.Substring(prefix.Length, namedSet.Key.Length - (prefix.Length+suffix.Length)), namedSet.Value);
                }
                importResultsDlg.OkDialog();
            });

            WaitForCondition(waitForLoadSeconds * 1000,
                () => SkylineWindow.Document.Settings.HasResults && SkylineWindow.Document.Settings.MeasuredResults.IsLoaded);
        }

        public void ImportResultsFiles(IEnumerable<MsDataFileUri> fileNames, int waitForLoadSeconds = 420)
        {
            ImportResultsDlg importResultsDlg;
            if (!SkylineWindow.ShouldPromptForDecoys(SkylineWindow.Document))
            {
                importResultsDlg = ShowDialog<ImportResultsDlg>(SkylineWindow.ImportResults);
            }
            else
            {
                var askDecoysDlg = ShowDialog<MultiButtonMsgDlg>(SkylineWindow.ImportResults);
                importResultsDlg = ShowDialog<ImportResultsDlg>(askDecoysDlg.ClickNo);
            }
            RunUI(() => importResultsDlg.NamedPathSets = importResultsDlg.GetDataSourcePathsFileReplicates(fileNames));

            string prefix = fileNames.Select(f => f.GetFileName()).GetCommonPrefix();
            if (prefix.Length < ImportResultsDlg.MIN_COMMON_PREFIX_LENGTH)
            {
                OkDialog(importResultsDlg, importResultsDlg.OkDialog);
            }
            else
            {
                ImportResultsNameDlg importResultsNameDlg = ShowDialog<ImportResultsNameDlg>(importResultsDlg.OkDialog);
                OkDialog(importResultsNameDlg, importResultsNameDlg.OkDialog);
            }
            WaitForCondition(waitForLoadSeconds * 1000,
                () => SkylineWindow.Document.Settings.HasResults && SkylineWindow.Document.Settings.MeasuredResults.IsLoaded);
        }

        /// <summary>
        /// Imports results in a directory with an extension and potentially a filter.
        /// </summary>
        /// <param name="dirPath">The directory path in which the data files are found</param>
        /// <param name="ext">The extension of the data files (e.g. raw, wiff, mzML, ...)</param>
        /// <param name="filter">A filter string the files must contain or null for no extra filtering</param>
        /// <param name="removePrefix">True to remove a shared prefix for the files</param>
        public void ImportResultsFiles(string dirPath, string ext, string filter, bool? removePrefix)
        {
            var doc = SkylineWindow.Document;
            var importResultsDlg = ShowDialog<ImportResultsDlg>(SkylineWindow.ImportResults);
            var openDataSourceDialog = ShowDialog<OpenDataSourceDialog>(() =>
                importResultsDlg.NamedPathSets = importResultsDlg.GetDataSourcePathsFile(null));
            RunUI(() =>
            {
                openDataSourceDialog.SetCurrentDirectory(new MsDataFilePath(dirPath));
                openDataSourceDialog.SelectAllFileType(ext, path => filter == null || path.Contains(filter));
                openDataSourceDialog.Open();
            });
            WaitForConditionUI(() => importResultsDlg.NamedPathSets != null);

            if (!removePrefix.HasValue)
                OkDialog(importResultsDlg, importResultsDlg.OkDialog);
            else
            {
                var importResultsNameDlg = ShowDialog<ImportResultsNameDlg>(importResultsDlg.OkDialog);
                PauseForScreenShot("Import Results");

                if (removePrefix.Value)
                    OkDialog(importResultsNameDlg, importResultsNameDlg.YesDialog);
                else
                    OkDialog(importResultsNameDlg, importResultsNameDlg.NoDialog);
            }
            WaitForDocumentChange(doc);
        }

        public void VerifyAllTransitionsHaveChromatograms()
        {
            var doc = WaitForDocumentLoaded();
            var tolerance = (float)doc.Settings.TransitionSettings.Instrument.MzMatchTolerance;
            foreach (var molecule in doc.Molecules)
            {
                foreach (var precursor in molecule.TransitionGroups)
                {
                    foreach (var chromatogramSet in doc.MeasuredResults.Chromatograms)
                    {
                        ChromatogramGroupInfo[] chromatogramGroups;
                        Assert.IsTrue(doc.MeasuredResults.TryLoadChromatogram(chromatogramSet, molecule, precursor, tolerance, out chromatogramGroups));
                        Assert.AreEqual(1, chromatogramGroups.Length);
                        foreach (var transition in precursor.Transitions)
                        {
                            var chromatogram = chromatogramGroups[0].GetTransitionInfo(transition, tolerance);
                            Assert.IsNotNull(chromatogram);
                        }
                    }
                }
            }
        }

        #endregion

        #region Spectral library test helpers

        public static IList<BlibSpectrumRecord> GetRefSpectra(string filename)
        {
            return SpectralLibraryTestUtil.GetRefSpectraFromPath(filename);
        }

        public static IList<BlibSpectrumRecord> GetRefSpectra(SQLiteConnection connection)
        {
            return SpectralLibraryTestUtil.GetRefSpectra(connection);
        }

        public static void CheckRefSpectra(IList<BlibSpectrumRecord> spectra, string peptideSeq, string peptideModSeq, int precursorCharge, double precursorMz, int numPeaks, double rT, IonMobilityAndCCS im = null)
        {
            SpectralLibraryTestUtil.CheckRefSpectra(spectra, peptideSeq, peptideModSeq, precursorCharge, precursorMz, numPeaks, rT, im);
        }

        #endregion
    }

    /// <summary>
    /// Bridges <see cref="IGarbageCollectionTracker"/> (Skyline) to
    /// <see cref="GarbageCollectionTracker"/> (TestRunnerLib).
    /// </summary>
    internal class GcTrackerAdapter : IGarbageCollectionTracker
    {
        public void Register<T>(T target)
        {
            GarbageCollectionTracker.Register(typeof(T), target);
        }
    }
}
