using Pwiz.Data.Common.Cv;
using Pwiz.Data.Common.Params;
using Pwiz.Data.MsData.Processing;
using Pwiz.Data.MsData.Sources;

namespace Pwiz.Data.MsData.Spectra;

/// <summary>
/// How detailed a spectrum/chromatogram result must be. Higher levels cost more to produce.
/// Port of pwiz::msdata::DetailLevel.
/// </summary>
public enum DetailLevel
{
    /// <summary>Only instantly-available metadata (index, id).</summary>
    InstantMetadata,
    /// <summary>Fast metadata (no I/O beyond what's already cached).</summary>
    FastMetadata,
    /// <summary>Full metadata including default array length (may require reading binary array headers).</summary>
    FullMetadata,
    /// <summary>Full data including decoded binary arrays.</summary>
    FullData,
}

/// <summary>Sentinel for "no index assigned".</summary>
public static class SpectrumConstants
{
    /// <summary>Sentinel for <see cref="SpectrumIdentity.Index"/> / <see cref="ChromatogramIdentity.Index"/> when no index is known.</summary>
    public const int IdentityIndexNone = -1;
}

/// <summary>Identifying metadata for a spectrum. Port of pwiz::msdata::SpectrumIdentity.</summary>
public class SpectrumIdentity
{
    /// <summary>Zero-based position in the containing SpectrumList; −1 if unassigned.</summary>
    public int Index { get; set; } = SpectrumConstants.IdentityIndexNone;

    /// <summary>Vendor-native id for this spectrum.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>MALDI spot id if applicable.</summary>
    public string SpotId { get; set; } = string.Empty;

    /// <summary>Byte offset of this spectrum in the source file (file-backed impls only).</summary>
    public long SourceFilePosition { get; set; } = -1;
}

/// <summary>A single spectrum with metadata and binary-data arrays. Port of pwiz::msdata::Spectrum.</summary>
public sealed class Spectrum : SpectrumIdentity
{
    /// <summary>ParamContainer interface for this spectrum (CVParams, UserParams, group refs).</summary>
    public ParamContainer Params { get; } = new();

    /// <summary>Default length of the binary data arrays below.</summary>
    public int DefaultArrayLength { get; set; }

    /// <summary>
    /// True when the spectrum list that returned this spectrum keeps it and may return the same
    /// instance on a later read (an in-memory list, or a cache). A caller must then leave its
    /// binary arrays in place, for example by copying rather than
    /// <see cref="DetachableList{T}.Detach"/>.
    /// </summary>
    public bool RetainedByList { get; set; }

    /// <summary>Data processing step that produced this spectrum.</summary>
    public DataProcessing? DataProcessing { get; set; }

    /// <summary>Source file (if different from the MSData document's default).</summary>
    public SourceFile? SourceFile { get; set; }

    /// <summary>Scan list (acquisition metadata).</summary>
    public ScanList ScanList { get; set; } = new();

    /// <summary>Precursor ions (for MS/MS).</summary>
    public List<Precursor> Precursors { get; } = new();

    /// <summary>Product ions (for SRM).</summary>
    public List<Product> Products { get; } = new();

    /// <summary>Binary arrays (m/z, intensity, etc.) — doubles.</summary>
    public List<BinaryDataArray> BinaryDataArrays { get; } = new();

    /// <summary>Binary arrays of int64 values (non-mzML-required extensions).</summary>
    public List<IntegerDataArray> IntegerDataArrays { get; } = new();

    /// <summary>Why the binary data could not be read, or null. An array that could not be read
    /// is left empty, and <see cref="SpectrumListSimple"/> throws this when asked for the data.</summary>
    internal Exception? BinaryDataError { get; set; }

    /// <summary>True iff all fields (identity, params, arrays) are empty.</summary>
    public bool IsEmpty =>
        Index == SpectrumConstants.IdentityIndexNone
        && string.IsNullOrEmpty(Id)
        && string.IsNullOrEmpty(SpotId)
        && SourceFilePosition == -1
        && Params.IsEmpty
        && DefaultArrayLength == 0
        && DataProcessing is null
        && SourceFile is null
        && ScanList.IsEmpty
        && Precursors.Count == 0
        && Products.Count == 0
        && BinaryDataArrays.Count == 0
        && IntegerDataArrays.Count == 0;

