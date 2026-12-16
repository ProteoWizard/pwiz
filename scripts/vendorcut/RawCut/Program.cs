using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using ThermoFisher.CommonCore.Data.Business;
using ThermoFisher.CommonCore.Data.FilterEnums;
using ThermoFisher.CommonCore.Data.Interfaces;
using ThermoFisher.CommonCore.RawFileReader;
using ThermoFisher.CommonCore.RawFileReader.Writers;

namespace RawCut
{
    /// <summary>
    /// Copies the first N scans of a Thermo .raw file into a new .raw, using the CommonCore
    /// binary-conversion writer.
    ///
    /// Only a PREFIX is supported, deliberately. Scan numbers are preserved, so the
    /// "Master Scan Number:" trailer - which is how an SPS-MS3 names its parent MS2 - still
    /// points at a scan that exists. An arbitrary window would renumber the scans and silently
    /// break those links.
    /// </summary>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            if (args.Length < 3)
            {
                Console.Error.WriteLine("usage: RawCut <input.raw> <output.raw> <lastScan>");
                return 2;
            }

            string input = args[0];
            string output = args[1];
            if (!int.TryParse(args[2], out int lastWanted) || lastWanted < 1)
            {
                Console.Error.WriteLine("lastScan must be a positive integer.");
                return 2;
            }
            if (!File.Exists(input))
            {
                Console.Error.WriteLine($"input not found: {input}");
                return 2;
            }

            var src = RawFileReaderAdapter.FileFactory(input);
            if (src == null || !src.IsOpen || src.IsError)
            {
                Console.Error.WriteLine($"could not open {input}: {src?.FileError?.ErrorMessage}");
                return 1;
            }

            src.SelectInstrument(Device.MS, 1);

            // Diagnostic only: a real fixture must start at the first scan so scan numbers,
            // and therefore the "Master Scan Number:" trailers, stay valid.
            int firstScan = src.RunHeaderEx.FirstSpectrum;
            foreach (string arg in args)
            {
                if (arg.StartsWith("--from=", StringComparison.Ordinal)
                    && int.TryParse(arg.AsSpan("--from=".Length), out int fromScan))
                {
                    firstScan = fromScan;
                }
            }
            int lastScan = Math.Min(lastWanted, src.RunHeaderEx.LastSpectrum);
            Console.WriteLine($"source {Path.GetFileName(input)}: scans {firstScan}-{src.RunHeaderEx.LastSpectrum}");
            Console.WriteLine($"writing scans {firstScan}-{lastScan} to {output}");

            // --packets <otherFile>: compare this file's packets with another's, scan by scan.
            int packetsAt = Array.IndexOf(args, "--packets");
            if (packetsAt >= 0)
            {
                var other = RawFileReaderAdapter.FileFactory(args[packetsAt + 1]);
                other.SelectInstrument(Device.MS, 1);
                Packets.Compare(src, "source", other, "cut   ", firstScan, lastScan);
                other.Dispose();
                src.Dispose();
                return 0;
            }

            bool inspect = Array.IndexOf(args, "--inspect") >= 0;
            if (inspect)
            {
                var labels = src.GetTrailerExtraHeaderInformation();
                Console.WriteLine($"trailer fields ({labels.Length}):");
                for (int f = 0; f < labels.Length; f++)
                {
                    string label = labels[f].Label ?? string.Empty;
                    if (label.Contains("SPS") || label.Contains("Master Scan") || label.Contains("Scan Event")
                        || label.Contains("Charge") || label.Contains("Isolation"))
                    {
                        Console.WriteLine($"   [{f}] {label} = {src.GetTrailerExtraValue(firstScan, f)}");
                    }
                }

                for (int scan = firstScan; scan <= lastScan; scan++)
                {
                    var stats = src.GetScanStatsForScanNumber(scan);
                    var segmented = src.GetSegmentedScanFromScanNumber(scan, stats);
                    var centroid = src.GetCentroidStream(scan, false);
                    var scanObject = Scan.FromFile(src, scan, null);
                    double[] frequencies = TryFrequencies(scanObject);
                    Console.WriteLine(
                        $"scan {scan,3}: type={stats.ScanType,-28} centroid={src.IsCentroidScanFromScanNumber(scan),-5} " +
                        $"positions={segmented.Positions?.Length ?? -1,6} segments={segmented.SegmentCount,3} " +
                        $"segSizes={(segmented.SegmentSizes == null ? "null" : string.Join("/", segmented.SegmentSizes)),-10} " +
                        $"flags={segmented.Flags?.Length ?? -1,6} ranges={segmented.Ranges?.Length ?? -1,3} " +
                        $"centroidLen={centroid?.Length ?? -1,6} freq={frequencies?.Length ?? -1,6} " +
                        $"noise={(scanObject.HasNoiseTable ? scanObject.GenerateNoiseTable().Length : -1),5} " +
                        $"freqNote={FrequencyNote(scanObject)}");
                }
                src.Dispose();
                return 0;
            }

