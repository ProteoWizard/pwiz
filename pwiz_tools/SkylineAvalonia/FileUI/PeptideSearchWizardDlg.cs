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

using pwiz.Skyline.Model.Irt;
using pwiz.SkylineAvalonia.SettingsUI;
using pwiz.SkylineAvalonia.SettingsUI.IonMobility;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using pwiz.BiblioSpec;
using pwiz.Common.Chemistry;
using pwiz.Common.SystemUtil;
using pwiz.CommonMsData;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.EditUI;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// What the wizards which import a peptide search and run one share, as Skyline's PeptideSearchWizardDlg: the frame
/// around the page shown, the wizard's copy of the document, the transition and full-scan settings pages, and the enzyme and missed
/// cleavages of the FASTA page.
/// </summary>
internal abstract class PeptideSearchWizardDlg : Window
{
    public enum Workflow { dda, prm, dia, feature_detection }

    protected readonly MainWindow _mainWindow;
    protected readonly ResultsMemoryDocumentContainer _container;
    protected readonly string _documentPath;
    protected readonly ImportPeptideSearch _importPeptideSearch = new();
    // The wizard's copy of the document, changed by each page's Next
    protected SrmDocument _document;

    protected readonly ContentControl _pageHost = new();
    protected readonly TextBlock _pageTitle = new() { FontSize = 15, FontWeight = FontWeight.SemiBold, Margin = new Thickness(12, 10, 12, 4) };
    protected readonly StackPanel _buttons;
    protected readonly Button _next = new() { Content = NEXT_TEXT, MinWidth = 80, IsDefault = true };
    protected const string NEXT_TEXT = "Next >";
    protected const string FINISH_TEXT = "Finish";

    // Transition settings page
    private readonly TextBox _precursorCharges = new() { Width = 120 };
    private readonly TextBox _ionCharges = new() { Width = 120 };
    private readonly TextBox _ionTypes = new() { Width = 120 };
    private readonly ComboBox _rangeFrom = new() { MinWidth = 160 };
    private readonly ComboBox _rangeTo = new() { MinWidth = 160 };
    private readonly TextBox _tolerance = new() { Width = 80 };
    private readonly ComboBox _toleranceUnits = new() { MinWidth = 80 };
    private readonly TextBox _ionCount = new() { Width = 60 };
    private readonly TextBox _minIonCount = new() { Width = 60 };
    private readonly TextBox _minMz = new() { Width = 80 };
    private readonly TextBox _maxMz = new() { Width = 80 };
    private readonly CheckBox _exclusionUseDiaWindow = new() { Content = "Use DIA precursor window for exclusion" };

    // Full-scan settings page
    protected readonly TextBox _fullScanPrecursorCharges = new() { Width = 120 };
    protected readonly ComboBox _precursorIsotopes = new() { MinWidth = 120 };
    protected readonly TextBox _precursorIsotopeFilter = new() { Width = 60 };
    protected readonly ComboBox _precursorAnalyzer = new() { MinWidth = 120 };
    protected readonly TextBlock _precursorResLabel = new() { Text = "Resolving power:" };
    protected readonly TextBox _precursorRes = new() { Width = 90 };
    protected readonly ComboBox _acquisitionMethod = new() { MinWidth = 120 };
    protected readonly ComboBox _productAnalyzer = new() { MinWidth = 120 };
    protected readonly TextBlock _productResLabel = new() { Text = "Resolving power:" };
    protected readonly TextBox _productRes = new() { Width = 90 };
    protected readonly ComboBox _isolationScheme = new() { MinWidth = 220 };
    protected IsolationSchemeComboDriver? _isolationSchemeDriver;
    protected readonly RadioButton _keepAllTime = new() { Content = "Include all matching scans", GroupName = "RetentionTime" };
    protected readonly RadioButton _timeAroundMs2Ids = new() { Content = "Use only scans near MS/MS IDs, within", GroupName = "RetentionTime" };
    protected readonly TextBox _timeAroundMs2IdsText = new() { Width = 50 };
    protected readonly RadioButton _useSchedulingWindow = new() { Content = "Use only scans near predicted RT, within", GroupName = "RetentionTime" };
    protected readonly TextBox _timeAroundPrediction = new() { Width = 50 };
    protected readonly TextBox _ionMobilityResolvingPower = new() { Width = 90 };
    // Shown only when the library built has ion mobilities to filter by
    private bool _hasIonMobilities;

    protected readonly ComboBox _enzyme = new() { MinWidth = 220 };
    protected readonly ComboBox _maxMissedCleavages = new() { MinWidth = 60 };

    protected PeptideSearchWizardDlg(MainWindow mainWindow, ResultsMemoryDocumentContainer container, string documentPath, string title)
    {
        _mainWindow = mainWindow;
        _container = container;
        _documentPath = documentPath;
        _document = mainWindow.Document!;
        Title = title;
        Width = 620;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _next.Click += (_, _) => NextPage();
        _precursorAnalyzer.SelectionChanged += (_, _) => UpdatePrecursorAnalyzerType();
        _precursorIsotopes.SelectionChanged += (_, _) => UpdatePrecursorIsotopes();
        _productAnalyzer.SelectionChanged += (_, _) => UpdateProductAnalyzerType();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close();
        _buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        _buttons.Children.Add(_next);
        _buttons.Children.Add(cancel);

        var panel = new DockPanel();
        DockPanel.SetDock(_pageTitle, PanelDock.Top);
        DockPanel.SetDock(_buttons, PanelDock.Bottom);
        panel.Children.Add(_pageTitle);
        panel.Children.Add(_buttons);
        panel.Children.Add(_pageHost);
        Content = panel;

        Closed += (_, _) => ImportPeptideSearch.ClosePeptideSearchLibraryStreams(_document);
    }

