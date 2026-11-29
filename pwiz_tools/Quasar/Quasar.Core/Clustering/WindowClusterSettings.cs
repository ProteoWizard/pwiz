/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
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
using pwiz.Quasar.Core.Elution;

namespace pwiz.Quasar.Core.Clustering
{
    /// <summary>How template grouping forms groups from the joinable pairs, closest first (<see cref="TemplateGrouper"/>).</summary>
    public enum TemplateLinkage
    {
        /// <summary>Two groups merge only when every pair across them is joinable, so templates do not chain.</summary>
        complete,

        /// <summary>
        /// Any joinable pair across two groups merges them, as long as the merged group's template modes stay
        /// within a peak width.
        /// </summary>
        single
    }

    /// <summary>
    /// The run-level inputs and the settings of the window clustering (spec Stages 2 and 3).
    /// The run-level ones (prior, noise, scale, apex tolerance) come from Stage 2a and 2b.
    /// </summary>
    public sealed class WindowClusterSettings
    {
        public const int DEFAULT_MIN_MEMBERS = 6;

        /// <summary>Unit-resolution bins mix more ions, so a cluster needs more members (spec, Unit resolution data).</summary>
        public const int DEFAULT_MIN_MEMBERS_UNIT_RESOLUTION = 8;

        /// <summary>
        /// Stellar HeLa windows are sampled about 1.6 scans per peak width, so a template is
        /// significant on 3 or 4 scans; requiring 4 left Stellar window 60 with no anchor components.
        /// </summary>
        public const int DEFAULT_MIN_SUPPORT_POINTS_UNIT_RESOLUTION = 3;

        /// <summary>Kronik's 2 of 3: on 3 or 4 scans of support, a member may have missed one.</summary>
        public const int DEFAULT_MIN_MEMBER_POINTS_UNIT_RESOLUTION = 2;
        public const int DEFAULT_MIN_ANCHORS = 1;

        /// <summary>
        /// Residual passes after the first grouping. On Astral HeLa window 81 the first kept 16 new
        /// templates and the second none, at about 5 s each.
        /// </summary>
        public const int DEFAULT_MAX_RESIDUAL_PASSES = 1;

        /// <summary>Scans added on each side of a template's 5% support for its fits, for the baseline.</summary>
        public const int DEFAULT_SEGMENT_PADDING = 2;

        /// <summary>Most times a group's template is refitted and its members rechecked.</summary>
        public const int DEFAULT_MAX_GROUPING_ROUNDS = 5;

        /// <summary>
        /// A trace is fitted to a template only when it has at least this many non-zero points where
        /// the template is significant: one or two points cannot show an elution profile, and the
        /// traces themselves need three scans (Stage 1).
        /// </summary>
        public const int DEFAULT_MIN_MEMBER_POINTS = 3;

        /// <summary>The default <see cref="GroupNullQuantile"/>: 5% of pairs a peak width apart may join.</summary>
        public const double DEFAULT_GROUP_NULL_QUANTILE = 0.05;

        /// <summary>The default <see cref="GroupThresholdFactor"/>: no pair joins above the membership threshold.</summary>
        public const double DEFAULT_GROUP_THRESHOLD_FACTOR = 1.0;

        public WindowClusterSettings(EmgShapePrior prior, NoiseModel noise, double cycleTime)
        {
            Prior = prior ?? throw new ArgumentNullException(nameof(prior));
            Noise = noise ?? throw new ArgumentNullException(nameof(noise));
            if (!(cycleTime > 0.0))
                throw new ArgumentOutOfRangeException(nameof(cycleTime));
            CycleTime = cycleTime;

            // 0.5 x the run's median FWHM, and the CWT at the run's sigma, as the spec sets them.
            var typical = new EmgShape(0.0, prior.Sigma, prior.Tau);
            var (left, right) = typical.HeightCrossings(0.5);
            ApexTolerance = 0.5 * (right - left);
            CwtScaleScans = prior.Sigma / cycleTime;
        }

        /// <summary>The run's typical peak shape, for provisional templates and the template fits.</summary>
        public EmgShapePrior Prior { get; }

