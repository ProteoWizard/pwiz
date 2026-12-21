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
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace pwiz.Common.SystemUtil
{
    /// <summary>
    /// Lets a program that runs and exits, such as a command-line tool, tell its user that a
    /// newer version has been published without ever waiting on the network. A run reports
    /// from a small record kept for the user (<see cref="GetNewerVersion"/>), and brings the
    /// record up to date on a background thread when it has grown old
    /// (<see cref="RefreshInBackground"/>). A run that ends before the check does simply leaves
    /// the record as it was, and a later run checks again, so a newer version is reported on
    /// the run after the one that learned of it.
    ///
    /// The record holds the latest version seen, not whether it is newer, so that it stops
    /// applying by itself once the newer version is the one running.
    /// </summary>
    public class UpdateNotice
    {
        public const string RECORD_FILE_NAME = "update-check.json";
        private const string LATEST_PROPERTY = "latest";
        private const string CHECKED_PROPERTY = "checked";

        private readonly PublishedVersionChecker _checker;

        /// <param name="checker">What is published, and the version that is running.</param>
        /// <param name="recordFolder">A folder the user can write to, where the record is kept.</param>
        public UpdateNotice(PublishedVersionChecker checker, string recordFolder)
        {
            _checker = checker;
            RecordPath = Path.Combine(recordFolder, RECORD_FILE_NAME);
            CheckInterval = TimeSpan.FromDays(1);
            UtcNow = () => DateTime.UtcNow;
        }

        public string RecordPath { get; }

        /// <summary>
        /// How old the record gets before a run checks again.
        /// </summary>
        public TimeSpan CheckInterval { get; set; }

        /// <summary>
        /// The clock, for a test to move.
        /// </summary>
        public Func<DateTime> UtcNow { get; set; }

        /// <summary>
        /// The latest version the record knows of when it is newer than the one running,
        /// otherwise null. Reads only the record, never the network.
        /// </summary>
        public Version GetNewerVersion()
        {
            var latest = ReadRecord()?.Latest;
            if (latest == null || _checker.CurrentVersion == null || latest.CompareTo(_checker.CurrentVersion) <= 0)
                return null;
            return latest;
        }

        /// <summary>
        /// Whether the record is missing, unreadable or older than <see cref="CheckInterval"/>.
        /// </summary>
        public bool IsRefreshDue()
        {
            var record = ReadRecord();
            if (record == null)
                return true;
            var age = UtcNow() - record.Checked;
            // A record from the future, as after a clock change, is checked again too.
            return age < TimeSpan.Zero || age >= CheckInterval;
        }

        /// <summary>
        /// Starts a check when one is due and returns at once. The thread is a background
        /// thread, so it never keeps the process from exiting, and a check that fails for any
        /// reason, such as no network, changes nothing. Returns the thread, or null when no
        /// check was due.
        /// </summary>
        public Thread RefreshInBackground()
        {
            if (!IsRefreshDue())
                return null;
            var thread = new Thread(RefreshQuietly) { IsBackground = true, Name = @"Update check" };
            thread.Start();
            return thread;
        }

        /// <summary>
        /// Asks what is published and records it. Throws when the manifest cannot be read.
        /// A record that cannot be written is not an error: the next run checks again.
        /// </summary>
        public Version Refresh()
        {
            var published = _checker.DownloadPublishedVersion();
            WriteRecord(published);
            return published;
        }

        private void RefreshQuietly()
        {
            try
            {
                Refresh();
            }
            catch (Exception x)
            {
                // Nobody asked for this check, and being offline is an ordinary way for it to fail.
                Debug.WriteLine($@"Failed to check for an update: {x.Message}");
            }
        }

        private Record ReadRecord()
        {
            try
            {
                if (!File.Exists(RecordPath))
                    return null;
                var json = JObject.Parse(File.ReadAllText(RecordPath));
                var latest = Version.Parse(json.Value<string>(LATEST_PROPERTY));
                var checkedTime = DateTime.Parse(json.Value<string>(CHECKED_PROPERTY), CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
                return new Record(latest, checkedTime);
            }
            catch (Exception)
            {
                // Unreadable is the same as missing: a check replaces it.
                return null;
            }
        }

        /// <summary>
        /// Written whole under another name and then renamed, since many processes of one
        /// user, as on a cluster, may read and write the record at once.
        /// </summary>
        private void WriteRecord(Version latest)
        {
            string tempPath = RecordPath + @"." + Environment.ProcessId + @".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(RecordPath) ?? string.Empty);
                var json = new JObject
                {
                    { LATEST_PROPERTY, latest.ToString() },
                    { CHECKED_PROPERTY, UtcNow().ToString(@"o", CultureInfo.InvariantCulture) }
                };
                File.WriteAllText(tempPath, json.ToString());
                File.Move(tempPath, RecordPath, true);
            }
            catch (Exception)
            {
                // The record is only a cache. Without it the next run checks again.
                try
                {
                    File.Delete(tempPath);
                }
                catch (Exception)
                {
                    // Nothing more to do about a file that cannot be removed
                }
            }
        }

        private class Record
        {
            public Record(Version latest, DateTime checkedTime)
            {
                Latest = latest;
                Checked = checkedTime;
            }

            public Version Latest { get; }
            public DateTime Checked { get; }
        }
    }
}
