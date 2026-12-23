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
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using pwiz.Common.Collections;
using pwiz.Common.DataBinding;
using pwiz.Common.DataBinding.Controls;
using pwiz.Common.DataBinding.Layout;
using pwiz.Common.SystemUtil;
using pwiz.Common.SystemUtil.PInvoke;
using pwiz.Skyline.Controls;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.ElementLocators;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.Skyline.UtilUI;
using pwiz.Skyline.Model.Util.Extensions;
using SkylineTool;
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Serialization;
using JSON_RPC = SkylineTool.JsonToolConstants.JSON_RPC;

namespace pwiz.Skyline.ToolsUI
{
    /// <summary>
    /// JSON named pipe server hosted inside the Skyline process.
    /// Replaces the connector's JsonPipeServer by dispatching directly
    /// to ToolService methods without BinaryFormatter serialization.
    /// </summary>
    public class JsonToolServer : IJsonToolService, IDisposable
    {

        /// <summary>
        /// Shared Newtonsoft.Json settings configured with snake_case naming.
        /// Used for POCO serialization/deserialization in the dispatch layer so
        /// PascalCase C# properties map to snake_case JSON keys.
        /// </summary>
        private static readonly JsonSerializerSettings _snakeCaseSettings =
            new JsonSerializerSettings
            {
                ContractResolver = new DefaultContractResolver
                {
                    NamingStrategy = new SnakeCaseNamingStrategy()
                }
            };

        // JSON-RPC 2.0 request/response POCOs for typed deserialization

        private class JsonRpcRequest
        {
            [JsonProperty(nameof(JSON_RPC.method))]
            public string Method { get; set; }
            [JsonProperty(nameof(JSON_RPC.@params))]
            public JToken[] Params { get; set; }
            [JsonProperty(nameof(JSON_RPC.id))]
            public int Id { get; set; }
            [JsonProperty(nameof(JSON_RPC._log))]
            public bool Log { get; set; }
        }

        private class JsonRpcResponse
        {
            [JsonProperty(nameof(JSON_RPC.jsonrpc))]
            public string Jsonrpc { get; set; } = JsonToolConstants.JSONRPC_VERSION;
            [JsonProperty(nameof(JSON_RPC.result))]
            public object Result { get; set; }
            [JsonProperty(nameof(JSON_RPC.error))]
            public JsonRpcError Error { get; set; }
            [JsonProperty(nameof(JSON_RPC.id))]
            public int Id { get; set; }
            [JsonProperty(nameof(JSON_RPC._log), NullValueHandling = NullValueHandling.Ignore)]
            public string Log { get; set; }

            // JSON-RPC 2.0: result present only on success, error present only on failure
            public bool ShouldSerializeResult() { return Error == null; }
            public bool ShouldSerializeError() { return Error != null; }
        }

        private class JsonRpcError
        {
            [JsonProperty(nameof(JSON_RPC.code))]
            public int Code { get; set; }
            [JsonProperty(nameof(JSON_RPC.message))]
            public string Message { get; set; }
        }

        private class JsonRpcException : Exception
        {
            public int Code { get; }
            public JsonRpcException(int code, string message) : base(message) { Code = code; }
        }

        private readonly string _pipeName;
        private readonly Thread _serverThread;
        private readonly Dictionary<string, MethodInfo> _methods;
        private volatile bool _stopping;

        // The diagnostic log of the request being served on this thread, or null when that request did not ask for
        // one. Thread-local for the same reason as the cancellation below: each connection is served on its own thread.
        private static readonly ThreadLocal<ToolLog> _currentLog = new ThreadLocal<ToolLog>();

        // ===== Client-disconnect cancellation =====

        // The cancellation of the request being served ON THIS THREAD. Thread-local, not one field for the server,
        // because the server assumes it is called in a multi-threaded way: several clients may be in flight at once,
        // and cancelling one must not touch the others. Each request installs its own source (and disposes it when it
        // finishes); everything the request builds -- every UiElement -- carries the token, so the whole call tree can
        // be abandoned when that one client disconnects.
        private static readonly ThreadLocal<CancellationTokenSource> _requestCancellation =
            new ThreadLocal<CancellationTokenSource>();

        /// <summary>The cancellation of the request being served on the calling thread, or
        /// <see cref="CancellationToken.None"/> when the caller is not a request (in-process, no client to
        /// disconnect). Every IJsonToolService method here reads this FIRST and hands it to whatever it builds, so
        /// the token travels with the work instead of being looked up from a static deep inside it.
        ///
        /// <para>PRIVATE on purpose, and it must stay that way: it is only meaningful on the thread serving the
        /// request. Read from anywhere else -- a UI thread, a worker a verb spun up -- it quietly returns None, and
        /// the work it guards would silently become uncancellable. Only the verbs below may read it; everything
        /// deeper takes the token as a parameter.</para></summary>
        private static CancellationToken RequestCancellation =>
            _requestCancellation.Value?.Token ?? CancellationToken.None;

        // How often the pipe is peeked while a request is in flight: free enough to run continuously, quick enough
        // that a client which gave up does not wait noticeably for the server to notice it is gone.
        private const int DISCONNECT_POLL_MILLIS = 200;

        public string PipeName { get { return _pipeName; } }

        /// <summary>
        /// The JSON server stands alone: it needs no <see cref="ToolService"/> (the legacy BinaryFormatter
        /// service), only the name the two of them derive their pipe names from -- so it can be started by
        /// itself, before the main window exists (see Program.StartToolService).
        /// </summary>
        public JsonToolServer(string toolServiceName)
        {
            _pipeName = JsonToolConstants.GetJsonPipeName(toolServiceName);
            _serverThread = new Thread(ServerLoop) { IsBackground = true };

            // Build method dictionary from IJsonToolService interface, mapped to
            // implementations on this class. Supports typed parameters and return values.
            _methods = typeof(IJsonToolService).GetMethods()
                .ToDictionary(m => m.Name, m => GetType().GetMethod(m.Name,
                    m.GetParameters().Select(p => p.ParameterType).ToArray()));
        }

        public void Start()
        {
            _serverThread.Start();
        }

        public void Dispose()
        {
            _stopping = true;
            // Connect to unblock WaitForConnection, then close
            try
            {
                using var client = new NamedPipeClientStream(@".", _pipeName, PipeDirection.InOut);
                client.Connect(500);
            }
            catch
            {
                // Expected when shutting down
            }
            DeleteConnectionInfo();
        }

        public void WriteConnectionInfo()
        {
            string dir = JsonToolConstants.GetConnectionDirectory();
            Directory.CreateDirectory(dir);
            var info = new
            {
                pipe_name = _pipeName,
                process_id = Process.GetCurrentProcess().Id,
                connected_at = DateTime.UtcNow.ToString(@"o"),
                skyline_version = Install.ProgramNameAndVersion
            };
            File.WriteAllText(JsonToolConstants.GetConnectionFilePath(_pipeName),
                JsonConvert.SerializeObject(info, Newtonsoft.Json.Formatting.Indented));

            // Clean up stale files from dead instances
            CleanupStaleConnectionFiles(dir);
        }

        private void DeleteConnectionInfo()
        {
            try
            {
                string path = JsonToolConstants.GetConnectionFilePath(_pipeName);
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Ignore cleanup errors
            }
        }

        private static void CleanupStaleConnectionFiles(string dir)
        {
            foreach (string file in Directory.GetFiles(dir,
                JsonToolConstants.CONNECTION_FILE_PREFIX + @"*" + JsonToolConstants.CONNECTION_FILE_EXT))
            {
                try
                {
                    string json = File.ReadAllText(file);
                    var obj = JsonConvert.DeserializeAnonymousType(json, new { process_id = 0 });
                    int pid = obj.process_id;
                    if (!IsSkylineProcess(pid))
                        File.Delete(file);
                }
                catch
                {
                    // Ignore parse/access errors
                }
            }
        }

