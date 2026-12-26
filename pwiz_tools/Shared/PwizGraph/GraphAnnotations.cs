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

namespace Pwiz.Graph;

/// <summary>
/// How an annotation's coordinates are measured. A fraction is of the plot area, with Y measured
/// down from the top, so 0.1 is near the top edge (the convention the annotations were written in).
/// </summary>
public enum CoordinateFrame
{
    /// <summary>X and Y in data units.</summary>
    Data,
    /// <summary>X in data units, Y as a fraction of the plot height from the top.</summary>
    XDataYFraction,
    /// <summary>X and Y as fractions of the plot area.</summary>
    Fraction,
}

/// <summary>How a line is drawn.</summary>
public enum LineDash
{
    /// <summary>A solid line.</summary>
    Solid,
    /// <summary>Dashes.</summary>
    Dash,
    /// <summary>Dots.</summary>
    Dot,
}

/// <summary>Which part of a text its X coordinate places.</summary>
public enum TextAnchorX
{
    /// <summary>The left edge.</summary>
    Left,
    /// <summary>The middle.</summary>
    Center,
    /// <summary>The right edge.</summary>
    Right,
}

/// <summary>Which part of a text its Y coordinate places.</summary>
public enum TextAnchorY
{
    /// <summary>The top edge.</summary>
    Top,
    /// <summary>The middle.</summary>
    Center,
    /// <summary>The bottom edge, a little above the point.</summary>
    Bottom,
}

/// <summary>Something an annotation draws on a graph.</summary>
/// <param name="Frame">How its coordinates are measured.</param>
/// <param name="Color">Its color.</param>
public abstract record GraphAnnotation(CoordinateFrame Frame, Color Color)
{
    /// <summary>Whether it is drawn behind the data rather than in front.</summary>
    public bool BehindData { get; init; }

    /// <summary>Whether it is cut off at the plot area's edges.</summary>
    public bool ClipToPlot { get; init; } = true;
}

/// <summary>A straight line between two points.</summary>
/// <param name="X1">The X of one end.</param>
/// <param name="Y1">The Y of one end.</param>
/// <param name="X2">The X of the other end.</param>
/// <param name="Y2">The Y of the other end.</param>
/// <param name="Frame">How the coordinates are measured.</param>
/// <param name="Color">The line's color.</param>
/// <param name="Width">The line's width in pixels.</param>
/// <param name="Dash">Whether the line is solid, dashed or dotted.</param>
public sealed record GraphLine(double X1, double Y1, double X2, double Y2, CoordinateFrame Frame, Color Color,
                               double Width = 1, LineDash Dash = LineDash.Solid) : GraphAnnotation(Frame, Color);

/// <summary>A filled rectangle, without an outline.</summary>
/// <param name="X1">The X of one side.</param>
/// <param name="Y1">The Y of the side at the top or the bottom.</param>
/// <param name="X2">The X of the opposite side.</param>
/// <param name="Y2">The Y of the opposite side.</param>
/// <param name="Frame">How the coordinates are measured.</param>
/// <param name="Color">The color it is filled with.</param>
public sealed record GraphBox(double X1, double Y1, double X2, double Y2, CoordinateFrame Frame, Color Color)
    : GraphAnnotation(Frame, Color);

/// <summary>Text, of one or more lines, lined up on the side it is anchored by, or centered.</summary>
/// <param name="Text">The text, its lines separated by newlines.</param>
/// <param name="X">The X of the point the text is placed at.</param>
/// <param name="Y">The Y of the point the text is placed at.</param>
/// <param name="Frame">How the coordinates are measured.</param>
/// <param name="Color">The text's color.</param>
/// <param name="FontSize">The font size in pixels.</param>
/// <param name="Bold">Whether the text is bold.</param>
/// <param name="AnchorX">Which part of the text the X places.</param>
/// <param name="AnchorY">Which part of the text the Y places.</param>
/// <param name="WhiteBackground">Whether the text covers what is behind it with white.</param>
public sealed record GraphText(string Text, double X, double Y, CoordinateFrame Frame, Color Color,
                               double FontSize = 12, bool Bold = false,
                               TextAnchorX AnchorX = TextAnchorX.Center, TextAnchorY AnchorY = TextAnchorY.Bottom,
                               bool WhiteBackground = false) : GraphAnnotation(Frame, Color)
{
    /// <summary>
    /// Whether the text is left out where it would overlap text drawn before it that is left out the same way,
    /// as ZedGraph leaves out the labels of crowded peaks: put the most important first.
    /// </summary>
    public bool OmitIfOverlapping { get; init; }

    /// <summary>What the text stands for, for text that can be clicked, else null.</summary>
    public object? Tag { get; init; }
}
