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

namespace pwiz.Skyline.Model.Irt
{
    /// <summary>
    /// A protein, or none, whose peptides can be the standard peptides of an iRT calculator.
    /// </summary>
    public class IrtStandardProtein
    {
        public PeptideGroupDocNode Protein { get; }

        public bool IsNotNull => Protein != null;

        public IrtStandardProtein(PeptideGroupDocNode protein)
        {
            Protein = protein;
        }

        public IEnumerable<string> PeptideStrings(TargetResolver targetResolver)
        {
            return Protein?.Molecules.Select(pep => targetResolver.FormatTarget(pep.ModifiedTarget)) ?? new string[0];
        }

        private static TargetMap<bool> TextTargets(TargetResolver targetResolver, IEnumerable<string> pepLines)
        {
            return new TargetMap<bool>(pepLines.Select(line => line.Trim())
                .Where(line => !string.IsNullOrEmpty(line))
                .Select(line => new KeyValuePair<Target, bool>(targetResolver.ResolveTarget(line), true)));
        }

        public IEnumerable<PeptideDocNode> RemovedPeptides(TargetResolver targetResolver, IEnumerable<string> pepLines)
        {
            var textTargets = TextTargets(targetResolver, pepLines);
            return Protein.Molecules.Where(nodePep => !textTargets.ContainsKey(nodePep.ModifiedTarget));
        }

        public PeptideGroupDocNode RemovePeptides(TargetResolver targetResolver, IEnumerable<string> pepLines)
        {
            var textTargets = TextTargets(targetResolver, pepLines);
            return (PeptideGroupDocNode) Protein.ChangeChildren(Protein.Molecules
                .Where(molecule => textTargets.ContainsKey(molecule.ModifiedTarget)).Cast<DocNode>().ToList());
        }

        public override string ToString()
        {
            return Protein?.Name ?? string.Empty;
        }
    }
}
