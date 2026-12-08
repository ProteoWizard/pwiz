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

namespace pwiz.SkylineAlgorithms.Formats.Skyd
{
    /// <summary>
    /// The versions of the .skyd format (Skyline's chromatogram cache).
    /// </summary>
    public enum CacheFormatVersion
    {
        Two = 2,
        Three = 3,
        Four = 4,
        Five = 5,
        Six = 6,
        Seven = 7, // UTF-8 strings
        Eight = 8, // Ion mobility
        Nine = 9, // Abbreviated scan ids
        Ten = 10, // Waters lockmass correction in the file path syntax
        Eleven = 11, // Chromatogram start and end times, uncompressed size, signed precursor m/z
        Twelve = 12, // Structure sizes in the footer
        Thirteen = 13, // TIC area in the file header
        Fourteen = 14, // Sample id and serial number in the file header; centroiding moves to the flags
        Fifteen = 15, // Import time in the file header
        Sixteen = 16, // Peak skewness and kurtosis
        Seventeen = 17, // Optimization step in the transition; new group header layout
        Eighteen = 18, // Group ids, with spectrum class filters, as protocol buffers
        Nineteen = 19, // Max peak score in the group header
        CURRENT = Nineteen,
    }

    /// <summary>
    /// The version of a .skyd file and the size on disk of each of its structures. From
    /// <see cref="CacheFormatVersion.Twelve"/> the sizes are in the file, so a reader can skip
    /// fields added after it was written; before that they follow from the version.
    /// </summary>
    public class CacheFormat
    {
        public static readonly CacheFormat CURRENT = FromVersion(CacheFormatVersion.CURRENT);

        public CacheFormat(CacheFormatVersion formatVersion, CacheFormatVersion versionRequired, int cachedFileSize,
            int chromGroupHeaderSize, int chromTransitionSize, int chromPeakSize)
        {
            FormatVersion = formatVersion;
            VersionRequired = versionRequired;
            CachedFileSize = cachedFileSize;
            ChromGroupHeaderSize = chromGroupHeaderSize;
            ChromTransitionSize = chromTransitionSize;
            ChromPeakSize = chromPeakSize;
        }

        public CacheFormatVersion FormatVersion { get; }

        /// <summary>
        /// The oldest version that can read the file: never newer than <see cref="FormatVersion"/>.
        /// </summary>
        public CacheFormatVersion VersionRequired { get; }

        public int CachedFileSize { get; }
        public int ChromGroupHeaderSize { get; }
        public int ChromTransitionSize { get; }
        public int ChromPeakSize { get; }

        public static CacheFormat FromVersion(CacheFormatVersion formatVersion)
        {
            return new CacheFormat(formatVersion, GetVersionRequired(formatVersion),
                CachedFile.GetSizeOnDisk(formatVersion), ChromGroupHeader.GetSizeOnDisk(formatVersion),
                ChromTransition.GetSizeOnDisk(formatVersion), ChromPeak.GetSizeOnDisk(formatVersion));
        }

        public static CacheFormat FromFooter(CacheFooter footer)
        {
            if (footer.FormatVersion >= CacheFooter.WITH_STRUCT_SIZES)
            {
                return new CacheFormat(footer.FormatVersion, footer.VersionRequired, footer.CachedFileSize,
                    footer.ChromGroupHeaderSize, footer.ChromTransitionSize, footer.ChromPeakSize);
            }
            return FromVersion(footer.FormatVersion);
        }

        /// <summary>
        /// The oldest version that can read a file of this version. Structure sizes are in the file
        /// from version 12, so older readers skip fields added later; the required version moves
        /// only when something is added that they could not skip.
        /// </summary>
        public static CacheFormatVersion GetVersionRequired(CacheFormatVersion formatVersion)
        {
            if (formatVersion <= CacheFooter.WITH_STRUCT_SIZES)
            {
                return formatVersion;
            }
            if (formatVersion < CacheFormatVersion.Fourteen)
            {
                return CacheFooter.WITH_STRUCT_SIZES;
            }
            if (formatVersion < CacheFormatVersion.Seventeen)
            {
                // Version 14 added variable length text after each file header
                return CacheFormatVersion.Fourteen;
            }
            // Version 17 changed the group header and transition layouts
            return CacheFormatVersion.Seventeen;
        }
    }
}
