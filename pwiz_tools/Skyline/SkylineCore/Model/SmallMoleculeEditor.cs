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

using System.Linq;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model
{
    /// <summary>
    /// Adds small molecules, their precursors and their transitions to a document, and changes the ones it has.
    /// </summary>
    public static class SmallMoleculeEditor
    {
        /// <summary>Adds a molecule with one precursor to the molecule list at <paramref name="groupPath"/>.</summary>
        public static SrmDocument AddMolecule(SrmDocument document, IdentityPath groupPath, CustomMolecule molecule,
            Adduct adduct, IsotopeLabelType labelType, ExplicitRetentionTimeInfo explicitRetentionTime,
            ExplicitTransitionGroupValues explicitValues)
        {
            // If ion was described as having an adduct, leave that off for the parent "peptide" molecular formula
            var peptide = new Peptide(molecule);
            var tranGroup = new TransitionGroup(peptide, adduct, labelType, true, null);
            var nodeGroup = CreatePrecursor(document, tranGroup, explicitValues);
            var nodePep = new PeptideDocNode(peptide, document.Settings, null, null, explicitRetentionTime,
                new[] { nodeGroup }, true);
            return (SrmDocument)document.Add(groupPath, nodePep);
        }

        /// <summary>The precursor of the molecule of <paramref name="tranGroup"/>, without transitions.</summary>
        public static TransitionGroupDocNode CreatePrecursor(SrmDocument document, TransitionGroup tranGroup,
            ExplicitTransitionGroupValues explicitValues)
        {
            // CONSIDER(bspratt):
            // You might want to prepopulate one or more precursor transitions, if full scan MS1 "Isotope peaks include"=="count" 
            // (in which case you'd want more than one), or Transition Settings ion types filter includes "p"
            return new TransitionGroupDocNode(tranGroup, Annotations.EMPTY, document.Settings, null, null,
                explicitValues, null, new TransitionDocNode[0], true);
        }

        /// <summary>Adds a product ion to the precursor <paramref name="nodeGroup"/> at <paramref name="groupPath"/>.</summary>
        public static SrmDocument AddTransition(SrmDocument document, IdentityPath groupPath,
            TransitionGroupDocNode nodeGroup, CustomMolecule molecule, Adduct adduct, ExplicitTransitionValues explicitValues)
        {
            // Okay to use TransitionGroup identity object, if it has been removed from the 
            // tree, then the Add below with the path will throw
            var transition = new Transition(nodeGroup.TransitionGroup, adduct, null, molecule);
            var massType = document.Settings.TransitionSettings.Prediction.FragmentMassType;
            var mass = transition.CustomIon.GetMass(massType);
            var nodeTran = new TransitionDocNode(transition, null, mass, TransitionDocNode.TransitionQuantInfo.DEFAULT,
                explicitValues);
            return (SrmDocument)document.Add(groupPath, nodeTran);
        }

        /// <summary>Changes the molecule <paramref name="nodePep"/> at <paramref name="path"/>.</summary>
        public static SrmDocument ModifyMolecule(SrmDocument document, IdentityPath path, PeptideDocNode nodePep,
            CustomMolecule molecule, ExplicitRetentionTimeInfo explicitRetentionTime)
        {
            // If we didn't change the custom molecule's formula and/or mass, the ID should be unchanged and we can just change any needed transition info.
            // But if custom molecule has changed then we can't "Replace", since newNode has a different identity and isn't in the document.  We have to 
            // insert and delete instead.  
            var newNode = nodePep.ChangeCustomIonValues(document.Settings, molecule, explicitRetentionTime);
            if (document.Settings.HasResults)
            {
                // If the document has results, remember the original name of the molecule so the chromatograms do not get orphaned
                newNode = newNode.RememberOriginalTarget(nodePep);
            }
            // Nothing to do if the node is not changing
            if (Equals(nodePep, newNode))
                return document;

            if (nodePep.Peptide.Equals(newNode.Peptide))
                return (SrmDocument)document.ReplaceChild(path.Parent, newNode);

            // We don't want the tree selection to change, so note this as a replacement.
            var newDoc = (SrmDocument)document.Insert(path, newNode.ChangeReplacedId(nodePep.Id));
            return (SrmDocument)newDoc.RemoveChild(path.Parent, nodePep);
        }

        /// <summary>Changes the precursor <paramref name="nodeGroup"/> at <paramref name="path"/>.</summary>
        public static SrmDocument ModifyPrecursor(SrmDocument document, IdentityPath path, TransitionGroupDocNode nodeGroup,
            Adduct adduct, IsotopeLabelType labelType, ExplicitTransitionGroupValues explicitValues)
        {
            var newTransGroup = new TransitionGroup(nodeGroup.Peptide, adduct, labelType);
            if (!Equals(newTransGroup, nodeGroup.Id))
            {
                // ID Changes impact all children, because IDs have back pointers to their parents.
                // User altered some identity item so we have to insert a copy of the tree from here down, and delete  
                var newGroup = nodeGroup.UpdateSmallMoleculeTransitionGroup(nodeGroup.Peptide, newTransGroup, document.Settings);
                var newDoc = (SrmDocument)document.Insert(path, newGroup);
                return (SrmDocument)newDoc.RemoveChild(path.Parent, nodeGroup);
            }

            var newNode = new TransitionGroupDocNode(nodeGroup.TransitionGroup, nodeGroup.Annotations, document.Settings,
                null, null, explicitValues, nodeGroup.Results, nodeGroup.Children.Cast<TransitionDocNode>().ToArray(),
                nodeGroup.AutoManageChildren);
            if (Equals(newNode, nodeGroup))
                return document;
            return (SrmDocument)document.ReplaceChild(path.Parent, newNode);
        }

        /// <summary>Changes the product ion <paramref name="nodeTran"/> at <paramref name="path"/>.</summary>
        public static SrmDocument ModifyTransition(SrmDocument document, IdentityPath path, TransitionDocNode nodeTran,
            CustomMolecule molecule, Adduct adduct, ExplicitTransitionValues explicitValues)
        {
            var mass = molecule.GetMass(document.Settings.TransitionSettings.Prediction.FragmentMassType);
            var transition = new Transition(nodeTran.Transition.Group, adduct, null, molecule);
            var noTransitionChange = transition.Equals(nodeTran.Transition);
            var newNode = new TransitionDocNode(noTransitionChange ? nodeTran.Transition : transition,
                nodeTran.Annotations, nodeTran.Losses, mass, nodeTran.QuantInfo, explicitValues, null);
            // Nothing to do, if the transition is not changing
            if (Equals(newNode, nodeTran))
                return document;

            // If we are not changing anything in the transition ID, we can be more gentle in replacement
            if (noTransitionChange)
                return (SrmDocument)document.ReplaceChild(path.Parent, newNode);

            // Note we can't just Replace the node, as it has a new Id that's not in the doc.
            // But neither do we want the tree selection to change, so note this as a replacement.
            var newDoc = document.Insert(path, newNode.ChangeReplacedId(nodeTran.Id));
            return (SrmDocument)newDoc.RemoveChild(path.Parent, nodeTran);
        }
    }
}
