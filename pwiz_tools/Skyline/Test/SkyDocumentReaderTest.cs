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
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Serialization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.DataBinding;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Serialization;
using pwiz.Skyline.RemoteReports;
using pwiz.Skyline.RemoteReports.Sky;
using pwiz.Skyline.RemoteReports.Zip;
using pwiz.SkylineTestUtil;
using SkypFile = pwiz.Skyline.RemoteReports.SkypFile;
using Transition = pwiz.Skyline.Model.Databinding.Entities.Transition;

namespace pwiz.SkylineTest
{
    /// <summary>
    /// Checks that RemoteReports reads a .sky document the way Skyline does, makes the same report
    /// from it, and finds the entries of a zip from only the parts of it that it asks for.
    /// </summary>
    [TestClass]
    public class SkyDocumentReaderTest : AbstractUnitTest
    {
        /// <summary>
        /// Documents with results, between them having replicate annotations and sample types,
        /// peptide lists, heavy precursors, explicit and variable modifications, small molecules
        /// (which the reader skips), optimization steps, decoys and compact transition data.
        /// </summary>
        private static readonly (string Zip, string Entry)[] SKY_FILES =
        {
            (@"TestFunctional\BatchCalibrationGroupComparisonTest.zip", @"BatchCalibrationGroupComparisonTest.sky"),
            (@"TestFunctional\TargetRatiosTest.zip", @"Rat_plasma.sky"),
            (@"TestFunctional\RemoveAnnotationTest.zip", @"RemoveAnnotationTest.sky"),
            (@"TestFunctional\ExportPropertiesTest.zip", @"ExportPropertiesTest.sky"),
            (@"TestFunctional\LegacyOptimizationStepTest.zip", @"CE_Vantage_15mTorr_scheduled_mini.sky"),
            (@"TestFunctional\SelectSpectrumTest.zip", @"SelectSpectrumTest.sky"),
            (@"TestFunctional\FiguresOfMeritTest.zip", @"FiguresOfMeritTest.sky"),
            (@"TestData\ConsoleExportMProphetTest.zip", @"MProphetGold-trained-reduced.sky"),
        };

        [TestMethod]
        public void TestSkyDocumentReader()
        {
            var counts = new Counts();
            foreach (var skyFile in SKY_FILES)
            {
                var document = Deserialize(ReadZipEntry(skyFile.Zip, skyFile.Entry));
                // Written both ways, as Skyline would save the document
                foreach (var compactFormatOption in new[] { CompactFormatOption.NEVER, CompactFormatOption.ALWAYS })
                {
                    byte[] skyBytes;
                    using (CompactFormatOption.SetOverride(compactFormatOption))
                    {
                        skyBytes = Serialize(document);
                    }
                    var message = string.Format(@"{0} saved with compact format {1}", skyFile.Entry, compactFormatOption.Name);
                    // What Skyline reads from these bytes, which may differ from what it wrote
                    VerifyDocument(Deserialize(skyBytes), skyBytes, message, counts);
                }
            }
            Assert.AreNotEqual(0, counts.ReplicateAnnotations);
            Assert.AreNotEqual(0, counts.SampleTypes);
            Assert.AreNotEqual(0, counts.HeavyPrecursors);
            Assert.AreNotEqual(0, counts.OptimizationSteps);
            Assert.AreNotEqual(0, counts.Decoys);
            Assert.AreNotEqual(0, counts.PeptideLists);
            Assert.AreNotEqual(0, counts.ModifiedPeptides);
            Assert.AreNotEqual(0, counts.PrecursorPeaks);
            Assert.AreNotEqual(0, counts.TransitionPeaks);
            Assert.AreNotEqual(0, counts.EmptyTransitionPeaks);
        }

        /// <summary>
        /// The rows read from a .sky.zip are those of the same report exported by Skyline, for the
        /// documents with no small molecules, which RemoteReports leaves out.
        /// </summary>
        [TestMethod]
        public void TestTransitionReport()
        {
            int documentCount = 0;
            foreach (var skyFile in SKY_FILES)
            {
                var document = Deserialize(ReadZipEntry(skyFile.Zip, skyFile.Entry));
                if (document.Molecules.Any(molecule => !molecule.IsProteomic))
                    continue;
                var skyBytes = Serialize(document);
                VerifyReport(Deserialize(skyBytes), skyBytes, skyFile.Entry);
                documentCount++;
            }
            Assert.IsTrue(documentCount > 1);
        }

