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

namespace Pwiz.Gui.DataSources;

/// <summary>
/// Types sources the way a reader list names them, so a "Sources of type" filter built from the
/// same names matches. Files are typed by extension alone, which costs no file access; directories
/// still need DataSourceUtil's look inside to tell a Bruker or Waters acquisition from an ordinary
/// folder that happens to end in .d or .raw.
/// </summary>
public sealed class ExtensionSourceClassifier : SourceClassifier
{
    private readonly List<(string Extension, string Type)> _extensionTypes; // longest extension first

    /// <summary>A classifier for the readers' (type, extension) pairs.</summary>
    public ExtensionSourceClassifier(IEnumerable<(string Type, string Extension)> extensionsByType)
    {
        _extensionTypes = extensionsByType
            .Select(pair => (pair.Extension.ToLowerInvariant(), pair.Type))
            .OrderByDescending(pair => pair.Item1.Length)
            .ToList();
    }

    /// <summary>The types that have file extensions, for the type filter.</summary>
    public IEnumerable<string> SourceTypes => _extensionTypes.Select(pair => pair.Type).Distinct();

    private string? TypeByExtension(string name)
    {
        foreach (var (extension, type) in _extensionTypes)
        {
            if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                return type;
        }
        return null;
    }

    /// <inheritdoc/>
    public override string? ClassifyFile(FileInfo file)
    {
        // "x.mzML.gz" is gzipped mzML, which the readers take.
        var name = file.Name.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? file.Name[..^3] : file.Name;
        return TypeByExtension(name);
    }

    /// <inheritdoc/>
    public override string? ClassifyDirectory(DirectoryInfo directory)
    {
        var type = base.ClassifyDirectory(directory);
        return type == null ? null : TypeByExtension(directory.Name) ?? type;
    }
}
