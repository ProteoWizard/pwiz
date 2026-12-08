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

namespace pwiz.SkylineAvalonia.Tools;

/// <summary>
/// A window reported by the type of the WinForms Skyline window it stands for, rather than by the name of its
/// own class, so a caller finds it in both Skylines by one form id.
/// </summary>
internal interface IFormType
{
    /// <summary>The type in the form id, as "Dialog" for a window that stands for a native file dialog.</summary>
    string FormType { get; }

    /// <summary>Which kind of <see cref="FormType"/> the window is, as "SaveFileDialog", or null when the type says it all.</summary>
    string? FormSubType { get; }
}
