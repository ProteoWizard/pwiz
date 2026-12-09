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

using System.Xml.Serialization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Pwiz.Gui.Dialogs;
using pwiz.Common.Collections;
using pwiz.Common.DataBinding;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.MetadataExtraction;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Model.Lists;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Util;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Controls.GroupComparison;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Chooses what of the user's annotations, lists, result file rules, group comparisons and reports a document
/// has, as Skyline's DocumentSettingsDlg (Document Settings), where new ones are defined too. Each tab checks the
/// ones the document has among all the user has. Closing with OK gives true, and <see cref="ChangeDocument"/>
/// then makes the change; Cancel gives false.
/// </summary>
internal sealed class DocumentSettingsDlg : Window
{
    /// <summary>The tabs, in Skyline's order.</summary>
    public enum TABS { annotations, metadata_rules, lists, group_comparisons, reports }

    private readonly SrmDocument _document;
    private readonly DataSettings _originalSettings;
    private readonly TabControl _tabs = new();
    private readonly CheckedSettingsList<AnnotationDef> _annotations;
    private readonly CheckedSettingsList<MetadataRuleSet> _ruleSets;
    private readonly CheckedSettingsList<ListData> _lists;
    private readonly CheckedSettingsList<GroupComparisonDef> _groupComparisons;
    private readonly CheckedListBox _reports = new();
    // The reports a document can keep: the user's, then any only the document has
    private readonly ViewSpecList _reportChoices;
    // The user's lists, with the document's items, which the Lists tab chooses among
    private ListDefList _listDefList;

    public DocumentSettingsDlg(SrmDocument document)
    {
        _document = document;
        var dataSettings = document.Settings.DataSettings;
        _originalSettings = dataSettings;
        Title = "Document Settings";
        Width = 520;
        Height = 440;
        MinWidth = 420;
        MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _annotations = new CheckedSettingsList<AnnotationDef>(() => Settings.Default.AnnotationDefList,
            list => Settings.Default.AnnotationDefList = (AnnotationDefList)list);
        _annotations.LoadList(dataSettings.AnnotationDefs);
        _ruleSets = new CheckedSettingsList<MetadataRuleSet>(() => Settings.Default.MetadataRuleSets,
            list => Settings.Default.MetadataRuleSets = (MetadataRuleSetList)list);
        _ruleSets.LoadList(dataSettings.MetadataRuleSets);
        _listDefList = new ListDefList().ChangeAddRange(Settings.Default.ListDefList.Concat(dataSettings.Lists));
        _lists = new CheckedSettingsList<ListData>(() => _listDefList, list => _listDefList = (ListDefList)list);
        _lists.LoadList(dataSettings.Lists);
        _groupComparisons = new CheckedSettingsList<GroupComparisonDef>(() => Settings.Default.GroupComparisonDefList,
            list => Settings.Default.GroupComparisonDefList = (GroupComparisonDefList)list);
        _groupComparisons.LoadList(dataSettings.GroupComparisonDefs);

        var savedReports = SavedReports;
        var savedNames = new HashSet<string>(savedReports.ViewSpecs.Select(view => view.Name));
        _reportChoices = new ViewSpecList(savedReports.ViewSpecLayouts.Concat(
            dataSettings.ViewSpecList.ViewSpecLayouts.Where(view => !savedNames.Contains(view.Name))));
        _reports.SetItems(_reportChoices.ViewSpecs.Select(view => view.Name),
            dataSettings.ViewSpecList.ViewSpecs.Select(view => view.Name).ToHashSet());

        _tabs.ItemsSource = new[]
        {
            new TabItem { Header = "Annotations", Content = CreateTab(
                "Annotations are user defined attributes which you can associate with elements in a Skyline document. Use this dialog to control which annotations are available in this document, as well as to define new annotations.",
                _annotations.ListBox, ("Add...", AddAnnotation), ("Edit List...", EditAnnotationList)) },
            new TabItem { Header = "Result Files", Content = CreateTab(
                "Result file rules specify annotations and other properties that should be automatically set when result files are imported into a Skyline document. The source of these values can be parts of the result file name as well as other attributes of the result files.",
                _ruleSets.ListBox, ("Add...", AddMetadataRule), ("Edit List...", EditMetadataRuleList)) },
            new TabItem { Header = "Lists", Content = CreateTab(
                "Lists can contain arbitrary data to be associated with the Skyline document. You can associate list items with elements in the document by defining a lookup Annotation.",
                _lists.ListBox, ("Add...", AddList), ("Manage Lists...", ManageLists)) },
            new TabItem { Header = "Group Comparisons", Content = CreateTab(
                "Group comparisons specify the settings to use when comparing results from different subsets of the replicates to each other. Annotations are used to specify which replicates belong to which subset.",
                _groupComparisons.ListBox, ("Add...", AddGroupComparison), ("Edit List...", EditGroupComparisonList)) },
            new TabItem { Header = "Reports", Content = CreateTab(
                "Choose which report definitions you would like saved in the Skyline document. These reports may be available in the Document Grid, Results Grid, or other windows.",
                _reports) },
        };

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel();
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(_tabs);
        Content = panel;
    }

