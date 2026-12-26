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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Model.GroupComparison
{
    /// <summary>
    /// A choice of what a match expression matches, by its name, or no choice when the option is null.
    /// </summary>
    public class MatchOptionStringPair
    {
        public MatchOptionStringPair(MatchOption? matchOption, string displayString)
        {
            MatchOption = matchOption;
            DisplayString = displayString;
        }

        public MatchOption? MatchOption { get; private set; }
        public string DisplayString { get; private set; }

        public override string ToString()
        {
            return DisplayString;
        }

        /// <summary>The first of the options which is among the items, or the first item, which is none of them.</summary>
        public static MatchOptionStringPair Find(IList<MatchOptionStringPair> items, IEnumerable<MatchOption> matchOptions)
        {
            return matchOptions.Select(option => items.FirstOrDefault(item => item.MatchOption == option))
                .FirstOrDefault(item => item != null) ?? items[0];
        }
    }

    /// <summary>A row a match expression matches: its protein or peptide, and what the expression calls it.</summary>
    public class MatchedRow
    {
        public MatchedRow(IdentityPath identityPath, string value)
        {
            IdentityPath = identityPath;
            Value = value;
        }

        public IdentityPath IdentityPath { get; private set; }
        public string Value { get; private set; }
    }

    /// <summary>
    /// What the user can choose from in making the <see cref="MatchExpression"/> of a formatting rule, and which
    /// rows of the graph an expression matches. Each row has a <see cref="Protein"/>, and a <see cref="Peptide"/>
    /// and a <see cref="FoldChangeResult"/> when the graph shows them.
    /// </summary>
    public class MatchExpressionBuilder
    {
        public MatchExpressionBuilder(SrmDocument document, bool perProtein, IEnumerable<object> rows)
        {
            Document = document;
            PerProtein = perProtein;
            Rows = rows.ToList();
            AnyMolecules = document.HasSmallMolecules;
            AnyProteomic = document.IsEmptyOrHasPeptides;
        }

        public SrmDocument Document { get; }
        public bool PerProtein { get; }
        public IList<object> Rows { get; }
        public bool AnyProteomic { get; }
        public bool AnyMolecules { get; }

        /// <summary>The names and identifiers an expression can match.</summary>
        public IList<MatchOptionStringPair> GetNameOptions()
        {
            var options = new List<MatchOptionStringPair> { NoOption() };
            if (AnyProteomic)
            {
                options.Add(new MatchOptionStringPair(MatchOption.ProteinName, GroupComparisonStrings.CreateMatchExpression_PopulateComboBoxes_Protein_Name));
                options.Add(new MatchOptionStringPair(MatchOption.ProteinAccession, GroupComparisonStrings.CreateMatchExpression_PopulateComboBoxes_Protein_Accession));
                options.Add(new MatchOptionStringPair(MatchOption.ProteinPreferredName, GroupComparisonStrings.CreateMatchExpression_PopulateComboBoxes_Protein_Preferred_Name));
                options.Add(new MatchOptionStringPair(MatchOption.ProteinGene, GroupComparisonStrings.CreateMatchExpression_PopulateComboBoxes_Protein_Gene));
            }

            if (PerProtein)
            {
                if (AnyMolecules)
                {
                    options.Add(new MatchOptionStringPair(MatchOption.MoleculeGroupName, GroupComparisonStrings.CreateMatchExpression_PopulateComboBoxes_Molecule_List_Name));
                }
                return options;
            }

            if (AnyProteomic)
            {
                options.Add(new MatchOptionStringPair(MatchOption.PeptideSequence, GroupComparisonStrings.CreateMatchExpression_PopulateComboBoxes_Peptide_Sequence));
                options.Add(new MatchOptionStringPair(MatchOption.PeptideModifiedSequence, GroupComparisonStrings.CreateMatchExpression_PopulateComboBoxes_Peptide_Modified_Sequence));
            }
            if (AnyMolecules)
            {
                options.Add(new MatchOptionStringPair(MatchOption.MoleculeName, ColumnCaptions.MoleculeName));
                options.Add(new MatchOptionStringPair(MatchOption.CAS, ColumnCaptions.CAS));
                options.Add(new MatchOptionStringPair(MatchOption.HMDB, ColumnCaptions.HMDB));
                options.Add(new MatchOptionStringPair(MatchOption.InChiKey, ColumnCaptions.InChiKey));
            }
            return options;
        }

        public static IList<MatchOptionStringPair> GetFoldChangeOptions()
        {
            return new List<MatchOptionStringPair>
            {
                NoOption(),
                new MatchOptionStringPair(MatchOption.BelowLeftCutoff, GroupComparisonStrings.CreateMatchExpression_PopulateComboBoxes_Below_left_cutoff),
                new MatchOptionStringPair(MatchOption.AboveRightCutoff, GroupComparisonStrings.CreateMatchExpression_PopulateComboBoxes_Above_right_cutoff)
            };
        }

        public static IList<MatchOptionStringPair> GetPValueOptions()
        {
            return new List<MatchOptionStringPair>
            {
                NoOption(),
                new MatchOptionStringPair(MatchOption.BelowPValueCutoff, GroupComparisonStrings.CreateMatchExpression_PopulateComboBoxes_Below),
                new MatchOptionStringPair(MatchOption.AbovePValueCutoff, GroupComparisonStrings.CreateMatchExpression_PopulateComboBoxes_Above)
            };
        }

        private static MatchOptionStringPair NoOption()
        {
            return new MatchOptionStringPair(null, GroupComparisonStrings.CreateMatchExpression_PopulateComboBoxes_None);
        }

        /// <summary>
        /// The expression for a regular expression typed alone, which matches the name the graph's points most
        /// likely go by: for proteins, the one the Targets view shows.
        /// </summary>
        public MatchExpression GetDefaultMatchExpression(string regex, ProteinMetadataManager.ProteinDisplayMode displayMode)
        {
            MatchOption? matchOption = null;
            if (AnyProteomic)
            {
                matchOption = PerProtein ? DisplayModeToMatchOption(displayMode) : MatchOption.PeptideSequence;
            }
            else if (AnyMolecules)
            {
                matchOption = PerProtein ? MatchOption.MoleculeGroupName : MatchOption.MoleculeName;
            }

            return new MatchExpression(regex, matchOption.HasValue ? new[] { matchOption.Value } : Array.Empty<MatchOption>());
        }

        private static MatchOption DisplayModeToMatchOption(ProteinMetadataManager.ProteinDisplayMode displayMode)
        {
            switch (displayMode)
            {
                case ProteinMetadataManager.ProteinDisplayMode.ByName:
                    return MatchOption.ProteinName;
                case ProteinMetadataManager.ProteinDisplayMode.ByAccession:
                    return MatchOption.ProteinAccession;
                case ProteinMetadataManager.ProteinDisplayMode.ByPreferredName:
                    return MatchOption.ProteinPreferredName;
                case ProteinMetadataManager.ProteinDisplayMode.ByGene:
                    return MatchOption.ProteinGene;
                default:
                    throw new ArgumentOutOfRangeException(nameof(displayMode), displayMode, null);
            }
        }

        /// <summary>The rows the expression matches, or null when it was cancelled.</summary>
        public IList<MatchedRow> GetMatchingRows(MatchExpression expression, ICutoffSettings cutoffSettings, CancellationToken cancellationToken)
        {
            var matchingRows = new List<MatchedRow>();
            foreach (var row in Rows)
            {
                if (cancellationToken.IsCancellationRequested)
                    return null;
                if (expression.Matches(Document, GetProtein(row), GetPeptide(row), GetFoldChangeResult(row), cutoffSettings))
                    matchingRows.Add(new MatchedRow(GetRowPath(row), GetRowText(expression, row)));
            }
            return matchingRows;
        }

        private IdentityPath GetRowPath(object row)
        {
            return (PerProtein ? null : GetPeptide(row)?.IdentityPath) ?? GetProtein(row)?.IdentityPath;
        }

        private string GetRowText(MatchExpression expression, object row)
        {
            return expression.GetDisplayString(Document, GetProtein(row), GetPeptide(row)) ?? TextUtil.EXCEL_NA;
        }

        private static Protein GetProtein(object row)
        {
            return GetPropertyValues(row).OfType<Protein>().FirstOrDefault();
        }

        private static Databinding.Entities.Peptide GetPeptide(object row)
        {
            return GetPropertyValues(row).OfType<Databinding.Entities.Peptide>().FirstOrDefault();
        }

        private static FoldChangeResult GetFoldChangeResult(object row)
        {
            return GetPropertyValues(row).OfType<FoldChangeResult>().FirstOrDefault();
        }

        private static IEnumerable<object> GetPropertyValues(object row)
        {
            return row.GetType().GetProperties().Select(property => property.GetValue(row, null));
        }

        /// <summary>
        /// A regular expression which matches any one of the lines of the text, whole and in either case, as
        /// "(?i)^Cas9$|^Hsp70$" for "Cas9" and "Hsp70".
        /// </summary>
        public static string ListToRegex(string text)
        {
            var names = new List<string>();
            using (var reader = new StringReader(text ?? string.Empty))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    line = line.Trim();
                    if (line.Length > 0 && !names.Contains(line))
                        names.Add(line);
                }
            }
            return names.Count == 0 ? string.Empty : @"(?i)" + string.Join(@"|", names.Select(name => @"^" + name + @"$"));
        }
    }
}
