/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Based on Carafe (https://github.com/maccoss/carafe) src/main/java/ai/AIGear.java
 *   (the -ms training branch: training data, then ai.py, then the library)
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
using pwiz.CarafeSharp.Contracts;
using pwiz.CarafeSharp.Core;
using pwiz.CarafeSharp.Models;
using pwiz.CarafeSharp.Proteome;
using pwiz.CarafeSharp.Training;
using pwiz.Common.Pipeline;

namespace pwiz.CarafeSharp.Tasks
{
    /// <summary>
    /// A Carafe training run on Osprey's results: reads each run's training export, builds the
    /// RT and MS2 training rows with Carafe's rules (<see cref="OspreyTrainingSet"/>), writes
    /// them as Carafe's training tables, fine-tunes (<see cref="FineTuneRun"/>), writes Carafe's
    /// <c>meta.json</c>, and predicts the library from <c>-db</c> with the fine-tuned models.
    /// </summary>
    internal sealed class ModelTrainer
    {
        private readonly TrainingSettings _settings;
        private readonly TextWriter _log;
        private readonly Func<string, PretrainedModels> _openPretrained;

        public ModelTrainer(TrainingSettings settings, TextWriter log)
            : this(settings, log, PretrainedModels.Open)
        {
        }

        /// <summary>A trainer whose pretrained models come from <paramref name="openPretrained"/>, given <c>-pretrained</c>; for tests.</summary>
        internal ModelTrainer(TrainingSettings settings, TextWriter log, Func<string, PretrainedModels> openPretrained)
        {
            _settings = settings;
            _log = log ?? TextWriter.Null;
            _openPretrained = openPretrained;
        }

        public FineTuneResult Result { get; private set; }

        /// <summary>The validity stamp the model file and the library record, or null for none (a run outside a task).</summary>
        public ArtifactStamp Stamp { get; set; }

        /// <summary>Changes the fine-tuning options before the run; for tests.</summary>
        internal Action<FineTuneOptions> ConfigureFineTune { get; set; }

        public OspreyTrainingSetStats Stats { get; private set; }

        public void Run()
        {
            // What the run needs before hours of work: the library FASTA and a replaceable library, any -ms2_model or
            // saved model (-model, its entries checked), the device, the pretrained models, and
            // Chronologer's pinned files when it is the RT model.
            if (_settings.Library != null && !File.Exists(_settings.Library.Database))
                throw new FileNotFoundException(@"Library FASTA (" + CarafeCommandLine.ARG_DB.ArgumentText + @") not found: " + _settings.Library.Database, _settings.Library.Database);
            if (_settings.Library != null)
                LibraryGenerator.CheckOutputsReplaceable(_settings.Library, _settings.OutputDirectory);
            if (_settings.Ms2Model != null && !File.Exists(_settings.Ms2Model))
                throw new FileNotFoundException(@"MS2 model (" + CarafeCommandLine.ARG_MS2_MODEL.ArgumentText + @") not found: " + _settings.Ms2Model, _settings.Ms2Model);
            var baseModel = _settings.BaseModel != null ? CarafeModelFile.Open(_settings.BaseModel) : null;
            var device = TorchDevice.Resolve(_settings.Device, out string fallback);
            if (fallback != null)
                Log(fallback);
            var pretrained = _openPretrained(_settings.PretrainedModels);
            if ((_settings.RtModelType ?? baseModel?.RtModelWithoutFineTuned ?? LibrarySettings.DEFAULT_RT_MODEL) == RtModelType.chronologer ||
                _settings.RtAlignment == RtAlignmentType.kde)
            {
                ChronologerFiles.Open();
            }
            Directory.CreateDirectory(_settings.OutputDirectory);

            var selection = TrainingExportLocator.Find(_settings.Identifications, _settings.MsFiles);
            foreach (string warning in selection.Warnings)
                Log(warning);
            var exports = new List<TrainingExport>(selection.Exports.Count);
            foreach (string path in selection.Exports)
            {
                var export = TrainingExport.Read(path);
                Log(string.Format(CultureInfo.InvariantCulture, @"Training export {0}: {1} precursors, rt_max {2}, NCE {3}, instrument {4}, run q from pass {5}",
                    path, export.Records.Count, export.RtMax, export.DominantCollisionEnergy?.ToString(CultureInfo.InvariantCulture) ?? @"unknown",
                    export.InstrumentModel ?? @"unknown", export.RunQPass ?? @"unknown"));
                if (export.RunQPass == @"1")
                    Log(string.Format(@"WARNING: {0} took its run q-values from Osprey's first pass; the run had no second pass.", path));
                exports.Add(export);
            }
            // -rt_reference names a training run whose minutes the library takes through the runs' maps: check it now,
            // not after the fine-tune.
            string rtReference = _settings.Library?.RtReference;
            if (rtReference != null)
            {
                if (_settings.RtAlignment != RtAlignmentType.kde)
                {
                    throw new InvalidOperationException(string.Format(@"{0} {1} needs the training runs aligned ({2} kde), not {2} {3}.",
                        CarafeCommandLine.ARG_RT_REFERENCE.ArgumentText, rtReference, CarafeCommandLine.ARG_RT_ALIGN.ArgumentText, _settings.RtAlignment));
                }
                RtAlignment.FindRun(OspreyTrainingSet.GetRunNames(exports).Values.OrderBy(n => n, StringComparer.Ordinal).ToArray(), rtReference);
            }

            var options = new OspreyTrainingSetOptions
            {
                MaxRunQ = _settings.Fdr,
                Nce = _settings.Nce,
                Instrument = _settings.Instrument,
                Activation = _settings.Activation,
                Analyzer = _settings.Analyzer,
                RtMax = _settings.RtMax,
                UseMasking = !_settings.NoMasking,
                MaskModloss = !_settings.PredictsModloss,
                Masking = new OspreyMaskingSettings
                {
                    MinCorrelation = _settings.MinCorrelation,
                    LowOrdinalB = _settings.LowOrdinalB,
                    LowOrdinalY = _settings.LowOrdinalY,
                    MinFragmentOrdinal = _settings.MinFragmentOrdinal,
                    MinMatchedIons = _settings.MinMatchedIons,
                    MinValidIons = _settings.MinValidIons,
                    RequireTopIonValid = _settings.RequireTopIonValid,
                },
                RtSelection = _settings.RtSelection,
            };
            var fineTune = new FineTuneOptions
            {
                Seed = _settings.Seed, Device = device, Ms2Model = _settings.Ms2Model,
                RtModelType = _settings.RtModelType ?? LibrarySettings.DEFAULT_RT_MODEL,
                MaskModloss = !_settings.PredictsModloss,
            };
            ConfigureFineTune?.Invoke(fineTune);
            OspreyTrainingSet trainingSet;
            string baseFolder = null;
            try
            {
                if (baseModel != null)
                {
                    // The models a library from the saved model predicts with: those it holds, else the pretrained ones.
                    baseFolder = Path.Combine(Path.GetTempPath(), @"CarafeSharp_base_" + Guid.NewGuid().ToString(@"N"));
                    var baseDirectory = baseModel.Extract(baseFolder);
                    fineTune.Ms2Model = baseDirectory.GetMs2ModelPath(@"all");
                    SetBaseRtModel(fineTune, baseModel, baseDirectory.GetRtModelPath(@"all"));
                    fineTune.KeepMs2Start = true;
                    Log(@"Fine-tune the saved model " + _settings.BaseModel + @" further: " + baseModel.Describe());
                }
                if (_settings.Library != null)
                    _settings.Library.RtModelType = fineTune.RtModelType;
                if (rtReference != null && fineTune.RtModelType != RtModelType.chronologer)
                    throw new InvalidOperationException(string.Format(@"-rt_reference {0} needs the Chronologer RT model, not {1}.", rtReference, fineTune.RtModelType));
                trainingSet = BuildTrainingSet(exports, options, fineTune, pretrained);
                UseAlignment(trainingSet, fineTune);
                if (rtReference != null)
                {
                    if (trainingSet.Alignment == null)
                        throw new InvalidOperationException(string.Format(@"-rt_reference {0}: the training runs could not be aligned: {1}.", rtReference, trainingSet.Unaligned));
                    trainingSet.Alignment.FindRun(rtReference);
                }
                CarafeTrainingDirectory.Write(_settings.OutputDirectory, trainingSet.Rt, trainingSet.Ms2);
                Result = FineTuneRun.Run(_settings.TrainRt ? trainingSet.Rt : null, _settings.TrainMs2 ? trainingSet.Ms2 : null,
                    pretrained, fineTune, _settings.OutputDirectory, Log);
            }
            finally
            {
                if (baseFolder != null && Directory.Exists(baseFolder))
                    Directory.Delete(baseFolder, true);
            }
            CarafeModelDirectory.WriteMeta(_settings.OutputDirectory, BuildRunMeta(exports, selection.Runs, options, trainingSet));

            // The fine-tuned model as one file, to predict later libraries from with -model.
            // The acquisition columns of the MS2 model it holds; the pretrained model has the default ones.
            string modelFile = ModelFilePath(_settings);
            var trained = CarafeModelDirectory.Open(_settings.OutputDirectory, true);
            string ms2File = trained.GetMs2ModelPath(_settings.TrainingType);
            var acquisition = ms2File != null && ModelFiles.IsSafetensors(ms2File)
                ? AcquisitionVocabulary.FromMetadata(StateDict.ReadSafetensorsMetadata(ms2File)) ?? AcquisitionVocabulary.DEFAULT
                : AcquisitionVocabulary.DEFAULT;
            // The RT model this run fine-tuned, else (-tf ms2) the pretrained one its library predicts with.
            string rtFile = trained.GetRtModelPath(_settings.TrainingType);
            var rtModel = rtFile != null ? RtPredictorLoader.GetRtModelType(rtFile) : fineTune.RtModelType;
            bool ms2Held = ms2File != null && ModelFiles.IsSafetensors(ms2File);
            var saved = CarafeModelFile.Write(modelFile, trained, _settings.TrainingType, pretrained?.Sha256, _settings.Ms2Model,
                BuildTrainingDescription(exports, selection.Runs, options, trainingSet, _settings), acquisition, baseModel,
                BuildMs2Origin(fineTune, baseModel, ms2Held), BuildRtOrigin(fineTune, baseModel, rtModel), Stamp);
            Log(@"Saved the fine-tuned model " + modelFile + @": " + saved.Describe());

            if (_settings.Library != null)
            {
                // The models this run wrote, not checkpoints an earlier Carafe run left in -o.
                _settings.Library.OutputDirectory = _settings.OutputDirectory;
                _settings.Library.PreferSafetensors = true;
                new LibraryGenerator(_settings.Library, _log, pretrained) { Stamp = Stamp }.Run();
            }
        }

        /// <summary>The fine-tuned model file a run with <paramref name="settings"/> writes.</summary>
        public static string ModelFilePath(TrainingSettings settings)
        {
            return settings.ModelFile ?? Path.Combine(settings.OutputDirectory, CarafeModelFile.DEFAULT_FILE_NAME);
        }

        /// <summary>
        /// Carafe's <c>meta.json</c> entries, one per training run, which library prediction
        /// (right after training, or later through <c>-model_dir</c>) reads for the collision
        /// energy, instrument, rt_max and precursor window. Each holds what Carafe's training run
        /// records (AIGear, the training data loop): the run's path as <paramref name="runPaths"/>
        /// keys it (its stem without <c>-ms</c>), the instrument detected in the run (empty when
        /// Carafe recognizes none; not <c>-ms_instrument</c>), the run's collision energy, its
        /// rt_max (at least <c>-rt_max</c>), MS2 scan window and isolation range. The scan window is
        /// the export's measured m/z range, so it can differ from the declared one Carafe records
        /// by a fraction of a Th; prediction does not read it. The library fragment range and
        /// count, which Carafe never sets, keep JMeta's defaults.
        /// </summary>
        internal static IReadOnlyList<CarafeRunMeta> BuildRunMeta(IReadOnlyList<TrainingExport> exports,
            IReadOnlyDictionary<string, string> runPaths, OspreyTrainingSetOptions options, OspreyTrainingSet trainingSet)
        {
            var runs = new List<CarafeRunMeta>();
            foreach (var export in exports)
            {
                string stem = TrainingExportLocator.RunStem(export.Path);
                var isolation = export.IsolationRange;
                var scanWindow = export.Ms2ScanWindow ?? (CarafeRunMeta.DEFAULT_MIN_FRAGMENT_ION_MZ, CarafeRunMeta.DEFAULT_MAX_FRAGMENT_ION_MZ);
                runs.Add(new CarafeRunMeta
                {
                    MsFile = runPaths.TryGetValue(stem, out string path) ? path : stem,
                    MsInstrument = OspreyTrainingSet.GetCarafeInstrument(export.InstrumentModel) ?? string.Empty,
                    Activation = OspreyTrainingSet.GetActivation(export, options.Activation),
                    Analyzer = OspreyTrainingSet.GetAnalyzer(export, options.Analyzer),
                    Nce = trainingSet.GetCollisionEnergy(export).Nce,
                    MinFragmentIonMz = scanWindow.Lower,
                    MaxFragmentIonMz = scanWindow.Upper,
                    RtMax = OspreyTrainingSet.GetRtMax(export, options),
                    PrecursorMzMin = isolation.Lower,
                    PrecursorMzMax = isolation.Upper,
                });
            }
            return runs;
        }

        /// <summary>
        /// What the models were trained on, saved in the model file for a user choosing among
        /// models: the settings, the training data's size, charges, peptide lengths and
        /// modifications, and each run's acquisition from its export footer.
        /// </summary>
        internal static CarafeModelTraining BuildTrainingDescription(IReadOnlyList<TrainingExport> exports,
            IReadOnlyDictionary<string, string> runPaths, OspreyTrainingSetOptions options, OspreyTrainingSet trainingSet,
            TrainingSettings settings)
        {
            var forms = new Dictionary<string, PeptideForm>(StringComparer.Ordinal);
            foreach (var form in trainingSet.Rt.Select(r => r.Peptide).Concat(trainingSet.Ms2.Select(m => m.Precursor.Peptide)))
                forms[form.Sequence + @"|" + string.Join(@";", form.ModNames) + @"|" + string.Join(@";", form.ModSites)] = form;
            var runs = new List<CarafeModelTrainingRun>();
            foreach (var export in exports)
            {
                string stem = TrainingExportLocator.RunStem(export.Path);
                var scanWindow = export.Ms2ScanWindow;
                runs.Add(new CarafeModelTrainingRun
                {
                    Run = Footer(export, TrainingExportKeys.FILE_NAME) ?? stem,
                    MsFile = runPaths.TryGetValue(stem, out string path) ? path : stem,
                    InstrumentVendor = Footer(export, TrainingExportKeys.INSTRUMENT_VENDOR),
                    InstrumentModel = export.InstrumentModel,
                    Instrument = settings.Instrument ?? OspreyTrainingSet.GetCarafeInstrument(export.InstrumentModel) ?? string.Empty,
                    Activation = OspreyTrainingSet.GetActivation(export, options.Activation),
                    Analyzer = OspreyTrainingSet.GetAnalyzer(export, options.Analyzer),
                    Nce = trainingSet.GetCollisionEnergy(export).Nce,
                    NceSource = trainingSet.GetCollisionEnergy(export).Source,
                    DissociationMethods = export.DissociationMethods,
                    CollisionEnergies = export.CollisionEnergies,
                    CollisionEnergyUnit = trainingSet.GetCollisionEnergy(export).Unit,
                    Ms2MassAnalyzers = export.Ms2MassAnalyzers,
                    RtMin = FooterNumber(export, TrainingExportKeys.RT_MIN),
                    RtMax = FooterNumber(export, TrainingExportKeys.RT_MAX),
                    IsolationMzMin = FooterNumber(export, TrainingExportKeys.ISOLATION_MZ_MIN),
                    IsolationMzMax = FooterNumber(export, TrainingExportKeys.ISOLATION_MZ_MAX),
                    Ms2MzMin = scanWindow?.Lower,
                    Ms2MzMax = scanWindow?.Upper,
                    FragmentTolerance = FooterNumber(export, TrainingExportKeys.FRAGMENT_TOLERANCE),
                    FragmentToleranceUnit = Footer(export, TrainingExportKeys.FRAGMENT_TOLERANCE_UNIT),
                    Precursors = export.Records.Count,
                    PrecursorCharges = export.Records.GroupBy(r => (int)r.Charge).ToDictionary(g => g.Key, g => g.Count()),
                    RunQPass = export.RunQPass,
                    MaxQ = FooterNumber(export, TrainingExportKeys.MAX_Q),
                    OspreyVersion = Footer(export, TrainingExportKeys.VERSION),
                    SearchHash = Footer(export, TrainingExportKeys.SEARCH_HASH),
                    LibraryHash = Footer(export, TrainingExportKeys.LIBRARY_HASH),
                });
            }
            return new CarafeModelTraining
            {
                Fdr = settings.Fdr,
                MinCorrelation = settings.MinCorrelation,
                Masking = !settings.NoMasking,
                Seed = settings.Seed,
                Ms2Spectra = trainingSet.Ms2.Count,
                RtPeptideForms = trainingSet.Rt.Count,
                Ms2Charges = trainingSet.Ms2.GroupBy(m => m.Precursor.Charge).ToDictionary(g => g.Key, g => g.Count()),
                MinPeptideLength = forms.Count > 0 ? forms.Values.Min(f => f.Sequence.Length) : 0,
                MaxPeptideLength = forms.Count > 0 ? forms.Values.Max(f => f.Sequence.Length) : 0,
                Modifications = forms.Values.SelectMany(f => f.ModNames.Distinct())
                    .GroupBy(name => name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal),
                Runs = runs,
            };
        }

        /// <summary>
        /// The training set, logged with what it kept and why. The NCE of a run whose collision
        /// energy is in eV is calibrated on its spectra by the MS2 model the fine-tune starts
        /// from, loaded only when such a run needs it.
        /// </summary>
        private OspreyTrainingSet BuildTrainingSet(IReadOnlyList<TrainingExport> exports, OspreyTrainingSetOptions options,
            FineTuneOptions fineTune, PretrainedModels pretrained)
        {
            Ms2Model startModel = null;
            ChronologerModel reference = null;
            try
            {
                options.CalibrateNce = rows =>
                {
                    startModel ??= fineTune.Ms2Model != null
                        ? Ms2Model.FromFile(fineTune.Ms2Model, fineTune.Device, fineTune.MaskModloss)
                        : Ms2Model.FromPretrained(pretrained, fineTune.Device, fineTune.MaskModloss);
                    return NceCalibration.Calibrate(startModel, rows);
                };
                if (_settings.RtAlignment == RtAlignmentType.kde)
                {
                    // Every run onto one scale: the pretrained Chronologer's hydrophobic index, whatever model trains.
                    options.AlignmentReference = @"chronologer " + ChronologerFiles.VERSION + @" (pretrained)";
                    options.PredictHi = forms =>
                    {
                        reference ??= ChronologerModel.AlignmentReference(ChronologerFiles.Open());
                        return reference.Predict(forms);
                    };
                }
                var trainingSet = OspreyTrainingSet.Build(exports, options);
                Stats = trainingSet.Stats;
                Log(@"Training data: " + trainingSet.Stats);
                Log(@"Ions masked by rule: " + string.Join(@", ", trainingSet.Stats.MaskedBy
                    .OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + @" " + p.Value)));
                if (_settings.NoMasking)
                    Log(CarafeCommandLine.ARG_NO_MASKING.ArgumentText + @": training on every ion of the kept spectra");
                if (_settings.PredictsModloss && trainingSet.Stats.Ms2ModlossRows == 0)
                {
                    // Osprey measures the loss ions only when asked to, so a run in this mode over an
                    // export written without them would train the branch on nothing at all, quietly.
                    Log(@"WARNING: no training row carries neutral-loss ions, so the loss channels are " +
                        @"the pretrained model's. Export them with Osprey's --training-export-neutral-loss.");
                }
                foreach (var export in exports)
                {
                    var energy = trainingSet.GetCollisionEnergy(export);
                    Log(@"Collision energy of " + export.Path + @": " + energy);
                    if (energy.Calibration != null && energy.Calibration.AtLimit)
                    {
                        Log(string.Format(CultureInfo.InvariantCulture,
                            @"WARNING: {0} calibrated at NCE {1}, an end of the range scored ({2}-{3}); give its NCE with {4} if another fits better.",
                            export.Path, energy.Nce, NceCalibration.MIN_NCE, NceCalibration.MAX_NCE, CarafeCommandLine.ARG_NCE.ArgumentText));
                    }
                }
                return trainingSet;
            }
            finally
            {
                startModel?.Dispose();
                reference?.Dispose();
            }
        }

        /// <summary>
        /// With aligned runs (<c>-rt_align kde</c>), logs each run's map and how far the runs are from their median, and
        /// writes the maps beside the models (<see cref="ModelFiles.RT_MAPS"/>). Runs on one gradient train the RT model
        /// on their aligned minutes, so it predicts minutes itself, as a model that runs on its own (a targeted assay's
        /// library) needs. Runs on different gradients (<see cref="RtAlignment.IsWide"/>) have no minutes in common:
        /// Chronologer trains on the hydrophobic index, scored at the median map's normalized RT, and a library from it
        /// takes one run's minutes through the maps. Without alignment, removes maps an earlier run left in -o.
        /// </summary>
        private void UseAlignment(OspreyTrainingSet trainingSet, FineTuneOptions fineTune)
        {
            string path = Path.Combine(_settings.OutputDirectory, ModelFiles.RT_MAPS);
            var alignment = trainingSet.Alignment;
            if (trainingSet.Unaligned != null)
                Log(@"WARNING: RT rows not aligned onto the hydrophobic index (as " + CarafeCommandLine.ARG_RT_ALIGN.ArgumentText + @" none): " + trainingSet.Unaligned);
            foreach (string run in trainingSet.UnalignedRuns)
                Log(@"WARNING: RT rows left out, as the run cannot be aligned onto the hydrophobic index (its spectra still train MS2): " + run);
            if (alignment == null)
            {
                if (_settings.RtSelection == RtSelectionType.median)
                    Log(@"WARNING: Ignored " + CarafeCommandLine.ARG_RT_SELECT.ArgumentText + @" median: the runs are not aligned, so each form's RT row is its best observation's");
                File.Delete(path);
                return;
            }
            Log(@"RT alignment: " + alignment + (_settings.RtSelection == RtSelectionType.median ? @"; each form at the runs' median" : string.Empty));
            foreach (var (run, map, fit) in alignment.Runs)
            {
                Log(string.Format(CultureInfo.InvariantCulture, @"  {0}: {1:F2}-{2:F2} min onto HI {3:F2}-{4:F2} ({5} knots, {6})",
                    run, map.X[0], map.X[map.X.Count - 1], map.Y[0], map.Y[map.Y.Count - 1], map.X.Count, fit));
            }
            alignment.Write(path);
            if (!_settings.TrainRt)
                return;
            if (!alignment.IsWide)
            {
                Log(@"RT: the runs are on one gradient; the RT model trains on their aligned minutes and predicts minutes");
                return;
            }
            if (fineTune.RtModelType != RtModelType.chronologer)
            {
                Log(string.Format(@"WARNING: the runs are on different gradients, and {0} predicts one gradient's minutes: it trains on their " +
                    @"median, which is none of them. {1} chronologer trains on the hydrophobic index instead.", fineTune.RtModelType, CarafeCommandLine.ARG_RT_MODEL.ArgumentText));
                return;
            }
            if (fineTune.RtModel != null && ChronologerModel.IsNormalizedRtFile(fineTune.RtModel))
            {
                Log(@"WARNING: the saved model's Chronologer predicts the minutes of the gradient it was trained on, which runs of different " +
                    @"gradients do not share: Chronologer fine-tunes from its pretrained model instead.");
                fineTune.RtModel = null;
            }
            Log(@"RT: the runs are on different gradients; Chronologer trains on the hydrophobic index, and a library from it is iRT, " +
                @"or one run's minutes with " + CarafeCommandLine.ARG_RT_REFERENCE.ArgumentText);
            double rtMax = trainingSet.Stats.RtMax;
            fineTune.HiToRtNorm = hi => alignment.ToMinutes(hi) / rtMax;
        }

        /// <summary>
        /// The RT model a saved model is fine-tuned further as: <c>-rt_model</c>'s, else the saved model's. Its fine-tuned
        /// RT model (<paramref name="baseRt"/>) is the start when it is of that kind; one of the other kind is not, and
        /// the fine-tune starts from the pretrained model, as the log warns.
        /// </summary>
        private void SetBaseRtModel(FineTuneOptions fineTune, CarafeModelFile baseModel, string baseRt)
        {
            var baseType = baseRt != null ? RtPredictorLoader.GetRtModelType(baseRt) : baseModel.RtModelWithoutFineTuned;
            fineTune.RtModelType = _settings.RtModelType ?? baseType ?? LibrarySettings.DEFAULT_RT_MODEL;
            if (baseRt == null || baseType == fineTune.RtModelType)
            {
                fineTune.RtModel = baseRt;
                return;
            }
            Log(string.Format(@"WARNING: {2} {0}: the saved model's fine-tuned {1} RT model is not fine-tuned further; " +
                              @"the {0} RT model starts from its pretrained model.", fineTune.RtModelType, baseType, CarafeCommandLine.ARG_RT_MODEL.ArgumentText));
        }

        /// <summary>
        /// The saved MS2 model's origin: what its fine-tune started from (<c>-ms2_model</c>, the saved model's, else the
        /// pretrained one), and the release a model the file holds descends from: the saved model's, unknown from
        /// <c>-ms2_model</c>. A model the file does not hold is the pretrained one.
        /// </summary>
        private CarafeModelOrigin BuildMs2Origin(FineTuneOptions fineTune, CarafeModelFile baseModel, bool held)
        {
            string start = !_settings.TrainMs2 ? null
                : _settings.Ms2Model != null ? CarafeModelOrigin.START_MS2_MODEL
                : fineTune.Ms2Model != null ? CarafeModelOrigin.START_BASE
                : CarafeModelOrigin.START_PRETRAINED;
            string version = !held || start == CarafeModelOrigin.START_PRETRAINED ? PretrainedModels.VERSION
                : start == CarafeModelOrigin.START_BASE ? baseModel?.Ms2Origin?.Version
                : null;
            return new CarafeModelOrigin { Model = CarafeModelOrigin.ALPHAPEPTDEEP, Version = version, Start = start };
        }

        /// <summary>
        /// The saved RT model's origin: <paramref name="rtModel"/>, what its fine-tune started from (the saved model's of
        /// the same kind, else the pretrained one), and the release, which for a model of CarafeSharp's own lineage is
        /// that kind's pretrained one.
        /// </summary>
        private CarafeModelOrigin BuildRtOrigin(FineTuneOptions fineTune, CarafeModelFile baseModel, RtModelType rtModel)
        {
            string start = !_settings.TrainRt ? null
                : fineTune.RtModel != null ? CarafeModelOrigin.START_BASE
                : CarafeModelOrigin.START_PRETRAINED;
            string pretrainedVersion = rtModel == RtModelType.chronologer ? ChronologerFiles.VERSION : PretrainedModels.VERSION;
            string version = start == CarafeModelOrigin.START_BASE ? baseModel?.RtOrigin?.Version ?? pretrainedVersion : pretrainedVersion;
            return new CarafeModelOrigin { Model = rtModel.ToString(), Version = version, Start = start };
        }

        private static string Footer(TrainingExport export, string key)
        {
            return export.Metadata.TryGetValue(key, out string value) && !string.IsNullOrEmpty(value) ? value : null;
        }

        private static double? FooterNumber(TrainingExport export, string key)
        {
            string text = Footer(export, key);
            return text != null && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : null;
        }

        private void Log(string message)
        {
            _log.WriteLine(message);
            _log.Flush();
        }
    }
}
