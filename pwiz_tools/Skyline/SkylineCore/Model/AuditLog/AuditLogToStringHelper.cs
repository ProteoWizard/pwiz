using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using pwiz.Common.DataBinding;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Model.AuditLog
{
    public static class AuditLogToStringHelper
    {
        private static readonly Dictionary<Type, Func<object, ILocalizableText>> _conversionFuncs = new Dictionary<Type, Func<object, ILocalizableText>>
        {
            { typeof(Color), ColorToText },
            { typeof(Uri), UriToText },
            { typeof(KeyValuePair<string, ILocalizableText>), KeyValuePairToText },
            { typeof(ILocalizableText), obj => LogMessage.Quote((ILocalizableText) obj) }
        };

        private static ILocalizableText InvariantToText(object obj, int? decimalPlaces)
        {
            if (Reflector.HasToString(obj))
            {
                var objStr = string.Format(CultureInfo.InvariantCulture, @"{0}", obj);
                var type = obj.GetType();
                if (type == typeof(bool) || type == typeof(int))
                    return AuditLogMessage.FromPrimitiveText(objStr);
                else if (type == typeof(float) || type == typeof(double))
                {
                    // Round-trip ("R"): on net8 emulate .NET Framework's "R" (see RoundTripFormat) so
                    // audit logs match the historical, net472-generated expected logs. On net472
                    // FormatOrNull returns null and this falls back to the identical string the code has
                    // always produced.
                    var decimalText = RoundTripFormat.FormatOrNull(obj, @"R", CultureInfo.InvariantCulture)
                                      ?? string.Format(CultureInfo.InvariantCulture, @"{0:R}", obj);
                    if (decimalPlaces.HasValue)
                        return LogMessage.Quote(new NumberText(decimalText, @"0." + new string('#', decimalPlaces.Value)));

                    return AuditLogMessage.FromPrimitiveText(decimalText);
                }
                else if (type.IsEnum)
                    return LogMessage.Quote(new EnumNameText(type.Name, objStr));
                return LogMessage.Quote(new ConstantText(objStr));
            }

            return null;
        }

        public class AuditLogToStringException : Exception
        {
            public AuditLogToStringException(object obj) : base(
                // ReSharper disable LocalizableElement
                string.Format("Failed to convert object of type \"{0}\" to a string", obj.GetType().Name))
                // ReSharper restore LocalizableElement
            {
            }
        }

        public static ILocalizableText ToText(object obj, int? decimalPlaces, Func<object, ILocalizableText> defaultToText)
        {
            return InvariantToText(obj, decimalPlaces) ??
                   KnownTypeToText(obj) ??
                   defaultToText(obj) ??
                   throw new AuditLogToStringException(obj);

        }

        private static KeyValuePair<Type, Func<object, ILocalizableText>> GetConversion(object obj)
        {
            return _conversionFuncs.FirstOrDefault(conv => conv.Key.IsInstanceOfType(obj));
        }

        // Use for non user defined types or types where the AuditLogText would look the same
        // for all derived types

        private static ILocalizableText KnownTypeToText(object obj)
        {
            if (!IsKnownType(obj))
                return null;

            var conversion = GetConversion(obj);
            return conversion.Value(obj);
        }

        public static bool IsKnownType(object obj)
        {
            return !GetConversion(obj).Equals(default(KeyValuePair<Type, Func<object, ILocalizableText>>));
        }

        // Conversion functions
        private static ILocalizableText ColorToText(object obj)
        {
            return new ConstantText(RgbHexColor.GetHex((Color) obj));
        }

        private static ILocalizableText UriToText(object obj)
        {
            return new ConstantText(((Uri)obj).ToString());
        }

        private static ILocalizableText KeyValuePairToText(object obj)
        {
            var kvp = (KeyValuePair<string, ILocalizableText>) obj;
            return ConcatenatedText.Concat(kvp.Key, @" = ", LogMessage.Quote(kvp.Value));
        }
    }
}
