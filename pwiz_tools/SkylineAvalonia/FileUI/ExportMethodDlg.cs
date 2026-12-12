/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Util;
using pwiz.Skyline.Util.Extensions;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// Exports the transitions of the document as a transition list for an instrument, as Skyline's
/// ExportMethodDlg does for File > Export > Transition List (Export Transition List): the instrument type,
/// whether to write one list, one per protein, or several of a most number of transitions, whether proteins
/// may be split between lists, what to optimize, the method type, and the dwell time or run duration for
/// the instruments that take one. OK asks for the file to write, writes the list, and closes the dialog
/// with true; Cancel gives false. Skyline's checks of the collision energy against the instrument, of the
/// retention time standards and of compensation voltages, its choice of how to schedule, and its triggered
/// methods are not here. For File > Export > Isolation List (Export Isolation List) it offers the instruments
/// that take an isolation list and writes one, as Skyline's does.
/// </summary>
internal sealed class ExportMethodDlg : Window
{
    // As MethodExporter.MAX_TRANS_PER_INJ_MIN_TLTQ
    private const int MAX_TRANS_PER_INJ_MIN = 10;

    private readonly MainWindow _mainWindow;
    private readonly SrmDocument _document;
    private readonly ComboBox _instrument = new() { MinWidth = 220 };
    private readonly RadioButton _single = new() { Content = "Single method", GroupName = "strategy" };
    private readonly RadioButton _protein = new() { Content = "One method per protein", GroupName = "strategy" };
    private readonly RadioButton _buckets = new() { Content = "Multiple methods", GroupName = "strategy" };
    private readonly CheckBox _ignoreProteins = new() { Content = "Ignore proteins" };
    private readonly TextBlock _maxTransitionsLabel = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBox _maxTransitions = new() { Width = 100 };
    private readonly ComboBox _optimizing = new() { MinWidth = 220 };
    private readonly ComboBox _methodType = new() { MinWidth = 220 };
    private readonly TextBlock _dwellLabel = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBox _dwellTime = new() { Width = 100, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _runLength = new() { Width = 100, HorizontalAlignment = HorizontalAlignment.Left };

    private readonly ExportFileType _fileType;

    public ExportMethodDlg(MainWindow mainWindow, SrmDocument document, ExportFileType fileType = ExportFileType.List)
    {
        _mainWindow = mainWindow;
        _document = document;
        _fileType = fileType;
        Title = fileType == ExportFileType.IsolationList ? "Export Isolation List" : "Export Transition List";
        // As the mode helper of Skyline's dialogs: "molecule lists" for proteins in the small molecule interface
        _protein.Content = Helpers.PeptideToMoleculeTextMapper.Translate((string)_protein.Content!, mainWindow.ModeUI);
        _ignoreProteins.Content = Helpers.PeptideToMoleculeTextMapper.Translate((string)_ignoreProteins.Content!, mainWindow.ModeUI);
        Width = 400;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var instrumentTypes = fileType == ExportFileType.IsolationList
            ? ExportInstrumentType.ISOLATION_LIST_TYPES
            : ExportInstrumentType.TRANSITION_LIST_TYPES;
        _instrument.ItemsSource = instrumentTypes;
        _instrument.SelectedItem = InitialInstrumentType(document, instrumentTypes);

        var strategy = Helpers.ParseEnum(Settings.Default.ExportMethodStrategy, ExportStrategy.Single);
        _single.IsChecked = strategy != ExportStrategy.Protein && strategy != ExportStrategy.Buckets;
        _protein.IsChecked = strategy == ExportStrategy.Protein;
        _buckets.IsChecked = strategy == ExportStrategy.Buckets;
        _ignoreProteins.IsChecked = strategy == ExportStrategy.Buckets && Settings.Default.ExportIgnoreProteins;
        _maxTransitions.Text = Settings.Default.ExportMethodMaxTran ?? string.Empty;

        var optimizeTypes = new List<string> { ExportOptimize.NONE, ExportOptimize.CE };
        if (document.Settings.TransitionSettings.Prediction.DeclusteringPotential != null)
            optimizeTypes.Add(ExportOptimize.DP);
        _optimizing.ItemsSource = optimizeTypes;
        _optimizing.SelectedIndex = 0;

        _dwellTime.Text = Settings.Default.ExportMethodDwellTime.ToString(CultureInfo.CurrentCulture);
        _runLength.Text = Settings.Default.ExportMethodRunLength.ToString(CultureInfo.CurrentCulture);
        UpdateMethodTypes(Helpers.ParseEnum(Settings.Default.ExportMethodType, ExportMethodType.Standard));
        UpdateControls();
        _instrument.SelectionChanged += (_, _) =>
        {
            UpdateMethodTypes(MethodType);
            UpdateControls();
        };
        _methodType.SelectionChanged += (_, _) => UpdateControls();
        _single.IsCheckedChanged += (_, _) => UpdateControls();
        _protein.IsCheckedChanged += (_, _) => UpdateControls();
        _buckets.IsCheckedChanged += (_, _) => UpdateControls();

        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        AddField(panel, "Instrument type:", _instrument);
        _single.Margin = new Thickness(0, 8, 0, 0);
        panel.Children.Add(_single);
        panel.Children.Add(_protein);
        panel.Children.Add(_buckets);
        panel.Children.Add(_ignoreProteins);
        panel.Children.Add(_maxTransitionsLabel);
        _maxTransitions.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(_maxTransitions);
        AddField(panel, "Optimizing:", _optimizing);
        AddField(panel, "Method type:", _methodType);
        panel.Children.Add(_dwellLabel);
        panel.Children.Add(_dwellTime);
        panel.Children.Add(_runLength);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var dock = new DockPanel();
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        dock.Children.Add(buttons);
        dock.Children.Add(panel);
        Content = dock;
    }

    private string InstrumentType => _instrument.SelectedItem as string ?? ExportInstrumentType.TRANSITION_LIST_TYPES[0];

    private ExportStrategy Strategy
    {
        get
        {
            if (_protein.IsChecked == true)
                return ExportStrategy.Protein;
            return _buckets.IsChecked == true ? ExportStrategy.Buckets : ExportStrategy.Single;
        }
    }

    private ExportMethodType MethodType
    {
        get
        {
            return _methodType.SelectedItem is string text
                ? ExportMethodTypeExtension.GetEnum(text)
                : ExportMethodType.Standard;
        }
    }

    private static void AddField(Panel panel, string label, Control control)
    {
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 0) });
        control.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(control);
    }

    /// <summary>
    /// The instrument type last exported for if the document still has the collision energy it had then, or
    /// else the first whose name starts as the name of the document's collision energy does, or else the
    /// first of all.
    /// </summary>
    private static string InitialInstrumentType(SrmDocument document, string[] instrumentTypes)
    {
        var cePredictorName = document.Settings.TransitionSettings.Prediction.CollisionEnergy?.Name ?? string.Empty;
        var lastInstrument = Settings.Default.ExportInstrumentType;
        if (!string.IsNullOrEmpty(cePredictorName) && Equals(Settings.Default.ExportCEPredictorName, cePredictorName) &&
            instrumentTypes.Contains(lastInstrument))
        {
            return lastInstrument;
        }
        var cePredictorPrefix = cePredictorName.Split(' ')[0];
        // Some CE regressions begin with ABI or AB, while the instruments start with SCIEX
        if (Equals(@"ABI", cePredictorPrefix) || Equals(@"AB", cePredictorPrefix))
            cePredictorPrefix = ExportInstrumentType.ABI;
        if (cePredictorName.Length > 0)
        {
            var match = instrumentTypes.FirstOrDefault(type => type.StartsWith(cePredictorName, StringComparison.Ordinal)) ??
                        instrumentTypes.FirstOrDefault(type => type.StartsWith(cePredictorPrefix, StringComparison.Ordinal));
            if (match != null)
                return match;
        }
        return instrumentTypes[0];
    }

    /// <summary>The method types the instrument can do with the document, keeping the one chosen if it is one.</summary>
    private void UpdateMethodTypes(ExportMethodType methodType)
    {
        var methodTypes = new List<string> { ExportMethodType.Standard.GetLocalizedString() };
        if (ExportInstrumentType.CanSchedule(InstrumentType, _document))
            methodTypes.Add(ExportMethodType.Scheduled.GetLocalizedString());
        _methodType.ItemsSource = methodTypes;
        var text = methodType.GetLocalizedString();
        _methodType.SelectedItem = methodTypes.Contains(text) ? text : methodTypes[0];
    }

    /// <summary>
    /// As ExportMethodDlg.UpdateDwellControls and StrategyCheckChanged: a standard method has a dwell time,
    /// or a run duration for the instruments that are always scheduled, and only one of several lists has a
    /// most number of transitions.
    /// </summary>
    private void UpdateControls()
    {
        bool standard = MethodType == ExportMethodType.Standard;
        bool showDwell = standard && !IsSingleDwellInstrumentType(InstrumentType);
        bool showRunLength = standard && !showDwell && IsAlwaysScheduledInstrumentType(InstrumentType);
        _dwellLabel.Text = showRunLength ? "Run duration (min):" : "Dwell time (ms):";
        _dwellLabel.IsVisible = showDwell || showRunLength;
        _dwellTime.IsVisible = showDwell;
        _runLength.IsVisible = showRunLength;

        // As ExportMethodDlg.UpdateMaxLabel: a scheduled method limits the transitions measured at once
        _maxTransitionsLabel.Text = standard ? "Max transitions per sample injection:" : "Max concurrent transitions:";
        bool buckets = Strategy == ExportStrategy.Buckets;
        _maxTransitions.IsEnabled = buckets;
        // As ExportMethodDlg.UpdateMaxTransitions and comboTargetType_SelectedIndexChanged: proteins are ignored
        // only in splitting into many methods, which ignores them for a scheduled method
        _ignoreProteins.IsEnabled = buckets;
        if (!buckets)
            _ignoreProteins.IsChecked = false;
        else if (!standard)
            _ignoreProteins.IsChecked = true;
    }

    // As ExportMethodDlg.IsSingleDwellInstrumentType, for the instruments that take transition lists
    private static bool IsSingleDwellInstrumentType(string type)
    {
        return Equals(type, ExportInstrumentType.SHIMADZU) ||
               Equals(type, ExportInstrumentType.THERMO) ||
               Equals(type, ExportInstrumentType.THERMO_QUANTIVA) ||
               Equals(type, ExportInstrumentType.THERMO_ALTIS) ||
               Equals(type, ExportInstrumentType.WATERS);
    }

    // As ExportMethodDlg.IsAlwaysScheduledInstrument, for the instruments that take transition lists
    private static bool IsAlwaysScheduledInstrumentType(string type)
    {
        return Equals(type, ExportInstrumentType.SHIMADZU) ||
               Equals(type, ExportInstrumentType.THERMO_QUANTIVA) ||
               Equals(type, ExportInstrumentType.THERMO_ALTIS) ||
               Equals(type, ExportInstrumentType.WATERS);
    }

    /// <summary>
    /// As ExportMethodDlg.ValidateSettings for a transition list: the properties to export with, or null
    /// after saying what is wrong.
    /// </summary>
    private ExportProperties? GetExportProperties()
    {
        var fullScan = _document.Settings.TransitionSettings.FullScan;
        var properties = new ExportDlgProperties
        {
            ExportStrategy = Strategy,
            IgnoreProteins = _ignoreProteins.IsChecked == true,
            FullScans = fullScan.IsEnabledMsMs,
            Ms1Scan = fullScan.IsEnabledMs && fullScan.IsEnabledMsMs,
            MsAnalyzer = TransitionFullScan.MassAnalyzerToString(fullScan.PrecursorMassAnalyzer),
            MsMsAnalyzer = TransitionFullScan.MassAnalyzerToString(fullScan.ProductMassAnalyzer),
            PolarityFilter = ExportPolarity.all,
            SkylineDocumentFileName = Path.GetFileName(_mainWindow.DocumentFilePath),
        };
        // As ExportMethodDlg: 20 seconds to search for a good ordering of multiplexed windows
        if (_fileType == ExportFileType.IsolationList)
            properties.MultiplexIsolationListCalculationTime = 20;

        var prediction = _document.Settings.TransitionSettings.Prediction;
        var optimizeType = _optimizing.SelectedItem as string;
        if (Equals(optimizeType, ExportOptimize.CE))
        {
            properties.OptimizeType = optimizeType;
            properties.OptimizeStepSize = prediction.CollisionEnergy.StepSize;
            properties.OptimizeStepCount = prediction.CollisionEnergy.StepCount;
        }
        else if (Equals(optimizeType, ExportOptimize.DP))
        {
            properties.OptimizeType = optimizeType;
            properties.OptimizeStepSize = prediction.DeclusteringPotential.StepSize;
            properties.OptimizeStepCount = prediction.DeclusteringPotential.StepCount;
        }

        int maxInstrumentTrans = _document.Settings.TransitionSettings.Instrument.MaxTransitions ??
                                 TransitionInstrument.MAX_TRANSITION_MAX;
        int maxVal = maxInstrumentTrans;
        if (properties.ExportStrategy == ExportStrategy.Buckets)
        {
            if (string.IsNullOrWhiteSpace(_maxTransitions.Text))
            {
                ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must contain a value.", "Max transitions per sample injection"), _maxTransitions);
                return null;
            }
            if (!TryGetNumber(_maxTransitions, "Max transitions per sample injection", MAX_TRANS_PER_INJ_MIN, maxInstrumentTrans, out double max))
                return null;
            maxVal = (int)max;
        }
        if (!ValidatePrecursorFit(properties, maxVal))
            return null;
        properties.MaxTransitions = maxVal;
        properties.MethodType = MethodType;

        if (_dwellTime.IsVisible)
        {
            if (!TryGetNumber(_dwellTime, "Dwell time (ms)", AbstractMassListExporter.DWELL_TIME_MIN, AbstractMassListExporter.DWELL_TIME_MAX, out double dwellTime))
                return null;
            properties.DwellTime = (int)dwellTime;
        }
        if (_runLength.IsVisible)
        {
            if (!TryGetNumber(_runLength, "Run duration (min)", AbstractMassListExporter.RUN_LENGTH_MIN, AbstractMassListExporter.RUN_LENGTH_MAX, out double runLength, false))
                return null;
            properties.RunLength = runLength;
        }

        // A scheduled method with a choice of replicates to schedule from asks which, in OkDialog; one with
        // none uses the average retention times of the replicates if the settings say to, or else the times of
        // the last replicate
        if (properties.MethodType != ExportMethodType.Standard && !HasMultipleSchedulingOptions(_document))
        {
            if (!_document.Settings.HasResults || Settings.Default.ScheduleAvergeRT)
            {
                properties.SchedulingAlgorithm = ExportSchedulingAlgorithm.Average;
            }
            else
            {
                properties.SchedulingAlgorithm = ExportSchedulingAlgorithm.Single;
                properties.SchedulingReplicateNum = _document.Settings.MeasuredResults.Chromatograms.Count - 1;
            }
        }
        return properties;
    }

    /// <summary>
    /// As ExportMethodDlg.ValidatePrecursorFit: the transitions of each precursor, times the steps of
    /// what is optimized, must fit in one list.
    /// </summary>
    private bool ValidatePrecursorFit(ExportProperties properties, int maxTransitions)
    {
        foreach (var nodeGroup in _document.MoleculeTransitionGroups)
        {
            int tranRequired = nodeGroup.Children.Count;
            if (properties.OptimizeType != null)
                tranRequired *= properties.OptimizeStepCount * 2 + 1;
            if (tranRequired <= maxTransitions)
                continue;
            var format = properties.OptimizeType == null
                ? "The precursor {0} for {1} has {2} transitions, which exceeds the current maximum {3}."
                : "The precursor {0} for {1} requires {2} transitions to optimize, which exceeds the current maximum {3}.";
            ShowError(string.Format(CultureInfo.CurrentCulture, format,
                SequenceMassCalc.PersistentMZ(nodeGroup.PrecursorMz) + Transition.GetChargeIndicator(nodeGroup.TransitionGroup.PrecursorAdduct),
                nodeGroup.TransitionGroup.Peptide.TextId, tranRequired, maxTransitions), _maxTransitions);
            return false;
        }
        return true;
    }

    /// <summary>As MessageBoxHelper.ValidateNumberTextBox and ValidateDecimalTextBox with a minimum and a maximum.</summary>
    private bool TryGetNumber(TextBox textBox, string name, double min, double max, out double value, bool integer = true)
    {
        var text = textBox.Text?.Trim();
        bool parsed;
        if (integer)
        {
            parsed = int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int number);
            value = number;
        }
        else
        {
            parsed = double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
        }
        if (!parsed)
        {
            ShowError(string.Format(CultureInfo.CurrentCulture,
                integer ? "{0} must contain an integer." : "{0} must contain a decimal value.", name), textBox);
            return false;
        }
        // The least value is itself allowed only for an integer
        if (value < min || !integer && value == min)
        {
            ShowError(string.Format(CultureInfo.CurrentCulture,
                integer ? "{0} must be greater than or equal to {1}." : "{0} must be greater than {1}.", name, min), textBox);
            return false;
        }
        if (value > max)
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must be less than or equal to {1}.", name, max), textBox);
            return false;
        }
        return true;
    }

    /// <summary>
    /// As ExportMethodDlg.HasMultipleSchedulingOptions: a scheduled method may use the measured times of more
    /// than one replicate, which the user chooses between.
    /// </summary>
    private static bool HasMultipleSchedulingOptions(SrmDocument document)
    {
        if (!document.Settings.HasResults || !document.Settings.PeptideSettings.Prediction.UseMeasuredRTs)
            return false;
        var chromatograms = document.Settings.MeasuredResults.Chromatograms;
        int scheduled = chromatograms.Count(chromatogramSet => chromatogramSet.OptimizationFunction == null);
        return scheduled > 1 || scheduled == 0 && chromatograms.Count > 1;
    }

    /// <summary>
    /// As ExportMethodDlg.OkDialog for a transition list: asks how to schedule when there is a choice, then for
    /// the file, and writes it.
    /// </summary>
    private void OkDialog()
    {
        var properties = GetExportProperties();
        if (properties == null)
            return;
        if (properties.MethodType == ExportMethodType.Standard || !HasMultipleSchedulingOptions(_document))
        {
            ChooseFileAndExport(properties);
            return;
        }
        new SchedulingOptionsDlg(_document).ShowDialog<SchedulingOptionsDlg.Choice?>(this).ContinueWith(task =>
        {
            if (task.Result is not { } choice)
                return;
            properties.SchedulingAlgorithm = choice.Algorithm;
            properties.SchedulingReplicateNum = choice.ReplicateNum;
            ChooseFileAndExport(properties);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void ChooseFileAndExport(ExportProperties properties)
    {
        var instrumentType = InstrumentType;
        bool isolationList = _fileType == ExportFileType.IsolationList;
        var ext = isolationList
            ? ExportInstrumentType.IsolationListExtension(instrumentType)
            : ExportInstrumentType.TransitionListExtension(instrumentType);
        _mainWindow.FileDialogs.ShowSaveFileDialog(this, new FileDialogOptions
        {
            Title = Title,
            DefaultExt = ext,
            Filter = TextUtil.FileDialogFilterAll(isolationList ? "Isolation List" : "Transition List", ext),
        }).ContinueWith(task =>
        {
            if (task.IsCompletedSuccessfully && task.Result is { } path)
                Export(properties, instrumentType, path);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void Export(ExportProperties properties, string instrumentType, string path)
    {
        try
        {
            properties.ExportFile(instrumentType, _fileType, path, _document, null);
        }
        catch (Exception e)
        {
            _ = MessageDialog.ShowAsync(this, string.Join(Environment.NewLine, "An error occurred attempting to export.", e.Message), MainWindow.AppName);
            return;
        }
        Settings.Default.ExportDirectory = Path.GetDirectoryName(path);
        Settings.Default.ExportInstrumentType = instrumentType;
        Settings.Default.ExportCEPredictorName = _document.Settings.TransitionSettings.Prediction.CollisionEnergy?.Name;
        Settings.Default.ExportMethodStrategy = properties.ExportStrategy.ToString();
        Settings.Default.ExportIgnoreProteins = properties.IgnoreProteins;
        if (properties.ExportStrategy == ExportStrategy.Buckets)
            Settings.Default.ExportMethodMaxTran = properties.MaxTransitions?.ToString(CultureInfo.InvariantCulture);
        Settings.Default.ExportMethodType = properties.MethodType.ToString();
        if (_dwellTime.IsVisible)
            Settings.Default.ExportMethodDwellTime = properties.DwellTime;
        if (_runLength.IsVisible)
            Settings.Default.ExportMethodRunLength = properties.RunLength;
        Close(true);
    }

    private void ShowError(string message, Control control)
    {
        control.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }

    /// <summary>Export properties whose export runs where it is asked for, without showing progress.</summary>
    private sealed class ExportDlgProperties : ExportProperties
    {
        public override void PerformLongExport(Action<IProgressMonitor> performExport)
        {
            performExport(new SilentProgressMonitor());
        }
    }
}
