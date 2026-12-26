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

using System.Globalization;
using Pwiz.Gui.Dialogs;
using pwiz.Common.SystemUtil;
using pwiz.Skyline;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// The offers Skyline makes for an imported transition list that is an assay library: to add its iRT values to the
/// document's iRT calculator, creating one if there is none, as SkylineWindow.ImportMassListIrts does, and to create a
/// spectral library of its intensities, as SkylineWindow.ImportMassListIntensities does. UI thread only.
/// </summary>
internal sealed class MassListLibraryImport
{
    private readonly MainWindow _mainWindow;
    private readonly TransitionListImport _import;
    private readonly List<SpectrumMzInfo> _librarySpectra;
    private RetentionTimeRegression? _retentionTime;
    private BiblioSpecLiteSpec? _librarySpec;

    public MassListLibraryImport(MainWindow mainWindow, TransitionListImport import, SrmDocument document)
    {
        _mainWindow = mainWindow;
        _import = import;
        _librarySpectra = import.LibrarySpectra.ToList();
        Document = document;
    }

    /// <summary>The document with the transition list's targets, and what the user accepted added to its settings.</summary>
    public SrmDocument Document { get; private set; }

    /// <summary>True when a library was made of the intensities.</summary>
    public bool IsLibraryCreated => _librarySpec != null;

    /// <summary>Makes the offers the transition list calls for. False when the user cancels the import at one.</summary>
    public async Task<bool> OfferAsync()
    {
        return await OfferIrtsAsync() && await OfferLibraryAsync();
    }

    /// <summary>Adds the calculator and the library to the user's settings lists, once the document has them.</summary>
    public void UpdateSettingsLists()
    {
        if (_retentionTime != null)
        {
            Settings.Default.RetentionTimeList = Settings.Default.RetentionTimeList.ChangeAdd(_retentionTime);
            Settings.Default.RTScoreCalculatorList = Settings.Default.RTScoreCalculatorList.ChangeAdd(_retentionTime.Calculator);
        }
        if (_librarySpec != null)
            Settings.Default.SpectralLibraryList = Settings.Default.SpectralLibraryList.ChangeInsert(0, _librarySpec);
    }

    private async Task<bool> OfferIrtsAsync()
    {
        var calcIrt = Document.Settings.PeptideSettings.Prediction.RetentionTime?.Calculator as RCalcIrt;
        // Peptides the calculator has already, with the same values, are not added
        var dbIrtPeptides = ImportAssayLibraryHelper.GetUnscoredIrtPeptides(
            _import.IrtPeptides.Select(rt => new DbIrtPeptide(rt.PeptideSequence, rt.RetentionTime, false, TimeSource.scan)), calcIrt);
        if (dbIrtPeptides.Count == 0)
            return true;

        var answer = await MultiButtonMsgDlg.ShowYesNoCancel(_mainWindow,
            calcIrt == null
                ? Resources.SkylineWindow_ImportMassList_The_transition_list_appears_to_contain_iRT_values__but_the_document_does_not_have_an_iRT_calculator___Create_a_new_calculator_and_add_these_iRT_values_
                : Resources.SkylineWindow_ImportMassList_The_transition_list_appears_to_contain_iRT_library_values___Add_these_iRT_values_to_the_iRT_calculator_,
            calcIrt == null ? SkylineResources.SkylineWindow_ImportMassList__Create___ : SkylineResources.SkylineWindow_Add,
            SkylineResources.SkylineWindow_ImportMassList__Skip);
        if (answer != MessageResult.Yes)
            return answer == MessageResult.No;

        var document = Document;
        if (calcIrt == null)
        {
            var dlg = new CreateIrtCalculatorDlg(document, _mainWindow.ModeUI, _import.PeptideGroups)
            {
                FileDialogs = _mainWindow.FileDialogs
            };
            if (await dlg.ShowDialog<CreatedIrtCalculator?>(_mainWindow) is not { } created)
                return false;
            document = created.Document;
            calcIrt = (RCalcIrt)document.Settings.PeptideSettings.Prediction.RetentionTime.Calculator;
            _librarySpectra.AddRange(created.LibrarySpectra);
            dbIrtPeptides.AddRange(created.IrtPeptides);
            if (created.ProteinStandards is { } standards)
                dbIrtPeptides.ForEach(peptide => peptide.Standard = standards.Contains(peptide.ModifiedTarget));
        }

        dbIrtPeptides = DbIrtPeptide.MakeUnique(dbIrtPeptides);
        var oldPeptides = File.Exists(calcIrt.DatabasePath)
            ? IrtDb.GetIrtDb(calcIrt.DatabasePath).ReadPeptides().ToList()
            : new List<DbIrtPeptide>();
        DbIrtPeptide.FindNonConflicts(oldPeptides, dbIrtPeptides, null, out var conflicts);
        bool overwriteExisting = false;
        if (conflicts.Any())
        {
            answer = await MultiButtonMsgDlg.ShowYesNoCancel(_mainWindow, TextUtil.LineSeparate(
                    string.Format(CultureInfo.CurrentCulture,
                        Resources.SkylineWindow_ImportMassList_The_iRT_calculator_already_contains__0__of_the_imported_peptides_, conflicts.Count),
                    conflicts.Count == 1
                        ? Resources.SkylineWindow_ImportMassList_Keep_the_existing_iRT_value_or_overwrite_with_the_imported_value_
                        : SkylineResources.SkylineWindow_ImportMassList_Keep_the_existing_iRT_values_or_overwrite_with_imported_values_),
                SkylineResources.SkylineWindow_ImportMassList__Keep, SkylineResources.SkylineWindow_ImportMassList__Overwrite);
            if (answer == MessageResult.Cancel)
                return false;
            overwriteExisting = answer == MessageResult.No;
        }
        document = await PerformWorkAsync(progressMonitor => document.AddIrtPeptides(dbIrtPeptides, overwriteExisting, progressMonitor));
        if (document == null)
            return false;
        Document = document;
        _retentionTime = document.Settings.PeptideSettings.Prediction.RetentionTime;
        return true;
    }

