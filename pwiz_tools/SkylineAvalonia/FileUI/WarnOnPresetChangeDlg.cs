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

using Avalonia.Controls;
using pwiz.Skyline.Properties;
using Pwiz.Gui.Dialogs;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// As Skyline's WarnOnPresetChangeDlg: warns that a preset may change the pages before the one shown, until the user
/// checks not to be warned again.
/// </summary>
internal sealed class WarnOnPresetChangeDlg : MessageDialog
{
    private readonly CheckBox _dontShowAgain = new() { Content = "Don't show this warning again", Margin = new Avalonia.Thickness(0, 12, 0, 0) };

    private WarnOnPresetChangeDlg()
        : base("Note that changing preset may affect settings on previous pages (for example, FASTA, workflow, modifications).",
            MainWindow.AppName, MessageButtons.OkCancel, MessageResult.Ok)
    {
        DockPanel.SetDock(_dontShowAgain, Avalonia.Controls.Dock.Bottom);
        // Between the buttons, which are docked first, and the message
        ((DockPanel)Content!).Children.Insert(1, _dontShowAgain);
    }

    /// <summary>Whether the user would change the preset, which is not asked once they chose not to be.</summary>
    public static async Task<bool> Confirm(Window owner)
    {
        if (!Settings.Default.WarnOnPresetChange)
            return true;
        var dlg = new WarnOnPresetChangeDlg();
        if (await dlg.ShowMessage(owner) != MessageResult.Ok)
            return false;
        if (dlg._dontShowAgain.IsChecked == true)
            Settings.Default.WarnOnPresetChange = false;
        return true;
    }
}
