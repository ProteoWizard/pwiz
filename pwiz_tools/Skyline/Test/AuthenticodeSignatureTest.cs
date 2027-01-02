/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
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
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using pwiz.Common.SystemUtil.PInvoke;
using pwiz.Skyline.Util;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTest
{
    /// <summary>
    /// Tests for <see cref="AuthenticodeSignature"/>, which decides whether an installer Skyline
    /// downloaded may be run.
    /// </summary>
    [TestClass]
    public class AuthenticodeSignatureTest : AbstractUnitTest
    {
        /// <summary>
        /// A file with an embedded signature, present wherever the test runs: Json.NET, which
        /// Skyline uses. Not the runtime's core library: on .NET Framework, mscorlib.dll is
        /// signed only through a Windows catalog, which a check of the file itself does not see.
        /// </summary>
        private static string SignedFile
        {
            get { return typeof(JObject).Assembly.Location; }
        }

        /// <summary>
        /// A file nobody signed: this test assembly, which no build signs.
        /// </summary>
        private static string UnsignedFile
        {
            get { return typeof(AuthenticodeSignatureTest).Assembly.Location; }
        }

        [TestMethod]
        public void TestSignedFileHasPublisher()
        {
            AssertEx.IsTrue(Wintrust.HasValidSignature(SignedFile), SignedFile);
            AssertEx.IsFalse(string.IsNullOrEmpty(AuthenticodeSignature.GetPublisher(SignedFile)), SignedFile);
        }

        [TestMethod]
        public void TestUnsignedFileHasNoPublisher()
        {
            AssertEx.IsFalse(Wintrust.HasValidSignature(UnsignedFile), UnsignedFile);
            AssertEx.IsNull(AuthenticodeSignature.GetPublisher(UnsignedFile));
        }

        /// <summary>
        /// A signed file changed after signing still carries the signature and the signer's
        /// certificate. It must be refused: this is the case the check exists for.
        /// </summary>
        [TestMethod]
        public void TestChangedSignedFileHasNoPublisher()
        {
            string changedFile = WriteChangedSignedFile();

            AssertEx.IsFalse(Wintrust.HasValidSignature(changedFile));
            AssertEx.IsNull(AuthenticodeSignature.GetPublisher(changedFile));
            AssertEx.IsFalse(AuthenticodeSignature.IsTrustedInstaller(changedFile, SignedFile));
        }

        /// <summary>
        /// A Skyline that is signed but whose signature does not verify, as when this computer
        /// cannot build the certificate chain, has a publisher that is unknown rather than none.
        /// It must not fall back to accepting any installer, as an unsigned build does.
        /// </summary>
        [TestMethod]
        public void TestSkylineWithUnverifiedSignatureTrustsNoInstaller()
        {
            string changedSkyline = WriteChangedSignedFile();

            AssertEx.IsTrue(AuthenticodeSignature.HasSignature(SignedFile));
            AssertEx.IsTrue(AuthenticodeSignature.HasSignature(changedSkyline));
            AssertEx.IsFalse(AuthenticodeSignature.HasSignature(UnsignedFile));

            AssertEx.IsFalse(AuthenticodeSignature.IsTrustedInstaller(SignedFile, changedSkyline));
            AssertEx.IsFalse(AuthenticodeSignature.IsTrustedInstaller(UnsignedFile, changedSkyline));
            // No executable path to check, as when the process module cannot be read
            AssertEx.IsFalse(AuthenticodeSignature.IsTrustedInstaller(SignedFile, null));
        }

        [TestMethod]
        public void TestInstallerMustShareThePublisherOfASignedSkyline()
        {
            // The same publisher: accepted
            AssertEx.IsTrue(AuthenticodeSignature.IsTrustedInstaller(SignedFile, SignedFile));
            // An unsigned installer for a signed Skyline: refused
            AssertEx.IsFalse(AuthenticodeSignature.IsTrustedInstaller(UnsignedFile, SignedFile));
            // A Skyline that is not signed itself, as a developer's build is not, has no
            // publisher to hold an installer to
            AssertEx.IsTrue(AuthenticodeSignature.IsTrustedInstaller(UnsignedFile, UnsignedFile));
            AssertEx.IsTrue(AuthenticodeSignature.IsTrustedInstaller(SignedFile, UnsignedFile));
        }

        /// <summary>
        /// Writes a copy of <see cref="SignedFile"/> changed after signing: it still carries the
        /// signature and the signer's certificate, but the signature no longer verifies.
        /// </summary>
        private string WriteChangedSignedFile()
        {
            string changedFile = TestContext.GetTestResultsPath(Path.GetFileName(SignedFile));
            Directory.CreateDirectory(Path.GetDirectoryName(changedFile) ?? string.Empty);
            var bytes = File.ReadAllBytes(SignedFile ?? string.Empty);
            // In the middle of the file, well inside what the signature covers
            bytes[bytes.Length / 2] ^= 0xFF;
            File.WriteAllBytes(changedFile, bytes);
            return changedFile;
        }
    }
}
