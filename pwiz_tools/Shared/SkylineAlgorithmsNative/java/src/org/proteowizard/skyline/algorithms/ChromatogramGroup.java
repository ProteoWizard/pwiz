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

import java.util.Collections;
import java.util.EnumSet;
import java.util.List;
import java.util.Set;

/**
 * The chromatograms extracted from one data file for one precursor, or for the whole file (a total
 * ion current, base peak or QC trace).
 * @param index the group's position in {@link SkydFile#getGroups()}, which is in order of precursor m/z
 * @param id what the group was extracted for; null when the file does not say
 * @param precursorMz positive whatever the polarity; 0 for the whole file
 * @param startTime of the extraction; null when not known
 * @param endTime null when not known
 * @param collisionalCrossSection null when not known
 */
public record ChromatogramGroup(int index, SkydDataFile dataFile, ChromatogramGroupId id, double precursorMz,
                                boolean negativePolarity, Float startTime, Float endTime,
                                Float collisionalCrossSection, Set<Flag> flags,
                                List<ChromatogramTransition> transitions, StoredChromatograms storedChromatograms)
{
    public enum Flag
    {
        /** The chromatograms have mass errors */
        HAS_MASS_ERRORS(0x01),
        /** A base peak chromatogram rather than a total ion current */
        EXTRACTED_BASE_PEAK(0x02),
        HAS_MS1_SCAN_IDS(0x04),
        HAS_SIM_SCAN_IDS(0x08),
        HAS_FRAG_SCAN_IDS(0x10),
        DDA_ACQUISITION_METHOD(0x40),
        /** A QC trace, such as pressure, from the data file */
        EXTRACTED_QC_TRACE(0x80);

        // skyline_chrom_group_header.flags
        private final int _bit;

        Flag(int bit)
        {
            _bit = bit;
        }

        static Set<Flag> fromBits(int bits)
        {
            EnumSet<Flag> flags = EnumSet.noneOf(Flag.class);
            for (Flag flag : values())
            {
                if ((bits & flag._bit) != 0)
                {
                    flags.add(flag);
                }
            }
            return Collections.unmodifiableSet(flags);
        }
    }

    /** A chromatogram of the whole data file rather than of a precursor */
    public boolean isWholeFile()
    {
        return precursorMz == 0;
    }

    /**
     * The index in {@link #transitions} of the chromatogram whose product m/z is nearest productMz, if it is
     * within tolerance; -1 if none is.
     */
    public int findTransition(double productMz, double tolerance)
    {
        int nearest = -1;
        double nearestDelta = Double.MAX_VALUE;
        for (int i = 0; i < transitions.size(); i++)
        {
            double delta = Math.abs(productMz - transitions.get(i).productMz());
            if (delta <= tolerance && delta < nearestDelta)
            {
                nearest = i;
                nearestDelta = delta;
            }
        }
        return nearest;
    }

    /** Whether the extraction's time range leaves out a time; false when the range is not known */
    public boolean excludesTime(double time)
    {
        return startTime != null && endTime != null && (time < startTime || time > endTime);
    }
}
