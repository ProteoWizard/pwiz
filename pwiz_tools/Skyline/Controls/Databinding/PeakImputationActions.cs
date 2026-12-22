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

using System;
using System.Collections.Generic;
using System.Linq;
using pwiz.Common.SystemUtil;
using pwiz.CommonMsData;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.RetentionTimes.PeakImputation;
using pwiz.Skyline.Util;

namespace pwiz.Skyline.Controls.Databinding
{
    /// <summary>
    /// Changes peak boundaries in the document in the Skyline window, using <see cref="PeakImputationEditor"/>,
    /// with a progress dialog and an audit log entry.
    /// </summary>
    public static class PeakImputationActions
    {
        /// <summary>
        /// For each molecule, changes the peaks in the data files that the filter accepts to the peak
        /// that the choice names. The filter is given the molecule's identity path and the data file.
        /// </summary>
        public static void ChoosePeaks(SkylineWindow skylineWindow, IList<IdentityPath> peptidePaths,
            Func<IdentityPath, ReplicatePeakImputation, bool> fileFilter, PeakImputationChoice choice)
        {
            MessageType singular, plural;
            string description;
            switch (choice)
            {
                case PeakImputationChoice.picked:
                    singular = MessageType.used_picked_peaks;
                    plural = MessageType.used_picked_peaks_peptides;
                    description = DatabindingResources.PeakImputationActions_ChoosePeaks_Use_picked_peaks;
                    break;
                case PeakImputationChoice.imputed:
                    singular = MessageType.used_imputed_peaks;
                    plural = MessageType.used_imputed_peaks_peptides;
                    description = DatabindingResources.PeakImputationActions_ChoosePeaks_Use_imputed_peaks;
                    break;
                default:
                    singular = MessageType.used_automatic_peaks;
                    plural = MessageType.used_automatic_peaks_peptides;
                    description = DatabindingResources.PeakImputationActions_ChoosePeaks_Use_automatic_peak_imputation;
                    break;
            }

            ModifyPeaks(skylineWindow, peptidePaths, (editor, peptidePath) =>
                    editor.ChoosePeaks(peptidePath, replicatePeak => fileFilter(peptidePath, replicatePeak), choice),
                description,
                (document, changedPeptides) => AuditLogEntry.CreateCountChangeEntry(singular, plural,
                    document.DocumentType, changedPeptides));
        }

        /// <summary>
        /// For each molecule, uses its current peak in one data file as the exemplary peak and imputes
        /// the peak boundaries in every other data file from it.
        /// </summary>
        public static void ImputeFromFile(SkylineWindow skylineWindow, IList<IdentityPath> peptidePaths,
            int replicateIndex, MsDataFileUri filePath)
        {
            // The audit log names the replicate whose peak was used, so that a different exemplary peak
            // chosen by the user can be traced
            var replicateName = skylineWindow.DocumentUI.MeasuredResults.Chromatograms[replicateIndex].Name;
            ModifyPeaks(skylineWindow, peptidePaths,
                (editor, peptidePath) => editor.ImputeFromFile(peptidePath, replicateIndex, filePath),
                DatabindingResources.PeakImputationActions_ImputeFromFile_Impute_peak_boundaries,
                (document, changedPeptides) => AuditLogEntry.CreateCountChangeEntry(
                    MessageType.imputed_boundaries_from_replicate, MessageType.imputed_boundaries_peptides_from_replicate,
                    document.DocumentType, changedPeptides, peptide => MessageArgs.Create(peptide, replicateName),
                    MessageArgs.Create(changedPeptides.Count, replicateName)));
        }

        /// <summary>
        /// Returns the identity paths of the molecules in the selection, without duplicates.
        /// </summary>
        public static IList<IdentityPath> GetPeptidePaths(SrmDocument document, IEnumerable<IdentityPath> selectedPaths)
        {
            return selectedPaths.SelectMany(path => document.EnumeratePathsAtLevel(path, SrmDocument.Level.Molecules))
                .Distinct().ToList();
        }

        private static void ModifyPeaks(SkylineWindow skylineWindow, IList<IdentityPath> peptidePaths,
            Func<PeakImputationEditor, IdentityPath, bool> changePeptide, string description,
            Func<SrmDocument, IList<string>, AuditLogEntry> createAuditLogEntry)
        {
            if (peptidePaths.Count == 0)
            {
                return;
            }

            try
            {
                lock (skylineWindow.GetDocumentChangeLock())
                {
                    var originalDocument = skylineWindow.DocumentUI;
                    var changedPeptides = new List<string>();
                    SrmDocument newDocument = null;
                    using var longWait = new LongWaitDlg(skylineWindow);
                    longWait.Text = description;
                    longWait.PerformWork(skylineWindow, 1000, broker =>
                    {
                        var editor = new PeakImputationEditor(originalDocument);
                        for (int i = 0; i < peptidePaths.Count; i++)
                        {
                            broker.CancellationToken.ThrowIfCancellationRequested();
                            broker.ProgressValue = i * 100 / peptidePaths.Count;
                            if (changePeptide(editor, peptidePaths[i]))
                            {
                                changedPeptides.Add(GetAuditLogText(originalDocument, peptidePaths[i]));
                            }
                        }

                        if (changedPeptides.Count > 0)
                        {
                            newDocument = editor.GetModifiedDocument(broker.CancellationToken);
                        }
                    });
                    if (longWait.IsCanceled || newDocument == null)
                    {
                        return;
                    }

                    var auditLogEntry = createAuditLogEntry(originalDocument, changedPeptides);
                    skylineWindow.ModifyDocument(description, DocumentModifier.FromResult(originalDocument,
                        new ModifiedDocument(newDocument).ChangeAuditLogEntry(auditLogEntry)));
                }
            }
            catch (Exception e)
            {
                ExceptionUtil.DisplayOrReportException(skylineWindow, e);
            }
        }

        private static string GetAuditLogText(SrmDocument document, IdentityPath peptidePath)
        {
            return PropertyName.ROOT.SubProperty(document.FindNode(peptidePath.GetIdentity(0)).AuditLogText)
                .SubProperty(document.FindNode(peptidePath).AuditLogText).ToString();
        }
    }
}
