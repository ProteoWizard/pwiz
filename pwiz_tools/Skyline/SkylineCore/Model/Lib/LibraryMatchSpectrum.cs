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
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using pwiz.Common.Collections;
using pwiz.CommonMsData;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Hibernate;
using pwiz.Skyline.Model.Koina;
using pwiz.Skyline.Model.Koina.Models;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model.Lib
{
    /// <summary>
    /// The library spectrum of the selected precursor, its peaks matched to the precursor's
    /// fragment ions and ranked, as the Library Match graph shows it, with no drawing in it, so
    /// any user interface can draw it. The ion types, charges and labels follow the user's
    /// choices for that graph.
    /// </summary>
    public class LibraryMatchSpectrum
    {
        public enum GraphStatus
        {
            Ok,
            NoLibraries,
            LibrariesLoading,
            NoSelection,
            NoSpectrum,
            NoPrediction
        }

        public LibraryMatchSpectrum(SrmDocument document)
        {
            Document = document;
            Status = GraphStatus.NoSelection;
            Peaks = ImmutableList<LibraryMatchPeak>.EMPTY;
        }

        public SrmDocument Document { get; }

        public GraphStatus Status { get; private set; }

        /// <summary>The library and precursor the spectrum is, as the graph's title names them.</summary>
        public string Title { get; private set; }

        /// <summary>The precursors a selected peptide offers a choice of, one for each charge state with a spectrum.</summary>
        public ImmutableList<TransitionGroupDocNode> Precursors { get; private set; } = ImmutableList<TransitionGroupDocNode>.EMPTY;

        /// <summary>The spectra offered for the precursor, as <see cref="GetSpectra"/> lists them.</summary>
        public ImmutableList<SpectrumDisplayInfo> Spectra { get; private set; } = ImmutableList<SpectrumDisplayInfo>.EMPTY;

        /// <summary>The adduct of the precursor the user chose for a peptide, or null for its first.</summary>
        public Adduct ChosenAdduct { get; set; }

        /// <summary>The spectrum the user chose, by its <see cref="SpectrumDisplayInfo.Identity"/>, or null for the best.</summary>
        public string ChosenSpectrum { get; set; }

        /// <summary>
        /// The spectrum the user chose to compare with, by its <see cref="SpectrumDisplayInfo.Identity"/>, or null for none.
        /// </summary>
        public string ChosenMirrorSpectrum { get; set; }

        /// <summary>
        /// Gives the predicted spectrum of a precursor and label type, when predictions are wanted: alone, or as the mirror
        /// of the library spectrum when the user chose to see one. Null when they are not. Throws a KoinaException
        /// when there is no prediction, or not yet, whose message the graph shows.
        /// </summary>
        public Func<PeptideDocNode, TransitionGroupDocNode, IsotopeLabelType, SpectrumDisplayInfo> PredictSpectrum { get; set; }

        /// <summary>
        /// The persistent names of the neutral losses whose ions are labeled, or null for all of them.
        /// </summary>
        public ICollection<string> ShownLosses { get; set; }

        // The settings the spectrum was ranked with
        private SrmSettings _rankSettings;

        /// <summary>Whether <see cref="CreateRulers"/> can lay the sequence of the precursor out along the spectrum.</summary>
        public bool RulersApplicable => Status == GraphStatus.Ok && IonSeriesRuler.IsApplicable(Peptide);

        /// <summary>
        /// The ion series that best explains one of the <see cref="Peaks"/> or <see cref="MirrorPeaks"/>, or null for none.
        /// </summary>
        public IonSeriesKey? GetSeriesKey(LibraryMatchPeak peak)
        {
            int index = Peaks.IndexOf(peak);
            if (index >= 0)
                return IonSeriesRuler.GetBestSeriesKey(RankedSpectrum.Peaks[index]);
            index = MirrorPeaks.IndexOf(peak);
            return index >= 0 ? IonSeriesRuler.GetBestSeriesKey(MirrorRankedSpectrum.Peaks[index]) : null;
        }

        /// <summary>Lays the sequence of the precursor out along the spectrum for each group of the given ion series.</summary>
        public IList<IonSeriesRuler> CreateRulers(IEnumerable<IonSeriesKey> keys)
        {
            return RulersApplicable
                ? IonSeriesRuler.CreateRulers(_rankSettings, Peptide, Precursor, keys, RankedSpectrum, MirrorRankedSpectrum).ToList()
                : new List<IonSeriesRuler>();
        }

        /// <summary>Why there is no predicted spectrum, or null.</summary>
        public string PredictionMessage { get; private set; }

        /// <summary>Whether the spectrum shown is, or would be, a predicted one.</summary>
        public bool IsPrediction { get; private set; }

        /// <summary>The spectrum compared with, or null for none.</summary>
        public SpectrumDisplayInfo MirrorSpectrum { get; private set; }

        /// <summary>
        /// The peaks of <see cref="MirrorSpectrum"/> as <see cref="Peaks"/>, its highest as high as the highest of those.
        /// </summary>
        public ImmutableList<LibraryMatchPeak> MirrorPeaks { get; private set; } = ImmutableList<LibraryMatchPeak>.EMPTY;

        public LibraryRankedSpectrumInfo MirrorRankedSpectrum { get; private set; }

        public PeptideDocNode Peptide { get; private set; }
        public TransitionGroupDocNode Precursor { get; private set; }
        public SpectrumDisplayInfo Spectrum { get; private set; }
        public LibraryRankedSpectrumInfo RankedSpectrum { get; private set; }

        /// <summary>Every peak of the spectrum in order of m/z, the matched ones labeled.</summary>
        public ImmutableList<LibraryMatchPeak> Peaks { get; private set; }

        /// <summary>
        /// Finds the library spectra of the selected precursor, or of the one chosen for the selected peptide,
        /// and matches and ranks the peaks of the spectrum chosen, or of the best when it is not among them.
        /// </summary>
        public void Calculate(IdentityPath selectedPath)
        {
            Peaks = ImmutableList<LibraryMatchPeak>.EMPTY;
            Spectrum = null;
            Spectra = ImmutableList<SpectrumDisplayInfo>.EMPTY;
            Precursors = ImmutableList<TransitionGroupDocNode>.EMPTY;
            RankedSpectrum = null;
            MirrorSpectrum = null;
            MirrorRankedSpectrum = null;
            MirrorPeaks = ImmutableList<LibraryMatchPeak>.EMPTY;
            PredictionMessage = null;
            IsPrediction = false;
            var settings = Document.Settings;
            var libraries = settings.PeptideSettings.Libraries;
            var selection = GraphSelection.Create(Document, selectedPath);
            Peptide = selection?.Peptide;
            bool usePrediction = PredictSpectrum != null && Peptide?.IsProteomic != false;
            if (!usePrediction && !libraries.HasLibraries)
            {
                Status = GraphStatus.NoLibraries;
                return;
            }
            if (!usePrediction && !libraries.IsLoaded)
            {
                Status = GraphStatus.LibrariesLoading;
                return;
            }
            Precursor = selection?.Precursor;
            if (Precursor == null && Peptide != null)
            {
                Precursors = ImmutableList.ValueOf(GetChargeGroups(Peptide, !usePrediction));
                Precursor = Precursors.FirstOrDefault(p => Equals(p.PrecursorAdduct, ChosenAdduct)) ??
                            Precursors.FirstOrDefault() ?? Peptide.TransitionGroups.FirstOrDefault();
            }
            if (Precursor == null)
            {
                Status = GraphStatus.NoSelection;
                return;
            }

            var selectedTransition = selection?.SelectedTransition;
            if (libraries.HasLibraries && libraries.IsLoaded && (!usePrediction || Settings.Default.LibMatchMirror))
                Spectra = GetSpectra(settings, Peptide, Precursor);
            if (usePrediction && Spectra.Count == 0)
            {
                CalculatePrediction(settings, selectedTransition);
                return;
            }
            Spectrum = Spectra.FirstOrDefault(s => s.Identity == ChosenSpectrum) ?? Spectra.FirstOrDefault();
            if (Spectrum == null)
            {
                Status = GraphStatus.NoSpectrum;
                Title = GetSequence(Peptide, Precursor);
                return;
            }
            Title = GetTitle(Spectrum.Name, Spectrum, Peptide, Precursor);
            RankSpectrum(settings, Peptide, Precursor, Spectrum, selectedTransition);
            if (usePrediction)
                CalculateMirror(settings, selectedTransition, GetPrediction(Precursor.LabelType));
            else if (!string.IsNullOrEmpty(ChosenMirrorSpectrum) && Settings.Default.LibMatchMirror)
                CalculateMirror(settings, selectedTransition, Spectra.FirstOrDefault(s => s.Identity == ChosenMirrorSpectrum));
            if (PredictionMessage != null)
                Title = TextUtil.LineSeparate(Title, PredictionMessage);
            Status = GraphStatus.Ok;
        }

        private void CalculatePrediction(SrmSettings settings, TransitionDocNode selectedTransition)
        {
            IsPrediction = true;
            Spectrum = GetPrediction(null);
            if (Spectrum == null)
            {
                Status = GraphStatus.NoPrediction;
                Title = GetSequence(Peptide, Precursor);
                return;
            }
            Title = GetTitle(Spectrum.Name, Spectrum, Peptide, Precursor);
            RankSpectrum(settings, Peptide, Precursor, Spectrum, selectedTransition);
            Status = GraphStatus.Ok;
        }

        private SpectrumDisplayInfo GetPrediction(IsotopeLabelType labelType)
        {
            try
            {
                return PredictSpectrum(Peptide, Precursor, labelType);
            }
            catch (KoinaException x)
            {
                PredictionMessage = x.Message;
                return null;
            }
        }

        private void CalculateMirror(SrmSettings settings, TransitionDocNode selectedTransition, SpectrumDisplayInfo mirrorSpectrum)
        {
            MirrorSpectrum = mirrorSpectrum;
            var peaks = MirrorSpectrum?.SpectrumPeaksInfo;
            if (peaks == null || !peaks.Intensities.Any() || !Spectrum.SpectrumPeaksInfo.Intensities.Any())
            {
                MirrorSpectrum = null;
                return;
            }
            var maxIntensity = peaks.Intensities.Max();
            var mainMax = Spectrum.SpectrumPeaksInfo.Intensities.Max();
            var rescaled = new SpectrumPeaksInfo(peaks.Peaks.Select(mi => new SpectrumPeaksInfo.MI
            {
                Mz = mi.Mz,
                Intensity = (float)(mi.Intensity / maxIntensity * mainMax)
            }).ToArray());
            MirrorRankedSpectrum = RankPeaks(settings, Peptide, Precursor, MirrorSpectrum, rescaled, selectedTransition, out var mirrorPeaks);
            MirrorPeaks = mirrorPeaks;
            Title = TextUtil.LineSeparate(
                string.Format(KoinaResources.GraphSpectrum_UpdateUI__0__vs___1_, Spectrum.Name, MirrorSpectrum.Name),
                GetTitle(null, Spectrum, Peptide, Precursor));
        }

        /// <summary>
        /// What the graph's property sheet lists of the spectrum shown, and of the one it is compared with, or null when
        /// it is not from a library.
        /// </summary>
        public SpectrumProperties CreateProperties()
        {
            if (Status != GraphStatus.Ok || !(Spectrum.SpectrumInfo is SpectrumInfoLibrary libraryInfo))
                return null;
            var pepInfo = new ViewLibraryPepInfo(Peptide.ModifiedTarget.GetLibKey(Precursor.PrecursorAdduct),
                libraryInfo.SpectrumHeaderInfo).ChangePeptideNode(Peptide);
            var properties = libraryInfo.CreateProperties(pepInfo, Precursor, new LibKeyModificationMatcher());
            properties.PeakCount = FormatPeakCount(RankedSpectrum);
            properties.TotalIC = FormatTotalIonCurrent(RankedSpectrum);
            if (MirrorRankedSpectrum != null)
            {
                properties.MirrorPeakCount = FormatPeakCount(MirrorRankedSpectrum);
                properties.MirrorTotalIC = FormatTotalIonCurrent(MirrorRankedSpectrum);
                var tolerance = Document.Settings.TransitionSettings.Libraries.IonMatchMzTolerance;
                properties.KoinaDotpMatch = FormatDotProduct(
                    KoinaHelpers.CalculateSpectrumDotpMzMatch(RankedSpectrum, MirrorRankedSpectrum, tolerance));
                properties.KoinaDotpMatchFull = FormatDotProduct(
                    KoinaHelpers.CalculateSpectrumDotpMzFull(RankedSpectrum.Peaks, MirrorRankedSpectrum.Peaks, tolerance, true, false));
            }
            return properties;
        }

        private static string FormatPeakCount(LibraryRankedSpectrumInfo spectrum)
        {
            return spectrum.Peaks.Count(mi => mi.Intensity > 0).ToString(Formats.PEAK_AREA);
        }

        private static string FormatTotalIonCurrent(LibraryRankedSpectrumInfo spectrum)
        {
            return spectrum.Peaks.Sum(mi => mi.Intensity).ToString(@"0.0000E+0", CultureInfo.CurrentCulture);
        }

        private static string FormatDotProduct(double dotProduct)
        {
            return @"dotp: " + dotProduct.ToString(@"0.0000", CultureInfo.CurrentCulture);
        }

        /// <summary>
        /// Matches and ranks the peaks of a library entry's spectrum against the given precursor and
        /// modifications, as the Library Explorer graphs an entry that need not be in the document.
        /// </summary>
        public void CalculateLibraryEntry(SrmSettings settings, TransitionGroupDocNode precursor, ExplicitMods mods,
            SpectrumInfoLibrary spectrumInfo, string title)
        {
            Peaks = ImmutableList<LibraryMatchPeak>.EMPTY;
            RankedSpectrum = null;
            Title = title;
            Peptide = new PeptideDocNode(precursor.Peptide, mods);
            Precursor = precursor;
            Spectrum = spectrumInfo != null ? new SpectrumDisplayInfo(spectrumInfo, precursor) : null;
            if (Spectrum == null)
            {
                Status = GraphStatus.NoSpectrum;
                return;
            }
            RankSpectrum(settings, Peptide, Precursor, Spectrum, null);
            Status = GraphStatus.Ok;
        }

        /// <summary>
        /// The spectra the graph offers for a precursor of a peptide, the best of each library first. All charges and
        /// label types of a peptide are evidence for each of its precursors, so the spectra of all of them are
        /// listed, the exact precursor first. For a document with full-scan results the spectra of each replicate
        /// follow, in order of file and time.
        /// </summary>
        public static ImmutableList<SpectrumDisplayInfo> GetSpectra(SrmSettings settings, PeptideDocNode nodePep,
            TransitionGroupDocNode nodeGroup)
        {
            var lookupTarget = nodePep.SourceUnmodifiedTarget;
            var lookupMods = nodePep.SourceExplicitMods;
            var libraries = settings.PeptideSettings.Libraries;
            // Showing redundant spectra is only supported for full-scan filtering when
            // the document has results files imported.
            bool showRedundant = (settings.TransitionSettings.FullScan.IsEnabled || libraries.HasMidasLibrary) &&
                                 settings.HasResults;
            if (nodePep.Peptide.IsCustomMolecule)
            {
                var exactSpectra = settings.GetBestSpectra(lookupTarget, nodeGroup.PrecursorAdduct, lookupMods)
                    .Select(s => new SpectrumDisplayInfo(s, nodeGroup)).ToList();
                if (showRedundant)
                {
                    TryAddRedundantSpectra(() => AddRedundantSpectra(settings, nodeGroup, exactSpectra,
                        settings.GetRedundantSpectra(nodePep.Peptide, lookupTarget, nodeGroup.PrecursorAdduct,
                            nodeGroup.LabelType, lookupMods), nodeGroup.PrecursorAdduct));
                }
                return ImmutableList<SpectrumDisplayInfo>.ValueOf(exactSpectra);
            }

            var libraryPrecursors = settings.GetLibraryPrecursors(lookupTarget, lookupMods, nodeGroup.PrecursorAdduct, true)
                .OrderBy(p => p.IsPrecursor(nodeGroup) ? 0 : 1)
                .ThenBy(p => p.Adduct.AdductCharge == nodeGroup.PrecursorCharge ? 0 : 1)
                .ThenBy(p => p.Adduct.AdductCharge)
                .ToList();
            var spectra = libraryPrecursors.SelectMany(p => libraries.GetSpectra(p.Key, p.LabelType, true)
                .Select(s => new SpectrumDisplayInfo(s, nodeGroup, null, p.Adduct))).ToList();
            if (showRedundant)
            {
                TryAddRedundantSpectra(() =>
                {
                    foreach (var precursor in libraryPrecursors)
                    {
                        AddRedundantSpectra(settings, nodeGroup, spectra,
                            libraries.GetSpectra(precursor.Key, precursor.LabelType, false), precursor.Adduct);
                    }
                });
            }
            return ImmutableList<SpectrumDisplayInfo>.ValueOf(spectra);
        }

        // Without its redundant spectra, a library still has its best ones to show
        private static void TryAddRedundantSpectra(Action addSpectra)
        {
            try
            {
                addSpectra();
            }
            catch (Exception)
            {
                // ignored
            }
        }

        /// <summary>
        /// Adds the spectra of one library precursor in each replicate, sorted by file and time.
        /// </summary>
        private static void AddRedundantSpectra(SrmSettings settings, TransitionGroupDocNode nodeGroup,
            IList<SpectrumDisplayInfo> spectra, IEnumerable<SpectrumInfoLibrary> spectrumInfos, Adduct adduct)
        {
            var spectraRedundant = new List<SpectrumDisplayInfo>();
            var dictReplicateNameFiles = new Dictionary<string, HashSet<string>>();
            foreach (var spectrumInfo in spectrumInfos)
            {
                var matchingFile = settings.MeasuredResults.FindMatchingMSDataFile(MsDataFileUri.Parse(spectrumInfo.FilePath));
                if (matchingFile == null)
                    continue;

                var replicateName = matchingFile.Chromatograms.Name;
                spectraRedundant.Add(new SpectrumDisplayInfo(spectrumInfo, nodeGroup, replicateName,
                    matchingFile.FilePath, matchingFile.FileOrder, spectrumInfo.RetentionTime, false, adduct));

                // Include the best spectrum twice, once displayed in the normal
                // way and once displayed with its replicate and retention time.
                if (spectrumInfo.IsBest)
                {
                    var iBest = spectra.IndexOf(s =>
                        s.IsBest &&
                        Equals(s.Name, spectrumInfo.Name) &&
                        Equals(s.LabelType, spectrumInfo.LabelType) &&
                        s.Adduct.AdductCharge == adduct.AdductCharge);
                    if (iBest != -1)
                    {
                        spectra[iBest] = new SpectrumDisplayInfo(spectra[iBest].SpectrumInfo, nodeGroup,
                            replicateName, matchingFile.FilePath, 0, spectrumInfo.RetentionTime, true, adduct);
                    }
                }

                if (!dictReplicateNameFiles.TryGetValue(replicateName, out var setFiles))
                {
                    setFiles = new HashSet<string>();
                    dictReplicateNameFiles.Add(replicateName, setFiles);
                }

                setFiles.Add(spectrumInfo.FilePath);
            }

            // Determine if replicate name is sufficient to uniquely identify the file
            foreach (var spectrumInfo in spectraRedundant)
            {
                var replicateName = spectrumInfo.ReplicateName;
                if (replicateName != null && dictReplicateNameFiles[replicateName].Count < 2)
                    spectrumInfo.IsReplicateUnique = true;
            }
            spectraRedundant.Sort();
            foreach (var spectrumInfo in spectraRedundant)
                spectra.Add(spectrumInfo);
        }

        /// <summary>The first precursor of each charge state of a peptide, only those with library info when required.</summary>
        public static IEnumerable<TransitionGroupDocNode> GetChargeGroups(PeptideDocNode nodePep, bool requireLibInfo)
        {
            var adducts = new HashSet<Adduct>();
            foreach (var nodeGroup in nodePep.TransitionGroups)
            {
                if (requireLibInfo && !nodeGroup.HasLibInfo)
                    continue;

                if (adducts.Add(nodeGroup.TransitionGroup.PrecursorAdduct))
                    yield return nodeGroup;
            }
        }

        /// <summary>
        /// Matches and ranks the peaks of a scan of a results file against a precursor of the document, as the Full Scan
        /// graph annotates them.
        /// </summary>
        public void CalculateScan(PeptideDocNode peptide, TransitionGroupDocNode precursor, SpectrumPeaksInfo peaksInfo,
            TransitionDocNode selectedTransition)
        {
            Peptide = peptide;
            Precursor = precursor;
            Spectrum = null;
            RankedSpectrum = RankPeaks(Document.Settings, peptide, precursor, null, peaksInfo, selectedTransition, out var peaks);
            Peaks = peaks;
            Status = GraphStatus.Ok;
        }

        private void RankSpectrum(SrmSettings settings, PeptideDocNode peptide, TransitionGroupDocNode precursor,
            SpectrumDisplayInfo spectrum, TransitionDocNode selectedTransition)
        {
            RankedSpectrum = RankPeaks(settings, peptide, precursor, spectrum, spectrum.SpectrumPeaksInfo, selectedTransition, out var peaks);
            Peaks = peaks;
        }

        private LibraryRankedSpectrumInfo RankPeaks(SrmSettings settings, PeptideDocNode peptide, TransitionGroupDocNode precursor,
            SpectrumDisplayInfo spectrum, SpectrumPeaksInfo spectrumPeaks, TransitionDocNode selectedTransition,
            out ImmutableList<LibraryMatchPeak> peaks)
        {
            _rankSettings = settings;
            var group = precursor.TransitionGroup;
            var types = GetShowIonTypes(group.IsProteomic);
            var adducts = (group.IsProteomic ? Transition.DEFAULT_PEPTIDE_LIBRARY_CHARGES : precursor.InUseAdducts).ToArray();
            var charges = GetShowIonCharges(adducts);
            var filter = settings.TransitionSettings.Filter;
            var rankTypes = group.IsProteomic ? filter.PeptideIonTypes : filter.SmallMoleculeIonTypes;
            var rankAdducts = group.IsProteomic ? filter.PeptideProductCharges : filter.SmallMoleculeFragmentAdducts;
            var rankCharges = Adduct.OrderedAbsoluteChargeValues(rankAdducts);

            // The types and charges of the settings lead the lists, to rank first
            int i = 0;
            foreach (var type in rankTypes)
            {
                if (types.Remove(type))
                    types.Insert(i++, type);
            }
            i = 0;
            var showAdducts = new List<Adduct>();
            foreach (var charge in rankCharges)
            {
                if (charges.Remove(charge))
                    charges.Insert(i++, charge);
                showAdducts.AddRange(adducts.Where(a => charge == Math.Abs(a.AdductCharge)));
            }
            showAdducts.AddRange(adducts.Where(a => charges.Contains(Math.Abs(a.AdductCharge)) && !showAdducts.Contains(a)));

            double? score = (spectrum?.SpectrumInfo as SpectrumInfoLibrary)?.SpectrumHeaderInfo?.Score;
            var rankedSpectrum = LibraryRankedSpectrumInfo.NewLibraryRankedSpectrumInfo(spectrumPeaks,
                // A library spectrum not looked up by label type is the precursor's
                spectrum?.LabelType ?? group.LabelType, precursor, settings, peptide.SourceUnmodifiedTarget, peptide.SourceExplicitMods,
                showAdducts, types, rankAdducts, rankTypes, score);

            var labeler = new PeakLabeler(types, charges, ShownLosses, peptide.IsProteomic, selectedTransition);
            peaks = ImmutableList.ValueOf(rankedSpectrum.Peaks.Select(labeler.MakePeak));
            return rankedSpectrum;
        }

        // The ion types the user chose to see, in the order they rank
        private static IList<IonType> GetShowIonTypes(bool isProteomic)
        {
            var set = Settings.Default;
            var types = new List<IonType>();
            if (isProteomic)
            {
                AddItem(types, IonType.y, set.ShowYIons);
                AddItem(types, IonType.b, set.ShowBIons);
                AddItem(types, IonType.z, set.ShowZIons);
                AddItem(types, IonType.zh, set.ShowZHIons);
                AddItem(types, IonType.zhh, set.ShowZHHIons);
                AddItem(types, IonType.c, set.ShowCIons);
                AddItem(types, IonType.x, set.ShowXIons);
                AddItem(types, IonType.a, set.ShowAIons);
                AddItem(types, IonType.precursor, set.ShowPrecursorIon);
                AddItem(types, IonType.custom, set.ShowSpecialIons);
            }
            else
            {
                AddItem(types, IonType.custom, set.ShowFragmentIons);
                AddItem(types, IonType.precursor, set.ShowPrecursorIon);
            }
            return types;
        }

        // The fragment charges the user chose to see, by the absolute value of their charge
        private static IList<int> GetShowIonCharges(IEnumerable<Adduct> adductPriority)
        {
            var set = Settings.Default;
            var show = new[] { set.ShowCharge1, set.ShowCharge2, set.ShowCharge3, set.ShowCharge4 };
            return Adduct.OrderedAbsoluteChargeValues(adductPriority)
                .Take(show.Length)
                .Where((charge, index) => show[index])
                .ToList();
        }

        private static void AddItem<TItem>(ICollection<TItem> items, TItem item, bool add)
        {
            if (add)
                items.Add(item);
        }

        private static string GetTitle(string libraryName, SpectrumDisplayInfo spectrum, PeptideDocNode peptide, TransitionGroupDocNode precursor)
        {
            var labelType = spectrum.LabelType;
            var adduct = spectrum.Adduct ?? precursor.PrecursorAdduct;
            var title = new StringBuilder();
            if (!string.IsNullOrEmpty(libraryName))
                title.Append(libraryName).Append(@" - ");
            title.Append(GetSequence(peptide, precursor));
            if (peptide.Peptide.IsCustomMolecule)
                title.Append(adduct);
            else
                title.Append(@", Charge ").Append(adduct.AdductCharge.ToString(CultureInfo.CurrentCulture));
            if (!labelType.IsLight)
                title.Append(@" (").Append(labelType).Append(@")");
            return title.ToString();
        }

        private static string GetSequence(PeptideDocNode peptide, TransitionGroupDocNode precursor)
        {
            if (peptide.Peptide.IsCustomMolecule)
                return precursor.CustomMolecule.DisplayName;
            if (peptide.CrosslinkStructure.HasCrosslinks)
                return peptide.GetCrosslinkedSequence();
            return peptide.ModifiedTarget.DisplayName;
        }

        // Labels a peak with its visible matched ions, as Skyline's graph does
        private class PeakLabeler
        {
            private readonly ICollection<IonType> _types;
            private readonly ICollection<int> _charges;
            private readonly ICollection<string> _losses;
            private readonly bool _isProteomic;
            private readonly TransitionDocNode _selectedTransition;
            private readonly bool _showRanks;
            private readonly bool _showMz;
            private readonly bool _showObservedMz;
            private readonly bool _showMassError;
            private readonly bool _showDuplicates;

            public PeakLabeler(ICollection<IonType> types, ICollection<int> charges, ICollection<string> losses, bool isProteomic,
                TransitionDocNode selectedTransition)
            {
                _types = types;
                _charges = charges;
                _losses = losses;
                _isProteomic = isProteomic;
                _selectedTransition = selectedTransition;
                _showRanks = Settings.Default.ShowRanks;
                _showMz = Settings.Default.ShowIonMz;
                _showObservedMz = Settings.Default.ShowObservedMz;
                _showMassError = Settings.Default.ShowFullScanMassError;
                _showDuplicates = Settings.Default.ShowDuplicateIons;
            }

            public LibraryMatchPeak MakePeak(LibraryRankedSpectrumInfo.RankedMI rmi)
            {
                if (rmi.MatchedIons == null || !IsVisibleIon(rmi))
                    return new LibraryMatchPeak(rmi.ObservedMz, rmi.Intensity, rmi.Rank, null, null, false);
                var ion = rmi.MatchedIons.First(IsVisibleIon);
                bool isSelected = _selectedTransition != null &&
                                  rmi.MatchedIons.Any(mfi => mfi.PredictedMz == _selectedTransition.Mz);
                // Small molecule fragments are only labeled when they rank
                string label = ion.IonType == IonType.custom && rmi.Rank == 0 && !rmi.HasAnnotations && !_isProteomic
                    ? null
                    : GetLabel(rmi);
                return new LibraryMatchPeak(rmi.ObservedMz, rmi.Intensity, rmi.Rank, ion,
                    label, isSelected);
            }

            private bool IsVisibleIon(LibraryRankedSpectrumInfo.RankedMI rmi)
            {
                if (_showDuplicates && rmi.MatchedIons.Count == 1)
                    return false;
                return rmi.MatchedIons.Any(IsVisibleIon);
            }

            private bool IsVisibleIon(MatchedFragmentIon mfi)
            {
                return (mfi.Ordinal > 0 || IonType.custom.Equals(mfi.IonType)) && _types.Contains(mfi.IonType) &&
                       mfi.HasVisibleLoss(_losses) &&
                       (mfi.IonType == IonType.precursor || _charges.Contains(Math.Abs(mfi.Charge.AdductCharge)));
            }

            private string GetLabel(LibraryRankedSpectrumInfo.RankedMI rmi)
            {
                var visibleIons = rmi.MatchedIons.Where(IsVisibleIon).ToList();
                bool showMzInLabel = _showMz && visibleIons.Select(mfi => DisplayMz(mfi.PredictedMz)).Distinct().Count() > 1;
                var sb = new StringBuilder();
                foreach (var mfi in visibleIons)
                {
                    if (sb.Length > 0)
                        sb.AppendLine();
                    sb.Append(GetIonLabel(mfi, sb.Length == 0 ? rmi.Rank : 0, showMzInLabel));
                }
                if (_showMz && !showMzInLabel)
                    sb.AppendLine().Append(DisplayMz(visibleIons.First().PredictedMz));
                if (_showObservedMz)
                    sb.AppendLine().Append(DisplayMz(rmi.ObservedMz));
                if (_showMassError)
                    sb.AppendLine().Append(GetMassError(rmi, visibleIons.First()));
                return sb.ToString();
            }

            private static string GetMassError(LibraryRankedSpectrumInfo.RankedMI rmi, MatchedFragmentIon mfi)
            {
                var massError = Math.Round(SequenceMassCalc.GetPpm(mfi.PredictedMz, mfi.PredictedMz - rmi.ObservedMz), 1);
                return string.Format(Resources.GraphSpectrum_MassErrorFormat_ppm, massError > 0 ? @"+" : string.Empty, massError);
            }

            private string GetIonLabel(MatchedFragmentIon mfi, int rank, bool showMz)
            {
                var label = new StringBuilder(string.IsNullOrEmpty(mfi.FragmentName) ? mfi.IonType.GetLocalizedString() : mfi.FragmentName);
                if (string.IsNullOrEmpty(mfi.FragmentName) && !Transition.IsPrecursor(mfi.IonType))
                    label.Append(mfi.Ordinal.ToString(CultureInfo.CurrentCulture));
                if (mfi.Losses != null)
                    label.Append(@" -").Append(Math.Round(mfi.Losses.Mass, 1).ToString(CultureInfo.CurrentCulture));
                if (!mfi.Charge.Equals(Adduct.SINGLY_PROTONATED))
                    label.Append(Transition.GetChargeIndicator(mfi.Charge));
                if (showMz)
                    label.Append(string.Format(CultureInfo.CurrentCulture, @" = {0:F01}", mfi.PredictedMz));
                if (rank > 0 && _showRanks)
                {
                    label.Append(TextUtil.SEPARATOR_SPACE)
                        .Append(string.Format(@"({0})", string.Format(Resources.AbstractSpectrumGraphItem_GetLabel_rank__0__, rank)));
                }
                return label.ToString();
            }

            private static string DisplayMz(double mz) => Math.Round(mz, 4).ToString(CultureInfo.CurrentCulture);
        }
    }

    /// <summary>One peak of a library spectrum, and the ion it matches, if any, with its label.</summary>
    public class LibraryMatchPeak
    {
        public LibraryMatchPeak(double mz, double intensity, int rank, MatchedFragmentIon ion, string label, bool isSelected)
        {
            Mz = mz;
            Intensity = intensity;
            Rank = rank;
            Ion = ion;
            Label = label;
            IsSelected = isSelected;
        }

        public double Mz { get; }
        public double Intensity { get; }
        public int Rank { get; }

        /// <summary>The first visible ion the peak matches, or null when it matches none shown.</summary>
        public MatchedFragmentIon Ion { get; }

        /// <summary>The peak's label, or null when it is drawn unlabeled.</summary>
        public string Label { get; }

        /// <summary>True when the peak matches the transition selected in the document.</summary>
        public bool IsSelected { get; }

        public bool IsMatched => Ion != null;

        /// <summary>The color of the ion type the peak matches, red for the selected transition.</summary>
        public Color Color
        {
            get
            {
                if (IsSelected)
                    return Color.Red;
                return IsMatched ? IonTypeExtension.GetTypeColor(Ion.IonType, Rank) : Color.Gray;
            }
        }
    }
}
