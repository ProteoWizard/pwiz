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
using Avalonia.Media.Imaging;
using pwiz.Skyline.Model;

namespace pwiz.SkylineAvalonia;

/// <summary>
/// One node of the Targets tree: a protein or molecule list, a peptide or molecule, a precursor or a
/// transition, labelled as Skyline's SequenceTree labels it. Children are made when first asked
/// for, which is when the node is expanded, so a large document opens quickly.
/// </summary>
internal sealed class TargetNode : INotifyPropertyChanged
{
    private IReadOnlyList<TargetNode>? _children;
    private bool _isExpanded;
    // Set by Expand All, so the children are expanded when they are made, not all made at once
    private bool _expandNewChildren;

    private TargetNode(IdentityPath parentPath, DocNode docNode, string text, Bitmap? icon)
    {
        Path = new IdentityPath(parentPath, docNode.Id);
        DocNode = docNode;
        Text = text;
        Icon = icon;
    }

    /// <summary>Where the node is in the document, as Skyline's selection names it.</summary>
    public IdentityPath Path { get; }
    public DocNode DocNode { get; }
    public string Text { get; }
    public Bitmap? Icon { get; }

    public IReadOnlyList<TargetNode> Children
    {
        get
        {
            if (_children == null)
            {
                _children = CreateChildren();
                if (_expandNewChildren)
                {
                    foreach (var child in _children)
                        child.SetExpandedAll(true);
                }
            }
            return _children;
        }
    }

    /// <summary>
    /// Whether the node shows its children. The node keeps it, not its row in the tree, since the
    /// tree makes rows only for the nodes in view and reuses them as it scrolls.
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
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Expands or collapses the node and every node under it. Nodes not yet made are expanded as the
    /// tree makes them, when they come into view, so a large document expands at once.
    /// </summary>
    public void SetExpandedAll(bool expanded)
    {
        _expandNewChildren = expanded;
        if (_children != null)
        {
            foreach (var child in _children)
                child.SetExpandedAll(expanded);
        }
        IsExpanded = expanded;
    }

    public static IReadOnlyList<TargetNode> ForDocument(SrmDocument document)
    {
        return document.MoleculeGroups.Select(group => ForGroup(IdentityPath.ROOT, group)).ToList();
    }

    private static TargetNode ForGroup(IdentityPath parent, PeptideGroupDocNode group)
    {
        string icon = group.IsDecoy ? "ProteinDecoy"
            : !group.IsProteomic ? "MoleculeList"
            : group.IsPeptideList ? "PeptideList"
            : "Protein";
        return new TargetNode(parent, group, group.Name, NodeIcons.Get(icon));
    }

    private static TargetNode ForMolecule(IdentityPath parent, PeptideDocNode molecule)
    {
        string icon = !molecule.IsProteomic ? "Molecule"
            : molecule.IsDecoy ? "PeptideDecoy"
            : molecule.HasLibInfo ? "PeptideLib"
            : "Peptide";
        return new TargetNode(parent, molecule,PeptideDocNode.GetLabel(molecule, string.Empty), NodeIcons.Get(icon));
    }

    private static TargetNode ForPrecursor(IdentityPath parent, TransitionGroupDocNode precursor)
    {
        string icon = precursor.IsDecoy ? "TransitionGroupDecoy"
            : precursor.HasLibInfo ? "TransitionGroupLib"
            : "TransitionGroup";
        return new TargetNode(parent, precursor,TransitionGroupDocNode.GetLabel(precursor.TransitionGroup, precursor.PrecursorMz, string.Empty), NodeIcons.Get(icon));
    }

    private static TargetNode ForTransition(IdentityPath parent, TransitionDocNode transition)
    {
        string icon = transition.IsDecoy ? "FragmentDecoy"
            : transition.HasLibInfo ? "FragmentLib"
            : "Fragment";
        return new TargetNode(parent, transition,TransitionDocNode.GetLabel(transition, string.Empty), NodeIcons.Get(icon));
    }

    private IReadOnlyList<TargetNode> CreateChildren()
    {
        return DocNode switch
        {
            PeptideGroupDocNode group => group.Molecules.Select(node => ForMolecule(Path, node)).ToList(),
            PeptideDocNode molecule => molecule.TransitionGroups.Select(node => ForPrecursor(Path, node)).ToList(),
            TransitionGroupDocNode precursor => precursor.Transitions.Select(node => ForTransition(Path, node)).ToList(),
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
