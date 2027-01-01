/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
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
using System.Linq;
using System.Threading;

namespace pwiz.Osprey.Core
{
    /// <summary>
    /// Types a library spectrum's peaks against the peptide's own ions, as Skyline does for a
    /// library, for a library that does not state them (a BiblioSpec .blib).
    ///
    /// <list type="number">
    /// <item><b>Most intense first:</b> each peak takes the preferred primary b or y ion within
    /// the search fragment tolerance that no peak has claimed. Each ion types one peak (as
    /// Skyline's library ranking lets each predicted ion match one peak), so two peaks at one m/z
    /// - a library listing <c>b2</c> and <c>b4^2</c> as two peaks - take the two ions rather than
    /// one twice.</item>
    /// <item><b>Preference among candidates:</b> the nearest, counting ions within
    /// <see cref="TIE_TOLERANCE"/> of each other as equally near; then the lower fragment charge
    /// (a <c>b2</c> over a <c>b4^2</c> at one m/z); then y before b, then the shorter ion, so
    /// the choice is always made. A peak with any candidate in reach is never left untyped: left
    /// Unknown, a peak reads as not produced by the peptide's fragmentation at all, which is worse
    /// than a possibly wrong choice between ions that each could have produced it.</item>
    /// <item><b>Losses last:</b> the peaks of a phosphopeptide that no primary ion explains are
    /// then typed, by the same rules, as the H3PO4 losses of its ions. The primary ions have had
    /// every peak by then, so a loss never takes a peak from one.</item>
    /// </list>
    ///
    /// <para>Candidates are the primary b and y ions of <see cref="FragmentLadder"/> - fragment
    /// charge 1 to min(precursor charge, 2) - and, for a peptide carrying a phosphorylated serine
    /// or threonine, the H3PO4 loss of each ion that spans one. No other loss is a candidate, and a
    /// peptide without one has the primary ions alone. Leaving a loss peak Unknown is not
    /// neutral: decoy generation would copy it, and the decoy would be scored on its target's own
    /// ion. The tolerance is
    /// the search's fragment tolerance, the one chromatogram extraction uses, so a peak typed y6
    /// is one extraction counts as y6; typing runs once per library, at the configured tolerance,
    /// before any run's MS2 calibration sets that run's extraction tolerance. A peak no
    /// unclaimed candidate reaches stays <see cref="IonType.Unknown"/>, which decoy generation
    /// copies unchanged.</para>
    ///
    /// <para>Typing runs over every peak of every library precursor - 4.8 million peaks of a
    /// 242,841-precursor library, 6.2 million precursors at Astral scale - so the per-peak path
    /// allocates nothing: the candidate window is scanned twice (nearest, then preferred) rather
    /// than collected and sorted. The rules above are a total order, so this is the same choice
    /// the sorted form made.</para>
    /// </summary>
    public static class FragmentTyping
    {
        /// <summary>
        /// Ions whose distances to a peak differ by less than this (Th) are equally near. Isobaric
        /// ions (<c>b2</c> and <c>b4^2</c> of one peptide) differ by at most a few 1e-6 Th of
        /// floating-point rounding; distinct ions of tryptic peptides come within 1e-4 Th of each
        /// other, so a wider window would let the charge preference override the nearer ion.
        /// </summary>
        public const double TIE_TOLERANCE = 1e-5;

        /// <summary>
        /// Types <paramref name="fragments"/> of the peptide <paramref name="sequence"/> carrying
        /// <paramref name="modifications"/> at <paramref name="precursorCharge"/>, in place, by the
        /// rules in the class summary. A typed peak gets the ion's type, ordinal, charge and loss;
        /// any other keeps its annotation. Counts go to <paramref name="stats"/> when it is
        /// not null.
        /// </summary>
        public static void TypeFragments(string sequence, IEnumerable<Modification> modifications,
            int precursorCharge, LibraryFragment[] fragments, FragmentToleranceConfig tolerance,
            FragmentTypingStats stats)
        {
            if (fragments.Length == 0)
                return;
            var candidates = new FragmentCandidates(sequence, modifications, precursorCharge);
            var claimed = new bool[candidates.SlotCount];
            int typed = 0;
            // The peaks no primary ion explains, most intense first, kept only where there are
            // losses to explain them.
            var unexplained = candidates.HasNeutralLosses ? new List<int>() : null;
            foreach (int i in IntensityOrder(fragments))
            {
                int slot = candidates.PreferredSlot(fragments[i].Mz, tolerance, claimed);
                if (slot < 0)
                {
                    unexplained?.Add(i);
                    continue;
                }
                fragments[i].Annotation = candidates.AnnotationOf(slot);
                claimed[slot] = true;
                typed++;
            }
            if (unexplained != null)
            {
                foreach (int i in unexplained)
                {
                    int slot = candidates.PreferredNeutralLossSlot(fragments[i].Mz, tolerance, claimed);
                    if (slot < 0)
                        continue;
                    fragments[i].Annotation = candidates.AnnotationOf(slot);
                    claimed[slot] = true;
                    typed++;
                }
            }
            stats?.Add(typed, fragments.Length - typed);
        }

