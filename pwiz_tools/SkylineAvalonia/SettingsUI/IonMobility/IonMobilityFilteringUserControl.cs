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

using pwiz.SkylineAvalonia.Tools;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.IonMobility;
using pwiz.Skyline.Properties;
using WindowWidthType = pwiz.Skyline.Model.DocSettings.IonMobilityWindowWidthCalculator.IonMobilityWindowWidthType;

namespace pwiz.SkylineAvalonia.SettingsUI.IonMobility;

/// <summary>
/// The Ion Mobility tab of the transition settings, as Skyline's IonMobilityFilteringUserControl: whether spectral
/// libraries give ion mobilities, the ion mobility library, which the list's last items add or edit, and how wide a
/// window around an ion mobility chromatograms are extracted from.
/// </summary>
internal sealed class IonMobilityFilteringUserControl : UserControl
{
    // The items after the libraries in their drop-down, as SettingsListComboDriver adds them
    private const string ADD_ITEM = "<Add...>";
    private const string EDIT_CURRENT = "<Edit current...>";
    private const string EDIT_LIST = "<Edit list...>";
    // What Skyline suggests when filtering is on and the document has no resolving power
    private const double DEFAULT_RESOLVING_POWER = 30;

    private readonly SrmDocument _document;
    private readonly string? _documentFilePath;
    private readonly SrmDocument.DOCUMENT_TYPE _modeUI;
    private readonly CheckBox _useSpectralLibrary = new() { Content = "Use spectral library ion mobility values when present" };
    private readonly ComboBox _library = new() { MinWidth = 220 };
    // In the order of IonMobilityWindowWidthType
    private readonly ComboBox _windowType = new() { MinWidth = 160, ItemsSource = new[] { "Resolving power", "Linear", "Fixed", "None" } };
    private readonly TextBox _resolvingPower = new() { Width = 90 };
    private readonly TextBox _widthAtZero = new() { Width = 90 };
    private readonly TextBox _widthAtMax = new() { Width = 90 };
    private readonly TextBox _fixedWidth = new() { Width = 90 };
    private readonly Control _resolvingPowerField;
    private readonly Control _linearFields;
    private readonly Control _fixedWidthField;
    private string _libraryLast;
    private bool _loading;

    public IonMobilityFilteringUserControl(SrmDocument document, string? documentFilePath, SrmDocument.DOCUMENT_TYPE modeUI)
    {
        _document = document;
        _documentFilePath = documentFilePath;
        _modeUI = modeUI;
        var filtering = document.Settings.TransitionSettings.IonMobilityFiltering;
        _useSpectralLibrary.IsChecked = filtering.UseSpectralLibraryIonMobilityValues;
        var calculator = filtering.FilterWindowWidthCalculator;
        _windowType.SelectedIndex = (int)(calculator?.WindowWidthMode ?? WindowWidthType.none);
        double resolvingPower = calculator?.ResolvingPower ?? 0;
        if (resolvingPower == 0 && (filtering.UseSpectralLibraryIonMobilityValues || filtering.IonMobilityLibrary is { IsNone: false }))
            resolvingPower = DEFAULT_RESOLVING_POWER;
        _resolvingPower.Text = Format(resolvingPower);
        _widthAtZero.Text = Format(calculator?.PeakWidthAtIonMobilityValueZero ?? 0);
        _widthAtMax.Text = Format(calculator?.PeakWidthAtIonMobilityValueMax ?? 0);
        _fixedWidth.Text = Format(calculator?.FixedWindowWidth ?? 0);
        _libraryLast = Settings.Default.IonMobilityLibraryList.GetDisplayName(filtering.IonMobilityLibrary ?? IonMobilityLibrary.NONE);
        LoadLibraries(_libraryLast);
        _library.SelectionChanged += (_, _) => LibraryChosen();
        _windowType.SelectionChanged += (_, _) => UpdateWindowType();

        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        panel.Children.Add(_useSpectralLibrary);
        panel.Children.Add(Field("Ion mobility library:", _library));
        panel.Children.Add(Field("Window type:", _windowType));
        panel.Children.Add(_resolvingPowerField = Field("Resolving power:", _resolvingPower));
        var linear = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        linear.Children.Add(Field("Width at im0:", _widthAtZero));
        linear.Children.Add(Field("Width at imMax:", _widthAtMax));
        panel.Children.Add(_linearFields = linear);
        panel.Children.Add(_fixedWidthField = Field("Fixed width:", _fixedWidth));
        Content = panel;
        UpdateWindowType();
    }

