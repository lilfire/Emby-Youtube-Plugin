using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace Emby.YouTubePlugin;

// Read the top-level MP4 segment index. Keep offsets, never a media cache.
// HTTP clients can only select numbered entries from this index.
internal sealed class PersonalYouTubeTvTrack
{
    private readonly Uri _url;
    private readonly int _initSize;
    private readonly record struct Fragment(long Offset, int Size, double Seconds);
    private readonly Fragment[] _entries;
    internal string Codec { get; }
    internal double Duration => _entries.Sum(e => e.Seconds);
    internal int Peak => (int)Math.Ceiling(_entries.Max(e => 8.0 * e.Size / e.Seconds));
    private const int MaxFragment = 12 * 1024 * 1024;

    private static async Task<(byte[] Data, long Length)> Range(HttpClient client, Uri url,
        long start, int size, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(start, start + size - 1);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        var range = response.Content.Headers.ContentRange;
        if (response.StatusCode != HttpStatusCode.PartialContent || range?.Unit != "bytes" || range.From != start
            || range.Length is not long length || length <= start || range.To != Math.Min(length, start + size) - 1)
            throw new InvalidDataException();
        var data = new byte[checked((int)(range.To.Value - start + 1))];
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        for (int at = 0; at < data.Length;)
        {
            var read = await stream.ReadAsync(data.AsMemory(at), token).ConfigureAwait(false);
            if (read == 0) throw new EndOfStreamException();
            at += read;
        }
        return (data, length);
    }

    internal static async Task<PersonalYouTubeTvTrack> Load(HttpClient client, Uri url, bool video, CancellationToken token)
    {
        var (data, length) = await Range(client, url, 0, 65536, token).ConfigureAwait(false);
        var index = 0;
        while (index + 8 <= data.Length)
        {
            var size = checked((int)UInt(data, index));
            if (size < 8 || size > 256 * 1024) throw new InvalidDataException();
            if (Encoding.ASCII.GetString(data, index + 4, 4) == "sidx")
            {
                if (index < 16 || size < 32) throw new InvalidDataException();
                if (index + size > data.Length)
                    (data, length) = await Range(client, url, 0, index + size, token).ConfigureAwait(false);
                return new(url, video, data, length, index, index + size);
            }
            index += size;
        }
        throw new InvalidDataException();
    }

    private static uint UInt(byte[] data, int at) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at, 4));

    private PersonalYouTubeTvTrack(Uri url, bool video, byte[] data, long length, int index, int end)
    {
        _url = url;
        _initSize = index;
        Codec = "mp4a.40.2";
        var init = data.AsSpan(0, index);
        if (video)
        {
            var avc = init.IndexOf(Encoding.ASCII.GetBytes("avcC"));
            if (avc < 0) throw new InvalidDataException();
            Codec = "avc1." + Convert.ToHexString(init.Slice(avc + 5, 3));
        }
        else if (init.IndexOf(Encoding.ASCII.GetBytes("mp4a")) < 0) throw new InvalidDataException();

        var scale = UInt(data, index + 16);
        var wide = data[index + 8] switch { 0 => false, 1 => true, _ => throw new InvalidDataException() };
        var at = index + (wide ? 40 : 32);
        var count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at - 2, 2));
        if (scale == 0 || count == 0 || at + count * 12 != end || end > data.Length) throw new InvalidDataException();
        var skip = wide ? BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(index + 28, 8)) : UInt(data, index + 24);
        var offset = checked(end + (long)skip);
        _entries = new Fragment[count];
        for (var i = 0; i < count; i++, at += 12)
        {
            var size = UInt(data, at);
            var seconds = (double)UInt(data, at + 4) / scale;
            // This also rejects nested sidx references (high bit set).
            if (size is 0 or > MaxFragment || seconds is < .05 or > 30 || offset > length - size)
                throw new InvalidDataException();
            _entries[i] = new(offset, (int)size, seconds);
            offset += size;
        }
    }

    internal string Playlist(string track, string query)
    {
        var target = (int)Math.Ceiling(_entries.Max(e => e.Seconds));
        var list = new StringBuilder("#EXTM3U\n#EXT-X-VERSION:7\n#EXT-X-PLAYLIST-TYPE:VOD\n")
            .Append("#EXT-X-TARGETDURATION:").Append(target).Append("\n#EXT-X-MAP:URI=\"")
            .Append(track).Append("-init.mp4").Append(query).Append("\"\n");
        for (var i = 0; i < _entries.Length; i++)
            list.Append("#EXTINF:").Append(_entries[i].Seconds.ToString("F6", CultureInfo.InvariantCulture))
                .Append(",\n").Append(track).Append('-').Append(i).Append(".m4s").Append(query).Append('\n');
        return list.Append("#EXT-X-ENDLIST\n").ToString();
    }

    internal async Task<byte[]> Read(HttpClient client, string part, CancellationToken token)
    {
        Fragment entry;
        if (part == "init.mp4") entry = new(0, _initSize, 0);
        else if (part.EndsWith(".m4s", StringComparison.Ordinal)
            && int.TryParse(part[..^4], NumberStyles.None, CultureInfo.InvariantCulture, out var i)
            && (uint)i < _entries.Length) entry = _entries[i];
        else throw new InvalidDataException();
        var (data, _) = await Range(client, _url, entry.Offset, entry.Size, token).ConfigureAwait(false);
        if (data.Length != entry.Size) throw new InvalidDataException();
        return data;
    }
}
