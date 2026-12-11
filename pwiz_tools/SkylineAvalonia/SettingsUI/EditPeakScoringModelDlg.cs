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
using Avalonia.Media;
using Pwiz.Gui.Dialogs;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Find;
using pwiz.Skyline.Model.Results.Scoring;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Edit Peak Scoring Model, as Skyline's EditPeakScoringModelDlg: the name, mProphet or Skyline's legacy
/// model, whether training uses decoys or second best peaks, and the feature scores with the weight and the
/// contribution training gave each. A score the user unchecks is left out of the next training; one the
/// document cannot score (all its values the same) cannot be checked. The Find buttons list the targets a
/// score is missing for in Find Results. Closes with the model, or null when cancelled.
/// </summary>
/// <remarks>
/// Skyline's histograms of the scores are not drawn here yet; the tabs hold only their Find buttons.
/// </remarks>
internal sealed class EditPeakScoringModelDlg : Window
{
    private const string UNNAMED = "<UNNAMED>";
    private const int MPROPHET_MODEL_INDEX = 0;
    private const int SKYLINE_LEGACY_MODEL_INDEX = 1;
    private const int COLUMN_ENABLED = 0;

    private readonly MainWindow _mainWindow;
    private readonly SrmDocument _document;
    private readonly IReadOnlyList<PeakScoringModelSpec> _existing;
    private readonly TextBox _name = new() { MinWidth = 220 };
    private readonly ComboBox _model = new() { MinWidth = 220 };
    private readonly CheckBox _decoys = new() { Content = "Use decoys" };
    private readonly CheckBox _secondBest = new() { Content = "Use second best peaks" };
    private readonly TextBlock _colinearWarning = new()
    {
        Text = "Warning: calculators produced colinear scores",
        Foreground = Brushes.Red,
        IsVisible = false,
    };
    private readonly EditableGrid _calculators;
    private readonly Button _findUnknownPeptides = new() { Content = "Find Unknown Peptides", IsVisible = false };
    private readonly Button _findUnknownModelScores = new() { Content = "Find peptides missing model scores", IsVisible = false };
    private readonly TextBlock _selectedCalculatorName = new();

    private IPeakScoringModel _peakScoringModel = null!;
    private IPeakScoringModel? _lastTrainedScoringModel;
    private TargetDecoyGenerator _targetDecoyGenerator = null!;
    private PeakCalculatorWeight[] _weights = Array.Empty<PeakCalculatorWeight>();
    private string? _originalName;
    private int _selectedIndex = -1;
    private bool _updating;

    public EditPeakScoringModelDlg(MainWindow mainWindow, SrmDocument document, IPeakScoringModel? scoringModel,
        IEnumerable<PeakScoringModelSpec> existing)
    {
        _mainWindow = mainWindow;
        _document = document;
        _existing = existing.ToList();
        Title = "Edit Peak Scoring Model";
        Width = 640;
        Height = 640;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _calculators = new EditableGrid(new[]
        {
            new EditableGridColumn("Enabled", "70", IsCheckBox: true, RowReadOnly: IsIneligible),
            new EditableGridColumn("Score Name", "2*", IsReadOnly: true),
            new EditableGridColumn("Weight", "*", IsReadOnly: true),
            new EditableGridColumn("Percentage Contribution", "*", IsReadOnly: true),
        }, false);
        _calculators.CellsChanged += (_, _) => ReadEnabled();
        _calculators.CurrentCellChanged += (_, _) => UpdateCalculatorFind();

        _model.ItemsSource = new[] { MProphetPeakScoringModel.NAME, LegacyScoringModel.DEFAULT_NAME };
        _model.SelectionChanged += (_, _) => ModelChanged();
        var train = new Button { Content = "Train Model" };
        train.Click += (_, _) => TrainModelClick();
        _findUnknownPeptides.Click += (_, _) => FindMissingValues(_calculators.CurrentCell.Row);
        _findUnknownModelScores.Click += (_, _) => FindUnknownModelScores();

        var top = new StackPanel { Spacing = 4 };
        top.Children.Add(new TextBlock { Text = "Name:" });
        top.Children.Add(_name);
        top.Children.Add(new TextBlock { Text = "Choose model:", Margin = new Thickness(0, 6, 0, 0) });
        top.Children.Add(_model);
        var training = new StackPanel { Spacing = 4 };
        training.Children.Add(new TextBlock { Text = "Training", FontWeight = FontWeight.SemiBold });
        training.Children.Add(_decoys);
        training.Children.Add(_secondBest);
        training.Children.Add(train);
        top.Children.Add(new Border
        {
            BorderBrush = Brushes.LightGray,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6),
            Margin = new Thickness(0, 6, 0, 0),
            Child = training,
        });
        top.Children.Add(_colinearWarning);
        top.Children.Add(new TextBlock { Text = "Available feature scores:", Margin = new Thickness(0, 6, 0, 0) });

