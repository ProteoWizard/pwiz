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

using System;
using pwiz.Skyline.Model.DocSettings;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// How to extract the chromatograms of one MS level of a data file: where to look for the
    /// signal of an ion, and which of the points found there to use.
    /// </summary>
    public abstract class ExtractionSettings
    {
        public abstract ChromExtractor Extractor { get; }

        /// <summary>Whether mass errors are worth recording, which they are not in low resolution data.</summary>
        public abstract bool IsHighAccuracy { get; }

        /// <summary>Whether <see cref="GetWidth"/> or <see cref="CorrectMz"/> is not the same at every retention time.</summary>
        public virtual bool DependsOnRetentionTime
        {
            get { return false; }
        }

        /// <summary>The settings for one precursor, when they are not the same for all of them.</summary>
        public virtual ExtractionSettings ForPrecursor(SrmSettings settings, PeptideDocNode nodePep, TransitionGroupDocNode nodeGroup)
        {
            return this;
        }

        /// <summary>The settings for the precursors which do not have their own, or null when every precursor must.</summary>
        public virtual ExtractionSettings FileSettings
        {
            get { return this; }
        }

        /// <summary>
        /// The m/z that the window for an ion is centered on. It is not <paramref name="mz"/>, the one
        /// Skyline calculated, when a library says exactly which m/z its search tool looked for. The other
        /// methods here also take the calculated m/z.
        /// </summary>
        public virtual double GetTargetMz(double mz)
        {
            return mz;
        }

        /// <summary>
        /// The full width of the window around an ion of <paramref name="mz"/> that the corrected m/z
        /// values (<see cref="CorrectMz"/>) of a spectrum at <paramref name="retentionTime"/> minutes must be in.
        /// </summary>
        public abstract double GetWidth(double mz, double retentionTime);

        /// <summary>Whether <see cref="CorrectMz"/> changes anything.</summary>
        public virtual bool HasMzCorrection
        {
            get { return false; }
        }

        /// <summary>Whether a point exactly at the upper end of the window is in it, as one at the lower end always is.</summary>
        public virtual bool IncludesMaxMz
        {
            get { return false; }
        }

        /// <summary>The mass calibrated value of an m/z observed at <paramref name="retentionTime"/> minutes. Keeps the order of m/z values.</summary>
        public virtual double CorrectMz(double observedMz, double retentionTime)
        {
            return observedMz;
        }

        /// <summary>Whether a point at <paramref name="observedMz"/> is in the window of an ion of <paramref name="mz"/>.</summary>
        public bool IsInWindow(double mz, double observedMz, double retentionTime)
        {
            double halfWidth = GetWidth(mz, retentionTime) / 2;
            double targetMz = GetTargetMz(mz);
            double correctedMz = CorrectMz(observedMz, retentionTime);
            return correctedMz >= targetMz - halfWidth &&
                   (IncludesMaxMz ? correctedMz <= targetMz + halfWidth : correctedMz < targetMz + halfWidth);
        }

        /// <summary>
        /// Approximately which observed m/z values are in the window of an ion of <paramref name="mz"/>.
        /// <see cref="IsInWindow"/> decides whether a point is.
        /// </summary>
        public virtual ExtractionRange GetObservedRange(double mz, double retentionTime)
        {
            return new ExtractionRange(GetTargetMz(mz), GetWidth(mz, retentionTime));
        }
    }

    /// <summary>A range of observed m/z values that the intensity of an ion was extracted from.</summary>
    public readonly record struct ExtractionRange(double Center, double Width)
    {
        public double Min { get { return Center - Width / 2; } }
        public double Max { get { return Min + Width; } }

        public bool Contains(double mz)
        {
            return mz >= Min && mz < Max;
        }
    }

    /// <summary>
    /// Sums the intensities in a window centered on the ion's m/z, as the mass analyzer settings of
    /// <see cref="TransitionFullScan"/> do.
    /// </summary>
    public sealed class CenteredExtractionSettings : ExtractionSettings
    {
        private readonly Func<double, double> _getWidth;

        public CenteredExtractionSettings(Func<double, double> getWidth, bool isHighAccuracy)
        {
            _getWidth = getWidth;
            IsHighAccuracy = isHighAccuracy;
        }

        public override ChromExtractor Extractor
        {
            get { return ChromExtractor.summed; }
        }

        public override bool IsHighAccuracy { get; }

        public override double GetWidth(double mz, double retentionTime)
        {
            return _getWidth(mz);
        }
    }
}
