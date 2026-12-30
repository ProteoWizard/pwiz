/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 4.8) <noreply .at. anthropic.com>
 *                Claude Code (Claude Fable 5.1) <noreply .at. anthropic.com>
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
using pwiz.Common.SystemUtil;
using pwiz.Osprey.Core;

namespace pwiz.Osprey.FDR.ModelDiagnostics
{
    /// <summary>
    /// Entrapment classification of a precursor, derived from an FDRBench
    /// pairing manifest (target / decoy / p_target / p_decoy). <see cref="Unknown"/>
    /// is used when no manifest is supplied; the report then degrades to the
    /// is_decoy-only Target/Decoy split.
    /// </summary>
    public enum EntrapmentClass
    {
        Unknown = 0,
        Target,
        Decoy,
        PTarget,
        PDecoy,
    }

    /// <summary>
    /// The full, serializable data model behind the <c>--model-diagnostics</c>
    /// HTML report. Pure computation over the first-pass FDR results
    /// (<see cref="FdrEntry"/> lists), the trained model's
    /// <see cref="FeatureContributions"/>, and an optional per-sequence
    /// entrapment classification from a pairing manifest. Performs no I/O and
    /// pulls in no presentation concern -- the HTML writer (in the Tasks layer)
    /// serializes this to a JSON blob and injects it into the page template.
    ///
    /// Every array here is already reduced to what a chart needs (binned
    /// histograms, thinned q/FDP curves), so the embedded JSON stays small even
    /// for an Astral-scale run.
    /// </summary>
    public sealed partial class ModelDiagnosticsData
    {
        // ----- run metadata -----
        public string GeneratedUtc { get; set; }
        public string OspreyVersion { get; set; }
        public string OutputName { get; set; }
        public int FileCount { get; set; }
        public int FeatureCount { get; set; }
        public double RunFdr { get; set; }
        public string FdrLevel { get; set; }
        public bool HasEntrapment { get; set; }

        /// <summary>
        /// What this page does and does not represent, stated in the page itself. Set by the
        /// render step (never by a fold), because it describes which products existed at render
        /// time rather than anything pass 1 computed.
        ///
        /// <para>A report whose pass-2 sections are merely ABSENT is indistinguishable, to
        /// someone opening the file a week later with no console scrollback, from a complete
        /// report of a run that found nothing in pass 2. That is the silently-invalid-output
        /// shape, so the incompleteness is an artifact-level statement and not only a log line.</para>
        /// </summary>
        public CompletenessInfo Completeness { get; set; }

        // ----- population counts (best-per-precursor) -----
        public int NTarget { get; set; }
        public int NDecoy { get; set; }
        public int NPTarget { get; set; }
        public int NPDecoy { get; set; }

        // Classification health: how many entries matched the manifest by
        // modified sequence vs fell back to the is_decoy-only split. A large
        // NUnclassified on an entrapment run signals a sequence-key mismatch.
        public int NClassifiedFromManifest { get; set; }
        public int NUnclassified { get; set; }

        // ----- tabs -----
        public double ModelComposite { get; set; }
        public bool ModelDegenerate { get; set; }

        /// <summary>
        /// True when the first-pass model is gradient-boosted trees
        /// (<see cref="FeatureContributions.IsTreeEnsemble"/>): <see cref="Model"/> then lists
        /// each feature's target-decoy mean gap and histograms with no coefficient or
        /// contribution, and the page says the contribution table does not apply rather than
        /// that the model was not retrained. Written only when true
        /// (<see cref="ShouldSerializeModelIsTreeEnsemble"/>), so a linear model's data is
        /// byte-for-byte what it was before trees were reported.
        /// </summary>
        public bool ModelIsTreeEnsemble { get; set; }

        /// <summary>Newtonsoft's conditional-serialization convention for
        /// <see cref="ModelIsTreeEnsemble"/>: this project has no Json.NET reference to put an
        /// attribute on it.</summary>
        public bool ShouldSerializeModelIsTreeEnsemble()
        {
            return ModelIsTreeEnsemble;
        }

        public List<FeatureRow> Model { get; set; }
        /// <summary>
        /// The complete pass-2 (final reported pool) bundle -- every pass-dependent
        /// card recomputed on the post-compaction, second-pass-q-valued pool -- so the
        /// report's top-level Pass 1 / Pass 2 switch can re-source the whole page at
        /// once. Null on a single-pass run (no reconciliation), which hides the switch.
        /// Its structural half (<see cref="Pass2Data.Model"/> /
        /// <see cref="Pass2Data.DensityRatio"/> / <see cref="Pass2Data.WinFraction"/>)
        /// needed a retrained second-pass model, and no surviving mode trains one
        /// (issue #4484), so it is null and the report's structural cards degrade to a
        /// "pass-2 model n/a" note while the q-driven half still renders. Built by the
        /// end-of-run writer (SecondPassFdrTask) via
        /// <see cref="BuildPass2"/>. Shares <see cref="FeatureHistEdges"/> with pass 1
        /// (same standardized bins).
        /// </summary>
        public Pass2Data Pass2 { get; set; }
        /// <summary>
        /// Shared bin edges for the per-feature standardized-value histograms
        /// (<see cref="FeatureRow.TargetHist"/> / <see cref="FeatureRow.DecoyHist"/>),
        /// or null when they were not collected. Drives the Skyline mProphet
        /// "Feature Scores" per-feature distribution view.
        /// </summary>
        public double[] FeatureHistEdges { get; set; }
        /// <summary>
        /// The first-pass model on its own training subset (#4550, #4467): final-training-set
        /// population, composite ROC curves, permutation baseline, correlation and groups. Null
        /// when the model carries no training-set analysis; the per-feature values are on
        /// <see cref="Model"/>'s rows.
        /// </summary>
        public TrainingSetView TrainingSet { get; set; }
        public ScoreHistogram Scores { get; set; }
        /// <summary>
        /// Non-parametric null-alignment ratios (Storey-style) derived from
        /// <see cref="Scores"/>: the per-class score-density ratios target:decoy
        /// and (when entrapment is present) p_target:p_decoy, plus a left-side
        /// flatness KPI. Null when there is no score histogram to divide.
        /// </summary>
        public DensityRatioData DensityRatio { get; set; }
        /// <summary>
        /// The FDR-calibration views the report offers. Each pairs an Osprey
        /// q-value axis (run- vs experiment-scope precursor q, at pass 1 or 2)
        /// with the entrapment FDP estimators. The experiment-scope views
        /// reproduce the FDRBench <c>--fdrbench</c> plots (FDRBench passes Osprey's
        /// own q through); the run-scope views are the per-run picture FDRBench
        /// does not show.
        /// </summary>
        public List<FdpView> FdpViews { get; set; }
        public WinFractionData WinFraction { get; set; }
        // ReSharper disable once CollectionNeverQueried.Global
        public List<FileSummaryRow> PerFile { get; set; }
        public IdYieldData IdYield { get; set; }
        /// <summary>
        /// Cross-run detection reproducibility (entrapment-free FDR QC): per-run
        /// detected-precursor counts and their cumulative union / intersection over
        /// runs, plus the histogram of precursors by the number of runs they are
        /// detected in. Real precursors reproduce across replicate runs while
        /// FDR-escaping false precursors do not, so a runaway union / collapsing
        /// intersection and a growing "detected in only one run" bump read FDR trouble
        /// with no decoy or entrapment model -- the picture that works on the ordinary
        /// target+decoy libraries most users run. Built unconditionally from the
        /// reported per-file passing REAL-target precursors (unique per modified
        /// sequence + charge; decoys and entrapment excluded as in <see cref="IdYield"/>).
        /// </summary>
        public CrossRunDetection CrossRun { get; set; }
        /// <summary>
        /// Single-peak multiple-ID co-assignment on the FIRST-PASS pool (issue #4522): how often
        /// an accepted precursor sits on a peak a better-scoring same-m/z precursor already
        /// explains. Pass 1 is the true per-run detection picture - pre-compaction, before Stage 6
        /// moves any peak - so this is the scoring / peak-assignment property, uncontaminated by
        /// reconciliation. Null when the apex RT source was unavailable (see
        /// <c>PeakCoAssignmentSource</c>), which is logged rather than silently blank.
        /// </summary>
        public CoAssignmentData CoAssignment { get; set; }

        /// <summary>
        /// A trained model for one FDR pass: its feature-contribution table, the
        /// composite target/decoy separation, and the best-per-precursor composite
        /// score histogram over the pool it was trained on. Pass 1 lives in the
        /// top-level fields; pass 2 (the second-pass retrain) is this type.
        /// </summary>
        public sealed class ModelPass
        {
            public double Composite { get; set; }
            public bool Degenerate { get; set; }
            public List<FeatureRow> Features { get; set; }
            public ScoreHistogram Scores { get; set; }
            /// <summary>This pass's model on its own training subset, or null.</summary>
            public TrainingSetView TrainingSet { get; set; }
        }

        /// <summary>
        /// The complete pass-2 (final reported pool) bundle behind the report's
        /// top-level Pass 1 / Pass 2 switch: every pass-dependent card recomputed on
        /// the post-compaction, second-pass-q-valued pool. Split into a STRUCTURAL half
        /// (score/model-derived) and a Q-DRIVEN half (reported-pool q-derived).
        ///
        /// <para>The Q-DRIVEN half is what the second pass produces:
        /// the <c>transfer</c> yields reported q-values and
        /// nothing else. The STRUCTURAL half needed a retrained second-pass model, and
        /// there is no longer a mode that trains one - the retrain was removed because a
        /// compacted pool is decoy-depleted and retraining on it mis-estimates the null
        /// (issue #4484). So the structural half is null in production today and the
        /// report's Model / Density / Competition cards show their "pass-2 model n/a"
        /// note. It is kept as a shape rather than deleted because its replacement is
        /// specified and sourced differently: the FROZEN pass-1 coefficients, already on
        /// disk in <c>.1st-pass.model.json</c>, plus per-feature running sums folded per
        /// run. <see cref="BuildPass2"/> still accepts contributions so that shape stays
        /// covered and has somewhere to reconnect.</para>
        /// </summary>
        /// <summary>
        /// Which passes this page represents and how much of the cohort reached them, so the
        /// page can say what it is rather than leaving the reader to infer it from an absent
        /// section. Rendered as a banner whenever <see cref="Pass2Present"/> is false.
        /// </summary>
        public sealed class CompletenessInfo
        {
            /// <summary>True when the pass-2 product was on disk at render time.</summary>
            public bool Pass2Present { get; set; }
            /// <summary>Runs that contributed rows to the pass-1 fold.</summary>
            public int RunsContributed { get; set; }
            /// <summary>Runs the analysis was asked for; equal to <see cref="RunsContributed"/>
            /// once every run's first pass has completed.</summary>
            public int RunsExpected { get; set; }
            /// <summary>Operator-facing reason the page is partial, or null when it is not.</summary>
            public string Reason { get; set; }
        }

        public sealed class Pass2Data
        {
            // ----- structural half (null under confidence-transfer mode) -----
            /// <summary>The second-pass model: feature table, composite separation, and
            /// composite score histogram (the Density plot's source). Null when the second
            /// pass did not retrain (transfer mode). Shares
            /// <see cref="FeatureHistEdges"/> with pass 1.</summary>
            public ModelPass Model { get; set; }
            /// <summary>Non-parametric null-alignment density ratios over the pass-2
            /// composite scores. Null when <see cref="Model"/> is (transfer mode).</summary>
            public DensityRatioData DensityRatio { get; set; }
            /// <summary>Paired decoy-win fraction over the pass-2 reported pool. Null when
            /// <see cref="Model"/> is (transfer mode).</summary>
            public WinFractionData WinFraction { get; set; }

            // ----- q-driven half (present whenever a second-pass q exists) -----
            /// <summary>FDR-calibration views (experiment + per-run) for the reported pool.
            /// Empty when the pool carries no entrapment (nothing to calibrate against).</summary>
            public List<FdpView> FdpViews { get; set; }
            /// <summary>Identification-yield curve (both precursor-q scopes) on the reported pool.</summary>
            public IdYieldData IdYield { get; set; }
            /// <summary>Cross-run detection reproducibility on the reported pool.</summary>
            public CrossRunDetection CrossRun { get; set; }
            /// <summary>Per-file passing precursor counts on the reported pool.</summary>
            public List<FileSummaryRow> PerFile { get; set; }
            /// <summary>
            /// Single-peak multiple-ID co-assignment on the REPORTED pool - what the user actually
            /// receives. Read it against the pass-1 panel rather than alone: the difference is
            /// reconciliation's net effect, which measures as fewer co-assigned precursors but a
            /// HIGHER entrapment enrichment (see <see cref="CoAssignmentData.PostReconciliation"/>
            /// for the numbers and the direction, which is not the intuitive one).
            /// </summary>
            public CoAssignmentData CoAssignment { get; set; }
            /// <summary>
            /// Protein-group FDP from the entrapment proteins: the picked-protein q of the
            /// reported groups against the groups made only of entrapment proteins. Null when
            /// the library has no entrapment on proteins of its own.
            /// </summary>
            public ProteinEntrapmentView ProteinEntrapment { get; set; }
        }

        /// <summary>
        /// The protein-level analogue of <see cref="FdpView"/>: the protein-group q-value axis
        /// against the combined entrapment estimate, where the entrapment groups are those made
        /// only of entrapment proteins (the <c>_p_target</c> accessions) and r is the library's
        /// entrapment-protein to target-protein count ratio. Entrapment placed on target proteins
        /// is not counted here: it belongs to a target protein's group by design.
        /// </summary>
        public sealed class ProteinEntrapmentView
        {
            /// <summary>Entrapment proteins over target proteins in the searched library.</summary>
            public double EntrapmentRatio { get; set; }
            public int NLibraryTargetProteins { get; set; }
            public int NLibraryEntrapmentProteins { get; set; }
            /// <summary>The protein-group q-value axis (experiment-level picked-protein q).</summary>
            public double[] Q { get; set; }
            public int[] NTargetGroups { get; set; }
            public int[] NEntrapmentGroups { get; set; }
            /// <summary><c>(1 + 1/r) * n_e / (n_t + n_e)</c> at each q.</summary>
            public double[] Combined { get; set; }
            /// <summary>Entrapment groups a calibrated q would let through at each threshold.</summary>
            public double[] ExpectedEntrapment { get; set; }
        }

