/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2009 University of Washington - Seattle, WA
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
using System.Threading;
using Microsoft.Data.Sqlite;
using pwiz.Common.Database;
using pwiz.ProteomeDatabase.DataModel;

namespace pwiz.ProteomeDatabase.API
{
    /// <summary>
    /// Public API for the digestion of the proteome by a particular enzyme.
    /// </summary>
    public class Digestion
    {
        public Digestion(ProteomeDb proteomeDb)
        {
            ProteomeDb = proteomeDb;
        }

        public ProteomeDb ProteomeDb {get; private set;}

        public bool? UseSubsequenceTable { get; set; }

        public List<Protein> GetProteinsWithSequence(String sequence)
        {
            return GetProteinsWithSequences(new[] { sequence }, CancellationToken.None)[sequence];
        }

        /// <param name="connection">A connection from <see cref="API.ProteomeDb.OpenConnection"/>, for a caller looking up many sequences one at a time</param>
        /// <param name="sequence">The sequence to look for</param>
        public List<Protein> GetProteinsWithSequence(SqliteConnectionWithLock connection, String sequence)
        {
            return GetProteinsWithSequences(connection, new[] {sequence}, CancellationToken.None)[sequence];
        }

        public IDictionary<String, List<Protein>> GetProteinsWithSequences(IEnumerable<string> sequences,  CancellationToken cancellationToken)
        {
            using var connection = ProteomeDb.OpenConnection();
            return GetProteinsWithSequences(connection, sequences, cancellationToken);
        }

        public IDictionary<String, List<Protein>> GetProteinsWithSequences(SqliteConnectionWithLock connection,
            IEnumerable<string> sequences, CancellationToken cancellationToken)
        {
            var sequenceList = sequences.Where(s => !string.IsNullOrEmpty(s)).ToArray();
            var proteinIds = GetProteinIdsThatMightHaveSequence(connection.Connection, sequenceList);
            var results = new Dictionary<string, List<Protein>>();
            var proteins = ProteomeDb.GetProteinsWithIds(connection.Connection, proteinIds);
            var count = 0;
            foreach (var s in sequenceList.Distinct())
            {
                results.Add(s, proteins.Where(p => p.Sequence.IndexOf(s, StringComparison.Ordinal) >= 0).ToList());
                if ((count++ % 100) == 0 && cancellationToken.IsCancellationRequested)
                {
                    return null;
                }
            }
            return results;
        }

        internal IList<long> GetProteinIdsThatMightHaveSequence(SqliteConnection connection, ICollection<string> sequencesToLookFor)
        {
            Func<ICollection<String>, IEnumerable<long>> functionToCall;
            IList<String> uniqueStrings;
            bool useSubsequenceTable;
            if (UseSubsequenceTable.HasValue)
            {
                useSubsequenceTable = UseSubsequenceTable.Value;
            }
            else
            {
                useSubsequenceTable = ProteomeDb.Schema.IsDigested &&
                                      !sequencesToLookFor.Any(s => s.Length < ProteomeDb.MIN_SEQUENCE_LENGTH);
            }
            if (useSubsequenceTable)
            {
                functionToCall = batchedArgs => QuerySubsequencesTableForSubstrings(connection, batchedArgs);
                uniqueStrings = RemoveSuperstrings(sequencesToLookFor
                    .Select(s => s.Substring(0, Math.Min(s.Length, ProteomeDb.MAX_SEQUENCE_LENGTH))));
            }
            else
            {
                functionToCall = batchedArgs => QueryProteinTableForSubstrings(connection, batchedArgs);
                uniqueStrings = RemoveSuperstrings(sequencesToLookFor);
            }
            return ProteomeDb.BatchUpArgumentsForFunction(functionToCall, uniqueStrings, 500).Distinct().ToArray();
        }

        /// <summary>
        /// Removes all strings from the list which contain another string in the list.
        /// </summary>
        private static List<String> RemoveSuperstrings(IEnumerable<String> strings)
        {
            IGrouping<int, String>[] stringsByLength = strings.Distinct().ToLookup(s => s.Length).ToArray();
            Array.Sort(stringsByLength, (group1, group2)=>group1.Key.CompareTo(group2.Key));

            List<String> returnedStrings = new List<string>();
            // Add strings in order from shortest to longest.
            // Skip any string which contains a string that is already going to be return.
            foreach (IGrouping<int, String> grouping in stringsByLength)
            {
                int lastGroupEnd = returnedStrings.Count;
                if (lastGroupEnd == 0)
                {
                    returnedStrings.AddRange(grouping);
                    continue;
                }
                foreach (String nextString in grouping)
                {
                    if (returnedStrings.Take(lastGroupEnd)
                        .Any(s => nextString.IndexOf(s, StringComparison.Ordinal) >= 0))
                    {
                        continue;
                    }
                    returnedStrings.Add(nextString);
                }
            }
            return returnedStrings;
        }

        /// <summary>
        /// Use the ProteomeDbSubsequences table to find the protein ids which might contain
        /// one of the specified strings. A subsequence holds at most
        /// <see cref="API.ProteomeDb.MAX_SEQUENCE_LENGTH"/> residues, so a string that long is
        /// looked up exactly, a shorter one as the start of a subsequence, and one shorter than
        /// <see cref="API.ProteomeDb.MIN_SEQUENCE_LENGTH"/> anywhere in it.
        /// </summary>
        private IEnumerable<long> QuerySubsequencesTableForSubstrings(SqliteConnection connection, ICollection<string> sequenceList)
        {
            var exactMatches = new List<string>();
            var likePatterns = new List<string>();
            foreach (String seq in sequenceList)
            {
                if (seq.Length >= ProteomeDb.MAX_SEQUENCE_LENGTH)
                    exactMatches.Add(seq);
                else if (seq.Length >= ProteomeDb.MIN_SEQUENCE_LENGTH)
                    likePatterns.Add(seq + @"%");
                else
                    likePatterns.Add(@"%" + seq + @"%");
            }
            var schema = ProteomeDb.Schema;
            using var cmd = SqliteOperations.CreateCommand(connection,
                schema.SelectSubsequenceProteinIds(exactMatches.Count, likePatterns.Count));
            for (int i = 0; i < exactMatches.Count; i++)
                SqliteOperations.SetParameter(cmd, schema.SequenceParameter(i), exactMatches[i]);
            for (int i = 0; i < likePatterns.Count; i++)
                SqliteOperations.SetParameter(cmd, schema.PatternParameter(i), likePatterns[i]);
            var proteinIds = new List<long>();
            using var reader = new SqliteRowReader(cmd);
            int iBytes = reader.Ordinal(nameof(DbSubsequence.ProteinIdBytes));
            while (reader.Read())
                proteinIds.AddRange(DbSubsequence.BytesToProteinIds(reader.GetBlob(iBytes)));
            return proteinIds;
        }

        private IEnumerable<long> QueryProteinTableForSubstrings(SqliteConnection connection, ICollection<string> sequenceList)
        {
            var schema = ProteomeDb.Schema;
            using var cmd = SqliteOperations.CreateCommand(connection, schema.SelectProteinIdsWithSubstrings(sequenceList.Count));
            int i = 0;
            foreach (String seq in sequenceList)
                SqliteOperations.SetParameter(cmd, schema.PatternParameter(i++), @"%" + seq + @"%");
            var proteinIds = new List<long>();
            using var reader = new SqliteRowReader(cmd);
            int iId = reader.Ordinal(nameof(DbProtein.Id));
            while (reader.Read())
                proteinIds.Add(reader.GetInt64(iId));
            return proteinIds;
        }
    }
}
