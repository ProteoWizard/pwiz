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
using System.Xml;
using System.Xml.Linq;

namespace pwiz.SkylineAlgorithms.Formats.Sky
{
    /// <summary>
    /// The parts of a .sky document's &lt;settings_summary&gt; that its peptides' results refer
    /// to: the replicates, with their files and annotations, and the static modifications. The
    /// settings come before the first protein, and are small.
    /// </summary>
    public sealed class SkyDocumentSettings
    {
        private readonly Dictionary<string, SkyStaticModification> _staticModificationsByName;
        private readonly Dictionary<string, int> _replicateIndexesByName;

        public static readonly SkyDocumentSettings EMPTY =
            new SkyDocumentSettings(Array.Empty<SkyReplicate>(), Array.Empty<SkyStaticModification>());

        public SkyDocumentSettings(IList<SkyReplicate> replicates, IList<SkyStaticModification> staticModifications)
        {
            Replicates = replicates.ToArray();
            StaticModifications = staticModifications.ToArray();
            _staticModificationsByName = new Dictionary<string, SkyStaticModification>();
            foreach (var modification in StaticModifications)
                _staticModificationsByName.TryAdd(modification.Name, modification);
            _replicateIndexesByName = new Dictionary<string, int>();
            for (int i = 0; i < Replicates.Count; i++)
                _replicateIndexesByName.TryAdd(Replicates[i].Name, i);
        }

        /// <summary>In document order, which is the order of results in Skyline.</summary>
        public IReadOnlyList<SkyReplicate> Replicates { get; }

        public IReadOnlyList<SkyStaticModification> StaticModifications { get; }

        /// <summary>The names of the replicate annotations, in the order they first appear.</summary>
        public IEnumerable<string> ReplicateAnnotationNames
        {
            get { return Replicates.SelectMany(replicate => replicate.Annotations.Keys).Distinct(); }
        }

        public SkyStaticModification FindStaticModification(string name)
        {
            return _staticModificationsByName.TryGetValue(name, out var modification) ? modification : null;
        }

        /// <summary>The index of the replicate named <paramref name="name"/>, or -1.</summary>
        public int FindReplicateIndex(string name)
        {
            return _replicateIndexesByName.TryGetValue(name, out int index) ? index : -1;
        }

        /// <summary>
        /// The replicate, file and optimization step of a peak, from the attributes of its
        /// &lt;precursor_peak&gt; or &lt;transition_peak&gt;, or null if the settings have no such
        /// replicate or file.
        /// </summary>
        internal SkyResultKey? GetResultKey(string replicateName, string fileId, string step)
        {
            int replicateIndex = replicateName != null ? FindReplicateIndex(replicateName) : -1;
            if (replicateIndex < 0)
                return null;
            int fileIndex = Replicates[replicateIndex].FindFileIndex(fileId);
            if (fileIndex < 0)
                return null;
            return new SkyResultKey(replicateIndex, fileIndex, SkyXml.ParseInt(step) ?? 0);
        }

        internal static SkyDocumentSettings FromXml(XElement settingsSummary)
        {
            var staticModifications = settingsSummary.Element(@"peptide_settings")?.Element(@"peptide_modifications")
                ?.Element(@"static_modifications")?.Elements(@"static_modification")
                .Select(SkyStaticModification.FromXml).ToArray() ?? Array.Empty<SkyStaticModification>();
            var replicates = new List<SkyReplicate>();
            var measuredResults = settingsSummary.Element(@"measured_results");
            if (measuredResults != null)
            {
                // Before format 1.2 a replicate was a <chromatogram_group>
                foreach (var element in measuredResults.Elements().Where(e => e.Name == @"replicate" || e.Name == @"chromatogram_group"))
                    replicates.Add(SkyReplicate.FromXml(element));
            }
            return new SkyDocumentSettings(replicates, staticModifications);
        }
    }

