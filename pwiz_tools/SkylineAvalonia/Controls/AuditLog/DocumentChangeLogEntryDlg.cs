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

using Avalonia.Controls;
using Avalonia.Media;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.SkylineAvalonia.SettingsUI;

namespace pwiz.SkylineAvalonia.Controls.AuditLog;

/// <summary>
/// Document Change Log Entry, as Skyline's DocumentChangeLogEntryDlg: the user describes changes made to a document outside
/// of Skyline. Closes with the audit log entry, or null when cancelled or left empty.
/// </summary>
internal sealed class DocumentChangeLogEntryDlg : EditItemDlg
{
    private readonly TextBox _message = new() { Name = "logMessageTextBox", Width = 512, Height = 100, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };

    public DocumentChangeLogEntryDlg() : base("Document Change Log Entry")
    {
        AddControl(_message);
    }

    protected override void OkDialog()
    {
        Close(string.IsNullOrEmpty(_message.Text)
            ? null
            : AuditLogEntry.CreateSimpleEntry(MessageType.modified_outside_of_skyline, SrmDocument.DOCUMENT_TYPE.none, _message.Text));
    }
}
