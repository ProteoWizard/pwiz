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

using System.Globalization;
using Pwiz.Gui;

namespace MSConvertGUI;

/// <summary>
/// The settings of one kind of filter in the main window's filter box, and how they become rows
/// of the filter list. Each subclass is the model behind one filter panel.
/// </summary>
internal abstract class FilterEditor : ObservableObject
{
    /// <summary>The name in the filter type list.</summary>
    public abstract string DisplayName { get; }

    /// <summary>Adds (or, for filters that may appear once, updates) the rows these settings make.
    /// Settings that are incomplete add nothing.</summary>
    public abstract void AddTo(IList<FilterEntry> filters);

    public override string ToString() => DisplayName;

    protected static bool IsSet(string? text) => !string.IsNullOrEmpty(text);

    protected static string Lower(bool value) => value ? "true" : "false";

    /// <summary>The editor for every filter type, in the order the filter box lists them.</summary>
    public static IReadOnlyList<FilterEditor> CreateAll() => new FilterEditor[]
    {
        new ChargeStatePredictorEditor(),
        new DemultiplexEditor(),
        new DiaUmpireEditor(),
        new EtdPeakFilterEditor(),
        new LockmassRefinerEditor(),
        new PeakPickingEditor(),
        new ScanSummingEditor(),
        new SubsetEditor(),
        new ThresholdEditor(),
        new WatersDdaProcessingEditor(),
        new ZeroSamplesEditor(),
    };
}

internal sealed class PeakPickingEditor : FilterEditor
{
    public static IReadOnlyList<string> Algorithms { get; } = new[]
    {
        "Vendor (does not work for UNIFI, and it MUST be the first filter!)",
        "CWT (continuous wavelet transform; works for any profile data)",
    };

    private int _algorithmIndex;
    private string _msLevelLow = "1";
    private string _msLevelHigh = string.Empty;
    private string _minSnr = "0.1";
    private string _minPeakSpacing = "0.1";

    public override string DisplayName => "Peak Picking";

    public int AlgorithmIndex
    {
        get => _algorithmIndex;
        set
        {
            if (SetProperty(ref _algorithmIndex, value))
                OnPropertyChanged(nameof(IsCwt));
        }
    }

    /// <summary>SNR and peak spacing are CWT parameters; vendor peak picking has none.</summary>
    public bool IsCwt => AlgorithmIndex == 1;

    public string MsLevelLow { get => _msLevelLow; set => SetProperty(ref _msLevelLow, value); }
    public string MsLevelHigh { get => _msLevelHigh; set => SetProperty(ref _msLevelHigh, value); }
    public string MinSnr { get => _minSnr; set => SetProperty(ref _minSnr, value); }
    public string MinPeakSpacing { get => _minPeakSpacing; set => SetProperty(ref _minPeakSpacing, value); }

    public override void AddTo(IList<FilterEntry> filters)
    {
        if (!IsSet(MsLevelLow) && !IsSet(MsLevelHigh))
            return;
        string method = IsCwt ? "cwt" : "vendor";
        string cwtArgs = IsCwt ? string.Format(CultureInfo.InvariantCulture, "snr={0} peakSpace={1} ", MinSnr, MinPeakSpacing) : string.Empty;
        filters.Add(new FilterEntry("peakPicking", string.Format(CultureInfo.InvariantCulture, "{0} {1}msLevel={2}-{3}", method, cwtArgs, MsLevelLow, MsLevelHigh)));
    }
}

internal sealed class DemultiplexEditor : FilterEditor
{
    public static IReadOnlyList<string> Types { get; } = new[] { "Overlap Only", "MSX (Overlap and Non-Overlap)" };
    public static IReadOnlyList<string> MassErrorUnits { get; } = new[] { "ppm", "Da" };

    private int _typeIndex;
    private string _massError = "10.0";
    private int _massErrorUnitIndex;
    private bool _removeNonOverlappingEdges;
    private string _solveThreads = "1";

