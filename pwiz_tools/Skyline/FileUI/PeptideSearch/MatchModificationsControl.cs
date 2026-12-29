/*
 * Original author: Kaipo Tamura <kaipot .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2013 University of Washington - Seattle, WA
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
using System.Windows.Forms;
using pwiz.Common.Collections;
using pwiz.Common.DataBinding;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.DdaSearch;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.Skyline.SettingsUI;

namespace pwiz.Skyline.FileUI.PeptideSearch
{
    public partial class MatchModificationsControl : UserControl
    {
        public enum ModType { structural, heavy };

        public struct ListBoxModification : IEquatable<ListBoxModification>
        {
            public StaticMod Mod { get; private set; }
            public ModType? ModificationType { get; private set; }
            public ListBoxModification(StaticMod mod, ModType? modType) : this()
            {
                Mod = mod;
                ModificationType = modType;
            }

            public override string ToString()
            {
                return AuditLogText.GetText(SkylineDataSchema.GetLocalizedSchemaLocalizer());
            }

            public ILocalizableText AuditLogText
            {
                get { return GetLabel(); }
            }

            private ILocalizableText GetLabel()
            {
                char aa = (Mod.AAs != null) ? Mod.AAs.FirstOrDefault() : '\0';
                double modMass = AbstractModificationMatcher.GetDefaultModMass(aa, Mod);
                var description = ConcatenatedText.Concat(Mod.AAs, @"[", new NumberText(modMass, @"0.#"), @"]");
                if (ModificationType.HasValue)
                {
                    string typeKey;
                    if (ModificationType == ModType.heavy)
                        typeKey = nameof(PeptideSearchResources.ListBoxModification_ToString__isotopic_label_);
                    else if (Mod.IsVariable)
                        typeKey = nameof(PeptideSearchResources.ListBoxModification_ToString__variable_);
                    else
                        typeKey = nameof(PeptideSearchResources.ListBoxModification_ToString__fixed_);
                    description = ConcatenatedText.Concat(description, @" ", AuditLogFormat.Format(PeptideSearchResources.ResourceManager, typeKey));
                }
                return AuditLogFormat.Format(Resources.ResourceManager,
                    nameof(Resources.AbstractModificationMatcherFoundMatches__0__equals__1__), Mod.Name, description);
            }

            public bool Equals(ListBoxModification other)
            {
                return Equals(Mod, other.Mod) && ModificationType == other.ModificationType;
            }

            public override bool Equals(object obj)
            {
                return obj is ListBoxModification other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    return ((Mod != null ? Mod.GetHashCode() : 0) * 397) ^ ModificationType.GetHashCode();
                }
            }
        }

        public MatchModificationsSettings ModificationSettings
        {
            get
            {
                return new MatchModificationsSettings(modificationsListBox.CheckedItems.Cast<ListBoxModification>()
                    .Select(item => item.AuditLogText).ToList());
            }
        }

        public class MatchModificationsSettings
        {
            public static readonly MatchModificationsSettings DEFAULT = new MatchModificationsSettings(new ILocalizableText[0]);

            public MatchModificationsSettings(IList<ILocalizableText> modifications)
            {
                Modifications = modifications;
            }

            [Track]
            public IList<ILocalizableText> Modifications { get; private set; }
        }

        public MatchModificationsControl(IModifyDocumentContainer documentContainer, ImportPeptideSearch importPeptideSearch)
        {
            DocumentContainer = documentContainer;
            ImportPeptideSearch = importPeptideSearch;

            InitializeComponent();
        }

        private IModifyDocumentContainer DocumentContainer { get; set; }
        private SrmDocument Document { get; set; }
        private ImportPeptideSearch ImportPeptideSearch { get; set; }

        public IEnumerable<string> CheckedModifications
        {
            get
            {
                return (from ListBoxModification item in modificationsListBox.CheckedItems select item.ToString());
            }
            set
            {
                for (int i = 0; i < modificationsListBox.Items.Count; ++i)
                {
                    modificationsListBox.SetItemChecked(i, false);
                    if (value.Any(mod => ((ListBoxModification)modificationsListBox.Items[i]).Mod.Name == mod))
                    {
                        modificationsListBox.SetItemChecked(i, true);
                    }
                }
            }
        }

        public IEnumerable<string> CheckedModificationNames =>
            (from ListBoxModification item in modificationsListBox.CheckedItems select item.Mod.Name);

        public IEnumerable<string> MatchedModifications => (from ListBoxModification item in modificationsListBox.Items select item.Mod.Name);

        public IEnumerable<string> UnmatchedModifications => unmatchedListBox.Items.Cast<string>();

        /// <summary>
        /// Fills the lists of modifications for the document. Modifications the user checked before
        /// stay checked, unless a <paramref name="preset"/> is being applied: then the preset's
        /// modifications are checked, or the document's when the preset does not list any.
        /// </summary>
        public bool Initialize(SrmDocument document, SearchSettingsPreset preset = null)
        {
            Document = document;
            var previouslyChecked = modificationsListBox.CheckedItems.Cast<ListBoxModification>().ToHashSet();
            bool hadItems = modificationsListBox.Items.Count > 0;

            if (!ImportPeptideSearch.HasDocLib && !ImportPeptideSearch.IsDDASearch)
                return false;
            if (ImportPeptideSearch.IsDDASearch)
            {
                labelModifications.Text = PeptideSearchResources.MatchModificationsControl_ModificationLabelText_DDA_Search;
                btnAddModification.Text = PeptideSearchResources.MatchModificationsControl_Initialize__Edit_modifications;
                menuItemAddStructuralModification.Text = PeptideSearchResources.MatchModificationsControl_Initialize_Edit__structural_modifications___;
                menuItemAddHeavyModification.Text = PeptideSearchResources.MatchModificationsControl_Initialize_Edit__heavy_modifications___;
            }

            // Add any missing mods from the preset to the global settings lists
            if (preset != null)
            {
                foreach (var mod in preset.StructuralModifications)
                {
                    if (!Settings.Default.StaticModList.ContainsKey(mod.Name))
                        Settings.Default.StaticModList = Settings.Default.StaticModList.ChangeAdd(mod);
                }
                foreach (var mod in preset.HeavyModifications)
                {
                    if (!Settings.Default.HeavyModList.ContainsKey(mod.Name))
                        Settings.Default.HeavyModList = Settings.Default.HeavyModList.ChangeAdd(mod);
                }
            }

            ImportPeptideSearch.InitializeModifications(document);
            FillLists(document);

            // Check mods from the preset after populating the list
            // HasExplicitModifications means the user saved this preset with specific mod choices
            // (even if 0 mods were checked); without it, keep the document's default mod selections
            if (preset != null && preset.HasExplicitModifications)
            {
                var presetModNames = preset.StructuralModifications.Select(m => m.Name)
                    .Concat(preset.HeavyModifications.Select(m => m.Name))
                    .ToHashSet();
                CheckedModifications = presetModNames;
            }
            else if (preset == null && hadItems)
            {
                for (int i = 0; i < modificationsListBox.Items.Count; ++i)
                {
                    modificationsListBox.SetItemChecked(i,
                        previouslyChecked.Contains((ListBoxModification) modificationsListBox.Items[i]));
                }
            }

            return modificationsListBox.Items.Count > 0 || unmatchedListBox.Items.Count > 0;
        }

        public SrmSettings AddCheckedModifications(SrmDocument document)
        {
            var firstHeavyModificationType = document.Settings.PeptideSettings.Modifications
                .GetHeavyModificationTypes().FirstOrDefault();
            // in the non-DDA case, AddCheckedModifications is only additive, so no checked items is a no-op
            if (modificationsListBox.CheckedItems.Count == 0)
            {
                if (!ImportPeptideSearch.IsDDASearch)
                {
                    return document.Settings;
                }
                else
                {
                    // in DDA-case, return empty mod lists
                    var emptyPeptideMods = document.Settings.PeptideSettings.Modifications
                        .ChangeStaticModifications(new List<StaticMod>());
                    emptyPeptideMods = emptyPeptideMods.ChangeModifications(firstHeavyModificationType, new List<StaticMod>());
                    return ImportPeptideSearch.AddModifications(document, emptyPeptideMods);
                }
            }
            // Find checked mods
            List<StaticMod> structuralMods;
            List<StaticMod> heavyMods; 
            if (ImportPeptideSearch.IsDDASearch)
            {
                structuralMods = modificationsListBox.CheckedItems.Cast<ListBoxModification>()
                    .Where(listBoxMod=>listBoxMod.ModificationType == ModType.structural)
                    .Select(mod=>mod.Mod).ToList();
                heavyMods = modificationsListBox.CheckedItems.Cast<ListBoxModification>()
                    .Where(listBoxMod => listBoxMod.ModificationType == ModType.heavy)
                    .Select(mod => mod.Mod).ToList();

            }
            else
            {
                structuralMods = (from mod in ImportPeptideSearch.MatcherPepMods.StaticModifications
                    from ListBoxModification checkedMod in modificationsListBox.CheckedItems
                    where mod.Equivalent(checkedMod.Mod)
                    select mod).ToList();

                // Find checked heavy mods
                heavyMods = (from mod in ImportPeptideSearch.MatcherHeavyMods
                    from ListBoxModification checkedMod in modificationsListBox.CheckedItems
                    where mod.Equivalent(checkedMod.Mod)
                    select mod).ToList();
            }

            // Update document modifications
            var newPeptideMods = document.Settings.PeptideSettings.Modifications.ChangeStaticModifications(structuralMods);
            newPeptideMods = newPeptideMods.ChangeModifications(firstHeavyModificationType, heavyMods);
            return ImportPeptideSearch.AddModifications(document, newPeptideMods);
        }

        private void FillLists(SrmDocument document)
        {
            IList<ListBoxModification> modsToAdd;
            HashSet<ListBoxModification> modsToCheck = new HashSet<ListBoxModification>();
            if (ImportPeptideSearch.IsDDASearch)
            {
                modsToAdd = Settings.Default.StaticModList.Select(mod=>new ListBoxModification(mod, ModType.structural)).ToList();
                modsToAdd.AddRange(Settings.Default.HeavyModList.Distinct().Select(mod=>new ListBoxModification(mod, ModType.heavy)));
                modsToCheck.UnionWith(document.Settings.PeptideSettings.Modifications.StaticModifications
                    .Select(mod => new ListBoxModification(mod, ModType.structural)));
                modsToCheck.UnionWith(document.Settings.PeptideSettings.Modifications.AllHeavyModifications
                    .Select(mod=>new ListBoxModification(mod, ModType.heavy)));
            }
            else
            {
                ImportPeptideSearch.UpdateModificationMatches(document);
                modsToAdd = ImportPeptideSearch.GetMatchedMods().Select(mod=>new ListBoxModification(mod, null)).ToList();
                // don't check any mods
            }

            modificationsListBox.Items.Clear();
            unmatchedListBox.Items.Clear();

            foreach (var match in modsToAdd)
                modificationsListBox.Items.Add(match, modsToCheck.Contains(match));

            var unmatched = ImportPeptideSearch.GetUnmatchedSequences();
            if (unmatched != null && unmatched.Any())
            {
                splitContainer.Panel2Collapsed = false;
                foreach (var uninterpretedMod in unmatched)
                    unmatchedListBox.Items.Add(uninterpretedMod);
            }
            else
            {
                splitContainer.Panel2Collapsed = true;
            }
            if (modificationsListBox.Items.Count <= 3)
            {
                cbSelectAll.Visible = false;
                modificationsListBox.Height += cbSelectAll.Bottom - modificationsListBox.Bottom;
            }
        }

        private void cbSelectAll_CheckedChanged(object sender, EventArgs e)
        {
            ChangeAll(cbSelectAll.Checked);
        }

        private void btnAddModification_Click(object sender, EventArgs e)
        {
            menuAddModification.Show(btnAddModification, 0, btnAddModification.Height + 1);
        }

        private void menuItemAddStructuralModification_Click(object sender, EventArgs e)
        {
            if (ImportPeptideSearch.IsDDASearch)
            {
                var driverStaticMod = new SettingsListBoxDriver<StaticMod>(modificationsListBox, Settings.Default.StaticModList);
                driverStaticMod.EditList();
                FillLists(Document);
            }
            else
                AddModification(ModType.structural);
        }

        private void menuItemAddHeavyModification_Click(object sender, EventArgs e)
        {
            if (ImportPeptideSearch.IsDDASearch)
            {
                var driverHeavyMod = new SettingsListBoxDriver<StaticMod>(modificationsListBox, Settings.Default.HeavyModList);
                driverHeavyMod.EditList();
                FillLists(Document);
            }
            else
                AddModification(ModType.heavy);
        }

        public void AddModification(StaticMod mod, ModType type)
        {
            if (mod == null)
                return;

            ImportPeptideSearch.UserDefinedTypedMods.Add(mod);

            PeptideModifications peptideModifications = DocumentContainer.Document.Settings.PeptideSettings.Modifications;
            if (type == ModType.structural)
            {
                peptideModifications = peptideModifications.ChangeStaticModifications(
                    peptideModifications.StaticModifications.Concat(new[] {mod}).ToArray());
            }
            else
            {
                peptideModifications = peptideModifications.AddHeavyModifications(new[] {mod});
            }

            DocumentContainer.ModifyDocumentNoUndo(doc => doc.ChangeSettings(DocumentContainer.Document.Settings.ChangePeptideSettings(
                DocumentContainer.Document.Settings.PeptideSettings.ChangeModifications(peptideModifications))));

            DocumentContainer.Document.Settings.UpdateDefaultModifications(false);

            FillLists(DocumentContainer.Document);
        }

        public void AddModification(ModType type)
        {
            var newMod = type == ModType.structural
                ? Settings.Default.StaticModList.EditItem(this, null, Settings.Default.StaticModList, null)
                : Settings.Default.HeavyModList.EditItem(this, null, Settings.Default.HeavyModList, null);

            AddModification(newMod, type);
        }

        public void ChangeAll(bool check)
        {
            for (int i = 0; i < modificationsListBox.Items.Count; ++i)
                modificationsListBox.SetItemChecked(i, check);
        }

        public void ChangeItem(int index, bool check)
        {
            modificationsListBox.SetItemChecked(index, check);
        }

        public void ClickAddStructuralModification()
        {
            menuItemAddStructuralModification.PerformClick();
        }

        public void ClickAddHeavyModification()
        {
            menuItemAddHeavyModification.PerformClick();
        }
    }
}
