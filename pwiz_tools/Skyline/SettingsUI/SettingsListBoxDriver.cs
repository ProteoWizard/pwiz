/*
 * Original author: Brendan MacLean <brendanx .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2009 University of Washington - Seattle, WA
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
using System.Diagnostics;
using System.Linq;
using System.Windows.Forms;
using System.Xml.Serialization;
using pwiz.Common.Collections;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.SettingsUI
{
    public class SettingsListBoxDriver<TItem>
        where TItem : IKeyContainer<string>, IXmlSerializable
    {
        private SettingsList<TItem> _list;
        private readonly bool _isSettingsList;

        public SettingsListBoxDriver(ListBox listBox, SettingsList<TItem> list)
        {
            ListBox = listBox;
            _list = list;
            _isSettingsList = Settings.Default.IsSettingsList(list);
        }

        public ListBox ListBox { get; private set; }
        public CheckedListBox CheckedListBox { get { return ListBox as CheckedListBox; } }

        /// <summary>
        /// The list shown, which for a list from the settings is always the one the settings hold now.
        /// </summary>
        public SettingsList<TItem> List
        {
            get
            {
                return _isSettingsList
                    ? (SettingsList<TItem>) Settings.Default.GetSettingsList(_list.GetType())
                    : _list;
            }
            set
            {
                if (_isSettingsList)
                    Settings.Default.SetSettingsList(value);
                else
                    _list = value;
            }
        }

        public TItem[] Chosen { get { return GetChosen(null); } }

        public TItem[] Choices
        {
            get
            {
                var listChoices = new List<TItem>();
                foreach (var listItem in ListBox.Items)
                {
                    TItem item;
                    if (List.TryGetValue(listItem.ToString(), out item))
                        listChoices.Add(item);
                }

                return listChoices.ToArray();
            }
        }

        public virtual TItem[] GetChosen(ItemCheckEventArgs e)
        {
            if (CheckedListBox == null)
                return new TItem[0];

            List<TItem> listChosen = new List<TItem>();
            for (int i = 0; i < CheckedListBox.Items.Count; i++)
            {
                TItem item;
                bool checkItem = CheckedListBox.GetItemChecked(i);

                // If event refers to this item, then use the check state in the event.
                if (e != null && e.Index == i)
                    checkItem = (e.NewValue == CheckState.Checked);

                if (checkItem && List.TryGetValue(CheckedListBox.Items[i].ToString(), out item))
                    listChosen.Add(item);
            }
            return listChosen.ToArray();                            
        }

        public void LoadList()
        {
            LoadList(Chosen);
        }

        public void LoadList(IList<TItem> chosen)
        {
            string selectedItemLast = null;
            if (ListBox.SelectedItem != null)
                selectedItemLast = ListBox.SelectedItem.ToString();
            LoadList(selectedItemLast, chosen);
        }

        public void LoadList(string selectedItemLast, IList<TItem> chosen)
        {
            ListBox.BeginUpdate();
            ListBox.Items.Clear();

            foreach (TItem item in List)
            {
                string name = item.GetKey();

                // "GetChosen(ItemCheckEventArgs)" assumes that the strings in the
                // ListBox are the same as the Keys of the items.
                // Assert that the List does not want to use a different string as the 
                // display name for an item: that is not supported by this SettingsListBoxDriver.
                Debug.Assert(name == List.GetDisplayName(item));
                
                int i = ListBox.Items.Add(name);

                SetCheckedBoxes(chosen, i, item);
                // Select the previous selection if it is seen.
                if (ListBox.Items[i].ToString() == selectedItemLast)
                    ListBox.SelectedIndex = i;
            }
            ListBox.EndUpdate();
        }

        protected virtual void SetCheckedBoxes(IList<TItem> chosen, int i, TItem item)
        {
            if (CheckedListBox != null)
            {
                // Set checkbox state from chosen list.
                CheckedListBox.SetItemChecked(i, chosen.Contains(item));
            }
        }

        public void EditList()
        {
            EditList(null);
        }

        public void EditList(object tag)
        {
            IEnumerable<TItem> listNew = List.EditList(ListBox.TopLevelControl, tag);
            if (listNew != null)
            {
                List = (SettingsList<TItem>) List.ChangeItemsWith(items =>
                {
                    items.Clear();
                    items.AddRange(listNew);
                });

                // Reload from the edited list.
                LoadList();
            }
        }

        #region Functional test support
        
        public string[] CheckedNames
        {
            get
            {
                if (CheckedListBox == null)
                    return new string[0];
                var checkedNames = new List<string>();
                for (int i = 0; i < CheckedListBox.Items.Count; i++)
                {
                    if (CheckedListBox.GetItemChecked(i))
                        checkedNames.Add(CheckedListBox.Items[i].ToString());
                }
                return checkedNames.ToArray();                
            }

            set
            {
                if (CheckedListBox != null)
                {
                    // First check that all of the names are in the list
                    foreach (var checkName in value)
                    {
                        Assume.IsTrue(Choices.Contains(c => Equals(checkName, c.ToString())),
                            string.Format(@"Attempting to set checked state for missing name {0}", checkName));
                    }
                    // Set the checked state of the provided names
                    for (int i = 0; i < ListBox.Items.Count; i++)
                    {
                        bool checkedState = value.Contains(ListBox.Items[i].ToString());
                        CheckedListBox.SetItemChecked(i, checkedState);
                    }
                }
            }
        }

        #endregion
    }
}
