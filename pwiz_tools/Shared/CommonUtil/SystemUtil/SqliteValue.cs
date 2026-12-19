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

using System;

namespace pwiz.Common.SystemUtil
{
    /// <summary>
    /// The value to give a Microsoft.Data.Sqlite parameter. That provider throws on a null
    /// value and on NaN, where SQLite itself stores NULL for both, so they become
    /// <see cref="DBNull"/> here and a library keeps the NULLs it has always had.
    /// </summary>
    public static class SqliteValue
    {
        public static object Of(object value)
        {
            switch (value)
            {
                case null:
                    return DBNull.Value;
                case double d when double.IsNaN(d):
                    return DBNull.Value;
                case float f when float.IsNaN(f):
                    return DBNull.Value;
                default:
                    return value;
            }
        }
    }
}
