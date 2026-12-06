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

using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Pwiz.Gui.Dialogs;
using pwiz.CommonMsData;
using pwiz.CommonMsData.RemoteApi;

namespace Pwiz.Gui.DataSources;

/// <summary>
/// Opens mass spec data sources: files, directories that are really one source (Bruker .d,
/// Waters .raw), and items in remote accounts. A system file picker cannot tell the
/// directory sources apart from folders, which is why this is not one.
/// </summary>
public sealed partial class OpenDataSourceWindow : Window
{
    private readonly DataSourceBrowser _browser;
    private IReadOnlyList<MsDataFileUri>? _result;
    private string? _sortColumn;
    private bool _sortDescending;

    /// <summary>For the XAML previewer.</summary>
    public OpenDataSourceWindow() : this(new DataSourceBrowser())
    {
    }

    /// <summary>A window showing <paramref name="browser"/>, which it disposes when closed.</summary>
    public OpenDataSourceWindow(DataSourceBrowser browser)
    {
        _browser = browser;
        DataContext = browser;
        InitializeComponent();
        browser.ErrorOccurred += message => _ = MessageDialog.ShowAsync(this, message, Title ?? string.Empty);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.F5)
            {
                _browser.Refresh();
                e.Handled = true;
            }
            else if (e.Key == Key.Back && e.KeyModifiers == KeyModifiers.Alt || e.Key == Key.BrowserBack)
            {
                _browser.GoBack();
                e.Handled = true;
            }
        };
    }

    /// <summary>
    /// Shows the edit-accounts window when the user picks "Add/Edit Accounts...", and returns
    /// the accounts as edited, or null when cancelled. Null hides remote browsing.
    /// </summary>
    public Func<Window, Task<IReadOnlyList<RemoteAccount>?>>? EditAccounts { get; set; }

    /// <summary>
    /// Shows the window over <paramref name="owner"/>, starting in <paramref name="initialDirectory"/>
    /// (the user's documents folder when null), and returns the sources chosen, or null when cancelled.
    /// </summary>
    public async Task<IReadOnlyList<MsDataFileUri>?> ShowAsync(Window owner, MsDataFileUri? initialDirectory)
    {
        _browser.SupportsRemote = EditAccounts != null;
        _browser.Navigate(initialDirectory ?? new MsDataFilePath(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)));
        await ShowDialog(owner);
        return _result;
    }

    /// <summary>The folder or remote location the window was showing when it closed.</summary>
    public MsDataFileUri? CurrentDirectory => _browser.CurrentDirectory;

    private IEnumerable<BrowserEntry> SelectedEntries => EntriesView.SelectedItems?.OfType<BrowserEntry>() ?? Enumerable.Empty<BrowserEntry>();

    private void Back_Click(object? sender, RoutedEventArgs e) => _browser.GoBack();

    private void Up_Click(object? sender, RoutedEventArgs e) => _browser.GoUp();

    private void Refresh_Click(object? sender, RoutedEventArgs e) => _browser.Refresh();

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close();

    private void Places_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (PlacesList.SelectedItem is BrowserPlace place)
        {
            _browser.Navigate(place.Location);
            PlacesList.SelectedItem = null;
        }
    }

    private void ColumnHeader_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string column })
            return;
        _sortDescending = column == _sortColumn && !_sortDescending;
        _sortColumn = column;
        _browser.SortBy(column, _sortDescending);
    }

    private void LocationBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        var source = _browser.ResolveTypedPath(LocationBox.Text ?? string.Empty, out bool navigated);
        if (source != null)
            Accept(new[] { source });
        else if (!navigated)
            _ = MessageDialog.ShowAsync(this, "The folder \"" + LocationBox.Text + "\" does not exist.", Title ?? string.Empty);
    }

    private void SourceNameBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _ = OpenAsync();
        }
    }

    /// <summary>The source name text for the selected sources: a name, or several in quotes.</summary>
    private string? SelectionText()
    {
        var names = SelectedEntries.Where(entry => entry.IsSource).Select(entry => entry.Name).ToList();
        return names.Count switch
        {
            0 => null,
            1 => names[0],
            _ => string.Join(" ", names.Select(name => "\"" + name + "\"")),
        };
    }

    private void Entries_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var text = SelectionText();
        if (text != null)
            SourceNameBox.Text = text;
    }

    private void Entries_DoubleTapped(object? sender, TappedEventArgs e) => ActivateSelection();

    private void Entries_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            ActivateSelection();
        }
        else if (e.Key == Key.Back && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            _browser.GoUp();
        }
    }

    /// <summary>A double click or Enter: enters a folder, edits accounts, or opens the sources.</summary>
    private void ActivateSelection()
    {
        var entry = EntriesView.SelectedItem as BrowserEntry;
        if (entry == null)
            return;
        switch (entry.Kind)
        {
            case BrowserEntryKind.EditAccounts:
                _ = EditAccountsAsync();
                break;
            case BrowserEntryKind.Folder:
            case BrowserEntryKind.Account:
                _browser.Navigate(entry.Uri);
                break;
            default:
                _ = OpenAsync();
                break;
        }
    }

    private void Open_Click(object? sender, RoutedEventArgs e)
    {
        if (SelectedEntries.Any(entry => entry.Kind == BrowserEntryKind.EditAccounts))
            _ = EditAccountsAsync();
        else
            _ = OpenAsync();
    }

    private async Task EditAccountsAsync()
    {
        if (EditAccounts == null)
            return;
        var accounts = await EditAccounts(this);
        if (accounts != null)
            _browser.RemoteAccounts = accounts;
        _browser.Navigate(RemoteUrl.EMPTY);
        _browser.Refresh();
    }

    private async Task OpenAsync()
    {
        var selected = SelectedEntries.ToList();
        var sources = selected.Where(entry => entry.IsSource && entry.Uri != null).Select(entry => entry.Uri!).ToList();
        // The name box still shows the selection, unedited: open what is selected.
        if (sources.Count > 0 && SourceNameBox.Text == SelectionText())
        {
            Accept(sources);
            return;
        }

        var folder = selected.FirstOrDefault(entry => entry.IsFolder);
        if (sources.Count == 0 && folder != null)
        {
            _browser.Navigate(folder.Uri);
            return;
        }

        // Typed names: "a b" with quotes around names holding spaces, relative to the current folder.
        var typed = SplitQuoted(SourceNameBox.Text ?? string.Empty);
        if (typed.Count == 0)
        {
            if (sources.Count > 0)
                Accept(sources);
            else
                await MessageDialog.ShowAsync(this, "Please select one or more data sources.", Title ?? string.Empty);
            return;
        }

        var resolved = new List<MsDataFileUri>();
        var invalid = new List<string>();
        foreach (var name in typed)
        {
            var source = _browser.ResolveTypedPath(name, out bool navigated);
            if (navigated)
            {
                SourceNameBox.Text = string.Empty;
                return;
            }
            if (source != null)
                resolved.Add(source);
            else if (_browser.Entries.FirstOrDefault(entry => entry.IsSource && entry.Name == name) is { Uri: { } uri })
                resolved.Add(uri); // a remote item, known only by its name in the listing
            else
                invalid.Add(name);
        }

        if (invalid.Count > 0)
        {
            await MessageDialog.ShowAsync(this, "Some source paths are invalid:" + Environment.NewLine +
                                                string.Join(Environment.NewLine, invalid), "Some source paths are invalid");
            return;
        }
        Accept(resolved);
    }

    private void Accept(IReadOnlyList<MsDataFileUri> sources)
    {
        _result = sources;
        Close();
    }

    /// <inheritdoc/>
    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _browser.Dispose();
    }

    private static List<string> SplitQuoted(string text)
    {
        return Regex.Matches(text, "\"([^\"]*)\"|(\\S+)")
                    .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)
                    .Where(s => s.Length > 0)
                    .ToList();
    }
}
