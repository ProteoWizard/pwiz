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

using pwiz.Common.Database;

// The member names are the column names of files every released Skyline wrote: never rename one.
namespace pwiz.ProteomeDatabase.DataModel
{
    /// <summary>The version a proteome records, added with the protein metadata columns; Skyline reads only its major version, to refuse a newer file.</summary>
    [SqliteTable(@"ProteomeDbSchemaVersion")]
    public enum SchemaVersionColumn
    {
        [SqliteColumn(@"INTEGER", PrimaryKey = true, AutoIncrement = true)] Id,
        [SqliteColumn(@"INT")] SchemaVersionMajor,
        [SqliteColumn(@"INT")] SchemaVersionMinor,
    }

    /// <summary>A protein sequence; <see cref="DbProtein"/> is a row.</summary>
    [SqliteTable(@"ProteomeDbProtein")]
    public enum ProteinColumn
    {
        [SqliteColumn(@"INTEGER", PrimaryKey = true, AutoIncrement = true)] Id,
        [SqliteColumn(@"INT", NotNull = true)] Version,
        [SqliteColumn(@"TEXT", Unique = true)] Sequence,
    }

    /// <summary>
    /// A name of a protein, with the metadata found for it; <see cref="DbProteinName"/> is a row.
    /// The columns from <see cref="PreferredName"/> on were added later and are absent from
    /// older files.
    /// </summary>
    [SqliteTable(@"ProteomeDbProteinName")]
    public enum ProteinNameColumn
    {
        [SqliteColumn(@"INTEGER", PrimaryKey = true, AutoIncrement = true)] Id,
        [SqliteColumn(@"INT", NotNull = true)] Version,
        [SqliteColumn(@"BIGINT", References = typeof(ProteinColumn))] Protein,
        [SqliteColumn(@"BOOL")] IsPrimary,
        [SqliteColumn(@"TEXT", Unique = true)] Name,
        [SqliteColumn(@"TEXT")] Description,
        [SqliteColumn(@"TEXT")] PreferredName,
        [SqliteColumn(@"TEXT")] Accession,
        [SqliteColumn(@"TEXT")] Gene,
        [SqliteColumn(@"TEXT")] Species,
        [SqliteColumn(@"TEXT")] WebSearchStatus,
    }

    /// <summary>A table every released Skyline created and none has read or written.</summary>
    [SqliteTable(@"ProteomeDbProteinAnnotation")]
    [SqliteUniqueKey(nameof(ProteinAnnotationColumn.Protein), nameof(ProteinAnnotationColumn.Name))]
    public enum ProteinAnnotationColumn
    {
        [SqliteColumn(@"INTEGER", PrimaryKey = true, AutoIncrement = true)] Id,
        [SqliteColumn(@"INT", NotNull = true)] Version,
        [SqliteColumn(@"BIGINT", References = typeof(ProteinColumn))] Protein,
        [SqliteColumn(@"TEXT")] Name,
        [SqliteColumn(@"TEXT")] Value,
    }

    /// <summary>
    /// A short sequence and the ids of the proteins that contain it, present only in a digested
    /// proteome; <see cref="DbSubsequence"/> is a row.
    /// </summary>
    [SqliteTable(@"ProteomeDbSubsequence")]
    public enum SubsequenceColumn
    {
        [SqliteColumn(@"TEXT", NotNull = true, PrimaryKey = true)] Sequence,
        [SqliteColumn(@"BLOB")] ProteinIdBytes,
    }
}
