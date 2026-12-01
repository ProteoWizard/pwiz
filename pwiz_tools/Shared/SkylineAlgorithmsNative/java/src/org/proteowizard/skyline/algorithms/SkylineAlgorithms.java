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
import com.sun.jna.Library;
import com.sun.jna.Native;
import com.sun.jna.Pointer;
import com.sun.jna.Structure;
import com.sun.jna.ptr.DoubleByReference;
import com.sun.jna.ptr.IntByReference;
import com.sun.jna.ptr.PointerByReference;

import java.io.IOException;
import java.nio.ByteBuffer;
import java.nio.channels.FileChannel;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;

/**
 * Java binding (JNA) for SkylineAlgorithmsNative, the C interface to Skyline's algorithms: calibration
 * curves, limits of detection, and reading .skyd files of every version. The C contract is
 * skyline_algorithms.h; each method here says which function it calls.
 * <p>
 * The jar Publish-SkylineAlgorithmsJar.ps1 builds holds this class and the native libraries as
 * resources at JNA's platform paths (win32-x86-64, linux-x86-64). It needs JNA 5 on the class path.
 * Methods return null where the C function returns SKYLINE_NO_VALUE, and throw
 * {@link SkylineAlgorithmsException} where it fails.
 */
public final class SkylineAlgorithms
{
    private SkylineAlgorithms()
    {
    }

    /** SKYLINE_ALGORITHMS_ABI_VERSION of the header this binding was written for */
    public static final int ABI_VERSION = 1;

    /** skyline_status */
    public static final int STATUS_OK = 0;
    public static final int STATUS_NO_VALUE = 1;
    public static final int STATUS_FIT_FAILED = 2;
    public static final int STATUS_INVALID_ARGUMENT = -1;
    public static final int STATUS_UNEXPECTED_ERROR = -2;
    public static final int STATUS_IO_ERROR = -3;
    public static final int STATUS_INVALID_DATA = -4;

    /** skyline_error_code */
    public static final int ERROR_NONE = 0;
    public static final int ERROR_NON_POSITIVE_POINT_IN_LOG_SPACE = 1;

    /** skyline_chrom_group_header.flags */
    public static final int GROUP_HAS_MASS_ERRORS = 0x01;
    public static final int GROUP_EXTRACTED_BASE_PEAK = 0x02;
    public static final int GROUP_HAS_MS1_SCAN_IDS = 0x04;
    public static final int GROUP_HAS_SIM_SCAN_IDS = 0x08;
    public static final int GROUP_HAS_FRAG_SCAN_IDS = 0x10;
    /** Each chromatogram has its own times (a ChromatogramGroupData protocol buffer) */
    public static final int GROUP_RAW_CHROMATOGRAMS = 0x20;
    public static final int GROUP_DDA_ACQUISITION_METHOD = 0x40;
    public static final int GROUP_EXTRACTED_QC_TRACE = 0x80;
    public static final int GROUP_HAS_MAX_PEAK_SCORE = 0x100;

    /** skyline_chrom_source */
    public static final int SOURCE_FRAGMENT = 0;
    public static final int SOURCE_SIM = 1;
    public static final int SOURCE_MS1 = 2;
    public static final int SOURCE_UNKNOWN = 3;

    interface NativeLibrary extends Library
    {
        int skyline_algorithms_abi_version();
        void skyline_error_free(Pointer error);

        int skyline_fit_calibration_curve(String fitName, double[] x, double[] y, double[] weights, int count,
                                          CalibrationCurve curve, PointerByReference error);
        int skyline_calibration_curve_get_y(CalibrationCurve curve, double x, DoubleByReference y, PointerByReference error);
        int skyline_calibration_curve_get_x(CalibrationCurve curve, double y, DoubleByReference x, PointerByReference error);
        int skyline_lod_turning_point(CalibrationCurve curve, double[] standardX, int count, DoubleByReference lod,
                                      PointerByReference error);
        int skyline_lod_turning_point_std_err(double[] x, double[] y, double[] weights, int count, DoubleByReference lod,
                                              PointerByReference error);
        int skyline_lod_blank_plus_sd_multiple(CalibrationCurve curve, double[] blanks, int count, double sdMultiple,
                                               DoubleByReference lod, PointerByReference error);

