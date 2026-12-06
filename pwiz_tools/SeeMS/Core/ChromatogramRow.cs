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

using Pwiz.Data.Common.Cv;

namespace Pwiz.SeeMS;

/// <summary>A chromatogram's line in the chromatogram list.</summary>
internal sealed class ChromatogramRow
{
    private ChromatogramRow(ManagedDataSource source, int index, string id)
    {
        Source = source;
        Index = index;
        Id = id;
    }

    public ManagedDataSource Source { get; }
    public int Index { get; }
    public string Id { get; }
    public string Type { get; private init; } = string.Empty;
    public int DataPoints { get; private init; }
    public string DpId { get; private init; } = string.Empty;

    public static ChromatogramRow Create(ManagedDataSource source, Pwiz.Data.MsData.Spectra.Chromatogram chromatogram)
    {
        var type = chromatogram.Params.CvParamChild(CVID.MS_chromatogram_type);
        if (type.Cvid == CVID.CVID_Unknown)
            type = chromatogram.Params.CvParam(CVID.MS_chromatogram);
        var dp = chromatogram.DataProcessing;
        return new ChromatogramRow(source, chromatogram.Index, chromatogram.Id)
        {
            Type = type.Name,
            DataPoints = chromatogram.DefaultArrayLength,
            DpId = string.IsNullOrEmpty(dp?.Id) ? "unknown" : dp.Id,
        };
    }
}
