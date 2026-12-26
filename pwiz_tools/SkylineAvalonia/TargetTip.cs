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

using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using pwiz.Common.Chemistry;
using pwiz.ProteomeDatabase.API;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Util;

namespace pwiz.SkylineAvalonia;

/// <summary>
/// The data tips of the Targets tree, as the RenderTip methods of Skyline's tree nodes draw them: a protein's sequence with
/// its peptides, a peptide's place in it, a precursor's fragment ions, and a transition's ion. What the document has
/// is blue, the selected target red, and what the settings allow but the document does not have bold.
/// </summary>
internal static class TargetTip
{
    private const int SEQUENCE_LINE_LENGTH = 80;
    private const int MAX_SEQUENCE_LINES = 40;
    private const double MAX_WIDTH = 640;

    /// <summary>The tip of the target at <paramref name="path"/>, or null when there is nothing to tell of it.</summary>
    /// <param name="document">The document the target is in.</param>
    /// <param name="path">The path of the target.</param>
    /// <param name="selectedPath">The path of the target selected in the tree, or null.</param>
    public static Control? Create(SrmDocument document, IdentityPath path, IdentityPath? selectedPath)
    {
        var panel = new StackPanel { Spacing = 8, MaxWidth = MAX_WIDTH };
        var node = document.FindNode(path);
        if (node == null)
            return null;
        if (!node.Annotations.IsEmpty)
        {
            var details = new TipTable();
            if (!string.IsNullOrEmpty(node.Annotations.Note))
                details.AddDetail("Note", node.Annotations.Note);
            foreach (var annotation in node.Annotations.ListAnnotations())
                details.AddDetail(annotation.Key, annotation.Value);
            details.AddTo(panel);
        }
        switch (node)
        {
            case PeptideGroupDocNode nodeGroup:
                AddProtein(panel, document.Settings, nodeGroup, IdOnPath<Peptide>(selectedPath, SrmDocument.Level.Molecules));
                break;
            case PeptideDocNode nodePep:
                AddPeptide(panel, document.Settings, nodePep, IdOnPath<Transition>(selectedPath, SrmDocument.Level.Transitions));
                break;
            case TransitionGroupDocNode nodeGroup:
                AddPrecursor(panel, document.Settings, (PeptideDocNode)document.FindNode(path.Parent), nodeGroup,
                    IdOnPath<Transition>(selectedPath, SrmDocument.Level.Transitions));
                break;
            case TransitionDocNode nodeTran:
                AddTransition(panel, nodeTran);
                break;
        }
        return panel.Children.Count == 0 ? null : panel;
    }

    private static T? IdOnPath<T>(IdentityPath? path, SrmDocument.Level level) where T : Identity =>
        path != null && path.Length > (int)level ? path.GetIdentity((int)level) as T : null;

    private static void AddProtein(Panel panel, SrmSettings settings, PeptideGroupDocNode nodeGroup, Peptide? selected)
    {
        var details = new TipTable();
        details.AddDetail("Name", nodeGroup.Name);
        if (nodeGroup.PeptideGroup.Name != null && nodeGroup.Name != nodeGroup.PeptideGroup.Name)
            details.AddDetail("Original Name", nodeGroup.OriginalName);
        var metadata = nodeGroup.ProteinMetadata;
        details.AddDetail("Accession", metadata.Accession);
        details.AddDetail("Preferred Name", metadata.PreferredName);
        details.AddDetail("Gene", metadata.Gene);
        details.AddDetail("Species", metadata.Species);
        details.AddDetail("Description", metadata.Description);
        if (!string.IsNullOrEmpty(nodeGroup.PeptideGroup.Description) && nodeGroup.Description != nodeGroup.PeptideGroup.Description)
            details.AddDetail("Original Description", nodeGroup.OriginalDescription);
        details.AddTo(panel);
        if (nodeGroup.Id is not FastaSequence fastaSequence)
            return;

        // The last peptide over an amino acid tells its look, those chosen over those which could be
        var chosen = nodeGroup.Molecules.Select(nodePep => nodePep.Peptide).ToHashSet();
        var looks = new TipLook[fastaSequence.Sequence.Length];
        void Mark(Peptide peptide, TipLook look)
        {
            for (int i = peptide.Begin ?? 0; i < (peptide.End ?? 0); i++)
                looks[i] = look;
        }
        foreach (var nodePep in PopupPickList.GetFilteredPeptides(settings, nodeGroup))
            Mark(nodePep.Peptide, TipLook.choice);
        foreach (var peptide in chosen)
            Mark(peptide, TipLook.chosen);
        if (selected != null && chosen.Contains(selected))
            Mark(selected, TipLook.selected);
        panel.Children.Add(CreateSequence(fastaSequence.Sequence, looks));
    }

