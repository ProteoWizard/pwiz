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

using pwiz.Common.Collections;
using pwiz.Common.DataBinding;
using pwiz.Common.DataBinding.Attributes;
using pwiz.Common.Spectra;
using pwiz.CommonMsData;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Results.Spectra;
using Peptide = pwiz.Skyline.Model.Databinding.Entities.Peptide;

namespace pwiz.SkylineAvalonia.Reports;

/// <summary>
/// View > Live Reports > Spectrum Grid: the MS2 spectra of each replicate, grouped into classes by
/// the scan properties that tell them apart (isolation window, collision energy, analyzer...),
/// with a column per replicate counting its spectra of the class. As SpectrumGridForm, it reads
/// the spectrum metadata the results cache keeps, so it needs no raw files; when targets are
/// selected it keeps the classes whose precursor m/z matches one of their precursors.
/// Unlike SpectrumGridForm it cannot add raw files, choose the class columns, or add spectrum
/// filters: it shows the columns whose values vary, as that form does until a column is checked.
/// </summary>
internal sealed class SpectrumGridView : LiveReportView
{
    protected override object OfferKey(LiveReportState state) =>
        (state.Document, string.Join("|", state.Selection.Select(p => p.ToString())));

    protected override void Offer(LiveReportState state)
    {
        var ds = state.DataSchema;
        var document = state.Document;
        var spectrumLists = SpectrumLists(document);
        if (spectrumLists.Count == 0)
        {
            ShowMessage(document.Settings.HasResults
                ? "The results cache holds no spectrum metadata (results imported before Skyline 22.2 lack it)."
                : "The document has no results.");
            return;
        }
        var precursorPaths = state.Selection
            .SelectMany(path => document.EnumeratePathsAtLevel(path, SrmDocument.Level.TransitionGroups))
            .ToHashSet();

        var tolerance = document.Settings.TransitionSettings.Instrument.MzMatchTolerance;
        var shownColumns = SpectrumClassColumn.ALL
            .Where(column => spectrumLists.Any(entry => HasMultipleValues(entry.Spectra, column, tolerance)))
            .ToList();
        var rows = new LazyRowSource(() => Rows(ds, document, spectrumLists, precursorPaths));

        var columns = new List<ColumnSpec>();
        if (precursorPaths.Count > 0)
            columns.Add(new ColumnSpec(PropertyPath.Root.Property(nameof(SpectrumClassRow.MatchingPrecursors))));
        var properties = PropertyPath.Root.Property(nameof(SpectrumClassRow.Properties));
        columns.AddRange(shownColumns.Select(column => new ColumnSpec(properties.Concat(column.PropertyPath))));
        columns.Add(new ColumnSpec(PropertyPath.Root.Property(nameof(SpectrumClassRow.Files)).DictionaryValues()));
        var viewSpec = new ViewSpec().SetName("Default").SetRowType(typeof(SpectrumClassRow)).SetColumns(columns);

        var root = ColumnDescriptor.RootColumn(ds, typeof(SpectrumClassRow));
        SetReports(new[] { new ReportChoice("Default", new ViewInfo(root, viewSpec).ChangeViewGroup(ViewGroup.BUILT_IN), null, rows) }, "Default");
        if (precursorPaths.Count > 0)
            ShowStatus("Showing the spectra that match the selected precursors.");
    }

    private sealed record ReplicateSpectra(string Replicate, MsDataFileUri File, SpectrumMetadataList Spectra);

    /// <summary>As SpectrumGridForm.AddReplicatesWithMetadata: each replicate file's MS2 spectra, from the cache.</summary>
    private static List<ReplicateSpectra> SpectrumLists(SrmDocument document)
    {
        var lists = new List<ReplicateSpectra>();
        if (!document.Settings.HasResults)
            return lists;
        var metadatas = document.Settings.MeasuredResults.GetResultFileMetadatas();
        foreach (var chromatogramSet in document.Settings.MeasuredResults.Chromatograms)
        {
            foreach (var file in chromatogramSet.MSDataFileInfos)
            {
                if (metadatas.TryGetValue(file.FilePath, out var metadata))
                {
                    var name = chromatogramSet.MSDataFileInfos.Count == 1 ? chromatogramSet.Name : chromatogramSet.Name + ":" + file.FilePath.GetFileName();
                    lists.Add(new ReplicateSpectra(name, file.FilePath, SpectrumMetadataList.Ms2Only(metadata.SpectrumMetadatas, SpectrumClassColumn.ALL)));
                }
            }
        }
        return lists;
    }

