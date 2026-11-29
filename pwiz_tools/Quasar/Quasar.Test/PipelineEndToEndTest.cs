/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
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
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Pwiz.Data.Common.Cv;
using Pwiz.Data.MsData;
using Pwiz.Data.MsData.Readers;
using pwiz.Quasar.Core.Clustering;
using pwiz.Quasar.Core.Elution;
using pwiz.Quasar.Core.Output;
using pwiz.Quasar.Core.Traces;
using pwiz.Quasar.Features;
using pwiz.Quasar.Features.Data;
using pwiz.Quasar.IO;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// The pipeline end to end (spec Stages 1 to 4) through the command line, on small synthetic
    /// runs written as mzML: an Orbitrap run with isotope envelopes, an ion-trap run at unit
    /// resolution, Osprey's known templates from a blib, and runs too small to measure.
    /// </summary>
    [TestClass]
    public class PipelineEndToEndTest
    {
        /// <summary>Three 20 m/z isolation windows.</summary>
        private static readonly double[] WINDOW_TARGETS = { 470.0, 490.0, 510.0 };

        /// <summary>Stands for a number not known in advance (an elapsed time) in an expected log line.</summary>
        private static readonly object ANY_NUMBER = new NumberPlaceholder();

        private const int CYCLES = 60;

        /// <summary>Peptide m/z (an anchor's singly charged monoisotopic m/z) agree within this, in ppm.</summary>
        private const double MZ_PPM = 10.0;

        /// <summary>
        /// The Orbitrap run: its measured peak shape, one accepted cluster per peptide (the two
        /// co-eluting peptides of window 0 apart) holding exactly its fragments, the pseudo-spectrum
        /// mzML, the clusters sidecar and the precursor candidates; then a subset of windows, and the
        /// traces alone.
        /// </summary>
        [TestMethod]
        public void TestPipelineHram()
        {
            using var folder = new TempFolder();
            var synthetic = HramRun();
            string input = folder.Path(@"synthetic-hram.mzML");
            synthetic.Write(input);

            var shape = RunShapeIsMeasured(input);
            var full = ClustersAreFoundAndWritten(synthetic, input, folder, shape);
            WindowsSubsetIsProcessed(synthetic, input, folder, full);
            TracesOnlyWritesTracesAndNoSpectra(synthetic, input, folder);
            HardklorCorrelationSetsTheEnvelopeSearch(synthetic, input, folder);
            AnUnnamedAnalyzerIsAnOrbitrap(folder, full);
            PostGroupsAddGroupSpectra(synthetic, input, folder, full);
            DefaultsListCandidatesAndAddGroups(synthetic, input, folder, full);
        }

        /// <summary>
        /// --post-groups adds group spectra and changes nothing else: window 0's two peptides, 5 scans (about 1.25
        /// FWHM) apart, are not joined within 1 FWHM, and the output is the full run's (no groups); within 2 FWHM
        /// each leads a group (neighborhoods) holding both peptides' fragments, written after the window's clusters
        /// with copies (--precursor-copies on) for both clusters' precursor candidates and sidecar rows naming both
        /// clusters; seeded makes one group.
        /// </summary>
        private static void PostGroupsAddGroupSpectra(PipelineSyntheticRun synthetic, string input, TempFolder folder,
            List<MzmlSpectrum> full)
        {
            var (none, noneLog) = RunNamed(input, folder, @"apex-1", Program.ARG_POST_GROUPS, @"apex",
                Program.ARG_PRECURSOR_COPIES, Program.VALUE_ON);
            AssertSameSpectra(full, none);
            AssertLogged(noneLog, QuasarResources.Pipeline_Post_fit_groups, PostGroupRule.apex, PostGroupForm.neighborhood, 1,
                0, full.Count, 0.0, double.NaN, 0, double.NaN, 0, double.NaN);

            var (grouped, log) = RunNamed(input, folder, @"apex-2", Program.ARG_POST_GROUP_WIDTH, @"2",
                Program.ARG_PRECURSOR_COPIES, Program.VALUE_ON);
            var groups = grouped.Where(s => s.Id.Contains(@" group=")).ToList();
            AssertSameSpectra(full, grouped.Where(s => !groups.Contains(s)).ToList());
            Assert.AreEqual(2, groups.Count);
            var pair = synthetic.Peptides.Where(p => p.Window == 0).Select(p => SpectrumOf(full, p)).ToList();
            CollectionAssert.AreEqual(groups.Select(g => g.Id).ToList(), grouped.Skip(2).Take(2).Select(s => s.Id).ToList(),
                @"after the window's clusters");
            for (int k = 0; k < 2; k++)
            {
                var (lead, other) = (pair[k], pair[1 - k]);
                var group = groups.Single(g => g.Id == QuasarPipeline.GroupId(@"synthetic-hram", 0, ClusterOf(lead.Id)));
                Assert.AreEqual(lead.RetentionTime, group.RetentionTime);
                var union = lead.Mzs.Select((mz, i) => (mz, lead.Intensities[i]))
                    .Concat(other.Mzs.Select((mz, i) => (mz, other.Intensities[i]))).OrderBy(p => p.mz).ToList();
                CollectionAssert.AreEqual(union.Select(p => p.mz).ToArray(), group.Mzs);
                CollectionAssert.AreEqual(union.Select(p => p.Item2).ToArray(), group.Intensities);
                Assert.AreEqual(2.0, group.UserParams[@"n_parts"]);
                Assert.AreEqual(ClusterOf(lead.Id), group.UserParams[QuasarPipeline.PartParam(0)]);
                Assert.AreEqual(ClusterOf(other.Id), group.UserParams[QuasarPipeline.PartParam(1)]);
                Assert.AreEqual(Math.Min(lead.UserParams[@"start_rt"], other.UserParams[@"start_rt"]), group.UserParams[@"start_rt"]);
            }

            // Each group's precursor copies carry both clusters' tier 1 candidates.
            string output = folder.Path(@"apex-2.quasar.mzML");
            var copies = ReadMzml(QuasarPipeline.PrecursorPath(output)).Where(s => s.Id.Contains(@" group=")).ToList();
            Assert.AreEqual(4, copies.Count);
            foreach (var group in groups)
            {
                var mine = copies.Where(s => s.Id.StartsWith(group.Id + @" ", StringComparison.Ordinal)).ToList();
                Assert.AreEqual(2, mine.Count, group.Id);
                foreach (var peptide in synthetic.Peptides.Where(p => p.Window == 0))
                {
                    Assert.AreEqual(1, mine.Count(s => Ppm(s.Precursors.Single().Mz, peptide.PrecursorMz) < MZ_PPM),
                        peptide.ToString());
                }
                CollectionAssert.AreEqual(group.Mzs, mine[0].Mzs);
            }

            // The sidecar's rows of a group are its parts' rows, under the group's id.
            var rows = ClustersSidecarWriter.Read(QuasarPipeline.SidecarPath(output), out _);
            Assert.AreEqual(full.Sum(s => s.Mzs.Length) + groups.Sum(g => g.Mzs.Length), rows.Count);
            foreach (var group in groups)
            {
                CollectionAssert.AreEquivalent(pair.Select(s => ClusterOf(s.Id)).ToList(),
                    rows.Where(r => r.SpectrumId == group.Id).Select(r => r.Cluster).Distinct().ToList());
            }
            AssertLogged(log, QuasarResources.Pipeline_Post_fit_groups, PostGroupRule.apex, PostGroupForm.neighborhood, 2,
                2, grouped.Count, 2.0, 2.0, 2, ANY_NUMBER, 4, double.NaN);

            var (seeded, _) = RunNamed(input, folder, @"seeded-2", Program.ARG_POST_GROUP_WIDTH, @"2",
                Program.ARG_POST_GROUP_FORM, @"seeded");
            Assert.AreEqual(1, seeded.Count(s => s.Id.Contains(@" group=")));
        }

        /// <summary>
        /// The defaults, post-fit groups by the apex rule and no precursor copies: the clusters' spectra are the
        /// full run's, each listing after the isolation window the candidates its copies carried, no second mzML
        /// is written, and the output is the one the two switches give when named. Window 0's peptides, about 1.25
        /// FWHM apart, make no group within 1 FWHM; within 2 FWHM, with the default rule, the run writes the two
        /// group spectra, each listing both clusters' candidates, and still no second mzML.
        /// </summary>
        private static void DefaultsListCandidatesAndAddGroups(PipelineSyntheticRun synthetic, string input, TempFolder folder,
            List<MzmlSpectrum> full)
        {
            var copies = ReadMzml(QuasarPipeline.PrecursorPath(folder.Path(@"full.quasar.mzML")));
            var (defaults, log) = RunNamed(input, folder, @"defaults");
            AssertSameSpectra(full, defaults);
            Assert.IsFalse(File.Exists(QuasarPipeline.PrecursorPath(folder.Path(@"defaults.quasar.mzML"))));
            foreach (var spectrum in defaults)
            {
                var expected = copies.Where(s => s.Id.StartsWith(spectrum.Id + @" ", StringComparison.Ordinal))
                    .Select(s => s.Precursors.Single()).ToList();
                Assert.AreNotEqual(0, expected.Count, spectrum.Id);
                CollectionAssert.AreEqual(expected, spectrum.Precursors, spectrum.Id);
            }
            AssertLogged(log, QuasarResources.Pipeline_Post_fit_groups, PostGroupRule.apex, PostGroupForm.neighborhood, 1,
                0, full.Count, 0.0, double.NaN, 0, double.NaN, 0, double.NaN);
            int tier2Count = synthetic.Peptides.Count(p => p.UnfragmentedArea > 0.0);
            AssertLogged(log,
                QuasarResources.Pipeline_Listed__0__precursor_candidates_in__1__pseudo_spectra___2__of__3__clusters_have_a_candidate___4__tier_1___5__tier_2__,
                copies.Count, full.Count, full.Count, full.Count, full.Count, tier2Count);
            AssertNotLogged(log,
                QuasarResources.Pipeline_Wrote__0__precursor_spectra_to__1____2__of__3__clusters_have_a_candidate___4__tier_1___5__tier_2__);

            var (named, _) = RunNamed(input, folder, @"named", Program.ARG_POST_GROUPS, @"apex",
                Program.ARG_PRECURSOR_COPIES, Program.VALUE_OFF);
            AssertSameSpectra(defaults, named);
            for (int i = 0; i < defaults.Count; i++)
                CollectionAssert.AreEqual(defaults[i].Precursors, named[i].Precursors, defaults[i].Id);

            var (grouped, _) = RunNamed(input, folder, @"defaults-2", Program.ARG_POST_GROUP_WIDTH, @"2");
            Assert.IsFalse(File.Exists(QuasarPipeline.PrecursorPath(folder.Path(@"defaults-2.quasar.mzML"))));
            var groups = grouped.Where(s => s.Id.Contains(@" group=")).ToList();
            Assert.AreEqual(2, groups.Count);
            foreach (var group in groups)
            {
                Assert.AreEqual(2, group.Precursors.Count, group.Id);
                foreach (var peptide in synthetic.Peptides.Where(p => p.Window == 0))
                    Assert.AreEqual(1, group.Precursors.Count(c => Ppm(c.Mz, peptide.PrecursorMz) < MZ_PPM), peptide.ToString());
            }
        }

        /// <summary>Runs the command line on <paramref name="input"/> with 2 threads and the given switches; its spectra and log.</summary>
        private static (List<MzmlSpectrum> Spectra, string Log) RunNamed(string input, TempFolder folder, string name,
            params string[] extra)
        {
            string output = folder.Path(name + @".quasar.mzML");
            var (exitCode, log) = RunQuasar(new[] { Program.ARG_INPUT, input, Program.ARG_OUTPUT, output, Program.ARG_THREADS, @"2" }
                .Concat(extra).ToArray());
            Assert.AreEqual(Program.EXIT_CODE_SUCCESS, exitCode, log);
            return (ReadMzml(output), log);
        }

        private static void AssertSameSpectra(List<MzmlSpectrum> expected, List<MzmlSpectrum> actual)
        {
            CollectionAssert.AreEqual(expected.Select(s => s.Id).ToList(), actual.Select(s => s.Id).ToList());
            for (int i = 0; i < expected.Count; i++)
            {
                CollectionAssert.AreEqual(expected[i].Mzs, actual[i].Mzs);
                CollectionAssert.AreEqual(expected[i].Intensities, actual[i].Intensities);
            }
        }

        /// <summary>The cluster id in a pseudo-spectrum id, "run=X window=W cluster=K".</summary>
        private static int ClusterOf(string id)
        {
            string cluster = id.Split(' ').Single(part => part.StartsWith(@"cluster=", StringComparison.Ordinal));
            return int.Parse(cluster.Substring(@"cluster=".Length), CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// --hardklor-correlation sets the correlation an envelope must reach: at 1, only envelopes
        /// that match Hardklor's model exactly remain anchors, fewer than at the default, and the
        /// isotope peaks of the others become centroid traces of their own.
        /// </summary>
        private static void HardklorCorrelationSetsTheEnvelopeSearch(PipelineSyntheticRun synthetic, string input, TempFolder folder)
        {
            string directory = folder.Path(@"traces-correlation-1");
            Directory.CreateDirectory(directory);
            var (exitCode, log) = RunQuasar(Program.ARG_INPUT, input, Program.ARG_OUTPUT, folder.Path(@"correlation.quasar.mzML"),
                Program.ARG_TRACES_ONLY, Program.ARG_SAVE_TRACES, directory, Program.ARG_HARDKLOR_CORRELATION, @"1");
            Assert.AreEqual(Program.EXIT_CODE_SUCCESS, exitCode, log);
            var traces = Enumerable.Range(0, WINDOW_TARGETS.Length).SelectMany(window => TraceFile.Read(Path.Combine(directory,
                string.Format(CultureInfo.InvariantCulture, @"synthetic-hram.w{0:D3}.traces.bin", window))).Traces).ToList();
            Assert.IsTrue(traces.Count(t => t.IsAnchor) < synthetic.Peptides.Sum(p => HramPeaks(p).Count));
            Assert.IsTrue(traces.Any(t => !t.IsAnchor));
        }

        /// <summary>A run whose instrument names no analyzer is read as an Orbitrap's: the same clusters as the full run.</summary>
        private static void AnUnnamedAnalyzerIsAnOrbitrap(TempFolder folder, List<MzmlSpectrum> full)
        {
            string input = folder.Path(@"synthetic-unnamed.mzML");
            new PipelineSyntheticRun(false, WINDOW_TARGETS, CYCLES, Peptides(true)) { NamesAnalyzer = false }.Write(input);
            Assert.AreEqual(MassAnalyzer.unknown, RunReader.Read(input).Windows[0].Scans[0].Header.Analyzer);
            string output = folder.Path(@"unnamed.quasar.mzML");
            var (exitCode, log) = RunQuasar(Program.ARG_INPUT, input, Program.ARG_OUTPUT, output);
            Assert.AreEqual(Program.EXIT_CODE_SUCCESS, exitCode, log);
            var spectra = ReadMzml(output);
            CollectionAssert.AreEqual(full.Select(s => s.Id.Replace(@"run=synthetic-hram ", @"run=synthetic-unnamed ")).ToList(),
                spectra.Select(s => s.Id).ToList());
            for (int i = 0; i < full.Count; i++)
            {
                CollectionAssert.AreEqual(full[i].Mzs, spectra[i].Mzs);
                CollectionAssert.AreEqual(full[i].Intensities, spectra[i].Intensities);
            }
        }

        /// <summary>
        /// The ion-trap run: unit resolution chosen from the analyzer, centroids linked within
        /// --mz-tolerance and templates anchored on elution peaks; clusters need 8 members, so
        /// YLYEIAR, with 7 fragments, makes none; no precursor candidates.
        /// </summary>
        [TestMethod]
        public void TestPipelineUnitResolution()
        {
            using var folder = new TempFolder();
            var synthetic = new PipelineSyntheticRun(true, WINDOW_TARGETS, CYCLES, Peptides(false));
            string input = folder.Path(@"synthetic-unit.mzML");
            synthetic.Write(input);

            // The run's shape, from its most intense traces linked as the pipeline links them.
            var traceSettings = new TraceBuilderSettings
            {
                MzTolerance = PipelineSettings.DEFAULT_UNIT_MZ_TOLERANCE,
                MinScans = QuasarPipeline.UNIT_MIN_TRACE_SCANS
            };
            var pipeline = new QuasarPipeline(new PipelineSettings { InputPath = input, Threads = 2 }, TextWriter.Null);
            var (_, cycle, fwhm) = pipeline.MeasureRunShape(RunReader.Read(input),
                new AnalyzerEnvelopeFinder(new PwizEnvelopeModel()), traceSettings, true);
            Assert.AreEqual(PipelineSyntheticRun.CYCLE_MINUTES, cycle, 1e-6);
            var (halfLeft, halfRight) = PipelineSyntheticRun.PEAK.HeightCrossings(0.5);
            Assert.AreEqual(halfRight - halfLeft, fwhm, 0.1 * (halfRight - halfLeft));

            string output = folder.Path(@"unit.quasar.mzML");
            var (exitCode, log) = RunQuasar(Program.ARG_INPUT, input, Program.ARG_OUTPUT, output);
            Assert.AreEqual(Program.EXIT_CODE_SUCCESS, exitCode, log);
            AssertLogged(log, QuasarResources.Pipeline_Unit_resolution__MS2_analyzer__0____centroids_linked_within__1__m_z__anchors_are_elution_peaks__width__2_F1__scans___clusters_need__3__members__no_precursor_tiers_,
                MassAnalyzer.ion_trap, PipelineSettings.DEFAULT_UNIT_MZ_TOLERANCE, fwhm / cycle,
                WindowClusterSettings.DEFAULT_MIN_MEMBERS_UNIT_RESOLUTION);
            AssertNotLogged(log, QuasarResources.Pipeline_MS1___0__scans_for_the_precursor_tiers___1_F0__s__);

            var spectra = ReadMzml(output);
            var clustered = synthetic.Peptides.Where(p => p.Fragments.Count >= WindowClusterSettings.DEFAULT_MIN_MEMBERS_UNIT_RESOLUTION)
                .ToList();
            Assert.AreEqual(synthetic.Peptides.Count - 1, clustered.Count);
            Assert.AreEqual(clustered.Count, spectra.Count, string.Join(Environment.NewLine, spectra));
            foreach (var peptide in clustered)
            {
                var spectrum = SpectrumOf(spectra, peptide);
                // Unit resolution keeps a fragment at its observed m/z, at whatever charge.
                AssertHoldsExactly(peptide.ToString(),
                    peptide.Fragments.Select(f => new ExpectedPeak(f.Name, f.Mz, 0, f.Area)).ToList(), spectrum,
                    _ => PipelineSyntheticRun.UNIT_JITTER);
                Assert.IsTrue(spectrum.UserParams[@"n_members"] >= WindowClusterSettings.DEFAULT_MIN_MEMBERS_UNIT_RESOLUTION);
            }

            // Anchors at unit resolution are elution peaks on centroid traces, with no charge.
            var rows = ClustersSidecarWriter.Read(QuasarPipeline.SidecarPath(output), out _);
            Assert.AreEqual(spectra.Sum(s => s.Mzs.Length), rows.Count);
            Assert.IsTrue(rows.All(r => r.Charge == 0));
            foreach (var spectrum in spectra)
                Assert.IsTrue(rows.Any(r => r.SpectrumId == spectrum.Id && r.IsAnchor), spectrum.Id);

            // No precursor tiers: no spectrum lists a candidate, and no candidate file is written; with the copies,
            // the candidate file is written, empty.
            string precursorPath = QuasarPipeline.PrecursorPath(output);
            Assert.IsFalse(File.Exists(precursorPath));
            Assert.IsTrue(spectra.All(s => s.Precursors.Count == 0));
            AssertLogged(log,
                QuasarResources.Pipeline_Listed__0__precursor_candidates_in__1__pseudo_spectra___2__of__3__clusters_have_a_candidate___4__tier_1___5__tier_2__,
                0, 0, 0, spectra.Count, 0, 0);
            var (copiesExit, copiesLog) = RunQuasar(Program.ARG_INPUT, input, Program.ARG_OUTPUT, output,
                Program.ARG_PRECURSOR_COPIES, Program.VALUE_ON);
            Assert.AreEqual(Program.EXIT_CODE_SUCCESS, copiesExit, copiesLog);
            Assert.AreEqual(0, ReadMzml(precursorPath).Count);
            AssertLogged(copiesLog,
                QuasarResources.Pipeline_Wrote__0__precursor_spectra_to__1____2__of__3__clusters_have_a_candidate___4__tier_1___5__tier_2__,
                0, precursorPath, 0, spectra.Count, 0, 0);

            // Linked within the default 0.2 Th, each fragment is one trace, an elution-peak anchor,
            // and the background makes none; within 0.02 Th, a fragment moving up to 0.075 Th
            // between scans breaks into pieces.
            var linked = UnitTraces(input, folder, null);
            var broken = UnitTraces(input, folder, @"0.02");
            for (int window = 0; window < WINDOW_TARGETS.Length; window++)
            {
                var fragments = synthetic.Peptides.Where(p => p.Window == window).SelectMany(p => p.Fragments).ToList();
                var traces = linked[window];
                Assert.AreEqual(fragments.Count, traces.Count);
                Assert.IsTrue(traces.All(t => t.IsAnchor && t.Charge == 0));
                foreach (var fragment in fragments)
                    Assert.AreEqual(1, traces.Count(t => Math.Abs(t.Mz - fragment.Mz) < PipelineSyntheticRun.UNIT_JITTER), fragment.ToString());
                Assert.IsTrue(broken[window].Count > fragments.Count);
            }

            // Told the run is high resolution, the pipeline searches no envelopes in ion-trap scans:
            // no anchors, no clusters.
            var (hramExit, hramLog) = RunQuasar(Program.ARG_INPUT, input, Program.ARG_OUTPUT, output,
                Program.ARG_RESOLUTION, @"hram");
            Assert.AreEqual(Program.EXIT_CODE_SUCCESS, hramExit, hramLog);
            AssertNotLogged(hramLog, QuasarResources.Pipeline_Unit_resolution__MS2_analyzer__0____centroids_linked_within__1__m_z__anchors_are_elution_peaks__width__2_F1__scans___clusters_need__3__members__no_precursor_tiers_);
            Assert.AreEqual(0, ReadMzml(output).Count, hramLog);
        }

        /// <summary>
        /// The traces of each window of the ion-trap run, saved by a --traces-only run linking
        /// centroids within <paramref name="mzTolerance"/> (null for the default); the run's log
        /// says it links them so.
        /// </summary>
        private static List<Trace>[] UnitTraces(string input, TempFolder folder, string mzTolerance)
        {
            string directory = folder.Path(@"unit-traces-" + (mzTolerance ?? @"default"));
            Directory.CreateDirectory(directory);
            var args = new List<string> { Program.ARG_INPUT, input, Program.ARG_OUTPUT, folder.Path(@"unit-traces.quasar.mzML"),
                Program.ARG_TRACES_ONLY, Program.ARG_SAVE_TRACES, directory };
            if (mzTolerance != null)
                args.AddRange(new[] { Program.ARG_MZ_TOLERANCE, mzTolerance });
            var (exitCode, log) = RunQuasar(args.ToArray());
            Assert.AreEqual(Program.EXIT_CODE_SUCCESS, exitCode, log);
            AssertLogged(log, QuasarResources.Pipeline_Unit_resolution__MS2_analyzer__0____centroids_linked_within__1__m_z__anchors_are_elution_peaks__width__2_F1__scans___clusters_need__3__members__no_precursor_tiers_,
                MassAnalyzer.ion_trap, mzTolerance == null
                    ? PipelineSettings.DEFAULT_UNIT_MZ_TOLERANCE
                    : double.Parse(mzTolerance, CultureInfo.InvariantCulture),
                ANY_NUMBER, WindowClusterSettings.DEFAULT_MIN_MEMBERS_UNIT_RESOLUTION);
            return Enumerable.Range(0, WINDOW_TARGETS.Length).Select(window => TraceFile.Read(Path.Combine(directory,
                string.Format(CultureInfo.InvariantCulture, @"synthetic-unit.w{0:D3}.traces.bin", window))).Traces).ToArray();
        }

        /// <summary>
        /// --features unassigned: the precursors Osprey found in this run at 1% FDR are known
        /// templates that take their fragments, so they make no cluster, and the others still do.
        /// Precursors of another run or above 1% are not known here. --features all clusters all.
        /// </summary>
        [TestMethod]
        public void TestPipelineKnownTemplates()
        {
            using var folder = new TempFolder();
            var synthetic = HramRun();
            string input = folder.Path(@"synthetic-known.mzML");
            synthetic.Write(input);
            var aefvevtk = synthetic.Peptides[0];
            var ylyeiar = synthetic.Peptides[1];
            var dlgeehfk = synthetic.Peptides[2];
            var qtalvellk = synthetic.Peptides[3];
            string otherRun = folder.Path(@"other-run.mzML");
            string blib = folder.Path(@"osprey.blib");
            PipelineBlib.Write(blib, new[]
            {
                (input, ylyeiar, 0.001),
                (otherRun, qtalvellk, 0.001),
                (input, dlgeehfk, 0.05)
            });

            string output = folder.Path(@"unassigned.quasar.mzML");
            var (exitCode, log) = RunQuasar(Program.ARG_INPUT, input, Program.ARG_OUTPUT, output, Program.ARG_OSPREY_BLIB, blib);
            Assert.AreEqual(Program.EXIT_CODE_SUCCESS, exitCode, log);
            AssertLogged(log, QuasarResources.Pipeline_Known_templates___0__Osprey_precursors_at_1__in_this_run__from__1__, 1, blib);
            var spectra = ReadMzml(output);
            Assert.AreEqual(3, spectra.Count, string.Join(Environment.NewLine, spectra));
            Assert.IsFalse(spectra.Any(s => WindowOf(s.Id) == ylyeiar.Window &&
                                            Math.Abs(s.RetentionTime - ylyeiar.Shape.Mode) < PipelineSyntheticRun.CYCLE_MINUTES));
            foreach (var peptide in new[] { aefvevtk, dlgeehfk, qtalvellk })
                AssertHoldsExactly(peptide, SpectrumOf(spectra, peptide), MZ_PPM);

            // --features all: Osprey's blib is not read, and every peptide makes a cluster.
            var (allExit, allLog) = RunQuasar(Program.ARG_INPUT, input, Program.ARG_OUTPUT, output, Program.ARG_OSPREY_BLIB, blib,
                Program.ARG_FEATURES, Program.FEATURES_ALL);
            Assert.AreEqual(Program.EXIT_CODE_SUCCESS, allExit, allLog);
            AssertNotLogged(allLog, QuasarResources.Pipeline_Known_templates___0__Osprey_precursors_at_1__in_this_run__from__1__);
            Assert.AreEqual(synthetic.Peptides.Count, ReadMzml(output).Count);

            // A blib without this run is an error the run reports.
            string otherBlib = folder.Path(@"other.blib");
            PipelineBlib.Write(otherBlib, new[] { (otherRun, qtalvellk, 0.001) });
            var (missingExit, missingLog) = RunQuasar(Program.ARG_INPUT, input, Program.ARG_OUTPUT, output,
                Program.ARG_FEATURES, Program.FEATURES_UNASSIGNED, Program.ARG_OSPREY_BLIB, otherBlib);
            Assert.AreEqual(Program.EXIT_CODE_RAN_WITH_ERRORS, missingExit, missingLog);
            AssertLogged(missingLog, QuasarResources.Program_Error__0_,
                string.Format(QuasarResources.Pipeline__0__has_no_run__1__, otherBlib, @"synthetic-known"));
        }

        /// <summary>
        /// Runs too small to measure: no MS2 windows, windows of one scan, a --windows range past
        /// the scheme, each a reported error (exit code 2); and windows with no peak to measure,
        /// which fall back to a FWHM of 4 scans. The scans without an injection time are counted
        /// once each, however often their window is built.
        /// </summary>
        [TestMethod]
        public void TestPipelineRunsTooSmall()
        {
            using var folder = new TempFolder();
            string empty = folder.Path(@"empty.mzML");
            new PipelineSyntheticRun(false, WINDOW_TARGETS, 0).Write(empty);
            AssertRanWithErrors(string.Format(QuasarResources.Pipeline_No_MS2_isolation_windows_to_process_in__0___it_has__1___, empty, 0),
                Program.ARG_INPUT, empty, Program.ARG_OUTPUT, folder.Path(@"empty.quasar.mzML"));

            string single = folder.Path(@"single.mzML");
            new PipelineSyntheticRun(false, WINDOW_TARGETS, 1, Peptides(true)).Write(single);
            string cannotMeasure = string.Format(
                QuasarResources.Pipeline_Cannot_measure_the_peak_shape_of__0___its_isolation_windows_need_at_least_2_MS2_scans_at_different_times_,
                single);
            AssertRanWithErrors(cannotMeasure, Program.ARG_INPUT, single, Program.ARG_OUTPUT, folder.Path(@"single.quasar.mzML"));
            var pipeline = new QuasarPipeline(new PipelineSettings { InputPath = single }, TextWriter.Null);
            var thrown = Assert.ThrowsException<InvalidDataException>(() => pipeline.MeasureRunShape(RunReader.Read(single),
                new AnalyzerEnvelopeFinder(new PwizEnvelopeModel()), new TraceBuilderSettings(), false));
            Assert.AreEqual(cannotMeasure, thrown.Message);
            AssertRanWithErrors(string.Format(QuasarResources.Pipeline_No_MS2_isolation_windows_to_process_in__0___it_has__1___,
                    single, WINDOW_TARGETS.Length),
                Program.ARG_INPUT, single, Program.ARG_OUTPUT, folder.Path(@"single.quasar.mzML"), Program.ARG_WINDOWS, @"5-6");

            // Background alone: nothing to measure the width on, and nothing to cluster.
            string background = folder.Path(@"background.mzML");
            var synthetic = new PipelineSyntheticRun(false, WINDOW_TARGETS, 20) { InjectionTimes = false };
            synthetic.Write(background);
            string output = folder.Path(@"background.quasar.mzML");
            var (exitCode, log) = RunQuasar(Program.ARG_INPUT, background, Program.ARG_OUTPUT, output);
            Assert.AreEqual(Program.EXIT_CODE_SUCCESS, exitCode, log);
            AssertLogged(log, QuasarResources.Pipeline_No_peak_to_measure_the_peak_width__the_FWHM_is_taken_as__0__times_the_time_between_scans_,
                QuasarPipeline.FALLBACK_FWHM_SCANS);
            double fwhm = QuasarPipeline.FALLBACK_FWHM_SCANS * PipelineSyntheticRun.CYCLE_MINUTES;
            AssertLogged(log, QuasarResources.Pipeline_Run_shape__FWHM__0_F2__s__sigma__1_F4__min__tau__2_F4__min___3_F2__s_between_scans_of_a_window,
                fwhm * 60.0, fwhm / 2.3548, 0.5 * fwhm / 2.3548, PipelineSyntheticRun.CYCLE_MINUTES * 60.0);
            AssertLogged(log, QuasarResources.Pipeline_Scans_without_injection_time__0_, synthetic.SpectrumCount);
            Assert.AreEqual(0, ReadMzml(output).Count);
        }

        private static PipelineSyntheticRun HramRun()
        {
            return new PipelineSyntheticRun(false, WINDOW_TARGETS, CYCLES, Peptides(true));
        }

        /// <summary>
        /// The peptides of the synthetic runs: two in window 0 whose apexes are 5 scans apart, one
        /// in each other window. Their fragments are heavy enough (above m/z 470 singly charged)
        /// for Hardklor to see their isotope envelopes: the M+1 of a lighter one is under a quarter
        /// of its M+0, too little for Hardklor's charge test. A doubly charged fragment is also
        /// seen singly charged, so its anchor and the singly charged one share an m/z. On the
        /// Orbitrap (<paramref name="hram"/>), DLGEEHFK's precursor also survives unfragmented in
        /// MS2, a tier 2 candidate; at unit resolution YLYEIAR has 7 fragments, one short of a cluster.
        /// </summary>
        private static PipelineSyntheticRun.Peptide[] Peptides(bool hram)
        {
            var ylyeiar = hram
                ? new[] { @"y4", @"y5", @"y6", @"b4", @"b5", @"b6", @"y6++", @"y5++" }
                : new[] { @"y4", @"y5", @"y6", @"b4", @"b5", @"b6", @"y6++" };
            return new[]
            {
                new PipelineSyntheticRun.Peptide(@"AEFVEVTK", 0, 10.40,
                    @"y4", @"y5", @"y6", @"y7", @"b6", @"b7", @"y7++", @"y6++"),
                new PipelineSyntheticRun.Peptide(@"YLYEIAR", 0, 10.40 + 5 * PipelineSyntheticRun.CYCLE_MINUTES, ylyeiar),
                new PipelineSyntheticRun.Peptide(@"DLGEEHFK", 1, 10.45,
                    @"y4", @"y5", @"y6", @"y7", @"b5", @"b6", @"y7++", @"y6++") { UnfragmentedArea = hram ? 150000.0 : 0.0 },
                new PipelineSyntheticRun.Peptide(@"QTALVELLK", 2, 10.70,
                    @"y4", @"y5", @"y6", @"y7", @"y8", @"b5", @"b6", @"b7", @"y8++", @"y7++")
            };
        }

        /// <summary>The run's cycle and FWHM, measured as the pipeline measures them, are the synthetic ones.</summary>
        private static (EmgShapePrior Prior, double Cycle, double Fwhm) RunShapeIsMeasured(string input)
        {
            var log = new StringWriter(CultureInfo.InvariantCulture);
            var pipeline = new QuasarPipeline(new PipelineSettings { InputPath = input, Threads = 2 }, log);
            var shape = pipeline.MeasureRunShape(RunReader.Read(input),
                new AnalyzerEnvelopeFinder(new PwizEnvelopeModel()), new TraceBuilderSettings(), false);
            var (prior, cycle, fwhm) = shape;
            Assert.AreEqual(PipelineSyntheticRun.CYCLE_MINUTES, cycle, 1e-6);
            var (halfLeft, halfRight) = PipelineSyntheticRun.PEAK.HeightCrossings(0.5);
            Assert.AreEqual(halfRight - halfLeft, fwhm, 0.1 * (halfRight - halfLeft));
            Assert.AreEqual(fwhm / 2.3548, prior.Sigma, 1e-9);
            Assert.AreEqual(0.5 * prior.Sigma, prior.Tau, 1e-9);
            Assert.AreEqual(string.Empty, log.ToString(), @"a measured width needs no fallback");
            return shape;
        }

        /// <summary>
        /// The full run through the command line, without group spectra and with the precursor candidates as copies
        /// in a second mzML (--post-groups off --precursor-copies on), and everything it writes; it logs the run's
        /// measured <paramref name="shape"/>.
        /// </summary>
        private static List<MzmlSpectrum> ClustersAreFoundAndWritten(PipelineSyntheticRun synthetic, string input,
            TempFolder folder, (EmgShapePrior Prior, double Cycle, double Fwhm) shape)
        {
            string output = folder.Path(@"full.quasar.mzML");
            var args = new[] { Program.ARG_INPUT_SHORT, input, Program.ARG_OUTPUT_SHORT, output, Program.ARG_THREADS, @"2",
                Program.ARG_POST_GROUPS, @"off", Program.ARG_PRECURSOR_COPIES, Program.VALUE_ON };
            var (exitCode, log) = RunQuasar(args);
            Assert.AreEqual(Program.EXIT_CODE_SUCCESS, exitCode, log);
            AssertNotLogged(log, QuasarResources.Pipeline_Post_fit_groups);
            AssertLogged(log, QuasarResources.Pipeline_Run_shape__FWHM__0_F2__s__sigma__1_F4__min__tau__2_F4__min___3_F2__s_between_scans_of_a_window,
                shape.Fwhm * 60.0, shape.Prior.Sigma, shape.Prior.Tau, shape.Cycle * 60.0);
            AssertNotLogged(log, QuasarResources.Pipeline_Scans_without_injection_time__0_);
            AssertNotLogged(log, QuasarResources.Pipeline_No_peak_to_measure_the_peak_width__the_FWHM_is_taken_as__0__times_the_time_between_scans_);
            AssertNotLogged(log, QuasarResources.Pipeline_Unit_resolution__MS2_analyzer__0____centroids_linked_within__1__m_z__anchors_are_elution_peaks__width__2_F1__scans___clusters_need__3__members__no_precursor_tiers_);
            AssertLogged(log, QuasarResources.Pipeline_MS1___0__scans_for_the_precursor_tiers___1_F0__s__, CYCLES, ANY_NUMBER);

            // One spectrum per peptide, in window then template order.
            var spectra = ReadMzml(output);
            Assert.AreEqual(synthetic.Peptides.Count, spectra.Count, string.Join(Environment.NewLine, spectra));
            foreach (var peptide in synthetic.Peptides)
            {
                var spectrum = SpectrumOf(spectra, peptide);
                AssertHoldsExactly(peptide, spectrum, MZ_PPM);
                Assert.AreEqual(WINDOW_TARGETS[peptide.Window], spectrum.Target);
                Assert.AreEqual(PipelineSyntheticRun.WINDOW_OFFSET, spectrum.LowerOffset);
                Assert.AreEqual(PipelineSyntheticRun.WINDOW_OFFSET, spectrum.UpperOffset);
                Assert.AreEqual(0, spectrum.Precursors.Count, @"no candidate in the isolation-window search");
                Assert.AreEqual(peptide.Shape.Mode, spectrum.RetentionTime, PipelineSyntheticRun.CYCLE_MINUTES);

                // The boundaries cover the peak at half height and stay within its detected elution.
                var (halfLeft, halfRight) = peptide.Shape.HeightCrossings(0.5);
                var (left, right) = peptide.Shape.HeightCrossings(0.02);
                double start = spectrum.UserParams[@"start_rt"];
                double end = spectrum.UserParams[@"end_rt"];
                Assert.IsTrue(start <= halfLeft && start >= left - PipelineSyntheticRun.CYCLE_MINUTES, @"start_rt " + start);
                Assert.IsTrue(end >= halfRight && end <= right + PipelineSyntheticRun.CYCLE_MINUTES, @"end_rt " + end);
                Assert.AreEqual(HramPeaks(peptide).Count, spectrum.UserParams[@"n_members"]);
                Assert.AreEqual(HramPeaks(peptide).Count, spectrum.UserParams[@"n_anchors"]);
                Assert.AreEqual(0.0, spectrum.UserParams[@"n_shared"]);
                Assert.AreEqual(PipelineSyntheticRun.PEAK.Sigma, spectrum.UserParams[@"emg_sigma"], 0.3 * PipelineSyntheticRun.PEAK.Sigma);
            }

            SidecarRowsAreTheMembers(output, spectra, args);
            PrecursorCandidatesAreTheTruePrecursors(synthetic, output, spectra, log);
            AssertLogged(log, QuasarResources.Pipeline_Wrote__0__pseudo_spectra_to__1____2_F0__s_in_all_, spectra.Count, output, ANY_NUMBER);
            return spectra;
        }

        /// <summary>The clusters sidecar has a row per member of every cluster, agreeing with its spectrum.</summary>
        private static void SidecarRowsAreTheMembers(string output, List<MzmlSpectrum> spectra, string[] args)
        {
            var rows = ClustersSidecarWriter.Read(QuasarPipeline.SidecarPath(output), out var metadata);
            Assert.AreEqual(@"Quasar", metadata[@"tool"]);
            Assert.AreEqual(Program.Version, metadata[@"version"]);
            Assert.AreEqual(string.Join(@" ", args), metadata[@"command_line"]);
            Assert.AreEqual(spectra.Sum(s => s.Mzs.Length), rows.Count);
            foreach (var spectrum in spectra)
            {
                var members = rows.Where(r => r.SpectrumId == spectrum.Id).OrderBy(r => r.Mz).ToList();
                Assert.AreEqual(spectrum.Mzs.Length, members.Count, spectrum.Id);
                for (int i = 0; i < members.Count; i++)
                {
                    var row = members[i];
                    Assert.AreEqual(spectrum.Mzs[i], row.Mz, 1e-9);
                    Assert.AreEqual(spectrum.Intensities[i], row.Rate, 1e-4 * row.Rate);
                    Assert.IsTrue(row.IsAnchor);
                    Assert.AreEqual(1.0, row.SharedFraction);
                    Assert.IsTrue(row.DeltaChiSquare > 0.0);
                    Assert.AreEqual(spectrum.RetentionTime, row.ApexRt, 1e-9);
                    Assert.AreEqual(spectrum.UserParams[@"start_rt"], row.StartRt, 1e-9);
                    Assert.AreEqual(spectrum.UserParams[@"end_rt"], row.EndRt, 1e-9);
                    Assert.AreEqual(WindowOf(spectrum.Id), row.Window);
                }
            }
        }

        /// <summary>
        /// Every cluster has a tier 1 candidate, its peptide's precursor at charge 2 from the MS1
        /// envelope, on a copy of its spectrum; the cluster whose precursor also survives
        /// unfragmented in MS2 has a tier 2 candidate too, on a copy without that member's peak.
        /// Every copy has an id of its own.
        /// </summary>
        private static void PrecursorCandidatesAreTheTruePrecursors(PipelineSyntheticRun synthetic, string output,
            List<MzmlSpectrum> spectra, string log)
        {
            string precursorPath = QuasarPipeline.PrecursorPath(output);
            var withPrecursors = ReadMzml(precursorPath);
            int tier2Count = synthetic.Peptides.Count(p => p.UnfragmentedArea > 0.0);
            Assert.AreEqual(1, tier2Count);
            Assert.AreEqual(spectra.Count + tier2Count, withPrecursors.Count);
            Assert.AreEqual(withPrecursors.Count, withPrecursors.Select(s => s.Id).Distinct().Count(),
                string.Join(Environment.NewLine, withPrecursors.Select(s => s.Id)));
            foreach (var peptide in synthetic.Peptides)
            {
                var cluster = SpectrumOf(spectra, peptide);
                var copies = withPrecursors.Where(s => s.Id.StartsWith(cluster.Id + @" ", StringComparison.Ordinal)).ToList();
                Assert.AreEqual(peptide.UnfragmentedArea > 0.0 ? 2 : 1, copies.Count, cluster.Id);
                for (int tier = 1; tier <= copies.Count; tier++)
                {
                    var copy = copies[tier - 1];
                    var candidate = copy.Precursors.Single();
                    Assert.AreEqual(peptide.PrecursorMz, candidate.Mz, peptide.PrecursorMz * MZ_PPM * 1e-6);
                    Assert.AreEqual(2, candidate.Charge);
                    Assert.AreEqual(QuasarPipeline.CandidateId(cluster.Id, new PrecursorCandidate(candidate.Mz, 2, tier)), copy.Id);
                }

                // Tier 1 carries every member; tier 2 all but the unfragmented precursor.
                CollectionAssert.AreEqual(cluster.Mzs, copies[0].Mzs);
                if (copies.Count == 2)
                {
                    double unfragmented = peptide.PrecursorMass + TraceBuilder.PROTON;
                    CollectionAssert.AreEqual(cluster.Mzs.Where(mz => Ppm(mz, unfragmented) >= MZ_PPM).ToArray(), copies[1].Mzs);
                    Assert.AreEqual(cluster.Mzs.Length - 1, copies[1].Mzs.Length);
                }
            }

            AssertLogged(log,
                QuasarResources.Pipeline_Wrote__0__precursor_spectra_to__1____2__of__3__clusters_have_a_candidate___4__tier_1___5__tier_2__,
                withPrecursors.Count, precursorPath, spectra.Count, spectra.Count, spectra.Count, tier2Count);
        }

        /// <summary>--windows reads and clusters only those windows, numbered as in the full scheme.</summary>
        private static void WindowsSubsetIsProcessed(PipelineSyntheticRun synthetic, string input, TempFolder folder,
            List<MzmlSpectrum> full)
        {
            string output = folder.Path(@"subset.quasar.mzML");
            var (exitCode, log) = RunQuasar(Program.ARG_INPUT, input, Program.ARG_OUTPUT, output, Program.ARG_WINDOWS, @"1-2");
            Assert.AreEqual(Program.EXIT_CODE_SUCCESS, exitCode, log);
            AssertLogged(log, QuasarResources.Pipeline_Read__0__MS1_and__1__MS2_spectra_in__2__isolation_windows___3_F0__s_,
                CYCLES, 2 * CYCLES, 2, ANY_NUMBER);
            var subset = ReadMzml(output);
            var expected = full.Where(s => WindowOf(s.Id) >= 1).ToList();
            CollectionAssert.AreEqual(expected.Select(s => s.Id).ToList(), subset.Select(s => s.Id).ToList());
            foreach (var peptide in synthetic.Peptides.Where(p => p.Window >= 1))
                AssertHoldsExactly(peptide, SpectrumOf(subset, peptide), MZ_PPM);
        }

        /// <summary>--traces-only --save-traces writes each window's traces, and no spectra, sidecar or candidates.</summary>
        private static void TracesOnlyWritesTracesAndNoSpectra(PipelineSyntheticRun synthetic, string input, TempFolder folder)
        {
            string output = folder.Path(@"traces.quasar.mzML");
            string tracesDirectory = folder.Path(@"traces");
            Directory.CreateDirectory(tracesDirectory);
            var (exitCode, log) = RunQuasar(Program.ARG_INPUT, input, Program.ARG_OUTPUT, output,
                Program.ARG_TRACES_ONLY, Program.ARG_SAVE_TRACES, tracesDirectory);
            Assert.AreEqual(Program.EXIT_CODE_SUCCESS, exitCode, log);
            Assert.AreEqual(0, ReadMzml(output).Count);
            AssertNotLogged(log, QuasarResources.Pipeline_Post_fit_groups);
            Assert.IsFalse(File.Exists(QuasarPipeline.SidecarPath(output)));
            Assert.IsFalse(File.Exists(QuasarPipeline.PrecursorPath(output)));
            var files = Directory.GetFiles(tracesDirectory).Select(Path.GetFileName).OrderBy(f => f).ToArray();
            CollectionAssert.AreEqual(new[] { @"synthetic-hram.w000.traces.bin", @"synthetic-hram.w001.traces.bin",
                @"synthetic-hram.w002.traces.bin" }, files);
            for (int window = 0; window < WINDOW_TARGETS.Length; window++)
            {
                var (target, lower, upper, rt, exposure, traces) = TraceFile.Read(Path.Combine(tracesDirectory, files[window]));
                Assert.AreEqual(WINDOW_TARGETS[window], target);
                Assert.AreEqual(PipelineSyntheticRun.WINDOW_OFFSET, lower);
                Assert.AreEqual(PipelineSyntheticRun.WINDOW_OFFSET, upper);
                Assert.AreEqual(CYCLES, rt.Length);
                for (int cycle = 0; cycle < CYCLES; cycle++)
                    Assert.AreEqual(synthetic.Ms2Time(cycle, window), rt[cycle], 1e-9);
                // Each scan's exposure is its injection time in seconds.
                Assert.IsTrue(exposure.All(s => Math.Abs(s - PipelineSyntheticRun.MS2_INJECTION_MS / 1000.0) < 1e-9));
                // One anchor per fragment (and unfragmented precursor), at its charge, and nothing
                // from the background.
                var expected = synthetic.Peptides.Where(p => p.Window == window).SelectMany(HramPeaks).ToList();
                Assert.AreEqual(expected.Count, traces.Count);
                Assert.IsTrue(traces.All(t => t.IsAnchor));
                foreach (var peak in expected)
                    Assert.AreEqual(1, traces.Count(t => t.Charge == peak.Charge && Ppm(t.Mz, peak.Mz) < MZ_PPM), peak.Name);
            }
        }

        /// <summary>The spectrum of the cluster at <paramref name="peptide"/>'s apex in its window.</summary>
        private static MzmlSpectrum SpectrumOf(IEnumerable<MzmlSpectrum> spectra, PipelineSyntheticRun.Peptide peptide)
        {
            var matches = spectra.Where(s => WindowOf(s.Id) == peptide.Window &&
                                             Math.Abs(s.RetentionTime - peptide.Shape.Mode) < 2 * PipelineSyntheticRun.CYCLE_MINUTES)
                .ToList();
            Assert.AreEqual(1, matches.Count, @"clusters at " + peptide);
            return matches[0];
        }

        /// <summary>
        /// The members of the peptide's cluster on the Orbitrap: each fragment's anchor at its
        /// singly charged monoisotopic m/z, and the anchor of an unfragmented precursor at the
        /// peptide's, with their charges and areas.
        /// </summary>
        private static List<ExpectedPeak> HramPeaks(PipelineSyntheticRun.Peptide peptide)
        {
            var peaks = peptide.Fragments.Select(f => new ExpectedPeak(f.Name, f.SinglyChargedMz, f.Charge, f.Area)).ToList();
            if (peptide.UnfragmentedArea > 0.0)
            {
                peaks.Add(new ExpectedPeak(@"unfragmented", peptide.PrecursorMass + TraceBuilder.PROTON, 2,
                    peptide.UnfragmentedArea));
            }

            return peaks;
        }

        /// <summary>
        /// The spectrum's peaks are the peptide's (<see cref="HramPeaks"/>), each at its m/z within
        /// <paramref name="ppm"/> and its apex rate within 10%, and nothing else. A fragment seen
        /// at two charges has two peaks at one m/z, told apart by their rates.
        /// </summary>
        private static void AssertHoldsExactly(PipelineSyntheticRun.Peptide peptide, MzmlSpectrum spectrum, double ppm)
        {
            AssertHoldsExactly(peptide.ToString(), HramPeaks(peptide), spectrum, mz => ppm * 1e-6 * mz);
        }

        /// <summary>
        /// The spectrum's peaks are the <paramref name="expected"/> ones, each at its m/z (within
        /// <paramref name="toleranceOf"/> it), and nothing else. Their intensities are apex rates in ions per
        /// second (<see cref="ApexRate"/>): each peak's ratio to its true apex rate is within 10% of the
        /// spectrum's median ratio, and that median within 15% of 1. The absolute scale is looser because a
        /// cluster's height is its template's, the run's shape, whose width is measured on peaks sampled about
        /// 4 times across: the half-height width interpolated between samples reads about 10% wide, so every
        /// apex rate of the run is about 10% low by the same factor, and their ratios are unaffected.
        /// </summary>
        private static void AssertHoldsExactly(string peptide, IReadOnlyList<ExpectedPeak> expected, MzmlSpectrum spectrum,
            Func<double, double> toleranceOf)
        {
            Assert.AreEqual(expected.Count, spectrum.Mzs.Length, peptide + @": " + spectrum);
            var unused = Enumerable.Range(0, spectrum.Mzs.Length).ToList();
            var ratios = new List<(string Name, double Ratio)>();
            foreach (var expectedPeak in expected)
            {
                double rate = ApexRate(expectedPeak.Area);
                var peak = unused.Where(i => Math.Abs(spectrum.Mzs[i] - expectedPeak.Mz) < toleranceOf(expectedPeak.Mz))
                    .OrderBy(i => Math.Abs(spectrum.Intensities[i] - rate))
                    .Cast<int?>()
                    .FirstOrDefault();
                Assert.IsNotNull(peak, peptide + @" " + expectedPeak.Name + @": " + spectrum);
                ratios.Add((expectedPeak.Name, spectrum.Intensities[peak.Value] / rate));
                unused.Remove(peak.Value);
            }

            double scale = QuasarPipeline.Median(ratios.Select(r => r.Ratio).ToList());
            Assert.AreEqual(1.0, scale, 0.15, peptide + @" scale");
            foreach (var (name, ratio) in ratios)
                Assert.AreEqual(scale, ratio, 0.1 * scale, peptide + @" " + name);
        }

        private static double Ppm(double mz, double expected)
        {
            return Math.Abs(mz - expected) / expected * 1e6;
        }

        /// <summary>The window index in a pseudo-spectrum id, "run=X window=W cluster=K".</summary>
        private static int WindowOf(string id)
        {
            string window = id.Split(' ').Single(part => part.StartsWith(@"window=", StringComparison.Ordinal));
            return int.Parse(window.Substring(@"window=".Length), CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Asserts the log has the line <paramref name="format"/> gives with <paramref name="args"/>,
        /// as the pipeline writes it to an invariant-culture log; an <see cref="ANY_NUMBER"/> argument
        /// matches any number.
        /// </summary>
        private static void AssertLogged(string log, string format, params object[] args)
        {
            string line = string.Format(CultureInfo.InvariantCulture, format, args);
            string pattern = string.Join(@"[0-9.]+", line.Split(NumberPlaceholder.TEXT).Select(Regex.Escape));
            Assert.IsTrue(Regex.IsMatch(log, @"^" + pattern + @"\r?$", RegexOptions.Multiline), line + Environment.NewLine + log);
        }

        /// <summary>Asserts no line of the log comes from <paramref name="format"/>, whatever its arguments.</summary>
        private static void AssertNotLogged(string log, string format)
        {
            string pattern = string.Join(@".*", Regex.Split(format, @"\{\d+(?::[^}]*)?\}").Select(Regex.Escape));
            Assert.IsFalse(Regex.IsMatch(log, @"^" + pattern + @"\r?$", RegexOptions.Multiline), format + Environment.NewLine + log);
        }

        /// <summary>Stands for a number in an expected log line: <see cref="AssertLogged"/> matches any number there.</summary>
        private sealed class NumberPlaceholder : IFormattable
        {
            public const string TEXT = @"<number>";

            public string ToString(string format, IFormatProvider formatProvider)
            {
                return TEXT;
            }
        }

        /// <summary>Runs the command line and asserts it ran with errors, reporting <paramref name="message"/>.</summary>
        private static void AssertRanWithErrors(string message, params string[] args)
        {
            var (exitCode, log) = RunQuasar(args);
            Assert.AreEqual(Program.EXIT_CODE_RAN_WITH_ERRORS, exitCode, log);
            AssertLogged(log, QuasarResources.Program_Error__0_, message);
        }

        /// <summary>Runs the command line; its log (the error writer) in the invariant culture.</summary>
        private static (int ExitCode, string Log) RunQuasar(params string[] args)
        {
            var output = new StringWriter(CultureInfo.InvariantCulture);
            var log = new StringWriter(CultureInfo.InvariantCulture);
            int exitCode = Program.Run(args, output, log);
            Assert.AreEqual(string.Empty, output.ToString());
            return (exitCode, log.ToString());
        }

        /// <summary>The spectra of an mzML file, read with pwiz-sharp.</summary>
        private static List<MzmlSpectrum> ReadMzml(string path)
        {
            using var msData = new MSData();
            ReaderList.Default.Read(path, msData);
            var list = msData.Run.SpectrumList;
            var spectra = new List<MzmlSpectrum>();
            if (list == null)
                return spectra;
            for (int i = 0; i < list.Count; i++)
                spectra.Add(new MzmlSpectrum(list.GetSpectrum(i, true)));
            return spectra;
        }

        /// <summary>A peak a pseudo-spectrum should hold: what it is, its m/z and charge, and its area (rate integrated over seconds).</summary>
        private sealed record ExpectedPeak(string Name, double Mz, int Charge, double Area);

        /// <summary>The apex rate (ions per second) of a synthetic peak whose rate integrates to <paramref name="area"/> over seconds.</summary>
        private static double ApexRate(double area)
        {
            var peak = PipelineSyntheticRun.PEAK;
            return area / ClusterMember.SECONDS_PER_MINUTE * peak.Density(peak.Mode);
        }

        /// <summary>What the tests check of a spectrum read back from mzML.</summary>
        private sealed class MzmlSpectrum
        {
            public MzmlSpectrum(Pwiz.Data.MsData.Spectra.Spectrum spectrum)
            {
                Id = spectrum.Id;
                RetentionTime = spectrum.ScanList.Scans.Single().CvParam(CVID.MS_scan_start_time).ValueAs<double>();
                var precursors = spectrum.Precursors;
                var window = precursors.First().IsolationWindow;
                Target = window.CvParam(CVID.MS_isolation_window_target_m_z).ValueAs<double>();
                LowerOffset = window.CvParam(CVID.MS_isolation_window_lower_offset).ValueAs<double>();
                UpperOffset = window.CvParam(CVID.MS_isolation_window_upper_offset).ValueAs<double>();
                Precursors = precursors.SelectMany(p => p.SelectedIons)
                    .Select(ion => (ion.CvParam(CVID.MS_selected_ion_m_z).ValueAs<double>(),
                        ion.CvParam(CVID.MS_charge_state).ValueAs<int>()))
                    .ToList();
                Mzs = spectrum.GetMZArray()?.Data.ToArray() ?? Array.Empty<double>();
                Intensities = spectrum.GetIntensityArray()?.Data.ToArray() ?? Array.Empty<double>();
                UserParams = spectrum.Params.UserParams.ToDictionary(p => p.Name, p => p.ValueAs<double>());
            }

            public string Id { get; }
            public double RetentionTime { get; }
            public double Target { get; }
            public double LowerOffset { get; }
            public double UpperOffset { get; }
            public List<(double Mz, int Charge)> Precursors { get; }
            public double[] Mzs { get; }
            public double[] Intensities { get; }
            public Dictionary<string, double> UserParams { get; }

            public override string ToString()
            {
                return string.Format(CultureInfo.InvariantCulture, @"{0} at {1:F3}: {2}", Id, RetentionTime,
                    string.Join(@" ", Mzs.Zip(Intensities, (mz, intensity) =>
                        string.Format(CultureInfo.InvariantCulture, @"{0:F4}:{1:F1}", mz, intensity))));
            }
        }

        /// <summary>A temporary folder, deleted with everything in it.</summary>
        private sealed class TempFolder : IDisposable
        {
            private readonly string _path = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                @"quasar-pipeline-" + Guid.NewGuid().ToString(@"N"));

            public TempFolder()
            {
                Directory.CreateDirectory(_path);
            }

            public string Path(string name)
            {
                return System.IO.Path.Combine(_path, name);
            }

            public void Dispose()
            {
                Directory.Delete(_path, true);
            }
        }
    }
}
