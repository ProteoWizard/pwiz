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
        private ExtractionInfo(LibraryExtractionSettings ms1, LibraryExtractionSettings ms2)
        {
            Ms1 = ms1;
            Ms2 = ms2;
        }

        /// <summary>
        /// Returns null when neither of the settings came from a library, since the width in the
        /// <see cref="ChromTransition"/> says everything about those.
        /// </summary>
        public static ExtractionInfo Create(ExtractionSettings ms1, ExtractionSettings ms2)
        {
            var ms1Library = ms1 as LibraryExtractionSettings;
            var ms2Library = ms2 as LibraryExtractionSettings;
            return ms1Library == null && ms2Library == null ? null : new ExtractionInfo(ms1Library, ms2Library);
        }

        public LibraryExtractionSettings Ms1 { get; }
        public LibraryExtractionSettings Ms2 { get; }

        /// <summary>The settings for chromatograms from one type of spectrum, or null if there are none here.</summary>
        public ExtractionSettings GetSettings(ChromSource source)
        {
            switch (source)
            {
                case ChromSource.ms1:
                case ChromSource.sim:
                    return Ms1;
                case ChromSource.fragment:
                    return Ms2;
                default:
                    return null;
            }
        }

        public ExtractionInfoProto ToProto()
        {
            return new ExtractionInfoProto { Ms1 = Ms1?.ToProto(), Ms2 = Ms2?.ToProto() };
        }

        public static ExtractionInfo FromProto(ExtractionInfoProto proto)
        {
            return Create(LibraryExtractionSettings.FromProto(proto?.Ms1), LibraryExtractionSettings.FromProto(proto?.Ms2));
        }
    }
}
