/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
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
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Quasar.Search;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// Quasar Search's reading of Sage's JSON configuration (<see cref="SearchSettings"/>,
    /// <see cref="SageJson"/>, <see cref="DatabaseBuilder"/>): the settings resolved from every
    /// golden case's configuration and from a minimal one equal those Rust Sage wrote to its
    /// results.json (TestData/QuasarSearch/resolved-settings.json); every key is read; and each value
    /// Rust Sage rejects is rejected with its resource message, while what Sage accepts (nulls,
    /// unknown keys) is accepted.
    /// </summary>
    [TestClass]
    public class QuasarSearchSettingsTest
    {
        private const string BASE_CONFIG = @"{
            ""database"": {""enzyme"": {""missed_cleavages"": 1}, ""static_mods"": {""C"": 57.021464}},
            ""precursor_tol"": {""da"": [-1.6, 1.6]},
            ""fragment_tol"": {""ppm"": [-10, 10]}
        }";

        [TestMethod]
        public void TestResolvedSettingsMatchSage()
        {
            using var resolved = JsonDocument.Parse(File.ReadAllText(QuasarSearchTestData.DataPath(@"resolved-settings.json")));
            var cases = resolved.RootElement.EnumerateObject().ToList();
            Assert.AreEqual(10, cases.Count);
            foreach (var resolvedCase in cases)
                AssertResolvedLikeSage(resolvedCase.Name, resolvedCase.Value);
        }

        [TestMethod]
        public void TestSettingsKeysAndDefaults()
        {
            DefaultsNotInResultsJson();
            EveryKeyRead();
            ScorerAndProcessorCarryTheSettings();
            SearchableSpectra();
            BuilderDefaultsAndLimits();
        }

        [TestMethod]
        public void TestInvalidSettings()
        {
            RejectedConfigurations();
            RejectedTolerances();
            RejectedDatabaseValues();
            RejectedModifications();
            RejectedEnzymeValues();
            AcceptedAsSageAccepts();
        }

        /// <summary>
        /// One configuration resolved as Sage did: the database parameters written back in Sage's
        /// results.json shape, and every search setting results.json reports.
        /// </summary>
        private static void AssertResolvedLikeSage(string name, JsonElement expected)
        {
            var settings = SearchSettings.Read(QuasarSearchTestData.DataPath(name + @".json"));
            settings.Database.Fasta = @"none";
            var database = SageJson.WriteDatabaseParameters(settings.Database.MakeParameters());
            AssertJsonEquivalent(expected.GetProperty(@"database"), QuasarSearchTestData.Json(database.ToJsonString()),
                name + @".database");

            AssertTolerance(expected.GetProperty(@"precursor_tol"), settings.PrecursorTol, name);
            AssertTolerance(expected.GetProperty(@"fragment_tol"), settings.FragmentTol, name);
            AssertPair(expected.GetProperty(@"precursor_charge"), settings.MinPrecursorCharge, settings.MaxPrecursorCharge, name);
            AssertPair(expected.GetProperty(@"isotope_errors"), settings.MinIsotopeError, settings.MaxIsotopeError, name);
            Assert.AreEqual(expected.GetProperty(@"override_precursor_charge").GetBoolean(), settings.OverridePrecursorCharge, name);
            Assert.AreEqual(expected.GetProperty(@"deisotope").GetBoolean(), settings.Deisotope, name);
            Assert.AreEqual(expected.GetProperty(@"chimera").GetBoolean(), settings.Chimera, name);
            Assert.AreEqual(expected.GetProperty(@"wide_window").GetBoolean(), settings.WideWindow, name);
            Assert.AreEqual(expected.GetProperty(@"min_peaks").GetInt32(), settings.MinPeaks, name);
            Assert.AreEqual(expected.GetProperty(@"max_peaks").GetInt32(), settings.MaxPeaks, name);
            Assert.AreEqual(expected.GetProperty(@"min_matched_peaks").GetInt32(), settings.MinMatchedPeaks, name);
            Assert.AreEqual(expected.GetProperty(@"report_psms").GetInt32(), settings.ReportPsms, name);
            var maxFragmentCharge = expected.GetProperty(@"max_fragment_charge");
            int? expectedMaxFragmentCharge = maxFragmentCharge.ValueKind == JsonValueKind.Null ? null : maxFragmentCharge.GetInt32();
            Assert.AreEqual(expectedMaxFragmentCharge, settings.MaxFragmentCharge, name);
            Assert.AreEqual(expected.GetProperty(@"score_type").GetString(), settings.ScoreType.ToString(), name);
        }

        /// <summary>The defaults results.json does not show (it leaves these keys out).</summary>
        private static void DefaultsNotInResultsJson()
        {
            var settings = SearchSettings.Parse(BASE_CONFIG);
            Assert.IsFalse(settings.AnnotateMatches);
            Assert.IsNull(settings.OutputDirectory);
            Assert.AreEqual(0, settings.MzmlPaths.Count);
            Assert.IsFalse(settings.MzErrors);
        }

        private static void EveryKeyRead()
        {
            var settings = SearchSettings.Parse(@"{
                ""database"": {""fasta"": ""proteins.fasta""},
                ""precursor_tol"": {""ppm"": [-20, 30]},
                ""fragment_tol"": {""pct"": [-0.5, 0.25]},
                ""report_psms"": 7, ""chimera"": true, ""wide_window"": true, ""min_peaks"": 3, ""max_peaks"": 99,
                ""max_fragment_charge"": 3, ""min_matched_peaks"": 9, ""precursor_charge"": [1, 6],
                ""override_precursor_charge"": true, ""isotope_errors"": [-2, 4], ""deisotope"": false,
                ""annotate_matches"": true, ""score_type"": ""OpenMSHyperScore"", ""output_directory"": ""out"",
                ""mzml_paths"": [""a.mzML"", ""b.mzML""],
                ""quant"": {""lfq"": true}, ""predict_rt"": false, ""write_pin"": true
            }");
            Assert.AreEqual(@"proteins.fasta", settings.Database.Fasta);
            Assert.AreEqual(Tolerance.Ppm(-20.0f, 30.0f), settings.PrecursorTol);
            Assert.AreEqual(Tolerance.Pct(-0.5f, 0.25f), settings.FragmentTol);
            Assert.AreEqual(7, settings.ReportPsms);
            Assert.IsTrue(settings.Chimera);
            Assert.IsTrue(settings.WideWindow);
            Assert.AreEqual(3, settings.MinPeaks);
            Assert.AreEqual(99, settings.MaxPeaks);
            Assert.AreEqual(3, settings.MaxFragmentCharge);
            Assert.AreEqual(9, settings.MinMatchedPeaks);
            Assert.AreEqual((1, 6), (settings.MinPrecursorCharge, settings.MaxPrecursorCharge));
            Assert.IsTrue(settings.OverridePrecursorCharge);
            Assert.AreEqual((-2, 4), (settings.MinIsotopeError, settings.MaxIsotopeError));
            Assert.IsFalse(settings.Deisotope);
            Assert.IsTrue(settings.AnnotateMatches);
            Assert.AreEqual(ScoreType.OpenMSHyperScore, settings.ScoreType);
            Assert.AreEqual(@"out", settings.OutputDirectory);
            CollectionAssert.AreEqual(new[] { @"a.mzML", @"b.mzML" }, settings.MzmlPaths);
        }

        private static void ScorerAndProcessorCarryTheSettings()
        {
            var settings = SearchSettings.Parse(@"{
                ""database"": {}, ""precursor_tol"": {""da"": [-2, 3]}, ""fragment_tol"": {""mz"": [-0.4, 0.5]},
                ""report_psms"": 4, ""chimera"": true, ""wide_window"": true, ""max_peaks"": 77, ""max_fragment_charge"": 2,
                ""min_matched_peaks"": 5, ""precursor_charge"": [1, 5], ""override_precursor_charge"": true,
                ""isotope_errors"": [-1, 2], ""deisotope"": false, ""annotate_matches"": true, ""score_type"": ""OpenMSHyperScore""
            }");
            Assert.IsTrue(settings.MzErrors);
            var scorer = settings.CreateScorer(null);
            Assert.AreEqual(Tolerance.Da(-2.0f, 3.0f), scorer.PrecursorTol);
            Assert.AreEqual(Tolerance.Mz(-0.4f, 0.5f), scorer.FragmentTol);
            Assert.AreEqual(5, scorer.MinMatchedPeaks);
            Assert.AreEqual((-1, 2), (scorer.MinIsotopeErr, scorer.MaxIsotopeErr));
            Assert.AreEqual((1, 5), (scorer.MinPrecursorCharge, scorer.MaxPrecursorCharge));
            Assert.IsTrue(scorer.OverridePrecursorCharge);
            Assert.AreEqual(2, scorer.MaxFragmentCharge);
            Assert.IsTrue(scorer.Chimera);
            Assert.AreEqual(4, scorer.ReportPsms);
            Assert.IsTrue(scorer.WideWindow);
            Assert.IsTrue(scorer.AnnotateMatches);
            Assert.AreEqual(ScoreType.OpenMSHyperScore, scorer.ScoreType);
            Assert.IsFalse(scorer.AllPrecursors);
            Assert.IsNull(scorer.CandidatePrecursorTol);

            // Quasar Search's: every precursor searched, those of known charge within their own tolerance.
            var all = SearchSettings.Parse(BASE_CONFIG.Replace(@"""database""",
                @"""all_precursors"": true, ""candidate_precursor_tol"": {""ppm"": [-10, 10]}, ""database"""));
            Assert.IsTrue(all.AllPrecursors);
            var allScorer = all.CreateScorer(null);
            Assert.IsTrue(allScorer.AllPrecursors);
            Assert.AreEqual(Tolerance.Ppm(-10.0f, 10.0f), allScorer.CandidatePrecursorTol);

            var processor = settings.CreateSpectrumProcessor();
            Assert.AreEqual(77, processor.TakeTopN);
            Assert.IsFalse(processor.Deisotope);
            Assert.AreEqual(0.0f, processor.MinDeisotopeMz);
        }

        /// <summary>Sage searches MS2 spectra with at least min_peaks peaks.</summary>
        private static void SearchableSpectra()
        {
            var settings = SearchSettings.Parse(BASE_CONFIG.Replace(@"""database""", @"""min_peaks"": 3, ""database"""));
            Assert.IsTrue(settings.IsSearchable(Spectrum(2, 3)));
            Assert.IsFalse(settings.IsSearchable(Spectrum(2, 2)));
            Assert.IsFalse(settings.IsSearchable(Spectrum(1, 5)));
            Assert.IsFalse(settings.IsSearchable(Spectrum(3, 5)));
        }

        /// <summary>
        /// Sage's normalizations when the parameters are made (bucket size rounded up to a power of
        /// two, at least 1 variable modification and combination), its enzyme defaults (a configured
        /// enzyme without "restrict" blocks nothing and allows 1 missed cleavage), and the FASTA required.
        /// </summary>
        private static void BuilderDefaultsAndLimits()
        {
            var parameters = Builder(@"{""fasta"": ""x"", ""bucket_size"": 0, ""max_variable_mods"": 0, ""max_combinations"": 0}")
                .MakeParameters();
            Assert.AreEqual(1, parameters.BucketSize);
            Assert.AreEqual(1, parameters.MaxVariableMods);
            Assert.AreEqual(1, parameters.MaxCombinations);
            Assert.AreEqual(4096, Builder(@"{""fasta"": ""x"", ""bucket_size"": 4000}").MakeParameters().BucketSize);
            Assert.AreEqual(4096, Builder(@"{""fasta"": ""x"", ""bucket_size"": 4096}").MakeParameters().BucketSize);

            var configured = Builder(@"{""fasta"": ""x"", ""enzyme"": {""cleave_at"": ""K""}}").MakeParameters().Enzyme.ToParameters();
            Assert.AreEqual(1, configured.MissedCleavages);
            Assert.AreEqual((5, 50), (configured.MinLen, configured.MaxLen));
            Assert.IsNotNull(configured.Enzyme);
            Assert.IsFalse(configured.Enzyme.SkipSuffix.Any(skip => skip));
            Assert.IsTrue(configured.Enzyme.CTerminal);
            Assert.IsFalse(configured.Enzyme.SemiEnzymatic);
            var nonSpecific = Builder(@"{""fasta"": ""x"", ""enzyme"": {""cleave_at"": """"}}").MakeParameters().Enzyme.ToParameters();
            Assert.IsNull(nonSpecific.Enzyme);

            var error = Assert.ThrowsException<SageConfigException>(() => Builder(@"{}").MakeParameters());
            Assert.AreEqual(QuasarSearchResources.Config_FastaRequired, error.Message);
        }

        private static void RejectedConfigurations()
        {
            AssertRejected(@"[]", InvalidValue(@"configuration", @"[]"));
            AssertRejected(Without(@"database"), string.Format(QuasarSearchResources.Config_MissingKey, @"database"));
            AssertRejected(Without(@"precursor_tol"), string.Format(QuasarSearchResources.Config_MissingKey, @"precursor_tol"));
            AssertRejected(Without(@"fragment_tol"), string.Format(QuasarSearchResources.Config_MissingKey, @"fragment_tol"));
            AssertRejected(With(@"precursor_charge", @"[4, 2]"), string.Format(QuasarSearchResources.Config_PrecursorCharges, 4, 2));
            AssertInvalidValue(@"precursor_charge", @"[2]");
            AssertInvalidValue(@"precursor_charge", @"[2, 3, 4]");
            AssertInvalidValue(@"precursor_charge", @"[2, 300]", @"precursor_charge", @"300");
            AssertRejected(With(@"isotope_errors", @"[3, -1]"), string.Format(QuasarSearchResources.Config_IsotopeErrors, 3, -1));
            AssertInvalidValue(@"isotope_errors", @"[-200, 0]", @"isotope_errors", @"-200");
            foreach (var value in new[] { @"-1", @"1.5", @"1.0", @"""3""" })
                AssertInvalidValue(@"report_psms", value);
            AssertInvalidValue(@"chimera", @"""yes""");
            AssertInvalidValue(@"chimera", @"1");
            foreach (var value in new[] { @"""Bogus""", @"""sagehyperscore""", @"1" })
                AssertInvalidValue(@"score_type", value);
            AssertInvalidValue(@"max_fragment_charge", @"256");
            AssertInvalidValue(@"min_matched_peaks", @"70000");
            AssertInvalidValue(@"min_peaks", @"-1");
            AssertInvalidValue(@"max_peaks", @"2.5");
            AssertInvalidValue(@"deisotope", @"""true""");
            AssertInvalidValue(@"override_precursor_charge", @"0");
            AssertInvalidValue(@"annotate_matches", @"""no""");
            AssertInvalidValue(@"output_directory", @"5");
            AssertInvalidValue(@"mzml_paths", @"""a.mzML""");
            AssertInvalidValue(@"mzml_paths", @"[1]", @"mzml_paths", @"1");
            AssertInvalidValue(@"database", @"5");
        }

        private static void RejectedTolerances()
        {
            foreach (var value in new[] { @"{""ppm"": [-10]}", @"{""ppm"": [-10, 10], ""da"": [-1, 1]}", @"{""th"": [-1, 1]}", @"[-10, 10]" })
                AssertInvalidValue(@"fragment_tol", value);
            AssertInvalidValue(@"fragment_tol", @"{""ppm"": [-10, ""x""]}", @"fragment_tol", @"""x""");
            AssertInvalidValue(@"fragment_tol", @"{""ppm"": ""x""}", @"fragment_tol", @"""x""");
            // An m/z tolerance is Quasar Search's, for fragments only (Sage rejects it for both).
            AssertRejected(With(@"precursor_tol", @"{""mz"": [-0.5, 0.5]}"), QuasarSearchResources.Config_MzPrecursorTolerance);
            AssertRejected(With(@"candidate_precursor_tol", @"{""mz"": [-0.5, 0.5]}"), QuasarSearchResources.Config_MzPrecursorTolerance);
            AssertInvalidValue(@"candidate_precursor_tol", @"[-10, 10]");
            AssertInvalidValue(@"all_precursors", @"1");
        }

        private static void RejectedDatabaseValues()
        {
            AssertInvalidValue(@"database.bucket_size", @"-1");
            AssertInvalidValue(@"database.enzyme", @"5");
            AssertInvalidValue(@"database.peptide_min_mass", @"""x""");
            foreach (var kind in new[] { @"""q""", @"""B""", @"1" })
                AssertRejected(With(@"database.ion_kinds", @"[" + kind + @"]"), string.Format(QuasarSearchResources.Config_InvalidIonKind, kind));
            AssertInvalidValue(@"database.ion_kinds", @"""b""");
            AssertInvalidValue(@"database.min_ion_index", @"-1");
            AssertInvalidValue(@"database.max_variable_mods", @"-1");
            AssertInvalidValue(@"database.max_combinations", @"""x""");
            AssertInvalidValue(@"database.decoy_tag", @"5");
            AssertInvalidValue(@"database.generate_decoys", @"""no""");
            AssertInvalidValue(@"database.fasta", @"5");
            AssertInvalidValue(@"database.prefilter_chunk_size", @"-5");
            AssertInvalidValue(@"database.prefilter", @"""x""");
            AssertInvalidValue(@"database.prefilter_low_memory", @"0");
        }

        private static void RejectedModifications()
        {
            AssertInvalidValue(@"database.static_mods", @"[57.02]");
            AssertRejected(With(@"database.static_mods", @"{""C"": ""x""}"), string.Format(QuasarSearchResources.ModEntry_InvalidShape, @"""x"""));
            AssertRejected(With(@"database.static_mods", @"{""CC"": 57.02}"), string.Format(QuasarSearchResources.Modification_TooLong, @"CC"));
            AssertInvalidValue(@"database.variable_mods", @"{""M"": 15.9949}", @"variable_mods", @"15.9949");
            AssertRejected(VariableMod(@"{""max_count"": 1}"), QuasarSearchResources.ModEntry_MissingMass);
            AssertRejected(VariableMod(@"{""mass"": 15.9949, ""count"": 1}"), string.Format(QuasarSearchResources.ModEntry_UnknownField, @"count"));
            AssertRejected(VariableMod(@"1e39"), QuasarSearchResources.ModEntry_MassOutOfRange);
            AssertRejected(VariableMod(@"{""mass"": 15.9949, ""max_count"": -1}"), InvalidValue(@"max_count", @"-1"));
            AssertRejected(VariableMod(@"{""mass"": 15.9949, ""name"": 5}"), InvalidValue(@"name", @"5"));
            AssertRejected(VariableMod(@"{""mass"": 15.9949, ""name"": ""Ox[""}"), string.Format(QuasarSearchResources.ModName_Invalid, @"Ox["));
            AssertRejected(VariableMod(@"{""mass"": 15.9949, ""name"": """"}"), string.Format(QuasarSearchResources.ModName_Invalid, string.Empty));
            AssertRejected(VariableMod(@"""15.9949"""), string.Format(QuasarSearchResources.ModEntry_InvalidShape, @"""15.9949"""));
            // Sage rejects a limit on a static modification when it makes the parameters.
            var staticLimit = SearchSettings.Parse(With(@"database.static_mods", @"{""C"": {""mass"": 57.02, ""max_count"": 1}}"));
            staticLimit.Database.Fasta = @"x";
            var error = Assert.ThrowsException<SageConfigException>(() => staticLimit.Database.MakeParameters());
            Assert.AreEqual(string.Format(QuasarSearchResources.Modifications_StaticMaxCount, ModificationSpecificity.OnResidue('C')),
                error.Message);
        }

        private static void RejectedEnzymeValues()
        {
            AssertInvalidValue(@"database.enzyme.missed_cleavages", @"256");
            AssertInvalidValue(@"database.enzyme.min_len", @"-1");
            AssertInvalidValue(@"database.enzyme.max_len", @"""x""");
            AssertInvalidValue(@"database.enzyme.cleave_at", @"5");
            AssertInvalidValue(@"database.enzyme.restrict", @"5");
            AssertInvalidValue(@"database.enzyme.c_terminal", @"""x""");
            AssertInvalidValue(@"database.enzyme.semi_enzymatic", @"1");
        }

        /// <summary>What Rust Sage accepts: null for a default, unknown keys, pct and z_radical, a null limit.</summary>
        private static void AcceptedAsSageAccepts()
        {
            Assert.IsFalse(SearchSettings.Parse(With(@"wide_window", @"null")).WideWindow);
            Assert.AreEqual(1, SearchSettings.Parse(With(@"no_such_key", @"5")).ReportPsms);
            Assert.AreEqual(Tolerance.Pct(-1.0f, 1.0f), SearchSettings.Parse(With(@"fragment_tol", @"{""pct"": [-1, 1]}")).FragmentTol);
            CollectionAssert.AreEqual(new[] { Kind.b, Kind.z_radical },
                SearchSettings.Parse(With(@"database.ion_kinds", @"[""b"", ""z_radical""]")).Database.IonKinds);
            var entry = SearchSettings.Parse(VariableMod(@"{""mass"": 15.9949, ""max_count"": null}"))
                .Database.VariableMods[ModificationSpecificity.OnResidue('M')].Single();
            Assert.AreEqual(ModEntry.Detailed(15.9949f), entry);
            var database = SearchSettings.Parse(With(@"database.no_such_key", @"5")).Database;
            Assert.AreEqual(1, database.Enzyme.MissedCleavages);
            Assert.AreEqual(1, SearchSettings.Parse(With(@"database.enzyme.no_such_key", @"5")).Database.Enzyme.MissedCleavages);
            Assert.IsNull(SearchSettings.Parse(With(@"database.enzyme.missed_cleavages", @"null")).Database.Enzyme.MissedCleavages);
            Assert.IsNull(SearchSettings.Parse(With(@"database.peptide_max_mass", @"null")).Database.PeptideMaxMass);
        }

        /// <summary>
        /// <paramref name="value"/> at <paramref name="path"/> is rejected with Config_InvalidValue
        /// for <paramref name="key"/> (the path's last key by default) and the JSON text of
        /// <paramref name="rawText"/> (the whole value by default).
        /// </summary>
        private static void AssertInvalidValue(string path, string value, string key = null, string rawText = null)
        {
            AssertRejected(With(path, value), InvalidValue(key ?? path.Split('.').Last(), rawText ?? Compact(value)));
        }

        private static void AssertRejected(string config, string expectedMessage)
        {
            var error = Assert.ThrowsException<SageConfigException>(() => SearchSettings.Parse(config), config);
            Assert.AreEqual(expectedMessage, error.Message, config);
        }

        private static string InvalidValue(string key, string rawText)
        {
            return string.Format(QuasarSearchResources.Config_InvalidValue, key, rawText);
        }

        /// <summary>The base configuration with <paramref name="value"/> (JSON) at a dotted path.</summary>
        private static string With(string path, string value)
        {
            var config = JsonNode.Parse(BASE_CONFIG);
            Assert.IsNotNull(config);
            var keys = path.Split('.');
            var target = config;
            foreach (var key in keys.Take(keys.Length - 1))
            {
                target = target[key];
                Assert.IsNotNull(target, path);
            }

            target[keys.Last()] = JsonNode.Parse(value);
            return config.ToJsonString();
        }

        private static string Without(string key)
        {
            var config = JsonNode.Parse(BASE_CONFIG);
            Assert.IsNotNull(config);
            config.AsObject().Remove(key);
            return config.ToJsonString();
        }

        private static string VariableMod(string entry)
        {
            return With(@"database.variable_mods", @"{""M"": [" + entry + @"]}");
        }

        /// <summary>A JSON value as it reads back from the configuration text <see cref="With"/> writes.</summary>
        private static string Compact(string value)
        {
            var node = JsonNode.Parse(value);
            return node == null ? @"null" : node.ToJsonString();
        }

        private static DatabaseBuilder Builder(string json)
        {
            return SageJson.ReadDatabaseBuilder(QuasarSearchTestData.Json(json));
        }

        private static ProcessedSpectrum Spectrum(int level, int peaks)
        {
            return new ProcessedSpectrum { Level = level, Masses = new float[peaks] };
        }

        private static void AssertTolerance(JsonElement expected, Tolerance actual, string where)
        {
            var unit = expected.EnumerateObject().Single();
            Assert.AreEqual(unit.Name, actual.Unit.ToString(), where);
            var bounds = unit.Value.EnumerateArray().Select(v => (float)v.GetDouble()).ToArray();
            CollectionAssert.AreEqual(bounds, new[] { actual.Lo, actual.Hi }, where);
        }

        private static void AssertPair(JsonElement expected, int low, int high, string where)
        {
            CollectionAssert.AreEqual(expected.EnumerateArray().Select(v => v.GetInt32()).ToArray(), new[] { low, high }, where);
        }

        /// <summary>
        /// Two JSON values are the same: objects with the same keys (in any order), arrays element by
        /// element, strings and literals exactly, and numbers as the same f32 (Sage writes f32 values
        /// in their shortest f32 form, System.Text.Json may write more digits of the same value).
        /// </summary>
        private static void AssertJsonEquivalent(JsonElement expected, JsonElement actual, string path)
        {
            Assert.AreEqual(expected.ValueKind, actual.ValueKind, path);
            switch (expected.ValueKind)
            {
                case JsonValueKind.Object:
                {
                    var names = expected.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
                    CollectionAssert.AreEqual(names,
                        actual.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray(), path);
                    foreach (var name in names)
                        AssertJsonEquivalent(expected.GetProperty(name), actual.GetProperty(name), path + @"." + name);
                    break;
                }
                case JsonValueKind.Array:
                {
                    Assert.AreEqual(expected.GetArrayLength(), actual.GetArrayLength(), path);
                    var actualItems = actual.EnumerateArray().ToArray();
                    int i = 0;
                    foreach (var item in expected.EnumerateArray())
                    {
                        AssertJsonEquivalent(item, actualItems[i], path + @"[" + i + @"]");
                        i++;
                    }

                    break;
                }
                case JsonValueKind.String:
                    Assert.AreEqual(expected.GetString(), actual.GetString(), path);
                    break;
                case JsonValueKind.Number:
                    Assert.AreEqual((float)expected.GetDouble(), (float)actual.GetDouble(), path);
                    break;
            }
        }
    }
}
