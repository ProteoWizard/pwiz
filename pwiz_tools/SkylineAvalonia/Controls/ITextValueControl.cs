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
/// A control of Avalonia Skyline's own whose value a user chooses among items that are not a list's, as
/// the report editor's tree of columns: the AI Connector reads, sets and lists its value as text, as it
/// does a combo box's. UI thread only.
/// </summary>
internal interface ITextValueControl
{
    /// <summary>The type the control is described as, as "TreeView".</summary>
    string ControlType { get; }

    /// <summary>The value shown, or null when nothing is chosen.</summary>
    string? ValueText { get; }

    /// <summary>Chooses the value as a user would, or throws naming the values there are.</summary>
    void SetValueText(string value);

    /// <summary>The values there are to choose next.</summary>
    IReadOnlyList<string> OptionTexts { get; }
}
