/*
 * Original author: Brendan MacLean <brendanx .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2009 University of Washington - Seattle, WA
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
using System.Linq;
using System.Text;
using System.Windows.Forms;
using pwiz.Common.SystemUtil;
using pwiz.MSGraph;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.Skyline.SettingsUI;
using pwiz.Skyline.Model.Util.Extensions;
using ZedGraph;

namespace pwiz.Skyline.Controls.Graphs
{
    public class SpectrumGraphItem : AbstractSpectrumGraphItem
    {
        public PeptideDocNode PeptideDocNode { get; private set; }
        public TransitionGroupDocNode TransitionGroupNode { get; private set; }
        private TransitionDocNode TransitionNode { get; set; }
        public string LibraryName { get; private set; }
        public SrmSettings SrmSettings { get; set; }

        /// <summary>The specific ion series currently highlighted by mouse-over; null = no ruler shown.</summary>
        public IonSeriesKey? HoveredSeriesKey { get; set; }

        /// <summary>Individual ion series pinned by the user, in order of pinning.</summary>
        public IReadOnlyList<IonSeriesKey> PinnedSeriesKeys { get; set; } = Array.Empty<IonSeriesKey>();

        /// <summary>
        /// In a mirror-spectrum display, the SpectrumGraphItem rendering the inverted
        /// (negative-intensity) panel below the x-axis. The single ruler is always drawn
        /// from the top item; setting MirrorItem on the top item lets its drop lines also
        /// consider matched peaks on the mirror side when picking where to stop.
        /// </summary>
        public SpectrumGraphItem MirrorItem { get; set; }

        /// <summary>
        /// Whether amino-acid sequence rulers apply to this spectrum. False for small
        /// molecules (no defined sequence), crosslinked peptides, or when settings are
        /// unavailable — in those cases no ruler is drawn, hovered, or offered for pinning.
        /// </summary>
        public bool RulersApplicable =>
            IonSeriesRuler.IsApplicable(PeptideDocNode) && SrmSettings != null;

        /// <summary>
        /// Whether the spectrum sequence-ruler feature is turned on. Persisted as a global
        /// user preference so the Enable/Disable context-menu toggle applies across all
        /// spectrum hosts and sessions. When false, no ruler is rendered, hovered, or offered
        /// for pinning (only the Enable Rulers menu item remains). Independent of
        /// <see cref="RulersApplicable"/>, which gates on whether the spectrum type supports
        /// rulers at all.
        /// </summary>
        public static bool RulersEnabled
        {
            get { return Settings.Default.SpectrumSequenceRulersEnabled; }
            set { Settings.Default.SpectrumSequenceRulersEnabled = value; }
        }

        /// <summary>
        /// Label for the master ruler on/off context-menu item, reflecting the current state:
        /// "Disable Rulers" when enabled, "Enable Rulers" when disabled.
        /// </summary>
        public static string RulerToggleMenuText =>
            RulersEnabled
                ? GraphsResources.SequenceRulerMenu_DisableRulers
                : GraphsResources.SequenceRulerMenu_EnableRulers;

        /// <summary>
        /// Adds the sequence-ruler context-menu items (master toggle, per-series pin/unpin,
        /// unpin-all) to <paramref name="menuStrip"/>. Shared by every graph host that shows
        /// rulers (spectrum, full-scan, library viewer) so the menu stays consistent. The host
        /// supplies its own hovered/pinned state, graph control, and pin/unpin actions via the
        /// delegates. The caller is responsible for the "rulers applicable" guard before calling.
        /// </summary>
        public static void AddRulerMenuItems(
            ContextMenuStrip menuStrip,
            IonSeriesKey? hoveredKey,
            ICollection<IonSeriesKey> pinnedKeys,
            Control graphControl,
            Action<bool> setContextMenuOpen,
            Action clearHoveredPeak,
            Action toggleRulers,
            Action<IonSeriesKey> pinRuler,
            Action<IonSeriesKey> unpinRuler,
            Action unpinAllRulers)
        {
            bool hasPinned = pinnedKeys.Count > 0;

            // Suppress MouseLeave while the menu is open so the ruler stays visible. Use a
            // one-shot handler: ZedGraphControl reuses the same ContextMenuStrip across
            // right-clicks, so unsubscribe on close to avoid accumulating handlers.
            setContextMenuOpen(true);
            ToolStripDropDownClosedEventHandler onMenuClosed = null;
            onMenuClosed = (s, e) =>
            {
                menuStrip.Closed -= onMenuClosed;
                setContextMenuOpen(false);
                if (!graphControl.ClientRectangle.Contains(
                        graphControl.PointToClient(Cursor.Position)))
                    clearHoveredPeak();
            };
            menuStrip.Closed += onMenuClosed;

            // Insert just below the first separator so ruler items sit close to the
            // ion-type/charge items that BuildSpectrumMenu placed above it.
            int insertAt = FindIndexAfterFirstSeparator(menuStrip);

            // Master on/off toggle — always offered for applicable spectra so the feature
            // can be turned back on after it has been disabled.
            var toggleItem = new ToolStripMenuItem(RulerToggleMenuText);
            toggleItem.Click += (s, e) => toggleRulers();
            menuStrip.Items.Insert(insertAt++, toggleItem);

            // Per-series Pin / Unpin items only while the feature is enabled.
            if (RulersEnabled)
            {
                if (hoveredKey.HasValue)
                {
                    var key = hoveredKey.Value;
                    if (pinnedKeys.Contains(key))
                    {
                        var item = new ToolStripMenuItem(GraphsResources.SequenceRulerMenu_UnpinRuler);
                        item.Click += (s, e) => unpinRuler(key);
                        menuStrip.Items.Insert(insertAt++, item);
                    }
                    else
                    {
                        var item = new ToolStripMenuItem(GraphsResources.SequenceRulerMenu_PinRuler);
                        item.Click += (s, e) => pinRuler(key);
                        menuStrip.Items.Insert(insertAt++, item);
                    }
                }

                if (hasPinned)
                {
                    var item = new ToolStripMenuItem(GraphsResources.SequenceRulerMenu_UnpinAllRulers);
                    item.Click += (s, e) => unpinAllRulers();
                    menuStrip.Items.Insert(insertAt++, item);
                }
            }

            // Trailing separator to visually group ruler items, unless the next item is
            // already a separator (avoid two adjacent separators).
            if (insertAt >= menuStrip.Items.Count || !(menuStrip.Items[insertAt] is ToolStripSeparator))
                menuStrip.Items.Insert(insertAt, new ToolStripSeparator());
        }

        // Returns the index right after the first ToolStripSeparator in the menu, or
        // the menu length (append at end) when no separator is found.
        private static int FindIndexAfterFirstSeparator(ContextMenuStrip menuStrip)
        {
            for (int i = 0; i < menuStrip.Items.Count; i++)
            {
                if (menuStrip.Items[i] is ToolStripSeparator)
                    return i + 1;
            }
            return menuStrip.Items.Count;
        }

        public SpectrumGraphItem(PeptideDocNode peptideDocNode,
            TransitionGroupDocNode transitionGroupNode, TransitionDocNode transition,
            LibraryRankedSpectrumInfo spectrumInfo, string libName) : base(spectrumInfo)
        {
            PeptideDocNode = peptideDocNode;
            TransitionGroupNode = transitionGroupNode;
            TransitionNode = transition;
            LibraryName = libName;
        }

        protected override bool IsMatch(double predictedMz)
        {
            return ((TransitionNode != null) && (predictedMz == TransitionNode.Mz));
        }

        protected override bool IsProteomic()
        {
            return PeptideDocNode.IsProteomic;
        }

        public static string GetLibraryPrefix(string libraryName)
        {
            return !string.IsNullOrEmpty(libraryName) ? libraryName + @" - " : string.Empty;
        }

        public static string RemoveLibraryPrefix(string title, string libraryName)
        {
            string libraryNamePrefix = GetLibraryPrefix(libraryName);
            if (!string.IsNullOrEmpty(libraryNamePrefix) && title.StartsWith(libraryNamePrefix))
                return title.Substring(libraryNamePrefix.Length);
            return title;
        }

        /// <summary>
        /// Returns a title naming the label type and charge of the library spectrum shown, and saying which
        /// precursor it is shown for when that differs, since a precursor may use the spectrum of another form.
        /// </summary>
        public static string GetTitle(string libraryName, PeptideDocNode peptideDocNode, TransitionGroupDocNode transitionGroupDocNode,
            IsotopeLabelType labelType, Adduct spectrumAdduct)
        {
            var transitionGroup = transitionGroupDocNode.TransitionGroup;
            bool isOtherLabelType = !Equals(labelType, transitionGroup.LabelType);
            bool isOtherCharge = spectrumAdduct != null && spectrumAdduct.AdductCharge != transitionGroup.PrecursorCharge;
            if (transitionGroup.Peptide.IsCustomMolecule || (!isOtherLabelType && !isOtherCharge))
                return GetTitle(libraryName, peptideDocNode, transitionGroupDocNode, labelType);

            string forText;
            if (!isOtherCharge)
                forText = string.Format(GraphsResources.SpectrumGraphItem_GetTitle__0__spectrum_for__1_, labelType, transitionGroup.LabelType);
            else if (isOtherLabelType)
            {
                forText = string.Format(GraphsResources.SpectrumGraphItem_GetTitle__0__spectrum_for__1___charge__2_,
                    labelType, transitionGroup.LabelType, transitionGroup.PrecursorCharge);
            }
            else if (labelType.IsLight)
                forText = string.Format(GraphsResources.SpectrumGraphItem_GetTitle_spectrum_for_charge__0_, transitionGroup.PrecursorCharge);
            else
                forText = string.Format(GraphsResources.SpectrumGraphItem_GetTitle__0__spectrum_for_charge__1_, labelType, transitionGroup.PrecursorCharge);
            return string.Format(GraphsResources.SpectrumGraphItem_Title__0__1__Charge__2__3__, GetLibraryPrefix(libraryName),
                GetSequence(peptideDocNode, transitionGroupDocNode), spectrumAdduct?.AdductCharge ?? transitionGroup.PrecursorCharge, forText);
        }

        public static string GetTitle(string libraryName, PeptideDocNode peptideDocNode, TransitionGroupDocNode transitionGroupDocNode, IsotopeLabelType labelType)
        {
            string libraryNamePrefix = GetLibraryPrefix(libraryName);

            TransitionGroup transitionGroup = transitionGroupDocNode.TransitionGroup;
            string sequence = GetSequence(peptideDocNode, transitionGroupDocNode);

            var charge = transitionGroup.PrecursorAdduct.ToString(); // Something like "2" or "-3" for protonation, or "[M+Na]" for small molecules
            if (transitionGroup.Peptide.IsCustomMolecule)
            {
                return labelType.IsLight
                    ? string.Format(@"{0}{1}{2}", libraryNamePrefix, transitionGroup.Peptide.CustomMolecule.DisplayName, charge)
                    : string.Format(@"{0}{1}{2} ({3})", libraryNamePrefix, sequence, charge, labelType);
            }
            return labelType.IsLight
                ? string.Format(GraphsResources.SpectrumGraphItem_Title__0__1__Charge__2__, libraryNamePrefix, sequence, charge)
                : string.Format(GraphsResources.SpectrumGraphItem_Title__0__1__Charge__2__3__, libraryNamePrefix, sequence, charge, labelType);
        }

        /// <summary>
        /// The label type of the library spectrum shown, which may differ from that of
        /// <see cref="LibraryRankedSpectrumInfo.LabelType"/>, the label type of the predicted ions.
        /// </summary>
        public IsotopeLabelType SpectrumLabelType { get; set; }

        /// <summary>
        /// The adduct of the library precursor the spectrum identified.
        /// </summary>
        public Adduct SpectrumAdduct { get; set; }

        public override string Title
        {
            get
            {
                var title = GetTitle(LibraryName, PeptideDocNode, TransitionGroupNode,
                    SpectrumLabelType ?? SpectrumInfo.LabelType, SpectrumAdduct);
                if (PeaksCount == 0)
                {
                    title += SettingsUIResources.SpectrumGraphItem_library_entry_provides_only_precursor_values;
                }
                return title;
            }
        }

        private static string GetSequence(PeptideDocNode peptideDocNode, TransitionGroupDocNode transitionGroupDocNode)
        {
            var transitionGroup = transitionGroupDocNode.TransitionGroup;
            if (transitionGroup.Peptide.IsCustomMolecule)
                return transitionGroupDocNode.CustomMolecule.DisplayName;
            if (peptideDocNode.CrosslinkStructure.HasCrosslinks)
                return peptideDocNode.GetCrosslinkedSequence();
            return transitionGroup.Peptide.Target.Sequence;
        }

        public override void AddPreCurveAnnotations(MSGraphPane graphPane, Graphics g, MSPointList pointList, GraphObjList annotations)
        {
            if (!RulersApplicable || !RulersEnabled)
                return;

            IEnumerable<IonSeriesKey> keys = PinnedSeriesKeys;
            if (HoveredSeriesKey.HasValue)
                keys = keys.Append(HoveredSeriesKey.Value);
            foreach (var ruler in IonSeriesRuler.CreateRulers(SrmSettings, PeptideDocNode, TransitionGroupNode, keys,
                         SpectrumInfo, MirrorItem?.SpectrumInfo))
            {
                float yLine = IonSeriesRuler.FIRST_SLOT_TOP + ruler.Slot * IonSeriesRuler.SLOT_HEIGHT;
                annotations.Add(new AminoAcidLadderObj(ruler.IntervalLabels, ruler.ReferenceBoundaries, ruler.Series,
                    yLine, yLine, FontSize * 0.7f, ruler.Charge, ruler.LossText));
            }
        }
    }
    
    public abstract class AbstractSpectrumGraphItem : AbstractMSGraphItem
    {
        protected const string FONT_FACE = "Arial";
        public static readonly Color COLOR_SELECTED = Color.Red;

        private readonly Dictionary<double, LibraryRankedSpectrumInfo.RankedMI> _ionMatches;
        public LibraryRankedSpectrumInfo SpectrumInfo { get; protected set; }
        public int PeaksCount { get { return SpectrumInfo.Peaks.Count; } }
        public int PeaksMatchedCount { get { return SpectrumInfo.PeaksMatched.Count(); } }
        public int PeaksRankedCount { get { return SpectrumInfo.PeaksRanked.Count(); } }
        public ICollection<IonType> ShowTypes { get; set; }
        public ICollection<int> ShowCharges { get; set; } // List of absolute charge values to display CONSIDER(bspratt): may want finer per-adduct control for small mol use
        public bool ShowRanks { get; set; }
        public bool ShowMz { get; set; }
        public bool ShowObservedMz { get; set; }
        public bool ShowMassError { get; set; }
        public bool ShowDuplicates { get; set; }
        public float FontSize { get; set; }
        public bool Invert { get; set; }
        public ICollection<string> ShowLosses { get; set; }

        // ReSharper disable InconsistentNaming
        private FontSpec _fontSpecA;
        private FontSpec FONT_SPEC_A { get { return GetFontSpec(IonTypeExtension.GetTypeColor(IonType.a), ref _fontSpecA); } }
        private FontSpec _fontSpecX;
        private FontSpec FONT_SPEC_X { get { return GetFontSpec(IonTypeExtension.GetTypeColor(IonType.x), ref _fontSpecX); } }
        private FontSpec _fontSpecB;
        private FontSpec FONT_SPEC_B { get { return GetFontSpec(IonTypeExtension.GetTypeColor(IonType.b), ref _fontSpecB); } }
        private FontSpec _fontSpecY;
        private FontSpec FONT_SPEC_Y { get { return GetFontSpec(IonTypeExtension.GetTypeColor(IonType.y), ref _fontSpecY); } }
        private FontSpec _fontSpecC;
        private FontSpec FONT_SPEC_C { get { return GetFontSpec(IonTypeExtension.GetTypeColor(IonType.c), ref _fontSpecC); } }
        private FontSpec _fontSpecPrecursor;
        private FontSpec FONT_SPEC_PRECURSOR { get { return GetFontSpec(IonTypeExtension.GetTypeColor(IonType.precursor), ref _fontSpecPrecursor); } }

        private FontSpec _fontSpecZ;
        private FontSpec FONT_SPEC_Z { get { return GetFontSpec(IonTypeExtension.GetTypeColor(IonType.z), ref _fontSpecZ); } }

        private FontSpec _fontSpecZH;
        private FontSpec FONT_SPEC_ZH { get { return GetFontSpec(IonTypeExtension.GetTypeColor(IonType.zh), ref _fontSpecZH); } }

        private FontSpec _fontSpecZHH;
        private FontSpec FONT_SPEC_ZHH { get { return GetFontSpec(IonTypeExtension.GetTypeColor(IonType.zhh), ref _fontSpecZHH); } }


        private FontSpec _fontSpecOtherIons;
        private FontSpec _fontSpecNone;
        private FontSpec FONT_SPEC_NONE { get { return GetFontSpec(IonTypeExtension.GetTypeColor(null), ref _fontSpecNone); } }
        private FontSpec _fontSpecSelected;
        private FontSpec FONT_SPEC_SELECTED { get { return GetFontSpec(COLOR_SELECTED, ref _fontSpecSelected); } }
        // ReSharper restore InconsistentNaming

        private FontSpec GetOtherIonsFontSpec(int rank = 0)
        {
            // Consider the rank of small molecule fragments when selecting the color for the FontSpec
            return GetFontSpec(IonTypeExtension.GetTypeColor(IonType.custom, rank), ref _fontSpecOtherIons);
        }
        protected AbstractSpectrumGraphItem(LibraryRankedSpectrumInfo spectrumInfo)
        {
            SpectrumInfo = spectrumInfo;
            _ionMatches = new Dictionary<double, LibraryRankedSpectrumInfo.RankedMI>();
            foreach (var rmi in spectrumInfo.PeaksMatched)
            {
                _ionMatches[rmi.ObservedMz] = rmi;
            }

            // Default values
            FontSize = 10;
            LineWidth = 1;
        }

        protected abstract bool IsMatch(double predictedMz);
        protected abstract bool IsProteomic();

        private static FontSpec CreateFontSpec(Color color, float size)
        {
            return new FontSpec(FONT_FACE, size, color, false, false, false) { Border = { IsVisible = false }, Fill = new Fill(Color.FromArgb(180, Color.White)) };
        }

        private FontSpec GetFontSpec(Color color, ref FontSpec fontSpec)
        {
            return fontSpec ?? (fontSpec = CreateFontSpec(color, FontSize));
        }

        public override void CustomizeCurve(CurveItem curveItem)
        {
            ((LineItem)curveItem).Line.Width = LineWidth;
        }

        public override IPointList Points
        {
            get
            {
                var intensities = Invert
                    ? SpectrumInfo.Intensities.Select(i => -i).ToArray()
                    : SpectrumInfo.Intensities.ToArray();

                return new PointPairList(SpectrumInfo.MZs.ToArray(), intensities);
            }
        }

        public override void AddPreCurveAnnotations(MSGraphPane graphPane, Graphics g, MSPointList pointList, GraphObjList annotations)
        {
            // Do nothing
        }

        private static Color InvertColor(Color color)
        {
            var hsb = HSBColor.FromRGB(color);
            hsb.H += 64;
            return HSBColor.ToRGB(hsb);
        }
        
        public override void AddAnnotations(MSGraphPane graphPane, Graphics g, MSPointList pointList, GraphObjList annotations)
        {
            // ReSharper disable UseObjectOrCollectionInitializer
            foreach (var rmi in SpectrumInfo.PeaksMatched)
            {
                if (!IsVisibleIon(rmi))
                    continue;

                var matchedIon = rmi.MatchedIons.First(IsVisibleIon);

                Color color = IonTypeExtension.GetTypeColor(matchedIon.IonType, rmi.Rank);

                if (Invert)
                    color = InvertColor(color);

                if (rmi.MatchedIons.Any(mfi => IsMatch(mfi.PredictedMz)))
                {
                    color = COLOR_SELECTED;
                }

                double mz = rmi.ObservedMz;
                var intensity = Invert ? -rmi.Intensity : rmi.Intensity;
                var stick = new LineObj(color, mz, intensity, mz, 0);
                stick.IsClippedToChartRect = true;
                stick.Location.CoordinateFrame = CoordType.AxisXYScale;
                stick.Line.Width = LineWidth + 1;
                annotations.Add(stick);
            }
            //ReSharper restore UseObjectOrCollectionInitializer
        }

        public override PointAnnotation AnnotatePoint(PointPair point)
        {
            LibraryRankedSpectrumInfo.RankedMI rmi;
            if (!_ionMatches.TryGetValue(point.X, out rmi) || !IsVisibleIon(rmi))
                return null;

            var matchedIon = rmi.MatchedIons.First(IsVisibleIon);

            FontSpec fontSpec;
            switch (matchedIon.IonType)
            {
                default: fontSpec = FONT_SPEC_NONE; break;
                case IonType.a: fontSpec = FONT_SPEC_A; break;
                case IonType.x: fontSpec = FONT_SPEC_X; break;
                case IonType.b: fontSpec = FONT_SPEC_B; break;
                case IonType.y: fontSpec = FONT_SPEC_Y; break;
                case IonType.c: fontSpec = FONT_SPEC_C; break;
                case IonType.z: fontSpec = FONT_SPEC_Z; break;
                case IonType.zh: fontSpec = FONT_SPEC_ZH; break;
                case IonType.zhh: fontSpec = FONT_SPEC_ZHH; break;
                case IonType.custom:
                    {
                    if (rmi.Rank == 0 && !rmi.HasAnnotations && !IsProteomic())
                        return null; // Small molecule fragments - only force annotation if ranked
                    fontSpec = GetOtherIonsFontSpec(rmi.Rank);
                    }
                    break;
                case IonType.precursor: fontSpec = FONT_SPEC_PRECURSOR; break;
            }
            if (rmi.MatchedIons.Any(mfi => IsMatch(mfi.PredictedMz)))
                fontSpec = FONT_SPEC_SELECTED;
            if (Invert)
            {
                fontSpec = fontSpec.Clone();
                fontSpec.FontColor = InvertColor(fontSpec.FontColor);
            }
                
            return new PointAnnotation(GetLabel(rmi), fontSpec, rmi.Rank);
        }

        public IEnumerable<string> IonLabels
        {
            get
            {
                foreach (var rmi in _ionMatches.Values)
                    yield return GetLabel(rmi);
            }
        }
       
        public string GetLabel(LibraryRankedSpectrumInfo.RankedMI rmi)
        {
            // Show the m/z values in the labels, if multiple should be visible, and
            // they have different display values.
            bool showMzInLabel = ShowMz &&
                                 rmi.MatchedIons.Where(IsVisibleIon)
                                     .Select(mfi => GetDisplayMz(mfi.PredictedMz))
                                     .Distinct()
                                     .Count() > 1;
                
            StringBuilder sb = new StringBuilder();
            foreach (var mfi in rmi.MatchedIons.Where(IsVisibleIon))
            {
                if (sb.Length > 0)
                    sb.AppendLine();

                sb.Append(GetLabel(mfi, sb.Length == 0 ? rmi.Rank : 0, showMzInLabel, ShowRanks));
            }
            // If predicted m/z should be displayed, but hasn't been yet, then display now.
            if (ShowMz && !showMzInLabel)
            {
                sb.AppendLine().Append(GetDisplayMz(rmi.MatchedIons.First().PredictedMz));
            }
            // If showing observed m/z, and it is different from the predicted m/z, then display it last.
            if (ShowObservedMz)
            {
                sb.AppendLine().Append(GetDisplayMz(rmi.ObservedMz));
            }

            if (ShowMassError)
            {
                sb.AppendLine().Append(GetMassErrorString(rmi, rmi.MatchedIons.First()));
            }
            return sb.ToString();
        }

        public static string GetMassErrorString(LibraryRankedSpectrumInfo.RankedMI rmi, MatchedFragmentIon mfi)
        {
            var massError = mfi.PredictedMz - rmi.ObservedMz;
            massError = SequenceMassCalc.GetPpm(mfi.PredictedMz, massError);
            massError = Math.Round(massError, 1);
            return string.Format(Resources.GraphSpectrum_MassErrorFormat_ppm, (massError > 0 ? @"+" : string.Empty), massError);
        }

        public static string GetLabel(MatchedFragmentIon mfi, int rank, bool showMz, bool showRank)
        {
            var label = new StringBuilder(string.IsNullOrEmpty(mfi.FragmentName) ? mfi.IonType.GetLocalizedString() : mfi.FragmentName);
            if (string.IsNullOrEmpty(mfi.FragmentName) && !Transition.IsPrecursor(mfi.IonType))
                label.Append(mfi.Ordinal.ToString(LocalizationHelper.CurrentCulture));
            if (mfi.Losses != null)
            {
                label.Append(@" -");
                label.Append(Math.Round(mfi.Losses.Mass, 1));
            }
            var chargeIndicator = mfi.Charge.Equals(Adduct.SINGLY_PROTONATED) ? string.Empty : Transition.GetChargeIndicator(mfi.Charge);
            label.Append(chargeIndicator);
            if (showMz)
                label.Append(string.Format(@" = {0:F01}", mfi.PredictedMz));
            if (rank > 0 && showRank)
                label.Append(TextUtil.SEPARATOR_SPACE).Append(string.Format(@"({0})",string.Format(Resources.AbstractSpectrumGraphItem_GetLabel_rank__0__, rank)));
            return label.ToString();
        }

        private double GetDisplayMz(double mz)
        {
            // Try to show enough decimal places to distinguish by tolerance
            int places = 1;
            while (places < 4 && ((int) (SpectrumInfo.Tolerance.GetMzTolerance(mz)*Math.Pow(10, places))) == 0)
                places++;
            return Math.Round(mz, places);
        }

        private bool IsVisibleIon(LibraryRankedSpectrumInfo.RankedMI rmi)
        {
            bool singleIon = (rmi.MatchedIons.Count == 1);
            if (ShowDuplicates && singleIon)
                return false;
            return rmi.MatchedIons.Any(IsVisibleIon);
        }

        private bool IsVisibleIon(MatchedFragmentIon mfi)
        {
            // Show precursor ions when they are supposed to be shown, regardless of charge
            // N.B. for fragments, we look at abs value of charge. CONSIDER(bspratt): for small mol libs we may want finer per-adduct control
            return ((mfi.Ordinal > 0 || IonType.custom.Equals(mfi.IonType)) && ShowTypes.Contains(mfi.IonType)) && mfi.HasVisibleLoss(ShowLosses) &&
                (mfi.IonType == IonType.precursor || ShowCharges.Contains(Math.Abs(mfi.Charge.AdductCharge)));
        }
    }

    public sealed class UnavailableMSGraphItem : NoDataMSGraphItem
    {
        public UnavailableMSGraphItem() : base(GraphsResources.UnavailableMSGraphItem_UnavailableMSGraphItem_Spectrum_information_unavailable)
        {
        }
    }

    public class NoDataMSGraphItem : AbstractMSGraphItem
    {
        private readonly string _title;

        public NoDataMSGraphItem(string title)
        {
            _title = title;
        }

        public override string Title { get { return _title; } }

        public override PointAnnotation AnnotatePoint(PointPair point)
        {
            return null;
        }

        public override void AddAnnotations(MSGraphPane graphPane, Graphics g, MSPointList pointList, GraphObjList annotations)
        {
            // Do nothing
        }

        public override void AddPreCurveAnnotations(MSGraphPane graphPane, Graphics g, MSPointList pointList, GraphObjList annotations)
        {
            // Do nothing
        }

        public override IPointList Points
        {
            get
            {
                return new PointPairList(new double[0], new double[0]);
            }
        }
    }

    public class ExceptionMSGraphItem : NoDataMSGraphItem
    {
        public ExceptionMSGraphItem(Exception exception) : base(exception.Message)
        {
            Exception = exception;
        }

        public Exception Exception { get; }
    }

    public abstract class AbstractMSGraphItem : IMSGraphItemExtended
    {
        public abstract string Title { get; }
        public abstract PointAnnotation AnnotatePoint(PointPair point);
        public abstract void AddAnnotations(MSGraphPane graphPane, Graphics g,
                                            MSPointList pointList, GraphObjList annotations);
        public abstract void AddPreCurveAnnotations(MSGraphPane graphPane, Graphics g,
                                            MSPointList pointList, GraphObjList annotations);
        public abstract IPointList Points { get; }

        public virtual Color Color
        {
            get { return Color.Gray; }
        }

        public float LineWidth { get; set; }

        public virtual void CustomizeCurve(CurveItem curveItem)
        {
            // Do nothing by default            
        }

        public MSGraphItemType GraphItemType
        {
            get { return MSGraphItemType.spectrum; }
        }

        public virtual MSGraphItemDrawMethod GraphItemDrawMethod
        {
            get { return MSGraphItemDrawMethod.stick; }
        }

        public void CustomizeYAxis(Axis axis)
        {
            CustomizeAxis(axis, GraphsResources.AbstractMSGraphItem_CustomizeYAxis_Intensity);
        }

        public void CustomizeXAxis(Axis axis)
        {
            CustomizeAxis(axis, GraphsResources.AbstractMSGraphItem_CustomizeXAxis_MZ);
        }

        private static void CustomizeAxis(Axis axis, string title)
        {
            // No size here: GraphSpectrum sizes the titles from SpectrumFontSize, and this runs only
            // when the pane's first spectrum is added, so a size here won until the next redraw.
            axis.Title.FontSpec.Family = @"Arial";
            axis.Color = axis.Title.FontSpec.FontColor = Color.Black;
            axis.Title.FontSpec.Border.IsVisible = false;
            SetAxisText(axis, title);
        }

        /// <summary>
        /// Sets the title text of an axis, ensuring that it is italicized, if the text is "m/z".
        /// Someone actually reported a reviewer of a manuscript mentioning that the m/z axis
        /// title should be in italics.
        /// </summary>
        public static void SetAxisText(Axis axis, string title)
        {
            if (string.Equals(title, @"m/z"))
                axis.Title.FontSpec.IsItalic = true;
            axis.Title.Text = title;
        }
    }
}
