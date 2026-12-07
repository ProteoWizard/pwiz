/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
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
using pwiz.Skyline.Util.Extensions;
using SkylineTool;

namespace pwiz.Skyline.ToolsUI
{
    /// <summary>
    /// A failed <see cref="IJsonToolService"/> call, with its message in two forms: <see cref="UserMessage"/>,
    /// localized and fit to show the person at Skyline, and <see cref="Instruction"/>, which tells an LLM what was
    /// wrong and what to do next. JsonToolServer sends the user's text as the JSON-RPC error's message, which is what
    /// an external tool shows, and the instruction in its data, which the AI Connector returns to the LLM instead.
    /// </summary>
    public class JsonToolException : Exception
    {
        /// <summary>A failure of the call's arguments (<see cref="JsonToolConstants.ERROR_INVALID_PARAMS"/>).</summary>
        public JsonToolException(LlmInstruction instruction, string userMessage = null, Exception innerException = null)
            : this(JsonToolConstants.ERROR_INVALID_PARAMS, instruction, userMessage, innerException)
        {
        }

        /// <param name="code">The JSON-RPC error code (see <see cref="JsonToolConstants"/>)</param>
        /// <param name="instruction">What was wrong and what to do next, for an LLM</param>
        /// <param name="userMessage">The localized text for a person, or null where none is written yet, in which case
        /// <see cref="Exception.Message"/> falls back to the instruction</param>
        /// <param name="innerException">The exception that caused this one, if any</param>
        public JsonToolException(int code, LlmInstruction instruction, string userMessage = null,
            Exception innerException = null)
            : base(userMessage ?? instruction.Value, innerException)
        {
            Code = code;
            Instruction = instruction;
            UserMessage = userMessage;
        }

        /// <summary>The JSON-RPC error code.</summary>
        public int Code { get; }

        /// <summary>The text for an LLM: what was wrong and what to do next.</summary>
        public LlmInstruction Instruction { get; }

        /// <summary>The localized text for a person, or null where none has been written yet.</summary>
        public string UserMessage { get; }
    }
}
