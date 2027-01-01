/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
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
using System.Threading;
using pwiz.Osprey.Core;

namespace pwiz.Osprey.IO
{
    /// <summary>
    /// Compares the fragment ion types a library STATES (DIA-NN TSV columns) with the types
    /// Osprey's own typing gives (<see cref="FragmentTyping.Compute"/>), peak by peak, so a
    /// library whose statements and Osprey's typing part ways is reported. The library's types
    /// are the ones the search uses either way.
    ///
    /// <list type="bullet">
    /// <item><b>Agree</b>: the library names an ion typing can produce - a primary b or y ion
    /// (<see cref="FragmentTyping.IsPrimary"/>), or an H3PO4 loss the phosphopeptide has
    /// (<see cref="FragmentCandidates.IsNeutralLoss"/>) - for the peak that Osprey's own typing
    /// chooses too.</item>
    /// <item><b>Library's choice</b>: the library names such an ion within the search tolerance
    /// of the peak that Osprey would not have chosen on its own - one of an isobaric pair, say.
    /// The library may know what Osprey cannot (an isotope label separating the pair).</item>
    /// <item><b>Differ</b>: the library names such an ion not within the search tolerance of
    /// the peak - an ion Osprey does not agree could have produced it.</item>
    /// <item><b>Outside the model</b>: the library types the peak as something typing does not
    /// produce - any other neutral loss, an a/c/x/z ion, a fragment charge above 2. Reported, not a
    /// disagreement.</item>
    /// </list>
    /// Peaks the library states nothing about are not counted. Counted from parallel loads, so
    /// the counts are updated atomically.
    /// </summary>
    public sealed class FragmentTypeCheck
    {
        /// <summary>The differing peaks kept as examples for <c>--verbose</c>, and as many library-choice peaks after them.</summary>
        public const int MAX_EXAMPLES = 10;

        // Differing peaks first, the library's choices after: a library of many isobaric pairs
        // must not crowd out the peaks that actually disagree.
        private readonly List<string> _examples = new List<string>();
        private readonly List<string> _libraryChoiceExamples = new List<string>();
        private long _agree;
        private long _libraryChoice;
        private long _differ;
        private long _outside;

        public long Agree => Interlocked.Read(ref _agree);
        public long LibraryChoice => Interlocked.Read(ref _libraryChoice);
        public long Differ => Interlocked.Read(ref _differ);
        public long Outside => Interlocked.Read(ref _outside);

        /// <summary>Peaks the library types as an ion typing can produce - the denominator.</summary>
        public long StatedInModel => Agree + LibraryChoice + Differ;

        /// <summary>Whether the library stated a type for any peak.</summary>
        public bool AnyStated => StatedInModel + Outside > 0;

        /// <summary>
        /// Count one peak: <paramref name="stated"/> is the type the library gives it;
        /// <paramref name="ospreyChoice"/> the ion Osprey's own typing gives the peak, or null;
        /// <paramref name="candidates"/> the peptide's ions, which say whether the stated ion is
        /// possible for the peak within <paramref name="tolerance"/>.
        /// </summary>
        public void AddPeak(FragmentAnnotation stated, FragmentAnnotation? ospreyChoice,
            FragmentCandidates candidates, FragmentToleranceConfig tolerance,
            string sequence, int precursorCharge, double peakMz)
        {
            if (!FragmentTyping.IsPrimary(stated) && !candidates.IsNeutralLoss(stated))
            {
                Interlocked.Increment(ref _outside);
                return;
            }
            if (ospreyChoice.HasValue && IsSameIon(stated, ospreyChoice.Value))
            {
                Interlocked.Increment(ref _agree);
                return;
            }
            // The library's choices are kept as examples too: these are the peaks a library
            // without stated types (a .blib) types otherwise, so they say what a .blib search
            // changes; in their own list, so they never crowd out the peaks that disagree.
            bool libraryChoice = candidates.IsPossible(stated, peakMz, tolerance);
            if (libraryChoice)
                Interlocked.Increment(ref _libraryChoice);
            else
                Interlocked.Increment(ref _differ);
            lock (_examples)
            {
                var examples = libraryChoice ? _libraryChoiceExamples : _examples;
                if (examples.Count < MAX_EXAMPLES)
                {
                    examples.Add(string.Format(OspreyIOResources.FragmentTypeCheck_AddPeak__0___charge__1___peak_m_z__2_F4___the_library_says__3___Osprey_computes__4_,
                        sequence, precursorCharge, peakMz, FormatIon(stated),
                        ospreyChoice.HasValue ? FormatIon(ospreyChoice.Value) : OspreyIOResources.FragmentTypeCheck_AddPeak_no_ion));
                }
            }
        }

        /// <summary>The first <see cref="MAX_EXAMPLES"/> differing peaks, then the first as many library-choice peaks, for <c>--verbose</c>.</summary>
        public IReadOnlyList<string> Examples
        {
            get
            {
                lock (_examples)
                {
                    return _examples.Concat(_libraryChoiceExamples).ToArray();
                }
            }
        }

        /// <summary>The one line reporting the comparison for the library <paramref name="libraryName"/>.</summary>
        public string Summary(string libraryName)
        {
            return string.Format(OspreyIOResources.FragmentTypeCheck_Summary_Fragment_types_in__0___Osprey_s_computed_types_agree_with__1_N0__of__2_N0__peaks,
                libraryName, Agree, StatedInModel, Differ, Outside, LibraryChoice);
        }

        /// <summary>
        /// Log the comparison: a warning when any peak differs, else a line of information; the
        /// examples too when <paramref name="verbose"/>. Nothing when the library stated no type.
        /// </summary>
        public void Report(string libraryName, bool verbose, Action<string> logInfo, Action<string> logWarning)
        {
            if (!AnyStated)
                return;
            if (Differ > 0)
                logWarning(Summary(libraryName));
            else
                logInfo(Summary(libraryName));
            if (!verbose)
                return;
            foreach (string example in Examples)
                logInfo(example);
        }

        /// <summary>An ion in the notation libraries use: <c>y6</c>, <c>b3^2</c>, <c>y7-H2O</c>.</summary>
        public static string FormatIon(FragmentAnnotation annotation)
        {
            string name = annotation.IonType.Label() +
                          annotation.Ordinal.ToString(CultureInfo.InvariantCulture);
            if (annotation.Charge > 1)
                name += @"^" + annotation.Charge.ToString(CultureInfo.InvariantCulture);
            switch (annotation.NeutralLoss)
            {
                case NeutralLossCode.None:
                    return name;
                case NeutralLossCode.Custom:
                    return name + @"-" + annotation.CustomLossMass.ToString(@"0.0###", CultureInfo.InvariantCulture);
                default:
                    return name + @"-" + annotation.NeutralLoss;
            }
        }

        private static bool IsSameIon(FragmentAnnotation a, FragmentAnnotation b)
        {
            return a.IonType == b.IonType && a.Ordinal == b.Ordinal && a.Charge == b.Charge && a.NeutralLoss == b.NeutralLoss;
        }
    }
}
