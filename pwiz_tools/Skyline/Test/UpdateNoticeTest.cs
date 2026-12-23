/*
 * Original author: Brendan MacLean <brendanx .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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
using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.SystemUtil;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTest
{
    /// <summary>
    /// Tests for <see cref="UpdateNotice"/>, which lets a command-line run report a newer
    /// published version from a record it keeps, without waiting on the network.
    /// </summary>
    [TestClass]
    public class UpdateNoticeTest : AbstractUnitTest
    {
        private const string INSTALL_URL = "https://skyline.example.org/software/";
        private const string PRODUCT_NAME = "Notice Test";
        private static readonly Version CURRENT_VERSION = new Version(3, 6, 1, 10171);
        private static readonly Version NEWER_VERSION = new Version(3, 6, 1, 10172);
        private static readonly Version NEWEST_VERSION = new Version(3, 7, 0, 10173);

        private PublishedVersionChecker _checker;
        private DateTime _now;

        [TestMethod]
        public void TestUpdateNotice()
        {
            _checker = new PublishedVersionChecker(PRODUCT_NAME, INSTALL_URL, CURRENT_VERSION);
            _now = new DateTime(2026, 12, 20, 8, 0, 0, DateTimeKind.Utc);
            var folder = Path.Combine(TestContext.GetTestResultsPath(), @"UpdateNotice");
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
            // The folder is not there yet: the first check makes it
            var notice = new UpdateNotice(_checker, folder) { UtcNow = () => _now };

            VerifyRecord(notice, null, true);

            // A check that cannot reach the manifest fails quietly in the background, and is
            // recorded as made, so the runs that follow do not each try again
            using (HttpClientTestHelper.SimulateHttp404())
            {
                var thread = notice.RefreshInBackground();
                Assert.IsNotNull(thread);
                Assert.IsTrue(thread.IsBackground);
                thread.Join();
                Assert.IsTrue(File.Exists(notice.RecordPath));
                VerifyRecord(notice, null, false);
                Assert.IsNull(notice.RefreshInBackground());
                AssertEx.ThrowsException<Exception>(() => notice.Refresh());
                VerifyRecord(notice, null, false);
                _now += notice.CheckInterval;
                VerifyRecord(notice, null, true);
            }

            // Nothing newer is published: recorded, but nothing to report
            using (Publish(CURRENT_VERSION))
            {
                notice.RefreshInBackground().Join();
            }
            VerifyRecord(notice, null, false);
            Assert.IsNull(notice.RefreshInBackground());

            // A newer version is published, and found only once the record has grown old
            using (Publish(NEWER_VERSION))
            {
                _now += notice.CheckInterval - TimeSpan.FromMinutes(1);
                Assert.IsNull(notice.RefreshInBackground());
                VerifyRecord(notice, null, false);
                _now += TimeSpan.FromMinutes(1);
                notice.RefreshInBackground().Join();
            }
            // Reported from the record, with nothing published to ask
            using (HttpClientTestHelper.SimulateHttp404())
            {
                VerifyRecord(notice, NEWER_VERSION, false);
                // Another process of the same user reads the same record
                VerifyRecord(new UpdateNotice(_checker, folder) { UtcNow = () => _now }, NEWER_VERSION, false);
                // Another product keeps its own record in the same folder
                var otherChecker = new PublishedVersionChecker(PRODUCT_NAME + @"-daily", INSTALL_URL, CURRENT_VERSION);
                var otherNotice = new UpdateNotice(otherChecker, folder) { UtcNow = () => _now };
                Assert.AreNotEqual(notice.RecordPath, otherNotice.RecordPath);
                VerifyRecord(otherNotice, null, true);

                // A check that fails keeps the version already known, and waits like any other
                _now += notice.CheckInterval;
                VerifyRecord(notice, NEWER_VERSION, true);
                AssertEx.ThrowsException<Exception>(() => notice.Refresh());
                VerifyRecord(notice, NEWER_VERSION, false);
            }

            // Any version is newer than a running version that is not known
            _checker.CurrentVersion = null;
            VerifyRecord(notice, NEWER_VERSION, false);

            // Once the newer version is the one running, the record no longer applies
            _checker.CurrentVersion = NEWER_VERSION;
            VerifyRecord(notice, null, false);
            using (Publish(NEWEST_VERSION))
            {
                Assert.AreEqual(NEWEST_VERSION, notice.Refresh());
            }
            VerifyRecord(notice, NEWEST_VERSION, false);

            // A record that cannot be read, or that is from the future, is checked again
            File.WriteAllText(notice.RecordPath, @"not json");
            VerifyRecord(notice, null, true);
            using (Publish(NEWEST_VERSION))
            {
                notice.Refresh();
            }
            VerifyRecord(notice, NEWEST_VERSION, false);
            _now -= TimeSpan.FromDays(2);
            VerifyRecord(notice, NEWEST_VERSION, true);

            // No temporary file is left beside the record, and one that a process left
            // behind long ago is removed by the next check
            Assert.AreEqual(1, Directory.GetFiles(folder).Length);
            string abandonedPath = notice.RecordPath + @".abandoned.tmp";
            File.WriteAllText(abandonedPath, string.Empty);
            File.SetLastWriteTimeUtc(abandonedPath, DateTime.UtcNow - TimeSpan.FromDays(1));
            using (Publish(NEWEST_VERSION))
            {
                notice.Refresh();
            }
            Assert.IsFalse(File.Exists(abandonedPath));
            Assert.AreEqual(1, Directory.GetFiles(folder).Length);
        }

        private static void VerifyRecord(UpdateNotice notice, Version expectedNewer, bool expectedDue)
        {
            Assert.AreEqual(expectedNewer, notice.GetNewerVersion());
            Assert.AreEqual(expectedDue, notice.IsRefreshDue());
        }

        /// <summary>
        /// Serves a manifest naming the version, with more in it than the version, as the
        /// release writes it, until the helper is disposed.
        /// </summary>
        private HttpClientTestHelper Publish(Version version)
        {
            string json = "{ \"format\": 1, \"" + PublishedVersionChecker.VERSION_PROPERTY + "\": \"" + version +
                          "\", \"releases\": [ { \"version\": \"" + version + "\", \"files\": [] } ] }";
            var manifestUri = _checker.ManifestUri;
            return new HttpClientTestHelper(new HttpClientTestBehavior
            {
                ResponseFactory = uri => Equals(uri, manifestUri) ? new MemoryStream(Encoding.UTF8.GetBytes(json)) : null
            });
        }
    }
}
