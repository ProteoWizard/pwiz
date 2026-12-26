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
using pwiz.Common.SystemUtil.PInvoke;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using SkylineTool;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using JSON_RPC = SkylineTool.JsonToolConstants.JSON_RPC;

namespace pwiz.Skyline.Model.Tools
{
    /// <summary>
    /// Receives JSON-RPC requests over a named pipe, and dispatches each to a new <see cref="JsonToolService"/>. A Skyline
    /// user interface derives from this to create the service which drives its windows.
    /// </summary>
    public abstract class JsonRpcDispatcherBase : IDisposable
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
        // Null until the pipe has been created
        private volatile string _pipeAddress;
        private NamedPipeServerStream _firstPipe;
        private readonly Thread _serverThread;
        private readonly Dictionary<string, MethodInfo> _methods;
        private volatile bool _stopping;

        // The requests which have not been answered yet. Lock _unansweredLock to use this.
        private int _unansweredCount;
        private readonly object _unansweredLock = new object();

        private const int DISCONNECT_POLL_MILLIS = 200;

        public string PipeName { get { return _pipeName; } }

        /// <summary>
        /// The dispatcher needs only the name the legacy tool service and it derive their pipe names from, so it can
        /// be started before any window exists.
        /// </summary>
        /// <param name="toolServiceName">Name which the name of the pipe is made from</param>
        /// <param name="toolServiceType">The type which <see cref="CreateToolService"/> returns, whose public methods
        /// implement <see cref="IJsonToolService"/></param>
        protected JsonRpcDispatcherBase(string toolServiceName, Type toolServiceType)
        {
            _pipeName = JsonToolConstants.GetJsonPipeName(toolServiceName);
            _serverThread = new Thread(ServerLoop) { IsBackground = true };

            // Build method dictionary from IJsonToolService interface, mapped to
            // implementations on the tool service. Supports typed parameters and return values.
            _methods = typeof(IJsonToolService).GetMethods()
                .ToDictionary(m => m.Name, m => toolServiceType.GetMethod(m.Name,
                    m.GetParameters().Select(p => p.ParameterType).ToArray()));
        }

        /// <summary>
        /// Creates the object which handles one request.
        /// </summary>
        /// <param name="cancellationToken">Cancelled when nobody is waiting for the response any more</param>
        /// <param name="log">Where to write diagnostics, or null if the request did not ask for them</param>
        protected abstract JsonToolService CreateToolService(CancellationToken cancellationToken, JsonToolService.ToolLog log);

