/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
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
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using pwiz.Common.SystemUtil;
using pwiz.PanoramaClient;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Controls.AuditLog;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DocSettings.Extensions;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestFunctional
{
    /// <summary>
    /// Saves of a document bound to a Panorama folder are recorded there, and opening the document compares it with
    /// what the folder recorded (21 CFR Part 11). The folder is played by <see cref="FakeAuditLogServer"/>.
    /// </summary>
    [TestClass]
    public class AuditLogPanoramaTest : AbstractFunctionalTestEx
    {
        private const string SERVER_URI = "https://part11.example.com/";
        private const string PART11_FOLDER = "Regulated";
        private const string OTHER_FOLDER = "Unregulated";
        private const string NOT_PART11_MESSAGE = "This folder is not set up for 21 CFR Part 11 audit logs";
        private const string SIGNER_NAME = "Test Signer";
        private FakeAuditLogServer _server;
        private AuditLogForm _auditLogForm;
        private int _recordedStateUpdates;

        [TestMethod]
        public void TestAuditLogPanorama()
        {
            TestFilesZip = "TestFunctional/AuditLogSavingTest.zip";
            RunFunctionalTest();
        }

        protected override void DoTest()
        {
            _server = new FakeAuditLogServer();
            RunUI(() => SkylineWindow.AuditLogRecorderFactory = () =>
                new AuditLogPanoramaRecorder(new[] { new PanoramaServer(new Uri(SERVER_URI), "user", "password") })
                {
                    ClientFactory = (server, folderPath) => new AuditLogPanoramaClient(server, folderPath)
                    {
                        RequestHelperFactory = () => _server
                    }
                });
            RunUI(() => SkylineWindow.AuditLogSignatureStatusChanged += (sender, args) => Interlocked.Increment(ref _recordedStateUpdates));
            OpenDocument("Rat_plasma.sky");
            var docPath = SkylineWindow.DocumentFilePath;

            VerifyRecordingStartsInAuditLogWindow();
            VerifySavesAreRecorded(docPath, out var olderCopyPath);
            VerifySignaturesAreShown(docPath);
            VerifyLatestDocumentMatchesRecord(docPath);
            VerifyUnreachableServerIsReported(docPath);
            VerifyOlderCopyIsReported(olderCopyPath);
            VerifyChangedDocumentIsReported(docPath);
            VerifyResetSettingsKeepRecording();
            VerifyRecordingStopsAndResumes(SkylineWindow.DocumentFilePath);
            VerifyOlderFormatCopyIsNotRecorded();
        }

        private void VerifyOlderFormatCopyIsNotRecorded()
        {
            // A copy shared for a Skyline that cannot record is not the record: it is not bound to the folder, and
            // its audit log uses the hashes that Skyline can check
            Assert.IsTrue(AuditLogPanoramaRecorder.IsBound(SkylineWindow.Document));
            var zipPath = TestFilesDir.GetTestPath("Rat_plasma_26_1.sky.zip");
            int requestCount = _server.RequestCount;
            RunDlg<ShareTypeDlg>(() => SkylineWindow.ShareDocument(zipPath), shareTypeDlg =>
            {
                shareTypeDlg.SelectedSkylineVersion = SkylineVersion.V26_1;
                shareTypeDlg.OkDialog();
            });
            RunUI(() => SkylineWindow.OpenSharedFile(zipPath));
            WaitForDocumentLoaded();
            var document = SkylineWindow.Document;
            Assert.IsFalse(AuditLogPanoramaRecorder.IsBound(document));
            Assert.IsFalse(File.ReadAllText(SkylineWindow.DocumentFilePath).Contains("audit_log_panorama_uri"));
            Assert.IsFalse(AuditLogHashAlgorithm.IsSha256(document.AuditLog.RootHash));
            Assert.IsTrue(document.AuditLog.AuditLogEntries.Enumerate().All(entry => !AuditLogHashAlgorithm.IsSha256(entry.Hash)));
            Assert.AreEqual(requestCount, _server.RequestCount);
        }

        private void VerifyRecordingStartsInAuditLogWindow()
        {
            RunUI(SkylineWindow.ShowAuditLog);
            _auditLogForm = WaitForOpenForm<AuditLogForm>();
            RunUI(() => _auditLogForm.FolderPickerFactory = servers => new PanoramaDirectoryPicker(servers.Single(), FolderJson()));

            // The server refuses a folder that is not set up for 21 CFR Part 11
            PickFolder(OTHER_FOLDER);
            var messageDlg = WaitForOpenForm<MessageDlg>();
            AssertEx.Contains(messageDlg.Message, NOT_PART11_MESSAGE);
            OkDialog(messageDlg, messageDlg.OkDialog);
            Assert.IsFalse(AuditLogPanoramaRecorder.IsBound(SkylineWindow.Document));

            var docBeforeBinding = SkylineWindow.Document;
            PickFolder(PART11_FOLDER);
            WaitForDocumentChange(docBeforeBinding);
            var dataSettings = SkylineWindow.Document.Settings.DataSettings;
            Assert.AreEqual(new Uri(SERVER_URI + "home/" + PART11_FOLDER), dataSettings.AuditLogPanoramaUri);
            Assert.IsTrue(dataSettings.AuditLogging);
            AssertNewestEntryType(nameof(AuditLogMessages.started_recording_on_panorama));
            // Turning audit logging off would end the record, so it must wait until recording stops
            var stopFirstDlg = ShowDialog<MessageDlg>(() => _auditLogForm.EnableAuditLogging(false));
            AssertEx.AreEqual(AuditLogStrings.AuditLogForm_EnableAuditLogging_This_document_s_audit_log_is_recorded_on_Panorama__Stop_recording_it_on_Panorama_before_turning_off_audit_logging_,
                stopFirstDlg.Message);
            OkDialog(stopFirstDlg, stopFirstDlg.OkDialog);
            Assert.IsTrue(SkylineWindow.Document.Settings.DataSettings.AuditLogging);
        }

        private static void AssertNewestEntryType(string expected)
        {
            Assert.AreEqual(expected, SkylineWindow.Document.AuditLog.AuditLogEntries.UndoRedo.MessageInfo.TypeName);
        }

        private void PickFolder(string folderName)
        {
            var picker = ShowDialog<PanoramaDirectoryPicker>(_auditLogForm.RecordOnPanorama);
            RunUI(() =>
            {
                Assert.IsTrue(picker.FolderBrowser.SelectNode(folderName));
                picker.OkDialog();
            });
            WaitForClosedForm(picker);
        }

        private static JToken FolderJson()
        {
            var home = new BaseTestPanoramaClient.PanoramaFolder(@"home");
            home.AddChild(new BaseTestPanoramaClient.PanoramaFolder(PART11_FOLDER));
            home.AddChild(new BaseTestPanoramaClient.PanoramaFolder(OTHER_FOLDER));
            return home.ToJson();
        }

        private void VerifyResetSettingsKeepRecording()
        {
            var boundSettings = SkylineWindow.Document.Settings.DataSettings;
            int entryCount = SkylineWindow.Document.AuditLog.AuditLogEntries.Count;
            RunUI(SkylineWindow.ResetDefaultSettings);
            WaitForDocumentLoaded();
            var dataSettings = SkylineWindow.Document.Settings.DataSettings;
            Assert.AreEqual(boundSettings.AuditLogPanoramaUri, dataSettings.AuditLogPanoramaUri);
            Assert.AreEqual(boundSettings.DocumentGuid, dataSettings.DocumentGuid);
            Assert.IsTrue(dataSettings.AuditLogging);
            // The log continues from what the folder holds
            Assert.IsTrue(SkylineWindow.Document.AuditLog.AuditLogEntries.Count > entryCount);
        }

        private void VerifyRecordingStopsAndResumes(string docPath)
        {
            // Opening documents may have replaced the Audit Log window
            RunUI(SkylineWindow.ShowAuditLog);
            _auditLogForm = WaitForOpenForm<AuditLogForm>();
            RunUI(() => _auditLogForm.FolderPickerFactory = servers => new PanoramaDirectoryPicker(servers.Single(), FolderJson()));
            int entryCount = SkylineWindow.Document.AuditLog.AuditLogEntries.Count;
            var confirmDlg = ShowDialog<MultiButtonMsgDlg>(_auditLogForm.StopRecordingOnPanorama);
            OkDialog(confirmDlg, confirmDlg.BtnYesClick);
            Assert.IsFalse(AuditLogPanoramaRecorder.IsBound(SkylineWindow.Document));

            // Stopping is itself an audit log entry, and later saves are not sent
            Assert.AreEqual(entryCount + 1, SkylineWindow.Document.AuditLog.AuditLogEntries.Count);
            AssertNewestEntryType(nameof(AuditLogMessages.stopped_recording_on_panorama));
            int requestCount = _server.RequestCount;
            RunUI(() => SkylineWindow.SaveDocument());
            Assert.AreEqual(requestCount, _server.RequestCount);

            // Recording again continues the same record, and the folder learns where the gap is
            var documentGuid = SkylineWindow.Document.Settings.DataSettings.DocumentGuid;
            var docBeforeBinding = SkylineWindow.Document;
            PickFolder(PART11_FOLDER);
            WaitForDocumentChange(docBeforeBinding);
            Assert.AreEqual(documentGuid, SkylineWindow.Document.Settings.DataSettings.DocumentGuid);
            AssertNewestEntryType(nameof(AuditLogMessages.started_recording_on_panorama));
            int anchorCount = _server.AnchorCount;
            SaveAndWaitForRecord(docPath, anchorCount + 1);
            CollectionAssert.AreEqual(new[] { "started", "stopped", "started" }, _server.RecordingChanges.ToArray());
        }

        private void VerifySavesAreRecorded(string docPath, out string olderCopyPath)
        {
            SaveAndWaitForRecord(docPath, 1);
            CollectionAssert.AreEqual(new[] { "started" }, _server.RecordingChanges.ToArray());
            olderCopyPath = CopyDocument(docPath, "Rat_plasma_older.sky");

            RunUI(() => SkylineWindow.ChangeSettings(SkylineWindow.DocumentUI.Settings.ChangePeptideFilter(
                filter => filter.ChangeExcludeNTermAAs(3)), true));
            // The stored defaults for new documents never bind them to the folder
            Assert.IsNull(Settings.Default.SrmSettingsList[0].DataSettings.AuditLogPanoramaUri);
            SaveAndWaitForRecord(docPath, 2);

            // Saving again without changes is recognized as the save the server already holds
            RunAndWaitForRecordedState(() => SkylineWindow.SaveDocument());
            Assert.AreEqual(3, _server.RequestCount);
            Assert.AreEqual(2, _server.AnchorCount);
        }

        private void VerifySignaturesAreShown(string docPath)
        {
            // A signature made on Panorama shows once Skyline reads the signatures again
            _server.SignLatest("Approved");
            RunAndWaitForRecordedState(SkylineWindow.RefreshAuditLogSignatureStatus);
            RunUI(() =>
            {
                var status = SkylineWindow.AuditLogSignatureStatus;
                Assert.IsFalse(status.ChangedSinceSigned);
                Assert.AreEqual("Approved", status.Signatures.Single().Meaning);
                Assert.AreEqual(status.ToString(), _auditLogForm.SignatureStatusText);
                AssertEx.Contains(_auditLogForm.SignatureStatusText, SIGNER_NAME);
            });

            // Any change leaves the signed state, before it is even saved
            RunUI(() => SkylineWindow.ChangeSettings(SkylineWindow.DocumentUI.Settings.ChangePeptideFilter(
                filter => filter.ChangeMaxPeptideLength(filter.MaxPeptideLength + 1)), true));
            RunUI(() =>
            {
                var status = SkylineWindow.AuditLogSignatureStatus;
                Assert.IsTrue(status.ChangedSinceSigned);
                Assert.AreEqual(status.ToString(), _auditLogForm.SignatureStatusText);
            });
            SaveAndWaitForRecord(docPath, 3);
            RunUI(() => Assert.IsTrue(SkylineWindow.AuditLogSignatureStatus.ChangedSinceSigned));

            // Opening a document changed since it was signed says so
            OpenDocumentNoWait(Path.GetFileName(docPath));
            VerifyMessage(AuditLogStrings.SkylineWindow_CheckRecordedAuditLog_This_document_has_changed_since_it_was_signed_on_Panorama___0_);

            // Signing the latest state makes the open document the signed state
            _server.SignLatest("Reviewed");
            RunAndWaitForRecordedState(SkylineWindow.RefreshAuditLogSignatureStatus);
            RunUI(() =>
            {
                var status = SkylineWindow.AuditLogSignatureStatus;
                Assert.IsFalse(status.ChangedSinceSigned);
                Assert.AreEqual("Reviewed", status.Signatures.Single().Meaning);
            });
        }

        /// <summary>
        /// Runs an action that sends to or reads from the folder, and waits until Skyline has taken in the answer.
        /// </summary>
        private void RunAndWaitForRecordedState(Action action)
        {
            int updates = Volatile.Read(ref _recordedStateUpdates);
            RunUI(action);
            WaitForCondition(() => Volatile.Read(ref _recordedStateUpdates) > updates);
        }

        private void SaveAndWaitForRecord(string docPath, int expectedAnchors)
        {
            RunAndWaitForRecordedState(() => SkylineWindow.SaveDocument());
            Assert.AreEqual(expectedAnchors, _server.AnchorCount);

            // The server holds every saved entry, chained from the start of the log
            Assert.IsTrue(AuditLogList.ReadFromFile(SrmDocument.GetAuditLogPath(docPath), out var savedLog));
            var savedHashes = savedLog.AuditLogEntries.Enumerate().Select(entry => entry.Hash.HashString).ToList();
            AssertEx.AreEqual(savedHashes.Count, _server.EntryCount);
            Assert.AreEqual(savedHashes.First(), _server.Latest.Value<string>("headEntryHash"));
            Assert.AreEqual(savedLog.DocumentHash.HashString, _server.Latest.Value<string>("documentHash"));
            var skydHash = _server.Latest.Value<string>("skydHash");
            Assert.IsNotNull(skydHash);
            Assert.AreEqual(AuditLogPanoramaRecorder.HashResultsFile(docPath), skydHash);
        }

        private void VerifyLatestDocumentMatchesRecord(string docPath)
        {
            // Entry hashes are read from the saved audit log, as when Skyline checks a document it opens
            OpenDocument(docPath);
            // A copy whose results file was changed outside Skyline, checked without opening it
            var changedResultsPath = CopyDocument(docPath, "Rat_plasma_changed_results.sky");
            var changedSkydPath = ChromatogramCache.FinalPathForName(changedResultsPath, null);
            File.WriteAllBytes(changedSkydPath, File.ReadAllBytes(changedSkydPath).Append((byte) 0).ToArray());
            RunUI(() =>
            {
                var document = SkylineWindow.DocumentUI;
                var recorded = SkylineWindow.AuditLogRecorderFactory().GetRecordedState(document);
                Assert.AreEqual(AuditLogRecordStatus.verified, AuditLogPanoramaRecorder.CheckDocument(document, docPath, recorded));
                Assert.AreEqual(AuditLogRecordStatus.results_changed, AuditLogPanoramaRecorder.CheckDocument(document, changedResultsPath, recorded));
            });
        }

        private void VerifyUnreachableServerIsReported(string docPath)
        {
            _server.Unreachable = true;
            // The check reports while the document is still loading, so wait for the message, not the document
            OpenDocumentNoWait(Path.GetFileName(docPath));
            VerifyMessage(AuditLogStrings.SkylineWindow_CheckRecordedAuditLog_This_document_s_audit_log_could_not_be_checked_against_the_state_recorded_on_Panorama_);
            _server.Unreachable = false;
        }

        private void VerifyOlderCopyIsReported(string olderCopyPath)
        {
            OpenDocumentNoWait(Path.GetFileName(olderCopyPath));
            VerifyMessage(AuditLogStrings.SkylineWindow_CheckRecordedAuditLog_This_document_does_not_contain_the_latest_state_of_its_audit_log_recorded_on_Panorama_on__0__by__1___It_may_be_an_older_copy__or_its_audit_log_may_have_been_changed_);
        }

        private void VerifyChangedDocumentIsReported(string docPath)
        {
            // Change the document outside Skyline, keeping its audit log
            var text = File.ReadAllText(docPath);
            var match = Regex.Match(text, "<peptide_filter .*start=\"3\"");
            Assert.IsTrue(match.Success);
            File.WriteAllText(docPath, text.Remove(match.Index + match.Length - 2, 1).Insert(match.Index + match.Length - 2, "4"));

            OpenDocumentNoWait(Path.GetFileName(docPath));
            var alert = WaitForOpenForm<AlertDlg>();
            OkDialog(alert, alert.ClickNo); // Do not describe the change
            VerifyMessage(AuditLogStrings.SkylineWindow_CheckRecordedAuditLog_This_document_does_not_match_the_state_recorded_on_Panorama_on__0__by__1___It_was_changed_after_it_was_last_saved_by_Skyline_);
        }

        private static void VerifyMessage(string expectedFormat)
        {
            var messageDlg = WaitForOpenForm<MessageDlg>();
            var formatIndex = expectedFormat.IndexOf(@"{0}", StringComparison.Ordinal);
            AssertEx.Contains(messageDlg.Message, formatIndex < 0 ? expectedFormat : expectedFormat.Substring(0, formatIndex));
            OkDialog(messageDlg, messageDlg.OkDialog);
            WaitForDocumentLoaded();
        }

        private string CopyDocument(string docPath, string copyName)
        {
            var copyPath = TestFilesDir.GetTestPath(copyName);
            File.Copy(docPath, copyPath);
            File.Copy(SrmDocument.GetAuditLogPath(docPath), SrmDocument.GetAuditLogPath(copyPath));
            File.Copy(ChromatogramCache.FinalPathForName(docPath, null), ChromatogramCache.FinalPathForName(copyPath, null));
            return copyPath;
        }

        /// <summary>
        /// Answers the two targetedms audit log actions the way the server does, from memory.
        /// </summary>
        private class FakeAuditLogServer : IRequestHelper
        {
            private readonly object _lock = new object();
            private readonly HashSet<string> _entryHashes = new HashSet<string>();
            private readonly List<JObject> _anchors = new List<JObject>();
            private readonly List<JObject> _signatures = new List<JObject>();
            private readonly List<string> _recordingChanges = new List<string>();
            private int _requestCount;

            public bool Unreachable { get; set; }

            public int RequestCount
            {
                get { lock (_lock) { return _requestCount; } }
            }

            public int AnchorCount
            {
                get { lock (_lock) { return _anchors.Count; } }
            }

            public int EntryCount
            {
                get { lock (_lock) { return _entryHashes.Count; } }
            }

            public JObject Latest
            {
                get { lock (_lock) { return _anchors.LastOrDefault(); } }
            }

            /// <summary>
            /// The recording changes Skyline marked on the entries recorded so far, in the order they were recorded.
            /// </summary>
            public IList<string> RecordingChanges
            {
                get { lock (_lock) { return _recordingChanges.ToList(); } }
            }

            public JObject Post(Uri uri, string postData, string messageOnError)
            {
                lock (_lock)
                {
                    var request = JObject.Parse(postData);
                    var requestEntries = ((JArray)request["entries"]).ToList();
                    var entries = requestEntries.Select(entry => entry.Value<string>("entryHash")).ToList();
                    bool hasNewEntries = entries.Any(hash => !_entryHashes.Contains(hash));
                    _recordingChanges.AddRange(requestEntries
                        .Where(entry => !_entryHashes.Contains(entry.Value<string>("entryHash")))
                        .Select(entry => entry.Value<string>("recording")).Where(change => change != null));
                    entries.ForEach(hash => _entryHashes.Add(hash));
                    var latest = _anchors.LastOrDefault();
                    bool alreadyRecorded = !hasNewEntries && latest != null &&
                                           Equals(latest.Value<string>("headEntryHash"), entries.Last()) &&
                                           Equals(latest.Value<string>("documentHash"), request.Value<string>("documentHash"));
                    if (!alreadyRecorded)
                    {
                        latest = new JObject
                        {
                            ["anchorId"] = _anchors.Count + 1,
                            ["headEntryHash"] = entries.Last(),
                            ["documentHash"] = request.Value<string>("documentHash"),
                            ["skydHash"] = request.Value<string>("skydHash"),
                            ["serverUser"] = "user@example.com",
                            ["serverUserDisplayName"] = "Test User",
                            ["serverTime"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
                        };
                        _anchors.Add(latest);
                    }
                    _requestCount++;
                    return new JObject(latest)
                    {
                        ["success"] = true,
                        ["alreadyAnchored"] = alreadyRecorded,
                        ["signatures"] = new JArray(_signatures)
                    };
                }
            }

            /// <summary>
            /// Signs the latest recorded state, as a user re-authenticated on Panorama does.
            /// </summary>
            public void SignLatest(string meaning)
            {
                lock (_lock)
                {
                    _signatures.Add(new JObject
                    {
                        ["anchorId"] = _anchors.Last()["anchorId"],
                        ["meaning"] = meaning,
                        ["signerDisplayName"] = SIGNER_NAME,
                        ["signer"] = "signer@example.com",
                        ["signedTime"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
                    });
                }
            }

            public JObject Get(Uri uri, string messageOnError = null)
            {
                if (Unreachable)
                    throw new PanoramaServerException(messageOnError);
                if (!uri.AbsolutePath.StartsWith(@"/home/" + PART11_FOLDER + @"/"))
                    throw new PanoramaServerException(NOT_PART11_MESSAGE);
                lock (_lock)
                {
                    return new JObject
                    {
                        ["success"] = true,
                        ["anchor"] = _anchors.LastOrDefault() ?? (JToken)JValue.CreateNull(),
                        ["signatures"] = new JArray(_signatures)
                    };
                }
            }

            public void SetProgressMonitor(IProgressMonitor progressMonitor, IProgressStatus progressStatus)
            {
            }

            public void Dispose()
            {
            }

            public JObject Post(Uri uri, NameValueCollection postData, string messageOnError = null)
            {
                throw new NotSupportedException();
            }

            public void DoRequest(Uri uri, string method, IDictionary<string, string> headers = null, string messageOnError = null)
            {
                throw new NotSupportedException();
            }

            public void RequestJsonResponse()
            {
            }

            public void AsyncUploadFile(Uri address, string method, string fileName, IDictionary<string, string> headers = null)
            {
                throw new NotSupportedException();
            }
        }
    }
}
