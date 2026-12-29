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

using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Resources;
using System.Text;
using pwiz.Common.Collections;

namespace pwiz.Skyline.Model.AuditLog
{
    /// <summary>
    /// The English text of a message with the type of each of its arguments. A placeholder is
    /// "{0}" for a string, or names the type of its argument, as in "{0:int}", or "{0:msg}"
    /// for a nested message. A number may have a format after its type, as in "{0:double:0.00}".
    /// The localized text is the resource with the same name as the English text, and has no types
    /// or formats of numbers.
    /// </summary>
    public class MessageTemplate
    {
        /// <param name="annotatedTemplate">The English text, with the types of its arguments</param>
        /// <param name="resourceManager">Has the localized text, or null for text that is not localized</param>
        /// <param name="resourceName">The name of the resource, which is found by the English text if this is null</param>
        public MessageTemplate(string annotatedTemplate, ResourceManager resourceManager, string resourceName = null)
        {
            AnnotatedTemplate = annotatedTemplate;
            ResourceManager = resourceManager;
            ArgumentTypes = ImmutableList.ValueOf(ExtractArgumentTypes(annotatedTemplate, out string invariantTemplate));
            InvariantTemplate = invariantTemplate;
            ResourceName = resourceName ?? FindResourceName(ResourceManager, InvariantTemplate);
        }
        public string AnnotatedTemplate { get; init; }
        public string InvariantTemplate { get; init; }

        public string ResourceName { get; init; }
        public ResourceManager ResourceManager { get; init; }

        /// <summary>
        /// The type of each argument, by index.
        /// </summary>
        public ImmutableList<ArgumentType> ArgumentTypes { get; init; }

        /// <summary>
        /// The type of an argument, which is a string if the template has no placeholder for it.
        /// </summary>
        public ArgumentType GetArgumentType(int index)
        {
            return index < ArgumentTypes.Count ? ArgumentTypes[index] : ArgumentType.STRING;
        }

        public string GetLocalizedTemplate(CultureInfo cultureInfo)
        {
            if (ResourceManager == null || string.IsNullOrEmpty(ResourceName))
            {
                return InvariantTemplate;
            }

            var localizedTemplate = ResourceManager.GetString(ResourceName, cultureInfo);
            if (localizedTemplate == null ||
                localizedTemplate == ResourceManager.GetString(ResourceName, CultureInfo.InvariantCulture))
            {
                return InvariantTemplate;
            }

            return localizedTemplate;
        }

        protected bool Equals(MessageTemplate other)
        {
            return InvariantTemplate == other.InvariantTemplate && ResourceName == other.ResourceName &&
                   ResourceManager?.BaseName == other.ResourceManager?.BaseName;
        }

        public override bool Equals(object obj)
        {
            if (ReferenceEquals(null, obj)) return false;
            if (ReferenceEquals(this, obj)) return true;
            if (obj.GetType() != GetType()) return false;
            return Equals((MessageTemplate) obj);
        }

        public override int GetHashCode()
        {
            return InvariantTemplate.GetHashCode();
        }

        /// <summary>
        /// The text and the placeholders of the template, in order.
        /// </summary>
        public IEnumerable<Part> GetParts()
        {
            var text = new StringBuilder();
            for (int i = 0; i < InvariantTemplate.Length; i++)
            {
                var c = InvariantTemplate[i];
                if ((c == '{' || c == '}') && i + 1 < InvariantTemplate.Length && InvariantTemplate[i + 1] == c)
                {
                    text.Append(c);
                    i++;
                    continue;
                }
                if (c == '{')
                {
                    int end = InvariantTemplate.IndexOf('}', i + 1);
                    if (end > i && TryParsePlaceholder(InvariantTemplate.Substring(i + 1, end - i - 1), out var index, out _, out _))
                    {
                        if (text.Length > 0)
                            yield return new Part(text.ToString(), -1);
                        text.Clear();
                        yield return new Part(null, index);
                        i = end;
                        continue;
                    }
                }
                text.Append(c);
            }
            if (text.Length > 0)
                yield return new Part(text.ToString(), -1);
        }

        /// <summary>
        /// Either text or, if <see cref="Text"/> is null, the placeholder of an argument.
        /// </summary>
        public class Part
        {
            public Part(string text, int argumentIndex)
            {
                Text = text;
                ArgumentIndex = argumentIndex;
            }

            public string Text { get; }
            public int ArgumentIndex { get; }
        }

