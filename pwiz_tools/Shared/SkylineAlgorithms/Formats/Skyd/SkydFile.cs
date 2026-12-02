/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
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
using System.Text;
using pwiz.SkylineAlgorithms.Formats.Skyd.ProtoBuf;
using static System.Buffers.Binary.BinaryPrimitives;

namespace pwiz.SkylineAlgorithms.Formats.Skyd
{
    /// <summary>
    /// The text id of a group in a file before version 18: Skyline's serialized Target, or the
    /// name of a QC trace.
    /// </summary>
    public class LegacyTextId
    {
        public LegacyTextId(string text, bool isQcTrace)
        {
            Text = text;
            IsQcTrace = isQcTrace;
        }

        public string Text { get; }
        public bool IsQcTrace { get; }
    }

    /// <summary>
    /// What is in a .skyd file apart from the chromatogram data, peaks and scores, which are
    /// read from the stream when wanted. Whatever the file's version, structures come back in
    /// the current layout.
    /// <para>
    /// The reader holds no stream: each method takes the stream to read, so the caller decides
    /// how the file is opened and shared, and the data can come from anywhere a seekable
    /// stream can (a local file, a range of an archive, S3).
    /// </para>
    /// </summary>
    public class SkydFile
    {
        private const int SCORE_VALUE_SIZE = sizeof(float);

        public CacheFooter Footer { get; private set; }
        public CacheFormat Format { get; private set; }
        public CacheFormatVersion FormatVersion => Format.FormatVersion;
        public IReadOnlyList<CachedFile> Files { get; private set; }
        public ChromGroupHeader[] GroupHeaders { get; private set; }
        public ChromTransition[] Transitions { get; private set; }
        public IReadOnlyList<string> ScoreTypes { get; private set; }
        /// <summary>Where the score values start</summary>
        public long LocationScoreValues { get; private set; }

        /// <summary>
        /// From version 18, what each group's <see cref="ChromGroupHeader.TextIdIndex"/> refers to
        /// (the target, spectrum filter or QC trace); null before.
        /// </summary>
        public ChromatogramGroupIdsProto GroupIds { get; private set; }

        /// <summary>
        /// Before version 18, the text ids each group's <see cref="ChromGroupHeader.TextIdIndex"/>
        /// refers to; empty from version 18.
        /// </summary>
        public IReadOnlyList<LegacyTextId> LegacyTextIds { get; private set; }

        /// <summary>
        /// What each group's <see cref="ChromGroupHeader.TextIdIndex"/> refers to, the same way
        /// for every version: from <see cref="GroupIds"/>, or before it <see cref="LegacyTextIds"/>.
        /// </summary>
        public IReadOnlyList<SkydGroupId> GetGroupIds()
        {
            return GroupIds != null
                ? SkydGroupId.FromProto(GroupIds)
                : LegacyTextIds.Select(SkydGroupId.FromLegacyTextId).ToArray();
        }

        /// <summary>
        /// Bytes of chromatogram data at the start of the file, before the structures.
        /// </summary>
        public long DataLength
        {
            get
            {
                // Scan ids, which follow the data, start in version 9
                return FormatVersion > CacheFormatVersion.Eight ? Footer.LocationScanIds : Footer.LocationPeaks;
            }
        }

        public bool IsEmpty => Files.Count == 0;

        /// <summary>
        /// Reads everything but the chromatogram data, peaks and scores. A file with no data
        /// files reads as empty, and Skyline rebuilds it.
        /// </summary>
        public static SkydFile Read(Stream stream)
        {
            var footer = CacheFooter.Read(stream);
            var result = new SkydFile
            {
                Footer = footer,
                Format = CacheFormat.FromFooter(footer),
                Files = Array.Empty<CachedFile>(),
                GroupHeaders = Array.Empty<ChromGroupHeader>(),
                Transitions = Array.Empty<ChromTransition>(),
                ScoreTypes = Array.Empty<string>(),
                LegacyTextIds = Array.Empty<LegacyTextId>(),
            };
            if (IsEmptyOrCorrupted(stream, footer))
            {
                return result;
            }
            result.Files = ReadFiles(stream, footer, result.Format);
            result.ReadGroupHeaders(stream);
            result.ReadScoreTypes(stream);
            var format = result.Format;
            result.Transitions = SkydIo.ReadArray(stream, footer.LocationTransitions, footer.NumTransitions,
                format.ChromTransitionSize, ChromTransition.SIZE,
                bytes => ChromTransition.Read(bytes, format.FormatVersion));
            return result;
        }

