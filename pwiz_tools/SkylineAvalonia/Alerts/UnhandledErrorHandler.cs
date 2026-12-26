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
using Avalonia.Controls;
using Avalonia.Threading;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Util;

namespace pwiz.SkylineAvalonia.Alerts;

/// <summary>
/// Keeps an error the code did not expect from ending Skyline: an exception that reaches the UI
/// thread's dispatcher, or a task's exception nobody looked at, is shown in a
/// <see cref="ReportErrorWindow"/> and Skyline carries on, as Skyline's ReportErrorDlg does. An exception
/// on another thread still ends the process, as .NET allows nothing else.
/// </summary>
internal sealed class UnhandledErrorHandler
{
    private readonly HashSet<string> _reported = new();
    private ReportErrorWindow? _showing;

    /// <summary>The window to show the report over, and whose document can be attached.</summary>
    public Func<Window?> GetOwner { get; set; } = () => null;

    public Func<SrmDocument?> GetDocument { get; set; } = () => null;

    public void Install()
    {
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            e.Handled = true;
            Report(e.Exception);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            e.SetObserved();
            Dispatcher.UIThread.Post(() => Report(e.Exception.GetBaseException()));
        };
    }

    /// <summary>
    /// Shows the error, unless a report is already showing or this error has been reported: an error in
    /// layout or rendering happens again on every pass, and one window about it is enough.
    /// </summary>
    public void Report(Exception exception)
    {
        Trace.TraceError(@"Unhandled exception: {0}", exception);
        var report = new ErrorReport(exception, new StackTrace(1, true));
        if (_showing != null || !_reported.Add(report.PostTitle))
            return;
        try
        {
            var window = new ReportErrorWindow(report, GetDocument);
            _showing = window;
            window.Closed += (_, _) => _showing = null;
            var owner = GetOwner();
            if (owner is { IsVisible: true })
                window.ShowDialog(owner);
            else
                window.Show();
        }
        catch (Exception e)
        {
            // Nothing more can be shown; the error is in the trace log and on the console.
            _showing = null;
            Console.Error.WriteLine(@"Unhandled exception: {0}", exception);
            Console.Error.WriteLine(@"Failed to show the error report: {0}", e);
        }
    }
}
