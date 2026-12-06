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

using System.Collections.ObjectModel;
using System.Globalization;
using pwiz.Common.Collections;
using pwiz.CommonMsData;
using pwiz.CommonMsData.RemoteApi;

namespace Pwiz.Gui.DataSources;

/// <summary>A place in the browser's side bar.</summary>
public sealed record BrowserPlace(string Name, MsDataFileUri? Location);

/// <summary>
/// The state behind the data source browser: where it is, what that location holds, and how
/// to move around. Lists local folders, which the <see cref="SourceClassifier"/> splits into
/// folders and data sources, and remote accounts through their <see cref="RemoteSession"/>.
/// It touches no UI: change notifications arrive on the synchronization context it was made on.
/// </summary>
public sealed class DataSourceBrowser : ObservableObject, IDisposable
{
    /// <summary>The source type filter that lists every source.</summary>
    public const string AnySourceType = "Any spectra format";

    private readonly SynchronizationContext _uiContext;
    private readonly SourceClassifier _classifier;
    private readonly Stack<MsDataFileUri?> _history = new();
    private List<BrowserEntry> _allEntries = new();
    private CancellationTokenSource? _listingCancellation;
    private RemoteSession? _remoteSession;
    private MsDataFileUri? _currentDirectory;
    private string _status = string.Empty;
    private bool _isBusy;
    private string _selectedSourceType = AnySourceType;
    private IReadOnlyList<RemoteAccount> _remoteAccounts = Array.Empty<RemoteAccount>();

    /// <summary>A browser classifying entries with <paramref name="classifier"/> (DataSourceUtil's rules
    /// when null) and offering <paramref name="sourceTypes"/> as filters.</summary>
    public DataSourceBrowser(SourceClassifier? classifier = null, IEnumerable<string>? sourceTypes = null)
    {
        _uiContext = SynchronizationContext.Current ?? new SynchronizationContext();
        _classifier = classifier ?? new SourceClassifier();
        SourceTypes = new[] { AnySourceType }
            .Concat((sourceTypes ?? Array.Empty<string>()).OrderBy(t => t, StringComparer.CurrentCultureIgnoreCase))
            .ToArray();
    }

    /// <summary>Raised when a remote listing fails; the browser shows what it has.</summary>
    public event Action<string>? ErrorOccurred;

    /// <summary>The current location's contents, after the source type filter.</summary>
    public ObservableCollection<BrowserEntry> Entries { get; } = new();

    /// <summary>The source type filters, <see cref="AnySourceType"/> first.</summary>
    public IReadOnlyList<string> SourceTypes { get; }

    /// <summary>Only sources of this type are listed; folders always are.</summary>
    public string SelectedSourceType
    {
        get => _selectedSourceType;
        set
        {
            if (SetProperty(ref _selectedSourceType, value))
                ApplyFilter();
        }
    }

    /// <summary>The location shown: a local folder, a remote URL, or null for the computer's drives.</summary>
    public MsDataFileUri? CurrentDirectory
    {
        get => _currentDirectory;
        private set
        {
            if (SetProperty(ref _currentDirectory, value))
            {
                OnPropertyChanged(nameof(LocationText));
                OnPropertyChanged(nameof(CanGoUp));
            }
        }
    }

    /// <summary>The current location as the address box shows it.</summary>
    public string LocationText => CurrentDirectory switch
    {
        null => "Computer",
        MsDataFilePath path => path.FilePath,
        RemoteUrl remoteUrl when remoteUrl.Equals(RemoteUrl.EMPTY) => "Remote Accounts",
        RemoteUrl remoteUrl => FindAccount(remoteUrl)?.AccountAlias + "/" + string.Join("/", remoteUrl.GetPathParts()),
        var other => other.ToString() ?? string.Empty,
    };

    /// <summary>Progress text while a listing is under way.</summary>
    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    /// <summary>True while a listing is under way.</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    /// <summary>True when there is a previous location.</summary>
    public bool CanGoBack => _history.Count > 0;

    /// <summary>True when the location has a parent.</summary>
    public bool CanGoUp => CurrentDirectory switch
    {
        MsDataFilePath => true, // a drive root goes up to Computer
        RemoteUrl remoteUrl => !remoteUrl.Equals(RemoteUrl.EMPTY),
        _ => false,
    };