            if (File.Exists(output))
                File.Delete(output);

            // The file-level writer. Its only factory is internal, so it is reached by
            // reflection. It creates the .raw itself and owns the RawFileInfo registry the
            // device writer then registers into; without it the device writes data into a file
            // with no header, which reads back as IsError.
            var adapterType = typeof(ReceivedMsDataWriter).Assembly
                .GetType("ThermoFisher.CommonCore.RawFileReader.Writers.RawFileWriterAdapter");
            var factory = adapterType?.GetMethod("GetRawFileWriter",
                BindingFlags.Public | BindingFlags.Static);
            if (factory == null)
            {
                Console.Error.WriteLine("RawFileWriterAdapter.GetRawFileWriter not found.");
                return 1;
            }
            var fileWriter = (IRawFileWriter)factory.Invoke(null, new object[] { output, true, true });
            fileWriter.ShouldSaveChanges = true;
            Console.WriteLine($"  file writer: name={fileWriter.RawFileName} isError={fileWriter.IsError} " +
                              $"exists={File.Exists(output)}");

            var trailerHeader = src.GetTrailerExtraHeaderInformation();
            int centroidedScans = 0;
            double probeMass = 0;
            bool saved = false;

            // This acquisition registers no method scan events at all (Segments and ScanEvents
            // both 0): every scan's event lives in the per-scan trailer, as it does for any fully
            // data-dependent method. PrepareForRun would then register an empty event table and
            // WriteInstData would silently refuse every scan, because it cannot resolve the
            // scan's (segment, event). So build the table from the events of the scans actually
            // being written, one segment, and number the scans into it 1-based.
            var perScanEvents = new List<IScanEvent>();
            for (int scan = firstScan; scan <= lastScan; scan++)
            {
                var sourceEvent = src.GetScanEventForScanNumber(scan);
                perScanEvents.Add(src.IsCentroidScanFromScanNumber(scan)
                    ? sourceEvent
                    : new ScanEventBuilder(sourceEvent) { ScanData = ScanDataType.Centroid });
            }

            // Write the file header BEFORE the device opens its data stream. The device appends
            // packets from wherever the file currently ends, and SaveRawFile later writes the
            // header at the start - so with no header in place yet the packets begin at offset 0
            // and the save overwrites the earliest ones. (Measured: of 12 scans only the last 4
            // survived, the header being 3,964 bytes.)
            bool headerWritten = fileWriter.SaveRawFile(true);
            Console.WriteLine($"  file header written up front: {headerWritten}, file now " +
                              $"{(File.Exists(output) ? new FileInfo(output).Length : -1)} bytes");

