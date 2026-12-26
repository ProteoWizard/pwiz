/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2014 University of Washington - Seattle, WA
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
using pwiz.Common.DataAnalysis.Matrices;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Model.GroupComparison
{
    public class GroupComparisonModel
    {
        private readonly object _lock = new object();
        private readonly IDocumentContainer _documentContainer;
        private GroupComparisonDef _groupComparisonDef = GroupComparisonDef.EMPTY;
        private GroupComparer _groupComparer;
        private CancellationTokenSource _cancellationTokenSource;
        private SrmDocument _document;
        private GroupComparisonResults _results;
        private int _percentComplete;
        private readonly HashSet<EventHandler> _modelChangedListeners = new HashSet<EventHandler>();
        private readonly QrFactorizationCache _qrFactorizationCache = new QrFactorizationCache();

        public GroupComparisonModel(IDocumentContainer documentContainer, string groupComparisonName)
        {
            _documentContainer = documentContainer;
            GroupComparisonName = groupComparisonName;
            Document = documentContainer.Document;
        }

        public GroupComparisonDef GroupComparisonDef
        {
            get
            {
                lock (_lock)
                {
                    return _groupComparisonDef;
                }
            }
            set
            {
                // TODO(tobiasr): ask nick why this might be a problem
//                if (!string.IsNullOrEmpty(GroupComparisonName))
//                {
//                    throw new InvalidOperationException();
//                }
                lock (_lock)
                {
                    if (Equals(GroupComparisonDef, value))
                    {
                        return;
                    }
                    _groupComparisonDef = value;
                    RestartCalculation();
                }
                FireModelChanged();
            }
        }

        public SrmDocument ApplyChangesToDocument(SrmDocument doc, GroupComparisonDef groupDef)
        {
            return ApplyChangesToDocument(doc, GroupComparisonName, groupDef);
        }

        /// <summary>
        /// The document with <paramref name="groupDef"/> in place of its group comparison named
        /// <paramref name="groupComparisonName"/>, or the document as it was when it has none by that name.
        /// </summary>
        public static SrmDocument ApplyChangesToDocument(SrmDocument doc, string groupComparisonName, GroupComparisonDef groupDef)
        {
            var groupComparisons = doc.Settings.DataSettings.GroupComparisonDefs.ToList();
            int index = groupComparisons.FindIndex(def => def.Name == groupComparisonName);
            if (index < 0 || Equals(groupDef, groupComparisons[index]))
                return doc;

            groupComparisons[index] = groupDef;
            doc =
                doc.ChangeSettings(
                    doc.Settings.ChangeDataSettings(
                        doc.Settings.DataSettings.ChangeGroupComparisonDefs(groupComparisons)));
            return doc;
        }

        public string GroupComparisonName { get; private set; }

        public GroupComparer GroupComparer
        {
            get
            {
                lock (_lock)
                {
                    return _groupComparer;
                }
            }
        }

        public IDocumentContainer DocumentContainer
        {
            get { return _documentContainer; }
        }

        public int PercentComplete
        {
            get
            {
                lock (this)
                {
                    return _percentComplete;
                }
            }
        }

        private void DocumentContainerOnChange(object sender, DocumentChangedEventArgs args)
        {
            Document = _documentContainer.Document;
        }

        public SrmDocument Document
        {
            get
            {
                lock (_lock)
                {
                    return _document;
                }
            }
            private set
            {
                lock (_lock)
                {
                    if (ReferenceEquals(Document, value))
                    {
                        return;
                    }
                    _document = value;
                    if (!string.IsNullOrEmpty(GroupComparisonName))
                    {
                        _groupComparisonDef = Document.Settings.DataSettings.GroupComparisonDefs.FirstOrDefault(
                            def => def.Name == GroupComparisonName)
                                             ?? GroupComparisonDef.EMPTY;
                    }
                    RestartCalculation();
                }
            }
        }

        public event EventHandler ModelChanged
        {
            add
            {
                lock (_lock)
                {
                    if (_modelChangedListeners.Count == 0)
                    {
                        _documentContainer.Listen(DocumentContainerOnChange);
                        Document = _documentContainer.Document;
                    }
                    if (!_modelChangedListeners.Add(value))
                    {
                        throw new ArgumentException(@"Listener already added");
                    }
                    RestartCalculation();
                }
            }
            remove
            {
                lock (_lock)
                {
                    if (!_modelChangedListeners.Remove(value))
                    {
                        throw new ArgumentException(@"Listener not added");
                    }
                    if (_modelChangedListeners.Count == 0)
                    {
                        _documentContainer.Unlisten(DocumentContainerOnChange);
                        if (_cancellationTokenSource != null)
                        {
                            _cancellationTokenSource.Cancel();
                        }
                    }
                }
            }
        }

        public IDisposable AddModelChanged(Action action)
        {
            return new ModelChangeSubscription(this, action);
        }

        public GroupComparisonResults Results
        {
            get
            {
                lock (_lock)
                {
                    return _results;
                }
            }
            set
            {
                lock (_lock)
                {
                    if (ReferenceEquals(Results, value))
                    {
                        return;
                    }
                    _results = value;
                }
                FireModelChanged();
            }
        }

        private void RestartCalculation()
        {
            var srmDocument = Document;
            var groupComparisonDef = GroupComparisonDef;
            if (_results != null)
            {
                if (ReferenceEquals(_results.Document, srmDocument) && Equals(_results.GroupComparer.ComparisonDef, groupComparisonDef))
                {
                    return;
                }
            }
            if (null != _cancellationTokenSource)
            {
                _cancellationTokenSource.Cancel();
                _cancellationTokenSource = null;
            }
            if (0 == _modelChangedListeners.Count)
            {
                return;
            }
            if (_groupComparer == null || !ReferenceEquals(srmDocument, _groupComparer.SrmDocument) ||
                !Equals(groupComparisonDef, _groupComparer.ComparisonDef))
            {
                _groupComparer = new GroupComparer(groupComparisonDef, srmDocument, _qrFactorizationCache);
            }
            _cancellationTokenSource = new CancellationTokenSource();
            if (null != GroupComparisonDef && null != Document)
            {
                _percentComplete = 0;
                GroupComparer groupComparer = _groupComparer;
                var cancellationToken = _cancellationTokenSource.Token;
                RunAsync(() =>
                    {
                        try
                        {
                            var results = ComputeComparisonResults(groupComparer, srmDocument, cancellationToken);
                            lock (_lock)
                            {
                                if (!cancellationToken.IsCancellationRequested)
                                {
                                    Results = results;
                                }
                            }
                        }
                        finally
                        {
                            // A calculation which failed has no more work to do either
                            lock (_lock)
                            {
                                if (!cancellationToken.IsCancellationRequested)
                                {
                                    _percentComplete = 100;
                                }
                            }
                        }
                    });
            }
        }

        private void RunAsync(Action action)
        {
            ActionUtil.RunAsync(action, @"Group Comparison");
        }

        private void FireModelChanged()
        {
            EventHandler[] eventHandlers;
            lock (_lock)
            {
                eventHandlers = _modelChangedListeners.ToArray();
            }
            var eventArgs = new EventArgs();
            foreach (var eventHandler in eventHandlers)
            {
                eventHandler(this, eventArgs);
            }
        }

        private GroupComparisonResults ComputeComparisonResults(GroupComparer groupComparer, SrmDocument document,
            CancellationToken cancellationToken)
        {
            DateTime startTime = DateTime.Now;

            List<GroupComparisonResult> results = new List<GroupComparisonResult>();
            if (groupComparer.IsValid)
            {
                results = ComputeResults(groupComparer, document, cancellationToken, _lock);
            }
            DateTime endTime = DateTime.Now;
            return new GroupComparisonResults(groupComparer, results, startTime, endTime);
        }

        public static List<GroupComparisonResult> ComputeResults(GroupComparer groupComparer, SrmDocument document,
            CancellationToken? cancellationToken, object _lock, SrmSettingsChangeMonitor progressMonitor = null)
        {
            var results = new List<GroupComparisonResult>();
            var peptideGroups = document.MoleculeGroups.ToArray();
            for (int i = 0; i < peptideGroups.Length; i++)
            {
                if (_lock != null)
                {
                    lock (_lock)
                    {
                        if (cancellationToken.HasValue)
                            cancellationToken.Value.ThrowIfCancellationRequested();
                    }
                }

                var peptideGroup = peptideGroups[i];
                IEnumerable<PeptideDocNode> peptides;
                if (groupComparer.ComparisonDef.PerProtein)
                {
                    peptides = new PeptideDocNode[] { null };
                }
                else
                {
                    peptides = peptideGroup.Molecules;
                }
                foreach (var peptide in peptides)
                {
                    if (progressMonitor != null && progressMonitor.IsCanceled())
                        throw new OperationCanceledException();
                    if (progressMonitor != null)
                    {
                        progressMonitor.ProcessMolecule(peptide);
                    }
                    results.AddRange(groupComparer.CalculateFoldChanges(peptideGroup, peptide));
                }
            }

            return results;
        }

        private class ModelChangeSubscription : IDisposable
        {
            private readonly GroupComparisonModel _model;
            private readonly EventHandler _eventHandler;

            public ModelChangeSubscription(GroupComparisonModel model, Action action)
            {
                _model = model;
                _eventHandler = (sender, args) => action();
                _model.ModelChanged += _eventHandler;
            }

            public void Dispose()
            {
                _model.ModelChanged -= _eventHandler;
            }
        }
    }
}
