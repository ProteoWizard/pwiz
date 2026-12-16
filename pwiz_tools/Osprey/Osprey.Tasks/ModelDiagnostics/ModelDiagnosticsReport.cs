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
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using pwiz.Common.Pipeline;
using pwiz.Common.SystemUtil;
using pwiz.Osprey.Chromatography;
using pwiz.Osprey.Core;
using pwiz.Osprey.FDR;
using pwiz.Osprey.FDR.ModelDiagnostics;
using pwiz.Osprey.IO;

namespace pwiz.Osprey.Tasks.ModelDiagnostics
{
    /// <summary>
    /// Orchestrates the <c>--model-diagnostics</c> HTML report: loads the
    /// optional pairing manifest, builds the pure
    /// <see cref="ModelDiagnosticsData"/> model from first-pass results, renders
    /// the self-contained HTML page, and writes it beside the run's output. A
    /// user-facing deliverable that lives off the default output path -- any
    /// failure is logged and swallowed so it can never abort a real run.
    /// </summary>
    public static class ModelDiagnosticsReport
    {
        public const string EXT_HTML = @".model-diagnostics.html";

        /// <summary>
        /// The pass-1 <see cref="ModelDiagnosticsData"/>, written by FirstPassFdrTask when its
        /// score pass ends. An experiment-wide PRODUCT in the doc-00 sense: committed through
        /// <see cref="SimpleFileSaver"/> so presence proves completeness (P8), written once and never
        /// revisited (P11), and stamped with FirstPassFDR's own validity key (P9).
        ///
        /// <para>It used to be a hand-off that SecondPassFdrTask DELETED once consumed, which is
        /// the single line that made a finished run un-re-renderable: nothing was left to render
        /// from, so <c>--task ModelDiagnostics</c> had to re-run the pipeline to rebuild what it
        /// had just discarded. It is now retained, which is most of what makes that task a pure
        /// render.</para>
        ///
        /// <para>A JSON round-trip (Newtonsoft, camelCase, NaN/Infinity as literals) so it
        /// reloads into the same object graph the HTML embeds.</para>
        /// </summary>
        public const string EXT_PASS1 = @"." + FdrScoresSidecar.LABEL_FIRST_PASS + @".model-diagnostics.json";

        /// <summary>
        /// The pass-2 (final reported pool) bundle alone - <see cref="ModelDiagnosticsData.Pass2"/>
        /// and nothing else - written by SecondPassFdrTask when pass 2 ends. A separate file
        /// rather than a revisit of <see cref="EXT_PASS1"/>, which is P12 for this
        /// feature: a column lives in the file written by the phase that computes it, and the
        /// pass-2 views are computed by pass 2. Absence therefore means "pass 2 has not run",
        /// never "pass 2 had nothing to say" (P13).
        /// </summary>
        public const string EXT_PASS2 = @"." + FdrScoresSidecar.LABEL_SECOND_PASS + @".model-diagnostics.json";

        /// <summary>
        /// The protein-group entrapment view (<see cref="ModelDiagnosticsData.ProteinEntrapmentView"/>)
        /// the second pass stores beside its products, with or without <c>--model-diagnostics</c>:
        /// the one input of the pass-2 report that comes from the protein FDR result, which no
        /// other stored artifact gives back, so a report asked for later folds the same product.
        /// Absent when the library has no entrapment proteins.
        /// </summary>
        public const string EXT_PROTEIN_ENTRAPMENT = @"." + FdrScoresSidecar.LABEL_SECOND_PASS + @".protein-entrapment.json";

        /// <summary>Logged when no first-pass model views are available, so the Model tab has
        /// nothing to show: a run's own first-pass model file is missing, belongs to another
        /// analysis, or was written before it carried the model's summary
        /// (<see cref="RunModelSummary"/>).</summary>
        internal const string MODEL_NOT_RETRAINED_NOTE =
            "The first-pass models' feature report is not available: a run's first-pass model file " +
            "is missing, from another analysis, or was written before it carried the model's summary, " +
            "so the Model tab has no feature table or per-feature distributions. Scoring the runs " +
            "again rebuilds them.";

        /// <summary>Logged for a gradient-boosted-tree first pass: the model was trained, but a tree
        /// ensemble has no coefficients for the contribution table to decompose.</summary>
        internal const string TREE_MODEL_NOTE =
            "The first-pass model is gradient-boosted trees, which have no coefficients to " +
            "decompose, so the Model tab has no contribution table. It shows the per-feature " +
            "target and decoy distributions.";

        private static readonly JsonSerializerSettings SidecarSettings = new JsonSerializerSettings
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver(),
            NullValueHandling = NullValueHandling.Include,
            Formatting = Formatting.None,
            // Symbol writes NaN / Infinity as bare literals that the reader parses
            // back to double (empty win-fraction bins are NaN); a round-trip the
            // HTML's String float handling would not survive.
            FloatFormatHandling = FloatFormatHandling.Symbol,
            FloatParseHandling = FloatParseHandling.Double,
        };

