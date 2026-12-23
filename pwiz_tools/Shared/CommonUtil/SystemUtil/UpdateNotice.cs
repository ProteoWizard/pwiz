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
    /// applying by itself once the newer version is the one running. It also holds when a
    /// check was last started, whether or not it succeeded, so that a computer that cannot
    /// reach the server, or many processes started together, ask once in an interval and not
    /// once a run. A user who does not want to be told turns the notice off
    /// (<see cref="IsOff"/>), which the record remembers, and then nothing is checked.
    /// </summary>
    public class UpdateNotice
    {
        public const string RECORD_FILE_SUFFIX = ".update-check.json";
        private const string TEMP_EXTENSION = ".tmp";
        private const string LATEST_PROPERTY = "latest";
        private const string CHECKED_PROPERTY = "checked";
        private const string NOTICE_PROPERTY = "notice";
        private const string NOTICE_OFF = "off";

        private readonly PublishedVersionChecker _checker;

        /// <param name="checker">What is published, and the version that is running.</param>
        /// <param name="recordFolder">A folder the user can write to, where the record is kept
        /// in a file named for the product, so products may share the folder.</param>
        public UpdateNotice(PublishedVersionChecker checker, string recordFolder)
        {
            _checker = checker;
            RecordPath = Path.Combine(recordFolder, checker.ProductName + RECORD_FILE_SUFFIX);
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
        /// Whether the user has turned the notice off. Then no newer version is reported and
        /// no check is due, until it is turned on again.
        /// </summary>
        public bool IsOff
        {
            get { return ReadRecord()?.IsOff ?? false; }
            set
            {
                var record = ReadRecord();
                WriteRecord(new Record(record?.Latest, record?.Checked, value));
            }
        }

        /// <summary>
        /// The latest version the record knows of when it is newer than the one running,
        /// otherwise null. Reads only the record, never the network. As in
        /// <see cref="PublishedVersionChecker.CheckForNewerVersion"/>, any version is newer
        /// than a running version that is not known.
        /// </summary>
        public Version GetNewerVersion()
        {
            var record = ReadRecord();
            var latest = record?.Latest;
            if (latest == null || record.IsOff)
                return null;
            var current = _checker.CurrentVersion;
            return current == null || latest.CompareTo(current) > 0 ? latest : null;
        }

        /// <summary>
        /// Whether the record is missing, unreadable or older than <see cref="CheckInterval"/>.
        /// A check that failed counts: it is not tried again until the interval has passed.
        /// </summary>
        public bool IsRefreshDue()
        {
            var record = ReadRecord();
            if (record == null)
                return true;
            if (record.IsOff)
                return false;
            if (!record.Checked.HasValue)
                return true;
            var age = UtcNow() - record.Checked.Value;
            // A record from the future, as after a clock change, is checked again too.
            return age < TimeSpan.Zero || age >= CheckInterval;
        }

        /// <summary>
        /// Starts a check when one is due and returns at once. The thread is a background
        /// thread, so it never keeps the process from exiting, and a check that fails for any
        /// reason, such as no network, keeps the version the record had. Returns the thread,
        /// or null when no check was due.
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
            // Recorded as checked before asking, keeping the version already known: other
            // processes that start now find a check under way, and a check that fails is not
            // repeated by every run that follows.
            var record = ReadRecord();
            bool isOff = record?.IsOff ?? false;
            WriteRecord(new Record(record?.Latest, UtcNow(), isOff));
            var published = _checker.DownloadPublishedVersion();
            WriteRecord(new Record(published, UtcNow(), isOff));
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
                var json = JObject.Parse(ReadRecordText());
                // No version yet when the only check so far has failed
                string latestText = json.Value<string>(LATEST_PROPERTY);
                var latest = latestText == null ? null : Version.Parse(latestText);
                // No time when the notice was turned off before any check
                string checkedText = json.Value<string>(CHECKED_PROPERTY);
                DateTime? checkedTime = null;
                if (checkedText != null)
                {
                    checkedTime = DateTime.Parse(checkedText, CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
                }
                return new Record(latest, checkedTime, Equals(json.Value<string>(NOTICE_PROPERTY), NOTICE_OFF));
            }
            catch (Exception)
            {
                // Unreadable is the same as missing: a check replaces it.
                return null;
            }
        }

        /// <summary>
        /// Opened so that another process can replace the record while this one reads it.
        /// </summary>
        private string ReadRecordText()
        {
            using (var stream = new FileStream(RecordPath, FileMode.Open, FileAccess.Read,
                       FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream))
            {
                return reader.ReadToEnd();
            }
        }

        /// <summary>
        /// Written whole under another name and then renamed, since many processes of one
        /// user, as on a cluster, may read and write the record at once. The other name is
        /// unique, because process ids repeat across the computers that share a home folder.
        /// </summary>
        private void WriteRecord(Record record)
        {
            string tempPath = RecordPath + @"." + Guid.NewGuid().ToString(@"N") + TEMP_EXTENSION;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(RecordPath) ?? string.Empty);
                var json = new JObject();
                if (record.Latest != null)
                    json.Add(LATEST_PROPERTY, record.Latest.ToString());
                if (record.Checked.HasValue)
                    json.Add(CHECKED_PROPERTY, record.Checked.Value.ToString(@"o", CultureInfo.InvariantCulture));
                if (record.IsOff)
                    json.Add(NOTICE_PROPERTY, NOTICE_OFF);
                File.WriteAllText(tempPath, json.ToString());
                File.Move(tempPath, RecordPath, true);
                DeleteAbandonedTempFiles();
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

        /// <summary>
        /// A process that exits between writing and renaming leaves its temporary file, and
        /// no later process would use that name again.
        /// </summary>
        private void DeleteAbandonedTempFiles()
        {
            var folder = Path.GetDirectoryName(RecordPath) ?? string.Empty;
            var abandonedBefore = DateTime.UtcNow - TimeSpan.FromHours(1);
            foreach (var path in Directory.GetFiles(folder, Path.GetFileName(RecordPath) + @".*" + TEMP_EXTENSION))
            {
                if (File.GetLastWriteTimeUtc(path) < abandonedBefore)
                    File.Delete(path);
            }
        }

        private class Record
        {
            public Record(Version latest, DateTime? checkedTime, bool isOff)
            {
                Latest = latest;
                Checked = checkedTime;
                IsOff = isOff;
            }

            public Version Latest { get; }
            public DateTime? Checked { get; }
            public bool IsOff { get; }
        }
    }
}
