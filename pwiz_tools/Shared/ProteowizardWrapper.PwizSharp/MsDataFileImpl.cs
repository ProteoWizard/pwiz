/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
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
using pwiz.Common.Chemistry;
using pwiz.Common.Collections;
using pwiz.Common.Spectra;
using pwiz.Common.SystemUtil;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;


using Pwiz.Analysis;
using Pwiz.Analysis.PeakPicking;
using Pwiz.Data.Common.Cv;
using Pwiz.Data.Common.Params;
using Pwiz.Data.MsData;
using Pwiz.Data.MsData.Instruments;
using Pwiz.Data.MsData.Readers;
using Pwiz.Data.MsData.Spectra;

namespace pwiz.ProteowizardWrapper
{
    /// <summary>
    /// This is our wrapper class for ProteoWizard's MSData file reader interface.
    /// 
    /// Performance measurements can be made here, see notes below on enabling that.   
    /// 
    /// When performance measurement is enabled, the GetLog() method can be called
    /// after read operations have been completed. This returns a handy CSV-formatted
    /// report on file read performance.
    /// </summary>
    public class MsDataFileImpl : IDisposable
    {
        private static readonly ReaderList FULL_READER_LIST = ReaderList.Default;

        public static string InstalledVersion
        {
            get
            {
                // Forces pwiz_data_cli.dll to be loaded with all its dependencies
                // Throws and exception if the DLL load fails
                // ReSharper disable UnusedVariable
                var test = new MSData();
                // ReSharper restore UnusedVariable
                // Return the version string once the load succeeds
                return ProteoWizardVersion.ToString();
            }
        }

        public static IEnumerable<KeyValuePair<string, IList<string>>> GetFileExtensionsByType()
        {
            foreach (var typeExtsPair in FULL_READER_LIST.FileExtensionsByType())
                yield return typeExtsPair;
        }

        public static bool SupportsVendorPeakPicking(string path)
        {
            return SpectrumList_PeakPicker.SupportsVendorPeakPicking(path);
        }

        // By default this creates dummy non-functional performance timers.
        // Place "MsDataFileImpl.PerfUtilFactory.IssueDummyPerfUtils = false;" in 
        // the calling code to enable performance measurement.
        public static PerfUtilFactory PerfUtilFactory { get; private set; }

        static MsDataFileImpl()
        {
            PerfUtilFactory = new PerfUtilFactory();
        }

        // Cached disposable objects
        protected MSData _msDataFile;
        protected ReaderConfig _config;
        protected ISpectrumList _spectrumList;
        protected IChromatogramList _chromatogramList;
        private bool _providesConversionCCStoIonMobility;
        private IonMobilityUnits _ionMobilityUnits;
        private SpectrumList_IonMobility _ionMobilitySpectrumList; // For Agilent and Bruker (and others, eventually?) conversion from CCS to ion mobility
        private MsDataScanCache _scanCache;
        private readonly IPerfUtil _perf; // for performance measurement, dummied by default
        private readonly LockMassParameters _lockmassParameters; // For Waters lockmass correction
        private int? _lockmassFunction;  // For Waters lockmass correction

        private readonly bool _requireVendorCentroidedMS1;
        private readonly bool _requireVendorCentroidedMS2;

        private readonly SpectrumListDemux.Params _demultiplexParams; // null: never demultiplex
        private SpectrumListDemux.Scheme _demultiplexScheme; // null: not demultiplexed

        private readonly bool _trimNativeID;

        private DetailLevel _detailMsLevel = DetailLevel.InstantMetadata;

        private DetailLevel _detailStartTime = DetailLevel.InstantMetadata;

        private DetailLevel _detailIonMobility = DetailLevel.InstantMetadata;

        private DetailLevel _detailLevelPrecursors = DetailLevel.InstantMetadata;

        private DetailLevel _detailScanDescription = DetailLevel.FastMetadata;
        
        private DetailLevel _detailWindowGroup = DetailLevel.InstantMetadata;

        private CVID? _cvidIonMobility;

        /// <summary>
        /// Returns the array's values, of which the first <paramref name="count"/> are used. With
        /// <paramref name="detach"/> the payload is taken from the spectrum rather than copied, and
        /// may be longer than <paramref name="count"/> - use it only when nothing will read this
        /// <see cref="Spectrum"/>'s arrays again. Otherwise it is an exact-length copy.
        /// </summary>
        private static double[] TakeData(BinaryDataArray binaryDataArray, bool detach, out int count)
        {
            if (detach)
                return binaryDataArray.Data.Detach(out count);
            var data = binaryDataArray.Data.ToArray();
            count = data.Length;
            return data;
        }

        public static float[] ToFloatArray(IList<double> list)
        {
            float[] result = new float[list.Count];
            for (int i = 0; i < result.Length; i++)
                result[i] = (float) list[i];
            return result;
        }

        public static string[] ReadIds(string path)
        {
            return FULL_READER_LIST.ReadIds(path);
        }

        /// <summary>
        /// Returns the reader's own name for the format of the file or directory at the given
        /// path, e.g. "Bruker FID", or an empty string if no reader recognizes it. These are
        /// the reader's names, not the display types callers may know a format by, so a caller
        /// with its own vocabulary has to translate them. Throws if the path cannot be examined
        /// at all. Recognizing a directory format that carries no distinguishing extension
        /// takes looking inside it, which is what this does.
        /// </summary>
        public static string IdentifyReaderType(string path)
        {
            return FULL_READER_LIST.IdentifyType(path, null);
        }
        public static bool SupportsMultipleSamples(string path)
        {
            path = path.ToLowerInvariant();
            return path.EndsWith(@".wiff") || path.EndsWith(@".wiff2");
        }

        public const string PREFIX_TOTAL = "SRM TIC ";
        public const string PREFIX_SINGLE = "SRM SIC ";
        public const string PREFIX_PRECURSOR = "SIM SIC ";
        public const string TIC = "TIC";
        public const string BPC = "BPC";

        public static bool? IsNegativeChargeIdNullable(string id)
        {
            if (id.StartsWith(@"+ "))
                return false;
            if (id.StartsWith(@"- "))
                return true;
            return null;
        }

        public static bool IsSingleIonCurrentId(string id)
        {
            if (IsNegativeChargeIdNullable(id).HasValue)
                id = id.Substring(2);
            return id.StartsWith(PREFIX_SINGLE) || id.StartsWith(PREFIX_PRECURSOR);
        }

        public static bool ForceUncombinedIonMobility { get { return false; } }

        public MsDataFileImpl(string path, int sampleIndex = 0, LockMassParameters lockmassParameters = null,
            bool simAsSpectra = false, bool srmAsSpectra = false, bool acceptZeroLengthSpectra = true,
            bool requireVendorCentroidedMS1 = false, bool requireVendorCentroidedMS2 = false,
            bool ignoreZeroIntensityPoints = false, 
            int preferOnlyMsLevel = 0,
            bool combineIonMobilitySpectra = true, // Ask for IMS data in 3-array format by default (not guaranteed)
            bool trimNativeId = true,
            bool passEntireDiaPasefFrame = false, // Ask for Bruker DiaPASEF frames as a single chunk
            int mzmlDecodeThreads = 1, // >1 decodes mzML binary arrays on a thread pool
            SpectrumListDemux.Params demultiplex = null // Demultiplex overlapping-window or MSX DIA, when the run is multiplexed
            )
        {

            // see note above on enabling performance measurement
            _perf = PerfUtilFactory.CreatePerfUtil(@"MsDataFileImpl " +
                string.Format(@"{0},sampleIndex:{1},lockmassCorrection:{2},simAsSpectra:{3},srmAsSpectra:{4},acceptZeroLengthSpectra:{5},requireVendorCentroidedMS1:{6},requireVendorCentroidedMS2:{7},preferOnlyMsLevel:{8},combineIonMobilitySpectra:{9}",
                path, sampleIndex, !(lockmassParameters == null || lockmassParameters.IsEmpty), simAsSpectra, srmAsSpectra, acceptZeroLengthSpectra, requireVendorCentroidedMS1, requireVendorCentroidedMS2, preferOnlyMsLevel, combineIonMobilitySpectra));
//            if (!combineIonMobilitySpectra)
//                Console.Write(string.Empty);
            using (_perf.CreateTimer(@"open"))
            {
                FilePath = path;
                SampleIndex = sampleIndex;
                _msDataFile = new MSData();
                _config = new ReaderConfig
                {
                    SimAsSpectra = simAsSpectra,
                    SrmAsSpectra = srmAsSpectra,
                    AcceptZeroLengthSpectra = acceptZeroLengthSpectra,
                    IgnoreZeroIntensityPoints = ignoreZeroIntensityPoints,
                    PreferOnlyMsLevel = !ForceUncombinedIonMobility && combineIonMobilitySpectra ? 0 : preferOnlyMsLevel,
                    AllowMsMsWithoutPrecursor = false,
                    CombineIonMobilitySpectra = !ForceUncombinedIonMobility && combineIonMobilitySpectra,
                    IgnoreCalibrationScans = true, // For Waters, we don't need to hear about lockmass values
                    ReportSonarBins = true, // For Waters SONAR data, report bin number instead of false drift time
                    IncludeIsolationArrays = false, // For Bruker TIMS data, don't pass the isolation arrays (we infer from WindowGroup and IM)
                    PassEntireDiaPasefFrame = passEntireDiaPasefFrame && combineIonMobilitySpectra && path.EndsWith(@".d"), // For Bruker TIMS data, pass the entire frame at once if we have window group table (ie not mzML)
                    GlobalChromatogramsAreMs1Only = true,
                    // Only the mzML reader honours this. 1 keeps the original inline decode;
                    // above that, a batch of spectra is parsed with decoding deferred and the
                    // decodes run on the thread pool. Left to the caller because the right
                    // value depends on what ELSE the host is already parallelising: a caller
                    // reading several files at once should leave it at 1, while one that reads
                    // a file at a time wants it near the core count.
                    MzmlDecodeThreads = mzmlDecodeThreads
                };
                _lockmassParameters = lockmassParameters;
                FULL_READER_LIST.Read(path, _msDataFile, sampleIndex, _config);
                _requireVendorCentroidedMS1 = requireVendorCentroidedMS1;
                _requireVendorCentroidedMS2 = requireVendorCentroidedMS2;
                _demultiplexParams = demultiplex;
                _trimNativeID = trimNativeId;
            }
        }

        /// <summary>
        /// The multiplexing scheme of this run (see <see cref="SpectrumListDemux.DetectScheme"/>),
        /// or null when it is not multiplexed. Reads only metadata, so a caller can ask before
        /// deciding how to read the run. When demultiplex settings were given to the constructor,
        /// this is <see cref="DemultiplexScheme"/> and <paramref name="demultiplex"/> is not used.
        /// </summary>
        public SpectrumListDemux.Scheme DetectDemultiplexScheme(SpectrumListDemux.Params demultiplex = null)
        {
            if (_demultiplexParams != null)
                return DemultiplexScheme;
            var spectra = SpectrumList;
            if (spectra == null || HasSrmSpectraInList())
                return null;
            return SpectrumListDemux.DetectScheme(spectra, demultiplex);
        }

        // Uncomment to run leak check for C++/CLI objects
        /*~MsDataFileImpl()
        {
            FULL_READER_LIST.Dispose();
            pwiz.CLI.util.ObjectStructorLog.LeakCheck();
        }*/

        /// <summary>
        /// get the accumulated performance log, if any (see note above on enabling this)
        /// </summary>
        /// <returns>CSV-formatted multiline string with performance information, if any</returns>
        public string GetLog()
        {
            if (_perf != null)
                return _perf.GetLog();
            return null;
        }

        public void EnableCaching(int? cacheSize)
        {
            if (cacheSize == null || cacheSize.Value <= 0)
            {
                _scanCache = new MsDataScanCache();
            }
            else
            {
                _scanCache = new MsDataScanCache(cacheSize.Value);
            }
        }

        public void DisableCaching()
        {
            _scanCache.Clear();
            _scanCache = null;
        }

        public string RunId { get { return _msDataFile.Run.Id; } }

        public bool RequireVendorCentoridedMs1 => _requireVendorCentroidedMS1;
        public bool RequireVendorCentoridedMs2 => _requireVendorCentroidedMS2;

        /// <summary>
        /// The multiplexing scheme the spectra were demultiplexed from, or null when they are
        /// read as acquired: no <c>demultiplex</c> settings were given, or the run is not
        /// multiplexed. When set, every spectrum and the spectrum count are those of the
        /// demultiplexed run.
        /// </summary>
        public SpectrumListDemux.Scheme DemultiplexScheme
        {
            get
            {
                _ = SpectrumList; // Building the spectrum list decides it
                return _demultiplexScheme;
            }
        }

        public DateTime? RunStartTime
        {
            get
            {
                string stampText = _msDataFile.Run.StartTimeStamp;
                DateTime runStartTime;
                if (!DateTime.TryParse(stampText, CultureInfo.InvariantCulture, DateTimeStyles.None, out runStartTime) &&
                    !DateTime.TryParse(stampText, out runStartTime))
                    return null;
                // TryParse converts to local time with Kind=Local. The .skyd stores a Local value as a point in
                // time and returns it in the time zone of the computer that opens it, so drop the Kind and keep
                // the clock time.
                return DateTime.SpecifyKind(runStartTime, DateTimeKind.Unspecified);
            }
        }

        public MsDataConfigInfo ConfigInfo
        {
            get
            {
                int spectra = SpectrumList.Count;
                string ionSource = string.Empty;
                string analyzer = string.Empty;
                string detector = string.Empty;
                Dictionary<int,List<DiaFrameMsMsWindowItem>> diaFrameMsMsWindowInfoList = null; // Bruker diaPASEF WindowGroup details

                foreach (InstrumentConfiguration ic in _msDataFile.InstrumentConfigurations)
                {
                    string instrumentIonSource;
                    string instrumentAnalyzer;
                    string instrumentDetector;
                    GetInstrumentConfig(ic, out instrumentIonSource, out instrumentAnalyzer, out instrumentDetector, out var newDiaFrameMsMsWindowList);

                    if (ionSource.Length > 0)
                        ionSource += @", ";
                    ionSource += instrumentIonSource;

                    if (analyzer.Length > 0)
                        analyzer += @", ";
                    analyzer += instrumentAnalyzer;

                    if (detector.Length > 0)
                        detector += @", ";
                    detector += instrumentDetector;

                    if (newDiaFrameMsMsWindowList != null)
                        diaFrameMsMsWindowInfoList = newDiaFrameMsMsWindowList;
                }

                HashSet<string> contentTypeSet = new HashSet<string>();
                var fileDescriptionFileContent = _msDataFile.FileDescription.FileContent;
                foreach (CVParam term in fileDescriptionFileContent.CVParams)
                    contentTypeSet.Add(term.Name);
                var contentTypes = contentTypeSet.ToArray();
                Array.Sort(contentTypes);
                string contentType = String.Join(@", ", contentTypes);

                return new MsDataConfigInfo
                           {
                               Analyzer = analyzer,
                               ContentType = contentType,
                               Detector = detector,
                               IonSource = ionSource,
                               Spectra = spectra,
                               DiaFrameMsMsWindowsTable = diaFrameMsMsWindowInfoList
                           };
            }
        }

