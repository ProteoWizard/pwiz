//
// $Id$
//
//
// Original author: Jay Holman <jay.holman .@. vanderbilt.edu>
//
// Copyright 2011 Vanderbilt University - Nashville, TN 37232
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
// http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.
//

using System.Globalization;
using System.Text.RegularExpressions;
using Pwiz.Data.Common.Cv;
using Pwiz.Data.MsData;
using Pwiz.Data.MsData.Encoding;
using pwiz.CommonMsData;
using pwiz.CommonMsData.RemoteApi.WatersConnect;

namespace MSConvertGUI;

/// <summary>How a job's progress bar is drawn: a known fraction, or busy with no fraction.</summary>
internal enum ProgressStyle
{
    Continuous,
    Marquee
}

/// <summary>
/// Placeholders a status message may contain; the progress view replaces them with the job's
/// current value and maximum each time it draws, so one status serves the whole write.
/// </summary>
internal static class StatusPlaceholder
{
    public const string CurrentValue = "{current}";
    public const string Maximum = "{maximum}";
}

/// <summary>The conversion state of one input file, shared by the worker and the progress view.</summary>
internal class JobInfo
{
    /// <summary>The view's row for this job; the worker never touches it.</summary>
    public object? Tag { get; set; }

    public bool Started { get; set; }
    public bool Finished { get; set; }
}

internal struct Config
{
    public List<string> Filenames;
    public List<string> Filters;
    public string OutputPath;
    public string Extension;
    public WriteConfig WriteConfig;
    public ReaderConfig ReaderConfig;
    public string ContactFilename;

    public Config(string outputPath)
    {
        OutputPath = outputPath;
        Filenames = new List<string>();
        Filters = new List<string>();
        Extension = string.Empty;
        ContactFilename = string.Empty;
        WriteConfig = new WriteConfig();
        ReaderConfig = new ReaderConfig();
    }

    public readonly string outputFilename(string inputFilename, MSData inputMsData)
    {
        string runId = inputMsData.Run.Id;

        try
        {
            // if necessary, adjust runId so it makes a suitable filename
            if (string.IsNullOrEmpty(runId))
                runId = Path.GetFileNameWithoutExtension(inputFilename) ?? string.Empty;
            else
            {
                string extension = (Path.GetExtension(runId) ?? string.Empty).ToLowerInvariant();
                if (extension is ".mzml" or ".mzxml" or ".xml" or ".mgf" or ".ms1" or ".cms1" or ".ms2" or ".cms2" or ".mz5")
                    runId = Path.GetFileNameWithoutExtension(runId) ?? string.Empty;
            }

            // this list is for Windows; it's a superset of the POSIX list
            const string illegalFilename = "\\/*:?<>|\"";
            runId = new string(runId.Select(t => (t < 0x20 || t == 0x7f || illegalFilename.Contains(t)) ? '_' : t).ToArray());

            var newFilename = runId + Extension;
            return Path.Combine(OutputPath, newFilename);
        }
        catch (ArgumentException e)
        {
            throw new ArgumentException(string.Format(CultureInfo.InvariantCulture,
                "error generating output filename for input file '{0}' and output run id '{1}'", inputFilename, runId), e);
        }
    }
}

internal class MainLogic : IterationListener
{
    public delegate void PercentageDelegate(int value, int maxValue, JobInfo info);
    public delegate void LogDelegate(string status, JobInfo info);
    public delegate void StatusDelegate(string status, ProgressStyle style, JobInfo info);

    public PercentageDelegate? PercentageUpdate { get; set; }
    public LogDelegate? LogUpdate { get; set; }
    public StatusDelegate? StatusUpdate { get; set; }

    public bool Canceled => _canceled;

    public JobInfo JobInfo { get; }
    private string? _errorMessage;
    private volatile bool _canceled;
    private readonly Map<string, int> _usedOutputFilenames;
    private readonly object _calculateSHA1Mutex;

    private static readonly Queue<KeyValuePair<MainLogic, Config>> _workQueue = new();

    public MainLogic(JobInfo jobInfo, Map<string, int> usedOutputFilenames, object calculateSHA1Mutex)
    {
        JobInfo = jobInfo;
        _canceled = false;
        _usedOutputFilenames = usedOutputFilenames;
        _calculateSHA1Mutex = calculateSHA1Mutex;
    }

    private static void ThrowIfUnsupportedWriteFormat(string option)
    {
        if (UnsupportedWriteFormats.TryGetReason(option, out var reason))
            throw new InvalidOperationException("[msconvert] " + option + ": " + reason);
    }