    public FileDialogs FileDialogs { get; set; } = new();

    protected abstract Workflow WorkflowType { get; }

    protected bool IsDdaWorkflow => WorkflowType is Workflow.dda or Workflow.feature_detection;

    protected bool IsFeatureDetection => WorkflowType == Workflow.feature_detection;

    /// <summary>Takes the page's choices into the wizard's document and shows the next page, or finishes the wizard.</summary>
    protected abstract void NextPage();

    /// <summary>
    /// As PeptideSearchWizardDlg.ShowRemovePrefixDialog: when the replicate names share a prefix or a suffix, asks in an
    /// <see cref="ImportResultsNameDlg"/> whether to remove it. Gives how to rename them, or null to keep them.
    /// </summary>
    protected async Task<Func<string, string>?> AskRemovePrefix(string[] resultNames)
    {
        if (resultNames.Length <= 1)
            return null;
        string prefix = ResultsImport.GetCommonPrefix(resultNames);
        string suffix = ResultsImport.GetCommonSuffix(resultNames);
        if (prefix.Length == 0 && suffix.Length == 0)
            return null;
        return await new ImportResultsNameDlg(prefix, suffix, resultNames).ShowDialog<Func<string, string>?>(this);
    }

    /// <summary>
    /// As ImportResultsDIAControl.Browse: the results files chosen in an <see cref="OpenDataSourceDialog"/>, starting
    /// in the document's folder, join the list, each named by its file name without the extension, unless the list
    /// already has it.
    /// </summary>
    protected async Task BrowseResultsFiles(List<ImportPeptideSearch.FoundResultsFile> resultsFiles)
    {
        var dataSources = await new OpenDataSourceDialog(Path.GetDirectoryName(_documentPath)) { Title = "Browse for Results Files" }
            .ShowDialog<MsDataFileUri[]?>(this);
        if (dataSources == null)
            return;
        var paths = resultsFiles.Select(file => file.Path).ToHashSet();
        foreach (var dataSource in dataSources.Where(dataSource => !paths.Contains(dataSource.ToString())))
            resultsFiles.Add(new ImportPeptideSearch.FoundResultsFile(dataSource.GetFileNameWithoutExtension(), dataSource.ToString()));
    }

    #region Transition settings page

    /// <summary>
    /// As TransitionSettingsControl.Initialize for the PRM and DIA workflows: the settings
    /// <see cref="ImportPeptideSearch.GetWorkflowTransitionSettings"/> gives them.
    /// </summary>
    protected void InitializeTransitionSettings()
    {
        var settings = _document.Settings.TransitionSettings;
        if (!IsDdaWorkflow)
            settings = ImportPeptideSearch.GetWorkflowTransitionSettings(settings, WorkflowType == Workflow.dia);
        SetTransitionFields(settings);
    }

    // As TransitionSettingsControl.SetFields
    private void SetTransitionFields(TransitionSettings settings)
    {
        var culture = CultureInfo.CurrentCulture;
        _precursorCharges.Text = string.Join(@", ", settings.Filter.PeptidePrecursorCharges.Select(adduct => adduct.ToString()));
        _ionCharges.Text = string.Join(@", ", settings.Filter.PeptideProductCharges.Select(adduct => adduct.ToString()));
        _ionTypes.Text = TransitionFilter.ToStringIonTypes(settings.Filter.PeptideIonTypes, true);
        _toleranceUnits.ItemsSource = new[] { "m/z", "ppm" };
        _toleranceUnits.SelectedIndex = (int)settings.Libraries.IonMatchMzTolerance.Unit;
        _tolerance.Text = settings.Libraries.IonMatchMzTolerance.Value.ToString(culture);
        _minIonCount.Text = settings.Libraries.MinIonCount != 0 ? settings.Libraries.MinIonCount.ToString(culture) : string.Empty;
        _ionCount.Text = settings.Libraries.IonCount.ToString(culture);
        _rangeFrom.ItemsSource = TransitionFilter.GetStartFragmentFinderLabels().ToList();
        _rangeTo.ItemsSource = TransitionFilter.GetEndFragmentFinderLabels().ToList();
        if (settings.Libraries.Pick == TransitionLibraryPick.all)
        {
            _rangeFrom.SelectedIndex = 0;
            _rangeTo.SelectedIndex = 0;
        }
        else
        {
            _rangeFrom.SelectedItem = settings.Filter.FragmentRangeFirst.Label;
            _rangeTo.SelectedItem = settings.Filter.FragmentRangeLast.Label;
        }
        _minMz.Text = settings.Instrument.MinMz.ToString(culture);
        _maxMz.Text = settings.Instrument.MaxMz.ToString(culture);
        _exclusionUseDiaWindow.IsChecked = settings.Filter.ExclusionUseDIAWindow;
    }