        /// <summary>
        /// Build and write the pass-1 report from the streamed
        /// <see cref="ModelDiagnosticsData.Accumulator"/> (fed per-row by the first-pass score
        /// sink or the streaming rehydrate) instead of the resident pre-compaction pool that
        /// OOM'd an 82-file run at FirstPassFDR. The accumulator already holds the entrapment classification
        /// (built by <see cref="BuildClassificationFromLibrary"/> when it was constructed, and
        /// logged once there), so this only assembles the data model, attaches the CAL view + run
        /// metadata, renders the HTML, and stashes the pass-1 data sidecar for SecondPassFdrTask's
        /// pass-2 enrichment. Byte-identical to the batch <c>ModelDiagnosticsData.Build</c>
        /// test oracle on the same input: the accumulator's streamed reductions reproduce the
        /// resident reductions (they are order-independent). Any failure is logged and swallowed; a diagnostics artifact never
        /// aborts a real run.
        ///
        /// <c>coAssignment</c> is the pass-1 peak co-assignment panel (issue #4522), built by
        /// <see cref="PeakCoAssignmentSource"/> off the per-file FDR sidecars rather than the
        /// streamed fold, which carries no apex RT. Null leaves the panel out.
        /// </summary>
        public static void WriteFromAccumulator(
            ModelDiagnosticsData.Accumulator accumulator,
            ModelDiagnosticsData.ModelView modelView,
            ModelDiagnosticsData.CalibrationData cal,
            OspreyConfig config,
            IOspreyLog log,
            ModelDiagnosticsData.CoAssignmentData coAssignment = null,
            string validityKey = null)
        {
            try
            {
                var data = accumulator.BuildFromModelView(modelView);
                data.CoAssignment = coAssignment;
                // The CAL view: per-file calibration diagnostics captured at Stage 3 (null when
                // none were captured -- a resumed run, or no files calibrated). Serialized into the
                // pass-1 data sidecar below so it round-trips into the object graph
                // WritePass2AndFinalizeFromAccumulator reloads and survives to the final page.
                data.Cal = cal;
                LogModelTabNote(modelView, log);
                data.GeneratedUtc = DateTime.UtcNow.ToString(
                    @"yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);
                data.OspreyVersion = OspreyVersion.DisplayVersion;
                data.OutputName = OutputStem(config);

                // The pass-1 product first, then the page: the page is a view of it, so an
                // interruption between the two leaves the artifact that can rebuild the view
                // rather than a view with nothing behind it.
                WritePass1Sidecar(data, config, validityKey, log.LogInfo);
                string outPath = RenderAndWrite(data, config, ProductStamp(FirstPassTaskName, validityKey));

                log.LogInfo(LogTag.MODEL_DIAGNOSTICS, string.Format(OspreyTasksResources.ModelDiagnosticsReport_WriteFromAccumulator_Wrote_the_model_diagnostics_report___0_, outPath));
            }
            catch (Exception ex)
            {
                // Never let a diagnostics-only artifact take down a real run.
                log.LogInfo(LogTag.MODEL_DIAGNOSTICS, string.Format(OspreyTasksResources.ModelDiagnosticsReport_WriteFromAccumulator_The_model_diagnostics_report_could_not_be_written___0_, ex.Message));
            }
        }

        /// <summary>
        /// What the report says about its Model tab, or null when the tab is complete (a linear
        /// model, or the runs' own models with their summaries). A null
        /// <paramref name="modelView"/> means no model views are available; a tree
        /// ensemble's were and it has no contribution table. Kept apart because the first note
        /// tells the operator to score the runs again, which for a fresh gbdt run
        /// would be both false and a wasted re-run.
        /// </summary>
        internal static string ModelTabNote(ModelDiagnosticsData.ModelView modelView)
        {
            if (modelView == null)
                return MODEL_NOT_RETRAINED_NOTE;
            if (modelView.ModelRuns != null)
                return null;
            return modelView.ModelIsTreeEnsemble ? TREE_MODEL_NOTE : null;
        }

        /// <summary>Log <see cref="ModelTabNote"/> when there is one, rather than silently emitting a
        /// Model tab that is blank or half-empty.</summary>
        private static void LogModelTabNote(ModelDiagnosticsData.ModelView modelView, IOspreyLog log)
        {
            string note = ModelTabNote(modelView);
            if (note != null)
                log.LogInfo(LogTag.MODEL_DIAGNOSTICS, note);
        }

        /// <summary>
        /// End-of-run enrichment from the STREAMED pass-2 fold: reload the pass-1 data, append
        /// the pass-2 (final reported pool) cards, and re-render the page so its view selector
        /// offers both passes. The pass-2 cards come from reductions folded run by run through
        /// <see cref="ModelDiagnosticsData.Accumulator"/> rather than from a resident survivor
        /// pool - the batch builder this replaced held every run's survivors at once.
        ///
        /// <para>Every reduction the accumulator performs is order-independent and enumerates
        /// the reduced best-per-precursor set in nested (file, row) order, which is what keeps it
        /// byte-identical to the batch <c>ModelDiagnosticsData.BuildPass2</c> its tests
        /// compare against. The classification / pairing / ratio are not rebuilt here - the
        /// accumulator was constructed with them, and rebuilding runs for minutes at 6.3M
        /// library entries.</para>
        ///
        /// <para><paramref name="coAssignment"/> is built by the caller from its own second
        /// stream pass, because that panel's acceptance boundary is a reduction over every row
        /// that its per-row verdicts are then compared against - it cannot be folded in the pass
        /// that computes it. Null leaves the panel out.</para>
        ///
        /// <para><c>data</c> is the pass-1 object the caller already read in order to decide
        /// whether folding was worth doing at all. It is handed in rather than re-read here:
        /// on this path that read is the PRECONDITION for two full stream passes, so it has to
        /// happen before them, and reading it a second time would let the two reads disagree.</para>
        /// </summary>
        public static void WritePass2AndFinalizeFromAccumulator(
            ModelDiagnosticsData data,
            ModelDiagnosticsData.Accumulator accumulator,
            ModelDiagnosticsData.CoAssignmentData coAssignment,
            OspreyConfig config,
            IOspreyLog log,
            string validityKey = null,
            ModelDiagnosticsData.ProteinEntrapmentView proteinEntrapment = null)
        {
            try
            {
                if (data == null)
                    return;
                // Null contributions for the reason the resident sibling passes null: no
                // surviving pass-2 mode retrains, so there is no pass-2 model to describe.
                data.Pass2 = accumulator.BuildPass2(null, coAssignment);
                // As given: the join's own view (null for a library without entrapment proteins),
                // or on the fold arm the one the join stored (ReadProteinEntrapment). Never read
                // here, so a join whose view is null cannot pick up a file left by another one.
                data.Pass2.ProteinEntrapment = proteinEntrapment;
                FinalizePass2(data, config, validityKey, log);
            }
            catch (Exception ex)
            {
                log.LogInfo(LogTag.MODEL_DIAGNOSTICS, string.Format(OspreyTasksResources.ModelDiagnosticsReport_WritePass2AndFinalizeFromAccumulator_The_second_pass_results_could_not_be_added_to_the_model_diagnostics_report___0_, ex.Message));
            }
        }

        /// <summary>
        /// Stores the protein-group entrapment view of the second pass at
        /// <see cref="EXT_PROTEIN_ENTRAPMENT"/>, stamped as a second-pass product, or removes
        /// the file when <paramref name="view"/> is null (a library with no entrapment
        /// proteins), so nothing stale is read back. Written by the join whether or not the
        /// report was asked for, because the fold that adds the report later cannot rebuild
        /// it: the protein FDR result it comes from is not stored anywhere else.
        /// </summary>
        public static void WriteProteinEntrapment(OspreyConfig config,
            ModelDiagnosticsData.ProteinEntrapmentView view, string validityKey)
        {
            string path = ResolveProteinEntrapmentSidecarPath(config);
            if (view == null)
            {
                if (File.Exists(path))
                    File.Delete(path);
                return;
            }
            WriteJson(path, view, ProductStamp(SecondPassTaskName, validityKey));
        }

        /// <summary>
        /// The protein-group entrapment view the join stored (<see cref="WriteProteinEntrapment"/>),
        /// for a fold that has no protein FDR result of its own, or null when there is none or
        /// its stamp is not current for SecondPassFDR under <paramref name="validityKey"/>: a
        /// file left by a join of another library or settings is refused, with a log line,
        /// rather than shown as this analysis's card.
        /// </summary>
        public static ModelDiagnosticsData.ProteinEntrapmentView ReadProteinEntrapment(OspreyConfig config,
            string validityKey, IOspreyLog log)
        {
            string path = ResolveProteinEntrapmentSidecarPath(config);
            if (!File.Exists(path))
                return null;
            if (string.IsNullOrEmpty(validityKey) || !ArtifactValidity.IsCurrent(path, SecondPassTaskName, validityKey))
            {
                log.LogInfo(LogTag.MODEL_DIAGNOSTICS, string.Format(
                    OspreyTasksResources.ModelDiagnosticsReport_ReadProteinEntrapment_The_saved_protein_group_entrapment_results___0___belong_to_a_different_analysis__so_the_report_leaves_that_card_out_,
                    path));
                return null;
            }
            return ReadJson<ModelDiagnosticsData.ProteinEntrapmentView>(path);
        }

        /// <summary>
        /// The pass-1 data sidecar both enrichment paths append to, or null with the log line
        /// explaining that the pass-1 page stands unchanged. Absence is a degrade, not a failure:
        /// pass 1's page is a complete statement of the first pass on its own.
        /// </summary>
        public static ModelDiagnosticsData ReadPass1ForEnrichment(OspreyConfig config,
            IOspreyLog log)
        {
            var data = ReadJson<ModelDiagnosticsData>(ResolvePass1SidecarPath(config));
            if (data == null)
            {
                log.LogInfo(LogTag.MODEL_DIAGNOSTICS, OspreyTasksResources.ModelDiagnosticsReport_ReadPass1ForEnrichment_The_saved_first_pass_diagnostics_results_were_not_found__so_the_report_keeps_its_first_);
                return null;
            }
            return data;
        }

        /// <summary>
        /// Write pass 2's own product and re-render the page from the enriched graph, shared by
        /// the resident and streamed enrichment paths so the two cannot drift in what they emit.
        ///
        /// <para>The product goes down before the page for the same reason pass 1's does: an
        /// interruption between the two leaves the artifact that can rebuild the view rather than
        /// a view with nothing behind it. NOTHING is deleted here and pass1.json is not
        /// rewritten - the two files are immutable products of different phases, and the page is
        /// the only thing this overwrites.</para>
        /// </summary>
        private static void FinalizePass2(ModelDiagnosticsData data, OspreyConfig config,
            string validityKey, IOspreyLog log)
        {
            string pass2Path = ResolvePass2SidecarPath(config);
            var pass2Stamp = ProductStamp(SecondPassTaskName, validityKey);
            WriteJson(pass2Path, data.Pass2, pass2Stamp);
            string outPath = RenderAndWrite(data, config, pass2Stamp);
            int pass2ViewCount = data.Pass2?.FdpViews?.Count ?? 0;
            log.LogInfo(LogTag.COUNT, LogKey.Format(LogKey.COUNT_MDIAG_PASS2, @"fdr-views={0} model={1}",
                pass2ViewCount, data.Pass2?.Model != null ? @"included" : @"none"));
            log.LogInfo(LogTag.MODEL_DIAGNOSTICS, string.Format(
                OspreyTasksResources.ModelDiagnosticsReport_FinalizePass2_Added_the_second_pass_results_to_the_model_diagnostics_report___0_, outPath));
        }

        /// <summary>
        /// Re-render the page from the diagnostics PRODUCTS already on disk, doing no analysis
        /// of any kind: read <c>1st-pass.model-diagnostics.json</c>, attach <c>2nd-pass.model-diagnostics.json</c> if it is there, render.
        /// Returns false when there is no pass-1 product, which is the caller's signal that one
        /// has to be folded before there is anything to render.
        ///
        /// <para>This is the whole of <c>--task ModelDiagnostics</c> on a run that has already
        /// produced its diagnostics. It was impossible before the pass-1 product stopped being
        /// deleted once consumed: with nothing left on disk, the only way to rebuild the page was
        /// to re-run the pipeline that had produced the data - which is why the task materialised
        /// the survivor pool and met Stage 7's wall at 446 runs.</para>
        ///
        /// <para>A page rendered from pass 1 alone is a COMPLETE statement of the first pass, not
        /// a truncated report: the two passes are separate products and pass 1's is whole as soon
        /// as FirstPassFDR ends. What the reader must not be left to infer is that pass 2 is
        /// missing, which is what <see cref="ModelDiagnosticsData.Completeness"/> puts in the page
        /// itself rather than only in a console line.</para>
        /// </summary>
        public static bool TryRenderFromProducts(OspreyConfig config, IOspreyLog log)
        {
            string pass1Path = ResolvePass1SidecarPath(config);
            if (!File.Exists(pass1Path))
                return false;
            if (!DescribesTheFirstPassOnDisk(config, pass1Path))
            {
                // Present but not OURS. Rendering it would answer a question about a different
                // library, a different parameter set or a different pass-2 arm while looking
                // exactly like an answer about this one, so refuse rather than mislead - and
                // fall through to the fold, which rebuilds it correctly.
                log.LogInfo(LogTag.MODEL_DIAGNOSTICS, OspreyTasksResources.ModelDiagnosticsReport_TryRenderFromProducts_The_saved_first_pass_diagnostics_results_belong_to_a_different_analysis__rebuilding_them_);
                return false;
            }
            var data = ReadJson<ModelDiagnosticsData>(pass1Path);
            if (data == null)
                return false;
            string pass2Path = ResolvePass2SidecarPath(config);
            data.Pass2 = ReadJson<ModelDiagnosticsData.Pass2Data>(pass2Path);
            // The page re-rendered from the products carries the stamp of the newest product it
            // shows, exactly as the page the producing task rendered did.
            string outPath = RenderAndWrite(data, config,
                ArtifactValidity.ReadStamp(data.Pass2 != null ? pass2Path : pass1Path));
            if (data.Pass2 == null)
            {
                log.LogInfo(LogTag.MODEL_DIAGNOSTICS, OspreyTasksResources.ModelDiagnosticsReport_TryRenderFromProducts_Second_pass_results_are_not_on_disk__so_this_report_covers_the_first_pass_only__Run_this_);
            }
            log.LogInfo(LogTag.MODEL_DIAGNOSTICS, string.Format(
                OspreyTasksResources.ModelDiagnosticsReport_TryRenderFromProducts_Rebuilt_the_model_diagnostics_report_from_the_completed_analysis___0_, outPath));
            return true;
        }

        /// <summary>
        /// Whether a COMPLETED first pass is on disk for this configuration, which is the
        /// precondition for producing any diagnostics at all. Asks for the analysis-wide 1st-pass
        /// experiment sidecar: FirstPassFDR declares it as an output and writes it at the end of
        /// protein FDR, so its presence is the single artifact that says the first pass finished
        /// rather than was interrupted part way.
        ///
        /// <para><c>--task ModelDiagnostics</c> ABORTS when this is false, which is the doc-00
        /// precedent for a missing relay input - the <c>.1st-pass.model.json</c> one that fails
        /// with a ConfigError - and not the <c>fdr_experiment.bin</c> one that logs and continues
        /// into a wrong answer that looks like a right one.</para>
        /// </summary>
        public static bool HasCompletedFirstPass(OspreyConfig config)
        {
            string path = FirstPassExperimentSidecarPath(config);
            return !string.IsNullOrEmpty(path) && File.Exists(path);
        }

        /// <summary>
        /// The Osprey version that wrote this analysis's first pass, from its experiment sidecar's
        /// stamp, or null when the sidecar is missing or unstamped.
        /// </summary>
        public static string FirstPassVersion(OspreyConfig config)
        {
            return ArtifactValidity.ReadStamp(FirstPassExperimentSidecarPath(config))?.Version;
        }

        /// <summary>
        /// Whether every diagnostics product this analysis is CAPABLE of having is already on
        /// disk - so the report can be re-rendered from products alone and nothing needs
        /// folding. False means at least one half is outstanding and the pass that owns it has
        /// to produce it.
        ///
        /// <para>"Capable of" is what keeps this from being a permanent false: an analysis that
        /// has finished its first pass and not its second cannot have a pass-2 product, and
        /// demanding one would send every such run into a fold that has nothing to fold. So the
        /// pass-2 half is required only once <see cref="HasCompletedSecondPass"/> says there is
        /// a second pass to describe.</para>
        ///
        /// <para>The pass-1 half is asked as "present AND describes THIS analysis", the same
        /// two questions <see cref="TryRenderFromProducts"/> asks, because a product left over
        /// from a different library or parameter set is not a product this run may render - it
        /// has to be rebuilt, which is a fold.</para>
        /// </summary>
        public static bool AllProductsCurrent(OspreyConfig config)
        {
            string pass1Path = ResolvePass1SidecarPath(config);
            if (string.IsNullOrEmpty(pass1Path) || !File.Exists(pass1Path) ||
                !DescribesTheFirstPassOnDisk(config, pass1Path))
            {
                return false;
            }
            if (!HasCompletedSecondPass(config))
                return true;
            string pass2Path = ResolvePass2SidecarPath(config);
            return !string.IsNullOrEmpty(pass2Path) && File.Exists(pass2Path);
        }

        /// <summary>
        /// Whether the SECOND pass completed for this configuration, asked of its own
        /// analysis-wide experiment sidecar rather than of the diagnostics product.
        ///
        /// <para>The two questions are different and conflating them states a falsehood in the
        /// page. A run that finished completely BEFORE the diagnostics products were retained
        /// has a second pass and no <c>2nd-pass.model-diagnostics.json</c>; reporting that as
        /// "the second pass has not completed" would be a confident wrong answer about a
        /// finished analysis. The honest statement there is that the pass-2 VIEWS are missing
        /// and how to get them, which is what the banner says when this returns true.</para>
        /// </summary>
        public static bool HasCompletedSecondPass(OspreyConfig config)
        {
            string path = FdrExperimentSidecar.PathFor(
                config.OutputBlib, ScoringTaskShared.ArtifactSiblingPath(config),
                FdrScoresSidecar.Pass.SecondPass);
            return !string.IsNullOrEmpty(path) && File.Exists(path);
        }

        /// <summary>Task name stamped on both first-pass products; see <see cref="FirstPassFdrTask"/>.</summary>
        private const string FirstPassTaskName = FirstPassFdrTask.TASK_NAME;

        /// <summary>Task name stamped on the pass-2 product; see <see cref="SecondPassFdrTask"/>.</summary>
        private const string SecondPassTaskName = SecondPassFdrTask.TASK_NAME;

        private static string FirstPassExperimentSidecarPath(OspreyConfig config)
        {
            return FdrExperimentSidecar.PathFor(
                config.OutputBlib, ScoringTaskShared.ArtifactSiblingPath(config),
                FdrScoresSidecar.Pass.FirstPass);
        }

        /// <summary>
        /// Whether the pass-1 diagnostics product describes the first pass that is on disk NOW.
        /// Both were stamped by the same FirstPassFDR run, so identical stamps is the whole test -
        /// and it is answerable without a pipeline context, which the render path does not have.
        ///
        /// <para>The stamps are compared to EACH OTHER, not to this build. Re-rendering writes
        /// only the page, from products a completed analysis already holds, so the build that
        /// wrote them does not matter; demanding this build's version sent a re-render of a
        /// cohort finished by yesterday's build into the full pipeline, which re-ran every stage
        /// for hours under a command documented to write nothing but the report.</para>
        ///
        /// <para>Refusing when a stamp is absent is deliberate. A product without one cannot be
        /// shown to belong to this analysis, and "cannot tell" has to resolve to "rebuild it" -
        /// the same conservative direction every resume check takes.</para>
        /// </summary>
        private static bool DescribesTheFirstPassOnDisk(OspreyConfig config, string pass1Path)
        {
            var experimentStamp = ArtifactValidity.ReadStamp(FirstPassExperimentSidecarPath(config));
            var productStamp = ArtifactValidity.ReadStamp(pass1Path);
            return experimentStamp != null && productStamp != null &&
                   string.Equals(experimentStamp.Task, FirstPassTaskName, StringComparison.Ordinal) &&
                   string.Equals(productStamp.Task, FirstPassTaskName, StringComparison.Ordinal) &&
                   string.Equals(experimentStamp.Version, productStamp.Version, StringComparison.Ordinal) &&
                   string.Equals(experimentStamp.Key, productStamp.Key, StringComparison.Ordinal);
        }

        /// <summary>
        /// Render the data model to the self-contained HTML page and write it; returns the path.
        ///
        /// <para>The page is the one thing in this design that is OVERWRITTEN, and it is safe to
        /// overwrite for the reason the JSON products are not: it is a pure projection of them
        /// (a doc-00 CACHE, derivable again from a source that still exists), so re-rendering
        /// cannot lose information.</para>
        ///
        /// <para><paramref name="runsContributed"/> is how many runs actually reached the pass-1
        /// fold, which a caller folding from on-disk artifacts knows and the data model does not:
        /// <see cref="ModelDiagnosticsData.FileCount"/> is the cohort the fold was HANDED. They
        /// differ exactly when the analysis is unfinished, which is the case the banner exists
        /// for. Negative leaves it at <c>FileCount</c>.</para>
        /// </summary>
        private static string RenderAndWrite(ModelDiagnosticsData data, OspreyConfig config,
            ArtifactStamp stamp, int runsContributed = -1)
        {
            data.Completeness = BuildCompleteness(data, runsContributed,
                HasCompletedSecondPass(config));
            // The fragment mass-error view is read from the per-run summaries PerFileRescoring
            // writes, at every render, and never stored in a pass product: it describes the runs'
            // spectra rather than either pass, and a page rendered before the summaries exist
            // simply lacks it until the render after PerFileRescoring.
            var massErrors = data.FragmentMassErrors;
            data.FragmentMassErrors = FragmentMassErrorWriter.ReadAll(config);
            string html;
            try
            {
                html = ModelDiagnosticsHtml.Render(data);
            }
            finally
            {
                data.FragmentMassErrors = massErrors;
            }
            // The stamp of the product this page shows, as a comment ahead of the DOCTYPE, so the
            // page is a declared output whose validity is read from the page itself.
            if (stamp != null)
                html = stamp.ToHtmlComment() + Environment.NewLine + html;
            string outPath = ResolveReportPath(config);
            string dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            // Atomic write (temp + rename) so an interrupted run can't leave a truncated report.
            using (var saver = new SimpleFileSaver(outPath))
            {
                File.WriteAllText(saver.SafeName, html);
                saver.Commit();
            }
            return outPath;
        }

        /// <summary>
        /// State the page's own scope. Built at render time from what is actually on disk, so a
        /// page that covers only the first pass says so in the artifact rather than only in a
        /// console line the reader no longer has.
        /// </summary>
        internal static ModelDiagnosticsData.CompletenessInfo BuildCompleteness(
            ModelDiagnosticsData data, int runsContributed, bool secondPassCompleted)
        {
            int contributed = runsContributed >= 0 ? runsContributed : data.FileCount;
            bool pass2 = data.Pass2 != null;
            var info = new ModelDiagnosticsData.CompletenessInfo
            {
                Pass2Present = pass2,
                RunsContributed = contributed,
                RunsExpected = data.FileCount,
            };
            if (pass2 && contributed >= data.FileCount)
                return info;
            // Two independent ways to be partial, and a page can be both. Name the one that
            // costs the reader the most first: a missing second pass changes every reported
            // q-value, where a missing run changes only coverage.
            var reasons = new List<string>();
            if (!pass2 && !secondPassCompleted)
            {
                reasons.Add(@"The second pass has not completed, so no pass-2 diagnostics can be " +
                            @"generated and every number on this page is first-pass");
            }
            else if (!pass2)
            {
                // The analysis IS finished - only the pass-2 views are missing, which is what a
                // run completed before the diagnostics products were retained looks like. Saying
                // "the second pass has not completed" here would be a confident wrong answer
                // about a finished analysis.
                reasons.Add(string.Format(
                    @"The second pass completed but left no diagnostics product, so this " +
                    @"page shows first-pass views only; re-run {0} with {1} to add the pass-2 views",
                    SecondPassFdrTask.TASK_NAME, OspreyArgNames.Text(OspreyArgNames.MODEL_DIAGNOSTICS)));
            }
            if (contributed < data.FileCount)
            {
                reasons.Add(string.Format(CultureInfo.InvariantCulture,
                    @"{0} of {1} runs contributed to the first pass", contributed, data.FileCount));
            }
            info.Reason = string.Join(@"; ", reasons);
            return info;
        }

        private static void WritePass1Sidecar(ModelDiagnosticsData data, OspreyConfig config,
            string validityKey, Action<string> logWarning)
        {
            // A FAN-OUT worker must not write this. It is an EXPERIMENT-wide product and a
            // worker holds ONE run, so what it would write is a page-worth of data describing
            // that run under a name claiming to describe the cohort - and it would overwrite the
            // real one the join produced, which is P11 (write-once) broken by a later stage
            // reaching back into an earlier stage's output.
            //
            // Found by regression mode 3 the moment the artifact was added to the HPC relay:
            // "Osprey --task modified 1 file(s) it was given, which no task may do". Before the
            // relay existed each worker quietly wrote its own single-run copy into its own
            // directory, where nothing read it - present, complete, wrong, and invisible.
            // Relaying it is what turned a harmless stray file into a corrupt report, so the
            // guard earned its place here rather than in the relay.
            if (config.SelectedTask?.IsPerFileWorker == true)
            {
                OspreyLog.Write(logWarning, LogTag.MODEL_DIAGNOSTICS, string.Format(
                    OspreyTasksResources.ModelDiagnosticsReport_WritePass1Sidecar_Skipped_the_first_pass_model_diagnostics_data__this_task_holds_one_file__and___task_,
                    OspreyArgNames.TaskText(FirstPassFdrTask.TASK_NAME)));
                return;
            }
            // Serialized without the pass-2 bundle even if one is attached to the in-memory
            // graph. pass1.json is pass 1's product; a caller that has just rendered a two-pass
            // page must not be able to write pass 2's answers into pass 1's file.
            var pass2 = data.Pass2;
            data.Pass2 = null;
            string path = ResolvePass1SidecarPath(config);
            try
            {
                WriteJson(path, data, ProductStamp(FirstPassTaskName, validityKey));
            }
            finally
            {
                data.Pass2 = pass2;
            }
        }

        /// <summary>
        /// The stamp a diagnostics product is written with, so a later render can tell "this
        /// describes the analysis on disk" from "this is left over from another one". No key
        /// means no stamp, and an unstamped product is refused by the render rather than trusted.
        /// </summary>
        private static ArtifactStamp ProductStamp(string taskName, string validityKey)
        {
            return string.IsNullOrEmpty(validityKey) ? null : OspreyVersion.Stamp(taskName, validityKey);
        }

        /// <summary>
        /// Atomic write of one diagnostics product, with <paramref name="stamp"/> (when there is
        /// one) as the document's first property. Every consumer relies on presence proving
        /// completeness (P8), so a partial write must never surface as a corrupt data model.
        /// </summary>
        internal static void WriteJson(string path, object value, ArtifactStamp stamp)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            string json = JsonConvert.SerializeObject(value, SidecarSettings);
            if (stamp != null)
            {
                // SidecarSettings writes compact JSON, so the object opens with '{' and the stamp
                // goes straight after it - first, where ArtifactStamp.TryReadJsonHead looks.
                string property = JsonConvert.ToString(ArtifactStamp.JSON_PROPERTY) + @":" +
                                  JsonConvert.ToString(stamp.ToString());
                json = json == @"{}"
                    ? @"{" + property + @"}"
                    : @"{" + property + @"," + json.Substring(1);
            }
            using (var saver = new SimpleFileSaver(path))
            {
                File.WriteAllText(saver.SafeName, json);
                saver.Commit();
            }
        }

