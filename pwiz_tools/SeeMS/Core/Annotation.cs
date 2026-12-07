/*
 * Original author: Matt Chambers <matt.chambers .@. vanderbilt.edu>
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2009 Vanderbilt University - Nashville, TN 37232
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

using System.Globalization;
using Avalonia.Media;
using Pwiz.Data.Common.Cv;
using Pwiz.Data.MsData.Instruments;
using Pwiz.Data.MsData.Spectra;
using Pwiz.Graph;
using Pwiz.Gui;
using Pwiz.Util.Chemistry;
using Pwiz.Util.Proteome;

namespace Pwiz.SeeMS;

/// <summary>Peptide fragment ion series.</summary>
[Flags]
internal enum IonSeries
{
    Off = 0,
    A = 2,
    B = 4,
    C = 8,
    X = 16,
    Y = 32,
    Z = 64,
    ZRadical = 128,
    Immonium = 256,
    All = A | B | C | X | Y | Z | ZRadical | Immonium,
}

/// <summary>One cell of the fragment table: an m/z, bold when the spectrum has a peak there.</summary>
internal sealed record FragmentCell(string Text, bool Matched);

internal sealed record FragmentTable(IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<FragmentCell>> Rows)
{
    public static readonly FragmentTable Empty = new(Array.Empty<string>(), Array.Empty<IReadOnlyList<FragmentCell>>());
}

/// <summary>
/// Labels the fragment ions of a peptide on a spectrum: a colored stick and label on each matched
/// peak, optionally dotted sticks where a fragment has no peak, fragmentation ladders along the top,
/// a fragmentation summary, a mass error table and a fragment table.
/// </summary>
internal sealed class PeptideFragmentationAnnotation : ObservableObject
{
    private static readonly Dictionary<CVID, IonSeries> s_ionSeriesByDissociationMethod = new()
    {
        { CVID.MS_collision_induced_dissociation, IonSeries.B | IonSeries.Y },
        { CVID.MS_beam_type_collision_induced_dissociation, IonSeries.B | IonSeries.Y | IonSeries.Immonium }, // HCD
        { CVID.MS_trap_type_collision_induced_dissociation, IonSeries.B | IonSeries.Y },
        { CVID.MS_higher_energy_beam_type_collision_induced_dissociation, IonSeries.B | IonSeries.Y | IonSeries.Immonium }, // TOF-TOF
        { CVID.MS_electron_transfer_dissociation, IonSeries.C | IonSeries.ZRadical },
        { CVID.MS_electron_capture_dissociation, IonSeries.C | IonSeries.Z },
    };

    // The most specific analyzer types first: a special kind of TOF or ion trap matches before its parent.
    private static readonly (CVID Analyzer, MZTolerance Tolerance)[] s_toleranceByAnalyzer =
    {
        (CVID.MS_ion_trap, new MZTolerance(0.5)),
        (CVID.MS_quadrupole, new MZTolerance(0.5)),
        (CVID.MS_FT_ICR, new MZTolerance(10, MZToleranceUnits.Ppm)),
        (CVID.MS_orbitrap, new MZTolerance(15, MZToleranceUnits.Ppm)),
        (CVID.MS_TOF, new MZTolerance(25, MZToleranceUnits.Ppm)),
    };

    private static readonly Dictionary<char, double> s_immoniumMassByResidue = CreateImmoniumMasses();

    private string _sequence = "PEPTIDE";
    private int _minCharge = 1;
    private int _maxCharge = 1;
    private string _toleranceText = string.Empty;
    private int _toleranceUnitIndex;
    private bool _averagePrecursorMass;
    private bool _averageFragmentMass;
    private bool _autoSeries = true;
    private IonSeries _series;
    private bool _showLadders = true;
    private bool _showMisses;
    private bool _showLabels = true;
    private bool _showTable;
    private bool _showSummary;
    private bool _enabled = true;

    public bool Enabled { get => _enabled; set => SetProperty(ref _enabled, value); }

    public string Name => "Peptide Fragmentation (" + _sequence + ")";

    public string Sequence
    {
        get => _sequence;
        set
        {
            if (SetProperty(ref _sequence, value ?? string.Empty))
                OnPropertyChanged(nameof(Name));
        }
    }

    public int MinCharge
    {
        get => _minCharge;
        set
        {
            SetProperty(ref _minCharge, Math.Max(1, value));
            if (_maxCharge < _minCharge)
                MaxCharge = _minCharge;
        }
    }

    public int MaxCharge
    {
        get => _maxCharge;
        set
        {
            SetProperty(ref _maxCharge, Math.Max(1, value));
            if (_minCharge > _maxCharge)
                MinCharge = _maxCharge;
        }
    }

    /// <summary>The match tolerance as typed; empty chooses one from the mass analyzer.</summary>
    public string ToleranceText { get => _toleranceText; set => SetProperty(ref _toleranceText, value?.Trim() ?? string.Empty); }

    /// <summary>0 for m/z, 1 for ppm.</summary>
    public int ToleranceUnitIndex { get => _toleranceUnitIndex; set => SetProperty(ref _toleranceUnitIndex, Math.Clamp(value, 0, 1)); }

    public int PrecursorMassTypeIndex { get => _averagePrecursorMass ? 1 : 0; set => SetProperty(ref _averagePrecursorMass, value == 1); }
    public int FragmentMassTypeIndex { get => _averageFragmentMass ? 1 : 0; set => SetProperty(ref _averageFragmentMass, value == 1); }

    /// <summary>Adds the series the dissociation method produces (CID b/y, ETD c/z•...) to those checked.</summary>
    public bool AutoSeries { get => _autoSeries; set => SetProperty(ref _autoSeries, value); }

    public bool SeriesA { get => Has(IonSeries.A); set => SetSeries(IonSeries.A, value); }
    public bool SeriesB { get => Has(IonSeries.B); set => SetSeries(IonSeries.B, value); }
    public bool SeriesC { get => Has(IonSeries.C); set => SetSeries(IonSeries.C, value); }
    public bool SeriesX { get => Has(IonSeries.X); set => SetSeries(IonSeries.X, value); }
    public bool SeriesY { get => Has(IonSeries.Y); set => SetSeries(IonSeries.Y, value); }
    public bool SeriesZ { get => Has(IonSeries.Z); set => SetSeries(IonSeries.Z, value); }
    public bool SeriesZRadical { get => Has(IonSeries.ZRadical); set => SetSeries(IonSeries.ZRadical, value); }
    public bool SeriesImmonium { get => Has(IonSeries.Immonium); set => SetSeries(IonSeries.Immonium, value); }

    public bool ShowLadders
    {
        get => _showLadders;
        set
        {
            if (SetProperty(ref _showLadders, value) && value)
                KeepOneSeriesPerTerminus();
        }
    }

    public bool ShowMisses { get => _showMisses; set => SetProperty(ref _showMisses, value); }
    public bool ShowLabels { get => _showLabels; set => SetProperty(ref _showLabels, value); }
    public bool ShowTable { get => _showTable; set => SetProperty(ref _showTable, value); }

    public bool ShowSummary
    {
        get => _showSummary;
        set
        {
            if (SetProperty(ref _showSummary, value) && value)
                KeepOneSeriesPerTerminus();
        }
    }

    /// <summary>The mass lines for the spectrum last annotated: calculated, observed and the error.</summary>
    /// <remarks>Written while the graph is read, off the UI thread, so no change is announced: read it once the graph has loaded.</remarks>
    public IReadOnlyList<string> PeptideInfo { get; private set; } = Array.Empty<string>();

    /// <summary>The fragment m/z table for the spectrum last annotated, when <see cref="ShowTable"/>.</summary>
    /// <remarks>Written off the UI thread, like <see cref="PeptideInfo"/>.</remarks>
    public FragmentTable FragmentTable { get; private set; } = FragmentTable.Empty;

    public override string ToString() => Name;

    private bool Has(IonSeries series) => (_series & series) == series;

    private static readonly IonSeries[] s_nTerminal = { IonSeries.A, IonSeries.B, IonSeries.C };
    private static readonly IonSeries[] s_cTerminal = { IonSeries.X, IonSeries.Y, IonSeries.Z, IonSeries.ZRadical };

    private void SetSeries(IonSeries series, bool on)
    {
        var updated = on ? _series | series : _series & ~series;
        // A ladder or summary shows one series per terminus, so with either shown the series of a
        // terminus act like radio buttons.
        if (on && (_showLadders || _showSummary))
        {
            foreach (var group in new[] { s_nTerminal, s_cTerminal })
            {
                if (group.Contains(series))
                {
                    foreach (var other in group.Where(o => o != series))
                        updated &= ~other;
                }
            }
        }
        SetAllSeries(updated);
    }

    private void KeepOneSeriesPerTerminus()
    {
        var updated = _series;
        foreach (var group in new[] { s_nTerminal, s_cTerminal })
        {
            bool kept = false;
            foreach (var series in group)
            {
                if ((updated & series) == 0)
                    continue;
                if (kept)
                    updated &= ~series;
                kept = true;
            }
        }
        SetAllSeries(updated);
    }

    private void SetAllSeries(IonSeries series)
    {
        if (_series == series)
            return;
        _series = series;
        foreach (var name in new[] { nameof(SeriesA), nameof(SeriesB), nameof(SeriesC), nameof(SeriesX), nameof(SeriesY), nameof(SeriesZ), nameof(SeriesZRadical), nameof(SeriesImmonium) })
            OnPropertyChanged(name);
    }

    /// <summary>
    /// Parses the command line's "pfr SEQUENCE MINCHARGE MAXCHARGE SERIES" (series comma-separated
    /// from a, b, c, x, y, z, z*), or returns null for any other annotation.
    /// </summary>
    public static PeptideFragmentationAnnotation? FromArgument(string arg)
    {
        var parts = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts[0] != "pfr")
            return null;
        if (parts.Length != 5)
            throw new ArgumentException("peptide fragmentation annotation requires 4 arguments: <sequence> <minCharge> <maxCharge> <comma-delimited set of ion series>");

        int minCharge = Math.Max(1, int.Parse(parts[2], CultureInfo.InvariantCulture));
        var annotation = new PeptideFragmentationAnnotation
        {
            AutoSeries = false,
            ShowLadders = false,
            Sequence = parts[1],
            MinCharge = minCharge,
            MaxCharge = Math.Max(minCharge, int.Parse(parts[3], CultureInfo.InvariantCulture)),
        };
        var series = IonSeries.Off;
        foreach (var name in parts[4].Split(','))
        {
            series |= name switch
            {
                "a" => IonSeries.A,
                "b" => IonSeries.B,
                "c" => IonSeries.C,
                "x" => IonSeries.X,
                "y" => IonSeries.Y,
                "z" => IonSeries.Z,
                "z*" => IonSeries.ZRadical,
                _ => IonSeries.Off,
            };
        }
        annotation.SetAllSeries(series);
        annotation.ShowLadders = true;
        return annotation;
    }

    private static Dictionary<char, double> CreateImmoniumMasses()
    {
        var masses = new Dictionary<char, double>();
        var immoniumMod = new Formula("C-1O-1H1");
        foreach (AminoAcid aa in Enum.GetValues<AminoAcid>())
        {
            var record = AminoAcidInfo.Record(aa);
            masses[record.Symbol] = (record.ResidueFormula + immoniumMod).MonoisotopicMass;
        }
        return masses;
    }

    private static Color SeriesColor(string series) => series switch
    {
        "a" => Colors.YellowGreen,
        "x" => Colors.Green,
        "b" => Colors.BlueViolet,
        "y" => Colors.Blue,
        "c" => Colors.Orange,
        "z" => Colors.OrangeRed,
        "z*" => Colors.Crimson,
        _ => series.StartsWith("immonium", StringComparison.Ordinal) ? Colors.Black : Colors.Gray,
    };

    private static double SeriesOffset(string series) => series switch
    {
        "x" => 0.12,
        "b" => 0.14,
        "y" => 0.16,
        "c" => 0.18,
        "z" => 0.2,
        "z*" => 0.4,
        _ => 0.1,
    };

    private static Color Faded(Color color) => Color.FromArgb(115, color.R, color.G, color.B);

    /// <summary>
    /// Draws the annotation for <paramref name="spectrum"/>, whose points are <paramref name="points"/>
    /// (sorted by m/z), and updates <see cref="PeptideInfo"/> and <see cref="FragmentTable"/>.
    /// </summary>
    public void Annotate(Spectrum spectrum, PlotPoints points, List<GraphAnnotation> output)
    {
        if (!Enabled)
            return;

        Peptide peptide;
        try
        {
            peptide = new Peptide(_sequence, ModificationParsing.Auto, ModificationDelimiter.Brackets);
        }
        catch (Exception e) when (e is ArgumentException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            PeptideInfo = new[] { "Invalid peptide: " + e.Message };
            FragmentTable = FragmentTable.Empty;
            return;
        }

        var context = new AnnotationContext(points, ChooseTolerance(spectrum), output, _showMisses, _showLabels);
        var series = EffectiveSeries(spectrum);
        bool Shows(IonSeries s) => (series & s) == s;

        string sequence = peptide.Sequence;
        var fragmentation = peptide.Fragmentation(!_averageFragmentMass, true);
        for (int i = 1; i <= sequence.Length; ++i)
        {
            if (Shows(IonSeries.Immonium) && s_immoniumMassByResidue.TryGetValue(sequence[i - 1], out double immonium))
                context.AddFragment("immonium-" + sequence[i - 1], 0, 1, immonium);

            for (int charge = _minCharge; charge <= _maxCharge; ++charge)
            {
                if (Shows(IonSeries.A)) context.AddFragment("a", i, charge, fragmentation.A(i, charge));
                if (Shows(IonSeries.B)) context.AddFragment("b", i, charge, fragmentation.B(i, charge));
                if (Shows(IonSeries.Y)) context.AddFragment("y", i, charge, fragmentation.Y(i, charge));
                if (Shows(IonSeries.Z)) context.AddFragment("z", i, charge, fragmentation.Z(i, charge));
                if (Shows(IonSeries.ZRadical)) context.AddFragment("z*", i, charge, fragmentation.ZRadical(i, charge));
                if (i < sequence.Length)
                {
                    if (Shows(IonSeries.C)) context.AddFragment("c", i, charge, fragmentation.C(i, charge));
                    if (Shows(IonSeries.X)) context.AddFragment("x", i, charge, fragmentation.X(i, charge));
                }
            }
        }

        int nSeries = s_nTerminal.Count(Shows);
        int cSeries = s_cTerminal.Count(Shows);
        if (_showLadders && nSeries < 2 && cSeries < 2 || _showSummary)
        {
            string top = Shows(IonSeries.A) ? "a" : Shows(IonSeries.B) ? "b" : Shows(IonSeries.C) ? "c" : string.Empty;
            string bottom = Shows(IonSeries.X) ? "x" : Shows(IonSeries.Y) ? "y" : Shows(IonSeries.Z) ? "z" : Shows(IonSeries.ZRadical) ? "z*" : string.Empty;
            if (_showLadders && nSeries < 2 && cSeries < 2)
                context.AddLadders(peptide, fragmentation, _minCharge, top, bottom);
            if (_showSummary)
                context.AddSummary(peptide, fragmentation, _minCharge, top, bottom);
        }

        PeptideInfo = DescribeMasses(spectrum, peptide);
        FragmentTable = _showTable ? CreateFragmentTable(fragmentation, sequence, series, context) : FragmentTable.Empty;
    }

    private IonSeries EffectiveSeries(Spectrum spectrum)
    {
        var series = _series;
        if (!_autoSeries)
            return series;
        foreach (var precursor in spectrum.Precursors)
        {
            foreach (var method in precursor.Activation.Params.CvParamChildren(CVID.MS_dissociation_method))
                series |= s_ionSeriesByDissociationMethod.TryGetValue(method.Cvid, out var methodSeries) ? methodSeries : IonSeries.All;
        }
        return series;
    }

    /// <summary>The typed tolerance, or else the widest the spectrum's mass analyzers call for (ppm over m/z).</summary>
    private MZTolerance ChooseTolerance(Spectrum spectrum)
    {
        if (double.TryParse(_toleranceText, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) && value > 0)
            return new MZTolerance(value, _toleranceUnitIndex == 1 ? MZToleranceUnits.Ppm : MZToleranceUnits.Mz);

        var widest = new MZTolerance(0.5);
        foreach (var scan in spectrum.ScanList.Scans.Where(o => o.InstrumentConfiguration != null))
        {
            // The last analyzer of the instrument configuration is taken to set the resolution.
            var analyzers = scan.InstrumentConfiguration!.ComponentList.Where(o => o.Type == ComponentType.Analyzer).ToList();
            if (analyzers.Count == 0)
                continue;
            var analyzer = analyzers[^1].CvParamChild(CVID.MS_mass_analyzer_type);
            if (analyzer.Cvid == CVID.CVID_Unknown)
                continue;
            foreach (var (type, tolerance) in s_toleranceByAnalyzer)
            {
                if (!CvLookup.CvIsA(analyzer.Cvid, type))
                    continue;
                if (widest.Units == tolerance.Units ? widest.Value < tolerance.Value : tolerance.Units == MZToleranceUnits.Ppm)
                    widest = tolerance;
                break;
            }
        }
        return widest;
    }

    private string[] DescribeMasses(Spectrum spectrum, Peptide peptide)
    {
        var culture = CultureInfo.CurrentCulture;
        if (spectrum.Precursors.Count > 0 && spectrum.Precursors[0].SelectedIons.Count > 0 &&
            spectrum.Precursors[0].SelectedIons[0].Params.HasCVParam(CVID.MS_selected_ion_m_z) &&
            spectrum.Precursors[0].SelectedIons[0].Params.HasCVParam(CVID.MS_charge_state))
        {
            var ion = spectrum.Precursors[0].SelectedIons[0].Params;
            double selectedMz = ion.CvParam(CVID.MS_selected_ion_m_z).ValueAs<double>();
            int charge = ion.CvParam(CVID.MS_charge_state).ValueAs<int>();
            double calculated = (_averagePrecursorMass ? peptide.MolecularWeight(charge) : peptide.MonoisotopicMass(charge)) * charge;
            double observed = selectedMz * charge;
            return new[]
            {
                string.Format(culture, "Calculated mass: {0:F4}", calculated),
                string.Format(culture, "Observed mass: {0:F4}", observed),
                string.Format(culture, "Mass error (daltons): {0:F4}", observed - calculated),
                string.Format(culture, "Mass error (ppm): {0:F4}", (observed - calculated) / calculated * 1e6),
            };
        }
        return new[] { string.Format(culture, "Calculated neutral mass: {0:F4}", _averagePrecursorMass ? peptide.MolecularWeight() : peptide.MonoisotopicMass()) };
    }

    private FragmentTable CreateFragmentTable(Fragmentation fragmentation, string sequence, IonSeries series, AnnotationContext context)
    {
        bool Shows(IonSeries s) => (series & s) == s;
        var headers = new List<string>();
        void AddHeaders(IonSeries s, string name)
        {
            if (!Shows(s))
                return;
            for (int charge = _minCharge; charge <= _maxCharge; ++charge)
                headers.Add(name + (charge > 1 ? "(+" + charge.ToString(CultureInfo.CurrentCulture) + ")" : string.Empty));
        }
        AddHeaders(IonSeries.A, "a");
        AddHeaders(IonSeries.B, "b");
        AddHeaders(IonSeries.C, "c");
        headers.Add(string.Empty);
        headers.Add(string.Empty);
        headers.Add(string.Empty);
        AddHeaders(IonSeries.X, "x");
        AddHeaders(IonSeries.Y, "y");
        AddHeaders(IonSeries.Z, "z");
        AddHeaders(IonSeries.ZRadical, "z*");

        var rows = new List<IReadOnlyList<FragmentCell>>();
        int length = sequence.Length;
        for (int i = 1; i <= length; ++i)
        {
            int cLength = length - i + 1;
            var cells = new List<FragmentCell>();
            void AddMz(IonSeries s, bool present, Func<int, double> mz)
            {
                if (!Shows(s))
                    return;
                for (int charge = _minCharge; charge <= _maxCharge; ++charge)
                {
                    if (!present)
                    {
                        cells.Add(new FragmentCell(string.Empty, false));
                        continue;
                    }
                    double value = mz(charge);
                    cells.Add(new FragmentCell(value.ToString("F3", CultureInfo.CurrentCulture), context.FindPoint(value) >= 0));
                }
            }
            AddMz(IonSeries.A, true, z => fragmentation.A(i, z));
            AddMz(IonSeries.B, true, z => fragmentation.B(i, z));
            AddMz(IonSeries.C, i < length, z => fragmentation.C(i, z));
            cells.Add(new FragmentCell(i.ToString(CultureInfo.CurrentCulture), false));
            cells.Add(new FragmentCell(sequence[i - 1].ToString(), false));
            cells.Add(new FragmentCell(cLength.ToString(CultureInfo.CurrentCulture), false));
            AddMz(IonSeries.X, i > 1, z => fragmentation.X(cLength, z));
            AddMz(IonSeries.Y, true, z => fragmentation.Y(cLength, z));
            AddMz(IonSeries.Z, true, z => fragmentation.Z(cLength, z));
            AddMz(IonSeries.ZRadical, true, z => fragmentation.ZRadical(cLength, z));
            rows.Add(cells);
        }
        return new FragmentTable(headers, rows);
    }

    /// <summary>The state of one annotation pass: the points matched against and the output being built.</summary>
    private sealed class AnnotationContext
    {
        private readonly PlotPoints _points;
        private readonly MZTolerance _tolerance;
        private readonly List<GraphAnnotation> _output;
        private readonly bool _showMisses;
        private readonly bool _showLabels;
        private readonly HashSet<double> _stickMzs = new();

        public AnnotationContext(PlotPoints points, MZTolerance tolerance, List<GraphAnnotation> output, bool showMisses, bool showLabels)
        {
            _points = points;
            _tolerance = tolerance;
            _output = output;
            _showMisses = showMisses;
            _showLabels = showLabels;
        }

        /// <summary>The index of the first point within tolerance of <paramref name="mz"/>, or -1.</summary>
        public int FindPoint(double mz)
        {
            double lowest = mz - _tolerance;
            double highest = mz + _tolerance;
            int index = _points.LowerBound(lowest);
            return index < _points.Count && _points.X[index] <= highest ? index : -1;
        }

        public void AddFragment(string series, int length, int charge, double mz)
        {
            string label = series + (length > 0 ? length.ToString(CultureInfo.CurrentCulture) : string.Empty) +
                           (charge > 1 ? "+" + charge.ToString(CultureInfo.CurrentCulture) : string.Empty);
            var color = SeriesColor(series);
            double offset = SeriesOffset(series);

            int index = FindPoint(mz);
            if (index < 0)
            {
                // No peak: a faded dotted stick says where the fragment would be.
                if (!_showMisses || !_stickMzs.Add(mz))
                    return;
                color = Faded(color);
                _output.Add(new GraphLine(mz, offset, mz, 1, CoordinateFrame.XDataYFraction, color, 2, LineDash.Dot));
                if (_showLabels)
                    _output.Add(new GraphText(label, mz, offset, CoordinateFrame.XDataYFraction, color, 12) { ClipToPlot = false });
                return;
            }

            double pointX = _points.X[index];
            double pointY = _points.Y[index];
            if (_stickMzs.Add(mz))
                _output.Add(new GraphLine(mz, pointY, mz, 0, CoordinateFrame.Data, color, 2));
            if (!_showLabels)
                return;

            // Several fragments on one peak share a label, newest on top.
            for (int i = 0; i < _output.Count; ++i)
            {
                if (_output[i] is GraphText { Frame: CoordinateFrame.Data } text && Math.Abs(text.X - pointX) < 1e-4)
                {
                    if (!text.Text.Split('\n').Contains(label))
                        _output[i] = text with { Text = label + "\n" + text.Text };
                    return;
                }
            }
            _output.Add(new GraphText(label, pointX, pointY, CoordinateFrame.Data, color, 12) { ClipToPlot = false });
        }

        private bool HasEvidence(double leftMz, double rightMz) => FindPoint(leftMz) >= 0 && FindPoint(rightMz) >= 0;

        private static string ResidueLabel(Peptide peptide, int offset)
        {
            var label = peptide.Sequence[offset].ToString();
            // TryGetValue: the map's indexer adds an empty entry for a missing offset.
            double delta = peptide.Modifications.TryGetValue(offset, out var mods) ? mods.MonoisotopicDeltaMass : 0;
            if (delta > 0)
                label += "+" + Math.Round(delta).ToString(CultureInfo.CurrentCulture);
            else if (delta < 0)
                label += Math.Round(delta).ToString(CultureInfo.CurrentCulture);
            return label;
        }

        private static double NTerminal(Fragmentation fragmentation, string series, int i, int length, int charge) => series switch
        {
            "a" => fragmentation.A(i, charge),
            "b" => fragmentation.B(i, charge),
            "c" when i < length => fragmentation.C(i, charge),
            _ => 0,
        };

        private static double CTerminal(Fragmentation fragmentation, string series, int i, int length, int charge) => series switch
        {
            "x" when i < length => fragmentation.X(i, charge),
            "y" => fragmentation.Y(i, charge),
            "z" => fragmentation.Z(i, charge),
            "z*" => fragmentation.ZRadical(i, charge),
            _ => 0,
        };

        /// <summary>The sequence spelled out along the top between fragment m/z values, one line per terminus.</summary>
        public void AddLadders(Peptide peptide, Fragmentation fragmentation, int charge, string top, string bottom)
        {
            string sequence = peptide.Sequence;
            const double topOffset = 0.025;
            double bottomOffset = top.Length == 0 ? topOffset : 0.1;
            double topLeft = 0, bottomLeft = 0;
            for (int i = 1; i <= sequence.Length; ++i)
            {
                double right = NTerminal(fragmentation, top, i, sequence.Length, charge);
                if (right > 0 && topLeft != right)
                {
                    AddLadderStep(SeriesColor(top), topLeft, right, topOffset, ResidueLabel(peptide, i - 1));
                    topLeft = right;
                }

                right = CTerminal(fragmentation, bottom, i, sequence.Length, charge);
                if (right > 0 && bottomLeft != right)
                {
                    AddLadderStep(SeriesColor(bottom), bottomLeft, right, bottomOffset, ResidueLabel(peptide, sequence.Length - i));
                    bottomLeft = right;
                }
            }
        }

        private void AddLadderStep(Color color, double left, double right, double offset, string residue)
        {
            // Dashed and faded unless peaks support both ends of the residue.
            bool evidence = HasEvidence(left, right);
            _output.Add(new GraphLine(left, offset, right, offset, CoordinateFrame.XDataYFraction, evidence ? color : Faded(color), 2,
                                      evidence ? LineDash.Solid : LineDash.Dash) { BehindData = true });
            _output.Add(new GraphLine(right, offset - 0.015, right, offset + 0.015, CoordinateFrame.XDataYFraction, color, 2));
            _output.Add(new GraphText(residue, (left + right) / 2, offset, CoordinateFrame.XDataYFraction, Colors.Black, 13, true,
                                      TextAnchorX.Center, TextAnchorY.Center, true));
        }

        /// <summary>The sequence written once, with a hook over or under each residue whose fragment has a peak.</summary>
        public void AddSummary(Peptide peptide, Fragmentation fragmentation, int charge, string top, string bottom)
        {
            string sequence = peptide.Sequence;
            const double offset = 0.2;
            double residueWidth = 0.5 / sequence.Length;
            double topLeft = 0.025;
            double bottomRight = topLeft + 0.5 - residueWidth;
            double tick = residueWidth / 2;
            var topColor = SeriesColor(top);
            var bottomColor = SeriesColor(bottom);
            for (int i = 1; i <= sequence.Length; ++i)
            {
                double topMz = NTerminal(fragmentation, top, i, sequence.Length, charge);
                double bottomMz = CTerminal(fragmentation, bottom, i, sequence.Length, charge);
                if (top.Length == 0 || bottom.Length == 0)
                    break;
                bool topMatch = topMz > 0 && FindPoint(topMz) >= 0;
                bool bottomMatch = bottomMz > 0 && FindPoint(bottomMz) >= 0;

                _output.Add(new GraphText(ResidueLabel(peptide, i - 1), topLeft, offset, CoordinateFrame.Fraction, Colors.Black, 13, true,
                                          TextAnchorX.Center, TextAnchorY.Center, true) { ClipToPlot = false });
                if (topMatch)
                {
                    _output.Add(new GraphLine(topLeft + tick, offset - 0.05, topLeft + tick, offset, CoordinateFrame.Fraction, topColor, 2));
                    _output.Add(new GraphLine(topLeft, offset - 0.08, topLeft + tick, offset - 0.05, CoordinateFrame.Fraction, topColor, 2));
                }
                if (bottomMatch)
                {
                    _output.Add(new GraphLine(bottomRight + tick, offset, bottomRight + tick, offset + 0.05, CoordinateFrame.Fraction, bottomColor, 2));
                    _output.Add(new GraphLine(bottomRight + tick, offset + 0.05, bottomRight + 2 * tick, offset + 0.08, CoordinateFrame.Fraction, bottomColor, 2));
                }
                topLeft += residueWidth;
                bottomRight -= residueWidth;
            }
        }
    }
}