        /// <summary>
        /// Builds <see cref="ProteinEntrapmentView"/> from the reported protein groups: each a
        /// (made only of entrapment proteins, group q) pair, swept up the target groups' q as
        /// <see cref="FdpView"/> sweeps precursors. Null when there is no entrapment protein in
        /// the library or no target group to sweep.
        /// </summary>
        public static ProteinEntrapmentView BuildProteinEntrapmentView(
            IEnumerable<KeyValuePair<bool, double>> groupsEntrapmentAndQ,
            int nLibraryTargetProteins, int nLibraryEntrapmentProteins)
        {
            if (nLibraryTargetProteins <= 0 || nLibraryEntrapmentProteins <= 0)
                return null;
            var targetQ = new List<double>();
            var entrapQ = new List<double>();
            foreach (var kv in groupsEntrapmentAndQ)
                (kv.Key ? entrapQ : targetQ).Add(kv.Value);
            if (targetQ.Count == 0)
                return null;
            targetQ.Sort(); // Array.Sort OK: primitive q doubles, value is whole key, tie order immaterial to the <= sweep
            entrapQ.Sort(); // Array.Sort OK: primitive q doubles, value is whole key, tie order immaterial to the <= sweep
            double r = (double)nLibraryEntrapmentProteins / nLibraryTargetProteins;
            var qs = new List<double>();
            var nt = new List<int>();
            var ne = new List<int>();
            var comb = new List<double>();
            var expected = new List<double>();
            int ei = 0, nE = 0;
            for (int i = 0; i < targetQ.Count; i++)
            {
                double t = targetQ[i];
                while (ei < entrapQ.Count && entrapQ[ei] <= t) { nE++; ei++; }
                int nT = i + 1;
                double denom = nT + nE;
                qs.Add(t);
                nt.Add(nT);
                ne.Add(nE);
                comb.Add((1.0 + 1.0 / r) * nE / denom);
                expected.Add(t * denom * r / (1.0 + r));
            }
            var idx = ThinFdpIndices(qs);
            return new ProteinEntrapmentView
            {
                EntrapmentRatio = r,
                NLibraryTargetProteins = nLibraryTargetProteins,
                NLibraryEntrapmentProteins = nLibraryEntrapmentProteins,
                Q = Pick(qs, idx),
                NTargetGroups = Pick(nt, idx),
                NEntrapmentGroups = Pick(ne, idx),
                Combined = Pick(comb, idx),
                ExpectedEntrapment = Pick(expected, idx),
            };
        }

        /// <summary>One row of the trained-model feature-contribution table.</summary>
        public sealed class FeatureRow
        {
            public int Index { get; set; }
            public string Label { get; set; }
            public double Coefficient { get; set; }
            public double Percent { get; set; }
            public double DeltaMu { get; set; }
            public double Weighted { get; set; }
            public bool Reversed { get; set; }
            /// <summary>Negative percent contribution: the feature pushes decoys up (Skyline reds this row).</summary>
            public bool Unexpected { get; set; }
            /// <summary>
            /// This feature's standardized-value histogram for target / decoy
            /// precursors over <see cref="FeatureHistEdges"/> (null when not
            /// collected). The per-feature analog of the composite-score view,
            /// shown on demand when the row is selected.
            /// </summary>
            public int[] TargetHist { get; set; }
            public int[] DecoyHist { get; set; }

            // ---- Fold-to-fold weight stability (#4550): the composition's reproducibility.
            // Coefficient is the fold mean. NaN for a tree ensemble.
            public double FoldWeightSd { get; set; } = double.NaN;
            public double FoldWeightMin { get; set; } = double.NaN;
            public double FoldWeightMax { get; set; } = double.NaN;
            /// <summary>Every fold's weight has the same sign.</summary>
            public bool FoldSignConsistent { get; set; }

            // ---- The final training set (#4550, #4467), from TrainingSetAnalysis.FeatureStats.
            // NaN / null when the model carries no training-set analysis - also the defaults, so a
            // pass-1 product written before these keys existed reads back as "not available".
            /// <summary>P(positive &gt; decoy) on the pooled final training set, ties half.</summary>
            public double Auroc { get; set; } = double.NaN;
            public double AurocFoldMin { get; set; } = double.NaN;
            public double AurocFoldMax { get; set; } = double.NaN;
            public double CohenD { get; set; } = double.NaN;
            /// <summary>TPR at <see cref="TrainingSetView.ReferenceFpr"/>.</summary>
            public double TprAtReferenceFpr { get; set; } = double.NaN;
            /// <summary>TPR at each <see cref="TrainingSetView.RocFpr"/>.</summary>
            public double[] RocTpr { get; set; }
            /// <summary>Final-training-set histograms over <see cref="FeatureHistEdges"/>.</summary>
            public int[] TrainTargetHist { get; set; }
            public int[] TrainDecoyHist { get; set; }
            /// <summary>Fractional drop in held-out passing targets with this feature permuted.</summary>
            public double PermutationDrop { get; set; } = double.NaN;
            /// <summary>Index into <see cref="TrainingSetView.Groups"/>, or -1 when ungrouped.</summary>
            public int Group { get; set; } = -1;
        }

        /// <summary>
        /// Best-per-precursor composite-score histogram, one count array per
        /// class over a shared set of bin edges, plus a normal fit to the decoy
        /// scores (the Skyline "decoy normal distribution" overlay).
        /// </summary>
        public sealed class ScoreHistogram
        {
            public double[] BinEdges { get; set; }
            public int[] Target { get; set; }
            public int[] Decoy { get; set; }
            public int[] PTarget { get; set; }
            public int[] PDecoy { get; set; }
            public double DecoyMean { get; set; }
            public double DecoyStd { get; set; }
            public long DecoyN { get; set; }
        }

        /// <summary>
        /// Non-parametric null-alignment ratios and the left-side flatness KPI,
        /// derived from a <see cref="ScoreHistogram"/>'s per-class count arrays
        /// (the Storey-style check). Each class density integrates to 1, so the
        /// ratio lines are pure shape comparisons on a unit scale. Companion to
        /// the decoy-normal overlay, but with no parametric fit: a decoy that
        /// tracks the false-target null rides a flat plateau on the null-dominated
        /// left; one that mistracks makes the target:decoy left side slope.
        /// </summary>
        public sealed class DensityRatioData
        {
            /// <summary>Score bin centers (the shared x for both ratio lines).</summary>
            public double[] BinCenters { get; set; }
            /// <summary>
            /// target:decoy density ratio per bin -- the diagnostic line. NaN in
            /// bins empty on either side. Flat on the null-dominated left at the
            /// null fraction pi0 (&lt; 1; the target carries the true-hit mass),
            /// then rises where real hits begin.
            /// </summary>
            public double[] TargetDecoy { get; set; }
            /// <summary>
            /// p_target:p_decoy density ratio per bin -- the matched-null reference
            /// line, or null when there is no entrapment. Both classes are pure
            /// null, so it rides ~1 flat throughout: "what a matched null pair
            /// looks like."
            /// </summary>
            public double[] PTargetPDecoy { get; set; }
            /// <summary>Lower score bound of the null region the flatness KPI was fit over (NaN if unmeasured).</summary>
            public double NullRegionLo { get; set; }
            /// <summary>Upper score bound of the null region the flatness KPI was fit over (NaN if unmeasured).</summary>
            public double NullRegionHi { get; set; }
            /// <summary>Number of bins that fed the target:decoy flatness fit.</summary>
            public int NullRegionBins { get; set; }
            /// <summary>
            /// Headline KPI: the tilt of the target:decoy plateau across the null
            /// region -- the weighted least-squares slope of ln(target:decoy)
            /// against a null-region-normalized score in [0, 1]. ~0 = flat (decoys
            /// track the false-target null); a large magnitude means the left side
            /// slopes (a decoy-quality / equal-chance violation), caught with no
            /// parametric fit. NaN when the null region has too little support to
            /// assess.
            /// </summary>
            public double FlatnessSlope { get; set; }
            /// <summary>
            /// Bonus Storey read: the left-plateau height of target:decoy (the
            /// weighted geometric-mean ratio over the null region) ~ pi0 = 1 -
            /// true-hit fraction. NaN when unmeasured.
            /// </summary>
            public double PlateauRatio { get; set; }
            /// <summary>
            /// The reference line's flatness (slope of ln(p_target:p_decoy) over
            /// the same null window) -- expected ~0 since both are pure null. NaN
            /// with no entrapment or insufficient support. A same-run "what flat
            /// looks like" baseline for <see cref="FlatnessSlope"/>.
            /// </summary>
            public double RefFlatnessSlope { get; set; }
            /// <summary>True when the p_target:p_decoy reference line is present (an entrapment run).</summary>
            public bool HasEntrapment { get; set; }
        }

        /// <summary>
        /// One FDR-calibration curve: an Osprey q-value axis vs the entrapment
        /// FDP estimators (lower-bound / paired / combined), best-per-precursor,
        /// walked down the score ranking. The q axis is either run- or
        /// experiment-scope precursor q, at pass 1 (pre-compaction) or pass 2
        /// (final reported pool).
        /// </summary>
        public sealed class FdpView
        {
            /// <summary>Display label, e.g. "Pass 1 - experiment-wide".</summary>
            public string Label { get; set; }
            /// <summary>1 = pre-compaction, 2 = final reported pool.</summary>
            public int Pass { get; set; }
            /// <summary>"run" or "experiment".</summary>
            public string Scope { get; set; }
            /// <summary>True for the experiment-scope views that reproduce FDRBench's fdp.csv.</summary>
            public bool MatchesFdrBench { get; set; }
            public double EntrapmentRatio { get; set; }
            /// <summary>The Osprey q-value axis (run- or experiment-scope precursor q).</summary>
            public double[] Q { get; set; }
            public double[] LowerBound { get; set; }
            public double[] Combined { get; set; }
            /// <summary>FDRBench paired estimator, or null when no pair_index was supplied
            /// OR when the entrapment library is not ~1:1 (see <see cref="PairedSuppressedPartial"/>).</summary>
            public double[] Paired { get; set; }
            /// <summary>True when the paired estimator was suppressed because the entrapment
            /// library is not ~1:1 (|r - 1| exceeds <see cref="PairedRatioTolerance"/>). The
            /// paired estimator is a 1-fold method (FDRBench / Wen et al. 2025): it is only
            /// valid when every target has exactly one entrapment twin. Combined and
            /// lower-bound remain valid at any ratio.</summary>
            public bool PairedSuppressedPartial { get; set; }
            public int[] NTargetAccepted { get; set; }

            /// <summary>Entrapment accepted at each q (n_p), the count the estimators scale.</summary>
            public int[] NEntrapmentAccepted { get; set; }
            /// <summary>
            /// The entrapment count a calibrated q would produce at each threshold: FDP = q solved
            /// for n_p under the combined estimator, <c>q * (n_t + n_p) * r / (1 + r)</c>. Read
            /// <see cref="NEntrapmentAccepted"/> against it with a Poisson interval (about
            /// 2 * sqrt of the expectation), so a thin entrapment arm's noise is read as noise.
            /// </summary>
            public double[] ExpectedEntrapment { get; set; }

            // ----- the protein-placement split (null when the library has no entrapment on target proteins) -----
            /// <summary>Entrapment on real target proteins over targets, from the library.</summary>
            public double RatioOnTargetProteins { get; set; }
            /// <summary>Entrapment on entrapment proteins of its own over targets, from the library.</summary>
            public double RatioOnEntrapmentProteins { get; set; }
            /// <summary>Accepted entrapment on real target proteins at each q.</summary>
            public int[] NEntrapmentOnTargetProteins { get; set; }
            /// <summary>Accepted entrapment on its own entrapment proteins at each q.</summary>
            public int[] NEntrapmentOnEntrapmentProteins { get; set; }
            /// <summary>
            /// FDP of the whole list estimated from the entrapment on target proteins alone:
            /// <c>n_half * (1 + r) / r_half / (n_t + n_p)</c>. The other half stays in the list and
            /// in the pool this half stands for, so a random half of one entrapment set gives the
            /// whole set's <see cref="Combined"/> on average at any half size. Under a protein-aware
            /// step this half is the upper reading: its entrapment can collect protein evidence.
            /// </summary>
            public double[] CombinedOnTargetProteins { get; set; }
            /// <summary>
            /// The same estimate from the entrapment on its own proteins alone, which no
            /// protein-aware step can boost: what a standard entrapment library sees, the lower reading.
            /// </summary>
            public double[] CombinedOnEntrapmentProteins { get; set; }
            /// <summary>
            /// The coverage-weighted estimate: every accepted entrapment precursor is counted
            /// as observed, and a hit on target protein P stands for <c>(1 - d_P / n_P) / r_half</c>
            /// false targets in place of <c>1 / r_half</c>, where n_P is P's library target
            /// precursors and d_P those the same view accepts at <see cref="COVERAGE_Q"/>. A false
            /// target on P can only be one of the precursors not truly there, and d_P undercounts
            /// the ones that are, so the correction is if anything too small. Null when the
            /// library's host proteins were not recorded.
            /// </summary>
            public double[] CoverageWeighted { get; set; }
            /// <summary>The sum of the coverage weights of the accepted entrapment on target proteins at each q.</summary>
            public double[] CoverageWeightOnTargetProteins { get; set; }
            /// <summary>True when the two halves are both present, so their divergence can be read.</summary>
            public bool HasPlacementSplit { get; set; }
        }

        /// <summary>
        /// Paired decoy-win fraction vs winner score, for real (target/decoy)
        /// pairs and, when a manifest is present, entrapment (p_target/p_decoy)
        /// pairs. A fair null sits at 0.5 everywhere.
        /// </summary>
        public sealed class WinFractionData
        {
            public double[] BinCenters { get; set; }
            public double[] RealFraction { get; set; }
            public int[] RealN { get; set; }
            public double[] RealCi { get; set; }
            public double[] EntFraction { get; set; }
            public int[] EntN { get; set; }
            public double[] EntCi { get; set; }
            public double NullBandLo { get; set; }
            public double NullBandHi { get; set; }
            public double NullBandReal { get; set; }
            public double NullBandEnt { get; set; }
            public bool HasEntrapment { get; set; }
        }

        /// <summary>Per-input-file passing precursor counts at the run FDR.</summary>
        public sealed class FileSummaryRow
        {
            public string File { get; set; }
            public int Targets { get; set; }
            public int Decoys { get; set; }
            /// <summary>Entrapment (p_target) precursors passing the run FDR in this file, when a manifest is present.</summary>
            public int Entrapment { get; set; }
        }

        /// <summary>
        /// Cumulative accepted real-target precursor count vs the reported q-value
        /// threshold (the yield curve), at each precursor-q scope over one shared
        /// <see cref="Q"/> grid. The report's scope selector switches between the two
        /// curves: the experiment-wide q pooled across runs (what <c>--fdrbench</c>
        /// emits) and the per-run q. Both are entrapment-independent.
        /// </summary>
        public sealed class IdYieldData
        {
            public double[] Q { get; set; }
            /// <summary>Accepted targets vs the experiment-wide precursor q (pooled across runs).</summary>
            public int[] TargetsExperiment { get; set; }
            /// <summary>Accepted targets vs the per-run precursor q.</summary>
            public int[] TargetsRun { get; set; }
        }

        /// <summary>
        /// Cross-run detection reproducibility, read off run-to-run membership with no
        /// decoy or entrapment model. Built from the reported per-file passing
        /// precursors (identity = modified sequence + charge, in input-file order):
        /// real precursors reproduce across replicate runs, FDR-escaping false ones do
        /// not, so a runaway <see cref="CrossRunView.CumUnion"/> / collapsing
        /// <see cref="CrossRunView.CumIntersection"/> and a growing "detected in only one
        /// run" bump in <see cref="CrossRunView.RunCountHistogram"/> surface FDR trouble
        /// that the entrapment FDP needs a special library to see.
        /// </summary>
        public sealed class CrossRunDetection
        {
            /// <summary>Input-file names, in input order (the x for the per-run curves).</summary>
            public string[] RunNames { get; set; }
            /// <summary>
            /// Membership gated on the RUN-level q only -- the per-run picture. False
            /// positives are ~random per run, so they land at k=1 and inflate the union
            /// (the run-vs-global FDR gap; Collins/Rosenberger 2017).
            /// </summary>
            public CrossRunView PerRun { get; set; }
            /// <summary>
            /// Membership gated on BOTH the run-level AND experiment-wide q
            /// (max(run q, experiment q) &lt;= run FDR) -- locally AND globally credible.
            /// The experiment-wide q controls the dataset-wide multiple testing, so a
            /// single-run false positive (small run q but large experiment q) drops out
            /// entirely: the union saturates and the k=1 bump collapses relative to
            /// <see cref="PerRun"/>. That contrast is the point of the toggle.
            /// </summary>
            public CrossRunView Experiment { get; set; }
        }