        int skyline_skyd_newest_readable_version();
        int skyline_skyd_open(ReadCallback read, Pointer context, long length, PointerByReference skyd, PointerByReference error);
        void skyline_skyd_close(Pointer skyd);
        int skyline_skyd_get_info(Pointer skyd, SkydInfo info, PointerByReference error);
        int skyline_skyd_get_files(Pointer skyd, int start, int count, CachedFileStruct files, PointerByReference error);
        int skyline_skyd_get_group_headers(Pointer skyd, int start, int count, GroupHeaderStruct headers, PointerByReference error);
        int skyline_skyd_get_transitions(Pointer skyd, int start, int count, TransitionStruct transitions, PointerByReference error);
        int skyline_skyd_get_group_ids_proto(Pointer skyd, PointerByReference bytes, IntByReference length, PointerByReference error);
        int skyline_skyd_get_legacy_text_id(Pointer skyd, int index, PointerByReference text, IntByReference isQcTrace,
                                            PointerByReference error);
        int skyline_skyd_read_chromatograms(Pointer skyd, int groupIndex, PointerByReference chromatograms,
                                            PointerByReference error);
        int skyline_decode_chromatograms(byte[] compressed, int length, int uncompressedSize, int numPoints, int numTransitions,
                                         int flags, int[] sources, PointerByReference chromatograms, PointerByReference error);
        int skyline_chromatograms_uncompressed_size(int numPoints, int numTransitions, int flags, IntByReference uncompressedSize,
                                                    PointerByReference error);
        int skyline_chromatograms_get_info(Pointer chromatograms, ChromatogramsInfoStruct info, PointerByReference error);
        int skyline_chromatograms_get(Pointer chromatograms, int index, ChromatogramStruct chromatogram, PointerByReference error);
        void skyline_chromatograms_free(Pointer chromatograms);
    }

    /** skyline_read_fn */
    public interface ReadCallback extends Callback
    {
        int invoke(Pointer context, long position, Pointer buffer, int count);
    }

    private static NativeLibrary _library;

    private static synchronized NativeLibrary library()
    {
        if (_library == null)
        {
            NativeLibrary library = Native.load("SkylineAlgorithmsNative", NativeLibrary.class,
                    Map.of(Library.OPTION_CLASSLOADER, SkylineAlgorithms.class.getClassLoader(),
                            Library.OPTION_STRING_ENCODING, StandardCharsets.UTF_8.name()));
            int abiVersion = library.skyline_algorithms_abi_version();
            if (abiVersion != ABI_VERSION)
            {
                throw new UnsatisfiedLinkError("SkylineAlgorithmsNative has ABI version " + abiVersion +
                        ", but this binding was written for version " + ABI_VERSION);
            }
            _library = library;
        }
        return _library;
    }

    /** A failed call: the skyline_error copied into Java, the native one already released */
    public static class SkylineAlgorithmsException extends IOException
    {
        private static final long serialVersionUID = 1L;

        private final int _status;
        private final int _code;

        public SkylineAlgorithmsException(int status, int code, String message)
        {
            super(message);
            _status = status;
            _code = code;
        }

        /** The STATUS_ value the call returned */
        public int getStatus()
        {
            return _status;
        }

        /** The ERROR_ value saying what went wrong, or ERROR_NONE */
        public int getCode()
        {
            return _code;
        }
    }

    @Structure.FieldOrder({"status", "code", "message"})
    public static final class ErrorStruct extends Structure
    {
        public int status;
        public int code;
        public Pointer message;

        public ErrorStruct(Pointer p)
        {
            super(p);
            read();
        }
    }

    /** Throws if the call returned an error; otherwise returns its status */
    private static int check(int status, PointerByReference error) throws SkylineAlgorithmsException
    {
        Pointer p = error.getValue();
        if (p == null)
        {
            return status;
        }
        SkylineAlgorithmsException exception;
        try
        {
            ErrorStruct e = new ErrorStruct(p);
            exception = new SkylineAlgorithmsException(e.status, e.code, text(e.message));
        }
        finally
        {
            library().skyline_error_free(p);
        }
        throw exception;
    }

    /** The value a call wrote, or null when it returned SKYLINE_NO_VALUE */
    private static Double valueOrNull(int status, DoubleByReference value)
    {
        return status == STATUS_NO_VALUE ? null : value.getValue();
    }

    private static String text(Pointer p)
    {
        return p == null ? null : p.getString(0, StandardCharsets.UTF_8.name());
    }

    private static int length(double[] values)
    {
        return values == null ? 0 : values.length;
    }

    /** skyline_algorithms_abi_version */
    public static int getAbiVersion()
    {
        return library().skyline_algorithms_abi_version();
    }

    // ---------------------------------------------------------------------------------------------
    // Calibration curves and limits of detection

