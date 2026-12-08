/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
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

using pwiz.Common.Database;

// The member names are the column names of every .blib BiblioSpec, Skyline, Osprey and
// CarafeSharp have written, in the case BiblioSpec gave them: never rename one.
// ReSharper disable InconsistentNaming
namespace pwiz.BiblioSpec.IO
{
    [SqliteTable(@"LibInfo", Comment = @"gives top level information about library, including whether it is redundant or non-redundant (nr). Redundant libraries may have more than one spectrum per precursor.")]
    public enum LibInfoColumn
    {
        [SqliteColumn(@"TEXT", Comment = @"LSID of form urn:lsid:<authority>:spectral_library:bibliospec:<type:redundant|nr>:<library name> e.g. urn:lsid:proteome.gs.washington.edu:spectral_library:bibliospec:redundant:byonic.blib")] libLSID,
        [SqliteColumn(@"TEXT", Comment = @"local creation time in ctime() format e.g. Thu Nov 16 17:02:18 2017")] createTime,
        [SqliteColumn(@"INTEGER", Comment = @"number of spectra in this library (-1 means not yet counted)")] numSpecs,
        [SqliteColumn(@"INTEGER", Comment = @"revision number for this library (count starts at 1)")] majorVersion,
        [SqliteColumn(@"INTEGER", Comment = BlibSchema.VersionHistoryComment)] minorVersion,
    }

    /// <summary>
    /// One spectrum. The small-molecule columns are <see cref="BlibSchema.SmallMoleculeColumns"/>;
    /// the optional ones are <see cref="BlibSchema.OptionalRefSpectraColumns"/>, added only by a
    /// writer with experiment-wide values for them; the replaced ones are the ion mobility
    /// columns of the schemas before <see cref="BlibSchema.MinVersionImsUnits"/>.
    /// </summary>
    [SqliteTable(@"RefSpectra", Comment = @"spectrum metadata - actual mz/intensity pairs in RefSpectraPeaks")]
    public enum RefSpectraColumn
    {
        [SqliteColumn(@"INTEGER", PrimaryKey = true, AutoIncrement = true, NotNull = true, Comment = @"lookup key for RefSpectraPeaks")] id,
        [SqliteColumn(@"VARCHAR(150)", Comment = @"unmodified peptide sequence, can be left blank for small molecule use")] peptideSeq,
        [SqliteColumn(@"REAL", Comment = @"mz of the precursor that produced this spectrum")] precursorMZ,
        [SqliteColumn(@"INTEGER", Comment = @"should agree with adduct if provided")] precursorCharge,
        [SqliteColumn(@"VARCHAR(200)", Comment = @"modified peptide sequence, can be left blank for small molecule use")] peptideModSeq,
        [SqliteColumn(@"CHAR(1)", Comment = @"position of peptide in its parent protein (can be left blank)")] prevAA,
        [SqliteColumn(@"CHAR(1)", Comment = @"position of peptide in its parent protein (can be left blank)")] nextAA,
        [SqliteColumn(@"INTEGER", Comment = @"number of copies this spectrum was chosen from if it is in a filtered library")] copies,
        [SqliteColumn(@"INTEGER", Comment = @"number of peaks, should agree with corresponding entry in RefSpectraPeaks")] numPeaks,
        [SqliteColumn(@"REAL", Comment = @"ion mobility value, if known (see ionMobilityType for units)")] ionMobility,
        [SqliteColumn(@"REAL", Comment = @"precursor CCS in square Angstroms for ion mobility, if known")] collisionalCrossSectionSqA,
        [SqliteColumn(@"REAL", Comment = @"ion mobility value increment for fragments (see ionMobilityType for units)")] ionMobilityHighEnergyOffset,
        [SqliteColumn(@"TINYINT", Comment = @"ion mobility units (required if ionMobility is used, see IonMobilityTypes table for key)")] ionMobilityType,
        [SqliteColumn(@"REAL", Comment = @"chromatographic retention time in minutes, if known")] retentionTime,
        [SqliteColumn(@"REAL", Comment = @"start retention time in minutes, if known")] startTime,
        [SqliteColumn(@"REAL", Comment = @"end retention time in minutes, if known")] endTime,
        [SqliteColumn(@"REAL", Comment = @"total ion current of spectrum")] totalIonCurrent,
        [SqliteColumn(@"VARCHAR(128)", Comment = @"precursor molecule's name (not needed for peptides)")] moleculeName,
        [SqliteColumn(@"VARCHAR(128)", Comment = @"precursor molecule's neutral formula, may include value for unexplained mass e.g. H84C44N12O13[+3.3122] (not needed for peptides)")] chemicalFormula,
        [SqliteColumn(@"VARCHAR(128)", Comment = @"ionizing adduct e.g. [M+Na], [2M-H2O+2H] etc (not needed for peptides)")] precursorAdduct,
        [SqliteColumn(@"VARCHAR(128)", Comment = @"molecular identifier for structure retrieval (not needed for peptides)")] inchiKey,
        [SqliteColumn(@"VARCHAR(128)", Comment = @"alternative molecular identifiers for structure retrieval, tab separated name:value pairs e.g. cas:58-08-2\thmdb:01847 (not needed for peptides)")] otherKeys,
        [SqliteColumn(@"INTEGER", Comment = @"index into SpectrumSourceFiles table for source file information")] fileID,
        [SqliteColumn(@"VARCHAR(256)", Comment = @"original spectrum label, id, or description in source file")] SpecIDinFile,
        [SqliteColumn(@"REAL", Comment = @"spectrum score, typically a probability score (see scoreType)")] score,
        [SqliteColumn(@"TINYINT", Comment = @"spectrum score type, see ScoreTypes table for meaning")] scoreType,

