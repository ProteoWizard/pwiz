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

using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.Database;
using pwiz.Common.SystemUtil;
using pwiz.ProteomeDatabase.API;
using pwiz.ProteomeDatabase.DataModel;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTest.Proteome
{
    /// <summary>
    /// Checks the SQL of background proteomes (.protdb) against the files released Skyline
    /// versions wrote: <c>celegans_mini.protdb</c> from before the protein metadata columns and
    /// the version table, <c>UniqueTest.protdb</c> in version 0.1 with the tables of an older
    /// digestion, and <c>Bacillus.protdb</c> in the current format.
    /// </summary>
    [TestClass]
    public class ProteomeDbSchemaTest : AbstractUnitTest
    {
        private const string PROTEOME_DB_ZIP_PATH = @"Test\Proteome\ProteomeDbTest.zip";
        private const string ANCIENT_FILE = @"celegans_mini.protdb";
        private const string UNIQUE_ZIP_PATH = @"TestFunctional\UniquePeptidesDialogTest.zip";
        private const string OLD_DIGESTION_FILE = @"UniqueTest.protdb";
        private const string BACKGROUND_PROTEOME_ZIP_PATH = @"TestFunctional\OpenDocWithBackgroundProteomeTest.zip";
        private const string CURRENT_FILE = @"Bacillus.protdb";

        [TestMethod]
        public void TestProteomeDbStatementsPrepare()
        {
            var proteomeDbDir = new TestFilesDir(TestContext, PROTEOME_DB_ZIP_PATH);
            var uniqueDir = new TestFilesDir(TestContext, UNIQUE_ZIP_PATH);
            var backgroundProteomeDir = new TestFilesDir(TestContext, BACKGROUND_PROTEOME_ZIP_PATH);
            TestFilesDirs = new[] { proteomeDbDir, uniqueDir, backgroundProteomeDir };

            // Opening a file from before the metadata columns adds them and the version table
            string ancientPath = proteomeDbDir.GetTestPath(ANCIENT_FILE);
            using (var connection = SqliteOperations.OpenConnection(ancientPath))
            {
                var ancient = new ProteomeDbSchema(connection);
                Assert.IsFalse(ancient.VersionInfo.Exists);
                Assert.IsFalse(ancient.ProteinName.HasColumn(nameof(DbProteinName.Gene)));
            }
            var upgraded = AssertStatementsPrepare(ancientPath);
            Assert.IsTrue(upgraded.VersionInfo.Exists);
            Assert.IsTrue(upgraded.ProteinName.HasColumn(nameof(DbProteinName.Gene)));
            Assert.IsFalse(upgraded.IsDigested);

            Assert.IsFalse(AssertStatementsPrepare(uniqueDir.GetTestPath(OLD_DIGESTION_FILE)).IsDigested);
            Assert.IsTrue(AssertStatementsPrepare(backgroundProteomeDir.GetTestPath(CURRENT_FILE)).IsDigested);
            Assert.IsTrue(AssertStatementsPrepare(CreateEmptyDatabase(proteomeDbDir)).IsDigested);
        }

        [TestMethod]
        public void TestProteomeDbSchemaMatchesReleased()
        {
            TestFilesDir = new TestFilesDir(TestContext, BACKGROUND_PROTEOME_ZIP_PATH);
            string path = CreateEmptyDatabase(TestFilesDir);
            string created;
            using (var connection = SqliteOperations.OpenConnection(path))
            {
                created = SqliteSchemaTester.DescribeSchema(connection);
            }
            using (var connection = SqliteOperations.OpenConnection(TestFilesDir.GetTestPath(CURRENT_FILE)))
            {
                AssertEx.NoDiff(SqliteSchemaTester.DescribeSchema(connection), created);

                // The schema read from the file is the one the code declares as current
                var current = new ProteomeDbSchema();
                var read = new ProteomeDbSchema(connection);
                Assert.AreEqual(DescribeColumns(current.VersionInfo), DescribeColumns(read.VersionInfo));
                Assert.AreEqual(DescribeColumns(current.Protein), DescribeColumns(read.Protein));
                Assert.AreEqual(DescribeColumns(current.ProteinName), DescribeColumns(read.ProteinName));
                Assert.AreEqual(DescribeColumns(current.ProteinAnnotation), DescribeColumns(read.ProteinAnnotation));
                Assert.AreEqual(DescribeColumns(current.Subsequence), DescribeColumns(read.Subsequence));
            }
        }

        /// <summary>
        /// Creating a proteome in a file that already is one, as Skyline does when the user
        /// chooses to overwrite it, leaves no protein of the old one.
        /// </summary>
        [TestMethod]
        public void TestProteomeDbCreateOverwrites()
        {
            TestFilesDir = new TestFilesDir(TestContext, PROTEOME_DB_ZIP_PATH);
            string path = CreateEmptyDatabase(TestFilesDir);
            using (var proteomeDb = ProteomeDb.OpenProteomeDb(path))
            {
                IProgressStatus status = new ProgressStatus(string.Empty);
                using var reader = new StreamReader(TestFilesDir.GetTestPath(@"tiny.fasta"));
                proteomeDb.AddFastaFile(reader, new SilentProgressMonitor(), ref status, false);
                Assert.AreNotEqual(0, proteomeDb.GetProteinCount());
            }
            using (var proteomeDb = ProteomeDb.CreateProteomeDb(path))
            {
                Assert.AreEqual(0, proteomeDb.GetProteinCount());
                Assert.IsTrue(proteomeDb.IsDigested());
            }
        }

        /// <summary>
        /// Opens the proteome at <paramref name="path"/>, which upgrades a file of an older
        /// format, and prepares every statement the code would issue against it.
        /// </summary>
        private static ProteomeDbSchema AssertStatementsPrepare(string path)
        {
            using (ProteomeDb.OpenProteomeDb(path))
            {
            }
            using var connection = SqliteOperations.OpenConnection(path);
            var schema = new ProteomeDbSchema(connection);
            SqliteSchemaTester.AssertPrepare(connection, schema.Statements);
            return schema;
        }

        private static string DescribeColumns(SqliteTableSchema table)
        {
            return string.Join(@", ", table.Columns);
        }

        private static string CreateEmptyDatabase(TestFilesDir testFilesDir)
        {
            string path = testFilesDir.GetTestPath(@"Created" + ProteomeDb.EXT_PROTDB);
            using (ProteomeDb.CreateProteomeDb(path))
            {
            }
            return path;
        }
    }
}
