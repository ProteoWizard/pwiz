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

using System.ComponentModel;
using System.Globalization;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;

namespace pwiz.SkylineAvalonia;

/// <summary>
/// One node of the Targets tree: a protein or molecule list, a peptide or molecule, a precursor or a
/// transition, labelled as Skyline's SequenceTree labels it. Children are made when first asked
/// for, which is when the node is expanded, so a large document opens quickly.
/// </summary>
internal sealed class TargetNode : INotifyPropertyChanged
{
    private const string EXPANDED_GLYPH = "\x25BE";
    private const string COLLAPSED_GLYPH = "\x25B8";

    private IReadOnlyList<TargetNode>? _children;
    private bool _isExpanded;

    private readonly SrmSettings _settings;
    private IReadOnlyList<PeptideTextRun>? _textRuns;

    // The peptide or molecule the node is, or is under, whose best replicate it may show
    private readonly PeptideDocNode? _nodePep;
    private string? _text;

    private TargetNode(SrmSettings settings, TargetDisplay display, IdentityPath parentPath, DocNode docNode, PeptideDocNode? nodePep, Bitmap? icon)
    {
        Display = display;
        _nodePep = nodePep;
        _settings = settings;
        Path = new IdentityPath(parentPath, docNode.Id);
        DocNode = docNode;
        Icon = icon;
    }

    /// <summary>Where the node is in the document, as Skyline's selection names it.</summary>
    public IdentityPath Path { get; }
    public DocNode DocNode { get; }
    /// <summary>What the node shows of the results of its document, shared by all the nodes of the document.</summary>
    public TargetDisplay Display { get; }
    public string Text => _text ??= Display.GetText(DocNode, _nodePep);
    public Bitmap? Icon { get; }
    /// <summary>The mark for how many of the node's peaks were found, or null for none to show.</summary>
    public Bitmap? PeakIcon => Display.GetPeakIcon(DocNode, _nodePep);

    /// <summary>The text as the tree draws it: a peptide's modified amino acids are told from the rest.</summary>
    public IReadOnlyList<PeptideTextRun> TextRuns => _textRuns ??= DocNode is PeptideDocNode { IsProteomic: true } nodePep
        ? PeptideFormatter.GetTextRuns(nodePep, _settings, Text, DisplayModificationOption.Current).ToList()
        : new[] { new PeptideTextRun(Text, PeptideTextStyle.plain, System.Drawing.Color.Black, true) };

    /// <summary>Whether the node has a note or annotations, which Skyline marks with a triangle at its text's corner.</summary>
    public bool HasAnnotations => !DocNode.Annotations.IsEmpty;

    /// <summary>The color of that triangle, the one the note was given.</summary>
    public IBrush AnnotationBrush
    {
        get
        {
            var color = DocNode.Annotations.ColorBrush;
            return new SolidColorBrush(Color.FromArgb(color.A, color.R, color.G, color.B));
        }
    }

    /// <summary>How far down the tree the node is, zero for a protein or molecule list.</summary>
    public int Depth => Path.Length - 1;

    public bool HasChildren => DocNode is DocNodeParent parent && parent.Children.Count > 0;

    public IReadOnlyList<TargetNode> Children => _children ??= CreateChildren();