            var receiver = new ReceivedMsDataWriter(output);
            Console.WriteLine($"  device after construction: {DeviceWriterError(receiver)}");
            using (var writer = new BinaryConversionMsWriter(receiver))
            {
                var headers = new MassSpecGenericHeaders
                {
                    StatusLogHeader = src.GetStatusLogHeaderInformation(),
                    TrailerExtraHeader = trailerHeader,
                    TuneHeader = src.GetTuneDataHeaderInformation(),
                };

                var runHeader = new MassSpecRunHeaderInfo
                {
                    ExpectedRunTime = src.RunHeaderEx.ExpectedRunTime,
                    MassResolution = src.RunHeaderEx.MassResolution,
                    Comment1 = src.RunHeaderEx.Comment1,
                    Comment2 = src.RunHeaderEx.Comment2,
                    Precision = src.RunHeaderEx.FilterMassPrecision,
                };

                var instrument = new InstrumentData(src.GetInstrumentData());
                var scanEvents = new ScanEventsBuilder();
                scanEvents.AddSegment(perScanEvents);

                // BinaryConversionMsWriter.PrepareForRun discards the receiver's return value and
                // sets IsPreparedForRun unconditionally, so a device-level failure here is
                // invisible. The device only becomes ready when instrument info, expected run
                // time and ALL generic headers have been written, so print what it is given.
                Console.WriteLine($"  runHeader: expectedRunTime={runHeader.ExpectedRunTime} " +
                                  $"massResolution={runHeader.MassResolution} precision={runHeader.Precision} " +
                                  $"comment1='{runHeader.Comment1}' comment2='{runHeader.Comment2}'");
                Console.WriteLine($"  headers: statusLog={headers.StatusLogHeader?.Length ?? -1} " +
                                  $"trailerExtra={headers.TrailerExtraHeader?.Length ?? -1} " +
                                  $"tune={headers.TuneHeader?.Length ?? -1} tuneDataCount={src.GetTuneDataCount()}");

                bool prepared = writer.PrepareForRun(instrument, headers, runHeader, scanEvents);
                Console.WriteLine($"PrepareForRun returned {prepared}; IsPreparedForRun={writer.IsPreparedForRun} " +
                                  $"HasError={writer.HasError} code={writer.ErrorCode} msg='{writer.ErrorMessage}' " +
                                  $"warn='{writer.WarningMessage}' " +
                                  $"segments={scanEvents.Segments} scanEvents={scanEvents.ScanEvents} " +
                                  $"eventsInSeg0={(scanEvents.Segments > 0 ? scanEvents.GetEventCount(0) : -1)}");
                if (!prepared)
                    return 1;

                for (int i = 0; i < src.GetTuneDataCount(); i++)
                {
                    if (!writer.WriteTuneData(src.GetTuneDataValues(i)))
                        Console.Error.WriteLine($"  warning: tune data {i} not written: {writer.ErrorMessage}");
                }

                for (int scan = firstScan; scan <= lastScan; scan++)
                {
                    var sourceStats = src.GetScanStatsForScanNumber(scan);
                    var scanEvent = perScanEvents[scan - firstScan];
                    var scanObject = Scan.FromFile(src, scan, null);

                    // Everything handed to the writer is ours. The reader's ScanStatistics and
                    // SegmentedScan are wrappers over the source file, and the writer is the
                    // binary-conversion path, meant to be fed freshly built objects.
                    var stats = PlainScanStatistics.CopyOf(sourceStats);
                    stats.SegmentNumber = 0;
                    // 0-based: the segment's events are indexed from 0, and a 1-based number
                    // makes the reader ask for one past the end ("Cannot get scan event for 12").
                    stats.ScanEventNumber = scan - firstScan;

                    MsInstrumentData data;
                    if (src.IsCentroidScanFromScanNumber(scan))
                    {
                        // Both blocks of the packet come from ONE centroid stream, including its
                        // reference and exception peaks. The packer sizes the centroid block from
                        // ScanData and the label block from CentroidData, so the two must describe
                        // the same peaks: mixing GetSegmentedScanFromScanNumber (which omits the
                        // reference peaks) with a reference-inclusive stream loses a peak on read.
                        // An ion-trap centroid scan has no label peaks at all - its data lives
                        // only in the segmented scan - so only derive both blocks from the
                        // centroid stream when there is one.
                        var centroids = src.GetCentroidStream(scan, true);
                        bool hasLabels = centroids != null && centroids.Length > 0;
                        data = new MsInstrumentData
                        {
                            StatisticsData = stats,
                            ScanData = PlainSegmentedScan.CopyOf(hasLabels
                                ? centroids.ToSegmentedScan()
                                : src.GetSegmentedScanFromScanNumber(scan, sourceStats)),
                            CentroidData = hasLabels ? centroids : null,
                            EventData = scanEvent,
                        };
                    }
                    else
                    {
                        // An FT profile packet is stored frequency-domain, and the packer indexes
                        // a frequency table while compressing it. GenerateFrequencyTable returns
                        // an EMPTY array for this file, so those frequencies cannot be recovered
                        // through the reader and the profile packet cannot be rebuilt faithfully.
                        // Write such scans centroided instead. Only the survey MS1 scans are
                        // profile here, and the precursor links under test do not depend on their
                        // peak shape - but the result is NOT a byte-faithful copy of the source.
                        // Use the instrument's OWN label peaks rather than Scan.ToCentroid, which
                        // recomputes them and leaves the centroid stream inconsistent with the
                        // packet: reading such a scan back fails with "Error while retrieving
                        // centroid peaks ... position may not be greater or equal to the capacity
                        // of the accessor". Deriving both arrays from the one centroid stream keeps
                        // them in step, and the label peaks are what the instrument recorded.
                        var centroidStream = src.GetCentroidStream(scan, true);
                        stats.IsCentroidScan = true;
                        // MassSpecDeviceWriter picks the packet from StatisticsData.PacketType, not
                        // from IsCentroidScan or the scan event, so this has to move too - otherwise
                        // the data is centroid but it still runs the FT profile packer.
                        stats.PacketType = (int)SpectrumPacketType.FtCentroid;
                        // PacketCount still describes the PROFILE scan (tens of thousands of
                        // points). Left alone, the reader sizes the centroid array from it and
                        // indexes past the end of the few hundred label peaks actually written:
                        // "Error while retrieving centroid peaks ... position may not be greater
                        // or equal to the capacity of the accessor".
                        stats.PacketCount = centroidStream.Length;
                        var fromCentroid = centroidStream.ToSegmentedScan();
                        Console.WriteLine(
                            $"  scan {scan} centroiding: stream len={centroidStream.Length} " +
                            $"masses={centroidStream.Masses?.Length ?? -1} ints={centroidStream.Intensities?.Length ?? -1} " +
                            $"noises={centroidStream.Noises?.Length ?? -1} baselines={centroidStream.Baselines?.Length ?? -1} " +
                            $"resolutions={centroidStream.Resolutions?.Length ?? -1} charges={centroidStream.Charges?.Length ?? -1} " +
                            $"| segmented pos={fromCentroid.Positions?.Length ?? -1} " +
                            $"ints={fromCentroid.Intensities?.Length ?? -1} flags={fromCentroid.Flags?.Length ?? -1} " +
                            $"segs={fromCentroid.SegmentCount} ranges={fromCentroid.MassRanges?.Count ?? -1} " +
                            $"segLenSum={fromCentroid.SegmentLengths?.Sum() ?? -1} " +
                            $"labelPeaks={PlainCentroid.CopyOf(centroidStream).GetLabelPeaks()?.Length ?? -1}");
                        data = new MsInstrumentData
                        {
                            StatisticsData = stats,
                            ScanData = PlainSegmentedScan.CopyOf(fromCentroid),
                            CentroidData = PlainCentroid.CopyOf(centroidStream),
                            EventData = scanEvent,
                        };
                        centroidedScans++;
                    }

                    if (scan == firstScan + 1 && data.ScanData?.Positions is { Length: > 0 } probePositions)
                        probeMass = probePositions[0];

                    if (!writer.WriteInstData(data))
                    {
                        Console.Error.WriteLine(
                            $"scan {scan}: WriteInstData failed. code={writer.ErrorCode} msg='{writer.ErrorMessage}' " +
                            $"warn='{writer.WarningMessage}' prepared={writer.IsPreparedForRun} " +
                            $"eventNumber={stats.ScanEventNumber} segment={stats.SegmentNumber} " +
                            $"packetType={stats.PacketType} centroid={stats.IsCentroidScan} " +
                            $"positions={data.ScanData?.Positions?.Length ?? -1}");
                        return 1;
                    }
                    // No WriteInstScanIndex call here: WriteInstData already writes the scan index
                    // itself (MassSpecDeviceWriter.WriteInstData ends with it). Calling it again
                    // gives the run header two index entries per scan, and the file then claims
                    // twice as many spectra as it holds.

                    // Read each trailer field by index rather than taking the formatted string
                    // array, so values keep their native types. "SPS Masses:" and
                    // "Master Scan Number:" live here and are the whole point of the fixture.
                    var trailer = new object[trailerHeader.Length];
                    for (int field = 0; field < trailerHeader.Length; field++)
                        trailer[field] = src.GetTrailerExtraValue(scan, field);

                    if (!writer.WriteTrailerExtraData(trailer))
                    {
                        Console.Error.WriteLine($"scan {scan}: WriteTrailerExtraData failed: {writer.ErrorMessage}");
                        return 1;
                    }
                }

                // Finalise the file BEFORE the device writer is disposed. Disposing it closes the
                // memory-mapped views that SaveRawFile reads, and saving after that fails with
                // "The memory mapped file doesn't exist." and renames the output _CORRUPTED.
                // Saving has to happen before the device writer is disposed, because Dispose
                // closes the memory-mapped views SaveRawFile reads. But Dispose is also what
                // clears "in acquisition" on the device run header, without which a reader
                // refuses the file. So do that part of Dispose's job here, in the same way it
                // does, and leave the rest to Dispose.
                // Did the peak data reach the file before the save, and survive it?
                if (probeMass > 0)
                    Console.WriteLine($"  probe mass {probeMass:R} present BEFORE save: {MassInFile(output, probeMass)}");

                // Flush the packet streams WITHOUT disposing them. The scan data is buffered in
                // the device's BinaryWriters until Dispose flushes them, and SaveRawFile stitches
                // the temp files as they are on disk - so saving first produces a file with
                // correct metadata and NO peak data (every spectrum defaultArrayLength=0), while
                // saving after Dispose fails because Dispose also closes the memory-mapped views.
                Console.WriteLine($"  flushing data streams: {FlushDataStreams(receiver)}");

                Console.WriteLine($"  clearing in-acquisition: {ClearInAcquisition(fileWriter)} " +
                                  $"| device: {ClearDeviceInAcquisition(receiver)}");
                Console.WriteLine($"  before save: isError={fileWriter.IsError} exists={File.Exists(output)} " +
                                  $"size={(File.Exists(output) ? new FileInfo(output).Length : -1)}");
                saved = fileWriter.SaveRawFile(false);
                if (probeMass > 0)
                    Console.WriteLine($"  probe mass present AFTER save: {MassInFile(output, probeMass)}");
            }