    /// <summary>
    /// Shallow copy: a new <see cref="Spectrum"/> whose scalar fields (notably
    /// <see cref="SpectrumIdentity.Index"/>) are independent, while params, scan list,
    /// precursors, products and binary arrays are shared with the original.
    /// </summary>
    /// <remarks>
    /// For list wrappers that reorder or subset an inner list and must hand out a spectrum
    /// carrying its new position. cpp copies the whole Spectrum for exactly this reason
    /// (<c>SpectrumList_Filter.cpp:150-151</c>); mutating the inner list's instance instead
    /// would corrupt the unwrapped list, whose spectra a caller can still hold. Sharing the
    /// heavy sub-objects keeps the copy cheap - only the identity is being changed.
    /// </remarks>
    public Spectrum ShallowCopy() => (Spectrum)MemberwiseClone();

    /// <summary>
    /// Deep copy: a new <see cref="Spectrum"/> sharing nothing a caller can change through it -
    /// params, scan list, precursors, products and binary arrays are all copied.
    /// </summary>
    /// <remarks>
    /// For lists that store their spectra and would otherwise hand the stored instance to every
    /// caller. The analysis wrappers modify the spectrum they read in place (an m/z shift adds to
    /// the m/z array and its CV params), so a second read of a stored instance through the same
    /// wrapper applies the change twice. Document-level references - param groups, data
    /// processing, source files and instrument configurations - are shared, as they belong to
    /// the document, not the spectrum.
    /// </remarks>
    public Spectrum DeepCopy()
    {
        var copy = new Spectrum
        {
            Index = Index,
            Id = Id,
            SpotId = SpotId,
            SourceFilePosition = SourceFilePosition,
            DefaultArrayLength = DefaultArrayLength,
            DataProcessing = DataProcessing,
            SourceFile = SourceFile,
            ScanList = CopyOf(ScanList),
            BinaryDataError = BinaryDataError,
        };
        CopyParams(Params, copy.Params);
        copy.Precursors.AddRange(Precursors.Select(CopyOf));
        copy.Products.AddRange(Products.Select(p => new Product { IsolationWindow = CopyParams(p.IsolationWindow, new IsolationWindow()) }));
        copy.BinaryDataArrays.AddRange(BinaryDataArrays.Select(a =>
        {
            var c = CopyParams(a, new BinaryDataArray { DataProcessing = a.DataProcessing });
            c.Data.AddRange(a.Data);
            return c;
        }));
        copy.IntegerDataArrays.AddRange(IntegerDataArrays.Select(a =>
        {
            var c = CopyParams(a, new IntegerDataArray { DataProcessing = a.DataProcessing });
            c.Data.AddRange(a.Data);
            return c;
        }));
        return copy;
    }

    private static ScanList CopyOf(ScanList scanList)
    {
        var copy = CopyParams(scanList, new ScanList());
        copy.Scans.AddRange(scanList.Scans.Select(s =>
        {
            var c = CopyParams(s, new Scan
            {
                SourceFile = s.SourceFile,
                ExternalSpectrumId = s.ExternalSpectrumId,
                SpectrumId = s.SpectrumId,
                InstrumentConfiguration = s.InstrumentConfiguration,
            });
            c.ScanWindows.AddRange(s.ScanWindows.Select(w => CopyParams(w, new ScanWindow())));
            return c;
        }));
        return copy;
    }

    private static Precursor CopyOf(Precursor precursor)
    {
        var copy = CopyParams(precursor, new Precursor
        {
            SourceFile = precursor.SourceFile,
            ExternalSpectrumId = precursor.ExternalSpectrumId,
            SpectrumId = precursor.SpectrumId,
            IsolationWindow = CopyParams(precursor.IsolationWindow, new IsolationWindow()),
            Activation = CopyParams(precursor.Activation, new Activation()),
        });
        copy.SelectedIons.AddRange(precursor.SelectedIons.Select(si => CopyParams(si, new SelectedIon())));
        return copy;
    }

