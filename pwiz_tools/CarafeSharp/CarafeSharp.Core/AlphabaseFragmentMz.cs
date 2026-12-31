/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Based on alphabase (https://github.com/MannLabs/alphabase), Apache-2.0
 *   alphabase.peptide.fragment.create_fragment_mz_dataframe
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

namespace pwiz.CarafeSharp.Core
{
    /// <summary>
    /// The b and y fragment m/z values alphabase 1.2.1 computes for the <c>b_z1</c>,
    /// <c>b_z2</c>, <c>y_z1</c> and <c>y_z2</c> columns of Carafe's <c>_ms2_mz_df</c>, the m/z
    /// Carafe writes into its libraries. Per residue, the modification masses at that site
    /// are summed onto a zero, then added to the residue mass; b masses are the running sum
    /// over residues, the peptide mass is the full sum plus water, y masses are the peptide
    /// mass minus b, and m/z is <c>mass / z + proton</c>. A modification at site 0 (N-term)
    /// adds to the first residue and one at site -1 (C-term) to the last. Charge-2 columns are
    /// zero when the precursor charge is below 2. Values are float64; alphabase stores them as
    /// float32 (<see cref="ToFloat32"/>).
    ///
    /// With the modloss columns (<c>-mode phosphorylation</c>) the four of
    /// <c>b_modloss_z1</c>, <c>b_modloss_z2</c>, <c>y_modloss_z1</c> and <c>y_modloss_z2</c>
    /// follow: the loss carried at a fragment position is the one of the nearest modification
    /// between it and its own terminus (alphabase's <c>calc_modloss_mass</c>), and a position
    /// that carries none has m/z 0, not an m/z.
    /// </summary>
    public static class AlphabaseFragmentMz
    {
        /// <summary>Columns per fragment row: b_z1, b_z2, y_z1, y_z2.</summary>
        public const int COLUMN_COUNT = 4;

        /// <summary>
        /// Columns per fragment row with the neutral-loss types: the four above, then
        /// b_modloss_z1, b_modloss_z2, y_modloss_z1 and y_modloss_z2.
        /// </summary>
        public const int MODLOSS_COLUMN_COUNT = 8;

        public const int B_Z1 = 0;
        public const int B_Z2 = 1;
        public const int Y_Z1 = 2;
        public const int Y_Z2 = 3;
        public const int B_MODLOSS_Z1 = 4;
        public const int B_MODLOSS_Z2 = 5;
        public const int Y_MODLOSS_Z1 = 6;
        public const int Y_MODLOSS_Z2 = 7;

        /// <summary>
        /// The m/z values <c>[nAA - 1, 4]</c>, or <c>[nAA - 1, 8]</c> with
        /// <paramref name="includeModloss"/>, row-major: row r holds b(r+1) and y(nAA-1-r).
        /// </summary>
        /// <param name="precursor">The peptide form and charge.</param>
        /// <param name="includeModloss">Add the four neutral-loss columns (<see cref="MODLOSS_COLUMN_COUNT"/>).</param>
        public static double[] Calculate(PrecursorForm precursor, bool includeModloss = false)
        {
            var peptide = precursor.Peptide;
            string sequence = peptide.Sequence;
            int length = sequence.Length;
            var modMasses = new double[length];
            for (int i = 0; i < peptide.ModNames.Count; i++)
            {
                int site = peptide.ModSites[i];
                int index = site == 0 ? 0 : site == -1 ? length - 1 : site - 1;
                modMasses[index] += ModificationTable.Get(peptide.ModNames[i]).Mass;
            }
            var bMasses = new double[length];
            double running = 0;
            for (int i = 0; i < length; i++)
            {
                double residue = AlphabaseMasses.GetResidueMass(sequence[i]) + modMasses[i];
                running = i == 0 ? residue : running + residue;
                bMasses[i] = running;
            }
            double peptideMass = bMasses[length - 1] + AlphabaseMasses.H2O;
            bool maskCharge2 = precursor.Charge < 2;
            int columns = includeModloss ? MODLOSS_COLUMN_COUNT : COLUMN_COUNT;
            double[] bLoss = null, yLoss = null;
            if (includeModloss)
                CalculateModLossMasses(peptide, out bLoss, out yLoss);
            var mz = new double[(length - 1) * columns];
            for (int row = 0; row < length - 1; row++)
            {
                double b = bMasses[row];
                double y = peptideMass - b;
                int offset = row * columns;
                mz[offset + B_Z1] = b / 1 + AlphabaseMasses.PROTON;
                mz[offset + B_Z2] = maskCharge2 ? 0 : b / 2 + AlphabaseMasses.PROTON;
                mz[offset + Y_Z1] = y / 1 + AlphabaseMasses.PROTON;
                mz[offset + Y_Z2] = maskCharge2 ? 0 : y / 2 + AlphabaseMasses.PROTON;
                if (!includeModloss)
                    continue;
                // alphabase zeroes the whole column where no loss reaches the position, rather
                // than writing the lossless m/z there.
                mz[offset + B_MODLOSS_Z1] = bLoss[row] == 0 ? 0 : (b - bLoss[row]) / 1 + AlphabaseMasses.PROTON;
                mz[offset + B_MODLOSS_Z2] = bLoss[row] == 0 || maskCharge2 ? 0 : (b - bLoss[row]) / 2 + AlphabaseMasses.PROTON;
                mz[offset + Y_MODLOSS_Z1] = yLoss[row] == 0 ? 0 : (y - yLoss[row]) / 1 + AlphabaseMasses.PROTON;
                mz[offset + Y_MODLOSS_Z2] = yLoss[row] == 0 || maskCharge2 ? 0 : (y - yLoss[row]) / 2 + AlphabaseMasses.PROTON;
            }
            return mz;
        }

        /// <summary>
        /// alphabase's <c>calc_modloss_mass</c> for both terminals: the loss each fragment
        /// position carries, <c>[nAA - 1]</c> each, in the row order of <see cref="Calculate"/>.
        /// Losses are laid out over the N-term site, the residues and the C-term site, then
        /// carried forward from each terminus, so a position takes the loss of the nearest
        /// modification on its own side. A modification whose importance is below alphabase's
        /// level keeps no loss (<see cref="ModificationDefinition.GetModLossMass"/>), which is why
        /// Oxidation@M contributes none.
        /// </summary>
        internal static void CalculateModLossMasses(PeptideForm peptide, out double[] bLoss, out double[] yLoss)
        {
            int length = peptide.Sequence.Length;
            // Site 0 is the N-term, 1 to length the residues, length + 1 the C-term, as alphabase
            // indexes its mod_losses array; a repeated site keeps the last loss, as numpy does.
            var sites = new double[length + 2];
            for (int i = 0; i < peptide.ModNames.Count; i++)
            {
                int site = peptide.ModSites[i];
                sites[site == -1 ? length + 1 : site] = ModificationTable.Get(peptide.ModNames[i]).GetModLossMass();
            }
            bLoss = new double[length - 1];
            yLoss = new double[length - 1];
            double carried = sites[0];
            for (int i = 1; i <= length - 1; i++)
            {
                carried = sites[i] == 0 ? carried : sites[i];
                bLoss[i - 1] = carried;
            }
            carried = sites[length + 1];
            for (int i = length; i >= 2; i--)
            {
                carried = sites[i] == 0 ? carried : sites[i];
                yLoss[i - 2] = carried;
            }
        }

        /// <summary>
        /// The precursor m/z alphabase computes (<c>update_precursor_mz</c>): the residue masses
        /// summed, plus water, plus the modification masses summed in order, over the charge, plus
        /// a proton. numpy sums the residues pairwise, so the last bit can differ from it.
        /// </summary>
        public static double CalculatePrecursorMz(PrecursorForm precursor)
        {
            var peptide = precursor.Peptide;
            double residues = 0;
            foreach (char aa in peptide.Sequence)
                residues += AlphabaseMasses.GetResidueMass(aa);
            double modifications = 0;
            foreach (string name in peptide.ModNames)
                modifications += ModificationTable.Get(name).Mass;
            return (residues + AlphabaseMasses.H2O + modifications) / precursor.Charge + AlphabaseMasses.PROTON;
        }

        /// <summary>The float32 values alphabase stores (<c>PEAK_MZ_DTYPE</c>).</summary>
        public static float[] ToFloat32(double[] mz)
        {
            var result = new float[mz.Length];
            for (int i = 0; i < mz.Length; i++)
                result[i] = (float)mz[i];
            return result;
        }
    }
}
