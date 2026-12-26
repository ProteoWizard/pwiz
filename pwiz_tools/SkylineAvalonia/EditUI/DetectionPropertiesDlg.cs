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
using Avalonia.Controls;
using Avalonia.Layout;
using pwiz.Skyline.Properties;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// The q value cutoff, replicate count and lines of the Detections graphs, as Skyline's DetectionToolbarProperties.
/// The targets counted and the Y axis units are chosen on the menu of the graphs.
/// </summary>
internal sealed class DetectionPropertiesDlg : ChartPropertyDlg
{
    private readonly TextBox _qValueCutoff = new()
    {
        Name = "txtQValueCustom", Width = 80, Text = Settings.Default.DetectionsQValueCutoff.ToString(CultureInfo.CurrentCulture)
    };
    private readonly NumericUpDown _replicateCount = new() { Name = "tbAtLeastN", Width = 120, Minimum = 1, Increment = 1, FormatString = "0" };
    private readonly CheckBox _showAtLeastN = new() { Content = "At least N replicates", IsChecked = Settings.Default.DetectionsShowAtLeastN };
    private readonly CheckBox _showSelection = new() { Content = "Selection", IsChecked = Settings.Default.DetectionsShowSelection };
    private readonly CheckBox _showMean = new() { Content = "Mean & Stdev", IsChecked = Settings.Default.DetectionsShowMean };
    private readonly CheckBox _showLegend = new() { Content = "Legend", IsChecked = Settings.Default.DetectionsShowLegend };

    /// <param name="replicateCount">The number of replicates of the document</param>
    public DetectionPropertiesDlg(int replicateCount) : base("Detection Plot Properties")
    {
        _replicateCount.Maximum = Math.Max(1, replicateCount);
        _replicateCount.Value = Math.Clamp(Settings.Default.DetectionsRepCount, 1, Math.Max(1, replicateCount));
        CreateContent(null, new[]
        {
            Field("Q value cutoff:", _qValueCutoff, new TextBlock()),
            new TextBlock { Text = "N replicates:" },
            _replicateCount,
            _showAtLeastN,
            _showSelection,
            _showMean,
            _showLegend,
        }, null);
        _replicateCount.HorizontalAlignment = HorizontalAlignment.Left;
    }

    protected override bool ValidateAndSaveLimits(double maxCv)
    {
        var qValueCutoff = ValidateLimit(_qValueCutoff, "Q value cutoff", 0, 1);
        if (qValueCutoff == null)
            return false;
        Settings.Default.DetectionsQValueCutoff = (float)qValueCutoff.Value;
        Settings.Default.DetectionsRepCount = (int)(_replicateCount.Value ?? 1);
        Settings.Default.DetectionsShowAtLeastN = _showAtLeastN.IsChecked == true;
        Settings.Default.DetectionsShowSelection = _showSelection.IsChecked == true;
        Settings.Default.DetectionsShowMean = _showMean.IsChecked == true;
        Settings.Default.DetectionsShowLegend = _showLegend.IsChecked == true;
        return true;
    }
}
