/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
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

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Util.Extensions;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Names a background proteome, as Skyline's BuildBackgroundProteomeDlg (Edit Background Proteome): its name and
/// its proteome file, which Open... chooses. Closing with OK gives the background proteome; Cancel gives null.
/// Making a new proteome file from FASTA files, Skyline's Create... and Add File..., is not here.
/// </summary>
internal sealed class BuildBackgroundProteomeDlg : Window
{
    private const string EXT_PROTDB = ".protdb";

    private readonly BackgroundProteomeSpec? _original;
    private readonly IReadOnlyList<BackgroundProteomeSpec> _existing;

    private readonly TextBox _name = new() { Width = 360 };
    private readonly TextBox _path = new() { Width = 280 };

    public BuildBackgroundProteomeDlg(BackgroundProteomeSpec? spec, IEnumerable<BackgroundProteomeSpec> existing)
    {
        _original = spec;
        _existing = existing.ToList();
        Title = "Edit Background Proteome";
        Width = 400;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        if (spec != null)
        {
            _name.Text = spec.Name;
            _path.Text = spec.DatabasePath;
        }

        var open = new Button { Content = "Open...", MinWidth = 70 };
        open.Click += (_, _) => Open();
        var pathRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        pathRow.Children.Add(_path);
        pathRow.Children.Add(open);

        var fields = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        fields.Children.Add(new TextBlock { Text = "Name:" });
        fields.Children.Add(_name);
        fields.Children.Add(new TextBlock { Text = "Proteome file:", Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(pathRow);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel();
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(fields);
        Content = panel;
    }

    /// <summary>Asks for the proteome file.</summary>
    public FileDialogs FileDialogs { get; set; } = new();

    private void Open()
    {
        FileDialogs.ShowOpenFileDialog(this, new FileDialogOptions
        {
            DefaultExt = EXT_PROTDB,
            Filter = TextUtil.FileDialogFiltersAll(TextUtil.FileDialogFilter("Proteome File", EXT_PROTDB)),
        }).ContinueWith(task =>
        {
            if (task.Result == null)
                return;
            _path.Text = task.Result;
            if (string.IsNullOrEmpty(_name.Text))
                _name.Text = Path.GetFileNameWithoutExtension(task.Result);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // As BuildBackgroundProteomeDlg.OkDialog for a proteome file that exists
    private void OkDialog()
    {
        string name = _name.Text?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            ShowError("Name cannot be empty.", _name);
            return;
        }
        if ((_original == null || !Equals(name, _original.Name)) && _existing.Any(spec => Equals(name, spec.Name)))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "The background proteome {0} already exists.", name), _name);
            return;
        }
        string path = _path.Text?.Trim() ?? string.Empty;
        if (path.Length == 0)
        {
            ShowError("You must specify a proteome file.", _path);
            return;
        }
        if (!Path.IsPathRooted(path) || path != Path.GetFullPath(path))
        {
            ShowError("Please specify a full path to the proteome file.", _path);
            return;
        }
        if (!File.Exists(path))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "The proteome file {0} does not exist.", path), _path);
            return;
        }
        var spec = new BackgroundProteomeSpec(name, path);
        if (new BackgroundProteome(spec).DatabaseInvalid)
        {
            ShowError("The proteome file is not valid." + Environment.NewLine +
                      "Choose a valid proteome file.", _path);
            return;
        }
        Close(spec);
    }

    private void ShowError(string message, Control control)
    {
        control.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }
}
