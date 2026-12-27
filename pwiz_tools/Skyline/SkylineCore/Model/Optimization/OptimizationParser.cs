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

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model.Optimization
{
    /// <summary>
    /// The text a user reads and types for the precursor and the product ion of an optimized value, each with its charge or
    /// adduct at its end.
    /// </summary>
    public class OptimizationParser
    {
        private static readonly Regex RGX_PRODUCT_ION = new Regex(@"^[\s]*(?<ion>precursor|[abcxyz][\d]+)[\s]*(?:-[\s]*(?<loss>[\d]+(?:[\.,][\d]+)?)[\s]*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private readonly TargetResolver _targetResolver;

        public OptimizationParser(TargetResolver targetResolver)
        {
            _targetResolver = targetResolver;
        }

        public string FormatPrecursor(DbOptimization optimization)
        {
            if (!optimization.Target.IsProteomic)
                return _targetResolver.FormatTarget(optimization.Target) + optimization.Adduct.AdductFormula;
            return Math.Abs(optimization.Adduct.AdductCharge) > 1
                ? optimization.PeptideModSeq + Transition.GetChargeIndicator(optimization.Adduct)
                : optimization.PeptideModSeq;
        }

        public static string FormatProductIon(DbOptimization optimization)
        {
            if (!optimization.Target.IsProteomic)
                return optimization.FragmentIon + optimization.ProductAdduct.AdductFormula;
            return Math.Abs(optimization.ProductAdduct.AdductCharge) > 1
                ? optimization.FragmentIon + Transition.GetChargeIndicator(optimization.ProductAdduct)
                : optimization.FragmentIon;
        }

        public bool IsValidPrecursor(string text)
        {
            return FastaSequence.IsExSequence(Transition.StripChargeIndicators(text, TransitionGroup.MIN_PRECURSOR_CHARGE, TransitionGroup.MAX_PRECURSOR_CHARGE)) ||
                   IsMoleculeWithAdduct(text, out _, out _);
        }

        public Target ParsePrecursor(string text, out Adduct adduct)
        {
            if (IsMoleculeWithAdduct(text, out var target, out adduct))
                return target;

            const int min = TransitionGroup.MIN_PRECURSOR_CHARGE;
            const int max = TransitionGroup.MAX_PRECURSOR_CHARGE;
            adduct = Transition.GetChargeFromIndicator(text, min, max, Adduct.SINGLY_PROTONATED);
            return SequenceMassCalc.NormalizeModifiedSequence(new Target(Transition.StripChargeIndicators(text, min, max)));
        }

        /// <summary>
        /// True for a peptide's product ion, or for the name of a small molecule's fragment with an adduct after it.
        /// </summary>
        public static bool IsValidProductIon(string text)
        {
            return RGX_PRODUCT_ION.IsMatch(Transition.StripChargeIndicators(text, Transition.MIN_PRODUCT_CHARGE, Transition.MAX_PRODUCT_CHARGE)) ||
                   Transition.FindAdductDescription(text, out _) > 0;
        }

        public static string ParseProductIon(string text, out Adduct adduct)
        {
            text = text.Trim();
            int adductPosition = Transition.FindAdductDescription(text, out adduct);
            if (adductPosition >= 0)
                return text.Substring(0, adductPosition);

            const int min = Transition.MIN_PRODUCT_CHARGE;
            const int max = Transition.MAX_PRODUCT_CHARGE;
            adduct = Transition.GetChargeFromIndicator(text, min, max, Adduct.SINGLY_PROTONATED);
            return NormalizeProductIon(Transition.StripChargeIndicators(text, min, max));
        }

        public static string NormalizeProductIon(string ion)
        {
            MatchCollection matches = RGX_PRODUCT_ION.Matches(ion);
            if (matches.Count != 1)
                return ion;

            string normalizedIon = matches[0].Groups[@"ion"].Value.ToLower();
            IFormatProvider culture = LocalizationHelper.CurrentCulture;
            return (string.IsNullOrEmpty(matches[0].Groups[@"loss"].Value))
                ? normalizedIon
                : string.Format(culture, @"{0} -{1}", normalizedIon, Math.Round(double.Parse(matches[0].Groups[@"loss"].Value, culture), 1));
        }

        private bool IsMoleculeWithAdduct(string text, out Target target, out Adduct adduct)
        {
            target = Target.EMPTY;
            adduct = Adduct.EMPTY;
            if (string.IsNullOrEmpty(text))
                return false;
            text = text.Trim();
            var adductPosition = Transition.FindAdductDescription(text, out adduct);
            if (adductPosition > 0)
            {
                text = text.Substring(0, adductPosition);
            }

            target = _targetResolver.TryResolveTarget(text, out _) ?? Target.FromSerializableString(text);
            return !target.IsProteomic;
        }

        /// <summary>
        /// The best collision energy of each transition, or fine tune compensation voltage of each precursor, in the
        /// optimization replicates of a document.
        /// </summary>
        public static ICollection<DbOptimization> GetOptimizationsFromResults(SrmDocument document, OptimizationType type)
        {
            var settings = document.Settings;
            var newOptimizations = new HashSet<DbOptimization>();
            foreach (var seq in document.MoleculeGroups.Where(seq => seq.TransitionCount > 0 && !seq.IsDecoy))
            {
                foreach (PeptideDocNode peptide in seq.Children)
                {
                    foreach (TransitionGroupDocNode nodeGroup in peptide.Children)
                    {
                        var sequence = settings.GetSourceTarget(peptide);
                        var charge = nodeGroup.TransitionGroup.PrecursorAdduct;
                        foreach (TransitionDocNode nodeTran in nodeGroup.Children)
                        {
                            OptimizationKey key = null;
                            double? value = null;
                            if (type == OptimizationType.collision_energy)
                            {
                                key = new OptimizationKey(type, sequence, charge, nodeTran.GetFragmentIonName(CultureInfo.InvariantCulture), nodeTran.Transition.Adduct);
                                value = OptimizationStep<CollisionEnergyRegression>.FindOptimizedValueFromResults(
                                    settings, peptide, nodeGroup, nodeTran, OptimizedMethodType.Transition, GetCollisionEnergy);
                            }
                            else if (type == OptimizationType.compensation_voltage_fine)
                            {
                                key = new OptimizationKey(type, sequence, charge, null, Adduct.EMPTY);
                                value = OptimizationStep<CompensationVoltageRegressionFine>.FindOptimizedValueFromResults(settings,
                                    peptide, nodeGroup, null, OptimizedMethodType.Precursor, SrmDocument.GetCompensationVoltageFine);
                            }
                            if (value > 0)
                            {
                                newOptimizations.Add(new DbOptimization(key, value.Value));
                            }
                        }
                    }
                }
            }
            return newOptimizations;
        }

        private static double GetCollisionEnergy(SrmSettings settings, PeptideDocNode nodePep,
            TransitionGroupDocNode nodeGroup, TransitionDocNode nodeTran, CollisionEnergyRegression regression, int step)
        {
            var charge = nodeGroup.TransitionGroup.PrecursorAdduct;
            double mz = settings.GetRegressionMz(nodePep, nodeGroup);
            return regression.GetCollisionEnergy(charge, mz) + regression.StepSize * step; // Note this ignores any explicitly set value in nodeTran or nodeGroup
        }
    }
}
