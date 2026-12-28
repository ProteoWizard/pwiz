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

namespace pwiz.Skyline.ToolsUI
{
    /// <summary>
    /// Receives JSON-RPC requests over a named pipe, and dispatches each to a new <see cref="JsonToolServer"/>.
    /// </summary>
    public class JsonRpcDispatcher : IDisposable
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

        private const int DISCONNECT_POLL_MILLIS = 200;

        public string PipeName { get { return _pipeName; } }

        /// <summary>
        /// The dispatcher stands alone: it needs no <see cref="ToolService"/> (the legacy BinaryFormatter
        /// service), only the name the two of them derive their pipe names from -- so it can be started by
        /// itself, before the main window exists (see Program.StartToolService).
        /// </summary>
        public JsonRpcDispatcher(string toolServiceName)
        {
            _pipeName = JsonToolConstants.GetJsonPipeName(toolServiceName);
            _serverThread = new Thread(ServerLoop) { IsBackground = true };

            // Build method dictionary from IJsonToolService interface, mapped to
            // implementations on JsonToolServer. Supports typed parameters and return values.
            _methods = typeof(IJsonToolService).GetMethods()
                .ToDictionary(m => m.Name, m => typeof(JsonToolServer).GetMethod(m.Name,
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
                return ProgramContext.FunctionalTest ||
                       process.ProcessName.StartsWith(@"Skyline", StringComparison.OrdinalIgnoreCase);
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

        private void ServeConnection(NamedPipeServerStream pipe)
        {
            using (pipe)
            {
                while (pipe.IsConnected && !_stopping)
                {
                    try
                    {
                        var requestBytes = ReadAllBytes(pipe);
                        // The server may have stopped while this was waiting for a request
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

        /// <summary>
        /// Calls the method which the request asks for, on a <see cref="JsonToolServer"/> of its own, and returns the
        /// response. An error is a response too.
        /// </summary>
        public string HandleRequest(byte[] requestBytes, CancellationToken cancellationToken)
        {
            int id = 0;
            JsonToolServer.ToolLog log = null;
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
                    log = new JsonToolServer.ToolLog();

                var toolServer = new JsonToolServer(this, cancellationToken, log);
                object result = Dispatch(toolServer, request.Method, args);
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

        private object Dispatch(JsonToolServer toolServer, string method, JToken[] args)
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

            return methodInfo.Invoke(toolServer, invokeArgs);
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

        private static string SerializeResult(object result, int id, JsonToolServer.ToolLog log)
        {
            var response = new JsonRpcResponse
            {
                Result = result,
                Id = id,
                Log = GetLogText(log),
            };
            return JsonConvert.SerializeObject(response, _snakeCaseSettings);
        }

        private static string SerializeError(Exception ex, int id, int code, JsonToolServer.ToolLog log)
        {
            var response = new JsonRpcResponse
            {
                Error = new JsonRpcError { Code = code, Message = ex.Message },
                Id = id,
                Log = GetLogText(log),
            };
            return JsonConvert.SerializeObject(response);
        }

        private static string GetLogText(JsonToolServer.ToolLog log)
        {
            return log?.HasContent == true ? log.ToString() : null;
        }

        private static int GetErrorCode(Exception ex)
        {
            if (ex is JsonRpcException rpcEx)
                return rpcEx.Code;
            if (ex is ArgumentException || ex is FormatException)
                return JsonToolConstants.ERROR_INVALID_PARAMS;
            if (ex is OperationCanceledException)
                return JsonToolConstants.ERROR_CANCELLED;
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
    }
}
