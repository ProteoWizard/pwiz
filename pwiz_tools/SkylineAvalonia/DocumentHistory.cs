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

using pwiz.Skyline.Model;

namespace pwiz.SkylineAvalonia;

/// <summary>
/// The undo and redo of a document's changes: each change keeps the document before it, and what the
/// change was, as Skyline's Edit > Undo names it. UI thread only.
/// </summary>
internal sealed class DocumentHistory
{
    private readonly List<(string Description, SrmDocument Document)> _undo = new();
    private readonly List<(string Description, SrmDocument Document)> _redo = new();

    /// <summary>What each change undo would take back, the latest first.</summary>
    public IReadOnlyList<string> UndoDescriptions => _undo.Select(entry => entry.Description).Reverse().ToList();

    /// <summary>What each change redo would make again, the next first.</summary>
    public IReadOnlyList<string> RedoDescriptions => _redo.Select(entry => entry.Description).Reverse().ToList();

    public int UndoCount => _undo.Count;
    public int RedoCount => _redo.Count;

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }

    /// <summary>Records a change from <paramref name="before"/>, which ends what could be redone.</summary>
    public void Record(string description, SrmDocument before)
    {
        _undo.Add((description, before));
        _redo.Clear();
    }

    /// <summary>The document from before the latest <paramref name="count"/> changes to <paramref name="current"/>.</summary>
    public SrmDocument Undo(int count, SrmDocument current)
    {
        if (count < 1 || count > _undo.Count)
            throw new ArgumentOutOfRangeException(nameof(count));
        for (int i = 0; i < count; i++)
            current = Move(_undo, _redo, current);
        return current;
    }

    /// <summary>The document after the next <paramref name="count"/> undone changes are made again.</summary>
    public SrmDocument Redo(int count, SrmDocument current)
    {
        if (count < 1 || count > _redo.Count)
            throw new ArgumentOutOfRangeException(nameof(count));
        for (int i = 0; i < count; i++)
            current = Move(_redo, _undo, current);
        return current;
    }

    private static SrmDocument Move(List<(string Description, SrmDocument Document)> from,
                                    List<(string Description, SrmDocument Document)> to, SrmDocument current)
    {
        var (description, document) = from[from.Count - 1];
        from.RemoveAt(from.Count - 1);
        to.Add((description, current));
        return document;
    }
}
