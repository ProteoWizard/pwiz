/*
 * Original author: Rita Chupalov <ritach .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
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
using System.Drawing;
using System.Linq;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model.Lib
{
    /// <summary>
    /// Identifies a specific ion series: one ion type at one charge state, optionally
    /// with a neutral loss. Used to track which individual series are pinned or hovered.
    /// </summary>
    public readonly struct IonSeriesKey : IEquatable<IonSeriesKey>
    {
        public readonly IonType IonType;
        /// <summary>Signed adduct charge.</summary>
        public readonly int Charge;
        /// <summary>Neutral loss applied to this series; null for non-loss ions.</summary>
        public readonly TransitionLosses Losses;

        public IonSeriesKey(IonType ionType, int charge, TransitionLosses losses = null)
        {
            IonType = ionType;
            Charge = charge;
            Losses = losses;
        }

        /// <summary>
        /// Returns the group key this series belongs to. Non-loss ions of the same
        /// direction+charge share a group; each neutral-loss series gets its own group.
        /// </summary>
        public RulerGroupKey GroupKey => Losses == null
            ? new RulerGroupKey(IonType.IsNTerminal(), Charge, null, null)
            : new RulerGroupKey(IonType.IsNTerminal(), Charge, Losses, IonType);

        public bool Equals(IonSeriesKey other) =>
            IonType == other.IonType && Charge == other.Charge && Equals(Losses, other.Losses);
        public override bool Equals(object obj) => obj is IonSeriesKey other && Equals(other);
        public override int GetHashCode()
        {
            unchecked
            {
                int h = ((int)IonType * 397) ^ Charge;
                return (h * 397) ^ (Losses?.GetHashCode() ?? 0);
            }
        }
        public override string ToString() => Losses == null
            ? @$"{IonType} z={Charge}"
            : @$"{IonType}-{Math.Round(Losses.Mass, 1)} z={Charge}";
    }

    /// <summary>
    /// Identifies a ruler group. Non-loss groups merge all ion types of the same direction
    /// and charge (Losses == null, LossIonType == null). Each neutral-loss series is its
    /// own group, keyed by (direction, charge, losses, ion type).
    /// </summary>
    public readonly struct RulerGroupKey : IEquatable<RulerGroupKey>
    {
        /// <summary>True for b/a/c series; false for y/x/z series.</summary>
        public readonly bool IsNTerminal;

        /// <summary>Signed adduct charge (e.g. +1, +2, -1).</summary>
        public readonly int Charge;

        /// <summary>Neutral loss for this group; null for the shared non-loss group.</summary>
        public readonly TransitionLosses Losses;

        /// <summary>Ion type for loss groups; null for the shared non-loss group.</summary>
        public readonly IonType? LossIonType;

        public RulerGroupKey(bool isNTerminal, int charge, TransitionLosses losses, IonType? lossIonType)
        {
            IsNTerminal = isNTerminal;
            Charge = charge;
            Losses = losses;
            LossIonType = lossIonType;
        }

        public bool Equals(RulerGroupKey other) =>
            IsNTerminal == other.IsNTerminal && Charge == other.Charge
            && Equals(Losses, other.Losses) && LossIonType == other.LossIonType;

        public override bool Equals(object obj) =>
            obj is RulerGroupKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = (IsNTerminal.GetHashCode() * 397) ^ Charge;
                h = (h * 397) ^ (Losses?.GetHashCode() ?? 0);
                return (h * 397) ^ (LossIonType?.GetHashCode() ?? 0);
            }
        }

        public override string ToString() =>
            @$"{(IsNTerminal ? @"N" : @"C")}-terminal z={Charge}";
    }

    /// <summary>
    /// Holds drawing data for a single ion series within a ruler group.
    /// </summary>
    public class IonSeriesData
    {
        public IonType IonType { get; }
        public Color Color { get; }

        /// <summary>
        /// m/z boundaries: indices 0..nSeq-1 are ions at ordinals 1..nSeq;
        /// index nSeq is the molecular-ion endpoint.  Length = nSeq + 1.
        /// </summary>
        public double[] Boundaries { get; }

        /// <summary>
        /// Observed peak intensity in the main spectrum keyed by 1-based ordinal.
        /// Absent entries have no matched peak in the main panel.
        /// </summary>
        public IReadOnlyDictionary<int, double> PeakIntensities { get; }

        /// <summary>
        /// Observed peak intensity in the mirror spectrum (positive values; the mirror
        /// panel renders them inverted) keyed by 1-based ordinal. Null when there is no
        /// mirror panel; absent entries have no matched peak in the mirror.
        /// </summary>
        public IReadOnlyDictionary<int, double> MirrorPeakIntensities { get; }

        public IonSeriesData(IonType ionType, double[] boundaries,
            IReadOnlyDictionary<int, double> peakIntensities,
            IReadOnlyDictionary<int, double> mirrorPeakIntensities = null)
        {
            IonType = ionType;
            Color = IonTypeExtension.GetTypeColor(ionType);
            Boundaries = boundaries;
            PeakIntensities = peakIntensities;
            MirrorPeakIntensities = mirrorPeakIntensities;
        }
    }

    /// <summary>
    /// The sequence of a peptide laid out along the m/z axis of its spectrum, with a boundary at each fragment ion
    /// of one or more ion series sharing a direction, charge and loss. It has no drawing in it, so any user interface
    /// can draw it.
    /// </summary>
    public class IonSeriesRuler
    {
        /// <summary>How far down the chart the ruler in the first slot is, as a fraction of its height.</summary>
        public const float FIRST_SLOT_TOP = 0.04f;
        /// <summary>The distance from one slot to the next, as a fraction of the height of the chart.</summary>
        public const float SLOT_HEIGHT = 0.07f;

        private IonSeriesRuler(int slot, string[] intervalLabels, double[] referenceBoundaries, IReadOnlyList<IonSeriesData> series,
            int charge, string lossText)
        {
            Slot = slot;
            IntervalLabels = intervalLabels;
            ReferenceBoundaries = referenceBoundaries;
            Series = series;
            Charge = charge;
            LossText = lossText;
        }

        /// <summary>The position of the ruler among those shown together, 0 for the top one.</summary>
        public int Slot { get; }

        /// <summary>The residue of each interval between two of the <see cref="ReferenceBoundaries"/>.</summary>
        public string[] IntervalLabels { get; }

        /// <summary>The m/z boundaries the residues are centered between, one more than there are residues.</summary>
        public double[] ReferenceBoundaries { get; }

        /// <summary>The ion series whose fragments the ruler marks.</summary>
        public IReadOnlyList<IonSeriesData> Series { get; }

        /// <summary>The signed charge of the ions.</summary>
        public int Charge { get; }

        /// <summary>The neutral loss of the ions, such as "-18", or empty for none.</summary>
        public string LossText { get; }

        /// <summary>
        /// Whether a ruler can be drawn for a peptide: false for small molecules, which have no sequence, and for
        /// crosslinked peptides.
        /// </summary>
        public static bool IsApplicable(PeptideDocNode peptide)
        {
            return peptide != null && peptide.IsProteomic && !peptide.CrosslinkStructure.HasCrosslinks;
        }

        /// <summary>
        /// Resolves an observed peak to the ion series whose ruler should be shown when the
        /// peak is hovered. Picks the matched ion with the smallest absolute mass error —
        /// the best explanation for the peak — and returns its <see cref="IonSeriesKey"/>,
        /// or null when the peak has no matched ions. The chosen ion's losses (if any) become
        /// part of the key so neutral-loss series get their own ruler.
        /// </summary>
        public static IonSeriesKey? GetBestSeriesKey(LibraryRankedSpectrumInfo.RankedMI peakRmi)
        {
            if (peakRmi?.MatchedIons == null || peakRmi.MatchedIons.Count == 0)
                return null;

            MatchedFragmentIon bestIon = null;
            double bestError = double.MaxValue;
            foreach (var mfi in peakRmi.MatchedIons)
            {
                // Skip ions that don't have a positional sequence ladder. Precursor and
                // custom ion types aren't fragment series, so picking one as the hover
                // key would set HoveredSeriesKey to something the renderer can't draw
                // and leave the user with no visible ruler on a hovered peak.
                if (mfi.IonType == IonType.precursor || mfi.IonType == IonType.custom)
                    continue;
                double error = Math.Abs(SequenceMassCalc.GetPpm(mfi.PredictedMz,
                    mfi.PredictedMz - peakRmi.ObservedMz));
                // On an exact-tie ppm error, fall back to a deterministic secondary key
                // (IonType, Ordinal, |charge|) so the chosen ruler doesn't depend on the
                // MatchedIons insertion order.
                if (bestIon == null || error < bestError ||
                    (error == bestError && CompareIonTieBreak(mfi, bestIon) < 0))
                {
                    bestError = error;
                    bestIon = mfi;
                }
            }
            return bestIon == null
                ? null
                : new IonSeriesKey(bestIon.IonType, bestIon.Charge.AdductCharge, bestIon.Losses);
        }

        private static int CompareIonTieBreak(MatchedFragmentIon a, MatchedFragmentIon b)
        {
            int c = a.IonType.CompareTo(b.IonType);
            if (c != 0) return c;
            c = a.Ordinal.CompareTo(b.Ordinal);
            if (c != 0) return c;
            return Math.Abs(a.Charge.AdductCharge).CompareTo(Math.Abs(b.Charge.AdductCharge));
        }

        /// <summary>
        /// Creates the rulers for ion series, one for each group they belong to, in the order the groups first appear.
        /// </summary>
        /// <param name="settings">Settings of the document</param>
        /// <param name="peptide">Peptide whose sequence is laid out</param>
        /// <param name="precursor">Precursor of the spectrum</param>
        /// <param name="keys">The ion series to show</param>
        /// <param name="spectrum">The spectrum the rulers are drawn over</param>
        /// <param name="mirrorSpectrum">A spectrum drawn upside down beneath it, or null for none</param>
        public static IEnumerable<IonSeriesRuler> CreateRulers(SrmSettings settings, PeptideDocNode peptide,
            TransitionGroupDocNode precursor, IEnumerable<IonSeriesKey> keys, LibraryRankedSpectrumInfo spectrum,
            LibraryRankedSpectrumInfo mirrorSpectrum)
        {
            var groups = keys.GroupBy(key => key.GroupKey, key => key.IonType).ToList();
            if (groups.Count == 0)
                yield break;

            var calc = settings.GetFragmentCalc(precursor.TransitionGroup.LabelType, peptide.ExplicitMods);
            var plainTarget = peptide.Peptide.Target;
            var ionMasses = calc.GetFragmentIonMasses(plainTarget);
            int nSeq = ionMasses.GetLength(1);
            var precursorMass = calc.GetPrecursorFragmentMass(plainTarget);
            var allResidues = ParseModifiedSequenceResidues(peptide.ModifiedSequenceDisplay);

            // Matched-peak intensities keyed by ion identity including losses,
            // so non-loss and loss series resolve to their own matched peaks independently.
            var intensityLookup = BuildIntensityLookup(spectrum);
            // The matches in the mirror spectrum let the drop lines
            // choose the topmost endpoint between the two spectra.
            var mirrorIntensityLookup = mirrorSpectrum != null ? BuildIntensityLookup(mirrorSpectrum) : null;

            for (int slot = 0; slot < groups.Count; slot++)
            {
                var ruler = CreateRuler(groups[slot].Key, groups[slot].Distinct().ToList(), allResidues, ionMasses,
                    nSeq, precursorMass, intensityLookup, mirrorIntensityLookup, slot);
                if (ruler != null)
                    yield return ruler;
            }
        }

        private static Dictionary<(IonType, int, int, TransitionLosses), double>
            BuildIntensityLookup(LibraryRankedSpectrumInfo spectrumInfo)
        {
            var lookup = new Dictionary<(IonType, int, int, TransitionLosses), double>();
            foreach (var rmi in spectrumInfo.PeaksMatched)
            {
                if (rmi.MatchedIons == null) continue;
                foreach (var mfi in rmi.MatchedIons)
                {
                    lookup[(mfi.IonType, mfi.Charge.AdductCharge, mfi.Ordinal, mfi.Losses)] = rmi.Intensity;
                }
            }
            return lookup;
        }

        private static IonSeriesRuler CreateRuler(
            RulerGroupKey key,
            List<IonType> ionTypes,
            string[] allResidues,
            IonTable<TypedMass> ionMasses,
            int nSeq,
            TypedMass precursorMass,
            Dictionary<(IonType ionType, int charge, int ordinal, TransitionLosses losses), double> intensityLookup,
            Dictionary<(IonType ionType, int charge, int ordinal, TransitionLosses losses), double> mirrorIntensityLookup,
            int slot)
        {
            // Subtract the loss mass from each boundary so loss-ion rulers sit at the
            // correct m/z positions (e.g. y-18 is 18 Da lower than y).
            double lossMass = key.Losses?.Mass ?? 0;

            var seriesList = new List<IonSeriesData>();
            foreach (var ionType in ionTypes)
            {
                var boundaries = new double[nSeq + 1];
                bool valid = true;
                for (int k = 1; k <= nSeq; k++)
                {
                    var mass = ionMasses.GetIonValue(ionType, k);
                    if (mass <= 0) { valid = false; break; }
                    boundaries[k - 1] = SequenceMassCalc.GetMZ(mass - lossMass, key.Charge);
                }
                if (!valid) continue;
                boundaries[nSeq] = SequenceMassCalc.GetMZ(precursorMass - lossMass, key.Charge);

                var peakIntensities = new Dictionary<int, double>();
                Dictionary<int, double> mirrorPeakIntensities = null;
                for (int ordinal = 1; ordinal <= nSeq; ordinal++)
                {
                    if (intensityLookup.TryGetValue((ionType, key.Charge, ordinal, key.Losses), out double intensity))
                        peakIntensities[ordinal] = intensity;
                    if (mirrorIntensityLookup != null &&
                        mirrorIntensityLookup.TryGetValue((ionType, key.Charge, ordinal, key.Losses), out double mirrorIntensity))
                    {
                        mirrorPeakIntensities = mirrorPeakIntensities ?? new Dictionary<int, double>();
                        mirrorPeakIntensities[ordinal] = mirrorIntensity;
                    }
                }

                seriesList.Add(new IonSeriesData(ionType, boundaries, peakIntensities, mirrorPeakIntensities));
            }

            if (seriesList.Count == 0)
                return null;

            // Reference series for label positions: b for N-terminal, y for C-terminal
            var refIonType = key.IsNTerminal ? IonType.b : IonType.y;
            var refSeries = seriesList.FirstOrDefault(s => s.IonType == refIonType) ?? seriesList[0];

            // Residue labels
            var labels = new string[nSeq];
            if (key.IsNTerminal)
            {
                for (int i = 0; i < nSeq; i++)
                    labels[i] = i + 1 < allResidues.Length ? allResidues[i + 1] : string.Empty;
            }
            else
            {
                for (int i = 0; i < nSeq; i++)
                {
                    int ri = nSeq - i - 1;
                    labels[i] = ri >= 0 && ri < allResidues.Length ? allResidues[ri] : string.Empty;
                }
            }

            // Loss text shown in the group label, e.g. "-18" or "-98.1".
            string lossText = key.Losses == null ? string.Empty :
                @"-" + Math.Round(key.Losses.Mass, 1);

            return new IonSeriesRuler(slot, labels, refSeries.Boundaries, seriesList, key.Charge, lossText);
        }

        /// <summary>
        /// Splits a modified sequence display string (e.g. "PEPTM[+16.0]IDE") into
        /// per-residue tokens, preserving bracket-notation modifications.
        /// </summary>
        private static string[] ParseModifiedSequenceResidues(string modifiedSequence)
        {
            var residues = new List<string>();
            int i = 0;
            while (i < modifiedSequence.Length)
            {
                if (!char.IsUpper(modifiedSequence[i]))
                {
                    i++;
                    continue;
                }
                int start = i++;
                if (i < modifiedSequence.Length && modifiedSequence[i] == '[')
                {
                    while (i < modifiedSequence.Length && modifiedSequence[i] != ']')
                        i++;
                    if (i < modifiedSequence.Length)
                        i++;
                }
                residues.Add(modifiedSequence.Substring(start, i - start));
            }
            return residues.ToArray();
        }
    }
}
