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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Pwiz.Gui.Dialogs;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Koina.Config;
using pwiz.Skyline.Model.Koina.Models;
using pwiz.Skyline.Model.Koina;
using pwiz.Skyline.Model.Serialization;
using pwiz.Skyline.Model.Themes;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.Skyline;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.SettingsUI;

namespace pwiz.SkylineAvalonia.ToolsUI;

/// <summary>
/// Tools > Options, as Skyline's ToolOptionsUI: the colors of the graphs, the format documents are saved in,
/// the Panorama servers, the models Koina predicts with, and clearing the settings. Skyline's Remote Accounts and
/// Language tabs are not here yet.
/// </summary>
internal sealed class ToolOptionsUI : Window
{
    private readonly MainWindow _mainWindow;
    private readonly ComboBox _colorScheme = new() { Name = "comboColorScheme", MinWidth = 240 };
    private readonly SettingsListComboDriver<ColorScheme> _colorSchemes;
    private readonly ComboBox _compactFormat = new() { Name = "comboCompactFormatOption", MinWidth = 240 };

    private readonly ComboBox _intensityModel = new() { Name = "intensityModelCombo", MinWidth = 240 };
    private readonly ComboBox _retentionTimeModel = new() { Name = "iRTModelCombo", MinWidth = 240 };
    private readonly ComboBox _collisionEnergy = new() { Name = "ceCombo", MinWidth = 80, ItemsSource = CollisionEnergies };
    private readonly TextBlock _koinaStatus = new() { Name = "koinaServerStatusLabel", VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _showStartPage = new() { Content = "_Show start page" };
    private readonly CheckBox _scientificNotation = new() { Content = "_Always use scientific notation on graphs" };
    private readonly SrmSettings _pingSettings;
    private KoinaPingRequest? _pingRequest;

    public ToolOptionsUI(MainWindow mainWindow, bool showKoina = false)
    {
        _mainWindow = mainWindow;
        _pingSettings = KoinaPingRequest.GetSettings(mainWindow.Document!.Settings);
        Title = "Options";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _colorSchemes = new SettingsListComboDriver<ColorScheme>(this, _colorScheme, () => Settings.Default.ColorSchemes,
            schemes => Settings.Default.ColorSchemes = (ColorSchemeList) schemes,
            (owner, scheme, existing) => new EditCustomThemeDlg(scheme, existing, mainWindow.RefreshViews).ShowDialog<ColorScheme?>(owner), null);
        LoadSettings();
        // As Skyline: the graphs show the colors as they are chosen
        _colorScheme.SelectionChanged += (_, _) =>
        {
            if (_colorSchemes.Selected?.Name is { } name && name != Settings.Default.CurrentColorScheme)
            {
                Settings.Default.CurrentColorScheme = name;
                _mainWindow.RefreshViews();
            }
        };

        var editServers = new Button { Content = "_Edit list..." };
        editServers.Click += async (_, _) => await EditServerDlg.EditServerList(this);
        var panorama = TabPanel();
        AddField(panorama, "Panorama servers:", editServers);

        var koina = TabPanel();
        var koinaServer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        koinaServer.Children.Add(new TextBox { Name = "tbxKoinaServer", Text = KoinaConfig.GetKoinaConfig().Server, IsReadOnly = true, Width = 260 });
        koinaServer.Children.Add(_koinaStatus);
        AddField(koina, "Server:", koinaServer);
        AddField(koina, "Intensity model:", _intensityModel);
        AddField(koina, "iRT model:", _retentionTimeModel);
        AddField(koina, "Default NCE:", _collisionEnergy);
        _intensityModel.SelectionChanged += (_, _) => UpdateKoinaStatus();
        _retentionTimeModel.SelectionChanged += (_, _) => UpdateKoinaStatus();

        var display = TabPanel();
        AddField(display, "Color scheme:", _colorScheme);
        display.Children.Add(_scientificNotation);

        var settingsPath = new TextBox { Name = "tbxSettingsFilePath", Text = Settings.Default.SettingsFilePath, IsReadOnly = true, Width = 420 };
        var clearSettings = new Button { Content = "_Clear All Saved Settings" };
        clearSettings.Click += async (_, _) => await ResetAllSettingsAsync();
        var miscellaneous = TabPanel();
        AddField(miscellaneous, "Use compact format when saving Skyline documents:", _compactFormat);
        AddField(miscellaneous, "Settings are stored in:", settingsPath);
        miscellaneous.Children.Add(clearSettings);
        miscellaneous.Children.Add(_showStartPage);

        var tabs = new TabControl { Width = 460, Height = 310 };
        tabs.Items.Add(new TabItem { Header = "Panorama", Content = panorama });
        var koinaTab = new TabItem { Header = "Koina", Content = koina };
        tabs.Items.Add(koinaTab);
        tabs.Items.Add(new TabItem { Header = "Miscellaneous", Content = miscellaneous });
        tabs.Items.Add(new TabItem { Header = "Display", Content = display });
        if (showKoina)
            tabs.SelectedItem = koinaTab;

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(12) };
        panel.Children.Add(tabs);
        panel.Children.Add(buttons);
        Content = panel;
        Opened += (_, _) => UpdateKoinaStatus();
        Closed += (_, _) => _pingRequest?.Cancel();
    }

