//
// $Id$
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
// http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.
//
// The Original Code is the IDPicker project.
//
// The Initial Developer of the Original Code is Matt Chambers.
//
// Copyright 2011 Vanderbilt University
//
// Contributor(s):
//

using System.Globalization;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace Pwiz.Gui;

/// <summary>
/// A handler for an application to consolidate arguments from multiple instances
/// (within a Timeout period) into a single instance.
/// </summary>
public sealed class SingleInstanceHandler
{
    private readonly string _ipcMutexName;
    private readonly string _ipcNamedPipeName;

    /// <summary>
    /// Occurs when the Timeout period has elapsed: the single instance is launched with the consolidated argument list.
    /// </summary>
    public event EventHandler<SingleInstanceEventArgs>? Launching;

    /// <summary>
    /// Time to wait in milliseconds for additional instances to add their arguments to the first instance's.
    /// </summary>
    public int Timeout { get; set; } = 500;

    /// <param name="uniqueID">A unique string for the application.</param>
    public SingleInstanceHandler(string uniqueID)
    {
        // string.GetHashCode is randomized per process on .NET Core, so names derived from it would
        // differ between instances; a SHA256 of the id is the same in every process.
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(uniqueID));
        _ipcMutexName = new Guid(hash.AsSpan(0, 16)).ToString();
        _ipcNamedPipeName = new Guid(hash.AsSpan(16, 16)).ToString();
    }

    /// <summary>
    /// Launch a new instance using 'args' or consolidate 'args' into a recent instance.
    /// </summary>
    public void Connect(string[] args)
    {
        if (Launching == null)
            return;

        using var ipcMutex = new Mutex(false, _ipcMutexName);
        if (ipcMutex.WaitOne(0))
        {
            var accumulatedArgs = WaitForAdditionalInstances(args);
            ipcMutex.ReleaseMutex();
            Launching(this, new SingleInstanceEventArgs(accumulatedArgs));
        }
        else
        {
            SendArgsToExistingInstance(args);
        }
    }

    private string[] WaitForAdditionalInstances(string[] args)
    {
        var accumulatedArgs = new List<string>(args);
        while (true)
        {
            using var pipeServer = new NamedPipeServerStream(_ipcNamedPipeName, PipeDirection.In,
                NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            using var timeout = new CancellationTokenSource(Timeout);
            try
            {
                pipeServer.WaitForConnectionAsync(timeout.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                return accumulatedArgs.ToArray();
            }

            using var reader = new StreamReader(pipeServer, Encoding.UTF8);
            int length = Convert.ToInt32(reader.ReadLine(), CultureInfo.InvariantCulture);
            for (int i = 0; i < length; ++i)
            {
                var arg = reader.ReadLine();
                if (arg != null)
                    accumulatedArgs.Add(arg);
            }
        }
    }

    private void SendArgsToExistingInstance(string[] args)
    {
        using var pipeClient = new NamedPipeClientStream(".", _ipcNamedPipeName, PipeDirection.Out);
        try
        {
            pipeClient.Connect(Timeout);
        }
        catch (TimeoutException)
        {
            // The instance holding the mutex has already stopped listening; launch on our own.
            Launching?.Invoke(this, new SingleInstanceEventArgs(args));
            return;
        }

        var sb = new StringBuilder();
        sb.Append(args.Length.ToString(CultureInfo.InvariantCulture)).Append('\n');
        foreach (string arg in args)
            sb.Append(arg).Append('\n');
        byte[] buffer = Encoding.UTF8.GetBytes(sb.ToString());
        pipeClient.Write(buffer, 0, buffer.Length);
    }
}

/// <summary>
/// Stores the consolidated argument list from one or more instances of an application.
/// </summary>
public sealed class SingleInstanceEventArgs : EventArgs
{
    /// <summary>Arguments for the instance that is launching.</summary>
    public SingleInstanceEventArgs(string[] args) { Args = args; }

    /// <summary>
    /// The consolidated argument list from one or more instances of an application.
    /// </summary>
    public IReadOnlyList<string> Args { get; }
}
