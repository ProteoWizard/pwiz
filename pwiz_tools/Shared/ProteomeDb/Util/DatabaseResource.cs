/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2013 University of Washington - Seattle, WA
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
using System.Collections.Generic;
using System.Threading;

namespace pwiz.ProteomeDatabase.Util
{
    /// <summary>
    /// The lock that every ProteomeDb open on the same file shares, so that a write waits for the
    /// reads of the others. Reference counted: the last ProteomeDb on a file to be disposed
    /// forgets its lock.
    /// </summary>
    internal class DatabaseResource
    {
        private static readonly Dictionary<string, DatabaseResource> DB_RESOURCES = new Dictionary<string, DatabaseResource>();

        public static DatabaseResource GetDbResource(string path)
        {
            lock (DB_RESOURCES)
            {
                if (!DB_RESOURCES.TryGetValue(path, out var databaseResource))
                {
                    databaseResource = new DatabaseResource(path);
                    DB_RESOURCES.Add(path, databaseResource);
                }
                databaseResource._refCount++;
                return databaseResource;
            }
        }

        private int _refCount;

        private DatabaseResource(string path)
        {
            Path = path;
            DatabaseLock = new ReaderWriterLock();
        }

        public string Path { get; }
        public ReaderWriterLock DatabaseLock { get; }

        public void Release()
        {
            lock (DB_RESOURCES)
            {
                if (--_refCount == 0)
                    DB_RESOURCES.Remove(Path);
            }
        }
    }
}
