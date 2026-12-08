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
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.Data.Sqlite;

namespace pwiz.Common.Database
{
    /// <summary>
    /// The columns of one table: either as a file on disk has them, read from the file itself,
    /// or as the code that writes the format declares them. What a file holds is decided by the
    /// columns it has, never by a version number it records, because files are also written by
    /// hand and by other tools, and their version numbers and columns do not always agree.
    /// </summary>
    public class SqliteTableSchema
    {
        /// <summary>
        /// The table <paramref name="tableName"/> as the database of <paramref name="connection"/>
        /// has it. A table the database lacks has no columns and does not <see cref="Exists"/>.
        /// </summary>
        public SqliteTableSchema(SqliteConnection connection, string tableName)
        {
            Name = tableName;
            var columns = new List<SqliteColumnSchema>();
            using (var command = SqliteOperations.CreateCommand(connection,
                       @"SELECT name, type, ""notnull"", pk FROM pragma_table_info(@table) ORDER BY cid"))
            {
                command.Parameters.AddWithValue(@"@table", tableName);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    columns.Add(new SqliteColumnSchema(reader.GetString(0), reader.GetString(1))
                    {
                        NotNull = reader.GetInt32(2) != 0,
                        PrimaryKey = reader.GetInt32(3) != 0,
                    });
                }
            }
            Columns = columns;
        }

        /// <summary>The table <paramref name="tableName"/> with the columns the code declares for it.</summary>
        public SqliteTableSchema(string tableName, IEnumerable<SqliteColumnSchema> columns)
        {
            Name = tableName;
            Columns = columns.ToList();
            UniqueKeys = new List<string[]>();
        }

        public string Name { get; }

        public IReadOnlyList<SqliteColumnSchema> Columns { get; }

        /// <summary>
        /// Groups of columns whose values together are unique, for <see cref="CreateStatement"/>;
        /// a single unique column is <see cref="SqliteColumnSchema.Unique"/> instead. Not read from
        /// a file.
        /// </summary>
        public IList<string[]> UniqueKeys { get; set; }

        public bool Exists
        {
            get { return Columns.Count > 0; }
        }

