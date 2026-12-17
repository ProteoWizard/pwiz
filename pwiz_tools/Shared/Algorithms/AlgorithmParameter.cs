/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.1) <noreply .at. anthropic.com>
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

namespace pwiz.Algorithms
{
    /// <summary>
    /// How the host should edit and validate one algorithm parameter. Parameter values themselves
    /// always travel as strings (invariant culture for numbers) so that the host can store them in
    /// its settings and audit trail without the contract knowing the algorithm's types.
    /// </summary>
    public enum AlgorithmParameterType
    {
        text,
        number,
        boolean,
        /// <summary>
        /// One of <see cref="AlgorithmParameter.Choices"/>.
        /// </summary>
        choice,
        /// <summary>
        /// The name of a sample annotation (replicate annotation, metadata column) in the host's
        /// data set. The host offers the annotations it has and, when the parameter is the
        /// algorithm's batch parameter, copies each sample's value into <see cref="SampleInfo.BatchId"/>.
        /// </summary>
        sample_annotation,
        /// <summary>
        /// The name of a protein (molecule list) in the host's data set, e.g. a marker panel.
        /// </summary>
        protein_list,
    }

    /// <summary>
    /// Describes one parameter an algorithm accepts, so that the host can build a generic editor,
    /// validate input, and serialize the chosen value. Names are stable identifiers; display
    /// text is free-form and may be localized by the implementation.
    /// </summary>
    /// <param name="Name">Stable identifier used as the key in the parameter dictionary passed to
    /// the algorithm and in the host's saved settings. Must not change between versions.</param>
    /// <param name="DisplayName">Label shown to users.</param>
    /// <param name="Type">How the host edits and validates the value.</param>
    /// <param name="Description">One or two sentences for a tooltip; may be null.</param>
    /// <param name="DefaultValue">Value used when the user has not set one, or null for no default.
    /// The host passes the default to the algorithm explicitly; the algorithm need not re-apply it.</param>
    /// <param name="Choices">Allowed values for <see cref="AlgorithmParameterType.choice"/>; null or
    /// empty otherwise.</param>
    /// <param name="IsRequired">True when the algorithm cannot run without a value and there is no
    /// default.</param>
    public sealed record AlgorithmParameter(
        string Name,
        string DisplayName,
        AlgorithmParameterType Type,
        string Description = null,
        string DefaultValue = null,
        IReadOnlyList<string> Choices = null,
        bool IsRequired = false)
    {
        public override string ToString()
        {
            return $@"{Name} ({Type})";
        }
    }
}
