/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Ported from Sage (https://github.com/lazear/sage), crates/sage/src/isotopes.rs,
 * Copyright (c) 2022 Michael Lazear, MIT License (see THIRD-PARTY-NOTICES.txt).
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

namespace pwiz.Quasar.SageSharp
{
    /// <summary>
    /// Sage's approximate peptide isotope envelope: Poisson carbon-13 and sulfur-33/34 terms,
    /// convolved and normalized to the most abundant of the first three peaks.
    /// </summary>
    public static class Isotopes
    {
        private static readonly int[] FACTORIALS = { 1, 1, 2, 6 };

        /// <summary>The relative abundances of the M, M+1 and M+2 peaks.</summary>
        public static float[] PeptideIsotopes(int carbons, int sulfurs)
        {
            var c = CarbonIsotopes(carbons);
            var s = SulfurIsotopes(sulfurs);
            var convolved = Convolve(c, s);
            float max = Math.Max(Math.Max(convolved[0], convolved[1]), convolved[2]);
            for (int i = 0; i < convolved.Length; i++)
                convolved[i] /= max;
            return new[] { convolved[0], convolved[1], convolved[2] };
        }

        private static float[] Convolve(float[] a, float[] b)
        {
            return new[]
            {
                a[0] * b[0],
                a[0] * b[1] + a[1] * b[0],
                a[0] * b[2] + a[1] * b[1] + a[2] * b[0],
                a[0] * b[3] + a[1] * b[2] + a[2] * b[1] + a[3] * b[0]
            };
        }

        private static float[] CarbonIsotopes(int count)
        {
            float lambda = count * 0.011f;
            var c13 = new float[4];
            for (int k = 0; k < 4; k++)
                c13[k] = PowI(lambda, k) * MathF.Exp(-lambda) / FACTORIALS[k];
            return c13;
        }

        private static float[] SulfurIsotopes(int count)
        {
            float lambda33 = count * 0.0076f;
            float lambda35 = count * 0.044f;
            var s33 = new float[4];
            var s35 = new[]
            {
                PowI(lambda35, 0) * MathF.Exp(-lambda35),
                0.0f,
                PowI(lambda35, 1) * MathF.Exp(-lambda35),
                0.0f
            };
            for (int k = 0; k < 4; k++)
                s33[k] = PowI(lambda33, k) * MathF.Exp(-lambda33) / FACTORIALS[k];
            return Convolve(s33, s35);
        }

        /// <summary>Integer power by repeated squaring, the way LLVM's powi computes it.</summary>
        private static float PowI(float x, int n)
        {
            float result = 1.0f;
            while (true)
            {
                if ((n & 1) != 0)
                    result *= x;
                n >>= 1;
                if (n == 0)
                    return result;
                x *= x;
            }
        }
    }
}
