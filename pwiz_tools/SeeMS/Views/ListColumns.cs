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

namespace Pwiz.SeeMS.Views;

internal static class ListColumns
{
    private static string Number(double value, string format) => value.ToString(format, CultureInfo.CurrentCulture);
    private static string Number(int value) => value.ToString(CultureInfo.CurrentCulture);

    /// <summary>
    /// The spectrum list's columns. The native id is split into a column per field when the
    /// format has them; the whole id column and the empty ones start hidden.
    /// </summary>
    public static List<ListColumn<SpectrumRow>> ForSpectra(ManagedDataSource source, AppSettings settings)
    {
        // Read when a cell is drawn, so a change to the settings shows without reopening the file.
        string Decimal(double value) => Number(value, "F" + settings.DecimalPlaces.ToString(CultureInfo.InvariantCulture));
        var columns = new List<ListColumn<SpectrumRow>>
        {
            new("Index", "Index", r => Number(r.Index), r => r.Index, 60) { IsRightAligned = true },
            new("Id", "Id", r => r.Id, width: 200) { Visible = source.NativeIdFields.Count == 0 },
        };
        for (int i = 0; i < source.NativeIdFields.Count; ++i)
        {
            int field = i;
            var nativeId = source.NativeIdFields[i];
            columns.Add(new ListColumn<SpectrumRow>("Native:" + nativeId.Key, nativeId.Header,
                r => field < r.NativeIdValues.Length ? r.NativeIdValues[field] : string.Empty,
                nativeId.IsNumeric
                    ? r => field < r.NativeIdValues.Length && long.TryParse(r.NativeIdValues[field], NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) ? n : (IComparable?)null
                    : r => field < r.NativeIdValues.Length ? r.NativeIdValues[field] : null,
                70) { IsRightAligned = nativeId.IsNumeric });
        }
        columns.AddRange(new ListColumn<SpectrumRow>[]
        {
            new("SpotId", "Spot Id", r => r.SpotId, width: 70) { Visible = false },
            new("SpectrumType", "Spectrum Type", r => r.SpectrumType, width: 130),
            new("MsLevel", "MS Level", r => Number(r.MsLevel), r => r.MsLevel, 60) { IsRightAligned = true },
            new("ScanTime", "Scan Time",
                r => Decimal(r.ScanTimeIn(settings.TimeInMinutes)), r => r.ScanTime, 100) { IsRightAligned = true },
            new("IonMobility", "Ion Mobility", r => r.IonMobility == 0 ? string.Empty : Decimal(r.IonMobility), r => r.IonMobility, 80) { IsRightAligned = true, Visible = false },
            new("BasePeakMz", "Base Peak m/z", r => Decimal(r.BasePeakMz), r => r.BasePeakMz, 100) { IsRightAligned = true },
            new("BasePeakIntensity", "Base Peak Intensity", r => Number(r.BasePeakIntensity, "0.###e+0"), r => r.BasePeakIntensity, 110) { IsRightAligned = true },
            new("TotalIonCurrent", "Total Ion Current", r => Number(r.TotalIonCurrent, "0.###e+0"), r => r.TotalIonCurrent, 110) { IsRightAligned = true },
            new("DataPoints", "Data Points", r => Number(r.DataPoints), r => r.DataPoints, 80) { IsRightAligned = true },
            new("Precursors", "Precursors", r => r.PrecursorInfo, width: 110),
            new("IsolationWindows", "Isolation Windows", r => r.IsolationWindows, width: 150),
            new("ScanRanges", "Scan Ranges", r => r.ScanInfo, width: 150),
            new("InstrumentConfiguration", "Instrument Configuration", r => r.IcId, width: 120) { Visible = false },
            new("DataProcessing", "Data Processing", r => r.DpId, width: 120) { Visible = false },
        });
        foreach (var column in columns.Where(c => settings.HiddenSpectrumColumns.Contains(c.Key)))
            column.Visible = false;
        return columns;
    }

    public static List<ListColumn<ChromatogramRow>> ForChromatograms() => new()
    {
        new("Index", "Index", r => Number(r.Index), r => r.Index, 60) { IsRightAligned = true },
        new("Id", "Id", r => r.Id, width: 300),
        new("Type", "Type", r => r.Type, width: 200),
        new("DataPoints", "Data Points", r => Number(r.DataPoints), r => r.DataPoints, 80) { IsRightAligned = true },
        new("DataProcessing", "Data Processing", r => r.DpId, width: 120) { Visible = false },
    };
}