        public bool IsValidDiaPasefPoint(int windowGroup, double IM, double IsoMzLow, double isoMzHigh)
        {
            return ConfigInfo.IsValidDiaPasefPoint(windowGroup, IM, IsoMzLow, isoMzHigh);

        }

        public class DiaFrameMsMsWindowItem
        {
            public DiaFrameMsMsWindowItem(int windowGroup, double imLow, double imHigh, double isoMzLow, double isoMzHigh, double collisionEnergy)
            {
                WindowGroup = windowGroup;
                ImLow = imLow;
                ImHigh = imHigh;
                IsoMzLow = isoMzLow;
                IsoMzHigh = isoMzHigh;
                CollisionEnergy = collisionEnergy;
            }

            public int WindowGroup { get; internal set;}
            public double ImLow { get; private set; }
            public double ImHigh { get; private set; }
            public double IsoMzLow { get; private set; }
            public double IsoMzHigh { get; private set; }
            public double CollisionEnergy { get; private set; }

            public bool IsValidPoint(int windowGroup, double im, double isoMzLow, double isoMzHigh)
            {
                return windowGroup == WindowGroup &&
                       im <= ImHigh && im >= ImLow &&
                       isoMzLow <= IsoMzHigh && IsoMzHigh >= isoMzLow;
            }
        }

        /// <summary>
        /// Attempt to get a non-unicode path for use with launched processes that have trouble with Unicode paths
        ///
        /// N.B should give same result as PathEx.GetNonUnicodePath, primary use of this method is to test that. Prefer PathEx.GetNonUnicodePath when possible.
        /// 
        /// </summary>
        /// <param name="path"></param>
        /// <returns>path with Unicode-containing segments replaced with Windows 8.3 equivalent, if possible</returns>
        public static string GetNonUnicodePath(string path)
        {
            return Pwiz.Util.Misc.Filesystem.GetNonUnicodePath(path);
        }

        private class InstrumentConfigurationCacheValues
        {
            public InstrumentConfigurationCacheValues(string ionSource, string analyzer, string detector, Dictionary<int, List<DiaFrameMsMsWindowItem>> diaFrameMsMsWindowInfo)
            {
                this.ionSource = ionSource;
                this.analyzer = analyzer;
                this.detector = detector;
                this.diaFrameMsMsWindowInfo = diaFrameMsMsWindowInfo;
            }

            public string ionSource { get; private set; }
            public string analyzer { get; private set; }
            public string detector { get; private set; }
            public Dictionary<int, List<DiaFrameMsMsWindowItem>> diaFrameMsMsWindowInfo { get; private set; }
        }

        private Dictionary<string, InstrumentConfigurationCacheValues> InstrumentConfigurationCache = new Dictionary<string, InstrumentConfigurationCacheValues>();

        private void GetInstrumentConfig(InstrumentConfiguration ic, out string ionSource, out string analyzer, out string detector, out Dictionary<int, List<DiaFrameMsMsWindowItem>> diaFrameMsMsWindowInfo)
        {
            if (InstrumentConfigurationCache.TryGetValue(ic.Id, out var values))
            {
                ionSource = values.ionSource;
                analyzer = values.analyzer;
                detector = values.detector;
                diaFrameMsMsWindowInfo = values.diaFrameMsMsWindowInfo;
                return;
            }

            // ReSharper disable CollectionNeverQueried.Local  (why does ReSharper warn on this?)
            SortedDictionary<int, string> ionSources = new SortedDictionary<int, string>();
            SortedDictionary<int, string> analyzers = new SortedDictionary<int, string>();
            SortedDictionary<int, string> detectors = new SortedDictionary<int, string>();
            // ReSharper restore CollectionNeverQueried.Local

            foreach (Component c in ic.ComponentList)
            {
                CVParam term = null;
                switch (c.Type)
                {
                    case ComponentType.Source:
                        term = c.CvParamChild(CVID.MS_ionization_type);
                        if (!term.IsEmpty)
                            ionSources.Add(c.Order, term.Name);
                        else
                        {
                            // If we did not find the ion source in a CVParam it may be in a UserParam
                            UserParam uParam = c.UserParam(@"msIonisation");
                            if (HasInfo(uParam))
                            {
                                ionSources.Add(c.Order, uParam);
                            }
                        }
                        break;
                    case ComponentType.Analyzer:
                        term = c.CvParamChild(CVID.MS_mass_analyzer_type);
                        if (!term.IsEmpty)
                            analyzers.Add(c.Order, term.Name);
                        else
                        {
                            // If we did not find the analyzer in a CVParam it may be in a UserParam
                            UserParam uParam = c.UserParam(@"msMassAnalyzer");
                            if (HasInfo(uParam))
                            {
                                analyzers.Add(c.Order, uParam);
                            }
                        }
                        break;
                    case ComponentType.Detector:
                        term = c.CvParamChild(CVID.MS_detector_type);
                        if (!term.IsEmpty)
                            detectors.Add(c.Order, term.Name);
                        else
                        {
                            // If we did not find the detector in a CVParam it may be in a UserParam
                            UserParam uParam = c.UserParam(@"msDetector");
                            if (HasInfo(uParam))
                            {
                                detectors.Add(c.Order, uParam);
                            }
                        }
                        break;
                }
            }

            ionSource = String.Join(@"/", new List<string>(ionSources.Values).ToArray());

            analyzer = String.Join(@"/", new List<string>(analyzers.Values).ToArray());

            detector = String.Join(@"/", new List<string>(detectors.Values).ToArray());

            // Parse the Bruker DiaFrameMsMsWindowsTable if available
            diaFrameMsMsWindowInfo = null;
            foreach (var u in ic.UserParams)
            {
                if (u.Name.Equals(@"WindowGroup"))
                {
                    diaFrameMsMsWindowInfo ??= new Dictionary<int, List<DiaFrameMsMsWindowItem>>();
                    var line = u.Value.ToString();
                    if (string.IsNullOrEmpty(line))
                        continue;
                    var columns = line.Split(',');
                    if (int.TryParse(columns[0], NumberStyles.Any, CultureInfo.InvariantCulture, out var windowGroup) &&
                        double.TryParse(columns[1], NumberStyles.Any, CultureInfo.InvariantCulture, out var imHigh) &&
                        double.TryParse(columns[2], NumberStyles.Any, CultureInfo.InvariantCulture, out var imLow) &&
                        double.TryParse(columns[3], NumberStyles.Any, CultureInfo.InvariantCulture, out var isolationMz) &&
                        double.TryParse(columns[4], NumberStyles.Any, CultureInfo.InvariantCulture, out var isolationWidth) &&
                        double.TryParse(columns[5], NumberStyles.Any, CultureInfo.InvariantCulture, out var collisionEnergy))
                    {
                        if (!diaFrameMsMsWindowInfo.TryGetValue(windowGroup, out var list))
                        {
                            diaFrameMsMsWindowInfo.Add(windowGroup, list = new List<DiaFrameMsMsWindowItem>());
                        }
                        list.Add(new DiaFrameMsMsWindowItem(windowGroup, imLow, imHigh, isolationMz - isolationWidth / 2, isolationMz + isolationWidth / 2, collisionEnergy));
                    }
                    else
                    {
                        diaFrameMsMsWindowInfo = null;
                        throw new ArgumentException(@"unexpected format in DiaFrameMsMsWindowsTable");
                    }
                }
            }

            InstrumentConfigurationCache.Add(ic.Id, new InstrumentConfigurationCacheValues(ionSource, analyzer, detector, diaFrameMsMsWindowInfo));
        }

        public bool IsProcessedBy(string softwareName)
        {
            foreach (var softwareApp in _msDataFile.Software)
            {
                if (softwareApp.Id.Contains(softwareName))
                    return true;
            }
            return false;
        }

        public bool IsWatersLockmassSpectrum(MsDataSpectrum s)
        {
            if (!IsWatersFile)
                return false;
            if (s.IsCalibrationSpectrum)
                return true; // Explicitly labeled MS:1000928 "calibration spectrum" - authoritative, whatever the file's nativeID dialect
            return _lockmassFunction.HasValue && s.WatersFunctionNumber.HasValue &&
                   s.WatersFunctionNumber.Value >= _lockmassFunction.Value;
        }

        public IEnumerable<string> GetFileContentList()
        {
            return _msDataFile.FileDescription.FileContent.CVParams.Select(cv => cv.Name);
        }

        /// <summary>
        /// Record any instrument info found in the file, along with any Waters lockmass info we have
        /// </summary>
        public IEnumerable<MsInstrumentConfigInfo> GetInstrumentConfigInfoList()
        {
            using (_perf.CreateTimer(@"GetInstrumentConfigList"))
            {
                IList<MsInstrumentConfigInfo> configList = new List<MsInstrumentConfigInfo>();

                foreach (InstrumentConfiguration ic in _msDataFile.InstrumentConfigurations)
                {
                    var config = CreateMsInstrumentConfigInfo(ic);
                    if (config != null)
                    {
                        configList.Add(config);
                    }
                }
                return configList;
            }
        }

        private Dictionary<string, MsInstrumentConfigInfo> MsInstrumentConfigInfoCache = new Dictionary<string, MsInstrumentConfigInfo>();

        public MsInstrumentConfigInfo CreateMsInstrumentConfigInfo(InstrumentConfiguration ic)
        {
            if (ic == null)
                return null;
            if (MsInstrumentConfigInfoCache.TryGetValue(ic.Id, out var cached))
                return cached;
            string instrumentModel = null;
            string ionization;
            string analyzer;
            string detector;

            CVParam param = ic.CvParamChild(CVID.MS_instrument_model);
            if (!param.IsEmpty && param.Cvid != CVID.MS_instrument_model)
            {
                instrumentModel = param.Name;

                // if instrument model free string is present, it is probably more specific than CVID model (which may only indicate manufacturer)
                UserParam uParam = ic.UserParam(@"instrument model");
                if (HasInfo(uParam))
                {
                    instrumentModel = uParam;
                }
            }

            if (instrumentModel == null)
            {
                // If we did not find the instrument model in a CVParam it may be in a UserParam
                UserParam uParam = ic.UserParam(@"msModel");
                if (HasInfo(uParam))
                {
                    instrumentModel = uParam;
                }
                else
                {
                    UserParam uParam2 = ic.UserParam(@"instrument model");
                    if (HasInfo(uParam2))
                    {
                        instrumentModel = uParam2;
                    }
                }
            }

            // get the ionization type, analyzer and detector
            GetInstrumentConfig(ic, out ionization, out analyzer, out detector, out var diaFrameMsMsWindowDict);

            if (instrumentModel != null || ionization != null || analyzer != null || detector != null)
            {
                var result = new MsInstrumentConfigInfo(instrumentModel, ionization, analyzer, detector, diaFrameMsMsWindowDict);
                MsInstrumentConfigInfoCache.Add(ic.Id, result);
                return result;
            }
            else
                return null;
        }

        public string GetInstrumentSerialNumber()
        {
            return _msDataFile.InstrumentConfigurations.FirstOrDefault(o => o.HasCVParam(CVID.MS_instrument_serial_number))
                                                          ?.CvParam(CVID.MS_instrument_serial_number).Value.ToString();
        }

        private static bool HasInfo(UserParam uParam)
        {
            return !uParam.IsEmpty && !String.IsNullOrEmpty(uParam) &&
                   !String.Equals(@"unknown", uParam.Value.ToString().ToLowerInvariant());
        }

        public static string GetCvParamName(string cvParamAccession)
        {
            return CvLookup.CvTermInfo(cvParamAccession).ShortName;
        }

        public void GetNativeIdAndFileFormat(out string nativeIdFormatAccession, out string fileFormatAccession)
        {
            var firstSource = _msDataFile.FileDescription.SourceFiles.First(source =>
                source.HasCVParamChild(CVID.MS_nativeID_format) &&
                source.HasCVParamChild(CVID.MS_file_format));
            nativeIdFormatAccession = CvLookup.CvTermInfo(firstSource.CvParamChild(CVID.MS_nativeID_format).Cvid).Id;
            fileFormatAccession = CvLookup.CvTermInfo(firstSource.CvParamChild(CVID.MS_file_format).Cvid).Id;
        }

        public bool IsABFile
        {
            get { return _msDataFile.FileDescription.SourceFiles.Any(source => source.HasCVParam(CVID.MS_ABI_WIFF_format)); }
        }

        public bool IsMzWiffXml
        {
            get { return IsProcessedBy(@"mzWiff"); }
        }

        public bool IsAgilentFile
        {
            get { return _msDataFile.FileDescription.SourceFiles.Any(source => source.HasCVParam(CVID.MS_Agilent_MassHunter_format)); }
        }

        public bool IsThermoFile
        {
            get { return _msDataFile.FileDescription.SourceFiles.Any(source => source.HasCVParam(CVID.MS_Thermo_RAW_format)); }
        }

        private bool? _isWatersFile;

        public bool IsWatersFile
        {
            get
            {
                return _isWatersFile ??=
                    _msDataFile.FileDescription.SourceFiles.Any(source => source.HasCVParam(CVID.MS_Waters_raw_format));
            }
        }

        public bool PassEntireDiaPasefFrame
        {
            get { return _config.PassEntireDiaPasefFrame; }
        }

        /// <summary>
        /// When set, <see cref="GetSpectrum(int)"/> collects the uninterpreted CV/user parameters
        /// of the spectra it selects into <see cref="SpectrumMetadata.OtherParams"/>. Null by
        /// default, so a caller that does not ask pays neither the per-spectrum cost nor the
        /// retained memory. The full-scan viewer asks for every term of the spectra it shows;
        /// import asks for the terms its filters use and a catalog of the rest.
        /// </summary>
        public OtherParamsCapture OtherParamsCapture { get; set; }

        public bool HasDeclaredMSnSpectra
        {
            get { return _msDataFile.FileDescription.FileContent.HasCVParam(CVID.MS_MSn_spectrum); }
        }

