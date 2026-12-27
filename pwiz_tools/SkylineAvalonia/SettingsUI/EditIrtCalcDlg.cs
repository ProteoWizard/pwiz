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
using Pwiz.Gui.Dialogs;
using pwiz.Common.Collections;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.RetentionTimes;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Edit iRT Calculator, as Skyline's EditIrtCalcDlg: the name, the iRT database file, created or opened, the
/// standard peptides, chosen from the iRT standards or calibrated from the document's results, and the other
/// peptides with their iRT values, each a grid the user can type or paste into. OK saves the peptides to the
/// database and closes with the calculator, or null when cancelled.
/// </summary>
internal sealed class EditIrtCalcDlg : Window
{
    private const string ADD_ITEM = "<Add...>";
    private const string EDIT_CURRENT = "<Edit current...>";
    // As EditIrtCalcDlg.IRT_TOLERANCE
    private const double IRT_TOLERANCE = 0.01;

    private readonly SrmDocument _document;
    private readonly IReadOnlyCollection<RetentionScoreCalculatorSpec> _existingCalcs;
    private readonly string? _editingName;
    private readonly List<DbIrtPeptide> _standardPeptides = new();
    private readonly List<DbIrtPeptide> _libraryPeptides = new();
    private readonly TextBox _name = new() { MinWidth = 240 };
    private readonly TextBox _database = new() { MinWidth = 300 };
    private readonly ComboBox _standards = new() { MinWidth = 240 };
    private readonly EditableGrid _gridStandard = new(new[]
    {
        new EditableGridColumn("Target", "2*"),
        new EditableGridColumn("iRT Value"),
    }) { Name = "gridViewStandard", Height = 200, Width = 420 };
    private readonly EditableGrid _gridLibrary = new(new[]
    {
        new EditableGridColumn("Target", "2*"),
        new EditableGridColumn("iRT Value"),
    }) { Name = "gridViewLibrary", Height = 200, Width = 420 };
    private readonly TextBlock _numStandards = new();
    private readonly TextBlock _numPeptides = new();
    private readonly Button _calibrate = new() { Content = "Calibrate..." };
    private readonly Button _chooseStandards = new() { Content = "Choose Standards..." };
    private readonly ComboBox _regressionType = new() { MinWidth = 160 };
    private readonly CheckBox _redundant = new() { Content = "Store redundant iRT values" };
    private IrtDb? _originalDb;
    private IrtHistoryChanges _historyChanges = new(null);
    // The values the user typed for the other peptides, which are added to their histories when they are saved
    private readonly Dictionary<Target, double> _typedIrts = new();
    private DbIrtPeptide[]? _originalPeptides;
    private string _standardLast = IrtStandard.EMPTY.GetKey();
    private bool _loading;

    public EditIrtCalcDlg(SrmDocument document, RCalcIrt? calc, IEnumerable<RetentionScoreCalculatorSpec> existingCalcs)
    {
        _document = document;
        _existingCalcs = existingCalcs.ToList();
        Title = "Edit iRT Calculator";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _regressionType.ItemsSource = IrtRegressionType.ALL.ToList();
        _regressionType.SelectedItem = IrtRegressionType.DEFAULT;
        LoadStandards(IrtStandard.EMPTY.GetKey());
        _standards.SelectionChanged += (_, _) => StandardChosen();
        _gridStandard.CellsChanged += (_, _) => StandardCellsChanged();
        _gridLibrary.CellsChanged += (_, _) => LibraryCellsChanged();
        UpdateNumStandards();
        UpdateNumPeptides();

        var create = new Button { Content = "Create..." };
        create.Click += (_, _) => ChooseNewDatabase();
        var open = new Button { Content = "Open..." };
        open.Click += (_, _) => ChooseDatabase();
        _calibrate.Click += (_, _) => Calibrate();

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock { Text = "Name:" });
        _name.HorizontalAlignment = HorizontalAlignment.Left;
        fields.Children.Add(_name);
        fields.Children.Add(new TextBlock { Text = "iRT database:", Margin = new Thickness(0, 6, 0, 0) });
        var database = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        database.Children.Add(_database);
        database.Children.Add(create);
        database.Children.Add(open);
        fields.Children.Add(database);
        fields.Children.Add(new TextBlock { Text = "iRT standards:", Margin = new Thickness(0, 6, 0, 0) });
        var standards = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        standards.Children.Add(_standards);
        standards.Children.Add(_calibrate);
        _chooseStandards.Click += async (_, _) => await ChangeStandardPeptides();
        standards.Children.Add(_chooseStandards);
        _numStandards.VerticalAlignment = VerticalAlignment.Center;
        standards.Children.Add(_numStandards);
        fields.Children.Add(standards);
        fields.Children.Add(_gridStandard);
        fields.Children.Add(new TextBlock { Text = "Other iRT values:", Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(_gridLibrary);
        // Add, as btnAddResults_Click: its menu adds iRT values from the document's results or a spectral library
        var addResults = new MenuItem { Header = "Add Results..." };
        addResults.Click += (_, _) => AddResults();
        var addLibrary = new MenuItem { Header = "Add Spectral Library..." };
        addLibrary.Click += (_, _) => AddSpectralLibrary();
        var addDatabase = new MenuItem { Header = "Add iRT Database..." };
        addDatabase.Click += async (_, _) => await AddIrtDatabase();
        var add = new Button { Content = "Add...", Flyout = new MenuFlyout { Items = { addResults, addLibrary, addDatabase } } };
        var libraryRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        libraryRow.Children.Add(add);
        _numPeptides.VerticalAlignment = VerticalAlignment.Center;
        libraryRow.Children.Add(_numPeptides);
        fields.Children.Add(libraryRow);
        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Margin = new Thickness(0, 6, 0, 0) };
        var regressionType = new StackPanel { Spacing = 2 };
        regressionType.Children.Add(new TextBlock { Text = "Regression type:" });
        regressionType.Children.Add(_regressionType);
        options.Children.Add(regressionType);
        _redundant.VerticalAlignment = VerticalAlignment.Bottom;
        options.Children.Add(_redundant);
        fields.Children.Add(options);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(fields);
        Content = panel;

        if (calc != null)
        {
            _name.Text = _editingName = calc.Name;
            OpenDatabase(calc.DatabasePath);
        }
    }

