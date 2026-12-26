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
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Add Spectral Library, as Skyline's AddIrtSpectralLibrary: a library named in the user's settings, or a library
/// file, whose retention times the iRT calculator adds. Closes with the library, or null when cancelled.
/// </summary>
internal class AddIrtSpectralLibrary : Window
{
    private readonly RadioButton _radioSettings = new() { Content = "A named spectral library:", GroupName = "source", IsChecked = true };
    private readonly ComboBox _library = new() { MinWidth = 300 };
    private readonly RadioButton _radioFile = new() { Content = "A spectral library file:", GroupName = "source" };
    private readonly TextBox _filePath = new() { MinWidth = 300, IsEnabled = false };
    private readonly Button _browse = new() { Content = "Browse...", IsEnabled = false };

    public AddIrtSpectralLibrary(IEnumerable<LibrarySpec> librarySpecs)
        : this(librarySpecs, "Add Spectral Library", "Import peptide retention times from:")
    {
    }

    protected AddIrtSpectralLibrary(IEnumerable<LibrarySpec> librarySpecs, string title, string prompt)
    {
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _library.ItemsSource = librarySpecs.ToList();
        _radioSettings.IsCheckedChanged += (_, _) => SourceChanged();
        _radioFile.IsCheckedChanged += (_, _) => SourceChanged();
        _browse.Click += (_, _) => BrowseFile();

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock { Text = prompt });
        fields.Children.Add(_radioSettings);
        fields.Children.Add(new TextBlock { Text = "Library name:", Margin = new Thickness(20, 0, 0, 0) });
        _library.Margin = new Thickness(20, 0, 0, 0);
        fields.Children.Add(_library);
        fields.Children.Add(_radioFile);
        fields.Children.Add(new TextBlock { Text = "File path:", Margin = new Thickness(20, 0, 0, 0) });
        var file = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(20, 0, 0, 0) };
        file.Children.Add(_filePath);
        file.Children.Add(_browse);
        fields.Children.Add(file);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(fields);
        Content = panel;
    }

    /// <summary>Asks for the library file, for Browse.</summary>
    public FileDialogs FileDialogs { get; set; } = new();

    protected ComboBox LibraryChoices => _library;

    private bool IsFileSource => _radioFile.IsChecked == true;

    // As AddIrtSpectralLibrary.SourceChanged: the library list for a named library, the file path for a file
    private void SourceChanged()
    {
        _library.IsEnabled = !IsFileSource;
        _filePath.IsEnabled = _browse.IsEnabled = IsFileSource;
        if (IsFileSource)
            _library.SelectedIndex = -1;
        else
            _filePath.Text = string.Empty;
    }

    // As AddIrtSpectralLibrary.Library: a file is read as the kind of library its extension names
    private LibrarySpec? Library
    {
        get
        {
            if (!IsFileSource)
                return _library.SelectedItem as LibrarySpec;
            string path = _filePath.Text ?? string.Empty;
            string ext = Path.GetExtension(path);
            if (ext == SpectrastSpec.EXT)
                return new SpectrastSpec(@"__internal__", path);
            if (ext == ChromatogramLibrarySpec.EXT)
                return new ChromatogramLibrarySpec(@"__internal__", path);
            return new BiblioSpecLiteSpec(@"__internal__", path);
        }
    }

    private void BrowseFile()
    {
        FileDialogs.ShowOpenFileDialog(this, new FileDialogOptions
        {
            Title = "Open Spectral Library",
            DefaultExt = BiblioSpecLiteSpec.EXT,
            Filter = TextUtil.FileDialogFiltersAll(TextUtil.FileDialogFilter("Spectral Libraries",
                BiblioSpecLiteSpec.EXT, ChromatogramLibrarySpec.EXT, SpectrastSpec.EXT)),
        }).ContinueWith(task =>
        {
            if (task.IsCompletedSuccessfully && task.Result is { } path)
                _filePath.Text = path;
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>What is wrong with a library file of this type for the purpose of the dialog, or null when nothing is.</summary>
    protected virtual string? ValidateLibraryType(string path)
    {
        if (path.EndsWith(BiblioSpecLiteSpec.EXT) || path.EndsWith(ChromatogramLibrarySpec.EXT) || path.EndsWith(SpectrastSpec.EXT))
            return null;
        return TextUtil.LineSeparate(string.Format(CultureInfo.CurrentCulture, "The file {0} is not a BiblioSpec or Chromatogram library.", path),
            "Only BiblioSpec and Chromatogram libraries contain enough retention time information to support this operation.");
    }

    /// <summary>As AddIrtSpectralLibrary.OkDialog: a file must be an existing, non-redundant BiblioSpec, chromatogram or SpectraST library.</summary>
    private void OkDialog()
    {
        if (IsFileSource)
        {
            string path = _filePath.Text ?? string.Empty;
            string? message = null;
            if (string.IsNullOrEmpty(path))
                message = "Please specify a path to an existing spectral library.";
            else if (path.EndsWith(BiblioSpecLiteSpec.EXT_REDUNDANT))
                message = TextUtil.LineSeparate(string.Format(CultureInfo.CurrentCulture, "The file {0} appears to be a redundant library.", path),
                    "Please choose a non-redundant library.");
            else if (ValidateLibraryType(path) is { } typeMessage)
                message = typeMessage;
            else if (!File.Exists(path))
                message = TextUtil.LineSeparate(string.Format(CultureInfo.CurrentCulture, "The file {0} does not exist.", path),
                    "Please specify a path to an existing spectral library.");
            if (message != null)
            {
                _filePath.Focus();
                _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
                return;
            }
        }
        var library = Library;
        if (library == null)
        {
            _ = MessageDialog.ShowAsync(this, "Please choose the library you would like to add.", MainWindow.AppName);
            return;
        }
        Close(library);
    }
}
