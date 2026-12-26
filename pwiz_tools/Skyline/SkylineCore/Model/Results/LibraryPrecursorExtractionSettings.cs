/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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
using System.Linq;
using pwiz.BiblioSpec.IO;
using pwiz.CommonMsData;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// <see cref="LibraryExtractionSettings"/> for a file whose library has parameters or m/z values
    /// for individual precursors. Only what <see cref="ForPrecursor"/> returns can be extracted with.
    /// </summary>
    public sealed class LibraryPrecursorExtractionSettings : ExtractionSettings
    {
        private readonly MsDataFileUri _filePath;
        private readonly Library _library;
        private readonly BlibFileParameters _fileParameters;
        private readonly int _msLevel;
        private readonly LibraryExtractionSettings _fileSettings;

        public LibraryPrecursorExtractionSettings(MsDataFileUri filePath, Library library, BlibFileParameters fileParameters, int msLevel)
        {
            _filePath = filePath;
            _library = library;
            _fileParameters = fileParameters;
            _msLevel = msLevel;
            var parameters = fileParameters.FindExtractionParameters(msLevel);
            if (parameters != null)
                _fileSettings = new LibraryExtractionSettings(filePath, parameters, msLevel);
            IsHighAccuracy = new LibraryExtractionSettings(filePath, fileParameters.FindFirstExtractionParameters(msLevel), msLevel).IsHighAccuracy;
        }

        public override bool IsHighAccuracy { get; }
        public override ExtractionSettings FileSettings { get { return _fileSettings; } }

        public override bool DependsOnRetentionTime
        {
            get
            {
                return _fileParameters.ParameterSets
                    .Where(set => set.ParameterType == BlibParameterSet.TYPE_EXTRACTION_PARAMETERS && (set.MsLevel ?? _msLevel) == _msLevel)
                    .Any(set => ExtractionParameters.FromJson(set.Json).RetentionTimes?.Count > 1);
            }
        }

        public override ChromExtractor Extractor
        {
            get { throw new InvalidOperationException(); }
        }

        public override double GetWidth(double mz, double retentionTime)
        {
            throw new InvalidOperationException();
        }

        /// <summary>
        /// With the m/z values the library has for the precursor, if the search tool looked for exactly
        /// those: the precursor's own settings, or those of the same precursor with another label type, or
        /// <see cref="FileSettings"/>. Throws <see cref="MissingDataException"/> when there are none.
        /// </summary>
        public override ExtractionSettings ForPrecursor(SrmSettings settings, PeptideDocNode nodePep, TransitionGroupDocNode nodeGroup)
        {
            var parameters = settings.GetLibKeys(nodePep, nodeGroup).Select(_library.FindSpectrumId)
                .Where(id => id.HasValue)
                .Select(id => _fileParameters.FindPrecursorExtractionParameters(_msLevel, id.Value))
                .FirstOrDefault(found => found != null);
            var extractionSettings = parameters == null ? _fileSettings : new LibraryExtractionSettings(_filePath, parameters, _msLevel);
            if (extractionSettings == null)
                throw new NoLibraryExtractionException(_filePath, _msLevel, nodeGroup.GetLibKey(settings, nodePep));
            var libraryMzs = extractionSettings.UsesLibraryMzs ? FindLibraryMzs(settings, nodePep, nodeGroup) : null;
            return libraryMzs == null ? extractionSettings : extractionSettings.ChangeLibraryMzs(libraryMzs);
        }

        /// <summary>
        /// The m/z values of the precursor itself: another label type, and what a decoy was made from,
        /// have different ones.
        /// </summary>
        private LibraryMzs FindLibraryMzs(SrmSettings settings, PeptideDocNode nodePep, TransitionGroupDocNode nodeGroup)
        {
            if (nodeGroup.IsDecoy)
                return null;
            var key = nodeGroup.GetLibKey(settings, nodePep);
            var tolerance = settings.TransitionSettings.Libraries.IonMatchMzTolerance;
            if (_msLevel == 1)
            {
                double? precursorMz = _library.FindPrecursorMz(key);
                return precursorMz.HasValue ? LibraryMzs.FromPrecursor(nodeGroup.PrecursorMz.Value, precursorMz.Value, tolerance) : null;
            }
            if (!_library.TryLoadSpectrum(key, out var spectrum) || spectrum.Peaks.Length == 0)
                return null;
            return LibraryMzs.FromPeaks(spectrum.Peaks.Select(peak => peak.Mz), tolerance);
        }
    }
}
