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

using Avalonia.Media;
using Pwiz.Data.Common.Cv;
using Pwiz.Data.MsData.Spectra;

namespace Pwiz.SeeMS;

/// <summary>
/// How an annotation's coordinates are measured. A fraction is of the plot area, with Y measured
/// down from the top, so 0.1 is near the top edge (the convention the annotations were written in).
/// </summary>
internal enum CoordinateFrame
{
    /// <summary>X and Y in data units.</summary>
    Data,
    /// <summary>X in data units, Y as a fraction of the plot height from the top.</summary>
    XDataYFraction,
    /// <summary>X and Y as fractions of the plot area.</summary>
    Fraction,
}

internal enum LineDash { Solid, Dash, Dot }

internal enum TextAnchorX { Left, Center, Right }

internal enum TextAnchorY { Top, Center, Bottom }

/// <summary>Something an annotation draws on a graph.</summary>
internal abstract record GraphAnnotation(CoordinateFrame Frame, Color Color)
{
    /// <summary>Whether it is drawn behind the data rather than in front.</summary>
    public bool BehindData { get; init; }

    /// <summary>Whether it is cut off at the plot area's edges.</summary>
    public bool ClipToPlot { get; init; } = true;
}

internal sealed record GraphLine(double X1, double Y1, double X2, double Y2, CoordinateFrame Frame, Color Color,
                                 double Width = 1, LineDash Dash = LineDash.Solid) : GraphAnnotation(Frame, Color);

internal sealed record GraphText(string Text, double X, double Y, CoordinateFrame Frame, Color Color,
                                 double FontSize = 12, bool Bold = false,
                                 TextAnchorX AnchorX = TextAnchorX.Center, TextAnchorY AnchorY = TextAnchorY.Bottom,
                                 bool WhiteBackground = false) : GraphAnnotation(Frame, Color);

internal static class SpectrumExtensions
{
    /// <summary>The per-point ion mobility of a combined spectrum, or null for any other spectrum.</summary>
    public static double[]? GetIonMobilityArray(this Spectrum s)
    {
        if (!s.Id.StartsWith("merged=", StringComparison.Ordinal))
            return null;
        var data = s.GetArrayByCvid(CVID.MS_mean_ion_mobility_drift_time_array)?.Data ??
                   s.GetArrayByCvid(CVID.MS_mean_inverse_reduced_ion_mobility_array)?.Data ??
                   s.GetArrayByCvid(CVID.MS_mean_ion_mobility_array)?.Data ??
                   s.GetArrayByCvid(CVID.MS_raw_ion_mobility_array)?.Data ??
                   s.GetArrayByCvid(CVID.MS_raw_inverse_reduced_ion_mobility_array)?.Data;
        return data?.ToArray();
    }
}
