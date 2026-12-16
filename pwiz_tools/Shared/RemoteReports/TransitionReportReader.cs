/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using pwiz.Skyline.RemoteReports.Sky;

namespace pwiz.Skyline.RemoteReports
{
    /// <summary>
    /// Makes the rows of a transition report from a .sky: one for each transition and result, or one
    /// with no result for a transition that has none.
    /// <para>
    /// One thread reads the XML a peptide at a time, and <see cref="ThreadCount"/> others turn the
    /// peptides into rows. Only a few peptides for each thread are in memory at once, whatever the
    /// size of the document.
    /// </para>
    /// <para>
    /// Differs from Skyline's report in leaving out small molecules, and the linked peptides and
    /// crosslinkers of crosslinked peptides.
    /// </para>
    /// </summary>
    public sealed class TransitionReportReader
    {
        private const int MIN_PEPTIDES_IN_MEMORY = 16;
        private const int PEPTIDES_PER_THREAD = 4;

        /// <summary>The rows of one peptide, in the order Skyline's report has them.</summary>
        public static IReadOnlyList<TransitionReportRow> GetRows(SkyPeptide peptide, SkyDocumentSettings settings)
        {
            var rows = new List<TransitionReportRow>();
            var group = peptide.Group;
            string unimodIds = peptide.GetUnimodIdSequence(settings);
            foreach (var precursor in peptide.Precursors)
            {
                var precursorPeaks = new Dictionary<SkyResultKey, SkyPrecursorPeak>();
                foreach (var precursorPeak in precursor.Peaks)
                    precursorPeaks.TryAdd(precursorPeak.Key, precursorPeak);
                foreach (var transition in precursor.Transitions)
                {
                    var transitionRow = new TransitionReportRow
                    {
                        Protein = group.DisplayName,
                        ProteinAccession = group.DisplayAccession,
                        ProteinGene = group.DisplayGene,
                        Peptide = peptide.Sequence,
                        PeptideModifiedSequenceUnimodIds = unimodIds,
                        PrecursorCharge = precursor.Charge,
                        PrecursorMz = precursor.PrecursorMz,
                        FragmentIon = transition.FragmentIon,
                        ProductCharge = transition.ProductCharge,
                        ProductMz = transition.ProductMz,
                    };
                    if (transition.Peaks.Count == 0)
                        rows.Add(transitionRow);
                    // OrderBy is stable, which keeps document order within a replicate
                    foreach (var peak in transition.Peaks.OrderBy(peak => peak.Key.ReplicateIndex))
                    {
                        precursorPeaks.TryGetValue(peak.Key, out var precursorPeak);
                        rows.Add(AddResult(transitionRow, peak, precursorPeak, settings));
                    }
                }
            }
            return rows;
        }

        private readonly SkyDocumentReader _reader;

        /// <param name="reader">The document, none of whose peptides have been read yet. The caller
        /// disposes it.</param>
        public TransitionReportReader(SkyDocumentReader reader)
        {
            _reader = reader;
        }

        /// <summary>
        /// The threads that turn peptides into rows. The default, up to 4, is usually all that the
        /// thread reading the XML can keep busy.
        /// </summary>
        public int ThreadCount { get; set; } = Math.Min(4, Environment.ProcessorCount);

        public CancellationToken CancellationToken { get; set; }

