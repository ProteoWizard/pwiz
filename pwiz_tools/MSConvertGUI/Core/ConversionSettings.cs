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

using System.Collections.ObjectModel;
using Pwiz.Gui;
using System.Text;

namespace MSConvertGUI;

/// <summary>One row of the filter list: a filter name and its arguments, as msconvert's --filter takes them.</summary>
internal sealed class FilterEntry : ObservableObject
{
    private string _name;
    private string _arguments;

    public FilterEntry(string name, string arguments)
    {
        _name = name;
        _arguments = arguments;
    }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public string Arguments
    {
        get => _arguments;
        set => SetProperty(ref _arguments, value);
    }
}

/// <summary>
/// The output options and filter list the main window edits, and their round trip through the
/// '|'-delimited command line that <see cref="MainLogic.ParseCommandLine"/> reads and presets store.
/// </summary>
internal sealed class ConversionSettings : ObservableObject
{
    public const string DdaProcessingFilter = "ddaProcessing";
    public const string TitleMakerFilter = "titleMaker";

    /// <summary>The MGF title TPP expects: &lt;basename&gt;.&lt;scan&gt;.&lt;scan&gt;.&lt;charge&gt;.</summary>
    public const string TppTitleMakerArguments = "<RunId>.<ScanNumber>.<ScanNumber>.<ChargeState> File:\"<SourcePath>\", NativeID:\"<Id>\"";

    public static IReadOnlyList<string> OutputFormats { get; } =
        new[] { "mzML", "mzXML", "mzMLb", "mgf", "ms1", "cms1", "ms2", "cms2" }
            .Where(format => format != "mzMLb" || Pwiz.Data.MsData.Hdf5Support.IsAvailable).ToArray();

    private string _outputFormat = "mzML";
    private string _outputExtension = string.Empty;
    private bool _precision32;
    private bool _writeIndex = true;
    private bool _useZlib = true;
    private bool _gzip;
    private bool _numpressLinear;
    private bool _numpressSlof;
    private bool _numpressPic;
    private bool _combineIonMobilitySpectra;
    private bool _simAsSpectra;
    private bool _srmAsSpectra;
    private bool _tppCompatible = true;

    public ObservableCollection<FilterEntry> Filters { get; } = new();

    public string OutputFormat
    {
        get => _outputFormat;
        set
        {
            if (SetProperty(ref _outputFormat, value))
                OnPropertyChanged(nameof(IsNumpressAvailable));
        }
    }

    public string OutputExtension
    {
        get => _outputExtension;
        set => SetProperty(ref _outputExtension, value);
    }

    public bool Precision32
    {
        get => _precision32;
        set
        {
            if (SetProperty(ref _precision32, value))
                OnPropertyChanged(nameof(Precision64));
        }
    }

    public bool Precision64
    {
        get => !_precision32;
        set => Precision32 = !value;
    }

    public bool WriteIndex
    {
        get => _writeIndex;
        set => SetProperty(ref _writeIndex, value);
    }

    public bool UseZlib
    {
        get => _useZlib;
        set => SetProperty(ref _useZlib, value);
    }

    public bool Gzip
    {
        get => _gzip;
        set => SetProperty(ref _gzip, value);
    }

    /// <summary>Numpress is an mzML encoding: meaningless for any other format.</summary>
    public bool IsNumpressAvailable => OutputFormat == "mzML";

    public bool NumpressLinear
    {
        get => _numpressLinear;
        set => SetProperty(ref _numpressLinear, value);
    }

    /// <summary>Slof and Pic both encode intensities, so checking one unchecks the other.</summary>
    public bool NumpressSlof
    {
        get => _numpressSlof;
        set
        {
            if (SetProperty(ref _numpressSlof, value) && value)
                NumpressPic = false;
        }
    }

    public bool NumpressPic
    {
        get => _numpressPic;
        set
        {
            if (SetProperty(ref _numpressPic, value) && value)
                NumpressSlof = false;
        }
    }

    public bool CombineIonMobilitySpectra
    {
        get => _combineIonMobilitySpectra;
        set => SetProperty(ref _combineIonMobilitySpectra, value);
    }

    public bool SimAsSpectra
    {
        get => _simAsSpectra;
        set => SetProperty(ref _simAsSpectra, value);
    }

    public bool SrmAsSpectra
    {
        get => _srmAsSpectra;
        set => SetProperty(ref _srmAsSpectra, value);
    }

    public bool TppCompatible
    {
        get => _tppCompatible;
        set => SetProperty(ref _tppCompatible, value);
    }

