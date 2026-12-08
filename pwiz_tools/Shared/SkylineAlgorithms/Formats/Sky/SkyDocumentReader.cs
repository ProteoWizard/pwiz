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
using System.Xml;
using System.Xml.Linq;

namespace pwiz.SkylineAlgorithms.Formats.Sky
{
    /// <summary>
    /// Reads a Skyline document (.sky) one peptide at a time, so that a document of any size can
    /// be read without loading it: the settings first, then each &lt;peptide&gt; with the
    /// protein it belongs to.
    /// <code>
    /// using var reader = new SkyDocumentReader(stream);
    /// foreach (var entry in reader.ReadPeptides())
    /// {
    ///     SkyPeptide peptide = entry.Parse();
    ///     ...
    /// }
    /// </code>
    /// <see cref="SkyPeptideEntry.Parse"/> may be called on other threads, in any order, while
    /// the reader goes on: a large document can be read by one thread and parsed by several, as
    /// Skyline's own DocumentReader does.
    /// Small molecules (&lt;molecule&gt;) are not read.
    /// </summary>
    public sealed class SkyDocumentReader : IDisposable
    {
        private readonly XmlReader _reader;
        private bool _readingPeptides;

        /// <summary>
        /// Reads the start of the document, through its settings. The stream is read from start
        /// to end, never seeked.
        /// </summary>
        public SkyDocumentReader(Stream stream)
        {
            _reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                IgnoreWhitespace = true,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
                DtdProcessing = DtdProcessing.Prohibit,
            });
            _reader.MoveToContent();
            if (_reader.LocalName != @"srm_settings")
                throw new InvalidDataException(SkyResources.SkyDocumentReader_The_file_is_not_a_Skyline_document);
            FormatVersion = _reader.GetAttribute(@"format_version");
            SoftwareVersion = _reader.GetAttribute(@"software_version");
            if (SkyXml.EnterElement(_reader) && SkyXml.NextChild(_reader) && _reader.LocalName == @"settings_summary")
                Settings = SkyDocumentSettings.FromXml((XElement)XNode.ReadFrom(_reader));
        }

        /// <summary>The document format, such as "24.1".</summary>
        public string FormatVersion { get; }

        /// <summary>The Skyline that saved the document, such as "Skyline (64-bit) 24.1.0.199".</summary>
        public string SoftwareVersion { get; }

        public SkyDocumentSettings Settings { get; } = SkyDocumentSettings.EMPTY;

        /// <summary>
        /// Each peptide in the document, in document order. Can be enumerated once.
        /// </summary>
        public IEnumerable<SkyPeptideEntry> ReadPeptides()
        {
            if (_readingPeptides)
                throw new InvalidOperationException(@"The peptides can only be read once");
            _readingPeptides = true;
            return ReadPeptideGroups();
        }

        public void Dispose()
        {
            _reader.Dispose();
        }

        private IEnumerable<SkyPeptideEntry> ReadPeptideGroups()
        {
            // The constructor left the reader on the element after <settings_summary>
            while (_reader.NodeType == XmlNodeType.Element || SkyXml.NextChild(_reader))
            {
                switch (_reader.LocalName)
                {
                    case SkyPeptideGroup.PROTEIN:
                    case SkyPeptideGroup.PEPTIDE_LIST:
                    case SkyPeptideGroup.PROTEIN_GROUP:
                        foreach (var entry in ReadPeptideGroup())
                            yield return entry;
                        break;
                    default:
                        _reader.Skip();
                        break;
                }
            }
        }

        private IEnumerable<SkyPeptideEntry> ReadPeptideGroup()
        {
            var group = ReadPeptideGroupAttributes(_reader);
            var members = new List<SkyPeptideGroup>();
            if (!SkyXml.EnterElement(_reader))
                yield break;
            while (SkyXml.NextChild(_reader))
            {
                switch (_reader.LocalName)
                {
                    case SkyPeptideGroup.PROTEIN when group.ElementName == SkyPeptideGroup.PROTEIN_GROUP:
                        // The members come before the group's peptides
                        var member = ReadPeptideGroupAttributes(_reader);
                        member.Sequence = ReadSequence();
                        members.Add(member);
                        group.Members = members.ToArray();
                        break;
                    case @"sequence":
                        group.Sequence = SkyXml.RemoveWhitespace(_reader.ReadElementContentAsString());
                        break;
                    case @"peptide":
                        yield return new SkyPeptideEntry(group, (XElement)XNode.ReadFrom(_reader), Settings);
                        break;
                    default:
                        // <molecule>, notes, annotations, alternative proteins
                        _reader.Skip();
                        break;
                }
            }
        }

        private static SkyPeptideGroup ReadPeptideGroupAttributes(XmlReader reader)
        {
            return new SkyPeptideGroup
            {
                ElementName = reader.LocalName,
                Name = reader.GetAttribute(@"name"),
                LabelName = reader.GetAttribute(@"label_name"),
                Description = reader.GetAttribute(@"description"),
                Accession = reader.GetAttribute(@"accession"),
                Gene = reader.GetAttribute(@"gene"),
                IsDecoy = SkyXml.ParseBool(reader.GetAttribute(@"decoy")) ?? false,
            };
        }

        /// <summary>The &lt;sequence&gt; of the protein the reader is on, consuming the protein.</summary>
        private string ReadSequence()
        {
            string sequence = null;
            if (!SkyXml.EnterElement(_reader))
                return null;
            while (SkyXml.NextChild(_reader))
            {
                if (_reader.LocalName == @"sequence")
                    sequence = SkyXml.RemoveWhitespace(_reader.ReadElementContentAsString());
                else
                    _reader.Skip();
            }
            return sequence;
        }
    }

    /// <summary>
    /// A &lt;peptide&gt; read out of a document, not yet parsed.
    /// </summary>
    public sealed class SkyPeptideEntry
    {
        private readonly XElement _element;

        internal SkyPeptideEntry(SkyPeptideGroup group, XElement element, SkyDocumentSettings settings)
        {
            Group = group;
            _element = element;
            Settings = settings;
        }

        public SkyPeptideGroup Group { get; }
        public SkyDocumentSettings Settings { get; }

        /// <summary>The peptide, with its precursors, transitions and results. Safe to call on any thread.</summary>
        public SkyPeptide Parse()
        {
            return new SkyPeptideParser(_element, Settings).Parse(Group);
        }
    }

    /// <summary>Helpers for walking a .sky document one element at a time with an <see cref="XmlReader"/>.</summary>
    internal static class SkyXml
    {
        /// <summary>
        /// Moves inside the current element. Returns false, having consumed it, if it is empty.
        /// </summary>
        public static bool EnterElement(XmlReader reader)
        {
            bool isEmpty = reader.IsEmptyElement;
            reader.Read();
            return !isEmpty;
        }

        /// <summary>
        /// Advances to the next child element of the element entered with <see cref="EnterElement"/>.
        /// Returns false after consuming the parent's end tag. The caller must consume each child
        /// (read it or Skip()) before calling again.
        /// </summary>
        public static bool NextChild(XmlReader reader)
        {
            while (true)
            {
                switch (reader.MoveToContent())
                {
                    case XmlNodeType.Element:
                        return true;
                    case XmlNodeType.EndElement:
                        reader.Read();
                        return false;
                    case XmlNodeType.None:
                        return false;
                    default:
                        reader.Read();
                        break;
                }
            }
        }

        public static int? ParseInt(string value)
        {
            return value == null ? null : int.Parse(value, CultureInfo.InvariantCulture);
        }

        public static double? ParseDouble(string value)
        {
            return value == null ? null : double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Skyline keeps peak values as float, so they are parsed as float and widened, which
        /// gives the same double Skyline reports (36.30489 becomes 36.304889678955078).
        /// </summary>
        public static double? ParseFloat(string value)
        {
            return value == null ? null : float.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        public static bool? ParseBool(string value)
        {
            return value == null ? null : XmlConvert.ToBoolean(value.ToLowerInvariant());
        }

        public static string RemoveWhitespace(string value)
        {
            return new string(value.Where(c => !char.IsWhiteSpace(c)).ToArray());
        }
    }
}
