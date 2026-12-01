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
using System.Linq;
using System.Text;
using pwiz.Osprey.Core;
using Modifications = pwiz.Quasar.Search.Modifications;
using Peptide = pwiz.Quasar.Search.Peptide;

namespace pwiz.Quasar.Candidates
{
    /// <summary>
    /// A peptide form as the candidate file names it: residues, one modification mass per residue
    /// (0 for none) and a charge. Its <see cref="Key"/> rounds the masses to 2 decimals, the key
    /// candidates from several runs are merged on. Quasar Search's decoys are its targets pseudo-reversed:
    /// the first and last residues kept, the rest reversed with their modifications
    /// (<c>Peptide.Reverse</c>), which <see cref="Reverse"/> repeats.
    /// </summary>
    public sealed class PeptideForm : IEquatable<PeptideForm>
    {
        /// <summary>The modification names the precursor table for prediction takes, by mass to 2 decimals.</summary>
        private static readonly Dictionary<string, string> ALPHABASE_NAMES = new Dictionary<string, string>
        {
            { @"57.02", @"Carbamidomethyl@C" },
            { @"15.99", @"Oxidation@M" },
            { @"79.97", @"Phospho@S" }
        };

        private static readonly Dictionary<string, int> UNIMOD_IDS = new Dictionary<string, int>
        {
            { @"57.02", 4 },
            { @"15.99", 35 },
            { @"79.97", 21 }
        };

        public PeptideForm(string sequence, double[] modMasses, int charge)
        {
            if (modMasses.Length != sequence.Length)
                throw new ArgumentException($@"{modMasses.Length} modification masses for {sequence.Length} residues");
            Sequence = sequence;
            ModMasses = modMasses;
            Charge = charge;
            Key = MakeKey(sequence, modMasses, charge);
        }

        /// <summary>The form of a library entry: its residues, its modifications by zero-based position, its charge.</summary>
        public static PeptideForm FromLibraryEntry(LibraryEntry entry)
        {
            var masses = new double[entry.Sequence.Length];
            foreach (var modification in entry.Modifications)
            {
                if (modification.Position >= 0 && modification.Position < masses.Length)
                    masses[modification.Position] += modification.MassDelta;
            }
            return new PeptideForm(entry.Sequence, masses, entry.Charge) { Specificity = entry.Specificity };
        }

        /// <summary>The peptide's residues and modification masses (terminal ones on the end residue) at a charge.</summary>
        public static PeptideForm FromPeptide(Peptide peptide, Modifications mods, int charge)
        {
            string sequence = peptide.SequenceString;
            var masses = new double[sequence.Length];
            for (int i = 0; i < masses.Length; i++)
            {
                if (!peptide.Modifications[i].IsNone)
                    masses[i] += mods.Mass(peptide.Modifications[i]);
            }
            if (!peptide.NTerm.IsNone && masses.Length > 0)
                masses[0] += mods.Mass(peptide.NTerm);
            if (!peptide.CTerm.IsNone && masses.Length > 0)
                masses[masses.Length - 1] += mods.Mass(peptide.CTerm);
            return new PeptideForm(sequence, masses, charge) { Specificity = (PeptideSpecificity)peptide.Specificity };
        }

        public string Sequence { get; }

        /// <summary>The modification mass on each residue, 0 for none.</summary>
        public double[] ModMasses { get; }

        public int Charge { get; }

        /// <summary>
        /// Which termini of the peptide are specific cleavages, from its most specific occurrence
        /// in the database; a decoy has its target's. Not part of <see cref="Key"/>: the
        /// sequence decides it.
        /// </summary>
        public PeptideSpecificity Specificity { get; set; }

        /// <summary>The residues with each modification as [+mass] to 2 decimals, then /charge.</summary>
        public string Key { get; }

        /// <summary>The key without the charge.</summary>
        public string ModifiedKey => Key.Substring(0, Key.LastIndexOf('/'));

