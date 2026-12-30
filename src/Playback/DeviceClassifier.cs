namespace Emby.YouTubePlugin
{
    internal static class DeviceClassifier
    {
        internal static bool IsNativeAndroidTablet(bool nativeAndroid, string? client,
            string? deviceName, string? userAgent)
        {
            if (!nativeAndroid || IsFireTvOrAndroidTv(client, deviceName, userAgent))
                return false;

            if (ContainsIgnoreCase(deviceName, "Tab")
                || ContainsIgnoreCase(deviceName, "Tablet")
                || ContainsIgnoreCase(userAgent, "SM-X"))
            {
                return true;
            }

            return ContainsIgnoreCase(userAgent, "Android")
                   && ContainsIgnoreCase(userAgent, "Safari/")
                   && !ContainsIgnoreCase(userAgent, "Mobile")
                   && !ContainsIgnoreCase(userAgent, "TV")
                   && !ContainsIgnoreCase(deviceName, "TV");
        }

        internal static bool IsFireTvOrAndroidTv(
            string? client,
            string? deviceName,
            string? userAgent)
        {
            return ContainsIgnoreCase(deviceName, "Fire TV")
                   || ContainsIgnoreCase(deviceName, "FireTV")
                   || ContainsIgnoreCase(deviceName, "AFT")
                   || ContainsIgnoreCase(userAgent, "Fire TV")
                   || ContainsIgnoreCase(userAgent, "AFT")
                   || ContainsIgnoreCase(userAgent, "Android TV")
                   || ContainsIgnoreCase(deviceName, "Android TV")
                   || ContainsIgnoreCase(client, "AndroidTv")
                   || ContainsIgnoreCase(client, "Android TV")
                   || ContainsIgnoreCase(client, "Emby for Android TV");
        }

        internal static bool IsLgOrWebOs(string? client, string? deviceName, string? userAgent)
        {
            return ContainsIgnoreCase(client, "Emby for LG")
                   || ContainsIgnoreCase(client, "WebOS")
                   || ContainsIgnoreCase(deviceName, "LG TV")
                   || ContainsIgnoreCase(deviceName, "WebOS")
                   || ContainsIgnoreCase(userAgent, "Web0S")
                   || ContainsIgnoreCase(userAgent, "WebOS");
        }

        private static bool ContainsIgnoreCase(string? value, string needle) =>
            !string.IsNullOrEmpty(value)
            && value.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
