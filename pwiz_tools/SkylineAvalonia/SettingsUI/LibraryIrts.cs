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
using Microsoft.Data.Sqlite;
using pwiz.Common.Database;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Adds iRT values to a library just built, as LibraryBuildNotificationHandler.AddIrts: asks for the choices its
/// <see cref="LibraryIrtCalibration"/> needs, shows how the library's runs calibrated, and writes the values.
/// </summary>
internal static class LibraryIrts
{
    /// <summary>The standard the values were calibrated to, or null when none were added.</summary>
    public static async Task<IrtStandard?> AddIrts(Window owner, Library library, LibrarySpec librarySpec, IrtStandard standard)
    {
        if (!LibraryIrtCalibration.CanCalibrate(library, standard))
            return null;
        var calibration = new LibraryIrtCalibration(library, librarySpec, standard, IrtRegressionType.DEFAULT);
        if (!await PerformWork(owner, "Loading retention time providers", null, calibration.LoadRetentionTimes))
            return null;

        int? cirtCount = null;
        if (calibration.UsesCirtPeptides)
        {
            int count = calibration.CirtPeptides.Length;
            cirtCount = await new AddIrtStandardsDlg(count, string.Format(CultureInfo.CurrentCulture,
                pwiz.Skyline.Properties.Resources.LibraryBuildNotificationHandler_AddIrts__0__distinct_CiRT_peptides_were_found__How_many_would_you_like_to_use_as_iRT_standards_,
                count)).ShowDialog<int?>(owner);
            if (cirtCount == null)
                return null;
        }
        else if (calibration.NeedsStandardChoice)
        {
            if (await new SelectIrtStandardDlg(calibration.AutoStandards).ShowDialog<IrtStandard?>(owner) is not { } chosen)
                return null;
            calibration.ChooseStandard(chosen);
        }

        if (!await PerformWork(owner, "Processing retention times",
                pwiz.Skyline.Properties.Resources.BuildPeptideSearchLibraryControl_AddIrtLibraryTable_An_error_occurred_while_processing_retention_times_,
                monitor => calibration.ProcessRetentionTimes(cirtCount, monitor)))
        {
            return null;
        }
        if (await new AddIrtPeptidesDlg(calibration.Processed).ShowDialog<AddIrtPeptidesAction?>(owner) == null)
            return null;

        bool recalibrate = calibration.CanRecalibrateStandards && await MultiButtonMsgDlg.ShowYesNo(owner, TextUtil.LineSeparate(
            pwiz.Skyline.Properties.Resources.LibraryGridViewDriver_AddToLibrary_Do_you_want_to_recalibrate_the_iRT_standard_values_relative_to_the_peptides_being_added_,
            pwiz.Skyline.Properties.Resources.LibraryGridViewDriver_AddToLibrary_This_can_improve_retention_time_alignment_under_stable_chromatographic_conditions_));
        if (!calibration.HasCalibratedPeptides)
            return null;
        if (!await PerformWork(owner, "Adding iRTs to library", "An error occurred trying to add iRTs to the library.",
                monitor => calibration.CreateIrtDb(recalibrate, monitor)))
        {
            return null;
        }
        return calibration.Standard;
    }

    /// <summary>Whether a library file has a table of iRT values.</summary>
    public static bool HasIrts(Library library)
    {
        return library is pwiz.Skyline.Model.Lib.BiblioSpecLiteLibrary { ReadStream: ConnectionId<SqliteConnection> connection } &&
               SqliteOperations.TableExists(connection.Connection, @"IrtLibrary");
    }

    // Shows what went wrong, after errorMessage when there is one, and gives false for that or when the user cancelled
    private static async Task<bool> PerformWork(Window owner, string title, string? errorMessage, Action<IProgressMonitor> work)
    {
        try
        {
            var broker = new ProgressWaitBroker(work);
            bool completed = await LongWaitDlg.PerformWork(owner, title, title, broker.PerformWork);
            if (!broker.Status.IsError)
                return completed;
            await ShowError(owner, errorMessage, broker.Status.ErrorException);
        }
        catch (Exception x)
        {
            await ShowError(owner, errorMessage, x);
        }
        return false;
    }

    private static Task ShowError(Window owner, string? errorMessage, Exception x)
    {
        return MessageDlg.Show(owner, errorMessage == null ? x.Message : TextUtil.LineSeparate(errorMessage, x.Message));
    }
}