        [SqliteColumn(@"REAL", Optional = true, Comment = @"global (experiment-wide) precursor q-value")] PrecursorQValue,
        [SqliteColumn(@"REAL", Optional = true, Comment = @"global precursor posterior error probability")] PrecursorPep,
        [SqliteColumn(@"REAL", Optional = true, Comment = @"global peptide q-value, from a peptide-level competition: one value per modified sequence")] PeptideQValue,
        [SqliteColumn(@"REAL", Optional = true, Comment = @"global peptide posterior error probability")] PeptidePep,

        [SqliteColumn(@"REAL", ReplacedBy = nameof(ionMobility), Comment = @"drift time in msec, schemas 4 and 5")] driftTimeMsec,
        [SqliteColumn(@"REAL", ReplacedBy = nameof(ionMobility), Comment = @"drift time or CCS, told apart by ionMobilityType, schemas 2 and 3")] ionMobilityValue,
        [SqliteColumn(@"REAL", ReplacedBy = nameof(ionMobilityHighEnergyOffset))] driftTimeHighEnergyOffsetMsec,
        [SqliteColumn(@"REAL", ReplacedBy = nameof(ionMobilityHighEnergyOffset))] ionMobilityHighEnergyDriftTimeOffsetMsec,
    }

    [SqliteTable(@"Modifications", Comment = @"modification masses and positions (peptide use only)")]
    public enum ModificationsColumn
    {
        [SqliteColumn(@"INTEGER", PrimaryKey = true, AutoIncrement = true, NotNull = true)] id,
        [SqliteColumn(@"INTEGER", Comment = @"the RefSpectra in which this modification occurs")] RefSpectraID,
        [SqliteColumn(@"INTEGER", Comment = @"position of the modified AA in the peptide (1-based)")] position,
        [SqliteColumn(@"REAL", Comment = @"incremental mass of the modification")] mass,
    }

    [SqliteTable(@"RefSpectraPeaks", Comment = @"mz and intensity values")]
    public enum RefSpectraPeaksColumn
    {
        [SqliteColumn(@"INTEGER", Comment = @"ID of the RefSpectra containing these peaks")] RefSpectraID,
        [SqliteColumn(@"BLOB", Comment = @"mz values encoded as little-endian 64 bit doubles, length is determined by the numPeaks value in the corresponding RefSpectra. Usually zlib-compressed if compressed size is less than original size.")] peakMZ,
        [SqliteColumn(@"BLOB", Comment = @"intensity values encoded as little-endian 32 bit floats, length is determined by the numPeaks value in the corresponding RefSpectra. Usually zlib-compressed if compressed size is less than original size.")] peakIntensity,
    }

