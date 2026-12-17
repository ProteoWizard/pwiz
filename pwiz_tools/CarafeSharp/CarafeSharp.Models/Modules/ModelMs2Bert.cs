/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 * AI assistance: Codex (GPT-6) <noreply .at. openai.com>
 *
 * Based on Carafe (https://github.com/maccoss/carafe) src/main/resources/py/v2/models.py,
 *   itself extracted from AlphaPeptDeep peptdeep/model/ms2.py
 *   (https://github.com/MannLabs/alphapeptdeep), Apache-2.0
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

using pwiz.CarafeSharp.Core;
using TorchSharp;
using TorchSharp.Modules;
using TorchSharp.Utils;
using static TorchSharp.torch;

namespace pwiz.CarafeSharp.Models.Modules
{
    /// <summary>
    /// AlphaPeptDeep's <c>ModelMS2Bert</c>: the BERT fragment-intensity model. Output is
    /// <c>[batch, nAA - 1, 8]</c> raw (unnormalized, unclipped) intensities over
    /// b_z1, b_z2, y_z1, y_z2 and their four modloss counterparts; row r is b(r+1) and
    /// y(nAA-1-r).
    ///
    /// The modloss branch (<c>modloss_nn</c>) is built so the checkpoint's keys load, but as in
    /// peptdeep's general mode (<c>mask_modloss</c>, the only mode CarafeSharp ports) its
    /// columns are exact zeros and it takes no part in the forward pass or in training.
    /// </summary>
    internal sealed class ModelMs2Bert : nn.Module<Tensor, Tensor, Tensor, Tensor, Tensor, Tensor>
    {
        public const int HIDDEN = 256;
        public const int NUM_LAYERS = 4;
        public const int META_DIM = 8;
        private const double RESIDUAL_SCALE = 0.2;

        /// <summary>Positions dropped from the front: N pad, first residue, and the offset to b1.</summary>
        private const int OUTPUT_OFFSET = 3;

        [ComponentName(Name = @"dropout")]
        private readonly Dropout _dropout;
        [ComponentName(Name = @"input_nn")]
        private readonly InputAaModPositionalEncoding _inputNn;
        [ComponentName(Name = @"meta_nn")]
        private readonly MetaEmbedding _metaNn;
        [ComponentName(Name = @"hidden_nn")]
        private readonly HiddenHFaceTransformer _hiddenNn;
        [ComponentName(Name = @"output_nn")]
        private readonly DecoderLinear _outputNn;
        // peptdeep's modloss_nn = ModuleList([Hidden_HFace_Transformer(1 layer), Decoder_Linear]),
        // registered only so the checkpoint's modloss keys load.
        // ReSharper disable once NotAccessedField.Local
        [ComponentName(Name = @"modloss_nn")]
        private readonly ModuleList<nn.Module<Tensor, Tensor>> _modlossNn;

        /// <param name="dropout">The dropout rate.</param>
        /// <param name="acquisitionWidth">The acquisition layer's input columns (<see cref="AcquisitionVocabulary.Width"/>).</param>
        public ModelMs2Bert(double dropout = 0.1, int acquisitionWidth = -1)
            : base(nameof(ModelMs2Bert))
        {
            _dropout = nn.Dropout(dropout);
            _inputNn = new InputAaModPositionalEncoding(HIDDEN - META_DIM);
            _metaNn = new MetaEmbedding(META_DIM, acquisitionWidth < 0 ? AcquisitionVocabulary.DEFAULT.Width : acquisitionWidth);
            _hiddenNn = new HiddenHFaceTransformer(HIDDEN, NUM_LAYERS, dropout);
            _outputNn = new DecoderLinear(HIDDEN, PeptdeepConstants.NUM_NON_MODLOSS_FRAG_TYPES);
            _modlossNn = nn.ModuleList<nn.Module<Tensor, Tensor>>(
                new HiddenHFaceTransformer(HIDDEN, 1, dropout),
                new DecoderLinear(HIDDEN, PeptdeepConstants.NUM_MODLOSS_FRAG_TYPES));
            RegisterComponents();
        }

        /// <param name="aaIndices">The amino acid indices.</param>
        /// <param name="modX">The modification features.</param>
        /// <param name="charges">The scaled charges.</param>
        /// <param name="nces">The scaled NCEs.</param>
        /// <param name="metaFeatures">The one-hot instrument, activation and analyzer (<see cref="MetaEmbedding"/>).</param>
        public override Tensor forward(Tensor aaIndices, Tensor modX, Tensor charges, Tensor nces, Tensor metaFeatures)
        {
            var inX = _dropout.call(_inputNn.call(aaIndices, modX));
            var meta = _metaNn.call(charges, nces, metaFeatures).unsqueeze(1).repeat(1, inX.shape[1], 1);
            inX = cat(new[] { inX, meta }, 2);

            using Scalar alpha = 1;
            using Scalar scale = RESIDUAL_SCALE;
            var hiddenX = _dropout.call(_hiddenNn.call(inX).add(inX * scale, alpha));
            var outX = _outputNn.call(hiddenX);

            var modloss = zeros(outX.shape[0], outX.shape[1], PeptdeepConstants.NUM_MODLOSS_FRAG_TYPES,
                dtype: outX.dtype, device: outX.device);
            outX = cat(new[] { outX, modloss }, 2);
            return outX[TensorIndex.Colon, TensorIndex.Slice(OUTPUT_OFFSET), TensorIndex.Colon];
        }
    }
}