        internal static T ReadJson<T>(string path) where T : class
        {
            if (!File.Exists(path))
                return null;
            return JsonConvert.DeserializeObject<T>(File.ReadAllText(path), SidecarSettings);
        }

        /// <summary>
        /// Build the entrapment classification keyed by library base-id, from the
        /// library Osprey actually searched -- the single source of truth, reconciled
        /// against the external manifest by <see cref="EntrapmentPairing"/>. Each
        /// target-side entry is classed target / p_target from its own protein
        /// accessions (a <c>_p_target</c> marker means entrapment); decoys share their
        /// target's base-id and are resolved downstream from the is_decoy flag.
        ///
        /// Unmatched entrapment (N-terminal-Met-clip artifacts with no target twin)
        /// are excluded here exactly as they are from the emitted FDRBench manifest and
        /// input TSV, so the HTML FDP and FDRBench see the same peptides. Pairing (for
        /// the paired estimator) is the reconciled pairing -- the external manifest for
        /// covered peptides, reconstructed from the library accessions for the extras.
        ///
        /// <paramref name="entrapmentRatio"/> is the library p_target/target count
        /// ratio r (1.0 for a balanced 1-fold entrapment library).
        /// <paramref name="placement"/> says which entrapment sits on a real target protein
        /// (the protein-aware audit), with each half's own ratio; null without entrapment.
        /// </summary>
        internal static void BuildClassificationFromLibrary(
            OspreyConfig config,
            IReadOnlyDictionary<uint, LibraryEntry> libraryById,
            IOspreyLog log,
            int pass,
            out Dictionary<uint, EntrapmentClass> classByBaseId,
            out Dictionary<uint, uint> pairByBaseId,
            out double entrapmentRatio,
            out EntrapmentPlacement placement)
        {
            classByBaseId = null;
            pairByBaseId = null;
            entrapmentRatio = 1.0;
            placement = null;
            if (libraryById == null)
                return;

            // Label this phase so it is not silent: classifying the searched library
            // (6.3M entries on the 82-file Astral run) for model diagnostics ran for
            // minutes at the top of first-pass FDR. Console-only, never affects the
            // classification.
            log.LogInfo(string.Format(pass == 1
                    ? OspreyTasksResources.ModelDiagnosticsReport_BuildClassificationFromLibrary_Classifying__0__precursor_candidates_for_first_pass_model_diagnostics___
                    : OspreyTasksResources.ModelDiagnosticsReport_BuildClassificationFromLibrary_Classifying__0__precursor_candidates_for_second_pass_model_diagnostics___,
                libraryById.Count));
            var pairing = EntrapmentPairing.Build(libraryById);

            int nTarget = 0, nPTarget = 0, nPTargetOnTargetProtein = 0;
            classByBaseId = new Dictionary<uint, EntrapmentClass>();
            pairByBaseId = new Dictionary<uint, uint>();
            var onTargetProtein = new EntrapmentPlacement();
            foreach (var kv in libraryById)
            {
                var lib = kv.Value;
                if (lib == null || lib.Sequence == null)
                    continue;
                // Skip decoy-side entries: their base-id equals their target's, which
                // the target-side entry below classifies.
                if (EntrapmentLibraryClassifier.IsDecoySide(lib))
                    continue;
                // Exclude unmatched entrapment so the HTML FDP counts the same peptides
                // the emitted manifest gives FDRBench.
                if (pairing.ExcludedEntrapment.Contains(lib.Sequence))
                    continue;
                uint baseId = kv.Key & BASE_ID_MASK;
                bool entrap = EntrapmentLibraryClassifier.IsEntrapment(lib);
                classByBaseId[baseId] = entrap ? EntrapmentClass.PTarget : EntrapmentClass.Target;
                if (entrap) nPTarget++; else nTarget++;
                // Entrapment flagged by its pairing but carrying no entrapment accession sits on
                // a real target protein: the half that can receive protein evidence.
                if (entrap && !EntrapmentLibraryClassifier.IsOnEntrapmentProtein(lib) &&
                    onTargetProtein.OnTargetProteinBaseIds.Add(baseId))
                {
                    nPTargetOnTargetProtein++;
                }
                if (pairing.PairIndexBySeq.TryGetValue(lib.Sequence, out uint pairIdx))
                    pairByBaseId[baseId] = pairIdx;
            }
            if (classByBaseId.Count == 0)
            {
                classByBaseId = null;
                pairByBaseId = null;
                return;
            }
            if (nTarget > 0)
            {
                entrapmentRatio = (double)nPTarget / nTarget;
                onTargetProtein.RatioOnTargetProteins = (double)nPTargetOnTargetProtein / nTarget;
                onTargetProtein.RatioOnEntrapmentProteins = (double)(nPTarget - nPTargetOnTargetProtein) / nTarget;
            }
            if (nPTarget > 0)
                placement = onTargetProtein;
            if (nPTargetOnTargetProtein > 0)
            {
                RecordHostProteins(libraryById, classByBaseId, onTargetProtein);
                log.LogInfo(LogTag.ENTRAPMENT, string.Format(
                    OspreyTasksResources.ModelDiagnosticsReport_BuildClassificationFromLibrary__0__of__1__entrapment_peptides_sit_on_a_target_protein__the_model_diagnostics_report_splits_the_entrapment_FDP_by_protein_placement_,
                    nPTargetOnTargetProtein, nPTarget));
            }
        }

