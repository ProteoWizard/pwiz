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

using pwiz.CommonMsData;

namespace Pwiz.Gui.DataSources;

/// <summary>
/// Decides which files and directories the browser lists as data sources, and their type names.
/// Called on a background thread, once per directory entry.
/// </summary>
public class SourceClassifier
{
    /// <summary>The type of a file data source, or null when the file is not one.</summary>
    public virtual string? ClassifyFile(FileInfo file)
    {
        var type = DataSourceUtil.GetSourceType(file);
        return DataSourceUtil.IsUnknownType(type) ? null : type;
    }

    /// <summary>The type of a directory data source (Waters .raw, Bruker .d...), or null for an ordinary folder.</summary>
    public virtual string? ClassifyDirectory(DirectoryInfo directory)
    {
        var type = DataSourceUtil.GetSourceType(directory);
        return DataSourceUtil.IsFolderType(type) ? null : type;
    }
}
