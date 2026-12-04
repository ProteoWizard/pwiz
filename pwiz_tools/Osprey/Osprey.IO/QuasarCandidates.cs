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
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Parquet;
using Parquet.Schema;
using pwiz.Common.SystemUtil;
using pwiz.Osprey.Core;

namespace pwiz.Osprey.IO
{
    /// <summary>
    /// One precursor of a Quasar candidate file: a target the fast library-free search found a
    /// chance of detecting, or its decoy, the two sharing <see cref="Pair"/>. A decoy is the one the
    /// search competed the target against, so the library keeps the selection fair.
    /// </summary>
    public sealed class QuasarCandidate
    {
        /// <summary>The pair the target and its decoy share, from 1.</summary>
        public int Pair { get; set; }
        public bool Decoy { get; set; }
        /// <summary>True when every protein of the target is an entrapment protein; its decoy shares it.</summary>
        public bool Entrapment { get; set; }
        /// <summary>The residues, unmodified.</summary>
        public string Sequence { get; set; }
        /// <summary>The modifications as a CarafeSharp precursor table names them (alphabase, ';'-separated).</summary>
        public string Mods { get; set; }
        /// <summary>The modifications' 1-based residues, ';'-separated.</summary>
        public string ModSites { get; set; }
        /// <summary>The modifications' mass deltas, ';'-separated, in the order of <see cref="ModSites"/>.</summary>
        public string ModMasses { get; set; }
        public int Charge { get; set; }
        /// <summary>The proteins, ';'-separated; a decoy's carry the file's decoy prefix.</summary>
        public string Proteins { get; set; }
        public PeptideSpecificity Specificity { get; set; }
        /// <summary>The search's scores, in the order of <see cref="QuasarCandidates.ScoreNames"/>; NaN where none.</summary>
        public float[] Scores { get; set; }

        /// <summary>The key a predicted library entry of this precursor has (<see cref="QuasarCandidates.EntryKey"/>).</summary>
        public string Key
        {
            get
            {
                var sites = Split(ModSites);
                var masses = Split(ModMasses);
                var mods = new List<(int Position, double Mass)>(sites.Length);
                for (int i = 0; i < sites.Length; i++)
                {
                    mods.Add((int.Parse(sites[i], CultureInfo.InvariantCulture) - 1,
                        double.Parse(masses[i], CultureInfo.InvariantCulture)));
                }
                return QuasarCandidates.Key(Sequence, Charge, mods);
            }
        }

        private static string[] Split(string list)
        {
            return string.IsNullOrEmpty(list) ? Array.Empty<string>() : list.Split(';');
        }
    }

    /// <summary>
    /// Quasar's candidate file (<c>.qsr</c>, parquet): the peptides of a FASTA, with their
    /// variable modifications and charges, that a fast library-free search of a few runs found a
    /// chance of detecting, each with the decoy it competed against, its proteins, specificity
    /// class and the search's scores; and in the footer the settings that made it. Osprey predicts
    /// a library from it (and tunes on it), so a search space too large for Osprey becomes one it
    /// can search. The score columns are open: every column named <c>score_*</c> is a score.
    /// </summary>
    public sealed class QuasarCandidates
    {
        /// <summary>The file extension.</summary>
        public const string EXT = @".qsr";

        /// <summary>The format this build writes and reads.</summary>
        public const int FORMAT_VERSION = 1;

        /// <summary>The footer key of the format version.</summary>
        public const string KEY_FORMAT_VERSION = @"quasar.format_version";
        /// <summary>The footer key of the prefix that marks a decoy's proteins.</summary>
        public const string KEY_DECOY_PREFIX = @"quasar.decoy_prefix";

        /// <summary>The prefix of a score column.</summary>
        public const string SCORE_PREFIX = @"score_";

        private const int ROWS_PER_GROUP = 1 << 20;

        /// <summary>The column separator of a precursor table.</summary>
        private const string TAB = "\t";

        private const string COLUMN_PAIR = @"pair";
        private const string COLUMN_DECOY = @"decoy";
        private const string COLUMN_ENTRAPMENT = @"entrapment";
        private const string COLUMN_SEQUENCE = @"sequence";
        private const string COLUMN_MODS = @"mods";
        private const string COLUMN_MOD_SITES = @"mod_sites";
        private const string COLUMN_MOD_MASSES = @"mod_masses";
        private const string COLUMN_CHARGE = @"charge";
        private const string COLUMN_PROTEINS = @"proteins";
        private const string COLUMN_SPECIFICITY = @"specificity";

