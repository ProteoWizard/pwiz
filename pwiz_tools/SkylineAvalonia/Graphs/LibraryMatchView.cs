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

using pwiz.Skyline.Model.Util;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Threading;
using Pwiz.Graph;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.EditUI;
using pwiz.SkylineAvalonia.Reports;
using SkiaSharp;
using pwiz.Skyline.Model.Koina.Models;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Themes;
using pwiz.Skyline.Model;
using AvaloniaColor = Avalonia.Media.Color;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// View > Library Match: the library spectrum of the selected precursor, its peaks that match
/// the precursor's fragment ions colored by ion type and labeled with the ion and its rank, the
/// rest gray.
/// </summary>
internal sealed class LibraryMatchView : GraphView
{
    private const float LABEL_FONT_SIZE = 11;
    // As GraphFontSize.NORMAL, the text size at which the labels are LABEL_FONT_SIZE
    private const float NORMAL_FONT_SIZE = 12;

    // The size of a ruler's text to that of the labels of the peaks
    private const float RULER_FONT_SCALE = 0.9f;

    private LibraryMatchSpectrum? _spectrum;
    // How near a peak, in pixels, the pointer must be to show the ruler of its ion series
    private const double RULER_DISTANCE_X = 6;
    // How far above the top of a peak, in pixels, its label can be
    private const double RULER_DISTANCE_Y = 40;
    private IonSeriesKey? _hoveredSeries;
    private readonly List<IonSeriesKey> _pinnedSeries = new();
    // The precursor whose ion series are pinned
    private Identity? _pinnedPrecursor;
    private IonSeriesRulerPlot? _rulers;
    private LibraryChromGroup? _chromatograms; // Drawn in place of the spectrum, when not null

    private readonly KoinaSpectrumPredictor _predictor;
    private int _predictionCount;

    public LibraryMatchView()
    {
        _predictor = new KoinaSpectrumPredictor(() => Dispatcher.UIThread.Post(() =>
        {
            _predictionCount++;
            OnOptionsChanged();
        }));
        FitYToVisibleCurves = true;
        XRangeChanged += (_, _) => FireMzRangeChanged();
        Hovered += (_, e) => HoverPeak(e);
        Clicked += (_, e) => HoverPeak(e);
    }

    /// <summary>Raised when the user zooms the spectrum, for the graphs which share its m/z range.</summary>
    public event Action? MzRangeChanged;

    /// <summary>Whether another graph shows a spectrum whose m/z range this one could share.</summary>
    public Func<bool>? CanSynchronizeMz { get; set; }

    /// <summary>The m/z range shown, or null when no spectrum is.</summary>
    public (double Min, double Max)? MzRange => HasPlot && _chromatograms == null ? VisibleXRange() : null;

    /// <summary>Shows an m/z range, when a spectrum is shown.</summary>
    public void SetMzRange((double Min, double Max) range)
    {
        if (MzRange != null)
            ZoomTo(range.Min, range.Max, false);
    }

    private void FireMzRangeChanged()
    {
        if (MzRange != null)
            MzRangeChanged?.Invoke();
    }

    // As GraphSpectrum: the text size and line width of Spectrum Graph Properties
    protected override float FontSizeSetting => Settings.Default.SpectrumFontSize;

    protected override object? SettingsKey => (FontSizeSetting, Settings.Default.SpectrumLineWidth, ChosenAdduct, ChosenSpectrum, ChosenMirrorSpectrum,
        UseKoina, Settings.Default.KoinaNCE, _predictionCount, Settings.Default.ShowLibraryChromatograms, Settings.Default.ShowTransitionGraphs);

    /// <summary>The precursor chosen for a peptide with several, or null for its first.</summary>
    public Adduct? ChosenAdduct { get; set; }

    /// <summary>The spectrum chosen, by its SpectrumDisplayInfo.Identity, or null for the best.</summary>
    public string? ChosenSpectrum { get; set; }

    /// <summary>The spectrum chosen to compare with, by its SpectrumDisplayInfo.Identity, or null for none.</summary>
    public string? ChosenMirrorSpectrum { get; set; }