    public static Config ParseCommandLine(string outputFolder, string argv)
    {
        var config = new Config(outputFolder);
        string? filelistFilename = null;
        string? configFilename = null;

        var formatMzMl = false;
        var formatMzMlB = false;
        var formatMzXml = false;
        var formatMgf = false;
        var formatMs1 = false;
        var formatCms1 = false;
        var formatMs2 = false;
        var formatCms2 = false;
        var precision32 = false;
        var precision64 = false;
        var noindex = false;
        var zlib = true; // match msconvert's default
        var gzip = false;

        var commandList = argv.Split('|');

        for (var x = 0; x < commandList.Length; x++)
        {
            ThrowIfUnsupportedWriteFormat(commandList[x]);
            switch (commandList[x])
            {
                case "--filelist":
                case "-f":
                    x++;
                    filelistFilename = commandList[x];
                    break;
                case "--config":
                case "-c":
                    x++;
                    configFilename = commandList[x];
                    break;
                case "--ext":
                case "-e":
                    x++;
                    config.Extension = commandList[x];
                    break;
                case "--mzML":
                    formatMzMl = true;
                    break;
                case "--mzMLb":
                    formatMzMlB = true;
                    break;
                case "--mzXML":
                    formatMzXml = true;
                    break;
                case "--mgf":
                    formatMgf = true;
                    break;
                case "--ms1":
                    formatMs1 = true;
                    break;
                case "--cms1":
                    formatCms1 = true;
                    break;
                case "--ms2":
                    formatMs2 = true;
                    break;
                case "--cms2":
                    formatCms2 = true;
                    break;
                case "--64":
                    precision64 = true;
                    break;
                case "--32":
                    precision32 = true;
                    break;
                case "--noindex":
                    noindex = true;
                    break;
                case "--contactinfo":
                case "-i":
                    x++;
                    config.ContactFilename = commandList[x];
                    break;
                case "--zlib":
                case "-z":
                    zlib = true;
                    break;
                case "--zlib=off":
                    zlib = false;
                    break;
                case "--gzip":
                case "-g":
                    gzip = true;
                    break;
                case "--filter":
                    x++;
                    config.Filters.Add(commandList[x]);
                    break;
                case "--numpressPic":
                    config.WriteConfig.EncoderConfig.NumpressOverrides[CVID.MS_intensity_array] = BinaryNumpress.Pic;
                    break;
                case "--numpressLinear":
                    config.WriteConfig.EncoderConfig.NumpressOverrides[CVID.MS_m_z_array] = BinaryNumpress.Linear;
                    break;
                case "--numpressSlof":
                    config.WriteConfig.EncoderConfig.NumpressOverrides[CVID.MS_intensity_array] = BinaryNumpress.Slof;
                    break;
                case "--combineIonMobilitySpectra":
                    config.ReaderConfig.combineIonMobilitySpectra = true;
                    break;
                case "--simAsSpectra":
                    config.ReaderConfig.simAsSpectra = true;
                    break;
                case "--srmAsSpectra":
                    config.ReaderConfig.srmAsSpectra = true;
                    break;
                case "--ddaProcessing":
                    config.ReaderConfig.ddaProcessing = true;
                    break;
                default:
                    config.Filenames.Add(commandList[x]);
                    break;
            }
        }

        #region Parse config file if required

        if (!string.IsNullOrEmpty(configFilename))
        {
            var entirefile = File.ReadAllText(configFilename).Replace('=', ' ').Replace(Environment.NewLine, " ", StringComparison.Ordinal);

            commandList = entirefile.Split();

            for (var x = 0; x < commandList.Length; x++)
            {
                ThrowIfUnsupportedWriteFormat(commandList[x]);
                switch (commandList[x])
                {
                    case "--filelist":
                    case "-f":
                        x++;
                        filelistFilename = commandList[x];
                        break;
                    case "--outdir":
                    case "-o":
                        x++;
                        config.OutputPath = commandList[x];
                        break;
                    case "--ext":
                    case "-e":
                        x++;
                        config.Extension = commandList[x];
                        break;
                    case "--mzML":
                        formatMzMl = true;
                        break;
                    case "--mzXML":
                        formatMzXml = true;
                        break;
                    case "--mgf":
                        formatMgf = true;
                        break;
                    case "--ms1":
                        formatMs1 = true;
                        break;
                    case "--cms1":
                        formatCms1 = true;
                        break;
                    case "--ms2":
                        formatMs2 = true;
                        break;
                    case "--cms2":
                        formatCms2 = true;
                        break;
                    case "--64":
                        precision64 = true;
                        break;
                    case "--32":
                        precision32 = true;
                        break;
                    case "--noindex":
                        noindex = true;
                        break;
                    case "--contactinfo":
                    case "-i":
                        x++;
                        config.ContactFilename = commandList[x];
                        break;
                    case "--zlib":
                    case "-z":
                        // This loop pre-replaces '=' with ' ', so --zlib=off arrives as two tokens
                        // ["--zlib", "off"]; peek and consume an explicit off/false value.
                        if (x + 1 < commandList.Length &&
                            (commandList[x + 1] == "off" || commandList[x + 1] == "false"))
                        {
                            zlib = false;
                            x++;
                        }
                        else
                            zlib = true;
                        break;
                    case "--gzip":
                    case "-g":
                        gzip = true;
                        break;
                    case "--filter":
                        x++;
                        config.Filters.Add(commandList[x]);
                        break;
                }
            }
        }
        #endregion

        // parse filelist if required
        if (!string.IsNullOrEmpty(filelistFilename))
        {
            foreach (var filename in File.ReadLines(filelistFilename))
            {
                if (!string.IsNullOrEmpty(filename))
                    config.Filenames.Add(filename);
            }
        }

        // check stuff

        if (config.Filenames.Count == 0)
            throw new InvalidOperationException("[msconvert] No files specified.");

        var count = (formatMzMl ? 1 : 0)
            + (formatMzXml ? 1 : 0)
            + (formatMzMlB ? 1 : 0)
            + (formatMgf ? 1 : 0)
            + (formatMs1 ? 1 : 0)
            + (formatCms1 ? 1 : 0)
            + (formatMs2 ? 1 : 0)
            + (formatCms2 ? 1 : 0);
        if (count > 1) throw new InvalidOperationException("[msconvert] Multiple format flags specified.");
        if (formatMzMl) config.WriteConfig.Format = WriteFormat.Mzml;
        if (formatMzXml) config.WriteConfig.Format = WriteFormat.MzXml;
        if (formatMzMlB) config.WriteConfig.Format = WriteFormat.MzMLb;
        if (formatMgf) config.WriteConfig.Format = WriteFormat.Mgf;
        if (formatMs1) config.WriteConfig.Format = WriteFormat.Ms1;
        if (formatCms1) config.WriteConfig.Format = WriteFormat.Cms1;
        if (formatMs2) config.WriteConfig.Format = WriteFormat.Ms2;
        if (formatCms2) config.WriteConfig.Format = WriteFormat.Cms2;

        config.WriteConfig.Gzip = gzip; // if true, file is written as .gz

        if (string.IsNullOrEmpty(config.Extension))
        {
            config.Extension = config.WriteConfig.Format switch
            {
                WriteFormat.Mzml => ".mzML",
                WriteFormat.MzXml => ".mzXML",
                WriteFormat.MzMLb => ".mzMLb",
                WriteFormat.Mgf => ".mgf",
                WriteFormat.Ms1 => ".ms1",
                WriteFormat.Cms1 => ".cms1",
                WriteFormat.Ms2 => ".ms2",
                WriteFormat.Cms2 => ".cms2",
                _ => throw new InvalidOperationException("[msconvert] Unsupported format."),
            };
            if (config.WriteConfig.Gzip)
                config.Extension += ".gz";
        }

        // precision defaults
        config.WriteConfig.EncoderConfig.Precision = BinaryPrecision.Bits64;

        // handle precision flags
        if (precision32 && precision64)
            throw new InvalidOperationException("[msconvert] Incompatible precision flags.");

        if (precision32)
            config.WriteConfig.EncoderConfig.Precision = BinaryPrecision.Bits32;
        else if (precision64)
            config.WriteConfig.EncoderConfig.Precision = BinaryPrecision.Bits64;

        // other flags

        if (noindex)
            config.WriteConfig.Indexed = false;

        if (zlib)
        {
            config.WriteConfig.EncoderConfig.Compression = BinaryCompression.Zlib;
            config.WriteConfig.MzMLbCompressionLevel = 4;
        }
        else
        {
            config.WriteConfig.EncoderConfig.Compression = BinaryCompression.None;
            config.WriteConfig.MzMLbCompressionLevel = 0;
        }

        return config;
    }

