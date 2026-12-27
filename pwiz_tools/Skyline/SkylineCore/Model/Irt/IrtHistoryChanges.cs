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
using System.Collections.Generic;
using System.Linq;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model.Irt
{
    /// <summary>
    /// The iRT values given to the library peptides of a redundant iRT database since it was opened. The iRT value of
    /// a peptide with a history is the median of all the values it has been given.
    /// </summary>
    public class IrtHistoryChanges
    {
        private readonly IrtDb _originalDb;
        private readonly Dictionary<Target, double> _newHistories = new Dictionary<Target, double>();

        public IrtHistoryChanges(IrtDb originalDb)
        {
            _originalDb = originalDb;
        }

        /// <summary>
        /// Remembers a new value for a peptide which has a history, and returns the iRT value the peptide should have.
        /// </summary>
        public double AddIrt(Target target, double newIrt)
        {
            var history = _originalDb?.GetHistory(target)?.ToArray();
            if (history == null || history.Length == 0)
                return newIrt;
            _newHistories[target] = newIrt;
            return new Statistics(history.Append(newIrt)).Median();
        }

        public void Remove(Target target)
        {
            _newHistories.Remove(target);
        }

        /// <summary>
        /// The values to add to the histories in a database, which leaves out those that have not changed by as much as
        /// the tolerance.
        /// </summary>
        public Dictionary<Target, double> GetHistoriesToAdd(IEnumerable<DbIrtPeptide> libraryPeptides, IrtDb db, double tolerance)
        {
            var histories = new Dictionary<Target, double>();
            foreach (var pep in libraryPeptides)
            {
                var saveIrt = pep.Irt;
                if (db.TryGetLatestHistory(pep.ModifiedTarget, out var dbLatest))
                {
                    if (_newHistories.TryGetValue(pep.ModifiedTarget, out var newIrt))
                        saveIrt = newIrt;
                    if (Math.Abs(dbLatest - saveIrt) < tolerance)
                        continue;
                }
                histories[pep.ModifiedTarget] = saveIrt;
            }
            return histories;
        }
    }
}
