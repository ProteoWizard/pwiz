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
using Avalonia.Controls;
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>Upgrades the file of a background proteome in an older format, which finds peptides slowly.</summary>
internal static class BackgroundProteomeUpgrade
{
    /// <summary>
    /// As Skyline's ViewLibraryDlg.EnsureDigested: asks to upgrade a background proteome in an older format, and
    /// upgrades it. Gives false when the user cancels, or the file cannot be read or upgraded, which is said
    /// over <paramref name="owner"/>; true with the file as it was when the user declines.
    /// </summary>
    public static async Task<bool> EnsureDigested(Window owner, BackgroundProteome backgroundProteome, AuditLogEntryCreatorList? entryCreators)
    {
        try
        {
            using (var proteomeDb = backgroundProteome.OpenProteomeDb())
            {
                if (proteomeDb.IsDigested())
                    return true;
            }
            var answer = await MultiButtonMsgDlg.ShowYesNoCancel(owner, string.Format(CultureInfo.CurrentCulture,
                ProteomeResources.ViewLibraryDlg_EnsureDigested_The_background_proteome___0___is_in_an_older_format___In_order_to_be_able_to_efficiently_find_peptide_sequences__the_background_proteome_should_be_upgraded_to_the_latest_version___Do_you_want_to_upgrade_the_background_proteome_now_,
                backgroundProteome.Name));
            if (answer != MessageResult.Yes)
                return answer == MessageResult.No;
            bool finished = false;
            await LongWaitDlg.PerformWork(owner, MainWindow.AppName, ProteomeResources.ViewLibraryDlg_EnsureDigested_Copying_database,
                broker => new ProgressWaitBroker(progressMonitor =>
                    finished = backgroundProteome.UpgradeDatabase(progressMonitor, broker.CancellationToken)).PerformWork(broker));
            if (finished)
            {
                entryCreators?.Add(docPair => AuditLogEntry.CreateSimpleEntry(MessageType.upgraded_background_proteome,
                    docPair.NewDocumentType, backgroundProteome.Name));
            }
            return finished;
        }
        catch (Exception e)
        {
            await MessageDlg.Show(owner, TextUtil.LineSeparate(string.Format(CultureInfo.CurrentCulture,
                ProteomeResources.ViewLibraryDlg_EnsureDigested_An_error_occurred_while_trying_to_process_the_file__0__,
                backgroundProteome.DatabasePath), e.Message));
            return false;
        }
    }
}