    private static TextBlock CreateSequence(string sequence, IReadOnlyList<TipLook> looks)
    {
        var textBlock = new TextBlock { FontFamily = new FontFamily("Consolas, Menlo, DejaVu Sans Mono, monospace"), FontSize = 11 };
        var text = new StringBuilder();
        var look = TipLook.normal;
        void AddRun()
        {
            if (text.Length > 0)
                textBlock.Inlines!.Add(CreateRun(text.ToString(), look));
            text.Clear();
        }
        int length = Math.Min(sequence.Length, SEQUENCE_LINE_LENGTH * MAX_SEQUENCE_LINES);
        for (int i = 0; i < length; i++)
        {
            if (looks[i] != look)
            {
                AddRun();
                look = looks[i];
            }
            if (i > 0 && i % SEQUENCE_LINE_LENGTH == 0)
                text.Append('\n');
            text.Append(sequence[i]);
        }
        AddRun();
        if (length < sequence.Length)
            textBlock.Inlines!.Add(new Run(" ..."));
        return textBlock;
    }

    private static void AddPeptide(Panel panel, SrmSettings settings, PeptideDocNode nodePep, Transition? selected)
    {
        var details = new TipTable();
        var peptide = nodePep.Peptide;
        if (peptide.IsCustomMolecule)
        {
            details.AddDetail("Molecule", nodePep.CustomMolecule.Name);
            details.AddDetail("Formula", nodePep.CustomMolecule.Formula);
            details.AddDetail("Neutral Mass", nodePep.CustomMolecule.GetMass(settings.TransitionSettings.Prediction.PrecursorMassType).ToString(CultureInfo.CurrentCulture));
            foreach (var id in nodePep.CustomMolecule.AccessionNumbers.AccessionNumbers)
                details.AddDetail(id.Key, id.Value);
            details.AddTo(panel);
            return;
        }
        if (peptide.Begin.HasValue)
        {
            details.AddDetail("Previous", peptide.PrevAA.ToString());
            details.AddDetail("First", (peptide.Begin.Value + 1).ToString(CultureInfo.CurrentCulture));
            details.AddDetail("Last", (peptide.End ?? 0).ToString(CultureInfo.CurrentCulture));
            details.AddDetail("Next", peptide.NextAA.ToString());
        }
        if (nodePep.Rank.HasValue)
            details.AddDetail("Rank", nodePep.Rank.Value.ToString(CultureInfo.CurrentCulture));
        details.AddTo(panel);
        if (nodePep.Children.Count == 1)
            AddPrecursor(panel, settings, nodePep, (TransitionGroupDocNode)nodePep.Children[0], selected);
    }

    private static void AddPrecursor(Panel panel, SrmSettings settings, PeptideDocNode nodePep, TransitionGroupDocNode nodeGroup, Transition? selected)
    {
        var details = new TipTable();
        var transitionGroup = nodeGroup.TransitionGroup;
        if (transitionGroup.IsCustomIon)
        {
            details.AddDetail("Molecule", nodeGroup.CustomMolecule.Name);
            details.AddDetail("Precursor charge", transitionGroup.PrecursorAdduct.ToString());
            details.AddDetail("Precursor m/z", FormatMz(nodeGroup.PrecursorMz));
            details.AddDetail("Formula", nodeGroup.CustomMolecule.Formula);
            details.AddTo(panel);
            return;
        }
        var target = transitionGroup.Peptide.Target;
        var modified = settings.GetPrecursorCalc(transitionGroup.LabelType, nodePep.ExplicitMods).GetModifiedSequenceDisplay(target);
        if (!Equals(modified, target))
            details.AddDetail("Modified", modified.Sequence);
        details.AddDetail("Precursor charge", transitionGroup.PrecursorAdduct.AdductCharge.ToString(CultureInfo.CurrentCulture));
        details.AddDetail("Precursor m/z", FormatMz(nodeGroup.PrecursorMz));
        details.AddDetail("Precursor mh+", FormatMz(nodeGroup.GetPrecursorIonMass()));
        if (transitionGroup.DecoyMassShift.HasValue)
            details.AddDetail("Decoy Mass Shift", transitionGroup.DecoyMassShift.Value.ToString(CultureInfo.CurrentCulture));
        if (nodeGroup.HasLibInfo)
        {
            foreach (var pair in nodeGroup.LibInfo.RankValues)
                details.AddDetail(pair.Key.Label, pair.Value);
        }
        details.AddTo(panel);
        CreateIonTable(settings, nodePep, nodeGroup, selected).AddTo(panel);
    }