        private static bool IsSkylineProcess(int processId)
        {
            try
            {
                var process = Process.GetProcessById(processId);
                return ProgramContext.FunctionalTest ||
                       process.ProcessName.StartsWith(@"Skyline", StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        /// <summary>
        /// Accepts connections and hands each to its own thread, then goes straight back to waiting, so a client
        /// parked in a long verb never keeps another client out. The pipe allows any number of instances, as the
        /// legacy <see cref="RemoteService"/> does.
        /// </summary>
        private void ServerLoop()
        {
            while (!_stopping)
            {
                NamedPipeServerStream pipe = null;
                try
                {
                    pipe = new NamedPipeServerStream(
                        _pipeName,
                        PipeDirection.InOut,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Message);
                    pipe.WaitForConnection();
                    if (_stopping)
                    {
                        pipe.Dispose();
                        break;
                    }

                    var connectionPipe = pipe;
                    new Thread(() => ServeConnection(connectionPipe))
                    {
                        Name = @"JsonToolServerConnection-" + _pipeName,
                        IsBackground = true
                    }.Start();
                }
                catch (Exception)
                {
                    pipe?.Dispose();
                    if (!_stopping)
                        Thread.Sleep(100); // Brief pause before retrying
                }
            }
        }

        // Handles requests on one connection until the client disconnects or the server stops.
        private void ServeConnection(NamedPipeServerStream pipe)
        {
            using (pipe)
            {
                while (pipe.IsConnected && !_stopping)
                {
                    try
                    {
                        var requestBytes = ReadAllBytes(pipe);
                        // A client may keep its connection open between calls, so the server can stop while it waits.
                        if (requestBytes.Length == 0 || _stopping)
                            break;

                        var responseJson = HandleRequestWatchingForDisconnect(pipe, requestBytes);
                        SendResponse(pipe, responseJson);
                    }
                    catch (Exception)
                    {
                        break; // Client disconnected, or the pipe broke: either way this connection is done
                    }
                }
            }
        }

        /// <summary>
        /// Writes a response, which is compact JSON, and a newline after it, in one write. A client
        /// reading in message mode gets one message and ignores the newline as whitespace. A client
        /// reading in byte mode, as one on macOS or Linux must, knows the response ended at the newline.
        /// </summary>
        private static void SendResponse(PipeStream pipe, string responseJson)
        {
            var responseBytes = Encoding.UTF8.GetBytes(responseJson + '\n');
            pipe.Write(responseBytes, 0, responseBytes.Length);
            pipe.Flush();
            pipe.WaitForPipeDrain();
        }

        /// <summary>
        /// Serves one request with a fresh cancellation, watching the pipe for the whole call so a client that gives
        /// up and disconnects abandons it. Without this the connection's thread stays parked in a long verb (a
        /// document load riding its LongWaitDlg) long after anyone wants the answer.
        /// </summary>
        private string HandleRequestWatchingForDisconnect(NamedPipeServerStream pipe, byte[] requestBytes)
        {
            using var cancellation = new CancellationTokenSource();
            // The watchdog runs on ANOTHER thread, so it is given the source directly rather than reading it below.
            var watchdog = new Thread(() => WatchForDisconnect(pipe, cancellation))
            {
                Name = @"JsonToolServerDisconnectWatchdog-" + _pipeName,
                IsBackground = true
            };
            watchdog.Start();
            try
            {
                // Publish it for this thread: the verbs read it (RequestCancellation) and hand it to every element
                // they build. Set and cleared inside the try/finally, so a verb that throws leaves nothing behind.
                _requestCancellation.Value = cancellation;
                return HandleRequest(requestBytes);
            }
            finally
            {
                _requestCancellation.Value = null;
                // Cancelling is ALSO how the watchdog is told the request is over -- on every path, not just a
                // disconnect. Nothing reads the token by now (the call has returned), so cancelling it costs nothing
                // and saves a second signal. Then WAIT for the watchdog before the source is disposed: it may be in
                // the middle of cancelling, and cancelling a disposed source throws, on a thread with no one to catch it.
                cancellation.Cancel();
                watchdog.Join();
            }
        }

        // Peeks the pipe until the client goes away (abandoning the request) or the request ends -- which the request
        // thread signals by cancelling the source, so this parks on the token itself and wakes the moment either
        // happens. Takes the source as an argument: it runs on its own thread, so it cannot read the request thread's
        // thread-local.
        private static void WatchForDisconnect(NamedPipeServerStream pipe, CancellationTokenSource cancellation)
        {
            while (!cancellation.Token.WaitHandle.WaitOne(DISCONNECT_POLL_MILLIS))
            {
                if (IsClientConnected(pipe))
                    continue;
                cancellation.Cancel();
                return;
            }
        }

        // Reliable "client still connected" check while a request is being served (no read in progress).
        // NamedPipeServerStream.IsConnected does not detect a disconnect without I/O, so peek the pipe --
        // PeekNamedPipe returns false once the client has closed its end.
        private static bool IsClientConnected(NamedPipeServerStream pipe)
        {
            try
            {
                if (!pipe.IsConnected)
                    return false;
                var handle = pipe.SafePipeHandle;
                if (handle.IsInvalid || handle.IsClosed)
                    return false;
                return Kernel32.PeekNamedPipe(handle.DangerousGetHandle(),
                    IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception)
            {
                return false; // A dead handle is a dead client
            }
        }

        public string HandleRequest(byte[] requestBytes)
        {
            int id = 0;
            try
            {
                string json = Encoding.UTF8.GetString(requestBytes);
                var request = JsonConvert.DeserializeObject<JsonRpcRequest>(json);
                if (request?.Method == null)
                {
                    return SerializeError(
                        new JsonRpcException(JsonToolConstants.ERROR_INVALID_REQUEST,
                            @"Invalid JSON-RPC request: missing method"),
                        id, JsonToolConstants.ERROR_INVALID_REQUEST);
                }
                id = request.Id;
                JToken[] args = request.Params ?? Array.Empty<JToken>();

                _currentLog.Value = request.Log ? new ToolLog() : null;

                try
                {
                    object result = Dispatch(request.Method, args);
                    return SerializeResult(result, id);
                }
                finally
                {
                    _currentLog.Value = null;
                }
            }
            catch (JsonReaderException ex)
            {
                return SerializeError(ex, id, JsonToolConstants.ERROR_PARSE);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                return SerializeError(ex.InnerException, id, GetErrorCode(ex.InnerException));
            }
            catch (Exception ex)
            {
                return SerializeError(ex, id, GetErrorCode(ex));
            }
        }

        /// <summary>
        /// Writes a diagnostic line to the request-scoped log, if logging is enabled.
        /// No-op when logging is not active -- safe to call unconditionally.
        /// </summary>
        protected void Log(string message)
        {
            _currentLog.Value?.Write(message);
        }

        private object Dispatch(string method, JToken[] args)
        {
            if (!_methods.TryGetValue(method, out var methodInfo))
            {
                throw new JsonRpcException(JsonToolConstants.ERROR_METHOD_NOT_FOUND,
                    LlmInstruction.SpaceSeparate(@"Unknown method:", method));
            }

            var parameters = methodInfo.GetParameters();
            int requiredCount = parameters.Count(p => !p.HasDefaultValue);
            if (args.Length < requiredCount)
            {
                throw new JsonRpcException(JsonToolConstants.ERROR_INVALID_PARAMS,
                    LlmInstruction.Format(@"{0} requires at least {1} argument(s)",
                        method, requiredCount.ToString()));
            }

            var invokeArgs = new object[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                if (i >= args.Length)
                    invokeArgs[i] = parameters[i].DefaultValue;
                else
                    invokeArgs[i] = ConvertArg(args[i], parameters[i].ParameterType);
            }

            return methodInfo.Invoke(this, invokeArgs);
        }

        private static object ConvertArg(JToken token, Type targetType)
        {
            if (token == null || token.Type == JTokenType.Null)
                return null;
            if (targetType == typeof(string))
                return token.Type == JTokenType.String ? token.Value<string>() : token.ToString();
            return token.ToObject(targetType, _snakeCaseSerializer);
        }

        private static readonly JsonSerializer _snakeCaseSerializer = JsonSerializer.Create(_snakeCaseSettings);

        // 0-arg methods

        public string GetDocumentPath()
        {
            return JsonUiService.GetDocumentPath().ToForwardSlashPath();
        }

        public string GetVersion()
        {
            return Install.Version;
        }

        public string GetSelectionText()
        {
            return JsonUiService.GetSelectionText();
        }

        public SelectionInfo GetSelection()
        {
            return JsonUiService.GetSelection();
        }

        public string GetReplicateName()
        {
            return JsonUiService.GetReplicateName();
        }

        public string[] GetReplicateNames()
        {
            var doc = Program.MainWindow.Document;
            var measuredResults = doc.Settings.MeasuredResults;
            if (measuredResults == null)
                return Array.Empty<string>();
            return measuredResults.Chromatograms.Select(c => c.Name).ToArray();
        }

        public string GetProcessId()
        {
            return Process.GetCurrentProcess().Id.ToString();
        }

        // --- Jobs ---

        public JobInfo[] GetRunningJobs()
        {
            return BackgroundJobs.Running.Select(job => new JobInfo
            {
                Id = job.JobId.ToString(),
                Description = job.Description,
                Message = job.Message,
                PercentComplete = job.PercentComplete,
                CancelRequested = BackgroundJobs.IsCancelRequested(job.JobId)
            }).ToArray();
        }

        public ActionResult CancelJob(string jobId)
        {
            if (!Guid.TryParse(jobId, out var id))
            {
                throw new ArgumentException(LlmInstruction.Format(
                    @"{0} is not a job id. Job ids come from get_running_jobs.", (jobId ?? string.Empty).SingleQuote()));
            }

            if (BackgroundJobs.Cancel(id))
                return new ActionResult { Completed = true };

            // Not an error: the job most likely finished between the caller listing it and cancelling it, which is
            // the outcome the caller wanted anyway.
            return new ActionResult
            {
                Completed = false,
                Message = LlmInstruction.Format(
                    @"No job {0} is running. It has most likely already finished.", jobId.SingleQuote())
            };
        }

        /// <summary>
        /// Runs <paramref name="work"/> as a job: its progress is reported to the main window for as long as it
        /// runs, which is both how the user sees it in the status bar and how <see cref="GetRunningJobs"/> and
        /// <see cref="CancelJob"/> find it. That matters when the caller has given up waiting: the request is
        /// abandoned, but the work goes on, and a later call can then ask what is still running and stop it.
        ///
        /// <para>The work is handed the job to report progress against (pass it as the status) and the token that
        /// <see cref="CancelJob"/> trips, which it must watch to be stoppable -- directly, and through a
        /// <see cref="JobProgressMonitor"/> for work that asks its progress monitor instead.</para>
        /// </summary>
        /// <param name="description">What the job is called in the status bar and the job list.</param>
        /// <param name="work">The work, handed the job's status and the token it must watch.</param>
        /// <param name="stopIfAbandoned">True for work whose only result is the response, such as reading report
        /// rows: once the caller has gone there is no one to receive it, so the work stops instead of going on.</param>
        internal static T RunJob<T>(string description, Func<JobProgressStatus, CancellationToken, T> work,
            bool stopIfAbandoned = false)
        {
            using var job = BackgroundJobs.Start(description);
            try
            {
                if (!stopIfAbandoned)
                {
                    return work(job.Status, job.CancellationToken);
                }
                using var cancellation =
                    CancellationTokenSource.CreateLinkedTokenSource(job.CancellationToken, RequestCancellation);
                return work(job.Status, cancellation.Token);
            }
            catch (Exception x) when (RequestCancellation.IsCancellationRequested && !(x is OperationCanceledException))
            {
                // The caller has gone, so the error response this becomes reaches no one. Reporting it on the job is
                // what shows the user that work they may have been waiting on failed (a full disk, a locked file).
                job.Failed(x);
                throw;
            }
        }

        /// <summary>
        /// Forwards a job's progress to Skyline's status bar (the main window) but answers for cancellation itself,
        /// which the main window knows nothing about: <see cref="SkylineWindow"/> reports canceled only when it is
        /// closing, so work that asks its monitor whether to stop -- the report exporter asks once per row -- would
        /// never see a <see cref="CancelJob"/>.
        /// </summary>
        private class JobProgressMonitor : IProgressMonitor
        {
            private readonly IProgressMonitor _progressMonitor;
            private readonly CancellationToken _cancellationToken;

            public JobProgressMonitor(IProgressMonitor progressMonitor, CancellationToken cancellationToken)
            {
                _progressMonitor = progressMonitor;
                _cancellationToken = cancellationToken;
            }

            public bool IsCanceled => _cancellationToken.IsCancellationRequested || _progressMonitor.IsCanceled;

            public UpdateProgressResponse UpdateProgress(IProgressStatus status)
            {
                // A final status would take the job out of the progress list while the operation still has work
                // left after it: the exporter reports Complete before the file is committed. The job's end is
                // reported once the whole operation is over, when RunJob disposes it (or by Failed).
                var response = status.IsFinal ? UpdateProgressResponse.normal : _progressMonitor.UpdateProgress(status);
                return _cancellationToken.IsCancellationRequested ? UpdateProgressResponse.cancel : response;
            }

            public bool HasUI => _progressMonitor.HasUI;
        }

        public string StartMcpConnection(string alwaysAtStartup = null)
        {
            WriteConnectionInfo();
            return GetMcpConnectionStatus(@"started", alwaysAtStartup);
        }

        /// <summary>
        /// Saves whether Skyline connects to AI at startup, when <paramref name="alwaysAtStartup"/> is
        /// "true" or "false", and returns the JSON the AI Connector reads.
        /// </summary>
        public static string GetMcpConnectionStatus(string status, string alwaysAtStartup)
        {
            if (bool.TryParse(alwaysAtStartup, out bool enable))
            {
                Settings.Default.EnableMcpAutoConnect = enable;
                Settings.Default.Save();
            }

            return new JObject
            {
                [nameof(JsonToolConstants.JSON.status)] = status,
                [nameof(JsonToolConstants.JSON.auto_connect)] = Settings.Default.EnableMcpAutoConnect,
                [nameof(JsonToolConstants.JSON.version)] = Install.ProgramNameAndVersion
            }.ToString(Newtonsoft.Json.Formatting.None);
        }

        public string[] GetSettingsListTypes()
        {
            return LlmNameMap.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        public DocumentStatus GetDocumentStatus()
        {
            var doc = Program.MainWindow?.Document;
            if (doc == null)
            {
                return null;
            }
            string docPath = JsonUiService.GetDocumentPath();

            string groupsLabel, moleculesLabel;
            if (doc.DocumentType == SrmDocument.DOCUMENT_TYPE.small_molecules)
            {
                groupsLabel = @"Lists";
                moleculesLabel = @"Molecules";
            }
            else
            {
                groupsLabel = @"Proteins/Lists";
                moleculesLabel = doc.DocumentType == SrmDocument.DOCUMENT_TYPE.mixed
                    ? @"Peptides/Molecules"
                    : @"Peptides";
            }

            return new DocumentStatus
            {
                DocumentPath = string.IsNullOrEmpty(docPath) ? null : docPath.ToForwardSlashPath(),
                DocumentType = doc.DocumentType.ToString(),
                Groups = doc.MoleculeGroupCount,
                GroupsLabel = groupsLabel,
                Molecules = doc.MoleculeCount,
                MoleculesLabel = moleculesLabel,
                Precursors = doc.MoleculeTransitionGroupCount,
                Transitions = doc.MoleculeTransitionCount,
                Replicates = doc.Settings.MeasuredResults?.Chromatograms.Count ?? 0,
                HasUnsavedChanges = Program.MainWindow.Dirty,
            };
        }

        // The form whose UI-mode control is live: the main window, or -- before it exists -- the start
        // page, which has its own UI-mode buttons. So get_ui_mode / set_ui_mode work while the start page
        // is showing, not only once the main window is open.
        private static FormEx ActiveModeUiForm => (FormEx) Program.MainWindow ?? Program.StartWindow;

        public string GetUiMode()
        {
            return DialogWatcher.CallFunction(IntPtr.Zero, ()=>ActiveModeUiForm?.ModeUI.ToString(), RequestCancellation);
        }

        public void SetUiMode(string mode)
        {
            if (!Enum.TryParse(mode, true, out SrmDocument.DOCUMENT_TYPE docType) ||
                docType == SrmDocument.DOCUMENT_TYPE.none)
            {
                throw new ArgumentException(LlmInstruction.Format(
                    @"Invalid UI mode '{0}'. Must be 'proteomic', 'small_molecules', or 'mixed'.", mode));
            }

            DialogWatcher.PerformAction(IntPtr.Zero, () =>
            {
                if (ActiveModeUiForm == null)
                {
                    throw new InvalidOperationException(new LlmInstruction(@"No window found"));
                }

                ActiveModeUiForm.SetUIMode(docType);
            }, RequestCancellation);
        }

        public UndoRedoEntry[] GetUndoRedo()
        {
            JsonUiService.RequireMainWindow();
            // Capture undo/redo descriptions on the UI thread to avoid concurrent
            // enumeration of the UndoManager stacks which are not thread-safe.
            List<string> undoDescriptions = null;
            List<string> redoDescriptions = null;
            EnsureCompleted(InvokeOnMainWindow(mainWindow =>
            {
                var undoMgr = mainWindow.SkylineWindow.GetUndoManager();
                undoDescriptions = undoMgr.UndoDescriptions.ToList();
                redoDescriptions = undoMgr.RedoDescriptions.ToList();
            }));

            var entries = new List<UndoRedoEntry>();

            // Undo entries: index -1 = most recent undoable change, -2 = next, etc.
            int undoIndex = -1;
            foreach (var desc in undoDescriptions)
                entries.Add(new UndoRedoEntry { Index = undoIndex--, Description = desc });

            // Redo entries: index +1 = most recent redoable change, +2 = next, etc.
            int redoIndex = 1;
            foreach (var desc in redoDescriptions)
                entries.Add(new UndoRedoEntry { Index = redoIndex++, Description = desc });

            return entries.ToArray();
        }

        public void SetUndoRedoPosition(int index)
        {
            InvokeOnMainWindow(mainWindow => mainWindow.SetUndoRedoPosition(index));
        }

        public TutorialListItem[] GetAvailableTutorials()
        {
            return JsonTutorialCatalog.GetCatalog();
        }

        public ReportDocTopicSummary[] GetReportDocTopics(string dataSource = null)
        {
            var topics = GetTopicList(dataSource);
            return topics.Select(t => new ReportDocTopicSummary
            {
                Name = t.DisplayName,
                ColumnCount = t.Columns.Count,
            }).ToArray();
        }

        // 1-arg methods

        public string GetSelectedElementLocator(string elementType)
        {
            return JsonUiService.GetSelectedElementLocator(elementType);
        }

        string IJsonToolService.RunCommand(string[] args) => RunCommandImpl(args, false);
        string IJsonToolService.RunCommandSilent(string[] args) => RunCommandImpl(args, true);

        public string RunCommand(params string[] args) => RunCommandImpl(args, false);
        public string RunCommandSilent(params string[] args) => RunCommandImpl(args, true);

        public string[] GetSettingsListNames(string listType, string groupName = null)
        {
            string propName = ResolveLlmListType(listType);
            if (propName == nameof(PersistedViews))
                return GetPersistedViewNames(groupName);

            var prop = typeof(Settings).GetProperty(propName);
            if (prop == null)
                throw new ArgumentException(LlmInstruction.SpaceSeparate(@"Unknown settings list type:", listType));
            var value = prop.GetValue(Settings.Default);
            if (value == null)
                throw new ArgumentException(LlmInstruction.SpaceSeparate(@"Settings list is null:", listType));
            var names = new List<string>();
            foreach (var item in (IEnumerable)value)
            {
                var keyContainer = item as IKeyContainer<string>;
                if (keyContainer != null)
                    names.Add(keyContainer.GetKey());
            }
            return names.ToArray();
        }

        public ReportDocTopicDetail GetReportDocTopic(string topicName, string dataSource = null)
        {
            var topics = GetTopicList(dataSource);
            var matchedTopic = FindMatchingTopic(topicName, topics);
            if (matchedTopic == null)
                return null;

            return new ReportDocTopicDetail
            {
                Name = matchedTopic.DisplayName,
                Columns = matchedTopic.Columns.Select(col => new ColumnDefinition
                {
                    Name = col.InvariantName,
                    Description = col.Description.FlattenToSingleLine(),
                    Type = col.TypeName,
                }).ToArray(),
            };
        }

        private IList<ColumnResolver.TopicInfo> GetTopicList(string scope)
        {
            var document = Program.MainWindow.Document;
            var dataSchema = SkylineDataSchema.MemoryDataSchema(document, DataSchemaLocalizer.INVARIANT, Program.MainWindow.ModeUI);
            var reader = new ReportDefinitionReader(dataSchema);
            return reader.GetTopics(scope);
        }

        private static ColumnResolver.TopicInfo FindMatchingTopic(string topicName,
            IList<ColumnResolver.TopicInfo> topics)
        {
            string normalized = topicName.Replace(@" ", string.Empty);
            // Pass 1: exact match (ignoring spaces)
            foreach (var topic in topics)
            {
                if (string.Equals(topic.DisplayName.Replace(@" ", string.Empty),
                        normalized, StringComparison.OrdinalIgnoreCase))
                    return topic;
            }
            // Pass 2: partial match (e.g., "Peptide" matches "PeptideResult")
            foreach (var topic in topics)
            {
                string dn = topic.DisplayName.Replace(@" ", string.Empty);
                if (dn.IndexOf(normalized, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    normalized.IndexOf(dn, StringComparison.OrdinalIgnoreCase) >= 0)
                    return topic;
            }
            return null;
        }

        public LocationEntry[] GetLocations(string level, string rootLocator = null)
        {
            var document = Program.MainWindow.Document;
            var elementRefs = new ElementRefs(document);

            // Parse level to target depth in the tree
            int targetDepth;
            switch (level.ToLowerInvariant())
            {
                case @"list":
                case JsonToolConstants.LEVEL_GROUP:
                    targetDepth = 1;
                    break;
                case JsonToolConstants.LEVEL_MOLECULE:
                    targetDepth = 2;
                    break;
                case JsonToolConstants.LEVEL_PRECURSOR:
                    targetDepth = 3;
                    break;
                case JsonToolConstants.LEVEL_TRANSITION:
                    targetDepth = 4;
                    break;
                default:
                    throw new ArgumentException(LlmInstruction.Format(
                        @"Invalid level '{0}'. Use: group, molecule, precursor, transition.", level));
            }

            // Resolve the root element
            IdentityPath rootPath;
            int rootDepth;
            if (string.IsNullOrEmpty(rootLocator))
            {
                rootPath = IdentityPath.ROOT;
                rootDepth = 0;
            }
            else
            {
                var elementRef = ElementRefs.FromObjectReference(ElementLocator.Parse(rootLocator));
                if (!(elementRef is NodeRef nodeRef))
                {
                    throw new ArgumentException(new LlmInstruction(
                        @"The rootLocator must refer to a document node."));
                }
                rootPath = nodeRef.ToIdentityPath(document);
                if (rootPath == null)
                {
                    throw new ArgumentException(LlmInstruction.Format(
                        @"Element not found: {0}", rootLocator));
                }
                rootDepth = rootPath.Length;
            }

            if (targetDepth <= rootDepth)
            {
                throw new ArgumentException(LlmInstruction.Format(
                    @"Level '{0}' must be deeper than the root element.", level));
            }

            var results = new List<LocationEntry>();
            EnumerateAtDepth(document, elementRefs,
                (DocNodeParent)document.FindNode(rootPath),
                rootPath, rootDepth, targetDepth, results);
            return results.ToArray();
        }

        private static void EnumerateAtDepth(SrmDocument document, ElementRefs elementRefs,
            DocNodeParent currentNode, IdentityPath currentPath,
            int currentDepth, int targetDepth, List<LocationEntry> results)
        {
            if (currentNode == null)
                return;

            if (currentDepth + 1 == targetDepth)
            {
                // Children of currentNode are at the target depth
                foreach (var child in currentNode.Children)
                {
                    var childPath = new IdentityPath(currentPath, child.Id);
                    var nodeRef = elementRefs.GetNodeRef(childPath);
                    if (nodeRef == null)
                        continue;
                    results.Add(new LocationEntry
                    {
                        Name = nodeRef.Name,
                        Locator = nodeRef.ToString(),
                    });
                }
            }
            else
            {
                // Recurse through children to reach target depth
                foreach (var child in currentNode.Children)
                {
                    if (!(child is DocNodeParent childParent))
                        continue;
                    var childPath = new IdentityPath(currentPath, child.Id);
                    EnumerateAtDepth(document, elementRefs, childParent,
                        childPath, currentDepth + 1, targetDepth, results);
                }
            }
        }

        public void AddReportFromDefinition(ReportDefinition definition)
        {
            var document = Program.MainWindow.Document;
            var dataSchema = SkylineDataSchema.MemoryDataSchema(document, DataSchemaLocalizer.INVARIANT, Program.MainWindow.ModeUI);
            var viewSpecLayout = ResolveReportDefinition(definition, dataSchema);
            var viewSpec = viewSpecLayout.ViewSpec;

            if (string.IsNullOrEmpty(viewSpec.Name) || viewSpec.Name == JsonToolConstants.DEFAULT_REPORT_NAME)
            {
                throw new ArgumentException(new LlmInstruction(
                    @"The 'name' field is required when adding a report."));
            }

            var groupId = PersistedViews.MainGroup.Id;
            var viewSpecList = Settings.Default.PersistedViews.GetViewSpecList(groupId);
            viewSpecList = viewSpecList.ReplaceView(viewSpec.Name, viewSpecLayout);
            Settings.Default.PersistedViews.SetViewSpecList(groupId, viewSpecList);
            Log(string.Format(@"Saved report '{0}' to {1}", viewSpec.Name, groupId));
        }

        public void ReorderElements(string[] elementLocators)
        {
            InvokeOnMainWindow(mainWindow =>
            {
                var orderedElements = elementLocators.Select(locator =>
                    ElementRefs.FromObjectReference(ElementLocator.Parse(locator))).ToList();
                lock (mainWindow.SkylineWindow.GetDocumentChangeLock())
                {
                    var originalDocument = mainWindow.SkylineWindow.Document;
                    var reorderer = new ElementReorderer(CancellationToken.None, originalDocument);
                    var newDocument = reorderer.SetNewOrder(orderedElements);
                    if (!ReferenceEquals(newDocument, originalDocument))
                    {
                        mainWindow.SkylineWindow.ModifyDocument(
                            ToolsUIResources.ToolService_ReorderElements_Elements_reordered_by_external_tool,
                            doc =>
                            {
                                if (!ReferenceEquals(doc, originalDocument))
                                {
                                    throw new InvalidOperationException(Resources
                                        .SkylineDataSchema_VerifyDocumentCurrent_The_document_was_modified_in_the_middle_of_the_operation_);
                                }
                                return newDocument;
                            },
                            pair => AuditLogEntry.CreateSingleMessageEntry(
                                new MessageInfo(MessageType.reordered_elements, newDocument.DocumentType)));
                    }
                }
            });
        }

        public void InsertSmallMoleculeTransitionList(string textCSV)
        {
            InvokeOnMainWindow(mainWindow =>
            {
                mainWindow.SkylineWindow.InsertSmallMoleculeTransitionList(textCSV,
                    @"Insert small molecule transition list");
            });
        }

        /// <summary>
        /// Imports FASTA text. Reports the empty-protein prompt (raised when <paramref name="keepEmptyProteins"/>
        /// is null) rather than blocking on it: the import runs under a LongWaitDlg, which the wait rides through,
        /// and any dialog left for the user comes back in the <see cref="ActionResult"/> for the caller to drive.
        /// </summary>
        public ActionResult ImportFasta(string textFasta, string keepEmptyProteins = null)
        {
            bool? keepEmpty = keepEmptyProteins == null ? null : bool.Parse(keepEmptyProteins);
            return InvokeOnMainWindow(mainWindow =>
                mainWindow.SkylineWindow.ImportFasta(new StringReader(textFasta),
                    Helpers.CountLinesInString(textFasta), false,
                    @"Import FASTA from MCP",
                    new SkylineWindow.ImportFastaInfo(false, textFasta),
                    keepEmpty));
        }

        /// <summary>
        /// Imports annotation/property values. Like <see cref="ImportFasta"/>, runs its work under a LongWaitDlg
        /// and reports any dialog it leaves open instead of blocking the connection on it.
        /// </summary>
        public ActionResult ImportProperties(string csvText)
        {
            return InvokeOnMainWindow(mainWindow =>
                mainWindow.SkylineWindow.ImportAnnotations(new StringReader(csvText),
                    new MessageInfo(MessageType.imported_annotations,
                        mainWindow.SkylineWindow.Document.DocumentType,
                        @"Import properties from MCP")));
        }

        private StandaloneWindow ResolveForm(string formId)
        {
            return JsonUiService.ResolveForm(formId, _requestCancellation.Value?.Token ?? CancellationToken.None);
        }

        private ActionResult InvokeOnMainWindow(Action<SkylineStandaloneForm> action)
        {
            return JsonUiService.InvokeOnMainWindow(action, RequestCancellation);
        }

        private T CallOnMainWindow<T>(Func<SkylineStandaloneForm, T> function)
        {
            T result = default;
            EnsureCompleted(InvokeOnMainWindow(mainWindow=>result = function(mainWindow)));
            return result;
        }

        private static void EnsureCompleted(ActionResult actionResult)
        {
            DialogWatcher.EnsureCompleted(actionResult);
        }

        private ActionResult InvokeOnForm<TForm>(string formId, Action<TForm> action)
        {
            return JsonUiService.InvokeOnForm(formId, standaloneWindow =>
            {
                if (!(standaloneWindow is TForm form))
                {
                    throw new ArgumentException(new LlmInstruction(
                        $@"{formId} is a {standaloneWindow.GetType().Name} but needs to be a {typeof(TForm).Name}"));
                }

                action(form);
            }, RequestCancellation);
        }

        private TResult CallOnForm<TForm, TResult>(string formId, Func<TForm, TResult> func)
        {
            TResult result = default;
            EnsureCompleted(InvokeOnForm<TForm>(formId, form=>result = func(form)));
            return result;
        }

        public void SetSelectedElement(string elementLocatorString, string additionalLocators = null)
        {
            JsonUiService.SetSelection(elementLocatorString, additionalLocators);
        }

        public void SetReplicate(string replicateName)
        {
            JsonUiService.SetReplicate(replicateName);
        }

        public int ModalNestingCount()
        {
            return DialogWatcher.ModalNestingCount;
        }

        public FormInfo[] GetOpenForms()
        {
            return JsonUiService.GetOpenForms(RequestCancellation);
        }

        public ControlInfo[] GetControls(string formId)
        {
            return ResolveForm(formId).GetControls();
        }

        /// <summary>
        /// The most general way to interact with a control, menu item, or list item (see
        /// <see cref="IJsonToolService"/>): resolve the element the <paramref name="path"/> refers to, then perform
        /// <paramref name="action"/> on it. The action determines the value and return types: "get_actions" ->
        /// ActionInfo[] (name + description + the value it takes); "get_children" -> ControlInfo[] (each Path already
        /// parented onto this element, so it can be used as-is); "click" -> null; "set_value" -> null; "get_value" ->
        /// the value (null, bool, double, or string).
        /// </summary>
        public object PerformAction(UiElementPath path, string action, object value)
        {
            if (path == null)
                throw new ArgumentException(new LlmInstruction(@"A path is required."));
            var uiAction = UiActions.ByName(action) ?? throw new ArgumentException(LlmInstruction.Format(
                @"Unsupported action '{0}'. Use get_actions to list the actions a control supports.", action));
            // The path's root names a form; resolve it (managed or native) and let it perform the action in its own
            // thread context (a managed form on the UI thread inside the dialog-watch; a native dialog on this calling
            // thread). get_actions/get_children are ordinary reads -- the action's Invoke returns the element's
            // SupportedActions / GetChildren(), whose child paths are parented onto the resolved element (its Path was
            // recorded in ResolvePath) so the caller can use them directly.
            return ResolveForm(path.GetRoot().Text).PerformAction(path, uiAction, value);
        }

        public ActionResult ClickMainMenuItem(string menuPath)
        {
            return InvokeOnMainWindow(mainWindow => mainWindow.MainMenuStrip.ClickMenuItemNow(menuPath));
        }

        public ActionResult ClickFormButton(string formId, string button)
        {
            return ResolveForm(formId).ClickButton(button);
        }

        public ActionResult ClickControlMenuItem(string formId, string control, string menuPath)
        {
            return InvokeOnForm<StandaloneForm>(formId, form =>
            {
                // Which menu is meant follows from what "control" names, and MainToolStrip is exactly that dispatch:
                // the form itself gives its menu bar (else its first toolbar, else its right-click menu), a toolstrip
                // gives itself, and any other control gives its right-click menu -- the only menu it has. Look the
                // control up by GetChildren, not Click: what OWNS a menu (a grid, a tree, a graph) need not itself
                // be clickable.
                var element = string.IsNullOrEmpty(control)
                    ? form
                    : form.FindElement(control, UiActions.GetChildren);
                var menuStrip = element.MainToolStrip;
                if (menuStrip == null)
                {
                    throw new ArgumentException(LlmInstruction.Format(
                        @"'{0}' has no menu to click an item on.", element.Label ?? element.ElementType.Name));
                }
                menuStrip.ClickMenuItemNow(menuPath);
            });
        }

        public ActionResult SetFormValue(string formId, string controlId, string value)
        {
            return ResolveForm(formId).SetValue(controlId, value);
        }

        public string GetFormValue(string formId, string controlId)
        {
            return ResolveForm(formId).GetFormValue(controlId);
        }

        public string[] GetOptions(string formId, string controlId)
        {
            return ResolveForm(formId).GetOptions(controlId);
        }

        public ActionResult SetGridText(string formId, string controlId, string text)
        {
            // Inside InvokeOnForm this already runs ON the grid's UI thread, so it goes straight to InvokeNow --
            // which gates the grid on the way through.
            return InvokeOnForm<StandaloneForm>(formId, form =>
                UiActions.SetGridText.InvokeNow(form.FindGrid(controlId), text ?? string.Empty));
        }

        public ActionResult SetCurrentCellAddress(string formId, string controlId, int column, int row)
        {
            return InvokeOnForm<StandaloneForm>(formId, form =>
                UiActions.SetCurrentCellAddress.InvokeNow(form.FindGrid(controlId), new[] { column, row }));
        }

        public string GetGridText(string formId, string gridId)
        {
            return CallOnForm(formId, (StandaloneForm form) => form.FindGrid(gridId).GetGridText());
        }


        public ActionResult DismissWithAcceptButton(string formId)
        {
            return ResolveForm(formId).DismissWithAcceptButton();
        }

        public ActionResult DismissWithButton(string formId, string button)
        {
            return ResolveForm(formId).DismissWithButton(button);
        }

        public ActionResult DismissWithCancelButton(string formId)
        {
            return ResolveForm(formId).DismissWithCancelButton();
        }

        public WindowSize ResizeWindow(string formId, int width, int height)
        {
            return ResolveForm(formId).ResizeWindow(width, height);
        }

        // The graph verbs all resolve the formId to its form and act on that form's single graph (its
        // GraphElement), on the form's UI thread. There is no separate graph id - a graph form is assumed to
        // have exactly one graph - so the parameter is the same formId GetOpenForms reports.

        public string GetGraphData(string formId, string filePath = null)
        {
            WaitForGraph(formId);
            return CallOnForm<StandaloneForm, string>(formId, form => form.FindGraph().GetData(filePath));
        }

        public string GetGraphImage(string formId, string filePath = null)
        {
            WaitForGraph(formId);
            return CallOnForm<StandaloneForm, string>(formId, form => form.FindGraph().GetImage(filePath));
        }

        public ImageBytesMetadata GetGraphImageBytes(string formId)
        {
            WaitForGraph(formId);
            return CallOnForm<StandaloneForm, ImageBytesMetadata>(formId, form => form.FindGraph().GetImageBytes());
        }

        // A graph redraws a moment after the selection or the view changes -- on a timer, and then with its data
        // calculated in the background -- so a graph read at once can still show what was there before (e.g. the
        // previous peptide's peak areas across 40 replicates). Waits for the graph being read, and only for that one.
        private void WaitForGraph(string formId)
        {
            var form = (ResolveForm(formId) as StandaloneForm)?.Form as DockableFormEx;
            if (form == null)
                return;
            var mainWindow = JsonUiService.RequireMainWindow();
            EnsureCompleted(DialogWatcher.PerformActionUntil(mainWindow, null,
                () => !mainWindow.IsUpdatePending(form), RequestCancellation));
        }

        // The geometry verbs go through the graph's UiActions, so what each one MEANS lives in one place and is
        // the same reached through a named verb or through perform_action. They resolve the graph with FindGraph
        // rather than the action machinery's "the form's single element that supports this": a graph on a
        // background dock tab reports its controls not-visible and so is absent from the control walk, and these
        // verbs have always worked on a graph whichever tab it is on.
        public Rectangle GetGraphZoom(string formId)
        {
            return CallOnForm<StandaloneForm, Rectangle>(formId, form =>
                UiActions.GetGraphZoom.CallNow(form.FindGraph()));
        }

        public Rectangle ZoomGraphTo(string formId, Rectangle bounds)
        {
            return CallOnForm<StandaloneForm, Rectangle>(formId, form =>
                (Rectangle) UiActions.ZoomGraphTo.InvokeNow(form.FindGraph(), bounds));
        }

        public ActionResult ClickGraph(string formId, Rectangle bounds)
        {
            return InvokeOnForm<StandaloneForm>(formId, form =>
                UiActions.ClickGraph.InvokeNow(form.FindGraph(), bounds));
        }

        public ActionResult ShowFullScan(double retentionTime, string replicateName = null, string transitionLocator = null)
        {
            JsonUiService.PrepareFullScan(replicateName, transitionLocator);
            var mainWindow = JsonUiService.RequireMainWindow();
            var result = DialogWatcher.PerformActionUntil(mainWindow, null,
                () => !IsChromatogramUpdatePending(mainWindow), RequestCancellation);
            if (!result.Completed)
                return result;
            // The spectrum loads in the background (seconds for ion mobility data), and only then does the
            // chromatogram draw the selection circle, so a graph read at once shows "Loading..." and no circle
            result = DialogWatcher.PerformActionUntil(mainWindow,
                () => JsonUiService.ShowFullScan(mainWindow, retentionTime, transitionLocator),
                () => mainWindow.GraphFullScan?.IsLoaded != false && !IsChromatogramUpdatePending(mainWindow),
                RequestCancellation);
            if (!result.Completed)
                return result;
            result.Message = JsonUiService.InvokeOnUiThread(() =>
                JsonUiService.DescribeFullScan(mainWindow, retentionTime));
            return result;
        }

        // Whether the active replicate's chromatogram, the one a full scan is clicked on, is still to be redrawn
        private static bool IsChromatogramUpdatePending(SkylineWindow mainWindow)
        {
            var graphChrom = mainWindow.GetGraphChrom(mainWindow.SelectedGraphChromName);
            return graphChrom != null && mainWindow.IsUpdatePending(graphChrom);
        }

        // Both find the control the way set_value does (by the label/type GetControls reports). InvokeNow gates
        // it - a missing, blocked or disabled control throws - before anything is sent, and runs the gesture
        // on the form's UI thread.
        public ActionResult SendText(string formId, string controlId, string text)
        {
            return InvokeOnForm<StandaloneForm>(formId, form =>
                UiActions.SendText.InvokeNow(form.FindElement(controlId, UiActions.SendText), text));
        }

        // A blank control presses the key where the keyboard would with the window active -- on its focused
        // control, or the form -- since every control takes a key, so "the one control that supports the
        // action" would never be a single answer.
        public ActionResult SendKeyStroke(string formId, string controlId, string keyStroke)
        {
            return InvokeOnForm<StandaloneForm>(formId, form =>
                UiActions.SendKeyStroke.InvokeNow(string.IsNullOrEmpty(controlId)
                    ? form : form.FindElement(controlId, UiActions.SendKeyStroke), keyStroke));
        }

        public string GetFormImage(string formId, string filePath = null)
        {
            WaitForGraph(formId);
            return JsonUiService.GetFormImage(formId, filePath, RequestCancellation);
        }

        public ImageBytesMetadata GetFormImageBytes(string formId)
        {
            WaitForGraph(formId);
            return JsonUiService.GetFormImageBytes(formId, RequestCancellation);
        }

        // Multi-arg methods

        public ReportMetadata ExportReport(string reportName, string filePath, string culture)
        {
            return ExportNamedReport(reportName, filePath, ParseCulture(culture));
        }

        public ReportMetadata ExportReportFromDefinition(ReportDefinition definition, string filePath, string culture)
        {
            return ExportJsonDefinitionReport(definition, filePath, ParseCulture(culture));
        }

        public ReportRowsResult GetReportRows(string reportName, int offset, int count,
            string[] columns, ReportFilter[] filter, bool includeMaxLength, string culture)
        {
            ValidateWindow(offset, count);
            return RunJob(string.Format(ToolsUIResources.JsonToolServer_ExportReport_Exporting_report___0__, reportName),
                (job, cancellationToken) =>
            {
                var localizer = ParseCulture(culture);
                var document = Program.MainWindow.Document;
                var dataSchema = SkylineDataSchema.MemoryDataSchema(document, localizer, Program.MainWindow.ModeUI);
                var rowFactories = RowFactories.GetRowFactories(cancellationToken, dataSchema);

                var viewName = FindReportViewName(reportName);
                var viewSpecList = Settings.Default.PersistedViews.GetViewSpecList(viewName.GroupId);
                var viewSpec = viewSpecList.GetView(viewName.Name);
                var layout = viewSpecList.GetViewLayouts(viewName.Name).DefaultLayout;

                if (filter != null && filter.Length > 0)
                    viewSpec = ApplyFilterToNamedReport(viewSpec, filter, dataSchema);

                return MaterializeReportRows(viewSpec, layout, rowFactories, dataSchema,
                    offset, count, includeMaxLength, columns, reportName, localizer, job, cancellationToken);
            }, stopIfAbandoned: true);
        }

        public ReportRowsResult GetReportFromDefinitionRows(ReportDefinition definition,
            int offset, int count, bool includeMaxLength, string culture)
        {
            ValidateWindow(offset, count);
            return RunJob(string.Format(ToolsUIResources.JsonToolServer_ExportReport_Exporting_report___0__,
                definition.Name ?? JsonToolConstants.DEFAULT_REPORT_NAME), (job, cancellationToken) =>
            {
                var localizer = ParseCulture(culture);
                var document = Program.MainWindow.Document;
                var dataSchema = SkylineDataSchema.MemoryDataSchema(document, localizer, Program.MainWindow.ModeUI);
                var rowFactories = RowFactories.GetRowFactories(cancellationToken, dataSchema);

                var viewSpecLayout = ResolveReportDefinition(definition, dataSchema);
                var viewSpec = viewSpecLayout.ViewSpec;
                var layout = GetReportLayout(definition, viewSpecLayout);

                string reportName = viewSpec.Name ?? JsonToolConstants.DEFAULT_REPORT_NAME;
                return MaterializeReportRows(viewSpec, layout, rowFactories, dataSchema,
                    offset, count, includeMaxLength, null, reportName, localizer, job, cancellationToken);
            }, stopIfAbandoned: true);
        }

        public string GetSettingsListItem(string listType, string itemName)
        {
            string propName = ResolveLlmListType(listType);
            if (propName == nameof(PersistedViews))
                return GetPersistedViewItem(itemName);

            var prop = typeof(Settings).GetProperty(propName);
            if (prop == null)
                throw new ArgumentException(LlmInstruction.SpaceSeparate(@"Unknown settings list type:", listType));
            var value = prop.GetValue(Settings.Default);
            if (value == null)
                throw new ArgumentException(LlmInstruction.SpaceSeparate(@"Settings list is null:", listType));
            foreach (var item in (IEnumerable)value)
            {
                var keyContainer = item as IKeyContainer<string>;
                if (keyContainer == null || keyContainer.GetKey() != itemName)
                    continue;
                return SerializeSettingsItem(item);
            }
            throw new ArgumentException(LlmInstruction.SpaceSeparate(@"Item not found:", itemName));
        }

        public void AddSettingsListItem(string listType, string itemXml, bool overwrite = false)
        {
            string propName = ResolveLlmListType(listType);
            if (propName == nameof(PersistedViews))
            {
                throw new ArgumentException(LlmInstruction.SpaceSeparate(
                    @"Use skyline_add_report to add reports, not AddSettingsListItem."));
            }

            var prop = typeof(Settings).GetProperty(propName);
            if (prop == null)
                throw new ArgumentException(LlmInstruction.SpaceSeparate(@"Unknown settings list type:", listType));
            var value = prop.GetValue(Settings.Default);
            if (value == null)
                throw new ArgumentException(LlmInstruction.SpaceSeparate(@"Settings list is null:", listType));

            Type itemType = GetSettingsListItemType(prop.PropertyType);
            if (itemType == null)
                throw new ArgumentException(LlmInstruction.SpaceSeparate(@"Cannot determine item type for:", listType));

            object item = DeserializeSettingsItem(itemType, itemXml);

            var keyContainer = (IKeyContainer<string>)item;
            string itemName = keyContainer.GetKey();

            bool exists = false;
            foreach (var existing in (IEnumerable)value)
            {
                if (existing is IKeyContainer<string> kc && kc.GetKey() == itemName)
                {
                    exists = true;
                    break;
                }
            }

            if (exists && !overwrite)
            {
                throw new ArgumentException(LlmInstruction.Format(
                    @"Item {0} already exists in {1}. Set overwrite to true to replace it.",
                    itemName.SingleQuote(), listType));
            }

            // Adding replaces any item with the same key
            var changeAdd = typeof(JsonToolServer).GetMethod(nameof(ChangeAdd), BindingFlags.NonPublic | BindingFlags.Static);
            // ReSharper disable once PossibleNullReferenceException
            prop.SetValue(Settings.Default, changeAdd.MakeGenericMethod(itemType).Invoke(null, new[] { value, item }));
        }

        private static SettingsListBase<TItem> ChangeAdd<TItem>(SettingsListBase<TItem> list, TItem item)
            where TItem : IKeyContainer<string>, IXmlSerializable
        {
            return list.ChangeItemsWith(items => items.Add(item));
        }

        public string[] GetSettingsListSelectedItems(string listType)
        {
            var selector = ResolveDocumentSelector(listType);
            var settings = Program.MainWindow.Document.Settings;
            return selector.GetSelectedItems(settings);
        }

        /// <summary>
        /// Selects items in a settings list. Like <see cref="ImportFasta"/>, reports any dialog the change
        /// raises instead of blocking the connection on it.
        /// </summary>
        public ActionResult SelectSettingsListItems(string listType, string[] itemNames)
        {
            var selector = ResolveDocumentSelector(listType);

            if (selector.SingleSelect && itemNames.Length != 1)
            {
                throw new ArgumentException(LlmInstruction.Format(
                    @"{0} requires exactly one item.", listType));
            }

            return InvokeOnMainWindow(mainWindow =>
            {
                try
                {
                    mainWindow.SkylineWindow.ModifyDocument(
                        LlmInstruction.Format(@"Select {0} items", listType),
                        doc => doc.ChangeSettings(selector.SetSelectedItems(doc.Settings, itemNames)),
                        docPair => AuditLogEntry.CreateSimpleEntry(
                            MessageType.ran_command_line,
                            docPair.NewDocumentType,
                            string.Join(@", ", itemNames)));
                }
                catch (SettingsListItemNotFoundException ex)
                {
                    throw new ArgumentException(LlmInstruction.Format(
                        @"Item {0} not found in {1}. Use skyline_add_settings_list_item to add it first.",
                        ex.ItemKey.SingleQuote(), listType));
                }
            });
        }

        private ISettingsListDocumentSelection ResolveDocumentSelector(string listType)
        {
            string propName = ResolveLlmListType(listType);
            var prop = typeof(Settings).GetProperty(propName);
            if (prop == null)
                throw new ArgumentException(LlmInstruction.SpaceSeparate(@"Unknown settings list type:", listType));
            var value = prop.GetValue(Settings.Default);
            if (value is ISettingsListDocumentSelection selector)
                return selector;
            throw new ArgumentException(LlmInstruction.SpaceSeparate(
                @"Selection is not supported for settings list:", listType + @".",
                @"Use skyline_get_document_settings to see the current document configuration."));
        }

        public TutorialMetadata GetTutorial(string name, string language = @"en", string filePath = null)
        {
            return JsonTutorialCatalog.FetchTutorial(name, language, filePath);
        }

        public TutorialImageMetadata GetTutorialImage(string name, string imageFilename, string language = @"en", string filePath = null)
        {
            return JsonTutorialCatalog.FetchTutorialImage(name, imageFilename, language, filePath);
        }

        public ImageBytesMetadata GetTutorialImageBytes(string name, string imageFilename, string language = @"en")
        {
            return JsonTutorialCatalog.FetchTutorialImageBytes(name, imageFilename, language);
        }

        public string GetDocumentSettings(string filePath)
        {
            return SerializeSettingsToFile(
                Program.MainWindow.Document.Settings.ChangeMeasuredResults(null), filePath);
        }

        public string GetDefaultSettings(string filePath)
        {
            return SerializeSettingsToFile(SrmSettingsList.GetDefault(), filePath);
        }

        private ReportMetadata ExportNamedReport(string reportName, string filePath, DataSchemaLocalizer localizer)
        {
            Log(string.Format(@"Exporting named report '{0}'", reportName));
            return RunJob(string.Format(ToolsUIResources.JsonToolServer_ExportReport_Exporting_report___0__, reportName),
                (job, cancellationToken) =>
            {
                var document = Program.MainWindow.Document;
                var dataSchema = SkylineDataSchema.MemoryDataSchema(document, localizer, Program.MainWindow.ModeUI);
                var rowFactories = RowFactories.GetRowFactories(cancellationToken, dataSchema);

                var viewName = FindReportViewName(reportName);
                string ext = Path.GetExtension(filePath);
                var exporter = ReportExporters.ForFilenameExtension(localizer, ext, TextUtil.EXT_CSV);

                DirectoryEx.CreateForFilePath(filePath);

                using (var saver = new FileSaver(filePath, true))
                {
                    if (!saver.CanSave())
                        throw new IOException(LlmInstruction.SpaceSeparate(@"Cannot write to", filePath));
                    // The JOB is the status the export reports against, which is what makes its progress the job's
                    // progress -- the same entry in the status bar, and the percentage GetRunningJobs reports.
                    IProgressStatus status = job;
                    rowFactories.ExportReport(saver.Stream, viewName, exporter,
                        new JobProgressMonitor(Program.MainWindow, cancellationToken), ref status);
                    // A cancelled export just stops mid-file (its row enumerator ends early), so nothing may be
                    // committed: throwing leaves the FileSaver to discard the partial file it wrote.
                    cancellationToken.ThrowIfCancellationRequested();
                    saver.Commit();
                }

                return BuildReportMetadata(filePath, reportName, cancellationToken);
            });
        }

        private ReportMetadata ExportJsonDefinitionReport(ReportDefinition definition, string filePath, DataSchemaLocalizer localizer)
        {
            return RunJob(string.Format(ToolsUIResources.JsonToolServer_ExportReport_Exporting_report___0__,
                definition.Name ?? JsonToolConstants.DEFAULT_REPORT_NAME),
                (job, cancellationToken) =>
                    ExportJsonDefinitionReport(definition, filePath, localizer, job, cancellationToken));
        }

        private ReportMetadata ExportJsonDefinitionReport(ReportDefinition definition, string filePath,
            DataSchemaLocalizer localizer, JobProgressStatus job, CancellationToken cancellationToken)
        {
            var document = Program.MainWindow.Document;
            var dataSchema = SkylineDataSchema.MemoryDataSchema(document, localizer, Program.MainWindow.ModeUI);

            var viewSpecLayout = ResolveReportDefinition(definition, dataSchema);
            var viewSpec = viewSpecLayout.ViewSpec;
            var layout = GetReportLayout(definition, viewSpecLayout);

            var rowFactories = RowFactories.GetRowFactories(cancellationToken, dataSchema);

            string ext = Path.GetExtension(filePath);
            var exporter = ReportExporters.ForFilenameExtension(localizer, ext, TextUtil.EXT_CSV);

            DirectoryEx.CreateForFilePath(filePath);

            using (var saver = new FileSaver(filePath, true))
            {
                if (!saver.CanSave())
                    throw new IOException(LlmInstruction.SpaceSeparate(@"Cannot write to", filePath));
                // Reported against the job, and cancelled with it - see ExportNamedReport.
                IProgressStatus status = job;
                rowFactories.ExportReport(saver.Stream, viewSpec, layout, exporter,
                    new JobProgressMonitor(Program.MainWindow, cancellationToken), ref status);
                cancellationToken.ThrowIfCancellationRequested();
                saver.Commit();
            }

            Log(string.Format(@"Exported report to {0}", filePath));
            string reportName = viewSpec.Name ?? JsonToolConstants.DEFAULT_REPORT_NAME;
            return BuildReportMetadata(filePath, reportName, cancellationToken);
        }

        private static DataSchemaLocalizer ParseCulture(string culture)
        {
            if (string.Equals(culture, JsonToolConstants.CULTURE_LOCALIZED, StringComparison.OrdinalIgnoreCase))
                return SkylineDataSchema.GetLocalizedSchemaLocalizer();
            return DataSchemaLocalizer.INVARIANT;
        }

        /// <summary>
        /// Returns the report and its layouts. Only a report read from ReportXml has layouts.
        /// </summary>
        private ViewSpecLayout ResolveReportDefinition(ReportDefinition definition, SkylineDataSchema dataSchema)
        {
            if (!string.IsNullOrEmpty(definition.ReportXml))
            {
                var viewSpecLayout = ReadReportXml(definition.ReportXml);
                return string.IsNullOrEmpty(definition.Name) ? viewSpecLayout : viewSpecLayout.ChangeName(definition.Name);
            }
            string reportName = definition.Name ?? JsonToolConstants.DEFAULT_REPORT_NAME;
            Log(string.Format(@"Resolving report '{0}' with {1} columns: {2}",
                reportName, definition.Select?.Length ?? 0,
                definition.Select != null ? string.Join(@", ", definition.Select) : string.Empty));

            var reader = new ReportDefinitionReader(dataSchema);
            var viewSpec = reader.CreateViewSpec(definition, definition.DataSource);
            Log(string.Format(@"Resolved via {0} row source", viewSpec.RowSource));
            return new ViewSpecLayout(viewSpec, ViewLayoutList.EMPTY);
        }

        /// <summary>
        /// Returns the layout to show the report with: the default layout of a report read from ReportXml,
        /// so that it is exported as Skyline would export the same .skyr, otherwise the sorts in the definition.
        /// A definition with totals and no sorts is sorted by its first GroupBy column, which is the order
        /// such reports have always been returned in.
        /// </summary>
        private static ViewLayout GetReportLayout(ReportDefinition definition, ViewSpecLayout viewSpecLayout)
        {
            if (!string.IsNullOrEmpty(definition.ReportXml))
            {
                return viewSpecLayout.DefaultViewLayout;
            }

            var sortSpecs = ParseSortSpecs(definition);
            var viewSpec = viewSpecLayout.ViewSpec;
            if (sortSpecs == null && viewSpec.HasTotals)
            {
                var groupByCol = viewSpec.Columns.FirstOrDefault(c => c.Total == TotalOperation.GroupBy);
                if (groupByCol != null)
                {
                    sortSpecs = new List<RowFilter.ColumnSort>
                    {
                        new RowFilter.ColumnSort(new ColumnId(groupByCol.PropertyPath.ToString()),
                            ListSortDirection.Ascending)
                    };
                }
            }
            return sortSpecs == null
                ? null
                : new ViewLayout(string.Empty).ChangeRowTransforms(new[] { RowFilter.Empty.SetColumnSorts(sortSpecs) });
        }

        /// <summary>
        /// Reads the one report in the text, which is in the XML format of a .skyr file, with its layouts.
        /// </summary>
        private ViewSpecLayout ReadReportXml(string reportXml)
        {
            using var reader = new StringReader(reportXml);
            var reports = ReportSharing.DeserializeReportList(reader);
            if (reports.Count != 1)
            {
                throw new ArgumentException(new LlmInstruction(string.Format(
                    @"The 'report_xml' field must hold exactly one report, but it has {0}.", reports.Count)));
            }
            var viewSpecLayout = reports[0].ViewSpecLayout;
            if (viewSpecLayout == null)
            {
                throw new ArgumentException(new LlmInstruction(
                    @"The 'report_xml' field uses the old report format. Use the <views> format of a .skyr file."));
            }
            var viewSpec = viewSpecLayout.ViewSpec;
            Log(string.Format(@"Read report '{0}' from XML with {1} columns, row source {2}",
                viewSpec.Name, viewSpec.Columns.Count, viewSpec.RowSource));
            return viewSpecLayout;
        }

        private static List<RowFilter.ColumnSort> ParseSortSpecs(ReportDefinition definition)
        {
            var sortItems = definition.Sort;
            if (sortItems == null || sortItems.Length == 0)
                return null;

            var sorts = new List<RowFilter.ColumnSort>();
            foreach (var item in sortItems)
            {
                string columnName = item.Column;
                if (string.IsNullOrWhiteSpace(columnName))
                {
                    throw new ArgumentException(new LlmInstruction(
                        @"Each sort item must have a 'column' field."));
                }

                var direction = ParseSortDirection(item.Direction);
                sorts.Add(new RowFilter.ColumnSort(new ColumnId(columnName), direction));
            }
            return sorts;
        }

        private static ListSortDirection ParseSortDirection(string direction)
        {
            if (string.IsNullOrWhiteSpace(direction))
                return ListSortDirection.Ascending;
            if (string.Equals(direction, JsonToolConstants.SORT_ASC, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(direction, @"ascending", StringComparison.OrdinalIgnoreCase))
                return ListSortDirection.Ascending;
            if (string.Equals(direction, JsonToolConstants.SORT_DESC, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(direction, @"descending", StringComparison.OrdinalIgnoreCase))
                return ListSortDirection.Descending;
            throw new ArgumentException(LlmInstruction.Format(
                @"Invalid sort direction {0}. Use 'asc' or 'desc'.",
                    direction.SingleQuote()));
        }

        private static ReportMetadata BuildReportMetadata(string filePath, string reportName,
            CancellationToken cancellationToken)
        {
            var metadata = new ReportMetadata
            {
                FilePath = filePath.ToForwardSlashPath(),
                ReportName = reportName
            };

            string ext = Path.GetExtension(filePath);
            if (string.Equals(ext, TextUtil.EXT_PARQUET, StringComparison.OrdinalIgnoreCase))
            {
                metadata.Format = @"parquet";
                return metadata;
            }

            var previewLines = new string[6];
            int lineCount = 0;
            using (var reader = new StreamReader(filePath))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        throw new OperationCanceledException(LlmInstruction.Format(
                            @"The report was written to {0}, but the job was stopped while its rows were being counted.",
                            metadata.FilePath));
                    }
                    if (lineCount < 6)
                        previewLines[lineCount] = line;
                    lineCount++;
                }
            }

            metadata.RowCount = Math.Max(0, lineCount - 1);

            if (lineCount > 0)
                metadata.Columns = previewLines[0];

            int previewCount = Math.Min(lineCount, 6);
            if (previewCount > 0)
            {
                var sb = new StringBuilder();
                for (int i = 0; i < previewCount; i++)
                {
                    if (i > 0)
                        sb.AppendLine();
                    sb.Append(previewLines[i]);
                }
                metadata.Preview = sb.ToString();
            }

            return metadata;
        }

        // --- Inline rows materialization ---

        // Cell text longer than this is truncated with an explicit "..." suffix so a
        // misjudged window cannot blow caller context on a single long-text cell.
        // internal (not const) so tests can drive the truncation path with smaller caps.
        internal static int MaxCellLength = 200;

        // Hard cap on the serialized row payload. ~4 chars/token gives a ~25K token
        // budget, matching what the LLM caller can absorb without losing context to a
        // single tool response. Rows past this cap are dropped and truncated_at is set
        // so the caller can resume at offset = truncated_at.
        internal static int MaxResponseChars = 100_000;

        // Number of rows sampled when include_max_length is requested on a large
        // dataset. Beyond this, max_length_sampled is set to true on string columns to
        // tell the caller the value is a lower bound estimate.
        internal static int MaxLengthSampleRows = 200;

        // Upper bound on count to keep a single request from materializing an
        // unbounded list of rows in memory and to avoid the (offset + count) overflow
        // that would silently shift the window to negative range.
        internal static int MaxRowCount = 10_000;

        // String marker appended to a truncated cell value so the caller can detect
        // truncation without parsing the response wrapper.
        private const string CELL_TRUNCATION_MARKER = @"...";

        private static void ValidateWindow(int offset, int count)
        {
            if (offset < 0)
                throw new ArgumentException(new LlmInstruction(@"offset must be >= 0."));
            if (count < 0)
                throw new ArgumentException(new LlmInstruction(@"count must be >= 0. Use count = 0 for shape-only introspection."));
            if (count > MaxRowCount)
            {
                throw new ArgumentException(LlmInstruction.Format(
                    @"count {0} exceeds the per-request maximum of {1}. Paginate with offset/count.",
                    count.ToString(), MaxRowCount.ToString()));
            }
        }

        private ViewSpec ApplyFilterToNamedReport(ViewSpec viewSpec, ReportFilter[] filters,
            SkylineDataSchema dataSchema)
        {
            // Resolve filter columns against the report's row source type. The named
            // report has fixed RowSource and viewSpec.Columns; filter columns may
            // reference any column in the data model, not just selected ones.
            if (string.IsNullOrEmpty(viewSpec.RowSource))
            {
                throw new ArgumentException(new LlmInstruction(
                    @"Cannot apply additional filters to a report without a row source."));
            }

            // Find the row source type via the registered factories.
            var rowFactories = RowFactories.GetRowFactories(CancellationToken.None, dataSchema);
            if (!rowFactories.TryGetRowSource(viewSpec.RowSource, out _, out var rowType))
            {
                throw new ArgumentException(LlmInstruction.Format(
                    @"Cannot apply additional filters: unknown row source {0}.",
                    viewSpec.RowSource.SingleQuote()));
            }

            var resolver = new ColumnResolver(dataSchema);
            var availableColumns = resolver.GetAvailableColumns(rowType);
            var columnsByName = new Dictionary<string, PropertyPath>(StringComparer.OrdinalIgnoreCase);
            foreach (var col in availableColumns)
                columnsByName[col.InvariantName] = col.PropertyPath;

            var filterSpecs = new List<FilterSpec>(viewSpec.Filters);
            foreach (var f in filters)
            {
                if (string.IsNullOrWhiteSpace(f.Column))
                {
                    throw new ArgumentException(new LlmInstruction(
                        @"Each filter must have a 'column' field."));
                }
                if (!columnsByName.TryGetValue(f.Column, out var propertyPath))
                {
                    var suggestions = ColumnResolver.FindSuggestions(f.Column, columnsByName.Keys);
                    string hint = suggestions.Count > 0
                        ? @" Did you mean: " + string.Join(@", ", suggestions.Select(s => s.SingleQuote())) + @"?"
                        : string.Empty;
                    throw new ArgumentException(LlmInstruction.Format(
                        @"Unknown filter column {0}.{1}", f.Column.SingleQuote(), hint));
                }
                if (string.IsNullOrWhiteSpace(f.Op))
                {
                    throw new ArgumentException(LlmInstruction.Format(
                        @"Filter on column {0} must have an 'op' field.", f.Column.SingleQuote()));
                }
                var operation = FilterOperations.GetOperation(f.Op);
                if (operation == null)
                {
                    throw new ArgumentException(LlmInstruction.Format(
                        @"Unknown filter operation {0}.", f.Op.SingleQuote()));
                }
                bool isUnary = operation == FilterOperations.OP_IS_BLANK ||
                               operation == FilterOperations.OP_IS_NOT_BLANK;
                if (!isUnary && string.IsNullOrEmpty(f.Value))
                {
                    throw new ArgumentException(LlmInstruction.Format(
                        @"Filter operation {0} on column {1} requires a 'value' field.",
                        f.Op.SingleQuote(), f.Column.SingleQuote()));
                }
                var predicate = FilterPredicate.FromInvariantOperandText(operation, f.Value ?? string.Empty);
                filterSpecs.Add(new FilterSpec(propertyPath, predicate));
            }
            return viewSpec.SetFilters(filterSpecs);
        }

        private ReportRowsResult MaterializeReportRows(ViewSpec viewSpec, ViewLayout layout,
            RowFactories rowFactories, SkylineDataSchema dataSchema,
            int offset, int count, bool includeMaxLength, string[] requestedColumns,
            string reportName, DataSchemaLocalizer localizer, JobProgressStatus job,
            CancellationToken cancellationToken)
        {
            if (!rowFactories.TryGetRowSource(viewSpec.RowSource, out var rowSource, out var rowSourceType))
            {
                throw new ArgumentException(LlmInstruction.Format(
                    @"The row type {0} cannot be exported.", viewSpec.RowSource.SingleQuote()));
            }
            var viewInfo = new ViewInfo(dataSchema, rowSourceType, viewSpec);

            // Stream the rows when RowFactories.ExportReport would, otherwise materialize them through
            // BindingListSource, so the rows match the file export.
            // The BindingListSource is held open across the entire materialization
            // so its ItemProperties and RowItems are guaranteed to be valid for
            // the duration of BuildReportRowsResult.
            RowItemEnumerator enumerator = null;
            BindingListSource bindingListSource = null;
            try
            {
                if (RowFactories.CanStreamRows(layout))
                {
                    enumerator = viewInfo.GetStreamingRowItemEnumerator(cancellationToken, rowSource);
                }
                if (enumerator == null)
                {
                    bindingListSource = new BindingListSource(cancellationToken);
                    if (layout != null)
                        bindingListSource.ApplyLayout(layout);
                    bindingListSource.SetView(viewInfo, rowSource);
                    enumerator = new RowItemList(bindingListSource.ReportResults.RowItems)
                    {
                        ItemProperties = bindingListSource.ItemProperties
                    };
                }
                layout?.ApplyFormats(enumerator.ColumnFormats);
                // Reporting against the job is what shows the read in the status bar and gives GetRunningJobs its
                // percentage; the monitor is also what ends the row loop below when the job is cancelled.
                enumerator.SetProgressMonitor(new JobProgressMonitor(Program.MainWindow, cancellationToken), job);

                // Total can come from two cheap sources:
                //  - non-streaming: BindingListSource has materialized the rows already
                //    (BigList.Count is O(1)).
                //  - streaming: RowItemEnumerator.Length is populated up front for the
                //    common "no filter, at most one collection" case, so we still get
                //    O(1) total without draining the enumerator.
                // Clamp to int.MaxValue defensively; a single report past that limit is
                // well outside what the inline tools target.
                int? knownTotal = null;
                long? totalLong = bindingListSource?.ReportResults.RowItems.Count
                                  ?? enumerator.Length;
                if (totalLong.HasValue)
                    knownTotal = totalLong.Value > int.MaxValue ? int.MaxValue : (int)totalLong.Value;
                var result = BuildReportRowsResult(enumerator, localizer, offset, count,
                    includeMaxLength, requestedColumns, reportName, knownTotal);
                // A cancelled read ends its row loop early, which would otherwise be reported as a short report
                // rather than as the cancellation it is.
                cancellationToken.ThrowIfCancellationRequested();
                return result;
            }
            finally
            {
                // Both stay conditional: this also runs when the enumerator is what threw, and there is nothing to
                // dispose then. (ReSharper judges only the path that got here normally, where both exist.)
                // ReSharper disable ConstantConditionalAccessQualifier
                enumerator?.Dispose();
                bindingListSource?.Dispose();
                // ReSharper restore ConstantConditionalAccessQualifier
            }
        }

        private static ReportRowsResult BuildReportRowsResult(RowItemEnumerator enumerator,
            DataSchemaLocalizer localizer, int offset, int count, bool includeMaxLength,
            string[] requestedColumns, string reportName, int? knownTotalRows)
        {
            var allProperties = enumerator.ItemProperties.ToList();
            // Resolve optional column projection to the indices we will return.
            // Names match against both DisplayName and InvariantName so the caller can
            // pass either the localized header value or the invariant column id that
            // get_report_doc_topic returns.
            int[] columnIndices = ResolveColumnProjection(allProperties, requestedColumns);
            int columnCount = columnIndices.Length;

            // Use a DsvWriter purely for its culture-aware GetFormattedValue path. The
            // separator is irrelevant -- we never feed the writer rows -- but it matches
            // what the file-export tools produce so values round-trip.
            var dsvWriter = new DsvWriter(localizer.FormatProvider, localizer.Language, ',')
            {
                ColumnFormats = enumerator.ColumnFormats
            };

            var maxLengths = new int?[columnCount];
            // Compute column types up front so the scan can target every column whose
            // serialized value is text-shaped. That covers both raw strings and the
            // entity wrappers (Peptide, Protein, Replicate, ModifiedSequence, ...) that
            // map to the "other" bucket -- in named reports the latter are the common
            // case, so restricting the scan to typeof(string) would silently produce
            // null max_observed_length on most useful reports.
            string[] columnTypes = new string[columnCount];
            bool[] isTextCol = new bool[columnCount];
            for (int i = 0; i < columnCount; i++)
            {
                columnTypes[i] = GetSimpleTypeName(allProperties[columnIndices[i]].PropertyType);
                isTextCol[i] = columnTypes[i] == @"string" || columnTypes[i] == @"other";
            }

            // Shape-only fast path: when there is no window and no length scan to perform,
            // skip per-row work entirely. For non-streaming (BindingListSource) we already
            // know the total from RowItems.Count; for streaming we still have to walk to
            // count, but we avoid formatting any cells.
            bool needRows = count > 0;
            bool needLengthScan = includeMaxLength;

            var capturedRows = new List<string[]>(Math.Min(count, 1024));
            // (long) cast in windowEnd guards against int overflow when a caller passes a
            // count near int.MaxValue together with a large offset.
            long windowEnd = (long)offset + count;
            int scanLimit = MaxLengthSampleRows;
            int rowIndex = 0;

            if (!needRows && !needLengthScan && knownTotalRows.HasValue)
            {
                // Shape-only call against the non-streaming path: total is free.
                rowIndex = knownTotalRows.Value;
            }
            else
            {
                while (enumerator.MoveNext())
                {
                    bool inWindow = rowIndex >= offset && rowIndex < windowEnd;
                    bool scanThisRow = needLengthScan && rowIndex < scanLimit;
                    if (inWindow || scanThisRow)
                    {
                        var row = inWindow ? new string[columnCount] : null;
                        for (int c = 0; c < columnCount; c++)
                        {
                            var pd = allProperties[columnIndices[c]];
                            string value = dsvWriter.GetFormattedValue(enumerator.Current, pd);
                            if (inWindow)
                                row[c] = TruncateCell(value);
                            if (scanThisRow && isTextCol[c] && value != null)
                            {
                                int len = value.Length;
                                if (maxLengths[c] == null || len > maxLengths[c].Value)
                                    maxLengths[c] = len;
                            }
                        }
                        if (inWindow)
                            capturedRows.Add(row);
                    }
                    rowIndex++;
                    // Once we've passed both the window and the scan range, the only
                    // remaining work is counting rows. If the total is already known,
                    // skip the rest of the enumeration entirely. When length scanning
                    // is off, we have nothing to wait for past the window.
                    bool windowDone = rowIndex >= windowEnd;
                    bool scanDone = !needLengthScan || rowIndex >= scanLimit;
                    if (windowDone && scanDone && knownTotalRows.HasValue)
                    {
                        rowIndex = knownTotalRows.Value;
                        break;
                    }
                }
            }
            int totalRows = rowIndex;

            // Build column descriptors. Use the column's invariant caption as Name so
            // callers get the same identifier they'd pass back in the definition language
            // -- this also matches what filter/projection resolution accepts.
            var resultColumns = new ReportRowsColumn[columnCount];
            for (int i = 0; i < columnCount; i++)
            {
                var pd = allProperties[columnIndices[i]];
                resultColumns[i] = new ReportRowsColumn
                {
                    Name = pd.DisplayName,
                    Type = columnTypes[i],
                };
                if (includeMaxLength && isTextCol[i])
                {
                    resultColumns[i].MaxObservedLength = maxLengths[i] ?? 0;
                    // Per the spec: max_length_sampled is set to true only when the
                    // value is approximate (we hit the sample cap). Otherwise the value
                    // is exact -- the field is omitted so consumers can distinguish
                    // sampled from exact without an extra comparison.
                    if (totalRows > scanLimit)
                        resultColumns[i].MaxLengthSampled = true;
                }
            }

            // Cap total payload by dropping rows from the tail. We have already truncated
            // long cells, so this only fires when the window itself produces too much text.
            // Per-row sizes are precomputed and we subtract on drop to keep this O(N).
            int? truncatedAt = null;
            bool windowTruncated = false;
            int keptRows = capturedRows.Count;
            int headerOverhead = EstimateHeaderChars(resultColumns);
            var rowSizes = new int[capturedRows.Count];
            int approxSize = headerOverhead;
            for (int i = 0; i < capturedRows.Count; i++)
            {
                rowSizes[i] = EstimateRowChars(capturedRows[i]);
                approxSize += rowSizes[i];
            }
            while (keptRows > 0 && approxSize > MaxResponseChars)
            {
                keptRows--;
                approxSize -= rowSizes[keptRows];
            }
            if (keptRows < capturedRows.Count)
            {
                windowTruncated = true;
                truncatedAt = offset + keptRows;
                capturedRows.RemoveRange(keptRows, capturedRows.Count - keptRows);
            }

            return new ReportRowsResult
            {
                Report = reportName,
                TotalRows = totalRows,
                Columns = resultColumns,
                Rows = capturedRows.ToArray(),
                Window = new ReportRowsWindow
                {
                    Offset = offset,
                    Count = capturedRows.Count,
                    Truncated = windowTruncated
                },
                TruncatedAt = truncatedAt
            };
        }

        private static int[] ResolveColumnProjection(IList<DataPropertyDescriptor> properties,
            string[] requested)
        {
            if (requested == null || requested.Length == 0)
            {
                var all = new int[properties.Count];
                for (int i = 0; i < all.Length; i++)
                    all[i] = i;
                return all;
            }
            // Index columns by both the localized DisplayName (what the caller sees in
            // the CSV header) and the invariant column caption (what get_report_doc_topic
            // returns). Filter resolution keys by InvariantName for the same reason; this
            // keeps both surfaces consistent for the caller. Two passes so DisplayName
            // always wins -- a single dict-set loop would let a later column's invariant
            // caption shadow an earlier column's display name in pivoted / localized
            // reports where the two namespaces collide.
            var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < properties.Count; i++)
                byName[properties[i].DisplayName] = i;
            for (int i = 0; i < properties.Count; i++)
            {
                string invariant = properties[i].ColumnCaption?.GetCaption(DataSchemaLocalizer.INVARIANT);
                if (!string.IsNullOrEmpty(invariant) && !byName.ContainsKey(invariant))
                    byName[invariant] = i;
            }
            var indices = new int[requested.Length];
            for (int i = 0; i < requested.Length; i++)
            {
                if (!byName.TryGetValue(requested[i], out int idx))
                {
                    throw new ArgumentException(LlmInstruction.Format(
                        @"Unknown column {0}. Available columns: {1}.",
                        requested[i].SingleQuote(),
                        string.Join(@", ", properties.Select(p => p.DisplayName.SingleQuote()))));
                }
                indices[i] = idx;
            }
            return indices;
        }

        private static string TruncateCell(string value)
        {
            if (value == null)
                return null;
            if (value.Length <= MaxCellLength)
                return value;
            return value.Substring(0, MaxCellLength) + CELL_TRUNCATION_MARKER;
        }

        // Per-cell and per-row JSON overhead constants used by the payload-size
        // estimator. Approximate, not byte-exact: the estimator only decides when
        // to drop tail rows.
        private const int PAYLOAD_PER_CELL_OVERHEAD = 4;   // "", + structural punctuation
        private const int PAYLOAD_PER_ROW_OVERHEAD = 4;    // [], + newline
        private const int PAYLOAD_PER_COLUMN_HEADER_OVERHEAD = 32; // field names + structural punctuation

        private static int EstimateHeaderChars(ReportRowsColumn[] columns)
        {
            int total = 0;
            foreach (var col in columns)
                total += (col.Name?.Length ?? 0) + (col.Type?.Length ?? 0) + PAYLOAD_PER_COLUMN_HEADER_OVERHEAD;
            return total;
        }

        private static int EstimateRowChars(string[] row)
        {
            int total = PAYLOAD_PER_ROW_OVERHEAD;
            for (int c = 0; c < row.Length; c++)
            {
                total += PAYLOAD_PER_CELL_OVERHEAD;
                if (row[c] != null)
                    total += row[c].Length;
            }
            return total;
        }

        private static string GetSimpleTypeName(Type type)
        {
            Type underlying = Nullable.GetUnderlyingType(type) ?? type;
            if (underlying == typeof(string))
                return @"string";
            if (underlying == typeof(bool))
                return @"boolean";
            if (underlying == typeof(int) || underlying == typeof(long) ||
                underlying == typeof(short) || underlying == typeof(byte))
                return @"integer";
            if (underlying == typeof(double) || underlying == typeof(float) ||
                underlying == typeof(decimal))
                return @"number";
            if (underlying == typeof(DateTime) || underlying == typeof(DateTimeOffset))
                return @"datetime";
            // Unknown / unmapped types (Guid, Color, enums, custom proteomics types) get
            // a stable "other" label so callers don't see raw CLR type names that can
            // shift on refactor.
            return @"other";
        }

        private static ViewName FindReportViewName(string reportName)
        {
            var persistedViews = Settings.Default.PersistedViews;
            if (persistedViews.GetViewSpecList(PersistedViews.MainGroup.Id).GetView(reportName) != null)
                return PersistedViews.MainGroup.Id.ViewName(reportName);
            if (persistedViews.GetViewSpecList(PersistedViews.ExternalToolsGroup.Id).GetView(reportName) != null)
                return PersistedViews.ExternalToolsGroup.Id.ViewName(reportName);
            throw new ArgumentException(LlmInstruction.SpaceSeparate(@"Report not found:", reportName));
        }

        private string SerializeResult(object result, int id)
        {
            var response = new JsonRpcResponse
            {
                Result = result,
                Id = id,
                Log = GetCurrentLogText(),
            };
            return JsonConvert.SerializeObject(response, _snakeCaseSettings);
        }

        private string SerializeError(Exception ex, int id, int code)
        {
            var response = new JsonRpcResponse
            {
                Error = new JsonRpcError { Code = code, Message = ex.Message },
                Id = id,
                Log = GetCurrentLogText(),
            };
            return JsonConvert.SerializeObject(response);
        }

        private static string GetCurrentLogText()
        {
            var log = _currentLog.Value;
            return log?.HasContent == true ? log.ToString() : null;
        }

        private static int GetErrorCode(Exception ex)
        {
            if (ex is JsonRpcException rpcEx)
                return rpcEx.Code;
            if (ex is ArgumentException || ex is FormatException)
                return JsonToolConstants.ERROR_INVALID_PARAMS;
            return JsonToolConstants.ERROR_INTERNAL;
        }

        private static byte[] ReadAllBytes(PipeStream stream)
        {
            var memoryStream = new MemoryStream();
            do
            {
                var buffer = new byte[65536];
                int count = stream.Read(buffer, 0, buffer.Length);
                if (count == 0)
                    return memoryStream.ToArray();
                memoryStream.Write(buffer, 0, count);
            } while (!stream.IsMessageComplete);
            return memoryStream.ToArray();
        }

        private static string SerializeSettingsToFile(SrmSettings settings, string filePath)
        {
            DirectoryEx.CreateForFilePath(filePath);
            using (var saver = new FileSaver(filePath, true))
            {
                if (!saver.CanSave())
                    throw new IOException(LlmInstruction.SpaceSeparate(@"Cannot write to", filePath));
                using (var writer = XmlWriter.Create(saver.Stream,
                           new XmlWriterSettings { Indent = true }))
                {
                    new XmlSerializer(typeof(SrmSettings)).Serialize(writer, settings);
                }
                saver.Commit();
            }
            return filePath.ToForwardSlashPath();
        }

        private string RunCommandImpl(string[] args, bool silent)
        {
            // A command needs the main window -- its document, file path, and the SkylineWindow document
            // operations -- which does not exist while only the start page is showing. Fail with a clear
            // message instead of a NullReferenceException, and do not let the MCP run a command the user
            // could not run yet.
            JsonUiService.RequireMainWindow();

            if (CommandArgs.IsReadOnly(args))
                return RunReadOnlyCommand(args, silent);

            // Refuse while a modal dialog blocks the main window. A command modifies the document through the
            // SkylineWindow, and DialogWatcher would post it onto the UI thread where the open modal's own message
            // loop pumps it -- running it re-entrantly under, say, an open Peptide Settings dialog. The transient
            // LongWaitDlg of a command still running after its client disconnected counts here too, keeping commands
            // one-at-a-time: cancel that one (drive its progress dialog) or wait for it before starting another.
            var requestCancellation = RequestCancellation;
            VerifyNoOpenDialog(requestCancellation);

            var capture = new StringWriter();
            string argsDisplay = string.Join(@" ", args);
            TextWriter output = silent ? capture : JsonUiService.CreateImmediateWindowTee(capture, argsDisplay);

            // Run the command on a LongWaitDlg's background thread (so the user sees Skyline is busy and can cancel),
            // driven from this pipe thread by DialogWatcher.CallFunction: it returns the captured output when the
            // command finishes, throws if the command leaves an interactive dialog open (EnsureCompleted), and -- if
            // the client disconnects first (the MCP drops the pipe after ~30s) -- abandons only the WAIT, throwing to
            // free the pipe while the command keeps running under its dialog for the model to cancel by hand.
            return DialogWatcher.CallFunction(IntPtr.Zero, () =>
            {
                // Another connection's command may have started, or finished and changed the document, since the check
                // above. Only here, on the UI thread, can neither happen before this command starts.
                VerifyNoOpenDialog(requestCancellation);
                var docBefore = Program.MainWindow.Document;
                var docFilePath = Program.MainWindow.DocumentFilePath;

                SrmDocument docAfter = null;
                using (var longWaitDlg = new LongWaitDlg())
                {
                    longWaitDlg.Text = ToolsUIResources.ToolService_RunCommand_Run_command;
                    longWaitDlg.Message = argsDisplay;

                    // PerformWork runs the command on its own background thread while pumping the modal here; the
                    // broker it hands back drives the dialog's progress and reports its Cancel to the command.
                    longWaitDlg.PerformWork(Program.MainWindow, 500, broker =>
                    {
                        var commandLine = new CommandLine(new CommandStatusWriter(output), docBefore, docFilePath)
                        {
                            LongWaitBroker = broker,
                            // Document operations go through SkylineWindow UI, so --in/--new/--save/--out show
                            // LongWaitDlg progress and update DocumentFilePath and clean state. Cancellation is the
                            // dialog's Cancel button, NOT the client disconnect -- the command must outlive the drop.
                            DocumentOperations = new SkylineWindowDocumentOperations(longWaitDlg.CancellationToken)
                        };
                        commandLine.Run(args, true);
                        // Set only after Run returns: a cancel throws out of here, leaving docAfter null so nothing
                        // is applied to the document below.
                        docAfter = commandLine.Document;
                    });
                }

                // If the command modified the document, apply it back to SkylineWindow as a single undo record with a
                // RunCommand audit log entry. We are on the UI thread here (CallFunction posted us), so modify directly.
                // Skip if the host already has the current doc (from --in/--new/--save/--out going through
                // SkylineWindowDocumentOperations).
                if (docAfter != null &&
                    !ReferenceEquals(docAfter, docBefore) &&
                    !ReferenceEquals(docAfter, Program.MainWindow.Document))
                {
                    Program.MainWindow.ModifyDocument(
                        ToolsUIResources.ToolService_RunCommand_Run_command,
                        doc => docAfter,
                        docPair => AuditLogEntry.CreateSimpleEntry(
                            MessageType.ran_command_line,
                            docPair.NewDocumentType, args));
                    Program.MainWindow.Document.Settings.UpdateLists(Program.MainWindow.DocumentFilePath);
                }

                return capture.ToString();
            }, requestCancellation);
        }

        /// <summary>
        /// Runs a command which only reads the document. It runs as a job on the calling thread, so it does not keep the
        /// user or another command waiting, and an open dialog does not matter to it. It uses the document which was
        /// current when it started, whatever becomes of that document afterwards.
        /// </summary>
        private static string RunReadOnlyCommand(string[] args, bool silent)
        {
            // The job is listed for every connection to see.
            var description = TextUtil.SpaceSeparate(args.Select(arg =>
                    ReferenceEquals(CommandArgs.FindArgument(arg), CommandArgs.ARG_PANORAMA_PASSWORD)
                        ? CommandArgs.ARG_PANORAMA_PASSWORD.ArgumentText
                        : arg)
                .Prepend(ToolsUIResources.ToolService_RunCommand_Run_command));
            return RunJob(description, (job, cancellationToken) =>
            {
                var capture = new StringWriter();
                TextWriter output = silent
                    ? capture
                    : JsonUiService.CreateImmediateWindowTee(capture, string.Join(@" ", args));
                var (document, documentFilePath) = GetCurrentDocument();
                if (args.Any(arg => CommandArgs.FindArgument(arg) is CommandArgs.DocArgument))
                {
                    // The command would load whatever its document is missing, which must not include the
                    // chromatograms which Skyline is still importing.
                    while (document.MeasuredResults is { IsLoaded: false })
                    {
                        cancellationToken.WaitHandle.WaitOne(DISCONNECT_POLL_MILLIS);
                        cancellationToken.ThrowIfCancellationRequested();
                        (document, documentFilePath) = GetCurrentDocument();
                    }
                }

                var originalCulture = Thread.CurrentThread.CurrentCulture;
                var originalUICulture = Thread.CurrentThread.CurrentUICulture;
                try
                {
                    LocalizationHelper.InitThread();
                    new CommandLine(new CommandStatusWriter(output), document, documentFilePath)
                    {
                        LongWaitBroker = new CommandJobProgressMonitor(job, cancellationToken),
                        IsDocumentShared = true
                    }.Run(args, true);
                }
                finally
                {
                    Thread.CurrentThread.CurrentCulture = originalCulture;
                    Thread.CurrentThread.CurrentUICulture = originalUICulture;
                }
                cancellationToken.ThrowIfCancellationRequested();
                return capture.ToString();
            });
        }

        private static (SrmDocument Document, string FilePath) GetCurrentDocument()
        {
            return JsonUiService.InvokeOnUiThread(() =>
                (Program.MainWindow.Document, Program.MainWindow.DocumentFilePath));
        }

        /// <summary>
        /// Reports everything a command does as the progress of one job. A command reports each of its operations as a
        /// status of its own.
        /// </summary>
        private class CommandJobProgressMonitor : IProgressMonitor
        {
            private readonly JobProgressStatus _job;
            private readonly CancellationToken _cancellationToken;

            public CommandJobProgressMonitor(JobProgressStatus job, CancellationToken cancellationToken)
            {
                _job = job;
                _cancellationToken = cancellationToken;
            }

            public bool IsCanceled => _cancellationToken.IsCancellationRequested;

            public UpdateProgressResponse UpdateProgress(IProgressStatus status)
            {
                // The end of one operation is not the end of the job. An error is in the command's output.
                if (!status.IsFinal)
                {
                    BackgroundJobs.ReportProgress(_job
                        .ChangeMessage(string.IsNullOrEmpty(status.Message) ? _job.Description : status.Message)
                        .ChangePercentComplete(status.PercentComplete));
                }
                return IsCanceled ? UpdateProgressResponse.cancel : UpdateProgressResponse.normal;
            }

            public bool HasUI => false;
        }

        private static void VerifyNoOpenDialog(CancellationToken cancellationToken)
        {
            var blockingModals = DialogWatcher.GetOpenModals(cancellationToken);
            if (blockingModals.Count > 0)
            {
                throw new InvalidOperationException(LlmInstruction.Format(
                    @"Cannot run a command which may change the document while a dialog is open ({0}). Close it, or cancel a running command through its progress dialog, before running the command. A command which only exports from the document can run at any time.",
                    string.Join(@"; ", blockingModals.Select(m => m.DetailedMessage))));
            }
        }

        /// <summary>
        /// <see cref="IDocumentOperations"/> implementation that delegates to
        /// SkylineWindow UI methods, providing LongWaitDlg progress and proper
        /// DocumentFilePath/clean-state management.
        /// </summary>
        // Note the command itself must stay OFF the UI thread: it waits here for the background loaders, and a
        // loader reports progress with a blocking Invoke to the UI thread.
        private class SkylineWindowDocumentOperations : IDocumentOperations
        {
            private readonly CancellationToken _cancellationToken;

            public SkylineWindowDocumentOperations(CancellationToken cancellationToken)
            {
                _cancellationToken = cancellationToken;
            }

            /// <summary>
            /// Runs <paramref name="action"/> on the main window through the dialog-watch, so a step that raises a
            /// dialog -- an --in whose raw files have moved puts up MissingFileDlg -- does not hold the pipe
            /// server's one thread while it is up. The dialog becomes the error this throws (there is no
            /// ActionResult to return through <see cref="IDocumentOperations"/>), which leaves the server free to
            /// take the request that dismisses it.
            /// </summary>
            private void InvokeOnMainWindow(Action<SkylineWindow> action)
            {
                DialogWatcher.EnsureCompleted(JsonUiService.InvokeOnMainWindow(
                    standaloneWindow =>
                    {
                        UseSkylineCulture();
                        action(standaloneWindow.SkylineWindow);
                    }, _cancellationToken));
            }

            /// <summary>
            /// The culture of the command's thread, which --culture may have set, comes along with a call to the
            /// main thread. What the main window shows has to be in the language of Skyline.
            /// </summary>
            private static void UseSkylineCulture()
            {
                LocalizationHelper.InitThread();
            }

            public bool Dirty
            {
                get
                {
                    bool dirty = false;
                    InvokeOnMainWindow(mainWindow => dirty = mainWindow.Dirty);
                    return dirty;
                }
            }

            public SrmDocument OpenDocument(string skylineFile)
            {
                return OpenAndLoad(mainWindow => mainWindow.OpenDocumentFilePath(skylineFile));
            }

            public SrmDocument NewDocument(string skylineFile, bool overwrite)
            {
                return OpenAndLoad(mainWindow =>
                {
                    if (skylineFile != null && overwrite)
                    {
                        FileEx.SafeDelete(skylineFile);
                        FileEx.SafeDelete(Path.ChangeExtension(skylineFile, ChromatogramCache.EXT));
                    }
                    // Forced — dirty check is handled by the CLI layer
                    // before reaching this point via --discard-changes.
                    mainWindow.NewDocument(true);
                    if (skylineFile != null)
                    {
                        // Save empty document to set DocumentFilePath so subsequent
                        // --save commands know the correct path
                        mainWindow.SaveDocument(skylineFile);
                    }
                    return true;
                });
            }

            /// <summary>
            /// Runs <paramref name="open"/> and waits for the background loaders to finish, so that the document
            /// returned to <see cref="CommandLine"/> is fully loaded, matching the contract of the command-line
            /// <see cref="IDocumentOperations"/> implementation. Without this wait, background loading can advance
            /// the MainWindow document past the snapshot returned here, causing stale-document undo entries.
            ///
            /// <para>Waits as long as loading takes. A document that fails to load never becomes loaded, so an error
            /// ends the wait by throwing. So does canceling the command.</para>
            /// </summary>
            /// <returns>The loaded document, or null if <paramref name="open"/> returned false</returns>
            private SrmDocument OpenAndLoad(Func<SkylineWindow, bool> open)
            {
                var mainWindow = JsonUiService.RequireMainWindow();
                bool success = false;
                Exception loadError = null;
                // The message box which shows an error can be dismissed before the wait below notices it. A document
                // whose results fail to import does become loaded, so those errors do not matter here.
                void OnProgressUpdate(object sender, ProgressUpdateEventArgs args)
                {
                    if (args.Progress.IsError && !(args.Progress is MultiProgressStatus))
                        Volatile.Write(ref loadError, args.Progress.ErrorException);
                }

                var loaders = mainWindow.BackgroundLoaders.ToList();
                loaders.ForEach(loader => loader.ProgressUpdateEvent += OnProgressUpdate);
                try
                {
                    DialogWatcher.EnsureCompleted(DialogWatcher.PerformActionUntil(mainWindow,
                        () =>
                        {
                            UseSkylineCulture();
                            success = open(mainWindow);
                        },
                        () => !success || mainWindow.Document.IsLoaded || Volatile.Read(ref loadError) != null,
                        _cancellationToken));
                }
                finally
                {
                    loaders.ForEach(loader => loader.ProgressUpdateEvent -= OnProgressUpdate);
                }
                if (success && !mainWindow.Document.IsLoaded && loadError != null)
                    throw new InvalidOperationException(loadError.Message, loadError);
                return success ? mainWindow.Document : null;
            }

            public bool SaveDocument(SrmDocument doc, string saveFile)
            {
                bool success = false;
                InvokeOnMainWindow(mainWindow =>
                {
                    // Apply any in-memory modifications (from --refine, etc.) before saving
                    var currentDoc = mainWindow.Document;
                    if (!ReferenceEquals(doc, currentDoc))
                    {
                        mainWindow.ModifyDocument(
                            ToolsUIResources.ToolService_RunCommand_Run_command,
                            d => doc,
                            docPair => AuditLogEntry.CreateSimpleEntry(
                                MessageType.ran_command_line,
                                docPair.NewDocumentType, string.Empty));
                    }
                    // Use no-arg SaveDocument when path is null (--save without --in),
                    // which falls back to the window's current DocumentFilePath
                    if (string.IsNullOrEmpty(saveFile))
                        success = mainWindow.SaveDocument();
                    else
                        success = mainWindow.SaveDocument(saveFile);
                });
                return success;
            }
        }

        private static bool IsSettingsListBase(Type type)
        {
            while (type != null)
            {
                if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(SettingsListBase<>))
                    return true;
                type = type.BaseType;
            }
            return false;
        }

        /// <summary>
        /// Maps LlmName values to Settings property names for all settings list types.
        /// Includes PersistedViews which is not a SettingsListBase but is exposed as a list type.
        /// </summary>
        private static readonly Dictionary<string, string> LlmNameMap = BuildLlmNameMap();

        private static Dictionary<string, string> BuildLlmNameMap()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in typeof(Settings).GetProperties())
            {
                if (!IsSettingsListBase(prop.PropertyType))
                    continue;
                var attr = prop.PropertyType.GetCustomAttribute<LlmNameAttribute>();
                if (attr != null)
                    map[attr.Name] = prop.Name;
            }
            // PersistedViews is not a SettingsListBase but is handled as a settings list type
            var pvAttr = typeof(PersistedViews).GetCustomAttribute<LlmNameAttribute>();
            if (pvAttr != null)
                map[pvAttr.Name] = nameof(PersistedViews);
            return map;
        }

        /// <summary>
        /// Returns the LlmName for a settings list class, or null if the attribute is not present.
        /// </summary>
        public static string GetSettingsListName<T>()
        {
            return typeof(T).GetCustomAttribute<LlmNameAttribute>()?.Name;
        }

        /// <summary>
        /// Resolves a listType parameter that may be either an LlmName or a property name.
        /// LlmName takes priority; falls back to the raw value for backward compatibility.
        /// </summary>
        private string ResolveLlmListType(string listType)
        {
            return LlmNameMap.TryGetValue(listType, out string propName) ? propName : listType;
        }

        private static string[] GetPersistedViewNames(string groupName)
        {
            var persistedViews = Settings.Default.PersistedViews;
            var groups = new[] { PersistedViews.MainGroup, PersistedViews.ExternalToolsGroup };
            if (groupName != null)
            {
                var match = groups.FirstOrDefault(g =>
                    string.Equals(g.Id.Name, groupName, StringComparison.OrdinalIgnoreCase));
                if (match == null)
                {
                    throw new ArgumentException(LlmInstruction.Format(
                        @"Unknown report group: {0}. Valid groups: main, external_tools", groupName));
                }
                groups = new[] { match };
            }
            var names = new List<string>();
            foreach (var group in groups)
                foreach (var viewSpec in persistedViews.GetViewSpecList(group.Id).ViewSpecs)
                    names.Add(viewSpec.Name);
            return names.ToArray();
        }

        private static string GetPersistedViewItem(string itemName)
        {
            var persistedViews = Settings.Default.PersistedViews;
            var viewSpec = persistedViews.GetViewSpecList(PersistedViews.MainGroup.Id).GetView(itemName)
                           ?? persistedViews.GetViewSpecList(PersistedViews.ExternalToolsGroup.Id).GetView(itemName);
            if (viewSpec == null)
                throw new ArgumentException(LlmInstruction.SpaceSeparate(@"View not found:", itemName));
            return SerializeViewSpec(viewSpec);
        }

        private static string SerializeViewSpec(ViewSpec viewSpec)
        {
            var sb = new StringBuilder();
            using (var writer = XmlWriter.Create(sb, new XmlWriterSettings { Indent = true, OmitXmlDeclaration = true }))
            {
                writer.WriteStartElement(@"view");
                viewSpec.WriteXml(writer);
                writer.WriteEndElement();
            }
            return sb.ToString();
        }

        private static string SerializeSettingsItem(object item)
        {
            var xmlSerializable = (IXmlSerializable)item;
            var sb = new StringBuilder();
            using (var writer = XmlWriter.Create(sb, new XmlWriterSettings { Indent = true, OmitXmlDeclaration = true }))
            {
                writer.WriteStartElement(item.GetType().Name);
                xmlSerializable.WriteXml(writer);
                writer.WriteEndElement();
            }
            return sb.ToString();
        }

        private static Type GetSettingsListItemType(Type listType)
        {
            var type = listType;
            while (type != null)
            {
                if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(SettingsListBase<>))
                    return type.GetGenericArguments()[0];
                type = type.BaseType;
            }
            return null;
        }

