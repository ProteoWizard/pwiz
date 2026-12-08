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

        /// <summary>
        /// What the table holds, written as a comment in <see cref="CreateStatement"/>; null for
        /// none. Not read from a file.
        /// </summary>
        public string Comment { get; set; }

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
        /// <remarks>
        /// A table with a <see cref="Comment"/> or a column with one is written a definition per
        /// line, each followed by its comment, as BiblioSpec writes its tables; a table without
        /// comments on one line.
        /// </remarks>
        public string CreateStatement()
        {
            var keys = Columns.Where(c => c.PrimaryKey).ToList();
            bool inlineKey = keys.Count == 1 && keys[0].AutoIncrement;
            var definitions = new List<(string Definition, string Comment)>();
            foreach (var column in Columns)
            {
                var definition = new StringBuilder(column.Name).Append(' ').Append(column.Type);
                if (inlineKey && column.PrimaryKey)
                    definition.Append(@" PRIMARY KEY AUTOINCREMENT");
                if (column.NotNull)
                    definition.Append(@" NOT NULL");
                if (column.Unique)
                    definition.Append(@" UNIQUE");
                definitions.Add((definition.ToString(), column.Comment));
            }
            if (!inlineKey && keys.Count > 0)
                definitions.Add((@"PRIMARY KEY (" + string.Join(@", ", keys.Select(c => c.Name)) + @")", null));
            foreach (var uniqueKey in UniqueKeys)
                definitions.Add((@"UNIQUE (" + string.Join(@", ", uniqueKey) + @")", null));
            foreach (var column in Columns.Where(c => c.References != null))
                definitions.Add((@"FOREIGN KEY (" + column.Name + @") REFERENCES " + column.References, null));

            var sql = new StringBuilder(@"CREATE TABLE ").Append(Name).Append(@" (");
            if (Comment == null && definitions.All(d => d.Comment == null))
                return sql.Append(string.Join(@", ", definitions.Select(d => d.Definition))).Append(')').ToString();
            AppendComment(sql, Comment);
            sql.Append('\n');
            for (int i = 0; i < definitions.Count; i++)
            {
                sql.Append(definitions[i].Definition);
                if (i < definitions.Count - 1)
                    sql.Append(',');
                AppendComment(sql, definitions[i].Comment);
                sql.Append('\n');
            }
            return sql.Append(')').ToString();
        }

        /// <summary>The ALTER TABLE that adds <paramref name="column"/> to the table.</summary>
        public string AddColumnStatement(SqliteColumnSchema column)
        {
            return $@"ALTER TABLE {Name} ADD COLUMN {column.Name} {column.Type}";
        }

        /// <summary><paramref name="comment"/> as an SQL comment, each of its lines a comment line of its own.</summary>
        private static void AppendComment(StringBuilder sql, string comment)
        {
            if (comment != null)
                sql.Append(@" -- ").Append(comment.Replace("\n", "\n-- "));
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
            return current.Columns.Where(column => !HasColumn(column.Name)).Select(AddColumnStatement).ToList();
        }
    }

    /// <summary>
    /// A table whose columns are the members of <typeparamref name="TColumn"/>: an enum that names
    /// the table with <see cref="SqliteTableAttribute"/> and declares each column with
    /// <see cref="SqliteColumnAttribute"/>, in the order of the table. Its methods take the enum,
    /// so a column of another table does not compile.
    /// </summary>
    public class SqliteTableSchema<TColumn> : SqliteTableSchema where TColumn : struct, Enum
    {
        /// <summary>Every member of the enum declared, in the order of the table, optional and replaced columns included.</summary>
        private static readonly IReadOnlyDictionary<TColumn, SqliteColumnSchema> DECLARED = DeclareColumns();

        /// <summary>The name of the table of <typeparamref name="TColumn"/>.</summary>
        public static string TableName
        {
            get { return TableNameOf(typeof(TColumn)); }
        }

        /// <summary>
        /// The table as the code declares it for the current format: its columns neither
        /// <see cref="SqliteColumnAttribute.Optional"/> nor <see cref="SqliteColumnAttribute.ReplacedBy"/>
        /// another.
        /// </summary>
        public SqliteTableSchema() : base(TableName, DECLARED.Values.Where(column => !column.Optional && column.ReplacedBy == null))
        {
            Comment = typeof(TColumn).GetCustomAttribute<SqliteTableAttribute>().Comment;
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
        public SqliteTableSchema(SqliteConnection connection) : base(connection, TableName)
        {
        }

        public bool HasColumn(TColumn column)
        {
            return HasColumn(column.ToString());
        }

        /// <summary>
        /// The name of the column of the table that holds <paramref name="column"/>: the column
        /// itself, or, where the table lacks it, a column it <see cref="SqliteColumnAttribute.ReplacedBy">replaced</see>
        /// that the table has; null when the table has neither.
        /// </summary>
        public string SourceOf(TColumn column)
        {
            string name = column.ToString();
            if (HasColumn(name))
                return name;
            return DECLARED.Values.FirstOrDefault(c => c.ReplacedBy == name && HasColumn(c.Name))?.Name;
        }

        /// <summary>The declaration of <paramref name="column"/>, whatever the table has.</summary>
        public static SqliteColumnSchema Declaration(TColumn column)
        {
            return DECLARED[column];
        }

        /// <summary>The ALTER TABLE that adds <paramref name="column"/>, an <see cref="SqliteColumnAttribute.Optional"/> one, to the table.</summary>
        public string AddColumnStatement(TColumn column)
        {
            return AddColumnStatement(Declaration(column));
        }

        /// <summary>The columns of <paramref name="columns"/> the table has, in the order given.</summary>
        public IList<TColumn> ColumnsPresent(IEnumerable<TColumn> columns)
        {
            return columns.Where(HasColumn).ToList();
        }

        /// <summary>The columns of the enum, in the order its members are declared.</summary>
        private static IReadOnlyDictionary<TColumn, SqliteColumnSchema> DeclareColumns()
        {
            var columns = new Dictionary<TColumn, SqliteColumnSchema>();
            var fields = typeof(TColumn).GetFields(BindingFlags.Public | BindingFlags.Static)
                .OrderBy(field => field.MetadataToken);
            foreach (var field in fields)
            {
                var attribute = field.GetCustomAttribute<SqliteColumnAttribute>() ??
                                throw new InvalidOperationException(string.Format(@"{0}.{1} has no SqliteColumn attribute", typeof(TColumn), field.Name));
                if (attribute.ReplacedBy != null && !Enum.IsDefined(typeof(TColumn), attribute.ReplacedBy))
                    throw new InvalidOperationException(string.Format(@"{0}.{1} is replaced by {2}, which is not a member", typeof(TColumn), field.Name, attribute.ReplacedBy));
                columns.Add((TColumn)field.GetValue(null), new SqliteColumnSchema(field.Name, attribute.Type)
                {
                    NotNull = attribute.NotNull,
                    PrimaryKey = attribute.PrimaryKey,
                    AutoIncrement = attribute.AutoIncrement,
                    Unique = attribute.Unique,
                    References = attribute.References == null ? null : TableNameOf(attribute.References),
                    Comment = attribute.Comment,
                    Optional = attribute.Optional,
                    ReplacedBy = attribute.ReplacedBy,
                });
            }
            return columns;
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

        /// <summary>What the column holds, written as a comment in the CREATE TABLE. Known only for a declared column.</summary>
        public string Comment { get; set; }

        /// <summary>Whether the column is added only when a writer has values for it. Known only for a declared column.</summary>
        public bool Optional { get; set; }

        /// <summary>The current column that holds what this one held in older files, or null. Known only for a declared column.</summary>
        public string ReplacedBy { get; set; }

        /// <summary>The column as a file reports it: name, type, NOT NULL and primary key, for comparing a declared table with a file's.</summary>
        public override string ToString()
        {
            return Name + @" " + Type + (NotNull ? @" NOT NULL" : string.Empty) + (PrimaryKey ? @" PRIMARY KEY" : string.Empty);
        }
    }
}
