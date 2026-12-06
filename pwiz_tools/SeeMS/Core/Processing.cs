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

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Pwiz.Analysis;
using Pwiz.Analysis.PeakFilters;
using Pwiz.Analysis.PeakPicking;
using Pwiz.Data.MsData.Spectra;
using Pwiz.Gui;
using Pwiz.Util.Misc;

namespace Pwiz.SeeMS;

/// <summary>
/// A processing step for spectra: wraps a spectrum list so the spectra read through it come out
/// smoothed, peak-picked, thresholded and so on. Changing an option raises PropertyChanged, which
/// redraws the graphs showing it.
/// </summary>
internal abstract class Processor : ObservableObject
{
    private bool _enabled = true;

    public bool Enabled
    {
        get => _enabled;
        set => SetProperty(ref _enabled, value);
    }

    /// <summary>The list's label for the step, which states its main options.</summary>
    public abstract string Name { get; }

    public abstract ISpectrumList Wrap(ISpectrumList inner);

    /// <summary>Sets an option, and with it the label.</summary>
    protected void SetOption<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (SetProperty(ref field, value, propertyName))
            OnPropertyChanged(nameof(Name));
    }

    public override string ToString() => Name;

    /// <summary>A step of each kind with its defaults, for the Add menu.</summary>
    public static IReadOnlyList<(string Label, Func<Processor> Create)> Kinds { get; } = new (string, Func<Processor>)[]
    {
        ("Charge State Calculator", () => new ChargeStateProcessor()),
        ("Peak Picker", () => new PeakPickingProcessor()),
        ("Smoother", () => new SmoothingProcessor()),
        ("Thresholder", () => new ThresholdingProcessor()),
#if !NO_VENDOR_SUPPORT
        ("Lockmass Refiner", () => new LockmassProcessor()),
#endif
    };

    /// <summary>MS levels the steps apply to: all of them in practice.</summary>
    protected static IntegerSet AllMsLevels() => new(1, 6);
}

internal sealed class SmoothingProcessor : Processor
{
    private int _polynomialOrder = 2;
    private int _windowSize = 15;

    public override string Name => "Smoother (Savitzky-Golay)";

    /// <summary>2 to 20; at most the window size.</summary>
    public int PolynomialOrder
    {
        get => _polynomialOrder;
        set
        {
            SetOption(ref _polynomialOrder, Math.Clamp(value, 2, 20));
            if (_windowSize < _polynomialOrder)
                WindowSize = _polynomialOrder;
        }
    }

    /// <summary>An odd number from 5 to 99; at least the polynomial order.</summary>
    public int WindowSize
    {
        get => _windowSize;
        set
        {
            int odd = Math.Clamp(value, 5, 99) | 1;
            SetOption(ref _windowSize, odd);
            if (_polynomialOrder > _windowSize)
                PolynomialOrder = _windowSize;
        }
    }

    public override ISpectrumList Wrap(ISpectrumList inner) =>
        new SpectrumList_Smoother(inner, new SavitzkyGolaySmoother(PolynomialOrder, WindowSize), AllMsLevels());
}

internal enum PeakPickingAlgorithm
{
    LocalMaximum,
    Cwt,
}

internal sealed class PeakPickingProcessor : Processor
{
    private bool _preferVendorPeakPicking = true;
    private PeakPickingAlgorithm _algorithm = PeakPickingAlgorithm.Cwt;
    private int _windowSize = 3;
    private double _minSnr = 1;
    private double _minPeakSpace = 0.1;

    public override string Name => _algorithm == PeakPickingAlgorithm.Cwt ? "Peak Picker (CWT)" : "Peak Picker (Local Maximum)";

    public bool PreferVendorPeakPicking
    {
        get => _preferVendorPeakPicking;
        set => SetOption(ref _preferVendorPeakPicking, value);
    }

    public PeakPickingAlgorithm Algorithm
    {
        get => _algorithm;
        set
        {
            SetOption(ref _algorithm, value);
            OnPropertyChanged(nameof(IsCwt));
            OnPropertyChanged(nameof(IsLocalMaximum));
        }
    }

    /// <summary>The algorithm list's index; the views bind a combo box to it.</summary>
    public int AlgorithmIndex
    {
        get => (int) Algorithm;
        set => Algorithm = (PeakPickingAlgorithm) Math.Clamp(value, 0, 1);
    }

    public bool IsCwt => _algorithm == PeakPickingAlgorithm.Cwt;
    public bool IsLocalMaximum => _algorithm == PeakPickingAlgorithm.LocalMaximum;

    /// <summary>Local maximum window: an odd number from 3 to 99.</summary>
    public int WindowSize
    {
        get => _windowSize;
        set => SetOption(ref _windowSize, Math.Clamp(value, 3, 99) | 1);
    }

    public double MinSnr
    {
        get => _minSnr;
        set => SetOption(ref _minSnr, Math.Max(0, value));
    }

