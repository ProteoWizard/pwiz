/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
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
package org.proteowizard.skyline.algorithms;

import com.sun.jna.Pointer;
import com.sun.jna.Structure;
import com.sun.jna.ptr.PointerByReference;

import java.io.IOException;
import java.nio.ByteBuffer;
import java.nio.channels.FileChannel;
import java.nio.file.Path;
import java.nio.file.StandardOpenOption;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.function.Function;
import java.util.function.Supplier;

import static org.proteowizard.skyline.algorithms.SkylineAlgorithms.check;
import static org.proteowizard.skyline.algorithms.SkylineAlgorithms.library;
import static org.proteowizard.skyline.algorithms.SkylineAlgorithms.text;

/**
 * A .skyd file, Skyline's cache of the chromatograms of a document, of any format version: the
 * data files, the chromatogram groups and what each was extracted for. Opening reads everything
 * but the chromatograms themselves, which {@link #readChromatograms} reads when wanted. One thread
 * at a time.
 */
public final class SkydFile implements AutoCloseable
{
    /** Structures are copied from the native library in blocks of this many */
    private static final int BLOCK_SIZE = 10000;

    // skyline_chrom_transition.flags
    private static final int TRANSITION_MISSING_MASS_ERRORS = 0x04;

    private final SkylineAlgorithms.NativeLibrary _lib = library();
    private final FileChannel _channel;
    private final boolean _ownsChannel;
    // Held so the callback is not garbage collected while the native library may call it
    private final SkydNative.ReadCallback _callback;
    private Pointer _skyd;
    private final List<SkydDataFile> _dataFiles;
    private final List<ChromatogramGroup> _groups;

    /**
     * The newest .skyd format version this library reads. Skyline asks a server for it before
     * sending a document, to know whether it must write an older version.
     */
    public static int getNewestReadableVersion()
    {
        return library().skyline_skyd_newest_readable_version();
    }

    /**
     * Opens a .skyd file read through a channel, which must stay open until this is closed.
     * @throws UnsupportedVersionException for a file only a newer library can read
     */
    public static SkydFile open(FileChannel channel) throws IOException
    {
        return new SkydFile(channel, false);
    }

    /**
     * Opens a .skyd file, which stays open until this is closed.
     * @throws UnsupportedVersionException for a file only a newer library can read
     */
    public static SkydFile open(Path path) throws IOException
    {
        FileChannel channel = FileChannel.open(path, StandardOpenOption.READ);
        try
        {
            return new SkydFile(channel, true);
        }
        catch (IOException | RuntimeException e)
        {
            channel.close();
            throw e;
        }
    }

    private SkydFile(FileChannel channel, boolean ownsChannel) throws IOException
    {
        _channel = channel;
        _ownsChannel = ownsChannel;
        _callback = (context, position, buffer, count) -> {
            try
            {
                ByteBuffer byteBuffer = buffer.getByteBuffer(0, count);
                int total = 0;
                while (byteBuffer.hasRemaining())
                {
                    int read = _channel.read(byteBuffer, position + total);
                    if (read < 0)
                    {
                        break;
                    }
                    total += read;
                }
                return total;
            }
            catch (Throwable e)
            {
                // Nothing may be thrown back into native code
                return -1;
            }
        };
        PointerByReference skyd = new PointerByReference();
        PointerByReference error = new PointerByReference();
        check(_lib.skyline_skyd_open(_callback, null, channel.size(), skyd, error), error);
        _skyd = skyd.getValue();
        try
        {
            SkydNative.SkydInfo info = new SkydNative.SkydInfo();
            check(_lib.skyline_skyd_get_info(_skyd, info, error), error);
            int newestReadable = getNewestReadableVersion();
            if (info.version_required > newestReadable)
            {
                throw new UnsupportedVersionException(info.version_required, newestReadable);
            }
            _dataFiles = readAll(info.file_count, SkydNative.CachedFileStruct::new,
                    (start, count, first) -> _lib.skyline_skyd_get_files(_skyd, start, count, first, error), error,
                    SkydDataFile::fromStruct);
            List<ChromatogramGroupId> groupIds = readGroupIds(info.group_id_count);
            List<ChromatogramTransition> transitions = readAll(info.transition_count, SkydNative.TransitionStruct::new,
                    (start, count, first) -> _lib.skyline_skyd_get_transitions(_skyd, start, count, first, error), error,
                    SkydFile::toTransition);
            List<SkydNative.GroupHeaderStruct> headers = readAll(info.group_count, SkydNative.GroupHeaderStruct::new,
                    (start, count, first) -> _lib.skyline_skyd_get_group_headers(_skyd, start, count, first, error), error,
                    header -> header);
            List<ChromatogramGroup> groups = new ArrayList<>(headers.size());
            for (SkydNative.GroupHeaderStruct header : headers)
            {
                groups.add(toGroup(groups.size(), header, groupIds, transitions));
            }
            _groups = Collections.unmodifiableList(groups);
        }
        catch (IOException | RuntimeException e)
        {
            // open(Path) closes the channel
            _lib.skyline_skyd_close(_skyd);
            _skyd = null;
            throw e;
        }
    }