    /// <summary>As SpectrumGridForm.UpdateSpectrumRows.</summary>
    private static List<SpectrumClassRow> Rows(SkylineDataSchema ds, SrmDocument document, List<ReplicateSpectra> spectrumLists,
                                               HashSet<IdentityPath> precursorPaths)
    {
        var transitionSettings = document.Settings.TransitionSettings;
        var classColumns = ImmutableList.ValueOf(SpectrumClassColumn.ALL);
        List<TransitionGroupDocNode>? precursors = null;
        List<PrecursorClass>? precursorClasses = null;
        if (precursorPaths.Count > 0)
        {
            precursors = precursorPaths.Select(document.FindNode).OfType<TransitionGroupDocNode>().ToList();
            precursorClasses = PrecursorClasses(ds, precursorPaths).ToList();
        }
        var classes = new Dictionary<SpectrumClassKey, SpectrumClassRow>();
        foreach (var entry in spectrumLists)
        {
            var spectrumList = entry.Spectra;
            var columnIndices = classColumns.Select(spectrumList.IndexOfColumn).ToList();
            IEnumerable<SpectrumMetadataList.Row> spectra = spectrumList.AllRows;
            if (precursors != null)
                spectra = spectra.Where(row => precursors.Any(tg => Matches(transitionSettings, row.SpectrumMetadata, tg)));
            foreach (var group in spectra.GroupBy(row => new SpectrumClassKey(classColumns, columnIndices.Select(row.GetColumnValue))))
            {
                if (!classes.TryGetValue(group.Key, out var spectrumClass))
                {
                    MatchingPrecursors? matching = null;
                    if (precursorClasses != null)
                        matching = MatchingPrecursors.FromPrecursors(MatchingClasses(transitionSettings, precursorClasses, group.Select(row => row.SpectrumMetadata)));
                    spectrumClass = new SpectrumClassRow(matching, new SpectrumClass(group.Key));
                    classes.Add(group.Key, spectrumClass);
                }
                spectrumClass.Files[entry.Replicate] = new FileSpectrumInfo(ds, entry.File, group.Select(row => row.SpectrumMetadata));
            }
        }
        return classes.Values.ToList();
    }

    /// <summary>As SpectrumGridForm.GetPrecursorClasses: one per peptide, adduct and label type.</summary>
    private static IEnumerable<PrecursorClass> PrecursorClasses(SkylineDataSchema ds, IEnumerable<IdentityPath> precursorPaths)
    {
        foreach (var peptideGroup in precursorPaths.GroupBy(path => path.GetPathTo((int)SrmDocument.Level.Molecules)))
        {
            var peptide = new Peptide(ds, peptideGroup.Key);
            foreach (var precursorGroup in peptideGroup.Select(path => peptide.DocNode.FindNode(path.Child))
                                                       .OfType<TransitionGroupDocNode>()
                                                       .GroupBy(tg => Tuple.Create(tg.PrecursorAdduct, tg.LabelType)))
            {
                yield return new PrecursorClass(peptide, precursorGroup.First());
            }
        }
    }

    /// <summary>As SpectrumGridForm.GetMatchingPrecursorClasses.</summary>
    private static IEnumerable<PrecursorClass> MatchingClasses(TransitionSettings transitionSettings, IEnumerable<PrecursorClass> precursorClasses,
                                                               IEnumerable<SpectrumMetadata> spectra)
    {
        var groups = spectra.GroupBy(metadata => Tuple.Create(metadata.MsLevel, metadata.GetPrecursors(1))).ToList();
        return precursorClasses.Where(pc => groups.Any(group => Matches(transitionSettings, group.First(), pc.ExampleTransitionGroup)));
    }

