/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.1) <noreply .at. anthropic.com>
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
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.BiblioSpec.IO;
using pwiz.CarafeSharp.Core;
using pwiz.CarafeSharp.Proteome;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.FileUI.PeptideSearch;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.DdaSearch;
using pwiz.Skyline.Model.Lib.AlphaPeptDeep;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.Skyline.SettingsUI;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestFunctional
{
    /// <summary>
    /// Run Peptide Search's Library Model page for Osprey on Osprey's Stellar subset: a model fine-tuned
    /// on the searched runs (chosen from the searched files), a model fine-tuned on browsed runs
    /// with one held out of the search, and a search that predicts with the saved model. On the
    /// subset a single run searched alone keeps no precursor at 1% in the first pass, so both
    /// tuning searches tune on all three runs, and two trainings on the same runs produce the same
    /// model tensors, which is how the held-out tuning is shown to be the same tuning.
    /// </summary>
    [TestClass]
    public class OspreySearchTuningTest : AbstractFunctionalTestEx
    {
        /// <summary>The LibMetadata key CarafeSharp writes the command that made a predicted library under.</summary>
        private const string KEY_CARAFE_COMMAND = @"carafe.command";
        private const string PREDICTED_LIBRARY_SUFFIX = @".predicted";
        /// <summary>The name a test gives the document's fine-tuned model when it adds it to the model list.</summary>
        private const string SAVED_MODEL_NAME = @"Stellar subset, tuned";
        private const string DOCUMENT_MODEL_NAME = @"Stellar subset, this document";

        /// <summary>
        /// The run, experiment and protein FDR of every search here. Each subset run is one isolation
        /// window of under 300 target precursors, and Osprey's q-value, (decoys + 1) / targets, cannot
        /// reach 1% until 100 targets outscore a run's best decoy, which the untuned first pass
        /// reaches by a few precursors at best. At 5% it takes 20, and every run keeps over a hundred.
        /// </summary>
        private const double SEARCH_FDR = 0.05;

        [TestMethod,
         NoParallelTesting(TestExclusionReason.RESOURCE_INTENSIVE)]
        public void TestOspreySearchTuning()
        {
            TestFilesZip = @"TestFunctional\OspreySearchTest.zip";
            TestFilesZipSuffix = @"-tuning";
            RunFunctionalTest();
        }

        protected override void DoTest()
        {
            OspreyTestUtil.RegisterOsprey(OspreyTestUtil.EnsureOsprey(TestContext));
            RunUI(() =>
            {
                // The model list starts with the pretrained models alone
                Settings.Default.CarafeModelList = Settings.Default.CarafeModelList.ChangeClear();
                Settings.Default.CarafeModelList = Settings.Default.CarafeModelList.ChangeAddDefaults();
            });

            string fastaFilepath = TestFilesDir.GetTestPath("stellar-subset-proteins.fasta");
            string[] diaFilePaths = Directory.GetFiles(TestFilesDir.FullPath, "*.mzML").OrderBy(p => p).ToArray();
            AssertEx.AreEqual(3, diaFilePaths.Length);
            string[] outerRuns = { diaFilePaths[0], diaFilePaths[2] };

            // Scenario 1: the three runs searched, and the model tuned on all of them, chosen from
            // the searched files. The model is the document's, beside it.
            OspreySearchTest.PrepareDocument(TestFilesDir.GetTestPath("OspreySearchTuningTest.sky"));
            string tunedModelPath = TuneOnSearchedRuns(diaFilePaths, fastaFilepath);

            // Scenario 2: the outer runs searched, and the model tuned on all three, browsed in, so
            // the middle run is held out of the search. Scenario 1's model joins the model list
            // through Add..., and a model already beside the document is overwritten only with consent.
            OspreySearchTest.PrepareDocument(TestFilesDir.GetTestPath("OspreySearchTuningTest-heldout.sky"));
            string heldOutModelPath = TuneOnBrowsedRuns(outerRuns, diaFilePaths, fastaFilepath, tunedModelPath);
            AssertSameModelTensors(tunedModelPath, heldOutModelPath);

            // Scenario 3: the three runs searched with the listed model from scenario 1.
            OspreySearchTest.PrepareDocument(TestFilesDir.GetTestPath("OspreySearchTuningTest-saved.sky"));
            SearchWithSavedModel(diaFilePaths, fastaFilepath, tunedModelPath);
        }

        /// <summary>
        /// The tuning list starts empty; "Choose from the searched files" lists the searched runs,
        /// unchecked, and the checked ones are tuned on. On the way, the page's refusals: no run
        /// checked, a browsed run that does not exist, and a browsed run whose file name a searched
        /// run shares. Browsed runs go to the top, checked; an unwanted one is unchecked, not
        /// removed. Returns the document's fine-tuned model.
        /// </summary>
        private string TuneOnSearchedRuns(string[] diaFilePaths, string fastaFilepath)
        {
            string docPath = SkylineWindow.DocumentFilePath;
            var searchDlg = OpenWizardOnLibraryModelPage(diaFilePaths, fastaFilepath);
            RunUI(() =>
            {
                // The combo is filled when the page is shown: the pretrained models, chosen, and
                // Add..., Edit current... and Edit list...
                AssertEx.AreEqual(4, searchDlg.LibraryModelControl.ModelChoiceCount);
                AssertEx.AreEqual(Settings.Default.CarafeModelList.GetDisplayName(CarafeModelSpec.DEFAULT),
                    searchDlg.LibraryModelControl.ModelChoiceText);
                // The defaults: the pretrained models, used as they are, no tuning runs, and the CPU
                // (a test's Tools folder has no CUDA runtime)
                AssertEx.IsTrue(searchDlg.LibraryModelControl.UseExistingModel);
                AssertEx.IsTrue(searchDlg.LibraryModelControl.Model.IsDefault);
                AssertEx.AreEqual(0, searchDlg.LibraryModelControl.TuningFileItems.Count);
                AssertEx.IsFalse(searchDlg.LibraryModelControl.UseGpu);
            });
            VerifyUseGpu(searchDlg);
            RunUI(() => searchDlg.LibraryModelControl.UseExistingModel = false);
            ShowAndDismissMessage(searchDlg, PeptideSearchResources.OspreySearchDlg_ValidateCurrentPage_Choose_at_least_one_run_to_fine_tune_the_model_on_);

            RunUI(() =>
            {
                searchDlg.LibraryModelControl.ChooseFromSearchedFiles = true;
                AssertEx.AreEqualDeep(diaFilePaths, searchDlg.LibraryModelControl.TuningFileItems);
                AssertEx.AreEqual(0, searchDlg.LibraryModelControl.TuningFiles.Count);
                foreach (var path in diaFilePaths)
                    searchDlg.LibraryModelControl.SetTuningFileChecked(path, true);
                AssertEx.AreEqualDeep(diaFilePaths, searchDlg.LibraryModelControl.TuningFiles);
            });

            // A browsed run that does not exist
            string missingRun = TestFilesDir.GetTestPath("missing.mzML");
            RunUI(() => searchDlg.LibraryModelControl.AddTuningFiles(new[] { missingRun }));
            ShowAndDismissMessage(searchDlg, string.Format(
                PeptideSearchResources.OspreySearchDlg_ValidateCurrentPage_The_tuning_run__0__does_not_exist_, missingRun));
            RunUI(() =>
            {
                AssertEx.AreEqual(missingRun, searchDlg.LibraryModelControl.TuningFileItems[0]);
                AssertEx.IsTrue(searchDlg.LibraryModelControl.TuningFiles.Contains(missingRun));
                searchDlg.LibraryModelControl.SetTuningFileChecked(missingRun, false);
                AssertEx.AreEqualDeep(diaFilePaths, searchDlg.LibraryModelControl.TuningFiles);
            });

            // A copy of a searched run in another folder: Osprey keeps one spectra cache per file name
            string copyDir = TestFilesDir.GetTestPath("copy");
            Directory.CreateDirectory(copyDir);
            string copiedRun = Path.Combine(copyDir, Path.GetFileName(diaFilePaths[0]));
            File.Copy(diaFilePaths[0], copiedRun);
            RunUI(() => searchDlg.LibraryModelControl.AddTuningFiles(new[] { copiedRun }));
            ShowAndDismissMessage(searchDlg, string.Format(
                PeptideSearchResources.OspreySearchDlg_ValidateCurrentPage_The_runs__0__and__1__have_the_same_file_name__Osprey_keeps_one_spectra_cache_per_name__so_rename_one_of_them_,
                diaFilePaths[0], copiedRun));
            RunUI(() =>
            {
                searchDlg.LibraryModelControl.SetTuningFileChecked(copiedRun, false);
                AssertEx.AreEqual(diaFilePaths.Length + 2, searchDlg.LibraryModelControl.TuningFileItems.Count);
                AssertEx.AreEqualDeep(diaFilePaths, searchDlg.LibraryModelControl.TuningFiles);
            });

            string modelPath = RunTuningSearch(searchDlg, TestFilesDir.GetTestPath("OspreySearchControlLog-searched.txt"), out var engine);
            VerifyCommandLine(engine.RunConfig, diaFilePaths, diaFilePaths, null);
            // The model is the document's, like its library: nothing joins the model list
            RunUI(() => AssertEx.AreEqual(1, Settings.Default.CarafeModelList.Count));
            OspreySearchTest.FinishImport(searchDlg, diaFilePaths, BiblioSpecLiteSpec.GetLibraryFileName(docPath));
            AssertEx.AreEqual(diaFilePaths.Length, OspreySearchTest.GetDocumentLibrary().LibraryFiles.Count);
            return modelPath;
        }

        /// <summary>
        /// Browsed runs are listed at the top, checked, in the order chosen, and the searched-files
        /// checkbox neither lists a browsed run twice nor takes it away. The run not searched is
        /// tuned on and absent from the output. On the way: a model file joins the list through the
        /// combo's Add..., a fine-tune starts from the model the combo holds (the saved one, then the
        /// pretrained models, which the search here tunes), and a model already beside the document
        /// is overwritten only after the user agrees. Returns
        /// the document's fine-tuned model.
        /// </summary>
        private string TuneOnBrowsedRuns(string[] searchedRuns, string[] tuningRuns, string fastaFilepath, string existingModelPath)
        {
            string docPath = SkylineWindow.DocumentFilePath;
            var searchDlg = OpenWizardOnLibraryModelPage(searchedRuns, fastaFilepath);
            // Scenario 1's model, added to the list by name as a user adds a model worth keeping;
            // Add... selects it
            RunDlg<EditCarafeModelDlg>(searchDlg.LibraryModelControl.AddModel, dlg =>
            {
                dlg.ModelName = SAVED_MODEL_NAME;
                dlg.ModelPath = existingModelPath;
                dlg.OkDialog();
            });
            RunUI(() =>
            {
                AssertEx.AreEqual(2, Settings.Default.CarafeModelList.Count);
                var savedModel = searchDlg.LibraryModelControl.Model;
                AssertEx.AreEqual(SAVED_MODEL_NAME, savedModel.Name);
                AssertEx.AreEqual(existingModelPath, savedModel.FilePath);
                // A fine-tune starts from the model the combo holds, which stays there to choose
                searchDlg.LibraryModelControl.UseExistingModel = false;
                AssertEx.IsTrue(searchDlg.LibraryModelControl.ModelChoiceEnabled);
                AssertEx.AreEqual(savedModel, searchDlg.LibraryModelControl.Model);
                searchDlg.LibraryModelControl.AddTuningFiles(tuningRuns);
                VerifyCommandLine(searchDlg.GetOspreyConfig(), searchedRuns, tuningRuns, existingModelPath);
            });
            // A saved model is tuned with both of its models: a training type naming one is refused
            // on Next, where Osprey would refuse the run, and both models tune again once it is reset
            var additionalSettings = RunUIFunc(() => searchDlg.GetOspreyConfig().AdditionalSettings);
            Assert.IsNotNull(additionalSettings, @"the search settings page did not read Osprey's additional settings");
            var trainingType = additionalSettings.Settings[OspreyAdditionalSettings.TRAINING_TYPE];
            var trainingTypeProperty = additionalSettings.GetProperty(trainingType);
            string oneModel = trainingTypeProperty.Values.First(v => !Equals(v, trainingTypeProperty.Default));
            RunUI(() =>
            {
                Assert.IsNull(additionalSettings.SingleModelTrainingType);
                additionalSettings.SetValue(trainingType, oneModel);
                Assert.AreSame(trainingType, additionalSettings.SingleModelTrainingType);
            });
            ShowAndDismissMessage(searchDlg, string.Format(
                PeptideSearchResources.OspreyLibraryModelControl_ValidateTrainingType_The_saved_model__0__is_fine_tuned_with_both_of_its_models__but_the_additional_setting__1__is__2___Set_it_to__3___or_fine_tune_the_default_model_,
                SAVED_MODEL_NAME, trainingTypeProperty.Label, oneModel, trainingTypeProperty.Default));
            RunUI(() =>
            {
                additionalSettings.SetValue(trainingType, trainingTypeProperty.Default);
                Assert.IsNull(additionalSettings.SingleModelTrainingType);
                // The search here tunes the pretrained models, as scenario 1 did
                searchDlg.LibraryModelControl.Model = CarafeModelSpec.DEFAULT;
                AssertEx.IsTrue(searchDlg.LibraryModelControl.Model.IsDefault);
                AssertEx.AreEqualDeep(tuningRuns, searchDlg.LibraryModelControl.TuningFileItems);
                AssertEx.AreEqualDeep(tuningRuns, searchDlg.LibraryModelControl.TuningFiles);
                searchDlg.LibraryModelControl.ChooseFromSearchedFiles = true;
                AssertEx.AreEqualDeep(tuningRuns, searchDlg.LibraryModelControl.TuningFileItems);
                searchDlg.LibraryModelControl.ChooseFromSearchedFiles = false;
                AssertEx.AreEqualDeep(tuningRuns, searchDlg.LibraryModelControl.TuningFileItems);
                AssertEx.AreEqualDeep(tuningRuns, searchDlg.LibraryModelControl.TuningFiles);
            });

            // A fine-tuned model already beside this document: Next asks, and Cancel stays on the page
            string documentModelPath = OspreyHelpers.GetDocumentModelPath(docPath);
            File.Copy(existingModelPath, documentModelPath);
            // That file cannot be the model the fine-tune starts from, since the run writes it
            RunDlg<EditCarafeModelDlg>(searchDlg.LibraryModelControl.AddModel, dlg =>
            {
                dlg.ModelName = DOCUMENT_MODEL_NAME;
                dlg.ModelPath = documentModelPath;
                dlg.OkDialog();
            });
            RunUI(() => AssertEx.AreEqual(documentModelPath, searchDlg.LibraryModelControl.Model.FilePath));
            ShowAndDismissMessage(searchDlg, string.Format(
                PeptideSearchResources.OspreyLibraryModelControl_ValidateTuningModel_The_model__0__is_the_file_this_fine_tune_writes__Add_a_copy_of_it_to_the_model_list__or_choose_another_model_,
                documentModelPath));
            RunUI(() =>
            {
                var documentModel = searchDlg.LibraryModelControl.Model;
                Settings.Default.CarafeModelList = Settings.Default.CarafeModelList.ChangeRemove(documentModel);
                searchDlg.LibraryModelControl.Model = CarafeModelSpec.DEFAULT;
                AssertEx.AreEqual(2, Settings.Default.CarafeModelList.Count);
            });
            var overwritePrompt = ShowDialog<MultiButtonMsgDlg>(() => searchDlg.ClickNextButton());
            AssertEx.AreEqual(string.Format(
                PeptideSearchResources.OspreySearchDlg_ValidateLibraryModelPage_The_document_s_fine_tuned_model__0__already_exists__Continuing_will_overwrite_it_with_the_model_this_search_fine_tunes_,
                documentModelPath), overwritePrompt.Message);
            OkDialog(overwritePrompt, overwritePrompt.BtnCancelClick);
            RunUI(() => AssertEx.AreEqual(PeptideSearchWizardDlg.Pages.library_model_page, searchDlg.CurrentPage));
            overwritePrompt = ShowDialog<MultiButtonMsgDlg>(() => searchDlg.ClickNextButton());
            OkDialog(overwritePrompt, overwritePrompt.ClickOk);
            RunUI(() => AssertEx.AreEqual(PeptideSearchWizardDlg.Pages.protein_import_page, searchDlg.CurrentPage));

            string modelPath = RunTuningSearch(searchDlg, TestFilesDir.GetTestPath("OspreySearchControlLog-heldout.txt"), out var engine);
            VerifyCommandLine(engine.RunConfig, searchedRuns, tuningRuns, null);
            // Overwritten: the new training's manifest carries its own save time
            AssertEx.IsFalse(File.ReadAllBytes(modelPath).SequenceEqual(File.ReadAllBytes(existingModelPath)),
                @"the document's fine-tuned model was not overwritten");
            OspreySearchTest.FinishImport(searchDlg, searchedRuns, BiblioSpecLiteSpec.GetLibraryFileName(docPath));
            AssertEx.AreEqual(searchedRuns.Length, OspreySearchTest.GetDocumentLibrary().LibraryFiles.Count);
            return modelPath;
        }

        /// <summary>
        /// The listed model is offered in the combo and predicted with as it is: the command names it
        /// and no tuning runs, no model is written, and the library Osprey predicts records the
        /// command that made it.
        /// </summary>
        private void SearchWithSavedModel(string[] diaFilePaths, string fastaFilepath, string savedModelPath)
        {
            string docPath = SkylineWindow.DocumentFilePath;
            var searchDlg = OpenWizardOnLibraryModelPage(diaFilePaths, fastaFilepath);
            RunUI(() =>
            {
                var models = Settings.Default.CarafeModelList;
                AssertEx.AreEqual(2, models.Count);
                searchDlg.LibraryModelControl.Model = models.First(m => Equals(m.Name, SAVED_MODEL_NAME));
                AssertEx.AreEqual(savedModelPath, searchDlg.LibraryModelControl.Model.FilePath);
                AssertEx.IsTrue(searchDlg.LibraryModelControl.UseExistingModel);
            });
            string docBlibPath = BiblioSpecLiteSpec.GetLibraryFileName(docPath);
            string workDir = OspreyHelpers.GetWorkDirectory(docPath);
            var engine = OspreySearchTest.RunSearch(searchDlg, docBlibPath, workDir, TestFilesDir.GetTestPath("OspreySearchControlLog-saved.txt"));
            VerifyCommandLine(engine.RunConfig, diaFilePaths, null, savedModelPath);
            AssertEx.IsFalse(File.Exists(OspreyHelpers.GetTunedModelPath(engine.OutputPath, workDir)), @"a search with a saved model wrote a model");
            AssertEx.IsFalse(File.Exists(OspreyHelpers.GetDocumentModelPath(docPath)), @"a search with a saved model copied a model beside the document");

            string predictedLibraryPath = Path.Combine(workDir,
                Path.GetFileNameWithoutExtension(docPath) + PREDICTED_LIBRARY_SUFFIX + BiblioSpecLiteSpec.EXT);
            AssertEx.FileExists(predictedLibraryPath);
            using (var reader = new BlibReader(predictedLibraryPath))
            {
                var metadata = reader.ReadMetadata();
                Assert.IsNotNull(metadata, @"the predicted library has no LibMetadata");
                AssertEx.IsTrue(metadata.TryGetValue(KEY_CARAFE_COMMAND, out var command), @"the predicted library does not record its command");
                AssertEx.Contains(command, savedModelPath);
            }
            OspreySearchTest.FinishImport(searchDlg, diaFilePaths, docBlibPath);
        }

        /// <summary>
        /// Opens Run Peptide Search for Osprey on the runs and the FASTA, with every FDR on the search
        /// settings page at <paramref name="fdr"/> (<see cref="SEARCH_FDR"/> for the subset; null keeps
        /// Osprey's), and moves through the DIA Workflow page, which predicts the library, to the
        /// Library Model page.
        /// </summary>
        public static RunPeptideSearchDlg OpenWizardOnLibraryModelPage(string[] diaFilePaths, string fastaFilepath, double? fdr = SEARCH_FDR)
        {
            var searchDlg = OspreySearchTest.OpenWizardOnSearchSettingsPage(diaFilePaths, fastaFilepath, fdr);
            OspreySearchTest.AdvanceToDiaWorkflowPage(searchDlg);
            RunUI(() =>
            {
                AssertEx.IsTrue(searchDlg.ConverterSettingsControl.PredictLibrary);
                AssertEx.IsTrue(searchDlg.ClickNextButton());
                AssertEx.AreEqual(PeptideSearchWizardDlg.Pages.library_model_page, searchDlg.CurrentPage);
            });
            return searchDlg;
        }

        /// <summary>
        /// Use GPU applies to both choices on the page: without an NVIDIA GPU, checking it says so and
        /// it stays unchecked; with one but no CUDA runtime in the runtimes folder, it offers the
        /// download first and stays unchecked when that is declined. Ends with the wizard's own
        /// runtimes back in place.
        /// </summary>
        private void VerifyUseGpu(RunPeptideSearchDlg searchDlg)
        {
            RunUI(() => searchDlg.LibraryModelControl.TorchRuntimes = new TorchRuntimes { CudaDriver = null });
            var noGpuDlg = ShowDialog<MessageDlg>(() => searchDlg.LibraryModelControl.UseGpu = true);
            AssertEx.AreEqual(ModelResources.TorchRuntimes_GetCudaUnavailableReason_No_NVIDIA_GPU_was_found__Predicting_on_the_GPU_needs_an_NVIDIA_GPU_and_its_driver_,
                noGpuDlg.Message);
            OkDialog(noGpuDlg, noGpuDlg.OkDialog);
            RunUI(() =>
            {
                AssertEx.IsFalse(searchDlg.LibraryModelControl.UseGpu);
                searchDlg.LibraryModelControl.TorchRuntimes = new TorchRuntimes
                {
                    CudaDriver = new CudaDriver(12080, 89, @"Test GPU"),
                    RuntimesDirectory = TestFilesDir.GetTestPath(@"libtorch")
                };
            });
            var downloadDlg = ShowDialog<MultiButtonMsgDlg>(() => searchDlg.LibraryModelControl.UseGpu = true);
            OkDialog(downloadDlg, downloadDlg.BtnCancelClick);
            RunUI(() =>
            {
                AssertEx.IsFalse(searchDlg.LibraryModelControl.UseGpu);
                searchDlg.LibraryModelControl.TorchRuntimes = new TorchRuntimes();
            });
        }

        /// <summary>Next refuses with <paramref name="message"/> and stays on the Library Model page.</summary>
        private static void ShowAndDismissMessage(RunPeptideSearchDlg searchDlg, string message)
        {
            var messageDlg = ShowDialog<MessageDlg>(() => searchDlg.ClickNextButton());
            AssertEx.AreEqual(message, messageDlg.Message);
            OkDialog(messageDlg, messageDlg.OkDialog);
            RunUI(() => AssertEx.AreEqual(PeptideSearchWizardDlg.Pages.library_model_page, searchDlg.CurrentPage));
        }

        /// <summary>
        /// The command line the run used: the searched runs as the inputs, the tuning runs after
        /// --training-input (or no --training-input), the saved model after --model (or no --model),
        /// and never an existing library.
        /// </summary>
        public static void VerifyCommandLine(OspreyConfig config, string[] searchedRuns, string[] tuningRuns, string modelPath)
        {
            string commandLine = OspreyHelpers.BuildCommandLine(config);
            AssertEx.Contains(commandLine, OspreyHelpers.ARG_INPUT + @" " + QuoteAll(searchedRuns) + @" " + OspreyHelpers.ARG_FASTA + @" ");
            if (tuningRuns != null)
                AssertEx.Contains(commandLine, OspreyHelpers.ARG_TRAINING_INPUT + @" " + QuoteAll(tuningRuns) + @" ");
            else
                AssertEx.IsFalse(commandLine.Contains(OspreyHelpers.ARG_TRAINING_INPUT + @" "));
            if (modelPath != null)
                AssertEx.Contains(commandLine, OspreyHelpers.ARG_MODEL + @" " + modelPath.Quote() + @" ");
            else
                AssertEx.IsFalse(commandLine.Contains(OspreyHelpers.ARG_MODEL + @" "));
            AssertEx.IsFalse(commandLine.Contains(OspreyHelpers.ARG_LIBRARY + @" "));
        }

        private static string QuoteAll(IEnumerable<string> paths)
        {
            return string.Join(@" ", paths.Select(p => p.Quote()));
        }

        /// <summary>
        /// Runs a tuning search from the Library Model page: Osprey writes the model in the
        /// working folder and the run copies it beside the document as the document's fine-tuned
        /// model, which records the runs it was tuned on. The run page's log is saved to
        /// <paramref name="logPath"/>. Returns the document's model, and the engine that searched.
        /// </summary>
        public static string RunTuningSearch(RunPeptideSearchDlg searchDlg, string logPath, out OspreySearchEngine engine,
            int searchTimeoutMillis = OspreySearchTest.SEARCH_TIMEOUT_MILLIS)
        {
            string docPath = SkylineWindow.DocumentFilePath;
            string docBlibPath = BiblioSpecLiteSpec.GetLibraryFileName(docPath);
            string workDir = OspreyHelpers.GetWorkDirectory(docPath);
            int tuningRunCount = 0;
            RunUI(() => tuningRunCount = searchDlg.LibraryModelControl.TuningFiles.Count);

            engine = OspreySearchTest.RunSearch(searchDlg, docBlibPath, workDir, logPath, searchTimeoutMillis);
            AssertEx.IsTrue(engine.IsTuningSearch);
            string tunedModelPath = OspreyHelpers.GetTunedModelPath(engine.OutputPath, workDir);
            string documentModelPath = engine.DocumentModelPath;
            AssertEx.AreEqual(OspreyHelpers.GetDocumentModelPath(docPath), documentModelPath);

            // Osprey's model in the working folder, and the document's copy beside the document
            AssertEx.FileExists(tunedModelPath, @"Osprey did not write the fine-tuned model");
            AssertEx.FileExists(documentModelPath, @"the fine-tuned model was not copied beside the document");
            var choice = CarafeModelChoice.Read(documentModelPath);
            Assert.IsNotNull(choice, @"the fine-tuned model cannot be read");
            AssertEx.AreEqual(tuningRunCount, choice.TrainingRunCount);
            return documentModelPath;
        }

        /// <summary>
        /// Two trainings on the same runs save the same tensors: the manifest's SHA-256 of each
        /// safetensors entry matches. The files themselves differ, since the manifest carries the
        /// save time.
        /// </summary>
        public static void AssertSameModelTensors(string modelPath1, string modelPath2)
        {
            var entries1 = CarafeModelFile.ReadDescription(modelPath1).Entries;
            var entries2 = CarafeModelFile.ReadDescription(modelPath2).Entries;
            var tensors1 = entries1.Keys.Where(IsTensorEntry).OrderBy(k => k, StringComparer.Ordinal).ToList();
            var tensors2 = entries2.Keys.Where(IsTensorEntry).OrderBy(k => k, StringComparer.Ordinal).ToList();
            AssertEx.IsTrue(tensors1.Count > 0, @"the model holds no tensors");
            AssertEx.AreEqualDeep(tensors1, tensors2);
            foreach (var entry in tensors1)
            {
                // The hashes go to the test output as the record of the two trainings
                Console.WriteLine(@"{0}: {1} / {2}", entry, entries1[entry], entries2[entry]);
                AssertEx.AreEqual(entries1[entry], entries2[entry], @"the tensors of " + entry + @" differ between the two trainings");
            }
        }

        private static bool IsTensorEntry(string entryName)
        {
            return entryName.EndsWith(@".safetensors", StringComparison.OrdinalIgnoreCase);
        }
    }
}
