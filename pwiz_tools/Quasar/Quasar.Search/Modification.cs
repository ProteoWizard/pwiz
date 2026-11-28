/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Ported from Sage (https://github.com/lazear/sage), crates/sage/src/modification.rs,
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
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace pwiz.Quasar.Search
{
    /// <summary>A search configuration Sage would reject. The message is for the user.</summary>
    public sealed class SageConfigException : Exception
    {
        public SageConfigException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// A ProForma modification label such as <c>UNIMOD:35</c>: non-empty and free of square
    /// brackets, so it can be written as <c>M[UNIMOD:35]</c>.
    /// </summary>
    public sealed class ModName : IEquatable<ModName>
    {
        private ModName(string value)
        {
            Value = value;
        }

        public static bool TryParse(string s, out ModName name)
        {
            if (string.IsNullOrEmpty(s) || s.IndexOf('[') >= 0 || s.IndexOf(']') >= 0)
            {
                name = null;
                return false;
            }

            name = new ModName(s);
            return true;
        }

        public static ModName Parse(string s)
        {
            if (!TryParse(s, out var name))
                throw new SageConfigException(string.Format(QuasarSearchResources.ModName_Invalid, s));
            return name;
        }

        public string Value { get; }

        public bool Equals(ModName other)
        {
            return other != null && Value == other.Value;
        }

        public override bool Equals(object obj)
        {
            return obj is ModName other && Equals(other);
        }

        public override int GetHashCode()
        {
            return Value.GetHashCode();
        }

        public override string ToString()
        {
            return Value;
        }
    }

    /// <summary>
    /// An index into a <see cref="Modifications"/> registry, or <see cref="NONE"/> for an
    /// unmodified site (Sage's <c>Option&lt;ModId&gt;</c>, one byte, 0 meaning none). Only
    /// meaningful with the registry that issued it.
    /// </summary>
    public readonly struct ModId : IEquatable<ModId>, IComparable<ModId>
    {
        public static readonly ModId NONE = default;

        internal ModId(byte value)
        {
            Value = value;
        }

        /// <summary>One more than the registry index; 0 for none.</summary>
        public byte Value { get; }

        public bool IsNone => Value == 0;

        internal int Index => Value - 1;

        public bool Equals(ModId other)
        {
            return Value == other.Value;
        }

        public override bool Equals(object obj)
        {
            return obj is ModId other && Equals(other);
        }

        public override int GetHashCode()
        {
            return Value;
        }

        /// <summary>None sorts first, as Rust orders <c>Option</c>.</summary>
        public int CompareTo(ModId other)
        {
            return Value.CompareTo(other.Value);
        }

        public static bool operator ==(ModId a, ModId b)
        {
            return a.Value == b.Value;
        }

        public static bool operator !=(ModId a, ModId b)
        {
            return a.Value != b.Value;
        }

        public override string ToString()
        {
            return IsNone ? @"None" : Value.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>A registered modification: its mass delta and optional ProForma name.</summary>
    public sealed class Modification
    {
        public Modification(float mass, ModName name)
        {
            Mass = mass;
            Name = name;
        }

        public float Mass { get; }
        public ModName Name { get; }

        /// <summary>The ProForma label: the name if one was configured, otherwise the signed mass delta.</summary>
        public override string ToString()
        {
            return Name != null ? Name.Value : RustFormat.SignedFloat(Mass);
        }
    }

    /// <summary>Every distinct (mass, name) modification a database uses, at most 255.</summary>
    public sealed class Modifications : IEquatable<Modifications>
    {
        public const int MAX_COUNT = byte.MaxValue;

        private readonly List<Modification> _entries = new List<Modification>();

        /// <summary>The id of this modification, registering it if it is new.</summary>
        public ModId Insert(float mass, ModName name)
        {
            int index = _entries.FindIndex(m => m.Mass == mass && Equals(m.Name, name));
            if (index < 0)
            {
                if (_entries.Count >= MAX_COUNT)
                    throw new SageConfigException(string.Format(QuasarSearchResources.Modifications_TooMany, MAX_COUNT));
                _entries.Add(new Modification(mass, name));
                index = _entries.Count - 1;
            }

            return new ModId((byte)(index + 1));
        }

        public Modification Get(ModId id)
        {
            return _entries[id.Index];
        }

        /// <summary>The mass delta of a site, 0 when it is unmodified.</summary>
        public float Mass(ModId id)
        {
            return id.IsNone ? 0.0f : _entries[id.Index].Mass;
        }

        public int Count => _entries.Count;

        public IReadOnlyList<Modification> Entries => _entries;

        public bool Equals(Modifications other)
        {
            return other != null && _entries.Count == other._entries.Count &&
                   _entries.Zip(other._entries, (a, b) => a.Mass == b.Mass && Equals(a.Name, b.Name)).All(same => same);
        }

        public override bool Equals(object obj)
        {
            return obj is Modifications other && Equals(other);
        }

        public override int GetHashCode()
        {
            return _entries.Count;
        }
    }

    /// <summary>What a <see cref="ModificationSpecificity"/> targets. The order is Sage's.</summary>
    public enum SpecificityKind
    {
        peptide_n,
        peptide_c,
        protein_n,
        protein_c,
        residue
    }

    /// <summary>
    /// Where a modification may go: a residue ("M"), the peptide N- or C-terminus ("^", "$") or
    /// the protein N- or C-terminus ("[", "]"), a terminus optionally restricted to one residue ("^Q").
    /// </summary>
    public readonly struct ModificationSpecificity : IEquatable<ModificationSpecificity>,
        IComparable<ModificationSpecificity>
    {
        public ModificationSpecificity(SpecificityKind kind, byte residue)
        {
            Kind = kind;
            Residue = residue;
        }

        public static ModificationSpecificity PeptideN(char? residue = null)
        {
            return new ModificationSpecificity(SpecificityKind.peptide_n, ToByte(residue));
        }

        public static ModificationSpecificity PeptideC(char? residue = null)
        {
            return new ModificationSpecificity(SpecificityKind.peptide_c, ToByte(residue));
        }

        public static ModificationSpecificity ProteinN(char? residue = null)
        {
            return new ModificationSpecificity(SpecificityKind.protein_n, ToByte(residue));
        }

        public static ModificationSpecificity ProteinC(char? residue = null)
        {
            return new ModificationSpecificity(SpecificityKind.protein_c, ToByte(residue));
        }

        public static ModificationSpecificity OnResidue(char residue)
        {
            return new ModificationSpecificity(SpecificityKind.residue, (byte)residue);
        }

        /// <summary>Parses Sage's notation, reporting why a string is invalid.</summary>
        public static bool TryParse(string s, out ModificationSpecificity specificity, out InvalidModification error)
        {
            specificity = default;
            error = default;
            if (string.IsNullOrEmpty(s))
            {
                error = new InvalidModification(InvalidModificationKind.empty, '\0', s);
                return false;
            }

            char first = s[0];
            string rest = s.Substring(1);
            SpecificityKind kind;
            switch (first)
            {
                case '^': kind = SpecificityKind.peptide_n; break;
                case '$': kind = SpecificityKind.peptide_c; break;
                case '[': kind = SpecificityKind.protein_n; break;
                case ']': kind = SpecificityKind.protein_c; break;
                default:
                    if (rest.Length != 0)
                    {
                        error = new InvalidModification(InvalidModificationKind.too_long, '\0', s);
                        return false;
                    }

                    if (!Mass.IsValidResidue(first))
                    {
                        error = new InvalidModification(InvalidModificationKind.invalid_residue, first, s);
                        return false;
                    }

                    specificity = new ModificationSpecificity(SpecificityKind.residue, (byte)first);
                    return true;
            }

            // An optional residue following a terminal prefix, e.g. "^M".
            if (rest.Length > 1)
            {
                error = new InvalidModification(InvalidModificationKind.too_long, '\0', s);
                return false;
            }

            byte residue = 0;
            if (rest.Length == 1)
            {
                if (!Mass.IsValidResidue(rest[0]))
                {
                    error = new InvalidModification(InvalidModificationKind.invalid_residue, rest[0], s);
                    return false;
                }

                residue = (byte)rest[0];
            }

            specificity = new ModificationSpecificity(kind, residue);
            return true;
        }

        public static ModificationSpecificity Parse(string s)
        {
            if (!TryParse(s, out var specificity, out var error))
                throw new SageConfigException(error.Message);
            return specificity;
        }

        public SpecificityKind Kind { get; }

        /// <summary>The residue, or 0 for a terminus that takes any residue.</summary>
        public byte Residue { get; }

        public bool HasResidue => Residue != 0;

        public bool Equals(ModificationSpecificity other)
        {
            return Kind == other.Kind && Residue == other.Residue;
        }

        public override bool Equals(object obj)
        {
            return obj is ModificationSpecificity other && Equals(other);
        }

        public override int GetHashCode()
        {
            return ((int)Kind << 8) | Residue;
        }

        public int CompareTo(ModificationSpecificity other)
        {
            int cmp = Kind.CompareTo(other.Kind);
            return cmp != 0 ? cmp : Residue.CompareTo(other.Residue);
        }

        public static bool operator ==(ModificationSpecificity a, ModificationSpecificity b)
        {
            return a.Equals(b);
        }

        public static bool operator !=(ModificationSpecificity a, ModificationSpecificity b)
        {
            return !a.Equals(b);
        }

        public override string ToString()
        {
            string prefix;
            switch (Kind)
            {
                case SpecificityKind.peptide_n: prefix = @"^"; break;
                case SpecificityKind.peptide_c: prefix = @"$"; break;
                case SpecificityKind.protein_n: prefix = @"["; break;
                case SpecificityKind.protein_c: prefix = @"]"; break;
                default: prefix = @""; break;
            }

            return HasResidue ? prefix + (char)Residue : prefix;
        }

        private static byte ToByte(char? residue)
        {
            return residue.HasValue ? (byte)residue.Value : (byte)0;
        }
    }

    /// <summary>Why a modification specificity string was rejected.</summary>
    public enum InvalidModificationKind
    {
        empty,
        invalid_residue,
        too_long
    }

    /// <summary>A rejected modification specificity string.</summary>
    public readonly struct InvalidModification
    {
        public InvalidModification(InvalidModificationKind kind, char residue, string text)
        {
            Kind = kind;
            Residue = residue;
            Text = text;
        }

        public InvalidModificationKind Kind { get; }

        /// <summary>The unrecognized residue, for <see cref="InvalidModificationKind.invalid_residue"/>.</summary>
        public char Residue { get; }

        public string Text { get; }

        public string Message
        {
            get
            {
                switch (Kind)
                {
                    case InvalidModificationKind.empty:
                        return QuasarSearchResources.Modification_Empty;
                    case InvalidModificationKind.invalid_residue:
                        return string.Format(QuasarSearchResources.Modification_InvalidResidue, Residue);
                    default:
                        return string.Format(QuasarSearchResources.Modification_TooLong, Text);
                }
            }
        }
    }

    /// <summary>
    /// A configured modification: a bare mass (<c>57.0215</c>) or the object form with an
    /// optional per-peptide limit and ProForma name (<c>{"mass": 15.9949, "max_count": 1, "name": "UNIMOD:35"}</c>).
    /// </summary>
    public sealed class ModEntry : IEquatable<ModEntry>
    {
        private ModEntry(float mass, int? maxCount, ModName name, bool isDetailed)
        {
            Mass = mass;
            MaxCount = maxCount;
            Name = name;
            IsDetailed = isDetailed;
        }

        public static ModEntry FromMass(float mass)
        {
            return new ModEntry(mass, null, null, false);
        }

        public static ModEntry Detailed(float mass, int? maxCount = null, ModName name = null)
        {
            return new ModEntry(mass, maxCount, name, true);
        }

        public float Mass { get; }

        /// <summary>The most times this modification may occur on one peptide; ignored for static modifications.</summary>
        public int? MaxCount { get; }

        public ModName Name { get; }

        /// <summary>True for the object form, false for a bare mass.</summary>
        public bool IsDetailed { get; }

        public bool Equals(ModEntry other)
        {
            return other != null && Mass == other.Mass && MaxCount == other.MaxCount && Equals(Name, other.Name) &&
                   IsDetailed == other.IsDetailed;
        }

        public override bool Equals(object obj)
        {
            return obj is ModEntry other && Equals(other);
        }

        public override int GetHashCode()
        {
            return Mass.GetHashCode();
        }
    }
}
