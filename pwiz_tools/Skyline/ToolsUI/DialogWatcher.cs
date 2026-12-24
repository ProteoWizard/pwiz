/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 4.8) <noreply .at. anthropic.com>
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
using System.ComponentModel;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Forms;
using pwiz.Common.SystemUtil.PInvoke;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using SkylineTool;

namespace pwiz.Skyline.ToolsUI
{
    /// <summary>
    /// Runs one unit of connector work on a window's own UI thread and watches, from the caller (pipe) thread, for
    /// it to finish or for a modal dialog to appear. Three entry points, all keyed on a window handle:
    /// <list type="bullet">
    /// <item><c>PerformAction</c> -- post an action (a click, a set-value) and return when it finishes or
    /// leaves open a modal that will not go away by itself.</item>
    /// <item><see cref="OkDialog"/> -- accept/cancel a dialog: post its dismiss gesture, then wait until that
    /// window has closed AND the nesting count has drained back to the level its opener left.</item>
    /// <item><see cref="CallFunction{T}"/> -- run a value-producing read and return its result, throwing if a modal
    /// got in the way.</item>
    /// </list>
    /// All three funnel through <c>PerformActionAndWait</c>, which BeginInvokes the action onto the window's
    /// thread (capturing the sync context, the nesting count, and the open windows there, before running it) and
    /// then waits: it stops and records a new modal that must be dismissed, rides through a transient one (a LongWaitDlg
    /// reporting progress), and completes when the action has finished and the wait condition holds.
    /// The action is counted in <see cref="ModalNestingCount"/> while it runs, so one that blocks in a modal loop
    /// keeps the count elevated. Every method must be called off the UI thread.
    /// </summary>
    internal static class DialogWatcher
    {
        // The wait loop's poll interval
        private const int POLL_MILLIS = 30;

        // ===== Pending-action count =====

        private static int _modalNestingCount;

        /// <summary>The number of posted actions currently executing (including those blocked in a modal loop) --
        /// the connector's live modal-nesting depth, which a dialog records when it appears and reports as
        /// <see cref="FormInfo.ModalNestingCount"/>.</summary>
        public static int ModalNestingCount => Volatile.Read(ref _modalNestingCount);

        internal static void IncrementModalNestingCount() => Interlocked.Increment(ref _modalNestingCount);
        internal static void DecrementModalNestingCount() => Interlocked.Decrement(ref _modalNestingCount);

        // ===== The UI-thread window =====

        /// <summary>
        /// The window used to marshal onto the UI thread when a handle resolves to no managed control (a native
        /// dialog) or none is given: the main window, or the StartPage while it is showing. Null only very early in
        /// startup before either exists. No disposed/handle checks: the tool service is shut down before the main
        /// window closes, so it is never asked to marshal through a dead window.
        /// </summary>
        internal static Control UiThreadWindow => (Control) Program.MainWindow ?? Program.StartWindow;

        // ===== The three entry points =====

        /// <summary>Posts <paramref name="action"/> onto <paramref name="hwnd"/>'s UI thread and waits until it
        /// finishes, or until it opens/leaves a modal that must be dismissed (Completed = false, with that modal's message).</summary>
        public static ActionResult PerformAction(IntPtr hwnd, Action action, CancellationToken cancellationToken)
        {
            return PerformActionAndWait(hwnd, action, null, cancellationToken);
        }

        public static ActionResult PerformAction(Control control, Action action, CancellationToken cancellationToken)
        {
            return PerformActionAndWait(control, IntPtr.Zero, action, null, cancellationToken);
        }

        /// <summary>Posts <paramref name="action"/> onto <paramref name="control"/>'s UI thread and waits until
        /// <paramref name="waitCondition"/>, judged on that thread once the action has run, holds -- or until a modal
        /// that must be dismissed opens. For work that goes on in the background after the action: it waits as long
        /// as the work takes, and a caller that will not wait that long disconnects.</summary>
        public static ActionResult PerformActionUntil(Control control, Action action, Func<bool> waitCondition,
            CancellationToken cancellationToken)
        {
            bool actionRan = false;
            return PerformActionAndWait(control, IntPtr.Zero, () =>
            {
                action?.Invoke();
                actionRan = true;
            }, () => actionRan && waitCondition(), cancellationToken);
        }