        private static object DeserializeSettingsItem(Type itemType, string xml)
        {
            if (!xml.TrimStart().StartsWith(@"<"))
            {
                throw new ArgumentException(LlmInstruction.SpaceSeparate(
                    @"Expected XML content but received:",
                    xml.Substring(0, Math.Min(50, xml.Length))));
            }

            using (var reader = XmlReader.Create(new StringReader(xml)))
            {
                reader.MoveToContent();
                var deserialize = itemType.GetMethod(@"Deserialize",
                    BindingFlags.Public | BindingFlags.Static,
                    null, new[] { typeof(XmlReader) }, null);
                if (deserialize == null)
                {
                    throw new InvalidOperationException(LlmInstruction.SpaceSeparate(
                        @"No static Deserialize(XmlReader) method found on:", itemType.Name));
                }
                return deserialize.Invoke(null, new object[] { reader });
            }
        }

        /// <summary>
        /// Request-scoped diagnostic log. When enabled, tool methods can append
        /// timestamped lines that are returned to the caller in the response JSON.
        /// </summary>
        private class ToolLog
        {
            private readonly StringBuilder _sb = new StringBuilder();
            private readonly Stopwatch _stopwatch = Stopwatch.StartNew();

            public void Write(string message)
            {
                _sb.Append(_stopwatch.ElapsedMilliseconds.ToString().PadLeft(6));
                _sb.Append(@" ms  ");
                _sb.AppendLine(message);
            }

            public bool HasContent => _sb.Length > 0;

            public override string ToString()
            {
                return _sb.ToString();
            }
        }

    }
}
