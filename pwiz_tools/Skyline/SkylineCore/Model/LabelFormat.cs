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

using System.Globalization;
using System.Linq;
using System.Resources;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.AuditLog;

namespace pwiz.Skyline.Model
{
    /// <summary>
    /// How a label made of localized words and numbers is written. Labels shown on screen use
    /// <see cref="DISPLAY"/>, which formats in the current language and number format. The same
    /// labels in an audit log use <see cref="AUDIT_LOG"/>, which writes tokens that are formatted
    /// in whatever language the log is displayed in.
    /// </summary>
    public abstract class LabelFormat
    {
        public static readonly LabelFormat DISPLAY = new DisplayLabelFormat();
        public static readonly LabelFormat AUDIT_LOG = new AuditLogLabelFormat();

        /// <summary>
        /// A number written with a .NET format string such as "F04", or the shortest round-trip
        /// text for a null format.
        /// </summary>
        public abstract string Number(double value, string format = null);

        /// <summary>
        /// A resource string, formatted with arguments that are already labels in this format.
        /// </summary>
        public abstract string Resource(ResourceManager resourceManager, string key, params string[] args);

        /// <summary>
        /// The separator between items of a list, such as the comma in "++, +5".
        /// </summary>
        public abstract string ListSeparator { get; }

        /// <summary>
        /// Text in the current language from one of the given resources, for code that has only
        /// the text and not its resource key.
        /// </summary>
        public abstract string LocalizedText(string text, params ResourceManager[] resourceManagers);

        /// <summary>
        /// Text that may be a number already formatted in the current culture.
        /// </summary>
        public abstract string NumberText(string text);

        private class DisplayLabelFormat : LabelFormat
        {
            public override string Number(double value, string format = null)
            {
                return value.ToString(format, CultureInfo.CurrentCulture);
            }

            public override string Resource(ResourceManager resourceManager, string key, params string[] args)
            {
                var text = resourceManager.GetString(key);
                return args.Length == 0 ? text : string.Format(text, args.Cast<object>().ToArray());
            }

            public override string ListSeparator
            {
                get { return LocalizationHelper.CurrentCulture.TextInfo.ListSeparator; }
            }

            public override string LocalizedText(string text, params ResourceManager[] resourceManagers)
            {
                return text;
            }

            public override string NumberText(string text)
            {
                return text;
            }
        }

        private class AuditLogLabelFormat : LabelFormat
        {
            public override string Number(double value, string format = null)
            {
                return AuditLogFormat.Number(value, format);
            }

            public override string Resource(ResourceManager resourceManager, string key, params string[] args)
            {
                return AuditLogFormat.Format(resourceManager, key, args.Cast<object>().ToArray());
            }

            public override string ListSeparator
            {
                get { return AuditLogFormat.ListSeparator(); }
            }

            public override string LocalizedText(string text, params ResourceManager[] resourceManagers)
            {
                return AuditLogTokens.FromLocalizedText(text, resourceManagers);
            }

            public override string NumberText(string text)
            {
                return AuditLogTokens.FromNumberText(text, CultureInfo.CurrentCulture);
            }
        }
    }
}
