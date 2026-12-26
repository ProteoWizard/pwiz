/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2025 University of Washington - Seattle, WA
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
using System.IO;
using pwiz.Common.PeakFinding;
using pwiz.CommonMsData;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model.RetentionTimes.PeakImputation
{
    public class ImputedPeak
    {
        public ImputedPeak(PeakBounds peakBounds, SourcedPeak exemplaryPeak)
        {
            PeakBounds = peakBounds;
            ExemplaryPeak = exemplaryPeak;
        }

        public PeakBounds PeakBounds
        {
            get;
        }

        public SourcedPeak ExemplaryPeak { get; }

        /// <summary>
        /// Whether graphs show where the boundaries of the best scoring peak would be: as the user chose, or, until then,
        /// when the document has peak imputation settings.
        /// </summary>
        public static bool IsShown(SrmDocument document)
        {
            return Settings.Default.ShowExemplaryPeakBounds ?? document.Settings.PeptideSettings.Imputation.HasImputation;
        }

        /// <summary>True if the best scoring peak is the one in this file of a replicate.</summary>
        public bool IsExemplaryReplicate(ChromatogramSet chromatogramSet, MsDataFileUri filePath)
        {
            var peakSource = ExemplaryPeak?.Source;
            if (peakSource == null)
                return false;

            if (string.IsNullOrEmpty(peakSource.LibraryName))
            {
                if (chromatogramSet.Name != peakSource.ReplicateName)
                    return false;
                if (chromatogramSet.FileCount <= 1)
                    return true;
            }

            return Path.GetFileName(peakSource.FilePath) == filePath.GetFileName();
        }
    }
}
