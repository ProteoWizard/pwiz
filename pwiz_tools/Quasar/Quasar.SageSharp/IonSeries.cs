/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Ported from Sage (https://github.com/lazear/sage), crates/sage/src/ion_series.rs,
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

using System.Collections.Generic;

namespace pwiz.Quasar.SageSharp
{
    /// <summary>Fragment ion types. The member names are Sage's JSON names.</summary>
    public enum Kind
    {
        a,
        b,
        c,
        x,
        y,
        z,

        /// <summary>Radical z ion (y - NH2).</summary>
        z_radical
    }

    /// <summary>A theoretical fragment: its type and neutral (uncharged) mass.</summary>
    public readonly struct Ion
    {
        public Ion(Kind kind, float monoisotopicMass)
        {
            Kind = kind;
            MonoisotopicMass = monoisotopicMass;
        }

        public Kind Kind { get; }

        /// <summary>Neutral fragment mass, no charge.</summary>
        public float MonoisotopicMass { get; }

        /// <summary>True for a, b and c ions, which carry the N-terminus.</summary>
        public static bool IsNTerminal(Kind kind)
        {
            return kind == Kind.a || kind == Kind.b || kind == Kind.c;
        }
    }

    /// <summary>
    /// The fragment ions of one series for a peptide, from the N-terminal end of the sequence:
    /// b1, b2, ... for N-terminal series and y(n-1), y(n-2), ... for C-terminal ones. Masses
    /// accumulate in single precision, residue by residue, as in Sage.
    /// </summary>
    public struct IonSeries
    {
        private static readonly float C = 12.0f;
        private static readonly float O = 15.994914f;
        private static readonly float H = 1.007825f;
        private static readonly float N = 14.003074f;

        // Computed at run time in single precision, each step rounded to f32 as Rust's const
        // evaluation does (RyuJIT never keeps float arithmetic in a wider precision).
        private static readonly float NH2 = N + H * 2.0f;
        private static readonly float NH3 = N + H * 3.0f;
        private static readonly float CO = C + O;
        private static readonly float X_OFFSET = CO - NH3 + N + H;

        private readonly Peptide _peptide;
        private readonly Modifications _mods;
        private readonly bool _nTerminal;
        private float _cumulativeMass;
        private int _index;

        /// <summary>The series of <paramref name="kind"/> ions; <paramref name="mods"/> is the peptide's registry.</summary>
        public IonSeries(Peptide peptide, Kind kind, Modifications mods)
        {
            _peptide = peptide;
            _mods = mods;
            Kind = kind;
            _nTerminal = Ion.IsNTerminal(kind);
            _index = 0;
            float nterm = mods.Mass(peptide.NTerm);
            switch (kind)
            {
                case Kind.a:
                    _cumulativeMass = nterm - CO;
                    break;
                case Kind.b:
                    _cumulativeMass = nterm;
                    break;
                case Kind.c:
                    _cumulativeMass = nterm + NH3;
                    break;
                case Kind.x:
                    _cumulativeMass = peptide.Monoisotopic - nterm + X_OFFSET;
                    break;
                case Kind.y:
                    _cumulativeMass = peptide.Monoisotopic - nterm;
                    break;
                case Kind.z:
                    _cumulativeMass = peptide.Monoisotopic - nterm - NH3;
                    break;
                default:
                    _cumulativeMass = peptide.Monoisotopic - nterm - NH2;
                    break;
            }
        }

        public Kind Kind { get; }

        /// <summary>The next ion of the series, false after the last one (there are length - 1).</summary>
        public bool MoveNext(out Ion ion)
        {
            if (_index >= _peptide.Sequence.Length - 1)
            {
                ion = default;
                return false;
            }

            byte residue = _peptide.Sequence[_index];
            float delta = Mass.Monoisotopic(residue) + _mods.Mass(_peptide.Modifications[_index]);
            if (_nTerminal)
                _cumulativeMass += delta;
            else
                _cumulativeMass += -delta;
            _index++;
            ion = new Ion(Kind, _cumulativeMass);
            return true;
        }

        /// <summary>Every ion of the series, for callers that do not need the allocation-free form.</summary>
        public static List<Ion> All(Peptide peptide, Kind kind, Modifications mods)
        {
            var ions = new List<Ion>();
            var series = new IonSeries(peptide, kind, mods);
            while (series.MoveNext(out var ion))
                ions.Add(ion);
            return ions;
        }
    }
}
