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

using System.Collections.Generic;
using System.IO;
using System.Linq;
using pwiz.Osprey.IO;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// A tiny Osprey search result for the known-template tests, written with Osprey's own blib
    /// writer: one spectrum per identification, with the peptide's fragments as its peaks and a
    /// <c>RetentionTimes</c> row giving its run, apex, boundaries and q-value.
    /// </summary>
    internal static class PipelineBlib
    {
        /// <summary>Boundaries reported at this fraction of the elution profile's height.</summary>
        private const double BOUNDARY_FRACTION = 0.05;

        /// <summary>Writes the identifications, each a run file, a peptide of a synthetic run and its q-value.</summary>
        public static void Write(string path, IEnumerable<(string RunPath, PipelineSyntheticRun.Peptide Peptide, double QValue)> identifications)
        {
            using var writer = new OspreyBlibWriter(path);
            writer.BeginBatch();
            var sourceIds = new Dictionary<string, long>();
            foreach (var (runPath, peptide, qValue) in identifications)
            {
                if (!sourceIds.TryGetValue(runPath, out long sourceId))
                {
                    sourceId = writer.AddSourceFile(Path.GetFullPath(runPath), Path.GetFileName(path), 0.01);
                    sourceIds.Add(runPath, sourceId);
                }

                var shape = peptide.Shape;
                var (start, end) = shape.HeightCrossings(BOUNDARY_FRACTION);
                long refId = writer.AddSpectrum(peptide.Sequence, peptide.Sequence, peptide.PrecursorMz, 2,
                    shape.Mode, start, end, peptide.Fragments.Select(f => f.Mz).ToArray(),
                    peptide.Fragments.Select(f => (float)f.Area).ToArray(), qValue, sourceId, 1, 0.0);
                writer.AddRetentionTime(refId, sourceId, shape.Mode, start, end, qValue, true);
            }

            writer.CommitBatch();
            writer.Complete();
        }
    }
}
