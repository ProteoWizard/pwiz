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

using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.DocSettings;
using System;
using System.Collections.Generic;
using System.Linq;
using pwiz.Common.Chemistry;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model.IonMobility
{
    /// <summary>
    /// Checks, merges and collects the lists of precursor ions with their ion mobilities which an ion mobility library editor shows.
    /// </summary>
    public static class IonMobilityPrecursorLists
    {
        public const int COLUMN_TARGET = 0;
        public const int COLUMN_ADDUCT = 1;
        public const int COLUMN_CCS = 2;
        public const int COLUMN_ION_MOBILITY = 3;
        public const int COLUMN_ION_MOBILITY_UNITS = 4;
        public const int COLUMN_HIGH_ENERGY_OFFSET = 5;

        public static string ValidateRow(object[] columns, int lineNumber, TargetResolver targetResolver, out int badCell)
        {
            badCell = 0;
            if (columns.Length < 3)
            {
                return Resources.CollisionalCrossSectionGridViewDriverBase_ValidateRow_The_pasted_text_must_at_a_minimum_contain_columns_for_peptide_and_adduct__along_with_collisional_cross_section_and_or_ion_mobility_;
            }

            var targetObj = columns[COLUMN_TARGET] as Target;
            var target = columns[COLUMN_TARGET] == null
                ? String.Empty
                : columns[COLUMN_TARGET].ToString();
            var isPeptide = FastaSequence.IsValidPeptideSequence(target);
            var adduct = columns[COLUMN_ADDUCT] == null
                ? String.Empty
                : columns[COLUMN_ADDUCT].ToString();
            var collisionalCrossSection = columns[COLUMN_CCS] == null
                ? null
                : columns[COLUMN_CCS].ToString();
            var ionMobility = (columns.Length > COLUMN_ION_MOBILITY) &&
                              columns[COLUMN_ION_MOBILITY] != null
                ? columns[COLUMN_ION_MOBILITY].ToString()
                : string.Empty;
            var highEnergyOffset = (columns.Length > COLUMN_HIGH_ENERGY_OFFSET) &&
                                   columns[COLUMN_HIGH_ENERGY_OFFSET] != null
                ? columns[COLUMN_HIGH_ENERGY_OFFSET].ToString()
                : string.Empty;
            var units = (columns.Length > COLUMN_ION_MOBILITY_UNITS) &&
                        columns[COLUMN_ION_MOBILITY_UNITS] != null
                ? columns[COLUMN_ION_MOBILITY_UNITS].ToString()
                : string.Empty;

            var messages = new List<string>();

            if (string.IsNullOrWhiteSpace(target))
            {
                messages.Add(string.Format(Resources.CollisionalCrossSectionGridViewDriverBase_ValidateRow_Missing_peptide_sequence_on_line__0__, lineNumber));
                badCell = COLUMN_TARGET;
            }
            else if (!isPeptide && 
                     targetResolver.TryResolveTarget(target, out _) == null && 
                     targetResolver.TryResolveTarget(targetObj?.ToSerializableString(), out _) == null)
            {
                messages.Add(string.Format(Resources.CollisionalCrossSectionGridViewDriverBase_ValidateRow_The_text__0__is_not_a_valid_peptide_sequence_on_line__1__, target, lineNumber));
                badCell = COLUMN_TARGET;
            }
            else if (isPeptide)
            {
                try
                {
                    columns[COLUMN_TARGET] =
                        SequenceMassCalc.NormalizeModifiedSequence(target);
                }
                catch (Exception x)
                {
                    messages.Add(x.Message);
                    badCell = COLUMN_TARGET;
                }
            }

            if (string.IsNullOrWhiteSpace(adduct))
            {
                messages.Add(string.Format(Resources.CollisionalCrossSectionGridViewDriverBase_ValidateRow_Missing_adduct_description_on_line__0_, lineNumber));
                badCell = COLUMN_ADDUCT;
            }
            else if (!Adduct.TryParse(adduct, out var parsedAdduct))
            {
                messages.Add(string.Format(Resources.CollisionalCrossSectionGridViewDriverBase_ValidateRow_Could_not_parse_adduct_description___0___on_line__1_, adduct, lineNumber));
                badCell = COLUMN_ADDUCT;
            }
            else if (Math.Abs(parsedAdduct.AdductCharge) > TransitionGroup.MAX_PRECURSOR_CHARGE || parsedAdduct.AdductCharge == 0)
            {
                messages.Add(string.Format(
                    Resources.CollisionalCrossSectionGridViewDriverBase_ValidateRow__0__is_not_a_valid_charge__Precursor_charges_must_be_integers_with_absolute_value_between_1_and__1__,
                    parsedAdduct.AdductCharge, TransitionGroup.MAX_PRECURSOR_CHARGE));
            }

            if (string.IsNullOrWhiteSpace(collisionalCrossSection) && string.IsNullOrWhiteSpace(ionMobility))
            {
                messages.Add(string.Format(Resources.CollisionalCrossSectionGridViewDriverBase_ValidateRow_Missing_collisional_cross_section_value_on_line__0__, lineNumber));
                badCell = COLUMN_CCS;
            }
            else if (!string.IsNullOrWhiteSpace(collisionalCrossSection))
            {
                double dCollisionalCrossSection;
                if (!double.TryParse(collisionalCrossSection, out dCollisionalCrossSection))
                {
                    messages.Add(string.Format(IonMobilityResources.CollisionalCrossSectionGridViewDriverBase_ValidateRow_Invalid_number_format__0__for_collisional_cross_section_on_line__1__,
                        collisionalCrossSection,
                        lineNumber));
                    badCell = COLUMN_CCS;
                }
                else if (dCollisionalCrossSection < 0)
                {
                    messages.Add(string.Format(IonMobilityResources.CollisionalCrossSectionGridViewDriverBase_ValidateRow_The_collisional_cross_section__0__must_be_greater_than_zero_on_line__1__,
                        dCollisionalCrossSection,
                        lineNumber));
                    badCell = COLUMN_CCS;
                }
            }

            if (string.IsNullOrWhiteSpace(ionMobility) && string.IsNullOrWhiteSpace(collisionalCrossSection))
            {
                messages.Add(string.Format(Resources.CollisionalCrossSectionGridViewDriverBase_ValidateRow_Missing_ion_mobility_value_on_line__0__, lineNumber));
                badCell = COLUMN_ION_MOBILITY;
            }
            else if (!string.IsNullOrWhiteSpace(ionMobility))
            {
                double dIonMobility;
                if (!double.TryParse(ionMobility, out dIonMobility))
                {
                    messages.Add(string.Format(IonMobilityResources.CollisionalCrossSectionGridViewDriverBase_ValidateRow_Invalid_number_format__0__for_ion_mobility_on_line__1__,
                        ionMobility,
                        lineNumber));
                    badCell = COLUMN_ION_MOBILITY;
                }
                else if (dIonMobility <= 0)
                {
                    if (dIonMobility == 0 || 
                        !IonMobilityFilter.TryParseIonMobilityUnits(units, out var unitsType) || // No units declared
                        !IonMobilityFilter.AcceptNegativeMobilityValues(unitsType)) // Negative values inappropriate for these units
                    {
                        messages.Add(string.Format(IonMobilityResources.CollisionalCrossSectionGridViewDriverBase_ValidateRow_The_ion_mobility_value___0___on_line__1__must_be_greater_than_zero,
                            dIonMobility,
                            lineNumber));
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(highEnergyOffset) && !double.TryParse(highEnergyOffset, out _))
            {
                messages.Add(string.Format(Resources.CollisionalCrossSectionGridViewDriverBase_ValidateRow_Cannot_read_high_energy_ion_mobility_offset_value___0___on_line__1__,
                    highEnergyOffset,
                    lineNumber));
                badCell = COLUMN_HIGH_ENERGY_OFFSET;
            }

            if (!string.IsNullOrEmpty(units) && !IonMobilityFilter.TryParseIonMobilityUnits(units, out var _))
            {
                messages.Add(string.Format(IonMobilityResources.CollisionalCrossSectionGridViewDriverBase_ValidateRow_Unrecognized_ion_mobility_units___0___on_line__1_,
                    units,
                    lineNumber));
                // Inform the user of the strings we will accept
                messages.Add(string.Format(IonMobilityResources.CollisionalCrossSectionGridViewDriverBase_ValidateRow_Supported_units_include___0_,
                    string.Join(@",", IonMobilityFilter.KnownIonMobilityTypes)));
                badCell = COLUMN_ION_MOBILITY_UNITS;
            }

            return messages.Any() ? TextUtil.LineSeparate(messages) : null;
        }

        /// <summary>
        /// The precursor ion in the columns of a row which passed <see cref="ValidateRow"/>.
        /// </summary>
        public static ValidatingIonMobilityPrecursor ParseRow(IList<string> values, TargetResolver targetResolver)
        {
            var columnCount = values.Count;
            var target = targetResolver.TryResolveTarget(values[COLUMN_TARGET], out _)  ?? new Target(values[COLUMN_TARGET]);
            var precursorAdduct = columnCount <= COLUMN_ADDUCT ? Adduct.EMPTY : 
                target.IsProteomic
                    ? Adduct.FromStringAssumeProtonated(values[COLUMN_ADDUCT]) // e.g. "1" -> M+H
                    : Adduct.FromStringAssumeChargeOnly(values[COLUMN_ADDUCT]); // e.g. "1" -> M+
            var ccs = columnCount <= COLUMN_CCS || string.IsNullOrEmpty(values[COLUMN_CCS])
                ? 0
                : double.Parse(values[COLUMN_CCS]);
            var im = columnCount <= COLUMN_ION_MOBILITY || string.IsNullOrEmpty(values[COLUMN_ION_MOBILITY])
                ? 0
                : double.Parse(values[COLUMN_ION_MOBILITY]);
            var units = columnCount > COLUMN_ION_MOBILITY_UNITS ?
                IonMobilityFilter.IonMobilityUnitsFromL10NString(values[COLUMN_ION_MOBILITY_UNITS]) :
                eIonMobilityUnits.none;
            var offset = columnCount <= COLUMN_HIGH_ENERGY_OFFSET || string.IsNullOrEmpty(values[COLUMN_HIGH_ENERGY_OFFSET])
                ? 0
                : double.Parse(values[COLUMN_HIGH_ENERGY_OFFSET]);
            return new ValidatingIonMobilityPrecursor(
                target,
                precursorAdduct,
                ccs,
                im,
                offset,
                units);
        }

        public static string ValidateUniquePrecursors(IEnumerable<ValidatingIonMobilityPrecursor> precursorIonMobilities, out List<ValidatingIonMobilityPrecursor> minimalSet)
        {
            var dict = IonMobilityLibrary.FlatListToMultiConformerDictionary(precursorIonMobilities);
            minimalSet = IonMobilityLibrary.MultiConformerDictionaryToFlatList(dict); // The conversion to dict removed any duplicates
            var multiConformers = new HashSet<LibKey>();
            foreach (var pair in dict)
            {
                if (pair.Value.Count > 1)
                    multiConformers.Add(pair.Key);
            }

            var multiConformersCount = multiConformers.Count;

            if (multiConformersCount > 0)
            {
                if (multiConformersCount == 1)
                {
                    return string.Format(Resources.EditIonMobilityLibraryDlg_ValidateUniquePrecursors_The_ion__0__has_multiple_ion_mobility_values__Skyline_supports_multiple_conformers__so_this_may_be_intentional_,
                        multiConformers.First());
                }
                if (multiConformersCount < 15)
                {
                    return TextUtil.LineSeparate(Resources.EditIonMobilityLibraryDlg_ValidateUniquePrecursors_The_following_ions_have_multiple_ion_mobility_values__Skyline_supports_multiple_conformers__so_this_may_be_intentional_,
                        string.Empty,
                        TextUtil.LineSeparate(multiConformers.Select(c => c.ToString())));
                }
                return string.Format(Resources.EditIonMobilityLibraryDlg_ValidateUniquePrecursors_This_list_contains__0__ions_with_multiple_ion_mobility_values__Skyline_supports_multiple_conformers__so_this_may_be_intentional_,
                    multiConformersCount);
            }
            return null;
        }

        public static Dictionary<LibKey, IonMobilityAndCCS> MergeWithExisting(IList<ValidatingIonMobilityPrecursor> previous, Dictionary<LibKey, IonMobilityAndCCS> dict)
        {
            if (previous.Any()) // Any existing entries?
            {
                // Add any existing values that weren't updated to this dictionary
                // Also check for equivalent (varying precision modifications) precursors in the document, prefer the existing version 
                var found = LibKeyMap<IonMobilityAndCCS>.FromDictionary(dict); // LibKeyMap can match modifications written at varying precisions
                foreach (var existing in previous)
                {
                    // Determine whether the document uses a different representation of the same precursor
                    var match = found.KeyPairsMatching(existing.Precursor, true).ToArray();
                    if (match.Length == 0)
                    {
                        // Document did not contain the library precursor, retain it
                        dict.Add(existing.Precursor, existing.GetIonMobilityAndCCS());
                    }
                    else
                    {
                        // Document contained the library precursor, but is it using same modification precision etc?
                        if (!dict.ContainsKey(existing.Precursor))
                        {
                            // Document and library use different representation of precursor
                            // Prefer the one already in the library
                            foreach (var kvp in match)
                            {
                                dict.Remove(kvp.Key);
                                dict.Add(existing.Precursor, kvp.Value);
                            }
                        }
                    }
                }
            }

            return dict;
        }

        public static IEnumerable<IIonMobilityInfoProvider> GetIonMobilityProviders(Library library)
        {
            int? fileCount = library.FileCount;
            if (!fileCount.HasValue)
                yield break;

            for (int i = 0; i < fileCount.Value; i++)
            {
                LibraryIonMobilityInfo ionMobilities;
                if (library.TryGetIonMobilityInfos(null, i, out ionMobilities))
                    yield return ionMobilities;
            }
        }

        public static IEnumerable<ValidatingIonMobilityPrecursor> CollectIonMobilitiesAndCollisionalCrossSections(IProgressMonitor monitor,
                                      IEnumerable<IIonMobilityInfoProvider> providers,
                                      int countProviders)
        {
            IProgressStatus status = new ProgressStatus(IonMobilityResources.CollisionalCrossSectionGridViewDriver_ProcessIonMobilityValues_Reading_ion_mobility_information);
            var peptideIonMobilities = new List<ValidatingIonMobilityPrecursor>();
            int runCount = 0;
            foreach (var ionMobilityInfoProvider in providers)
            {
                if ((monitor != null ) && monitor.IsCanceled)
                    return null;
                runCount++;
                if (ionMobilityInfoProvider != null)
                {
                    if (monitor != null)
                    {
                        var message = string.Format(IonMobilityResources.CollisionalCrossSectionGridViewDriver_ProcessDriftTimes_Reading_ion_mobility_data_from__0__, ionMobilityInfoProvider.Name);
                        monitor.UpdateProgress(status = status.ChangeMessage(message));
                    }
                    foreach (var ionMobilityList in ionMobilityInfoProvider.GetIonMobilityDict())
                    {
                        if (ionMobilityInfoProvider.SupportsMultipleConformers)
                        {
                            foreach (var ionMobilityInfo in ionMobilityList.Value)
                            {
                                if (ionMobilityList.Key.IsSmallMoleculeKey)
                                    peptideIonMobilities.Add(new ValidatingIonMobilityPrecursor(ionMobilityList.Key.SmallMoleculeLibraryAttributes,
                                        ionMobilityList.Key.Adduct,
                                        ionMobilityInfo.CollisionalCrossSectionSqA??0, 
                                        ionMobilityInfo.IonMobility.Mobility??0,
                                        ionMobilityInfo.HighEnergyIonMobilityValueOffset ?? 0, 
                                        ionMobilityInfo.IonMobility.Units));
                                else
                                    peptideIonMobilities.Add(new ValidatingIonMobilityPrecursor(ionMobilityList.Key.Target,
                                        ionMobilityList.Key.Adduct,
                                        ionMobilityInfo.CollisionalCrossSectionSqA ?? 0,
                                        ionMobilityInfo.IonMobility.Mobility ?? 0,
                                        ionMobilityInfo.HighEnergyIonMobilityValueOffset ?? 0,
                                        ionMobilityInfo.IonMobility.Units));
                            }
                        }
                        else
                        {
                            // If there is more than one value, just average them
                            double totalCCS = 0;
                            double totalIonMobility = 0;
                            double totalHighEnergyOffset = 0;
                            var countCCS = 0;
                            var countIM = 0;
                            var units = eIonMobilityUnits.none;
                            foreach (var ionMobilityInfo in ionMobilityList.Value)
                            {
                                if (ionMobilityInfo.IonMobility.Units != eIonMobilityUnits.none)
                                {
                                    // Just deal with first-seen units in the unlikely case of a mix
                                    if (units == eIonMobilityUnits.none)
                                        units = ionMobilityInfo.IonMobility.Units;
                                    if (units == ionMobilityInfo.IonMobility.Units)
                                    {
                                        if (ionMobilityInfo.IonMobility.HasValue)
                                        {
                                            totalIonMobility += ionMobilityInfo.IonMobility.Mobility ?? 0;
                                            totalHighEnergyOffset += ionMobilityInfo.HighEnergyIonMobilityValueOffset ?? 0;
                                            countIM++;
                                        }
                                    }
                                }
                                if (ionMobilityInfo.HasCollisionalCrossSection)
                                {
                                    totalCCS += ionMobilityInfo.CollisionalCrossSectionSqA.Value;
                                    countCCS++;
                                }
                            }
                            if (countIM > 0 || countCCS > 0)
                            {
                                var collisionalCrossSection = countCCS > 0 ? totalCCS / countCCS : 0;
                                var ionMobility = countIM > 0 ? totalIonMobility / countIM : 0;
                                var highEnergyIonMobilityOffset = countIM > 0 ? totalHighEnergyOffset / countIM : 0;
                                if (ionMobilityList.Key.IsSmallMoleculeKey)
                                    peptideIonMobilities.Add(new ValidatingIonMobilityPrecursor(ionMobilityList.Key.SmallMoleculeLibraryAttributes, 
                                        ionMobilityList.Key.Adduct, 
                                        collisionalCrossSection, ionMobility, highEnergyIonMobilityOffset, units));
                                else
                                    peptideIonMobilities.Add(new ValidatingIonMobilityPrecursor(ionMobilityList.Key.Target, 
                                        ionMobilityList.Key.Adduct, 
                                        collisionalCrossSection, ionMobility, highEnergyIonMobilityOffset, units));
                            }
                        }
                    }
                }
                if (monitor != null)
                    monitor.UpdateProgress(status = status.ChangePercentComplete(runCount * 100 / countProviders));
            }

            if (monitor != null)
                monitor.UpdateProgress(status.Complete());

            return peptideIonMobilities;
        }
    }
}
