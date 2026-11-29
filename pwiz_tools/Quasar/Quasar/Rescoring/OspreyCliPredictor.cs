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
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using pwiz.Osprey.Core;
using pwiz.Osprey.IO;

namespace pwiz.Quasar.Rescoring
{
    /// <summary>
    /// Prediction through Osprey's command line (<c>--task PredictLibrary --precursors</c>) with a
    /// tuned model: the route the prototype used (<c>predict.sh</c>), because the prediction is not
    /// reachable in process through a public API. The precursor-table route predicts CCS whether
    /// or not it is asked (CarafeSharp's LibraryGenerator), about 30% of the prediction time; the
    /// CCS is read back from the library only when asked, so a run without ion mobility caches
    /// entries without it.
    /// </summary>
    public sealed class OspreyCliPredictor : IPrecursorPredictor
    {
        /// <summary>The column separator of the precursor table.</summary>
        private const char TAB = '\t';

        private readonly string _ospreyExe;
        private readonly string _modelPath;
        private readonly int _threads;
        private readonly Action<string> _log;

        public OspreyCliPredictor(string ospreyExe, string modelPath, int threads, Action<string> log)
        {
            _ospreyExe = ospreyExe;
            _modelPath = modelPath;
            _threads = threads;
            _log = log;
            Identity = string.Join(@";", @"osprey-predict-library", ModelHash(modelPath), @"rt chronologer",
                @"frag-mz 200-1960", @"top 20", @"min 2");
        }

        public string Identity { get; }

        public List<PredictedPrecursor> Predict(IReadOnlyList<PredictionRequest> requests, string workDirectory, bool withCcs)
        {
            string table = Path.Combine(workDirectory, @"precursors.tsv");
            string blib = Path.Combine(workDirectory, @"predicted.blib");
            using (var writer = new StreamWriter(table, false, new UTF8Encoding(false)))
            {
                writer.Write(string.Join(TAB, @"sequence", @"mods", @"mod_sites", @"charge", @"protein_id"));
                writer.Write('\n');
                foreach (var request in requests)
                {
                    if (!request.Form.TryGetAlphabaseMods(out string names, out string sites))
                        continue;
                    writer.Write(string.Join(TAB, request.Form.Sequence, names, sites,
                        request.Form.Charge.ToString(CultureInfo.InvariantCulture), request.Proteins));
                    writer.Write('\n');
                }
            }
            var arguments = new[]
            {
                @"--task", @"PredictLibrary", @"--precursors", table, @"--model", _modelPath, @"-o", blib,
                @"--device", @"cpu", @"--threads", _threads.ToString(CultureInfo.InvariantCulture), @"--rt-model", @"chronologer",
                @"--lf-frag-mz-min", @"200", @"--lf-frag-mz-max", @"1960", @"--lf-top-n-frag", @"20", @"--lf-min-n-frag", @"2"
            };
            var start = new ProcessStartInfo(_ospreyExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = workDirectory
            };
            foreach (string argument in arguments)
                start.ArgumentList.Add(argument);
            string logPath = Path.Combine(workDirectory, @"predict.log");
            _log(string.Format(QuasarResources.Rescore_Predicting__0__precursors_with__1_, requests.Count, _ospreyExe));
            int exitCode;
            using (var log = new StreamWriter(logPath, false, new UTF8Encoding(false)))
            using (var process = new Process())
            {
                process.StartInfo = start;
                object logLock = new object();
                DataReceivedEventHandler write = (_, e) =>
                {
                    if (e.Data == null)
                        return;
                    lock (logLock)
                        log.WriteLine(e.Data);
                };
                process.OutputDataReceived += write;
                process.ErrorDataReceived += write;
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                process.WaitForExit();
                exitCode = process.ExitCode;
            }
            if (exitCode != 0 || !File.Exists(blib))
            {
                string tail = File.Exists(logPath) ? string.Join(Environment.NewLine, File.ReadLines(logPath).TakeLast(10)) : string.Empty;
                throw new IOException(string.Format(QuasarResources.Rescore_Prediction_failed__exit_code__0____1_, exitCode, tail));
            }
            var entries = new BlibLoader(new FragmentToleranceConfig { Tolerance = 20.0, Unit = ToleranceUnit.Ppm }, _threads).Load(blib);
            var ionMobility = withCcs ? PredictionCache.ReadIonMobility(blib) : null;
            return entries.Select(e =>
            {
                if (ionMobility != null && ionMobility.TryGetValue((e.ModifiedSequence, e.Charge), out var im))
                    return new PredictedPrecursor(e, im.IonMobility, im.Ccs);
                return new PredictedPrecursor(e);
            }).ToList();
        }

        /// <summary>The model file's length and SHA-256: the model's identity whatever its path.</summary>
        private static string ModelHash(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(stream);
                return stream.Length.ToString(CultureInfo.InvariantCulture) + @"-" +
                       string.Concat(bytes.Take(16).Select(b => b.ToString(@"x2", CultureInfo.InvariantCulture)));
            }
        }
    }
}
