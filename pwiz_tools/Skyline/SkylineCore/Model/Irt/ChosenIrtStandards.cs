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
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model.Irt
{
    /// <summary>
    /// The iRT standards chosen for the peptides of an imported assay library: an existing standard, the peptides of
    /// one of its proteins, or those of a separate transition list.
    /// </summary>
    public class ChosenIrtStandards
    {
        // How far from 1 the slope of the regression may be for the library to be on the scale of the standard
        private const double SLOPE_TOLERANCE = 0.05;

        private readonly ICollection<DbIrtPeptide> _dbIrtPeptides;
        private List<MeasuredRetentionTime> _irtAdd = new List<MeasuredRetentionTime>();
        private List<SpectrumMzInfo> _librarySpectra = new List<SpectrumMzInfo>();
        private TargetMap<bool> _irtTargets;

        /// <param name="document">The document with the targets of the assay library</param>
        /// <param name="dbIrtPeptides">The peptides of the assay library with their iRT values</param>
        public ChosenIrtStandards(SrmDocument document, ICollection<DbIrtPeptide> dbIrtPeptides)
        {
            Document = document;
            _dbIrtPeptides = dbIrtPeptides;
        }

        /// <summary>The document, with what choosing the standards added to it or moved in it.</summary>
        public SrmDocument Document { get; private set; }

        /// <summary>From the iRT values of the library to the known ones of the standard, or null when unknown.</summary>
        public RegressionLine Regression { get; private set; }

        /// <summary>Whether the library's iRT values are on another scale than the standard's.</summary>
        public bool IsOtherScale => Regression != null && Math.Abs(Regression.Slope - 1) > SLOPE_TOLERANCE;

        /// <summary>
        /// The CiRT peptides in the library, when there are enough of them to choose standards among, or else null.
        /// </summary>
        public IrtStandardMatch MatchCirtPeptides()
        {
            return IrtStandardMatch.Find(IrtStandard.CIRT, _dbIrtPeptides, RCalcIrt.MIN_PEPTIDES_COUNT);
        }

        /// <summary>Makes <paramref name="count"/> of the CiRT peptides matched the standards.</summary>
        public void ChooseCirtPeptides(IrtStandardMatch match, int count)
        {
            Regression = match.Regression;
            SetStandards(IrtPeptidePicker.Pick(count, match.Peptides, match.OutlierTargets));
        }

        /// <summary>
        /// Makes the peptides of a standard the standards. When the library has too few of them, those the document
        /// is missing are added to it.
        /// </summary>
        public void ChooseStandard(IrtStandard standard)
        {
            Regression = IrtStandardMatch.Find(standard, _dbIrtPeptides, null)?.Regression;
            if (Regression != null)
            {
                SetStandards(standard.Peptides.Select(pep => pep.ModifiedTarget));
            }
            else if (standard.HasDocument)
            {
                var missing = new TargetMap<bool>(standard.MissingFromDocument(Document)
                    .Select(target => new KeyValuePair<Target, bool>(target, true)));
                _irtAdd.AddRange(standard.Peptides.Where(pep => missing.ContainsKey(pep.ModifiedTarget))
                    .Select(pep => new MeasuredRetentionTime(pep.ModifiedTarget, pep.Irt, true, true)));
                Document = standard.ImportTo(Document);
            }
        }

        /// <summary>Makes the peptides of a protein the standards, and moves it to the top of the document.</summary>
        public void ChooseProtein(PeptideGroupDocNode protein)
        {
            SetStandards(protein.Molecules.Select(pep => pep.ModifiedTarget));
            if (Document.MoleculeGroupCount > 0)
            {
                var pathFrom = Document.GetPathTo(Document.FindNodeIndex(protein.Id));
                var pathTo = new IdentityPath(Document.MoleculeGroups.First().Id);
                if (!Equals(pathFrom, pathTo))
                    Document = Document.MoveNode(pathFrom, pathTo, out _);
            }
        }

        /// <summary>Makes the peptides of a transition list imported into the document the standards.</summary>
        public void ChooseTransitionList(SrmDocument document, List<MeasuredRetentionTime> irtPeptides, List<SpectrumMzInfo> librarySpectra)
        {
            Document = document;
            _irtAdd = irtPeptides;
            _librarySpectra = librarySpectra;
        }

        /// <summary>
        /// Adds the spectra and iRT values that came with the standards to those of the library, and marks the standards.
        /// </summary>
        /// <param name="librarySpectra">The spectra of the library</param>
        /// <param name="dbIrtPeptides">The peptides of the library with their iRT values</param>
        /// <param name="rescale">True to change the iRT values to the scale of the standard</param>
        public void UpdateLists(List<SpectrumMzInfo> librarySpectra, List<DbIrtPeptide> dbIrtPeptides, bool rescale)
        {
            librarySpectra.AddRange(_librarySpectra);
            dbIrtPeptides.AddRange(_irtAdd.Select(rt => new DbIrtPeptide(rt.PeptideSequence, rt.RetentionTime, true, TimeSource.scan)));
            if (_irtTargets != null)
                dbIrtPeptides.ForEach(pep => pep.Standard = _irtTargets.ContainsKey(pep.ModifiedTarget));
            if (rescale && Regression != null)
                dbIrtPeptides.ForEach(pep => pep.Irt = Regression.GetY(pep.Irt));
        }

        private void SetStandards(IEnumerable<Target> targets)
        {
            _irtTargets = new TargetMap<bool>(targets.Select(target => new KeyValuePair<Target, bool>(target, true)));
        }
    }

    /// <summary>The peptides of a library that belong to an iRT standard, with the regression between their iRT values.</summary>
    public class IrtStandardMatch
    {
        private IrtStandardMatch(DbIrtPeptide[] peptides, Target[] targets, double[] libraryIrts, double[] knownIrts,
            HashSet<int> outlierIndices, RegressionLine regression, int minPoints)
        {
            Peptides = peptides;
            Targets = targets;
            LibraryIrts = libraryIrts;
            KnownIrts = knownIrts;
            OutlierIndices = outlierIndices;
            Regression = regression;
            MinPoints = minPoints;
        }

        /// <summary>
        /// Finds the peptides of <paramref name="standard"/> among those of a library, or null when no regression can be
        /// made of <paramref name="minPoints"/> of them, by default as many as the standard needs.
        /// </summary>
        public static IrtStandardMatch Find(IrtStandard standard, IEnumerable<DbIrtPeptide> dbIrtPeptides, int? minPoints)
        {
            var knownIrts = new TargetMap<double>(standard.Peptides.Select(pep => new KeyValuePair<Target, double>(pep.ModifiedTarget, pep.Irt)));
            var peptides = dbIrtPeptides.Where(pep => knownIrts.ContainsKey(pep.ModifiedTarget)).ToArray();
            var irtsByTarget = new TargetMap<List<double>>(peptides.Select(pep =>
                new KeyValuePair<Target, List<double>>(pep.ModifiedTarget, new List<double>())));
            foreach (var pep in peptides)
                irtsByTarget[pep.ModifiedTarget].Add(pep.Irt);
            var matched = irtsByTarget.Where(kvp => kvp.Value.Count > 0).ToArray();
            var targets = matched.Select(kvp => kvp.Key).ToArray();
            var libraryIrts = matched.Select(kvp => new Statistics(kvp.Value).Median()).ToArray();
            var standardIrts = targets.Select(target => knownIrts[target]).ToArray();

            int regressionMinPoints = minPoints ?? RCalcIrt.MinStandardCount(knownIrts.Count);
            var removed = new List<Tuple<double, double>>();
            if (!IrtRegression.TryGet<RegressionLine>(libraryIrts, standardIrts, regressionMinPoints, out var regression, removed))
                return null;
            var outlierIndices = Enumerable.Range(0, targets.Length)
                .Where(i => removed.Contains(Tuple.Create(libraryIrts[i], standardIrts[i]))).ToHashSet();
            return new IrtStandardMatch(peptides, targets, libraryIrts, standardIrts, outlierIndices, (RegressionLine) regression, regressionMinPoints);
        }

        /// <summary>The library's peptides of the standard, one for each of its iRT values.</summary>
        public DbIrtPeptide[] Peptides { get; }
        /// <summary>The distinct targets of the peptides, in the order of the iRT values.</summary>
        public Target[] Targets { get; }
        /// <summary>The library's median iRT value of each target.</summary>
        public double[] LibraryIrts { get; }
        /// <summary>The standard's iRT value of each target.</summary>
        public double[] KnownIrts { get; }
        /// <summary>The indices of the targets the regression leaves out.</summary>
        public HashSet<int> OutlierIndices { get; }
        public RegressionLine Regression { get; }
        /// <summary>The fewest points the regression was allowed.</summary>
        public int MinPoints { get; }

        public IEnumerable<Target> OutlierTargets => OutlierIndices.Select(i => Targets[i]).ToArray();
    }
}
