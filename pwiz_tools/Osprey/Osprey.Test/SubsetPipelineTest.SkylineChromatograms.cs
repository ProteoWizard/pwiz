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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using System.Xml.Serialization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.BiblioSpec.IO;
using pwiz.Common.CommandLine;
using pwiz.Common.SystemUtil;
using pwiz.Osprey.Chromatography;
using pwiz.Osprey.Core;
using pwiz.Osprey.IO;
using pwiz.Osprey.Scoring;
using pwiz.Osprey.Tasks;
using pwiz.Skyline;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Results;

namespace pwiz.Osprey.Test
{
    public partial class SubsetPipelineTest
    {
        private const string SKYLINE_DOCUMENT = @"skyline.sky";

        /// <summary>
        /// Skyline, extracting with the settings in Osprey's library, gets the same chromatograms as
        /// Osprey's own extraction code, on unit resolution data whose MS2 offset changes with m/z.
        /// </summary>
        [TestMethod, DoNotParallelize]
        public void TestSkylineChromatogramsUnit()
        {
            var inputs = WriteShiftedInputs(@"skyline-unit-data", mz => -0.20 - 0.0005 * (mz - 400.0));
            string workDir = CreateDir(@"skyline-unit");
            RunOsprey(Ms2OffsetArgs(inputs, workDir), Verifier(false));
            Assert.IsTrue(LoadMs2Calibration(inputs[0], workDir).HasOffsetCurve);
            VerifySkylineChromatograms(inputs, workDir, Path.Combine(_dataDir, LIBRARY_FILE), false);
        }

        /// <summary>
        /// Skyline, extracting with the settings in Osprey's library, gets the same MS1 and MS2
        /// chromatograms as Osprey's own extraction code on high resolution data.
        /// </summary>
        [TestMethod, DoNotParallelize]
        public void TestSkylineChromatogramsHram()
        {
            string dataDir = ExtractAstral();
            var inputs = ASTRAL_RUN_NAMES.Select(run => Path.Combine(dataDir, run + MZML_EXTENSION)).ToArray();
            string workDir = CreateDir(@"skyline-hram");
            string library = Path.Combine(dataDir, ASTRAL_LIBRARY_FILE);
            RunOsprey(InputArgs(inputs).Concat(new[]
            {
                OspreyCommandArgs.ARG_LIBRARY.ArgumentText, library,
                OspreyCommandArgs.ARG_OUTPUT.ArgumentText, Path.Combine(workDir, BLIB_FILE),
                OspreyCommandArgs.ARG_WORK_DIR.ArgumentText, workDir,
                OspreyCommandArgs.ARG_RESOLUTION.ArgumentText, @"hram",
                OspreyCommandArgs.ARG_THREADS.ArgumentText, @"4"
            }).ToArray(), Verifier(false));
            VerifySkylineChromatograms(inputs, workDir, library, true);
        }

        private static void VerifySkylineChromatograms(string[] inputs, string workDir, string libraryPath, bool hram)
        {
            var configured = hram ? FragmentToleranceConfig.Hram(10) : FragmentToleranceConfig.UnitResolution(FRAGMENT_TOLERANCE_TH);
            var entries = new DiannTsvLoader(configured).Load(libraryPath);
            string docPath = Path.Combine(workDir, SKYLINE_DOCUMENT);
            WriteSkylineDocument(docPath, entries, hram);
            var args = new List<string>
            {
                @"--in=" + docPath, @"--save",
                @"--add-library-name=osprey", @"--add-library-path=" + Path.Combine(workDir, BLIB_FILE)
            };
            args.AddRange(inputs.Select(input => @"--import-file=" + input));
            var output = new StringWriter();
            Assert.AreEqual(0, RunSkyline(args.ToArray(), output), output.ToString());

            using var docStream = File.OpenRead(docPath);
            var document = (SrmDocument)new XmlSerializer(typeof(SrmDocument)).Deserialize(docStream);
            var loadMonitor = new DefaultFileLoadMonitor(new SilentProgressMonitor());
            var cache = ChromatogramCache.Load(Path.ChangeExtension(docPath, ChromatogramCache.EXT), new ProgressStatus(), loadMonitor, document);
            try
            {
                var problems = new List<string>();
                int pointCount = inputs.Sum(input => CompareRun(input, workDir, entries, configured, hram, document, cache, problems));
                Assert.AreNotEqual(0, pointCount);
                Assert.AreEqual(0, problems.Count, string.Format(@"{0} of {1} points differ:{2}{3}", problems.Count, pointCount,
                    Environment.NewLine, string.Join(Environment.NewLine, problems.Take(40))));
            }
            finally
            {
                cache.ReadStream.CloseStream();
            }
        }