            Console.WriteLine($"  SaveRawFile returned {saved}; isError={fileWriter.IsError}");
            Console.WriteLine($"  save errors: {FileWriterErrors(fileWriter)}");
            (fileWriter as IDisposable)?.Dispose();

            src.Dispose();

            var info = new FileInfo(output);
            // (summary printed below)
            Console.WriteLine(info.Exists
                ? $"wrote {output} ({info.Length:N0} bytes); {centroidedScans} profile scan(s) written centroided"
                : $"NO OUTPUT PRODUCED at {output}");
            return info.Exists ? 0 : 1;
        }

        /// <summary>
        /// The device writer's own error state, which the BinaryConversion layer never surfaces.
        /// MassSpecDeviceWriter's constructor swallows failures into DevErrors and simply leaves
        /// the device in its New state, after which every write returns false with no message.
        /// </summary>
        private static string DeviceWriterError(ReceivedMsDataWriter receiver)
        {
            var field = typeof(ReceivedMsDataWriter).GetField("_writer",
                BindingFlags.NonPublic | BindingFlags.Instance);
            object device = field?.GetValue(receiver);
            if (device == null)
                return "(no _writer field)";

            var parts = new List<string>();
            foreach (string name in new[] { "HasError", "ErrorMessage", "IsError", "IsInError" })
            {
                var property = device.GetType().GetProperty(name,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (property != null)
                    parts.Add($"{name}={property.GetValue(device)}");
            }

            var status = device.GetType().GetField("DeviceAcqStatus",
                BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy);
            object acq = status?.GetValue(device);
            if (acq != null)
            {
                var state = acq.GetType().GetField("_deviceStatus", BindingFlags.NonPublic | BindingFlags.Instance);
                parts.Add($"deviceStatus={state?.GetValue(acq)}");
            }

            // Walk the base types for the fields that say how far construction got.
            for (var type = device.GetType(); type != null; type = type.BaseType)
            {
                foreach (var member in type.GetFields(BindingFlags.NonPublic | BindingFlags.Public
                                                      | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    if (member.Name.IndexOf("rawFileInfo", StringComparison.OrdinalIgnoreCase) < 0
                        && member.Name.IndexOf("registeredDevice", StringComparison.OrdinalIgnoreCase) < 0
                        && member.Name.IndexOf("InCreation", StringComparison.OrdinalIgnoreCase) < 0
                        && member.Name.IndexOf("readOnly", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }
                    object value = member.GetValue(device);
                    parts.Add($"{member.Name}={(value == null ? "NULL" : value.ToString())}");
                }
            }
            return string.Join(" ", parts);
        }

        /// <summary>Is this m/z, as written, anywhere in the file?</summary>
        private static bool MassInFile(string path, double mass)
        {
            try
            {
                byte[] needle = BitConverter.GetBytes(mass);
                byte[] bytes = File.ReadAllBytes(path);
                for (int i = 0; i + 8 <= bytes.Length; i++)
                {
                    int k = 0;
                    while (k < 8 && bytes[i + k] == needle[k]) k++;
                    if (k == 8) return true;
                }
                return false;
            }
            catch (Exception) { return false; }
        }

        /// <summary>
        /// Flushes the device's data stream writers, the part of Dispose that has to happen
        /// before SaveRawFile stitches the temp files, without the part that closes the views.
        /// </summary>
        private static string FlushDataStreams(ReceivedMsDataWriter receiver)
        {
            object device = typeof(ReceivedMsDataWriter)
                .GetField("_writer", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(receiver);
            if (device == null)
                return "(no device)";

            object writers = null;
            for (var type = device.GetType(); type != null && writers == null; type = type.BaseType)
            {
                writers = type.GetField("DataStreamWriters",
                              BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)?.GetValue(device)
                          ?? type.GetProperty("DataStreamWriters",
                              BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)?.GetValue(device);
            }
            if (writers is not System.Collections.IEnumerable list)
                return "(no DataStreamWriters)";

            int flushed = 0, failed = 0;
            foreach (object writer in list)
            {
                if (writer == null)
                    continue;
                try
                {
                    writer.GetType().GetMethod("Flush", Type.EmptyTypes)?.Invoke(writer, null);
                    var baseStream = writer.GetType().GetProperty("BaseStream",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(writer);
                    if (baseStream is FileStream fs)
                        Console.WriteLine($"      stream: {fs.Name} ({fs.Length} bytes)");
                    // Closing releases the temp data file, which is what StitchFiles reads.
                    // A Flush alone leaves the handle open and the stitch picks up nothing.
                    (writer as IDisposable)?.Dispose();
                    flushed++;
                }
                catch (Exception)
                {
                    failed++;
                }
            }
            return $"{flushed} flushed, {failed} failed";
        }

        /// <summary>
        /// Does what BaseDeviceWriter.Dispose does first: writes isInAcq=false onto the device
        /// run header's memory map, so the saved file is not refused as still being acquired.
        /// </summary>
        private static string ClearDeviceInAcquisition(ReceivedMsDataWriter receiver)
        {
            object device = typeof(ReceivedMsDataWriter)
                .GetField("_writer", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(receiver);
            if (device == null)
                return "(no device)";

            object accessor = null;
            object errors = null;
            for (var type = device.GetType(); type != null && (accessor == null || errors == null); type = type.BaseType)
            {
                accessor ??= type.GetField("_runHeaderMemMapAccessor",
                    BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(device);
                errors ??= type.GetField("DevErrors",
                    BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)?.GetValue(device);
            }
            if (accessor == null)
                return "(no run header accessor)";

            var extension = device.GetType().Assembly
                .GetType("ThermoFisher.CommonCore.RawFileReader.Writers.RunHeaderExtension");
            var save = extension?.GetMethod("SaveIsInAcquisition",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (save == null)
                return "(no SaveIsInAcquisition)";
            try
            {
                object result = save.Invoke(null, new[] { accessor, false, errors });
                return $"SaveIsInAcquisition={result}";
            }
            catch (Exception ex)
            {
                return $"SaveIsInAcquisition threw {ex.InnerException?.GetType().Name ?? ex.GetType().Name}";
            }
        }

        /// <summary>
        /// Clears the in-acquisition flag on the file writer's RawFileInfo, so the saved file is
        /// readable instead of being refused as still being acquired.
        /// </summary>
        private static string ClearInAcquisition(IRawFileWriter fileWriter)
        {
            var results = new List<string>();
            for (var type = fileWriter.GetType(); type != null; type = type.BaseType)
            {
                foreach (var member in type.GetFields(BindingFlags.NonPublic | BindingFlags.Public
                                                      | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    object target = member.GetValue(fileWriter);
                    var property = target?.GetType().GetProperty("IsInAcquisition",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (property == null || !property.CanWrite)
                        continue;
                    try
                    {
                        property.SetValue(target, false);
                        results.Add($"{member.Name}.IsInAcquisition={property.GetValue(target)}");
                    }
                    catch (Exception ex)
                    {
                        results.Add($"{member.Name} failed: {ex.GetType().Name}");
                    }
                }
            }
            return results.Count == 0 ? "(no IsInAcquisition found)" : string.Join(" ", results);
        }

        /// <summary>
        /// The file writer's accumulated errors and its step-by-step save trace, neither of
        /// which reaches the caller of SaveRawFile.
        /// </summary>
        private static string FileWriterErrors(IRawFileWriter fileWriter)
        {
            var parts = new List<string>();
            for (var type = fileWriter.GetType(); type != null; type = type.BaseType)
            {
                foreach (var member in type.GetFields(BindingFlags.NonPublic | BindingFlags.Public
                                                      | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    if (member.Name.IndexOf("error", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    object errors = member.GetValue(fileWriter);
                    if (errors == null)
                        continue;
                    foreach (string name in new[] { "ErrorCode", "ErrorMessage", "HasError", "WarningMessage" })
                    {
                        var property = errors.GetType().GetProperty(name,
                            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        if (property != null)
                            parts.Add($"{name}={property.GetValue(errors)}");
                    }
                    foreach (var inner in errors.GetType().GetFields(BindingFlags.NonPublic | BindingFlags.Instance))
                    {
                        if (inner.Name.IndexOf("info", StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        parts.Add($"{inner.Name}=[{inner.GetValue(errors)}]");
                    }
                }
            }
            return parts.Count == 0 ? "(none found)" : string.Join(" | ", parts);
        }

        /// <summary>
        /// Why a scan has no frequency table, for the inspect output.
        /// </summary>
        private static string FrequencyNote(Scan scan)
        {
            try
            {
                double[] frequencies = scan.GenerateFrequencyTable();
                return frequencies == null ? "null" : $"len={frequencies.Length}";
            }
            catch (Exception ex)
            {
                return $"{ex.GetType().Name}: {ex.Message}";
            }
        }

        /// <summary>
        /// The frequency table for a scan, or null when the scan has none (ion-trap scans) or
        /// the reader declines to build one. Returning null leaves Frequencies unset, which is
        /// correct for any packet type that is not FT profile.
        /// </summary>
        private static double[] TryFrequencies(Scan scan)
        {
            try
            {
                double[] frequencies = scan.GenerateFrequencyTable();
                return frequencies != null && frequencies.Length > 0 ? frequencies : null;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
