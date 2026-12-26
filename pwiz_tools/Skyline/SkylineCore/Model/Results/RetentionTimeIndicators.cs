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

using System;
using System.Collections.Generic;
using System.Linq;
using pwiz.Common.Collections;
using pwiz.CommonMsData;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.RetentionTimes;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// The retention times a chromatogram graph marks for the precursors it shows in one file: the time predicted or
    /// given for the peptide, and the times it was identified by MS/MS, as far as the user's settings show them.
    /// </summary>
    public class RetentionTimeIndicators
    {
        private readonly SrmDocument _document;
        private readonly ChromatogramSet _chromatograms;
        private readonly MsDataFileUri _filePath;
        private readonly IList<PeptideDocNode> _peptides;
        private readonly IList<TransitionGroupDocNode> _precursors;

        /// <param name="document">The document</param>
        /// <param name="chromatograms">The replicate</param>
        /// <param name="filePath">The file of the replicate which is shown</param>
        /// <param name="peptides">The peptide of each precursor</param>
        /// <param name="precursors">The precursors shown</param>
        public RetentionTimeIndicators(SrmDocument document, ChromatogramSet chromatograms, MsDataFileUri filePath,
            IList<PeptideDocNode> peptides, IList<TransitionGroupDocNode> precursors)
        {
            _document = document;
            _chromatograms = chromatograms;
            _filePath = filePath;
            _peptides = peptides;
            _precursors = precursors;
            IdTimes = ImmutableList<IdTime>.EMPTY;
            AlignedIdTimes = UnalignedIdTimes = ImmutableList<double>.EMPTY;
        }

        /// <summary>The retention time the document's predictor gives, or null.</summary>
        public double? PredictedTime { get; private set; }

        /// <summary>The width of the predictor's time window.</summary>
        public double PredictedWindow { get; private set; }

        /// <summary>The time given for the peptide in the document, which is shown in place of a predicted one.</summary>
        public ExplicitRetentionTimeInfo ExplicitTime { get; private set; }

        /// <summary>When the peptide was identified in the file.</summary>
        public ImmutableList<IdTime> IdTimes { get; private set; }

        /// <summary>When it was identified in other files, aligned to this one.</summary>
        public ImmutableList<double> AlignedIdTimes { get; private set; }

        /// <summary>When it was identified in files with no alignment to this one.</summary>
        public ImmutableList<double> UnalignedIdTimes { get; private set; }

        /// <summary>True when identification times cannot be shown until the libraries are loaded.</summary>
        public bool IsWaitingForLibraries { get; private set; }

        /// <summary>True when aligned identification times cannot be shown until the files are aligned.</summary>
        public bool IsWaitingForAlignment { get; private set; }

        public void FindPredictedTime()
        {
            var settings = _document.Settings;
            var peptide = _peptides.FirstOrDefault();
            if (peptide == null)
                return;
            var regression = settings.PeptideSettings.Prediction.RetentionTime;
            if (regression != null && Settings.Default.ShowRetentionTimePred)
            {
                var modifiedSequence = settings.GetModifiedSequence(peptide.SourceUnmodifiedTarget, IsotopeLabelType.light, peptide.ExplicitMods);
                PredictedTime = regression.GetRetentionTime(modifiedSequence, _chromatograms.FindFile(_filePath));
                PredictedWindow = regression.TimeWindow;
            }
            if (_peptides.All(other => Equals(other.ExplicitRetentionTime, peptide.ExplicitRetentionTime)))
                ExplicitTime = peptide.ExplicitRetentionTime;
        }

        /// <param name="isSrm">True for a file of SRM data, which has no MS/MS spectra to identify peptides with</param>
        public void FindIdTimes(bool isSrm)
        {
            var settings = _document.Settings;
            var libraries = settings.PeptideSettings.Libraries;
            bool fullScan = settings.TransitionSettings.FullScan.IsEnabled && !isSrm;
            if (fullScan)
            {
                if (!libraries.IsLoaded)
                {
                    IsWaitingForLibraries = Settings.Default.ShowPeptideIdTimes || Settings.Default.ShowAlignedPeptideIdTimes ||
                                            Settings.Default.ShowUnalignedPeptideIdTimes;
                    return;
                }
                IsWaitingForAlignment = Settings.Default.ShowAlignedPeptideIdTimes && !DocumentRetentionTimes.IsLoaded(_document);
            }
            if (!libraries.IsLoaded || !fullScan && !libraries.HasMidasLibrary)
                return;
            if (Settings.Default.ShowPeptideIdTimes)
            {
                IdTimes = ImmutableList.ValueOf(_peptides.Distinct().SelectMany(peptide =>
                    GetIdTimes(peptide, _precursors.Where((_, i) => ReferenceEquals(_peptides[i], peptide)).ToList())));
            }
            var targets = _peptides.SelectMany(settings.GetTargets).Distinct().ToList();
            if (Settings.Default.ShowAlignedPeptideIdTimes)
                AlignedIdTimes = SortTimes(settings.GetAlignedRetentionTimes(_chromatograms, _filePath, targets));
            if (Settings.Default.ShowUnalignedPeptideIdTimes)
            {
                UnalignedIdTimes = SortTimes(settings.GetRetentionTimesNotAlignedTo(_chromatograms, _filePath, targets,
                    _precursors.Select(precursor => precursor.PrecursorMz).ToArray()));
            }
        }

        private static ImmutableList<double> SortTimes(IEnumerable<double> times)
        {
            return ImmutableList.ValueOf(times.Distinct().OrderBy(time => time));
        }

        /// <summary>
        /// The IDs of every library precursor of a peptide, since all are pooled as evidence for each
        /// of its precursors, with those that are not one of its displayed precursors described. Small molecules
        /// show only the IDs of the displayed precursors, whose adducts may share a charge.
        /// </summary>
        private IEnumerable<IdTime> GetIdTimes(PeptideDocNode peptide, IList<TransitionGroupDocNode> precursors)
        {
            var settings = _document.Settings;
            if (!peptide.IsProteomic)
            {
                return precursors.SelectMany(precursor =>
                    settings.TryGetRetentionTimes(peptide, precursor.PrecursorAdduct, _filePath, out _, out var times)
                        ? times.Select(time => new IdTime(time, string.Empty))
                        : Array.Empty<IdTime>());
            }
            return settings.GetPrecursorIdTimes(peptide, _filePath).SelectMany(idTimes =>
            {
                string description = DescribePrecursor(idTimes.Precursor, precursors);
                return idTimes.Times.Select(time => new IdTime(time, description));
            });
        }

        /// <summary>
        /// Nothing for a displayed precursor, and otherwise the charge and, when it is not displayed, the label type
        /// of the precursor that was identified, e.g. "+++" or "++ (light)".
        /// </summary>
        private static string DescribePrecursor(LibraryPrecursor precursor, IList<TransitionGroupDocNode> precursors)
        {
            if (precursors.Any(precursor.IsPrecursor))
                return string.Empty;
            string chargeText = Transition.GetChargeIndicator(precursor.Adduct);
            if (precursors.Any(other => Equals(precursor.LabelType, other.LabelType)))
                return chargeText;
            return TextUtil.SpaceSeparate(chargeText, string.Format(@"({0})", precursor.LabelType));
        }

        /// <summary>A time a peptide was identified, and which precursor of it, when that is not one displayed.</summary>
        public class IdTime
        {
            public IdTime(double time, string precursorDescription)
            {
                Time = time;
                PrecursorDescription = precursorDescription;
            }

            public double Time { get; }
            public string PrecursorDescription { get; }
        }
    }
}