    private async Task<bool> OfferLibraryAsync()
    {
        if (_librarySpectra.Count == 0)
            return true;
        var answer = await MultiButtonMsgDlg.ShowYesNoCancel(_mainWindow,
            Resources.SkylineWindow_ImportMassList_The_transition_list_appears_to_contain_spectral_library_intensities___Create_a_document_library_from_these_intensities_,
            SkylineResources.SkylineWindow_ImportMassList__Create___, SkylineResources.SkylineWindow_ImportMassList__Skip);
        if (answer != MessageResult.Yes)
            return answer == MessageResult.No;

        // The library is named for the document, so the document must have a name
        if (_mainWindow.DocumentFilePath == null &&
            (!await MultiButtonMsgDlg.ShowOkCancel(_mainWindow,
                 SkylineResources.SkylineWindow_ImportMassList_You_must_save_the_Skyline_document_in_order_to_create_a_spectral_library_from_a_transition_list_) ||
             !await _mainWindow.SaveAsAsync()))
        {
            return false;
        }

        var assayLibrary = new DocumentAssayLibrary(_mainWindow.DocumentFilePath);
        int indexOldLibrary = assayLibrary.IndexInDocument(Document);
        bool libraryExists = File.Exists(assayLibrary.FilePath);
        if (libraryExists && indexOldLibrary == -1)
        {
            answer = await MultiButtonMsgDlg.ShowYesNoCancel(_mainWindow, string.Format(CultureInfo.CurrentCulture,
                    Resources.SkylineWindow_ImportMassList_There_is_an_existing_library_with_the_same_name__0__as_the_document_library_to_be_created___Overwrite_this_library_or_skip_import_of_library_intensities_,
                    assayLibrary.Name),
                SkylineResources.SkylineWindow_ImportMassList__Overwrite, SkylineResources.SkylineWindow_ImportMassList__Skip);
            if (answer != MessageResult.Yes)
                return answer == MessageResult.No;
        }
        BiblioSpecLiteSpec? librarySpec = null;
        var document = await PerformWorkAsync(progressMonitor =>
        {
            var spectra = assayLibrary.MergeSpectra(Document, _librarySpectra);
            if (libraryExists)
                assayLibrary.Delete();
            return assayLibrary.Create(Document, spectra, indexOldLibrary, progressMonitor, out librarySpec, out _);
        });
        if (document == null)
            return false;
        Document = document;
        _librarySpec = librarySpec;
        return true;
    }

    // Changes the document on another thread, with the progress in the status bar. Null, with the error shown, when it fails.
    private async Task<SrmDocument?> PerformWorkAsync(Func<IProgressMonitor, SrmDocument?> work)
    {
        try
        {
            return await Task.Run(() => work(new MainWindow.StatusBarProgressMonitor(_mainWindow)));
        }
        catch (Exception e)
        {
            await MessageDialog.ShowAsync(_mainWindow, e.Message, MainWindow.AppName);
            return null;
        }
        finally
        {
            _mainWindow.ShowStatus(string.Empty);
        }
    }
}
