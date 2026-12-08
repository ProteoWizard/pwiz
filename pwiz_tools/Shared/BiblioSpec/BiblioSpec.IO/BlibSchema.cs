// Port of pwiz_tools/BiblioSpec/src/BlibMaker.cpp schema definitions
//
// The cpp BlibMaker::createTables / createTable methods build CREATE TABLE strings inline.
// Here each table is a column enum (BlibColumns.cs) whose attributes give every column its
// type, constraints and the comment BiblioSpec writes after it, and the CREATE TABLE is made
// from the enum, so the code that reads and writes a column names it through the same enum.
//
// The one definition of the schema: the BiblioSpec port's BlibMaker (BlibBuild, BlibFilter),
// Osprey and CarafeSharp all write through BlibWriter with it, and the port's
// SmallMolMetadata.SqlColumns are the small-molecule columns here.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using pwiz.Common.Database;

namespace pwiz.BiblioSpec.IO
{
    /// <summary>
    /// The tables of the BiblioSpec .blib SQLite format, as the current format declares them,
    /// with the version constants, the seed rows and the indexes.
    /// </summary>
    /// <remarks>
    /// Mirrors the C++ <c>BlibMaker.h</c> version macros and the CREATE TABLE strings in
    /// <c>BlibMaker.cpp</c>'s <c>createTables</c> / <c>createTable</c>.
    /// <para>
    /// Schema version is stored in <c>LibInfo.minorVersion</c> (the cpp comment at
    /// BlibMaker.h:50 explains why: the original release shipped without a schema version
    /// field, so minorVersion was repurposed). Major version increments per build are
    /// stored in <c>LibInfo.majorVersion</c>.
    /// </para>
    /// </remarks>
    public static class BlibSchema
    {
        /// <summary>cpp <c>MAJOR_VERSION_CURRENT</c> (BlibMaker.h:52).</summary>
        public const int CurrentMajorVersion = 0;

        /// <summary>cpp <c>MINOR_VERSION_CURRENT</c> - also the schema version (BlibMaker.h:53).</summary>
        public const int CurrentMinorVersion = 11;

        /// <summary>cpp <c>MIN_VERSION_WORKFLOW</c> - schema with SpectrumSourceFile.workflowType.</summary>
        public const int MinVersionWorkflow = 11;

        /// <summary>cpp <c>MIN_VERSION_TIC</c> - schema with RefSpectra.totalIonCurrent.</summary>
        public const int MinVersionTic = 10;

        /// <summary>cpp <c>MIN_VERSION_PROTEINS</c> - schema with Proteins / RefSpectraProteins tables.</summary>
        public const int MinVersionProteins = 9;

        /// <summary>cpp <c>MIN_VERSION_RT_BOUNDS</c> - schema with RefSpectra.startTime / endTime.</summary>
        public const int MinVersionRtBounds = 8;

        /// <summary>cpp <c>MIN_VERSION_PEAK_ANNOT</c> - schema with RefSpectraPeakAnnotations.</summary>
        public const int MinVersionPeakAnnot = 7;

        /// <summary>cpp <c>MIN_VERSION_IMS_UNITS</c> - schema generalising ion mobility to value+type.</summary>
        public const int MinVersionImsUnits = 6;

        /// <summary>cpp <c>MIN_VERSION_SMALL_MOL</c> - schema with small-molecule columns.</summary>
        public const int MinVersionSmallMol = 5;

        /// <summary>cpp <c>MIN_VERSION_CCS</c> - schema with collisionalCrossSectionSqA.</summary>
        public const int MinVersionCcs = 4;

        /// <summary>cpp <c>MIN_VERSION_IMS_HEOFF</c> - schema with ion-mobility high-energy offset.</summary>
        public const int MinVersionImsHeoff = 3;

        /// <summary>cpp <c>MIN_VERSION_IMS</c> - schema with ion mobility column.</summary>
        public const int MinVersionIms = 2;

        /// <summary>
        /// The schema version history, the comment on <see cref="LibInfoColumn.minorVersion"/>, so
        /// the history is preserved with the database.
        /// </summary>
        /// <remarks>
        /// Mirrors cpp <c>version_history_comment</c> (BlibMaker.h:66). Keep in lockstep with
        /// the <c>MinVersion*</c> constants.
        /// </remarks>
        public const string VersionHistoryComment =
            "Schema version number:\n" +
            "Version 11 adds Workflow as a column in SpectrumSourceFile\n" +
            "Version 10 adds TIC as a column\n" +
            "Version 9 adds Proteins and RefSpectraProteins tables\n" +
            "Version 8 adds startTime and endTime\n" +
            "Version 7 adds peak annotations\n" +
            "Version 6 generalized ion mobility to value, high energy offset, and type (currently drift time msec, and inverse reduced ion mobility Vsec/cm2)\n" +
            "Version 5 added small molecule columns\n" +
            "Version 4 added collisional cross section for ion mobility, still supports drift time only\n" +
            "Version 3 added product ion mobility offset information for Waters Mse IMS\n" +
            "Version 2 added ion mobility information";

