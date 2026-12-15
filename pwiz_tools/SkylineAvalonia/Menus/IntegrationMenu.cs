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
using Avalonia.Controls;
using Pwiz.Gui.Dialogs;
using pwiz.Common.SystemUtil;
using pwiz.Common.SystemUtil.Caching;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.Extensions;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Results.Scoring;
using pwiz.Skyline.Model.RetentionTimes.PeakImputation;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Util;
using pwiz.SkylineAvalonia.EditUI;
using SkylineResources = pwiz.Skyline.Properties.Resources;

namespace pwiz.SkylineAvalonia.Menus;

/// <summary>
/// Edit > Integration, as the Integration menu of Skyline's EditMenu: the peak of the selected peptides in the
/// selected replicate applied to the other replicates, all of them or those after it, or removed, and which
/// replicates have their peaks changed together.
/// </summary>
internal sealed class IntegrationMenu
{
    private readonly MainWindow _mainWindow;

    public IntegrationMenu(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
    }

    public MenuItem CreateMenu()
    {
        var integration = new MenuItem { Header = "Inte_gration" };
        var applyAll = new MenuItem { Header = "Apply Peak to _All" };
        applyAll.Click += (_, _) => ApplyPeak(false);
        var applySubsequent = new MenuItem { Header = "Apply Peak to _Subsequent" };
        applySubsequent.Click += (_, _) => ApplyPeak(true);
        var applyGroup = new MenuItem { Header = "Apply Peak to _Group" };
        applyGroup.Click += (_, _) => ApplyPeak(false, true);
        var groupApplyToBy = new MenuItem { Header = "_Group Apply to By" };
        integration.Items.Add(applyAll);
        integration.Items.Add(applySubsequent);
        integration.Items.Add(applyGroup);
        integration.Items.Add(groupApplyToBy);
        var removePeak = new MenuItem { Header = "_Remove Peak" };
        removePeak.Click += (_, _) => RemovePeak();
        integration.Items.Add(removePeak);
        var impute = new MenuItem { Header = "_Impute Peak Boundaries" };
        impute.Click += (_, _) => ImputePeakBoundaries();
        integration.Items.Add(impute);
        integration.Items.Add(new Separator());
        var synchronize = new MenuItem { Header = "S_ynchronize Integration...", ToggleType = MenuItemToggleType.CheckBox };
        synchronize.Click += (_, _) => ShowSynchronizedIntegrationDlg();
        integration.Items.Add(synchronize);
        // As EditMenu.EditToolStripMenuItemDropDownOpening: a peak can be applied only from a document with results,
        // and not to the subsequent replicates or a group while integration is synchronized. A group is a value of
        // the replicate value chosen under Group Apply to By, the selected replicate's.
        integration.SubmenuOpened += (_, _) =>
        {
            var document = _mainWindow.Document;
            bool hasResults = document?.Settings.HasResults ?? false;
            bool synchronized = hasResults && document!.GetSynchronizeIntegrationChromatogramSets().Any();
            applyAll.IsEnabled = removePeak.IsEnabled = synchronize.IsEnabled = hasResults;
            applySubsequent.IsEnabled = hasResults && !synchronized;
            synchronize.IsChecked = synchronized;
            var replicateValues = document == null ? Array.Empty<ReplicateValue>() : ReplicateValue.GetGroupableReplicateValues(document).ToArray();
            var groupDescription = hasResults ? GetGroupApplyToDescription(document!) : null;
            applyGroup.Header = groupDescription != null ? "Apply Peak to " + groupDescription : "Apply Peak to _Group";
            applyGroup.IsEnabled = groupDescription != null && !synchronized;
            groupApplyToBy.IsEnabled = hasResults && replicateValues.Length > 0 && !synchronized;
            groupApplyToBy.Items.Clear();
            foreach (var replicateValue in replicateValues)
            {
                var item = new MenuItem
                {
                    Header = replicateValue.Title,
                    ToggleType = MenuItemToggleType.Radio,
                    IsChecked = Settings.Default.GroupApplyToBy == replicateValue.ToPersistedString(),
                };
                item.Click += (_, _) => Settings.Default.GroupApplyToBy = replicateValue.ToPersistedString();
                groupApplyToBy.Items.Add(item);
            }
        };
        return integration;
    }