        private static readonly string[] REQUIRED_COLUMNS =
        {
            COLUMN_PAIR, COLUMN_DECOY, COLUMN_ENTRAPMENT, COLUMN_SEQUENCE, COLUMN_MODS, COLUMN_MOD_SITES,
            COLUMN_MOD_MASSES, COLUMN_CHARGE, COLUMN_PROTEINS, COLUMN_SPECIFICITY
        };

        /// <summary>True when <paramref name="path"/> names a candidate file.</summary>
        public static bool IsCandidateFile(string path)
        {
            return path != null && path.EndsWith(EXT, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The key of a precursor: residues, charge and every modification's 0-based residue and
        /// mass to 0.01 Da, which a candidate and the entry predicted for it share.
        /// </summary>
        public static string Key(string sequence, int charge, IEnumerable<(int Position, double Mass)> mods)
        {
            var text = new StringBuilder(sequence).Append('/').Append(charge.ToString(CultureInfo.InvariantCulture));
            foreach (var mod in mods.OrderBy(m => m.Position))
            {
                text.Append('/').Append(mod.Position.ToString(CultureInfo.InvariantCulture)).Append(':')
                    .Append(mod.Mass.ToString(@"0.00", CultureInfo.InvariantCulture));
            }
            return text.ToString();
        }

        /// <summary>The key of a library entry (<see cref="Key"/>).</summary>
        public static string EntryKey(LibraryEntry entry)
        {
            return Key(entry.Sequence, entry.Charge, entry.Modifications.Select(m => (m.Position, m.MassDelta)));
        }

        /// <summary>Reads a candidate file; refused when its format is not this build's or a column is missing.</summary>
        public static QuasarCandidates Read(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var reader = RunSync(ParquetReader.CreateAsync(stream));
                try
                {
                    var metadata = new Dictionary<string, string>(reader.CustomMetadata, StringComparer.Ordinal);
                    metadata.TryGetValue(KEY_FORMAT_VERSION, out string version);
                    if (version != FORMAT_VERSION.ToString(CultureInfo.InvariantCulture))
                    {
                        throw new InvalidDataException(string.Format(OspreyIOResources.QuasarCandidates_Read__0__is_Quasar_candidate_format__1___this_build_reads_format__2__,
                            path, version ?? string.Empty, FORMAT_VERSION));
                    }
                    var fields = reader.Schema.GetDataFields().ToDictionary(f => f.Name, StringComparer.Ordinal);
                    foreach (string column in REQUIRED_COLUMNS)
                    {
                        if (!fields.ContainsKey(column))
                            throw new InvalidDataException(string.Format(OspreyIOResources.QuasarCandidates_Read__0__has_no__1__column_, path, column));
                    }
                    var scoreNames = fields.Keys.Where(name => name.StartsWith(SCORE_PREFIX, StringComparison.Ordinal))
                        .Select(name => name.Substring(SCORE_PREFIX.Length)).ToList();
                    var rows = new List<QuasarCandidate>();
                    for (int g = 0; g < reader.RowGroupCount; g++)
                    {
                        using (var group = reader.OpenRowGroupReader(g))
                        {
                            int n = checked((int)group.RowCount);
                            var pairs = ReadColumn<int>(group, fields[COLUMN_PAIR], n);
                            var decoys = ReadColumn<bool>(group, fields[COLUMN_DECOY], n);
                            var entrapment = ReadColumn<bool>(group, fields[COLUMN_ENTRAPMENT], n);
                            var sequences = ReadText(group, fields[COLUMN_SEQUENCE], n);
                            var mods = ReadText(group, fields[COLUMN_MODS], n);
                            var sites = ReadText(group, fields[COLUMN_MOD_SITES], n);
                            var masses = ReadText(group, fields[COLUMN_MOD_MASSES], n);
                            var charges = ReadColumn<int>(group, fields[COLUMN_CHARGE], n);
                            var proteins = ReadText(group, fields[COLUMN_PROTEINS], n);
                            var specificity = ReadColumn<byte>(group, fields[COLUMN_SPECIFICITY], n);
                            var scores = scoreNames.Select(name => ReadColumn<float>(group, fields[SCORE_PREFIX + name], n)).ToArray();
                            for (int i = 0; i < n; i++)
                            {
                                rows.Add(new QuasarCandidate
                                {
                                    Pair = pairs[i],
                                    Decoy = decoys[i],
                                    Entrapment = entrapment[i],
                                    Sequence = sequences[i],
                                    Mods = mods[i] ?? string.Empty,
                                    ModSites = sites[i] ?? string.Empty,
                                    ModMasses = masses[i] ?? string.Empty,
                                    Charge = charges[i],
                                    Proteins = proteins[i] ?? string.Empty,
                                    Specificity = (PeptideSpecificity)specificity[i],
                                    Scores = scores.Select(column => column[i]).ToArray()
                                });
                            }
                        }
                    }
                    return new QuasarCandidates(scoreNames, metadata, rows);
                }
                finally
                {
                    RunSync(reader.DisposeAsync());
                }
            }
        }

        public QuasarCandidates(IReadOnlyList<string> scoreNames, IReadOnlyDictionary<string, string> metadata,
            IReadOnlyList<QuasarCandidate> rows)
        {
            ScoreNames = scoreNames ?? Array.Empty<string>();
            Metadata = metadata ?? new Dictionary<string, string>();
            Rows = rows;
        }

        /// <summary>The scores each row carries, without the column prefix.</summary>
        public IReadOnlyList<string> ScoreNames { get; }

        /// <summary>The footer: the settings that made the file.</summary>
        public IReadOnlyDictionary<string, string> Metadata { get; }

        public IReadOnlyList<QuasarCandidate> Rows { get; }

        /// <summary>The prefix of a decoy's proteins, from the footer.</summary>
        public string DecoyPrefix => Metadata.TryGetValue(KEY_DECOY_PREFIX, out string prefix) ? prefix : null;

        /// <summary>Writes the file, the format version added to the footer.</summary>
        public void Write(string path)
        {
            var footer = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in Metadata)
                footer[pair.Key] = pair.Value;
            footer[KEY_FORMAT_VERSION] = FORMAT_VERSION.ToString(CultureInfo.InvariantCulture);
            var pairField = new DataField<int>(COLUMN_PAIR);
            var decoyField = new DataField<bool>(COLUMN_DECOY);
            var entrapmentField = new DataField<bool>(COLUMN_ENTRAPMENT);
            var sequenceField = TextField(COLUMN_SEQUENCE);
            var modsField = TextField(COLUMN_MODS);
            var sitesField = TextField(COLUMN_MOD_SITES);
            var massesField = TextField(COLUMN_MOD_MASSES);
            var chargeField = new DataField<int>(COLUMN_CHARGE);
            var proteinsField = TextField(COLUMN_PROTEINS);
            var specificityField = new DataField<byte>(COLUMN_SPECIFICITY);
            var scoreFields = ScoreNames.Select(name => new DataField<float>(SCORE_PREFIX + name)).ToArray();
            var schema = new ParquetSchema(new Field[]
            {
                pairField, decoyField, entrapmentField, sequenceField, modsField, sitesField, massesField, chargeField,
                proteinsField, specificityField
            }.Concat(scoreFields).ToArray());
            using (var saver = new SimpleFileSaver(path))
            {
                using (var stream = new FileStream(saver.SafeName, FileMode.Create, FileAccess.Write))
                {
                    var options = new ParquetOptions
                    {
                        CompressionMethod = CompressionMethod.Zstd,
                        // Parquet.Net's default is Zstd level 19, many times slower than Optimal
                        CompressionLevel = CompressionLevel.Optimal,
                    };
                    var writer = RunSync(ParquetWriter.CreateAsync(schema, stream, options));
                    writer.CustomMetadata = footer;
                    for (int start = 0; start < Rows.Count; start += ROWS_PER_GROUP)
                    {
                        var chunk = Rows.Skip(start).Take(ROWS_PER_GROUP).ToArray();
                        using (var group = writer.CreateRowGroup())
                        {
                            RunSync(group.WriteAsync(pairField, new ReadOnlyMemory<int>(chunk.Select(r => r.Pair).ToArray())));
                            RunSync(group.WriteAsync(decoyField, new ReadOnlyMemory<bool>(chunk.Select(r => r.Decoy).ToArray())));
                            RunSync(group.WriteAsync(entrapmentField, new ReadOnlyMemory<bool>(chunk.Select(r => r.Entrapment).ToArray())));
                            RunSync(group.WriteAsync(sequenceField, chunk.Select(r => r.Sequence).ToArray()));
                            RunSync(group.WriteAsync(modsField, chunk.Select(r => r.Mods ?? string.Empty).ToArray()));
                            RunSync(group.WriteAsync(sitesField, chunk.Select(r => r.ModSites ?? string.Empty).ToArray()));
                            RunSync(group.WriteAsync(massesField, chunk.Select(r => r.ModMasses ?? string.Empty).ToArray()));
                            RunSync(group.WriteAsync(chargeField, new ReadOnlyMemory<int>(chunk.Select(r => r.Charge).ToArray())));
                            RunSync(group.WriteAsync(proteinsField, chunk.Select(r => r.Proteins ?? string.Empty).ToArray()));
                            RunSync(group.WriteAsync(specificityField, new ReadOnlyMemory<byte>(chunk.Select(r => (byte)r.Specificity).ToArray())));
                            for (int s = 0; s < scoreFields.Length; s++)
                            {
                                int score = s;
                                var values = chunk.Select(r => r.Scores != null && score < r.Scores.Length ? r.Scores[score] : float.NaN).ToArray();
                                RunSync(group.WriteAsync(scoreFields[s], new ReadOnlyMemory<float>(values)));
                            }
                        }
                    }
                    // Writes the footer
                    RunSync(writer.DisposeAsync());
                }
                saver.Commit();
            }
        }