        /// <summary>Accepts or cancels the dialog at <paramref name="hwndDlg"/>: posts <paramref name="dismissAction"/>
        /// onto its UI thread, then waits until that window has closed AND the nesting count has dropped back to the
        /// level recorded when the dialog was shown -- i.e. the action that opened it has returned -- stopping early
        /// on a new modal. A form may stay open instead (a wizard on its next page, or the Find window): the wait then
        /// returns Completed = false naming the form once it is waiting for the user, which an <see cref="ILongWaitForm"/>
        /// is not while it is busy. A native dialog resolves the control to drive (a Win32 lookup,
        /// safe off the dialog's own thread) BEFORE calling this and passes a Win32 gesture as <paramref name="dismissAction"/>
        /// -- a SENT BM_CLICK for a button (so a click that opens a nested modal blocks on the dialog's UI thread,
        /// counted, rather than pinning the pipe thread) or a POSTED Enter where the modal loop must translate it.</summary>
        public static ActionResult OkDialog(IntPtr hwndDlg, Action dismissAction, CancellationToken cancellationToken)
        {
            var isDismissed = DismissedAndDrained(hwndDlg);
            bool actionRan = false;
            bool isWaitingForUser = false;
            var result = PerformActionAndWait(hwndDlg, () =>
            {
                dismissAction();
                actionRan = true;
            }, () =>
            {
                if (isDismissed())
                    return true;
                isWaitingForUser = actionRan && IsWaitingForUser(hwndDlg);
                return isWaitingForUser;
            }, cancellationToken);
            if (!result.Completed || !isWaitingForUser)
                return result;
            return new ActionResult
            {
                Completed = false,
                Message = new LlmInstruction(@"The form is still open and is waiting for the user"),
                FormId = StandaloneWindow.NewStandaloneWindow(hwndDlg, cancellationToken)?.FormId
            };
        }

        // Whether the form is neither working nor about to close, nor blocked by a dialog. Call on the form's thread.
        private static bool IsWaitingForUser(IntPtr hwndDlg)
        {
            if (Control.FromHandle(hwndDlg) is not Form { Visible: true } form || !User32.IsWindowEnabled(hwndDlg))
                return false;
            if (form is ILongWaitForm { IsBusy: true })
                return false;
            // Only a modal form closes because its DialogResult was set. The button of a modeless one sets it too.
            return !form.Modal || form.DialogResult == DialogResult.None;
        }

        /// <summary>Runs <paramref name="function"/> on <paramref name="hwnd"/>'s UI thread and returns its result;
        /// throws if a modal got in the way (the read did not complete).</summary>
        public static T CallFunction<T>(IntPtr hwnd, Func<T> function, CancellationToken cancellationToken)
        {
            T result = default(T);
            EnsureCompleted(PerformActionAndWait(hwnd, () => { result = function(); }, null, cancellationToken));
            return result;
        }

        // The accept/cancel wait condition: the dialog's window is gone AND the nesting count has drained to the
        // level in effect when it appeared (recorded then), or the current level if it was never tracked (then this
        // reduces to "wait for the window to close"). Captured now, before the dismiss gesture runs.
        private static Func<bool> DismissedAndDrained(IntPtr hwndDlg)
        {
            int preShowCount = TryGetPreShowActionCount(hwndDlg) ?? ModalNestingCount;
            return () => !User32.IsWindowVisible(hwndDlg) && ModalNestingCount <= preShowCount;
        }

        // ===== The shared wait =====