        /// <summary>
        /// A document that ends early gives its first rows and then the error, and a caller that
        /// stops before the end is not left waiting for the threads that read the rest.
        /// </summary>
        [TestMethod]
        public void TestTransitionReportEndsEarly()
        {
            var skyBytes = ReadZipEntry(SKY_FILES[0].Zip, SKY_FILES[0].Entry);
            using (var truncatedReader = new SkyDocumentReader(new MemoryStream(skyBytes, 0, skyBytes.Length * 3 / 4)))
            {
                int peptideCount = 0;
                AssertEx.ThrowsException<XmlException>(() =>
                {
                    foreach (var _ in new TransitionReportReader(truncatedReader).ReadPeptideRows())
                        peptideCount++;
                });
                Assert.AreNotEqual(0, peptideCount);
            }

            using var stream = new SkyArchive(new MemoryStream(skyBytes), SKY_FILES[0].Entry).OpenSky();
            using var reader = new SkyDocumentReader(stream);
            Assert.IsNotNull(new TransitionReportReader(reader).ReadPeptideRows().First());
        }

        [TestMethod]
        public void TestSkyArchiveWithoutDocument()
        {
            const string name = @"NoDocument.zip";
            var zipBytes = MakeZip(zip => AddEntry(zip, @"Document.skyd", new byte[10], CompressionLevel.Optimal));
            AssertEx.ThrowsException<InvalidDataException>(() => new SkyArchive(new MemoryStream(zipBytes), name).OpenSky(),
                string.Format(RemoteReportsResources.SkyArchive__0__does_not_contain_a_Skyline_document, name));
        }

        [TestMethod]
        public void TestRemoteReportsSkypFile()
        {
            const string name = @"Document.skyp";
            const string address = @"https://example.com/_webdav/Folder/%40files/Document.sky.zip";
            var skypFile = SkypFile.Read(new StringReader(CommonTextUtil.LineSeparate(address, @"FileSize:475831",
                @"DownloadingUser:someone@example.com", @"Other:value")), name);
            Assert.AreEqual(new Uri(address), skypFile.SkyZipUri);
            Assert.AreEqual(475831, skypFile.FileSize);
            Assert.AreEqual(@"someone@example.com", skypFile.DownloadingUser);

            AssertEx.ThrowsException<InvalidDataException>(() => SkypFile.Read(new StringReader(string.Empty), name),
                string.Format(RemoteReportsResources.SkypFile__0__does_not_contain_the_address_of_a_Skyline_document, name));
            const string localPath = @"C:\Document.sky.zip";
            AssertEx.ThrowsException<InvalidDataException>(() => SkypFile.Read(new StringReader(localPath), name),
                string.Format(RemoteReportsResources.SkypFile__0__should_start_with_the_http_address_of_a_Skyline_document__but_starts_with___1__,
                    name, localPath));
        }

        [TestMethod]
        public void TestSkyDocumentReaderNotSkyline()
        {
            var bytes = Encoding.UTF8.GetBytes(@"<?xml version=""1.0""?><html/>");
            AssertEx.ThrowsException<InvalidDataException>(() => new SkyDocumentReader(new MemoryStream(bytes)),
                SkyResources.SkyDocumentReader_The_file_is_not_a_Skyline_document);
        }