        /// <summary>
        /// Reads only the data files, which is much less than <see cref="Read"/> reads.
        /// </summary>
        public static IReadOnlyList<CachedFile> ReadCachedFiles(Stream stream)
        {
            var footer = CacheFooter.Read(stream);
            if (IsEmptyOrCorrupted(stream, footer))
            {
                return Array.Empty<CachedFile>();
            }
            return ReadFiles(stream, footer, CacheFormat.FromFooter(footer));
        }

        /// <summary>
        /// True for a file with no data files, which reads as empty; throws if the footer cannot
        /// be right.
        /// </summary>
        private static bool IsEmptyOrCorrupted(Stream stream, CacheFooter footer)
        {
            if (footer.FormatVersion < CacheFormatVersion.Two || footer.NumFiles == 0)
            {
                return true;
            }
            if (footer.IsCorrupted(stream.Length))
            {
                throw new InvalidDataException(SkydResources.SkydFile_The_file_appears_to_be_corrupted_and_cannot_be_read);
            }
            return false;
        }

        private static CachedFile[] ReadFiles(Stream stream, CacheFooter footer, CacheFormat format)
        {
            stream.Seek(footer.LocationFiles, SeekOrigin.Begin);
            var files = new CachedFile[footer.NumFiles];
            for (int i = 0; i < files.Length; i++)
            {
                files[i] = CachedFile.Read(stream, format);
            }
            return files;
        }

        private void ReadGroupHeaders(Stream stream)
        {
            var format = Format;
            if (FormatVersion >= CacheFormatVersion.Seventeen)
            {
                // Skyline reads group ids as protocol buffers only from version 18, but it writes
                // them that way, and the group header layout they go with, from version 17
                GroupIds = ChromatogramGroupIdsProto.Parser.ParseFrom(
                    SkydIo.ReadBytesAt(stream, Footer.LocationTextIdBytes, Footer.NumTextIdBytes));
                GroupHeaders = SkydIo.ReadArray(stream, Footer.LocationHeaders, Footer.NumChromatograms,
                    format.ChromGroupHeaderSize, ChromGroupHeader.SIZE,
                    bytes => ChromGroupHeader.Read(bytes, format.FormatVersion));
                return;
            }

            byte[] textIdBytes = null;
            if (FormatVersion > CacheFormatVersion.Four)
            {
                textIdBytes = SkydIo.ReadBytesAt(stream, Footer.LocationTextIdBytes, Footer.NumTextIdBytes);
            }
            ChromGroupHeader16[] oldHeaders;
            if (FormatVersion > CacheFormatVersion.Four)
            {
                int sizeOnDisk = format.ChromGroupHeaderSize;
                oldHeaders = SkydIo.ReadArray(stream, Footer.LocationHeaders, Footer.NumChromatograms,
                    sizeOnDisk, ChromGroupHeader16.SIZE, bytes => ChromGroupHeader16.Read(bytes, sizeOnDisk));
            }
            else
            {
                oldHeaders = SkydIo.ReadArray(stream, Footer.LocationHeaders, Footer.NumChromatograms,
                    format.ChromGroupHeaderSize, format.ChromGroupHeaderSize, ChromGroupHeader16.ReadVersion4);
            }

            var textIds = new List<LegacyTextId>();
            var textIdIndexes = new Dictionary<(string, bool), int>();
            var headers = new ChromGroupHeader[oldHeaders.Length];
            for (int i = 0; i < oldHeaders.Length; i++)
            {
                var oldHeader = oldHeaders[i];
                int textIdIndex = -1;
                if (oldHeader.TextIdIndex != -1)
                {
                    var key = (Encoding.UTF8.GetString(textIdBytes, oldHeader.TextIdIndex, oldHeader.TextIdLen),
                        oldHeader.IsQcTrace);
                    if (!textIdIndexes.TryGetValue(key, out textIdIndex))
                    {
                        textIdIndex = textIds.Count;
                        textIds.Add(new LegacyTextId(key.Item1, key.Item2));
                        textIdIndexes.Add(key, textIdIndex);
                    }
                }
                headers[i] = oldHeader.ToCurrent(textIdIndex);
            }
            GroupHeaders = headers;
            LegacyTextIds = textIds;
        }

