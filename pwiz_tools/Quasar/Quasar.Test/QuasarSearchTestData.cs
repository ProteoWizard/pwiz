/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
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
using System.Text.Json;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// Reads the Rust Sage reference files in TestData/QuasarSearch (README.md there says how each
    /// was made) and the values in them, culture-invariantly.
    /// </summary>
    internal static class QuasarSearchTestData
    {
        public static string DataPath(string name)
        {
            return Path.Combine(AppContext.BaseDirectory, @"TestData", @"QuasarSearch", name);
        }

        /// <summary>
        /// The rows of a tab-separated file by column name, after a header line; lines starting
        /// with '#' are returned in <paramref name="comments"/> instead.
        /// </summary>
        public static List<Dictionary<string, string>> ReadTsv(string name, out List<string> comments)
        {
            comments = new List<string>();
            var rows = new List<Dictionary<string, string>>();
            string[] header = null;
            foreach (var line in File.ReadAllLines(DataPath(name)))
            {
                if (line.StartsWith(@"#", StringComparison.Ordinal))
                {
                    comments.Add(line);
                    continue;
                }

                var values = line.Split('\t');
                if (header == null)
                {
                    header = values;
                    continue;
                }

                rows.Add(header.Select((column, i) => (column, values[i])).ToDictionary(p => p.column, p => p.Item2));
            }

            return rows;
        }

        public static List<Dictionary<string, string>> ReadTsv(string name)
        {
            return ReadTsv(name, out _);
        }

        /// <summary>A JSON value, detached from its document.</summary>
        public static JsonElement Json(string json)
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }

        public static int Int(string text)
        {
            return int.Parse(text, CultureInfo.InvariantCulture);
        }

        /// <summary>Rust writes shortest round-trip text, so parsing recovers its exact f32.</summary>
        public static float Float(string text)
        {
            return float.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        /// <summary>An f32 from its bit pattern in hex.</summary>
        public static float FloatBits(string hex)
        {
            return BitConverter.UInt32BitsToSingle(uint.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        }

        /// <summary>The bit pattern of an f64 in hex, as the reference files write it.</summary>
        public static string Bits(double value)
        {
            return BitConverter.DoubleToUInt64Bits(value).ToString(@"x16", CultureInfo.InvariantCulture);
        }
    }
}
