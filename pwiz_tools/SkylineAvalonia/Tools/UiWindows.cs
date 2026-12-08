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

using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Ui;
using pwiz.Skyline.Util.Extensions;
using pwiz.SkylineAvalonia.Reports;
using SkylineTool;

namespace pwiz.SkylineAvalonia.Tools;

/// <summary>
/// The windows and panels of Avalonia Skyline as <see cref="IUiWindow"/>s, and what a user's gesture on
/// them does: it runs on the UI thread, then what it started is let settle, and a window it opened is
/// named in its result for the caller to drive next. Callable from any thread.
/// </summary>
internal sealed class UiWindows
{
    // How long a dismissed dialog may take to close, as one that saves on OK does
    private const int DISMISS_TIMEOUT_MILLIS = 30000;
    // How long a grid verb waits for a report to run, and how often it looks
    private const int REPORT_TIMEOUT_MILLIS = 30000;
    private const int REPORT_POLL_MILLIS = 100;
    public const string MESSAGE_SKYLINE_CLOSED = @"Skyline closed.";

    private readonly MainWindow _mainWindow;

    public UiWindows(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
    }

    /// <summary>How long to give the UI thread to answer before giving up. One that is free does it at once.</summary>
    public int UiThreadTimeoutMillis { get; set; } = 2000;

    public IUiWindow MainWindow => new AvaloniaUiWindow(this, OnUiThread(() => new OpenForms(_mainWindow).DescribeWindow(_mainWindow).Id));

    public IList<IUiWindow> OpenWindows =>
        OnUiThread(() => new OpenForms(_mainWindow).GetForms())
            .Select(form => (IUiWindow)new AvaloniaUiWindow(this, form.Id, form)).ToList();

    public IUiWindow GetWindow(string formId) => new AvaloniaUiWindow(this, formId);

    public ActionResult ClickMainMenuItem(string menuPath)
    {
        return Gesture(() => new MenuClicker(_mainWindow.MainMenu, @"the menu bar").Click(menuPath));
    }

    /// <summary>
    /// Runs a function on the UI thread and returns its result, or throws if the UI thread is too busy to
    /// run it in time or Skyline has closed.
    /// </summary>
    public T OnUiThread<T>(Func<T> func)
    {
        if (Dispatcher.UIThread.CheckAccess())
            return func();
        var task = Dispatcher.UIThread.InvokeAsync(func).GetTask();
        // WaitAny, unlike Wait, does not throw when the function did, and GetResult throws what it threw
        // rather than an AggregateException around it
        if (Task.WaitAny(new Task[] { task, _mainWindow.ClosedTask }, UiThreadTimeoutMillis) < 0)
        {
            throw new TimeoutException(LlmInstruction.SpaceSeparate(@"Skyline's user interface is busy and did",
                @"not answer in time. Try again."));
        }
        if (!task.IsCompleted)
            throw new InvalidOperationException(MESSAGE_SKYLINE_CLOSED);
        return task.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Does a user's gesture on the UI thread and lets what it starts settle. A window it opened is the dialog
    /// the result names, for the caller to drive next.
    /// </summary>
    public ActionResult Gesture(Action gesture)
    {
        var before = OnUiThread(() =>
        {
            var windows = new OpenForms(_mainWindow).Windows;
            gesture();
            return windows;
        });
        try
        {
            WaitForUiIdle();
            return OnUiThread(() => ResultAfter(before));
        }
        catch (InvalidOperationException) when (_mainWindow.ClosedTask.IsCompleted)
        {
            return new ActionResult { Completed = true, Message = MESSAGE_SKYLINE_CLOSED };
        }
    }

    /// <summary>Closes a dialog with one of its buttons, and waits until it has closed.</summary>
    private ActionResult Dismiss(string formId, Action<FormControls> dismiss)
    {
        var (window, before) = OnUiThread(() =>
        {
            var dialog = FindDialog(formId);
            var windows = new OpenForms(_mainWindow).Windows;
            dismiss(Controls(formId));
            return (dialog, windows);
        });
        var stopwatch = Stopwatch.StartNew();
        try
        {
            while (true)
            {
                WaitForUiIdle();
                if (!OnUiThread(() => window.IsVisible))
                    break;
                if (stopwatch.ElapsedMilliseconds > DISMISS_TIMEOUT_MILLIS)
                {
                    return new ActionResult
                    {
                        Completed = false, FormId = formId,
                        Message = LlmInstruction.SpaceSeparate(@"The dialog did not close. It says:",
                            OnUiThread(() => FormControls.WindowText(window))),
                    };
                }
            }
            // A dialog that closes Skyline, as its save-changes prompt does, closes the main window next
            WaitForUiIdle();
            return OnUiThread(() => ResultAfter(before));
        }
        catch (InvalidOperationException) when (_mainWindow.ClosedTask.IsCompleted)
        {
            return new ActionResult { Completed = true, Message = MESSAGE_SKYLINE_CLOSED };
        }
    }

    private void WaitForUiIdle()
    {
        // Twice, because a window the gesture opens is shown in a pass after the one that ran the gesture
        for (int i = 0; i < 2; i++)
        {
            var idle = Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).GetTask();
            Task.WaitAny(new[] { idle, _mainWindow.ClosedTask }, UiThreadTimeoutMillis);
        }
        if (_mainWindow.ClosedTask.IsCompleted)
            throw new InvalidOperationException(MESSAGE_SKYLINE_CLOSED);
    }

