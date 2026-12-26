using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Properties;
using pwiz.Skyline.UtilUI;

namespace pwiz.Skyline.SettingsUI
{
    public partial class AddModificationsDlg : FormEx
    {
        private class ListBoxModification
        {
            public StaticMod Mod { get; private set; }
            public ListBoxModification(StaticMod mod)
            {
                Mod = mod;
            }

            public override string ToString()
            {
                return LibraryModificationMatches.GetDisplayText(Mod);
            }
        }

        public LibraryModificationMatches ModificationMatches { get; }
        public LibKeyModificationMatcher Matcher { get { return ModificationMatches.Matcher; } }

        private static StaticModList DefaultStatic { get { return Settings.Default.StaticModList; } }
        private static HeavyModList DefaultHeavy { get { return Settings.Default.HeavyModList; } }

        public int NumMatched { get { return listMatched.Items.Count; } }
        public int NumUnmatched { get { return listUnmatched.Items.Count; } }

        public AddModificationsDlg(SrmSettings settings, Library library)
        {
            InitializeComponent();

            ModificationMatches = new LibraryModificationMatches(settings, library);
            UpdateModificationMatches();
        }

        private void btnAdd_Click(object sender, EventArgs e)
        {
            menuAdd.Show(btnAdd, 0, btnAdd.Height + 1);
        }

        private void UpdateModificationMatches()
        {
            listMatched.Items.Clear();
            listUnmatched.Items.Clear();

            foreach (var match in ModificationMatches.MatchedMods)
                listMatched.Items.Add(new ListBoxModification(match), CheckState.Unchecked);

            var unmatched = ModificationMatches.UnmatchedSequences;
            splitContainer.Panel2Collapsed = !unmatched.Any();
            foreach (var uninterpretedMod in unmatched)
                listUnmatched.Items.Add(uninterpretedMod);

            if (listMatched.Items.Count <= 3)
            {
                cbSelectAll.Visible = false;
                listMatched.Height += cbSelectAll.Bottom - listMatched.Bottom;
            }
        }

        private void addSelectedModificationsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ModificationMatches.AddMatchedMods(GetCheckedModifications());
            UpdateModificationMatches();
        }

        private void addStructuralModificationToolStripMenuItem_Click(object sender, EventArgs e)
        {
            var newMod = DefaultStatic.EditItem(this, null, DefaultStatic, null);
            if (newMod != null)
            {
                ModificationMatches.AddStaticMod(newMod);
                UpdateModificationMatches();
            }
        }

        private void addHeavyModificationToolStripMenuItem_Click(object sender, EventArgs e)
        {
            var newMod = DefaultHeavy.EditItem(this, null, DefaultHeavy, null);
            if (newMod != null)
            {
                ModificationMatches.AddHeavyMod(newMod);
                UpdateModificationMatches();
            }
        }

        private IList<StaticMod> GetCheckedModifications()
        {
            return listMatched.CheckedItems.Cast<ListBoxModification>().Select(item => item.Mod).ToList();
        }

        private void cbSelectAll_CheckedChanged(object sender, EventArgs e)
        {
            SelectAll(cbSelectAll.Checked);
        }

        public void SelectAll(bool check)
        {
            for (var i = 0; i < listMatched.Items.Count; ++i)
                listMatched.SetItemChecked(i, check);
        }

        private void btnOk_Click(object sender, EventArgs e)
        {
            OkDialog();
        }

        public void OkDialog()
        {
            ModificationMatches.UseMatchedMods(GetCheckedModifications());
            DialogResult = DialogResult.OK;
        }

        public void OkDialogAll()
        {
            SelectAll(true);
            OkDialog();
        }
    }
}