        /// <summary>
        /// The ion Osprey's own typing gives each of <paramref name="fragments"/>, or null - the
        /// rules of <see cref="TypeFragments"/>, leaving the fragments as they are - for comparing
        /// with the types a library states.
        /// </summary>
        public static FragmentAnnotation?[] Compute(string sequence, IEnumerable<Modification> modifications,
            int precursorCharge, IReadOnlyList<LibraryFragment> fragments, FragmentToleranceConfig tolerance)
        {
            var copy = fragments.Select(f => new LibraryFragment
            {
                Mz = f.Mz,
                RelativeIntensity = f.RelativeIntensity,
                Annotation = new FragmentAnnotation { IonType = IonType.Unknown }
            }).ToArray();
            TypeFragments(sequence, modifications, precursorCharge, copy, tolerance, null);
            return copy.Select(f => f.Annotation.IonType == IonType.Unknown ? (FragmentAnnotation?)null : f.Annotation)
                .ToArray();
        }

        /// <summary>
        /// Whether <paramref name="annotation"/> is a primary ion: a b or y ion with no loss at
        /// charge 1 or 2. The only other ions typing produces are a phosphopeptide's H3PO4 losses
        /// (<see cref="FragmentCandidates.IsNeutralLoss"/>).
        /// </summary>
        public static bool IsPrimary(FragmentAnnotation annotation)
        {
            return (annotation.IonType == IonType.B || annotation.IonType == IonType.Y) &&
                   !annotation.HasNeutralLoss && annotation.Ordinal >= 1 &&
                   annotation.Charge >= 1 && annotation.Charge <= FragmentLadder.MAX_FRAGMENT_CHARGE;
        }

        /// <summary>
        /// The indexes of <paramref name="fragments"/> most intense first, so the ion a peak
        /// claims goes to the strongest peak it explains. Ties go to the lower m/z rather than
        /// the earlier row, so the typing does not depend on the order the library lists its
        /// peaks in (peaks equal in both are interchangeable), and then to the earlier row, so
        /// the order is total.
        /// </summary>
        private static int[] IntensityOrder(LibraryFragment[] fragments)
        {
            var order = new int[fragments.Length];
            for (int i = 0; i < order.Length; i++)
                order[i] = i;
            Array.Sort(order, (a, b) => // Array.Sort OK: the index is the last key, so the order is total
            {
                int byIntensity = fragments[b].RelativeIntensity.CompareTo(fragments[a].RelativeIntensity);
                if (byIntensity != 0)
                    return byIntensity;
                int byMz = fragments[a].Mz.CompareTo(fragments[b].Mz);
                return byMz != 0 ? byMz : a.CompareTo(b);
            });
            return order;
        }
    }

    /// <summary>
    /// The ions of one peptide precursor that <see cref="FragmentTyping"/> types peaks as: the
    /// applicable <see cref="FragmentLadder"/> slots, sorted by m/z so each peak is placed by
    /// binary search - the primary b and y ions, and apart from them the H3PO4 losses of a
    /// phosphopeptide's.
    /// </summary>
    public sealed class FragmentCandidates
    {
        private readonly int _length;
        private readonly double[] _ladder;
        private readonly int _typesPerPosition;
        private readonly SortedSlots _primary;
        // Null for a peptide that loses no H3PO4.
        private readonly SortedSlots _neutralLosses;

