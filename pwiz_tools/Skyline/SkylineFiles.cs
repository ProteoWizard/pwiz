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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net; // HttpStatusCode
using System.Text;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Serialization;
using Ionic.Zip;
using Newtonsoft.Json.Linq;
using pwiz.PanoramaClient;
using pwiz.Common.DataBinding;
using pwiz.Common.SystemUtil;
using pwiz.CommonMsData;
using pwiz.CommonMsData.RemoteApi;
using pwiz.CommonMsData.RemoteApi.Ardia;
using pwiz.ProteomeDatabase.API;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Controls;
using pwiz.Skyline.Controls.Databinding;
using pwiz.Skyline.Controls.SeqNode;
using pwiz.Skyline.Controls.Startup;
using pwiz.Skyline.EditUI;
using pwiz.Skyline.FileUI;
using pwiz.Skyline.FileUI.PeptideSearch;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.DdaSearch;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.Extensions;
using pwiz.Skyline.Model.ElementLocators.ExportAnnotations;
using pwiz.Skyline.Model.Esp;
using pwiz.Skyline.Model.IonMobility;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.Koina.Models;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Lib.BlibData;
using pwiz.Skyline.Model.Lib.Midas;
using pwiz.Skyline.Model.Optimization;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Serialization;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.Skyline.ToolsUI;
using pwiz.Skyline.UtilUI;
using pwiz.Skyline.Model.Util.Extensions;
using DatabaseOpeningException = pwiz.Skyline.Model.Irt.DatabaseOpeningException;

namespace pwiz.Skyline
{
    public partial class SkylineWindow
    {
        private void fileMenu_DropDownOpening(object sender, EventArgs e)
        {
            ToolStripMenuItem menu = fileToolStripMenuItem;
            List<string> mruList = Settings.Default.MruList;
            string curDir = Settings.Default.ActiveDirectory;

            // If an ArdiaAccount is registered, include an "Upload to..." menu item
            ardiaPublishMenuItem.Visible = HasRegisteredArdiaAccount;

            int start = menu.DropDownItems.IndexOf(mruBeforeToolStripSeparator) + 1;
            while (!ReferenceEquals(menu.DropDownItems[start], mruAfterToolStripSeparator))
                menu.DropDownItems.RemoveAt(start);
            int len = Math.Min(mruList.Count, Settings.Default.MruLength);
            for (int i = 0; i < len; i++)
            {
                MruChosenHandler handler = new MruChosenHandler(this, mruList[i]);
                ToolStripMenuItem item = new ToolStripMenuItem(GetMruName(i, mruList[i], curDir), null,
                    handler.ToolStripMenuItemClick);
                if (!item.Text.EndsWith(mruList[i]))
                {
                    item.ToolTipText = mruList[i];
                }
                menu.DropDownItems.Insert(start + i, item);
            }
            mruAfterToolStripSeparator.Visible = (mruList.Count > 0);
        }

        private static string GetMruName(int index, string path, string curDir)
        {
            string name = path;
            if (curDir == Path.GetDirectoryName(path))
                name = Path.GetFileName(path);
            // Make index 1-based
            index++;
            if (index < 9)
                name = string.Format(@"&{0} {1}", index, name);
            return name;
        }

        private class MruChosenHandler
        {
            private readonly SkylineWindow _skyline;
            private readonly string _path;

            public MruChosenHandler(SkylineWindow skyline, string path)
            {
                _skyline = skyline;
                _path = path;
            }

            public void ToolStripMenuItemClick(object sender, EventArgs e)
            {
                if (!_skyline.CheckSaveDocument())
                    return;
                _skyline.OpenFile(_path);
            }
        }

        private void startPageMenuItem_Click(object sender, EventArgs e) { OpenStartPage(); }

        private void newMenuItem_Click(object sender, EventArgs e) { NewDocument(); }

        public void OpenStartPage()
        {
            if (!CheckSaveDocument())
                return;

            using (var startupForm = new StartPage())
            {
                if (startupForm.ShowDialog(this) == DialogResult.OK)
                {
                    startupForm.Action(this);
                }
            }
        }

        public void NewDocument()
        {
            NewDocument(false);
        }

        public void NewDocument(bool forced)
        {
            // Create a new document with the user's default settings.
            NewDocument(forced, SrmSettingsList.GetNewDocumentSettings(Settings.Default.SrmSettingsList[0]));
        }

        public void NewDocument(bool forced, SrmSettings settings)
        {
            if (!forced && !CheckSaveDocument())
                return;

            var document = new SrmDocument(settings);
            document = ConnectDocument(this, document, null) ??
                       new SrmDocument(SrmSettingsList.GetDefault());

            if (document.Settings.DataSettings.AuditLogging)
            {
                var entry = AuditLogEntry.GetAuditLoggingStartExistingDocEntry(document, ModeUI);
                document = entry?.AppendEntryToDocument(document) ?? document;
            }

            // Make sure settings lists contain correct values for
            // this document.
            document.Settings.UpdateLists(null);

            // Switch over to the new document
            SwitchDocument(document, null);
        }

        private void openContainingFolderMenuItem_Click(object sender, EventArgs e)
        {
            string args = string.Format(@"/select, ""{0}""", DocumentFilePath);
            Process.Start(@"explorer.exe", args);
        }

        private void openMenuItem_Click(object sender, EventArgs e)
        {
            ShowOpenFileDialog();
        }

