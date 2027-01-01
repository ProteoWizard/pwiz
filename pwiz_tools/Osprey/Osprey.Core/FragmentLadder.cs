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
using System.Linq;

namespace pwiz.Osprey.Core
{
    /// <summary>
    /// The full b/y fragment ladder of a peptide at fragment charges 1 and 2, laid out in
    /// AlphaPeptDeep's slot order so a consumer that trains an intensity predictor can read
    /// the arrays without a key: slot <c>p * 4 + t</c> for cleavage position
    /// <c>p = 0 .. L-2</c> (after residue <c>p</c>) and ion type
    /// <c>t = 0 b(z=1), 1 b(z=2), 2 y(z=1), 3 y(z=2)</c>. Position <c>p</c> holds
    /// <c>b(p+1)</c> and <c>y(L-1-p)</c>, so the two ions of a slot pair are complementary.
    ///
    /// <para>A slot is NOT applicable - its m/z is NaN - when its fragment charge exceeds
    /// <c>min(precursor charge, 2)</c>, or when the ion spans a residue with no standard mass.
    /// m/z comes from <see cref="PeptideFragmentMass.CalculateFragmentMz"/>, the same residue
    /// masses and order of additions decoy generation uses. <see cref="FragmentTyping"/> types
    /// library peaks against these slots.</para>
    /// </summary>
    public static class FragmentLadder
    {
        /// <summary>Ion-type slots per cleavage position.</summary>
        public const int TYPES_PER_POSITION = 4;

        /// <summary>
        /// Ion-type slots per cleavage position with the neutral-loss ions: the four above, then
        /// <c>4 b-H3PO4(z=1), 5 b-H3PO4(z=2), 6 y-H3PO4(z=1), 7 y-H3PO4(z=2)</c>, AlphaPeptDeep's
        /// modloss columns in its order.
        /// </summary>
        public const int TYPES_PER_POSITION_WITH_LOSS = 8;

        /// <summary>UniMod id of phosphorylation, the one modification whose loss the ladder carries.</summary>
        public const int PHOSPHO_UNIMOD_ID = 21;

        /// <summary>Monoisotopic mass of phosphorylation, for a library that gave no UniMod id.</summary>
        public const double PHOSPHO_MASS = 79.96633;

        /// <summary>How far a modification's mass may sit from <see cref="PHOSPHO_MASS"/> and still be one.</summary>
        public const double PHOSPHO_MASS_TOLERANCE = 0.001;

        /// <summary>The highest fragment charge the ladder carries.</summary>
        public const int MAX_FRAGMENT_CHARGE = 2;

        /// <summary>Number of slots for a peptide of <paramref name="length"/> residues.</summary>
        public static int SlotCount(int length)
        {
            return length < 2 ? 0 : TYPES_PER_POSITION * (length - 1);
        }

        /// <summary>
        /// Ion-type slots per cleavage position in a ladder of <paramref name="slotCount"/> slots
        /// for a peptide of <paramref name="length"/> residues: <see cref="TYPES_PER_POSITION"/>,
        /// or <see cref="TYPES_PER_POSITION_WITH_LOSS"/> where it carries the loss ions. How a
        /// consumer reads a ladder, or a training export's per-ion arrays, without being told.
        /// </summary>
        public static int TypesPerPosition(int slotCount, int length)
        {
            return length < 2 ? 0 : slotCount / (length - 1);
        }

        /// <summary>
        /// The H3PO4 loss of each ion of <paramref name="sequence"/>, laid out as alphabase's
        /// <c>calc_modloss_mass</c> lays it out: index 0 the N terminus, 1 to <c>L</c> the
        /// residues, and <c>L + 1</c> the C terminus. 0 where no phosphorylation sits. Null when
        /// none does, which is why a ladder of an unmodified peptide stays four slots wide.
        /// </summary>
        public static double[] PhosphoLossSites(string sequence, IEnumerable<Modification> modifications)
        {
            if (string.IsNullOrEmpty(sequence) || modifications == null)
                return null;
            int length = sequence.Length;
            // Allocated at the first site: typing asks this of every precursor of a library.
            double[] sites = null;
            foreach (var m in modifications)
            {
                if (m.Position < 0 || m.Position >= length ||
                    (sequence[m.Position] != 'S' && sequence[m.Position] != 'T') ||
                    (!IsPhospho(m) && !IsPhosphoWithNTerm(m, sequence[m.Position])))
                {
                    continue;
                }
                sites ??= new double[length + 2];
                sites[m.Position + 1] = NeutralLoss.H3PO4Mass;
            }
            return sites;
        }

