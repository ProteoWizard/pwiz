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
using System.Linq;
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
    internal static class ExtractionParametersBuilder
    {
        /// <summary>Increase when the parameters written for the same search change.</summary>
        public const int FORMAT_VERSION = 2;

        /// <summary>
        /// The parameters of every input, by run name, from the runs' calibration files. Throws
        /// <see cref="InvalidDataException"/> naming <paramref name="consumer"/> when one is missing
        /// or unreadable.
        /// </summary>
        public static Dictionary<string, BlibFileParameters> Load(OspreyConfig config, string consumer)
        {
            var fileParameters = new Dictionary<string, BlibFileParameters>();
            foreach (string input in config.InputFiles)
            {
                ScoringTaskShared.LoadMassCalibrations(input, consumer, out var ms2Calibration, out var ms1Calibration, out _);
                fileParameters[Path.GetFileNameWithoutExtension(input)] = Create(config, ms1Calibration, ms2Calibration);
            }
            return fileParameters;
        }

        /// <summary>
        /// The parameters of a run with these calibrations. They have MS1 parameters only when the
        /// search used MS1, which a unit resolution search does not.
        /// </summary>
        public static BlibFileParameters Create(OspreyConfig config, MzCalibrationResult ms1Calibration, MzCalibrationResult ms2Calibration)
        {
            var parameterSets = new List<BlibFileParameterSet>();
            if (ResolutionStrategy.Create(config.ResolutionMode).HasMs1Features)
                AddParameters(CreateMs1(ms1Calibration), 1);
            AddParameters(CreateMs2(ms2Calibration, config.FragmentTolerance), 2);
            return new BlibFileParameters(parameterSets);

            void AddParameters(ExtractionParameters parameters, int msLevel)
            {
                parameterSets.Add(new BlibFileParameterSet(new BlibParameterSet(parameters), msLevel));
            }
        }

        private static ExtractionParameters CreateMs1(MzCalibrationResult calibration)
        {
            return CreateParameters(calibration, MzCalibration.Ms1TolerancePpm(calibration), ToleranceUnit.Ppm,
                ExtractionParameters.EXTRACTOR_BASE_PEAK);
        }

        private static ExtractionParameters CreateMs2(MzCalibrationResult calibration, FragmentToleranceConfig configured)
        {
            var tolerance = FragmentMassErrorWriter.SearchTolerance(calibration, configured);
            return CreateParameters(calibration, tolerance.Tolerance, tolerance.Unit,
                ExtractionParameters.EXTRACTOR_CLOSEST_CENTROID);
        }

        /// <summary>
        /// The offset is in the unit of the calibration. A run that was not calibrated was searched
        /// with no offset, recorded as zero in the unit of the tolerance.
        /// </summary>
        private static ExtractionParameters CreateParameters(MzCalibrationResult calibration, double tolerance,
            ToleranceUnit toleranceUnit, string extractor)
        {
            var parameters = new ExtractionParameters { Centroided = true, Extractor = extractor };
            var offsetUnit = calibration.Calibrated ? MzCalibration.ParseUnit(calibration.Unit) : toleranceUnit;
            if (!calibration.Calibrated || !calibration.HasOffsetCurve)
                return parameters with { Window = CreateWindow(calibration.Calibrated ? calibration.Mean : 0.0) };
            return parameters with
            {
                MzWindows = calibration.OffsetCurveMz.Zip(calibration.OffsetCurve,
                    (mz, offset) => new ExtractionParameters.MzWindow { Mz = mz, Window = CreateWindow(offset) }).ToArray()
            };

            ExtractionParameters.ExtractionWindow CreateWindow(double offset)
            {
                return new ExtractionParameters.ExtractionWindow
                {
                    MzOffset = offsetUnit == ToleranceUnit.Ppm ? null : offset,
                    MzOffsetPpm = offsetUnit == ToleranceUnit.Ppm ? offset : null,
                    MzTolerance = toleranceUnit == ToleranceUnit.Ppm ? null : tolerance,
                    MzTolerancePpm = toleranceUnit == ToleranceUnit.Ppm ? tolerance : null
                };
            }
        }
    }
}