        /// <summary>
        /// A .sky.zip with a large .skyd: the .sky comes out of the zip, and little more than the
        /// .sky is read.
        /// </summary>
        [TestMethod]
        public void TestZipDirectoryReader()
        {
            var skyBytes = ReadZipEntry(SKY_FILES[0].Zip, SKY_FILES[0].Entry);
            var skydBytes = new byte[4 << 20];
            new Random(1).NextBytes(skydBytes);
            var zipBytes = MakeZip(zip =>
            {
                AddEntry(zip, @"Document.sky", skyBytes, CompressionLevel.Optimal);
                AddEntry(zip, @"Document.skyd", skydBytes, CompressionLevel.NoCompression);
            });
            var source = new ByteRangeSource(zipBytes);
            var reader = ReadDirectory(source);
            Assert.IsTrue(reader.IsZip);
            VerifyEntries(zipBytes, reader);
            var skyEntry = reader.FindEntry(@"Document.sky");
            Assert.AreEqual(ZipEntry.COMPRESSION_DEFLATED, skyEntry.CompressionMethod);
            Assert.AreEqual(ZipEntry.COMPRESSION_STORED, reader.FindEntry(@"Document.skyd").CompressionMethod);
            CollectionAssert.AreEqual(skyBytes, ReadEntry(source, skyEntry));
            CollectionAssert.AreEqual(skydBytes.Take(1000).ToArray(),
                ReadEntry(source, reader.FindEntry(@"Document.skyd")).Take(1000).ToArray());
            Assert.IsNull(reader.FindEntry(@"Missing.sky"));

            // Only the .sky and the directory, read the way an HTTP client would
            source = new ByteRangeSource(zipBytes);
            reader = ReadDirectory(source);
            using var skyReader = new SkyDocumentReader(new MemoryStream(ReadEntry(source, reader.FindEntry(@"Document.sky"))));
            Assert.AreNotEqual(0, skyReader.ReadPeptides().Count());
            Assert.AreEqual(2, source.RequestCount);
            Assert.IsTrue(source.BytesRead < skyEntry.CompressedSize + 2 * ZipDirectoryReader.TAIL_LENGTH,
                string.Format(@"{0} bytes read", source.BytesRead));
        }

        /// <summary>
        /// A zip with more entries than the directory record can count must be ZIP64, and its
        /// directory is too big to come with the first read.
        /// </summary>
        [TestMethod]
        public void TestZipDirectoryReaderZip64()
        {
            const int entryCount = ushort.MaxValue + 10;
            var zipBytes = MakeZip(zip =>
            {
                for (int i = 0; i < entryCount; i++)
                    AddEntry(zip, i.ToString(@"D6"), BitConverter.GetBytes(i), CompressionLevel.NoCompression);
            });
            var source = new ByteRangeSource(zipBytes);
            var reader = ReadDirectory(source);
            Assert.AreEqual(entryCount, reader.Entries.Count);
            Assert.IsTrue(source.RequestCount > 1);
            VerifyEntries(zipBytes, reader);
            var last = reader.FindEntry((entryCount - 1).ToString(@"D6"));
            Assert.AreEqual(entryCount - 1, BitConverter.ToInt32(ReadEntry(source, last), 0));
        }

        [TestMethod]
        public void TestZipDirectoryReaderNotZip()
        {
            var skyBytes = ReadZipEntry(SKY_FILES[0].Zip, SKY_FILES[0].Entry);
            var reader = ReadDirectory(new ByteRangeSource(skyBytes));
            Assert.IsFalse(reader.IsZip);
            Assert.AreEqual(0, reader.Entries.Count);
            reader = ReadDirectory(new ByteRangeSource(Array.Empty<byte>()));
            Assert.IsFalse(reader.IsZip);
        }

        private class Counts
        {
            public int ReplicateAnnotations;
            public int SampleTypes;
            public int HeavyPrecursors;
            public int OptimizationSteps;
            public int Decoys;
            public int PeptideLists;
            public int ModifiedPeptides;
            public int PrecursorPeaks;
            public int TransitionPeaks;
            public int EmptyTransitionPeaks;
        }

        private static void VerifyReport(SrmDocument document, byte[] skyBytes, string message)
        {
            // Skyline reads the acquired time from the .skyd
            var columns = TransitionReportColumn.All.Where(column => column is not TransitionReportColumn<DateTime?>).ToList();
            // Even in an invariant report, Skyline writes the mass of a neutral loss in FragmentIon with
            // the decimal separator of the current culture
            var expectedRows = LocalizationHelper.CallWithCulture(CultureInfo.InvariantCulture, () => ExportSkylineReport(document, columns));

            var zipBytes = MakeZip(zip =>
            {
                AddEntry(zip, @"Document.skyd", new byte[1000], CompressionLevel.NoCompression);
                AddEntry(zip, @"Document.sky", skyBytes, CompressionLevel.Optimal);
            });
            using var stream = new SkyArchive(new MemoryStream(zipBytes), message).OpenSky();
            using var reader = new SkyDocumentReader(stream);
            var actualRows = new TransitionReportReader(reader).ReadPeptideRows().SelectMany(rows => rows).ToList();

            Assert.AreNotEqual(0, expectedRows.Count, message);
            Assert.AreEqual(expectedRows.Count, actualRows.Count, message);
            for (int iRow = 0; iRow < expectedRows.Count; iRow++)
            {
                for (int iColumn = 0; iColumn < columns.Count; iColumn++)
                {
                    VerifyValue(expectedRows[iRow][iColumn], columns[iColumn], actualRows[iRow],
                        string.Format(@"{0} row {1} column {2}", message, iRow, columns[iColumn]));
                }
            }
        }

