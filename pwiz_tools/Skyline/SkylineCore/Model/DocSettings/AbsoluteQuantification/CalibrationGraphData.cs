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

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using pwiz.Common.Collections;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAlgorithms.Quantification;

namespace pwiz.Skyline.Model.DocSettings.AbsoluteQuantification
{
    /// <summary>
    /// What the Calibration Curve graph shows for the selected peptide, with no drawing in it, so any
    /// user interface can draw it: a series of points per sample type, the fitted curve, the lines
    /// that place the selected replicate on it, the limits of detection and quantification, and the
    /// text in the corner. It makes the choices Skyline's calibration graph makes.
    /// </summary>
    public class CalibrationGraphData
    {
        // Points along the curve when it is not a straight line
        private const int CURVE_POINT_COUNT = 100;

        private CalibrationGraphData(string error)
        {
            Error = error;
            Series = ImmutableList<CalibrationSeries>.EMPTY;
            CurvePoints = ImmutableList<PointF>.EMPTY;
            SelectionLines = ImmutableList<CalibrationLine>.EMPTY;
            LabelLines = ImmutableList<string>.EMPTY;
        }

        /// <summary>
        /// Why there is no graph: no results, or no peptide selected. Null when there is one.
        /// </summary>
        public string Error { get; private set; }

        /// <summary>The selected peptide, with its replicate or batch when the curve is fitted to one.</summary>
        public string Title { get; private set; }

        /// <summary>What the user must do for a curve to be fitted, shown under the title; or null.</summary>
        public string Message { get; private set; }

        public string XAxisTitle { get; private set; }
        public string YAxisTitle { get; private set; }
        public bool LogXAxis { get; private set; }
        public bool LogYAxis { get; private set; }

        public ImmutableList<CalibrationSeries> Series { get; private set; }

        /// <summary>The fitted curve, drawn through these points; empty when no curve is fitted.</summary>
        public ImmutableList<PointF> CurvePoints { get; private set; }

        /// <summary>The selected replicate's point, which an arrow points at; or null.</summary>
        public PointF? SelectedPoint { get; private set; }

        /// <summary>The lines from the selected replicate's point to the axes or the curve.</summary>
        public ImmutableList<CalibrationLine> SelectionLines { get; private set; }

        public double? LimitOfDetection { get; private set; }
        public double? LimitOfQuantification { get; private set; }

        /// <summary>The range of Y the lines of the limits run over.</summary>
        public double MinY { get; private set; }
        public double MaxY { get; private set; }

        /// <summary>The text in the top left corner: the equation, R squared, weighting and so on.</summary>
        public ImmutableList<string> LabelLines { get; private set; }

        /// <summary>
        /// The calibration graph of the peptide at or above the selection, with the selected replicate
        /// placed on it.
        /// </summary>
        public static CalibrationGraphData Create(SrmDocument document, IdentityPath selectedPath, int selectedReplicateIndex,
                                                  CalibrationCurveOptions options)
        {
            if (!document.Settings.HasResults)
                return new CalibrationGraphData(QuantificationStrings.CalibrationForm_DisplayCalibrationCurve_No_results_available);
            var idPeptideDocNode = GetSelectedPeptide(document, selectedPath);
            if (idPeptideDocNode == null)
            {
                return new CalibrationGraphData(Helpers.PeptideToMoleculeTextMapper.Translate(
                    QuantificationStrings.CalibrationForm_DisplayCalibrationCurve_Select_a_peptide_to_see_its_calibration_curve,
                    document.DocumentType));
            }
            var curveFitter = CalibrationCurveFitter.GetCalibrationCurveFitter(document, idPeptideDocNode);
            if (curveFitter.IsEnableSingleBatch && options.SingleBatch && selectedReplicateIndex >= 0)
                curveFitter.SingleBatchReplicateIndex = selectedReplicateIndex;
            var data = new CalibrationGraphData(null);
            data.Calculate(document, curveFitter, selectedPath, selectedReplicateIndex, options);
            return data;
        }

        private static IdPeptideDocNode GetSelectedPeptide(SrmDocument document, IdentityPath selectedPath)
        {
            if (selectedPath == null || selectedPath.Length < 2)
                return null;
            if (!(selectedPath.GetIdentity(0) is PeptideGroup peptideGroup))
                return null;
            if (!(document.FindNode(selectedPath.GetPathTo(1)) is PeptideDocNode peptide))
                return null;
            return new IdPeptideDocNode(peptideGroup, peptide);
        }