        /// <summary>
        /// Runs Skyline's command line, and then restores the settings for the whole process that it
        /// replaces with its own, since the other tests need Osprey's.
        /// </summary>
        private static int RunSkyline(string[] args, TextWriter output)
        {
            var argUsage = ArgUsage.Current;
            var isErrorMessage = CommandStatusWriter.IsErrorMessage;
            var exceptionReporter = CommonActionUtil.ExceptionReporter;
            try
            {
                return CommandLineProgram.Run(args, output);
            }
            finally
            {
                ArgUsage.Install(argUsage);
                CommandStatusWriter.IsErrorMessage = isErrorMessage;
                CommonActionUtil.ExceptionReporter = exceptionReporter;
            }
        }

        private static int CompareRun(string input, string workDir, List<LibraryEntry> entries, FragmentToleranceConfig configured,
            bool hram, SrmDocument document, ChromatogramCache cache, List<string> problems)
        {
            var calibration = CalibrationIO.LoadCalibration(CalibrationIO.CalibrationPathForInput(input, workDir));
            var ms2Calibration = calibration.Ms2Calibration.ToResult();
            var ms1Calibration = calibration.Ms1Calibration.ToResult();
            var spectra = SpectrumFileReader.LoadAllSpectra(input);
            var index = SpectraWindowIndex.FromSpectra(spectra.Ms2Spectra, spectra.Ms1Spectra);
            var raw = index.LoadWindow(index.WindowKeysInFileOrder.Single());
            var rawMzs = raw.Select(spectrum => spectrum.Mzs.ToArray()).ToList();
            var windowSpectra = new StreamingWindowSpectraProvider(index, ms2Calibration)
                .GetCalibratedWindow(index.WindowKeysInFileOrder.Single());
            var times = windowSpectra.Select(spectrum => spectrum.RetentionTime).ToArray();
            var config = new OspreyConfig { FragmentTolerance = FragmentMassErrorWriter.SearchTolerance(ms2Calibration, configured) };
            var chromatogramSet = document.Settings.MeasuredResults.Chromatograms
                .Single(set => set.MSDataFilePaths.Any(path => path.GetFileName() == Path.GetFileName(input)));
            var reported = ReadReportedPrecursors(Path.Combine(workDir, BLIB_FILE));
            Assert.AreNotEqual(0, reported.Count);
            var entriesByKey = entries.ToLookup(entry => (entry.Sequence, (int)entry.Charge));

            int pointCount = 0;
            int comparedReported = 0;
            foreach (var nodePep in document.Molecules)
            {
                foreach (var nodeGroup in nodePep.TransitionGroups)
                {
                    var entry = entriesByKey[(nodePep.Peptide.Sequence, nodeGroup.PrecursorCharge)].First();
                    if (reported.Contains((entry.Sequence, entry.Charge)))
                        comparedReported++;
                    else
                        UseCalculatedMzs(entry, nodeGroup);
                    config.Scoring = new ScoringSettings(entry.Fragments.Count, null, false, null, null, false);
                    var xics = TopFragmentExtractor.ExtractFragmentXics(entry, windowSpectra, times, 0, times.Length - 1, config);
                    var groupInfo = cache.LoadChromatogramInfos(nodePep, nodeGroup, 0.001f, chromatogramSet)
                        .Single(info => info.FilePath.GetFileName() == Path.GetFileName(input));
                    foreach (var nodeTran in nodeGroup.Transitions)
                    {
                        string name = string.Format(CultureInfo.InvariantCulture, @"{0}+{1} {2}+{3}", entry.Sequence, entry.Charge,
                            nodeTran.FragmentIonName, nodeTran.Transition.Charge);
                        var chromatogram = groupInfo.GetTransitionInfo(nodeTran, 0.001f, TransformChrom.raw).TimeIntensities;
                        if (nodeTran.IsMs1)
                        {
                            pointCount += ComparePoints(name, chromatogram, spectra.Ms1Spectra.Select(spectrum => spectrum.RetentionTime).ToArray(),
                                spectra.Ms1Spectra.Select(spectrum => OspreyMs1Intensity(spectrum, entry.PrecursorMz, ms1Calibration)).ToArray(),
                                i => string.Format(CultureInfo.InvariantCulture, @"library m/z {0:R} Skyline m/z {1:R}", entry.PrecursorMz, nodeTran.Mz.Value), problems);
                            continue;
                        }
                        int fragmentIndex = Enumerable.Range(0, entry.Fragments.Count).First(i => IsSameIon(entry.Fragments[i].Annotation, nodeTran.Transition));
                        double libraryMz = entry.Fragments[fragmentIndex].Mz;
                        double tolerance = config.FragmentTolerance.ToleranceDa(libraryMz);
                        pointCount += ComparePoints(name, chromatogram, times, xics.Single(xic => xic.FragmentIndex == fragmentIndex).Intensities, i =>
                        {
                            var near = Enumerable.Range(0, rawMzs[i].Length).Where(k => Math.Abs(windowSpectra[i].Mzs[k] - libraryMz) < 1.3 * tolerance)
                                .Select(k => string.Format(CultureInfo.InvariantCulture, @"[{0:F5} -> {1:F5}: {2}]", rawMzs[i][k], windowSpectra[i].Mzs[k], windowSpectra[i].Intensities[k]));
                            return string.Format(CultureInfo.InvariantCulture, @"library m/z {0:R} Skyline m/z {1:R} tolerance {2:F5} offset {3:F5} {4}",
                                libraryMz, nodeTran.Mz.Value, tolerance, ms2Calibration.OffsetAt(libraryMz), string.Join(@" ", near));
                        }, problems);
                    }
                }
            }
            Assert.AreEqual(reported.Count, comparedReported);
            return pointCount;
        }

