/*
 * Original author: Brendan MacLean <brendanx .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2025 University of Washington - Seattle, WA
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
using pwiz.Skyline.Model.AuditLog;

namespace pwiz.SkylineTestUtil
{
    public class TestTimeProvider : AuditLogEntry.ITimeProvider, IDisposable
    {
        private readonly AuditLogEntry.ITimeProvider _previousProvider;
        private readonly DateTime _startTime;
        private TimeSpan _elapsedTime = TimeSpan.Zero;
        private Random _random = new Random(1); // A consistent random series

        public TestTimeProvider(DateTime? startTime = null)
        {
            _previousProvider = AuditLogEntry.TimeProvider;
            // Start with a consistent local time of 2025-1-1 at 9:35 AM
            var localTime = startTime ?? new DateTime(2025, 1, 1, 9, 35, 0, DateTimeKind.Local);
            // The audit logging system expects a UTC time.
            _startTime = localTime.ToUniversalTime();
            AuditLogEntry.TimeProvider = this;
        }

        public DateTime Now
        {
            get
            {
                _elapsedTime += TimeSpan.FromSeconds(_random.Next(2, 10));  // Random time from 2 to 10 seconds
                return _startTime.Add(_elapsedTime);
            }
        }

        public void Dispose()
        {
            AuditLogEntry.TimeProvider = _previousProvider;
        }
    }
}
