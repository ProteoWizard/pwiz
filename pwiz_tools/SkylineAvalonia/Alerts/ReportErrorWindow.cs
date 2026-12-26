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

using System.Net.Mail;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Util;

namespace pwiz.SkylineAvalonia.Alerts;

/// <summary>
/// Tells the user about an unexpected error and offers to post it to skyline.ms, as Skyline's
/// ReportErrorDlg and DetailedReportErrorDlg do together: the error and where it happened, an address
/// and comments the user can add, and whether to attach the document. Skyline-daily posts the report
/// when the window is closed with OK, as it does in Skyline.
/// </summary>
internal sealed class ReportErrorWindow : Window
{
    private readonly ErrorReport _report;
    private readonly Func<SrmDocument?> _getDocument;
    private readonly TextBox _email = new() { PlaceholderText = "Email address (optional)" };
    private readonly TextBox _comments = new()
    {
        PlaceholderText = "What were you doing when the error happened? (optional)",
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 70,
    };
    private readonly CheckBox _attachDocument = new() { Content = "Attach the open document (.sky)" };
    private readonly TextBlock _status = new() { Foreground = Brushes.DarkRed, TextWrapping = TextWrapping.Wrap };
    private readonly Button _send;
    private readonly Button _dontSend;

    public ReportErrorWindow(ErrorReport report, Func<SrmDocument?> getDocument)
    {
        _report = report;
        _getDocument = getDocument;
        Title = "Unexpected Error";
        Width = 640;
        Height = 560;
        MinWidth = 420;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        bool automatic = ErrorReport.IsSentAutomatically;
        var intro = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = automatic
                ? "An unexpected error has occurred, as shown below.\nAn error report will be posted."
                : "An unexpected error has occurred, as shown below.\nSending a report of it helps us fix it.",
        };
        var message = new SelectableTextBlock { Text = report.ExceptionMessage, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var stackTrace = new TextBox
        {
            Text = report.StackTraceText, IsReadOnly = true, TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Mono,Consolas,DejaVu Sans Mono,Menlo,monospace"), FontSize = 11,
        };
        _attachDocument.IsEnabled = getDocument() != null;

        var copy = new Button { Content = "Copy" };
        ToolTip.SetTip(copy, "Copy the report to the clipboard");
        copy.Click += (_, _) => Clipboard?.SetTextAsync(_report.MessageBody);
        _send = new Button { Content = automatic ? "OK" : "Send", IsDefault = true, MinWidth = 80 };
        _send.Click += (_, _) => Send();
        _dontSend = new Button { Content = "Don't Send", IsCancel = true, MinWidth = 80, IsVisible = !automatic };
        _dontSend.Click += (_, _) => Close();

        var buttons = new DockPanel { Margin = new Thickness(0, 8, 0, 0), LastChildFill = false };
        DockPanel.SetDock(copy, PanelDock.Left);
        DockPanel.SetDock(_dontSend, PanelDock.Right);
        DockPanel.SetDock(_send, PanelDock.Right);
        _dontSend.Margin = new Thickness(6, 0, 0, 0);
        buttons.Children.Add(copy);
        buttons.Children.Add(_dontSend);
        buttons.Children.Add(_send);

        var bottom = new StackPanel { Spacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        bottom.Children.Add(_email);
        bottom.Children.Add(_comments);
        bottom.Children.Add(_attachDocument);
        bottom.Children.Add(_status);
        bottom.Children.Add(buttons);

        var top = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 6) };
        top.Children.Add(intro);
        top.Children.Add(message);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(top, PanelDock.Top);
        DockPanel.SetDock(bottom, PanelDock.Bottom);
        panel.Children.Add(top);
        panel.Children.Add(bottom);
        panel.Children.Add(stackTrace);
        Content = panel;
    }

    private void Send()
    {
        string email = _email.Text?.Trim() ?? string.Empty;
        if (email.Length > 0 && !IsEmailAddress(email))
        {
            _status.Text = "Enter a valid email address, or leave it blank.";
            _email.Focus();
            return;
        }
        _report.Email = email;
        _report.Message = _comments.Text?.Trim();
        var document = _attachDocument.IsChecked == true ? _getDocument() : null;
        _send.IsEnabled = _dontSend.IsEnabled = false;
        _status.Foreground = Brushes.DimGray;
        _status.Text = "Sending...";
        Task.Run(() =>
        {
            var attachments = new List<KeyValuePair<string, byte[]>>();
            if (document != null)
                attachments.Add(new KeyValuePair<string, byte[]>(@"skylineFile.sky", ErrorReport.GetDocumentBytes(document, ErrorReport.MAX_ATTACHMENT_SIZE)));
            _report.Post(_report.PostTitle, attachments);
        }).ContinueWith(task =>
        {
            if (task.Exception == null)
            {
                Close();
                return;
            }
            _status.Foreground = Brushes.DarkRed;
            _status.Text = "The report could not be sent: " + task.Exception.GetBaseException().Message;
            _send.IsEnabled = _dontSend.IsEnabled = true;
            _dontSend.IsVisible = true;
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private static bool IsEmailAddress(string text)
    {
        try
        {
            return new MailAddress(text).Address == text;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