    /** The data files whose chromatograms are in the file */
    public List<SkydDataFile> getDataFiles()
    {
        return _dataFiles;
    }

    /**
     * The data file a path in the document refers to: the one with that path, or else the first at the same
     * {@link SkydDataFile#location()}, since the document and the .skyd file may differ in the settings after
     * "?". Null when there is none.
     */
    public SkydDataFile findDataFile(String filePath)
    {
        for (SkydDataFile dataFile : _dataFiles)
        {
            if (dataFile.filePath().equals(filePath))
            {
                return dataFile;
            }
        }
        String location = SkydDataFile.locationOf(filePath);
        for (SkydDataFile dataFile : _dataFiles)
        {
            if (dataFile.location().equals(location))
            {
                return dataFile;
            }
        }
        return null;
    }

    /** The chromatogram groups, in order of precursor m/z (whole-file chromatograms, with 0, first) */
    public List<ChromatogramGroup> getGroups()
    {
        return _groups;
    }

    /**
     * The groups whose precursor m/z is within tolerance of precursorMz, with the same polarity, in order of
     * precursor m/z, as Skyline finds the chromatograms of a precursor.
     */
    public List<ChromatogramGroup> findGroups(double precursorMz, boolean negativePolarity, double tolerance)
    {
        // Skyline sorts the groups negative polarity first, then by m/z
        int low = 0;
        int high = _groups.size();
        while (low < high)
        {
            int mid = (low + high) >>> 1;
            if (compare(_groups.get(mid), negativePolarity, precursorMz - tolerance) < 0)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }
        int end = low;
        while (end < _groups.size() && compare(_groups.get(end), negativePolarity, precursorMz + tolerance) <= 0)
        {
            end++;
        }
        return _groups.subList(low, end);
    }

    private static int compare(ChromatogramGroup group, boolean negativePolarity, double precursorMz)
    {
        if (group.negativePolarity() != negativePolarity)
        {
            return group.negativePolarity() ? -1 : 1;
        }
        return Double.compare(group.precursorMz(), precursorMz);
    }

    /**
     * skyline_skyd_read_chromatograms: reads and decodes a group's chromatograms as they are stored; when the
     * group's chromatograms each have their own times, those are the times of their own scans
     */
    public List<Chromatogram> readChromatograms(ChromatogramGroup group) throws SkylineAlgorithms.SkylineAlgorithmsException
    {
        return readChromatograms(group, false);
    }

    /**
     * As {@link #readChromatograms}, with the chromatograms on one set of times as Skyline interpolates them
     * (skyline_chromatograms_interpolate), so that they can be plotted and summed together
     */
    public List<Chromatogram> readInterpolatedChromatograms(ChromatogramGroup group) throws SkylineAlgorithms.SkylineAlgorithmsException
    {
        return readChromatograms(group, true);
    }

    private List<Chromatogram> readChromatograms(ChromatogramGroup group, boolean interpolate)
            throws SkylineAlgorithms.SkylineAlgorithmsException
    {
        PointerByReference chromatograms = new PointerByReference();
        PointerByReference error = new PointerByReference();
        check(_lib.skyline_skyd_read_chromatograms(_skyd, group.index(), chromatograms, error), error);
        return SkydNative.readChromatograms(chromatograms.getValue(), interpolate);
    }

    /** Releases the native reader, and closes the file when it was opened by path */
    @Override
    public void close() throws IOException
    {
        if (_skyd != null)
        {
            _lib.skyline_skyd_close(_skyd);
            _skyd = null;
        }
        if (_ownsChannel)
        {
            _channel.close();
        }
    }

    /** A file written by a newer Skyline than this library knows */
    public static class UnsupportedVersionException extends SkylineAlgorithms.SkylineAlgorithmsException
    {
        private static final long serialVersionUID = 1L;

        public UnsupportedVersionException(int versionRequired, int newestReadable)
        {
            super(SkylineAlgorithms.STATUS_INVALID_DATA, SkylineAlgorithms.ERROR_NONE,
                    "The .skyd file needs format version " + versionRequired + ", and the newest this library reads is " +
                            newestReadable);
        }
    }

    private interface BlockReader<T>
    {
        int read(int start, int count, T first);
    }

