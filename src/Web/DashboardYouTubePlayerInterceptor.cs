using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using static Emby.YouTubePlugin.DashboardModulePatcher;

namespace Emby.YouTubePlugin
{
    internal static class DashboardYouTubePlayerInterceptor
    {
        private const string HarmonyId = "emby.youtubeplugin.dashboard-youtube-player";
        private static readonly object Sync = new();
        private static object? _harmony;
        private static Type? _harmonyType;
        private static int _patchedResponseLogsRemaining = 24;

        internal static void Install()
        {
            lock (Sync)
            {
                if (_harmony != null)
                    return;

                try
                {
                    var webAppServiceType = FindLoadedType("Emby.Web.Api.WebAppService");
                    var dashboardResourceType = FindLoadedType("Emby.Web.Api.GetDashboardResource");
                    if (webAppServiceType == null || dashboardResourceType == null)
                    {
                        PluginLog.Write("[YT] Dashboard YouTube player interceptor disabled; WebAppService target not found.");
                        return;
                    }

                    var harmonyAssembly = EmbeddedDependencyLoader.LoadHarmonyAssembly();
                    var harmonyType = harmonyAssembly?.GetType("HarmonyLib.Harmony", throwOnError: false);
                    var harmonyMethodType = harmonyAssembly?.GetType("HarmonyLib.HarmonyMethod", throwOnError: false);
                    if (harmonyType == null || harmonyMethodType == null)
                    {
                        PluginLog.Write("[YT] Dashboard YouTube player interceptor disabled; Harmony types not available.");
                        return;
                    }

                    var prefixMethod = typeof(DashboardYouTubePlayerInterceptor)
                        .GetMethod(nameof(GetDashboardResourcePrefix), BindingFlags.NonPublic | BindingFlags.Static);
                    if (prefixMethod == null)
                    {
                        PluginLog.Write("[YT] Dashboard YouTube player interceptor disabled; prefix method missing.");
                        return;
                    }

                    var method = webAppServiceType.GetMethod(
                        "Get",
                        BindingFlags.Public | BindingFlags.Instance,
                        binder: null,
                        types: new[] { dashboardResourceType },
                        modifiers: null);
                    if (method == null)
                    {
                        PluginLog.Write("[YT] Dashboard YouTube player interceptor disabled; GetDashboardResource method missing.");
                        return;
                    }

                    var prefix = Activator.CreateInstance(harmonyMethodType, prefixMethod);
                    var harmony = Activator.CreateInstance(harmonyType, HarmonyId);
                    if (harmony == null || prefix == null)
                    {
                        PluginLog.Write("[YT] Dashboard YouTube player interceptor disabled; Harmony instance could not be created.");
                        return;
                    }

                    InvokeHarmonyPatch(harmony, method, prefix);
                    _harmony = harmony;
                    _harmonyType = harmonyType;
                    PluginLog.Write("[YT] Dashboard YouTube player interceptor installed.");
                }
                catch (Exception ex)
                {
                    PluginLog.Write($"[YT] Dashboard YouTube player interceptor install failed: {ex.Message}");
                }
            }
        }

        internal static void Uninstall()
        {
            lock (Sync)
            {
                try
                {
                    var unpatchAll = _harmonyType?.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                        .FirstOrDefault(m => m.Name == "UnpatchAll"
                                             && m.GetParameters().Length == 1
                                             && m.GetParameters()[0].ParameterType == typeof(string));
                    unpatchAll?.Invoke(_harmony, new object?[] { HarmonyId });
                    _harmony = null;
                    _harmonyType = null;
                }
                catch (Exception ex)
                {
                    PluginLog.Write($"[YT] Dashboard YouTube player interceptor uninstall failed: {ex.Message}");
                }
            }
        }

