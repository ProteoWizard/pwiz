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
using Pwiz.Graph;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.EditUI;
using pwiz.SkylineAvalonia.Reports;
using SkiaSharp;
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

    public LibraryMatchView()
    {
        FitYToVisibleCurves = true;
    }

    // As GraphSpectrum: the text size and line width of Spectrum Graph Properties
    protected override float FontSizeSetting => Settings.Default.SpectrumFontSize;

    protected override object? SettingsKey => (FontSizeSetting, Settings.Default.SpectrumLineWidth, ChosenAdduct, ChosenSpectrum);

    /// <summary>The precursor chosen for a peptide with several, or null for its first.</summary>
    public Adduct? ChosenAdduct { get; set; }

    /// <summary>The spectrum chosen, by its SpectrumDisplayInfo.Identity, or null for the best.</summary>
    public string? ChosenSpectrum { get; set; }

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
    private static string IonSettingsKey()
    {
        var set = Settings.Default;
        return string.Join(",", set.ShowAIons, set.ShowBIons, set.ShowCIons, set.ShowXIons, set.ShowYIons,
            set.ShowZIons, set.ShowZHIons, set.ShowZHHIons, set.ShowPrecursorIon, set.ShowSpecialIons,
            set.ShowFragmentIons, set.ShowCharge1, set.ShowCharge2, set.ShowCharge3, set.ShowCharge4,
            set.ShowRanks, set.ShowIonMz, set.ShowObservedMz, set.ShowDuplicateIons);
    }

    protected override void Offer(LiveReportState state)
    {
        _spectrum = new LibraryMatchSpectrum(state.Document) { ChosenAdduct = ChosenAdduct, ChosenSpectrum = ChosenSpectrum };
        _spectrum.Calculate(state.Selection.FirstOrDefault());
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
        }
        Draw(_spectrum);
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
        var unmatched = spectrum.Peaks.Where(peak => !peak.IsMatched).ToList();
        plot.Add.Plottable(new CurvePlot(ToPoints(unmatched))
        {
            IsSticks = true,
            Color = AvaloniaColor.FromRgb(128, 128, 128),
            LineWidth = Settings.Default.SpectrumLineWidth,
        });
        // The selected transition's peak is drawn last, on top
        foreach (var group in spectrum.Peaks.Where(peak => peak.IsMatched).GroupBy(peak => peak.Color)
                                     .OrderBy(group => group.Any(peak => peak.IsSelected)))
        {
            plot.Add.Plottable(new CurvePlot(ToPoints(group.ToList()))
            {
                IsSticks = true,
                Color = ToAvalonia(group.Key),
                // As SpectrumGraphItem, a matched peak a pixel wider than the rest
                LineWidth = Settings.Default.SpectrumLineWidth + 1,
            });
        }

        var labeled = spectrum.Peaks.Where(peak => peak.Label != null).ToList();
        var peaksByMz = labeled.GroupBy(peak => peak.Mz).ToDictionary(group => group.Key, group => group.First());
        plot.Add.Plottable(new PointLabelPlot(ToPoints(labeled), true,
            (mz, _) => peaksByMz.TryGetValue(mz, out var peak) ? peak.Label : null)
        {
            FontSize = LABEL_FONT_SIZE * Settings.Default.SpectrumFontSize / NORMAL_FONT_SIZE,
            Background = new SKColor(255, 255, 255, 180),
            ColorPoint = (mz, _) => peaksByMz.TryGetValue(mz, out var peak) ? ToSkia(peak.Color) : SKColors.Black,
        });

        plot.Title(spectrum.Title);
        plot.XLabel("m/z");
        plot.YLabel("Intensity");
        plot.Axes.Margins(bottom: 0);
        ShowPlot();
    }

    private static PlotPoints ToPoints(IReadOnlyCollection<LibraryMatchPeak> peaks) =>
        PlotPoints.CreateSorted(peaks.Select(peak => peak.Mz).ToArray(),
                                peaks.Select(peak => peak.Intensity).ToArray(), false);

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
        options.Add(OptionItem("Duplicate Ions", set.ShowDuplicateIons, value => set.ShowDuplicateIons = value));
    }

    protected override void WriteData(TextWriter writer)
    {
        if (_spectrum?.Status != LibraryMatchSpectrum.GraphStatus.Ok)
            return;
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