        private void Calculate(SrmDocument document, CalibrationCurveFitter curveFitter, IdentityPath selectedPath,
                               int selectedReplicateIndex, CalibrationCurveOptions options)
        {
            var docType = document.DocumentType;
            Title = GetTitle(document, curveFitter);
            Message = GetMessage(curveFitter, docType);
            LogXAxis = options.LogXAxis;
            LogYAxis = options.LogYAxis;
            bool logPlot = LogXAxis || LogYAxis;
            XAxisTitle = curveFitter.GetXAxisTitle();
            YAxisTitle = curveFitter.GetYAxisTitle();
            curveFitter.GetCalibrationCurveAndMetrics(out var calibrationCurve, out var metrics);
            var figuresOfMerit = curveFitter.GetFiguresOfMerit(calibrationCurve);

            double minX = double.MaxValue, maxX = double.MinValue;
            double minY = double.MaxValue, maxY = double.MinValue;
            var mainPeptideQuantifier = curveFitter.PeptideQuantifier;
            var series = new List<CalibrationSeries>();
            foreach (var sampleType in SampleType.ListSampleTypes().Where(options.DisplaySampleType))
            {
                var samplePeptideQuantifier = curveFitter.GetPeptideQuantifier(sampleType);
                var included = new List<CalibrationGraphPoint>();
                var excluded = new List<CalibrationGraphPoint>();
                foreach (var calibrationPoint in curveFitter.EnumerateCalibrationPoints())
                {
                    if (!Equals(sampleType, curveFitter.GetSampleType(calibrationPoint)))
                        continue;
                    var normalizedArea = curveFitter.GetAnnotatedNormalizedPeakArea(calibrationPoint);
                    double? xCalculated = curveFitter.GetCalculatedXValue(calibrationCurve, calibrationPoint);
                    double? x = curveFitter.GetSpecifiedXValue(calibrationPoint) ?? xCalculated;
                    if (normalizedArea == null || !x.HasValue)
                        continue;
                    bool isIncluded = normalizedArea.Strict != null;
                    if (isIncluded && sampleType.AllowExclude && calibrationPoint.LabelType == null &&
                        samplePeptideQuantifier.PeptideDocNode.IsExcludeFromCalibration(calibrationPoint.ReplicateIndex))
                    {
                        isIncluded = false;
                    }
                    (isIncluded ? included : excluded).Add(new CalibrationGraphPoint(x.Value, normalizedArea.Raw, calibrationPoint));

                    if (!IsNumber(x) || !IsNumber(normalizedArea.Raw))
                        continue;
                    if (!logPlot || x.Value > 0)
                        minX = Math.Min(minX, x.Value);
                    if (!logPlot || normalizedArea.Raw > 0)
                        minY = Math.Min(minY, normalizedArea.Raw);
                    maxX = Math.Max(maxX, x.Value);
                    if (IsNumber(xCalculated))
                    {
                        maxX = Math.Max(maxX, xCalculated.Value);
                        if (!logPlot || xCalculated.Value > 0)
                            minX = Math.Min(minX, xCalculated.Value);
                    }
                    maxY = Math.Max(maxY, normalizedArea.Raw);
                }
                string label = sampleType.ToString();
                if (!ReferenceEquals(samplePeptideQuantifier, mainPeptideQuantifier))
                    label = string.Format(@"{0} ({1})", label, samplePeptideQuantifier.PeptideDocNode.ModifiedSequenceDisplay);
                if (included.Any())
                    series.Add(new CalibrationSeries(label, sampleType, false, included));
                if (excluded.Any())
                    series.Add(new CalibrationSeries(included.Any() ? null : label, sampleType, true, excluded));
            }
            Series = ImmutableList.ValueOf(series);

            var labelLines = new List<string>();
            var regressionFit = document.Settings.PeptideSettings.Quantification.RegressionFit;
            if (regressionFit != RegressionFit.NONE)
            {
                if (minX <= maxX)
                {
                    CurvePoints = ImmutableList.ValueOf(GetCurvePoints(calibrationCurve, regressionFit, logPlot, ref minX, maxX));
                    if (CurvePoints.Count > 0)
                        maxY = Math.Max(maxY, CurvePoints.Max(point => point.Y));
                }
                labelLines.Add(metrics.ToString());
                if (metrics.RSquared.HasValue)
                    labelLines.Add(CalibrationCurveMetrics.RSquaredDisplayText(metrics.RSquared.Value));
                if (!Equals(curveFitter.QuantificationSettings.RegressionWeighting, RegressionWeighting.NONE))
                {
                    labelLines.Add(string.Format(@"{0}: {1}", QuantificationStrings.Weighting,
                        curveFitter.QuantificationSettings.RegressionWeighting));
                }
                if (options.ShowFiguresOfMerit)
                {
                    string strFiguresOfMerit = figuresOfMerit.ToString();
                    if (!string.IsNullOrEmpty(strFiguresOfMerit))
                        labelLines.Add(strFiguresOfMerit);
                }
            }

            if (options.ShowSelection && selectedReplicateIndex >= 0)
                AddSelection(curveFitter, calibrationCurve, selectedPath, selectedReplicateIndex, minX, maxX, minY, labelLines);

            if (options.ShowFiguresOfMerit)
            {
                if (IsNumber(figuresOfMerit.LimitOfDetection))
                    LimitOfDetection = figuresOfMerit.LimitOfDetection;
                if (IsNumber(figuresOfMerit.LimitOfQuantification))
                    LimitOfQuantification = figuresOfMerit.LimitOfQuantification;
            }
            MinY = minY;
            MaxY = maxY;
            LabelLines = ImmutableList.ValueOf(labelLines);
        }

