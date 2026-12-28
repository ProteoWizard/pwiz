/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2019 University of Washington - Seattle, WA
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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Serialization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.ElementLocators;
using pwiz.Skyline.Model.Serialization;
using pwiz.Skyline.Properties;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTest
{
    [TestClass]
    public class AuditLogListTest : AbstractUnitTestEx
    {
        [TestMethod]
        public void TestAuditLogSerialization()
        {
            var datetime = AuditLogEntry.ParseSerializedTimeStamp("2019-01-01T05:02:03+04", out var tzoffset); // Accept ISO format, which may omit minutes in offset
            AssertEx.AreEqual(DateTimeKind.Utc, datetime.Kind);
            AssertEx.AreEqual(1, datetime.Hour); // Local time was 5AM, 4 hour offset to GMT.
            AssertEx.AreEqual(new TimeSpan(4, 0, 0), tzoffset);
            var xsd = AuditLogEntry.FormatSerializationString(datetime, tzoffset);
            AssertEx.AreEqual("2019-01-01T05:02:03+04:00", xsd);
            
            var zulu = AuditLogEntry.ParseSerializedTimeStamp("2019-01-01T01:02:03Z", out tzoffset);
            AssertEx.AreEqual(tzoffset, TimeSpan.Zero);
            AssertEx.AreEqual(datetime, zulu);

            AuditLogEntry.ParseSerializedTimeStamp("2019-01-01T01:02:03-04:30", out tzoffset);
            AssertEx.AreEqual(new TimeSpan(-4, -30, 0), tzoffset);

            datetime = AuditLogEntry.ParseSerializedTimeStamp("2018-12-31T23:02:03-04", out tzoffset);
            AssertEx.AreEqual(datetime, AuditLogEntry.ParseSerializedTimeStamp("2019-01-01T03:02:03Z", out tzoffset));

            // Test backward compatibility - this file with 4.2 log should load without any problems
            AssertEx.IsTrue(AuditLogList.ReadFromXmlTextReader(new XmlTextReader(new StringReader(Test42FormatSkyl)), out var old));
            AssertEx.IsNull(old.RootHash);
            var oldWithRootHash = old.RecalculateHashValues(DocumentFormat.VERSION_4_2, old.DocumentHash.HashString);
            AssertEx.AreEqual("tgnQ8fDiKLMIS236kpdJIXNR+fw=", oldWithRootHash.RootHash.HashString);
            AssertEx.AreEqual("AjigWTmQeAO94/jAlwubVMp4FRg=", old.DocumentHash.HashString); // Note that this is a base64 representation of the 4.2 hex representation "<document_hash>0238A05939907803BDE3F8C0970B9B54CA781518</document_hash>

            var then = DateTime.Parse("2019-03-08 00:02:03Z", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUniversalTime(); // Just before DST
            const int entryCount = 20000; // Enough to ensure stack overflow in case of some design error per Nick
            var timestep = new TimeSpan(1,0,1); // 20000 hours should be sufficient to take us into and out of daylight savings twice
            AuditLogEntry headEntry = null;
            for (var index = 0; index++ < entryCount;)
            {
                var documentType = (SrmDocument.DOCUMENT_TYPE)(index % ((int)SrmDocument.DOCUMENT_TYPE.none + 1));
                var entry = AuditLogEntry.CreateTestOnlyEntry(then, documentType, string.Empty);
                then += timestep;
                if (headEntry == null)
                {
                    headEntry = entry;
                }
                else
                {
                    headEntry = entry.ChangeParent(headEntry);
                }
            }
            Assert.IsNotNull(headEntry);
            Assert.AreEqual(entryCount, headEntry.Count);
            Assert.AreEqual(headEntry.Count, headEntry.Enumerate().Count());
            var auditLogList = new AuditLogList(headEntry);
            var serializedAuditLog = new StringWriter();
            var serializer = new XmlSerializer(typeof(AuditLogList));
            var auditLogListWithHashes = auditLogList.RecalculateHashValues(DocumentFormat.CURRENT, null);
            serializer.Serialize(serializedAuditLog, auditLogListWithHashes);
            var currentCulture = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture; // Logs are meant to be culture invariant
            var roundTrip = (AuditLogList) serializer.Deserialize(new StringReader(serializedAuditLog.ToString()));
            Assert.IsNotNull(roundTrip);
            Assert.AreEqual(auditLogList.AuditLogEntries.Count, roundTrip.AuditLogEntries.Count);
            var entries = auditLogList.AuditLogEntries.Enumerate().ToArray();
            var entriesWithHashes = auditLogListWithHashes.AuditLogEntries.Enumerate().ToArray();
            var roundtripEntries = roundTrip.AuditLogEntries.Enumerate().ToArray();
            for(var j = roundtripEntries.Length; j-- > 0;)
                Assert.IsNotNull(roundtripEntries[j].Hash);

            for (var i = 0; i < auditLogList.AuditLogEntries.Count; i++)
            {
                Assert.AreEqual(entries[i].TimeStampUTC, roundtripEntries[i].TimeStampUTC);
                Assert.AreEqual(entries[i].TimeZoneOffset, roundtripEntries[i].TimeZoneOffset);
                Assert.AreEqual(entries[i].SkylineVersion, roundtripEntries[i].SkylineVersion);
                Assert.AreEqual(entries[i].User, roundtripEntries[i].User);
                Assert.AreEqual(entries[i].DocumentType == SrmDocument.DOCUMENT_TYPE.proteomic ? SrmDocument.DOCUMENT_TYPE.none : entries[i].DocumentType, roundtripEntries[i].DocumentType);
                Assert.AreEqual(entriesWithHashes[i].Hash, roundtripEntries[i].Hash);
                // No Skyl hash until sserialized, so can't compare here
            }
            Thread.CurrentThread.CurrentCulture = currentCulture;

            // Make sure current system timezone isn't messing with us
            Assert.AreEqual(14, roundtripEntries[100].TimeStampUTC.Day);
            Assert.AreEqual(8,  roundtripEntries[100].TimeStampUTC.Hour);
            Assert.AreEqual(27, roundtripEntries[10000].TimeStampUTC.Day);
            Assert.AreEqual(17, roundtripEntries[10000].TimeStampUTC.Hour);
        }

        private static string Test42FormatSkyl =
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
        "<audit_log_root>\n" +
         "<document_hash>0238A05939907803BDE3F8C0970B9B54CA781518</document_hash>\n" + // Note that this is not how we serialize hashes any more, we use base64 instead of byte.ToString("@"X2")
         "<audit_log>\n" +
          "<audit_log_entry format_version=\"4.21\" time_stamp=\"03/07/2019 19:09:05\" user=\"bspratt-UW2\\bspratt\">\n" +
           "<extra_info>foo</extra_info>\n" +
           "<message>\n" +
            "<type>added_new_peptide_group</type>\n" +
            "<name>foo</name>\n" +
           "</message>\n" +
           "<message>\n" +
            "<type>added_new_peptide_group</type>\n" +
            "<name>foo</name>\n" +
           "</message>\n" +
           "<message>\n" +
            "<type>added_to</type>\n" +
            "<name>{0:Targets}</name>\n" +
            "<name>foo</name>\n" +
           "</message>\n" +
           "<message>\n" +
            "<type>is_</type>\n" +
            "<name>{0:Targets}{2:PropertySeparator}foo{2:PropertySeparator}{0:ProteinMetadata_Name}</name>\n" +
            "<name>\"foo\"</name>\n" +
           "</message>\n" +
          "</audit_log_entry>\n" +
          "<audit_log_entry format_version=\"4.21\" time_stamp=\"03/07/2019 19:08:27\" user=\"bspratt-UW2\\bspratt\">\n" +
           "<message>\n" +
            "<type>start_log_existing_doc</type>\n" +
           "</message>\n" +
           "<message>\n" +
            "<type>start_log_existing_doc</type>\n" +
           "</message>\n" +
          "</audit_log_entry>\n" +
         "</audit_log>\n" +
        "</audit_log_root>";

        /// <summary>
        /// A log written by a later version, with a message type this version does not have.
        /// </summary>
        private const string FUTURE_SKYL =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<audit_log_root>\n" +
            " <document_hash />\n" +
            " <audit_log>\n" +
            "  <audit_log_entry skyline_version=\"99.1\" time_stamp=\"2026-11-30T10:00:00Z\" user=\"test\" count_type=\"future_count\">\n" +
            "   <undo_redo>\n" +
            "    <type>future_message</type>\n" +
            "    <name>foo</name>\n" +
            "    <en_expanded>Future message about foo</en_expanded>\n" +
            "   </undo_redo>\n" +
            "   <summary>\n" +
            "    <type>future_message</type>\n" +
            "    <name>foo</name>\n" +
            "    <en_expanded>Future message about foo</en_expanded>\n" +
            "   </summary>\n" +
            "  </audit_log_entry>\n" +
            " </audit_log>\n" +
            "</audit_log_root>";

        [TestMethod]
        public void TestAuditLogUnknownMessageType()
        {
            AssertEx.IsTrue(AuditLogList.ReadFromXmlTextReader(new XmlTextReader(new StringReader(FUTURE_SKYL)), out var auditLog));
            var entry = auditLog.AuditLogEntries;
            AssertEx.IsNull(entry.CountEntryType);
            AssertEx.IsFalse(entry.UndoRedo.MessageInfo.IsKnownType);
            // Shown with the English text the later version wrote
            AssertEx.AreEqual(entry.UndoRedo.EnExpanded, entry.UndoRedo.ToString());

            // Saved for an earlier version as its English text, since released versions cannot read a
            // log with a type they do not know
            AssertEx.Contains(SerializeAuditLog(auditLog, DocumentFormat.VERSION_26_1),
                "<type>empty_single_arg</type>", "<name>Future message about foo</name>");
            // Otherwise saved as its English text
            AssertEx.Contains(SerializeAuditLog(auditLog, DocumentFormat.CURRENT), "<text>Future message about foo</text>");
        }

        private static string SerializeAuditLog(AuditLogList auditLog, DocumentFormat documentFormat)
        {
            var serialized = new StringWriter();
            new XmlSerializer(typeof(AuditLogList)).Serialize(serialized, auditLog.RecalculateHashValues(documentFormat, null));
            return serialized.ToString();
        }

        [TestMethod]
        public void TestAuditLogHashUpgrade()
        {
            var time = DateTime.Parse("2026-11-01 00:00:00Z", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUniversalTime();
            AuditLogEntry headEntry = AuditLogEntry.ROOT;
            for (int i = 0; i < 3; i++)
            {
                headEntry = AuditLogEntry.CreateTestOnlyEntry(time.AddMinutes(i), SrmDocument.DOCUMENT_TYPE.proteomic, @"old" + i)
                    .ChangeParent(headEntry);
            }
            var olderFormat = new AuditLogList(headEntry).RecalculateHashValues(DocumentFormat.VERSION_26_11, null);
            var olderHashes = olderFormat.AuditLogEntries.Enumerate().Select(entry => entry.Hash).ToList();
            Assert.IsTrue(olderHashes.All(hash => !AuditLogHashAlgorithm.IsSha256(hash)));
            Assert.IsFalse(AuditLogHashAlgorithm.IsSha256(olderFormat.RootHash));

            // Saved in the current format, saved entries are still hashed with SHA-1, but of the message text, and a
            // new entry gets SHA-256
            var newEntry = AuditLogEntry.CreateTestOnlyEntry(time.AddMinutes(3), SrmDocument.DOCUMENT_TYPE.proteomic, @"new")
                .ChangeParent(olderFormat.AuditLogEntries);
            var upgraded = new AuditLogList(newEntry).RecalculateHashValues(DocumentFormat.CURRENT, null);
            var upgradedEntries = upgraded.AuditLogEntries.Enumerate().ToList();
            Assert.IsTrue(AuditLogHashAlgorithm.IsSha256(upgradedEntries[0].Hash));
            var upgradedHashes = upgradedEntries.Skip(1).Select(entry => entry.Hash).ToList();
            Assert.IsTrue(upgradedHashes.All(hash => !AuditLogHashAlgorithm.IsSha256(hash)));
            CollectionAssert.AreNotEqual(olderHashes, upgradedHashes);
            Assert.IsTrue(AuditLogHashAlgorithm.IsSha256(upgraded.RootHash));
            upgraded.VerifyHashValues();
            // Saving again in the current format changes no hash, since Panorama may hold them
            CollectionAssert.AreEqual(upgradedEntries.Select(entry => entry.Hash).ToList(),
                upgraded.RecalculateHashValues(DocumentFormat.CURRENT, null).AuditLogEntries.Enumerate().Select(entry => entry.Hash).ToList());

            // An entry after a SHA-256 entry is always SHA-256, even if its stored hash claims SHA-1
            var newerEntry = AuditLogEntry.CreateTestOnlyEntry(time.AddMinutes(4), SrmDocument.DOCUMENT_TYPE.proteomic, @"newer")
                .ChangeParent(upgraded.AuditLogEntries);
            var weakHash = newerEntry.GetAuditLogHash(DocumentFormat.CURRENT, upgradedEntries[0].Hash, false);
            var rehashed = new AuditLogList(newerEntry.ChangeHash(weakHash)).RecalculateHashValues(DocumentFormat.CURRENT, null);
            Assert.IsTrue(AuditLogHashAlgorithm.IsSha256(rehashed.AuditLogEntries.Hash));

            // Saved in an older format, everything is SHA-1 again so older Skyline can verify it
            var downgraded = upgraded.RecalculateHashValues(DocumentFormat.VERSION_26_11, null);
            Assert.IsTrue(downgraded.AuditLogEntries.Enumerate().All(entry => !AuditLogHashAlgorithm.IsSha256(entry.Hash)));
            downgraded.VerifyHashValues();
        }

        [TestMethod]
        public void TestAuditLogRef()
        {
            const string TEST_PREFIX = "test";
            const int TEST_ENTRY_COUNT = 3;
            var document = new SrmDocument(SrmSettingsList.GetDefault());
            Assert.IsTrue(document.AuditLog.AuditLogEntries.IsRoot);
            Assert.AreEqual(0, AuditLogEntryRef.PROTOTYPE.ListChildrenOfParent(document).Count());
            AuditLogEntry headEntry = document.AuditLog.AuditLogEntries;
            for (int i = 0; i < TEST_ENTRY_COUNT; i++)
            {
                var auditLogEntry = AuditLogEntry.CreateTestOnlyEntry(DateTime.UtcNow, SrmDocument.DOCUMENT_TYPE.mixed, TEST_PREFIX + i);
                headEntry = auditLogEntry.ChangeParent(headEntry);
            }
            Assert.IsNotNull(headEntry);
            Assert.AreEqual(TEST_ENTRY_COUNT, headEntry.Count);
            document = document.ChangeAuditLog(headEntry);
            var auditLogRefs = AuditLogEntryRef.PROTOTYPE.ListChildrenOfParent(document).Cast<AuditLogEntryRef>().ToList();
            Assert.AreEqual(TEST_ENTRY_COUNT, auditLogRefs.Count);
            var extraLogEntry = AuditLogEntry
                .CreateTestOnlyEntry(DateTime.UtcNow, SrmDocument.DOCUMENT_TYPE.mixed, "extra entry")
                .ChangeParent(document.AuditLog.AuditLogEntries);
            var document2 = document.ChangeAuditLog(extraLogEntry);
            Assert.AreEqual(TEST_ENTRY_COUNT + 1, AuditLogEntryRef.PROTOTYPE.ListChildrenOfParent(document2).Count());
            foreach (var auditLogRef in auditLogRefs)
            {
                var entry1 = auditLogRef.FindAuditLogEntry(document);
                var entry2 = auditLogRef.FindAuditLogEntry(document2);
                Assert.AreEqual(entry1, entry2);
            }
        }
    }
}
