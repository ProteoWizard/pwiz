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
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace pwiz.Skyline.Model.AuditLog
{
    /// <summary>
    /// Writes a message as its English template with each argument in the place of its
    /// placeholder, as in "Removed {12:int} empty peptides", and reads it back. The arguments of a
    /// template are numbered in the order they appear in the English text, so that this says the
    /// template is "Removed {0:int} empty peptides" and its argument is 12.
    /// <para>What is in braces is a value, a colon and its type. The type follows the last colon,
    /// so a value may hold colons. A string has no type unless it holds a colon, as in
    /// "{a:b:string}". A nested message is written the same way inside its braces, as in
    /// "{Peptide Settings:msg}", and a list as its items, each in braces, as in
    /// "{{a}{b}:list}". Anywhere, a backslash or a brace that is only text has a backslash before
    /// it, and a control character, which XML cannot hold, is "\x" and four hex digits.</para>
    /// </summary>
    public static class AuditLogMessageText
    {
        private const char ESCAPE = '\\';
        private const char CONTROL_CHAR = 'x';
        private const int CONTROL_CHAR_DIGITS = 4;
        private const char TYPE_SEPARATOR = ':';

        public static string Format(AuditLogMessage message)
        {
            var result = new StringBuilder();
            AppendMessage(result, message);
            return result.ToString();
        }

        public static AuditLogMessage Parse(string text)
        {
            var parser = new Parser(text);
            return parser.ReadMessage();
        }

        private static void AppendMessage(StringBuilder result, AuditLogMessage message)
        {
            if (message.IsPlainText)
            {
                AppendEscaped(result, message.Template.InvariantTemplate);
                return;
            }
            foreach (var part in message.Template.GetParts())
            {
                if (part.Text != null)
                    AppendEscaped(result, part.Text);
                else
                    AppendArgument(result, message.Template.GetArgumentType(part.ArgumentIndex),
                        part.ArgumentIndex < message.Arguments.Count ? message.Arguments[part.ArgumentIndex] : null);
            }
        }

        private static void AppendArgument(StringBuilder result, ArgumentType type, object value)
        {
            result.Append('{');
            if (value is AuditLogMessage message)
            {
                AppendMessage(result, message);
                type = ArgumentType.MESSAGE;
            }
            else if (value is IEnumerable items && !(value is string))
            {
                foreach (var item in items)
                    AppendArgument(result, ArgumentType.STRING, item);
                type = ArgumentType.LIST;
            }
            else
            {
                var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
                AppendEscaped(result, text);
                // Text given for a nested message or a list is only a string
                if (type == ArgumentType.MESSAGE || type == ArgumentType.LIST)
                    type = ArgumentType.STRING;
                if (type == ArgumentType.STRING && text.IndexOf(TYPE_SEPARATOR) < 0)
                    type = null;
            }
            if (type != null)
                result.Append(TYPE_SEPARATOR).Append(type.Name);
            result.Append('}');
        }

        private static void AppendEscaped(StringBuilder result, string text)
        {
            foreach (var c in text)
            {
                if (c < ' ' && c != '\r' && c != '\n' && c != '\t')
                {
                    result.Append(ESCAPE).Append(CONTROL_CHAR)
                        .Append(((int) c).ToString(@"X" + CONTROL_CHAR_DIGITS, CultureInfo.InvariantCulture));
                    continue;
                }
                if (c == ESCAPE || c == '{' || c == '}')
                    result.Append(ESCAPE);
                result.Append(c);
            }
        }

        private class Parser
        {
            private readonly string _text;
            private int _position;

            public Parser(string text)
            {
                _text = text;
            }

            public AuditLogMessage ReadMessage()
            {
                return ReadContent(false).ToMessage();
            }

            /// <summary>
            /// Reads text and arguments up to the end, or in an argument up to its closing brace.
            /// </summary>
            private Content ReadContent(bool isArgument)
            {
                var content = new Content();
                while (_position < _text.Length)
                {
                    var c = _text[_position++];
                    switch (c)
                    {
                        case ESCAPE:
                            content.AppendChar(ReadEscapedChar());
                            break;
                        case '{':
                            content.AddArgument(ReadContent(true).ToArgument());
                            break;
                        case '}':
                            if (!isArgument)
                                throw NewFormatException();
                            return content;
                        case TYPE_SEPARATOR:
                            content.AppendTypeSeparator();
                            break;
                        default:
                            content.AppendChar(c);
                            break;
                    }
                }
                if (isArgument)
                    throw NewFormatException();
                return content;
            }

            private char ReadEscapedChar()
            {
                if (_position >= _text.Length)
                    throw NewFormatException();
                var c = _text[_position++];
                if (c != CONTROL_CHAR)
                    return c;
                if (_position + CONTROL_CHAR_DIGITS > _text.Length ||
                    !int.TryParse(_text.Substring(_position, CONTROL_CHAR_DIGITS), NumberStyles.AllowHexSpecifier,
                        CultureInfo.InvariantCulture, out var code))
                    throw NewFormatException();
                _position += CONTROL_CHAR_DIGITS;
                return (char) code;
            }

            private FormatException NewFormatException()
            {
                return new FormatException(string.Format(CultureInfo.InvariantCulture,
                    @"Unexpected character or end of audit log message at position {0}: {1}", _position, _text));
            }
        }

        private class Argument
        {
            public Argument(ArgumentType type, object value)
            {
                Type = type;
                Value = value;
            }

            public ArgumentType Type { get; }
            public object Value { get; }
        }

        /// <summary>
        /// Text and arguments in the order they were read.
        /// </summary>
        private class Content
        {
            private readonly StringBuilder _template = new StringBuilder();
            private readonly List<Argument> _arguments = new List<Argument>();
            /// <summary>
            /// The text since the last argument.
            /// </summary>
            private readonly StringBuilder _text = new StringBuilder();
            private int _typeSeparator = -1;

            public void AppendChar(char c)
            {
                _text.Append(c);
            }

            public void AppendTypeSeparator()
            {
                _typeSeparator = _text.Length;
                _text.Append(TYPE_SEPARATOR);
            }

            public void AddArgument(Argument argument)
            {
                FlushText();
                _template.Append(argument.Type.Placeholder(_arguments.Count));
                _arguments.Add(argument);
            }

            private void FlushText()
            {
                _template.Append(AuditLogMessage.EscapeTemplateText(_text.ToString()));
                _text.Clear();
                _typeSeparator = -1;
            }

            public AuditLogMessage ToMessage()
            {
                FlushText();
                return AuditLogMessage.FromTemplate(_template.ToString(), _arguments.Select(argument => argument.Value));
            }

            public Argument ToArgument()
            {
                var type = ArgumentType.STRING;
                if (_typeSeparator >= 0)
                {
                    // A type of a later version shows as the text of its value
                    type = ArgumentType.FromName(_text.ToString(_typeSeparator + 1, _text.Length - _typeSeparator - 1)) ??
                           ArgumentType.STRING;
                    _text.Length = _typeSeparator;
                }
                if (type == ArgumentType.LIST)
                    return new Argument(type, _arguments.Select(argument => argument.Value).ToArray());
                if (type == ArgumentType.MESSAGE || _arguments.Count > 0)
                    return new Argument(ArgumentType.MESSAGE, ToMessage());
                return new Argument(type, type.ParseValue(_text.ToString()));
            }
        }
    }
}
