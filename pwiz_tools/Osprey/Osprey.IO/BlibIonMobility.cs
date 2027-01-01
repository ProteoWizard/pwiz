/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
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
using pwiz.BiblioSpec.IO;

namespace pwiz.Osprey.IO
{
    /// <summary>
    /// A library precursor's ion mobility as a <c>.blib</c> stores it: the value in the units
    /// <see cref="Type"/> names, and the collisional cross section, as a library predicted with
    /// the CCS (<c>--ccs</c>) has them.
    /// </summary>
    public sealed class BlibIonMobility
    {
        public BlibIonMobility(double? ionMobility, double? collisionalCrossSectionSqA, int type)
        {
            IonMobility = ionMobility;
            CollisionalCrossSectionSqA = collisionalCrossSectionSqA;
            Type = type;
        }

        /// <summary>The ion mobility, in the units <see cref="Type"/> names.</summary>
        public double? IonMobility { get; }

        /// <summary>The collisional cross section, in square angstroms.</summary>
        public double? CollisionalCrossSectionSqA { get; }

        /// <summary>An <c>IonMobilityTypes</c> id (<see cref="BlibWriter.ION_MOBILITY_TYPE_INVERSE_K0"/> for a timsTOF 1/K0).</summary>
        public int Type { get; }

        /// <summary>
        /// The ion mobility of every spectrum of the library at <paramref name="path"/> that has
        /// one, by its <c>RefSpectra</c> id; empty when none has.
        /// </summary>
        public static IReadOnlyDictionary<long, BlibIonMobility> Read(string path)
        {
            var mobilities = new Dictionary<long, BlibIonMobility>();
            using (var reader = new BlibReader(path))
            {
                foreach (var spectrum in reader.ReadSpectra(false))
                {
                    if (spectrum.IonMobilityType != BlibWriter.ION_MOBILITY_TYPE_NONE)
                    {
                        mobilities[spectrum.Id] = new BlibIonMobility(spectrum.IonMobility,
                            spectrum.CollisionalCrossSectionSqA, spectrum.IonMobilityType);
                    }
                }
            }
            return mobilities;
        }
    }
}
