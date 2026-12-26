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

using Avalonia.Controls;
using Pwiz.Gui.Dialogs;

namespace pwiz.SkylineAvalonia.Alerts;

/// <summary>
/// A question with OK and Cancel, as Skyline's MultiButtonMsgDlg.Show(owner, message, BUTTON_OK) asks it,
/// named as that dialog is, so a caller finds it in both Skylines by one form id.
/// </summary>
internal sealed class MultiButtonMsgDlg : MessageDialog
{
    private MultiButtonMsgDlg(string message, MessageButtons buttons = MessageButtons.OkCancel, MessageResult defaultResult = MessageResult.Ok,
        IReadOnlyDictionary<MessageResult, string>? buttonTexts = null)
        : base(message, MainWindow.AppName, buttons, defaultResult, buttonTexts)
    {
    }

    /// <summary>
    /// Asks a question whose two answers have names of their own, and Cancel, as MultiButtonMsgDlg.Show(owner,
    /// message, btn0Text, btn1Text, true) asks it; the task gives Yes for the first answer, No for the second.
    /// </summary>
    public static Task<MessageResult> ShowYesNoCancel(Window owner, string message, string yesText, string noText)
    {
        var buttonTexts = new Dictionary<MessageResult, string> { { MessageResult.Yes, ToAccessText(yesText) }, { MessageResult.No, ToAccessText(noText) } };
        return new MultiButtonMsgDlg(message, MessageButtons.YesNoCancel, MessageResult.Yes, buttonTexts).ShowMessage(owner);
    }

    /// <summary>
    /// Asks a question with Yes, No and Cancel over <paramref name="owner"/>, as MultiButtonMsgDlg with BUTTON_YES,
    /// BUTTON_NO and a cancel button asks it; the task gives the button pressed.
    /// </summary>
    public static Task<MessageResult> ShowYesNoCancel(Window owner, string message)
    {
        return new MultiButtonMsgDlg(message, MessageButtons.YesNoCancel, MessageResult.Yes).ShowMessage(owner);
    }

    /// <summary>
    /// Asks a question with Yes and No over <paramref name="owner"/>, as MultiButtonMsgDlg.Show(owner, message,
    /// BUTTON_YES, BUTTON_NO, false) asks it; the task gives true for Yes.
    /// </summary>
    public static Task<bool> ShowYesNo(Window owner, string message)
    {
        return new MultiButtonMsgDlg(message, MessageButtons.YesNo, MessageResult.Yes).ShowMessage(owner).ContinueWith(task => task.Result == MessageResult.Yes,
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>
    /// Asks the question over <paramref name="owner"/> with a button named <paramref name="okText"/> and Cancel,
    /// as new MultiButtonMsgDlg(message, btnText) asks it; the task gives true for the named button.
    /// </summary>
    public static Task<bool> ShowOkCancel(Window owner, string message, string okText)
    {
        var buttonTexts = new Dictionary<MessageResult, string> { { MessageResult.Ok, ToAccessText(okText) } };
        return new MultiButtonMsgDlg(message, MessageButtons.OkCancel, MessageResult.Ok, buttonTexts).ShowMessage(owner)
            .ContinueWith(task => task.Result == MessageResult.Ok,
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    // Skyline's resources mark a button's access key as WinForms does, with "&", and Avalonia marks it with "_"
    private static string ToAccessText(string text)
    {
        return text.Replace(@"_", @"__").Replace(@"&&", "\0").Replace('&', '_').Replace("\0", @"&");
    }

    /// <summary>Asks the question over <paramref name="owner"/>; the task gives true for OK.</summary>
    public static Task<bool> ShowOkCancel(Window owner, string message)
    {
        return new MultiButtonMsgDlg(message).ShowMessage(owner).ContinueWith(task => task.Result == MessageResult.Ok,
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
