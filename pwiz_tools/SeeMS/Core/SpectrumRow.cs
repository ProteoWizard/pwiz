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

using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Pwiz.Data.Common.Cv;
using Pwiz.Data.Common.Params;
using Pwiz.Data.MsData.Spectra;

namespace Pwiz.SeeMS;

/// <summary>How a spectrum carries ion mobility.</summary>
internal enum IonMobilityKind : byte
{
    None,
    /// <summary>One drift time or inverse mobility for the whole scan.</summary>
    SingleValue,
    /// <summary>A mobility value per point (a combined frame), or one scan of a frame.</summary>
    Array,
    /// <summary>A FAIMS compensation voltage, which is not a mobility separation of the points.</summary>
    CompensationVoltage,
}

/// <summary>A spectrum's line in the spectrum list: its metadata, read once, without the peak arrays.</summary>
internal sealed class SpectrumRow
{
    private ObservableCollection<Processor>? _processing;
    private ObservableCollection<PeptideFragmentationAnnotation>? _annotations;

    private SpectrumRow(ManagedDataSource source, int index, string id)
    {
        Source = source;
        Index = index;
        Id = id;
    }

    public ManagedDataSource Source { get; }
    public int Index { get; }
    public string Id { get; }
    public string AbbreviatedId => Pwiz.Data.MsData.Spectra.Id.Abbreviate(Id);

    /// <summary>The values of the source's native id fields, in <see cref="ManagedDataSource.NativeIdFields"/> order.</summary>
    public string[] NativeIdValues { get; private init; } = Array.Empty<string>();

    public string SpotId { get; private init; } = string.Empty;
    public string SpectrumType { get; private init; } = string.Empty;
    public int MsLevel { get; private init; }
    public int DataPoints { get; private init; }

    /// <summary>In seconds; <see cref="ScanTimeIn"/> converts it to the units the settings ask for.</summary>
    public double ScanTime { get; private init; }

    public double ScanTimeIn(bool minutes) => minutes ? ScanTime / 60 : ScanTime;

    public double BasePeakMz { get; private init; }
    public double BasePeakIntensity { get; private init; }
    public double TotalIonCurrent { get; private init; }
    public string IcId { get; private init; } = string.Empty;
    public string DpId { get; private init; } = string.Empty;
    public string PrecursorInfo { get; private init; } = string.Empty;
    public string IsolationWindows { get; private init; } = string.Empty;

    /// <summary>The first precursor's isolation target, or 0.</summary>
    public double IsolationTargetMz { get; private init; }

    public string ScanInfo { get; private init; } = string.Empty;
    public double IonMobility { get; private init; }
    public IonMobilityKind IonMobilityKind { get; private init; }

    /// <summary>Whether this is a merged spectrum (several native ids combined into one).</summary>
    public bool IsMerged => Id.StartsWith("merged=", StringComparison.Ordinal);

    /// <summary>Whether this spectrum has its own processing or annotation (created on first use).</summary>
    public bool HasOwnProcessing => _processing is { Count: > 0 };

    /// <summary>The processing applied to this spectrum alone.</summary>
    public ObservableCollection<Processor> Processing => _processing ??= new ObservableCollection<Processor>();

    /// <summary>The annotations drawn on this spectrum.</summary>
    public ObservableCollection<PeptideFragmentationAnnotation> Annotations => _annotations ??= new ObservableCollection<PeptideFragmentationAnnotation>();

    public bool HasAnnotations => _annotations is { Count: > 0 };

    /// <summary>Whether the row has ion mobility worth a heatmap.</summary>
    public bool HasIonMobilityData => DataPoints > 0 &&
                                      (IonMobilityKind == IonMobilityKind.Array ||
                                       IonMobilityKind == IonMobilityKind.SingleValue && IonMobility != 0);

