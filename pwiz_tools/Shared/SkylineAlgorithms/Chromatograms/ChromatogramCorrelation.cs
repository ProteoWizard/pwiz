/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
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

namespace pwiz.SkylineAlgorithms.Chromatograms
{
    /// <summary>
    /// A straight line through the points of two chromatograms plotted against each other, as
    /// RelEx (MacCoss et al., Anal. Chem. 2003, 75, 6912) relates a peptide's chromatogram to that
    /// of its isotope-labeled standard. The fit allows for equal errors in both coordinates, so
    /// the line is the principal axis of the 2x2 covariance matrix of the points, and swapping the
    /// chromatograms gives the reciprocal slope. With the sample plotted against the reference,
    /// the slope is their background-subtracted intensity ratio, the intercept comes from their
    /// backgrounds, and the correlation coefficient says how alike their shapes are.
    /// </summary>
    public class ChromatogramCorrelation
    {
        public ChromatogramCorrelation(double slope, double intercept, double correlationCoefficient, int pointCount)
        {
            Slope = slope;
            Intercept = intercept;
            CorrelationCoefficient = correlationCoefficient;
            PointCount = pointCount;
        }

        public double Slope { get; }
        public double Intercept { get; }
        /// <summary>Pearson's r of the points</summary>
        public double CorrelationCoefficient { get; }
        public int PointCount { get; }

        /// <summary>
        /// Fits y (the sample) against x (the reference). Null with fewer than 3 points, or when
        /// either chromatogram is flat.
        /// </summary>
        public static ChromatogramCorrelation Fit(IList<double> x, IList<double> y)
        {
            if (x.Count != y.Count)
            {
                throw new ArgumentException(@"x and y must have the same number of points");
            }
            int n = x.Count;
            if (n < 3)
            {
                return null;
            }
            double meanX = 0, meanY = 0;
            for (int i = 0; i < n; i++)
            {
                meanX += x[i];
                meanY += y[i];
            }
            meanX /= n;
            meanY /= n;
            // The covariance matrix [[sxx, sxy], [sxy, syy]] (times n)
            double sxx = 0, syy = 0, sxy = 0;
            for (int i = 0; i < n; i++)
            {
                double dx = x[i] - meanX;
                double dy = y[i] - meanY;
                sxx += dx * dx;
                syy += dy * dy;
                sxy += dx * dy;
            }
            if (sxx <= 0 || syy <= 0)
            {
                return null;
            }
            double slope;
            if (sxy == 0)
            {
                slope = 0;
            }
            else
            {
                // The direction of the eigenvector with the larger eigenvalue: the line that
                // minimizes the sum of squared perpendicular distances to the points
                double difference = syy - sxx;
                slope = (difference + Math.Sqrt(difference * difference + 4 * sxy * sxy)) / (2 * sxy);
            }
            return new ChromatogramCorrelation(slope, meanY - slope * meanX, sxy / Math.Sqrt(sxx * syy), n);
        }
    }
}
