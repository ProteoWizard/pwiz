/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2013 University of Washington - Seattle, WA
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
using System.Linq;
using pwiz.Common.Collections;
using pwiz.Common.DataBinding;
using pwiz.Skyline.Model.Databinding.Entities;

namespace pwiz.Skyline.Model.Databinding
{
    /// <summary>
    /// Pivots a precursor or transition report on isotope label type, so the light and heavy values
    /// of a peptide sit side by side in one row: what the report editor's "Pivot Isotope Label"
    /// check box does, and what a JSON report definition asks for with pivot_isotope_label.
    /// </summary>
    public static class IsotopeLabelPivot
    {
        // ReSharper disable LocalizableElement
        private static readonly IList<PropertyPath> PrecursorCrosstabValueStartsWith =
            ImmutableList.ValueOf(new[]
            {
                PropertyPath.Root.Property("IsotopeLabelType"),
                PropertyPath.Root.Property("NeutralMass"),
                PropertyPath.Root.Property("Mz"),
                PropertyPath.Root.Property("CollisionEnergy"),
                PropertyPath.Root.Property("DeclusteringPotential"),
                PropertyPath.Root.Property("ModifiedSequence"),
                PropertyPath.Root.Property("Note"),
                PropertyPath.Root.Property("Results").LookupAllItems(),
                PropertyPath.Root.Property("ResultSummary"),
            });

        private static readonly IList<PropertyPath> PrecursorCrosstabValueExact =
            ImmutableList.ValueOf(new[] {PropertyPath.Root});

        public static ViewSpec PivotIsotopeLabel(ViewSpec viewSpec, bool pivot)
        {
            PropertyPath pivotKey;
            IList<PropertyPath> groupBy;
            IList<PropertyPath> crossTabExclude;
            IList<PropertyPath> crosstabValueStartsWith;
            IList<PropertyPath> crosstabValueExact;
            if (viewSpec.RowSource == typeof (Entities.Precursor).FullName)
            {
                pivotKey = PropertyPath.Root.Property("IsotopeLabelType");
                groupBy = new[]
                {
                    PropertyPath.Root.Property("Peptide"),
                    PropertyPath.Root.Property("Charge"),
                };
                crosstabValueStartsWith = PrecursorCrosstabValueStartsWith;
                crosstabValueExact = PrecursorCrosstabValueExact;
                crossTabExclude = new []{PropertyPath.Parse("Results!*.Value.PeptideResult")};
            }
            else if (viewSpec.RowSource == typeof (Entities.Transition).FullName)
            {
                pivotKey = PropertyPath.Root.Property("Precursor").Property("IsotopeLabelType");
                groupBy = new[]
                {
                    PropertyPath.Root.Property("ProductCharge"),
                    PropertyPath.Root.Property("FragmentIon"),
                    PropertyPath.Root.Property("Losses"),
                    PropertyPath.Root.Property("Precursor").Property("Peptide"),
                    PropertyPath.Root.Property("Precursor").Property("Charge"),
                };
                crosstabValueStartsWith = new[]
                {
                    PropertyPath.Root.Property("ProductNeutralMass"),
                    PropertyPath.Root.Property("ProductMz"),
                    PropertyPath.Root.Property("Note"),
                    PropertyPath.Root.Property("Results").LookupAllItems(),
                    PropertyPath.Root.Property("ResultSummary"),
                }.Concat(PrecursorCrosstabValueStartsWith.Select(
                    propertyPath => PropertyPath.Root.Property("Precursor").Concat(propertyPath)))
                    .ToArray();
                crosstabValueExact = PrecursorCrosstabValueExact.Select(
                    propertyPath=>PropertyPath.Root.Property("Precursor").Concat(propertyPath))
                    .ToArray();
                crossTabExclude = new[] {PropertyPath.Parse("Results!*.Value.PrecursorResult.PeptideResult")};
            }
            else
            {
                return viewSpec;
            }
            var newColumns = new List<ColumnSpec>();
            if (!pivot)
            {
                foreach (var column in viewSpec.Columns)
                {
                    if (!column.Hidden)
                    {
                        newColumns.Add(column.SetTotal(TotalOperation.GroupBy));
                    }
                }
            }
            else
            {
                bool pivotKeyHandled = false;
                var missingGroupBy = new HashSet<PropertyPath>(groupBy);
                foreach (var column in viewSpec.Columns)
                {
                    if (pivotKey.Equals(column.PropertyPath))
                    {
                        pivotKeyHandled = true;
                        newColumns.Add(column.SetTotal(TotalOperation.PivotKey));
                    }
                    else if (crossTabExclude.Any(propertyPath => column.PropertyPath.StartsWith(propertyPath)))
                    {
                        newColumns.Add(column.SetTotal(TotalOperation.GroupBy));
                    }
                    else if (crosstabValueStartsWith.Any(propertyPath => column.PropertyPath.StartsWith(propertyPath))
                        || crosstabValueExact.Any(propertyPath => column.PropertyPath.Equals(propertyPath)))
                    {
                        newColumns.Add(column.SetTotal(TotalOperation.PivotValue));
                    }
                    else
                    {
                        missingGroupBy.Remove(column.PropertyPath);
                        newColumns.Add(column.SetTotal(TotalOperation.GroupBy));
                    }
                }
                if (!pivotKeyHandled)
                {
                    newColumns.Add(new ColumnSpec(pivotKey).SetTotal(TotalOperation.PivotKey).SetHidden(true));
                }
                if (missingGroupBy.Count > 0)
                {
                    foreach (var propertyPath in groupBy)
                    {
                        if (!missingGroupBy.Contains(propertyPath))
                        {
                            continue;
                        }
                        newColumns.Add(new ColumnSpec(propertyPath).SetTotal(TotalOperation.GroupBy).SetHidden(true));
                    }
                }
            }
            return viewSpec.SetColumns(newColumns);
        }
        // ReSharper restore LocalizableElement
    }
}