    /// <summary>Gives <paramref name="target"/> its own copy of every CV and user param in
    /// <paramref name="source"/>, and the same param group references.</summary>
    private static T CopyParams<T>(ParamContainer source, T target) where T : ParamContainer
    {
        target.ParamGroups.AddRange(source.ParamGroups);
        target.CVParams.AddRange(source.CVParams.Select(p => new CVParam(p.Cvid, p.Value, p.Units)));
        target.UserParams.AddRange(source.UserParams.Select(p => new UserParam(p.Name, p.Value, p.Type, p.Units)));
        return target;
    }

    /// <summary>True iff the spectrum has any populated binary data.</summary>
    public bool HasBinaryData =>
        BinaryDataArrays.Count > 0 || IntegerDataArrays.Count > 0;

    /// <summary>Returns the spectrum's x-axis binary array, or null.</summary>
    /// <remarks>
    /// Matches <see cref="CVID.MS_wavelength_array"/> as well as <see cref="CVID.MS_m_z_array"/>,
    /// exactly as cpp's <c>Spectrum::getMZArray()</c> does: a diode-array trace from the Agilent,
    /// Thermo or Bruker readers carries wavelengths on the axis where a mass spectrum carries m/z,
    /// and callers that plot or measure that axis want it either way. Callers that must not treat
    /// a UV trace as a mass spectrum test for it - see
    /// <see cref="Spectra.SpectrumListBase.HasNonMzOrderingAxis"/>.
    /// </remarks>
    public BinaryDataArray? GetMZArray()
    {
        foreach (var arr in BinaryDataArrays)
        {
            if (arr.HasCVParam(CVID.MS_m_z_array) || arr.HasCVParam(CVID.MS_wavelength_array))
                return arr;
        }
        return null;
    }

    /// <summary>Returns the intensity binary array (<see cref="CVID.MS_intensity_array"/>), or null.</summary>
    public BinaryDataArray? GetIntensityArray() => GetArrayByCvid(CVID.MS_intensity_array);

    /// <summary>Returns the first binary array tagged with <paramref name="arrayType"/>, or null.</summary>
    /// <param name="arrayType">The CV term identifying the array (e.g. <see cref="CVID.MS_m_z_array"/>).</param>
    /// <param name="allowChildTerm">If true, any child of <paramref name="arrayType"/> matches.</param>
    public BinaryDataArray? GetArrayByCvid(CVID arrayType, bool allowChildTerm = false)
    {
        foreach (var arr in BinaryDataArrays)
        {
            if (allowChildTerm ? arr.HasCVParamChild(arrayType) : arr.HasCVParam(arrayType))
                return arr;
        }
        return null;
    }

    /// <summary>Copies m/z and intensity arrays into a flat list of <see cref="MZIntensityPair"/>.</summary>
    public void GetMZIntensityPairs(List<MZIntensityPair> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        output.Clear();
        var mz = GetMZArray();
        var inten = GetIntensityArray();
        if (mz is null || inten is null) return;
        int n = System.Math.Min(mz.Data.Count, inten.Data.Count);
        output.Capacity = System.Math.Max(output.Capacity, n);
        for (int i = 0; i < n; i++)
            output.Add(new MZIntensityPair(mz.Data[i], inten.Data[i]));
    }

    /// <summary>Replaces the m/z and intensity arrays from a list of pairs.</summary>
    public void SetMZIntensityPairs(IReadOnlyList<MZIntensityPair> input, CVID intensityUnits)
    {
        ArgumentNullException.ThrowIfNull(input);
        var mz = new double[input.Count];
        var inten = new double[input.Count];
        for (int i = 0; i < input.Count; i++) { mz[i] = input[i].Mz; inten[i] = input[i].Intensity; }
        SetMZIntensityArrays(mz, inten, intensityUnits);
    }

