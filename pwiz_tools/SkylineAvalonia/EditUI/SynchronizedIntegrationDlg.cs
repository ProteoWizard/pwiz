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

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using pwiz.Common.Collections;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results;
using pwiz.SkylineAvalonia.Controls;
using SkylineResources = pwiz.Skyline.Properties.Resources;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// Edit > Integration > Synchronize Integration, as Skyline's SynchronizedIntegrationDlg: whether to group the
/// replicates by a replicate value, and which replicates, or values, have their peaks changed together. While
/// integration is not synchronized every replicate is checked. Changing the grouping keeps checked the replicates
/// that were. OK closes the dialog with the <see cref="Choice"/> made; Cancel gives null.
/// </summary>
internal sealed class SynchronizedIntegrationDlg : Window
{
    /// <summary>
    /// The grouping chosen, as its persisted string (null for replicates), whether every item is checked, and
    /// the checked items as invariant text.
    /// </summary>
    public sealed record Choice(string? GroupByPersistedString, bool All, string[] Targets);

    private readonly SrmDocument _document;
    private readonly List<ReplicateValue?> _groupByValues = new();
    private readonly ComboBox _groupBy = new() { MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly CheckBox _selectAll = new() { Content = "Select / deselect all" };
    private readonly CheckedListBox _targets = new() { Height = 220 };
    // The items the list shows, by their text
    private Dictionary<string, object> _items = new();
    // The grouping and items last checked, from which a change of grouping chooses what to check
    private (ReplicateValue? GroupBy, HashSet<object> Checked) _memory = (null, new HashSet<object>());
    private bool _updating;

    public SynchronizedIntegrationDlg(SrmDocument document)
    {
        _document = document;
        Title = "Synchronized Integration";
        Width = 320;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _groupByValues.Add(null);
        _groupByValues.AddRange(ReplicateValue.GetGroupableReplicateValues(document));
        _groupBy.ItemsSource = _groupByValues.Select(GroupByTitle).ToList();
        _groupBy.SelectionChanged += (_, _) => GroupByChanged();
        _selectAll.IsCheckedChanged += (_, _) => SelectAllChanged();
        _targets.ItemCheckChanged += (_, _) => TargetCheckChanged();

        if (!document.GetSynchronizeIntegrationChromatogramSets().Any())
        {
            // Synchronized integration is off, so everything is checked
            _groupBy.SelectedIndex = 0;
            SetCheckedTexts(_targets.Texts.ToList());
        }
        else
        {
            var integration = document.Settings.TransitionSettings.Integration;
            int index = _groupByValues.FindIndex(value => value != null &&
                Equals(value.ToPersistedString(), integration.SynchronizedIntegrationGroupBy));
            _groupBy.SelectedIndex = Math.Max(0, index);
            SetCheckedTexts(integration.SynchronizedIntegrationAll
                ? _targets.Texts.ToList()
                : _items.Where(item => integration.SynchronizedIntegrationTargets.Contains(InvariantText(item.Value)))
                    .Select(item => item.Key).ToList());
        }

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock { Text = "Group by:" });
        fields.Children.Add(_groupBy);
        _selectAll.Margin = new Thickness(0, 6, 0, 0);
        fields.Children.Add(_selectAll);
        fields.Children.Add(_targets);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(fields);
        Content = panel;
    }

    private ReplicateValue? SelectedGroupBy => _groupBy.SelectedIndex > 0 ? _groupByValues[_groupBy.SelectedIndex] : null;

    private static string GroupByTitle(ReplicateValue? value) =>
        value != null ? value.Title : SkylineResources.GroupByItem_ToString_Replicates;

    private static string InvariantText(object item) => Convert.ToString(item, CultureInfo.InvariantCulture) ?? string.Empty;

