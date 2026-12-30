using System.Text.Json;

namespace Emby.YouTubePlugin;

internal sealed class QuotaLedger
{
    public int Schema { get; set; } = 3;
    public DateTime Date { get; set; }
    public long TotalSearchCalls { get; set; }
    public long TotalOtherUnits { get; set; }
    public QuotaAmount Unattributed { get; set; }
    public QuotaAmount Shared { get; set; }
    public Dictionary<Guid, QuotaAmount> Used { get; set; } = new();
    public List<QuotaDay> History { get; set; } = new();

    internal QuotaAmount Personal => Used.Values.Aggregate(default(QuotaAmount), (a, b) => a + b);
    internal QuotaAmount Today => Shared + Unattributed + Personal;

    internal void Advance(DateTime day)
    {
        if (Date == day) return;
        if (Date > day) throw new InvalidDataException("Quota date is in the future.");
        History.Add(new(Date, Shared));
        History.RemoveAll(d => d.Date < day.AddDays(-7));
        Date = day;
        Used.Clear();
        Shared = Unattributed = default;
    }

    internal void Charge(Guid? owner, QuotaAmount cost, QuotaAllocation allocation)
    {
        if (!(Today + cost).Fits(QuotaAllocation.Total))
            throw new PersonalYouTubeJobFailure("YouTubeQuotaExceeded");
        if (owner is Guid id)
        {
            if (allocation.Deferred.Contains(id)) throw new PersonalYouTubeJobFailure("QuotaStartsTomorrow");
            var next = Used.GetValueOrDefault(id) + cost;
            if (!allocation.Limits.TryGetValue(id, out var limit) || !next.Fits(limit))
                throw new PersonalYouTubeJobFailure(cost.Searches > 0 ? "PersonalSearchLimit" : "PersonalUnitLimit");
            Used[id] = next;
        }
        else
        {
            if (!(Shared + cost).Fits(allocation.Reserve)) throw new PersonalYouTubeJobFailure("YouTubeQuotaExceeded");
            Shared += cost;
        }
        TotalSearchCalls += cost.Searches;
        TotalOtherUnits += cost.Units;
    }

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    internal static QuotaLedger Load(string path, DateTime today)
    {
        if (!File.Exists(path)) return new() { Date = today };
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = doc.RootElement;
        // Pre-v2 state used a single mixed unit and cannot be converted.
        if (!root.TryGetProperty("schema", out var version) || version.GetInt32() < 2) return new() { Date = today };
        if (version.GetInt32() == 2)
            return new() {
                Date = root.GetProperty("date").GetDateTime().Date,
                TotalSearchCalls = root.GetProperty("totalSearchCalls").GetInt64(),
                TotalOtherUnits = root.GetProperty("totalOtherUnits").GetInt64(),
                Unattributed = new(Math.Clamp(root.GetProperty("otherUnits").GetInt32(), 0, QuotaTracker.OtherDailyLimit),
                    Math.Clamp(root.GetProperty("searchCalls").GetInt32(), 0, QuotaTracker.SearchDailyLimit))
            };
        var state = root.Deserialize<QuotaLedger>(Json) ?? throw new InvalidDataException();
        if (state.Schema != 3 || state.Date == default || state.Used == null ||
            state.History == null || state.History.Count > 7 || state.Used.ContainsKey(Guid.Empty) ||
            state.Used.Values.Append(state.Shared).Append(state.Unattributed).Any(a => !default(QuotaAmount).Fits(a) || !a.Fits(QuotaAllocation.Total))
            || !state.Today.Fits(QuotaAllocation.Total))
            throw new InvalidDataException("Invalid quota state.");
        return state;
    }

    // Persist under the admission lock before sending, including retries.
    internal void Save(string path)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(this, Json));
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