    public double MinPeakSpace
    {
        get => _minPeakSpace;
        set => SetOption(ref _minPeakSpace, Math.Max(0, value));
    }

    public override ISpectrumList Wrap(ISpectrumList inner)
    {
        IPeakDetector detector = _algorithm == PeakPickingAlgorithm.Cwt
            ? new CwtPeakDetector(MinSnr, 0, MinPeakSpace)
            : new LocalMaximumPeakDetector(WindowSize);
        return new SpectrumList_PeakPicker(inner, detector, PreferVendorPeakPicking, AllMsLevels());
    }
}

internal sealed class ThresholdingProcessor : Processor
{
    private ThresholdingBy _type = ThresholdingBy.Count;
    private ThresholdingOrientation _orientation = ThresholdingOrientation.MostIntense;
    private double _threshold = DefaultThreshold(ThresholdingBy.Count);

    /// <summary>Labels for <see cref="ThresholdingBy"/>, in enum order.</summary>
    public static IReadOnlyList<string> TypeLabels { get; } = new[]
    {
        "Count", "Count after ties", "Absolute intensity", "Fraction of BPI", "Fraction of TIC", "Fraction cutoff of TIC",
    };

    public static IReadOnlyList<string> OrientationLabels { get; } = new[] { "Most intense", "Least intense" };

    public int TypeIndex
    {
        get => (int) _type;
        set
        {
            var type = (ThresholdingBy) Math.Clamp(value, 0, TypeLabels.Count - 1);
            if (type == _type)
                return;
            SetOption(ref _type, type, nameof(TypeIndex));
            Threshold = DefaultThreshold(type);
        }
    }

    public int OrientationIndex
    {
        get => (int) _orientation;
        set => SetOption(ref _orientation, (ThresholdingOrientation) Math.Clamp(value, 0, 1));
    }

    public double Threshold
    {
        get => _threshold;
        set => SetOption(ref _threshold, value);
    }

    private static double DefaultThreshold(ThresholdingBy type) => type switch
    {
        ThresholdingBy.Count or ThresholdingBy.CountAfterTies => 100,
        ThresholdingBy.FractionOfTotalIntensityCutoff => 1,
        _ => 0,
    };

    public override string Name
    {
        get
        {
            bool most = _orientation == ThresholdingOrientation.MostIntense;
            var culture = CultureInfo.CurrentCulture;
            return _type switch
            {
                ThresholdingBy.AbsoluteIntensity => string.Format(culture, "Thresholder (keeping points {1} than {0})", _threshold, most ? "more intense" : "less intense"),
                ThresholdingBy.FractionOfBasePeakIntensity => string.Format(culture, "Thresholder (keeping points {1} than {0}% of BPI)", _threshold * 100, most ? "more intense" : "less intense"),
                ThresholdingBy.FractionOfTotalIntensity => string.Format(culture, "Thresholder (keeping points {1} than {0}% of TIC)", _threshold * 100, most ? "more intense" : "less intense"),
                ThresholdingBy.FractionOfTotalIntensityCutoff => string.Format(culture, "Thresholder (keeping points that make up the {1} {0}% of TIC)", _threshold * 100, most ? "most intense" : "least intense"),
                _ => string.Format(culture, "Thresholder (keeping {0} {1} points)", _threshold, most ? "most intense" : "least intense"),
            };
        }
    }

    public override ISpectrumList Wrap(ISpectrumList inner) =>
        new SpectrumListPeakFilter(inner, new ThresholdFilter(_type, _threshold, _orientation));
}

internal sealed class ChargeStateProcessor : Processor
{
    private bool _overrideExistingCharge;
    private int _minCharge = 2;
    private int _maxCharge = 3;
    private double _intensityFraction = 0.9;

    public override string Name => "Charge State Calculation";

    public bool OverrideExistingCharge
    {
        get => _overrideExistingCharge;
        set => SetOption(ref _overrideExistingCharge, value);
    }

    public int MinCharge
    {
        get => _minCharge;
        set
        {
            SetOption(ref _minCharge, Math.Max(1, value));
            if (_maxCharge < _minCharge)
                MaxCharge = _minCharge;
        }
    }

    public int MaxCharge
    {
        get => _maxCharge;
        set
        {
            SetOption(ref _maxCharge, Math.Max(1, value));
            if (_minCharge > _maxCharge)
                MinCharge = _maxCharge;
        }
    }

    /// <summary>The fraction of intensity below the precursor m/z that marks a spectrum +1.</summary>
    public double IntensityFraction
    {
        get => _intensityFraction;
        set => SetOption(ref _intensityFraction, Math.Clamp(value, 0, 1));
    }

    public override ISpectrumList Wrap(ISpectrumList inner) =>
        new SpectrumList_ChargeStateCalculator(inner, OverrideExistingCharge, MaxCharge, MinCharge, IntensityFraction);
}

