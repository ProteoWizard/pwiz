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
using pwiz.CommonMsData;

namespace Pwiz.Gui.DataSources;

/// <summary>What a <see cref="BrowserEntry"/> stands for.</summary>
public enum BrowserEntryKind
{
    /// <summary>A folder to navigate into: a directory, drive, remote folder or sample set.</summary>
    Folder,
    /// <summary>A mass spec data source, which may itself be a directory (Bruker .d, Waters .raw).</summary>
    Source,
    /// <summary>A remote account at the top level of remote browsing.</summary>
    Account,
    /// <summary>The "Add/Edit Accounts..." row after the remote accounts.</summary>
    EditAccounts,
}

/// <summary>One row of the data source browser.</summary>
public sealed class BrowserEntry
{
    /// <summary>An entry for <paramref name="uri"/>, which is null only for <see cref="BrowserEntryKind.EditAccounts"/>.</summary>
    public BrowserEntry(MsDataFileUri? uri, string name, string type, BrowserEntryKind kind)
    {
        Uri = uri;
        Name = name;
        Type = type;
        Kind = kind;
    }

    /// <summary>Where the entry leads: a folder to show, or a source to open.</summary>
    public MsDataFileUri? Uri { get; }
    /// <summary>The name shown.</summary>
    public string Name { get; }
    /// <summary>The source type, as the classifier or remote server names it.</summary>
    public string Type { get; }
    /// <summary>Whether this is a folder, a source or an account row.</summary>
    public BrowserEntryKind Kind { get; }
    /// <summary>Size in bytes; for a directory source, the total of its files.</summary>
    public ulong? Size { get; init; }
    /// <summary>Last modification time, when known.</summary>
    public DateTime? Modified { get; init; }

    /// <summary>True for entries that are navigated into rather than opened.</summary>
    public bool IsFolder => Kind is BrowserEntryKind.Folder or BrowserEntryKind.Account;
    /// <summary>True for a data source.</summary>
    public bool IsSource => Kind == BrowserEntryKind.Source;

    /// <summary>The Type column.</summary>
    public string TypeText => Kind switch
    {
        BrowserEntryKind.Folder => "Folder",
        BrowserEntryKind.Account => "Account",
        BrowserEntryKind.EditAccounts => string.Empty,
        _ => Type,
    };

    /// <summary>The Size column: sources only.</summary>
    public string SizeText => Size.HasValue && IsSource ? FormatSize(Size.Value) : string.Empty;

    /// <summary>The Date Modified column.</summary>
    public string ModifiedText => Modified?.ToString("g", CultureInfo.CurrentCulture) ?? string.Empty;

    /// <summary>A glyph standing in for an icon, so the list needs no image resources.</summary>
    public string Glyph => Kind switch
    {
        BrowserEntryKind.Folder => "\U0001F4C1",
        BrowserEntryKind.Account => "\U0001F310",
        BrowserEntryKind.EditAccounts => "✎",
        _ => "\U0001F4C4",
    };

    /// <inheritdoc/>
    public override string ToString() => Name;

    /// <summary>A byte count in B, KB, MB, GB or TB.</summary>
    public static string FormatSize(ulong bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double size = bytes;
        int unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return unit == 0
            ? string.Format(CultureInfo.CurrentCulture, "{0} {1}", bytes, units[0])
            : string.Format(CultureInfo.CurrentCulture, "{0:0.#} {1}", size, units[unit]);
    }
}
