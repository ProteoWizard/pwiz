/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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

using System.Collections.Generic;
using System.IO;
using pwiz.BiblioSpec.IO;
using pwiz.Osprey.Chromatography;
using pwiz.Osprey.Core;
using pwiz.Osprey.Scoring;

namespace pwiz.Osprey.Tasks
{
    /// <summary>
    /// How the search extracted each run's chromatograms, as the output .blib records it for
    /// Skyline to extract the same ones.
    /// </summary>
    internal static class ExtractionParameters
    {
        /// <summary>Increase when the parameters written for the same search change.</summary>
        public const int FORMAT_VERSION = 1;

        private const string SOURCE = @"Osprey";

        /// <summary>
        /// The parameter set of every input, by run name, from the runs' calibration files. Throws
        /// <see cref="InvalidDataException"/> naming <paramref name="consumer"/> when one is missing
        /// or unreadable.
        /// </summary>
        public static Dictionary<string, BlibParameterSet> Load(OspreyConfig config, string consumer)
        {
            var parameterSets = new Dictionary<string, BlibParameterSet>();
            foreach (string input in config.InputFiles)
            {
                ScoringTaskShared.LoadMassCalibrations(input, consumer, out var ms2Calibration, out var ms1Calibration, out _);
                parameterSets[Path.GetFileNameWithoutExtension(input)] = Create(config, ms1Calibration, ms2Calibration);
            }
            return parameterSets;
        }

        /// <summary>
        /// The parameter set of a run with these calibrations. It has MS1 parameters only when the
        /// search used MS1, which a unit resolution search does not.
        /// </summary>
        public static BlibParameterSet Create(OspreyConfig config, MzCalibrationResult ms1Calibration, MzCalibrationResult ms2Calibration)
        {
            var parameters = new List<BlibExtractionParameters>();
            if (ResolutionStrategy.Create(config.ResolutionMode).HasMs1Features)
                parameters.Add(CreateMs1(ms1Calibration));
            parameters.Add(CreateMs2(ms2Calibration, config.FragmentTolerance));
            return new BlibParameterSet(SOURCE, parameters);
        }

        private static BlibExtractionParameters CreateMs1(MzCalibrationResult calibration)
        {
            var parameters = new BlibExtractionParameters
            {
                MsLevel = 1,
                MzTolerancePpm = new[] { MzCalibration.Ms1TolerancePpm(calibration) },
                Centroided = true,
                Extractor = BlibExtractionParameters.EXTRACTOR_BASE_PEAK
            };
            SetOffset(parameters, calibration, ToleranceUnit.Ppm);
            return parameters;
        }

        private static BlibExtractionParameters CreateMs2(MzCalibrationResult calibration, FragmentToleranceConfig configured)
        {
            var tolerance = FragmentMassErrorWriter.SearchTolerance(calibration, configured);
            var parameters = new BlibExtractionParameters
            {
                MsLevel = 2,
                Centroided = true,
                Extractor = BlibExtractionParameters.EXTRACTOR_CLOSEST_CENTROID
            };
            if (tolerance.Unit == ToleranceUnit.Ppm)
                parameters.MzTolerancePpm = new[] { tolerance.Tolerance };
            else
                parameters.MzTolerance = new[] { tolerance.Tolerance };
            SetOffset(parameters, calibration, tolerance.Unit);
            return parameters;
        }

        /// <summary>
        /// Sets the offset and the m/z axis it is given over. A run that was not calibrated was
        /// searched with no offset, recorded as zero in <paramref name="uncalibratedUnit"/>.
        /// </summary>
        private static void SetOffset(BlibExtractionParameters parameters, MzCalibrationResult calibration, ToleranceUnit uncalibratedUnit)
        {
            var offset = new[] { calibration.Calibrated ? calibration.Mean : 0.0 };
            if (calibration.Calibrated && calibration.HasOffsetCurve)
            {
                parameters.Mz = calibration.OffsetCurveMz;
                offset = calibration.OffsetCurve;
            }
            var unit = calibration.Calibrated ? MzCalibration.ParseUnit(calibration.Unit) : uncalibratedUnit;
            if (unit == ToleranceUnit.Ppm)
                parameters.MzOffsetPpm = offset;
            else
                parameters.MzOffset = offset;
        }
    }
}
