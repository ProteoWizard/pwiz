/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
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
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using pwiz.Common.Collections;
using pwiz.Common.SystemUtil;
using pwiz.ProteomeDatabase.API;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Model
{
    /// <summary>
    /// A meaning a column of a transition list can be given for import, such as "Precursor m/z", and the kind
    /// of transition list, of peptides, of molecules or of either, that has columns with that meaning.
    /// </summary>
    public struct TransitionListHeaderDocType : IEquatable<TransitionListHeaderDocType>
    {
        public TransitionListHeaderDocType(string name, SrmDocument.DOCUMENT_TYPE docType)
        {
            Name = name;
            DocType = docType;
        }

        public string Name;
        public SrmDocument.DOCUMENT_TYPE DocType;

        public bool Equals(TransitionListHeaderDocType other)
        {
            return Name == other.Name && DocType == other.DocType;
        }

        public override bool Equals(object obj)
        {
            return obj is TransitionListHeaderDocType other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                return ((Name != null ? Name.GetHashCode() : 0) * 397) ^ (int)DocType;
            }
        }
    }

    /// <summary>
    /// The meanings a column of a transition list can be given for import, by the names a user chooses them by,
    /// and the property of <see cref="ColumnIndices"/> that holds the column with each meaning.
    /// </summary>
    public sealed class TransitionListColumnType
    {
        private readonly Func<string> _getName;
        private readonly PropertyInfo _property;
        private readonly Func<ColumnIndices, List<int>> _getColumnList;

        private TransitionListColumnType(Func<string> getName, string propertyName, Func<ColumnIndices, List<int>> getColumnList = null)
        {
            _getName = getName;
            _property = typeof(ColumnIndices).GetProperty(propertyName);
            _getColumnList = getColumnList;
        }

        /// <summary>The name of the meaning in the language of the user interface.</summary>
        public string Name
        {
            get { return _getName(); }
        }

        /// <summary>The name of the property of <see cref="ColumnIndices"/> that holds the column.</summary>
        public string PropertyName
        {
            get { return _property.Name; }
        }

        /// <summary>The column with this meaning, or -1 for none.</summary>
        public int GetColumn(ColumnIndices columns)
        {
            return (int)_property.GetValue(columns, null);
        }

        public void SetColumn(ColumnIndices columns, int column)
        {
            _property.SetValue(columns, column);
        }

        /// <summary>
        /// The columns with this meaning, for a meaning that several columns of a list of molecules can have,
        /// each making a transition of its own, or null for a meaning only one column can have.
        /// </summary>
        public List<int> GetColumnList(ColumnIndices columns)
        {
            return _getColumnList?.Invoke(columns);
        }

        public static string IgnoreColumnName
        {
            get { return Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Ignore_Column; }
        }

        /// <summary>
        /// Every meaning held in a property of <see cref="ColumnIndices"/>, in the order the columns found in a
        /// transition list are given their meanings: where two meanings were found for one column, the later
        /// one is the one the column gets.
        /// </summary>
        public static readonly ImmutableList<TransitionListColumnType> ALL = ImmutableList.ValueOf(new[]
        {
            new TransitionListColumnType(() => Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Decoy, nameof(ColumnIndices.DecoyColumn)),
            new TransitionListColumnType(() => ModelResources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_iRT, nameof(ColumnIndices.IrtColumn)),
            new TransitionListColumnType(() => Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Label_Type, nameof(ColumnIndices.LabelTypeColumn)),
            new TransitionListColumnType(() => ModelResources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Library_Intensity, nameof(ColumnIndices.LibraryColumn)),
            new TransitionListColumnType(() => ModelResources.ImportTransitionListColumnSelectDlg_GetKnownHeaderTypes_Spectrum_Filter, nameof(ColumnIndices.SpectrumFilterColumn)),
            new TransitionListColumnType(() => Resources.ImportTransitionListColumnSelectDlg_ComboChanged_Molecule_Name, nameof(ColumnIndices.MoleculeNameColumn)),
            new TransitionListColumnType(() => Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Peptide_Modified_Sequence, nameof(ColumnIndices.PeptideColumn)),
            new TransitionListColumnType(() => Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Precursor_m_z, nameof(ColumnIndices.PrecursorColumn)),
            new TransitionListColumnType(() => Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Product_m_z, nameof(ColumnIndices.ProductColumn), columns => columns.ProductMzColumns),
            new TransitionListColumnType(() => Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Protein_Name, nameof(ColumnIndices.ProteinColumn)),
            new TransitionListColumnType(() => ModelResources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Protein_Description, nameof(ColumnIndices.ProteinDescriptionColumn)),
            new TransitionListColumnType(() => Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Fragment_Name, nameof(ColumnIndices.FragmentNameColumn)),
            new TransitionListColumnType(() => Resources.PasteDlg_UpdateMoleculeType_Product_Charge, nameof(ColumnIndices.ProductChargeColumn), columns => columns.ProductChargeColumns),
            new TransitionListColumnType(() => Resources.ImportTransitionListColumnSelectDlg_ComboChanged_Molecule_List_Name, nameof(ColumnIndices.MoleculeListNameColumn)),
            new TransitionListColumnType(() => Resources.PasteDlg_UpdateMoleculeType_Explicit_Retention_Time, nameof(ColumnIndices.ExplicitRetentionTimeColumn)),
            new TransitionListColumnType(() => Resources.PasteDlg_UpdateMoleculeType_Explicit_Retention_Time_Window, nameof(ColumnIndices.ExplicitRetentionTimeWindowColumn)),
            new TransitionListColumnType(() => Resources.PasteDlg_UpdateMoleculeType_S_Lens, nameof(ColumnIndices.SLensColumn)),
            new TransitionListColumnType(() => Resources.PasteDlg_UpdateMoleculeType_Cone_Voltage, nameof(ColumnIndices.ConeVoltageColumn)),
            new TransitionListColumnType(() => Resources.PasteDlg_UpdateMoleculeType_Explicit_Ion_Mobility, nameof(ColumnIndices.ExplicitIonMobilityColumn)),
            new TransitionListColumnType(() => Resources.PasteDlg_UpdateMoleculeType_Explicit_Ion_Mobility_Units, nameof(ColumnIndices.ExplicitIonMobilityUnitsColumn)),
            new TransitionListColumnType(() => Resources.PasteDlg_UpdateMoleculeType_Explicit_Ion_Mobility__msec_, nameof(ColumnIndices.ExplicitDriftTimeColumn)),
            new TransitionListColumnType(() => Resources.PasteDlg_UpdateMoleculeType_Explicit_Ion_Mobility__1_K0_, nameof(ColumnIndices.ExplicitInverseK0Column)),
            new TransitionListColumnType(() => Resources.PasteDlg_UpdateMoleculeType_Explicit_Compensation_Voltage, nameof(ColumnIndices.ExplicitCompensationVoltageColumn)),
            new TransitionListColumnType(() => Resources.PasteDlg_UpdateMoleculeType_Explicit_Ion_Mobility_High_Energy_Offset, nameof(ColumnIndices.ExplicitIonMobilityHighEnergyOffsetColumn)),
            new TransitionListColumnType(() => Resources.PasteDlg_UpdateMoleculeType_Explicit_Collision_Cross_Section__sq_A_, nameof(ColumnIndices.ExplicitCollisionCrossSectionColumn)),
            new TransitionListColumnType(() => Resources.ImportTransitionListColumnSelectDlg_headerList_Molecular_Formula, nameof(ColumnIndices.MolecularFormulaColumn)),
            new TransitionListColumnType(() => Resources.ImportTransitionListColumnSelectDlg_ComboChanged_Explicit_Declustering_Potential, nameof(ColumnIndices.ExplicitDeclusteringPotentialColumn)),
            new TransitionListColumnType(() => Resources.PasteDlg_UpdateMoleculeType_Product_Neutral_Loss, nameof(ColumnIndices.ProductNeutralLossColumn), columns => columns.ProductNeutralLossColumns),
            new TransitionListColumnType(() => Resources.PasteDlg_UpdateMoleculeType_Explicit_Collision_Energy, nameof(ColumnIndices.ExplicitCollisionEnergyColumn)),
            new TransitionListColumnType(() => Resources.PasteDlg_UpdateMoleculeType_Product_Name, nameof(ColumnIndices.ProductNameColumn), columns => columns.ProductNameColumns),
            new TransitionListColumnType(() => Resources.PasteDlg_UpdateMoleculeType_Product_Formula, nameof(ColumnIndices.ProductFormulaColumn), columns => columns.ProductFormulaColumns),
            new TransitionListColumnType(() => Resources.PasteDlg_UpdateMoleculeType_Precursor_Adduct, nameof(ColumnIndices.PrecursorAdductColumn)),
            new TransitionListColumnType(() => Resources.PasteDlg_UpdateMoleculeType_Product_Adduct, nameof(ColumnIndices.ProductAdductColumn), columns => columns.ProductAdductColumns),
            new TransitionListColumnType(() => @"CAS", nameof(ColumnIndices.CASColumn)),
            new TransitionListColumnType(() => @"SMILES", nameof(ColumnIndices.SMILESColumn)),
            new TransitionListColumnType(() => @"HMDB", nameof(ColumnIndices.HMDBColumn)),
            new TransitionListColumnType(() => @"KEGG", nameof(ColumnIndices.KEGGColumn)),
            new TransitionListColumnType(() => @"InChi", nameof(ColumnIndices.InChiColumn)),
            new TransitionListColumnType(() => @"InChiKey", nameof(ColumnIndices.InChiKeyColumn)),
            new TransitionListColumnType(() => Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Precursor_Charge, nameof(ColumnIndices.PrecursorChargeColumn)),
            new TransitionListColumnType(() => Resources.PasteDlg_UpdateMoleculeType_Note, nameof(ColumnIndices.NoteColumn)),
            new TransitionListColumnType(() => Resources.PasteDlg_UpdateMoleculeType_PrecursorNote, nameof(ColumnIndices.PrecursorNoteColumn)),
            new TransitionListColumnType(() => Resources.PasteDlg_UpdateMoleculeType_MoleculeNote, nameof(ColumnIndices.MoleculeNoteColumn)),
            new TransitionListColumnType(() => Resources.PasteDlg_UpdateMoleculeType_MoleculeListNote, nameof(ColumnIndices.MoleculeListNoteColumn)),
        });

        /// <summary>
        /// The meanings in the order a user is offered them, each with the kind of transition list it belongs to.
        /// An assay library names its retention time and ion mobility columns without the word "Explicit".
        /// </summary>
        public static List<TransitionListHeaderDocType> GetKnownHeaderTypes(bool isAssayLibraryImport)
        {
            var explicitVsLibraryColumnHeaders = GetExplicitVsLibraryColumnHeaders();

            TransitionListHeaderDocType CreateKnownHeaderDocType(string hdr, SrmDocument.DOCUMENT_TYPE mode)
            {
                if (isAssayLibraryImport && explicitVsLibraryColumnHeaders.TryGetValue(hdr, out var hdrNonExplicit))
                {
                    return new TransitionListHeaderDocType(hdrNonExplicit, mode);
                }
                return new TransitionListHeaderDocType(hdr, mode);
            }

            return new List<TransitionListHeaderDocType>
            {
                CreateKnownHeaderDocType(Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Ignore_Column,SrmDocument.DOCUMENT_TYPE.mixed),
                CreateKnownHeaderDocType(Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Protein_Name,SrmDocument.DOCUMENT_TYPE.proteomic),
                CreateKnownHeaderDocType(Resources.ImportTransitionListColumnSelectDlg_ComboChanged_Molecule_List_Name,SrmDocument.DOCUMENT_TYPE.small_molecules),
                CreateKnownHeaderDocType(ModelResources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Protein_Description,SrmDocument.DOCUMENT_TYPE.proteomic),
                CreateKnownHeaderDocType(Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Peptide_Modified_Sequence,SrmDocument.DOCUMENT_TYPE.proteomic),
                CreateKnownHeaderDocType(Resources.ImportTransitionListColumnSelectDlg_ComboChanged_Molecule_Name,SrmDocument.DOCUMENT_TYPE.small_molecules),
                CreateKnownHeaderDocType(Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Decoy,SrmDocument.DOCUMENT_TYPE.proteomic),
                CreateKnownHeaderDocType(ModelResources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_iRT,SrmDocument.DOCUMENT_TYPE.mixed),
                CreateKnownHeaderDocType(Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Label_Type,SrmDocument.DOCUMENT_TYPE.mixed),
                CreateKnownHeaderDocType(ModelResources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Library_Intensity,SrmDocument.DOCUMENT_TYPE.mixed),
                CreateKnownHeaderDocType(Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Precursor_m_z,SrmDocument.DOCUMENT_TYPE.mixed),
                CreateKnownHeaderDocType(Resources.ImportTransitionListColumnSelectDlg_headerList_Molecular_Formula,SrmDocument.DOCUMENT_TYPE.small_molecules),
                CreateKnownHeaderDocType(Resources.PasteDlg_UpdateMoleculeType_Precursor_Adduct,SrmDocument.DOCUMENT_TYPE.small_molecules), // This is a derived value for peptides
                CreateKnownHeaderDocType(Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Precursor_Charge,SrmDocument.DOCUMENT_TYPE.small_molecules), // This is a derived value for peptides
                CreateKnownHeaderDocType(Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Product_m_z,SrmDocument.DOCUMENT_TYPE.mixed),
                CreateKnownHeaderDocType(Resources.PasteDlg_UpdateMoleculeType_Product_Formula,SrmDocument.DOCUMENT_TYPE.small_molecules),
                CreateKnownHeaderDocType(Resources.PasteDlg_UpdateMoleculeType_Product_Adduct,SrmDocument.DOCUMENT_TYPE.small_molecules), // This is a derived value for peptides
                CreateKnownHeaderDocType(Resources.PasteDlg_UpdateMoleculeType_Product_Charge,SrmDocument.DOCUMENT_TYPE.small_molecules), // This is a derived value for peptides
                CreateKnownHeaderDocType(Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Fragment_Name,SrmDocument.DOCUMENT_TYPE.proteomic), // e.g. y7 etc
                CreateKnownHeaderDocType(Resources.PasteDlg_UpdateMoleculeType_Product_Name,SrmDocument.DOCUMENT_TYPE.small_molecules), // Could be anything
                CreateKnownHeaderDocType(Resources.PasteDlg_UpdateMoleculeType_Product_Neutral_Loss,SrmDocument.DOCUMENT_TYPE.small_molecules),
                CreateKnownHeaderDocType(Resources.PasteDlg_UpdateMoleculeType_Explicit_Retention_Time,SrmDocument.DOCUMENT_TYPE.mixed),
                CreateKnownHeaderDocType(Resources.PasteDlg_UpdateMoleculeType_Explicit_Retention_Time_Window,SrmDocument.DOCUMENT_TYPE.mixed),
                CreateKnownHeaderDocType(Resources.PasteDlg_UpdateMoleculeType_Explicit_Collision_Energy,SrmDocument.DOCUMENT_TYPE.mixed),
                CreateKnownHeaderDocType(Resources.ImportTransitionListColumnSelectDlg_ComboChanged_Explicit_Declustering_Potential,SrmDocument.DOCUMENT_TYPE.mixed),
                CreateKnownHeaderDocType(Resources.PasteDlg_UpdateMoleculeType_S_Lens, SrmDocument.DOCUMENT_TYPE.mixed),
                CreateKnownHeaderDocType(Resources.PasteDlg_UpdateMoleculeType_Cone_Voltage, SrmDocument.DOCUMENT_TYPE.mixed),
                CreateKnownHeaderDocType(Resources.PasteDlg_UpdateMoleculeType_Explicit_Ion_Mobility,SrmDocument.DOCUMENT_TYPE.mixed),
                CreateKnownHeaderDocType(Resources.PasteDlg_UpdateMoleculeType_Explicit_Ion_Mobility_Units,SrmDocument.DOCUMENT_TYPE.mixed),
                CreateKnownHeaderDocType(Resources.PasteDlg_UpdateMoleculeType_Explicit_Ion_Mobility__msec_, SrmDocument.DOCUMENT_TYPE.mixed),
                CreateKnownHeaderDocType(Resources.PasteDlg_UpdateMoleculeType_Explicit_Ion_Mobility__1_K0_, SrmDocument.DOCUMENT_TYPE.mixed),
                CreateKnownHeaderDocType(Resources.PasteDlg_UpdateMoleculeType_Explicit_Ion_Mobility_High_Energy_Offset,SrmDocument.DOCUMENT_TYPE.mixed),
                CreateKnownHeaderDocType(Resources.PasteDlg_UpdateMoleculeType_Explicit_Collision_Cross_Section__sq_A_,SrmDocument.DOCUMENT_TYPE.mixed),
                CreateKnownHeaderDocType(Resources.PasteDlg_UpdateMoleculeType_Explicit_Compensation_Voltage,SrmDocument.DOCUMENT_TYPE.mixed),
                CreateKnownHeaderDocType(Resources.PasteDlg_UpdateMoleculeType_Note, SrmDocument.DOCUMENT_TYPE.mixed),
                CreateKnownHeaderDocType(Resources.PasteDlg_UpdateMoleculeType_PrecursorNote, SrmDocument.DOCUMENT_TYPE.mixed),
                CreateKnownHeaderDocType(Resources.PasteDlg_UpdateMoleculeType_MoleculeNote, SrmDocument.DOCUMENT_TYPE.small_molecules),
                CreateKnownHeaderDocType(Resources.PasteDlg_UpdateMoleculeType_MoleculeListNote, SrmDocument.DOCUMENT_TYPE.small_molecules),
                CreateKnownHeaderDocType(@"InChiKey", SrmDocument.DOCUMENT_TYPE.small_molecules),
                CreateKnownHeaderDocType(@"CAS", SrmDocument.DOCUMENT_TYPE.small_molecules),
                CreateKnownHeaderDocType(@"HMDB", SrmDocument.DOCUMENT_TYPE.small_molecules),
                CreateKnownHeaderDocType(@"InChi", SrmDocument.DOCUMENT_TYPE.small_molecules),
                CreateKnownHeaderDocType(@"SMILES", SrmDocument.DOCUMENT_TYPE.small_molecules),
                CreateKnownHeaderDocType(@"KEGG", SrmDocument.DOCUMENT_TYPE.small_molecules),
                CreateKnownHeaderDocType(ModelResources.ImportTransitionListColumnSelectDlg_GetKnownHeaderTypes_Spectrum_Filter, SrmDocument.DOCUMENT_TYPE.mixed)
            };
        }

        /// <summary>As <see cref="GetKnownHeaderTypes"/>, with the names in the invariant language, as settings keep them.</summary>
        public static List<TransitionListHeaderDocType> GetKnownHeaderTypesInvariant(bool isAssayLibraryImport)
        {
            return LocalizationHelper.CallWithCulture(CultureInfo.InvariantCulture, () => GetKnownHeaderTypes(isAssayLibraryImport));
        }

        /// <summary>
        /// The names of the retention time and ion mobility meanings, which say "Explicit" for a transition list,
        /// with the names an assay library gives them.
        /// </summary>
        public static Dictionary<string, string> GetExplicitVsLibraryColumnHeaders()
        {
            return new Dictionary<string, string>
            {
                { Resources.PasteDlg_UpdateMoleculeType_Explicit_Retention_Time_Window, Resources.PasteDlg_UpdateMoleculeType_Retention_Time_Window },
                { Resources.PasteDlg_UpdateMoleculeType_Explicit_Retention_Time, Resources.PasteDlg_UpdateMoleculeType_Retention_Time },
                { Resources.PasteDlg_UpdateMoleculeType_Explicit_Collision_Cross_Section__sq_A_, Resources.PasteDlg_UpdateMoleculeType_Collision_Cross_Section__sq_A_ },
                { Resources.PasteDlg_UpdateMoleculeType_Explicit_Ion_Mobility_High_Energy_Offset, Resources.PasteDlg_UpdateMoleculeType_Ion_Mobility_High_Energy_Offset },
                { Resources.PasteDlg_UpdateMoleculeType_Explicit_Compensation_Voltage, Resources.PasteDlg_UpdateMoleculeType_Compensation_Voltage },
                { Resources.PasteDlg_UpdateMoleculeType_Explicit_Ion_Mobility__1_K0_, Resources.PasteDlg_UpdateMoleculeType_Ion_Mobility__1_K0_ },
                { Resources.PasteDlg_UpdateMoleculeType_Explicit_Ion_Mobility__msec_, Resources.PasteDlg_UpdateMoleculeType_Ion_Mobility__msec_ },
                { Resources.PasteDlg_UpdateMoleculeType_Explicit_Ion_Mobility_Units, Resources.PasteDlg_UpdateMoleculeType_Ion_Mobility_Units },
                { Resources.PasteDlg_UpdateMoleculeType_Explicit_Ion_Mobility, Resources.PasteDlg_UpdateMoleculeType_Ion_Mobility }
            };
        }

        /// <summary>
        /// The name in the invariant language of the meaning with the name <paramref name="local"/> in the
        /// language of the user interface, or null when no meaning has that name.
        /// </summary>
        public static string ColumnNameInvariant(string local)
        {
            foreach (var isAssayLibraryImport in new[] { true, false })
            {
                var headerTypesInvariant = GetKnownHeaderTypesInvariant(isAssayLibraryImport);
                var headerTypes = GetKnownHeaderTypes(isAssayLibraryImport);
                var index = headerTypes.FindIndex(s => s.Name.Equals(local));
                if (index < 0)
                {
                    index = headerTypesInvariant.FindIndex(s => s.Name.Equals(local));
                }
                if (index >= 0)
                {
                    return headerTypesInvariant[index].Name;
                }
            }
            return null;
        }
    }

    /// <summary>
    /// The meaning chosen for each column of one transition list before it is imported: what is found in the
    /// list to start with, then what a user chooses. No two columns have the same meaning, except that several
    /// columns of a list of molecules can each hold a product ion. The choices are kept in the
    /// <see cref="ColumnIndices"/> of the importer's row reader, which the import of a list of peptides reads,
    /// and as the names an import of a list of molecules reads.
    /// </summary>
    public sealed class TransitionListColumnSelections
    {
        /// <summary>The most lines of a transition list that are shown, and tried when settings are checked.</summary>
        public const int N_DISPLAY_LINES = 100;

        private readonly SrmDocument _document;
        private readonly IdentityPath _insertPath;
        private readonly bool _isAssayLibraryImport;
        private readonly List<TransitionListHeaderDocType> _knownHeaderTypes;
        private readonly Dictionary<string, string> _explicitVsLibraryColumnHeaders;
        private string[] _columnTypes;
        private bool _isPeptideList;
        // The list as it was before its peptides were associated with proteins, while they are
        private UnassociatedList _unassociated;
        private Dictionary<string, FastaSequence> _proteinAssociations = new Dictionary<string, FastaSequence>();
        // The choices made for the kind of list not chosen, which come back when the user chooses it again
        private List<string> _smallMolColSelections;
        private List<string> _peptideColSelections;

        public TransitionListColumnSelections(MassListImporter importer, SrmDocument document, IdentityPath insertPath, bool isAssayLibraryImport)
        {
            Importer = importer;
            _document = document;
            _insertPath = insertPath;
            _isAssayLibraryImport = isAssayLibraryImport;
            _knownHeaderTypes = TransitionListColumnType.GetKnownHeaderTypes(isAssayLibraryImport);
            _explicitVsLibraryColumnHeaders = TransitionListColumnType.GetExplicitVsLibraryColumnHeaders();
            _columnTypes = Enumerable.Repeat(string.Empty, CountColumns()).ToArray();
            if (importer.InputType == SrmDocument.DOCUMENT_TYPE.proteomic)
                _isPeptideList = true;
            else if (importer.InputType == SrmDocument.DOCUMENT_TYPE.small_molecules)
                _isPeptideList = false;
            else
                _isPeptideList = Settings.Default.TransitionListInsertPeptides;
            SetDetectedColumnTypes();
            IgnoreAllEmptyColumns();
        }

        public MassListImporter Importer { get; }

        public int ColumnCount
        {
            get { return _columnTypes.Length; }
        }

        /// <summary>True when a user changed the meaning of a column.</summary>
        public bool IsChanged { get; private set; }

        /// <summary>The name of the meaning of each column.</summary>
        public IList<string> ColumnTypes
        {
            get { return _columnTypes.ToList(); }
        }

        /// <summary>The names of the meanings a column of the kind of list chosen can have, in the order a user is offered them.</summary>
        public IList<string> AvailableColumnTypes
        {
            get
            {
                return _knownHeaderTypes.Where(header => header.DocType == SrmDocument.DOCUMENT_TYPE.mixed ||
                                                         header.DocType == (_isPeptideList
                                                             ? SrmDocument.DOCUMENT_TYPE.proteomic
                                                             : SrmDocument.DOCUMENT_TYPE.small_molecules))
                    .Select(header => header.Name).ToList();
            }
        }

        /// <summary>
        /// True for a list of peptides, false for a list of molecules. A column whose meaning the kind of list
        /// chosen does not have is ignored, until the other kind is chosen again.
        /// </summary>
        public bool IsPeptideList
        {
            get { return _isPeptideList; }
            set
            {
                if (_isPeptideList == value)
                    return;
                // Only peptides are associated with proteins
                UnassociateProteins();
                var selections = _columnTypes.ToList();
                if (_isPeptideList)
                    _peptideColSelections = selections;
                else
                    _smallMolColSelections = selections;
                _isPeptideList = value;
                var restore = (_isPeptideList ? _peptideColSelections : _smallMolColSelections) ?? selections;
                for (int i = 0; i < restore.Count; i++)
                    SetColumnTypeCore(i, restore[i]);
                IgnoreAllEmptyColumns();
            }
        }

        /// <summary>
        /// Gives a column the meaning a user chose for it. A column that had the meaning is ignored instead.
        /// </summary>
        public void SetColumnType(int column, string columnType)
        {
            if (column < 0 || column >= _columnTypes.Length)
                throw new ArgumentOutOfRangeException(nameof(column));
            if (!AvailableColumnTypes.Contains(columnType))
                throw new ArgumentException(string.Format(@"A column cannot be '{0}'.", columnType));
            if (_columnTypes[column] == columnType)
                return;
            IsChanged = true;
            SetColumnTypeCore(column, columnType);
        }

        /// <summary>
        /// What a list of molecules lacks that an import needs, as the names of the meanings no column has. A
        /// list of peptides needs a peptide, a precursor m/z and a product m/z.
        /// </summary>
        public IList<string> GetMissingEssentialColumns()
        {
            var columns = Importer.RowReader.Indices;
            var missing = new List<string>();
            if (_isPeptideList)
            {
                if (columns.PeptideColumn == -1)
                    missing.Add(Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Peptide_Modified_Sequence);
                if (columns.PrecursorColumn == -1)
                    missing.Add(Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Precursor_m_z);
                if (columns.ProductColumn == -1)
                    missing.Add(Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Product_m_z);
            }
            else
            {
                if (columns.PrecursorAdductColumn == -1 && columns.PrecursorChargeColumn == -1)
                    missing.Add(ModelResources.ImportTransitionListColumnSelectDlg_CheckMoleculeColumns_Precursor_Adduct_and_or_Precursor_Charge);
                if (columns.MolecularFormulaColumn == -1 && columns.PrecursorColumn == -1)
                    missing.Add(ModelResources.ImportTransitionListColumnSelectDlg_CheckMoleculeColumns_Molecular_Formula_and_or_Precursor_m_z);
            }
            return missing;
        }

        /// <summary>
        /// Imports the transition list into the document with the meanings chosen. Returns the document with the
        /// transitions that have no errors added, which is the document itself when none could be added, and
        /// the errors found.
        /// </summary>
        public SrmDocument Import(IProgressMonitor progressMonitor, out IdentityPath selectPath,
            out List<MeasuredRetentionTime> irtPeptides, out List<SpectrumMzInfo> librarySpectra,
            out List<TransitionImportErrorInfo> errorList, out List<PeptideGroupDocNode> peptideGroups)
        {
            bool hasHeaders = Importer.RowReader.Indices.Headers != null;
            var readerType = _isPeptideList ? SrmDocument.DOCUMENT_TYPE.proteomic : SrmDocument.DOCUMENT_TYPE.small_molecules;
            return _document.ImportMassList(Importer.Inputs, Importer, progressMonitor, _insertPath, out selectPath,
                out irtPeptides, out librarySpectra, out errorList, out peptideGroups, true, _columnTypes.ToList(),
                readerType, hasHeaders, IsProteinsAssociated ? _proteinAssociations : new Dictionary<string, FastaSequence>());
        }

        /// <summary>
        /// True when the peptides of the list can be associated with the proteins of the document's background
        /// proteome: a list of peptides, with a peptide column, in a document that has one.
        /// </summary>
        public bool CanAssociateProteins
        {
            get
            {
                return _isPeptideList && !_document.Settings.PeptideSettings.BackgroundProteome.IsNone &&
                       (IsProteinsAssociated || Importer.RowReader.Indices.PeptideColumn != -1);
            }
        }

        /// <summary>True while the peptides of the list are associated with proteins, in a first column of protein names.</summary>
        public bool IsProteinsAssociated
        {
            get { return _unassociated != null; }
        }

        /// <summary>
        /// As Skyline's Associate Proteins check box: puts a Protein Name column first, with the protein of the
        /// background proteome that holds the peptide of each line, a line for each protein a peptide is in,
        /// and a line left out when its peptide is in none, as a paste of peptides does with the user's choices
        /// of what to do with them. A column that already held protein names is then ignored. Returns false,
        /// with nothing changed, when no line would be left.
        /// </summary>
        public bool AssociateProteins(CancellationToken cancellationToken)
        {
            if (IsProteinsAssociated)
                return true;
            var columns = Importer.RowReader.Indices;
            int peptideColumn = columns.PeptideColumn;
            var separator = Importer.Separator;
            var lineFields = Importer.RowReader.Lines.Select(line => line.ParseDsvFields(separator)).ToList();
            var peptides = lineFields.Select(fields => fields.Length > peptideColumn ? fields[peptideColumn] : string.Empty).ToList();
            var stripped = peptides.Distinct().Select(FastaSequence.StripModifications).Where(FastaSequence.IsExSequence).Distinct().ToList();
            var backgroundProteome = _document.Settings.PeptideSettings.BackgroundProteome;
            IDictionary<string, List<Protein>> dictSequenceProteins;
            using (var proteomeDb = backgroundProteome.OpenProteomeDb())
            {
                dictSequenceProteins = proteomeDb.GetDigestion().GetProteinsWithSequences(stripped, cancellationToken);
            }

            var associateHelper = new AssociateProteinsHelper(_document);
            var proteinAssociations = new Dictionary<string, FastaSequence>();
            var lines = new List<string>();
            for (int i = 0; i < lineFields.Count; i++)
            {
                var action = associateHelper.DetermineAssociateAction(null, peptides[i], new HashSet<string>(), false, dictSequenceProteins);
                IEnumerable<string> proteinNames;
                if (action == AssociateProteinsHelper.AssociateAction.all_occurrences)
                    proteinNames = associateHelper.proteinNames;
                else if (action == AssociateProteinsHelper.AssociateAction.first_occurrence)
                    proteinNames = associateHelper.proteinNames.Take(1);
                else if (action == AssociateProteinsHelper.AssociateAction.remove)
                    proteinNames = Array.Empty<string>();
                else
                    proteinNames = new[] { string.Empty };
                foreach (var proteinName in proteinNames)
                {
                    lines.Add(string.Join(separator.ToString(), lineFields[i].Prepend(proteinName)));
                    if (proteinName.Length > 0 && !proteinAssociations.ContainsKey(proteinName))
                    {
                        var fastaSequence = backgroundProteome.GetFastaSequence(proteinName);
                        if (fastaSequence != null)
                            proteinAssociations.Add(proteinName, fastaSequence);
                    }
                }
            }
            if (lines.Count == 0)
                return false;

            _unassociated = new UnassociatedList(Importer.RowReader.Lines, columns.Headers, _columnTypes);
            _proteinAssociations = proteinAssociations;
            var columnTypes = _columnTypes.Select(columnType => columnType == ProteinNameColumn ? TransitionListColumnType.IgnoreColumnName : columnType)
                .Prepend(ProteinNameColumn).ToArray();
            if (columns.Headers != null)
                columns.Headers = columns.Headers.Prepend(ProteinNameColumn).ToArray();
            Importer.RowReader.Lines = lines;
            SetAllColumnTypes(columnTypes);
            return true;
        }

        /// <summary>Takes back <see cref="AssociateProteins"/>: the list and the meanings of its columns as they were.</summary>
        public void UnassociateProteins()
        {
            if (!IsProteinsAssociated)
                return;
            var unassociated = _unassociated;
            _unassociated = null;
            _proteinAssociations = new Dictionary<string, FastaSequence>();
            Importer.RowReader.Indices.Headers = unassociated.Headers;
            Importer.RowReader.Lines = unassociated.Lines;
            SetAllColumnTypes(unassociated.ColumnTypes);
        }

        private static string ProteinNameColumn
        {
            get { return Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Protein_Name; }
        }

        // Gives every column a meaning anew, for a list whose columns have changed
        private void SetAllColumnTypes(IList<string> columnTypes)
        {
            var columns = Importer.RowReader.Indices;
            for (int i = 0; i < Math.Max(_columnTypes.Length, columnTypes.Count); i++)
                columns.ResetDuplicateColumns(i);
            _columnTypes = Enumerable.Repeat(string.Empty, columnTypes.Count).ToArray();
            for (int i = 0; i < columnTypes.Count; i++)
                SetColumnTypeCore(i, columnTypes[i]);
            IgnoreAllEmptyColumns();
        }

        private sealed class UnassociatedList
        {
            public UnassociatedList(IList<string> lines, string[] headers, IList<string> columnTypes)
            {
                Lines = lines;
                Headers = headers;
                ColumnTypes = columnTypes.ToArray();
            }

            public IList<string> Lines { get; }
            public string[] Headers { get; }
            public string[] ColumnTypes { get; }
        }

        /// <summary>
        /// Keeps the meanings chosen, and the headers of the list, in the user's settings, where the next list
        /// with the same headers, or with none and as many columns, finds them.
        /// </summary>
        public void SaveColumnTypes()
        {
            var headers = Importer.RowReader.Indices.Headers;
            if (headers != null && headers.Length > 0)
                Settings.Default.CustomImportTransitionListHeaders = headers.ToList();
            // In the invariant language for best portability
            Settings.Default.CustomImportTransitionListColumnTypesList = _columnTypes.Select(TransitionListColumnType.ColumnNameInvariant).ToList();
        }

        private int CountColumns()
        {
            // The input may have lines with more columns than headers, or more headers than columns
            var lines = Importer.RowReader.Lines;
            int count = 0;
            for (int i = 0; i < Math.Min(lines.Count, N_DISPLAY_LINES); i++)
                count = Math.Max(count, lines[i].ParseDsvFields(Importer.Separator).Length);
            var headers = Importer.RowReader.Indices.Headers;
            if (headers != null)
                count = Math.Max(count, headers.Length);
            return count;
        }

        private void SetDetectedColumnTypes()
        {
            var columns = Importer.RowReader.Indices;
            // It's not unusual to see lines like "744.8 858.39 10 APR.AGLCQTFVYGGCR.y7.light 105 40" where
            // protein, peptide, and label are all stuck together, so that all three lay claim to a single
            // column. In such cases, prioritize peptide.
            columns.PrioritizePeptideColumn();
            var detected = TransitionListColumnType.ALL.Select(columnType => Tuple.Create(columnType.GetColumn(columns), columnType.Name)).ToList();
            foreach (var columnType in TransitionListColumnType.ALL)
            {
                var columnList = columnType.GetColumnList(columns);
                if (columnList != null)
                    detected.AddRange(columnList.Skip(1).Select(column => Tuple.Create(column, columnType.Name)));
            }
            foreach (var columnAndType in detected)
            {
                if (columnAndType.Item1 >= 0 && columnAndType.Item1 < _columnTypes.Length)
                    SetColumnTypeCore(columnAndType.Item1, columnAndType.Item2);
            }

            // The meanings a user chose for the last list are used for one with the same headers, or with no
            // headers and as many columns, when they make a list that can be imported
            var headers = columns.Headers;
            bool sameHeaders = headers != null && headers.SequenceEqual(Settings.Default.CustomImportTransitionListHeaders);
            var savedColumnTypes = Settings.Default.CustomImportTransitionListColumnTypesList;
            if (savedColumnTypes.Count != 0 && (headers == null || sameHeaders) && savedColumnTypes.Count == _columnTypes.Length)
                UseSavedColumnTypesIfValid(savedColumnTypes);
        }

        private void UseSavedColumnTypesIfValid(IList<string> savedColumnTypes)
        {
            var detectedColumnTypes = _columnTypes.ToList();
            // The settings may hold names in the invariant language or in the language they were chosen in
            var headerTypesInvariant = TransitionListColumnType.GetKnownHeaderTypesInvariant(_isAssayLibraryImport);
            for (int i = 0; i < savedColumnTypes.Count; i++)
            {
                string saved = savedColumnTypes[i];
                int index = _knownHeaderTypes.FindIndex(header => header.Name.Equals(saved));
                if (index < 0)
                    index = headerTypesInvariant.FindIndex(header => header.Name.Equals(saved));
                SetColumnTypeCore(i, _knownHeaderTypes[Math.Max(0, index)].Name);
            }
            if (!IsValidColumnTypes())
            {
                for (int i = 0; i < detectedColumnTypes.Count; i++)
                    SetColumnTypeCore(i, detectedColumnTypes[i]);
            }
        }

        // True when the first lines of the list, imported as the kind of list found in it, add anything to the document
        private bool IsValidColumnTypes()
        {
            var savedLines = Importer.RowReader.Lines;
            SrmDocument docImport;
            try
            {
                Importer.RowReader.Lines = savedLines.Take(N_DISPLAY_LINES).ToArray();
                docImport = _document.ImportMassList(Importer.Inputs, Importer, null, _insertPath, out _, out _,
                    out _, out _, out _, false, null, SrmDocument.DOCUMENT_TYPE.none, false);
            }
            finally
            {
                Importer.RowReader.Lines = savedLines;
            }
            return !ReferenceEquals(docImport, _document);
        }

        private void IgnoreAllEmptyColumns()
        {
            for (int i = 0; i < _columnTypes.Length; i++)
            {
                if (_columnTypes[i].Length == 0)
                    _columnTypes[i] = TransitionListColumnType.IgnoreColumnName;
            }
        }

        // Gives a column a meaning, or none when the kind of list chosen does not have the meaning, and keeps
        // the column indices of the row reader in step
        private void SetColumnTypeCore(int column, string columnType)
        {
            if (_isAssayLibraryImport && _explicitVsLibraryColumnHeaders.TryGetValue(columnType, out var nonExplicitName))
                columnType = nonExplicitName;
            if (!AvailableColumnTypes.Contains(columnType))
                columnType = string.Empty;
            _columnTypes[column] = columnType;
            var columns = Importer.RowReader.Indices;
            var type = TransitionListColumnType.ALL.FirstOrDefault(t => Equals(columnType, AssayLibraryName(t.Name)));
            // Whatever the column was, it is no longer
            columns.ResetDuplicateColumns(column);
            if (type == null)
                return;
            var columnList = _isPeptideList ? null : type.GetColumnList(columns);
            if (columnList == null)
            {
                int previousColumn = type.GetColumn(columns);
                if (previousColumn != column && previousColumn >= 0 && previousColumn < _columnTypes.Length)
                {
                    _columnTypes[previousColumn] = TransitionListColumnType.IgnoreColumnName;
                    columns.ResetDuplicateColumns(previousColumn);
                }
                type.SetColumn(columns, column);
            }
            else
            {
                // Kept in order, so that the first is the leftmost column, which the property holds
                if (!columnList.Contains(column))
                {
                    int insertIndex = columnList.FindIndex(index => index > column);
                    if (insertIndex < 0)
                        columnList.Add(column);
                    else
                        columnList.Insert(insertIndex, column);
                }
                type.SetColumn(columns, columnList[0]);
            }
        }

        private string AssayLibraryName(string name)
        {
            return _isAssayLibraryImport && _explicitVsLibraryColumnHeaders.TryGetValue(name, out var nonExplicitName)
                ? nonExplicitName
                : name;
        }
    }
}
