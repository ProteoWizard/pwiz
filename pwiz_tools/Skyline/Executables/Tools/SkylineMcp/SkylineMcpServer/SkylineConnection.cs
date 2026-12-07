/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 4.6) <noreply .at. anthropic.com>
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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using SkylineTool;

namespace SkylineMcpServer;

/// <summary>
/// MCP-specific connection manager for Skyline instances.
/// Handles instance discovery, targeting, and diagnostic logging.
/// Delegates all IJsonToolService calls to <see cref="SkylineJsonToolClient"/>.
///
/// <para>Connections are pooled, the way database connections are: a new one sets the options the AI Connector needs
/// (<see cref="IJsonToolService.SetConnectionOptions"/>) once, and <see cref="Dispose"/> returns it to the pool
/// for the next call rather than closing it. Only a connection whose last call got an answer goes back. One that
/// timed out or broke is really closed, because dropping the connection is what tells Skyline to abandon a call it
/// is still waiting on. Calls from the MCP client may arrive at the same time; each takes its own connection.</para>
/// </summary>
public class SkylineConnection : IJsonToolService, IDisposable
{
    // Idle connections by pipe name. Each Skyline process has its own pipe name (from a GUID), so a connection is only
    // ever handed back to a call for the instance it is connected to.
    private static readonly ConcurrentDictionary<string, ConcurrentBag<SkylineConnection>> _idleConnections =
        new ConcurrentDictionary<string, ConcurrentBag<SkylineConnection>>();

    // How long Skyline may wait for work a call started before returning that it is still finishing. Well inside
    // SkylineTools.CallTimeout, so the verb's own message, which says what is unfinished, arrives before the timeout.
    private const int MAX_WAIT_SECONDS = 10;

    private readonly SkylineJsonToolClient _client;
    private readonly string _pipeName;
    // True once a call has been answered (a result or an error from Skyline); false while a call is out, and after one
    // that never got its answer. Only a connection left true may go back to the pool.
    private bool _answered = true;
    // Set while the connection belongs to no caller (pooled or closed), so a second Dispose cannot pool it twice.
    private bool _released;

    /// <summary>
    /// Identity string from the connected Skyline instance (e.g.,
    /// "Skyline-daily (64-bit) 26.1.1.238"). Readable after Dispose
    /// for error enrichment.
    /// </summary>
    public string SkylineVersion { get; private set; }

    /// <summary>
    /// When set, TryConnect targets this specific Skyline process instead of the
    /// most recently started one. Set via the skyline_set_instance MCP tool.
    /// </summary>
    public static int? TargetProcessId { get; set; }

    /// <summary>
    /// When true, requests include diagnostic logging.
    /// Set via the skyline_set_logging MCP tool.
    /// </summary>
    public static bool LoggingEnabled { get; set; }

    /// <summary>
    /// Diagnostic log content from the most recent response, or null if absent.
    /// </summary>
    public static string LastLog { get; set; }

    private SkylineConnection(SkylineJsonToolClient client, string pipeName)
    {
        _client = client;
        _pipeName = pipeName;
    }

    // --- IJsonToolService delegation to SkylineJsonToolClient ---

