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
using pwiz.Common.DataBinding;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model.AuditLog
{
    /// <summary>
    /// A message in an audit log: a <see cref="MessageTemplate"/> and the arguments that fill its
    /// placeholders, each of which can be shown in any language. The format string for a language
    /// is the localized text of the template.
    /// </summary>
    public class AuditLogMessage : LocalizableMessage
    {
        /// <summary>
        /// The resources the templates of messages are found in, to show them in other languages.
        /// Messages from these resources say "molecule" for "peptide" in a document of small molecules.
        /// </summary>
        private static readonly ResourceManager[] TEMPLATE_RESOURCES =
        {
            AuditLogMessages.ResourceManager,
            AuditLogStrings.ResourceManager,
            PropertyNames.ResourceManager,
            PropertyElementNames.ResourceManager,
            EnumNames.ResourceManager
        };

        public AuditLogMessage(string template, IEnumerable<ILocalizableText> arguments)
            : this(new MessageTemplate(template, null), arguments)
        {
        }

        public AuditLogMessage(MessageTemplate template, IEnumerable<ILocalizableText> arguments) : base(arguments)
        {
            Template = template;
        }

        /// <summary>
        /// A message whose template is a resource string. Text given for a placeholder that names
        /// a type is read as that type, and a number is shown with any format the placeholder has.
        /// The English text of the key itself is the template if there is no such resource.
        /// </summary>
        public static AuditLogMessage FromResource(ResourceManager resourceManager, string key, params ILocalizableText[] arguments)
        {
            var text = resourceManager.GetString(key, CultureInfo.InvariantCulture);
            var template = text == null
                ? new MessageTemplate(key, null)
                : new MessageTemplate(text, resourceManager, key);
            return new AuditLogMessage(template, arguments.Select((argument, i) => template.GetArgumentType(i).ConvertArgument(argument)));
        }

        /// <summary>
        /// A message with an English template, which is found in the resources of audit log text so
        /// that it is shown in other languages. A template that is not in them is shown in English.
        /// </summary>
        public static AuditLogMessage FromTemplate(string annotatedTemplate, IEnumerable<ILocalizableText> arguments)
        {
            var template = TEMPLATE_RESOURCES.Select(resourceManager => new MessageTemplate(annotatedTemplate, resourceManager))
                .FirstOrDefault(t => t.ResourceName != null);
            return new AuditLogMessage(template ?? new MessageTemplate(annotatedTemplate, null), arguments);
        }

        public MessageTemplate Template { get; }

        public override bool IsPlainText
        {
            get { return Template.ResourceManager != null && Arguments.Count == 0; }
        }

        protected override string GetFormatString(DataSchemaLocalizer localizer)
        {
            var formatString = Template.GetLocalizedTemplate(localizer.Language);
            return localizer is AuditLogLocalizer auditLogLocalizer && TEMPLATE_RESOURCES.Contains(Template.ResourceManager)
                ? auditLogLocalizer.TranslatePeptideToMolecule(formatString)
                : formatString;
        }

        public override string ToString()
        {
            return GetText(new AuditLogLocalizer(CultureInfo.CurrentUICulture, LogLevel.all_info, SrmDocument.DOCUMENT_TYPE.none));
        }

        /// <summary>
        /// The argument of a message that only shows its argument, or otherwise the message itself.
        /// </summary>
        public ILocalizableText Unwrap()
        {
            ILocalizableText text = this;
            while (text is AuditLogMessage message && message.Arguments.Count == 1 &&
                   Equals(message.Template.InvariantTemplate, ArgumentType.STRING.Placeholder(0)))
                text = message.Arguments[0];
            return text;
        }

        /// <summary>
        /// A message that only shows the text, unless the text is already a message.
        /// </summary>
        public static AuditLogMessage Wrap(ILocalizableText text)
        {
            return text as AuditLogMessage ?? FromTemplate(ArgumentType.FromArgument(text).Placeholder(0), new[] { text });
        }

        /// <summary>
        /// Text to put in a template as it is, with its braces doubled.
        /// </summary>
        public static string EscapeTemplateText(string text)
        {
            return text.Replace(@"{", @"{{").Replace(@"}", @"}}");
        }

        /// <summary>
        /// Text made only of messages and arguments that have an <see cref="ArgumentType"/>. Several
        /// pieces of text become a message whose template has the text that is the same in all languages.
        /// </summary>
        public static ILocalizableText Normalize(ILocalizableText text)
        {
            switch (text)
            {
                case null:
                case ConstantText constantText when constantText.Value == null:
                    return ConstantText.EMPTY;
                case EnumNameText enumNameText:
                    return FromResource(EnumNames.ResourceManager, enumNameText.Name);
                case ResourceText resourceText:
                    return FromResource(resourceText.ResourceManager, resourceText.ResourceName, resourceText.Arguments.Select(Normalize).ToArray());
                case LocalizableList list:
                    return new LocalizableList(list.Items.Select(Normalize));
                case ConcatenatedText concatenatedText:
                    var template = new StringBuilder();
                    var arguments = new List<ILocalizableText>();
                    foreach (var part in concatenatedText.Parts)
                    {
                        if (part is ConstantText constantPart)
                        {
                            template.Append(EscapeTemplateText(constantPart.Value));
                            continue;
                        }
                        var argument = Normalize(part);
                        template.Append(ArgumentType.FromArgument(argument).Placeholder(arguments.Count));
                        arguments.Add(argument);
                    }
                    return new AuditLogMessage(template.ToString(), arguments);
                default:
                    return text;
            }
        }

        /// <summary>
        /// Reads a string from an audit log of a released version up to 26.1, which may have tokens
        /// such as "{0:Settings}" for a property name.
        /// </summary>
        public static ILocalizableText FromLogText(string logText)
        {
            if (string.IsNullOrEmpty(logText))
                return ConstantText.EMPTY;
            var parts = new List<object>();
            int start = 0;
            foreach (var token in LogMessage.ExpansionToken.EnumerateTokens(logText))
            {
                parts.Add(logText.Substring(start, token.StartIndex - start));
                start = token.StartIndex + token.Length;
                parts.Add(FromToken(token) ?? new ConstantText(logText.Substring(token.StartIndex, token.Length)));
            }
            parts.Add(logText.Substring(start));
            return Normalize(ConcatenatedText.Concat(parts));
        }

        /// <summary>
        /// Returns null for a token that no released version has.
        /// </summary>
        private static ILocalizableText FromToken(LogMessage.ExpansionToken token)
        {
            var input = token.ParseInput;
            switch ((ParseStringType) token.ParseIndex)
            {
                case ParseStringType.property_names:
                    return FromResource(PropertyNames.ResourceManager, input);
                case ParseStringType.property_element_names:
                    return FromResource(PropertyElementNames.ResourceManager, input);
                case ParseStringType.audit_log_strings:
                    return FromResource(AuditLogStrings.ResourceManager, input);
                case ParseStringType.enum_fn:
                    return FromResource(EnumNames.ResourceManager, input);
                case ParseStringType.primitive:
                    return FromPrimitiveText(input);
                case ParseStringType.path:
                    return ArgumentType.PATH.ParseArgument(input);
                case ParseStringType.column_caption:
                    return ArgumentType.COLUMN_CAPTION.ParseArgument(input);
                default:
                    return null;
            }
        }

        /// <summary>
        /// A value written by its invariant text: true and false are shown as words and anything
        /// else in quotes, with numbers in the format of the language.
        /// </summary>
        public static ILocalizableText FromPrimitiveText(string text)
        {
            if (bool.TryParse(text, out bool b))
                return ArgumentType.BOOL.ParseArgument(b.ToString());
            ILocalizableText value;
            if (int.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out int i))
                value = new FormattableText(i);
            else if (double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out _))
                value = ArgumentType.DOUBLE.ParseArgument(text);
            else
                value = new ConstantText(text);
            return new AuditLogMessage(LogMessage.Quote(ArgumentType.FromArgument(value).Placeholder(0)), new[] { value });
        }

        protected bool Equals(AuditLogMessage other)
        {
            return Equals(Template, other.Template) && Equals(Arguments, other.Arguments);
        }

        public override bool Equals(object obj)
        {
            if (ReferenceEquals(null, obj)) return false;
            if (ReferenceEquals(this, obj)) return true;
            if (obj.GetType() != GetType()) return false;
            return Equals((AuditLogMessage) obj);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                return (Template.GetHashCode() * 397) ^ Arguments.GetHashCode();
            }
        }
    }

    /// <summary>
    /// What a message is shown for: the language, the level of detail and the kind of document.
    /// Text for the invariant culture (the English text stored in the document) also formats
    /// numbers in the invariant culture. Otherwise numbers keep the thread's format culture, as
    /// any other number Skyline shows.
    /// </summary>
    public class AuditLogLocalizer : DataSchemaLocalizer
    {
        public AuditLogLocalizer(CultureInfo language, LogLevel logLevel, SrmDocument.DOCUMENT_TYPE documentType)
            : base(Equals(language, CultureInfo.InvariantCulture) ? CultureInfo.InvariantCulture : CultureInfo.CurrentCulture,
                language, ColumnCaptions.ResourceManager)
        {
            LogLevel = logLevel;
            DocumentType = documentType;
        }

        public LogLevel LogLevel { get; }
        public SrmDocument.DOCUMENT_TYPE DocumentType { get; }

        /// <summary>
        /// The text to show, whose arguments are given the types that their placeholders name.
        /// </summary>
        public string GetText(ILocalizableText text)
        {
            return AuditLogMessage.Normalize(text).GetText(this);
        }

        public override string LookupColumnCaption(ColumnCaption caption)
        {
            return TranslatePeptideToMolecule(base.LookupColumnCaption(caption));
        }

        public string TranslatePeptideToMolecule(string text)
        {
            return CallWithCultureInfo(() => Helpers.PeptideToMoleculeTextMapper.Translate(text, DocumentType));
        }
    }
}