        /// <summary>
        /// One reproducibility view (per-run bars, cumulative union / intersection,
        /// at-least-half floor, run-count histogram, mean/std) under a single q-gating
        /// rule. The report holds two of these -- run-level and experiment-wide -- and a
        /// tab toggle switches all the cross-run plots between them.
        /// </summary>
        public sealed class CrossRunView
        {
            /// <summary>Detected precursors passing the gate in each run (the bars).</summary>
            public int[] PerRunCount { get; set; }
            /// <summary>|union of detected precursors over runs 1..i| -- total unique seen so far (monotone up).</summary>
            public int[] CumUnion { get; set; }
            /// <summary>|intersection over runs 1..i| -- detected in every run so far (monotone down).</summary>
            public int[] CumIntersection { get; set; }
            /// <summary>Precursors detected in at least ceil(N/2) of the N runs (the reproducibility floor line).</summary>
            public int AtLeastHalf { get; set; }
            /// <summary>Index k-1 =&gt; number of precursors detected in exactly k runs (k = 1..N).</summary>
            public int[] RunCountHistogram { get; set; }
            /// <summary>Mean of <see cref="PerRunCount"/> (annotation).</summary>
            public double MeanPerRun { get; set; }
            /// <summary>Population standard deviation of <see cref="PerRunCount"/> (annotation).</summary>
            public double StdPerRun { get; set; }
            /// <summary>
            /// Companion run-count histogram for the ENTRAPMENT (p_target) precursors under
            /// the SAME gate as this view (index k-1 =&gt; entrapment precursors detected in
            /// exactly k runs), or null when no entrapment library is present. The real-target
            /// <see cref="RunCountHistogram"/> excludes entrapment; this is the parallel tally
            /// of the deliberately-false padding, overlaid as a second series. Entrapment is a
            /// KNOWN false set that does not reproduce, so it should pile at low k -- where it
            /// rises marks where the real-target histogram's mass is most likely false.
            /// </summary>
            public int[] EntrapmentRunCountHistogram { get; set; }
            /// <summary>
            /// Entrapment-measured FDP of the precursors detected in exactly k runs
            /// (index k-1), or null when no entrapment library is present. Combines the per-k
            /// real-target count (<see cref="RunCountHistogram"/>) and entrapment count
            /// (<see cref="EntrapmentRunCountHistogram"/>) through the FDRBench combined
            /// estimator at the library ratio r ((1 + 1/r) * n_p / (n_t + n_p)); NaN in an
            /// empty k-slice. On the experiment-wide view the k=1 entry is the adjudicator for
            /// the exp-q-surviving singletons: ~nominal (~run FDR) =&gt; they are real rare /
            /// donor-specific biology; well above nominal =&gt; the experiment-wide q is itself
            /// accepting too many 1-hit-wonders (a calibration failure one level up).
            /// </summary>
            public double[] EntrapmentFdpByRunCount { get; set; }
            /// <summary>
            /// |union of ENTRAPMENT precursors over runs 1..i| (index i-1), the entrapment
            /// companion to <see cref="CumUnion"/>, or null with no entrapment. The direct
            /// empirical input to <see cref="UnionFdp"/>.
            /// </summary>
            public int[] CumUnionEntrapment { get; set; }
            /// <summary>
            /// Entrapment-measured FDP of the ACCUMULATED UNION over runs 1..i (index i-1),
            /// combining <see cref="CumUnion"/> and <see cref="CumUnionEntrapment"/> through the
            /// FDRBench combined estimator at the library ratio r, or null with no entrapment.
            /// This is the direct empirical "union FDP vs number of runs" curve: false positives
            /// are ~random per run, so under the run-level gate the union accretes fresh FPs and
            /// this rises with i (Collins/Rosenberger 2017); the experiment-wide gate bounds the
            /// dataset-wide error, so its curve stays far flatter. The run-vs-experiment gap at
            /// i = N quantifies "how anti-conservative is per-run FDR at this run count".
            /// </summary>
            public double[] UnionFdp { get; set; }
            /// <summary>
            /// Index k-1 =&gt; DECOY precursors detected in exactly k runs under the SAME gate as
            /// this view, each decoy counted by its own per-run q (never its paired target's).
            /// Present on the pass-1 views, null on pass 2, where gap-fill moves targets to higher k
            /// and not decoys.
            /// </summary>
            public int[] DecoyRunCountHistogram { get; set; }
            /// <summary>
            /// Decoy-estimated FDP of the precursors detected in exactly k runs (index k-1):
            /// <see cref="DecoyRunCountHistogram"/> over the target-side count (real targets plus
            /// entrapment); NaN in a slice with no target. The entrapment-free companion of
            /// <see cref="EntrapmentFdpByRunCount"/> (#4489) - where both exist they should agree.
            /// </summary>
            public double[] DecoyFdpByRunCount { get; set; }
            /// <summary>
            /// Decoy-estimated FDP of the precursors detected in AT LEAST k runs (index k-1): the
            /// FDP of what a run-count floor of k would keep. NaN where no target is that
            /// reproducible.
            /// </summary>
            public double[] DecoyFdpAtLeastRunCount { get; set; }
        }

        /// <summary>The q at which a host protein's reported targets are counted for <see cref="FdpView.CoverageWeighted"/>.</summary>
        public const double COVERAGE_Q = 0.01;

        // A precursor reduced to the fields the diagnostics need.
        private struct Prec
        {
            public double Score;
            public double QRunPrecursor;
            public double QExpPrecursor;
            public bool IsDecoy;
            public EntrapmentClass Class;
            public uint PairIndex;
            public byte Charge;
            public bool HasPair;
            /// <summary>Entrapment placed on a real target protein (<see cref="EntrapmentPlacement"/>).</summary>
            public bool OnTargetProtein;
            /// <summary>Host protein index (<see cref="EntrapmentPlacement.HostProteinOf"/>), for the coverage weights.</summary>
            public int HostProtein;
        }

        /// <summary>
        /// Build the full model-diagnostics data model from first-pass results.
        ///
        /// <para>A TEST ORACLE, internal so nothing outside this assembly and its tests can reach
        /// it. It reduces a resident pool of every run's first-pass entries, which no
        /// production route holds any more: the report is built from the streamed
        /// <see cref="Accumulator"/>, and the tests hold that to this independent batch
        /// reduction on the same rows.</para>
        /// </summary>
        /// <param name="perFileEntries">Per-file first-pass FdrEntry lists, scored and q-valued, pre-compaction.</param>
        /// <param name="contributions">The trained model's feature contributions (may be null: a tree model has none).</param>
        /// <param name="classByBaseId">
        /// library base-id (<c>EntryId &amp; 0x7FFFFFFF</c>) -> target-side
        /// entrapment class (Target / PTarget), resolved from the library
        /// sequence exactly as FDRBench's input writer does. This is the
        /// authoritative FDRBench classification key: a precursor whose base-id
        /// is absent is "invalid" (its library sequence is not in the pairing
        /// manifest) and is excluded from the entrapment FDP, reproducing
        /// FDRBench's <c>remove_invalid_peptides</c> step. Null/empty degrades to
        /// the is_decoy-only Target/Decoy split.
        /// </param>
        /// <param name="pairByBaseId">
        /// library base-id -> peptide_pair_index from the manifest (a target and
        /// its entrapment share a value), for the paired-FDP estimator. May be null.
        /// </param>
        /// <param name="entrapmentRatio">
        /// Entrapment-to-target database ratio r (p_target count / target count
        /// from the manifest). 1.0 for a balanced library or when no manifest is
        /// present -- FDRBench's 1-fold estimators use r = 1.
        /// </param>
        /// <param name="runFdr">The configured run-level FDR (for the summary counts).</param>
        /// <param name="fdrLevel">
        /// The FDR control level the run was reported at (Precursor / Peptide / Both).
        /// Decides which run-level q gates the "passing" set (via
        /// <see cref="FdrRowExtensions.EffectiveRunQvalue{T}"/>), so the per-file and cross-run
        /// counts match what the pipeline actually reported -- not a hardcoded scope.
        /// </param>
        /// <param name="precursorMzByEntryId">
        /// Full entry id to library precursor m/z (NaN when unknown), for the co-assignment panel.
        /// Null skips that panel and leaves <see cref="CoAssignment"/> null.
        /// </param>
        /// <param name="placement">
        /// Which entrapment sits on a real target protein (the protein-aware audit), with each
        /// half's own ratio, for the FDP views' placement split. Null for no split.
        /// </param>
        internal static ModelDiagnosticsData Build(
            IReadOnlyList<KeyValuePair<string, List<FdrEntry>>> perFileEntries,
            FeatureContributions contributions,
            IReadOnlyDictionary<uint, EntrapmentClass> classByBaseId,
            IReadOnlyDictionary<uint, uint> pairByBaseId,
            double entrapmentRatio,
            double runFdr,
            FdrLevel fdrLevel,
            Func<uint, double> precursorMzByEntryId = null,
            EntrapmentPlacement placement = null)
        {
            var data = new ModelDiagnosticsData
            {
                RunFdr = runFdr,
                FdrLevel = fdrLevel.ToString(),
                FileCount = perFileEntries.Count,
                Model = new List<FeatureRow>(),
            };

            bool haveManifest = classByBaseId != null && classByBaseId.Count > 0;

            // ---- best-per-precursor reduction (max score per modseq+charge) ----
            var precs = ReduceToPrecs(perFileEntries, classByBaseId, pairByBaseId, haveManifest,
                out int nWithClass, out int nWithoutClass, null, placement);

            // Per-file passing summary at the run-level FDR (kept separate from the
            // reduction so the same reduction serves pass 1 and pass 2). Factored into
            // BuildPerFile so pass 2 reports the same table on the reported pool.
            data.PerFile = BuildPerFile(perFileEntries, classByBaseId, haveManifest, runFdr, fdrLevel);
            foreach (var p in precs)
            {
                switch (p.Class)
                {
                    case EntrapmentClass.Target: data.NTarget++; break;
                    case EntrapmentClass.Decoy: data.NDecoy++; break;
                    case EntrapmentClass.PTarget: data.NPTarget++; break;
                    case EntrapmentClass.PDecoy: data.NPDecoy++; break;
                }
            }
            data.HasEntrapment = data.NPTarget > 0;
            data.NClassifiedFromManifest = nWithClass;
            data.NUnclassified = nWithoutClass;

            // ---- model table (pass 1) ----
            ModelView.ApplyTo(ModelView.From(contributions), data);

            // ---- score histogram + decoy normal fit ----
            data.Scores = BuildScoreHistogram(precs);

            // ---- non-parametric null-alignment density ratios + flatness KPI ----
            // Divides the per-class density arrays already reduced above; no new
            // binning pass. Pass 1 only (the Density tab shows the pass-1 densities).
            data.DensityRatio = BuildDensityRatio(data.Scores, data.HasEntrapment);

            // ---- id-yield curve (accepted targets vs q, both precursor-q scopes) ----
            data.IdYield = BuildIdYield(precs);

            // ---- cross-run detection reproducibility (entrapment-free FDR QC) ----
            // From the reported per-file passing REAL-target precursors (entrapment
            // excluded, like the id-yield curve, so a run's reproducibility picture is
            // not polluted by the deliberately-non-reproducing entrapment padding).
            // Built unconditionally (no manifest needed for a plain target+decoy run).
            data.CrossRun = BuildCrossRunDetection(perFileEntries, classByBaseId, haveManifest,
                entrapmentRatio, runFdr, fdrLevel);

            // ---- single-peak multiple-ID co-assignment (issue #4522) ----
            // Pass 1 is the TRUE per-run detection picture: pre-compaction, before Stage 6 moves
            // any peak, so this measures scoring / peak assignment rather than reconciliation.
            data.CoAssignment = BuildCoAssignment(perFileEntries, classByBaseId,
                precursorMzByEntryId, runFdr, fdrLevel, 1, false);

            // ---- paired decoy-win fraction ----
            data.WinFraction = BuildWinFraction(perFileEntries, classByBaseId, haveManifest);

            // ---- entrapment FDP calibration (all q-scope views) ----
            // Pass 1 (pre-compaction, this Stage-5 pool). Pass 2 (the final
            // reported pool) is appended later by the end-of-run writer
            // (SecondPassFdrTask) via BuildPass2FdpViews over the same shared code.
            if (data.HasEntrapment)
            {
                double r = entrapmentRatio > 0 ? entrapmentRatio : 1.0;
                data.FdpViews = BuildFdpViewsFromPrecs(precs, r, 1, placement);
            }

            // ---- reproducibility frontier (first-pass, pre-compaction; entrapment-gated) ----
            // Mirror the streaming accumulator: fold every un-gated target-side row through the
            // shared FoldFrontier so the two paths byte-match.
            if (data.HasEntrapment)
            {
                double r = entrapmentRatio > 0 ? entrapmentRatio : 1.0;
                var frontier = new Dictionary<string, FrontierPrec>(StringComparer.Ordinal);
                var fileMinQ = new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (var kvp in perFileEntries)
                {
                    foreach (var e in kvp.Value)
                    {
                        if (e.IsDecoy)
                            continue;
                        bool isEntrap = haveManifest
                            && classByBaseId.TryGetValue(e.EntryId & BASE_ID_MASK, out var fcls)
                            && fcls == EntrapmentClass.PTarget;
                        FrontierRow(frontier, fileMinQ, e.ModifiedSequence + @"|" + e.Charge, isEntrap,
                            e.EffectiveRunQvalue(fdrLevel), e.EffectiveExperimentQvalue(fdrLevel));
                    }
                    FrontierFlushFile(frontier, fileMinQ);   // one increment per detected precursor = one file
                }
                data.Frontier = BuildFrontier(frontier.Values, perFileEntries.Count, r, runFdr);
            }

            return data;
        }

        /// <summary>
        /// Cards <see cref="BuildPass2"/> always builds, and the extra ones it builds only when
        /// the second pass retrained. Counts rather than derived values because the reporter
        /// needs its total up front; keep them in step with the <c>Report</c> calls, which use
        /// <c>++cardIdx</c> so only the totals are hand-maintained. A stale total shows a run
        /// stalling short of 100% or, since <see cref="ProgressReporter"/> does not clamp,
        /// printing past it.
        /// </summary>
        private const int PASS2_BASE_CARDS = 6;

        private const int PASS2_STRUCTURAL_CARDS = 3;

