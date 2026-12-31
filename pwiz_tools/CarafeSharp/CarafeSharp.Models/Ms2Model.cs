/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 * AI assistance: Codex (GPT-6) <noreply .at. openai.com>
 *
 * Based on Carafe (https://github.com/maccoss/carafe) src/main/resources/py/v2/models.py
 *   (pDeepModel), itself extracted from AlphaPeptDeep (https://github.com/MannLabs/alphapeptdeep),
 *   Apache-2.0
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
using System.IO;
using System.Linq;
using pwiz.CarafeSharp.Core;
using pwiz.CarafeSharp.Models.Modules;
using TorchSharp;
using static TorchSharp.torch;

namespace pwiz.CarafeSharp.Models
{
    /// <summary>
    /// The AlphaPeptDeep MS2 intensity model: loading, prediction, and the network itself for
    /// fine-tuning.
    /// </summary>
    public sealed class Ms2Model : IDisposable
    {
        public const int DEFAULT_BATCH_SIZE = 512;

        /// <summary>Metadata key recording whether a saved model's modloss branch runs.</summary>
        public const string MASK_MODLOSS_KEY = @"mask_modloss";

        /// <summary>
        /// Loads the pretrained generic MS2 model. Its modloss branch carries trained weights
        /// (the archive's <c>generic/ms2.pth.param.yaml</c> records <c>mask_modloss: false</c>),
        /// so <paramref name="maskModloss"/> false predicts neutral-loss ions with it, as
        /// peptdeep's phospho mode does; true is general mode, where the four columns are zeros.
        /// </summary>
        public static Ms2Model FromPretrained(PretrainedModels pretrained, Device device, bool maskModloss = true)
        {
            var weights = StateDict.ReadPthFromZip(pretrained.ZipPath, PretrainedModels.MS2_ENTRY);
            return Create(weights, device, null, maskModloss);
        }

        /// <summary>
        /// Loads a PyTorch checkpoint, such as the <c>ms2_model.pt</c> Carafe writes after
        /// fine-tuning.
        /// </summary>
        public static Ms2Model FromPthFile(string path, Device device, bool maskModloss = true)
        {
            return Create(StateDict.ReadPthFile(path), device, null, maskModloss);
        }

        /// <summary>
        /// Loads a model saved with <see cref="Save"/>. <paramref name="maskModloss"/> null takes
        /// the mode the model was saved in, so a model fine-tuned in one mode predicts in that
        /// mode; a caller that knows the mode its run asks for passes it, since that is what the
        /// library it predicts must hold.
        /// </summary>
        public static Ms2Model FromSafetensors(string path, Device device, bool? maskModloss = null)
        {
            var metadata = StateDict.ReadSafetensorsMetadata(path);
            return Create(StateDict.ReadSafetensors(path), device, AcquisitionVocabulary.FromMetadata(metadata),
                maskModloss ?? ReadMaskModloss(metadata) ?? true);
        }

        /// <summary>Loads a <c>.safetensors</c> model, or else a PyTorch checkpoint.</summary>
        public static Ms2Model FromFile(string path, Device device, bool? maskModloss = null)
        {
            return ModelFiles.IsSafetensors(path)
                ? FromSafetensors(path, device, maskModloss)
                : FromPthFile(path, device, maskModloss ?? true);
        }

        /// <summary>
        /// The mode a saved model records, or null where it records none: a PyTorch checkpoint, or
        /// a model saved before the key existed. For a caller reporting the mode it overrides.
        /// </summary>
        public static bool? ReadSavedMaskModloss(string path)
        {
            return ModelFiles.IsSafetensors(path) ? ReadMaskModloss(StateDict.ReadSafetensorsMetadata(path)) : null;
        }

        /// <summary><see cref="MASK_MODLOSS_KEY"/> of a saved model's metadata, or null.</summary>
        private static bool? ReadMaskModloss(Dictionary<string, string> metadata)
        {
            return metadata.TryGetValue(MASK_MODLOSS_KEY, out string saved) ? bool.Parse(saved) : null;
        }

        /// <param name="weights">The state dict.</param>
        /// <param name="device">Where the model runs.</param>
        /// <param name="stored">
        /// The activations and analyzers the weights' acquisition layer has columns for, as a
        /// CarafeSharp model's metadata records them, or null. Weights without the layer (peptdeep's
        /// pretrained model, a Carafe checkpoint) get it at zero; a stored list gains a zero column
        /// for each known value it lacks.
        /// </param>
        /// <param name="maskModloss">peptdeep's <c>mask_modloss</c> (<see cref="ModelMs2Bert.MaskModloss"/>).</param>
        private static Ms2Model Create(IReadOnlyDictionary<string, Tensor> weights, Device device, AcquisitionVocabulary stored,
            bool maskModloss)
        {
            var source = new Dictionary<string, Tensor>(weights, StringComparer.Ordinal);
            ModelMs2Bert network = null;
            try
            {
                AcquisitionVocabulary vocabulary;
                if (source.TryGetValue(MetaEmbedding.ACQUISITION_WEIGHT, out var acquisition))
                {
                    // A layer without its list was written by a CarafeSharp network saved directly, in the default order.
                    var held = stored ?? AcquisitionVocabulary.DEFAULT;
                    if (acquisition.shape[1] != held.Width)
                    {
                        throw new InvalidDataException(string.Format(@"The MS2 model's acquisition layer has {0} columns, but its list ({1}) has {2}.",
                            acquisition.shape[1], held, held.Width));
                    }
                    vocabulary = held.WithKnownValues();
                    if (vocabulary.Width > held.Width)
                        source[MetaEmbedding.ACQUISITION_WEIGHT] = PlaceColumns(acquisition, held, vocabulary);
                }
                else
                {
                    vocabulary = AcquisitionVocabulary.DEFAULT;
                    source[MetaEmbedding.ACQUISITION_WEIGHT] = zeros(ModelMs2Bert.META_DIM - 1, vocabulary.Width);
                }
                network = new ModelMs2Bert(acquisitionWidth: vocabulary.Width, maskModloss: maskModloss);
                StateDict.Load(network, source);
                network.to(device);
                network.eval();
                return new Ms2Model(network, device, vocabulary);
            }
            catch
            {
                network?.Dispose();
                throw;
            }
            finally
            {
                // The tensors made here and the loaded weights; by reference, as Tensor.Equals compares contents.
                var loaded = new HashSet<Tensor>(weights.Values, ReferenceEqualityComparer.Instance);
                foreach (var tensor in source.Values.Where(t => !loaded.Contains(t)))
                    tensor.Dispose();
                foreach (var tensor in weights.Values)
                    tensor.Dispose();
            }
        }

        /// <summary>
        /// <paramref name="weight"/>'s columns, laid out by <paramref name="held"/>, moved to their
        /// names' columns in <paramref name="vocabulary"/>, every other column zero.
        /// </summary>
        private static Tensor PlaceColumns(Tensor weight, AcquisitionVocabulary held, AcquisitionVocabulary vocabulary)
        {
            var placed = zeros(weight.shape[0], vocabulary.Width, weight.dtype);
            // The scope holds the column views, so none is finalized during its copy, and disposes them.
            using (no_grad())
            using (NewDisposeScope())
            {
                for (int i = 0; i < held.Activations.Count; i++)
                    placed[TensorIndex.Colon, vocabulary.ActivationColumn(held.Activations[i])].copy_(weight[TensorIndex.Colon, i]);
                for (int i = 0; i < held.Analyzers.Count; i++)
                {
                    placed[TensorIndex.Colon, vocabulary.AnalyzerColumn(held.Analyzers[i])]
                        .copy_(weight[TensorIndex.Colon, held.Activations.Count + i]);
                }
            }
            return placed;
        }

        private Ms2Model(ModelMs2Bert network, Device device, AcquisitionVocabulary vocabulary)
        {
            Network = network;
            Device = device;
            Vocabulary = vocabulary;
        }

        /// <summary>The activations and analyzers the model has acquisition columns for.</summary>
        public AcquisitionVocabulary Vocabulary { get; }

        /// <summary>
        /// True in general mode, where the four modloss columns are exact zeros; false in
        /// phosphorylation mode, where the model predicts neutral-loss ions
        /// (<see cref="ModelMs2Bert.MaskModloss"/>).
        /// </summary>
        public bool MaskModloss
        {
            get { return Network.MaskModloss; }
        }

        internal ModelMs2Bert Network { get; }

        public Device Device { get; }

        /// <summary>
        /// Predicts every request, batching by peptide length. Results are in request order.
        /// </summary>
        public IReadOnlyList<Ms2Prediction> Predict(IReadOnlyList<Ms2Request> requests, int batchSize = DEFAULT_BATCH_SIZE)
        {
            var results = new Ms2Prediction[requests.Count];
            Network.eval();
            using (no_grad())
            {
                foreach (int[] batch in LengthBatches.Split(requests, r => r.Precursor.Peptide.Length, batchSize))
                {
                    var batchRequests = batch.Select(i => requests[i]).ToArray();
                    float[][] intensities = PredictBatch(batchRequests);
                    for (int i = 0; i < batch.Length; i++)
                        results[batch[i]] = new Ms2Prediction(requests[batch[i]].Precursor, intensities[i]);
                }
            }
            return results;
        }

        /// <summary>
        /// Raw network output <c>[batch, nAA - 1, 8]</c> for one same-length batch, on
        /// <see cref="Device"/>, before normalization. Used by training and by the parity tests.
        /// </summary>
        internal Tensor Forward(IReadOnlyList<Ms2Request> batch)
        {
            var peptides = batch.Select(r => r.Precursor.Peptide).ToArray();
            var aa = PeptdeepFeaturizer.AaIndices(peptides).to(Device);
            var mods = PeptdeepFeaturizer.ModFeatures(peptides).to(Device);
            var charges = PeptdeepFeaturizer.Charges(batch.Select(r => r.Precursor.Charge).ToArray()).to(Device);
            var nces = PeptdeepFeaturizer.Nces(batch.Select(r => r.Nce).ToArray()).to(Device);
            var meta = PeptdeepFeaturizer.MetaFeatures(batch, Vocabulary).to(Device);
            return Network.call(aa, mods, charges, nces, meta);
        }

        /// <summary>
        /// Saves the weights as safetensors, with the acquisition list and the modloss mode in the
        /// metadata, readable by <see cref="FromSafetensors"/>.
        /// </summary>
        public void Save(string path)
        {
            var metadata = new Dictionary<string, string>(Vocabulary.ToMetadata(), StringComparer.Ordinal)
            {
                { MASK_MODLOSS_KEY, MaskModloss ? bool.TrueString : bool.FalseString },
            };
            StateDict.WriteSafetensors(Network, path, metadata);
        }

        public void Dispose()
        {
            Network.Dispose();
        }

        private float[][] PredictBatch(IReadOnlyList<Ms2Request> batch)
        {
            using (NewDisposeScope())
            {
                var raw = Forward(batch).cpu();
                long count = raw.shape[0];
                var normalized = NormalizeIntensities(raw);
                float[] flat = normalized.contiguous().data<float>().ToArray();
                int perPrecursor = (int)(flat.Length / count);
                var result = new float[count][];
                for (int i = 0; i < count; i++)
                {
                    result[i] = new float[perPrecursor];
                    Array.Copy(flat, i * perPrecursor, result[i], 0, perPrecursor);
                }
                return result;
            }
        }

        // Normalize each precursor over all fragment types. The caller owns the tensor dispose scope.
        internal static Tensor NormalizeIntensities(Tensor raw)
        {
            // Scalars are not tracked by NewDisposeScope. Keep them alive through both the
            // comparison and masked_fill calls (dotnet/TorchSharp#1583).
            using Scalar zero = 0;
            using Scalar one = 1;
            using Scalar threshold = PeptdeepConstants.MIN_INTENSITY;
            long count = raw.shape[0];
            var apex = raw.reshape(count, -1).amax(new long[] { 1 });
            apex = apex.masked_fill(apex <= zero, one);
            var normalized = raw / apex.view(count, 1, 1);
            return normalized.masked_fill(normalized < threshold, zero);
        }
    }
}
