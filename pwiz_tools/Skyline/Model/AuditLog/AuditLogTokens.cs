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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Resources;
using System.Text.RegularExpressions;
using System.Threading;
using pwiz.BiblioSpec;
using pwiz.Common.DataBinding;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Results.Spectra;
using pwiz.Skyline.Util.Extensions;

namespace pwiz.Skyline.Model.AuditLog
{
    /// <summary>
    /// Renders the tokens built by <see cref="AuditLogFormat"/> for a culture, and builds the
    /// tokens for text whose structure only Skyline understands.
    /// </summary>
    public static class AuditLogTokens
    {
        private static readonly Regex REGEX_NUMBER = new Regex(@"^-?([0-9]+(\.[0-9]*)?|\.[0-9]+)(E[-+]?[0-9]+)?$");

        /// <summary>
        /// The assemblies whose resources a format token may name.
        /// </summary>
        private static readonly Assembly[] RESOURCE_ASSEMBLIES =
        {
            typeof(AuditLogTokens).Assembly,
            typeof(ColumnCaption).Assembly,
            typeof(AuditLogFormat).Assembly,
            typeof(ScoreType).Assembly
        };

        private static readonly ConcurrentDictionary<string, ResourceManager[]> RESOURCE_MANAGERS =
            new ConcurrentDictionary<string, ResourceManager[]>();

        /// <summary>
        /// The types a value token may hold, by the name written in the token, each with the
        /// function that turns the invariant text of a value into the text shown for it in the
        /// current language. The names are written into audit logs and cannot be changed.
        /// </summary>
        private static readonly IDictionary<string, Func<string, string>> VALUE_TYPES = new Dictionary<string, Func<string, string>>
        {
            { SpectrumClassFilter.AUDIT_LOG_VALUE_TYPE, SpectrumClassFilter.GetAuditLogDisplayText }
        };

        /// <summary>
        /// Log text for delimited text a user pasted or typed, such as a transition list, read with
        /// the number format it was written in. Decimal numbers are stored invariant and displayed
        /// in the number format of the culture showing them. A line separated by the list separator
        /// of its culture (comma, or semicolon where comma is the decimal separator) is displayed
        /// with the list separator of the culture showing it. Everything else is kept as written.
        /// </summary>
        public static string DelimitedText(IEnumerable<string> lines, char separator, IFormatProvider formatProvider)
        {
            var isListSeparator = separator == TextUtil.GetCsvSeparator(formatProvider);
            return TextUtil.LineSeparate(lines.Select(line =>
            {
                var fields = line.ParseDsvFields(separator).Select(field => FromNumberText(field, formatProvider));
                return isListSeparator ? AuditLogFormat.List(fields) : fields.ToDsvLine(separator);
            }));
        }

        /// <summary>
        /// Log text for a string from the given resources in the current language, for code that
        /// has only the text of a choice and not its resource key. The text is logged as is when
        /// no resource has it, e.g. a name the user typed.
        /// </summary>
        public static string FromLocalizedText(ResourceManager resourceManager, string text)
        {
            return FromLocalizedText(text, resourceManager);
        }

        /// <summary>
        /// Log text for a string from the first of several resources that has it in the current
        /// language, or the text as is.
        /// </summary>
        public static string FromLocalizedText(string text, params ResourceManager[] resourceManagers)
        {
            foreach (var resourceManager in resourceManagers)
            {
                var key = FindResourceKey(resourceManager, text, CultureInfo.CurrentUICulture);
                if (key != null)
                    return AuditLogFormat.Format(resourceManager, key);
            }
            return text;
        }

        /// <summary>
        /// Log text for a decimal number already formatted in the current culture, or the text as
        /// is if it is not one.
        /// </summary>
        public static string FromNumberText(string text, IFormatProvider formatProvider)
        {
            var decimalSeparator = NumberFormatInfo.GetInstance(formatProvider).NumberDecimalSeparator;
            return IsDecimalText(text, decimalSeparator) ? AuditLogFormat.Number(text.Replace(decimalSeparator, @".")) : text;
        }

