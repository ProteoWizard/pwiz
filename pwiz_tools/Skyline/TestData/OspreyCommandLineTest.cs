/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.CarafeSharp.Proteome;
using pwiz.Common.SystemUtil;
using pwiz.Skyline;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Util;
using pwiz.Skyline.Util.Extensions;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestData
{
    /// <summary>
    /// The pipeline a workflow manager runs on a computer with no display, as two programs started
    /// from a command line: Osprey predicts a library from a protein FASTA and searches three DIA
    /// runs with it, writing its results as the document library of a Skyline document that does
    /// not exist yet, and SkylineCmd makes that document, adds the library's peptides under the
    /// FASTA's proteins, imports the runs and exports a report. It reaches the document
    /// TestFunctional's OspreySearchTest reaches through the Osprey Search wizard, on the same data.
    /// A second test takes the SkylineCmd half from DIA-NN's results on that data, which BlibBuild
    /// makes into the document library.
    /// </summary>
    [TestClass]
    public class OspreyCommandLineTest : AbstractUnitTestEx
    {
        /// <summary>
        /// Names a local Osprey to test against. Without it the test looks for an Osprey build beside
        /// the Skyline source, and on Windows then downloads a build from TeamCity.
        /// </summary>
        public const string ENV_OSPREY_EXE = @"SKYLINE_TEST_OSPREY_EXE";

        private const string DOCUMENT_NAME = "OspreyCommandLineTest.sky";
        private const string REPORT_NAME = "OspreyCommandLineTest.csv";
        private const string DIANN_DOCUMENT_NAME = "DiannCommandLineTest.sky";
        private const string DIANN_REPORT_NAME = "DiannCommandLineTest.csv";
        private const string FASTA_NAME = "stellar-subset-proteins.fasta";
        private const string REPORT_DEFINITION_NAME = "OspreyCommandLineTest.skyr";
        // The columns of Skyline's own Peptide Quantification report
        private const string REPORT_TITLE = "Pipeline Peptide Quantification";
        private const string REPORT_DEFINITION = @"<views>
  <view name='" + REPORT_TITLE + @"' rowsource='pwiz.Skyline.Model.Databinding.Entities.Peptide' sublist='Results!*'>
    <column name='' />
    <column name='Protein' />
    <column name='ModifiedSequence' />
    <column name='StandardType' />
    <column name='InternalStandardConcentration' />
    <column name='ConcentrationMultiplier' />
    <column name='NormalizationMethod' />
    <column name='CalibrationCurve' />
    <column name='Note' />
  </view>
</views>";
        private const int RUN_COUNT = 3;
        private const double PRODUCT_RESOLUTION = 0.7;

        // Carafe's numbers for trypsin and for Carbamidomethyl (C), as the wizard gives them for a default document
        private const int CARAFE_ENZYME_TRYPSIN = 1;
        private const int CARAFE_MOD_CARBAMIDOMETHYL_C = 1;
        private const int OSPREY_NCE = 30;

        [TestMethod, NoParallelTesting(TestExclusionReason.RESOURCE_INTENSIVE)]
        public void TestOspreyCommandLine()
        {
            string ospreyPath = FindOsprey();
            if (ospreyPath == null)
                return;

            TestFilesDir = new TestFilesDir(TestContext, @"TestFunctional\OspreySearchTest.zip");
            string docPath = TestFilesDir.GetTestPath(DOCUMENT_NAME);
            string docLibPath = BiblioSpecLiteSpec.GetLibraryFileName(docPath);
            string fastaPath = TestFilesDir.GetTestPath(FASTA_NAME);
            string reportPath = TestFilesDir.GetTestPath(REPORT_NAME);
            string[] dataPaths = Directory.GetFiles(TestFilesDir.FullPath, "*.mzML").OrderBy(p => p).ToArray();
            AssertEx.AreEqual(RUN_COUNT, dataPaths.Length);

            // Osprey: predict the library from the FASTA, search the runs, and write the results
            // where the document library of the document to come belongs
            var config = new OspreyConfig
            {
                DataFiles = dataPaths,
                FastaPath = fastaPath,
                OutputPath = docLibPath,
                WorkDirectory = OspreyHelpers.GetWorkDirectory(docPath),
                Device = OspreyHelpers.DEVICE_CPU,
                Resolution = OspreyHelpers.RESOLUTION_UNIT,
                FragmentTolerance = 0.5,
                FragmentUnit = OspreyHelpers.FRAGMENT_UNIT_MZ,
                EntrapmentRatio = 0.1,
                EntrapmentInTargetsRatio = 0.1,
                EnzymeIndex = CARAFE_ENZYME_TRYPSIN,
                MaxMissedCleavages = 0,
                MinPeptideLength = 8,
                MaxPeptideLength = 25,
                MinCharge = 2,
                MaxCharge = 3,
                MaxVariableMods = 3,
                FixedModificationIds = new[] { CARAFE_MOD_CARBAMIDOMETHYL_C }
            };
            // The collision energy the wizard's test sets among its additional settings: at Osprey's
            // default too few of this small subset's precursors pass the FDR for a search to go on
            string ospreyArgs = TextUtil.SpaceSeparate(OspreyHelpers.BuildCommandLine(config),
                CarafeCommandLine.ARG_NCE.ArgumentText, OSPREY_NCE.ToString(CultureInfo.InvariantCulture));
            string ospreyOutput = RunProcess(ospreyPath, ospreyArgs, TestFilesDir.FullPath);
            AssertEx.FileExists(docLibPath, ospreyOutput);

            // SkylineCmd: Osprey's results are the document library as they are, with nothing to build
            string skylineOutput = RunSkylineCmd(docPath, docLibPath, fastaPath, reportPath, dataPaths[0]);
            AssertEx.Contains(skylineOutput, string.Format(
                SkylineResources.CommandLine_ImportSearchInternal_Using_the_search_results__0__as_the_document_library_,
                Path.GetFileName(docLibPath)));
            VerifyDocument(docPath, reportPath, dataPaths, skylineOutput);
        }

        /// <summary>
        /// The same pipeline from DIA-NN's results, which SkylineCmd has BlibBuild make into the
        /// document library. DIA-NN is not run here, and could not search data this small: it searched
        /// the full runs these data files were cut from, and its results, cut down to the precursors
        /// and retention times the data files hold, are in the test's own zip file with the commands
        /// that made them.
        /// </summary>
        [TestMethod]
        public void TestDiannCommandLine()
        {
            var searchFilesDir = new TestFilesDir(TestContext, @"TestFunctional\OspreySearchTest.zip");
            var diannFilesDir = new TestFilesDir(TestContext, @"TestData\OspreyCommandLineTestDiann.zip");
            TestFilesDirs = new[] { searchFilesDir, diannFilesDir };
            string docPath = searchFilesDir.GetTestPath(DIANN_DOCUMENT_NAME);
            string docLibPath = BiblioSpecLiteSpec.GetLibraryFileName(docPath);
            string fastaPath = searchFilesDir.GetTestPath(FASTA_NAME);
            string reportPath = searchFilesDir.GetTestPath(DIANN_REPORT_NAME);
            string[] dataPaths = Directory.GetFiles(searchFilesDir.FullPath, "*.mzML").OrderBy(p => p).ToArray();
            AssertEx.AreEqual(RUN_COUNT, dataPaths.Length);

            // The library DIA-NN wrote, with its report beside it, where BlibBuild looks for it
            string searchFilePath = diannFilesDir.GetTestPath(DiannHelpers.OUTPUT_LIB_NAME);
            AssertEx.FileExists(diannFilesDir.GetTestPath(DiannHelpers.OUTPUT_REPORT_NAME));

            string skylineOutput = RunSkylineCmd(docPath, searchFilePath, fastaPath, reportPath, dataPaths[0]);
            AssertEx.FileExists(docLibPath, skylineOutput);
            VerifyDocument(docPath, reportPath, dataPaths, skylineOutput);
        }

        /// <summary>
        /// Runs SkylineCmd as a workflow manager would: a new document for the DIA runs with the
        /// search results as its document library, the library's peptides under the FASTA's
        /// proteins, the runs the library names imported, and a report.
        /// It names nothing that comes from Skyline's saved settings: the names of the default isolation
        /// schemes and reports are in whichever language they were first saved in, and the workers of a
        /// parallel test run share one settings file.
        /// </summary>
        private string RunSkylineCmd(string docPath, string searchFilePath, string fastaPath, string reportPath, string isolationSchemePath)
        {
            string reportDefinitionPath = Path.Combine(Path.GetDirectoryName(docPath) ?? string.Empty, REPORT_DEFINITION_NAME);
            File.WriteAllText(reportDefinitionPath, REPORT_DEFINITION);
            var skylineArgs = new List<string>();
            // SkylineCmd starts in the computer's language, but the test checks for messages in its own.
            // This also makes SkylineCmd write UTF-8. The name is empty on a Linux computer with no
            // language set, where both are in English.
            string cultureName = CultureInfo.CurrentUICulture.Name;
            if (!string.IsNullOrEmpty(cultureName))
                skylineArgs.Add(CommandArgs.ARG_CULTURE + cultureName);
            skylineArgs.AddRange(new[]
            {
                CommandArgs.ARG_NEW + docPath,
                CommandArgs.ARG_OVERWRITE,
                CommandArgs.ARG_FULL_SCAN_ACQUISITION_METHOD + FullScanAcquisitionMethod.DIA.Name,
                CommandArgs.ARG_FULL_SCAN_PRODUCT_ISOLATION_SCHEME + isolationSchemePath,
                CommandArgs.ARG_FULL_SCAN_PRODUCT_ANALYZER + FullScanMassAnalyzerType.qit,
                CommandArgs.ARG_FULL_SCAN_PRODUCT_RES + PRODUCT_RESOLUTION,
                CommandArgs.ARG_TRAN_PRECURSOR_ION_CHARGES + "2,3",
                CommandArgs.ARG_TRAN_FRAGMENT_ION_CHARGES + "1,2",
                CommandArgs.ARG_TRAN_FRAGMENT_ION_TYPES + "y,b",
                CommandArgs.ARG_IMPORT_PEPTIDE_SEARCH_FILE + searchFilePath,
                CommandArgs.ARG_IMPORT_FASTA + fastaPath,
                CommandArgs.ARG_REPORT_ADD + reportDefinitionPath,
                CommandArgs.ARG_REPORT_CONFLICT_RESOLUTION + CommandArgs.ARG_VALUE_OVERWRITE,
                CommandArgs.ARG_REPORT_NAME + REPORT_TITLE,
                CommandArgs.ARG_REPORT_FILE + reportPath,
                CommandArgs.ARG_REPORT_INVARIANT
            });
            return RunProcess(GetSkylineCmdPath(), CommandLine.JoinArgs(skylineArgs.ToArray()), Path.GetDirectoryName(docPath), Encoding.UTF8);
        }

        /// <summary>
        /// Checks the document SkylineCmd saved: a DIA document with a document library, the library's
        /// peptides under the FASTA's proteins, the data files as its replicates with peaks for most
        /// precursors, and a report row for each peptide.
        /// </summary>
        private static void VerifyDocument(string docPath, string reportPath, string[] dataPaths, string skylineOutput)
        {
            AssertEx.FileExists(docPath, skylineOutput);
            var doc = ResultsUtil.DeserializeDocument(docPath);
            // The saved document names no library file: its document library is the .blib beside it
            AssertEx.IsTrue(doc.Settings.PeptideSettings.Libraries.HasDocumentLibrary, skylineOutput);
            AssertEx.AreEqual(FullScanAcquisitionMethod.DIA, doc.Settings.TransitionSettings.FullScan.AcquisitionMethod);

            // Every peptide is one of the library's, under a protein of the FASTA
            AssertEx.IsTrue(doc.PeptideCount > 0, @"no peptides matched the library");
            AssertEx.IsTrue(doc.PeptideGroups.All(nodeGroup => nodeGroup.IsProtein));
            AssertEx.IsTrue(doc.PeptideTransitionGroups.All(nodeGroup => nodeGroup.HasLibInfo));

            // The runs searched are the document's replicates, and the library's peptides have peaks in them
            AssertEx.IsTrue(doc.Settings.HasResults, skylineOutput);
            AssertEx.AreEqual(dataPaths.Length, doc.Settings.MeasuredResults.Chromatograms.Count);
            var dataNames = dataPaths.Select(Path.GetFileName).ToHashSet();
            foreach (var chromatogramSet in doc.Settings.MeasuredResults.Chromatograms)
                AssertEx.IsTrue(dataNames.Contains(chromatogramSet.MSDataFilePaths.Single().GetFileName()));
            int groupsWithPeaks = doc.PeptideTransitionGroups.Count(nodeGroup =>
                nodeGroup.Results.Any(chromInfos => chromInfos.Any(chromInfo => chromInfo.Area > 0)));
            AssertEx.IsTrue(groupsWithPeaks * 2 > doc.PeptideTransitionGroupCount,
                string.Format(@"only {0} of {1} precursors have a peak", groupsWithPeaks, doc.PeptideTransitionGroupCount));

            // One row of the report for each peptide, under the header
            AssertEx.FileExists(reportPath, skylineOutput);
            AssertEx.AreEqual(doc.PeptideCount + 1, File.ReadAllLines(reportPath).Length);
        }

        /// <summary>
        /// The Osprey package the tests install while TeamCity does not answer: the newest one an
        /// earlier test downloaded, or the server's own error when there is none.
        /// </summary>
        [TestMethod]
        public void TestOspreyPackageServerUnavailable()
        {
            const string revision = "0123456789abcdef";
            string cacheDirectory = TestContext.GetTestPath("OspreyPackageCache");
            DirectoryEx.SafeDelete(cacheDirectory);
            Directory.CreateDirectory(cacheDirectory);
            using var helper = HttpClientTestHelper.SimulateHttpError(503, "Service Unavailable");
            AssertEx.ThrowsException<NetworkRequestException>(() => OspreyPackageTestUtil.GetDownloadInfo(null, cacheDirectory));

            // The package of a TeamCity revision has it in the zip's name, but not in its folder's
            const string newestFolder = "Osprey-26.1.1.2-win-x64";
            const string newestZip = "Osprey-26.1.1.2-01234567-win-x64.zip";
            CreatePackage(cacheDirectory, "Osprey-26.1.1.1-win-x64.zip", "Osprey-26.1.1.1-win-x64", DateTime.UtcNow.AddDays(-1));
            CreatePackage(cacheDirectory, newestZip, newestFolder, DateTime.UtcNow);
            foreach (var testRevision in new[] { null, revision })
            {
                var downloadInfo = OspreyPackageTestUtil.GetDownloadInfo(testRevision, cacheDirectory);
                AssertEx.AreEqual(newestZip, downloadInfo.MirrorFilename);
                AssertEx.AreEqual(newestFolder, downloadInfo.Filename);
                AssertEx.AreEqual(newestFolder, Path.GetFileName(Path.GetDirectoryName(downloadInfo.ToolPath)));
            }
        }

        private static void CreatePackage(string cacheDirectory, string zipName, string folderName, DateTime modified)
        {
            string zipPath = Path.Combine(cacheDirectory, zipName);
            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                archive.CreateEntry(folderName + "/" + OspreyHelpers.OSPREY_EXE);
            File.SetLastWriteTimeUtc(zipPath, modified);
        }

        /// <summary>
        /// The Osprey to run: the one <see cref="ENV_OSPREY_EXE"/> names, else a build in the Osprey
        /// project beside the Skyline source, else on Windows a build downloaded from TeamCity, as
        /// TestFunctional's Osprey tests use. Null when there is none to be had: a test pass that
        /// keeps off the internet, or, where TeamCity builds no Osprey package (anywhere but
        /// Windows), a source tree in which Osprey has not been built.
        /// </summary>
        private string FindOsprey()
        {
            string fromEnvironment = Environment.GetEnvironmentVariable(ENV_OSPREY_EXE);
            if (!string.IsNullOrEmpty(fromEnvironment))
            {
                AssertEx.FileExists(fromEnvironment, ENV_OSPREY_EXE + @" names a file that does not exist");
                return fromEnvironment;
            }

            string exeName = OperatingSystem.IsWindows() ? OspreyHelpers.OSPREY_EXE : Path.GetFileNameWithoutExtension(OspreyHelpers.OSPREY_EXE);
            string ospreyBin = Path.Combine(ExtensionTestContext.GetProjectDirectory(), @"..", @"Osprey", @"Osprey", @"bin");
            // The platform folder is there when the build names a platform, as the Windows build scripts do
            foreach (var platformDir in new[] { @"x64", string.Empty })
            {
                foreach (var configuration in new[] { @"Debug", @"Release" })
                {
                    string sibling = Path.GetFullPath(Path.Combine(ospreyBin, platformDir, configuration, @"net10.0", exeName));
                    if (File.Exists(sibling))
                        return sibling;
                }
            }

            if (!OperatingSystem.IsWindows())
            {
                Assert.Inconclusive(@"No Osprey build found under {0}. Build pwiz_tools/Osprey/Osprey/Osprey.csproj, or name an Osprey with {1}.",
                    Path.GetFullPath(ospreyBin), ENV_OSPREY_EXE);
            }
            if (!AllowInternetAccess)
                return null;

            return OspreyPackageTestUtil.Install();
        }

        /// <summary>SkylineCmd beside SkylineCore: SkylineCmd.exe on Windows, and elsewhere the executable .NET names without an extension.</summary>
        private static string GetSkylineCmdPath()
        {
            string skylineFolder = Path.GetDirectoryName(typeof(CommandLine).Assembly.Location);
            Assert.IsNotNull(skylineFolder);
            string skylineCmdPath = Path.Combine(skylineFolder, OperatingSystem.IsWindows() ? @"SkylineCmd.exe" : @"SkylineCmd");
            AssertEx.FileExists(skylineCmdPath);
            return skylineCmdPath;
        }

        /// <summary>
        /// Runs a program to its end in a working folder and returns what it wrote. A program that
        /// exits with an error fails the test with its output.
        /// </summary>
        private static string RunProcess(string programPath, string arguments, string workingDirectory, Encoding outputEncoding = null)
        {
            var processStartInfo = new ProcessStartInfo(programPath, arguments)
            {
                WorkingDirectory = workingDirectory,
                UseShellExecute = false
            };
            var outputWriter = new StringWriter();
            IProgressStatus status = new ProgressStatus(string.Empty);
            try
            {
                new ProcessRunner { OutputEncoding = outputEncoding }.Run(processStartInfo, null, null, ref status, outputWriter);
            }
            catch (Exception)
            {
                Console.Out.WriteLine(@"Output from {0} {1}: {2}", programPath, arguments, outputWriter);
                throw;
            }
            return outputWriter.ToString();
        }
    }
}
