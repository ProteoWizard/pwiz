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
using System.Collections.Generic;
using System.Linq;
using pwiz.Common.Collections;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.Extensions;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model.Lib
{
    /// <summary>
    /// The modifications found in a spectral library which neither the document nor the user's settings have, for the
    /// Add Modifications form: some are added to the document, some are used only to interpret the library, and the rest
    /// are left uninterpreted.
    /// </summary>
    public class LibraryModificationMatches
    {
        private readonly LibKey[] _libKeys;
        private readonly string _libraryName;
        private readonly HashSet<StaticMod> _userDefinedTypedMods = new HashSet<StaticMod>();
        private readonly IsotopeLabelType _defaultHeavyLabelType;
        private readonly List<StaticMod> _newStaticMods = new List<StaticMod>();
        private readonly List<StaticMod> _newHeavyMods = new List<StaticMod>();
        private SrmSettings _settings;

        public LibraryModificationMatches(SrmSettings settings, Library library)
        {
            Matcher = new LibKeyModificationMatcher();
            _libKeys = library.Keys.ToArray();
            _libraryName = library.Name;
            _settings = settings;

            var mods = settings.PeptideSettings.Modifications;
            foreach (var type in mods.GetModificationTypes())
            {
                // Set the default heavy type to the first heavy type encountered
                if (!ReferenceEquals(type, IsotopeLabelType.light) && _defaultHeavyLabelType == null)
                    _defaultHeavyLabelType = type;

                _userDefinedTypedMods.UnionWith(mods.GetModificationsByName(type.Name).Modifications.Where(m => !m.IsUserSet));
            }
            _userDefinedTypedMods.UnionWith(mods.StaticModifications);
            _userDefinedTypedMods.UnionWith(mods.GetModifications(_defaultHeavyLabelType));
            _userDefinedTypedMods.UnionWith(Settings.Default.StaticModList);
            _userDefinedTypedMods.UnionWith(Settings.Default.HeavyModList);

            UpdateMatches();
        }

        public LibKeyModificationMatcher Matcher { get; }

        /// <summary>The modifications of the library to choose from.</summary>
        public ImmutableList<StaticMod> MatchedMods { get; private set; }

        /// <summary>The modified amino acids of the library which match no known modification.</summary>
        public ImmutableList<string> UnmatchedSequences { get; private set; }

        /// <summary>The structural modifications to add to the document.</summary>
        public IList<StaticMod> NewStaticMods { get { return _newStaticMods.AsReadOnly(); } }

        /// <summary>The isotope modifications to add to the document.</summary>
        public IList<StaticMod> NewHeavyMods { get { return _newHeavyMods.AsReadOnly(); } }

        /// <summary>A modification as the form lists it: its name, and the amino acids and mass it stands for.</summary>
        public static string GetDisplayText(StaticMod mod)
        {
            var aa = mod.AAs != null ? mod.AAs.FirstOrDefault() : '\0';
            var mass = Math.Round(AbstractModificationMatcher.GetDefaultModMass(aa, mod), MassModification.MAX_PRECISION_TO_MATCH);
            var definition = string.Format(@"{0}[{1}]", mod.AAs, mass);
            return string.Format(Resources.AbstractModificationMatcherFoundMatches__0__equals__1__, mod.Name, definition);
        }

        /// <summary>Adds some of the <see cref="MatchedMods"/> to the document.</summary>
        public void AddMatchedMods(IEnumerable<StaticMod> mods)
        {
            var modsByStructural = mods.ToLookup(IsStructural);
            var structuralMods = modsByStructural[true].ToArray();
            var heavyMods = modsByStructural[false].ToArray();
            AddStaticModsToSettings(structuralMods);
            AddHeavyModsToSettings(heavyMods);
            UpdateMatches();
        }

        /// <summary>Adds a structural modification the user has defined to the document.</summary>
        public void AddStaticMod(StaticMod mod)
        {
            AddStaticModsToSettings(new[] { mod });
            UpdateMatches();
        }

        /// <summary>Adds an isotope modification the user has defined to the document.</summary>
        public void AddHeavyMod(StaticMod mod)
        {
            AddHeavyModsToSettings(new[] { mod });
            UpdateMatches();
        }

        /// <summary>
        /// Leaves the <see cref="Matcher"/> interpreting the library with only these of the <see cref="MatchedMods"/>,
        /// beside the modifications the document and the user's settings have.
        /// </summary>
        public void UseMatchedMods(ICollection<StaticMod> modsToUse)
        {
            var modsByStructural = MatchedMods.Where(mod => !modsToUse.Contains(mod)).ToLookup(IsStructural);
            var removeStructuralMods = modsByStructural[true].ToArray();
            var removeHeavyMods = modsByStructural[false].ToArray();
            foreach (var remMod in removeStructuralMods.Concat(removeHeavyMods))
            {
                foreach (var match in Matcher.Matches.ToArray())
                {
                    if ((match.Value.StructuralMod != null && match.Value.StructuralMod.Equivalent(remMod)) ||
                        (match.Value.HeavyMod != null && match.Value.HeavyMod.Equivalent(remMod)))
                    {
                        Matcher.Matches.Remove(match.Key);
                    }
                }
            }

            Matcher.MatcherPepMods = Matcher.MatcherPepMods
                .ChangeStaticModifications(Matcher.MatcherPepMods.StaticModifications.Where(mod => !removeStructuralMods.Contains(mod)).ToList())
                .RemoveHeavyModifications(removeHeavyMods);
        }

        /// <summary>True when there are modifications to add to the document.</summary>
        public bool HasNewMods { get { return _newStaticMods.Count > 0 || _newHeavyMods.Count > 0; } }

        /// <summary>The document with the new modifications added.</summary>
        public SrmDocument ChangeDocument(SrmDocument document)
        {
            var mods = document.Settings.PeptideSettings.Modifications;
            mods = mods.ChangeStaticModifications(mods.StaticModifications.Concat(_newStaticMods).ToList())
                .AddHeavyModifications(_newHeavyMods);
            return document.ChangeSettings(document.Settings.ChangePeptideSettings(
                document.Settings.PeptideSettings.ChangeModifications(mods)));
        }

        public AuditLogEntry CreateAuditLogEntry(SrmDocumentPair docPair)
        {
            return AuditLogEntry.SettingsLogFunction(docPair)
                .ChangeUndoRedo(new MessageInfo(MessageType.matched_modifications_of_library, docPair.NewDocumentType, _libraryName));
        }

        private bool IsStructural(StaticMod mod)
        {
            return Matcher.MatcherPepMods.StaticModifications.Contains(mod);
        }

        private void AddStaticModsToSettings(IList<StaticMod> mods)
        {
            _userDefinedTypedMods.UnionWith(mods);
            _newStaticMods.AddRange(mods);
            _settings = _settings.ChangePeptideModifications(peptideMods =>
                peptideMods.ChangeStaticModifications(peptideMods.StaticModifications.Concat(mods).ToArray()));
        }

        private void AddHeavyModsToSettings(IList<StaticMod> mods)
        {
            _userDefinedTypedMods.UnionWith(mods);
            _newHeavyMods.AddRange(mods);
            _settings = _settings.ChangePeptideModifications(peptideMods => peptideMods.AddHeavyModifications(mods));
        }

        private void UpdateMatches()
        {
            Matcher.ClearMatches();
            Matcher.CreateMatches(_settings, _libKeys, Settings.Default.StaticModList, Settings.Default.HeavyModList, _libraryName);

            var allMods = Matcher.MatcherPepMods.StaticModifications.Union(Matcher.MatcherPepMods.GetModifications(_defaultHeavyLabelType));
            MatchedMods = ImmutableList.ValueOf(allMods.Where(mod => !_userDefinedTypedMods.Any(mod.Equivalent)));
            UnmatchedSequences = ImmutableList.ValueOf(Matcher.UnmatchedSequences);
        }
    }
}
