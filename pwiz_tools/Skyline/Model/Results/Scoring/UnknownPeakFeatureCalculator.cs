/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Mythos 5.2) <noreply .at. anthropic.com>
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
namespace pwiz.Skyline.Model.Results.Scoring
{
    /// <summary>
    /// Stands in for a score whose name was found in a chromatogram cache but which this
    /// installation of Skyline cannot calculate, such as a score from a plug-in that is not
    /// installed. It keeps the place of the score in the list of scores, so that files imported
    /// later have the same scores as the ones already in the cache, but it has no value to give.
    /// </summary>
    public sealed class UnknownPeakFeatureCalculator : DetailedPeakFeatureCalculator
    {
        private readonly string _name;

        public UnknownPeakFeatureCalculator(string name) : base(name)
        {
            _name = name;
        }

        public override string Name
        {
            get { return _name; }
        }

        public override string FullyQualifiedName
        {
            get { return _name; }
        }

        public override string Tooltip
        {
            get { return null; }
        }

        public override bool IsReversedScore
        {
            get { return false; }
        }

        protected override float Calculate(PeakScoringContext context, IPeptidePeakData<IDetailedPeakData> summaryPeakData)
        {
            return float.NaN;
        }
    }
}
