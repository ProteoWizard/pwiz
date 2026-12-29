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
using System.Globalization;
using System.Linq;
using System.Resources;
using pwiz.Common.DataBinding;

namespace pwiz.Common.SystemUtil
{
    /// <summary>
    /// Makes text for the audit log, which is stored independent of the language and number format
    /// it was created in, and can be shown in any language. Text for the audit log must never have a
    /// localized string or a number formatted in the current culture.
    /// </summary>
    public static class AuditLogFormat
    {
        /// <summary>
        /// A string resource formatted with arguments, each of which is converted with <see cref="ToText"/>.
        /// </summary>
        public static ILocalizableText Format(ResourceManager resourceManager, string key, params object[] args)
        {
            if (resourceManager.GetString(key, CultureInfo.InvariantCulture) == null)
                throw new ArgumentException($@"There is no resource {resourceManager.BaseName}.{key}");
            return new ResourceText(resourceManager, key, args.Select(ToText).ToArray());
        }

        /// <summary>
        /// Converts a value to text without any dependence on the current culture.
        /// </summary>
        public static ILocalizableText ToText(object obj)
        {
            switch (obj)
            {
                case null:
                    return ConstantText.EMPTY;
                case ILocalizableText localizableText:
                    return localizableText;
                case string s:
                    return new ConstantText(s);
                case double d:
                    return new NumberText(d);
                case float f:
                    return new NumberText(f.ToString(CultureInfo.InvariantCulture));
                case IFormattable formattable:
                    return new ConstantText(formattable.ToString(null, CultureInfo.InvariantCulture));
                default:
                    return new ConstantText(obj.ToString());
            }
        }
    }
}
