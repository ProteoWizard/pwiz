/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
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

using System.Xml.Serialization;
using Avalonia.Controls;
using Pwiz.Gui.Dialogs;
using pwiz.Common.DataBinding;
using pwiz.Skyline;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineAvalonia.Reports.Editor;

namespace pwiz.SkylineAvalonia.Reports;

/// <summary>
/// The user's saved reports as Skyline's DocumentGridViewContext manages them: the groups they are saved in,
/// the report editor that adds and changes them, the preview of a report, and the .skyr files they are shared
/// in. A report's rows come from the row source its view names, among those of the document's data schema.
/// UI thread only.
/// </summary>
internal sealed class SkylineViewContext
{
    private readonly RowFactories _rowFactories;

    public SkylineViewContext(SkylineDataSchema dataSchema)
    {
        DataSchema = dataSchema;
        _rowFactories = RowFactories.GetRowFactories(CancellationToken.None, dataSchema);
    }

    public SkylineDataSchema DataSchema { get; }

    /// <summary>True for the report editor to offer Preview..., as when it is opened from Export Report.</summary>
    public bool EnablePreview { get; set; }

    /// <summary>The groups the user's reports are saved in, as SkylineViewContext.ViewGroups.</summary>
    public static IReadOnlyList<ViewGroup> ViewGroups { get; } = new[] { PersistedViews.MainGroup, PersistedViews.ExternalToolsGroup };

    /// <summary>
    /// As SkylineViewContext.IsUiModeSupported: false for a report made for small molecules when the document
    /// is proteomic, or for peptides when it is of small molecules, which Skyline hides or greys out.
    /// </summary>
    public bool IsUiModeSupported(ViewSpec viewSpec)
    {
        var reportUiMode = DataSchema.NormalizeUiMode(viewSpec.UiMode);
        return DataSchema.DefaultUiMode switch
        {
            UiModes.PROTEOMIC => reportUiMode != UiModes.SMALL_MOLECULES,
            UiModes.SMALL_MOLECULES => reportUiMode != UiModes.PROTEOMIC,
            _ => true,
        };
    }

    /// <summary>The reports saved in a group, sorted by name as Skyline lists them.</summary>
    public ViewSpecList GetViewSpecList(ViewGroupId groupId)
    {
        var viewSpecList = Settings.Default.PersistedViews.GetViewSpecList(groupId) ?? ViewSpecList.EMPTY;
        var comparer = StringComparer.Create(DataSchema.DataSchemaLocalizer.FormatProvider, true);
        return new ViewSpecList(viewSpecList.ViewSpecs.OrderBy(viewSpec => viewSpec.Name, comparer), viewSpecList.ViewLayouts);
    }

    /// <summary>
    /// Saves the reports of a group in Skyline's settings, written to the settings file at once except in a
    /// test, which, as the main window on closing, leaves the file alone. Unlike Skyline, the open document's
    /// own copy of its reports is not changed.
    /// </summary>
    public static void SaveViewSpecList(ViewGroupId groupId, ViewSpecList viewSpecList)
    {
        Settings.Default.PersistedViews.SetViewSpecList(groupId, viewSpecList);
        if (!ProgramContext.FunctionalTest)
            Settings.Default.Save();
    }

    /// <summary>Where a report's rows come from, or false when the document has no rows of its kind.</summary>
    public bool TryGetRowSource(ViewSpec viewSpec, out IRowSource rowSource, out Type rowType)
    {
        if (_rowFactories.TryGetRowSource(viewSpec.RowSource, out var source, out var type))
        {
            rowSource = source;
            rowType = type;
            return true;
        }
        rowSource = null!;
        rowType = null!;
        return false;
    }

    /// <summary>The report on the columns of its rows, as AbstractViewContext.GetViewInfo, or null when it cannot be shown.</summary>
    public ViewInfo? GetViewInfo(ViewGroup group, ViewSpec viewSpec)
    {
        if (!TryGetRowSource(viewSpec, out _, out var rowType))
            return null;
        return new ViewInfo(DataSchema, rowType, viewSpec).ChangeViewGroup(group);
    }

    /// <summary>A new report, as DocumentGridViewContext.GetBlankView: proteins, with their replicates in rows.</summary>
    public static ViewSpec GetBlankView()
    {
        return new ViewSpec().SetRowType(typeof(Protein)).SetSublistId(PropertyPath.Parse(@"Results!*"));
    }

