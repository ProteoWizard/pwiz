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
using System.Globalization;
using System.Linq;
using System.Text;
using pwiz.SkylineAlgorithms.Formats.Skyd.ProtoBuf;

namespace pwiz.SkylineAlgorithms.Formats.Skyd
{
    /// <summary>
    /// What a chromatogram group was extracted for, whatever the file's version: a peptide or
    /// small molecule, with the spectrum filter of its precursor, or a QC trace.
    /// </summary>
    public class SkydGroupId
    {
        public SkydGroupId(SkydTarget target, string qcTraceName, string qcTraceTypeWithUnits,
            IReadOnlyList<IReadOnlyList<SpectrumFilterPredicate>> spectrumFilter)
        {
            Target = target;
            QcTraceName = qcTraceName;
            QcTraceTypeWithUnits = qcTraceTypeWithUnits;
            SpectrumFilter = spectrumFilter ?? Array.Empty<IReadOnlyList<SpectrumFilterPredicate>>();
        }

        /// <summary>Null for a QC trace</summary>
        public SkydTarget Target { get; }
        /// <summary>Null unless a QC trace</summary>
        public string QcTraceName { get; }
        /// <summary>Such as "pressure (psi)"; null when not recorded</summary>
        public string QcTraceTypeWithUnits { get; }
        /// <summary>
        /// The precursor's spectrum filter: clauses, each a list of predicates that must all hold.
        /// Empty for none.
        /// </summary>
        public IReadOnlyList<IReadOnlyList<SpectrumFilterPredicate>> SpectrumFilter { get; }

        /// <summary>
        /// The ids of a file from version 17, which stores them as a protocol buffer.
        /// </summary>
        public static IReadOnlyList<SkydGroupId> FromProto(ChromatogramGroupIdsProto proto)
        {
            var targets = proto.Targets.Select(SkydTarget.FromProto).ToArray();
            var filters = proto.Filters.Select(filter => (IReadOnlyList<SpectrumFilterPredicate>) filter.Predicates
                .Select(predicate => new SpectrumFilterPredicate(predicate.PropertyPath,
                    SpectrumFilterPredicate.GetOperationName(predicate.Operation), predicate.Operand)).ToArray()).ToArray();
            return proto.ChromatogramGroupIds.Select(id => new SkydGroupId(
                // One-based: 0 for none
                id.TargetIndex > 0 ? targets[id.TargetIndex - 1] : null,
                EmptyToNull(id.QcTraceName),
                EmptyToNull(id.QcTraceTypeWithUnits),
                id.FilterIndexes.Select(index => filters[index]).ToArray())).ToArray();
        }

        /// <summary>
        /// The id of a group in a file before version 17, stored as text: Skyline's serialized
        /// Target, or the name of a QC trace.
        /// </summary>
        public static SkydGroupId FromLegacyTextId(LegacyTextId textId)
        {
            if (textId.IsQcTrace)
            {
                return new SkydGroupId(null, textId.Text, null, null);
            }
            return new SkydGroupId(SkydTarget.FromSerializedTarget(textId.Text), null, null, null);
        }

        internal static string EmptyToNull(string value)
        {
            return string.IsNullOrEmpty(value) ? null : value;
        }
    }

    /// <summary>
    /// A peptide (<see cref="ModifiedPeptideSequence"/>) or a small molecule (the rest). Text
    /// values are null when the target has none.
    /// </summary>
    public class SkydTarget
    {
        public string ModifiedPeptideSequence { get; private set; }
        public string Name { get; private set; }
        /// <summary>The molecule's formula, which may have mass offsets such as "C12H5[+1.2/1.2]"</summary>
        public string Formula { get; private set; }
        /// <summary>For a molecule described by masses rather than a formula; else null</summary>
        public double? MonoMass { get; private set; }
        public double? AverageMass { get; private set; }
        public string InChiKey { get; private set; }
        public string Cas { get; private set; }
        public string Hmdb { get; private set; }
        public string InChi { get; private set; }
        public string Smiles { get; private set; }
        public string Kegg { get; private set; }

