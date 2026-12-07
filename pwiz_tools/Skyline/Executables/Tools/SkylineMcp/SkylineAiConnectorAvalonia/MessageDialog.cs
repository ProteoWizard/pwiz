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
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace SkylineAiConnector
{
    /// <summary>
    /// A modal message with buttons, which Avalonia does not have. Its answer goes to a callback when it
    /// closes: the button's text, or null when the window was closed without one.
    /// </summary>
    internal class MessageDialog : Window
    {
        private string _answer;

        public MessageDialog(string title, string message, params string[] buttons)
        {
            Title = title;
            SizeToContent = SizeToContent.WidthAndHeight;
            CanResize = false;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var buttonPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Spacing = 6
            };
            foreach (string text in buttons)
            {
                var button = new Button { Content = text, MinWidth = 75, HorizontalContentAlignment = HorizontalAlignment.Center };
                button.Click += (sender, e) =>
                {
                    _answer = text;
                    Close();
                };
                buttonPanel.Children.Add(button);
            }

            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 16,
                Children =
                {
                    new TextBlock { Text = message, MaxWidth = 420, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    buttonPanel
                }
            };
        }

        public void Show(Window owner, Action<string> onAnswer)
        {
            Closed += (sender, e) => onAnswer?.Invoke(_answer);
            ShowDialog(owner);
        }
    }
}
