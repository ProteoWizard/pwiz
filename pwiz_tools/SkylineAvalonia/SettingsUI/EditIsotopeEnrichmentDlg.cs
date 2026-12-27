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
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Util;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Edit Isotope Labeling Enrichment, as Skyline's EditIsotopeEnrichmentDlg: the percent of the atoms of each isotope a label
/// uses which are that isotope. Closes with the enrichments, or null when cancelled.
/// </summary>
internal sealed class EditIsotopeEnrichmentDlg : EditItemDlg
{
    private static readonly (string Name, string Symbol)[] ISOTOPES =
    {
        ("2H", BioMassCalc.H2), ("13C", BioMassCalc.C13), ("15N", BioMassCalc.N15), ("17O", BioMassCalc.O17), ("18O", BioMassCalc.O18),
    };

    private readonly IsotopeEnrichments? _enrichments;
    private readonly IReadOnlyList<IsotopeEnrichments> _existing;
    private readonly TextBox _name = new() { Width = 220 };
    private readonly TextBox[] _percents;

    public EditIsotopeEnrichmentDlg(IsotopeEnrichments? enrichments, IReadOnlyList<IsotopeEnrichments> existing) : base("Edit Isotope Labeling Enrichment")
    {
        _enrichments = enrichments;
        _existing = existing;
        AddField("Name:", _name);
        _name.Text = enrichments?.Name;
        AddControl(new TextBlock
        {
            Text = "Enter enrichment percentages for the following\nstable isotope labeling atoms when they are used\nin modifications:",
            Margin = new Avalonia.Thickness(0, 8, 0, 0),
        });
        _percents = ISOTOPES.Select(isotope =>
        {
            double? enrichment = null;
            if (enrichments != null)
            {
                enrichment = enrichments.Enrichments.FirstOrDefault(item => Equals(item.IsotopeSymbol, isotope.Symbol))?.AtomPercentEnrichment ??
                             BioMassCalc.GetIsotopeEnrichmentDefault(isotope.Symbol);
            }
            var percent = new TextBox { Width = 100, Text = enrichment.HasValue ? (enrichment.Value * 100).ToString(CultureInfo.CurrentCulture) : null };
            AddField(isotope.Name + " (" + isotope.Symbol + ") %:", percent);
            return percent;
        }).ToArray();
    }

    protected override void OkDialog()
    {
        if (!ValidateName(_name, out var name))
            return;
        if (_existing.Any(other => !ReferenceEquals(_enrichments, other) && Equals(name, other.Name)))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "The isotope enrichments named '{0}' already exist.", name), _name);
            return;
        }
        var items = new List<IsotopeEnrichmentItem>();
        for (int i = 0; i < ISOTOPES.Length; i++)
        {
            if (!ValidateDecimal(_percents[i], "The enrichment of " + ISOTOPES[i].Name, IsotopeEnrichmentItem.MIN_ATOM_PERCENT_ENRICHMENT * 100,
                    IsotopeEnrichmentItem.MAX_ATOM_PERCENT_ENRICHMENT * 100, out double percent))
            {
                return;
            }
            items.Add(new IsotopeEnrichmentItem(ISOTOPES[i].Symbol, percent / 100));
        }
        Close(new IsotopeEnrichments(name, items));
    }
}