    // UI thread only
    private ActionResult ResultAfter(IReadOnlyList<Window> before)
    {
        var openForms = new OpenForms(_mainWindow);
        var opened = openForms.Windows.FirstOrDefault(window => !before.Contains(window));
        if (opened == null)
            return new ActionResult { Completed = true };
        var form = openForms.DescribeWindow(opened);
        return new ActionResult { Completed = false, FormId = form.Id, Message = form.DetailedMessage ?? form.Title };
    }

    // UI thread only
    private FormControls Controls(string formId)
    {
        return new FormControls(formId, FindFormControl(formId));
    }

    // UI thread only
    private Control FindFormControl(string formId)
    {
        return new OpenForms(_mainWindow).FindForm(formId)
               ?? throw new ArgumentException(@"No open form has the id " + formId + @". Call get_open_forms for the ids of the open forms.");
    }

    // UI thread only
    private Window FindDialog(string formId)
    {
        return FindFormControl(formId) as Window
               ?? throw new ArgumentException(LlmInstruction.SpaceSeparate(@"The form", formId,
                   @"is a panel of the main window, not a dialog, so it cannot be dismissed."));
    }

    /// <summary>The report grid of a form, once the report it is running, if any, shows its rows.</summary>
    private ReportGridView WaitForReport(string formId)
    {
        var grid = OnUiThread(() => FindReportGrid(formId));
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            // A change the caller just made starts the report again in the UI thread's next pass
            WaitForUiIdle();
            if (!OnUiThread(() => grid.IsRunning))
                return grid;
            if (stopwatch.ElapsedMilliseconds > REPORT_TIMEOUT_MILLIS)
                throw new TimeoutException(@"The report in " + formId + @" is still running. Try again.");
            Thread.Sleep(REPORT_POLL_MILLIS);
        }
    }

    // UI thread only
    private ReportGridView FindReportGrid(string formId)
    {
        var form = FindFormControl(formId);
        return form as ReportGridView
               ?? form.GetLogicalDescendants().OfType<ReportGridView>().FirstOrDefault()
               ?? throw new ArgumentException(LlmInstruction.SpaceSeparate(@"The form", formId,
                   @"has no grid. Open one from View > Live Reports, such as the Document Grid."));
    }

    /// <summary>A window or panel, found by its form id each time it is acted on.</summary>
    private sealed class AvaloniaUiWindow : IUiWindow
    {
        private readonly UiWindows _windows;
        // What the window was when it was listed, if it was
        private readonly FormInfo? _listed;

        public AvaloniaUiWindow(UiWindows windows, string formId, FormInfo? listed = null)
        {
            _windows = windows;
            FormId = formId;
            _listed = listed;
        }

        public string FormId { get; }

        public FormInfo GetFormInfo()
        {
            return _listed ?? _windows.OnUiThread(() => new OpenForms(_windows._mainWindow).GetForms().FirstOrDefault(form => form.Id == FormId))
                   ?? throw new ArgumentException(@"No open form has the id " + FormId + @". Call get_open_forms for the ids of the open forms.");
        }

        public ControlInfo[] GetControls()
        {
            return _windows.OnUiThread(() => _windows.Controls(FormId).Describe());
        }

        public ActionResult ClickButton(string button)
        {
            return _windows.Gesture(() => FormControls.Click(_windows.Controls(FormId).Find(button, FormControls.IsClickable, @"button")));
        }

        public ActionResult SetValue(string controlId, string value)
        {
            return _windows.Gesture(() => FormControls.SetValue(_windows.Controls(FormId).Find(controlId, FormControls.IsValued, @"field"), value));
        }

        public string GetValue(string controlId)
        {
            return _windows.OnUiThread(() => FormControls.GetValue(_windows.Controls(FormId).Find(controlId, FormControls.IsValued, @"field")));
        }

        public string[] GetOptions(string controlId)
        {
            return _windows.OnUiThread(() => FormControls.Options(_windows.Controls(FormId).Find(controlId, FormControls.IsList, @"list")));
        }

        /// <summary>
        /// Clicks an item of a graph's right-click menu, the only menu a graph has, so the control may be
        /// empty or name the graph; or of a form's drop-down menu, which the control names, or may leave out
        /// when the form has one. A graph's menu is built as a right-click builds it, a drop-down is opened as
        /// its button opens it, and the click is posted.
        /// </summary>
        public ActionResult ClickMenuItem(string control, string menuPath)
        {
            return _windows.Gesture(() =>
            {
                if (new OpenForms(_windows._mainWindow).FindGraph(FormId) is { } graph)
                {
                    new MenuClicker(graph.BuildContextMenu(), @"the graph's right-click menu").Click(menuPath);
                    return;
                }
                var button = (Button)_windows.Controls(FormId).Find(control, FormControls.HasMenu, @"drop-down menu");
                var flyout = (MenuFlyout)button.Flyout!;
                flyout.ShowAt(button);
                new MenuClicker(flyout, @"the drop-down menu").Click(menuPath, flyout.Hide);
            });
        }

        // A live report window has one grid, so the grid's name may be left out, and is not checked.

        public string GetGridText(string gridId)
        {
            var grid = _windows.WaitForReport(FormId);
            return _windows.OnUiThread(() => grid.Message is { } message
                ? throw new InvalidOperationException(@"The grid shows no rows. It says: " + message)
                : grid.GetText());
        }

        public ActionResult SetCurrentCellAddress(string gridId, int column, int row)
        {
            var grid = _windows.WaitForReport(FormId);
            _windows.OnUiThread(() =>
            {
                grid.SetCurrentCell(column, row);
                return true;
            });
            return new ActionResult { Completed = true };
        }

        public ActionResult SetGridText(string gridId, string text)
        {
            var grid = _windows.WaitForReport(FormId);
            int cellCount = _windows.OnUiThread(() => grid.Paste(text));
            return new ActionResult
            {
                Completed = true,
                Message = cellCount == 0
                    ? @"No cell changed: the columns the text covers are read-only."
                    : string.Format(CultureInfo.InvariantCulture, @"Set {0} cells.", cellCount),
            };
        }

        public ActionResult DismissWithButton(string button)
        {
            return _windows.Dismiss(FormId, controls => FormControls.Click(controls.Find(button, FormControls.IsClickable, @"button")));
        }

        public ActionResult DismissWithAcceptButton()
        {
            return _windows.Dismiss(FormId, controls => FormControls.Click(controls.DefaultButton ?? throw new InvalidOperationException(
                LlmInstruction.SpaceSeparate(@"The form", FormId, @"has no default button. Click the button to use with",
                    @"click_form_button or dismiss_with_button."))));
        }

        public ActionResult DismissWithCancelButton()
        {
            return _windows.Dismiss(FormId, controls =>
            {
                if (controls.CancelButton is { } cancel)
                    FormControls.Click(cancel);
                else
                    _windows.FindDialog(FormId).Close();
            });
        }
    }
}