    /// <summary>As SpectrumGridForm.SpectrumMatchesTransitionGroup.</summary>
    private static bool Matches(TransitionSettings transitionSettings, SpectrumMetadata spectrum, TransitionGroupDocNode transitionGroup)
    {
        if (spectrum.MsLevel == 1)
            return transitionSettings.FullScan.IsEnabledMs && transitionGroup.Transitions.Any(t => t.IsMs1);
        var tolerance = transitionSettings.Instrument.MzMatchTolerance;
        return spectrum.GetPrecursors(1).Any(p => transitionGroup.PrecursorMz.CompareTolerant(p.PrecursorMz, tolerance) == 0);
    }

    /// <summary>As SpectrumGridForm.HasMultipleValues: whether the column tells spectra of one precursor m/z apart.</summary>
    private static bool HasMultipleValues(SpectrumMetadataList spectra, SpectrumClassColumn column, double tolerance)
    {
        int columnIndex = spectra.IndexOfColumn(column);
        if (spectra.GetColumnValues(columnIndex, spectra.Ms1Spectra).Distinct().Skip(1).Any())
            return true;
        object? lastValue = null;
        double? lastPrecursor = null;
        foreach (var entry in spectra.SpectraByPrecursor)
        {
            foreach (var value in spectra.GetColumnValues(columnIndex, entry.Value))
            {
                if (lastPrecursor.HasValue && entry.Key - lastPrecursor.Value <= tolerance && !Equals(value, lastValue))
                    return true;
                lastPrecursor = entry.Key;
                lastValue = value;
            }
        }
        return false;
    }
}

/// <summary>A row of the Spectrum Grid, as Skyline's SpectrumClassRow (which lives in the WinForms project).</summary>
public class SpectrumClassRow
{
    public SpectrumClassRow(MatchingPrecursors? matchingPrecursors, SpectrumClass spectrumClass)
    {
        MatchingPrecursors = matchingPrecursors;
        Properties = spectrumClass;
        Files = new Dictionary<string, FileSpectrumInfo>();
    }

    public MatchingPrecursors? MatchingPrecursors { get; }

    public SpectrumClass Properties { get; }

    [OneToMany(ItemDisplayName = "Info")]
    public Dictionary<string, FileSpectrumInfo> Files { get; }
}

/// <summary>The selected precursors a spectrum class matches, as Skyline's MatchingPrecursors without its link to the tree.</summary>
public class MatchingPrecursors : SkylineObject
{
    private MatchingPrecursors(IEnumerable<PrecursorClass> precursors)
    {
        Precursors = ImmutableList.ValueOf(precursors);
    }

    public static MatchingPrecursors? FromPrecursors(IEnumerable<PrecursorClass> precursors)
    {
        var list = ImmutableList.ValueOf(precursors);
        return list.Count == 0 ? null : new MatchingPrecursors(list);
    }

    protected override SkylineDataSchema GetDataSchema() => Precursors[0].DataSchema;

    public IList<PrecursorClass> Precursors { get; }

    public override string ToString() => Precursors.Count == 1 ? Precursors[0].ToString() : Precursors.Count + " precursors";
}

/// <summary>A peptide's precursors of one adduct and label type, as Skyline's PrecursorClass without its link to the tree.</summary>
public class PrecursorClass : SkylineObject
{
    public PrecursorClass(Peptide peptide, TransitionGroupDocNode transitionGroupDocNode)
    {
        Peptide = peptide;
        ExampleTransitionGroup = transitionGroupDocNode;
    }

    public Peptide Peptide { get; }

    internal TransitionGroupDocNode ExampleTransitionGroup { get; }

    protected override SkylineDataSchema GetDataSchema() => Peptide.DataSchema;

    public string PrecursorAdduct => ExampleTransitionGroup.PrecursorAdduct.ToString();

    public IsotopeLabelType IsotopeLabelType => ExampleTransitionGroup.LabelType;

    public override string ToString()
    {
        var result = Peptide.ToString();
        var transitionGroups = Peptide.DocNode.TransitionGroups;
        if (transitionGroups.Any(tg => !Equals(ExampleTransitionGroup.PrecursorAdduct, tg.PrecursorAdduct)))
            result += ExampleTransitionGroup.PrecursorAdduct.AsFormulaOrSigns();
        if (transitionGroups.Any(tg => !Equals(ExampleTransitionGroup.LabelType, tg.LabelType)))
            result += ExampleTransitionGroup.TransitionGroup.LabelTypeText;
        return result;
    }
}