        private static void VerifyValue(object expected, TransitionReportColumn column, TransitionReportRow row, string message)
        {
            switch (column)
            {
                case TransitionReportColumn<string> stringColumn:
                    Assert.AreEqual(NullIfEmpty(expected?.ToString()), NullIfEmpty(stringColumn.GetValue(row)), message);
                    break;
                case TransitionReportColumn<int?> intColumn:
                    Assert.AreEqual(expected, intColumn.GetValue(row), message);
                    break;
                case TransitionReportColumn<bool?> boolColumn:
                    Assert.AreEqual(expected, boolColumn.GetValue(row), message);
                    break;
                case TransitionReportColumn<double?> doubleColumn:
                    var expectedDouble = expected == null ? (double?) null : Convert.ToDouble(expected);
                    var actualDouble = doubleColumn.GetValue(row);
                    // Skyline calculates the m/z that the document has rounded
                    if (column.Name.EndsWith(@"Mz"))
                        Assert.AreEqual(expectedDouble ?? 0, actualDouble ?? 0, 1e-6, message);
                    else
                        Assert.AreEqual(expectedDouble, actualDouble, message);
                    break;
                default:
                    Assert.Fail(message);
                    break;
            }
        }

        private static IList<object[]> ExportSkylineReport(SrmDocument document, IEnumerable<TransitionReportColumn> columns)
        {
            var documentContainer = new MemoryDocumentContainer();
            Assert.IsTrue(documentContainer.SetDocument(document, null));
            var dataSchema = new SkylineDataSchema(documentContainer, DataSchemaLocalizer.INVARIANT);
            var viewSpec = new ViewSpec().SetRowType(typeof(Transition)).SetSublistId(PropertyPath.Parse(@"Results!*"))
                .SetColumns(columns.Select(column => new ColumnSpec(PropertyPath.Parse(column.PropertyPath))));
            var exporter = new ValueExporter();
            IProgressStatus status = new ProgressStatus();
            RowFactories.GetRowFactories(CancellationToken.None, dataSchema)
                .ExportReport(Stream.Null, viewSpec, null, exporter, new SilentProgressMonitor(), ref status);
            return exporter.Rows;
        }

        /// <summary>Keeps the values of a report, rather than writing them.</summary>
        private class ValueExporter : IReportExporter
        {
            public List<object[]> Rows { get; } = new List<object[]>();

            public void Export(Stream stream, RowItemEnumerator rowItemEnumerator)
            {
                while (rowItemEnumerator.MoveNext())
                {
                    Rows.Add(rowItemEnumerator.ItemProperties
                        .Select(property => property.GetValue(rowItemEnumerator.Current)).ToArray());
                }
            }
        }

        private static void VerifyDocument(SrmDocument document, byte[] skyBytes, string message, Counts counts)
        {
            using var reader = new SkyDocumentReader(new MemoryStream(skyBytes));
            var settings = reader.Settings;
            var chromatogramSets = document.Settings.HasResults
                ? document.Settings.MeasuredResults.Chromatograms
                : (IList<ChromatogramSet>) Array.Empty<ChromatogramSet>();
            Assert.AreEqual(chromatogramSets.Count, settings.Replicates.Count, message);
            for (int i = 0; i < chromatogramSets.Count; i++)
                VerifyReplicate(chromatogramSets[i], settings.Replicates[i], message, counts);

            var expectedPeptides = document.Molecules.Where(peptide => peptide.IsProteomic).ToList();
            var actualPeptides = reader.ReadPeptides().ToList();
            Assert.AreEqual(expectedPeptides.Count, actualPeptides.Count, message);
            int iPeptide = 0;
            foreach (var peptideGroup in document.MoleculeGroups)
            {
                foreach (var peptide in peptideGroup.Molecules.Where(peptide => peptide.IsProteomic))
                {
                    var entry = actualPeptides[iPeptide++];
                    var peptideMessage = message + @": " + peptide.ModifiedSequenceDisplay;
                    VerifyPeptideGroup(peptideGroup, entry.Group, peptideMessage, counts);
                    VerifyPeptide(document, settings, peptide, entry.Parse(), peptideMessage, counts);
                }
            }
        }