        /// <summary>
        /// The run's counting model, shared by every window; each window's <see cref="WindowClusterer"/>
        /// adds its own scans' exposures (<see cref="NoiseModel.WithExposure"/>).
        /// </summary>
        public NoiseModel Noise { get; }

        /// <summary>The time between consecutive scans of one window, in the axis's time unit.</summary>
        public double CycleTime { get; }

        /// <summary>The largest apex difference at which an anchor component can join a template.</summary>
        public double ApexTolerance { get; set; }

        /// <summary>The Mexican hat scale, in scans, for finding anchor peaks (spec Stage 2c).</summary>
        public double CwtScaleScans { get; set; }

        public double MembershipThreshold { get; set; } = TemplateFit.DEFAULT_MEMBERSHIP_THRESHOLD;
        public int MinMembers { get; set; } = DEFAULT_MIN_MEMBERS;
        public int MinAnchors { get; set; } = DEFAULT_MIN_ANCHORS;
        public int MaxResidualPasses { get; set; } = DEFAULT_MAX_RESIDUAL_PASSES;
        public int SegmentPadding { get; set; } = DEFAULT_SEGMENT_PADDING;
        public int MaxGroupingRounds { get; set; } = DEFAULT_MAX_GROUPING_ROUNDS;
        public int MinMemberPoints { get; set; } = DEFAULT_MIN_MEMBER_POINTS;

        /// <summary>
        /// The least number of scans where a member's template is significant. Stellar windows are
        /// sampled about 1.6 scans per peak width, so a template there spans only 3 or 4 scans.
        /// </summary>
        public int MinSupportPoints { get; set; } = TemplateFit.MIN_SUPPORT_POINTS;

        /// <summary>
        /// Whether a group's template is refitted to its members' traces (a pooled EMG fit, most of
        /// the grouping's time) or keeps the run's typical shape, placed at the members'
        /// amplitude-weighted apex between scans. Off by default: on full Astral HeLa run 55 the fixed
        /// shape took Quasar from 803 s to 446 s and identified 2.4% more peptides at 1% FDR (38,205
        /// against 37,327), with entrapment FDP similar in the peptides it added and lost.
        /// </summary>
        public bool RefitTemplates { get; set; }

        /// <summary>
        /// Whether the first pass's templates are grouped by their whole elution before the window fit
        /// (<see cref="TemplateGrouper"/>), so the fit's columns are groups, most of them several anchors of one
        /// peptide, instead of a template per isotope envelope. Off by default.
        /// </summary>
        public bool GroupTemplates { get; set; }

        /// <summary>
        /// The share of template pairs moved a peak width apart that grouping may still find joinable: a
        /// pair's threshold is this quantile of those statistics in its window (<see cref="TemplateGrouper"/>).
        /// At 1 every shifted pair may join, so the null sets no threshold and only
        /// <see cref="GroupThresholdFactor"/> does.
        /// </summary>
        public double GroupNullQuantile { get; set; } = DEFAULT_GROUP_NULL_QUANTILE;

        /// <summary>
        /// The most a pair's statistic may be for grouping to join it, as a multiple of
        /// <see cref="MembershipThreshold"/>; the null quantile (<see cref="GroupNullQuantile"/>) may set a lower
        /// threshold. Above 1, grouping joins pairs that one shared profile explains worse than the membership
        /// test would accept.
        /// </summary>
        public double GroupThresholdFactor { get; set; } = DEFAULT_GROUP_THRESHOLD_FACTOR;

        /// <summary>How the joinable pairs form groups (<see cref="TemplateLinkage"/>).</summary>
        public TemplateLinkage GroupLinkage { get; set; } = TemplateLinkage.complete;

        /// <summary>
        /// The least Pearson correlation, over a template's segment, between a trace and the
        /// template for the trace to be fitted to it at all. Most candidates are never selected,
        /// and this rejects them before their fits; negative infinity fits every candidate. On Astral
        /// HeLa window 81, 0 cut the final fit by about a quarter for 2 of 359 peptides.
        /// </summary>
        public double PrescreenCorrelation { get; set; } = double.NegativeInfinity;
    }
}