    /// <summary>
    /// As EditMenu.GetGroupApplyToDescription: the title of the replicate value chosen to group by and its value in
    /// the selected replicate, or null when none is chosen.
    /// </summary>
    private string? GetGroupApplyToDescription(SrmDocument document)
    {
        var groupBy = ReplicateValue.FromPersistedString(document.Settings, Settings.Default.GroupApplyToBy);
        if (groupBy == null)
            return null;
        object? value = null;
        int replicateIndex = _mainWindow.DocumentWindow.SelectedResultsIndex;
        var chromatograms = document.Settings.MeasuredResults.Chromatograms;
        if (replicateIndex >= 0 && replicateIndex < chromatograms.Count)
            value = groupBy.GetValue(new AnnotationCalculator(document), chromatograms[replicateIndex]);
        return groupBy.Title + ':' + value;
    }

    /// <summary>
    /// As EditMenu.ShowSynchronizedIntegrationDialog: the replicates chosen have their peaks changed together, a
    /// change of the transition settings logged as one.
    /// </summary>
    public void ShowSynchronizedIntegrationDlg()
    {
        if (_mainWindow.Document is not { Settings.HasResults: true } document)
            return;
        new SynchronizedIntegrationDlg(document).ShowDialog<SynchronizedIntegrationDlg.Choice?>(_mainWindow).ContinueWith(task =>
        {
            if (task.Result is not { } choice)
                return;
            var existing = _mainWindow.Document?.Settings.TransitionSettings.Integration;
            if (existing == null || choice.GroupByPersistedString == existing.SynchronizedIntegrationGroupBy &&
                choice.All == existing.SynchronizedIntegrationAll &&
                ArrayUtil.EqualsDeep(existing.SynchronizedIntegrationTargets, choice.Targets))
            {
                return;
            }
            string groupByText = string.IsNullOrEmpty(choice.GroupByPersistedString)
                ? SkylineResources.GroupByItem_ToString_Replicates
                : choice.GroupByPersistedString;
            try
            {
                _mainWindow.DocumentWindow.ModifyDocument(
                    "Change synchronized integration to " + groupByText + ":" + string.Join(",", choice.Targets),
                    doc => doc.ChangeSettings(doc.Settings.ChangeTransitionIntegration(integration =>
                        integration.ChangeSynchronizedIntegration(choice.GroupByPersistedString, choice.All, choice.Targets))),
                    AuditLogEntry.SettingsLogFunction);
            }
            catch (Exception e)
            {
                _ = MessageDialog.ShowAsync(_mainWindow, "Failed to change synchronized integration: " + e.Message, MainWindow.AppName);
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// As EditMenu.RemovePeak: the peaks of the selected precursor, or of each precursor of the selected peptide,
    /// removed in the selected replicate's file, and in the other replicates whose integration is synchronized with it.
    /// </summary>
    public void RemovePeak()
    {
        var documentWindow = _mainWindow.DocumentWindow;
        if (_mainWindow.Document is not { Settings.HasResults: true } document || documentWindow.SelectedPath is not { } selectedPath)
            return;
        int resultsIndex = documentWindow.SelectedResultsIndex;
        var chromatograms = document.Settings.MeasuredResults.Chromatograms;
        if (resultsIndex < 0 || resultsIndex >= chromatograms.Count)
            return;
        var chromSet = chromatograms[resultsIndex];
        var filePath = _mainWindow.ChromatogramFilePath(chromSet.Name) ?? chromSet.MSDataFilePaths.First();
        var groupPaths = new List<IdentityPath>();
        if (selectedPath.Depth >= (int)SrmDocument.Level.TransitionGroups)
            groupPaths.Add(selectedPath.GetPathTo((int)SrmDocument.Level.TransitionGroups));
        else if (selectedPath.Depth == (int)SrmDocument.Level.Molecules && document.FindNode(selectedPath) is PeptideDocNode peptide)
            groupPaths.AddRange(peptide.TransitionGroups.Select(group => new IdentityPath(selectedPath, group.Id)));
        if (groupPaths.Count == 0)
            return;
        var name = groupPaths.Count == 1
            ? AuditLogEntry.GetNodeName(document, document.FindNode(groupPaths[0]))
            : AuditLogEntry.GetNodeName(document, document.FindNode(selectedPath));
        var messageType = groupPaths.Count == 1 ? MessageType.removed_peak_from : MessageType.removed_all_peaks_from;
        try
        {
            documentWindow.ModifyDocument("Remove peak",
                doc => groupPaths.Aggregate(doc, (current, path) => MainWindow.ChangeSynchronizedPeaks(
                    current.ChangePeak(path, chromSet.Name, filePath, null, 0, 0, UserSet.TRUE, PeakIdentification.FALSE, false),
                    path, chromSet.Name, filePath, 0, 0)),
                docPair => AuditLogEntry.CreateSimpleEntry(messageType, docPair.OldDocumentType, name, chromSet.Name));
        }
        catch (Exception e)
        {
            _ = MessageDialog.ShowAsync(_mainWindow, "Failed to remove the peak: " + e.Message, MainWindow.AppName);
        }
    }

    /// <summary>
    /// As EditMenu.ApplyPeak: for each peptide selected, the peak of its selected precursor, or the one
    /// PeakMatcher picks, in the selected replicate's file applied to the other replicates, all of them or only
    /// those after it, or those whose value of the replicate value chosen under Group Apply to By is the selected
    /// replicate's. While integration is synchronized, the peak is instead given to the replicates synchronized
    /// with the selected one. One change of the document, whose audit log names the peptide changed or counts them.
    /// The work runs on another thread with its progress in the status bar.
    /// </summary>
    public void ApplyPeak(bool subsequent, bool group = false)
    {
        var documentWindow = _mainWindow.DocumentWindow;
        if (_mainWindow.Document is not { Settings.HasResults: true } document)
            return;
        int resultsIndex = documentWindow.SelectedResultsIndex;
        var chromatograms = document.Settings.MeasuredResults.Chromatograms;
        if (resultsIndex < 0 || resultsIndex >= chromatograms.Count)
            return;
        var chromSet = chromatograms[resultsIndex];
        var filePath = _mainWindow.ChromatogramFilePath(chromSet.Name) ?? chromSet.MSDataFilePaths.First();
        var resultsFile = chromSet.FindFile(filePath);
        if (resultsFile == null)
            return;
        var selectedPath = documentWindow.SelectedPath;
        IdentityPath? currentTransitionGroupPath = null;
        IdentityPath? currentPeptidePath = null;
        if (selectedPath != null && selectedPath.Depth >= (int)SrmDocument.Level.Molecules)
            currentPeptidePath = selectedPath.GetPathTo((int)SrmDocument.Level.Molecules);
        if (selectedPath != null && selectedPath.Depth >= (int)SrmDocument.Level.TransitionGroups)
            currentTransitionGroupPath = selectedPath.GetPathTo((int)SrmDocument.Level.TransitionGroups);
        var groupBy = group ? ReplicateValue.FromPersistedString(document.Settings, Settings.Default.GroupApplyToBy) : null;
        // The selected replicate's value of the grouping: the peak goes to the replicates that share it
        object? groupByValue = groupBy?.GetValue(new AnnotationCalculator(document), chromSet);
        var peptidePaths = _mainWindow.SelectedPaths
            .SelectMany(path => document.EnumeratePathsAtLevel(path, SrmDocument.Level.Molecules)).Distinct().ToList();
        if (peptidePaths.Count == 0)
            return;

        var progressMonitor = new MainWindow.StatusBarProgressMonitor(_mainWindow);
        Task.Run(() =>
        {
            var changedPaths = new List<PropertyName>();
            var progressStatus = new ProgressStatus("Applying Peak").ChangeSegments(0, peptidePaths.Count);
            var documentNew = document;
            for (int iPeptide = 0; iPeptide < peptidePaths.Count; iPeptide++)
            {
                var peptidePath = peptidePaths[iPeptide];
                progressStatus = progressStatus.ChangeSegments(iPeptide, peptidePaths.Count);
                progressMonitor.UpdateProgress(progressStatus);
                if (documentNew.FindNode(peptidePath.GetIdentity((int)SrmDocument.Level.MoleculeGroups)) is not PeptideGroupDocNode peptideGroupDocNode ||
                    peptideGroupDocNode.FindNode(peptidePath.GetIdentity((int)SrmDocument.Level.Molecules)) is not PeptideDocNode peptideDocNode)
                {
                    continue;
                }
                var auditLogProperty = PropertyName.ROOT.SubProperty(peptideGroupDocNode.AuditLogText)
                    .SubProperty(peptideDocNode.AuditLogText);
                TransitionGroupDocNode? transitionGroupDocNode = null;
                if (currentTransitionGroupPath != null && Equals(currentPeptidePath, peptidePath))
                    transitionGroupDocNode = peptideDocNode.FindNode(currentTransitionGroupPath.Child) as TransitionGroupDocNode;
                if (transitionGroupDocNode != null)
                    auditLogProperty = auditLogProperty.SubProperty(transitionGroupDocNode.AuditLogText);
                else
                    transitionGroupDocNode = PeakMatcher.PickTransitionGroup(documentNew, peptideDocNode, resultsIndex);
                if (transitionGroupDocNode == null ||
                    TransitionGroupDocNode.FindChromInfo(documentNew, transitionGroupDocNode, chromSet.Name, filePath) == null)
                {
                    continue;
                }
                if (documentNew.GetSynchronizeIntegrationChromatogramSets().Any())
                {
                    var chromInfo = TransitionGroupDocNode.FindChromInfo(documentNew, transitionGroupDocNode, chromSet.Name, filePath)!;
                    var change = new PeakBoundsChange(new IdentityPath(peptidePath, transitionGroupDocNode.TransitionGroup), null,
                        chromSet.Name, filePath, chromInfo.StartRetentionTime.GetValueOrDefault(), chromInfo.EndRetentionTime.GetValueOrDefault(), null);
                    documentNew = PeakBoundsChange.ChangePeakBounds(documentNew,
                        PeakBoundsChange.GetSynchronizedChanges(documentNew, change, null));
                }
                else
                {
                    documentNew = PeakMatcher.ApplyPeak(progressMonitor, progressStatus, documentNew, peptideGroupDocNode.PeptideGroup,
                        peptideDocNode, transitionGroupDocNode, resultsIndex, resultsFile, subsequent, groupBy, groupByValue);
                }
                if (!Equals(peptideDocNode, documentNew.FindNode(peptidePath)))
                    changedPaths.Add(auditLogProperty);
            }
            return (documentNew, changedPaths);
        }).ContinueWith(task =>
        {
            _mainWindow.ShowStatus(string.Empty);
            if (task.Exception != null)
            {
                _ = MessageDialog.ShowAsync(_mainWindow, "Failed to apply the peak: " + task.Exception.GetBaseException().Message,
                    MainWindow.AppName);
                return;
            }
            var (documentNew, changedPaths) = task.Result;
            var messageType = subsequent ? MessageType.applied_peak_subsequent : MessageType.applied_peak_all;
            var auditLogEntry = changedPaths.Count == 1
                ? AuditLogEntry.CreateSimpleEntry(messageType, documentNew.DocumentType, changedPaths[0].ToString())
                : AuditLogEntry.CreateSimpleEntry(messageType, documentNew.DocumentType, MessageArgs.Create(changedPaths.Count).Args);
            try
            {
                documentWindow.ModifyDocument("Apply picked peak", doc =>
                {
                    if (!ReferenceEquals(doc, document))
                        throw new InvalidDataException("Unexpected document change during operation.");
                    return documentNew;
                }, _ => auditLogEntry);
            }
            catch (Exception e)
            {
                _ = MessageDialog.ShowAsync(_mainWindow, "Failed to apply the peak: " + e.Message, MainWindow.AppName);
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// As Skyline's Edit > Integration > Impute Peak Boundaries: gives the selected targets the peak boundaries
    /// the document's imputation settings choose, on another thread with its progress in the status bar.
    /// </summary>
    public void ImputePeakBoundaries()
    {
        var document = _mainWindow.Document;
        if (document == null)
            return;
        if (!document.Settings.PeptideSettings.Imputation.HasImputation)
        {
            _ = MessageDialog.ShowAsync(_mainWindow, "No imputations options have been chosen for this document.",
                MainWindow.AppName);
            return;
        }
        var peptidePaths = _mainWindow.SelectedPaths
            .SelectMany(path => document.EnumeratePathsAtLevel(path, SrmDocument.Level.Molecules)).Distinct().ToList();
        if (peptidePaths.Count == 0)
            return;

        Task.Run(() =>
        {
            var productionMonitor = new ProductionMonitor(CancellationToken.None, progress =>
                Avalonia.Threading.Dispatcher.UIThread.Post(() => _mainWindow.ShowStatus(
                    string.Format(CultureInfo.CurrentCulture, "Imputing peak boundaries ({0}%)", progress))));
            return new PeakBoundaryImputer(document).ImputePeakBoundaries(document, productionMonitor, peptidePaths);
        }).ContinueWith(task =>
        {
            _mainWindow.ShowStatus(string.Empty);
            if (task.Exception != null)
            {
                _ = MessageDialog.ShowAsync(_mainWindow, "Failed to impute peak boundaries: " + task.Exception.GetBaseException().Message,
                    MainWindow.AppName);
                return;
            }
            var modifiedDocument = task.Result;
            if (modifiedDocument == null)
                return;
            try
            {
                _mainWindow.DocumentWindow.ModifyDocument("Imputed peak boundaries", doc =>
                {
                    if (!ReferenceEquals(doc, document))
                        throw new InvalidDataException("Unexpected document change during operation.");
                    return modifiedDocument.Document;
                }, _ => modifiedDocument.AuditLogEntry);
            }
            catch (Exception e)
            {
                _ = MessageDialog.ShowAsync(_mainWindow, "Failed to impute peak boundaries: " + e.Message, MainWindow.AppName);
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }
}
