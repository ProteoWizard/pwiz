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
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Pwiz.Gui.Dialogs;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Results.Scoring;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.SettingsUI;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// Add Peak Picking Comparison, as Skyline's AddPeakCompareDlg: a trained peak scoring model, or a file of peak
/// boundaries given a name, whose peaks are compared with the document's on another thread. The model list adds
/// and edits models in an <see cref="EditPeakScoringModelDlg"/>. Closes with the comparison made, or null when
/// cancelled.
/// </summary>
internal sealed class AddPeakCompareDlg : Window
{
    private const string ADD_ITEM = "<Add...>";
    private const string EDIT_CURRENT = "<Edit current...>";
    private const string EDIT_LIST = "<Edit list...>";
    private const int MAX_UNRECOGNIZED_SHOWN = 10;

    private readonly MainWindow _mainWindow;
    private readonly SrmDocument _document;
    private readonly IReadOnlyList<ComparePeakBoundaries> _existing;
    private readonly RadioButton _radioModel = new() { Content = "Add _model comparison", IsChecked = true, GroupName = "Compare" };
    private readonly RadioButton _radioFile = new() { Content = "Add _file comparison", GroupName = "Compare" };
    private readonly ComboBox _comboModel = new() { Name = "comboBoxModel", MinWidth = 260 };
    private readonly TextBox _textName = new() { Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _textFilePath = new() { Width = 260 };
    private readonly Button _browse = new() { Content = "_Browse..." };
    private readonly Button _ok = new() { Content = "OK", IsDefault = true, MinWidth = 80 };
    private string? _scoringModelLast;

    public AddPeakCompareDlg(MainWindow mainWindow, SrmDocument document, IReadOnlyList<ComparePeakBoundaries> existing)
    {
        _mainWindow = mainWindow;
        _document = document;
        _existing = existing;
        Title = "Add Peak Picking Comparison";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _comboModel.SelectionChanged += (_, _) => ScoringModelChosen();
        _radioModel.IsCheckedChanged += (_, _) => UpdateSelection();
        _browse.Click += (_, _) => Browse();
        LoadScoringModels(document.Settings.PeptideSettings.Integration.PeakScoringModel?.Name);

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(_radioModel);
        fields.Children.Add(Indented(_comboModel));
        fields.Children.Add(new Panel { Height = 6 });
        fields.Children.Add(_radioFile);
        var file = new StackPanel { Spacing = 2 };
        file.Children.Add(new TextBlock { Text = "Name:" });
        file.Children.Add(_textName);
        file.Children.Add(new TextBlock { Text = "File Path:" });
        var path = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        path.Children.Add(_textFilePath);
        path.Children.Add(_browse);
        file.Children.Add(path);
        fields.Children.Add(Indented(file));

        _ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
        buttons.Children.Add(_ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(fields);
        Content = panel;
        UpdateSelection();
    }

    public FileDialogs FileDialogs { get; set; } = new();

    private static PeakScoringModelList ModelList => Settings.Default.PeakScoringModelList;

    private PeakScoringModelSpec? SelectedModel => _scoringModelLast == null
        ? null
        : ModelList.FirstOrDefault(model => Equals(ModelList.GetDisplayName(model), _scoringModelLast));

    private bool IsModel => _radioModel.IsChecked == true;

    /// <summary>
    /// As AddPeakCompareDlg.OkDialog: checks the choice, then compares its peaks with the document's on another
    /// thread, and closes with the comparison unless it has no peaks to compare or the user cancels a warning.
    /// </summary>
    private void OkDialog()
    {
        bool isModel = IsModel;
        ComparePeakBoundaries comparer;
        if (isModel)
        {
            var model = SelectedModel;
            if (model == null)
            {
                ShowError("Must select a model for comparison.");
                return;
            }
            if (!model.IsTrained)
            {
                ShowError("Model must be trained before it can be used for peak boundary comparison.");
                return;
            }
            comparer = new ComparePeakBoundaries(model);
        }
        else
        {
            string displayName = _textName.Text ?? string.Empty;
            if (displayName.Length == 0)
            {
                ShowError("Comparison name cannot be empty.");
                return;
            }
            string filePath = _textFilePath.Text ?? string.Empty;
            if (filePath.Length == 0)
            {
                ShowError("File path cannot be empty.");
                return;
            }
            if (!File.Exists(filePath))
            {
                ShowError("File path field must contain a path to a valid file.");
                return;
            }
            comparer = new ComparePeakBoundaries(displayName, filePath);
        }
        if (_existing.Any(existing => existing.Name == comparer.Name))
        {
            ShowError(isModel
                ? "The selected model is already included in the list of comparisons. Please choose another model."
                : "There is already an imported file with the current name.  Please choose another name");
            return;
        }

        IsEnabled = false;
        var document = _document;
        Task.Run(() =>
        {
            comparer.GenerateComparison(document, new SilentProgressMonitor());
            if (comparer.Matches.Count == 0)
                throw new IOException("Document has no eligible chromatograms for analysis.  Valid chromatograms must not be decoys or iRT standards.");
            if (comparer.Matches.All(match => match.IsMissingPickedPeak))
                throw new IOException("The selected file or model does not assign peak boundaries to any chromatograms in the document.  Please select a different model or file.");
            if (comparer.HasNoQValues && comparer.HasNoScores)
                throw new IOException("The current file or model has no q values or scores to analyze.  Either q values or scores are necessary to compare peak picking tools.");
        }).ContinueWith(task =>
        {
            IsEnabled = true;
            if (task.Exception != null)
            {
                string format = isModel ? "Error comparing model peak boundaries: {0}" : "Error applying imported peak boundaries: {0}";
                ShowError(string.Format(CultureInfo.CurrentCulture, format, task.Exception.GetBaseException().Message));
                return;
            }
            ConfirmWarnings(Warnings(comparer).ToList(), 0, comparer);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// The warnings the user may cancel the comparison at, as AddPeakCompareDlg.OkDialog shows them: the
    /// chromatograms the file gives no boundaries for, then, as PeakBoundaryImporterUI.UnrecognizedPeptidesCancel,
    /// the peptides, files and charge states in the file the document does not have.
    /// </summary>
    private static IEnumerable<string> Warnings(ComparePeakBoundaries comparer)
    {
        if (comparer.CountMissing > 0)
        {
            yield return string.Format(CultureInfo.CurrentCulture,
                "The imported file does not contain any peak boundaries for {0} transition group / file pairs.  These chromatograms will be treated as if no boundary was selected.",
                comparer.CountMissing);
        }
        var importer = comparer.Importer;
        if (importer == null)
            yield break;
        if (importer.UnrecognizedPeptides.Any())
        {
            yield return UnrecognizedMessage(importer.UnrecognizedPeptides.Keys.ToList(),
                "The following peptide in the peak boundaries file was not recognized:",
                "Continue peak boundary import ignoring this peptide?",
                "The following {0} peptides in the peak boundaries file were not recognized:",
                "Continue peak boundary import ignoring these peptides?");
        }
        if (importer.UnrecognizedFiles.Any())
        {
            yield return UnrecognizedMessage(importer.UnrecognizedFiles.Keys.Select(file => file.ToString()).ToList(),
                "The following file name in the peak boundaries file was not recognized:",
                "Continue peak boundary import ignoring this file?",
                "The following {0} file names in the peak boundaries file were not recognized:",
                "Continue peak boundary import ignoring these files?");
        }
        if (importer.UnrecognizedChargeStates.Any())
        {
            // The singular and plural questions are crossed in Skyline's resources, and kept so
            yield return UnrecognizedMessage(importer.UnrecognizedChargeStates.Keys.Select(charge => charge.PrintLine(' ')).ToList(),
                "The following peptide, file, and charge state combination was not recognized:",
                "Continue peak boundary import ignoring these charge states?",
                "The following {0} peptide, file, and charge state combinations were not recognized:",
                "Continue peak boundary import ignoring this charge state?");
        }
    }

    // As PeakBoundaryImporterUI.ShowMissingMessage: the first of the items, under a line saying what they are and
    // over the question
    private static string UnrecognizedMessage(IList<string> items, string firstSingular, string lastSingular,
        string firstPluralFormat, string lastPlural)
    {
        var sb = new StringBuilder();
        sb.AppendLine(items.Count == 1 ? firstSingular : string.Format(CultureInfo.CurrentCulture, firstPluralFormat, items.Count));
        sb.AppendLine();
        foreach (var item in items.Take(MAX_UNRECOGNIZED_SHOWN))
            sb.AppendLine(item);
        if (items.Count > MAX_UNRECOGNIZED_SHOWN)
            sb.AppendLine(@"...");
        sb.AppendLine();
        sb.Append(items.Count == 1 ? lastSingular : lastPlural);
        return sb.ToString();
    }

    /// <summary>Shows the warnings one at a time, closing with the comparison once the user accepts them all.</summary>
    private void ConfirmWarnings(IReadOnlyList<string> warnings, int index, ComparePeakBoundaries comparer)
    {
        if (index >= warnings.Count)
        {
            Close(comparer);
            return;
        }
        MessageDialog.ShowAsync(this, warnings[index], MainWindow.AppName, MessageButtons.OkCancel).ContinueWith(task =>
        {
            if (task.Result == MessageResult.Ok)
                ConfirmWarnings(warnings, index + 1, comparer);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void ShowError(string message)
    {
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }

    private static Control Indented(Control control)
    {
        control.Margin = new Thickness(20, 0, 0, 0);
        return control;
    }

    /// <summary>As AddPeakCompareDlg.UpdateSelection: the model list for a model, the name and path for a file.</summary>
    private void UpdateSelection()
    {
        bool isModel = IsModel;
        _comboModel.IsEnabled = isModel;
        _textName.IsEnabled = !isModel;
        _textFilePath.IsEnabled = !isModel;
        _browse.IsEnabled = !isModel;
    }

    /// <summary>As AddPeakCompareDlg.Browse: a file of peak boundaries, chosen in an open file dialog.</summary>
    private void Browse()
    {
        FileDialogs.ShowOpenFileDialog(this, new FileDialogOptions
        {
            Title = "Import Transition List (iRT standards)",
            DefaultExt = TextUtil.EXT_CSV,
            Filter = TextUtil.FileDialogFiltersAll(TextUtil.FileDialogFilter("Transition List", TextUtil.EXT_CSV, TextUtil.EXT_TSV)),
        }).ContinueWith(task =>
        {
            if (!task.IsCompletedSuccessfully || task.Result is not { } fileName)
                return;
            Settings.Default.ActiveDirectory = Path.GetDirectoryName(fileName);
            _textFilePath.Text = fileName;
            _textFilePath.Focus();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// The models, with the one named <paramref name="selected"/> chosen, or the first, then the items that add or
    /// edit them, as SettingsListComboDriver.LoadList.
    /// </summary>
    private void LoadScoringModels(string? selected)
    {
        var names = ModelList.Select(model => ModelList.GetDisplayName(model)).ToList();
        var selectedModel = ModelList.FirstOrDefault(model => Equals(model.Name, selected));
        // A new list of items changes the selection, which keeps the choice in _scoringModelLast, so the name
        // to choose is kept apart until the list is in place
        var selectedName = selectedModel != null ? ModelList.GetDisplayName(selectedModel) : names.FirstOrDefault();
        _comboModel.ItemsSource = names.Concat(new[] { ADD_ITEM, EDIT_CURRENT, EDIT_LIST }).ToList();
        _scoringModelLast = selectedName;
        _comboModel.SelectedItem = selectedName;
    }

    /// <summary>
    /// As AddPeakCompareDlg.comboBoxModel_SelectedIndexChanged: an editing item goes back to the model chosen before
    /// it, and opens its editor, though adding or editing the current model needs a document with results.
    /// </summary>
    private void ScoringModelChosen()
    {
        if (_comboModel.SelectedItem is not string chosen)
            return;
        if (chosen != ADD_ITEM && chosen != EDIT_CURRENT && chosen != EDIT_LIST)
        {
            _scoringModelLast = chosen;
            return;
        }
        _comboModel.SelectedItem = _scoringModelLast;
        if (chosen != EDIT_LIST && _document.Settings.MeasuredResults == null)
        {
            ShowError("The document must have imported results in order to train a model.");
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (chosen == ADD_ITEM)
                EditScoringModel(null);
            else if (chosen == EDIT_CURRENT)
                EditScoringModel(SelectedModel);
            else
                EditScoringModelList();
        });
    }

    private Task<PeakScoringModelSpec?> ShowEditor(Window owner, PeakScoringModelSpec? model, IReadOnlyList<PeakScoringModelSpec> existing) =>
        new EditPeakScoringModelDlg(_mainWindow, _document, model, existing).ShowDialog<PeakScoringModelSpec?>(owner);

    /// <summary>Adds a model, or edits one, and chooses it.</summary>
    private void EditScoringModel(PeakScoringModelSpec? model)
    {
        var list = ModelList;
        ShowEditor(this, model, list.ToList()).ContinueWith(task =>
        {
            if (task.Result is not { } edited)
                return;
            Settings.Default.PeakScoringModelList = (PeakScoringModelList)list.ChangeItemsWith(items =>
            {
                int i = model != null ? items.IndexOf(model) : -1;
                if (i >= 0)
                    items[i] = edited;
                else
                    items.Add(edited);
            });
            LoadScoringModels(edited.Name);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Edits the models in an <see cref="EditListDlg{TList,TItem}"/>, as SettingsListComboDriver.EditList.</summary>
    private void EditScoringModelList()
    {
        var list = ModelList;
        var dlg = new EditListDlg<SettingsListBase<PeakScoringModelSpec>, PeakScoringModelSpec>(list)
        {
            ItemEditor = ShowEditor,
            CopyItemFunc = list.CopyItem,
        };
        dlg.ShowDialog<IReadOnlyList<PeakScoringModelSpec>?>(this).ContinueWith(task =>
        {
            var listNew = task.Result;
            if (listNew == null)
                return;
            // The list leaves out the default model, which stays first
            Settings.Default.PeakScoringModelList = (PeakScoringModelList)list.ChangeItemsWith(items =>
            {
                var excluded = items.Take(list.ExcludeDefaults).ToList();
                items.Clear();
                items.AddRange(excluded.Concat(listNew));
            });
            LoadScoringModels(SelectedModel?.Name);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }
}