        /// <summary>
        /// Creates the pipe before returning, so <see cref="WriteConnectionInfo"/> after it knows whether
        /// there is one. If no pipe can be created, says why on the error output and serves nothing.
        /// </summary>
        public void Start()
        {
            try
            {
                _firstPipe = JsonPipeMessages.CreateFirstServerStream(_pipeName, out string pipeAddress);
                _pipeAddress = pipeAddress;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message); // Purposely using Console here
                return;
            }
            _serverThread.Start();
        }

        /// <summary>
        /// Waits until every request being served has had its response written: a request that closes Skyline, like
        /// dismissing its save-changes prompt, still gets its answer before the process ends. Returns false if that
        /// takes longer than the timeout.
        /// </summary>
        public bool WaitForResponsesSent(int timeoutMillis)
        {
            var stopwatch = Stopwatch.StartNew();
            lock (_unansweredLock)
            {
                while (_unansweredCount > 0)
                {
                    int remaining = timeoutMillis - (int) stopwatch.ElapsedMilliseconds;
                    if (remaining <= 0 || !Monitor.Wait(_unansweredLock, remaining))
                        return _unansweredCount == 0;
                }
                return true;
            }
        }

        public void Dispose()
        {
            _stopping = true;
            // Connect to unblock WaitForConnection, then close
            if (_pipeAddress != null)
            {
                try
                {
                    using var client = new NamedPipeClientStream(@".", _pipeAddress, PipeDirection.InOut);
                    client.Connect(500);
                }
                catch
                {
                    // Expected when shutting down
                }
            }
            DeleteConnectionInfo();
        }

        public void WriteConnectionInfo()
        {
            if (_pipeAddress == null)
                return; // No pipe for a connection to use; Start said why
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
                JsonConvert.SerializeObject(info, Formatting.Indented));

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
                // "dotnet" is Skyline started as "dotnet SkylineAvalonia.dll", as it is on a platform its
                // build made no executable for
                return ProgramContext.FunctionalTest ||
                       process.ProcessName.StartsWith(@"Skyline", StringComparison.OrdinalIgnoreCase) ||
                       process.ProcessName.Equals(@"dotnet", StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        /// <summary>
        /// Accepts connections and serves each on its own thread, so that a client which is waiting for a long call does not
        /// keep other clients out.
        /// </summary>
        private void ServerLoop()
        {
            var pipe = _firstPipe;
            _firstPipe = null;
            while (!_stopping)
            {
                NamedPipeServerStream connectedPipe = null;
                try
                {
                    pipe ??= JsonPipeMessages.CreateServerStream(_pipeAddress);
                    pipe.WaitForConnection();
                    connectedPipe = pipe;
                    pipe = null;
                    if (_stopping)
                    {
                        connectedPipe.Dispose();
                        break;
                    }

                    // Elsewhere than Windows the pipe is a Unix domain socket, which stops listening when its last
                    // server instance is disposed. So the next instance has to exist before this connection can end.
                    pipe = JsonPipeMessages.CreateServerStream(_pipeAddress);
                }
                catch (Exception)
                {
                    pipe?.Dispose();
                    pipe = null;
                    if (!_stopping)
                        Thread.Sleep(100); // Brief pause before retrying
                }

                if (connectedPipe != null)
                    StartServingConnection(connectedPipe);
            }
            pipe?.Dispose();
        }

        private void StartServingConnection(NamedPipeServerStream pipe)
        {
            new Thread(() => ServeConnection(pipe))
            {
                Name = @"JsonToolServerConnection-" + _pipeName,
                IsBackground = true
            }.Start();
        }

        private void ServeConnection(NamedPipeServerStream pipe)
        {
            using (pipe)
            {
                while (pipe.IsConnected && !_stopping)
                {
                    try
                    {
                        var requestBytes = JsonPipeMessages.Read(pipe, CancellationToken.None);
                        // The server may have stopped while this was waiting for a request
                        if (requestBytes.Length == 0 || _stopping)
                            break;

                        ServeRequest(pipe, requestBytes);
                    }
                    catch (Exception)
                    {
                        break; // Client disconnected, or the pipe broke: either way this connection is done
                    }
                }
            }
        }

        private void ServeRequest(NamedPipeServerStream pipe, byte[] requestBytes)
        {
            lock (_unansweredLock)
            {
                _unansweredCount++;
            }
            try
            {
                var responseJson = HandleRequestWatchingForDisconnect(pipe, requestBytes);
                JsonPipeMessages.Write(pipe, Encoding.UTF8.GetBytes(responseJson));
            }
            finally
            {
                lock (_unansweredLock)
                {
                    _unansweredCount--;
                    Monitor.PulseAll(_unansweredLock);
                }
            }
        }

        /// <summary>
        /// Serves one request, and abandons waiting for it if the client disconnects.
        /// </summary>
        private string HandleRequestWatchingForDisconnect(NamedPipeServerStream pipe, byte[] requestBytes)
        {
            using var cancellation = new CancellationTokenSource();
            var watchdog = new Thread(() => WatchForDisconnect(pipe, cancellation))
            {
                Name = @"JsonToolServerDisconnectWatchdog-" + _pipeName,
                IsBackground = true
            };
            watchdog.Start();
            try
            {
                return HandleRequest(requestBytes, cancellation.Token);
            }
            finally
            {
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
        // happens.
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
        // NamedPipeServerStream.IsConnected does not detect a disconnect without I/O, so on Windows peek the pipe --
        // PeekNamedPipe returns false once the client has closed its end. Elsewhere there is no peek, and IsConnected is
        // the best there is.
        private static bool IsClientConnected(NamedPipeServerStream pipe)
        {
            try
            {
                if (!pipe.IsConnected)
                    return false;
                if (!OperatingSystem.IsWindows())
                    return true;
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

        /// <summary>
        /// Calls the method which the request asks for, on a <see cref="JsonToolService"/> of its own, and returns the
        /// response. An error is a response too.
        /// </summary>
        public string HandleRequest(byte[] requestBytes, CancellationToken cancellationToken)
        {
            int id = 0;
            JsonToolService.ToolLog log = null;
            try
            {
                string json = Encoding.UTF8.GetString(requestBytes);
                var request = JsonConvert.DeserializeObject<JsonRpcRequest>(json);
                if (request?.Method == null)
                {
                    return SerializeError(
                        new JsonRpcException(JsonToolConstants.ERROR_INVALID_REQUEST,
                            @"Invalid JSON-RPC request: missing method"),
                        id, JsonToolConstants.ERROR_INVALID_REQUEST, null);
                }
                id = request.Id;
                JToken[] args = request.Params ?? Array.Empty<JToken>();

                if (request.Log)
                    log = new JsonToolService.ToolLog();

                var toolService = CreateToolService(cancellationToken, log);
                object result = Dispatch(toolService, request.Method, args);
                return SerializeResult(result, id, log);
            }
            catch (JsonReaderException ex)
            {
                return SerializeError(ex, id, JsonToolConstants.ERROR_PARSE, log);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                return SerializeError(ex.InnerException, id, GetErrorCode(ex.InnerException), log);
            }
            catch (Exception ex)
            {
                return SerializeError(ex, id, GetErrorCode(ex), log);
            }
        }

        public string HandleRequest(JObject request)
        {
            return HandleRequest(Encoding.UTF8.GetBytes(request.ToString()), CancellationToken.None);
        }

        private object Dispatch(JsonToolService toolService, string method, JToken[] args)
        {
            if (!_methods.TryGetValue(method, out var methodInfo) || methodInfo == null)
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

            return methodInfo.Invoke(toolService, invokeArgs);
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

        private static string SerializeResult(object result, int id, JsonToolService.ToolLog log)
        {
            var response = new JsonRpcResponse
            {
                Result = result,
                Id = id,
                Log = GetLogText(log),
            };
            return JsonConvert.SerializeObject(response, _snakeCaseSettings);
        }

        private static string SerializeError(Exception ex, int id, int code, JsonToolService.ToolLog log)
        {
            var response = new JsonRpcResponse
            {
                Error = new JsonRpcError { Code = code, Message = ex.Message },
                Id = id,
                Log = GetLogText(log),
            };
            return JsonConvert.SerializeObject(response);
        }

        private static string GetLogText(JsonToolService.ToolLog log)
        {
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
    }
}
