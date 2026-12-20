/*
 * Original author: Brian Pratt <bspratt .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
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
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using pwiz.Common.DataBinding;
using pwiz.Common.Spectra;
using pwiz.CommonMsData;
using pwiz.Skyline.Util;

namespace pwiz.Skyline.Model.Results.Spectra
{
    /// <summary>
    /// Reports which of the columns the spectrum filter editor offers are actually answerable for a given
    /// document's data, so the editor can mark those and leave the rest plain. Filtering on collision
    /// energy in data that records none is as empty an act as filtering on a CV term no file carries, so
    /// both kinds of column are judged the same way here: a column is worth offering if some spectrum
    /// gives it a value.
    ///
    /// The two kinds are answered from different places, though.
    ///
    /// The interpreted columns (<see cref="SpectrumClassColumn.ALL"/>) read typed fields that import always
    /// records, so the per-file metadata in the .skyd answers them outright, with no file access at all.
    ///
    /// The CV/user parameters are answered from the catalog import records for each file (see
    /// <see cref="ResultFileMetaData.OtherParamCatalog"/>). Only results imported without one - by a build
    /// that did not catalog them - leave nothing stored, and then the files themselves have to be read.
    ///
    /// Two approximations keep that read affordable. Only the head of a file is examined, on the assumption
    /// that a run does not start emitting a new term partway through. And only one file per distinct
    /// <see cref="FileSignature"/> is opened, because which terms appear is a property of what wrote the
    /// file - the vendor format, the instrument, the conversion that produced it - not of the sample in it.
    /// A hundred replicates off one instrument therefore cost one file open, not a hundred.
    /// </summary>
    public class SpectrumColumnScanner
    {
        private readonly MeasuredResults _measuredResults;
        private readonly string _documentFilePath;
        private IDictionary<MsDataFileUri, ResultFileMetaData> _resultFileMetadatas;
        private IList<SpectrumMetadata> _sampledSpectra;
        private IList<ChromFileInfo> _filesToScan;
        // Set when a distinct signature was left out of _filesToScan by MAX_FILES_SCANNED.
        private bool _filesCapped;

        /// <summary>
        /// Scans one document's results. Built around them rather than taking them per call, so the work
        /// that does not depend on which columns are being asked about - choosing the files to examine and
        /// sampling their stored metadata - is done once and kept, however many times it is asked.
        /// </summary>
        public SpectrumColumnScanner(MeasuredResults measuredResults, string documentFilePath)
        {
            _measuredResults = measuredResults;
            _documentFilePath = documentFilePath;
        }

        /// <summary>
        /// How many spectra of a file to consider, whether read from it or taken from its stored metadata.
        /// A value that appears at all generally appears from the start, so the head of a run answers the
        /// question without walking a set of spectra that can run to the millions.
        /// </summary>
        public const int MAX_SPECTRA_PER_FILE = 100;

        /// <summary>
        /// How many distinct file signatures to examine before giving up on the rest. Grouping costs
        /// nothing, so this only bites on a genuinely heterogeneous document, where the alternative is an
        /// open per instrument with no bound at all.
        /// </summary>
        public const int MAX_FILES_SCANNED = 8;

        /// <summary>
        /// CV terms already learned by reading, as the values seen for each accession, keyed by
        /// <see cref="FileSignature"/>. Held across documents on the premise behind the signature itself:
        /// the same writer yields the same terms, so a file read for one document answers for another.
        /// Never invalidated - re-converting a file with different settings, under an unchanged instrument
        /// configuration, would go unnoticed until restart. The cost of being wrong is a mark on a term the
        /// file no longer carries, or a suggested value it no longer has.
        /// </summary>
        private static readonly Dictionary<string, ValuesByAccession> TERMS_BY_SIGNATURE =
            new Dictionary<string, ValuesByAccession>();

        /// <summary>
        /// What a scan was able to say about one column.
        /// </summary>
        public enum Standing
        {
            /// <summary>Nothing was established - no results, or the data could not be examined.</summary>
            undetermined,
            /// <summary>This data has values for the column.</summary>
            answerable,
            /// <summary>This data was examined for the column and has nothing to match on.</summary>
            unanswerable
        }

        /// <summary>
        /// What a scan established about a document's columns. The editor marks a column as unanswerable,
        /// so it matters which columns were actually determined: saying nothing about a column we never
        /// learned anything about is right, while marking it would assert an absence we did not observe.
        /// The two kinds are tracked apart because they are learned from different places and one can
        /// succeed while the other fails - a document shared without its raw files still answers every
        /// interpreted property from the .skyd, and answers nothing about CV terms it never captured.
        /// </summary>
        public class Availability
        {
            public static readonly Availability UNKNOWN =
                new Availability(new HashSet<PropertyPath>(), false, false, new ValuesByAccession());

            public Availability(HashSet<PropertyPath> answerable, bool interpretedDetermined, bool cvDetermined,
                ValuesByAccession cvValues)
            {
                Answerable = answerable;
                InterpretedDetermined = interpretedDetermined;
                CvDetermined = cvDetermined;
                CvValues = cvValues;
            }

            /// <summary>
            /// The values seen for each CV accession in the spectra examined, for the filter editor to
            /// suggest. Only a sample - the head of one file per signature, plus what the cache stored - so
            /// a suggestion, never a complete list.
            /// </summary>
            public ValuesByAccession CvValues { get; }

            private HashSet<PropertyPath> Answerable { get; }
            private bool InterpretedDetermined { get; }
            private bool CvDetermined { get; }

            /// <summary>
            /// Where a column stands for this data. Three states rather than two, because "we looked and
            /// this data does not have it" and "we never established anything" are different claims and a
            /// caller presenting them identically would assert the first while only entitled to the second.
            ///
            /// Takes <paramref name="isCvColumn"/> from the caller rather than resolving the path: the
            /// filter editor holds a <see cref="SpectrumClassColumn"/> only for the CV columns, so a
            /// column-shaped argument would read every interpreted property as null and never mark one.
            /// </summary>
            public Standing GetStanding(PropertyPath propertyPath, bool isCvColumn)
            {
                if (propertyPath == null)
                {
                    return Standing.undetermined;
                }
                if (Answerable.Contains(propertyPath))
                {
                    // Only ever populated for a column that was examined, so this needs no flag check.
                    return Standing.answerable;
                }
                return (isCvColumn ? CvDetermined : InterpretedDetermined)
                    ? Standing.unanswerable
                    : Standing.undetermined;
            }
        }

        /// <summary>
        /// Empties the learned accessions. They are deliberately never invalidated in normal use, which
        /// also means the first scan in a process is the only one that opens a file - so a test covering
        /// the reading path has to start from empty or it silently exercises the cache instead.
        /// </summary>
        public static void ResetCacheForTest()
        {
            lock (TERMS_BY_SIGNATURE)
            {
                TERMS_BY_SIGNATURE.Clear();
            }
        }

        /// <summary>
        /// What this document's data can answer among <paramref name="candidates"/>.
        /// <see cref="Availability.UNKNOWN"/> when the document has no results, so a filter authored
        /// before importing anything is not marked up on the strength of no evidence at all.
        /// </summary>
        public Availability GetAvailability(IEnumerable<SpectrumClassColumn> candidates, ILongWaitBroker broker)
        {
            if (_measuredResults == null)
            {
                return Availability.UNKNOWN;
            }

            var sampledSpectra = SampledSpectra;
            var cvValues = GetObservedTerms(FilesToScan, broker, out bool cvDetermined);

            // The interpreted properties read typed fields that import always records, so having sampled
            // any spectrum at all settles them; having sampled none settles nothing.
            bool interpretedDetermined = sampledSpectra.Count > 0;

            var answerable = new HashSet<PropertyPath>();
            foreach (var column in candidates)
            {
                var accession = SpectrumClassColumn.GetCvAccession(column);
                bool isAnswerable = accession != null
                    ? cvValues.ContainsKey(accession)
                    : sampledSpectra.Any(spectrum => HasValue(column.GetValue(spectrum)));
                if (isAnswerable)
                {
                    answerable.Add(column.PropertyPath);
                }
            }
            return new Availability(answerable, interpretedDetermined, cvDetermined, cvValues);
        }

        /// <summary>
        /// Whether a column produced something a filter could match on. An empty precursor list or an empty
        /// scan description says the same thing a null does - that this data has nothing to filter on here.
        /// </summary>
        private static bool HasValue(object value)
        {
            switch (value)
            {
                case null:
                    return false;
                case string text:
                    return !string.IsNullOrEmpty(text);
                case ICollection collection:
                    return collection.Count > 0;
                default:
                    return true;
            }
        }

        /// <summary>
        /// The head of each file's stored metadata, which carries the interpreted fields for every document
        /// with results.
        /// </summary>
        private IList<SpectrumMetadata> SampledSpectra
        {
            get { return _sampledSpectra = _sampledSpectra ?? BuildSampledSpectra(); }
        }

        private IList<ChromFileInfo> FilesToScan
        {
            get { return _filesToScan = _filesToScan ?? BuildFilesToScan(); }
        }

        private IDictionary<MsDataFileUri, ResultFileMetaData> ResultFileMetadatas
        {
            get { return _resultFileMetadatas = _resultFileMetadatas ?? _measuredResults.GetResultFileMetadatas(); }
        }

        private IList<SpectrumMetadata> BuildSampledSpectra()
        {
            var sampled = new List<SpectrumMetadata>();
            foreach (var metadata in ResultFileMetadatas.Values)
            {
                sampled.AddRange(metadata.SpectrumMetadatas.Take(MAX_SPECTRA_PER_FILE));
            }
            return sampled;
        }

        /// <summary>
        /// The CV terms this document's data carries, with the values seen for each: those cataloged when
        /// the files were imported, plus those found by reading files imported without a catalog.
        ///
        /// The "determined" result says whether the CV terms were actually established. A catalog settles
        /// it for its file, even an empty one; otherwise at least one file has to be read, and if none could
        /// be - a document shared without its raw data, or a cancelled scan - then nothing is known about
        /// which terms the data carries, which is different from knowing it carries none.
        /// </summary>
        private ValuesByAccession GetObservedTerms(IList<ChromFileInfo> representatives,
            ILongWaitBroker broker, out bool determined)
        {
            var observed = new ValuesByAccession();
            bool anyCataloged = false;
            foreach (var catalog in ResultFileMetadatas.Values.Select(metadata => metadata.OtherParamCatalog))
            {
                if (catalog == null)
                {
                    continue;
                }
                anyCataloged = true;
                foreach (var term in catalog)
                {
                    observed.Add(term);
                }
            }

            bool anyFileRead = false;
            bool anyFileMissed = _filesCapped;
            for (int i = 0; i < representatives.Count; i++)
            {
                if (broker != null)
                {
                    if (broker.IsCanceled)
                    {
                        anyFileMissed = true;
                        break;
                    }
                    broker.ProgressValue = i * 100 / representatives.Count;
                }
                if (ReadTermsCached(representatives[i], broker, out var fileTerms))
                {
                    anyFileRead = true;
                    observed.UnionWith(fileTerms);
                }
                else
                {
                    anyFileMissed = true;
                }
            }
            // A term is only known to be absent if every kind of file was examined: one that was offline,
            // canceled or past the cap may be the only kind that carries it.
            determined = (anyCataloged || anyFileRead) && !anyFileMissed;
            return observed;
        }

        /// <summary>
        /// One file per distinct signature that no imported file of the document has cataloged, in
        /// replicate order, capped at <see cref="MAX_FILES_SCANNED"/>. A cataloged file answers for the
        /// others of its signature, as a file read would.
        /// </summary>
        private IList<ChromFileInfo> BuildFilesToScan()
        {
            var fileInfos = _measuredResults.MSDataFileInfos.Where(fileInfo => fileInfo.FilePath != null).ToList();
            var catalogedSignatures = new HashSet<string>(fileInfos
                .Where(fileInfo => ResultFileMetadatas.TryGetValue(fileInfo.FilePath, out var metadata) &&
                                   metadata.OtherParamCatalog != null)
                .Select(FileSignature));
            var bySignature = new Dictionary<string, ChromFileInfo>();
            foreach (var fileInfo in fileInfos)
            {
                var signature = FileSignature(fileInfo);
                if (catalogedSignatures.Contains(signature) || bySignature.ContainsKey(signature))
                {
                    continue;
                }
                if (bySignature.Count >= MAX_FILES_SCANNED)
                {
                    _filesCapped = true;
                    continue;
                }
                bySignature.Add(signature, fileInfo);
            }
            return bySignature.Values.ToList();
        }

        /// <summary>
        /// What makes two files likely to carry the same terms: the format they are in, and the instrument
        /// configuration recorded for them. Both are already in memory from the .skyd, so grouping by this
        /// costs no I/O.
        /// </summary>
        private static string FileSignature(ChromFileInfo fileInfo)
        {
            var signature = new StringBuilder(fileInfo.FilePath.GetExtension() ?? string.Empty);
            foreach (var instrument in fileInfo.InstrumentInfoList)
            {
                signature.Append(@"|").Append(instrument.Model).Append(@"/").Append(instrument.Ionization)
                    .Append(@"/").Append(instrument.Analyzer).Append(@"/").Append(instrument.Detector);
            }
            return signature.ToString();
        }

        /// <summary>
        /// Reads one file's terms, or reports that it could not. False means nothing was learned from this
        /// file, which the caller needs to tell apart from learning that it carries no terms.
        /// </summary>
        private bool ReadTermsCached(ChromFileInfo fileInfo, ILongWaitBroker broker,
            out ValuesByAccession terms)
        {
            var signature = FileSignature(fileInfo);
            lock (TERMS_BY_SIGNATURE)
            {
                if (TERMS_BY_SIGNATURE.TryGetValue(signature, out var cached))
                {
                    terms = cached;
                    return true;
                }
            }

            terms = ReadTerms(fileInfo.FilePath,
                broker?.CancellationToken ?? CancellationToken.None);
            if (terms == null)
            {
                // Unreadable or canceled. Not cached, so a file that is merely offline right now gets
                // another chance the next time the editor is opened.
                terms = new ValuesByAccession();
                return false;
            }
            lock (TERMS_BY_SIGNATURE)
            {
                TERMS_BY_SIGNATURE[signature] = terms;
            }
            return true;
        }

        /// <summary>
        /// The terms in the head of one file, with their values, or null if it could not be read. Missing or unreadable
        /// files are ordinary here - documents get shared without their raw data - so this reports the
        /// failure as "nothing learned" rather than raising it at the user, who did not ask for a file to
        /// be opened and cannot act on the news that one is gone.
        /// </summary>
        private ValuesByAccession ReadTerms(MsDataFileUri filePath, CancellationToken cancellationToken)
        {
            try
            {
                var openParams = new OpenMsDataFileParams(cancellationToken)
                {
                    DownloadPath = Path.GetDirectoryName(_documentFilePath) ?? Directory.GetCurrentDirectory()
                };
                using var dataFile = filePath.OpenMsDataFile(openParams);
                var terms = new ValuesByAccession();
                foreach (var term in dataFile.GetDistinctOtherParams(MAX_SPECTRA_PER_FILE, cancellationToken))
                {
                    terms.Add(term);
                }
                return terms;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// The distinct values seen for each CV accession. A term with no value (a flag) is still recorded,
        /// with an empty set, since its presence alone is what makes its column answerable.
        /// </summary>
        public class ValuesByAccession : Dictionary<string, HashSet<string>>
        {
            public void Add(SpectrumMetadataTerm term)
            {
                if (!TryGetValue(term.Accession, out var values))
                {
                    values = new HashSet<string>();
                    Add(term.Accession, values);
                }
                if (!string.IsNullOrEmpty(term.Value))
                {
                    values.Add(term.Value);
                }
            }

            public void UnionWith(ValuesByAccession other)
            {
                foreach (var entry in other)
                {
                    if (!TryGetValue(entry.Key, out var values))
                    {
                        values = new HashSet<string>();
                        Add(entry.Key, values);
                    }
                    values.UnionWith(entry.Value);
                }
            }
        }
    }
}