    /// <summary>The collision energies Koina's models take.</summary>
    public static IReadOnlyList<int> CollisionEnergies { get; } =
        Enumerable.Range(KoinaConstants.MIN_NCE, KoinaConstants.MAX_NCE - KoinaConstants.MIN_NCE + 1).ToList();

    /// <summary>
    /// As Skyline's KoinaUIHelpers.CheckKoinaSettings: offers to choose Koina's models when they have not been.
    /// </summary>
    public static async Task CheckKoinaSettings(Window owner, MainWindow mainWindow)
    {
        if (!KoinaHelpers.KoinaSettingsValid && await MultiButtonMsgDlg.ShowYesNo(owner,
                "Koina is not properly configured. Would you like to change Koina settings now?"))
        {
            await new ToolOptionsUI(mainWindow, true).ShowDialog(owner);
        }
    }

    private static StackPanel TabPanel()
    {
        return new StackPanel { Spacing = 10, Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Left };
    }

    private static void AddField(StackPanel panel, string label, Control control)
    {
        var field = new StackPanel { Spacing = 4 };
        field.Children.Add(new TextBlock { Text = label });
        field.Children.Add(control);
        panel.Children.Add(field);
    }

    private void LoadSettings()
    {
        _colorSchemes.LoadList(Settings.Default.CurrentColorScheme);
        _compactFormat.ItemsSource = CompactFormatOption.ALL_VALUES;
        _compactFormat.SelectedItem = CompactFormatOption.FromSettings();
        SetModels(_intensityModel, KoinaIntensityModel.Models, Settings.Default.KoinaIntensityModel);
        SetModels(_retentionTimeModel, KoinaRetentionTimeModel.Models, Settings.Default.KoinaRetentionTimeModel);
        _collisionEnergy.SelectedItem = Settings.Default.KoinaNCE;
        _showStartPage.IsChecked = Settings.Default.ShowStartupForm;
        _scientificNotation.IsChecked = Settings.Default.UsePowerOfTen;
    }

    private static void SetModels(ComboBox comboBox, IEnumerable<string> models, string selected)
    {
        comboBox.ItemsSource = models.Prepend(string.Empty).ToList();
        comboBox.SelectedItem = selected;
    }

    /// <summary>
    /// As ToolOptionsUI.UpdateServerStatus: asks the server for a prediction with the models chosen, and shows whether it
    /// gave one.
    /// </summary>
    private void UpdateKoinaStatus()
    {
        if (!IsVisible)
            return;
        if (string.IsNullOrEmpty(_intensityModel.SelectedItem as string) || string.IsNullOrEmpty(_retentionTimeModel.SelectedItem as string))
        {
            _pingRequest?.Cancel();
            _pingRequest = null;
            SetKoinaStatus("Select both models to connect", Brushes.Red);
            return;
        }
        try
        {
            var request = new KoinaPingRequest((string)_intensityModel.SelectedItem!, (string)_retentionTimeModel.SelectedItem!, _pingSettings,
                () => Dispatcher.UIThread.Post(UpdateKoinaStatus));
            if (_pingRequest == null || !_pingRequest.Equals(request))
            {
                _pingRequest?.Cancel();
                _pingRequest = (KoinaPingRequest)request.Predict();
            }
            if (_pingRequest.Spectrum != null)
                SetKoinaStatus("Server online", Brushes.Green);
            else if (_pingRequest.Exception == null)
                SetKoinaStatus("Querying server...", Brushes.Black);
            else
                SetKoinaStatus("Server unavailable", Brushes.Red);
        }
        catch (Exception)
        {
            SetKoinaStatus("Server unavailable", Brushes.Red);
        }
    }

    private void SetKoinaStatus(string text, IBrush brush)
    {
        _koinaStatus.Text = text;
        _koinaStatus.Foreground = brush;
    }

    private void OkDialog()
    {
        if (_compactFormat.SelectedItem is CompactFormatOption compactFormat)
            Settings.Default.CompactFormatOption = compactFormat.Name;
        Settings.Default.KoinaIntensityModel = _intensityModel.SelectedItem as string;
        Settings.Default.KoinaRetentionTimeModel = _retentionTimeModel.SelectedItem as string;
        if (_collisionEnergy.SelectedItem is int collisionEnergy)
            Settings.Default.KoinaNCE = collisionEnergy;
        Settings.Default.ShowStartupForm = _showStartPage.IsChecked == true;
        Settings.Default.UsePowerOfTen = _scientificNotation.IsChecked == true;
        _mainWindow.RefreshViews();
        Close(true);
    }

    private async Task ResetAllSettingsAsync()
    {
        if (!await MultiButtonMsgDlg.ShowOkCancel(this, "Are you sure you want to clear all saved settings? This will immediately return " +
                ProgramContext.Name + " to its original configuration and cannot be undone."))
        {
            return;
        }
        Settings.Default.Reset();
        Settings.Default.SettingsUpgradeRequired = false; // Do not restore settings from older versions
        Settings.Default.Save();
        LoadSettings();
        _mainWindow.RefreshViews();
    }
}
