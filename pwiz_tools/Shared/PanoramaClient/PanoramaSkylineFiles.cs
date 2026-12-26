/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace pwiz.PanoramaClient
{
    /// <summary>
    /// The Skyline documents in a Panorama folder, from the JSON of the folder's runs and of their sizes.
    /// </summary>
    public class PanoramaSkylineFiles
    {
        private readonly JToken _runsInfoJson;
        private readonly Dictionary<long, long> _sizeDictionary = new Dictionary<long, long>(); // Stores the Id of a mass spec run and its size in a dictionary
        private readonly Dictionary<long, string> _nameDictionary = new Dictionary<long, string>(); // Stores the Id of a mass spec run and its name in a dictionary

        public PanoramaSkylineFiles(JToken runsInfoJson, JToken sizeInfoJson)
        {
            _runsInfoJson = runsInfoJson;
            foreach (var row in sizeInfoJson[@"rows"]!)
            {
                var id = (long)row[@"Id"];
                _nameDictionary.Add(id, (string)row[@"FileName"]);
                var size = row[@"DocumentSize"];
                if (size!.Type != JTokenType.Null)
                    _sizeDictionary.Add(id, size.ToObject<long>());
            }
        }

        /// <summary>
        /// Asks the server for the documents in a folder.
        /// </summary>
        public static PanoramaSkylineFiles Load(PanoramaServer server, string folderPath)
        {
            // Add File/DocumentSize column when it is linked up
            var query = BuildQuery(server.URI.ToString(), folderPath, @"TargetedMSRuns", @"Current",
                new[] { @"Name", @"Deleted", @"Container/Path", @"File/Proteins", @"File/Peptides", @"File/Precursors", @"File/Transitions", @"File/Replicates", @"Created", @"File/Versions", @"Replaced", @"ReplacedByRun", @"ReplacesRun", @"File/Id", @"RowId" }, string.Empty);
            var sizeQuery = BuildQuery(server.URI.ToString(), folderPath, @"Runs", @"Current",
                new[] { @"DocumentSize", @"Id", @"FileName" }, string.Empty);
            using (var requestHelper = new HttpPanoramaRequestHelper(server))
            {
                JToken sizeInfoJson = requestHelper.Get(sizeQuery);
                return new PanoramaSkylineFiles(requestHelper.Get(query), sizeInfoJson);
            }
        }

        /// <summary>
        /// Builds a string that will be used as a URI to find all .sky folders
        /// </summary>
        private static Uri BuildQuery(string server, string folderPath, string queryName, string folderFilter, string[] columns, string sortParam)
        {
            var columnsQueryParam = columns != null ? @"&query.columns=" + string.Join(@",", columns) : string.Empty;
            var sortQueryParam = !string.IsNullOrEmpty(sortParam) ? $@"&query.sort={sortParam}" : string.Empty;
            var allQueryParams = $@"schemaName=targetedms&query.queryName={queryName}&query.containerFilterName={folderFilter}{columnsQueryParam}{sortQueryParam}";
            var queryUri = PanoramaUtil.CallNewInterface(new Uri(server), @"query", folderPath, @"selectRows", allQueryParams);
            return queryUri;
        }

        /// <summary>
        /// Returns true if a file has multiple versions, and false if not
        /// </summary>
        public bool HasVersions => _runsInfoJson[@"rows"]!.Any(row => row[@"Replaced"]!.ToString().Equals(@"True"));

        /// <summary>
        /// The documents, every version of them or only the latest.
        /// </summary>
        public IEnumerable<PanoramaSkylineFile> GetFiles(bool latestOnly)
        {
            foreach (var row in _runsInfoJson[@"rows"]!)
            {
                var versions = row[@"File/Versions"]!.ToString();
                var replacedBy = (string)row[@"ReplacedByRun"];
                if (latestOnly && !versions.Equals(1.ToString()) &&
                    (string.IsNullOrEmpty((string)row[@"ReplacesRun"]) || !string.IsNullOrEmpty(replacedBy)))
                {
                    continue;
                }
                var id = (long)row[@"File/Id"];
                _nameDictionary.TryGetValue(id, out var serverFileName);
                _sizeDictionary.TryGetValue(id, out var size);
                DateTime.TryParse((string)row[@"Created"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var created);
                yield return new PanoramaSkylineFile
                {
                    Name = (string)row[@"Name"],
                    ServerFileName = serverFileName,
                    Size = size,
                    Versions = string.IsNullOrEmpty(versions) ? 1.ToString() : versions,
                    ReplacedBy = GetRunName(replacedBy),
                    Created = created,
                    Description = $@"Proteins: {row[@"File/Proteins"]}, Peptides: {row[@"File/Peptides"]}, Precursors: {row[@"File/Precursors"]}, Transitions: {row[@"File/Transitions"]}, Replicates: {row[@"File/Replicates"]}"
                };
            }
        }

        private string GetRunName(string rowId)
        {
            if (string.IsNullOrEmpty(rowId))
                return null;
            return (string)_runsInfoJson[@"rows"]!.LastOrDefault(row => row[@"RowId"]!.ToString().Equals(rowId))?[@"Name"];
        }
    }

    /// <summary>
    /// A Skyline document in a Panorama folder.
    /// </summary>
    public class PanoramaSkylineFile
    {
        public string Name { get; set; }

        /// <summary>The name the file has on the server, which can differ once a document is renamed in Panorama.</summary>
        public string ServerFileName { get; set; }

        /// <summary>The size in bytes, or 0 when the server does not know it.</summary>
        public long Size { get; set; }

        public string Versions { get; set; }

        /// <summary>The name of the document that replaced this one, or null.</summary>
        public string ReplacedBy { get; set; }

        public DateTime Created { get; set; }

        /// <summary>The numbers of targets and replicates in the document.</summary>
        public string Description { get; set; }

        /// <summary>The address to download the file from, for a file in the folder given.</summary>
        public string GetFileUrl(PanoramaServer server, string folderPath)
        {
            return server.URI + string.Concat(PanoramaUtil.WEBDAV, folderPath, PanoramaUtil.FILES_W_SLASH, @"/", ServerFileName);
        }
    }
}
