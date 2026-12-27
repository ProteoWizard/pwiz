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
using pwiz.Skyline.Model.Results.Spectra;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Model.AuditLog
{
    /// <summary>
    /// The type of an argument of a <see cref="MessageTemplate"/>, named in its placeholder, as in
    /// "{0:int}". A placeholder that names no type is a string. The type says how the value of an
    /// argument is shown in a language.
    /// </summary>
    public abstract class ArgumentType
    {
        public static readonly ArgumentType STRING = new StringType();
        public static readonly ArgumentType MESSAGE = new MessageType();
        public static readonly ArgumentType INT = new IntType();
        public static readonly ArgumentType DOUBLE = new DoubleType();
        public static readonly ArgumentType BOOL = new BoolType();
        public static readonly ArgumentType PATH = new PathType();
        public static readonly ArgumentType COLUMN_CAPTION = new ColumnCaptionType();
        public static readonly ArgumentType LIST = new ListType();
        public static readonly ArgumentType SPECTRUM_FILTER =
            new InvariantValueType(SpectrumClassFilter.AUDIT_LOG_VALUE_TYPE, SpectrumClassFilter.ParseAuditLogValue);

        private static readonly IDictionary<string, ArgumentType> TYPES = new[]
        {
            STRING, MESSAGE, INT, DOUBLE, BOOL, PATH, COLUMN_CAPTION, LIST, SPECTRUM_FILTER
        }.ToDictionary(type => type.Name);

        protected ArgumentType(string name)
        {
            Name = name;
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
        /// The text of a placeholder for an argument of this type, e.g. "{1:int}".
        /// </summary>
        public virtual string Placeholder(int index)
        {
            return string.Format(CultureInfo.InvariantCulture, @"{{{0}:{1}}}", index, Name);
        }

        /// <summary>
        /// The object given to <see cref="string.Format(IFormatProvider, string, object[])"/> for
        /// a value of this type, whose text is right for the thread's cultures. A nested message
        /// is shown as a message, whatever the type of its placeholder.
        /// </summary>
        public object GetFormatArgument(object value, AuditLogFormatContext context)
        {
            if (value == null)
                return string.Empty;
            if (value is AuditLogMessage message)
                return message.ToString(context);
            return FormatValue(value, context);
        }

        protected abstract object FormatValue(object value, AuditLogFormatContext context);

        /// <summary>
        /// The value of this type whose invariant text is given.
        /// </summary>
        public virtual object ParseValue(string invariantText)
        {
            return invariantText;
        }

        public override string ToString()
        {
            return Name;
        }

        private class StringType : ArgumentType
        {
            public StringType() : base(@"string")
            {
            }

            public override string Placeholder(int index)
            {
                return string.Format(CultureInfo.InvariantCulture, @"{{{0}}}", index);
            }

            protected override object FormatValue(object value, AuditLogFormatContext context)
            {
                return value;
            }
        }

        private class MessageType : ArgumentType
        {
            public MessageType() : base(@"msg")
            {
            }

            protected override object FormatValue(object value, AuditLogFormatContext context)
            {
                return value;
            }
        }

        private class IntType : ArgumentType
        {
            public IntType() : base(@"int")
            {
            }

            protected override object FormatValue(object value, AuditLogFormatContext context)
            {
                return value;
            }

            public override object ParseValue(string invariantText)
            {
                // Text a number would not be written as is kept as it is
                return int.TryParse(invariantText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i) &&
                       i.ToString(CultureInfo.InvariantCulture) == invariantText
                    ? i
                    : base.ParseValue(invariantText);
            }
        }

        /// <summary>
        /// A number held as its invariant text, which is shown with the same digits in the
        /// format of the language, so that trailing zeros are kept.
        /// </summary>
        private class DoubleType : ArgumentType
        {
            public DoubleType() : base(@"double")
            {
            }

            protected override object FormatValue(object value, AuditLogFormatContext context)
            {
                if (!(value is string text))
                    return value;
                var localized = AuditLogTokens.LocalizeNumberText(text, CultureInfo.CurrentCulture);
                if (localized != null)
                    return localized;
                return double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var number)
                    ? number.ToString(CultureInfo.CurrentCulture)
                    : text;
            }
        }

        private class BoolType : ArgumentType
        {
            public BoolType() : base(@"bool")
            {
            }

            protected override object FormatValue(object value, AuditLogFormatContext context)
            {
                if (!(value is bool b) && !bool.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out b))
                    return value;
                return AuditLogStrings.ResourceManager.GetString(
                    b ? @"LogMessage_LocalizeValue_True" : @"LogMessage_LocalizeValue_False", CultureInfo.CurrentUICulture);
            }

            public override object ParseValue(string invariantText)
            {
                return bool.TryParse(invariantText, out var b) ? b : base.ParseValue(invariantText);
            }
        }

        /// <summary>
        /// A file path, shown as the file name alone in a summary.
        /// </summary>
        private class PathType : ArgumentType
        {
            public PathType() : base(@"path")
            {
            }

            protected override object FormatValue(object value, AuditLogFormatContext context)
            {
                return LogMessage.GetPathText(Convert.ToString(value, CultureInfo.InvariantCulture), context.LogLevel);
            }
        }

        /// <summary>
        /// The invariant caption of a column, shown as the caption in the language.
        /// </summary>
        private class ColumnCaptionType : ArgumentType
        {
            public ColumnCaptionType() : base(@"column_caption")
            {
            }

            protected override object FormatValue(object value, AuditLogFormatContext context)
            {
                return LogMessage.GetColumnCaptionText(Convert.ToString(value, CultureInfo.InvariantCulture),
                    CultureInfo.CurrentUICulture, context.DocumentType);
            }
        }

        /// <summary>
        /// A list of values, each a string or a message, joined with the list separator of the
        /// language.
        /// </summary>
        private class ListType : ArgumentType
        {
            public ListType() : base(@"list")
            {
            }

            protected override object FormatValue(object value, AuditLogFormatContext context)
            {
                if (value is string || !(value is IEnumerable items))
                    return value;
                return items.Cast<object>()
                    .Select(item => Convert.ToString(STRING.GetFormatArgument(item, context), CultureInfo.CurrentCulture))
                    .ToDsvLine(TextUtil.GetCsvSeparator(CultureInfo.CurrentCulture));
            }
        }

        /// <summary>
        /// A value held as its invariant text, which is read into an object whose ToString shows
        /// it in the thread's language.
        /// </summary>
        private class InvariantValueType : ArgumentType
        {
            private readonly Func<string, object> _parse;

            public InvariantValueType(string name, Func<string, object> parse) : base(name)
            {
                _parse = parse;
            }

            protected override object FormatValue(object value, AuditLogFormatContext context)
            {
                return value is string text ? _parse(text) : value;
            }
        }
    }
}