    /// <summary>Asks for the file of a library added or edited.</summary>
    public FileDialogs FileDialogs { get; set; } = new();

    private static string Format(double value) => value.ToString(CultureInfo.CurrentCulture);

    private static Control Field(string label, Control control)
    {
        var field = new StackPanel { Spacing = 2, Margin = new Thickness(0, 6, 0, 0) };
        field.Children.Add(new TextBlock { Text = label });
        control.HorizontalAlignment = HorizontalAlignment.Left;
        field.Children.Add(control);
        return field;
    }

    private WindowWidthType SelectedWindowType => (WindowWidthType)_windowType.SelectedIndex;

    private void UpdateWindowType()
    {
        _resolvingPowerField.IsVisible = SelectedWindowType == WindowWidthType.resolving_power;
        _linearFields.IsVisible = SelectedWindowType == WindowWidthType.linear_range;
        _fixedWidthField.IsVisible = SelectedWindowType == WindowWidthType.fixed_width;
    }

    /// <summary>
    /// The settings as chosen, or null with what is wrong with them and the field which has it, as
    /// IonMobilityFilteringUserControl.ValidateIonMobilitySettings.
    /// </summary>
    public TransitionIonMobilityFiltering? GetIonMobilityFiltering(out string? message, out Control? control)
    {
        var calculator = GetWindowWidthCalculator(out message, out control);
        return calculator == null ? null : new TransitionIonMobilityFiltering(SelectedLibrary, _useSpectralLibrary.IsChecked == true, calculator);
    }

    private IonMobilityWindowWidthCalculator? GetWindowWidthCalculator(out string? message, out Control? control)
    {
        double resolvingPower = 0, widthAtZero = 0, widthAtMax = 0, fixedWidth = 0;
        message = null;
        control = null;
        bool valid = SelectedWindowType switch
        {
            WindowWidthType.resolving_power => Read(_resolvingPower, "Resolving power", "Resolving power must be greater than 0.", out resolvingPower, ref message, ref control),
            WindowWidthType.linear_range => Read(_widthAtZero, "Width at im0", "Peak width must be non-negative.", out widthAtZero, ref message, ref control) &&
                                            Read(_widthAtMax, "Width at imMax", "Peak width must be non-negative.", out widthAtMax, ref message, ref control),
            WindowWidthType.fixed_width => Read(_fixedWidth, "Fixed width", "Fixed window size must be greater than 0.", out fixedWidth, ref message, ref control),
            _ => true,
        };
        return valid ? new IonMobilityWindowWidthCalculator(SelectedWindowType, resolvingPower, widthAtZero, widthAtMax, fixedWidth) : null;
    }

    private static bool Read(TextBox textBox, string label, string negativeMessage, out double value, ref string? message, ref Control? control)
    {
        if (!double.TryParse(textBox.Text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out value))
            message = string.Format(CultureInfo.CurrentCulture, "{0} must contain a decimal value.", label);
        else if (value < 0)
            message = negativeMessage;
        else
            return true;
        control = textBox;
        return false;
    }

    // A library the document has which the saved list lacks can be chosen too
    private IEnumerable<IonMobilityLibrary> Libraries
    {
        get
        {
            var list = Settings.Default.IonMobilityLibraryList.ToList();
            var library = _document.Settings.TransitionSettings.IonMobilityFiltering.IonMobilityLibrary;
            return library == null || list.Any(item => Equals(item.Name, library.Name)) ? list : list.Append(library);
        }
    }