internal sealed class LockmassProcessor : Processor
{
    private double _mz;
    private double _tolerance = 0.1;

    public override string Name => string.Format(CultureInfo.CurrentCulture, "Lockmass Refiner (m/z {0} ± {1})", _mz, _tolerance);

    public double Mz
    {
        get => _mz;
        set => SetOption(ref _mz, value);
    }

    /// <summary>In daltons.</summary>
    public double Tolerance
    {
        get => _tolerance;
        set => SetOption(ref _tolerance, Math.Max(0, value));
    }

#if NO_VENDOR_SUPPORT
    // Only Waters data can be refined, and only a vendor build reads it.
    public override ISpectrumList Wrap(ISpectrumList inner) => inner;
#else
    // The same lockmass for negative scans: the window has one m/z box.
    public override ISpectrumList Wrap(ISpectrumList inner) => new SpectrumList_LockmassRefiner(inner, Mz, Mz, Tolerance);
#endif
}

/// <summary>Where the global processing goes relative to a spectrum's own.</summary>
internal enum OverrideMode
{
    Before,
    After,
    Replace,
}

/// <summary>Which list of processing steps the processing panel edits.</summary>
internal enum ProcessingScope
{
    /// <summary>The spectrum shown.</summary>
    Spectrum,
    /// <summary>Every spectrum of the spectrum's run, in place of their own steps.</summary>
    Run,
    /// <summary>Every spectrum of every run, combined with their own steps by <see cref="OverrideMode"/>.</summary>
    Global,
}

/// <summary>
/// The processing steps of every scope, and the rule that combines them: global steps, if any,
/// combine with the spectrum's own steps by <see cref="GlobalMode"/>; otherwise a run's steps, if
/// any, replace the spectrum's own.
/// </summary>
internal sealed class ProcessingManager
{
    private readonly Dictionary<ManagedDataSource, ObservableCollection<Processor>> _runLists = new();
    private readonly HashSet<ObservableCollection<Processor>> _tracked = new(ReferenceEqualityComparer.Instance);
    private OverrideMode _globalMode = OverrideMode.Replace;

    public ProcessingManager()
    {
        Track(Global);
    }

    /// <summary>Raised when any step, list or the override mode changes.</summary>
    public event EventHandler? Changed;

    public ObservableCollection<Processor> Global { get; } = new();

    public OverrideMode GlobalMode
    {
        get => _globalMode;
        set
        {
            if (_globalMode == value)
                return;
            _globalMode = value;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public ObservableCollection<Processor> RunList(ManagedDataSource source)
    {
        if (!_runLists.TryGetValue(source, out var list))
        {
            list = new ObservableCollection<Processor>();
            _runLists.Add(source, list);
            Track(list);
        }
        return list;
    }

    public void Forget(ManagedDataSource source) => _runLists.Remove(source);

    public ObservableCollection<Processor> ListFor(ProcessingScope scope, SpectrumRow row)
    {
        var list = scope switch
        {
            ProcessingScope.Global => Global,
            ProcessingScope.Run => RunList(row.Source),
            _ => row.Processing,
        };
        Track(list);
        return list;
    }

    /// <summary>The steps applied to <paramref name="row"/>'s spectrum, in order, enabled or not.</summary>
    public IReadOnlyList<Processor> EffectiveList(SpectrumRow row)
    {
        var own = row.HasOwnProcessing ? row.Processing.ToList() : new List<Processor>();
        if (Global.Count > 0)
        {
            switch (GlobalMode)
            {
                case OverrideMode.Replace:
                    return Global.ToList();
                case OverrideMode.Before:
                    own.InsertRange(0, Global);
                    return own;
                default:
                    own.AddRange(Global);
                    return own;
            }
        }
        return _runLists.TryGetValue(row.Source, out var runList) && runList.Count > 0 ? runList.ToList() : own;
    }

    /// <summary>Whether any step at all would apply to the row's spectrum.</summary>
    public bool IsProcessed(SpectrumRow row) => EffectiveList(row).Any(step => step.Enabled);

    public ISpectrumList Apply(SpectrumRow row, ISpectrumList list)
    {
        foreach (var step in EffectiveList(row))
        {
            if (step.Enabled)
                list = step.Wrap(list);
        }
        return list;
    }

    private void Track(ObservableCollection<Processor> list)
    {
        if (!_tracked.Add(list))
            return;
        foreach (var step in list)
            step.PropertyChanged += Step_PropertyChanged;
        list.CollectionChanged += List_CollectionChanged;
    }

    private void List_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var step in e.OldItems?.OfType<Processor>() ?? Enumerable.Empty<Processor>())
            step.PropertyChanged -= Step_PropertyChanged;
        foreach (var step in e.NewItems?.OfType<Processor>() ?? Enumerable.Empty<Processor>())
            step.PropertyChanged += Step_PropertyChanged;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Step_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(Processor.Name))
            Changed?.Invoke(this, EventArgs.Empty);
    }
}
