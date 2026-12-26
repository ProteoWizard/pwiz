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

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Graphs;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Edit Collision Energy Equation, as Skyline's EditCEDlg: the name, the slope and intercept for each precursor
/// charge, and the step size and count of an optimization. Use Results fills the lines from the best collision
/// energies of the document's collision energy optimization replicates, and Show Graph shows them in a
/// <see cref="GraphRegression"/>. Closes with the regression, or null when cancelled.
/// </summary>
internal sealed class EditCEDlg : Window
{
    private readonly SrmDocument _document;
    private readonly CollisionEnergyRegression? _regression;
    private readonly IReadOnlyList<CollisionEnergyRegression> _existing;
    private readonly TextBox _name = new() { MinWidth = 240 };
    private readonly EditableGrid _lines = new(new[]
    {
        new EditableGridColumn("Charge"),
        new EditableGridColumn("Slope"),
        new EditableGridColumn("Intercept"),
    }) { Height = 130, Width = 300 };
    private readonly TextBox _stepSize = new() { Width = 70 };
    private readonly TextBox _stepCount = new() { Width = 70 };

    public EditCEDlg(SrmDocument document, CollisionEnergyRegression? regression, IReadOnlyList<CollisionEnergyRegression> existing)
    {
        _document = document;
        _regression = regression;
        _existing = existing;
        Title = "Edit Collision Energy Equation";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        if (regression == null)
        {
            _stepSize.Text = CollisionEnergyRegression.DEFAULT_STEP_SIZE.ToString(CultureInfo.CurrentCulture);
            _stepCount.Text = CollisionEnergyRegression.DEFAULT_STEP_COUNT.ToString(CultureInfo.CurrentCulture);
        }
        else
        {
            _name.Text = regression.Name;
            _lines.SetRows(regression.Conversions.Select(line => (IReadOnlyList<string>)new[]
            {
                line.Charge.ToString(CultureInfo.CurrentCulture),
                line.Slope.ToString(CultureInfo.CurrentCulture),
                line.Intercept.ToString(CultureInfo.CurrentCulture),
            }));
            _stepSize.Text = regression.StepSize.ToString(CultureInfo.CurrentCulture);
            _stepCount.Text = regression.StepCount.ToString(CultureInfo.CurrentCulture);
        }

        // As EditCEDlg: the results can make a regression only when a replicate optimized collision energy
        bool hasOptimization = document.Settings.HasResults &&
                               document.Settings.MeasuredResults.Chromatograms.Any(chrom => chrom.OptimizationFunction is CollisionEnergyRegression);
        var useResults = new Button { Content = "Use Results", IsEnabled = hasOptimization };
        useResults.Click += (_, _) => UseCurrentData();
        var showGraph = new Button { Content = "Show Graph...", IsEnabled = hasOptimization };
        showGraph.Click += (_, _) => ShowGraph();

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock { Text = "Name:" });
        fields.Children.Add(_name);
        fields.Children.Add(new TextBlock { Text = "Regression parameters:", Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(_lines);
        var resultButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        resultButtons.Children.Add(useResults);
        resultButtons.Children.Add(showGraph);
        fields.Children.Add(resultButtons);
        fields.Children.Add(new TextBlock { Text = "Optimization:", Margin = new Thickness(0, 6, 0, 0) });
        var steps = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        steps.Children.Add(Field("Step size:", _stepSize));
        steps.Children.Add(Field("Step count:", _stepCount));
        fields.Children.Add(steps);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(fields);
        Content = panel;
    }

    private static Control Field(string label, Control control)
    {
        var field = new StackPanel { Spacing = 2 };
        field.Children.Add(new TextBlock { Text = label });
        control.HorizontalAlignment = HorizontalAlignment.Left;
        field.Children.Add(control);
        return field;
    }

    /// <summary>
    /// The data of each precursor charge of the optimization replicates, as EditCEDlg.GetRegressionDatas, or null
    /// after saying the results are not yet loaded.
    /// </summary>
    private AdductMap<CERegressionData>? GetRegressionDatas()
    {
        if (!_document.Settings.HasResults)
            return null;
        if (!_document.Settings.MeasuredResults.IsLoaded)
        {
            _ = MessageDialog.ShowAsync(this, "Measured results must be completely loaded before they can be used to create a collision energy regression.", MainWindow.AppName);
            return null;
        }
        return CERegressionData.FromDocument(_document, _regression ?? _document.Settings.TransitionSettings.Prediction.CollisionEnergy);
    }

    /// <summary>Use Results, as EditCEDlg.UseCurrentData: a line for each charge the results have enough precursors of.</summary>
    private void UseCurrentData()
    {
        var arrayData = GetRegressionDatas();
        if (arrayData == null)
            return;
        var rows = new List<IReadOnlyList<string>>();
        foreach (var charge in arrayData.Keys)
        {
            var line = arrayData[charge]?.RegressionLine;
            if (line == null)
                continue;
            rows.Add(new[]
            {
                charge.AdductCharge.ToString(CultureInfo.CurrentCulture),
                line.Slope.ToString(@"F04", CultureInfo.CurrentCulture),
                line.Intercept.ToString(@"F04", CultureInfo.CurrentCulture),
            });
        }
        if (rows.Count == 0)
        {
            _ = MessageDialog.ShowAsync(this, "Insufficient data found to calculate a new regression.", MainWindow.AppName);
            return;
        }
        _lines.SetRows(rows);
    }

    /// <summary>Show Graph, as EditCEDlg.ShowGraph: the best collision energy of each precursor against its m/z, for each charge.</summary>
    private void ShowGraph()
    {
        var arrayData = GetRegressionDatas();
        if (arrayData == null)
            return;
        var graphDatas = new List<GraphRegression.Data>();
        foreach (var charge in arrayData.Keys)
        {
            var regressionData = arrayData[charge];
            if (regressionData == null)
                continue;
            graphDatas.Add(new GraphRegression.Data(
                string.Format(CultureInfo.CurrentCulture, "Collision Energy Regression Charge {0}", charge),
                "Precursor m/z", "Collision Energy",
                regressionData.PrecursorMzValues, regressionData.BestValues,
                regressionData.RegressionLine, regressionData.RegressionLineSetting));
        }
        new GraphRegression(graphDatas).ShowDialog(this);
    }

    /// <summary>As EditCEDlg.OkDialog.</summary>
    private void OkDialog()
    {
        string name = (_name.Text ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            ShowError("Name cannot be empty.", _name);
            return;
        }
        if (_existing.Any(regression => !ReferenceEquals(_regression, regression) && Equals(name, regression.Name)))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "The collision energy regression '{0}' already exists.", name), _name);
            return;
        }
        var conversions = new List<ChargeRegressionLine>();
        foreach (var row in _lines.Rows)
        {
            if (!int.TryParse(row[0].Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out int charge))
            {
                ShowError(string.Format(CultureInfo.CurrentCulture, "The entry {0} is not valid.", row[0]), _lines);
                return;
            }
            if (charge <= 0 || charge > 5)
            {
                ShowError(string.Format(CultureInfo.CurrentCulture, "The entry {0} is not a valid charge. Precursor charges must be between 1 and 5.", charge), _lines);
                return;
            }
            if (!TryParseDouble(row[1], out double slope) || !TryParseDouble(row[2], out double intercept))
                return;
            conversions.Add(new ChargeRegressionLine(charge, slope, intercept));
        }
        if (conversions.Count == 0)
        {
            ShowError("Collision energy regressions require at least one regression function.", _lines);
            return;
        }
        if (!double.TryParse(_stepSize.Text?.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out double stepSize) ||
            stepSize < CollisionEnergyRegression.MIN_STEP_SIZE || stepSize > CollisionEnergyRegression.MAX_STEP_SIZE)
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "Step size must be a decimal value between {0} and {1}.",
                CollisionEnergyRegression.MIN_STEP_SIZE, CollisionEnergyRegression.MAX_STEP_SIZE), _stepSize);
            return;
        }
        if (!int.TryParse(_stepCount.Text?.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out int stepCount) ||
            stepCount < OptimizableRegression.MIN_OPT_STEP_COUNT || stepCount > OptimizableRegression.MAX_OPT_STEP_COUNT)
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "Step count must be an integer value between {0} and {1}.",
                OptimizableRegression.MIN_OPT_STEP_COUNT, OptimizableRegression.MAX_OPT_STEP_COUNT), _stepCount);
            return;
        }
        Close(new CollisionEnergyRegression(name, conversions, stepSize, stepCount));
    }

    private bool TryParseDouble(string text, out double value)
    {
        if (double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out value))
            return true;
        ShowError(string.Format(CultureInfo.CurrentCulture, "The entry {0} is not valid.", text), _lines);
        return false;
    }

    private void ShowError(string message, Control control)
    {
        control.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }
}
