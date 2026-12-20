/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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
using Pwiz.Analysis;
using Pwiz.Data.MsData.Processing;
using Pwiz.Data.MsData.Spectra;

namespace pwiz.Osprey.DemuxTool
{
    /// <summary>
    /// Gives each spectrum this program centroided the summary of its centroids (<see cref="SpectrumSummary"/>): a
    /// peak picker replaces a profile's points and leaves the profile's base peak and total ion current beside them.
    /// A picked spectrum is known by its data processing, which a picker sets on the spectra it centroids and on no
    /// other; the rest pass through as they are.
    /// </summary>
    internal sealed class PickedSummarySpectrumList : SpectrumListWrapper
    {
        private readonly List<DataProcessing> _picked;

        public PickedSummarySpectrumList(ISpectrumList inner, IEnumerable<DataProcessing> picked)
            : base(inner)
        {
            _picked = picked.ToList();
        }

        public override Spectrum GetSpectrum(int index, bool getBinaryData = false)
        {
            var spectrum = Inner.GetSpectrum(index, getBinaryData);
            if (getBinaryData && _picked.Any(p => ReferenceEquals(p, spectrum.DataProcessing)))
                SpectrumSummary.Update(spectrum);
            return spectrum;
        }
    }
}
