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

    private LibraryMatchSpectrum? _spectrum;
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
    public bool ShowSpectrumProperties { get; set; }

    /// <summary>The spectrum shown and those it could be, or null before there is a document.</summary>
    public LibraryMatchSpectrum? Spectrum => _spectrum;

    /// <summary>Raised when the graph has looked up the spectra of another selection or choice.</summary>
    public event Action? SpectrumChanged;

    /// <summary>Draws the graphs again once another precursor or spectrum is chosen.</summary>
    public void OnChoiceChanged() => OnOptionsChanged();

    protected override Window CreatePropertiesDlg() => new SpectrumChartPropertyDlg();

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, state.Selection.FirstOrDefault()?.ToString(), IonSettingsKey());

    // The choices of ions to show, which change the matching and the labels
    private string IonSettingsKey()
    {
        var set = Settings.Default;
        return string.Join(",", set.ShowAIons, set.ShowBIons, set.ShowCIons, set.ShowXIons, set.ShowYIons,
            set.ShowZIons, set.ShowZHIons, set.ShowZHHIons, set.ShowPrecursorIon, set.ShowSpecialIons,
            set.ShowFragmentIons, set.ShowCharge1, set.ShowCharge2, set.ShowCharge3, set.ShowCharge4,
            set.ShowRanks, set.ShowIonMz, set.ShowObservedMz, set.ShowDuplicateIons, set.ShowFullScanMassError,
            set.LibMatchMirror, UseKoina, set.KoinaNCE, set.KoinaIntensityModel, set.KoinaRetentionTimeModel, _predictionCount);
    }

    protected override void Offer(LiveReportState state)
    {
        _spectrum = new LibraryMatchSpectrum(state.Document) 
        {
            ChosenAdduct = ChosenAdduct, ChosenSpectrum = ChosenSpectrum, ChosenMirrorSpectrum = ChosenMirrorSpectrum,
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

    // The chromatograms the library has with the spectrum, when they are wanted
    private LibraryChromGroup? LoadChromatograms()
    {
        if (!HasSpectrumChoice || !Settings.Default.ShowLibraryChromatograms || _spectrum!.IsPrediction ||
            _spectrum.Status != LibraryMatchSpectrum.GraphStatus.Ok)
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
                LegendText = transition != null ? GraphNodeStyle.GetTitle(transition) : chromData.Mz.ToString("0.####", CultureInfo.CurrentCulture),
            });
        }
        foreach (double time in new[] { chromatograms.StartTime, chromatograms.EndTime }.Where(time => time > 0))
            plot.Add.VerticalLine(time, 1, ScottPlot.Colors.Black, ScottPlot.LinePattern.Dashed);
        plot.XLabel("Retention Time");
        plot.YLabel("Intensity");
        plot.Axes.Margins(bottom: 0);
        ShowLegendAbove(plot);
        ShowPlot();
    }

    /// <summary>
    /// Shows a spectrum matched elsewhere, such as a library entry that is not in the document, or the
    /// message for its status when it has none.
    /// </summary>
    public void ShowSpectrum(LibraryMatchSpectrum spectrum, string noSpectrumMessage)
    {
        _spectrum = spectrum;
        if (spectrum.Status == LibraryMatchSpectrum.GraphStatus.Ok)
            Draw(spectrum);
        else
            ShowMessage(noSpectrumMessage);
    }

    private void Draw(LibraryMatchSpectrum spectrum)
    {
        var plot = BeginPlot();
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
    private static void AddPeaks(ScottPlot.Plot plot, IReadOnlyList<LibraryMatchPeak> peaks, int direction)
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
        options.Add(OptionItem("Ranks", set.ShowRanks, value => set.ShowRanks = value));
        options.Add(OptionItem("Ion m/z Values", set.ShowIonMz, value => set.ShowIonMz = value));
        options.Add(OptionItem("Observed m/z Values", set.ShowObservedMz, value => set.ShowObservedMz = value));
        options.Add(OptionItem("Mass Error", set.ShowFullScanMassError, value => set.ShowFullScanMassError = value));
        options.Add(OptionItem("Duplicate Ions", set.ShowDuplicateIons, value => set.ShowDuplicateIons = value));
        if (HasSpectrumChoice)
        {
            if (_spectrum?.Spectrum?.LoadChromatogramData() != null)
                options.Add(OptionItem("Show Chromatograms", set.ShowLibraryChromatograms, value => set.ShowLibraryChromatograms = value));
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
            options.Add(OptionItem("Spectrum Properties", ShowSpectrumProperties, value =>
            {
                ShowSpectrumProperties = value;
                SpectrumChanged?.Invoke();
            }));
        }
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
