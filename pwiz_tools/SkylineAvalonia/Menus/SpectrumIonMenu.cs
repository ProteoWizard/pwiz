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
        menu.Items.Add(Option("_Ranks", () => set.ShowRanks, show => set.ShowRanks = show));
        menu.SubmenuOpened += (_, _) =>
        {
            var documentType = _getDocument()?.DocumentType ?? SrmDocument.DOCUMENT_TYPE.proteomic;
            ionTypes.IsVisible = specialIons.IsVisible = documentType != SrmDocument.DOCUMENT_TYPE.small_molecules;
            fragments.IsVisible = documentType is SrmDocument.DOCUMENT_TYPE.small_molecules or SrmDocument.DOCUMENT_TYPE.mixed;
            foreach (var option in _options)
                option.Item.IsChecked = option.IsShown();
        };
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
