/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Based on Carafe (https://github.com/maccoss/carafe) main.java.ai.AIGear and
 *   main.java.input.CParameter (library-generation fields and their defaults)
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

using System.Text.Json.Serialization;
using pwiz.CarafeSharp.Core;

namespace pwiz.CarafeSharp.Proteome
{
    /// <summary>
    /// What a Carafe library-generation run (<c>-db</c> without <c>-ms</c>) predicts and writes.
    /// Defaults are Carafe's code defaults, which are not all its help text's: precursor
    /// charges 2 to 4, precursor m/z 300 to 2000, fragment m/z 200 to 1800, missed cleavages 2,
    /// decoy prefix <c>rev_</c>, NCE 27 and instrument Eclipse, device gpu (falling back to
    /// the CPU).
    /// </summary>
    public sealed class LibrarySettings
    {
        public const int DEFAULT_MIN_CHARGE = 2;
        public const int DEFAULT_MAX_CHARGE = 4;
        public const double DEFAULT_MIN_FRAGMENT_MZ = 200.0;
        public const double DEFAULT_MAX_FRAGMENT_MZ = 1800.0;
        public const int DEFAULT_TOP_FRAGMENTS = 20;
        public const int DEFAULT_MIN_FRAGMENTS = 2;
        public const int DEFAULT_MIN_FRAGMENT_NUMBER = 2;
        public const double DEFAULT_NCE = 27.0;
        public const string DEFAULT_INSTRUMENT = @"Eclipse";
        public const string DEFAULT_DECOY_PREFIX = @"rev_";
        public const string DEFAULT_LIBRARY_FORMAT = @"DIA-NN";
        public const string DEFAULT_TRAINING_TYPE = @"all";
        public const string DEFAULT_DEVICE = @"gpu";
        public const string DEFAULT_OUTPUT_DIRECTORY = @"./";

        /// <summary>
        /// CarafeSharp's RT model when neither <c>-rt_model</c> nor a model folder or saved model names one: Chronologer,
        /// which tracks the end of the gradient where AlphaPeptDeep's generic model plateaus (#4759: 12-17% more
        /// precursors at matched entrapment FDP on Stellar, Astral and ZT Scan). Carafe's is AlphaPeptDeep
        /// (<c>-rt_model alphapeptdeep</c>).
        /// </summary>
        public const RtModelType DEFAULT_RT_MODEL = Core.RtModelType.chronologer;

        /// <summary>Carafe's <c>n_peptides_per_batch</c>: peptidoforms per prediction batch.</summary>
        public const int DEFAULT_PEPTIDES_PER_BATCH = 200000;

        /// <summary>The FASTA to predict (<c>-db</c>): proteins, or peptides under NoCut.</summary>
        public string Database { get; set; }

        /// <summary><c>-o</c>; also where Carafe looks for models when no <c>-model_dir</c> is given.</summary>
        public string OutputDirectory { get; set; } = DEFAULT_OUTPUT_DIRECTORY;

        /// <summary>
        /// The <c>.blib</c> to write, in place of <see cref="OutputDirectory"/>'s fixed
        /// <c>carafe_spectral_library.blib</c>: a host (Osprey) names the library beside its own
        /// output. Null (CarafeSharp's command line) writes the fixed name. A TSV, when one is
        /// written, stays in <see cref="OutputDirectory"/>.
        /// </summary>
        public string OutputFile { get; set; }

        public DigestSettings Digest { get; set; } = new DigestSettings();

        public ModificationSettings Modifications { get; set; } = new ModificationSettings();

        /// <summary><c>-min_pep_mz</c>, inclusive.</summary>
        public double MinPrecursorMz { get; set; } = CarafeCommandLine.DEFAULT_MIN_PEPTIDE_MZ;

        /// <summary><c>-max_pep_mz</c>, inclusive.</summary>
        public double MaxPrecursorMz { get; set; } = CarafeCommandLine.DEFAULT_MAX_PEPTIDE_MZ;

        /// <summary><c>-min_pep_charge</c> to <c>-max_pep_charge</c>.</summary>
        public int[] Charges { get; set; } = { 2, 3, 4 };

        /// <summary><c>-lf_frag_mz_min</c>, inclusive.</summary>
        public double MinFragmentMz { get; set; } = DEFAULT_MIN_FRAGMENT_MZ;

        /// <summary><c>-lf_frag_mz_max</c>, inclusive.</summary>
        public double MaxFragmentMz { get; set; } = DEFAULT_MAX_FRAGMENT_MZ;

        /// <summary><c>-lf_top_n_frag</c>.</summary>
        public int TopFragments { get; set; } = DEFAULT_TOP_FRAGMENTS;

        /// <summary><c>-lf_min_n_frag</c>: precursors with fewer fragments are left out.</summary>
        public int MinFragments { get; set; } = DEFAULT_MIN_FRAGMENTS;

        /// <summary><c>-lf_frag_n_min</c>: the smallest b or y ion number kept.</summary>
        public int MinFragmentNumber { get; set; } = DEFAULT_MIN_FRAGMENT_NUMBER;

        /// <summary><c>-lf_type</c>.</summary>
        public string LibraryFormat { get; set; } = DEFAULT_LIBRARY_FORMAT;

        /// <summary>
        /// <c>-mode</c>: <see cref="CarafeMode.phosphorylation"/> predicts the H3PO4 neutral-loss
        /// fragments of phosphopeptides as well, from the MS2 model's modloss branch. Left out of
        /// the validity key in general mode, whose output it does not change, so a library
        /// predicted before the mode existed is still current.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public CarafeMode Mode { get; set; } = CarafeMode.general;

        /// <summary>True where the library carries neutral-loss fragments.</summary>
        [JsonIgnore]
        public bool PredictsModloss
        {
            get { return Mode == CarafeMode.phosphorylation; }
        }

        /// <summary><c>-decoy_prefix</c>: marks decoy proteins, for the TSV Decoy column without <c>-fast</c>.</summary>
        public string DecoyPrefix { get; set; } = DEFAULT_DECOY_PREFIX;

        /// <summary>
        /// <c>-fast</c>: Carafe's parquet path, which the GUI always uses. It writes 0 in every
        /// TSV Decoy cell and is the only path that writes a Skyline .blib.
        /// </summary>
        public bool Fast { get; set; }

        /// <summary><c>-nce</c>.</summary>
        public double Nce { get; set; } = DEFAULT_NCE;

        /// <summary>True when <c>-nce</c> was given, which a saved model (<c>-model</c>) does not override.</summary>
        public bool UserNce { get; set; }

        /// <summary>The instrument name predicted for: <c>-ms_instrument</c>, else Carafe's default.</summary>
        public string Instrument { get; set; } = DEFAULT_INSTRUMENT;

        /// <summary>True when <c>-ms_instrument</c> was given, which a model folder's meta.json does not override.</summary>
        public bool UserInstrument { get; set; }

        /// <summary>
        /// The activation predicted for (<c>-activation</c>: beam-CID, reCID), else the training
        /// run's; null predicts with the acquisition layer's activation columns zero.
        /// </summary>
        public string Activation { get; set; }

        /// <summary>True when <c>-activation</c> was given.</summary>
        public bool UserActivation { get; set; }

        /// <summary>The MS2 analyzer predicted for (<c>-analyzer</c>: Orbitrap, LIT, ToF), else the training run's; null as for <see cref="Activation"/>.</summary>
        public string Analyzer { get; set; }

        /// <summary>True when <c>-analyzer</c> was given.</summary>
        public bool UserAnalyzer { get; set; }

        /// <summary>
        /// <c>-rt_max</c>, the training gradient length: above 0 the library RT is
        /// <c>rt_max * rt_pred</c> in minutes, else iRT.
        /// </summary>
        public double RtMax { get; set; }

        /// <summary>True when <c>-rt_max</c> was given, which a saved model (<c>-model</c>) does not override.</summary>
        public bool UserRtMax { get; set; }

        /// <summary>
        /// A saved fine-tuned model to predict with (<c>-model</c>, a <see cref="CarafeModelFile"/>):
        /// its models, and its training run's NCE, instrument and rt_max unless given, with the
        /// command line's m/z ranges.
        /// </summary>
        public string ModelFile { get; set; }

        /// <summary>
        /// The Carafe model folder to predict with: <c>-model_dir</c>. Without it Carafe looks in
        /// the output folder, so fine-tuned models found there are used either way.
        /// </summary>
        public string ModelDirectory { get; set; }

        /// <summary>
        /// Apply the model folder's meta.json as Carafe's <c>-model_dir</c> branch does
        /// (<see cref="CarafeModelDirectory.ApplyModelDirectoryOverrides"/>); true for
        /// <c>-model_dir</c>.
        /// </summary>
        public bool ApplyModelDirectoryMeta { get; set; }

        /// <summary>
        /// Apply the state a training run leaves for the library predicted right after it
        /// (<see cref="CarafeModelDirectory.ApplyTrainingRunOverrides"/>); true when the library
        /// follows training in the same run.
        /// </summary>
        public bool ApplyTrainingRunMeta { get; set; }

        /// <summary>
        /// Predict with the model folder's safetensors models when a Carafe checkpoint is beside
        /// them: set for the library a training run predicts, so it uses the models that run
        /// wrote, not checkpoints an earlier Carafe run left in the same folder. Without it a
        /// folder's Carafe checkpoints come first, as <c>-model_dir</c> reads them.
        /// </summary>
        public bool PreferSafetensors { get; set; }

        /// <summary>
        /// <c>-ccs</c>: predict each precursor's timsTOF ion mobility (1/K0) with the CCS model, the
        /// model folder's Carafe <c>ccs_model.pt</c> when it has one, else the pretrained one.
        /// </summary>
        public bool PredictIonMobility { get; set; }

        /// <summary><c>-tf</c>, read only with <c>-model_dir</c>: which of its models to use.</summary>
        public string TrainingType { get; set; } = DEFAULT_TRAINING_TYPE;

        /// <summary><c>-device</c>: cpu or gpu.</summary>
        public string Device { get; set; } = DEFAULT_DEVICE;

        /// <summary><c>-pairing_manifest</c>: adds a DecoyPairs table to a .blib.</summary>
        public string PairingManifest { get; set; }

        /// <summary>
        /// <c>-library_contract</c>: check the library against the Osprey library contract before
        /// predicting and after writing, refuse or discard on a violation, and mark the .blib as
        /// meeting it. Needs a .blib output and the pairing manifest.
        /// </summary>
        public bool LibraryContract { get; set; }

        /// <summary><c>-pretrained</c> (CarafeSharp only): the AlphaPeptDeep pretrained_models.zip.</summary>
        public string PretrainedModels { get; set; }

        /// <summary>
        /// The command line this run was given, as one line of text, recorded in the .blib it
        /// writes (<c>LibMetadata</c>, key <c>carafe.command</c>) so the library carries how it
        /// was made. Null (settings built in code) records nothing. Provenance, not a setting:
        /// left out of the validity key, so the same options spelled another way (Carafe's
        /// underscores, a different order) find the library current. Leaving it out changed every
        /// key once: a library or model written before that is predicted or trained again on its
        /// next run, as after a version change.
        /// </summary>
        [JsonIgnore]
        public string CommandLine { get; set; }

        /// <summary>
        /// <c>-rt_model</c> (CarafeSharp only), or null when it is not given: then the model folder's or saved
        /// model's RT model, else <see cref="DEFAULT_RT_MODEL"/>. A model that differs from a fine-tuned RT model
        /// replaces it with its own pretrained model.
        /// </summary>
        public RtModelType? RtModelType { get; set; }

        /// <summary>
        /// <c>-rt_reference</c> (CarafeSharp only): the training run, by name or the end of it, whose minutes a library from
        /// a model trained with <c>-rt_align kde</c> takes, instead of the runs' median; null for the median, or iRT when
        /// the runs are on different gradients.
        /// </summary>
        public string RtReference { get; set; }

        /// <summary>Peptidoforms per prediction batch.</summary>
        public int PeptidesPerBatch { get; set; } = DEFAULT_PEPTIDES_PER_BATCH;
    }
}
