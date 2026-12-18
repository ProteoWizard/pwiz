using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.SystemUtil;
using pwiz.CommonMsData;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestData.Results
{
    /// <summary>
    /// Test CE Optimization cases where measured transitions are not symmetrical
    /// around the regression value.
    /// </summary>
    [TestClass]
    public class AsymCEOptTest : AbstractUnitTest
    {
        private const string ZIP_FILE = @"TestData\Results\AsymCEOpt.zip";
        private const string ZIP_FILE_MZML = @"TestData\Results\AsymCEOptMzml.zip";
        private const string DOCUMENT_NAME = "skyline error2.sky";
        private const string RESULTS_BASE_NAME = "CB1_Step 2_CE_Sample 02";

        [TestMethod]
        public void TestAsymCEOpt()
        {
            DoTestAgilentCEOpt();
        }

        private void DoTestAgilentCEOpt()
        {
            // The mzML conversion is in a zip file of its own, for when the Sciex reader is not available
            TestFilesDir = new TestFilesDir(TestContext, ExtensionTestContext.CanImportAbWiff ? ZIP_FILE : ZIP_FILE_MZML);
            string docPath = TestFilesDir.GetTestPath(DOCUMENT_NAME);
            string cachePath = ChromatogramCache.FinalPathForName(docPath, null);
            FileEx.SafeDelete(cachePath);
            SrmDocument doc = ResultsUtil.DeserializeDocument(docPath);

            using (var docContainer = new ResultsTestDocumentContainer(doc, docPath))
            {
                // Import the .wiff file
                ExportImport(docContainer, TestFilesDir.GetTestPath(RESULTS_BASE_NAME + ExtensionTestContext.ExtAbWiff));
            }
        }

        private void ExportImport(ResultsTestDocumentContainer docContainer, string resultsPath)
        {
            var optRegression = docContainer.Document.Settings.TransitionSettings.Prediction.CollisionEnergy;
            int optSteps = optRegression.StepCount*2 + 1;
            int optSteps1 = optSteps - 1;   // First precursor is below 10 volts CE for 1 step
            int optSteps2 = optSteps - 3;   // Second precursor is below 10 volts CE for 3 steps

            // First export
            var exporter = new AbiMassListExporter(docContainer.Document)
            {
                OptimizeType = ExportOptimize.CE,
                OptimizeStepCount = optRegression.StepCount,
                OptimizeStepSize = optRegression.StepSize
            };
            string tranListPath = Path.ChangeExtension(docContainer.DocumentFilePath, TextUtil.EXT_CSV);
            exporter.Export(tranListPath);
            // Make sure line count matches expectations for steps below 10 volts CE
            Assert.AreEqual(5*optSteps1 + 5*optSteps2, File.ReadAllLines(tranListPath).Length);

            // Then import
            var resultsUri = new MsDataFilePath(resultsPath);
            var chromSet = new ChromatogramSet("Optimize", new[] {resultsUri}, Annotations.EMPTY, optRegression);
            var measuredResults = new MeasuredResults(new[] { chromSet });

            docContainer.ChangeMeasuredResults(measuredResults, 2, optSteps1 + optSteps2, 86);

            // Check expected optimization data with missing values for steps below 10 volts CE
            int expectedMissingSteps = optSteps - optSteps1;
            foreach (var nodeGroup in docContainer.Document.MoleculeTransitionGroups)
            {
                foreach (var nodeTran in nodeGroup.Transitions)
                {
                    Assert.IsTrue(nodeTran.HasResults, "No results for transition Mz: {0}", nodeTran.Mz);
                    Assert.IsNotNull(nodeTran.Results[0]);
                    Assert.AreEqual(optSteps, nodeTran.Results[0].Count);
                    for (int i = 0; i < optSteps; i++)
                    {
                        if (i < expectedMissingSteps)
                            Assert.IsTrue(nodeTran.Results[0][i].IsEmpty);
                        else
                            Assert.IsFalse(nodeTran.Results[0][i].IsEmpty);
                    }
                }

                expectedMissingSteps = optSteps - optSteps2;
            }
        }
    }
}