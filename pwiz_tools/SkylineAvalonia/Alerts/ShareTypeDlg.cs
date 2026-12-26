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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Serialization;
using SkylineResources = pwiz.Skyline.Properties.Resources;

namespace pwiz.SkylineAvalonia.Alerts;

/// <summary>
/// What a shared .sky.zip is to hold, as Skyline's ShareTypeDlg: everything or minimized libraries, the version
/// of Skyline to write the document for, and the results files. Closes with the <see cref="ShareType"/> chosen.
/// </summary>
internal sealed class ShareTypeDlg : Window
{
    private readonly SrmDocument _document;
    private readonly string? _documentFilePath;
    private readonly DocumentFormat? _savedFileFormat;
    private readonly ComboBox _version = new() { Name = "comboSkylineVersion", MinWidth = 260 };
    private readonly RadioButton _complete = new() { Content = "Store everything", GroupName = "ShareType", IsChecked = true };
    private readonly RadioButton _minimal = new() { Content = "Minimize libraries", GroupName = "ShareType" };
    private readonly CheckBox _includeFiles = new() { Content = "Include results files" };
    private readonly Button _chooseFiles = new() { Content = "Choose Files...", IsEnabled = false };
    private readonly TextBlock _fileStatus = new() { Name = "labelFileStatus", TextWrapping = TextWrapping.Wrap };
    private AuxiliaryFiles? _auxiliaryFiles;

    /// <param name="document">The document to share</param>
    /// <param name="documentFilePath">The document's file, or null for one never saved</param>
    /// <param name="savedFileFormat">The format of that file, or null when it is not the document as it is now</param>
    /// <param name="maxSupportedVersion">The latest version to offer</param>
    /// <param name="allowDataSources">False to not offer to include the results files</param>
    public ShareTypeDlg(SrmDocument document, string? documentFilePath, DocumentFormat? savedFileFormat, SkylineVersion maxSupportedVersion,
        bool allowDataSources = true)
    {
        _document = document;
        _documentFilePath = documentFilePath;
        _savedFileFormat = savedFileFormat;
        Title = "Share Skyline Document";
        Width = 400;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var versions = new List<VersionItem>();
        if (savedFileFormat.HasValue && maxSupportedVersion.SrmDocumentVersion.CompareTo(savedFileFormat.Value) >= 0)
        {
            versions.Add(new VersionItem(null, string.Format(SkylineResources.ShareTypeDlg_ShareTypeDlg_Current_saved_file___0__,
                savedFileFormat.Value.GetDescription())));
        }
        versions.AddRange(SkylineVersion.SupportedForSharing().Where(version => version.CompareTo(maxSupportedVersion) <= 0)
            .Select(version => new VersionItem(version, version.ToString())));
        _version.ItemsSource = versions;
        _version.SelectedIndex = 0;

        _includeFiles.IsEnabled = document.Settings.HasResults;
        _includeFiles.IsCheckedChanged += (_, _) => UpdateFiles();
        _chooseFiles.Click += async (_, _) => await ChooseFiles();

        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock
        {
            Text = "This action will create a .zip file containing the Skyline document and supporting files.", TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(new TextBlock { Text = "Skyline file format:" });
        panel.Children.Add(_version);
        panel.Children.Add(_complete);
        panel.Children.Add(_minimal);
        if (allowDataSources)
        {
            var files = new DockPanel();
            DockPanel.SetDock(_chooseFiles, PanelDock.Right);
            files.Children.Add(_chooseFiles);
            files.Children.Add(_includeFiles);
            panel.Children.Add(files);
            panel.Children.Add(_fileStatus);
            UpdateFiles();
        }
        var share = new Button { Content = "_Share", IsDefault = true, MinWidth = 80 };
        share.Click += async (_, _) => await OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(share);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = panel;
    }

    private void UpdateFiles()
    {
        bool includeFiles = _includeFiles.IsChecked == true;
        _chooseFiles.IsEnabled = includeFiles;
        if (includeFiles)
        {
            _auxiliaryFiles ??= new AuxiliaryFiles(_document, _documentFilePath);
            _fileStatus.Text = _auxiliaryFiles.ToString();
        }
        else
        {
            int totalFileCount = _document.Settings.MeasuredResults?.Chromatograms.SelectMany(c => c.MSDataFileInfos).Distinct().Count() ?? 0;
            _fileStatus.Text = AuxiliaryFiles.GetStatusText(0, totalFileCount, 0);
        }
    }

    private async Task ChooseFiles()
    {
        var chosen = await new ShareResultsFilesDlg(_documentFilePath, _auxiliaryFiles!).ShowDialog<AuxiliaryFiles?>(this);
        if (chosen == null)
            return;
        _auxiliaryFiles = chosen;
        if (chosen.IncludeFilesCount > 0)
            UpdateFiles();
        else
            _includeFiles.IsChecked = false;
    }

    private async Task OkDialog()
    {
        var version = ((VersionItem)_version.SelectedItem!).Version;
        var files = _includeFiles.IsChecked == true ? _auxiliaryFiles!.FilesToIncludeInZip.ToArray() : Array.Empty<string>();
        var format = version?.SrmDocumentVersion ?? _savedFileFormat;
        if ((format == null || format < DocumentFormat.SHARE_DATA_FOLDERS) && files.Any(Directory.Exists))
        {
            await MessageDlg.Show(this, SkylineResources.ShareTypeDlg_OkDialog_Including_data_folders_is_not_supported_by_the_currently_selected_version_);
            _version.Focus();
            return;
        }
        Close(new ShareType(_complete.IsChecked == true, version, files));
    }

    /// <summary>A version to share for, or null for the document's file as it is.</summary>
    private sealed record VersionItem(SkylineVersion? Version, string Text)
    {
        public override string ToString() => Text;
    }
}