        // --- tables ----------------------------------------------------------------------------
        // Each table as the current format declares it, from its column enum.

        public static SqliteTableSchema<LibInfoColumn> LibInfoTable { get; } = new SqliteTableSchema<LibInfoColumn>();
        public static SqliteTableSchema<RefSpectraColumn> RefSpectraTable { get; } = new SqliteTableSchema<RefSpectraColumn>();
        public static SqliteTableSchema<ModificationsColumn> ModificationsTable { get; } = new SqliteTableSchema<ModificationsColumn>();
        public static SqliteTableSchema<RefSpectraPeaksColumn> RefSpectraPeaksTable { get; } = new SqliteTableSchema<RefSpectraPeaksColumn>();
        public static SqliteTableSchema<ProteinsColumn> ProteinsTable { get; } = new SqliteTableSchema<ProteinsColumn>();
        public static SqliteTableSchema<RefSpectraProteinsColumn> RefSpectraProteinsTable { get; } = new SqliteTableSchema<RefSpectraProteinsColumn>();
        public static SqliteTableSchema<RefSpectraPeakAnnotationsColumn> RefSpectraPeakAnnotationsTable { get; } = new SqliteTableSchema<RefSpectraPeakAnnotationsColumn>();
        public static SqliteTableSchema<SpectrumSourceFilesColumn> SpectrumSourceFilesTable { get; } = new SqliteTableSchema<SpectrumSourceFilesColumn>();
        public static SqliteTableSchema<ScoreTypesColumn> ScoreTypesTable { get; } = new SqliteTableSchema<ScoreTypesColumn>();
        public static SqliteTableSchema<IonMobilityTypesColumn> IonMobilityTypesTable { get; } = new SqliteTableSchema<IonMobilityTypesColumn>();
        /// <summary>The per-observation table of a non-redundant library; a redundant library has none.</summary>
        public static SqliteTableSchema<RetentionTimesColumn> RetentionTimesTable { get; } = new SqliteTableSchema<RetentionTimesColumn>();
        /// <summary>Optional: the library's key-value metadata (<see cref="BlibMetadata"/>).</summary>
        public static SqliteTableSchema<LibMetadataColumn> LibMetadataTable { get; } = new SqliteTableSchema<LibMetadataColumn>();
        /// <summary>Optional: the decoy and entrapment design of a library that supplies its own decoys.</summary>
        public static SqliteTableSchema<DecoyPairsColumn> DecoyPairsTable { get; } = new SqliteTableSchema<DecoyPairsColumn>();

        /// <summary>
        /// The tables <c>BlibMaker.CreateTables</c> creates in every library, in the same order as
        /// cpp <c>BlibMaker::createTables</c>. Not <see cref="RetentionTimesTable"/>, which a
        /// redundant library lacks, nor the optional tables.
        /// </summary>
        public static IReadOnlyList<SqliteTableSchema> CoreTables { get; } = new SqliteTableSchema[]
        {
            LibInfoTable, RefSpectraTable, ModificationsTable, RefSpectraPeaksTable, ProteinsTable, RefSpectraProteinsTable,
            RefSpectraPeakAnnotationsTable, SpectrumSourceFilesTable, ScoreTypesTable, IonMobilityTypesTable,
        };

        /// <summary>
        /// Every table of the format, the optional ones included, in creation order: what a
        /// writer making a library anew in a file drops first.
        /// </summary>
        public static IReadOnlyList<SqliteTableSchema> AllTables { get; } =
            CoreTables.Concat(new SqliteTableSchema[] { RetentionTimesTable, LibMetadataTable, DecoyPairsTable }).ToList();

        // --- small-molecule columns ---------------------------------------------------------------

        /// <summary>
        /// The small-molecule metadata columns of <c>RefSpectra</c>, in schema order. Matches cpp
        /// <c>SmallMolMetadata::DEFINE_SQL_COLS_AND_COMMENTS</c>; order matters because cpp uses
        /// it for sorting.
        /// </summary>
        public static IReadOnlyList<RefSpectraColumn> SmallMoleculeColumnList { get; } = new[]
        {
            RefSpectraColumn.moleculeName, RefSpectraColumn.chemicalFormula, RefSpectraColumn.precursorAdduct,
            RefSpectraColumn.inchiKey, RefSpectraColumn.otherKeys,
        };