        /// <summary>
        /// Returns the type of each argument, by index, a string for a placeholder that names no
        /// type, and gives the template for <see cref="string.Format(string, object[])"/>: each placeholder
        /// without its type and the format of a number, which is part of the type, e.g. "{0}" for
        /// "{0:int}" and for "{0:double:0.00}". A placeholder whose second part is not a type, such
        /// as "{0:G}", is kept as it is.
        /// </summary>
        public static IList<ArgumentType> ExtractArgumentTypes(string annotatedTemplate,
            out string invariantTemplate)
        {
            var types = new List<ArgumentType>();
            var result = new StringBuilder(annotatedTemplate.Length);
            for (int i = 0; i < annotatedTemplate.Length; i++)
            {
                var c = annotatedTemplate[i];
                if ((c == '{' || c == '}') && i + 1 < annotatedTemplate.Length && annotatedTemplate[i + 1] == c)
                {
                    result.Append(c).Append(c);
                    i++;
                    continue;
                }
                if (c == '{')
                {
                    int end = annotatedTemplate.IndexOf('}', i + 1);
                    if (end > i && TryParsePlaceholder(annotatedTemplate.Substring(i + 1, end - i - 1),
                            out var index, out var type, out var format))
                    {
                        while (types.Count <= index)
                            types.Add(ArgumentType.STRING);
                        if (type != ArgumentType.STRING)
                            types[index] = type;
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
            invariantTemplate = result.ToString();
            return types;
        }

        /// <summary>
        /// The part after the first colon of each placeholder that has one, which names the type
        /// of the argument in an annotated template, e.g. "int" for "{0:int}".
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
                var typeStart = placeholder.IndexOf(':');
                if (typeStart > 0 && int.TryParse(placeholder.Substring(0, typeStart), NumberStyles.None, CultureInfo.InvariantCulture, out _))
                {
                    var typeEnd = placeholder.IndexOf(':', typeStart + 1);
                    yield return typeEnd < 0
                        ? placeholder.Substring(typeStart + 1)
                        : placeholder.Substring(typeStart + 1, typeEnd - typeStart - 1);
                }
                i = end;
            }
        }

        public string Format(object[] arguments)
        {
            return string.Format(GetLocalizedTemplate(CultureInfo.CurrentUICulture), arguments);
        }

        /// <summary>
        /// Reads a placeholder (without its braces): the argument index, then the type of the
        /// argument if the part after the first colon is a type, with any format of a number after
        /// that. The type is a string if the placeholder names none, and what follows the index is
        /// then the format.
        /// </summary>
        private static bool TryParsePlaceholder(string placeholder, out int index, out ArgumentType type, out string format)
        {
            type = ArgumentType.STRING;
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
            var namedType = ArgumentType.FromName(candidate);
            if (namedType == null)
            {
                format = rest;
                return true;
            }
            type = namedType.IsDouble && typeEnd >= 0 ? ArgumentType.FormattedDouble(rest.Substring(typeEnd + 1)) : namedType;
            return true;
        }

        private static readonly ConcurrentDictionary<ResourceManager, IDictionary<string, string>> RESOURCE_NAMES =
            new ConcurrentDictionary<ResourceManager, IDictionary<string, string>>();

        private static string FindResourceName(ResourceManager resourceManager, string invariantText)
        {
            if (resourceManager == null)
            {
                return null;
            }

            var resourceNames = RESOURCE_NAMES.GetOrAdd(resourceManager, GetResourceNames);
            return resourceNames.TryGetValue(invariantText, out var name) ? name : null;
        }

        /// <summary>
        /// The name of each string resource, by its invariant text without the types of its
        /// arguments, because a message may be given where the template names another type. Where
        /// several resources have the same text, the first by name is kept, so that the choice
        /// does not depend on the order they are read in.
        /// </summary>
        private static IDictionary<string, string> GetResourceNames(ResourceManager resourceManager)
        {
            var result = new Dictionary<string, string>();
            var resourceSet = resourceManager.GetResourceSet(CultureInfo.InvariantCulture, true, false);
            if (resourceSet == null)
            {
                return result;
            }

            foreach (DictionaryEntry entry in resourceSet)
            {
                if (!(entry.Value is string text))
                {
                    continue;
                }

                ExtractArgumentTypes(text, out var invariantTemplate);
                var name = (string) entry.Key;
                if (!result.TryGetValue(invariantTemplate, out var existing) || string.CompareOrdinal(name, existing) < 0)
                {
                    result[invariantTemplate] = name;
                }
            }

            return result;
        }
    }
}
