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

using System.Globalization;
using Avalonia.Controls;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Add Optimizations, as Skyline's AddOptimizationsDlg: how many optimizations will be added to a library, and what to do with
/// those it already has another value for. Closes with that choice, or null when cancelled.
/// </summary>
internal sealed class AddOptimizationsDlg : EditItemDlg
{
    public enum ExistingAction { skip, replace, average }

    private readonly RadioButton _skip = new() { Content = "Leave existing values", GroupName = "ExistingAction", IsChecked = true };
    private readonly RadioButton _replace = new() { Content = "Replace existing values", GroupName = "ExistingAction" };
    private readonly RadioButton _average = new() { Content = "Average new and existing values", GroupName = "ExistingAction" };

    public AddOptimizationsDlg(int addedCount, IReadOnlyList<string> existing) : base("Add Optimizations")
    {
        AddControl(new TextBlock
        {
            Text = addedCount switch
            {
                0 => "No new optimizations will be added to the library.",
                1 => "1 new optimization will be added to the library.",
                _ => string.Format(CultureInfo.CurrentCulture, "{0} new optimizations will be added to the database.", addedCount),
            }
        });
        if (existing.Count == 0)
            return;
        AddField(string.Format(CultureInfo.CurrentCulture, "{0} optimizations already have values in the library:", existing.Count),
            new ListBox { ItemsSource = existing, Width = 340, Height = 160 });
        AddField("Choose how you would like to handle these optimizations:", _skip);
        AddControl(_replace);
        AddControl(_average);
    }

    protected override void OkDialog()
    {
        Close(_replace.IsChecked == true ? ExistingAction.replace : _average.IsChecked == true ? ExistingAction.average : ExistingAction.skip);
    }
}
