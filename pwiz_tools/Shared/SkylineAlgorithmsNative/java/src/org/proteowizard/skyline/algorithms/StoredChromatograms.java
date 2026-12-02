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

import com.sun.jna.ptr.PointerByReference;

import java.util.List;

import static org.proteowizard.skyline.algorithms.SkylineAlgorithms.check;
import static org.proteowizard.skyline.algorithms.SkylineAlgorithms.library;

/**
 * Where a group's chromatograms are in the .skyd file and everything needed to decode them, so a
 * caller can keep these values, read the bytes later from wherever the file is, and
 * {@link #decode} them without opening the file as a {@link SkydFile}.
 * @param offset where the compressed bytes start in the file
 * @param compressedSize how many bytes to read there
 * @param uncompressedSize null when not known, as for values kept before it was; decoding then
 *                         cannot check the data has the size it should
 * @param numTransitions the group's chromatograms
 * @param eachHasOwnTimes the chromatograms have separate times; otherwise they share one set
 */
public record StoredChromatograms(long offset, int compressedSize, Integer uncompressedSize, int numPoints,
                                  int numTransitions, boolean eachHasOwnTimes)
{
    /**
     * skyline_decode_chromatograms: decodes the compressedSize bytes read at offset as they are stored, giving
     * times and intensities ({@link SkydFile#readChromatograms} also gives mass errors and scan ids). With
     * {@link #eachHasOwnTimes}, each chromatogram has the times of its own scans.
     */
    public List<Chromatogram> decode(byte[] compressed) throws SkylineAlgorithms.SkylineAlgorithmsException
    {
        return decode(compressed, false);
    }

    /**
     * As {@link #decode}, with the chromatograms on one set of times as Skyline interpolates them
     * (skyline_chromatograms_interpolate), so that they can be plotted and summed together.
     */
    public List<Chromatogram> decodeInterpolated(byte[] compressed) throws SkylineAlgorithms.SkylineAlgorithmsException
    {
        return decode(compressed, true);
    }

    private List<Chromatogram> decode(byte[] compressed, boolean interpolate) throws SkylineAlgorithms.SkylineAlgorithmsException
    {
        PointerByReference chromatograms = new PointerByReference();
        PointerByReference error = new PointerByReference();
        check(library().skyline_decode_chromatograms(compressed, compressed.length,
                uncompressedSize == null ? -1 : uncompressedSize, numPoints, numTransitions,
                eachHasOwnTimes ? SkydNative.GROUP_RAW_CHROMATOGRAMS : 0, null, chromatograms, error), error);
        return SkydNative.readChromatograms(chromatograms.getValue(), interpolate);
    }
}