        private static ActionResult PerformActionAndWait(IntPtr hwnd, Action action, Func<bool> waitCondition,
            CancellationToken cancellationToken)
        {
            var control = Control.FromHandle(hwnd) ?? UiThreadWindow;
            return PerformActionAndWait(control, hwnd, action, waitCondition, cancellationToken);
        }
        /// <summary>
        /// Snapshots -- on the caller thread, FIRST -- the nesting count and open top-level windows (pruning the
        /// pre-show tracker to them), then BeginInvokes <paramref name="action"/> onto <paramref name="control"/>'s UI
        /// thread and waits it out. The hop also captures that thread's sync context. The wait
        /// returns Completed = false on a new interactive modal (recording its pre-show count); re-throws an exception
        /// <paramref name="action"/> raised; and returns Completed = true once it has run and
        /// <paramref name="waitCondition"/> holds. There is no time limit: a caller that will not wait that long
        /// disconnects. Must be called off the UI thread.
        /// </summary>
        private static ActionResult PerformActionAndWait(Control control, IntPtr hwnd, Action action, Func<bool> waitCondition,
            CancellationToken cancellationToken)
        {
            // Called ON the control's own UI thread this cannot work, ever: the action is posted to that thread and
            // then WAITED for, so the post cannot run until the wait returns and the wait cannot return until the
            // post runs. That is a hang with no clue as to why -- the deadlocked thread is the one that would have
            // run the work. Say so instead. (It is how a caller drives the connector from the wrong place: a test
            // running a verb inside RunUI or the action of an OkDialog, both of which run on the UI thread.)
            if (!control.InvokeRequired)
            {
                throw new InvalidOperationException(@"Wrong thread");
            }

            // On the caller thread, FIRST: snapshot what the wait compares against, BEFORE running anything, so an
            // effect of either action is seen as new.
            int startCount = ModalNestingCount;
            var startWindows = new HashSet<IntPtr>(StandaloneWindow.GetTopLevelWindowHandles());
            PruneModalsNotOpen(startWindows);

            // syncContext / actionDone / actionError are set on the UI thread (the posted delegate) and read on this
            // thread; guard them with lockObj, and have the delegate Pulse it so the wait below wakes on a state
            // change rather than only on the poll timeout.
            var lockObj = new object();
            WindowsFormsSynchronizationContext syncContext = null;
            Exception actionError = null;
            bool actionDone = false;

            // Count this operation from BEFORE the action runs -- before it can open a new window -- until the posted
            // delegate returns (its finally, below). A native dialog's accept sends its Win32 message from here (on
            // the dialog's own UI thread), so a click that opens a nested modal blocks in the delegate, keeping the
            // count up until that modal closes. If the dispatch throws, no window opened, so undo the count and propagate.
            IncrementModalNestingCount();
            try
            {
                control.BeginInvoke((Action) (() =>
                {
                    // Nearly always the one the UI thread's message loop installed. The fallback is for the gap in
                    // between two of them: the StartPage runs its own loop (ShowDialog), and choosing an action there
                    // ENDS that loop -- uninstalling its context -- before Application.Run starts the main window's
                    // and installs the next. A thread pumping in that gap has none.
                    var ctx = SynchronizationContext.Current as WindowsFormsSynchronizationContext ?? new WindowsFormsSynchronizationContext();
                    lock (lockObj) { syncContext = ctx; Monitor.Pulse(lockObj); }

                    try
                    {
                        if (hwnd != IntPtr.Zero)
                        {
                            // If the hwnd is valid, verify that the UiThreadWindow is actually the appropriate thread for the window.
                            var windowThreadId = User32.GetWindowThreadProcessId(hwnd, out _);
                            // Thread ID zero means hwnd already destroyed
                            if (windowThreadId != 0 && windowThreadId != Kernel32.GetCurrentThreadId())
                            {
                                throw new InvalidOperationException(new LlmInstruction(string.Format(@"Native window {0} is on the wrong thread", hwnd)));
                            }
                        }
                        action?.Invoke();
                    }
                    catch (Exception ex) { lock (lockObj) { actionError = ex; Monitor.Pulse(lockObj); } }
                    finally
                    {
                        DecrementModalNestingCount();
                        lock (lockObj) { actionDone = true; Monitor.Pulse(lockObj); }
                    }
                }));
            }
            catch
            {
                DecrementModalNestingCount(); // the dispatch failed before the posted delegate could run
                throw;
            }

            while (true)
            {
                // The client that asked for this gave up and disconnected: stop waiting and throw. The posted action
                // is left running (a LongWaitDlg keeps working, its delegate still counted) -- only this wait is
                // abandoned, which is what frees the pipe server to serve this client's next request. No message: the
                // connection it would have gone back on is already gone.
                cancellationToken.ThrowIfCancellationRequested();

                // A new modal that will NOT go away by itself (one not open at the start) means an action opened, or
                // left open, a dialog someone has to deal with: record its pre-show count so a later OkDialog can wait
                // the count back to it, then stop and report it. A TRANSIENT modal -- a LongWaitDlg -- is not a stop:
                // it closes when its work finishes, so the wait rides through it rather than handing it to the caller.
                var newModalResult = GetNewModalResult(startWindows, startCount, cancellationToken);
                if (newModalResult != null)
                    return newModalResult;

                WindowsFormsSynchronizationContext ctx;
                bool actionRan;
                Exception err;
                lock (lockObj) { ctx = syncContext; actionRan = actionDone; err = actionError; }
                // If the action threw on the UI thread, surface it now -- nothing else to wait for. Rethrown AS
                // ITSELF (ExceptionDispatchInfo keeps the type, the message and the original stack): what the action
                // threw is what the verb means to say, and a caller -- a test, or the pipe server turning it into a
                // JSON-RPC error -- keys on the type. Wrapping it in a TargetInvocationException would throw that
                // away for every type not on WrapAndThrowException's list (ArgumentException among them).
                if (err != null)
                    ExceptionDispatchInfo.Capture(err).Throw();

                if (ctx != null)
                {
                    // A plain gesture (no wait condition) completes once the posted delegate has run. An accept/cancel
                    // judges its wait condition ON the UI thread with a synchronous Send, run EACH iteration -- so it
                    // keeps flushing the queue behind it (a closing dialog's child-window teardown, a posted click's
                    // effect, an asynchronously-shown follow-on dialog), letting a new modal be caught before the
                    // condition can complete; the nesting count, held up while the gesture runs, keeps the condition
                    // false until then. If the UI thread is blocked, the Send parks until it resumes.
                    bool done = actionRan;
                    if (waitCondition != null)
                    {
                        try
                        {
                            ctx.Send(_ => done = waitCondition(), null);
                        }
                        catch (InvalidAsynchronousStateException)
                        {
                            // The thread that owned the window is gone -- which is the case for a dialog that runs its
                            // own message loop on its own thread (a BackgroundThreadLongWaitDlg): dismissing it ends
                            // that loop, and the thread exits. There is nowhere left to judge the condition, and
                            // nothing left to wait for: a window whose thread no longer exists is closed.
                            done = true;
                        }
                    }
                    if (done)
                    {
                        // What made the condition hold may have opened a modal since the check above: a graph has
                        // finished loading when it shows the error about its spectrum.
                        return GetNewModalResult(startWindows, startCount, cancellationToken) ??
                               new ActionResult { Completed = true };
                    }
                }

                // Park until the posted delegate pulses a state change (context captured, action finished) or the
                // poll interval elapses, then re-check. Monitor.Wait releases lockObj while parked, re-acquires on wake.
                lock (lockObj)
                    Monitor.Wait(lockObj, POLL_MILLIS);
            }
        }

