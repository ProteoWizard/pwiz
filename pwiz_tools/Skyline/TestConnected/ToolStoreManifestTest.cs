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

using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.SystemUtil;
using pwiz.Common.SystemUtil.Zip;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.ToolsUI;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestConnected
{
    /// <summary>
    /// Reads a tool zip on the Tool Store at skyline.ms through HTTP Range requests, as the Tool
    /// Store dialog does to show what a tool's tool.json says.
    /// </summary>
    [TestClass]
    public class ToolStoreManifestTest : AbstractUnitTestEx
    {
        private const string AI_CONNECTOR_IDENTIFIER = "URN:LSID:proteome.gs.washington.edu:SkylineAiConnector";

        [TestMethod, NoParallelTesting(TestExclusionReason.DOCKER_ROOT_CERTS)]
        public void TestToolStoreZipRangeRead()
        {
            var webToolStoreClient = new WebToolStoreClient();
            var tool = webToolStoreClient.GetToolStoreItems().FirstOrDefault(item => item.Identifier == AI_CONNECTOR_IDENTIFIER);
            Assert.IsNotNull(tool, "The Tool Store has no tool {0}", AI_CONNECTOR_IDENTIFIER);

            using var httpClient = new HttpClientWithProgress(new SilentProgressMonitor());
            var zipUri = WebToolStoreClient.GetToolZipWebDavUri(httpClient, tool);
            Assert.IsNotNull(zipUri, "No WebDAV address for the zip of {0}", tool.Name);

            var zipReader = new HttpZipReader(httpClient, zipUri);
            var infoProperties = zipReader.FindEntry(ToolInstaller.TOOL_INF + "/" + ToolInstaller.INFO_PROPERTIES);
            Assert.IsNotNull(infoProperties, "{0} has no {1}", zipUri, ToolInstaller.INFO_PROPERTIES);
            StringAssert.Contains(Encoding.UTF8.GetString(zipReader.ReadEntry(infoProperties, ToolManifest.MAX_FILE_LENGTH)), AI_CONNECTOR_IDENTIFIER);

            // Older versions of the AI Connector have no tool.json
            var manifest = webToolStoreClient.GetToolManifest(tool);
            if (manifest != null)
                Assert.AreEqual(AI_CONNECTOR_IDENTIFIER, manifest.Identifier);
        }
    }
}
