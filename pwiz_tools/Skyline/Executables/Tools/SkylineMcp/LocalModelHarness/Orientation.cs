/*
 * Original author: Nick Shulman <nicksh .at. uw.edu>,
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
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LocalModelHarness;

/// <summary>
/// A description of Skyline's current state, given to the model before it starts: the open
/// document, any dialog in the way, and what is typically done with a document in this state.
/// In a real implementation Skyline would produce this itself; here it is assembled from the
/// server's existing tools, to measure whether it helps before deciding what Skyline should say.
/// </summary>
public class Orientation
{
    private readonly McpToolHost _host;

    public Orientation(McpToolHost host)
    {
        _host = host;
    }

    /// <summary>
    /// Whether to name skyline_help topics in the suggestions (true in --compact mode).
    /// </summary>
    public bool MentionTopics { get; set; }

    public string Build()
    {
        var status = _host.CallTool(@"skyline_get_document_status", new JsonObject());
        var forms = _host.CallTool(@"skyline_get_open_forms", new JsonObject());

        var text = new StringBuilder();
        text.AppendLine(@"Current Skyline state:");
        foreach (var dialog in FindDialogs(forms.Text))
            text.AppendLine($@"- A dialog is open and must be handled first: {dialog}");
        foreach (var line in status.Text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
            text.AppendLine($@"- {line}");
        string suggestion = Suggest(status.Text);
        if (suggestion != null)
            text.AppendLine(suggestion);
        return text.ToString();
    }

    private string Suggest(string status)
    {
        // Precursors, not Peptides: a small molecule document has no peptides.
        int targets = ReadCount(status, @"Precursors");
        int replicates = ReadCount(status, @"Replicates");
        bool smallMolecules = status.IndexOf(@"small_molecules", StringComparison.OrdinalIgnoreCase) >= 0;

        string state;
        string topics;
        if (targets == 0)
        {
            state = @"The document has no targets yet. Typical next steps add them: a FASTA file, a transition list, or a peptide search.";
            topics = @"targets, command-line";
        }
        else if (replicates == 0)
        {
            state = @"The document has targets but no results. Typical next steps import results or export a method.";
            topics = @"command-line, reports, settings";
        }
        else
        {
            state = @"The document has targets and results. Typical work: reports, refinement (removing targets by a rule), peak review in graphs.";
            topics = @"reports, command-line, graphs, settings";
        }
        if (smallMolecules)
            state += @" It is a small molecule document: report columns use Molecule rather than Peptide names.";
        if (MentionTopics)
            state += $@" Relevant skyline_help topics: {topics}.";
        return state;
    }

    private static int ReadCount(string status, string label)
    {
        // The document status lists counts as "Label: N"; a missing count reads as 0.
        var match = Regex.Match(status, $@"{label}:\s*(\d+)");
        return match.Success ? int.Parse(match.Groups[1].Value) : 0;
    }

    private static IEnumerable<string> FindDialogs(string openForms)
    {
        // get_open_forms is tab-separated with a header: Type, Title, HasGraph, DockState, Id, IsNative, ...
        // Docked and main-window forms have a DockState; dialogs have none or "Dialog".
        foreach (var line in openForms.Split('\n').Skip(1))
        {
            var columns = line.TrimEnd('\r').Split('\t');
            if (columns.Length < 5)
                continue;
            string dockState = columns[3];
            if (dockState.Length == 0 || dockState == @"Dialog")
                yield return columns[4];
        }
    }
}
