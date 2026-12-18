/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Mythos 5.2) <noreply .at. anthropic.com>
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
using System.IO;
using System.Linq;
using System.Xml;
using pwiz.Common.Collections;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Util;

namespace pwiz.Skyline.Model.DocSettings
{
    /// <summary>
    /// Names an algorithm that a document uses for part of its data processing, together with the
    /// values of the algorithm's parameters. The algorithm is identified by the name of the
    /// library which provides it (Skyline itself, or a plug-in) and its name within that library,
    /// so that a document can be opened whether or not the library is installed.
    /// </summary>
    public sealed class AlgorithmReference : Immutable, IAuditLogObject, IEquatable<AlgorithmReference>
    {
        public AlgorithmReference(string library, string algorithm,
            IEnumerable<KeyValuePair<string, string>> parameters = null)
        {
            if (string.IsNullOrEmpty(library))
                throw new ArgumentException(nameof(library));
            if (string.IsNullOrEmpty(algorithm))
                throw new ArgumentException(nameof(algorithm));
            Library = library;
            Algorithm = algorithm;
            Parameters = ImmutableList.ValueOfOrEmpty(parameters?.OrderBy(kvp => kvp.Key, StringComparer.Ordinal));
        }

        /// <summary>
        /// The stable name of the library that provides the algorithm.
        /// </summary>
        public string Library { get; }

        /// <summary>
        /// The stable name of the algorithm within its library.
        /// </summary>
        public string Algorithm { get; }

        /// <summary>
        /// The parameter values that differ from the algorithm's defaults, in order of name.
        /// </summary>
        public ImmutableList<KeyValuePair<string, string>> Parameters { get; }

        public string AuditLogText
        {
            get { return ToString(); }
        }

        public bool IsName
        {
            get { return true; }
        }

        #region XML

        private enum ATTR
        {
            library,
            algorithm,
            name,
            value
        }

        private enum EL
        {
            parameter
        }

        /// <summary>
        /// Writes the attributes and child elements. The caller writes the start and end of the
        /// element, since its name depends on what the algorithm is used for.
        /// </summary>
        public void WriteXml(XmlWriter writer)
        {
            writer.WriteAttribute(ATTR.library, Library);
            writer.WriteAttribute(ATTR.algorithm, Algorithm);
            foreach (var parameter in Parameters)
            {
                writer.WriteStartElement(EL.parameter);
                writer.WriteAttribute(ATTR.name, parameter.Key);
                writer.WriteAttribute(ATTR.value, parameter.Value);
                writer.WriteEndElement();
            }
        }

        /// <summary>
        /// Reads the element that the reader is positioned on, and moves past it.
        /// </summary>
        public static AlgorithmReference ReadXml(XmlReader reader)
        {
            string library = reader.GetAttribute(ATTR.library);
            string algorithm = reader.GetAttribute(ATTR.algorithm);
            var parameters = new List<KeyValuePair<string, string>>();
            bool isEmpty = reader.IsEmptyElement;
            reader.Read();
            if (!isEmpty)
            {
                while (reader.IsStartElement(EL.parameter))
                {
                    parameters.Add(new KeyValuePair<string, string>(reader.GetAttribute(ATTR.name),
                        reader.GetAttribute(ATTR.value) ?? string.Empty));
                    reader.Skip();
                }
                reader.ReadEndElement();
            }
            if (string.IsNullOrEmpty(library) || string.IsNullOrEmpty(algorithm) ||
                parameters.Any(parameter => string.IsNullOrEmpty(parameter.Key)))
            {
                throw new InvalidDataException();
            }
            return new AlgorithmReference(library, algorithm, parameters);
        }

        #endregion

        public bool Equals(AlgorithmReference other)
        {
            if (ReferenceEquals(null, other)) return false;
            if (ReferenceEquals(this, other)) return true;
            return Library == other.Library && Algorithm == other.Algorithm &&
                   Parameters.SequenceEqual(other.Parameters);
        }

        public override bool Equals(object obj)
        {
            return ReferenceEquals(this, obj) || obj is AlgorithmReference other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hashCode = Library.GetHashCode();
                hashCode = (hashCode * 397) ^ Algorithm.GetHashCode();
                foreach (var parameter in Parameters)
                {
                    hashCode = (hashCode * 397) ^ parameter.Key.GetHashCode();
                    hashCode = (hashCode * 397) ^ (parameter.Value?.GetHashCode() ?? 0);
                }
                return hashCode;
            }
        }

        public const char NAME_SEPARATOR = '/';
        public const char PARAMETER_SEPARATOR = ':';
        public const char VALUE_SEPARATOR = '=';

        /// <summary>
        /// Returns the reference which a piece of text of the form
        /// "library/algorithm:name=value:name=value" stands for.
        /// </summary>
        /// <exception cref="FormatException">The text does not have that form</exception>
        public static AlgorithmReference Parse(string text)
        {
            return TryParse(text) ?? throw new FormatException(string.Format(
                DocSettingsResources.AlgorithmReference_Parse___0___does_not_name_an_algorithm__Use_the_form_library_algorithm_name_value_,
                text));
        }

        /// <summary>
        /// Returns the reference which a piece of text stands for (see <see cref="Parse"/>), or
        /// null if the text does not have the right form.
        /// </summary>
        public static AlgorithmReference TryParse(string text)
        {
            var parts = (text ?? string.Empty).Split(PARAMETER_SEPARATOR);
            var names = parts[0].Split(NAME_SEPARATOR);
            bool valid = names.Length == 2 && !names.Any(string.IsNullOrWhiteSpace);
            var parameters = new List<KeyValuePair<string, string>>();
            foreach (var part in parts.Skip(1))
            {
                int valueIndex = part.IndexOf(VALUE_SEPARATOR);
                if (valueIndex <= 0)
                    valid = false;
                else
                    parameters.Add(new KeyValuePair<string, string>(part.Substring(0, valueIndex), part.Substring(valueIndex + 1)));
            }
            if (!valid || parameters.Select(parameter => parameter.Key).Distinct().Count() != parameters.Count)
            {
                return null;
            }
            return new AlgorithmReference(names[0], names[1], parameters);
        }

        /// <summary>
        /// Returns the text which <see cref="Parse"/> reads.
        /// </summary>
        public string ToParsableString()
        {
            return string.Concat(new[] { Library + NAME_SEPARATOR + Algorithm }.Concat(Parameters.Select(parameter =>
                PARAMETER_SEPARATOR + parameter.Key + VALUE_SEPARATOR + parameter.Value)));
        }

        public override string ToString()
        {
            string name = Library + '/' + Algorithm;
            if (Parameters.Count == 0)
                return name;
            return name + @" (" + string.Join(@", ", Parameters.Select(parameter => parameter.Key + '=' + parameter.Value)) + ')';
        }
    }
}
