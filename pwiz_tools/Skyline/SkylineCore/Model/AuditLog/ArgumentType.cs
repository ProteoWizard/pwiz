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
using System.IO;
using System.Linq;
using pwiz.Common.Collections;
using pwiz.Common.DataBinding;
using pwiz.CommonMsData;
using pwiz.CommonMsData.RemoteApi;
using pwiz.Skyline.Model.Results.Spectra;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Model.AuditLog
{
    /// <summary>
    /// The type of an argument of a <see cref="MessageTemplate"/>, named in its placeholder, as in
    /// "{0:int}". A placeholder that names no type is a string. The type says how to read an
    /// argument from its text in an audit log. The names are written into audit logs and cannot
    /// be changed.
    /// </summary>
    public class ArgumentType
    {
        public static readonly ArgumentType STRING = new ArgumentType(@"string", text => new ConstantText(text));
        public static readonly ArgumentType INT = new ArgumentType(@"int", ParseInt);
        public static readonly ArgumentType COLUMN_CAPTION = new ArgumentType(@"column_caption", text => new ColumnCaption(text));
        public static readonly ArgumentType DOUBLE = new ArgumentType(@"double", GetNumberText);
        public static readonly ArgumentType BOOL = new ArgumentType(@"bool", GetBoolText);
        public static readonly ArgumentType PATH = new ArgumentType(@"path", GetPathText);
        public static readonly ArgumentType SPECTRUM_FILTER =
            new ArgumentType(SpectrumClassFilter.AUDIT_LOG_VALUE_TYPE, GetSpectrumFilterText);
        /// <summary>
        /// A nested <see cref="AuditLogMessage"/>, which <see cref="AuditLogMessageText"/> reads.
        /// </summary>
        public static readonly ArgumentType MESSAGE = new ArgumentType(@"msg", text => new ConstantText(text));
        /// <summary>
        /// A <see cref="LocalizableList"/>, which <see cref="AuditLogMessageText"/> reads.
        /// </summary>
        public static readonly ArgumentType LIST = new ArgumentType(@"list", text => new ConstantText(text));

        private static readonly IDictionary<string, ArgumentType> TYPES = new[]
        {
            STRING, INT, COLUMN_CAPTION, DOUBLE, BOOL, PATH, SPECTRUM_FILTER, MESSAGE, LIST
        }.ToDictionary(type => type.Name);

        private readonly Func<string, ILocalizableText> _parse;

        private ArgumentType(string name, Func<string, ILocalizableText> parse)
        {
            Name = name;
            _parse = parse;
        }

        private ArgumentType(string name, Func<string, DataSchemaLocalizer, string> getText)
        {
            Name = name;
            _parse = text => new TypedText(this, text, getText);
        }

        public string Name { get; }

        /// <summary>
        /// The type with a name, or null if there is no such type.
        /// </summary>
        public static ArgumentType FromName(string name)
        {
            return name != null && TYPES.TryGetValue(name, out var type) ? type : null;
        }

        public static bool IsKnownTypeName(string name)
        {
            return FromName(name) != null;
        }

        /// <summary>
        /// The type of an argument. Text of a kind that audit logs have no type for is a string.
        /// </summary>
        public static ArgumentType FromArgument(ILocalizableText argument)
        {
            switch (argument)
            {
                case AuditLogMessage _:
                    return MESSAGE;
                case LocalizableList _:
                    return LIST;
                case ColumnCaption _:
                    return COLUMN_CAPTION;
                case TypedText typedText:
                    return typedText.ArgumentType;
                case FormattableText formattableText when formattableText.Value is int:
                    return INT;
                default:
                    return STRING;
            }
        }

        /// <summary>
        /// The text of an argument that its type reads it from.
        /// </summary>
        public static string GetInvariantText(ILocalizableText argument)
        {
            switch (argument)
            {
                case ColumnCaption columnCaption:
                    return columnCaption.InvariantCaption;
                case TypedText typedText:
                    return typedText.InvariantText;
                default:
                    return argument?.GetText(DataSchemaLocalizer.INVARIANT) ?? string.Empty;
            }
        }

        public ILocalizableText ParseArgument(string invariantText)
        {
            return _parse(invariantText);
        }

        /// <summary>
        /// The text of a placeholder for an argument of this type, e.g. "{1:int}".
        /// </summary>
        public string Placeholder(int index)
        {
            return this == STRING
                ? string.Format(CultureInfo.InvariantCulture, @"{{{0}}}", index)
                : string.Format(CultureInfo.InvariantCulture, @"{{{0}:{1}}}", index, Name);
        }

        public override string ToString()
        {
            return Name;
        }

        private static ILocalizableText ParseInt(string text)
        {
            // Text a number would not be written as is kept as it is
            return int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i) &&
                   i.ToString(CultureInfo.InvariantCulture) == text
                ? new FormattableText(i)
                : new ConstantText(text);
        }

        /// <summary>
        /// A number is shown with the same digits in the format of the language, so that trailing
        /// zeros are kept.
        /// </summary>
        private static string GetNumberText(string text, DataSchemaLocalizer localizer)
        {
            var localized = AuditLogTokens.LocalizeNumberText(text, localizer.FormatProvider);
            if (localized != null)
                return localized;
            return double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var number)
                ? number.ToString(localizer.FormatProvider)
                : text;
        }

        private static string GetBoolText(string text, DataSchemaLocalizer localizer)
        {
            if (!bool.TryParse(text, out var b))
                return text;
            return AuditLogStrings.ResourceManager.GetString(
                b ? @"LogMessage_LocalizeValue_True" : @"LogMessage_LocalizeValue_False", localizer.Language);
        }

        /// <summary>
        /// A path is shown as the file name alone except in the details of an entry.
        /// </summary>
        private static string GetPathText(string path, DataSchemaLocalizer localizer)
        {
            var logLevel = (localizer as AuditLogLocalizer)?.LogLevel ?? LogLevel.all_info;
            if (logLevel == LogLevel.all_info && !AuditLogEntry.ConvertPathsToFileNames)
                return path;

            // Remote URLs (e.g. waters_connect:, unifi:, ardia:) are not filesystem paths and can
            // exceed the Windows MAX_PATH limit, so DirectoryInfo would throw. Use the remote file name.
            if (MsDataFileUri.IsRemoteUrl(path))
                return ((RemoteUrl) MsDataFileUri.Parse(path)).GetFileName();

            return new DirectoryInfo(path).Name;
        }

        private static string GetSpectrumFilterText(string filterString, DataSchemaLocalizer localizer)
        {
            return localizer.CallWithCultureInfo(() => SpectrumClassFilter.GetAuditLogDisplayText(filterString));
        }

        /// <summary>
        /// A value held as its invariant text, which its type shows in each language.
        /// </summary>
        private class TypedText : ILocalizableText
        {
            private readonly Func<string, DataSchemaLocalizer, string> _getText;

            public TypedText(ArgumentType argumentType, string invariantText, Func<string, DataSchemaLocalizer, string> getText)
            {
                ArgumentType = argumentType;
                InvariantText = invariantText;
                _getText = getText;
            }

            public ArgumentType ArgumentType { get; }
            public string InvariantText { get; }

            public string GetText(DataSchemaLocalizer localizer)
            {
                return _getText(InvariantText, localizer);
            }
        }
    }

    /// <summary>
    /// Items joined with the list separator of the language.
    /// </summary>
    public class LocalizableList : ILocalizableText
    {
        public LocalizableList(IEnumerable<ILocalizableText> items)
        {
            Items = ImmutableList.ValueOf(items);
        }

        public ImmutableList<ILocalizableText> Items { get; }

        public string GetText(DataSchemaLocalizer localizer)
        {
            return Items.Select(item => item.GetText(localizer)).ToDsvLine(TextUtil.GetCsvSeparator(localizer.FormatProvider));
        }
    }
}
