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
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using pwiz.SkylineAlgorithms.Formats.Skyd;

namespace pwiz.SkylineAlgorithmsNative
{
    /// <summary>
    /// The C entry points for reading .skyd files, documented in skyline_algorithms.h.
    /// </summary>
    public static unsafe class SkydExports
    {
        [UnmanagedCallersOnly(EntryPoint = "skyline_skyd_newest_readable_version")]
        public static int NewestReadableVersion()
        {
            return (int) CacheFormatVersion.CURRENT;
        }

        [UnmanagedCallersOnly(EntryPoint = "skyline_skyd_open")]
        public static int Open(delegate* unmanaged<void*, long, byte*, int, int> read, void* context, long length,
            void** skyd, NativeError** error)
        {
            return NativeCall.Run(error, () =>
            {
                NativeCall.CheckNotNull(skyd, @"skyd");
                *skyd = null;
                if (read == null || length < 0)
                {
                    throw NativeErrorException.InvalidArgument(@"read is NULL, or length is negative");
                }
                var stream = new CallbackStream(read, context, length);
                *skyd = NativeCall.ToHandle(new SkydHandle(SkydFile.Read(stream), stream));
                return NativeStatus.OK;
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "skyline_skyd_close")]
        public static void Close(void* skyd)
        {
            try
            {
                if (skyd != null)
                {
                    NativeCall.FromHandle<SkydHandle>(skyd).Dispose();
                    NativeCall.FreeHandle(skyd);
                }
            }
            catch (Exception)
            {
                // Nothing a caller could do about it, and it must not leave this method
            }
        }

        [UnmanagedCallersOnly(EntryPoint = "skyline_skyd_get_info")]
        public static int GetInfo(void* skyd, NativeSkydInfo* info, NativeError** error)
        {
            return NativeCall.Run(error, () =>
            {
                var file = NativeCall.FromHandle<SkydHandle>(skyd).File;
                NativeCall.CheckNotNull(info, @"info");
                *info = new NativeSkydInfo
                {
                    FormatVersion = (int) file.FormatVersion,
                    VersionRequired = (int) file.Format.VersionRequired,
                    FileCount = file.Files.Count,
                    GroupCount = file.GroupHeaders.Length,
                    TransitionCount = file.Transitions.Length,
                    GroupIdCount = NativeCall.FromHandle<SkydHandle>(skyd).GroupIds.Length,
                    DataLength = file.DataLength,
                };
                return NativeStatus.OK;
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "skyline_skyd_get_files")]
        public static int GetFiles(void* skyd, int start, int count, NativeCachedFile* files, NativeError** error)
        {
            return NativeCall.Run(error, () =>
            {
                var handle = NativeCall.FromHandle<SkydHandle>(skyd);
                NativeCall.CheckRange(start, count, handle.Files.Length);
                if (count > 0)
                {
                    NativeCall.CheckNotNull(files, @"files");
                }
                for (int i = 0; i < count; i++)
                {
                    files[i] = handle.Files[start + i];
                }
                return NativeStatus.OK;
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "skyline_skyd_get_group_headers")]
        public static int GetGroupHeaders(void* skyd, int start, int count, NativeChromGroupHeader* headers,
            NativeError** error)
        {
            return NativeCall.Run(error, () =>
            {
                var file = NativeCall.FromHandle<SkydHandle>(skyd).File;
                NativeCall.CheckRange(start, count, file.GroupHeaders.Length);
                if (count > 0)
                {
                    NativeCall.CheckNotNull(headers, @"headers");
                }
                for (int i = 0; i < count; i++)
                {
                    headers[i] = NativeChromGroupHeader.FromHeader(file.GroupHeaders[start + i]);
                }
                return NativeStatus.OK;
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "skyline_skyd_get_transitions")]
        public static int GetTransitions(void* skyd, int start, int count, NativeChromTransition* transitions,
            NativeError** error)
        {
            return NativeCall.Run(error, () =>
            {
                var file = NativeCall.FromHandle<SkydHandle>(skyd).File;
                NativeCall.CheckRange(start, count, file.Transitions.Length);
                if (count > 0)
                {
                    NativeCall.CheckNotNull(transitions, @"transitions");
                }
                for (int i = 0; i < count; i++)
                {
                    transitions[i] = NativeChromTransition.FromTransition(file.Transitions[start + i]);
                }
                return NativeStatus.OK;
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "skyline_skyd_get_group_ids")]
        public static int GetGroupIds(void* skyd, int start, int count, NativeChromGroupId* groupIds,
            NativeError** error)
        {
            return NativeCall.Run(error, () =>
            {
                var handle = NativeCall.FromHandle<SkydHandle>(skyd);
                NativeCall.CheckRange(start, count, handle.GroupIds.Length);
                if (count > 0)
                {
                    NativeCall.CheckNotNull(groupIds, @"group_ids");
                }
                for (int i = 0; i < count; i++)
                {
                    groupIds[i] = handle.GroupIds[start + i];
                }
                return NativeStatus.OK;
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "skyline_skyd_get_spectrum_filter")]
        public static int GetSpectrumFilter(void* skyd, int groupIdIndex, int start, int count,
            NativeSpectrumFilterPredicate* predicates, NativeError** error)
        {
            return NativeCall.Run(error, () =>
            {
                var handle = NativeCall.FromHandle<SkydHandle>(skyd);
                NativeCall.CheckRange(groupIdIndex, 1, handle.GroupIds.Length);
                var filter = handle.SpectrumFilters[groupIdIndex];
                NativeCall.CheckRange(start, count, filter.Length);
                if (count > 0)
                {
                    NativeCall.CheckNotNull(predicates, @"predicates");
                }
                for (int i = 0; i < count; i++)
                {
                    predicates[i] = filter[start + i];
                }
                return NativeStatus.OK;
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "skyline_skyd_read_chromatograms")]
        public static int ReadChromatograms(void* skyd, int groupIndex, void** chromatograms, NativeError** error)
        {
            return NativeCall.Run(error, () =>
            {
                var handle = NativeCall.FromHandle<SkydHandle>(skyd);
                NativeCall.CheckRange(groupIndex, 1, handle.File.GroupHeaders.Length);
                NativeCall.CheckNotNull(chromatograms, @"chromatograms");
                *chromatograms = null;
                var group = handle.File.ReadChromatograms(handle.Stream, handle.File.GroupHeaders[groupIndex]);
                *chromatograms = NativeCall.ToHandle(new ChromatogramsHandle(group));
                return NativeStatus.OK;
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "skyline_decode_chromatograms")]
        public static int DecodeChromatograms(byte* compressed, int length, int uncompressedSize, int numPoints,
            int numTransitions, int flags, int* sources, void** chromatograms, NativeError** error)
        {
            return NativeCall.Run(error, () =>
            {
                NativeCall.CheckNotNull(chromatograms, @"chromatograms");
                *chromatograms = null;
                if (length < 0 || (length > 0 && compressed == null) || numPoints < 0 || numTransitions < 0)
                {
                    throw NativeErrorException.InvalidArgument(@"compressed is NULL, or a count is negative");
                }
                var chromSources = new ChromSource[numTransitions];
                for (int i = 0; i < numTransitions; i++)
                {
                    chromSources[i] = sources == null ? ChromSource.unknown : (ChromSource) sources[i];
                }
                var bytes = new ReadOnlySpan<byte>(compressed, length).ToArray();
                var groupFlags = (ChromGroupHeader.FlagValues) flags;
                var group = uncompressedSize < 0
                    ? SkydChromatogramGroup.DecodeWithoutSize(bytes, numPoints, numTransitions, groupFlags, chromSources)
                    : SkydChromatogramGroup.Decode(bytes, uncompressedSize, numPoints, numTransitions, groupFlags,
                        chromSources);
                *chromatograms = NativeCall.ToHandle(new ChromatogramsHandle(group));
                return NativeStatus.OK;
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "skyline_chromatograms_uncompressed_size")]
        public static int GetUncompressedSize(int numPoints, int numTransitions, int flags, int* uncompressedSize,
            NativeError** error)
        {
            return NativeCall.Run(error, () =>
            {
                NativeCall.CheckNotNull(uncompressedSize, @"uncompressedSize");
                *uncompressedSize = -1;
                if (numPoints < 0 || numTransitions < 0)
                {
                    throw NativeErrorException.InvalidArgument(@"A count is negative");
                }
                var groupFlags = (ChromGroupHeader.FlagValues) flags;
                if ((groupFlags & ChromGroupHeader.FlagValues.raw_chromatograms) != 0)
                {
                    return NativeStatus.NO_VALUE;
                }
                *uncompressedSize = SkydChromatogramGroup.GetArraysByteCount(numPoints, numTransitions, groupFlags);
                return NativeStatus.OK;
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "skyline_chromatograms_get_info")]
        public static int GetChromatogramsInfo(void* chromatograms, NativeChromatogramsInfo* info, NativeError** error)
        {
            return NativeCall.Run(error, () =>
            {
                var handle = NativeCall.FromHandle<ChromatogramsHandle>(chromatograms);
                NativeCall.CheckNotNull(info, @"info");
                *info = handle.Info;
                return NativeStatus.OK;
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "skyline_chromatograms_get")]
        public static int GetChromatogram(void* chromatograms, int index, NativeChromatogram* chromatogram,
            NativeError** error)
        {
            return NativeCall.Run(error, () =>
            {
                var handle = NativeCall.FromHandle<ChromatogramsHandle>(chromatograms);
                NativeCall.CheckRange(index, 1, handle.Chromatograms.Length);
                NativeCall.CheckNotNull(chromatogram, @"chromatogram");
                *chromatogram = handle.Chromatograms[index];
                return NativeStatus.OK;
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "skyline_chromatograms_interpolate")]
        public static int InterpolateChromatograms(void* chromatograms, void** interpolated, NativeError** error)
        {
            return NativeCall.Run(error, () =>
            {
                var handle = NativeCall.FromHandle<ChromatogramsHandle>(chromatograms);
                NativeCall.CheckNotNull(interpolated, @"interpolated");
                *interpolated = null;
                *interpolated = NativeCall.ToHandle(new ChromatogramsHandle(handle.Group.Interpolate()));
                return NativeStatus.OK;
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "skyline_chromatograms_free")]
        public static void FreeChromatograms(void* chromatograms)
        {
            try
            {
                if (chromatograms != null)
                {
                    NativeCall.FromHandle<ChromatogramsHandle>(chromatograms).Dispose();
                    NativeCall.FreeHandle(chromatograms);
                }
            }
            catch (Exception)
            {
                // Nothing a caller could do about it, and it must not leave this method
            }
        }

        /// <summary>
        /// A seekable stream over the caller's read callback, which reads count bytes at a position
        /// and returns how many it read, or -1 on failure.
        /// </summary>
        private sealed class CallbackStream : Stream
        {
            private readonly delegate* unmanaged<void*, long, byte*, int, int> _read;
            private readonly void* _context;

            public CallbackStream(delegate* unmanaged<void*, long, byte*, int, int> read, void* context, long length)
            {
                _read = read;
                _context = context;
                Length = length;
            }

            public override bool CanRead => true;
            public override bool CanSeek => true;
            public override bool CanWrite => false;
            public override long Length { get; }
            public override long Position { get; set; }

            public override int Read(byte[] buffer, int offset, int count)
            {
                return Read(buffer.AsSpan(offset, count));
            }

            public override int Read(Span<byte> buffer)
            {
                int count = (int) Math.Min(buffer.Length, Math.Max(0, Length - Position));
                if (count == 0)
                {
                    return 0;
                }
                int read;
                fixed (byte* p = buffer)
                {
                    read = _read(_context, Position, p, count);
                }
                if (read < 0)
                {
                    throw new IOException(string.Format(@"The read callback failed reading {0} bytes at {1}", count,
                        Position));
                }
                Position += read;
                return read;
            }

            public override long Seek(long offset, SeekOrigin origin)
            {
                switch (origin)
                {
                    case SeekOrigin.Begin:
                        Position = offset;
                        break;
                    case SeekOrigin.Current:
                        Position += offset;
                        break;
                    default:
                        Position = Length + offset;
                        break;
                }
                return Position;
            }

            public override void Flush()
            {
            }

            public override void SetLength(long value)
            {
                throw new NotSupportedException();
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                throw new NotSupportedException();
            }
        }

        /// <summary>
        /// UTF-8 strings and byte arrays in native memory, all freed together.
        /// </summary>
        private class NativeMemoryPool : IDisposable
        {
            private readonly List<IntPtr> _blocks = new List<IntPtr>();

            public byte* Text(string text)
            {
                return text == null ? null : (byte*) Add(System.Text.Encoding.UTF8.GetBytes(text + '\0'));
            }

            public T* Copy<T>(T[] values) where T : unmanaged
            {
                return values == null ? null : (T*) Add(MemoryMarshal.AsBytes(values.AsSpan()).ToArray());
            }

            private void* Add(byte[] bytes)
            {
                var block = NativeMemory.Alloc((nuint) Math.Max(1, bytes.Length));
                bytes.AsSpan().CopyTo(new Span<byte>(block, bytes.Length));
                _blocks.Add((IntPtr) block);
                return block;
            }

            public void Dispose()
            {
                foreach (var block in _blocks)
                {
                    NativeMemory.Free((void*) block);
                }
                _blocks.Clear();
            }
        }

        /// <summary>
        /// An open .skyd file: what was read, the stream for reading more, and the native copies
        /// of what the caller is given pointers to, valid until skyline_skyd_close.
        /// </summary>
        private sealed class SkydHandle : IDisposable
        {
            private readonly NativeMemoryPool _memory = new NativeMemoryPool();

            public SkydHandle(SkydFile file, Stream stream)
            {
                File = file;
                Stream = stream;
                Files = file.Files.Select(cachedFile => new NativeCachedFile
                {
                    FilePath = _memory.Text(cachedFile.FilePath),
                    ModifiedTime = ToUnixMilliseconds(cachedFile.ModifiedTime),
                    RunStartTime = ToUnixMilliseconds(cachedFile.RunStartTime),
                    ImportTime = ToUnixMilliseconds(cachedFile.ImportTime),
                    Flags = (int) cachedFile.Flags,
                    MaxRetentionTime = cachedFile.MaxRetentionTime,
                    MaxIntensity = cachedFile.MaxIntensity,
                    TicArea = cachedFile.TicArea,
                    SampleId = _memory.Text(cachedFile.SampleId),
                    SerialNumber = _memory.Text(cachedFile.SerialNumber),
                    InstrumentInfo = _memory.Text(cachedFile.InstrumentInfo),
                }).ToArray();
                var groupIds = file.GetGroupIds();
                GroupIds = groupIds.Select(ToNative).ToArray();
                SpectrumFilters = groupIds.Select(groupId => groupId.SpectrumFilter
                    .SelectMany((clause, clauseIndex) => clause.Select(predicate => new NativeSpectrumFilterPredicate
                    {
                        Clause = clauseIndex,
                        PropertyPath = _memory.Text(predicate.PropertyPath),
                        Operation = _memory.Text(predicate.Operation),
                        Operand = _memory.Text(predicate.Operand ?? string.Empty),
                    })).ToArray()).ToArray();
            }

            public SkydFile File { get; }
            public Stream Stream { get; }
            public NativeCachedFile[] Files { get; }
            public NativeChromGroupId[] GroupIds { get; }
            /// <summary>The predicates of each group id's spectrum filter</summary>
            public NativeSpectrumFilterPredicate[][] SpectrumFilters { get; }

            private NativeChromGroupId ToNative(SkydGroupId groupId)
            {
                var target = groupId.Target;
                return new NativeChromGroupId
                {
                    HasTarget = target != null ? 1 : 0,
                    ModifiedPeptideSequence = _memory.Text(target?.ModifiedPeptideSequence),
                    Name = _memory.Text(target?.Name),
                    Formula = _memory.Text(target?.Formula),
                    MonoMass = target?.MonoMass ?? double.NaN,
                    AverageMass = target?.AverageMass ?? double.NaN,
                    InChiKey = _memory.Text(target?.InChiKey),
                    Cas = _memory.Text(target?.Cas),
                    Hmdb = _memory.Text(target?.Hmdb),
                    InChi = _memory.Text(target?.InChi),
                    Smiles = _memory.Text(target?.Smiles),
                    Kegg = _memory.Text(target?.Kegg),
                    QcTraceName = _memory.Text(groupId.QcTraceName),
                    QcTraceTypeWithUnits = _memory.Text(groupId.QcTraceTypeWithUnits),
                    SpectrumFilterClauseCount = groupId.SpectrumFilter.Count,
                    SpectrumFilterPredicateCount = groupId.SpectrumFilter.Sum(clause => clause.Count),
                };
            }

            /// <summary>
            /// A time stored as .NET DateTime.ToBinary, as milliseconds since 1970 UTC; 0 stays 0 (unknown).
            /// </summary>
            private static long ToUnixMilliseconds(long dateTimeBinary)
            {
                if (dateTimeBinary == 0)
                {
                    return 0;
                }
                var time = DateTime.FromBinary(dateTimeBinary);
                if (time.Kind != DateTimeKind.Utc)
                {
                    time = time.ToUniversalTime();
                }
                return (long) (time - DateTime.UnixEpoch).TotalMilliseconds;
            }

            public void Dispose()
            {
                _memory.Dispose();
            }
        }

        /// <summary>
        /// Decoded chromatograms in native memory, valid until skyline_chromatograms_free.
        /// </summary>
        private sealed class ChromatogramsHandle : IDisposable
        {
            private readonly NativeMemoryPool _memory = new NativeMemoryPool();

            public ChromatogramsHandle(SkydChromatogramGroup group)
            {
                Group = group;
                // Chromatograms without raw times share one array of times: copy it once
                var times = new Dictionary<float[], IntPtr>(ReferenceEqualityComparer.Instance);
                float* CopyTimes(float[] values)
                {
                    if (!times.TryGetValue(values, out var pointer))
                    {
                        pointer = (IntPtr) _memory.Copy(values);
                        times.Add(values, pointer);
                    }
                    return (float*) pointer;
                }
                Chromatograms = group.Chromatograms.Select(chromatogram => new NativeChromatogram
                {
                    NumPoints = chromatogram.Times.Length,
                    Times = CopyTimes(chromatogram.Times),
                    Intensities = _memory.Copy(chromatogram.Intensities),
                    MassErrors = _memory.Copy(chromatogram.MassErrors),
                    ScanIds = _memory.Copy(chromatogram.ScanIds),
                }).ToArray();
                Info = new NativeChromatogramsInfo
                {
                    Count = Chromatograms.Length,
                    HasRawTimes = group.HasRawTimes ? 1 : 0,
                    InterpolatedNumPoints = group.InterpolatedNumPoints,
                    InferZeroes = group.InferZeroes ? 1 : 0,
                    InterpolatedStartTime = group.InterpolatedStartTime,
                    InterpolatedEndTime = group.InterpolatedEndTime,
                    InterpolatedDelta = group.InterpolatedDelta,
                    TimeIntervalCount = group.TimeIntervalStartTimes?.Length ?? -1,
                    TimeIntervalStartTimes = _memory.Copy(group.TimeIntervalStartTimes),
                    TimeIntervalEndTimes = _memory.Copy(group.TimeIntervalEndTimes),
                };
            }

            public SkydChromatogramGroup Group { get; }
            public NativeChromatogram[] Chromatograms { get; }
            public NativeChromatogramsInfo Info { get; }

            public void Dispose()
            {
                _memory.Dispose();
            }
        }
    }

    /// <summary>skyline_skyd_info</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct NativeSkydInfo
    {
        public int FormatVersion;
        public int VersionRequired;
        public int FileCount;
        public int GroupCount;
        public int TransitionCount;
        public int GroupIdCount;
        public long DataLength;
    }

    /// <summary>skyline_chrom_group_id: strings belong to the skyline_skyd</summary>
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct NativeChromGroupId
    {
        public int HasTarget;
        public byte* ModifiedPeptideSequence;
        public byte* Name;
        public byte* Formula;
        public double MonoMass;
        public double AverageMass;
        public byte* InChiKey;
        public byte* Cas;
        public byte* Hmdb;
        public byte* InChi;
        public byte* Smiles;
        public byte* Kegg;
        public byte* QcTraceName;
        public byte* QcTraceTypeWithUnits;
        public int SpectrumFilterClauseCount;
        public int SpectrumFilterPredicateCount;
    }

    /// <summary>skyline_spectrum_filter_predicate: strings belong to the skyline_skyd</summary>
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct NativeSpectrumFilterPredicate
    {
        public int Clause;
        public byte* PropertyPath;
        public byte* Operation;
        public byte* Operand;
    }

    /// <summary>skyline_cached_file: strings belong to the skyline_skyd</summary>
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct NativeCachedFile
    {
        public byte* FilePath;
        public long ModifiedTime;
        public long RunStartTime;
        public long ImportTime;
        public int Flags;
        public float MaxRetentionTime;
        public float MaxIntensity;
        public float TicArea;
        public byte* SampleId;
        public byte* SerialNumber;
        public byte* InstrumentInfo;
    }

    /// <summary>
    /// skyline_chrom_group_header: <see cref="ChromGroupHeader"/>, field for field, except that the
    /// uncompressed size is computed where the file did not store it and a time range that is
    /// not one is unknown.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct NativeChromGroupHeader
    {
        public double Precursor;
        public long LocationPoints;
        public int UncompressedSize;
        public int StartTransitionIndex;
        public int TextIdIndex;
        public int StartPeakIndex;
        public int StartScoreIndex;
        public int NumPoints;
        public int CompressedSize;
        public float StartTime;
        public float EndTime;
        public float CollisionalCrossSection;
        public ushort NumTransitions;
        public ushort Flags;
        public ushort FileIndex;
        public sbyte IonMobilityUnits;
        public byte NumPeaks;
        public byte MaxPeakIndex;
        public float MaxPeakScore;

        public static NativeChromGroupHeader FromHeader(ChromGroupHeader header)
        {
            int uncompressedSize = header.UncompressedSize;
            if (uncompressedSize < 0 && (header.Flags & ChromGroupHeader.FlagValues.raw_chromatograms) == 0)
            {
                // Before version 11, which did not store it
                uncompressedSize = SkydChromatogramGroup.GetArraysByteCount(header.NumPoints, header.NumTransitions,
                    header.Flags);
            }
            // As Skyline treats them: versions 5 to 10 store 0 for both
            bool knownTimes = header.StartTime >= 0 && header.StartTime < header.EndTime;
            return new NativeChromGroupHeader
            {
                Precursor = header.Precursor,
                LocationPoints = header.LocationPoints,
                UncompressedSize = uncompressedSize,
                StartTransitionIndex = header.StartTransitionIndex,
                TextIdIndex = header.TextIdIndex,
                StartPeakIndex = header.StartPeakIndex,
                StartScoreIndex = header.StartScoreIndex,
                NumPoints = header.NumPoints,
                CompressedSize = header.CompressedSize,
                StartTime = knownTimes ? header.StartTime : -1,
                EndTime = knownTimes ? header.EndTime : -1,
                CollisionalCrossSection = header.CollisionalCrossSection,
                NumTransitions = header.NumTransitions,
                Flags = (ushort) header.Flags,
                FileIndex = header.FileIndex,
                IonMobilityUnits = header.IonMobilityUnits,
                NumPeaks = header.NumPeaks,
                MaxPeakIndex = header.MaxPeakIndex,
                MaxPeakScore = header.MaxPeakScore,
            };
        }
    }

    /// <summary>skyline_chrom_transition</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct NativeChromTransition
    {
        public double Product;
        public float ExtractionWidth;
        public float IonMobilityValue;
        public float IonMobilityExtractionWidth;
        public ushort Flags;
        public short OptimizationStep;
        public int Source;

        public static NativeChromTransition FromTransition(ChromTransition transition)
        {
            return new NativeChromTransition
            {
                Product = transition.Product,
                ExtractionWidth = transition.ExtractionWidth,
                IonMobilityValue = transition.IonMobilityValue,
                IonMobilityExtractionWidth = transition.IonMobilityExtractionWidth,
                Flags = (ushort) transition.Flags,
                OptimizationStep = transition.OptimizationStep,
                Source = (int) transition.Source,
            };
        }
    }

    /// <summary>skyline_chromatograms_info</summary>
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct NativeChromatogramsInfo
    {
        public int Count;
        public int HasRawTimes;
        public int InterpolatedNumPoints;
        public int InferZeroes;
        public double InterpolatedStartTime;
        public double InterpolatedEndTime;
        public double InterpolatedDelta;
        public int TimeIntervalCount;
        public float* TimeIntervalStartTimes;
        public float* TimeIntervalEndTimes;
    }

    /// <summary>skyline_chromatogram</summary>
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct NativeChromatogram
    {
        public int NumPoints;
        public float* Times;
        public float* Intensities;
        public float* MassErrors;
        public int* ScanIds;
    }
}