        public FragmentCandidates(string sequence, IEnumerable<Modification> modifications, int precursorCharge)
        {
            _length = sequence?.Length ?? 0;
            _ladder = FragmentLadder.Build(sequence, modifications, precursorCharge, true);
            _typesPerPosition = FragmentLadder.TypesPerPosition(_ladder.Length, _length);
            _primary = new SortedSlots(_ladder, _typesPerPosition, false);
            if (_typesPerPosition == FragmentLadder.TYPES_PER_POSITION_WITH_LOSS)
                _neutralLosses = new SortedSlots(_ladder, _typesPerPosition, true);
        }

        /// <summary>Slots of the ladder, applicable or not.</summary>
        public int SlotCount => _ladder.Length;

        /// <summary>Whether the peptide has H3PO4 losses to type peaks as.</summary>
        public bool HasNeutralLosses => _neutralLosses != null;

        /// <summary>Whether <paramref name="ion"/> is one of the peptide's H3PO4 losses.</summary>
        public bool IsNeutralLoss(FragmentAnnotation ion)
        {
            return ion.HasNeutralLoss && SlotOf(ion) >= 0;
        }

        /// <summary>
        /// Whether <paramref name="ion"/> is a candidate within <paramref name="tolerance"/> of a
        /// peak at <paramref name="peakMz"/> - an ion Osprey agrees could have produced the peak.
        /// </summary>
        public bool IsPossible(FragmentAnnotation ion, double peakMz, FragmentToleranceConfig tolerance)
        {
            int slot = SlotOf(ion);
            return slot >= 0 && double.IsFinite(peakMz) && tolerance.WithinTolerance(_ladder[slot], peakMz);
        }

        /// <summary>
        /// The slot of the preferred unclaimed primary ion within tolerance of the peak, or -1.
        /// A ppm tolerance is taken at the candidate's m/z, as extraction takes it.
        /// </summary>
        public int PreferredSlot(double peakMz, FragmentToleranceConfig tolerance, bool[] claimed)
        {
            return PreferredSlot(_primary, peakMz, tolerance, claimed);
        }

        /// <summary>As <see cref="PreferredSlot(double,FragmentToleranceConfig,bool[])"/>, of the peptide's H3PO4 losses.</summary>
        public int PreferredNeutralLossSlot(double peakMz, FragmentToleranceConfig tolerance, bool[] claimed)
        {
            return _neutralLosses == null ? -1 : PreferredSlot(_neutralLosses, peakMz, tolerance, claimed);
        }

        private int PreferredSlot(SortedSlots candidates, double peakMz, FragmentToleranceConfig tolerance, bool[] claimed)
        {
            var sortedMz = candidates.Mz;
            var sortedSlot = candidates.Slot;
            if (sortedMz.Length == 0 || !double.IsFinite(peakMz))
                return -1;
            double reach = tolerance.ToleranceDa(peakMz) * 1.01;
            int first = LowerBound(sortedMz, peakMz - reach);
            double high = peakMz + reach;
            // The nearest unclaimed candidate in reach, then the preferred of those equally
            // near it: the nearest, taking those within FragmentTyping.TIE_TOLERANCE of it as
            // equally near; then the lower fragment charge; then y before b; then the shorter
            // ion. Two passes over the window and no list, since typing runs over millions of
            // peaks.
            double nearest = double.PositiveInfinity;
            for (int i = first; i < sortedMz.Length && sortedMz[i] <= high; i++)
            {
                if (!claimed[sortedSlot[i]] && tolerance.WithinTolerance(sortedMz[i], peakMz))
                    nearest = Math.Min(nearest, Math.Abs(sortedMz[i] - peakMz));
            }
            if (double.IsPositiveInfinity(nearest))
                return -1;
            int best = -1;
            for (int i = first; i < sortedMz.Length && sortedMz[i] <= high; i++)
            {
                int slot = sortedSlot[i];
                if (claimed[slot] || !tolerance.WithinTolerance(sortedMz[i], peakMz) ||
                    Math.Abs(sortedMz[i] - peakMz) - nearest >= FragmentTyping.TIE_TOLERANCE)
                {
                    continue;
                }
                if (best < 0 || Prefer(slot, best))
                    best = slot;
            }
            return best;
        }

