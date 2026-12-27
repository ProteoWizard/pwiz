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
using pwiz.Skyline.Model.Util.Extensions;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.AbsoluteQuantification;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Model.Lib.Midas;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Model.RetentionTimes;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Tools;
using pwiz.SkylineAvalonia.Alerts;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// The peptide settings, as Skyline's PeptideSettingsUI (Peptide Settings). Its Digestion, Prediction, Filter, Library,
/// Modifications and Quantification tabs are here. Digestion has the enzyme, the max missed cleavages, the
/// background proteome, chosen from the saved ones without building one, and the peptide uniqueness it
/// enforces. Prediction has the retention time predictor, chosen from the saved ones, and whether measured
/// retention times are used, in what window; ion mobility and imputation are not here. Filter has the lengths of
/// the peptides, how many are left out at the N-terminal end, and the exclusions, a checked list of the saved
/// ones which can be edited. Library has the spectral libraries, a checked list of the saved ones which can be edited, and how
/// peptides are picked and ranked with them; building, exploring and filtering libraries are not here.
/// Modifications has the structural and isotope modifications, each a checked
/// list of the modifications of the user's settings which can be edited, the isotope label type whose
/// modifications are shown, the internal standard type, and the most variable modifications and neutral
/// losses a peptide may have. Quantification has the regression fit, normalization method, simple precursor
/// ratios, regression weighting, MS level, units, the figures of merit (how the LOD is calculated, the max
/// LOQ CV and bias), and the qualitative ion ratio threshold. The other peptide settings stay as the document
/// has them. Closing with OK gives the peptide settings as chosen, which <see cref="ChangeDocument"/> puts
/// into a document; Cancel gives null.
/// </summary>
internal sealed class PeptideSettingsUI : Window
{
    /// <summary>The tabs this dialog has, of Skyline's.</summary>
    public enum TABS { Digest, Prediction, Filter, Library, Modifications, Quantification }

    // As PeptideSettingsUI._quantMsLevels, which the MS level choices All, 1 and 2 stand for
    private static readonly int?[] QUANT_MS_LEVELS = { null, 1, 2 };

    private readonly SrmDocument _document;
    private readonly PeptideSettings _peptideSettings;
    private readonly QuantificationSettings _quantification;
    private readonly TabControl _tabs = new();

    // Digestion
    private readonly ComboBox _enzyme = new() { MinWidth = 220 };
    private readonly SettingsListComboDriver<Enzyme> _enzymeDriver;
    private readonly ComboBox _missedCleavages = new() { MinWidth = 70 };
    private readonly ComboBox _backgroundProteome = new() { MinWidth = 220 };
    private readonly TextBlock _uniquenessLabel = new() { Text = "Enforce peptide uniqueness by:", Margin = new Thickness(0, 6, 0, 0) };
    private readonly ComboBox _uniqueness = new() { MinWidth = 160 };
    private const string ADD_ITEM = "<Add...>";
    private const string EDIT_LIST = "<Edit list...>";
    private string _backgroundProteomeLast = string.Empty;

    // Prediction
    private readonly ComboBox _retentionTime = new() { MinWidth = 220 };
    private const string EDIT_CURRENT = "<Edit current...>";
    private string _retentionTimeLast = string.Empty;
    // The predictors added or edited here, which are taken from the user's list rather than the document
    private readonly HashSet<string> _retentionTimeEdited = new();
    private readonly CheckBox _useMeasuredRT = new() { Content = "Use measured retention times when present" };
    private readonly TextBox _measuredRTWindow = new() { Width = 70 };
    // As groupBoxPeakImputation
    private readonly CheckBox _imputeMissingPeaks = new() { Content = "Missing peaks" };
    private readonly ComboBox _runToRunAlignment = new() { MinWidth = 220 };
    private List<AlignmentTargetSpec> _alignmentOptions = new();
    private readonly TextBox _maxRtShift = new() { Width = 70 };
    private readonly TextBox _maxPeakWidthVariation = new() { Width = 70 };

    // Filter
    private readonly TextBox _minLength = new() { Width = 70 };
    private readonly TextBox _maxLength = new() { Width = 70 };
    private readonly TextBox _excludeNTermAAs = new() { Width = 70 };
    private readonly CheckBox _raggedEnds = new() { Content = "Exclude potential ragged ends" };
    private readonly CheckedSettingsList<PeptideExcludeRegex> _exclusions =
        new(() => Settings.Default.PeptideExcludeList, list => Settings.Default.PeptideExcludeList = (PeptideExcludeList)list);
    private readonly CheckBox _autoSelect = new() { Content = "Auto-select all matching peptides" };

    // Library
    private readonly CheckedListBox _libraries = new() { Height = 110 };
    private readonly StackPanel _pickPanel = new() { Spacing = 3 };
    private readonly Button _filterMidas = new() { Name = "btnFilter", Content = "Filter..." };
    private readonly ComboBox _pick = new() { MinWidth = 160 };
    private readonly ComboBox _rank = new() { MinWidth = 160 };
    private readonly CheckBox _limitPeptides = new() { Content = "Limit peptides per protein" };
    private readonly TextBox _peptideCount = new() { Width = 50 };
    private readonly TextBlock _peptidesLabel = new() { Text = "Peptides", VerticalAlignment = VerticalAlignment.Center };
    private PeptideRankId? _lastRankId;
    private string? _lastPeptideCount;
    private bool _updatingRanks;

    // Modifications
    private readonly CheckedListBox _staticMods = new() { Height = 96 };
    private readonly CheckedListBox _heavyMods = new() { Height = 96 };
    private readonly ComboBox _maxVariableMods = new() { MinWidth = 70 };
    private readonly ComboBox _maxNeutralLosses = new() { MinWidth = 70 };
    private readonly ComboBox _labelType = new() { MinWidth = 160 };
    private readonly ComboBox _standardType = new() { MinWidth = 160 };
    private readonly CheckedListBox _standardTypes = new() { Name = "listStandardTypes", Height = 72 };
    private readonly List<TypedModifications> _typedHeavyMods;
    private int _labelTypeIndex;

    // Quantification
    private readonly ComboBox _regressionFit = new() { MinWidth = 220 };
    private readonly ComboBox _normalizationMethod = new() { MinWidth = 220 };
    private readonly CheckBox _simpleRatios = new() { Content = "Simple precursor ratios" };
    private readonly ComboBox _regressionWeighting = new() { MinWidth = 220 };
    private readonly ComboBox _msLevel = new() { MinWidth = 100 };
    private readonly TextBox _units = new() { MinWidth = 220 };
    // False while the settings are only looked at, which says nothing of what is wrong with them
    private bool _showErrors = true;
    private readonly ComboBox _lodMethod = new() { MinWidth = 220 };
    private readonly TextBox _maxLoqCv = new() { Width = 70 };
    private readonly TextBox _maxLoqBias = new() { Width = 70 };
    private readonly TextBox _ionRatioThreshold = new() { Width = 70 };
    private bool _loading;

    public PeptideSettingsUI(SrmDocument document,
        SrmDocument.DOCUMENT_TYPE modeUI = SrmDocument.DOCUMENT_TYPE.proteomic, TABS? tab = null)
    {
        _document = document;
        _peptideSettings = document.Settings.PeptideSettings;
        _quantification = _peptideSettings.Quantification;
        Title = modeUI == SrmDocument.DOCUMENT_TYPE.small_molecules ? "Molecule Settings" : "Peptide Settings";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var modifications = _peptideSettings.Modifications;
        _typedHeavyMods = modifications.GetHeavyModifications().ToList();
        if (_typedHeavyMods.Count == 0)
            _typedHeavyMods.Add(new TypedModifications(IsotopeLabelType.heavy, new StaticMod[0]));

        _enzymeDriver = new SettingsListComboDriver<Enzyme>(this, _enzyme, () => Settings.Default.EnzymeList,
            list => Settings.Default.EnzymeList = (EnzymeList)list,
            (owner, enzyme, existing) => new EditEnzymeDlg(enzyme, existing).ShowDialog<Enzyme?>(owner), _peptideSettings.Enzyme);

        _loading = true;
        try
        {
            LoadDigestion();
            LoadPrediction();
            LoadFilter();
            LoadLibraries();
            LoadModifications(modifications);

            _regressionFit.ItemsSource = RegressionFit.All.ToList();
            _regressionFit.SelectedItem = _quantification.RegressionFit;
            _normalizationMethod.ItemsSource = NormalizationMethods(_quantification.NormalizationMethod);
            _normalizationMethod.SelectedItem = _quantification.NormalizationMethod ?? NormalizationMethod.NONE;
            _simpleRatios.IsChecked = _quantification.SimpleRatios;
            _regressionWeighting.ItemsSource = RegressionWeighting.All.ToList();
            _regressionWeighting.SelectedItem = _quantification.RegressionWeighting;
            _msLevel.ItemsSource = new[] { "All", "1", "2" };
            _msLevel.SelectedIndex = Math.Max(0, Array.IndexOf(QUANT_MS_LEVELS, _quantification.MsLevel));
            _units.Text = _quantification.Units ?? string.Empty;
            UpdateLodOptions(_quantification.LodCalculation ?? LodCalculation.NONE);
            _maxLoqCv.Text = Format(_quantification.MaxLoqCv);
            _maxLoqBias.Text = Format(_quantification.MaxLoqBias);
            _ionRatioThreshold.Text = Format(_quantification.QualitativeIonRatioThreshold);
        }
        finally
        {
            _loading = false;
        }
        _regressionFit.SelectionChanged += (_, _) => RegressionFitChanged();
        _labelType.SelectionChanged += (_, _) => LabelTypeChanged();
        _backgroundProteome.SelectionChanged += (_, _) => BackgroundProteomeChosen();
        _libraries.ItemCheckChanged += (_, _) => LibrariesChanged();
        _pick.SelectionChanged += (_, _) => PickChanged();
        _rank.SelectionChanged += (_, _) => RankChanged();
        _limitPeptides.IsCheckedChanged += (_, _) => LimitPeptidesChanged();

        _tabs.ItemsSource = new[]
        {
            new TabItem { Header = "Digestion", Content = CreateDigestionTab() },
            new TabItem { Header = "Prediction", Content = CreatePredictionTab() },
            new TabItem { Header = "Filter", Content = CreateFilterTab() },
            new TabItem { Header = "Library", Content = CreateLibraryTab() },
            new TabItem { Header = "Modifications", Content = CreateModificationsTab() },
            new TabItem { Header = "Quantification", Content = CreateQuantificationTab() },
        };
        _tabs.SelectedIndex = (int)(tab ?? TABS.Quantification);
        _tabs.SelectionChanged += (_, e) =>
        {
            // The drop-down lists within the tabs raise the event through the tabs too
            if (ReferenceEquals(e.Source, _tabs) && SelectedTab == TABS.Quantification)
                UpdateNormalizationMethods();
        };

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel();
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(_tabs);
        Content = panel;
    }

