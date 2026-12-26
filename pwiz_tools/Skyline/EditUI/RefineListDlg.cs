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
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Properties;
using pwiz.Skyline.UtilUI;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.EditUI
{
    public partial class RefineListDlg : ModeUIInvariantFormEx,  // This dialog is inherently proteomic, never wants the "peptide"->"molecule" translation
                  IAuditLogModifier<RefineListDlg.RefineListSettings>
    {
        private readonly SrmDocument _document;

        public RefineListDlg(SrmDocument document)
        {
            InitializeComponent();

            _document = document;
        }

        public LibraryKey[] AcceptedPeptides { get; private set; }

        public bool RemoveEmptyProteins
        {
            get { return cbRemoveProteins.Checked; }
            set { cbRemoveProteins.Checked = value; }            
        }

        public bool MatchModified
        {
            get { return cbMatchModified.Checked; }
            set { cbMatchModified.Checked = value; }
        }

        public string PeptidesText
        {
            get { return textPeptides.Text; }
            set { textPeptides.Text = value; }
        }

        public class RefineListSettings : AuditLogOperationSettings<RefineListSettings>, IAuditLogComparable
        {
            public RefineListSettings(string[] acceptedPeptides, bool matchModified, bool removeEmptyProteins, string peptidesText)
            {
                AcceptedPeptides = acceptedPeptides;
                MatchModified = matchModified;
                RemoveEmptyProteins = removeEmptyProteins;
                PeptidesText = peptidesText;
            }

            protected override AuditLogEntry CreateEntry(SrmDocumentPair docPair)
            {
                var entry = AuditLogEntry.CreateCountChangeEntry(MessageType.accepted_peptide,
                        MessageType.accept_peptides, docPair.NewDocumentType, AcceptedPeptides)
                    .ChangeAllInfo(new DetailLogMessage[0]);

                // TODO: if this happens more often, consider adding something like "reverse merge"
                entry = entry.Merge(base.CreateEntry(docPair));
                return entry.ChangeExtraInfo(entry.ExtraInfo + Environment.NewLine + Environment.NewLine + PeptidesText);
            }

            [Track]
            public string[] AcceptedPeptides { get; private set; }
            [Track]
            public bool MatchModified { get; private set; }
            [Track]
            public bool RemoveEmptyProteins { get; private set; }
            public string PeptidesText { get; private set; }

            public object GetDefaultObject(ObjectInfo<object> info)
            {
                return new RefineListSettings(new string[0], false, false, null);
            }
        }

        public RefineListSettings FormSettings
        {
            get
            {
                return new RefineListSettings(AcceptedPeptides.Select(key => key.Target.AuditLogText).ToArray(),
                    MatchModified, RemoveEmptyProteins, PeptidesText);
            }
        }

        public void OkDialog()
        {
            var list = AcceptedPeptideList.Read(_document, PeptidesText, MatchModified);
            var errorMessage = list.GetErrorMessage();
            if (errorMessage != null)
            {
                MessageDlg.Show(this, errorMessage);
                return;
            }
            var question = list.GetNotFoundQuestion();
            if (question != null && MultiButtonMsgDlg.Show(this, question, MultiButtonMsgDlg.BUTTON_OK) != DialogResult.OK)
                return;

            AcceptedPeptides = list.Accepted.ToArray();
            DialogResult = DialogResult.OK;
        }

        private void btnOk_Click(object sender, EventArgs e)
        {
            OkDialog();
        }

        private void textPeptides_Enter(object sender, EventArgs e)
        {
            AcceptButton = null;
        }

        private void textPeptides_Leave(object sender, EventArgs e)
        {
            AcceptButton = btnOk;
        }
    }
}