        /// <summary>Whether the table has <paramref name="column"/>, compared without case, as SQLite compares names.</summary>
        public bool HasColumn(string column)
        {
            return Columns.Any(c => string.Equals(c.Name, column, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The columns of <paramref name="columns"/> the table has, in the order given.</summary>
        public IList<string> ColumnsPresent(IEnumerable<string> columns)
        {
            return columns.Where(HasColumn).ToList();
        }

        /// <summary>
        /// The CREATE TABLE statement of the columns. A single primary key column that
        /// auto-increments is declared inline, since SQLite allows AUTOINCREMENT nowhere else;
        /// any other primary key is a table constraint, followed by the <see cref="UniqueKeys"/>
        /// and then the foreign keys, in the order NHibernate wrote them, so that SQLite numbers
        /// the indexes it makes for them as it did in files NHibernate created.
        /// </summary>
        public string CreateStatement()
        {
            var sql = new StringBuilder(@"CREATE TABLE ").Append(Name).Append(@" (");
            var keys = Columns.Where(c => c.PrimaryKey).ToList();
            bool inlineKey = keys.Count == 1 && keys[0].AutoIncrement;
            for (int i = 0; i < Columns.Count; i++)
            {
                var column = Columns[i];
                if (i > 0)
                    sql.Append(@", ");
                sql.Append(column.Name).Append(' ').Append(column.Type);
                if (inlineKey && column.PrimaryKey)
                    sql.Append(@" PRIMARY KEY AUTOINCREMENT");
                if (column.NotNull)
                    sql.Append(@" NOT NULL");
                if (column.Unique)
                    sql.Append(@" UNIQUE");
            }
            if (!inlineKey && keys.Count > 0)
                sql.Append(@", PRIMARY KEY (").Append(string.Join(@", ", keys.Select(c => c.Name))).Append(')');
            foreach (var uniqueKey in UniqueKeys)
                sql.Append(@", UNIQUE (").Append(string.Join(@", ", uniqueKey)).Append(')');
            foreach (var column in Columns.Where(c => c.References != null))
                sql.Append(@", FOREIGN KEY (").Append(column.Name).Append(@") REFERENCES ").Append(column.References);
            return sql.Append(')').ToString();
        }

        /// <summary>
        /// The statements that give this table, as a file has it, the columns of
        /// <paramref name="current"/>: the CREATE TABLE of <paramref name="current"/> when the
        /// file lacks the table, otherwise an ADD COLUMN for each column it lacks. A column the
        /// file has keeps its type, and a column only the file has stays. SQLite can add only a
        /// column that may be NULL and is not part of the key.
        /// </summary>
        public IEnumerable<string> UpgradeStatements(SqliteTableSchema current)
        {
            if (!Exists)
                return new[] { current.CreateStatement() };
            return current.Columns.Where(column => !HasColumn(column.Name))
                .Select(column => $@"ALTER TABLE {Name} ADD COLUMN {column.Name} {column.Type}").ToList();
        }
    }

    /// <summary>
    /// A table whose columns are the members of <typeparamref name="TColumn"/>: an enum that names
    /// the table with <see cref="SqliteTableAttribute"/> and declares each column of the current
    /// format with <see cref="SqliteColumnAttribute"/>, in the order of the table. Its methods take
    /// the enum, so a column of another table does not compile.
    /// </summary>
    public class SqliteTableSchema<TColumn> : SqliteTableSchema where TColumn : struct, Enum
    {
        /// <summary>The table as the code declares it for the current format.</summary>
        public SqliteTableSchema() : base(TableNameOf(typeof(TColumn)), DeclaredColumns())
        {
            foreach (var uniqueKey in typeof(TColumn).GetCustomAttributes<SqliteUniqueKeyAttribute>())
            {
                foreach (var column in uniqueKey.Columns)
                {
                    if (!Enum.IsDefined(typeof(TColumn), column))
                        throw new InvalidOperationException(string.Format(@"Unique key column {0} is not a member of {1}", column, typeof(TColumn)));
                }
                UniqueKeys.Add(uniqueKey.Columns);
            }
        }

        /// <summary>The table as the database of <paramref name="connection"/> has it.</summary>
        public SqliteTableSchema(SqliteConnection connection) : base(connection, TableNameOf(typeof(TColumn)))
        {
        }

        public bool HasColumn(TColumn column)
        {
            return HasColumn(column.ToString());
        }

        /// <summary>The columns of <paramref name="columns"/> the table has, in the order given.</summary>
        public IList<TColumn> ColumnsPresent(IEnumerable<TColumn> columns)
        {
            return columns.Where(HasColumn).ToList();
        }

        /// <summary>The columns of the enum, in the order its members are declared.</summary>
        private static IEnumerable<SqliteColumnSchema> DeclaredColumns()
        {
            var fields = typeof(TColumn).GetFields(BindingFlags.Public | BindingFlags.Static)
                .OrderBy(field => field.MetadataToken);
            foreach (var field in fields)
            {
                var attribute = field.GetCustomAttribute<SqliteColumnAttribute>() ??
                                throw new InvalidOperationException(string.Format(@"{0}.{1} has no SqliteColumn attribute", typeof(TColumn), field.Name));
                yield return new SqliteColumnSchema(field.Name, attribute.Type)
                {
                    NotNull = attribute.NotNull,
                    PrimaryKey = attribute.PrimaryKey,
                    AutoIncrement = attribute.AutoIncrement,
                    Unique = attribute.Unique,
                    References = attribute.References == null ? null : TableNameOf(attribute.References),
                };
            }
        }

        private static string TableNameOf(Type columnEnum)
        {
            return columnEnum.GetCustomAttribute<SqliteTableAttribute>()?.Name ??
                   throw new InvalidOperationException(string.Format(@"{0} has no SqliteTable attribute", columnEnum));
        }
    }

    /// <summary>
    /// One column of a <see cref="SqliteTableSchema"/>: its name and declared type, and whether it
    /// is NOT NULL or part of the primary key. Whether a key auto-increments is known only for a
    /// declared column: a file does not report it.
    /// </summary>
    public class SqliteColumnSchema
    {
        public SqliteColumnSchema(string name, string type)
        {
            Name = name;
            Type = type;
        }

        public string Name { get; }
        public string Type { get; }
        public bool NotNull { get; set; }
        public bool PrimaryKey { get; set; }
        public bool AutoIncrement { get; set; }

        /// <summary>Whether no two rows may have the same value. Known only for a declared column.</summary>
        public bool Unique { get; set; }

        /// <summary>
        /// The table whose primary key this column refers to, or null. Known only for a declared
        /// column.
        /// </summary>
        public string References { get; set; }

        /// <summary>The column as a file reports it: name, type, NOT NULL and primary key, for comparing a declared table with a file's.</summary>
        public override string ToString()
        {
            return Name + @" " + Type + (NotNull ? @" NOT NULL" : string.Empty) + (PrimaryKey ? @" PRIMARY KEY" : string.Empty);
        }
    }
}