    /// <summary>A protein, or a protein group as its accessions joined by semicolons; the optional columns are <see cref="BlibSchema.OptionalProteinsColumns"/>.</summary>
    [SqliteTable(@"Proteins", Comment = @"protein information for RefSpectra.")]
    public enum ProteinsColumn
    {
        [SqliteColumn(@"INTEGER", PrimaryKey = true, AutoIncrement = true, NotNull = true)] id,
        [SqliteColumn(@"VARCHAR(200)", Comment = @"protein accession number")] accession,

        [SqliteColumn(@"REAL", Optional = true, Comment = @"global protein-group q-value; a row with it is a protein group")] QValue,
        [SqliteColumn(@"REAL", Optional = true, Comment = @"global protein-group posterior error probability")] Pep,
    }

    [SqliteTable(@"RefSpectraProteins", Comment = @"mapping of proteins between RefSpectra and Proteins tables.")]
    public enum RefSpectraProteinsColumn
    {
        [SqliteColumn(@"INTEGER", NotNull = true, Comment = @"the RefSpectra being mapped to a protein")] RefSpectraId,
        [SqliteColumn(@"INTEGER", NotNull = true, Comment = @"the Protein for the RefSpectra")] ProteinId,
    }

    [SqliteTable(@"RefSpectraPeakAnnotations", Comment = @"optional annotations for peaks in RefSpectra. There may be more than one annotation per peak, and not every peak in a RefSpectra has to be annotated.")]
    public enum RefSpectraPeakAnnotationsColumn
    {
        [SqliteColumn(@"INTEGER", PrimaryKey = true, AutoIncrement = true, NotNull = true)] id,
        [SqliteColumn(@"INTEGER", NotNull = true, Comment = @"the RefSpectra containing the peak being annotated")] RefSpectraID,
        [SqliteColumn(@"INTEGER", NotNull = true, Comment = @"index into the mz/intensity list for the RefSpectra")] peakIndex,
        [SqliteColumn(@"VARCHAR(256)", Comment = @"fragment molecule name")] name,
        [SqliteColumn(@"VARCHAR(256)", Comment = @"fragment neutral chemical formula")] formula,
        [SqliteColumn(@"VARCHAR(256)", Comment = @"fragment molecular identifier for structure retrieval")] inchiKey,
        [SqliteColumn(@"VARCHAR(256)", Comment = @"alternative molecular identifiers for fragment structure retrieval, tab separated e.g. cas:58-08-2\thmdb:01847")] otherKeys,
        [SqliteColumn(@"INTEGER", Comment = @"integer charge value, must agree with fragment adduct")] charge,
        [SqliteColumn(@"VARCHAR(256)", Comment = @"fragment adduct description, can include neutral loss e.g. [M+H] or [M-H2O+]")] adduct,
        [SqliteColumn(@"VARCHAR(256)", Comment = @"freetext comment")] comment,
        [SqliteColumn(@"REAL", NotNull = true, Comment = @"calculated mz, should agree with formula and adduct if any")] mzTheoretical,
        [SqliteColumn(@"REAL", NotNull = true, Comment = @"actual measured mz, should agree with the indexed mz found in the RefSpectra")] mzObserved,
    }

    [SqliteTable(@"SpectrumSourceFiles", Comment = @"information about the file or files from which this spectral library was derived")]
    public enum SpectrumSourceFilesColumn
    {
        [SqliteColumn(@"INTEGER", PrimaryKey = true, AutoIncrement = true, NotNull = true)] id,
        [SqliteColumn(@"VARCHAR(512)", Comment = @"source spectrum file; same as idFilename if embedded spectra were used, otherwise the path to the external spectrum file (mzML/mzXML)")] fileName,
        [SqliteColumn(@"VARCHAR(512)", Comment = @"identification file, typically some kind of search tool output")] idFileName,
        [SqliteColumn(@"REAL", Comment = @"filter threshold used when converting the source file to a BiblioSpec library. See RefSpectra scoreType field for information about the type of cutoff.")] cutoffScore,
        [SqliteColumn(@"TINYINT", Comment = @"0 for DDA, 1 for DIA")] workflowType,
    }

