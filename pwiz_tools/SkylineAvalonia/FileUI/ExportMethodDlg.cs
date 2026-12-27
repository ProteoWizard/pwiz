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
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Pwiz.Gui.Dialogs;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.Extensions;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Graphs;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// Exports the transitions of the document as a transition list for an instrument, as Skyline's
/// ExportMethodDlg does for File > Export > Transition List (Export Transition List): the instrument type,
/// whether to write one list, one per protein, or several of a most number of transitions, whether proteins
/// may be split between lists, what to optimize, the method type, and the dwell time or run duration for
/// the instruments that take one, and the options each instrument has. OK asks for the file to write, writes
/// the list, and closes the dialog with true; Cancel gives false. For File > Export > Method it offers the
/// instruments with methods, and asks for a template. For File > Export > Isolation List (Export Isolation
/// List) it offers the instruments that take an isolation list and writes one, as Skyline's does.
/// Skyline's waters_connect methods and its graphs of the frames of a timsTOF method are not here.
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

    private readonly TextBlock _methodCount = new() { Name = "labelMethodNum" };
    private readonly CheckBox _sortByMz = Option("Order by m/z",
        "If checked, the exported method is ordered by m/z values in ascending order (precursor m/z, then product m/z when applicable) for optimized quadrupole switching.");
    private readonly ComboBox _polarity = new()
    {
        MinWidth = 220,
        // In the order of ExportPolarity
        ItemsSource = new[] { "All", "Positive only", "Negative only", "Separated by polarity" }
    };
    private readonly ComboBox _tuning = new() { MinWidth = 220, ItemsSource = ExportOptimize.CompensationVoltageTuneTypes, SelectedIndex = 0 };
    private readonly StackPanel _tuningPanel;
    private readonly TextBox _accumulationTime = NumberBox();
    private readonly TextBox _primaryCount = NumberBox();
    private readonly StackPanel _primaryCountPanel;
    private readonly Button _graph = new() { Name = "btnGraph", Content = "Graph..." };
    private readonly CheckBox _energyRamp = Option("Add energy ramp", "Add Energy Ramp column required by some version of Thermo TSQ software");
    private readonly CheckBox _triggerReference = Option("Add trigger & reference",
        "Add Trigger and Reference columns required by some version of Thermo TSQ software");
    private readonly CheckBox _startAndEndRts = Option("Use start & end RTs",
        "Exports a start and end time, rather than a retention time and a window.");
    private readonly CheckBox _slens = Option("Write S-Lens values",
        "Write the S-lens column for Thermo instruments. For transitions without an explicit S-lens value, 50 is used.");
    private readonly CheckBox _tune3 = Option("Tune v3+", "Output in a format compatible with Tune v3 and higher.");
    private readonly CheckBox _writeCoV = Option("Write FAIMS CV values",
        "Write the FAIMS compensation voltage column for Thermo TSQ instruments.");
    private readonly CheckBox _sureQuant = Option("Create SureQuant method", null);
    private readonly TextBlock _intensityThresholdLabel = new();
    private readonly TextBox _intensityThreshold = NumberBox();
    private readonly TextBox _intensityThresholdMin = NumberBox();
    private readonly StackPanel _intensityThresholdMinPanel;
    private readonly StackPanel _sureQuantPanel;
    private readonly CheckBox _multiQuant = Option("Create MultiQuant method",
        "Exports a MultiQuant compatible analysis method to the same directory and base name as the Analyst acquisition method.");
    private readonly CheckBox _sciexOsQuant = Option("Create SCIEX OS Quant method",
        "Exports a SCIEX OS Quant compatible analysis method to the same directory and base name as the Analyst acquisition method.");
    private readonly TextBox _xicWidth = NumberBox();
    private readonly StackPanel _xicWidthPanel;
    private readonly CheckBox _edcMass = Option("Write EDC mass",
        "If checked, exports Enhanced Duty Cycle (EDC) values for Waters methods. These values will be the m/z of the top ranked transition of the precursor. If unchecked, zeros will be written in their place.");
    private readonly TextBox _ms1RepetitionTime = NumberBox();
    private readonly StackPanel _ms1RepetitionTimePanel;

    // Counting the methods takes exporting them to memory, on a thread of its own, one count at a time
    private bool _countingMethods;
    private bool _countAgain;
    private bool _closed;

    private readonly TextBox _templateFile = new() { Name = "textTemplateFile" };

    private readonly ExportFileType _fileType;

    public ExportMethodDlg(MainWindow mainWindow, SrmDocument document, ExportFileType fileType = ExportFileType.List)
    {
        _mainWindow = mainWindow;
        _document = document;
        _fileType = fileType;
        Title = fileType switch
        {
            ExportFileType.IsolationList => "Export Isolation List",
            ExportFileType.Method => "Export Method",
            _ => "Export Transition List"
        };
        // As the mode helper of Skyline's dialogs: "molecule lists" for proteins in the small molecule interface
        _protein.Content = Helpers.PeptideToMoleculeTextMapper.Translate((string)_protein.Content!, mainWindow.ModeUI);
        _ignoreProteins.Content = Helpers.PeptideToMoleculeTextMapper.Translate((string)_ignoreProteins.Content!, mainWindow.ModeUI);
        Width = 400;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var instrumentTypes = fileType switch
        {
            ExportFileType.IsolationList => ExportInstrumentType.ISOLATION_LIST_TYPES,
            // The templates of waters_connect are on its server, which this dialog cannot browse
            ExportFileType.Method => ExportInstrumentType.METHOD_TYPES
                .Where(type => type != ExportInstrumentType.WATERS_XEVO_TQ_WATERS_CONNECT).ToArray(),
            _ => ExportInstrumentType.TRANSITION_LIST_TYPES
        };
        _instrument.ItemsSource = instrumentTypes;
        _instrument.SelectedItem = InitialInstrumentType(document, instrumentTypes);

        var strategy = Helpers.ParseEnum(Settings.Default.ExportMethodStrategy, ExportStrategy.Single);
        _single.IsChecked = strategy != ExportStrategy.Protein && strategy != ExportStrategy.Buckets;
        _protein.IsChecked = strategy == ExportStrategy.Protein;
        _buckets.IsChecked = strategy == ExportStrategy.Buckets;
        _ignoreProteins.IsChecked = strategy == ExportStrategy.Buckets && Settings.Default.ExportIgnoreProteins;
        ShowMaxTransitions();
        UpdateOptimizeTypes();

        _dwellTime.Text = Settings.Default.ExportMethodDwellTime.ToString(CultureInfo.CurrentCulture);
        _runLength.Text = Settings.Default.ExportMethodRunLength.ToString(CultureInfo.CurrentCulture);
        ShowOptionSettings();
        _tuningPanel = Labeled("Tune:", _tuning);
        _primaryCountPanel = Labeled("Primary transitions:", _primaryCount);
        _intensityThresholdMinPanel = Labeled("Minimum intensity threshold:", _intensityThresholdMin);
        _sureQuantPanel = new StackPanel { Spacing = 3 };
        _sureQuantPanel.Children.Add(_sureQuant);
        _sureQuantPanel.Children.Add(_intensityThresholdLabel);
        _sureQuantPanel.Children.Add(_intensityThreshold);
        _sureQuantPanel.Children.Add(_intensityThresholdMinPanel);
        _xicWidthPanel = Labeled("XIC Width (Da):", _xicWidth);
        _ms1RepetitionTimePanel = Labeled("MS1 repetition time:", _ms1RepetitionTime);
        _methodType.ItemsSource = new[] { ExportMethodType.Standard, ExportMethodType.Scheduled, ExportMethodType.Triggered }
            .Select(type => type.GetLocalizedString()).ToList();
        SelectMethodType(Helpers.ParseEnum(Settings.Default.ExportMethodType, ExportMethodType.Standard));
        if (GetStrategyError() != null)
            _single.IsChecked = true;
        UpdateControls();
        bool wasFullScanInstrument = IsFullScanInstrument;
        _instrument.SelectionChanged += (_, _) =>
        {
            if (wasFullScanInstrument != IsFullScanInstrument)
                ShowMaxTransitions();
            wasFullScanInstrument = IsFullScanInstrument;
            SelectMethodType(MethodType);
            UpdateOptimizeTypes();
            CheckStrategy();
            UpdateControls();
            UpdateTemplateFile();
        };
        _methodType.SelectionChanged += (_, _) =>
        {
            if (GetMethodTypeError(MethodType) is { } error)
            {
                SelectMethodType(ExportMethodType.Standard);
                ShowError(error, _methodType);
            }
            UpdateControls();
        };
        foreach (var strategyButton in new[] { _single, _protein, _buckets })
        {
            strategyButton.IsCheckedChanged += (_, _) =>
            {
                CheckStrategy();
                UpdateControls();
            };
        }
        _optimizing.SelectionChanged += (_, _) => UpdateControls();
        _tuning.SelectionChanged += (_, _) => CountMethods();
        _polarity.SelectionChanged += (_, _) => CountMethods();
        _ignoreProteins.IsCheckedChanged += (_, _) => CountMethods();
        _maxTransitions.TextChanged += (_, _) => CountMethods();
        _primaryCount.TextChanged += (_, _) => CountMethods();
        _sureQuant.IsCheckedChanged += (_, _) =>
        {
            ShowIntensityThreshold();
            UpdateControls();
        };
        _sciexOsQuant.IsCheckedChanged += (_, _) => UpdateControls();
        _graph.Click += async (_, _) => await ShowSchedulingGraph();
        Closed += (_, _) => _closed = true;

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
        var methods = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        methods.Children.Add(new TextBlock { Text = "Methods:" });
        methods.Children.Add(_methodCount);
        panel.Children.Add(methods);
        panel.Children.Add(_sortByMz);
        panel.Children.Add(_sciexOsQuant);
        panel.Children.Add(_xicWidthPanel);
        panel.Children.Add(_sureQuantPanel);
        if (document.IsMixedPolarity())
            AddField(panel, "Polarity:", _polarity);
        AddField(panel, "Optimizing:", _optimizing);
        panel.Children.Add(_tuningPanel);
        panel.Children.Add(_ms1RepetitionTimePanel);
        AddField(panel, "Method type:", _methodType);
        panel.Children.Add(_dwellLabel);
        panel.Children.Add(_dwellTime);
        panel.Children.Add(_accumulationTime);
        panel.Children.Add(_runLength);
        panel.Children.Add(_primaryCountPanel);
        foreach (var option in new[] { _energyRamp, _triggerReference, _startAndEndRts, _slens, _tune3, _writeCoV, _multiQuant, _edcMass })
            panel.Children.Add(option);
        panel.Children.Add(_graph);
        if (fileType == ExportFileType.Method)
        {
            UpdateTemplateFile();
            var browse = new Button { Name = "btnBrowseTemplate", Content = "Browse...", Margin = new Thickness(6, 0, 0, 0) };
            browse.Click += async (_, _) => await BrowseTemplate();
            var templateRow = new DockPanel();
            DockPanel.SetDock(browse, PanelDock.Right);
            templateRow.Children.Add(browse);
            templateRow.Children.Add(_templateFile);
            AddField(panel, "Template file:", templateRow);
            templateRow.HorizontalAlignment = HorizontalAlignment.Stretch;
        }

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += async (_, _) => await OkDialog();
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

    /// <summary>A checkbox for an option only some instruments have.</summary>
    private static CheckBox Option(string text, string? tip)
    {
        var checkBox = new CheckBox { Content = text };
        if (tip != null)
            ToolTip.SetTip(checkBox, new TextBlock { Text = tip, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 360 });
        return checkBox;
    }

    private static TextBox NumberBox() => new() { Width = 100, HorizontalAlignment = HorizontalAlignment.Left };

    /// <summary>A control below its label, to show and hide together.</summary>
    private static StackPanel Labeled(string label, Control control)
    {
        var panel = new StackPanel { Spacing = 3 };
        AddField(panel, label, control);
        return panel;
    }

    private bool IsFullScanInstrument => ExportInstrumentType.IsFullScanInstrumentType(InstrumentType);

    private bool OptimizingCoV => Equals(_optimizing.SelectedItem, ExportOptimize.COV);

    /// <summary>Sets the options of the instruments as they were last exported with.</summary>
    private void ShowOptionSettings()
    {
        var settings = Settings.Default;
        _sortByMz.IsChecked = settings.ExportSortByMz;
        _polarity.SelectedIndex = (int) (_document.IsMixedPolarity()
            ? Helpers.ParseEnum(settings.ExportPolarityFilterEnum, ExportPolarity.all)
            : ExportPolarity.all);
        _accumulationTime.Text = settings.ExportMethodAccumulationTime.ToString(CultureInfo.CurrentCulture);
        _xicWidth.Text = settings.ExportMethodXICWidth.ToString(CultureInfo.CurrentCulture);
        _energyRamp.IsChecked = settings.ExportThermoEnergyRamp;
        _triggerReference.IsChecked = settings.ExportThermoTriggerRef;
        _multiQuant.IsChecked = settings.ExportMultiQuant;
        _sureQuant.IsChecked = settings.ExportSureQuant;
        ShowIntensityThreshold();
        _intensityThresholdMin.Text = settings.IntensityThresholdMin.ToString(CultureInfo.CurrentCulture);
        _edcMass.IsChecked = settings.ExportEdcMass;
        _primaryCount.Text = settings.PrimaryTransitionCount.ToString(CultureInfo.CurrentCulture);
        _ms1RepetitionTime.Text = settings.ExportMs1RepetitionTime.ToString(CultureInfo.CurrentCulture);
    }

    /// <summary>The threshold is a percentage of the height of a peak for a SureQuant method, and an intensity for others.</summary>
    private void ShowIntensityThreshold()
    {
        bool sureQuant = _sureQuant.IsChecked == true;
        _intensityThresholdLabel.Text = sureQuant ? "Relative intensity threshold (%):" : "Relative intensity threshold:";
        _intensityThreshold.Text = (sureQuant ? Settings.Default.IntensityThresholdPercent : Settings.Default.IntensityThresholdValue)
            .ToString(CultureInfo.CurrentCulture);
    }

    /// <summary>The most precursors of a full-scan instrument and the most transitions of others are kept apart.</summary>
    private void ShowMaxTransitions()
    {
        var text = IsFullScanInstrument ? Settings.Default.ExportMethodMaxPrec : Settings.Default.ExportMethodMaxTran;
        _maxTransitions.Text = int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int max)
            ? max.ToString(CultureInfo.CurrentCulture)
            : string.Empty;
    }

    /// <summary>What can be optimized for the instrument, keeping what is chosen if it is one.</summary>
    private void UpdateOptimizeTypes()
    {
        var prediction = _document.Settings.TransitionSettings.Prediction;
        var optimizeTypes = new List<string> { ExportOptimize.NONE, ExportOptimize.CE };
        if (prediction.DeclusteringPotential != null)
            optimizeTypes.Add(ExportOptimize.DP);
        if (prediction.CompensationVoltage != null && (InstrumentType.Contains(@"SCIEX") ||
                InstrumentType is ExportInstrumentType.THERMO_QUANTIVA or ExportInstrumentType.THERMO_ALTIS))
        {
            optimizeTypes.Add(ExportOptimize.COV);
        }
        var selected = _optimizing.SelectedItem as string;
        _optimizing.ItemsSource = optimizeTypes;
        _optimizing.SelectedIndex = Math.Max(0, optimizeTypes.IndexOf(selected ?? ExportOptimize.NONE));
    }

    /// <summary>Why the instrument cannot have the methods divided as chosen, or null when it can.</summary>
    private string? GetStrategyError()
    {
        if (IsDia && Strategy != ExportStrategy.Single)
            return "Only one method can be exported in DIA mode.";
        if (Equals(InstrumentType, ExportInstrumentType.BRUKER_TIMSTOF) && Strategy == ExportStrategy.Buckets)
            return string.Format("Multiple methods is not yet supported for {0}.", InstrumentType);
        return null;
    }

    private void CheckStrategy()
    {
        if (GetStrategyError() is not { } error)
            return;
        _single.IsChecked = true;
        ShowError(error, _single);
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

    /// <summary>
    /// Chooses the method type, or the nearest to it the instrument can do with the document: a scheduled method
    /// for a triggered one, or else a standard one.
    /// </summary>
    private void SelectMethodType(ExportMethodType methodType)
    {
        if (methodType == ExportMethodType.Triggered && GetMethodTypeError(methodType) != null)
            methodType = ExportMethodType.Scheduled;
        if (GetMethodTypeError(methodType) != null)
            methodType = ExportMethodType.Standard;
        _methodType.SelectedItem = methodType.GetLocalizedString();
    }

    /// <summary>As ExportMethodDlg.VerifySchedulingAllowed: why there cannot be a method of the type, or null.</summary>
    private string? GetMethodTypeError(ExportMethodType methodType)
    {
        if (methodType == ExportMethodType.Standard)
            return null;
        if (IsDia)
            return "Scheduled methods are not yet supported for DIA acquisition.";
        if (methodType == ExportMethodType.Triggered)
        {
            if (Equals(InstrumentType, ExportInstrumentType.THERMO_TSQ))
            {
                return TextUtil.LineSeparate(
                    string.Format("The {0} instrument lacks support for direct method export for triggered acquisition.", InstrumentType),
                    string.Format("You must export a {0} transition list and manually import it into a method file using vendor software.", ExportInstrumentType.THERMO));
            }
            if (!ExportInstrumentType.CanTriggerInstrumentType(InstrumentType))
                return string.Format("The instrument type {0} does not support triggered acquisition.", InstrumentType);
            if (!_document.Settings.HasResults && !_document.Settings.HasLibraries)
                return "Triggered acquisition requires a spectral library or imported results in order to rank transitions.";
            if (!ExportInstrumentType.CanTrigger(InstrumentType, _document, null))
                return "The current document contains peptides without enough information to rank transitions for triggered acquisition.";
        }
        if (ExportInstrumentType.CanSchedule(InstrumentType, _document))
            return null;
        if (!ExportInstrumentType.CanScheduleInstrumentType(InstrumentType, _document))
            return "Scheduled methods are not supported for the selected instrument.";
        var prediction = _document.Settings.PeptideSettings.Prediction;
        if (prediction.RetentionTime == null)
        {
            return prediction.UseMeasuredRTs
                ? "To export a scheduled list, you must first choose a retention time predictor in Peptide Settings / Prediction, or import results for all peptides in the document."
                : "To export a scheduled list, you must first choose a retention time predictor in Peptide Settings / Prediction.";
        }
        if (!prediction.RetentionTime.Calculator.IsUsable)
        {
            return TextUtil.LineSeparate("Retention time prediction calculator is unable to score.", "Check the calculator settings.");
        }
        if (!prediction.RetentionTime.IsUsable)
        {
            return TextUtil.LineSeparate("Retention time predictor is unable to auto-calculate a regression.",
                "Check to make sure the document contains times for all of the required standard peptides.");
        }
        return "To export a scheduled list, you must first import results for all peptides in the document.";
    }

    /// <summary>
    /// As ExportMethodDlg.UpdateInstrumentControls and StrategyCheckChanged: shows the options the instrument has for
    /// the type of method, and enables those that apply.
    /// </summary>
    private void UpdateControls()
    {
        var instrumentType = InstrumentType;
        bool standard = MethodType == ExportMethodType.Standard;
        bool triggered = MethodType == ExportMethodType.Triggered;

        bool canOptimize;
        if (triggered && instrumentType is not (ExportInstrumentType.ABI or ExportInstrumentType.ABI_QTRAP) || IsDia)
        {
            canOptimize = false;
        }
        else
        {
            canOptimize = !IsFullScanInstrument || ExportInstrumentType.ThermoInstallationType(instrumentType) != null ||
                          instrumentType is ExportInstrumentType.ABI_TOF or ExportInstrumentType.ABI_7600 or ExportInstrumentType.THERMO_Q_EXACTIVE;
        }
        _optimizing.IsEnabled = canOptimize;
        if (!canOptimize)
            _optimizing.SelectedItem = ExportOptimize.NONE;
        _tuningPanel.IsVisible = OptimizingCoV;

        // As ExportMethodDlg.UpdateDwellControls: a standard method has a dwell time, or a run duration for the
        // instruments that are always scheduled
        bool showAccumulation = !IsDia && instrumentType == ExportInstrumentType.ABI_7600;
        bool singleDwell = ExportInstrumentType.IsSingleDwellInstrumentType(instrumentType);
        bool showDwell = standard && !singleDwell && !IsDia && !showAccumulation;
        bool showRunLength = standard && (singleDwell || IsDia) && !showAccumulation &&
                             ExportInstrumentType.IsAlwaysScheduledInstrumentType(instrumentType, _document);
        _dwellLabel.Text = showAccumulation ? "Accumulation time (ms):" : showRunLength ? "Run duration (min):" : "Dwell time (ms):";
        _dwellLabel.IsVisible = showDwell || showRunLength || showAccumulation;
        _dwellTime.IsVisible = showDwell;
        _accumulationTime.IsVisible = showAccumulation;
        _runLength.IsVisible = showRunLength;
        _primaryCountPanel.IsVisible = triggered;
        _graph.IsVisible = !standard;

        bool isThermo = instrumentType == ExportInstrumentType.THERMO;
        bool isQuantiva = instrumentType is ExportInstrumentType.THERMO_QUANTIVA or ExportInstrumentType.THERMO_ALTIS;
        bool isFusion = instrumentType == ExportInstrumentType.THERMO_FUSION && _sureQuant.IsChecked != true;
        _energyRamp.IsVisible = _triggerReference.IsVisible = isThermo && MethodType == ExportMethodType.Scheduled;
        _startAndEndRts.IsVisible = isQuantiva || isThermo && !standard;
        _slens.IsVisible = isQuantiva || isThermo;
        _tune3.IsVisible = isFusion;
        _writeCoV.IsVisible = isQuantiva || isFusion || instrumentType == ExportInstrumentType.THERMO_STELLAR;
        _writeCoV.IsEnabled = !OptimizingCoV;
        if (OptimizingCoV)
            _writeCoV.IsChecked = true;
        _sureQuantPanel.IsVisible = _fileType == ExportFileType.Method &&
            instrumentType is ExportInstrumentType.THERMO_EXPLORIS or ExportInstrumentType.THERMO_FUSION_LUMOS or ExportInstrumentType.THERMO_ECLIPSE;
        _intensityThresholdMinPanel.IsVisible = _sureQuant.IsChecked == true;
        _multiQuant.IsVisible = instrumentType == ExportInstrumentType.ABI_TOF;
        _sciexOsQuant.IsVisible = instrumentType == ExportInstrumentType.ABI_7600;
        _xicWidthPanel.IsVisible = _sciexOsQuant.IsVisible && _sciexOsQuant.IsChecked == true;
        _ms1RepetitionTimePanel.IsVisible = instrumentType == ExportInstrumentType.BRUKER_TIMSTOF && _fileType == ExportFileType.Method;
        _edcMass.IsVisible = instrumentType is ExportInstrumentType.WATERS_SYNAPT_TRANSFER or
            ExportInstrumentType.WATERS_SYNAPT_TRAP or ExportInstrumentType.WATERS_XEVO_QTOF;
        if (_edcMass.IsVisible)
        {
            _edcMass.IsEnabled = !_document.GetPrecursorsWithoutTopRank(0, null).Any();
            if (!_edcMass.IsEnabled)
                _edcMass.IsChecked = false;
        }

        // As ExportMethodDlg.UpdateMaxLabel: a scheduled method limits what is measured at once, and the methods of
        // full-scan instruments are of precursors
        var measured = IsFullScanInstrument ? "precursors" : "transitions";
        _maxTransitionsLabel.Text = string.Format(standard ? "Max {0} per sample injection:" : "Max concurrent {0}:", measured);
        bool buckets = Strategy == ExportStrategy.Buckets;
        _maxTransitions.IsEnabled = buckets;
        // As ExportMethodDlg.UpdateMaxTransitions and comboTargetType_SelectedIndexChanged: proteins are ignored
        // only in splitting into many methods, which ignores them for a scheduled method
        _ignoreProteins.IsEnabled = buckets;
        if (!buckets)
            _ignoreProteins.IsChecked = false;
        else if (!standard)
            _ignoreProteins.IsChecked = true;
        CountMethods();
    }

    /// <summary>Shows how many methods there will be, once they have been counted.</summary>
    private void CountMethods()
    {
        if (_countingMethods)
        {
            _countAgain = true;
            return;
        }
        if (IsDia)
        {
            _methodCount.Text = (PolarityFilter == ExportPolarity.separate ? 2 : 1).ToString(CultureInfo.CurrentCulture);
            return;
        }
        var properties = GetExportProperties((_, _) => { });
        if (properties == null)
        {
            _methodCount.Text = string.Empty;
            return;
        }
        if (properties.ExportStrategy == ExportStrategy.Single)
        {
            _methodCount.Text = 1.ToString(CultureInfo.CurrentCulture);
            return;
        }
        _methodCount.Text = @"...";
        _countingMethods = true;
        var instrumentType = InstrumentType;
        ActionUtil.RunAsync(() =>
        {
            int? count = null;
            try
            {
                count = properties.ExportFile(instrumentType, _fileType, null, _document, null)?.MemoryOutput?.Count;
            }
            catch (Exception)
            {
                // Exporting to a file reports what is wrong: here there is only no count
            }
            Dispatcher.UIThread.Post(() =>
            {
                _countingMethods = false;
                if (_closed)
                    return;
                _methodCount.Text = count?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
                if (!_countAgain)
                    return;
                _countAgain = false;
                CountMethods();
            });
        }, @"Method Counter");
    }

    private ExportPolarity PolarityFilter => (ExportPolarity) Math.Max(0, _polarity.SelectedIndex);

    /// <summary>As ExportMethodDlg.ShowSchedulingGraph: the concurrent transitions with the window of the document.</summary>
    private async Task ShowSchedulingGraph()
    {
        var view = new RetentionTimeSchedulingView();
        view.ShowScheduling(_document, Array.Empty<double>());
        var ok = new Button { Content = "OK", IsDefault = true, IsCancel = true, MinWidth = 80,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        var dock = new DockPanel();
        DockPanel.SetDock(ok, PanelDock.Bottom);
        dock.Children.Add(ok);
        dock.Children.Add(view);
        var window = new Window { Title = "Method Scheduling", Width = 700, Height = 480, Content = dock,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        ok.Click += (_, _) => window.Close();
        await window.ShowDialog(this);
    }

    /// <summary>
    /// As ExportMethodDlg.ValidateSettings for a transition list: the properties to export with, or null
    /// after saying with <paramref name="showError"/> what is wrong and in which control.
    /// </summary>
    private ExportDlgProperties? GetExportProperties(Action<string, Control> showError)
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
            PolarityFilter = PolarityFilter,
            SortByMz = _sortByMz.IsChecked == true,
            InclusionList = IsFullScanInstrument && ExportInstrumentType.IsInclusionListMethod(_document),
            UseSlens = IsChosen(_slens),
            WriteCompensationVoltages = IsChosen(_writeCoV),
            AddEnergyRamp = IsChosen(_energyRamp),
            AddTriggerReference = IsChosen(_triggerReference),
            Tune3 = IsChosen(_tune3),
            ExportMultiQuant = IsChosen(_multiQuant),
            ExportSureQuant = _sureQuantPanel.IsVisible && _sureQuant.IsChecked == true,
            ExportSciexOSQuant = IsChosen(_sciexOsQuant),
            RetentionStartAndEnd = IsChosen(_startAndEndRts),
            ExportEdcMass = IsChosen(_edcMass),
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
        else if (OptimizingCoV)
        {
            properties.OptimizeType = (string) _tuning.SelectedItem!;
            var tuneLevel = CompensationVoltageParameters.GetTuneLevel(properties.OptimizeType);
            if (GetTuningError(tuneLevel) is { } tuningError)
            {
                showError(tuningError, _tuning);
                return null;
            }
            properties.OptimizeStepSize = prediction.CompensationVoltage.GetStepSize(tuneLevel);
            properties.OptimizeStepCount = prediction.CompensationVoltage.GetStepCount(tuneLevel);
            properties.PrimaryTransitionCount = 1;
        }

        int maxInstrumentTrans = _document.Settings.TransitionSettings.Instrument.MaxTransitions ??
                                 TransitionInstrument.MAX_TRANSITION_MAX;
        int maxVal = maxInstrumentTrans;
        var maxName = _maxTransitionsLabel.Text!.TrimEnd(':');
        if (properties.ExportStrategy == ExportStrategy.Buckets)
        {
            if (string.IsNullOrWhiteSpace(_maxTransitions.Text))
            {
                showError(string.Format(CultureInfo.CurrentCulture, "{0} must contain a value.", maxName), _maxTransitions);
                return null;
            }
            if (!TryGetNumber(_maxTransitions, maxName, IsFullScanInstrument ? AbstractMassListExporter.MAX_TRANS_PER_INJ_MIN : MAX_TRANS_PER_INJ_MIN,
                    maxInstrumentTrans, showError, out double max))
                return null;
            maxVal = (int)max;
        }
        // The most of a full-scan instrument is of precursors, whose transitions need not fit
        string? fitError = IsFullScanInstrument ? null : ExportProperties.ValidatePrecursorFit(_document, maxVal, properties.OptimizeType,
            properties.OptimizeStepCount, properties.PrimaryTransitionCount);
        if (fitError != null)
        {
            showError(fitError, _maxTransitions);
            return null;
        }
        properties.MaxTransitions = maxVal;
        properties.MethodType = MethodType;

        if (_dwellTime.IsVisible)
        {
            if (!TryGetNumber(_dwellTime, "Dwell time (ms)", AbstractMassListExporter.DWELL_TIME_MIN, AbstractMassListExporter.DWELL_TIME_MAX, showError, out double dwellTime))
                return null;
            properties.DwellTime = (int)dwellTime;
        }
        if (_runLength.IsVisible)
        {
            if (!TryGetNumber(_runLength, "Run duration (min)", AbstractMassListExporter.RUN_LENGTH_MIN, AbstractMassListExporter.RUN_LENGTH_MAX, showError, out double runLength, false))
                return null;
            properties.RunLength = runLength;
        }
        if (_primaryCountPanel.IsVisible)
        {
            if (!TryGetNumber(_primaryCount, "Primary transitions", AbstractMassListExporter.PRIMARY_COUNT_MIN, AbstractMassListExporter.PRIMARY_COUNT_MAX, showError, out double primaryCount))
                return null;
            properties.PrimaryTransitionCount = (int)primaryCount;
        }
        if (_accumulationTime.IsVisible)
        {
            if (!TryGetNumber(_accumulationTime, "Accumulation time (ms)", AbstractMassListExporter.ACCUMULATION_TIME_MIN, AbstractMassListExporter.ACCUMULATION_TIME_MAX, showError, out double accumulationTime, false))
                return null;
            properties.AccumulationTime = accumulationTime;
        }
        if (_xicWidthPanel.IsVisible)
        {
            if (!TryGetNumber(_xicWidth, "XIC Width (Da)", AbiMassListExporter.XIC_WIDTH_MIN, AbiMassListExporter.XIC_WIDTH_MAX, showError, out double xicWidth, false))
                return null;
            properties.XICWidth = xicWidth;
        }
        if (_sureQuantPanel.IsVisible)
        {
            bool sureQuant = properties.ExportSureQuant;
            if (!TryGetNumber(_intensityThreshold, "Relative intensity threshold", 0, sureQuant ? 100 : double.MaxValue, showError, out double threshold, false, true))
                return null;
            if (sureQuant)
                properties.IntensityThresholdPercent = threshold;
            else
                properties.IntensityThresholdValue = threshold;
            if (sureQuant)
            {
                if (!TryGetNumber(_intensityThresholdMin, "Minimum intensity threshold", 0, double.MaxValue, showError, out double thresholdMin, false, true))
                    return null;
                properties.IntensityThresholdMin = thresholdMin;
            }
        }
        if (_ms1RepetitionTimePanel.IsVisible)
        {
            if (!TryGetNumber(_ms1RepetitionTime, "MS1 repetition time", 0, double.MaxValue, showError, out double ms1RepetitionTime, false, true))
                return null;
            properties.Ms1RepetitionTime = ms1RepetitionTime;
        }

        // A scheduled method uses the average retention times of the replicates if the settings say to, or else
        // the times of the last replicate, unless OkDialog asks which
        if (properties.MethodType != ExportMethodType.Standard)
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

    /// <summary>Whether an option is checked and is one the instrument has.</summary>
    private static bool IsChosen(CheckBox option) => option.IsVisible && option.IsChecked == true;

    /// <summary>What a tune of the compensation voltages needs of the one before it, or null when it has it.</summary>
    private string? GetTuningError(CompensationVoltageParameters.Tuning tuneLevel)
    {
        var (needed, level, neededLevel) = tuneLevel switch
        {
            CompensationVoltageParameters.Tuning.medium => (CompensationVoltageParameters.Tuning.rough, "medium", "rough"),
            CompensationVoltageParameters.Tuning.fine => (CompensationVoltageParameters.Tuning.medium, "fine", "medium"),
            _ => (CompensationVoltageParameters.Tuning.none, string.Empty, string.Empty)
        };
        if (needed == CompensationVoltageParameters.Tuning.none)
            return null;
        var missing = _document.GetMissingCompensationVoltages(needed).ToList();
        if (missing.Count == 0)
            return null;
        missing.Insert(0, string.Format("Cannot export {0} tune transition list. The following precursors are missing {1} tune results:", level, neededLevel));
        return TextUtil.LineSeparate(missing);
    }

    /// <summary>
    /// As ExportMethodDlg.OkDialog: what the user should know is missing from the compensation voltages to be
    /// exported, or null.
    /// </summary>
    private string? GetCompensationVoltageWarning(SrmDocument document)
    {
        bool writeFaims = IsChosen(_writeCoV);
        if (OptimizingCoV || !writeFaims && document.Settings.TransitionSettings.Prediction.CompensationVoltage == null)
            return null;
        var lines = new List<string>();
        if (writeFaims)
        {
            AddMissing(CompensationVoltageParameters.Tuning.fine, "You are missing compensation voltages for the following:");
            if (lines.Count > 0)
                lines.Add("You can set explicit compensation voltages for these, or add their values to a document optimization library in Transition Settings under the Prediction tab.");
        }
        else
        {
            var highest = document.HighestCompensationVoltageTuning();
            switch (highest)
            {
                case CompensationVoltageParameters.Tuning.fine:
                    AddMissing(highest, "You are missing fine tune optimized compensation voltages for the following:");
                    break;
                case CompensationVoltageParameters.Tuning.medium:
                    lines.Add("You are missing fine tune optimized compensation voltages.");
                    AddMissing(highest, "You are missing medium tune optimized compensation voltages for the following:");
                    break;
                case CompensationVoltageParameters.Tuning.rough:
                    lines.Add("You have only rough tune optimized compensation voltages.");
                    AddMissing(highest, "You are missing any optimized compensation voltages for the following:");
                    break;
                default:
                    lines.Add("Your document does not contain compensation voltage results, but compensation voltage is set under transition settings.");
                    break;
            }
        }
        if (lines.Count == 0)
            return null;
        lines.Add("Are you sure you want to continue?");
        return TextUtil.LineSeparate(lines);

        void AddMissing(CompensationVoltageParameters.Tuning tuneLevel, string message)
        {
            var missing = document.GetMissingCompensationVoltages(tuneLevel).ToList();
            if (missing.Count == 0)
                return;
            lines.Add(message);
            lines.AddRange(missing);
        }
    }

    /// <summary>As MessageBoxHelper.ValidateNumberTextBox and ValidateDecimalTextBox with a minimum and a maximum.</summary>
    private static bool TryGetNumber(TextBox textBox, string name, double min, double max, Action<string, Control> showError,
        out double value, bool integer = true, bool allowMin = false)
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
            showError(string.Format(CultureInfo.CurrentCulture,
                integer ? "{0} must contain an integer." : "{0} must contain a decimal value.", name), textBox);
            return false;
        }
        // The least value is itself allowed for an integer, but for a decimal only when so asked
        allowMin |= integer;
        if (value < min || !allowMin && value == min)
        {
            showError(string.Format(CultureInfo.CurrentCulture,
                allowMin ? "{0} must be greater than or equal to {1}." : "{0} must be greater than {1}.", name, min), textBox);
            return false;
        }
        if (value > max)
        {
            showError(string.Format(CultureInfo.CurrentCulture, "{0} must be less than or equal to {1}.", name, max), textBox);
            return false;
        }
        return true;
    }

    /// <summary>
    /// As ExportMethodDlg.OkDialog: checks the template and the settings against the instrument, asks how to schedule
    /// when there is a choice, then for the file, and writes it.
    /// </summary>
    private async Task OkDialog()
    {
        if (_fileType == ExportFileType.Method && GetTemplateError() is { } templateError)
        {
            ShowError(templateError, _templateFile);
            return;
        }
        if (GetAnalyzerError() is { } analyzerError)
        {
            ShowError(analyzerError, _instrument);
            return;
        }
        if (!_document.HasAllRetentionTimeStandards() &&
            !await MultiButtonMsgDlg.ShowOkCancel(this, TextUtil.LineSeparate(
                "The document does not contain all of the retention time standard peptides.",
                "You will not be able to use retention time prediction with acquired results.",
                "Are you sure you want to continue?")))
        {
            return;
        }
        var properties = GetExportProperties(ShowError);
        if (properties == null)
            return;
        if (properties.MethodType != ExportMethodType.Standard && ExportProperties.HasMultipleSchedulingOptions(_document))
        {
            var instrumentType = InstrumentType;
            bool triggered = properties.MethodType == ExportMethodType.Triggered;
            var schedulingDlg = new SchedulingOptionsDlg(_document, replicate =>
                !triggered || ExportInstrumentType.CanTrigger(instrumentType, _document, replicate));
            if (await schedulingDlg.ShowDialog<SchedulingOptionsDlg.Choice?>(this) is not { } choice)
                return;
            properties.SchedulingAlgorithm = choice.Algorithm;
            properties.SchedulingReplicateNum = choice.ReplicateNum;
        }
        if (OptimizingCoV)
        {
            var unranked = _document.GetPrecursorsWithoutTopRank(0, properties.SchedulingReplicateNum).ToList();
            if (unranked.Count > 0)
            {
                unranked.Insert(0, "Compensation voltage optimization should be run on one transition per peptide, and the best transition cannot be determined for the following precursors:");
                unranked.Add("Provide transition ranking information through imported results, a spectral library, or choose only one target transition per precursor.");
                if (!await MultiButtonMsgDlg.ShowOkCancel(this, TextUtil.LineSeparate(unranked)))
                    return;
                properties.PrimaryTransitionCount = 0;
            }
        }
        if (await MatchInstrument(_document) is not { } document)
            return;
        if (GetCompensationVoltageWarning(document) is { } warning && !await MultiButtonMsgDlg.ShowOkCancel(this, warning))
            return;
        if (InstrumentType == ExportInstrumentType.BRUKER_TIMSTOF &&
            BrukerTimsTofIsolationListExporter.CheckIonMobilities(document, properties, _templateFile.Text) is { Length: > 0 } mobilityError)
        {
            ShowError(mobilityError, _instrument);
            return;
        }
        await ChooseFileAndExport(properties, document);
    }

    /// <summary>What is wrong with the template of a method, or null for one that can be used.</summary>
    private string? GetTemplateError()
    {
        if (IsDia && InstrumentType is ExportInstrumentType.AGILENT_TOF or ExportInstrumentType.ABI_TOF or ExportInstrumentType.THERMO_LTQ)
            return string.Format("Export of DIA method is not supported for {0}.", InstrumentType);
        var template = _templateFile.Text;
        if (string.IsNullOrEmpty(template))
            return "A template file is required to export a method.";
        if (IsTemplateFolder ? !Directory.Exists(template) : !File.Exists(template))
            return string.Format("The template file {0} does not exist.", template);
        return GetTemplateFolderError(template);
    }

    /// <summary>What is wrong with a folder that is to be the template of a method, or null.</summary>
    private string? GetTemplateFolderError(string folder)
    {
        return InstrumentType switch
        {
            ExportInstrumentType.AGILENT6400 when !AgilentMethodExporter.IsAgilentMethodPath(folder) => string.Format(
                "The folder {0} does not appear to contain an Agilent QQQ method template. The folder is expected to have a .m extension, and contain the file qqqacqmethod.xsd.",
                folder),
            ExportInstrumentType.AGILENT_MASSHUNTER_12_METHOD when !AgilentUltivoMethodExporter.IsMethodPath(folder) => string.Format(
                "The folder {0} does not appear to contain an Agilent MassHunter 12 method template. The folder is expected to have a .m extension.",
                folder),
            ExportInstrumentType.BRUKER_TOF when !BrukerMethodExporter.IsBrukerMethodPath(folder) => string.Format(
                "The folder {0} does not appear to contain a Bruker TOF method template. The folder is expected to have a .m extension, and contain the file submethods.xml.",
                folder),
            _ => null
        };
    }

    private bool IsTemplateFolder => InstrumentType is ExportInstrumentType.AGILENT6400 or
        ExportInstrumentType.AGILENT_MASSHUNTER_12_METHOD or ExportInstrumentType.BRUKER_TOF;

    private bool IsDia
    {
        get
        {
            return IsFullScanInstrument &&
                   _document.Settings.TransitionSettings.FullScan.AcquisitionMethod == FullScanAcquisitionMethod.DIA;
        }
    }

    /// <summary>Shows the template last used for the instrument.</summary>
    private void UpdateTemplateFile()
    {
        _templateFile.Text = Settings.Default.ExportMethodTemplateList.TryGetValue(InstrumentType, out var template)
            ? template.FilePath
            : string.Empty;
    }

    private async Task BrowseTemplate()
    {
        const string title = "Method Template";
        if (IsTemplateFolder)
        {
            if (await _mainWindow.FileDialogs.ShowFolderDialog(this, title) is not { } folder)
                return;
            if (GetTemplateFolderError(folder) is { } error)
                ShowError(error, _templateFile);
            else
                _templateFile.Text = folder;
            return;
        }
        var ext = ExportInstrumentType.MethodExtension(InstrumentType);
        var path = await _mainWindow.FileDialogs.ShowOpenFileDialog(this, new FileDialogOptions
        {
            Title = title,
            FileName = _templateFile.Text,
            Filter = TextUtil.FileDialogFilterAll(string.Format("{0} Method", InstrumentType), ext),
        });
        if (path != null)
            _templateFile.Text = path;
    }

    /// <summary>What is wrong with the full-scan settings for the instrument, or null.</summary>
    private string? GetAnalyzerError()
    {
        var fullScan = _document.Settings.TransitionSettings.FullScan;
        if (IsDia && fullScan.IsolationScheme.FromResults)
            return "The DIA isolation list must have prespecified windows.";
        (FullScanMassAnalyzerType Type, string Name) analyzer;
        switch (InstrumentType)
        {
            case ExportInstrumentType.AGILENT_TOF:
            case ExportInstrumentType.ABI_TOF:
            case ExportInstrumentType.ABI_7600:
                analyzer = (FullScanMassAnalyzerType.tof, "TOF");
                break;
            case ExportInstrumentType.THERMO_Q_EXACTIVE:
                analyzer = (FullScanMassAnalyzerType.orbitrap, "Orbitrap");
                break;
            default:
                return null;
        }
        if (!InstrumentTypeSettings.CheckAnalyzer(fullScan.IsEnabledMs, fullScan.PrecursorMassAnalyzer, analyzer.Type))
            return string.Format("The precursor mass analyzer type is not set to {0} in Transition Settings (under the Full Scan tab).", analyzer.Name);
        if (!InstrumentTypeSettings.CheckAnalyzer(fullScan.IsEnabledMsMs, fullScan.ProductMassAnalyzer, analyzer.Type))
            return string.Format("The product mass analyzer type is not set to {0} in Transition Settings (under the Full Scan tab).", analyzer.Name);
        return null;
    }

    /// <summary>
    /// The document to export for the instrument: with its collision energy and declustering potential replaced by the
    /// defaults of the instrument if they are for another and the user says to, or null when the user cancels.
    /// </summary>
    private async Task<SrmDocument?> MatchInstrument(SrmDocument document)
    {
        var instrumentType = InstrumentType;
        if (ExportInstrumentType.IsFullScanInstrumentType(instrumentType))
        {
            if (!Equals(document.Settings.TransitionSettings.Prediction.OptimizedMethodType, OptimizedMethodType.Transition))
                return document;
            if (!await MultiButtonMsgDlg.ShowOkCancel(this, TextUtil.LineSeparate(
                    "The transition prediction settings for this document are set to use optimized values by transition.",
                    "Using optimized values by transition is invalid for this instrument type. Would you like to use optimized values by precursor instead?")))
            {
                return null;
            }
            return document.ChangeSettings(document.Settings.ChangeTransitionPrediction(
                predict => predict.ChangeOptimizedMethodType(OptimizedMethodType.Precursor)));
        }
        var prediction = document.Settings.TransitionSettings.Prediction;
        var ceName = prediction.CollisionEnergy?.Name;
        // The software of a timsTOF puts the collision energy in its methods
        var ceNameDefault = Equals(instrumentType, ExportInstrumentType.BRUKER_TIMSTOF)
            ? CollisionEnergyList.ELEMENT_NONE
            : instrumentType.Split(' ')[0];
        bool ceInSynch = InstrumentTypeSettings.IsInSynchPredictor(ceName, ceNameDefault);
        var dpName = prediction.DeclusteringPotential?.Name;
        var dpNameDefault = instrumentType == ExportInstrumentType.ABI ? instrumentType.Split(' ')[0] : null;
        bool dpInSynch = dpNameDefault == null || InstrumentTypeSettings.IsInSynchPredictor(dpName, dpNameDefault);
        bool ceMismatch = !ceInSynch && Settings.Default.CollisionEnergyList.Keys.Any(name => name.StartsWith(ceNameDefault, StringComparison.Ordinal));
        bool dpMismatch = !dpInSynch && Settings.Default.DeclusterPotentialList.Keys.Any(name => name.StartsWith(dpNameDefault!, StringComparison.Ordinal));
        if (!ceMismatch && !dpMismatch)
            return document;
        var lines = new List<string>
        {
            string.Format("The settings for this document do not match the instrument type {0}:", instrumentType),
            string.Empty
        };
        if (!ceInSynch)
            lines.Add("Collision Energy: " + ceName);
        if (!dpInSynch)
            lines.Add("Declustering Potential: " + (dpName ?? "None"));
        lines.Add(string.Empty);
        lines.Add("Would you like to use the defaults instead?");
        return await MultiButtonMsgDlg.ShowYesNoCancel(this, TextUtil.LineSeparate(lines)) switch
        {
            MessageResult.Yes => InstrumentTypeSettings.ChangeDocument(document, ceNameDefault, dpNameDefault),
            MessageResult.No => document,
            _ => null
        };
    }

    private async Task ChooseFileAndExport(ExportDlgProperties properties, SrmDocument document)
    {
        var instrumentType = InstrumentType;
        var (ext, fileKind) = _fileType switch
        {
            ExportFileType.IsolationList => (ExportInstrumentType.IsolationListExtension(instrumentType), "Isolation List"),
            ExportFileType.Method => (ExportInstrumentType.MethodExtension(instrumentType), "Method"),
            _ => (ExportInstrumentType.TransitionListExtension(instrumentType), "Transition List")
        };
        var path = await _mainWindow.FileDialogs.ShowSaveFileDialog(this, new FileDialogOptions
        {
            Title = Title,
            DefaultExt = ext,
            Filter = TextUtil.FileDialogFilterAll(fileKind, ext),
        });
        if (path != null)
            await Export(properties, document, instrumentType, path);
    }

    private async Task Export(ExportDlgProperties properties, SrmDocument document, string instrumentType, string path)
    {
        var template = _fileType == ExportFileType.Method ? _templateFile.Text : null;
        try
        {
            var export = new ProgressWaitBroker(progressMonitor =>
            {
                properties.ProgressMonitor = progressMonitor;
                properties.ExportFile(instrumentType, _fileType, path, document, template);
            });
            bool completed = await LongWaitDlg.PerformWork(this, Title!, "Exporting...", export.PerformWork);
            if (!completed)
                return;
        }
        catch (Exception e)
        {
            await MessageDialog.ShowAsync(this, string.Join(Environment.NewLine, "An error occurred attempting to export.", e.Message), MainWindow.AppName);
            return;
        }
        Settings.Default.ExportDirectory = Path.GetDirectoryName(path);
        Settings.Default.ExportInstrumentType = instrumentType;
        Settings.Default.ExportCEPredictorName = document.Settings.TransitionSettings.Prediction.CollisionEnergy?.Name;
        Settings.Default.ExportMethodStrategy = properties.ExportStrategy.ToString();
        Settings.Default.ExportIgnoreProteins = properties.IgnoreProteins;
        if (properties.ExportStrategy == ExportStrategy.Buckets)
        {
            var max = properties.MaxTransitions?.ToString(CultureInfo.InvariantCulture);
            if (IsFullScanInstrument)
                Settings.Default.ExportMethodMaxPrec = max;
            else
                Settings.Default.ExportMethodMaxTran = max;
        }
        Settings.Default.ExportMethodType = properties.MethodType.ToString();
        if (_dwellTime.IsVisible)
            Settings.Default.ExportMethodDwellTime = properties.DwellTime;
        if (_runLength.IsVisible)
            Settings.Default.ExportMethodRunLength = properties.RunLength;
        SaveOptionSettings(properties);
        if (template != null)
        {
            Settings.Default.ExportMethodTemplateList =
                Settings.Default.ExportMethodTemplateList.ChangeValue(new MethodTemplateFile(instrumentType, template));
        }
        Close(true);
    }

    /// <summary>Remembers the options the instrument has, leaving those it does not as they were.</summary>
    private void SaveOptionSettings(ExportDlgProperties properties)
    {
        var settings = Settings.Default;
        settings.ExportSortByMz = properties.SortByMz;
        if (_document.IsMixedPolarity())
            settings.ExportPolarityFilterEnum = properties.PolarityFilter.ToString();
        if (_primaryCountPanel.IsVisible)
            settings.PrimaryTransitionCount = properties.PrimaryTransitionCount;
        if (_accumulationTime.IsVisible)
            settings.ExportMethodAccumulationTime = properties.AccumulationTime;
        if (_energyRamp.IsVisible)
        {
            settings.ExportThermoEnergyRamp = properties.AddEnergyRamp;
            settings.ExportThermoTriggerRef = properties.AddTriggerReference;
        }
        if (_multiQuant.IsVisible)
            settings.ExportMultiQuant = properties.ExportMultiQuant;
        if (_sureQuantPanel.IsVisible)
        {
            settings.ExportSureQuant = properties.ExportSureQuant;
            settings.IntensityThresholdPercent = properties.IntensityThresholdPercent ?? settings.IntensityThresholdPercent;
            settings.IntensityThresholdValue = properties.IntensityThresholdValue ?? settings.IntensityThresholdValue;
            settings.IntensityThresholdMin = properties.IntensityThresholdMin ?? settings.IntensityThresholdMin;
        }
        if (_edcMass.IsVisible)
            settings.ExportEdcMass = properties.ExportEdcMass;
        if (_ms1RepetitionTimePanel.IsVisible)
            settings.ExportMs1RepetitionTime = properties.Ms1RepetitionTime;
    }

    private void ShowError(string message, Control control)
    {
        control.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }

    /// <summary>Export properties whose export runs where it is asked for.</summary>
    private sealed class ExportDlgProperties : ExportProperties
    {
        public IProgressMonitor ProgressMonitor { get; set; } = new SilentProgressMonitor();

        public override void PerformLongExport(Action<IProgressMonitor> performExport)
        {
            performExport(ProgressMonitor);
        }
    }
}
