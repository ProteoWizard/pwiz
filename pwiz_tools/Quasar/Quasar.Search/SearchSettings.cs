/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Ported from Sage (https://github.com/lazear/sage), the search settings of
 * crates/sage-cli/src/input.rs (Input, Search) and how crates/sage-cli/src/runner.rs applies them,
 * Copyright (c) 2022 Michael Lazear, MIT License (see THIRD-PARTY-NOTICES.txt).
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
using System.IO;
using System.Text.Json;

namespace pwiz.Quasar.Search
{
    /// <summary>
    /// The search part of a Sage JSON configuration, with Sage's defaults for missing keys.
    /// Quantification, retention-time prediction, FDR and output settings are not read.
    /// </summary>
    public sealed class SearchSettings
    {
        public SearchSettings()
        {
            ReportPsms = 1;
            MinPeaks = 15;
            MaxPeaks = 150;
            MinMatchedPeaks = 4;
            MinPrecursorCharge = 2;
            MaxPrecursorCharge = 4;
            Deisotope = true;
            ScoreType = ScoreType.SageHyperScore;
            MzmlPaths = new List<string>();
        }

        /// <summary>Reads a Sage JSON configuration file.</summary>
        public static SearchSettings Read(string path)
        {
            return Parse(File.ReadAllText(path));
        }

        public static SearchSettings Parse(string json)
        {
            using var document = JsonDocument.Parse(json);
            return FromJson(document.RootElement);
        }

        public static SearchSettings FromJson(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object)
                throw SageJson.InvalidValue(@"configuration", root);
            var settings = new SearchSettings();
            bool hasPrecursorTol = false, hasFragmentTol = false, hasDatabase = false;
            foreach (var property in root.EnumerateObject())
            {
                var value = property.Value;
                string key = property.Name;
                if (value.ValueKind == JsonValueKind.Null)
                    continue;
                switch (key)
                {
                    case @"database":
                        settings.Database = SageJson.ReadDatabaseBuilder(value);
                        hasDatabase = true;
                        break;
                    case @"precursor_tol":
                        settings.PrecursorTol = SageJson.ReadTolerance(value, key);
                        hasPrecursorTol = true;
                        break;
                    case @"fragment_tol":
                        settings.FragmentTol = SageJson.ReadTolerance(value, key);
                        hasFragmentTol = true;
                        break;
                    case @"report_psms": settings.ReportPsms = SageJson.ReadCount(value, key); break;
                    case @"chimera": settings.Chimera = SageJson.ReadBool(value, key); break;
                    case @"wide_window": settings.WideWindow = SageJson.ReadBool(value, key); break;
                    case @"all_precursors": settings.AllPrecursors = SageJson.ReadBool(value, key); break;
                    case @"candidate_precursor_tol":
                        settings.CandidatePrecursorTol = SageJson.ReadTolerance(value, key);
                        break;
                    case @"min_peaks": settings.MinPeaks = SageJson.ReadCount(value, key); break;
                    case @"max_peaks": settings.MaxPeaks = SageJson.ReadCount(value, key); break;
                    case @"max_fragment_charge": settings.MaxFragmentCharge = SageJson.ReadInteger(value, key, 0, byte.MaxValue); break;
                    case @"min_matched_peaks": settings.MinMatchedPeaks = SageJson.ReadInteger(value, key, 0, ushort.MaxValue); break;
                    case @"min_preliminary_matched": settings.MinPreliminaryMatched = SageJson.ReadInteger(value, key, 0, ushort.MaxValue); break;
                    case @"precursor_charge":
                    {
                        var (low, high) = ReadPair(value, key, 0, byte.MaxValue);
                        if (low > high)
                            throw new SageConfigException(string.Format(QuasarSearchResources.Config_PrecursorCharges, low, high));
                        settings.MinPrecursorCharge = low;
                        settings.MaxPrecursorCharge = high;
                        break;
                    }
                    case @"override_precursor_charge": settings.OverridePrecursorCharge = SageJson.ReadBool(value, key); break;
                    case @"isotope_errors":
                    {
                        var (low, high) = ReadPair(value, key, sbyte.MinValue, sbyte.MaxValue);
                        if (low > high)
                            throw new SageConfigException(string.Format(QuasarSearchResources.Config_IsotopeErrors, low, high));
                        settings.MinIsotopeError = low;
                        settings.MaxIsotopeError = high;
                        break;
                    }
                    case @"deisotope": settings.Deisotope = SageJson.ReadBool(value, key); break;
                    case @"annotate_matches": settings.AnnotateMatches = SageJson.ReadBool(value, key); break;
                    case @"score_type": settings.ScoreType = ReadScoreType(value, key); break;
                    case @"output_directory": settings.OutputDirectory = SageJson.ReadString(value, key); break;
                    case @"mzml_paths":
                        foreach (var path in SageJson.ReadArray(value, key))
                            settings.MzmlPaths.Add(SageJson.ReadString(path, key));
                        break;
                }
            }

            if (!hasDatabase)
                throw new SageConfigException(string.Format(QuasarSearchResources.Config_MissingKey, @"database"));
            if (!hasPrecursorTol)
                throw new SageConfigException(string.Format(QuasarSearchResources.Config_MissingKey, @"precursor_tol"));
            if (!hasFragmentTol)
                throw new SageConfigException(string.Format(QuasarSearchResources.Config_MissingKey, @"fragment_tol"));
            if (settings.PrecursorTol.Unit == ToleranceUnit.mz || settings.CandidatePrecursorTol?.Unit == ToleranceUnit.mz)
                throw new SageConfigException(QuasarSearchResources.Config_MzPrecursorTolerance);
            return settings;
        }

        public DatabaseBuilder Database { get; set; }
        public Tolerance PrecursorTol { get; set; }
        /// <summary>The fragment tolerance: Sage's ppm or Da, or an m/z (Th) tolerance (see <see cref="ToleranceUnit.mz"/>).</summary>
        public Tolerance FragmentTol { get; set; }

        /// <summary>
        /// True when the fragment tolerance is in m/z: the PSM errors are then reported in Th
        /// (<see cref="Feature.FragmentMzError"/>, <see cref="Feature.PrecursorMzError"/>, written as
        /// fragment_mz_error and precursor_mz_error) in place of Sage's fragment_ppm and precursor_ppm.
        /// </summary>
        public bool MzErrors => FragmentTol.Unit == ToleranceUnit.mz;
        public int ReportPsms { get; set; }
        public bool Chimera { get; set; }
        public bool WideWindow { get; set; }

        /// <summary>
        /// all_precursors (not in Sage): search every precursor of a spectrum, each one of known charge
        /// narrowly at that charge (<see cref="Scorer.AllPrecursors"/>).
        /// </summary>
        public bool AllPrecursors { get; set; }

        /// <summary>
        /// candidate_precursor_tol (not in Sage): with <see cref="AllPrecursors"/>, the tolerance for a
        /// precursor of known charge; null for <see cref="PrecursorTol"/>.
        /// </summary>
        public Tolerance? CandidatePrecursorTol { get; set; }

        /// <summary>Spectra with fewer peaks (after processing) are not searched.</summary>
        public int MinPeaks { get; set; }

        /// <summary>The most intense peaks kept per spectrum.</summary>
        public int MaxPeaks { get; set; }

        public int? MaxFragmentCharge { get; set; }
        public int MinMatchedPeaks { get; set; }

        /// <summary>
        /// The fragments a preliminary hit must match in the index to be fully scored (0: no
        /// minimum, as Sage). With a y-only index this counts y ions only.
        /// </summary>
        public int? MinPreliminaryMatched { get; set; }
        public int MinPrecursorCharge { get; set; }
        public int MaxPrecursorCharge { get; set; }
        public bool OverridePrecursorCharge { get; set; }
        public int MinIsotopeError { get; set; }
        public int MaxIsotopeError { get; set; }
        public bool Deisotope { get; set; }
        public bool AnnotateMatches { get; set; }
        public ScoreType ScoreType { get; set; }
        public string OutputDirectory { get; set; }
        public List<string> MzmlPaths { get; }

        /// <summary>The spectrum processing these settings ask for (no TMT, so no deisotoping floor).</summary>
        public SpectrumProcessor CreateSpectrumProcessor()
        {
            return new SpectrumProcessor(MaxPeaks, Deisotope, 0.0f);
        }

        /// <summary>A scorer over <paramref name="db"/> with these settings, as Sage's runner builds it.</summary>
        public Scorer CreateScorer(IndexedDatabase db)
        {
            return new Scorer(db)
            {
                PrecursorTol = PrecursorTol,
                FragmentTol = FragmentTol,
                MinMatchedPeaks = MinMatchedPeaks,
                MinPreliminaryMatched = MinPreliminaryMatched ?? 0,
                MinIsotopeErr = MinIsotopeError,
                MaxIsotopeErr = MaxIsotopeError,
                MinPrecursorCharge = MinPrecursorCharge,
                MaxPrecursorCharge = MaxPrecursorCharge,
                OverridePrecursorCharge = OverridePrecursorCharge,
                MaxFragmentCharge = MaxFragmentCharge,
                Chimera = Chimera,
                ReportPsms = ReportPsms,
                WideWindow = WideWindow,
                AllPrecursors = AllPrecursors,
                CandidatePrecursorTol = CandidatePrecursorTol,
                AnnotateMatches = AnnotateMatches,
                ScoreType = ScoreType
            };
        }

        /// <summary>True for a spectrum Sage searches: MS2 with at least <see cref="MinPeaks"/> peaks.</summary>
        public bool IsSearchable(ProcessedSpectrum spectrum)
        {
            return spectrum.Masses.Length >= MinPeaks && spectrum.Level == 2;
        }

        private static (int Low, int High) ReadPair(JsonElement element, string key, int min, int max)
        {
            var values = SageJson.ReadArray(element, key);
            if (values.Count != 2)
                throw SageJson.InvalidValue(key, element);
            return (SageJson.ReadInteger(values[0], key, min, max), SageJson.ReadInteger(values[1], key, min, max));
        }

        private static ScoreType ReadScoreType(JsonElement element, string key)
        {
            switch (SageJson.ReadString(element, key))
            {
                case @"SageHyperScore": return ScoreType.SageHyperScore;
                case @"OpenMSHyperScore": return ScoreType.OpenMSHyperScore;
                default: throw SageJson.InvalidValue(key, element);
            }
        }
    }
}
