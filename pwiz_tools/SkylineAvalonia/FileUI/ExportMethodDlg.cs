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
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// Exports the transitions of the document as a transition list for an instrument, as Skyline's
/// ExportMethodDlg does for File > Export > Transition List (Export Transition List): the instrument type,
/// whether to write one list, one per protein, or several of a most number of transitions, whether proteins
/// may be split between lists, what to optimize, the method type, and the dwell time or run duration for
/// the instruments that take one. OK asks for the file to write, writes the list, and closes the dialog
/// with true; Cancel gives false. Skyline's checks of compensation voltages and its triggered methods are not
/// here. For File > Export > Method it offers the instruments with methods, and asks for a template. For File > Export > Isolation List (Export Isolation List) it offers the instruments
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
            UpdateTemplateFile();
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
        bool showDwell = standard && !ExportInstrumentType.IsSingleDwellInstrumentType(InstrumentType);
        bool showRunLength = standard && !showDwell && ExportInstrumentType.IsAlwaysScheduledInstrumentType(InstrumentType, _document);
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

    /// <summary>
    /// As ExportMethodDlg.ValidateSettings for a transition list: the properties to export with, or null
    /// after saying what is wrong.
    /// </summary>
    private ExportDlgProperties? GetExportProperties()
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
        string? fitError = ExportProperties.ValidatePrecursorFit(_document, maxVal, properties.OptimizeType,
            properties.OptimizeStepCount, properties.PrimaryTransitionCount);
        if (fitError != null)
        {
            ShowError(fitError, _maxTransitions);
            return null;
        }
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
        if (properties.MethodType != ExportMethodType.Standard && !ExportProperties.HasMultipleSchedulingOptions(_document))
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
        var properties = GetExportProperties();
        if (properties == null)
            return;
        if (await MatchInstrument(_document) is not { } document)
            return;
        if (properties.MethodType != ExportMethodType.Standard && ExportProperties.HasMultipleSchedulingOptions(_document))
        {
            if (await new SchedulingOptionsDlg(_document).ShowDialog<SchedulingOptionsDlg.Choice?>(this) is not { } choice)
                return;
            properties.SchedulingAlgorithm = choice.Algorithm;
            properties.SchedulingReplicateNum = choice.ReplicateNum;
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
            var fullScan = _document.Settings.TransitionSettings.FullScan;
            return fullScan.IsEnabledMsMs && fullScan.AcquisitionMethod == FullScanAcquisitionMethod.DIA;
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
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
            if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } folder)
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
            Settings.Default.ExportMethodMaxTran = properties.MaxTransitions?.ToString(CultureInfo.InvariantCulture);
        Settings.Default.ExportMethodType = properties.MethodType.ToString();
        if (_dwellTime.IsVisible)
            Settings.Default.ExportMethodDwellTime = properties.DwellTime;
        if (_runLength.IsVisible)
            Settings.Default.ExportMethodRunLength = properties.RunLength;
        if (template != null)
        {
            Settings.Default.ExportMethodTemplateList =
                Settings.Default.ExportMethodTemplateList.ChangeValue(new MethodTemplateFile(instrumentType, template));
        }
        Close(true);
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
