/*
 * Original author: Rita Chupalov <ritach .at. uw.edu>,
   *                  MacCoss Lab, Department of Genome Sciences, UW
 * Co-authored: OpenAI Codex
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
using System.Drawing;
using System.Linq;
using System.Threading;
using pwiz.Common.Collections;
using pwiz.Common.Controls;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Util.Extensions;
using ZedGraph;

namespace pwiz.Skyline.Controls.Graphs
{
    internal sealed class LabelLayoutRunner
    {
        private const int LABEL_LAYOUT_PROGRESS_INTERVAL_MS = 200;
        private const int LABEL_LAYOUT_DEBOUNCE_MS = 100;
        private const double MAX_LABELS_PER_CELL = 4.0;
        private const double MAX_LABEL_AREA_RATIO = 0.3;

        private static readonly List<WeakReference<LabelLayoutRunner>> RUNNERS = new List<WeakReference<LabelLayoutRunner>>();

        /// <summary>
        /// True if any runner has a layout waiting or running. Used by tests to wait for labels to be
        /// placed before checking or capturing a graph. Must be called on the event thread.
        /// </summary>
        public static bool AnyPending
        {
            get { return AnyRunner(runner => runner.IsPending); }
        }

        /// <summary>
        /// True if a layout is waiting or running for a graph on <paramref name="form"/>. Must be called on the
        /// event thread.
        /// </summary>
        public static bool IsPendingOn(System.Windows.Forms.Control form)
        {
            return AnyRunner(runner => runner.IsPending &&
                                       form.Contains((runner._pendingRequest ?? runner._currentRequest).GraphControl));
        }

        private static bool AnyRunner(Func<LabelLayoutRunner, bool> predicate)
        {
            lock (RUNNERS)
            {
                RUNNERS.RemoveAll(r => !r.TryGetTarget(out _));
                return RUNNERS.Any(r => r.TryGetTarget(out var runner) && predicate(runner));
            }
        }

        private Thread _labelLayoutWorkerThread;
        private CancellationTokenSource _labelLayoutCts;
        private IProgressStatus _labelLayoutStatus;
        private LabelLayoutRequest _currentRequest;
        private int _labelLayoutLastProgressMs;
        private System.Windows.Forms.Timer _labelLayoutDebounceTimer;
        private LabelLayoutRequest _pendingRequest;

        private sealed class LabelLayoutWorkItem
        {
            public GraphPane Pane;
            public LabelLayout LabelLayout;
            public List<LabeledPoint> VisiblePoints;
            public List<LabeledPoint.PointLayout> SavedLayout;
            public CancellationToken Cancellation;
        }

        private sealed class LabelLayoutWorkResult
        {
            public LabelLayout LabelLayout;
            public LabelLayout.LayoutResult Result;
        }

        private sealed class LabelLayoutRequest
        {
            public GraphPane Pane;
            public ZedGraphControl GraphControl;
            public IList<LabeledPoint> LabeledPoints;
            public IList<LabeledPoint.PointLayout> SavedLayout;
            public Action<List<LabeledPoint.PointLayout>> SaveLayout;
            public Action Invalidate;
            public Func<bool> IsDisposed;
            public IProgressMonitor ProgressMonitor;
            public string StatusMessage;
        }

        private sealed class WorkerProgress : IProgress<int>
        {
            private readonly Action<int> _reportProgress;
            private readonly CancellationToken _cancellation;

            public WorkerProgress(Action<int> reportProgress, CancellationToken cancellation)
            {
                _reportProgress = reportProgress;
                _cancellation = cancellation;
            }

            public void Report(int value)
            {
                if (_cancellation.IsCancellationRequested)
                    return;
                try
                {
                    _reportProgress?.Invoke(value);
                }
                catch (ObjectDisposedException)
                {
                    // Ignore race if the UI control has already been disposed.
                }
            }
        }

        private sealed class SampleInfo
        {
            public LabeledPoint Point { get; }
            public uint Hash { get; }

            public SampleInfo(LabeledPoint point, uint hash)
            {
                Point = point;
                Hash = hash;
            }
        }

        private static uint StableHash(string text)
        {
            unchecked
            {
                const uint fnvOffset = 2166136261;
                const uint fnvPrime = 16777619;
                uint hash = fnvOffset;
                if (!string.IsNullOrEmpty(text))
                {
                    foreach (var ch in text)
                    {
                        hash ^= ch;
                        hash *= fnvPrime;
                    }
                }
                return hash;
            }
        }

        private static string GetSampleKey(LabeledPoint point)
        {
            var text = point.Label?.Text ?? string.Empty;
            return text;
        }

        private static List<LabeledPoint> SamplePointsByDensityGrid(LabelLayout labelLayout, GraphPane pane, List<LabeledPoint> points)
        {
            if (points == null || points.Count == 0)
                return points;

            if (labelLayout == null)
                return points;

            // Calculate point positions in the density grid and find the maximum hash for normalization.
            var pointCells = new List<Tuple<SampleInfo, Point>>();
            var alwaysKeep = new HashSet<LabeledPoint>();
            var maxHash = uint.MinValue;
            foreach (var point in points)
            {
                var pix = new PointF(pane.XAxis.Scale.Transform(point.Point.X),
                    pane.YAxis.Scale.Transform(point.Point.Y));
                var cellIndexPoint = labelLayout.CellIndexesFromXY(pix);
                if (!labelLayout.IndexesWithinGrid(cellIndexPoint))
                {
                    alwaysKeep.Add(point);
                    continue;
                }
                pointCells.Add(new Tuple<SampleInfo, Point>(new SampleInfo(point, StableHash(GetSampleKey(point))), cellIndexPoint));
                if (pointCells.Last().Item1.Hash > maxHash)
                    maxHash = pointCells.Last().Item1.Hash;
            }

            var graphArea = pane.Chart.Rect.Height * pane.Chart.Rect.Width;
            var areaSamplingRate = graphArea / points.Average(p => p.LabelArea) * MAX_LABEL_AREA_RATIO / pointCells.Count;
            areaSamplingRate = Math.Min(1.0, areaSamplingRate);

            // How many labels want the same cell. The cap is on labels, not on data points: the point
            // markers under a label are already accounted for twice downstream, by the annealer's density
            // cost and by the pruner, which hides a label covering a foreign marker. Counting markers here
            // as well starved plots whose labeled points sit on a dense marker cloud.
            var labelsPerCell = new Dictionary<Point, int>();
            foreach (var cellEntry in pointCells)
            {
                labelsPerCell.TryGetValue(cellEntry.Item2, out var cellLabelCount);
                labelsPerCell[cellEntry.Item2] = cellLabelCount + 1;
            }

            var keep = new HashSet<LabeledPoint>(alwaysKeep);
            foreach (var cellEntry in pointCells)
            {
                var cellLabelCount = labelsPerCell[cellEntry.Item2];
                var cutoff = cellLabelCount > MAX_LABELS_PER_CELL ? MAX_LABELS_PER_CELL / cellLabelCount : 1.0;

                if (cellEntry.Item1.Point.IsSelected || (double)cellEntry.Item1.Hash / maxHash <= Math.Min(cutoff, areaSamplingRate))
                {
                    keep.Add(cellEntry.Item1.Point);
                }
            }

            if (keep.Count == points.Count)
                return points;

            var result = new List<LabeledPoint>();
            foreach (var point in points)
            {
                if (keep.Contains(point))
                    result.Add(point);
            }
            return result;
        }

        public LabelLayoutRunner()
        {
            lock (RUNNERS)
            {
                RUNNERS.RemoveAll(r => !r.TryGetTarget(out _));
                RUNNERS.Add(new WeakReference<LabelLayoutRunner>(this));
            }
        }

        /// <summary>
        /// True while a requested layout is waiting for the debounce timer or running on the worker
        /// thread, until its result has been applied on the event thread. A layout for a graph that
        /// has been disposed is not pending, since its result will never be applied.
        /// </summary>
        public bool IsPending => IsLive(_pendingRequest) || (_labelLayoutWorkerThread != null && IsLive(_currentRequest));

        private static bool IsLive(LabelLayoutRequest request)
        {
            return request != null && !request.GraphControl.IsDisposed;
        }

        public void Start(ZedGraphControl graphControl, IList<LabeledPoint> labeledPoints,
            IList<LabeledPoint.PointLayout> savedLayout, Action<List<LabeledPoint.PointLayout>> saveLayout)
        {
            if (graphControl == null || graphControl.IsDisposed)
                return;

            var pane = graphControl.GraphPane;
            if (pane == null || labeledPoints == null)
                return;

            CancelInFlight(Program.MainWindow);

            // DigitalRune docking panel sometimes is resized with negative chart width, which crashes the layout algorithm.
            if (!labeledPoints.Any() || pane.Chart.Rect.Width <= 0 || pane.Chart.Rect.Height <= 0)
                return;

            _pendingRequest = new LabelLayoutRequest
            {
                Pane = pane,
                GraphControl = graphControl,
                LabeledPoints = labeledPoints,
                SavedLayout = savedLayout,
                SaveLayout = saveLayout,
                Invalidate = graphControl.Invalidate,
                IsDisposed = () => graphControl.IsDisposed,
                ProgressMonitor = Program.MainWindow,
                StatusMessage = GraphsResources.LabelLayoutRunner_Start_Label_layout
            };

            // ZedGraph tends to fire multiple Zoom events for a single mouse wheel movement, which causes multiple redundant layout runs. Use a debounce timer to avoid this.
            EnsureDebounceTimer();
            _labelLayoutDebounceTimer.Stop();
            _labelLayoutDebounceTimer.Start();
        }

        private void EnsureDebounceTimer()
        {
            if (_labelLayoutDebounceTimer != null)
                return;

            _labelLayoutDebounceTimer = new System.Windows.Forms.Timer { Interval = LABEL_LAYOUT_DEBOUNCE_MS };
            _labelLayoutDebounceTimer.Tick += (s, e) =>
            {
                _labelLayoutDebounceTimer.Stop();
                var request = _pendingRequest;
                _pendingRequest = null;
                if (request == null)
                    return;

                if (_labelLayoutWorkerThread != null && _labelLayoutWorkerThread.IsAlive)
                {
                    _pendingRequest = request;
                    _labelLayoutDebounceTimer.Start();
                    return;
                }

                StartDebounced(request);
            };
        }

        /// <summary>
        /// Starts the label layout algorithm asynchronously after the debounce timer has elapsed. This method should not be called directly; use Start() instead.
        /// </summary>
        private void StartDebounced(LabelLayoutRequest request)
        {
            if (request == null)
                return;

            var pane = request.Pane;
            var labeledPoints = request.LabeledPoints;
            if (pane == null || labeledPoints == null)
                return;
            if (request.IsDisposed != null && request.IsDisposed())
                return;

            // DigitalRune docking panel sometimes is resized with negative chart width, which crashes the layout algorithm.
            if (!labeledPoints.Any() || pane.Chart.Rect.Width <= 0 || pane.Chart.Rect.Height <= 0)
                return;

            // Need this to make sure the coordinate transforms work correctly.
            pane.XAxis.Scale.SetupScaleData(pane, pane.XAxis);
            pane.YAxis.Scale.SetupScaleData(pane, pane.YAxis);

            var chartRect = new RectangleF((float)pane.XAxis.Scale.Min, (float)pane.YAxis.Scale.Min,
                (float)(pane.XAxis.Scale.Max - pane.XAxis.Scale.Min),
                (float)(pane.YAxis.Scale.Max - pane.YAxis.Scale.Min));
            var candidates = new List<LabeledPoint>();
            foreach (var labeledPoint in labeledPoints)
            {
                if (chartRect.Contains(new PointF((float)labeledPoint.Point.X, (float)labeledPoint.Point.Y)))
                {
                    candidates.Add(labeledPoint);
                }
                else
                {
                    labeledPoint.Label.IsVisible = false;
                    pane.GraphObjList.Remove(labeledPoint.Connector);
                }
            }

            if (!candidates.Any())
                return;

            LabelLayout samplingLayout = null;
            List<LabeledPoint> visiblePoints;
            using (var g = Graphics.FromHwnd(IntPtr.Zero))
            {
                var rects = candidates.ToDictionary(lp => lp, p => pane.GetRectScreen(p.Label, g));
                rects.ForEach(kv => kv.Key.LabelArea = kv.Value.Height * kv.Value.Width);   // Make sure the areas are calculated for the sampling algorithm to work correctly.
                if (!rects.Values.Any(h => h.Height > 0))
                    return;
                var minLabelHeight = rects.Values.Select(r => r.Height).ToList().FindAll(h => h > 0).Min();
                // If there are a lot of labels, do a quick sampling to improve performance of the full layout.
                samplingLayout = new LabelLayout(pane, (int)Math.Ceiling(minLabelHeight));
                visiblePoints = SamplePointsByDensityGrid(samplingLayout, pane, candidates);
            }
            var visibleSet = new HashSet<LabeledPoint>(visiblePoints);
            foreach (var labeledPoint in candidates)
            {
                if (visibleSet.Contains(labeledPoint))
                {
                    labeledPoint.Label.IsDraggable = true;
                    labeledPoint.Label.IsVisible = true;
                }
                else
                {
                    labeledPoint.Label.IsVisible = false;
                    pane.GraphObjList.Remove(labeledPoint.Connector);
                }
            }

            if (!visiblePoints.Any())
                return;

            var statusMessage = request.StatusMessage;
            var progressMonitor = request.ProgressMonitor;
            IProgressStatus status = new ProgressStatus(string.IsNullOrEmpty(statusMessage)
                ? GraphsResources.LabelLayoutRunner_Start_Label_layout
                : statusMessage);
            _labelLayoutStatus = status;
            progressMonitor?.UpdateProgress(status);
            _labelLayoutLastProgressMs = 0;

            var workerCancellation = new CancellationTokenSource();
            _labelLayoutCts = workerCancellation;
            _currentRequest = request;

            var saveLayout = request.SaveLayout;
            var invalidate = request.Invalidate;
            var isDisposed = request.IsDisposed;
            var graphControl = request.GraphControl;
            Action<Action> runOnUiThread = uiAction =>
            {
                if (uiAction == null)
                    return;
                if (!ControlUtil.SafeBeginInvoke(graphControl, uiAction))
                {
                    // If the graph has already been disposed there is nowhere safe to marshal callbacks.
                    // The worker completion path will still dispose its CTS.
                }
            };

            var workItem = new LabelLayoutWorkItem
            {
                Pane = pane,
                LabelLayout = samplingLayout,
                VisiblePoints = visiblePoints,
                SavedLayout = request.SavedLayout != null ? new List<LabeledPoint.PointLayout>(request.SavedLayout) : new List<LabeledPoint.PointLayout>(),
                Cancellation = workerCancellation.Token
            };

            Thread workerThread = null;
            workerThread = _labelLayoutWorkerThread = ActionUtil.RunAsync(() =>
            {
                LabelLayoutWorkResult workerResult = null;
                Exception workerError = null;
                var cancelled = false;
                try
                {
                    using (var g = Graphics.FromHwnd(IntPtr.Zero))
                    {
                        var heights = workItem.VisiblePoints.Select(p => workItem.Pane.GetRectScreen(p.Label, g).Height).ToList();
                        if (!heights.Any(h => h > 0))
                        {
                            workerResult = new LabelLayoutWorkResult();
                        }
                        else
                        {
                            // The LabelLayout is always created on the UI thread in StartDebounced,
                            // where it snapshots the marker geometry; the worker must never
                            // construct one because that snapshot iterates the live curve list.
                            var labelLayout = workItem.LabelLayout;
                            var progress = new WorkerProgress(progressPercent =>
                            {
                                runOnUiThread(() =>
                                {
                                    if (!ReferenceEquals(request, _currentRequest))
                                        return;
                                    var now = Environment.TickCount;
                                    if (progressPercent < 100 &&
                                        _labelLayoutLastProgressMs != 0 &&
                                        unchecked(now - _labelLayoutLastProgressMs) < LABEL_LAYOUT_PROGRESS_INTERVAL_MS)
                                        return;
                                    _labelLayoutLastProgressMs = now;
                                    status = status.ChangePercentComplete(progressPercent);
                                    _labelLayoutStatus = status;
                                    progressMonitor?.UpdateProgress(status);
                                });
                            }, workItem.Cancellation);

                            var result = labelLayout.ComputePlacementsSimulatedAnnealing(workItem.VisiblePoints, g, workItem.SavedLayout,
                                workItem.Cancellation, progress);
                            if (workItem.Cancellation.IsCancellationRequested)
                            {
                                cancelled = true;
                            }
                            else
                            {
                                workerResult = new LabelLayoutWorkResult
                                {
                                    LabelLayout = labelLayout,
                                    Result = result
                                };
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                }
                catch (ObjectDisposedException)
                {
                    cancelled = true;
                }
                catch (Exception ex)
                {
                    workerError = ex;
                    Messages.WriteAsyncDebugMessage(@"LabelLayoutRunner worker exception: {0}", ex);
                }

                var completionPosted = ControlUtil.SafeBeginInvoke(graphControl, (() =>
                {
                    try
                    {
                        if (!ReferenceEquals(request, _currentRequest))
                            return;
                        if (isDisposed != null && isDisposed())
                            return;

                        if (cancelled || workerCancellation.IsCancellationRequested)
                        {
                            status = status.Cancel();
                        }
                        else if (workerError != null)
                        {
                            status = status.ChangeErrorException(workerError);
                        }
                        else
                        {
                            if (workerResult?.Result != null)
                            {
                                using (var g = Graphics.FromHwnd(IntPtr.Zero))
                                {
                                    if (pane.ApplyLabelLayout(workerResult.LabelLayout, workerResult.Result, g))
                                    {
                                        // Remove any labels the annealer could not separate. The sampler
                                        // targets a workable density, but the densest plots still leave
                                        // overlaps that only show up in the final placed positions.
                                        workerResult.LabelLayout.PruneOverlappingLabels(g);
                                        saveLayout?.Invoke(pane.Layout?.PointsLayout);
                                        invalidate?.Invoke();
                                    }
                                }
                            }
                            status = status.ChangePercentComplete(100);
                        }

                        _labelLayoutStatus = status;
                        progressMonitor?.UpdateProgress(status);
                    }
                    finally
                    {
                        if (ReferenceEquals(_labelLayoutCts, workerCancellation))
                            _labelLayoutCts = null;
                        // ReSharper disable once AccessToModifiedClosure
                        if (ReferenceEquals(_labelLayoutWorkerThread, workerThread))
                            _labelLayoutWorkerThread = null;
                        workerCancellation.Dispose();
                    }
                }));

                if (!completionPosted)
                {
                    if (ReferenceEquals(_labelLayoutCts, workerCancellation))
                        _labelLayoutCts = null;
                    // ReSharper disable once AccessToModifiedClosure
                    if (ReferenceEquals(_labelLayoutWorkerThread, workerThread))
                        _labelLayoutWorkerThread = null;
                    workerCancellation.Dispose();
                }
            }, @"Label Layout");
        }

        private void CancelInFlight(IProgressMonitor progressMonitor = null)
        {
            if (_labelLayoutCts != null)
            {
                try
                {
                    _labelLayoutCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Ignore race if worker already disposed its CTS.
                }
            }
            if (_labelLayoutStatus != null)
            {
                _labelLayoutStatus = _labelLayoutStatus.Cancel();
                progressMonitor?.UpdateProgress(_labelLayoutStatus);
            }
        }

        public void Cancel(IProgressMonitor progressMonitor = null)
        {
            CancelInFlight(progressMonitor);
            _pendingRequest = null;
            _labelLayoutDebounceTimer?.Stop();
        }
    }
}
