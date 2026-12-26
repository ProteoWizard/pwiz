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

using System.Text;
using System.Xml;
using System.Xml.Serialization;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;

namespace pwiz.SkylineAvalonia.Menus;

/// <summary>
/// As Skyline's Edit > Cut, Copy and Paste for the Targets tree: the selected targets go on the clipboard as
/// text and as document XML, and pasting adds document XML from the clipboard to the document after the
/// selected target, or a transition list pasted as text.
/// </summary>
internal sealed class TargetsClipboard
{
    /// <summary>As ClipboardEx.SKYLINE_FORMAT: the clipboard format of the document XML of copied targets.</summary>
    private static readonly DataFormat<string> SKYLINE_FORMAT = DataFormat.CreateStringPlatformFormat(@"Skyline Format");

    private readonly MainWindow _mainWindow;
    private readonly TargetTree _tree;

    public TargetsClipboard(MainWindow mainWindow, TargetTree tree)
    {
        _mainWindow = mainWindow;
        _tree = tree;
    }

    /// <summary>As Skyline's Edit > Cut: copies the selected targets, then deletes them as Edit > Delete does.</summary>
    public void Cut()
    {
        if (!Copy())
            return;
        _mainWindow.DeleteSelectedTargets();
    }

    /// <summary>
    /// As Skyline's Edit > Copy: puts the selected targets on the clipboard as text, one line each in the order
    /// they show, indented by depth below the shallowest, with a blank line where unselected targets above them
    /// lie between; a FASTA protein as its FASTA text. With it goes the document XML of the selection, without
    /// results, for pasting into Skyline. Returns false when nothing is selected.
    /// </summary>
    public bool Copy()
    {
        var document = _mainWindow.Document;
        var selected = _tree.SelectedNodes.ToHashSet();
        if (document == null || selected.Count == 0)
            return false;
        var rows = _tree.Rows;
        int shallowest = selected.Min(node => node.Depth);
        var textSb = new StringBuilder();
        int prevIndex = -1;
        for (int i = 0; i < rows.Count; i++)
        {
            var node = rows[i];
            if (!selected.Contains(node))
                continue;
            int lineBreaks = GetLineBreakCount(rows, selected, i, prevIndex);
            for (int j = 0; j < lineBreaks; j++)
                textSb.Append("\r\n");
            for (int j = 0; j < node.Depth - shallowest; j++)
                textSb.Append(@"    ");
            textSb.Append(GetNodeText(node));
            prevIndex = i;
        }

        bool selectionContainsProteins = selected.Any(node => node.DocNode is PeptideGroupDocNode);
        var docCopy = document.RemoveAllBut(selected.Select(node => node.DocNode));
        docCopy = docCopy.ChangeMeasuredResults(null);
        var stringWriter = new XmlStringWriter();
        using (var writer = new XmlTextWriter(stringWriter))
        {
            writer.Formatting = Formatting.Indented;
            new XmlSerializer(typeof(SrmDocument)).Serialize(writer, docCopy);
        }
        var sbData = new StringBuilder();
        sbData.Append(@"proteins-selected=").Append(selectionContainsProteins).AppendLine();
        sbData.AppendLine();
        sbData.Append(stringWriter);

        var item = new DataTransferItem();
        if (textSb.Length > 0)
            item.SetText(textSb.AppendLine().ToString());
        item.Set(SKYLINE_FORMAT, sbData.ToString());
        var data = new DataTransfer();
        data.Add(item);
        _mainWindow.Clipboard?.SetDataAsync(data);
        return true;
    }

