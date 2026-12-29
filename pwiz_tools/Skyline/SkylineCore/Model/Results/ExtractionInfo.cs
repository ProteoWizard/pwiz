/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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

using pwiz.Skyline.Model.Results.ProtoBuf;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// What a .skyd file says about how chromatograms were extracted using the settings from a
    /// spectral library, either for a whole data file or for one precursor.
    /// </summary>
    public sealed class ExtractionInfo
    {
        private readonly LibraryMzs _ms1LibraryMzs;
        private readonly LibraryMzs _ms2LibraryMzs;

        private ExtractionInfo(LibraryExtractionSettings ms1, LibraryExtractionSettings ms2, LibraryMzs ms1LibraryMzs, LibraryMzs ms2LibraryMzs)
        {
            Ms1 = ms1;
            Ms2 = ms2;
            _ms1LibraryMzs = ms1LibraryMzs;
            _ms2LibraryMzs = ms2LibraryMzs;
        }

        /// <summary>
        /// Returns null when neither of the settings came from a library, since the width in the
        /// <see cref="ChromTransition"/> says everything about those.
        /// </summary>
        public static ExtractionInfo Create(ExtractionSettings ms1, ExtractionSettings ms2)
        {
            return Create(ms1 as LibraryExtractionSettings, ms2 as LibraryExtractionSettings, null, null);
        }

        /// <summary>
        /// What is different about a precursor from the settings of its file, or null if nothing is.
        /// </summary>
        public static ExtractionInfo CreateForPrecursor(ExtractionSettings ms1, ExtractionSettings ms2,
            ExtractionSettings fileMs1, ExtractionSettings fileMs2)
        {
            var ms1Library = ms1 as LibraryExtractionSettings;
            var ms2Library = ms2 as LibraryExtractionSettings;
            return Create(GetDifferent(ms1Library, fileMs1), GetDifferent(ms2Library, fileMs2), ms1Library?.LibraryMzs, ms2Library?.LibraryMzs);

            static LibraryExtractionSettings GetDifferent(LibraryExtractionSettings settings, ExtractionSettings fileSettings)
            {
                return true == settings?.HasSameParameters(fileSettings as LibraryExtractionSettings) ? null : settings;
            }
        }

        private static ExtractionInfo Create(LibraryExtractionSettings ms1, LibraryExtractionSettings ms2,
            LibraryMzs ms1LibraryMzs, LibraryMzs ms2LibraryMzs)
        {
            if (ms1 == null && ms2 == null && ms1LibraryMzs == null && ms2LibraryMzs == null)
                return null;
            return new ExtractionInfo(ms1, ms2, ms1LibraryMzs, ms2LibraryMzs);
        }

        public LibraryExtractionSettings Ms1 { get; }
        public LibraryExtractionSettings Ms2 { get; }

        /// <summary>
        /// The settings for chromatograms from one type of spectrum, or null if there are none here or in
        /// <paramref name="fileInfo"/>, which has what is the same for the whole file.
        /// </summary>
        public ExtractionSettings GetSettings(ChromSource source, ExtractionInfo fileInfo = null)
        {
            switch (source)
            {
                case ChromSource.ms1:
                case ChromSource.sim:
                    return GetSettings(Ms1 ?? fileInfo?.Ms1, _ms1LibraryMzs);
                case ChromSource.fragment:
                    return GetSettings(Ms2 ?? fileInfo?.Ms2, _ms2LibraryMzs);
                default:
                    return null;
            }
        }

        private static ExtractionSettings GetSettings(LibraryExtractionSettings settings, LibraryMzs libraryMzs)
        {
            return libraryMzs == null ? settings : settings?.ChangeLibraryMzs(libraryMzs);
        }

        public ExtractionInfoProto ToProto()
        {
            return new ExtractionInfoProto
            {
                Ms1 = Ms1?.ToProto(), Ms2 = Ms2?.ToProto(),
                Ms1LibraryMzs = _ms1LibraryMzs?.ToProto(), Ms2LibraryMzs = _ms2LibraryMzs?.ToProto()
            };
        }

        public static ExtractionInfo FromProto(ExtractionInfoProto proto)
        {
            return Create(LibraryExtractionSettings.FromProto(proto?.Ms1), LibraryExtractionSettings.FromProto(proto?.Ms2),
                LibraryMzs.FromProto(proto?.Ms1LibraryMzs), LibraryMzs.FromProto(proto?.Ms2LibraryMzs));
        }
    }
}
