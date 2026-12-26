/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2012 University of Washington - Seattle, WA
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
using System.Linq;
using System.Threading;
using pwiz.Common.SystemUtil;
using pwiz.CommonMsData;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model.RetentionTimes
{
    /// <summary>
    /// The linear regression that maps the times peptides were identified at in one run of a document's spectral
    /// libraries to their times in another, as Retention Time Alignment lists them.
    /// </summary>
    public struct LibraryRunAlignment : IEquatable<LibraryRunAlignment>
    {
        /// <summary>The runs of the document's loaded libraries.</summary>
        public static IEnumerable<RetentionTimeSource> ListRuns(SrmSettings settings)
        {
            return settings.PeptideSettings.Libraries.Libraries.Where(lib => true == lib?.IsLoaded)
                .SelectMany(lib => lib.ListRetentionTimeSources());
        }

        /// <summary>The alignment of each other run to <paramref name="target"/>.</summary>
        public static IList<LibraryRunAlignment> AlignRuns(SrmSettings settings, RetentionTimeSource target)
        {
            if (target == null)
                return Array.Empty<LibraryRunAlignment>();
            return ListRuns(settings).Where(run => run.Name != target.Name)
                .Select(run => new LibraryRunAlignment(settings, target, run)).ToList();
        }

        public LibraryRunAlignment(SrmSettings settings, RetentionTimeSource target, RetentionTimeSource timesToAlign) : this()
        {
            DocumentRetentionTimes = settings.DocumentRetentionTimes;
            Target = target;
            Source = timesToAlign;
            Assume.IsNotNull(target, @"target");
            TargetTimes = GetFirstRetentionTimes(settings, target);
            SourceTimes = GetFirstRetentionTimes(settings, timesToAlign);
            AlignedRetentionTimes = AlignedRetentionTimes.AlignLibraryRetentionTimes(GetFirstRetentionTimes(settings, target), GetFirstRetentionTimes(settings, timesToAlign), DocumentRetentionTimes.REFINEMENT_THRESHOLD, RegressionMethodRT.linear, CancellationToken.None);
            var regressionLine =
                (AlignedRetentionTimes.RegressionRefined ?? AlignedRetentionTimes.Regression)
                ?.Conversion as RegressionLine;
            if (regressionLine != null)
            {
                Alignment = new RetentionTimeAlignment(XmlNamedElement.NAME_INTERNAL, regressionLine);
            }
        }

        public DocumentRetentionTimes DocumentRetentionTimes { get; private set; }
        public RetentionTimeSource Target { get; private set; }
        public RetentionTimeSource Source { get; private set; }
        public RetentionTimeAlignment Alignment { get; private set; }
        public IDictionary<Target, double> TargetTimes { get; private set; }
        public IDictionary<Target, double> SourceTimes { get; private set; }
        public AlignedRetentionTimes AlignedRetentionTimes { get; set; }

        public String DataFile { get { return Source.Name; } }
        public string Library { get { return Source.Library; } }
        public RegressionLine RegressionLine
        {
            get
            { 
                if (AlignedRetentionTimes != null)
                {
                    var regression = AlignedRetentionTimes.RegressionRefined ?? AlignedRetentionTimes.Regression;
                    if (regression != null)
                    {
                        var regressionLine = regression.Conversion as RegressionLineElement;
                        if(regressionLine != null)
                            return new RegressionLine(regressionLine.Slope, regressionLine.Intercept);
                    }
                }
                if (Alignment != null)
                {
                    return Alignment.RegressionLine;
                }
                return null;
            }
        }
        public double? Slope
        {
            get
            {
                var regressionLine = RegressionLine;
                if (regressionLine != null)
                {
                    return regressionLine.Slope;
                }
                return null;
            }
        }
        public double? Intercept
        {
            get
            {
                var regressionLine = RegressionLine;
                if (regressionLine != null)
                {
                    return regressionLine.Intercept;
                }
                return null;
            }
        }
        public double? CorrelationCoefficient
        {
            get
            {
                if (AlignedRetentionTimes == null)
                {
                    return null;
                }
                return AlignedRetentionTimes.RegressionRefinedStatistics.R;
            }
        }
        public int? OutlierCount
        {
            get
            {
                if (AlignedRetentionTimes == null)
                {
                    return null;
                }
                return AlignedRetentionTimes.OutlierIndexes.Count;
            }
        }
        public double? UnrefinedSlope
        {
            get
            {
                if (AlignedRetentionTimes == null)
                {
                    return null;
                }
                var regressionLine = AlignedRetentionTimes.Regression.Conversion as RegressionLineElement;
                return regressionLine != null ? regressionLine.Slope : null;
            }
        }
        public double? UnrefinedIntercept
        {
            get
            {
                if (AlignedRetentionTimes == null)
                {
                    return null;
                }
                var regressionLine = AlignedRetentionTimes.Regression.Conversion as RegressionLineElement;
                return regressionLine != null ? regressionLine.Intercept : null;
            }
        }
        public double? UnrefinedCorrelationCoefficient
        {
            get
            {
                if (AlignedRetentionTimes == null)
                {
                    return null;
                }
                return AlignedRetentionTimes.RegressionStatistics.R;
            }
        }
        public int? PointCount
        {
            get
            {
                if (AlignedRetentionTimes == null)
                {
                    return null;
                }
                return AlignedRetentionTimes.RegressionStatistics.Peptides.Count;
            }
        }

        private static IDictionary<Target, double> GetFirstRetentionTimes(
            SrmSettings settings, RetentionTimeSource retentionTimeSource)
        {
            var libraryRetentionTimes = settings.PeptideSettings.Libraries.IsLoaded ? 
                settings.GetRetentionTimes(MsDataFileUri.Parse(retentionTimeSource.Name)) : null;
            if (null == libraryRetentionTimes)
            {
                return new Dictionary<Target, double>();
            }
            return libraryRetentionTimes.GetFirstRetentionTimes();
        }

        public bool Equals(LibraryRunAlignment other)
        {
            return Equals(DocumentRetentionTimes, other.DocumentRetentionTimes) && Equals(Target, other.Target) && Equals(Source, other.Source) && Equals(Alignment, other.Alignment) && Equals(TargetTimes, other.TargetTimes) && Equals(SourceTimes, other.SourceTimes) && Equals(AlignedRetentionTimes, other.AlignedRetentionTimes);
        }

        public override bool Equals(object obj)
        {
            return obj is LibraryRunAlignment other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                var hashCode = (DocumentRetentionTimes != null ? DocumentRetentionTimes.GetHashCode() : 0);
                hashCode = (hashCode * 397) ^ (Target != null ? Target.GetHashCode() : 0);
                hashCode = (hashCode * 397) ^ (Source != null ? Source.GetHashCode() : 0);
                hashCode = (hashCode * 397) ^ (Alignment != null ? Alignment.GetHashCode() : 0);
                hashCode = (hashCode * 397) ^ (TargetTimes != null ? TargetTimes.GetHashCode() : 0);
                hashCode = (hashCode * 397) ^ (SourceTimes != null ? SourceTimes.GetHashCode() : 0);
                hashCode = (hashCode * 397) ^ (AlignedRetentionTimes != null ? AlignedRetentionTimes.GetHashCode() : 0);
                return hashCode;
            }
        }
    }
}
