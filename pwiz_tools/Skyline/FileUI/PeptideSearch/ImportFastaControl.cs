/*
 * Original author: Tahmina Jahan <tabaker .at. u.washington.edu>,
 *                  UWPR, Department of Genome Sciences, UW
 *
 * Copyright 2012 University of Washington - Seattle, WA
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
using System.Text;
using System.Windows.Forms;
using pwiz.Common.DataBinding;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Controls;
using pwiz.Skyline.Controls.SeqNode;
using pwiz.Skyline.EditUI;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Properties;
using pwiz.Skyline.SettingsUI;
using pwiz.Skyline.UtilUI;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.FileUI.PeptideSearch
{
    public partial class ImportFastaControl : UserControl
    {
        private readonly SequenceTree _sequenceTree;

        public ImportFastaControl(IModifyDocumentContainer documentContainer, SequenceTree sequenceTree, bool showDecoyOptions = true)
        {
            DocumentContainer = documentContainer;
            _sequenceTree = sequenceTree;

            InitializeComponent();

            QValueFilterControls = new GlobalQValueFilterControls(comboQValueLevel, textQValueCutoff);
            ImportFastaHelper = new ImportFastaHelper(tbxFasta, tbxError, panelError, helpTipFasta);

            tbxFastaHeightDifference = Height - (panelError.Bottom - tbxFasta.Top);

            _driverEnzyme = new SettingsListComboDriver<Enzyme>(comboEnzyme, Settings.Default.EnzymeList);
            _driverEnzyme.LoadList(DocumentContainer.Document.Settings.PeptideSettings.Enzyme.GetKey());

            MaxMissedCleavages = documentContainer.Document.Settings.PeptideSettings.DigestSettings.MaxMissedCleavages;
            cbDecoyMethod.Items.Add(string.Empty);
            cbDecoyMethod.Items.Add(DecoyGeneration.SHUFFLE_SEQUENCE);
            cbDecoyMethod.Items.Add(DecoyGeneration.REVERSE_SEQUENCE);
            cbDecoyMethod.SelectedIndex = 0;

            tbxFasta.Resize += TbxFasta_Resize;

            if (!showDecoyOptions)
                panelDecoys.Visible = false;
        }

        private IModifyDocumentContainer DocumentContainer { get; set; }
        private Form WizardForm { get { return FormEx.GetParentForm(this); } }

        private ImportFastaHelper ImportFastaHelper { get; set; }
        private readonly SettingsListComboDriver<Enzyme> _driverEnzyme;

        private const long MAX_FASTA_TEXTBOX_LENGTH = 5 << 20;    // 5 MB
        private bool _fastaFile
        {
            get { return !tbxFasta.Multiline; }
            set
            {
                if (tbxFasta.Multiline != value)
                    return;

                tbxFasta.Multiline = !value;
                if (tbxFasta.Multiline)
                {
                    tbxFasta.Height = Height - tbxFastaHeightDifference;
                    clearBtn.Visible = true;
                }
                else
                {
                    int buttonTextboxOffset = tbxFastaTargets.Location.Y - browseFastaTargetsBtn.Location.Y;
                    tbxFasta.Location = new System.Drawing.Point(tbxFasta.Location.X, browseFastaBtn.Location.Y + buttonTextboxOffset);
                    clearBtn.Visible = false;
                }
            }
        }
        private readonly int tbxFastaHeightDifference;
        private bool _decoyGenerationEnabled;
        private bool _isDdaSearch;

        private void TbxFasta_Resize(object sender, EventArgs e)
        {
            // Run Peptide Search shows the separate FASTA of targets on a page of its own, and the iRT
            // standard below the FASTA, which pasted FASTA text makes taller
            if (_proteinImportHost != null)
            {
                PlaceRunOptions();
                return;
            }
            targetFastaPanel.Location = new System.Drawing.Point(targetFastaPanel.Location.X, tbxFasta.Bounds.Bottom + 8);
            targetFastaPanel.Width = browseFastaBtn.Right + (targetFastaPanel.Width - browseFastaTargetsBtn.Right); // Make sure browse buttons align
        }

        public bool ContainsFastaContent { get { return !string.IsNullOrWhiteSpace(tbxFasta.Text); } }

        /// <summary>
        /// Filters the imported targets on a global q-value of the document's libraries.
        /// </summary>
        public GlobalQValueFilterControls QValueFilterControls { get; }

        /// <summary>
        /// Offers the q-value filter when the document's libraries have global q-values.
        /// </summary>
        public void UpdateQValueFilterControls()
        {
            var levels = GlobalQValueFilterControls.GetLevels(DocumentContainer.Document.Settings.PeptideSettings.Libraries.Libraries);
            QValueFilterControls.Levels = levels;
            groupBoxQValueFilter.Visible = levels.Count > 0;
        }

        public bool IsDDASearch
        {
            get => _isDdaSearch;
            set
            {
                _isDdaSearch = value;
                _fastaFile = true;

                targetFastaPanel.Visible = _isDdaSearch;
            }
        }

        public AssociateProteinsSettings AssociateProteinsSettings { get; set; }

        /// <summary>
        /// The protein association options, when the page shows them: Run Peptide Search associates
        /// the proteins after the search without the Associate Proteins dialog.
        /// </summary>
        public ProteinAssociationOptionsControl ProteinAssociationOptions { get; private set; }

        /// <summary>
        /// The protein parsimony settings to apply: the page's options when it shows them, otherwise the document's.
        /// </summary>
        public ProteinAssociation.ParsimonySettings ParsimonySettings =>
            ProteinAssociationOptions?.ParsimonySettings ??
            DocumentContainer.Document.Settings.PeptideSettings.ProteinAssociationSettings ??
            ProteinAssociation.ParsimonySettings.DEFAULT;

        public void ShowProteinAssociationOptions()
        {
            if (ProteinAssociationOptions == null)
            {
                ProteinAssociationOptions = new ProteinAssociationOptionsControl
                {
                    Anchor = AnchorStyles.Top | AnchorStyles.Left,
                    Name = @"proteinAssociationOptions",
                    ParsimonySettings = DocumentContainer.Document.Settings.PeptideSettings.ProteinAssociationSettings
                };
                (_proteinImportHost ?? this).Controls.Add(ProteinAssociationOptions);
                ProteinAssociationOptions.SizeChanged += (sender, args) => PlaceRunOptions();
            }
            PlaceRunOptions();
        }

        private Control _irtStandardOptions;
        private Control _proteinImportHost;
        private Control _includeAmbiguousMatches;
        private Func<bool> _showsIncludeAmbiguousMatches;

        /// <summary>
        /// Run Peptide Search: shows whether the library keeps ambiguous matches on the protein import page,
        /// below the protein association options, while <paramref name="isShown"/> (DDA spectra).
        /// </summary>
        public void ShowIncludeAmbiguousMatches(Control includeAmbiguousMatches, Func<bool> isShown)
        {
            _includeAmbiguousMatches = includeAmbiguousMatches;
            _showsIncludeAmbiguousMatches = isShown;
            _includeAmbiguousMatches.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            (_proteinImportHost ?? this).Controls.Add(_includeAmbiguousMatches);
            PlaceRunOptions();
        }

        /// <summary>
        /// Run Peptide Search: shows the iRT standard, whose peptides are added to the FASTA searched,
        /// below the FASTA.
        /// </summary>
        public void ShowIrtStandardOptions(Control irtStandardOptions)
        {
            if (_irtStandardOptions == null)
            {
                _irtStandardOptions = irtStandardOptions;
                Controls.Add(_irtStandardOptions);
            }
            PlaceRunOptions();
        }

        /// <summary>
        /// Run Peptide Search: moves the options of how the proteins are imported after the search (a
        /// separate FASTA of targets, protein association and the q-value filter) to a page of their
        /// own, <paramref name="host"/>, leaving this page what the search needs. Run Peptide Search
        /// offers no decoys, so they stay here, hidden.
        /// </summary>
        public void MoveProteinImportOptionsTo(Control host)
        {
            _proteinImportHost = host;
            foreach (var control in new Control[] { targetFastaPanel, groupBoxQValueFilter })
            {
                Controls.Remove(control);
                control.Anchor = AnchorStyles.Top | AnchorStyles.Left;
                host.Controls.Add(control);
            }
            targetFastaPanel.Anchor |= AnchorStyles.Right;
            targetFastaPanel.Width = host.Width - (Width - targetFastaPanel.Width);
            PlaceRunOptions();
        }

        /// <summary>
        /// Run Peptide Search: the iRT standard below the FASTA on this page; on the protein import page,
        /// the separate FASTA of targets, the protein association options, whether the library keeps
        /// ambiguous matches, then the q-value filter.
        /// </summary>
        private void PlaceRunOptions()
        {
            const int spacing = 6;
            if (_irtStandardOptions != null)
                _irtStandardOptions.Location = new System.Drawing.Point(tbxFasta.Left, tbxFasta.Bottom + spacing * 3);
            if (_proteinImportHost == null)
                return;

            targetFastaPanel.Location = new System.Drawing.Point(0, 0);
            int top = targetFastaPanel.Bottom + spacing;
            if (ProteinAssociationOptions != null)
            {
                ProteinAssociationOptions.Location = new System.Drawing.Point(tbxFasta.Left, top);
                top = ProteinAssociationOptions.Bottom + spacing;
            }
            // Not Visible, which is false while the page is not on screen
            if (_includeAmbiguousMatches != null && _showsIncludeAmbiguousMatches())
            {
                _includeAmbiguousMatches.Location = new System.Drawing.Point(tbxFasta.Left, top);
                top = _includeAmbiguousMatches.Bottom + spacing * 2;
            }
            groupBoxQValueFilter.Location = new System.Drawing.Point(tbxFasta.Left, top);
        }

        public ImportFastaSettings ImportSettings
        {
            get { return new ImportFastaSettings(this); }
        }

        public class ImportFastaSettings
        {
            public ImportFastaSettings(ImportFastaControl control) : this(control.Enzyme, control.MaxMissedCleavages,
                control.FastaFile, control.FastaText, control.FastaImportTargetsFile, control.DecoyGenerationMethod, control.NumDecoys,
                control.AutoTrain, control.QValueFilterControls.Filter)
            {
            }

            public static ImportFastaSettings GetDefault(PeptideSettings peptideSettings)
            {
                return new ImportFastaSettings(peptideSettings.Enzyme,
                    peptideSettings.DigestSettings.MaxMissedCleavages, null, null, null, string.Empty, null, false, null);
            }

            public ImportFastaSettings(Enzyme enzyme, int maxMissedCleavages, string fastaFile, string fastaText, string fastaImportTargetsFile, string decoyGenerationMethod, double? numDecoys, bool autoTrain,
                GlobalQValueFilter qValueFilter)
            {
                Enzyme = enzyme;
                MaxMissedCleavages = maxMissedCleavages;
                FastaFile = AuditLogPath.Create(fastaFile);
                FastaText = fastaText;
                FastaImportTargetsFile = AuditLogPath.Create(fastaImportTargetsFile);
                DecoyGenerationMethod = decoyGenerationMethod;
                NumDecoys = numDecoys;
                AutoTrain = autoTrain;
                QValueFilter = qValueFilter;
            }

            private class FastaTextDefault : DefaultValues
            {
                public override bool IsDefault(object obj, object parentObject)
                {
                    return !string.IsNullOrEmpty(((ImportFastaSettings) parentObject).FastaText);
                }
            }

            [Track]
            public Enzyme Enzyme { get; private set; }
            [Track]
            public int MaxMissedCleavages { get; private set; }
            [Track(defaultValues:typeof(DefaultValuesNull))]
            public AuditLogPath FastaFile { get; private set; }
            [Track(defaultValues: typeof(FastaTextDefault))]
            public string FastaText { get; private set; }
            [Track(defaultValues: typeof(DefaultValuesNull))]
            public AuditLogPath FastaImportTargetsFile { get; private set; }
            [Track]
            [LogValue(nameof(DecoyGenerationMethodLogText))]
            public string DecoyGenerationMethod { get; private set; }
            public ILocalizableText DecoyGenerationMethodLogText { get { return DecoyGeneration.GetAuditLogText(DecoyGenerationMethod); } }
            [Track]
            public double? NumDecoys { get; private set; }
            [Track]
            public bool AutoTrain { get; private set; }
            [TrackChildren(defaultValues: typeof(DefaultValuesNull))]
            public GlobalQValueFilter QValueFilter { get; private set; }
        }

        public Enzyme Enzyme
        {
            get { return Settings.Default.GetEnzymeByName(comboEnzyme.SelectedItem.ToString()); }
            set
            {
                if (value == null)
                    return;
                // Try to find in current combo items
                for (int i = 0; i < comboEnzyme.Items.Count; i++)
                {
                    if (comboEnzyme.Items[i].ToString() == value.Name)
                    {
                        comboEnzyme.SelectedIndex = i;
                        return;
                    }
                }
                // If not found, reload the combo from the current enzyme list and try again
                _driverEnzyme.LoadList(value.GetKey());
            }
        }

        public int MaxMissedCleavages
        {
            get { return int.Parse(cbMissedCleavages.SelectedItem.ToString()); }
            set
            {
                cbMissedCleavages.SelectedItem = value.ToString(LocalizationHelper.CurrentCulture);
                if (cbMissedCleavages.SelectedIndex < 0)
                    cbMissedCleavages.SelectedIndex = 0;
            }
        }

        public bool RequirePrecursorTransition { get; set; }

        /// <summary>
        /// Where imported proteins go in the document: after the node selected in the targets tree.
        /// </summary>
        public IdentityPath InsertPath => (_sequenceTree.SelectedNode as SrmTreeNode)?.Path;

        public bool IsImportingResults { private get; set; }

        public bool DecoyGenerationEnabled
        {
            get { return _decoyGenerationEnabled; }
            set { panelDecoys.Visible = _decoyGenerationEnabled = value; }
        }

        public string DecoyGenerationMethod
        {
            get { return DecoyGenerationEnabled ? cbDecoyMethod.SelectedItem.ToString() : string.Empty; }
            set
            {
                cbDecoyMethod.SelectedItem = value;
                if (cbDecoyMethod.SelectedIndex < 0)
                    cbDecoyMethod.SelectedIndex = 0;
            }
        }

        public double? NumDecoys
        {
            get
            {
                double numDecoys;
                return !string.IsNullOrEmpty(DecoyGenerationMethod) && double.TryParse(txtNumDecoys.Text, out numDecoys) ? numDecoys : null;
            }
            set { txtNumDecoys.Text = value.ToString(); }
        }

        public bool AutoTrain
        {
            get { return DecoyGenerationEnabled && cbAutoTrain.Checked; }
            set { cbAutoTrain.Checked = value; }
        }

        public string FastaFile { get; private set; }
        public string FastaText { get; private set; }

        public void ClearFastaContent()
        {
            FastaFile = null;
            _fastaFile = IsDDASearch;
            tbxFasta.Text = string.Empty;
        }

        public string FastaImportTargetsFile
        {
            get { return tbxFastaTargets.Text; }
            set
            {
                if (string.IsNullOrEmpty(value))
                {
                    tbxFastaTargets.Text = string.Empty;
                    cbImportFromSeparateFasta.Checked = browseFastaTargetsBtn.Visible = false;
                }
                else
                {
                    tbxFastaTargets.Text = value;
                    cbImportFromSeparateFasta.Checked = browseFastaTargetsBtn.Visible = true;
                }
            }
        }

        private bool browseForFasta(out string fastaFilepath)
        {
            string initialDir = Settings.Default.FastaDirectory;
            if (string.IsNullOrEmpty(initialDir))
            {
                initialDir = Path.GetDirectoryName(DocumentContainer.DocumentFilePath);
            }
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = PeptideSearchResources.ImportFastaControl_browseFastaBtn_Click_Open_FASTA;
                dlg.InitialDirectory = initialDir;
                dlg.CheckPathExists = true;
                dlg.Filter = @"FASTA files|*.fasta;*.fa;*.faa|All files|*.*";
                if (dlg.ShowDialog(WizardForm) == DialogResult.OK)
                {
                    fastaFilepath = dlg.FileName;
                    return true;
                }
            }

            fastaFilepath = null;
            return false;
        }

        private void browseFastaBtn_Click(object sender, EventArgs e)
        {
            if (browseForFasta(out string fastaFilepath))
                SetFastaContent(fastaFilepath);
        }

        private void tbxFasta_TextChanged(object sender, EventArgs e)
        {
            ImportFastaHelper.ClearFastaError();
            if (_fastaFile)
            {
                FastaFile = tbxFasta.Text;
                if (!File.Exists(FastaFile))
                    ImportFastaHelper.ShowFastaError(Resources.ToolDescription_RunTool_File_not_found_);
            }
        }

        public void ScrollFastaTextToEnd()
        {
            tbxFasta.Select(tbxFasta.Text.Length, 0);
        }

        public void ScrollFastaTargetsToEnd()
        {
            tbxFastaTargets.Select(tbxFastaTargets.Text.Length, 0);
        }

        public void SetFastaContent(string fastaFilePath, bool forceFastaAsFilepath = false)
        {
            try
            {
                FastaFile = fastaFilePath;

                var fileInfo = new FileInfo(fastaFilePath);
                if (IsDDASearch || forceFastaAsFilepath || fileInfo.Length > MAX_FASTA_TEXTBOX_LENGTH)
                {
                    _fastaFile = true;
                    tbxFasta.Text = fastaFilePath;
                }
                else
                {
                    _fastaFile = false;
                    tbxFasta.Text = GetFastaFileContent(fastaFilePath);
                }
            }
            catch (Exception x)
            {
                MessageDlg.ShowWithException(WizardForm, TextUtil.LineSeparate(string.Format(PeptideSearchResources.ImportFastaControl_SetFastaContent_Error_adding_FASTA_file__0__, fastaFilePath), x.Message), x);
            }
        }

        /// <summary>
        /// Move the FASTA path textbox caret to the end of its text and give it focus,
        /// so the rightmost portion (the filename) is what's visible. Used for tutorial
        /// screenshots — without this the textbox shows only the leftmost characters of
        /// a long absolute path.
        /// </summary>
        public void ShowFastaPathFileName()
        {
            tbxFasta.Focus();
            tbxFasta.Select(tbxFasta.Text.Length, 0);
        }

        private string GetFastaFileContent(string fastaFileName)
        {
            string fastaText = string.Empty;
            try
            {
                using (var readerFasta = new StreamReader(fastaFileName))
                {
                    var sb = new StringBuilder();
                    string line;
                    while ((line = readerFasta.ReadLine()) != null)
                        sb.AppendLine(line);
                    fastaText = sb.ToString();
                }
            }
            catch (Exception x)
            {
                MessageDlg.ShowWithException(WizardForm, TextUtil.LineSeparate(string.Format(PeptideSearchResources.ImportFastaControl_GetFastaFileContent_Failed_reading_the_file__0__, fastaFileName), x.Message), x);
            }

            return fastaText;
        }

        private bool VerifyAtLeastOnePrecursorTransition(SrmDocument doc)
        {
            if (!HasPrecursorTransitions(doc))
            {
                MessageDlg.Show(WizardForm, ModelResources.ImportPeptideSearch_The_document_must_contain_at_least_one_precursor_transition_in_order_to_proceed_);
                return false;
            }

            return true;
        }

        private static bool HasPrecursorTransitions(SrmDocument doc)
        {
            return doc.PeptideTransitions.Any(nodeTran => nodeTran.Transition.IonType == IonType.precursor);
        }

        /// <summary>
        /// Checks the number of decoys per target, showing the problem to the user when it is not valid.
        /// </summary>
        public bool ValidateDecoySettings()
        {
            if (string.IsNullOrEmpty(DecoyGenerationMethod))
                return true;
            if (!NumDecoys.HasValue || NumDecoys <= 0)
            {
                MessageDlg.Show(WizardForm, Resources.ImportFastaControl_ImportFasta_Please_enter_a_valid_number_of_decoys_per_target_greater_than_0_);
                txtNumDecoys.Focus();
                return false;
            }
            if (Equals(DecoyGenerationMethod, DecoyGeneration.REVERSE_SEQUENCE) && NumDecoys > 1)
            {
                MessageDlg.Show(WizardForm, Resources.ImportFastaControl_ImportFasta_A_maximum_of_one_decoy_per_target_may_be_generated_when_using_reversed_decoys_);
                txtNumDecoys.Focus();
                return false;
            }
            return true;
        }

        public void UpdateDigestSettings()
        {
            var settings = DocumentContainer.Document.Settings;
            var peptideSettings = settings.PeptideSettings;
            int missedCleavages = MaxMissedCleavages;
            var enzyme = Enzyme;
            if (!Equals(missedCleavages, peptideSettings.DigestSettings.MaxMissedCleavages) || !Equals(enzyme, peptideSettings.Enzyme))
            {
                var digest = new DigestSettings(missedCleavages, peptideSettings.DigestSettings.ExcludeRaggedEnds);
                peptideSettings = peptideSettings.ChangeDigestSettings(digest).ChangeEnzyme(enzyme);
                DocumentContainer.ModifyDocumentNoUndo(doc =>
                    doc.ChangeSettings(settings.ChangePeptideSettings(peptideSettings)));
            }
        }

        public bool ImportFasta(IrtStandard irtStandard)
        {
            UpdateDigestSettings();

            if (!ValidateDecoySettings())
                return false;

            if (!QValueFilterControls.TryGetFilter(WizardForm, out var qValueFilter))
                return false;

            bool hasExistingProteinAssociations = DocumentContainer.Document.PeptideGroups.Any(p => p.IsProtein);

            if (!ContainsFastaContent) // The user didn't specify any FASTA content
            {
                var docCurrent = DocumentContainer.Document;
                // If the document has precursor transitions already, then just trust the user
                // knows what they are doing, and this document is already set up for MS1 filtering
                if (HasPrecursorTransitions(docCurrent)&& !IsDDASearch)
                    return true;

                if (docCurrent.PeptideCount == 0|| IsDDASearch)
                {
                    MessageDlg.Show(WizardForm, TextUtil.LineSeparate(Resources.ImportFastaControl_ImportFasta_The_document_does_not_contain_any_peptides_,
                                                                      PeptideSearchResources.ImportFastaControl_ImportFasta_Please_import_FASTA_to_add_peptides_to_the_document_));
                    return false;
                }

                if (MultiButtonMsgDlg.Show(WizardForm, TextUtil.LineSeparate(PeptideSearchResources.ImportFastaControl_ImportFasta_The_document_does_not_contain_any_precursor_transitions_,
                                                                      PeptideSearchResources.ImportFastaControl_ImportFasta_Would_you_like_to_change_the_document_settings_to_automatically_pick_the_precursor_transitions_specified_in_the_full_scan_settings_),
                    MessageBoxButtons.OKCancel) != DialogResult.OK)
                    return false;

                DocumentContainer.ModifyDocumentNoUndo(doc => ImportPeptideSearch.ChangeAutoManageChildren(doc, PickLevel.transitions, true));
            }
            else // The user specified some FASTA content
            {
                // If the user is about to add any new transitions by importing
                // FASTA, set FragmentType='p' and AutoSelect=true
                var docCurrent = DocumentContainer.Document;
                var docNew = ImportPeptideSearch.PrepareImportFasta(docCurrent);
                var nodeInsert = _sequenceTree.SelectedNode as SrmTreeNode;
                IdentityPath selectedPath = nodeInsert != null ? nodeInsert.Path : null;
                var newPeptideGroups = new List<PeptideGroupDocNode>();

                // if user provided FASTA content, write it to a temporary file
                string fastaFilepath = _fastaFile ? tbxFasta.Text : Path.GetTempFileName();
                try
                {
                    if (!_fastaFile)
                    {
                        FastaText = tbxFasta.Text;

                        using (var fasta = new StreamWriter(fastaFilepath, false, Encoding.ASCII))
                        {
                            fasta.WriteLine(FastaText);
                        }

                        PasteError error = null;
                        // Import FASTA as content
                        using (var longWaitDlg = new LongWaitDlg(DocumentContainer))
                        {
                            longWaitDlg.Text = PeptideSearchResources.ImportFastaControl_ImportFasta_Insert_FASTA;
                            var docImportFasta = docNew;
                            longWaitDlg.PerformWork(WizardForm, 1000, longWaitBroker =>
                            {
                                docImportFasta = ImportFastaHelper.AddFasta(docImportFasta, irtStandard, longWaitBroker,
                                    ref selectedPath, out newPeptideGroups, out error);
                            });
                            docNew = docImportFasta;
                        }
                        // Document will be null if there was an error
                        if (docNew == null)
                        {
                            ImportFastaHelper.ShowFastaError(error);
                            return false;
                        }
                    }
                    else
                    {
                        // Import FASTA as file
                        var fastaPath = string.IsNullOrEmpty(FastaImportTargetsFile) ? tbxFasta.Text : FastaImportTargetsFile;
                        try
                        {
                            using (var longWaitDlg = new LongWaitDlg(DocumentContainer))
                            {
                                longWaitDlg.Text = PeptideSearchResources.ImportFastaControl_ImportFasta_Insert_FASTA;
                                IdentityPath to = selectedPath;
                                var docImportFasta = docNew;
                                longWaitDlg.PerformWork(WizardForm, 1000, longWaitBroker =>
                                {
                                    docImportFasta = ImportPeptideSearch.ImportFasta(docImportFasta, fastaPath, irtStandard,
                                        longWaitBroker, to, out selectedPath, out _, out newPeptideGroups);
                                });
                                docNew = docImportFasta;
                            }
                        }
                        catch (Exception x)
                        {
                            MessageDlg.ShowWithException(this, string.Format(Resources.SkylineWindow_ImportFastaFile_Failed_reading_the_file__0__1__,
                                fastaPath, x.Message), x);
                            return false;
                        }
                    }

                    if (!newPeptideGroups.Any())
                    {
                        MessageDlg.Show(this, Resources.ImportFastaControl_ImportFasta_Importing_the_FASTA_did_not_create_any_target_proteins_);
                        return false;
                    }

                    // Before protein association, so its peptide counts and decoys see only what passed
                    if (qValueFilter != null)
                        docNew = qValueFilter.FilterDocument(docNew, newPeptideGroups);

                    // Filter proteins based on number of peptides and add decoys
                    using (var dlg = new AssociateProteinsDlg(docNew, fastaFilepath, irtStandard, DecoyGenerationMethod,
                               NumDecoys ?? 0, !_fastaFile, hasExistingProteinAssociations))
                    {
                        if (dlg.ShowDialog(WizardForm) != DialogResult.OK)
                            return false;
                        AssociateProteinsSettings = dlg.FormSettings;
                        docNew = dlg.DocumentFinal;
                    }
                }
                finally
                {
                    // delete the temporary file after import or error
                    if (!_fastaFile)
                        FileEx.SafeDelete(fastaFilepath);
                }

                // Document will be null if user pressed OK on AssociateProteinsDlg when there are no document peptides 
                if (docNew == null)
                    return false;

                docNew = ImportPeptideSearch.ChangeAutoTrain(docNew, AutoTrain);
                if (docNew == null)
                {
                    MessageDlg.Show(this, ModelResources.ImportPeptideSearch_Cannot_automatically_train_mProphet_model_without_decoys__but_decoy_options_resulted_in_no_decoys_being_generated__Please_increase_number_of_decoys_per_target__or_disable_automatic_training_of_mProphet_model_);
                    return false;
                }

                DocumentContainer.ModifyDocumentNoUndo(doc =>
                {
                    if (!ReferenceEquals(doc, docCurrent))
                        throw new InvalidDataException(Resources.SkylineWindow_ImportFasta_Unexpected_document_change_during_operation);
                    return docNew;
                });

                if (RequirePrecursorTransition && !VerifyAtLeastOnePrecursorTransition(DocumentContainer.Document))
                    return false;
            }

            return true;
        }

        private void clearBtn_Click(object sender, EventArgs e)
        {
            _fastaFile = IsDDASearch;
            tbxFasta.Clear();
        }

        private void enzyme_SelectedIndexChanged(object sender, EventArgs e)
        {
            _driverEnzyme.SelectedIndexChangedEvent(sender, e);
        }

        private void cbDecoyMethod_SelectedIndexChanged(object sender, EventArgs e)
        {
            var decoys = cbDecoyMethod.SelectedIndex != 0;
            txtNumDecoys.Enabled = decoys;
            cbAutoTrain.Enabled = decoys;
            if (!decoys)
            {
                cbAutoTrain.Checked = false;
            }
        }

        private void browseFastaTargetsBtn_Click(object sender, EventArgs e)
        {
            if (browseForFasta(out string fastaFilepath))
                FastaImportTargetsFile = fastaFilepath;
        }

        private void cbImportFromSeparateFasta_CheckedChanged(object sender, EventArgs e)
        {
            browseFastaTargetsBtn.Visible = tbxFastaTargets.Visible = cbImportFromSeparateFasta.Checked;
        }

        private void cbAutoTrain_CheckedChanged(object sender, EventArgs e)
        {
            if (!IsImportingResults && !IsDDASearch && cbAutoTrain.Checked)
            {
                MessageDlg.Show(WizardForm,
                    PeptideSearchResources.ImportFastaControl_cbAutoTrain_CheckedChanged_Cannot_automatically_train_mProphet_model_since_no_results_files_are_being_imported__Continue_without_automatically_training_an_mProphet_model__or_go_back_and_add_at_least_one_results_file_);
                cbAutoTrain.Checked = false;
            }
        }
    }
}