        /// <summary>The residues with I folded to L, the test for a decoy that is also a target peptide.</summary>
        public string FoldedSequence => Sequence.Replace('I', 'L');

        public bool HasModifications => ModMasses.Any(m => m != 0);

        /// <summary>The pseudo-reversed form: first and last residues kept, the rest reversed with their modifications.</summary>
        public PeptideForm Reverse()
        {
            int n = Sequence.Length;
            if (n <= 3)
                return new PeptideForm(Sequence, (double[])ModMasses.Clone(), Charge) { Specificity = Specificity };
            var residues = Sequence.ToCharArray();
            var masses = (double[])ModMasses.Clone();
            Array.Reverse(residues, 1, n - 2);
            Array.Reverse(masses, 1, n - 2);
            return new PeptideForm(new string(residues), masses, Charge) { Specificity = Specificity };
        }

        /// <summary>
        /// The modifications as the precursor table of Osprey's PredictLibrary names them: names
        /// and 1-based sites, ';'-separated. False when a modification has no known name.
        /// </summary>
        public bool TryGetAlphabaseMods(out string names, out string sites)
        {
            var nameList = new List<string>();
            var siteList = new List<string>();
            for (int i = 0; i < ModMasses.Length; i++)
            {
                if (ModMasses[i] == 0)
                    continue;
                if (!ALPHABASE_NAMES.TryGetValue(MassText(ModMasses[i]), out string name))
                {
                    names = sites = null;
                    return false;
                }
                // The table names a residue-specific modification at its residue.
                nameList.Add(name.Substring(0, name.IndexOf('@') + 1) + Sequence[i]);
                siteList.Add((i + 1).ToString(CultureInfo.InvariantCulture));
            }
            names = string.Join(@";", nameList);
            sites = string.Join(@";", siteList);
            return true;
        }

        /// <summary>The modified sequence as a library writes it, each modification's mass in brackets after its residue.</summary>
        public string ModifiedSequence()
        {
            var text = new StringBuilder(Sequence.Length + 16);
            for (int i = 0; i < Sequence.Length; i++)
            {
                text.Append(Sequence[i]);
                if (ModMasses[i] != 0)
                    text.Append('[').Append(ModMasses[i].ToString(@"+0.######;-0.######", CultureInfo.InvariantCulture)).Append(']');
            }
            return text.ToString();
        }

        /// <summary>The modifications as Osprey's library entry holds them, zero-based.</summary>
        public IReadOnlyList<Modification> ToOspreyModifications()
        {
            var list = new List<Modification>();
            for (int i = 0; i < ModMasses.Length; i++)
            {
                if (ModMasses[i] == 0)
                    continue;
                UNIMOD_IDS.TryGetValue(MassText(ModMasses[i]), out int unimod);
                list.Add(new Modification
                {
                    Position = i,
                    MassDelta = ModMasses[i],
                    UnimodId = unimod > 0 ? unimod : null
                });
            }
            return list;
        }

        public bool Equals(PeptideForm other)
        {
            return other != null && Key == other.Key;
        }

        public override bool Equals(object obj)
        {
            return Equals(obj as PeptideForm);
        }

        public override int GetHashCode()
        {
            return Key.GetHashCode();
        }

        public override string ToString()
        {
            return Key;
        }

        private static string MakeKey(string sequence, double[] modMasses, int charge)
        {
            var text = new StringBuilder(sequence.Length + 16);
            for (int i = 0; i < sequence.Length; i++)
            {
                text.Append(sequence[i]);
                if (modMasses[i] != 0)
                    text.Append('[').Append(modMasses[i].ToString(@"+0.00;-0.00", CultureInfo.InvariantCulture)).Append(']');
            }
            return text.Append('/').Append(charge.ToString(CultureInfo.InvariantCulture)).ToString();
        }

        private static string MassText(double mass)
        {
            return Math.Abs(mass).ToString(@"0.00", CultureInfo.InvariantCulture);
        }
    }
}
