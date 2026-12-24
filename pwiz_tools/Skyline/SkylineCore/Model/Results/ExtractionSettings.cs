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

        /// <summary>Whether <see cref="GetWindow"/> is not the same at every retention time.</summary>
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

        /// <summary>Where to look for an ion of <paramref name="mz"/> in a spectrum at <paramref name="retentionTime"/> minutes.</summary>
        public abstract ExtractionWindow GetWindow(double mz, double retentionTime);
    }

    /// <param name="MzOffset">The distance from the ion's m/z to the center of the window</param>
    /// <param name="Width">The full width of the window</param>
    public readonly record struct ExtractionWindow(double MzOffset, double Width);

    /// <summary>Where an <see cref="ExtractionWindow"/> is for a particular ion.</summary>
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

        public override ExtractionWindow GetWindow(double mz, double retentionTime)
        {
            return new ExtractionWindow(0, _getWidth(mz));
        }
    }
}
