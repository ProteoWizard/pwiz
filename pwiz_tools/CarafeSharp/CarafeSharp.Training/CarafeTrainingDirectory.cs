/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Based on Carafe (https://github.com/maccoss/carafe): the training files AIGear.java writes
 *   and src/main/resources/py/v2/ai.py reads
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
using pwiz.CarafeSharp.Core;
using pwiz.CarafeSharp.Models;

namespace pwiz.CarafeSharp.Training
{
    /// <summary>
    /// Reads the training data Carafe's Java writes for its Python fine-tuning:
    /// <c>psm_pdv.txt</c> (one row per training spectrum, with its row range in the fragment
    /// tables), <c>fragment_intensity_df.tsv</c> and <c>fragment_intensity_valid.tsv</c> (the
    /// matched intensities and the masking counts, columns b_z1, b_z2, y_z1, y_z2, one row per
    /// fragment position), and <c>rt_train_data.tsv</c>. Used to fine-tune on exactly the data
    /// Carafe trained on, which is how CarafeSharp's trainer is compared with Carafe's.
    /// </summary>
    public static class CarafeTrainingDirectory
    {
        public const string PSM_FILE = @"psm_pdv.txt";
        public const string INTENSITY_FILE = @"fragment_intensity_df.tsv";
        public const string VALID_FILE = @"fragment_intensity_valid.tsv";
        public const string RT_FILE = @"rt_train_data.tsv";

        private const char TAB = '\t';

        /// <summary>The non-modloss fragment columns, b_z1, b_z2, y_z1 and y_z2.</summary>
        private static readonly string[] FRAGMENT_COLUMNS =
            PeptdeepConstants.CHARGED_FRAG_TYPES.Take(PeptdeepConstants.NUM_NON_MODLOSS_FRAG_TYPES).ToArray();

        /// <summary>
        /// The columns of a fragment table: the four lossless ions, or all eight where Carafe ran
        /// in phosphorylation mode and measured the H3PO4 losses too. Reading four from an
        /// eight-column table would train the loss channels on nothing while Carafe trained them,
        /// so the width comes from the file.
        /// </summary>
        private static string[] FragmentColumns(TsvTable table)
        {
            return table.Columns.ContainsKey(PeptdeepConstants.CHARGED_FRAG_TYPES[PeptdeepConstants.NUM_NON_MODLOSS_FRAG_TYPES])
                ? PeptdeepConstants.CHARGED_FRAG_TYPES
                : FRAGMENT_COLUMNS;
        }

        /// <summary>
        /// The MS2 training spectra in <c>psm_pdv.txt</c> order. Carafe passes one collision energy
        /// and instrument for all of them (<c>--nce</c>, <c>--instrument</c>).
        /// </summary>
        public static IReadOnlyList<Ms2TrainingExample> ReadMs2(string directory, double nce, string instrument)
        {
            var psms = ReadTable(Path.Combine(directory, PSM_FILE));
            double[][] intensities = ReadFragmentTable(Path.Combine(directory, INTENSITY_FILE), out int columns);
            int validColumns = columns;
            double[][] invalid = File.Exists(Path.Combine(directory, VALID_FILE))
                ? ReadFragmentTable(Path.Combine(directory, VALID_FILE), out validColumns)
                : null;
            // The two tables are one table's intensities and their validity, so a width read from
            // one must not be used to cut the other: say which file disagrees, as this reader does
            // of every other malformed table, instead of failing inside Array.Copy.
            if (invalid != null && validColumns != columns)
                throw new InvalidDataException(string.Format(CultureInfo.InvariantCulture,
                    @"{0} has {1} fragment columns and {2} has {3}. They are one table's intensities and their validity, so they are the same width.",
                    INTENSITY_FILE, columns, VALID_FILE, validColumns));
            var examples = new List<Ms2TrainingExample>(psms.Rows.Count);
            foreach (var row in psms.Rows)
            {
                string sequence = psms.Get(row, @"peptide");
                var peptide = PeptideForm.FromAlphabase(sequence, psms.Get(row, @"mods"), psms.Get(row, @"mod_sites"));
                int charge = int.Parse(psms.Get(row, @"charge"), CultureInfo.InvariantCulture);
                int start = int.Parse(psms.Get(row, @"frag_start_idx"), CultureInfo.InvariantCulture);
                int stop = int.Parse(psms.Get(row, @"frag_stop_idx"), CultureInfo.InvariantCulture);
                if (stop - start != sequence.Length - 1)
                    throw new InvalidDataException(string.Format(@"{0}: {1} has fragment rows {2}-{3}.", PSM_FILE, sequence, start, stop));
                examples.Add(new Ms2TrainingExample(new PrecursorForm(peptide, charge), nce, instrument,
                    Flatten(intensities, start, stop, columns),
                    invalid == null ? new double[(stop - start) * columns] : Flatten(invalid, start, stop, columns)));
            }
            return examples;
        }

        /// <summary>The RT training rows of <c>rt_train_data.tsv</c>, one per identification.</summary>
        public static IReadOnlyList<RtTrainingExample> ReadRt(string directory)
        {
            var table = ReadTable(Path.Combine(directory, RT_FILE));
            return table.Rows.Select(row => new RtTrainingExample(
                PeptideForm.FromAlphabase(table.Get(row, @"sequence"), table.Get(row, @"mods"), table.Get(row, @"mod_sites")),
                double.Parse(table.Get(row, @"rt_norm"), NumberStyles.Float, CultureInfo.InvariantCulture))).ToArray();
        }

        /// <summary>
        /// Writes training rows as Carafe's training tables, the columns <see cref="ReadMs2"/> and
        /// <see cref="ReadRt"/> read (plus the ion counts), so CarafeSharp's training data can be
        /// inspected and compared with Carafe's by the same tools, and re-trained on.
        /// </summary>
        public static void Write(string directory, IReadOnlyList<RtTrainingExample> rt, IReadOnlyList<Ms2TrainingExample> ms2)
        {
            Directory.CreateDirectory(directory);
            using (var psms = new StreamWriter(Path.Combine(directory, PSM_FILE)))
            using (var intensities = new StreamWriter(Path.Combine(directory, INTENSITY_FILE)))
            using (var valid = new StreamWriter(Path.Combine(directory, VALID_FILE)))
            {
                // "\n" on every system, so the tables are the same bytes on Windows and Linux.
                psms.NewLine = intensities.NewLine = valid.NewLine = "\n";
                psms.WriteLine(string.Join(TAB, @"psm_id", @"peptide", @"charge", @"mods", @"mod_sites", @"frag_start_idx",
                    @"frag_stop_idx", @"n_valid_fragment_ions", @"n_total_matched_ions"));
                // One header covers the whole table, and a phosphorylation-mode training set is
                // mixed: a phosphopeptide carries the four H3PO4 loss columns, every other peptide
                // keeps four slots, because no loss reaches it. So the file is as wide as its widest
                // example and a narrow one's loss columns are written as the zeros they stand for,
                // which is what alphabase's calc_modloss_mass leaves them as. Taking the width from
                // the first example instead would read past a narrow one or silently interleave it.
                var fragmentColumns = ms2.Any(e => e.FragmentTypes == PeptdeepConstants.CHARGED_FRAG_TYPES.Length)
                    ? PeptdeepConstants.CHARGED_FRAG_TYPES
                    : FRAGMENT_COLUMNS;
                string header = string.Join(TAB, fragmentColumns);
                intensities.WriteLine(header);
                valid.WriteLine(header);
                int row = 0;
                for (int i = 0; i < ms2.Count; i++)
                {
                    var example = ms2[i];
                    int rows = example.Precursor.Peptide.Length - 1;
                    int matched = example.Intensities.Count(v => v > 0);
                    int validMatched = Enumerable.Range(0, example.Intensities.Length)
                        .Count(s => example.Intensities[s] > 0 && example.Invalid[s] <= 0);
                    psms.WriteLine(string.Join(TAB, (i + 1).ToString(CultureInfo.InvariantCulture), example.Sequence,
                        example.Precursor.Charge.ToString(CultureInfo.InvariantCulture), example.Precursor.Peptide.ModsText,
                        example.Precursor.Peptide.ModSitesText, row.ToString(CultureInfo.InvariantCulture),
                        (row + rows).ToString(CultureInfo.InvariantCulture), validMatched.ToString(CultureInfo.InvariantCulture),
                        matched.ToString(CultureInfo.InvariantCulture)));
                    for (int r = 0; r < rows; r++)
                    {
                        var cells = Enumerable.Range(0, fragmentColumns.Length)
                            .Select(k => k < example.FragmentTypes ? r * example.FragmentTypes + k : -1).ToArray();
                        intensities.WriteLine(string.Join(TAB, cells.Select(c =>
                            (c < 0 ? 0f : example.Intensities[c]).ToString(@"R", CultureInfo.InvariantCulture))));
                        valid.WriteLine(string.Join(TAB, cells.Select(c =>
                            (c < 0 ? 0 : example.Invalid[c]).ToString(CultureInfo.InvariantCulture))));
                    }
                    row += rows;
                }
            }
            using (var rtFile = new StreamWriter(Path.Combine(directory, RT_FILE)))
            {
                rtFile.NewLine = "\n";
                rtFile.WriteLine(string.Join(TAB, @"peptide", @"sequence", @"mods", @"mod_sites", @"rt_norm"));
                foreach (var example in rt)
                {
                    rtFile.WriteLine(string.Join(TAB, example.Peptide.Sequence, example.Peptide.Sequence, example.Peptide.ModsText,
                        example.Peptide.ModSitesText, example.RtNorm.ToString(@"R", CultureInfo.InvariantCulture)));
                }
            }
        }

        private static double[] Flatten(double[][] table, int start, int stop, int columns)
        {
            var values = new double[(stop - start) * columns];
            for (int row = start; row < stop; row++)
                Array.Copy(table[row], 0, values, (row - start) * columns, columns);
            return values;
        }

        /// <summary>
        /// A fragment table as rows of b_z1, b_z2, y_z1, y_z2; a missing column reads as 0, as
        /// Carafe fills it.
        /// </summary>
        private static double[][] ReadFragmentTable(string path, out int columns)
        {
            var table = ReadTable(path);
            var names = FragmentColumns(table);
            columns = names.Length;
            var indexes = names.Select(c => table.Columns.TryGetValue(c, out int i) ? i : -1).ToArray();
            return table.Rows.Select(row => indexes.Select(i => i < 0 || string.IsNullOrEmpty(row[i])
                ? 0.0
                : double.Parse(row[i], NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray()).ToArray();
        }

        private static TsvTable ReadTable(string path)
        {
            using (var reader = new StreamReader(path))
            {
                string header = reader.ReadLine() ?? throw new InvalidDataException(path + @" is empty.");
                var columns = header.Split('\t').Select((name, index) => (name, index))
                    .ToDictionary(p => p.name, p => p.index, StringComparer.Ordinal);
                var rows = new List<string[]>();
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.Length > 0)
                        rows.Add(line.Split('\t'));
                }
                return new TsvTable(path, columns, rows);
            }
        }

        private sealed class TsvTable
        {
            private readonly string _path;

            public TsvTable(string path, Dictionary<string, int> columns, List<string[]> rows)
            {
                _path = path;
                Columns = columns;
                Rows = rows;
            }

            public Dictionary<string, int> Columns { get; }

            public List<string[]> Rows { get; }

            /// <summary>A cell by column name; an absent trailing cell reads as empty.</summary>
            public string Get(string[] row, string column)
            {
                if (!Columns.TryGetValue(column, out int index))
                    throw new InvalidDataException(string.Format(@"{0} has no column {1}.", _path, column));
                return index < row.Length ? row[index] : string.Empty;
            }
        }
    }
}
