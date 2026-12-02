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

import java.util.List;

/**
 * What a chromatogram group was extracted for: a target with the spectrum filter of its precursor,
 * or a QC trace.
 * @param target null for a QC trace
 * @param qcTraceName null unless a QC trace
 * @param qcTraceTypeWithUnits such as "pressure (psi)"; null when not recorded
 * @param spectrumFilter clauses, any of which may hold, each a list of predicates that must all hold;
 *                       empty for no spectrum filter
 */
public record ChromatogramGroupId(ChromatogramTarget target, String qcTraceName, String qcTraceTypeWithUnits,
                                  List<List<SpectrumFilterPredicate>> spectrumFilter)
{
}