    /// <summary>Whether the graph is in a view which offers another spectrum to compare with and shows properties.</summary>
    public bool HasSpectrumChoice { get; init; }

    /// <summary>Whether to show Koina's predicted spectrum, which only a view of the document's peptides does.</summary>
    public bool UseKoina => HasSpectrumChoice && Settings.Default.Koina;

    /// <summary>Whether the properties of the spectrum show beside the graph.</summary>
    public bool ShowSpectrumProperties
    {
        get => HasSpectrumChoice ? Settings.Default.ViewLibraryMatchPropsVisible : Settings.Default.ViewLibraryPropertiesVisible;
        private set
        {
            if (HasSpectrumChoice)
                Settings.Default.ViewLibraryMatchPropsVisible = value;
            else
                Settings.Default.ViewLibraryPropertiesVisible = value;
        }
    }

    /// <summary>The spectrum shown and those it could be, or null before there is a document.</summary>
    public LibraryMatchSpectrum? Spectrum => _spectrum;

    /// <summary>Raised when the graph has looked up the spectra of another selection or choice.</summary>
    public event Action? SpectrumChanged;

    /// <summary>Draws the graphs again once another precursor or spectrum is chosen.</summary>
    public void OnChoiceChanged() => OnOptionsChanged();

    protected override Window CreatePropertiesDlg() => new SpectrumChartPropertyDlg();

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, state.Selection.FirstOrDefault()?.ToString(), IonSettingsKey());

    private string IonSettingsKey() => string.Join(",", GetIonSettingsKey(), UseKoina, _predictionCount);

    // The choices of ions to show, which change the matching and the labels
    public static string GetIonSettingsKey()
    {
        var set = Settings.Default;
        return string.Join(",", set.ShowAIons, set.ShowBIons, set.ShowCIons, set.ShowXIons, set.ShowYIons,
            set.ShowZIons, set.ShowZHIons, set.ShowZHHIons, set.ShowPrecursorIon, set.ShowSpecialIons,
            set.ShowFragmentIons, set.ShowCharge1, set.ShowCharge2, set.ShowCharge3, set.ShowCharge4,
            set.ShowLosses, set.ShowRanks, set.ShowIonMz, set.ShowObservedMz, set.ShowDuplicateIons, set.ShowFullScanMassError,
            set.LibMatchMirror, set.KoinaNCE, set.KoinaIntensityModel, set.KoinaRetentionTimeModel);
    }

    protected override void Offer(LiveReportState state)
    {
        _spectrum = new LibraryMatchSpectrum(state.Document) 
        {
            ChosenAdduct = ChosenAdduct, ChosenSpectrum = ChosenSpectrum, ChosenMirrorSpectrum = ChosenMirrorSpectrum,
            ShownLosses = Menus.SpectrumIonMenu.ShownLosses,
            PredictSpectrum = !UseKoina ? null : (peptide, precursor, labelType) =>
                _predictor.GetSpectrum(state.Document.Settings, peptide, precursor, labelType, Settings.Default.KoinaNCE),
        };
        _spectrum.Calculate(state.Selection.FirstOrDefault());
        var chromatograms = LoadChromatograms();
        // A zoom to m/z values means nothing to retention times
        if (_chromatograms == null != (chromatograms == null))
            ForgetZoom();
        _chromatograms = chromatograms;
        SpectrumChanged?.Invoke();
        switch (_spectrum.Status)
        {
            case LibraryMatchSpectrum.GraphStatus.NoLibraries:
                ShowMessage("The document has no spectral libraries.");
                return;
            case LibraryMatchSpectrum.GraphStatus.LibrariesLoading:
                ShowMessage("The spectral libraries are loading.");
                return;
            case LibraryMatchSpectrum.GraphStatus.NoSelection:
                ShowMessage("Select a peptide in the Targets tree to see its library spectrum.");
                return;
            case LibraryMatchSpectrum.GraphStatus.NoSpectrum:
                ShowMessage("No library spectrum was found for " + _spectrum.Title + ".");
                return;
            case LibraryMatchSpectrum.GraphStatus.NoPrediction:
                ShowMessage(_spectrum.PredictionMessage);
                return;
        }
        if (_chromatograms != null)
            DrawChromatograms(_spectrum, _chromatograms);
        else
            Draw(_spectrum);
    }

    // Whether chromatograms show in place of the spectrum: the graph of the document keeps this in the settings, and
    // the graph of a library starts with it
    private bool _showChromatograms = Settings.Default.ShowLibraryChromatograms;
    private bool ShowChromatograms
    {
        get => HasSpectrumChoice ? Settings.Default.ShowLibraryChromatograms : _showChromatograms;
        set
        {
            if (HasSpectrumChoice)
                Settings.Default.ShowLibraryChromatograms = value;
            else
                _showChromatograms = value;
        }
    }

    // The chromatograms the library has with the spectrum, when they are wanted
    private LibraryChromGroup? LoadChromatograms()
    {
        return ShowChromatograms ? GetLibraryChromatograms() : null;
    }

    /// <summary>The chromatograms the library has with the spectrum shown, or null when it has none.</summary>
    public LibraryChromGroup? GetLibraryChromatograms()
    {
        if (_spectrum == null || _spectrum.IsPrediction || _spectrum.Status != LibraryMatchSpectrum.GraphStatus.Ok)
            return null;
        try
        {
            var chromatograms = _spectrum.Spectrum.LoadChromatogramData();
            return chromatograms?.ChromDatas.Count > 0 ? chromatograms : null;
        }
        catch (Exception)
        {
            return null; // The library cannot be read now, so the spectrum shows
        }
    }

    // As GraphSpectrum.UpdateChromatogram: the chromatograms of the precursor's transitions, in the colors of the
    // chromatogram graphs, then any others the library has
    private void DrawChromatograms(LibraryMatchSpectrum spectrum, LibraryChromGroup chromatograms)
    {
        var plot = BeginPlot();
        var settings = spectrum.Document.Settings;
        var display = CurrentTransitionDisplay;
        var transitions = display.GetTransitions(settings, spectrum.Precursor);
        bool separate = TransitionDisplayExtensions.IsMultipleIonSources(settings.TransitionSettings.FullScan, spectrum.Precursor);
        bool productsOnly = separate && display == TransitionDisplay.Products;
        var chromDatas = LibraryChromatograms.MatchTransitions(chromatograms, transitions, !productsOnly, !(separate && display == TransitionDisplay.Precursors));
        var colorScheme = ColorScheme.CurrentColorScheme;
        int colorOffset = productsOnly ? spectrum.Precursor.GetMsTransitions(true).Count() : 0;
        for (int i = 0; i < chromDatas.Count; i++)
        {
            var chromData = chromDatas[i];
            if (chromData == null)
                continue;
            var transition = i < transitions.Count ? transitions[i] : null;
            var color = transition != null
                ? colorScheme.TransitionColors[(i + colorOffset) % colorScheme.TransitionColors.Count]
                : colorScheme.PrecursorColors[i % colorScheme.PrecursorColors.Count];
            plot.Add.Plottable(new CurvePlot(PlotPoints.CreateSorted(chromatograms.Times.Select(time => (double)time).ToArray(),
                chromData.Intensities.Select(intensity => (double)intensity).ToArray(), false))
            {
                Color = ToAvalonia(color),
                LineWidth = Settings.Default.ChromatogramLineWidth,
                LegendText = transition != null ? GraphNodeStyle.GetTitle(transition) : GetIonName(spectrum, chromData.Mz),
            });
        }
        foreach (double time in new[] { chromatograms.StartTime, chromatograms.EndTime }.Where(time => time > 0))
            plot.Add.VerticalLine(time, 1, ScottPlot.Colors.Black, ScottPlot.LinePattern.Dashed);
        plot.Title(string.Empty);
        plot.XLabel("Retention Time");
        plot.YLabel("Intensity");
        plot.Axes.Margins(bottom: 0);
        ShowLegendAbove(plot);
        ShowPlot();
    }

    // The ion of the spectrum's peak at an m/z, or the m/z when it is not that of an ion
    private static string GetIonName(LibraryMatchSpectrum spectrum, double mz)
    {
        var peak = spectrum.Peaks.FirstOrDefault(p => p.IsMatched && Math.Abs(p.Mz - mz) < 0.0001);
        return string.IsNullOrEmpty(peak?.Label) ? mz.ToString("0.####", CultureInfo.CurrentCulture) : peak.Label.Split('\n')[0];
    }

    /// <summary>
    /// Shows a spectrum matched elsewhere, such as a library entry that is not in the document, or the
    /// message for its status when it has none.
    /// </summary>
    public void ShowSpectrum(LibraryMatchSpectrum spectrum, string noSpectrumMessage)
    {
        _spectrum = spectrum;
        var chromatograms = LoadChromatograms();
        if (_chromatograms == null != (chromatograms == null))
            ForgetZoom();
        _chromatograms = chromatograms;
        if (chromatograms != null)
            DrawChromatograms(spectrum, chromatograms);
        else if (spectrum.Status == LibraryMatchSpectrum.GraphStatus.Ok)
            Draw(spectrum);
        else
            ShowMessage(noSpectrumMessage);
    }

    // As GraphSpectrum.UpdateHoveredPeak: shows the ruler of the ion series of the peak under the pointer
    private void HoverPeak(PlotClickedEventArgs? e)
    {
        IonSeriesKey? key = null;
        if (e != null && Settings.Default.SpectrumSequenceRulersEnabled && _chromatograms == null && _spectrum?.RulersApplicable == true)
        {
            var peak = (e.Y >= 0 ? _spectrum.Peaks : _spectrum.MirrorPeaks)
                .Where(p => p.IsMatched && Math.Abs(p.Mz - e.X) <= RULER_DISTANCE_X * e.UnitsPerPixelX &&
                            Math.Abs(e.Y) <= p.Intensity + RULER_DISTANCE_Y * e.UnitsPerPixelY)
                .MinBy(p => Math.Abs(p.Mz - e.X));
            if (peak != null)
                key = _spectrum.GetSeriesKey(peak);
        }
        if (Equals(key, _hoveredSeries))
            return;
        _hoveredSeries = key;
        UpdateRulers();
    }

    private void UpdateRulers()
    {
        if (_rulers == null || _spectrum == null)
            return;
        var keys = _pinnedSeries.ToList();
        if (_hoveredSeries is { } hovered)
            keys.Add(hovered);
        _rulers.Rulers = Settings.Default.SpectrumSequenceRulersEnabled ? _spectrum.CreateRulers(keys) : Array.Empty<IonSeriesRuler>();
        Refresh();
    }

    // As SpectrumGraphItem.AddRulerMenuItems
    private void AddRulerOptions(IList<MenuItem> options)
    {
        if (_chromatograms != null || _spectrum?.RulersApplicable != true)
            return;
        var set = Settings.Default;
        options.Add(RulerItem(set.SpectrumSequenceRulersEnabled ? "Disable Rulers" : "Enable Rulers", () =>
        {
            set.SpectrumSequenceRulersEnabled = !set.SpectrumSequenceRulersEnabled;
            _hoveredSeries = null;
            if (!set.SpectrumSequenceRulersEnabled)
                _pinnedSeries.Clear();
        }));
        if (!set.SpectrumSequenceRulersEnabled)
            return;
        if (_hoveredSeries is { } key)
        {
            if (_pinnedSeries.Contains(key))
                options.Add(RulerItem("Unpin Ruler", () => _pinnedSeries.Remove(key)));
            else
                options.Add(RulerItem("Pin Ruler", () => _pinnedSeries.Add(key)));
        }
        if (_pinnedSeries.Count > 0)
            options.Add(RulerItem("Unpin All Rulers", _pinnedSeries.Clear));
    }

    private MenuItem RulerItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) =>
        {
            action();
            UpdateRulers();
        };
        return item;
    }

    private void Draw(LibraryMatchSpectrum spectrum)
    {
        if (!Equals(_pinnedPrecursor, spectrum.Precursor.Id))
        {
            _pinnedSeries.Clear();
            _pinnedPrecursor = spectrum.Precursor.Id;
        }
        _hoveredSeries = null;
        var plot = BeginPlot();
        // Behind the peaks
        _rulers = new IonSeriesRulerPlot { FontSize = LABEL_FONT_SIZE * RULER_FONT_SCALE * Settings.Default.SpectrumFontSize / NORMAL_FONT_SIZE };
        plot.Add.Plottable(_rulers);
        if (Settings.Default.SpectrumSequenceRulersEnabled)
            _rulers.Rulers = spectrum.CreateRulers(_pinnedSeries);
        AddPeaks(plot, spectrum.Peaks, 1);
        if (spectrum.MirrorPeaks.Count > 0)
        {
            AddPeaks(plot, spectrum.MirrorPeaks, -1);
            plot.Add.HorizontalLine(0, 1, ScottPlot.Colors.Black);
        }
        // A plot draws a carriage return as a character of its own
        plot.Title(spectrum.Title.Replace("\r", string.Empty));
        plot.XLabel("m/z");
        plot.YLabel("Intensity");
        if (spectrum.MirrorPeaks.Count == 0)
            plot.Axes.Margins(bottom: 0);
        ShowPlot();
    }

    /// <summary>Draws peaks and their labels, up from zero for a <paramref name="direction"/> of 1, or down for -1.</summary>
    public static void AddPeaks(ScottPlot.Plot plot, IReadOnlyList<LibraryMatchPeak> peaks, int direction)
    {
        var unmatched = peaks.Where(peak => !peak.IsMatched).ToList();
        plot.Add.Plottable(new CurvePlot(ToPoints(unmatched, direction))
        {
            IsSticks = true,
            Color = AvaloniaColor.FromRgb(128, 128, 128),
            LineWidth = Settings.Default.SpectrumLineWidth,
        });
        // The selected transition's peak is drawn last, on top
        foreach (var group in peaks.Where(peak => peak.IsMatched).GroupBy(peak => peak.Color)
                                     .OrderBy(group => group.Any(peak => peak.IsSelected)))
        {
            plot.Add.Plottable(new CurvePlot(ToPoints(group.ToList(), direction))
            {
                IsSticks = true,
                Color = ToAvalonia(group.Key),
                // As SpectrumGraphItem, a matched peak a pixel wider than the rest
                LineWidth = Settings.Default.SpectrumLineWidth + 1,
            });
        }

        var labeled = peaks.Where(peak => peak.Label != null).ToList();
        var peaksByMz = labeled.GroupBy(peak => peak.Mz).ToDictionary(group => group.Key, group => group.First());
        plot.Add.Plottable(new PointLabelPlot(ToPoints(labeled, direction), true,
            (mz, _) => peaksByMz.TryGetValue(mz, out var peak) ? peak.Label : null)
        {
            FontSize = LABEL_FONT_SIZE * Settings.Default.SpectrumFontSize / NORMAL_FONT_SIZE,
            Background = new SKColor(255, 255, 255, 180),
            ColorPoint = (mz, _) => peaksByMz.TryGetValue(mz, out var peak) ? ToSkia(peak.Color) : SKColors.Black,
        });
    }

    private static PlotPoints ToPoints(IReadOnlyCollection<LibraryMatchPeak> peaks, int direction) =>
        PlotPoints.CreateSorted(peaks.Select(peak => peak.Mz).ToArray(),
                                peaks.Select(peak => peak.Intensity * direction).ToArray(), false);

    protected override void AddOptions(IList<MenuItem> options)
    {
        var set = Settings.Default;
        bool isProteomic = _spectrum?.Peptide?.IsProteomic ?? true;
        if (isProteomic)
        {
            options.Add(OptionItem("A", set.ShowAIons, value => set.ShowAIons = value));
            options.Add(OptionItem("B", set.ShowBIons, value => set.ShowBIons = value));
            options.Add(OptionItem("C", set.ShowCIons, value => set.ShowCIons = value));
            options.Add(OptionItem("X", set.ShowXIons, value => set.ShowXIons = value));
            options.Add(OptionItem("Y", set.ShowYIons, value => set.ShowYIons = value));
            options.Add(OptionItem("Z", set.ShowZIons, value => set.ShowZIons = value));
        }
        else
        {
            options.Add(OptionItem("Fragments", set.ShowFragmentIons, value => set.ShowFragmentIons = value));
        }
        options.Add(OptionItem("Precursor", set.ShowPrecursorIon, value => set.ShowPrecursorIon = value));
        var charges = new MenuItem { Header = "Charges" };
        charges.Items.Add(OptionItem("1", set.ShowCharge1, value => set.ShowCharge1 = value));
        charges.Items.Add(OptionItem("2", set.ShowCharge2, value => set.ShowCharge2 = value));
        charges.Items.Add(OptionItem("3", set.ShowCharge3, value => set.ShowCharge3 = value));
        charges.Items.Add(OptionItem("4", set.ShowCharge4, value => set.ShowCharge4 = value));
        options.Add(charges);
        AddRulerOptions(options);
        options.Add(OptionItem("Ranks", set.ShowRanks, value => set.ShowRanks = value));
        options.Add(OptionItem("Ion m/z Values", set.ShowIonMz, value => set.ShowIonMz = value));
        options.Add(OptionItem("Observed m/z Values", set.ShowObservedMz, value => set.ShowObservedMz = value));
        options.Add(OptionItem("Mass Error", set.ShowFullScanMassError, value => set.ShowFullScanMassError = value));
        options.Add(OptionItem("Duplicate Ions", set.ShowDuplicateIons, value => set.ShowDuplicateIons = value));
        if (GetLibraryChromatograms() != null)
            options.Add(OptionItem("Show Chromatograms", ShowChromatograms, value => ShowChromatograms = value));
        if (HasSpectrumChoice)
        {
            if (CanSynchronizeMz?.Invoke() == true)
            {
                options.Add(OptionItem("Synchronize m/z Scale", set.SyncMZScale, value =>
                {
                    set.SyncMZScale = value;
                    FireMzRangeChanged();
                }));
            }
            if (isProteomic)
                options.Add(OptionItem("Koina", set.Koina, value => set.Koina = value));
            options.Add(OptionItem("Mirror", set.LibMatchMirror, value => set.LibMatchMirror = value));
        }
        options.Add(OptionItem("Spectrum Properties", ShowSpectrumProperties, value =>
        {
            ShowSpectrumProperties = value;
            SpectrumChanged?.Invoke();
        }));
    }

    protected override void WriteData(TextWriter writer)
    {
        if (_spectrum?.Status != LibraryMatchSpectrum.GraphStatus.Ok)
            return;
        if (_chromatograms != null)
        {
            writer.WriteLine(string.Join("\t", _chromatograms.ChromDatas.Select(chromData =>
                chromData.Mz.ToString("0.####", CultureInfo.CurrentCulture)).Prepend("Retention Time")));
            for (int i = 0; i < _chromatograms.Times.Length; i++)
            {
                writer.WriteLine(string.Join("\t", _chromatograms.ChromDatas.Select(chromData => chromData.Intensities[i])
                    .Prepend(_chromatograms.Times[i]).Select(value => value.ToString(CultureInfo.CurrentCulture))));
            }
            return;
        }
        writer.WriteLine(string.Join("\t", "m/z", "Intensity", "Rank", "Ion"));
        foreach (var peak in _spectrum.Peaks)
        {
            writer.WriteLine(string.Join("\t", Math.Round(peak.Mz, 4).ToString(CultureInfo.CurrentCulture),
                peak.Intensity.ToString(CultureInfo.CurrentCulture), peak.Rank.ToString(CultureInfo.CurrentCulture),
                peak.Label?.Replace(Environment.NewLine, "; ") ?? string.Empty));
        }
    }

    private static AvaloniaColor ToAvalonia(System.Drawing.Color color) =>
        AvaloniaColor.FromArgb(color.A, color.R, color.G, color.B);

    private static SKColor ToSkia(System.Drawing.Color color) => new(color.R, color.G, color.B, color.A);
}
