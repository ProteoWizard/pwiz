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

using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.Database;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Optimization;
using pwiz.Skyline.Util;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTest
{
    /// <summary>
    /// Reads and writes optimization libraries (.optdb) against the libraries released Skyline
    /// versions wrote: <c>Rat_settings.optdb</c> in schema version 3, the current one;
    /// <c>Duplicates.optdb</c> and <c>DuplicatesSmallMol.optdb</c> in version 2, which stored
    /// the charges as INT; <c>OldConvertible.optdb</c> and <c>OldUnconvertible.optdb</c> in the
    /// old format, which had a product m/z in place of the fragment ion.
    /// </summary>
    [TestClass]
    public class OptimizationDbTest : AbstractUnitTest
    {
        private const string OPTIMIZE_ZIP_PATH = @"TestFunctional\OptimizeTest.zip";
        private const string FILES_TREE_DATA_PATH = @"TestFunctional\FilesTreeFormTest.data";
        private const string VERSION_3_FILE = @"Rat_settings.optdb";
        private static readonly string[] VERSION_2_FILES = { @"Duplicates.optdb", @"DuplicatesSmallMol.optdb" };
        private static readonly string[] OLD_FORMAT_FILES = { @"OldConvertible.optdb", @"OldUnconvertible.optdb" };

        [TestMethod]
        public void TestOptimizationDbStatementsPrepare()
        {
            var optimizeDir = new TestFilesDir(TestContext, OPTIMIZE_ZIP_PATH);
            var filesTreeDir = new TestFilesDir(TestContext, FILES_TREE_DATA_PATH);
            TestFilesDirs = new[] { optimizeDir, filesTreeDir };
            var currentFormatPaths = VERSION_2_FILES.Select(optimizeDir.GetTestPath)
                .Append(filesTreeDir.GetTestPath(VERSION_3_FILE))
                .Prepend(CreateEmptyLibrary(optimizeDir));
            foreach (var path in currentFormatPaths)
                AssertStatementsPrepare(path, false);
            foreach (var path in OLD_FORMAT_FILES.Select(optimizeDir.GetTestPath))
                AssertStatementsPrepare(path, true);
        }

        [TestMethod]
        public void TestOptimizationDbSchemaMatchesReleased()
        {
            TestFilesDir = new TestFilesDir(TestContext, FILES_TREE_DATA_PATH);
            string created;
            using (var connection = SqliteOperations.OpenConnection(CreateEmptyLibrary(TestFilesDir)))
            {
                created = SqliteSchemaTester.DescribeSchema(connection);
            }
            using (var connection = SqliteOperations.OpenConnection(TestFilesDir.GetTestPath(VERSION_3_FILE)))
            {
                using (var command = SqliteOperations.CreateCommand(connection, @"SELECT SchemaVersion FROM VersionInfo"))
                {
                    Assert.AreEqual((long) OptimizationDb.SCHEMA_VERSION_CURRENT, command.ExecuteScalar());
                }
                AssertEx.NoDiff(SqliteSchemaTester.DescribeSchema(connection), created);

                // The schema read from the file is the one the code declares as current
                var current = new OptimizationDbSchema();
                var read = new OptimizationDbSchema(connection);
                Assert.AreEqual(DescribeColumns(current.VersionInfo), DescribeColumns(read.VersionInfo));
                Assert.AreEqual(DescribeColumns(current.OptimizationLibrary), DescribeColumns(read.OptimizationLibrary));
            }
        }

        /// <summary>
        /// A library made by hand, with only some of the columns and a VersionInfo row that does
        /// not describe them, reads and writes the columns it has.
        /// </summary>
        [TestMethod]
        public void TestOptimizationDbHandMadeLibrary()
        {
            TestFilesDir = new TestFilesDir(TestContext, OPTIMIZE_ZIP_PATH);
            string path = TestFilesDir.GetTestPath(@"HandMade" + OptimizationDb.EXT);
            using (var connection = SqliteOperations.OpenConnection(path))
            {
                SqliteOperations.ExecuteNonQuery(connection, @"CREATE TABLE VersionInfo (SchemaVersion INT)");
                SqliteOperations.ExecuteNonQuery(connection, @"INSERT INTO VersionInfo VALUES (99)");
                SqliteOperations.ExecuteNonQuery(connection,
                    @"CREATE TABLE OptimizationLibrary (Id INTEGER PRIMARY KEY, PeptideModSeq TEXT, Charge TEXT, Value DOUBLE, Type INT)");
                SqliteOperations.ExecuteNonQuery(connection,
                    @"INSERT INTO OptimizationLibrary (PeptideModSeq, Charge, Value, Type) VALUES ('PEPTIDER', '2', 12.5, 1)");
            }
            AssertStatementsPrepare(path, false);

            var db = OptimizationDb.GetOptimizationDb(path, null, null);
            var read = db.GetOptimizations().ToArray();
            CollectionAssert.AreEqual(new[] { NewOptimization(@"PEPTIDER", 2, null, 0, 12.5) }, read);

            var added = read.Append(NewOptimization(@"ELVISK", 3, null, 0, 7.25)).ToArray();
            db.UpdateOptimizations(added, read);
            CollectionAssert.AreEquivalent(added, db.GetOptimizations().ToArray());
        }

        [TestMethod]
        public void TestOptimizationDbReadWrite()
        {
            TestFilesDir = new TestFilesDir(TestContext, OPTIMIZE_ZIP_PATH);

            // A library a released Skyline wrote reads its rows, ids included
            var released = OptimizationDb.GetOptimizationDb(TestFilesDir.GetTestPath(VERSION_2_FILES[0]), null, null)
                .GetOptimizations().ToArray();
            Assert.IsTrue(released.All(optimization => optimization.Id.HasValue));
            Assert.IsTrue(released.Contains(NewOptimization(@"AAC", 5, @"y2", 2, 10.0)));

            // Insert, then update, delete and insert in one call, then read back what was written
            string path = CreateEmptyLibrary(TestFilesDir);
            var db = OptimizationDb.GetOptimizationDb(path, null, null);
            var inserted = new[]
            {
                NewOptimization(@"PEPTIDER", 2, @"y4", 1, 12.5),
                NewOptimization(@"ELVISK", 3, @"b3", 1, double.NaN),
                NewOptimization(@"KEEPER", 2, null, 0, 7.25),
            };
            db.UpdateOptimizations(inserted, new DbOptimization[0]);
            var read = db.GetOptimizations().ToArray();
            CollectionAssert.AreEquivalent(inserted, read);

            var changed = read.Select(optimization => new DbOptimization(optimization)).ToList();
            changed[0].Value = 13.5;
            changed.RemoveAt(1);
            changed.Add(NewOptimization(@"NEWPEPK", 2, @"y3", 1, 20));
            db.UpdateOptimizations(changed, read);
            var reread = db.GetOptimizations().ToArray();
            CollectionAssert.AreEquivalent(changed, reread);
            Assert.AreEqual(13.5, reread.Single(optimization => optimization.Id == read[0].Id).Value);

            // A row someone else removed cannot be updated
            var stale = new DbOptimization(reread[0]) { Id = reread.Max(optimization => optimization.Id) + 1 };
            stale.Value = 1;
            AssertEx.ThrowsException<StaleRowException>(() => db.UpdateOptimizations(new[] { stale }, reread));
        }

        /// <summary>
        /// Reads the schema of the library at <paramref name="path"/>, checks that it is or is not
        /// the old format with a product m/z, and prepares every statement the code would issue
        /// against it.
        /// </summary>
        private static void AssertStatementsPrepare(string path, bool hasProductMz)
        {
            using var connection = SqliteOperations.OpenConnection(path);
            var schema = new OptimizationDbSchema(connection);
            Assert.AreEqual(hasProductMz, schema.HasProductMz, path);
            SqliteSchemaTester.AssertPrepare(connection, schema.Statements);
        }

        private static string DescribeColumns(SqliteTableSchema table)
        {
            return string.Join(@", ", table.Columns);
        }

        private static string CreateEmptyLibrary(TestFilesDir testFilesDir)
        {
            string path = testFilesDir.GetTestPath(@"Created" + OptimizationDb.EXT);
            OptimizationDb.CreateOptimizationDb(path);
            return path;
        }

        private static DbOptimization NewOptimization(string sequence, int charge, string fragmentIon, int productCharge, double value)
        {
            return new DbOptimization(OptimizationType.collision_energy, new Target(sequence), Adduct.FromChargeProtonated(charge),
                fragmentIon, productCharge == 0 ? Adduct.EMPTY : Adduct.FromChargeProtonated(productCharge), value);
        }
    }
}
