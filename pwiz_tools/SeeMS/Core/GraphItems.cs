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
using Avalonia.Media;
using Pwiz.Analysis.PeakFilters;
using Pwiz.Data.Common.Cv;
using Pwiz.Data.MsData.Spectra;

namespace Pwiz.SeeMS;

/// <summary>What a graph pane's X axis measures; only panes of one kind share zoom.</summary>
internal enum GraphKind { Spectrum, Chromatogram }

/// <summary>A curve's points, sorted by X.</summary>
internal sealed class PlotPoints
{
    public PlotPoints(double[] x, double[] y)
    {
        if (x.Length != y.Length)
            throw new ArgumentException("X and Y arrays differ in length");
        X = x;
        Y = y;
    }

    public static readonly PlotPoints Empty = new(Array.Empty<double>(), Array.Empty<double>());

    public double[] X { get; }
    public double[] Y { get; }
    public int Count => X.Length;

    /// <summary>The index of the first point whose X is not less than <paramref name="x"/>.</summary>
    public int LowerBound(double x)
    {
        int index = Array.BinarySearch(X, x);
        if (index < 0)
            return ~index;
        while (index > 0 && X[index - 1] == x)
            --index;
        return index;
    }

    /// <summary>Sorts by X; equal X values are summed when <paramref name="sumDuplicates"/>.</summary>
    public static PlotPoints CreateSorted(double[] x, double[] y, bool sumDuplicates)
    {
        var xs = (double[])x.Clone();
        var ys = (double[])y.Clone();
        Array.Sort(xs, ys);
        if (!sumDuplicates || xs.Length < 2)
            return new PlotPoints(xs, ys);
        int count = 0;
        for (int i = 0; i < xs.Length; ++i)
        {
            if (count > 0 && xs[count - 1] == xs[i])
            {
                ys[count - 1] += ys[i];
                continue;
            }
            xs[count] = xs[i];
            ys[count] = ys[i];
            ++count;
        }
        return new PlotPoints(xs[..count], ys[..count]);
    }
}

/// <summary>Everything a graph pane draws for one item, read under the source's lock.</summary>
internal sealed class PlotData
{
    public required GraphKind Kind { get; init; }
    public required string Title { get; init; }
    public required PlotPoints Points { get; init; }

    /// <summary>Drawn as a stick per point (centroid data) rather than a connected line.</summary>
    public bool IsSticks { get; init; }

    public Color Color { get; init; } = Colors.Gray;
    public string XAxisTitle { get; init; } = string.Empty;
    public string YAxisTitle { get; init; } = string.Empty;
    public List<GraphAnnotation> Annotations { get; } = new();

    /// <summary>The peptide information of the spectrum's annotations, shown with the pane.</summary>
    public List<string> InfoLines { get; } = new();
}

/// <summary>A spectrum or chromatogram that can be shown in a graph pane.</summary>
internal abstract class GraphItem
{
    protected GraphItem(ManagedDataSource source, int index, string id)
    {
        Source = source;
        Index = index;
        Id = id;
    }

    public ManagedDataSource Source { get; }
    public int Index { get; }
    public string Id { get; }
    public abstract GraphKind Kind { get; }
    public abstract string Title { get; }

    /// <summary>Reads the item's points; call off the UI thread, since a vendor read can be slow.</summary>
    public abstract PlotData Load(AppSettings settings, ProcessingManager processing);

    public override string ToString() => Title;

    protected static string IntensityTitle(BinaryDataArray? intensities)
    {
        // The units are carried by the array's own term.
        var units = intensities?.Params.CvParam(CVID.MS_intensity_array).Units ?? CVID.CVID_Unknown;
        if (units is CVID.CVID_Unknown or CVID.MS_number_of_detector_counts)
            return "Intensity";
        return "Intensity (" + CvLookup.CvTermInfo(units).Name + ")";
    }
}

/// <summary>A spectrum, drawn with the processing and annotations its row says apply.</summary>
internal sealed class MassSpectrum : GraphItem
{
    private readonly bool _precursorWindowOnly;

    public MassSpectrum(SpectrumRow row, bool precursorWindowOnly = false) : base(row.Source, row.Index, row.Id)
    {
        Row = row;
        _precursorWindowOnly = precursorWindowOnly;
    }

    public SpectrumRow Row { get; }
    public override GraphKind Kind => GraphKind.Spectrum;

    public override string Title
    {
        get
        {
            var title = Source.Name + " - " + Id;
            return _precursorWindowOnly ? title + " (isolation window)" : title;
        }
    }

