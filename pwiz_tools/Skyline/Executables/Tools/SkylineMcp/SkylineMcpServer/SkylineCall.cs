/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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
using System.Threading;
using System.Threading.Tasks;

namespace SkylineMcpServer;

/// <summary>
/// A tool's call to Skyline, which can go on after the tool has answered. A model can do nothing while it waits for a
/// tool, not even cancel what it is waiting for, so a tool waits only a short time. If the call has not finished by then
/// the tool answers with the call's id, and the call keeps its connection to Skyline, so that its result can still be
/// received.
/// </summary>
public class SkylineCall
{
    private const int DEFAULT_WAIT_MILLIS = 30_000;
    // Lets a test have a call which takes too long without waiting that long for it
    private const string ENV_WAIT_MILLIS = "SKYLINE_MCP_CALL_WAIT_MILLIS";

    // A call which nobody has asked about for this long is discarded, and disconnected if it is still going on
    private static readonly TimeSpan DISCARD_AFTER = TimeSpan.FromHours(1);

    // Older Skylines cannot do anything else until this call disconnects. They do not have the tools for jobs either.
    private const string SINGLE_CLIENT_MESSAGE =
        "This call did not finish in time and was abandoned, and its result is not available. Skyline is STILL DOING " +
        "the work it started (a document load, an import, a report) -- nothing was undone or cancelled. It can usually " +
        "accept other calls now, but this version of Skyline does not respond until it has finished reading report rows. " +
        "For work running behind a progress dialog, call skyline_get_open_forms to find the " +
        "dialog and skyline_dismiss_with_cancel_button on it to stop it. Otherwise wait and retry.";

    private static readonly object _lock = new object();
    // The calls which have been given an id. They stay here after they finish, until they are discarded.
    private static readonly List<SkylineCall> _slowCalls = new List<SkylineCall>();
    private static int _lastId;

    private readonly string _toolName;
    private readonly DateTime _startTime = DateTime.UtcNow;
    private readonly CancellationTokenSource _cancellation = new CancellationTokenSource();
    private readonly Task<object> _task;
    private volatile SkylineConnection _connection;
    private int _id;
    private DateTime _lastWaitTime = DateTime.UtcNow;

    private SkylineCall(string toolName, Func<SkylineCall, object> action)
    {
        _toolName = toolName;
        _task = Task.Factory.StartNew(() => action(this), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>
    /// Runs <paramref name="action"/>, and returns its result, or a message with the id to give to
    /// <see cref="WaitForResult"/> if it takes too long.
    /// </summary>
    /// <param name="toolName">The tool which is making the call</param>
    /// <param name="clientCancellation">Cancelled when the MCP client gives up on the tool. Nobody has been told the
    /// call's id, so this disconnects from Skyline.</param>
    /// <param name="action">Connects to Skyline, passes the connection to <see cref="SetConnection"/> and makes the
    /// call. It has to return its errors instead of throwing them.</param>
    public static object Run(string toolName, CancellationToken clientCancellation, Func<SkylineCall, object> action)
    {
        var call = new SkylineCall(toolName, action);
        using (clientCancellation.Register(call._cancellation.Cancel))
        {
            if (call._task.Wait(GetWaitMillis()))
                return call._task.Result;
        }
        if (call._connection?.IsSingleClient() == true)
        {
            // It may have finished while this was finding out
            if (call._task.IsCompleted)
                return call._task.Result;
            call._cancellation.Cancel();
            return SINGLE_CLIENT_MESSAGE;
        }
        lock (_lock)
        {
            DiscardOldCalls();
            call._id = ++_lastId;
            _slowCalls.Add(call);
        }
        return call.GetUnfinishedMessage();
    }

    /// <summary>
    /// Sets the connection which the call uses, and which is disconnected if the call is cancelled.
    /// </summary>
    public void SetConnection(SkylineConnection connection)
    {
        connection.CancellationToken = _cancellation.Token;
        _connection = connection;
    }

    /// <summary>
    /// Waits again for a call which took too long. Returns the same as <see cref="Run"/>. The result is kept, so that it
    /// can be asked for again.
    /// </summary>
    public static object WaitForResult(int id)
    {
        SkylineCall call;
        lock (_lock)
        {
            call = _slowCalls.FirstOrDefault(c => c._id == id);
            if (call == null)
                return GetUnknownIdMessage(id);
            call._lastWaitTime = DateTime.UtcNow;
        }
        return call._task.Wait(GetWaitMillis()) ? call._task.Result : call.GetUnfinishedMessage();
    }

    private static void DiscardOldCalls()
    {
        var oldCalls = _slowCalls.Where(c => DateTime.UtcNow - c._lastWaitTime > DISCARD_AFTER).ToList();
        foreach (var call in oldCalls)
        {
            call._cancellation.Cancel();
            _slowCalls.Remove(call);
        }
    }

    private string GetUnfinishedMessage()
    {
        int seconds = (int) (DateTime.UtcNow - _startTime).TotalSeconds;
        return $"Skyline is still working on this {_toolName} call after {seconds} seconds. The call goes on, and " +
               "Skyline can accept other calls in the meantime. " +
               $"Call skyline_wait_for_call with callId {_id} to get the result; do not repeat the original call, which " +
               "would do the work again. " +
               "To see how far along it is, or to stop it, call skyline_get_running_jobs and skyline_cancel_job if it is " +
               "running as a job. For work running behind a progress dialog, call skyline_get_open_forms to find the " +
               "dialog and skyline_dismiss_with_cancel_button on it to stop it.";
    }

    private static string GetUnknownIdMessage(int id)
    {
        string message = $"There is no call {id}. Only a call which did not finish in time has an id.";
        if (_slowCalls.Count == 0)
            return message;
        return message + " The calls which can be waited for are: " +
               string.Join(", ", _slowCalls.Select(c => $"{c._id} ({c._toolName})")) + ".";
    }

    private static int GetWaitMillis()
    {
        return int.TryParse(Environment.GetEnvironmentVariable(ENV_WAIT_MILLIS), out int millis) && millis > 0
            ? millis
            : DEFAULT_WAIT_MILLIS;
    }
}

/// <summary>
/// The request from the MCP client which the current tool is answering.
/// </summary>
public class ToolRequest
{
    private static readonly AsyncLocal<ToolRequest> _current = new AsyncLocal<ToolRequest>();

    public ToolRequest(string toolName, CancellationToken cancellationToken)
    {
        ToolName = toolName;
        CancellationToken = cancellationToken;
    }

    public static ToolRequest Current
    {
        get => _current.Value;
        set => _current.Value = value;
    }

    public string ToolName { get; }
    /// <summary>Cancelled when the client gives up on the request, such as when the user interrupts the model.</summary>
    public CancellationToken CancellationToken { get; }
}
