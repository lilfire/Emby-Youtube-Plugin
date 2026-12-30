using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;

namespace Emby.YouTubePlugin;

// Finite VOD/audio enters the same attested native encoder boundary as live
// file providers, without pretending that a local file is a provider stream.
internal static partial class PersonalYouTubeLiveGate
{
    private static bool FileTransport(object dto)
    {
        var name = dto.GetType().FullName;
        if (name == "Emby.Server.MediaEncoding.Api.GetUniversalAudioStream") return true;
        return name is "Emby.Server.MediaEncoding.Api.Progressive.GetVideoStream"
                or "Emby.Server.MediaEncoding.Api.Progressive.GetProgressiveAudioStream"
            && string.IsNullOrEmpty(Get(dto, "LiveStreamId") as string)
            && Get(dto, "Static") is not true
            && !PersonalYouTubeNativeAccess.IsOriginalStaticStream(Get(dto, "StreamFileName") as string);
    }
    private static LiveLease CreateFileLease(PersonalYouTubeSourceAttestations.Entry proof, Credential credential, string consumer, CancellationToken cancel)
    {
        if (!SourceCurrent(proof, credential) || !Guid.TryParse(consumer, out var parsed) || parsed == Guid.Empty) throw Missing();
        var id = Interlocked.Increment(ref _sequence); if (id <= 0) throw Missing();
        var identity = new PersonalYouTubeSyncLedger.Identity(proof.Owner, proof.Collection, proof.Generation, proof.SourceId,
            proof.SourceGuid, id, id, credential.DeviceId, "NativeFileTransport|" + consumer,
            proof.Path, proof.Length, proof.Sha256);
        var lease = new LiveLease(proof, credential, consumer, identity);
        if (!Consumers.TryAdd(lease.ConsumerKey, lease)) throw Missing();
        try
        {
            var entry = _ledger!.Begin(identity, cancel);
            lease.Input = PersonalYouTubeSyncInput.Create(proof.Path, proof.Length, proof.Sha256,
                Path.Combine(entry.Directory, ".private-inputs"), () => lease.Current(false), cancel);
            lease.Media = new MediaSourceInfo { Id = _library!.GetItemById(proof.SourceId).GetDefaultMediaSourceId(),
                Path = lease.Input.NativePath, Protocol = MediaProtocol.File };
            var outputs = new List<(string Path, bool Original)> { (proof.Path, true) };
            if (OperatingSystem.IsWindows()) outputs.Add((lease.Input.NativePath, false));
            _ledger.Attest(id, outputs, cancel); lease.Ready = true;
            lease.NativeEnded.TrySetResult(true);
            if (!Leases.TryAdd(lease.OpaqueId, lease) || !lease.Current()) throw Missing();
            return lease;
        }
        catch
        {
            lease.NativeEnded.TrySetResult(true); lease.Closed = true; lease.Input?.Dispose();
            Leases.TryRemove(lease.OpaqueId, out _); Consumers.TryRemove(lease.ConsumerKey, out _);
            _ledger!.Revoke(value => value == identity); _ledger.Purge(id); throw;
        }
    }
}