        public bool IsWatersLockmassCorrectionCandidate
        {
            get
            {
                try
                {
                    // Has to be a .raw file, not just an mzML translation of one
                    return (FilePath.ToLowerInvariant().EndsWith(@".raw")) &&
                        IsWatersFile &&
                        _msDataFile.Run.SpectrumList != null &&
                        !_msDataFile.Run.SpectrumList.IsEmpty &&
                        !HasChromatogramData && 
                        !HasSrmSpectra;
                }
                catch (Exception)
                {
                    // Whatever that was, it wasn't a Waters file
                    return false;
                }
            }
        }

        public bool IsShimadzuFile
        {
            get { return _msDataFile.Software.Any(software => software.HasCVParamChild(CVID.MS_Shimadzu_Corporation_software)); }
        }

        private string InstrumentVendorName
        {
            get
            {
                if (IsABFile)
                    return @"Sciex";
                if (IsAgilentFile)
                    return @"Agilent";
                if (IsShimadzuFile)
                    return @"Shimadzu";
                if (IsThermoFile)
                    return @"Thermo";
                if (IsWatersFile)
                    return @"Waters";
                return null;
            }
        }

        public bool ProvidesCollisionalCrossSectionConverter
        {
            get { return SpectrumList != null && _providesConversionCCStoIonMobility; } // Checking ISpectrumList provokes initialization of ionMobility info
        }

        private SpectrumList_IonMobility IonMobilitySpectrumList
        {
            get { return SpectrumList == null ? null : _ionMobilitySpectrumList; }  // Checking ISpectrumList provokes initialization of ionMobility info
        }

        public IonMobilityValue IonMobilityFromCCS(double ccs, double mz, int charge)
        {
            return IonMobilityValue.GetIonMobilityValue(IonMobilitySpectrumList.CcsToIonMobility(ccs, mz, charge), IonMobilityUnits);
        }

        public double CCSFromIonMobilityValue(IonMobilityValue ionMobilityValue, double mz, int charge)
        {
            return ionMobilityValue.Mobility.HasValue ? IonMobilitySpectrumList.IonMobilityToCcs(ionMobilityValue.Mobility.Value, mz, charge) : 0;
        }

        public double CCSFromIonMobility(double ionMobility, double mz, int charge)
        {
            return IonMobilitySpectrumList.IonMobilityToCcs(ionMobility, mz, charge);
        }

        public eIonMobilityUnits IonMobilityUnits
        {
            get
            {
                switch (_ionMobilityUnits)
                {
                    case Pwiz.Data.MsData.Spectra.IonMobilityUnits.None:
                        return eIonMobilityUnits.none;
                    case Pwiz.Data.MsData.Spectra.IonMobilityUnits.DriftTimeMsec:
                        return eIonMobilityUnits.drift_time_msec;
                    case Pwiz.Data.MsData.Spectra.IonMobilityUnits.InverseReducedIonMobilityVsecPerCm2:
                        return eIonMobilityUnits.inverse_K0_Vsec_per_cm2;
                    case Pwiz.Data.MsData.Spectra.IonMobilityUnits.CompensationV:
                        return eIonMobilityUnits.compensation_V;
                    case Pwiz.Data.MsData.Spectra.IonMobilityUnits.WatersSonar: // Not really ion mobility, but uses IMS hardware to filter precursor m/z
                        return eIonMobilityUnits.waters_sonar;
                    default:
                        throw new InvalidDataException(string.Format(@"unknown ion mobility type {0}", _ionMobilityUnits));
                }
            }
        }

        protected virtual IChromatogramList ChromatogramList
        {
            get
            {
                return _chromatogramList = _chromatogramList ??
                    _msDataFile.Run.ChromatogramList;
            }
        }

        protected virtual ISpectrumList SpectrumList
        {
            get
            {
                if (_spectrumList == null)
                {
                    string centroidLevels = null;
                    _spectrumList = _msDataFile.Run.SpectrumList;
                    bool hasSrmSpectra = HasSrmSpectraInList();
                    if (!hasSrmSpectra)
                    {
                        if (_requireVendorCentroidedMS1 && _requireVendorCentroidedMS2)
                            centroidLevels = @"1-";
                        else if (_requireVendorCentroidedMS1)
                            centroidLevels = @"1";
                        else if (_requireVendorCentroidedMS2)
                            centroidLevels = @"2-";
                    }
                    if (centroidLevels != null && _spectrumList != null)
                    {
                        _spectrumList = new SpectrumList_PeakPicker(_spectrumList,
                            new VendorOnlyPeakDetector(), // Throws an exception when no vendor centroiding available
                            true, centroidLevels);
                    }

                    _lockmassFunction = null;
                    if (_lockmassParameters != null && !_lockmassParameters.IsEmpty  && _spectrumList != null)
                    {
#if NO_VENDOR_SUPPORT
                        // pwiz-sharp Compile-Removes SpectrumList_LockmassRefiner when the vendor
                        // licenses are not agreed, because it reaches into SpectrumList_Waters.
                        // Refuse rather than drop the correction silently: the caller asked for
                        // lockmass refinement and would otherwise get uncorrected m/z values back
                        // from a run that looks entirely normal.
                        throw new NotSupportedException(
                            "Lockmass correction was requested, but this build has no vendor" +
                            " support and ProteoWizard's lockmass refiner needs the Waters SDK." +
                            " Rebuild with -p:IAgreeToVendorLicenses=true.");
#else
                        // N.B. it's OK for lockmass wrapper to wrap centroiding wrapper, but not vice versa.
                        _spectrumList = new SpectrumList_LockmassRefiner(_spectrumList,
                            _lockmassParameters.LockmassPositive ?? 0,
                            _lockmassParameters.LockmassNegative ?? 0,
                            _lockmassParameters.LockmassTolerance ?? LockMassParameters.LOCKMASS_TOLERANCE_DEFAULT);
#endif
                    }
                    // Demultiplex after centroiding and lockmass, as msconvert orders the filters.
                    // Only a run with a scheme the demultiplexer can represent is wrapped, so the
                    // same settings can be passed for every file. The algorithm (Optimization)
                    // follows the detected scheme, whatever the settings say.
                    if (_demultiplexParams != null && _spectrumList != null && !hasSrmSpectra)
                    {
                        _demultiplexScheme = SpectrumListDemux.DetectScheme(_spectrumList, _demultiplexParams);
                        if (_demultiplexScheme != null)
                        {
                            _spectrumList = new SpectrumListDemux(_spectrumList,
                                _demultiplexParams with { Optimization = _demultiplexScheme.Optimization });
                        }
                    }
                    // Ion mobility info
                    if (_spectrumList != null) // No ion mobility for chromatogram-only files
                    {
                        _ionMobilitySpectrumList = new SpectrumList_IonMobility(_spectrumList);
                        _ionMobilityUnits = _ionMobilitySpectrumList.IonMobilityUnits;
                        _providesConversionCCStoIonMobility = _ionMobilitySpectrumList.CanConvertIonMobilityAndCcs(_ionMobilityUnits);
                    }
                    if (IsWatersFile  && _spectrumList != null && !_spectrumList.CalibrationSpectraAreOmitted && !hasSrmSpectra)
                    {
                        for (var index = 0; index < _spectrumList.Count; index++)
                        {
                            // If lockmass scans aren't already being omitted at the top level, try to filter them out here.
                            // If the first seen MS spectrum has MS1 data and function > 1 assume it's the lockspray function, 
                            // and thus to be omitted from chromatogram extraction. We've seen files where first spectrum is
                            // "electromagnetic radiation spectrum", for example, which has no MS level value.
                            // N.B. for msE data we will always assume function 3 and greater are to be omitted
                            // N.B. in all cases this assumes that any functions greater than the lockmass function are to be ignored
                            // (e.g. "electromagnetic radiation spectrum") 
                            // CONSIDER(bspratt) I really wish there was some way to communicate decisions like this to the user
                            var spectrum = _spectrumList.GetSpectrum(index, DetailLevel.FullMetadata);
                            var msLevel = GetMsLevel(spectrum);
                            if (msLevel == 1)
                            {
                                var function = MsDataSpectrum.WatersFunctionNumberFromNativeId(spectrum.Id);
                                if (function > 1)
                                    _lockmassFunction = function; // Ignore all scans in this function for chromatogram extraction purposes
                            }
                            if (msLevel.HasValue)
                            {
                                break; // This was first-seen MS spectrum
                            }
                        }
                    }

                }
                return _spectrumList;
            }
        }

        public SpectrumMetadata GetSpectrumMetadata(int spectrumIndex)
        {
            // A demultiplexed run is indexed by its demultiplexed spectra.
            var spectra = DemultiplexScheme != null ? SpectrumList : _msDataFile.Run.SpectrumList;
            return GetSpectrumMetadata(spectra.GetSpectrum(spectrumIndex, DetailLevel.FullMetadata));
        }

        /// <summary>
        /// The distinct uninterpreted CV/user parameters carried by the first <paramref name="maxSpectra"/>
        /// spectra, one entry per distinct accession and value, in the order first seen. This reports which
        /// terms a file carries, and the values they take, without importing it, so a caller can tell the
        /// user which of the ontology's terms are worth filtering on and suggest values for them, for
        /// results imported before import cataloged them. Nothing is retained per spectrum.
        /// </summary>
        public IList<SpectrumMetadataTerm> GetDistinctOtherParams(int maxSpectra, CancellationToken cancellationToken)
        {
            var seen = new HashSet<Tuple<string, string>>();
            var terms = new List<SpectrumMetadataTerm>();
            int spectrumCount = Math.Min(maxSpectra, SpectrumCount);
            for (int i = 0; i < spectrumCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var spectrum = SpectrumList.GetSpectrum(i, DetailLevel.FullMetadata);
                foreach (var term in GetOtherParams(spectrum))
                {
                    if (seen.Add(Tuple.Create(term.Accession, term.Value)))
                    {
                        terms.Add(term);
                    }
                }
            }
            return terms;
        }

        public double? GetMaxIonMobility()
        {
            return GetMaxIonMobilityInList();
        }

        public bool HasCombinedIonMobilitySpectra => SpectrumList != null && IonMobilityUnits != eIonMobilityUnits.none &&  _ionMobilitySpectrumList != null && _ionMobilitySpectrumList.HasCombinedIonMobility;

        /// <summary>
        /// True when the reader has already left calibration scans out of the spectrum list, which is
        /// what tells us not to go looking for a Waters lockmass function ourselves.
        /// </summary>
        public bool CalibrationSpectraAreOmitted => SpectrumList != null && SpectrumList.CalibrationSpectraAreOmitted;

        /// <summary>
        /// Gets the value of the MS_sample_name CV param of first sample in the MSData object, or null if there is no sample information.
        /// </summary>
        public string GetSampleId()
        {
            var samples = _msDataFile.Samples;
            if (samples.Count > 0)
            {
                var cvParam = samples[0].CvParam(CVID.MS_sample_name);
                var sampleId = (string) cvParam;
                if (sampleId.Length > 0)
                    return sampleId;
            }
            return null;
        }

        public int ChromatogramCount
        {
            get { return ChromatogramList != null ? ChromatogramList.Count : 0; }
        }

        public string GetChromatogramId(int index, out int indexId)
        {
            var cid = ChromatogramList.ChromatogramIdentity(index);            {
                indexId = cid.Index;
                return cid.Id;                
            }
        }

        private static readonly string[] msLevelOrFunctionArrayNames = { "ms level", "function" };

        public double? GetChromatogramCollisionEnergy(int chromIndex)
        {
            var chrom = ChromatogramList.GetChromatogram(chromIndex, DetailLevel.FullMetadata);
            return chrom.Precursor.Activation.CvParam(CVID.MS_collision_energy);
        }
        
        public void GetChromatogramMetadata(int chromIndex, out string id, out bool? isNegativePolarity, out double precursorMz, out double productMz)
        {
            Chromatogram chrom = ChromatogramList.GetChromatogram(chromIndex, DetailLevel.FullMetadata);
            id = chrom.Id;
            isNegativePolarity = chrom.CvParamChild(CVID.MS_scan_polarity).Cvid switch
            {
                CVID.MS_positive_scan => false,
                CVID.MS_negative_scan => true,
                _ => null
            };
            precursorMz = chrom.Precursor.IsolationWindow.CvParam(CVID.MS_isolation_window_target_m_z);
            productMz = chrom.Product.IsolationWindow.CvParam(CVID.MS_isolation_window_target_m_z);
        }

        public void GetChromatogram(int chromIndex, out string id,
            out float[] timeArray, out float[] intensityArray, bool onlyMs1OrFunction1 = false)
        {
            Chromatogram chrom = ChromatogramList.GetChromatogram(chromIndex, true);            {
                id = chrom.Id;
                var timeArrayData = chrom.GetTimeArray().Data;

                // convert time to minutes
                var timeArrayParam = chrom.GetTimeArray().CvParamChild(CVID.MS_binary_data_array);
                float timeUnitMultiple;
                switch (timeArrayParam.Units)
                {
                    case CVID.UO_nanosecond: timeUnitMultiple = 60 * 1e9f; break;
                    case CVID.UO_microsecond: timeUnitMultiple = 60 * 1e6f; break;
                    case CVID.UO_millisecond: timeUnitMultiple = 60 * 1e3f; break;
                    case CVID.UO_second: timeUnitMultiple = 60; break;
                    case CVID.UO_minute: timeUnitMultiple = 1; break;
                    case CVID.UO_hour: timeUnitMultiple = 1f / 60; break;

                    default:
                        throw new InvalidDataException($"unsupported time unit in chromatogram: {timeArrayParam.UnitsName}");
                }
                timeUnitMultiple = 1 / timeUnitMultiple;

                if (!onlyMs1OrFunction1)
                {
                    timeArray = new float[timeArrayData.Count];
                    for (int i = 0; i < timeArray.Length; ++i)
                        timeArray[i] = (float) timeArrayData[i] * timeUnitMultiple;
                    intensityArray = ToFloatArray(chrom.GetIntensityArray().Data);
                }
                else
                {
                    // get array of ms level or function for each chromatogram point
                    var msLevelOrFunctionArray = chrom.IntegerDataArrays.FirstOrDefault(o =>
                        msLevelOrFunctionArrayNames.Contains(o.CvParam(CVID.MS_non_standard_data_array).Value.ToString()));

                    // if array is missing or empty, return no chromatogram data points (because they could be from any ms level or function)
                    if (msLevelOrFunctionArray == null || msLevelOrFunctionArray.Data.Count != chrom.BinaryDataArrays[0].Data.Count)
                    {
                        timeArray = intensityArray = null;
                        return;
                    }

                    var timeList = new List<float>();
                    var intensityList = new List<float>();
                    var intensityArrayData = chrom.GetIntensityArray().Data;
                    var msLevelOrFunctionArrayData = msLevelOrFunctionArray.Data;

                    for (int i = 0; i < msLevelOrFunctionArrayData.Count; ++i)
                    {
                        if (msLevelOrFunctionArrayData[i] != 1)
                            continue;

                        timeList.Add((float) timeArrayData[i] * timeUnitMultiple);
                        intensityList.Add((float) intensityArrayData[i]);
                    }

                    // if there were no MS1 TIC points, add a placeholder so the TIC graph displays an appropriate message
                    if (timeList.Count == 0)
                    {
                        timeList.Add(0);
                        intensityList.Add(1);
                    }

                    timeArray = timeList.ToArray();
                    intensityArray = intensityList.ToArray();
                }
            }
        }