    private static string Format(double? value) => value?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;

    /// <summary>Asks for files, for the Browse button of the libraries' editor.</summary>
    public FileDialogs FileDialogs { get; set; } = new();

    /// <summary>The container of the document, whose library manager builds a library.</summary>
    public ResultsMemoryDocumentContainer? DocumentContainer { get; init; }

    /// <summary>The window whose options Koina's predictions follow.</summary>
    public MainWindow? MainWindow { get; init; }

    private void LoadDigestion()
    {
        _enzymeDriver.LoadList(_peptideSettings.Enzyme.GetKey());
        _missedCleavages.ItemsSource = Enumerable.Range(DigestSettings.MIN_MISSED_CLEAVAGES,
            DigestSettings.MAX_MISSED_CLEAVAGES - DigestSettings.MIN_MISSED_CLEAVAGES + 1).ToList();
        _missedCleavages.SelectedItem = _peptideSettings.DigestSettings.MaxMissedCleavages;
        if (_missedCleavages.SelectedIndex < 0)
            _missedCleavages.SelectedIndex = 0;
        LoadBackgroundProteomes(_peptideSettings.BackgroundProteome.Name);
        // In the order of PeptideFilter.PeptideUniquenessConstraint
        _uniqueness.ItemsSource = new[] { "None", "Proteins", "Genes", "Species" };
        _uniqueness.SelectedIndex = (int)_peptideSettings.Filter.PeptideUniqueness;
        UpdatePeptideUniquenessEnabled();
    }

    /// <summary>
    /// The saved background proteomes, with <paramref name="selected"/> chosen, then the items that add or edit
    /// them, as SettingsListComboDriver.LoadList.
    /// </summary>
    private void LoadBackgroundProteomes(string selected)
    {
        _backgroundProteomeLast = selected;
        _backgroundProteome.ItemsSource = WithName(Settings.Default.BackgroundProteomeList.Select(spec => spec.Name), selected)
            .Concat(new[] { ADD_ITEM, EDIT_LIST }).ToList();
        _backgroundProteome.SelectedItem = selected;
    }

