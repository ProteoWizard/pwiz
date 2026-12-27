/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2018 University of Washington - Seattle, WA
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
using System.Windows.Forms;
using pwiz.Common.DataBinding.Controls;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Databinding.Entities;

namespace pwiz.Skyline.Controls.Databinding.RowActions
{
    public abstract class DeleteNodesAction : RowAction
    {
        public static readonly DeleteNodesAction Transitions = new DeleteTransitions();
        public static readonly DeleteNodesAction Precursors = new DeletePrecursors();
        public static readonly DeleteNodesAction Peptides = new DeletePeptides();
        public static readonly DeleteNodesAction Proteins = new DeleteProteins();

        public static IEnumerable<DeleteNodesAction> All
        {
            get
            {
                yield return Proteins;
                yield return Peptides;
                yield return Precursors;
                yield return Transitions;
            }
        }


        public abstract IEnumerable<SkylineDocNode> GetSelectedNodes(BoundDataGridView dataGridView);

        public override ToolStripMenuItem CreateMenuItem(SrmDocument.DOCUMENT_TYPE docType, BoundDataGridView dataGridView)
        {
            var menuItem = new ToolStripMenuItem(GetMenuItemText(docType), null, (sender, args) => DeleteNodes(dataGridView));
            if (!GetSelectedNodes(dataGridView).Any())
            {
                menuItem.Enabled = false;
            }

            return menuItem;
        }

        protected void DeleteNodes(BoundDataGridView dataGridView)
        {
            DeleteSkylineDocNodes(GetSkylineWindow(dataGridView), dataGridView, GetSelectedNodes(dataGridView));
        }

        class DeleteTransitions : DeleteNodesAction
        {
            public override string GetMenuItemText(SrmDocument.DOCUMENT_TYPE docType)
            {
                return RowActionsResources.DeleteTransitions_MenuItemText_Delete_Transitions___;
            }
            public override IEnumerable<SkylineDocNode> GetSelectedNodes(BoundDataGridView dataGridView)
            {
                var rowItemValues = dataGridView.GetRowItemValues(typeof(Model.Databinding.Entities.Transition));
                foreach (var rowItem in dataGridView.GetSelectedRowItems())
                {
                    foreach (var transition in rowItemValues.GetRowValues(rowItem).Cast<Model.Databinding.Entities.Transition>())
                    {
                        yield return transition;
                    }
                }
            }
        }

        class DeletePrecursors : DeleteNodesAction
        {
            public override string GetMenuItemText(SrmDocument.DOCUMENT_TYPE docType)
            {
                return RowActionsResources.DeletePrecursors_MenuItemText_Delete_Precursors___;
            }
            public override IEnumerable<SkylineDocNode> GetSelectedNodes(BoundDataGridView dataGridView)
            {
                var rowItemValues = dataGridView.GetRowItemValues(typeof(Precursor));
                foreach (var rowItem in dataGridView.GetSelectedRowItems())
                {
                    foreach (var precursor in rowItemValues.GetRowValues(rowItem).Cast<Precursor>())
                    {
                        yield return precursor;
                    }
                }

                foreach (var transition in Transitions.GetSelectedNodes(dataGridView))
                {
                    yield return ((Model.Databinding.Entities.Transition) transition).Precursor;
                }
            }
        }

        class DeletePeptides : DeleteNodesAction
        {
            public override string GetMenuItemText(SrmDocument.DOCUMENT_TYPE docType)
            {
                return docType == SrmDocument.DOCUMENT_TYPE.proteomic
                    ? RowActionsResources.DeletePeptides_MenuItemText_Delete_Peptides___
                    : RowActionsResources.DeletePeptides_GetMenuItemText_Delete_Molecules___;
            }
            public override IEnumerable<SkylineDocNode> GetSelectedNodes(BoundDataGridView dataGridView)
            {
                var rowItemValues = dataGridView.GetRowItemValues(typeof(Model.Databinding.Entities.Peptide));
                foreach (var rowItem in dataGridView.GetSelectedRowItems())
                {
                    foreach (var precursor in rowItemValues.GetRowValues(rowItem).Cast<Model.Databinding.Entities.Peptide>())
                    {
                        yield return precursor;
                    }
                }

                foreach (var precursor in Precursors.GetSelectedNodes(dataGridView))
                {
                    yield return ((Precursor)precursor).Peptide;
                }
            }
        }
        class DeleteProteins : DeleteNodesAction
        {
            public override string GetMenuItemText(SrmDocument.DOCUMENT_TYPE docType)
            {
                return docType == SrmDocument.DOCUMENT_TYPE.proteomic
                    ? RowActionsResources.DeleteProteins_MenuItemText_Delete_Proteins___
                    : RowActionsResources.DeleteProteins_MenuItemText_Delete_Molecule_Lists___;
            }

            public override IEnumerable<SkylineDocNode> GetSelectedNodes(BoundDataGridView dataGridView)
            {
                var rowItemValues = dataGridView.GetRowItemValues(typeof(Protein));
                foreach (var rowItem in dataGridView.GetSelectedRowItems())
                {
                    foreach (var protein in rowItemValues.GetRowValues(rowItem).Cast<Protein>())
                    {
                        yield return protein;
                    }
                }

                foreach (var peptide in Peptides.GetSelectedNodes(dataGridView))
                {
                    yield return ((Model.Databinding.Entities.Peptide)peptide).Protein;
                }
            }
        }

        public static void DeleteSkylineDocNodes(SkylineWindow skylineWindow, BoundDataGridView dataGridView, IEnumerable<SkylineDocNode> docNodesToDelete)
        {
            var deleter = new DocNodeDeleter(docNodesToDelete);
            if (deleter.DocNodes.Count == 0)
            {
                return;
            }

            var owner = FormUtil.FindTopLevelOwner(dataGridView);
            if (MultiButtonMsgDlg.Show(owner, deleter.ConfirmationMessage, MultiButtonMsgDlg.BUTTON_OK) != DialogResult.OK)
            {
                return;
            }
            deleter.Delete(skylineWindow, RowActionsResources.SkylineViewContext_DeleteDocNodes_Delete_items);
        }

        public static void DeleteIdentityPaths(SkylineWindow skylineWindow, HashSet<IdentityPath> identityPaths)
        {
            DocNodeDeleter.DeleteIdentityPaths(skylineWindow, RowActionsResources.SkylineViewContext_DeleteDocNodes_Delete_items, identityPaths);
        }
    }
}