        private static string GetTitle(SrmDocument document, CalibrationCurveFitter curveFitter)
        {
            string title = curveFitter.PeptideQuantifier.PeptideDocNode.ModifiedSequenceDisplay;
            var chromatograms = document.Settings.MeasuredResults.Chromatograms;
            if (curveFitter.SingleBatchReplicateIndex.HasValue)
            {
                var chromatogramSet = chromatograms[curveFitter.SingleBatchReplicateIndex.Value];
                return TextUtil.SpaceSeparate(title, string.IsNullOrEmpty(chromatogramSet.BatchName)
                    ? string.Format(QuantificationStrings.CalibrationForm_GetFormTitle__Replicate___0__, chromatogramSet.Name)
                    : string.Format(QuantificationStrings.CalibrationForm_GetFormTitle__Batch___0__, chromatogramSet.BatchName));
            }
            if (chromatograms.Select(c => c.BatchName).Distinct().Count() > 1)
                return TextUtil.SpaceSeparate(title, QuantificationStrings.CalibrationForm_GetFormTitle__All_Replicates_);
            return title;
        }

        private static string GetMessage(CalibrationCurveFitter curveFitter, SrmDocument.DOCUMENT_TYPE docType)
        {
            var quantifier = curveFitter.PeptideQuantifier;
            if (quantifier.QuantificationSettings.RegressionFit != RegressionFit.NONE)
            {
                return curveFitter.GetStandardConcentrations().Any()
                    ? null
                    : QuantificationStrings.CalibrationForm_DisplayCalibrationCurve_To_fit_a_calibration_curve__set_the_Sample_Type_of_some_replicates_to_Standard__and_specify_their_concentration_;
            }
            if (!(quantifier.NormalizationMethod is NormalizationMethod.RatioToLabel))
            {
                return Helpers.PeptideToMoleculeTextMapper.Translate(
                    QuantificationStrings.CalibrationForm_DisplayCalibrationCurve_Use_the_Quantification_tab_on_the_Peptide_Settings_dialog_to_control_the_conversion_of_peak_areas_to_concentrations_,
                    docType);
            }
            var peptide = quantifier.PeptideDocNode;
            if (peptide.InternalStandardConcentration.HasValue)
                return null;
            return Helpers.PeptideToMoleculeTextMapper.Format(
                QuantificationStrings.CalibrationForm_DisplayCalibrationCurve_To_convert_peak_area_ratios_to_concentrations__specify_the_internal_standard_concentration_for__0__,
                docType, peptide);
        }

        private static List<PointF> GetCurvePoints(CalibrationCurve calibrationCurve, RegressionFit regressionFit, bool logPlot,
                                                   ref double minX, double maxX)
        {
            int pointCount = CURVE_POINT_COUNT;
            if (!logPlot && regressionFit != RegressionFit.LINEAR_IN_LOG_SPACE)
            {
                if (regressionFit == RegressionFit.LINEAR_THROUGH_ZERO)
                    minX = Math.Min(0, minX);
                if (regressionFit != RegressionFit.QUADRATIC)
                    pointCount = 2;
            }
            double[] xValues = calibrationCurve is CalibrationCurve.Bilinear bilinear
                ? new[] { minX, bilinear.TurningPoint, maxX }
                : new[] { minX, maxX };
            Array.Sort(xValues);

            var points = new List<PointF>();
            for (int iRange = 0; iRange < xValues.Length - 1; iRange++)
            {
                double rangeMin = xValues[iRange];
                double rangeMax = xValues[iRange + 1];
                for (int i = 0; i < pointCount; i++)
                {
                    double x = logPlot
                        ? Math.Exp((Math.Log(rangeMin) * (pointCount - 1 - i) + Math.Log(rangeMax) * i) / (pointCount - 1))
                        : (rangeMin * (pointCount - 1 - i) + rangeMax * i) / (pointCount - 1);
                    points.Add(new PointF((float)x, (float)calibrationCurve.GetY(x)));
                }
            }
            return points;
        }

