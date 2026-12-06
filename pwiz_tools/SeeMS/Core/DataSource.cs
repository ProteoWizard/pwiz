/*
 * Original author: Matt Chambers <matt.chambers .@. vanderbilt.edu>
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2009 Vanderbilt University - Nashville, TN 37232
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

using System.Globalization;
using Pwiz.Data.Common.Cv;
using Pwiz.Data.MsData;
using Pwiz.Data.MsData.Readers;
using Pwiz.Data.MsData.Spectra;

namespace Pwiz.SeeMS;

/// <summary>One field of a native id format, e.g. "scan" of "controllerType=0 controllerNumber=1 scan=42".</summary>
internal sealed record NativeIdField(string Key, bool IsNumeric)
{
    public string Header => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(Key);
}

/// <summary>
/// An open run: its MSData, the rows listed for its spectra and chromatograms, and the lock that
/// keeps the readers to one caller at a time (the metadata loader runs on a background thread
/// while graphs read binary data on the UI thread, and vendor readers are not thread-safe).
/// </summary>
internal sealed class ManagedDataSource : IDisposable
{
    private ManagedDataSource(MSDataRunPath runPath, MSData msData)
    {
        RunPath = runPath;
        MSData = msData;
        Name = msData.Run.Id;
        NativeIdFields = ReadNativeIdFields(msData);
    }

    public MSDataRunPath RunPath { get; }
    public MSData MSData { get; }

    /// <summary>The run id, or a longer name when two open runs share one.</summary>
    public string Name { get; set; }

    public object SyncRoot { get; } = new();

    public ISpectrumList SpectrumList => MSData.Run.SpectrumList!;
    public IChromatogramList ChromatogramList => MSData.Run.ChromatogramList!;

    /// <summary>The fields of the file's native id format, shown as spectrum list columns.</summary>
    public IReadOnlyList<NativeIdField> NativeIdFields { get; }

    public List<SpectrumRow> SpectrumRows { get; } = new();
    public List<ChromatogramRow> ChromatogramRows { get; } = new();

    /// <summary>Set once every spectrum and chromatogram row has been read.</summary>
    public bool IsFullyLoaded { get; set; }

    // The built-in formats plus every vendor reader, as MSConvertGUI has. Rebuilt per open, so the
    // Bruker reader takes the current "Combine ion mobility spectra" setting.
    private static ReaderList CreateReaderList(AppSettings settings)
    {
        var list = Pwiz.Vendor.Thermo.ThermoReaderRegistration.CreateDefaultWithThermo();
        list.Add(new Pwiz.Vendor.Bruker.Reader_Bruker { CombineIonMobilitySpectra = settings.CombineIonMobilitySpectra });
        list.Add(new Pwiz.Vendor.Waters.Reader_Waters());
        list.Add(new Pwiz.Vendor.Agilent.Reader_Agilent());
        list.Add(new Pwiz.Vendor.Sciex.Reader_Sciex());
        list.Add(new Pwiz.Vendor.Shimadzu.Reader_Shimadzu());
        list.Add(new Pwiz.Vendor.UIMF.Reader_UIMF());
        list.Add(new Pwiz.Vendor.UNIFI.Reader_UNIFI());
        list.Add(new Pwiz.Vendor.Mobilion.Reader_Mobilion());
        return list;
    }

    /// <summary>Each reader's type name with each of its file extensions, for the open window.</summary>
    public static IEnumerable<(string Type, string Extension)> FileExtensionsByType()
    {
        return CreateReaderList(AppSettings.Current).Readers
                                                    .Where(reader => reader.FileExtensions is not null)
                                                    .SelectMany(reader => reader.FileExtensions.Select(extension => (reader.TypeName, extension)));
    }

    /// <summary>The ids of the runs in a file; most files have one.</summary>
    public static IReadOnlyList<string> ReadRunIds(string path)
    {
        // Not ReaderList.ReadIds: for a file of one run it lists the spectrum ids, not the run.
        var reader = CreateReaderList(AppSettings.Current).IdentifyReader(path, null);
        if (reader is IMultiSampleReader multiSample)
            return multiSample.EnumerateSampleNames(path);
        return new[] { Path.GetFileNameWithoutExtension(path) };
    }

    /// <summary>Opens one run with the reader settings the View menu chooses. Slow: reads the file's metadata.</summary>
    public static ManagedDataSource Open(MSDataRunPath runPath, AppSettings settings)
    {
        // Some mass spec "files" are really directories.
        if (!File.Exists(runPath.Filepath) && !Directory.Exists(runPath.Filepath))
            throw new FileNotFoundException("Data source not found: " + runPath.Filepath, runPath.Filepath);

        var msData = new MSData();
        CreateReaderList(settings).Read(runPath.Filepath, msData, settings.CreateReaderConfig(runPath.RunIndex));

        // Empty lists rather than nulls keep the callers simple.
        msData.Run.SpectrumList ??= new SpectrumListSimple();
        msData.Run.ChromatogramList ??= new ChromatogramListSimple();
        return new ManagedDataSource(runPath, msData);
    }

    private static List<NativeIdField> ReadNativeIdFields(MSData msData)
    {
        // The first source file isn't necessarily the useful one (Agilent MSCalibration.bin, say).
        var format = CVID.MS_scan_number_only_nativeID_format;
        foreach (var sourceFile in msData.FileDescription.SourceFiles)
        {
            format = sourceFile.Params.CvParamChild(CVID.MS_native_spectrum_identifier_format).Cvid;
            if (format != CVID.MS_no_nativeID_format)
                break;
        }

        var fields = new List<NativeIdField>();
        if (format is CVID.CVID_Unknown or CVID.MS_no_nativeID_format)
            return fields;

        // The definition reads "Native format defined by scan=xsd:nonNegativeInteger." and the like.
        var definition = new CVTermInfo(format).Def.Replace("Native format defined by ", string.Empty, StringComparison.Ordinal).TrimEnd('.');
        foreach (var pair in definition.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var nameValue = pair.Split('=');
            if (nameValue.Length != 2)
                continue;
            fields.Add(new NativeIdField(nameValue[0], nameValue[0] != "file" && !nameValue[1].Contains("string", StringComparison.Ordinal)));
        }
        return fields;
    }

    /// <summary>
    /// Reads the row of every spectrum and chromatogram not read yet, reporting progress as
    /// (status, percent), and passing each batch of new rows to <paramref name="addRows"/>.
    /// </summary>
    public void LoadAllRows(Action<string, int> progress,
                            Action<IReadOnlyList<ChromatogramRow>, IReadOnlyList<SpectrumRow>> addRows, CancellationToken cancellation)
    {
        var chromatogramIndexes = new HashSet<int>(ChromatogramRows.Select(row => row.Index));
        var chromatogramBatch = new List<ChromatogramRow>();
        int chromatogramCount = ChromatogramList.Count;
        for (int i = 0; i < chromatogramCount; ++i)
        {
            cancellation.ThrowIfCancellationRequested();
            if (chromatogramIndexes.Contains(i))
                continue;
            lock (SyncRoot)
                chromatogramBatch.Add(ChromatogramRow.Create(this, ChromatogramList.GetChromatogram(i)));
        }
        if (chromatogramBatch.Count > 0)
            addRows(chromatogramBatch, Array.Empty<SpectrumRow>());

        var spectrumIndexes = new HashSet<int>(SpectrumRows.Select(row => row.Index));
        int spectrumCount = SpectrumList.Count;
        var batch = new List<SpectrumRow>();
        for (int i = 0; i < spectrumCount; ++i)
        {
            cancellation.ThrowIfCancellationRequested();
            if (spectrumIndexes.Contains(i))
                continue;
            Spectrum spectrum;
            lock (SyncRoot)
                spectrum = SpectrumList.GetSpectrum(i, getBinaryData: false);
            batch.Add(SpectrumRow.Create(this, spectrum));

            // The first rows go out quickly so the list is not empty while a large file loads.
            if (batch.Count >= (i < 1000 ? 100 : 5000) || i + 1 == spectrumCount)
            {
                addRows(Array.Empty<ChromatogramRow>(), batch);
                batch = new List<SpectrumRow>();
                progress(string.Format(CultureInfo.CurrentCulture, "Loading spectra from {0} ({1} of {2})...", Name, i + 1, spectrumCount),
                         (int) ((i + 1L) * 100 / spectrumCount));
            }
        }
        if (batch.Count > 0)
            addRows(Array.Empty<ChromatogramRow>(), batch);
    }

    public void Dispose() => MSData.Dispose();
}
