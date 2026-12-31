using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace Emby.YouTubePlugin;

[Route("/YouTubePlugin/HistorySettings", "POST")]
[Authenticated]
public sealed class SaveHistorySettings : IRequiresRequestStream
{
    public Stream RequestStream { get; set; } = null!;
}

internal sealed class HistorySettings
{
    // Existing configurations predate the switch and must stay enabled.
    public bool SharedEnabled { get; set; } = true;
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";

    internal static HistorySettings? FromEnvironment()
    {
        static string Setting(string name) => Environment.GetEnvironmentVariable("EMBY_YOUTUBE_" + name)?.Trim() ?? "";
        var settings = new HistorySettings {
            SharedEnabled = !string.Equals(Setting("OAUTH_ENABLED"), "false", StringComparison.OrdinalIgnoreCase),
            ClientId = Setting("OAUTH_CLIENT_ID"), ClientSecret = Setting("OAUTH_CLIENT_SECRET")
        };
        return settings.Valid() ? settings : null;
    }

    internal void RetainCredentials(HistorySettings? saved)
    {
        if (!SharedEnabled)
        {
            ClientId = saved?.ClientId ?? "";
            ClientSecret = saved?.ClientSecret ?? "";
        }
        else if (ClientSecret == "" && saved != null && saved.ClientId == ClientId)
            ClientSecret = saved.ClientSecret;
    }

    internal bool Valid()
    {
        static bool Field(string? field, int max) => !string.IsNullOrEmpty(field) && field.Length <= max
            && field.All(c => c >= 33 && c <= 126);
        return (!SharedEnabled && ClientId == "" && ClientSecret == "") || Field(ClientId, 512) && Field(ClientSecret, 1024);
    }
}

internal sealed partial class PersonalYouTubeStore
{
    // Keep server credentials outside plugin configuration XML and out of
    // profile exports. Use a separate protected key so profile key rotation
    // and individual account removal cannot affect these server settings.
    private string SettingsFile => Path.Combine(_root, "history-settings.bin");
    private byte[] SettingsKey(bool create)
    {
        var path = Path.Combine(_root, "history-settings.key");
        PersonalYouTubeSyncLedger.NoLinks(path);
        if (create && !File.Exists(path))
        {
            var key = RandomNumberGenerator.GetBytes(32);
            try { Replace(path, key); }
            finally { CryptographicOperations.ZeroMemory(key); }
        }
        return File.ReadAllBytes(path);
    }

    internal HistorySettings? ReadHistorySettings()
    {
        using var scope = _storage.Enter();
        PersonalYouTubeSyncLedger.NoLinks(SettingsFile);
        if (!File.Exists(SettingsFile)) return null;
        var bytes = File.ReadAllBytes(SettingsFile);
        if (bytes.Length < 29 || bytes.Length > 16384) throw new InvalidDataException();
        var plain = new byte[bytes.Length - 28];
        var key = SettingsKey(false);
        try
        {
            using var aes = new AesGcm(key);
            aes.Decrypt(bytes.AsSpan(0, 12), bytes.AsSpan(28), bytes.AsSpan(12, 16), plain);
            var value = JsonSerializer.Deserialize<HistorySettings>(plain);
            return value?.Valid() == true ? value : throw new InvalidDataException();
        }
        finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(plain); }
    }

    internal void SaveHistorySettings(HistorySettings? settings)
    {
        using var scope = _storage.Enter();
        PersonalYouTubeSyncLedger.NoLinks(SettingsFile);
        if (settings == null) { File.Delete(SettingsFile); return; }
        if (!settings.Valid()) throw new InvalidDataException();
        var key = SettingsKey(true);
        var plain = JsonSerializer.SerializeToUtf8Bytes(settings);
        try
        {
            var bytes = new byte[plain.Length + 28];
            RandomNumberGenerator.Fill(bytes.AsSpan(0, 12));
            using var aes = new AesGcm(key);
            aes.Encrypt(bytes.AsSpan(0, 12), plain, bytes.AsSpan(28), bytes.AsSpan(12, 16));
            Replace(SettingsFile, bytes);
        }
        finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(plain); }
    }
}

public sealed partial class PersonalYouTubeService
{
    private static readonly object SettingsLock = new();

    private object HistorySummary()
    {
        var environment = HistorySettings.FromEnvironment();
        var history = PersonalYouTubeJobs.Current?.Catalog?.History;
        HistorySettings? saved;
        try { saved = environment ?? _store.ReadHistorySettings(); }
        catch (Exception) { return new { Unreadable = true }; }
        return new {
            Managed = environment != null, Configured = saved != null, Active = history?.SharedAvailable == true,
            SharedEnabled = saved?.SharedEnabled == true, HasSecret = saved?.ClientSecret.Length > 0,
            Tracking = history?.CanTrack == true, ClientId = saved?.ClientId
        };
    }

    public Task<object> Post(SaveHistorySettings input) => Respond<object>(async () =>
    {
        var owner = Owner();
        void CheckAdmin()
        {
            if (Owner() != owner || _users.GetUserById(owner.ToString("N"))?.Policy.IsAdministrator != true)
                throw Error(HttpStatusCode.Forbidden, "AdministratorRequired", "Administrator required.");
        }
        CheckAdmin();
        try
        {
            var bytes = new byte[8193];
            int count, length = 0;
            while (length < bytes.Length && (count = await input.RequestStream.ReadAsync(
                bytes.AsMemory(length), Request.CancellationToken).ConfigureAwait(false)) > 0) length += count;
            if (length == bytes.Length) throw new InvalidDataException();
            using var doc = JsonDocument.Parse(bytes.AsMemory(0, length));
            var body = doc.RootElement;
            if (Guid.Parse(body.GetProperty("OwnerUserId").GetString()!) != owner) throw new InvalidDataException();
            lock (SettingsLock)
            {
                CheckAdmin();
                if (HistorySettings.FromEnvironment() != null) throw new InvalidOperationException();
                HistorySettings? settings = null;
                if (!body.GetProperty("Clear").GetBoolean())
                {
                    settings = body.Deserialize<HistorySettings>() ?? throw new InvalidDataException();
                    if (!settings.SharedEnabled || settings.ClientSecret == "")
                        settings.RetainCredentials(_store.ReadHistorySettings());
                    if (!settings.Valid()) throw new InvalidDataException();
                }
                _store.SaveHistorySettings(settings);
                var catalog = PersonalYouTubeJobs.Current?.Catalog;
                if (catalog != null)
                {
                    catalog.ReplaceHistory(YouTubeHistory.Create(_store, _users));
                    PersonalYouTubeJobs.Current?.StartHistory();
                }
                return HistorySummary();
            }
        }
        catch (ProfileFailure) { throw; }
        catch (Exception) when (!Request.CancellationToken.IsCancellationRequested)
        {
            throw Error(HttpStatusCode.BadRequest, "HistorySettingsFailed", "Unable to save YouTube account settings.");
        }
    });
}