    /// <summary>
    /// Edits a report in the report editor and, on OK, saves it in the group, replacing the report of the
    /// name it had, as AbstractViewContext.CustomizeView. A report without a name is saved as a new one.
    /// <paramref name="saved"/> is told the report saved.
    /// </summary>
    public void CustomizeView(Window owner, ViewSpec viewSpec, ViewGroup group, Action<ViewSpec>? saved = null)
    {
        var viewInfo = GetViewInfo(group, viewSpec);
        if (viewInfo == null)
            return;
        string? originalName = string.IsNullOrEmpty(viewSpec.Name) ? null : viewSpec.Name;
        var editor = new ViewEditor(viewInfo, new DocumentViewTransformer(), GetViewSpecList(group.Id).ViewSpecs.Select(spec => spec.Name));
        if (EnablePreview)
        {
            editor.Title = "Edit Report";
            editor.Preview = (previewOwner, previewInfo) => Preview(previewOwner, previewInfo, true);
        }
        editor.ShowDialog<ViewSpec?>(owner).ContinueWith(task =>
        {
            var newViewSpec = task.Result;
            if (newViewSpec == null)
                return;
            var list = GetViewSpecList(group.Id);
            SaveViewSpecList(group.Id, list.ReplaceView(originalName, new ViewSpecLayout(newViewSpec, list.GetViewLayouts(newViewSpec.Name))));
            saved?.Invoke(newViewSpec);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// Shows the rows of a report in a grid of their own, titled as DocumentGridViewContext.Preview titles it,
    /// modal over <paramref name="owner"/> or, as Export Report shows it, beside it.
    /// </summary>
    public void Preview(Window owner, ViewInfo viewInfo, bool modal)
    {
        string title = string.IsNullOrEmpty(viewInfo.Name) ? "Preview New Report" : "Preview: " + viewInfo.Name;
        if (!TryGetRowSource(viewInfo.GetViewSpec(), out var rowSource, out _))
        {
            _ = MessageDialog.ShowAsync(owner, "The report " + viewInfo.Name + " cannot be shown for this document.", MainWindow.AppName);
            return;
        }
        var preview = new ReportPreviewForm(new ReportChoice(viewInfo.Name ?? string.Empty, viewInfo, null, rowSource), title);
        if (modal)
            preview.ShowDialog(owner);
        else
            preview.Show(owner);
    }

    /// <summary>Writes reports to a .skyr file, as SkylineViewContext.ExportViewsToFile.</summary>
    public static void ExportViewsToFile(Window owner, ViewSpecList viewSpecList, string fileName)
    {
        try
        {
            using var saver = new FileSaver(fileName, true);
            if (!saver.CanSave())
                throw new IOException("Cannot write to " + fileName);
            new XmlSerializer(typeof(ViewSpecList)).Serialize(saver.Stream, viewSpecList);
            saver.Commit();
        }
        catch (Exception e)
        {
            _ = MessageDialog.ShowAsync(owner, string.Format("Failed exporting to {0}.\n{1}", fileName, e.Message), MainWindow.AppName);
        }
    }

    /// <summary>
    /// Adds the reports of a .skyr file to a group, as SkylineViewContext.ImportViewsFromFile, asking before
    /// replacing reports of the same names. <paramref name="done"/> is told when the reports are added.
    /// </summary>
    public void ImportViewsFromFile(Window owner, ViewGroup group, string fileName, Action? done = null)
    {
        ViewSpecList views;
        try
        {
            using var stream = File.OpenRead(fileName);
            views = new ViewSpecList(ReportSharing.ConvertAll(ReportSharing.DeserializeReportList(stream), DataSchema.Document));
        }
        catch (Exception e)
        {
            var cause = e.InnerException ?? e;
            _ = MessageDialog.ShowAsync(owner, string.Format("Failure loading {0}.\n{1}", fileName, cause.Message), MainWindow.AppName);
            return;
        }
        if (!views.ViewSpecs.Any())
        {
            _ = MessageDialog.ShowAsync(owner, "No views were found in that file.", MainWindow.AppName);
            return;
        }
        CopyViewsToGroup(owner, group, views, done);
    }

    /// <summary>
    /// Adds reports to a group, as AbstractViewContext.CopyViewsToGroup: when reports of the group have their
    /// names, Yes replaces them, No keeps them and adds only the others, and Cancel adds none.
    /// </summary>
    public void CopyViewsToGroup(Window owner, ViewGroup group, ViewSpecList viewSpecList, Action? done = null)
    {
        var currentViews = GetViewSpecList(group.Id);
        var conflicts = viewSpecList.ViewSpecLayouts
            .Where(view => currentViews.GetViewSpecLayout(view.Name) is { } existing && !Equals(existing, view))
            .Select(view => view.Name).Distinct().ToList();
        if (conflicts.Count == 0)
        {
            AddViews(group, currentViews, viewSpecList);
            done?.Invoke();
            return;
        }
        string message = conflicts.Count == 1
            ? string.Format("The name '{0}' already exists. Do you want to replace it?", conflicts[0])
            : string.Join(Environment.NewLine, new[] { "The following names already exist:" }.Concat(conflicts).Append("Do you want to replace them?"));
        MessageDialog.ShowAsync(owner, message, MainWindow.AppName, MessageButtons.YesNoCancel).ContinueWith(task =>
        {
            if (task.Result == MessageResult.Cancel)
                return;
            var views = task.Result == MessageResult.Yes
                ? currentViews.Filter(view => !conflicts.Contains(view.Name))
                : currentViews;
            AddViews(group, views, viewSpecList);
            done?.Invoke();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private static void AddViews(ViewGroup group, ViewSpecList currentViews, ViewSpecList viewSpecList)
    {
        foreach (var view in viewSpecList.ViewSpecLayouts)
        {
            if (currentViews.GetView(view.Name) == null)
                currentViews = currentViews.ReplaceView(null, view);
        }
        SaveViewSpecList(group.Id, currentViews);
    }

    /// <summary>Deletes reports from a group, as AbstractViewContext.DeleteViews.</summary>
    public void DeleteViews(ViewGroupId groupId, IEnumerable<string> viewNames)
    {
        SaveViewSpecList(groupId, GetViewSpecList(groupId).DeleteViews(viewNames));
    }
}
