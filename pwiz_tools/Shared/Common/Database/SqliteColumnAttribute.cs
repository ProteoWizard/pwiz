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

using System;

namespace pwiz.Common.Database
{
    /// <summary>
    /// Names the table whose columns are the members of the enum it is on. Each member is a
    /// column of the same name, declared with <see cref="SqliteColumnAttribute"/>, in the order
    /// the table has them.
    /// </summary>
    [AttributeUsage(AttributeTargets.Enum)]
    public sealed class SqliteTableAttribute : Attribute
    {
        public SqliteTableAttribute(string name)
        {
            Name = name;
        }

        public string Name { get; }
    }

    /// <summary>
    /// A group of columns of the table of the enum it is on whose values together are unique,
    /// named with <c>nameof</c> on the members of that enum. A single unique column is
    /// <see cref="SqliteColumnAttribute.Unique"/> instead.
    /// </summary>
    [AttributeUsage(AttributeTargets.Enum, AllowMultiple = true)]
    public sealed class SqliteUniqueKeyAttribute : Attribute
    {
        public SqliteUniqueKeyAttribute(params string[] columns)
        {
            Columns = columns;
        }

        public string[] Columns { get; }
    }

    /// <summary>
    /// Declares the enum member it is on as a column of the current format, with its SQL type
    /// and constraints.
    /// </summary>
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class SqliteColumnAttribute : Attribute
    {
        public SqliteColumnAttribute(string type)
        {
            Type = type;
        }

        public string Type { get; }
        public bool NotNull { get; set; }
        public bool PrimaryKey { get; set; }
        public bool AutoIncrement { get; set; }
        public bool Unique { get; set; }

        /// <summary>
        /// The column enum of the table whose primary key this column refers to, or null.
        /// </summary>
        public Type References { get; set; }
    }
}