    private IonMobilityLibrary SelectedLibrary => Libraries.FirstOrDefault(library =>
        Equals(Settings.Default.IonMobilityLibraryList.GetDisplayName(library), _libraryLast)) ?? IonMobilityLibrary.NONE;

    private void LoadLibraries(string selected)
    {
        var list = Settings.Default.IonMobilityLibraryList;
        var names = Libraries.Select(list.GetDisplayName).ToList();
        if (!names.Contains(selected))
            selected = list.GetDisplayName(IonMobilityLibrary.NONE);
        _loading = true;
        _libraryLast = selected;
        _library.ItemsSource = names.Concat(new[] { ADD_ITEM, EDIT_CURRENT, EDIT_LIST }).ToList();
        _library.SelectedItem = selected;
        _loading = false;
    }

    /// <summary>As SettingsListComboDriver.SelectedIndexChangedEvent: an editing item goes back to the library chosen before it.</summary>
    private void LibraryChosen()
    {
        if (_loading || _library.SelectedItem is not string chosen)
            return;
        if (chosen != ADD_ITEM && chosen != EDIT_CURRENT && chosen != EDIT_LIST)
        {
            _libraryLast = chosen;
            return;
        }
        _loading = true;
        _library.SelectedItem = _libraryLast;
        _loading = false;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (chosen == EDIT_LIST)
                EditLibraryList();
            else if (chosen == ADD_ITEM)
                EditLibrary(null);
            else if (!SelectedLibrary.IsNone)
                EditLibrary(SelectedLibrary);
        });
    }

    private Window Owner => (Window)TopLevel.GetTopLevel(this)!;

    // Measuring ion mobilities from results uses the window chosen here, or the document's when it cannot be read
    private EditIonMobilityLibraryDlg CreateEditor(IonMobilityLibrary? library, IEnumerable<IonMobilityLibrary> existing) =>
        new(_document, _documentFilePath, _modeUI, library, existing,
            GetWindowWidthCalculator(out _, out _) ?? _document.Settings.TransitionSettings.IonMobilityFiltering.FilterWindowWidthCalculator) { FileDialogs = FileDialogs };

    private async void EditLibrary(IonMobilityLibrary? library)
    {
        var list = Settings.Default.IonMobilityLibraryList;
        var edited = await CreateEditor(library, list).ShowDialog<IonMobilityLibrary?>(Owner);
        if (edited == null)
            return;
        Settings.Default.IonMobilityLibraryList = (IonMobilityLibraryList)list.ChangeItemsWith(items =>
        {
            // A library whose name the user chose to overwrite is replaced as well
            int i = library != null ? items.IndexOf(library) : -1;
            if (i < 0)
                i = items.ToList().FindIndex(item => Equals(item.Name, edited.Name));
            if (i >= 0)
                items[i] = edited;
            else
                items.Add(edited);
        });
        LoadLibraries(edited.Name);
    }

    private async void EditLibraryList()
    {
        var list = Settings.Default.IonMobilityLibraryList;
        var dlg = new EditListDlg<SettingsListBase<IonMobilityLibrary>, IonMobilityLibrary>(list)
        {
            ItemEditor = (owner, library, existing) => CreateEditor(library, existing).ShowDialog<IonMobilityLibrary?>(owner),
            CopyItemFunc = list.CopyItem,
        };
        var edited = await dlg.ShowDialog<IReadOnlyList<IonMobilityLibrary>?>(Owner);
        if (edited == null)
            return;
        // The list leaves out None, which stays first
        Settings.Default.IonMobilityLibraryList = (IonMobilityLibraryList)list.ChangeItemsWith(items =>
        {
            var excluded = items.Take(list.ExcludeDefaults).ToList();
            items.Clear();
            items.AddRange(excluded.Concat(edited));
        });
        LoadLibraries(_libraryLast);
    }
}
