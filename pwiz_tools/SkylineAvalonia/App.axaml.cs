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
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Alerts;

namespace pwiz.SkylineAvalonia;

internal sealed class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        // The name of the application menu macOS shows, Avalonia Application otherwise
        Name = MainWindow.AppName;
        // An application menu of Skyline's own, so the one Avalonia adds, with About Avalonia, is not
        // shown. macOS adds Services, Hide and Quit to it.
        NativeMenu.SetMenu(this, new NativeMenu());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var mainWindow = new MainWindow(desktop.Args?.FirstOrDefault());
            new UnhandledErrorHandler
            {
                GetOwner = () => mainWindow,
                GetDocument = () => mainWindow.State?.Document,
            }.Install();
            // As Program.Main of Skyline, which shows it unless it is told what to open
            if (desktop.Args?.Length is null or 0 && Settings.Default.ShowStartupForm)
                mainWindow.Opened += (_, _) => _ = mainWindow.ShowStartPage();
            mainWindow.Opened += (_, _) => mainWindow.CheckForToolUpdates();
            desktop.MainWindow = mainWindow;
        }
        base.OnFrameworkInitializationCompleted();
    }
}
