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
using System.Globalization;
using System.Linq;
using System.Resources;
using System.Text;

namespace pwiz.Common.SystemUtil
{
    /// <summary>
    /// Builds the expansion tokens that let audit log text be stored independent of the language
    /// and number format it was created in. Skyline renders them for a culture when it displays
    /// the log. Text built at the time of a change must never contain a localized string or a
    /// number formatted in the current culture: use these tokens instead, so that the same change
    /// reads correctly in every language.
    /// <para>The format and list tokens hold other log text, which may itself contain tokens, so
    /// their input is escaped and runs to the first unescaped closing brace. The value token's
    /// input is escaped the same way, because the text a type is written as may hold braces.</para>
    /// </summary>
    public static class AuditLogFormat
    {
        public const char ESCAPE = '\\';
        public const char SEPARATOR = '|';
        /// <summary>
        /// Separates a resource base name from the key, which may itself contain periods, as in
        /// the "colName.HeaderText" keys of a form's resources.
        /// </summary>
        public const char KEY_SEPARATOR = ':';

        /// <summary>
        /// Format tokens name their resource file by its base name relative to this prefix, so
        /// that code can log text whose resources live with a UI it does not reference.
        /// </summary>
        public const string RESOURCE_PREFIX = @"pwiz.";

        /// <summary>
        /// Log text for a number written in the invariant culture, displayed in the number
        /// format of the culture showing it.
        /// </summary>
        public static string Number(string invariantText)
        {
            return AuditLogParseHelper.GetParseString(ParseStringType.number, invariantText);
        }

        /// <summary>
        /// Log text for a number written in the invariant culture, displayed with a .NET format
        /// string such as "F04". The log text holds the number as it is given. The format cannot
        /// have colons, braces or backslashes.
        /// </summary>
        public static string Number(string invariantText, string format)
        {
            return Message(@"{" + invariantText + @":double:" + format + @"}");
        }

        /// <summary>
        /// Log text that holds all of the digits of a number, displayed with a .NET format string
        /// such as "F04", or with all of its digits for a null format.
        /// </summary>
        public static string Number(double value, string format = null)
        {
            var invariantText = value.ToString(CultureInfo.InvariantCulture);
            return format == null ? Number(invariantText) : Number(invariantText, format);
        }

        /// <summary>
        /// Log text for a resource string formatted with arguments, looked up in the language that
        /// displays it. Each argument is converted with <see cref="ToLogText"/>, so numbers get
        /// number tokens and strings are taken as log text that may already contain tokens.
        /// </summary>
        public static string Format(ResourceManager resourceManager, string key, params object[] args)
        {
            var baseName = resourceManager.BaseName;
            if (!baseName.StartsWith(RESOURCE_PREFIX) || resourceManager.GetString(key, CultureInfo.InvariantCulture) == null)
                throw new ArgumentException($@"Resource {baseName}.{key} cannot be used in audit log text");
            var parts = new[] { baseName.Substring(RESOURCE_PREFIX.Length) + KEY_SEPARATOR + key }.Concat(args.Select(ToLogText));
            return GetEscapedParseString(ParseStringType.format, parts);
        }

        /// <summary>
        /// Log text for a list of items separated by the list separator of the culture showing it.
        /// </summary>
        public static string List(IEnumerable<object> items)
        {
            return GetEscapedParseString(ParseStringType.list, items.Select(ToLogText));
        }

        /// <summary>
        /// Log text for a value of a type that Skyline knows how to display, stored as the text the
        /// type is written as independent of language and displayed as the type shows itself in the
        /// language showing the log. Shows the invariant text where the type is not known.
        /// </summary>
        public static string Value(string typeName, string invariantText)
        {
            return GetEscapedParseString(ParseStringType.value, new[] { typeName, invariantText });
        }

        /// <summary>
        /// Log text for a message written as its English template with its arguments in place.
        /// </summary>
        public static string Message(string messageText)
        {
            return GetEscapedParseString(ParseStringType.message, new[] { messageText });
        }

        /// <summary>
        /// Log text for the list separator alone, as between charges in "++, +5".
        /// </summary>
        public static string ListSeparator()
        {
            // A list of two empty items displays as the list separator alone
            return List(new object[] { string.Empty, string.Empty });
        }

        /// <summary>
        /// Converts a value to log text without any dependence on the current culture.
        /// </summary>
        public static string ToLogText(object obj)
        {
            switch (obj)
            {
                case null:
                    return string.Empty;
                case string s:
                    return s;
                case double d:
                    return Number(d);
                case float f:
                    return Number(f.ToString(CultureInfo.InvariantCulture));
                case IFormattable formattable:
                    return formattable.ToString(null, CultureInfo.InvariantCulture);
                default:
                    return obj.ToString();
            }
        }

        public static bool IsEscapedParseIndex(int parseIndex)
        {
            return parseIndex == (int) ParseStringType.format || parseIndex == (int) ParseStringType.list ||
                   parseIndex == (int) ParseStringType.value || parseIndex == (int) ParseStringType.message;
        }

        /// <summary>
        /// Splits escaped token input at its unescaped separators and removes the escapes.
        /// </summary>
        public static List<string> SplitEscaped(string input)
        {
            var parts = new List<string>();
            var sb = new StringBuilder();
            for (var i = 0; i < input.Length; i++)
            {
                var c = input[i];
                if (c == ESCAPE && i + 1 < input.Length)
                    sb.Append(input[++i]);
                else if (c == SEPARATOR)
                {
                    parts.Add(sb.ToString());
                    sb.Clear();
                }
                else
                    sb.Append(c);
            }
            parts.Add(sb.ToString());
            return parts;
        }

        private static string GetEscapedParseString(ParseStringType stringType, IEnumerable<string> parts)
        {
            return AuditLogParseHelper.GetParseString(stringType,
                string.Join(SEPARATOR.ToString(), parts.Select(Escape)));
        }

        private static string Escape(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach (var c in text)
            {
                if (c == ESCAPE || c == SEPARATOR || c == '{' || c == '}')
                    sb.Append(ESCAPE);
                sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