        private static void VerifyReplicate(ChromatogramSet expected, SkyReplicate actual, string message, Counts counts)
        {
            Assert.AreEqual(expected.Name, actual.Name, message);
            Assert.AreEqual(expected.SampleType.Name, actual.SampleType ?? @"unknown", message);
            if (actual.SampleType != null)
                counts.SampleTypes++;
            var expectedAnnotations = expected.Annotations.ListAnnotations().ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
            CollectionAssert.AreEquivalent(expectedAnnotations, actual.Annotations.ToDictionary(kvp => kvp.Key, kvp => kvp.Value), message);
            counts.ReplicateAnnotations += actual.Annotations.Count;
            Assert.AreEqual(expected.MSDataFileInfos.Count, actual.Files.Count, message);
            for (int i = 0; i < actual.Files.Count; i++)
            {
                Assert.AreEqual(expected.MSDataFileInfos[i].FilePath.ToString(), actual.Files[i].FilePath, message);
                Assert.AreEqual(expected.MSDataFileInfos[i].TicArea, actual.Files[i].TicArea, message);
            }
        }

        private static void VerifyPeptideGroup(PeptideGroupDocNode expected, SkyPeptideGroup actual, string message, Counts counts)
        {
            Assert.AreEqual(expected.Name, actual.DisplayName, message);
            Assert.AreEqual(expected.IsPeptideList, actual.ElementName == SkyPeptideGroup.PEPTIDE_LIST, message);
            if (expected.IsPeptideList)
                counts.PeptideLists++;
            Assert.AreEqual(expected.IsDecoy, actual.IsDecoy, message);
            Assert.AreEqual(NullIfEmpty(expected.ProteinMetadata.Accession), NullIfEmpty(actual.DisplayAccession), message);
            Assert.AreEqual(NullIfEmpty(expected.ProteinMetadata.Gene), NullIfEmpty(actual.DisplayGene), message);
            Assert.AreEqual(NullIfEmpty((expected.PeptideGroup as FastaSequence)?.Sequence), NullIfEmpty(actual.Sequence), message);
        }

        private static void VerifyPeptide(SrmDocument document, SkyDocumentSettings settings, PeptideDocNode expected,
            SkyPeptide actual, string message, Counts counts)
        {
            Assert.AreEqual(expected.Peptide.Target.Sequence, actual.Sequence, message);
            Assert.AreEqual(expected.Peptide.Begin, actual.Start, message);
            Assert.AreEqual(expected.Peptide.End, actual.End, message);
            Assert.AreEqual(expected.IsDecoy, actual.IsDecoy, message);
            if (actual.IsDecoy)
                counts.Decoys++;
            var unimodIds = ModifiedSequence.GetModifiedSequence(document.Settings, expected, IsotopeLabelType.light).UnimodIds;
            Assert.AreEqual(unimodIds, actual.GetUnimodIdSequence(settings), message);
            if (unimodIds != actual.Sequence)
                counts.ModifiedPeptides++;

            var expectedPrecursors = expected.TransitionGroups.ToList();
            Assert.AreEqual(expectedPrecursors.Count, actual.Precursors.Count, message);
            for (int i = 0; i < expectedPrecursors.Count; i++)
                VerifyPrecursor(document, expectedPrecursors[i], actual.Precursors[i], message, counts);
        }

