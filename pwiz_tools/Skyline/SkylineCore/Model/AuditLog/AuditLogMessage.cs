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
using System.Text;
using System.Threading;
using pwiz.Common.Collections;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model.AuditLog
{
    /// <summary>
    /// A message in an audit log: a <see cref="MessageTemplate"/> and the values that fill its
    /// placeholders. A value is a string, an int, a bool, a nested <see cref="AuditLogMessage"/>,
    /// a list of values, or, for a type kept independent of language such as a double, a path or
    /// a spectrum filter, the invariant text of the value. The template's type for each argument
    /// says how its value is shown. The message is shown in a language by giving the localized
    /// text of the template, without the argument types, to
    /// <see cref="string.Format(IFormatProvider, string, object[])"/> while the thread's cultures
    /// are those of the language.
    /// </summary>
    public class AuditLogMessage
    {
        public AuditLogMessage(string template, IEnumerable<object> arguments)
            : this(new MessageTemplate(template, null), false, arguments)
        {
        }

        public AuditLogMessage(MessageTemplate template, bool peptideToMolecule, IEnumerable<object> arguments)
        {
            Template = template;
            PeptideToMolecule = peptideToMolecule;
            Arguments = ImmutableList.ValueOf(arguments);
        }

        /// <summary>
        /// A message whose template is a resource string. When <paramref name="peptideToMolecule"/>
        /// is true, the template says "molecule" for "peptide" in a document of small molecules.
        /// The English text of the key itself is the template if there is no such resource.
        /// </summary>
        public static AuditLogMessage FromResource(ResourceManager resourceManager, string key, bool peptideToMolecule,
            params object[] arguments)
        {
            var text = resourceManager.GetString(key, CultureInfo.InvariantCulture);
            var template = text == null
                ? new MessageTemplate(key, null)
                : new MessageTemplate(text, resourceManager) { ResourceName = key };
            return new AuditLogMessage(template, peptideToMolecule, arguments);
        }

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

        /// <summary>
        /// A message with an English template, which is found in the resources of audit log text so
        /// that it is shown in other languages. A template that is not in them is shown in English.
        /// </summary>
        public static AuditLogMessage FromTemplate(string annotatedTemplate, IEnumerable<object> arguments)
        {
            var template = TEMPLATE_RESOURCES.Select(resourceManager => new MessageTemplate(annotatedTemplate, resourceManager))
                .FirstOrDefault(t => t.ResourceName != null);
            return new AuditLogMessage(template ?? new MessageTemplate(annotatedTemplate, null), template != null, arguments);
        }

        public MessageTemplate Template { get; }
        public bool PeptideToMolecule { get; }
        public ImmutableList<object> Arguments { get; }

        /// <summary>
        /// Whether the template is a resource with nothing to fill in, which is shown as it is.
        /// </summary>
        public bool IsPlainText
        {
            get { return Template.ResourceManager != null && Arguments.Count == 0; }
        }

        public string ToString(AuditLogFormatContext context)
        {
            return context.CallInCulture(() =>
            {
                var template = Template.GetLocalizedTemplate(CultureInfo.CurrentUICulture);
                if (PeptideToMolecule)
                    template = Helpers.PeptideToMoleculeTextMapper.Translate(template, context.DocumentType);
                if (IsPlainText)
                    return template;
                var formatArguments = Arguments.Select((argument, i) =>
                    Template.GetArgumentType(i).GetFormatArgument(argument, context)).ToArray();
                return string.Format(CultureInfo.CurrentCulture, template, formatArguments);
            });
        }

        public override string ToString()
        {
            return ToString(new AuditLogFormatContext(CultureInfo.CurrentUICulture, LogLevel.all_info, SrmDocument.DOCUMENT_TYPE.none));
        }

        /// <summary>
        /// Text to put in a template as it is, with its braces doubled.
        /// </summary>
        public static string EscapeTemplateText(string text)
        {
            return text.Replace(@"{", @"{{").Replace(@"}", @"}}");
        }

        /// <summary>
        /// The text of a string written with the tokens of earlier versions, such as
        /// "{0:Settings}" for a property name or "{7:1.5}" for a number, in a language.
        /// </summary>
        public static string LogTextToString(string logText, AuditLogFormatContext context)
        {
            return context.CallInCulture(() =>
                Convert.ToString(ArgumentType.STRING.GetFormatArgument(FromLogText(logText), context), CultureInfo.CurrentCulture));
        }

        /// <summary>
        /// The value for a string written with the tokens of earlier versions: the string itself if
        /// it has no tokens, otherwise a message.
        /// </summary>
        public static object FromLogText(string logText)
        {
            if (string.IsNullOrEmpty(logText))
                return logText ?? string.Empty;
            var tokens = LogMessage.ExpansionToken.EnumerateTokens(logText).ToList();
            if (tokens.Count == 0)
                return logText;
            if (tokens.Count == 1 && tokens[0].StartIndex == 0 && tokens[0].Length == logText.Length)
            {
                var value = FromToken(logText, tokens[0], out var type);
                if (value is AuditLogMessage || type == ArgumentType.STRING)
                    return value;
                return new AuditLogMessage(type.Placeholder(0), new[] { value });
            }

            var template = new StringBuilder();
            var arguments = new List<object>();
            int start = 0;
            foreach (var token in tokens)
            {
                template.Append(EscapeTemplateText(logText.Substring(start, token.StartIndex - start)));
                var value = FromToken(logText, token, out var type);
                template.Append(type.Placeholder(arguments.Count));
                arguments.Add(value);
                start = token.StartIndex + token.Length;
            }
            template.Append(EscapeTemplateText(logText.Substring(start)));
            return new AuditLogMessage(template.ToString(), arguments);
        }

        /// <summary>
        /// The message for a string written with the tokens of earlier versions. A string with no
        /// tokens is the one argument of a message that shows it as it is.
        /// </summary>
        public static AuditLogMessage MessageFromLogText(string logText)
        {
            var value = FromLogText(logText);
            return value as AuditLogMessage ?? new AuditLogMessage(ArgumentType.STRING.Placeholder(0), new[] { value });
        }

        /// <summary>
        /// The text of a message as a string with tokens, which <see cref="FromLogText"/> reads.
        /// </summary>
        public static string ToLogText(AuditLogMessage message)
        {
            if (Equals(message.Template.AnnotatedTemplate, ArgumentType.STRING.Placeholder(0)) && message.Arguments.Count == 1)
                return ArgumentToLogText(message.Arguments[0], ArgumentType.STRING, ArgumentType.STRING);
            return AuditLogFormat.Message(AuditLogMessageText.Format(message));
        }

        /// <summary>
        /// The value of an argument as a string with tokens. The string is only the text of the
        /// value if it is for a placeholder of the same type.
        /// </summary>
        public static string ArgumentToLogText(object value, ArgumentType type, ArgumentType placeholderType)
        {
            if (value is AuditLogMessage message)
                return ToLogText(message);
            if (value is string || !(value is IEnumerable))
            {
                var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
                if ((type == placeholderType || type == ArgumentType.STRING) && !LogMessage.ExpansionToken.EnumerateTokens(text).Any())
                    return text;
            }
            return AuditLogFormat.Message(AuditLogMessageText.Format(new AuditLogMessage(type.Placeholder(0), new[] { value })));
        }

        private static object FromToken(string logText, LogMessage.ExpansionToken token, out ArgumentType type)
        {
            var input = token.ParseInput;
            type = ArgumentType.MESSAGE;
            switch ((ParseStringType) token.ParseIndex)
            {
                case ParseStringType.property_names:
                    return FromResource(PropertyNames.ResourceManager, input, true);
                case ParseStringType.property_element_names:
                    return FromResource(PropertyElementNames.ResourceManager, input, true);
                case ParseStringType.audit_log_strings:
                    return FromResource(AuditLogStrings.ResourceManager, input, true);
                case ParseStringType.enum_fn:
                    return FromResource(EnumNames.ResourceManager, input, true);
                case ParseStringType.primitive:
                    return FromPrimitiveText(input, out type);
                case ParseStringType.path:
                    type = ArgumentType.PATH;
                    return input;
                case ParseStringType.column_caption:
                    type = ArgumentType.COLUMN_CAPTION;
                    return input;
                case ParseStringType.number:
                    type = ArgumentType.DOUBLE;
                    return input;
                case ParseStringType.format:
                    return FromFormatText(input, out type);
                case ParseStringType.list:
                    type = ArgumentType.LIST;
                    return ImmutableList.ValueOf(input.Length == 0
                        ? Array.Empty<object>()
                        : AuditLogFormat.SplitEscaped(input).Select(FromLogText));
                case ParseStringType.value:
                    var parts = AuditLogFormat.SplitEscaped(input);
                    type = (parts.Count == 2 ? ArgumentType.FromName(parts[0]) : null) ?? ArgumentType.STRING;
                    return parts[parts.Count - 1];
                case ParseStringType.message:
                    return AuditLogMessageText.Parse(AuditLogFormat.SplitEscaped(input)[0]);
                default:
                    // A token of a later version shows as it was written
                    type = ArgumentType.STRING;
                    return logText.Substring(token.StartIndex, token.Length);
            }
        }

        /// <summary>
        /// A value written by its invariant text: true and false are shown as words and anything
        /// else in quotes, with numbers in the format of the language.
        /// </summary>
        private static object FromPrimitiveText(string text, out ArgumentType type)
        {
            if (bool.TryParse(text, out bool b))
            {
                type = ArgumentType.BOOL;
                return b;
            }
            object value;
            ArgumentType valueType;
            if (int.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out int i))
            {
                value = i;
                valueType = ArgumentType.INT;
            }
            else if (double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out _))
            {
                value = text;
                valueType = ArgumentType.DOUBLE;
            }
            else
            {
                value = text;
                valueType = ArgumentType.STRING;
            }
            type = ArgumentType.MESSAGE;
            return new AuditLogMessage(LogMessage.Quote(valueType.Placeholder(0)), new[] { value });
        }

        private static object FromFormatText(string input, out ArgumentType type)
        {
            var parts = AuditLogFormat.SplitEscaped(input);
            var resourceManager = AuditLogTokens.FindResourceManager(parts[0], out var key);
            if (resourceManager == null)
            {
                // A resource this version does not have, written by a later version
                type = ArgumentType.STRING;
                return parts[0].Substring(parts[0].IndexOf(AuditLogFormat.KEY_SEPARATOR) + 1);
            }
            type = ArgumentType.MESSAGE;
            var arguments = parts.Skip(1).Select(FromLogText).ToArray();
            return FromResource(resourceManager, key, false, arguments);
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
}
