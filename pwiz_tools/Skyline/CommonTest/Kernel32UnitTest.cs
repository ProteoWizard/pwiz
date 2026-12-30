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

using System.IO;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.SystemUtil.PInvoke;
using pwiz.SkylineTestUtil;

namespace CommonTest
{
    [TestClass]
    public class Kernel32UnitTest : AbstractUnitTest
    {
        /// <summary>
        /// A sanity check of FILE_REMOTE_PROTOCOL_INFO. A layout mistake would make the call fail or read the
        /// wrong fields, and Kernel32.SharesPageCache would then let the raw file prefetch run on shares
        /// where it doubles the bytes read over the network.
        /// </summary>
        [TestMethod]
        public void TestGetFileRemoteProtocolInfo()
        {
            // The layout of FILE_REMOTE_PROTOCOL_INFO in WinBase.h
            Assert.AreEqual(116, Marshal.SizeOf<Kernel32.FILE_REMOTE_PROTOCOL_INFO>());
            AssertOffset(4, nameof(Kernel32.FILE_REMOTE_PROTOCOL_INFO.Protocol));
            AssertOffset(8, nameof(Kernel32.FILE_REMOTE_PROTOCOL_INFO.ProtocolMajorVersion));
            AssertOffset(52, nameof(Kernel32.FILE_REMOTE_PROTOCOL_INFO.Smb2ServerCapabilities));

            // A local file has no remote protocol
            using var localFile = new FileStream(typeof(Kernel32UnitTest).Assembly.Location, FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Assert.IsFalse(Kernel32.GetFileInformationByHandleEx(localFile.SafeFileHandle,
                Kernel32.FILE_REMOTE_PROTOCOL_INFO_CLASS, out _, Marshal.SizeOf<Kernel32.FILE_REMOTE_PROTOCOL_INFO>()));
        }

        private static void AssertOffset(int expected, string fieldName)
        {
            Assert.AreEqual(expected, Marshal.OffsetOf<Kernel32.FILE_REMOTE_PROTOCOL_INFO>(fieldName).ToInt32(),
                fieldName);
        }
    }
}
