using System.Security.Cryptography;

namespace Emby.YouTubePlugin;

// Content, not timestamps/TTL. Includes the account profile because a native
// source version cannot observe revocation, journal edits or restored files.
internal static class PersonalYouTubeSourceAuthorityStamp
{
    internal static string Read(string directory, Guid? owner)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var files = new[] { "native-reference-bindings.json", "native-reference-bindings.required",
            "publication-journal.required", "private-source-scopes.json", "private-source-scopes.required" }
            .Concat(owner.HasValue ? new[] { owner.Value.ToString("N") + ".json" } : Array.Empty<string>());
        var journals = Path.Combine(directory, "publication-owners");
        var hasJournals = Directory.Exists(journals);
        hash.AppendData(new[] { (byte)(hasJournals ? 1 : 0) });
        if (hasJournals)
        {
            PersonalYouTubeSyncLedger.NoLinks(journals);
            // Journal names identify the owner. Renaming a file changes authority
            // even if every byte stays unchanged and the order is preserved.
            files = files.Concat(Directory.EnumerateFiles(journals)
                .Select(path => Path.Combine("publication-owners", Path.GetFileName(path)))
                .OrderBy(name => name, StringComparer.Ordinal));
        }
        foreach (var name in files)
        {
            var encodedName = System.Text.Encoding.UTF8.GetBytes(name);
            hash.AppendData(BitConverter.GetBytes(encodedName.Length));
            hash.AppendData(encodedName);
            var path = Path.Combine(directory, name);
            if (!File.Exists(path)) { hash.AppendData(new byte[] { 0 }); continue; }
            PersonalYouTubeSyncLedger.NoLinks(path);
            var bytes = File.ReadAllBytes(path);
            hash.AppendData(new byte[] { 1 }); hash.AppendData(BitConverter.GetBytes(bytes.Length)); hash.AppendData(bytes);
        }
        hash.AppendData(new[] { (byte)(Directory.Exists(Path.Combine(directory, "media")) ? 1 : 0) });
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
