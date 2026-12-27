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

using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Pwiz.Graph;
using pwiz.Common.Graph;
using pwiz.ProteowizardWrapper;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;
using PeakType = pwiz.Skyline.Model.Results.MsDataFileScanHelper.PeakType;
using FontWeight = Avalonia.Media.FontWeight;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// The spectrum a point of a chromatogram was extracted from, as Skyline's Full Scan window: its peaks, summed across
/// ion mobility, and, for a scan measured at many ion mobilities, a heat map of m/z and ion mobility with the
/// intensity along ion mobility of each transition beside it.
/// </summary>
internal sealed class GraphFullScan : DockPanel, ILiveReport, IGraphHost, IDisposable
{
    // The same room beside the panes of a column, so that their m/z axes line up, and around those of a row
    private const float LEFT_AXIS_WIDTH = 72;
    private const float RIGHT_MARGIN = 12;
    private const float TOP_MARGIN = 8;
    private const float BOTTOM_AXIS_HEIGHT = 46;
    private const float LABEL_FONT_SIZE = 12;
    private const double HEADROOM = 1.1;
    private const int LOADING_MESSAGE_MILLIS = 200;
    private const double BAND_LINE_WIDTH = 1.5;
    private static readonly System.Drawing.Color BAND_COLOR = System.Drawing.Color.DarkViolet;