        /// <summary>The small-molecule columns, each with its comment.</summary>
        public static readonly (string Name, string Description)[] SmallMoleculeColumns = SmallMoleculeColumnList
            .Select(column => (column.ToString(), SqliteTableSchema<RefSpectraColumn>.Declaration(column).Comment)).ToArray();

        /// <summary>The small-molecule column names, in schema order.</summary>
        public static IEnumerable<string> SmallMoleculeColumnNames
        {
            get { return SmallMoleculeColumnList.Select(c => c.ToString()); }
        }

        /// <summary>
        /// cpp <c>sql_col_decls()</c> equivalent: the small-molecule column declarations with
        /// comments, one per line.
        /// </summary>
        public static string SmallMoleculeColumnDeclarations()
        {
            var sb = new StringBuilder();
            foreach (var column in SmallMoleculeColumnList)
            {
                var declaration = SqliteTableSchema<RefSpectraColumn>.Declaration(column);
                sb.Append(declaration.Name).Append(' ').Append(declaration.Type).Append(", -- ").Append(declaration.Comment).Append('\n');
            }
            return sb.ToString();
        }

        /// <summary>
        /// cpp <c>sql_col_names_csv()</c> equivalent: leading-comma list of the small-molecule
        /// column names usable after an existing column list (e.g. <c>"id, peptide" + SmallMoleculeColumnNamesCsv()</c>).
        /// </summary>
        public static string SmallMoleculeColumnNamesCsv()
        {
            var sb = new StringBuilder();
            foreach (var column in SmallMoleculeColumnList)
                sb.Append(", ").Append(column);
            return sb.ToString();
        }

        // --- seed rows -----------------------------------------------------------------------------

        /// <summary>
        /// BiblioSpec's <c>ScoreTypes</c> rows, in id order: the score's name and how to read it
        /// (<c>PROBABILITY_THAT_IDENTIFICATION_IS_CORRECT</c>, <c>..._INCORRECT</c> or
        /// <c>NOT_A_PROBABILITY_VALUE</c>). The id is the port's <c>PsmScoreType</c> ordinal and
        /// <c>RefSpectra.scoreType</c>. cpp BlibUtils.cpp:37 and BlibMaker.cpp:441-446.
        /// </summary>
        public static readonly (string ScoreType, string ProbabilityType)[] ScoreTypes =
        {
            ("UNKNOWN", "NOT_A_PROBABILITY_VALUE"),
            ("PERCOLATOR QVALUE", "PROBABILITY_THAT_IDENTIFICATION_IS_INCORRECT"),
            ("PEPTIDE PROPHET SOMETHING", "PROBABILITY_THAT_IDENTIFICATION_IS_CORRECT"),
            ("SPECTRUM MILL", "NOT_A_PROBABILITY_VALUE"),
            ("IDPICKER FDR", "PROBABILITY_THAT_IDENTIFICATION_IS_INCORRECT"),
            ("MASCOT IONS SCORE", "PROBABILITY_THAT_IDENTIFICATION_IS_INCORRECT"),
            ("TANDEM EXPECTATION VALUE", "PROBABILITY_THAT_IDENTIFICATION_IS_INCORRECT"),
            ("PROTEIN PILOT CONFIDENCE", "PROBABILITY_THAT_IDENTIFICATION_IS_CORRECT"),
            ("SCAFFOLD SOMETHING", "PROBABILITY_THAT_IDENTIFICATION_IS_CORRECT"),
            ("WATERS MSE PEPTIDE SCORE", "NOT_A_PROBABILITY_VALUE"),
            ("OMSSA EXPECTATION SCORE", "PROBABILITY_THAT_IDENTIFICATION_IS_INCORRECT"),
            ("PROTEIN PROSPECTOR EXPECTATION SCORE", "PROBABILITY_THAT_IDENTIFICATION_IS_INCORRECT"),
            ("SEQUEST XCORR", "PROBABILITY_THAT_IDENTIFICATION_IS_INCORRECT"),
            ("MAXQUANT SCORE", "PROBABILITY_THAT_IDENTIFICATION_IS_INCORRECT"),
            ("MORPHEUS SCORE", "PROBABILITY_THAT_IDENTIFICATION_IS_INCORRECT"),
            ("MSGF+ SCORE", "PROBABILITY_THAT_IDENTIFICATION_IS_INCORRECT"),
            ("PEAKS CONFIDENCE SCORE", "PROBABILITY_THAT_IDENTIFICATION_IS_INCORRECT"),
            ("BYONIC SCORE", "PROBABILITY_THAT_IDENTIFICATION_IS_INCORRECT"),
            ("PEPTIDE SHAKER CONFIDENCE", "PROBABILITY_THAT_IDENTIFICATION_IS_CORRECT"),
            ("GENERIC Q-VALUE", "PROBABILITY_THAT_IDENTIFICATION_IS_INCORRECT"),
            ("HARDKLOR IDOTP", "PROBABILITY_THAT_IDENTIFICATION_IS_CORRECT"),
        };

