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
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.Database;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Irt;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTest
{
    /// <summary>
    /// Reads and writes iRT databases (.irtdb) against the databases released Skyline versions
    /// wrote: <c>iRTCalculatorDB.irtdb</c> in schema version 2, the current one, with a
    /// DocumentXml table; <c>MinimizeIrtTestIrtdb.irtdb</c> and <c>apoa1.irtdb</c> in version 1, the
    /// latter with the peptide index under its first name.
    /// </summary>
    [TestClass]
    public class IrtDbTest : AbstractUnitTest
    {
        private const string WATERS_ZIP_PATH = @"TestFunctional\WatersConnectMethodExportTest.zip";
        private const string CURRENT_FILE = @"iRTCalculatorDB.irtdb";
        private const string MINIMIZE_ZIP_PATH = @"TestFunctional\MinimizeIrtTest.zip";
        private const string VERSION_1_FILE = @"MinimizeIrtTestIrtdb.irtdb";
        private const string ADD_LIBRARY_ZIP_PATH = @"TestFunctional\AddLibraryTest.zip";
        private const string FIRST_INDEX_FILE = @"apoa1.irtdb";

        [TestMethod]
        public void TestIrtDbStatementsPrepare()
        {
            var watersDir = new TestFilesDir(TestContext, WATERS_ZIP_PATH);
            var minimizeDir = new TestFilesDir(TestContext, MINIMIZE_ZIP_PATH);
            var addLibraryDir = new TestFilesDir(TestContext, ADD_LIBRARY_ZIP_PATH);
            TestFilesDirs = new[] { watersDir, minimizeDir, addLibraryDir };
            Assert.IsTrue(AssertStatementsPrepare(watersDir.GetTestPath(CURRENT_FILE)).DocumentXml.Exists);
            AssertStatementsPrepare(minimizeDir.GetTestPath(VERSION_1_FILE));
            AssertStatementsPrepare(addLibraryDir.GetTestPath(FIRST_INDEX_FILE));

            // A database Skyline creates, then once it is redundant and has a document
            string path = CreateEmptyDatabase(minimizeDir);
            var created = AssertStatementsPrepare(path);
            Assert.IsFalse(created.IsRedundant);
            Assert.IsFalse(created.DocumentXml.Exists);
            IrtDb.GetIrtDb(path).SetRedundant(true).SetRegressionType(IrtRegressionType.LOWESS);
            var upgraded = AssertStatementsPrepare(path);
            Assert.IsTrue(upgraded.IsRedundant);
            Assert.IsTrue(upgraded.DocumentXml.HasColumn(IrtDbSchema.COLUMN_REGRESSION_TYPE));
        }

        [TestMethod]
        public void TestIrtDbSchemaMatchesReleased()
        {
            TestFilesDir = new TestFilesDir(TestContext, WATERS_ZIP_PATH);
            string path = CreateEmptyDatabase(TestFilesDir);
            IrtDb.GetIrtDb(path).SetRegressionType(IrtRegressionType.DEFAULT);
            string created;
            using (var connection = SqliteOperations.OpenConnection(path))
            {
                created = SqliteSchemaTester.DescribeSchema(connection);
            }
            using (var connection = SqliteOperations.OpenConnection(TestFilesDir.GetTestPath(CURRENT_FILE)))
            {
                using (var command = SqliteOperations.CreateCommand(connection, @"SELECT SchemaVersion FROM VersionInfo"))
                {
                    Assert.AreEqual((long) IrtDb.SCHEMA_VERSION_CURRENT, command.ExecuteScalar());
                }
                AssertEx.NoDiff(SqliteSchemaTester.DescribeSchema(connection), created);

                // The schema read from the file is the one the code declares as current
                var current = new IrtDbSchema();
                var read = new IrtDbSchema(connection);
                Assert.AreEqual(DescribeColumns(current.VersionInfo), DescribeColumns(read.VersionInfo));
                Assert.AreEqual(DescribeColumns(current.IrtLibrary), DescribeColumns(read.IrtLibrary));
                Assert.AreEqual(DescribeColumns(current.DocumentXml), DescribeColumns(read.DocumentXml));
            }
        }

        [TestMethod]
        public void TestIrtDbReadWrite()
        {
            TestFilesDir = new TestFilesDir(TestContext, WATERS_ZIP_PATH);

            // A database a released Skyline wrote reads its peptides, ids included, and its regression type
            var released = IrtDb.GetIrtDb(TestFilesDir.GetTestPath(CURRENT_FILE));
            var releasedPeptides = released.ReadPeptides();
            Assert.AreEqual(24, releasedPeptides.Count);
            Assert.AreEqual(5, releasedPeptides.Count(peptide => peptide.Standard));
            Assert.IsTrue(releasedPeptides.All(peptide => peptide.Id.HasValue));
            Assert.IsFalse(released.Redundant);
            Assert.AreEqual(IrtRegressionType.LINEAR, released.RegressionType);

            // Insert, then update, delete and insert in one call, then read back what was written
            string path = CreateEmptyDatabase(TestFilesDir);
            var inserted = new[]
            {
                NewPeptide(@"PEPTIDER", 10.5, true, TimeSource.peak),
                NewPeptide(@"ELVISK", 20.25, false, TimeSource.scan),
                NewPeptide(@"KEEPER", 30, false, null),
            };
            IrtDb.GetIrtDb(path).UpdatePeptides(inserted);
            var read = IrtDb.GetIrtDb(path).ReadPeptides().ToArray();
            CollectionAssert.AreEquivalent(inserted, read);

            var changed = read.Select(peptide => new DbIrtPeptide(peptide)).ToList();
            changed[0].Irt = 11.5;
            changed.RemoveAt(1);
            changed.Add(NewPeptide(@"NEWPEPK", 40, false, TimeSource.peak));
            IrtDb.GetIrtDb(path).UpdatePeptides(changed);
            var db = IrtDb.GetIrtDb(path);
            CollectionAssert.AreEquivalent(changed, db.ReadPeptides().ToArray());
            Assert.AreEqual(11.5, db.ScoreSequence(new Target(@"PEPTIDER")));

            // A redundant database keeps earlier iRTs, and loses those of a peptide it deletes
            var keeper = new Target(@"KEEPER");
            db.SetRedundant(true).AddHistories(new Dictionary<Target, double> { { keeper, 29.5 } });
            var redundant = IrtDb.GetIrtDb(path);
            Assert.IsTrue(redundant.Redundant);
            CollectionAssert.AreEqual(new[] { 29.5 }, redundant.GetHistory(keeper).ToArray());
            redundant.UpdatePeptides(changed.Where(peptide => !Equals(peptide.ModifiedTarget, keeper)).ToList());
            Assert.AreEqual(0, IrtDb.GetIrtDb(path).ReadHistories().Count);

            IrtDb.GetIrtDb(path).SetRedundant(false);
            Assert.IsNull(IrtDb.GetIrtDb(path).ReadHistories());
        }

        /// <summary>
        /// A database made by hand, without the TimeSource column, a DocumentXml table from before
        /// the regression type, and a VersionInfo row that does not describe them, reads and writes
        /// the columns it has, and gets the regression type column when one is stored.
        /// </summary>
        [TestMethod]
        public void TestIrtDbHandMadeDatabase()
        {
            TestFilesDir = new TestFilesDir(TestContext, MINIMIZE_ZIP_PATH);
            string path = TestFilesDir.GetTestPath(@"HandMade" + IrtDb.EXT);
            using (var connection = SqliteOperations.OpenConnection(path))
            {
                SqliteOperations.ExecuteNonQuery(connection, @"CREATE TABLE VersionInfo (SchemaVersion INT)");
                SqliteOperations.ExecuteNonQuery(connection, @"INSERT INTO VersionInfo VALUES (99)");
                SqliteOperations.ExecuteNonQuery(connection,
                    @"CREATE TABLE IrtLibrary (Id INTEGER PRIMARY KEY, PeptideModSeq TEXT, Irt DOUBLE, Standard BOOL)");
                SqliteOperations.ExecuteNonQuery(connection,
                    @"INSERT INTO IrtLibrary (PeptideModSeq, Irt, Standard) VALUES ('PEPTIDER', 12.5, 1)");
                SqliteOperations.ExecuteNonQuery(connection, @"CREATE TABLE DocumentXml (Xml TEXT)");
                SqliteOperations.ExecuteNonQuery(connection, @"INSERT INTO DocumentXml VALUES (NULL)");
            }
            Assert.IsFalse(AssertStatementsPrepare(path).DocumentXml.HasColumn(IrtDbSchema.COLUMN_REGRESSION_TYPE));

            var db = IrtDb.GetIrtDb(path);
            Assert.IsNull(db.RegressionType);
            var read = db.ReadPeptides();
            Assert.AreEqual(DescribePeptides(new[] { NewPeptide(@"PEPTIDER", 12.5, true, null) }), DescribePeptides(read));

            // The time source is not written where there is no column for it
            db.UpdatePeptides(read.Append(NewPeptide(@"ELVISK", 7.25, false, TimeSource.peak)).ToList());
            Assert.AreEqual(DescribePeptides(new[] { NewPeptide(@"PEPTIDER", 12.5, true, null), NewPeptide(@"ELVISK", 7.25, false, null) }),
                DescribePeptides(IrtDb.GetIrtDb(path).ReadPeptides()));

            IrtDb.GetIrtDb(path).SetRegressionType(IrtRegressionType.LOWESS);
            Assert.AreEqual(IrtRegressionType.LOWESS, IrtDb.GetIrtDb(path).RegressionType);
            using (var connection = SqliteOperations.OpenConnection(path))
            using (var command = SqliteOperations.CreateCommand(connection, @"SELECT COUNT(*) FROM DocumentXml"))
            {
                Assert.AreEqual(1L, command.ExecuteScalar());
            }
            AssertStatementsPrepare(path);
        }

        /// <summary>
        /// Creating an iRT database in a file that already has other tables, as Skyline does in a
        /// spectral library it exports, replaces the iRT tables and leaves the others alone.
        /// </summary>
        [TestMethod]
        public void TestIrtDbCreateInExistingLibrary()
        {
            TestFilesDir = new TestFilesDir(TestContext, MINIMIZE_ZIP_PATH);
            string path = TestFilesDir.GetTestPath(@"Library.blib");
            using (var connection = SqliteOperations.OpenConnection(path))
            {
                SqliteOperations.ExecuteNonQuery(connection, @"CREATE TABLE RefSpectra (id INTEGER PRIMARY KEY, peptideSeq TEXT)");
                SqliteOperations.ExecuteNonQuery(connection, @"INSERT INTO RefSpectra (peptideSeq) VALUES ('PEPTIDER')");
            }
            IrtDb.CreateIrtDb(path).UpdatePeptides(new[] { NewPeptide(@"PEPTIDER", 10.5, true, TimeSource.peak) });
            Assert.AreEqual(1, IrtDb.GetIrtDb(path).ReadPeptides().Count);

            Assert.AreEqual(0, IrtDb.CreateIrtDb(path).ReadPeptides().Count);
            using (var connection = SqliteOperations.OpenConnection(path))
            using (var command = SqliteOperations.CreateCommand(connection, @"SELECT COUNT(*) FROM RefSpectra"))
            {
                Assert.AreEqual(1L, command.ExecuteScalar());
            }
        }

        /// <summary>
        /// Reads the schema of the database at <paramref name="path"/> and prepares every
        /// statement the code would issue against it.
        /// </summary>
        private static IrtDbSchema AssertStatementsPrepare(string path)
        {
            using var connection = SqliteOperations.OpenConnection(path);
            var schema = new IrtDbSchema(connection);
            SqliteSchemaTester.AssertPrepare(connection, schema.Statements);
            return schema;
        }

        private static string DescribeColumns(SqliteTableSchema table)
        {
            return string.Join(@", ", table.Columns);
        }

        /// <summary>The peptides without their ids, one per line, in order of sequence.</summary>
        private static string DescribePeptides(IEnumerable<DbIrtPeptide> peptides)
        {
            return string.Join(Environment.NewLine, peptides
                .OrderBy(peptide => peptide.PeptideModSeq, StringComparer.Ordinal)
                .Select(peptide => string.Join(@" ", peptide.PeptideModSeq, peptide.Irt, peptide.Standard, peptide.TimeSource)));
        }

        private static string CreateEmptyDatabase(TestFilesDir testFilesDir)
        {
            string path = testFilesDir.GetTestPath(@"Created" + IrtDb.EXT);
            IrtDb.CreateIrtDb(path);
            return path;
        }

        private static DbIrtPeptide NewPeptide(string sequence, double irt, bool standard, TimeSource? timeSource)
        {
            return new DbIrtPeptide(new Target(sequence), irt, standard, (int?) timeSource);
        }
    }
}
