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
using System.Globalization;
using System.Linq;
using System.Resources;
using System.Text;
using System.Text.RegularExpressions;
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
        public static readonly ConstantText EMPTY = new ConstantText(string.Empty);

        public ConstantText(string value)
        {
            Value = value;
        }

        public string Value { get; private set; }
        public string GetText(DataSchemaLocalizer localizer)
        {
            return Value;
        }

        /// <summary>
        /// Whether there is no text in any language.
        /// </summary>
        public static bool IsNullOrEmpty(ILocalizableText text)
        {
            return text == null || text is ConstantText constantText && string.IsNullOrEmpty(constantText.Value);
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

    /// <summary>
    /// A number held as its text in the invariant culture, and shown in the number format of the
    /// language.
    /// </summary>
    public class NumberText : ILocalizableText
    {
        private static readonly Regex REGEX_NUMBER = new Regex(@"^-?([0-9]+(\.[0-9]*)?|\.[0-9]+)(E[-+]?[0-9]+)?$");

        /// <param name="invariantText">All of the digits of the number</param>
        /// <param name="format">A .NET format string such as "F04", or null to show the number with
        /// the digits it is written with. The format cannot have colons.</param>
        public NumberText(string invariantText, string format = null)
        {
            InvariantText = invariantText;
            Format = format;
        }

        public NumberText(double value, string format = null) : this(value.ToString(CultureInfo.InvariantCulture), format)
        {
        }

        public string InvariantText { get; }
        public string Format { get; }

        public string GetText(DataSchemaLocalizer localizer)
        {
            var localized = Format == null ? LocalizeDigits(localizer.FormatProvider) : null;
            if (localized != null)
                return localized;
            return double.TryParse(InvariantText, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                ? number.ToString(Format, localizer.FormatProvider)
                : InvariantText;
        }

        /// <summary>
        /// The number with the separators of another culture but the same digits, so that trailing
        /// zeros are kept. Reformatting the parsed value instead would make the text depend on the
        /// .NET version: .NET Framework wrote doubles with 15 significant digits, .NET Core with as
        /// many as 17. Returns null for text that is not such a number.
        /// </summary>
        private string LocalizeDigits(IFormatProvider formatProvider)
        {
            if (!REGEX_NUMBER.IsMatch(InvariantText))
                return null;
            var numberFormat = NumberFormatInfo.GetInstance(formatProvider);
            return InvariantText.Replace(@".", numberFormat.NumberDecimalSeparator)
                .Replace(@"-", numberFormat.NegativeSign);
        }

        protected bool Equals(NumberText other)
        {
            return InvariantText == other.InvariantText && Format == other.Format;
        }

        public override bool Equals(object obj)
        {
            if (ReferenceEquals(null, obj)) return false;
            if (ReferenceEquals(this, obj)) return true;
            if (obj.GetType() != GetType()) return false;
            return Equals((NumberText) obj);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                return (InvariantText.GetHashCode() * 397) ^ (Format != null ? Format.GetHashCode() : 0);
            }
        }
    }

    /// <summary>
    /// A string resource, formatted with arguments that are themselves shown in the language.
    /// </summary>
    public class ResourceText : LocalizableMessage
    {
        public ResourceText(ResourceManager resourceManager, string resourceName, params ILocalizableText[] arguments)
            : base(arguments)
        {
            ResourceManager = resourceManager;
            ResourceName = resourceName;
        }

        public ResourceManager ResourceManager { get; }
        public string ResourceName { get; }

        public override bool IsPlainText
        {
            get { return Arguments.Count == 0; }
        }

        protected override string GetFormatString(DataSchemaLocalizer localizer)
        {
            return ResourceManager.GetString(ResourceName, localizer.Language) ?? ResourceName;
        }

        /// <summary>
        /// The text in the current language.
        /// </summary>
        public override string ToString()
        {
            return GetText(new DataSchemaLocalizer(CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture));
        }

        protected bool Equals(ResourceText other)
        {
            return ResourceManager.BaseName == other.ResourceManager.BaseName && ResourceName == other.ResourceName &&
                   Equals(Arguments, other.Arguments);
        }

        public override bool Equals(object obj)
        {
            if (ReferenceEquals(null, obj)) return false;
            if (ReferenceEquals(this, obj)) return true;
            if (obj.GetType() != GetType()) return false;
            return Equals((ResourceText) obj);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                return (ResourceName.GetHashCode() * 397) ^ Arguments.GetHashCode();
            }
        }
    }

    /// <summary>
    /// A value of an enumeration or of a class like one, by the name of its type and the name of the
    /// value, as in "FragmentRange_first". It has no text for people to read until it is looked up.
    /// </summary>
    public class EnumNameText : ILocalizableText
    {
        public EnumNameText(string typeName, string valueName)
        {
            Name = typeName + '_' + valueName;
        }

        public string Name { get; }

        public string GetText(DataSchemaLocalizer localizer)
        {
            return Name;
        }

        protected bool Equals(EnumNameText other)
        {
            return Name == other.Name;
        }

        public override bool Equals(object obj)
        {
            if (ReferenceEquals(null, obj)) return false;
            if (ReferenceEquals(this, obj)) return true;
            if (obj.GetType() != GetType()) return false;
            return Equals((EnumNameText) obj);
        }

        public override int GetHashCode()
        {
            return Name.GetHashCode();
        }
    }

    /// <summary>
    /// Several pieces of text one after another.
    /// </summary>
    public class ConcatenatedText : ILocalizableText
    {
        private ConcatenatedText(IEnumerable<ILocalizableText> parts)
        {
            Parts = ImmutableList.ValueOf(parts);
        }

        public ImmutableList<ILocalizableText> Parts { get; }

        /// <summary>
        /// Joins strings and <see cref="ILocalizableText"/> objects. Nulls are skipped, as in
        /// <see cref="string.Concat(object[])"/>. The result is only as complicated as it needs to be:
        /// neighboring constants are one constant, and a single part is returned as it is.
        /// </summary>
        public static ILocalizableText Concat(params object[] parts)
        {
            return Concat((IEnumerable<object>) parts);
        }

        public static ILocalizableText Concat(IEnumerable<object> parts)
        {
            var result = new List<ILocalizableText>();
            var constant = new StringBuilder();
            foreach (var part in parts.SelectMany(part => part is ConcatenatedText concatenated ? concatenated.Parts : (IEnumerable<object>) new[] {part}))
            {
                switch (part)
                {
                    case null:
                        break;
                    case string text:
                        constant.Append(text);
                        break;
                    case ConstantText constantText:
                        constant.Append(constantText.Value);
                        break;
                    case ILocalizableText localizableText:
                        AddConstant(result, constant);
                        result.Add(localizableText);
                        break;
                    default:
                        throw new ArgumentException(part.GetType().FullName);
                }
            }
            AddConstant(result, constant);
            return result.Count == 0 ? ConstantText.EMPTY : result.Count == 1 ? result[0] : new ConcatenatedText(result);
        }

        private static void AddConstant(ICollection<ILocalizableText> parts, StringBuilder constant)
        {
            if (constant.Length > 0)
                parts.Add(new ConstantText(constant.ToString()));
            constant.Clear();
        }

        /// <summary>
        /// Joins the parts with a separator between them.
        /// </summary>
        public static ILocalizableText Join(string separator, IEnumerable<ILocalizableText> parts)
        {
            return Concat(parts.SelectMany((part, i) => i == 0 ? new object[] {part} : new object[] {separator, part}));
        }

        /// <summary>
        /// Removes spaces and new lines from the start and the end. Only text that is the same in
        /// all languages is changed.
        /// </summary>
        public static ILocalizableText Trim(ILocalizableText text)
        {
            if (text is ConstantText constantText)
                return new ConstantText(constantText.Value?.Trim());
            if (!(text is ConcatenatedText concatenatedText))
                return text;
            var parts = concatenatedText.Parts.ToArray();
            if (parts[0] is ConstantText first)
                parts[0] = new ConstantText(first.Value.TrimStart());
            if (parts[parts.Length - 1] is ConstantText last)
                parts[parts.Length - 1] = new ConstantText(last.Value.TrimEnd());
            return Concat(parts);
        }

        public string GetText(DataSchemaLocalizer localizer)
        {
            return string.Concat(Parts.Select(part => part.GetText(localizer)));
        }

        protected bool Equals(ConcatenatedText other)
        {
            return Equals(Parts, other.Parts);
        }

        public override bool Equals(object obj)
        {
            if (ReferenceEquals(null, obj)) return false;
            if (ReferenceEquals(this, obj)) return true;
            if (obj.GetType() != GetType()) return false;
            return Equals((ConcatenatedText) obj);
        }

        public override int GetHashCode()
        {
            return Parts.GetHashCode();
        }
    }
}