    /// <summary>
    /// As SettingsListComboDriver.SelectedIndexChangedEvent: an editing item goes back to the proteome chosen before
    /// it, and opens its editor once the drop-down has closed.
    /// </summary>
    private void BackgroundProteomeChosen()
    {
        if (_backgroundProteome.SelectedItem is not string chosen)
            return;
        if (chosen != ADD_ITEM && chosen != EDIT_LIST)
        {
            _backgroundProteomeLast = chosen;
            UpdatePeptideUniquenessEnabled();
            return;
        }
        _backgroundProteome.SelectedItem = _backgroundProteomeLast;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (chosen == ADD_ITEM)
                AddBackgroundProteome();
            else
                EditBackgroundProteomeList();
        });
    }

    /// <summary>Adds a background proteome in a <see cref="BuildBackgroundProteomeDlg"/>, and chooses it.</summary>
    private void AddBackgroundProteome()
    {
        var list = Settings.Default.BackgroundProteomeList;
        new BuildBackgroundProteomeDlg(null, list.ToList()) { FileDialogs = FileDialogs }
            .ShowDialog<BackgroundProteomeSpec?>(this).ContinueWith(task =>
            {
                if (task.Result is not { } spec)
                    return;
                Settings.Default.BackgroundProteomeList = (BackgroundProteomeList)list.ChangeItemsWith(items => items.Add(spec));
                LoadBackgroundProteomes(spec.Name);
            }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Edits the background proteomes in an <see cref="EditListDlg{TList,TItem}"/>, as SettingsListComboDriver.EditList.</summary>
    private void EditBackgroundProteomeList()
    {
        var list = Settings.Default.BackgroundProteomeList;
        var dlg = new EditListDlg<SettingsListBase<BackgroundProteomeSpec>, BackgroundProteomeSpec>(list)
        {
            ItemEditor = (owner, spec, existing) =>
                new BuildBackgroundProteomeDlg(spec, existing.ToList()) { FileDialogs = FileDialogs }
                    .ShowDialog<BackgroundProteomeSpec?>(owner),
            CopyItemFunc = list.CopyItem,
        };
        dlg.ShowDialog<IReadOnlyList<BackgroundProteomeSpec>?>(this).ContinueWith(task =>
        {
            var listNew = task.Result;
            if (listNew == null)
                return;
            // The list leaves out None, which stays first
            Settings.Default.BackgroundProteomeList = (BackgroundProteomeList)list.ChangeItemsWith(items =>
            {
                var excluded = items.Take(list.ExcludeDefaults).ToList();
                items.Clear();
                items.AddRange(excluded.Concat(listNew));
            });
            string selected = _backgroundProteomeLast;
            if (!listNew.Any(spec => Equals(spec.Name, selected)))
                selected = BackgroundProteome.NONE.Name;
            LoadBackgroundProteomes(selected);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>The names of a list, with <paramref name="name"/> added when the list lacks it.</summary>
    private static List<string> WithName(IEnumerable<string> names, string name)
    {
        var list = names.ToList();
        if (!list.Contains(name))
            list.Add(name);
        return list;
    }

    /// <summary>The background proteome chosen: the document's own when its name is chosen, else the saved one.</summary>
    private BackgroundProteomeSpec BackgroundProteomeSpec
    {
        get
        {
            var name = SelectedName(_backgroundProteome);
            if (Equals(name, _peptideSettings.BackgroundProteome.Name))
                return _peptideSettings.BackgroundProteome;
            return Settings.Default.BackgroundProteomeList.TryGetValue(name, out var spec) ? spec : BackgroundProteome.NONE;
        }
    }

    private static string SelectedName(ComboBox comboBox) => comboBox.SelectedItem as string ?? string.Empty;

    // Uniqueness is enforced with the background proteome, so it is chosen only when there is one
    private void UpdatePeptideUniquenessEnabled()
    {
        _uniquenessLabel.IsEnabled = _uniqueness.IsEnabled = !BackgroundProteomeSpec.IsNone;
    }

    private Control CreateDigestionTab()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        AddField(panel, "Enzyme:", _enzyme);
        AddField(panel, "Max missed cleavages:", _missedCleavages);
        AddField(panel, "Background proteome:", _backgroundProteome);
        panel.Children.Add(_uniquenessLabel);
        _uniqueness.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(_uniqueness);
        return panel;
    }

    /// <summary>
    /// As PeptideSettingsUI.ValidateNewSettings for the Digestion tab: the enzyme, digestion, background
    /// proteome and peptide uniqueness as chosen, or false after saying what is wrong.
    /// </summary>
    private bool TryGetDigestion(out Enzyme enzyme, out DigestSettings digest, out BackgroundProteome backgroundProteome,
        out PeptideFilter.PeptideUniquenessConstraint uniqueness)
    {
        var current = _peptideSettings;
        enzyme = _enzymeDriver.Selected ?? current.Enzyme;
        int maxMissedCleavages = _missedCleavages.SelectedItem as int? ?? current.DigestSettings.MaxMissedCleavages;
        digest = new DigestSettings(maxMissedCleavages, _raggedEnds.IsChecked == true);
        if (Equals(digest, current.DigestSettings))
            digest = current.DigestSettings;

        var backgroundProteomeSpec = BackgroundProteomeSpec;
        backgroundProteome = BackgroundProteome.NONE;
        if (!backgroundProteomeSpec.IsNone)
        {
            backgroundProteome = current.BackgroundProteome.EqualsSpec(backgroundProteomeSpec)
                ? current.BackgroundProteome
                : new BackgroundProteome(backgroundProteomeSpec);
            if (backgroundProteome.DatabaseInvalid)
            {
                string message = string.Format(CultureInfo.CurrentCulture, "Failed to load background proteome {0}.",
                                     backgroundProteomeSpec.Name) + Environment.NewLine +
                                 string.Format(CultureInfo.CurrentCulture, File.Exists(backgroundProteomeSpec.DatabasePath)
                                     ? "The file {0} may not be a valid proteome file."
                                     : "The file {0} is missing.", backgroundProteomeSpec.DatabasePath);
                uniqueness = current.Filter.PeptideUniqueness;
                ShowError(TABS.Digest, message, _backgroundProteome);
                return false;
            }
        }
        if (Equals(backgroundProteome, current.BackgroundProteome))
            backgroundProteome = current.BackgroundProteome;

        uniqueness = backgroundProteome.IsNone
            ? PeptideFilter.PeptideUniquenessConstraint.none
            : (PeptideFilter.PeptideUniquenessConstraint)Math.Max(0, _uniqueness.SelectedIndex);
        return true;
    }

    private void LoadFilter()
    {
        var filter = _peptideSettings.Filter;
        _minLength.Text = filter.MinPeptideLength.ToString(CultureInfo.CurrentCulture);
        _maxLength.Text = filter.MaxPeptideLength.ToString(CultureInfo.CurrentCulture);
        _excludeNTermAAs.Text = filter.ExcludeNTermAAs.ToString(CultureInfo.CurrentCulture);
        _raggedEnds.IsChecked = _peptideSettings.DigestSettings.ExcludeRaggedEnds;
        _exclusions.LoadList(filter.Exclusions);
        _autoSelect.IsChecked = filter.AutoSelect;
    }

    private Control CreateFilterTab()
    {
        _exclusions.ListBox.Height = 110;
        var editExclusions = new Button { Content = "Edit list...", HorizontalAlignment = HorizontalAlignment.Left };
        editExclusions.Click += (_, _) => _exclusions.EditList(this, (owner, exclusion, existing) =>
            new EditExclusionDlg(exclusion, existing).ShowDialog<PeptideExcludeRegex?>(owner), Settings.Default.PeptideExcludeList.CopyItem);

        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        var lengths = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24 };
        foreach (var (label, textBox) in new[] { ("Min length:", _minLength), ("Max length:", _maxLength) })
        {
            var length = new StackPanel { Spacing = 3 };
            AddField(length, label, textBox);
            lengths.Children.Add(length);
        }
        panel.Children.Add(lengths);
        AddField(panel, "Exclude N-terminal AAs:", _excludeNTermAAs);
        panel.Children.Add(_raggedEnds);
        panel.Children.Add(new TextBlock { Text = "Exclude peptides containing:", Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(_exclusions.ListBox);
        panel.Children.Add(editExclusions);
        _autoSelect.Margin = new Thickness(0, 6, 0, 0);
        panel.Children.Add(_autoSelect);
        return panel;
    }

    /// <summary>
    /// As PeptideSettingsUI.ValidateNewSettings for the Filter tab: the peptide filter as chosen, or null after
    /// saying what is wrong.
    /// </summary>
    private PeptideFilter? GetPeptideFilter(PeptideFilter.PeptideUniquenessConstraint uniqueness)
    {
        if (!TryGetInteger(TABS.Filter, _excludeNTermAAs, "Exclude N-terminal AAs",
                PeptideFilter.MIN_EXCLUDE_NTERM_AA, PeptideFilter.MAX_EXCLUDE_NTERM_AA, out int excludeNTermAAs) ||
            !TryGetInteger(TABS.Filter, _minLength, "Min length",
                PeptideFilter.MIN_MIN_LENGTH, PeptideFilter.MAX_MIN_LENGTH, out int minLength) ||
            !TryGetInteger(TABS.Filter, _maxLength, "Max length",
                Math.Max(PeptideFilter.MIN_MAX_LENGTH, minLength), PeptideFilter.MAX_MAX_LENGTH, out int maxLength))
        {
            return null;
        }
        try
        {
            var filter = new PeptideFilter(excludeNTermAAs, minLength, maxLength, _exclusions.Chosen, _autoSelect.IsChecked == true, uniqueness);
            return Equals(filter, _peptideSettings.Filter) ? _peptideSettings.Filter : filter;
        }
        catch (InvalidDataException x)
        {
            ShowError(TABS.Filter, x.Message, _minLength);
            return null;
        }
    }

    /// <summary>As MessageBoxHelper.ValidateNumberTextBox: the integer in the box, or false after saying what is wrong with it.</summary>
    private bool TryGetInteger(TABS tab, TextBox textBox, string name, int min, int max, out int value)
    {
        string? error = null;
        if (!int.TryParse(textBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out value))
            error = string.Format(CultureInfo.CurrentCulture, "{0} must contain an integer.", name);
        else if (value < min)
            error = string.Format(CultureInfo.CurrentCulture, "{0} must be greater than or equal to {1}.", name, min);
        else if (value > max)
            error = string.Format(CultureInfo.CurrentCulture, "{0} must be less than or equal to {1}.", name, max);
        if (error == null)
            return true;
        ShowError(tab, error, textBox);
        return false;
    }

    private static string NoneName => pwiz.Skyline.Properties.Resources.SettingsList_ELEMENT_NONE_None;

    private void LoadPrediction()
    {
        var prediction = _peptideSettings.Prediction;
        LoadRetentionTimes(prediction.RetentionTime?.Name ?? NoneName);
        _retentionTime.SelectionChanged += (_, _) => RetentionTimeChosen();
        _useMeasuredRT.IsChecked = _measuredRTWindow.IsEnabled = prediction.UseMeasuredRTs;
        if (prediction.MeasuredRTWindow.HasValue)
            _measuredRTWindow.Text = prediction.MeasuredRTWindow.Value.ToString(CultureInfo.CurrentCulture);
        // As cbUseMeasuredRT_CheckedChanged: a window not used is cleared unless it is valid
        _useMeasuredRT.IsCheckedChanged += (_, _) =>
        {
            bool enable = _useMeasuredRT.IsChecked == true;
            _measuredRTWindow.IsEnabled = enable;
            if (!enable && !string.IsNullOrEmpty(_measuredRTWindow.Text) &&
                (!double.TryParse(_measuredRTWindow.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double window) ||
                 window < PeptidePrediction.MIN_MEASURED_RT_WINDOW || window > PeptidePrediction.MAX_MEASURED_RT_WINDOW))
            {
                _measuredRTWindow.Text = string.Empty;
            }
        };
    }

    /// <summary>
    /// The retention time predictors, with <paramref name="selected"/> chosen, then the items that add or edit
    /// them, as SettingsListComboDriver.LoadList.
    /// </summary>
    private void LoadRetentionTimes(string selected)
    {
        var names = new List<string> { NoneName };
        names.AddRange(Settings.Default.RetentionTimeList.Select(regression => regression.Name));
        var current = _peptideSettings.Prediction.RetentionTime;
        if (current != null && !names.Contains(current.Name))
            names.Add(current.Name);
        if (!names.Contains(selected))
            names.Add(selected);
        _retentionTimeLast = selected;
        _retentionTime.ItemsSource = names.Concat(new[] { ADD_ITEM, EDIT_CURRENT, EDIT_LIST }).ToList();
        _retentionTime.SelectedItem = selected;
    }

    /// <summary>
    /// As SettingsListComboDriver.SelectedIndexChangedEvent: an editing item goes back to the predictor chosen
    /// before it, and opens its editor once the drop-down has closed.
    /// </summary>
    private void RetentionTimeChosen()
    {
        if (_retentionTime.SelectedItem is not string chosen)
            return;
        if (chosen != ADD_ITEM && chosen != EDIT_CURRENT && chosen != EDIT_LIST)
        {
            _retentionTimeLast = chosen;
            return;
        }
        _retentionTime.SelectedItem = _retentionTimeLast;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (chosen == ADD_ITEM)
                EditRetentionTime(null);
            else if (chosen == EDIT_CURRENT)
                EditRetentionTime(SelectedRetentionTime);
            else
                EditRetentionTimeList();
        });
    }

    // The predictor chosen: the user's own of that name, else the document's
    private RetentionTimeRegression? SelectedRetentionTime
    {
        get
        {
            string name = SelectedName(_retentionTime);
            if (Equals(name, NoneName))
                return null;
            return Settings.Default.RetentionTimeList.FirstOrDefault(regression => Equals(regression.Name, name)) ??
                   (Equals(_peptideSettings.Prediction.RetentionTime?.Name, name) ? _peptideSettings.Prediction.RetentionTime : null);
        }
    }

    /// <summary>Adds a predictor, or edits one, in an <see cref="EditRTDlg"/>, as PeptideSettingsUI.EditRegression, and chooses it.</summary>
    private void EditRetentionTime(RetentionTimeRegression? regression)
    {
        var list = Settings.Default.RetentionTimeList;
        var existingNames = list.Where(item => !Equals(item.Name, regression?.Name)).Select(item => item.Name).ToList();
        new EditRTDlg(_document, regression, existingNames) { FileDialogs = FileDialogs }
            .ShowDialog<RetentionTimeRegression?>(this).ContinueWith(task =>
            {
                if (task.Result is not { } edited)
                    return;
                Settings.Default.RetentionTimeList = (RetentionTimeList)list.ChangeItemsWith(items =>
                {
                    int i = regression != null ? items.IndexOf(item => Equals(item.Name, regression.Name)) : -1;
                    if (i >= 0)
                        items[i] = edited;
                    else
                        items.Add(edited);
                });
                _retentionTimeEdited.Add(edited.Name);
                LoadRetentionTimes(edited.Name);
            }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Edits the predictors in an <see cref="EditListDlg{TList,TItem}"/>, as SettingsListComboDriver.EditList.</summary>
    private void EditRetentionTimeList()
    {
        var list = Settings.Default.RetentionTimeList;
        var dlg = new EditListDlg<SettingsListBase<RetentionTimeRegression>, RetentionTimeRegression>(list)
        {
            ItemEditor = (owner, regression, existing) =>
                new EditRTDlg(_document, regression, existing.Select(item => item.Name).ToList()) { FileDialogs = FileDialogs }
                    .ShowDialog<RetentionTimeRegression?>(owner),
            CopyItemFunc = list.CopyItem,
        };
        dlg.ShowDialog<IReadOnlyList<RetentionTimeRegression>?>(this).ContinueWith(task =>
        {
            var listNew = task.Result;
            if (listNew == null)
                return;
            // The list leaves out None, which stays first
            Settings.Default.RetentionTimeList = (RetentionTimeList)list.ChangeItemsWith(items =>
            {
                var excluded = items.Take(list.ExcludeDefaults).ToList();
                items.Clear();
                items.AddRange(excluded.Concat(listNew));
            });
            foreach (var regression in listNew)
                _retentionTimeEdited.Add(regression.Name);
            string selected = _retentionTimeLast;
            if (!Equals(selected, NoneName) && !listNew.Any(regression => Equals(regression.Name, selected)))
                selected = NoneName;
            LoadRetentionTimes(selected);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // As PeptideSettingsUI.btnUpdateCalculator: the retention time calculators, apart from the predictors that use them
    private Button CreateCalculatorsButton()
    {
        var add = new MenuItem { Header = "_Add..." };
        add.Click += async (_, _) => await AddCalculator();
        var editCurrent = new MenuItem { Header = "Edit _Current..." };
        editCurrent.Click += async (_, _) =>
        {
            if (SelectedRetentionTime?.Calculator is RCalcIrt calculator)
                await EditRTDlg.EditCalculator(this, _document, calculator, FileDialogs);
        };
        var editList = new MenuItem { Header = "_Edit List..." };
        editList.Click += async (_, _) => await EditCalculatorList();
        var menu = new MenuFlyout { Items = { add, editCurrent, editList } };
        menu.Opening += (_, _) => editCurrent.IsVisible = SelectedRetentionTime?.Calculator is RCalcIrt;
        return new Button { Content = "Retention time calculators", Flyout = menu, Margin = new Thickness(0, 4, 0, 0) };
    }

    // A new calculator comes with a predictor that uses it, named for it
    private async Task AddCalculator()
    {
        if (await EditRTDlg.EditCalculator(this, _document, null, FileDialogs) is not { } calculator)
            return;
        var predictors = Settings.Default.RetentionTimeList;
        var name = Helpers.GetUniqueName(calculator.Name, unique => !predictors.Contains(predictor => Equals(predictor.Name, unique)));
        var regression = new RetentionTimeRegression(name, calculator, null, null, ImportPeptideSearch.DEFAULT_RT_WINDOW,
            new List<MeasuredRetentionTime>());
        Settings.Default.RetentionTimeList = (RetentionTimeList)predictors.ChangeItemsWith(items => items.Add(regression));
        _retentionTimeEdited.Add(name);
        LoadRetentionTimes(name);
    }

    private async Task EditCalculatorList()
    {
        var list = Settings.Default.RTScoreCalculatorList;
        var listNew = await new EditListDlg<SettingsListBase<RetentionScoreCalculatorSpec>, RetentionScoreCalculatorSpec>(list)
        {
            // Only an iRT calculator can be edited
            ItemEditor = async (owner, calculator, existing) => calculator != null && calculator is not RCalcIrt
                ? calculator
                : await new EditIrtCalcDlg(_document, (RCalcIrt?)calculator, existing) { FileDialogs = FileDialogs }.ShowDialog<RCalcIrt?>(owner),
            CopyItemFunc = list.CopyItem,
        }.ShowDialog<IReadOnlyList<RetentionScoreCalculatorSpec>?>(this);
        if (listNew == null)
            return;
        // The list leaves out the calculators that cannot be edited, which stay first
        Settings.Default.RTScoreCalculatorList = (RTScoreCalculatorList)list.ChangeItemsWith(items =>
        {
            var excluded = items.Take(list.ExcludeDefaults).ToList();
            items.Clear();
            items.AddRange(excluded.Concat(listNew));
        });
    }

    private Control CreatePredictionTab()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        AddField(panel, "Retention time predictor:", _retentionTime);
        panel.Children.Add(CreateCalculatorsButton());
        _useMeasuredRT.Margin = new Thickness(0, 8, 0, 0);
        panel.Children.Add(_useMeasuredRT);
        var window = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(18, 0, 0, 0) };
        window.Children.Add(new TextBlock { Text = "Time window:", VerticalAlignment = VerticalAlignment.Center });
        window.Children.Add(_measuredRTWindow);
        window.Children.Add(new TextBlock { Text = "min", VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(window);

        // As PeptideSettingsUI.UpdateAlignmentDropdown: the default, the current target, and each target that
        // differs from the default for these settings
        var currentTarget = _peptideSettings.Imputation.AlignmentTarget ?? AlignmentTargetSpec.Default;
        _alignmentOptions = AlignmentTargetSpec.GetOptions(_peptideSettings)
            .Where(option => Equals(AlignmentTargetSpec.Default, option) || Equals(currentTarget, option) || !option.IsSameAsDefault(_peptideSettings))
            .ToList();
        if (!_alignmentOptions.Contains(currentTarget))
            _alignmentOptions.Insert(0, currentTarget);
        _runToRunAlignment.ItemsSource = _alignmentOptions.Select(option => option.GetLabel(_peptideSettings)).ToList();
        _runToRunAlignment.SelectedIndex = _alignmentOptions.IndexOf(currentTarget);
        var alignment = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 12, 0, 0) };
        alignment.Children.Add(new TextBlock { Text = "Run-to-run alignment:", VerticalAlignment = VerticalAlignment.Center });
        alignment.Children.Add(_runToRunAlignment);
        panel.Children.Add(alignment);

        // As groupBoxPeakImputation: the peaks Edit > Integration > Impute Peak Boundaries replaces
        var imputation = _peptideSettings.Imputation;
        _imputeMissingPeaks.IsChecked = imputation.ImputeMissingPeaks;
        _maxRtShift.Text = imputation.MaxRtShift?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        _maxPeakWidthVariation.Text = (imputation.MaxPeakWidthVariation * 100)?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        panel.Children.Add(new TextBlock { Text = "Impute boundaries for", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 12, 0, 0) });
        _imputeMissingPeaks.Margin = new Thickness(8, 0, 0, 0);
        panel.Children.Add(_imputeMissingPeaks);
        foreach (var (label, textBox, unit) in new[]
                 {
                     ("RT delta greater than:", _maxRtShift, "min"),
                     ("Width delta greater than:", _maxPeakWidthVariation, "%"),
                 })
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(8, 0, 0, 0) };
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Width = 170 });
            row.Children.Add(textBox);
            row.Children.Add(new TextBlock { Text = unit, VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(row);
        }
        return panel;
    }

    /// <summary>
    /// As PeptideSettingsUI.ValidateNewSettings for groupBoxPeakImputation: whether missing peaks are imputed, and
    /// the retention time and width changes past which a peak is, with the run-to-run alignment chosen, or null
    /// after saying what is wrong.
    /// </summary>
    private ImputationSettings? GetImputation()
    {
        var imputation = _peptideSettings.Imputation.ChangeImputeMissing(_imputeMissingPeaks.IsChecked == true);
        int alignmentIndex = _runToRunAlignment.SelectedIndex;
        if (alignmentIndex >= 0 && alignmentIndex < _alignmentOptions.Count)
            imputation = imputation.ChangeAlignmentTarget(_alignmentOptions[alignmentIndex]);
        if (!TryGetValue(_maxRtShift, "RT delta greater than", out var maxRtShift, TABS.Prediction))
            return null;
        if (!TryGetValue(_maxPeakWidthVariation, "Width delta greater than", out var maxPeakWidthVariation, TABS.Prediction))
            return null;
        return imputation.ChangeMaxRtShift(maxRtShift).ChangeMaxPeakWidthVariation(maxPeakWidthVariation / 100);
    }

    /// <summary>
    /// As PeptideSettingsUI.ValidateNewSettings for the Prediction tab: the retention time predictor chosen and
    /// the window of measured times, with the document's other prediction settings, or null after saying what is wrong.
    /// </summary>
    private PeptidePrediction? GetPrediction()
    {
        var current = _peptideSettings.Prediction;
        string name = SelectedName(_retentionTime);
        RetentionTimeRegression? retentionTime = null;
        if (!Equals(name, NoneName))
        {
            // A predictor edited here is the user's, else the document's own of that name
            retentionTime = Equals(current.RetentionTime?.Name, name) && !_retentionTimeEdited.Contains(name)
                ? current.RetentionTime
                : Settings.Default.GetRetentionTimeByName(name);
        }
        double? measuredRTWindow = null;
        var text = _measuredRTWindow.Text?.Trim() ?? string.Empty;
        if (text.Length > 0)
        {
            const string label = "Time window";
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double window))
            {
                ShowError(TABS.Prediction, label + " must contain a decimal value.", _measuredRTWindow);
                return null;
            }
            if (window < PeptidePrediction.MIN_MEASURED_RT_WINDOW || window > PeptidePrediction.MAX_MEASURED_RT_WINDOW)
            {
                ShowError(TABS.Prediction, string.Format(CultureInfo.CurrentCulture, "{0} must be between {1} and {2}.", label,
                    PeptidePrediction.MIN_MEASURED_RT_WINDOW, PeptidePrediction.MAX_MEASURED_RT_WINDOW), _measuredRTWindow);
                return null;
            }
            measuredRTWindow = window;
        }
        var prediction = current.ChangeRetentionTime(retentionTime)
            .ChangeUseMeasuredRTs(_useMeasuredRT.IsChecked == true)
            .ChangeMeasuredRTWindow(measuredRTWindow);
        return Equals(prediction, current) ? current : prediction;
    }

    private void LoadLibraries()
    {
        var libraries = _peptideSettings.Libraries;
        var chosenNames = libraries.LibrarySpecs.Where(spec => spec != null).Select(spec => spec.Name).ToList();
        _libraries.SetItems(Settings.Default.SpectralLibraryList.Select(spec => spec.Name).Union(chosenNames).ToList(),
            new HashSet<string>(chosenNames));
        // In the order of PeptidePick
        _pick.ItemsSource = new[] { "Library", "Filter", "Library and Filter", "Library or Filter" };
        _pick.SelectedIndex = (int)libraries.Pick;
        _lastRankId = libraries.RankId;
        _lastPeptideCount = libraries.PeptideCount?.ToString(CultureInfo.CurrentCulture);
        _pickPanel.IsVisible = chosenNames.Count > 0;
        UpdateRanks();
        if (!IsRankedPick)
        {
            _rank.SelectedIndex = -1;
            _rank.IsEnabled = false;
        }
    }

    /// <summary>The checked libraries: each as the saved list has it, or else as the document has it.</summary>
    private IList<LibrarySpec> ChosenLibrarySpecs
    {
        get
        {
            var current = _peptideSettings.Libraries.LibrarySpecs.Where(spec => spec != null).ToList();
            var chosen = new List<LibrarySpec>();
            foreach (var name in _libraries.CheckedTexts)
            {
                if (Settings.Default.SpectralLibraryList.TryGetValue(name, out var spec))
                {
                    chosen.Add(spec);
                    continue;
                }
                var specCurrent = current.FirstOrDefault(s => Equals(s.Name, name));
                if (specCurrent != null)
                    chosen.Add(specCurrent);
            }
            return chosen;
        }
    }

    private bool IsRankedPick => _pick.SelectedIndex == (int)PeptidePick.library || _pick.SelectedIndex == (int)PeptidePick.both;

    private PeptideRankId? SelectedRankId => _rank.SelectedIndex > 0 ? _rank.SelectedItem as PeptideRankId : null;

    private Control CreateLibraryTab()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        panel.Children.Add(new TextBlock { Text = "Libraries:", Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(_libraries);
        var editLibraries = new Button { Content = "Edit list...", HorizontalAlignment = HorizontalAlignment.Left };
        editLibraries.Click += (_, _) => EditLibraryList();
        var build = new Button { Content = "Build..." };
        build.Click += (_, _) => _ = ShowBuildLibraryDlg();
        var explore = new Button { Content = "Explore..." };
        explore.Click += (_, _) => _ = ShowViewLibraryDlg();
        var libraryButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        libraryButtons.Children.Add(editLibraries);
        libraryButtons.Children.Add(build);
        libraryButtons.Children.Add(explore);
        _filterMidas.Click += (_, _) => _ = ShowFilterMidasDlg();
        libraryButtons.Children.Add(_filterMidas);
        UpdateFilterMidas();
        panel.Children.Add(libraryButtons);

        AddField(_pickPanel, "Pick peptides matching:", _pick);
        AddField(_pickPanel, "Rank peptides by:", _rank);
        _limitPeptides.Margin = new Thickness(0, 8, 0, 0);
        _pickPanel.Children.Add(_limitPeptides);
        // "Peptides" comes before the count in the logical tree, which automation reads, so that it labels
        // the count, and after it on the screen
        var count = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto"), Margin = new Thickness(20, 0, 0, 0) };
        _peptidesLabel.Margin = new Thickness(4, 0, 0, 0);
        Grid.SetColumn(_peptidesLabel, 1);
        Grid.SetColumn(_peptideCount, 0);
        count.Children.Add(_peptidesLabel);
        count.Children.Add(_peptideCount);
        _pickPanel.Children.Add(count);
        panel.Children.Add(_pickPanel);
        return panel;
    }

    /// <summary>As PeptideSettingsUI.listLibraries_ItemCheck: picking shows only with a library checked.</summary>
    private void LibrariesChanged()
    {
        if (_loading || _updatingRanks)
            return;
        _pickPanel.IsVisible = _libraries.CheckedTexts.Count > 0;
        UpdateFilterMidas();
        if (IsRankedPick)
            UpdateRanks();
    }

    private void UpdateFilterMidas() =>
        _filterMidas.IsVisible = _document.Settings.HasResults && ChosenLibrarySpecs.OfType<MidasLibSpec>().Any();

    /// <summary>
    /// As PeptideSettingsUI.ShowFilterMidasDlg: the spectra of the document's MIDAS library which match the document become a
    /// library of their own, which joins the settings list.
    /// </summary>
    private async Task ShowFilterMidasDlg()
    {
        string? documentPath = MainWindow!.DocumentFilePath;
        var midasLibSpecs = ChosenLibrarySpecs.OfType<MidasLibSpec>().ToList();
        if (midasLibSpecs.Count > 1)
            midasLibSpecs = midasLibSpecs.Where(spec => spec.Name == MidasLibSpec.GetName(documentPath)).ToList();
        if (midasLibSpecs.Count != 1)
        {
            await MessageDlg.Show(this, "Multiple MIDAS libraries in document. Select only one before filtering.");
            return;
        }
        var midasLibSpec = midasLibSpecs[0];
        var dlg = new FilterMidasLibraryDlg(documentPath, midasLibSpec, Settings.Default.SpectralLibraryList.ToList()) { FileDialogs = FileDialogs };
        if (await dlg.ShowDialog<Tuple<string, string>?>(this) is not { } filtered)
            return;
        string fileName = Path.GetFileName(midasLibSpec.FilePath);
        var libraryManager = DocumentContainer!.LibraryManager;
        LibrarySpec? librarySpec = null;
        try
        {
            var broker = new ProgressWaitBroker(monitor =>
            {
                if (libraryManager.LoadLibrary(midasLibSpec, () => new DefaultFileLoadMonitor(monitor)) is not MidasLibrary library)
                    return;
                var builder = new MidasBlibBuilder(_document, library, filtered.Item1, filtered.Item2);
                builder.BuildLibrary(null);
                librarySpec = builder.LibrarySpec;
            });
            if (!await LongWaitDlg.PerformWork(this, "Loading MIDAS Library", "Loading " + fileName, broker.PerformWork))
                return;
        }
        catch (Exception x)
        {
            await MessageDlg.Show(this, x.Message);
            return;
        }
        if (librarySpec == null)
        {
            await MessageDlg.Show(this, string.Format(CultureInfo.CurrentCulture, "Failed loading MIDAS library {0}.", fileName));
            return;
        }
        Settings.Default.SpectralLibraryList = Settings.Default.SpectralLibraryList.ChangeAdd(librarySpec);
        var chosenNames = _libraries.CheckedTexts.ToHashSet();
        _libraries.SetItems(Settings.Default.SpectralLibraryList.Select(spec => spec.Name).Union(chosenNames).ToList(), chosenNames, librarySpec.Name);
    }

    /// <summary>As PeptideSettingsUI.comboMatching_SelectedIndexChanged: ranking is for picking by library.</summary>
    private void PickChanged()
    {
        if (_loading)
            return;
        if (IsRankedPick)
        {
            UpdateRanks();
            _rank.IsEnabled = true;
        }
        else
        {
            if (_rank.SelectedIndex != -1)
                _lastRankId = _rank.SelectedItem as PeptideRankId;
            _rank.SelectedIndex = -1;
            _rank.IsEnabled = false;
        }
    }

    /// <summary>
    /// As PeptideSettingsUI.UpdateRanks: the ranks of the checked libraries, keeping the one chosen last
    /// when every checked library has it.
    /// </summary>
    private void UpdateRanks()
    {
        if (_rank.SelectedIndex != -1)
            _lastRankId = _rank.SelectedItem as PeptideRankId;
        var rankId = _lastRankId;
        var rankIds = new HashSet<PeptideRankId>();
        foreach (var spec in ChosenLibrarySpecs)
        {
            if (rankId != null && !spec.PeptideRankIds.Contains(rankId))
                rankId = null;
            rankIds.UnionWith(spec.PeptideRankIds);
        }
        var items = new List<PeptideRankId> { PeptideRankId.PEPTIDE_RANK_NONE };
        items.AddRange(rankIds.OrderBy(id => id.Label, StringComparer.CurrentCulture));
        _updatingRanks = true;
        try
        {
            _rank.ItemsSource = items;
            _rank.SelectedIndex = rankId != null ? items.IndexOf(rankId) : 0;
        }
        finally
        {
            _updatingRanks = false;
        }
        RankChanged();
    }

    /// <summary>
    /// As PeptideSettingsUI.comboRank_SelectedIndexChanged: peptides per protein can be limited only when
    /// they are ranked, by a rank every checked library has.
    /// </summary>
    private void RankChanged()
    {
        if (_updatingRanks)
            return;
        var rankId = SelectedRankId;
        if (rankId == null)
        {
            _limitPeptides.IsEnabled = false;
            _limitPeptides.IsChecked = false;
            LimitPeptidesChanged();
            return;
        }
        var unsupported = _libraries.CheckedTexts.Where(name =>
            ChosenLibrarySpecs.FirstOrDefault(spec => Equals(spec.Name, name)) is { } spec &&
            !spec.PeptideRankIds.Contains(rankId)).ToList();
        if (unsupported.Count > 0)
        {
            string message = string.Format(CultureInfo.CurrentCulture,
                "Not all libraries chosen support the '{0}' ranking for peptides.", rankId) + Environment.NewLine +
                "Do you want to uncheck the ones that do not?";
            MessageDialog.ShowAsync(this, message, MainWindow.AppName, MessageButtons.OkCancel).ContinueWith(task =>
            {
                if (task.Result == MessageResult.Ok)
                {
                    _updatingRanks = true;
                    try
                    {
                        _libraries.SetCheckedTexts(_libraries.CheckedTexts.Except(unsupported).ToList());
                    }
                    finally
                    {
                        _updatingRanks = false;
                    }
                    _pickPanel.IsVisible = _libraries.CheckedTexts.Count > 0;
                    EnableLimitPeptides();
                }
                else
                {
                    _rank.SelectedIndex = -1;
                }
            }, TaskScheduler.FromCurrentSynchronizationContext());
            return;
        }
        EnableLimitPeptides();
    }

    private void EnableLimitPeptides()
    {
        _limitPeptides.IsEnabled = true;
        if (!string.IsNullOrEmpty(_lastPeptideCount))
            _limitPeptides.IsChecked = true;
        LimitPeptidesChanged();
    }

    /// <summary>As PeptideSettingsUI.cbLimitPeptides_CheckedChanged: the count is remembered while unchecked.</summary>
    private void LimitPeptidesChanged()
    {
        if (_limitPeptides.IsChecked == true)
        {
            if (!string.IsNullOrEmpty(_lastPeptideCount) && string.IsNullOrEmpty(_peptideCount.Text))
                _peptideCount.Text = _lastPeptideCount;
            _peptideCount.IsEnabled = _peptidesLabel.IsEnabled = true;
        }
        else
        {
            if (!string.IsNullOrEmpty(_peptideCount.Text))
                _lastPeptideCount = _peptideCount.Text;
            _peptideCount.IsEnabled = _peptidesLabel.IsEnabled = false;
            _peptideCount.Text = string.Empty;
        }
    }

    /// <summary>
    /// Edits the spectral libraries of the settings in an <see cref="EditListDlg{TList,TItem}"/>, as
    /// PeptideSettingsUI.EditLibraryList, keeping checked the libraries still in the list.
    /// </summary>
    private void EditLibraryList()
    {
        var list = Settings.Default.SpectralLibraryList;
        var dlg = new EditListDlg<SettingsListBase<LibrarySpec>, LibrarySpec>(list)
        {
            ItemEditor = (owner, spec, existing) =>
                new EditLibraryDlg(spec, existing) { FileDialogs = FileDialogs }.ShowDialog<LibrarySpec?>(owner),
            CopyItemFunc = list.CopyItem,
        };
        dlg.ShowDialog<IReadOnlyList<LibrarySpec>?>(this).ContinueWith(task =>
        {
            var listNew = task.Result;
            if (listNew == null)
                return;
            var chosenNames = _libraries.CheckedTexts.Where(name => listNew.Any(spec => Equals(spec.Name, name))).ToList();
            Settings.Default.SpectralLibraryList = (SpectralLibraryList)list.ChangeItemsWith(items =>
            {
                items.Clear();
                items.AddRange(listNew);
            });
            _updatingRanks = true;
            try
            {
                _libraries.SetItems(listNew.Select(spec => spec.Name).ToList(), new HashSet<string>(chosenNames), _libraries.SelectedText);
            }
            finally
            {
                _updatingRanks = false;
            }
            LibrariesChanged();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// As PeptideSettingsUI.ShowBuildLibraryDlg: a library built from search results, or one the user has already, joins
    /// the settings list, checked.
    /// </summary>
    private async Task ShowBuildLibraryDlg()
    {
        // Libraries built for full-scan filtering can have important retention time information, and the redundant
        // libraries are more likely to be desirable for showing spectra
        var dlg = new BuildLibraryDlg(MainWindow!, _document)
        {
            FileDialogs = FileDialogs,
            KeepRedundant = _document.Settings.TransitionSettings.FullScan.IsEnabled,
        };
        if (!await dlg.ShowDialog<bool>(this))
            return;
        LibrarySpec? librarySpec;
        if (dlg.AddLibraryFile != null)
        {
            var spec = LibrarySpec.CreateFromPath(Path.GetFileNameWithoutExtension(dlg.AddLibraryFile), dlg.AddLibraryFile);
            librarySpec = await new EditLibraryDlg(spec, Settings.Default.SpectralLibraryList) { FileDialogs = FileDialogs }.ShowDialog<LibrarySpec?>(this);
        }
        else
        {
            librarySpec = await BuildLibrary(dlg.Builder!) ? dlg.Builder!.LibrarySpec : null;
        }
        if (librarySpec == null)
            return;
        var chosenNames = _libraries.CheckedTexts.Append(librarySpec.Name).ToHashSet();
        Settings.Default.SpectralLibraryList = Settings.Default.SpectralLibraryList.ChangeAdd(librarySpec);
        _libraries.SetItems(Settings.Default.SpectralLibraryList.Select(spec => spec.Name).Union(chosenNames).ToList(), chosenNames, librarySpec.Name);
        LibrariesChanged();
    }

    /// <summary>
    /// As PeptideSettingsUI.CompleteLibraryBuild: calibrates the library's retention times to the standard, and offers a
    /// predictor which uses them. The library is of use without them, so giving up on them is not an error.
    /// </summary>
    private async Task AddIrts(LibraryManager libraryManager, LibrarySpec librarySpec, IrtStandard standard)
    {
        Library? library = null;
        try
        {
            var broker = new ProgressWaitBroker(monitor =>
            {
                library = libraryManager.TryGetLibrary(librarySpec) ??
                          libraryManager.LoadLibrary(librarySpec, () => new DefaultFileLoadMonitor(monitor));
                foreach (var stream in library?.ReadStreams ?? Array.Empty<IPooledStream>())
                    stream.CloseStream();
            });
            if (!await LongWaitDlg.PerformWork(this, "Loading library", "Loading library", broker.PerformWork))
                return;
        }
        catch (Exception x)
        {
            await MessageDlg.Show(this, x.Message);
            return;
        }
        if (library == null || await LibraryIrts.AddIrts(this, library, librarySpec, standard) == null)
            return;
        if (await new AddRetentionTimePredictorDlg(librarySpec.Name, librarySpec.FilePath).ShowDialog<RetentionTimeRegression?>(this) is not { } predictor)
            return;
        Settings.Default.RTScoreCalculatorList = Settings.Default.RTScoreCalculatorList.ChangeAdd((RCalcIrt)predictor.Calculator);
        Settings.Default.RetentionTimeList = Settings.Default.RetentionTimeList.ChangeAdd(predictor);
        LoadRetentionTimes(predictor.Name);
    }

    /// <summary>As PeptideSettingsUI.BuildLibrary. Returns false when canceled or, after saying why, when it failed.</summary>
    private async Task<bool> BuildLibrary(ILibraryBuilder builder)
    {
        var container = DocumentContainer!;
        var libraryManager = container.LibraryManager;
        while (true)
        {
            var buildState = new LibraryManager.BuildState(builder.LibrarySpec, libraryManager.BuildLibraryBackground);
            var broker = new ProgressWaitBroker(monitor => libraryManager.BuildLibraryBackground(container, builder, monitor, buildState));
            Exception? error;
            try
            {
                if (!await LongWaitDlg.PerformWork(this, MainWindow.AppName, string.Empty, broker.PerformWork, 500))
                    return false;
                error = broker.Status.IsError ? broker.Status.ErrorException : null;
            }
            catch (Exception x)
            {
                error = x;
            }
            if (error == null)
            {
                if (!string.IsNullOrEmpty(buildState.ExtraMessage))
                    await MessageDlg.Show(this, buildState.ExtraMessage);
                if (buildState.IrtStandard is { IsEmpty: false })
                    await AddIrts(libraryManager, buildState.LibrarySpec, buildState.IrtStandard);
                return true;
            }
            if (builder is not BiblioSpecLiteBuilder biblioSpecBuilder ||
                !BiblioSpecLiteBuilder.IsLibraryMissingExternalSpectraError(error, out var spectrumFiles, out var directories, out var resultsFile))
            {
                await MessageDlg.Show(this, error.Message);
                return false;
            }
            string message = string.Format(CultureInfo.CurrentCulture, spectrumFiles.Count > 1
                    ? pwiz.Skyline.Properties.Resources.VendorIssueHelper_ShowLibraryMissingExternalSpectrumFilesError
                    : pwiz.Skyline.Properties.Resources.VendorIssueHelper_ShowLibraryMissingExternalSpectrumFileError,
                resultsFile, TextUtil.LineSeparate(spectrumFiles), TextUtil.LineSeparate(directories), BiblioSpecLiteBuilder.BiblioSpecSupportedFileExtensions);
            var answer = await MultiButtonMsgDlg.ShowYesNoCancel(this, TextUtil.LineSeparate(message,
                "Click 'Embedded' to use embedded spectra.", "Click 'Retry' to try building again after placing the original spectrum files in one of the directories listed above."),
                "Embedded", "Retry");
            if (answer == MessageResult.Cancel)
                return false;
            biblioSpecBuilder.PreferEmbeddedSpectra = answer == MessageResult.Yes;
        }
    }

    /// <summary>
    /// As PeptideSettingsUI.GetPeptideLibraries: the libraries as chosen, or null after saying what is wrong.
    /// The document's loaded libraries are kept when the same libraries are chosen; otherwise the library
    /// manager loads them.
    /// </summary>
    private PeptideLibraries? GetPeptideLibraries()
    {
        var current = _peptideSettings.Libraries;
        var librarySpecs = ChosenLibrarySpecs;
        if (librarySpecs.Count == 0)
            return new PeptideLibraries(PeptidePick.library, null, null, false, librarySpecs, new Library[0]);
        int? peptideCount = null;
        if (_limitPeptides.IsChecked == true)
        {
            if (!TryGetInteger(TABS.Library, _peptideCount, "Peptides", PeptideLibraries.MIN_PEPTIDE_COUNT, PeptideLibraries.MAX_PEPTIDE_COUNT, out int count))
                return null;
            peptideCount = count;
        }
        var pick = (PeptidePick)Math.Max(0, _pick.SelectedIndex);
        IList<Library> librariesLoaded = new Library[librarySpecs.Count];
        bool documentLibrary;
        if (ArrayUtil.EqualsDeep(librarySpecs, current.LibrarySpecs))
        {
            librarySpecs = current.LibrarySpecs;
            librariesLoaded = current.Libraries;
            documentLibrary = current.HasDocumentLibrary;
        }
        else
        {
            documentLibrary = librarySpecs.Any(spec => spec.IsDocumentLibrary);
        }
        return new PeptideLibraries(pick, SelectedRankId, peptideCount, documentLibrary, librarySpecs, librariesLoaded);
    }

    /// <summary>The tab that is showing.</summary>
    public TABS SelectedTab
    {
        get => (TABS)Math.Max(0, _tabs.SelectedIndex);
        set => _tabs.SelectedIndex = (int)value;
    }

    private void LoadModifications(PeptideModifications modifications)
    {
        LoadModList(_staticMods, Settings.Default.StaticModList, modifications.StaticModifications);
        _maxVariableMods.ItemsSource = Enumerable.Range(PeptideModifications.MIN_MAX_VARIABLE_MODS,
            PeptideModifications.MAX_MAX_VARIABLE_MODS - PeptideModifications.MIN_MAX_VARIABLE_MODS + 1).ToList();
        _maxVariableMods.SelectedItem = modifications.MaxVariableMods;
        _maxNeutralLosses.ItemsSource = Enumerable.Range(PeptideModifications.MIN_MAX_NEUTRAL_LOSSES,
            PeptideModifications.MAX_MAX_NEUTRAL_LOSSES - PeptideModifications.MIN_MAX_NEUTRAL_LOSSES + 1).ToList();
        _maxNeutralLosses.SelectedItem = modifications.MaxNeutralLosses;

        LoadLabelTypes(0, modifications.InternalStandardTypes.Select(type => type.Name).ToList());
    }

    /// <summary>
    /// Shows the label types, with their editing item, and the internal standard types to choose among: one for a single
    /// heavy label type, or several when there are more.
    /// </summary>
    private void LoadLabelTypes(int selectedIndex, IList<string> standardTypes)
    {
        _labelTypeIndex = selectedIndex;
        var names = _typedHeavyMods.Select(typedMods => typedMods.LabelType.Name).ToList();
        _labelType.ItemsSource = names.Append(EDIT_LIST).ToList();
        _labelType.SelectedIndex = selectedIndex;
        LoadModList(_heavyMods, Settings.Default.HeavyModList, _typedHeavyMods[selectedIndex].Modifications);

        names.Insert(0, IsotopeLabelType.LIGHT_NAME);
        standardTypes = standardTypes.Intersect(names).ToList();
        bool several = _typedHeavyMods.Count > 1;
        _standardType.IsVisible = !several;
        _standardTypes.IsVisible = several;
        _standardTypes.SetItems(names, standardTypes.ToHashSet());
        _standardType.ItemsSource = names.Prepend(IsotopeLabelType.NONE_NAME).ToList();
        _standardType.SelectedItem = standardTypes.FirstOrDefault() ?? IsotopeLabelType.NONE_NAME;
    }

    /// <summary>
    /// As PeptideSettingsUI.LabelTypeComboDriver.EditList: a label type that keeps its name keeps its modifications.
    /// </summary>
    private async Task EditLabelTypes()
    {
        StoreHeavyMods();
        var labelTypes = await new EditLabelTypeListDlg(_typedHeavyMods.Select(typedMods => typedMods.LabelType))
            .ShowDialog<List<IsotopeLabelType>?>(this);
        if (labelTypes == null)
            return;
        var standardTypes = ChosenStandardTypeNames;
        string selected = _typedHeavyMods[_labelTypeIndex].LabelType.Name;
        var typedModsByName = _typedHeavyMods.ToDictionary(typedMods => typedMods.LabelType.Name.ToLowerInvariant());
        _typedHeavyMods.Clear();
        foreach (var labelType in labelTypes)
        {
            if (!typedModsByName.TryGetValue(labelType.Name.ToLowerInvariant(), out var typedMods))
                typedMods = new TypedModifications(labelType, Array.Empty<StaticMod>());
            else if (!Equals(labelType, typedMods.LabelType))
                typedMods = new TypedModifications(labelType, typedMods.Modifications);
            _typedHeavyMods.Add(typedMods);
        }
        _loading = true;
        LoadLabelTypes(Math.Max(0, _typedHeavyMods.FindIndex(typedMods => Equals(typedMods.LabelType.Name, selected))), standardTypes);
        _loading = false;
    }

    private IList<string> ChosenStandardTypeNames
    {
        get
        {
            if (_typedHeavyMods.Count > 1)
                return _standardTypes.CheckedTexts.ToList();
            return _standardType.SelectedItem is string name && name != IsotopeLabelType.NONE_NAME ? new[] { name } : Array.Empty<string>();
        }
    }

    /// <summary>
    /// Shows the names of the modifications of a list of the settings and of <paramref name="chosen"/>,
    /// with the chosen ones checked.
    /// </summary>
    private static void LoadModList(CheckedListBox listBox, IEnumerable<StaticMod> settingsList, IEnumerable<StaticMod> chosen)
    {
        var chosenNames = chosen.Select(mod => mod.Name).ToList();
        listBox.SetItems(settingsList.Select(mod => mod.Name).Union(chosenNames).ToList(),
            new HashSet<string>(chosenNames), listBox.SelectedText);
    }

    /// <summary>
    /// The checked modifications of a list: each as the list of the settings has it, or else as
    /// <paramref name="current"/> has it.
    /// </summary>
    private static StaticMod[] ChosenMods(CheckedListBox listBox, SettingsList<StaticMod> settingsList, IEnumerable<StaticMod> current)
    {
        var currentMods = current.ToList();
        var chosen = new List<StaticMod>();
        foreach (var name in listBox.CheckedTexts)
        {
            if (settingsList.TryGetValue(name, out var mod))
            {
                chosen.Add(mod);
                continue;
            }
            var modCurrent = currentMods.FirstOrDefault(m => Equals(m.Name, name));
            if (modCurrent != null)
                chosen.Add(modCurrent);
        }
        return chosen.ToArray();
    }

    /// <summary>The checked isotope modifications become those of the label type that was showing.</summary>
    private void StoreHeavyMods()
    {
        var typedMods = _typedHeavyMods[_labelTypeIndex];
        var chosen = ChosenMods(_heavyMods, Settings.Default.HeavyModList, typedMods.Modifications);
        if (!chosen.SequenceEqual(typedMods.Modifications))
            _typedHeavyMods[_labelTypeIndex] = new TypedModifications(typedMods.LabelType, chosen);
    }

    private void LabelTypeChanged()
    {
        if (_loading || _labelType.SelectedIndex < 0 || _labelType.SelectedIndex == _labelTypeIndex)
            return;
        if (_labelType.SelectedIndex >= _typedHeavyMods.Count)
        {
            _labelType.SelectedIndex = _labelTypeIndex;
            // After the drop-down has closed
            Dispatcher.UIThread.Post(() => _ = EditLabelTypes());
            return;
        }
        StoreHeavyMods();
        _labelTypeIndex = _labelType.SelectedIndex;
        LoadModList(_heavyMods, Settings.Default.HeavyModList, _typedHeavyMods[_labelTypeIndex].Modifications);
    }

    private Control CreateModificationsTab()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        var editStaticMods = new Button { Name = "btnEditStaticMods", Content = "Edit List...", HorizontalAlignment = HorizontalAlignment.Left };
        editStaticMods.Click += (_, _) => EditModList(false);
        var editHeavyMods = new Button { Name = "btnEditHeavyMods", Content = "Edit List...", HorizontalAlignment = HorizontalAlignment.Left };
        editHeavyMods.Click += (_, _) => EditModList(true);

        panel.Children.Add(new TextBlock { Text = "Structural modifications:", Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(_staticMods);
        panel.Children.Add(editStaticMods);
        AddField(panel, "Max variable mods:", _maxVariableMods);
        AddField(panel, "Max losses:", _maxNeutralLosses);
        AddField(panel, "Isotope label type:", _labelType);
        panel.Children.Add(new TextBlock { Text = "Isotope modifications:", Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(_heavyMods);
        panel.Children.Add(editHeavyMods);
        AddField(panel, "Internal standard type:", _standardType);
        panel.Children.Add(_standardTypes);
        return panel;
    }

    private static void AddField(Panel panel, string label, Control control)
    {
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 0) });
        control.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(control);
    }

    /// <summary>
    /// Edits the structural or the isotope modifications of the settings in an
    /// <see cref="EditListDlg{TList,TItem}"/>, as SettingsListBoxDriver.EditList, keeping checked the
    /// modifications still in the list.
    /// </summary>
    private void EditModList(bool heavy)
    {
        SettingsList<StaticMod> list = heavy ? Settings.Default.HeavyModList : Settings.Default.StaticModList;
        var dlg = new EditListDlg<SettingsListBase<StaticMod>, StaticMod>(list)
        {
            ItemEditor = (owner, mod, existing) => new EditStaticModDlg(mod, existing, heavy).ShowDialog<StaticMod?>(owner),
            CopyItemFunc = list.CopyItem,
        };
        dlg.ShowDialog<IReadOnlyList<StaticMod>?>(this).ContinueWith(task =>
        {
            var listNew = task.Result;
            if (listNew == null)
                return;
            var listChanged = list.ChangeItemsWith(items =>
            {
                items.Clear();
                items.AddRange(listNew);
            });
            var listBox = heavy ? _heavyMods : _staticMods;
            var chosenNames = listBox.CheckedTexts.Where(name => listNew.Any(mod => Equals(mod.Name, name))).ToList();
            if (heavy)
                Settings.Default.HeavyModList = (HeavyModList)listChanged;
            else
                Settings.Default.StaticModList = (StaticModList)listChanged;
            listBox.SetItems(listNew.Select(mod => mod.Name).ToList(), new HashSet<string>(chosenNames), listBox.SelectedText);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// As PeptideSettingsUI.ValidateNewSettings for the Modifications tab: the modifications as chosen.
    /// </summary>
    public PeptideModifications GetModifications()
    {
        var current = _peptideSettings.Modifications;
        StoreHeavyMods();
        var staticMods = ChosenMods(_staticMods, Settings.Default.StaticModList, current.StaticModifications);
        int maxVariableMods = _maxVariableMods.SelectedItem as int? ?? current.MaxVariableMods;
        int maxNeutralLosses = _maxNeutralLosses.SelectedItem as int? ?? current.MaxNeutralLosses;

        var modifications = new PeptideModifications(staticMods, maxVariableMods, maxNeutralLosses,
            _typedHeavyMods, ChosenStandardTypes());
        // Should not be possible to change explicit modifications in the background,
        // so this should be safe.  CONSIDER: Document structure because of a library load?
        modifications = modifications.DeclareExplicitMods(_document, Settings.Default.StaticModList, Settings.Default.HeavyModList);
        return Equals(modifications, current) ? current : modifications;
    }

    private IList<IsotopeLabelType> ChosenStandardTypes()
    {
        var names = ChosenStandardTypeNames;
        var chosen = _typedHeavyMods.Select(typedMods => typedMods.LabelType).Prepend(IsotopeLabelType.light)
            .Where(labelType => names.Contains(labelType.Name)).ToList();
        var current = _peptideSettings.Modifications.InternalStandardTypes;
        return chosen.SequenceEqual(current) ? current : chosen;
    }

    private Control CreateQuantificationTab()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        void AddField(string label, Control control, string? unit = null)
        {
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 0) });
            if (unit == null)
            {
                control.HorizontalAlignment = HorizontalAlignment.Left;
                panel.Children.Add(control);
                return;
            }
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            row.Children.Add(control);
            row.Children.Add(new TextBlock { Text = unit, VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(row);
        }
        AddField("Regression fit:", _regressionFit);
        AddField("Normalization method:", _normalizationMethod);
        panel.Children.Add(_simpleRatios);
        AddField("Regression weighting:", _regressionWeighting);
        AddField("MS level", _msLevel);
        AddField("Units", _units);

        var figuresOfMerit = new StackPanel { Spacing = 3, Margin = new Thickness(8, 0, 0, 0) };
        panel.Children.Add(new TextBlock { Text = "Figures of merit", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 0) });
        var merit = panel;
        panel = figuresOfMerit;
        AddField("Calculate LOD by:", _lodMethod);
        AddField("Max LOQ CV:", _maxLoqCv, "%");
        AddField("Max LOQ bias:", _maxLoqBias, "%");
        panel = merit;
        panel.Children.Add(figuresOfMerit);
        AddField("Qualitative ion ratio threshold:", _ionRatioThreshold, "%");
        return panel;
    }

    /// <summary>
    /// As PeptideSettingsUI.UpdateComboNormalizationMethod: the methods the document can use or could use with
    /// the isotope modifications now checked, and the one it uses, by their names, as "Ratio to Global Standards".
    /// </summary>
    private List<NormalizationMethod> NormalizationMethods(NormalizationMethod? current)
    {
        var methods = NormalizationMethod.ListNormalizationMethods(_document)
            .Concat(RatioLabelTypes().Select(NormalizationMethod.GetNormalizationMethod)).Distinct().ToList();
        current ??= NormalizationMethod.NONE;
        if (!methods.Contains(current))
            methods.Add(current);
        return methods;
    }

    private void UpdateNormalizationMethods()
    {
        var current = QuantNormalizationMethod;
        _normalizationMethod.ItemsSource = NormalizationMethods(current);
        _normalizationMethod.SelectedItem = current;
    }

    // The label types a ratio can be to, with the modifications now checked: as
    // PeptideModifications.RatioInternalStandardTypes, every heavy type when none is an internal standard
    private IEnumerable<IsotopeLabelType> RatioLabelTypes()
    {
        StoreHeavyMods();
        if (_typedHeavyMods.All(typedMods => typedMods.Modifications.Count == 0))
            return Array.Empty<IsotopeLabelType>();
        var standardTypes = ChosenStandardTypes();
        return standardTypes.Count > 0 ? standardTypes : _typedHeavyMods.Select(typedMods => typedMods.LabelType);
    }

    public NormalizationMethod QuantNormalizationMethod
    {
        get => _normalizationMethod.SelectedItem as NormalizationMethod ?? NormalizationMethod.NONE;
        set => _normalizationMethod.SelectedItem = value;
    }

    public RegressionFit? QuantRegressionFit => _regressionFit.SelectedItem as RegressionFit;

    /// <summary>
    /// As comboRegressionFit_SelectedIndexChanged: the LOD choices follow the fit, and choosing Bilinear
    /// chooses the LOD calculation and max LOQ CV it is meant to be used with.
    /// </summary>
    private void RegressionFitChanged()
    {
        if (_loading)
            return;
        UpdateLodOptions(_lodMethod.SelectedItem as LodCalculation);
        if (Equals(_regressionFit.SelectedItem, RegressionFit.BILINEAR) && !Equals(_quantification.RegressionFit, RegressionFit.BILINEAR))
        {
            if (LodCalculation.NONE.Equals(_lodMethod.SelectedItem))
                _lodMethod.SelectedItem = LodCalculation.TURNING_POINT_STDERR;
            if (string.IsNullOrWhiteSpace(_maxLoqCv.Text))
                _maxLoqCv.Text = 20.ToString(CultureInfo.CurrentCulture);
        }
    }

    private void UpdateLodOptions(LodCalculation? current)
    {
        var options = LodCalculation.ForRegressionFit(_regressionFit.SelectedItem as RegressionFit).ToList();
        _lodMethod.ItemsSource = options;
        _lodMethod.SelectedItem = current != null && options.Contains(current) ? current : LodCalculation.NONE;
    }

    /// <summary>
    /// As PeptideSettingsUI.ValidateNewSettings for the Quantification tab: the settings as chosen, or null
    /// after saying what is wrong.
    /// </summary>
    public QuantificationSettings? GetQuantificationSettings()
    {
        var quantification = QuantificationSettings.DEFAULT
            .ChangeNormalizationMethod(QuantNormalizationMethod)
            .ChangeRegressionWeighting(_regressionWeighting.SelectedItem as RegressionWeighting)
            .ChangeRegressionFit(_regressionFit.SelectedItem as RegressionFit)
            .ChangeMsLevel(QUANT_MS_LEVELS[Math.Max(0, _msLevel.SelectedIndex)])
            .ChangeUnits(_units.Text)
            .ChangeLodCalculation(_lodMethod.SelectedItem as LodCalculation);
        if (Equals(quantification.LodCalculation, LodCalculation.TURNING_POINT) &&
            !Equals(quantification.RegressionFit, RegressionFit.BILINEAR))
        {
            ShowError(TABS.Quantification, "In order to use the \"Bilinear turning point\" method of LOD calculation, \"Regression fit\" must be set to \"Bilinear\".", _lodMethod);
            return null;
        }
        if (!TryGetValue(_maxLoqBias, "Max LOQ bias", out var maxLoqBias))
            return null;
        if (maxLoqBias.HasValue)
            quantification = quantification.ChangeMaxLoqBias(maxLoqBias);
        if (!TryGetValue(_maxLoqCv, "Max LOQ CV", out var maxLoqCv))
            return null;
        if (maxLoqCv.HasValue)
            quantification = quantification.ChangeMaxLoqCv(maxLoqCv);
        if (!TryGetValue(_ionRatioThreshold, "Qualitative ion ratio threshold", out var ionRatioThreshold))
            return null;
        if (ionRatioThreshold.HasValue)
            quantification = quantification.ChangeQualitativeIonRatioThreshold(ionRatioThreshold);
        return quantification.ChangeSimpleRatios(_simpleRatios.IsChecked == true);
    }

    /// <summary>As MessageBoxHelper.ValidateDecimalTextBox with a minimum of 0, for a box that may be left empty.</summary>
    private bool TryGetValue(TextBox textBox, string name, out double? value, TABS tab = TABS.Quantification)
    {
        value = null;
        var text = textBox.Text?.Trim() ?? string.Empty;
        if (text.Length == 0)
            return true;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var number))
        {
            ShowError(tab, string.Format(CultureInfo.CurrentCulture, "{0} must contain a decimal value.", name), textBox);
            return false;
        }
        if (number < 0)
        {
            ShowError(tab, string.Format(CultureInfo.CurrentCulture, "{0} must be greater than or equal to {1}.", name, 0), textBox);
            return false;
        }
        value = number;
        return true;
    }

    /// <summary>
    /// As PeptideSettingsUI.ValidateNewSettings: the peptide settings of the document with the settings of
    /// the tabs as chosen, or null after saying what is wrong.
    /// </summary>
    public PeptideSettings? GetPeptideSettings()
    {
        if (!TryGetDigestion(out var enzyme, out var digest, out var backgroundProteome, out var uniqueness))
            return null;
        var prediction = GetPrediction();
        if (prediction == null)
            return null;
        var imputation = GetImputation();
        if (imputation == null)
            return null;
        var filter = GetPeptideFilter(uniqueness);
        if (filter == null)
            return null;
        var libraries = GetPeptideLibraries();
        if (libraries == null)
            return null;
        var quantification = GetQuantificationSettings();
        if (quantification == null)
            return null;
        var peptideSettings = _peptideSettings;
        if (!ReferenceEquals(enzyme, peptideSettings.Enzyme))
            peptideSettings = peptideSettings.ChangeEnzyme(enzyme);
        if (!ReferenceEquals(digest, peptideSettings.DigestSettings))
            peptideSettings = peptideSettings.ChangeDigestSettings(digest);
        if (!ReferenceEquals(backgroundProteome, peptideSettings.BackgroundProteome))
            peptideSettings = peptideSettings.ChangeBackgroundProteome(backgroundProteome);
        if (!ReferenceEquals(prediction, peptideSettings.Prediction))
            peptideSettings = peptideSettings.ChangePrediction(prediction);
        if (!Equals(filter, peptideSettings.Filter))
            peptideSettings = peptideSettings.ChangeFilter(filter);
        if (!Equals(libraries, peptideSettings.Libraries))
            peptideSettings = peptideSettings.ChangeLibraries(libraries);
        var modifications = GetModifications();
        if (!ReferenceEquals(modifications, peptideSettings.Modifications))
            peptideSettings = peptideSettings.ChangeModifications(modifications);
        if (!Equals(quantification, peptideSettings.Quantification))
            peptideSettings = peptideSettings.ChangeAbsoluteQuantification(quantification);
        if (!Equals(imputation, peptideSettings.Imputation))
            peptideSettings = peptideSettings.ChangeImputation(imputation);
        return peptideSettings;
    }

    /// <summary>The document with the peptide settings as chosen, as PeptideSettingsUI.OkDialog changes it.</summary>
    public static SrmDocument ChangeDocument(SrmDocument document, PeptideSettings peptideSettings)
    {
        if (Equals(document.Settings.PeptideSettings, peptideSettings))
            return document;
        return document.ChangeSettings(document.Settings.ChangePeptideSettings(peptideSettings));
    }

    private void OkDialog()
    {
        var peptideSettings = GetPeptideSettings();
        if (peptideSettings != null)
            Close(peptideSettings);
    }

    /// <summary>
    /// The library to show in the Spectral Library Explorer once this closes, or null not to show it: the one selected
    /// in the list, else the first checked, else empty.
    /// </summary>
    public string? ExploreLibraryName { get; private set; }

    /// <summary>
    /// Explore..., as PeptideSettingsUI.ShowViewLibraryDlg: offers to save the settings if they have changed, then
    /// closes to show the Spectral Library Explorer.
    /// </summary>
    private async Task ShowViewLibraryDlg()
    {
        _showErrors = false;
        PeptideSettings? settings;
        try
        {
            settings = GetPeptideSettings();
        }
        finally
        {
            _showErrors = true;
        }
        PeptideSettings? changedSettings = null;
        if (!Equals(settings, _peptideSettings))
        {
            switch (await MultiButtonMsgDlg.ShowYesNoCancel(this, "Peptide settings have been changed. Save changes?"))
            {
                case MessageResult.Yes:
                    // Says what is wrong with settings that are not valid
                    changedSettings = settings ?? GetPeptideSettings();
                    if (changedSettings == null)
                        return;
                    break;
                case MessageResult.No:
                    break;
                default:
                    return;
            }
        }
        ExploreLibraryName = _libraries.SelectedText ?? _libraries.CheckedTexts.FirstOrDefault() ?? string.Empty;
        Close(changedSettings);
    }

    private void ShowError(TABS tab, string message, Control control)
    {
        if (!_showErrors)
            return;
        SelectedTab = tab;
        control.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }
}
