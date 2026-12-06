//
// $Id$
//
//
// Original author: Jay Holman <jay.holman .@. vanderbilt.edu>
//
// Copyright 2011 Vanderbilt University - Nashville, TN 37232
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

using Avalonia;
using Pwiz.Gui;

namespace MSConvertGUI;

internal static class Program
{
    /// <summary>The files and folders given on the command line, gathered from every instance
    /// started within the single-instance timeout.</summary>
    public static IReadOnlyList<string> StartupArgs { get; private set; } = Array.Empty<string>();

    [STAThread]
    public static int Main(string[] args)
    {
        // Before a file dialog can load a shell extension that brings its own older msvcp140.
        Pwiz.Util.Misc.AppLocalCrt.Pin();

        // Hook the vendor SDK assembly resolver before any Reader_* type is touched. The SDK DLLs
        // aren't shipped in the installer; they are downloaded into the user's local data folder
        // on first use.
        Pwiz.Vendor.Common.VendorSdkLoader.RegisterAssemblyResolver();

        // Several files opened at once (an Explorer multi-select "Convert with MSConvertGUI")
        // start several instances; the first collects the others' arguments into one window.
        int exitCode = 0;
        var singleInstanceHandler = new SingleInstanceHandler(Environment.ProcessPath ?? "MSConvertGUI") { Timeout = 200 };
        singleInstanceHandler.Launching += (_, e) =>
        {
            StartupArgs = e.Args;
            ErrorOutputForwarder.Install();
            MSConvertRemoteAccountServices.Initialize();
            exitCode = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        };
        singleInstanceHandler.Connect(args);
        return exitCode;
    }

    /// <summary>Also used by the Avalonia designer and the headless tests.</summary>
    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>()
                         .UsePlatformDetect()
                         .LogToTrace();
    }
}