        private static void VerifyPrecursor(SrmDocument document, TransitionGroupDocNode expected, SkyPrecursor actual, string message, Counts counts)
        {
            Assert.AreEqual(expected.PrecursorCharge, actual.Charge, message);
            Assert.AreEqual(expected.LabelType.IsLight, actual.IsLight, message);
            if (!actual.IsLight)
            {
                Assert.AreEqual(expected.LabelType.Name, actual.IsotopeLabel, message);
                counts.HeavyPrecursors++;
            }
            Assert.AreEqual(expected.PrecursorMz.Value, actual.PrecursorMz ?? 0, 1e-6, message);

            var expectedPeaks = ListResults(document, expected.Results).ToList();
            Assert.AreEqual(expectedPeaks.Count, actual.Peaks.Count, message);
            for (int i = 0; i < expectedPeaks.Count; i++)
            {
                var (key, chromInfo) = expectedPeaks[i];
                var peak = actual.Peaks[i];
                Assert.AreEqual(key, peak.Key, message);
                if (key.OptimizationStep != 0)
                    counts.OptimizationSteps++;
                Assert.AreEqual(chromInfo.Area, peak.Area, message);
                Assert.AreEqual(chromInfo.BackgroundArea, peak.Background, message);
                Assert.AreEqual(chromInfo.Height, peak.Height, message);
                Assert.AreEqual(chromInfo.RetentionTime, peak.RetentionTime, message);
                Assert.AreEqual(chromInfo.StartRetentionTime, peak.StartTime, message);
                Assert.AreEqual(chromInfo.EndRetentionTime, peak.EndTime, message);
                Assert.AreEqual(chromInfo.IsotopeDotProduct, peak.IsotopeDotProduct, message);
                Assert.AreEqual(chromInfo.QValue, peak.QValue, message);
                counts.PrecursorPeaks++;
            }

            var expectedTransitions = expected.Transitions.ToList();
            Assert.AreEqual(expectedTransitions.Count, actual.Transitions.Count, message);
            for (int i = 0; i < expectedTransitions.Count; i++)
                VerifyTransition(document, expectedTransitions[i], actual.Transitions[i], message, counts);
        }

        private static void VerifyTransition(SrmDocument document, TransitionDocNode expected, SkyTransition actual, string message, Counts counts)
        {
            var transition = expected.Transition;
            Assert.AreEqual(transition.IonType.ToString(), actual.FragmentType, message);
            if (!transition.IsPrecursor())
                Assert.AreEqual(transition.Ordinal, actual.Ordinal, message);
            Assert.AreEqual(transition.MassIndex, actual.MassIndex, message);
            Assert.AreEqual(transition.Charge, actual.ProductCharge, message);
            Assert.AreEqual(expected.HasLoss, actual.LostMass.HasValue, message);
            if (expected.HasLoss)
                Assert.AreEqual(expected.LostMass, actual.LostMass.Value, 1e-6, message);
            Assert.AreEqual(expected.Mz.Value, actual.ProductMz ?? 0, 1e-6, message);

            var expectedPeaks = ListResults(document, expected.Results).ToList();
            Assert.AreEqual(expectedPeaks.Count, actual.Peaks.Count, message);
            for (int i = 0; i < expectedPeaks.Count; i++)
            {
                var (key, chromInfo) = expectedPeaks[i];
                var peak = actual.Peaks[i];
                Assert.AreEqual(key, peak.Key, message);
                Assert.AreEqual(chromInfo.IsTruncated, peak.Truncated, message);
                counts.TransitionPeaks++;
                if (chromInfo.IsEmpty)
                {
                    Assert.IsNull(peak.Area, message);
                    Assert.IsNull(peak.EndTime, message);
                    counts.EmptyTransitionPeaks++;
                    continue;
                }
                Assert.AreEqual(Math.Max(0, chromInfo.Area), peak.Area, message);
                Assert.AreEqual(chromInfo.BackgroundArea, peak.Background, message);
                Assert.AreEqual(chromInfo.Height, peak.Height, message);
                Assert.AreEqual(chromInfo.RetentionTime, peak.RetentionTime, message);
                Assert.AreEqual(chromInfo.StartRetentionTime, peak.StartTime, message);
                Assert.AreEqual(chromInfo.EndRetentionTime, peak.EndTime, message);
                Assert.AreEqual(float.IsNaN(chromInfo.Fwhm) ? 0 : chromInfo.Fwhm, peak.Fwhm, message);
                Assert.AreEqual((double?) chromInfo.PeakShapeValues?.ShapeCorrelation, peak.ShapeCorrelation, message);
            }
        }

        /// <summary>Each result of a node, with the key RemoteReports gives it, in document order.</summary>
        private static IEnumerable<(SkyResultKey Key, TChromInfo ChromInfo)> ListResults<TChromInfo>(SrmDocument document, Results<TChromInfo> results)
            where TChromInfo : ChromInfo
        {
            if (results == null)
                yield break;
            var chromatogramSets = document.Settings.MeasuredResults.Chromatograms;
            for (int replicateIndex = 0; replicateIndex < results.Count; replicateIndex++)
            {
                foreach (var chromInfo in results[replicateIndex])
                {
                    if (chromInfo == null)
                        continue;
                    int fileIndex = chromatogramSets[replicateIndex].IndexOfId(chromInfo.FileId);
                    yield return (new SkyResultKey(replicateIndex, fileIndex, GetOptimizationStep(chromInfo)), chromInfo);
                }
            }
        }