        var modelScores = new StackPanel { Spacing = 4, Margin = new Thickness(6) };
        modelScores.Children.Add(_findUnknownModelScores);
        var featureScores = new StackPanel { Spacing = 4, Margin = new Thickness(6) };
        featureScores.Children.Add(_selectedCalculatorName);
        featureScores.Children.Add(_findUnknownPeptides);
        var tabs = new TabControl
        {
            Height = 120,
            ItemsSource = new[]
            {
                new TabItem { Header = "Model Scores", Content = modelScores },
                new TabItem { Header = "Feature Scores", Content = featureScores },
                new TabItem { Header = "P Values", Content = new Panel() },
                new TabItem { Header = "Q Values", Content = new Panel() },
            },
        };

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(top, PanelDock.Top);
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        DockPanel.SetDock(tabs, PanelDock.Bottom);
        panel.Children.Add(top);
        panel.Children.Add(buttons);
        panel.Children.Add(tabs);
        panel.Children.Add(_calculators);
        Content = panel;

        SetScoringModel(scoringModel ?? new MProphetPeakScoringModel(UNNAMED, document));
    }

    private string ModelName
    {
        get
        {
            var name = _name.Text?.Trim() ?? string.Empty;
            return name.Length > 0 ? name : UNNAMED;
        }
        set => _name.Text = value == UNNAMED ? string.Empty : value;
    }

    private bool IsIneligible(int row) =>
        row < _weights.Length && !_targetDecoyGenerator.EligibleScores[row].Eligible;

    /// <summary>As EditPeakScoringModelDlg.SetScoringModel: scores the document's peaks with the model's calculators.</summary>
    private void SetScoringModel(IPeakScoringModel scoringModel)
    {
        _targetDecoyGenerator = new TargetDecoyGenerator(_document, scoringModel, null, new SilentProgressMonitor());
        _peakScoringModel = scoringModel;
        _lastTrainedScoringModel ??= _peakScoringModel;
        _originalName ??= _peakScoringModel.Name;
        _selectedIndex = _peakScoringModel is MProphetPeakScoringModel ? MPROPHET_MODEL_INDEX : SKYLINE_LEGACY_MODEL_INDEX;
        _weights = _targetDecoyGenerator.GetPeakCalculatorWeights(_peakScoringModel, new SilentProgressMonitor());
        ModelName = _peakScoringModel.Name;
        _updating = true;
        try
        {
            _model.SelectedIndex = _selectedIndex;
            _decoys.IsChecked = _peakScoringModel.UsesDecoys;
            _secondBest.IsChecked = _peakScoringModel.UsesSecondBest;
        }
        finally
        {
            _updating = false;
        }
        ShowWeights();
    }

    private void ShowWeights()
    {
        _updating = true;
        try
        {
            _calculators.SetRows(_weights.Select(weight => (IReadOnlyList<string>)new[]
            {
                weight.IsEnabled.ToString(),
                weight.Name,
                weight.Weight?.ToString(@"N4", CultureInfo.CurrentCulture) ?? string.Empty,
                weight.PercentContribution?.ToString(@"0.0%", CultureInfo.CurrentCulture) ?? string.Empty,
            }));
            _calculators.UpdateReadOnly();
        }
        finally
        {
            _updating = false;
        }
        _colinearWarning.IsVisible = _peakScoringModel is MProphetPeakScoringModel { ColinearWarning: true };
        UpdateCalculatorFind();
        UpdateModelFind();
    }

    // A check the user changed, or a paste, is what the next training leaves out
    private void ReadEnabled()
    {
        if (_updating)
            return;
        var rows = _calculators.Rows;
        for (int i = 0; i < _weights.Length && i < rows.Count; i++)
            _weights[i].IsEnabled = bool.TryParse(rows[i][COLUMN_ENABLED], out bool enabled) && enabled;
    }

    private void ModelChanged()
    {
        if (_updating || _model.SelectedIndex < 0 || _model.SelectedIndex == _selectedIndex)
            return;
        // As comboModel_SelectedIndexChanged: back to the model last trained of the kind, or a new one
        IPeakScoringModel peakScoringModel = _model.SelectedIndex == SKYLINE_LEGACY_MODEL_INDEX
            ? _lastTrainedScoringModel as LegacyScoringModel ?? new LegacyScoringModel(ModelName)
            : _lastTrainedScoringModel as MProphetPeakScoringModel ?? new MProphetPeakScoringModel(ModelName);
        SetScoringModel(peakScoringModel);
    }

    private void TrainModelClick()
    {
        if (_decoys.IsChecked != true && _secondBest.IsChecked != true)
        {
            _ = MessageDialog.ShowAsync(this, "Cannot train model without either decoys or second best peaks included.", MainWindow.AppName);
            return;
        }
        try
        {
            TrainModel();
        }
        catch (InvalidDataException x)
        {
            _ = MessageDialog.ShowAsync(this, string.Join(Environment.NewLine, "Failed training the model:", x.Message), MainWindow.AppName);
        }
        if (_model.SelectedIndex == MPROPHET_MODEL_INDEX)
            _lastTrainedScoringModel = _peakScoringModel;
    }

    /// <summary>
    /// As EditPeakScoringModelDlg.TrainModel: trains a new model of the chosen kind with the document's
    /// calculators, leaving out the scores the user unchecked and those the document cannot use.
    /// </summary>
    private void TrainModel()
    {
        bool usesDecoys = _decoys.IsChecked == true;
        bool usesSecondBest = _secondBest.IsChecked == true;
        IPeakScoringModel peakScoringModel = _model.SelectedIndex == SKYLINE_LEGACY_MODEL_INDEX
            ? new LegacyScoringModel(ModelName, null, usesDecoys, usesSecondBest)
            : new MProphetPeakScoringModel(ModelName, (LinearModelParams?)null,
                MProphetPeakScoringModel.GetDefaultCalculators(_document), usesDecoys, usesSecondBest);

        var calculatorsToSuppress = _targetDecoyGenerator.FeatureCalculators.Select(calc => calc.GetType())
            .Where((_, i) => !_weights[i].IsEnabled)
            .ToList();
        var weightSuppressors = peakScoringModel.PeakFeatureCalculators
            .Select(calc => calculatorsToSuppress.Contains(calc.GetType())).ToList();

        // The targets and decoys are scored again when the calculators are not those of the last scoring
        if (!peakScoringModel.PeakFeatureCalculators.Equals(_targetDecoyGenerator.FeatureCalculators))
        {
            SetScoringModel(peakScoringModel);
            peakScoringModel = _peakScoringModel;
        }

        _targetDecoyGenerator.GetTransitionGroups(out var targetTransitionGroups, out var decoyTransitionGroups);
        if (usesDecoys && decoyTransitionGroups.Count == 0)
            throw new InvalidDataException("There are no decoy peptides in the current document. Uncheck the Use Decoys Box.");
        if (!usesDecoys)
            decoyTransitionGroups = new List<IList<FeatureScores>>();

        var initialWeights = new double[peakScoringModel.PeakFeatureCalculators.Count];
        for (int i = 0; i < initialWeights.Length; ++i)
        {
            if (!_targetDecoyGenerator.EligibleScores[i].Eligible || weightSuppressors[i])
                initialWeights[i] = double.NaN;
        }
        _peakScoringModel = peakScoringModel.Train(targetTransitionGroups, decoyTransitionGroups, _targetDecoyGenerator,
            new LinearModelParams(initialWeights), null, null, usesSecondBest, true, new SilentProgressMonitor());

        for (int i = 0; i < _weights.Length; i++)
        {
            var item = _weights[i];
            double weight = _peakScoringModel.Parameters.Weights[i];
            double contribution = _peakScoringModel.Parameters.PercentContributions[i];
            if (double.IsNaN(weight))
            {
                item.Weight = null;
                item.PercentContribution = null;
                item.IsEnabled = false;
            }
            else
            {
                item.Weight = weight;
                item.PercentContribution = double.IsNaN(contribution) ? null : contribution;
            }
        }
        ShowWeights();
    }

    // Skyline's Find buttons show when some, but not all, of the scores are unknown
    private static bool HasSomeUnknownScores(params List<double>[] scoreGroups)
    {
        bool hasUnknown = scoreGroups.Any(group => group.Any(TargetDecoyGenerator.IsUnknown));
        bool allUnknown = scoreGroups.All(group => group.All(TargetDecoyGenerator.IsUnknown));
        return hasUnknown && !allUnknown;
    }

    private void UpdateCalculatorFind()
    {
        int row = _calculators.CurrentCell.Row;
        if (row < 0 || row >= _weights.Length)
        {
            _findUnknownPeptides.IsVisible = false;
            return;
        }
        _selectedCalculatorName.Text = _weights[row].Name;
        var targetScores = new List<double>();
        var decoyScores = new List<double>();
        var secondBestScores = new List<double>();
        _targetDecoyGenerator.GetScoresForCalculator(row, targetScores, decoyScores, secondBestScores);
        _findUnknownPeptides.IsVisible = HasSomeUnknownScores(targetScores, decoyScores, secondBestScores);
    }

    private void UpdateModelFind()
    {
        var modelParameters = _peakScoringModel.IsTrained
            ? _peakScoringModel.Parameters
            : new LinearModelParams(_peakScoringModel.PeakFeatureCalculators.Count);
        var targetScores = new List<double>();
        var decoyScores = new List<double>();
        var secondBestScores = new List<double>();
        _targetDecoyGenerator.GetScores(modelParameters, targetScores, decoyScores, secondBestScores);
        _findUnknownModelScores.IsVisible = HasSomeUnknownScores(targetScores, decoyScores, secondBestScores);
    }

    private void FindMissingValues(int calculatorIndex)
    {
        FindMissingValues(new MissingScoresFinder(_peakScoringModel.PeakFeatureCalculators, new[] { calculatorIndex },
            _targetDecoyGenerator.PeakTransitionGroupDictionary));
    }

    private void FindUnknownModelScores()
    {
        var calculatorIndices = Enumerable.Range(0, _peakScoringModel.Parameters.Weights.Count)
            .Where(i => !double.IsNaN(_peakScoringModel.Parameters.Weights[i])).ToList();
        FindMissingValues(new MissingScoresFinder(_peakScoringModel.PeakFeatureCalculators, calculatorIndices,
            _targetDecoyGenerator.PeakTransitionGroupDictionary));
    }

    private void FindMissingValues(MissingScoresFinder missingScoresFinder)
    {
        var findOptions = new FindOptions().ChangeCustomFinders(new[] { missingScoresFinder })
            .ChangeCaseSensitive(false).ChangeText(string.Empty);
        _mainWindow.FindAll(this, findOptions);
    }

    /// <summary>As EditPeakScoringModelDlg.OkDialog: the model, named, under a name no other model has.</summary>
    private void OkDialog()
    {
        string name = _name.Text?.Trim() ?? string.Empty;
        string? error = null;
        if (name.Length == 0)
            error = "Name cannot be empty.";
        else if (!Equals(name, _originalName) && _existing.Any(model => Equals(name, model.Name)))
            error = string.Format(CultureInfo.CurrentCulture, "The peak scoring model {0} already exists.", name);
        if (error != null)
        {
            _name.Focus();
            _ = MessageDialog.ShowAsync(this, error, MainWindow.AppName);
            return;
        }
        PeakScoringModelSpec result = _peakScoringModel switch
        {
            MProphetPeakScoringModel mProphetModel => new MProphetPeakScoringModel(name, mProphetModel.Parameters,
                mProphetModel.PeakFeatureCalculators, mProphetModel.UsesDecoys, mProphetModel.UsesSecondBest,
                mProphetModel.ColinearWarning),
            LegacyScoringModel legacyModel => new LegacyScoringModel(name, legacyModel.Parameters,
                legacyModel.UsesDecoys, legacyModel.UsesSecondBest),
            _ => (PeakScoringModelSpec)_peakScoringModel,
        };
        Close(result);
    }
}
