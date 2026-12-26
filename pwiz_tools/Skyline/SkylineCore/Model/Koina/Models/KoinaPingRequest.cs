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
using System.Linq;
using Grpc.Core;
using pwiz.Skyline.Model.DocSettings.Extensions;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Koina.Communication;
using pwiz.Skyline.Model.Koina.Config;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Model.Koina.Models
{
    /// <summary>
    /// A prediction for a short peptide, which finds out whether the Koina server answers for a pair of models.
    /// </summary>
    public class KoinaPingRequest : KoinaHelpers.KoinaRequest
    {
        private const int PING_NCE = 32;

        private static readonly KoinaConfig _koinaConfig = KoinaConfig.GetKoinaConfig();
        private static readonly ChannelBase _channel = _koinaConfig.CreateChannel();

        /// <summary>
        /// The request for a pair of models. Requests for the same models and settings are equal.
        /// </summary>
        /// <param name="ms2Model">Name of the intensity model</param>
        /// <param name="rtModel">Name of the retention time model</param>
        /// <param name="settingsNoMod">Settings as <see cref="GetSettings"/> gives them</param>
        /// <param name="updateCallback">Called on another thread once there is an answer</param>
        public KoinaPingRequest(string ms2Model, string rtModel, SrmSettings settingsNoMod, Action updateCallback)
            : this(ms2Model, rtModel, settingsNoMod, new Peptide(@"PING"), updateCallback)
        {
        }

        private KoinaPingRequest(string ms2Model, string rtModel, SrmSettings settings, Peptide peptide, Action updateCallback)
            : base(null, null, null, settings, new PeptideDocNode(peptide),
                new TransitionGroupDocNode(new TransitionGroup(peptide, Adduct.SINGLY_PROTONATED, IsotopeLabelType.light),
                    Array.Empty<TransitionDocNode>()),
                null, PING_NCE, updateCallback)
        {
            Client = KoinaPredictionClient.CreateClient(_channel, _koinaConfig.Server);
            IntensityModel = KoinaIntensityModel.GetInstance(ms2Model);
            RTModel = KoinaRetentionTimeModel.GetInstance(rtModel);

            if (IntensityModel == null && RTModel == null)
                throw new KoinaNotConfiguredException();
        }

        /// <summary>The settings without modifications, which the peptide is predicted with.</summary>
        public static SrmSettings GetSettings(SrmSettings settings)
        {
            return settings.ChangePeptideModifications(
                pm => new PeptideModifications(Array.Empty<StaticMod>(), Array.Empty<TypedModifications>()));
        }

        public override KoinaHelpers.KoinaRequest Predict()
        {
            ActionUtil.RunAsync(() =>
            {
                try
                {
                    var labelType = Precursor.LabelType;
                    var ms = IntensityModel.PredictSingle(Client, Settings,
                        new KoinaIntensityModel.PeptidePrecursorNCE(Peptide, Precursor, labelType, NCE),
                        _tokenSource.Token);

                    var iRTMap = RTModel.PredictSingle(Client,
                        Settings,
                        Peptide, _tokenSource.Token);

                    var spectrumInfo = new SpectrumInfoKoina(ms, Precursor, labelType, NCE);
                    var irt = iRTMap[Peptide];
                    Spectrum = new SpectrumDisplayInfo(
                        spectrumInfo, Precursor, irt);
                }
                catch (Exception ex)
                {
                    Exception = ex;

                    // Ignore, UpdateUI is already working on a new request,
                    // so don't even update UI
                    if (ex.InnerException is RpcException rpcEx && rpcEx.StatusCode == StatusCode.Cancelled)
                        return;
                }
                
                // Bad timing could cause the ping to finish right when we cancel as the form closes
                // causing a UI update to be called after the form was destroyed
                if (!_tokenSource.IsCancellationRequested)
                    _updateCallback.Invoke();
            });

            return this;
        }
    }
}