        /// <summary>
        /// The slot index of an ion (see the class summary for the layout), or -1 for an ion the
        /// ladder has no slot for: another ion type, or a charge outside 1 to
        /// <see cref="MAX_FRAGMENT_CHARGE"/>.
        /// </summary>
        public static int SlotOf(int position, IonType ionType, int fragmentCharge,
            int typesPerPosition = TYPES_PER_POSITION, bool neutralLoss = false)
        {
            if ((ionType != IonType.B && ionType != IonType.Y) || fragmentCharge < 1 || fragmentCharge > MAX_FRAGMENT_CHARGE)
                return -1;
            if (neutralLoss && typesPerPosition != TYPES_PER_POSITION_WITH_LOSS)
                return -1;
            return position * typesPerPosition + (neutralLoss ? TYPES_PER_POSITION : 0) +
                   TypeIndex(ionType, fragmentCharge);
        }

        /// <summary>
        /// The ladder slot a library annotation names, or -1 when it names none: an ion
        /// other than b or y, a neutral loss, a fragment charge outside 1..2, or an ordinal
        /// outside 1..L-1.
        /// </summary>
        public static int SlotOf(FragmentAnnotation annotation, int length)
        {
            return SlotOf(annotation, length, TYPES_PER_POSITION);
        }

        /// <summary>
        /// The slot an annotation names in a ladder <paramref name="typesPerPosition"/> wide. In a
        /// ladder with the loss slots an H3PO4 annotation names one of them; every other neutral
        /// loss has no slot in either width.
        /// </summary>
        public static int SlotOf(FragmentAnnotation annotation, int length, int typesPerPosition)
        {
            int offset = 0;
            if (annotation.HasNeutralLoss)
            {
                if (typesPerPosition != TYPES_PER_POSITION_WITH_LOSS || annotation.NeutralLoss != NeutralLossCode.H3PO4)
                    return -1;
                offset = TYPES_PER_POSITION;
            }
            if (annotation.Charge < 1 || annotation.Charge > MAX_FRAGMENT_CHARGE)
                return -1;
            int ordinal = annotation.Ordinal;
            if (ordinal < 1 || ordinal > length - 1)
                return -1;
            switch (annotation.IonType)
            {
                case IonType.B:
                    return (ordinal - 1) * typesPerPosition + offset + TypeIndex(IonType.B, annotation.Charge);
                case IonType.Y:
                    return (length - 1 - ordinal) * typesPerPosition + offset + TypeIndex(IonType.Y, annotation.Charge);
                default:
                    return -1;
            }
        }

        /// <summary>Ion type of a slot of a ladder <paramref name="typesPerPosition"/> wide.</summary>
        public static IonType IonTypeOf(int slot, int typesPerPosition = TYPES_PER_POSITION)
        {
            return slot % typesPerPosition % TYPES_PER_POSITION < 2 ? IonType.B : IonType.Y;
        }

        /// <summary>True for a slot holding an ion's H3PO4 loss rather than the ion.</summary>
        public static bool IsNeutralLoss(int slot, int typesPerPosition)
        {
            return slot % typesPerPosition >= TYPES_PER_POSITION;
        }

        /// <summary>Fragment charge of a slot.</summary>
        public static int ChargeOf(int slot)
        {
            return slot % 2 == 0 ? 1 : 2;
        }

        /// <summary>
        /// Ordinal (residues in the ion) of a slot in a peptide of <paramref name="length"/>, in a
        /// ladder <paramref name="typesPerPosition"/> wide. A loss slot reports the ordinal of the
        /// ion it comes from.
        /// </summary>
        public static int OrdinalOf(int slot, int length, int typesPerPosition = TYPES_PER_POSITION)
        {
            int position = slot / typesPerPosition;
            return IonTypeOf(slot, typesPerPosition) == IonType.B ? position + 1 : length - 1 - position;
        }

