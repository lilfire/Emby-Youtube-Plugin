using System.Globalization;
using System.Net.Http.Headers;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeStaticSourceGate
{
    private static void NormalizeFrozenRange(Proof proof)
    {
        // Native FileWriter treats a suffix as an explicit range from zero.
        // Translate only a verified frozen object's range before the audited
        // native factory captures it. No pathname metadata or caller length
        // may determine these offsets. If-Range and conditional logic remain
        // in the native factory, and the revocable reader still owns all I/O.
        if (proof.Snapshot == null) return;
        var supplied = proof.Scope.Request.Headers.Get("Range");
        if (string.IsNullOrEmpty(supplied) || !RangeHeaderValue.TryParse(supplied, out var parsed)
            || !parsed.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase)) return;
        var length = proof.Snapshot.Length;
        if (length <= 0) return;
        foreach (var range in parsed.Ranges)
        {
            long start, end;
            if (range.From is long from)
            {
                if (from >= length) continue;
                start = from;
                end = range.To is long to ? Math.Min(to, length-1) : length-1;
                if (end < start) continue;
            }
            else
            {
                var suffix = range.To.GetValueOrDefault();
                if (suffix <= 0) continue;
                start = suffix >= length ? 0 : length-suffix;
                end = length-1;
            }
            // Match the native writer's single-range response policy, choosing
            // the first satisfiable requested range. Never advertise multipart
            // or concatenate bytes without corresponding multipart framing.
            var canonical = "bytes=" + start.ToString(CultureInfo.InvariantCulture) + "-" + end.ToString(CultureInfo.InvariantCulture);
            if (canonical == supplied) return;
            proof.OriginalRange = supplied;
            proof.RangeRewritten = true;
            proof.Scope.Request.Headers.Set("Range", canonical);
            if (proof.Scope.Request.Headers.Get("Range") != canonical) throw Missing();
            return;
        }
    }

    private static void RestoreRange(Proof proof)
    {
        if (!proof.RangeRewritten) return;
        proof.Scope.Request.Headers.Set("Range", proof.OriginalRange);
        proof.RangeRewritten = false;
    }
}
