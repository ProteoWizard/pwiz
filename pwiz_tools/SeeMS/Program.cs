/*
 * Original author: Matt Chambers <matt.chambers .@. vanderbilt.edu>
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2009 Vanderbilt University - Nashville, TN 37232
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

using System.Globalization;
using Avalonia;
using Avalonia.Threading;
using Pwiz.Gui;
using Pwiz.Gui.Dialogs;

namespace Pwiz.SeeMS;

internal static class Program
{
    private static readonly object s_logLock = new();
    private static string? s_logPath;

    /// <summary>The arguments of every instance started within the single-instance timeout.</summary>
    public static CommandLine StartupCommandLine { get; private set; } = new();

    [STAThread]
    public static int Main(string[] args)
    {
        // Before a file dialog can load a shell extension that brings its own older msvcp140.
        Pwiz.Util.Misc.AppLocalCrt.Pin();

        // Before any Reader_* type is touched: the vendor SDKs are downloaded on first use.
        Pwiz.Vendor.Common.VendorSdkLoader.RegisterAssemblyResolver();

        int exitCode = 0;
        var singleInstanceHandler = new SingleInstanceHandler(Environment.ProcessPath ?? "seems") { Timeout = 200 };
        singleInstanceHandler.Launching += (_, e) =>
        {
            try
            {
                StartupCommandLine = CommandLine.Parse(e.Args);
            }
            catch (Exception x) when (x is ArgumentException or FormatException or OverflowException)
            {
                Console.Error.WriteLine("Error: " + x.Message);
                exitCode = 1;
                return;
            }
            AppDomain.CurrentDomain.UnhandledException += (_, ue) => Log("Unhandled exception: " + ue.ExceptionObject);
            exitCode = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        };
        singleInstanceHandler.Connect(args);
        // An error in a --test run sets the exit code, which the desktop lifetime does not return.
        return exitCode != 0 ? exitCode : Environment.ExitCode;
    }

    /// <summary>Also used by the Avalonia designer.</summary>
    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>()
                         .UsePlatformDetect()
                         .LogToTrace();
    }

    /// <summary>Appends a line to seems.log beside the program, or in the settings folder if that is read-only.</summary>
    public static void Log(string message)
    {
        lock (s_logLock)
        {
            var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " " + message + Environment.NewLine;
            foreach (var path in s_logPath != null ? new[] { s_logPath } : LogPathCandidates())
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.AppendAllText(path, line);
                    s_logPath = path;
                    return;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // try the next place
                }
            }
        }
    }

    private static string[] LogPathCandidates() => new[]
    {
        Path.Combine(AppContext.BaseDirectory, "seems.log"),
        Path.Combine(Path.GetDirectoryName(AppSettings.DefaultPath)!, "seems.log"),
    };

    /// <summary>Logs an exception and shows it, unless the program is running a <c>--test</c>.</summary>
    public static void HandleException(string context, Exception e)
    {
        Log(context + ": " + e);
        if (StartupCommandLine.TestMode)
        {
            Console.Error.WriteLine(context + ": " + e);
            Environment.ExitCode = 1;
            return;
        }
        Dispatcher.UIThread.Post(async () =>
        {
            var owner = (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            if (owner != null)
                await MessageDialog.ShowAsync(owner, context + ":" + Environment.NewLine + Environment.NewLine + e.Message, "SeeMS");
        });
    }
}
