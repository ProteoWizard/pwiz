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
using System.Xml;
using System.Xml.Serialization;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Util;
using pwiz.Skyline.Util.Extensions;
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
    /// As SkylineWindow.Paste(string) for text: FASTA, a "&gt;&gt;" peptide list, a transition list (text with
    /// columns, one of them numbers), proteins as columns ending in their sequence, or amino acid sequences.
    /// Sequences are a peptide list when their lines are no longer than the peptide filter allows, a protein when
    /// their lines are long, and otherwise a <see cref="PasteTypeDlg"/> asks which.
    /// </summary>
    private void PasteText(string text)
    {
        if (_mainWindow.Document is not { } document)
            return;
        if (text.StartsWith(PeptideGroupBuilder.PEPTIDE_LIST_PREFIX))
        {
            ImportFasta(text, true);
            return;
        }
        if (text.StartsWith(PeptideGroupBuilder.PROTEIN_SPEC_PREFIX))
        {
            CheckFastaSequences(text);
            ImportFasta(text, false);
            return;
        }
        var inputType = SmallMoleculeTransitionListCSVReader.IsPlausibleSmallMoleculeTransitionList(text, document.Settings, _mainWindow.ModeUI)
            ? SrmDocument.DOCUMENT_TYPE.small_molecules : SrmDocument.DOCUMENT_TYPE.proteomic;
        if (inputType == SrmDocument.DOCUMENT_TYPE.small_molecules &&
            MassListImporter.IsColumnar(text, out var formatProvider, out char separator, out _))
        {
            _mainWindow.ImportMassList(new MassListInputs(text, formatProvider, separator), @"Paste transition list");
            return;
        }
        // Text with numbers is not a sequence, while sequences may have tabs inside them
        if (MassListImporter.IsColumnar(Transition.StripChargeIndicators(text, TransitionGroup.MIN_PRECURSOR_CHARGE,
                TransitionGroup.MAX_PRECURSOR_CHARGE), out formatProvider, out separator, out var columnTypes))
        {
            // If no numeric type is found, try the second line. The first may be a header row.
            if (!MassListImporter.HasNumericColumn(columnTypes))
            {
                int endLine = text.IndexOf('\n');
                if (endLine != -1)
                    MassListImporter.IsColumnar(text.Substring(endLine + 1), out formatProvider, out separator, out columnTypes);
            }
            if (MassListImporter.HasNumericColumn(columnTypes))
            {
                _mainWindow.ImportMassList(new MassListInputs(text, formatProvider, separator), @"Paste transition list");
            }
            // Columns with numbers, but the first line missing
            else if (columnTypes.Length == 0)
            {
                throw new InvalidDataException(@"Could not read the pasted transition list.  Transition list must be in separated columns and cannot contain blank lines.");
            }
            // Name, Description, Sequence
            else if (columnTypes.Length <= 3 && columnTypes[columnTypes.Length - 1] != typeof(FastaSequence))
            {
                throw new InvalidDataException(TextUtil.LineSeparate(@"Protein sequence not found.",
                    @"The protein sequence must be the last value in each line."));
            }
            else
            {
                string textFasta;
                try
                {
                    textFasta = FastaImporter.ToFasta(text, separator);
                }
                catch (LineColNumberedIoException x)
                {
                    throw new InvalidDataException(x.Message, x);
                }
                _ = _mainWindow.ImportFastaTextAsync(textFasta, false, @"Paste proteins");
            }
            return;
        }
        PasteSequences(document, text);
    }

    /// <summary>
    /// As SkylineWindow.Paste(string) for FASTA: every protein must have amino acids, and nothing else but white
    /// space and '*', or an <see cref="InvalidDataException"/> says where.
    /// </summary>
    private static void CheckFastaSequences(string text)
    {
        string[] lines = text.Split('\n');
        int aa = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (line.StartsWith(PeptideGroupBuilder.PROTEIN_SPEC_PREFIX))
            {
                if (i > 0 && aa == 0)
                    throw new InvalidDataException(string.Format(CultureInfo.CurrentCulture, @"Empty sequence found at line {0}.", i + 1));
                aa = 0;
                continue;
            }
            foreach (char c in line)
            {
                if (AminoAcid.IsExAA(c))
                    aa++;
                else if (!char.IsWhiteSpace(c) && c != '*')
                    throw new InvalidDataException(UnexpectedCharacterMessage(c, i + 1));
            }
        }
    }

    // As SkylineWindow.Paste(string) for text with no header or columns: amino acid sequences
    private void PasteSequences(SrmDocument document, string text)
    {
        var lineLengths = new List<double>();
        int lineLen = 0;
        var textNoMods = FastaSequence.StripModifications(Transition.StripChargeIndicators(text,
            TransitionGroup.MIN_PRECURSOR_CHARGE, TransitionGroup.MAX_PRECURSOR_CHARGE, true));
        foreach (char c in textNoMods)
        {
            if (!AminoAcid.IsExAA(c) && !char.IsWhiteSpace(c) && c != '*' && c != '.')
            {
                ShowMessage(UnexpectedCharacterMessage(c, lineLengths.Count + 1));
                return;
            }
            if (c == '\n')
            {
                lineLengths.Add(lineLen);
                lineLen = 0;
            }
            else if (!char.IsWhiteSpace(c))
            {
                lineLen++;
            }
        }
        lineLengths.Add(lineLen);

        var filter = document.Settings.PeptideSettings.Filter;
        bool? peptideList = null;
        if (lineLengths.Count == 1 && lineLen < filter.MaxPeptideLength)
        {
            peptideList = true;
        }
        else
        {
            var stats = new Statistics(lineLengths);
            // All lines peptide length, or 3 out of 4
            if (stats.Max() <= filter.MaxPeptideLength ||
                (lineLengths.Count > 3 && stats.Percentile(0.75) <= filter.MaxPeptideLength))
            {
                peptideList = true;
            }
            // Probably a protein sequence, but asked about when the lines are short
            else if (stats.Mean() >= 40)
            {
                peptideList = false;
            }
        }
        if (peptideList.HasValue)
        {
            PasteSequences(text, peptideList.Value);
            return;
        }
        new PasteTypeDlg().ShowDialog<bool?>(_mainWindow).ContinueWith(task =>
        {
            if (task.Result is { } isPeptideList)
                PasteSequences(text, isPeptideList);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void PasteSequences(string text, bool peptideList)
    {
        if (peptideList)
        {
            FilterPeptideList(text, filtered => ImportSequences(filtered, true));
            return;
        }
        if (text.Contains(@"."))
        {
            ShowMessage(@"Unexpected character '.' found.");
            return;
        }
        ImportSequences(text, false);
    }

    // As SkylineWindow.Paste(string): the sequences under an unused name, as FASTA with ">>" for a custom name
    private void ImportSequences(string text, bool peptideList)
    {
        if (_mainWindow.Document is not { } document)
            return;
        string seqId = document.GetPeptideGroupId(peptideList);
        ImportFasta(PeptideGroupBuilder.PEPTIDE_LIST_PREFIX + TextUtil.LineSeparate(seqId, text), peptideList);
    }

    private void ImportFasta(string text, bool peptideList)
    {
        _ = _mainWindow.ImportFastaTextAsync(text, peptideList, peptideList ? @"Paste peptide list" : @"Paste FASTA");
    }

    /// <summary>
    /// As EditMenu.FilterPeptideList: the pasted peptides, cleaned of white space and flanking residues, go to
    /// <paramref name="paste"/>; when the peptide filter would not accept some, a
    /// <see cref="PasteFilteredPeptidesDlg"/> asks whether to leave them out, and Cancel pastes nothing.
    /// </summary>
    private void FilterPeptideList(string text, Action<string> paste)
    {
        if (_mainWindow.Document is not { } document)
            return;
        var settings = document.Settings;
        string[] pepSequences = text.Split('\n');
        var listAllPeptides = new List<string>();
        var listAcceptPeptides = new List<string>();
        var listFilterPeptides = new List<string>();
        for (int i = 0; i < pepSequences.Length; i++)
        {
            var charge = Transition.GetChargeFromIndicator(pepSequences[i].Trim(), TransitionGroup.MIN_PRECURSOR_CHARGE, TransitionGroup.MAX_PRECURSOR_CHARGE);
            string pepSeqMod = CleanPeptideSequence(Transition.StripChargeIndicators(pepSequences[i], TransitionGroup.MIN_PRECURSOR_CHARGE, TransitionGroup.MAX_PRECURSOR_CHARGE, true));
            string pepSeqClean = FastaSequence.StripModifications(pepSeqMod);
            if (!charge.IsEmpty)
                pepSeqMod += Transition.GetChargeIndicator(charge);
            if (string.IsNullOrEmpty(pepSeqMod))
                continue;
            if (pepSeqClean.Contains(@"."))
            {
                ShowMessage(UnexpectedCharacterMessage('.', i + 1));
                return;
            }
            listAllPeptides.Add(pepSeqMod);
            if (settings.Accept(pepSeqClean))
                listAcceptPeptides.Add(pepSeqMod);
            else
                listFilterPeptides.Add(pepSeqMod);
        }
        if (listFilterPeptides.Count == 0)
        {
            paste(TextUtil.LineSeparate(listAllPeptides));
            return;
        }
        new PasteFilteredPeptidesDlg(listFilterPeptides).ShowDialog<bool?>(_mainWindow).ContinueWith(task =>
        {
            switch (task.Result)
            {
                case true:
                    if (listAcceptPeptides.Count > 0)
                        paste(TextUtil.LineSeparate(listAcceptPeptides));
                    break;
                case false:
                    paste(TextUtil.LineSeparate(listAllPeptides));
                    break;
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// As EditMenu.CleanPeptideSequence: the sequence without white space outside modification brackets, and
    /// without the flanking residues of the form K.PEPTIDER.C.
    /// </summary>
    private static string CleanPeptideSequence(string s)
    {
        s = s.Trim();
        if (s.IndexOfAny(new[] { '\n', '\r', '\t', ' ', '.' }) == -1)
            return s;
        var sb = new StringBuilder();
        bool inParen = false;
        foreach (char c in s)
        {
            if (c == '[' || c == '{')
                inParen = true;
            if (c == ']' || c == '}')
                inParen = false;
            // Modification names can have spaces
            if (inParen || !char.IsWhiteSpace(c))
                sb.Append(c);
        }
        if (sb.Length > 4 && sb[1] == '.' && sb[sb.Length - 2] == '.')
        {
            sb.Remove(0, 2);
            sb.Remove(sb.Length - 2, 2);
        }
        return sb.ToString();
    }

    private static string UnexpectedCharacterMessage(char c, int line)
    {
        return string.Format(CultureInfo.CurrentCulture, @"Unexpected character '{0}' found on line {1}.", c, line);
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
