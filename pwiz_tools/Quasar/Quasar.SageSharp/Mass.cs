/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Ported from Sage (https://github.com/lazear/sage), crates/sage/src/mass.rs,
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
using System.Globalization;

namespace pwiz.Quasar.SageSharp
{
    /// <summary>
    /// Masses Sage uses everywhere. They are single precision, as in Sage: the fragment index and
    /// the scores depend on f32 rounding, so the port keeps every mass a <see cref="float"/>.
    /// </summary>
    public static class Mass
    {
        public const float H2O = 18.010565f;
        public const float PROTON = 1.0072764f;
        public const float NEUTRON = 1.00335f;
        public const float NH3 = 17.026548f;

        /// <summary>The residues Sage accepts: the 20 standard amino acids, selenocysteine and pyrrolysine.</summary>
        public const string VALID_AA = @"ACDEFGHIKLMNPQRSTVWYUO";

        private static readonly float[] MONOISOTOPIC_MASSES =
        {
            71.03711f, 0.0f, 103.00919f, 115.02694f, 129.04259f, 147.0684f, 57.02146f, 137.05891f, 113.08406f, 0.0f,
            128.09496f, 113.08406f, 131.0405f, 114.04293f, 237.14774f, 97.05276f, 128.05858f, 156.1011f, 87.03203f,
            101.04768f, 150.95363f, 99.06841f, 186.07932f, 0.0f, 163.06332f, 0.0f
        };

        /// <summary>True if <paramref name="aa"/> is one of <see cref="VALID_AA"/>.</summary>
        public static bool IsValidResidue(char aa)
        {
            return aa < 128 && VALID_AA.IndexOf(aa) >= 0;
        }

        /// <summary>The residue mass of an upper-case amino acid, 0 for anything else.</summary>
        public static float Monoisotopic(byte aa)
        {
            if (aa >= (byte)'A' && aa <= (byte)'Z')
                return MONOISOTOPIC_MASSES[aa - (byte)'A'];
            return 0.0f;
        }

        /// <summary>The carbon and sulfur atoms of a residue, for isotope envelopes.</summary>
        public static Composition CompositionOf(byte aa)
        {
            switch ((char)aa)
            {
                case 'A': return new Composition(3, 0);
                case 'R': return new Composition(6, 0);
                case 'N': return new Composition(4, 0);
                case 'D': return new Composition(4, 0);
                case 'C': return new Composition(3, 1);
                case 'E': return new Composition(5, 0);
                case 'Q': return new Composition(5, 0);
                case 'G': return new Composition(2, 0);
                case 'H': return new Composition(6, 0);
                case 'I': return new Composition(6, 0);
                case 'L': return new Composition(6, 0);
                case 'K': return new Composition(6, 0);
                case 'M': return new Composition(5, 1);
                case 'F': return new Composition(9, 0);
                case 'P': return new Composition(5, 0);
                case 'S': return new Composition(3, 0);
                case 'T': return new Composition(4, 0);
                case 'W': return new Composition(11, 0);
                case 'Y': return new Composition(9, 0);
                case 'V': return new Composition(5, 0);
                case 'U': return new Composition(3, 0);
                case 'O': return new Composition(12, 0);
                default: return new Composition(0, 0);
            }
        }
    }

    /// <summary>Carbon and sulfur counts, the atoms that shape a peptide's isotope envelope.</summary>
    public readonly struct Composition
    {
        public Composition(int carbon, int sulfur)
        {
            Carbon = carbon;
            Sulfur = sulfur;
        }

        public int Carbon { get; }
        public int Sulfur { get; }

        public static Composition operator +(Composition a, Composition b)
        {
            return new Composition(a.Carbon + b.Carbon, a.Sulfur + b.Sulfur);
        }
    }

    /// <summary>The unit of a <see cref="Tolerance"/>.</summary>
    public enum ToleranceUnit
    {
        ppm,
        pct,
        da,

        /// <summary>
        /// Thomson, for fragment tolerances only (not in Sage): observed and theoretical
        /// fragments are compared as m/z at the fragment's charge. Sage's Da tolerance applies to
        /// neutral masses in the fragment-index search, so there it halves the m/z window of a
        /// 2+ fragment; for unit-resolution data the window and the errors belong in m/z.
        /// </summary>
        mz
    }

    /// <summary>
    /// A mass tolerance, as Sage's: a lower and an upper offset (the lower one normally negative)
    /// in ppm, percent or Daltons, applied to an experimental mass.
    /// </summary>
    public readonly struct Tolerance : IEquatable<Tolerance>
    {
        public Tolerance(ToleranceUnit unit, float lo, float hi)
        {
            Unit = unit;
            Lo = lo;
            Hi = hi;
        }

        public static Tolerance Ppm(float lo, float hi)
        {
            return new Tolerance(ToleranceUnit.ppm, lo, hi);
        }

        public static Tolerance Pct(float lo, float hi)
        {
            return new Tolerance(ToleranceUnit.pct, lo, hi);
        }

        public static Tolerance Da(float lo, float hi)
        {
            return new Tolerance(ToleranceUnit.da, lo, hi);
        }

        /// <summary>An m/z (Th) fragment tolerance. See <see cref="ToleranceUnit.mz"/>.</summary>
        public static Tolerance Mz(float lo, float hi)
        {
            return new Tolerance(ToleranceUnit.mz, lo, hi);
        }

        public ToleranceUnit Unit { get; }
        public float Lo { get; }
        public float Hi { get; }

        /// <summary>
        /// The (lower, upper) window around <paramref name="center"/>. An m/z tolerance is taken as
        /// Th around an m/z; callers working on neutral masses scale it by the charge.
        /// </summary>
        public (float Lo, float Hi) Bounds(float center)
        {
            switch (Unit)
            {
                case ToleranceUnit.ppm:
                {
                    float deltaLo = center * Lo / 1000000.0f;
                    float deltaHi = center * Hi / 1000000.0f;
                    return (center + deltaLo, center + deltaHi);
                }
                case ToleranceUnit.pct:
                {
                    float deltaLo = center * Lo / 100.0f;
                    float deltaHi = center * Hi / 100.0f;
                    return (center + deltaLo, center + deltaHi);
                }
                default:
                    return (center + Lo, center + Hi);
            }
        }

        public bool Contains(float center, float rhs)
        {
            var (lo, hi) = Bounds(center);
            return rhs >= lo && rhs <= hi;
        }

        public static float PpmToDeltaMass(float center, float ppm)
        {
            return ppm * center / 1000000.0f;
        }

        public static Tolerance operator *(Tolerance tolerance, float rhs)
        {
            return new Tolerance(tolerance.Unit, tolerance.Lo * rhs, tolerance.Hi * rhs);
        }

        public bool Equals(Tolerance other)
        {
            return Unit == other.Unit && Lo.Equals(other.Lo) && Hi.Equals(other.Hi);
        }

        public override bool Equals(object obj)
        {
            return obj is Tolerance other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(Unit, Lo, Hi);
        }

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, @"{0}({1}, {2})", Unit, Lo, Hi);
        }
    }
}
