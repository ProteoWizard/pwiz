/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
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
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Model.AuditLog;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestFunctional
{
    /// <summary>
    /// Opens a document saved by Skyline 21.2 whose audit log has a message type that was
    /// later retired from <see cref="MessageType"/>, so newer versions no longer define it:
    /// "associated_peptides_with_protein", written by Associate Proteins with a single protein
    /// from 4.2 through 21.2.
    /// </summary>
    [TestClass]
    public class AuditLogCompatibilityTest : AbstractFunctionalTestEx
    {
        private const string RETIRED_MESSAGE_TYPE = "associated_peptides_with_protein";
        private const string RETIRED_MESSAGE_TEXT = "Associated peptides with gi|171455|gb|AAA88712.1|";

        [TestMethod]
        public void TestAuditLogCompatibility()
        {
            TestFilesZip = @"TestFunctional\AuditLogCompatibilityTest.zip";
            RunFunctionalTest();
        }

        protected override void DoTest()
        {
            var documentPath = TestFilesDir.GetTestPath("AuditLogCompatibilityTest.sky");
            OpenDocument(documentPath);
            VerifyLogHasMessage(message => message.MessageInfo.TypeName == RETIRED_MESSAGE_TYPE);
            VerifyLogHasMessage(message => message.ToString() == RETIRED_MESSAGE_TEXT);

            // Saved as the English text that was written with the type
            RunUI(() => SkylineWindow.SaveDocument());
            OpenDocument(documentPath);
            VerifyLogHasMessage(message => message.ToString() == RETIRED_MESSAGE_TEXT);
        }

        private void VerifyLogHasMessage(Func<LogMessage, bool> predicate)
        {
            RunUI(() =>
            {
                var messages = SkylineWindow.Document.AuditLog.AuditLogEntries.Enumerate()
                    .SelectMany(entry => new[] { entry.UndoRedo, entry.Summary }.Concat(entry.AllInfo));
                AssertEx.IsTrue(messages.Any(predicate));
            });
        }
    }
}