        private static bool GetDashboardResourcePrefix(object __instance, object __0, ref Task<object> __result)
        {
            try
            {
                var resourceName = GetStringProperty(__0, "ResourceName");

                // Client-side telemetry channel: the patched player JS pings
                // modules/youtubeplayer/ytdiag.js?m=<event> so we can see the real
                // in-webview playback flow (ready/state/error) in the plugin log.
                if (IsDiagResource(resourceName))
                {
                    var diagRequest = GetProperty(__instance, "Request") as IRequest;
                    var diagResultFactory = GetProperty(__instance, "ResultFactory") as IHttpResultFactory
                                            ?? GetField(__instance, "_resultFactory") as IHttpResultFactory;
                    LogDiagIfMatch(__instance, resourceName);

                    if (diagRequest == null || diagResultFactory == null)
                        return true;

                    __result = Task.FromResult(diagResultFactory.GetResult(
                        diagRequest,
                        ReadOnlyMemory<byte>.Empty,
                        "application/x-javascript",
                        NoCacheHeaders()));
                    return false;
                }

                if (!IsTargetResource(resourceName))
                    return true;

                byte[] patchedBytes;
                if (IsEmbedResource(resourceName))
                {
                    if (!TryReadEmbeddedPlayer(out patchedBytes))
                        return true;
                }
                else if (!TryReadAndPatchResource(__instance, resourceName!, out patchedBytes))
                {
                    return true;
                }

                var request = GetProperty(__instance, "Request") as IRequest;
                var resultFactory = GetProperty(__instance, "ResultFactory") as IHttpResultFactory
                                    ?? GetField(__instance, "_resultFactory") as IHttpResultFactory;
                if (request == null || resultFactory == null)
                    return true;

                var result = resultFactory.GetResult(
                    request,
                    new ReadOnlyMemory<byte>(patchedBytes),
                    GetContentType(resourceName),
                    NoCacheHeaders());

                __result = Task.FromResult(result);

                if (_patchedResponseLogsRemaining > 0)
                {
                    _patchedResponseLogsRemaining--;
                    PluginLog.Write(
                        $"[YT] Dashboard YouTube player response patched for {NormalizeResourceName(resourceName)} ({DescribeRequest(request)}).");
                }

                return false;
            }
            catch (Exception ex)
            {
                PluginLog.Write($"[YT] Dashboard YouTube player response patch failed: {ex.Message}");
                return true;
            }
        }

        private static int _diagLogsRemaining = 400;

        private static bool IsDiagResource(string? resourceName)
        {
            var normalized = NormalizeResourceName(resourceName);
            return normalized.EndsWith("modules/youtubeplayer/ytdiag.js", StringComparison.OrdinalIgnoreCase);
        }

        private static void LogDiagIfMatch(object service, string? resourceName)
        {
            if (!IsDiagResource(resourceName))
                return;

            try
            {
                if (_diagLogsRemaining > 0)
                {
                    _diagLogsRemaining--;
                    var request = GetProperty(service, "Request") as IRequest;
                    var msg = request?.QueryString["m"];
                    PluginLog.Write($"[YT][DIAG] {msg ?? "?"} ({DescribeRequest(request)})");
                }
            }
            catch
            {
                // Telemetry must never break resource serving.
            }
        }

        private static Dictionary<string, string> NoCacheHeaders() =>
            new(StringComparer.OrdinalIgnoreCase)
            {
                ["Cache-Control"] = "no-cache, no-store, must-revalidate",
                ["Pragma"] = "no-cache",
                ["Expires"] = "0"
            };

        private static string DescribeRequest(IRequest? request)
        {
            if (request == null)
                return "client=?, device=?, ip=?, ua=?";

            var client = RequestValue(request, "X-Emby-Client") ?? "?";
            var device = RequestValue(request, "X-Emby-Device-Name") ?? "?";
            var ip = request.XRealIp
                     ?? request.XForwardedFor
                     ?? request.RemoteIp?.ToString()
                     ?? "?";
            var userAgent = request.UserAgent ?? request.Headers["User-Agent"] ?? "?";
            return $"client={client}, device={device}, ip={ip}, ua={Shorten(userAgent, 140)}";
        }

        private static string? RequestValue(IRequest request, string name)
        {
            return request.QueryString[name] ?? request.Headers[name];
        }