    // 0-arg methods
    public string GetDocumentPath() { return CallClient(c => c.GetDocumentPath()); }
    public string GetVersion() { return CallClient(c => c.GetVersion()); }
    public SelectionInfo GetSelection() { return CallClient(c => c.GetSelection()); }
    public string GetSelectionText() { return CallClient(c => c.GetSelectionText()); }
    public string GetReplicateName() { return CallClient(c => c.GetReplicateName()); }
    public string[] GetReplicateNames() { return CallClient(c => c.GetReplicateNames()); }
    public DocumentStatus GetDocumentStatus() { return CallClient(c => c.GetDocumentStatus()); }
    public string[] GetSettingsListTypes() { return CallClient(c => c.GetSettingsListTypes()); }
    public TutorialListItem[] GetAvailableTutorials() { return CallClient(c => c.GetAvailableTutorials()); }
    public ReportDocTopicSummary[] GetReportDocTopics(string dataSource = null) { return CallClient(c => c.GetReportDocTopics(dataSource)); }
    public string GetProcessId() { return CallClient(c => c.GetProcessId()); }
    public void SetConnectionOptions(ConnectionOptions options) { CallClientVoid(c => c.SetConnectionOptions(options)); }
    public int ModalNestingCount() { return CallClient(c => c.ModalNestingCount()); }
    public FormInfo[] GetOpenForms() { return CallClient(c => c.GetOpenForms()); }
    public ControlInfo[] GetControls(string formId) { return CallClient(c => c.GetControls(formId)); }
    public object PerformAction(UiElementPath path, string action, object value) { return CallClient(c => c.PerformAction(path, action, value)); }
    public string GetUiMode() { return CallClient(c => c.GetUiMode()); }
    public UndoRedoEntry[] GetUndoRedo() { return CallClient(c => c.GetUndoRedo()); }

    // 1-arg methods
    public string GetSelectedElementLocator(string elementType) { return CallClient(c => c.GetSelectedElementLocator(elementType)); }
    public string RunCommand(string[] args) { return CallClient(c => c.RunCommand(args)); }
    public string RunCommandSilent(string[] args) { return CallClient(c => c.RunCommandSilent(args)); }
    public string[] GetSettingsListNames(string listType, string groupName = null) { return CallClient(c => c.GetSettingsListNames(listType, groupName)); }
    public string[] GetSettingsListSelectedItems(string listType) { return CallClient(c => c.GetSettingsListSelectedItems(listType)); }
    public ReportDocTopicDetail GetReportDocTopic(string topicName, string dataSource = null) { return CallClient(c => c.GetReportDocTopic(topicName, dataSource)); }
    public void AddReportFromDefinition(ReportDefinition definition) { CallClientVoid(c => c.AddReportFromDefinition(definition)); }
    public void ReorderElements(string[] elementLocators) { CallClientVoid(c => c.ReorderElements(elementLocators)); }
    public void InsertSmallMoleculeTransitionList(string textCsv) { CallClientVoid(c => c.InsertSmallMoleculeTransitionList(textCsv)); }
    public ActionResult ImportProperties(string csvText) { return CallClient(c => c.ImportProperties(csvText)); }
    public void SetReplicate(string replicateName) { CallClientVoid(c => c.SetReplicate(replicateName)); }
    public void SetUiMode(string mode) { CallClientVoid(c => c.SetUiMode(mode)); }
    public void SetUndoRedoPosition(int index) { CallClientVoid(c => c.SetUndoRedoPosition(index)); }
    public string GetDocumentSettings(string filePath) { return CallClient(c => c.GetDocumentSettings(filePath)); }
    public string GetDefaultSettings(string filePath) { return CallClient(c => c.GetDefaultSettings(filePath)); }
    public ActionResult ClickMainMenuItem(string menuPath) { return CallClient(c => c.ClickMainMenuItem(menuPath)); }
    public ActionResult DismissWithAcceptButton(string formId) { return CallClient(c => c.DismissWithAcceptButton(formId)); }
    public ActionResult DismissWithCancelButton(string formId) { return CallClient(c => c.DismissWithCancelButton(formId)); }
    public WindowSize ResizeWindow(string formId, int width, int height) { return CallClient(c => c.ResizeWindow(formId, width, height)); }
    public ActionResult DismissWithButton(string formId, string button) { return CallClient(c => c.DismissWithButton(formId, button)); }

