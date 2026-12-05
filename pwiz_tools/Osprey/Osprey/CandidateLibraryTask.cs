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
using System.IO;
using System.Linq;
using pwiz.CarafeSharp.Proteome;
using pwiz.CarafeSharp.Tasks;
using pwiz.Common.Pipeline;
using pwiz.Osprey.Core;
using pwiz.Osprey.IO;

namespace pwiz.Osprey
{
    /// <summary>
    /// A library phase of the one command whose library is Quasar's candidate file
    /// (<see cref="QuasarCandidates"/>) rather than a FASTA digest: the candidates the phase keeps
    /// are written as a precursor table, predicted, and written as the phase's library with each
    /// target and its decoy paired as the file pairs them (the decoy the target competed against
    /// in Quasar's search, so the selection stays fair). The same phase as the FASTA's in every
    /// other way: its inputs and output declared for <c>--task-files</c>, its output stamped so a
    /// re-run finds it current.
    /// </summary>
    internal sealed class CandidateLibraryTask : CarafeTask
    {
        private readonly string _name;
        private readonly LibrarySettings _settings;
        private readonly string _candidatesPath;
        private readonly bool _training;
        private readonly string _outputPath;
        private readonly string _workDirectory;
        private readonly OspreyConfig _config;

        /// <param name="name">The phase's task name.</param>
        /// <param name="settings">The prediction's settings.</param>
        /// <param name="candidatesPath">The candidate file.</param>
        /// <param name="training">True for the tuning runs' library: every pair but the entrapment ones.</param>
        /// <param name="outputPath">The library the phase writes.</param>
        /// <param name="workDirectory">Where the precursor table and the unpaired prediction go.</param>
        /// <param name="config">The run's configuration: the fragment tolerance the prediction is read back with, the threads, the command.</param>
        public CandidateLibraryTask(string name, LibrarySettings settings, string candidatesPath, bool training,
            string outputPath, string workDirectory, OspreyConfig config)
        {
            _name = name;
            _settings = settings;
            _candidatesPath = candidatesPath;
            _training = training;
            _outputPath = outputPath;
            _workDirectory = workDirectory;
            _config = config;
        }

        public override string Name => _name;

        public override IEnumerable<string> Inputs(TaskContext ctx)
        {
            yield return _candidatesPath;
            foreach (string input in PredictLibraryTask.Inputs(_settings))
                yield return input;
        }

        public override IEnumerable<string> Outputs(TaskContext ctx)
        {
            yield return _outputPath;
        }

        public override string ValidityKey(TaskContext ctx)
        {
            // The table prediction's key over the candidate file, which the table is made from
            string key = new PredictPrecursorTableTask(_settings, _candidatesPath, _outputPath).ValidityKey(ctx);
            return key + (_training ? @";quasar-candidates-training" : @";quasar-candidates");
        }

        public override bool Run(TaskContext ctx)
        {
            // The stamp first, before the run touches a setting, so it carries the key the next
            // run's resume check computes.
            var stamp = OutputStamp(ctx);
            var output = Context(ctx).Output;
            Func<QuasarCandidate, bool> include = _training ? row => !row.Entrapment : row => true;
            var candidates = QuasarCandidates.Read(_candidatesPath);
            Directory.CreateDirectory(_workDirectory);
            string stem = Path.GetFileNameWithoutExtension(_outputPath);
            string table = Path.Combine(_workDirectory, stem + TextUtil.EXT_TSV);
            string unpaired = Path.Combine(_workDirectory, stem + LibraryBuildWorkflow.UNPAIRED_SUFFIX + LibrarySource.EXT_BLIB);
            int precursors = candidates.WritePrecursorTable(table, include);
            output.WriteLine(OspreyResources.LibraryBuildWorkflow_RunCandidatePrediction_Predicting__0_N0__of_the__1_N0__candidate_precursors_of__2_,
                precursors, candidates.Rows.Count, _candidatesPath);
            _settings.OutputFile = unpaired;
            _settings.OutputDirectory = _workDirectory;
            // The CCS only when asked for (--ccs, or timsTOF runs): the search does not read it yet
            new LibraryGenerator(_settings, output) { PrecursorTablePath = table, PredictTableIonMobility = false }.Run();
            var loader = new BlibLoader(_config.FragmentTolerance, _config.NThreads);
            var predicted = loader.Load(unpaired);
            var paired = candidates.PairPredicted(predicted, include);
            var ionMobilities = _settings.PredictIonMobility
                ? PairedIonMobilities(unpaired, predicted, loader.RefSpectraIds, paired)
                : null;
            string decoyPrefix = candidates.DecoyPrefix;
            LibraryBlibWriter.Write(_outputPath, paired, @"quasar-candidates", _config.NThreads,
                decoyPrefix != null ? new[] { decoyPrefix } : null, _config.CommandLine, stamp: stamp,
                ionMobilities: ionMobilities);
            output.WriteLine(OspreyResources.LibraryBuildWorkflow_RunCandidatePrediction_Wrote__0_N0__target_decoy_pairs_to__1_,
                paired.Count / 2, _outputPath);
            return true;
        }

        public override string Completion(TimeSpan elapsed)
        {
            return @"Time used for spectral library generation: " + Seconds(elapsed) + @" s.";
        }

        /// <summary>
        /// The ion mobility each paired entry's prediction has in the unpaired library, in the
        /// paired entries' order (null where it has none), so the paired library keeps the CCS
        /// the prediction made. <paramref name="refSpectraIds"/> are the unpaired library's ids of
        /// <paramref name="predicted"/>, in its order.
        /// </summary>
        private static IReadOnlyList<BlibIonMobility> PairedIonMobilities(string unpaired, IReadOnlyList<LibraryEntry> predicted,
            IReadOnlyList<long> refSpectraIds, IReadOnlyList<LibraryEntry> paired)
        {
            var byRefId = BlibIonMobility.Read(unpaired);
            var byKey = new Dictionary<string, BlibIonMobility>(StringComparer.Ordinal);
            for (int i = 0; i < predicted.Count; i++)
            {
                if (byRefId.TryGetValue(refSpectraIds[i], out var mobility))
                    byKey[QuasarCandidates.EntryKey(predicted[i])] = mobility;
            }
            return paired.Select(entry => byKey.TryGetValue(QuasarCandidates.EntryKey(entry), out var mobility) ? mobility : null)
                .ToArray();
        }
    }
}
