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
using Avalonia.Threading;
using Pwiz.Gui.Dialogs;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Results.Scoring;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.SettingsUI;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// Refine > Reintegrate, as Skyline's ReintegrateDlg: picks each peak again by the scores of a peak scoring
/// model, all of them or only those whose q value is under a cutoff, and whether manual integration is
/// overwritten. The model list adds and edits models in an <see cref="EditPeakScoringModelDlg"/>. Closes with
/// the document reintegrated, or null when cancelled; <see cref="FormSettings"/> is what the audit log records.
/// </summary>
internal sealed class ReintegrateDlg : Window
{
    private const string ADD_ITEM = "<Add...>";
    private const string EDIT_CURRENT = "<Edit current...>";
    private const string EDIT_LIST = "<Edit list...>";

    private readonly MainWindow _mainWindow;
    private readonly SrmDocument _document;
    private readonly ComboBox _scoringModel = new() { MinWidth = 220 };
    private readonly RadioButton _reintegrateAll = new() { Content = "Integrate all peaks", IsChecked = true, GroupName = "Reintegrate" };
    private readonly RadioButton _reintegrateQCutoff = new() { Content = "Only integrate significant q values", GroupName = "Reintegrate" };
    private readonly TextBox _cutoff = new() { Width = 80, HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = false };
    private readonly CheckBox _overwriteManual = new() { Content = "Overwrite manual integration" };
    private string? _scoringModelLast;

    public ReintegrateDlg(MainWindow mainWindow, SrmDocument document)
    {
        _mainWindow = mainWindow;
        _document = document;
        Title = "Reintegrate";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _scoringModel.SelectionChanged += (_, _) => ScoringModelChosen();
        _reintegrateQCutoff.IsCheckedChanged += (_, _) => _cutoff.IsEnabled = _reintegrateQCutoff.IsChecked == true;
        LoadScoringModels(document.Settings.PeptideSettings.Integration.PeakScoringModel?.Name);

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock { Text = "Peak scoring model:" });
        fields.Children.Add(_scoringModel);
        fields.Children.Add(new Panel { Height = 6 });
        fields.Children.Add(_reintegrateAll);
        fields.Children.Add(_reintegrateQCutoff);
        var cutoff = new StackPanel { Spacing = 2, Margin = new Thickness(20, 0, 0, 0) };
        cutoff.Children.Add(new TextBlock { Text = "Q value cutoff:" });
        cutoff.Children.Add(_cutoff);
        fields.Children.Add(cutoff);
        fields.Children.Add(_overwriteManual);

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

    /// <summary>What the audit log records of the reintegration, as ReintegrateDlg.FormSettings.</summary>
    public ReintegrateDlgSettings FormSettings
    {
        get
        {
            bool reintegrateAll = _reintegrateAll.IsChecked == true;
            double? cutoff = null;
            if (!reintegrateAll && TryGetCutoff(out double value))
                cutoff = value;
            return new ReintegrateDlgSettings(SelectedModel, reintegrateAll, !reintegrateAll, cutoff, _overwriteManual.IsChecked == true);
        }
    }

    private static PeakScoringModelList ModelList => Settings.Default.PeakScoringModelList;

    private PeakScoringModelSpec? SelectedModel => FindModel(_scoringModelLast);

    private static PeakScoringModelSpec? FindModel(string? displayName) =>
        displayName == null ? null : ModelList.FirstOrDefault(model => Equals(ModelList.GetDisplayName(model), displayName));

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
        _scoringModel.ItemsSource = names.Concat(new[] { ADD_ITEM, EDIT_CURRENT, EDIT_LIST }).ToList();
        _scoringModelLast = selectedName;
        _scoringModel.SelectedItem = selectedName;
    }

    /// <summary>
    /// As SettingsListComboDriver.SelectedIndexChangedEvent: an editing item goes back to the model chosen before
    /// it, and opens its editor.
    /// </summary>
    private void ScoringModelChosen()
    {
        if (_scoringModel.SelectedItem is not string chosen)
            return;
        if (chosen != ADD_ITEM && chosen != EDIT_CURRENT && chosen != EDIT_LIST)
        {
            _scoringModelLast = chosen;
            return;
        }
        _scoringModel.SelectedItem = _scoringModelLast;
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

    private bool TryGetCutoff(out double cutoff) =>
        double.TryParse(_cutoff.Text?.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out cutoff) &&
        cutoff >= 0 && cutoff <= 1;

    /// <summary>
    /// As ReintegrateDlg.OkDialog: scores the peaks with the chosen model and picks them again, then makes the
    /// model the document's.
    /// </summary>
    private void OkDialog()
    {
        double qCutoff = double.MaxValue;
        if (_reintegrateQCutoff.IsChecked == true && !TryGetCutoff(out qCutoff))
        {
            _cutoff.Focus();
            _ = MessageDialog.ShowAsync(this, "Q value cutoff must be a number between 0 and 1.", MainWindow.AppName);
            return;
        }
        var selectedModel = SelectedModel;
        PeakScoringModelSpec? scoringModel = selectedModel;
        if (Equals(scoringModel, LegacyScoringModel.DEFAULT_UNTRAINED_MODEL))
            scoringModel = LegacyScoringModel.DEFAULT_MODEL;
        SrmDocument document;
        try
        {
            if (scoringModel == null || !scoringModel.IsTrained)
                throw new InvalidDataException("You must train and select a model in order to reintegrate peaks.");
            var resultsHandler = new MProphetResultsHandler(_document, scoringModel)
            {
                QValueCutoff = qCutoff,
                OverrideManual = _overwriteManual.IsChecked == true,
            };
            var progressMonitor = new SilentProgressMonitor();
            resultsHandler.ScoreFeatures(progressMonitor);
            if (resultsHandler.IsMissingScores())
                throw new InvalidDataException("The current peak scoring model is incompatible with one or more peptides in the document. Please train a new model.");
            document = resultsHandler.ChangePeaks(progressMonitor);
        }
        catch (Exception x)
        {
            _ = MessageDialog.ShowAsync(this, string.Join(Environment.NewLine, "Failed attempting to reintegrate peaks.", x.Message), MainWindow.AppName);
            return;
        }
        if (!Equals(selectedModel, document.Settings.PeptideSettings.Integration.PeakScoringModel))
        {
            var peptideSettings = document.Settings.PeptideSettings;
            document = document.ChangeSettings(document.Settings.ChangePeptideSettings(
                peptideSettings.ChangeIntegration(peptideSettings.Integration.ChangePeakScoringModel(selectedModel))));
        }
        Close(document);
    }
}
