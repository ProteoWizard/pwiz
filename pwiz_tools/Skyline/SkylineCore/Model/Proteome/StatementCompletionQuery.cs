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
using pwiz.ProteomeDatabase.API;
using pwiz.Skyline.Model.DocSettings;

namespace pwiz.Skyline.Model.Proteome
{
    /// <summary>
    /// Finds the proteins and peptides of a document's background proteome that complete what the user types, searching
    /// in the background for the latest text only. UI thread only.
    /// </summary>
    public class StatementCompletionQuery : IDisposable
    {
        private readonly Action<Action> _beginInvoke;
        private SrmDocument _document;
        private string _searchText;
        // The last query which returned the results currently displayed
        private ProteinMatchQuery _proteinMatcherLast;
        // The query that is currently executing
        private ProteinMatchQuery _proteinMatcher;
        private CancellationTokenSource _cancellationTokenSource;
        private ProteomeDb _proteomeDb;

        /// <param name="beginInvoke">Runs an action later on the UI thread</param>
        public StatementCompletionQuery(Action<Action> beginInvoke)
        {
            _beginInvoke = beginInvoke;
            MatchTypes = ProteinMatchTypes.ALL;
        }

        public ProteinMatchTypes MatchTypes { get; set; }

        /// <summary>The items to offer now, none when there is nothing to offer.</summary>
        public event Action<IList<StatementCompletionItem>> ItemsChanged;

        /// <summary>
        /// Starts looking for what completes the text, offering first those of the items found for a shorter text
        /// that still match.
        /// </summary>
        public void Search(SrmDocument document, string searchText)
        {
            _document = document;
            _searchText = searchText;
            if (searchText.Length == 0)
            {
                Cancel();
                OnItemsChanged(Array.Empty<StatementCompletionItem>());
                return;
            }
            if (_proteinMatcherLast != null && searchText.StartsWith(_proteinMatcherLast.Settings.SearchText))
            {
                // If the new text is just longer than the previous text, see if we can just refine the results
                // of the previous query.
                var newSettings = new ProteinMatchSettings(_proteinMatcherLast.Settings.ProteomeDbPath, MatchTypes, searchText);
                var newResults = _proteinMatcherLast.GetMatches().Select(match => new ProteinMatch(newSettings, match.Protein))
                    .Where(match => !match.MatchTypes.IsEmpty).ToList();
                if (newResults.Count == 0)
                {
                    OnItemsChanged(Array.Empty<StatementCompletionItem>());
                    _proteinMatcherLast = null;
                }
                else
                {
                    // Display the refined results: we'll still fire off another query to see if we get better results.
                    ShowMatches(newResults, _proteinMatcherLast.MaxResults);
                }
            }

            Cancel();
            _cancellationTokenSource = new CancellationTokenSource();
            var settings = CreateProteinMatchSettings();
            if (settings != null)
            {
                _proteinMatcher = new ProteinMatchQuery(settings, _cancellationTokenSource.Token);
                _proteinMatcher.BeginExecute(query => _beginInvoke(() => ShowResults(query)));
            }
        }

        private void ShowResults(ProteinMatchQuery proteinMatchQuery)
        {
            if (proteinMatchQuery != _proteinMatcher)
                return;
            ShowMatches(proteinMatchQuery.GetMatches(), proteinMatchQuery.MaxResults);
            _proteinMatcherLast = proteinMatchQuery;
        }

        private void ShowMatches(ICollection<ProteinMatch> matches, int maxResults)
        {
            OnItemsChanged(StatementCompletionItem.CreateItems(matches, _searchText, MatchTypes,
                _document.Settings.PeptideSettings, maxResults));
        }

        private void OnItemsChanged(IList<StatementCompletionItem> items)
        {
            ItemsChanged?.Invoke(items);
        }

        private ProteinMatchSettings CreateProteinMatchSettings()
        {
            var backgroundProteome = _document.Settings.PeptideSettings.BackgroundProteome;
            if (backgroundProteome.IsNone)
                return null;
            try
            {
                if (_proteomeDb != null && _proteomeDb.Path != backgroundProteome.DatabasePath)
                    CloseProteome();
                _proteomeDb ??= backgroundProteome.OpenProteomeDb(_cancellationTokenSource.Token);
                return new ProteinMatchSettings(_proteomeDb.ProteomeDbPath, MatchTypes, _searchText);
            }
            catch (SqliteException)
            {
                // CONSIDER: Silent failure could be confusing.  Show a message box
                //           about failing to open the database.
                return null;
            }
        }

        private void Cancel()
        {
            _proteinMatcher = null;
            _cancellationTokenSource?.Cancel();
            _cancellationTokenSource = null;
        }

        private void CloseProteome()
        {
            _proteomeDb?.Dispose();
            _proteomeDb = null;
        }

        /// <summary>Stops looking. A later search starts afresh.</summary>
        public void Dispose()
        {
            Cancel();
            CloseProteome();
        }
    }
}
