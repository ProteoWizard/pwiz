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

import com.sun.jna.Library;
import com.sun.jna.Native;
import com.sun.jna.Pointer;
import com.sun.jna.Structure;
import com.sun.jna.ptr.DoubleByReference;
import com.sun.jna.ptr.PointerByReference;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.util.Map;

/**
 * Java binding (JNA) for SkylineAlgorithmsNative, the C interface to Skyline's algorithms: calibration
 * curves and limits of detection through {@link RegressionFit} and {@link CalibrationCurve}, and .skyd
 * files through {@link SkydFile}, which hides every detail of the file format. The C contract is
 * skyline_algorithms.h.
 * <p>
 * The jar Publish-SkylineAlgorithmsJar.ps1 builds holds these classes and the native libraries as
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

    interface NativeLibrary extends Library
    {
        int skyline_algorithms_abi_version();
        void skyline_error_free(Pointer error);

        int skyline_fit_calibration_curve(String fitName, double[] x, double[] y, double[] weights, int count,
                                          CalibrationNative.CurveStruct curve, PointerByReference error);
        int skyline_calibration_curve_get_y(CalibrationNative.CurveStruct curve, double x, DoubleByReference y,
                                            PointerByReference error);
        int skyline_calibration_curve_get_x(CalibrationNative.CurveStruct curve, double y, DoubleByReference x,
                                            PointerByReference error);
        int skyline_lod_turning_point(CalibrationNative.CurveStruct curve, double[] standardX, int count, DoubleByReference lod,
                                      PointerByReference error);
        int skyline_lod_turning_point_std_err(double[] x, double[] y, double[] weights, int count, DoubleByReference lod,
                                              PointerByReference error);
        int skyline_lod_blank_plus_sd_multiple(CalibrationNative.CurveStruct curve, double[] blanks, int count,
                                               double sdMultiple, DoubleByReference lod, PointerByReference error);

        int skyline_skyd_newest_readable_version();
        int skyline_skyd_open(SkydNative.ReadCallback read, Pointer context, long length, PointerByReference skyd,
                              PointerByReference error);
        void skyline_skyd_close(Pointer skyd);
        int skyline_skyd_get_info(Pointer skyd, SkydNative.SkydInfo info, PointerByReference error);
        int skyline_skyd_get_files(Pointer skyd, int start, int count, SkydNative.CachedFileStruct files,
                                   PointerByReference error);
        int skyline_skyd_get_group_headers(Pointer skyd, int start, int count, SkydNative.GroupHeaderStruct headers,
                                           PointerByReference error);
        int skyline_skyd_get_transitions(Pointer skyd, int start, int count, SkydNative.TransitionStruct transitions,
                                         PointerByReference error);
        int skyline_skyd_get_group_ids(Pointer skyd, int start, int count, SkydNative.GroupIdStruct groupIds,
                                       PointerByReference error);
        int skyline_skyd_get_spectrum_filter(Pointer skyd, int groupIdIndex, int start, int count,
                                             SkydNative.PredicateStruct predicates, PointerByReference error);
        int skyline_skyd_read_chromatograms(Pointer skyd, int groupIndex, PointerByReference chromatograms,
                                            PointerByReference error);
        int skyline_decode_chromatograms(byte[] compressed, int length, int uncompressedSize, int numPoints, int numTransitions,
                                         int flags, int[] sources, PointerByReference chromatograms, PointerByReference error);
        int skyline_chromatograms_get_info(Pointer chromatograms, SkydNative.ChromatogramsInfoStruct info,
                                           PointerByReference error);
        int skyline_chromatograms_get(Pointer chromatograms, int index, SkydNative.ChromatogramStruct chromatogram,
                                      PointerByReference error);
        int skyline_chromatograms_interpolate(Pointer chromatograms, PointerByReference interpolated, PointerByReference error);
        void skyline_chromatograms_free(Pointer chromatograms);
    }

    private static NativeLibrary _library;

    static synchronized NativeLibrary library()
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
    static int check(int status, PointerByReference error) throws SkylineAlgorithmsException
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

    static String text(Pointer p)
    {
        return p == null ? null : p.getString(0, StandardCharsets.UTF_8.name());
    }

    /** skyline_algorithms_abi_version */
    public static int getAbiVersion()
    {
        return library().skyline_algorithms_abi_version();
    }
}
