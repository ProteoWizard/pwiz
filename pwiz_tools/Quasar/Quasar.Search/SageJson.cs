/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Ported from Sage (https://github.com/lazear/sage): the JSON shapes of crates/sage/src/database.rs
 * (Builder, Parameters), modification.rs (ModEntry), mass.rs (Tolerance) and ion_series.rs (Kind),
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

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace pwiz.Quasar.Search
{
    /// <summary>
    /// Reads and writes Sage's JSON configuration shapes, accepting what Sage's serde
    /// definitions accept: unknown keys are ignored except inside a modification object,
    /// missing and null values take the defaults, and numbers must fit their Rust types.
    /// </summary>
    public static class SageJson
    {
        /// <summary>The "database" object of a Sage configuration.</summary>
        public static DatabaseBuilder ReadDatabaseBuilder(JsonElement element)
        {
            RequireObject(element, @"database");
            var builder = new DatabaseBuilder();
            foreach (var property in element.EnumerateObject())
            {
                var value = property.Value;
                if (value.ValueKind == JsonValueKind.Null)
                    continue;
                switch (property.Name)
                {
                    case @"bucket_size": builder.BucketSize = ReadCount(value, property.Name); break;
                    case @"enzyme": builder.Enzyme = ReadEnzymeBuilder(value); break;
                    case @"peptide_min_mass": builder.PeptideMinMass = ReadFloat(value, property.Name); break;
                    case @"peptide_max_mass": builder.PeptideMaxMass = ReadFloat(value, property.Name); break;
                    case @"ion_kinds": builder.IonKinds = ReadArray(value, property.Name).Select(ReadKind).ToList(); break;
                    case @"index_ion_kinds": builder.IndexIonKinds = ReadArray(value, property.Name).Select(ReadKind).ToList(); break;
                    case @"min_ion_index": builder.MinIonIndex = ReadCount(value, property.Name); break;
                    case @"static_mods": builder.StaticMods = ReadStaticMods(value); break;
                    case @"variable_mods": builder.VariableMods = ReadVariableMods(value); break;
                    case @"max_variable_mods": builder.MaxVariableMods = ReadCount(value, property.Name); break;
                    case @"max_combinations": builder.MaxCombinations = ReadCount(value, property.Name); break;
                    case @"decoy_tag": builder.DecoyTag = ReadString(value, property.Name); break;
                    case @"generate_decoys": builder.GenerateDecoys = ReadBool(value, property.Name); break;
                    case @"fasta": builder.Fasta = ReadString(value, property.Name); break;
                    case @"prefilter_chunk_size": builder.PrefilterChunkSize = ReadCount(value, property.Name); break;
                    case @"prefilter": builder.Prefilter = ReadBool(value, property.Name); break;
                    case @"prefilter_low_memory": builder.PrefilterLowMemory = ReadBool(value, property.Name); break;
                }
            }

            return builder;
        }

        public static EnzymeBuilder ReadEnzymeBuilder(JsonElement element)
        {
            RequireObject(element, @"enzyme");
            var enzyme = new EnzymeBuilder();
            foreach (var property in element.EnumerateObject())
            {
                var value = property.Value;
                if (value.ValueKind == JsonValueKind.Null)
                    continue;
                switch (property.Name)
                {
                    case @"missed_cleavages": enzyme.MissedCleavages = ReadInteger(value, property.Name, 0, byte.MaxValue); break;
                    case @"min_len": enzyme.MinLen = ReadCount(value, property.Name); break;
                    case @"max_len": enzyme.MaxLen = ReadCount(value, property.Name); break;
                    case @"cleave_at": enzyme.CleaveAt = ReadString(value, property.Name); break;
                    case @"restrict": enzyme.Restrict = ReadString(value, property.Name); break;
                    case @"c_terminal": enzyme.CTerminal = ReadBool(value, property.Name); break;
                    case @"semi_enzymatic": enzyme.SemiEnzymatic = ReadBool(value, property.Name); break;
                }
            }

            return enzyme;
        }

        /// <summary>A modification: a bare mass, or an object with "mass" and optional "max_count" and "name".</summary>
        public static ModEntry ReadModEntry(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Number:
                    return ModEntry.FromMass(ReadModMass(element));
                case JsonValueKind.Object:
                {
                    float? mass = null;
                    int? maxCount = null;
                    ModName name = null;
                    foreach (var property in element.EnumerateObject())
                    {
                        var value = property.Value;
                        switch (property.Name)
                        {
                            case @"mass":
                                mass = ReadFloat(value, property.Name);
                                break;
                            case @"max_count":
                                if (value.ValueKind != JsonValueKind.Null)
                                    maxCount = ReadCount(value, property.Name);
                                break;
                            case @"name":
                                if (value.ValueKind != JsonValueKind.Null)
                                    name = ModName.Parse(ReadString(value, property.Name));
                                break;
                            default:
                                throw new SageConfigException(string.Format(QuasarSearchResources.ModEntry_UnknownField, property.Name));
                        }
                    }

                    if (!mass.HasValue)
                        throw new SageConfigException(QuasarSearchResources.ModEntry_MissingMass);
                    return ModEntry.Detailed(mass.Value, maxCount, name);
                }
                default:
                    throw new SageConfigException(string.Format(QuasarSearchResources.ModEntry_InvalidShape, element.GetRawText()));
            }
        }

        public static List<ModEntry> ReadModEntries(JsonElement element)
        {
            return ReadArray(element, @"variable_mods").Select(ReadModEntry).ToList();
        }

        /// <summary>The "static_mods" object: one modification per specificity.</summary>
        public static Dictionary<ModificationSpecificity, ModEntry> ReadStaticMods(JsonElement element)
        {
            RequireObject(element, @"static_mods");
            var mods = new Dictionary<ModificationSpecificity, ModEntry>();
            foreach (var property in element.EnumerateObject())
                mods[ModificationSpecificity.Parse(property.Name)] = ReadModEntry(property.Value);
            return mods;
        }

        /// <summary>The "variable_mods" object: a list of modifications per specificity.</summary>
        public static Dictionary<ModificationSpecificity, List<ModEntry>> ReadVariableMods(JsonElement element)
        {
            RequireObject(element, @"variable_mods");
            var mods = new Dictionary<ModificationSpecificity, List<ModEntry>>();
            foreach (var property in element.EnumerateObject())
                mods[ModificationSpecificity.Parse(property.Name)] = ReadModEntries(property.Value);
            return mods;
        }

        /// <summary>
        /// A tolerance: {"ppm": [lo, hi]}, {"da": [lo, hi]} or {"pct": [lo, hi]}, or (not in Sage, for
        /// fragments) {"mz": [lo, hi]} in Th.
        /// </summary>
        public static Tolerance ReadTolerance(JsonElement element, string key)
        {
            if (element.ValueKind != JsonValueKind.Object || element.EnumerateObject().Count() != 1)
                throw InvalidValue(key, element);
            var property = element.EnumerateObject().First();
            ToleranceUnit unit;
            switch (property.Name)
            {
                case @"ppm": unit = ToleranceUnit.ppm; break;
                case @"pct": unit = ToleranceUnit.pct; break;
                case @"da": unit = ToleranceUnit.da; break;
                case @"mz": unit = ToleranceUnit.mz; break;
                default: throw InvalidValue(key, element);
            }

            var bounds = ReadArray(property.Value, key);
            if (bounds.Count != 2)
                throw InvalidValue(key, element);
            return new Tolerance(unit, ReadFloat(bounds[0], key), ReadFloat(bounds[1], key));
        }

        /// <summary>An ion kind by its Sage name ("b", "y", "z_radical", ...).</summary>
        public static Kind ReadKind(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.String &&
                Enum.TryParse(element.GetString(), false, out Kind kind) &&
                Enum.IsDefined(typeof(Kind), kind) &&
                kind.ToString() == element.GetString())
            {
                return kind;
            }

            throw new SageConfigException(string.Format(QuasarSearchResources.Config_InvalidIonKind, element.GetRawText()));
        }

        /// <summary>A modification as Sage writes it back: a bare number unless it has a limit or a name.</summary>
        public static JsonNode WriteModEntry(ModEntry entry)
        {
            if (!entry.IsDetailed)
                return JsonValue.Create(entry.Mass);
            var obj = new JsonObject { [@"mass"] = entry.Mass };
            if (entry.MaxCount.HasValue)
                obj[@"max_count"] = entry.MaxCount.Value;
            if (entry.Name != null)
                obj[@"name"] = entry.Name.Value;
            return obj;
        }

        /// <summary>
        /// The resolved database settings in Sage's results.json shape, modifications written
        /// back as configured (by specificity, in Sage's order).
        /// </summary>
        public static JsonObject WriteDatabaseParameters(DatabaseParameters parameters)
        {
            var mods = parameters.Modifications;
            var staticMods = new JsonObject();
            foreach (var staticMod in mods.StaticMods.OrderBy(m => m.Specificity))
                staticMods[staticMod.Specificity.ToString()] = WriteModEntry(mods.Entry(staticMod.Id, null));
            var variableMods = new JsonObject();
            foreach (var group in mods.VariableMods.GroupBy(m => m.Specificity).OrderBy(g => g.Key))
            {
                var entries = new JsonArray();
                foreach (var variableMod in group)
                    entries.Add(WriteModEntry(mods.Entry(variableMod.Id, variableMod.MaxCount)));
                variableMods[group.Key.ToString()] = entries;
            }

            var enzyme = parameters.Enzyme;
            var json = new JsonObject
            {
                [@"bucket_size"] = parameters.BucketSize,
                [@"enzyme"] = new JsonObject
                {
                    [@"missed_cleavages"] = enzyme.MissedCleavages,
                    [@"min_len"] = enzyme.MinLen,
                    [@"max_len"] = enzyme.MaxLen,
                    [@"cleave_at"] = enzyme.CleaveAt,
                    [@"restrict"] = enzyme.Restrict,
                    [@"c_terminal"] = enzyme.CTerminal,
                    [@"semi_enzymatic"] = enzyme.SemiEnzymatic
                },
                [@"peptide_min_mass"] = parameters.PeptideMinMass,
                [@"peptide_max_mass"] = parameters.PeptideMaxMass,
                [@"ion_kinds"] = new JsonArray(parameters.IonKinds.Select(k => (JsonNode)k.ToString()).ToArray()),
                [@"min_ion_index"] = parameters.MinIonIndex,
                [@"static_mods"] = staticMods,
                [@"variable_mods"] = variableMods,
                [@"max_variable_mods"] = parameters.MaxVariableMods,
                [@"max_combinations"] = parameters.MaxCombinations,
                [@"decoy_tag"] = parameters.DecoyTag,
                [@"generate_decoys"] = parameters.GenerateDecoys,
                [@"fasta"] = parameters.Fasta,
                [@"prefilter_chunk_size"] = parameters.PrefilterChunkSize,
                [@"prefilter"] = parameters.Prefilter,
                [@"prefilter_low_memory"] = parameters.PrefilterLowMemory
            };
            if (parameters.IndexIonKinds != null && !parameters.IndexIonKinds.SequenceEqual(parameters.IonKinds))
                json[@"index_ion_kinds"] = new JsonArray(parameters.IndexIonKinds.Select(k => (JsonNode)k.ToString()).ToArray());
            return json;
        }

        internal static float ReadFloat(JsonElement element, string key)
        {
            if (element.ValueKind != JsonValueKind.Number)
                throw InvalidValue(key, element);
            return (float)element.GetDouble();
        }

        /// <summary>A non-negative integer (Rust's usize).</summary>
        internal static int ReadCount(JsonElement element, string key)
        {
            return ReadInteger(element, key, 0, int.MaxValue);
        }

        internal static int ReadInteger(JsonElement element, string key, int min, int max)
        {
            if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt64(out long value) || value < min || value > max)
                throw InvalidValue(key, element);
            return (int)value;
        }

        internal static bool ReadBool(JsonElement element, string key)
        {
            if (element.ValueKind != JsonValueKind.True && element.ValueKind != JsonValueKind.False)
                throw InvalidValue(key, element);
            return element.GetBoolean();
        }

        internal static string ReadString(JsonElement element, string key)
        {
            if (element.ValueKind != JsonValueKind.String)
                throw InvalidValue(key, element);
            return element.GetString();
        }

        internal static List<JsonElement> ReadArray(JsonElement element, string key)
        {
            if (element.ValueKind != JsonValueKind.Array)
                throw InvalidValue(key, element);
            return element.EnumerateArray().ToList();
        }

        internal static SageConfigException InvalidValue(string key, JsonElement element)
        {
            return new SageConfigException(string.Format(QuasarSearchResources.Config_InvalidValue, key, element.GetRawText()));
        }

        private static void RequireObject(JsonElement element, string key)
        {
            if (element.ValueKind != JsonValueKind.Object)
                throw InvalidValue(key, element);
        }

        /// <summary>A bare modification mass: finite and within f32 range, as Sage checks.</summary>
        private static float ReadModMass(JsonElement element)
        {
            double value = element.GetDouble();
            if (!double.IsFinite(value) || Math.Abs(value) > float.MaxValue)
                throw new SageConfigException(QuasarSearchResources.ModEntry_MassOutOfRange);
            return (float)value;
        }
    }
}