    /// <summary>
    /// Whether the node shows its children. The node keeps it, not its row in the tree, since the
    /// tree makes rows only for the nodes in view and reuses them as it scrolls. Change it through
    /// <see cref="TargetTree.SetExpanded"/>, which also shows or hides the rows.
    /// </summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (value == _isExpanded)
                return;
            _isExpanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ExpanderGlyph)));
        }
    }

    /// <summary>The triangle before the node that shows whether it is expanded, none for a leaf.</summary>
    public string ExpanderGlyph => !HasChildren ? string.Empty : IsExpanded ? EXPANDED_GLYPH : COLLAPSED_GLYPH;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Shows the results <see cref="Display"/> now names, in this node and those made under it.</summary>
    public void RefreshResults()
    {
        _text = null;
        _textRuns = null;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TextRuns)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PeakIcon)));
        foreach (var child in _children ?? Array.Empty<TargetNode>())
            child.RefreshResults();
    }

    /// <summary>Collapses the nodes from this one down which are at a depth, counted from 1 for a protein, or deeper.</summary>
    public void CollapseFromDepth(int depth)
    {
        // The nodes under one never expanded have not been made
        if (_children == null)
            return;
        foreach (var child in _children)
            child.CollapseFromDepth(depth);
        if (Depth >= depth - 1)
            IsExpanded = false;
    }

    /// <summary>Expands this node and those under it down to a depth, leaving deeper nodes as they are.</summary>
    public void ExpandToDepth(int depth)
    {
        if (!HasChildren || Depth >= depth)
            return;
        IsExpanded = true;
        foreach (var child in Children)
            child.ExpandToDepth(depth);
    }

    public static IReadOnlyList<TargetNode> ForDocument(SrmDocument document)
    {
        var display = new TargetDisplay(document);
        return document.MoleculeGroups.Select(group => ForGroup(document.Settings, display, group)).ToList();
    }

    private static TargetNode ForGroup(SrmSettings settings, TargetDisplay display, PeptideGroupDocNode group)
    {
        string icon = group.IsDecoy ? "ProteinDecoy"
            : !group.IsProteomic ? "MoleculeList"
            : group.IsPeptideList ? "PeptideList"
            : "Protein";
        // As PeptideGroupTreeNode: named by name, accession, preferred name or gene, as View > Proteins chooses
        return new TargetNode(settings, display, IdentityPath.ROOT, group, null, NodeIcons.Get(icon));
    }

    private TargetNode ForMolecule(PeptideDocNode molecule)
    {
        string icon = !molecule.IsProteomic ? "Molecule"
            : molecule.IsDecoy ? "PeptideDecoy"
            : molecule.HasLibInfo ? "PeptideLib"
            : "Peptide";
        return new TargetNode(_settings, Display, Path, molecule, molecule, NodeIcons.Get(icon));
    }

    private TargetNode ForPrecursor(TransitionGroupDocNode precursor)
    {
        string icon = precursor.IsDecoy ? "TransitionGroupDecoy"
            : precursor.HasLibInfo ? "TransitionGroupLib"
            : "TransitionGroup";
        return new TargetNode(_settings, Display, Path, precursor, _nodePep, NodeIcons.Get(icon));
    }

    private TargetNode ForTransition(TransitionDocNode transition)
    {
        string icon = transition.IsDecoy ? "FragmentDecoy"
            : transition.HasLibInfo ? "FragmentLib"
            : "Fragment";
        return new TargetNode(_settings, Display, Path, transition, _nodePep, NodeIcons.Get(icon));
    }

    private IReadOnlyList<TargetNode> CreateChildren()
    {
        return DocNode switch
        {
            PeptideGroupDocNode group => group.Molecules.Select(ForMolecule).ToList(),
            PeptideDocNode molecule => molecule.TransitionGroups.Select(ForPrecursor).ToList(),
            TransitionGroupDocNode precursor => precursor.Transitions.Select(ForTransition).ToList(),
            _ => Array.Empty<TargetNode>(),
        };
    }

    /// <summary>Name and value pairs describing the node, for the properties panel.</summary>
    public IEnumerable<(string Name, string Value)> Properties()
    {
        var culture = CultureInfo.CurrentCulture;
        switch (DocNode)
        {
            case PeptideGroupDocNode group:
                yield return ("Name", group.Name);
                if (!string.IsNullOrEmpty(group.Description))
                    yield return ("Description", group.Description);
                if (!string.IsNullOrEmpty(group.ProteinMetadata.Accession))
                    yield return ("Accession", group.ProteinMetadata.Accession);
                if (!string.IsNullOrEmpty(group.ProteinMetadata.Gene))
                    yield return ("Gene", group.ProteinMetadata.Gene);
                yield return (group.IsProteomic ? "Peptides" : "Molecules", group.MoleculeCount.ToString(culture));
                break;
            case PeptideDocNode molecule:
                if (molecule.IsProteomic)
                {
                    yield return ("Sequence", molecule.Peptide.Sequence);
                    yield return ("Modified sequence", molecule.ModifiedSequenceDisplay);
                    if (molecule.Peptide.Begin.HasValue)
                        yield return ("First position", (molecule.Peptide.Begin.Value + 1).ToString(culture));
                    yield return ("Missed cleavages", molecule.Peptide.MissedCleavages.ToString(culture));
                }
                else
                {
                    yield return ("Name", molecule.CustomMolecule.Name);
                    if (!string.IsNullOrEmpty(molecule.CustomMolecule.Formula))
                        yield return ("Formula", molecule.CustomMolecule.Formula);
                }
                yield return ("Precursors", molecule.TransitionGroupCount.ToString(culture));
                break;
            case TransitionGroupDocNode precursor:
                yield return ("Precursor m/z", precursor.PrecursorMz.Value.ToString("F4", culture));
                yield return ("Charge", precursor.TransitionGroup.PrecursorAdduct.ToString());
                yield return ("Label type", precursor.TransitionGroup.LabelType.ToString());
                yield return ("Transitions", precursor.TransitionCount.ToString(culture));
                break;
            case TransitionDocNode transition:
                yield return ("Ion", transition.Transition.FragmentIonName);
                yield return ("Charge", transition.Transition.Adduct.ToString());
                yield return ("Product m/z", transition.Mz.Value.ToString("F4", culture));
                break;
        }
    }
}