        /// <summary>
        /// The rows of each peptide, in the order Skyline's report has them. May be called only once,
        /// since it reads the document from start to end.
        /// </summary>
        public IEnumerable<IReadOnlyList<TransitionReportRow>> ReadPeptideRows()
        {
            using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken);
            var cancellationToken = cancellationTokenSource.Token;
            // Every peptide goes in both queues: the workers take them from one in any order, and this
            // thread takes them from the other in document order. The limit on the second keeps the
            // document from being read faster than its rows are used.
            using var peptidesToParse = new BlockingCollection<PeptideRows>();
            using var peptidesInOrder = new BlockingCollection<PeptideRows>(Math.Max(MIN_PEPTIDES_IN_MEMORY, ThreadCount * PEPTIDES_PER_THREAD));
            var readTask = StartThread(() => ReadDocument(peptidesToParse, peptidesInOrder, cancellationToken));
            var parseTasks = Enumerable.Range(0, ThreadCount).Select(_ => StartThread(() =>
            {
                foreach (var peptide in peptidesToParse.GetConsumingEnumerable(cancellationToken))
                    peptide.Parse();
            })).ToArray();
            try
            {
                foreach (var peptide in peptidesInOrder.GetConsumingEnumerable(cancellationToken))
                    yield return peptide.WaitForRows(cancellationToken);
                // Throws the error, if there was one, that ended the document early
                readTask.GetAwaiter().GetResult();
            }
            finally
            {
                cancellationTokenSource.Cancel();
                // The queues cannot be disposed until the threads are done with them. An error here
                // was either thrown above or comes from the cancellation.
                Task.WhenAll(parseTasks.Append(readTask)).ContinueWith(_ => { }, TaskScheduler.Default).Wait();
            }
        }

        private static TransitionReportRow AddResult(TransitionReportRow row, SkyTransitionPeak peak, SkyPrecursorPeak precursorPeak,
            SkyDocumentSettings settings)
        {
            var replicate = settings.Replicates[peak.Key.ReplicateIndex];
            var file = replicate.Files[peak.Key.FileIndex];
            row.IsotopeDotProduct = precursorPeak?.IsotopeDotProduct;
            row.DetectionQValue = precursorPeak?.QValue;
            row.Area = peak.Area;
            row.Background = peak.Background;
            row.RetentionTime = peak.RetentionTime;
            row.StartTime = peak.StartTime;
            row.EndTime = peak.EndTime;
            row.Fwhm = peak.Fwhm;
            row.ShapeCorrelation = peak.ShapeCorrelation;
            row.Truncated = peak.Truncated;
            row.ReplicateName = replicate.Name;
            row.FileName = file.FileName;
            row.TicArea = file.TicArea;
            row.AcquiredTime = file.AcquiredTime;
            return row;
        }

        private void ReadDocument(BlockingCollection<PeptideRows> peptidesToParse, BlockingCollection<PeptideRows> peptidesInOrder,
            CancellationToken cancellationToken)
        {
            try
            {
                foreach (var entry in _reader.ReadPeptides())
                {
                    var peptide = new PeptideRows(entry);
                    // Waits for room here first, so that the other queue never holds more
                    peptidesInOrder.Add(peptide, cancellationToken);
                    peptidesToParse.Add(peptide, cancellationToken);
                }
            }
            finally
            {
                peptidesToParse.CompleteAdding();
                peptidesInOrder.CompleteAdding();
            }
        }

        private static Task StartThread(Action action)
        {
            return Task.Factory.StartNew(action, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        /// <summary>A peptide waiting for a thread to make its rows.</summary>
        private sealed class PeptideRows
        {
            private readonly TaskCompletionSource<IReadOnlyList<TransitionReportRow>> _rows =
                new TaskCompletionSource<IReadOnlyList<TransitionReportRow>>();
            private SkyPeptideEntry _entry;

            public PeptideRows(SkyPeptideEntry entry)
            {
                _entry = entry;
            }

            public void Parse()
            {
                try
                {
                    _rows.SetResult(GetRows(_entry.Parse(), _entry.Settings));
                }
                catch (Exception exception)
                {
                    _rows.SetException(exception);
                }
                // The rows may wait a while to be used, but the XML is no longer needed
                _entry = null;
            }

            public IReadOnlyList<TransitionReportRow> WaitForRows(CancellationToken cancellationToken)
            {
                return _rows.Task.WaitAsync(cancellationToken).GetAwaiter().GetResult();
            }
        }
    }
}
