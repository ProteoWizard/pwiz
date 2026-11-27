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

using System.Globalization;
using System.Text;

namespace pwiz.Quasar.SageSharp
{
    /// <summary>
    /// Number text as Rust's <c>Display</c> writes it, so peptide strings (<c>M[+15.9949]</c>)
    /// match Sage's exactly: the shortest digits that round-trip, never in exponent notation.
    /// </summary>
    public static class RustFormat
    {
        /// <summary>A float as Rust's <c>{}</c> writes an f32.</summary>
        public static string Float(float value)
        {
            if (float.IsNaN(value))
                return @"NaN";
            if (float.IsInfinity(value))
                return value > 0 ? @"inf" : @"-inf";
            return ExpandExponent(value.ToString(@"R", CultureInfo.InvariantCulture));
        }

        /// <summary>A float as Rust's <c>{:+}</c> writes an f32: with a sign, also for zero, but none for NaN.</summary>
        public static string SignedFloat(float value)
        {
            var text = Float(value);
            return text.StartsWith('-') || float.IsNaN(value) ? text : @"+" + text;
        }

        /// <summary>A double as Rust's <c>{}</c> writes an f64.</summary>
        public static string Double(double value)
        {
            if (double.IsNaN(value))
                return @"NaN";
            if (double.IsInfinity(value))
                return value > 0 ? @"inf" : @"-inf";
            return ExpandExponent(value.ToString(@"R", CultureInfo.InvariantCulture));
        }

        /// <summary>Rewrites .NET's "1.5E-07" as "0.00000015", leaving plain decimals alone.</summary>
        private static string ExpandExponent(string text)
        {
            int e = text.IndexOfAny(new[] { 'E', 'e' });
            if (e < 0)
                return text;
            int exponent = int.Parse(text.Substring(e + 1), CultureInfo.InvariantCulture);
            string mantissa = text.Substring(0, e);
            bool negative = mantissa.StartsWith('-');
            if (negative)
                mantissa = mantissa.Substring(1);
            int point = mantissa.IndexOf('.');
            string digits = point < 0 ? mantissa : mantissa.Remove(point, 1);
            int newPoint = (point < 0 ? mantissa.Length : point) + exponent;

            var result = new StringBuilder();
            if (negative)
                result.Append('-');
            if (newPoint <= 0)
                result.Append(@"0.").Append('0', -newPoint).Append(digits);
            else if (newPoint >= digits.Length)
                result.Append(digits).Append('0', newPoint - digits.Length);
            else
                result.Append(digits, 0, newPoint).Append('.').Append(digits, newPoint, digits.Length - newPoint);
            return result.ToString();
        }
    }
}
