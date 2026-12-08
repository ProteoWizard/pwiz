/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2015 University of Washington - Seattle, WA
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
using System.Linq;
using pwiz.Common.Collections;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.SkylineAlgorithms.Quantification;

namespace pwiz.Skyline.Model.DocSettings.AbsoluteQuantification
{
    /// <summary>
    /// The regression fits a user can choose, with their names in documents and their labels.
    /// The fitting itself is in <see cref="CalibrationCurveFitting"/>.
    /// The class name of each instance is part of its audit log resource key
    /// (e.g. "SimpleRegressionFit_linear" in EnumNames.resx), so the subclasses keep their names.
    /// </summary>
    public abstract class RegressionFit : LabeledValues<string>
    {
        public static readonly RegressionFit NONE = new SimpleRegressionFit(@"none",
            ()=>QuantificationStrings.RegressionFit_NONE_None, points=>CalibrationCurve.NO_EXTERNAL_STANDARDS);

        public static readonly RegressionFit LINEAR = new SimpleRegressionFit(@"linear",
            () => QuantificationStrings.RegressionFit_LINEAR_Linear, CalibrationCurveFitting.FitLinear);

        public static readonly RegressionFit LINEAR_THROUGH_ZERO = new SimpleRegressionFit(@"linear_through_zero",
            () => QuantificationStrings.RegressionFit_LINEAR_THROUGH_ZERO_Linear_through_zero, CalibrationCurveFitting.FitLinearThroughZero);

        public static readonly RegressionFit QUADRATIC = new QuadraticFit();

        public static readonly RegressionFit BILINEAR = new BilinearRegressionFit();

        public static readonly RegressionFit LINEAR_IN_LOG_SPACE = new LinearInLogSpace();
        public static readonly ImmutableList<RegressionFit> All = ImmutableList<RegressionFit>.ValueOf(new[]
        {
            NONE, LINEAR_THROUGH_ZERO, LINEAR, BILINEAR, QUADRATIC, LINEAR_IN_LOG_SPACE
        });

        protected RegressionFit(string name, Func<string> getLabelFunc) : base(name, getLabelFunc)
        {
        }

        public CalibrationCurve Fit(IList<WeightedPoint> points)
        {
            return FitPoints(points);
        }

        public CalibrationCurveMetrics GetCalibrationCurveMetrics(IList<WeightedPoint> points)
        {
            return CalibrationCurveMetrics.FromCurve(Fit(points), points);
        }

        public override string ToString()
        {
            return Label;
        }

        protected abstract CalibrationCurve FitPoints(IList<WeightedPoint> points);

        private class SimpleRegressionFit : RegressionFit
        {
            private readonly Func<IList<WeightedPoint>, CalibrationCurve> _fitFunc;
            public SimpleRegressionFit(String name, Func<String> getLabelFunc, Func<IList<WeightedPoint>, CalibrationCurve> fitFunc) : base(name, getLabelFunc)
            {
                _fitFunc = fitFunc;
            }

            protected override CalibrationCurve FitPoints(IList<WeightedPoint> points)
            {
                return _fitFunc(points);
            }
        }

        public static RegressionFit Parse(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return NONE;
            }
            return All.FirstOrDefault(fit => fit.Name == name) ?? LINEAR;
        }

        private class QuadraticFit : RegressionFit
        {
            public QuadraticFit() : base(@"quadratic", () => QuantificationStrings.RegressionFit_QUADRATIC_Quadratic)
            {
                
            }

            protected override CalibrationCurve FitPoints(IList<WeightedPoint> points)
            {
                return CalibrationCurveFitting.FitQuadratic(points);
            }
        }

        private class LinearInLogSpace : RegressionFit
        {
            public LinearInLogSpace() : base(@"linear_in_log_space", () => AbsoluteQuantificationResources.LinearInLogSpace_Label_Linear_in_Log_Space)
            {
                
            }

            protected override CalibrationCurve FitPoints(IList<WeightedPoint> points)
            {
                return CalibrationCurveFitting.FitLinearInLogSpace(points);
            }
        }

    }
}
