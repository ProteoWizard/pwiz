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

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using SkylineTool;

namespace AdvancedEditingCommands
{
    /// <summary>
    /// Reorders the proteins in the document. Uses Skyline's JSON tool service, which Skylines
    /// too old to read tool.json may not have, so only tool.json offers these commands.
    /// </summary>
    public class ProteinSorter
    {
        private readonly IJsonToolService _client;

        public ProteinSorter(IJsonToolService client)
        {
            _client = client;
        }

        public static int Sort(SortProteinsOptions options)
        {
            using var client = SkylineJsonToolClient.Connect(JsonToolConstants.GetJsonPipeName(options.SkylineConnection));
            var proteinSorter = new ProteinSorter(client);
            var locators = proteinSorter.GetProteinLocators(options.OrderBy);
            if (options.Random)
            {
                var random = new Random();
                locators = locators.OrderBy(locator => random.Next()).ToList();
            }
            if (options.Reverse)
                locators.Reverse();
            proteinSorter.SetProteinOrder(locators);
            return 0;
        }

        /// <summary>
        /// The locators of the proteins, ordered by the values in <paramref name="orderBy"/> if
        /// it names a column: numerically if every value is a number, and otherwise as text.
        /// Proteins with no value in that column are left out, and so go to the end.
        /// </summary>
        public List<string> GetProteinLocators(string orderBy)
        {
            var rows = ReadRows(orderBy);
            if (!string.IsNullOrEmpty(orderBy))
            {
                if (rows.All(row => row.NumberValue.HasValue))
                    rows = rows.OrderBy(row => row.NumberValue).ToList();
                else
                    rows = rows.OrderBy(row => row.TextValue, StringComparer.InvariantCultureIgnoreCase).ToList();
            }
            return rows.Select(row => row.Locator).ToList();
        }

        public void SetProteinOrder(IEnumerable<string> newOrder)
        {
            _client.ReorderElements(newOrder.Distinct().ToArray());
        }

        private List<Row> ReadRows(string column)
        {
            var columns = new List<string> { "ProteinLocator" };
            if (!string.IsNullOrEmpty(column))
                columns.Add(column);

            var definition = new ReportDefinition
            {
                Select = columns.ToArray(),
                Uimode = "proteomic",
                DataSource = "document_grid"
            };

            string reservedFile = Path.GetTempFileName();
            string csvFile = Path.ChangeExtension(reservedFile, ".csv");
            try
            {
                _client.ExportReportFromDefinition(definition, csvFile, JsonToolConstants.CULTURE_INVARIANT);
                return ParseRows(File.ReadAllLines(csvFile), !string.IsNullOrEmpty(column));
            }
            finally
            {
                File.Delete(csvFile);
                File.Delete(reservedFile);
            }
        }

        private static List<Row> ParseRows(IEnumerable<string> csvLines, bool hasSortColumn)
        {
            var rows = new List<Row>();
            foreach (var fields in csvLines.Skip(1).Where(line => line.Length > 0).Select(ParseCsvLine))
            {
                var row = new Row { Locator = fields[0] };
                if (hasSortColumn)
                {
                    row.TextValue = fields.Count > 1 ? fields[1] : null;
                    if (string.IsNullOrEmpty(row.TextValue))
                        continue;
                    if (double.TryParse(row.TextValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                        row.NumberValue = number;
                }
                rows.Add(row);
            }
            return rows;
        }

        /// <summary>
        /// The fields of one line of CSV, where a field in double quotes may hold commas and
        /// doubled double quotes. Skyline's reports put no line breaks in protein locators or
        /// the protein columns sorted on.
        /// </summary>
        private static List<string> ParseCsvLine(string line)
        {
            var fields = new List<string>();
            var field = new StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < line.Length; i++)
            {
                char ch = line[i];
                if (inQuotes)
                {
                    if (ch != '"')
                        field.Append(ch);
                    else if (i + 1 < line.Length && line[i + 1] == '"')
                        field.Append(line[++i]);
                    else
                        inQuotes = false;
                }
                else if (ch == '"')
                {
                    inQuotes = true;
                }
                else if (ch == ',')
                {
                    fields.Add(field.ToString());
                    field.Clear();
                }
                else
                {
                    field.Append(ch);
                }
            }
            fields.Add(field.ToString());
            return fields;
        }

        private class Row
        {
            public string Locator { get; set; }
            public string TextValue { get; set; }
            public double? NumberValue { get; set; }
        }
    }
}
