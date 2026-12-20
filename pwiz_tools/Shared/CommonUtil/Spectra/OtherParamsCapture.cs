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
using System.Collections.Generic;

namespace pwiz.Common.Spectra
{
    /// <summary>
    /// Tells a spectrum reader which spectra to collect the uninterpreted CV/user parameters
    /// (<see cref="SpectrumMetadata.OtherParams"/>) of, and which of those terms to keep on each spectrum.
    /// For import it also records a catalog of the terms the file carries, so a document can later say what
    /// could have been filtered on without keeping a value for every spectrum.
    ///
    /// Most of these terms take a different value in nearly every spectrum (base peak m/z and intensity,
    /// observed m/z range), so keeping them all per spectrum costs about a kilobyte a spectrum for as long as
    /// the document is open. Import therefore keeps per-spectrum values only for the terms the document
    /// filters on - the only ones a re-import can use - and summarizes the rest in the catalog: each term's
    /// description once, with up to <see cref="MAX_CATALOG_VALUES"/> of its values.
    ///
    /// When the document filters on no term, nothing is kept per spectrum and only the first
    /// <see cref="SAMPLE_SPECTRA_PER_TYPE"/> spectra of each kind (MS level and scan description) are
    /// examined, so a plain import pays almost nothing for the catalog. When it does filter on one, every
    /// spectrum is examined anyway, so its catalog covers every spectrum read.
    ///
    /// Thread-safe: a reader may be driven from a background thread while the catalog is read elsewhere.
    /// </summary>
    public sealed class OtherParamsCapture
    {
        /// <summary>How many distinct values of a term the catalog keeps, enough to suggest values for it.</summary>
        public const int MAX_CATALOG_VALUES = 20;

        /// <summary>How many spectra of each kind are examined when no term is being filtered on.</summary>
        public const int SAMPLE_SPECTRA_PER_TYPE = 100;

        private readonly HashSet<string> _retainedAccessions; // null keeps every term
        private readonly int? _samplesPerType; // null examines every spectrum
        private readonly bool _recordCatalog;
        private readonly Dictionary<(int MsLevel, string ScanDescription), int> _sampledByType =
            new Dictionary<(int MsLevel, string ScanDescription), int>();
        private readonly Dictionary<string, CatalogEntry> _catalogByAccession = new Dictionary<string, CatalogEntry>();
        private readonly List<CatalogEntry> _catalog = new List<CatalogEntry>();

        private OtherParamsCapture(HashSet<string> retainedAccessions, int? samplesPerType, bool recordCatalog)
        {
            _retainedAccessions = retainedAccessions;
            _samplesPerType = samplesPerType;
            _recordCatalog = recordCatalog;
        }

        /// <summary>
        /// Every term of every spectrum read, kept on the spectrum, for showing a spectrum's metadata. Nothing
        /// is cataloged, which leaves it stateless and so shareable: the caller reads only the spectra it shows.
        /// </summary>
        public static readonly OtherParamsCapture DISPLAY = new OtherParamsCapture(null, null, false);

        /// <summary>
        /// For importing a file whose spectrum filters refer to <paramref name="filteredAccessions"/>: keeps
        /// only those terms on each spectrum, and catalogs every term seen.
        /// </summary>
        public static OtherParamsCapture ForImport(ICollection<string> filteredAccessions)
        {
            bool filtering = filteredAccessions.Count > 0;
            return new OtherParamsCapture(new HashSet<string>(filteredAccessions),
                filtering ? null : SAMPLE_SPECTRA_PER_TYPE, true);
        }

        /// <summary>
        /// Whether the reader should collect this spectrum's terms. Called once per spectrum read, before the
        /// terms are walked, so a spectrum past the sample costs nothing.
        /// </summary>
        public bool ShouldCapture(SpectrumMetadata metadata)
        {
            if (!_samplesPerType.HasValue)
            {
                return true;
            }
            var key = (metadata.MsLevel, metadata.ScanDescription);
            lock (this)
            {
                _sampledByType.TryGetValue(key, out int count);
                if (count >= _samplesPerType.Value)
                {
                    return false;
                }
                _sampledByType[key] = count + 1;
                return true;
            }
        }

        /// <summary>
        /// Records one spectrum's terms in the catalog and returns the ones to keep on the spectrum. The kept
        /// terms share their accession, name, unit and definition with every other spectrum's, so only the
        /// value is held per spectrum.
        /// </summary>
        public IList<SpectrumMetadataTerm> Capture(IList<SpectrumMetadataTerm> terms)
        {
            if (!_recordCatalog && _retainedAccessions == null)
            {
                return terms;
            }
            var retained = new List<SpectrumMetadataTerm>();
            lock (this)
            {
                foreach (var term in terms)
                {
                    if (!_catalogByAccession.TryGetValue(term.Accession, out var entry))
                    {
                        entry = new CatalogEntry(term);
                        _catalogByAccession.Add(term.Accession, entry);
                        _catalog.Add(entry);
                    }
                    entry.AddValue(term.Value);
                    if (_retainedAccessions == null || _retainedAccessions.Contains(term.Accession))
                    {
                        retained.Add(entry.WithValue(term.Value));
                    }
                }
            }
            return retained;
        }

        /// <summary>
        /// The terms seen so far, in the order first seen: one entry per cataloged value of each term, or a
        /// single entry with an empty value for a term seen only without one (a flag). Null when this capture
        /// keeps no catalog.
        /// </summary>
        public IList<SpectrumMetadataTerm> GetCatalog()
        {
            if (!_recordCatalog)
            {
                return null;
            }
            var catalog = new List<SpectrumMetadataTerm>();
            lock (this)
            {
                foreach (var entry in _catalog)
                {
                    if (entry.Values.Count == 0)
                    {
                        catalog.Add(entry.WithValue(string.Empty));
                    }
                    else
                    {
                        foreach (var value in entry.Values)
                        {
                            catalog.Add(entry.WithValue(value));
                        }
                    }
                }
            }
            return catalog;
        }

        private class CatalogEntry
        {
            private readonly SpectrumMetadataTerm _template;
            private readonly HashSet<string> _valueSet = new HashSet<string>();

            public CatalogEntry(SpectrumMetadataTerm template)
            {
                _template = template;
            }

            /// <summary>Distinct non-empty values, in the order first seen, up to <see cref="MAX_CATALOG_VALUES"/>.</summary>
            public List<string> Values { get; } = new List<string>();

            public void AddValue(string value)
            {
                if (!string.IsNullOrEmpty(value) && Values.Count < MAX_CATALOG_VALUES && _valueSet.Add(value))
                {
                    Values.Add(value);
                }
            }

            public SpectrumMetadataTerm WithValue(string value)
            {
                if (value == _template.Value)
                {
                    return _template;
                }
                return new SpectrumMetadataTerm(_template.Accession, _template.Name, value, _template.Unit,
                    _template.UnitAccession, _template.Definition);
            }
        }
    }
}
