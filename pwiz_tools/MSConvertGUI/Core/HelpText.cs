/*
 * Original author: Jay Holman <jay.holman .@. vanderbilt.edu>
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2011 Vanderbilt University - Nashville, TN 37232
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
using System.Reflection;
using Pwiz.Data.MsData.Encoding;

namespace MSConvertGUI;

/// <summary>
/// The main window's tooltips, which the About window also lists so they can be read at
/// leisure. The XAML binds each control's tooltip to one of these.
/// </summary>
internal static class HelpText
{
    public static string Version =>
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? string.Empty;

    public static string About =>
        "Version: " + Version + "\n\n" +
        "Each control has a \"tooltip\": let your cursor rest atop a control for a moment to see a help message for that control.\n\n" +
        "For more in depth help, visit https://proteowizard.sourceforge.io/tools.shtml. " +
        "The documentation there describing the command line version of msconvert will be useful for understanding this " +
        "program, especially filters.\n\nActually, you will generally find the command line version to be more current, complete and " +
        "flexible than this GUI version and may wish to treat this program as a learning tool for using the command line " +
        "version.\n\nTo repeat: IF YOU DO NOT SEE A NEEDED OPTION OR FILTER HERE, TRY USING THE COMMAND LINE VERSION (\"MSCONVERT\") INSTEAD.\n\n" +
        "Here are the various tooltips in a more long lasting form:";

    // Input
    public const string FileList = "Click this for normal operation.";
    public const string TextFile = "Click this if your input file actually contains a list of files to be converted.";
    public const string FileBox = "Use the Browse button or type a filename here, then click Add to add it to the list of files to be converted.";
    public const string AddFile = "Adds the current file to the conversion list.";
    public const string RemoveFile = "Select a file to be removed from the conversion list, then click here.";
    public const string FileListBox = "Add files to this conversion list by using the Browse button to select a file, then clicking the Add button.";
    public const string Output = "Choose the directory for writing the converted file(s).";

    // Options
    public const string Options = "Useful options for controlling output format and file size.";
    public const string OutputFormat = "Selects the output format for the conversion";
    public const string OutputExtension = "Sets the filename extension for the output file(s)";
    public const string Precision = "Sets output precision for writing binary m/z and intensity information. High resolution instruments should use 64-bit m/z values, but otherwise it just creates unnecessarily large output files.";
    public const string WriteIndex = "Include an index in mzML and mzXML output files.";
    public const string UseZlib = "Using zlib to compress peak lists results in much smaller mzML and mzXML output files.";
    public const string Gzip = "This compresses the entire output file using gzip, and adds \".gz\" to the end of the filename.";
    public static string NumpressLinear => string.Format(CultureInfo.CurrentCulture,
        "Check this to use numpress linear prediction lossy compression for binary mz and rt data in mzML output (relative accuracy loss will not exceed {0}).  Note that not all mzML readers recognize this format.",
        new BinaryEncoderConfig().NumpressLinearErrorTolerance);
    public static string NumpressSlof => string.Format(CultureInfo.CurrentCulture,
        "Check this to use numpress short logged float lossy compression for binary intensities in mzML output (relative accuracy loss will not exceed {0}).  Note that not all mzML readers recognize this format.",
        new BinaryEncoderConfig().NumpressSlofErrorTolerance);
    public const string NumpressPic = "Check this to use numpress positive integer lossy compression for binary intensities in mzML output (absolute accuracy loss will not exceed 0.5).  Note that not all mzML readers recognize this format.";
    public const string TppCompatible = "Check this to use TPP-compatible output settings, e.g. an MGF TITLE format like <basename>.<scan>.<scan>.<charge>.";
    public const string CombineIonMobility = "Check this to collapse the ion mobility dimension by combining mobility spectra together. When combining Bruker TDF data in the mzML format, the mobility of each scan is preserved in a new mobility binary data array. For PASEF data, the MS2s are combined on a per-precursor basis rather than per-frame.";
    public const string SimAsSpectra = "Check this to request that SIM mode data be represented as spectra instead of chromatograms. Not all vendor formats support this mode.";
    public const string SrmAsSpectra = "Check this to request that SRM mode data be represented as spectra instead of chromatograms. Not all vendor formats support this mode.";

    // Presets and actions
    public const string SavePreset = "Saves the current settings in the currently selected preset.";
    public const string Start = "Click here to begin the conversion process.";
    public const string AboutButton = "Provides information on using MSConvertGUI.";
    public const string ShowCommandLine = "Shows the msconvert command line equivalent to the current settings, and copies it to the clipboard.";
    public const string FilesInParallel = "How many files to convert at the same time.";

    // Filters
    public const string FilterGroup = "Use these controls to add to the conversion filter list.  The order of the filter list is significant.  In particular, vendor-supplied peakPicking must be first since it only works on raw, untransformed data.";
    public const string FilterBox = "This chooses the type of filter that you want to add next.";
    public const string AddFilter = "Add the filter specifed above to the list below.";
    public const string RemoveFilter = "Select a filter in the list below then click here to remove it.";
    public const string MoveFilter = "Moves the selected filter up or down. The order of the filters can be significant.";
    public const string FilterList = "Use the controls above to add conversion filters. The order can be significant.";

    public const string LockmassRefiner = "Corrects mass accuracy in Waters data.";
    public const string LockmassMz = "True m/z of the reference analyte.";
    public const string LockmassTolerance = "The refinement will look for an observed m/z within this tolerance of the true m/z.";

    public const string ZeroSamples = "These filters help with missing or unwanted zero value samples.";
    public const string ZeroSamplesMsLevels = "Perform this filter only on scans with these MS Levels.";
    public const string ZeroSamplesRemove = "Reduces output file sizes by removing zero values which are not adjacent to nonzero values.";
    public const string ZeroSamplesAddMissing = "Adds flanking zero values next to nonzero values where needed, to help with things like smoothing.";

    public const string PeakPicking = "Use this filter to perform peak picking (centroiding) on the input data.";
    public const string PeakPickingMsLevels = "Selects the MS levels for scans on which to perform peak picking.";
    public const string PeakPickingAlgorithm = "Choose which algorithm to use for peak picking. Normally the vendor method works better, but not all input formats support vendor peakpicking. For those formats, CWT is better.";

    public const string Subset = "Set values for one or more subset filters, then click Add.";
    public const string SubsetMsLevels = "Use this filter to include only scans within a range of MS levels.";
    public const string SubsetChargeStates = "Use this filter to include only MSn precursors within a range of charge states or possible charge states.";
    public const string SubsetArrayLength = "Use this filter to exclude scans with too few or too many data points (or peaks for centroid scans).";
    public const string SubsetScanNumber = "Use this filter to include only scans with a limited range of scan numbers.";
    public const string SubsetScanTime = "Use this filter to include only scans with a limited range of scan times.";
    public const string SubsetScanEvent = "Use this filter to include only scans generated by a range of scan events.";
    public const string SubsetCollisionEnergy = "Use this filter to include only scans activated within the specified collision energy range.";
    public const string SubsetActivation = "Include only scans with this precursor activation type.";
    public const string SubsetAnalyzer = "Include only scans from the specified analyzer type.";
    public const string SubsetPolarity = "Include only scans with the specified scan polarity.";

    public const string EtdFilter = "Use these filter options to remove unreacted and charge-reduced precursor peaks in ETD spectra.";
    public const string EtdRemovePrecursor = "Check this to remove unreacted precursor peaks from ETD spectra.";
    public const string EtdRemoveChargeReduced = "Check this to remove charge-reduced precursor peaks from ETD spectra.";
    public const string EtdRemoveNeutralLoss = "Check this to remove prominent neutral losses of the +1 charge-reduced precursor from ETD spectra.";
    public const string EtdBlanketRemoval = "Check this for an alternative way of neutral loss filtering using a charge-scaled 60 Da exclusion window below the charge-reduced precursors.";

    public const string Threshold = "Use this filter to remove small noise peaks or undesirable big peaks. Several different thresholding methods are available.";
    public const string ThresholdOrientation = "Controls whether the threshold filter keeps the most intense or the least intense peaks.";
    public const string ThresholdType = "The filter can use different thresholding schemes:\n" +
                                        "Count types: keeps the most/least intense peaks.\n" +
                                        "Absolute: keeps peaks with intensities greater than the threshold.\n" +
                                        "Relative types: keeps a peak if its the fraction of BPI/TIC is greater than the threshold.\n" +
                                        "Fraction of TIC: keeps as many peaks as needed until the threshold of TIC is accounted for.";
    public const string ThresholdValue = "The meaning of this threshold value depends on the threshold type:\n" +
                                         "Count types: keeps the <value> most/least intense peaks.\n" +
                                         "Absolute: keeps peaks with intensities greater/less than <value>.\n" +
                                         "Relative types: keeps a peak if its the fraction of BPI/TIC is greater/less than <value>.\n" +
                                         "Fraction of TIC: keeps as many peaks as needed until the fraction <value> of the TIC is accounted for.";

    public const string ChargeStatePredictor = "Use this filter to add missing (and optionally overwrite existing) charge state information to MSn spectra.\n" +
                                               "For CID spectra, the charge state is single/multiple based on %TIC below the precursor m/z.\n" +
                                               "For ETD spectra, the charge state is predicted using the published ETDz SVM prediction model.";
    public const string ChargeStateOverwrite = "Check this to overwrite spectra's existing charge state(s) with the predicted ones.";
    public const string ChargeStateSingle = "When the %TIC below the precursor m/z is less than this value, the spectrum is predicted as singly charged.";
    public const string ChargeStateMax = "Maximum multiple charge state to be predicted.";
    public const string ChargeStateMin = "Minimum multiple charge state to be predicted.";

    public const string Demultiplex = "Use this filter to demultiplex overlapping or MSX data.";
    public const string DemultiplexType = "Specify the type of multiplexing that was used to acquire the data.";
    public const string DemultiplexMassError = "Specify the relative (ppm) or absolute (Da) mass error of the MS2 spectra.";
    public const string DemultiplexSolveThreads = "Threads solving each file's demultiplexing. Multiplies with the number of files converted in parallel.";

    public const string ScanSumming = "Use this filter to combine MS2 spectra with similar precursor m/z, scan time, and ion mobility.";
    public const string ScanSummingPrecursorTolerance = "Specify how similar two MS2 spectra's precursors must be to be considered for summing.";
    public const string ScanSummingScanTimeTolerance = "Specify how similar two MS2 spectra's scan times must be to be considered for summing. A value of 0 specifies that a similar scan time is not required for summing.";
    public const string ScanSummingIonMobilityTolerance = "Specify how similar two MS2 spectra's ion mobilities must be to be considered for summing. A value of 0 specifies that a similar ion mobility is not required for summing.";
    public const string ScanSummingSumMs1 = "Specify whether to sum MS1 scans as well as MS2s. Currently the tolerances are ignored: points are only summed within MS1 spectra, not between them.";

    public const string DiaUmpire = "Use this filter to run DIA-Umpire signal extraction, which turns DIA data into pseudo-MS/MS spectra, using a DIA-Umpire parameters file.";

    /// <summary>Every tooltip, under the heading the About window lists it with, in that order.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> All => new KeyValuePair<string, string>[]
    {
        new("Input: List of Files", FileList),
        new("Input: File of file names", TextFile),
        new("Input: File", FileBox),
        new("Input: Add", AddFile),
        new("Input: Remove", RemoveFile),
        new("Input: File list", FileListBox),
        new("Output Directory", Output),
        new("Options", Options),
        new("Options: Output format", OutputFormat),
        new("Options: Extension", OutputExtension),
        new("Options: Binary encoding precision", Precision),
        new("Options: Write index", WriteIndex),
        new("Options: Use zlib compression", UseZlib),
        new("Options: Package in gzip", Gzip),
        new("Options: Use numpress linear compression", NumpressLinear),
        new("Options: Use numpress short logged float compression", NumpressSlof),
        new("Options: Use numpress positive integer compression", NumpressPic),
        new("Options: TPP compatibility", TppCompatible),
        new("Options: Combine ion mobility scans", CombineIonMobility),
        new("Options: SIM as spectra", SimAsSpectra),
        new("Options: SRM as spectra", SrmAsSpectra),
        new("Presets: Save Preset", SavePreset),
        new("Files to convert in parallel", FilesInParallel),
        new("Filters", FilterGroup),
        new("Filters: Filter type", FilterBox),
        new("Filters: Add", AddFilter),
        new("Filters: Remove", RemoveFilter),
        new("Filters: Move Up/Down", MoveFilter),
        new("Filters: Filter list", FilterList),
        new("Filters: Charge State Predictor", ChargeStatePredictor),
        new("Filters: Charge State Predictor: Overwrite existing charge", ChargeStateOverwrite),
        new("Filters: Charge State Predictor: Single charge %TIC", ChargeStateSingle),
        new("Filters: Charge State Predictor: Max multiple charge", ChargeStateMax),
        new("Filters: Charge State Predictor: Min multiple charge", ChargeStateMin),
        new("Filters: Demultiplex", Demultiplex),
        new("Filters: Demultiplex: Type", DemultiplexType),
        new("Filters: Demultiplex: Mass error", DemultiplexMassError),
        new("Filters: Demultiplex: Solve threads", DemultiplexSolveThreads),
        new("Filters: DIA-Umpire", DiaUmpire),
        new("Filters: ETD Peak Filter", EtdFilter),
        new("Filters: ETD Peak Filter: Remove precursor", EtdRemovePrecursor),
        new("Filters: ETD Peak Filter: Remove charge reduced", EtdRemoveChargeReduced),
        new("Filters: ETD Peak Filter: Remove neutral loss", EtdRemoveNeutralLoss),
        new("Filters: ETD Peak Filter: Blanket removal", EtdBlanketRemoval),
        new("Filters: Lockmass Refiner", LockmassRefiner),
        new("Filters: Lockmass Refiner: m/z", LockmassMz),
        new("Filters: Lockmass Refiner: Tolerance", LockmassTolerance),
        new("Filters: Peak Picking", PeakPicking),
        new("Filters: Peak Picking: Algorithm", PeakPickingAlgorithm),
        new("Filters: Peak Picking: MS Levels", PeakPickingMsLevels),
        new("Filters: Scan Summing", ScanSumming),
        new("Filters: Scan Summing: Precursor tolerance", ScanSummingPrecursorTolerance),
        new("Filters: Scan Summing: Scan time tolerance", ScanSummingScanTimeTolerance),
        new("Filters: Scan Summing: Ion mobility tolerance", ScanSummingIonMobilityTolerance),
        new("Filters: Scan Summing: Sum MS1", ScanSummingSumMs1),
        new("Filters: Subset", Subset),
        new("Filters: Subset: MS Levels", SubsetMsLevels),
        new("Filters: Subset: Scan Number", SubsetScanNumber),
        new("Filters: Subset: Scan Time", SubsetScanTime),
        new("Filters: Subset: Scan Event", SubsetScanEvent),
        new("Filters: Subset: Charge States", SubsetChargeStates),
        new("Filters: Subset: Number of Data Points", SubsetArrayLength),
        new("Filters: Subset: Collision Energy", SubsetCollisionEnergy),
        new("Filters: Subset: Activation", SubsetActivation),
        new("Filters: Subset: Analyzer", SubsetAnalyzer),
        new("Filters: Subset: Polarity", SubsetPolarity),
        new("Filters: Threshold Peak Filter", Threshold),
        new("Filters: Threshold Peak Filter: Type", ThresholdType),
        new("Filters: Threshold Peak Filter: Orientation", ThresholdOrientation),
        new("Filters: Threshold Peak Filter: Value", ThresholdValue),
        new("Filters: Zero Samples", ZeroSamples),
        new("Filters: Zero Samples: Remove extra", ZeroSamplesRemove),
        new("Filters: Zero Samples: Add missing", ZeroSamplesAddMissing),
        new("Filters: Zero Samples: MS Levels", ZeroSamplesMsLevels),
        new("Start", Start),
        new("Show Command Line", ShowCommandLine),
        new("About MSConvert", AboutButton),
    };

    /// <summary>The About window's text: the introduction, then every tooltip.</summary>
    public static string AboutWithTooltips =>
        About + "\n" + string.Concat(All.Select(tip => "\n" + tip.Key + ":\n" + tip.Value + "\n"));
}