    public override PlotData Load(AppSettings settings, ProcessingManager processing)
    {
        Spectrum spectrum;
        lock (Source.SyncRoot)
        {
            var list = processing.Apply(Row, Source.SpectrumList);
            spectrum = list.GetSpectrum(Index, true);
            if (_precursorWindowOnly)
                spectrum = PrecursorSpectrumFor(list, spectrum);
        }

        var mzs = spectrum.GetMZArray()?.Data.ToArray() ?? Array.Empty<double>();
        var intensityArray = spectrum.GetIntensityArray();
        var intensities = intensityArray?.Data.ToArray() ?? Array.Empty<double>();
        if (intensities.Length != mzs.Length)
            intensities = new double[mzs.Length];
        if (settings.IgnoreZeroIntensityPoints)
            (mzs, intensities) = RemoveZeros(mzs, intensities);

        bool centroid = spectrum.HasCVParam(CVID.MS_centroid_spectrum);
        bool merged = Row.IsMerged;
        var points = centroid || merged
            ? PlotPoints.CreateSorted(mzs, intensities, merged)
            : new PlotPoints(mzs, intensities);

        var data = new PlotData
        {
            Kind = GraphKind.Spectrum,
            Title = Title,
            Points = points,
            IsSticks = centroid || points.Count == 1,
            Color = Colors.Blue,
            XAxisTitle = "m/z",
            YAxisTitle = IntensityTitle(intensityArray),
        };

        AddPrecursorMarkers(spectrum, data.Annotations);
        foreach (var annotation in Row.HasAnnotations ? Row.Annotations : Enumerable.Empty<PeptideFragmentationAnnotation>())
        {
            annotation.Annotate(spectrum, points, data.Annotations);
            if (annotation.Enabled)
                data.InfoLines.AddRange(annotation.PeptideInfo);
        }
        return data;
    }

    /// <summary>
    /// The precursor's MS1 spectrum cut down to the isolation window, which shows what was
    /// fragmented. Without an earlier MS1 spectrum the spectrum itself is returned.
    /// </summary>
    private static Spectrum PrecursorSpectrumFor(ISpectrumList list, Spectrum spectrum)
    {
        if (spectrum.Precursors.Count == 0)
            return spectrum;
        var precursor = spectrum.Precursors[0];
        int index = string.IsNullOrEmpty(precursor.SpectrumId) ? -1 : list.Find(precursor.SpectrumId);
        if (index < 0 || index >= list.Count)
            return spectrum;
        var filtered = new SpectrumListPeakFilter(list, new IsolationWindowFilter(5, precursor.IsolationWindow));
        return filtered.GetSpectrum(index, true);
    }

    private static (double[], double[]) RemoveZeros(double[] x, double[] y)
    {
        int count = y.Count(v => v != 0);
        if (count == y.Length)
            return (x, y);
        var xs = new double[count];
        var ys = new double[count];
        for (int i = 0, j = 0; i < y.Length; ++i)
        {
            if (y[i] == 0)
                continue;
            xs[j] = x[i];
            ys[j++] = y[i];
        }
        return (xs, ys);
    }

    /// <summary>A green dotted line down from the top at each selected ion, labeled with its charge.</summary>
    private static void AddPrecursorMarkers(Spectrum spectrum, List<GraphAnnotation> output)
    {
        foreach (var ion in spectrum.Precursors.SelectMany(o => o.SelectedIons))
        {
            var mzParam = ion.Params.CvParam(CVID.MS_selected_ion_m_z);
            if (mzParam.IsEmpty)
                continue;
            double mz = mzParam.ValueAs<double>();
            var chargeParam = ion.Params.CvParam(CVID.MS_charge_state);
            string label = mz.ToString("F3", CultureInfo.CurrentCulture) + "\n" +
                           (chargeParam.IsEmpty
                               ? "(precursor of unknown charge)"
                               : "(+" + chargeParam.ValueAs<int>().ToString(CultureInfo.CurrentCulture) + " precursor)");
            output.Add(new GraphLine(mz, 1, mz, 0.1, CoordinateFrame.XDataYFraction, Colors.Green, 3, LineDash.Dot) { BehindData = true });
            output.Add(new GraphText(label, mz, 0.1, CoordinateFrame.XDataYFraction, Colors.Green, 11));
        }
    }
}

/// <summary>A chromatogram from the source's chromatogram list.</summary>
internal sealed class ChromatogramItem : GraphItem
{
    public ChromatogramItem(ChromatogramRow row) : base(row.Source, row.Index, row.Id)
    {
        Row = row;
    }

    public ChromatogramRow Row { get; }
    public override GraphKind Kind => GraphKind.Chromatogram;
    public override string Title => Source.Name + " - " + Id;

    public override PlotData Load(AppSettings settings, ProcessingManager processing)
    {
        Chromatogram chromatogram;
        lock (Source.SyncRoot)
            chromatogram = Source.ChromatogramList.GetChromatogram(Index, true);

        var timeArray = chromatogram.GetTimeArray();
        var times = timeArray?.Data.ToArray() ?? Array.Empty<double>();
        var intensityArray = chromatogram.GetIntensityArray();
        var intensities = intensityArray?.Data.ToArray() ?? Array.Empty<double>();
        if (intensities.Length != times.Length)
            intensities = new double[times.Length];

        // Times are stored in seconds or minutes as the array's units say; show what the settings ask.
        var units = timeArray?.Params.CvParam(CVID.MS_time_array).Units ?? CVID.CVID_Unknown;
        double toSeconds = units == CVID.UO_minute ? 60 : units == CVID.UO_hour ? 3600 : 1;
        double scale = toSeconds / (settings.TimeInMinutes ? 60 : 1);
        if (scale != 1)
        {
            for (int i = 0; i < times.Length; ++i)
                times[i] *= scale;
        }

        return new PlotData
        {
            Kind = GraphKind.Chromatogram,
            Title = Title,
            Points = PlotPoints.CreateSorted(times, intensities, false),
            Color = Colors.Gray,
            XAxisTitle = settings.TimeInMinutes ? "Time (min)" : "Time (sec)",
            YAxisTitle = IntensityTitle(intensityArray),
        };
    }
}