    // The m/z of every ion of the types and charges the settings or the precursor have, N-terminal ions to the left
    // of the sequence, which reads down the middle, and C-terminal ions to its right
    private static TipTable CreateIonTable(SrmSettings settings, PeptideDocNode nodePep, TransitionGroupDocNode nodeGroup, Transition? selected)
    {
        var table = new TipTable();
        var transitionGroup = nodeGroup.TransitionGroup;
        var chosen = nodeGroup.Transitions.Select(nodeTran => nodeTran.Transition).ToHashSet();
        var choices = nodeGroup.GetPrecursorChoices(settings, nodePep.ExplicitMods, true).Cast<TransitionDocNode>()
            .Select(nodeTran => nodeTran.Transition).ToHashSet();
        var filter = settings.TransitionSettings.Filter;
        var fragments = chosen.Where(transition => Transition.IsPeptideFragment(transition.IonType)).ToList();
        var charges = filter.PeptideProductCharges.Where(charge => Math.Abs(charge.AdductCharge) <= Math.Abs(transitionGroup.PrecursorCharge) &&
                                                                   Math.Sign(charge.AdductCharge) == Math.Sign(transitionGroup.PrecursorCharge))
            .Concat(fragments.Select(transition => transition.Adduct)).Where(charge => charge.IsProteomic).Distinct().OrderBy(charge => charge).ToList();
        var types = Transition.GetTypePairs(filter.PeptideIonTypes.Where(Transition.IsPeptideFragment)
            .Concat(fragments.Select(transition => transition.IonType)).ToHashSet());
        if (charges.Count == 0 || types.Length == 0)
            return table;

        var columns = charges.SelectMany(charge => types.Select(type => (Type: type, Charge: charge))).ToList();
        var left = columns.Where(column => column.Type.IsNTerminal()).Reverse().ToList();
        var right = columns.Where(column => !column.Type.IsNTerminal()).ToList();
        TipCell Head((IonType Type, Adduct Charge) column) =>
            new(column.Type.GetLocalizedString().ToLower() + Transition.GetChargeIndicator(column.Charge), TipLook.choice);
        table.AddRow(left.Select(Head).Append(new TipCell("#", TipLook.choice)).Append(new TipCell("AA", TipLook.choice))
            .Append(new TipCell("#", TipLook.choice)).Concat(right.Select(Head)));

        var sequence = transitionGroup.Peptide.Target.Sequence;
        var masses = settings.GetFragmentCalc(transitionGroup.LabelType, nodePep.ExplicitMods).GetFragmentIonMasses(transitionGroup.Peptide.Target);
        TipLook LookOf(Transition transition) => Equals(transition, selected) ? TipLook.selected : chosen.Contains(transition) ? TipLook.chosen : TipLook.choice;
        TipCell Ion((IonType Type, Adduct Charge) column, int ordinal, int massIndex)
        {
            if (ordinal < 1 || ordinal >= sequence.Length)
                return new TipCell(string.Empty, TipLook.normal);
            var match = chosen.Concat(choices).FirstOrDefault(transition =>
                transition.IonType == column.Type && transition.Ordinal == ordinal && Equals(transition.Adduct, column.Charge));
            double mz = SequenceMassCalc.GetMZ(masses[column.Type, massIndex], column.Charge);
            return new TipCell(mz.ToString("F02", CultureInfo.CurrentCulture), match == null ? TipLook.normal : LookOf(match));
        }
        for (int i = 0; i < sequence.Length; i++)
        {
            int index = i;
            int fromEnd = sequence.Length - i;
            table.AddRow(left.Select(column => Ion(column, index + 1, index))
                .Append(new TipCell(index == sequence.Length - 1 ? string.Empty : (index + 1).ToString(CultureInfo.InvariantCulture), TipLook.normal))
                .Append(new TipCell(sequence.Substring(index, 1), TipLook.normal))
                .Append(new TipCell(index == 0 ? string.Empty : fromEnd.ToString(CultureInfo.InvariantCulture), TipLook.normal))
                .Concat(right.Select(column => Ion(column, fromEnd, index - 1))));
        }
        return table;
    }