    public override string DisplayName => "Demultiplex";

    public int TypeIndex { get => _typeIndex; set => SetProperty(ref _typeIndex, value); }
    public string MassError { get => _massError; set => SetProperty(ref _massError, value); }
    public int MassErrorUnitIndex { get => _massErrorUnitIndex; set => SetProperty(ref _massErrorUnitIndex, value); }
    public bool RemoveNonOverlappingEdges { get => _removeNonOverlappingEdges; set => SetProperty(ref _removeNonOverlappingEdges, value); }
    public string SolveThreads { get => _solveThreads; set => SetProperty(ref _solveThreads, value); }

    public override void AddTo(IList<FilterEntry> filters)
    {
        string args = string.Empty;
        if (TypeIndex == 0)
            args += " optimization=overlap_only";
        if (IsSet(MassError))
            args += string.Format(CultureInfo.InvariantCulture, " massError={0}{1}", MassError, MassErrorUnits[MassErrorUnitIndex]);
        if (RemoveNonOverlappingEdges)
            args += " removeNonOverlappingEdges=true";
        // The filter validates it, as it does the mass error.
        string solveThreads = SolveThreads.Trim();
        if (IsSet(solveThreads) && solveThreads != "1")
            args += " solveThreads=" + solveThreads;
        filters.Add(new FilterEntry("demultiplex", args.Trim()));
    }
}

internal sealed class ZeroSamplesEditor : FilterEditor
{
    private bool _addMissing;
    private string _flankCount = "5";
    private string _msLevelLow = string.Empty;
    private string _msLevelHigh = string.Empty;

    public override string DisplayName => "Zero Samples";

    public bool AddMissing
    {
        get => _addMissing;
        set
        {
            if (SetProperty(ref _addMissing, value))
                OnPropertyChanged(nameof(RemoveExtra));
        }
    }

    public bool RemoveExtra
    {
        get => !_addMissing;
        set => AddMissing = !value;
    }

    public string FlankCount { get => _flankCount; set => SetProperty(ref _flankCount, value); }
    public string MsLevelLow { get => _msLevelLow; set => SetProperty(ref _msLevelLow, value); }
    public string MsLevelHigh { get => _msLevelHigh; set => SetProperty(ref _msLevelHigh, value); }

    public override void AddTo(IList<FilterEntry> filters)
    {
        string args = AddMissing ? "addMissing" : "removeExtra";
        if (AddMissing && IsSet(FlankCount))
            args += "=" + FlankCount;
        if (IsSet(MsLevelLow) || IsSet(MsLevelHigh))
            args += string.Format(CultureInfo.InvariantCulture, " {0}-{1}", MsLevelLow, MsLevelHigh);
        else // no MS levels means all MS levels
            args += " 1-";
        filters.Add(new FilterEntry("zeroSamples", args));
    }
}

internal sealed class DiaUmpireEditor : FilterEditor
{
    private string _paramsFile = string.Empty;

    public override string DisplayName => "DIA-Umpire";

    public string ParamsFile { get => _paramsFile; set => SetProperty(ref _paramsFile, value); }

    public override void AddTo(IList<FilterEntry> filters)
    {
        filters.Add(new FilterEntry("diaUmpire", "params=" + ParamsFile));
    }
}

internal sealed class EtdPeakFilterEditor : FilterEditor
{
    private bool _removePrecursor = true;
    private bool _removeChargeReduced = true;
    private bool _removeNeutralLoss = true;
    private bool _blanketRemoval;

    public override string DisplayName => "ETD Peak Filter";

    public bool RemovePrecursor { get => _removePrecursor; set => SetProperty(ref _removePrecursor, value); }
    public bool RemoveChargeReduced { get => _removeChargeReduced; set => SetProperty(ref _removeChargeReduced, value); }
    public bool RemoveNeutralLoss { get => _removeNeutralLoss; set => SetProperty(ref _removeNeutralLoss, value); }
    public bool BlanketRemoval { get => _blanketRemoval; set => SetProperty(ref _blanketRemoval, value); }

