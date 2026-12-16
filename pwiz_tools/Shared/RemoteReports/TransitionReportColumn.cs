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
using System.Linq;

namespace pwiz.Skyline.RemoteReports
{
    /// <summary>Reads a value from a row in place, since the row is too big to copy for each column.</summary>
    public delegate T TransitionReportGetter<out T>(in TransitionReportRow row);

    /// <summary>
    /// A column of a transition report. Every column is a <see cref="TransitionReportColumn{T}"/> of
    /// string, int?, double?, bool? or DateTime?, which is how a program gets its values.
    /// </summary>
    public abstract class TransitionReportColumn
    {
        private const string RESULT = @"Results!*.Value.";
        private const string PRECURSOR_RESULT = RESULT + @"PrecursorResult.";
        private const string RESULT_FILE = PRECURSOR_RESULT + @"PeptideResult.ResultFile.";

        /// <summary>Every column there is, in the order of the report that PRISM uses.</summary>
        public static readonly IReadOnlyList<TransitionReportColumn> All = new TransitionReportColumn[]
        {
            new TransitionReportColumn<string>(@"Precursor.Peptide.Protein", @"Protein", (in row) => row.Protein),
            new TransitionReportColumn<string>(@"Precursor.Peptide.Protein.Accession", @"ProteinAccession", (in row) => row.ProteinAccession),
            new TransitionReportColumn<string>(@"Precursor.Peptide.Protein.Gene", @"ProteinGene", (in row) => row.ProteinGene),
            new TransitionReportColumn<string>(@"Precursor.Peptide", @"Peptide", (in row) => row.Peptide),
            new TransitionReportColumn<string>(@"Precursor.Peptide.ModifiedSequence.UnimodIds", @"PeptideModifiedSequenceUnimodIds",
                (in row) => row.PeptideModifiedSequenceUnimodIds),
            new TransitionReportColumn<int?>(@"Precursor.Charge", @"PrecursorCharge", (in row) => row.PrecursorCharge),
            new TransitionReportColumn<double?>(@"Precursor.Mz", @"PrecursorMz", (in row) => row.PrecursorMz),
            new TransitionReportColumn<double?>(PRECURSOR_RESULT + @"IsotopeDotProduct", @"IsotopeDotProduct", (in row) => row.IsotopeDotProduct),
            new TransitionReportColumn<double?>(PRECURSOR_RESULT + @"DetectionQValue", @"DetectionQValue", (in row) => row.DetectionQValue),
            new TransitionReportColumn<string>(@"FragmentIon", @"FragmentIon", (in row) => row.FragmentIon),
            new TransitionReportColumn<int?>(@"ProductCharge", @"ProductCharge", (in row) => row.ProductCharge),
            new TransitionReportColumn<double?>(@"ProductMz", @"ProductMz", (in row) => row.ProductMz),
            new TransitionReportColumn<double?>(RESULT + @"Area", @"Area", (in row) => row.Area),
            new TransitionReportColumn<double?>(RESULT + @"Background", @"Background", (in row) => row.Background),
            new TransitionReportColumn<double?>(RESULT + @"RetentionTime", @"RetentionTime", (in row) => row.RetentionTime),
            new TransitionReportColumn<double?>(RESULT + @"StartTime", @"StartTime", (in row) => row.StartTime),
            new TransitionReportColumn<double?>(RESULT + @"EndTime", @"EndTime", (in row) => row.EndTime),
            new TransitionReportColumn<double?>(RESULT + @"Fwhm", @"Fwhm", (in row) => row.Fwhm),
            new TransitionReportColumn<double?>(RESULT + @"ShapeCorrelation", @"ShapeCorrelation", (in row) => row.ShapeCorrelation),
            new TransitionReportColumn<bool?>(RESULT + @"Truncated", @"Truncated", (in row) => row.Truncated),
            new TransitionReportColumn<string>(RESULT_FILE + @"Replicate.Name", @"ReplicateName", (in row) => row.ReplicateName),
            new TransitionReportColumn<string>(RESULT_FILE + @"FileName", @"FileName", (in row) => row.FileName),
            new TransitionReportColumn<double?>(RESULT_FILE + @"TicArea", @"TicArea", (in row) => row.TicArea),
            new TransitionReportColumn<DateTime?>(RESULT_FILE + @"AcquiredTime", @"AcquiredTime", (in row) => row.AcquiredTime),
        };

        /// <summary>The column with a property path, or null if it is not one of <see cref="All"/>.</summary>
        public static TransitionReportColumn FindByPropertyPath(string propertyPath)
        {
            return All.FirstOrDefault(column => column.PropertyPath == propertyPath);
        }

        protected TransitionReportColumn(string propertyPath, string name)
        {
            PropertyPath = propertyPath;
            Name = name;
        }

        /// <summary>What a Skyline report definition (.skyr) calls the column.</summary>
        public string PropertyPath { get; }

        /// <summary>The column's header in a report that Skyline exports with invariant names.</summary>
        public string Name { get; }

        public override string ToString()
        {
            return Name;
        }
    }

    public sealed class TransitionReportColumn<T> : TransitionReportColumn
    {
        private readonly TransitionReportGetter<T> _getter;

        internal TransitionReportColumn(string propertyPath, string name, TransitionReportGetter<T> getter) : base(propertyPath, name)
        {
            _getter = getter;
        }

        public T GetValue(in TransitionReportRow row)
        {
            return _getter(in row);
        }
    }
}