        /// <summary>
        /// Records in <paramref name="placement"/> the host protein of every classified target
        /// and of every entrapment precursor on a target protein, with each protein's count of
        /// library target precursors: what the coverage-weighted FDP estimate reads. Only for a
        /// library that carries entrapment on target proteins. A precursor listing several
        /// proteins is held by the first, in the target count and the reported count alike.
        /// </summary>
        private static void RecordHostProteins(IReadOnlyDictionary<uint, LibraryEntry> libraryById,
            Dictionary<uint, EntrapmentClass> classByBaseId, EntrapmentPlacement placement)
        {
            var indexByAccession = new Dictionary<string, int>(StringComparer.Ordinal);
            var targetCounts = new List<int>();
            foreach (var kv in libraryById)
            {
                var lib = kv.Value;
                uint baseId = kv.Key & BASE_ID_MASK;
                if (lib == null || EntrapmentLibraryClassifier.IsDecoySide(lib) ||
                    lib.ProteinIds == null || lib.ProteinIds.Count == 0 || lib.ProteinIds[0] == null ||
                    !classByBaseId.TryGetValue(baseId, out var cls))
                {
                    continue;
                }
                bool isTarget = cls == EntrapmentClass.Target;
                if (!isTarget && !placement.IsOnTargetProtein(baseId))
                    continue;
                if (placement.HostProteinByBaseId.ContainsKey(baseId))
                    continue;
                if (!indexByAccession.TryGetValue(lib.ProteinIds[0], out int protein))
                {
                    protein = targetCounts.Count;
                    indexByAccession.Add(lib.ProteinIds[0], protein);
                    targetCounts.Add(0);
                }
                placement.HostProteinByBaseId.Add(baseId, protein);
                if (isTarget)
                    targetCounts[protein]++;
            }
            placement.TargetPrecursorsByProtein = targetCounts.ToArray();
        }