    /// <summary>As GroupByItem.GetItems: the replicate names, or the distinct values of the grouping, in order.</summary>
    private IEnumerable<object> GetItems(ReplicateValue? groupBy, AnnotationCalculator annotationCalc)
    {
        var chromatograms = _document.Settings.MeasuredResults.Chromatograms;
        return groupBy == null
            ? chromatograms.Select(chromSet => (object)chromSet.Name)
            : chromatograms.Select(chromSet => groupBy.GetValue(annotationCalc, chromSet))
                .Distinct()
                .OrderBy(o => o, CollectionUtil.ColumnValueComparer)
                .Select(o => o ?? string.Empty);
    }

    private void SetCheckedTexts(ICollection<string> texts)
    {
        _updating = true;
        _targets.SetCheckedTexts(texts);
        _selectAll.IsChecked = _targets.CheckedTexts.Count > 0;
        _updating = false;
    }

    /// <summary>
    /// As SynchronizedIntegrationDlg.comboGroupBy_SelectedIndexChanged: the list shows the new grouping's items,
    /// checking those whose replicates were all checked before, or none when some value's replicates were only
    /// partly checked.
    /// </summary>
    private void GroupByChanged()
    {
        var groupBy = SelectedGroupBy;
        var annotationCalc = new AnnotationCalculator(_document);
        var newItems = GetItems(groupBy, annotationCalc).ToList();
        var newTexts = newItems.Select(item => item.ToString() ?? string.Empty).ToList();
        if (newTexts.SequenceEqual(_targets.Texts))
            return;
        _items = new Dictionary<string, object>();
        for (int i = 0; i < newItems.Count; i++)
            _items[newTexts[i]] = newItems[i];

        var chromatograms = _document.Settings.MeasuredResults.Chromatograms;
        var selectedChroms = _memory.GroupBy == null
            ? chromatograms.Where(chromSet => _memory.Checked.Contains(chromSet.Name)).ToHashSet()
            : chromatograms.Where(chromSet => _memory.Checked.Contains(_memory.GroupBy.GetValue(annotationCalc, chromSet) ?? string.Empty)).ToHashSet();
        var toCheck = new HashSet<string>();
        if (groupBy == null)
        {
            toCheck = selectedChroms.Select(chromSet => chromSet.Name).ToHashSet();
        }
        else
        {
            foreach (var item in newItems)
            {
                var thisChroms = chromatograms.Where(chromSet =>
                    Equals(item, groupBy.GetValue(annotationCalc, chromSet) ?? string.Empty)).ToArray();
                var selectCount = thisChroms.Count(chromSet => selectedChroms.Contains(chromSet));
                if (selectCount == thisChroms.Length)
                {
                    toCheck.Add(item.ToString() ?? string.Empty);
                }
                else if (selectCount != 0)
                {
                    toCheck.Clear();
                    break;
                }
            }
        }
        _updating = true;
        _targets.SetItems(newTexts, toCheck);
        _selectAll.IsChecked = _targets.CheckedTexts.Count > 0;
        _updating = false;
    }

    private void SelectAllChanged()
    {
        if (_updating)
            return;
        _updating = true;
        _targets.SetCheckedTexts(_selectAll.IsChecked == true ? _targets.Texts.ToList() : new List<string>());
        _updating = false;
        Remember();
    }

    private void TargetCheckChanged()
    {
        if (_updating)
            return;
        _updating = true;
        _selectAll.IsChecked = _targets.CheckedTexts.Count > 0;
        _updating = false;
        Remember();
    }

    private void Remember()
    {
        _memory = (SelectedGroupBy, _targets.CheckedTexts.Select(text => _items[text]).ToHashSet());
    }

    private void OkDialog()
    {
        var checkedTexts = _targets.CheckedTexts;
        Close(new Choice(SelectedGroupBy?.ToPersistedString(),
            _targets.Texts.Count > 0 && checkedTexts.Count == _targets.Texts.Count,
            checkedTexts.Select(text => InvariantText(_items[text])).ToArray()));
    }
}
