using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using pwiz.Common.DataBinding;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Databinding;

namespace pwiz.Skyline.Model
{
    public class StandardType : IAuditLogObject
    {
        public static readonly StandardType IRT = new StandardType(@"iRT",
            nameof(ModelResources.PeptideDocNode_GetStandardTypeDisplayName_iRT));
        public static readonly StandardType QC = new StandardType(@"QC",
            nameof(ModelResources.PeptideDocNode_GetStandardTypeDisplayName_QC));
        public static readonly StandardType GLOBAL_STANDARD = new StandardType(@"Normalization",
            nameof(ModelResources.PeptideDocNode_GetStandardTypeDisplayName_Normalization));
        public static readonly StandardType SURROGATE_STANDARD = new StandardType(@"Surrogate Standard",
            nameof(ModelResources.StandardType_SURROGATE_STANDARD_Surrogate_Standard));
        private readonly string _titleKey;
        private StandardType(String name, string titleKey)
        {
            Name = name;
            _titleKey = titleKey;
        }

        public String Name { get; private set; }
        public String Title { get { return ModelResources.ResourceManager.GetString(_titleKey); } }
        public override String ToString()
        {
            if (CultureInfo.InvariantCulture.Equals(CultureInfo.CurrentCulture))
            {
                // When exporting the "Invariant" report for external tools,
                // we always use the persisted Name.
                return Name;
            }
            return Title;
        }

        public static IList<StandardType> ListStandardTypes()
        {
            return new[] {IRT, QC, GLOBAL_STANDARD, SURROGATE_STANDARD};
        }

        public static StandardType FromName(String name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }
            if (name == @"Global Standard")
            {
                // "Global Standard" was the name that was used briefly during Skyline 3.6 development
                // It was changed back to "Normalization" for backward compatibility.
                return GLOBAL_STANDARD;
            }
            return ListStandardTypes().FirstOrDefault(standardType => standardType.Name == name);
        }

        public ILocalizableText AuditLogText { get { return AuditLogFormat.Format(ModelResources.ResourceManager, _titleKey); } }
        public bool IsName { get { return true; } }

        public class PropertyFormatter : IPropertyFormatter
        {
            public object ParseValue(CultureInfo cultureInfo, string text)
            {
                return FromName(text);
            }

            public string FormatValue(CultureInfo cultureInfo, object value)
            {
                return ((StandardType)value).Name;
            }
        }
    }
}