        /// <summary>
        /// Writes the precursors <paramref name="include"/> keeps as a CarafeSharp precursor table
        /// (<c>sequence</c>, <c>mods</c>, <c>mod_sites</c>, <c>charge</c>, <c>protein_id</c>), the
        /// table its prediction reads. Returns the number of rows written.
        /// </summary>
        public int WritePrecursorTable(string path, Func<QuasarCandidate, bool> include)
        {
            int count = 0;
            using (var saver = new SimpleFileSaver(path))
            {
                using (var writer = new StreamWriter(saver.SafeName, false, new UTF8Encoding(false)))
                {
                    writer.Write(string.Join(TAB, @"sequence", @"mods", @"mod_sites", @"charge", @"protein_id"));
                    writer.Write('\n');
                    foreach (var row in Rows.Where(include))
                    {
                        writer.Write(string.Join(TAB, row.Sequence, row.Mods, row.ModSites,
                            row.Charge.ToString(CultureInfo.InvariantCulture), row.Proteins));
                        writer.Write('\n');
                        count++;
                    }
                }
                saver.Commit();
            }
            return count;
        }

        /// <summary>
        /// The library of the precursors <paramref name="include"/> keeps, from the entries predicted
        /// for them: each target and its decoy under one pairing id, decoys flagged, with the file's
        /// proteins and specificity. A pair either of whose members has no prediction is left out.
        /// </summary>
        public List<LibraryEntry> PairPredicted(IEnumerable<LibraryEntry> predicted, Func<QuasarCandidate, bool> include)
        {
            var byKey = new Dictionary<string, LibraryEntry>(StringComparer.Ordinal);
            foreach (var entry in predicted)
                byKey[EntryKey(entry)] = entry;
            var library = new List<LibraryEntry>();
            foreach (var pair in Rows.Where(include).GroupBy(r => r.Pair).OrderBy(g => g.Key))
            {
                var target = pair.FirstOrDefault(r => !r.Decoy);
                var decoy = pair.FirstOrDefault(r => r.Decoy);
                if (target == null || decoy == null ||
                    !byKey.TryGetValue(target.Key, out var targetEntry) || !byKey.TryGetValue(decoy.Key, out var decoyEntry))
                {
                    continue;
                }
                uint id = (uint)pair.Key;
                library.Add(Entry(targetEntry, target, id));
                library.Add(Entry(decoyEntry, decoy, id | LibraryEntry.DECOY_ID_BIT));
            }
            return library;
        }

