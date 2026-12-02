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

import java.time.Instant;
import java.util.List;

/**
 * A mass spectrometry data file whose chromatograms are in a .skyd file.
 * @param filePath as Skyline writes it, which may have parameters after "?"
 * @param modifiedTime of the data file when its chromatograms were extracted
 * @param runStartTime null when not known
 * @param importTime null when not known
 * @param ticArea null when not known
 * @param sampleId null when not known
 * @param serialNumber of the instrument; null when not known
 * @param instrumentInfo null when not known
 * @param singleMatchMz whether each chromatogram matched a single m/z; false when not known
 * @param srm whether the file has SRM chromatograms rather than spectra
 */
public record SkydDataFile(String filePath, Instant modifiedTime, Instant runStartTime, Instant importTime,
                           float maxRetentionTime, float maxIntensity, Float ticArea, String sampleId,
                           String serialNumber, String instrumentInfo, boolean singleMatchMz, boolean srm)
{
    // skyline_cached_file.flags
    private static final int SINGLE_MATCH_MZ = 0x02;
    private static final int IS_SRM = 0x80;

    // Remote data sources, whose URLs are not file paths with settings (MsDataFileUri.Parse)
    private static final List<String> REMOTE_URL_PREFIXES = List.of("unifi:", "ardia:", "waters_connect:");

    /**
     * Where the data file is: {@link #filePath} without the settings Skyline may add after "?", such as
     * centroiding and lock mass, which a document and its .skyd file do not always both have.
     */
    public String location()
    {
        return locationOf(filePath);
    }

    /** The location of a data file path as Skyline writes it, as {@link #location()} */
    public static String locationOf(String filePath)
    {
        if (REMOTE_URL_PREFIXES.stream().anyMatch(filePath::startsWith))
        {
            return filePath;
        }
        // SampleHelp.GetLocationPart
        int settings = filePath.indexOf('?');
        return settings < 0 ? filePath : filePath.substring(0, settings);
    }

    static SkydDataFile fromStruct(SkydNative.CachedFileStruct file)
    {
        return new SkydDataFile(
                SkylineAlgorithms.text(file.file_path),
                Instant.ofEpochMilli(file.modified_time),
                file.run_start_time == 0 ? null : Instant.ofEpochMilli(file.run_start_time),
                file.import_time == 0 ? null : Instant.ofEpochMilli(file.import_time),
                file.max_retention_time,
                file.max_intensity,
                file.tic_area == 0 ? null : file.tic_area,
                SkylineAlgorithms.text(file.sample_id),
                SkylineAlgorithms.text(file.serial_number),
                SkylineAlgorithms.text(file.instrument_info),
                (file.flags & SINGLE_MATCH_MZ) != 0,
                (file.flags & IS_SRM) != 0);
    }
}
