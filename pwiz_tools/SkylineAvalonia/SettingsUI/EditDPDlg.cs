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
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.SkylineAvalonia.Graphs;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Edit Declustering Potential Equation, as Skyline's EditDPDlg: the slope and intercept, and the step size and count of an
/// optimization. Use Results fills the line from the best declustering potentials of the document's optimization replicates,
/// and Show Graph shows them in a <see cref="GraphRegression"/>. Closes with the regression, or null when cancelled.
/// </summary>
internal sealed class EditDPDlg : EditItemDlg
{
    private readonly SrmDocument _document;
    private readonly DeclusteringPotentialRegression? _regression;
    private readonly IReadOnlyList<DeclusteringPotentialRegression> _existing;
    private readonly TextBox _name = new() { Width = 240 };
    private readonly TextBox _slope = new() { Width = 100 };
    private readonly TextBox _intercept = new() { Width = 100 };
    private readonly TextBox _stepSize = new() { Width = 70 };
    private readonly TextBox _stepCount = new() { Width = 70 };

    public EditDPDlg(SrmDocument document, DeclusteringPotentialRegression? regression, IReadOnlyList<DeclusteringPotentialRegression> existing)
        : base("Edit Declustering Potential Equation")
    {
        _document = document;
        _regression = regression;
        _existing = existing;
        AddField("Name:", _name);
        AddField("Slope:", _slope);
        AddField("Intercept:", _intercept);
        bool hasOptimization = document.Settings.HasResults &&
                               document.Settings.MeasuredResults.Chromatograms.Any(chrom => chrom.OptimizationFunction is DeclusteringPotentialRegression);
        var useResults = new Button { Content = "Use Results", IsEnabled = hasOptimization };
        useResults.Click += (_, _) => UseCurrentData();
        var showGraph = new Button { Content = "Show Graph...", IsEnabled = hasOptimization };
        showGraph.Click += (_, _) => ShowGraph();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        buttons.Children.Add(useResults);
        buttons.Children.Add(showGraph);
        AddControl(buttons);
        AddField("Step size:", _stepSize);
        AddField("Step count:", _stepCount);

        _name.Text = regression?.Name;
        _slope.Text = regression?.Slope.ToString(CultureInfo.CurrentCulture);
        _intercept.Text = regression?.Intercept.ToString(CultureInfo.CurrentCulture);
        _stepSize.Text = (regression?.StepSize ?? DeclusteringPotentialRegression.DEFAULT_STEP_SIZE).ToString(CultureInfo.CurrentCulture);
        _stepCount.Text = (regression?.StepCount ?? DeclusteringPotentialRegression.DEFAULT_STEP_COUNT).ToString(CultureInfo.CurrentCulture);
    }

    // The data of the optimization replicates, or null after saying the results are not yet loaded
    private DPRegressionData? GetRegressionData()
    {
        if (!_document.Settings.MeasuredResults.IsLoaded)
        {
            _ = MessageDialog.ShowAsync(this, "Measured results must be completely loaded before they can be used to create a declustering potential regression.", MainWindow.AppName);
            return null;
        }
        return DPRegressionData.FromDocument(_document, _regression ?? _document.Settings.TransitionSettings.Prediction.DeclusteringPotential);
    }

    private void UseCurrentData()
    {
        var regressionData = GetRegressionData();
        if (regressionData == null)
            return;
        var line = regressionData.RegressionLine;
        if (line == null)
        {
            _ = MessageDialog.ShowAsync(this, "Insufficient data found to calculate a new regression.", MainWindow.AppName);
            return;
        }
        _slope.Text = line.Slope.ToString(@"F04", CultureInfo.CurrentCulture);
        _intercept.Text = line.Intercept.ToString(@"F04", CultureInfo.CurrentCulture);
    }

    private void ShowGraph()
    {
        var regressionData = GetRegressionData();
        if (regressionData == null)
            return;
        new GraphRegression(new[]
        {
            new GraphRegression.Data("Declustering Potential Regression", "Precursor m/z", "Declustering Potential",
                regressionData.PrecursorMzValues, regressionData.BestValues, regressionData.RegressionLine, regressionData.RegressionLineSetting)
        }).ShowDialog(this);
    }

    protected override void OkDialog()
    {
        if (!ValidateName(_name, out var name))
            return;
        if (_existing.Any(regression => !ReferenceEquals(_regression, regression) && Equals(name, regression.Name)))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "The declustering potential regression '{0}' already exists.", name), _name);
            return;
        }
        if (!ValidateDecimal(_slope, "Slope", null, null, out double slope) ||
            !ValidateDecimal(_intercept, "Intercept", null, null, out double intercept) ||
            !ValidateDecimal(_stepSize, "Step size", DeclusteringPotentialRegression.MIN_STEP_SIZE, DeclusteringPotentialRegression.MAX_STEP_SIZE, out double stepSize) ||
            !ValidateNumber(_stepCount, "Step count", OptimizableRegression.MIN_OPT_STEP_COUNT, OptimizableRegression.MAX_OPT_STEP_COUNT, out int stepCount))
        {
            return;
        }
        Close(new DeclusteringPotentialRegression(name, slope, intercept, stepSize, stepCount));
    }
}