        /// <summary>
        /// Gets the retention times from the first chromatogram in the data file.
        /// Returns null if there are no chromatograms in the file.
        /// </summary>
        public double[] GetScanTimes()
        {
            using (_perf.CreateTimer(@"GetScanTimes"))
            {
                if (ChromatogramList == null || ChromatogramList.IsEmpty)
                {
                    return null;
                }
                var chromatogram = ChromatogramList.GetChromatogram(0, true);                {
                    TimeIntensityPairList timeIntensityPairList = new TimeIntensityPairList();
                    chromatogram.GetTimeIntensityPairs(ref timeIntensityPairList);
                    double[] times = new double[timeIntensityPairList.Count];
                    for (int i = 0; i < times.Length; i++)
                    {
                        times[i] = timeIntensityPairList[i].Time;
                    }
                    return times;
                }
            }
        }

        private const string MERGED_TAG = @"merged="; // Our cue that the scan in question represents 3-array IMS data

        public double[] GetTotalIonCurrent()
        {
            if (ChromatogramList == null || ChromatogramList.Count == 0)
            {
                return null;
            }
            var chromatogram = ChromatogramList.GetChromatogram(0, true);            {
                return chromatogram.GetIntensityArray()?.Data.ToArray();
            }
        }

        public abstract class QcTraceQuality
        {
            public const string Pressure = @"pressure";
            public const string FlowRate = @"volumetric flow rate";
            public static string Temperature = @"temperature";
        }

        public abstract class QcTraceUnits
        {
            public const string Intensity = @"intensity";
            public const string Pascal = @"Pa";
            public const string PoundsPerSquareInch = @"psi";
            public const string MicrolitersPerMinute = @"uL/min";
            public static string DegreeC = @"°C";
            public static string DegreeF = @"°F";
            public static string Percent = @"%";
            public static string Unknown = @"unknown";
        }

        public class QcTrace
        {
            public QcTrace(Chromatogram c)
            {
                Name = c.Id;
                Index = c.Index;
                var param = c.CvParamChild(CVID.MS_chromatogram_type);
                var chromatogramType = param.Cvid;
                var intensityArray = c.GetIntensityArray();
                var unitsCVID = CVID.CVID_Unknown;
                string unitsString = null;
                if (intensityArray != null)
                {
                    var typeParam = intensityArray.CvParamChild(CVID.MS_intensity_array);
                    unitsCVID = typeParam.Units;
                    unitsString = typeParam.UnitsName; // Default to the raw units name from MS OBO
                }

                switch (unitsCVID)
                {
                    case CVID.MS_number_of_detector_counts:
                    case CVID.CVID_Unknown:
                    {
                        var userParam = c.UserParam(@"units");
                        if (!userParam.IsEmpty)
                        {
                            unitsString = userParam; // Show custom units if provided
                        }
                        if (string.IsNullOrEmpty(unitsString) ||
                            unitsCVID == CVID.MS_number_of_detector_counts)
                        {
                            unitsString = QcTraceUnits.Intensity; // Show "intensity" instead of "" or "number of detector counts"
                        }
                        break;
                    }
                    case CVID.UO_percent:
                        unitsString = QcTraceUnits.Percent; // Show "%" instead of "percent"
                        break;
                    case CVID.UO_pounds_per_square_inch:
                        unitsString = QcTraceUnits.PoundsPerSquareInch; // Show "psi" instead of "pounds per square inch"
                        break;
                    case CVID.UO_pascal:
                        unitsString = QcTraceUnits.Pascal; // Show "Pa" instead of "pascal"
                        break;
                    case CVID.UO_microliters_per_minute:
                        unitsString = QcTraceUnits.MicrolitersPerMinute; // Show "uL/min" instead of "microliters per minute"
                        break;
                    case CVID.UO_degree_Celsius:
                        unitsString = QcTraceUnits.DegreeC; // Show "°C" instead of "degree Celsius"
                        break;
                    case CVID.UO_degree_Fahrenheit:
                        unitsString = QcTraceUnits.DegreeF; // Show "°F" instead of "degree Fahrenheit"
                        break;
                }

                if (chromatogramType == CVID.MS_pressure_chromatogram)
                {
                    MeasuredQuality = QcTraceQuality.Pressure;
                }
                else if (chromatogramType == CVID.MS_flow_rate_chromatogram)
                {
                    MeasuredQuality = QcTraceQuality.FlowRate;
                }
                else if (chromatogramType == CVID.MS_temperature_chromatogram)
                {
                    MeasuredQuality = QcTraceQuality.Temperature;
                }
                else // Generalized chromatogram, or absorption chromatogram, or emission chromatogram, etc - probably best to use the name directly
                {
                    MeasuredQuality = Name;
                }

                IntensityUnits = string.IsNullOrEmpty(unitsString) ? QcTraceUnits.Unknown : unitsString;
                Times = c.GetTimeArray().Data.ToArray();
                Intensities = c.BinaryDataArrays[1].Data.ToArray();
            }

            public string Name { get; private set; }
            public int Index { get; private set; }
            public double[] Times { get; private set; }
            public double[] Intensities { get; private set; }
            public string MeasuredQuality { get; private set; }
            public string IntensityUnits { get; private set; }

            public string TypeWithUnits()
            {
                string CapitalizeFirst(string str)
                {
                    if (string.IsNullOrEmpty(str))
                        return str;
                    if (str.Length == 1)
                        return str.ToUpper();
                    return char.ToUpper(str[0]) + str.Substring(1);
                }

                var type = MeasuredQuality;
                var units = IntensityUnits;

                // if units are not unknown, prefer those to any potentially buried in a custom MeasuredQuality
                if (!string.IsNullOrEmpty(units) && !units.Equals(@"unknown", StringComparison.OrdinalIgnoreCase))
                {
                    // Strip any existing units from MeasuredQuality
                    // e.g. "Pressure (psi)" or "Pressure [bar]" becomes just "Pressure"
                    // Only strip if the parentheses/brackets are at the end
                    if (type.EndsWith(")"))
                    {
                        int openParen = type.LastIndexOf('(');
                        if (openParen > 0)
                        {
                            type = type.Substring(0, openParen).TrimEnd();
                        }
                    }
                    else if (type.EndsWith("]"))
                    {
                        int openBracket = type.LastIndexOf('[');
                        if (openBracket > 0)
                        {
                            type = type.Substring(0, openBracket).TrimEnd();
                        }
                    }

                    // Now format with proper units
                    if (units == QcTraceUnits.Intensity)
                    {
                        return CapitalizeFirst(units);
                    }
                    else
                    {
                        return $"{CapitalizeFirst(type)} ({units})";
                    }
                }

                // If units are empty, unknown, or null, return just the type
                return CapitalizeFirst(type);
            }
        }

        public List<QcTrace> GetQcTraces()
        {
            if (ChromatogramList == null || ChromatogramList.Count == 0)
                return null;

            // some readers may return empty chromatograms at detail levels below FullMetadata
            DetailLevel minDetailLevel = DetailLevel.InstantMetadata;
            if (ChromatogramList.GetChromatogram(0, minDetailLevel).IsEmpty)
                minDetailLevel = DetailLevel.FullMetadata;

            var result = new List<QcTrace>();
            for (int i = 0; i < ChromatogramList.Count; ++i)
            {
                var chromMetaData = ChromatogramList.GetChromatogram(i, minDetailLevel);                {
                    // Skip over TIC, BPC, SIC, SIM, SRM, etc as they are not QC traces
                    var cvParamChild = chromMetaData.CvParamChild(CVID.MS_ion_current_chromatogram);
                    if (cvParamChild.Cvid != CVID.CVID_Unknown)
                        continue;
                }

                var chromatogram = ChromatogramList.GetChromatogram(i, true);                {
                    result.Add(new QcTrace(chromatogram));
                }
            }
            return result;
        }

        /// <summary>
        /// Walks the spectrum list, and fills in the retention time and MS level of each scan.
        /// Some data files do not have any chromatograms in them, so GetScanTimes
        /// cannot be used.
        /// </summary>
        public void GetScanTimesAndMsLevels(CancellationToken cancellationToken, out double[] times, out byte[] msLevels)
        {
            times = new double[SpectrumCount];
            msLevels = new byte[times.Length];
            for (int i = 0; i < times.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var spectrum = SpectrumList.GetSpectrum(i);                {
                    var scanTime = spectrum.ScanList.Scans[0].CvParam(CVID.MS_scan_start_time);
                    var msLevel = spectrum.CvParam(CVID.MS_ms_level);
                    times[i] = scanTime.TimeInSeconds();
                    msLevels[i] = (byte) (int) msLevel;
                }
            }
        }

        public int SpectrumCount
        {
            get { return SpectrumList != null ? SpectrumList.Count : 0; }
        }

        [Obsolete("Use the SpectrumCount property instead")]
        public int GetSpectrumCount()
        {
            return SpectrumCount;
        }

        public int GetSpectrumIndex(string id)
        {
            int index = SpectrumList.FindAbbreviated(id);
            if (0 > index || index >= SpectrumList.Count)
                return -1;
            return index;
        }
/* obsolete?
        public void GetSpectrum(int spectrumIndex, out double[] mzArray, out double[] intensityArray)
        {
            var spectrum = GetSpectrum(spectrumIndex);
            mzArray = spectrum.Mzs;
            intensityArray = spectrum.Intensities;
        }
*/
        public MsDataSpectrum GetSpectrum(int spectrumIndex)
        {
            using (_perf.CreateTimer(@"GetSpectrum(index)"))
            {
                if (_scanCache != null)
                {
                    MsDataSpectrum returnSpectrum;
                    // check the scan for this cache
                    if (!_scanCache.TryGetSpectrum(spectrumIndex, out returnSpectrum))
                    {
                        // spectrum not in the cache, pull it from the file
                        returnSpectrum = GetSpectrum(SpectrumList.GetSpectrum(spectrumIndex, true), spectrumIndex, true);
                        // add it to the cache
                        _scanCache.Add(spectrumIndex, returnSpectrum);
                    }
                    return returnSpectrum;
                }
                // Avoid wrapping the same cached Spectrum twice
                if (_lastSpectrumInfo != null && spectrumIndex == _lastScanIndex)
                    return _lastSpectrumInfo;
                var spectrum = GetCachedSpectrum(spectrumIndex, true);
                _lastSpectrumInfo = GetSpectrum(spectrum, spectrumIndex, true);
                // The arrays now belong to _lastSpectrumInfo, so a later request for this
                // spectrum's binary data has to read it again
                _lastSpectrumArraysDetached = true;
                return _lastSpectrumInfo;
            }
        }

        private BinaryDataArray FindIonMobilityArray(Spectrum s)
        {
            BinaryDataArray data = null;
            // Remember where the ion mobility value came from and continue getting it from the
            // same place throughout the file. Trying to get an ion mobility value from a CVID
            // where there is none can be slow.
            if (_cvidIonMobility.HasValue)
            {
                if (_cvidIonMobility.Value != CVID.CVID_Unknown)
                    data = s.GetArrayByCvid(_cvidIonMobility.Value);
            }
            else
            {
                switch (IonMobilityUnits)
                {
                    case eIonMobilityUnits.waters_sonar:
                    case eIonMobilityUnits.drift_time_msec:
                        data = TryGetIonMobilityArray(s, CVID.MS_raw_ion_mobility_array, ref _cvidIonMobility);
                        if (data == null)
                        {
                            data = TryGetIonMobilityArray(s, CVID.MS_scanning_quadrupole_position_lower_bound_m_z_array, ref _cvidIonMobility);
                            if (data == null)
                            {
                                data = TryGetIonMobilityArray(s, CVID.MS_mean_ion_mobility_drift_time_array, ref _cvidIonMobility);
                                if (data == null)
                                {
                                    data = TryGetIonMobilityArray(s, CVID.MS_raw_ion_mobility_drift_time_array, ref _cvidIonMobility);
                                    if (data == null && HasCombinedIonMobilitySpectra && !s.Id.Contains(MERGED_TAG))
                                    {
                                        _cvidIonMobility = null; // We can't learn anything from a lockmass spectrum that has no IMS
                                        return null;
                                    }
                                }
                            }
                        }
                        break;
                    case eIonMobilityUnits.inverse_K0_Vsec_per_cm2:
                        data = TryGetIonMobilityArray(s, CVID.MS_mean_inverse_reduced_ion_mobility_array, ref _cvidIonMobility);
                        if (data == null)
                            // pwiz-sharp's combined non-centroid Bruker reader labels the mean 1/K0
                            // array as MS_mean_ion_mobility_array (MS:1002816, unit Vs/cm2), where the
                            // C++ reader always used MS_mean_inverse_reduced_ion_mobility_array. Same
                            // payload (per-peak 1/K0), so accept it here too for the inverse-K0 case.
                            data = TryGetIonMobilityArray(s, CVID.MS_mean_ion_mobility_array, ref _cvidIonMobility);
                        if (data == null)
                            data = TryGetIonMobilityArray(s, CVID.MS_raw_inverse_reduced_ion_mobility_array, ref _cvidIonMobility);
                        break;
//                    default:
//                        throw new InvalidDataException(string.Format(@"mobility type {0} does not support ion mobility arrays", IonMobilityUnits));
                }

                if (data == null)
                    _cvidIonMobility = CVID.CVID_Unknown;
            }

            return data;
        }

        private BinaryDataArray TryGetIonMobilityArray(Spectrum s, CVID cvid, ref CVID? cvidIonMobility)
        {
            var array = s.GetArrayByCvid(cvid);
            if (array == null)
                return null;
            cvidIonMobility = cvid;
            return array;
        }