        private static bool IsDecimalText(string text, string decimalSeparator)
        {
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

        public static string ParseNumber(string invariantText, CultureInfo cultureUI)
        {
            return LocalizeNumberText(invariantText, GetFormatCulture(cultureUI)) ?? invariantText;
        }

        /// <summary>
        /// A decimal number written in the invariant culture, written with the separators of
        /// another culture but the same digits. Reformatting the parsed value instead would make
        /// the text depend on the .NET version: .NET Framework wrote doubles with 15 significant
        /// digits, .NET Core with as many as 17. Returns null for text that is not such a number.
        /// </summary>
        public static string LocalizeNumberText(string invariantText, IFormatProvider formatProvider)
        {
            if (!REGEX_NUMBER.IsMatch(invariantText))
                return null;
            var numberFormat = NumberFormatInfo.GetInstance(formatProvider);
            return invariantText.Replace(@".", numberFormat.NumberDecimalSeparator)
                .Replace(@"-", numberFormat.NegativeSign);
        }

        public static string ParseFormat(string input, LogLevel logLevel, CultureInfo cultureUI, SrmDocument.DOCUMENT_TYPE docType)
        {
            var parts = AuditLogFormat.SplitEscaped(input);
            var format = GetResourceString(parts[0], cultureUI);
            if (format == null)
            {
                // A resource this version does not have, written by a later version
                return parts[0].Substring(parts[0].IndexOf(AuditLogFormat.KEY_SEPARATOR) + 1);
            }
            var args = parts.Skip(1).Select(arg => (object) LogMessage.ParseLogString(arg, logLevel, cultureUI, docType)).ToArray();
            return args.Length == 0 ? format : string.Format(format, args);
        }

        public static string ParseList(string input, LogLevel logLevel, CultureInfo cultureUI, SrmDocument.DOCUMENT_TYPE docType)
        {
            if (input.Length == 0)
                return string.Empty;
            var items = AuditLogFormat.SplitEscaped(input).Select(item => LogMessage.ParseLogString(item, logLevel, cultureUI, docType));
            return items.ToDsvLine(TextUtil.GetCsvSeparator(GetFormatCulture(cultureUI)));
        }

        /// <summary>
        /// Text for a value token, as its type shows the value in the language of
        /// <paramref name="cultureUI"/>, or the invariant text for a type this version does not have.
        /// </summary>
        public static string ParseValue(string input, CultureInfo cultureUI)
        {
            var parts = AuditLogFormat.SplitEscaped(input);
            var invariantText = parts[parts.Count - 1];
            if (parts.Count != 2 || !VALUE_TYPES.TryGetValue(parts[0], out var getDisplayText))
                return invariantText;
            var thread = Thread.CurrentThread;
            var originalCulture = thread.CurrentCulture;
            var originalUICulture = thread.CurrentUICulture;
            try
            {
                thread.CurrentUICulture = cultureUI;
                thread.CurrentCulture = GetFormatCulture(cultureUI);
                return getDisplayText(invariantText);
            }
            finally
            {
                thread.CurrentCulture = originalCulture;
                thread.CurrentUICulture = originalUICulture;
            }
        }

        /// <summary>
        /// The culture numbers are formatted in. Text for the invariant culture (the English text
        /// stored in the document and hashed) always uses invariant numbers. Otherwise the
        /// thread's format culture, as for any other number Skyline displays.
        /// </summary>
        private static CultureInfo GetFormatCulture(CultureInfo cultureUI)
        {
            return Equals(cultureUI, CultureInfo.InvariantCulture) ? CultureInfo.InvariantCulture : CultureInfo.CurrentCulture;
        }

        /// <summary>
        /// Looks up a resource named like "Skyline.Model.ModelResources:Key", or returns null if
        /// there is no such resource.
        /// </summary>
        private static string GetResourceString(string resourceKey, CultureInfo cultureUI)
        {
            var keyStart = resourceKey.IndexOf(AuditLogFormat.KEY_SEPARATOR);
            if (keyStart <= 0)
                return null;
            var resourceManagers = RESOURCE_MANAGERS.GetOrAdd(AuditLogFormat.RESOURCE_PREFIX + resourceKey.Substring(0, keyStart), FindResourceManagers);
            var key = resourceKey.Substring(keyStart + 1);
            return resourceManagers.Select(resourceManager => resourceManager.GetString(key, cultureUI))
                .FirstOrDefault(text => text != null);
        }

        /// <summary>
        /// Returns a resource manager for each assembly with resources of the given name. More
        /// than one assembly may use the same name, e.g. pwiz.Common.Properties.Resources.
        /// </summary>
        private static ResourceManager[] FindResourceManagers(string baseName)
        {
            var resourceName = baseName + @".resources";
            return RESOURCE_ASSEMBLIES.Where(a => a.GetManifestResourceNames().Contains(resourceName))
                .Select(a => new ResourceManager(baseName, a)).ToArray();
        }
    }
}