        /// <summary>
        /// Build the complete pass-2 (final reported pool) bundle behind the report's
        /// top-level Pass 1 / Pass 2 switch from the post-compaction, second-pass-q-valued
        /// pool - the same pool the pass-2 FDRBench TSV is written from - so the HTML pass-2
        /// cards and stock FDRBench see the identical peptides and q-values. The
        /// classification / pairing / ratio inputs come from the searched library exactly as
        /// pass 1 (see ModelDiagnosticsReport).
        ///
        /// <para>A TEST ORACLE, internal for the reason <see cref="Build"/> gives: production
        /// folds the pass-2 cards run by run through <see cref="Accumulator"/>, and the tests
        /// hold that fold to this batch build over every run's survivors.</para>
        ///
        /// The STRUCTURAL half (Model / DensityRatio / WinFraction) is built only when
        /// <paramref name="pass2Contributions"/> is non-null. Production passes null
        /// today: it required a retrained second-pass model and no surviving mode trains
        /// one (issue #4484), so those cards degrade to a "pass-2 model n/a" note. The
        /// parameter and the cards are kept because their replacement is specified -
        /// frozen pass-1 coefficients plus per-feature running sums - and because the
        /// non-null contract stays under test. The Q-DRIVEN half (FdpViews / IdYield /
        /// CrossRun / PerFile) is always built from the reported pool (FdpViews is empty
        /// when the pool carries no entrapment).
        ///
        /// <c>precursorMzByEntryId</c> maps a full entry id to its library precursor m/z (NaN when
        /// unknown) for the co-assignment panel; null skips that panel and leaves
        /// <see cref="Pass2Data.CoAssignment"/> null.
        /// </summary>
        internal static Pass2Data BuildPass2(
            IReadOnlyList<KeyValuePair<string, List<FdrEntry>>> perFileEntries,
            FeatureContributions pass2Contributions,
            IReadOnlyDictionary<uint, EntrapmentClass> classByBaseId,
            IReadOnlyDictionary<uint, uint> pairByBaseId,
            double entrapmentRatio,
            double runFdr,
            FdrLevel fdrLevel,
            Func<uint, double> precursorMzByEntryId = null,
            EntrapmentPlacement placement = null)
        {
            bool haveManifest = classByBaseId != null && classByBaseId.Count > 0;

            // Reported per CARD, not per file (#4571). This is not one loop: it is six
            // independent whole-pool builds, each of which walks every survivor observation
            // (89,068,375 at 82 files), and together they were the long half of a 71 s silence
            // between the classification's [ENTRAPMENT] line and "finalized report". A per-file
            // reporter would have to live inside each build separately; the cards are the
            // granularity that actually says WHICH one is slow, which is the question a reader
            // has when the page takes a minute to appear.
            //
            // Written as sequential locals rather than an object initializer for that reason -
            // an initializer cannot report between its members. Evaluation order is unchanged.
            var pass2 = new Pass2Data();

            // The total covers the STRUCTURAL cards too when they will run, and they are inside
            // the same reporter. Reporting only the q-driven six printed "100%" and then left
            // BuildModelPass2 and BuildWinFraction - both whole-pool walks - running silently
            // behind a completed bar, which is the gap #4571 exists to remove wearing a disguise.
            // BuildModelPass2 returns null iff contributions are null (its first statement), so
            // this flag predicts the structural half exactly; the guard below tests Model for the
            // same condition rather than trusting the two to stay in step.
            bool structural = pass2Contributions != null;
            int cards = PASS2_BASE_CARDS + (structural ? PASS2_STRUCTURAL_CARDS : 0);
            // A report writer catches and logs our exception as one line, so a card that throws
            // must not read "all cards done" before "pass-2 enrichment failed": only a body that
            // returns closes this step with 100%.
            // The heading counts CARDS because that is what the total is; labelling it with the
            // file count would invite a completion estimate from unequal-cost units.
            int cardIdx = 0;
            ProgressReporter.Run(
                CountText.Format(cards, OspreyFDRResources.ModelDiagnosticsData_BuildPass2_Building_1_second_pass_diagnostics_panel,
                    OspreyFDRResources.ModelDiagnosticsData_BuildPass2_Building__0__second_pass_diagnostics_panels),
                cards, progress =>
            {
                // Indented one level: this reporter nests inside the card reporter, and without it
                // the two percent streams print at the same column - the inner one reaching 100%
                // immediately before the outer prints its next card.
                var precs = ReduceToPrecs(perFileEntries, classByBaseId, pairByBaseId, haveManifest,
                    out _, out _, @"  ", placement);
                progress.Report(++cardIdx);

                // Q-driven half: available whenever a second pass produced reported
                // q-values (retrain OR confidence transfer). Entrapment-independent
                // except FdpViews (which is empty without an entrapment pool).
                pass2.PerFile = BuildPerFile(perFileEntries, classByBaseId, haveManifest, runFdr, fdrLevel);
                progress.Report(++cardIdx);
                pass2.IdYield = BuildIdYield(precs);
                progress.Report(++cardIdx);
                pass2.CrossRun = WithoutDecoyFdp(BuildCrossRunDetection(perFileEntries, classByBaseId, haveManifest,
                    entrapmentRatio, runFdr, fdrLevel));
                progress.Report(++cardIdx);
                // Reuses the reduction computed for the ID-yield card above rather than
                // recomputing an identical one from the same inputs.
                pass2.FdpViews = BuildPass2FdpViews(precs, entrapmentRatio, placement);
                progress.Report(++cardIdx);
                // Single-peak co-assignment on the REPORTED pool (issue #4522). Post-Stage-6, so
                // it includes co-assignment reconciliation itself introduced; the pass-1 panel is
                // the uncontaminated scoring picture and the two are meant to be read together.
                pass2.CoAssignment = BuildCoAssignment(perFileEntries, classByBaseId, precursorMzByEntryId,
                    runFdr, fdrLevel, 2, true);
                progress.Report(++cardIdx);

                // Structural half: only when contributions were supplied. Production supplies none
                // (there is no retrained second pass any more, #4484), which leaves Model,
                // DensityRatio and WinFraction null and shows the report's n/a note. Takes the
                // reduction computed above; it used to recompute a bit-identical one from the
                // same inputs.
                pass2.Model = BuildModelPass2(pass2Contributions, precs);
                if (pass2.Model != null)
                {
                    progress.Report(++cardIdx);
                    bool hasEntrapment = precs.Any(p => p.Class == EntrapmentClass.PTarget);
                    pass2.DensityRatio = BuildDensityRatio(pass2.Model.Scores, hasEntrapment);
                    progress.Report(++cardIdx);
                    pass2.WinFraction = BuildWinFraction(perFileEntries, classByBaseId, haveManifest);
                    progress.Report(++cardIdx);
                }
            }, string.Empty, ProgressReporter.IO_INTERVAL_SECONDS);
            return pass2;
        }

        // Mask clearing the decoy high bit from an EntryId to get the shared
        // target/decoy library base-id (same convention as FdrBenchInputWriter).
        private const uint BASE_ID_MASK = 0x7FFFFFFF;

        // Per-file passing precursor counts at the run-level FDR for the CONFIGURED
        // level (precursor / peptide / both) via EffectiveRunQvalue -- the value the
        // pipeline reports on, not a hardcoded peptide q. Non-decoy passing entries
        // split into real targets vs entrapment (p_target) by the library base-id
        // class, mirroring the top-line breakdown. Shared by pass 1 (Build) and pass 2
        // (BuildPass2) so both passes label their per-file table with the same rule.
        private static List<FileSummaryRow> BuildPerFile(
            IReadOnlyList<KeyValuePair<string, List<FdrEntry>>> perFileEntries,
            IReadOnlyDictionary<uint, EntrapmentClass> classByBaseId, bool haveManifest,
            double runFdr, FdrLevel fdrLevel)
        {
            var perFile = new List<FileSummaryRow>();
            foreach (var kvp in perFileEntries)
            {
                int fileTargets = 0, fileDecoys = 0, fileEntrap = 0;
                foreach (var e in kvp.Value)
                {
                    if (e.EffectiveRunQvalue(fdrLevel) > runFdr)
                        continue;
                    if (e.IsDecoy)
                    {
                        fileDecoys++;
                        continue;
                    }
                    uint baseId = e.EntryId & BASE_ID_MASK;
                    if (haveManifest && classByBaseId.TryGetValue(baseId, out var cls)
                        && cls == EntrapmentClass.PTarget)
                        fileEntrap++;
                    else
                        fileTargets++;
                }
                perFile.Add(new FileSummaryRow
                {
                    File = kvp.Key, Targets = fileTargets, Decoys = fileDecoys, Entrapment = fileEntrap,
                });
            }
            return perFile;
        }

        // Build the feature-contribution table rows (most-influential first) from a
        // trained model, carrying each feature's per-class histogram when collected.
        // Shared by pass 1 (Build) and pass 2 (BuildModelPass2).
        private static List<FeatureRow> BuildFeatureRows(FeatureContributions contributions)
        {
            var rows = new List<FeatureRow>();
            var targetHist = contributions.TargetHistograms;
            var decoyHist = contributions.DecoyHistograms;
            var analysis = contributions.TrainingAnalysis;
            var groupOf = TrainingSetView.GroupIndexByFeature(analysis);
            // A tree ensemble has no percents to rank by, so its rows stay in feature order.
            bool unranked = contributions.IsDegenerate || contributions.IsTreeEnsemble;
            foreach (var f in contributions.Features
                .OrderByDescending(f => unranked ? 0.0 : Math.Abs(f.Percent))
                .ThenBy(f => f.Index))
            {
                rows.Add(new FeatureRow
                {
                    Index = f.Index,
                    // Invariant: the report and its intermediate file read the same in every UI language.
                    Label = f.ReportLabel,
                    Coefficient = f.Coefficient,
                    Percent = f.Percent,
                    DeltaMu = f.TargetDecoyMeanGap,
                    Weighted = f.Weighted,
                    Reversed = f.IsReversedScore,
                    // Red row = the trained coefficient's sign is opposite the
                    // feature's expected direction (IsReversedScore XOR coefficient < 0):
                    // a feature behaving against expectation.
                    Unexpected = !contributions.IsDegenerate && f.IsUnexpectedDirection,
                    // Per-feature target/decoy histograms (index-keyed to the trained
                    // model; null when not collected).
                    TargetHist = targetHist != null && f.Index < targetHist.Count ? targetHist[f.Index] : null,
                    DecoyHist = decoyHist != null && f.Index < decoyHist.Count ? decoyHist[f.Index] : null,
                    FoldWeightSd = f.FoldWeightSd,
                    FoldWeightMin = f.FoldWeightMin,
                    FoldWeightMax = f.FoldWeightMax,
                    FoldSignConsistent = f.IsFoldSignConsistent,
                });
                SetTrainingStats(rows[rows.Count - 1], analysis, groupOf);
            }
            return rows;
        }

        /// <summary>A row's final-training-set values, or the not-available markers.</summary>
        private static void SetTrainingStats(FeatureRow row, TrainingSetAnalysis analysis, int[] groupOf)
        {
            var stats = analysis?.Features != null && row.Index < analysis.Features.Length
                ? analysis.Features[row.Index]
                : null;
            row.Group = groupOf != null && row.Index < groupOf.Length ? groupOf[row.Index] : -1;
            row.Auroc = stats?.Auroc ?? double.NaN;
            row.AurocFoldMin = stats?.AurocFoldMin ?? double.NaN;
            row.AurocFoldMax = stats?.AurocFoldMax ?? double.NaN;
            row.CohenD = stats?.CohenD ?? double.NaN;
            row.TprAtReferenceFpr = stats?.TprAtReferenceFpr ?? double.NaN;
            row.PermutationDrop = stats?.PermutationDrop ?? double.NaN;
            row.RocTpr = stats?.RocTpr;
            row.TrainTargetHist = stats?.TrainTargetHist;
            row.TrainDecoyHist = stats?.TrainDecoyHist;
        }

        /// <summary>
        /// Build the pass-2 model view (feature table + composite score histogram)
        /// from the second-pass Percolator model and the post-reconciliation pool.
        /// Called by the end-of-run writer (SecondPassFdrTask) whenever the second pass
        /// retrained Percolator on the reported pool -- i.e. any reconciled run --
        /// so both models can be shown side by side. Returns null when no second-pass
        /// contributions are available (single-pass run or a rehydrated resume).
        /// </summary>
        public static ModelPass BuildModelPass2(
            IReadOnlyList<KeyValuePair<string, List<FdrEntry>>> perFileEntries,
            FeatureContributions contributions,
            IReadOnlyDictionary<uint, EntrapmentClass> classByBaseId,
            IReadOnlyDictionary<uint, uint> pairByBaseId)
        {
            if (contributions == null)
                return null;
            bool haveManifest = classByBaseId != null && classByBaseId.Count > 0;
            return BuildModelPass2(contributions,
                ReduceToPrecs(perFileEntries, classByBaseId, pairByBaseId, haveManifest,
                    out _, out _));
        }

        /// <summary>
        /// The same card from an ALREADY-reduced precursor list, so a caller holding one does not
        /// pay for the reduction again. <see cref="BuildPass2"/> is that caller: it reduces once
        /// for the ID-yield card and used to re-derive a bit-identical reduction here from the
        /// same inputs - the same ~16 s / 89 M-observation walk at 82 files, O(observations), so
        /// ~32 s at 163. Sharing is safe for the reasons given on
        /// <see cref="BuildPass2FdpViews(List{Prec}, double, EntrapmentPlacement)"/>.
        /// </summary>
        private static ModelPass BuildModelPass2(FeatureContributions contributions, List<Prec> precs)
        {
            if (contributions == null)
                return null;
            return new ModelPass
            {
                Composite = contributions.Composite,
                Degenerate = contributions.IsDegenerate,
                Features = BuildFeatureRows(contributions),
                Scores = BuildScoreHistogram(precs),
                TrainingSet = TrainingSetView.From(contributions),
            };
        }

        /// <summary>
        /// Build the pass-2 FDP calibration views from the final reported
        /// (post-compaction, second-pass q-valued) pool. Called by the end-of-run
        /// writer (SecondPassFdrTask) with <c>RescoredEntries</c> -- the same pool the
        /// pass-2 FDRBench TSV is written from -- so the HTML pass-2 curve and
        /// stock FDRBench see the identical peptides and q-values. Returns an empty
        /// list when the pool carries no entrapment (nothing to calibrate against).
        /// The classification / pairing / ratio inputs come from the searched
        /// library exactly as pass 1 does (see ModelDiagnosticsReport).
        /// </summary>
        public static List<FdpView> BuildPass2FdpViews(
            IReadOnlyList<KeyValuePair<string, List<FdrEntry>>> perFileEntries,
            IReadOnlyDictionary<uint, EntrapmentClass> classByBaseId,
            IReadOnlyDictionary<uint, uint> pairByBaseId,
            double entrapmentRatio,
            EntrapmentPlacement placement = null)
        {
            bool haveManifest = classByBaseId != null && classByBaseId.Count > 0;
            return BuildPass2FdpViews(
                ReduceToPrecs(perFileEntries, classByBaseId, pairByBaseId, haveManifest,
                    out _, out _, null, placement),
                entrapmentRatio, placement);
        }

