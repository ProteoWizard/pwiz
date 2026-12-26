/*
 * Original author: Alex MacLean <alex .at. proteinms.net>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2015 University of Washington - Seattle, WA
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
using System.IO;
using System.Windows.Forms;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Properties;
using pwiz.Skyline.UtilUI;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.EditUI
{
    public partial class RefineProteinListDlg : FormEx, IAuditLogModifier<RefineProteinListDlg.RefineProteinListSettings>
    {
        private readonly SrmDocument _document;

        public RefineProteinListDlg(SrmDocument document)
        {
            InitializeComponent();

            _document = document;
        }

        public HashSet<string> AcceptedProteins { get; private set; }
        public RefinementSettings.ProteinSpecType ProteinSpecType { get; private set; }        

        public string ProteinsText
        {
            get { return textProteins.Text; }
            set { textProteins.Text = value; }
        }
        public bool Accession
        {
            get { return proteinAccessions.Checked; }
            set { proteinAccessions.Checked = value; }
        }
        public bool Preferred
        {
            get { return proteinPreferredNames.Checked; }
            set { proteinPreferredNames.Checked = value; }
        }

        public bool Names
        {
            get { return !(Accession || Preferred); }
        }

        public RefineProteinListSettings FormSettings
        {
            get { return new RefineProteinListSettings(AcceptedProteins, Names, Accession, Preferred, ProteinsText); }
        }

        public class RefineProteinListSettings : AuditLogOperationSettings<RefineProteinListSettings>, IAuditLogComparable
        {
            public RefineProteinListSettings(HashSet<string> acceptedProteins, bool names, bool accessions, bool preferredNames, string proteinsText)
            {
                AcceptedProteins = acceptedProteins;
                Names = names;
                Accessions = accessions;
                PreferredNames = preferredNames;
                ProteinsText = proteinsText;
            }

            protected override AuditLogEntry CreateEntry(SrmDocumentPair docPair)
            {
                var entry = AuditLogEntry.CreateCountChangeEntry(MessageType.accepted_protein,
                        MessageType.accepted_proteins, docPair.NewDocumentType, AcceptedProteins)
                    .ClearAllInfo();

                // TODO: if this happens more often, consider adding something like "reverse merge"
                entry = entry.Merge(base.CreateEntry(docPair));
                return entry.ChangeExtraInfo(entry.ExtraInfo + Environment.NewLine + Environment.NewLine + ProteinsText);
            }

            [Track]
            public HashSet<string> AcceptedProteins { get; private set; }
            [Track]
            public bool Names { get; private set; }
            [Track]
            public bool Accessions { get; private set; }
            [Track]
            public bool PreferredNames { get; private set; }
            public string ProteinsText { get; private set; }

            public object GetDefaultObject(ObjectInfo<object> info)
            {
                return new RefineProteinListSettings(new HashSet<string>(), false, false, false, null);
            }
        }
   
        public void OkDialog()
        {
            ProteinSpecType = proteinNames.Checked ? RefinementSettings.ProteinSpecType.name
                : proteinAccessions.Checked ? RefinementSettings.ProteinSpecType.accession
                : RefinementSettings.ProteinSpecType.preferred;
            var list = AcceptedProteinList.Read(_document, ProteinsText, ProteinSpecType);
            var errorMessage = list.GetErrorMessage();
            if (errorMessage != null)
            {
                MessageDlg.Show(this, errorMessage);
                return;
            }
            var question = list.GetNotFoundQuestion();
            if (question != null && MultiButtonMsgDlg.Show(this, question, MultiButtonMsgDlg.BUTTON_OK) != DialogResult.OK)
                return;

            AcceptedProteins = list.Accepted;
            DialogResult = DialogResult.OK;
        }

        private void btnOk_Click(object sender, EventArgs e)
        {
            OkDialog();
        }

        private void textProteins_Enter(object sender, EventArgs e)
        {
            AcceptButton = null;
        }

        private void textPeptides_Leave(object sender, EventArgs e)
        {
            AcceptButton = btnOk;
        }
    }
}
