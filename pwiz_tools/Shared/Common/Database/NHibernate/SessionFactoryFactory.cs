/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2009 University of Washington - Seattle, WA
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
using System.Data;
using System.Linq;
using Microsoft.Data.Sqlite;
using NHibernate;
using NHibernate.Cfg;
using NHibernate.Dialect;

namespace pwiz.Common.Database.NHibernate
{
    public static class SessionFactoryFactory
    {
        private const string DEFAULT_SCHEMA_FILENAME = "mapping.xml";

        public static ISessionFactory CreateSessionFactory(string path, Type typeDb, bool createSchema)
        {
            return CreateSessionFactory(path, typeDb, DEFAULT_SCHEMA_FILENAME, createSchema);
        }

        public static ISessionFactory CreateSessionFactory(string path, Type typeDb, string schemaFilename, bool createSchema)
        {
            return GetConfiguration(path, typeDb, schemaFilename, createSchema).BuildSessionFactory();
        }

        public static Configuration GetConfiguration(string path, Type typeDb, bool createSchema)
        {
            return GetConfiguration(path, typeDb, DEFAULT_SCHEMA_FILENAME, createSchema);
        }

        public static Configuration GetConfiguration(string path, Type typeDb, string schemaFilename, bool createSchema)
        {
            // NHibernate's SQLite20Driver turned foreign keys on for every connection it opened
            var connectionString = SQLiteConnectionStringBuilderFromFilePath(path);
            connectionString.ForeignKeys = true;
            var configuration = new Configuration()
                //.SetProperty("show_sql", "true")
                //.SetProperty("generate_statistics", "true")
                .SetProperty(@"dialect", typeof(SQLiteDialect).AssemblyQualifiedName)
                .SetProperty(@"connection.connection_string", connectionString.ToString())
                .SetProperty(@"connection.driver_class", typeof(SqliteDriver).AssemblyQualifiedName)
                .SetProperty(@"connection.provider", typeof(global::NHibernate.Connection.DriverConnectionProvider).AssemblyQualifiedName)
                // Importing the database's reserved words reads GetSchema metadata collections,
                // which Microsoft.Data.Sqlite does not have.
                .SetProperty(@"hbm2ddl.keywords", @"none");
            if (createSchema)
                configuration.SetProperty(@"hbm2ddl.auto", @"create");
            return ConfigureMappings(configuration, typeDb, schemaFilename);
        }

        /// <summary>
        /// Returns a ConnectionStringBuilder for the database file at the specified path, as given:
        /// a UNC or long path needs no escaping. Pooling is off, so a database file is closed when
        /// its connection is and can then be moved or deleted. Foreign keys are not enforced, as
        /// System.Data.SQLite did not enforce them on a connection opened directly: the SQLite library
        /// Microsoft.Data.Sqlite loads turns them on.
        /// </summary>
        public static SqliteConnectionStringBuilder SQLiteConnectionStringBuilderFromFilePath(string path)
        {
            return new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Pooling = false,
                ForeignKeys = false,
            };
        }
        public static Configuration ConfigureMappings(Configuration configuration, Type typeDb, string schemaFilename = DEFAULT_SCHEMA_FILENAME)
        {
            var assembly = typeDb.Assembly;
            configuration.SetDefaultAssembly(assembly.FullName);
            configuration.SetDefaultNamespace(typeDb.Namespace);
            using (var stream = assembly.GetManifestResourceStream(typeDb.Namespace + @"." + schemaFilename))
                return configuration.AddInputStream(stream);
        }

        /// <summary>
        /// Creates the mapped tables, with their indexes, that the database does not have yet.
        /// NHibernate's SchemaUpdate cannot do this on Microsoft.Data.Sqlite, because it reads the
        /// existing schema through GetSchema metadata collections, which that provider does not have.
        /// </summary>
        public static void CreateMissingTables(Configuration configuration, IDbConnection connection)
        {
            var dialect = Dialect.GetDialect(configuration.Properties);
            var mapping = configuration.BuildMapping(dialect);
            var tables = configuration.ClassMappings.Select(persistentClass => persistentClass.Table)
                .Concat(configuration.CollectionMappings.Select(collection => collection.CollectionTable))
                .Where(table => table != null && table.IsPhysicalTable)
                .Distinct();
            foreach (var table in tables)
            {
                if (SqliteOperations.TableExists(connection, table.Name))
                    continue;
                ExecuteNonQuery(connection, table.SqlCreateString(dialect, mapping, null, null));
                foreach (var index in table.IndexIterator)
                    ExecuteNonQuery(connection, index.SqlCreateString(dialect, mapping, null, null));
            }
        }

        private static void ExecuteNonQuery(IDbConnection connection, string sql)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
    }
}