        private static HashSet<(string, int)> ReadReportedPrecursors(string blibPath)
        {
            using var reader = new BlibReader(blibPath);
            return reader.ReadSpectra(false).Select(spectrum => (spectrum.PeptideSeq, spectrum.PrecursorCharge)).ToHashSet();
        }

        /// <summary>
        /// Osprey's library does not have the m/z values of a precursor that it did not report, so
        /// Skyline uses those it calculates.
        /// </summary>
        private static void UseCalculatedMzs(LibraryEntry entry, TransitionGroupDocNode nodeGroup)
        {
            entry.PrecursorMz = nodeGroup.PrecursorMz.Value;
            entry.Fragments = entry.Fragments.Select(fragment =>
            {
                fragment.Mz = nodeGroup.Transitions.First(nodeTran => IsSameIon(fragment.Annotation, nodeTran.Transition)).Mz.Value;
                return fragment;
            }).ToArray();
        }

        private static int ComparePoints(string name, TimeIntensities chromatogram, double[] times, double[] intensities,
            Func<int, string> describe, List<string> problems)
        {
            CollectionAssert.AreEqual(times.Select(time => (float)time).ToArray(), chromatogram.Times.ToArray(), name);
            for (int i = 0; i < times.Length; i++)
            {
                if (chromatogram.Intensities[i] != (float)intensities[i])
                {
                    problems.Add(string.Format(CultureInfo.InvariantCulture, @"{0} at {1:F4}: Osprey {2} Skyline {3} {4}", name, times[i],
                        intensities[i], chromatogram.Intensities[i], describe(i)));
                }
            }
            return times.Length;
        }

