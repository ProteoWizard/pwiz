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
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Lib.ChromLib;
using pwiz.Skyline.Model.Lib.Midas;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Defines a spectral library, as Skyline's EditLibraryDlg (Edit Library): its name and the path of its file,
/// which Browse can choose, and whether its explicit peak bounds are used. Closing with OK gives the library;
/// Cancel gives null. The links to public libraries are not here, and a chromatogram library is not loaded to
/// offer its iRT values.
/// </summary>
internal sealed class EditLibraryDlg : Window
{
    private readonly LibrarySpec? _original;
    private readonly IReadOnlyList<LibrarySpec> _existing;

    private readonly TextBox _name = new() { Width = 360 };
    private readonly TextBox _path = new() { Width = 280 };
    private readonly CheckBox _useExplicitPeakBounds = new() { Content = "Use explicit peak bounds", IsChecked = true };

    public EditLibraryDlg(LibrarySpec? librarySpec, IEnumerable<LibrarySpec> existing)
    {
        _original = librarySpec;
        _existing = existing.ToList();
        Title = "Edit Library";
        Width = 400;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        if (librarySpec != null)
        {
            _name.Text = librarySpec.Name;
            _path.Text = librarySpec.FilePath;
            _useExplicitPeakBounds.IsChecked = librarySpec.UseExplicitPeakBounds;
        }

        var browse = new Button { Content = "Browse...", MinWidth = 70 };
        browse.Click += (_, _) => Browse();
        var pathRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        pathRow.Children.Add(_path);
        pathRow.Children.Add(browse);

        var fields = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        fields.Children.Add(new TextBlock { Text = "Name:" });
        fields.Children.Add(_name);
        fields.Children.Add(new TextBlock { Text = "Path:", Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(pathRow);
        _useExplicitPeakBounds.Margin = new Thickness(0, 8, 0, 0);
        fields.Children.Add(_useExplicitPeakBounds);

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

    /// <summary>Asks for the library file.</summary>
    public FileDialogs FileDialogs { get; set; } = new();

    /// <summary>As EditLibraryDlg.GetLibraryPath: asks for one of the spectral library files Skyline reads.</summary>
    public static Task<string?> AskLibraryPath(Window owner, FileDialogs fileDialogs)
    {
        return fileDialogs.ShowOpenFileDialog(owner, new FileDialogOptions
        {
            DefaultExt = BiblioSpecLibSpec.EXT,
            Filter = TextUtil.FileDialogFiltersAll(
                TextUtil.FileDialogFilter("Spectral Libraries", BiblioSpecLiteSpec.EXT, ChromatogramLibrarySpec.EXT,
                    XHunterLibSpec.EXT, NistLibSpec.EXT, SpectrastSpec.EXT, MidasLibSpec.EXT, EncyclopeDiaSpec.EXT),
                TextUtil.FileDialogFilter("Legacy Libraries", BiblioSpecLibSpec.EXT)),
        });
    }

    /// <summary>As EditLibraryDlg.ValidateLibraryPath: why the path cannot be that of a library, or null.</summary>
    public static string? GetLibraryPathError(string path)
    {
        if (!File.Exists(path))
        {
            return string.Format(CultureInfo.CurrentCulture,
                Directory.Exists(path) ? "The path {0} is a directory." : "The file {0} does not exist.", path);
        }
        if (path.EndsWith(BiblioSpecLiteSpec.EXT_REDUNDANT))
        {
            return string.Format(CultureInfo.CurrentCulture, "The file {0} appears to be a redundant library.", path) +
                   Environment.NewLine + "Please choose a non-redundant library.";
        }
        return null;
    }

    private void Browse()
    {
        AskLibraryPath(this, FileDialogs).ContinueWith(task =>
        {
            if (task.Result == null)
                return;
            _path.Text = task.Result;
            if (string.IsNullOrEmpty(_name.Text))
                _name.Text = Path.GetFileNameWithoutExtension(task.Result);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void OkDialog()
    {
        string name = _name.Text?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            ShowError("Name cannot be empty.", _name);
            return;
        }
        // The library being edited may keep its name, but no other library's
        if ((_original == null || !Equals(name, _original.Name)) && _existing.Any(spec => Equals(name, spec.Name)))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "The library {0} already exists.", name), _name);
            return;
        }
        string path = _path.Text?.Trim() ?? string.Empty;
        if (GetLibraryPathError(path) is { } error)
        {
            ShowError(error, _path);
            return;
        }
        var librarySpec = LibrarySpec.CreateFromPath(name, path);
        if (librarySpec == null)
        {
            ShowError(string.Format(CultureInfo.CurrentCulture,
                "The file {0} is not a supported spectral library file format.", path), _path);
            return;
        }
        Close(librarySpec.ChangeUseExplicitPeakBounds(_useExplicitPeakBounds.IsChecked == true));
    }

    private void ShowError(string message, Control control)
    {
        control.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }
}