        // The result for a wait which a new interactive modal ends, or null if there is none.
        private static ActionResult GetNewModalResult(HashSet<IntPtr> startWindows, int startCount,
            CancellationToken cancellationToken)
        {
            var newModal = GetOpenModals(cancellationToken)
                .FirstOrDefault(m => m.IsModal && !m.IsTransient && !startWindows.Contains(m.Hwnd));
            if (newModal == null)
                return null;
            RecordModalPreShowCount(newModal, startCount);
            return new ActionResult
                { Completed = false, Message = newModal.DetailedMessage, FormId = newModal.FormId };
        }

        // ===== Modal-dialog detection and messages =====

        // The modal dialogs currently open in this process, each wrapped as the connector form abstraction that
        // drives it -- managed modals as a FormElement, truly-native ones as a NativeDialog. A single Win32
        // enumeration of the modal windows is the sole source (see NativeDialog.GetModalDialogs), so there is no
        // Form<->handle pairing and no Form.Handle read that would trip the cross-thread check; safe off the poll
        // thread.
        internal static IList<StandaloneWindow> GetOpenModals(CancellationToken cancellationToken)
        {
            return StandaloneWindow.GetModalDialogs(cancellationToken).ToList();
        }

        // The message of the first interactive modal currently blocking the UI (an alert/error text or a dialog's
        // body/caption), or null if none blocks (every open modal is a progress dialog). Used by the form gate
        // (UiElement.VerifyFormInteractable).
        internal static string BlockingAlertMessage(CancellationToken cancellationToken)
        {
            return GetOpenModals(cancellationToken).Where(m => m.IsModal && !m.IsTransient)
                .Select(m => m.DetailedMessage).FirstOrDefault();
        }