        private static double OspreyMs1Intensity(MS1Spectrum spectrum, double precursorMz, MzCalibrationResult calibration)
        {
            double searchMz = calibration.Calibrated ? precursorMz * (1.0 + calibration.Mean / 1e6) : precursorMz;
            return spectrum.FindPeakPpm(searchMz, MzCalibration.Ms1TolerancePpm(calibration))?.Intensity ?? 0;
        }

        private static bool IsSameIon(FragmentAnnotation annotation, Transition transition)
        {
            return annotation.IonType.Label() == transition.IonType.ToString() && annotation.Ordinal == transition.Ordinal &&
                   annotation.Charge == transition.Charge;
        }

        /// <summary>
        /// Writes a document with every precursor of the library and all of its fragments. The only
        /// modification in the subset libraries is carbamidomethyl cysteine.
        /// </summary>
        private static void WriteSkylineDocument(string path, IEnumerable<LibraryEntry> entries, bool hram)
        {
            var peptides = entries.GroupBy(entry => entry.Sequence).Select(peptide => new XElement(@"peptide",
                new XAttribute(@"sequence", peptide.Key), new XAttribute(@"auto_manage_children", false),
                peptide.OrderBy(entry => entry.Charge).Select(entry => new XElement(@"precursor",
                    new XAttribute(@"charge", entry.Charge), new XAttribute(@"auto_manage_children", false),
                    hram ? new XElement(@"transition", new XAttribute(@"fragment_type", @"precursor"), PrecursorMz(entry)) : null,
                    entry.Fragments.Select(fragment => new XElement(@"transition",
                        new XAttribute(@"fragment_type", fragment.Annotation.IonType.Label()),
                        new XAttribute(@"fragment_ordinal", fragment.Annotation.Ordinal),
                        new XAttribute(@"product_charge", fragment.Annotation.Charge), PrecursorMz(entry)))))));
            var document = XElement.Parse(SKYLINE_SETTINGS);
            if (hram)
            {
                document.Descendants(@"transition_full_scan").Single().Add(new XAttribute(@"precursor_isotopes", @"Count"),
                    new XAttribute(@"precursor_isotope_filter", 1), new XAttribute(@"precursor_mass_analyzer", @"centroided"),
                    new XAttribute(@"precursor_res", 10));
            }
            document.Add(new XElement(@"peptide_list", new XAttribute(@"label_name", @"peptides"),
                new XAttribute(@"auto_manage_children", false), peptides));
            document.Save(path);

            // Skyline cannot save a transition that it read from an empty element
            static XElement PrecursorMz(LibraryEntry entry)
            {
                return new XElement(@"precursor_mz", entry.PrecursorMz);
            }
        }

        private const string SKYLINE_SETTINGS = @"<srm_settings format_version='21.1'>
  <settings_summary name='Default'>
    <peptide_settings>
      <enzyme name='Trypsin' cut='KR' no_cut='P' sense='C' />
      <peptide_modifications max_variable_mods='3' max_neutral_losses='1'>
        <static_modifications>
          <static_modification name='Carbamidomethyl (C)' aminoacid='C' formula='H3C2NO' unimod_id='4' short_name='CAM' />
        </static_modifications>
      </peptide_modifications>
    </peptide_settings>
    <transition_settings>
      <transition_prediction precursor_mass_type='Monoisotopic' fragment_mass_type='Monoisotopic' optimize_by='None' />
      <transition_filter precursor_charges='1,2,3,4,5' product_charges='1,2' fragment_types='y,b,p' fragment_range_first='ion 1' fragment_range_last='last ion' precursor_mz_window='0' auto_select='true' />
      <transition_instrument min_mz='50' max_mz='2000' mz_match_tolerance='0.001' />
      <transition_full_scan acquisition_method='DIA' product_mass_analyzer='centroided' product_res='10' use_library_extraction_parameters='true'>
        <isolation_scheme name='Results only' />
      </transition_full_scan>
    </transition_settings>
  </settings_summary>
</srm_settings>";
    }
}
