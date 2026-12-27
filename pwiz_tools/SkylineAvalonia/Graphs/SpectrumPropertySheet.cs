/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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

using System.ComponentModel;
using Avalonia.Controls;
using pwiz.Skyline.Model;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// As the property sheet of MsGraphExtension: the properties of a spectrum which have values, by category. The parts
/// of a property that has its own, such as the instrument, are indented under it.
/// </summary>
internal sealed class SpectrumPropertySheet : UserControl
{
    private const string INDENT = "    ";
    private readonly TextGrid _grid = new();

    public SpectrumPropertySheet()
    {
        Width = 260;
        IsVisible = false;
        Content = _grid;
    }

    /// <summary>Shows the properties of a spectrum, or hides the sheet when there are none to show.</summary>
    public void ShowProperties(GlobalizedObject? properties)
    {
        IsVisible = properties != null;
        if (properties != null)
            _grid.SetRows(new[] { "Property", "Value" }, GetRows(properties, string.Empty));
    }

    private static IEnumerable<string[]> GetRows(ICustomTypeDescriptor properties, string indent)
    {
        foreach (var property in properties.GetProperties().OfType<PropertyDescriptor>().GroupBy(property => property.Category).SelectMany(category => category))
        {
            var value = property.GetValue(properties);
            var parts = value is ICustomTypeDescriptor descriptor ? GetRows(descriptor, indent + INDENT).ToList() : new List<string[]>();
            // A property made only of parts has the name of its type for text, when it has none of its own
            var text = value?.ToString() ?? string.Empty;
            yield return new[] { indent + property.DisplayName, text == value?.GetType().ToString() ? string.Empty : text };
            foreach (var part in parts)
                yield return part;
        }
    }
}
