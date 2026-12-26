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
using Pwiz.Gui.Dialogs;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Menus;

namespace pwiz.SkylineAvalonia.Alerts;

/// <summary>
/// As Skyline's DiannDownloadDlg: offers to download and install DIA-NN, either the current version once the user
/// agrees to its academic license, or the last one with an open license.
/// </summary>
internal sealed class DiannDownloadDlg : Window
{
    public enum Choice { cancel, installed, specify_path }

    private readonly RadioButton _current = new() { Content = string.Format(CultureInfo.InvariantCulture, "DIA-NN {0} (academic license)", DiannHelpers.DIANN_VERSION), GroupName = "Version", IsChecked = true };
    private readonly RadioButton _openLicense = new() { Content = string.Format(CultureInfo.InvariantCulture, "DIA-NN {0}", DiannHelpers.DIANN_191_VERSION), GroupName = "Version" };
    private readonly CheckBox _agree = new()
    {
        Content = new TextBlock
        {
            Text = "I have read and agree to the DIA-NN academic license, and confirm that my use is for academic research or educational purposes only.",
            TextWrapping = TextWrapping.Wrap,
        },
        Name = "cbAgreeToLicense",
    };
    private readonly Button _accept = new() { Content = "_Accept and Download", IsDefault = true };

    public DiannDownloadDlg()
    {
        Title = "Download DIA-NN";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _current.IsCheckedChanged += (_, _) => UpdateAccept();
        _agree.IsCheckedChanged += (_, _) => UpdateAccept();
        _accept.Click += async (_, _) => await Download();
        var license = new Button { Content = "View _License" };
        license.Click += (_, _) => HelpMenu.OpenLink(this, DiannHelpers.DIANN_LICENSE_URL.AbsoluteUri);
        var specifyPath = new Button { Content = "_Specify Path Manually..." };
        specifyPath.Click += (_, _) => Close(Choice.specify_path);
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(Choice.cancel);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(license);
        buttons.Children.Add(_accept);
        buttons.Children.Add(specifyPath);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 10 };
        panel.Children.Add(new TextBlock
        {
            Text = string.Format(CultureInfo.InvariantCulture,
                "DIA-NN {0} is available free of charge for academic research and educational use only. By proceeding, Skyline will download the DIA-NN {0} installer from GitHub (~360 MB) and extract it into the Skyline Tools directory. Non-academic users can instead install DIA-NN {1} (open license, no agreement required).",
                DiannHelpers.DIANN_VERSION, DiannHelpers.DIANN_191_VERSION),
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(_current);
        panel.Children.Add(_agree);
        panel.Children.Add(_openLicense);
        panel.Children.Add(buttons);
        Content = panel;
        UpdateAccept();
    }

    /// <summary>
    /// As DiannDownloadDlg.EnsureDiannInstalled: true once Skyline has a DIA-NN to run, which may be one installed on the
    /// computer already, one downloaded here, or one the user finds; false when the user cancels.
    /// </summary>
    /// <param name="owner">The window the prompts belong to</param>
    /// <param name="editSearchTools">Shows the search tools list, for a user who specifies the path</param>
    public static async Task<bool> EnsureInstalled(Window owner, Func<Task> editSearchTools)
    {
        if (File.Exists(DiannHelpers.DiannBinary))
            return true;
        var registered = DiannHelpers.TryGetRegisteredDiannPath();
        if (!string.IsNullOrEmpty(registered))
        {
            var choice = await MultiButtonMsgDlg.ShowYesNoCancel(owner, string.Format(CultureInfo.CurrentCulture,
                "DIA-NN is installed at {0}. Use it, or download DIA-NN {1}?", registered, DiannHelpers.DIANN_VERSION), "&Use Existing", "&Download");
            if (choice == MessageResult.Yes)
                DiannHelpers.SetDiannBinary(registered, Path.GetDirectoryName(registered), false);
            else if (choice != MessageResult.No)
                return false;
        }
        while (!File.Exists(DiannHelpers.DiannBinary))
        {
            switch (await new DiannDownloadDlg().ShowDialog<Choice>(owner))
            {
                case Choice.installed:
                    break;
                case Choice.specify_path:
                    await editSearchTools();
                    break;
                default:
                    return false;
            }
        }
        return true;
    }

    private void UpdateAccept()
    {
        _agree.IsEnabled = _current.IsChecked == true;
        _accept.IsEnabled = _current.IsChecked != true || _agree.IsChecked == true;
    }

    private async Task Download()
    {
        bool openLicense = _openLicense.IsChecked == true;
        string version = openLicense ? DiannHelpers.DIANN_191_VERSION : DiannHelpers.DIANN_VERSION;
        var url = openLicense ? DiannHelpers.DIANN_191_ZIP_URL : DiannHelpers.DIANN_MSI_URL;
        string installFolder = openLicense ? DiannHelpers.Diann191Directory : DiannHelpers.DiannDirectory;
        string downloadPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + (openLicense ? ".zip" : ".msi"));
        string? binary = null;
        var work = new ProgressWaitBroker(monitor =>
        {
            IProgressStatus status = new ProgressStatus(string.Format(CultureInfo.CurrentCulture, "Downloading DIA-NN {0}", version));
            using (var httpClient = new HttpClientWithProgress(monitor, status))
            {
                httpClient.DownloadFile(url.AbsoluteUri, downloadPath);
            }
            monitor.UpdateProgress(status.ChangeMessage("Installing DIA-NN"));
            binary = openLicense ? DiannHelpers.ExtractDiannZip(downloadPath, installFolder) : DiannHelpers.ExtractDiannMsi(downloadPath, installFolder);
        });
        try
        {
            if (!await LongWaitDlg.PerformWork(this, Title!, string.Empty, work.PerformWork))
                return;
            if (!File.Exists(binary))
            {
                await MessageDlg.Show(this, "The DIA-NN installation failed.");
                return;
            }
            DiannHelpers.SetDiannBinary(binary, installFolder, true);
            Close(Choice.installed);
        }
        catch (OperationCanceledException)
        {
            // Back to the choice of version
        }
        catch (Exception x)
        {
            await MessageDlg.Show(this, x.Message);
        }
        finally
        {
            FileEx.SafeDelete(downloadPath, true);
        }
    }
}