    // 2-arg methods
    public ActionResult ClickControlMenuItem(string formId, string control, string menuPath) { return CallClient(c => c.ClickControlMenuItem(formId, control, menuPath)); }
    public LocationEntry[] GetLocations(string level, string rootLocator = null) { return CallClient(c => c.GetLocations(level, rootLocator)); }
    public void SetSelectedElement(string elementLocator, string additionalLocators = null) { CallClientVoid(c => c.SetSelectedElement(elementLocator, additionalLocators)); }
    public string GetGraphData(string formId, string filePath = null) { return CallClient(c => c.GetGraphData(formId, filePath)); }
    public string GetGraphImage(string formId, string filePath = null) { return CallClient(c => c.GetGraphImage(formId, filePath)); }
    public ImageBytesMetadata GetGraphImageBytes(string formId) { return CallClient(c => c.GetGraphImageBytes(formId)); }
    public SkylineTool.Rectangle GetGraphZoom(string formId) { return CallClient(c => c.GetGraphZoom(formId)); }
    public SkylineTool.Rectangle ZoomGraphTo(string formId, SkylineTool.Rectangle bounds) { return CallClient(c => c.ZoomGraphTo(formId, bounds)); }
    public ActionResult ClickGraph(string formId, SkylineTool.Rectangle bounds) { return CallClient(c => c.ClickGraph(formId, bounds)); }
    public ActionResult ShowFullScan(double retentionTime, string replicateName = null, string transitionLocator = null) { return CallClient(c => c.ShowFullScan(retentionTime, replicateName, transitionLocator)); }
    public ActionResult SendText(string formId, string controlId, string text) { return CallClient(c => c.SendText(formId, controlId, text)); }
    public ActionResult SendKeyStroke(string formId, string controlId, string keyStroke) { return CallClient(c => c.SendKeyStroke(formId, controlId, keyStroke)); }
    public string GetFormImage(string formId, string filePath = null) { return CallClient(c => c.GetFormImage(formId, filePath)); }
    public ImageBytesMetadata GetFormImageBytes(string formId) { return CallClient(c => c.GetFormImageBytes(formId)); }
    public string GetSettingsListItem(string listType, string itemName) { return CallClient(c => c.GetSettingsListItem(listType, itemName)); }
    public ActionResult SelectSettingsListItems(string listType, string[] itemNames) { return CallClient(c => c.SelectSettingsListItems(listType, itemNames)); }
    public ActionResult ImportFasta(string textFasta, string keepEmptyProteins = null) { return CallClient(c => c.ImportFasta(textFasta, keepEmptyProteins)); }
    public ActionResult ClickFormButton(string formId, string button) { return CallClient(c => c.ClickFormButton(formId, button)); }
    public string GetGridText(string formId, string gridId) { return CallClient(c => c.GetGridText(formId, gridId)); }

    // 3-arg methods
    public ReportMetadata ExportReport(string reportName, string filePath, string culture) { return CallClient(c => c.ExportReport(reportName, filePath, culture)); }
    public ReportMetadata ExportReportFromDefinition(ReportDefinition definition, string filePath, string culture) { return CallClient(c => c.ExportReportFromDefinition(definition, filePath, culture)); }
    public TutorialMetadata GetTutorial(string name, string language = "en", string filePath = null) { return CallClient(c => c.GetTutorial(name, language, filePath)); }
    public void AddSettingsListItem(string listType, string itemXml, bool overwrite = false) { CallClientVoid(c => c.AddSettingsListItem(listType, itemXml, overwrite)); }
    public ImageBytesMetadata GetTutorialImageBytes(string name, string imageFilename, string language = "en") { return CallClient(c => c.GetTutorialImageBytes(name, imageFilename, language)); }
    public ActionResult SetFormValue(string formId, string controlId, string value) { return CallClient(c => c.SetFormValue(formId, controlId, value)); }
    public string GetFormValue(string formId, string controlId) { return CallClient(c => c.GetFormValue(formId, controlId)); }
    public string[] GetOptions(string formId, string controlId) { return CallClient(c => c.GetOptions(formId, controlId)); }
    public ActionResult SetGridText(string formId, string controlId, string text) { return CallClient(c => c.SetGridText(formId, controlId, text)); }
    public ActionResult SetCurrentCellAddress(string formId, string controlId, int column, int row) { return CallClient(c => c.SetCurrentCellAddress(formId, controlId, column, row)); }