    public override Status update(UpdateMessage updateMessage)
    {
        try
        {
            if (_canceled)
                return Status.Cancel;

            if (updateMessage.iterationCount > 10) //prevent false low-number invocations
            {
                string progress = string.Format(CultureInfo.CurrentCulture, "{0}/{1}", updateMessage.iterationIndex + 1, updateMessage.iterationCount);
                StatusUpdate?.Invoke(string.IsNullOrEmpty(updateMessage.message) ? progress : updateMessage.message + ": " + progress,
                                     ProgressStyle.Continuous, JobInfo);
                PercentageUpdate?.Invoke(updateMessage.iterationIndex + 1, updateMessage.iterationCount, JobInfo);
            }
            return Status.Ok;
        }
        catch
        {
            // A progress update the window failed to show is not a request to stop: Cancel
            // makes the writer abort and the partial output is deleted. Only the user's
            // cancel stops the conversion.
            return _canceled ? Status.Cancel : Status.Ok;
        }
    }

    private static string ResolveRemoteFilename(string filename)
    {
        // A friendly path (waters_connect:<alias>/Path/To/Injection) or a serialized waters_connect URL
        // without an injection id is navigated on the server (via the saved account) to a concrete
        // injection; the authenticated URL is what the native reader consumes.
        if (WatersConnectUrl.IsFriendlyUrl(filename))
            return WatersConnectUrl.ParseFriendly(filename).ResolveInjection().GetAuthenticatedUrl();
        if (filename.StartsWith(WatersConnectUrl.UrlPrefix, StringComparison.InvariantCultureIgnoreCase))
            return ((WatersConnectUrl) MsDataFileUri.Parse(filename)).ResolveInjection().GetAuthenticatedUrl();
        return filename;
    }

