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

using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Pwiz.Gui.Dialogs;
using pwiz.Common.SystemUtil;
using pwiz.ProteomeDatabase.API;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Names a background proteome, as Skyline's BuildBackgroundProteomeDlg (Edit Background Proteome): its name and
/// its proteome file, which Open... chooses or Create... makes empty. Add File... adds the proteins of a FASTA file
/// to the proteome file, on another thread. Choosing a FASTA file with Open... or Create... makes a proteome file
/// beside it and adds its proteins. Closing with OK gives the background proteome; Cancel gives null.
/// </summary>
internal sealed class BuildBackgroundProteomeDlg : Window
{
    private readonly BackgroundProteomeSpec? _original;
    private readonly IReadOnlyList<BackgroundProteomeSpec> _existing;

    private readonly TextBox _name = new() { Width = 360 };
    private readonly TextBox _path = new() { Width = 200 };
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Width = 360 };
    private readonly ObservableCollection<string> _fastaFiles = new();
    private readonly ListBox _fastaList = new() { Height = 80, Width = 280 };
    private readonly Button _addFastaFile = new() { Content = "Add File...", MinWidth = 70, VerticalAlignment = VerticalAlignment.Top };
    private readonly Button _ok = new() { Content = "OK", IsDefault = true, MinWidth = 80 };
    private bool _adding;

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
        _name.TextChanged += (_, _) => NameChanged();
        _path.TextChanged += (_, _) =>
        {
            _fastaFiles.Clear();
            RefreshStatus();
        };
        _fastaList.ItemsSource = _fastaFiles;

        var open = new Button { Content = "Open...", MinWidth = 70 };
        open.Click += (_, _) => Open();
        var create = new Button { Content = "Create...", MinWidth = 70 };
        create.Click += (_, _) => Create();
        var pathRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        pathRow.Children.Add(_path);
        pathRow.Children.Add(open);
        pathRow.Children.Add(create);

        _addFastaFile.Click += (_, _) => AddFastaFile();
        var fastaRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        fastaRow.Children.Add(_fastaList);
        fastaRow.Children.Add(_addFastaFile);

        var fields = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        fields.Children.Add(new TextBlock { Text = "Name:" });
        fields.Children.Add(_name);
        fields.Children.Add(new TextBlock { Text = "Proteome file:", Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(pathRow);
        fields.Children.Add(_status);
        fields.Children.Add(new TextBlock { Text = "FASTA files:", Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(fastaRow);

        _ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(_ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel();
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(fields);
        Content = panel;
        RefreshStatus();
    }

    /// <summary>Asks for the proteome and FASTA files.</summary>
    public FileDialogs FileDialogs { get; set; } = new();

    private static string FilterProtDb => TextUtil.FileDialogFilter("Proteome File", ProteomeDb.EXT_PROTDB);

    private void Open()
    {
        FileDialogs.ShowOpenFileDialog(this, new FileDialogOptions
        {
            Title = "Open Background Proteome",
            DefaultExt = ProteomeDb.EXT_PROTDB,
            Filter = TextUtil.FileDialogFiltersAll(FilterProtDb),
        }).ContinueWith(task =>
        {
            if (task.Result == null)
                return;
            string fileName = task.Result;
            if (IsFastaFile(fileName))
            {
                CreateWithFasta(fileName);
                return;
            }
            _path.Text = fileName;
            if (string.IsNullOrEmpty(_name.Text))
                _name.Text = Path.GetFileNameWithoutExtension(fileName);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void Create()
    {
        FileDialogs.ShowSaveFileDialog(this, new FileDialogOptions
        {
            Title = "Create Background Proteome",
            DefaultExt = ProteomeDb.EXT_PROTDB,
            Filter = TextUtil.FileDialogFilters(FilterProtDb),
            CheckFileExists = false,
        }).ContinueWith(task =>
        {
            if (task.Result == null)
                return;
            if (IsFastaFile(task.Result))
                CreateWithFasta(task.Result);
            else
                CreateDb(task.Result);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // A proteome file beside the FASTA file, with its proteins
    private void CreateWithFasta(string fastaFilePath)
    {
        if (CreateDb(Path.ChangeExtension(fastaFilePath, ProteomeDb.EXT_PROTDB)))
            AddFastaFile(fastaFilePath);
    }

    /// <summary>
    /// As BuildBackgroundProteomeDlg.IsFastaFile: 5 non-empty lines that each start with '&gt;' or a letter.
    /// </summary>
    private static bool IsFastaFile(string fileName)
    {
        try
        {
            if (!File.Exists(fileName))
                return false;
            int linesRead = 0;
            foreach (var line in File.ReadLines(fileName))
            {
                if (line.Length == 0)
                    continue;
                char startChar = line[0];
                if (startChar != '>' && !char.IsLetter(startChar))
                    return false;
                if (++linesRead >= 5)
                    return true;
            }
            return false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // An empty proteome file in place of any file at the path; false if it could not be made
    private bool CreateDb(string fileName)
    {
        try
        {
            FileEx.SafeDelete(fileName);
            using (ProteomeDb.CreateProteomeDb(fileName))
            {
            }
        }
        catch (Exception x)
        {
            ShowError(TextUtil.LineSeparate(string.Format(CultureInfo.CurrentCulture,
                "An error occurred attempting to create the proteome file {0}.", fileName), x.Message), _path);
            return false;
        }
        if (string.IsNullOrEmpty(_name.Text))
            _name.Text = Path.GetFileNameWithoutExtension(fileName);
        if (_path.Text == fileName)
            RefreshStatus();
        else
            _path.Text = fileName;
        return true;
    }

    private void AddFastaFile()
    {
        FileDialogs.ShowOpenFileDialog(this, new FileDialogOptions
        {
            Title = "Add FASTA File",
        }).ContinueWith(task =>
        {
            if (task.Result != null)
                AddFastaFile(task.Result);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// As BuildBackgroundProteomeDlg.AddFastaFile: the FASTA file's proteins added to the proteome file on another
    /// thread, with the progress in the status text; then a message gives the number of repeated sequences, whose
    /// names became aliases.
    /// </summary>
    private void AddFastaFile(string fastaFilePath)
    {
        string databasePath = _path.Text ?? string.Empty;
        SetAdding(true);
        var progressMonitor = new StatusProgressMonitor(this);
        Task.Run(() =>
        {
            var proteomeDb = File.Exists(databasePath)
                ? ProteomeDb.OpenProteomeDb(databasePath)
                : ProteomeDb.CreateProteomeDb(databasePath);
            using (proteomeDb)
            using (var reader = File.OpenText(fastaFilePath))
            {
                IProgressStatus status = new ProgressStatus("Adding FASTA file");
                proteomeDb.AddFastaFile(reader, progressMonitor, ref status, false, out int duplicateSequenceCount);
                return duplicateSequenceCount;
            }
        }).ContinueWith(task =>
        {
            SetAdding(false);
            if (task.Exception != null)
            {
                RefreshStatus();
                var x = task.Exception.GetBaseException();
                ShowError(TextUtil.LineSeparate(string.Format(CultureInfo.CurrentCulture,
                    "An error occurred attempting to add the FASTA file {0}.", fastaFilePath), x.Message), _addFastaFile);
                return;
            }
            _fastaFiles.Add(Path.GetFileName(fastaFilePath));
            RefreshStatus();
            if (task.Result > 0)
            {
                _ = MessageDlg.Show(this, string.Format(CultureInfo.CurrentCulture,
                    "The added file included {0} repeated protein sequences. Their names were added as aliases to ensure the protein list contains only one copy of each sequence.",
                    task.Result));
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void SetAdding(bool adding)
    {
        _adding = adding;
        _ok.IsEnabled = !adding;
        _addFastaFile.IsEnabled = !adding && File.Exists(_path.Text);
    }

    /// <summary>Shows the progress of adding a FASTA file in the status text.</summary>
    private sealed class StatusProgressMonitor : IProgressMonitor
    {
        private readonly BuildBackgroundProteomeDlg _dlg;

        public StatusProgressMonitor(BuildBackgroundProteomeDlg dlg)
        {
            _dlg = dlg;
        }

        public bool IsCanceled => false;

        public bool HasUI => true;

        public UpdateProgressResponse UpdateProgress(IProgressStatus status)
        {
            string message = string.Format(CultureInfo.CurrentCulture, "{0} ({1}%)", status.Message, status.PercentComplete);
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _dlg._status.Text = message);
            return UpdateProgressResponse.normal;
        }
    }

    // As BuildBackgroundProteomeDlg.textName_TextChanged: a proteome file that does not exist yet is named by the
    // background proteome, in the folder of the path given
    private void NameChanged()
    {
        string name = _name.Text ?? string.Empty;
        string outputPath = _path.Text ?? string.Empty;
        if (File.Exists(outputPath))
            return;
        if (outputPath.Length > 0 && !Directory.Exists(outputPath))
        {
            try
            {
                outputPath = Path.GetDirectoryName(outputPath) ?? string.Empty;
            }
            catch (Exception)
            {
                outputPath = string.Empty;
            }
        }
        string id = name.Length == 0 ? string.Empty : Helpers.MakeId(name);
        if (id.Length == 0)
            _path.Text = outputPath;
        else if (!string.IsNullOrEmpty(outputPath))
            _path.Text = Path.Combine(outputPath, id + ProteomeDb.EXT_PROTDB);
    }

    // As BuildBackgroundProteomeDlg.RefreshStatus: the number of proteins in the proteome file, read on another
    // thread, or how to choose one
    private void RefreshStatus()
    {
        if (_adding)
            return;
        string path = _path.Text ?? string.Empty;
        if (!File.Exists(path))
        {
            _addFastaFile.IsEnabled = false;
            _status.Text = "Click the Open button to choose an existing proteome file, or click the Create button to create a new proteome file.";
            return;
        }
        _addFastaFile.IsEnabled = true;
        _status.Text = string.Empty;
        Task.Run(() =>
        {
            using var proteomeDb = ProteomeDb.OpenProteomeDb(path);
            return proteomeDb.GetProteinCount();
        }).ContinueWith(task =>
        {
            if (_adding || path != _path.Text)
                return;
            if (task.Exception != null)
            {
                _status.Text = "The proteome file is not valid.";
                _addFastaFile.IsEnabled = false;
            }
            else
            {
                _status.Text = string.Format(CultureInfo.CurrentCulture, "The proteome file contains {0} proteins.", task.Result);
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // As BuildBackgroundProteomeDlg.OkDialog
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
                      "Choose a valid proteome file, or click the Create button to create a new one from FASTA files.", _path);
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
