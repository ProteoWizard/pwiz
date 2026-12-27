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
using pwiz.Common.Collections;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.Skyline.Model.Util;
using PeptideEntity = pwiz.Skyline.Model.Databinding.Entities.Peptide;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// The proteins, or the peptides, of a document ranked by abundance, as the Peak Areas Relative
    /// Abundance graph shows them: a protein's abundance as the Document Grid reports it, a
    /// peptide's its normalized area, in one replicate, or the mean or the best over all of them.
    /// </summary>
    public class RelativeAbundance
    {
        public RelativeAbundance(SrmDocument document)
        {
            Document = document;
            Points = ImmutableList<AbundancePoint>.EMPTY;
        }

        public SrmDocument Document { get; }

        /// <summary>Rank the proteins, rather than the peptides. Small molecules are always ranked singly.</summary>
        public bool ProteinLevel { get; set; } = true;
        /// <summary>The replicate whose values count, or null for all of them.</summary>
        public int? ReplicateIndex { get; set; }
        /// <summary>Over all the replicates, take the greatest value rather than the mean.</summary>
        public bool Best { get; set; }
        public bool ExcludePeptideLists { get; set; }
        /// <summary>Leave out the lists holding a global standard.</summary>
        public bool ExcludeStandards { get; set; }

        /// <summary>The points from the most abundant down.</summary>
        public ImmutableList<AbundancePoint> Points { get; private set; }

        public void Calculate()
        {
            var schema = SkylineDataSchema.MemoryDataSchema(Document, SkylineDataSchema.GetLocalizedSchemaLocalizer());
            bool smallMolecules = Document.HasSmallMolecules;
            var points = new List<AbundancePoint>();
            foreach (var group in Document.MoleculeGroups)
            {
                if (ExcludePeptideLists && !smallMolecules && group.IsPeptideList)
                    continue;
                if (ExcludeStandards && group.Molecules.Any(molecule => molecule.GlobalStandardType != null))
                    continue;
                if (ProteinLevel && !smallMolecules)
                {
                    var protein = new Protein(schema, new IdentityPath(IdentityPath.ROOT, group.PeptideGroup));
                    var values = protein.GetProteinAbundances().ToLookup(pair => pair.Key, pair => pair.Value.Raw);
                    points.Add(new AbundancePoint(group.Name, protein, null, GetValue(values), values));
                }
                else
                {
                    foreach (var molecule in group.Molecules)
                    {
                        var peptide = new PeptideEntity(schema, new IdentityPath(group.PeptideGroup, molecule.Peptide));
                        var values = peptide.Results.Values.ToLookup(
                            result => result.ResultFile.Replicate.ReplicateIndex,
                            result => result.GetQuantificationResult()?.NormalizedArea?.Raw ?? 0);
                        points.Add(new AbundancePoint(molecule.ModifiedTarget.DisplayName, peptide.Protein, peptide, GetValue(values), values));
                    }
                }
            }
            Points = ImmutableList.ValueOf(points.OrderByDescending(point => point.Value));
        }

        private double GetValue(ILookup<int, double> replicateValues)
        {
            var values = ReplicateIndex.HasValue
                ? replicateValues[ReplicateIndex.Value]
                : replicateValues.SelectMany(values => values);
            var statistics = new Statistics(values);
            if (statistics.Length == 0)
                return 0;
            return Best ? statistics.Max() : statistics.Mean();
        }
    }

    /// <summary>A protein or a peptide and its abundance.</summary>
    public class AbundancePoint
    {
        public AbundancePoint(string label, Protein protein, PeptideEntity peptide, double value, ILookup<int, double> replicateValues)
        {
            Label = label;
            Protein = protein;
            Peptide = peptide;
            Value = value;
            ReplicateValues = replicateValues;
        }

        public string Label { get; }
        public Protein Protein { get; }
        /// <summary>The peptide or molecule, or null when the point is of the whole protein.</summary>
        public PeptideEntity Peptide { get; }
        public IdentityPath Path => Peptide?.IdentityPath ?? Protein.IdentityPath;
        public double Value { get; }
        /// <summary>The abundance in each replicate, by the index of the replicate.</summary>
        public ILookup<int, double> ReplicateValues { get; }
    }
}