    private readonly MsDataFileScanHelper _scanHelper;
    private readonly FullScanSpectra _spectra;
    private SrmDocument? _document;
    private TransitionDocNode? _selectedTransition;
    private object? _annotationKey;
    private readonly ComboBox _scanType = new() { MinWidth = 90, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    private readonly ComboBox _peakType = new() { MinWidth = 130, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    private readonly TextBlock _peakTypeLabel = NewLabel("Peak Type:");
    private readonly Button _previous;
    private readonly Button _next;
    private readonly ToggleButton _zoom;
    private readonly ToggleButton _showSpectrum;
    private readonly ToggleButton _filter;
    private readonly ToggleButton _showMobilogram;
    private readonly ToggleButton _showHeatMap;
    private readonly ToggleButton _showProperties;
    private readonly SpectrumPropertySheet _propertySheet = new();
    private readonly TextBlock _title = new()
    {
        FontWeight = FontWeight.Bold, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, Margin = new Thickness(0, 4)
    };
    private readonly Pane _spectrumPane;
    private readonly Pane _heatMapPane;
    private readonly Pane _mobilogramPane;
    private readonly Grid _panes = new();
    private readonly WrapPanel _legend = new() { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) };
    private readonly DispatcherTimer _loadingTimer = new() { Interval = TimeSpan.FromMilliseconds(LOADING_MESSAGE_MILLIS) };
    private bool _updatingControls;
    private bool _disposed;
    private HeatMapData? _heatMapData;
    private double _maxMz;
    private double _maxIntensity;

    public GraphFullScan()
    {
        // Points of no intensity are needed to draw a profile spectrum
        _scanHelper = new MsDataFileScanHelper(
            spectra => Dispatcher.UIThread.Post(() => SetSpectra(spectra)),
            exception => Dispatcher.UIThread.Post(() => LoadFailed(exception)), false);
        _spectra = new FullScanSpectra(_scanHelper);
        _spectrumPane = new Pane(this, WriteSpectrum);
        _heatMapPane = new Pane(this, WriteHeatMap);
        _mobilogramPane = new Pane(this, _ => { });
        _spectrumPane.XRangeChanged += (_, e) =>
        {
            _heatMapPane.FollowZoom(e);
            MzRangeChanged?.Invoke();
        };
        _heatMapPane.XRangeChanged += (_, e) =>
        {
            _spectrumPane.FollowZoom(e);
            MzRangeChanged?.Invoke();
        };

        _previous = NewButton<Button>("\u25C0", "Previous scan", () => ChangeScan(-1));
        _next = NewButton<Button>("\u25B6", "Next scan", () => ChangeScan(1));
        _zoom = NewButton<ToggleButton>("Zoom", "Zoom to Selection", ZoomToSelection);
        _showSpectrum = NewButton<ToggleButton>("Spectrum", "Show Summed Spectrum", ShowSpectrumClicked);
        _filter = NewButton<ToggleButton>("Filter", "Filter Ion Mobility", FilterIonMobility);
        _showMobilogram = NewButton<ToggleButton>("Mobilogram", "Show Mobilogram", ShowMobilogramClicked);
        _showHeatMap = NewButton<ToggleButton>("Heatmap", "Show Ion Mobility Heatmap", ShowHeatMapClicked);
        _showProperties = NewButton<ToggleButton>("Properties", "Show Spectrum Properties", () =>
        {
            Settings.Default.FullScanPropertySheetVisible = _showProperties!.IsChecked == true;
            UpdateProperties();
        });
        _showProperties.IsChecked = Settings.Default.FullScanPropertySheetVisible;
        _zoom.IsChecked = Settings.Default.AutoZoomFullScanGraph;
        _showSpectrum.IsChecked = Settings.Default.SumScansFullScan;
        _filter.IsChecked = Settings.Default.FilterIonMobilityFullScan;
        _showMobilogram.IsChecked = Settings.Default.ShowMobilogramFullScan;
        _showHeatMap.IsChecked = Settings.Default.ShowHeatmapFullScan;
        _showSpectrum.IsVisible = _filter.IsVisible = _showMobilogram.IsVisible = _showHeatMap.IsVisible = false;

        _peakType.ItemsSource = _scanHelper.PeakTypeNames;
        SelectPeakType(CurrentPeakType);
        _scanType.SelectionChanged += (_, _) =>
        {
            if (_updatingControls || _scanType.SelectedItem is not string name)
                return;
            _scanHelper.Source = _scanHelper.SourceFromName(name);
            _scanHelper.TransitionIndex = Math.Max(0, ScanTransitions.ToList().FindIndex(transition => transition.Source == _scanHelper.Source));
            LoadScan(true);
        };
        _peakType.SelectionChanged += (_, _) =>
        {
            if (_updatingControls || _peakType.SelectedItem is not string name)
                return;
            Settings.Default.FullScanPeakType = _scanHelper.PeakTypeFromLocalizedName(name).ToString();
            LoadScan(false);
        };
        _loadingTimer.Tick += (_, _) =>
        {
            _loadingTimer.Stop();
            if (!IsComplete)
                _title.Text = "Loading...";
        };

        var toolbar = new WrapPanel { Margin = new Thickness(4, 2), ItemSpacing = 4 };
        toolbar.Children.AddRange(new Control[]
        {
            NewLabel("Scan type:"), _scanType, _previous, _next, _zoom, _showSpectrum, _showHeatMap, _showMobilogram, _filter,
            _peakTypeLabel, _peakType, _showProperties
        });
        SetDock(toolbar, Avalonia.Controls.Dock.Top);
        SetDock(_title, Avalonia.Controls.Dock.Top);
        SetDock(_legend, Avalonia.Controls.Dock.Bottom);
        SetDock(_propertySheet, Avalonia.Controls.Dock.Right);
        Children.AddRange(new Control[] { toolbar, _propertySheet, _title, _legend, _panes });
        _panes.Children.AddRange(new Control[] { _spectrumPane, _heatMapPane, _mobilogramPane });
        LayOutPanes();
        UpdateStepButtons();
    }

    private static TextBlock NewLabel(string text) => new() { Text = text, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };

    private static TButton NewButton<TButton>(string text, string toolTip, Action click) where TButton : Button, new()
    {
        var button = new TButton { Content = text, Padding = new Thickness(6, 3), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        ToolTip.SetTip(button, toolTip);
        AutomationProperties.SetName(button, toolTip);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>The spectrum, or the heat map when it is shown without the spectrum.</summary>
    public GraphView Graph => _spectrumPane.IsVisible ? _spectrumPane : _heatMapPane;

    /// <summary>False from the time a scan is asked for until it is shown, or could not be read.</summary>
    public bool IsComplete { get; private set; } = true;

    /// <summary>The file and time of the scan shown, or what is shown in its place.</summary>
    public string? Title => _title.Text;

    private IReadOnlyList<TransitionFullScanInfo> ScanTransitions => _scanHelper.ScanProvider.Transitions ?? Array.Empty<TransitionFullScanInfo>();

    private bool HasSpectra => _scanHelper.MsDataSpectra is { Length: > 0 };

    private PeakType CurrentPeakType => _scanHelper.ParsePeakTypeEnumName(Settings.Default.FullScanPeakType);

    private bool IsHeatMapShown => HasSpectra && _spectra.HasIonMobility && _showHeatMap.IsChecked == true;
    private bool IsSpectrumShown => !IsHeatMapShown || _showSpectrum.IsChecked == true;
    private bool IsMobilogramShown => IsHeatMapShown && _showMobilogram.IsChecked == true;

    /// <summary>
    /// The scan shown was clicked in a chromatogram, so it stays as the document and selection change, until the
    /// document no longer has the file it is from, when the file is let go of.
    /// </summary>
    public void Update(LiveReportState state)
    {
        if (_disposed)
            return;
        // Known before the first scan is shown, too
        bool documentChanged = !ReferenceEquals(_document, state.Document);
        _document = state.Document;
        _selectedTransition = GraphSelection.Create(state.Document, state.Selection.FirstOrDefault())?.SelectedTransition;
        var filePath = _scanHelper.ScanProvider.DataFilePath;
        if (filePath == null)
            return;
        var chromatograms = state.Document.Settings.MeasuredResults?.Chromatograms;
        if (chromatograms == null || !chromatograms.Any(set => set.MSDataFilePaths.Contains(filePath)))
        {
            ShowScan(null);
            return;
        }
        if (documentChanged)
            UpdateProperties();
        // Annotated peaks follow the document, the selection and the ions the user chose to see
        if (IsAnnotated && !Equals(_annotationKey, AnnotationKey))
            Draw();
    }

    private object? AnnotationKey => (_document, _selectedTransition?.Id, LibraryMatchView.GetIonSettingsKey(),
        string.Join(",", Menus.SpectrumIonMenu.ShownLosses ?? Array.Empty<string>()));

    // As GraphFullScan's Show Peak Annotations: the peaks of an MS/MS scan are labeled with the ions they match
    private bool CanAnnotate => HasSpectra && _scanHelper.Source == ChromSource.fragment;

    private bool IsAnnotated => CanAnnotate && Settings.Default.ShowFullScanAnnotations;

    public void ShowMessage(string message)
    {
        _title.Text = string.Empty;
        _legend.Children.Clear();
        _spectrumPane.ShowMessage(message);
        _heatMapPane.ShowMessage(message);
        _mobilogramPane.ShowMessage(string.Empty);
        _propertySheet.ShowProperties(null);
    }

    private void UpdateProperties()
    {
        _propertySheet.ShowProperties(HasSpectra && _showProperties.IsChecked == true ? _spectra.CreateProperties(_document) : null);
    }

    public void Dispose()
    {
        _disposed = true;
        _loadingTimer.Stop();
        _scanHelper.Dispose();
    }

    /// <summary>As GraphFullScan.ShowSpectrum: loads a scan and shows it, or, for null, shows that there is none.</summary>
    public void ShowScan(ChromatogramScan? scan)
    {
        if (scan == null)
        {
            _scanHelper.UpdateScanProvider(null, 0, 0, null);
            IsComplete = true;
            _heatMapData = null;
            UpdateButtons();
            LayOutPanes();
            ShowMessage("Spectrum unavailable");
            return;
        }
        // The scan's own parameters are read with it, as Skyline shows them among its properties
        scan.ScanProvider.CaptureOtherParams = true;
        _scanHelper.UpdateScanProvider(scan.ScanProvider, scan.TransitionIndex, scan.ScanIndex, scan.OptimizationStep);
        _updatingControls = true;
        _scanType.ItemsSource = new[] { ChromSource.ms1, ChromSource.fragment, ChromSource.sim }
            .Where(source => ScanTransitions.Any(transition => transition.Source == source)).Select(_scanHelper.NameFromSource).ToList();
        _scanType.SelectedItem = _scanHelper.NameFromSource(_scanHelper.Source);
        _updatingControls = false;
        LoadScan(true);
    }

    private void ChangeScan(int delta)
    {
        if (_scanHelper.ChangeScan(delta))
            LoadScan(false);
    }

    /// <summary>Raised when the user zooms along the m/z axis, for the graphs which share its range.</summary>
    public event Action? MzRangeChanged;

    /// <summary>Gives the m/z range another graph shows, which a scan is first shown with, or null for none to share.</summary>
    public Func<(double Min, double Max)?>? SharedMzRange { get; set; }

    /// <summary>Whether another graph shows a spectrum whose m/z range this one could share.</summary>
    public Func<bool>? CanSynchronizeMz { get; set; }

    /// <summary>The m/z range shown, or null when no scan is.</summary>
    public (double Min, double Max)? MzRange => ShownPanes.FirstOrDefault(pane => pane != _mobilogramPane && pane.HasPlot)?.VisibleXRange();

    public void SetMzRange((double Min, double Max) range)
    {
        _spectrumPane.ZoomTo(range.Min, range.Max, false);
        _heatMapPane.ZoomTo(range.Min, range.Max, false);
    }

    private void LoadScan(bool resetZoom)
    {
        if (resetZoom)
        {
            _spectrumPane.ForgetZoom();
            _heatMapPane.ForgetZoom();
            if (SharedMzRange?.Invoke() is { } range)
                SetMzRange(range);
        }
        int scanId = _scanHelper.GetScanIndex();
        if (scanId < 0)
        {
            IsComplete = true;
            ShowMessage("Spectrum unavailable");
            return;
        }
        IsComplete = false;
        _loadingTimer.Stop();
        _loadingTimer.Start();
        bool? centroided = CurrentPeakType == PeakType.chromDefault ? null : CurrentPeakType == PeakType.centroided;
        if (_scanHelper.Source == ChromSource.fragment)
            _scanHelper.ScanProvider.SetScanForBackgroundLoad(scanId, null, centroided);
        else
            _scanHelper.ScanProvider.SetScanForBackgroundLoad(scanId, centroided);
    }

    private void SetSpectra(MsDataSpectrum[]? spectra)
    {
        // A load that finishes once the document has let go of its file has nothing left to show it with
        if (_disposed || _scanHelper.ScanProvider.DataFilePath == null)
            return;
        _loadingTimer.Stop();
        IsComplete = true;
        _heatMapData = null;
        _scanHelper.MsDataSpectra = spectra;
        if (!HasSpectra)
        {
            ShowMessage("Spectrum unavailable");
            return;
        }
        UpdateButtons();
        Draw();
        if (CurrentPeakType != PeakType.chromDefault && spectra![0].Centroided != (CurrentPeakType == PeakType.centroided))
        {
            string message = string.Format("{0} peaks are not available for this spectrum. Defaulting to {1}.",
                _scanHelper.GetPeakTypeLocalizedName(CurrentPeakType),
                _scanHelper.GetPeakTypeLocalizedName(spectra[0].Centroided ? PeakType.centroided : PeakType.profile));
            Settings.Default.FullScanPeakType = PeakType.chromDefault.ToString();
            SelectPeakType(PeakType.chromDefault);
            if (TopLevel.GetTopLevel(this) is Window owner)
                _ = MessageDlg.Show(owner, message);
        }
    }

    private void LoadFailed(Exception exception)
    {
        if (_disposed)
            return;
        _loadingTimer.Stop();
        IsComplete = true;
        _scanHelper.MsDataSpectra = null;
        ShowMessage("Spectrum unavailable");
        if (TopLevel.GetTopLevel(this) is Window owner)
            _ = MessageDlg.Show(owner, exception.Message);
    }

    private void SelectPeakType(PeakType peakType)
    {
        _updatingControls = true;
        _peakType.SelectedItem = _scanHelper.GetPeakTypeLocalizedName(peakType);
        _updatingControls = false;
    }

    private void ZoomToSelection()
    {
        Settings.Default.AutoZoomFullScanGraph = _zoom.IsChecked == true;
        _spectrumPane.ForgetZoom();
        _heatMapPane.ForgetZoom();
        Draw();
    }

    // The spectrum and the heat map hand off to each other, so that one of them always shows
    private void ShowSpectrumClicked()
    {
        if (_showSpectrum.IsChecked != true)
            _showHeatMap.IsChecked = true;
        PanesChosen();
    }

    private void ShowHeatMapClicked()
    {
        if (_showHeatMap.IsChecked != true)
            _showSpectrum.IsChecked = true;
        PanesChosen();
    }

    private void ShowMobilogramClicked()
    {
        PanesChosen();
    }

    private void PanesChosen()
    {
        Settings.Default.SumScansFullScan = _showSpectrum.IsChecked == true;
        Settings.Default.ShowHeatmapFullScan = _showHeatMap.IsChecked == true;
        Settings.Default.ShowMobilogramFullScan = _showMobilogram.IsChecked == true;
        UpdateButtons();
        Draw();
    }

    private void FilterIonMobility()
    {
        Settings.Default.FilterIonMobilityFullScan = _filter.IsChecked == true;
        Draw();
    }

    private void UpdateButtons()
    {
        bool hasIonMobility = HasSpectra && _spectra.HasIonMobility;
        _showSpectrum.IsVisible = _showHeatMap.IsVisible = _showMobilogram.IsVisible = hasIonMobility;
        // The mobilogram has no heat map to stand beside
        _showMobilogram.IsEnabled = _showHeatMap.IsChecked == true;
        ToolTip.SetTip(_showHeatMap, _scanHelper.IsWatersSonarData ? "Show Quadrupole Scan Range Heatmap" : "Show Ion Mobility Heatmap");
        double minFilter = double.MinValue, maxFilter = double.MaxValue;
        if (hasIonMobility)
            _scanHelper.GetIonMobilityFilterRange(out minFilter, out maxFilter, ChromSource.unknown);
        bool hasFilter = minFilter != double.MinValue || maxFilter != double.MaxValue;
        _filter.IsVisible = hasFilter && IsHeatMapShown;
        if (hasIonMobility && !hasFilter && _filter.IsChecked == true)
        {
            _filter.IsChecked = false;
            Settings.Default.FilterIonMobilityFullScan = false;
        }
        _peakType.IsVisible = _peakTypeLabel.IsVisible = IsSpectrumShown;
        UpdateStepButtons();
    }

    private void UpdateStepButtons()
    {
        _previous.IsEnabled = HasSpectra && _scanHelper.ScanIndex > 0;
        _next.IsEnabled = HasSpectra && _scanHelper.ScanIndex < _scanHelper.ScanProvider.Times.Count - 1;
    }

    // The mobilogram is to the left of the heat map, sharing its ion mobility axis, and the spectrum above it,
    // sharing its m/z axis
    private void LayOutPanes()
    {
        _spectrumPane.IsVisible = IsSpectrumShown;
        _heatMapPane.IsVisible = IsHeatMapShown;
        _mobilogramPane.IsVisible = IsMobilogramShown;
        _panes.RowDefinitions = new RowDefinitions(IsSpectrumShown && IsHeatMapShown ? "*,*" : "*");
        _panes.ColumnDefinitions = new ColumnDefinitions(IsMobilogramShown ? "1*,3*" : "*");
        int column = IsMobilogramShown ? 1 : 0;
        int heatMapRow = IsSpectrumShown && IsHeatMapShown ? 1 : 0;
        Grid.SetColumn(_spectrumPane, column);
        Grid.SetColumn(_heatMapPane, column);
        Grid.SetRow(_heatMapPane, heatMapRow);
        Grid.SetRow(_mobilogramPane, heatMapRow);
    }

    private void Draw()
    {
        if (!HasSpectra)
            return;
        LayOutPanes();
        double retentionTime = _scanHelper.MsDataSpectra[0].RetentionTime ?? _scanHelper.ScanProvider.Times[_scanHelper.ScanIndex];
        _title.Text = string.Format(CultureInfo.CurrentCulture, "{0} ({1:F2} min)", _scanHelper.FileName, retentionTime);
        _spectra.GetMaxMzIntensity(out _maxMz, out _maxIntensity);
        _legend.Children.Clear();
        if (IsHeatMapShown)
        {
            _heatMapData ??= _spectra.CreateHeatMapData("Intensity");
            DrawHeatMap(_heatMapData);
            if (IsMobilogramShown)
                DrawMobilogram(_heatMapData);
        }
        if (IsSpectrumShown)
            DrawSpectrum();
        UpdateProperties();
    }

    private (double Min, double Max) GetMzRange()
    {
        if (_zoom.IsChecked == true && _scanHelper.CurrentTransition != null)
        {
            _spectra.GetTransitionMzRange(out var min, out var max);
            return (min, max);
        }
        return (0, _maxMz > 0 ? _maxMz * HEADROOM : 1);
    }

    private void DrawSpectrum()
    {
        var plot = _spectrumPane.StartPlot("Intensity", IsHeatMapShown ? string.Empty : "m/z");
        _spectra.GetPeaks(out var mzs, out var intensities);
        AddExtractionBoxes(plot);
        if (IsAnnotated)
        {
            AddAnnotatedPeaks(plot, mzs, intensities);
            FinishSpectrum();
            return;
        }

        // Each peak is drawn in the color of the first transition that extracts it, or gray
        var transitions = ScanTransitions.Where(_spectra.AppliesToScan).ToList();
        var peaks = new List<int>[transitions.Count + 1];
        for (int i = 0; i < peaks.Length; i++)
            peaks[i] = new List<int>();
        for (int i = 0; i < mzs.Count; i++)
        {
            int index = transitions.FindIndex(transition => transition.MatchMz(mzs[i]));
            peaks[index >= 0 ? index : transitions.Count].Add(i);
        }
        for (int i = transitions.Count; i >= 0; i--)
        {
            bool isTransition = i < transitions.Count;
            plot.Add.Plottable(new CurvePlot(new PlotPoints(peaks[i].Select(index => mzs[index]).ToArray(), peaks[i].Select(index => intensities[index]).ToArray()))
            {
                IsSticks = true,
                Color = isTransition ? ToAvalonia(transitions[i].Color) : Avalonia.Media.Colors.Gray,
                LineWidth = isTransition ? 2 : 1,
                LegendText = isTransition ? transitions[i].Name.Replace("\r", string.Empty) : string.Empty
            });
        }
        AddTransitionLabels(plot, Settings.Default.ShowFullScanMassError ? _spectra.GetMeanMzs(mzs, intensities) : null);
        FinishSpectrum();
    }

    // As GraphFullScan.CreateSingleScanInPane with annotations: the peaks which match ions of the precursor in the colors
    // of the ion types, and all of them gray once the precursor is no longer in the document
    private void AddAnnotatedPeaks(Plot plot, IList<double> mzs, IList<double> intensities)
    {
        _annotationKey = AnnotationKey;
        var peaksInfo = new SpectrumPeaksInfo(mzs.Select((mz, i) => new SpectrumPeaksInfo.MI { Mz = mz, Intensity = (float)intensities[i] }).ToArray());
        var nodePath = _document == null ? null : DocNodePath.GetNodePath(_scanHelper.CurrentTransition?.Id, _document);
        if (nodePath?.Precursor == null)
        {
            LibraryMatchView.AddPeaks(plot, peaksInfo.Peaks.Select(peak => new LibraryMatchPeak(peak.Mz, peak.Intensity, 0, null, null, false)).ToList(), 1);
            return;
        }
        var spectrum = new LibraryMatchSpectrum(_document) { ShownLosses = Menus.SpectrumIonMenu.ShownLosses };
        bool isSelected = _selectedTransition != null && ReferenceEquals(_selectedTransition.Transition.Group, nodePath.Precursor.TransitionGroup);
        spectrum.CalculateScan(nodePath.Peptide, nodePath.Precursor, peaksInfo, isSelected ? _selectedTransition : null);
        LibraryMatchView.AddPeaks(plot, spectrum.Peaks, 1);
    }

    private void FinishSpectrum()
    {
        _spectrumPane.FullXRangeProvider = GetMzRange;
        _spectrumPane.FitYToVisibleCurves = _zoom.IsChecked == true;
        _spectrumPane.FixedYRange = _zoom.IsChecked == true ? null : (0, _maxIntensity > 0 ? _maxIntensity * HEADROOM : 1);
        _spectrumPane.ShowPlot();
    }

    private void DrawHeatMap(HeatMapData data)
    {
        bool isFiltered = _filter.IsChecked == true;
        var plot = _heatMapPane.StartPlot(IonMobilityAxisTitle, "m/z");
        AddExtractionBoxes(plot);
        double min = double.MinValue, max = double.MaxValue;
        if (isFiltered && _spectra.TryGetFilterBand(out var minFilter, out var maxFilter))
            (min, max) = (minFilter, maxFilter);
        var heatMap = new HeatMapPlot(data, min, max);
        plot.Add.Plottable(heatMap);
        AddFilterBand(plot);
        if (!IsSpectrumShown)
            AddTransitionLabels(plot, null);
        _spectra.GetIonMobilityAxisRange(isFiltered, _zoom.IsChecked == true, out var bottom, out var top);
        _heatMapPane.FullXRangeProvider = GetMzRange;
        _heatMapPane.FixedYRange = (bottom, top);
        _heatMapPane.ShowPlot();
        ShowLegend(heatMap, bottom, top);
    }

    private void DrawMobilogram(HeatMapData data)
    {
        var plot = _mobilogramPane.StartPlot(IonMobilityAxisTitle, "Intensity");
        var curves = _spectra.GetMobilogramCurves(data).Select(curve => (Name: curve.Transition.Name, curve.Transition.Color, Points: curve.Data)).ToList();
        if (curves.Count == 0)
            curves.Add((string.Empty, System.Drawing.Color.DarkBlue, data.PlotY2D));
        double maxIntensity = curves.SelectMany(curve => curve.Points).Select(point => point.Value).DefaultIfEmpty(0).Max();
        if (maxIntensity <= 0)
            maxIntensity = 1;
        // Intensity grows to the left, away from the heat map, so it is drawn negative and its labels drop the sign
        foreach (var curve in curves)
        {
            var line = plot.Add.ScatterLine(curve.Points.Select(point => -point.Value).ToArray(), curve.Points.Select(point => (double)point.Key).ToArray(),
                ScottPlot.Color.FromColor(curve.Color));
            line.LineWidth = Settings.Default.ChromatogramLineWidth;
            line.LegendText = curve.Name?.Replace("\r", string.Empty) ?? string.Empty;
        }
        AddFilterBand(plot);
        plot.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericAutomatic
        {
            LabelFormatter = value => Math.Abs(value).ToString(maxIntensity >= 1E5 ? "0.#E+0" : "0.###", CultureInfo.CurrentCulture)
        };
        _mobilogramPane.FullXRangeProvider = () => (-maxIntensity * 1.05, 0);
        _spectra.GetIonMobilityAxisRange(_filter.IsChecked == true, _zoom.IsChecked == true, out var bottom, out var top);
        _mobilogramPane.FixedYRange = (bottom, top);
        _mobilogramPane.ShowPlot();
    }

    private string IonMobilityAxisTitle => _scanHelper.IsWatersSonarData
        ? "Quadrupole Scan Range (m/z)"
        : IonMobilityFilter.IonMobilityUnitsL10NString(_scanHelper.IonMobilityUnits);

    private void AddExtractionBoxes(Plot plot)
    {
        foreach (var transition in ScanTransitions.Where(_spectra.AppliesToScan))
        {
            if (transition.ExtractionWidth is not { } width)
                continue;
            double mz = transition.ProductMz;
            var box = plot.Add.HorizontalSpan(mz - width / 2, mz + width / 2);
            box.FillStyle.Color = ScottPlot.Color.FromColor(transition.Color).WithAlpha(0.25);
            // Still seen when the m/z axis is so wide that the box is narrower than a pixel
            box.LineStyle.Color = box.FillStyle.Color;
            box.LineStyle.Width = 1;
        }
    }

    // The labels at the top of the transitions' extraction boxes, the selected transition's first
    private void AddTransitionLabels(Plot plot, double[]? meanMzs)
    {
        var labels = new List<GraphAnnotation>();
        var transitions = ScanTransitions;
        foreach (int i in Enumerable.Range(0, transitions.Count).OrderBy(i => i == _scanHelper.TransitionIndex ? 0 : 1))
        {
            var transition = transitions[i];
            if (!_spectra.AppliesToScan(transition))
                continue;
            string text = transition.Name ?? string.Empty;
            if (meanMzs != null)
            {
                double massError = Math.Round(SequenceMassCalc.GetPpm(transition.ProductMz, meanMzs[i]), 1);
                text += "\n" + string.Format(CultureInfo.CurrentCulture, "{0}{1} ppm", massError > 0 ? "+" : string.Empty, massError);
            }
            labels.Add(new GraphText(text.Replace("\r", string.Empty), transition.ProductMz, 0.02, CoordinateFrame.XDataYFraction, ToAvalonia(transition.Color),
                LABEL_FONT_SIZE, true, AnchorY: TextAnchorY.Top) { OmitIfOverlapping = true });
        }
        plot.Add.Plottable(new AnnotationPlot(labels));
    }

    // The ion mobilities the chromatograms were extracted from, with a dashed line at the one expected
    private void AddFilterBand(Plot plot)
    {
        if (!_spectra.TryGetFilterBand(out var min, out var max))
            return;
        var outline = ScottPlot.Color.FromColor(BAND_COLOR).WithAlpha(0.4);
        var band = plot.Add.VerticalSpan(min, max);
        band.FillStyle.Color = ScottPlot.Colors.Gray.WithAlpha(0.2);
        band.LineStyle.Color = outline;
        band.LineStyle.Width = 2;
        if (_spectra.FilterCenter is { } center)
        {
            var line = plot.Add.HorizontalLine(center, (float)BAND_LINE_WIDTH, ScottPlot.Color.FromColor(BAND_COLOR).WithAlpha(0.7));
            line.LinePattern = LinePattern.Dashed;
        }
    }

    // The colors of the heat map with the intensities they stand for, the most intense first
    private void ShowLegend(HeatMapPlot heatMap, double bottom, double top)
    {
        var (left, right) = _heatMapPane.VisibleXRange();
        var labeled = heatMap.GetSeries(left, right, bottom, top, _heatMapPane.ImageWidth, _heatMapPane.ImageHeight)
            .Where(series => series.Label != null).Reverse().ToList();
        if (labeled.Count == 0)
            return;
        _legend.Children.Add(new TextBlock { Text = heatMap.Data.ZAxisName, FontWeight = FontWeight.Bold, Margin = new Thickness(0, 0, 12, 0) });
        foreach (var series in labeled)
        {
            _legend.Children.Add(new Ellipse
            {
                Width = series.DotRadius, Height = series.DotRadius, Fill = new SolidColorBrush(unchecked((uint)series.Argb)),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0)
            });
            _legend.Children.Add(new TextBlock { Text = series.Label, Margin = new Thickness(0, 0, 12, 0) });
        }
    }

    private static Avalonia.Media.Color ToAvalonia(System.Drawing.Color color) => Avalonia.Media.Color.FromArgb(color.A, color.R, color.G, color.B);

    private void WriteSpectrum(TextWriter writer)
    {
        if (!HasSpectra)
            return;
        writer.WriteLine("m/z\tIntensity");
        _spectra.GetPeaks(out var mzs, out var intensities);
        for (int i = 0; i < mzs.Count; i++)
            writer.WriteLine(string.Join("\t", mzs[i].ToString(CultureInfo.CurrentCulture), intensities[i].ToString(CultureInfo.CurrentCulture)));
    }

    private void WriteHeatMap(TextWriter writer)
    {
        if (!HasSpectra || _heatMapData == null)
            return;
        writer.WriteLine(string.Join("\t", "m/z", IonMobilityAxisTitle, "Intensity"));
        foreach (var point in _heatMapData.GetAllPoints())
        {
            writer.WriteLine(string.Join("\t", point.Point.X.ToString(CultureInfo.CurrentCulture),
                point.Point.Y.ToString(CultureInfo.CurrentCulture), point.Point.Z.ToString(CultureInfo.CurrentCulture)));
        }
    }

    private IEnumerable<Pane> ShownPanes => new[] { _spectrumPane, _heatMapPane, _mobilogramPane }.Where(pane => pane.IsVisible);

    /// <summary>One of the window's graphs, which the window draws.</summary>
    private sealed class Pane : GraphView
    {
        private static readonly Size UNSHOWN_SIZE = new(600, 300);
        private readonly GraphFullScan _owner;
        private readonly Action<TextWriter> _writeData;

        public Pane(GraphFullScan owner, Action<TextWriter> writeData)
        {
            _owner = owner;
            _writeData = writeData;
        }

        public double ImageWidth => Math.Max(1, (Bounds.Width > 0 ? Bounds.Width : UNSHOWN_SIZE.Width) - LEFT_AXIS_WIDTH);
        public double ImageHeight => Math.Max(1, (Bounds.Height > 0 ? Bounds.Height : UNSHOWN_SIZE.Height) - BOTTOM_AXIS_HEIGHT);

        /// <summary>Clears the pane for drawing, with room beside and below the plot that lines it up with its neighbors.</summary>
        public Plot StartPlot(string yTitle, string xTitle)
        {
            var plot = BeginPlot();
            plot.YLabel(yTitle);
            plot.XLabel(xTitle);
            // The labels over the transitions name them, as in Skyline
            plot.HideLegend();
            plot.Axes.Left.MinimumSize = plot.Axes.Left.MaximumSize = LEFT_AXIS_WIDTH;
            plot.Axes.Bottom.MinimumSize = plot.Axes.Bottom.MaximumSize = BOTTOM_AXIS_HEIGHT;
            plot.Axes.Right.MinimumSize = plot.Axes.Right.MaximumSize = RIGHT_MARGIN;
            plot.Axes.Top.MinimumSize = plot.Axes.Top.MaximumSize = TOP_MARGIN;
            return plot;
        }

        public void FollowZoom(XRangeChangedEventArgs e)
        {
            switch (e.Change)
            {
                case XRangeChange.Zoom:
                    ZoomTo(e.Min, e.Max, e.Remember);
                    break;
                case XRangeChange.Undo:
                    UndoZoom();
                    break;
                case XRangeChange.ShowAll:
                    ShowAll();
                    break;
            }
        }

        // The graph stands for the whole window
        public override IList<GraphPaneInfo> DescribePanes()
        {
            var panes = _owner.ShownPanes.SelectMany(pane => pane.DescribePane()).ToList();
            if (panes.Count > 0)
                panes[0].Title = _owner.Title ?? string.Empty;
            return panes;
        }

        private IList<GraphPaneInfo> DescribePane() => base.DescribePanes();

        protected override object OfferKey(LiveReportState state) => string.Empty;

        protected override void Offer(LiveReportState state)
        {
        }

        protected override void AddOptions(IList<MenuItem> options)
        {
            if (ReferenceEquals(this, _owner._spectrumPane))
            {
                if (_owner.CanAnnotate)
                {
                    options.Add(OptionItem("Show Peak Annotations", Settings.Default.ShowFullScanAnnotations, value =>
                    {
                        Settings.Default.ShowFullScanAnnotations = value;
                        _owner.Draw();
                    }));
                }
                options.Add(OptionItem("Mass Error", Settings.Default.ShowFullScanMassError, value =>
                {
                    Settings.Default.ShowFullScanMassError = value;
                    _owner.Draw();
                }));
            }
            if (_owner.CanSynchronizeMz?.Invoke() != true || ReferenceEquals(this, _owner._mobilogramPane))
                return;
            options.Add(OptionItem("Synchronize m/z Scale", Settings.Default.SyncMZScale, value =>
            {
                Settings.Default.SyncMZScale = value;
                _owner.MzRangeChanged?.Invoke();
            }));
        }

        protected override void WriteData(TextWriter writer) => _writeData(writer);
    }
}
