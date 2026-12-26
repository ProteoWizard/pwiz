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

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.DdaSearch;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Menus;

namespace pwiz.SkylineAvalonia.Alerts;

/// <summary>
/// As Skyline's MsFraggerDownloadDlg: MSFragger's academic license, and who agrees to it, which its server emails a
/// verification code to; with the code MSFragger is downloaded and installed.
/// </summary>
internal sealed class MsFraggerDownloadDlg : Window
{
    private readonly CheckBox _agree = new()
    {
        Content = new TextBlock
        {
            Text = "I have read the academic license. I understand that this license provides a non-exclusive, non-transferable right to use MSFragger solely for academic research, non-commercial or educational purposes within the licensee's department.",
            TextWrapping = TextWrapping.Wrap,
        },
        Name = "cbAgreeToLicense",
    };
    private readonly TextBox _firstName = new();
    private readonly TextBox _lastName = new();
    private readonly TextBox _email = new();
    private readonly TextBox _institution = new();
    private readonly TextBox _verificationCode = new() { IsEnabled = false };
    private readonly Button _requestCode = new() { Content = "_Request Verification Code" };
    private readonly Button _accept = new() { Content = "_Accept and Download", IsDefault = true };

    public MsFraggerDownloadDlg()
    {
        Title = "Agree to MSFragger license";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var license = new Button { Content = "View _License" };
        license.Click += (_, _) => HelpMenu.OpenLink(this, Settings.Default.MsFraggerLicenseUrl);
        _requestCode.Click += async (_, _) => await RequestVerificationCode();
        _accept.Click += async (_, _) => await Download();
        _agree.IsCheckedChanged += (_, _) => UpdateButtons();
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 8 };
        panel.Children.Add(new TextBlock
        {
            Text = "MSFragger is available freely for academic research, non-commercial or educational purposes under academic license. Non-academic users must visit Fragmatics at www.fragmatics.com or email info@fragmatics.com to purchase a license and access the tools.",
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(license);
        panel.Children.Add(_agree);
        foreach (var (label, textBox) in new[]
                 {
                     ("First Name:", _firstName), ("Last Name:", _lastName), ("Email:", _email), ("Institution:", _institution),
                 })
        {
            AddField(panel, label, textBox);
        }
        panel.Children.Add(_requestCode);
        AddField(panel, "Verification code:", _verificationCode);
        var cancel = new Button { Content = "_Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(_accept);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = panel;
        UpdateButtons();
    }

    private void AddField(Panel panel, string label, TextBox textBox)
    {
        var field = new StackPanel { Spacing = 2 };
        field.Children.Add(new TextBlock { Text = label });
        field.Children.Add(textBox);
        panel.Children.Add(field);
        textBox.TextChanged += (_, _) => UpdateButtons();
    }

    private void UpdateButtons()
    {
        _requestCode.IsEnabled = _agree.IsChecked == true && !string.IsNullOrEmpty(_firstName.Text) && !string.IsNullOrEmpty(_lastName.Text) &&
                                 (_email.Text ?? string.Empty).IsValidEmail() && !string.IsNullOrEmpty(_institution.Text);
        _accept.IsEnabled = _agree.IsChecked == true && !string.IsNullOrEmpty(_verificationCode.Text);
    }

    private async Task RequestVerificationCode()
    {
        string firstName = _firstName.Text!, lastName = _lastName.Text!, email = _email.Text!, institution = _institution.Text!;
        string answer = string.Empty;
        if (!await PerformWork("Contacting MSFragger download server", (monitor, status) =>
                answer = MsFraggerSearchEngine.RequestVerificationCode(firstName, lastName, email, institution, monitor, status)))
            return;
        _verificationCode.IsEnabled = true;
        // The class of an error in the page the server answers with
        var errors = answer.Split('\n').Where(line => line.Contains("alert-danger")).ToList();
        await MessageDlg.Show(this, errors.Count > 0
            ? TextUtil.LineSeparate(errors)
            : "Check your email for a message with the verification code, and enter it here.");
    }

    private async Task Download()
    {
        string code = _verificationCode.Text!.Trim();
        string? errorText = null;
        if (!await PerformWork(string.Format(CultureInfo.CurrentCulture, "Downloading MSFragger {0}", MsFraggerSearchEngine.MSFRAGGER_VERSION),
                (monitor, status) => errorText = MsFraggerSearchEngine.DownloadAndInstall(code, monitor, status)))
            return;
        if (errorText != null)
            await MessageDlg.Show(this, TextUtil.LineSeparate("Error downloading tool", string.Empty, errorText));
        else
            Close(true);
    }

    private async Task<bool> PerformWork(string message, Action<IProgressMonitor, IProgressStatus> work)
    {
        try
        {
            return await LongWaitDlg.PerformWork(this, Title!, message,
                new ProgressWaitBroker(monitor => work(monitor, new ProgressStatus(message))).PerformWork);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception x)
        {
            await MessageDlg.Show(this, x.Message);
            return false;
        }
    }
}