    // 4-arg methods
    public TutorialImageMetadata GetTutorialImage(string name, string imageFilename, string language = "en", string filePath = null) { return CallClient(c => c.GetTutorialImage(name, imageFilename, language, filePath)); }

    // 5-arg methods
    public ReportRowsResult GetReportFromDefinitionRows(ReportDefinition definition, int offset, int count, bool includeMaxLength, string culture)
    {
        return CallClient(c => c.GetReportFromDefinitionRows(definition, offset, count, includeMaxLength, culture));
    }

    // 7-arg methods
    public ReportRowsResult GetReportRows(string reportName, int offset, int count, string[] columns, ReportFilter[] filter, bool includeMaxLength, string culture)
    {
        return CallClient(c => c.GetReportRows(reportName, offset, count, columns, filter, includeMaxLength, culture));
    }

    /// <summary>
    /// Abandons a call that has waited too long: cancelling the response read releases the pipe handle so that
    /// disposing this connection really does disconnect, which is what tells Skyline to stop waiting. See
    /// <see cref="SkylineJsonToolClient.CancellationToken"/>.
    /// </summary>
    public CancellationToken CancellationToken
    {
        get => _client.CancellationToken;
        set => _client.CancellationToken = value;
    }

    /// <summary>
    /// Delegates to the client and captures the diagnostic log.
    /// </summary>
    private T CallClient<T>(Func<SkylineJsonToolClient, T> action)
    {
        _answered = false;
        try
        {
            var result = action(_client);
            _answered = true;
            LastLog = _client.LastLog;
            return result;
        }
        catch (JsonRpcException)
        {
            _answered = true; // Skyline answered with an error; the connection is fine
            throw;
        }
    }

    /// <summary>
    /// Delegates a void call to the client and captures the diagnostic log.
    /// </summary>
    private void CallClientVoid(Action<SkylineJsonToolClient> action)
    {
        CallClient<object>(c =>
        {
            action(c);
            return null;
        });
    }

    /// <summary>
    /// Returns the connection to the pool if its last call was answered and Skyline still holds the other end;
    /// otherwise closes it, which is what tells Skyline to abandon a call that never got its answer.
    /// </summary>
    public void Dispose()
    {
        if (_released)
            return;
        _released = true;
        if (_answered && IsAlive())
        {
            // The caller's timeout is disposed once its call is over; the next caller sets its own.
            _client.CancellationToken = CancellationToken.None;
            _idleConnections.GetOrAdd(_pipeName, _ => new ConcurrentBag<SkylineConnection>()).Add(this);
        }
        else
        {
            _client.Dispose();
        }
    }

    // --- MCP-specific connection management ---

    /// <summary>
    /// Human-readable status message describing the current Skyline connection state.
    /// Returns null when connected; returns a message when not connected.
    /// </summary>
    public static string GetConnectionStatus()
    {
        var infos = FindConnectionFiles();
        if (infos.Count > 0)
            return null; // At least one live Skyline instance

        return "No Skyline instance is connected. " +
               "Start Skyline and choose Tools > AI Connector to connect.";
    }

    /// <summary>
    /// Connect to a Skyline instance. If TargetProcessId is set, connects to that
    /// specific instance; otherwise connects to the most recently started one.
    /// Returns null with a status message when no Skyline is available.
    /// </summary>
    public static (SkylineConnection Connection, string Error) TryConnect()
    {
        var infos = FindConnectionFiles();
        CloseIdleConnectionsExcept(infos);
        if (infos.Count == 0)
        {
            return (null, "No Skyline instance is connected. " +
                          "Start Skyline and choose Tools > AI Connector to connect.");
        }

        // If a specific instance is targeted, try it first
        if (TargetProcessId.HasValue)
        {
            var targeted = infos.FirstOrDefault(i => i.ProcessId == TargetProcessId.Value);
            if (targeted != null)
                return TryConnectToInstance(targeted);
            TargetProcessId = null; // Target no longer exists
        }

        // Sort by connected_at descending to prefer the most recent
        foreach (var info in infos.OrderByDescending(i => i.ConnectedAt))
        {
            var result2 = TryConnectToInstance(info);
            if (result2.Connection != null)
                return result2;

            if (result2.Error != null && result2.Error.Contains("not responding"))
                return result2;
        }

        // All connections failed
        return (null, "No Skyline instance is connected. " +
                      "Start Skyline and choose Tools > AI Connector to connect.");
    }