        /// <summary>
        /// The same views from an ALREADY-reduced precursor list, so a caller that has one does
        /// not pay for the reduction twice. <see cref="BuildPass2"/> is that caller: it reduces
        /// once for the ID-yield card and then built these views from a second, identical
        /// reduction of the same inputs - ~16 s duplicated at 82 files on the 2026-08-15
        /// measurement, and it is O(survivor observations), so ~32 s at 163 files.
        ///
        /// <para>Sharing the list is safe because every consumer only READS it:
        /// <see cref="BuildIdYield"/> projects into new collections, and
        /// <see cref="BuildFdpView"/> sorts the double lists it extracts rather than the input.
        /// That is the property to check when adding a card - it is the one that holds whatever
        /// <c>Prec</c> is declared as.</para>
        ///
        /// <para><c>Prec</c> being a <c>struct</c> is deliberately NOT the argument, even though
        /// value-copy semantics would stop one card writing through to another. Copy semantics do
        /// not make a stray mutation harmless, they make it silently INEFFECTIVE, which is a
        /// different defect rather than the absence of one - and this file already depends on
        /// that subtlety: <see cref="ReduceToPrecs"/> mutates a local copy and the
        /// <c>best[key] = cur</c> write-back at the end of its loop is what commits it. Remove
        /// that line as redundant - which it would be for a class - and the reduction quietly
        /// stops updating.</para>
        /// </summary>
        private static List<FdpView> BuildPass2FdpViews(List<Prec> precs, double entrapmentRatio,
            EntrapmentPlacement placement)
        {
            bool hasEntrapment = precs.Any(p => p.Class == EntrapmentClass.PTarget);
            if (!hasEntrapment)
                return new List<FdpView>();
            double r = entrapmentRatio > 0 ? entrapmentRatio : 1.0;
            return BuildFdpViewsFromPrecs(precs, r, 2, placement);
        }

        // Build the experiment- and run-scope FDP calibration views for one pass
        // from an already-reduced best-per-precursor list. The experiment-scope
        // view reproduces FDRBench (--fdrbench emits that q); the run-scope view is
        // the per-run picture FDRBench cannot show. pass = 1 (pre-compaction) or
        // 2 (final reported pool). Shared by pass 1 (Build) and pass 2
        // (BuildPass2FdpViews) so the two passes are computed identically.
        private static List<FdpView> BuildFdpViewsFromPrecs(List<Prec> precs, double r, int pass,
            EntrapmentPlacement placement)
        {
            var views = new List<FdpView>();
            var expView = BuildFdpView(precs, r, p => p.QExpPrecursor,
                string.Format(@"Pass {0} - experiment-wide", pass), pass, @"experiment", true, placement);
            if (expView != null) views.Add(expView);
            var runView = BuildFdpView(precs, r, p => p.QRunPrecursor,
                string.Format(@"Pass {0} - per-run", pass), pass, @"run", false, placement);
            if (runView != null) views.Add(runView);
            return views;
        }

        // Reduce per-file FDR entries to one best-per-precursor record each,
        // keyed by (modified sequence, charge): a precursor seen in several files
        // keeps its single best (max) score and its best (min) q at each scope,
        // matching FdrBenchInputWriter's cross-file dedup. Shared by pass 1 (Build)
        // and pass 2 (BuildPass2FdpViews). nWithClass / nWithoutClass report the
        // manifest-classification health (a large nWithoutClass on an entrapment
        // run signals a base-id key mismatch).
        private static List<Prec> ReduceToPrecs(
            IReadOnlyList<KeyValuePair<string, List<FdrEntry>>> perFileEntries,
            IReadOnlyDictionary<uint, EntrapmentClass> classByBaseId,
            IReadOnlyDictionary<uint, uint> pairByBaseId,
            bool haveManifest,
            out int nWithClass, out int nWithoutClass,
            string indent = null,
            EntrapmentPlacement placement = null)
        {
            var best = new Dictionary<string, Prec>(StringComparer.Ordinal);
            int wc = 0, woc = 0;
            // Reported from INSIDE the per-file loop, not merely around the call (#4571). This
            // walks every survivor observation - 89,068,375 at 82 files - and measured ~16 s
            // there on 2026-08-15. It is O(observations), so it is ~32 s at 163 files and worse
            // beyond: a caller-level reporter would print a heading and then go silent for the
            // whole of it, which is the gap this issue exists to remove, merely deferred to a
            // larger dataset. The reporter's throttle means a small run still costs one line.
            int reduceIdx = 0;
            ProgressReporter.Run(
                CountText.Format(perFileEntries.Count,
                    OspreyFDRResources.ModelDiagnosticsData_ReduceToPrecs_Finding_the_best_peak_of_each_precursor_in_1_file,
                    OspreyFDRResources.ModelDiagnosticsData_ReduceToPrecs_Finding_the_best_peak_of_each_precursor_across__0__files),
                perFileEntries.Count, progress =>
            {
                foreach (var kvp in perFileEntries)
                {
                    progress.Report(++reduceIdx);
                    foreach (var e in kvp.Value)
                    {
                        uint baseId = e.EntryId & BASE_ID_MASK;
                        EntrapmentClass cls = Classify(e.IsDecoy, baseId, classByBaseId, haveManifest,
                            ref wc, ref woc);
                        uint pairIdx = 0;
                        bool hasPair = pairByBaseId != null &&
                            pairByBaseId.TryGetValue(baseId, out pairIdx);
                        bool onTargetProtein = placement != null && placement.IsOnTargetProtein(baseId);
                        int hostProtein = HostProteinOf(placement, baseId);
                        string key = e.ModifiedSequence + @"|" + e.Charge;
                        if (!best.TryGetValue(key, out var cur))
                        {
                            cur = new Prec
                            {
                                Score = e.Score,
                                // Precursor-level q at both scopes -- the axes the
                                // FDR-calibration views plot. Experiment scope is what
                                // --fdrbench emits (and thus reproduces its plots); run
                                // scope is the per-run picture. Each precursor takes its
                                // BEST (min) q across observations, matching
                                // FdrBenchInputWriter's dedup, while Score stays the max
                                // (for density / the score histogram).
                                QRunPrecursor = e.RunPrecursorQvalue,
                                QExpPrecursor = e.ExperimentPrecursorQvalue,
                                IsDecoy = e.IsDecoy,
                                Class = cls,
                                PairIndex = pairIdx,
                                Charge = e.Charge,
                                HasPair = hasPair,
                                OnTargetProtein = onTargetProtein,
                                HostProtein = hostProtein,
                            };
                        }
                        else
                        {
                            if (e.Score > cur.Score)
                            {
                                cur.Score = e.Score;
                                cur.IsDecoy = e.IsDecoy;
                                cur.Class = cls;
                                cur.PairIndex = pairIdx;
                                cur.HasPair = hasPair;
                                cur.OnTargetProtein = onTargetProtein;
                                cur.HostProtein = hostProtein;
                            }
                            if (e.RunPrecursorQvalue < cur.QRunPrecursor)
                                cur.QRunPrecursor = e.RunPrecursorQvalue;
                            if (e.ExperimentPrecursorQvalue < cur.QExpPrecursor)
                                cur.QExpPrecursor = e.ExperimentPrecursorQvalue;
                        }
                        best[key] = cur;
                    }
                }
            }, indent, ProgressReporter.IO_INTERVAL_SECONDS);
            nWithClass = wc; nWithoutClass = woc;
            return best.Values.ToList();
        }

        private static EntrapmentClass Classify(bool isDecoy, uint baseId,
            IReadOnlyDictionary<uint, EntrapmentClass> classByBaseId, bool haveManifest,
            ref int nWithClass, ref int nWithoutClass)
        {
            // FDRBench classifies each row by the library sequence its base-id
            // resolves to (a decoy shares its target's base-id), then looks that
            // sequence up in the pairing manifest. classByBaseId holds
            // Target / PTarget for every base-id whose library sequence the
            // manifest classifies as target / p_target.
            if (haveManifest && classByBaseId.TryGetValue(baseId, out var cls))
            {
                nWithClass++;
                if (!isDecoy)
                    return cls;                    // Target or PTarget
                // Decoy side inherits its target's partition.
                return cls == EntrapmentClass.PTarget
                    ? EntrapmentClass.PDecoy : EntrapmentClass.Decoy;
            }
            if (!haveManifest)
                return isDecoy ? EntrapmentClass.Decoy : EntrapmentClass.Target;
            // Base-id not in the classification map. A decoy is still definitely a
            // decoy (e.g. an unpaired decoy-side entry whose target-side base-id
            // isn't present) -- classify and don't count it as unclassified.
            if (isDecoy)
                return EntrapmentClass.Decoy;
            // A non-decoy we genuinely cannot class as target vs entrapment: exclude
            // it from the entrapment FDP (Unknown) and count it, so a real coverage
            // gap surfaces. With library-derived classification this should be 0.
            nWithoutClass++;
            return EntrapmentClass.Unknown;
        }

        private static ScoreHistogram BuildScoreHistogram(List<Prec> precs)
        {
            if (precs.Count == 0)
                return new ScoreHistogram { BinEdges = new double[0] };

            // Robust range: 0.5th..99.9th percentile of all scores, matching the
            // density prototype so extreme tails don't flatten the picture.
            var all = precs.Select(p => p.Score).OrderBy(s => s).ToArray();
            double lo = Percentile(all, 0.5);
            double hi = Percentile(all, 99.9);
            if (hi <= lo)
            {
                lo = all[0];
                hi = all[all.Length - 1] + 1e-9;
            }
            const int nbins = 80;
            var edges = new double[nbins + 1];
            for (int i = 0; i <= nbins; i++)
                edges[i] = lo + (hi - lo) * i / nbins;

            var h = new ScoreHistogram
            {
                BinEdges = edges,
                Target = new int[nbins],
                Decoy = new int[nbins],
                PTarget = new int[nbins],
                PDecoy = new int[nbins],
            };
            double dSum = 0, dSum2 = 0;
            long dN = 0;
            foreach (var p in precs)
            {
                int b = BinIndex(edges, p.Score);
                if (b >= 0)
                {
                    switch (p.Class)
                    {
                        case EntrapmentClass.Target: h.Target[b]++; break;
                        case EntrapmentClass.Decoy: h.Decoy[b]++; break;
                        case EntrapmentClass.PTarget: h.PTarget[b]++; break;
                        case EntrapmentClass.PDecoy: h.PDecoy[b]++; break;
                    }
                }
                if (p.Class == EntrapmentClass.Decoy || p.Class == EntrapmentClass.PDecoy)
                {
                    dSum += p.Score;
                    dSum2 += p.Score * p.Score;
                    dN++;
                }
            }
            if (dN > 1)
            {
                double mean = dSum / dN;
                double var = Math.Max(0, dSum2 / dN - mean * mean);
                h.DecoyMean = mean;
                h.DecoyStd = Math.Sqrt(var);
                h.DecoyN = dN;
            }
            return h;
        }

        // Minimum usable bins the flatness fit needs before it will report a KPI
        // (below this the null region is too sparse to assess -> NaN "cannot assess").
        private const int MinNullRegionBins = 4;

        // The null-region fit is bounded at this quantile of the decoy (null) score
        // distribution -- its null-dominated lower portion, below the true-hit
        // "shoulder" where the target's real hits start lifting the target:decoy
        // ratio off its plateau. Calibrated on the Stellar libdecoy oracle, where
        // that plateau is flat below ~the decoy 40th percentile and rises above it;
        // fitting only the plateau is what makes a calibrated pairing read as flat.
        private const double NullRegionDecoyQuantile = 0.40;

        /// <summary>
        /// Build the non-parametric null-alignment density ratios and the
        /// left-side flatness KPI from a best-per-precursor
        /// <see cref="ScoreHistogram"/>. Each per-class count array is
        /// area-normalized to a unit-mass density, then two ratio lines are
        /// formed -- target:decoy (the diagnostic, Mike's Storey check) and, when
        /// entrapment is present, p_target:p_decoy (the matched-null reference).
        /// The flatness KPI is the weighted slope of ln(target:decoy) across the
        /// null-dominated left region: ~0 when the decoys track the false-target
        /// null, large when they mistrack -- with no parametric fit. Pure function
        /// over the histogram (shared by <see cref="Build"/> and unit-tested
        /// directly); returns null when there is no histogram to divide.
        /// </summary>
        public static DensityRatioData BuildDensityRatio(ScoreHistogram h, bool hasEntrapment)
        {
            if (h?.BinEdges == null || h.BinEdges.Length < 3)
                return null;   // need at least two bins to form a ratio line
            int nb = h.BinEdges.Length - 1;
            var centers = new double[nb];
            for (int i = 0; i < nb; i++)
                centers[i] = 0.5 * (h.BinEdges[i] + h.BinEdges[i + 1]);

            double[] td = DensityRatioSeries(h.Target, h.Decoy, nb);
            double[] pp = hasEntrapment ? DensityRatioSeries(h.PTarget, h.PDecoy, nb) : null;

            var data = new DensityRatioData
            {
                BinCenters = centers,
                TargetDecoy = td,
                PTargetPDecoy = pp,
                HasEntrapment = pp != null,
                NullRegionLo = double.NaN,
                NullRegionHi = double.NaN,
                FlatnessSlope = double.NaN,
                PlateauRatio = double.NaN,
                RefFlatnessSlope = double.NaN,
            };
            if (td == null)
                return data;   // no target/decoy mass to divide: ratio lines only

            // Null region = the null-dominated lower portion of the decoy (null)
            // distribution -- bins up to and including the NullRegionDecoyQuantile
            // bin, where true target hits are negligible (they sit at high scores).
            // Fitting only this range isolates the FLAT plateau Storey's check reads
            // and excludes the true-hit "shoulder" (the rise a target/decoy crossover
            // would let in: the crossover lands only after the target has accumulated
            // its true-hit mass, well past where the ratio departs its plateau). The
            // true-hit onset still caps it as a safety for a degenerate target~decoy
            // separation (onset fires at bin 0 -> empty region -> "cannot assess").
            int onset = TrueHitOnset(h.Target, h.Decoy, nb);
            // hi is the exclusive end of the [0, hi) fit loop below: the +1 includes
            // the decoy-quantile bin itself (still null-dominated), while the onset
            // bin (the first true-hit bin) stays excluded.
            int hi = Math.Min(onset, DecoyQuantileBin(h.Decoy, nb, NullRegionDecoyQuantile) + 1);

            var xs = new List<double>();
            var ys = new List<double>();
            var ws = new List<double>();
            for (int i = 0; i < hi; i++)
                AddFitBin(centers, td, h.Target, h.Decoy, i, xs, ys, ws);
            if (xs.Count < MinNullRegionBins)
                return data;   // insufficient null support to assess flatness

            double loScore = xs[0], hiScore = xs[xs.Count - 1];
            data.NullRegionLo = loScore;
            data.NullRegionHi = hiScore;
            data.NullRegionBins = xs.Count;
            WeightedLogFit(xs, ys, ws, loScore, hiScore, out double slope, out double meanLog);
            data.FlatnessSlope = slope;
            data.PlateauRatio = Math.Exp(meanLog);   // weighted geometric-mean ratio ~ pi0

            // Reference line's flatness over the SAME score window, for an
            // apples-to-apples "what flat looks like" baseline (both p_target and
            // p_decoy are pure null -> ~0).
            if (pp != null)
            {
                var rxs = new List<double>();
                var rys = new List<double>();
                var rws = new List<double>();
                for (int i = 0; i < nb; i++)
                {
                    if (centers[i] < loScore || centers[i] > hiScore)
                        continue;
                    AddFitBin(centers, pp, h.PTarget, h.PDecoy, i, rxs, rys, rws);
                }
                if (rxs.Count >= MinNullRegionBins)
                {
                    WeightedLogFit(rxs, rys, rws, loScore, hiScore, out double rslope, out _);
                    data.RefFlatnessSlope = rslope;
                }
            }
            return data;
        }

