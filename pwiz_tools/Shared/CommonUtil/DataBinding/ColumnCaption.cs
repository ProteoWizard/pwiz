/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2014 University of Washington - Seattle, WA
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
using System.ComponentModel;
using System.Linq;
using System.Text;
using pwiz.Common.Collections;
using pwiz.Common.DataBinding.Attributes;

namespace pwiz.Common.DataBinding
{
    public class CaptionComponentList : ILocalizableText
    {
        public static readonly ILocalizableText SPACE = ColumnCaption.UnlocalizableCaption(@" ");
        public static readonly ILocalizableText EMPTY = ColumnCaption.UnlocalizableCaption(string.Empty);
        public CaptionComponentList(IEnumerable<ILocalizableText> components)
        {
            Components = ImmutableList.ValueOf(components);
            Separator = SPACE;
        }

        public ILocalizableText Separator { get; private set; }
        public ImmutableList<ILocalizableText> Components { get; private set; }

        public string GetText(DataSchemaLocalizer localizer)
        {
            StringBuilder stringBuilder = new StringBuilder();
            foreach (var component in Components)
            {
                var part = component.GetText(localizer);
                if (part.Length == 0)
                {
                    continue;
                }
                if (stringBuilder.Length > 0)
                {
                    stringBuilder.Append(Separator.GetText(localizer));
                }
                stringBuilder.Append(part);
            }
            return stringBuilder.ToString();
        }

        public static ILocalizableText MakeCaptionComponent(object part)
        {
            if (part == null)
            {
                return EMPTY;
            }
            ILocalizableText captionComponent = part as ILocalizableText;
            if (captionComponent != null)
            {
                return captionComponent;
            }
            var formattable = part as IFormattable;
            if (formattable != null)
            {
                return new FormattableText(formattable);
            }
            return ColumnCaption.UnlocalizableCaption(part.ToString());
        }

        public static CaptionComponentList SpaceSeparate(IEnumerable<object> parts)
        {
            return new CaptionComponentList(parts.Select(MakeCaptionComponent));
        }

        protected bool Equals(CaptionComponentList other)
        {
            return Equals(Separator, other.Separator) && Equals(Components, other.Components);
        }

        public override bool Equals(object obj)
        {
            if (ReferenceEquals(null, obj)) return false;
            if (ReferenceEquals(this, obj)) return true;
            if (obj.GetType() != GetType()) return false;
            return Equals((CaptionComponentList) obj);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                return ((Separator != null ? Separator.GetHashCode() : 0) * 397) ^ (Components != null ? Components.GetHashCode() : 0);
            }
        }
    }

    /// <summary>
    /// Holds the unlocalized invariant column caption.  This column caption string is used as the key
    /// for <see cref="DataSchemaLocalizer" />
    /// </summary>
    public class ColumnCaption : ILocalizableText
    {
        public ColumnCaption(string invariantColumnCaption)
        {
            InvariantCaption = invariantColumnCaption;
        }

        public string InvariantCaption { get; private set; }

        public string GetText(DataSchemaLocalizer localizer)
        {
            return localizer.LookupColumnCaption(this);
        }


        public override string ToString()
        {
            return InvariantCaption;
        }

        /// <summary>
        /// Constructs an unlocalizable, where the caption will appear the same in all languages.
        /// This is the sort of caption that appears when the name of the column is something that the
        /// user defined, such as an annotation column.
        /// </summary>
        public static ILocalizableText UnlocalizableCaption(string caption)
        {
            return new ConstantText(caption);
        }

        public static ILocalizableText ExplicitCaption(string caption)
        {
            if (caption == null)
            {
                return null;
            }
            return UnlocalizableCaption(caption);
        }

        public static ILocalizableText GetColumnCaption(PropertyDescriptor propertyDescriptor)
        {
            var columnCaptionAttribute = (ColumnCaptionAttribute) propertyDescriptor.Attributes[typeof(ColumnCaptionAttribute)];
            if (columnCaptionAttribute != null)
            {
                return columnCaptionAttribute.ColumnCaption;
            }
            return UnlocalizableCaption(propertyDescriptor.DisplayName);
        }

        protected bool Equals(ColumnCaption other)
        {
            return string.Equals(InvariantCaption, other.InvariantCaption);
        }

        public override bool Equals(object obj)
        {
            if (ReferenceEquals(null, obj)) return false;
            if (ReferenceEquals(this, obj)) return true;
            if (obj.GetType() != GetType()) return false;
            return Equals((ColumnCaption) obj);
        }

        public override int GetHashCode()
        {
            return InvariantCaption.GetHashCode();
        }
    }

    public enum ColumnCaptionType
    {
        invariant,
        localized,
    }
}