        /// <summary>
        /// BiblioSpec's <c>IonMobilityTypes</c> rows, in id order; the id is the port's
        /// <c>IonMobilityType</c> ordinal and <c>RefSpectra.ionMobilityType</c>. cpp
        /// BlibUtils.cpp and BlibMaker.cpp:456-460.
        /// </summary>
        public static readonly string[] IonMobilityTypes =
        {
            "none", "driftTime(msec)", "inverseK0(Vsec/cm^2)", "compensation(V)",
        };

        // --- indexes (emitted at COMMIT, see cpp BlibMaker::commit) -------------------------------

        /// <summary>
        /// BiblioSpec's indexes, each with its name, in the order cpp <c>BlibMaker::commit</c>
        /// creates them (BlibMaker.cpp:312-317); <c>BlibMaker::init</c> drops them by name
        /// before appending to an existing library, to speed up bulk inserts.
        /// </summary>
        public static IReadOnlyList<(string Name, string Statement)> Indexes { get; } = new[]
        {
            Index(@"idxPeptide", RefSpectraTable, RefSpectraColumn.peptideSeq, RefSpectraColumn.precursorCharge),
            Index(@"idxPeptideMod", RefSpectraTable, RefSpectraColumn.peptideModSeq, RefSpectraColumn.precursorCharge),
            Index(@"idxRefIdPeaks", RefSpectraPeaksTable, RefSpectraPeaksColumn.RefSpectraID),
            Index(@"idxRefIdPeakAnnotations", RefSpectraPeakAnnotationsTable, RefSpectraPeakAnnotationsColumn.RefSpectraID),
            Index(@"idxMoleculeName", RefSpectraTable, RefSpectraColumn.moleculeName, RefSpectraColumn.precursorAdduct),
            Index(@"idxInChiKey", RefSpectraTable, RefSpectraColumn.inchiKey, RefSpectraColumn.precursorAdduct),
        };

        /// <summary>The index a reader joining a target to its decoy needs; the primary key serves the other direction.</summary>
        public static (string Name, string Statement) DecoyPairsTargetIndex { get; } =
            Index(@"idx_DecoyPairs_TargetRefSpectraID", DecoyPairsTable, DecoyPairsColumn.TargetRefSpectraID);

        /// <summary>The CREATE INDEX <paramref name="name"/> on <paramref name="columns"/> of <paramref name="table"/>, with its name.</summary>
        public static (string Name, string Statement) Index<TColumn>(string name, SqliteTableSchema<TColumn> table, params TColumn[] columns)
            where TColumn : struct, Enum
        {
            return (name, @"CREATE INDEX " + name + @" ON " + table.Name + @" (" + string.Join(@", ", columns) + @")");
        }

        // --- optional columns (BlibOptionalColumn) ---------------------------------------------
        // Not versioned: adding one does not change CurrentMinorVersion, and readers test for the
        // column instead of the version. Each is written only by a source whose value is known to
        // be experiment-wide (global): DIA-NN's Global.Q.Value and Global.PG.Q.Value, Proteome
        // Discoverer's peptide groups and master proteins, Osprey's experiment-level FDR.

        /// <summary>Global (experiment-wide) precursor q-value.</summary>
        public static readonly BlibOptionalColumn PrecursorQValue = BlibOptionalColumn.Of(RefSpectraColumn.PrecursorQValue);

        /// <summary>Global precursor posterior error probability.</summary>
        public static readonly BlibOptionalColumn PrecursorPep = BlibOptionalColumn.Of(RefSpectraColumn.PrecursorPep);

        /// <summary>Global peptide q-value, from a peptide-level competition: one value per modified sequence.</summary>
        public static readonly BlibOptionalColumn PeptideQValue = BlibOptionalColumn.Of(RefSpectraColumn.PeptideQValue);

        /// <summary>Global peptide posterior error probability.</summary>
        public static readonly BlibOptionalColumn PeptidePep = BlibOptionalColumn.Of(RefSpectraColumn.PeptidePep);

