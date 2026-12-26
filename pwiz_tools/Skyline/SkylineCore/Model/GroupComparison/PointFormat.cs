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
using System;
using System.Collections.Generic;
using System.Drawing;

namespace pwiz.Skyline.Model.GroupComparison
{
    /// <summary>
    /// How the formatting rules of a volcano plot or relative abundance graph have its points drawn.
    /// </summary>
    public static class PointFormat
    {
        public static bool HasOutline(PointSymbol pointSymbol)
        {
            return pointSymbol == PointSymbol.Circle || pointSymbol == PointSymbol.Square ||
                   pointSymbol == PointSymbol.Triangle || pointSymbol == PointSymbol.TriangleDown ||
                   pointSymbol == PointSymbol.Diamond;
        }

        public static bool IsOutlineVariant(PointSymbol pointSymbol)
        {
            return pointSymbol == PointSymbol.OutlineCircle || pointSymbol == PointSymbol.OutlineSquare ||
                   pointSymbol == PointSymbol.OutlineTriangle || pointSymbol == PointSymbol.OutlineTriangleDown ||
                   pointSymbol == PointSymbol.OutlineDiamond;
        }

        /// <summary>
        /// Resolves per-trait formatting for a single data point by scanning the ordered rule list.
        /// Each trait (color, symbol, size) is set by the <em>last</em> matching rule that explicitly
        /// provides that trait, so a rule lower in the list overrides an earlier one (CSS-cascade model).
        /// <c>Labeled</c> is an order-independent OR: any matching rule with <c>Labeled=true</c> enables
        /// labeling, and a later rule's <c>Labeled=false</c> cannot turn it back off.
        /// Returns <c>null</c> when no rule contributes any trait — the caller should add the point
        /// to the default "other" collection rather than a matched curve.
        /// </summary>
        public static (Color? color, PointSymbol? symbol, PointSize? size, bool labeled, int lastRuleIndex)?
            ResolvePointFormat(IList<MatchRgbHexColor> colorRows, Func<MatchRgbHexColor, bool> matches)
        {
            Color? resolvedColor = null;
            PointSymbol? resolvedSymbol = null;
            PointSize? resolvedSize = null;
            var resolvedLabeled = false;
            var lastRuleIndex = -1;

            for (var i = 0; i < colorRows.Count; i++)
            {
                var rule = colorRows[i];
                if (!matches(rule))
                    continue;

                var contributed = false;
                if (rule.Color != Color.Empty)
                    { resolvedColor = rule.Color; contributed = true; }
                if (rule.PointSymbol.HasValue)
                    { resolvedSymbol = rule.PointSymbol; contributed = true; }
                if (rule.PointSize.HasValue)
                    { resolvedSize = rule.PointSize; contributed = true; }
                if (rule.Labeled)
                    { resolvedLabeled = true; contributed = true; }

                if (contributed)
                    lastRuleIndex = i;
            }

            if (lastRuleIndex < 0)
                return null;

            return (resolvedColor, resolvedSymbol, resolvedSize, resolvedLabeled, lastRuleIndex);
        }
    }
}
