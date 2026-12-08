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
 * One chromatogram of a group: what it was extracted for.
 * @param productMz positive whatever the polarity (see {@link ChromatogramGroup#negativePolarity()})
 * @param ionMobility null when not used
 * @param ionMobilityExtractionWidth null when not used
 * @param optimizationStep 0 unless extracted for collision energy or other optimization
 */
public record ChromatogramTransition(double productMz, float extractionWidth, Float ionMobility,
                                     Float ionMobilityExtractionWidth, int optimizationStep, Source source,
                                     boolean missingMassErrors)
{
    /** The kind of spectra a chromatogram was extracted from */
    public enum Source
    {
        FRAGMENT,
        SIM,
        MS1,
        UNKNOWN
    }
}
