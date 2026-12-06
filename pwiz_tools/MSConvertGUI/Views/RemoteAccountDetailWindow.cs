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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Pwiz.Gui.Dialogs;
using pwiz.CommonMsData.RemoteApi;

namespace MSConvertGUI.Views;

/// <summary>
/// One remote account: type, server, credentials and alias, with the identity server and
/// client settings under Advanced. A new account starts from its type's defaults.
/// </summary>
internal sealed class RemoteAccountDetailWindow : Window
{
    private static readonly string[] KindNames = { "UNIFI", "Waters Connect" };

    private readonly bool _isNew;
    private readonly bool _isDev;
    private readonly IReadOnlyList<RemoteAccount> _otherAccounts;
    private readonly ComboBox _kindBox = new() { ItemsSource = KindNames, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _serverUrl = new();
    private readonly TextBox _username = new();
    private readonly TextBox _password = new() { PasswordChar = '●' };
    private readonly TextBox _alias = new();
    private readonly TextBox _identityServer = new();
    private readonly TextBox _clientScope = new();
    private readonly TextBox _clientId = new();
    private readonly TextBox _clientSecret = new() { PasswordChar = '●' };
    private RemoteAccount? _result;

    private RemoteAccountDetailWindow(RemoteAccount? account, IEnumerable<RemoteAccount> otherAccounts)
    {
        _isNew = account == null;
        _isDev = RemoteAccountFields.IsDevEnvironment();
        _otherAccounts = otherAccounts.ToList();
        Title = _isNew ? "Add Remote Account" : "Edit Remote Account";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var fields = account != null ? RemoteAccountFields.FromAccount(account) : RemoteAccountFields.NewAccount(RemoteAccountKind.Unifi, _isDev);
        ShowFields(fields);
        // The type of an existing account is part of what it is; only a new one can change it.
        _kindBox.IsEnabled = _isNew;
        _kindBox.SelectionChanged += (_, _) =>
        {
            if (_isNew && _kindBox.SelectedIndex >= 0)
                ShowFields(RemoteAccountFields.NewAccount((RemoteAccountKind) _kindBox.SelectedIndex, _isDev));
        };

        var main = Form(("Type:", _kindBox), ("Server URL:", _serverUrl), ("Username:", _username),
                        ("Password:", _password), ("Alias:", _alias));
        var advanced = new Expander
        {
            Header = "Advanced",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 8, 0, 0),
            Content = Form(("Identity Server:", _identityServer), ("Client Scope:", _clientScope),
                           ("Client ID:", _clientId), ("Client Secret:", _clientSecret)),
        };

        var ok = new Button { Content = "OK", MinWidth = 90, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Click += async (_, _) => await OkAsync();
        cancel.Click += (_, _) => Close();

        Content = new StackPanel
        {
            Margin = new Thickness(12),
            Children =
            {
                main,
                advanced,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 6,
                    Margin = new Thickness(0, 12, 0, 0),
                    Children = { ok, cancel },
                },
            },
        };
    }

    private static Grid Form(params (string Label, Control Control)[] rows)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        for (int i = 0; i < rows.Length; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = new TextBlock { Text = rows[i].Label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 10, 3) };
            Grid.SetRow(label, i);
            Grid.SetRow(rows[i].Control, i);
            Grid.SetColumn(rows[i].Control, 1);
            rows[i].Control.Margin = new Thickness(0, 3);
            grid.Children.Add(label);
            grid.Children.Add(rows[i].Control);
        }
        return grid;
    }

    private void ShowFields(RemoteAccountFields fields)
    {
        _kindBox.SelectedIndex = (int) fields.Kind;
        _serverUrl.Text = fields.ServerUrl;
        _username.Text = fields.Username;
        _password.Text = fields.Password;
        _alias.Text = fields.Alias;
        _identityServer.Text = fields.IdentityServer;
        _clientScope.Text = fields.ClientScope;
        _clientId.Text = fields.ClientId;
        _clientSecret.Text = fields.ClientSecret;
    }

    private RemoteAccountFields ReadFields() => new()
    {
        Kind = (RemoteAccountKind) Math.Max(0, _kindBox.SelectedIndex),
        ServerUrl = _serverUrl.Text ?? string.Empty,
        Username = _username.Text ?? string.Empty,
        Password = _password.Text ?? string.Empty,
        Alias = _alias.Text ?? string.Empty,
        IdentityServer = _identityServer.Text ?? string.Empty,
        ClientScope = _clientScope.Text ?? string.Empty,
        ClientId = _clientId.Text ?? string.Empty,
        ClientSecret = _clientSecret.Text ?? string.Empty,
    };

    private async Task OkAsync()
    {
        var fields = ReadFields();
        if (string.IsNullOrWhiteSpace(fields.ServerUrl))
        {
            await MessageDialog.ShowAsync(this, "Server URL is required.", Title ?? string.Empty);
            _serverUrl.Focus();
            return;
        }
        if (!Uri.TryCreate(fields.ServerUrl.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            await MessageDialog.ShowAsync(this, "The server URL must be an http or https address.", Title ?? string.Empty);
            _serverUrl.Focus();
            return;
        }

        RemoteAccount account;
        try
        {
            account = fields.ToAccount(_isDev);
        }
        catch (Exception e) when (e is ArgumentException or FormatException or UriFormatException)
        {
            await MessageDialog.ShowAsync(this, e.Message, Title ?? string.Empty);
            return;
        }

        if (_otherAccounts.Any(other => other.GetKey() == account.GetKey()))
        {
            await MessageDialog.ShowAsync(this, "There is already an account for " + account.Username + "@" + account.ServerUrl + ".", Title ?? string.Empty);
            _username.Focus();
            return;
        }

        _result = account;
        Close();
    }

    /// <summary>Edits <paramref name="account"/>, or a new account when null; returns the account
    /// as edited, or null when cancelled. Its key must differ from <paramref name="otherAccounts"/>'.</summary>
    public static async Task<RemoteAccount?> ShowAsync(Window owner, RemoteAccount? account, IEnumerable<RemoteAccount> otherAccounts)
    {
        var window = new RemoteAccountDetailWindow(account, otherAccounts);
        await window.ShowDialog(owner);
        return window._result;
    }
}
