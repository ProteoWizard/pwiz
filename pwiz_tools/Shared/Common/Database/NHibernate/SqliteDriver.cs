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

using System.Data.Common;
using Microsoft.Data.Sqlite;
using NHibernate.Driver;
using NHibernate.Engine;
using pwiz.Common.SystemUtil;

namespace pwiz.Common.Database.NHibernate
{
    /// <summary>
    /// NHibernate driver for Microsoft.Data.Sqlite, which NHibernate has none of: the settings of
    /// its <see cref="SQLite20Driver"/> for System.Data.SQLite, on the Microsoft.Data.Sqlite types.
    /// </summary>
    public class SqliteDriver : DriverBase
    {
        public override DbConnection CreateConnection()
        {
            return new SqliteConnection();
        }

        public override DbCommand CreateCommand()
        {
            return new SqliteCommand();
        }

        /// <summary>
        /// A NaN property becomes NULL, as SQLite has always stored it, where Microsoft.Data.Sqlite
        /// would throw.
        /// </summary>
        public override void AdjustCommand(DbCommand command)
        {
            base.AdjustCommand(command);
            foreach (DbParameter parameter in command.Parameters)
                parameter.Value = SqliteValue.Of(parameter.Value);
        }

        public override IResultSetsCommand GetResultSetsCommand(ISessionImplementor session)
        {
            return new BasicResultSetsCommand(session);
        }

        public override bool UseNamedPrefixInSql => true;
        public override bool UseNamedPrefixInParameter => true;
        public override string NamedPrefix => @"@";
        public override bool SupportsMultipleOpenReaders => false;
        public override bool SupportsMultipleQueries => true;
        public override bool SupportsNullEnlistment => false;
        public override bool HasDelayedDistributedTransactionCompletion => true;
    }
}
