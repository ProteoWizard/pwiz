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
using System.Threading;
using pwiz.Common.Collections;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Model.AuditLog
{
    /// <summary>
    /// A message in an audit log: an English template and the arguments that fill its placeholders.
    /// A placeholder is "{0}" for a string, or names the type of its argument, as in "{0:int}", or
    /// "{0:message}" for a nested message. The types say how to read the arguments; localized
    /// templates do not repeat them. The message is shown in a language by giving the localized
    /// string of the template, or the template itself when no resource has it, with the types
    /// removed, to <see cref="string.Format(IFormatProvider, string, object[])"/> while the
    /// thread's cultures are those of the language.
    /// </summary>
    public class AuditLogMessage
    {
        public AuditLogMessage(string template, IEnumerable<AuditLogArgument> arguments)
            : this(template, null, arguments)
        {
        }

        private AuditLogMessage(string template, AuditLogTemplateResource resource, IEnumerable<AuditLogArgument> arguments)
        {
            Template = template;
            Resource = resource;
            Arguments = ImmutableList.ValueOf(arguments);
        }

        /// <summary>
        /// A message whose template is a resource string. When <paramref name="peptideToMolecule"/>
        /// is true, the template says "molecule" for "peptide" in a document of small molecules.
        /// The English text of the key itself is the template if there is no such resource.
        /// </summary>
        public static AuditLogMessage FromResource(ResourceManager resourceManager, string key, bool peptideToMolecule,
            params AuditLogArgument[] arguments)
        {
            var resource = new AuditLogTemplateResource(resourceManager, key, peptideToMolecule);
            return new AuditLogMessage(resource.GetString(CultureInfo.InvariantCulture) ?? key, resource, arguments);
        }

        public string Template { get; }
        public ImmutableList<AuditLogArgument> Arguments { get; }

        /// <summary>
        /// The resource the template came from, while messages are still built from resource keys.
        /// </summary>
        private AuditLogTemplateResource Resource { get; }

        public string ToString(AuditLogFormatContext context)
        {
            return context.CallInCulture(() =>
            {
                var template = Resource?.GetString(context.CultureUI) ?? Template;
                if (Resource != null && Resource.PeptideToMolecule)
                    template = Helpers.PeptideToMoleculeTextMapper.Translate(template, context.DocumentType);
                // A resource with nothing to fill in is shown as it is
                if (Resource != null && Arguments.Count == 0)
                    return template;
                var formatArguments = Arguments.Select(argument => argument.GetFormatArgument(context)).ToArray();
                return string.Format(CultureInfo.CurrentCulture, RemovePlaceholderTypes(template), formatArguments);
            });
        }

        public override string ToString()
        {
            return ToString(new AuditLogFormatContext(CultureInfo.CurrentUICulture, LogLevel.all_info, SrmDocument.DOCUMENT_TYPE.none));
        }

        /// <summary>
        /// A template for <see cref="string.Format(IFormatProvider, string, object[])"/>: each
        /// placeholder without the type of its argument, e.g. "{0}" for "{0:int}", and "{0:0.##}"
        /// for "{0:double:0.##}". A placeholder whose second part is not a type, such as "{0:G}",
        /// is kept as it is.
        /// </summary>
        public static string RemovePlaceholderTypes(string template)
        {
            if (template.IndexOf(':') < 0)
                return template;
            var result = new StringBuilder(template.Length);
            for (int i = 0; i < template.Length; i++)
            {
                var c = template[i];
                if ((c == '{' || c == '}') && i + 1 < template.Length && template[i + 1] == c)
                {
                    result.Append(c).Append(c);
                    i++;
                    continue;
                }
                if (c == '{')
                {
                    int end = template.IndexOf('}', i + 1);
                    if (end > i && TryParsePlaceholder(template.Substring(i + 1, end - i - 1), out var index, out var typeName, out var format) &&
                        typeName != null)
                    {
                        result.Append('{').Append(index);
                        if (format != null)
                            result.Append(':').Append(format);
                        result.Append('}');
                        i = end;
                        continue;
                    }
                }
                result.Append(c);
            }
            return result.ToString();
        }

        /// <summary>
        /// The text of a placeholder for an argument of a type, e.g. "{0}" for a string or "{1:int}".
        /// </summary>
        public static string Placeholder(int index, string typeName)
        {
            return string.IsNullOrEmpty(typeName)
                ? string.Format(CultureInfo.InvariantCulture, @"{{{0}}}", index)
                : string.Format(CultureInfo.InvariantCulture, @"{{{0}:{1}}}", index, typeName);
        }

        /// <summary>
        /// Text to put in a template as it is, with its braces doubled.
        /// </summary>
        public static string EscapeTemplateText(string text)
        {
            return text.Replace(@"{", @"{{").Replace(@"}", @"}}");
        }

        /// <summary>
        /// The type named in each placeholder of a template that has one, e.g. "int" for "{0:int}".
        /// </summary>
        public static IEnumerable<string> GetPlaceholderTypeNames(string template)
        {
            for (int i = 0; i < template.Length; i++)
            {
                var c = template[i];
                if ((c == '{' || c == '}') && i + 1 < template.Length && template[i + 1] == c)
                {
                    i++;
                    continue;
                }
                if (c != '{')
                    continue;
                int end = template.IndexOf('}', i + 1);
                if (end < 0)
                    yield break;
                var placeholder = template.Substring(i + 1, end - i - 1);
                if (TryParsePlaceholder(placeholder, out _, out _, out _))
                {
                    var typeStart = placeholder.IndexOf(':');
                    if (typeStart >= 0)
                    {
                        var typeEnd = placeholder.IndexOf(':', typeStart + 1);
                        yield return typeEnd < 0
                            ? placeholder.Substring(typeStart + 1)
                            : placeholder.Substring(typeStart + 1, typeEnd - typeStart - 1);
                    }
                }
                i = end;
            }
        }

        /// <summary>
        /// Reads a placeholder (without its braces): the argument index, then the type of the
        /// argument if the part after the first colon is a type, then any format after that.
        /// </summary>
        private static bool TryParsePlaceholder(string placeholder, out int index, out string typeName, out string format)
        {
            typeName = null;
            format = null;
            var typeStart = placeholder.IndexOf(':');
            var indexText = typeStart < 0 ? placeholder : placeholder.Substring(0, typeStart);
            if (!int.TryParse(indexText, NumberStyles.None, CultureInfo.InvariantCulture, out index))
                return false;
            if (typeStart < 0)
                return true;
            var rest = placeholder.Substring(typeStart + 1);
            var typeEnd = rest.IndexOf(':');
            var candidate = typeEnd < 0 ? rest : rest.Substring(0, typeEnd);
            if (!AuditLogArgument.IsKnownTypeName(candidate))
            {
                format = rest;
                return true;
            }
            typeName = candidate;
            if (typeEnd >= 0)
                format = rest.Substring(typeEnd + 1);
            return true;
        }

        private class AuditLogTemplateResource
        {
            public AuditLogTemplateResource(ResourceManager resourceManager, string key, bool peptideToMolecule)
            {
                ResourceManager = resourceManager;
                Key = key;
                PeptideToMolecule = peptideToMolecule;
            }

            private ResourceManager ResourceManager { get; }
            private string Key { get; }
            public bool PeptideToMolecule { get; }

            public string GetString(CultureInfo cultureUI)
            {
                return ResourceManager.GetString(Key, cultureUI);
            }
        }
    }

    /// <summary>
    /// What a message is shown for: the language, the level of detail and the kind of document.
    /// </summary>
    public class AuditLogFormatContext
    {
        public AuditLogFormatContext(CultureInfo cultureUI, LogLevel logLevel, SrmDocument.DOCUMENT_TYPE documentType)
        {
            CultureUI = cultureUI;
            LogLevel = logLevel;
            DocumentType = documentType;
        }

        public CultureInfo CultureUI { get; }
        public LogLevel LogLevel { get; }
        public SrmDocument.DOCUMENT_TYPE DocumentType { get; }

        /// <summary>
        /// Calls a function with the thread's UI culture set to <see cref="CultureUI"/>, so that
        /// arguments show their text in that language. Text for the invariant culture (the English
        /// text stored in the document and hashed) also formats numbers in the invariant culture.
        /// Otherwise numbers keep the thread's format culture, as any other number Skyline shows.
        /// </summary>
        public T CallInCulture<T>(Func<T> func)
        {
            var thread = Thread.CurrentThread;
            var formatCulture = Equals(CultureUI, CultureInfo.InvariantCulture) ? CultureInfo.InvariantCulture : thread.CurrentCulture;
            var originalUICulture = thread.CurrentUICulture;
            var originalCulture = thread.CurrentCulture;
            if (Equals(originalUICulture, CultureUI) && Equals(originalCulture, formatCulture))
                return func();
            try
            {
                thread.CurrentUICulture = CultureUI;
                thread.CurrentCulture = formatCulture;
                return func();
            }
            finally
            {
                thread.CurrentCulture = originalCulture;
                thread.CurrentUICulture = originalUICulture;
            }
        }
    }

    /// <summary>
    /// A value that fills a placeholder of an <see cref="AuditLogMessage"/>, kept independent of
    /// language and shown in the language of the message.
    /// </summary>
    public abstract class AuditLogArgument
    {
        /// <summary>
        /// The type written in the placeholder for this argument, or null for a string.
        /// </summary>
        public abstract string TypeName { get; }

        /// <summary>
        /// The object given to <see cref="string.Format(IFormatProvider, string, object[])"/> for
        /// this argument, whose text is right for the thread's cultures.
        /// </summary>
        public abstract object GetFormatArgument(AuditLogFormatContext context);

        public string ToString(AuditLogFormatContext context)
        {
            return context.CallInCulture(() => Convert.ToString(GetFormatArgument(context), CultureInfo.CurrentCulture));
        }

        /// <summary>
        /// The types a placeholder may name: those of the arguments here and of the values whose
        /// types Skyline knows how to show.
        /// </summary>
        public static bool IsKnownTypeName(string typeName)
        {
            return BASIC_TYPE_NAMES.Contains(typeName) || AuditLogTokens.IsValueTypeName(typeName);
        }

        private static readonly ICollection<string> BASIC_TYPE_NAMES = new HashSet<string>
        {
            @"message", @"int", @"double", @"bool", @"path", @"column_caption", @"list"
        };

        /// <summary>
        /// The argument for log text written with the tokens of earlier versions, such as
        /// "{0:Settings}" for a property name or "{7:1.5}" for a number.
        /// </summary>
        public static AuditLogArgument FromLogText(string logText)
        {
            if (string.IsNullOrEmpty(logText))
                return new StringArgument(logText ?? string.Empty);
            var tokens = LogMessage.ExpansionToken.EnumerateTokens(logText).ToList();
            if (tokens.Count == 0)
                return new StringArgument(logText);
            if (tokens.Count == 1 && tokens[0].StartIndex == 0 && tokens[0].Length == logText.Length)
                return FromToken(logText, tokens[0]);

            var template = new StringBuilder();
            var arguments = new List<AuditLogArgument>();
            int start = 0;
            foreach (var token in tokens)
            {
                template.Append(AuditLogMessage.EscapeTemplateText(logText.Substring(start, token.StartIndex - start)));
                var argument = FromToken(logText, token);
                template.Append(AuditLogMessage.Placeholder(arguments.Count, argument.TypeName));
                arguments.Add(argument);
                start = token.StartIndex + token.Length;
            }
            template.Append(AuditLogMessage.EscapeTemplateText(logText.Substring(start)));
            return new MessageArgument(new AuditLogMessage(template.ToString(), arguments));
        }

        private static AuditLogArgument FromToken(string logText, LogMessage.ExpansionToken token)
        {
            var input = token.ParseInput;
            switch ((ParseStringType) token.ParseIndex)
            {
                case ParseStringType.property_names:
                    return Resource(PropertyNames.ResourceManager, input);
                case ParseStringType.property_element_names:
                    return Resource(PropertyElementNames.ResourceManager, input);
                case ParseStringType.audit_log_strings:
                    return Resource(AuditLogStrings.ResourceManager, input);
                case ParseStringType.primitive:
                    return FromPrimitiveText(input);
                case ParseStringType.path:
                    return new PathArgument(input);
                case ParseStringType.column_caption:
                    return new ColumnCaptionArgument(input);
                case ParseStringType.enum_fn:
                    return Resource(EnumNames.ResourceManager, input);
                case ParseStringType.number:
                    return new DoubleArgument(input);
                case ParseStringType.format:
                    return FromFormatText(input);
                case ParseStringType.list:
                    return new ListArgument(input.Length == 0
                        ? Array.Empty<AuditLogArgument>()
                        : AuditLogFormat.SplitEscaped(input).Select(FromLogText));
                case ParseStringType.value:
                    var parts = AuditLogFormat.SplitEscaped(input);
                    return parts.Count == 2
                        ? new ValueArgument(parts[0], parts[1])
                        : (AuditLogArgument) new StringArgument(parts[parts.Count - 1]);
                default:
                    // A token of a later version shows as it was written
                    return new StringArgument(logText.Substring(token.StartIndex, token.Length));
            }
        }

        private static AuditLogArgument Resource(ResourceManager resourceManager, string key)
        {
            return new MessageArgument(AuditLogMessage.FromResource(resourceManager, key, true));
        }

        /// <summary>
        /// A value written by its invariant text: true and false are shown as words and anything
        /// else in quotes, with numbers in the format of the language.
        /// </summary>
        private static AuditLogArgument FromPrimitiveText(string text)
        {
            if (bool.TryParse(text, out bool b))
                return new BoolArgument(b);
            AuditLogArgument argument;
            if (int.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out int i))
                argument = new IntArgument(i);
            else if (double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out _))
                argument = new DoubleArgument(text);
            else
                argument = new StringArgument(text);
            var template = LogMessage.Quote(AuditLogMessage.Placeholder(0, argument.TypeName));
            return new MessageArgument(new AuditLogMessage(template, new[] { argument }));
        }

        private static AuditLogArgument FromFormatText(string input)
        {
            var parts = AuditLogFormat.SplitEscaped(input);
            var resourceManager = AuditLogTokens.FindResourceManager(parts[0], out var key);
            if (resourceManager == null)
            {
                // A resource this version does not have, written by a later version
                return new StringArgument(parts[0].Substring(parts[0].IndexOf(AuditLogFormat.KEY_SEPARATOR) + 1));
            }
            var arguments = parts.Skip(1).Select(FromLogText).ToArray();
            return new MessageArgument(AuditLogMessage.FromResource(resourceManager, key, false, arguments));
        }
    }

    public class StringArgument : AuditLogArgument
    {
        public StringArgument(string text)
        {
            Text = text;
        }

        public string Text { get; }
        public override string TypeName => null;

        public override object GetFormatArgument(AuditLogFormatContext context)
        {
            return Text;
        }
    }

    public class MessageArgument : AuditLogArgument
    {
        public MessageArgument(AuditLogMessage message)
        {
            Message = message;
        }

        public AuditLogMessage Message { get; }
        public override string TypeName => @"message";

        public override object GetFormatArgument(AuditLogFormatContext context)
        {
            return Message.ToString(context);
        }
    }

    public class IntArgument : AuditLogArgument
    {
        public IntArgument(int value)
        {
            Value = value;
        }

        public int Value { get; }
        public override string TypeName => @"int";

        public override object GetFormatArgument(AuditLogFormatContext context)
        {
            return Value;
        }
    }

    /// <summary>
    /// A decimal number, kept as the invariant text it was written with so that it shows the same
    /// digits in every language and on every version of .NET, with the separators of the thread's
    /// culture.
    /// </summary>
    public class DoubleArgument : AuditLogArgument
    {
        public DoubleArgument(string invariantText)
        {
            InvariantText = invariantText;
        }

        public string InvariantText { get; }
        public override string TypeName => @"double";

        public override object GetFormatArgument(AuditLogFormatContext context)
        {
            return this;
        }

        public override string ToString()
        {
            var text = AuditLogTokens.LocalizeNumberText(InvariantText, CultureInfo.CurrentCulture);
            if (text != null)
                return text;
            return double.TryParse(InvariantText, NumberStyles.Any, CultureInfo.InvariantCulture, out var value)
                ? value.ToString(CultureInfo.CurrentCulture)
                : InvariantText;
        }
    }

    public class BoolArgument : AuditLogArgument
    {
        public BoolArgument(bool value)
        {
            Value = value;
        }

        public bool Value { get; }
        public override string TypeName => @"bool";

        public override object GetFormatArgument(AuditLogFormatContext context)
        {
            return AuditLogStrings.ResourceManager.GetString(
                Value ? @"LogMessage_LocalizeValue_True" : @"LogMessage_LocalizeValue_False", context.CultureUI);
        }
    }

    /// <summary>
    /// A file path, shown as the file name except in the full detail of a log entry.
    /// </summary>
    public class PathArgument : AuditLogArgument
    {
        public PathArgument(string path)
        {
            Path = path;
        }

        public string Path { get; }
        public override string TypeName => @"path";

        public override object GetFormatArgument(AuditLogFormatContext context)
        {
            return LogMessage.GetPathText(Path, context.LogLevel);
        }
    }

    public class ColumnCaptionArgument : AuditLogArgument
    {
        public ColumnCaptionArgument(string invariantCaption)
        {
            InvariantCaption = invariantCaption;
        }

        public string InvariantCaption { get; }
        public override string TypeName => @"column_caption";

        public override object GetFormatArgument(AuditLogFormatContext context)
        {
            return LogMessage.GetColumnCaptionText(InvariantCaption, context.CultureUI, context.DocumentType);
        }
    }

    /// <summary>
    /// Items shown separated by the list separator of the language.
    /// </summary>
    public class ListArgument : AuditLogArgument
    {
        public ListArgument(IEnumerable<AuditLogArgument> items)
        {
            Items = ImmutableList.ValueOf(items);
        }

        public ImmutableList<AuditLogArgument> Items { get; }
        public override string TypeName => @"list";

        public override object GetFormatArgument(AuditLogFormatContext context)
        {
            if (Items.Count == 0)
                return string.Empty;
            return Items.Select(item => item.ToString(context)).ToDsvLine(TextUtil.GetCsvSeparator(CultureInfo.CurrentCulture));
        }
    }

    /// <summary>
    /// A value of a type that Skyline knows how to show, such as a spectrum filter, kept as the
    /// text the type is written as independent of language, and read into an object whose text is
    /// right for the thread's cultures.
    /// </summary>
    public class ValueArgument : AuditLogArgument
    {
        public ValueArgument(string valueTypeName, string invariantText)
        {
            ValueTypeName = valueTypeName;
            InvariantText = invariantText;
        }

        public string ValueTypeName { get; }
        public string InvariantText { get; }
        public override string TypeName => ValueTypeName;

        public override object GetFormatArgument(AuditLogFormatContext context)
        {
            return AuditLogTokens.ParseValue(ValueTypeName, InvariantText);
        }
    }
}