        /// <summary>Global protein-group q-value; a <c>Proteins</c> row with it is a protein group.</summary>
        public static readonly BlibOptionalColumn ProteinQValue = BlibOptionalColumn.Of(ProteinsColumn.QValue);

        /// <summary>Global protein-group posterior error probability.</summary>
        public static readonly BlibOptionalColumn ProteinPep = BlibOptionalColumn.Of(ProteinsColumn.Pep);

        /// <summary>The optional <c>RefSpectra</c> columns, in the order they are written.</summary>
        public static IReadOnlyList<BlibOptionalColumn> OptionalRefSpectraColumns { get; } = new[]
        {
            PrecursorQValue, PrecursorPep, PeptideQValue, PeptidePep,
        };

        /// <summary>The optional <c>Proteins</c> columns, in the order they are written.</summary>
        public static IReadOnlyList<BlibOptionalColumn> OptionalProteinsColumns { get; } = new[]
        {
            ProteinQValue, ProteinPep,
        };

        /// <summary>
        /// The statements that create an empty library and seed it, in the order of
        /// <see cref="CoreTables"/>: the <c>LibInfo</c> row under <paramref name="lsid"/> and
        /// <paramref name="createTime"/> (<see cref="FormatCreateTime"/>), then one
        /// <c>ScoreTypes</c> row per <see cref="ScoreTypes"/> entry and one
        /// <c>IonMobilityTypes</c> row per <see cref="IonMobilityTypes"/> entry, as literal SQL for
        /// a documentation dump (<c>blibbuild -d</c>) or a tool creating a library by hand. The
        /// tables and seeds are the ones <see cref="BlibWriter.CreateSchema"/> writes.
        /// </summary>
        public static IReadOnlyList<string> CreateScript(string lsid, string createTime)
        {
            if (lsid == null)
                throw new ArgumentNullException(nameof(lsid));
            if (createTime == null)
                throw new ArgumentNullException(nameof(createTime));
            var script = new List<string>();
            foreach (var table in CoreTables)
            {
                script.Add(table.CreateStatement());
                if (table == LibInfoTable)
                {
                    // -1 spectra and revision 0: a library not yet counted, as BiblioSpec has always begun one
                    script.Add(string.Format(CultureInfo.InvariantCulture, "INSERT INTO {0} values('{1}','{2}',{3},{4},{5})",
                        LibInfoTable.Name, EscapeApostrophes(lsid), EscapeApostrophes(createTime), -1, CurrentMajorVersion, CurrentMinorVersion));
                }
                else if (table == ScoreTypesTable)
                {
                    for (int i = 0; i < ScoreTypes.Length; i++)
                    {
                        script.Add(string.Format(CultureInfo.InvariantCulture, "INSERT INTO {0}({1}, {2}, {3}) VALUES({4}, '{5}', '{6}')",
                            ScoreTypesTable.Name, ScoreTypesColumn.id, ScoreTypesColumn.scoreType, ScoreTypesColumn.probabilityType,
                            i, ScoreTypes[i].ScoreType, ScoreTypes[i].ProbabilityType));
                    }
                }
                else if (table == IonMobilityTypesTable)
                {
                    for (int i = 0; i < IonMobilityTypes.Length; i++)
                    {
                        script.Add(string.Format(CultureInfo.InvariantCulture, "INSERT INTO {0}({1}, {2}) VALUES({3}, '{4}')",
                            IonMobilityTypesTable.Name, IonMobilityTypesColumn.id, IonMobilityTypesColumn.ionMobilityType, i, IonMobilityTypes[i]));
                    }
                }
            }
            return script;
        }

        /// <summary>A text value as a SQL literal's body: each apostrophe doubled.</summary>
        private static string EscapeApostrophes(string value)
        {
            return value.Replace("'", "''");
        }

        // --- LibInfo values ----------------------------------------------------------------------

        /// <summary>The LSID of a non-redundant library named <paramref name="libraryName"/>, as BiblioSpec writes it.</summary>
        public static string NonRedundantLsid(string libraryName)
        {
            return "urn:lsid:proteome.gs.washington.edu:spectral_library:bibliospec:nr:" + libraryName;
        }

        /// <summary>
        /// <paramref name="time"/> in ctime() format, as <c>LibInfo.createTime</c> holds it:
        /// <c>Thu Nov  3 17:02:18 2017</c>, with the day of the month space-padded.
        /// </summary>
        public static string FormatCreateTime(DateTime time)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:ddd} {0:MMM} {1,2} {0:HH:mm:ss yyyy}", time, time.Day);
        }
    }
}