        private static string Shorten(string value, int maxLength)
        {
            if (value.Length <= maxLength)
                return value;

            return value.Substring(0, maxLength) + "...";
        }

        private static bool TryReadAndPatchResource(object service, string resourceName, out byte[] patchedBytes)
        {
            patchedBytes = Array.Empty<byte>();

            var dashboardPath = GetStringProperty(service, "DashboardUIPath");
            if (string.IsNullOrWhiteSpace(dashboardPath))
                return false;

            var normalizedResourceName = NormalizeResourceName(resourceName);
            var dashboardFullPath = Path.GetFullPath(dashboardPath);
            var resourceFullPath = Path.GetFullPath(Path.Combine(
                dashboardFullPath,
                normalizedResourceName.Replace('/', Path.DirectorySeparatorChar)));

            if (!resourceFullPath.StartsWith(dashboardFullPath, StringComparison.OrdinalIgnoreCase)
                || !File.Exists(resourceFullPath))
            {
                return false;
            }

            var original = File.ReadAllText(resourceFullPath, Encoding.UTF8);
            var patched = PatchResource(normalizedResourceName, original);

            if (string.IsNullOrEmpty(patched)
                || string.Equals(original, patched, StringComparison.Ordinal))
            {
                return false;
            }

            patchedBytes = Encoding.UTF8.GetBytes(patched);
            return true;
        }

        private static bool TryReadEmbeddedPlayer(out byte[] content)
        {
            content = Array.Empty<byte>();
            try
            {
                var assembly = typeof(DashboardYouTubePlayerInterceptor).Assembly;
                var resourceName = assembly.GetManifestResourceNames()
                    .FirstOrDefault(name => name.EndsWith(".YouTubeEmbed.html", StringComparison.Ordinal));
                if (resourceName == null)
                    return false;

                using var stream = assembly.GetManifestResourceStream(resourceName);
                if (stream == null)
                    return false;

                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                content = buffer.ToArray();
                return content.Length > 0;
            }
            catch (Exception ex)
            {
                PluginLog.Write($"[YT] Embedded YouTube player read failed: {ex.Message}");
                return false;
            }
        }

        private static string GetContentType(string? resourceName)
        {
            var normalized = NormalizeResourceName(resourceName);
            return normalized.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
                ? "text/html; charset=UTF-8"
                : "application/x-javascript";
        }

        private static object? GetProperty(object source, string name)
        {
            return source.GetType()
                .GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?.GetValue(source);
        }

        private static string? GetStringProperty(object source, string name)
        {
            return GetProperty(source, name) as string;
        }

        private static object? GetField(object source, string name)
        {
            return source.GetType()
                .GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?.GetValue(source);
        }

        private static Type? FindLoadedType(string fullName)
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    var type = assembly.GetType(fullName, throwOnError: false);
                    if (type != null)
                        return type;
                }
                catch
                {
                    // Ignore assemblies that cannot be inspected.
                }
            }

            return Type.GetType(fullName, throwOnError: false);
        }

        private static void InvokeHarmonyPatch(object harmony, MethodInfo original, object prefix)
        {
            var patchMethod = harmony.GetType()
                .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m =>
                {
                    if (m.Name != "Patch")
                        return false;

                    var parameters = m.GetParameters();
                    return parameters.Length >= 2
                           && typeof(MethodBase).IsAssignableFrom(parameters[0].ParameterType)
                           && parameters.Any(p => string.Equals(p.Name, "prefix", StringComparison.OrdinalIgnoreCase));
                });

            if (patchMethod == null)
                throw new MissingMethodException(harmony.GetType().FullName, "Patch");

            var patchParameters = patchMethod.GetParameters();
            var args = new object?[patchParameters.Length];
            args[0] = original;
            for (var i = 1; i < patchParameters.Length; i++)
            {
                if (string.Equals(patchParameters[i].Name, "prefix", StringComparison.OrdinalIgnoreCase))
                    args[i] = prefix;
                else
                    args[i] = null;
            }

            patchMethod.Invoke(harmony, args);
        }
    }
}
