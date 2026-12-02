/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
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
package org.proteowizard.skyline.algorithms;

/**
 * What a chromatogram group was extracted for: a peptide ({@link #modifiedPeptideSequence}) or a small
 * molecule (the rest). Values the target does not have are null.
 * @param formula may have mass offsets, such as "C12H5[+1.2/1.2]"
 * @param monoMass for a molecule described by masses instead of a formula
 */
public record ChromatogramTarget(String modifiedPeptideSequence, String name, String formula, Double monoMass,
                                 Double averageMass, String inChiKey, String cas, String hmdb, String inChi,
                                 String smiles, String kegg)
{
    public boolean isPeptide()
    {
        return modifiedPeptideSequence != null;
    }
}