        /// <summary>
        /// Shows the native Open dialog and opens whatever document the user selects.
        /// Factored out of <see cref="openMenuItem_Click"/> so that automated tests can
        /// invoke the same code path the menu command uses and drive the resulting native
        /// dialog with UI Automation.
        /// </summary>
        public void ShowOpenFileDialog()
        {
            if (!CheckSaveDocument())
                return;
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.InitialDirectory = Settings.Default.ActiveDirectory;
                dlg.CheckPathExists = true;
                dlg.SupportMultiDottedExtensions = true;
                dlg.DefaultExt = SrmDocument.EXT;
                dlg.Filter = TextUtil.FileDialogFiltersAll(SrmDocument.FILTER_DOC_AND_SKY_ZIP, SrmDocumentSharing.FILTER_SHARING, SkypFile.FILTER_SKYP);
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    Settings.Default.ActiveDirectory = Path.GetDirectoryName(dlg.FileName);

                    OpenDocumentFilePath(dlg.FileName, this);
                }
            }
        }

        /// <summary>
        /// Opens a file path that points to a document. Decides whether to call OpenSharedFile, OpenSkypFile,
        /// or OpenFile based on the file extension and/or its first few bytes.
        /// </summary>
        public bool OpenDocumentFilePath(string path, FormEx parentWindow = null)
        {
            if (path.EndsWith(SrmDocumentSharing.EXT))
                return OpenSharedFile(path, parentWindow);
            if (path.EndsWith(SkypFile.EXT))
                return OpenSkypFile(path, parentWindow);

            // A fairly common support question is "why won't this Skyline file open?" when they are actually
            // trying to open a .skyd file or somesuch.  Probably an artifact of Windows hiding file extensions.
            // Try to work around it by finding a plausible matching .sky file when asked to open a .sky? file.
            if (!path.EndsWith(SrmDocument.EXT) && !SrmDocument.IsSkylineFile(path, out _)) // Tolerate rename, eg foo.ski
            {
                path = SrmDocument.FindSiblingSkylineFile(path);
            }

            if (SrmDocumentSharing.IsZipFile(path))
                return OpenSharedFile(path, parentWindow);
            return OpenFile(path, parentWindow);
        }

        public bool OpenSharedFile(string zipPath, FormEx parentWindow = null)
        {
            try
            {
                var sharing = new SrmDocumentSharing(zipPath);

                using (var longWaitDlg = new LongWaitDlg())
                {
                    longWaitDlg.Text = Resources.SkylineWindow_OpenSharedFile_Extracting_Files;
                    longWaitDlg.PerformWork(parentWindow ?? this, 1000, sharing.Extract);
                    if (longWaitDlg.IsCanceled)
                        return false;
                }

                // Remember the directory containing the newly extracted file
                // as the active directory for the next open command.
                Settings.Default.ActiveDirectory = Path.GetDirectoryName(sharing.DocumentPath);

                return OpenFile(sharing.DocumentPath, parentWindow);
            }
            catch (ZipException zipException)
            {
                MessageDlg.ShowWithException(parentWindow ?? this, string.Format(SkylineResources.SkylineWindow_OpenSharedFile_The_zip_file__0__cannot_be_read,
                                                    zipPath), zipException);
                return false;
            }
            catch (Exception e)
            {
                var message = TextUtil.LineSeparate(string.Format(
                        Resources.SkylineWindow_OpenSharedFile_Failure_extracting_Skyline_document_from_zip_file__0__,
                        zipPath), e.Message);
                MessageDlg.ShowWithException(parentWindow ?? this, message, e);
                return false;
            }
        }

        public bool OpenSkypFile(string skypPath, FormEx parentWindow = null)
        {
            var skypSupport = new SkypSupport(this);
            return skypSupport.Open(skypPath, Settings.Default.ServerList, parentWindow);
        }

        private AuditLogEntry AskForLogEntry(FormEx parentWindow)
        {
            AuditLogEntry result = null;
            Invoke((Action)(() =>
            {
                using (var alert = new AlertDlg(
                    AuditLogStrings
                        .SkylineWindow_AskForLogEntry_The_audit_log_does_not_match_the_current_document__Would_you_like_to_add_a_log_entry_describing_the_changes_made_to_the_document_,
                    MessageBoxButtons.YesNo))
                {
                    if (alert.ShowDialog(parentWindow ?? this) == DialogResult.Yes)
                    {
                        using (var docChangeEntryDlg = new DocumentChangeLogEntryDlg())
                        {
                            docChangeEntryDlg.ShowDialog(parentWindow ?? this);
                            result = docChangeEntryDlg.Entry;
                            return;
                        }
                    }

                    result = AuditLogEntry.CreateUndocumentedChangeEntry();
                }
            }));
            return result;
        }

        /// <summary>
        /// Used in testing to know whether a document changed event comes from opening a file.
        /// </summary>
        private bool IsOpeningFile { get; set; }

        public bool OpenFile(string path, FormEx parentWindow = null)
        {
            // Remove any extraneous temporary chromatogram spill files.
            // ReSharper disable LocalizableElement
            var spillDirectory = Path.Combine(Path.GetDirectoryName(path) ?? "", "xic");
            // ReSharper restore LocalizableElement
            if (Directory.Exists(spillDirectory))
                DirectoryEx.SafeDelete(spillDirectory);

            Exception exception = null;
            SrmDocument document = null;

            try
            {
                using (var longWaitDlg = new LongWaitDlg(this))
                {
                    longWaitDlg.Text = SkylineResources.SkylineWindow_OpenFile_Loading___;
                    longWaitDlg.Message = Path.GetFileName(path);
                    longWaitDlg.ProgressValue = 0;
                    longWaitDlg.PerformWork(parentWindow ?? this, 500, progressMonitor =>
                    {
                        using var fileStream = File.OpenRead(path);
                        // The hash is computed under the read-ahead stream, so it happens on the reading
                        // thread as each block comes off the disk instead of on the thread parsing the XML
                        using var hashingStream = new HashingStream(fileStream, true);
                        // Reads ahead on its own thread so the file keeps transferring while the XML is parsed
                        using var sequentialReadStream = new SequentialReadStream(hashingStream, true);
                        using var progressStream = new ProgressStream(sequentialReadStream);
                        progressStream.SetProgressMonitor(progressMonitor, new ProgressStatus(Path.GetFileName(path)), true);
                        // Wrap stream in XmlReader so that BaseUri is known
                        var reader = XmlReader.Create(new StreamReader(progressStream, Encoding.UTF8),
                            new XmlReaderSettings { IgnoreWhitespace = true }, path);
                        XmlSerializer ser = new XmlSerializer(typeof (SrmDocument));
                        document = (SrmDocument) ser.Deserialize(reader);
                        // The parser can stop before the end of the file, and the reading thread may still be hashing.
                        // Reading to the end waits for that thread to hash the last block.
                        sequentialReadStream.CopyTo(Stream.Null);
                        var skylineDocumentHash = hashingStream.Done();

                        try
                        {
                            document = document.ReadAuditLog(path, skylineDocumentHash, ()=>AskForLogEntry(parentWindow));
                        }
                        catch (Exception e)
                        {
                            throw new AuditLogException(
                                string.Format(AuditLogStrings.AuditLogException_Error_when_loading_document_audit_log__0, path), e);

                        }
                    });

                    if (longWaitDlg.IsCanceled)
                        document = null;
                }
            }
            catch (Exception x)
            {
                var ex = x;
                if (AuditLogException.IsAuditLogInvolved(x))
                {
                    MessageDlg.ShowWithException(parentWindow ?? this, 
                        AuditLogException.GetMultiLevelMessage(x),
                        x);
                }
                else
                {
                    exception = x;
                    // Was that even a Skyline file?
                    if (!SrmDocument.IsSkylineFile(path, out var explained))
                    {
                        exception = new IOException(
                            explained, x); // Offer a more helpful explanation than that from the failed XML parser
                    }
                }
            }

            if (exception == null)
            {
                if (document == null)
                    return false;

                try
                {
                    document = ConnectDocument(parentWindow ?? this, document, path);
                    if (document == null || !CheckResults(document, path, parentWindow))
                        return false;

                    // Make sure settings lists contain correct values for
                    // this document.
                    // ReSharper disable once PossibleNullReferenceException
                    document.Settings.UpdateLists(path);
                }
                catch (Exception x)
                {
                    exception = x;
                }
            }

            if (exception == null)
            {
                try
                {
                    IsOpeningFile = true;

                    using (new SequenceTreeForm.LockDoc(_sequenceTreeForm))
                    {
                        // Switch over to the opened document
                        SwitchDocument(document, path);
                    }
                    // Locking the sequenceTree can throw off the node count status
                    UpdateNodeCountStatus();
                }
                catch (Exception x)
                {
                    exception = x;
                }
                finally
                {
                    IsOpeningFile = false;
                }
            }

            if (exception != null)
            {
                new MessageBoxHelper(parentWindow ?? this).ShowXmlParsingError(
                    string.Format(SkylineResources.SkylineWindow_OpenFile_Failure_opening__0__, path), path, exception);
                return false;
            }

            if (SequenceTree != null && SequenceTree.Nodes.Count > 0 && !SequenceTree.RestoredFromPersistentString)
                SequenceTree.SelectedNode = SequenceTree.Nodes[0];

            // Once user has opened an existing document, stop reminding them to set a default UI mode
            if (string.IsNullOrEmpty(Settings.Default.UIMode))
            {
                // ReSharper disable PossibleNullReferenceException
                var mode = document.DocumentType == SrmDocument.DOCUMENT_TYPE.none
                    ? SrmDocument.DOCUMENT_TYPE.proteomic
                    : document.DocumentType;
                // ReSharper restore PossibleNullReferenceException
                Settings.Default.UIMode = mode.ToString();
            }

            CheckRecordedAuditLog(document, path);
            return true;
        }

        /// <summary>
        /// Compares a document bound to a Panorama folder with the latest state the folder recorded, in the background
        /// so opening never waits on the network, and warns when the document is older than or differs from it.
        /// </summary>
        private void CheckRecordedAuditLog(SrmDocument document, string documentPath)
        {
            // What was known applied to the audit log of the document that was open before, even if it was the same file
            _recordedAuditLogGuid = null;
            _recordedAuditLogState = null;
            _recordedAuditLogEntries = null;
            if (!AuditLogPanoramaRecorder.IsBound(document))
                return;

            var recorder = AuditLogRecorderFactory();

            void ShowMessage(string text, Exception exception)
            {
                RunUIActionAsync(() =>
                {
                    // The user may have opened another document since
                    if (!Equals(documentPath, DocumentFilePath) ||
                        !Equals(document.Settings.DataSettings.DocumentGuid, DocumentUI.Settings.DataSettings.DocumentGuid))
                        return;
                    if (exception == null)
                        MessageDlg.Show(this, text);
                    else
                        MessageDlg.ShowWithException(this, text, exception);
                });
            }

            ActionUtil.RunAsync(() =>
            {
                RecordedAuditLogState recorded;
                try
                {
                    recorded = recorder.GetRecordedState(document);
                }
                catch (Exception e)
                {
                    if (ExceptionUtil.IsProgrammingDefect(e))
                        throw;
                    ShowMessage(TextUtil.LineSeparate(
                        AuditLogStrings.SkylineWindow_CheckRecordedAuditLog_This_document_s_audit_log_could_not_be_checked_against_the_state_recorded_on_Panorama_,
                        e.Message), e);
                    return;
                }

                string message = null;
                AuditLogRecordStatus status;
                try
                {
                    status = AuditLogPanoramaRecorder.CheckDocument(document, documentPath, recorded);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    ShowMessage(TextUtil.LineSeparate(
                        AuditLogStrings.SkylineWindow_CheckRecordedAuditLog_This_document_s_audit_log_could_not_be_checked_against_the_state_recorded_on_Panorama_,
                        e.Message), e);
                    return;
                }
                var signatureStatus = AuditLogSignatureStatus.FromRecordedState(recorded, status == AuditLogRecordStatus.verified);
                RunUIActionAsync(() => SetRecordedAuditLogState(document.Settings.DataSettings.DocumentGuid, recorded,
                    status == AuditLogRecordStatus.verified ? document.AuditLog.AuditLogEntries : null));
                switch (status)
                {
                    case AuditLogRecordStatus.verified:
                    case AuditLogRecordStatus.newer_than_recorded:
                        if (signatureStatus != null && signatureStatus.ChangedSinceSigned)
                        {
                            var signedMessage = string.Format(AuditLogStrings.SkylineWindow_CheckRecordedAuditLog_This_document_has_changed_since_it_was_signed_on_Panorama___0_, signatureStatus.SignaturesText);
                            ShowMessage(signedMessage, null);
                        }
                        break;
                    case AuditLogRecordStatus.older_or_changed:
                        message = AuditLogStrings.SkylineWindow_CheckRecordedAuditLog_This_document_does_not_contain_the_latest_state_of_its_audit_log_recorded_on_Panorama_on__0__by__1___It_may_be_an_older_copy__or_its_audit_log_may_have_been_changed_;
                        break;
                    case AuditLogRecordStatus.document_changed:
                        message = AuditLogStrings.SkylineWindow_CheckRecordedAuditLog_This_document_does_not_match_the_state_recorded_on_Panorama_on__0__by__1___It_was_changed_after_it_was_last_saved_by_Skyline_;
                        break;
                    case AuditLogRecordStatus.results_changed:
                        message = AuditLogStrings.SkylineWindow_CheckRecordedAuditLog_The_results_file_of_this_document_does_not_match_the_one_recorded_on_Panorama_on__0__by__1___It_was_changed_after_the_document_was_last_saved_by_Skyline_;
                        break;
                }
                if (message != null)
                {
                    message = string.Format(message, recorded.ServerTimeUtc.ToLocalTime(), recorded.ServerUserDisplayName ?? recorded.ServerUser);
                    ShowMessage(message, null);
                }
            }, @"Check audit log on Panorama");
        }

        private SrmDocument ConnectDocument(IWin32Window parent, SrmDocument document, string path)
        {
            document = ConnectLibrarySpecs(parent, document, path);
            if (document != null)
                document = ConnectBackgroundProteome(parent, document, path);
            if (document != null)
                document = ConnectIrtDatabase(parent, document, path);
            if (document != null)
                document = ConnectOptimizationDatabase(parent, document, path);
            if (document != null)
                document = ConnectIonMobilityLibrary(parent, document, path);
            return document;
        }

        private SrmDocument ConnectLibrarySpecs(IWin32Window parent, SrmDocument document, string documentPath)
        {
            string docLibFile = null;
            if (!string.IsNullOrEmpty(documentPath) && document.Settings.PeptideSettings.Libraries.HasDocumentLibrary)
            {
                docLibFile = BiblioSpecLiteSpec.GetLibraryFileName(documentPath);
                if (!File.Exists(docLibFile))
                {
                    MessageDlg.Show(parent, string.Format(SkylineResources.SkylineWindow_ConnectLibrarySpecs_Could_not_find_the_spectral_library__0__for_this_document__Without_the_library__no_spectrum_ID_information_will_be_available_, docLibFile));
                }
            }

            var settings = document.Settings.ConnectLibrarySpecs((library, librarySpec) =>
                {
                    string name = library != null ? library.Name : librarySpec.Name;
                    LibrarySpec spec;
                    if (Settings.Default.SpectralLibraryList.TryGetValue(name, out spec))
                    {
                        if (File.Exists(spec.FilePath))
                            return spec;                        
                    }
                    if (documentPath == null)
                        return null;

                    string fileName = library != null ? library.FileNameHint : Path.GetFileName(librarySpec.FilePath);
                    if (fileName != null)
                    {
                        // First look for the file name in the document directory
                        string pathLibrary = PathEx.FindExistingRelativeFile(documentPath, fileName);
                        if (pathLibrary != null)
                            return CreateLibrarySpec(library, librarySpec, pathLibrary, true);
                        // In the user's default library directory
                        pathLibrary = Path.Combine(Settings.Default.LibraryDirectory ?? string.Empty, fileName);
                        if (File.Exists(pathLibrary))
                            return CreateLibrarySpec(library, librarySpec, pathLibrary, false);
                    }

                    using (var dlg = new MissingFileDlg())
                    {
                        dlg.ItemName = name;
                        dlg.ItemType = SkylineResources.SkylineWindow_ConnectLibrarySpecs_Spectral_Library;
                        dlg.Filter = library != null ? library.SpecFilter : librarySpec.Filter;
                        dlg.FileHint = fileName;
                        dlg.FileDlgInitialPath = Path.GetDirectoryName(documentPath);
                        dlg.Title = SkylineResources.SkylineWindow_ConnectLibrarySpecs_Find_Spectral_Library;
                        if (dlg.ShowDialog(parent) == DialogResult.OK)
                        {
                            Settings.Default.LibraryDirectory = Path.GetDirectoryName(dlg.FilePath);
                            return CreateLibrarySpec(library, librarySpec, dlg.FilePath, false);
                        }
                    }

                    return null;
                }, docLibFile);

            if (settings == null)
                return null; // User cancelled

            if (ReferenceEquals(settings, document.Settings))
                return document;
            
            // If the libraries were moved to disconnected state, then avoid updating
            // the document tree for this change, or it will strip all the library
            // information off the document nodes.
            if (settings.PeptideSettings.Libraries.DisconnectedLibraries != null)
                return document.ChangeSettingsNoDiff(settings);

            return document.ChangeSettings(settings);
        }

        private static LibrarySpec CreateLibrarySpec(Library library, LibrarySpec librarySpec, string pathLibrary, bool local)
        {
            var newLibrarySpec = library != null
                ? library.CreateSpec(pathLibrary)
                : librarySpec.ChangeFilePath(pathLibrary);
            if (local)
                newLibrarySpec = newLibrarySpec.ChangeDocumentLocal(true);
            return newLibrarySpec;
        }

        private SrmDocument ConnectIrtDatabase(IWin32Window parent, SrmDocument document, string documentPath)
        {
            var settings = document.Settings.ConnectIrtDatabase(calc => FindIrtDatabase(parent, documentPath, calc));
            if (settings == null)
                return null;
            if (ReferenceEquals(settings, document.Settings))
                return document;
            return document.ChangeSettings(settings);
        }


        private RCalcIrt FindIrtDatabase(IWin32Window parent, string documentPath, RCalcIrt irtCalc)
        {

            RetentionScoreCalculatorSpec result;
            if (Settings.Default.RTScoreCalculatorList.TryGetValue(irtCalc.Name, out result))
            {
                var calc = result as RCalcIrt;
                if (calc != null && File.Exists(calc.DatabasePath))
                    return calc;
            }
            if (documentPath == null)
                return null;

            // First look for the file name in the document directory
            string filePath = PathEx.FindExistingRelativeFile(documentPath, irtCalc.DatabasePath);
            if (filePath != null)
            {
                try
                {
                    return irtCalc.ChangeDatabasePath(filePath);
                }
                catch (CalculatorException)
                {
                    //Todo: should this fail silenty or raise another dialog box?
                }
            }

            do
            {
                using (var dlg = new MissingFileDlg())
                {
                    dlg.ItemName = irtCalc.Name;
                    dlg.ItemType = SkylineResources.SkylineWindow_FindIrtDatabase_iRT_Calculator;
                    dlg.Filter = TextUtil.FileDialogFilterAll(SkylineResources.SkylineWindow_FindIrtDatabase_iRT_Database_Files, IrtDb.EXT);
                    dlg.FileHint = Path.GetFileName(irtCalc.DatabasePath);
                    dlg.FileDlgInitialPath = Path.GetDirectoryName(documentPath);
                    dlg.Title = SkylineResources.SkylineWindow_FindIrtDatabase_Find_iRT_Calculator;
                    if (dlg.ShowDialog(parent) == DialogResult.OK)
                    {
                        if (dlg.FilePath == null)
                            return RCalcIrt.NONE;
                        
                        try
                        {
                            return irtCalc.ChangeDatabasePath(dlg.FilePath);
                        }
                        catch (DatabaseOpeningException e)
                        {
                            var message = TextUtil.SpaceSeparate(
                                SkylineResources.SkylineWindow_FindIrtDatabase_The_database_file_specified_could_not_be_opened,
                                e.Message);
                            MessageDlg.Show(parent, message);
                        }
                    }
                    else
                    {
                        return null;
                    }
                }
            }
            while (true);
        }

        private SrmDocument ConnectOptimizationDatabase(IWin32Window parent, SrmDocument document, string documentPath)
        {
            var settings = document.Settings.ConnectOptimizationDatabase(lib => FindOptimizationDatabase(parent, documentPath, lib));
            if (settings == null)
                return null;
            if (ReferenceEquals(settings, document.Settings))
                return document;
            return document.ChangeSettings(settings);
        }


        private OptimizationLibrary FindOptimizationDatabase(IWin32Window parent, string documentPath, OptimizationLibrary optLib)
        {
            if (optLib.IsNone)
                return optLib;

            OptimizationLibrary lib;
            if (Settings.Default.OptimizationLibraryList.TryGetValue(optLib.Name, out lib))
            {
                if (lib != null && File.Exists(lib.DatabasePath))
                    return lib;
            }
            if (documentPath == null)
                return null;

            // First look for the file name in the document directory
            string filePath = PathEx.FindExistingRelativeFile(documentPath, optLib.DatabasePath);
            if (filePath != null)
            {
                try
                {
                    return optLib.ChangeDatabasePath(filePath);
                }
                // ReSharper disable once EmptyGeneralCatchClause
                catch (Exception)
                {
                    //Todo: should this fail silenty or raise another dialog box?
                }
            }

            do
            {
                using (var dlg = new MissingFileDlg())
                {
                    dlg.ItemName = optLib.Name;
                    dlg.ItemType = SkylineResources.SkylineWindow_FindOptimizationDatabase_Optimization_Library;
                    dlg.Filter = TextUtil.FileDialogFilterAll(SkylineResources.SkylineWindow_FindOptimizationDatabase_Optimization_Library_Files, OptimizationDb.EXT);
                    dlg.FileHint = Path.GetFileName(optLib.DatabasePath);
                    dlg.FileDlgInitialPath = Path.GetDirectoryName(documentPath);
                    dlg.Title = SkylineResources.SkylineWindow_FindOptimizationDatabase_Find_Optimization_Library;
                    if (dlg.ShowDialog(parent) == DialogResult.OK)
                    {
                        if (dlg.FilePath == null)
                            return OptimizationLibrary.NONE;

                        try
                        {
                            return optLib.ChangeDatabasePath(dlg.FilePath);
                        }
                        catch (OptimizationsOpeningException e)
                        {
                            var message = TextUtil.SpaceSeparate(
                                SkylineResources.SkylineWindow_FindOptimizationDatabase_The_database_file_specified_could_not_be_opened_,
                                e.Message);
                            MessageDlg.Show(parent, message);
                        }
                    }
                    else
                    {
                        return null;
                    }
                }
            }
            while (true);
        }

        private SrmDocument ConnectIonMobilityLibrary(IWin32Window parent, SrmDocument document, string documentPath)
        {
            var settings = document.Settings.ConnectIonMobilityLibrary(imsdb => FindIonMobilityLibrary(parent, documentPath, imsdb));
            if (settings == null)
                return null;
            if (ReferenceEquals(settings, document.Settings))
                return document;
            return document.ChangeSettings(settings);
        }

        private IonMobilityLibrary FindIonMobilityLibrary(IWin32Window parent, string documentPath, IonMobilityLibrary ionMobilityLibrary)
        {

            IonMobilityLibrary result;
            if (Settings.Default.IonMobilityLibraryList.TryGetValue(ionMobilityLibrary.Name, out result))
            {
                if (result != null && File.Exists(result.FilePath))
                    return result;
            }
            if (documentPath == null)
                return null;

            // First look for the file name in the document directory
            string filePath = PathEx.FindExistingRelativeFile(documentPath, ionMobilityLibrary.FilePath);
            if (filePath != null)
            {
                try
                {
                    return ionMobilityLibrary.ChangeDatabasePath(filePath);
                }
                // ReSharper disable once EmptyGeneralCatchClause
                catch 
                {
                    //Todo: should this fail silenty or raise another dialog box?
                }
            }

            do
            {
                using (var dlg = new MissingFileDlg())
                {
                    dlg.ItemName = ionMobilityLibrary.Name;
                    dlg.ItemType = SkylineResources.SkylineWindow_FindIonMobilityLibrary_Ion_Mobility_Library;
                    dlg.Filter = TextUtil.FileDialogFilterAll(SkylineResources.SkylineWindow_FindIonMobilityDatabase_ion_mobility_library_files, IonMobilityDb.EXT);
                    dlg.FileHint = Path.GetFileName(ionMobilityLibrary.FilePath);
                    dlg.FileDlgInitialPath = Path.GetDirectoryName(documentPath);
                    dlg.Title = SkylineResources.SkylineWindow_FindIonMobilityLibrary_Find_Ion_Mobility_Library;
                    if (dlg.ShowDialog(parent) == DialogResult.OK)
                    {
                        if (dlg.FilePath == null)
                            return IonMobilityLibrary.NONE;

                        try
                        {
                            return ionMobilityLibrary.ChangeDatabasePath(dlg.FilePath);
                        }
                        catch (DatabaseOpeningException e)
                        {
                            var message = TextUtil.SpaceSeparate(
                                SkylineResources.SkylineWindow_FindIonMobilityDatabase_The_ion_mobility_library_specified_could_not_be_opened_,
                                e.Message); 
                            MessageDlg.Show(parent, message);
                        }
                    }
                    else
                    {
                        return null;
                    }
                }
            }
            while (true);
        }

        private SrmDocument ConnectBackgroundProteome(IWin32Window parent ,SrmDocument document, string documentPath)
        {
            var settings = document.Settings.ConnectBackgroundProteome(backgroundProteomeSpec =>
                FindBackgroundProteome(parent, documentPath, backgroundProteomeSpec));
            if (settings == null)
                return null;
            if (ReferenceEquals(settings, document.Settings))
                return document;
            return document.ChangeSettings(settings);
        }

        private BackgroundProteomeSpec FindBackgroundProteome(IWin32Window parent, string documentPath, BackgroundProteomeSpec backgroundProteomeSpec)
        {
            var result = Settings.Default.BackgroundProteomeList.GetBackgroundProteomeSpec(backgroundProteomeSpec.Name);
            if (result != null)
            {
                if (File.Exists(result.DatabasePath))
                    return result;
            }
            if (documentPath == null)
                return null;

            // Is the saved path correct?  Then just use that.
            if (File.Exists(backgroundProteomeSpec.DatabasePath))
                return new BackgroundProteomeSpec(backgroundProteomeSpec.Name, backgroundProteomeSpec.DatabasePath);

            // First look for the file name in the document directory
            string pathBackgroundProteome = PathEx.FindExistingRelativeFile(documentPath, backgroundProteomeSpec.DatabasePath);
            if (pathBackgroundProteome != null)
                return new BackgroundProteomeSpec(backgroundProteomeSpec.Name, pathBackgroundProteome);
            // In the user's default library directory
            string fileName = Path.GetFileName(backgroundProteomeSpec.DatabasePath);
            pathBackgroundProteome = Path.Combine(Settings.Default.ProteomeDbDirectory ?? string.Empty, fileName ?? string.Empty);
            if (File.Exists(pathBackgroundProteome))
                return new BackgroundProteomeSpec(backgroundProteomeSpec.Name, pathBackgroundProteome);
            using (var dlg = new MissingFileDlg())
            {
                dlg.FileHint = fileName;
                dlg.ItemName = backgroundProteomeSpec.Name;
                dlg.ItemType = SkylineResources.SkylineWindow_FindBackgroundProteome_Background_Proteome;
                dlg.Filter = TextUtil.FileDialogFilterAll(SkylineResources.SkylineWindow_FindBackgroundProteome_Proteome_File, ProteomeDb.EXT_PROTDB);
                dlg.FileDlgInitialPath = Settings.Default.ProteomeDbDirectory;
                dlg.Title = SkylineResources.SkylineWindow_FindBackgroundProteome_Find_Background_Proteome;
                if (dlg.ShowDialog(parent) == DialogResult.OK)
                {
                    if (dlg.FilePath == null)
                    {
                        return BackgroundProteomeList.GetDefault();
                    }
                    
                    Settings.Default.ProteomeDbDirectory = Path.GetDirectoryName(dlg.FilePath);
                    
                    return new BackgroundProteomeSpec(backgroundProteomeSpec.Name, dlg.FilePath);
                }
            }
            return null;
        }

        private bool CheckResults(SrmDocument document, string path, FormEx parent)
        {
            string pathCache = ChromatogramCache.FinalPathForName(path, null);
            if (!document.Settings.HasResults)
            {
                try
                {
                    // On open, make sure a document with no results does not have a
                    // data cache file, since one may have been left behind on a Save As.
                    FileEx.SafeDelete(pathCache);
                }
                catch (Exception e)
                {
                    MessageDlg.ShowException(parent ?? this, e);
                }
            }
            else if (!File.Exists(pathCache) &&
                // For backward compatibility, check to see if any per-replicate
                // cache files exist.
                !File.Exists(ChromatogramCache.FinalPathForName(path,
                    document.Settings.MeasuredResults.Chromatograms[0].Name)))
            {
                // It has become clear that showing a message box about rebuilding
                // the cache on open is shocking to people, and they immediately
                // worry that a "rebuild" will cause them to lose work.  So, first
                // figure out if any of the sample files are missing from places
                // Skyline will find them.
                var missingFiles = new List<string>();
                //var foundFiles = new List<string>();
                foreach (var chromSet in document.Settings.MeasuredResults.Chromatograms)
                {
                    foreach (var pathFileSample in chromSet.MSDataFilePaths)
                    {
                        var msDataFilePath = pathFileSample as MsDataFilePath;
                        if (null == msDataFilePath)
                        {
                            continue;
                        }
                        string pathFile = msDataFilePath.FilePath;
                        if (missingFiles.Contains(pathFile))
                            continue;
                        string pathPartCache = ChromatogramCache.PartPathForName(path,  pathFileSample);
                        if (File.Exists(pathFile) ||
                            Directory.Exists(pathFile) || // some sample "files" are actually directories (.d etc)
                            File.Exists(pathPartCache) ||
                            File.Exists(Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, Path.GetFileName(pathFile) ?? string.Empty)))
                        {
                            //foundFiles.Add(pathFile);
                        }
                        else
                        {
                            missingFiles.Add(pathFile);
                        }
                    }
                }
                // If all necessary data is present, just start rebuilding without asking
                // to avoid shocking the user.
                if (missingFiles.Count == 0)
                    return true;

                // TODO: Ask the user to locate the missing data files
                string missingFilesString = TextUtil.LineSeparate(missingFiles);
                string message = TextUtil.LineSeparate(string.Format(
                                    SkylineResources.SkylineWindow_CheckResults_The_data_file___0___is_missing__and_the_following_original_instrument_output_could_not_be_found_,
                                    ChromatogramCache.FinalPathForName(path, null)),
                                    string.Empty,
                                    missingFilesString,
                                    string.Empty,
                                    SkylineResources.SkylineWindow_CheckResults_Click_OK_to_open_the_document_anyway);

                if (MultiButtonMsgDlg.Show(parent ?? this, message, MultiButtonMsgDlg.BUTTON_OK) == DialogResult.Cancel)
                {
                    return false;
                }                    
            }

            return true;
        }

        private void openPanorama_Click(object sender, EventArgs e)
        {
            if (!CheckSaveDocument())
            {
                return;
            }
            OpenFromPanorama();
        }

        /// <summary>
        /// Allows user to browse Skyline documents on a Panorama server, and choose a document to download
        /// and open in Skyline. 
        /// </summary>
        /// <param name="downloadFilePath">Local path where the file from Panorama is downloaded.
        /// If null, the user selects the download path with the SaveFileDialog. Automated tests 
        /// can set the download path to avoid using SaveFileDialog.
        /// </param>
        public void OpenFromPanorama(string downloadFilePath = null)
        {
            var servers = Settings.Default.ServerList;
            if (servers.Count == 0)
            {
                if (MultiButtonMsgDlg.Show(this,
                        TextUtil.LineSeparate(
                            SkylineResources.SkylineWindow_OpenFromPanorama_No_Panorama_servers_were_found_,
                            SkylineResources.SkylineWindow_OpenFromPanorama_Press__Add__to_add_a_new_server_),
                        SkylineResources.SkylineWindow_Add) == DialogResult.Cancel)
                    return;

                var serverPanoramaWeb = new Server(PanoramaUtil.PANORAMA_WEB, string.Empty, string.Empty);
                var newServer = servers.EditItem(this, serverPanoramaWeb, null, null);
                if (newServer == null)
                    return;

                Settings.Default.ServerList = servers = servers.ChangeAdd(newServer);
            }

            var panoramaServers = servers.Cast<PanoramaServer>().ToList();

            var state = string.Empty;
            if (!string.IsNullOrEmpty(Settings.Default.PanoramaTreeState))
            {
                state = Settings.Default.PanoramaTreeState;
            }

            try
            {
                using var dlg = new PanoramaFilePicker(panoramaServers, state);
                dlg.Text = SkylineResources.SkylineWindow_OpenFromPanorama_Open_From_Panorama;
                
                using (var waitDlg = new LongWaitDlg())
                {
                    waitDlg.Text = SkylineResources.SkylineWindow_OpenFromPanorama_Loading_remote_server_folders;
                    var status = waitDlg.PerformWork(this, 800, progressMonitor =>
                    {
                        // Set initial message with indeterminate progress (marquee/busy-wait) before downloading folder JSON
                        progressMonitor.UpdateProgress(new ProgressStatus(PanoramaClient.Properties.Resources.PanoramaFolderBrowser_InitializeServers_Requesting_remote_server_folders).ChangePercentComplete(-1));
                        // Fetch data on background thread (control already created on UI thread)
                        dlg.LoadServerData(progressMonitor);
                    });
                    
                    if (status.IsCanceled)
                        return; // User canceled - don't show dialog
                }

                if (dlg.ShowDialog(this) == DialogResult.Cancel)
                    return;

                Settings.Default.PanoramaTreeState = dlg.FolderBrowser.TreeState;
                var folderPath = string.Empty;
                if (!string.IsNullOrEmpty(Settings.Default.PanoramaLocalSavePath))
                {
                    folderPath = Settings.Default.PanoramaLocalSavePath;
                }
                var curServer = dlg.FolderBrowser.GetActiveServer();

                var downloadPath = string.Empty;
                var extension = dlg.FileName.EndsWith(SrmDocumentSharing.EXT) ? SrmDocumentSharing.EXT : SrmDocument.EXT;
                if (downloadFilePath == null)
                {
                    using (var saveAsDlg = new SaveFileDialog())
                    {
                        saveAsDlg.FileName = dlg.FileName;
                        saveAsDlg.DefaultExt = extension;
                        saveAsDlg.SupportMultiDottedExtensions = true;
                        saveAsDlg.Filter = TextUtil.FileDialogFiltersAll(SrmDocument.FILTER_DOC_AND_SKY_ZIP, SrmDocumentSharing.FILTER_SHARING, SkypFile.FILTER_SKYP);
                        saveAsDlg.InitialDirectory = folderPath;
                        saveAsDlg.OverwritePrompt = true;
                        if (saveAsDlg.ShowDialog(this) != DialogResult.OK)
                        {
                            return;
                        }

                        Settings.Default.PanoramaLocalSavePath = Path.GetDirectoryName(saveAsDlg.FileName);
                        var folder = Path.GetDirectoryName(saveAsDlg.FileName);
                        if (!string.IsNullOrEmpty(folder))
                        {
                            downloadPath = saveAsDlg.FileName;
                        }
                    }
                }
                else
                {
                    downloadPath = downloadFilePath;
                }

                if (!string.IsNullOrEmpty(downloadPath))
                {
                    var size = dlg.FileSize;
                    var success = DownloadPanoramaFile(downloadPath, dlg.FileName, dlg.FileUrl, curServer, size);
                    if (dlg.FileName.EndsWith(SrmDocumentSharing.EXT) && success)
                    {
                        OpenSharedFile(downloadPath);
                    }
                    else if (dlg.FileName.EndsWith(SrmDocument.EXT) && success)
                    {
                        OpenFile(downloadPath);
                    }
                }

                Settings.Default.PanoramaTreeState = dlg.FolderBrowser.TreeState;
            }
            catch (Exception e)
            {
                ExceptionUtilUI.DisplayOrReportException(this, e);
            }
        }

        public bool DownloadPanoramaFile(string downloadPath, string fileName, string fileUrl, PanoramaServer curServer, long size, 
            IPanoramaClient panoramaClient = null /* Automated tests can provide their own IPanoramaClient when they call this method */)
        {
            try
            {
                panoramaClient ??= new WebPanoramaClient(curServer.URI, curServer.Username, curServer.Password);
                using (var fileSaver = new FileSaver(downloadPath))
                using (var longWaitDlg = new LongWaitDlg())
                {
                    longWaitDlg.Text = string.Format(SkylineResources.SkylineWindow_OpenFromPanorama_Downloading_file__0_, fileName);
                    var progressStatus = longWaitDlg.PerformWork(this, 800,
                        progressMonitor => panoramaClient.DownloadFile(fileUrl, fileSaver.SafeName, size, fileName,
                            progressMonitor, new ProgressStatus()));

                    // Check for user cancellation (exceptions are handled in catch block)
                    if (progressStatus.IsCanceled)
                        return false;

                    fileSaver.Commit();
                }

                return true;
            }
            catch (Exception e)
            {
                if (ExceptionUtil.IsProgrammingDefect(e))
                    throw;
                
                // Check for 404 Not Found - show user-friendly message
                var statusCode = NetworkRequestException.GetHttpStatusCode(e);
                if (statusCode == HttpStatusCode.NotFound)
                {
                    MessageDlg.ShowWithException(this,
                        Resources.SkylineWindow_DownloadPanoramaFile_File_does_not_exist__It_may_have_been_deleted_on_the_server_,
                        e);
                }
                else
                {
                    MessageDlg.ShowException(this, e);
                }
                return false;
            }
        }

        private void saveMenuItem_Click(object sender, EventArgs e)
        {
            SaveDocument();
        }

        private void saveAsMenuItem_Click(object sender, EventArgs e)
        {
            SaveDocumentAs();
        }

        private bool CheckSaveDocument()
        {
            if (Dirty)
            {
                var result = MultiButtonMsgDlg.Show(this,
                    SkylineResources.SkylineWindow_CheckSaveDocument_Do_you_want_to_save_changes,
                    SkylineResources.SkylineWindow_CheckSaveDocument_Yes, SkylineResources.SkylineWindow_CheckSaveDocument_No, true);
                switch (result)
                {
                    case DialogResult.Yes:
                        return SaveDocument();
                    case DialogResult.Cancel:
                        return false;
                }
            }
            return true;
        }

        public bool SaveDocument()
        {
            string fileName = DocumentFilePath;
            if (string.IsNullOrEmpty(fileName))
                return SaveDocumentAs();
            
            return SaveDocument(fileName);
        }

        private bool SaveDocumentAs()
        {
            // Make sure results are loaded before performing a Save As,
            // since the results cache must be copied to the new location.
            if (!DocumentUI.IsSavable)
            {
                MessageDlg.Show(this, SkylineResources.SkylineWindow_SaveDocumentAs_The_document_must_be_fully_loaded_before_it_can_be_saved_to_a_new_name);
                return false;
            }

            using (var dlg = new SaveFileDialog())
            {
                var isSaveAs = false;

                dlg.InitialDirectory = Settings.Default.ActiveDirectory;
                dlg.OverwritePrompt = true;
                dlg.DefaultExt = SrmDocument.EXT;
                dlg.Filter = TextUtil.FileDialogFiltersAll(SrmDocument.FILTER_DOC);
                if (!string.IsNullOrEmpty(DocumentFilePath))
                    dlg.FileName = Path.GetFileName(DocumentFilePath);
                else
                    isSaveAs = true;

                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    string fileName;
                    try
                    {
                        fileName = dlg.FileName;
                    }
                    catch (PathTooLongException e)
                    {
                        MessageDlg.ShowWithException(this, e.Message, e);
                        return false;
                    }
                    if (SaveDocument(fileName, isSaveAs:isSaveAs))
                        return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Saves the .sky file.
        /// </summary>
        /// <param name="fileName">File name to save the .sky file to. If this is different from the current path, the document will be assigned a new GUID</param>
        /// <param name="includingCacheFile">Whether to also update the .skyd file by copying to a new path and/or removing <see cref="ChromCachedFile"/> entries which are no longer part of the document.
        /// When saving immediately before a ReScore the .skyd file should not be changed because a new one is about to be created.</param>
        /// <param name="isSaveAs">Flag indicating whether this saves the document to a new file name.</param>
        /// <returns></returns>
        public bool SaveDocument(String fileName, bool includingCacheFile = true, bool isSaveAs = false)
        {
            if (string.IsNullOrEmpty(DocumentUI.Settings.DataSettings.DocumentGuid) ||
                !Equals(DocumentFilePath, fileName))
            {
                SrmDocument docOriginal;
                SrmDocument docNew;
                do
                {
                    docOriginal = Document;
                    docNew = docOriginal.ChangeDocumentGuid();
                } while (!SetDocument(docNew, docOriginal));

                isSaveAs = true;
            }

            SrmDocument document = Document;
            // Saving again what was just saved adds nothing to the audit log. Opening is different, because reading
            // a document can change it. Background loaders change the document without making it dirty.
            bool alreadyLogged = !isSaveAs && !Dirty && document.AuditLog.AuditLogEntries.IsOpenOrSave && Equals(document, _savedDocument);
            // The open document gets these entries only once it has been saved
            var savedEntry = alreadyLogged ? null : AuditLogEntry.CreateSavedEntry(document, fileName);
            SrmDocument AddSavedEntries(SrmDocument doc)
            {
                return savedEntry == null ? doc : doc.ChangeAuditLog(doc.AuditLog.InsertEntries(_openedEntry, savedEntry));
            }
            var documentToSave = AddSavedEntries(document);
            RenamedDocumentLibrary renamedLibrary = null;

            try
            {
                using (var saver = new FileSaver(fileName))
                {
                    saver.CheckException();

                    using (var longWaitDlg = new LongWaitDlg(this))
                    {
                        longWaitDlg.Text = Resources.SkylineWindow_SaveDocument_Saving___;
                        longWaitDlg.Message = Path.GetFileName(fileName);
                        longWaitDlg.PerformWork(this, 800, progressMonitor =>
                        {
                            // If the user has chosen "Save As", and the document has a
                            // document specific spectral library, copy this library to
                            // the new name and rename the library within the document
                            // before serializing. This ensures the saved file references
                            // the library by its new name (including on each precursor's
                            // spectrum header info) so that re-opening it does not require
                            // a slow settings update. The copied library files are committed
                            // (and the open document is updated) only after the .sky file has
                            // been written successfully, so that cancelling or failing the save
                            // leaves neither the open document nor the library files changed.
                            if (!Equals(DocumentFilePath, fileName))
                            {
                                renamedLibrary = RenameDocumentLibraryAs(documentToSave, fileName);
                                if (renamedLibrary != null)
                                    documentToSave = renamedLibrary.Document;
                            }

                            documentToSave.SerializeToFile(saver.SafeName, fileName, SkylineVersion.CURRENT, progressMonitor);

                            // The .sky file was written successfully. Commit the renamed library files
                            // and then the .sky file itself.
                            renamedLibrary?.Commit();
                            saver.Commit();
                        });

                        // Sometimes this catches a cancellation that doesn't throw an OperationCanceledException.
                        if (longWaitDlg.IsCanceled)
                            return false;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception ex)
            {
                var message = TextUtil.LineSeparate(string.Format(SkylineResources.SkylineWindow_SaveDocument_Failed_writing_to__0__, fileName), ex.Message);
                MessageDlg.ShowWithException(this, message, ex);
                return false;
            }
            finally
            {
                // On success the library files were already committed above, and this disposes the
                // (already committed) savers harmlessly. On cancel or failure it deletes the copied files.
                renamedLibrary?.Dispose();
            }

            // The save succeeded. Now that the .sky file has been written, update the open document with
            // the audit log entry for the save, and to reference the renamed library. Deferring this until
            // after a successful save avoids leaving the open document pointing at a renamed library, or
            // saying that it was saved, when the save is cancelled or fails.
            if (!ReferenceEquals(documentToSave, document))
            {
                if (!SetDocument(documentToSave, document))
                {
                    // A background loader changed the document while it was being saved (rare).
                    // Reapply the audit log entries and the library rename to the current document.
                    SrmDocument docOriginal, docNew;
                    do
                    {
                        docOriginal = Document;
                        // Use the same entries as the saved document if possible, because they are what Panorama records
                        docNew = ReferenceEquals(docOriginal.AuditLog, document.AuditLog)
                            ? docOriginal.ChangeAuditLog(documentToSave.AuditLog)
                            : AddSavedEntries(docOriginal);
                        if (renamedLibrary != null)
                            docNew = ChangeDocumentLibraryName(docNew, fileName);
                    }
                    while (!SetDocument(docNew, docOriginal));
                    document = docNew;
                }
                else
                {
                    document = documentToSave;
                }
            }
            _openedEntry = null;
            _savedDocument = documentToSave;

            DocumentFilePath = fileName;
            _savedVersion = document.UserRevisionIndex;
            SavedDocumentFormat = DocumentFormat.CURRENT;
            SetActiveFile(fileName);

            // Make sure settings lists contain correct values for this document.
            document.Settings.UpdateLists(DocumentFilePath);

            try
            {
                SaveLayout(Model.Files.SkylineViewFile.GetViewFile(fileName));

                if (includingCacheFile)
                {
                    using (var longWaitDlg = new LongWaitDlg(this))
                    {
                        longWaitDlg.Text = SkylineResources.SkylineWindow_SaveDocument_Optimizing_data_file___;
                        longWaitDlg.Message = Path.GetFileName(fileName);
                        longWaitDlg.PerformWork(this, 800, () =>
                            OptimizeCache(fileName, longWaitDlg));
                    }
                }
            }

            // We allow silent failures because it is OK for the cache to remain unoptimized
            // or the layout to not be saved.  These aren't critical as long as the document
            // was saved correctly.  A programming defect still gets reported, but the document
            // is already saved, so this function continues on rather than rethrowing.
            catch (Exception x)
            {
                if (ExceptionUtil.IsProgrammingDefect(x))
                    ProgramContext.ReportException(x);
            }

            // After optimizing, so the results file is recorded as this save left it
            RecordSaveOnPanorama(documentToSave, fileName);

            // CONSIDER: it might be possible to remove the DocumentSaved event by moving DocumentFilePath into SrmSettings.
            //           DocumentSaved lets subscribers know about a new DocumentFilePath. Example: FilesTree uses this event 
            //           to start watching the file system. DocumentChange is not a viable alternative because it fires before
            //           the new path is set. We might be able to remove this event if path becomes an SrmSettings property
            //           so path changes simply are another document change. Changing this means tackling the hash code
            //           dance between setting a new guid on the .sky / .skyl files, writing files to disk, and firing events.
            DocumentSavedEvent?.Invoke(this, new DocumentSavedEventArgs(DocumentFilePath, isSaveAs));

            return true;
        }

        /// <summary>
        /// Creates the recorder for documents bound to a Panorama folder. Tests replace it to answer without a server.
        /// </summary>
        public Func<AuditLogPanoramaRecorder> AuditLogRecorderFactory { get; set; } =
            () => new AuditLogPanoramaRecorder(Settings.Default.ServerList);

        /// <summary>
        /// Sends a save of a document bound to a Panorama folder in the background, so saving never waits on the
        /// network. A save that cannot be recorded is not lost: the next save sends everything the folder lacks.
        /// </summary>
        private void RecordSaveOnPanorama(SrmDocument document, string fileName)
        {
            if (!AuditLogPanoramaRecorder.IsBound(document))
                return;

            var recorder = AuditLogRecorderFactory();
            AuditLogAnchorRequest request;
            Stream resultsFile;
            try
            {
                request = AuditLogPanoramaRecorder.CreateSaveRequest(document, fileName);
                resultsFile = AuditLogPanoramaRecorder.OpenResultsFile(fileName);
            }
            catch (Exception e)
            {
                ShowRecordSaveFailure(e);
                return;
            }
            _panoramaSaves.Enqueue(() =>
            {
                try
                {
                    using (resultsFile)
                    {
                        var recorded = recorder.RecordSave(document, resultsFile, request);
                        RunUIActionAsync(() => SetRecordedAuditLogState(document.Settings.DataSettings.DocumentGuid,
                            recorded, document.AuditLog.AuditLogEntries));
                    }
                }
                catch (Exception e)
                {
                    _recordSaveFailures.Enqueue(e);
                    RunUIActionAsync(ShowRecordSaveFailures);
                }
            });
        }

        private readonly AuditLogSaveQueue _panoramaSaves = new AuditLogSaveQueue();
        private readonly ConcurrentQueue<Exception> _recordSaveFailures = new ConcurrentQueue<Exception>();

        /// <summary>
        /// Waits until every save has been sent to Panorama, because closing Skyline ends its process. The user can
        /// cancel, and then the next save of the document sends what is missing.
        /// </summary>
        public void WaitForSavesOnPanorama()
        {
            if (!_panoramaSaves.IsEmpty)
            {
                using var longWaitDlg = new LongWaitDlg(this);
                longWaitDlg.Text = ProgramContext.Name;
                longWaitDlg.Message = AuditLogStrings.SkylineWindow_WaitForSavesOnPanorama_Recording_the_saved_document_on_Panorama__If_you_cancel__Skyline_will_send_it_the_next_time_this_document_is_saved_;
                longWaitDlg.PerformWork(this, 800, broker => _panoramaSaves.Wait(broker.CancellationToken));
            }
            ShowRecordSaveFailures();
        }

        private void ShowRecordSaveFailures()
        {
            while (_recordSaveFailures.TryDequeue(out var failure))
                ShowRecordSaveFailure(failure);
        }

        // The latest state recorded on Panorama for the document with _recordedAuditLogGuid, and the audit log the
        // document had when it was exactly that state (null when it was not), so that any later change shows
        private RecordedAuditLogState _recordedAuditLogState;
        private string _recordedAuditLogGuid;
        private AuditLogEntry _recordedAuditLogEntries;

        /// <summary>
        /// Raised on the UI thread when Skyline learns of a newer recorded state or signatures on Panorama.
        /// </summary>
        public event EventHandler AuditLogSignatureStatusChanged;

        /// <summary>
        /// The electronic signatures on the latest signed state of the document recorded on Panorama, as Skyline last
        /// learned them when the document was opened or saved, or null when none are known.
        /// </summary>
        public AuditLogSignatureStatus AuditLogSignatureStatus
        {
            get
            {
                var document = DocumentUI;
                if (!AuditLogPanoramaRecorder.IsBound(document) || !Equals(document.Settings.DataSettings.DocumentGuid, _recordedAuditLogGuid))
                    return null;
                return AuditLogSignatureStatus.FromRecordedState(_recordedAuditLogState,
                    ReferenceEquals(document.AuditLog.AuditLogEntries, _recordedAuditLogEntries));
            }
        }

        /// <param name="documentGuid">The document the state was recorded for</param>
        /// <param name="recorded">The latest state recorded, or null when none is</param>
        /// <param name="recordedEntries">The audit log of the document when it is exactly the recorded state, or null</param>
        private void SetRecordedAuditLogState(string documentGuid, RecordedAuditLogState recorded, AuditLogEntry recordedEntries)
        {
            // An answer about a document which is no longer open
            if (!Equals(documentGuid, DocumentUI.Settings.DataSettings.DocumentGuid))
                return;
            // A slower answer about an earlier save
            if (Equals(documentGuid, _recordedAuditLogGuid) && recorded != null && recorded.AnchorId < _recordedAuditLogState?.AnchorId)
                return;
            _recordedAuditLogGuid = documentGuid;
            _recordedAuditLogState = recorded;
            _recordedAuditLogEntries = recordedEntries;
            AuditLogSignatureStatusChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Reads the signatures recorded on Panorama again, in the background, to show ones made since the document
        /// was opened or saved.
        /// </summary>
        public void RefreshAuditLogSignatureStatus()
        {
            var document = DocumentUI;
            if (!AuditLogPanoramaRecorder.IsBound(document))
                return;
            var recorder = AuditLogRecorderFactory();
            var documentPath = DocumentFilePath;
            // When the check on opening failed, nothing has said yet whether the document is the recorded state
            bool needCheck = !Equals(document.Settings.DataSettings.DocumentGuid, _recordedAuditLogGuid);
            ActionUtil.RunAsync(() =>
            {
                RecordedAuditLogState recorded;
                bool isRecordedState;
                try
                {
                    recorded = recorder.GetRecordedState(document);
                    isRecordedState = needCheck && AuditLogRecordStatus.verified ==
                        AuditLogPanoramaRecorder.CheckDocument(document, documentPath, recorded);
                }
                catch (Exception e)
                {
                    if (ExceptionUtil.IsProgrammingDefect(e))
                        throw;
                    return; // Opening and saving report an unreachable server; the status shown stays as it was
                }
                RunUIActionAsync(() =>
                {
                    var documentGuid = document.Settings.DataSettings.DocumentGuid;
                    // The document is still the recorded state only if nothing new was recorded since
                    bool sameState = recorded != null && Equals(documentGuid, _recordedAuditLogGuid) &&
                                     recorded.AnchorId == _recordedAuditLogState?.AnchorId;
                    SetRecordedAuditLogState(documentGuid, recorded, sameState ? _recordedAuditLogEntries :
                        isRecordedState ? document.AuditLog.AuditLogEntries : null);
                });
            }, @"Read audit log signatures on Panorama");
        }

        private void ShowRecordSaveFailure(Exception e)
        {
            if (ExceptionUtil.IsProgrammingDefect(e))
            {
                ProgramContext.ReportException(e);
                return;
            }
            MessageDlg.ShowWithException(this, TextUtil.LineSeparate(e.Message,
                AuditLogStrings.SkylineWindow_RecordSaveOnPanorama_Skyline_will_send_it_again_the_next_time_this_document_is_saved_), e);
        }

        private void OptimizeCache(string fileName, ILongWaitBroker progress)
        {
            // Optimize the results cache to get rid of any unnecessary
            // chromatogram data.
            var settings = Document.Settings;
            if (settings.HasResults)
            {
                var results = settings.MeasuredResults;
                if (results.IsLoaded)
                {
                    var resultsNew = results.OptimizeCache(fileName, _chromatogramManager.StreamManager, progress);
                    if (!ReferenceEquals(resultsNew, results))
                    {
                        SrmDocument docNew, docCurrent;
                        do
                        {
                            docCurrent = Document;
                            docNew = docCurrent.ChangeMeasuredResults(resultsNew);
                        }
                        while (!SetDocument(docNew, docCurrent));
                    }
                }
            }
            else
            {
                string cachePath = ChromatogramCache.FinalPathForName(DocumentFilePath, null);
                FileEx.SafeDelete(cachePath, true);
            }
        }

        /// <summary>
        /// If the document has a document-specific spectral library and this is a "Save As" to a new
        /// name, copies the library files to the new name and returns a <see cref="RenamedDocumentLibrary"/>
        /// holding the copied (not yet committed) files together with the document renamed to reference
        /// the library by its new name. Returns null when there is no library to rename.
        /// The caller must <see cref="RenamedDocumentLibrary.Commit"/> the returned object only after the
        /// .sky file has been written successfully; disposing it without committing deletes the copied
        /// files, so cancelling or failing the save leaves the library files unchanged.
        /// </summary>
        private RenamedDocumentLibrary RenameDocumentLibraryAs(SrmDocument document, string newDocFilePath)
        {
            var libraries = document.Settings.PeptideSettings.Libraries;
            if (!libraries.HasDocumentLibrary)
                return null;

            // Copy from the file the document library spec names. For a document opened from disk
            // this is the library beside the current .sky file, but a document built in memory may
            // hold a document library written somewhere else.
            string oldDocLibFile = libraries.LibrarySpecs.FirstOrDefault(spec => spec != null && spec.IsDocumentLibrary)?.FilePath;
            string oldRedundantDocLibFile = BiblioSpecLiteSpec.GetRedundantName(oldDocLibFile);
            string newDocLibFile = BiblioSpecLiteSpec.GetLibraryFileName(newDocFilePath);
            // If the files for the library do not exist on disk, or the library is already
            // at the new name, there is nothing to copy.
            if (!File.Exists(oldDocLibFile) ||
                string.Equals(Path.GetFullPath(oldDocLibFile), Path.GetFullPath(newDocLibFile), StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var fileSavers = new List<FileSaver>();
            try
            {
                var saverLib = new FileSaver(newDocLibFile);
                fileSavers.Add(saverLib);
                saverLib.CopyFile(oldDocLibFile);
                if (File.Exists(oldRedundantDocLibFile))
                {
                    var saverRedundant = new FileSaver(BiblioSpecLiteSpec.GetRedundantName(newDocFilePath));
                    fileSavers.Add(saverRedundant);
                    saverRedundant.CopyFile(oldRedundantDocLibFile);
                }
            }
            catch
            {
                foreach (var fileSaver in fileSavers)
                    fileSaver.Dispose();
                throw;
            }

            // Rename the document library settings to point to the new library, and rename the library
            // on each precursor's spectrum header info to match. The document is not applied to the open
            // window here; the caller does that only after the .sky file has been written successfully.
            return new RenamedDocumentLibrary(ChangeDocumentLibraryName(document, newDocFilePath), fileSavers);
        }

        /// <summary>
        /// Holds the copied but not yet committed document-specific spectral library files produced for a
        /// "Save As", together with the document whose library settings and precursor spectrum header info
        /// have been renamed to match the new file name. <see cref="Commit"/> renames the copied files into
        /// place and must be called only after the .sky file has been written successfully. Disposing without
        /// committing deletes the copied files.
        /// </summary>
        private class RenamedDocumentLibrary : IDisposable
        {
            private readonly List<FileSaver> _fileSavers;

            public RenamedDocumentLibrary(SrmDocument document, IEnumerable<FileSaver> fileSavers)
            {
                Document = document;
                _fileSavers = fileSavers.ToList();
            }

            /// <summary>
            /// The document renamed to reference the copied library by its new name.
            /// </summary>
            public SrmDocument Document { get; }

            public void Commit()
            {
                foreach (var fileSaver in _fileSavers)
                    fileSaver.Commit();
            }

            public void Dispose()
            {
                foreach (var fileSaver in _fileSavers)
                    fileSaver.Dispose();
            }
        }

        /// <summary>
        /// Returns a copy of <paramref name="document"/> whose document-specific spectral library
        /// has been renamed for the new document path. Both the library settings and the library
        /// name stored on each precursor's spectrum header info are updated, so that the saved
        /// document is self-consistent and does not require a slow settings update when re-opened.
        /// </summary>
        private static SrmDocument ChangeDocumentLibraryName(SrmDocument document, string newDocFilePath)
        {
            var oldName = document.Settings.PeptideSettings.Libraries.LibrarySpecs
                .FirstOrDefault(spec => spec != null && spec.IsDocumentLibrary)?.Name;
            var newName = BiblioSpecLiteSpec.GetDocumentLibrarySpec(newDocFilePath).Name;
            var docNew = document.ChangeSettingsNoDiff(document.Settings.ChangeDocumentLibraryPath(newDocFilePath));
            if (oldName == null || Equals(oldName, newName))
                return docNew;

            return (SrmDocument) docNew.ChangeAll(node =>
            {
                if (node is TransitionGroupDocNode nodeGroup && nodeGroup.LibInfo != null &&
                    Equals(nodeGroup.LibInfo.LibraryName, oldName))
                {
                    return nodeGroup.ChangeLibInfo(nodeGroup.LibInfo.ChangeLibraryName(newName));
                }
                return node;
            }, (int) SrmDocument.Level.TransitionGroups);
        }

        private void SaveLayout(string viewFilePath)
        {
            using (var saverUser = new FileSaver(viewFilePath))
            {
                // Pass the parent: without it CanSave swallows read-only and access-denied and
                // returns false, so Export Window Layout would write nothing and say nothing.
                if (saverUser.CanSave(this))
                {
                    dockPanel.SaveAsXml(saverUser.SafeName, new UTF8Encoding(false)); // UTF-8 without BOM
                    // Store floating-window sizes in 96-DPI logical units so the .view
                    // file is portable across display scale factors (issue #4599).
                    DpiUtil.NormalizeDockLayoutFile(this, saverUser.SafeName);
                    saverUser.Commit();
                }
            }
        }

        public static string FILTER_VIEW
        {
            get { return TextUtil.FileDialogFilter(SkylineResources.SkylineWindow_FILTER_SKY_VIEW_Window_Layout_Files, Model.Files.SkylineViewFile.EXT_VIEW); }
        }

        /// <summary>
        /// Where the layout dialogs start: beside the document, since that is where its ".sky.view"
        /// belongs and what the Export dialog names the file after. Only falls back to
        /// <see cref="Settings.ActiveDirectory"/> for an unsaved document - that setting is the last
        /// folder ANY file operation used, including unrelated ones like picking an iRT database, so
        /// on its own it can put a file named after this document somewhere else entirely.
        /// Share Document starts from the document folder for the same reason.
        /// </summary>
        private string GetLayoutDirectory()
        {
            return !string.IsNullOrEmpty(DocumentFilePath)
                ? Path.GetDirectoryName(DocumentFilePath)
                : Settings.Default.ActiveDirectory;
        }

        private void exportLayoutMenuItem_Click(object sender, EventArgs e)
        {
            ShowExportLayoutDlg();
        }

        public void ShowExportLayoutDlg()
        {
            using (var dlg = new SaveFileDialog())
            {
                dlg.Title = SkylineResources.SkylineWindow_ShowExportLayoutDlg_Export_Window_Layout;
                dlg.Filter = FILTER_VIEW;
                dlg.InitialDirectory = GetLayoutDirectory();
                dlg.DefaultExt = Model.Files.SkylineViewFile.EXT_VIEW;
                if (!string.IsNullOrEmpty(DocumentFilePath))
                    dlg.FileName = Path.GetFileName(Model.Files.SkylineViewFile.GetViewFile(DocumentFilePath));
                if (dlg.ShowDialog(this) != DialogResult.OK)
                    return;
                ExportLayout(dlg.FileName);
            }
        }


        public void ExportLayout(string viewFilePath)
        {
            try
            {
                SaveLayout(viewFilePath);
            }
            catch (Exception x)
            {
                MessageDlg.ShowWithException(this,
                    string.Format(SkylineResources.SkylineWindow_ExportLayout_Failure_attempting_to_save_the_window_layout_file__0__, viewFilePath), x);
            }
        }

        private void importLayoutMenuItem_Click(object sender, EventArgs e)
        {
            ShowImportLayoutDlg();
        }

        public void ShowImportLayoutDlg()
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = SkylineResources.SkylineWindow_ShowImportLayoutDlg_Import_Window_Layout;
                dlg.Filter = FILTER_VIEW;
                dlg.InitialDirectory = GetLayoutDirectory();
                if (dlg.ShowDialog(this) != DialogResult.OK)
                    return;
                ImportLayout(dlg.FileName);
            }
        }

        public void ImportLayout(string viewFilePath)
        {
            Stream previousLayout = null;
            try
            {
                using var stream = File.OpenRead(viewFilePath);
                try
                {
                    MemoryStream memoryStream = new MemoryStream();
                    // Remember the current layout in case something goes wrong.
                    dockPanel.SaveAsXml(memoryStream, new UTF8Encoding(false), true); // UTF-8 without BOM
                    memoryStream.Position = 0;
                    // SaveAsXml writes device pixels; LoadLayout expects the logical units
                    // of a saved .view file, so normalize the backup the same way (issue #4599)
                    previousLayout = DpiUtil.NormalizeDockLayoutStream(this, memoryStream);
                }
                catch
                {
                    // Failed to save the current layout (maybe too big). Continue without a backup.
                }
                LoadLayout(stream);
            }
            catch (Exception x)
            {
                if (previousLayout != null)
                {
                    try
                    {
                        LoadLayout(previousLayout);
                    }
                    catch (Exception restoreException)
                    {
                        x = new AggregateException(x, restoreException);
                    }
                }
                MessageDlg.ShowWithException(this,
                    string.Format(SkylineResources.SkylineWindow_UpdateGraphUI_Failure_attempting_to_load_the_window_layout_file__0__, viewFilePath), x);
            }
            EnsureApplicableForms();
        }

        private void SetActiveFile(string path)
        {
            if (!string.IsNullOrEmpty(path))
            {
                // Remember the active directory.
                Settings.Default.ActiveDirectory = Path.GetDirectoryName(path);

                // Store the path in the MRU.
                List<string> mruList = Settings.Default.MruList;
                if (mruList.Count == 0 || !Equals(path, mruList[0]))
                {
                    mruList.Remove(path);
                    mruList.Insert(0, path);
                    int len = Settings.Default.MruMemoryLength;
                    if (mruList.Count > len)
                        mruList.RemoveRange(len, mruList.Count - len);
                }
            }

            UpdateTitle();
        }

        private void shareDocumentMenuItem_Click(object sender, EventArgs e)
        {
            ShareDocument();
        }

        public void ShareDocument()
        {
            ShareDocument(null);
        }

        public void ShareDocument(string skyZipFileName)
        {
            var document = DocumentUI;
            if (!document.IsLoaded)
            {
                try
                {
                    // Get the description of what is not loaded into the "More Info" section of the message box
                    // This is helpful for diagnosis, but not yet presented in a form intended for the user
                    throw new IOException(TextUtil.LineSeparate(document.NonLoadedStateDescriptions));
                }
                catch (Exception e)
                {
                    MessageDlg.ShowWithException(this, SkylineResources.SkylineWindow_shareDocumentMenuItem_Click_The_document_must_be_fully_loaded_before_it_can_be_shared, e);
                }
                return;
            }

            if (!CheckSaveDocument())
            {
                return;
            }
            document = DocumentUI;
            string fileName = DocumentFilePath;
            ShareType shareType;
            DocumentFormat? fileFormatOnDisk = GetFileFormatOnDisk();
            using (var dlgType = new ShareTypeDlg(document, fileName, fileFormatOnDisk))
            {
                if (dlgType.ShowDialog(this) == DialogResult.Cancel)
                    return;
                shareType = dlgType.ShareType;
            }

            skyZipFileName ??= GetShareFileName();
            if (skyZipFileName != null)
                ShareDocument(skyZipFileName, shareType);
        }

        /// <summary>
        /// Gets a share file path from the users.
        /// This cannot be tested because it uses a CommonDialog form.
        /// </summary>
        private string GetShareFileName()
        {
            using var dlg = new SaveFileDialog();
            dlg.Title = SkylineResources.SkylineWindow_shareDocumentMenuItem_Click_Share_Document;
            dlg.OverwritePrompt = true;
            dlg.DefaultExt = SrmDocumentSharing.EXT_SKY_ZIP;
            dlg.SupportMultiDottedExtensions = true;
            dlg.Filter = TextUtil.FileDialogFilterAll(
                SkylineResources.SkylineWindow_shareDocumentMenuItem_Click_Skyline_Shared_Documents,
                SrmDocumentSharing.EXT);
            string fileName = DocumentFilePath;
            if (fileName != null)
            {
                dlg.InitialDirectory = Path.GetDirectoryName(fileName);
                dlg.FileName = Path.GetFileNameWithoutExtension(fileName) + SrmDocumentSharing.EXT_SKY_ZIP;
            }

            return dlg.ShowDialog(this) == DialogResult.OK ? dlg.FileName : null;
        }

        private DocumentFormat? GetFileFormatOnDisk()
        {
            return !Dirty && null != DocumentFilePath ? SavedDocumentFormat : null;
        }

        public bool ShareDocument(string fileDest, ShareType shareType, bool useFileSaver = true, int zipFileMaxSegmentSize = 0)
        {
            try
            {
                bool success;
                using (var longWaitDlg = new LongWaitDlg())
                {
                    longWaitDlg.Text = SkylineResources.SkylineWindow_ShareDocument_Compressing_Files;
                    var sharing = new SrmDocumentSharing(DocumentUI, DocumentFilePath, fileDest, shareType, useFileSaver, zipFileMaxSegmentSize);
                    if (shareType.MustSaveNewDocument)
                    {
                        var tempDocumentPath = Path.Combine(sharing.EnsureTempDir().DirPath,
                            sharing.GetDocumentFileName());
                        sharing.ViewFilePath = Model.Files.SkylineViewFile.GetViewFile(tempDocumentPath);
                        SaveLayout(sharing.ViewFilePath);
                    }
                    else if (DocumentFilePath != null)
                    {
                        string viewFilePath = Model.Files.SkylineViewFile.GetViewFile(DocumentFilePath);
                        if (File.Exists(viewFilePath))
                        {
                            sharing.ViewFilePath = viewFilePath;
                        }
                    }

                    var status = longWaitDlg.PerformWork(this, 1000, sharing.Share);
                    success = !status.IsCanceled;
                }
                return success;
            }
            catch (Exception x)
            {
                var message = TextUtil.LineSeparate(string.Format(SkylineResources.SkylineWindow_ShareDocument_Failed_attempting_to_create_sharing_file__0__, fileDest),
                                                    x.Message); 
                MessageDlg.ShowWithException(this, message, x);
            }
            return false;
        }

        private void exportTransitionListMenuItem_Click(object sender, EventArgs e)
        {
            ShowExportMethodDialog(ExportFileType.List);
        }

        private void exportIsolationListMenuItem_Click(object sender, EventArgs e)
        {
            var isolationScheme = DocumentUI.Settings.TransitionSettings.FullScan.IsolationScheme;
            if (Document.MoleculeCount == 0 && (isolationScheme == null || isolationScheme.FromResults))
            {
                MessageDlg.Show(this,
                    Resources.SkylineWindow_exportIsolationListMenuItem_Click_There_is_no_isolation_list_data_to_export);
                return;
            }
            ShowExportMethodDialog(ExportFileType.IsolationList);
        }

        private void exportMethodMenuItem_Click(object sender, EventArgs e)
        {
            ShowExportMethodDialog(ExportFileType.Method);
        }

        public DialogResult ShowExportMethodDialog(ExportFileType fileType)
        {
            using (ExportMethodDlg dlg = new ExportMethodDlg(DocumentUI, fileType))
            {
                return dlg.ShowDialog(this);
            }
        }

        private void exportSpectralLibraryMenuItem_Click(object sender, EventArgs e)
        {
            ShowExportSpectralLibraryDialog();
        }

        public void ShowExportSpectralLibraryDialog()
        {
            if (Document.MoleculeTransitionGroupCount == 0)
            {
                MessageDlg.Show(this, Resources.SkylineWindow_ShowExportSpectralLibraryDialog_The_document_must_contain_at_least_one_peptide_precursor_to_export_a_spectral_library_);
                return;
            }
            else if (!Document.Settings.HasResults)
            {
                MessageDlg.Show(this, Resources.SkylineWindow_ShowExportSpectralLibraryDialog_The_document_must_contain_results_to_export_a_spectral_library_);
                return;
            }

            using (var dlg = new SaveFileDialog())
            {
                dlg.Title = SkylineResources.SkylineWindow_ShowExportSpectralLibraryDialog_Export_Spectral_Library;
                dlg.OverwritePrompt = true;
                dlg.DefaultExt = BiblioSpecLiteSpec.EXT;
                dlg.Filter = TextUtil.FileDialogFiltersAll(BiblioSpecLiteSpec.FILTER_BLIB);
                if (!string.IsNullOrEmpty(DocumentFilePath))
                    dlg.InitialDirectory = Path.GetDirectoryName(DocumentFilePath);

                if (dlg.ShowDialog(this) == DialogResult.Cancel)
                    return;

                try
                {
                    using (var longWaitDlg = new LongWaitDlg())
                    {
                        longWaitDlg.Text = SkylineResources.SkylineWindow_ShowExportSpectralLibraryDialog_Export_Spectral_Library;
                        longWaitDlg.Message = string.Format(SkylineResources.SkylineWindow_ShowExportSpectralLibraryDialog_Exporting_spectral_library__0____, Path.GetFileName(dlg.FileName));
                        longWaitDlg.PerformWork(this, 800, monitor =>
                            new SpectralLibraryExporter(Document, DocumentFilePath).ExportSpectralLibrary(dlg.FileName, monitor));
                    }
                }
                catch (Exception x)
                {
                    MessageDlg.ShowWithException(this, TextUtil.LineSeparate(string.Format(
                        SkylineResources.SkylineWindow_ShowExportSpectralLibraryDialog_Failed_exporting_spectral_library_to__0__, dlg.FileName), x.Message), x);
                }
            }
        }


        private void exportReportMenuItem_Click(object sender, EventArgs e)
        {
            ShowExportReportDialog();
        }

        public void ShowExportReportDialog()
        {
            using (var dlg = new ExportLiveReportDlg(this))
            {
                dlg.ShowDialog(this);
            }
        }

        private void espFeaturesMenuItem_Click(object sender, EventArgs e)
        {
            ShowExportEspFeaturesDialog();
        }

        public void ShowExportEspFeaturesDialog()
        {
            if (DocumentUI.MoleculeCount == 0)
            {
                MessageDlg.Show(this, SkylineResources.SkylineWindow_ShowExportEspFeaturesDialog_The_document_must_contain_targets_for_which_to_export_features_);
                return;
            }

            using (var dlg = new SaveFileDialog())
            {
                dlg.Title = SkylineResources.SkylineWindow_ShowExportEspFeaturesDialog_Export_ESP_Features;
                dlg.OverwritePrompt = true;
                dlg.DefaultExt = EspFeatureCalc.EXT;
                dlg.Filter = TextUtil.FileDialogFilterAll(SkylineResources.SkylineWindow_ShowExportEspFeaturesDialog_ESP_Feature_Files,EspFeatureCalc.EXT);
                if (!string.IsNullOrEmpty(DocumentFilePath))
                {
                    dlg.InitialDirectory = Path.GetDirectoryName(DocumentFilePath);
                    dlg.FileName = Path.GetFileNameWithoutExtension(DocumentFilePath) + EspFeatureCalc.EXT;
                }
                if (dlg.ShowDialog(this) == DialogResult.Cancel)
                    return;

                try
                {
                    EspFeatureCalc.WriteFeatures(dlg.FileName,
                        DocumentUI.Molecules.Select(nodePep => nodePep.Peptide.Target), LocalizationHelper.CurrentCulture);
                }
                catch (IOException x)
                {
                    var message = TextUtil.LineSeparate(string.Format(SkylineResources.SkylineWindow_ShowExportEspFeaturesDialog_Failed_attempting_to_save_ESP_features_to__0__, dlg.FileName),
                                    x.Message);
                    MessageDlg.ShowWithException(this, message, x);
                }
            }
        }


        private void chromatogramsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ShowChromatogramFeaturesDialog();
        }

        public void ShowChromatogramFeaturesDialog()
        {
            if (!DocumentUI.Settings.HasResults)
            {
                MessageDlg.Show(this, Resources.SkylineWindow_ShowChromatogramFeaturesDialog_The_document_must_have_imported_results_);
                return;
            }
            if (DocumentUI.MoleculeCount == 0)
            {
                MessageDlg.Show(this, Resources.SkylineWindow_ShowChromatogramFeaturesDialog_The_document_must_have_targets_for_which_to_export_chromatograms_);
                return;
            }

            using (var dlg = new ExportChromatogramDlg(DocumentUI, DocumentFilePath))
            {
                dlg.ShowDialog(this);
            }
        }

        public void ShowReintegrateDialog()
        {
            RefineMenu.ShowReintegrateDialog();
        }

        private void mProphetFeaturesMenuItem_Click(object sender, EventArgs e)
        {
            ShowMProphetFeaturesDialog();
        }

        public void ShowMProphetFeaturesDialog()
        {
            if (!DocumentUI.Settings.HasResults)
            {
                MessageDlg.Show(this, SkylineResources.SkylineWindow_ShowMProphetFeaturesDialog_The_document_must_have_imported_results_);
                return;
            }
            if (DocumentUI.MoleculeCount == 0)
            {
                MessageDlg.Show(this, SkylineResources.SkylineWindow_ShowMProphetFeaturesDialog_The_document_must_contain_targets_for_which_to_export_features_);
                return;
            }

            using (var dlg = new MProphetFeaturesDlg(DocumentUI, DocumentFilePath))
            {
                dlg.ShowDialog(this);
            }
        }

        
        private void peakBoundariesToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (!DocumentUI.Settings.HasResults)
            {
                MessageDlg.Show(this, Resources.SkylineWindow_ShowChromatogramFeaturesDialog_The_document_must_have_imported_results_);
                return;
            }
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = SkylineResources.SkylineWindow_ImportPeakBoundaries_Import_PeakBoundaries;
                dlg.CheckPathExists = true;
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    ImportPeakBoundariesFile(dlg.FileName);
                }
            }
        }

        public void ImportPeakBoundariesFile(string peakBoundariesFile)
        {
            try
            {
                long lineCount = Helpers.CountLinesInFile(peakBoundariesFile);
                ImportPeakBoundaries(peakBoundariesFile, lineCount, SkylineResources.SkylineWindow_ImportPeakBoundaries_Import_PeakBoundaries);
            }
            catch (Exception x)
            {
                // Specify that we want a MessageDlg that ignores UI mode
                MessageDlg.ShowWithException(this, TextUtil.LineSeparate(
                    string.Format(SkylineResources.SkylineWindow_ImportPeakBoundariesFile_Failed_reading_the_file__0__,
                        peakBoundariesFile), x.Message), x, true); // "true" here means that we want to ignore the UI mode in the context of the MessageDlg
            }
        }

        private void ImportPeakBoundaries(string fileName, long lineCount, string description)
        {
            var docCurrent = DocumentUI;
            ModifiedDocument modifiedDocument = null;

            var peakBoundaryImporter = new PeakBoundaryImporter(docCurrent);
            using (var longWaitDlg = new LongWaitDlg(this))
            {
                longWaitDlg.Text = description;
                longWaitDlg.PerformWork(this, 1000, longWaitBroker =>
                    modifiedDocument =
                        peakBoundaryImporter.ModifyDocument(ModeUI, fileName, longWaitBroker, lineCount));

                if (longWaitDlg.IsCanceled)
                    return;
                if (longWaitDlg.IsDocumentChanged(docCurrent))
                {
                    MessageDlg.Show(this, SkylineResources.SkylineWindow_ImportPeakBoundaries_Unexpected_document_change_during_operation);
                    return;
                }
                // Show unrecognized peptide/file/charge warnings even when the
                // document was not changed, so the user knows why nothing happened
                if (!peakBoundaryImporter.UnrecognizedPeptidesCancel(this))
                    return;
                if (modifiedDocument == null)
                    return;
            }

            ModifyDocument(description, DocumentModifier.FromResult(docCurrent, modifiedDocument));
        }

        private void importFASTAMenuItem_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = Resources.SkylineWindow_ImportFastaFile_Import_FASTA;
                dlg.InitialDirectory = Settings.Default.FastaDirectory;
                dlg.CheckPathExists = true; // FASTA files often have no extension as well as .fasta and others
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    Settings.Default.FastaDirectory = Path.GetDirectoryName(dlg.FileName);
                    ImportFastaFile(dlg.FileName);
                }
            }
        }

        public void ImportFastaFile(string fastaFile)
        {
            try
            {
                long lineCount = Helpers.CountLinesInFile(fastaFile);
                bool peptideList = IsPeptideList(fastaFile);
                using (var readerFasta = new StreamReader(fastaFile))
                {
                    ImportFasta(readerFasta, lineCount, peptideList, Resources.SkylineWindow_ImportFastaFile_Import_FASTA, new ImportFastaInfo(true, fastaFile));
                }
            }
            catch (Exception x)
            {
                MessageDlg.ShowWithException(this, string.Format(Resources.SkylineWindow_ImportFastaFile_Failed_reading_the_file__0__1__,
                                                    fastaFile, x.Message), x);
            }
        }

        private bool IsPeptideList(string fastaFile)
        {
            using var reader = new StreamReader(fastaFile);
            var line = reader.ReadLine();
            return line != null && line.StartsWith(PeptideGroupBuilder.PEPTIDE_LIST_PREFIX);
        }

        public class ImportFastaInfo
        {
            public ImportFastaInfo(bool file, string text)
            {
                File = file;
                Text = text;
            }

            public bool File { get; private set; }
            public string Text { get; private set;}
        }

        public void ImportFasta(TextReader reader, long lineCount, bool peptideList, string description,
            ImportFastaInfo importInfo, bool? keepEmptyProteins = null)
        {
            SrmTreeNode nodePaste = SequenceTree.SelectedNode as SrmTreeNode;
            IdentityPath selectPath = null;
            var to = nodePaste != null ? nodePaste.Path : null;
            
            var docCurrent = DocumentUI;

            ModificationMatcher matcher = null;
            if (peptideList)
            {
                matcher = new ModificationMatcher();
                var sequences = new List<string>();
                var lines = new List<string>();
                string line;
                var header = reader.ReadLine(); // Read past header
                lines.Add(header);
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.StartsWith(PeptideGroupBuilder.PEPTIDE_LIST_PREFIX))
                    {
                        lines.Add(line);
                        continue;
                    }
                    string sequence = FastaSequence.NormalizeNTerminalMod(line.Trim());
                    lines.Add(sequence);

                    sequence = Transition.StripChargeIndicators(sequence, TransitionGroup.MIN_PRECURSOR_CHARGE, TransitionGroup.MAX_PRECURSOR_CHARGE, true);
                    sequences.Add(sequence);
                }

                try
                {
                    matcher.CreateMatches(docCurrent.Settings, sequences, Settings.Default.StaticModList, Settings.Default.HeavyModList);
                    var strNameMatches = matcher.FoundMatches;
                    if (!string.IsNullOrEmpty(strNameMatches))
                    {
                        var message = TextUtil.LineSeparate(
                            SkylineResources.SkylineWindow_ImportFasta_Would_you_like_to_use_the_Unimod_definitions_for_the_following_modifications,
                            string.Empty, strNameMatches);
                        if (DialogResult.Cancel == MultiButtonMsgDlg.Show(
                                this,
                                message, SkylineResources.SkylineWindow_ImportFasta_OK))
                        {
                            return;
                        }
                    }
                }
                catch(FormatException x)
                {
                    MessageDlg.ShowException(this, x);
                    return;
                }
                reader = new StringListReader(lines);
            }

            SrmDocument docNew = null;
            int emptyPeptideGroups = 0;
            using (var longWaitDlg = new LongWaitDlg(this))
            {
                longWaitDlg.Text = description;
                longWaitDlg.PerformWork(this, 1000, longWaitBroker =>
                    docNew = docCurrent.ImportFasta(reader, longWaitBroker, lineCount, matcher, to, out selectPath, out _, out emptyPeptideGroups));

                if (docNew == null)
                    return;

                if (!ReferenceEquals(Document, docCurrent))
                {
                    MessageDlg.ShowWithException(this, Resources.SkylineWindow_ImportFasta_Unexpected_document_change_during_operation, new DocumentChangedException(Document, docCurrent));
                    return;
                }
            }

            var entryCreatorList = new AuditLogEntryCreatorList();
            // If importing the FASTA produced any childless proteins
            if (keepEmptyProteins.HasValue)
            {
                // Caller pre-specified the answer - skip the dialog
                if (!keepEmptyProteins.Value && emptyPeptideGroups > 0)
                    docNew = ImportPeptideSearch.RemoveProteinsByPeptideCount(docNew, 1);
            }
            else
            {
                docNew = ImportFastaHelper.HandleEmptyPeptideGroups(this, emptyPeptideGroups, docNew, entryCreatorList);
            }
            if (docNew == null || Equals(docCurrent, docNew))
                return;

            selectPath = null;
            using (var enumGroupsCurrent = docCurrent.MoleculeGroups.GetEnumerator())
            {
                // ReSharper disable once PossibleNullReferenceException
                foreach (PeptideGroupDocNode nodePepGroup in docNew.MoleculeGroups)
                {
                    if (enumGroupsCurrent.MoveNext() &&
                        !ReferenceEquals(nodePepGroup, enumGroupsCurrent.Current))
                    {
                        selectPath = new IdentityPath(nodePepGroup.Id);
                        break;
                    }
                }
            }

            ModifyDocument(description, doc =>
            {
                if (!ReferenceEquals(doc, docCurrent))
                    throw new InvalidDataException(
                        Resources.SkylineWindow_ImportFasta_Unexpected_document_change_during_operation,
                        new DocumentChangedException(doc, docCurrent));
                if (matcher != null)
                {
                    var pepModsNew = matcher.GetDocModifications(docNew);
                    // ReSharper disable PossibleNullReferenceException
                    docNew = docNew.ChangeSettings(docNew.Settings.ChangePeptideModifications(mods => pepModsNew));
                    docNew.Settings.UpdateDefaultModifications(false);
                    // ReSharper restore PossibleNullReferenceException
                }

                return docNew;
            }, docPair =>
            {
                if (importInfo == null)
                    return null;

                MessageInfo info;
                string extraInfo = null;
                if (importInfo.File)
                {
                    info = new MessageInfo(MessageType.imported_fasta, docPair.NewDocumentType, AuditLogPath.Create(importInfo.Text));
                }
                else
                {
                    info = new MessageInfo(peptideList
                        ? MessageType.imported_peptide_list
                        : MessageType.imported_fasta_paste, 
                        docPair.NewDocumentType);
                    extraInfo = importInfo.Text;
                }

                return AuditLogEntry.CreateSingleMessageEntry(info, extraInfo)
                    .Merge(docPair, entryCreatorList);
            });

            if (selectPath != null)
                SequenceTree.SelectedPath = selectPath;
        }

        /// <summary>
        /// More diagnostic information to try to catch cause of failing tests
        /// </summary>
        public class DocumentChangedException : Exception
        {
            public DocumentChangedException(SrmDocument docNow, SrmDocument docOriginal)
                : base(GetMessage(docNow, docOriginal))
            {
            }

            private static string GetMessage(SrmDocument docNow, SrmDocument docOriginal)
            {
                // ReSharper disable LocalizableElement
                return TextUtil.LineSeparate(string.Format("DocRevision: before = {0}, after = {1}", docOriginal.RevisionIndex, docNow.RevisionIndex),
                    "Loaded before:", TextUtil.LineSeparate(docOriginal.NonLoadedStateDescriptionsFull),
                    "Loaded after:", TextUtil.LineSeparate(docNow.NonLoadedStateDescriptionsFull));
                // ReSharper restore LocalizableElement
            }
        }

        public void InsertSmallMoleculeTransitionList(string csvText, string description, List<string> columnPositions = null)
        {
            IdentityPath selectPath = null;
            Exception modifyingDocumentException = null;
            var transitionCount = 0;
            ModifyDocument(description, doc =>
            {
                try
                {
                    SrmDocument docNew = null;
                    selectPath = null;
                    using (var longWaitDlg = new LongWaitDlg(this))
                    {
                        longWaitDlg.Text = description;
                        var smallMoleculeTransitionListReader = new SmallMoleculeTransitionListCSVReader(MassListInputs.ReadLinesFromText(csvText), columnPositions);
                        if (smallMoleculeTransitionListReader.RowCount == 0)
                        {
                            throw new InvalidDataException(Resources.MassListImporter_Import_Empty_transition_list);
                        }
                        longWaitDlg.PerformWork(this, 1000,
                            () => docNew = smallMoleculeTransitionListReader.CreateTargets(doc, null, out _));
                            // CONSIDER: cancelable / progress monitor ?  This is normally pretty quick.

                        transitionCount = smallMoleculeTransitionListReader.RowCount - 1;
                        if (docNew == null)
                            return doc;
                    }

                    using (var enumGroupsCurrent = doc.MoleculeGroups.GetEnumerator())
                    {
                        foreach (PeptideGroupDocNode nodePepGroup in docNew.MoleculeGroups)
                        {
                            if (enumGroupsCurrent.MoveNext() &&
                                !ReferenceEquals(nodePepGroup, enumGroupsCurrent.Current))
                            {
                                selectPath = new IdentityPath(nodePepGroup.Id);
                                break;
                            }
                        }
                    }

                    return docNew;
                }
                catch (Exception x)
                {
                    modifyingDocumentException = x;
                    return doc;
                }
            }, docPair => AuditLogEntry.CreateSingleMessageEntry(new MessageInfo(
                transitionCount == 1
                    ? MessageType.pasted_single_small_molecule_transition
                    : MessageType.pasted_small_molecule_transition_list, docPair.NewDocumentType, transitionCount),
                GetDelimitedLogText(csvText)));

            if (modifyingDocumentException != null)
            {
                // If the exception is an IOException, we rethrow it in case it has line/col information
                if (modifyingDocumentException is IOException)
                {
                    throw modifyingDocumentException;
                }
                // Otherwise, we wrap the exception to preserve the callstack
                throw new AggregateException(modifyingDocumentException);
            }

            if (selectPath != null)
                SequenceTree.SelectedPath = selectPath;
        }

        private void importAssayLibraryMenuItem_Click(object sender, EventArgs e)
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = SkylineResources.SkylineWindow_importAssayLibraryMenuItem_Click_Import_Assay_Library;
                dlg.InitialDirectory = Settings.Default.ActiveDirectory;
                dlg.CheckPathExists = true;
                dlg.SupportMultiDottedExtensions = true;
                dlg.DefaultExt = TextUtil.EXT_CSV;
                dlg.Filter = TextUtil.FileDialogFiltersAll(TextUtil.FileDialogFilter(
                    SkylineResources.SkylineWindow_importAssayLibraryMenuItem_Click_Assay_Library, TextUtil.EXT_CSV, TextUtil.EXT_TSV));
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    Settings.Default.ActiveDirectory = Path.GetDirectoryName(dlg.FileName);
                    ImportAssayLibrary(dlg.FileName);
                }
            }
        }

        public void ImportAssayLibrary(string fileName)
        {
            try
            {
                ImportAssayLibrary(new MassListInputs(fileName), SkylineResources.SkylineWindow_importAssayLibraryMenuItem_Click_Import_Assay_Library);
            }
            catch (Exception x)
            {
                MessageDlg.ShowWithException(this, string.Format(Resources.SkylineWindow_ImportFastaFile_Failed_reading_the_file__0__1__, fileName, x.Message), x);
            }
        }

        private void ImportAssayLibrary(MassListInputs inputs, string description)
        {
            if (DocumentFilePath == null &&
                (MultiButtonMsgDlg.Show(this,
                     SkylineResources.SkylineWindow_ImportAssayLibrary_You_must_save_the_Skyline_document_in_order_to_import_an_assay_library_, MultiButtonMsgDlg.BUTTON_OK) == DialogResult.Cancel ||
                 !SaveDocumentAs()))
            {
                return;
            }

            if (File.Exists(AssayLibraryFileName) &&
                MultiButtonMsgDlg.Show(this,
                    string.Format(SkylineResources.SkylineWindow_ImportAssayLibrary_There_is_an_existing_library_with_the_same_name__0__as_the_document_library_to_be_created__Overwrite_, AssayLibraryName),
                    MultiButtonMsgDlg.BUTTON_OK) == DialogResult.Cancel)
            {
                return;
            }
            else
            {
                FileEx.SafeDelete(AssayLibraryFileName);
                FileEx.SafeDelete(Path.ChangeExtension(AssayLibraryFileName, BiblioSpecLiteSpec.EXT_REDUNDANT));
            }
            ImportMassList(inputs, description, true);
        }

        private void importMassListMenuItem_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = SkylineResources.SkylineWindow_importMassListMenuItem_Click_Import_Transition_List_title;
                dlg.InitialDirectory = Settings.Default.ActiveDirectory; // TODO: Better value?
                dlg.CheckPathExists = true;
                dlg.SupportMultiDottedExtensions = true;
                dlg.DefaultExt = TextUtil.EXT_CSV;
                dlg.Filter = TextUtil.FileDialogFiltersAll(TextUtil.FileDialogFilter(
                    Resources.SkylineWindow_importMassListMenuItem_Click_Transition_List, TextUtil.EXT_CSV, TextUtil.EXT_TSV));
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    Settings.Default.ActiveDirectory = Path.GetDirectoryName(dlg.FileName);
                    ImportMassList(dlg.FileName);
                }
            }
        }

        public void ImportMassList(string fileName)
        {
            try
            {
                ImportMassList(new MassListInputs(fileName), SkylineResources.SkylineWindow_importMassListMenuItem_Click_Import_transition_list, false);
            }
            catch (Exception x)
            {
                MessageDlg.ShowWithException(this, string.Format(Resources.SkylineWindow_ImportFastaFile_Failed_reading_the_file__0__1__, fileName, x.Message), x);
            }
        }

        private SrmDocument HandleSmallMoleculeAutomanage(MassListImporter massListImporter, SrmDocument doc, SrmDocument srmDocument)
        {
            if (massListImporter.InputType == SrmDocument.DOCUMENT_TYPE.small_molecules)
            {
                // We create new nodes with automanage turned off, but it might be interesting to user to have that on for isotopes etc
                // Try applying auto-pick refinement to see if that changes anything 
                var refine = new RefinementSettings
                { AutoPickChildrenAll = PickLevel.precursors | PickLevel.transitions, AutoPickChildrenOff = false };
                var docManaged = refine.Refine(doc);
                if (docManaged.MoleculeTransitionCount != 0 && // Automanage would turn everything off, not interesting
                    !Equals(docManaged.MoleculeTransitionCount, doc.MoleculeTransitionCount))
                {
                    var existingPrecursorCount = srmDocument.MoleculeTransitions?.Where(t => t.IsMs1).Count();
                    var existingFragmentCount = srmDocument.MoleculeTransitions?.Where(t => !t.IsMs1).Count();
                    var managedPrecursorCount = docManaged.MoleculeTransitions?.Where(t => t.IsMs1).Count();
                    var managedFragmentCount = docManaged.MoleculeTransitions?.Where(t => !t.IsMs1).Count();
                    var docPrecursorCount = doc.MoleculeTransitions?.Where(t => t.IsMs1).Count();
                    var docFragmentCount = doc.MoleculeTransitions?.Where(t => !t.IsMs1).Count();
                    var prompt = string.Format(
                        Resources
                            .SkylineWindow_ImportMassList_Do_you_want_to_use_the_document_settings_to_automanage_these_new_transitions,
                        managedPrecursorCount - existingPrecursorCount,
                        managedFragmentCount - existingFragmentCount,
                        docPrecursorCount - existingPrecursorCount,
                        docFragmentCount - existingFragmentCount);
                    var result = MultiButtonMsgDlg.Show(this, prompt, SkylineResources.SkylineWindow_ImportMassList_Enable,
                        SkylineResources.SkylineWindow_ImportMassList_Disable, true);
                    if (result == DialogResult.Cancel)
                    {
                        doc = srmDocument;
                    }
                    else if (result != DialogResult.No)
                    {
                        doc = docManaged;
                    }
                }
            }

            return doc;
        }

        /// <summary>
        /// Process and then add the mass list to the document
        /// </summary>
        /// <param name="inputs">Inputs to import</param>
        /// <param name="description">Description of action</param>
        /// <param name="assayLibrary">True if input is an assay library</param>
        /// <param name="inputType">"None" means "don't know if it's peptides or small molecules, go figure it out".</param>
        public void ImportMassList(MassListInputs inputs, string description, bool assayLibrary, 
            SrmDocument.DOCUMENT_TYPE inputType = SrmDocument.DOCUMENT_TYPE.none)
        {
            SrmTreeNode nodePaste = SequenceTree.SelectedNode as SrmTreeNode;
            IdentityPath insertPath = nodePaste != null ? nodePaste.Path : null;
            IdentityPath selectPath = null;
            bool hasHeaders = true;
            bool isAssociateProteins = false;
            List<MeasuredRetentionTime> irtPeptides = new List<MeasuredRetentionTime>();
            List<SpectrumMzInfo> librarySpectra = new List<SpectrumMzInfo>();
            List<TransitionImportErrorInfo> errorList = new List<TransitionImportErrorInfo>();
            List<PeptideGroupDocNode> peptideGroups = new List<PeptideGroupDocNode>();
            List<string> colSelections = null;
            var docCurrent = DocumentUI;
            SrmDocument docNew = null;
            Dictionary<string, FastaSequence> proteinAssociations = null;
            MassListImporter importer = null;
            var analyzingMessage = string.Format(SkylineResources.SkylineWindow_ImportMassList_Analyzing_input__0_, inputs.InputFilename ?? string.Empty);
            using (var longWaitDlg0 = new LongWaitDlg(this))
            {
                longWaitDlg0.Text = analyzingMessage;
                var current = docCurrent;
                var status = longWaitDlg0.PerformWork(this, 1000, longWaitBroker =>
                {
                    inputs.RememberFile(current, longWaitDlg0.CancellationToken);
                    // PreImport of mass list
                    importer = current.PreImportMassList(inputs, longWaitBroker, true, SrmDocument.DOCUMENT_TYPE.none, true, ModeUI);                  
                });
                if (importer == null || status.IsCanceled)
                {
                    return;
                }
            }
            hasHeaders = importer.RowReader.Indices.Headers != null;
            ILocalizableText gridValues = null;
            // Allow the user to confirm/assign column types
            using (var columnDlg = new ImportTransitionListColumnSelectDlg(importer, docCurrent, inputs, insertPath, assayLibrary))
            {
                if (columnDlg.ShowDialog(this) != DialogResult.OK)
                    return;

                var insParams = columnDlg.InsertionParams;
                docNew = insParams.Document;
                proteinAssociations = insParams.ProteinAssociations;
                selectPath = insParams.SelectPath;
                irtPeptides = insParams.IrtPeptides;
                librarySpectra = insParams.LibrarySpectra;
                peptideGroups = insParams.PeptideGroups;
                colSelections = insParams.ColSelections;
                isAssociateProteins = columnDlg.checkBoxAssociateProteins.Checked;
                docNew = HandleSmallMoleculeAutomanage(importer, docNew, docCurrent); // Offer to automanage new nodes, if appropriate

                // Store the text for the audit log if it didn't come from a file
                if (string.IsNullOrEmpty(inputs.InputFilename))
                {
                    // Grab the final grid contents (may have been altered by Associate Proteins, or user additions/deletions
                    var rowReader = columnDlg.Importer.RowReader;
                    var lines = new List<string>();
                    if (rowReader.Indices.Headers != null && rowReader.Indices.Headers.Any())
                    {
                        // Show the headers as the user sees them
                        lines.Add(string.Join(rowReader.Separator.ToString(), rowReader.Indices.Headers));
                    }
                    // Show the input lines as the user sees them, but with numbers in the format of whoever reads the log
                    lines.AddRange(rowReader.Lines.Where(l => !string.IsNullOrEmpty(l)));
                    gridValues = AuditLogTextUtil.DelimitedText(lines, rowReader.Separator, columnDlg.Importer.FormatProvider);
                }
            }

            if (assayLibrary)
            {
                var missingMessage = new List<string>();
                if (!irtPeptides.Any())
                    missingMessage.Add(TextUtil.LineSeparate(SkylineResources.SkylineWindow_ImportMassList_The_file_does_not_contain_iRTs__Valid_column_names_for_iRTs_are_,
                                                             TextUtil.LineSeparate(ColumnIndices.IrtColumnNames)));
                if (!librarySpectra.Any())
                    missingMessage.Add(TextUtil.LineSeparate(SkylineResources.SkylineWindow_ImportMassList_The_file_does_not_contain_intensities__Valid_column_names_for_intensities_are_,
                                                             TextUtil.LineSeparate(ColumnIndices.LibraryColumnNames)));
                if (missingMessage.Any())
                {
                    MessageDlg.Show(this, TextUtil.LineSeparate(missingMessage));
                    return;
                }
            }

            bool isDocumentSame = ReferenceEquals(docNew, docCurrent);
            // If nothing was imported (e.g. operation was canceled or zero error-free transitions) and also no errors, just return
            if (isDocumentSame)
                return;

            // Formerly this is where we would show any errors and give the user the option to proceed with just the non-error transitions.
            // Now we do that during the import window's close event. This affords the user the additional option of going back and fixing
            // any issues like bad column selection rather than having to go through the whole process again.

            RetentionTimeRegression retentionTimeRegressionStore;
            MassListInputs irtInputs;
            if (!ImportMassListIrts(ref docNew, irtPeptides, peptideGroups, librarySpectra, assayLibrary, out irtInputs, out retentionTimeRegressionStore))
                return;

            BiblioSpecLiteSpec docLibrarySpec = null;
            BiblioSpecLiteLibrary docLibrary = null;
            var indexOldLibrary = -1;

            var entryCreators = new AuditLogEntryCreatorList();

            var importIntensities = true;
            if (librarySpectra.Any())
            {
                if (!assayLibrary)
                {
                    var addLibraryMessage = Resources.SkylineWindow_ImportMassList_The_transition_list_appears_to_contain_spectral_library_intensities___Create_a_document_library_from_these_intensities_;
                    var addLibraryResult = MultiButtonMsgDlg.Show(this, addLibraryMessage,
                        SkylineResources.SkylineWindow_ImportMassList__Create___, SkylineResources.SkylineWindow_ImportMassList__Skip, true);
                    if (addLibraryResult == DialogResult.Cancel)
                        return;
                    importIntensities = addLibraryResult == DialogResult.Yes;

                    if(importIntensities)
                        entryCreators.Add(new MessageInfo(MessageType.imported_spectral_library_intensities, docNew.DocumentType));

                }
                if (importIntensities && !ImportMassListIntensities(ref docNew, librarySpectra, assayLibrary, out docLibrarySpec, out docLibrary, out indexOldLibrary))
                    return;
            }

            ModifyDocument(description, doc =>
            {
                if (ReferenceEquals(doc, docCurrent))
                    return docNew;
                try
                {
                    // If the document was changed during the operation, try all the changes again
                    // using the information given by the user.
                    docCurrent = DocumentUI;
                    doc = doc.ImportMassList(inputs, importer, null, insertPath, out selectPath, out _, out _, out _,
                        out _, true, colSelections, SrmDocument.DOCUMENT_TYPE.none, hasHeaders, proteinAssociations);
                    if (irtInputs != null)
                    {
                        var iRTimporter = doc.PreImportMassList(irtInputs, null, false);
                        doc = doc.ImportMassList(irtInputs, iRTimporter, null, out selectPath, false, colSelections, hasHeaders);
                    }
                    var newSettings = doc.Settings;
                    if (retentionTimeRegressionStore != null)
                    {
                        newSettings = newSettings.ChangePeptidePrediction(prediction => 
                            prediction.ChangeRetentionTime(retentionTimeRegressionStore));
                    }
                    if (docLibrarySpec != null)
                    {
                        newSettings = newSettings.ChangePeptideLibraries(libs => 
                            libs.ChangeLibrary(docLibrary, docLibrarySpec, indexOldLibrary));
                    }
                    if (!ReferenceEquals(doc.Settings, newSettings))
                        doc = doc.ChangeSettings(newSettings);

                    doc = HandleSmallMoleculeAutomanage(importer, doc, docCurrent); // Offer to automanage new nodes, if appropriate
                }
                catch (Exception x)
                {
                    throw new InvalidDataException(string.Format(SkylineResources.SkylineWindow_ImportMassList_Unexpected_document_change_during_operation___0_, x.Message, x));
                }
                return doc;
            }, docPair =>
            {
                // Log the column assignments
                // CONSIDER(brendanx): It would be better to use an object that subclasses AuditLogOperationSettings
                var columnsUsed = (colSelections == null || colSelections.Count == 0)
                    ? null
                    : AuditLogFormat.Format(SkylineResources.ResourceManager, nameof(SkylineResources.SkylineWindow_ImportMassList_Columns_identified_as__0_),
                        new LocalizableList(colSelections.Select(s => ConcatenatedText.Concat(@"'", ImportTransitionListColumnSelectDlg.GetColumnTypeLogText(s), @"'"))));

                var associateProteins = isAssociateProteins
                    ? AuditLogFormat.Format(SkylineResources.ResourceManager, nameof(SkylineResources.SkylineWindow_ImportMassList_Associate_Proteins_enabled))
                    : null;
                // Showing the full text of a file may be too much, even causing out of memory error.
                var pastedText = string.IsNullOrEmpty(inputs.InputFilename) ? gridValues ?? new ConstantText(inputs.InputText) : null;

                return inputs.CreateAuditLogEntry(docPair, assayLibrary, irtInputs, associateProteins, columnsUsed, pastedText)
                    .Merge(docPair, entryCreators);
            });

            if (selectPath != null)
                SequenceTree.SelectedPath = selectPath;
            if (retentionTimeRegressionStore != null)
            {
                Settings.Default.RetentionTimeList = Settings.Default.RetentionTimeList.ChangeAdd(retentionTimeRegressionStore);
                Settings.Default.RTScoreCalculatorList = Settings.Default.RTScoreCalculatorList.ChangeAdd(retentionTimeRegressionStore.Calculator);
            }
            if (docLibrarySpec != null)
            {
                Settings.Default.SpectralLibraryList = Settings.Default.SpectralLibraryList.ChangeInsert(0, docLibrarySpec);
            }
        }

        /// <summary>
        /// Audit log text for pasted delimited text, with the separator and number format
        /// detected the same way the import reads it.
        /// </summary>
        private static ILocalizableText GetDelimitedLogText(string text)
        {
            var lines = MassListInputs.ReadLinesFromText(text);
            var inputs = new MassListInputs(lines);
            return AuditLogTextUtil.DelimitedText(lines, inputs.Separator, inputs.FormatProvider);
        }

        public string AssayLibraryFileName
        {
            get
            {
                var docLib = BiblioSpecLiteSpec.GetLibraryFileName(DocumentFilePath);
                // ReSharper disable once AssignNullToNotNullAttribute
                return Path.Combine(Path.GetDirectoryName(docLib), Path.GetFileNameWithoutExtension(docLib) + BiblioSpecLiteSpec.ASSAY_NAME + BiblioSpecLiteSpec.EXT);
            }
        }

        public string AssayLibraryName
        {
            get { return Path.GetFileNameWithoutExtension(DocumentFilePath) + BiblioSpecLiteSpec.ASSAY_NAME; }
        }

        private bool ImportMassListIrts(ref SrmDocument doc, IEnumerable<MeasuredRetentionTime> irtPeptides,
            IEnumerable<PeptideGroupDocNode> peptideGroups, List<SpectrumMzInfo> librarySpectra, bool assayLibrary,
            out MassListInputs irtInputs, out RetentionTimeRegression retentionTimeRegressionStore)
        {
            irtInputs = null;
            retentionTimeRegressionStore = null;

            var retentionTimeRegression = DocumentUI.Settings.PeptideSettings.Prediction.RetentionTime;
            var calcIrt = retentionTimeRegression != null ? retentionTimeRegression.Calculator as RCalcIrt : null;
            var dbIrtPeptides = irtPeptides.Select(rt => new DbIrtPeptide(rt.PeptideSequence, rt.RetentionTime, false, TimeSource.scan)).ToList();
            if (!assayLibrary)
            {
                dbIrtPeptides = ImportAssayLibraryHelper.GetUnscoredIrtPeptides(dbIrtPeptides, calcIrt);
                // If there are no iRT peptides or none with different values than the database, don't import any iRT's
                if (!dbIrtPeptides.Any())
                    return true;
            }

            IrtDb db;
            if (!assayLibrary)
            {
                // Ask whether or not to include iRT peptides in the paste
                var useIrtMessage = calcIrt == null
                    ? Resources.SkylineWindow_ImportMassList_The_transition_list_appears_to_contain_iRT_values__but_the_document_does_not_have_an_iRT_calculator___Create_a_new_calculator_and_add_these_iRT_values_
                    : Resources.SkylineWindow_ImportMassList_The_transition_list_appears_to_contain_iRT_library_values___Add_these_iRT_values_to_the_iRT_calculator_;
                var yesButton = calcIrt == null
                    ? SkylineResources.SkylineWindow_ImportMassList__Create___
                    : SkylineResources.SkylineWindow_Add;
                switch (MultiButtonMsgDlg.Show(this, useIrtMessage, yesButton, SkylineResources.SkylineWindow_ImportMassList__Skip, true))
                {
                    case DialogResult.No:
                        return true;
                    case DialogResult.Cancel:
                        return false;
                }
                if (calcIrt == null)
                {
                    // If there is no iRT calculator, ask the user to create one
                    using (var dlg = new CreateIrtCalculatorDlg(doc, DocumentFilePath, Settings.Default.RTScoreCalculatorList.ToArray(), peptideGroups))
                    {
                        if (dlg.ShowDialog(this) != DialogResult.OK)
                            return false;

                        doc = dlg.Document;
                        calcIrt = (RCalcIrt) doc.Settings.PeptideSettings.Prediction.RetentionTime.Calculator;
                        dlg.UpdateLists(librarySpectra, dbIrtPeptides);
                        irtInputs = dlg.IrtInputs;
                    }
                }
                var dbPath = calcIrt.DatabasePath;
                db = File.Exists(dbPath) ? IrtDb.GetIrtDb(dbPath) : IrtDb.CreateIrtDb(dbPath);
            }
            else
            {
                db = IrtDb.CreateIrtDb(AssayLibraryFileName);

                var matchingStandards = IrtStandard.BestMatch(librarySpectra);

                if (matchingStandards.Count == 1)
                {
                    IrtPeptidePicker.SetStandards(dbIrtPeptides, matchingStandards[0]);
                }
                else
                {
                    // Ask for standards
                    using (var dlg = new ChooseIrtStandardPeptidesDlg(doc, DocumentFilePath, dbIrtPeptides, peptideGroups))
                    {
                        if (dlg.ShowDialog(this) != DialogResult.OK)
                            return false;

                        const double slopeTolerance = 0.05;
                        var rescale = false;
                        if (dlg.Regression != null && !(1 - slopeTolerance <= dlg.Regression.Slope && dlg.Regression.Slope <= 1 + slopeTolerance))
                        {
                            using (var scaleDlg = new MultiButtonMsgDlg(
                                SkylineResources.SkylineWindow_ImportMassListIrts_The_standard_peptides_do_not_appear_to_be_on_the_iRT_C18_scale__Would_you_like_to_recalibrate_them_to_this_scale_,
                                MultiButtonMsgDlg.BUTTON_YES, MultiButtonMsgDlg.BUTTON_NO, false))
                            {
                                if (scaleDlg.ShowDialog(this) == DialogResult.Yes)
                                    rescale = true;
                            }
                        }

                        doc = dlg.Document;
                        dlg.UpdateLists(librarySpectra, dbIrtPeptides, rescale);
                        irtInputs = dlg.IrtInputs;
                    }
                }

                var calculator = new RCalcIrt(AssayLibraryName, AssayLibraryFileName);
                // CONSIDER: Probably can't use just a static default like 10 below
                retentionTimeRegression = new RetentionTimeRegression(calculator.Name, calculator, null, null, RetentionTimeRegression.DEFAULT_WINDOW, new List<MeasuredRetentionTime>());
                doc = doc.ChangeSettings(doc.Settings.ChangePeptidePrediction(prediction => prediction.ChangeRetentionTime(retentionTimeRegression)));
            }
            
            var oldPeptides = db.ReadPeptides().ToList();
            IList<DbIrtPeptide.Conflict> conflicts;
            dbIrtPeptides = DbIrtPeptide.MakeUnique(dbIrtPeptides);
            DbIrtPeptide.FindNonConflicts(oldPeptides, dbIrtPeptides, null, out conflicts);
            // Ask whether to keep or overwrite peptides that are present in the import and already in the database
            var overwriteExisting = false;
            if (conflicts.Any())
            {
                var messageOverwrite = string.Format(Resources.SkylineWindow_ImportMassList_The_iRT_calculator_already_contains__0__of_the_imported_peptides_, conflicts.Count);
                var overwriteResult = MultiButtonMsgDlg.Show(this,
                    TextUtil.LineSeparate(messageOverwrite, conflicts.Count == 1
                        ? Resources.SkylineWindow_ImportMassList_Keep_the_existing_iRT_value_or_overwrite_with_the_imported_value_
                        : SkylineResources.SkylineWindow_ImportMassList_Keep_the_existing_iRT_values_or_overwrite_with_imported_values_),
                    SkylineResources.SkylineWindow_ImportMassList__Keep, SkylineResources.SkylineWindow_ImportMassList__Overwrite,
                    true);
                if (overwriteResult == DialogResult.Cancel)
                    return false;
                overwriteExisting = overwriteResult == DialogResult.No;
            }
            using (var longWaitDlg = new LongWaitDlg(this))
            {
                longWaitDlg.Text = SkylineResources.SkylineWindow_ImportMassList_Adding_iRT_values_;
                var newDoc = doc;
                longWaitDlg.PerformWork(this, 100, progressMonitor => newDoc = newDoc.AddIrtPeptides(dbIrtPeptides, overwriteExisting, progressMonitor));
                doc = newDoc;
            }
            if (doc == null)
                return false;
            retentionTimeRegressionStore = doc.Settings.PeptideSettings.Prediction.RetentionTime;
            return true;
        }

        private bool ImportMassListIntensities(ref SrmDocument doc, List<SpectrumMzInfo> librarySpectra, bool assayLibrary,
            out BiblioSpecLiteSpec docLibrarySpec, out BiblioSpecLiteLibrary docLibrary, out int indexOldLibrary)
        {
            docLibrarySpec = null;
            docLibrary = null;
            indexOldLibrary = -1;

            // Can't name a library after the document if the document is unsaved
            // In this case, prompt to save
            if (DocumentFilePath == null &&
                (MultiButtonMsgDlg.Show(this,
                     SkylineResources.SkylineWindow_ImportMassList_You_must_save_the_Skyline_document_in_order_to_create_a_spectral_library_from_a_transition_list_,
                     MultiButtonMsgDlg.BUTTON_OK) == DialogResult.Cancel ||
                 !SaveDocumentAs()))
            {
                return false;
            }

            librarySpectra = SpectrumMzInfo.RemoveDuplicateSpectra(librarySpectra);

            indexOldLibrary = doc.Settings.PeptideSettings.Libraries.LibrarySpecs.IndexOf(spec => spec != null && spec.FilePath == AssayLibraryFileName);
            var libraryLinkedToDoc = indexOldLibrary != -1;
            if (libraryLinkedToDoc)
            {
                var oldName = doc.Settings.PeptideSettings.Libraries.LibrarySpecs[indexOldLibrary].Name;
                var libraryOld = doc.Settings.PeptideSettings.Libraries.GetLibrary(oldName);
                var additionalSpectra = SpectrumMzInfo.GetInfoFromLibrary(libraryOld);
                additionalSpectra = SpectrumMzInfo.RemoveDuplicateSpectra(additionalSpectra);
                librarySpectra = SpectrumMzInfo.MergeWithOverwrite(librarySpectra, additionalSpectra);
                foreach (var stream in libraryOld.ReadStreams)
                    stream.CloseStream();
            }

            var libraryExists = File.Exists(AssayLibraryFileName);
            if (!assayLibrary && libraryExists && !libraryLinkedToDoc)
            {
                var replaceLibraryMessage = string.Format(Resources.SkylineWindow_ImportMassList_There_is_an_existing_library_with_the_same_name__0__as_the_document_library_to_be_created___Overwrite_this_library_or_skip_import_of_library_intensities_, AssayLibraryName);
                // If the document does not have an assay library linked to it, then ask if user wants to delete the one that we have found
                var replaceLibraryResult = MultiButtonMsgDlg.Show(this, replaceLibraryMessage,
                    SkylineResources.SkylineWindow_ImportMassList__Overwrite, SkylineResources.SkylineWindow_ImportMassList__Skip, true);
                if (replaceLibraryResult == DialogResult.Cancel)
                    return false;
                if (replaceLibraryResult == DialogResult.No)
                    librarySpectra.Clear();
            }
            if (!librarySpectra.Any())
                return true;

            // Delete the existing library; either it's not tied to the document or we've already extracted the spectra
            if (!assayLibrary && libraryExists)
            {
                FileEx.SafeDelete(AssayLibraryFileName);
                FileEx.SafeDelete(Path.ChangeExtension(AssayLibraryFileName, BiblioSpecLiteSpec.EXT_REDUNDANT));
            }
            using (var blibDb = BlibDb.CreateBlibDb(AssayLibraryFileName))
            {
                docLibrarySpec = new BiblioSpecLiteSpec(AssayLibraryName ?? Path.GetFileNameWithoutExtension(AssayLibraryFileName), AssayLibraryFileName);
                using (var longWaitDlg = new LongWaitDlg(this))
                {
                    longWaitDlg.Text = SkylineResources.SkylineWindow_ImportMassListIntensities_Creating_Spectral_Library;
                    var docNew = doc;
                    BiblioSpecLiteLibrary docLibraryNew = null;
                    var docLibrarySpec2 = docLibrarySpec;
                    var indexOldLibrary2 = indexOldLibrary;
                    longWaitDlg.PerformWork(this, 1000, progressMonitor =>
                    {
                        IProgressStatus status = new ProgressStatus(Resources .BlibDb_CreateLibraryFromSpectra_Creating_spectral_library_for_imported_transition_list);
                        docLibraryNew = blibDb.CreateLibraryFromSpectra(docLibrarySpec2, librarySpectra, AssayLibraryName ?? Path.GetFileNameWithoutExtension(AssayLibraryFileName), progressMonitor, ref status);
                        if (docLibraryNew == null)
                            return;
                        var newSettings = docNew.Settings.ChangePeptideLibraries(libs => libs.ChangeLibrary(docLibraryNew, docLibrarySpec2, indexOldLibrary2));
                        progressMonitor.UpdateProgress(status = status.ChangeMessage(SkylineResources.SkylineWindow_ImportMassList_Finishing_up_import).ChangePercentComplete(0));
                        docNew = docNew.ChangeSettings(newSettings, new SrmSettingsChangeMonitor(progressMonitor, Resources.LibraryManager_LoadBackground_Updating_library_settings_for__0_, status));
                    });
                    doc = docNew;
                    docLibrary = docLibraryNew;
                    if (docLibrary == null)
                        return false;
                }
            }
            return true;
        }

        private void importDocumentMenuItem_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = SkylineResources.SkylineWindow_importDocumentMenuItem_Click_Import_Skyline_Document;
                dlg.InitialDirectory = Settings.Default.ActiveDirectory;
                dlg.CheckPathExists = true;
                dlg.Multiselect = true;
                dlg.SupportMultiDottedExtensions = true;
                dlg.DefaultExt = SrmDocument.EXT;
                dlg.Filter = TextUtil.FileDialogFiltersAll(SrmDocument.FILTER_DOC);
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    try
                    {
                        ImportFiles(dlg.FileNames);
                    }
                    catch (Exception x)
                    {
                        var failedImportingFiles = TextUtil.LineSeparate(SkylineResources.SkylineWindow_importDocumentMenuItem_Click_Failed_importing_files, string.Empty,
                                                                           TextUtil.LineSeparate(dlg.FileNames), string.Empty, x.Message);
                        string message = dlg.FileNames.Length == 1
                            ? string.Format(SkylineResources.SkylineWindow_importDocumentMenuItem_Click_Failed_importing_file__0__1__, dlg.FileNames[0], x.Message)
                            : failedImportingFiles;
                        MessageDlg.ShowWithException(this, message, x);
                    }
                }
            }
        }

        public void ImportFiles(params string[] filePaths)
        {
            var resultsAction = MeasuredResults.MergeAction.remove;
            var mergePeptides = false;
          
            var entryCreatorList = new AuditLogEntryCreatorList();
            if (MeasuredResults.HasResults(filePaths))
            {
                using (var dlgResults = new ImportDocResultsDlg(!string.IsNullOrEmpty(DocumentFilePath)))
                {
                    if (dlgResults.ShowDialog(this) != DialogResult.OK)
                        return;
                    resultsAction = dlgResults.Action;
                    mergePeptides = dlgResults.IsMergePeptides;

                    entryCreatorList.Add(dlgResults.FormSettings.EntryCreator);
                }
            }
            SrmTreeNode nodeSel = SequenceTree.SelectedNode as SrmTreeNode;
            IdentityPath selectPath = null;

            var docCurrent = DocumentUI;
            SrmDocument docNew = null;
            using (var longWaitDlg = new LongWaitDlg(this))
            {
                longWaitDlg.Text = SkylineResources.SkylineWindow_ImportFiles_Import_Skyline_document_data;
                longWaitDlg.PerformWork(this, 1000, longWaitBroker =>
                    docNew = ImportFiles(docCurrent,
                                         longWaitBroker,
                                         filePaths,
                                         resultsAction,
                                         mergePeptides,
                                         nodeSel != null ? nodeSel.Path : null,
                                         out selectPath));

                if (docNew == null || ReferenceEquals(docNew, docCurrent))
                    return;

                if (longWaitDlg.IsDocumentChanged(docCurrent))
                {
                    MessageDlg.Show(this, Resources.SkylineWindow_ImportFasta_Unexpected_document_change_during_operation);
                    return;
                }
            }

            ModifyDocument(SkylineResources.SkylineWindow_ImportFiles_Import_Skyline_document_data, doc =>
            {
                docNew.ValidateResults();
                if (!ReferenceEquals(doc, docCurrent))
                    throw new InvalidDataException(Resources
                        .SkylineWindow_ImportFasta_Unexpected_document_change_during_operation);
                return docNew;
            }, docPair =>
            {
                var entry = AuditLogEntry.CreateCountChangeEntry(MessageType.imported_doc,
                    MessageType.imported_docs, docPair.NewDocumentType, filePaths.Select(AuditLogPath.Create), filePaths.Length,
                    MessageArgs.DefaultSingular, null);

                if (filePaths.Length > 1)
                    entry.AppendAllInfo(filePaths.Select(file =>
                        new MessageInfo(MessageType.imported_doc, docPair.NewDocumentType, AuditLogPath.Create(file))));

                return entry.Merge(docPair, entryCreatorList, false);
            });

            if (selectPath != null)
                SequenceTree.SelectedPath = selectPath;
        }

        private SrmDocument ImportFiles(SrmDocument docOrig,
                                               ILongWaitBroker longWaitBroker,
                                               IList<string> filePaths,
                                               MeasuredResults.MergeAction resultsAction,
                                               bool mergePeptides,
                                               IdentityPath to,
                                               out IdentityPath firstAdded)
        {
            firstAdded = null;

            var docResult = docOrig;
            int filesRead = 0;

            // Add files in reverse order, so their nodes will end up in the right order.
            IdentityPath first = null;
            foreach (var filePath in filePaths)
            {
                if (longWaitBroker != null)
                {
                    if (longWaitBroker.IsCanceled || longWaitBroker.IsDocumentChanged(docOrig))
                        return docOrig;
                    longWaitBroker.ProgressValue = filesRead*100/filePaths.Count;
                    longWaitBroker.Message = string.Format(Resources.SkylineWindow_ImportFiles_Importing__0__, Path.GetFileName(filePath));
                }

                using (var reader = new StreamReader(PathEx.SafePath(filePath)))
                {
                    IdentityPath firstAddedForFile, nextAdd;
                    docResult = docResult.ImportDocumentXml(reader,
                                                filePath,
                                                resultsAction,
                                                mergePeptides,
                                                FindSpectralLibrary,
                                                to,
                                                out firstAddedForFile,
                                                out nextAdd,
                                                false);
                    // Add the next document at the specified location
                    to = nextAdd;
                    // Store the first added node only for the first document
                    if (first == null)
                        first = firstAddedForFile;
                }

                filesRead++;
            }
            firstAdded = first;
            return docResult;
        }

        public string FindSpectralLibrary(string libraryName, string fileName)
        {
            string result = null;
            RunUIAction(() =>
                            {
                                using (var dlg = new MissingFileDlg())
                                {
                                    dlg.ItemName = libraryName;
                                    dlg.FileHint = fileName;
                                    dlg.ItemType = SkylineResources.SkylineWindow_ConnectLibrarySpecs_Spectral_Library;
                                    dlg.Title = SkylineResources.SkylineWindow_ConnectLibrarySpecs_Find_Spectral_Library;
                                    if (dlg.ShowDialog(this) == DialogResult.OK)
                                        result = dlg.FilePath;
                                }
                            });
            return result;
        }

        private void importResultsMenuItem_Click(object sender, EventArgs e)
        {
            if (ImportingResultsWindow != null)
            {
                ShowAllChromatogramsGraph();
                return;
            }
            ImportResults();
        }

        public void ImportResults()
        {
            if (DocumentUI.MoleculeTransitionCount == 0)
            {
                MessageDlg.Show(this, SkylineResources.SkylineWindow_ImportResults_You_must_add_at_least_one_target_transition_before_importing_results_);
                return;
            }
            if (!CheckDocumentExists(SkylineResources.SkylineWindow_ImportResults_You_must_save_this_document_before_importing_results))
            {
                return;
            }

            var entryCreatorList = new AuditLogEntryCreatorList();
            if (!CheckRetentionTimeFilter(DocumentUI, entryCreatorList))
            {
                return;
            }

            var missingIrtPeptides = CheckMissingIrtPeptides(DocumentUI).ToArray();
            if (missingIrtPeptides.Any())
            {
                var numStandards = RCalcIrt.IrtPeptides(DocumentUI).Count();
                var numDocument = numStandards - missingIrtPeptides.Length;
                var numRequired = RCalcIrt.MinStandardCount(numStandards);
                var message = TextUtil.LineSeparate(
                    SkylineResources.SkylineWindow_ImportResults_The_following_iRT_standard_peptides_are_missing_from_the_document_,
                    string.Empty,
                    TextUtil.LineSeparate(missingIrtPeptides.Select(t=>t.ToString())),
                    string.Empty,
                    string.Format(SkylineResources.SkylineWindow_ImportResults_With__0__standard_peptides___1__are_required_with_a_correlation_of__2__,
                                  numStandards, numRequired, RCalcIrt.MIN_IRT_TO_TIME_CORRELATION));
                if (numDocument < numRequired)
                {
                    message = TextUtil.LineSeparate(
                        message,
                        numDocument > 0
                            ? string.Format(Resources.SkylineWindow_ImportResults_The_document_only_contains__0__of_these_iRT_standard_peptides_, numDocument)
                            : Resources.SkylineWindow_ImportResults_The_document_does_not_contain_any_of_these_iRT_standard_peptides_,
                        string.Empty,
                        Resources.SkylineWindow_ImportResults_Add_missing_iRT_standard_peptides_to_your_document_or_change_the_retention_time_predictor_);
                    MessageDlg.Show(this, message);
                    return;
                }
                else
                {
                    var numExceptions = numDocument - numRequired;
                    message = TextUtil.LineSeparate(
                        message,
                        string.Format(Resources.SkylineWindow_ImportResults_The_document_contains__0__of_these_iRT_standard_peptides_, numDocument),
                        numExceptions > 0
                            ? string.Format(Resources.SkylineWindow_ImportResults_A_maximum_of__0__may_be_missing_and_or_outliers_for_a_successful_import_, numExceptions)
                            : Resources.SkylineWindow_ImportResults_None_may_be_missing_or_outliers_for_a_successful_import_,
                        string.Empty,
                        SkylineResources.SkylineWindow_ImportResults_Do_you_want_to_continue_);
                    using (var dlg = new MultiButtonMsgDlg(message, MultiButtonMsgDlg.BUTTON_YES, MultiButtonMsgDlg.BUTTON_NO, false))
                    {
                        if (dlg.ShowDialog(this) == DialogResult.No)
                            return;
                    }
                }
            }

            var decoyGroup = DocumentUI.PeptideGroups.FirstOrDefault(group => group.IsDecoy);
            var isDia = Equals(DocumentUI.Settings.TransitionSettings.FullScan.AcquisitionMethod, FullScanAcquisitionMethod.DIA);
            if (decoyGroup != null)
            {
                decoyGroup.CheckDecoys(DocumentUI, out var numNoSource, out var numWrongTransitionCount, out var proportionDecoysMatch);
                if ((!decoyGroup.ProportionDecoysMatch.HasValue && proportionDecoysMatch <= 0.99) || // over 99% of decoys must match targets if proportion is not set
                    (decoyGroup.ProportionDecoysMatch.HasValue && proportionDecoysMatch < decoyGroup.ProportionDecoysMatch)) // proportion of decoys matching targets has decreased since generation
                {
                    var sb = new StringBuilder();
                    sb.AppendLine(decoyGroup.PeptideCount == 1
                        ? SkylineResources.SkylineWindow_ImportResults_The_document_contains_a_decoy_that_does_not_match_the_targets_
                        : string.Format(Resources.SkylineWindow_ImportResults_The_document_contains_decoys_that_do_not_match_the_targets__Out_of__0__decoys_, decoyGroup.PeptideCount));

                    sb.AppendLine(string.Empty);
                    if (numNoSource == 1)
                        sb.AppendLine(Resources.SkylineWindow_ImportResults_1_decoy_does_not_have_a_matching_target);
                    else if (numNoSource > 1)
                        sb.AppendLine(string.Format(Resources.SkylineWindow_ImportResults__0__decoys_do_not_have_a_matching_target, numNoSource));
                    if (numWrongTransitionCount == 1)
                        sb.AppendLine(Resources.SkylineWindow_ImportResults_1_decoy_does_not_have_the_same_number_of_transitions_as_its_matching_target);
                    else if (numWrongTransitionCount > 0)
                        sb.AppendLine(string.Format(Resources.SkylineWindow_ImportResults__0__decoys_do_not_have_the_same_number_of_transitions_as_their_matching_targets, numWrongTransitionCount));
                    sb.AppendLine(string.Empty);
                    sb.AppendLine(SkylineResources.SkylineWindow_ImportResults_Do_you_want_to_generate_new_decoys_or_continue_with_the_current_decoys_);
                    using (var dlg = new MultiButtonMsgDlg(sb.ToString(),
                        SkylineResources.SkylineWindow_ImportResults_Generate, SkylineResources.SkylineWindow_ImportResults_Continue, true))
                    {
                        switch (dlg.ShowDialog(this))
                        {
                            case DialogResult.Yes:
                                if (!ShowGenerateDecoysDlg(this))
                                    return;
                                break;
                            case DialogResult.No:
                                using (var dlg2 = new MultiButtonMsgDlg(
                                    SkylineResources.SkylineWindow_ImportResults_Are_you_sure__Peak_scoring_models_trained_with_non_matching_targets_and_decoys_may_produce_incorrect_results_,
                                    MultiButtonMsgDlg.BUTTON_YES, MultiButtonMsgDlg.BUTTON_NO, false))
                                {
                                    if (dlg2.ShowDialog(this) == DialogResult.No)
                                        return;
                                }
                                break;
                            case DialogResult.Cancel:
                                return;
                        }
                    }
                }
            }
            else if (ShouldPromptForDecoys(DocumentUI))
            {
                using (var dlg = new MultiButtonMsgDlg(
                    SkylineResources.SkylineWindow_ImportResults_This_document_does_not_contain_decoy_peptides__Would_you_like_to_add_decoy_peptides_before_extracting_chromatograms__After_chromatogram_extraction_is_finished__Skyline_will_use_the_decoy_and_target_chromatograms_to_train_a_peak_scoring_model_in_order_to_choose_better_peaks_,
                    MultiButtonMsgDlg.BUTTON_YES, MultiButtonMsgDlg.BUTTON_NO, true))
                {
                    dlg.GetModeUIHelper().IgnoreModeUI = true;
                    switch (dlg.ShowDialog(this))
                    {
                        case DialogResult.Yes:
                            if (!ShowGenerateDecoysDlg(this))
                                return;
                            break;
                        case DialogResult.No:
                            break;
                        case DialogResult.Cancel:
                            return;
                    }
                }
            }

            if (!CheckForExistingResultsBeforeImporting())
            {
                return;
            }
            using (ImportResultsDlg dlg = new ImportResultsDlg(DocumentUI, DocumentFilePath))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    // No idea how this could happen, but it has caused unexpected errors
                    // so just return and do nothing if it does.
                    if (dlg.NamedPathSets == null)
                    {
//                        throw new NullReferenceException("Unexpected null path sets in ImportResults.");
                        return;
                    }
                    var namedResults = dlg.NamedPathSets.ToList();
                    string description = SkylineResources.SkylineWindow_ImportResults_Import_results;
                    if (namedResults.Count == 1)
                        description = string.Format(SkylineResources.SkylineWindow_ImportResults_Import__0__, namedResults[0].Key); 

                    // Check with user for Waters lockmass settings if any, results written to Settings.Default
                    // If lockmass correction is desired, MsDataFileUri values in namedResults are modified by this call.
                    if (!ImportResultsLockMassDlg.UpdateNamedResultsParameters(this, DocumentUI, ref namedResults))
                        return; // User cancelled, no change

                    ModifyDocument(description, doc =>
                        {
                            if (isDia && doc.Molecules.Any(m => m.IsDecoy))
                            {
                                doc = doc.ChangeSettings(doc.Settings.ChangePeptideIntegration(i =>
                                    i.ChangeAutoTrain(PeptideIntegration.AutoTrainType.default_model)));
                            }
                            return ImportResults(doc, namedResults, dlg.OptimizationName);
                        },
                        docPair => dlg.FormSettings.EntryCreator.Create(docPair).Merge(docPair, entryCreatorList)
                            .AddFiles(AuditLogFile.CreateForResults(docPair.NewDoc, namedResults.SelectMany(entry => entry.Value))));

                    // Select the first replicate to which results were added.
                    if (ComboResults.Visible)
                        ComboResults.SelectedItem = namedResults[0].Key;
                }
            }
        }

        public static bool ShouldPromptForDecoys(SrmDocument doc)
        {
            if (!Equals(doc.Settings.TransitionSettings.FullScan.AcquisitionMethod,
                    FullScanAcquisitionMethod.DIA))
            {
                // Only prompt to add decoys if the acquisition method is DIA
                return false;
            }
            if (doc.Settings.HasResults)
            {
                // If the document already has results, then it's too late to add decoys
                return false;
            }

            if (doc.PeptideGroups.Any(nodePepGroup => nodePepGroup.IsDecoy))
            {
                // If the document already has decoys, then don't offer to add decoys
                return false;
            }

            if (!doc.Peptides.Where(pepDocNode => null == pepDocNode.GlobalStandardType).Skip(20).Any())
            {
                // If there are not at least 20 ordinary peptides in the document, then don't offer to
                // add decoys. AutoTrainModelFunctionalTest has 24 peptides and expects to be prompted.
                return false;
            }

            if (doc.Settings.PeptideSettings.Libraries.AnyExplicitPeakBounds())
            {
                // Training a peak scoring model does not work if Skyline did not do its own
                // peak detection
                return false;
            }

            return true;
        }

        /// <summary>
        /// Prompt the user to save the document if there are any cached results that are not
        /// in the current document.
        /// </summary>
        private bool CheckForExistingResultsBeforeImporting()
        {
            var document = DocumentUI;
            bool promptToSave;
            if (document.Settings.HasResults)
            {
                var measuredResults = document.Settings.MeasuredResults;
                var extraneousCachedFiles = measuredResults.CachedFilePaths.Select(path => path.GetLocation())
                    .Except(measuredResults.MSDataFilePaths.Select(path => path.GetLocation())).ToList();
                promptToSave = extraneousCachedFiles.Any();
            }
            else
            {
                var skydFilePath = ChromatogramCache.FinalPathForName(DocumentFilePath, null);
                promptToSave = File.Exists(skydFilePath);
            }

            if (!promptToSave)
            {
                return true;
            }
            switch (MultiButtonMsgDlg.Show(this,
                        SkylineResources.SkylineWindow_SaveDocumentBeforeImportingResults,
                        MessageBoxButtons.YesNoCancel))
            {
                case DialogResult.Yes:
                    return SaveDocument();
                case DialogResult.Cancel:
                    return false;
            }

            return true;
        }

        /// <summary>
        /// If the Transition Full Scan settings are such that the time window for extracting
        /// chromatograms depends on a set of replicates, then this function shows the
        /// ChooseSchedulingReplicatesDlg.
        /// Returns false if the user cancels the dialog, or cannot import chromatograms.
        /// </summary>
        public bool CheckRetentionTimeFilter(SrmDocument document, AuditLogEntryCreatorList creatorList)
        {
            var settings = document.Settings;
            var fullScan = settings.TransitionSettings.FullScan;
            if (!fullScan.IsEnabled)
            {
                return true;
            }
            if (fullScan.RetentionTimeFilterType != RetentionTimeFilterType.scheduling_windows)
            {
                return true;
            }
            if (!fullScan.IsEnabledMsMs && !document.MoleculeTransitions.Any(transition => transition.IsMs1))
            {
                return true;
            }
            var prediction = settings.PeptideSettings.Prediction;
            if (prediction.RetentionTime != null && prediction.RetentionTime.IsAutoCalculated)
            {
                return true;
            }
            bool anyImportedResults = settings.HasResults && settings.MeasuredResults.Chromatograms.Any();
            bool canChooseReplicatesForCalibration = anyImportedResults &&
                                                        (prediction.UseMeasuredRTs ||
                                                         prediction.RetentionTime != null &&
                                                         prediction.RetentionTime.IsAutoCalculated);
            if (null == prediction.RetentionTime)
            {
                // If there are any explicit retention times assume this filtering will be meaningful
                if (document.Molecules.Any(m => m.ExplicitRetentionTime != null))
                    return true;

                if (!prediction.UseMeasuredRTs || !anyImportedResults)
                {
                    MessageDlg.Show(this, Resources.SkylineWindow_CheckRetentionTimeFilter_NoPredictionAlgorithm);
                    return false;
                }
            }
            else if (!prediction.RetentionTime.IsUsable)
            {
                if (!canChooseReplicatesForCalibration)
                {
                    if (MultiButtonMsgDlg.Show(this, SkylineResources.SkylineWindow_CheckRetentionTimeFilter_NoReplicatesAvailableForPrediction,
                        MessageBoxButtons.OKCancel) == DialogResult.Cancel)
                    {
                        return false;
                    }
                }
            }
            if (!canChooseReplicatesForCalibration)
            {
                return true;
            }
            using (var dlg = new ChooseSchedulingReplicatesDlg(this))
            {
                var ok = dlg.ShowDialog(this) == DialogResult.OK;
                if(ok)
                    creatorList.Add(dlg.FormSettings.EntryCreator);
                return ok;
            }
        }

        private static IEnumerable<Target> CheckMissingIrtPeptides(SrmDocument document)
        {
            var existingPeptides = new LibKeyIndex(document.Molecules.Select(pep=>new LibKey(pep.ModifiedTarget, Adduct.EMPTY).LibraryKey));
            return RCalcIrt.IrtPeptides(document)
                .Where(target => !existingPeptides.ItemsMatching(new LibKey(target, Adduct.EMPTY).LibraryKey, false).Any());
        }

        public SrmDocument ImportResults(SrmDocument doc, List<KeyValuePair<string, MsDataFileUri[]>> namedResults, string optimize)
        {

            OptimizableRegression optimizationFunction = doc.Settings.TransitionSettings.Prediction.GetOptimizeFunction(optimize);

            if (namedResults.Count == 1)
                return ImportResults(doc, namedResults[0].Key, namedResults[0].Value, optimizationFunction);

            // Add all chosen files as separate result sets.
            var results = doc.Settings.MeasuredResults;
            var listChrom = new List<ChromatogramSet>();
            if (results != null)
                listChrom.AddRange(results.Chromatograms);

            foreach (var namedResult in namedResults)
            {
                string nameResult = namedResult.Key;

                // Skip results that have already been loaded.
                if (GetChromatogramByName(nameResult, results) != null)
                    continue;

                // Delete caches that will be overwritten
                FileEx.SafeDelete(ChromatogramCache.FinalPathForName(DocumentFilePath, nameResult));

                listChrom.Add(new ChromatogramSet(nameResult, namedResult.Value, Annotations.EMPTY, optimizationFunction));
            }

            var arrayChrom = listChrom.ToArray();
            if (arrayChrom.Length == 0)
            {
                results = null;
            }
            else
            {
                if (results == null)
                {
                    results = new MeasuredResults(arrayChrom);
                }
                else
                {
                    results = results.ChangeChromatograms(arrayChrom);
                }
            }

            if (results != null && Program.DisableJoining)
                results = results.ChangeIsJoiningDisabled(true);

            return doc.ChangeMeasuredResults(results);
        }

        private SrmDocument ImportResults(SrmDocument doc, string nameResult, IEnumerable<MsDataFileUri> dataSources,
            OptimizableRegression optimizationFunction)
        {
            var results = doc.Settings.MeasuredResults;
            var chrom = GetChromatogramByName(nameResult, results);
            if (chrom == null)
            {
                // If the chromatogram, is not in the current set, then delete the cache
                // file to make sure it is not on disk before starting.
                FileEx.SafeDelete(ChromatogramCache.FinalPathForName(DocumentFilePath, nameResult), true);

                chrom = new ChromatogramSet(nameResult, dataSources, Annotations.EMPTY, optimizationFunction);

                if (results == null)
                    results = new MeasuredResults(new[] {chrom});
                else
                {
                    // Add the new result to the end.
                    var listChrom = new List<ChromatogramSet>(results.Chromatograms) {chrom};
                    results = results.ChangeChromatograms(listChrom.ToArray());
                }
            }
            else
            {
                // Append to an existing chromatogram set
                var dataFilePaths = new List<MsDataFileUri>(chrom.MSDataFilePaths);
                foreach (var sourcePath in dataSources)
                {
                    if (!dataFilePaths.Contains(sourcePath))
                        dataFilePaths.Add(sourcePath);
                }
                // If no new paths added, just return without changing.
                if (dataFilePaths.Count == chrom.FileCount)
                    return doc;

                int replaceIndex = results.Chromatograms.IndexOf(chrom);
                var arrayChrom = results.Chromatograms.ToArray();
                arrayChrom[replaceIndex] = chrom.ChangeMSDataFilePaths(dataFilePaths);

                results = results.ChangeChromatograms(arrayChrom);
            }

            if (results != null && Program.DisableJoining)
                results = results.ChangeIsJoiningDisabled(true);

            return doc.ChangeMeasuredResults(results);
        }

        private static ChromatogramSet GetChromatogramByName(string name, MeasuredResults results)
        {
            return (results == null ? null :
                results.Chromatograms.FirstOrDefault(set => Equals(name, set.Name)));
        }

        public void ManageResults()
        {
            var documentUI = DocumentUI;
            if (!documentUI.Settings.HasResults && !documentUI.Settings.HasDocumentLibrary)
            {
                MessageDlg.Show(this, SkylineResources.SkylineWindow_ManageResults_The_document_must_contain_mass_spec_data_to_manage_results_);
                return;                
            }

            using (ManageResultsDlg dlg = new ManageResultsDlg(this, _libraryManager))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    // Remove from the cache chromatogram data to be reimported.  This done before changing
                    // anything else to avoid making other changes to the results cause cache changes before
                    // the document is saved.
                    try
                    {
                        ReimportChromatograms(documentUI, dlg.ReimportChromatograms);
                    }
                    catch (Exception exception)
                    {
                        MessageDlg.ShowWithException(this, SkylineResources.SkylineWindow_ManageResults_A_failure_occurred_attempting_to_reimport_results, exception);
                    }

                    // And update the document to reflect real changes to the results structure
                    ModifyDocument(SkylineResources.SkylineWindow_ManageResults_Manage_results, doc =>
                    {
                        if (dlg.IsRemoveAllLibraryRuns)
                        {
                            doc = doc.ChangeSettings(doc.Settings.ChangePeptideLibraries(lib =>
                            {
                                var libSpecs = new List<LibrarySpec>(lib.LibrarySpecs);
                                var libs = new List<Library>(lib.Libraries);
                                for (int i = 0; i < libSpecs.Count; i++)
                                {
                                    if (libSpecs[i].IsDocumentLibrary || libSpecs[i] is MidasLibSpec)
                                    {
                                        libSpecs.RemoveAt(i);
                                        libs.RemoveAt(i);
                                    }
                                }
                                return lib.ChangeDocumentLibrary(false)
                                          .ChangeLibraries(libSpecs.ToArray(), libs.ToArray());
                            }));
                        }
                        else if (dlg.LibraryRunsRemovedList.Count > 0)
                        {
                            var releaseLibraries = false;
                            BiblioSpecLiteLibrary docBlib;
                            if (DocumentUI.Settings.PeptideSettings.Libraries.TryGetDocumentLibrary(out docBlib))
                            {
                                try
                                {
                                    docBlib.DeleteDataFiles(dlg.LibraryRunsRemovedList.ToArray(), this);
                                    releaseLibraries = true;
                                }
                                catch (Exception x)
                                {
                                    throw new IOException(TextUtil.LineSeparate(SkylineResources.SkylineWindow_ManageResults_Failed_to_remove_library_runs_from_the_document_library_, x.Message));
                                }
                            }

                            foreach (var midasLib in DocumentUI.Settings.PeptideSettings.Libraries.MidasLibraries)
                            {
                                try
                                {
                                    midasLib.RemoveResultsFiles(dlg.LibraryRunsRemovedList.ToArray());
                                    releaseLibraries = true;
                                }
                                catch (Exception x)
                                {
                                    throw new IOException(TextUtil.LineSeparate(SkylineResources.SkylineWindow_ManageResults_Failed_to_remove_library_runs_from_the_MIDAS_library_, x.Message));
                                }
                            }

                            if (releaseLibraries)
                            {
                                var libSpecs = dlg.DocumentLibrarySpecs.ToArray();
                                var libSpecNames = libSpecs.Select(libSpec => libSpec.Name);
                                _libraryManager.ReleaseLibraries(libSpecs);
                                var settings = doc.Settings.ChangePeptideLibraries(lib =>
                                {
                                    var listLib = new List<Library>(lib.Libraries);
                                    var i = lib.LibrarySpecs.IndexOf(spec => libSpecNames.Contains(spec.Name));
                                    if (i != -1)
                                        listLib[i] = null;
                                    return lib.ChangeLibraries(listLib);
                                });
                                doc = doc.ChangeSettings(settings);
                            }
                        }

                        var results = doc.Settings.MeasuredResults;
                        var listChrom = dlg.Chromatograms.ToArray();
                        if (results == null && listChrom.Length == 0)
                            return doc;

                        // Set HasMidasSpectra = false for file infos
                        listChrom = MidasLibrary.UnflagFiles(listChrom, dlg.LibraryRunsRemovedList.Select(Path.GetFileName)).ToArray();

                        if (ArrayUtil.ReferencesEqual(results?.Chromatograms, listChrom))
                            return doc;

                        MeasuredResults resultsNew = null;
                        if (listChrom.Length > 0)
                        {
                            if (results == null)
                                resultsNew = new MeasuredResults(listChrom);
                            else
                                resultsNew = results.ChangeChromatograms(listChrom.ToArray());
                        }
                        doc = doc.ChangeMeasuredResults(resultsNew);
                        doc.ValidateResults();

                        return doc;
                    }, dlg.FormSettings.EntryCreator.Create);

                    // Modify document will have closed the streams by now.  So, it is safe to delete the files.
                    if (dlg.IsRemoveAllLibraryRuns)
                    {
                        try
                        {
                            string docLibPath = BiblioSpecLiteSpec.GetLibraryFileName(DocumentFilePath);
                            FileEx.SafeDelete(docLibPath);

                            string redundantDocLibPath = BiblioSpecLiteSpec.GetRedundantName(docLibPath);
                            FileEx.SafeDelete(redundantDocLibPath);

                            string midasLibPath = MidasLibSpec.GetLibraryFileName(DocumentFilePath);
                            FileEx.SafeDelete(midasLibPath);
                        }
                        catch (FileEx.DeleteException deleteException)
                        {
                            MessageDlg.ShowException(this, deleteException);
                        }
                    }
                }
            }
        }

        public void ReimportChromatograms(SrmDocument document, IEnumerable<ChromatogramSet> chromatogramSets)
        {
            var setReimport = new HashSet<ChromatogramSet>(chromatogramSets);
            if (setReimport.Count == 0)
                return;

            new LongOperationRunner
                {
                    ParentControl = this,
                    JobTitle = SkylineResources.SkylineWindow_ReimportChromatograms_Reimporting_chromatograms
                }
                .Run(longWaitBroker =>
                {
                    // Remove all replicates to be re-imported
                    var results = document.Settings.MeasuredResults;
                    var chromRemaining = results.Chromatograms.Where(chrom => !setReimport.Contains(chrom)).ToArray();
                    MeasuredResults resultsNew = results.ChangeChromatograms(chromRemaining);
                    if (chromRemaining.Length > 0)
                    {
                        // Optimize the cache using this reduced set to remove their data from the cache
                        try
                        {
                            resultsNew = resultsNew.OptimizeCache(DocumentFilePath, _chromatogramManager.StreamManager,
                                longWaitBroker);
                        }
                        catch (Exception ex)
                        {
                            var message = string.Format(SkylineResources.SkylineWindow_ReimportChromatograms_Error_updating_file___0___,
                                ChromatogramCache.FinalPathForName(DocumentFilePath, null));
                            MessageDlg.ShowWithException(this, message, ex);
                            return;
                        }
                    }
                    else
                    {
                        // Or remove the cache entirely, if everything is being reimported
                        foreach (var readStream in results.ReadStreams)
                            readStream.CloseStream();

                        string cachePath = ChromatogramCache.FinalPathForName(DocumentFilePath, null);
                        try
                        {
                            FileEx.SafeDelete(cachePath);
                        }
                        catch (Exception ex)
                        {
                            MessageDlg.ShowException(this, ex);
                            return;
                        }
                    }
                    // Restore the original set unchanged
                    resultsNew = resultsNew.ChangeChromatograms(results.Chromatograms);

                    // Update the document without adding an undo record, because the only information
                    // to change should be cache related.
                    SrmDocument docNew, docCurrent;
                    do
                    {
                        docCurrent = Document;
                        docNew = docCurrent.ChangeMeasuredResults(resultsNew);
                        if (chromRemaining.Length == 0)
                        {
                            docNew = docNew.ForgetOriginalMoleculeTargets();
                        }
                    } while (!SetDocument(docNew, docCurrent));
                });
        }
    
        private void importPeptideSearchMenuItem_Click(object sender, EventArgs e)
        {
            ShowImportPeptideSearchDlg();
        }

        private void encyclopeDiaSearchMenuItem_Click(object sender, EventArgs e)
        {
            ShowEncyclopeDiaSearchDlg();
        }

        private void diannSearchMenuItem_Click(object sender, EventArgs e)
        {
            ShowDiannSearchDlg();
        }

        private void ospreySearchMenuItem_Click(object sender, EventArgs e)
        {
            ShowOspreySearchDlg();
        }

        private void importFeatureDetectionMenuItem_Click(object sender, EventArgs e)
        {
            ShowFeatureDetectionDlg();
        }

        private void runPeptideSearchToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ShowRunPeptideSearchDlg();
        }

        public void ShowImportPeptideSearchDlg(PeptideSearchWizardDlg.Workflow? workflowType)
        {
            if (!CheckDocumentExists(SkylineResources.SkylineWindow_ShowImportPeptideSearchDlg_You_must_save_this_document_before_importing_a_peptide_search_))
            {
                return;
            }
            else if (!Document.IsLoaded)
            {
                MessageDlg.Show(this, SkylineResources.SkylineWindow_ShowImportPeptideSearchDlg_The_document_must_be_fully_loaded_before_importing_a_peptide_search_);
                return;
            }

            using (var dlg = new ImportPeptideSearchDlg(this, _libraryManager, workflowType))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    // Nothing to do; the dialog does all the work.
                }
            }
        }

        public void ShowRunPeptideSearchDlg()
        {
            ShowRunPeptideSearchDlg(null);
        }

        /// <param name="directDiaSearchEngine">An engine to search DIA spectra with directly, preselected; null for none</param>
        private void ShowRunPeptideSearchDlg(SearchEngine? directDiaSearchEngine)
        {
            if (!CheckDocumentExists(SkylineResources.SkylineWindow_ShowRunPeptideSearchDlg_You_must_save_this_document_before_running_a_peptide_search_))
            {
                return;
            }
            else if (!Document.IsLoaded)
            {
                MessageDlg.Show(this, SkylineResources.SkylineWindow_ShowRunPeptideSearchDlg_The_document_must_be_fully_loaded_before_running_a_peptide_search_);
                return;
            }

            using (var dlg = new RunPeptideSearchDlg(this, _libraryManager, null))
            {
                dlg.Text = SkylineResources.SkylineWindow_ShowRunPeptideSearchDlg_Run_Peptide_Search;
                if (directDiaSearchEngine.HasValue)
                    dlg.PreselectDirectDiaSearch(directDiaSearchEngine.Value);
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    // Nothing to do; the dialog does all the work.
                }
            }
        }

        public void ShowImportPeptideSearchDlg()
        {
            ShowImportPeptideSearchDlg(null);
        }

        public void ShowEncyclopeDiaSearchDlg()
        {
            KoinaUIHelpers.CheckKoinaSettings(this, this);
            if (!KoinaHelpers.KoinaSettingsValid)
            {
                return;
            }
            if (!CheckDocumentExists(SkylineResources.SkylineWindow_ShowImportPeptideSearchDlg_You_must_save_this_document_before_importing_a_peptide_search_))
            {
                return;
            }
            else if (!Document.IsLoaded)
            {
                MessageDlg.Show(this, SkylineResources.SkylineWindow_ShowImportPeptideSearchDlg_The_document_must_be_fully_loaded_before_importing_a_peptide_search_);
                return;
            }

            using (var dlg = new EncyclopeDiaSearchDlg(this, _libraryManager))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    // Nothing to do; the dialog does all the work.
                }
            }
        }

        /// <summary>
        /// Opens Run Peptide Search set up to search DIA spectra with DIA-NN.
        /// </summary>
        public void ShowDiannSearchDlg()
        {
            ShowRunPeptideSearchDlg(SearchEngine.DIANN);
        }

        /// <summary>
        /// Opens Run Peptide Search set up to search DIA spectra with Osprey.
        /// </summary>
        public void ShowOspreySearchDlg()
        {
            ShowRunPeptideSearchDlg(SearchEngine.Osprey);
        }

        public void ShowFeatureDetectionDlg()
        {
            if (!CheckDocumentExists(SkylineResources.SkylineWindow_ShowImportPeptideSearchDlg_You_must_save_this_document_before_performing_feature_detection_))
            {
                return;
            }
            else if (!Document.IsLoaded)
            {
                MessageDlg.Show(this, SkylineResources.SkylineWindow_ShowImportPeptideSearchDlg_The_document_must_be_fully_loaded_before_performing_feature_detection_);
                return;
            }

            using (var dlg = new RunPeptideSearchDlg(this, _libraryManager, PeptideSearchWizardDlg.Workflow.feature_detection))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    // Nothing to do; the dialog does all the work.
                }
            }
        }

        private bool CheckDocumentExists(String errorMsg)
        {
            if (string.IsNullOrEmpty(DocumentFilePath))
            {
                if (MultiButtonMsgDlg.Show(this,errorMsg,Resources.OK) == DialogResult.Cancel)
                    return false;
                if (!SaveDocument())
                    return false;
            }

            return true;
        }

        public bool HasRegisteredArdiaAccount =>
            Settings.Default.RemoteAccountList.Any(account => account.AccountType == RemoteAccountType.ARDIA);

        private void ardiaPublishMenuItem_Click(object sender, EventArgs e)
        {
            PublishToArdia();
        }

        // BUG: Removing RemoteAccounts using EditRemoteAccountsDlg may unexpectedly leave registered Ardia accounts intact?
        // CONSIDER: revisit testing credentials for an Ardia account and prompting for login if needed
        public void PublishToArdia()
        {
            Assume.IsTrue(HasRegisteredArdiaAccount, @"Expected to find a registered Ardia account but found none");

            // Document must be fully loaded before it can be published
            if (!DocumentUI.IsLoaded)
            {
                MessageDlg.Show(this, SkylineResources.SkylineWindow_ShowPublishDlg_The_document_must_be_fully_loaded_before_it_can_be_uploaded_);
                return;
            }

            // Document must be saved before it can be published
            if (string.IsNullOrEmpty(DocumentFilePath))
            {
                if (MultiButtonMsgDlg.Show(this, SkylineResources.SkylineWindow_ShowPublishDlg_The_document_must_be_saved_before_it_can_be_uploaded_,
                        MessageBoxButtons.OKCancel) == DialogResult.Cancel)
                    return;

                if (!SaveDocumentAs())
                    return;
            }

            try
            {
                var ardiaAccount = Settings.Default.RemoteAccountList.GetAccountsOfType(RemoteAccountType.ARDIA).Cast<ArdiaAccount>().ToList()[0];
                var documentFormat = GetFileFormatOnDisk();

                using var publishDlg = new PublishDocumentDlgArdia(this, ardiaAccount, DocumentFilePath, documentFormat);
                if (publishDlg.ShowDialog(this) == DialogResult.Cancel)
                {
                    return;
                }

                var cacheVersion = SkylineVersion.SupportedForSharing().FirstOrDefault();
                using var shareTypeDlg = new ShareTypeDlg(Document, DocumentFilePath, GetFileFormatOnDisk(), cacheVersion);
                if (shareTypeDlg.ShowDialog(this) == DialogResult.Cancel)
                {
                    return;
                }

                var archiveFileName = publishDlg.FileName;

                // CONSIDER: move TemporaryDirectory to CommonMsData so it's available to SrmDocumentArchive
                // TemporaryDirectory automatically cleans up .zip files uploaded to Ardia
                using var archiveFileDir = new TemporaryDirectory(null, Path.GetFileNameWithoutExtension(archiveFileName));

                var srmDocumentArchive = SrmDocumentArchive.Create(archiveFileDir.DirPath, archiveFileName);

                var shareType = shareTypeDlg.ShareType;
                if (ShareDocument(srmDocumentArchive.ArchiveFilePath, shareType, false, publishDlg.MaxPartSize))
                {
                    // NB: this must be called *after* ShareDocument so the archive has been created and 1 or more
                    //     parts are available locally
                    srmDocumentArchive.Init();
                    
                    publishDlg.Upload(this, srmDocumentArchive);
                }
            }
            catch (Exception e)
            {
                ExceptionUtilUI.DisplayOrReportException(this, e);
            }
        }

        private void publishMenuItem_Click(object sender, EventArgs e)
        {
            ShowPublishDlg(null);
        }

        /// <summary>
        /// Helps the user register or set up a server if the settings have no Panorama server with a user account.
        /// Returns false if there still is none.
        /// </summary>
        public bool EnsurePanoramaServerWithAccount(Form owner, string noServersMessage)
        {
            var servers = Settings.Default.ServerList;
            if (servers.Count == 0)
            {
                DialogResult buttonPress = MultiButtonMsgDlg.Show(
                    owner,
                    TextUtil.LineSeparate(
                        noServersMessage,
                        Resources.SkylineWindow_ShowPublishDlg_Press_Register_to_register_for_a_project_on_PanoramaWeb_,
                        SkylineResources.SkylineWindow_ShowPublishDlg_Press_Continue_to_use_the_server_of_your_choice_),
                    SkylineResources.SkylineWindow_ShowPublishDlg_Register, SkylineResources.SkylineWindow_ShowPublishDlg_Continue,
                    true);
                if (buttonPress == DialogResult.Cancel)
                    return false;

                object tag = null;
                if (buttonPress == DialogResult.Yes)
                {
                    // person intends to register                   
                    WebHelpers.OpenLink(owner, @"https://panoramaweb.org/signup.url"); 
                    tag = true;
                }

                var serverPanoramaWeb = new Server(PanoramaUtil.PANORAMA_WEB, string.Empty, string.Empty);
                var newServer = servers.EditItem(owner, serverPanoramaWeb, null, tag);
                if (newServer == null)
                    return false;

                Settings.Default.ServerList = servers = servers.ChangeAdd(newServer);
            }
            if (!servers.Any(server => server.HasUserAccount())) // None of the servers have a user account
            {
                DialogResult buttonPress = MultiButtonMsgDlg.Show(
                    owner,
                    TextUtil.LineSeparate(
                        Resources.SkylineWindow_ShowPublishDlg_There_are_no_Panorama_servers_with_a_user_account__To_upload_documents_to_a_server_a_user_account_is_required_,
                        string.Empty,
                        SkylineResources.SkylineWindow_ShowPublishDlg_Press__Edit_existing__to_add_user_account_information_for_an_existing_server_,
                        SkylineResources.SkylineWindow_OpenFromPanorama_Press__Add__to_add_a_new_server_),
                    SkylineResources.SkylineWindow_ShowPublishDlg_Edit_existing, SkylineResources.SkylineWindow_Add,
                    true);
                if (buttonPress == DialogResult.Cancel)
                    return false;

                if (buttonPress == DialogResult.Yes)
                {
                    // User intends to edit an existing server
                    if (servers.Count == 1)
                    {
                        var anonymousServer = servers[0];
                        var editedServer = servers.AddCredentials(owner, anonymousServer, servers);
                        if (editedServer == null)
                            return false;

                        if (!editedServer.HasUserAccount())
                        {
                            var alertDlg = new AlertDlg(SkylineResources.SkylineWindow_ShowPublishDlg_Document_cannot_be_uploaded_to_a_Panorama_server_without_a_user_account_, MessageBoxButtons.OK);
                            alertDlg.ShowAndDispose(owner);
                            return false;
                        }
                        Settings.Default.ServerList = servers = servers.ChangeItemAt(0, editedServer); // Replace with edited server
                    }
                    else
                    {
                        ShowToolOptionsUI(owner, ToolOptionsUI.TABS.Panorama);
                        return false;
                    }
                }
                else
                {
                    // User wants to add a new server
                    var newServer = servers.AddServerWithAccount(owner, servers);
                    if (newServer == null)
                        return false;

                    if (!newServer.HasUserAccount())
                    {
                        var alertDlg = new AlertDlg(SkylineResources.SkylineWindow_ShowPublishDlg_Document_cannot_be_uploaded_to_a_Panorama_server_without_a_user_account_, MessageBoxButtons.OK);
                        alertDlg.ShowAndDispose(owner);
                        return false;
                    }
                    Settings.Default.ServerList = servers = servers.ChangeAdd(newServer);
                }
            }
            return true;
        }

        public void ShowPublishDlg(IPanoramaPublishClient publishClient)
        {
            var document = DocumentUI;
            if (!document.IsLoaded)
            {
                MessageDlg.Show(this, SkylineResources.SkylineWindow_ShowPublishDlg_The_document_must_be_fully_loaded_before_it_can_be_uploaded_);
                return;
            }

            string fileName = DocumentFilePath;
            if (string.IsNullOrEmpty(fileName))
            {
                if (MultiButtonMsgDlg.Show(this, SkylineResources.SkylineWindow_ShowPublishDlg_The_document_must_be_saved_before_it_can_be_uploaded_,
                    MessageBoxButtons.OKCancel) == DialogResult.Cancel)
                    return;

                if (!SaveDocumentAs())
                    return;

                fileName = DocumentFilePath;
            }

            if (!PanoramaUtil.LabKeyAllowedFileName(fileName, out var error))
            {
                MessageDlg.Show(this, TextUtil.LineSeparate(
                    string.Format(SkylineResources.SkylineWindow_ShowPublishDlg__0__is_not_a_valid_file_name_for_uploading_to_Panorama_, Path.GetFileName(fileName)),
                    string.Format(Resources.Error___0_, error)));
                return;
            }

            // Issue 866: Provide option in Skyline to upload a minimized library to Panorama
            // Save the document but only if it is "dirty". If the user is uploading an older document with a newer
            // version of Skyline they may want to preserve the version in the .sky file. The version is preserved only with a 
            // "complete" share, however. 
            if (Dirty)
            {
                SaveDocument();
            }

            if (!EnsurePanoramaServerWithAccount(this, SkylineResources.SkylineWindow_ShowPublishDlg_There_are_no_Panorama_servers_to_upload_to))
                return;
            var servers = Settings.Default.ServerList;

            // if the document has a saved uri prompt user for action, check servers, and permissions, then publish
            // if something fails in the attempt to publish to the saved uri will bring up the usual PublishDocumentDlgBase
            var panoramaSavedUri = document.Settings.DataSettings.PanoramaPublishUri;
            var publishToSaveUri = DialogResult.No; // Default to asking the user where to upload
            if (panoramaSavedUri != null && !string.IsNullOrEmpty(panoramaSavedUri.ToString()))
            {
                try
                {
                    publishToSaveUri = PublishToSavedUri(publishClient, panoramaSavedUri, fileName, servers);
                }
                catch (Exception e)
                {
                    ExceptionUtilUI.DisplayOrReportException(this, e);
                    return;
                }
            }

            // if no uri was saved to publish to or user chose to view the dialog show the dialog
            if (publishToSaveUri == DialogResult.No)
            {
                var publishDocumentDlg = PublishDocumentDlgPanorama.Create(
                    this, servers, fileName, GetFileFormatOnDisk(), this, publishClient);

                if (publishDocumentDlg == null)
                    return; // User canceled or error during folder loading

                using (publishDocumentDlg)
                {
                    if (publishDocumentDlg.ShowDialog(this) == DialogResult.OK)
                    {
                        if (ShareDocument(publishDocumentDlg.FileName, publishDocumentDlg.ShareType))
                            publishDocumentDlg.Upload(this);
                    }
                }
            }
        }

        private DialogResult PublishToSavedUri(IPanoramaPublishClient publishClient, Uri panoramaSavedUri, string fileName,
            ServerList servers)
        {
            var message = TextUtil.LineSeparate(SkylineResources.SkylineWindow_PublishToSavedUri_This_file_was_last_uploaded_to___0_,
                SkylineResources.SkylineWindow_PublishToSavedUri_Upload_to_the_same_location_);
            var result = MultiButtonMsgDlg.Show(this, string.Format(message, panoramaSavedUri),
                MultiButtonMsgDlg.BUTTON_YES, MultiButtonMsgDlg.BUTTON_NO, true);
            switch (result)
            {
                case DialogResult.No: // User said "No" - show folder browser
                case DialogResult.Cancel: // User canceled - don't show folder browser
                    return result; 
            }

            var server = servers.FirstOrDefault(s => s.URI.Host.Equals(panoramaSavedUri.Host));
            if (server == null)
            {
                MessageDlg.Show(this, TextUtil.LineSeparate(
                    string.Format(SkylineResources.SkylineWindow_PublishToSavedUri_The_server__0__is_not_in_your_list_of_Panorama_servers_,
                        panoramaSavedUri.Host),
                    SkylineResources.SkylineWindow_PublishToSavedUri_Go_to_Tools___Options___Panorama_tab_to_add_the_server_to_your_settings_));
                // CONSIDER: We could offer to let them add the required server
                return DialogResult.Cancel;
            }

            // If we are given a test publish client use that, otherwise create the default client.
            publishClient ??= PublishDocumentDlgPanorama.GetDefaultPublishClient(server);

            // Get folder information with progress dialog (long operation, needs cancellation support)
            string serverRelativePath = GetServerRelativePathForSavedUri(publishClient, panoramaSavedUri, server);
            if (serverRelativePath == null)
                return DialogResult.Cancel;

            var cancelled = false;
            var shareType = publishClient.GetShareType(DocumentUI, DocumentFilePath, GetFileFormatOnDisk(), this, ref cancelled);
            if (cancelled)
                return DialogResult.Cancel;

            var zipFilePath = FileTimeEx.GetTimeStampedFileName(fileName);
            if (!ShareDocument(zipFilePath, shareType))
                return DialogResult.Cancel;

            publishClient.UploadSharedZipFile(this, zipFilePath, serverRelativePath);
            return DialogResult.Cancel;
        }

        /// <summary>
        /// Validates saved URI folder and returns the server-relative path for upload.
        /// Returns null if validation fails or user cancels.
        /// </summary>
        private string GetServerRelativePathForSavedUri(IPanoramaPublishClient publishClient, Uri panoramaSavedUri, PanoramaServer server)
        {
            JToken folders = null;
            var folderPath = panoramaSavedUri.AbsolutePath;
            var folderPathNoCtx = PanoramaServer.GetFolderPath(server, panoramaSavedUri); // get folder path without the context path
            var folderToQuery = folderPathNoCtx.TrimEnd('/').TrimStart('/');
            
            // Get folder information with progress dialog (can be slow, needs cancellation)
            using (var waitDlg = new LongWaitDlg())
            {
                waitDlg.Text = SkylineResources.SkylineWindow_PublishToSavedUri_Validating_saved_folder;
                var status = waitDlg.PerformWork(this, 800, progressMonitor =>
                {
                    // Set initial message with indeterminate progress
                    progressMonitor.UpdateProgress(new ProgressStatus(PanoramaClient.Properties.Resources.PanoramaFolderBrowser_InitializeServers_Requesting_remote_server_folders).ChangePercentComplete(-1));
                    folders = publishClient.PanoramaClient.GetInfoForFolders(folderToQuery, progressMonitor, new ProgressStatus());
                });
                
                if (status.IsCanceled)
                    return null; // User canceled
            }

            // Validate folder path matches
            // EscapeDataString is NOT the replacement here: folderPath is a URI AbsolutePath, so its
            // '/' separators have to survive escaping or the Contains match can never succeed.
            // Retiring this properly means building the comparison from Uri parts.
#pragma warning disable SYSLIB0013
            if (folders?[@"path"] == null || !folderPath.Contains(Uri.EscapeUriString(folders[@"path"].ToString())))
#pragma warning restore SYSLIB0013
                return null; // Folder path mismatch

            // Validate upload permissions
            if (!(PanoramaUtil.HasUploadPermissions(folders) && PanoramaUtil.HasTargetedMsModule(folders)))
                return null; // No upload permissions

            // Return the server-relative path for upload
            var serverRelativePath = folders[@"path"].ToString() + '/';
            return serverRelativePath.TrimStart('/');
        }


        private void exportAnnotationsMenuItem_Click(object sender, EventArgs e)
        {
            ShowExportAnnotationsDlg();
        }

        public void ShowExportAnnotationsDlg()
        {
            using (var exportAnnotationsDlg =
                new ExportAnnotationsDlg(new SkylineDataSchema(this, DataSchemaLocalizer.INVARIANT)))
            {
                exportAnnotationsDlg.ShowDialog(this);
            }
        }

        public void ImportAnnotations(string filename)
        {
            try
            {
                string warningMessage = null;
                lock (GetDocumentChangeLock())
                {
                    var originalDocument = Document;
                    ModifiedDocument newDocument = null;

                    using (var longWaitDlg = new LongWaitDlg(this))
                    {
                        longWaitDlg.PerformWork(this, 1000, progressMonitor =>
                        {
                            var documentAnnotations = new DocumentAnnotations(originalDocument);
                            using var fileStream = File.OpenRead(filename);
                            using var progressStream = new ProgressStream(fileStream);
                            progressStream.SetProgressMonitor(progressMonitor,
                                new ProgressStatus(SkylineResources.SkylineWindow_ImportAnnotations_Reading_annotations)
                                    .ChangePercentComplete(0), true);
                            newDocument = documentAnnotations.ReadAnnotationsFromStream(longWaitDlg.CancellationToken, filename, progressStream);
                            warningMessage = documentAnnotations.GetWarningMessage();
                        });
                    }
                    if (newDocument != null)
                    {
                        ModifyDocument(SkylineResources.SkylineWindow_ImportAnnotations_Import_Annotations,
                            DocumentModifier.FromResult(originalDocument, newDocument));
                    }
                }

                if (warningMessage != null)
                {
                    MessageDlg.Show(this, warningMessage, true);
                }
            }
            catch (Exception exception)
            {
                MessageDlg.ShowException(this, exception);
            }
            
        }

        public void ImportAnnotations(TextReader reader, MessageInfo messageInfo)
        {
            lock (GetDocumentChangeLock())
            {
                var originalDocument = Document;
                SrmDocument newDocument = null;
                using (var longWaitDlg = new LongWaitDlg(this))
                {
                    longWaitDlg.PerformWork(this, 1000, broker =>
                    {
                        var documentAnnotations = new DocumentAnnotations(originalDocument);
                        newDocument = documentAnnotations.ReadAnnotationsFromTextReader(broker.CancellationToken, reader);
                    });
                }
                if (newDocument != null)
                {
                    ModifyDocument(SkylineResources.SkylineWindow_ImportAnnotations_Import_Annotations, doc =>
                    {
                        if (!ReferenceEquals(doc, originalDocument))
                        {
                            throw new ApplicationException(Resources
                                .SkylineDataSchema_VerifyDocumentCurrent_The_document_was_modified_in_the_middle_of_the_operation_);
                        }
                        return newDocument;
                    }, docPair => AuditLogEntry.CreateSingleMessageEntry(messageInfo));
                }
            }
        }


        private void importAnnotationsMenuItem_Click(object sender, EventArgs e)
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.DefaultExt = TextUtil.EXT_CSV;
                dlg.Filter = TextUtil.FileDialogFiltersAll(TextUtil.FILTER_CSV);
                dlg.InitialDirectory = Settings.Default.ExportDirectory;
                if (dlg.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }
                ImportAnnotations(dlg.FileName);
            }
        }


        #region Functional Test Support

        public void ShowExportTransitionListDlg()
        {
            ShowExportMethodDialog(ExportFileType.List);
        }

        #endregion
    }
}
