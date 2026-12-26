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

using System.Net.Mail;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using pwiz.PanoramaClient;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.SettingsUI;
using SkylineResources = pwiz.Skyline.Properties.Resources;

namespace pwiz.SkylineAvalonia.ToolsUI;

/// <summary>
/// A Panorama server and the account to use there, as Skyline's EditServerDlg: closes with the <see cref="Server"/>
/// once the server has said that the account is good.
/// </summary>
internal sealed class EditServerDlg : Window
{
    private readonly Server? _server;
    private readonly IReadOnlyList<Server> _existing;
    private readonly TextBox _url = new() { Name = "textServerURL" };
    private readonly TextBox _username = new() { Name = "textUsername" };
    private readonly TextBox _password = new() { Name = "textPassword", PasswordChar = '*' };
    private readonly CheckBox _anonymous = new() { Name = "cbAnonymous", Content = "Anonymous access" };

    public EditServerDlg(Server? server, IReadOnlyList<Server> existing)
    {
        _server = server;
        _existing = existing;
        Title = "Edit Server";
        Width = 380;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        ToolTip.SetTip(_anonymous, "Check this box if you do not have an account on the server. Without a user account you can anonymously " +
                                   "browse, download and open publicly available documents on the server, but you cannot upload documents to the server.");
        _anonymous.IsCheckedChanged += (_, _) =>
        {
            _username.IsEnabled = _password.IsEnabled = _anonymous.IsChecked != true;
            _username.Text = _password.Text = string.Empty;
        };
        if (server != null)
        {
            _url.Text = server.GetFullUri();
            _username.Text = server.Username;
            _password.Text = server.Password;
            if (!server.HasUserAccount() && existing.Any(s => ReferenceEquals(s, server)))
                _anonymous.IsChecked = true;
        }

        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(12) };
        AddField(panel, "_URL (e.g. https://panoramaweb.org/):", _url);
        AddField(panel, "_Email:", _username);
        AddField(panel, "_Password:", _password);
        panel.Children.Add(_anonymous);
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += async (_, _) => await OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0),
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = panel;
    }

    /// <summary>Shows the list of servers of the settings to edit.</summary>
    public static async Task EditServerList(Window owner)
    {
        var list = Settings.Default.ServerList;
        var dlg = new EditListDlg<SettingsListBase<Server>, Server>(list)
        {
            ItemEditor = (editOwner, server, existing) => new EditServerDlg(server, existing).ShowDialog<Server?>(editOwner),
            CopyItemFunc = list.CopyItem,
        };
        if (await dlg.ShowDialog<IReadOnlyList<Server>?>(owner) is { } servers)
            Settings.Default.ServerList = new ServerList().ChangeAddRange(servers);
    }

    private static void AddField(StackPanel panel, string label, TextBox textBox)
    {
        panel.Children.Add(new Label { Content = label, Target = textBox, Padding = new Thickness(0) });
        panel.Children.Add(textBox);
    }

    private async Task OkDialog()
    {
        string serverName = (_url.Text ?? string.Empty).Trim();
        if (serverName.Length == 0)
        {
            await ShowError(_url, "The server URL cannot be blank.");
            return;
        }
        var uri = PanoramaUtil.ServerNameToUri(serverName);
        if (uri == null)
        {
            await ShowError(_url, string.Format(SkylineResources.EditServerDlg_OkDialog_The_text__0__is_not_a_valid_server_name_, serverName));
            return;
        }
        string username = string.Empty;
        string password = string.Empty;
        if (_anonymous.IsChecked != true)
        {
            username = (_username.Text ?? string.Empty).Trim();
            password = _password.Text ?? string.Empty;
            if (username.Length == 0)
            {
                await ShowError(_username, "Email cannot be blank.");
                return;
            }
            if (password.Length == 0)
            {
                await ShowError(_password, "Password cannot be blank.");
                return;
            }
            if (!MailAddress.TryCreate(username, out _))
            {
                await ShowError(_username, username + " is not a valid email address.");
                return;
            }
        }

        PanoramaServer? validatedServer = null;
        try
        {
            var client = new WebPanoramaClient(uri, username, password);
            if (!await LongWaitDlg.PerformWork(this, "Verifying server information.", string.Empty, _ => validatedServer = client.ValidateServer()))
                return;
        }
        catch (Exception x)
        {
            await ShowError(_url, x.Message);
            return;
        }
        string fullUri = validatedServer!.GetFullUri();
        if (_existing.Any(server => !ReferenceEquals(_server, server) && Equals(fullUri, server.GetFullUri())))
        {
            await ShowError(_url, string.Format(SkylineResources.EditServerDlg_OkDialog_The_server__0__already_exists_, fullUri));
            return;
        }
        Close(new Server(fullUri, username, password));
    }

    private async Task ShowError(TextBox textBox, string message)
    {
        await MessageDlg.Show(this, message);
        textBox.Focus();
    }
}
