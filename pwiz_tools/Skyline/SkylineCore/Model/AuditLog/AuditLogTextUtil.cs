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
using System.Resources;
using System.Text.RegularExpressions;
using pwiz.Common.DataBinding;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Model.AuditLog
{
    /// <summary>
    /// Finds the text for an audit log, independent of language, of text that was written in the
    /// language or number format of a user.
    /// </summary>
    public static class AuditLogTextUtil
    {
        /// <summary>
        /// Text for delimited text a user pasted or typed, such as a transition list, read with
        /// the number format it was written in. Decimal numbers are displayed in the number format
        /// of the culture showing them. A line separated by the list separator of its culture
        /// (comma, or semicolon where comma is the decimal separator) is displayed with the list
        /// separator of the culture showing it. Everything else is kept as written.
        /// </summary>
        public static ILocalizableText DelimitedText(IEnumerable<string> lines, char separator, IFormatProvider formatProvider)
        {
            var isListSeparator = separator == TextUtil.GetCsvSeparator(formatProvider);
            return LineSeparate(lines.Select(line =>
            {
                var fields = line.ParseDsvFields(separator);
                return isListSeparator
                    ? new LocalizableList(fields.Select(field => FromNumberText(field, formatProvider)))
                    : ConcatenatedText.Join(separator.ToString(), fields.Select(field =>
                        // The decimal separator of a number may be the separator of the fields, but is not shown as written
                        IsDecimalText(field, formatProvider) ? FromNumberText(field, formatProvider) : new ConstantText(field.ToDsvField(separator))));
            }));
        }

        public static ILocalizableText LineSeparate(IEnumerable<ILocalizableText> lines)
        {
            return ConcatenatedText.Join(Environment.NewLine, lines);
        }

        /// <summary>
        /// Text for a string from the first of the given resources that has it in the current
        /// language, for code that has only the text of a choice and not its resource key. The text
        /// is used as is when no resource has it, e.g. a name the user typed.
        /// </summary>
        public static ILocalizableText FromLocalizedText(string text, params ResourceManager[] resourceManagers)
        {
            if (text == null)
                return null;
            foreach (var resourceManager in resourceManagers)
            {
                var key = FindResourceKey(resourceManager, text, CultureInfo.CurrentUICulture);
                if (key != null)
                    return new ResourceText(resourceManager, key);
            }
            return new ConstantText(text);
        }

        /// <summary>
        /// A decimal number already formatted in the current culture, or the text as is if it is
        /// not one.
        /// </summary>
        public static ILocalizableText FromNumberText(string text, IFormatProvider formatProvider)
        {
            return IsDecimalText(text, formatProvider)
                ? new NumberText(text.Replace(NumberFormatInfo.GetInstance(formatProvider).NumberDecimalSeparator, @"."))
                : new ConstantText(text);
        }

        private static bool IsDecimalText(string text, IFormatProvider formatProvider)
        {
            var decimalSeparator = NumberFormatInfo.GetInstance(formatProvider).NumberDecimalSeparator;
            return Regex.IsMatch(text, @"^-?[0-9]+" + Regex.Escape(decimalSeparator) + @"[0-9]+$");
        }

        private static string FindResourceKey(ResourceManager resourceManager, string text, CultureInfo cultureUI)
        {
            if (string.IsNullOrEmpty(text))
                return null;
            // Untranslated strings are only in the invariant resources
            foreach (var culture in new[] { cultureUI, CultureInfo.InvariantCulture })
            {
                var resourceSet = resourceManager.GetResourceSet(culture, true, false);
                if (resourceSet == null)
                    continue;
                foreach (DictionaryEntry entry in resourceSet)
                {
                    var key = (string) entry.Key;
                    if (Equals(entry.Value, text) && Equals(resourceManager.GetString(key, cultureUI), text))
                        return key;
                }
            }
            return null;
        }
    }
}