        public FragmentAnnotation AnnotationOf(int slot)
        {
            return new FragmentAnnotation
            {
                IonType = FragmentLadder.IonTypeOf(slot, _typesPerPosition),
                Ordinal = (byte)FragmentLadder.OrdinalOf(slot, _length, _typesPerPosition),
                Charge = (byte)FragmentLadder.ChargeOf(slot),
                NeutralLoss = FragmentLadder.IsNeutralLoss(slot, _typesPerPosition) ? NeutralLossCode.H3PO4 : NeutralLossCode.None
            };
        }

        /// <summary>
        /// Whether <paramref name="slot"/> is preferred to <paramref name="other"/> among ions
        /// equally near a peak: the lower fragment charge, then y before b, then the shorter ion.
        /// </summary>
        private bool Prefer(int slot, int other)
        {
            int byCharge = FragmentLadder.ChargeOf(slot).CompareTo(FragmentLadder.ChargeOf(other));
            if (byCharge != 0)
                return byCharge < 0;
            int byType = TypeRank(slot).CompareTo(TypeRank(other));
            if (byType != 0)
                return byType < 0;
            return FragmentLadder.OrdinalOf(slot, _length, _typesPerPosition) <
                   FragmentLadder.OrdinalOf(other, _length, _typesPerPosition);
        }

        private int TypeRank(int slot)
        {
            return FragmentLadder.IonTypeOf(slot, _typesPerPosition) == IonType.Y ? 0 : 1;
        }

        /// <summary>The slot of <paramref name="ion"/>, or -1 where it is no ion of this peptide the ladder carries.</summary>
        private int SlotOf(FragmentAnnotation ion)
        {
            int slot = FragmentLadder.SlotOf(ion, _length, _typesPerPosition);
            return slot < 0 || slot >= _ladder.Length || double.IsNaN(_ladder[slot]) ? -1 : slot;
        }

        /// <summary>The first index whose m/z is at least <paramref name="mz"/>.</summary>
        private static int LowerBound(double[] sortedMz, double mz)
        {
            int lo = 0, hi = sortedMz.Length;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (sortedMz[mid] < mz)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            return lo;
        }

        /// <summary>
        /// The applicable slots of one kind - primary ions, or losses - by m/z: the m/z values
        /// and, at the same index, the slot of each.
        /// </summary>
        private sealed class SortedSlots
        {
            public SortedSlots(double[] ladder, int typesPerPosition, bool neutralLoss)
            {
                int count = 0;
                for (int slot = 0; slot < ladder.Length; slot++)
                {
                    if (IsIncluded(ladder, slot, typesPerPosition, neutralLoss))
                        count++;
                }
                Mz = new double[count];
                Slot = new int[count];
                count = 0;
                for (int slot = 0; slot < ladder.Length; slot++)
                {
                    if (!IsIncluded(ladder, slot, typesPerPosition, neutralLoss))
                        continue;
                    Mz[count] = ladder[slot];
                    Slot[count++] = slot;
                }
                // The order among equal m/z does not matter: a peak's window scan visits every
                // candidate in reach, and the preference among them is a total order of its own.
                Array.Sort(Mz, Slot); // Array.Sort OK: equal keys are interchangeable here, see above
            }

            public double[] Mz { get; }
            public int[] Slot { get; }

            private static bool IsIncluded(double[] ladder, int slot, int typesPerPosition, bool neutralLoss)
            {
                return !double.IsNaN(ladder[slot]) &&
                       FragmentLadder.IsNeutralLoss(slot, typesPerPosition) == neutralLoss;
            }
        }
    }

    /// <summary>
    /// What <see cref="FragmentTyping.TypeFragments"/> did across a whole library. Counted from
    /// parallel loads, so the counts are updated atomically, once per spectrum.
    /// </summary>
    public sealed class FragmentTypingStats
    {
        private long _typed;
        private long _untyped;

        /// <summary>Peaks typed as a b or y ion, or the H3PO4 loss of one.</summary>
        public long Typed => Interlocked.Read(ref _typed);

        /// <summary>Peaks no unclaimed candidate reaches.</summary>
        public long Untyped => Interlocked.Read(ref _untyped);

        public long Total => Typed + Untyped;

        /// <summary>Counts one spectrum's peaks: <paramref name="typed"/> given an ion, <paramref name="untyped"/> left Unknown.</summary>
        public void Add(int typed, int untyped)
        {
            Interlocked.Add(ref _typed, typed);
            Interlocked.Add(ref _untyped, untyped);
        }
    }
}