        private static LibraryEntry Entry(LibraryEntry predicted, QuasarCandidate row, uint id)
        {
            return new LibraryEntry(id, predicted.Sequence, predicted.ModifiedSequence, predicted.Charge, predicted.PrecursorMz,
                predicted.RetentionTime)
            {
                Modifications = predicted.Modifications,
                Fragments = predicted.Fragments,
                ProteinIds = row.Proteins.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries),
                IsDecoy = row.Decoy,
                // Quasar marks entrapment proteins with its own prefix, not FDRBench's accession
                // marker, so the flag is the only way the library's DecoyPairs learn of it
                IsEntrapment = row.Entrapment,
                PairingId = id & ~LibraryEntry.DECOY_ID_BIT,
                Specificity = row.Specificity
            };
        }

        private static DataField TextField(string name)
        {
            return new DataField(name, typeof(string), isNullable: true, isArray: false);
        }

        private static T[] ReadColumn<T>(ParquetRowGroupReader group, DataField field, int n) where T : struct
        {
            var values = new T[n];
            RunSync(group.ReadAsync(field, values.AsMemory()));
            return values;
        }

        private static string[] ReadText(ParquetRowGroupReader group, DataField field, int n)
        {
            var values = new string[n];
            RunSync(group.ReadAsync(field, values.AsMemory()));
            return values;
        }

        // Synchronously bridge an async Parquet.Net call, as ParquetScoreCache does: these run with
        // no captured SynchronizationContext, so GetResult cannot deadlock, and it rethrows the
        // original exception rather than an AggregateException.
        private static T RunSync<T>(Task<T> task)
        {
            return task.GetAwaiter().GetResult();
        }

        private static void RunSync(Task task)
        {
            task.GetAwaiter().GetResult();
        }

        private static void RunSync(ValueTask task)
        {
            task.GetAwaiter().GetResult();
        }
    }
}