        public static SkydTarget FromProto(ChromatogramGroupIdsProto.Types.Target proto)
        {
            return new SkydTarget
            {
                ModifiedPeptideSequence = SkydGroupId.EmptyToNull(proto.ModifiedPeptideSequence),
                Name = SkydGroupId.EmptyToNull(proto.Name),
                Formula = SkydGroupId.EmptyToNull(proto.Formula),
                // Proto3 has 0 for a value not set; no molecule has mass 0
                MonoMass = proto.MonoMass != 0 ? proto.MonoMass : null,
                AverageMass = proto.AverageMass != 0 ? proto.AverageMass : null,
                InChiKey = SkydGroupId.EmptyToNull(proto.InChiKey),
                Cas = SkydGroupId.EmptyToNull(proto.Cas),
                Hmdb = SkydGroupId.EmptyToNull(proto.Hmdb),
                InChi = SkydGroupId.EmptyToNull(proto.InChi),
                Smiles = SkydGroupId.EmptyToNull(proto.Smiles),
                Kegg = SkydGroupId.EmptyToNull(proto.Kegg),
            };
        }

        /// <summary>
        /// Skyline's name for a molecule with only masses, in files from before it wrote the masses
        /// as a field of their own: "Molecule [mono/average]".
        /// </summary>
        private static bool TryParseMassOnlyName(string name, out double monoMass, out double averageMass)
        {
            monoMass = averageMass = 0;
            int open = name.IndexOf('[');
            if (open <= 0 || !name.EndsWith(@"]") || !char.IsWhiteSpace(name[open - 1]) ||
                !name.Substring(0, open).Trim().All(char.IsLetter))
            {
                return false;
            }
            return TryParseMasses(name.Substring(open + 1, name.Length - open - 2), out monoMass, out averageMass);
        }

        /// <summary>
        /// Reads Skyline's Target.ToSerializableString: a peptide's modified sequence, or for a
        /// molecule "#sep#" followed by name, formula or "mono/average", and accession numbers,
        /// separated by sep, each escaped as Skyline's TSV.
        /// </summary>
        public static SkydTarget FromSerializedTarget(string text)
        {
            if (!text.StartsWith(@"#"))
            {
                return new SkydTarget { ModifiedPeptideSequence = text };
            }
            int separatorEnd = text.IndexOf('#', 1);
            if (separatorEnd < 0)
            {
                return null;
            }
            var separator = text.Substring(1, separatorEnd - 1);
            var fields = text.Substring(separatorEnd + 1).Replace(separator, "\t").Split('\t')
                .Select(UnescapeTsv).ToArray();
            var target = new SkydTarget { Name = fields.Length > 0 ? SkydGroupId.EmptyToNull(fields[0]) : null };
            var formula = fields.Length > 1 ? fields[1] : null;
            if (formula == null)
            {
                if (target.Name != null && TryParseMassOnlyName(target.Name, out var nameMonoMass, out var nameAverageMass))
                {
                    target.Name = null;
                    target.MonoMass = nameMonoMass;
                    target.AverageMass = nameAverageMass;
                }
            }
            else if (TryParseMasses(formula, out var monoMass, out var averageMass))
            {
                target.MonoMass = monoMass;
                target.AverageMass = averageMass;
            }
            else
            {
                target.Formula = SkydGroupId.EmptyToNull(formula);
            }
            if (fields.Length > 2)
            {
                target.SetAccessionNumbers(fields[2]);
            }
            return target;
        }

