/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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
using System.Windows.Forms;
using pwiz.Skyline.Model.Lib.AlphaPeptDeep;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.SettingsUI
{
    /// <summary>
    /// The Carafe model combo that Build Library's first page and the Osprey Search wizard's
    /// Library Model page share: the pretrained models, the saved fine-tuned models, Add...,
    /// Edit current... and Edit list..., over the document's Carafe model list. The model chosen
    /// is predicted with as it is, or is the model a new fine-tune starts from.
    /// </summary>
    public class CarafeModelCombo
    {
        private readonly SettingsListComboDriver<CarafeModelSpec> _driver;

        public CarafeModelCombo(ComboBox combo)
        {
            _driver = new SettingsListComboDriver<CarafeModelSpec>(combo, Settings.Default.CarafeModelList);
            _driver.LoadList(null);
        }

        /// <summary>
        /// The model chosen: the default, the pretrained AlphaPeptDeep models, or a saved
        /// fine-tuned model from the list. Setting it selects that model in the combo.
        /// </summary>
        public CarafeModelSpec Model
        {
            get => _driver.SelectedItem ?? CarafeModelSpec.DEFAULT;
            // The driver selects by the combo's text, which is the display name, not the key
            set => _driver.LoadList(Settings.Default.CarafeModelList.GetDisplayName(value));
        }

        /// <summary>
        /// The combo's SelectedIndexChanged, which Add, Edit current and Edit list fire again
        /// from within the driver's handling of them as the list reloads. True when the chosen
        /// model may have changed, for the form to react to.
        /// </summary>
        public bool SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_driver.IsInSelectedIndexChangedEvent)
                return false;
            _driver.SelectedIndexChangedEvent(sender, e);
            return true;
        }

        /// <summary>
        /// The combo's Add..., for tests: opens the model editor, which names a model file (a
        /// library's fine-tuned model, say) and adds it to the list, selected.
        /// </summary>
        public void AddItem()
        {
            _driver.AddItem();
        }

        /// <summary>The combo's Edit list..., for tests: opens the grid of models.</summary>
        public void EditList()
        {
            _driver.EditList();
        }
    }
}
