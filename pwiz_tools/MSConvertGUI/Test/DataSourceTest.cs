/*
 * Original author: Matt Chambers <matt.chambers42 .@. gmail.com>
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

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MSConvertGUI.Tests;

[TestClass]
public class DataSourceTest
{
    /// <summary>A URL given with username:password converts with them and is shown without them;
    /// anything else is not a <see cref="CredentialUrl"/>.</summary>
    [TestMethod]
    public void CredentialUrl_ShownWithoutCredentials()
    {
        foreach (var (input, shown) in new[]
                 {
                     ("https://user:secret@unifi.example.com:50034/unifi/v1/sampleresults(1)", "https://unifi.example.com:50034/unifi/v1/sampleresults(1)"),
                     ("HTTP://user:@host/path", "HTTP://host/path"),
                     ("https://host/unifi/v1/sampleresults(1)", null),
                     ("https://host/path?filter=a:b@c", null),
                     (@"C:\data\run1.raw", null),
                 })
        {
            var url = CredentialUrl.TryCreate(input);
            Assert.AreEqual(shown, url?.ToString(), input);
            if (url != null)
                Assert.AreEqual(input, url.Url, input);
        }
    }

    /// <summary>Only an SDK build's output folder, bin/[platform/]Debug|Release/&lt;framework&gt;, counts
    /// as a development build; an installed or copied app does not.</summary>
    [TestMethod]
    public void IsDevBuildDirectory_OnlyBuildOutput()
    {
        // Built from segments so the separators are the running platform's.
        static string PathOf(params string[] parts) => Path.Combine(parts.Prepend(Path.GetTempPath()).ToArray());
        foreach (var (exePath, expected) in new[]
                 {
                     (PathOf("dev", "MSConvertGUI", "bin", "Release", "net10.0", "MSConvertGUI.exe"), true),
                     (PathOf("dev", "MSConvertGUI", "bin", "Debug", "net10.0", "MSConvertGUI.exe"), true),
                     (PathOf("dev", "MSConvertGUI", "bin", "x64", "Release", "net10.0", "MSConvertGUI.exe"), true),
                     (PathOf("dev", "MSConvertGUI", "bin", "x64", "Debug", "net10.0", "MSConvertGUI.exe"), true),
                     (PathOf("tools", "x64", "Release", "net10.0", "MSConvertGUI.exe"), false),
                     (PathOf("ProteoWizard", "MSConvertGUI.exe"), false),
                     (PathOf("tools", "bin", "MSConvertGUI.exe"), false),
                     (PathOf("dev", "scripts", "installer", "build", "stage", "MSConvertGUI.exe"), false),
                 })
            Assert.AreEqual(expected, RemoteAccountFields.IsDevBuildDirectory(exePath), exePath);
    }
}