    /** skyline_calibration_curve. A value the curve does not have is NaN. */
    @Structure.FieldOrder({"kind", "slope", "intercept", "quadratic_coefficient", "turning_point", "r_squared"})
    public static class CalibrationCurve extends Structure
    {
        /** skyline_curve_kind */
        public static final int KIND_NONE = 0;
        public static final int KIND_LINEAR = 1;
        public static final int KIND_QUADRATIC = 2;
        public static final int KIND_LINEAR_IN_LOG_SPACE = 3;
        public static final int KIND_BILINEAR = 4;
        public static final int KIND_SIMPLE = 5;

        public int kind;
        public double slope;
        public double intercept;
        public double quadratic_coefficient;
        public double turning_point;
        public double r_squared;

        /** skyline_calibration_curve_get_y: the response for a concentration */
        public double getY(double x) throws SkylineAlgorithmsException
        {
            DoubleByReference y = new DoubleByReference();
            PointerByReference error = new PointerByReference();
            check(library().skyline_calibration_curve_get_y(this, x, y, error), error);
            return y.getValue();
        }

        /** skyline_calibration_curve_get_x: the concentration for a response, or null where the curve has none */
        public Double getX(double y) throws SkylineAlgorithmsException
        {
            DoubleByReference x = new DoubleByReference();
            PointerByReference error = new PointerByReference();
            return valueOrNull(check(library().skyline_calibration_curve_get_x(this, y, x, error), error), x);
        }
    }

    /**
     * skyline_fit_calibration_curve. Null when no curve could be made; throws with
     * {@link #STATUS_FIT_FAILED} when the fit failed.
     * @param fitName the name Skyline writes in documents: "none", "linear", "linear_through_zero",
     *                "quadratic", "bilinear", "linear_in_log_space"
     * @param weights null for every point weighing 1
     */
    public static CalibrationCurve fitCalibrationCurve(String fitName, double[] x, double[] y, double[] weights)
            throws SkylineAlgorithmsException
    {
        CalibrationCurve curve = new CalibrationCurve();
        PointerByReference error = new PointerByReference();
        int status = check(library().skyline_fit_calibration_curve(fitName, x, y, weights, length(x), curve, error), error);
        return status == STATUS_NO_VALUE ? null : curve;
    }

    /** skyline_lod_turning_point; null for curves other than bilinear and linear */
    public static Double getLodTurningPoint(CalibrationCurve curve, double[] standardX) throws SkylineAlgorithmsException
    {
        DoubleByReference lod = new DoubleByReference();
        PointerByReference error = new PointerByReference();
        return valueOrNull(check(library().skyline_lod_turning_point(curve, standardX, length(standardX), lod, error), error), lod);
    }

    /** skyline_lod_turning_point_std_err; Double.MAX_VALUE when it cannot be calculated, as in Skyline */
    public static double getLodTurningPointStdErr(double[] x, double[] y, double[] weights) throws SkylineAlgorithmsException
    {
        DoubleByReference lod = new DoubleByReference();
        PointerByReference error = new PointerByReference();
        check(library().skyline_lod_turning_point_std_err(x, y, weights, length(x), lod, error), error);
        return lod.getValue();
    }

    /** skyline_lod_blank_plus_sd_multiple; null when there are no blanks */
    public static Double getLodBlankPlusSdMultiple(CalibrationCurve curve, double[] blanks, double sdMultiple)
            throws SkylineAlgorithmsException
    {
        DoubleByReference lod = new DoubleByReference();
        PointerByReference error = new PointerByReference();
        return valueOrNull(check(library().skyline_lod_blank_plus_sd_multiple(curve, blanks, length(blanks), sdMultiple, lod,
                error), error), lod);
    }

    // ---------------------------------------------------------------------------------------------
    // .skyd files

    /** skyline_skyd_newest_readable_version: the newest .skyd format version the library reads */
    public static int getNewestReadableSkydVersion()
    {
        return library().skyline_skyd_newest_readable_version();
    }

    /** skyline_skyd_info */
    @Structure.FieldOrder({"format_version", "version_required", "file_count", "group_count", "transition_count",
            "legacy_text_id_count", "data_length"})
    public static class SkydInfo extends Structure
    {
        public int format_version;
        public int version_required;
        public int file_count;
        public int group_count;
        public int transition_count;
        public int legacy_text_id_count;
        public long data_length;
    }

    /** skyline_cached_file. The strings belong to the SkydReader. */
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

        public String getFilePath()
        {
            return text(file_path);
        }

        public String getSampleId()
        {
            return text(sample_id);
        }

        public String getSerialNumber()
        {
            return text(serial_number);
        }