    /// <summary>The options and filters as a '|'-delimited command line, ending in '|'.</summary>
    public string BuildCommandLine()
    {
        var commandLine = new StringBuilder();

        if (!string.IsNullOrEmpty(OutputExtension) && OutputFormat != OutputExtension)
            commandLine.Append("--ext|").Append(OutputExtension).Append('|');

        if (OutputFormat != "mzML")
            commandLine.Append("--").Append(OutputFormat).Append('|');

        if (Precision32)
            commandLine.Append("--32|");

        if (!WriteIndex)
            commandLine.Append("--noindex|");

        // msconvert defaults --zlib to on, so an unchecked box has to say --zlib=off explicitly;
        // otherwise this command line would silently re-enable compression when handed to msconvert.
        commandLine.Append(UseZlib ? "--zlib|" : "--zlib=off|");

        if (Gzip)
            commandLine.Append("--gzip|");

        if (IsNumpressAvailable)
        {
            if (NumpressLinear)
                commandLine.Append("--numpressLinear|");
            if (NumpressSlof)
                commandLine.Append("--numpressSlof|");
            if (NumpressPic)
                commandLine.Append("--numpressPic|");
        }

        if (CombineIonMobilitySpectra)
            commandLine.Append("--combineIonMobilitySpectra|");

        if (SimAsSpectra)
            commandLine.Append("--simAsSpectra|");

        if (SrmAsSpectra)
            commandLine.Append("--srmAsSpectra|");

        foreach (var filter in Filters)
        {
            if (filter.Name == DdaProcessingFilter)
                commandLine.Append("--ddaProcessing|");
            else
                commandLine.Append("--filter|").Append(FormatFilter(filter)).Append('|');
        }

        if (TppCompatible && !Filters.Any(f => f.Name == TitleMakerFilter))
            commandLine.Append("--filter|").Append(TitleMakerFilter).Append(' ').Append(TppTitleMakerArguments).Append('|');

        return commandLine.ToString();
    }

    private static string FormatFilter(FilterEntry filter)
    {
        return string.IsNullOrEmpty(filter.Arguments) ? filter.Name : filter.Name + " " + filter.Arguments;
    }

    /// <summary>
    /// Sets every option from a command line <see cref="BuildCommandLine"/> wrote, replacing the
    /// filter list. Returns the items it did not recognize, which it skipped along with their arguments.
    /// </summary>
    public IList<string> ApplyCommandLine(string commandLine)
    {
        var unknownItems = new List<string>();
        var words = commandLine.Split('|');
        bool HasWord(string word) => words.Contains(word);

        Precision32 = HasWord("--32");
        WriteIndex = !HasWord("--noindex");
        UseZlib = HasWord("--zlib");
        Gzip = HasWord("--gzip");
        NumpressLinear = HasWord("--numpressLinear");
        NumpressPic = HasWord("--numpressPic");
        NumpressSlof = HasWord("--numpressSlof");
        CombineIonMobilitySpectra = HasWord("--combineIonMobilitySpectra");
        SimAsSpectra = HasWord("--simAsSpectra");
        SrmAsSpectra = HasWord("--srmAsSpectra");
        TppCompatible = false;
        OutputFormat = "mzML";
        OutputExtension = string.Empty;
        Filters.Clear();

        for (int i = 0; i < words.Length; i++)
        {
            switch (words[i])
            {
                case "--ext":
                    if (i + 1 < words.Length)
                        OutputExtension = words[++i];
                    break;
                case "--mzXML":
                case "--mzMLb":
                case "--mgf":
                case "--ms1":
                case "--cms1":
                case "--ms2":
                case "--cms2":
                    OutputFormat = words[i].Substring(2);
                    break;
                case "--ddaProcessing":
                    Filters.Add(new FilterEntry(DdaProcessingFilter, string.Empty));
                    break;
                case "--filter":
                    if (i + 1 >= words.Length)
                        break;
                    var filter = words[++i];
                    var space = filter.IndexOf(' ', StringComparison.Ordinal);
                    string filterName = space < 0 ? filter : filter.Substring(0, space);
                    string filterArgs = space < 0 ? string.Empty : filter.Substring(space + 1);
                    // The TPP title is the checkbox; any other title is kept as a filter of its own.
                    if (filterName == TitleMakerFilter && filterArgs == TppTitleMakerArguments)
                        TppCompatible = true;
                    else
                        Filters.Add(new FilterEntry(filterName, filterArgs));
                    break;
                case "--32":
                case "--noindex":
                case "--zlib":
                case "--zlib=off":
                case "--gzip":
                case "--numpressLinear":
                case "--numpressSlof":
                case "--numpressPic":
                case "--combineIonMobilitySpectra":
                case "--simAsSpectra":
                case "--srmAsSpectra":
                    break; // already handled these booleans above
                case "":
                    break; // just that trailing "|"
                default:
                    unknownItems.Add(words[i]);
                    // skip any arguments of the unknown item
                    while (i + 1 < words.Length && !words[i + 1].StartsWith("--", StringComparison.Ordinal))
                        i++;
                    break;
            }
        }

        return unknownItems;
    }
}
