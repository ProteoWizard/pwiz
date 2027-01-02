/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2, Claude Opus 5.5) <noreply .at. anthropic.com>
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
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using pwiz.Common.SystemUtil.PInvoke;

namespace pwiz.Skyline.Util
{
    /// <summary>
    /// Authenticode signatures of executable files, for deciding whether an installer Skyline
    /// downloaded may be run. ClickOnce checked the publisher of every update itself; an
    /// installer downloaded and started by Skyline is checked here instead.
    /// </summary>
    public static class AuthenticodeSignature
    {
        /// <summary>
        /// True if the installer may be run by the Skyline whose executable is given: it has a
        /// valid signature from the publisher that signed that executable. The publisher is
        /// compared by name, not by certificate, because the certificate is replaced every
        /// year while its name stays. A Skyline that is not signed at all, as a developer's or
        /// a test build is not, has no publisher to hold an installer to and accepts any. A
        /// Skyline that is signed but whose signature does not verify on this computer accepts
        /// none: its publisher is unknown, not absent.
        /// </summary>
        public static bool IsTrustedInstaller(string installerPath, string skylineExePath)
        {
            string publisher = GetPublisher(skylineExePath);
            if (publisher == null)
                return !string.IsNullOrEmpty(skylineExePath) && !HasSignature(skylineExePath);
            return Equals(publisher, GetPublisher(installerPath));
        }

        /// <summary>
        /// True if the file carries an embedded Authenticode signature, whether or not that
        /// signature is valid.
        /// </summary>
        public static bool HasSignature(string filePath)
        {
            try
            {
                using (X509Certificate.CreateFromSignedFile(filePath))
                    return true;
            }
            catch (CryptographicException)
            {
                return false;
            }
        }

        /// <summary>
        /// The name of the publisher whose valid Authenticode signature the file carries, or null
        /// if the file is not signed, has been changed since it was signed, or is signed with a
        /// certificate Windows does not trust.
        /// </summary>
        public static string GetPublisher(string filePath)
        {
            if (!Wintrust.HasValidSignature(filePath))
                return null;
            try
            {
                // The signature was just verified, so this is its signer.
                // Obsolete on .NET 9 and later with the other ways of loading a certificate from a
                // file, but X509CertificateLoader, which replaces them, does not read the signer of
                // a signed executable.
#pragma warning disable SYSLIB0057
                using var signer = new X509Certificate2(X509Certificate.CreateFromSignedFile(filePath));
#pragma warning restore SYSLIB0057
                string name = signer.GetNameInfo(X509NameType.SimpleName, false);
                return string.IsNullOrEmpty(name) ? null : name;
            }
            catch (CryptographicException)
            {
                return null;
            }
        }
    }
}
