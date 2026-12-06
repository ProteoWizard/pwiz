/*
 * Original author: Matt Chambers <matt.chambers .@. vanderbilt.edu>
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2017 Matt Chambers - Nashville, TN 37221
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

using Pwiz.Analysis;
using Pwiz.Analysis.PeakPicking;
using Pwiz.Data.Common.Cv;
using Pwiz.Data.MsData.Spectra;
using Pwiz.Util.Misc;

namespace Pwiz.SeeMS;

/// <summary>Points to bin into a heatmap: X, Y and an intensity for each.</summary>
internal sealed class HeatmapData
{
    public required string Title { get; init; }
    public required string XAxisTitle { get; init; }
    public required string YAxisTitle { get; init; }
    public List<double> X { get; } = new();
    public List<double> Y { get; } = new();
    public List<double> Z { get; } = new();

    public void Add(double x, double y, double z)
    {
        X.Add(x);
        Y.Add(y);
        Z.Add(z);
    }
}

/// <summary>One ion mobility frame: the spectra of one MS level acquired at one time.</summary>
internal sealed record IonMobilityFrame(int MsLevel, double ScanTime, IReadOnlyList<SpectrumRow> Rows)
{
    public double TotalIonCurrent => Rows.Sum(r => r.TotalIonCurrent);

    public double ScanTimeIn(bool minutes) => minutes ? ScanTime / 60 : ScanTime;
}

internal static class Heatmaps
{
    /// <summary>
    /// Groups the ion mobility rows into frames: a combined spectrum is a frame by itself, and the
    /// single-mobility scans of one MS level and time make up one.
    /// </summary>
    public static List<IonMobilityFrame> GroupFrames(IEnumerable<SpectrumRow> rows)
    {
        var frames = new List<IonMobilityFrame>();
        List<SpectrumRow>? current = null;
        foreach (var row in rows.Where(r => r.HasIonMobilityData))
        {
            if (row.IonMobilityKind == IonMobilityKind.Array && row.IsMerged)
            {
                frames.Add(new IonMobilityFrame(row.MsLevel, row.ScanTime, new[] { row }));
                current = null;
                continue;
            }
            if (current != null && current[0].MsLevel == row.MsLevel && current[0].ScanTime == row.ScanTime)
            {
                current.Add(row);
                continue;
            }
            current = new List<SpectrumRow> { row };
            frames.Add(new IonMobilityFrame(row.MsLevel, row.ScanTime, current));
        }
        return frames;
    }

    /// <summary>m/z against ion mobility for one frame.</summary>
    public static HeatmapData ReadIonMobilityFrame(ManagedDataSource source, IonMobilityFrame frame, bool timeInMinutes, CancellationToken cancel)
    {
        var data = new HeatmapData
        {
            Title = string.Format(System.Globalization.CultureInfo.CurrentCulture, "{0} - MS{1} at {2:F4} {3}",
                                  source.Name, frame.MsLevel, frame.ScanTimeIn(timeInMinutes), timeInMinutes ? "min" : "sec"),
            XAxisTitle = "m/z",
            YAxisTitle = "Ion mobility",
        };
        foreach (var row in frame.Rows)
        {
            cancel.ThrowIfCancellationRequested();
            Spectrum spectrum;
            lock (source.SyncRoot)
                spectrum = source.SpectrumList.GetSpectrum(row.Index, true);
            var mzs = spectrum.GetMZArray()?.Data;
            var intensities = spectrum.GetIntensityArray()?.Data;
            if (mzs == null || intensities == null)
                continue;
            var mobilities = spectrum.GetIonMobilityArray();
            double single = row.IonMobility;
            if (mobilities == null && single == 0)
            {
                var scan = spectrum.ScanList.Scans.Count > 0 ? spectrum.ScanList.Scans[0] : null;
                var attribute = scan?.Params.CvParamChild(CVID.MS_ion_mobility_attribute);
                if (attribute is { IsEmpty: false })
                    single = attribute.ValueAs<double>();
            }
            int count = Math.Min(mzs.Count, intensities.Count);
            for (int i = 0; i < count; ++i)
            {
                if (intensities[i] <= 0)
                    continue;
                double mobility = mobilities != null && i < mobilities.Length ? mobilities[i] : single;
                data.Add(mzs[i], mobility, intensities[i]);
            }
        }
        return data;
    }

    /// <summary>Retention time against m/z of the MS1 peaks, centroided so the map shows features.</summary>
    public static HeatmapData ReadTimeMz(ManagedDataSource source, IReadOnlyList<SpectrumRow> spectra, bool timeInMinutes, Action<int, int> progress, CancellationToken cancel)
    {
        var data = new HeatmapData
        {
            Title = source.Name + " - MS1 peaks",
            XAxisTitle = timeInMinutes ? "Time (min)" : "Time (sec)",
            YAxisTitle = "m/z",
        };
        var rows = spectra.Where(r => r.MsLevel == 1).ToList();
        SpectrumList_PeakPicker picked;
        lock (source.SyncRoot)
            picked = new SpectrumList_PeakPicker(source.SpectrumList, new CwtPeakDetector(1, 0, 0.5), true, new IntegerSet(1));
        for (int r = 0; r < rows.Count; ++r)
        {
            cancel.ThrowIfCancellationRequested();
            if (r % 20 == 0)
                progress(r, rows.Count);
            Spectrum spectrum;
            lock (source.SyncRoot)
                spectrum = picked.GetSpectrum(rows[r].Index, true);
            var mzs = spectrum.GetMZArray()?.Data;
            var intensities = spectrum.GetIntensityArray()?.Data;
            if (mzs == null || intensities == null)
                continue;
            int count = Math.Min(mzs.Count, intensities.Count);
            for (int i = 0; i < count; ++i)
            {
                if (intensities[i] > 0)
                    data.Add(rows[r].ScanTimeIn(timeInMinutes), mzs[i], intensities[i]);
            }
        }
        progress(rows.Count, rows.Count);
        return data;
    }
}
