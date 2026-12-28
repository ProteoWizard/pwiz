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
using System.Resources;
using pwiz.Common.DataBinding;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Serialization;

namespace pwiz.Skyline.Model.AuditLog
{
    /// <summary>
    /// Converts audit log messages to the type and names that a released version of Skyline reads.
    /// A resource which that version has is given by its name, so that the version shows it in its
    /// own language, and anything else is given as English text.
    /// </summary>
    public class ReleasedFormatConverter
    {
        private static readonly Lazy<Dictionary<Tuple<string, string>, DocumentFormat>> RELEASED_RESOURCES =
            new Lazy<Dictionary<Tuple<string, string>, DocumentFormat>>(ReadReleasedResources);

        private static readonly Tuple<ResourceManager, ParseStringType>[] TOKEN_RESOURCES =
        {
            Tuple.Create(PropertyNames.ResourceManager, ParseStringType.property_names),
            Tuple.Create(PropertyElementNames.ResourceManager, ParseStringType.property_element_names),
            Tuple.Create(AuditLogStrings.ResourceManager, ParseStringType.audit_log_strings),
            Tuple.Create(EnumNames.ResourceManager, ParseStringType.enum_fn)
        };

        /// <summary>
        /// The last of the message types that each version added, in the order of the types.
        /// </summary>
        private static readonly Tuple<MessageType, DocumentFormat>[] LAST_MESSAGE_TYPES =
        {
            Tuple.Create(MessageType.start_log_existing_doc, DocumentFormat.VERSION_4_2),
            Tuple.Create(MessageType.removed_peaks, DocumentFormat.VERSION_19_1),
            Tuple.Create(MessageType.changed_quantitative, DocumentFormat.VERSION_20_1),
            Tuple.Create(MessageType.edited_ion_mobility_library, DocumentFormat.VERSION_20_2),
            Tuple.Create(MessageType.permuted_isotope_label_complete, DocumentFormat.VERSION_21_1),
            Tuple.Create(MessageType.associated_peptides_with_protein_groups, DocumentFormat.VERSION_22_2),
            Tuple.Create(MessageType.added_spectrum_filter, DocumentFormat.VERSION_23_1),
            Tuple.Create(MessageType.files_tree_spectral_library_update, DocumentFormat.VERSION_26_1)
        };

        private readonly DocumentFormat _documentFormat;
        private readonly AuditLogLocalizer _englishLocalizer;

        public ReleasedFormatConverter(DocumentFormat documentFormat, LogLevel logLevel, SrmDocument.DOCUMENT_TYPE documentType)
        {
            _documentFormat = documentFormat;
            _englishLocalizer = new AuditLogLocalizer(CultureInfo.InvariantCulture, logLevel, documentType);
        }

        public MessageInfo GetMessageInfo(AuditLogMessage message)
        {
            if (ReferenceEquals(message.Template.ResourceManager, AuditLogMessages.ResourceManager) &&
                Enum.TryParse(message.Template.ResourceName, out MessageType type) && HasMessageType(type))
            {
                return new MessageInfo(type, _englishLocalizer.DocumentType,
                    message.Arguments.Select(argument => (object) GetLogText(argument)).ToArray());
            }
            return new MessageInfo(MessageType.empty_single_arg, _englishLocalizer.DocumentType, GetLogText(message));
        }

        /// <summary>
        /// Text with tokens for the parts that are shown in other languages, such as "{0:Settings}".
        /// </summary>
        public string GetLogText(ILocalizableText text)
        {
            return GetToken(text) ?? GetTextWithTokens(text as AuditLogMessage) ?? text.GetText(_englishLocalizer);
        }

        private string GetToken(ILocalizableText text)
        {
            if (text is AuditLogMessage message)
            {
                if (message.Arguments.Count == 0 && HasResource(message.Template))
                {
                    var tokenResource = TOKEN_RESOURCES.FirstOrDefault(r => ReferenceEquals(r.Item1, message.Template.ResourceManager));
                    return tokenResource == null ? null : AuditLogParseHelper.GetParseString(tokenResource.Item2, message.Template.ResourceName);
                }
                // A number in quotes
                if (message.Arguments.Count == 1)
                {
                    var type = ArgumentType.FromArgument(message.Arguments[0]);
                    if ((type == ArgumentType.INT || type.IsDouble) &&
                        message.Template.InvariantTemplate == LogMessage.Quote(ArgumentType.STRING.Placeholder(0)))
                        return GetToken(ParseStringType.primitive, new ConstantText(message.Arguments[0].GetText(_englishLocalizer)));
                }
                return null;
            }

            var argumentType = ArgumentType.FromArgument(text);
            if (argumentType == ArgumentType.COLUMN_CAPTION)
                return GetToken(ParseStringType.column_caption, text);
            if (argumentType == ArgumentType.PATH)
                return GetToken(ParseStringType.path, text);
            if (argumentType == ArgumentType.BOOL)
                return GetToken(ParseStringType.primitive, text);
            return null;
        }

        /// <summary>
        /// Returns null if the text has braces, which cannot be inside of a token.
        /// </summary>
        private static string GetToken(ParseStringType tokenType, ILocalizableText text)
        {
            var invariantText = ArgumentType.GetInvariantText(text);
            return invariantText.Length == 0 || invariantText.IndexOfAny(new[] { '{', '}' }) >= 0
                ? null
                : AuditLogParseHelper.GetParseString(tokenType, invariantText);
        }

        /// <summary>
        /// The text of a message whose template is only its arguments and text that is the same in
        /// all languages, or null for any other message.
        /// </summary>
        private string GetTextWithTokens(AuditLogMessage message)
        {
            if (message == null || message.Template.ResourceManager != null && message.Template.InvariantTemplate != ArgumentType.STRING.Placeholder(0))
                return null;
            return string.Concat(message.Template.GetParts().Select(part => part.Text ?? GetLogText(message.Arguments[part.ArgumentIndex])));
        }

        private bool HasMessageType(MessageType type)
        {
            return LAST_MESSAGE_TYPES.First(last => type <= last.Item1).Item2 <= _documentFormat;
        }

        private bool HasResource(MessageTemplate template)
        {
            return template.ResourceManager != null && template.ResourceName != null &&
                   RELEASED_RESOURCES.Value.TryGetValue(Tuple.Create(GetResourceSetName(template.ResourceManager), template.ResourceName), out var firstFormat) &&
                   firstFormat <= _documentFormat;
        }

        private static string GetResourceSetName(ResourceManager resourceManager)
        {
            return resourceManager.BaseName.Substring(resourceManager.BaseName.LastIndexOf('.') + 1);
        }

        private static Dictionary<Tuple<string, string>, DocumentFormat> ReadReleasedResources()
        {
            var result = new Dictionary<Tuple<string, string>, DocumentFormat>();
            using var stream = typeof(ReleasedFormatConverter).Assembly.GetManifestResourceStream(
                typeof(ReleasedFormatConverter), @"ReleasedAuditLogResources.txt");
            using var reader = new StreamReader(stream!);
            string resourceSetName = null;
            var documentFormat = DocumentFormat.CURRENT;
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.StartsWith(@"#"))
                    continue;
                if (line.StartsWith(@"["))
                {
                    // e.g. "[PropertyNames 4.2]"
                    var parts = line.Trim('[', ']').Split(' ');
                    resourceSetName = parts[0];
                    documentFormat = new DocumentFormat(double.Parse(parts[1], CultureInfo.InvariantCulture));
                }
                else if (line.Length > 0)
                {
                    result.Add(Tuple.Create(resourceSetName, line), documentFormat);
                }
            }
            return result;
        }
    }
}
