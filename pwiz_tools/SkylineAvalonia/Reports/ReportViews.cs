/*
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

using pwiz.Common.DataBinding;
using pwiz.Skyline.Controls.Databinding;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Properties;

namespace pwiz.SkylineAvalonia.Reports;

/// <summary>
/// The views Skyline's grids offer, made as the WinForms view contexts make them: the default
/// view of a row type (Skyline's BuiltInReports, else every visible column), and the reports
/// the user has saved for it in the Main group.
/// </summary>
internal static class ReportViews
{
    /// <summary>As SkylineViewContext.GetDefaultViewInfo.</summary>
    public static ViewInfo DefaultViewInfo(ColumnDescriptor columnDescriptor)
    {
        var builtInReports = new BuiltInReports(((SkylineDataSchema)columnDescriptor.DataSchema).Document);
        var columns = builtInReports.GetDefaultColumns(columnDescriptor.PropertyType);
        ViewSpec viewSpec;
        if (columns == null)
        {
            viewSpec = DefaultViewSpec(columnDescriptor);
        }
        else
        {
            viewSpec = new ViewSpec().SetRowType(columnDescriptor.PropertyType)
                                     .SetColumns(columns.Select(pp => new ColumnSpec(pp)))
                                     .SetSublistId(SublistPaths.GetReplicateSublist(columnDescriptor.PropertyType));
        }
        return new ViewInfo(columnDescriptor, viewSpec).ChangeViewGroup(ViewGroup.BUILT_IN);
    }

    /// <summary>The default view of a row type, renamed: a grid's built-in report.</summary>
    public static ReportChoice BuiltIn(SkylineDataSchema dataSchema, Type rowType, string name, IRowSource rowSource)
    {
        var column = ColumnDescriptor.RootColumn(dataSchema, rowType);
        var viewSpec = DefaultViewInfo(column).GetViewSpec().SetName(name).SetRowType(rowType);
        return new ReportChoice(name, new ViewInfo(column, viewSpec).ChangeViewGroup(ViewGroup.BUILT_IN), null, rowSource);
    }

    /// <summary>As AbstractViewContext.GetDefaultViewSpec: every column that is neither a collection nor hidden.</summary>
    public static ViewSpec DefaultViewSpec(ColumnDescriptor parentColumn)
    {
        var columns = parentColumn.GetChildColumns()
                                  .Where(column => column.DataSchema.GetCollectionInfo(column.PropertyType) == null && !column.DataSchema.IsHidden(column))
                                  .Select(column => new ColumnSpec(PropertyPath.Root.Property(column.Name)));
        return new ViewSpec().SetName("default").SetRowType(parentColumn.PropertyType).SetUiMode(parentColumn.UiMode).SetColumns(columns);
    }

    /// <summary>
    /// The reports saved in the Main group (Settings.Default.PersistedViews) whose row source is
    /// <paramref name="rowSourceName"/>, sorted by name as Skyline lists them.
    /// </summary>
    public static IEnumerable<ReportChoice> Saved(SkylineDataSchema dataSchema, Type rowType, IRowSource rowSource, string? rowSourceName = null)
    {
        rowSourceName ??= ViewSpec.GetRowSourceName(rowType);
        var viewSpecList = Settings.Default.PersistedViews.GetViewSpecList(PersistedViews.MainGroup.Id);
        if (viewSpecList == null)
            yield break;
        var comparer = StringComparer.Create(dataSchema.DataSchemaLocalizer.FormatProvider, true);
        foreach (var viewSpec in viewSpecList.ViewSpecs.Where(v => v.RowSource == rowSourceName).OrderBy(v => v.Name, comparer))
        {
            ReportChoice choice;
            try
            {
                var layout = viewSpecList.GetViewLayouts(viewSpec.Name).DefaultLayout;
                choice = new ReportChoice(viewSpec.Name, new ViewInfo(dataSchema, rowType, viewSpec).ChangeViewGroup(PersistedViews.MainGroup), layout, rowSource);
            }
            catch (Exception)
            {
                continue; // a saved report this document's schema cannot show
            }
            yield return choice;
        }
    }
}
