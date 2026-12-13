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
using pwiz.Osprey.Core;

namespace pwiz.Osprey.IO
{
    /// <summary>
    /// Computes the run peptide q-value of every row of a first-pass stub scores parquet, which
    /// stores each row's score and run precursor q-value but not its run peptide q-value.
    ///
    /// <para>A run's peptide q-values are a competition over that run's scores, decoy flags and
    /// peptides. The stub holds the first two for every row the run scored, in the order they
    /// were scored, and the library holds the peptide of each <c>entry_id</c>, so a reader that
    /// has the library gets the values the writer had, bit for bit. Osprey.IO must not depend
    /// on Osprey.FDR, so the competition itself is handed in.</para>
    /// </summary>
    public sealed class StubRunPeptideQ
    {
        /// <summary>
        /// One run's peptide q-values, by row, from the run's scores, decoy flags, entry ids and
        /// peptides, all by row.
        /// </summary>
        public delegate double[] Competition(double[] scores, bool[] isDecoys, uint[] entryIds, string[] peptides);

        /// <summary>
        /// For a reader that does not use the run peptide q-value: every row gets NaN, so a use
        /// added later is visible instead of reading as a passing or failing value.
        /// </summary>
        public static readonly StubRunPeptideQ NOT_READ = new StubRunPeptideQ(false);

        /// <summary>
        /// For a reader of a file that stores the run peptide q-value, as a reconciled stub and
        /// a second-pass sidecar do: asked to compute one, it throws, because the file is not
        /// what the reader took it for.
        /// </summary>
        public static readonly StubRunPeptideQ STORED = new StubRunPeptideQ(true);

        private readonly LibraryIdentity _identity;
        private readonly Competition _competition;
        private readonly bool _stored;

        private StubRunPeptideQ(bool stored)
        {
            _stored = stored;
        }

        /// <summary>True for <see cref="NOT_READ"/>: nothing is computed and every row reads NaN.</summary>
        public bool IsNotRead
        {
            get { return !_stored && _competition == null; }
        }

        /// <param name="identity">The library the stubs were scored against.</param>
        /// <param name="competition">The run peptide competition the writer ran.</param>
        public StubRunPeptideQ(LibraryIdentity identity, Competition competition)
        {
            _identity = identity ?? throw new ArgumentNullException(nameof(identity));
            _competition = competition ?? throw new ArgumentNullException(nameof(competition));
        }

        /// <summary>
        /// The run peptide q-value of each row of the stub at <paramref name="path"/>, from every
        /// row's entry id, decoy flag and score in file order.
        /// </summary>
        public double[] Compute(string path, uint[] entryIds, bool[] isDecoys, double[] scores)
        {
            if (_stored)
            {
                // Exception text for internal diagnostics, not displayed to user
                throw new DefectException(string.Format(
                    @"{0} was read as a file that stores the run peptide q-value, and it does not.", path));
            }
            if (_competition == null)
            {
                var notRead = new double[scores.Length];
                for (int i = 0; i < notRead.Length; i++)
                    notRead[i] = double.NaN;
                return notRead;
            }
            var peptides = new string[entryIds.Length];
            for (int i = 0; i < entryIds.Length; i++)
            {
                var entry = _identity.Find(entryIds[i]);
                if (entry == null)
                {
                    // Exception text for internal diagnostics, not displayed to user
                    throw new DefectException(string.Format(
                        @"{0}: entry_id {1} is not in the library, so the run peptide q-values cannot be computed.",
                        path, entryIds[i]));
                }
                peptides[i] = entry.ModifiedSequence ?? string.Empty;
            }
            return _competition(scores, isDecoys, entryIds, peptides);
        }

        /// <summary>
        /// A reader was given the wrong source, or a library the stub was not scored against: a
        /// programming defect and not an unreadable file, so a reader that reports a file it
        /// cannot read as absent lets this through.
        /// </summary>
        public sealed class DefectException : InvalidOperationException
        {
            public DefectException(string message) : base(message)
            {
            }
        }
    }
}