    /** Copies count structures out of the native library in blocks, converting each */
    private static <T extends Structure, R> List<R> readAll(int count, Supplier<T> newStruct,
                                                           BlockReader<T> reader, PointerByReference error,
                                                           Function<T, R> convert)
            throws SkylineAlgorithms.SkylineAlgorithmsException
    {
        List<R> result = new ArrayList<>(count);
        for (int start = 0; start < count; start += BLOCK_SIZE)
        {
            int n = Math.min(BLOCK_SIZE, count - start);
            @SuppressWarnings("unchecked")
            T[] block = (T[]) newStruct.get().toArray(n);
            check(reader.read(start, n, block[0]), error);
            for (T struct : block)
            {
                struct.read();
                result.add(convert.apply(struct));
            }
        }
        return Collections.unmodifiableList(result);
    }

    private List<ChromatogramGroupId> readGroupIds(int count) throws SkylineAlgorithms.SkylineAlgorithmsException
    {
        PointerByReference error = new PointerByReference();
        List<SkydNative.GroupIdStruct> structs = readAll(count, SkydNative.GroupIdStruct::new,
                (start, n, first) -> _lib.skyline_skyd_get_group_ids(_skyd, start, n, first, error), error,
                struct -> struct);
        List<ChromatogramGroupId> groupIds = new ArrayList<>(count);
        for (int i = 0; i < count; i++)
        {
            SkydNative.GroupIdStruct struct = structs.get(i);
            ChromatogramTarget target = struct.has_target == 0 ? null : new ChromatogramTarget(
                    text(struct.modified_peptide_sequence), text(struct.name), text(struct.formula),
                    Double.isNaN(struct.mono_mass) ? null : struct.mono_mass,
                    Double.isNaN(struct.average_mass) ? null : struct.average_mass,
                    text(struct.inchikey), text(struct.cas), text(struct.hmdb), text(struct.inchi), text(struct.smiles),
                    text(struct.kegg));
            groupIds.add(new ChromatogramGroupId(target, text(struct.qc_trace_name), text(struct.qc_trace_type_with_units),
                    readSpectrumFilter(i, struct.spectrum_filter_clause_count, struct.spectrum_filter_predicate_count)));
        }
        return groupIds;
    }

    private List<List<SpectrumFilterPredicate>> readSpectrumFilter(int groupIdIndex, int clauseCount, int predicateCount)
            throws SkylineAlgorithms.SkylineAlgorithmsException
    {
        List<List<SpectrumFilterPredicate>> clauses = new ArrayList<>(clauseCount);
        for (int i = 0; i < clauseCount; i++)
        {
            clauses.add(new ArrayList<>());
        }
        PointerByReference error = new PointerByReference();
        for (SkydNative.PredicateStruct predicate : readAll(predicateCount, SkydNative.PredicateStruct::new,
                (start, n, first) -> _lib.skyline_skyd_get_spectrum_filter(_skyd, groupIdIndex, start, n, first, error),
                error, struct -> struct))
        {
            clauses.get(predicate.clause).add(new SpectrumFilterPredicate(text(predicate.property_path),
                    text(predicate.operation), text(predicate.operand)));
        }
        return clauses.stream().map(Collections::unmodifiableList).toList();
    }

    private static ChromatogramTransition toTransition(SkydNative.TransitionStruct transition)
    {
        return new ChromatogramTransition(Math.abs(transition.product), transition.extraction_width,
                transition.ion_mobility_value == 0 ? null : transition.ion_mobility_value,
                transition.ion_mobility_extraction_width == 0 ? null : transition.ion_mobility_extraction_width,
                transition.optimization_step,
                ChromatogramTransition.Source.values()[transition.source],
                (transition.flags & TRANSITION_MISSING_MASS_ERRORS) != 0);
    }

    private ChromatogramGroup toGroup(int index, SkydNative.GroupHeaderStruct header, List<ChromatogramGroupId> groupIds,
                                      List<ChromatogramTransition> transitions)
    {
        int flags = Short.toUnsignedInt(header.flags);
        int numTransitions = Short.toUnsignedInt(header.num_transitions);
        boolean knownTimes = header.start_time >= 0 && header.end_time >= 0;
        return new ChromatogramGroup(index,
                _dataFiles.get(Short.toUnsignedInt(header.file_index)),
                header.text_id_index < 0 ? null : groupIds.get(header.text_id_index),
                Math.abs(header.precursor),
                header.precursor < 0,
                knownTimes ? header.start_time : null,
                knownTimes ? header.end_time : null,
                header.collisional_cross_section > 0 ? header.collisional_cross_section : null,
                ChromatogramGroup.Flag.fromBits(flags),
                transitions.subList(header.start_transition_index, header.start_transition_index + numTransitions),
                new StoredChromatograms(header.location_points, header.compressed_size,
                        header.uncompressed_size < 0 ? null : header.uncompressed_size, header.num_points,
                        numTransitions, (flags & SkydNative.GROUP_RAW_CHROMATOGRAMS) != 0));
    }
}