        /// <summary>
        /// Library precursor m/z by FULL entry id (decoy bit included) for the co-assignment
        /// panel, or null when there is no library to read.
        ///
        /// <para>A decoy is NOT always present in this task's library index, while its target twin
        /// always is, and a decoy carries its target's precursor m/z by construction (same
        /// composition), so an unresolved decoy falls back to its base id. Without that fallback
        /// the caller's <c>double.IsNaN(mz)</c> guard drops the row, and the streaming path
        /// measured what that costs: ~97% of detected decoys silently gone (19 counted against
        /// 598) and a decoy rate 30x too low. This lookup feeds the PASS 2 panel - the numbers the
        /// user actually receives - which has no admitted-vs-tallied log check to expose it, so
        /// the two paths must resolve identically. See
        /// <c>PeakCoAssignmentSource.ScanCurrentFile</c>, which does the same thing.</para>
        ///
        /// <para>A lookup rather than a materialized map on purpose: the panel needs m/z only for
        /// DETECTED rows, a small fraction of a library that reaches 6.3M entries on the Astral
        /// runs, and the library is already resident wherever this is called.</para>
        ///
        /// </summary>
        internal static Func<uint, double> BuildPrecursorMzLookup(
            IReadOnlyDictionary<uint, LibraryEntry> libraryById)
        {
            if (libraryById == null)
                return null;
            return entryId =>
            {
                if ((!libraryById.TryGetValue(entryId, out var lib) || lib == null) &&
                    (entryId & LibraryEntry.DECOY_ID_BIT) != 0)
                    libraryById.TryGetValue(entryId & ~LibraryEntry.DECOY_ID_BIT, out lib);
                return lib != null ? lib.PrecursorMz : double.NaN;
            };
        }

