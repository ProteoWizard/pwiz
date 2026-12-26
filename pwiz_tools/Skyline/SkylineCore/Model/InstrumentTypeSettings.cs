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
using pwiz.Skyline.Model.DocSettings.Extensions;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model
{
    /// <summary>
    /// Whether the transition settings of a document suit the type of instrument a method or a transition list is
    /// exported for, and the change that makes them suit it.
    /// </summary>
    public static class InstrumentTypeSettings
    {
        /// <summary>Whether a predictor is one for the instruments its name starts with.</summary>
        public static bool IsInSynchPredictor(string name, string namePrefix)
        {
            if (name == null)
                return false;
            if (name.StartsWith(namePrefix))
                return true;
            // SCIEX has had many prefixes
            if (namePrefix.Equals(ExportInstrumentType.ABI.Split(' ')[0]))
                return IsInSynchPredictor(name, @"AB") || IsInSynchPredictor(name, @"ABI");
            return false;
        }

        /// <summary>Whether a mass analyzer of the full-scan settings, where they use one, is one of those accepted.</summary>
        public static bool CheckAnalyzer(bool enabled, FullScanMassAnalyzerType analyzerType, params FullScanMassAnalyzerType[] analyzerTypesAccepted)
        {
            return !enabled || analyzerType == FullScanMassAnalyzerType.centroided || analyzerTypesAccepted.Contains(analyzerType);
        }

        /// <summary>
        /// The document with the default collision energy and, unless its name is null, the default declustering
        /// potential of an instrument.
        /// </summary>
        public static SrmDocument ChangeDocument(SrmDocument document, string ceNameDefault, string dpNameDefault)
        {
            var ceList = Settings.Default.CollisionEnergyList;
            CollisionEnergyRegression ce;
            if (!ceList.TryGetValue(ceNameDefault, out ce))
            {
                foreach (var ceDefault in ceList.GetDefaults())
                {
                    if (ceDefault.Name.StartsWith(ceNameDefault))
                        ce = ceDefault;
                }
            }
            var dpList = Settings.Default.DeclusterPotentialList;
            DeclusteringPotentialRegression dp = null;
            if (dpNameDefault != null && !dpList.TryGetValue(dpNameDefault, out dp))
            {
                foreach (var dpDefault in dpList.GetDefaults())
                {
                    if (dpDefault.Name.StartsWith(dpNameDefault))
                        dp = dpDefault;
                }
            }

            return document.ChangeSettings(document.Settings.ChangeTransitionPrediction(
                predict =>
                    {
                        if (ce != null)
                            predict = predict.ChangeCollisionEnergy(ce);
                        if (dp != null)
                            predict = predict.ChangeDeclusteringPotential(dp);
                        return predict;
                    }));
        }
    }
}