    private static void AddTransition(Panel panel, TransitionDocNode nodeTran)
    {
        var details = new TipTable();
        var transition = nodeTran.Transition;
        details.AddDetail("Ion", transition.FragmentIonName);
        details.AddDetail("Charge", transition.IsCustom() ? transition.Adduct.ToString() : transition.Charge.ToString(CultureInfo.CurrentCulture));
        details.AddDetail("Product m/z", FormatMz(nodeTran.Mz));
        if (transition.DecoyMassShift.HasValue)
            details.AddDetail("Decoy Mass Shift", transition.DecoyMassShift.Value.ToString(CultureInfo.CurrentCulture));
        if (nodeTran.HasLoss)
            details.AddDetail("Loss", string.Join("\n", nodeTran.Losses.ToStrings()));
        if (nodeTran.HasLibInfo)
        {
            details.AddDetail("Library rank", nodeTran.LibInfo.Rank.ToString(CultureInfo.CurrentCulture));
            details.AddDetail("Library intensity", nodeTran.LibInfo.Intensity.ToString(nodeTran.LibInfo.Intensity < 10 ? "0.#" : "0", CultureInfo.CurrentCulture));
        }
        details.AddTo(panel);
    }

    private static string FormatMz(double mz) => mz.ToString("F04", CultureInfo.CurrentCulture);

    private enum TipLook { normal, choice, chosen, selected }

    private sealed record TipCell(string Text, TipLook Look);

    private static Run CreateRun(string text, TipLook look)
    {
        var run = new Run(text);
        if (look != TipLook.normal)
            run.FontWeight = FontWeight.Bold;
        if (look == TipLook.chosen)
            run.Foreground = Brushes.Blue;
        else if (look == TipLook.selected)
            run.Foreground = Brushes.Red;
        return run;
    }

    /// <summary>Rows of cells in columns as wide as their widest cell.</summary>
    private sealed class TipTable
    {
        private readonly List<List<TipCell>> _rows = new();
        private bool _isDetails;

        /// <summary>Adds a row with a name in bold and a value, unless the value is empty.</summary>
        public void AddDetail(string name, string? value)
        {
            _isDetails = true;
            if (!string.IsNullOrEmpty(value))
                AddRow(new[] { new TipCell(name, TipLook.choice), new TipCell(value, TipLook.normal) });
        }

        public void AddRow(IEnumerable<TipCell> cells) => _rows.Add(cells.ToList());

        public void AddTo(Panel panel)
        {
            if (_rows.Count == 0)
                return;
            var grid = new Grid { ColumnSpacing = 10 };
            for (int column = 0; column < _rows[0].Count; column++)
                grid.ColumnDefinitions.Add(new ColumnDefinition(_isDetails && column > 0 ? GridLength.Star : GridLength.Auto));
            for (int row = 0; row < _rows.Count; row++)
            {
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                for (int column = 0; column < _rows[row].Count; column++)
                {
                    var cell = _rows[row][column];
                    var text = new TextBlock
                    {
                        HorizontalAlignment = _isDetails ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                        TextWrapping = _isDetails ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    };
                    text.Inlines!.Add(CreateRun(cell.Text, cell.Look));
                    Grid.SetRow(text, row);
                    Grid.SetColumn(text, column);
                    grid.Children.Add(text);
                }
            }
            panel.Children.Add(grid);
        }
    }
}