        /// <summary>Mask clearing the decoy high bit to get the shared target/decoy base-id.</summary>
        private const uint BASE_ID_MASK = 0x7FFFFFFF;

        private static string OutputStem(OspreyConfig config)
        {
            if (!string.IsNullOrEmpty(config.OutputBlib))
                return Path.GetFileNameWithoutExtension(config.OutputBlib);
            return @"osprey";
        }

        /// <summary>
        /// The report path this run would write, for callers that must reason about the file
        /// before it exists. <see cref="SecondPassFdrTask"/> declares it as an OUTPUT when
        /// <c>--model-diagnostics</c> is on, which is what lets a completed run regenerate a
        /// deleted report: task validity requires every declared output to exist, so a missing
        /// HTML invalidates that one task and nothing else. Without this the flag was inert on
        /// a cached directory - every task reported "outputs valid", and no report appeared.
        /// </summary>
        public static string ReportPath(OspreyConfig config)
        {
            return ResolveReportPath(config);
        }

        private static string ResolveReportPath(OspreyConfig config)
        {
            return Path.Combine(ResolveOutputDir(config), OutputStem(config) + EXT_HTML);
        }

        /// <summary>
        /// The pass-1 product's path. Public because <see cref="FirstPassFdrTask"/> declares it
        /// as an output when <c>--model-diagnostics</c> is on, which is what puts the diagnostics
        /// inside the resume driver's forward scan rather than beside it.
        /// </summary>
        public static string Pass1SidecarPath(OspreyConfig config)
        {
            return ResolvePass1SidecarPath(config);
        }

