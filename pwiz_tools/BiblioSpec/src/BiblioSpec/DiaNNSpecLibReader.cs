// Port of pwiz_tools/BiblioSpec/src/DiaNNSpecLibReader.{h,cpp}.
//
// DIA-NN ".speclib" is a custom little-endian binary serialization written by
// Vadim Demichev's diann.cpp. The format is:
//
//   header:
//     int32 version-or-genDecoys  (if value >= 0 it is gen_decoys and version=0,
//                                  else version<0 and the next int32 is gen_decoys)
//     [int32 gen_decoys if version<0]
//     int32 gen_charges
//     int32 infer_proteotypicity
//     string name           (length-prefixed: int32 byte-count + bytes)
//     string fasta_names
//     array<Isoform> proteins
//     array<PG>      protein_ids
//     strings        precursors      (vector<string>)
//     strings        names
//     strings        genes
//     double         iRT_min
//     double         iRT_max
//     array<Entry>   entries         (entries.size()==precursors.size())
//     [vector<int>   elution_groups] (if version <= -1 and bytes remain)
//
// Each Entry holds:
//     Peptide target
//     int32 has-decoy flag, optional decoy Peptide
//     int32 entry_flags
//     int32 proteotypic
//     int32 pid_index
//     string name           (precursor id)
//     [if version <= -3: float pg_qvalue, float ptm_qvalue, float site_conf]
//
// Each Peptide holds:
//     int32 index, charge, length
//     float mz, iRT, sRT
//     [if version <= -2: float lib_qvalue, iIM, sIM]
//     vector<Product> fragments        (Product = {float mz, float height, int8 charge,type,index,loss})
//
// "vector<T>" uses int32 length + raw bytes for POD; strings use int32 length + bytes;
// "array<T>" uses int32 length + per-element T.read(in, version).
//
// After loading the binary library, the reader looks for a sibling DIA-NN report
// (TSV or Parquet) sharing a leading filename prefix and matching the report's
// required headers ("Run", "File.Name", "Protein.Group", "Precursor.Id",
// "Global.Q.Value", "Q.Value", "RT", "RT.Start", "RT.Stop", "IM"). Best-PSM
// selection and the RetentionTimes table population happen at TSV read time.
//
// Notes on the C# port vs cpp:
//   - The DiaNN reader is one of two BiblioSpec readers that builds a non-redundant
//     library directly (cpp <c>NonRedundantPSM</c>); a custom <c>RetentionTimes</c>
//     SQLite table is created up-front and populated row-by-row from the report.
//   - Parquet sibling files are NOT supported in this port (no Apache Arrow
//     dependency). Speclibs that need a .parquet report throw a clear error.
//   - Modifications are resolved via the C# Unimod port (Pwiz.Data.Common.Unimod)
//     for "(UniMod:N)" tags; non-UniMod bracketed deltas are parsed as numbers.

using System.Globalization;
using System.Text;
using Pwiz.Data.Common.Cv;
using Pwiz.Data.Common.Unimod;
using Pwiz.Util.Chemistry;

using pwiz.BiblioSpec.IO;

namespace Pwiz.Tools.BiblioSpec;

/// <summary>
/// Parses DIA-NN <c>.speclib</c> binary library files and their companion DIA-NN report TSVs.
/// </summary>
/// <remarks>
/// <para>Port of <c>BiblioSpec::DiaNNSpecLibReader</c> at
/// <c>pwiz_tools/BiblioSpec/src/DiaNNSpecLibReader.{h,cpp}</c>.</para>
/// <para>The cpp reader implements <see cref="ISpecFileReader"/> directly (peaks come
/// off each speclib entry, not an external file). The C# port mirrors that by setting
/// <see cref="BuildParser.SpecReader"/> to an inner <see cref="DiaNNSpecLibSpecReader"/>
/// that pulls peaks straight off the parsed entry.</para>
/// </remarks>
public sealed class DiaNNSpecLibReader : BuildParser
{
    // cpp parity: DiaNNSpecLibReader.cpp:34 — earliest format version this reader understands.
    // Lower (more negative) values are NEWER. The cpp logic supports up to and including -3.
    private const int LatestSupportedVersion = -3;

    // Optional report column: the global protein-group q-value, written to Proteins.QValue.
    private const string GlobalPgQValueColumn = "Global.PG.Q.Value";

    // cpp parity: DiaNNSpecLibReader.cpp:274 — entry flag bits. Only fFromFasta is referenced by
    // the cpp parseFile but we keep all three names for parity with the cpp source.
    [Flags]
    internal enum EntryFlags
    {
        None = 0,
        FromFasta = 1 << 0,
        // cpp values for reference (unused by parseFile):
        // PredictedSpectrum = 1 << 1,
        // PredictedRT = 1 << 2,
    }

    private readonly string _specLibFile;
    private readonly Library _specLib = new();
    // The RefSpectra id each speclib entry's spectrum was written under, by its index.
    private readonly Dictionary<int, int> _refSpectraIdBySpecIndex = new();
    private IonMobilityType _ionMobilityType = IonMobilityType.None;
    private int _missingFromSpeclibCount;

    /// <summary>A Spectronaut report export: one uncompressed zip holding both of its parquet
    /// files, rather than the loose pair. See <see cref="StoredZipArchive"/>.</summary>
    public const string SnReportExtension = ".sn-report.zip";

    /// <summary>Entry-name suffixes Spectronaut gives the two parquet files it exports.</summary>
    private const string SpectronautLibrarySuffix = ".lib.parquet";
    private const string SpectronautResultsSuffix = ".search.parquet";