        private void ReadScoreTypes(Stream stream)
        {
            if (FormatVersion <= CacheFormatVersion.Four || Footer.NumScoreTypes <= 0)
            {
                return;
            }
            stream.Seek(Footer.LocationScores, SeekOrigin.Begin);
            var lengths = SkydIo.ReadBytes(stream, Footer.NumScoreTypes * sizeof(int));
            var scoreTypes = new string[Footer.NumScoreTypes];
            for (int i = 0; i < scoreTypes.Length; i++)
            {
                int length = ReadInt32LittleEndian(lengths.AsSpan(i * sizeof(int)));
                scoreTypes[i] = Encoding.UTF8.GetString(SkydIo.ReadBytes(stream, length));
            }
            ScoreTypes = scoreTypes;
            LocationScoreValues = stream.Position;
        }

        /// <summary>
        /// The transitions of a group, in the order of its chromatograms.
        /// </summary>
        public ArraySegment<ChromTransition> GetTransitions(ChromGroupHeader header)
        {
            return new ArraySegment<ChromTransition>(Transitions, header.StartTransitionIndex, header.NumTransitions);
        }

        /// <summary>
        /// The group's chromatogram data as stored: compressed, for
        /// <see cref="SkydChromatogramGroup.Decode(byte[], ChromGroupHeader, IReadOnlyList{ChromTransition})"/>.
        /// </summary>
        public byte[] ReadCompressedChromatograms(Stream stream, ChromGroupHeader header)
        {
            return SkydIo.ReadBytesAt(stream, header.LocationPoints, header.CompressedSize);
        }

        public SkydChromatogramGroup ReadChromatograms(Stream stream, ChromGroupHeader header)
        {
            return SkydChromatogramGroup.Decode(ReadCompressedChromatograms(stream, header), header,
                GetTransitions(header));
        }

        /// <summary>
        /// The group's peaks, transition by transition: <see cref="ChromGroupHeader.NumPeaks"/>
        /// for its first transition, then as many for the next, and so on.
        /// </summary>
        public ChromPeak[] ReadPeaks(Stream stream, ChromGroupHeader header)
        {
            return ReadPeaksStartingAt(stream, header.StartPeakIndex, header.NumPeaks * header.NumTransitions);
        }

        public ChromPeak[] ReadPeaksStartingAt(Stream stream, long startPeakIndex, int count)
        {
            return ReadPeaksStartingAt(stream, Footer.LocationPeaks, Format.ChromPeakSize, startPeakIndex, count);
        }

        /// <summary>
        /// Reads peaks given where the peaks start and their size on disk.
        /// </summary>
        public static ChromPeak[] ReadPeaksStartingAt(Stream stream, long locationPeaks, int peakSizeOnDisk,
            long startPeakIndex, int count)
        {
            return SkydIo.ReadArray(stream, locationPeaks + peakSizeOnDisk * startPeakIndex, count,
                peakSizeOnDisk, ChromPeak.SIZE, ChromPeak.Read);
        }

        /// <summary>
        /// The group's scores: for each of its peaks, a value for each of <see cref="ScoreTypes"/>.
        /// </summary>
        public float[] ReadScores(Stream stream, ChromGroupHeader header)
        {
            int count = header.NumPeaks * ScoreTypes.Count;
            if (count == 0)
            {
                return Array.Empty<float>();
            }
            return ReadScoresStartingAt(stream, header.StartScoreIndex, count);
        }

        public float[] ReadScoresStartingAt(Stream stream, long startScoreIndex, int count)
        {
            return ReadScoresStartingAt(stream, LocationScoreValues, startScoreIndex, count);
        }

        /// <summary>
        /// Reads score values given where the score values start.
        /// </summary>
        public static float[] ReadScoresStartingAt(Stream stream, long locationScoreValues, long startScoreIndex,
            int count)
        {
            var bytes = SkydIo.ReadBytesAt(stream, locationScoreValues + startScoreIndex * SCORE_VALUE_SIZE,
                count * SCORE_VALUE_SIZE);
            return Enumerable.Range(0, count)
                .Select(i => ReadSingleLittleEndian(bytes.AsSpan(i * SCORE_VALUE_SIZE))).ToArray();
        }

        /// <summary>
        /// A file's scan id data: a ResultFileMetaDataProto when
        /// <see cref="CachedFile.HasResultFileData"/>, otherwise Skyline's older scan id format.
        /// Empty when the file has none.
        /// </summary>
        public byte[] ReadScanIdBytes(Stream stream, CachedFile file)
        {
            if (file.SizeScanIds == 0)
            {
                return Array.Empty<byte>();
            }
            return SkydIo.ReadBytesAt(stream, Footer.LocationScanIds + file.LocationScanIds, file.SizeScanIds);
        }
    }
}