        /// <summary>
        /// m/z of every slot for <paramref name="sequence"/> carrying
        /// <paramref name="modifications"/> at <paramref name="precursorCharge"/>, NaN where a
        /// slot is not applicable. Empty for a sequence shorter than two residues.
        ///
        /// <para>Every value is bit-identical to
        /// <see cref="PeptideFragmentMass.CalculateFragmentMz"/>'s for the slot, which sums an
        /// ion's residues from the N-terminal end, each residue's mass and then its modification
        /// mass: the b ions are the running sum of that series, and each y ion is summed afresh
        /// from its first residue in the same order (y ions of neighboring ordinals share no
        /// partial sum under floating point). Computing the ladder here rather than one ion at a
        /// time is what makes typing a library's peaks cheap - a 242,841-precursor library spent
        /// over two seconds in the per-ion form - and <c>FragmentTypingTest</c> pins the two
        /// equal.</para>
        ///
        /// <para>With <paramref name="includeNeutralLoss"/> the ladder is widened to
        /// <see cref="TYPES_PER_POSITION_WITH_LOSS"/> slots per position where the peptide carries
        /// a phosphorylation (<see cref="PhosphoLossSites"/>): each loss slot is its lossless ion
        /// less the H3PO4 of the nearest phosphorylation at or inside that end of the ion, NaN
        /// where no phosphorylation falls within it, as alphabase zeroes those columns. A peptide
        /// carrying none keeps the four-slot ladder, so only a phosphopeptide pays for the slots;
        /// read the width back with <see cref="TypesPerPosition"/>.</para>
        /// </summary>
        public static double[] Build(string sequence, IEnumerable<Modification> modifications,
            int precursorCharge, bool includeNeutralLoss = false)
        {
            int length = sequence?.Length ?? 0;
            // Read once: the caller's sequence may be a query, and both passes below walk it.
            var mods = modifications as IReadOnlyList<Modification> ?? modifications?.ToArray();
            var lossSites = includeNeutralLoss ? PhosphoLossSites(sequence, mods) : null;
            int stride = lossSites != null ? TYPES_PER_POSITION_WITH_LOSS : TYPES_PER_POSITION;
            var mzs = new double[length < 2 ? 0 : stride * (length - 1)];
            if (string.IsNullOrEmpty(sequence) || mzs.Length == 0)
                return mzs;
            var bLoss = lossSites != null ? CarryLoss(lossSites, length, IonType.B) : null;
            var yLoss = lossSites != null ? CarryLoss(lossSites, length, IonType.Y) : null;
            for (int slot = 0; slot < mzs.Length; slot++)
                mzs[slot] = double.NaN;
            int maxCharge = Math.Min(Math.Max(precursorCharge, 1), MAX_FRAGMENT_CHARGE);

            // The terms CalculateFragmentMz adds, in its order: each residue's mass, then the
            // modification mass at that residue when there is one. An ion spanning a residue
            // with no standard mass has no m/z.
            var residueMasses = new double[length];
            int firstUnknown = length;
            int lastUnknown = -1;
            for (int i = 0; i < length; i++)
            {
                if (PeptideFragmentMass.TryGetResidueMass(sequence[i], out residueMasses[i]))
                    continue;
                firstUnknown = Math.Min(firstUnknown, i);
                lastUnknown = i;
            }
            var modMasses = new double[length];
            var hasMod = new bool[length];
            if (mods != null)
            {
                foreach (var m in mods)
                {
                    if (m.Position < 0 || m.Position >= length)
                        continue;
                    modMasses[m.Position] += m.MassDelta;
                    hasMod[m.Position] = true;
                }
            }

            // b(ordinal) spans residues 0 .. ordinal-1: the running sum. Position ordinal-1 holds it.
            double bMass = 0.0;
            for (int ordinal = 1; ordinal < length; ordinal++)
            {
                int i = ordinal - 1;
                bMass += residueMasses[i];
                if (hasMod[i])
                    bMass += modMasses[i];
                if (firstUnknown < ordinal)
                    continue;
                double ionMass = bMass;
                ionMass += PeptideFragmentMass.PROTON_MASS;
                SetSlots(mzs, ordinal - 1, IonType.B, ionMass, maxCharge, stride, false);
                if (bLoss != null && bLoss[ordinal - 1] > 0)
                    SetSlots(mzs, ordinal - 1, IonType.B, ionMass - bLoss[ordinal - 1], maxCharge, stride, true);
            }
            // y(ordinal) spans residues length-ordinal .. length-1, summed from its first residue.
            // Position length-1-ordinal holds it.
            for (int ordinal = 1; ordinal < length; ordinal++)
            {
                int start = length - ordinal;
                if (lastUnknown >= start)
                    continue;
                double yMass = 0.0;
                for (int i = start; i < length; i++)
                {
                    yMass += residueMasses[i];
                    if (hasMod[i])
                        yMass += modMasses[i];
                }
                yMass += PeptideFragmentMass.H2O_MASS + PeptideFragmentMass.PROTON_MASS;
                int position = length - 1 - ordinal;
                SetSlots(mzs, position, IonType.Y, yMass, maxCharge, stride, false);
                if (yLoss != null && yLoss[position] > 0)
                    SetSlots(mzs, position, IonType.Y, yMass - yLoss[position], maxCharge, stride, true);
            }
            return mzs;
        }