    /// <summary>Replaces the m/z and intensity arrays. Sizes must match.</summary>
    public void SetMZIntensityArrays(IReadOnlyList<double> mz, IReadOnlyList<double> intensity, CVID intensityUnits)
    {
        ArgumentNullException.ThrowIfNull(mz);
        ArgumentNullException.ThrowIfNull(intensity);
        if (mz.Count != intensity.Count)
            throw new ArgumentException("m/z and intensity arrays must have the same size.");

        var mzArray = EnsureArray(CVID.MS_m_z_array, CVID.MS_m_z);
        var intArray = EnsureArray(CVID.MS_intensity_array, intensityUnits);

        mzArray.Data.Clear();
        mzArray.Data.AddRange(mz);
        intArray.Data.Clear();
        intArray.Data.AddRange(intensity);
        DefaultArrayLength = mz.Count;
    }

    private BinaryDataArray EnsureArray(CVID arrayType, CVID unitCvid)
    {
        var arr = GetArrayByCvid(arrayType);
        if (arr is not null) return arr;
        arr = new BinaryDataArray();
        arr.Set(arrayType, "", unitCvid);
        BinaryDataArrays.Add(arr);
        return arr;
    }

    // ----- cpp/CLI-shaped pass-throughs to Params -----
    // SeeMS and other downstream code spell these on the Spectrum directly (no .Params.
    // middle accessor). The pwiz-sharp idiom is via .Params; both shapes are supported.

    /// <inheritdoc cref="ParamContainer.CvParam(CVID)"/>
    public CVParam CvParam(CVID cvid) => Params.CvParam(cvid);
    /// <inheritdoc cref="ParamContainer.CvParamChild(CVID)"/>
    public CVParam CvParamChild(CVID cvid) => Params.CvParamChild(cvid);
    /// <inheritdoc cref="ParamContainer.CvParamChildren(CVID)"/>
    public List<CVParam> CvParamChildren(CVID cvid) => Params.CvParamChildren(cvid);
    /// <inheritdoc cref="ParamContainer.HasCVParam(CVID)"/>
    public bool HasCVParam(CVID cvid) => Params.HasCVParam(cvid);
    /// <inheritdoc cref="ParamContainer.HasCVParamChild(CVID)"/>
    public bool HasCVParamChild(CVID cvid) => Params.HasCVParamChild(cvid);
    /// <inheritdoc cref="ParamContainer.UserParam(string)"/>
    public UserParam UserParam(string name) => Params.UserParam(name);
}

/// <summary>Identifying metadata for a chromatogram. Port of pwiz::msdata::ChromatogramIdentity.</summary>
public class ChromatogramIdentity
{
    /// <summary>Zero-based position in the containing ChromatogramList.</summary>
    public int Index { get; set; } = SpectrumConstants.IdentityIndexNone;

    /// <summary>Vendor-native id for this chromatogram.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Byte offset in the source file (file-backed impls only).</summary>
    public long SourceFilePosition { get; set; } = -1;
}

/// <summary>Legacy pwiz.CLI helper: List of <see cref="TimeIntensityPair"/> populated by
/// <see cref="Chromatogram.GetTimeIntensityPairs(ref TimeIntensityPairList)"/>.</summary>
public sealed class TimeIntensityPairList : List<TimeIntensityPair> { }

/// <summary>A single chromatogram. Port of pwiz::msdata::Chromatogram.</summary>
public sealed class Chromatogram : ChromatogramIdentity
{
    /// <summary>ParamContainer for this chromatogram.</summary>
    public ParamContainer Params { get; } = new();

    /// <summary>Default length of the binary data arrays.</summary>
    public int DefaultArrayLength { get; set; }

    /// <summary>Data-processing step that produced this chromatogram.</summary>
    public DataProcessing? DataProcessing { get; set; }

    /// <summary>Precursor ion (Q1 settings).</summary>
    public Precursor Precursor { get; set; } = new();

    /// <summary>Product ion (Q3 settings).</summary>
    public Product Product { get; set; } = new();