    /// <summary>
    /// The process ID of the Skyline instance <see cref="TryConnect"/> would connect to, without connecting,
    /// or null when no Skyline instance is available.
    /// </summary>
    public static int? GetTargetProcessId()
    {
        var infos = FindConnectionFiles();
        if (TargetProcessId.HasValue && infos.Any(i => i.ProcessId == TargetProcessId.Value))
            return TargetProcessId;
        return infos.OrderByDescending(i => i.ConnectedAt).FirstOrDefault()?.ProcessId;
    }

    /// <summary>
    /// Get information about all available Skyline instances, including document paths
    /// queried from each live instance.
    /// </summary>
    public static List<InstanceInfo> GetAvailableInstances()
    {
        var infos = FindConnectionFiles();
        var results = new List<InstanceInfo>();

        foreach (var info in infos)
        {
            string documentPath = null;
            try
            {
                var (connection, _) = TryConnectToInstance(info);
                if (connection != null)
                {
                    using (connection)
                    {
                        documentPath = connection.GetDocumentPath();
                    }
                }
            }
            catch
            {
                // Best effort - document path will be null
            }

            results.Add(new InstanceInfo
            {
                ProcessId = info.ProcessId,
                SkylineVersion = info.SkylineVersion,
                ConnectedAt = info.ConnectedAt,
                DocumentPath = documentPath,
                IsTargeted = TargetProcessId.HasValue && TargetProcessId.Value == info.ProcessId
            });
        }

        return results;
    }

    private static (SkylineConnection Connection, string Error) TryConnectToInstance(ConnectionInfo info)
    {
        string error = null;
        var connection = TakeIdleConnection(info.PipeName) ?? OpenConnection(info, out error);
        if (connection == null)
            return (null, error);
        connection._released = false;
        connection._client.LoggingEnabled = LoggingEnabled;
        return (connection, null);
    }

    // An idle connection to this pipe that Skyline still holds open, or null. Closes the ones it finds dead.
    private static SkylineConnection TakeIdleConnection(string pipeName)
    {
        if (!_idleConnections.TryGetValue(pipeName, out var idle))
            return null;
        while (idle.TryTake(out var connection))
        {
            if (connection.IsAlive())
                return connection;
            connection._client.Dispose();
        }
        return null;
    }