    /// <summary>
    /// A replicate: its name, sample type, annotations and the data files imported into it.
    /// </summary>
    public sealed class SkyReplicate
    {
        public SkyReplicate(string name, string sampleType, IReadOnlyDictionary<string, string> annotations, IList<SkySampleFile> files)
        {
            Name = name;
            SampleType = sampleType;
            Annotations = annotations;
            Files = files.ToArray();
        }

        public string Name { get; }

        /// <summary>
        /// As the document has it: null (unknown), "standard", "qc", "solvent", "blank" or
        /// "double_blank".
        /// </summary>
        public string SampleType { get; }

        /// <summary>The replicate annotation values, by annotation name.</summary>
        public IReadOnlyDictionary<string, string> Annotations { get; }

        public IReadOnlyList<SkySampleFile> Files { get; }

        /// <summary>
        /// The index of the file a peak names by its sample_file id. A peak leaves the id out when
        /// the replicate has only one file. Returns -1 for an id the replicate does not have.
        /// </summary>
        public int FindFileIndex(string fileId)
        {
            if (fileId == null)
                return Files.Count > 0 ? 0 : -1;
            for (int i = 0; i < Files.Count; i++)
            {
                if (Files[i].Id == fileId)
                    return i;
            }
            return -1;
        }

        internal static SkyReplicate FromXml(XElement element)
        {
            var files = element.Elements()
                .Where(e => e.Name == @"sample_file" || e.Name == @"replicate_file" || e.Name == @"chromatogram_file")
                .Select(SkySampleFile.FromXml).ToArray();
            var annotations = new Dictionary<string, string>();
            foreach (var annotation in element.Elements(@"annotation"))
            {
                string name = (string)annotation.Attribute(@"name");
                if (name != null)
                    annotations[name] = annotation.Value;
            }
            return new SkyReplicate((string)element.Attribute(@"name") ?? string.Empty,
                (string)element.Attribute(@"sample_type"), annotations, files);
        }
    }

    /// <summary>
    /// A data file imported into a replicate.
    /// </summary>
    public sealed class SkySampleFile
    {
        public SkySampleFile(string id, string filePath, double? ticArea, DateTime? acquiredTime)
        {
            Id = id;
            FilePath = filePath;
            TicArea = ticArea;
            AcquiredTime = acquiredTime;
        }

        /// <summary>The id peaks use to name the file, when their replicate has more than one.</summary>
        public string Id { get; }

        /// <summary>The path the file was imported from, which may have "?" parameters and a
        /// "|sample|index" suffix.</summary>
        public string FilePath { get; }

        public double? TicArea { get; }

        /// <summary>
        /// The acquisition time as the document has it: Skyline writes it with no time zone, as
        /// the wall-clock time in the time zone of the computer that saved the document, which is
        /// not recorded. (Skyline's own reports take the true UTC time from the .skyd.)
        /// </summary>
        public DateTime? AcquiredTime { get; }

        /// <summary>
        /// The file name, as Skyline's MsDataFileUri.GetFileName gives it: without "?" parameters,
        /// the "|sample|index" suffix of a multi-sample file, or the folder.
        /// </summary>
        public string FileName
        {
            get
            {
                string path = FilePath;
                int cut = path.IndexOf('?');
                if (cut >= 0)
                    path = path.Substring(0, cut);
                cut = path.IndexOf('|');
                if (cut >= 0)
                    path = path.Substring(0, cut);
                int slash = path.LastIndexOfAny(new[] { '\\', '/' });
                return slash >= 0 ? path.Substring(slash + 1) : path;
            }
        }

        internal static SkySampleFile FromXml(XElement element)
        {
            string acquired = (string)element.Attribute(@"acquired_time");
            string tic = (string)element.Attribute(@"tic_area");
            return new SkySampleFile((string)element.Attribute(@"id") ?? string.Empty,
                (string)element.Attribute(@"file_path") ?? string.Empty,
                tic != null ? double.Parse(tic, CultureInfo.InvariantCulture) : null,
                acquired != null ? DateTime.Parse(acquired, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind) : null);
        }
    }