        public String getInstrumentInfo()
        {
            return text(instrument_info);
        }
    }

    /** skyline_chrom_group_header */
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

    /** skyline_chrom_transition */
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

    /** skyline_chromatograms_info */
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

    /** skyline_chromatogram */
    @Structure.FieldOrder({"num_points", "times", "intensities", "mass_errors", "scan_ids"})
    public static class ChromatogramStruct extends Structure
    {
        public int num_points;
        public Pointer times;
        public Pointer intensities;
        public Pointer mass_errors;
        public Pointer scan_ids;
    }

    /** The times and intensities of one decoded chromatogram */
    public record ChromatogramData(float[] times, float[] intensities)
    {
    }

    /**
     * skyline_chromatograms_uncompressed_size: the uncompressed size of a group's chromatogram data, from
     * the header values that determine it, for .skyd files before format 11, which did not store it. Null
     * with {@link #GROUP_RAW_CHROMATOGRAMS}, whose size the header values do not determine.
     */
    public static Integer getUncompressedSize(int numPoints, int numTransitions, int flags) throws SkylineAlgorithmsException
    {
        IntByReference uncompressedSize = new IntByReference();
        PointerByReference error = new PointerByReference();
        if (check(library().skyline_chromatograms_uncompressed_size(numPoints, numTransitions, flags, uncompressedSize, error),
                error) == STATUS_NO_VALUE)
        {
            return null;
        }
        return uncompressedSize.getValue();
    }

    /**
     * skyline_decode_chromatograms: decodes a group's chromatogram data, the compressed bytes as stored in
     * the .skyd file.
     * @param uncompressedSize the size from the group's header, or null when it is not known, in which case
     *                         nothing checks the data has the size it should
     * @param flags the group header's flags
     */
    public static List<ChromatogramData> decodeChromatograms(byte[] compressed, Integer uncompressedSize,
                                                             int numPoints, int numTransitions, int flags)
            throws SkylineAlgorithmsException
    {
        PointerByReference chromatograms = new PointerByReference();
        PointerByReference error = new PointerByReference();
        check(library().skyline_decode_chromatograms(compressed, compressed.length,
                uncompressedSize == null ? -1 : uncompressedSize, numPoints, numTransitions, flags, null, chromatograms, error),
                error);
        return readChromatograms(chromatograms.getValue());
    }

    /** Copies out and releases a skyline_chromatograms */
    private static List<ChromatogramData> readChromatograms(Pointer handle) throws SkylineAlgorithmsException
    {
        NativeLibrary lib = library();
        try
        {
            PointerByReference error = new PointerByReference();
            ChromatogramsInfoStruct info = new ChromatogramsInfoStruct();
            check(lib.skyline_chromatograms_get_info(handle, info, error), error);
            List<ChromatogramData> result = new ArrayList<>(info.count);
            ChromatogramStruct chromatogram = new ChromatogramStruct();
            for (int i = 0; i < info.count; i++)
            {
                check(lib.skyline_chromatograms_get(handle, i, chromatogram, error), error);
                result.add(new ChromatogramData(chromatogram.times.getFloatArray(0, chromatogram.num_points),
                        chromatogram.intensities.getFloatArray(0, chromatogram.num_points)));
            }
            return result;
        }
        finally
        {
            lib.skyline_chromatograms_free(handle);
        }
    }

    /** A group id before version 17: Skyline's serialized Target, or a QC trace name */
    public record LegacyTextId(String text, boolean isQcTrace)
    {
    }

    /**
     * An open .skyd file (skyline_skyd), read through a FileChannel. Everything but the chromatogram data
     * is read on opening. One thread at a time.
     */
    public static class SkydReader implements AutoCloseable
    {
        /** Groups and transitions are copied out in blocks of this many */
        private static final int BLOCK_SIZE = 10000;

        private final NativeLibrary _lib = library();
        private final FileChannel _channel;
        // Held so the callback is not garbage collected while the native library may call it
        private final ReadCallback _callback;
        private Pointer _skyd;

        /** skyline_skyd_open */
        public SkydReader(FileChannel channel) throws IOException
        {
            _channel = channel;
            _callback = (context, position, buffer, count) -> {
                try
                {
                    ByteBuffer byteBuffer = buffer.getByteBuffer(0, count);
                    int total = 0;
                    while (byteBuffer.hasRemaining())
                    {
                        int read = _channel.read(byteBuffer, position + total);
                        if (read < 0)
                        {
                            break;
                        }
                        total += read;
                    }
                    return total;
                }
                catch (Throwable e)
                {
                    // Nothing may be thrown back into native code
                    return -1;
                }
            };
            PointerByReference skyd = new PointerByReference();
            PointerByReference error = new PointerByReference();
            check(_lib.skyline_skyd_open(_callback, null, channel.size(), skyd, error), error);
            _skyd = skyd.getValue();
        }

        /** skyline_skyd_get_info */
        public SkydInfo getInfo() throws SkylineAlgorithmsException
        {
            SkydInfo info = new SkydInfo();
            PointerByReference error = new PointerByReference();
            check(_lib.skyline_skyd_get_info(_skyd, info, error), error);
            return info;
        }

        /** skyline_skyd_get_files: all of them, count being SkydInfo.file_count */
        public CachedFileStruct[] getFiles(int count) throws SkylineAlgorithmsException
        {
            if (count == 0)
            {
                return new CachedFileStruct[0];
            }
            CachedFileStruct[] files = (CachedFileStruct[]) new CachedFileStruct().toArray(count);
            PointerByReference error = new PointerByReference();
            check(_lib.skyline_skyd_get_files(_skyd, 0, count, files[0], error), error);
            for (CachedFileStruct file : files)
            {
                file.read();
            }
            return files;
        }

        public interface IndexedConsumer<T>
        {
            void accept(int index, T item) throws SkylineAlgorithmsException;
        }

        /** skyline_skyd_get_group_headers: gives each group header in turn, copied out in blocks */
        public void forEachGroupHeader(int count, IndexedConsumer<GroupHeaderStruct> consumer) throws SkylineAlgorithmsException
        {
            PointerByReference error = new PointerByReference();
            for (int start = 0; start < count; start += BLOCK_SIZE)
            {
                int n = Math.min(BLOCK_SIZE, count - start);
                GroupHeaderStruct[] block = (GroupHeaderStruct[]) new GroupHeaderStruct().toArray(n);
                check(_lib.skyline_skyd_get_group_headers(_skyd, start, n, block[0], error), error);
                for (int i = 0; i < n; i++)
                {
                    block[i].read();
                    consumer.accept(start + i, block[i]);
                }
            }
        }

        /** skyline_skyd_get_transitions: gives each transition in turn, copied out in blocks */
        public void forEachTransition(int count, IndexedConsumer<TransitionStruct> consumer) throws SkylineAlgorithmsException
        {
            PointerByReference error = new PointerByReference();
            for (int start = 0; start < count; start += BLOCK_SIZE)
            {
                int n = Math.min(BLOCK_SIZE, count - start);
                TransitionStruct[] block = (TransitionStruct[]) new TransitionStruct().toArray(n);
                check(_lib.skyline_skyd_get_transitions(_skyd, start, n, block[0], error), error);
                for (int i = 0; i < n; i++)
                {
                    block[i].read();
                    consumer.accept(start + i, block[i]);
                }
            }
        }

        /** skyline_skyd_get_group_ids_proto: from version 17, the ChromatogramGroupIdsProto bytes; null before */
        public byte[] getGroupIdsProto() throws SkylineAlgorithmsException
        {
            PointerByReference bytes = new PointerByReference();
            IntByReference length = new IntByReference();
            PointerByReference error = new PointerByReference();
            if (check(_lib.skyline_skyd_get_group_ids_proto(_skyd, bytes, length, error), error) == STATUS_NO_VALUE)
            {
                return null;
            }
            return bytes.getValue().getByteArray(0, length.getValue());
        }

        /** skyline_skyd_get_legacy_text_id: before version 17, a group id as text */
        public LegacyTextId getLegacyTextId(int index) throws SkylineAlgorithmsException
        {
            PointerByReference text = new PointerByReference();
            IntByReference isQcTrace = new IntByReference();
            PointerByReference error = new PointerByReference();
            check(_lib.skyline_skyd_get_legacy_text_id(_skyd, index, text, isQcTrace, error), error);
            return new LegacyTextId(text(text.getValue()), isQcTrace.getValue() != 0);
        }

        /** skyline_skyd_read_chromatograms: reads and decodes a group's chromatograms */
        public List<ChromatogramData> readChromatograms(int groupIndex) throws SkylineAlgorithmsException
        {
            PointerByReference chromatograms = new PointerByReference();
            PointerByReference error = new PointerByReference();
            check(_lib.skyline_skyd_read_chromatograms(_skyd, groupIndex, chromatograms, error), error);
            return SkylineAlgorithms.readChromatograms(chromatograms.getValue());
        }

        /** skyline_skyd_close */
        @Override
        public void close()
        {
            if (_skyd != null)
            {
                _lib.skyline_skyd_close(_skyd);
                _skyd = null;
            }
        }
    }
}
