/*
 * Original author: Matt Chambers <matt.chambers42 .at. gmail.com >
 *
 * Copyright 2021 University of Washington - Seattle, WA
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
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using JetBrains.Annotations;
using pwiz.Common.SystemUtil;
using pwiz.ProteowizardWrapper;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DdaSearch;
using pwiz.Skyline.SettingsUI;
using pwiz.Skyline.UtilUI;

namespace pwiz.Skyline.FileUI.PeptideSearch
{
    public partial class ConverterSettingsControl : UserControl
    {
        private ImportPeptideSearch ImportPeptideSearch { get; set; }

        private const string ESTIMATEBG = @"EstimateBG";
        private Func<FullScanSettingsControl> _fullScanSettingsControlGetter;
        [NotNull] private IDictionary<string, AbstractDdaSearchEngine.Setting> _diaUmpireAdditionalSettings;

        public ConverterSettingsControl(IModifyDocumentContainer documentContainer, ImportPeptideSearch importPeptideSearch, Func<FullScanSettingsControl> fullScanSettingsControlGetter)
        {
            InitializeComponent();
            ImportPeptideSearch = importPeptideSearch;
            _fullScanSettingsControlGetter = fullScanSettingsControlGetter;
            converterTabControl.SelectedTab = null;

            _diaUmpireAdditionalSettings = new Dictionary<string, AbstractDdaSearchEngine.Setting>();

            // The settings of the engine the search settings page chose: for MSFragger, whether the DIA
            // spectra are gas phase fractions. Rows of their own between the description and the DIA-Umpire
            // settings; LayoutPage stacks the rows shown. The control has already auto-scaled, so the pixel
            // literals are scaled here and in LayoutPage.
            _directDiaPanel = new Panel
            {
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Location = new Point(diaUmpireDescriptionPanel.Left, diaUmpireDescriptionPanel.Bottom),
                Size = new Size(diaUmpireDescriptionPanel.Width, DpiUtil.Scale(this, ROW_HEIGHT)),
                Name = @"directDiaPanel"
            };
            _cbGpf = new CheckBox
            {
                AutoSize = true,
                Location = new Point(DpiUtil.Scale(this, 3), DpiUtil.Scale(this, 5)),
                Name = @"cbGpf",
                Text = PeptideSearchResources.ConverterSettingsControl_ConverterSettingsControl_Gas_phase_fractionation,
                UseVisualStyleBackColor = true
            };
            _directDiaPanel.Controls.Add(_cbGpf);

            // For Osprey, the library it searches: one it predicts from the FASTA, with entrapment
            // peptides if asked for, or an existing one. Each label is above its control, so that its
            // translated width moves nothing. LayoutPage places the rows.
            int indent = DpiUtil.Scale(this, 22);
            _rbPredictLibrary = new RadioButton
            {
                AutoSize = true,
                Checked = true,
                Left = _cbGpf.Left,
                Name = @"rbPredictLibrary",
                Text = PeptideSearchResources.ConverterSettingsControl_ConverterSettingsControl_Predict_the_spectral_library_from_the_FASTA,
                UseVisualStyleBackColor = true
            };
            _cbAddEntrapment = new CheckBox
            {
                AutoSize = true,
                Left = _cbGpf.Left + indent,
                Name = @"cbAddEntrapment",
                Text = PeptideSearchResources.ConverterSettingsControl_ConverterSettingsControl_Add_entrapment_peptides_to_the_predicted_library,
                UseVisualStyleBackColor = true
            };
            _lblEntrapmentPercent = new Label
            {
                AutoSize = true,
                Left = _cbGpf.Left + indent * 2,
                Name = @"lblEntrapmentPercent",
                Text = PeptideSearchResources.ConverterSettingsControl_ConverterSettingsControl_Entrapment____of_targets__
            };
            _tbxEntrapmentPercent = new TextBox
            {
                Left = _lblEntrapmentPercent.Left,
                Name = @"tbxEntrapmentPercent",
                Width = DpiUtil.Scale(this, 50)
            };
            _lblEntrapmentInTargetsPercent = new Label
            {
                AutoSize = true,
                Left = _lblEntrapmentPercent.Left,
                Name = @"lblEntrapmentInTargetsPercent",
                Text = PeptideSearchResources.ConverterSettingsControl_ConverterSettingsControl_In_target_proteins____of_targets__
            };
            _tbxEntrapmentInTargetsPercent = new TextBox
            {
                Left = _lblEntrapmentPercent.Left,
                Name = @"tbxEntrapmentInTargetsPercent",
                Width = DpiUtil.Scale(this, 50)
            };
            _rbExistingLibrary = new RadioButton
            {
                AutoSize = true,
                Left = _cbGpf.Left,
                Name = @"rbExistingLibrary",
                Text = PeptideSearchResources.ConverterSettingsControl_ConverterSettingsControl_Search_an_existing_spectral_library_,
                UseVisualStyleBackColor = true
            };
            _btnBrowseLibrary = new Button
            {
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Size = new Size(DpiUtil.Scale(this, 75), DpiUtil.Scale(this, 23)),
                Left = _directDiaPanel.Width - DpiUtil.Scale(this, 78),
                Name = @"btnBrowseLibrary",
                Text = PeptideSearchResources.ConverterSettingsControl_ConverterSettingsControl_Browse,
                UseVisualStyleBackColor = true
            };
            _tbxLibraryPath = new TextBox
            {
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Left = _cbGpf.Left + indent,
                Name = @"tbxLibraryPath"
            };
            // The path fills its row up to the Browse button
            _tbxLibraryPath.Width = _btnBrowseLibrary.Left - DpiUtil.Scale(this, 6) - _tbxLibraryPath.Left;
            _directDiaPanel.Controls.AddRange(new Control[]
            {
                _rbPredictLibrary, _cbAddEntrapment, _lblEntrapmentPercent, _tbxEntrapmentPercent,
                _lblEntrapmentInTargetsPercent, _tbxEntrapmentInTargetsPercent,
                _rbExistingLibrary, _tbxLibraryPath, _btnBrowseLibrary
            });
            toolTip.SetToolTip(_cbAddEntrapment, SettingsUIResources.BuildLibraryDlg_BuildLibraryDlg_Peptides_not_expected_in_the_sample__flagged_as_entrapment_in_the_library_to_measure_the_false_discovery_rate);
            EntrapmentPercentControls.SetToolTips(toolTip, _tbxEntrapmentPercent, _tbxEntrapmentInTargetsPercent);
            EntrapmentPercentControls.LoadSettings(_tbxEntrapmentPercent, _tbxEntrapmentInTargetsPercent);
            _rbPredictLibrary.CheckedChanged += (sender, args) => UpdateEngineControls();
            _cbAddEntrapment.CheckedChanged += (sender, args) => UpdateEngineControls();
            _btnBrowseLibrary.Click += (sender, args) => BrowseExistingLibrary();

            diaUmpireTabPage.Controls.Add(_directDiaPanel);
            // The description panel flows its rows: the description of the engine's workflow first, then
            // the choice of DIA-Umpire and what it does
            diaUmpireDescriptionPanel.Controls.SetChildIndex(label2, 0);
            diaUmpireDescriptionPanel.Controls.SetChildIndex(cbDiaUmpire, 1);
            diaUmpireDescriptionPanel.Controls.SetChildIndex(label1, 2);
            diaUmpireDescriptionPanel.SetFlowBreak(label2, true);
            UpdateEngineControls();

            LoadComboboxEntries();
        }

        private const int ROW_HEIGHT = 30; // In 96-DPI pixels
        private const int LABEL_ROW_HEIGHT = 18; // A label above its control

        private readonly Panel _directDiaPanel;
        private readonly CheckBox _cbGpf;
        private readonly RadioButton _rbPredictLibrary;
        private readonly CheckBox _cbAddEntrapment;
        private readonly Label _lblEntrapmentPercent;
        private readonly TextBox _tbxEntrapmentPercent;
        private readonly Label _lblEntrapmentInTargetsPercent;
        private readonly TextBox _tbxEntrapmentInTargetsPercent;
        private readonly RadioButton _rbExistingLibrary;
        private readonly TextBox _tbxLibraryPath;
        private readonly Button _btnBrowseLibrary;
        private SearchEngine? _engine;
        private string _engineName;

        /// <summary>
        /// True for an engine that searches DIA spectra itself, never through DIA-Umpire.
        /// </summary>
        public static bool SearchesDiaDirectly(SearchEngine engine)
        {
            return engine == SearchEngine.DIANN || engine == SearchEngine.Osprey;
        }

        private bool IsOsprey => _engine == SearchEngine.Osprey;

        /// <summary>
        /// For Osprey, true predicts the library from the FASTA; false searches <see cref="ExistingLibraryPath"/>.
        /// </summary>
        public bool PredictLibrary
        {
            get => _rbPredictLibrary.Checked;
            set
            {
                _rbPredictLibrary.Checked = value;
                _rbExistingLibrary.Checked = !value;
            }
        }

        /// <summary>
        /// The library Osprey searches when it does not predict one.
        /// </summary>
        public string ExistingLibraryPath
        {
            get => _tbxLibraryPath.Text;
            set => _tbxLibraryPath.Text = value;
        }

        private void BrowseExistingLibrary()
        {
            string newPath = EditLibraryDlg.GetLibraryPath(this, ExistingLibraryPath);
            if (newPath != null)
                ExistingLibraryPath = newPath;
        }

        /// <summary>
        /// Whether the library Osprey predicts gets entrapment peptides, shuffled from the FASTA's own
        /// (<c>--entrapment</c>, <c>--entrapment-in-targets</c>), at the percentages the box reveals.
        /// </summary>
        public bool AddEntrapment
        {
            get => _cbAddEntrapment.Checked;
            set => _cbAddEntrapment.Checked = value;
        }

        /// <summary>
        /// The percentage of the targets that get an entrapment peptide on an entrapment protein of
        /// its own, for measuring the true FDR of the search.
        /// </summary>
        public double EntrapmentPercent
        {
            get => EntrapmentPercentControls.GetPercent(_tbxEntrapmentPercent);
            set => EntrapmentPercentControls.SetPercent(_tbxEntrapmentPercent, value);
        }

        /// <summary>
        /// The percentage of the targets that get an entrapment peptide placed on a real target
        /// protein, so the protein-aware scoring is audited too. With <see cref="EntrapmentPercent"/>
        /// the total entrapment added.
        /// </summary>
        public double EntrapmentInTargetsPercent
        {
            get => EntrapmentPercentControls.GetPercent(_tbxEntrapmentInTargetsPercent);
            set => EntrapmentPercentControls.SetPercent(_tbxEntrapmentInTargetsPercent, value);
        }

        /// <summary>Entrapment is added to a library Osprey predicts, not to an existing one.</summary>
        public bool PredictsEntrapment => IsOsprey && PredictLibrary && AddEntrapment;

        /// <summary>
        /// The entrapment percentages must be ones Osprey builds; validated, they are kept as the user's last.
        /// </summary>
        public bool ValidateEntrapment(Form parent)
        {
            if (!PredictsEntrapment)
                return true;
            if (!EntrapmentPercentControls.Validate(parent, _tbxEntrapmentPercent, _tbxEntrapmentInTargetsPercent,
                    out double percent, out double inTargetsPercent))
                return false;
            EntrapmentPercentControls.SaveSettings(percent, inTargetsPercent);
            return true;
        }

        /// <summary>
        /// True for an engine that searches only DDA spectra, so DIA-Umpire always makes pseudo-DDA spectra for it.
        /// </summary>
        public static bool SearchesDdaOnly(SearchEngine engine)
        {
            return engine != SearchEngine.MSFragger && !SearchesDiaDirectly(engine);
        }

        /// <summary>
        /// Shows the settings of the engine the search settings page chose: for an engine that searches only
        /// DDA spectra, DIA-Umpire's, which it always uses; for MSFragger, DIA-Umpire as a choice and, without
        /// it, gas phase fractionation.
        /// </summary>
        public void ShowSettingsFor(SearchEngine engine, string engineName)
        {
            _engine = engine;
            _engineName = engineName;
            UpdateEngineControls();
        }

        /// <summary>
        /// The engine the page shows the settings of, or null before the search settings page chose one.
        /// </summary>
        public SearchEngine? Engine => _engine;

        /// <summary>
        /// True when the DIA files MSFragger searches without DIA-Umpire are gas phase fractions.
        /// </summary>
        public bool IsGpf
        {
            get => OffersGasPhaseFractionation && _cbGpf.Checked;
            set => _cbGpf.Checked = value;
        }

        /// <summary>
        /// What MSFragger searches as the page is set: pseudo-DDA spectra through DIA-Umpire, gas phase
        /// fractions, or DIA spectra.
        /// </summary>
        public MsFraggerSearchEngine.DataType MsFraggerDataType => _msFraggerUsesDiaUmpire
            ? MsFraggerSearchEngine.DataType.dda
            : _cbGpf.Checked ? MsFraggerSearchEngine.DataType.dia_gpf : MsFraggerSearchEngine.DataType.dia;

        // MSFragger searching the DIA spectra directly, which may be gas phase fractions
        private bool OffersGasPhaseFractionation => _engine == SearchEngine.MSFragger && !_msFraggerUsesDiaUmpire;

        // MSFragger's own choice, which the checkbox shows for MSFragger and keeps while an engine of DDA
        // spectra alone has it checked
        private bool _msFraggerUsesDiaUmpire;

        private void UpdateEngineControls()
        {
            var engine = _engine;
            bool isMsFragger = engine == SearchEngine.MSFragger;
            bool usesDiaUmpire = engine.HasValue && !SearchesDiaDirectly(engine.Value);

            if (engine.HasValue)
            {
                label2.Text = isMsFragger
                    ? PeptideSearchResources.ConverterSettingsControl_UpdateEngineControls_MSFragger_searches_the_DIA_spectra_directly__or_the_pseudo_DDA_spectra_DIA_Umpire_converts_them_into_
                    : IsOsprey
                        ? PeptideSearchResources.ConverterSettingsControl_UpdateEngineControls_Osprey_searches_the_DIA_spectra_directly_with_a_spectral_library__one_it_predicts_from_the_FASTA__or_an_existing_library_
                        : string.Format(PeptideSearchResources.ConverterSettingsControl_UpdateEngineControls__0__searches_DDA_spectra__so_DIA_Umpire_converts_the_DIA_spectra_into_pseudo_DDA_spectra_for_it_,
                        _engineName);
            }
            // An engine of DDA spectra alone always goes through DIA-Umpire; MSFragger may
            if (usesDiaUmpire)
            {
                bool check = !isMsFragger || _msFraggerUsesDiaUmpire;
                if (cbDiaUmpire.Checked != check)
                {
                    cbDiaUmpire.Checked = check; // Raises CheckedChanged, which updates the page
                    return;
                }
            }
            cbDiaUmpire.Enabled = isMsFragger;
            cbDiaUmpire.Visible = label1.Visible = usesDiaUmpire;
            // DIA-Umpire's settings show while it is used; without it, MSFragger asks about gas phase fractions
            diaUmpireSettingsPanel.Visible = diaUmpireSettingsPanel.Enabled = UseDiaUmpire;
            _cbGpf.Visible = OffersGasPhaseFractionation;
            // Osprey asks which library it searches, and about entrapment in one it predicts
            bool isOsprey = IsOsprey;
            _rbPredictLibrary.Visible = _rbExistingLibrary.Visible = _cbAddEntrapment.Visible =
                _tbxLibraryPath.Visible = _btnBrowseLibrary.Visible = isOsprey;
            _cbAddEntrapment.Enabled = PredictLibrary;
            _tbxLibraryPath.Enabled = _btnBrowseLibrary.Enabled = !PredictLibrary;
            _lblEntrapmentPercent.Visible = _tbxEntrapmentPercent.Visible =
                _lblEntrapmentInTargetsPercent.Visible = _tbxEntrapmentInTargetsPercent.Visible = PredictsEntrapment;
            LayoutPage();
        }

        /// <summary>
        /// Stacks the rows the engine shows: its description, DIA-Umpire's choice and description (which
        /// the description panel flows), its own rows, then DIA-Umpire's settings. Visible is not used to
        /// choose its own rows, since it is false for every child of a control not yet shown.
        /// </summary>
        private void LayoutPage()
        {
            diaUmpireDescriptionPanel.Height = diaUmpireDescriptionPanel.GetPreferredSize(
                new Size(diaUmpireDescriptionPanel.Width, 0)).Height;

            int rowHeight = DpiUtil.Scale(this, ROW_HEIGHT);
            var rows = new List<Control[]>();
            if (OffersGasPhaseFractionation)
                rows.Add(new Control[] { _cbGpf });
            if (IsOsprey)
            {
                rows.Add(new Control[] { _rbPredictLibrary });
                rows.Add(new Control[] { _cbAddEntrapment });
                if (PredictsEntrapment)
                {
                    rows.Add(new Control[] { _lblEntrapmentPercent });
                    rows.Add(new Control[] { _tbxEntrapmentPercent });
                    rows.Add(new Control[] { _lblEntrapmentInTargetsPercent });
                    rows.Add(new Control[] { _tbxEntrapmentInTargetsPercent });
                }
                rows.Add(new Control[] { _rbExistingLibrary });
                rows.Add(new Control[] { _tbxLibraryPath, _btnBrowseLibrary });
            }
            int top = 0;
            foreach (var row in rows)
            {
                // A label sits close above the control it names
                bool isLabel = row[0] is Label;
                foreach (var control in row)
                    control.Top = top + DpiUtil.Scale(this, control is Button ? 1 : control is TextBox ? 3 : isLabel ? 4 : 5);
                top += isLabel ? DpiUtil.Scale(this, LABEL_ROW_HEIGHT) : rowHeight;
            }
            _directDiaPanel.Top = diaUmpireDescriptionPanel.Bottom;
            _directDiaPanel.Height = top;
            // DIA-Umpire's settings fill the rest of the page, keeping its Additional Settings button at the bottom
            diaUmpireSettingsPanel.SetBounds(diaUmpireSettingsPanel.Left, _directDiaPanel.Bottom, diaUmpireSettingsPanel.Width,
                Math.Max(0, diaUmpireTabPage.Height - _directDiaPanel.Bottom));
        }

        public enum Protocol
        {
            none,
            msconvert,
            dia_umpire
        }

        public Protocol CurrentProtocol
        {
            get
            {
                if (converterTabControl.SelectedTab == diaUmpireTabPage)
                    return Protocol.dia_umpire;
                else if (converterTabControl.SelectedTab == msconvertTabPage)
                    return Protocol.msconvert;
                return Protocol.none;
            }

            set
            {
                InitializeProtocol(value);
            }
        }

        public IDictionary<string, AbstractDdaSearchEngine.Setting> AdditionalSettings
        {
            get
            {
                if (converterTabControl.SelectedTab == diaUmpireTabPage)
                {
                    ApplyVisibleAdditionalSettings();
                    return _diaUmpireAdditionalSettings;
                }
                //else if (converterTabControl.SelectedTab == msconvertTabPage)
                //  return _msconvertAdditionalSettings;
                return null;
            }

            set
            {
                if (converterTabControl.SelectedTab == diaUmpireTabPage)
                    _diaUmpireAdditionalSettings = value;
                //else if (converterTabControl.SelectedTab == msconvertTabPage)
                //  _msconvertAdditionalSettings = value;
            }
        }

        public void InitializeProtocol(Protocol protocol)
        {
            converterTabControl.TabPages.Clear();

            switch (protocol)
            {
                case Protocol.none:
                    break;

                case Protocol.msconvert:
                    converterTabControl.TabPages.Add(msconvertTabPage);
                    break;

                case Protocol.dia_umpire:
                    converterTabControl.TabPages.Add(diaUmpireTabPage);
                    break;
            }

            converterTabControl.SelectedIndex = 0;
            // Keeps the instrument a preset or the user chose, since this runs each time the FASTA page is left
            if (cbInstrumentPreset.SelectedIndex < 0)
                cbInstrumentPreset.SelectedIndex = 0;
        }

        public DdaConverterSettings ConverterSettings
        {
            get { return DdaConverterSettings.GetSettings(this); }
        }

        public class DdaConverterSettings
        {
            public static DdaConverterSettings GetDefault()
            {
                return new DdaConverterSettings();
            }
            public static DdaConverterSettings GetSettings(ConverterSettingsControl control)
            {
                if (control.CurrentProtocol == Protocol.none)
                    return null;
                if (control.CurrentProtocol == Protocol.dia_umpire && !control.UseDiaUmpire)
                    return null;
                return new DdaConverterSettings(control);
            }

            public DdaConverterSettings()
            {
            }

            public DdaConverterSettings(ConverterSettingsControl control)
            {
                Protocol = control.CurrentProtocol;
                if (Protocol == Protocol.dia_umpire)
                {
                    InstrumentPreset = control.InstrumentPreset;
                    NonDefaultAdditionalSettings = control.AdditionalSettings?.Values;
                }
            }

            [Track]
            public Protocol Protocol { get; }
            [Track]
            public DiaUmpire.Config.InstrumentPreset InstrumentPreset { get; }
            [Track(defaultValues:typeof(DefaultValuesNullOrEmpty))]
            public IEnumerable<AbstractDdaSearchEngine.Setting> NonDefaultAdditionalSettings { get; }
        }

        private void LoadComboboxEntries()
        {
            LoadInstrumentPresetEntries();
        }

        private void LoadInstrumentPresetEntries()
        {
            foreach (var name in Enum.GetNames(typeof(DiaUmpire.Config.InstrumentPreset)))
                cbInstrumentPreset.Items.Add(name);
            ComboHelper.AutoSizeDropDown(cbInstrumentPreset);
        }
    
        private Form WizardForm
        {
            get { return FormEx.GetParentForm(this); }
        }
    
        private bool ValidateCombobox(ComboBox comboBox, out string selectedElement)
        {
            selectedElement = "";
            if (comboBox.SelectedItem == null)
                return false;
            selectedElement = comboBox.SelectedItem.ToString();
            return true;
        }
   
        public bool SaveAllSettings()
        {
            bool valid = ValidateEntries();
            if (!valid)
                return false;

            return true;
        }

        private bool ValidateEntries()
        {
            /*string fragmentIons;
            if (!ValidateCombobox(cbInstrumentPreset, out fragmentIons))
            {
                helper.ShowTextBoxError(cbInstrumentPreset, 
                    PeptideSearchResources.DdaSearch_SearchSettingsControl_Fragment_ions_must_be_selected);
                return false;
            }
            ImportPeptideSearch.SearchEngine.SetFragmentIons(fragmentIons);*/
            return true;
        }

        private void btnDiaUmpireAdditionalSettings_Click(object sender, EventArgs e)
        {
            var defaultDiaUmpireSettings = MakeDiaUmpireSettings();
            var allDiaUmpireSettings = MakeDiaUmpireSettings();

            foreach (var param in _diaUmpireAdditionalSettings)
                allDiaUmpireSettings[param.Key].Value = param.Value.Value;

            // only non-default settings are kept in _diaUmpireAdditionalSettings
            _diaUmpireAdditionalSettings = new Dictionary<string, AbstractDdaSearchEngine.Setting>();

            Func<AbstractDdaSearchEngine.Setting, string> valueToString = setting =>
            {
                if (setting.Value is double)
                    return Math.Round((double) setting.Value, 4).ToString(@"F");
                return setting.Value.ToString();
            };

            Action<string, AbstractDdaSearchEngine.Setting> stringToValueIfNonDefault = (value, setting) =>
            {
                if (value.ToString() == valueToString(defaultDiaUmpireSettings[setting.Name]))
                    return;
                _diaUmpireAdditionalSettings[setting.Name] = setting;
                setting.Value = value;
            };

            stringToValueIfNonDefault(EstimateBackground.ToString(), defaultDiaUmpireSettings[ESTIMATEBG]);

            KeyValueGridDlg.Show(this, PeptideSearchResources.SearchSettingsControl_Additional_Settings,
                allDiaUmpireSettings, valueToString, stringToValueIfNonDefault,
                (value, setting) => setting.Validate(value),
                setting => setting.ValidValues);
        }

        /// <summary>
        /// DIA-Umpire's settings for the instrument chosen, each at the instrument's default.
        /// </summary>
        private Dictionary<string, AbstractDdaSearchEngine.Setting> MakeDiaUmpireSettings()
        {
            var settings = new Dictionary<string, AbstractDdaSearchEngine.Setting>();
            var diaUmpireConfig = DiaUmpire.Config.GetDefaultsForInstrument(InstrumentPreset);
            foreach (var param in diaUmpireConfig.Parameters)
            {
                switch (param.Value)
                {
                    case bool b:
                        settings[param.Key] = new AbstractDdaSearchEngine.Setting(param.Key, b);
                        break;
                    case string s:
                        settings[param.Key] = new AbstractDdaSearchEngine.Setting(param.Key, s);
                        break;
                    case int i32:
                        settings[param.Key] = new AbstractDdaSearchEngine.Setting(param.Key, i32);
                        break;
                    case float r32:
                        settings[param.Key] = new AbstractDdaSearchEngine.Setting(param.Key, r32);
                        break;
                    case double r64:
                        settings[param.Key] = new AbstractDdaSearchEngine.Setting(param.Key, r64);
                        break;
                    default:
                        throw new ArgumentOutOfRangeException();
                }
            }
            return settings;
        }

        /// <summary>
        /// The page's choices as a preset of <paramref name="engine"/> keeps them: DIA-Umpire, which an
        /// engine of DDA spectra alone always uses and MSFragger as it chose, its instrument and the
        /// settings changed from the instrument's defaults, and gas phase fractions.
        /// </summary>
        public DiaWorkflowPreset GetDiaWorkflowPreset(SearchEngine engine)
        {
            var changedSettings = _diaUmpireAdditionalSettings.Values
                .Where(setting => setting.Name != ESTIMATEBG)
                .Select(setting => new KeyValuePair<string, string>(setting.Name,
                    Convert.ToString(setting.Value, CultureInfo.InvariantCulture)));
            bool useDiaUmpire = SearchesDdaOnly(engine) || engine == SearchEngine.MSFragger && _msFraggerUsesDiaUmpire;
            return new DiaWorkflowPreset(useDiaUmpire, _cbGpf.Checked, InstrumentPreset, EstimateBackground, changedSettings);
        }

        /// <summary>
        /// Sets the page as a preset of <paramref name="engine"/> keeps it. Only an MSFragger preset sets
        /// MSFragger's choice of DIA-Umpire, since an engine of DDA spectra alone always uses it. A setting
        /// DIA-Umpire no longer has, or a value it does not take, is left out, and DIA-Umpire's settings
        /// stay as they are for a preset that does not use it.
        /// </summary>
        public void ApplyDiaWorkflowPreset(DiaWorkflowPreset preset, SearchEngine engine)
        {
            _cbGpf.Checked = preset.IsGpf;
            if (engine == SearchEngine.MSFragger)
                UseDiaUmpire = preset.UseDiaUmpire;
            if (!preset.UseDiaUmpire)
                return;

            InstrumentPreset = preset.InstrumentPreset;
            EstimateBackground = preset.EstimateBackground;
            var settings = MakeDiaUmpireSettings();
            _diaUmpireAdditionalSettings = new Dictionary<string, AbstractDdaSearchEngine.Setting>();
            foreach (var changedSetting in preset.DiaUmpireSettings)
            {
                string name = changedSetting.Key;
                if (name == null || !settings.TryGetValue(name, out var setting))
                    continue;
                try
                {
                    setting.Value = SearchSettingsPreset.ParseSettingValue(changedSetting.Value, setting.DefaultValue);
                }
                catch (ArgumentException)
                {
                    continue;
                }
                if (!setting.IsDefault)
                    _diaUmpireAdditionalSettings[name] = setting;
            }
        }

        private void UpdateSettingIfNonDefault<T>(IDictionary<string, AbstractDdaSearchEngine.Setting> settingStore,
            string settingName, T newValue, T defaultValue) where T : IEquatable<T>
        {
            if (newValue.Equals(defaultValue))
                return;

            dynamic newValueDynamic = newValue;
            settingStore[settingName] = new AbstractDdaSearchEngine.Setting(settingName, newValueDynamic);
        }

        private void ApplyVisibleAdditionalSettings()
        {
            switch (CurrentProtocol)
            {
                case Protocol.none:
                    break;

                case Protocol.msconvert:
                    break;

                case Protocol.dia_umpire:
                    var diaUmpireConfig = DiaUmpire.Config.GetDefaultsForInstrument(InstrumentPreset);
                    UpdateSettingIfNonDefault(_diaUmpireAdditionalSettings, ESTIMATEBG, EstimateBackground, (bool) diaUmpireConfig.Parameters[ESTIMATEBG]);
                    break;
            }
        }

        /// <summary>
        /// True when DIA-Umpire makes pseudo-DDA spectra for the engine: always for an engine of DDA spectra
        /// alone, never for DIA-NN, and for MSFragger when the user chooses it. Setting it is
        /// MSFragger's choice.
        /// </summary>
        public bool UseDiaUmpire
        {
            get => _engine.HasValue && !SearchesDiaDirectly(_engine.Value) && cbDiaUmpire.Checked;
            set
            {
                _msFraggerUsesDiaUmpire = value;
                UpdateEngineControls();
            }
        }

        public DiaUmpire.Config.InstrumentPreset InstrumentPreset
        {
            get { return (DiaUmpire.Config.InstrumentPreset) cbInstrumentPreset.SelectedIndex; }
            set { cbInstrumentPreset.SelectedIndex = (int) value; }
        }

        public bool EstimateBackground
        {
            get { return cbEstimateBg.Checked; }
            set { cbEstimateBg.Checked = value; }
        }

        public bool UseMzMlSpillFile { get; set; }

        public DiaUmpireDdaConverter GetDiaUmpireConverter()
        {
            var diaUmpireConfig = DiaUmpire.Config.GetDefaultsForInstrument(InstrumentPreset);
            foreach (var kvp in AdditionalSettings)
                diaUmpireConfig.Parameters[kvp.Key] = kvp.Value.Value;
            diaUmpireConfig.UseMzMlSpillFile = UseMzMlSpillFile;

            return new DiaUmpireDdaConverter(ImportPeptideSearch, _fullScanSettingsControlGetter().IsolationScheme, diaUmpireConfig);
        }

        public MsconvertDdaConverter GetDdaConverter()
        {
            return new MsconvertDdaConverter(ImportPeptideSearch);
        }

        public DiaConverter GetDiaConverter()
        {
            return new DiaConverter(ImportPeptideSearch, _fullScanSettingsControlGetter().FullScan.SpectrumFilter);
        }

        public HardklorDdaConverter GetHardklorConverter()
        {
            return new HardklorDdaConverter(ImportPeptideSearch);
        }

        private void cbDiaUmpire_CheckedChanged(object sender, EventArgs e)
        {
            // Only MSFragger offers the choice
            if (_engine == SearchEngine.MSFragger)
                _msFraggerUsesDiaUmpire = cbDiaUmpire.Checked;
            UpdateEngineControls();
        }
    }
}