    /// <summary>Asks for the database file, for Create and Open.</summary>
    public FileDialogs FileDialogs { get; set; } = new();

    private IrtRegressionType SelectedRegressionType => _regressionType.SelectedItem as IrtRegressionType ?? IrtRegressionType.DEFAULT;

    private bool IsRedundant => _redundant.IsChecked == true;

    private IEnumerable<DbIrtPeptide> AllPeptides => _standardPeptides.Concat(_libraryPeptides);

    // The iRT standards but Auto, as EditIrtCalcDlg leaves it out of the list it edits
    private static IList<IrtStandard> StandardList =>
        Settings.Default.IrtStandardList.Where(standard => !ReferenceEquals(standard, IrtStandard.AUTO)).ToList();

    /// <summary>The iRT standards, with <paramref name="selected"/> chosen, then the items that add or edit them.</summary>
    private void LoadStandards(string selected)
    {
        _loading = true;
        try
        {
            _standardLast = selected;
            _standards.ItemsSource = StandardList.Select(standard => standard.GetKey()).Concat(new[] { ADD_ITEM, EDIT_CURRENT }).ToList();
            _standards.SelectedItem = selected;
        }
        finally
        {
            _loading = false;
        }
    }

    private IrtStandard? SelectedStandard => StandardList.FirstOrDefault(standard => Equals(standard.GetKey(), _standardLast));

    private bool BuiltinStandardSelected
    {
        get
        {
            var selected = SelectedStandard;
            return selected != null && Settings.Default.IrtStandardList.GetDefaults().Any(standard => Equals(standard, selected));
        }
    }

