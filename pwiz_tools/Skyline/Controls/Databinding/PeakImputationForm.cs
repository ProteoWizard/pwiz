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

using System.Collections.Generic;
using System.Linq;
using pwiz.Common.DataBinding;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding.Entities;
using Peptide = pwiz.Skyline.Model.Databinding.Entities.Peptide;
using pwiz.Skyline.Model.RetentionTimes.PeakImputation;
using pwiz.Skyline.Util;

namespace pwiz.Skyline.Controls.Databinding
{
    /// <summary>
    /// Shows every molecule in the document with its exemplary peak and how many of its peaks are picked,
    /// imputed, set by the user or missing. The buttons change all of the peaks of the selected molecules.
    /// </summary>
    public class PeakImputationForm : PeakImputationFormBase
    {
        public PeakImputationForm(SkylineWindow skylineWindow) : base(skylineWindow, typeof(MoleculePeakImputation),
            GetDefaultViewSpec())
        {
            Text = TabText = DatabindingResources.PeakImputationForm_Peak_Imputation;
        }

        public override void ChoosePeaks(PeakImputationChoice choice)
        {
            var peptidePaths = GetSelectedRows<MoleculePeakImputation>()
                .Select(row => row.Peptide.IdentityPath).ToList();
            PeakImputationActions.ChoosePeaks(SkylineWindow, peptidePaths, replicatePeak => true, choice);
        }

        protected override IEnumerable<object> GetRows()
        {
            var document = DataSchema.Document;
            if (!document.Settings.HasResults)
            {
                return Enumerable.Empty<object>();
            }

            return document.GetMoleculeGroupPairs()
                .Where(pair => pair.NodeMolecule.HasResults)
                .Select(pair => new MoleculePeakImputation(new Peptide(DataSchema,
                    new IdentityPath(pair.NodeMoleculeGroup.PeptideGroup, pair.NodeMolecule.Peptide))));
        }

        private static ViewSpec GetDefaultViewSpec()
        {
            var root = PropertyPath.Root;
            var exemplaryPeak = root.Property(nameof(MoleculePeakImputation.ExemplaryPeak));
            return new ViewSpec().SetName(DatabindingResources.PeakImputationForm_Peak_Imputation).SetColumns(new[]
            {
                new ColumnSpec(root.Property(nameof(MoleculePeakImputation.Peptide))),
                new ColumnSpec(exemplaryPeak.Property(nameof(SourcedPeakValue.ReplicateName))),
                new ColumnSpec(exemplaryPeak.Property(nameof(SourcedPeakValue.LibraryName))),
                new ColumnSpec(exemplaryPeak.Property(nameof(SourcedPeakValue.StartTime))),
                new ColumnSpec(exemplaryPeak.Property(nameof(SourcedPeakValue.EndTime))),
                new ColumnSpec(exemplaryPeak.Property(nameof(SourcedPeakValue.Score))),
                new ColumnSpec(root.Property(nameof(MoleculePeakImputation.PickedPeakCount))),
                new ColumnSpec(root.Property(nameof(MoleculePeakImputation.ImputedPeakCount))),
                new ColumnSpec(root.Property(nameof(MoleculePeakImputation.UserSetPeakCount))),
                new ColumnSpec(root.Property(nameof(MoleculePeakImputation.MissingPeakCount))),
                new ColumnSpec(root.Property(nameof(MoleculePeakImputation.UnacceptablePickedPeakCount))),
                new ColumnSpec(root.Property(nameof(MoleculePeakImputation.ImputationWarning))),
            });
        }
    }
}
