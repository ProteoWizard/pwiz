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
using System.Windows.Forms;
using pwiz.Common.Collections;
using pwiz.Common.DataBinding;
using pwiz.Skyline.Controls.SeqNode;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding.Entities;
using Peptide = pwiz.Skyline.Model.Databinding.Entities.Peptide;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.RetentionTimes.PeakImputation;
using pwiz.Skyline.Util;

namespace pwiz.Skyline.Controls.Databinding
{
    /// <summary>
    /// Shows the picked, imputed and current peak in every replicate of the molecule selected in the
    /// Targets tree. The buttons change the peaks of the selected replicates, or impute the peaks of
    /// every other replicate from the peak in the current row.
    /// </summary>
    public class PeakImputationReplicatesForm : PeakImputationFormBase
    {
        private SequenceTree _sequenceTree;
        private IdentityPath _peptidePath;

        public PeakImputationReplicatesForm(SkylineWindow skylineWindow) : base(skylineWindow,
            typeof(PeakImputationResult), GetDefaultViewSpec())
        {
            Text = TabText = DatabindingResources.PeakImputationReplicatesForm_Peak_Imputation_Replicates;
            ImputeFromReplicateButton = AddButton(
                DatabindingResources.PeakImputationReplicatesForm_Impute_From_This_Replicate,
                DatabindingResources.PeakImputationReplicatesForm_Impute_From_This_Replicate_ToolTip,
                ImputeFromCurrentRow);
        }

        public Button ImputeFromReplicateButton { get; }

        public override void ChoosePeaks(PeakImputationChoice choice)
        {
            var selectedRows = GetSelectedRows<PeakImputationResult>();
            if (_peptidePath == null || selectedRows.Count == 0)
            {
                return;
            }

            var selectedFiles = selectedRows.Select(row => GetFileKey(row.GetReplicatePeakImputation())).ToHashSet();
            PeakImputationActions.ChoosePeaks(SkylineWindow, new[] { _peptidePath },
                replicatePeak => selectedFiles.Contains(GetFileKey(replicatePeak)), choice);
        }

        /// <summary>
        /// Uses the current peak in the row with the current cell as the exemplary peak, and imputes the
        /// peaks of every other replicate from it.
        /// </summary>
        public void ImputeFromCurrentRow()
        {
            var rowIndex = DataGridView.CurrentCellAddress.Y;
            if (_peptidePath == null || rowIndex < 0 || rowIndex >= BindingListSource.Count)
            {
                return;
            }

            var replicatePeak = ((BindingListSource[rowIndex] as RowItem)?.Value as PeakImputationResult)
                ?.GetReplicatePeakImputation();
            if (replicatePeak == null)
            {
                return;
            }

            PeakImputationActions.ImputeFromFile(SkylineWindow, new[] { _peptidePath },
                replicatePeak.ReplicateIndex, replicatePeak.FilePath);
        }

        protected override IEnumerable<object> GetRows()
        {
            _peptidePath = SkylineWindow.SequenceTree?.GetNodeOfType<PeptideTreeNode>()?.Path;
            if (_peptidePath == null)
            {
                return Enumerable.Empty<object>();
            }

            var peptide = new Peptide(DataSchema, _peptidePath);
            var peptideDocNode = DataSchema.Document.FindNode(_peptidePath) as PeptideDocNode;
            return ReplicatePeakImputation.GetReplicatePeakImputations(DataSchema.PeakBoundaryImputer, peptideDocNode)
                .Select(replicatePeak => new PeakImputationResult(peptide, replicatePeak));
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            SetSequenceTree(SkylineWindow.SequenceTree);
            base.OnHandleCreated(e);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            SetSequenceTree(null);
            base.OnHandleDestroyed(e);
        }

        protected override void OnDocumentChanged()
        {
            SetSequenceTree(SkylineWindow.SequenceTree);
            base.OnDocumentChanged();
        }

        private void SetSequenceTree(SequenceTree sequenceTree)
        {
            if (ReferenceEquals(_sequenceTree, sequenceTree))
            {
                return;
            }
            if (_sequenceTree != null)
            {
                _sequenceTree.AfterSelect -= SequenceTreeOnAfterSelect;
            }
            _sequenceTree = sequenceTree;
            if (_sequenceTree != null)
            {
                _sequenceTree.AfterSelect += SequenceTreeOnAfterSelect;
            }
        }

        private void SequenceTreeOnAfterSelect(object sender, TreeViewEventArgs e)
        {
            QueueUpdateRows();
        }

        private static Tuple<int, ReferenceValue<ChromFileInfoId>> GetFileKey(ReplicatePeakImputation replicatePeak)
        {
            return Tuple.Create(replicatePeak.ReplicateIndex, ReferenceValue.Of(replicatePeak.ChromFileInfo.FileId));
        }

        private static ViewSpec GetDefaultViewSpec()
        {
            var root = PropertyPath.Root;
            var pickedPeak = root.Property(nameof(PeakImputationResult.PickedPeak));
            var imputedPeak = root.Property(nameof(PeakImputationResult.ImputedPeak));
            var currentPeak = root.Property(nameof(PeakImputationResult.CurrentPeak));
            return new ViewSpec().SetName(DatabindingResources.PeakImputationReplicatesForm_Peak_Imputation_Replicates)
                .SetColumns(new[]
                {
                    new ColumnSpec(root.Property(nameof(PeakImputationResult.Replicate))),
                    new ColumnSpec(root.Property(nameof(PeakImputationResult.ImputationStatus))),
                    new ColumnSpec(root.Property(nameof(PeakImputationResult.Exemplary))),
                    new ColumnSpec(pickedPeak.Property(nameof(ScoredPeakValue.StartTime))),
                    new ColumnSpec(pickedPeak.Property(nameof(ScoredPeakValue.EndTime))),
                    new ColumnSpec(pickedPeak.Property(nameof(ScoredPeakValue.Score))),
                    new ColumnSpec(root.Property(nameof(PeakImputationResult.PickedPeakAcceptable))),
                    new ColumnSpec(imputedPeak.Property(nameof(PrecursorResult.ImputedPeakBounds.StartTime))),
                    new ColumnSpec(imputedPeak.Property(nameof(PrecursorResult.ImputedPeakBounds.EndTime))),
                    new ColumnSpec(currentPeak.Property(nameof(PrecursorResult.ImputedPeakBounds.StartTime))),
                    new ColumnSpec(currentPeak.Property(nameof(PrecursorResult.ImputedPeakBounds.EndTime))),
                    new ColumnSpec(root.Property(nameof(PeakImputationResult.ImputationWarning))),
                });
        }
    }
}