    /// <summary>
    /// A &lt;static_modification&gt; from the document settings.
    /// </summary>
    public sealed class SkyStaticModification
    {
        public SkyStaticModification(string name, string aminoAcids, char? terminus, bool isVariable, bool isExplicit,
            bool isCrosslinker, int? unimodId, bool isZeroMass)
        {
            Name = name;
            AminoAcids = aminoAcids;
            Terminus = terminus;
            IsVariable = isVariable;
            IsExplicit = isExplicit;
            IsCrosslinker = isCrosslinker;
            UnimodId = unimodId;
            IsZeroMass = isZeroMass;
        }

        public string Name { get; }

        /// <summary>The amino acids it applies to, such as "C" or "K, R", or null for any.</summary>
        public string AminoAcids { get; }

        /// <summary>'N' or 'C' for a terminal modification.</summary>
        public char? Terminus { get; }

        public bool IsVariable { get; }

        /// <summary>Whether it is only applied where a peptide names it explicitly.</summary>
        public bool IsExplicit { get; }

        public bool IsCrosslinker { get; }
        public int? UnimodId { get; }

        /// <summary>
        /// Whether it has no mass, so that Skyline leaves it out of modified sequences: one that
        /// only defines neutral losses, or whose mass is explicitly 0. A formula is taken to have
        /// mass, since its mass would take an element table to work out.
        /// </summary>
        public bool IsZeroMass { get; }

        /// <summary>A modification a peptide names that the settings do not have.</summary>
        public static SkyStaticModification Unknown(string name)
        {
            return new SkyStaticModification(name, null, null, false, true, false, null, false);
        }

        internal static SkyStaticModification FromXml(XElement element)
        {
            string terminus = (string)element.Attribute(@"terminus");
            int? unimodId = (int?)element.Attribute(@"unimod_id");
            return new SkyStaticModification((string)element.Attribute(@"name") ?? string.Empty,
                (string)element.Attribute(@"aminoacid"),
                string.IsNullOrEmpty(terminus) ? null : terminus[0],
                (bool?)element.Attribute(@"variable") ?? false,
                (bool?)element.Attribute(@"explicit_decl") ?? false,
                element.Element(@"crosslinker") != null,
                unimodId == -1 ? null : unimodId,
                IsZeroMassModification(element));
        }

        private static bool IsZeroMassModification(XElement element)
        {
            if (!string.IsNullOrEmpty((string)element.Attribute(@"formula")))
                return false;
            if (element.Attributes().Any(a => a.Name.LocalName.StartsWith(@"label_", StringComparison.Ordinal) && XmlConvert.ToBoolean(a.Value)))
                return false;
            string mass = (string)element.Attribute(@"massdiff_monoisotopic");
            return mass == null || double.Parse(mass, CultureInfo.InvariantCulture) == 0;
        }
    }

    /// <summary>
    /// Which result a peak belongs to: the replicate, the file within it and the optimization step.
    /// </summary>
    public readonly struct SkyResultKey : IEquatable<SkyResultKey>
    {
        public SkyResultKey(int replicateIndex, int fileIndex, int optimizationStep)
        {
            ReplicateIndex = replicateIndex;
            FileIndex = fileIndex;
            OptimizationStep = optimizationStep;
        }

        /// <summary>The index in <see cref="SkyDocumentSettings.Replicates"/>.</summary>
        public int ReplicateIndex { get; }

        /// <summary>The index in the replicate's <see cref="SkyReplicate.Files"/>.</summary>
        public int FileIndex { get; }

        /// <summary>0, or for collision energy (or other) optimization, the step from the center.</summary>
        public int OptimizationStep { get; }

        public bool Equals(SkyResultKey other)
        {
            return ReplicateIndex == other.ReplicateIndex && FileIndex == other.FileIndex && OptimizationStep == other.OptimizationStep;
        }

        public override bool Equals(object obj)
        {
            return obj is SkyResultKey other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(ReplicateIndex, FileIndex, OptimizationStep);
        }
    }
}
