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

using System;
using pwiz.CarafeSharp.Core;

namespace pwiz.CarafeSharp.Models
{
    /// <summary>
    /// One observed spectrum to fine-tune the MS2 model on: the precursor, the collision
    /// energy and instrument it was acquired with, and the matched intensity of every b and y
    /// ion at fragment charges 1 and 2, laid out like the network output
    /// (row r = b(r+1) and y(nAA-1-r); columns b_z1, b_z2, y_z1, y_z2, and then the four
    /// neutral-loss columns where the export carries them). An ion with a positive
    /// <see cref="Invalid"/> count is masked out of the loss; a zero intensity with count 0
    /// teaches the model that the ion is absent.
    /// </summary>
    public sealed class Ms2TrainingExample
    {
        public const int FRAGMENT_TYPES = PeptdeepConstants.NUM_NON_MODLOSS_FRAG_TYPES;

        public Ms2TrainingExample(PrecursorForm precursor, double nce, string instrument,
            double[] intensities, double[] invalid, string activation = null, string analyzer = null)
        {
            int rows = precursor.Peptide.Length - 1;
            int columns = rows > 0 ? intensities.Length / rows : 0;
            if (intensities.Length != invalid.Length || rows <= 0 || intensities.Length != rows * columns ||
                (columns != FRAGMENT_TYPES && columns != PeptdeepConstants.CHARGED_FRAG_TYPES.Length))
            {
                throw new ArgumentException(string.Format(@"{0} needs {1} or {2} fragment values, got {3} and {4}.",
                    precursor, rows * FRAGMENT_TYPES, rows * PeptdeepConstants.CHARGED_FRAG_TYPES.Length,
                    intensities.Length, invalid.Length));
            }
            FragmentTypes = columns;
            Precursor = precursor;
            Nce = nce;
            Instrument = instrument;
            Activation = activation;
            Analyzer = analyzer;
            Intensities = intensities;
            Invalid = invalid;
        }

        public PrecursorForm Precursor { get; }

        public double Nce { get; }

        public string Instrument { get; }

        /// <summary>How the precursor was activated (<see cref="AcquisitionVocabulary"/>), or null.</summary>
        public string Activation { get; }

        /// <summary>The analyzer that read the spectrum out (<see cref="AcquisitionVocabulary"/>), or null.</summary>
        public string Analyzer { get; }

        /// <summary>
        /// Values per fragment row: <see cref="FRAGMENT_TYPES"/>, or all eight when the export
        /// carries the neutral-loss ions as well (<c>-mode phosphorylation</c>).
        /// </summary>
        public int FragmentTypes { get; }

        /// <summary>Observed intensities, row-major <c>[nAA - 1, <see cref="FragmentTypes"/>]</c>.</summary>
        public double[] Intensities { get; }

        /// <summary>Masking counts, in <see cref="Intensities"/>' layout; positive means excluded.</summary>
        public double[] Invalid { get; }

        public string Sequence
        {
            get { return Precursor.Peptide.Sequence; }
        }

        /// <summary>This spectrum at another collision energy, as an NCE calibration scores it.</summary>
        public Ms2TrainingExample WithNce(double nce)
        {
            return new Ms2TrainingExample(Precursor, nce, Instrument, Intensities, Invalid, Activation, Analyzer);
        }
    }
}
