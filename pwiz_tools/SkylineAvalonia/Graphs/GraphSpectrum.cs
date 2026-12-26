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

using Avalonia.Controls;
using pwiz.CommonMsData;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Lib;
using pwiz.SkylineAvalonia.Reports;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// The Library Match view, as WinForms Skyline's GraphSpectrum: the library spectrum of the selection, under lists of
/// the precursors of a selected peptide and of the spectra which identify it, each shown when there is more than one.
/// </summary>
internal sealed class GraphSpectrum : DockPanel, ILiveReport, IGraphHost
{
    private const Avalonia.Layout.VerticalAlignment CENTER = Avalonia.Layout.VerticalAlignment.Center;

    private readonly LibraryMatchView _graph = new();
    private readonly WrapPanel _toolbar = new() { Margin = new Avalonia.Thickness(4, 2), IsVisible = false };
    private readonly StackPanel _precursorPanel;
    private readonly StackPanel _spectrumPanel;
    private readonly ComboBox _precursors = new() { MinWidth = 120, VerticalAlignment = CENTER };
    private readonly ComboBox _spectra = new() { MinWidth = 160, VerticalAlignment = CENTER };
    private bool _inUpdateControls;

    public GraphSpectrum()
    {
        _precursorPanel = LabeledPanel("Precursor:", _precursors);
        _spectrumPanel = LabeledPanel("Spectrum:", _spectra);
        _toolbar.Children.Add(_precursorPanel);
        _toolbar.Children.Add(_spectrumPanel);
        SetDock(_toolbar, Avalonia.Controls.Dock.Top);
        Children.Add(_toolbar);
        Children.Add(_graph);

        _graph.SpectrumChanged += UpdateControls;
        _precursors.SelectionChanged += (_, _) =>
        {
            if (_inUpdateControls || _precursors.SelectedIndex < 0)
                return;
            _graph.ChosenAdduct = _graph.Spectrum!.Precursors[_precursors.SelectedIndex].PrecursorAdduct;
            _graph.OnChoiceChanged();
        };
        _spectra.SelectionChanged += (_, _) =>
        {
            if (!_inUpdateControls && _spectra.SelectedIndex >= 0)
                ChooseSpectrum(_graph.Spectrum!.Spectra[_spectra.SelectedIndex]);
        };
    }

    private static StackPanel LabeledPanel(string label, ComboBox comboBox)
    {
        var panel = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6, IsVisible = false,
            Margin = new Avalonia.Thickness(0, 0, 10, 0)
        };
        panel.Children.Add(new TextBlock { Text = label, VerticalAlignment = CENTER });
        panel.Children.Add(comboBox);
        return panel;
    }

    /// <summary>The graph the spectrum is drawn in, whose events the window follows as any graph's.</summary>
    public GraphView Graph => _graph;

    /// <summary>The spectrum shown, or null when none is.</summary>
    public SpectrumDisplayInfo? SelectedSpectrum => _graph.Spectrum?.Spectrum;

    /// <summary>
    /// As GraphSpectrum.SelectSpectrum: shows the spectrum of a file and retention time, when it is one of those of
    /// the selection.
    /// </summary>
    public void SelectSpectrum(MsDataFileUri filePath, double retentionTime)
    {
        // The best spectrum is listed twice, and is chosen here as the one named by its replicate and time
        var spectrum = _graph.Spectrum?.Spectra.FirstOrDefault(s => !s.IsBest && Equals(s.FilePath, filePath) &&
            s.RetentionTime is { } time && Equals((float)time, (float)retentionTime));
        if (spectrum != null)
            ChooseSpectrum(spectrum);
    }

    private void ChooseSpectrum(SpectrumDisplayInfo spectrum)
    {
        _graph.ChosenSpectrum = spectrum.Identity;
        _graph.OnChoiceChanged();
    }

    public void Update(LiveReportState state) => _graph.Update(state);

    public void ShowMessage(string message) => _graph.ShowMessage(message);

    private void UpdateControls()
    {
        var spectrum = _graph.Spectrum!;
        _inUpdateControls = true;
        try
        {
            SetItems(_precursors, spectrum.Precursors.Select(precursor =>
                precursor.TransitionGroup.GetLabel(precursor.PrecursorMz.RawValue, null)).ToList(),
                spectrum.Precursors.IndexOf(spectrum.Precursor));
            SetItems(_spectra, spectrum.Spectra.Select(s => s.Identity).ToList(), spectrum.Spectra.IndexOf(spectrum.Spectrum));
        }
        finally
        {
            _inUpdateControls = false;
        }
        _precursorPanel.IsVisible = _precursors.ItemCount > 1;
        _spectrumPanel.IsVisible = _spectra.ItemCount > 1;
        _toolbar.IsVisible = _precursorPanel.IsVisible || _spectrumPanel.IsVisible;
    }

    private static void SetItems(ComboBox comboBox, IList<string> items, int selectedIndex)
    {
        if (!comboBox.Items.OfType<string>().SequenceEqual(items))
        {
            comboBox.Items.Clear();
            foreach (string item in items)
                comboBox.Items.Add(item);
        }
        comboBox.SelectedIndex = selectedIndex;
    }
}
