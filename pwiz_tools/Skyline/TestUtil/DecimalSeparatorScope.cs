/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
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
using System.Globalization;
using System.Threading;
using pwiz.Common.SystemUtil;

namespace pwiz.SkylineTestUtil
{
    /// <summary>
    /// Makes the current culture, both the thread's and <see cref="LocalizationHelper"/>'s,
    /// a copy of itself with a different decimal separator until disposed.
    /// </summary>
    public sealed class DecimalSeparatorScope : IDisposable
    {
        /// <summary>
        /// The Arabic decimal separator, which ar-SA, fa-IR and many other cultures use.
        /// It is neither a period nor a comma.
        /// </summary>
        public const string ARABIC_DECIMAL_SEPARATOR = "\u066B";

        private readonly CultureInfo _threadCulture;
        private readonly CultureInfo _helperCulture;

        public DecimalSeparatorScope(string decimalSeparator)
        {
            _threadCulture = Thread.CurrentThread.CurrentCulture;
            _helperCulture = LocalizationHelper.CurrentCulture;
            var culture = (CultureInfo) (_helperCulture ?? _threadCulture).Clone();
            culture.NumberFormat.NumberDecimalSeparator = decimalSeparator;
            Thread.CurrentThread.CurrentCulture = LocalizationHelper.CurrentCulture = culture;
        }

        public void Dispose()
        {
            Thread.CurrentThread.CurrentCulture = _threadCulture;
            LocalizationHelper.CurrentCulture = _helperCulture;
        }
    }
}