    /// <summary>The score types; the rows every library is seeded with are <see cref="BlibSchema.ScoreTypes"/>.</summary>
    [SqliteTable(@"ScoreTypes", Comment = @"information about the various kinds of cutoff scores understood by BiblioSpec")]
    public enum ScoreTypesColumn
    {
        [SqliteColumn(@"INTEGER", PrimaryKey = true, Comment = @"as used in scoreType field of RefSpectra")] id,
        [SqliteColumn(@"VARCHAR(128)", Comment = @"name of the score type")] scoreType,
        [SqliteColumn(@"VARCHAR(128)", Comment = @"detail about the cutoff logic used by each score type, PROBABILITY_THAT_IDENTIFICATION_IS_CORRECT, PROBABILITY_THAT_IDENTIFICATION_IS_INCORRECT, or NOT_A_PROBABILITY_VALUE")] probabilityType,
    }

    /// <summary>The ion mobility units; the rows every library is seeded with are <see cref="BlibSchema.IonMobilityTypes"/>.</summary>
    [SqliteTable(@"IonMobilityTypes", Comment = @"table of known ion mobility units")]
    public enum IonMobilityTypesColumn
    {
        [SqliteColumn(@"INTEGER", PrimaryKey = true, Comment = @"as used in ionMobilityType field of RefSpectra")] id,
        [SqliteColumn(@"VARCHAR(128)", Comment = @"text description of ion mobility units")] ionMobilityType,
    }

    /// <summary>
    /// The observations of a non-redundant library's spectra, one per spectrum of the redundant
    /// library it was filtered from; a redundant library has no such table. The replaced columns
    /// are those of <see cref="RefSpectraColumn"/>.
    /// </summary>
    [SqliteTable(@"RetentionTimes")]
    public enum RetentionTimesColumn
    {
        [SqliteColumn(@"INTEGER", References = typeof(RefSpectraColumn))] RefSpectraID,
        [SqliteColumn(@"INTEGER")] RedundantRefSpectraID,
        [SqliteColumn(@"INTEGER")] SpectrumSourceID,
        [SqliteColumn(@"REAL")] ionMobility,
        [SqliteColumn(@"REAL")] collisionalCrossSectionSqA,
        [SqliteColumn(@"REAL")] ionMobilityHighEnergyOffset,
        [SqliteColumn(@"TINYINT")] ionMobilityType,
        [SqliteColumn(@"REAL")] retentionTime,
        [SqliteColumn(@"REAL")] startTime,
        [SqliteColumn(@"REAL")] endTime,
        [SqliteColumn(@"REAL")] score,
        [SqliteColumn(@"INTEGER")] bestSpectrum,

        [SqliteColumn(@"REAL", ReplacedBy = nameof(ionMobility))] driftTimeMsec,
        [SqliteColumn(@"REAL", ReplacedBy = nameof(ionMobility))] ionMobilityValue,
        [SqliteColumn(@"REAL", ReplacedBy = nameof(ionMobilityHighEnergyOffset))] driftTimeHighEnergyOffsetMsec,
        [SqliteColumn(@"REAL", ReplacedBy = nameof(ionMobilityHighEnergyOffset))] ionMobilityHighEnergyDriftTimeOffsetMsec,
    }

    /// <summary>
    /// Optional: single-row text values about the library as a whole (<see cref="BlibMetadata"/>),
    /// under keys namespaced by the writing tool. A reader tests for the table, not the schema
    /// version.
    /// </summary>
    [SqliteTable(@"LibMetadata")]
    public enum LibMetadataColumn
    {
        [SqliteColumn(@"TEXT", PrimaryKey = true)] key,
        [SqliteColumn(@"TEXT")] value,
    }

    /// <summary>
    /// Optional: the decoy and entrapment design of a library that supplies its own decoys, one
    /// row per spectrum in the design (see <see cref="BlibDecoyPair"/>).
    /// </summary>
    [SqliteTable(@"DecoyPairs")]
    public enum DecoyPairsColumn
    {
        [SqliteColumn(@"INTEGER", NotNull = true, PrimaryKey = true)] RefSpectraID,
        [SqliteColumn(@"INTEGER", NotNull = true)] IsDecoy,
        [SqliteColumn(@"INTEGER", NotNull = true)] IsEntrapment,
        [SqliteColumn(@"INTEGER", NotNull = true)] PairingID,
        [SqliteColumn(@"INTEGER", References = typeof(RefSpectraColumn))] TargetRefSpectraID,
        [SqliteColumn(@"TEXT")] Method,
    }
}
