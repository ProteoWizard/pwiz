/*
 * Original author: Don Marsh <donmarsh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5) <noreply .at. anthropic.com>
 *
 * Copyright 2015 University of Washington - Seattle, WA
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
using System.Linq;
using pwiz.Common.SystemUtil;
using pwiz.CommonMsData;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Util;

namespace pwiz.Skyline.Model
{
    public class MultiFileLoader : IDisposable
    {
        public const int MAX_PARALLEL_LOAD_FILES = 12;
        public const int MAX_PARALLEL_LOAD_FILES_USER_GC = 3; // On some systems we find that parallel performance suffers when not using ServerGC, as during SkylineTester runs

        private readonly QueueWorker<LoadInfo> _worker;
        private readonly Dictionary<MsDataFileUri, int> _loadingPaths;
        private readonly bool _synchronousMode;
        private int? _threadCountPreferred;
        private ImportResultsSimultaneousFileOptions _simultaneousFileOptions;

        private readonly object _statusLock;
        private MultiProgressStatus _status;
        // Notices already written during the current import, guarded by _statusLock
        private readonly HashSet<string> _importNotices;

        public MultiFileLoader(bool synchronousMode)
        {
            _worker = new QueueWorker<LoadInfo>(null, LoadFile);
            _loadingPaths = new Dictionary<MsDataFileUri, int>();
            _synchronousMode = synchronousMode;
            _statusLock = new object();
            _importNotices = new HashSet<string>();
            ResetStatus();
        }

        public void Dispose()
        {
            _worker?.Dispose();
        }

        public MultiProgressStatus Status { get { return _status; } }

        public MultiProgressStatus ChangeStatus(ChromatogramLoadingStatus loadingStatus)
        {
            return ChangeStatus(s => s.ChangeStatus(loadingStatus));
        }

        public MultiProgressStatus CompleteStatus()
        {
            return ChangeStatus(s => (MultiProgressStatus) s.Complete());
        }

        public MultiProgressStatus CancelStatus()
        {
            return ChangeStatus(s => (MultiProgressStatus)s.Cancel());
        }

        public void ResetStatus()
        {
            lock (_statusLock)
            {
                // The status resets when no files remain loading, which ends the import
                _importNotices.Clear();
                ChangeStatus(s => new MultiProgressStatus(_synchronousMode));
            }
        }

        /// <summary>
        /// Returns true the first time a notice is offered during an import, and false after
        /// that until the import ends, so that a notice every file reaches is written once.
        /// </summary>
        public bool IsFirstImportNotice(string notice)
        {
            lock (_statusLock)
            {
                return _importNotices.Add(notice);
            }
        }

        private MultiProgressStatus ChangeStatus(Func<MultiProgressStatus, MultiProgressStatus> change)
        {
            lock (_statusLock)
            {
                return _status = change(_status);
            }
        }

        // User is presented these options for file load parallelism
        public enum ImportResultsSimultaneousFileOptions
        {
            one_at_a_time, several, many
        }

        public void InitializeThreadCount(int? loadingThreads)
        {
            lock (this)
            {
                _threadCountPreferred = loadingThreads;
                _simultaneousFileOptions = (ImportResultsSimultaneousFileOptions)Settings.Default.ImportResultsSimultaneousFiles;
            }
        }

        public static int GetOptimalThreadCount(int? loadingThreads, int? fileCount,
            ImportResultsSimultaneousFileOptions simultaneousFileOptions)
        {
            if (ParallelEx.SINGLE_THREADED)
                return 1; // Makes debugging easier.

            return GetOptimalThreadCount(loadingThreads, fileCount, Environment.ProcessorCount,
                simultaneousFileOptions);
        }

        public static int GetMaxLoadThreadCount()
        {
            // On some systems we find that parallel performance suffers when not using ServerGC, as during SkylineTester runs, so we lower the max thread count
            return System.Runtime.GCSettings.IsServerGC ? MAX_PARALLEL_LOAD_FILES : MAX_PARALLEL_LOAD_FILES_USER_GC;
        }

        public static int GetOptimalThreadCount(int? loadingThreads, int? fileCount, int processorCount, ImportResultsSimultaneousFileOptions simultaneousFileOptions)
        {
            if (!loadingThreads.HasValue)
            {
                switch (simultaneousFileOptions)
                {
                    case ImportResultsSimultaneousFileOptions.one_at_a_time:
                        loadingThreads = 1;
                        break;

                    case ImportResultsSimultaneousFileOptions.several: // Several is 1/4 logical processors (i.e. 2 for an i7)
                        loadingThreads = Math.Max(2, processorCount / 4); // Min of 2, because you really expect more than 1
                        break;

                    case ImportResultsSimultaneousFileOptions.many: // Many is 1/2 logical processors (i.e. 4 for an i7)
                        loadingThreads = Math.Max(2, processorCount / 2); // Min of 2, because you really expect more than 1
                        break;
                }

                // On some systems we find that parallel performance suffers when not using ServerGC, as during SkylineTester runs
                var maxLoadThreads = GetMaxLoadThreadCount();
                loadingThreads = Math.Min(maxLoadThreads, loadingThreads.Value);
                loadingThreads = GetBalancedThreadCount(loadingThreads.Value, fileCount);
            }

            return loadingThreads.Value;
        }

        private static int GetBalancedThreadCount(int loadingThreads, int? fileCount)
        {
            // If we know the file count, and the number of threads is greater than 2
            // attempt to optimize load balancing
            if (loadingThreads < 3 || !fileCount.HasValue)
                return loadingThreads;

            int files = fileCount.Value;
            int fullCycles = files / loadingThreads;
            int remainder = files % loadingThreads;
            int totalCycles = fullCycles + (remainder == 0 ? 0 : 1);
            // While there is a remainder (i.e. files do not divide evenly into the available threads)
            // and reducing the thread count by 1 would not increase the total cycle count
            while (remainder > 0)
            {
                int reducedThreads = loadingThreads - 1;
                var revisedFullCycles = files / reducedThreads;
                var revisedRemainder = files % reducedThreads;
                var revisedTotalCycles = revisedFullCycles + (revisedRemainder == 0 ? 0 : 1);
                if (totalCycles != revisedTotalCycles)
                    break;
                loadingThreads = reducedThreads;
                remainder = fileCount.Value % loadingThreads;
            }
            return loadingThreads;
        }

        /// <summary>
        /// Add the given files to the queue of files to load.
        /// </summary>
        public void Load(
            IList<DataFileReplicates> loadList,
            SrmDocument document,
            string documentFilePath,
            ChromatogramCache cacheRecalc,
            MultiFileLoadMonitor loadMonitor,
            Action<IList<FileLoadCompletionAccumulator.Completion>> complete)
        {
            lock (this)
            {
                // Find non-duplicate paths to load.
                var uniqueLoadList = new List<DataFileReplicates>();
                foreach (var loadItem in loadList)
                {
                    // Ignore a file that is already being loaded (or is queued for loading).
                    if (_loadingPaths.ContainsKey(loadItem.DataFile))
                        continue;
                    int idIndex = document.Id.GlobalIndex;
                    _loadingPaths.Add(loadItem.DataFile, idIndex);
                    uniqueLoadList.Add(loadItem);
                }

                if (uniqueLoadList.Count == 0)
                    return;

                int threadCount = GetOptimalThreadCount(_threadCountPreferred, uniqueLoadList.Count, _simultaneousFileOptions);
                _worker.RunAsync(threadCount, @"Load file");

                var accumulator = new FileLoadCompletionAccumulator(complete, threadCount, uniqueLoadList.Count);

                // Add new paths to queue.
                foreach (var loadItem in uniqueLoadList)
                {
                    var loadingStatus = new ChromatogramLoadingStatus(loadItem.DataFile, loadItem.ReplicateList);

                    ChangeStatus(s => s.Add(loadingStatus));

                    // Queue work item to load the file.
                    _worker.Add(new LoadInfo
                    {
                        Path = loadItem.DataFile,
                        PartPath = loadItem.PartPath,
                        Document = document,
                        DocumentFilePath = documentFilePath,
                        CacheRecalc = cacheRecalc,
                        Status = loadingStatus,
                        LoadMonitor = new SingleFileLoadMonitor(loadMonitor, loadItem.DataFile),
                        Complete = accumulator.Complete
                    });
                }
            }
        }

        public void DoneAddingFiles()
        {
            _worker.DoneAdding(true);
        }

        public void ClearFile(MsDataFileUri filePath)
        {
            lock (this)
            {
                _loadingPaths.Remove(filePath);
                if (_loadingPaths.Count == 0)
                    ResetStatus();
            }
        }

        public bool CompleteDocument(SrmDocument document, ILoadMonitor loadMonitor)
        {
            // Refuse completion, if anything is still not final
            var status = Status;
            var notFinal = status.ProgressList.Where(s => !s.IsFinal).ToArray();
            if (notFinal.Any())
            {
                // Write output in attempt to associate new hangs in nightly tests with the return false below
//                Console.WriteLine(TextUtil.LineSeparate(@"*** Attempt to complete document with non-final status ***",
//                    TextUtil.LineSeparate(notFinal.Select(s => string.Format(@"{0} {1}% - {2}", s.State, s.PercentComplete, s.FilePath)))));
                return false;
            }

            if (status.ProgressList.Any())
                loadMonitor.UpdateProgress(CompleteStatus());
            ClearDocument(document);
            return true;
        }

        public void ClearDocument(SrmDocument document)
        {
            lock (this)
            {
                foreach (var filePath in _loadingPaths.Where(p => p.Value == document.Id.GlobalIndex).Select(p => p.Key).ToArray())
                {
                    _loadingPaths.Remove(filePath);
                }
                if (_loadingPaths.Count == 0)
                    ResetStatus();
            }
        }

        public bool AnyLoading()
        {
            lock (this)
            {
                return _loadingPaths.Any();
            }
        }

        public bool IsLoading(SrmDocument document)
        {
            lock (this)
            {
                return _loadingPaths.ContainsValue(document.Id.GlobalIndex);
            }
        }

        private class LoadInfo
        {
            public MsDataFileUri Path;
            public string PartPath;
            public SrmDocument Document;
            public string DocumentFilePath;
            public ChromatogramCache CacheRecalc;
            public IProgressStatus Status;
            public ILoadMonitor LoadMonitor;
            public Action<ChromatogramCache, IProgressStatus> Complete;
        }

        private void LoadFile(LoadInfo loadInfo, int threadIndex)
        {
            ChromatogramCache.Build(
                loadInfo.Document,
                loadInfo.DocumentFilePath,
                loadInfo.CacheRecalc,
                loadInfo.PartPath,
                loadInfo.Path,
                loadInfo.Status,
                loadInfo.LoadMonitor,
                loadInfo.Complete);

            var loadingStatus = loadInfo.Status as ChromatogramLoadingStatus;
            if (loadingStatus != null)
                loadingStatus.Transitions.Flush();
        }
    }

    public class FileLoadCompletionAccumulator
    {
        public class Completion
        {
            public Completion(ChromatogramCache cache, IProgressStatus status)
            {
                Cache = cache;
                Status = status;
            }

            public ChromatogramCache Cache { get; private set; }
            public IProgressStatus Status { get; private set; }
        }

        private readonly QueueWorker<Completion> _completionWorker;
        private readonly Action<IList<Completion>> _complete;
        private readonly int _threadCount;
        private readonly int _loadingCount;
        private int _consumedCount;
        private List<Completion> _accumulatedCompletions;

        public FileLoadCompletionAccumulator(Action<IList<Completion>> complete, int threadCount, int loadingCount)
        {
            _complete = complete;
            _threadCount = threadCount;
            _loadingCount = loadingCount;
            // If there are multiple threads or even multiple files make committing
            // completed caches asynchronous to the loading process. With multiple
            // threads this will also commit only every time all threads complete a
            // file.
            if (_threadCount > 1 && _loadingCount > 1)
            {
                _completionWorker = new QueueWorker<Completion>(null, ConsumeCompletion);
                _completionWorker.RunAsync(1, @"Commit loaded files");
                _accumulatedCompletions = new List<Completion>();
            }
        }

        private void ConsumeCompletion(Completion completion, int threadIndex)
        {
            _consumedCount++;
            _accumulatedCompletions.Add(completion);
            if (_consumedCount == _loadingCount || _accumulatedCompletions.Count == _threadCount)
            {
                _complete(_accumulatedCompletions);
                _accumulatedCompletions.Clear();
            }
            // Report errors and cancellations as soon as possible
            else if (!completion.Status.IsComplete)
            {
                _complete(new SingletonList<Completion>(completion));
                // Add an empty completion, which will be ignored during batch
                _accumulatedCompletions[_accumulatedCompletions.Count - 1] = new Completion(null, new ProgressStatus());
            }

            // Stop only once every file's completion has been consumed. Loading threads may queue
            // their completions in any order, so the end marker must not be queued by them.
            if (_consumedCount == _loadingCount)
                _completionWorker.DoneAdding();
        }

        public void Complete(ChromatogramCache cache, IProgressStatus status)
        {
            var completion = new Completion(cache, status);
            if (_completionWorker == null)
                _complete(new SingletonList<Completion>(completion));
            else
                _completionWorker.Add(completion);
        }
    }

    public class MultiFileLoadMonitor : BackgroundLoader.LoadMonitor
    {
        private readonly ChromatogramManager _chromatogramManager;
        public MultiFileLoadMonitor(ChromatogramManager manager, IDocumentContainer container, object tag)
            : base(manager, container, tag)
        {
            _chromatogramManager = manager;
        }

        public override UpdateProgressResponse UpdateProgress(IProgressStatus status)
        {
            var loadingStatus = status as ChromatogramLoadingStatus;
            if (loadingStatus != null)
            {
                // If the ChromatogramManager has alread had its status reset, avoid calling
                // UpdateProgress with the empty status
                var multiStatus = _chromatogramManager.ChangeStatus(loadingStatus);
                if (multiStatus.IsEmpty)
                    return UpdateProgressResponse.normal;
                status = multiStatus;
            }
            var progressResult = _chromatogramManager.UpdateProgress(status);
            return progressResult;
        }

        public bool IsCanceledFile(MsDataFileUri filePath)
        {
            return IsCanceledItem(filePath);
        }

        public bool IsFirstImportNotice(string notice)
        {
            return _chromatogramManager.IsFirstImportNotice(notice);
        }

        public int DocumentChangeCount
        {
            get { return _chromatogramManager.DocumentChangeCount; }
        }
    }

    public class SingleFileLoadMonitor : BackgroundLoader.LoadMonitor
    {
        private readonly MultiFileLoadMonitor _loadMonitor;
        private readonly MsDataFileUri _dataFile;
        private DateTime _lastCancelCheck;
        private int _lastChangeCount;
        private bool _isCanceled;

        public SingleFileLoadMonitor(MultiFileLoadMonitor loadMonitor, MsDataFileUri dataFile)
        {
            _loadMonitor = loadMonitor;
            _dataFile = dataFile;
            _lastCancelCheck = DateTime.UtcNow; // Said to be 117x faster than Now and this is for a delta
            _lastChangeCount = loadMonitor.DocumentChangeCount;
            HasUI = loadMonitor.HasUI;
        }

        public override IStreamManager StreamManager
        {
            get { return _loadMonitor.StreamManager; }
        }

        public override bool IsCanceled
        {
            get
            {
                // Once set always true
                if (_isCanceled)
                    return true;
                // Checking for whether a file is canceled showed up in the profiler for
                // large DIA runs with lots of chromatograms being extracted. So, here
                // we prevent this check from happening more than once every 10 ms
                // which is actually long enough to get this under 1% of really huge
                // extractions.
                //
                // Unless the document has changed since the last check. A file's import is
                // cancelled by changing the document, so a check made after a change must
                // be a real one: the throttle alone let a small import that finished within
                // 10 ms of its cancel commit a complete .skyd, and the loader then reported
                // "cancelled" with that file left on disk (ThermoCancelImportTest). Reading
                // the count is one volatile load, so the hot path stays as cheap as before.
                var changeCount = _loadMonitor.DocumentChangeCount;
                var currentTime = DateTime.UtcNow;
                if (changeCount == _lastChangeCount && (currentTime - _lastCancelCheck).TotalMilliseconds < 10)
                    return false;
                _lastChangeCount = changeCount;
                _lastCancelCheck = currentTime;
                return _isCanceled = _loadMonitor.IsCanceledFile(_dataFile);
            }
        }

        public override UpdateProgressResponse UpdateProgress(IProgressStatus status)
        {
            return _loadMonitor.UpdateProgress(status);
        }

        /// <summary>
        /// True if no other file in the same import has already written this notice.
        /// </summary>
        public bool IsFirstImportNotice(string notice)
        {
            return _loadMonitor.IsFirstImportNotice(notice);
        }
    }
}
