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

using System.Collections.Generic;
using System.Linq;

namespace pwiz.Skyline.Model.Ui
{
    /// <summary>
    /// What one pane of a graph shows a user: its titles, its curves and the text drawn on its plot.
    /// </summary>
    public sealed class GraphPaneInfo
    {
        public string Title { get; set; }
        public string XAxisTitle { get; set; }
        public string YAxisTitle { get; set; }

        /// <summary>
        /// The curves, bars and point sets of the pane, in the order its legend lists them. One the legend does not
        /// name, such as the marks at the ends of a regression line, has an empty label.
        /// </summary>
        public IList<GraphCurveInfo> Curves { get; set; } = new List<GraphCurveInfo>();

        /// <summary>
        /// The text on the plot itself. The labels of the ions a spectrum's peaks match are all here, though only those
        /// the size of the graph leaves room for are drawn.
        /// </summary>
        public IList<string> Labels { get; set; } = new List<string>();

        /// <summary>The curves the legend names with <paramref name="label"/>.</summary>
        public IEnumerable<GraphCurveInfo> CurvesLabeled(string label)
        {
            return Curves.Where(curve => curve.Label == label);
        }
    }

    /// <summary>A curve, set of bars or set of points of a graph, and the points it is drawn through.</summary>
    public sealed class GraphCurveInfo
    {
        public string Label { get; set; } = string.Empty;
        public IList<double> X { get; set; } = new List<double>();
        public IList<double> Y { get; set; } = new List<double>();
    }
}
