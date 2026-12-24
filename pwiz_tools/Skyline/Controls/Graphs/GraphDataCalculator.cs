/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2021 University of Washington - Seattle, WA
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
using System.Threading;
using pwiz.Common.Controls;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Util.Extensions;
using ZedGraph;

namespace pwiz.Skyline.Controls.Graphs
{
    /// <summary>
    /// Manages running a job on a background thread to calculate results that will eventually be displayed in a ZedGraphControl.
    ///
    /// Displays a PaneProgressBar in the graph while the background task is running. 
    /// </summary>
    /// <typeparam name="TInput">The input data which is fed to the background task. When the input data changes, the background task is restarted.</typeparam>
    /// <typeparam name="TResults">The data which gets calculated by the background task</typeparam>
    public abstract class GraphDataCalculator<TInput, TResults>
    {
        private TInput _input;
        private Tuple<CancellationTokenSource, PaneProgressBar> _progressTuple;


        public GraphDataCalculator(CancellationToken parentCancellationToken, ZedGraphControl zedGraphControl, GraphPane graphPane)
        {
            ParentCancellationToken = parentCancellationToken;
            ZedGraphControl = zedGraphControl;
            GraphPane = graphPane;
        }

        public CancellationToken ParentCancellationToken { get; }

        public ZedGraphControl ZedGraphControl { get; }

        public virtual GraphPane GraphPane { get; }

        public TInput Input
        {
            get
            {
                return _input;
            }
            set
            {
                if (Equals(Input, value))
                {
                    return;
                }
                _input = value;
                RestartCalculatorTask();
            }
        }

        public TResults Results { get; private set; }

        public void RestartCalculatorTask()
        {
            if (_progressTuple != null)
            {
                _progressTuple.Item1.Cancel();
                _progressTuple.Item2.Dispose();
                _progressTuple = null;
            }

            Results = default(TResults);
            var input = _input;
            if (Equals(input, default(TInput)))
            {
                return;
            }
            if (ParentCancellationToken.IsCancellationRequested)
            {
                return;
            }
            var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(ParentCancellationToken);
            var paneProgressBar = new PaneProgressBar(ZedGraphControl, GraphPane);
            paneProgressBar.UpdateProgressUI(0);
            _progressTuple = Tuple.Create(cancellationTokenSource, paneProgressBar);
            var cancellationToken = cancellationTokenSource.Token;
            ActionUtil.RunAsync(() =>
            {
                var results = default(TResults);
                try
                {
                    results = CalculateResults(input, cancellationToken);
                }
                finally
                {
                    // A calculation which failed is also complete. This is queued before the error gets reported,
                    // so that the graph is already complete when the user sees the error.
                    BeginInvoke(cancellationToken, () =>
                    {
                        Assume.IsTrue(ReferenceEquals(_progressTuple.Item1, cancellationTokenSource));
                        _progressTuple.Item2.Dispose();
                        _progressTuple = null;
                        Results = results;
                        if (Equals(results, default(TResults)))
                        {
                            ResultsUnavailable();
                        }
                        else
                        {
                            ResultsAvailable();
                        }
                    });
                }
            });
        }

        public bool IsComplete
        {
            get
            {
                return _progressTuple == null;
            }
        }

        public void UpdateProgress(CancellationToken cancellationToken, int progressValue)
        {
            BeginInvoke(cancellationToken, ()=> _progressTuple?.Item2.UpdateProgressUI(progressValue));
        }

        protected Action<int> UpdateProgressAction(CancellationToken cancellationToken)
        {
            return progressValue => UpdateProgress(cancellationToken, progressValue);
        }

        public ProgressHandler GetProgressHandler(CancellationToken cancellationToken)
        {
            return new ProgressHandler(cancellationToken, UpdateProgressAction(cancellationToken));
        }

        protected abstract TResults CalculateResults(TInput input, CancellationToken cancellationToken);

        protected abstract void ResultsAvailable();

        /// <summary>
        /// Called on the event thread when the calculation has ended without any results, either because
        /// it failed or because there was nothing to calculate. Removes what was drawn for the previous input.
        /// </summary>
        protected virtual void ResultsUnavailable()
        {
            GraphPane.CurveList.Clear();
            ZedGraphControl.Invalidate();
        }

        protected void BeginInvoke(CancellationToken cancellationToken, Action action)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            ControlUtil.SafeBeginInvoke(ZedGraphControl, ()=>
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    action();
                }
            });
        }
    }
}