        private static int GetOptimizationStep(ChromInfo chromInfo)
        {
            return chromInfo switch
            {
                TransitionGroupChromInfo groupChromInfo => groupChromInfo.OptimizationStep,
                TransitionChromInfo transitionChromInfo => transitionChromInfo.OptimizationStep,
                _ => 0,
            };
        }

        private static string NullIfEmpty(string value)
        {
            return string.IsNullOrEmpty(value) ? null : value;
        }

        private static SrmDocument Deserialize(byte[] skyBytes)
        {
            return (SrmDocument) new XmlSerializer(typeof(SrmDocument)).Deserialize(new MemoryStream(skyBytes));
        }

        private static byte[] Serialize(SrmDocument document)
        {
            var stream = new MemoryStream();
            using (var writer = new XmlTextWriter(stream, new UTF8Encoding(false)) { Formatting = Formatting.Indented })
            {
                new XmlSerializer(typeof(SrmDocument)).Serialize(writer, document);
            }
            return stream.ToArray();
        }

        private byte[] ReadZipEntry(string zipPath, string entryName)
        {
            using var zip = ZipFile.OpenRead(TestContext.GetProjectDirectory(zipPath));
            using var entryStream = zip.Entries.Single(e => e.FullName == entryName).Open();
            var memoryStream = new MemoryStream();
            entryStream.CopyTo(memoryStream);
            return memoryStream.ToArray();
        }

        private static byte[] MakeZip(Action<ZipArchive> addEntries)
        {
            var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            {
                addEntries(zip);
            }
            return stream.ToArray();
        }

        private static void AddEntry(ZipArchive zip, string name, byte[] bytes, CompressionLevel compressionLevel)
        {
            using var entryStream = zip.CreateEntry(name, compressionLevel).Open();
            entryStream.Write(bytes, 0, bytes.Length);
        }

        private static ZipDirectoryReader ReadDirectory(ByteRangeSource source)
        {
            var reader = new ZipDirectoryReader(source.Length);
            while (reader.NextRange.HasValue)
                reader.Supply(reader.NextRange.Value.Offset, source.Read(reader.NextRange.Value));
            return reader;
        }

        private static byte[] ReadEntry(ByteRangeSource source, ZipEntry entry)
        {
            var headerRange = entry.GetLocalHeaderRange(entry.CompressedSize);
            var headerBytes = source.Read(headerRange);
            var dataRange = entry.GetDataRange(headerBytes);
            var data = dataRange.End <= headerRange.End
                ? headerBytes.Skip((int) (dataRange.Offset - headerRange.Offset)).Take((int) dataRange.Length).ToArray()
                : source.Read(dataRange);
            using var stream = entry.OpenDecompressed(new MemoryStream(data));
            var contents = new MemoryStream();
            stream.CopyTo(contents);
            Assert.AreEqual(entry.UncompressedSize, contents.Length);
            return contents.ToArray();
        }

        /// <summary>The entries match what .NET's own zip reader finds.</summary>
        private static void VerifyEntries(byte[] zipBytes, ZipDirectoryReader reader)
        {
            using var zip = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
            Assert.AreEqual(zip.Entries.Count, reader.Entries.Count);
            for (int i = 0; i < zip.Entries.Count; i++)
            {
                Assert.AreEqual(zip.Entries[i].FullName, reader.Entries[i].Name);
                Assert.AreEqual(zip.Entries[i].Length, reader.Entries[i].UncompressedSize);
                Assert.AreEqual(zip.Entries[i].CompressedLength, reader.Entries[i].CompressedSize);
            }
        }

        /// <summary>A file read in ranges, counting the reads, as an HTTP client would read it.</summary>
        private class ByteRangeSource
        {
            private readonly byte[] _bytes;

            public ByteRangeSource(byte[] bytes)
            {
                _bytes = bytes;
            }

            public long Length => _bytes.Length;
            public int RequestCount { get; private set; }
            public long BytesRead { get; private set; }

            public byte[] Read(ByteRange range)
            {
                RequestCount++;
                long end = Math.Min(range.End, _bytes.Length);
                var result = new byte[end - range.Offset];
                Array.Copy(_bytes, range.Offset, result, 0, result.Length);
                BytesRead += result.Length;
                return result;
            }
        }
    }
}