    public override void AddTo(IList<FilterEntry> filters)
    {
        // With every box checked the filter's defaults apply, which need no arguments.
        string args = RemovePrecursor && RemoveChargeReduced && RemoveNeutralLoss && BlanketRemoval
            ? string.Empty
            : string.Join(" ", Lower(RemovePrecursor), Lower(RemoveChargeReduced), Lower(RemoveNeutralLoss), Lower(BlanketRemoval));
        filters.Add(new FilterEntry("ETDFilter", args));
    }
}

internal sealed class ChargeStatePredictorEditor : FilterEditor
{
    private bool _overrideExistingCharge;
    private string _maxMultipleCharge = "3";
    private string _minMultipleCharge = "2";
    private decimal _singleChargeFractionTic = 0.9m;

    public override string DisplayName => "Charge State Predictor";

    public bool OverrideExistingCharge { get => _overrideExistingCharge; set => SetProperty(ref _overrideExistingCharge, value); }
    public string MaxMultipleCharge { get => _maxMultipleCharge; set => SetProperty(ref _maxMultipleCharge, value); }
    public string MinMultipleCharge { get => _minMultipleCharge; set => SetProperty(ref _minMultipleCharge, value); }
    public decimal SingleChargeFractionTic { get => _singleChargeFractionTic; set => SetProperty(ref _singleChargeFractionTic, value); }

    public override void AddTo(IList<FilterEntry> filters)
    {
        if (!IsSet(MinMultipleCharge) || !IsSet(MaxMultipleCharge))
            return;
        filters.Add(new FilterEntry("chargeStatePredictor", string.Format(CultureInfo.InvariantCulture,
            "overrideExistingCharge={0} maxMultipleCharge={1} minMultipleCharge={2} singleChargeFractionTIC={3}",
            Lower(OverrideExistingCharge), MaxMultipleCharge, MinMultipleCharge, SingleChargeFractionTic)));
    }
}

internal sealed class SubsetEditor : FilterEditor
{
    public const string Any = "Any";

    public static IReadOnlyList<string> ActivationTypes { get; } = new[]
    {
        Any, "BIRD", "CID", "ECD", "ETD", "ETD+SA", "HCD", "IRMPD", "PD", "PQD", "PSD", "SID", "SORI",
    };

    public static IReadOnlyList<string> AnalyzerTypes { get; } = new[] { Any, "FT", "IT", "orbi", "quad", "TOF" };

    public static IReadOnlyList<string> Polarities { get; } = new[] { Any, "Negative", "Positive" };

    private string _msLevelLow = string.Empty, _msLevelHigh = string.Empty;
    private string _scanNumberLow = string.Empty, _scanNumberHigh = string.Empty;
    private string _scanTimeLow = string.Empty, _scanTimeHigh = string.Empty;
    private string _scanEventLow = string.Empty, _scanEventHigh = string.Empty;
    private string _chargeStateLow = string.Empty, _chargeStateHigh = string.Empty;
    private string _arrayLengthLow = string.Empty, _arrayLengthHigh = string.Empty;
    private string _collisionEnergyLow = string.Empty, _collisionEnergyHigh = string.Empty;
    private bool _acceptNonCidMsnSpectra = true;
    private bool _acceptCidSpectraWithMissingCe;
    private string _activationType = Any;
    private string _analyzerType = Any;
    private string _polarity = Any;

    public override string DisplayName => "Subset";