    /// <summary>Why the binary data could not be read, or null. An array that could not be read
    /// is left empty, and <see cref="ChromatogramListSimple"/> throws this when asked for the data.</summary>
    internal Exception? BinaryDataError { get; set; }

    /// <summary>Binary arrays (time, intensity).</summary>
    public List<BinaryDataArray> BinaryDataArrays { get; } = new();

    /// <summary>Integer binary arrays.</summary>
    public List<IntegerDataArray> IntegerDataArrays { get; } = new();

    /// <summary>True iff all fields are empty.</summary>
    public bool IsEmpty =>
        Index == SpectrumConstants.IdentityIndexNone
        && string.IsNullOrEmpty(Id)
        && SourceFilePosition == -1
        && Params.IsEmpty
        && DefaultArrayLength == 0
        && DataProcessing is null
        && Precursor.IsEmpty
        && Product.IsEmpty
        && BinaryDataArrays.Count == 0
        && IntegerDataArrays.Count == 0;

    /// <summary>Returns the time binary array (<see cref="CVID.MS_time_array"/>), or null.</summary>
    public BinaryDataArray? GetTimeArray() => GetArrayByCvid(CVID.MS_time_array);

    /// <summary>Returns the intensity binary array (<see cref="CVID.MS_intensity_array"/>), or null.</summary>
    public BinaryDataArray? GetIntensityArray() => GetArrayByCvid(CVID.MS_intensity_array);

    /// <summary>
    /// Legacy pwiz.CLI overload: fills the caller-provided list (passed by ref) with
    /// (time, intensity) pairs. Port of pwiz.CLI's
    /// <c>Chromatogram::getTimeIntensityPairs(TimeIntensityPairList&amp;)</c>.
    /// </summary>
    public void GetTimeIntensityPairs(ref TimeIntensityPairList pairList)
    {
        pairList ??= new TimeIntensityPairList();
        GetTimeIntensityPairs((List<TimeIntensityPair>)pairList);
    }

    /// <summary>Returns the first binary array tagged with <paramref name="arrayType"/>, or null.</summary>
    public BinaryDataArray? GetArrayByCvid(CVID arrayType)
    {
        foreach (var arr in BinaryDataArrays)
            if (arr.HasCVParam(arrayType)) return arr;
        return null;
    }

    // ----- cpp/CLI-shaped pass-throughs to Params (see Spectrum equivalents) -----
    /// <inheritdoc cref="ParamContainer.CvParam(CVID)"/>
    public CVParam CvParam(CVID cvid) => Params.CvParam(cvid);
    /// <inheritdoc cref="ParamContainer.CvParamChild(CVID)"/>
    public CVParam CvParamChild(CVID cvid) => Params.CvParamChild(cvid);
    /// <inheritdoc cref="ParamContainer.CvParamChildren(CVID)"/>
    public List<CVParam> CvParamChildren(CVID cvid) => Params.CvParamChildren(cvid);
    /// <inheritdoc cref="ParamContainer.HasCVParam(CVID)"/>
    public bool HasCVParam(CVID cvid) => Params.HasCVParam(cvid);
    /// <inheritdoc cref="ParamContainer.HasCVParamChild(CVID)"/>
    public bool HasCVParamChild(CVID cvid) => Params.HasCVParamChild(cvid);
    /// <inheritdoc cref="ParamContainer.UserParam(string)"/>
    public UserParam UserParam(string name) => Params.UserParam(name);

    /// <summary>Copies time and intensity arrays into a flat list of <see cref="TimeIntensityPair"/>.</summary>
    public void GetTimeIntensityPairs(List<TimeIntensityPair> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        output.Clear();
        var t = GetTimeArray();
        var inten = GetIntensityArray();
        if (t is null || inten is null) return;
        int n = System.Math.Min(t.Data.Count, inten.Data.Count);
        output.Capacity = System.Math.Max(output.Capacity, n);
        for (int i = 0; i < n; i++)
            output.Add(new TimeIntensityPair(t.Data[i], inten.Data[i]));
    }
}
