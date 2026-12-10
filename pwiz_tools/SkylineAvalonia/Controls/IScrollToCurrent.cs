/*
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
/// A control of Avalonia Skyline's own that scrolls, and can scroll again, to what the user last acted on in
/// it, as a tree to the node last checked: what it shows of its content changes with its size. UI thread only.
/// </summary>
internal interface IScrollToCurrent
{
    /// <summary>Scrolls no further than it takes to show what the user last acted on, if anything.</summary>
    void ScrollToCurrent();
}
