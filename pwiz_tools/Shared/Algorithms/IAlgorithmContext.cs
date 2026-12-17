/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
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
using System.Threading;

namespace pwiz.Algorithms
{
    /// <summary>
    /// What the host gives an algorithm while it runs: a way to stop early and a way to report
    /// progress and non-fatal findings. Algorithms are called synchronously on a thread of the
    /// host's choosing; they must not create UI and must not block on it.
    /// </summary>
    public interface IAlgorithmContext
    {
        /// <summary>
        /// Signalled when the input changed or the user cancelled. Long-running algorithms
        /// should poll it and may throw <see cref="System.OperationCanceledException"/>.
        /// </summary>
        CancellationToken CancellationToken { get; }

        /// <summary>
        /// Reports progress as a percentage (0-100) with an optional message. The host may show it
        /// in its progress UI; calling it often is fine.
        /// </summary>
        void ReportProgress(int percentComplete, string message);

        /// <summary>
        /// Records a non-fatal finding (a skipped feature, a fallback taken, a quality warning).
        /// The host collects these and shows them to the user after the run. For a fatal problem
        /// throw an exception instead; the host reports its message and leaves its data unchanged.
        /// </summary>
        void Warn(string message);
    }
}