    /// <summary>
    /// As comboStandards_SelectedIndexChanged: a standard chosen puts its peptides in the standards grid, and an
    /// editing item goes back to the standard chosen before it and opens its editor.
    /// </summary>
    private void StandardChosen()
    {
        if (_loading || _standards.SelectedItem is not string chosen)
            return;
        if (chosen == ADD_ITEM || chosen == EDIT_CURRENT)
        {
            LoadStandards(_standardLast);
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (chosen == ADD_ITEM)
                    AddStandard();
                else
                    EditCurrentStandard();
            });
            return;
        }
        if (Equals(chosen, _standardLast))
            return;
        _standardLast = chosen;
        var selected = SelectedStandard;
        if (selected != null && !selected.IsMatch(_standardPeptides, IRT_TOLERANCE))
            SetStandardPeptides(selected.Peptides);
    }

    /// <summary>
    /// Calibrate, as EditIrtCalcDlg.Calibrate: with no other peptides yet, a new standard calibrated from the results,
    /// and otherwise the current one recalibrated, with the other peptides.
    /// </summary>
    private void Calibrate()
    {
        if (_libraryPeptides.Count == 0)
            AddStandard();
        else
            EditCurrentStandard();
    }

    /// <summary>
    /// A new standard, added to the iRT standards and chosen: from a <see cref="CalibrateIrtDlg"/>, or the peptides
    /// already in the calculator, which a <see cref="UseCurrentCalculatorDlg"/> offers when they are no known standard.
    /// </summary>
    private async void AddStandard()
    {
        if (_standardPeptides.Count > 0 && SelectedStandard is { IsEmpty: true })
        {
            var choice = await new UseCurrentCalculatorDlg(StandardList).ShowDialog<NewIrtStandardChoice?>(this);
            if (choice == null)
                return;
            if (choice.CurrentPeptidesName is { } name)
            {
                AddStandard(new IrtStandard(name, null, null, _standardPeptides));
                return;
            }
        }
        if (await new CalibrateIrtDlg(_document, StandardList.ToList()).ShowDialog<IrtStandard?>(this) is { } standard)
            AddStandard(standard);
    }

    private void AddStandard(IrtStandard standard)
    {
        Settings.Default.IrtStandardList = (IrtStandardList)Settings.Default.IrtStandardList.ChangeItemsWith(items => items.Add(standard));
        LoadStandards(standard.GetKey());
        SetStandardPeptides(standard.Peptides);
    }

    /// <summary>
    /// As comboStandards_SelectedIndexChanged for Edit current: recalibrates the standard chosen and the other peptides
    /// with it. A built-in standard stays as it is, and a copy is recalibrated.
    /// </summary>
    private async void EditCurrentStandard()
    {
        if (SelectedStandard is not { } current)
            return;
        var standards = StandardList;
        bool isCopy = IrtStandard.ALL.Any(standard => Equals(standard.Name, current.Name));
        var edit = !isCopy ? current : new IrtStandard(
            Helpers.GetUniqueName(current.Name, standards.Select(standard => standard.Name).ToArray()), null, null, _standardPeptides);
        var edited = await new CalibrateIrtDlg(_document, standards.ToList(), edit, _libraryPeptides).ShowDialog<IrtStandard?>(this);
        if (edited == null)
            return;
        ShowPeptides(_gridLibrary, _libraryPeptides);
        if (isCopy)
        {
            AddStandard(edited);
            return;
        }
        Settings.Default.IrtStandardList = (IrtStandardList)Settings.Default.IrtStandardList.ChangeItemsWith(items =>
        {
            int index = items.IndexOf(current);
            if (index >= 0)
                items[index] = edited;
            else
                items.Add(edited);
        });
        LoadStandards(edited.GetKey());
        SetStandardPeptides(edited.Peptides);
    }

    /// <summary>
    /// As EditIrtCalcDlg.ChangeStandardPeptides: chooses which of the peptides are the standards. Peptides taken off the
    /// document's protein of standards can be removed from the document too.
    /// </summary>
    private async Task ChangeStandardPeptides()
    {
        var mainWindow = MainWindow;
        var dlg = new ChangeIrtPeptidesDlg(mainWindow?.Document ?? _document, AllPeptides.ToArray());
        if (!await dlg.ShowDialog<bool>(this))
            return;
        SetStandardPeptides(dlg.Peptides.OrderBy(peptide => peptide.Irt).ToList());
        if (dlg.ReplacementProtein is { } protein && mainWindow != null)
        {
            mainWindow.DocumentWindow.ModifyDocument("Removed peptides on iRT standard protein",
                document => (SrmDocument)document.ReplaceChild(IdentityPath.ROOT, protein),
                docPair => AuditLogEntry.DiffDocNodes(MessageType.modified, docPair, AuditLogEntry.GetNodeName(docPair.OldDoc, protein)));
        }
    }

    // The main window which this window, or one that owns it, belongs to
    private MainWindow? MainWindow
    {
        get
        {
            var owner = Owner;
            while (owner is Window window and not SkylineAvalonia.MainWindow)
                owner = window.Owner;
            return owner as MainWindow;
        }
    }

    private void SetStandardPeptides(IEnumerable<DbIrtPeptide> peptides)
    {
        _standardPeptides.Clear();
        _standardPeptides.AddRange(peptides.Select(peptide => new DbIrtPeptide(peptide) { Standard = true }));
        ShowPeptides(_gridStandard, _standardPeptides);
        HandleStandardsChanged();
    }

    private void ShowPeptides(EditableGrid grid, IEnumerable<DbIrtPeptide> peptides)
    {
        bool loading = _loading;
        _loading = true;
        try
        {
            grid.SetRows(peptides.Select(peptide => (IReadOnlyList<string>)new[] { peptide.ModifiedTarget.ToString(), FormatIrt(peptide.Irt) }));
        }
        finally
        {
            _loading = loading;
        }
        UpdateNumStandards();
        UpdateNumPeptides();
    }

    // As the iRT Value columns' N2 format
    private static string FormatIrt(double irt) => irt.ToString(@"N2", CultureInfo.CurrentCulture);

    private void StandardCellsChanged()
    {
        if (_loading)
            return;
        ReadPeptides(_gridStandard, _standardPeptides, true);
        HandleStandardsChanged();
    }

    private void LibraryCellsChanged()
    {
        if (_loading)
            return;
        ReadPeptides(_gridLibrary, _libraryPeptides, false, peptide => _typedIrts[peptide.ModifiedTarget] = peptide.Irt);
        UpdateNumPeptides();
    }

    /// <summary>
    /// The peptides of a grid after the user typed or pasted into it: a row that still shows a peptide's target
    /// and value keeps the peptide, with the value it has beyond what the grid shows, and any other row is a
    /// peptide with the target and value typed.
    /// </summary>
    private static void ReadPeptides(EditableGrid grid, List<DbIrtPeptide> peptides, bool standard, Action<DbIrtPeptide>? peptideTyped = null)
    {
        var rows = grid.Rows;
        var read = new List<DbIrtPeptide>();
        var peptidesByTarget = peptides.ToLookup(peptide => peptide.ModifiedTarget.ToString());
        for (int i = 0; i < rows.Count; i++)
        {
            string targetText = rows[i][0].Trim();
            string irtText = rows[i][1].Trim();
            if (targetText.Length == 0 && irtText.Length == 0)
                continue;
            var shown = peptidesByTarget[targetText].FirstOrDefault(peptide => Equals(FormatIrt(peptide.Irt), irtText));
            if (shown != null)
            {
                read.Add(shown);
                continue;
            }
            double irt = double.TryParse(irtText, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) ? value : double.NaN;
            var peptide = new DbIrtPeptide(new Target(targetText), irt, standard, TimeSource.peak);
            read.Add(peptide);
            peptideTyped?.Invoke(peptide);
        }
        peptides.Clear();
        peptides.AddRange(read);
    }

    /// <summary>
    /// As EditIrtCalcDlg.HandleStandardsChanged: a standard of the user's own changes with its peptides, a built-in
    /// one is no longer chosen once the peptides differ from it, and a peptide in both grids leaves the other one.
    /// </summary>
    private void HandleStandardsChanged()
    {
        var selected = SelectedStandard;
        if (selected != null)
        {
            if (BuiltinStandardSelected)
            {
                var match = StandardList.FirstOrDefault(standard => standard.IsMatch(_standardPeptides, IRT_TOLERANCE))
                            ?? StandardList.FirstOrDefault(standard => standard.IsEmpty);
                if (match != null && !Equals(match.GetKey(), _standardLast))
                    LoadStandards(match.GetKey());
            }
            else
            {
                var standardNew = selected.ChangePeptides(_standardPeptides);
                Settings.Default.IrtStandardList = (IrtStandardList)Settings.Default.IrtStandardList.ChangeItemsWith(items =>
                    items[items.IndexOf(selected)] = standardNew);
            }
        }
        int libraryCount = _libraryPeptides.Count;
        _libraryPeptides.RemoveAll(library => _standardPeptides.Any(standard =>
            Equals(standard.ModifiedTarget, library.ModifiedTarget) && IrtStandard.Match(standard, library, IRT_TOLERANCE)));
        if (_libraryPeptides.Count != libraryCount)
            ShowPeptides(_gridLibrary, _libraryPeptides);
        UpdateNumStandards();
    }

    private void UpdateNumStandards()
    {
        int count = _standardPeptides.Count;
        _numStandards.Text = string.Format(CultureInfo.CurrentCulture, count == 1 ? "{0} Standard peptide ({1} required)" : "{0} Standard peptides ({1} required)",
            count, RCalcIrt.MinStandardCount(count));
    }

    private void UpdateNumPeptides()
    {
        _calibrate.Content = _libraryPeptides.Count != 0 ? "Recalibrate..." : "Calibrate...";
        _chooseStandards.IsVisible = _libraryPeptides.Count != 0;
        _numPeptides.Text = string.Format(CultureInfo.CurrentCulture, _libraryPeptides.Count == 1 ? "{0} Peptide" : "{0} Peptides", _libraryPeptides.Count);
    }

    /// <summary>
    /// Add Results, as LibraryGridViewDriver.AddResults: the iRT values of the document's peptides, from their
    /// measured times in each run regressed against the standards, added to the other peptides.
    /// </summary>
    private void AddResults()
    {
        if (_standardPeptides.Count < CalibrateIrtDlg.MIN_STANDARD_PEPTIDES && AllPeptides.Any())
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "Please enter at least {0} standard peptides.", CalibrateIrtDlg.MIN_STANDARD_PEPTIDES));
            return;
        }
        if (!_document.Settings.HasResults)
        {
            ShowError("The active document must contain results in order to add iRT values.");
            return;
        }
        ProcessedIrtAverages irtAverages;
        try
        {
            var providers = DocumentRetentionTimeProvider.GetProviders(_document).ToArray();
            irtAverages = ProcessRetentionTimes(providers, _standardPeptides.ToArray());
        }
        catch (Exception x)
        {
            ShowError(TextUtil.LineSeparate("An error occurred attempting to add results from current document.", x.Message));
            return;
        }
        AddToLibrary(irtAverages);
    }

    /// <summary>
    /// Add Spectral Library, as LibraryGridViewDriver.AddSpectralLibrary: the retention times of a library chosen
    /// in an <see cref="AddIrtSpectralLibrary"/>, regressed against the standards, added to the other peptides.
    /// With no standards, the library's median times are added as they are.
    /// </summary>
    private void AddSpectralLibrary()
    {
        new AddIrtSpectralLibrary(Settings.Default.SpectralLibraryList) { FileDialogs = FileDialogs }.ShowDialog<LibrarySpec?>(this).ContinueWith(task =>
        {
            if (task.Result is { } librarySpec)
                AddSpectralLibrary(librarySpec);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void AddSpectralLibrary(LibrarySpec librarySpec)
    {
        Library? library = null;
        ProcessedIrtAverages? irtAverages = null;
        try
        {
            var monitor = new SilentProgressMonitor();
            library = librarySpec.LoadLibrary(new DefaultFileLoadMonitor(monitor));
            if (library == null)
            {
                ShowError(string.Format(CultureInfo.CurrentCulture, "An error occurred attempting to load the library file {0}.", librarySpec.FilePath));
                return;
            }
            IRetentionTimeProvider[] providers = Array.Empty<IRetentionTimeProvider>();
            if (_standardPeptides.Count == 0)
            {
                // When adding library retention times to an empty iRT database, just use the median raw retention times
                // from the library without doing any alignment
                var medianRetentionTimes = library.GetMedianRetentionTimes();
                if (medianRetentionTimes != null)
                    providers = new IRetentionTimeProvider[] { LibraryRetentionTimes.FromRetentionTimes(string.Empty, TimeSource.scan, medianRetentionTimes) };
            }
            else
            {
                providers = library.RetentionTimeProvidersIrt.ToArray();
            }
            if (providers.Length == 0)
            {
                if ((library.FileCount ?? 0) == 0)
                {
                    ShowError(string.Format(CultureInfo.CurrentCulture, "The library {0} does not contain retention time information.", librarySpec.FilePath));
                    return;
                }
                providers = library.RetentionTimeProviders.ToArray();
            }
            irtAverages = ProcessRetentionTimes(providers, _standardPeptides.ToArray());
        }
        catch (Exception x)
        {
            ShowError(TextUtil.LineSeparate(string.Format(CultureInfo.CurrentCulture,
                "An error occurred attempting to load the library file {0}.", librarySpec.FilePath), x.Message));
            return;
        }
        finally
        {
            if (library != null)
            {
                foreach (var pooledStream in library.ReadStreams)
                    pooledStream.CloseStream();
            }
        }
        AddToLibrary(irtAverages);
    }

    /// <summary>
    /// Add iRT Database, as LibraryGridViewDriver.AddIrtDatabase: the iRT values of a database chosen in an
    /// <see cref="AddIrtCalculatorDlg"/>, regressed against the standards, added to the other peptides.
    /// </summary>
    private async Task AddIrtDatabase()
    {
        var calculators = Settings.Default.RTScoreCalculatorList.OfType<RCalcIrt>();
        if (await new AddIrtCalculatorDlg(calculators) { FileDialogs = FileDialogs }.ShowDialog<RCalcIrt?>(this) is not { } calculator)
            return;
        ProcessedIrtAverages irtAverages;
        try
        {
            IProgressStatus status = new ProgressStatus();
            var irtDb = IrtDb.GetIrtDb(calculator.DatabasePath, new SilentProgressMonitor(), ref status);
            if (irtDb == null)
                throw status.ErrorException;
            irtAverages = ProcessRetentionTimes(new IRetentionTimeProvider[] { new IrtDbRetentionTimeProvider(calculator.Name, irtDb) },
                _standardPeptides.ToArray());
        }
        catch (Exception x)
        {
            ShowError(TextUtil.LineSeparate(string.Format(CultureInfo.CurrentCulture,
                "An error occurred attempting to load the iRT database file {0}.", calculator.DatabasePath), x.Message));
            return;
        }
        AddToLibrary(irtAverages);
    }

    private ProcessedIrtAverages ProcessRetentionTimes(IRetentionTimeProvider[] providers, DbIrtPeptide[] standards) =>
        RCalcIrt.ProcessRetentionTimes(new SilentProgressMonitor(), providers, standards, _libraryPeptides.ToArray(), SelectedRegressionType);

    /// <summary>
    /// As LibraryGridViewDriver.AddToLibrary: asks in an <see cref="AddIrtPeptidesDlg"/> what to do with the
    /// peptides already there, offers to recalibrate the standards to the peptides added, and adds them.
    /// </summary>
    private void AddToLibrary(ProcessedIrtAverages irtAverages)
    {
        if (IsRedundant)
        {
            AskRecalibrate(irtAverages, AddIrtPeptidesAction.replace);
            return;
        }
        var changes = new IrtLibraryChanges(_libraryPeptides, irtAverages.DbIrtPeptides);
        new AddIrtPeptidesDlg(irtAverages, changes.Changed, changes.Overwrite, changes.Keep).ShowDialog<AddIrtPeptidesAction?>(this).ContinueWith(task =>
        {
            if (task.Result is { } action)
                AskRecalibrate(irtAverages, action);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void AskRecalibrate(ProcessedIrtAverages irtAverages, AddIrtPeptidesAction action)
    {
        if (!irtAverages.CanRecalibrateStandards(_standardPeptides))
        {
            AddPeptides(irtAverages, action, null);
            return;
        }
        string message = TextUtil.LineSeparate(
            pwiz.Skyline.Properties.Resources.LibraryGridViewDriver_AddToLibrary_Do_you_want_to_recalibrate_the_iRT_standard_values_relative_to_the_peptides_being_added_,
            pwiz.Skyline.Properties.Resources.LibraryGridViewDriver_AddToLibrary_This_can_improve_retention_time_alignment_under_stable_chromatographic_conditions_);
        Alerts.MultiButtonMsgDlg.ShowYesNoCancel(this, message).ContinueWith(task =>
        {
            switch (task.Result)
            {
                case MessageResult.Yes:
                    List<DbIrtPeptide> newStandards;
                    ProcessedIrtAverages recalibrated;
                    try
                    {
                        newStandards = irtAverages.RecalibrateStandards(_standardPeptides.ToArray());
                        recalibrated = ProcessRetentionTimes(irtAverages.ProviderData.Select(data => data.RetentionTimeProvider).ToArray(),
                            newStandards.ToArray());
                    }
                    catch (Exception x)
                    {
                        ShowError(TextUtil.LineSeparate("An error occurred while recalibrating.", x.Message));
                        return;
                    }
                    AddPeptides(recalibrated, action, newStandards);
                    break;
                case MessageResult.No:
                    AddPeptides(irtAverages, action, null);
                    break;
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void AddPeptides(ProcessedIrtAverages irtAverages, AddIrtPeptidesAction action, List<DbIrtPeptide>? newStandards)
    {
        var peptidesNew = irtAverages.DbIrtPeptides.ToList();
        if (newStandards != null)
        {
            _standardPeptides.Clear();
            _standardPeptides.AddRange(newStandards);
            ShowPeptides(_gridStandard, _standardPeptides);
        }
        var changes = new IrtLibraryChanges(_libraryPeptides, peptidesNew);
        var libraryIndices = changes.ExistingIndices;
        var setOverwrite = new HashSet<Target>(changes.Overwrite);
        var setKeep = new HashSet<Target>(changes.Keep);
        foreach (var peptide in peptidesNew)
        {
            var target = peptide.ModifiedTarget;
            if (!libraryIndices.TryGetValue(target, out int index))
            {
                _libraryPeptides.Add(peptide);
                continue;
            }
            if (setKeep.Contains(target))
                continue;
            var existing = _libraryPeptides[index];
            if (IsRedundant || action == AddIrtPeptidesAction.replace || setOverwrite.Contains(target))
            {
                existing.Irt = IsRedundant ? _historyChanges.AddIrt(target, peptide.Irt) : peptide.Irt;
                _typedIrts.Remove(target);
                existing.TimeSource = peptide.TimeSource;
            }
            else if (action == AddIrtPeptidesAction.average && !Equals(peptide, existing))
            {
                existing.Irt = (peptide.Irt + existing.Irt) / 2;
            }
        }
        ShowPeptides(_gridLibrary, _libraryPeptides);
        if (newStandards != null)
            HandleStandardsChanged();
    }

    private bool DatabaseChanged
    {
        get
        {
            if (!ReferenceEquals(_originalDb?.RegressionType ?? IrtRegressionType.DEFAULT, SelectedRegressionType))
                return true;
            if ((_originalDb?.Redundant ?? false) != IsRedundant)
                return true;
            if ((_originalDb?.StandardPeptideCount ?? 0) != _standardPeptides.Count ||
                (_originalDb?.LibraryPeptideCount ?? 0) != _libraryPeptides.Count)
                return true;
            var originalPeptides = (_originalPeptides ?? Array.Empty<DbIrtPeptide>()).Where(peptide => peptide.Id.HasValue).ToDictionary(peptide => peptide.Id!.Value);
            return AllPeptides.Any(peptide => !peptide.Id.HasValue ||
                                              !originalPeptides.TryGetValue(peptide.Id.Value, out var original) || !Equals(peptide, original));
        }
    }

    private void ChangeDb(string path, IrtDb db, DbIrtPeptide[] peptides)
    {
        _database.Text = path;
        _originalDb = db;
        _historyChanges = new IrtHistoryChanges(db);
        _typedIrts.Clear();
        _originalPeptides = peptides;
    }

    /// <summary>Create, as btnCreateDb_Click: a new database file, chosen in a save file dialog.</summary>
    private void ChooseNewDatabase()
    {
        FileDialogs.ShowSaveFileDialog(this, new FileDialogOptions
        {
            Title = "Create iRT Database",
            DefaultExt = IrtDb.EXT,
            Filter = TextUtil.FileDialogFiltersAll(IrtDb.FILTER_IRTDB),
        }).ContinueWith(task =>
        {
            if (task.IsCompletedSuccessfully && task.Result is { } path)
                CreateDatabase(path);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>As EditIrtCalcDlg.CreateDatabase: the file replaced with an empty database.</summary>
    private void CreateDatabase(string path)
    {
        try
        {
            FileEx.SafeDelete(path);
            ChangeDb(path, IrtDb.CreateIrtDb(path), Array.Empty<DbIrtPeptide>());
        }
        catch (Exception x)
        {
            ShowError(TextUtil.LineSeparate(string.Format(CultureInfo.CurrentCulture, "The file {0} could not be created.", path), x.Message));
        }
    }

    /// <summary>Open, as btnBrowseDb_Click: an existing database file, chosen in an open file dialog.</summary>
    private void ChooseDatabase()
    {
        FileDialogs.ShowOpenFileDialog(this, new FileDialogOptions
        {
            Title = "Open iRT Database",
            DefaultExt = IrtDb.EXT,
            Filter = TextUtil.FileDialogFiltersAll(IrtDb.FILTER_IRTDB),
        }).ContinueWith(task =>
        {
            if (task.IsCompletedSuccessfully && task.Result is { } path)
                OpenDatabase(path);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>As EditIrtCalcDlg.OpenDatabase: the database's peptides in the grids.</summary>
    private void OpenDatabase(string path)
    {
        if (!File.Exists(path))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture,
                "The file {0} does not exist. Click the Create button to create a new database or the Open button to find the missing file.", path));
            return;
        }
        IrtDb db;
        IList<DbIrtPeptide> dbPeptides;
        try
        {
            db = IrtDb.GetIrtDb(path, out dbPeptides);
        }
        catch (Exception x)
        {
            ShowError(x.Message);
            return;
        }
        _standardPeptides.Clear();
        _standardPeptides.AddRange(dbPeptides.Where(peptide => peptide.Standard).Select(peptide => new DbIrtPeptide(peptide)));
        _libraryPeptides.Clear();
        _libraryPeptides.AddRange(dbPeptides.Where(peptide => !peptide.Standard).Select(peptide => new DbIrtPeptide(peptide)));
        _regressionType.SelectedItem = db.RegressionType ?? IrtRegressionType.DEFAULT;
        _redundant.IsChecked = db.Redundant;
        ChangeDb(path, db, dbPeptides.Select(peptide => new DbIrtPeptide(peptide)).ToArray());
        var duplicates = IrtDb.CheckForDuplicates(_standardPeptides, _libraryPeptides);
        _libraryPeptides.RemoveAll(peptide => duplicates.Contains(peptide.ModifiedTarget));
        ShowPeptides(_gridStandard, _standardPeptides);
        ShowPeptides(_gridLibrary, _libraryPeptides);
        var match = StandardList.FirstOrDefault(standard => standard.IsMatch(_standardPeptides, IRT_TOLERANCE));
        if (match != null)
            LoadStandards(match.GetKey());
    }

    /// <summary>As EditIrtCalcDlg.OkDialog.</summary>
    private void OkDialog()
    {
        string name = (_name.Text ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            ShowError("Please enter a name for the iRT calculator.", _name);
            return;
        }
        if (_existingCalcs.Any(calc => Equals(calc.Name, name) && !Equals(calc.Name, _editingName)))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "A calculator with the name {0} already exists.", name), _name);
            return;
        }
        string pathText = _database.Text ?? string.Empty;
        if (pathText.Length == 0)
        {
            ShowError(TextUtil.LineSeparate("Please choose a database file for the iRT calculator.",
                "Click the Create button to create a new database or the Open button to open an existing database file."), _database);
            return;
        }
        string path = Path.GetFullPath(pathText);
        if (!Equals(path, pathText))
        {
            ShowError(TextUtil.LineSeparate("Please use a full path to a database file for the iRT calculator.",
                "Click the Create button to create a new database or the Open button to open an existing database file."), _database);
            return;
        }
        if (!string.Equals(Path.GetExtension(path), IrtDb.EXT))
            path += IrtDb.EXT;
        if (!ValidatePeptideList(_standardPeptides, "standard") || !ValidatePeptideList(_libraryPeptides, "library"))
            return;
        if (_standardPeptides.Count > 0)
        {
            if (_standardPeptides.Count < CalibrateIrtDlg.MIN_STANDARD_PEPTIDES)
            {
                ShowError(string.Format(CultureInfo.CurrentCulture, "Please enter at least {0} standard peptides.", CalibrateIrtDlg.MIN_STANDARD_PEPTIDES));
                return;
            }
            if (_standardPeptides.Count < CalibrateIrtDlg.MIN_SUGGESTED_STANDARD_PEPTIDES)
            {
                string message = string.Format(CultureInfo.CurrentCulture,
                    "Using fewer than {0} standard peptides is not recommended. Are you sure you want to continue with only {1}?",
                    CalibrateIrtDlg.MIN_SUGGESTED_STANDARD_PEPTIDES, _standardPeptides.Count);
                MessageDialog.ShowAsync(this, message, MainWindow.AppName, MessageButtons.YesNo).ContinueWith(task =>
                {
                    if (task.Result == MessageResult.Yes)
                        SaveAndClose(name, path);
                }, TaskScheduler.FromCurrentSynchronizationContext());
                return;
            }
        }
        SaveAndClose(name, path);
    }

    private void SaveAndClose(string name, string path)
    {
        try
        {
            var docXml = _originalDb?.DocumentXml;
            if (IsRedundant)
            {
                foreach (var peptide in _libraryPeptides)
                {
                    if (_typedIrts.TryGetValue(peptide.ModifiedTarget, out double typedIrt))
                        peptide.Irt = _historyChanges.AddIrt(peptide.ModifiedTarget, typedIrt);
                }
            }
            if (DatabaseChanged)
            {
                using var fileSaver = new FileSaver(path);
                IrtDb db;
                if (!File.Exists(path))
                {
                    db = IrtDb.CreateIrtDb(fileSaver.SafeName);
                }
                else
                {
                    fileSaver.CopyFile(path);
                    db = IrtDb.GetIrtDb(fileSaver.SafeName).RemoveDuplicateLibraryPeptides();
                }
                db = db.SetRedundant(IsRedundant);
                db = db.UpdatePeptides(AllPeptides.ToArray());
                if (IsRedundant)
                    db = db.AddHistories(_historyChanges.GetHistoriesToAdd(_libraryPeptides, db, IRT_TOLERANCE));
                // Add docxml to the database if it had none, or if there are new standard peptides
                bool putDocXml = string.IsNullOrEmpty(docXml);
                if (!putDocXml)
                {
                    var originalTargets = new HashSet<Target>((_originalPeptides ?? Array.Empty<DbIrtPeptide>()).Select(peptide => peptide.ModifiedTarget));
                    putDocXml = _standardPeptides.Any(peptide => !originalTargets.Contains(peptide.ModifiedTarget));
                }
                if (putDocXml)
                {
                    db = db.SetDocumentXml(_document, docXml);
                    docXml = db.DocumentXml;
                }
                db.SetRegressionType(SelectedRegressionType);
                fileSaver.Commit();
            }
            var selected = SelectedStandard;
            if (selected != null && !BuiltinStandardSelected)
            {
                if (string.IsNullOrEmpty(docXml))
                    docXml = IrtDb.GenerateDocumentXml(_standardPeptides.Select(peptide => peptide.ModifiedTarget), _document, null);
                if (!string.IsNullOrEmpty(docXml) && !Equals(docXml, selected.DocXml))
                {
                    Settings.Default.IrtStandardList = (IrtStandardList)Settings.Default.IrtStandardList.ChangeItemsWith(items =>
                        items[items.IndexOf(selected)] = selected.ChangeDocXml(docXml));
                }
            }
            Close(new RCalcIrt(name, path).ChangeDatabase(IrtDb.GetIrtDb(path)));
        }
        catch (Exception x)
        {
            ShowError(x.Message, _database);
        }
    }

    /// <summary>As EditIrtCalcDlg.ValidatePeptideList: each peptide valid, and in its table once.</summary>
    private bool ValidatePeptideList(IEnumerable<DbIrtPeptide> peptides, string tableName)
    {
        var targets = new HashSet<Target>();
        foreach (var peptide in peptides)
        {
            var target = peptide.ModifiedTarget;
            if (target.IsProteomic && !FastaSequence.IsValidPeptideSequence(target.Sequence))
            {
                ShowError(string.Format(CultureInfo.CurrentCulture, "The value {0} is not a valid modified peptide sequence.", target));
                return false;
            }
            if (double.IsNaN(peptide.Irt))
            {
                ShowError(string.Format(CultureInfo.CurrentCulture, "The iRT value of {0} in the {1} table is not a decimal value.", target, tableName));
                return false;
            }
            if (!targets.Add(target))
            {
                ShowError(string.Format(CultureInfo.CurrentCulture, "The peptide {0} appears in the {1} table more than once.", target, tableName));
                return false;
            }
        }
        return true;
    }

    private void ShowError(string message, Control? control = null)
    {
        control?.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }
}