    private void processFile(string filename, Config config, ReaderList readers, Map<string, int> usedOutputFilenames)
    {
        // A friendly or serialized waters_connect path is resolved here, on the worker thread, to the
        // authenticated URL the native reader understands; all other paths pass through unchanged.
        filename = ResolveRemoteFilename(filename);

        // read in data file
        using var msdList = new MSDataList();
        string msg = string.Format(CultureInfo.CurrentCulture, "Opening file \"{0}\" for read...", filename);
        var stripCredentialsMatch = Regex.Match(filename, "https?://([^:]+:[^@]+@).*", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        if (stripCredentialsMatch.Success)
            msg = msg.Replace(stripCredentialsMatch.Groups[1].Value, "", StringComparison.Ordinal);

        LogUpdate?.Invoke(msg, JobInfo);
        StatusUpdate?.Invoke(msg, ProgressStyle.Marquee, JobInfo);
        readers.read(filename, msdList, config.ReaderConfig);

        foreach (var msd in msdList)
        {
            try
            {
                var outputFilename = config.outputFilename(filename, msd);
                string deduplicatedFilename = outputFilename;

                StatusUpdate?.Invoke("Waiting...", ProgressStyle.Marquee, JobInfo);

                // only one thread
                lock (_calculateSHA1Mutex)
                {
                    // if output name is same as input name, add a suffix
                    if (filename == outputFilename)
                        ++usedOutputFilenames[outputFilename];

                    if (usedOutputFilenames.Contains(deduplicatedFilename))
                        deduplicatedFilename = deduplicatedFilename.Replace(Path.GetExtension(outputFilename),
                            string.Format(CultureInfo.InvariantCulture, " ({0}).{1}", usedOutputFilenames[outputFilename] + 1, Path.GetExtension(outputFilename)),
                            StringComparison.Ordinal);
                    ++usedOutputFilenames[outputFilename];

                    LogUpdate?.Invoke("Calculating SHA1 checksum...", JobInfo);
                    StatusUpdate?.Invoke("Calculating SHA1 checksum...", ProgressStyle.Marquee, JobInfo);
                    MSDataFile.CalculateSha1Checksums(msd);
                }

                var ilr = new IterationListenerRegistry();
                ilr.addListenerWithTimer(this, 1);

                LogUpdate?.Invoke("Processing...", JobInfo);
                StatusUpdate?.Invoke("Processing...", ProgressStyle.Marquee, JobInfo);

                SpectrumListFactory.wrap(msd, config.Filters, ilr);

                if (msd.Run.SpectrumList == null || msd.Run.SpectrumList.Count == 0)
                {
                    if (msd.Run.ChromatogramList != null && msd.Run.ChromatogramList.Count > 0)
                    {
                        msg = "Note: input contains only chromatogram data.";
                        if (config.WriteConfig.Format is not (WriteFormat.MzMLb or WriteFormat.Mzml))
                            msg += "  The selected output format can only represent spectra.  Consider using mzML instead.";
                    }
                    else
                        msg = "Note: input contains no spectra or chromatogram data.";
                    LogUpdate?.Invoke(msg, JobInfo);
                    StatusUpdate?.Invoke(msg, ProgressStyle.Continuous, JobInfo);
                }

                if (StatusUpdate != null && msd.Run.SpectrumList != null)
                    StatusUpdate(string.Format(CultureInfo.CurrentCulture, "Processing ({0} of {1})",
                                               StatusPlaceholder.CurrentValue, StatusPlaceholder.Maximum),
                                 ProgressStyle.Continuous, JobInfo);

                // write out the new data file
                msg = string.Format(CultureInfo.CurrentCulture, "Writing \"{0}\"...", deduplicatedFilename);
                LogUpdate?.Invoke(msg, JobInfo);
                StatusUpdate?.Invoke(msg, ProgressStyle.Continuous, JobInfo);
                try
                {
                    MSDataFile.Write(msd, deduplicatedFilename, config.WriteConfig, ilr.Inner);
                }
                catch (OperationCanceledException)
                {
                    // Closing the progress window stops the write part way through;
                    // don't leave the truncated file behind under the output name.
                    try { File.Delete(deduplicatedFilename); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    throw;
                }
                ilr.removeListener(this);
            }
            finally
            {
                msd.Dispose();
            }
        }
    }

    public static string[] ReadIds(string path)
    {
        return ReaderList.readIds(path);
    }

    /// <summary>
    /// Processes files, returns number of failed files
    /// </summary>
    private int Go(Config config, Map<string, int> usedOutputFilenames)
    {
        var readers = ReaderList.FullReaderList;

        var failedFileCount = 0;
        foreach (var it in config.Filenames)
        {
            try
            {
                processFile(it, config, readers, usedOutputFilenames);
            }
            catch (Exception e)
            {
                _errorMessage = e.ToString();
                failedFileCount++;
                if (LogUpdate == null)
                    throw;
            }
        }

        return failedFileCount;
    }

    public void ForceExit()
    {
        _canceled = true;
    }

    public void QueueWork(Config config)
    {
        StatusUpdate?.Invoke("Waiting...", ProgressStyle.Continuous, JobInfo);

        _canceled = false;

        lock (_workQueue)
            _workQueue.Enqueue(new KeyValuePair<MainLogic, Config>(this, config));
    }

    /// <summary>Starts up to <paramref name="filesInParallel"/> worker threads (never more than
    /// there are processors) that drain the queue in the background.</summary>
    public static void RunQueue(int filesInParallel)
    {
        var workThreads = new List<Thread>();
        for (int i = 0; i < Math.Max(1, Math.Min(filesInParallel, Environment.ProcessorCount)); ++i)
        {
            var thread = new Thread(Work) { Priority = ThreadPriority.BelowNormal, IsBackground = true };
            // Some vendor readers (COM-based on Windows) need a single-threaded apartment.
            if (OperatingSystem.IsWindows())
                thread.SetApartmentState(ApartmentState.STA);
            workThreads.Add(thread);
        }
        workThreads.ForEach(o => o.Start());
    }

    public static void ClearQueue()
    {
        lock (_workQueue)
            _workQueue.Clear();
    }

    public static void Work()
    {
        while (true)
        {
            KeyValuePair<MainLogic, Config> item;
            lock (_workQueue)
            {
                if (_workQueue.Count == 0)
                    return;
                item = _workQueue.Dequeue();
                if (item.Key.Canceled)
                    return;
            }

            MainLogic logic = item.Key;
            Config config = item.Value;
            var logUpdate = logic.LogUpdate;
            var statusUpdate = logic.StatusUpdate;
            var percentageUpdate = logic.PercentageUpdate;
            var info = logic.JobInfo;
            info.Started = true;
            ErrorOutputForwarder.CurrentJob.Value = info;

            try
            {
                if (logic.Go(config, logic._usedOutputFilenames) == 0)
                {
                    logUpdate?.Invoke("Finished.", info);
                    statusUpdate?.Invoke("Finished", ProgressStyle.Continuous, info);
                    percentageUpdate?.Invoke(100, 100, info);
                }
                else
                {
                    logUpdate?.Invoke("Failed - " + logic._errorMessage, info);
                    statusUpdate?.Invoke("Failed", ProgressStyle.Continuous, info);
                    percentageUpdate?.Invoke(-99, 100, info);
                }
            }
            catch (Exception e)
            {
                try
                {
                    logUpdate?.Invoke("Failed - " + e, info);
                    statusUpdate?.Invoke("Failed", ProgressStyle.Continuous, info);
                    percentageUpdate?.Invoke(-99, 100, info);
                }
                catch (Exception)
                {
                    //probably nothing left to report to
                }
            }
            finally
            {
                ErrorOutputForwarder.CurrentJob.Value = null;
            }

            info.Finished = true;
        }
    }
}