        // Form one density-ratio line num:den over nb bins:
        // (num_i / sum(num)) / (den_i / sum(den)). Each class is area-normalized to
        // unit mass first, so the ratio is a pure shape comparison. NaN where a bin
        // is empty on either side (a gap the plot skips and the fit excludes) --
        // never +/-Infinity, which the HTML's JS isNaN() guard would let through.
        // Null when either class has no mass at all.
        private static double[] DensityRatioSeries(int[] num, int[] den, int nb)
        {
            if (num == null || den == null)
                return null;
            long sumN = 0, sumD = 0;
            for (int i = 0; i < nb; i++) { sumN += num[i]; sumD += den[i]; }
            if (sumN == 0 || sumD == 0)
                return null;
            var r = new double[nb];
            for (int i = 0; i < nb; i++)
                r[i] = num[i] <= 0 || den[i] <= 0
                    ? double.NaN
                    : ((double)num[i] / sumN) / ((double)den[i] / sumD);
            return r;
        }

        // Accumulate one bin into a weighted-log-fit sample set when both classes
        // are populated (ratio finite and loggable). x = score center, y = ln(ratio),
        // weight = num*den/(num+den): the inverse of the log-ratio's variance
        // (~ 1/num + 1/den by the delta method), so sparse bins count for less.
        private static void AddFitBin(double[] centers, double[] ratio, int[] num, int[] den,
            int i, List<double> xs, List<double> ys, List<double> ws)
        {
            if (num[i] < 1 || den[i] < 1)
                return;
            xs.Add(centers[i]);
            ys.Add(Math.Log(ratio[i]));
            ws.Add((double)num[i] * den[i] / ((double)num[i] + den[i]));
        }

        // The true-hit onset: the first bin at which the target density rises to
        // meet or exceed the decoy density and STAYS there (this bin AND the next
        // two usable bins are all at/above) -- i.e. where real hits begin to
        // dominate the shared null. Requiring a sustained run keeps a 1-2 bin
        // statistical bump in the null-dominated left from tripping a false-early
        // onset (which would only shrink the fit window -- conservative -- but is
        // still worth guarding). Below the onset, target:decoy sits on its null
        // plateau (at pi0 < 1). Returns nb when no sustained crossover exists (a
        // degenerate target~decoy separation), leaving the decoy-quantile cap to
        // bound the fit. Densities are compared by cross-multiplication
        // (target_i/sumT >= decoy_i/sumD) to avoid recomputing sums.
        private static int TrueHitOnset(int[] target, int[] decoy, int nb)
        {
            long sumT = 0, sumD = 0;
            for (int i = 0; i < nb; i++) { sumT += target[i]; sumD += decoy[i]; }
            if (sumT == 0 || sumD == 0)
                return nb;
            for (int i = 0; i < nb; i++)
            {
                if (target[i] < 1 || decoy[i] < 1 || !AtOrAbove(target[i], decoy[i], sumT, sumD))
                    continue;
                if (SustainedAtOrAbove(target, decoy, nb, i, sumT, sumD, 2))
                    return i;
            }
            return nb;
        }

        // target_i/sumT >= decoy_i/sumD, cross-multiplied (all non-negative).
        private static bool AtOrAbove(int target, int decoy, long sumT, long sumD)
        {
            return (double)target * sumD >= (double)decoy * sumT;
        }

        // True when the next `lookahead` USABLE bins after `start` (both classes
        // populated) are all at/above the decoy density -- or fewer usable bins
        // remain before nb (a crossover close to the right edge is still real).
        // Lets TrueHitOnset require a sustained, not single-fluctuation, crossover.
        private static bool SustainedAtOrAbove(int[] target, int[] decoy, int nb,
            int start, long sumT, long sumD, int lookahead)
        {
            int seen = 0;
            for (int j = start + 1; j < nb && seen < lookahead; j++)
            {
                if (target[j] < 1 || decoy[j] < 1)
                    continue;
                if (!AtOrAbove(target[j], decoy[j], sumT, sumD))
                    return false;
                seen++;
            }
            return true;
        }

        // The bin index at the given quantile of the decoy score distribution (by
        // decoy count) -- the primary null-region upper bound (its null-dominated
        // lower portion); the true-hit onset only caps it in the degenerate case.
        // Returns nb-1 as a safe upper bound if decoys are empty.
        private static int DecoyQuantileBin(int[] decoy, int nb, double q)
        {
            long total = 0;
            for (int i = 0; i < nb; i++) total += decoy[i];
            if (total == 0)
                return nb - 1;
            long threshold = (long)Math.Ceiling(q * total);
            long cum = 0;
            for (int i = 0; i < nb; i++)
            {
                cum += decoy[i];
                if (cum >= threshold)
                    return i;
            }
            return nb - 1;
        }

        // Weighted least-squares slope of y = ln(ratio) against an x normalized to
        // [0, 1] across [loScore, hiScore], plus the weighted mean of y. The [0, 1]
        // normalization makes the slope a scale-free "e-folds of drift across the
        // null plateau" (0 = perfectly flat), comparable across runs regardless of
        // the composite score's units. meanLog exponentiates to the weighted
        // geometric-mean ratio (~ pi0). slope is NaN for a degenerate (single-x) fit.
        private static void WeightedLogFit(List<double> xs, List<double> ys, List<double> ws,
            double loScore, double hiScore, out double slope, out double meanLog)
        {
            double span = hiScore - loScore;
            double sw = 0, swx = 0, swy = 0, swxx = 0, swxy = 0;
            for (int i = 0; i < xs.Count; i++)
            {
                double x = span > 0 ? (xs[i] - loScore) / span : 0.0;
                double y = ys[i], w = ws[i];
                sw += w; swx += w * x; swy += w * y; swxx += w * x * x; swxy += w * x * y;
            }
            meanLog = sw > 0 ? swy / sw : double.NaN;
            double denom = sw * swxx - swx * swx;
            slope = Math.Abs(denom) > 1e-12 ? (sw * swxy - swx * swy) / denom : double.NaN;
        }

        private static IdYieldData BuildIdYield(List<Prec> precs)
        {
            // Cumulative accepted real-target precursors as the reported-q threshold
            // sweeps [0, 0.1], at BOTH precursor-q scopes so the report's scope
            // selector can switch between them (experiment-wide = what --fdrbench
            // emits; per-run = the per-file picture). Real targets only (entrapment
            // excluded), and a fixed grid so the JSON stays small.
            var reals = precs.Where(p => !p.IsDecoy && p.Class != EntrapmentClass.PTarget
                                          && p.Class != EntrapmentClass.PDecoy).ToList();
            var qExp = reals.Select(p => p.QExpPrecursor).OrderBy(q => q).ToArray();
            var qRun = reals.Select(p => p.QRunPrecursor).OrderBy(q => q).ToArray();
            const int steps = 100;
            var grid = new double[steps];
            var cExp = new int[steps];
            var cRun = new int[steps];
            for (int i = 0; i < steps; i++)
            {
                double thr = 0.10 * (i + 1) / steps;
                grid[i] = thr;
                cExp[i] = UpperBound(qExp, thr);
                cRun[i] = UpperBound(qRun, thr);
            }
            return new IdYieldData { Q = grid, TargetsExperiment = cExp, TargetsRun = cRun };
        }

        // Build the cross-run detection reproducibility model from the reported
        // per-file passing REAL-target precursors: for each run, the set of UNIQUE
        // real-target precursors (modified sequence + charge, deduped per file)
        // passing the run-level peptide FDR. Decoys are excluded by is_decoy (which
        // also drops p_decoys) and entrapment (p_target) is excluded via the manifest
        // classification, mirroring BuildIdYield -- so the reproducibility picture
        // reflects real detections, not the deliberately-non-reproducing entrapment
        // padding. This is the real-target counterpart of the Summary per-file Targets
        // column (that column counts passing rows; here each precursor is counted once).
        // Cumulative union / intersection are walked in input-file order; the run-count
        // histogram tallies how many runs each detected precursor appears in.
        // Entrapment-independent (no manifest needed for a plain target+decoy run).
        private static CrossRunDetection BuildCrossRunDetection(
            IReadOnlyList<KeyValuePair<string, List<FdrEntry>>> perFileEntries,
            IReadOnlyDictionary<uint, EntrapmentClass> classByBaseId, bool haveManifest,
            double entrapmentRatio, double runFdr, FdrLevel fdrLevel)
        {
            int n = perFileEntries.Count;
            var runNames = new string[n];
            // Two parallel per-run membership sets over the SAME real-target precursors:
            //   run-scoped        = run-level q passes (the per-run picture);
            //   experiment-scoped = max(run q, experiment q) passes, i.e. locally AND
            //                       globally credible -- a subset that drops single-run
            //                       false positives (small run q, large experiment q).
            // The experiment-wide q controls the dataset-wide multiple testing
            // (Collins/Rosenberger 2017), so its union saturates and its k=1 bump shrinks.
            var runSets = new List<HashSet<string>>(n);
            var expSets = new List<HashSet<string>>(n);
            // The ENTRAPMENT (p_target) precursors' own membership under the SAME two gates,
            // tallied in parallel (excluded from the real-target sets above). This is the
            // known-false reference: its run-count histogram is the second series, and per k
            // it adjudicates the real-target set's FDP -- see ComputeCrossRunView.
            var entRunSets = new List<HashSet<string>>(n);
            var entExpSets = new List<HashSet<string>>(n);
            // The DECOYS' own membership under the SAME two gates (#4489): a decoy is detected in
            // a run iff its OWN q clears the run gate there - the rule a target's run count uses.
            // Run q is winner-only per file, so a decoy only has one in a run where it won its
            // target-decoy competition, exactly as a target only has one where it won; nothing
            // beyond that competition couples the two. That symmetry is what lets the decoy
            // run-count histogram stand in for the false targets' and give a per-k FDP on any
            // dataset - see SetDecoyFdpByRunCount.
            var decRunSets = new List<HashSet<string>>(n);
            var decExpSets = new List<HashSet<string>>(n);
            bool anyEntrapment = false;
            for (int i = 0; i < n; i++)
            {
                var kvp = perFileEntries[i];
                runNames[i] = kvp.Key;
                var runSet = new HashSet<string>(StringComparer.Ordinal);
                var expSet = new HashSet<string>(StringComparer.Ordinal);
                var entRunSet = new HashSet<string>(StringComparer.Ordinal);
                var entExpSet = new HashSet<string>(StringComparer.Ordinal);
                var decRunSet = new HashSet<string>(StringComparer.Ordinal);
                var decExpSet = new HashSet<string>(StringComparer.Ordinal);
                foreach (var e in kvp.Value)
                {
                    // Gate on the CONFIGURED FDR level (the value the pipeline reports on),
                    // matching the Summary per-file loop -- not a hardcoded peptide q.
                    if (e.EffectiveRunQvalue(fdrLevel) > runFdr)
                        continue;
                    string key = e.ModifiedSequence + @"|" + e.Charge;   // same key as ReduceToPrecs
                    bool expOk = e.EffectiveExperimentQvalue(fdrLevel) <= runFdr; // max(run q, exp q) <= FDR
                    // Decoys (and p_decoys, which carry is_decoy) never enter the target or
                    // entrapment tallies; they get their own.
                    if (e.IsDecoy)
                    {
                        decRunSet.Add(key);
                        if (expOk)
                            decExpSet.Add(key);
                        continue;
                    }
                    // Entrapment (p_target) is a known false set that by design does not
                    // reproduce: route it to its own sets so it can't inflate the real-target
                    // k=1 bump, then reuse it as the FDP reference for the real set.
                    bool isEntrap = haveManifest && classByBaseId != null
                        && classByBaseId.TryGetValue(e.EntryId & BASE_ID_MASK, out var cls)
                        && cls == EntrapmentClass.PTarget;
                    if (isEntrap)
                    {
                        entRunSet.Add(key);
                        if (expOk)
                            entExpSet.Add(key);
                        anyEntrapment = true;
                    }
                    else
                    {
                        runSet.Add(key);
                        if (expOk)
                            expSet.Add(key);
                    }
                }
                runSets.Add(runSet);
                expSets.Add(expSet);
                entRunSets.Add(entRunSet);
                entExpSets.Add(entExpSet);
                decRunSets.Add(decRunSet);
                decExpSets.Add(decExpSet);
            }

            // Only overlay the entrapment adjudication when the run actually carries
            // entrapment; a plain target+decoy run leaves the entrapment fields null (the
            // template gates its second series and FDP readout on their presence).
            double r = entrapmentRatio > 0 ? entrapmentRatio : 1.0;
            return new CrossRunDetection
            {
                RunNames = runNames,
                PerRun = ComputeCrossRunView(runSets, anyEntrapment ? entRunSets : null, decRunSets, n, r),
                Experiment = ComputeCrossRunView(expSets, anyEntrapment ? entExpSets : null, decExpSets, n, r),
            };
        }

        // Reduce a list of per-run detected-precursor sets (input-file order) to one
        // reproducibility view: per-run bars, cumulative union (monotone up) and
        // intersection (monotone down, seeded by run 0), the run-count histogram
        // (index k-1 => precursors in exactly k runs), the at-least-half floor, and the
        // per-run mean/std. Shared by the run-scoped and experiment-scoped views.
        // entRunSets (the entrapment membership under the SAME gate, or null on a plain
        // target+decoy run) adds the entrapment run-count overlay and the per-k
        // entrapment-measured FDP at the library ratio r. decRunSets (the decoys' membership
        // under the same gate) adds the decoy run-count histogram and the decoy-estimated per-k FDP.
        private static CrossRunView ComputeCrossRunView(List<HashSet<string>> perRunSets,
            List<HashSet<string>> entRunSets, List<HashSet<string>> decRunSets, int n, double r)
        {
            var perRunCount = new int[n];
            var cumUnion = new int[n];
            var cumIntersection = new int[n];
            var union = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> inter = null;               // running intersection (seeded by run 0)
            for (int i = 0; i < n; i++)
            {
                var set = perRunSets[i];
                perRunCount[i] = set.Count;
                union.UnionWith(set);
                cumUnion[i] = union.Count;
                if (inter == null)
                    inter = new HashSet<string>(set, StringComparer.Ordinal);
                else
                    inter.IntersectWith(set);
                cumIntersection[i] = inter.Count;
            }

            var hist = TallyRunCountHistogram(perRunSets, n);
            int[] entHistOrNull = entRunSets == null ? null : TallyRunCountHistogram(entRunSets, n);
            int[] cumUnionEntOrNull = null;
            if (entRunSets != null)
            {
                cumUnionEntOrNull = new int[n];
                var entUnionSet = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < n; i++)
                {
                    entUnionSet.UnionWith(entRunSets[i]);
                    cumUnionEntOrNull[i] = entUnionSet.Count;
                }
            }
            return AssembleCrossRunView(perRunCount, cumUnion, cumIntersection, hist,
                entHistOrNull, cumUnionEntOrNull, TallyRunCountHistogram(decRunSets, n), n, r);
        }

