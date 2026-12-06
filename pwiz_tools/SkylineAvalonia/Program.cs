/*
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

using Avalonia;
using pwiz.Skyline;
using Pwiz.Util.Misc;

namespace pwiz.SkylineAvalonia;

internal static class Program
{
    /// <summary>Takes the path of a .sky file to open, or nothing.</summary>
    [STAThread]
    public static int Main(string[] args)
    {
        // As SkylineCmd starts: what every run of Skyline needs, with or without its windows.
        AppLocalCrt.Pin();
        CommandLineProgram.InitializeProcess();
        return AppBuilder.Configure<App>()
                         .UsePlatformDetect()
                         .LogToTrace()
                         .StartWithClassicDesktopLifetime(args);
    }
}