        // ===== Interactive-modal pre-show-count tracker =====

        // The pre-show count for each interactive modal the connector has SEEN APPEAR: the ModalNestingCount that
        // existed just before the modal was shown. Recorded ONLY in the primary path -- when a wait detects that the
        // gesture it posted opened a new interactive modal, it records that modal here. Keyed by WINDOW HANDLE, so a
        // native dialog is tracked exactly like a managed form (both expose Hwnd). The key is a value, so a stale
        // entry never keeps a closed dialog -- and through it the SkylineWindow / document -- alive. There is no
        // close hook; entries are pruned against the open windows when a wait snapshots them. Guarded by its own lock.
        private static readonly List<KeyValuePair<IntPtr, int>> _modalPreShowCounts = new List<KeyValuePair<IntPtr, int>>();

        // Drops entries whose window is no longer among the currently-open top-level windows (a closed dialog).
        // Called once per wait, right after that window set is captured -- there is no other time the tracker needs
        // pruning, and doing it against the fresh set avoids a stale-handle race with handle reuse.
        internal static void PruneModalsNotOpen(HashSet<IntPtr> openWindows)
        {
            lock (_modalPreShowCounts)
                _modalPreShowCounts.RemoveAll(e => !openWindows.Contains(e.Key));
        }

        // Records a newly appeared interactive modal's pre-show count, unless one is already recorded for it.
        internal static void RecordModalPreShowCount(StandaloneWindow modal, int preShowCount)
        {
            lock (_modalPreShowCounts)
                if (_modalPreShowCounts.All(e => e.Key != modal.Hwnd))
                    _modalPreShowCounts.Add(new KeyValuePair<IntPtr, int>(modal.Hwnd, preShowCount));
        }

        // The recorded pre-show count for a modal (by its window handle), or null when it is not a tracked
        // interactive modal -- surfaced in each FormInfo (get_open_forms) so a caller can confirm the tracker state.
        internal static int? TryGetPreShowActionCount(StandaloneWindow modal) => TryGetPreShowActionCount(modal.Hwnd);

        // The recorded pre-show count for a window handle, or null when it is untracked.
        internal static int? TryGetPreShowActionCount(IntPtr hwnd)
        {
            lock (_modalPreShowCounts)
                foreach (var entry in _modalPreShowCounts)
                    if (entry.Key == hwnd)
                        return entry.Value;
            return null;
        }

        /// <summary>Throws when an action did not complete because a dialog got in the way.
        ///
        /// <para>The dialog's own message is what the caller wants: for a native box that is its BODY text, which
        /// is what explains the stop -- so it is thrown as-is, and NOT prefixed with anything derived from the
        /// caption (AlertWatchTest pins that distinction).</para>
        ///
        /// <para>But that message CAN be empty: a managed form's DetailedMessage falls back to its caption, so a
        /// form with neither yields nothing, and a window caught mid-teardown reads back blank. Throwing that alone
        /// produced an InvalidOperationException with NO message -- which is what an intermittent nightly failure
        /// left behind, with no way to tell which dialog was responsible. Only in that case, fall back to the
        /// FormId ("TypeName:Title"), which always identifies the window.</para></summary>
        public static void EnsureCompleted(ActionResult actionResult)
        {
            if (!actionResult.Completed)
            {
                if (!string.IsNullOrEmpty(actionResult.Message))
                    throw new InvalidOperationException(actionResult.Message);

                throw new InvalidOperationException(LlmInstruction.Format(
                    @"The operation did not complete because this dialog is open: {0}",
                    string.IsNullOrEmpty(actionResult.FormId) ? @"(unidentified window)" : actionResult.FormId));
            }
        }
    }
}