    public static SpectrumRow Create(ManagedDataSource source, Spectrum s)
    {
        var scan = s.ScanList.Scans.Count > 0 ? s.ScanList.Scans[0] : null;
        var ic = scan?.InstrumentConfiguration;
        var dp = s.DataProcessing;

        int msLevel = ValueOrDefault(s.Params.CvParam(CVID.MS_ms_level), 0);
        double scanTime = 0;
        if (scan != null)
        {
            var param = scan.Params.CvParam(CVID.MS_scan_start_time);
            if (!param.IsEmpty)
                scanTime = param.TimeInSeconds();
        }

        var precursorInfo = new StringBuilder();
        var isolationWindows = new StringBuilder();
        double isolationTarget = 0;
        if (msLevel == 1 || s.Precursors.Count == 0)
        {
            precursorInfo.Append("n/a");
            isolationWindows.Append("n/a");
        }
        else
        {
            foreach (var precursor in s.Precursors)
            {
                foreach (var selectedIon in precursor.SelectedIons)
                {
                    if (precursorInfo.Length > 0)
                        precursorInfo.Append(',');
                    precursorInfo.Append(selectedIon.Params.CvParam(CVID.MS_selected_ion_m_z).ValueAs<double>().ToString("G8", CultureInfo.CurrentCulture));
                }

                var window = precursor.IsolationWindow;
                var target = window.Params.CvParam(CVID.MS_isolation_window_target_m_z);
                if (target.IsEmpty)
                    continue;
                double targetMz = target.ValueAs<double>();
                if (isolationTarget == 0)
                    isolationTarget = targetMz;
                if (isolationWindows.Length > 0)
                    isolationWindows.Append(',');
                var lower = window.Params.CvParam(CVID.MS_isolation_window_lower_offset);
                var upper = window.Params.CvParam(CVID.MS_isolation_window_upper_offset);
                if (lower.IsEmpty || upper.IsEmpty)
                    isolationWindows.Append(targetMz.ToString("G8", CultureInfo.CurrentCulture));
                else
                    isolationWindows.AppendFormat(CultureInfo.CurrentCulture, "[{0:G8}-{1:G8}]", targetMz - lower.ValueAs<double>(), targetMz + upper.ValueAs<double>());
            }
        }

        var scanInfo = new StringBuilder();
        foreach (var scanWindow in s.ScanList.Scans.SelectMany(o => o.ScanWindows))
        {
            if (scanInfo.Length > 0)
                scanInfo.Append(',');
            scanInfo.AppendFormat(CultureInfo.CurrentCulture, "[{0:G8}-{1:G8}]",
                scanWindow.Params.CvParam(CVID.MS_scan_window_lower_limit).ValueAs<double>(),
                scanWindow.Params.CvParam(CVID.MS_scan_window_upper_limit).ValueAs<double>());
        }

        var (ionMobility, ionMobilityKind) = ReadIonMobility(s, scan);

        return new SpectrumRow(source, s.Index, s.Id)
        {
            NativeIdValues = ParseNativeId(s.Id, source.NativeIdFields),
            SpotId = s.SpotId,
            SpectrumType = s.Params.CvParamChild(CVID.MS_spectrum_type).Name,
            MsLevel = msLevel,
            DataPoints = s.DefaultArrayLength,
            ScanTime = scanTime,
            BasePeakMz = ValueOrDefault(s.Params.CvParam(CVID.MS_base_peak_m_z), 0.0),
            BasePeakIntensity = ValueOrDefault(s.Params.CvParam(CVID.MS_base_peak_intensity), 0.0),
            TotalIonCurrent = ValueOrDefault(s.Params.CvParam(CVID.MS_total_ion_current), 0.0),
            IcId = string.IsNullOrEmpty(ic?.Id) ? "unknown" : ic.Id,
            DpId = string.IsNullOrEmpty(dp?.Id) ? "unknown" : dp.Id,
            PrecursorInfo = precursorInfo.Length == 0 ? "unknown" : precursorInfo.ToString(),
            IsolationWindows = isolationWindows.Length == 0 ? "unknown" : isolationWindows.ToString(),
            IsolationTargetMz = isolationTarget,
            ScanInfo = scanInfo.Length == 0 ? "unknown" : scanInfo.ToString(),
            IonMobility = ionMobility,
            IonMobilityKind = ionMobilityKind,
        };
    }

    private static T ValueOrDefault<T>(CVParam param, T defaultValue) => param.IsEmpty ? defaultValue : param.ValueAs<T>();

    private static (double Value, IonMobilityKind Kind) ReadIonMobility(Spectrum s, Scan? scan)
    {
        double value = 0;
        var kind = IonMobilityKind.None;
        if (scan != null)
        {
            value = scan.Params.CvParam(CVID.MS_ion_mobility_drift_time).ValueAs<double>();
            if (value == 0)
                value = scan.Params.CvParam(CVID.MS_inverse_reduced_ion_mobility).ValueAs<double>();
            if (value == 0)
            {
                // Drift time as written before there were CV terms for it.
                var userParam = scan.Params.UserParam("drift time");
                if (!userParam.IsEmpty)
                    value = userParam.TimeInSeconds() * 1000.0;
            }
        }

        if (value == 0)
        {
            value = s.Params.CvParam(CVID.MS_FAIMS_compensation_voltage).ValueAs<double>();
            kind = IonMobilityKind.CompensationVoltage;
        }

        if (kind == IonMobilityKind.None && value != 0)
            kind = IonMobilityKind.SingleValue;
        else if (s.Id.Contains("frame=", StringComparison.Ordinal) && s.Id.Contains("scan=", StringComparison.Ordinal) ||
                 s.Id.Contains("block=", StringComparison.Ordinal) ||
                 s.Id.StartsWith("merged=", StringComparison.Ordinal) || // the metadata-only spectrum carries no arrays
                 s.GetIonMobilityArray() != null)
            kind = IonMobilityKind.Array;
        return (value, kind);
    }

    /// <summary>
    /// Splits "key=value key=value" into the native id fields. An mzXML file whose source was, say,
    /// Agilent says "scan=" where the Agilent format says "scanId=": an ill-fitting value beats none,
    /// so a id with no matching key goes to the first field.
    /// </summary>
    private static string[] ParseNativeId(string id, IReadOnlyList<NativeIdField> fields)
    {
        if (fields.Count == 0 || id.StartsWith("merged=", StringComparison.Ordinal))
            return Array.Empty<string>();
        var values = new string[fields.Count];
        bool found = false;
        foreach (var pair in id.Split(' '))
        {
            int equals = pair.IndexOf('=');
            if (equals < 0)
                continue;
            var key = pair[..equals];
            for (int i = 0; i < fields.Count; ++i)
            {
                if (fields[i].Key == key)
                {
                    values[i] = pair[(equals + 1)..];
                    found = true;
                }
            }
        }
        if (!found)
        {
            int equals = id.IndexOf('=');
            values[0] = equals < 0 ? id : id[(equals + 1)..];
        }
        for (int i = 0; i < values.Length; ++i)
            values[i] ??= string.Empty;
        return values;
    }
}