    // True while Skyline still holds its end of the pipe. PipeStream.IsConnected alone does not notice that Skyline
    // closed its end until the next read or write fails; PeekNamedPipe fails at once.
    private bool IsAlive()
    {
        var pipe = _client.Pipe;
        try
        {
            return pipe.IsConnected &&
                   PeekNamedPipe(pipe.SafePipeHandle, IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception)
        {
            return false; // A closed or invalid handle is not connected
        }
    }

    [DllImport(@"kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekNamedPipe(SafePipeHandle hNamedPipe, IntPtr lpBuffer, uint nBufferSize,
        IntPtr lpBytesRead, IntPtr lpTotalBytesAvail, IntPtr lpBytesLeftThisMessage);

    // Closes idle connections to Skyline instances that are gone, which would otherwise never be taken again.
    private static void CloseIdleConnectionsExcept(ICollection<ConnectionInfo> liveInstances)
    {
        foreach (string pipeName in _idleConnections.Keys)
        {
            if (liveInstances.Any(info => info.PipeName == pipeName))
                continue;
            if (_idleConnections.TryRemove(pipeName, out var idle))
            {
                while (idle.TryTake(out var connection))
                    connection._client.Dispose();
            }
        }
    }

    private static SkylineConnection OpenConnection(ConnectionInfo info, out string error)
    {
        error = null;
        // Connect opens the pipe for overlapped I/O, which is what lets a call that has run too long be abandoned:
        // cancelling the read releases the pipe handle, so disposing the connection actually disconnects it -- and
        // Skyline, seeing the disconnect, abandons the call. It also disposes the pipe if connecting fails.
        SkylineJsonToolClient client;
        try
        {
            client = SkylineJsonToolClient.Connect(info.PipeName);
        }
        catch (TimeoutException)
        {
            error = "Skyline is not responding. " +
                    "It may be busy processing data or showing a dialog. Try again in a moment.";
            return null;
        }
        catch (IOException)
        {
            return null; // Connection failed silently - try next
        }

        var connection = new SkylineConnection(client, info.PipeName) { SkylineVersion = info.SkylineVersion };
        try
        {
            connection.SetConnectionOptions(new ConnectionOptions { MaxWaitSeconds = MAX_WAIT_SECONDS });
        }
        catch (JsonRpcException e) when (e.Code == JsonToolConstants.ERROR_METHOD_NOT_FOUND)
        {
            // A Skyline from before SetConnectionOptions waits only briefly anyway; nothing to set.
        }
        catch (IOException)
        {
            client.Dispose();
            return null;
        }
        return connection;
    }

    /// <summary>
    /// Find all connection files, cleaning up stale entries whose processes are no longer running.
    /// </summary>
    private static List<ConnectionInfo> FindConnectionFiles()
    {
        string dir = JsonToolConstants.GetConnectionDirectory();
        if (!Directory.Exists(dir))
            return new List<ConnectionInfo>();

        var results = new List<ConnectionInfo>();

        // Scan for connection-*.json files, cleaning up stale entries
        foreach (string file in Directory.GetFiles(dir,
            JsonToolConstants.CONNECTION_FILE_PREFIX + "*" + JsonToolConstants.CONNECTION_FILE_EXT))
        {
            var info = TryLoadConnectionFile(file);
            if (info == null)
                continue;
            if (IsSkylineProcess(info.ProcessId))
                results.Add(info);
            else
                TryDeleteFile(file);
        }

        return results;
    }

    private static ConnectionInfo TryLoadConnectionFile(string path)
    {
        try
        {
            string json = File.ReadAllText(path);
            var info = JsonSerializer.Deserialize<ConnectionInfo>(json);
            if (info != null)
                info.FilePath = path;
            return info;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsSkylineProcess(int processId)
    {
        try
        {
            var process = Process.GetProcessById(processId);
            return Program.FunctionalTest ||
                   process.ProcessName.StartsWith("Skyline", StringComparison.OrdinalIgnoreCase) ||
                   process.ProcessName.StartsWith("TestRunner", StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { File.Delete(path); }
        catch { /* Best effort */ }
    }

    // POCO matching the Skyline connection file format
    private class ConnectionInfo
    {
        [JsonPropertyName("pipe_name")]
        public string PipeName { get; set; } = string.Empty;

        [JsonPropertyName("process_id")]
        public int ProcessId { get; set; }

        [JsonPropertyName("connected_at")]
        public string ConnectedAt { get; set; } = string.Empty;

        [JsonPropertyName("skyline_version")]
        public string SkylineVersion { get; set; } = string.Empty;

        [JsonIgnore]
        public string FilePath { get; set; }
    }

    public class InstanceInfo
    {
        public int ProcessId { get; set; }
        public string SkylineVersion { get; set; }
        public string ConnectedAt { get; set; }
        public string DocumentPath { get; set; }
        public bool IsTargeted { get; set; }
    }
}