        /// <summary>The pass-2 product's path; <see cref="SecondPassFdrTask"/> declares it.</summary>
        public static string Pass2SidecarPath(OspreyConfig config)
        {
            return ResolvePass2SidecarPath(config);
        }

        /// <summary>
        /// One run's calibration-view row and its mass-error unit (the row does not carry it), as
        /// the <see cref="CalibrationParams.ModelDiagnostics"/> member of the run's
        /// <c>.calibration.json</c>. PerFileScoring sets it on every run, because only Stage 3
        /// holds the calibration matches the row is binned from; FirstPassFDR reads it back when
        /// the in-memory byproduct is absent - a resume past Stage 3, an HPC join, or
        /// <c>--model-diagnostics</c> added after the analysis ran without it (P16). Null for a null
        /// row.
        /// </summary>
        public static JObject CalibrationDiagnosticsToJson(ModelDiagnosticsData.CalFileRow row, string massUnit)
        {
            if (row == null)
                return null;
            return JObject.FromObject(new CalibrationDiagnosticsMember { MassUnit = massUnit, Row = row },
                JsonSerializer.Create(SidecarSettings));
        }

        /// <summary>
        /// The run's calibration-view row from its loaded <c>.calibration.json</c>, or null when
        /// the file carries none or it is unreadable.
        /// </summary>
        public static ModelDiagnosticsData.CalFileRow CalibrationDiagnosticsFromJson(CalibrationParams calibration,
            out string massUnit)
        {
            massUnit = null;
            if (calibration?.ModelDiagnostics == null)
                return null;
            try
            {
                var member = calibration.ModelDiagnostics.ToObject<CalibrationDiagnosticsMember>(
                    JsonSerializer.Create(SidecarSettings));
                massUnit = member?.MassUnit;
                return member?.Row;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>The form of <see cref="CalibrationParams.ModelDiagnostics"/>.</summary>
        private sealed class CalibrationDiagnosticsMember
        {
            public string MassUnit { get; set; }
            public ModelDiagnosticsData.CalFileRow Row { get; set; }
        }

        private static string ResolvePass1SidecarPath(OspreyConfig config)
        {
            return Path.Combine(ResolveOutputDir(config), OutputStem(config) + EXT_PASS1);
        }

        private static string ResolvePass2SidecarPath(OspreyConfig config)
        {
            return Path.Combine(ResolveOutputDir(config), OutputStem(config) + EXT_PASS2);
        }

        private static string ResolveProteinEntrapmentSidecarPath(OspreyConfig config)
        {
            return Path.Combine(ResolveOutputDir(config), OutputStem(config) + EXT_PROTEIN_ENTRAPMENT);
        }

        private static string ResolveOutputDir(OspreyConfig config)
        {
            string dir = config.OutputDir;
            if (string.IsNullOrEmpty(dir) && !string.IsNullOrEmpty(config.OutputBlib))
                dir = Path.GetDirectoryName(Path.GetFullPath(config.OutputBlib));
            if (string.IsNullOrEmpty(dir))
                dir = Directory.GetCurrentDirectory();
            return dir;
        }
    }
}