    /// <summary>
    /// As Skyline's Edit > Paste: document XML copied from Skyline is added after the selected target, as
    /// peptides into a peptide list when only peptides were copied and the selection is in one, else as
    /// proteins, and the first added is selected; else text is taken for a transition list when it has columns
    /// with numbers, and other text as FASTA, proteins or peptides.
    /// </summary>
    public void Paste()
    {
        if (_mainWindow.Document == null || _mainWindow.Clipboard is not { } clipboard)
            return;
        clipboard.TryGetValueAsync(SKYLINE_FORMAT).ContinueWith(task =>
        {
            if (task.IsFaulted)
            {
                ShowMessage(@"Failed getting data from the clipboard.");
                return;
            }
            if (task.Result is { } dataSkyline)
            {
                PasteSkylineData(dataSkyline);
                return;
            }
            clipboard.TryGetTextAsync().ContinueWith(textTask =>
            {
                if (textTask.IsFaulted)
                {
                    ShowMessage(@"Failed getting data from the clipboard.");
                    return;
                }
                var text = textTask.Result?.Trim();
                if (string.IsNullOrEmpty(text))
                    return;
                try
                {
                    PasteText(text);
                }
                catch (Exception x)
                {
                    ShowMessage(x.Message);
                }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void PasteSkylineData(string dataSkyline)
    {
        if (_mainWindow.Document == null)
            return;
        var nodePaste = _tree.SelectedNode;
        bool pasteToPeptideList = false;
        int lineEnd = dataSkyline.IndexOfAny(new[] { '\r', '\n' });
        if (lineEnd >= 0 && dataSkyline.Substring(0, lineEnd).Equals(@"proteins-selected=False"))
        {
            if (nodePaste != null)
                pasteToPeptideList = !(nodePaste.Path.GetIdentity((int)SrmDocument.Level.MoleculeGroups) is FastaSequence);
        }

        IdentityPath? selectPath = null;
        try
        {
            _mainWindow.DocumentWindow.ModifyDocument(string.Format(@"Paste {0}", pasteToPeptideList ? @"peptides" : @"proteins"),
                doc => doc.ImportDocumentXml(new StringReader(dataSkyline.Substring(dataSkyline.IndexOf('<'))),
                    null,
                    MeasuredResults.MergeAction.remove,
                    false,
                    (_, _) => null,
                    nodePaste?.Path,
                    out selectPath,
                    out _,
                    pasteToPeptideList),
                docPair => AuditLogEntry.DiffDocNodes(MessageType.pasted_targets, docPair));
        }
        catch (Exception)
        {
            ShowMessage(@"Failed reading Skyline document from the clipboard.");
            return;
        }
        if (selectPath != null)
            _mainWindow.DocumentWindow.SelectedPath = selectPath;
    }

    /// <summary>
    /// As SkylineWindow.Paste(string) for text, read by <see cref="PastedText"/>: FASTA, a "&gt;&gt;" peptide list,
    /// a transition list, proteins as columns ending in their sequence, or amino acid sequences, which are peptides
    /// or a protein as it judges, or as a <see cref="PasteTypeDlg"/> asks.
    /// </summary>
    private void PasteText(string text)
    {
        if (_mainWindow.Document is not { } document)
            return;
        var pasted = PastedText.Read(text, document.Settings, _mainWindow.ModeUI);
        switch (pasted.Type)
        {
            case PastedTextType.peptide_list_fasta:
                ImportFasta(text, true);
                return;
            case PastedTextType.fasta:
                ImportFasta(text, false);
                return;
            case PastedTextType.transition_list:
                _mainWindow.ImportMassList(pasted.MassListInputs, @"Paste transition list");
                return;
            case PastedTextType.protein_columns:
                _ = _mainWindow.ImportFastaTextAsync(pasted.Text, false, @"Paste proteins");
                return;
        }
        if (pasted.ErrorMessage != null)
        {
            ShowMessage(pasted.ErrorMessage);
            return;
        }
        if (pasted.IsPeptideList is { } isPeptideList)
        {
            PasteSequences(text, isPeptideList);
            return;
        }
        new PasteTypeDlg().ShowDialog<bool?>(_mainWindow).ContinueWith(task =>
        {
            if (task.Result is { } peptideList)
                PasteSequences(text, peptideList);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void PasteSequences(string text, bool peptideList)
    {
        if (peptideList)
        {
            FilterPeptideList(text, filtered => ImportSequences(filtered, true));
            return;
        }
        ImportSequences(text, false);
    }

    // As SkylineWindow.Paste(string): the sequences under an unused name, as FASTA with ">>" for a custom name
    private void ImportSequences(string text, bool peptideList)
    {
        if (_mainWindow.Document is not { } document)
            return;
        var fasta = PastedText.SequencesToFasta(document, text, peptideList, out var errorMessage);
        if (fasta == null)
        {
            ShowMessage(errorMessage);
            return;
        }
        ImportFasta(fasta, peptideList);
    }

    private void ImportFasta(string text, bool peptideList)
    {
        _ = _mainWindow.ImportFastaTextAsync(text, peptideList, peptideList ? @"Paste peptide list" : @"Paste FASTA");
    }

    /// <summary>
    /// As EditMenu.FilterPeptideList: the pasted peptides, cleaned by <see cref="PastedText.FilterPeptideList"/>, go
    /// to <paramref name="paste"/>; when the peptide filter would not accept some, a
    /// <see cref="PasteFilteredPeptidesDlg"/> asks whether to leave them out, and Cancel pastes nothing.
    /// </summary>
    private void FilterPeptideList(string text, Action<string> paste)
    {
        if (_mainWindow.Document is not { } document)
            return;
        var peptides = PastedText.FilterPeptideList(text, document.Settings, out var errorMessage);
        if (peptides == null)
        {
            ShowMessage(errorMessage);
            return;
        }
        if (peptides.Filtered.Count == 0)
        {
            paste(TextUtil.LineSeparate(peptides.All));
            return;
        }
        new PasteFilteredPeptidesDlg(peptides.Filtered.ToList()).ShowDialog<bool?>(_mainWindow).ContinueWith(task =>
        {
            switch (task.Result)
            {
                case true:
                    if (peptides.Accepted.Count > 0)
                        paste(TextUtil.LineSeparate(peptides.Accepted));
                    break;
                case false:
                    paste(TextUtil.LineSeparate(peptides.All));
                    break;
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// As EditMenu.GetLineBreakCount: one line break before every node but the first, and a second where a
    /// shown, unselected node shallower than this one lies between it and the one before, unless that one is
    /// above it.
    /// </summary>
    private static int GetLineBreakCount(IReadOnlyList<TargetNode> rows, HashSet<TargetNode> selected, int curIndex, int prevIndex)
    {
        if (prevIndex < 0)
            return 0;
        var cur = rows[curIndex];
        var prev = rows[prevIndex];
        if (cur.Path.Length > prev.Path.Length && Equals(cur.Path.GetPathTo(prev.Depth), prev.Path))
            return 1;
        for (int i = curIndex; i > prevIndex; i--)
        {
            if (!selected.Contains(rows[i]) && rows[i].Depth < cur.Depth)
                return 2;
        }
        return 1;
    }

    /// <summary>As SrmTreeNode.GetNodeData's text: a FASTA protein's FASTA text under its name, else the node's text.</summary>
    private static string GetNodeText(TargetNode node)
    {
        if (node.DocNode is not PeptideGroupDocNode nodeGroup || nodeGroup.Id is not FastaSequence fastaSeq)
            return node.Text;
        string fastaText = fastaSeq.FastaFileText;
        // If protein has been renamed in the UI
        if (!Equals(nodeGroup.Name, fastaSeq.Name))
        {
            int oldNameLen = fastaSeq.Name?.Length ?? 0;
            fastaText = @">" + nodeGroup.Name + fastaText.Substring(oldNameLen + 1);
        }
        return fastaText;
    }

    private void ShowMessage(string message)
    {
        _ = MessageDialog.ShowAsync(_mainWindow, message, MainWindow.AppName);
    }
}
