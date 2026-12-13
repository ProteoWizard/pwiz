/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 4) <noreply .at. anthropic.com>
 *
 * Based on osprey (https://github.com/MacCossLab/osprey)
 *   by Michael J. MacCoss, MacCoss Lab, Department of Genome Sciences, UW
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

namespace pwiz.Osprey.Core
{
    /// <summary>
    /// Annotation metadata for a library fragment peak. Maps to osprey-core/src/types.rs FragmentAnnotation.
    /// This is a value type: an initializer that omits a field gets the zero default
    /// (<see cref="IonType.B"/> = 0, <see cref="Charge"/> = 0), NOT the former
    /// reference-type ctor defaults (<see cref="IonType.Unknown"/>, Charge = 1). Set
    /// <see cref="IonType"/> and <see cref="Charge"/> explicitly at every construction site.
    ///
    /// <para>Four bytes, so a <see cref="LibraryFragment"/> is 16 and a library of 6 million
    /// entries holds its fragments in 1.5 GB rather than 2.8. A custom loss mass is rare and
    /// takes few distinct values, so it is kept once in a table and the annotation holds its
    /// index in the byte that otherwise holds the <see cref="NeutralLossCode"/>.</para>
    /// </summary>
    public struct FragmentAnnotation
    {
        private const byte CUSTOM_BASE = (byte)NeutralLossCode.Custom;

        // A NeutralLossCode below CUSTOM_BASE; otherwise a custom loss, CUSTOM_BASE plus the
        // index of its mass in _customLossMasses.
        private byte _loss;

        private static readonly object _customLossLock = new object();
        private static double[] _customLossMasses = { 0.0 };

        public IonType IonType { get; set; }
        public byte Ordinal { get; set; }
        public byte Charge { get; set; }

        public NeutralLossCode NeutralLoss
        {
            get { return _loss >= CUSTOM_BASE ? NeutralLossCode.Custom : (NeutralLossCode)_loss; }
            set
            {
                if (value != NeutralLossCode.Custom)
                    _loss = (byte)value;
                else if (_loss < CUSTOM_BASE)
                    _loss = CUSTOM_BASE;    // A custom loss whose mass is not yet given: index 0, mass 0
            }
        }

        /// <summary>
        /// Custom neutral-loss mass; meaningful only when <see cref="NeutralLoss"/>
        /// is <see cref="NeutralLossCode.Custom"/>, which must be set first: a mass given to
        /// any other loss is not kept, and reads back as zero.
        /// </summary>
        public double CustomLossMass
        {
            get { return _loss >= CUSTOM_BASE ? _customLossMasses[_loss - CUSTOM_BASE] : 0.0; }
            set
            {
                if (_loss >= CUSTOM_BASE)
                    _loss = (byte)(CUSTOM_BASE + CustomLossIndex(value));
            }
        }

        /// <summary>True when this fragment carries any neutral loss.</summary>
        public bool HasNeutralLoss
        {
            get { return _loss != (byte)NeutralLossCode.None; }
        }

        /// <summary>Mass of the neutral loss (0 when there is none).</summary>
        public double NeutralLossMass
        {
            get { return pwiz.Osprey.Core.NeutralLoss.MassFor(NeutralLoss, CustomLossMass); }
        }

        /// <summary>
        /// The index of <paramref name="mass"/> in the table of custom loss masses, adding it
        /// when it is new. The table is replaced, never written in place, so a reader needs no
        /// lock.
        /// </summary>
        private static int CustomLossIndex(double mass)
        {
            var masses = _customLossMasses;
            int index = Array.IndexOf(masses, mass);
            if (index >= 0)
                return index;
            lock (_customLossLock)
            {
                masses = _customLossMasses;
                index = Array.IndexOf(masses, mass);
                if (index >= 0)
                    return index;
                if (masses.Length > byte.MaxValue - CUSTOM_BASE)
                {
                    // Exception text for internal diagnostics, not displayed to user
                    throw new InvalidOperationException(string.Format(
                        @"More than {0} distinct custom neutral-loss masses in one process.", masses.Length));
                }
                var extended = new double[masses.Length + 1];
                Array.Copy(masses, extended, masses.Length);
                extended[masses.Length] = mass;
                _customLossMasses = extended;
                return masses.Length;
            }
        }
    }

    /// <summary>
    /// Fragment ion types. Maps to osprey-core/src/types.rs IonType enum.
    /// </summary>
    public enum IonType : byte
    {
        B,
        Y,
        A,
        C,
        X,
        Z,
        Precursor,
        Internal,
        Immonium,
        Unknown
    }

    /// <summary>
    /// Extension methods for <see cref="IonType"/>.
    /// </summary>
    public static class IonTypeExtensions
    {
        /// <summary>
        /// Parses a character to an <see cref="IonType"/>, case-insensitive.
        /// </summary>
        public static IonType FromChar(char c)
        {
            switch (char.ToUpperInvariant(c))
            {
                case 'B': return IonType.B;
                case 'Y': return IonType.Y;
                case 'A': return IonType.A;
                case 'C': return IonType.C;
                case 'X': return IonType.X;
                case 'Z': return IonType.Z;
                default: return IonType.Unknown;
            }
        }
    }
}