        // detach: true to take the binary arrays from the spectrum instead of copying them.
        // The caller must not read the spectrum's arrays again. A spectrum its list keeps for
        // later reads is always copied.
        private MsDataSpectrum GetSpectrum(Spectrum spectrum, int spectrumIndex, bool detach = false)
        {
            if (spectrum != null && spectrum.RetainedByList)
                detach = false;
            if (spectrum == null)
            {
                return new MsDataSpectrum();
            }
            string idText = spectrum.Id;
            if (idText.Trim().Length == 0)
            {
                throw new ArgumentException(string.Format(@"Empty spectrum ID (and index = {0}) for scan {1}",
                    spectrum.Index, spectrumIndex)); 
            }
            // Start building properties object here.
            bool expectIonMobilityValue = IonMobilityUnits != eIonMobilityUnits.none;
            var msDataSpectrum = new MsDataSpectrum
            {
                Id = _trimNativeID ? Id.Abbreviate(idText) : idText,
                IsCalibrationSpectrum = spectrum.HasCVParam(CVID.MS_calibration_spectrum),
                // Waters-only question, and parsing the id allocates - skip it for every other vendor
                WatersFunctionNumber = IsWatersFile ? MsDataSpectrum.WatersFunctionNumberFromNativeId(idText) : null,
                Level = GetMsLevel(spectrum) ?? 0,
                Index = spectrum.Index,
                RetentionTime = GetStartTime(spectrum),
                PrecursorsByMsLevel = GetPrecursorsByMsLevel(spectrum),
                Centroided = IsCentroided(spectrum),
                NegativeCharge = NegativePolarity(spectrum),
                ScanDescription = GetScanDescription(spectrum),
                Metadata = GetSpectrumMetadata(spectrum)
            };
            var otherParamsCapture = OtherParamsCapture;
            if (otherParamsCapture != null && msDataSpectrum.Metadata != null &&
                otherParamsCapture.ShouldCapture(msDataSpectrum.Metadata))
            {
                msDataSpectrum.Metadata = msDataSpectrum.Metadata.ChangeOtherParams(
                    otherParamsCapture.Capture(GetOtherParams(spectrum)));
            }
            var spectrumScanList = spectrum.ScanList;
            var scans = spectrumScanList.Scans;
            if (IonMobilityUnits == eIonMobilityUnits.inverse_K0_Vsec_per_cm2)
            {
                msDataSpectrum.WindowGroup = GetWindowGroup(spectrum) ?? 0; // For Bruker diaPASEF
                msDataSpectrum.IsFullFrameDiaPasef = _config.PassEntireDiaPasefFrame && msDataSpectrum.WindowGroup > 0;
            }

            if (expectIonMobilityValue)
            {
                // Note the range actually measured (for zero vs missing value determination)
                var param = spectrum.UserParam(@"ion mobility lower limit");
                if (!param.IsEmpty)
                {
                    msDataSpectrum.IonMobilityMeasurementRangeLow = param;
                    param = spectrum.UserParam(@"ion mobility upper limit");
                    msDataSpectrum.IonMobilityMeasurementRangeHigh = param;
                }
            }

            if (spectrum.BinaryDataArrays.Count <= 1)
            {
                msDataSpectrum.SetArrays(Array.Empty<double>(), Array.Empty<double>());
                if (expectIonMobilityValue)
                {
                    msDataSpectrum.IonMobility = GetIonMobility(spectrum);
                }
            }
            else
            {
                try
                {
                    var mzs = TakeData(spectrum.GetMZArray(), detach, out int mzCount);
                    var intensities = TakeData(spectrum.GetIntensityArray(), detach, out int intensityCount);
                    var ionMobilityArray = FindIonMobilityArray(spectrum);
                    int ionMobilityCount = mzCount;
                    var ionMobilities = ionMobilityArray == null ? null : TakeData(ionMobilityArray, detach, out ionMobilityCount);
                    if (intensityCount == mzCount && ionMobilityCount == mzCount)
                        msDataSpectrum.SetBuffers(mzs, intensities, ionMobilities, mzCount);
                    else
                    {
                        // Arrays of different lengths: keep each one whole, as before buffers
                        Array.Resize(ref mzs, mzCount);
                        Array.Resize(ref intensities, intensityCount);
                        if (ionMobilities != null)
                            Array.Resize(ref ionMobilities, ionMobilityCount);
                        msDataSpectrum.SetArrays(mzs, intensities, ionMobilities);
                    }

                    if (msDataSpectrum.HasIonMobilities)
                    {
                        // One more linear walk should be fine, given how much copying and walking gets done
                        double min = double.MaxValue, max = double.MinValue;
                        var ionMobilityBuffer = msDataSpectrum.IonMobilityBuffer;
                        // ionMobilityCount, not PeakCount: when the lengths differ the arrays are
                        // kept whole and PeakCount is the m/z length
                        for (int i = 0; i < ionMobilityCount; i++)
                        {
                            min = Math.Min(min, ionMobilityBuffer[i]);
                            max = Math.Max(max, ionMobilityBuffer[i]);
                        }
                        msDataSpectrum.MinIonMobility = min;
                        msDataSpectrum.MaxIonMobility = max;
                    }
                    else if (expectIonMobilityValue)
                    {
                        msDataSpectrum.IonMobility = GetIonMobility(spectrum);
                    }

                    if (msDataSpectrum.Level == 1 && _config.SimAsSpectra &&
                            scans[0].ScanWindows.Count > 0)
                    {
                        msDataSpectrum.Precursors = ImmutableList.ValueOf(GetMs1Precursors(spectrum));
                    }

                    msDataSpectrum.SourceFilePath = FilePath;
                    if(spectrum.ScanList.Scans.Count > 0)
                        msDataSpectrum.InstrumentInfo = CreateMsInstrumentConfigInfo(spectrum.ScanList.Scans[0].InstrumentConfiguration); 
                    msDataSpectrum.InstrumentSerialNumber = GetInstrumentSerialNumber();
                    msDataSpectrum.InstrumentVendor = InstrumentVendorName;

                    return msDataSpectrum;
                }
                catch (NullReferenceException)
                {
                }
            }
            return msDataSpectrum;
        }

        // UserParam name that indicates that scan window bounds were obtained
        // from centroided data and therefore do not represent the entire
        // range that was monitored
        private const string CENTROIDED_MIN_MAX = @"centroided min/max";
        private SpectrumMetadata GetSpectrumMetadata(Spectrum spectrum)
        {
            if (spectrum == null)
            {
                return null;
            }

            var retentionTime = GetStartTime(spectrum);
            if (!retentionTime.HasValue)
            {
                return null;
            }
            var metadata = new SpectrumMetadata(Id.Abbreviate(spectrum.Id), retentionTime.Value);
            var precursorsByMsLevel = new List<IEnumerable<SpectrumPrecursor>>();
            foreach (var level in GetPrecursorsByMsLevel(spectrum))
            {
                List<SpectrumPrecursor> spectrumPrecursors = new List<SpectrumPrecursor>();
                foreach (var msPrecursor in level)
                {
                    if (msPrecursor.IsolationMz.HasValue)
                    {
                        var spectrumPrecursor = new SpectrumPrecursor(msPrecursor.IsolationMz.Value)
                            .ChangeCollisionEnergy(msPrecursor.PrecursorCollisionEnergy)
                            .ChangeDissociationMethod(msPrecursor.DissociationMethod);
                        
                        if (msPrecursor.IsolationWindowLower.HasValue && msPrecursor.IsolationWindowUpper.HasValue)
                        {
                            spectrumPrecursor = spectrumPrecursor.ChangeIsolationWindowWidth(
                                msPrecursor.IsolationWindowLower.Value,
                                msPrecursor.IsolationWindowUpper.Value);
                        }
                        spectrumPrecursors.Add(spectrumPrecursor);
                    }
                }
                precursorsByMsLevel.Add(spectrumPrecursors);
            }
            metadata = metadata.ChangePrecursors(precursorsByMsLevel);
            metadata = metadata.ChangeScanDescription(GetScanDescription(spectrum));
            metadata = metadata.ChangePresetScanConfiguration(GetPresetScanConfiguration(spectrum));
            var instrumentConfig = spectrum.ScanList.Scans.FirstOrDefault()?.InstrumentConfiguration;
            if (instrumentConfig != null)
            {
                GetInstrumentConfig(instrumentConfig, out _, out string analyzer, out _, out _);
                if (analyzer != null)
                {
                    metadata = metadata.ChangeAnalyzer(analyzer);
                }
            }
            IonMobilityValue ionMobilityValue = GetIonMobility(spectrum);
            if (ionMobilityValue != null)
            {
                if (ionMobilityValue.Units == eIonMobilityUnits.compensation_V)
                {
                    metadata = metadata.ChangeCompensationVoltage(ionMobilityValue.Mobility);
                }
            }
            double? scanWindowLowerLimit = null;
            double? scanWindowUpperLimit = null;
            foreach (var scan in spectrum.ScanList.Scans)
            {
                foreach (var window in scan.ScanWindows)
                {
                    if (!window.UserParam(CENTROIDED_MIN_MAX).IsEmpty)
                    {
                        // min/max values obtained from centroided data are unreliable
                        continue;
                    }
                    var cvParamLowerLimit = window.CvParam(CVID.MS_scan_window_lower_limit);
                    // IsEmpty, not null: CvParam returns an empty CVParam when the term is absent, and
                    // an empty one converts to 0.0, which would record a scan window starting at zero
                    if (!cvParamLowerLimit.IsEmpty)
                    {
                        double windowStart = cvParamLowerLimit;
                        if (scanWindowLowerLimit == null || windowStart < scanWindowLowerLimit)
                        {
                            scanWindowLowerLimit = windowStart;
                        }
                    }

                    var cvParamUpperLimit = window.CvParam(CVID.MS_scan_window_upper_limit);
                    // IsEmpty, not null, as above
                    if (!cvParamUpperLimit.IsEmpty)
                    {
                        double windowEnd = cvParamUpperLimit;
                        if (scanWindowUpperLimit == null || windowEnd > scanWindowUpperLimit)
                        {
                            scanWindowUpperLimit = windowEnd;
                        }
                    }
                }
            }

            if (scanWindowLowerLimit.HasValue && scanWindowUpperLimit.HasValue)
            {
                metadata = metadata.ChangeScanWindow(scanWindowLowerLimit.Value, scanWindowUpperLimit.Value);
            }

            metadata = metadata.ChangeTotalIonCurrent(GetTotalIonCurrent(spectrum));
            metadata = metadata.ChangeInjectionTime(GetInjectionTime(spectrum));
            metadata = metadata.ChangeSourceOffsetVoltage(GetSourceOffsetVoltage(spectrum));
            metadata = metadata.ChangeConstantNeutralLoss(GetConstantNeutralLoss(spectrum));
            return metadata;
        }

        // CVIDs that GetSpectrumMetadata (and the GetSpectrum helpers) already interpret
        // into typed fields, so they are left out of the catch-all OtherParams bag to avoid
        // showing the same information twice.
        private static readonly HashSet<CVID> INTERPRETED_CVIDS = new HashSet<CVID>
        {
            CVID.MS_ms_level,
            CVID.MS_scan_start_time,
            CVID.MS_total_ion_current,
            CVID.MS_ion_injection_time,
            CVID.MS_offset_voltage,
            CVID.MS_preset_scan_configuration,
            CVID.MS_scan_window_lower_limit,
            CVID.MS_scan_window_upper_limit,
            CVID.MS_positive_scan,
            CVID.MS_negative_scan,
            CVID.MS_centroid_spectrum,
            CVID.MS_profile_spectrum,
            CVID.MS_ion_mobility_drift_time,
            CVID.MS_inverse_reduced_ion_mobility,
            CVID.MS_FAIMS_compensation_voltage,
            CVID.MS_analyzer_scan_offset,
            CVID.MS_constant_neutral_gain_spectrum
        };

        // User-param names that other parts of the reader already interpret.
        private static readonly HashSet<string> INTERPRETED_USER_PARAMS = new HashSet<string>
        {
            @"scan description",
            @"drift time",
            @"windowGroup",
            @"WindowGroup",
            @"ion mobility lower limit",
            @"ion mobility upper limit",
            CENTROIDED_MIN_MAX
        };

        // Roots under which the PSI-MS controlled vocabulary groups the per-spectrum and per-scan
        // cvParams. A term belongs in the spectrum-filter catalog when it (transitively) is_a one of
        // these and is a leaf (not itself a parent - see below), is not obsolete, and is not already
        // interpreted into one of Skyline's typed fields. Every such leaf term is something the filter
        // can act on (numeric or string terms by value, flag terms by presence), so all are offered;
        // only the ontology's grouping/category nodes are excluded.
        private static readonly HashSet<CVID> SPECTRUM_LEVEL_CV_ROOTS = new HashSet<CVID>
        {
            CVID.MS_spectrum_property,   // MS:1003058
            CVID.MS_spectrum_attribute,  // MS:1000499
            CVID.MS_scan_attribute       // MS:1000503
        };

        /// <summary>
        /// The uninterpreted mzML CV terms that can appear on a spectrum or scan, enumerated from the
        /// controlled vocabulary compiled into ProteoWizard, so the spectrum-filter editor can offer them
        /// without first reading data. Excludes obsolete terms and the terms Skyline interprets into its
        /// own typed fields. Vendor userParams are not in the vocabulary and so are not included here
        /// (they are discovered from imported data instead). Each entry carries the term's accession,
        /// name, definition, and the type of value the ontology says it takes.
        /// </summary>
        public static IList<SpectrumCvTerm> GetSpectrumCvTermCatalog()
        {
            return CatalogHolder.Catalog;
        }

        /// <summary>
        /// Lazily builds the CV term catalog on first use. Relying on the CLR's thread-safe type
        /// initialization for a nested type is simpler than an explicit lock; the catalog is a read-only
        /// view so the shared instance can't be mutated.
        /// </summary>
        private static class CatalogHolder
        {
            public static readonly IList<SpectrumCvTerm> Catalog = BuildSpectrumCvTermCatalog();
        }

        private static IList<SpectrumCvTerm> BuildSpectrumCvTermCatalog()
        {
            // A term that is a parent of some other term is a grouping/category node in the ontology
            // ("spectrum property", "scan attribute", "spectrum aggregation type", ...), not a measurable
            // per-spectrum value, so only leaf terms are offered.
            // AllCvids comes from Enum.GetValues, which repeats a value once per enum alias
            // (e.g. MS_enhanced_resolution_scan = MS_zoom_scan), so take each term once.
            var cvids = CvLookup.AllCvids.Distinct().ToList();
            var parentTerms = new HashSet<CVID>();
            foreach (var cvid in cvids)
            {
                foreach (CVID parent in CvLookup.CvTermInfo(cvid).ParentsIsA)
                {
                    parentTerms.Add(parent);
                }
            }

            var isSpectrumLevel = new Dictionary<CVID, bool>();
            var catalog = new List<SpectrumCvTerm>();
            foreach (var cvid in cvids)
            {
                if (INTERPRETED_CVIDS.Contains(cvid) || parentTerms.Contains(cvid))
                {
                    continue;
                }
                var info = CvLookup.CvTermInfo(cvid);
                if (info.IsObsolete)
                {
                    continue;
                }
                if (IsSpectrumLevelCvTerm(cvid, isSpectrumLevel))
                {
                    catalog.Add(new SpectrumCvTerm(info.Id, info.Name, CleanDefinition(info.Def), info.ValueType));
                }
            }
            return catalog.AsReadOnly();
        }