    protected Control CreateTransitionSettingsPage()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        panel.Children.Add(Row(Field("Precursor charges:", _precursorCharges), Field("Ion charges:", _ionCharges),
            Field("Ion types:", _ionTypes)));
        panel.Children.Add(Row(Field("Product ions from:", _rangeFrom), Field("Product ions to:", _rangeTo)));
        panel.Children.Add(Row(Field("Min m/z:", _minMz), Field("Max m/z:", _maxMz)));
        panel.Children.Add(Row(Field("Ion match tolerance:", _tolerance), Field("Ion match tolerance unit:", _toleranceUnits)));
        panel.Children.Add(Row(Field("Pick:", _ionCount), Field("min product ions", _minIonCount)));
        if (WorkflowType == Workflow.dia)
            panel.Children.Add(_exclusionUseDiaWindow);
        return panel;
    }

    /// <summary>As TransitionSettingsControl.GetTransitionSettings and ImportPeptideSearchDlg.UpdateTransitionSettings.</summary>
    protected bool UpdateTransitionSettings()
    {
        var settings = _document.Settings.TransitionSettings;
        var precursorCharges = ParseCharges(_precursorCharges, TransitionGroup.MIN_PRECURSOR_CHARGE, TransitionGroup.MAX_PRECURSOR_CHARGE);
        if (precursorCharges == null)
            return false;
        var productCharges = ParseCharges(_ionCharges, Transition.MIN_PRODUCT_CHARGE, Transition.MAX_PRODUCT_CHARGE);
        if (productCharges == null)
            return false;
        var ionTypes = TransitionFilter.ParseTypes(_ionTypes.Text ?? string.Empty, Array.Empty<IonType>()).Distinct().ToArray();
        if (ionTypes.Length == 0)
            return ShowError("Ion types must contain a comma separated list of ion types a, b, c, x, y, z and p (for precursor).", _ionTypes);
        var measuredIons = settings.Libraries.Pick == TransitionLibraryPick.all ? new List<MeasuredIon>() : settings.Filter.MeasuredIons.ToList();
        var filter = new TransitionFilter(precursorCharges, productCharges, ionTypes,
            settings.Filter.SmallMoleculePrecursorAdducts, settings.Filter.SmallMoleculeFragmentAdducts, settings.Filter.SmallMoleculeIonTypes,
            TransitionFilter.GetStartFragmentNameFromLabel(_rangeFrom.SelectedItem as string ?? settings.Filter.FragmentRangeFirst.Label),
            TransitionFilter.GetEndFragmentNameFromLabel(_rangeTo.SelectedItem as string ?? settings.Filter.FragmentRangeLast.Label),
            measuredIons, settings.Filter.PrecursorMzWindow, WorkflowType == Workflow.dia && _exclusionUseDiaWindow.IsChecked == true,
            settings.Filter.AutoSelect);
        Helpers.AssignIfEquals(ref filter, settings.Filter);

        var units = (MzTolerance.Units)Math.Max(0, _toleranceUnits.SelectedIndex);
        if (!TryParseDouble(_tolerance, "Ion match tolerance", TransitionLibraries.MIN_MATCH_TOLERANCE,
                TransitionLibraries.GetMaxMatchTolerance(units), out double tolerance))
            return false;
        int minIonCount = 0;
        if (!string.IsNullOrEmpty(_minIonCount.Text) &&
            !TryParseInt(_minIonCount, "Min product ions", 0, TransitionLibraries.MAX_ION_COUNT, out minIonCount))
            return false;
        if (!TryParseInt(_ionCount, "Product ions", TransitionLibraries.MIN_ION_COUNT, TransitionLibraries.MAX_ION_COUNT, out int ionCount))
            return false;
        if (minIonCount > ionCount)
        {
            return ShowError(string.Format(CultureInfo.CurrentCulture,
                "Library ion count value {0} must not be less than min ion count value {1}.", ionCount, minIonCount), _ionCount);
        }
        if (!TryParseInt(_minMz, "Min m/z", TransitionInstrument.MIN_MEASUREABLE_MZ, TransitionInstrument.MAX_MEASURABLE_MZ, out int minMz) ||
            !TryParseInt(_maxMz, "Max m/z", TransitionInstrument.MIN_MEASUREABLE_MZ, TransitionInstrument.MAX_MEASURABLE_MZ, out int maxMz))
            return false;
        if (minMz > maxMz)
        {
            return ShowError(string.Format(CultureInfo.CurrentCulture,
                "Max m/z {0} must not be less than min m/z {1}.", maxMz, minMz), _maxMz);
        }
        var instrument = new TransitionInstrument(minMz, maxMz, settings.Instrument.IsDynamicMin,
            settings.Instrument.MzMatchTolerance, settings.Instrument.MaxTransitions,
            settings.Instrument.MaxInclusions, settings.Instrument.MinTime, settings.Instrument.MaxTime);
        Helpers.AssignIfEquals(ref instrument, settings.Instrument);
        var libraries = new TransitionLibraries(new MzTolerance(tolerance, units), minIonCount, ionCount, TransitionLibraryPick.filter);
        Helpers.AssignIfEquals(ref libraries, settings.Libraries);
        var settingsNew = new TransitionSettings(settings.Prediction, filter, libraries, settings.Integration, instrument,
            settings.FullScan, settings.IonMobilityFiltering);
        Helpers.AssignIfEquals(ref settingsNew, settings);
        if (!ReferenceEquals(settingsNew, settings))
            _document = _document.ChangeSettings(_document.Settings.ChangeTransitionSettings(settingsNew));
        if (!settingsNew.Filter.PeptideIonTypes.Contains(IonType.precursor))
            _precursorIsotopes.SelectedItem = FullScanPrecursorIsotopes.None.GetLocalizedString();
        return true;
    }

    #endregion

    #region Full-scan settings page

    /// <summary>
    /// As FullScanSettingsControl.ModifyOptionsForImportPeptideSearchWizard: isotope peaks counted, scans near
    /// the MS/MS IDs, and for PRM and DIA the acquisition method of the workflow with products measured as
    /// precursors are.
    /// </summary>
    protected void InitializeFullScanSettings()
    {
        var fullScan = _document.Settings.TransitionSettings.FullScan;
        _precursorIsotopes.ItemsSource = new[]
        {
            FullScanPrecursorIsotopes.None.GetLocalizedString(),
            FullScanPrecursorIsotopes.Count.GetLocalizedString(),
            FullScanPrecursorIsotopes.Percent.GetLocalizedString(),
        };
        _precursorAnalyzer.ItemsSource = TransitionFullScan.MASS_ANALYZERS;
        _productAnalyzer.ItemsSource = TransitionFullScan.MASS_ANALYZERS;
        _acquisitionMethod.ItemsSource = FullScanAcquisitionMethod.AVAILABLE.Select(method => method.Label).ToList();
        _fullScanPrecursorCharges.Text = string.Join(@", ",
            _document.Settings.TransitionSettings.Filter.PeptidePrecursorCharges.Select(adduct => adduct.ToString()));
        _precursorIsotopes.SelectedItem = FullScanPrecursorIsotopes.Count.GetLocalizedString();
        // As FullScanSettingsControl.comboPrecursorIsotopes_SelectedIndexChanged when the wizard selects Count: the
        // document's values when it counts isotope peaks already, otherwise 3 peaks on the product analyzer, or
        // centroided when MS/MS filtering is off
        if (fullScan.PrecursorIsotopes == FullScanPrecursorIsotopes.Count)
        {
            _precursorIsotopeFilter.Text = fullScan.PrecursorIsotopeFilter?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
            _precursorAnalyzer.SelectedItem = TransitionFullScan.MassAnalyzerToString(fullScan.PrecursorMassAnalyzer);
        }
        else
        {
            _precursorIsotopeFilter.Text = TransitionFullScan.DEFAULT_ISOTOPE_COUNT.ToString(CultureInfo.CurrentCulture);
            _precursorAnalyzer.SelectedItem = TransitionFullScan.MassAnalyzerToString(
                fullScan.PrecursorMassAnalyzer != FullScanMassAnalyzerType.none ? fullScan.PrecursorMassAnalyzer
                : fullScan.AcquisitionMethod != FullScanAcquisitionMethod.None ? fullScan.ProductMassAnalyzer
                : FullScanMassAnalyzerType.centroided);
        }
        UpdatePrecursorAnalyzerType();
        bool useSchedulingWindow = WorkflowType == Workflow.dia &&
                                   _document.Settings.PeptideSettings.Prediction.RetentionTime?.Calculator is RCalcIrt;
        _useSchedulingWindow.IsChecked = useSchedulingWindow;
        _timeAroundMs2Ids.IsChecked = !useSchedulingWindow;
        _timeAroundPrediction.Text = (fullScan.RetentionTimeFilterType == RetentionTimeFilterType.scheduling_windows
            ? fullScan.RetentionTimeFilterLength
            : TransitionFullScan.DEFAULT_TIME_AROUND_MS2_IDS).ToString(CultureInfo.CurrentCulture);
        _timeAroundMs2IdsText.Text = (fullScan.RetentionTimeFilterType == RetentionTimeFilterType.ms2_ids
            ? fullScan.RetentionTimeFilterLength
            : TransitionFullScan.DEFAULT_TIME_AROUND_MS2_IDS).ToString(CultureInfo.CurrentCulture);
        var acquisitionMethod = WorkflowType switch
        {
            Workflow.prm => FullScanAcquisitionMethod.PRM,
            Workflow.dia => FullScanAcquisitionMethod.DIA,
            _ => fullScan.AcquisitionMethod == FullScanAcquisitionMethod.DDA ? FullScanAcquisitionMethod.DDA : FullScanAcquisitionMethod.None,
        };
        _acquisitionMethod.SelectedItem = acquisitionMethod.Label;
        _productAnalyzer.SelectedItem = !IsDdaWorkflow
            ? _precursorAnalyzer.SelectedItem
            : TransitionFullScan.MassAnalyzerToString(fullScan.ProductMassAnalyzer);
        UpdateProductAnalyzerType();
        _hasIonMobilities = _importPeptideSearch.DocLib != null && PeptideLibraries.HasIonMobilities(_importPeptideSearch.DocLib, null);
        double resolvingPower = _document.Settings.TransitionSettings.IonMobilityFiltering.FilterWindowWidthCalculator?.ResolvingPower ?? 0;
        _ionMobilityResolvingPower.Text = (resolvingPower == 0 ? IonMobilityFilteringUserControl.DEFAULT_RESOLVING_POWER : resolvingPower)
            .ToString(CultureInfo.CurrentCulture);
        if (WorkflowType == Workflow.dia && _isolationSchemeDriver == null)
        {
            _isolationSchemeDriver = new IsolationSchemeComboDriver(this, _isolationScheme, fullScan.IsolationScheme);
            // As the wizard in Skyline, the "Results only" scheme for a document without one
            var schemes = Settings.Default.IsolationSchemeList;
            _isolationSchemeDriver.LoadList(fullScan.IsolationScheme?.Name ?? (schemes.Count > 1 ? schemes[1].Name : null), true);
        }
    }

    protected static string ResolutionLabel(FullScanMassAnalyzerType analyzer) =>
        analyzer == FullScanMassAnalyzerType.centroided ? "Mass Accuracy:"
        : analyzer == FullScanMassAnalyzerType.qit ? "Resolution:" : "Resolving power:";

    // As FullScanSettingsControl.UpdateProductAnalyzerType: the document's resolution for its own analyzer, else the default
    protected void UpdateProductAnalyzerType()
    {
        var fullScan = _document.Settings.TransitionSettings.FullScan;
        var analyzer = TransitionFullScan.ParseMassAnalyzer(_productAnalyzer.SelectedItem as string);
        double? res = analyzer == fullScan.ProductMassAnalyzer && fullScan.ProductRes.HasValue
            ? fullScan.ProductRes
            : DefaultResolution(analyzer);
        _productRes.Text = res?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        _productResLabel.Text = ResolutionLabel(analyzer);
    }

    // As FullScanSettingsControl.comboPrecursorIsotopes_SelectedIndexChanged: without MS1 filtering there is no
    // analyzer to choose, and turning it on again starts from the default number of peaks on the product analyzer
    protected void UpdatePrecursorIsotopes()
    {
        var precursorIsotopes = FullScanPrecursorIsotopesExtension.GetEnum(_precursorIsotopes.SelectedItem as string, FullScanPrecursorIsotopes.None);
        bool isFiltering = precursorIsotopes != FullScanPrecursorIsotopes.None;
        bool wasFiltering = _precursorAnalyzer.IsEnabled;
        _precursorIsotopeFilter.IsEnabled = _precursorAnalyzer.IsEnabled = isFiltering;
        if (!isFiltering)
        {
            _precursorIsotopeFilter.Text = string.Empty;
            _precursorAnalyzer.SelectedItem = null;
            return;
        }
        _precursorIsotopeFilter.Text = (precursorIsotopes == FullScanPrecursorIsotopes.Percent
            ? TransitionFullScan.DEFAULT_ISOTOPE_PERCENT
            : TransitionFullScan.DEFAULT_ISOTOPE_COUNT).ToString(CultureInfo.CurrentCulture);
        if (!wasFiltering)
        {
            _precursorAnalyzer.SelectedItem = _productAnalyzer.SelectedItem ??
                                              TransitionFullScan.MassAnalyzerToString(FullScanMassAnalyzerType.centroided);
        }
    }

    /// <summary>
    /// As FullScanSettingsControl.UpdatePrecursorAnalyzerType and SetAnalyzerType: the resolution of the analyzer
    /// chosen, the document's when it is the document's analyzer, else its default; a QIT counts one peak only.
    /// </summary>
    protected void UpdatePrecursorAnalyzerType()
    {
        var fullScan = _document.Settings.TransitionSettings.FullScan;
        var analyzer = TransitionFullScan.ParseMassAnalyzer(_precursorAnalyzer.SelectedItem as string);
        _precursorRes.IsEnabled = analyzer != FullScanMassAnalyzerType.none;
        if (analyzer == FullScanMassAnalyzerType.none)
        {
            _precursorRes.Text = string.Empty;
            _precursorResLabel.Text = ResolutionLabel(FullScanMassAnalyzerType.qit);
            return;
        }
        double? res = analyzer == fullScan.PrecursorMassAnalyzer && fullScan.PrecursorRes.HasValue
            ? fullScan.PrecursorRes
            : analyzer == FullScanMassAnalyzerType.centroided
                ? TransitionFullScan.DEFAULT_CENTROIDED_PPM
                : TransitionFullScan.DEFAULT_RES_VALUES[(int)analyzer];
        _precursorRes.Text = res?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        _precursorResLabel.Text = ResolutionLabel(analyzer);
        if (analyzer == FullScanMassAnalyzerType.qit)
            _precursorIsotopeFilter.Text = 1.ToString(CultureInfo.CurrentCulture);
    }

    protected Control CreateFullScanPage()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        if (IsDdaWorkflow)
            panel.Children.Add(Field("Precursor charges:", _fullScanPrecursorCharges));
        panel.Children.Add(new TextBlock { Text = "MS1 filtering", FontWeight = FontWeight.SemiBold });
        panel.Children.Add(Row(Field("Isotope peaks included:", _precursorIsotopes), Field("Precursor mass analyzer:", _precursorAnalyzer)));
        panel.Children.Add(Row(Field("Peaks:", _precursorIsotopeFilter), Field(_precursorResLabel, _precursorRes)));
        if (!IsDdaWorkflow)
        {
            panel.Children.Add(new TextBlock { Text = "MS/MS filtering", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 0) });
            panel.Children.Add(Row(Field("Acquisition method:", _acquisitionMethod), Field("Product mass analyzer:", _productAnalyzer)));
            var productRes = Field(_productResLabel, _productRes);
            panel.Children.Add(WorkflowType == Workflow.dia ? Row(Field("Isolation scheme:", _isolationScheme), productRes) : productRes);
        }
        if (_hasIonMobilities)
        {
            panel.Children.Add(new TextBlock { Text = "Ion mobility filtering", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 0) });
            panel.Children.Add(Field("Resolving power:", _ionMobilityResolvingPower));
        }
        panel.Children.Add(new TextBlock { Text = "Retention time filtering", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 0) });
        if (!IsFeatureDetection)
            panel.Children.Add(_keepAllTime);
        var timeAround = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        if (!IsFeatureDetection)
            timeAround.Children.Add(_timeAroundMs2Ids);
        timeAround.Children.Add(new TextBlock { Text = IsFeatureDetection ? "Minutes of detected features" : "minutes of MS/MS IDs", VerticalAlignment = VerticalAlignment.Center });
        timeAround.Children.Add(_timeAroundMs2IdsText);
        panel.Children.Add(timeAround);
        if (WorkflowType == Workflow.dia)
        {
            var schedulingWindow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            schedulingWindow.Children.Add(_useSchedulingWindow);
            schedulingWindow.Children.Add(new TextBlock { Text = "minutes of predicted RT", VerticalAlignment = VerticalAlignment.Center });
            schedulingWindow.Children.Add(_timeAroundPrediction);
            panel.Children.Add(schedulingWindow);
        }
        return panel;
    }

    /// <summary>
    /// As ImportPeptideSearchDlg.UpdateFullScanSettings: MS1 filtering is needed for DDA, and for PRM and DIA
    /// either it or MS/MS filtering; DDA picks the precursors too, and transitions are always picked automatically.
    /// </summary>
    protected bool UpdateFullScanSettings()
    {
        var transitionSettings = _document.Settings.TransitionSettings;
        var fullScanOld = transitionSettings.FullScan;
        var precursorIsotopes = FullScanPrecursorIsotopesExtension.GetEnum(_precursorIsotopes.SelectedItem as string, FullScanPrecursorIsotopes.None);
        var precursorAnalyzer = TransitionFullScan.ParseMassAnalyzer(_precursorAnalyzer.SelectedItem as string);
        var productAnalyzer = TransitionFullScan.ParseMassAnalyzer(_productAnalyzer.SelectedItem as string);
        int iMethod = FullScanAcquisitionMethod.AVAILABLE.IndexOf(method => Equals(method.Label, _acquisitionMethod.SelectedItem as string));
        var acquisitionMethod = iMethod >= 0 ? FullScanAcquisitionMethod.AVAILABLE[iMethod] : FullScanAcquisitionMethod.None;
        if (IsDdaWorkflow && acquisitionMethod != FullScanAcquisitionMethod.DDA)
            acquisitionMethod = FullScanAcquisitionMethod.None;
        var precursorMassType = transitionSettings.Prediction.PrecursorMassType;
        if (precursorIsotopes == FullScanPrecursorIsotopes.None)
        {
            if (IsDdaWorkflow)
                return ShowError("Full-scan MS1 filtering must be enabled in order to import a peptide search.", _precursorIsotopes);
            if (acquisitionMethod == FullScanAcquisitionMethod.None)
                return ShowError("Full-scan MS1 or MS/MS filtering must be enabled in order to import a peptide search.", _precursorIsotopes);
        }
        else if (precursorAnalyzer != FullScanMassAnalyzerType.qit)
        {
            precursorMassType = MassType.Monoisotopic;
        }

        IsolationScheme? isolationScheme = null;
        if (acquisitionMethod == FullScanAcquisitionMethod.DIA)
        {
            isolationScheme = _isolationSchemeDriver?.Selected;
            if (isolationScheme == null)
                return ShowError(pwiz.Skyline.Properties.Resources.TransitionSettingsUI_OkDialog_An_isolation_scheme_is_required_to_match_multiple_precursors, _isolationScheme);
            if (transitionSettings.Filter.ExclusionUseDIAWindow && isolationScheme.IsAllIons)
                return ShowError(pwiz.Skyline.Properties.Resources.TransitionSettingsUI_OkDialog_Cannot_use_DIA_window_for_precusor_exclusion_when__All_Ions__is_selected_as_the_isolation_scheme___To_use_the_DIA_window_for_precusor_exclusion__change_the_isolation_scheme_in_the_Full_Scan_settings_, _isolationScheme);
            if (transitionSettings.Filter.ExclusionUseDIAWindow && isolationScheme.FromResults)
                return ShowError(pwiz.Skyline.Properties.Resources.TransitionSettingsUI_OkDialog_Cannot_use_DIA_window_for_precursor_exclusion_when_isolation_scheme_does_not_contain_prespecified_windows___Please_select_an_isolation_scheme_with_prespecified_windows_, _isolationScheme);
        }
        double? productRes = null;
        if (acquisitionMethod != FullScanAcquisitionMethod.None && productAnalyzer != FullScanMassAnalyzerType.none)
        {
            if (!TryParseDouble(_productRes, (_productResLabel.Text ?? string.Empty).TrimEnd(':'), double.Epsilon, double.MaxValue, out double res))
                return false;
            productRes = res;
        }

        // As FullScanSettingsControl.ValidateFullScanSettings for the MS1 fields the wizard shows
        double? isotopeFilter = null;
        double? precursorRes = null;
        if (precursorIsotopes != FullScanPrecursorIsotopes.None)
        {
            bool count = precursorIsotopes == FullScanPrecursorIsotopes.Count;
            if (!TryParseDouble(_precursorIsotopeFilter, count ? "Peaks" : "Min % of base peak",
                    count ? TransitionFullScan.MIN_ISOTOPE_COUNT : TransitionFullScan.MIN_ISOTOPE_PERCENT,
                    count ? TransitionFullScan.MAX_ISOTOPE_COUNT : TransitionFullScan.MAX_ISOTOPE_PERCENT, out double filterValue))
                return false;
            isotopeFilter = filterValue;
            if (!TryParseDouble(_precursorRes, (_precursorResLabel.Text ?? string.Empty).TrimEnd(':'), double.Epsilon,
                    double.MaxValue, out double res))
                return false;
            precursorRes = res;
        }
        Adduct[]? precursorCharges = null;
        if (IsDdaWorkflow)
        {
            precursorCharges = ParseCharges(_fullScanPrecursorCharges, TransitionGroup.MIN_PRECURSOR_CHARGE, TransitionGroup.MAX_PRECURSOR_CHARGE);
            if (precursorCharges == null)
                return false;
        }

        TransitionFullScan fullScan;
        try
        {
            fullScan = fullScanOld;
            if (precursorIsotopes != fullScan.PrecursorIsotopes || isotopeFilter != fullScan.PrecursorIsotopeFilter)
            {
                // The wizard does not show isotope labeling enrichment: the default one for high resolution analyzers
                var enrichments = fullScan.IsotopeEnrichments;
                if (enrichments == null && precursorIsotopes != FullScanPrecursorIsotopes.None && precursorAnalyzer != FullScanMassAnalyzerType.qit)
                    enrichments = IsotopeEnrichmentsList.GetDefault();
                fullScan = fullScan.ChangePrecursorIsotopes(precursorIsotopes, isotopeFilter, enrichments);
            }
            if (precursorIsotopes != FullScanPrecursorIsotopes.None &&
                (precursorAnalyzer != fullScan.PrecursorMassAnalyzer || precursorRes != fullScan.PrecursorRes))
            {
                double? resMz = precursorAnalyzer == fullScan.PrecursorMassAnalyzer && fullScan.PrecursorResMz.HasValue
                    ? fullScan.PrecursorResMz
                    : DefaultResolutionMz(precursorAnalyzer);
                fullScan = fullScan.ChangePrecursorResolution(precursorAnalyzer, precursorRes, resMz);
            }
            if (acquisitionMethod != fullScan.AcquisitionMethod || !Equals(isolationScheme, fullScan.IsolationScheme))
                fullScan = fullScan.ChangeAcquisitionMethod(acquisitionMethod, isolationScheme);
            if (acquisitionMethod != FullScanAcquisitionMethod.None &&
                (productAnalyzer != fullScan.ProductMassAnalyzer || productRes != fullScan.ProductRes))
            {
                double? resMz = productAnalyzer == fullScan.ProductMassAnalyzer && fullScan.ProductResMz.HasValue
                    ? fullScan.ProductResMz
                    : DefaultResolutionMz(productAnalyzer);
                fullScan = fullScan.ChangeProductResolution(productAnalyzer, productRes, resMz);
            }
            if (_keepAllTime.IsChecked == true)
            {
                if (fullScan.RetentionTimeFilterType != RetentionTimeFilterType.none)
                    fullScan = fullScan.ChangeRetentionTimeFilter(RetentionTimeFilterType.none, fullScan.RetentionTimeFilterLength);
            }
            else
            {
                bool useSchedulingWindow = WorkflowType == Workflow.dia && _useSchedulingWindow.IsChecked == true;
                var filterType = useSchedulingWindow ? RetentionTimeFilterType.scheduling_windows : RetentionTimeFilterType.ms2_ids;
                if (!TryParseDouble(useSchedulingWindow ? _timeAroundPrediction : _timeAroundMs2IdsText, "Minutes", 0, double.MaxValue, out double minutes))
                    return false;
                if (fullScan.RetentionTimeFilterType != filterType || fullScan.RetentionTimeFilterLength != minutes)
                    fullScan = fullScan.ChangeRetentionTimeFilter(filterType, minutes);
            }
        }
        catch (InvalidDataException x)
        {
            return ShowError(x.Message, _precursorAnalyzer);
        }

        // As IonMobilityFilteringUserControl.ShowOnlyResolvingPowerControls: the ion mobilities of the library are used
        var ionMobilityFiltering = transitionSettings.IonMobilityFiltering;
        if (_hasIonMobilities)
        {
            if (!TryParseDouble(_ionMobilityResolvingPower, "Resolving power", double.Epsilon, double.MaxValue, out double resolvingPower))
                return false;
            ionMobilityFiltering = new TransitionIonMobilityFiltering(ionMobilityFiltering.IonMobilityLibrary, true,
                new IonMobilityWindowWidthCalculator(IonMobilityWindowWidthCalculator.IonMobilityWindowWidthType.resolving_power, resolvingPower, 0, 0, 0));
            Helpers.AssignIfEquals(ref ionMobilityFiltering, transitionSettings.IonMobilityFiltering);
        }

        var filter = transitionSettings.Filter;
        if (precursorCharges != null)
            filter = filter.ChangePeptidePrecursorCharges(precursorCharges);
        var libraries = transitionSettings.Libraries;
        filter = ImportPeptideSearch.GetSearchFilter(filter, IsDdaWorkflow, acquisitionMethod, ref libraries);
        Helpers.AssignIfEquals(ref filter, transitionSettings.Filter);
        Helpers.AssignIfEquals(ref fullScan, fullScanOld);
        var prediction = transitionSettings.Prediction.ChangePrecursorMassType(precursorMassType);
        Helpers.AssignIfEquals(ref prediction, transitionSettings.Prediction);
        var settingsNew = new TransitionSettings(prediction, filter, libraries, transitionSettings.Integration,
            transitionSettings.Instrument, fullScan, ionMobilityFiltering);
        Helpers.AssignIfEquals(ref settingsNew, transitionSettings);
        if (!ReferenceEquals(settingsNew, transitionSettings))
            _document = _document.ChangeSettings(_document.Settings.ChangeTransitionSettings(settingsNew));
        return true;
    }

    protected static double? DefaultResolution(FullScanMassAnalyzerType analyzer) =>
        analyzer == FullScanMassAnalyzerType.none ? null
        : analyzer == FullScanMassAnalyzerType.centroided ? TransitionFullScan.DEFAULT_CENTROIDED_PPM
        : TransitionFullScan.DEFAULT_RES_VALUES[(int)analyzer];

    protected static double? DefaultResolutionMz(FullScanMassAnalyzerType analyzer) =>
        analyzer == FullScanMassAnalyzerType.orbitrap || analyzer == FullScanMassAnalyzerType.ft_icr ? TransitionFullScan.DEFAULT_RES_MZ : null;

    #endregion

    protected Control CreateDigestFields()
    {
        // As ImportFastaControl: the enzyme and missed cleavages the FASTA is digested with
        var peptideSettings = _document.Settings.PeptideSettings;
        var enzymeNames = Settings.Default.EnzymeList.Select(enzyme => enzyme.GetKey()).ToList();
        if (!enzymeNames.Contains(peptideSettings.Enzyme.GetKey()))
            enzymeNames.Insert(0, peptideSettings.Enzyme.GetKey());
        _enzyme.ItemsSource = enzymeNames;
        _enzyme.SelectedItem = peptideSettings.Enzyme.GetKey();
        _maxMissedCleavages.ItemsSource = Enumerable.Range(DigestSettings.MIN_MISSED_CLEAVAGES,
            DigestSettings.MAX_MISSED_CLEAVAGES - DigestSettings.MIN_MISSED_CLEAVAGES + 1).ToList();
        _maxMissedCleavages.SelectedItem = peptideSettings.DigestSettings.MaxMissedCleavages;
        return Row(Field("Enzyme:", _enzyme), Field("Max missed cleavages:", _maxMissedCleavages));
    }

    /// <summary>As ImportFastaControl.UpdateDigestSettings: the enzyme and digestion chosen, on the document.</summary>
    protected SrmDocument UpdateDigestSettings(SrmDocument document)
    {
        var peptideSettings = document.Settings.PeptideSettings;
        var enzymeName = _enzyme.SelectedItem as string;
        var enzyme = Equals(enzymeName, peptideSettings.Enzyme.GetKey())
            ? peptideSettings.Enzyme
            : Settings.Default.GetEnzymeByName(enzymeName) ?? peptideSettings.Enzyme;
        int maxMissedCleavages = _maxMissedCleavages.SelectedItem as int? ?? peptideSettings.DigestSettings.MaxMissedCleavages;
        var digest = new DigestSettings(maxMissedCleavages, peptideSettings.DigestSettings.ExcludeRaggedEnds);
        if (Equals(enzyme, peptideSettings.Enzyme) && Equals(digest, peptideSettings.DigestSettings))
            return document;
        return document.ChangeSettings(document.Settings.ChangePeptideSettings(
            peptideSettings.ChangeEnzyme(enzyme).ChangeDigestSettings(digest)));
    }

    protected Adduct[]? ParseCharges(TextBox textBox, int min, int max)
    {
        var adducts = ArrayUtil.Parse(textBox.Text ?? string.Empty, Adduct.FromStringAssumeProtonated, TextUtil.SEPARATOR_CSV, Array.Empty<Adduct>());
        if (adducts.Length > 0 && adducts.All(adduct => TransitionFilter.IsChargeInRange(adduct, min, max, true)))
            return adducts.Distinct().ToArray();
        ShowError(string.Format(CultureInfo.CurrentCulture,
            "Charges must contain a comma separated list of integers describing charge states between {0} and {1}.", min, max), textBox);
        return null;
    }

    protected bool ShowError(string message, Control control)
    {
        control.Focus();
        _ = MessageDlg.Show(this, message);
        return false;
    }

    protected bool TryParseDouble(TextBox textBox, string name, double min, double max, out double value)
    {
        if (!double.TryParse(textBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out value))
            return ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must contain a decimal value.", name), textBox);
        if (value < min)
            return ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must be greater than or equal to {1}.", name, min), textBox);
        if (value > max)
            return ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must be less than or equal to {1}.", name, max), textBox);
        return true;
    }

    protected bool TryParseInt(TextBox textBox, string name, int min, int max, out int value)
    {
        if (!int.TryParse(textBox.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out value))
            return ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must contain an integer.", name), textBox);
        if (value < min)
            return ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must be greater than or equal to {1}.", name, min), textBox);
        if (value > max)
            return ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must be less than or equal to {1}.", name, max), textBox);
        return true;
    }

    protected static Control Field(string label, Control control) => Field(new TextBlock { Text = label }, control);

    protected static Control Field(TextBlock label, Control control)
    {
        var field = new StackPanel { Spacing = 2, Margin = new Thickness(0, 6, 0, 0) };
        field.Children.Add(label);
        control.HorizontalAlignment = HorizontalAlignment.Left;
        field.Children.Add(control);
        return field;
    }

    protected static Control Row(params Control[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        foreach (var control in controls)
            row.Children.Add(control);
        return row;
    }
}
