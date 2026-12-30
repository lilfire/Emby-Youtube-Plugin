using System.Collections;
using System.Globalization;
using System.Reflection;

namespace Emby.YouTubePlugin
{
    internal static class PlaybackProperties
    {
        internal static bool SetStringPropertyToNull(object source, string name)
        {
            var prop = source.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
            if (prop?.CanWrite != true || prop.PropertyType != typeof(string))
                return false;

            if (prop.GetValue(source) is null)
                return false;

            prop.SetValue(source, null);
            return true;
        }

        internal static bool SetPropertyToNull(object source, string name)
        {
            var prop = source.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
            if (prop?.CanWrite != true)
                return false;

            if (prop.PropertyType.IsValueType
                && Nullable.GetUnderlyingType(prop.PropertyType) == null)
            {
                return false;
            }

            if (prop.GetValue(source) is null)
                return false;

            prop.SetValue(source, null);
            return true;
        }

        internal static bool ClearListProperty(object source, string name)
        {
            var prop = source.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
            if (prop?.GetValue(source) is not IList list || list.Count == 0)
                return false;

            try
            {
                list.Clear();
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static void SetNullableLongProperty(object source, string name, long value)
        {
            var prop = source.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
            if (prop?.CanWrite == true
                && (prop.PropertyType == typeof(long) || prop.PropertyType == typeof(long?)))
            {
                prop.SetValue(source, value);
            }
        }

        internal static bool SetNullableIntProperty(object source, string name, int? value)
        {
            var prop = source.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
            if (prop?.CanWrite != true
                || (prop.PropertyType != typeof(int) && prop.PropertyType != typeof(int?)))
            {
                return false;
            }

            if (!value.HasValue && prop.PropertyType == typeof(int))
                return false;

            var current = prop.GetValue(source);
            if (current is int currentInt && value.HasValue && currentInt == value.Value)
                return false;

            if (current == null && !value.HasValue)
                return false;

            prop.SetValue(source, value.HasValue ? value.Value : null);
            return true;
        }

        internal static bool SetBoolProperty(object source, string name, bool value)
        {
            var prop = source.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
            if (prop?.CanWrite != true
                || (prop.PropertyType != typeof(bool) && prop.PropertyType != typeof(bool?)))
            {
                return false;
            }

            var current = prop.GetValue(source);
            if (current is bool currentBool && currentBool == value)
                return false;

            prop.SetValue(source, value);
            return true;
        }

        internal static bool SetNumberProperty(object source, string name, int value)
        {
            var prop = source.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
            if (prop?.CanWrite != true)
                return false;

            var current = prop.GetValue(source);
            if (prop.PropertyType == typeof(int) || prop.PropertyType == typeof(int?))
            {
                if (current is int currentInt && currentInt == value)
                    return false;

                prop.SetValue(source, value);
                return true;
            }

            if (prop.PropertyType == typeof(long) || prop.PropertyType == typeof(long?))
            {
                if (current is long currentLong && currentLong == value)
                    return false;

                prop.SetValue(source, (long)value);
                return true;
            }

            return false;
        }

        internal static string Shorten(string value, int maxLength)
        {
            if (value.Length <= maxLength)
                return value;

            return value.Substring(0, maxLength) + "...";
        }

        internal static string? GetStringProperty(object source, string name)
        {
            return source.GetType()
                .GetProperty(name, BindingFlags.Instance | BindingFlags.Public)
                ?.GetValue(source) as string;
        }

        internal static long? TryReadLongProperty(object source, string name)
        {
            var value = source.GetType()
                .GetProperty(name, BindingFlags.Instance | BindingFlags.Public)
                ?.GetValue(source);
            return TryReadLong(value);
        }

        internal static int? TryReadIntProperty(object source, string name)
        {
            var value = source.GetType()
                .GetProperty(name, BindingFlags.Instance | BindingFlags.Public)
                ?.GetValue(source);
            return TryReadInt(value);
        }

        private static int? TryReadInt(object? value)
        {
            return value switch
            {
                int intValue => intValue,
                long longValue when longValue >= int.MinValue && longValue <= int.MaxValue => (int)longValue,
                string text when int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
                _ => null
            };
        }

        internal static long? TryReadLong(object? value)
        {
            return value switch
            {
                long longValue => longValue,
                int intValue => intValue,
                string text when long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
                _ => null
            };
        }

        internal static bool? TryReadBoolProperty(object source, string name)
        {
            var value = source.GetType()
                .GetProperty(name, BindingFlags.Instance | BindingFlags.Public)
                ?.GetValue(source);
            return TryReadBool(value);
        }

        internal static bool? TryReadBool(object? value)
        {
            return value switch
            {
                bool boolValue => boolValue,
                string text when bool.TryParse(text, out var parsed) => parsed,
                _ => null
            };
        }
    }
}