        private static bool IsSpectrumLevelCvTerm(CVID cvid, Dictionary<CVID, bool> memo)
        {
            if (SPECTRUM_LEVEL_CV_ROOTS.Contains(cvid))
            {
                return true;
            }
            if (memo.TryGetValue(cvid, out var cached))
            {
                return cached;
            }

            // Record false before recursing so a cycle in the is_a graph cannot recurse forever.
            memo[cvid] = false;
            bool result = false;
            foreach (CVID parent in CvLookup.CvTermInfo(cvid).ParentsIsA)
            {
                if (IsSpectrumLevelCvTerm(parent, memo))
                {
                    result = true;
                    break;
                }
            }
            memo[cvid] = result;
            return result;
        }

        /// <summary>
        /// Collects the spectrum's CV and user parameters that Skyline does not otherwise
        /// interpret, so the full-scan viewer can show them. Walks the spectrum, its scans,
        /// and their scan windows; instrument-configuration parameters (analyzer, detector,
        /// etc.) are interpreted elsewhere and intentionally not included here.
        /// </summary>
        private static List<SpectrumMetadataTerm> GetOtherParams(Spectrum spectrum)
        {
            var terms = new List<SpectrumMetadataTerm>();
            // Keyed by accession/name only: a term is shown once (first value wins). Terms repeated
            // across scan windows with differing values are vanishingly rare for the params walked here.
            var seen = new HashSet<string>();
            AddCvParams(terms, seen, spectrum.Params.CVParams);
            AddUserParams(terms, seen, spectrum.Params.UserParams);
            foreach (var scan in spectrum.ScanList.Scans)
            {
                AddCvParams(terms, seen, scan.CVParams);
                AddUserParams(terms, seen, scan.UserParams);
                foreach (var window in scan.ScanWindows)
                {
                    AddCvParams(terms, seen, window.CVParams);
                }
            }
            return terms;
        }

        private static void AddCvParams(List<SpectrumMetadataTerm> terms, HashSet<string> seen, IEnumerable<CVParam> cvParams)
        {
            foreach (CVParam param in cvParams)
            {
                if (param.IsEmpty || INTERPRETED_CVIDS.Contains(param.Cvid))
                {
                    continue;
                }
                var termInfo = GetTermStrings(param.Cvid);
                if (!seen.Add(termInfo.Id))
                {
                    continue;
                }
                string value = param.Value;
                bool hasUnit = param.Units != CVID.CVID_Unknown;
                var unitInfo = hasUnit ? GetTermStrings(param.Units) : default;
                terms.Add(new SpectrumMetadataTerm(termInfo.Id, termInfo.Name, value, unitInfo.Name, unitInfo.Id,
                    termInfo.Definition));
            }
        }

        private static readonly ConcurrentDictionary<CVID, (string Id, string Name, string Definition)> TERM_STRINGS =
            new ConcurrentDictionary<CVID, (string Id, string Name, string Definition)>();

        /// <summary>
        /// A term's accession, name and cleaned definition, looked up once per term rather than once per
        /// spectrum, so every spectrum carrying the term shares the same strings.
        /// </summary>
        private static (string Id, string Name, string Definition) GetTermStrings(CVID cvid)
        {
            return TERM_STRINGS.GetOrAdd(cvid, id =>
            {
                var info = CvLookup.CvTermInfo(id);
                return (info.Id, info.Name, CleanDefinition(info.Def));
            });
        }

        private static void AddUserParams(List<SpectrumMetadataTerm> terms, HashSet<string> seen, IEnumerable<UserParam> userParams)
        {
            foreach (UserParam param in userParams)
            {
                if (param.IsEmpty || INTERPRETED_USER_PARAMS.Contains(param.Name))
                {
                    continue;
                }
                if (!seen.Add(param.Name))
                {
                    continue;
                }
                string value = param.Value;
                var unitInfo = param.Units == CVID.CVID_Unknown ? null : CvLookup.CvTermInfo(param.Units);
                terms.Add(new SpectrumMetadataTerm(param.Name, param.Name, value, unitInfo?.Name, unitInfo?.Id));
            }
        }

        /// <summary>
        /// Extracts the human-readable definition from a controlled-vocabulary term's OBO
        /// definition, which is stored as: "definition text" [xref, ...]. Returns just the
        /// quoted text, or null when there is no usable definition.
        /// </summary>
        private static string CleanDefinition(string definition)
        {
            if (string.IsNullOrEmpty(definition))
            {
                return null;
            }
            definition = definition.Trim();
            int firstQuote = definition.IndexOf('"');
            int lastQuote = definition.LastIndexOf('"');
            if (firstQuote >= 0 && lastQuote > firstQuote)
            {
                return definition.Substring(firstQuote + 1, lastQuote - firstQuote - 1);
            }
            // No surrounding quotes: drop any trailing bracketed reference list.
            int bracket = definition.LastIndexOf('[');
            if (bracket > 0)
            {
                definition = definition.Substring(0, bracket).Trim();
            }
            return definition.Length == 0 ? null : definition;
        }

        public bool HasSrmSpectra
        {
            get { return HasSrmSpectraInList(); }
        }

        public bool HasIonMobilitySpectra
        {
            get { return HasIonMobilitySpectraInList(); }
        }

        public bool HasChromatogramData
        {
            get
            {
                var len = ChromatogramCount;
                
                for (var i = 0; i < len; i++)
                {
                    var id = GetChromatogramId(i, out _);

                    if (IsSingleIonCurrentId(id))
                        return true;
                }
                return false;
            }
        }

        private bool HasSrmSpectraInList()
        {
            if (_spectrumList == null || _spectrumList.Count == 0)
                return false;

            if (_msDataFile.FileDescription.FileContent.HasCVParam(CVID.MS_SRM_spectrum))
                return true;

            // If the first spectrum is not SRM, the others will not be either
            var spectrum = _spectrumList.GetSpectrum(0);            {
                return IsSrmSpectrum(spectrum);
            }
        }

        private bool HasIonMobilitySpectraInList()
        {
            if (IonMobilitySpectrumList == null || IonMobilitySpectrumList.Count == 0)
                return false;

            // Assume that if any spectra have ion mobility info, all do
            var spectrum = IonMobilitySpectrumList.GetSpectrum(0);            {
                return GetIonMobility(spectrum).HasValue;
            }
        }

        public bool IsWatersSonarData()
        {
            if (IonMobilitySpectrumList == null || IonMobilitySpectrumList.Count == 0)
                return false;
            return IonMobilitySpectrumList.IsWatersSonarData;
        }

        // Waters SONAR mode uses ion mobility hardware to filter on m/z and reports the results as bins
        public Tuple<int, int> SonarMzToBinRange(double mz, double tolerance)
        {
            int low = -1, high = -1;
            if (IonMobilitySpectrumList != null)
            {
                IonMobilitySpectrumList.SonarMzToBinRange(mz, tolerance, out low, out high);
            }
            return new Tuple<int, int>(low, high);
        }

        public double SonarBinToPrecursorMz(int bin)
        {
            double result = 0;
            IonMobilitySpectrumList?.SonarBinToPrecursorMz(bin, out result); // Returns average of m/z range associated with bin, really only useful for display
            return result;
        }

        private double? GetMaxIonMobilityInList()
        {
            if (IonMobilitySpectrumList == null || IonMobilitySpectrumList.Count == 0)
                return null;

            // Assume that if any spectra have ion mobility values, all do, and all are same range
            double? maxIonMobility = null;
            for (var i = 0; i < IonMobilitySpectrumList.Count; i++)
            {
                var spectrum = IonMobilitySpectrumList.GetSpectrum(i, true);                {
                    var ionMobilities = FindIonMobilityArray(spectrum)?.Data;
                    var ionMobility =
                        ionMobilities != null ? IonMobilityValue.GetIonMobilityValue(ionMobilities.Max(), IonMobilityUnits) : GetIonMobility(spectrum);
                    if (!ionMobility.HasValue)
                    {
                        // Assume that if first few regular scans are without IM info, they are all without IM info
                        if (i < 20 || IsWatersLockmassSpectrum(GetSpectrum(spectrum, i)))
                            continue;  // In SONAR data, lockmass scan without IM info doesn't mean there's no IM info
                        if (!maxIonMobility.HasValue)
                            return null; 
                    }
                    if (!maxIonMobility.HasValue)
                    {
                        maxIonMobility = ionMobility.Mobility;
                        if (ionMobilities != null)
                        {
                            break; // 3-array representation, we've seen the range in one go
                        }
                    }
                    else if (Math.Abs(ionMobility.Mobility??0) < Math.Abs(maxIonMobility.Value))
                    {
                        break;  // We've cycled 
                    }
                    else
                    {
                        maxIonMobility = ionMobility.Mobility;
                    }
                }
            }
            return maxIonMobility;
        }

        /// <summary>
        /// Highly probable that we'll look at the same scan several times for different metadata
        /// </summary>
        private int _lastScanIndex = -1;
        private DetailLevel _lastDetailLevel;
        private Spectrum _lastSpectrum;
        private MsDataSpectrum _lastSpectrumInfo;
        private bool _lastSpectrumArraysDetached;
        private Spectrum GetCachedSpectrum(int scanIndex, DetailLevel detailLevel)
        {
            if (scanIndex != _lastScanIndex || detailLevel > _lastDetailLevel || _lastSpectrum == null ||
                (_lastSpectrumArraysDetached && detailLevel == DetailLevel.FullData))
            {
                _lastScanIndex = scanIndex;
                _lastDetailLevel = detailLevel;
                _lastSpectrum = SpectrumList.GetSpectrum(_lastScanIndex, _lastDetailLevel);
                _lastSpectrumInfo = null;
                _lastSpectrumArraysDetached = false;
            }
            return _lastSpectrum;
        }
        private Spectrum GetCachedSpectrum(int scanIndex, bool getBinaryData)
        {
            return GetCachedSpectrum(scanIndex, getBinaryData ? DetailLevel.FullData : DetailLevel.FullMetadata);
        }

        public MsDataSpectrum GetSrmSpectrum(int scanIndex)
        {
            var spectrum = GetCachedSpectrum(scanIndex, true);
            {
                return GetSpectrum(IsSrmSpectrum(spectrum) ? spectrum : null, scanIndex);
            }
        }

        public string GetSpectrumId(int scanIndex)
        {
            return SpectrumList.SpectrumIdentity(scanIndex).Id;
        }

        public bool IsCentroided(int scanIndex)
        {
            var spectrum = GetCachedSpectrum(scanIndex, false);
            {
                return IsCentroided(spectrum);
            }
        }

        private static bool IsCentroided(Spectrum spectrum)
        {
            return spectrum.HasCVParam(CVID.MS_centroid_spectrum);
        }

        private static bool NegativePolarity(Spectrum spectrum)
        {
            var param = spectrum.CvParamChild(CVID.MS_scan_polarity);
            if (param.IsEmpty)
                return false;  // Assume positive if undeclared
            return (param.Cvid == CVID.MS_negative_scan);
        }

        public bool IsSrmSpectrum(int scanIndex)
        {
            var spectrum = GetCachedSpectrum(scanIndex, false);
            {
                return IsSrmSpectrum(spectrum);
            }
        }

        private static bool IsSrmSpectrum(Spectrum spectrum)
        {
            return spectrum.HasCVParam(CVID.MS_SRM_spectrum);
        }

        public TVal GetMetaDataValue<TVal>(int scanIndex, Func<Spectrum, TVal> getValue, Func<TVal, bool> isUsableValue,
            Func<TVal, TVal> returnValue, ref DetailLevel detailLevel, DetailLevel maxDetailLevel = DetailLevel.FullMetadata)
        {
            var spectrum = GetCachedSpectrum(scanIndex, detailLevel);
            TVal val = getValue(spectrum);
            if (isUsableValue(val) || detailLevel >= maxDetailLevel)
                return returnValue(val);
            // A non-MS spectrum (a UV/DAD/PDA trace) may lack a value at a level where the file's
            // MS spectra report it, so it looks for the value one level up for itself only. Raising
            // the level for the whole file on its account would make every later request read at
            // that level.
            if (IsNonMsSpectrum(spectrum))
            {
                var nonMsDetailLevel = detailLevel + 1;
                return GetMetaDataValue(scanIndex, getValue, isUsableValue, returnValue, ref nonMsDetailLevel, maxDetailLevel);
            }
            // If level is not found with faster metadata methods, try the slower ones.
            detailLevel++;
            return GetMetaDataValue(scanIndex, getValue, isUsableValue, returnValue, ref detailLevel, maxDetailLevel);
        }

        public int GetMsLevel(int scanIndex)
        {
            // A non-MS spectrum has no ms level at any detail level, so its 0 is final.
            return (int) GetMetaDataValue(scanIndex, s => IsNonMsSpectrum(s) ? 0 : GetMsLevel(s),
                v => v.HasValue, v => v ?? 0, ref _detailMsLevel);
        }

        /// <summary>
        /// The detail levels this file's ms level and start time requests now start at. Each
        /// only rises, for the rest of the file, when a spectrum lacks the value at that level.
        /// </summary>
        internal (DetailLevel MsLevel, DetailLevel StartTime) MetadataDetailLevels => (_detailMsLevel, _detailStartTime);

        private static int? GetMsLevel(Spectrum spectrum)
        {
            CVParam param = spectrum.CvParam(CVID.MS_ms_level);
            if (param.IsEmpty)
                return null;
            return (int) param;
        }

        private static bool IsNonMsSpectrum(Spectrum spectrum)
        {
            return spectrum.Params.HasCVParamChild(CVID.MS_EMR_spectrum);
        }

        public string GetScanDescription(int scanIndex)
        {
            return GetMetaDataValue(scanIndex, GetScanDescription, v => v.IsNullOrEmpty(), v => v, ref _detailScanDescription, DetailLevel.FastMetadata);
        }

        private static string GetScanDescription(Spectrum spectrum)
        {
            const string USERPARAM_SCAN_DESCRIPTION = "scan description";
            UserParam param = spectrum.UserParam(USERPARAM_SCAN_DESCRIPTION);
            if (param.IsEmpty)
                return null;
            return param.Value.ToString().Trim();
        }

        private double? GetTotalIonCurrent(Spectrum spectrum)
        {
            var param = spectrum.CvParam(CVID.MS_total_ion_current);
            if (param.IsEmpty)
            {
                return null;
            }
            return param;
        }