        /// <summary>"mono/average", as Skyline writes a molecule described by masses</summary>
        private static bool TryParseMasses(string text, out double monoMass, out double averageMass)
        {
            monoMass = averageMass = 0;
            var parts = text.Split('/');
            return parts.Length == 2 &&
                   double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out monoMass) &&
                   double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out averageMass);
        }

        /// <summary>Tab-separated "type:value" pairs, as Skyline's MoleculeAccessionNumbers writes them</summary>
        private void SetAccessionNumbers(string tsv)
        {
            foreach (var pair in tsv.Split('\t'))
            {
                int colon = pair.IndexOf(':');
                if (colon < 0)
                {
                    continue;
                }
                var value = SkydGroupId.EmptyToNull(pair.Substring(colon + 1).Trim());
                switch (pair.Substring(0, colon).Trim().ToLowerInvariant())
                {
                    case @"inchikey":
                        InChiKey = value;
                        break;
                    case @"cas":
                        Cas = value;
                        break;
                    case @"hmdb":
                        Hmdb = value;
                        break;
                    case @"inchi":
                        InChi = value;
                        break;
                    case @"smiles":
                        Smiles = value;
                        break;
                    case @"kegg":
                        Kegg = value;
                        break;
                }
            }
        }

        /// <summary>Skyline's TextUtil.UnescapeTabAndCrLf</summary>
        private static string UnescapeTsv(string text)
        {
            var result = new StringBuilder();
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\\' && i < text.Length - 1)
                {
                    switch (text[i + 1])
                    {
                        case '\\':
                            result.Append('\\');
                            i++;
                            continue;
                        case 't':
                            result.Append('\t');
                            i++;
                            continue;
                        case 'n':
                            result.Append('\n');
                            i++;
                            continue;
                        case 'r':
                            result.Append('\r');
                            i++;
                            continue;
                    }
                }
                result.Append(c);
            }
            return result.ToString();
        }
    }

    /// <summary>
    /// One condition of a spectrum filter: the value at a property path compared with an operand
    /// by an operation, named as Skyline names it in documents ("equals", "&lt;&gt;", ...).
    /// </summary>
    public class SpectrumFilterPredicate
    {
        public SpectrumFilterPredicate(string propertyPath, string operation, string operand)
        {
            PropertyPath = propertyPath;
            Operation = operation;
            Operand = operand;
        }

        public string PropertyPath { get; }
        public string Operation { get; }
        /// <summary>Empty for an operation without one</summary>
        public string Operand { get; }

        private static readonly Dictionary<ChromatogramGroupIdsProto.Types.FilterOperation, string> OPERATION_NAMES =
            new Dictionary<ChromatogramGroupIdsProto.Types.FilterOperation, string>
            {
                // pwiz.Common.DataBinding.FilterOperations names
                { ChromatogramGroupIdsProto.Types.FilterOperation.FilterOpHasAnyValue, string.Empty },
                { ChromatogramGroupIdsProto.Types.FilterOperation.FilterOpEquals, @"equals" },
                { ChromatogramGroupIdsProto.Types.FilterOperation.FilterOpNotEquals, @"<>" },
                { ChromatogramGroupIdsProto.Types.FilterOperation.FilterOpIsBlank, @"isnullorblank" },
                { ChromatogramGroupIdsProto.Types.FilterOperation.FilterOpIsNotBlank, @"isnotnullorblank" },
                { ChromatogramGroupIdsProto.Types.FilterOperation.FilterOpIsGreaterThan, @">" },
                { ChromatogramGroupIdsProto.Types.FilterOperation.FilterOpIsLessThan, @"<" },
                { ChromatogramGroupIdsProto.Types.FilterOperation.FilterOpIsGreaterThanOrEqualTo, @">=" },
                { ChromatogramGroupIdsProto.Types.FilterOperation.FilterOpIsLessThanOrEqualTo, @"<=" },
                { ChromatogramGroupIdsProto.Types.FilterOperation.FilterOpContains, @"contains" },
                { ChromatogramGroupIdsProto.Types.FilterOperation.FilterOpNotContains, @"notcontains" },
                { ChromatogramGroupIdsProto.Types.FilterOperation.FitlerOpStartsWith, @"startswith" },
                { ChromatogramGroupIdsProto.Types.FilterOperation.FilterOpNotStartsWith, @"notstartswith" },
            };

        public static string GetOperationName(ChromatogramGroupIdsProto.Types.FilterOperation operation)
        {
            return OPERATION_NAMES.TryGetValue(operation, out var name) ? name : operation.ToString();
        }
    }
}