        /// <summary>
        /// Streamed counterpart of the set-based <see cref="ComputeCrossRunView(List{HashSet{string}}, List{HashSet{string}}, List{HashSet{string}}, int, double)"/>:
        /// same view, from state folded one run at a time instead of from N retained per-run sets.
        ///
        /// <para>The two overloads share <see cref="AssembleCrossRunView"/>, which is every line
        /// of arithmetic in this view. They differ ONLY in how the four arrays and two histograms
        /// are produced, so the equality that has to hold is "do the streams produce the same
        /// arrays as the loop" - which is what
        /// <c>ModelDiagnosticsDataTest.TestStreamingAccumulatorMatchesBatch</c> already asserts on
        /// every build. The resident caller keeps the set-based overload deliberately: changing
        /// both would leave two implementations that can agree with each other and disagree with
        /// what they replaced.</para>
        /// </summary>
        private static CrossRunView ComputeCrossRunView(Accumulator.CrossRunStream main,
            Accumulator.CrossRunStream ent, Accumulator.CrossRunStream dec, int n, double r)
        {
            return AssembleCrossRunView(main.PerRunCount, main.CumUnion, main.CumIntersection,
                HistogramFromRunCounts(main.RunCount, n),
                ent == null ? null : HistogramFromRunCounts(ent.RunCount, n),
                ent?.CumUnion, HistogramFromRunCounts(dec.RunCount, n), n, r);
        }

        /// <summary>
        /// Everything the cross-run view computes once its per-run arrays and run-count
        /// histograms exist. Shared by the set-based and streamed producers so neither can drift
        /// in the arithmetic - only in how it arrives at the inputs.
        /// </summary>
        private static CrossRunView AssembleCrossRunView(int[] perRunCount, int[] cumUnion,
            int[] cumIntersection, int[] hist, int[] entHist, int[] cumUnionEnt, int[] decHist, int n, double r)
        {
            int half = (n + 1) / 2;                     // ceil(n/2)
            int atLeastHalf = 0;
            // Start at max(half, 1): hist is indexed k-1, so k must be >= 1. Guards the
            // degenerate n == 0 case (half == 0) from indexing hist[-1].
            for (int k = Math.Max(half, 1); k <= n; k++)
                atLeastHalf += hist[k - 1];

            double mean = 0;
            for (int i = 0; i < n; i++) mean += perRunCount[i];
            if (n > 0) mean /= n;
            double varSum = 0;
            for (int i = 0; i < n; i++) { double d = perRunCount[i] - mean; varSum += d * d; }
            double std = n > 0 ? Math.Sqrt(varSum / n) : 0;

            var view = new CrossRunView
            {
                PerRunCount = perRunCount,
                CumUnion = cumUnion,
                CumIntersection = cumIntersection,
                AtLeastHalf = atLeastHalf,
                RunCountHistogram = hist,
                MeanPerRun = mean,
                StdPerRun = std,
            };
            SetDecoyFdpByRunCount(view, hist, entHist, decHist, n);

            // Entrapment adjudication overlay: the known-false set's own run-count
            // histogram, plus the FDRBench combined FDP of each k-slice (real targets
            // n_t = hist[k], entrapment n_p = entHist[k]). The k=1 entry on the
            // experiment view answers whether the exp-q-surviving singletons are real
            // rare biology (FDP ~ nominal) or over-admitted 1-hit-wonders (FDP >> nominal).
            if (entHist != null)
            {
                var fdp = new double[n];
                for (int k = 0; k < n; k++)
                {
                    int nt = hist[k], np = entHist[k];
                    // Combined estimator (FDRBench / Wen et al. 2025), the same one the
                    // FDR-calibration tab uses: (1 + 1/r) * n_p / (n_t + n_p). NaN in an
                    // empty k-slice (no precursors detected in exactly k runs).
                    fdp[k] = nt + np > 0 ? (1.0 + 1.0 / r) * np / (nt + np) : double.NaN;
                }
                view.EntrapmentRunCountHistogram = entHist;
                view.EntrapmentFdpByRunCount = fdp;

                // Phase C: "union FDP vs number of runs". Accumulate the entrapment union
                // in input-file order (parallel to the real-target cumUnion built above) and
                // report the FDRBench combined FDP of the accumulated union at each prefix
                // i = 1..n. Under the run-level gate false positives are ~random per run, so
                // the union accretes fresh FPs and this climbs with i; the experiment-wide
                // gate bounds the dataset-wide error, so its curve stays far flatter. The
                // gap at i = n is the empirical Collins/Rosenberger run-vs-global FDR effect.
                var unionFdp = new double[n];
                for (int i = 0; i < n; i++)
                {
                    int ntU = cumUnion[i], npU = cumUnionEnt[i];
                    unionFdp[i] = ntU + npU > 0 ? (1.0 + 1.0 / r) * npU / (ntU + npU) : double.NaN;
                }
                view.CumUnionEntrapment = cumUnionEnt;
                view.UnionFdp = unionFdp;
            }

            return view;
        }

        /// <summary>
        /// The decoy-based per-k FDP (#4489): the entrapment-free counterpart of
        /// <see cref="CrossRunView.EntrapmentFdpByRunCount"/>, available on every dataset.
        ///
        /// <para>FDP(k) = N_D(k) / N_T(k), where N_D(k) is the decoy precursors detected in
        /// exactly k runs and N_T(k) every TARGET-side precursor detected in exactly k runs -
        /// the real targets plus any entrapment, because both are on the target side of the
        /// competition the decoys are drawn against. Osprey makes one decoy per target-side
        /// entry, so the target-to-decoy ratio is 1 and carries no factor. False targets do not
        /// reproduce, so they pile up at low k; decoys are null draws gated by the same per-run
        /// rule, so their k distribution follows the false targets' and the ratio estimates
        /// each slice's contamination. The cumulative form FDP(>=k) sums both counts from k up
        /// to N: the FDP of the set a run-count floor of k would keep. NaN where a slice (or
        /// tail) holds no target.</para>
        /// </summary>
        private static void SetDecoyFdpByRunCount(CrossRunView view, int[] hist, int[] entHist,
            int[] decHist, int n)
        {
            var fdp = new double[n];
            var fdpAtLeast = new double[n];
            long tailTargets = 0, tailDecoys = 0;
            for (int k = n - 1; k >= 0; k--)
            {
                int targets = hist[k] + (entHist?[k] ?? 0);
                fdp[k] = targets > 0 ? (double)decHist[k] / targets : double.NaN;
                tailTargets += targets;
                tailDecoys += decHist[k];
                fdpAtLeast[k] = tailTargets > 0 ? (double)tailDecoys / tailTargets : double.NaN;
            }
            view.DecoyRunCountHistogram = decHist;
            view.DecoyFdpByRunCount = fdp;
            view.DecoyFdpAtLeastRunCount = fdpAtLeast;
        }

        /// <summary>
        /// The pass-2 cross-run views without the decoy-based FDP. In pass 2 the symmetry the
        /// estimate rests on is broken: Stage 6 gap-fill re-scores TARGETS that passed into the
        /// runs where they were missing, and a decoy is re-scored there only alongside its
        /// target, so a passing false target climbs to higher k while a passing decoy stays where
        /// its own detections put it. The pass-2 decoy curve would read as a calibration finding
        /// when it is an artifact of gap-fill, so it is left out; the entrapment curve, which
        /// gap-fill treats like any target, stays.
        /// </summary>
        private static CrossRunDetection WithoutDecoyFdp(CrossRunDetection crossRun)
        {
            foreach (var view in new[] { crossRun.PerRun, crossRun.Experiment })
            {
                view.DecoyRunCountHistogram = null;
                view.DecoyFdpByRunCount = null;
                view.DecoyFdpAtLeastRunCount = null;
            }
            return crossRun;
        }

