/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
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
using System.Collections.Generic;

namespace SkylineAiConnector
{
    /// <summary>
    /// One check box of the setup pane: a chat app the Skyline MCP server can be registered with, and
    /// what to tell the user after registering or removing it.
    /// </summary>
    internal class ChatApp
    {
        public string Name { get; set; }
        public Func<bool> IsInstalled { get; set; }
        public Func<bool> IsRegistered { get; set; }
        public Action Register { get; set; }
        public Action Unregister { get; set; }
        public string RegisteredMessage { get; set; }
        public string RemovedMessage { get; set; }

        /// <summary>
        /// Claude Desktop keeps its config in memory and writes it back on exit, so it must not be
        /// running while its config file is changed.
        /// </summary>
        public bool MustNotBeRunning { get; set; }

        public static IList<ChatApp> All
        {
            get
            {
                return new[]
                {
                    new ChatApp
                    {
                        Name = "Claude Desktop",
                        IsInstalled = ChatAppRegistry.IsClaudeDesktopInstalled,
                        IsRegistered = ChatAppRegistry.IsRegisteredInClaudeDesktop,
                        Register = ChatAppRegistry.AddToClaudeDesktop,
                        Unregister = ChatAppRegistry.RemoveFromClaudeDesktop,
                        RegisteredMessage = "Registered. Start Claude Desktop to activate.",
                        RemovedMessage = "Removed.",
                        MustNotBeRunning = true
                    },
                    new ChatApp
                    {
                        Name = "Claude Code",
                        IsInstalled = ChatAppRegistry.IsClaudeCodeInstalled,
                        IsRegistered = ChatAppRegistry.IsRegisteredInClaudeCode,
                        Register = ChatAppRegistry.AddToClaudeCode,
                        Unregister = ChatAppRegistry.RemoveFromClaudeCode,
                        RegisteredMessage = "Registered. Start a new Claude Code or Code tab session to use it.",
                        RemovedMessage = "Removed. Start a new Claude Code or Code tab session to apply."
                    },
                    new ChatApp
                    {
                        Name = "Codex (ChatGPT)",
                        IsInstalled = ChatAppRegistry.IsCodexInstalled,
                        IsRegistered = ChatAppRegistry.IsRegisteredInCodex,
                        Register = ChatAppRegistry.AddToCodex,
                        Unregister = ChatAppRegistry.RemoveFromCodex,
                        RegisteredMessage = "Registered. Restart Codex to activate.",
                        RemovedMessage = "Removed. Restart Codex to apply."
                    },
                    new ChatApp
                    {
                        // One check box for both: they are both Google's, and Antigravity reads its own file
                        Name = "Gemini / Antigravity",
                        IsInstalled = () => ChatAppRegistry.IsGeminiCliInstalled() || ChatAppRegistry.IsAntigravityInstalled(),
                        IsRegistered = () =>
                            (!ChatAppRegistry.IsGeminiCliInstalled() || ChatAppRegistry.IsRegisteredInGeminiCli()) &&
                            (!ChatAppRegistry.IsAntigravityInstalled() || ChatAppRegistry.IsRegisteredInAntigravity()),
                        Register = () =>
                        {
                            if (ChatAppRegistry.IsGeminiCliInstalled())
                                ChatAppRegistry.AddToGeminiCli();
                            if (ChatAppRegistry.IsAntigravityInstalled())
                                ChatAppRegistry.AddToAntigravity();
                        },
                        Unregister = () =>
                        {
                            if (ChatAppRegistry.IsGeminiCliInstalled())
                                ChatAppRegistry.RemoveFromGeminiCli();
                            if (ChatAppRegistry.IsAntigravityInstalled())
                                ChatAppRegistry.RemoveFromAntigravity();
                        },
                        RegisteredMessage = "Registered.",
                        RemovedMessage = "Removed."
                    },
                    new ChatApp
                    {
                        Name = "VS Code (Copilot)",
                        IsInstalled = ChatAppRegistry.IsVSCodeInstalled,
                        IsRegistered = ChatAppRegistry.IsRegisteredInVSCode,
                        Register = ChatAppRegistry.AddToVSCode,
                        Unregister = ChatAppRegistry.RemoveFromVSCode,
                        RegisteredMessage = "Registered. Restart VS Code to activate.",
                        RemovedMessage = "Removed. Restart VS Code to apply."
                    },
                    new ChatApp
                    {
                        Name = "Cursor",
                        IsInstalled = ChatAppRegistry.IsCursorInstalled,
                        IsRegistered = ChatAppRegistry.IsRegisteredInCursor,
                        Register = ChatAppRegistry.AddToCursor,
                        Unregister = ChatAppRegistry.RemoveFromCursor,
                        RegisteredMessage = "Registered. Restart Cursor to activate.",
                        RemovedMessage = "Removed. Restart Cursor to apply."
                    }
                };
            }
        }
    }
}