        private double? GetInjectionTime(Spectrum spectrum)
        {
            int count = 0;
            double total = 0;
            foreach (var scan in spectrum.ScanList.Scans)
            {
                var param = scan.CvParam(CVID.MS_ion_injection_time);
                if (!param.IsEmpty)
                {
                    count++;
                    total += param;
                }
            }
            return count == 0 ? null : total;
        }

        private double GetSourceOffsetVoltage(Spectrum spectrum)
        {
            foreach (var scan in spectrum.ScanList.Scans)
            {
                var param = scan.CvParam(CVID.MS_offset_voltage);
                if (!param.IsEmpty)
                {
                    return param;
                }
            }

            return 0;
        }

        private double? GetConstantNeutralLoss(Spectrum spectrum) // If return value < 0, it's actually a neutral gain
        {
            try
            {
                if (spectrum.ScanList.IsEmpty)
                {
                    return null;
                }

                CVParam paramOffset = spectrum.ScanList.Scans[0].CvParam(CVID.MS_analyzer_scan_offset);
                if (paramOffset.IsEmpty)
                {
                    return null;
                }
                
                CVParam paramScanType = spectrum.ScanList.Scans[0].CvParam(CVID.MS_constant_neutral_gain_spectrum);
                if (paramScanType.IsEmpty)
                {
                    return (double)paramOffset; // ConstantNeutralLoss is positive for loss, negative for gain;
                }

                return  -1.0 * (double)paramOffset; // ConstantNeutralLoss is positive for loss, negative for gain
            }
            catch (InvalidCastException)
            {
                return null;
            }
        }

        private static int GetPresetScanConfiguration(Spectrum spectrum)
        {
            try
            {
                if (spectrum.ScanList.IsEmpty)
                {
                    return 0;
                }

                CVParam param = spectrum.ScanList.Scans[0].CvParam(CVID.MS_preset_scan_configuration);
                if (param.IsEmpty)
                {
                    return 0;
                }

                return (int) param;
            }
            catch (InvalidCastException)
            {
                return 0;
            }
        }

        public IonMobilityValue GetIonMobility(int scanIndex) // for non-combined-mode IMS
        {
            return GetMetaDataValue(scanIndex, GetIonMobility, v => v != null && v.HasValue, v => v, ref _detailIonMobility);
        }

        private IonMobilityValue GetIonMobility(Spectrum spectrum) // for non-combined-mode IMS
        {
            var spectrumScanList = spectrum.ScanList;
            if (IonMobilityUnits == eIonMobilityUnits.none || spectrumScanList.Scans.Count == 0)
                return IonMobilityValue.EMPTY;
            var scan = spectrumScanList.Scans[0];
            double value;
            var expectedUnits = IonMobilityUnits;
            switch (expectedUnits)
            {
                case eIonMobilityUnits.drift_time_msec:
                {
                    CVParam driftTime = scan.CvParam(CVID.MS_ion_mobility_drift_time);
                    if (driftTime.IsEmpty)
                    {
                        const string USERPARAM_DRIFT_TIME = "drift time";
                        UserParam param = scan.UserParam(USERPARAM_DRIFT_TIME); // support files with the original drift time UserParam
                        if (param.IsEmpty)
                            return IonMobilityValue.EMPTY;
                        value =  param.TimeInSeconds() * 1000.0;
                    }
                    else
                        value = driftTime.TimeInSeconds() * 1000.0;
                    return IonMobilityValue.GetIonMobilityValue(value, expectedUnits);
                }

                case eIonMobilityUnits.inverse_K0_Vsec_per_cm2:
                {
                    var irim = scan.CvParam(CVID.MS_inverse_reduced_ion_mobility);
                    if (irim.IsEmpty)
                    {
                        return IonMobilityValue.EMPTY;
                    }
                    value = irim;
                    return IonMobilityValue.GetIonMobilityValue(value, expectedUnits);
                }

                case eIonMobilityUnits.compensation_V:
                {
                    var faims = spectrum.CvParam(CVID.MS_FAIMS_compensation_voltage);
                    if (faims.IsEmpty)
                    {
                        return IonMobilityValue.EMPTY;
                    }
                    value = faims;
                    return IonMobilityValue.GetIonMobilityValue(value, expectedUnits);
                }

                default:
                    return IonMobilityValue.EMPTY;
            }
        }

        public double? GetStartTime(int scanIndex)
        {
            return GetMetaDataValue(scanIndex, GetStartTime, v => v.HasValue, v => v ?? 0, ref _detailStartTime);
        }

        private static double? GetStartTime(Spectrum spectrum)
        {
            var scans = spectrum.ScanList.Scans;
            if (scans.Count == 0)
                return null;
            CVParam param = scans[0].CvParam(CVID.MS_scan_start_time);
            if (param.IsEmpty)
                return null;
            // A value already recorded in minutes is returned as recorded.
            // TimeInSeconds()/60 is NOT an identity in floating point - it
            // multiplies by 60 and divides again - so it silently perturbs most
            // retention times by an ULP: 0.5903117 becomes 0.5903116999999999.
            // Every vendor reader that sets scan start time in UO_minute (Thermo
            // among them) was affected, which made a direct raw read disagree
            // with the mzML converted from that same raw file.
            if (param.Units == CVID.UO_minute)
                return param.ValueAs<double>();
            return param.TimeInSeconds() / 60;
        }

        public int? GetWindowGroup(int scanIndex)
        {
            if (IonMobilityUnits != eIonMobilityUnits.inverse_K0_Vsec_per_cm2)
            {
                return null;
            }
            return GetMetaDataValue(scanIndex, GetWindowGroup, v => v.HasValue, v => v ?? 0, ref _detailWindowGroup);
        }

        private static int? GetWindowGroup(Spectrum spectrum)
        {
            var scans = spectrum.ScanList.Scans;
            if (scans.Count == 0)
                return null;
            var param = scans[0].UserParam(@"windowGroup"); // For Bruker diaPASEF
            if (param.IsEmpty)
                return null;
            return int.Parse(param);
        }

        public IList<MsPrecursor> GetPrecursors(int scanIndex, int level)
        {
            if (GetMsLevel(scanIndex) < 2)
                return ImmutableList.Empty<MsPrecursor>();
            return GetMetaDataValue(scanIndex, s => GetPrecursors(s, level), v => v.Count > 0, v => v, ref _detailLevelPrecursors);
        }

        private IList<MsPrecursor> GetPrecursors(Spectrum spectrum, int level)
        {
            // return precursors with highest ms level
            var precursorsByMsLevel = GetPrecursorsByMsLevel(spectrum);
            if (level > precursorsByMsLevel.Count)
                return ImmutableList.Empty<MsPrecursor>();
            return precursorsByMsLevel[level - 1];
        }

        private static ImmutableList<ImmutableList<MsPrecursor>> GetPrecursorsByMsLevel(Spectrum spectrum)
        {
            bool negativePolarity = NegativePolarity(spectrum);
            var spectrumPrecursors = spectrum.Precursors;
            int count = spectrumPrecursors.Count;
            if (count == 0)
                return ImmutableList<ImmutableList<MsPrecursor>>.EMPTY;
            // Most MS/MS spectra will have a single MS1 precursor
            else if (spectrumPrecursors.Count == 1)
            {
                var precursor = spectrumPrecursors[0];
                if (GetMsLevel(precursor) == 1)
                {
                    var msPrecursor = CreatePrecursor(precursor, negativePolarity);
                    return ImmutableList.Singleton(ImmutableList.Singleton(msPrecursor));
                }
            }
            return ImmutableList.ValueOf(GetPrecursorsByMsLevel(spectrumPrecursors, negativePolarity));
        }

        private static IEnumerable<ImmutableList<MsPrecursor>> GetPrecursorsByMsLevel(List<Precursor> precursors, bool negativePolarity)
        {
            int level = 0;
            foreach (var group in precursors.GroupBy(GetMsLevel).OrderBy(g => g.Key))
            {
                int msLevel = group.Key;
                while (++level < msLevel)
                    yield return ImmutableList<MsPrecursor>.EMPTY;

                yield return ImmutableList.ValueOf(group.Select(p =>
                    CreatePrecursor(p, negativePolarity)));
            }
        }

        private static MsPrecursor CreatePrecursor(Precursor p, bool negativePolarity)
        {
            var msPrecursor = new MsPrecursor
            {
                PrecursorMz = GetPrecursorMz(p, negativePolarity),
                PrecursorCollisionEnergy = GetPrecursorCollisionEnergy(p),
                IsolationWindowTargetMz =
                    GetSignedMz(GetIsolationWindowValue(p, CVID.MS_isolation_window_target_m_z),
                        negativePolarity),
                IsolationWindowLower = GetIsolationWindowValue(p, CVID.MS_isolation_window_lower_offset),
                IsolationWindowUpper = GetIsolationWindowValue(p, CVID.MS_isolation_window_upper_offset),
            };
            var cvidDissociationMethod = GetPrecursorDissociationMethods(p);
            if (cvidDissociationMethod.Count > 0)
            {
                msPrecursor.DissociationMethod = string.Join(" ", cvidDissociationMethod.Select(cvid => CvLookup.CvTermInfo(cvid).ShortName));
            }
            return msPrecursor;
        }

        private static int GetMsLevel(Precursor precursor)
        {
            var msLevelParam = precursor.IsolationWindow.UserParam("ms level");
            if (msLevelParam.IsEmpty)
                msLevelParam = precursor.UserParam("ms level");
            return msLevelParam.IsEmpty ? 1 : (int)msLevelParam;
        }

        private static int? GetChargeStateValue(Precursor precursor)
        {
            if (precursor.SelectedIons.Count == 0)
                return null;
            var param = precursor.SelectedIons[0].CvParam(CVID.MS_charge_state);
            if (param.IsEmpty)
                return null;
            return (int)param;
        }

        private static IEnumerable<MsPrecursor> GetMs1Precursors(Spectrum spectrum)
        {
            bool negativePolarity = NegativePolarity(spectrum);
            foreach (var scanWindow in spectrum.ScanList.Scans[0].ScanWindows)
            {
                if (!scanWindow.UserParam(CENTROIDED_MIN_MAX).IsEmpty)
                {
                    // The upper and lower window limits cannot be trusted.
                    // Just return a MsPrecursor whose IsolationWindowTargetMz can be used
                    // to determine the polarity of the spectrum.
                    yield return new MsPrecursor
                    {
                        IsolationWindowTargetMz = new SignedMz(1, negativePolarity)
                    };
                }
                else
                {
                    double windowStart = scanWindow.CvParam(CVID.MS_scan_window_lower_limit);
                    double windowEnd = scanWindow.CvParam(CVID.MS_scan_window_upper_limit);
                    double isolationWidth = (windowEnd - windowStart) / 2;
                    yield return new MsPrecursor
                    {
                        IsolationWindowTargetMz = new SignedMz(windowStart + isolationWidth, negativePolarity),
                        IsolationWindowLower = isolationWidth,
                        IsolationWindowUpper = isolationWidth
                    };
                }
            }
        }

        private static SignedMz? GetPrecursorMz(Precursor precursor, bool negativePolarity)
        {
            // CONSIDER: Only the first selected ion m/z is considered for the precursor m/z
            var selectedIon = precursor.SelectedIons.FirstOrDefault();
            if (selectedIon == null)
                return null;
            return GetSignedMz(selectedIon.CvParam(CVID.MS_selected_ion_m_z), negativePolarity);
        }

        private static SignedMz? GetSignedMz(double? mz, bool negativePolarity)
        {
            if (mz.HasValue)
                return new SignedMz(mz.Value, negativePolarity);
            return null;
        }

        private static double? GetPrecursorCollisionEnergy(Precursor precursor)
        {
            var param = precursor.Activation.CvParam(CVID.MS_collision_energy);
            if (param.IsEmpty)
                return null;
            return (double)param;
        }

        private static double? GetIsolationWindowValue(Precursor precursor, CVID cvid)
        {
            var term = precursor.IsolationWindow.CvParam(cvid);
            if (!term.IsEmpty)
                return term;
            return null;
        }

        private static IList<CVID> GetPrecursorDissociationMethods(Precursor precursor)
        {
            var list = new List<CVID>();
            foreach (var cvParam in precursor.Activation.CvParamChildren(CVID.MS_dissociation_method))
            {
                
                {
                    list.Add(cvParam.Cvid);
                }
            }
            return list;
        }

        public void Write(string path)
        {
            MSDataFile.Write(_msDataFile, path);
        }

        public virtual void Dispose()
        {
            _lastScanIndex = -1;
            if (_spectrumList != null)
                _spectrumList.Dispose();
            _spectrumList = null;
            if (_chromatogramList != null)
                _chromatogramList.Dispose();
            _chromatogramList = null;
            if (_ionMobilitySpectrumList != null)
                _ionMobilitySpectrumList.Dispose();
            _ionMobilitySpectrumList = null;
            if (_msDataFile != null)
                _msDataFile.Dispose();
            _msDataFile = null;
        }

        public string FilePath { get; private set; }
        public int SampleIndex { get; private set; }

