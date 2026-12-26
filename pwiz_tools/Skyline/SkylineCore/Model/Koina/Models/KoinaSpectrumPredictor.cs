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
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;

namespace pwiz.Skyline.Model.Koina.Models
{
    /// <summary>
    /// Asks Koina for the spectrum of one precursor at a time, for a graph which draws it once it has come.
    /// </summary>
    public class KoinaSpectrumPredictor
    {
        private readonly Action _updateCallback;
        private KoinaHelpers.KoinaRequest _request;

        /// <param name="updateCallback">Called on another thread when a prediction, or the reason there is none, has come</param>
        public KoinaSpectrumPredictor(Action updateCallback)
        {
            _updateCallback = updateCallback;
        }

        /// <summary>
        /// The predicted spectrum. The first call for a precursor, which gives up on any other, only asks for it, and
        /// throws <see cref="KoinaPredictingException"/> as calls do until it has come. Throws the reason when there is none.
        /// </summary>
        public SpectrumDisplayInfo GetSpectrum(SrmSettings settings, PeptideDocNode peptide, TransitionGroupDocNode precursor,
            IsotopeLabelType labelType, int nce)
        {
            if (!KoinaHelpers.KoinaSettingsValid)
                throw new KoinaNotConfiguredException();
            var request = new KoinaHelpers.KoinaRequest(settings, peptide, precursor, labelType, nce, _updateCallback);
            if (_request == null || !_request.Equals(request))
            {
                _request?.Cancel();
                _request = request.Predict();
                throw new KoinaPredictingException();
            }
            if (_request.Spectrum == null)
                throw _request.Exception ?? new KoinaPredictingException();
            return _request.Spectrum;
        }
    }
}