    /// <summary>The remote accounts listed under Remote Accounts.</summary>
    public IReadOnlyList<RemoteAccount> RemoteAccounts
    {
        get => _remoteAccounts;
        set
        {
            _remoteAccounts = value;
            OnPropertyChanged();
            if (_remoteSession != null && !value.Contains(_remoteSession.Account))
                RemoteSession = null;
        }
    }

    /// <summary>Whether the side bar offers remote accounts.</summary>
    public bool SupportsRemote { get; set; }

    /// <summary>The side bar: home, desktop, documents, computer and, if supported, remote accounts.</summary>
    public IReadOnlyList<BrowserPlace> Places
    {
        get
        {
            var places = new List<BrowserPlace>
            {
                new("Home", new MsDataFilePath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))),
                new("Desktop", new MsDataFilePath(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory))),
                new("Documents", new MsDataFilePath(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments))),
                new("Computer", null),
            };
            if (SupportsRemote)
                places.Add(new BrowserPlace("Remote Accounts", RemoteUrl.EMPTY));
            return places.Where(p => p.Location is not MsDataFilePath path || Directory.Exists(path.FilePath)).ToList();
        }
    }

    private RemoteSession? RemoteSession
    {
        get => _remoteSession;
        set
        {
            if (ReferenceEquals(_remoteSession, value))
                return;
            _remoteSession?.Dispose();
            _remoteSession = value;
            if (value != null)
            {
                value.ContentsAvailable += () =>
                {
                    if (ReferenceEquals(value, _remoteSession))
                        _uiContext.Post(_ => RefreshRemote(), null);
                };
            }
        }
    }

    /// <summary>Stops any listing and closes the remote session.</summary>
    public void Dispose()
    {
        _listingCancellation?.Cancel();
        RemoteSession = null;
    }

    /// <summary>Goes to <paramref name="location"/>, remembering where it was for Back.</summary>
    public void Navigate(MsDataFileUri? location)
    {
        if (Equals(location, CurrentDirectory) && Entries.Count > 0)
            return;
        if (CurrentDirectory != null || Entries.Count > 0)
            _history.Push(CurrentDirectory);
        OnPropertyChanged(nameof(CanGoBack));
        Show(location);
    }

    /// <summary>Returns to the previous location.</summary>
    public void GoBack()
    {
        if (_history.Count == 0)
            return;
        var previous = _history.Pop();
        OnPropertyChanged(nameof(CanGoBack));
        Show(previous);
    }

    /// <summary>Goes to the parent of the location; from a drive root, to the computer's drives.</summary>
    public void GoUp()
    {
        switch (CurrentDirectory)
        {
            case MsDataFilePath path:
                var parent = Directory.GetParent(path.FilePath);
                Navigate(parent == null ? null : new MsDataFilePath(parent.FullName));
                break;
            case RemoteUrl remoteUrl when !remoteUrl.Equals(RemoteUrl.EMPTY):
                var parts = remoteUrl.GetPathParts().ToList();
                Navigate(parts.Count > 0 && !string.IsNullOrEmpty(remoteUrl.EncodedPath)
                    ? remoteUrl.ChangePathParts(parts.Take(parts.Count - 1))
                    : RemoteUrl.EMPTY);
                break;
        }
    }

    /// <summary>Lists the current location again, from the server for a remote one.</summary>
    public void Refresh()
    {
        if (CurrentDirectory is RemoteUrl remoteUrl && !remoteUrl.Equals(RemoteUrl.EMPTY))
            RemoteSession?.RetryFetchContents(remoteUrl);
        Show(CurrentDirectory);
    }

    /// <summary>
    /// Resolves typed text the way a file dialog does: an existing folder is navigated to, an
    /// existing data source is returned, a relative name is tried against the current folder.
    /// Returns null when the text was a folder (now shown) or names nothing that exists.
    /// </summary>
    public MsDataFileUri? ResolveTypedPath(string text, out bool navigated)
    {
        navigated = false;
        text = text.Trim().Trim('"');
        if (text.Length == 0)
            return null;
        var candidates = new List<string> { text };
        if (CurrentDirectory is MsDataFilePath current && !Path.IsPathRooted(text))
            candidates.Insert(0, Path.Combine(current.FilePath, text));
        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
                return _classifier.ClassifyFile(new FileInfo(candidate)) != null ? new MsDataFilePath(candidate) : null;
            if (Directory.Exists(candidate))
            {
                if (_classifier.ClassifyDirectory(new DirectoryInfo(candidate)) != null)
                    return new MsDataFilePath(candidate);
                Navigate(new MsDataFilePath(Path.GetFullPath(candidate)));
                navigated = true;
                return null;
            }
        }
        return null;
    }

    private void Show(MsDataFileUri? location)
    {
        _listingCancellation?.Cancel();
        _listingCancellation = null;
        if (location is RemoteUrl remoteUrl && remoteUrl.Equals(RemoteUrl.EMPTY) && RemoteAccounts.Count == 1)
            location = RemoteAccounts[0].GetRootUrl(); // one account: skip the level that lists accounts
        CurrentDirectory = location;
        switch (location)
        {
            case null:
                SetEntries(ListComputer());
                break;
            case RemoteUrl url when url.Equals(RemoteUrl.EMPTY):
                SetEntries(ListAccounts());
                break;
            case RemoteUrl:
                RefreshRemote();
                break;
            case MsDataFilePath path:
                ListLocalAsync(path.FilePath);
                break;
        }
    }

    private static List<BrowserEntry> ListComputer()
    {
        var entries = new List<BrowserEntry>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            // Linux reports every mount, /proc and /sys among them; keep the ones holding files.
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Network or DriveType.Removable or DriveType.CDRom))
                continue;
            string label;
            try
            {
                label = drive.IsReady && drive.VolumeLabel.Length > 0 && OperatingSystem.IsWindows()
                    ? string.Format(CultureInfo.CurrentCulture, "{0} ({1})", drive.VolumeLabel, drive.Name)
                    : drive.Name;
            }
            catch (IOException)
            {
                label = drive.Name;
            }
            catch (UnauthorizedAccessException)
            {
                label = drive.Name;
            }
            entries.Add(new BrowserEntry(new MsDataFilePath(drive.RootDirectory.FullName), label, string.Empty, BrowserEntryKind.Folder));
        }
        return entries;
    }

    private List<BrowserEntry> ListAccounts()
    {
        var entries = RemoteAccounts
            .Select(account => new BrowserEntry(account.GetRootUrl(), account.AccountAlias, string.Empty, BrowserEntryKind.Account))
            .ToList();
        entries.Add(new BrowserEntry(null, "Add/Edit Accounts...", string.Empty, BrowserEntryKind.EditAccounts));
        return entries;
    }

    private void RefreshRemote()
    {
        if (CurrentDirectory is not RemoteUrl remoteUrl || remoteUrl.Equals(RemoteUrl.EMPTY))
            return;
        var account = FindAccount(remoteUrl);
        if (account == null)
        {
            ErrorOccurred?.Invoke("Cannot find the remote account for " + remoteUrl.Username + "@" + remoteUrl.ServerUrl + ".");
            Show(RemoteUrl.EMPTY);
            return;
        }

        try
        {
            if (RemoteSession == null || !Equals(RemoteSession.Account, account))
                RemoteSession = RemoteSession.CreateSession(account);
            bool isComplete = RemoteSession.AsyncFetchContents(remoteUrl, out var exception);
            var entries = RemoteSession.ListContents(remoteUrl).Select(item => new BrowserEntry(item.MsDataFileUri, item.Label, item.Type,
                DataSourceUtil.IsFolderType(item.Type) || DataSourceUtil.IsSampleSetType(item.Type) ? BrowserEntryKind.Folder : BrowserEntryKind.Source)
            {
                Size = item.FileSize,
                Modified = item.LastModified,
            }).ToList();
            SetEntries(entries, sort: false);
            IsBusy = !isComplete;
            Status = isComplete ? string.Empty : "Waiting for the server...";
            if (exception != null)
                ErrorOccurred?.Invoke(exception.Message);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Authentication and connection failures surface here; show the account list again.
            IsBusy = false;
            Status = string.Empty;
            ErrorOccurred?.Invoke(account.AccountAlias + ": " + e.Message);
            SetEntries(new List<BrowserEntry>());
        }
    }

    private void ListLocalAsync(string directory)
    {
        var cancellation = new CancellationTokenSource();
        _listingCancellation = cancellation;
        var token = cancellation.Token;
        IsBusy = true;
        Status = "Scanning...";
        Entries.Clear();
        _allEntries = new List<BrowserEntry>();

        Task.Run(() =>
        {
            var entries = new List<BrowserEntry>();
            var dirInfo = new DirectoryInfo(directory);
            foreach (var subdirectory in dirInfo.EnumerateDirectories())
            {
                token.ThrowIfCancellationRequested();
                if (subdirectory.Attributes.HasFlag(FileAttributes.Hidden) || subdirectory.Name.StartsWith('.'))
                    continue;
                var type = _classifier.ClassifyDirectory(subdirectory);
                entries.Add(type == null
                    ? new BrowserEntry(new MsDataFilePath(subdirectory.FullName), subdirectory.Name, string.Empty, BrowserEntryKind.Folder)
                        { Modified = SafeLastWriteTime(subdirectory) }
                    : new BrowserEntry(new MsDataFilePath(subdirectory.FullName), subdirectory.Name, type, BrowserEntryKind.Source)
                        { Modified = SafeLastWriteTime(subdirectory), Size = SafeDirectorySize(subdirectory) });
                if (entries.Count % 50 == 0)
                {
                    int count = entries.Count;
                    _uiContext.Post(_ => { if (!token.IsCancellationRequested) Status = "Scanning... " + count + " items"; }, null);
                }
            }
            foreach (var file in dirInfo.EnumerateFiles())
            {
                token.ThrowIfCancellationRequested();
                var type = _classifier.ClassifyFile(file);
                if (type != null)
                    entries.Add(new BrowserEntry(new MsDataFilePath(file.FullName), file.Name, type, BrowserEntryKind.Source)
                        { Size = (ulong) file.Length, Modified = SafeLastWriteTime(file) });
            }
            return entries;
        }, token).ContinueWith(task => _uiContext.Post(_ =>
        {
            if (token.IsCancellationRequested)
                return;
            IsBusy = false;
            Status = string.Empty;
            if (task.IsFaulted)
            {
                ErrorOccurred?.Invoke("An error occurred attempting to retrieve the contents of this directory:" +
                                      Environment.NewLine + task.Exception?.GetBaseException().Message);
                SetEntries(new List<BrowserEntry>());
                return;
            }
            SetEntries(task.Result);
        }, null), TaskScheduler.Default);
    }

    private static DateTime? SafeLastWriteTime(FileSystemInfo info)
    {
        try
        {
            return info.LastWriteTime;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static ulong? SafeDirectorySize(DirectoryInfo directory)
    {
        try
        {
            return (ulong) directory.EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void SetEntries(List<BrowserEntry> entries, bool sort = true)
    {
        if (sort)
        {
            // Folders first, then natural order: A1.raw, A5.raw, A22.raw
            entries.Sort((x, y) => x.IsFolder != y.IsFolder
                ? (x.IsFolder ? -1 : 1)
                : NaturalFilenameComparer.Compare(x.Name, y.Name));
        }
        _allEntries = entries;
        ApplyFilter();
    }

    /// <summary>Sorts the listing by a column, folders staying first.</summary>
    public void SortBy(string column, bool descending)
    {
        Comparison<BrowserEntry> compare = column switch
        {
            nameof(BrowserEntry.Type) => (x, y) => string.Compare(x.TypeText, y.TypeText, StringComparison.CurrentCultureIgnoreCase),
            nameof(BrowserEntry.Size) => (x, y) => Nullable.Compare(x.Size, y.Size),
            nameof(BrowserEntry.Modified) => (x, y) => Nullable.Compare(x.Modified, y.Modified),
            _ => (x, y) => NaturalFilenameComparer.Compare(x.Name, y.Name),
        };
        var sorted = _allEntries.ToList();
        sorted.Sort((x, y) =>
        {
            if (x.IsFolder != y.IsFolder)
                return x.IsFolder ? -1 : 1;
            int result = compare(x, y);
            return descending ? -result : result;
        });
        _allEntries = sorted;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        Entries.Clear();
        foreach (var entry in _allEntries)
        {
            if (entry.IsSource && SelectedSourceType != AnySourceType && entry.Type != SelectedSourceType)
                continue;
            Entries.Add(entry);
        }
    }

    private RemoteAccount? FindAccount(RemoteUrl remoteUrl)
    {
        return RemoteAccounts.FirstOrDefault(account => Equals(account.ServerUrl, remoteUrl.ServerUrl) &&
                                                        Equals(account.Username, remoteUrl.Username));
    }
}