    public string MsLevelLow { get => _msLevelLow; set => SetProperty(ref _msLevelLow, value); }
    public string MsLevelHigh { get => _msLevelHigh; set => SetProperty(ref _msLevelHigh, value); }
    public string ScanNumberLow { get => _scanNumberLow; set => SetProperty(ref _scanNumberLow, value); }
    public string ScanNumberHigh { get => _scanNumberHigh; set => SetProperty(ref _scanNumberHigh, value); }
    public string ScanTimeLow { get => _scanTimeLow; set => SetProperty(ref _scanTimeLow, value); }
    public string ScanTimeHigh { get => _scanTimeHigh; set => SetProperty(ref _scanTimeHigh, value); }
    public string ScanEventLow { get => _scanEventLow; set => SetProperty(ref _scanEventLow, value); }
    public string ScanEventHigh { get => _scanEventHigh; set => SetProperty(ref _scanEventHigh, value); }
    public string ChargeStateLow { get => _chargeStateLow; set => SetProperty(ref _chargeStateLow, value); }
    public string ChargeStateHigh { get => _chargeStateHigh; set => SetProperty(ref _chargeStateHigh, value); }
    public string ArrayLengthLow { get => _arrayLengthLow; set => SetProperty(ref _arrayLengthLow, value); }
    public string ArrayLengthHigh { get => _arrayLengthHigh; set => SetProperty(ref _arrayLengthHigh, value); }
    public string CollisionEnergyLow { get => _collisionEnergyLow; set => SetProperty(ref _collisionEnergyLow, value); }
    public string CollisionEnergyHigh { get => _collisionEnergyHigh; set => SetProperty(ref _collisionEnergyHigh, value); }
    public bool AcceptNonCidMsnSpectra { get => _acceptNonCidMsnSpectra; set => SetProperty(ref _acceptNonCidMsnSpectra, value); }
    public bool AcceptCidSpectraWithMissingCe { get => _acceptCidSpectraWithMissingCe; set => SetProperty(ref _acceptCidSpectraWithMissingCe, value); }
    public string ActivationType { get => _activationType; set => SetProperty(ref _activationType, value); }
    public string AnalyzerType { get => _analyzerType; set => SetProperty(ref _analyzerType, value); }
    public string Polarity { get => _polarity; set => SetProperty(ref _polarity, value); }

    public override void AddTo(IList<FilterEntry> filters)
    {
        // Each subset filter appears once: a second Add replaces the first one's arguments.
        void AddOrUpdate(string filter, string args)
        {
            var existing = filters.FirstOrDefault(f => f.Name == filter);
            if (existing != null)
                existing.Arguments = args;
            else
                filters.Add(new FilterEntry(filter, args));
        }

        static string Range(string low, string high) => low + "-" + high;

        if (IsSet(MsLevelLow) || IsSet(MsLevelHigh))
            AddOrUpdate("msLevel", Range(MsLevelLow, MsLevelHigh));
        if (IsSet(ScanNumberLow) || IsSet(ScanNumberHigh))
            AddOrUpdate("scanNumber", Range(ScanNumberLow, ScanNumberHigh));
        if (IsSet(ScanTimeLow) || IsSet(ScanTimeHigh))
            AddOrUpdate("scanTime", string.Format(CultureInfo.InvariantCulture, "[{0},{1}]",
                IsSet(ScanTimeLow) ? ScanTimeLow : "0", IsSet(ScanTimeHigh) ? ScanTimeHigh : "1e8"));
        if (IsSet(ScanEventLow) || IsSet(ScanEventHigh))
            AddOrUpdate("scanEvent", Range(ScanEventLow, ScanEventHigh));
        if (IsSet(ChargeStateLow) || IsSet(ChargeStateHigh))
            AddOrUpdate("chargeState", Range(ChargeStateLow, ChargeStateHigh));
        if (IsSet(ArrayLengthLow) || IsSet(ArrayLengthHigh))
            AddOrUpdate("defaultArrayLength", Range(ArrayLengthLow, ArrayLengthHigh));
        if (IsSet(CollisionEnergyLow) && IsSet(CollisionEnergyHigh))
            AddOrUpdate("collisionEnergy", string.Format(CultureInfo.InvariantCulture, "low={0} high={1} acceptNonCID={2} acceptMissingCE={3}",
                CollisionEnergyLow, CollisionEnergyHigh, Lower(AcceptNonCidMsnSpectra), Lower(AcceptCidSpectraWithMissingCe)));
        if (ActivationType != Any)
            AddOrUpdate("activation", ActivationType);
        if (AnalyzerType != Any)
            AddOrUpdate("analyzer", AnalyzerType);
        if (Polarity != Any)
            AddOrUpdate("polarity", Polarity.ToLowerInvariant());
    }
}