        // Histogram of how many runs each precursor is detected in (index k-1 => detected
        // in exactly k runs), tallied over per-run membership sets in input-file order.
        // The run-count slice of a CrossRunView, factored out so the entrapment overlay
        // reuses the identical tally.
        private static int[] TallyRunCountHistogram(List<HashSet<string>> perRunSets, int n)
        {
            var runCount = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var set in perRunSets)
            {
                foreach (var key in set)
                {
                    runCount.TryGetValue(key, out int c);
                    runCount[key] = c + 1;
                }
            }
            return HistogramFromRunCounts(runCount, n);
        }

        /// <summary>
        /// The histogram step alone, over a key -> run-count map. Factored out so the streamed
        /// producer - which maintains that map as it folds instead of building it from retained
        /// sets - bins it with the identical code rather than a copy that can drift.
        /// </summary>
        private static int[] HistogramFromRunCounts(IReadOnlyDictionary<string, int> runCount, int n)
        {
            var hist = new int[n];
            foreach (var c in runCount.Values)
            {
                if (c >= 1 && c <= n)
                    hist[c - 1]++;
            }
            return hist;
        }

        private static WinFractionData BuildWinFraction(
            IReadOnlyList<KeyValuePair<string, List<FdrEntry>>> perFileEntries,
            IReadOnlyDictionary<uint, EntrapmentClass> classByBaseId, bool haveManifest)
        {
            // base_id -> best target-side score, target-side class, best decoy-side score
            var bt = new Dictionary<uint, double[]>();      // [tScore, dScore]
            var tClass = new Dictionary<uint, EntrapmentClass>();
            foreach (var kvp in perFileEntries)
            {
                foreach (var e in kvp.Value)
                {
                    uint bid = e.EntryId & BASE_ID_MASK;
                    if (!bt.TryGetValue(bid, out var slot))
                    {
                        slot = new[] { double.NegativeInfinity, double.NegativeInfinity };
                        bt[bid] = slot;
                    }
                    if (e.IsDecoy)
                    {
                        if (e.Score > slot[1]) slot[1] = e.Score;
                    }
                    else
                    {
                        if (e.Score > slot[0])
                        {
                            slot[0] = e.Score;
                            tClass[bid] = haveManifest &&
                                          classByBaseId.TryGetValue(bid, out var c)
                                ? c : EntrapmentClass.Target;
                        }
                    }
                }
            }

            return BuildWinFractionFromReduced(bt, tClass);
        }

        // Assemble the win-fraction curves from the reduced per-base_id best
        // target/decoy scores (<paramref name="bt"/> = base_id -> [tScore, dScore]) and
        // target-side class (<paramref name="tClass"/>). Shared by the batch
        // <see cref="BuildWinFraction"/> and the streaming --model-diagnostics
        // accumulator, which build the identical (bt, tClass) reduction from
        // perFileEntries vs streamed projection rows respectively (both a max over
        // scores, so the two reductions agree regardless of visitation order).
        private static WinFractionData BuildWinFractionFromReduced(
            Dictionary<uint, double[]> bt, Dictionary<uint, EntrapmentClass> tClass)
        {
            var realWin = new List<KeyValuePair<double, bool>>();   // (winnerScore, decoyWon)
            var entWin = new List<KeyValuePair<double, bool>>();
            foreach (var pair in bt)
            {
                var slot = pair.Value;
                if (double.IsNegativeInfinity(slot[0]) || double.IsNegativeInfinity(slot[1]))
                    continue; // need both sides
                double winner = Math.Max(slot[0], slot[1]);
                bool decoyWon = slot[1] >= slot[0];
                EntrapmentClass c = tClass.TryGetValue(pair.Key, out var cc) ? cc : EntrapmentClass.Target;
                if (c == EntrapmentClass.PTarget)
                    entWin.Add(new KeyValuePair<double, bool>(winner, decoyWon));
                else if (c == EntrapmentClass.Target)
                    realWin.Add(new KeyValuePair<double, bool>(winner, decoyWon));
            }

            // Shared score bins over the pooled winner scores.
            var wf = new WinFractionData { HasEntrapment = entWin.Count > 0 };
            var pooled = realWin.Concat(entWin).Select(p => p.Key).OrderBy(s => s).ToArray();
            if (pooled.Length == 0)
                return wf;
            double lo = Percentile(pooled, 1.0);
            double hi = Percentile(pooled, 99.0);
            if (hi <= lo) { lo = pooled[0]; hi = pooled[pooled.Length - 1] + 1e-9; }
            const int nbins = 24;
            var edges = new double[nbins + 1];
            for (int i = 0; i <= nbins; i++)
                edges[i] = lo + (hi - lo) * i / nbins;

            Curve(realWin, edges, out var rCenters, out var rFrac, out var rN, out var rCi);
            Curve(entWin, edges, out _, out var eFrac, out var eN, out var eCi);
            wf.BinCenters = rCenters;
            wf.RealFraction = rFrac; wf.RealN = rN; wf.RealCi = rCi;
            wf.EntFraction = eFrac; wf.EntN = eN; wf.EntCi = eCi;

            // Null band summary over the low half of the score range.
            wf.NullBandLo = lo;
            wf.NullBandHi = lo + (hi - lo) * 0.35;
            wf.NullBandReal = BandFraction(realWin, wf.NullBandLo, wf.NullBandHi);
            wf.NullBandEnt = BandFraction(entWin, wf.NullBandLo, wf.NullBandHi);
            return wf;
        }

        private static void Curve(List<KeyValuePair<double, bool>> data, double[] edges,
            out double[] centers, out double[] frac, out int[] n, out double[] ci)
        {
            int nb = edges.Length - 1;
            var c = new double[nb];
            var fr = new double[nb];
            var nn = new int[nb];
            var cc = new double[nb];
            var win = new int[nb];
            var tot = new int[nb];
            foreach (var d in data)
            {
                int b = BinIndex(edges, d.Key);
                if (b < 0) continue;
                tot[b]++;
                if (d.Value) win[b]++;
            }
            for (int b = 0; b < nb; b++)
            {
                c[b] = 0.5 * (edges[b] + edges[b + 1]);
                nn[b] = tot[b];
                if (tot[b] > 0)
                {
                    double pf = (double)win[b] / tot[b];
                    fr[b] = pf;
                    cc[b] = 1.96 * Math.Sqrt(pf * (1 - pf) / tot[b]);
                }
                else
                {
                    fr[b] = double.NaN;
                    cc[b] = 0;
                }
            }
            centers = c; frac = fr; n = nn; ci = cc;
        }

        private static double BandFraction(List<KeyValuePair<double, bool>> data, double lo, double hi)
        {
            int win = 0, tot = 0;
            foreach (var d in data)
            {
                if (d.Key >= lo && d.Key <= hi)
                {
                    tot++;
                    if (d.Value) win++;
                }
            }
            return tot > 0 ? (double)win / tot : double.NaN;
        }

        // The paired estimator (FDRBench / Wen et al. 2025) is a strictly 1-fold
        // method: it is only valid when every target carries exactly one entrapment
        // twin (r = 1). Beyond this tolerance the paired curve is suppressed; combined
        // and lower-bound carry the r term and stay valid at any ratio (e.g. a routine
        // 10% entrapment overlay, r = 0.1).
        private const double PairedRatioTolerance = 0.05;

        // Build one calibration view: entrapment FDP estimators vs the selected
        // Osprey q-value axis, best-per-precursor, walked down the score ranking.
        // Reproduces FDRBench's fdp.csv when qSel is the experiment-precursor q
        // (which is what --fdrbench emits and FDRBench merely passes through), and
        // gives the per-run picture when qSel is the run-precursor q. r =
        // entrapment DB size / target DB size, from the manifest.
        private static FdpView BuildFdpView(List<Prec> precs, double r,
            Func<Prec, double> qSel, string label, int pass, string scope, bool matchesFdrBench,
            EntrapmentPlacement placement)
        {
            // FDRBench thresholds each class by ITS OWN q-value: at q <= t,
            // n_t = targets with q <= t and n_p = entrapment with q <= t. So sort
            // each class by q and sweep t up through the target q-values. (Ranking
            // by score and tallying entrapment interspersed undercounts entrapment
            // whose own q clears the threshold at a lower score -- verified against
            // fdrbench: q-threshold counting reproduces fdp.csv, score-ranking does
            // not.)
            //
            // Paired estimator (FDRBench FDPCalcKFold, k = 1):
            //   paired = (n_p + vt) / (n_t + n_p),  vt = n_p_s_t + 2 * n_p_t_s
            //   n_p_s_t = entrapment accepted, its paired target NOT accepted (or absent)
            //   n_p_t_s = entrapment accepted, paired target accepted, entrapment
            //             ranked at or above that target
            // where "ranked at or above" means the entrapment sorts first under the
            // (q asc, then score desc) order FDRBench ranks on:
            //   rankAbove = q_e < q_t  ||  (q_e == q_t && score_e >= score_t)
            // The target of a pair is matched by (pair_index, charge) -- the same
            // (paired-target-sequence, charge) key FDRBench pairs on. Each paired
            // entrapment that ranks above its target contributes +1 to vt once
            // t >= q_e (target not yet accepted -> n_p_s_t) and a further +1 once
            // t >= q_t (target accepted -> n_p_t_s, total 2); an entrapment ranked
            // below its accepted target contributes 0. This lets a single ascending
            // sweep accumulate vt from two event streams (eventsA at q_e, eventsB
            // at q_t).
            var pairTarget = new Dictionary<long, double[]>();   // (pairIndex,charge) -> [qTgt, scoreTgt]
            foreach (var p in precs)
            {
                if (p.IsDecoy || p.Class != EntrapmentClass.Target || !p.HasPair)
                    continue;
                long key = PairKey(p.PairIndex, p.Charge);
                double q = qSel(p);
                if (!pairTarget.TryGetValue(key, out var slot)
                    || q < slot[0] || (q == slot[0] && p.Score > slot[1]))
                {
                    pairTarget[key] = new[] { q, p.Score };
                }
            }

            var targetQ = new List<double>();
            var entrapQ = new List<double>();     // all entrapment q (for n_p)
            var entrapOnTargetQ = new List<double>();   // the entrapment on real target proteins
            var entrapOnTargetHost = new List<KeyValuePair<double, int>>();   // the same, as (q, host protein)
            var eventsA = new List<double>();     // +1 at q_e  (entrapment accepted, ranks above target)
            var eventsB = new List<double>();     // +1 at q_t  (paired target then also accepted)
            bool split = placement != null && placement.HasEntrapmentOnTargetProteins;
            // Targets each host protein has accepted at COVERAGE_Q on this view's q axis (d_P).
            int[] acceptedByProtein = split && placement.HasHostProteins
                ? new int[placement.TargetPrecursorsByProtein.Length]
                : null;
            foreach (var p in precs)
            {
                if (p.IsDecoy)
                    continue;
                if (p.Class == EntrapmentClass.Target)
                {
                    double qt = qSel(p);
                    targetQ.Add(qt);
                    if (acceptedByProtein != null && qt <= COVERAGE_Q && p.HostProtein >= 0 &&
                        p.HostProtein < acceptedByProtein.Length)
                    {
                        acceptedByProtein[p.HostProtein]++;
                    }
                }
                else if (p.Class == EntrapmentClass.PTarget)
                {
                    double qe = qSel(p);
                    entrapQ.Add(qe);
                    if (split && p.OnTargetProtein)
                    {
                        entrapOnTargetQ.Add(qe);
                        entrapOnTargetHost.Add(new KeyValuePair<double, int>(qe, p.HostProtein));
                    }
                    if (!p.HasPair)
                        continue;
                    double[] tgt;
                    bool haveTgt = pairTarget.TryGetValue(PairKey(p.PairIndex, p.Charge), out tgt);
                    // rankAbove: entrapment sorts at or before its target. An absent
                    // target (never observed) is always "below" -> rankAbove holds.
                    bool rankAbove = !haveTgt || qe < tgt[0] || (qe == tgt[0] && p.Score >= tgt[1]);
                    if (rankAbove)
                    {
                        eventsA.Add(qe);
                        if (haveTgt)
                            eventsB.Add(tgt[0]);
                    }
                }
            }
            if (targetQ.Count == 0)
                return null;
            bool anyPair = eventsA.Count > 0;
            // These are ascending sorts of primitive q-value doubles that are swept with
            // <= below: the value is the entire sort key, so ties are bit-identical and
            // their order cannot change any count. Stability is irrelevant here (and this
            // is C#-only diagnostics, off the cross-impl parity path).
            targetQ.Sort(); // Array.Sort OK: primitive q doubles, value is whole key, tie order immaterial to the <= sweep
            entrapQ.Sort(); // Array.Sort OK: primitive q doubles, value is whole key, tie order immaterial to the <= sweep
            entrapOnTargetQ.Sort(); // Array.Sort OK: primitive q doubles, value is whole key, tie order immaterial to the <= sweep
            eventsA.Sort(); // Array.Sort OK: primitive q doubles, value is whole key, tie order immaterial to the <= sweep
            eventsB.Sort(); // Array.Sort OK: primitive q doubles, value is whole key, tie order immaterial to the <= sweep

            var qs = new List<double>();
            var lb = new List<double>();
            var comb = new List<double>();
            var paired = new List<double>();
            var ntAcc = new List<int>();
            var neAcc = new List<int>();
            var expected = new List<double>();
            var neOnTarget = new List<int>();
            var neOnOwn = new List<int>();
            var combOnTarget = new List<double>();
            var combOnOwn = new List<double>();
            // Each half is scaled by its own entrapment-to-target ratio: the half on target
            // proteins is r_t of the targets, the half on its own proteins r_e, and the plain
            // combined estimate at r = r_t + r_e is their pooled value.
            double rOnTarget = split ? placement.RatioOnTargetProteins : 0;
            double rOnOwn = split ? placement.RatioOnEntrapmentProteins : 0;
            double[] coverageWeights = acceptedByProtein != null && rOnTarget > 0
                ? CoverageWeights(entrapOnTargetHost, acceptedByProtein, placement.TargetPrecursorsByProtein)
                : null;
            var weighted = new List<double>();
            var weightSums = new List<double>();
            double weightSum = 0;

            int ei = 0, ai = 0, bi = 0, nE = 0, oi = 0, nEOnTarget = 0;
            for (int i = 0; i < targetQ.Count; i++)
            {
                double t = targetQ[i];
                while (ei < entrapQ.Count && entrapQ[ei] <= t) { nE++; ei++; }
                while (oi < entrapOnTargetQ.Count && entrapOnTargetQ[oi] <= t)
                {
                    if (coverageWeights != null)
                        weightSum += coverageWeights[oi];
                    nEOnTarget++;
                    oi++;
                }
                while (ai < eventsA.Count && eventsA[ai] <= t) ai++;
                while (bi < eventsB.Count && eventsB[bi] <= t) bi++;
                int nT = i + 1;
                int vt = ai + bi;   // n_p_s_t + 2 * n_p_t_s
                // FDRBench 1-fold estimators, verified against fdrbench fdp.csv:
                //   combined    = (1 + 1/r) * n_p / (n_t + n_p)
                //   lower_bound = n_p / (r * (n_t + n_p))
                //   paired      = (n_p + vt) / (n_t + n_p)
                double denom = nT + nE;
                qs.Add(t);
                lb.Add(nE / (r * denom));
                comb.Add((1.0 + 1.0 / r) * nE / denom);
                paired.Add((nE + vt) / denom);
                ntAcc.Add(nT);
                neAcc.Add(nE);
                // The combined estimator at FDP = t, solved for n_p: what a calibrated q would
                // have let through at this threshold.
                expected.Add(t * denom * r / (1.0 + r));
                if (split)
                {
                    int nEOnOwn = nE - nEOnTarget;
                    neOnTarget.Add(nEOnTarget);
                    neOnOwn.Add(nEOnOwn);
                    // Each half read against the whole list: a hit in a half of library size
                    // n_s stands for (N_T + N_E - n_s) / n_s unseen false ones, the other half
                    // included, so n_half * (1 + (1 + r - r_half) / r_half) = n_half * (1 + r) / r_half.
                    // Leaving the other half out of the list instead reads low by an amount that
                    // depends on the half's size.
                    combOnTarget.Add(rOnTarget > 0 ? nEOnTarget * (1.0 + r) / rOnTarget / denom : double.NaN);
                    combOnOwn.Add(rOnOwn > 0 ? nEOnOwn * (1.0 + r) / rOnOwn / denom : double.NaN);
                    if (coverageWeights != null)
                    {
                        weighted.Add((nE + weightSum / rOnTarget) / denom);
                        weightSums.Add(weightSum);
                    }
                }
            }

            // q-aware thinning: keep the [0, 2%] calibration zoom window dense
            // (so the plotted curve and the 1%-q metrics stay faithful to the
            // per-precursor FDRBench values) and subsample only the long tail.
            var idx = ThinFdpIndices(qs);
            // The paired estimator is 1-fold only; suppress it for partial (r != 1)
            // entrapment libraries so a nonsensical paired curve is never shown. The
            // template surfaces PairedSuppressedPartial as a note.
            bool pairedOk = anyPair && Math.Abs(r - 1.0) <= PairedRatioTolerance;
            return new FdpView
            {
                Label = label,
                Pass = pass,
                Scope = scope,
                MatchesFdrBench = matchesFdrBench,
                EntrapmentRatio = r,
                Q = Pick(qs, idx),
                LowerBound = Pick(lb, idx),
                Combined = Pick(comb, idx),
                Paired = pairedOk ? Pick(paired, idx) : null,
                PairedSuppressedPartial = anyPair && !pairedOk,
                NTargetAccepted = Pick(ntAcc, idx),
                NEntrapmentAccepted = Pick(neAcc, idx),
                ExpectedEntrapment = Pick(expected, idx),
                HasPlacementSplit = split,
                RatioOnTargetProteins = rOnTarget,
                RatioOnEntrapmentProteins = rOnOwn,
                NEntrapmentOnTargetProteins = split ? Pick(neOnTarget, idx) : null,
                NEntrapmentOnEntrapmentProteins = split ? Pick(neOnOwn, idx) : null,
                CombinedOnTargetProteins = split ? Pick(combOnTarget, idx) : null,
                CombinedOnEntrapmentProteins = split ? Pick(combOnOwn, idx) : null,
                CoverageWeighted = coverageWeights != null ? Pick(weighted, idx) : null,
                CoverageWeightOnTargetProteins = coverageWeights != null ? Pick(weightSums, idx) : null,
            };
        }

        /// <summary>
        /// The coverage weight <c>1 - d_P / n_P</c> of each entrapment precursor on a target
        /// protein, in ascending q order (the order the threshold sweep takes them in).
        /// <paramref name="hits"/> is sorted in place. A hit whose host is unknown, or has no
        /// library targets, keeps the full weight of 1.
        /// </summary>
        private static double[] CoverageWeights(List<KeyValuePair<double, int>> hits, int[] acceptedByProtein,
            int[] targetsByProtein)
        {
            // Sorted by q and then by host, so equal q values are taken in one fixed order and
            // the running weight sum is the same on every run.
            hits.Sort(CompareByQThenHost); // Array.Sort OK: the comparison covers the whole element, so tied elements are identical
            var weights = new double[hits.Count];
            for (int i = 0; i < weights.Length; i++)
            {
                int host = hits[i].Value;
                int n = host >= 0 && host < targetsByProtein.Length ? targetsByProtein[host] : 0;
                weights[i] = n > 0 ? 1.0 - (double)Math.Min(acceptedByProtein[host], n) / n : 1.0;
            }
            return weights;
        }

        private static int CompareByQThenHost(KeyValuePair<double, int> a, KeyValuePair<double, int> b)
        {
            int byQ = a.Key.CompareTo(b.Key);
            return byQ != 0 ? byQ : a.Value.CompareTo(b.Value);
        }

        private static int HostProteinOf(EntrapmentPlacement placement, uint baseId)
        {
            return placement != null ? placement.HostProteinOf(baseId) : EntrapmentPlacement.NO_HOST_PROTEIN;
        }

        // Pack an entrapment pair index (target and its p_target share it) with a
        // charge into a single key, so an entrapment precursor pairs only with a
        // target of the SAME charge -- FDRBench's (paired-target-sequence, charge)
        // pairing key. Charge fits in a byte, so shift the pair index up 8 bits.
        private static long PairKey(uint pairIndex, byte charge)
        {
            return ((long)pairIndex << 8) | charge;
        }

        // ----- small numeric helpers -----

        private static int BinIndex(double[] edges, double x)
        {
            if (edges.Length < 2 || x < edges[0] || x > edges[edges.Length - 1])
                return -1;
            int lo = 0, hi = edges.Length - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (x >= edges[mid]) lo = mid; else hi = mid;
            }
            return lo;
        }

        private static double Percentile(double[] sortedAsc, double pct)
        {
            if (sortedAsc.Length == 0) return 0;
            double rank = pct / 100.0 * (sortedAsc.Length - 1);
            int lo = (int)Math.Floor(rank);
            int hi = (int)Math.Ceiling(rank);
            if (lo == hi) return sortedAsc[lo];
            double frac = rank - lo;
            return sortedAsc[lo] * (1 - frac) + sortedAsc[hi] * frac;
        }

        private static int UpperBound(double[] sortedAsc, double value)
        {
            int lo = 0, hi = sortedAsc.Length;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (sortedAsc[mid] <= value) lo = mid + 1; else hi = mid;
            }
            return lo;
        }

        // Select a subset of a series by explicit index list (companion to
        // ThinFdpIndices, which chooses the indices once so every FDP series is
        // thinned to the same points).
        private static double[] Pick(List<double> xs, int[] idx)
        {
            var r = new double[idx.Length];
            for (int i = 0; i < idx.Length; i++) r[i] = xs[idx[i]];
            return r;
        }

        private static int[] Pick(List<int> xs, int[] idx)
        {
            var r = new int[idx.Length];
            for (int i = 0; i < idx.Length; i++) r[i] = xs[idx[i]];
            return r;
        }

        // Choose which points of an ascending-q FDP curve to keep for a compact,
        // faithful JSON. The [0, 2%] calibration zoom window is kept dense (up to
        // ~350 points) so the plotted curve and the 1%-q metrics match the
        // per-precursor FDRBench values; the long tail out to the max q is
        // subsampled (~120 points) for the full-extent panel. Indices are chosen
        // from the q values so every series (q / lower / combined / paired / n_t)
        // is thinned identically.
        private static int[] ThinFdpIndices(List<double> qs)
        {
            int n = qs.Count;
            if (n == 0) return new int[0];
            const double zoomMax = 0.02;
            const int lowCap = 350, highCap = 120;
            int split = 0;
            while (split < n && qs[split] <= zoomMax) split++;
            var keep = new SortedSet<int>();
            AddUniform(keep, 0, split, lowCap);   // dense across the zoom window
            AddUniform(keep, split, n, highCap);  // sparse across the tail
            keep.Add(n - 1);                       // always the final point
            var arr = new int[keep.Count];
            keep.CopyTo(arr);
            return arr;
        }

        // Add up to cap indices spread uniformly across [lo, hi).
        private static void AddUniform(SortedSet<int> keep, int lo, int hi, int cap)
        {
            int count = hi - lo;
            if (count <= 0) return;
            if (count <= cap)
            {
                for (int i = lo; i < hi; i++) keep.Add(i);
                return;
            }
            for (int k = 0; k < cap; k++)
                keep.Add(lo + (int)((long)k * (count - 1) / (cap - 1)));
        }
    }
}
