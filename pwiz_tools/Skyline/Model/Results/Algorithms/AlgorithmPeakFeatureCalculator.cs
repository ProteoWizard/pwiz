/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Mythos 5.2) <noreply .at. anthropic.com>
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
using System.Linq;
using pwiz.Algorithms;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results.Scoring;

namespace pwiz.Skyline.Model.Results.Algorithms
{
    /// <summary>
    /// A peak score from an algorithm library, presented as one of Skyline's peak feature
    /// calculators so that it can be used wherever a score is: to choose the best peak when
    /// results are imported, and as a feature of a trained scoring model.
    /// </summary>
    public sealed class AlgorithmPeakFeatureCalculator : DetailedPeakFeatureCalculator
    {
        public const char NAME_SEPARATOR = '/';
        private readonly IPeakScoreAlgorithm _algorithm;
        private readonly IPeakScorer _scorer;
        private readonly string _fullyQualifiedName;

        public AlgorithmPeakFeatureCalculator(AlgorithmReference reference, IPeakScoreAlgorithm algorithm,
            IPeakScorer scorer) : base(algorithm.Name)
        {
            _algorithm = algorithm;
            _scorer = scorer;
            _fullyQualifiedName = MakeName(reference.Library, reference.Algorithm);
        }

        /// <summary>
        /// Returns the name which identifies the score of an algorithm in saved files.
        /// </summary>
        public static string MakeName(string library, string algorithm)
        {
            return library + NAME_SEPARATOR + algorithm;
        }

        /// <summary>
        /// Returns the reference to the algorithm that a score name stands for, or null if the
        /// name is not the name of a score from an algorithm library.
        /// </summary>
        public static AlgorithmReference ParseName(string name)
        {
            int separatorIndex = name?.IndexOf(NAME_SEPARATOR) ?? -1;
            if (separatorIndex <= 0 || separatorIndex == name.Length - 1)
                return null;
            return new AlgorithmReference(name.Substring(0, separatorIndex), name.Substring(separatorIndex + 1));
        }

        public override string Name
        {
            get { return _algorithm.DisplayName; }
        }

        public override string FullyQualifiedName
        {
            get { return _fullyQualifiedName; }
        }

        public override string Tooltip
        {
            get { return _algorithm.Description; }
        }

        public override bool IsReversedScore
        {
            get { return !_algorithm.IsHigherBetter; }
        }

        public override bool IsReferenceScore
        {
            get { return _algorithm.UsesStandards; }
        }

        public override bool IsMs1Score
        {
            get { return _algorithm.UsesMs1; }
        }

        protected override float Calculate(PeakScoringContext context,
            IPeptidePeakData<IDetailedPeakData> summaryPeakData)
        {
            var precursors = new List<PrecursorChromatograms>();
            var precursorPeaks = new List<PrecursorPeak>();
            var measurements = new List<IReadOnlyList<PeakMeasurement>>();
            foreach (var groupPeakData in summaryPeakData.TransitionGroupPeakData)
            {
                var chromatograms = new List<Chromatogram>();
                var groupMeasurements = new List<PeakMeasurement>();
                PrecursorPeak precursorPeak = null;
                foreach (var transitionPeakData in groupPeakData.TransitionPeakData)
                {
                    var peakData = transitionPeakData.PeakData;
                    var nodeTran = transitionPeakData.NodeTran;
                    var chromatogramSource = nodeTran == null ? ChromatogramSource.unknown :
                        nodeTran.IsMs1 ? ChromatogramSource.ms1 : ChromatogramSource.fragment;
                    chromatograms.Add(new Chromatogram(AsReadOnlyList(peakData.Times),
                        AsReadOnlyList(peakData.Intensities), chromatogramSource, nodeTran == null ? 0 : nodeTran.Mz.Value,
                        nodeTran?.FragmentIonName, null, null,
                        nodeTran == null || context?.Settings == null || nodeTran.IsQuantitative(context.Settings)));
                    if (peakData.IsEmpty)
                    {
                        groupMeasurements.Add(PeakMeasurement.NOT_QUANTIFIABLE);
                        continue;
                    }
                    precursorPeak ??= new PrecursorPeak(new TimeRange(peakData.StartTime, peakData.EndTime),
                        peakData.RetentionTime);
                    var flags = PeakFlags.none;
                    if (peakData.IsFwhmDegenerate)
                        flags |= PeakFlags.fwhm_degenerate;
                    if (peakData.IsTruncated == true)
                        flags |= PeakFlags.truncated;
                    groupMeasurements.Add(new PeakMeasurement(peakData.Area / AlgorithmAdapters.AREA_UNITS_PER_MINUTE,
                        peakData.BackgroundArea / AlgorithmAdapters.AREA_UNITS_PER_MINUTE, peakData.Height,
                        peakData.RetentionTime, peakData.Fwhm, flags));
                }
                var nodeGroup = groupPeakData.NodeGroup;
                precursors.Add(nodeGroup == null
                    ? new PrecursorChromatograms(string.Empty, 0, 0, string.Empty, groupPeakData.IsStandard, chromatograms)
                    : new PrecursorChromatograms(nodeGroup.TransitionGroup.ToString(), nodeGroup.PrecursorMz,
                        nodeGroup.PrecursorCharge, nodeGroup.LabelType.Name, groupPeakData.IsStandard, chromatograms));
                precursorPeaks.Add(precursorPeak);
                measurements.Add(groupMeasurements);
            }
            if (precursorPeaks.All(precursorPeak => precursorPeak == null))
                return float.NaN;

            string peptideId = summaryPeakData.NodePep?.ModifiedSequenceDisplay ?? string.Empty;
            var acquisitionType = context?.Settings == null
                ? AcquisitionType.unknown
                : AlgorithmAdapters.ToAcquisitionType(context.Settings.TransitionSettings.FullScan.AcquisitionMethod);
            var peptide = new PeptideChromatograms(peptideId, peptideId, precursors, new PeakContext(acquisitionType));
            return _scorer.Score(new PeakScoringInput(peptide, new PeakCandidate(precursorPeaks), measurements));
        }

        private static IReadOnlyList<float> AsReadOnlyList(IList<float> values)
        {
            return values as IReadOnlyList<float> ?? values.ToArray();
        }
    }
}