        /// <summary>
        /// Returns true iff MsDataFileImpl's reader list can read the filepath.
        /// </summary>
        public static bool IsValidFile(string filepath)
        {
            if (!File.Exists(filepath) && !Directory.Exists(filepath))
                return false;

            try
            {
                var msd = new MSData();
                FULL_READER_LIST.Read(filepath, msd);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public sealed class MsDataConfigInfo
    {
        public string Id {get; set; }
        public int Spectra { get; set; }
        public string ContentType { get; set; }
        public string IonSource { get; set; }
        public string Analyzer { get; set; }
        public string Detector { get; set; }
        public Dictionary<int, List<MsDataFileImpl.DiaFrameMsMsWindowItem>> DiaFrameMsMsWindowsTable { get; set; } // For Bruker DiaPasef

        public bool IsValidDiaPasefPoint(int windowGroup, double im, double isoMzLow, double isoMzHigh)
        {
            return DiaFrameMsMsWindowsTable==null || DiaFrameMsMsWindowsTable[windowGroup].Any(item => item.IsValidPoint(windowGroup, im, isoMzLow, isoMzHigh));
        }
    }


    public struct MsPrecursor
    {
        public SignedMz? PrecursorMz { get; set; }
        public int? ChargeState { get; set; }
        public double? PrecursorCollisionEnergy  { get; set; }
        public SignedMz? IsolationWindowTargetMz { get; set; }
        public double? IsolationWindowUpper { get; set; } // Add this to IsolationWindowTargetMz to get window upper bound
        public double? IsolationWindowLower { get; set; } // Subtract this from IsolationWindowTargetMz to get window lower bound
        public SignedMz? IsolationMz
        {
            get
            {
                SignedMz? targetMz = IsolationWindowTargetMz ?? PrecursorMz;
                // If the isolation window is not centered around the target m/z, then return a
                // m/z value that is centered in the isolation window.
                if (targetMz.HasValue && IsolationWindowUpper.HasValue && IsolationWindowLower.HasValue &&
                        IsolationWindowUpper.Value != IsolationWindowLower.Value)
                    return new SignedMz((targetMz.Value * 2 + IsolationWindowUpper.Value - IsolationWindowLower.Value) / 2.0, targetMz.Value.IsNegative);
                return targetMz;
            }
        }
        public double? IsolationWidth
        {
            get
            {
                if (IsolationWindowUpper.HasValue && IsolationWindowLower.HasValue)
                {
                    double width = IsolationWindowUpper.Value + IsolationWindowLower.Value;
                    if (width > 0)
                        return width;
                }
                return null;
            }
        }
        public string DissociationMethod { get; set; }
    }

    public sealed class MsDataSpectrum
    {
        public MsDataSpectrum()
        {
            Centroided = true;
            SetArrays(Array.Empty<double>(), Array.Empty<double>());
        }

        public MsDataSpectrum(double[] mzs, double[] intensities)
        {
            SetArrays(mzs, intensities);
        }

        public void SetArrays(double[] mzs, double[] intensities, double[] ionMobilities = null,
            double[] scanningQuadMzLows = null, double[] scanningQuadMzHighs = null)
        {
            _mzs = mzs;
            _intensities = intensities;
            _ionMobilities = ionMobilities;
            _peakCount = -1;
        }

        /// <summary>
        /// Takes arrays of which only the first <paramref name="peakCount"/> elements are peaks,
        /// so a reader's buffers can be handed over without copying them to their exact length.
        /// <see cref="PeakCount"/> and the buffer properties expose them as given; <see cref="Mzs"/>,
        /// <see cref="Intensities"/> and <see cref="IonMobilities"/> trim them on first use.
        /// </summary>
        public void SetBuffers(double[] mzs, double[] intensities, double[] ionMobilities, int peakCount)
        {
            if (mzs == null || intensities == null)
                throw new ArgumentNullException(mzs == null ? nameof(mzs) : nameof(intensities));
            if (peakCount < 0 || peakCount > mzs.Length || peakCount > intensities.Length ||
                (ionMobilities != null && peakCount > ionMobilities.Length))
                throw new ArgumentOutOfRangeException(nameof(peakCount));
            _mzs = mzs;
            _intensities = intensities;
            _ionMobilities = ionMobilities;
            _peakCount = peakCount;
        }

        public void SetEmptyArrays()
        {
            SetArrays(Array.Empty<double>(), Array.Empty<double>());
        }

        private IonMobilityValue _ionMobility;
        public SpectrumMetadata Metadata { get; set; }
        public string SourceFilePath { get; set; }
        public string Id { get; set; }
        public int Level { get; set; }
        public int Index { get; set; } // index into parent file, if any
        public double? RetentionTime { get; set; }

        /// <summary>
        /// For non-combined-mode IMS
        /// </summary>
        public IonMobilityValue IonMobility
        {
            get { return _ionMobility ?? IonMobilityValue.EMPTY; }
            set { _ionMobility = value; }
        }

        /// <summary>
        /// The range of ion mobilities that were scanned (for zero vs missing value determination)
        /// </summary>
        public double? IonMobilityMeasurementRangeLow { get; set; }
        public double? IonMobilityMeasurementRangeHigh { get; set; }

        public ImmutableList<MsPrecursor> GetPrecursorsByMsLevel(int level)
        {
            if (PrecursorsByMsLevel == null || level > PrecursorsByMsLevel.Count)
                return ImmutableList<MsPrecursor>.EMPTY;
            return PrecursorsByMsLevel[level - 1];
        }

        public ImmutableList<ImmutableList<MsPrecursor>> PrecursorsByMsLevel { get; set; }

        public ImmutableList<MsPrecursor> Precursors
        {
            get
            {
                if (PrecursorsByMsLevel == null || PrecursorsByMsLevel.Count == 0)
                    return ImmutableList<MsPrecursor>.EMPTY;

                return GetPrecursorsByMsLevel(PrecursorsByMsLevel.Count);
            }
            set
            {
                PrecursorsByMsLevel = ImmutableList.Singleton(ImmutableList.ValueOf(value));
            }
        }

        public bool Centroided { get; set; }
        public bool NegativeCharge { get; set; } // True if negative ion mode
        // The peak arrays. While _peakCount >= 0 they are buffers holding _peakCount peaks and
        // possibly unused space after them (SetBuffers); otherwise each array is exactly its
        // peaks.
        private double[] _mzs;
        private double[] _intensities;
        private double[] _ionMobilities;
        private int _peakCount = -1;

        /// <summary>Number of peaks: the used length of the buffer properties.</summary>
        public int PeakCount => _peakCount >= 0 ? _peakCount : _mzs?.Length ?? 0;

        /// <summary>m/z values of the first <see cref="PeakCount"/> elements; may be longer.</summary>
        public double[] MzBuffer => _mzs;

        /// <summary>Intensities of the first <see cref="PeakCount"/> elements; may be longer.</summary>
        public double[] IntensityBuffer => _intensities;

        /// <summary>Ion mobilities of the first <see cref="PeakCount"/> elements, or null; may be longer.</summary>
        public double[] IonMobilityBuffer => _ionMobilities;

        /// <summary>True for a combined-mode IMS spectrum, which carries an ion mobility per peak.</summary>
        public bool HasIonMobilities => _ionMobilities != null;

        /// <summary>m/z values, exactly <see cref="PeakCount"/> long.</summary>
        public double[] Mzs
        {
            get { TrimBuffers(); return _mzs; }
            set { TrimBuffers(); _mzs = value; }
        }

        /// <summary>Intensities, exactly <see cref="PeakCount"/> long.</summary>
        public double[] Intensities
        {
            get { TrimBuffers(); return _intensities; }
            set { TrimBuffers(); _intensities = value; }
        }

        /// <summary>
        /// Turns buffers from <see cref="SetBuffers"/> into exact-length arrays, once, for a caller
        /// that reads the arrays' lengths. The extraction hot path reads the buffers instead.
        /// </summary>
        private void TrimBuffers()
        {
            if (_peakCount < 0)
                return;
            TrimToLength(ref _mzs, _peakCount);
            TrimToLength(ref _intensities, _peakCount);
            TrimToLength(ref _ionMobilities, _peakCount);
            _peakCount = -1;
        }

        private static void TrimToLength(ref double[] array, int length)
        {
            if (array != null && array.Length != length)
                Array.Resize(ref array, length);
        }
        /// <summary>Ion mobilities, exactly <see cref="PeakCount"/> long, for combined-mode IMS (may be null).</summary>
        public double[] IonMobilities
        {
            get { TrimBuffers(); return _ionMobilities; }
            set { TrimBuffers(); _ionMobilities = value; }
        }
        public double? MinIonMobility { get; set; }
        public double? MaxIonMobility { get; set; }
        public int WindowGroup { get; set; } // For Bruker diaPASEF
        public bool IsFullFrameDiaPasef { get; set; } // For Bruker diaPASEF -  when true the entire frame is sent instead of individdal isolation ranges (e.g. Parallel diaPAEF)
        public string ScanDescription { get; set; }

        public MsInstrumentConfigInfo InstrumentInfo { get; set; }
        public string InstrumentSerialNumber { get; set; }
        public string InstrumentVendor { get; set; }

        /// <summary>
        /// True when this spectrum is explicitly labeled as a calibration (Waters lockmass) scan with
        /// MS:1000928. Authoritative wherever it appears - no inference needed.
        /// </summary>
        public bool IsCalibrationSpectrum { get; set; }

        /// <summary>
        /// The Waters function number this spectrum belongs to, or null when the file's nativeIDs are
        /// not in a layout that carries one. Null means "do not reason about Waters functions here".
        /// </summary>
        public int? WatersFunctionNumber { get; set; }

        // Waters nativeID layouts that carry a function number, keyed by their field names in order and
        // mapped to the position of the function field. MS:1000769 defines "function=N process=M scan=K";
        // our own Waters reader also emits "merged=N function=M block=K" for 3-array IMS and
        // "merged=N function=M process=P scans=A-B" when DDA processing merges several scans.
        //
        // Being absent from this table is how a dialect declines to be reasoned about, and the
        // waters_connect (Waters DATA Convert) forms - "channel=2 process=0 spectrum=1 scan=1" and
        // "channel=3 process=0 spectra=19,21 scan=20" - are absent deliberately. waters_connect splits
        // scan types into "channels" where MassLynx uses "functions"; the numberings are not
        // interchangeable, and reading one as the other discards real data. It also lockmass corrects
        // and drops the reference scans rather than exporting them, so there is nothing to infer; the
        // only thing that would identify one is an explicit MS:1000928.
        private static readonly Dictionary<string, int> WATERS_FUNCTION_ID_LAYOUTS = new Dictionary<string, int>
        {
            { @"function.process.scan", 0 },
            { @"merged.function.block", 1 },
            { @"merged.function.process.scans", 1 }
        };

        /// <summary>
        /// Determine the Waters function number from a full nativeID, e.g. "function=2 process=0 scan=1".
        /// Returns null for any layout that does not carry one - notably the waters_connect dialect - so
        /// that callers decline to guess rather than misread some other numbering as a function number.
        /// </summary>
        public static int? WatersFunctionNumberFromNativeId(string nativeId)
        {
            if (string.IsNullOrEmpty(nativeId))
                return null;
            // Identify the layout from its field names before parsing anything, so that a field this
            // method does not need is free to hold something other than a plain integer - the merged DDA
            // form ends in "scans=1-5", and waters_connect ids can carry "spectra=19,21".
            var tokens = nativeId.Split(' ');
            var keys = new string[tokens.Length];
            for (var i = 0; i < tokens.Length; i++)
            {
                var separator = tokens[i].IndexOf('=');
                if (separator < 0)
                    return null;
                keys[i] = tokens[i].Substring(0, separator);
            }
            if (!WATERS_FUNCTION_ID_LAYOUTS.TryGetValue(string.Join(@".", keys), out var field))
                return null;
            var functionValue = tokens[field].Substring(tokens[field].IndexOf('=') + 1);
            return int.TryParse(functionValue, out var function)
                ? function
                : null;
        }

        public override string ToString() // For debugging convenience, not user-facing
        {
            return $@"id={Id} idx={Index} mslevel={Level} rt={RetentionTime} im={MinIonMobility??_ionMobility?.Mobility}:{MaxIonMobility??_ionMobility?.Mobility}";
        }
    }

    public sealed class MsInstrumentConfigInfo
    {
        public string Model { get; private set; }
        public string Ionization { get; private set; }
        public string Analyzer { get; private set; }
        public string Detector { get; private set; }
        public Dictionary<int, List<MsDataFileImpl.DiaFrameMsMsWindowItem>> DiaFrameMsMsWindows { get; private set; } // For Bruker diaPASEF

        public static readonly MsInstrumentConfigInfo EMPTY = new MsInstrumentConfigInfo(null, null, null, null);

        public MsInstrumentConfigInfo(string model, string ionization,
                                      string analyzer, string detector,
                                      Dictionary<int, List<MsDataFileImpl.DiaFrameMsMsWindowItem>> diaFrameMsMsWindows = null)
        {
            Model = model != null ? model.Trim() : string.Empty;
            Ionization = ionization != null ? ionization.Replace('\n', ' ').Trim() : string.Empty;
            Analyzer = analyzer != null ? analyzer.Replace('\n', ' ').Trim() : string.Empty;
            Detector = detector != null ? detector.Replace('\n', ' ').Trim() : string.Empty;
            DiaFrameMsMsWindows = diaFrameMsMsWindows;
        }

        public bool IsEmpty
        {
            get
            {
                return (string.IsNullOrEmpty(Model)) &&
                       (string.IsNullOrEmpty(Ionization)) &&
                       (string.IsNullOrEmpty(Analyzer)) &&
                       (string.IsNullOrEmpty(Detector));
            }
        }

        #region object overrides

        public override bool Equals(object obj)
        {
            if (ReferenceEquals(null, obj)) return false;
            if (ReferenceEquals(this, obj)) return true;
            if (obj.GetType() != typeof(MsInstrumentConfigInfo)) return false;
            return Equals((MsInstrumentConfigInfo)obj);
        }

        public bool Equals(MsInstrumentConfigInfo other)
        {
            if (ReferenceEquals(null, other)) return false;
            if (ReferenceEquals(this, other)) return true;
            return Equals(other.Model, Model) &&
                Equals(other.Ionization, Ionization) &&
                Equals(other.Analyzer, Analyzer) &&
                Equals(other.Detector, Detector);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int result = Model != null ? Model.GetHashCode() : 0; // N.B. generated code starts with result = 0, which causes an inspection warning
                result = (result * 397) ^ (Ionization != null ? Ionization.GetHashCode() : 0);
                result = (result * 397) ^ (Analyzer != null ? Analyzer.GetHashCode() : 0);
                result = (result * 397) ^ (Detector != null ? Detector.GetHashCode() : 0);
                return result;
            }
        }

        #endregion
    }
    /// <summary>
    /// A class to cache scans recently read from the file
    /// </summary>
    public class MsDataScanCache
    {
        private readonly int _cacheSize;
        private readonly Dictionary<int, MsDataSpectrum> _cache;
        /// <summary>
        /// queue to keep track of order in which scans were added
        /// </summary>
        private readonly Queue<int> _scanStack;
        public int Capacity { get { return _cacheSize; } }
        public int Size { get { return _scanStack.Count; } }

        public MsDataScanCache()
            : this(100)
        {
        }

        public MsDataScanCache(int cacheSize)
        {
            _cacheSize = cacheSize;
            _cache = new Dictionary<int, MsDataSpectrum>(_cacheSize);
            _scanStack = new Queue<int>();
        }

        public bool HasScan(int scanNum)
        {
            return _cache.ContainsKey(scanNum);
        }

        public void Add(int scanNum, MsDataSpectrum s)
        {
            if (_scanStack.Count >= _cacheSize)
            {
                _cache.Remove(_scanStack.Dequeue());
            }
            _cache.Add(scanNum, s);
            _scanStack.Enqueue(scanNum);
        }

        public bool TryGetSpectrum(int scanNum, out MsDataSpectrum spectrum)
        {
            return _cache.TryGetValue(scanNum, out spectrum);
        }

        public void Clear()
        {
            _cache.Clear();
            _scanStack.Clear();
        }
    }
}
