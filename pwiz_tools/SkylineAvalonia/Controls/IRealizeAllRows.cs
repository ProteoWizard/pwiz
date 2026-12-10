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

namespace pwiz.SkylineAvalonia.Controls;

/// <summary>
/// A control of Avalonia Skyline's own whose rows are made only as they scroll into the part of the window
/// that shows, which a layout off the screen, as of an image at another size, never changes. UI thread only.
/// </summary>
internal interface IRealizeAllRows
{
    /// <summary>
    /// Makes every row, whatever the layout shows, until the result is disposed, unless there are too many
    /// to draw at once.
    /// </summary>
    IDisposable RealizeAllRows();
}
