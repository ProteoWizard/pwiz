/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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
using System.Threading;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Model.AuditLog
{
    /// <summary>
    /// Sends saves to Panorama in the background, one at a time and in the order they were made.
    /// </summary>
    public class AuditLogSaveQueue
    {
        private readonly Queue<Action> _saves = new Queue<Action>();
        private bool _isRunning;

        public bool IsEmpty
        {
            get { lock (_saves) { return !_isRunning; } }
        }

        /// <param name="save">Sends one save, and handles its own exceptions</param>
        public void Enqueue(Action save)
        {
            lock (_saves)
            {
                _saves.Enqueue(save);
                if (_isRunning)
                    return;
                _isRunning = true;
            }
            ActionUtil.RunAsync(SendAll, @"Record audit log on Panorama");
        }

        /// <summary>
        /// Returns when every save has been sent, or the token is cancelled.
        /// </summary>
        public void Wait(CancellationToken cancellationToken)
        {
            using var registration = cancellationToken.Register(() =>
            {
                lock (_saves)
                {
                    Monitor.PulseAll(_saves);
                }
            });
            lock (_saves)
            {
                while (_isRunning && !cancellationToken.IsCancellationRequested)
                    Monitor.Wait(_saves);
            }
        }

        private void SendAll()
        {
            while (true)
            {
                Action save;
                lock (_saves)
                {
                    if (_saves.Count == 0)
                    {
                        _isRunning = false;
                        Monitor.PulseAll(_saves);
                        return;
                    }
                    save = _saves.Dequeue();
                }
                save();
            }
        }
    }
}