        private void AddSelection(CalibrationCurveFitter curveFitter, CalibrationCurve calibrationCurve, IdentityPath selectedPath,
                                  int selectedReplicateIndex, double minX, double maxX, double minY, List<string> labelLines)
        {
            CalibrationPoint selection;
            if (curveFitter.IsotopologResponseCurve)
            {
                var labelType = selectedPath.Length >= 3 && selectedPath.GetIdentity(2) is TransitionGroup transitionGroup
                    ? transitionGroup.LabelType
                    : null;
                if (labelType == null)
                    return;
                selection = new CalibrationPoint(selectedReplicateIndex, labelType);
            }
            else
            {
                selection = new CalibrationPoint(selectedReplicateIndex, null);
            }

            var ySelected = curveFitter.GetAnnotatedNormalizedPeakArea(selection);
            if (!IsNumber(ySelected?.Raw))
                return;
            double y = ySelected.Raw;
            double? xSelected = calibrationCurve.GetX(y);
            double? xSpecified = curveFitter.GetSpecifiedXValue(selection);
            var lines = new List<CalibrationLine>();
            if (IsNumber(xSelected))
            {
                SelectedPoint = new PointF((float)xSelected.Value, (float)y);
                lines.Add(new CalibrationLine(xSelected.Value, y, xSelected.Value, LogYAxis ? minY / 10 : 0));
                if (IsNumber(xSpecified))
                    lines.Add(new CalibrationLine(xSpecified.Value, y, xSelected.Value, y));
            }
            else if (IsNumber(xSpecified))
            {
                // The observed intensity does not map back onto the curve, so point at the concentration given
                SelectedPoint = new PointF((float)xSpecified.Value, (float)y);
            }
            else
            {
                lines.Add(new CalibrationLine(minX, y, maxX, y));
            }
            SelectionLines = ImmutableList.ValueOf(lines);

            AnnotatedDouble calculatedConcentration = curveFitter.IsotopologResponseCurve
                ? AnnotatedDouble.Of(curveFitter.GetCalculatedConcentration(calibrationCurve, selection))
                : curveFitter.GetPeptideQuantificationResult(selectedReplicateIndex)?.CalculatedConcentration;
            if (calculatedConcentration != null)
            {
                labelLines.Add(string.Format(@"{0} = {1}", QuantificationStrings.Calculated_Concentration,
                    QuantificationResult.FormatCalculatedConcentration(calculatedConcentration, curveFitter.QuantificationSettings.Units)));
            }
            else if (ySelected.Message != null)
            {
                labelLines.Add(ySelected.Message);
            }
        }

        private static bool IsNumber(double? value)
        {
            return value.HasValue && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value);
        }
    }

    /// <summary>The points of one sample type, either those the curve is fitted to or those left out.</summary>
    public class CalibrationSeries
    {
        public CalibrationSeries(string label, SampleType sampleType, bool isExcluded, IEnumerable<CalibrationGraphPoint> points)
        {
            Label = label;
            SampleType = sampleType;
            IsExcluded = isExcluded;
            Points = ImmutableList.ValueOf(points);
        }

        /// <summary>The legend's name for the series, or null for none.</summary>
        public string Label { get; }
        public SampleType SampleType { get; }
        public Color Color => SampleType.Color;

        /// <summary>Points excluded from the fit, or that cannot be quantified, which are drawn hollow.</summary>
        public bool IsExcluded { get; }
        public ImmutableList<CalibrationGraphPoint> Points { get; }
    }

    /// <summary>A replicate's (or isotopologue's) concentration and normalized area.</summary>
    public class CalibrationGraphPoint
    {
        public CalibrationGraphPoint(double x, double y, CalibrationPoint calibrationPoint)
        {
            X = x;
            Y = y;
            CalibrationPoint = calibrationPoint;
        }

        public double X { get; }
        public double Y { get; }
        public CalibrationPoint CalibrationPoint { get; }
    }

    /// <summary>A straight line between two points in data units.</summary>
    public class CalibrationLine
    {
        public CalibrationLine(double x1, double y1, double x2, double y2)
        {
            X1 = x1;
            Y1 = y1;
            X2 = x2;
            Y2 = y2;
        }

        public double X1 { get; }
        public double Y1 { get; }
        public double X2 { get; }
        public double Y2 { get; }
    }
}
