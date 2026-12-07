/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2013 University of Washington - Seattle, WA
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
using pwiz.Common.DataBinding.Controls.Editor;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Databinding.Entities;

namespace pwiz.Skyline.Controls.Databinding
{
    public partial class PivotReplicateAndIsotopeLabelWidget : ViewEditorWidget
    {
        public PivotReplicateAndIsotopeLabelWidget()
        {
            InitializeComponent();
        }

        protected override void OnViewChange()
        {
            base.OnViewChange();
            var currentViewSpec = ViewInfo.ViewSpec;
            var pivotedViewSpec = IsotopeLabelPivot.PivotIsotopeLabel(currentViewSpec, true);
            var unpivotedViewSpec = IsotopeLabelPivot.PivotIsotopeLabel(currentViewSpec, false);
            if (pivotedViewSpec.Equals(unpivotedViewSpec))
            {
                cbxPivotIsotopeLabel.CheckState = CheckState.Indeterminate;
                cbxPivotIsotopeLabel.Enabled = false;
            }
            else
            {
                cbxPivotIsotopeLabel.Enabled = true;
                if (currentViewSpec.Equals(unpivotedViewSpec))
                {
                    cbxPivotIsotopeLabel.CheckState = CheckState.Unchecked;
                }
                else if (currentViewSpec.Equals(pivotedViewSpec))
                {
                    cbxPivotIsotopeLabel.CheckState = CheckState.Checked;
                }
                else
                {
                    cbxPivotIsotopeLabel.CheckState = CheckState.Indeterminate;
                }
            }

            cbxPivotReplicate.Checked = !ViewSpec.SublistId.StartsWith(SublistPaths.GetReplicateSublist(ViewInfo.ParentColumn.PropertyType));
        }

        private void cbxPivotReplicate_CheckedChanged(object sender, EventArgs e)
        {
            if (InChangeView)
            {
                return;
            }
            SetPivotReplicate(cbxPivotReplicate.Checked);
        }

        public void SetPivotReplicate(bool pivot)
        {
            if (pivot)
            {
                ViewSpec = ViewSpec.SetSublistId(PropertyPath.Root);
            }
            else
            {
                ViewSpec = ViewSpec.SetSublistId(SublistPaths.GetReplicateSublist(ViewInfo.ParentColumn.PropertyType));
            }
        }

        private void cbxPivotIsotopeLabel_CheckedChanged(object sender, EventArgs e)
        {
            if (InChangeView)
            {
                return;
            }
            SetPivotIsotopeLabel(cbxPivotIsotopeLabel.Checked);
        }

        public void SetPivotIsotopeLabel(bool pivotIsotopeLabel)
        {
            ViewSpec = IsotopeLabelPivot.PivotIsotopeLabel(ViewSpec, pivotIsotopeLabel);
        }

        #region for testing

        public static void SetPivotReplicate(ViewEditor viewEditor, bool pivotReplicate)
        {
            viewEditor.ViewEditorWidgets.OfType<PivotReplicateAndIsotopeLabelWidget>().First().SetPivotReplicate(pivotReplicate);
        }

        public static void SetPivotIsotopeLabel(ViewEditor viewEditor, bool pivotIsotopeLabel)
        {
            viewEditor.ViewEditorWidgets.OfType<PivotReplicateAndIsotopeLabelWidget>().First().SetPivotIsotopeLabel(pivotIsotopeLabel);
        }
        #endregion
    }
}