    /// <summary>
    /// Edits a result file rule set, as Skyline's MetadataRuleSetEditor: over the window given, on the
    /// document given, which has every annotation the user has defined, the rule set to edit, new for
    /// Add, and the rule sets there are, whose names it must not repeat. Gives the rule set as edited, or
    /// null when the user cancelled. A <see cref="SettingsUI.MetadataRuleSetEditor"/> unless set otherwise.
    /// </summary>
    public Func<Window, SrmDocument, MetadataRuleSet, IReadOnlyList<MetadataRuleSet>, Task<MetadataRuleSet?>> MetadataRuleSetEditor { get; set; } =
        (owner, document, ruleSet, existing) => new MetadataRuleSetEditor(document, ruleSet, existing).ShowDialog<MetadataRuleSet?>(owner);

    public void SelectTab(TABS tab)
    {
        _tabs.SelectedIndex = (int)tab;
    }

    private static ViewSpecList SavedReports =>
        Settings.Default.PersistedViews.GetViewSpecList(PersistedViews.MainGroup.Id) ?? ViewSpecList.EMPTY;

    private SrmDocument.DOCUMENT_TYPE ModeUI => _document.DocumentType;

    private static Control CreateTab(string description, ListBox listBox, params (string Text, Action Click)[] buttonActions)
    {
        var buttons = new StackPanel { Spacing = 4, Width = 110, Margin = new Thickness(8, 0, 0, 0) };
        foreach (var (text, click) in buttonActions)
        {
            var button = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch };
            button.Click += (_, _) => click();
            buttons.Children.Add(button);
        }
        var label = new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        var panel = new DockPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(label, PanelDock.Top);
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(label);
        panel.Children.Add(buttons);
        panel.Children.Add(listBox);
        return panel;
    }

    /// <summary>The document's data settings as chosen, as DocumentSettingsDlg.GetDataSettings.</summary>
    public DataSettings GetDataSettings(DataSettings dataSettings)
    {
        var checkedReports = new HashSet<string>(_reports.CheckedTexts);
        return dataSettings.ChangeAnnotationDefs(_annotations.Chosen)
            .ChangeViewSpecList(_reportChoices.Filter(view => checkedReports.Contains(view.Name)))
            .ChangeListDefs(_lists.Chosen)
            .ChangeGroupComparisonDefs(_groupComparisons.Chosen)
            .ChangeExtractedMetadata(_ruleSets.Chosen);
    }

    /// <summary>
    /// The document with the data settings as chosen, the result file rules applied, as Skyline's
    /// ShowDocumentSettingsDialog changes it; the document itself when nothing changed.
    /// </summary>
    public SrmDocument ChangeDocument(SrmDocument document)
    {
        var dataSettingsNew = GetDataSettings(document.Settings.DataSettings);
        if (Equals(dataSettingsNew, document.Settings.DataSettings))
            return document;
        document = document.ChangeSettings(document.Settings.ChangeDataSettings(dataSettingsNew));
        return MetadataExtractor.ApplyRules(document, null, out _);
    }

    private void AddAnnotation()
    {
        var dlg = new DefineAnnotationDlg(Settings.Default.AnnotationDefList, ModeUI);
        ShowChildDialog(dlg, (AnnotationDef? annotationDef) =>
        {
            if (annotationDef == null)
                return;
            var chosen = _annotations.Chosen.ToList();
            chosen.Add(annotationDef);
            Settings.Default.AnnotationDefList = Settings.Default.AnnotationDefList.ChangeAdd(annotationDef);
            _annotations.LoadList(chosen);
        });
    }

    private void EditAnnotationList()
    {
        _annotations.EditList(this, (owner, annotationDef, existing) =>
        {
            var dlg = new DefineAnnotationDlg(existing, ModeUI);
            dlg.SetAnnotationDef(annotationDef);
            return dlg.ShowDialog<AnnotationDef?>(owner);
        }, Settings.Default.AnnotationDefList.CopyItem);
    }

    private void AddGroupComparison()
    {
        var dlg = new EditGroupComparisonDlg(_document, GroupComparisonDef.EMPTY, Settings.Default.GroupComparisonDefList);
        ShowChildDialog(dlg, (GroupComparisonDef? groupComparisonDef) =>
        {
            if (groupComparisonDef == null)
                return;
            var chosen = _groupComparisons.Chosen.ToList();
            chosen.Add(groupComparisonDef);
            Settings.Default.GroupComparisonDefList = Settings.Default.GroupComparisonDefList.ChangeAdd(groupComparisonDef);
            _groupComparisons.LoadList(chosen);
        });
    }

    private void EditGroupComparisonList()
    {
        _groupComparisons.EditList(this, (owner, groupComparisonDef, existing) =>
            new EditGroupComparisonDlg(_document, groupComparisonDef ?? GroupComparisonDef.EMPTY, existing)
                .ShowDialog<GroupComparisonDef?>(owner), Settings.Default.GroupComparisonDefList.CopyItem);
    }

    private void AddList()
    {
        var dlg = new ListDesigner(ListData.EMPTY, _listDefList);
        ShowChildDialog(dlg, (ListData? listData) =>
        {
            if (listData == null)
                return;
            var chosen = _lists.Chosen.ToList();
            chosen.Add(listData);
            _listDefList = _listDefList.ChangeAdd(listData);
            _lists.LoadList(chosen);
        });
    }

    private void ManageLists()
    {
        _lists.EditList(this, (owner, listData, existing) =>
            new ListDesigner(listData, existing).ShowDialog<ListData?>(owner), _listDefList.CopyItem);
    }

    private void AddMetadataRule()
    {
        MetadataRuleSetEditor(this, GetDocumentForEditor(), new MetadataRuleSet(typeof(ResultFile)), Settings.Default.MetadataRuleSets.ToList())
            .ContinueWith(task =>
            {
                if (task.Result is not { } ruleSet)
                    return;
                var chosen = _ruleSets.Chosen.ToList();
                Settings.Default.MetadataRuleSets = Settings.Default.MetadataRuleSets.ChangeAdd(ruleSet);
                chosen.Add(ruleSet);
                _ruleSets.LoadList(chosen);
            }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void EditMetadataRuleList()
    {
        var document = GetDocumentForEditor();
        _ruleSets.EditList(this, (owner, ruleSet, existing) =>
            MetadataRuleSetEditor(owner, document, ruleSet ?? new MetadataRuleSet(typeof(ResultFile)), existing),
            Settings.Default.MetadataRuleSets.CopyItem);
    }

    /// <summary>
    /// As DocumentSettingsDlg.GetDocumentForEditor: the document with every annotation the user has
    /// defined, so a rule can set one not yet in the document.
    /// </summary>
    public SrmDocument GetDocumentForEditor()
    {
        var document = _document;
        var annotationDefs = new MappedList<string, AnnotationDef>();
        annotationDefs.AddRange(document.Settings.DataSettings.AnnotationDefs);
        annotationDefs.AddRange(Settings.Default.AnnotationDefList);
        if (!annotationDefs.SequenceEqual(document.Settings.DataSettings.AnnotationDefs))
        {
            document = document.ChangeSettingsNoDiff(document.Settings.ChangeDataSettings(
                document.Settings.DataSettings.ChangeAnnotationDefs(annotationDefs)));
        }
        return document;
    }

    /// <summary>
    /// As DocumentSettingsDlg.OkDialog: asks before items of lists taken out of the document are deleted,
    /// and before rules that fail are kept, then saves the user's lists without their items.
    /// </summary>
    private void OkDialog()
    {
        var chosenLists = new HashSet<string>(_lists.Chosen.Select(list => list.ListName));
        var removedListsWithData = _document.Settings.DataSettings.Lists
            .Where(list => !chosenLists.Contains(list.ListName) && list.RowCount > 0).ToArray();
        if (removedListsWithData.Length == 0)
        {
            ValidateMetadataRules();
            return;
        }
        string message;
        if (removedListsWithData.Length == 1)
        {
            var list = removedListsWithData[0];
            message = string.Format("The list '{0}' has {1} items in it. If you remove that list from your document, those items will be deleted. Are you sure you want to delete those items from that list?",
                list.ListName, list.RowCount);
        }
        else
        {
            message = string.Join(Environment.NewLine, new[] { "The following lists have items in them which will be deleted when you remove the lists from your document:" }
                .Concat(removedListsWithData.Select(list => string.Format("List '{0}' with {1} items", list.ListName, list.RowCount)))
                .Concat(new[] { "Are you sure you want to delete those items from those lists?" }));
        }
        ConfirmThen(message, ValidateMetadataRules);
    }

    private void ValidateMetadataRules()
    {
        var newDataSettings = GetDataSettings(_document.Settings.DataSettings);
        if (newDataSettings.MetadataRuleSets.Any() && !Equals(_originalSettings, newDataSettings))
        {
            var document = _document.ChangeSettings(_document.Settings.ChangeDataSettings(newDataSettings));
            MetadataExtractor.ApplyRules(document, null, out CommonException<MetadataExtractor.RuleError> error);
            if (error != null)
            {
                ConfirmThen(string.Format("An error occurred while applying the rule set '{0}'. Do you want to continue with the change to the Document Settings?",
                    error.ExceptionDetail.RuleName) + Environment.NewLine + error.ExceptionDetail.Message, Accept);
                return;
            }
        }
        Accept();
    }

    private void Accept()
    {
        Settings.Default.ListDefList = Settings.Default.ListDefList.ChangeItems(_lists.List.Select(list => list.DeleteAllRows()));
        Close(true);
    }

    private void ConfirmThen(string message, Action onOk)
    {
        MessageDialog.ShowAsync(this, message, MainWindow.AppName, MessageButtons.OkCancel).ContinueWith(task =>
        {
            if (task.Result == MessageResult.Ok)
                onOk();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void ShowChildDialog<T>(Window dialog, Action<T?> onClosed)
    {
        dialog.ShowDialog<T?>(this).ContinueWith(task => onClosed(task.Result), TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// A list of the user's settings in a checked list, as Skyline's SettingsListBoxDriver: the items are
    /// the list's, by name, and the checked ones are the document's.
    /// </summary>
    private sealed class CheckedSettingsList<TItem> where TItem : IKeyContainer<string>, IXmlSerializable
    {
        private readonly Func<SettingsList<TItem>> _getList;
        private readonly Action<SettingsList<TItem>> _setList;

        public CheckedSettingsList(Func<SettingsList<TItem>> getList, Action<SettingsList<TItem>> setList)
        {
            _getList = getList;
            _setList = setList;
        }

        public CheckedListBox ListBox { get; } = new();

        public SettingsList<TItem> List
        {
            get => _getList();
            set => _setList(value);
        }

        /// <summary>The checked items, in the list's order.</summary>
        public TItem[] Chosen
        {
            get
            {
                var list = List;
                return ListBox.CheckedTexts.Select(name => list.TryGetValue(name, out var item) ? item : default)
                    .Where(item => item != null).Select(item => item!).ToArray();
            }
        }

        /// <summary>Shows the list's items, checking the chosen ones, and keeping the selected item selected.</summary>
        public void LoadList(IEnumerable<TItem> chosen)
        {
            var chosenNames = new HashSet<string>(chosen.Select(item => item.GetKey()));
            ListBox.SetItems(List.Select(item => item.GetKey()), chosenNames, ListBox.SelectedText);
        }

        /// <summary>
        /// Edits the whole list in an <see cref="EditListDlg{TList,TItem}"/>, as SettingsListBoxDriver.EditList,
        /// keeping checked the items still in it.
        /// </summary>
        public void EditList(Window owner, Func<Window, TItem?, IReadOnlyList<TItem>, Task<TItem?>>? itemEditor, Func<TItem, TItem> copyItem)
        {
            var dlg = new EditListDlg<SettingsListBase<TItem>, TItem>(List) { ItemEditor = itemEditor, CopyItemFunc = copyItem };
            dlg.ShowDialog<IReadOnlyList<TItem>?>(owner).ContinueWith(task =>
            {
                var listNew = task.Result;
                if (listNew == null)
                    return;
                List = (SettingsList<TItem>)List.ChangeItemsWith(items =>
                {
                    items.Clear();
                    items.AddRange(listNew);
                });
                LoadList(Chosen);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }
}
