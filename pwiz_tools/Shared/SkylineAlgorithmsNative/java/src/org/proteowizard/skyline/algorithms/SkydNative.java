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

import com.sun.jna.Callback;
import com.sun.jna.Pointer;
import com.sun.jna.Structure;
import com.sun.jna.ptr.PointerByReference;

import java.util.ArrayList;
import java.util.List;

import static org.proteowizard.skyline.algorithms.SkylineAlgorithms.check;
import static org.proteowizard.skyline.algorithms.SkylineAlgorithms.library;

/**
 * The C structures of skyline_algorithms.h for .skyd files, which only this package sees: callers
 * use {@link SkydFile} and the classes it returns.
 */
final class SkydNative
{
    private SkydNative()
    {
    }

    /** skyline_chrom_group_header.flags: each chromatogram has its own times */
    static final int GROUP_RAW_CHROMATOGRAMS = 0x20;

    /** skyline_read_fn */
    public interface ReadCallback extends Callback
    {
        int invoke(Pointer context, long position, Pointer buffer, int count);
    }

    @Structure.FieldOrder({"format_version", "version_required", "file_count", "group_count", "transition_count",
            "group_id_count", "data_length"})
    public static class SkydInfo extends Structure
    {
        public int format_version;
        public int version_required;
        public int file_count;
        public int group_count;
        public int transition_count;
        public int group_id_count;
        public long data_length;
    }

    @Structure.FieldOrder({"file_path", "modified_time", "run_start_time", "import_time", "flags", "max_retention_time",
            "max_intensity", "tic_area", "sample_id", "serial_number", "instrument_info"})
    public static class CachedFileStruct extends Structure
    {
        public Pointer file_path;
        public long modified_time;
        public long run_start_time;
        public long import_time;
        public int flags;
        public float max_retention_time;
        public float max_intensity;
        public float tic_area;
        public Pointer sample_id;
        public Pointer serial_number;
        public Pointer instrument_info;
    }

    @Structure.FieldOrder({"precursor", "location_points", "uncompressed_size", "start_transition_index", "text_id_index",
            "start_peak_index", "start_score_index", "num_points", "compressed_size", "start_time", "end_time",
            "collisional_cross_section", "num_transitions", "flags", "file_index", "ion_mobility_units", "num_peaks",
            "max_peak_index", "max_peak_score"})
    public static class GroupHeaderStruct extends Structure
    {
        public double precursor;
        public long location_points;
        public int uncompressed_size;
        public int start_transition_index;
        public int text_id_index;
        public int start_peak_index;
        public int start_score_index;
        public int num_points;
        public int compressed_size;
        public float start_time;
        public float end_time;
        public float collisional_cross_section;
        public short num_transitions;
        public short flags;
        public short file_index;
        public byte ion_mobility_units;
        public byte num_peaks;
        public byte max_peak_index;
        public float max_peak_score;
    }

    @Structure.FieldOrder({"product", "extraction_width", "ion_mobility_value", "ion_mobility_extraction_width", "flags",
            "optimization_step", "source"})
    public static class TransitionStruct extends Structure
    {
        public double product;
        public float extraction_width;
        public float ion_mobility_value;
        public float ion_mobility_extraction_width;
        public short flags;
        public short optimization_step;
        public int source;
    }

    @Structure.FieldOrder({"has_target", "modified_peptide_sequence", "name", "formula", "mono_mass", "average_mass",
            "inchikey", "cas", "hmdb", "inchi", "smiles", "kegg", "qc_trace_name", "qc_trace_type_with_units",
            "spectrum_filter_clause_count", "spectrum_filter_predicate_count"})
    public static class GroupIdStruct extends Structure
    {
        public int has_target;
        public Pointer modified_peptide_sequence;
        public Pointer name;
        public Pointer formula;
        public double mono_mass;
        public double average_mass;
        public Pointer inchikey;
        public Pointer cas;
        public Pointer hmdb;
        public Pointer inchi;
        public Pointer smiles;
        public Pointer kegg;
        public Pointer qc_trace_name;
        public Pointer qc_trace_type_with_units;
        public int spectrum_filter_clause_count;
        public int spectrum_filter_predicate_count;
    }

    @Structure.FieldOrder({"clause", "property_path", "operation", "operand"})
    public static class PredicateStruct extends Structure
    {
        public int clause;
        public Pointer property_path;
        public Pointer operation;
        public Pointer operand;
    }

    @Structure.FieldOrder({"count", "has_raw_times", "interpolated_num_points", "infer_zeroes", "interpolated_start_time",
            "interpolated_end_time", "interpolated_delta", "time_interval_count", "time_interval_start_times",
            "time_interval_end_times"})
    public static class ChromatogramsInfoStruct extends Structure
    {
        public int count;
        public int has_raw_times;
        public int interpolated_num_points;
        public int infer_zeroes;
        public double interpolated_start_time;
        public double interpolated_end_time;
        public double interpolated_delta;
        public int time_interval_count;
        public Pointer time_interval_start_times;
        public Pointer time_interval_end_times;
    }

    @Structure.FieldOrder({"num_points", "times", "intensities", "mass_errors", "scan_ids"})
    public static class ChromatogramStruct extends Structure
    {
        public int num_points;
        public Pointer times;
        public Pointer intensities;
        public Pointer mass_errors;
        public Pointer scan_ids;
    }

    /**
     * Copies out and releases a skyline_chromatograms
     * @param interpolate whether to copy out the chromatograms on one set of times (skyline_chromatograms_interpolate)
     */
    static List<Chromatogram> readChromatograms(Pointer handle, boolean interpolate) throws SkylineAlgorithms.SkylineAlgorithmsException
    {
        SkylineAlgorithms.NativeLibrary lib = library();
        if (interpolate)
        {
            PointerByReference interpolated = new PointerByReference();
            PointerByReference error = new PointerByReference();
            try
            {
                check(lib.skyline_chromatograms_interpolate(handle, interpolated, error), error);
            }
            finally
            {
                lib.skyline_chromatograms_free(handle);
            }
            handle = interpolated.getValue();
        }
        try
        {
            PointerByReference error = new PointerByReference();
            ChromatogramsInfoStruct info = new ChromatogramsInfoStruct();
            check(lib.skyline_chromatograms_get_info(handle, info, error), error);
            List<Chromatogram> result = new ArrayList<>(info.count);
            ChromatogramStruct chromatogram = new ChromatogramStruct();
            for (int i = 0; i < info.count; i++)
            {
                check(lib.skyline_chromatograms_get(handle, i, chromatogram, error), error);
                int n = chromatogram.num_points;
                result.add(new Chromatogram(chromatogram.times.getFloatArray(0, n),
                        chromatogram.intensities.getFloatArray(0, n),
                        chromatogram.mass_errors == null ? null : chromatogram.mass_errors.getFloatArray(0, n),
                        chromatogram.scan_ids == null ? null : chromatogram.scan_ids.getIntArray(0, n)));
            }
            return result;
        }
        finally
        {
            lib.skyline_chromatograms_free(handle);
        }
    }
}
