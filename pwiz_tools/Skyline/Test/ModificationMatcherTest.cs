/*
 * Original author: Alana Killeen <killea .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2010 University of Washington - Seattle, WA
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
using pwiz.Common.Collections;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.Extensions;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Util;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTest
{
    /// <summary>
    /// Summary description for ModificationMatcherTest
    /// </summary>
    [TestClass]
    public class ModificationMatcherTest : AbstractUnitTest
    {
        [TestMethod]
        public void TestModificationMatcher()
        {
            InitSeqs();

            var carbC = StaticModList.GetDefaultsOn()[0];

            // Test exception thrown if unable to match - mass.
            UpdateMatcherFail(STR_FAIL_MASS);
            UpdateMatcherFail(STR_FAIL_NOT_A_NUMBER);
            // Test exception thrown if unable to match - name.
            UpdateMatcherFail(STR_FAIL_NAME);
            // Can't match empty modifications.
            UpdateMatcherFail(STR_FAIL_EMPTY_MOD); 
            UpdateMatcherFail(STR_FAIL_EMPTY_MOD2);
            // Can't match double modifications.
            UpdateMatcherFail(STR_FAIL_DOUBLE_MOD);
            // Test exception thrown if unimod not specified correctly
            UpdateMatcherFail(STR_FAIL_UNIMOD);
            UpdateMatcherFail(STR_UNKNOWN_UNIMOD);
            // Can't phosphorylate tryptophan
            UpdateMatcherFail(STR_FAIL_WRONG_AA_UNIMOD);
            // Can't put C-terminal modification in middle of peptide
            UpdateMatcherFail(STR_FAIL_UNIMOD_TERMINUS);

            // Test mods in UniMod match correctly. 
            UpdateMatcher(StaticModList.GetDefaultsOn(), HeavyModList.GetDefaultsOn(), null, null);
            // A sequence with no modifications should not be explicitly modified.
            Assert.IsFalse(MATCHER.GetModifiedNode(STR_NO_MODS).HasExplicitMods);
            var nodeCysOxi = MATCHER.GetModifiedNode(STR_CYS_AND_OXI);
            Assert.IsTrue(nodeCysOxi.HasExplicitMods);
            Assert.IsFalse(nodeCysOxi.ExplicitMods.HasHeavyModifications);
            // Modifications should match by name.
            var pepModNode = MATCHER.GetModifiedNode(STR_MOD_BY_NAME);
            Assert.IsTrue(pepModNode.ExplicitMods.StaticModifications.Contains(mod => 
                mod.Modification.EquivalentAll(UniMod.GetModification("Phospho (ST)", true).ChangeExplicit(true))));
            // Test can find terminal modification
            Assert.IsTrue(MATCHER.GetModifiedNode(STR_TERM_ONLY).ExplicitMods.HeavyModifications.Contains(mod => 
                mod.Modification.EquivalentAll(UniMod.GetModification("Label:13C(6) (C-term R)", false))));
            // Test can find matches on terminus that are not terminal
            Assert.IsTrue(MATCHER.GetModifiedNode(STR_MOD_BY_NAME).ExplicitMods.StaticModifications.Contains(mod =>
                mod.Modification.Terminus == null));
            // Test matching negative masses
            var pepAmmoniaModNode = MATCHER.GetModifiedNode(STR_AMMONIA_LOSS);
            Assert.IsTrue(pepAmmoniaModNode.ExplicitMods.StaticModifications.Contains(mod =>
                mod.Modification.EquivalentAll(UniMod.GetModification("Ammonia-loss (N-term C)", true).ChangeExplicit(true))));

            // General and specific
            // If all AAs modified, try for most general modification.
            Assert.IsTrue(MATCHER.GetModifiedNode(STR_HEAVY_15)
                .ExplicitMods.HeavyModifications.Contains(mod => mod.Modification.Equivalent(LABEL15_N)));
            
            // Updating the settings.
            // Peptide settings should change to include new mods.
            var docNew = new SrmDocument(SrmSettingsList.GetDefault());
            docNew = docNew.AddPeptideGroups(new[] { new PeptideGroupDocNode(new PeptideGroup(), "PepGroup1", "",
                new[] {MATCHER.GetModifiedNode(STR_MOD_BY_NAME)})}, true, null, out _, out _);
            var pepSetNew = MATCHER.GetDocModifications(docNew);
            Assert.IsTrue(pepSetNew.StaticModifications.Contains(UniMod.GetModification("Phospho (ST)", true).ChangeExplicit(true)));
            // Update the document to the new settings.
            var pepSetNew1 = pepSetNew;
            var settingsNew2 = docNew.Settings.ChangePeptideModifications(mods => pepSetNew1);
            var lightGlobalMods = new MappedList<string, StaticMod>();
            lightGlobalMods.AddRange(settingsNew2.PeptideSettings.Modifications.StaticModifications);
            var heavyGlobalMods = new MappedList<string, StaticMod>();
            heavyGlobalMods.AddRange(settingsNew2.PeptideSettings.Modifications.AllHeavyModifications);
            // Match again. Test FoundMatches string should now be empty.
            MATCHER.CreateMatches(docNew.Settings.ChangePeptideModifications(mods => pepSetNew1), 
                new List<string> { STR_MOD_BY_NAME }, lightGlobalMods, heavyGlobalMods);
            Assert.IsTrue(string.IsNullOrEmpty(MATCHER.FoundMatches));
            
            // Adding 15N to the settings.
            UpdateMatcher(new[] { carbC }, new[] { LABEL15_N }, null, null);
            // Test sequences with only explicit heavy mods should not have explicit light mods
            Assert.IsNull(MATCHER.GetModifiedNode(STR_HEAVY_ONLY).ExplicitMods.StaticModifications);

            // Test sequences with only explicit light mods should not have explicit heavy mods
            Assert.IsFalse(MATCHER.GetModifiedNode(STR_LIGHT_ONLY).ExplicitMods.HasHeavyModifications);

            // Test global mods take precendence over UniMod
            UpdateMatcher(new[] { carbC }, null, new[] { OXIDATION_M_GLOBAL }, new[] { LABEL15_N });
            Assert.IsTrue(MATCHER.GetModifiedNode(STR_CYS_AND_OXI).ExplicitMods.StaticModifications
                .Contains(mod => Equals(mod.Modification, OXIDATION_M_GLOBAL)));

            // Test document mods take precendence over UniMod
            UpdateMatcher(new[] { carbC, METHIONINE_OXIDATION }, null, new[] { OXIDATION_M_GLOBAL }, new[] { LABEL15_N });
            Assert.IsFalse(MATCHER.GetModifiedNode(STR_CYS_AND_OXI).HasExplicitMods);

            // Test exception thrown if match doesn't make sense - wrong AA.
            UpdateMatcherFail(STR_FAIL_OX_ON_D);
            // Test exception thrown if match doesn't make sense - wrong terminus.
            _seqs.Add(STR_FAIL_OX_TERM);
            AssertEx.ThrowsException<FormatException>(() => UpdateMatcher(new[] {OXIDATION_M_C_TERM}, null, null, null));
            _seqs.Remove(STR_FAIL_OX_TERM);

            // Heavy 15N - All AAs.
            UpdateMatcher(new[] { carbC, METHIONINE_OXIDATION }, new[] {LABEL15_N}, null, null);
            // Node should be created from document settings if possible.
            Assert.IsNull(MATCHER.GetModifiedNode(STR_HEAVY_15).ExplicitMods);
            // Heavy 15N - specific AA.
            // If only a specific AA is modified, there must be an explicit mod.
            Assert.IsTrue(MATCHER.GetModifiedNode(STR_HEAVY_15_F).HasExplicitMods);

            // Test variable mods match correctly.
            // Put variable mod in global mod and not on doc - make sure don't get variable mod,
            // should get explicit mod in that case.
            var variableMetOx = METHIONINE_OXIDATION.ChangeVariable(true);
            UpdateMatcher(new[] { carbC }, null, new[] { variableMetOx }, null);
            Assert.IsTrue(MATCHER.GetModifiedNode(STR_CYS_AND_OXI).HasExplicitMods);
            Assert.IsFalse(MATCHER.GetModifiedNode(STR_CYS_OXI_PHOS).ExplicitMods.IsVariableStaticMods);
            Assert.IsFalse(MATCHER.GetModifiedNode(STR_CYS_OXI_PHOS_CAP).ExplicitMods.IsVariableStaticMods);
            // Add variable mod to doc
            UpdateMatcher(new[] { carbC, variableMetOx }, null, null, null);
            // Mod can be created by the settings.
            Assert.IsTrue(MATCHER.GetModifiedNode(STR_CYS_AND_OXI).HasExplicitMods);
            Assert.IsTrue(MATCHER.GetModifiedNode(STR_CYS_AND_OXI).ExplicitMods.IsVariableStaticMods);
            // Mod cannot be created by the settings.
            Assert.IsFalse(MATCHER.GetModifiedNode(STR_CYS_OXI_PHOS).ExplicitMods.IsVariableStaticMods);
            Assert.IsFalse(MATCHER.GetModifiedNode(STR_CYS_OXI_PHOS_CAP).ExplicitMods.IsVariableStaticMods);

            // Add Met Ox to global. Test: +16 finds it.
            UpdateMatcher(new[] {carbC}, null, new[] {MET_OX_ROUNDED}, null);
            Assert.IsTrue(MATCHER.GetModifiedNode(STR_CYS_AND_OXI).
                ExplicitMods.StaticModifications.Contains(mod => Equals(mod.Modification, MET_OX_ROUNDED)));
            // Test: +15.99 finds UniMod.
            Assert.IsFalse(MATCHER.GetModifiedNode(STR_HEAVY_15).
                ExplicitMods.StaticModifications.Contains(mod => Equals(mod.Modification, MET_OX_ROUNDED)));
            // Add Methionine Oxidation before Met Ox. Test: +16 finds it.
            UpdateMatcher(new[] { carbC }, null, new[] { METHIONINE_OXIDATION, MET_OX_ROUNDED }, null);
            Assert.IsFalse(MATCHER.GetModifiedNode(STR_CYS_AND_OXI).
                ExplicitMods.StaticModifications.Contains(mod => Equals(mod.Modification, MET_OX_ROUNDED)));
            Assert.IsTrue(MATCHER.GetModifiedNode(STR_CYS_AND_OXI).
                ExplicitMods.StaticModifications.Contains(mod => Equals(mod.Modification, METHIONINE_OXIDATION)));
            // Test long masses rounded.
            Assert.IsTrue(MATCHER.GetModifiedNode(STR_METOX_LONG_MASS).ExplicitMods.StaticModifications.Contains(mod =>
                Equals(mod.Modification, METHIONINE_OXIDATION)));
            // Test UniMod label types
            var node = MATCHER.GetModifiedNode(STR_UNIMOD_LABEL);
            Assert.IsNotNull(node);
            Assert.IsNull(node.ExplicitMods.StaticModifications);
            Assert.IsTrue(node.ExplicitMods.HeavyModifications.Contains(mod =>
                Equals(mod.Modification, N_TERM_LABEL)));
            UpdateMatcherWithNoSequences(new[] { carbC }, new[] { N_TERM_LABEL }, new[] { METHIONINE_OXIDATION, MET_OX_ROUNDED }, null);
            var nodeNew = MATCHER.GetModifiedNode(STR_UNIMOD_LABEL);
            Assert.IsNotNull(nodeNew);
            Assert.IsTrue(nodeNew.TransitionGroups.Any(group => Equals(group.TransitionGroup.LabelType, IsotopeLabelType.heavy)));
            UpdateMatcher(new[] { carbC }, null, new[] { METHIONINE_OXIDATION, MET_OX_ROUNDED }, null);
            
            // Test case where there are lots of unimod labels
            var nodeUniAll = MATCHER.GetModifiedNode(STR_UNIMOD_ALL);
            Assert.AreEqual(nodeUniAll.ExplicitMods.HeavyModifications.Count, 10);
            Assert.IsNull(nodeUniAll.ExplicitMods.StaticModifications);
            foreach (var mod in nodeUniAll.ExplicitMods.HeavyModifications)
            {
                Assert.AreEqual(mod.Modification.ShortName, "+01");
                Assert.AreEqual(mod.Modification.UnimodId, 994);
            }

            // Test unimod terminal label
            var nodeUniTerm = MATCHER.GetModifiedNode(STR_UNIMOD_TERMINUS);
            Assert.AreEqual(nodeUniTerm.ExplicitMods.HeavyModifications.Count, 1);
            Assert.IsNull(nodeUniTerm.ExplicitMods.StaticModifications);
            var heavyMod = nodeUniTerm.ExplicitMods.HeavyModifications[0];
            Assert.IsNull(heavyMod.Modification.Terminus);
            Assert.AreEqual(heavyMod.Modification.AAs, "R");
            Assert.AreEqual(heavyMod.Modification.UnimodId, 298);

            // Basic multi-label test
            var heavyLabelType2 = new IsotopeLabelType("Heavy2", 1);
            var typedMod = new TypedModifications(heavyLabelType2, new List<StaticMod> { LABEL15_N });
            var peptideMods = new PeptideModifications(new List<StaticMod>(), new List<TypedModifications> { typedMod });
            var settingsMultiLabel = SrmSettingsList.GetDefault().ChangePeptideModifications(mods => peptideMods);
            var defSetSetLight = new MappedList<string, StaticMod>();
            defSetSetLight.AddRange(StaticModList.GetDefaultsOn());
            var defSetHeavy = new MappedList<string, StaticMod>();
            defSetHeavy.AddRange(HeavyModList.GetDefaultsOn());
            defSetHeavy.Add( LABEL15_N );
            MATCHER.CreateMatches(settingsMultiLabel, new List<string> { STR_HEAVY_15_F }, defSetSetLight, defSetHeavy);
            Assert.IsTrue(MATCHER.GetModifiedNode(STR_HEAVY_15_F).ExplicitMods.GetHeavyModifications().Contains(mod => Equals(mod.LabelType, heavyLabelType2)));
            // Peptide settings should not change.
            var docNew0 = new SrmDocument(settingsMultiLabel).AddPeptideGroups(new[] { new PeptideGroupDocNode(new PeptideGroup(), 
                "PepGroup1", "", new[] {MATCHER.GetModifiedNode(STR_HEAVY_15_F)})}, true, null, out _, out _);
            var settingsNew = MATCHER.GetDocModifications(docNew0);
            Assert.AreEqual(settingsMultiLabel.PeptideSettings.Modifications.ChangeHasHeavyModifications(false), 
                settingsNew.ChangeHasHeavyModifications(false));

            // Finding specific modifications.
            // If only specific AA modified, try for most specific modification.
            UpdateMatcher(null, null, null, null, new[] { STR_HEAVY_15_F});
            Assert.IsTrue(MATCHER.GetModifiedNode(STR_HEAVY_15_F)
                .ExplicitMods.HeavyModifications.Contains(mod =>
                    mod.Modification.AminoAcids.Contains(c => c == 'F')));
            // If only some AAs modified, try for most specific modifications.
            UpdateMatcher(null, null, null, null, new[] { STR_HEAVY_15_NOT_ALL });
            Assert.IsTrue(MATCHER.GetModifiedNode(STR_HEAVY_15_NOT_ALL)
                .ExplicitMods.HeavyModifications.Contains(mod =>
                mod.Modification.AminoAcids.Contains(c => c == 'I')));


            TestFilesDir = new TestFilesDir(TestContext, ZIP_FILE);
            using (var modMatchDocContainer = InitMatchDocContainer(TestFilesDir))
            {
                var libkeyModMatcher = new LibKeyModificationMatcher();
                var anlLibSpec = new BiblioSpecLiteSpec("ANL_Combo", TestFilesDir.GetTestPath("ANL_Combined.blib"));
                var yeastLibSpec = new BiblioSpecLiteSpec("Yeast", TestFilesDir.GetTestPath("Yeast_atlas_small.blib"));
                modMatchDocContainer.ChangeLibSpecs(new[] { anlLibSpec, yeastLibSpec });
                var docLibraries = modMatchDocContainer.Document.Settings.PeptideSettings.Libraries.Libraries;
                int anlLibIndex = docLibraries.IndexOf(library => Equals(library.Name, anlLibSpec.Name));
                int yeastLibIndex = docLibraries.IndexOf(library => Equals(library.Name, yeastLibSpec.Name));

                libkeyModMatcher.CreateMatches(modMatchDocContainer.Document.Settings,
                    docLibraries[anlLibIndex].Keys, defSetSetLight, defSetHeavy, anlLibSpec.Name);

                // Test can match 15N
                Assert.IsTrue(libkeyModMatcher.Matches.Values.Contains(match =>
                    match.HeavyMod != null && match.HeavyMod.Equivalent(LABEL15_N)));

                var uniModMetOx = UniMod.GetModification("Oxidation (M)", true);

                // Test can match Met Ox
                Assert.IsTrue(libkeyModMatcher.Matches.Values.Contains(match =>
                    match.StructuralMod != null && match.StructuralMod.Equivalent(uniModMetOx)));

                // Test can match 15N and Met ox!
                Assert.IsTrue(libkeyModMatcher.Matches.Contains(match => match.Key.Mass == 17
                    && match.Value.StructuralMod != null && match.Value.StructuralMod.Equivalent(uniModMetOx)
                    && match.Value.HeavyMod != null && match.Value.HeavyMod.Equivalent(LABEL15_N)));

                // Test can match Cysteine (Implicit) and Met Ox (variable)
                libkeyModMatcher.CreateMatches(modMatchDocContainer.Document.Settings,
                    docLibraries[yeastLibIndex].Keys, defSetSetLight, defSetHeavy, yeastLibSpec.Name);
                Assert.IsTrue(libkeyModMatcher.MatcherPepMods.StaticModifications.Contains(mod =>
                    mod.ParsedMolecule.Equals(UniMod.GetModification(StaticModList.DEFAULT_NAME, true).ParsedMolecule) && !mod.IsVariable));
                Assert.IsTrue(libkeyModMatcher.MatcherPepMods.StaticModifications.Contains(mod =>
                    mod.ParsedMolecule.ToString().Equals("O") && mod.IsVariable));
            }
        }

        /// <summary>
        /// A library that records the UniMod id of each modification settles a mass two
        /// modifications share: 8.014199 on K is Label:13C(6)15N(2) and mTRAQ:13C(6)15N(2) alike,
        /// and the mass alone picks mTRAQ, the one UniMod does not hide. Where an id reaches more
        /// than one site - 4 is Carbamidomethyl (C) and Carbamidomethyl (N-term), 1 is
        /// Acetyl (N-term) and Acetyl (T) - the site is chosen as matching a mass chooses it, so
        /// recording ids names the site the mass already named.
        /// </summary>
        [TestMethod]
        public void TestLibraryUnimodIdsNameTheModification()
        {
            var settings = SrmSettingsList.GetDefault();
            var defSetStatic = new MappedList<string, StaticMod>();
            defSetStatic.AddRange(StaticModList.GetDefaultsOn());
            var defSetHeavy = new MappedList<string, StaticMod>();
            defSetHeavy.AddRange(HeavyModList.GetDefaultsOn());

            var noIds = new int[0];
            var cases = new[]
            {
                // The id is what separates a SILAC label from mTRAQ of the same mass
                new { Seq = "LIQEAPK[+8.014199]", Ids = new[] { 259 }, Expected = "Label:13C(6)15N(2) (K)" },
                new { Seq = "AAALAHLDR[+10.008269]", Ids = new[] { 267 }, Expected = "Label:13C(6)15N(4) (R)" },
                // Without ids the mass alone still picks mTRAQ, as it did before libraries
                // named anything. The feature adds a name, it does not change matching by mass.
                new { Seq = "LIQEAPK[+8.014199]", Ids = noIds, Expected = "mTRAQ:13C(6)15N(2) (K)" },
                // An id reaching both a residue and a terminal site names the residue, which is
                // the site mass matching names, both being sites UniMod shows
                new { Seq = "C[+57.021464]PEPTIDEK", Ids = new[] { 4 }, Expected = "Carbamidomethyl (C)" },
                new { Seq = "C[+57.021464]PEPTIDEK", Ids = noIds, Expected = "Carbamidomethyl (C)" },
                // Where UniMod hides the residue site and shows the terminal one, the terminal
                // one wins, again as it does by mass
                new { Seq = "T[+42.010565]PEPTIDEK", Ids = new[] { 1 }, Expected = "Acetyl (N-term)" },
                new { Seq = "T[+42.010565]PEPTIDEK", Ids = noIds, Expected = "Acetyl (N-term)" },
            };

            foreach (var testCase in cases)
            {
                var matcher = MatcherFor(settings, defSetStatic, defSetHeavy, testCase.Seq, testCase.Ids);
                var matched = MatchedNames(matcher);
                var describe = string.Format("{0} with {1}", testCase.Seq,
                    testCase.Ids.Length == 0 ? "no ids" : "id " + string.Join(", ", testCase.Ids));
                Assert.AreEqual(1, matched.Length,
                    string.Format("{0} matched {1}", describe, string.Join(", ", matched)));
                Assert.AreEqual(testCase.Expected, matched[0], describe);
            }

            // A label the user defined under their own name is reused, not added a second time
            // under UniMod's: matching by mass always preferred a definition already in hand, and
            // naming the modification by its id must not lose that.
            var lys8 = new StaticMod("Lys8", "K", null, LabelAtoms.C13 | LabelAtoms.N15);
            var defSetOwnName = new MappedList<string, StaticMod>();
            defSetOwnName.AddRange(HeavyModList.GetDefaultsOn());
            defSetOwnName.Add(lys8);
            var reuse = MatcherFor(settings, defSetStatic, defSetOwnName,
                "LIQEAPK[+8.014199]", new[] { 259 });
            var reused = MatchedNames(reuse);
            Assert.AreEqual(1, reused.Length, string.Join(", ", reused));
            Assert.AreEqual(lys8.Name, reused[0]);

            // The same, where the document's modification covers more residues than UniMod's, so
            // the residue lists differ and only mass and site can tell they are the one thing:
            // UniMod 21 is Phospho (S, T) and a document routinely defines Phospho (S, T, Y).
            var phosphoSty = new StaticMod("Phospho (STY)", "S, T, Y", null, "HO3P");
            var defSetWider = new MappedList<string, StaticMod>();
            defSetWider.AddRange(StaticModList.GetDefaultsOn());
            defSetWider.Add(phosphoSty);
            var wider = MatcherFor(settings, defSetWider, defSetHeavy,
                "PEPS[+79.96633]TIDEK", new[] { 21 });
            var widerNames = MatchedNames(wider);
            Assert.AreEqual(1, widerNames.Length, string.Join(", ", widerNames));
            Assert.AreEqual(phosphoSty.Name, widerNames[0]);
        }

        /// <summary>
        /// CleanUpMatches folds a terminal match into the identical internal one so one
        /// modification is not proposed twice. Ids make the two sites genuinely different where
        /// UniMod hides one of them - Acetyl (T) against Acetyl (N-term) - and the fold must not
        /// happen then, which is deliberate: before libraries named anything, an N-terminal
        /// acetylation was rewritten as acetyl-threonine whenever some other peptide in the
        /// library happened to carry one. A library that names neither still folds, as it did.
        /// </summary>
        [TestMethod]
        public void TestLibraryUnimodIdsSeparateTerminalFromResidue()
        {
            var settings = SrmSettingsList.GetDefault();
            var defSetStatic = new MappedList<string, StaticMod>();
            defSetStatic.AddRange(StaticModList.GetDefaultsOn());
            var defSetHeavy = new MappedList<string, StaticMod>();
            defSetHeavy.AddRange(HeavyModList.GetDefaultsOn());

            // One acetyl on an N-terminal T, one on a T inside another peptide
            var keys = new[]
            {
                new LibKey("T[+42.010565]PEPTIDEK", 2),
                new LibKey("PEPT[+42.010565]IDEK", 2),
            };

            var withIds = new LibKeyModificationMatcher { LibraryUnimodIds = new[] { 1 } };
            withIds.CreateMatches(settings, keys, defSetStatic, defSetHeavy, "TestLib");
            var named = MatchedNames(withIds);
            Array.Sort(named, StringComparer.Ordinal);
            CollectionAssert.AreEqual(new[] { "Acetyl (N-term)", "Acetyl (T)" }, named,
                string.Join(", ", named));

            // Without ids the two keys differ only by terminus, so the fold still collapses them
            var noIds = new LibKeyModificationMatcher();
            noIds.CreateMatches(settings, keys, defSetStatic, defSetHeavy, "TestLib");
            var folded = MatchedNames(noIds);
            Assert.AreEqual(1, folded.Length, string.Join(", ", folded));
        }

        private static LibKeyModificationMatcher MatcherFor(SrmSettings settings,
            MappedList<string, StaticMod> defSetStatic, MappedList<string, StaticMod> defSetHeavy,
            string modifiedSequence, IList<int> libraryUnimodIds = null)
        {
            var matcher = new LibKeyModificationMatcher { LibraryUnimodIds = libraryUnimodIds };
            matcher.CreateMatches(settings, new[] { new LibKey(modifiedSequence, 2) },
                defSetStatic, defSetHeavy, "TestLib");
            return matcher;
        }

        private static string[] MatchedNames(LibKeyModificationMatcher matcher)
        {
            return matcher.Matches.Values
                .Select(match => (match.StructuralMod ?? match.HeavyMod)?.Name)
                .Where(name => name != null)
                .Distinct()
                .ToArray();
        }

        [TestMethod]
        public void TestNeutralLossModificationMatcher()
        {
            var srmSettings = SrmSettingsList.GetDefault();
            var staticMods =
                srmSettings.PeptideSettings.Modifications.StaticModifications
                    .Append(UniMod.GetModification("Water Loss (D, E, S, T)", true))
                    .Append(UniMod.GetModification("Oxidation (M)", true).ChangeVariable(true))
                    .ToList();
            srmSettings = srmSettings.ChangePeptideSettings(
                srmSettings.PeptideSettings.ChangeModifications(
                    srmSettings.PeptideSettings.Modifications.ChangeStaticModifications(staticMods)));
            var modificationMatcher = new ModificationMatcher();
            var peptideSequences = new List<string>
            {
                "PEPTIDECK", // No explicit mods C should be modified
                "PEPC[+57]IMEK",    // No need for variable mods because M unmodified
                "C[+57]EDM[+16]K",  // No explicit losses M variably modified
                "C[+57]EDS[+80]K",   // Explicit phospho modification on S and losses
                "CEDM[+16]K",  // Explicitly modified due to no mod on C
            };
            modificationMatcher.CreateMatches(srmSettings, peptideSequences, Settings.Default.StaticModList, Settings.Default.HeavyModList);
            for (int i = 0; i < peptideSequences.Count; i++)
            {
                string sequence = peptideSequences[i];
                var peptideDocNode = modificationMatcher.GetModifiedNode(sequence);
                Assert.IsNotNull(peptideDocNode, sequence);
                if (i < 2)
                    Assert.IsFalse(peptideDocNode.HasExplicitMods, sequence);
                else
                {
                    if (i < 3)
                    {
                        Assert.IsTrue(peptideDocNode.HasVariableMods, sequence);
                        // Static mods aren't included in the variable mods
                        Assert.AreEqual(1, peptideDocNode.ExplicitMods.StaticModifications.Count, sequence);
                    }
                    else
                    {
                        Assert.IsTrue(peptideDocNode.HasExplicitMods && !peptideDocNode.HasVariableMods, sequence);
                        Assert.IsTrue(peptideDocNode.ExplicitMods.HasNeutralLosses);
                        Assert.AreEqual(sequence.Count(c => c == '[' || c == 'E' || c == 'D'),
                            peptideDocNode.ExplicitMods.StaticModifications.Count, sequence);
                    }
                }
            }
        }

        private const string ZIP_FILE = @"Test\ModMatch.zip";

        private static void UpdateMatcherFail(string seq)
        {
            if (seq != null)
                _seqs.Add(seq);
            AssertEx.ThrowsException<FormatException>(() => 
                UpdateMatcher(null, null, null, null));
            _seqs.Remove(seq);
        }

        private static void UpdateMatcherWithNoSequences(
            StaticMod[] docStatMods, StaticMod[] docHeavyMods,
            StaticMod[] globalStatMods, StaticMod[] globalHeavyMods)
        {
            UpdateMatcher(docStatMods, docHeavyMods, globalStatMods, globalHeavyMods, new List<string>());
        }

        private static void UpdateMatcher(
            StaticMod[] docStatMods, StaticMod[] docHeavyMods, 
            StaticMod[] globalStatMods, StaticMod[] globalHeavyMods)
        {
            UpdateMatcher(docStatMods, docHeavyMods, globalStatMods, globalHeavyMods, _seqs);
        }

        private static void UpdateMatcher(
            StaticMod[] docStatMods, StaticMod[] docHeavyMods, 
            StaticMod[] globalStatMods, StaticMod[] globalHeavyMods, IList<string> seqs)
        {
            docStatMods = docStatMods ?? new StaticMod[0];
            docHeavyMods = docHeavyMods ?? new StaticMod[0];
            globalStatMods = globalStatMods ?? new StaticMod[0];
            globalHeavyMods = globalHeavyMods ?? new StaticMod[0];
            MappedList<string, StaticMod> mapGlobalStatMods = new MappedList<string, StaticMod>();
            mapGlobalStatMods.AddRange(docStatMods);
            mapGlobalStatMods.AddRange(globalStatMods);
            MappedList<string, StaticMod> mapGlobalHeavyMods = new MappedList<string, StaticMod>();
            mapGlobalHeavyMods.AddRange(docHeavyMods);
            mapGlobalHeavyMods.AddRange(globalHeavyMods);
            var settings = SrmSettingsList.GetDefault()
                .ChangePeptideModifications(mods =>
                    mods.ChangeStaticModifications(docStatMods));
            settings = settings.ChangePeptideModifications(mods =>
                mods.ChangeModifications(IsotopeLabelType.heavy, docHeavyMods));
            MATCHER.CreateMatches(settings, seqs, mapGlobalStatMods, mapGlobalHeavyMods);
        }

        private static readonly ModificationMatcher MATCHER = new ModificationMatcher();

        private static ResultsTestDocumentContainer InitMatchDocContainer(TestFilesDir testFilesDir)
        {
            string docPath = testFilesDir.GetTestPath("modmatch.sky");
            SrmDocument doc = ResultsUtil.DeserializeDocument(docPath);
            return new ResultsTestDocumentContainer(doc, docPath);
        }

        private const string STR_NO_MODS = "ALSIGFETCR"; 
        private static string STR_HEAVY_15 { get { return "A{+1}E{+1}I{+1}D{+1}M{+1}[+" + 15.995 + "]L{+1}D{+1}I{+1}R{+4}"; } }
        private const string STR_HEAVY_15_F = "VAILIPF{+1}R";
        private static string STR_HEAVY_15_NOT_ALL { get { return "A{+1}E{+1}I{+1}D{+1}M{+1}[+" + 15.995 + "]L{+1}D{+1}I{+1}R"; } }
        private const string STR_MOD_BY_NAME = "S[PHO]LLYFVYVAPGIVNT(UniMod:21)YLFMMQAQGILIR";
        private const string STR_TERM_ONLY = "VAILIPFR{Label:13C(6) (C-term R)}";
        private const string STR_MOD_BY_NAME_TERMINUS = "SLLAALFFFSLSSSLLYFVYVAPGIVNT[Phospho (ST)]";
        private const string STR_HEAVY_ONLY = "ALSI{+1}GFETC[+57]R"; 
        private const string STR_LIGHT_ONLY = "A{+1}E{+1}I{+1}D{+1}M{+1}[+695]L{+1}D{+1}I{+1}R{+4}";
        private const string STR_CYS_AND_OXI = "AFC(unimod:4)AVPWQGTM[+16]TLSK";
        private const string STR_CYS_OXI_PHOS = "AFC[UniMod:4]AVPWQGTM[oXi]T(UniMod:21)LSK";
        private const string STR_CYS_OXI_PHOS_CAP = "AFC(uNiMoD:4)AVPWQGTM[+16]T(UNIMOD:21)LSK";
        private static string STR_METOX_LONG_MASS { get { return "AFCSFQIYAVPWQGTM[+" + 15.99 + "49151234567890]TLSK"; } }
        private const string STR_AMMONIA_LOSS = "C[-17]AVPWQGTMTLSK";
        private const string STR_UNIMOD_LABEL = "APIPTALDTDSSK(UniMod:259)";
        private const string STR_UNIMOD_ALL = "A(UniMod:994)C(UniMod:994)D(UniMod:994)E(UniMod:994)F(UniMod:994)A(UniMod:994)C(UniMod:994)D(UniMod:994)E(UniMod:994)F(UniMod:994)";
        private const string STR_UNIMOD_TERMINUS = "PEMGFDLER(UniMod:298)";

        // Fails
        private const string STR_FAIL_MASS = "VAI{+42}LIPFR";
        private const string STR_FAIL_NAME = "VAILIP[Gibberish]FR";
        private const string STR_FAIL_EMPTY_MOD = "IHGF[]DLAAI[]NLQR";
        private const string STR_FAIL_EMPTY_MOD2 = "IHGF{}DLAAI{}NLQR";
        private static string STR_FAIL_NOT_A_NUMBER { get { return "IHGF[+" + 5.1 + "" + 1.5 + "]DLAAINLQR"; } }
        private const string STR_FAIL_DOUBLE_MOD = "V{+1}{+5}A{+1}I{+1}L{+1}I{+1}P{+1}F{+1}R{+4}{+1}";
        private const string STR_FAIL_OX_ON_D = "PEMGFD[Oxidation (M)]LER";
        private const string STR_FAIL_OX_TERM = "PEM[Oxidation (M) C-term]GFDLER";
        private const string STR_FAIL_UNIMOD = "AFC[+57]AVPWQGTM[OXI]T(UnimodBad:21)LSK";
        private const string STR_UNKNOWN_UNIMOD = "AFC[+57]AVPWQGTM[+16]T(Unimod:123456)LSK";
        private const string STR_FAIL_WRONG_AA_UNIMOD = "AFC[+57]AVPW(Unimod:21)QGTM[+16]TLSK";
        private const string STR_FAIL_UNIMOD_TERMINUS = "PEM(UniMod:298)GFDLER";

        private static readonly StaticMod METHIONINE_OXIDATION = new StaticMod("Methionine Oxidation", "M", null, "O");
        private static readonly StaticMod OXIDATION_M_GLOBAL = new StaticMod("Oxidation (M)", "M", null, "O");
        private static readonly StaticMod OXIDATION_M_C_TERM = new StaticMod("Oxidation (M) C-term", "M", ModTerminus.C, "O");
        private static readonly StaticMod LABEL15_N = new StaticMod("Label:15N", null, null, LabelAtoms.N15);
        private static readonly StaticMod MET_OX_ROUNDED = new StaticMod("Met Ox Rounded", "M", null, null, LabelAtoms.None, 16.0, 16.0);
        private static readonly StaticMod N_TERM_LABEL = new StaticMod("Label:13C(6)15N(2) (K)", "K", null, false, null, LabelAtoms.C13|LabelAtoms.N15, 
                                                                        RelativeRT.Matching, null,null, null, 259, "+08");

        private static List<string> _seqs;
        private static void InitSeqs()
        {
            _seqs = new List<string>
                {
                    STR_NO_MODS, STR_MOD_BY_NAME, STR_CYS_AND_OXI, STR_HEAVY_15, STR_HEAVY_15_F, STR_HEAVY_15_NOT_ALL,
                    STR_CYS_OXI_PHOS,
                    STR_MOD_BY_NAME_TERMINUS,
                    STR_LIGHT_ONLY, 
                    STR_HEAVY_ONLY, STR_TERM_ONLY, STR_METOX_LONG_MASS,
                    STR_AMMONIA_LOSS, STR_CYS_OXI_PHOS_CAP, STR_UNIMOD_LABEL, STR_UNIMOD_ALL, STR_UNIMOD_TERMINUS
                };
        }   
    }
}