        /// <summary>
        /// The m/z of an ion of mass <paramref name="ionMass"/> (its residues and terminal
        /// group, protonated once) at each fragment charge up to <paramref name="maxCharge"/>,
        /// in the slots of <paramref name="position"/>, as <see cref="PeptideFragmentMass.CalculateFragmentMz"/>
        /// computes it from the same mass.
        /// </summary>
        private static void SetSlots(double[] mzs, int position, IonType ionType, double ionMass, int maxCharge,
            int stride, bool neutralLoss)
        {
            int offset = neutralLoss ? TYPES_PER_POSITION : 0;
            for (int charge = 1; charge <= maxCharge; charge++)
            {
                mzs[position * stride + offset + TypeIndex(ionType, charge)] =
                    (ionMass + (charge - 1.0) * PeptideFragmentMass.PROTON_MASS) / charge;
            }
        }

        /// <summary>
        /// The loss carried to each cleavage position, forward-filled from one terminus as
        /// alphabase's <c>calc_modloss_mass</c> fills it: the loss of the phosphorylation nearest
        /// that end of the ion, 0 where the ion reaches none.
        /// </summary>
        private static double[] CarryLoss(double[] sites, int length, IonType ionType)
        {
            var losses = new double[length - 1];
            if (ionType == IonType.B)
            {
                // b(ordinal) spans residues 1 .. ordinal: the nearest phosphorylation to its C-terminal end.
                double carried = sites[0];
                for (int ordinal = 1; ordinal < length; ordinal++)
                {
                    if (sites[ordinal] != 0)
                        carried = sites[ordinal];
                    losses[ordinal - 1] = carried;
                }
                return losses;
            }
            // y(ordinal) spans residues length-ordinal+1 .. length, held at position length-1-ordinal.
            double carriedY = sites[length + 1];
            for (int residue = length; residue >= 2; residue--)
            {
                if (sites[residue] != 0)
                    carriedY = sites[residue];
                losses[residue - 2] = carriedY;
            }
            return losses;
        }

        /// <summary>True for a phosphorylation, by UniMod id where the library gave one, else by mass.</summary>
        private static bool IsPhospho(Modification modification)
        {
            return modification.UnimodId.HasValue
                ? modification.UnimodId.Value == PHOSPHO_UNIMOD_ID
                : Math.Abs(modification.MassDelta - PHOSPHO_MASS) < PHOSPHO_MASS_TOLERANCE;
        }

        /// <summary>
        /// Whether <paramref name="modification"/> is the phosphorylation of a first residue summed
        /// with an N-terminal modification, which is how a .blib's modified sequence writes the two
        /// (<c>S[+121.9769]</c> for an acetylated phosphoserine) and so how its reader returns them.
        /// Looked for at every position, since a generated decoy carries the sum to another residue.
        /// </summary>
        private static bool IsPhosphoWithNTerm(Modification modification, char residue)
        {
            return !modification.UnimodId.HasValue &&
                   UniMod.Match(modification.MassDelta - PHOSPHO_MASS, UniMod.MAX_PRECISION_TO_MATCH, residue, true, false) != null;
        }

        private static int TypeIndex(IonType ionType, int fragmentCharge)
        {
            int offset = ionType == IonType.B ? 0 : 2;
            return offset + (fragmentCharge == 1 ? 0 : 1);
        }
    }
}
