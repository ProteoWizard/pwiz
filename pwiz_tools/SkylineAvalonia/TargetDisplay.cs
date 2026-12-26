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

using Avalonia.Media.Imaging;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Model.Results;

namespace pwiz.SkylineAvalonia;

/// <summary>
/// Which results of a document the nodes of the Targets tree show beside their names, as the ResultsIndex, ShowReplicate
/// and NormalizeOption of Skyline's SequenceTree: the ranks, ratios and dot products of one replicate, or of the best
/// replicate of each peptide. UI thread only.
/// </summary>
internal sealed class TargetDisplay
{
    private readonly SrmDocument _document;
    private readonly Lazy<NormalizedValueCalculator> _calculator;
    private NormalizeOption _normalizeOption;

    public TargetDisplay(SrmDocument document)
    {
        _document = document;
        _calculator = new Lazy<NormalizedValueCalculator>(() => new NormalizedValueCalculator(document));
        _normalizeOption = NormalizeOption.RatioToFirstStandard(document.Settings);
    }

    /// <summary>The identity of the document, which its changes keep.</summary>
    public Identity DocumentId => _document.Id;
    public int ReplicateIndex { get; private set; }
    public bool ShowBestReplicate { get; private set; }
    public NormalizeOption NormalizeOption => _normalizeOption;

    /// <summary>
    /// Changes what is shown, and gives whether that made a difference. A null option, one the tree does not show, or one
    /// the document has no standards for, is the ratio to the first of its standards.
    /// </summary>
    public bool Change(int replicateIndex, bool showBestReplicate, NormalizeOption? normalizeOption)
    {
        int replicateCount = _document.Settings.HasResults ? _document.Settings.MeasuredResults.Chromatograms.Count : 0;
        replicateIndex = Math.Clamp(replicateIndex, 0, Math.Max(0, replicateCount - 1));
        normalizeOption = IsSupported(normalizeOption) ? normalizeOption!.Constrain(_document.Settings) : null;
        if (!IsSupported(normalizeOption))
            normalizeOption = NormalizeOption.RatioToFirstStandard(_document.Settings);
        if (replicateIndex == ReplicateIndex && showBestReplicate == ShowBestReplicate && Equals(normalizeOption, _normalizeOption))
            return false;
        ReplicateIndex = replicateIndex;
        ShowBestReplicate = showBestReplicate;
        _normalizeOption = normalizeOption!;
        return true;
    }

    /// <summary>As SequenceTree.IsSupportedNormalizeOption.</summary>
    public static bool IsSupported(NormalizeOption? normalizeOption) =>
        Equals(normalizeOption, NormalizeOption.GLOBAL_STANDARDS) || normalizeOption?.NormalizationMethod is NormalizationMethod.RatioToLabel;

    /// <summary>The text of a node, with its results.</summary>
    public string GetText(DocNode docNode, PeptideDocNode? nodePep) =>
        docNode.GetDisplayText(new DisplaySettings(_calculator.Value, nodePep, ShowBestReplicate, ReplicateIndex, _normalizeOption));

    /// <summary>
    /// The mark for how many of the peaks of a node were found, as the PeakImageIndex of Skyline's nodes, or null when the
    /// document has no results or the node is a protein.
    /// </summary>
    public Bitmap? GetPeakIcon(DocNode docNode, PeptideDocNode? nodePep)
    {
        var settings = _document.Settings;
        if (!settings.HasResults || docNode is PeptideGroupDocNode)
            return null;
        int index = ShowBestReplicate && nodePep != null && nodePep.BestResult != -1 ? nodePep.BestResult : ReplicateIndex;
        float? ratio = docNode switch
        {
            PeptideDocNode { HasResults: true } molecule => molecule.GetPeakCountRatio(index),
            TransitionGroupDocNode { HasResults: true } precursor => precursor.GetPeakCountRatio(index),
            TransitionDocNode { HasResults: true } transition =>
                transition.GetPeakCountRatio(index, settings.TransitionSettings.Integration.IsIntegrateAll),
            _ => null
        };
        // Half the peaks of a peptide or a precursor missing counts as none, but only none of a transition
        bool noPeak = docNode is TransitionDocNode ? ratio == 0 : ratio < 0.5;
        return NodeIcons.Get(ratio == null ? "PeakBlank" : noPeak ? "NoPeak" : ratio < 1 ? "Keep" : "Peak");
    }
}