    private static bool IsSnReport(string path) =>
        path.EndsWith(SnReportExtension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Error for a report export missing one of the two parquet files it must hold.</summary>
    private BlibException MissingEntry(string suffix) =>
        new(true, $"'{_specLibFile}' has no *{suffix} entry; a Spectronaut report export must " +
                  "hold both its library and its search parquet file.");

    /// <summary>Returns true if <paramref name="path"/> is a DIA-NN spectral library —
    /// either the legacy binary <c>.speclib</c> or a <c>.parquet</c> file (DIA-NN v2+
    /// <c>report-lib.parquet</c>, loaded directly via
    /// <see cref="LoadSpecLibFromParquet"/>) - or a Spectronaut <c>.sn-report.zip</c>.
    /// cpp parity: BlibBuild.cpp:199 (PR #4189).</summary>
    public static bool AcceptsExtension(string path) =>
        path.EndsWith(".speclib", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".parquet", StringComparison.OrdinalIgnoreCase)
        || IsSnReport(path);

    /// <summary>
    /// Construct a DiaNNSpecLibReader bound to <paramref name="maker"/> and the speclib file at
    /// <paramref name="specLibFile"/>.
    /// </summary>
    /// <remarks>cpp parity: DiaNNSpecLibReader.cpp:954.</remarks>
    public DiaNNSpecLibReader(BlibBuilder maker, string specLibFile, ProgressIndicator? parentProgress)
        : base(maker, specLibFile, parentProgress)
    {
        Verbosity.Debug("Creating DiaNNSpecLibReader.");
        _specLibFile = specLibFile;

        if (!File.Exists(specLibFile))
            Verbosity.Error($"speclib {specLibFile} does not exist");

        SetSpecFileName(specLibFile, checkFile: false);
        LookUpBy = SpecIdType.IndexId;

        // cpp parity: DiaNNSpecLibReader.cpp:961 — point the spec reader at ourselves so peaks
        // come from the parsed speclib entry rather than an external spectrum file.
        SpecReader = new DiaNNSpecLibSpecReader(_specLib);

        // cpp parity: DiaNNSpecLibReader.cpp:606 — create the RetentionTimes table. The cpp
        // Impl ctor does this in score-lookup mode too (bailing out earlier); we follow the
        // cpp guard exactly.
        if (!maker.IsScoreLookupMode)
            maker.Writer.EnsureRetentionTimes();
    }

    /// <summary>Score types this reader produces. cpp parity: DiaNNSpecLibReader.cpp:1297.</summary>
    public override IList<PsmScoreType> GetScoreTypes() =>
        new[] { PsmScoreType.GenericQValue };

    /// <summary>
    /// Parse the speclib binary, then the companion DIA-NN report TSV, then commit to the
    /// library. cpp parity: DiaNNSpecLibReader.cpp:975.
    /// </summary>
    public override bool ParseFile()
    {
        // A .sn-report.zip carries both parquet files in one container, so there is no sibling to
        // locate on disk and no stats.tsv - the two entries are found by name inside it.
        using var archive = IsSnReport(_specLibFile) ? new StoredZipArchive(_specLibFile) : null;

        IEnumerable<DiannReportRow> reportRows;
        string reportLabel;
        string diannStatsFilepath = string.Empty;

        // --- 1) load the spectral library, and locate the report --------------------------
        if (archive is not null)
        {
            string libEntry = archive.FindEntry(SpectronautLibrarySuffix)
                ?? throw MissingEntry(SpectronautLibrarySuffix);
            string reportEntry = archive.FindEntry(SpectronautResultsSuffix)
                ?? throw MissingEntry(SpectronautResultsSuffix);

            Verbosity.Status($"Reading library entries from {libEntry} in {_specLibFile}.");
            LoadSpecLibFromParquet($"{libEntry} in {_specLibFile}", archive.OpenSeekable(libEntry));
            reportLabel = $"{reportEntry} in {_specLibFile}";
            reportRows = ReadDiannReportParquetAsync(archive.OpenSeekable(reportEntry), reportLabel)
                .ToBlockingEnumerable();
        }
        else
        {
            // Prefer DIA-NN v2's report-lib.parquet over the binary .skyline.speclib sibling
            // (or the user passes the parquet directly). Fall back to the binary path
            // otherwise. cpp parity: DiaNNSpecLibReader.cpp:978-1004 (PR #4189).
            string libParquetPath = FindLibParquet();
            if (!string.IsNullOrEmpty(libParquetPath))
            {
                Verbosity.Status($"Reading library entries from parquet {libParquetPath}.");
                LoadSpecLibFromParquet(libParquetPath);
            }
            else
            {
                using var stream = new FileStream(_specLibFile, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var reader = new BinaryReader(stream);
                _specLib.Read(reader);
            }

            var diannReportFilepath = FindDiannReport(out diannStatsFilepath);
            reportLabel = Path.GetFileName(diannReportFilepath);
            reportRows = ReadDiannReport(diannReportFilepath);
        }
        Verbosity.Status($"Read {_specLib.Entries.Count} entries from speclib.");

        // --- 3) optionally parse stats.tsv for File.Name mapping --------------------------
        var diannFilenameByRun = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(diannStatsFilepath))
        {
            try
            {
                Verbosity.Debug($"Reading filenames from stats.tsv: {diannStatsFilepath}");
                using var sr = new StreamReader(diannStatsFilepath);
                var header = sr.ReadLine();
                if (header is null)
                    throw new BlibException(false, $"stats file '{diannStatsFilepath}' is empty");

                var hdrCols = header.Split('\t');
                int fileNameCol = Array.IndexOf(hdrCols, "File.Name");
                if (fileNameCol < 0)
                    throw new BlibException(false, "stats file is missing 'File.Name' column");

                string? line;
                while ((line = sr.ReadLine()) != null)
                {
                    if (line.Length == 0) break;
                    var cols = line.Split('\t');
                    if (fileNameCol >= cols.Length) continue;
                    var fileName = cols[fileNameCol];
                    string runName = Path.GetFileNameWithoutExtension(fileName);
                    string fnOnly = Path.GetFileName(fileName);
                    diannFilenameByRun[runName] = fnOnly;
                    Verbosity.Debug($"{runName} -> {fnOnly}");
                }
            }
            catch (Exception e) when (e is not BlibException)
            {
                Verbosity.Warn($"error reading filepaths from stats report \"{diannStatsFilepath}\": {e.Message}");
            }
        }

        // --- 4) parse the DIA-NN report TSV -----------------------------------------------
        // cpp parity: DiaNNSpecLibReader.cpp:1160 — pre-create PSMs from the speclib entries
        // with score=2 (sentinel "not yet added"); we'll flip them to real q-values as report
        // rows come in.
        var psmByPrecursorId = new Dictionary<string, NonRedundantPSM>(StringComparer.Ordinal);
        Verbosity.Debug($"Creating PSMs for {_specLib.Entries.Count} speclib entries.");
        foreach (var entry in _specLib.Entries)
        {
            var psm = new NonRedundantPSM
            {
                Charge = entry.Target.Charge,
                SpecIndex = entry.Target.Index,
                Score = 2.0, // sentinel: not yet added
            };
            // The modified sequence spells its mods as Unimod ids or titles; the precursor id
            // spells them with Spectronaut's own aliases ("Lys8"), which are not Unimod titles
            // and are not stable across exports. The precursor id is only the key that matches
            // a library entry to its report rows. The binary speclib has no separate column, so
            // its entries fall back to the name.
            psm.UnmodSeq = ParseSequenceAndMods(entry.ModifiedSequence ?? entry.Name, psm.Mods);
            psmByPrecursorId[entry.Name] = psm;
        }
        Verbosity.Debug("Finished creating PSMs.");

        // cpp parity: DiaNNSpecLibReader.cpp:1158 uses std::map<string, list<RtPSM>>, which
        // iterates in key-sorted order. The .check golden's RetentionTimes rows depend on this
        // sort order, so we use SortedDictionary in C# to match.
        var retentionTimesByPrecursorId = new SortedDictionary<string, List<RtPsm>>(StringComparer.Ordinal);
        long redundantPsmCount = 0;
        string firstRun = string.Empty;
        double scoreThreshold = GetScoreThreshold(BuildInput.GenericQValueInput);
        bool hasProteinQValues = false;

        foreach (var row in reportRows)
        {
            string fileName = row.FileName;
            string proteinGrp = row.ProteinGroup;
            string precursorIdStr = row.PrecursorId;
            float globalQValue = row.GlobalQValue;
            float qValue = row.QValue;
            float rt = row.Rt;
            float rtStart = row.RtStart;
            float rtEnd = row.RtEnd;
            float im = row.Im;

            {
                if (!psmByPrecursorId.TryGetValue(precursorIdStr, out var psm))
                {
                    // cpp parity: DiaNNSpecLibReader.cpp:1373 — silently skip contaminants.
                    if (proteinGrp.StartsWith("contaminant_", StringComparison.Ordinal))
                        continue;

                    // cpp parity: DiaNNSpecLibReader.cpp:1376-1380 (PR #4189) — DIA-NN may
                    // report precursors that are not in the spectral library (e.g. an
                    // identification without a confident predicted spectrum). Skip them
                    // rather than aborting; we validate at the end that *some* report rows
                    // matched.
                    ++_missingFromSpeclibCount;
                    continue;
                }

                // cpp parity: DiaNNSpecLibReader.cpp:1187 — normalise slashes then strip .dia suffix.
                string currentRunFilepath = fileName.Replace('\\', '/');
                string currentRunFilename = Path.GetFileName(currentRunFilepath);
                if (currentRunFilename.EndsWith(".dia", StringComparison.OrdinalIgnoreCase))
                    currentRunFilename = currentRunFilename.Substring(0, currentRunFilename.Length - 4);
                if (firstRun.Length == 0)
                    firstRun = currentRunFilename;

                bool rowPassesFilter = globalQValue <= scoreThreshold;

                if (!retentionTimesByPrecursorId.TryGetValue(precursorIdStr, out var rtList))
                {
                    rtList = new List<RtPsm>();
                    retentionTimesByPrecursorId[precursorIdStr] = rtList;
                }

                if (rowPassesFilter)
                {
                    string spectrumFilepath = currentRunFilename;
                    if (diannFilenameByRun.TryGetValue(currentRunFilename, out var mapped))
                        spectrumFilepath = mapped;

                    var psmRecord = new RtPsm
                    {
                        Rt = rt,
                        RtStart = rtStart,
                        RtEnd = rtEnd,
                        Score = qValue,
                        IonMobility = im,
                        FileId = (int)InsertSpectrumFilename(spectrumFilepath, insertAsIs: true, WorkflowType.Dia),
                    };
                    rtList.Add(psmRecord);
                    ++redundantPsmCount;
                }

                // cpp parity: DiaNNSpecLibReader.cpp:1212 — first row added to PSM list when
                // score is still the sentinel value of 2.
                if (rowPassesFilter && psm.Score == 2.0)
                {
                    Psms.Add(psm);
                    if (im > 0)
                        _ionMobilityType = IonMobilityType.InverseReducedVsecPerCm2;
                }

                // A Proteins row is the DIA-NN protein group, accessions already joined by ';'.
                if (rowPassesFilter && proteinGrp.Length > 0)
                {
                    double? groupQValue = row.GlobalPgQValue is { } q && !float.IsNaN(q) ? q : null;
                    hasProteinQValues |= groupQValue.HasValue;
                    psm.Proteins.Add(new Protein(proteinGrp) { QValue = groupQValue });
                }

                if (rowPassesFilter && globalQValue < psm.Score)
                {
                    // cpp parity: DiaNNSpecLibReader.cpp:1418-1420 — a precursor present in
                    // psmByPrecursorId must also be in EntryByName (both are keyed by the
                    // speclib entry name), so a miss here means the report doesn't match the
                    // speclib at all.
                    if (!_specLib.EntryByName.TryGetValue(precursorIdStr, out var entry))
                        throw new BlibException(false,
                            $"could not find precursorId '{precursorIdStr}' in speclib; is " +
                            $"'{reportLabel}' the correct report?");

                    psm.Score = globalQValue;
                    psm.PrecursorQValue = globalQValue;
                    psm.FileId = rtList[rtList.Count - 1].FileId;

                    entry.BestQValue = globalQValue;
                    entry.BestPsm = rtList[rtList.Count - 1];
                }
            }
        }

        // cpp parity: DiaNNSpecLibReader.cpp:1434-1438 (PR #4189) — warn on report rows
        // skipped due to missing speclib entries, and refuse to commit if *no* row matched.
        if (_missingFromSpeclibCount > 0)
            Verbosity.Warn($"Skipped {_missingFromSpeclibCount} report rows whose precursors were not in the spectral library.");
        if (Psms.Count == 0 && _missingFromSpeclibCount > 0)
            throw new BlibException(false,
                $"no report rows matched the spectral library; is '{reportLabel}' " +
                $"the correct report file for '{Path.GetFileName(_specLibFile)}'?");

        FilteredOutPsmCount = _specLib.Entries.Count - Psms.Count;

        // cpp parity: DiaNNSpecLibReader.cpp:1242 — each entry's copy count is the number of
        // runs that observed it; written with its RefSpectra row below.
        foreach (var kvp in retentionTimesByPrecursorId)
        {
            if (psmByPrecursorId.TryGetValue(kvp.Key, out var nrpsm))
                nrpsm.Copies = kvp.Value.Count;
        }

        // Global.Q.Value is DIA-NN's experiment-wide precursor q-value.
        EnableOptionalColumn(BlibSchema.PrecursorQValue);
        if (hasProteinQValues)
            EnableOptionalColumn(BlibSchema.ProteinQValue);
        // Record which Unimod modification each mod is, where the library named one rather than
        // giving a bare delta mass. A mass alone is ambiguous - 8.014199 on K is both
        // Label:13C(6)15N(2) and mTRAQ:13C(6)15N(2) - so a consumer otherwise has to guess.
        if (Psms.Any(psm => psm != null && psm.Mods.Any(mod => mod.UnimodId.HasValue)))
            EnableOptionalColumn(BlibSchema.ModificationUnimodId);

        Verbosity.Status($"Reading {Psms.Count.ToString(CultureInfo.InvariantCulture)} spectra from speclib.");
        SetSpecFileName(firstRun, checkFile: false);
        _refSpectraIdBySpecIndex.Clear();
        BuildTables(PsmScoreType.GenericQValue);

        // cpp parity: DiaNNSpecLibReader.cpp:1242 and 1289 — the RetentionTimes rows, one per
        // run that observed the entry. cpp wrote them before the spectra under the speclib index
        // and remapped them by SQL once the duplicate filtering had decided which spectra were
        // written; here they are written after, under the id each spectrum got
        // (<see cref="OnSpectrumInserted"/>), in the same order.
        Verbosity.Status($"Building retention time table with {redundantPsmCount.ToString(CultureInfo.InvariantCulture)} entries.");
        BlibMaker.BeginTransaction();
        foreach (var kvp in retentionTimesByPrecursorId)
        {
            var precursorIdStr = kvp.Key;
            var redundantPsms = kvp.Value;
            if (!_specLib.EntryByName.TryGetValue(precursorIdStr, out var entry)) continue;
            if (!_refSpectraIdBySpecIndex.TryGetValue(entry.Target.Index, out var refSpectraId))
            {
                Verbosity.Debug($"No spectrum was written for speclib entry {entry.Target.Index}; its retention times are left out.");
                continue;
            }

            foreach (var psm in redundantPsms)
            {
                int bestSpectrum = entry.BestPsm != null && entry.BestPsm.FileId == psm.FileId ? 1 : 0;
                BindAndExecRtInsert(refSpectraId, psm, bestSpectrum);
            }
        }
        BlibMaker.EndTransaction();

        return true;
    }

    /// <summary>Records the RefSpectra id each speclib entry's spectrum was written under, for the retention times.</summary>
    protected override void OnSpectrumInserted(PSM psm, int refSpectraId)
    {
        _refSpectraIdBySpecIndex[psm.SpecIndex] = refSpectraId;
    }

    // --- sibling-report discovery -------------------------------------------------------

    /// <summary>
    /// Locate the DIA-NN report TSV that accompanies the speclib. cpp parity:
    /// DiaNNSpecLibReader.cpp:1014.
    /// </summary>
    /// <summary>One row of the DIA-NN report — the subset of columns the speclib builder needs.</summary>
    internal readonly record struct DiannReportRow(
        string FileName,
        string ProteinGroup,
        string PrecursorId,
        float GlobalQValue,
        float? GlobalPgQValue,
        float QValue,
        float Rt,
        float RtStart,
        float RtEnd,
        float Im);

    /// <summary>
    /// Dispatch to <see cref="ReadDiannReportTsv"/> or <see cref="ReadDiannReportParquet"/>
    /// based on the report file's CONTENT (not its extension). DIA-NN 1.9.1 honours the
    /// literal <c>--out diann-output.parquet</c> filename Skyline passes but writes a
    /// tab-separated report into it, so a <c>.parquet</c>-named file can actually be TSV.
    /// Both code paths yield the same shape of <see cref="DiannReportRow"/> so the
    /// BuildLibrary loop is reader-agnostic. cpp parity: DiaNNSpecLibReader.cpp:667
    /// (Reader::open_file dispatches on <c>ParquetReader::is_parquet</c>).
    /// </summary>
    internal static IEnumerable<DiannReportRow> ReadDiannReport(string reportPath)
    {
        return IsParquet(reportPath)
            ? ReadDiannReportParquet(reportPath)
            : ReadDiannReportTsv(reportPath);
    }

    private static IEnumerable<DiannReportRow> ReadDiannReportTsv(string reportPath)
    {
        using var sr = new StreamReader(reportPath);
        var header = sr.ReadLine()
            ?? throw new BlibException(false, $"DIA-NN report '{reportPath}' is empty");
        var hdrCols = header.Split('\t');

        // cpp parity: DiaNNSpecLibReader.cpp:1143 — DIANN v2 parquet doesn't provide
        // File.Name; falls back to Run. The TSV always has File.Name; we mirror by
        // probing for File.Name first.
        int colRun = MustFindColumn(hdrCols, "Run", reportPath);
        int colFileName = FindColumn(hdrCols, "File.Name");
        if (colFileName < 0) colFileName = colRun;
        int colProteinGroup = MustFindColumn(hdrCols, "Protein.Group", reportPath);
        int colPrecursorId = MustFindColumn(hdrCols, "Precursor.Id", reportPath);
        int colGlobalQValue = MustFindColumn(hdrCols, "Global.Q.Value", reportPath);
        int colGlobalPgQValue = FindColumn(hdrCols, GlobalPgQValueColumn);
        int colQValue = MustFindColumn(hdrCols, "Q.Value", reportPath);
        int colRt = MustFindColumn(hdrCols, "RT", reportPath);
        int colRtStart = MustFindColumn(hdrCols, "RT.Start", reportPath);
        int colRtStop = MustFindColumn(hdrCols, "RT.Stop", reportPath);
        int colIm = MustFindColumn(hdrCols, "IM", reportPath);
        int minCols = Math.Max(Math.Max(colIm, colGlobalPgQValue), Math.Max(colRtStop, colGlobalQValue));

        string? line;
        while ((line = sr.ReadLine()) != null)
        {
            if (line.Length == 0) continue;
            var cols = line.Split('\t');
            if (cols.Length <= minCols) continue;

            yield return new DiannReportRow(
                FileName: cols[colFileName],
                ProteinGroup: cols[colProteinGroup],
                PrecursorId: cols[colPrecursorId],
                GlobalQValue: ParseFloat(cols[colGlobalQValue]),
                // An empty cell is a missing value, which ParseFloat would read as 0
                GlobalPgQValue: colGlobalPgQValue >= 0 && !string.IsNullOrEmpty(cols[colGlobalPgQValue])
                    ? ParseFloat(cols[colGlobalPgQValue])
                    : null,
                QValue: ParseFloat(cols[colQValue]),
                Rt: ParseFloat(cols[colRt]),
                RtStart: ParseFloat(cols[colRtStart]),
                RtEnd: ParseFloat(cols[colRtStop]),
                Im: ParseFloat(cols[colIm]));
        }
    }

    /// <summary>
    /// Read a DIA-NN v2 Parquet report into <see cref="DiannReportRow"/>s. Uses Parquet.Net
    /// (4.x, NuGet) and pulls only the columns the speclib builder needs row-group by row-group
    /// to keep memory bounded.
    /// </summary>
    /// <remarks>
    /// cpp parity: DiaNNSpecLibReader.cpp:1141 — the cpp port reads parquet via Apache Arrow;
    /// Parquet.Net is a pure-managed alternative we take as a NuGet dependency.
    /// </remarks>
    private static IEnumerable<DiannReportRow> ReadDiannReportParquet(string reportPath)
    {
        return ReadDiannReportParquetAsync(reportPath).ToBlockingEnumerable();
    }

    /// <summary>
    /// Opens <paramref name="reportPath"/> inside the iterator, so the handle is taken when
    /// enumeration starts rather than when this is called and cannot leak if the caller never
    /// enumerates.
    /// </summary>
    private static async IAsyncEnumerable<DiannReportRow> ReadDiannReportParquetAsync(string reportPath)
    {
        await foreach (var row in ReadDiannReportParquetAsync(File.OpenRead(reportPath), reportPath)
                           .ConfigureAwait(false))
            yield return row;
    }

    /// <summary>
    /// Reads the report from an already-open parquet stream, so the source can be either a file or
    /// a window onto a <c>.sn-report.zip</c> entry. Takes ownership of <paramref name="source"/>;
    /// <paramref name="reportPath"/> only names the source in errors.
    /// </summary>
    private static async IAsyncEnumerable<DiannReportRow> ReadDiannReportParquetAsync(
        Stream source, string reportPath)
    {
        using var stream = source;
        await using var reader = await Parquet.ParquetReader.CreateAsync(stream).ConfigureAwait(false);

        var schema = reader.Schema;
        // cpp parity: DIANN v2 parquet uses Run (not File.Name).
        var runField = FindDataField(schema, "File.Name") ?? FindDataField(schema, "Run")
            ?? throw new BlibException(false,
                $"DIA-NN report '{reportPath}' has neither File.Name nor Run column.");
        var proteinGroupField = MustFindParquetField(schema, "Protein.Group", reportPath);
        var precursorIdField = MustFindParquetField(schema, "Precursor.Id", reportPath);
        var globalQValueField = MustFindParquetField(schema, "Global.Q.Value", reportPath);
        var globalPgQValueField = FindDataField(schema, GlobalPgQValueColumn);
        var qValueField = MustFindParquetField(schema, "Q.Value", reportPath);
        var rtField = MustFindParquetField(schema, "RT", reportPath);
        var rtStartField = MustFindParquetField(schema, "RT.Start", reportPath);
        var rtStopField = MustFindParquetField(schema, "RT.Stop", reportPath);
        var imField = MustFindParquetField(schema, "IM", reportPath);

        for (int rg = 0; rg < reader.RowGroupCount; rg++)
        {
            using var rgReader = reader.OpenRowGroupReader(rg);

            string[] fileName = await ReadStringColumn(rgReader, runField).ConfigureAwait(false);
            string[] proteinGroup = await ReadStringColumn(rgReader, proteinGroupField).ConfigureAwait(false);
            string[] precursorId = await ReadStringColumn(rgReader, precursorIdField).ConfigureAwait(false);
            // NaN, not the 0f default: a missing q-value must not read as the BEST possible
            // score. NaN fails both the cutoff test and the best-so-far test, so the row is
            // left unscored instead of outranking every real identification.
            float[] globalQValue = await ReadFloatColumn(rgReader, globalQValueField, float.NaN)
                .ConfigureAwait(false);
            float[]? globalPgQValue = globalPgQValueField is null
                ? null
                : await ReadFloatColumn(rgReader, globalPgQValueField, float.NaN).ConfigureAwait(false);
            float[] qValue = await ReadFloatColumn(rgReader, qValueField, float.NaN).ConfigureAwait(false);
            float[] rt = await ReadFloatColumn(rgReader, rtField).ConfigureAwait(false);
            float[] rtStart = await ReadFloatColumn(rgReader, rtStartField).ConfigureAwait(false);
            float[] rtStop = await ReadFloatColumn(rgReader, rtStopField).ConfigureAwait(false);
            float[] im = await ReadFloatColumn(rgReader, imField).ConfigureAwait(false);

            int n = fileName.Length;
            for (int i = 0; i < n; i++)
            {
                yield return new DiannReportRow(
                    FileName: fileName[i] ?? string.Empty,
                    ProteinGroup: proteinGroup[i] ?? string.Empty,
                    PrecursorId: precursorId[i] ?? string.Empty,
                    GlobalQValue: globalQValue[i],
                    GlobalPgQValue: globalPgQValue?[i],
                    QValue: qValue[i],
                    Rt: rt[i],
                    RtStart: rtStart[i],
                    RtEnd: rtStop[i],
                    // Spectronaut writes NaN where DIA-NN writes 0 for runs without ion mobility.
                    Im: float.IsNaN(im[i]) ? 0f : im[i]);
            }
        }
    }

    /// <summary>
    /// Column names accepted for a DIA-NN report/library column. Spectronaut's "Skyline"
    /// parquet export mirrors DIA-NN's columns but spells them with underscores
    /// (<c>Precursor_Id</c>, <c>Global_Q_Value</c>, ...) and renames two: <c>File_Name</c>
    /// for <c>Run</c> and <c>RT_End</c> for <c>RT.Stop</c>. The DIA-NN spelling is tried first.
    /// </summary>
    private static IEnumerable<string> ColumnNameVariants(string diannName)
    {
        yield return diannName;
        yield return diannName.Replace('.', '_');
        switch (diannName)
        {
            case "Run": yield return "File_Name"; break;
            case "RT.Stop": yield return "RT_End"; break;
        }
    }

    /// <summary>True for a text column: Parquet.Net 6 types one as ReadOnlyMemory&lt;char&gt;,
    /// 4.x as string. Matches DiannLibraryParquetReader.IsText.</summary>
    private static bool IsTextColumn(Parquet.Schema.DataField field) =>
        field.ClrType == typeof(string) || field.ClrType == typeof(ReadOnlyMemory<char>);

    private static Parquet.Schema.DataField? FindDataField(Parquet.Schema.ParquetSchema schema, string name)
    {
        var dataFields = schema.GetDataFields();
        foreach (var variant in ColumnNameVariants(name))
            foreach (var df in dataFields)
                if (df.Name == variant) return df;
        return null;
    }

    private static Parquet.Schema.DataField MustFindParquetField(
        Parquet.Schema.ParquetSchema schema, string name, string reportPath)
    {
        return FindDataField(schema, name)
            ?? throw new BlibException(false,
                $"DIA-NN report '{reportPath}' is missing required column '{name}'.");
    }

    private static async Task<string[]> ReadStringColumn(Parquet.ParquetRowGroupReader rgReader, Parquet.Schema.DataField field)
    {
        if (field.ClrType == typeof(ReadOnlyMemory<char>))
        {
            var strings = new string?[rgReader.RowCount];
            await rgReader.ReadAsync(field, strings.AsMemory()).ConfigureAwait(false);
            var result = new string[strings.Length];
            for (int i = 0; i < strings.Length; i++)
                result[i] = strings[i] ?? string.Empty;
            return result;
        }
        var arr = await ReadBoxedColumn(rgReader, field).ConfigureAwait(false);
        var converted = new string[arr.Length];
        for (int i = 0; i < arr.Length; i++)
            converted[i] = arr[i]?.ToString() ?? string.Empty;
        return converted;
    }

    /// <summary>
    /// Reads a numeric column as boxed values, null where the cell is null: the shape Parquet.Net 4
    /// handed back as DataColumn.Data. Parquet.Net 6 reads into memory typed by the column, so the
    /// column's type is dispatched here and the callers keep converting per value as they did.
    /// </summary>
    private static Task<object?[]> ReadBoxedColumn(Parquet.ParquetRowGroupReader rgReader, Parquet.Schema.DataField field)
    {
        var t = field.ClrType;
        if (t == typeof(float)) return ReadBoxed<float>(rgReader, field);
        if (t == typeof(double)) return ReadBoxed<double>(rgReader, field);
        if (t == typeof(int)) return ReadBoxed<int>(rgReader, field);
        if (t == typeof(long)) return ReadBoxed<long>(rgReader, field);
        if (t == typeof(short)) return ReadBoxed<short>(rgReader, field);
        if (t == typeof(byte)) return ReadBoxed<byte>(rgReader, field);
        if (t == typeof(uint)) return ReadBoxed<uint>(rgReader, field);
        if (t == typeof(ulong)) return ReadBoxed<ulong>(rgReader, field);
        if (t == typeof(ushort)) return ReadBoxed<ushort>(rgReader, field);
        if (t == typeof(sbyte)) return ReadBoxed<sbyte>(rgReader, field);
        if (t == typeof(bool)) return ReadBoxed<bool>(rgReader, field);
        if (t == typeof(decimal)) return ReadBoxed<decimal>(rgReader, field);
        throw new BlibException(false, $"Parquet column '{field.Name}' has unsupported type {t.Name}.");
    }

    private static async Task<object?[]> ReadBoxed<T>(Parquet.ParquetRowGroupReader rgReader, Parquet.Schema.DataField field)
        where T : struct
    {
        int rowCount = checked((int)rgReader.RowCount);
        var boxed = new object?[rowCount];
        if (field.IsNullable)
        {
            var values = new T?[rowCount];
            await rgReader.ReadAsync(field, values.AsMemory()).ConfigureAwait(false);
            for (int i = 0; i < rowCount; i++)
                boxed[i] = values[i];
        }
        else
        {
            var values = new T[rowCount];
            await rgReader.ReadAsync(field, values.AsMemory()).ConfigureAwait(false);
            for (int i = 0; i < rowCount; i++)
                boxed[i] = values[i];
        }
        return boxed;
    }

    /// <summary>
    /// Reads a numeric parquet column as floats, with <paramref name="nullValue"/> for a null.
    /// </summary>
    private static async Task<float[]> ReadFloatColumn(Parquet.ParquetRowGroupReader rgReader, Parquet.Schema.DataField field,
        float nullValue = 0f)
    {
        // Spectronaut writes the report's Q_Value as a string. Parquet.Net 6 types a string
        // column as ReadOnlyMemory<char>, which ReadBoxedColumn does not dispatch.
        if (IsTextColumn(field))
        {
            var text = await ReadStringColumn(rgReader, field).ConfigureAwait(false);
            var parsed = new float[text.Length];
            int unreadable = 0;
            for (int i = 0; i < text.Length; i++)
            {
                // TryParseNumber, not float.TryParse: Spectronaut writes these in the exporting
                // machine's locale, so a q-value arrives as "1,05E-06" from a comma locale. A
                // cell that still will not parse is missing, not zero: zero is the BEST possible
                // q-value and would make a junk row outscore every real one.
                if (DiannLibraryParquetReader.TryParseNumber(text[i], out var number))
                {
                    parsed[i] = (float)number;
                }
                else
                {
                    parsed[i] = nullValue;
                    ++unreadable;
                }
            }
            if (unreadable > 0)
                Verbosity.Warn($"{unreadable} of {text.Length} values in column '{field.Name}' " +
                               "are not numbers; they were read as missing.");
            return parsed;
        }

        var arr = await ReadBoxedColumn(rgReader, field).ConfigureAwait(false);
        var result = new float[arr.Length];
        for (int i = 0; i < arr.Length; i++)
        {
            var v = arr[i];
            result[i] = v switch
            {
                float f => f,
                double d => (float)d,
                int n => n,
                long n => n,
                null => nullValue,
                _ => Convert.ToSingle(v, CultureInfo.InvariantCulture),
            };
        }
        return result;
    }

    // --- report-lib.parquet (PR #4189) -------------------------------------------------

    /// <summary>
    /// Locate the DIA-NN v2+ <c>report-lib.parquet</c> companion when the input is a
    /// <c>*-lib.parquet.skyline.speclib</c>, or treat the input itself as that file when
    /// the user passes a <c>.parquet</c> directly. Returns empty when no parquet library
    /// is in play (e.g. legacy <c>.skyline.speclib</c> with no parquet sibling), and the
    /// caller falls back to the binary speclib reader. cpp parity:
    /// <c>DiaNNSpecLibReader.cpp:981-1004</c>.
    /// </summary>
    private string FindLibParquet()
    {
        // cpp parity: DiaNNSpecLibReader.cpp:1149,1154 — the candidate must not only exist
        // but actually BE a Parquet container; otherwise fall through to the binary speclib
        // reader (a .parquet-named non-Parquet file is left for the caller to reject).
        if (_specLibFile.EndsWith(".parquet", StringComparison.OrdinalIgnoreCase))
        {
            if (!File.Exists(_specLibFile)) return string.Empty;
            if (IsParquet(_specLibFile, out var error)) return _specLibFile;
            // The binary reader will almost certainly fail on a real parquet file, and its
            // "read beyond the end of the stream" error hides the actual cause (typically a
            // footer the bundled Parquet.Net cannot parse), so name it here first.
            Verbosity.Warn($"'{_specLibFile}' could not be opened as Parquet ({error}); trying the binary speclib reader.");
            return string.Empty;
        }

        if (_specLibFile.EndsWith(".parquet.skyline.speclib", StringComparison.OrdinalIgnoreCase))
        {
            string candidate = _specLibFile.Substring(0, _specLibFile.Length - ".skyline.speclib".Length);
            if (File.Exists(candidate) && IsParquet(candidate)) return candidate;
        }
        return string.Empty;
    }

    /// <summary>
    /// Populate <see cref="_specLib"/> from a DIA-NN v2+ <c>report-lib.parquet</c>
    /// file (one row per fragment). Decoy rows are skipped; only target precursors are
    /// loaded. cpp parity: <c>DiaNNSpecLibReader.cpp:loadSpecLibFromParquet</c>
    /// (PR #4189).
    /// </summary>
    /// <param name="filepath">Names the source in errors and progress.</param>
    /// <param name="source">An already-open seekable stream to read instead of opening
    /// <paramref name="filepath"/> - a window onto a <c>.sn-report.zip</c> entry. Takes
    /// ownership of it.</param>
    private void LoadSpecLibFromParquet(string filepath, Stream? source = null)
    {
        // The columns are read through BiblioSpec.IO's DiannLibraryParquetReader, the one
        // definition of the format, which Osprey's library loader reads it through too.
        // DIA-NN 1.9.1 doesn't emit a Flags column - tolerate it and default the flags to 0 for
        // those rows (the Flags bits aren't consumed downstream in BiblioSpec anyway). Every OTHER
        // column stays required, so a renamed/dropped field still errors.
        const DiannLibraryColumns columns = DiannLibraryColumns.precursor_id | DiannLibraryColumns.modified_sequence |
            DiannLibraryColumns.precursor_charge | DiannLibraryColumns.precursor_mz | DiannLibraryColumns.rt |
            DiannLibraryColumns.im | DiannLibraryColumns.q_value | DiannLibraryColumns.decoy |
            DiannLibraryColumns.proteotypic | DiannLibraryColumns.flags | DiannLibraryColumns.product_mz |
            DiannLibraryColumns.relative_intensity;
        DiannLibraryParquetReader reader;
        try
        {
            reader = source is null
                ? DiannLibraryParquetReader.Open(filepath, columns, DiannLibraryColumns.flags)
                : DiannLibraryParquetReader.Open(source, filepath, columns, DiannLibraryColumns.flags);
        }
        catch (DiannLibraryMissingColumnException ex)
        {
            throw MissingColumnException(filepath, ex);
        }
        using var libraryReader = reader;
        try
        {
            // Fragment.{Type,Series.Number,Loss.Type} are read by cpp but discarded by the C#
            // Product class - we only retain (mz, intensity) per fragment. Requiring them unread
            // keeps the schema check honest (the columns must be present). Fragment.Charge is NOT
            // required: Spectronaut's export omits it, and nothing here reads it.
            reader.Require(DiannLibraryColumns.fragment_type |
                DiannLibraryColumns.fragment_series_number | DiannLibraryColumns.fragment_loss_type);
        }
        catch (DiannLibraryMissingColumnException ex)
        {
            throw MissingColumnException(filepath, ex);
        }

        string lastPrecursorId = string.Empty;
        Entry? currentEntry = null;

        for (int rg = 0; rg < reader.RowGroupCount; rg++)
        {
            DiannLibraryRowGroup group;
            try
            {
                group = reader.ReadRowGroup(rg);
            }
            catch (InvalidDataException ex)
            {
                // A column of a type the reader cannot convert, reported as BiblioSpec reports it.
                throw new BlibException(false, ex.Message);
            }

            string[] precursorId = group.PrecursorId;
            string[] modSeq      = group.ModifiedSequence;
            long[]   charge      = group.PrecursorCharge;
            float[]  precMz      = group.PrecursorMz;
            float[]  rt          = group.RT;
            float[]  im          = group.IM;
            float[]  qvalue      = group.QValue;
            long[]   decoy       = group.Decoy;
            long[]   proteotypic = group.Proteotypic;
            long[]   flags       = group.Flags ?? new long[precursorId.Length];
            float[]  productMz   = group.ProductMz;
            float[]  relInten    = group.RelativeIntensity;

            int n = precursorId.Length;
            for (int i = 0; i < n; i++)
            {
                if (decoy[i] != 0) continue;

                if (precursorId[i] != lastPrecursorId || currentEntry is null)
                {
                    if (string.IsNullOrEmpty(modSeq[i]))
                        throw new BlibException(false,
                            $"'{filepath}' has no modified sequence for precursor " +
                            $"'{precursorId[i]}'; it is where the modifications are read from.");

                    int idx = _specLib.Entries.Count;
                    currentEntry = new Entry { Name = precursorId[i], ModifiedSequence = modSeq[i] };
                    currentEntry.Target.Index = idx;
                    currentEntry.Target.Charge = (int)charge[i];
                    currentEntry.Target.Length = modSeq[i]?.Length ?? 0;
                    currentEntry.Target.Mz = precMz[i];
                    currentEntry.Target.IRT = rt[i];
                    currentEntry.Target.SRT = 0f;
                    currentEntry.Target.IIM = float.IsNaN(im[i]) ? 0f : im[i];
                    currentEntry.Target.SIM = 0f;
                    currentEntry.Target.LibQValue = qvalue[i];
                    currentEntry.Proteotypic = (int)proteotypic[i];
                    currentEntry.EntryFlags = (EntryFlags)(int)flags[i];
                    _specLib.Entries.Add(currentEntry);
                    _specLib.Precursors.Add(precursorId[i]);
                    lastPrecursorId = precursorId[i];
                }

                currentEntry.Target.Fragments.Add(new Product
                {
                    Mz = productMz[i],
                    Height = relInten[i],
                });
            }
        }

        // cpp parity: DiaNNSpecLibReader.cpp:loadSpecLibFromParquet finalisation —
        // populate iRT range + EntryByName, then per-entry normalise+sort fragments
        // (max=1 descending) to match the canonical .skyline.speclib layout.
        _specLib.IRtMin = double.MaxValue;
        _specLib.IRtMax = double.MinValue;
        foreach (var e in _specLib.Entries)
        {
            _specLib.EntryByName[e.Name] = e;
            if (e.Target.IRT < _specLib.IRtMin) _specLib.IRtMin = e.Target.IRT;
            if (e.Target.IRT > _specLib.IRtMax) _specLib.IRtMax = e.Target.IRT;

            var frags = e.Target.Fragments;
            if (frags.Count > 0)
            {
                float maxInten = 0;
                foreach (var f in frags) if (f.Height > maxInten) maxInten = f.Height;
                if (maxInten > 0)
                    foreach (var f in frags) f.Height /= maxInten;
                // Stable sort by descending Height. List.Sort is unstable; use a stable
                // ordering via OrderByDescending which preserves source order on ties.
                var sorted = frags.OrderByDescending(f => f.Height).ToList();
                frags.Clear();
                frags.AddRange(sorted);
            }
        }
        if (_specLib.Entries.Count == 0)
        {
            _specLib.IRtMin = 0.0;
            _specLib.IRtMax = 0.0;
        }
    }

    private static BlibException MissingColumnException(string filepath, DiannLibraryMissingColumnException ex)
    {
        return new BlibException(false, $"DIA-NN report '{filepath}' is missing required column '{ex.ColumnName}'.");
    }

    private string FindDiannReport(out string statsFilepath)
    {
        statsFilepath = string.Empty;
        string specLibFile = _specLibFile;
        string parentDir = Path.GetDirectoryName(specLibFile) ?? string.Empty;
        if (parentDir.Length == 0) parentDir = ".";

        // cpp parity: DiaNNSpecLibReader.cpp:1014-1018 — recognise the canonical name patterns.
        string diannReportFilepath = ReplaceLast(specLibFile, "-lib.tsv.speclib", "-report.tsv");
        if (diannReportFilepath == specLibFile)
            diannReportFilepath = ReplaceLast(specLibFile, "-lib.parquet.skyline.speclib", ".parquet");
        if (diannReportFilepath == specLibFile)
            diannReportFilepath = ReplaceLast(specLibFile, "-lib.skyline.speclib", ".parquet");
        // cpp parity: DiaNNSpecLibReader.cpp:1148 (PR #4189) — when the input is the
        // report-lib.parquet itself, find the report sibling by trimming "-lib".
        if (diannReportFilepath == specLibFile)
            diannReportFilepath = ReplaceLast(specLibFile, "-lib.parquet", ".parquet");
        // Spectronaut's report export, loose rather than zipped. Its ".lib.parquet" cannot be
        // confused with DIA-NN's "-lib.parquet" handled above, which is hyphenated.
        if (diannReportFilepath == specLibFile)
            diannReportFilepath = ReplaceLast(specLibFile, SpectronautLibrarySuffix,
                                              SpectronautResultsSuffix);

        // cpp parity: DiaNNSpecLibReader.cpp:1021 — FragPipe special-case.
        string specLibFilename = Path.GetFileName(specLibFile);
        if (specLibFilename == "library.tsv.speclib"
            || specLibFilename == "library.tsv.skyline.speclib"
            || specLibFilename == "lib.predicted.speclib")
        {
            foreach (var filename in new[] { "diann-output.parquet", "report.parquet",
                                             "diann-output.tsv", "report.tsv" })
            {
                var fragpipeDiannReport = Path.Combine(parentDir, "diann-output", filename);
                if (File.Exists(fragpipeDiannReport))
                {
                    Verbosity.Debug("Found DIA-NN tsv/speclib from FragPipe.");
                    diannReportFilepath = fragpipeDiannReport;
                    break;
                }
            }
        }

        if (diannReportFilepath == specLibFile || !File.Exists(diannReportFilepath))
        {
            // cpp parity: DiaNNSpecLibReader.cpp:1045 — scan all *.tsv siblings, ordered by
            // shared filename prefix length (greater = better match), and pick the first
            // file with the required report headers.
            var siblingFiles = new List<string>();
            try
            {
                siblingFiles.AddRange(Directory.GetFiles(parentDir, "*.parquet"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            try
            {
                siblingFiles.AddRange(Directory.GetFiles(parentDir, "*.tsv"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

            var bySharedPrefix = new SortedDictionary<int, List<string>>(Comparer<int>.Create((a, b) => b.CompareTo(a)));
            foreach (var tsvFilepath in siblingFiles)
            {
                if (!File.Exists(tsvFilepath)) continue;
                string tsvFilename = Path.GetFileName(tsvFilepath);

                // cpp parity: DiaNNSpecLibReader.cpp:1059 — skip first-pass files unless the
                // speclib is itself first-pass.
                if (tsvFilename.Contains("first-pass", StringComparison.Ordinal)
                    && !specLibFilename.Contains("first-pass", StringComparison.Ordinal))
                    continue;
                if (tsvFilepath.EndsWith(".stats.tsv", StringComparison.Ordinal))
                {
                    statsFilepath = tsvFilepath;
                    continue;
                }

                int sharedPrefixLength = 0;
                for (int i = 0; i < tsvFilename.Length && i < specLibFilename.Length; i++)
                {
                    if (tsvFilename[i] != specLibFilename[i]) break;
                    sharedPrefixLength++;
                }
                if (!bySharedPrefix.TryGetValue(sharedPrefixLength, out var bucket))
                {
                    bucket = new List<string>();
                    bySharedPrefix[sharedPrefixLength] = bucket;
                }
                bucket.Add(tsvFilepath);
            }

            diannReportFilepath = string.Empty;
            foreach (var bucket in bySharedPrefix.Values)
            {
                foreach (var candidate in bucket)
                {
                    if (HasRequiredHeaders(candidate))
                    {
                        diannReportFilepath = candidate;
                        break;
                    }
                }
                if (!string.IsNullOrEmpty(diannReportFilepath)) break;
            }

            if (string.IsNullOrEmpty(diannReportFilepath))
            {
                throw new BlibException(true,
                    $"unable to determine DIA-NN report filename for '{specLibFile}': the Parquet or TSV report " +
                    "is required to read speclib files and must be in the same directory as the speclib and " +
                    "share some leading characters (e.g. somedata-tsv.speclib and somedata-report.parquet)");
            }
        }
        else
        {
            // cpp parity: DiaNNSpecLibReader.cpp:1099 — still try to locate a *.stats.tsv.
            try
            {
                foreach (var candidate in Directory.GetFiles(parentDir, "*.stats.tsv"))
                {
                    string fn = Path.GetFileName(candidate);
                    if (fn.Contains("first-pass", StringComparison.Ordinal)
                        && !diannReportFilepath.Contains("first-pass", StringComparison.Ordinal))
                        continue;
                    statsFilepath = candidate;
                    break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        Verbosity.Debug($"Opened report file {diannReportFilepath}.");
        return diannReportFilepath;
    }

    /// <summary>
    /// Detect a Parquet file by CONTENT rather than by its <c>.parquet</c> extension.
    /// DIA-NN 1.9.1 writes a TSV report into the literal <c>diann-output.parquet</c>
    /// filename Skyline passes to <c>--out</c>, so an extension check misroutes it to the
    /// Parquet reader ("not a parquet file"). Opening with Parquet.Net succeeds only for a
    /// real Parquet container (its magic-byte framing); a TSV, an empty file, or an
    /// unreadable path throws and we report non-Parquet. cpp parity:
    /// DiaNNSpecLibReader.cpp:731 (<c>ParquetReader::is_parquet</c>, which returns
    /// <c>parquet::arrow::OpenFile(...).ok()</c>).
    /// </summary>
    private static bool IsParquet(string filepath) => IsParquet(filepath, out _);

    private static bool IsParquet(string filepath, out string? error)
    {
        try
        {
            using var stream = File.OpenRead(filepath);
            _ = Parquet.ParquetReader.CreateAsync(stream).GetAwaiter().GetResult();
            error = null;
            return true;
        }
        catch (Exception e)
        {
            error = e.Message;
            return false;
        }
    }

    private static bool HasRequiredHeaders(string reportFilepath)
    {
        try
        {
            if (IsParquet(reportFilepath))
            {
                using var stream = File.OpenRead(reportFilepath);
                var reader = Parquet.ParquetReader.CreateAsync(stream).GetAwaiter().GetResult();
                return FindDataField(reader.Schema, "Precursor.Id") is not null
                    && FindDataField(reader.Schema, "Global.Q.Value") is not null
                    && FindDataField(reader.Schema, "RT") is not null;
            }

            using var sr = new StreamReader(reportFilepath);
            var header = sr.ReadLine();
            if (header is null) return false;
            var cols = header.Split('\t');
            return FindColumn(cols, "Precursor.Id") >= 0
                && FindColumn(cols, "Global.Q.Value") >= 0
                && FindColumn(cols, "RT") >= 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static int FindColumn(string[] cols, string name)
    {
        foreach (var variant in ColumnNameVariants(name))
        {
            int idx = Array.IndexOf(cols, variant);
            if (idx >= 0) return idx;
        }
        return -1;
    }

    private static int MustFindColumn(string[] cols, string name, string filepath)
    {
        int idx = FindColumn(cols, name);
        if (idx < 0)
            throw new BlibException(false,
                $"DIA-NN report '{Path.GetFileName(filepath)}' is missing required column '{name}'");
        return idx;
    }

    private static string ReplaceLast(string source, string oldValue, string newValue)
    {
        int idx = source.LastIndexOf(oldValue, StringComparison.Ordinal);
        if (idx < 0) return source;
        return string.Concat(source.AsSpan(0, idx), newValue, source.AsSpan(idx + oldValue.Length));
    }

    /// <summary>
    /// Float parser that mirrors the cpp DIA-NN reader's CSV library (csv.h's
    /// <c>parse_float&lt;float&gt;</c>) digit-by-digit accumulator. .NET's
    /// <see cref="float.Parse(string, NumberStyles, IFormatProvider)"/> uses double-precision
    /// internally and rounds to the nearest float, which produces values one ULP off from cpp
    /// at the 7th decimal place — observable in the RT / RT.Start / RT.Stop golden columns.
    /// We replicate the cpp accumulator exactly so the .blib row-text comparisons match.
    /// </summary>
    internal static float ParseFloat(string v)
    {
        if (string.IsNullOrEmpty(v)) return 0f;

        int i = 0;
        bool isNeg = false;
        if (v[i] == '-') { isNeg = true; i++; }
        else if (v[i] == '+') { i++; }

        float x = 0f;
        while (i < v.Length && v[i] >= '0' && v[i] <= '9')
        {
            x = x * 10f + (v[i] - '0');
            i++;
        }
        if (i < v.Length && (v[i] == '.' || v[i] == ','))
        {
            i++;
            float pos = 1f;
            while (i < v.Length && v[i] >= '0' && v[i] <= '9')
            {
                pos /= 10f;
                x += (v[i] - '0') * pos;
                i++;
            }
        }
        if (i < v.Length && (v[i] == 'e' || v[i] == 'E'))
        {
            i++;
            int eSign = 1;
            if (i < v.Length && v[i] == '-') { eSign = -1; i++; }
            else if (i < v.Length && v[i] == '+') { i++; }
            int e = 0;
            while (i < v.Length && v[i] >= '0' && v[i] <= '9')
            {
                e = e * 10 + (v[i] - '0');
                i++;
            }
            if (eSign < 0) e = -e;

            // cpp parity: csv.h uses exponentiation-by-squaring on base 0.1f / 10f. The
            // float-precision path through (base*base) reductions gives a different rounding
            // than a naive (x /= 10) loop — that difference is observable in the .blib's
            // RetentionTimes.score column (e.g. 1.63792037e-06 vs 1.63792014e-06).
            if (e != 0)
            {
                float fbase;
                if (e < 0)
                {
                    fbase = 0.1f;
                    e = -e;
                }
                else
                {
                    fbase = 10f;
                }
                while (e != 1)
                {
                    if ((e & 1) == 0)
                    {
                        fbase = fbase * fbase;
                        e >>= 1;
                    }
                    else
                    {
                        x *= fbase;
                        --e;
                    }
                }
                x *= fbase;
            }
        }
        return isNeg ? -x : x;
    }

    // --- modification parsing -----------------------------------------------------------

    /// <summary>
    /// The part of a precursor id that is the modified sequence. Spectronaut wraps it in
    /// underscores and follows it with the charge and, in newer exports, its own precursor id in
    /// brackets - <c>_AAC[Carbamidomethyl (C)]LC[Carbamidomethyl (C)]FR_.2 [1869359426]</c>. That
    /// trailing id is all digits, so parsing past the closing underscore would read it as a
    /// delta mass on the last residue. DIA-NN's Precursor.Id has no underscores and is returned
    /// whole.
    /// </summary>
    private static string SequenceSpan(string name)
    {
        if (name.Length < 2 || name[0] != '_')
            return name;
        int close = name.IndexOf('_', 1);
        return close < 0 ? name : name.Substring(1, close - 1);
    }

    /// <summary>Precedes a Unimod id in a modified sequence, however the writer brackets it.</summary>
    private const string UniModPrefix = "UniMod:";

    /// <summary>
    /// Strip modifications from a modified sequence, populating <paramref name="mods"/> with the
    /// resolved (position, deltaMass) pairs. cpp parity: DiaNNSpecLibReader.cpp:193
    /// <c>get_aas</c>.
    /// </summary>
    internal static string ParseSequenceAndMods(string name, List<SeqMod> mods)
    {
        name = SequenceSpan(name);

        var result = new StringBuilder();
        int j = 0;
        int i = 0;
        while (i < name.Length)
        {
            char symbol = name[i];
            if (symbol < 'A' || symbol > 'Z')
            {
                if (symbol != '(' && symbol != '[')
                {
                    i++;
                    continue;
                }

                int end = ClosingBracket(name, symbol, i);
                int position = Math.Max(1, j);
                string modText = name.Substring(i + 1, end - i - 1);
                double modMass;
                // Which Unimod modification this is, when the sequence named one. A bare delta
                // mass leaves it null: the mass alone does not identify a modification.
                int? modUnimodId = null;

                // cpp parity: DiaNNSpecLibReader.cpp:206 - a UniMod id. DIA-NN parenthesises it,
                // (UniMod:4); Spectronaut brackets it, [UniMod:4].
                if (modText.StartsWith(UniModPrefix, StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(modText.AsSpan(UniModPrefix.Length), NumberStyles.Integer,
                           CultureInfo.InvariantCulture, out int unimodId))
                {
                    modMass = GetUnimodDeltaMass(unimodId);
                    modUnimodId = unimodId;
                }
                // cpp parity: DiaNNSpecLibReader.cpp:208 - a delta mass. Spectronaut signs it and
                // may write it in the exporting machine's locale, so "+57", "+57.0215", "+57,0215".
                else if (DiannLibraryParquetReader.TryParseNumber(modText, out modMass))
                {
                }
                else if (!TryGetUnimodDeltaMassByTitle(modText, out modMass, out modUnimodId))
                {
                    throw new BlibException(false,
                        $"unable to handle mod in library entry as a UniMod id, a Unimod title or " +
                        $"a delta mass: {modText} in {name}");
                }
                AddOrMergeMod(mods, position, modMass, modUnimodId);

                i = end + 1;
                continue;
            }

            ++j;
            result.Append(symbol);
            i++;
        }
        return result.ToString();
    }

    /// <summary>Unimod id of each title already looked up. Unimod.Modification(string) scans
    /// the whole table, and this runs once per modified residue of every entry.</summary>
    private static readonly Dictionary<string, int?> _unimodTitleCache = new(StringComparer.Ordinal);


    // Cache of UniMod id → monoisotopic delta mass computed from the composition string.
    // cpp parity: pwiz <c>unimod::modification(...).deltaMonoisotopicMass()</c> recomputes from
    // the composition (e.g. "H(2) C(2) O") via Composition::monoisotopicMass(); the C# Unimod
    // port stores the obo's text <c>delta_mono_mass</c> verbatim, which is rounded to 6 decimal
    // places and therefore loses precision in sums (Acetyl + Carbamidomethyl differs at the
    // 7th decimal place). We restore byte-for-byte parity by parsing the composition through
    // the C# Formula type which uses the same element-mass table as cpp pwiz.
    private static readonly Dictionary<int, double> _unimodMassCache = new();

    /// <summary>
    /// Resolve a Spectronaut modification, written as the Unimod title followed by the site in
    /// parentheses (<c>Carbamidomethyl (C)</c>, <c>Acetyl (Protein N-term)</c>), to the same
    /// delta mass the <c>(UniMod:N)</c> path produces. Titles can contain parentheses of their
    /// own (<c>Label:13C(6)15N(2) (K)</c>), so only the final " (...)" group is the site.
    /// </summary>
    private static bool TryGetUnimodDeltaMassByTitle(string modText, out double mass, out int? unimodId)
    {
        string title = modText.Trim();
        if (title.EndsWith(')'))
        {
            int site = title.LastIndexOf(" (", StringComparison.Ordinal);
            if (site > 0) title = title.Substring(0, site);
        }
        if (!_unimodTitleCache.TryGetValue(title, out var cached))
        {
            var mod = Unimod.Modification(title);
            cached = mod is null ? null : (int)mod.Cvid - (int)CVID.UNIMOD_unimod_root_node;
            _unimodTitleCache[title] = cached;
        }
        unimodId = cached;
        mass = cached.HasValue ? GetUnimodDeltaMass(cached.Value) : 0;
        return cached.HasValue;
    }

    private static double GetUnimodDeltaMass(int unimodId)
    {
        if (_unimodMassCache.TryGetValue(unimodId, out var cached))
            return cached;

        var mod = Unimod.Modification((CVID)((int)CVID.UNIMOD_unimod_root_node + unimodId))
            ?? throw new BlibException(false,
                $"UniMod:{unimodId.ToString(CultureInfo.InvariantCulture)} not found in Unimod database");

        // cpp delta_composition format is "H(2) C(2) O", which our Formula parser handles after
        // stripping parens around counts.
        var compStr = mod.DeltaComposition;
        double mass;
        if (string.IsNullOrWhiteSpace(compStr))
        {
            mass = mod.DeltaMonoisotopicMass;
        }
        else
        {
            try
            {
                mass = ComputeCompositionMass(compStr);
            }
            catch
            {
                // Fall back to the obo's text mass if the composition can't be parsed (e.g.
                // labelled isotopes or unsupported brick syntax).
                mass = mod.DeltaMonoisotopicMass;
            }
        }
        _unimodMassCache[unimodId] = mass;
        return mass;
    }

    /// <summary>
    /// Compute the monoisotopic mass of a Unimod composition string, handling both elemental
    /// terms (e.g. <c>"H(2) C(2) O"</c>) and brick aliases (e.g. <c>"Hex(9) HexNAc(2)"</c>).
    /// cpp parity: <c>Unimod.cpp</c> defines a brick table that maps short names to elemental
    /// formulas; we replicate the same table so summed masses match cpp byte-for-byte.
    /// </summary>
    private static double ComputeCompositionMass(string composition)
    {
        var formula = new Formula();
        int i = 0;
        while (i < composition.Length)
        {
            // skip whitespace
            while (i < composition.Length && char.IsWhiteSpace(composition[i])) i++;
            if (i >= composition.Length) break;

            // parse term name: continue until '(' or whitespace
            int nameStart = i;
            while (i < composition.Length && composition[i] != '(' && !char.IsWhiteSpace(composition[i]))
                i++;
            string name = composition[nameStart..i];

            // optional "(count)"
            int count = 1;
            while (i < composition.Length && char.IsWhiteSpace(composition[i])) i++;
            if (i < composition.Length && composition[i] == '(')
            {
                int countStart = i + 1;
                int closeIdx = composition.IndexOf(')', countStart);
                if (closeIdx < 0)
                    throw new FormatException($"Unbalanced '(' in composition: {composition}");
                count = int.Parse(composition[countStart..closeIdx], NumberStyles.Integer, CultureInfo.InvariantCulture);
                i = closeIdx + 1;
            }

            if (_brickFormulae.TryGetValue(name, out var brickStr))
            {
                var brick = new Formula(brickStr);
                formula += brick * count;
            }
            else
            {
                // treat as a regular element symbol (single-letter or two-letter)
                formula += new Formula(name + count.ToString(CultureInfo.InvariantCulture));
            }
        }
        return formula.MonoisotopicMass;
    }

    // cpp parity: Unimod.cpp brick table.
    private static readonly Dictionary<string, string> _brickFormulae = new(StringComparer.Ordinal)
    {
        ["Hex"] = "H10 C6 O5",
        ["HexN"] = "H11 C6 O4 N1",
        ["HexNAc"] = "H13 C8 N1 O5",
        ["dHex"] = "C6 H10 O4",
        ["HexA"] = "C6 H8 O6",
        ["Kdn"] = "C9 H14 O8",
        ["Kdo"] = "C8 H12 O7",
        ["NeuAc"] = "C11 H17 N1 O8",
        ["NeuGc"] = "C11 H17 N1 O9",
        ["Pent"] = "C5 H8 O4",
        ["Water"] = "H2 O1",
        ["Phos"] = "H1 P1 O3",
        ["Sulf"] = "S1 O3",
        ["Hep"] = "C7 H12 O6",
        ["Me"] = "C1 H2",
        ["13C"] = "_13C1",
        ["2H"] = "_2H1",
        ["18O"] = "_18O1",
        ["15N"] = "_15N1",
    };

    /// <summary>
    /// Records a modification, merging it with the previous one when both are on the same
    /// residue. A merged row keeps the summed mass and no Unimod id: two modifications on one
    /// residue have no single identity.
    /// </summary>
    private static void AddOrMergeMod(List<SeqMod> mods, int position, double deltaMass,
                                      int? unimodId = null)
    {
        if (mods.Count > 0 && mods[mods.Count - 1].Position == position)
            mods[mods.Count - 1] = new SeqMod(position, mods[mods.Count - 1].DeltaMass + deltaMass);
        else
            mods.Add(new SeqMod(position, deltaMass, unimodId));
    }

    private static int ClosingBracket(string name, char symbol, int pos)
    {
        char close = symbol == '(' ? ')' : ']';
        int par = 1;
        int end;
        for (end = pos + 1; end < name.Length; end++)
        {
            char s = name[end];
            if (s == close)
            {
                par--;
                if (par == 0) break;
            }
            else if (s == symbol)
            {
                par++;
            }
        }
        return end;
    }

    // --- RetentionTimes insert ----------------------------------------------------------

    private void BindAndExecRtInsert(int refSpectraId, RtPsm psm, int bestSpectrum)
    {
        // cpp parity: every time is written, zero included, and the CCS and high-energy
        // offset are 0 rather than NULL.
        BlibMaker.Writer.AddRetentionTime(refSpectraId, psm.FileId, (double)psm.Rt, (double)psm.RtStart, (double)psm.RtEnd,
            psm.Score, bestSpectrum != 0,
            (double)psm.IonMobility, 0.0, 0.0,
            (int)(psm.IonMobility > 0 ? _ionMobilityType : IonMobilityType.None));
    }

    // --- internal types -----------------------------------------------------------------

    /// <summary>cpp parity: anonymous <c>RtPSM</c> struct at DiaNNSpecLibReader.cpp:40.</summary>
    internal sealed class RtPsm
    {
        public float Rt;
        public float RtStart;
        public float RtEnd;
        public int FileId;
        public float Score;
        public float IonMobility;
    }

    /// <summary>cpp parity: <c>Product</c> class at DiaNNSpecLibReader.cpp:278.</summary>
    internal sealed class Product
    {
        public float Mz;
        public float Height;
        // charge, type, index, loss are 1-byte fields in the cpp Product; we only need mz+height.

        public const int CppSizeofBytes = 4 /*mz*/ + 4 /*height*/ + 4 /*4 chars padded to 4*/;
    }

    /// <summary>cpp parity: <c>Peptide</c> class at DiaNNSpecLibReader.cpp:308.</summary>
    internal sealed class Peptide
    {
        public int Index;
        public int Charge;
        public int Length;
        public float Mz;
        public float IRT;
        public float SRT;
        public float LibQValue;
        public float IIM;
        public float SIM;
        public List<Product> Fragments { get; } = new();

        public void Read(BinaryReader r, int version)
        {
            Index = r.ReadInt32();
            Charge = r.ReadInt32();
            Length = r.ReadInt32();
            Mz = r.ReadSingle();
            IRT = r.ReadSingle();
            SRT = r.ReadSingle();
            if (version <= -2)
            {
                LibQValue = r.ReadSingle();
                IIM = r.ReadSingle();
                SIM = r.ReadSingle();
            }

            // cpp parity: read_vector<Product> — int32 count + raw bytes. We deserialise each
            // Product as 4 (mz) + 4 (height) + 4 (char charge,type,index,loss) bytes.
            int count = r.ReadInt32();
            Fragments.Capacity = count;
            for (int i = 0; i < count; i++)
            {
                var p = new Product
                {
                    Mz = r.ReadSingle(),
                    Height = r.ReadSingle(),
                };
                // skip the four 1-byte trailers
                r.ReadByte(); r.ReadByte(); r.ReadByte(); r.ReadByte();
                Fragments.Add(p);
            }
        }
    }

    /// <summary>cpp parity: <c>Isoform</c> class at DiaNNSpecLibReader.cpp:347.</summary>
    internal sealed class Isoform
    {
        public string Id = string.Empty;
        public string Name = string.Empty;
        public string Gene = string.Empty;

        public void Read(BinaryReader r, int version)
        {
            _ = version;
            int sp = r.ReadInt32();
            _ = sp;
            int size = r.ReadInt32();

            Id = ReadString(r);
            Name = ReadString(r);
            Gene = ReadString(r);
            r.ReadInt32(); // name_index
            r.ReadInt32(); // gene_index
            for (int i = 0; i < size; i++)
            {
                r.ReadInt32(); // precursor index
            }
        }
    }

    /// <summary>cpp parity: <c>PG</c> class at DiaNNSpecLibReader.cpp:387.</summary>
    internal sealed class PG
    {
        public string Ids = string.Empty;

        public void Read(BinaryReader r, int version)
        {
            _ = version;
            int sizeP = r.ReadInt32();

            Ids = ReadString(r);
            ReadString(r); // names
            ReadString(r); // genes
            ReadIntVector(r); // name_indices
            ReadIntVector(r); // gene_indices
            ReadIntVector(r); // precursors

            for (int i = 0; i < sizeP; i++)
                r.ReadInt32();
        }
    }

    /// <summary>cpp parity: <c>Library::Entry</c> class at DiaNNSpecLibReader.cpp:443.</summary>
    internal sealed class Entry
    {
        public readonly Peptide Target = new();
        public readonly Peptide Decoy = new();
        public bool HasDecoy;
        public EntryFlags EntryFlags;
        public int Proteotypic;
        public int PidIndex;
        public string Name = string.Empty;

        /// <summary>The library's own modified sequence, when the format has one. Null for the
        /// binary speclib, whose entries carry only <see cref="Name"/>.</summary>
        public string? ModifiedSequence;
        public float PgQValue;
        public float PtmQValue;
        public float SiteConf;

        // temporary state shared with parseFile
        public float BestQValue;
        public RtPsm? BestPsm;

        public void Read(BinaryReader r, int version)
        {
            Target.Read(r, version);
            int dc = r.ReadInt32();
            HasDecoy = dc != 0;
            if (HasDecoy) Decoy.Read(r, version);

            int ff = r.ReadInt32();
            int prt = r.ReadInt32();
            EntryFlags = (EntryFlags)ff;
            Proteotypic = prt;
            PidIndex = r.ReadInt32();
            Name = ReadString(r);
            if (version <= -3)
            {
                PgQValue = r.ReadSingle();
                PtmQValue = r.ReadSingle();
                SiteConf = r.ReadSingle();
            }
        }
    }

    /// <summary>cpp parity: <c>Library</c> class at DiaNNSpecLibReader.cpp:422.</summary>
    internal sealed class Library
    {
        public string Name = string.Empty;
        public string FastaNames = string.Empty;
        public double IRtMin;
        public double IRtMax;
        public bool GenDecoys;
        public bool GenCharges;
        public bool InferProteotypicity;
        public List<Isoform> Proteins { get; } = new();
        public List<PG> ProteinIds { get; } = new();
        public List<string> Precursors { get; } = new();
        public List<string> Names { get; } = new();
        public List<string> Genes { get; } = new();
        public List<Entry> Entries { get; } = new();
        public Dictionary<string, Entry> EntryByName { get; } = new(StringComparer.Ordinal);

        public void Read(BinaryReader r)
        {
            int gd = 0;
            int version = r.ReadInt32();
            if (version >= 0)
            {
                gd = version;
                version = 0;
            }
            else
            {
                gd = r.ReadInt32();
            }

            if (version < LatestSupportedVersion)
                Verbosity.Error($"speclib file has version {(-version).ToString(CultureInfo.InvariantCulture)}, " +
                    $"but BiblioSpec only supports up to version {(-LatestSupportedVersion).ToString(CultureInfo.InvariantCulture)}");
            else
                Verbosity.Debug($"speclib file has version {(-version).ToString(CultureInfo.InvariantCulture)}");

            int gc = r.ReadInt32();
            int ip = r.ReadInt32();
            GenDecoys = gd != 0;
            GenCharges = gc != 0;
            InferProteotypicity = ip != 0;

            Name = ReadString(r);
            FastaNames = ReadString(r);

            ReadArray(r, Proteins, version, (rd, v) => { var x = new Isoform(); x.Read(rd, v); return x; });
            ReadArray(r, ProteinIds, version, (rd, v) => { var x = new PG(); x.Read(rd, v); return x; });

            ReadStrings(r, Precursors);
            ReadStrings(r, Names);
            ReadStrings(r, Genes);

            IRtMin = r.ReadDouble();
            IRtMax = r.ReadDouble();

            ReadArray(r, Entries, version, (rd, v) => { var x = new Entry(); x.Read(rd, v); return x; });

            // cpp parity: DiaNNSpecLibReader.cpp:512 — precursor names should line up with entries.
            for (int i = 0; i < Entries.Count; i++)
            {
                if (i < Precursors.Count && Entries[i].Name != Precursors[i])
                {
                    Verbosity.Error($"Precursor mismatch between {Entries[i].Name} and {Precursors[i]} in speclib file");
                }
                EntryByName[Entries[i].Name] = Entries[i];
            }

            // cpp parity: DiaNNSpecLibReader.cpp:523 — optional elution_groups vector tail.
            if (version <= -1 && r.BaseStream.Position < r.BaseStream.Length)
            {
                int egCount = r.ReadInt32();
                r.BaseStream.Seek((long)egCount * sizeof(int), SeekOrigin.Current);
            }
        }
    }

    // cpp parity: DiaNNSpecLibReader.cpp:56 read_string.
    private static string ReadString(BinaryReader r)
    {
        int size = r.ReadInt32();
        if (size <= 0) return string.Empty;
        var bytes = r.ReadBytes(size);
        // cpp uses std::string which is byte-based; DIA-NN stores ASCII/UTF-8 fields.
        return Encoding.UTF8.GetString(bytes);
    }

    // cpp parity: DiaNNSpecLibReader.cpp:64 read_array<T>.
    private static void ReadArray<T>(BinaryReader r, List<T> dst, int version, Func<BinaryReader, int, T> factory)
    {
        int size = r.ReadInt32();
        if (size <= 0) return;
        dst.Capacity = size;
        for (int i = 0; i < size; i++)
            dst.Add(factory(r, version));
    }

    // cpp parity: DiaNNSpecLibReader.cpp:73 read_strings.
    private static void ReadStrings(BinaryReader r, List<string> dst)
    {
        int size = r.ReadInt32();
        if (size <= 0) return;
        dst.Capacity = size;
        for (int i = 0; i < size; i++)
            dst.Add(ReadString(r));
    }

    // cpp parity: DiaNNSpecLibReader.cpp:48 read_vector specialised for int32.
    private static void ReadIntVector(BinaryReader r)
    {
        int size = r.ReadInt32();
        if (size <= 0) return;
        r.BaseStream.Seek((long)size * sizeof(int), SeekOrigin.Current);
    }

    // --- inner spec reader --------------------------------------------------------------

    /// <summary>
    /// Spec-file reader that returns peaks straight off the parsed <see cref="Entry"/>. cpp
    /// parity: DiaNNSpecLibReader.cpp:1314 <c>getSpectrum(int identifier, ...)</c> override.
    /// </summary>
    private sealed class DiaNNSpecLibSpecReader : SpecFileReaderBase
    {
        private readonly Library _lib;

        public DiaNNSpecLibSpecReader(Library lib)
        {
            _lib = lib;
        }

        public override void OpenFile(string path, bool mzSort = false) { /* no-op */ }
        public override SpecIdType IdType { set { /* no-op */ } }

        public override bool GetSpectrum(int identifier, SpecData returnData, SpecIdType findBy, bool getPeaks = true)
        {
            ArgumentNullException.ThrowIfNull(returnData);
            if (identifier < 0 || identifier >= _lib.Entries.Count) return false;
            var entry = _lib.Entries[identifier];

            returnData.Charge = entry.Target.Charge;
            returnData.Id = entry.Target.Index;
            returnData.NumPeaks = entry.Target.Fragments.Count;
            returnData.Mz = entry.Target.Mz;
            if (entry.BestPsm != null)
            {
                returnData.RetentionTime = entry.BestPsm.Rt;
                returnData.StartTime = entry.BestPsm.RtStart;
                returnData.EndTime = entry.BestPsm.RtEnd;
                returnData.IonMobility = entry.BestPsm.IonMobility;
                if (returnData.IonMobility > 0)
                    returnData.IonMobilityType = IonMobilityType.InverseReducedVsecPerCm2;
            }

            if (!getPeaks) return true;

            returnData.Mzs = new double[returnData.NumPeaks];
            returnData.Intensities = new float[returnData.NumPeaks];
            for (int i = 0; i < returnData.NumPeaks; i++)
            {
                var product = entry.Target.Fragments[i];
                returnData.Mzs[i] = product.Mz;
                returnData.Intensities[i] = product.Height;
            }
            return true;
        }

        public override bool GetSpectrum(string identifier, SpecData returnData, bool getPeaks = true) => false;
        public override bool GetNextSpectrum(SpecData returnData, bool getPeaks = true) => false;
    }
}
