/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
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
using System.Linq;

namespace pwiz.Quasar.Core.Elution
{
    /// <summary>
    /// The variance of one trace point, from counting statistics plus a baseline term. If a point's
    /// intensity is g times an ion count N with N Poisson, its variance is g^2 E[N] = g * E[intensity],
    /// where g is the intensity per ion (1 for values already in ions). The baseline variance covers
    /// what counting does not: electronic noise and unresolved chemical background.
    /// </summary>
    /// <remarks>
    /// Quasar's traces are ion rates (ions per second), and each scan counts its ions over its own
    /// injection time, its exposure s. A model with exposures (<see cref="WithExposure"/>) applies the
    /// counting model to the scan's count, rate x s, and converts back to rate units:
    /// var(rate) = (g * E[rate] * s + b) / s^2. With every exposure 1 this is the model without
    /// exposures. The per-run part (g, b) is shared by every window; the exposures belong to one
    /// scan axis, so each window (and the MS1 scans) gets its own model from <see cref="WithExposure"/>.
    /// </remarks>
    public sealed class NoiseModel
    {
        private readonly double[] _exposure;

        public NoiseModel(double intensityPerIon, double baselineVariance)
            : this(intensityPerIon, baselineVariance, null)
        {
        }

        private NoiseModel(double intensityPerIon, double baselineVariance, double[] exposure)
        {
            if (!(intensityPerIon >= 0.0) || double.IsInfinity(intensityPerIon))
                throw new ArgumentOutOfRangeException(nameof(intensityPerIon));
            if (!(baselineVariance > 0.0) || double.IsInfinity(baselineVariance))
                throw new ArgumentOutOfRangeException(nameof(baselineVariance));
            IntensityPerIon = intensityPerIon;
            BaselineVariance = baselineVariance;
            _exposure = exposure;
        }

        /// <summary>Intensity units per detected ion: 1 for values in ions (or ion rates with exposures).</summary>
        public double IntensityPerIon { get; }

        /// <summary>Variance of a count with no signal, in intensity units squared (ions squared). Always positive.</summary>
        public double BaselineVariance { get; }

        /// <summary>Each scan's exposure (injection time, s) on the axis this model serves, or null when it has none.</summary>
        public IReadOnlyList<double> Exposure => _exposure;

        /// <summary>
        /// This model for the scan axis whose scans have <paramref name="exposure"/>: each scan's
        /// injection time in seconds (1 for a scan without one). Null gives the model without exposures.
        /// </summary>
        public NoiseModel WithExposure(double[] exposure)
        {
            if (exposure != null && !exposure.All(s => s > 0.0 && !double.IsInfinity(s)))
                throw new ArgumentOutOfRangeException(nameof(exposure));
            return new NoiseModel(IntensityPerIon, BaselineVariance, exposure);
        }

        /// <summary>The variance of a point whose expected value is <paramref name="expected"/>, with exposure 1.</summary>
        public double Variance(double expected)
        {
            return IntensityPerIon * Math.Max(0.0, expected) + BaselineVariance;
        }

        /// <summary>
        /// The variance of the point at <paramref name="scan"/> whose expected value (a rate) is
        /// <paramref name="expected"/>: (g * expected * s + b) / s^2 with s the scan's exposure, the
        /// counting variance of the ions it counted in rate units. Without exposures, as
        /// <see cref="Variance(double)"/>.
        /// </summary>
        public double Variance(double expected, int scan)
        {
            if (_exposure == null)
                return Variance(expected);
            double s = _exposure[scan];
            return (IntensityPerIon * Math.Max(0.0, expected) * s + BaselineVariance) / (s * s);
        }

        /// <summary>
        /// This model with every variance multiplied by <paramref name="factor"/>, for the per-run
        /// correction when weighted residuals of good fits do not have unit variance.
        /// </summary>
        public NoiseModel Scaled(double factor)
        {
            return new NoiseModel(IntensityPerIon * factor, BaselineVariance * factor, _exposure);
        }

        public override string ToString()
        {
            return $@"Noise[perIon={IntensityPerIon}, baselineVar={BaselineVariance}, exposures={_exposure?.Length ?? 0}]";
        }
    }
}
