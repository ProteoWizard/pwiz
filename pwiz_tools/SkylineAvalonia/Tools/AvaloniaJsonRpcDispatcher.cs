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

using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Model.Util;

namespace pwiz.SkylineAvalonia.Tools;

/// <summary>
/// Dispatches each JSON-RPC request to a new <see cref="AvaloniaJsonToolService"/>.
/// </summary>
internal sealed class AvaloniaJsonRpcDispatcher : JsonRpcDispatcherBase
{
    // How long closing waits for the answers to the requests being served
    private const int SHUTDOWN_RESPONSE_TIMEOUT_MILLIS = 2000;

    private readonly MainWindow _mainWindow;
    private readonly object _commandLock = new();

    public AvaloniaJsonRpcDispatcher(MainWindow mainWindow, string toolServiceName)
        : base(toolServiceName, typeof(AvaloniaJsonToolService))
    {
        _mainWindow = mainWindow;
    }

    protected override JsonToolService CreateToolService(CancellationToken cancellationToken, JsonToolService.ToolLog log)
    {
        return new AvaloniaJsonToolService(this, _mainWindow, cancellationToken, log);
    }

    /// <summary>
    /// Runs a command on the calling thread, unless one from another connection is still running: each starts from
    /// the document in the window and puts its own back.
    /// </summary>
    public string RunCommand(Func<string> command)
    {
        if (!Monitor.TryEnter(_commandLock))
        {
            throw new InvalidOperationException(LlmInstruction.SpaceSeparate(
                @"Cannot run a command while another is running. Wait for it, or cancel it: get_running_jobs has its id."));
        }
        try
        {
            return command();
        }
        finally
        {
            Monitor.Exit(_commandLock);
        }
    }

    /// <summary>
    /// Called as the main window closes, on the UI thread. A request still being served, like the dismissal of
    /// the save-changes prompt that closed it, stops waiting for the UI thread and gets its answer sent before
    /// the process ends.
    /// </summary>
    public void Shutdown()
    {
        BackgroundJobs.CancelAll();
        WaitForResponsesSent(SHUTDOWN_RESPONSE_TIMEOUT_MILLIS);
        Dispose();
    }
}
