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

using Avalonia.Controls;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model;
using pwiz.Skyline.Properties;

namespace pwiz.SkylineAvalonia.Menus;

/// <summary>
/// The items of View > Libraries that choose which ions the spectrum graphs label, as ViewMenu's Ion Types, Fragments,
/// Special Ions, Precursor, Charges and Ranks. A document of peptides has ion types, one of small molecules fragments.
/// </summary>
internal sealed class SpectrumIonMenu
{
    private readonly Func<SrmDocument?> _getDocument;
    private readonly Action _refresh;
    private readonly List<(MenuItem Item, Func<bool> IsShown)> _options = new();

    /// <param name="getDocument">Gets the document shown, or null for none</param>
    /// <param name="refresh">Draws the graphs again after a choice</param>
    public SpectrumIonMenu(Func<SrmDocument?> getDocument, Action refresh)
    {
        _getDocument = getDocument;
        _refresh = refresh;
    }

    public void AddTo(MenuItem menu)
    {
        var set = Settings.Default;
        var ionTypes = new MenuItem { Header = "_Ion Types" };
        ionTypes.Items.Add(Option("_A", () => set.ShowAIons, show => set.ShowAIons = show));
        ionTypes.Items.Add(Option("_B", () => set.ShowBIons, show => set.ShowBIons = show));
        ionTypes.Items.Add(Option("_C", () => set.ShowCIons, show => set.ShowCIons = show));
        ionTypes.Items.Add(Option("_X", () => set.ShowXIons, show => set.ShowXIons = show));
        ionTypes.Items.Add(Option("_Y", () => set.ShowYIons, show => set.ShowYIons = show));
        ionTypes.Items.Add(Option("_Z", () => set.ShowZIons, show => set.ShowZIons = show));
        ionTypes.Items.Add(Option("Z\u2022", () => set.ShowZHIons, show => set.ShowZHIons = show));
        ionTypes.Items.Add(Option("Z\u2032", () => set.ShowZHHIons, show => set.ShowZHHIons = show));
        var fragments = Option("_Fragments", () => set.ShowFragmentIons, show => set.ShowFragmentIons = show);
        var specialIons = Option("_Special Ions", () => set.ShowSpecialIons, show => set.ShowSpecialIons = show);
        var losses = new MenuItem { Header = "Neutral _Losses" };
        var charges = new MenuItem { Header = "_Charges" };
        charges.Items.Add(Option("_1", () => set.ShowCharge1, show => set.ShowCharge1 = show));
        charges.Items.Add(Option("_2", () => set.ShowCharge2, show => set.ShowCharge2 = show));
        charges.Items.Add(Option("_3", () => set.ShowCharge3, show => set.ShowCharge3 = show));
        charges.Items.Add(Option("_4", () => set.ShowCharge4, show => set.ShowCharge4 = show));

        menu.Items.Add(new Separator());
        menu.Items.Add(ionTypes);
        menu.Items.Add(fragments);
        menu.Items.Add(specialIons);
        menu.Items.Add(Option("_Precursor", () => set.ShowPrecursorIon, show => set.ShowPrecursorIon = show));
        menu.Items.Add(charges);
        menu.Items.Add(losses);
        menu.Items.Add(Option("_Ranks", () => set.ShowRanks, show => set.ShowRanks = show));
        menu.SubmenuOpened += (_, _) =>
        {
            var documentType = _getDocument()?.DocumentType ?? SrmDocument.DOCUMENT_TYPE.proteomic;
            ionTypes.IsVisible = specialIons.IsVisible = documentType != SrmDocument.DOCUMENT_TYPE.small_molecules;
            fragments.IsVisible = documentType is SrmDocument.DOCUMENT_TYPE.small_molecules or SrmDocument.DOCUMENT_TYPE.mixed;
            FillLosses(losses);
            foreach (var option in _options)
                option.Item.IsChecked = option.IsShown();
        };
    }

    /// <summary>The persistent names of the neutral losses whose ions the spectrum graphs label.</summary>
    public static ICollection<string> ShownLosses
    {
        get => (Settings.Default.ShowLosses ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries);
        private set => Settings.Default.ShowLosses = string.Join(",", value);
    }

    /// <summary>
    /// Shows all the losses of a document newly opened, and those of modifications added to it since.
    /// </summary>
    public static void UpdateLosses(SrmDocument? previous, SrmDocument document)
    {
        if (ReferenceEquals(previous, document))
            return;
        var losses = document.Settings.PeptideSettings.Modifications.StaticModsLosses;
        if (previous == null || !ReferenceEquals(previous.Id, document.Id))
        {
            ShownLosses = losses;
            return;
        }
        var added = losses.Except(previous.Settings.PeptideSettings.Modifications.StaticModsLosses).ToList();
        if (added.Count > 0)
            ShownLosses = ShownLosses.Union(added).ToList();
    }

    // As the losses of IonTypeSelectionPanel, one for each formula of the document's modifications
    private void FillLosses(MenuItem menu)
    {
        menu.Items.Clear();
        foreach (var loss in _getDocument()?.Settings.PeptideSettings.Modifications.StaticModsDeduped ?? Enumerable.Empty<FragmentLoss>())
        {
            string name = loss.PersistentName;
            var item = new MenuItem
            {
                Header = loss.ToString().Replace("_", "__"), ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = ShownLosses.Contains(name),
            };
            item.Click += (_, _) =>
            {
                ShownLosses = ShownLosses.Contains(name)
                    ? ShownLosses.Where(shown => shown != name).ToList()
                    : ShownLosses.Append(name).ToList();
                item.IsChecked = ShownLosses.Contains(name);
                _refresh();
            };
            menu.Items.Add(item);
        }
        menu.IsVisible = menu.Items.Count > 0;
    }

    private MenuItem Option(string header, Func<bool> isShown, Action<bool> show)
    {
        var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.CheckBox };
        item.Click += (_, _) =>
        {
            show(!isShown());
            item.IsChecked = isShown();
            _refresh();
        };
        _options.Add((item, isShown));
        return item;
    }
}
