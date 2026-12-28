/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2014 University of Washington - Seattle, WA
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
using System.Linq;
using pwiz.Common.Collections;

namespace pwiz.Common.DataBinding
{
    /// <summary>
    /// Something that is kept independent of language, and whose text can be given in any language.
    /// </summary>
    public interface ILocalizableText
    {
        string GetText(DataSchemaLocalizer localizer);
    }

    /// <summary>
    /// A number, or another value whose text depends on the number format.
    /// </summary>
    public class FormattableText : ILocalizableText
    {
        public FormattableText(IFormattable value) : this(@"G", value)
        {
        }

        public FormattableText(string format, IFormattable value)
        {
            Format = format;
            Value = value;
        }

        public string Format { get; private set; }
        public IFormattable Value { get; private set; }

        public string GetText(DataSchemaLocalizer localizer)
        {
            if (Value == null)
            {
                return string.Empty;
            }
            return Value.ToString(Format, localizer.FormatProvider);
        }

        protected bool Equals(FormattableText other)
        {
            return string.Equals(Format, other.Format) && Equals(Value, other.Value);
        }

        public override bool Equals(object obj)
        {
            if (ReferenceEquals(null, obj)) return false;
            if (ReferenceEquals(this, obj)) return true;
            if (obj.GetType() != GetType()) return false;
            return Equals((FormattableText) obj);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                return ((Format != null ? Format.GetHashCode() : 0) * 397) ^ (Value != null ? Value.GetHashCode() : 0);
            }
        }
    }

    /// <summary>
    /// Text that is the same in all languages, such as a name the user typed.
    /// </summary>
    public class ConstantText : ILocalizableText
    {
        public ConstantText(string value)
        {
            Value = value;
        }

        public string Value { get; private set; }
        public string GetText(DataSchemaLocalizer localizer)
        {
            return Value;
        }

        protected bool Equals(ConstantText other)
        {
            return string.Equals(Value, other.Value);
        }

        public override bool Equals(object obj)
        {
            if (ReferenceEquals(null, obj)) return false;
            if (ReferenceEquals(this, obj)) return true;
            if (obj.GetType() != GetType()) return false;
            return Equals((ConstantText) obj);
        }

        public override int GetHashCode()
        {
            return Value != null ? Value.GetHashCode() : 0;
        }
    }

    /// <summary>
    /// A format string which is different in each language, with arguments that are themselves
    /// shown in the language.
    /// </summary>
    public abstract class LocalizableMessage : ILocalizableText
    {
        protected LocalizableMessage(IEnumerable<ILocalizableText> arguments)
        {
            Arguments = ImmutableList.ValueOf(arguments);
        }

        public ImmutableList<ILocalizableText> Arguments { get; }

        /// <summary>
        /// The format string. The thread's cultures are those of the localizer when this is called.
        /// </summary>
        protected abstract string GetFormatString(DataSchemaLocalizer localizer);

        /// <summary>
        /// Whether the format string has nothing to fill in, and is shown as it is.
        /// </summary>
        public virtual bool IsPlainText
        {
            get { return false; }
        }

        public string GetText(DataSchemaLocalizer localizer)
        {
            return localizer.CallWithCultureInfo(() =>
            {
                var formatString = GetFormatString(localizer);
                return IsPlainText
                    ? formatString
                    : string.Format(localizer.FormatProvider, formatString, Arguments.Select(argument => (object) argument.GetText(localizer)).ToArray());
            });
        }
    }
}