internal sealed class ThresholdEditor : FilterEditor
{
    /// <summary>Display name and filter argument of each threshold type.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> ThresholdTypes { get; } = new[]
    {
        new KeyValuePair<string, string>("Count", "count"),
        new KeyValuePair<string, string>("Count after ties", "count-after-ties"),
        new KeyValuePair<string, string>("Absolute intensity", "absolute"),
        new KeyValuePair<string, string>("Relative to BPI", "bpi-relative"),
        new KeyValuePair<string, string>("Relative to TIC", "tic-relative"),
        new KeyValuePair<string, string>("Fraction of TIC", "tic-cutoff"),
    };

    public static IReadOnlyList<string> ThresholdTypeNames { get; } = ThresholdTypes.Select(t => t.Key).ToArray();

    public static IReadOnlyList<string> Orientations { get; } = new[] { "Most intense", "Least intense" };

    private int _typeIndex;
    private int _orientationIndex;
    private string _value = "100";

    public override string DisplayName => "Threshold Peak Filter";

    public int TypeIndex { get => _typeIndex; set => SetProperty(ref _typeIndex, value); }
    public int OrientationIndex { get => _orientationIndex; set => SetProperty(ref _orientationIndex, value); }
    public string Value { get => _value; set => SetProperty(ref _value, value); }

    public override void AddTo(IList<FilterEntry> filters)
    {
        string type = ThresholdTypes[TypeIndex].Value;
        // "Most intense" -> "most-intense"
        string orientation = Orientations[OrientationIndex].ToLowerInvariant().Replace(' ', '-');
        filters.Add(new FilterEntry("threshold", string.Join(" ", type, Value, orientation)));
    }
}

internal sealed class LockmassRefinerEditor : FilterEditor
{
    private string _mz = string.Empty;
    private string _tolerance = "0.1";

    public override string DisplayName => "Lockmass Refiner";

    public string Mz { get => _mz; set => SetProperty(ref _mz, value); }
    public string Tolerance { get => _tolerance; set => SetProperty(ref _tolerance, value); }

    public override void AddTo(IList<FilterEntry> filters)
    {
        filters.Add(new FilterEntry("lockmassRefiner", $"mz={Mz} tol={Tolerance}"));
    }
}

internal sealed class ScanSummingEditor : FilterEditor
{
    private string _precursorTolerance = "0.05";
    private string _scanTimeTolerance = "5";
    private string _ionMobilityTolerance = "5";
    private bool _sumMs1;

    public override string DisplayName => "Scan Summing";

    public string PrecursorTolerance { get => _precursorTolerance; set => SetProperty(ref _precursorTolerance, value); }
    public string ScanTimeTolerance { get => _scanTimeTolerance; set => SetProperty(ref _scanTimeTolerance, value); }
    public string IonMobilityTolerance { get => _ionMobilityTolerance; set => SetProperty(ref _ionMobilityTolerance, value); }
    public bool SumMs1 { get => _sumMs1; set => SetProperty(ref _sumMs1, value); }

    public override void AddTo(IList<FilterEntry> filters)
    {
        filters.Add(new FilterEntry("scanSumming",
            $"precursorTol={PrecursorTolerance} scanTimeTol={ScanTimeTolerance} ionMobilityTol={IonMobilityTolerance} sumMs1={(SumMs1 ? 1 : 0)}"));
    }
}

internal sealed class WatersDdaProcessingEditor : FilterEditor
{
    public override string DisplayName => "Waters DDA Processing";

    public override void AddTo(IList<FilterEntry> filters)
    {
        filters.Add(new FilterEntry(ConversionSettings.DdaProcessingFilter, string.Empty));
    }
}
