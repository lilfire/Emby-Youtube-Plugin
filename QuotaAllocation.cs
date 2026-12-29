namespace Emby.YouTubePlugin;

// Public, XML-serializable settings. Replace the whole policy on admin save.
public sealed class QuotaSettings
{
    public bool Weighted { get; set; }
    public bool ManualReserve { get; set; }
    public int ReserveUnits { get; set; } = 2000;
    public int ReserveSearches { get; set; } = 20;
    public QuotaWeight[] Weights { get; set; } = Array.Empty<QuotaWeight>();

    internal void Validate()
    {
        if (ReserveUnits is < 0 or > QuotaTracker.OtherDailyLimit ||
            ReserveSearches is < 0 or > QuotaTracker.SearchDailyLimit ||
            Weights == null || Weights.Any(w => w == null || w.UserId == Guid.Empty || w.Weight is < 0 or > 100)
            || Weights.Select(w => w.UserId).Distinct().Count() != Weights.Length)
            throw new ArgumentException("Invalid quota settings.");
    }
}

public sealed class QuotaWeight
{
    public Guid UserId { get; set; }
    public int Weight { get; set; } = 1;
}

internal sealed record QuotaMember(Guid Id, string Name, bool OwnKey, bool Deferred = false);
internal readonly record struct QuotaAmount(int Units, int Searches)
{
    public static QuotaAmount operator +(QuotaAmount a, QuotaAmount b) =>
        new(a.Units + b.Units, a.Searches + b.Searches);
    internal bool Fits(QuotaAmount limit) => Units <= limit.Units && Searches <= limit.Searches;
}
internal sealed record QuotaDay(DateTime Date, QuotaAmount Shared);

internal sealed class QuotaAllocation
{
    internal static readonly QuotaAmount Total = new(QuotaTracker.OtherDailyLimit, QuotaTracker.SearchDailyLimit);
    internal QuotaAmount Reserve { get; }
    internal Dictionary<Guid, QuotaAmount> Limits { get; } = new();
    internal HashSet<Guid> Deferred { get; }

    internal QuotaAllocation(PluginConfiguration config, QuotaLedger ledger, IEnumerable<QuotaMember> members)
    {
        var settings = config.Quota ?? new();
        settings.Validate();
        var weights = settings.Weighted ? settings.Weights.ToDictionary(w => w.UserId, w => w.Weight) : new();
        Deferred = members.Where(m => m.Deferred).Select(m => m.Id).ToHashSet();
        var eligible = members.Where(m => !m.OwnKey && !m.Deferred)
            .ToDictionary(m => m.Id, m => weights.GetValueOrDefault(m.Id, 1));
        var reserve = !config.PersonalYouTubeAlphaEnabled || !eligible.Values.Any(w => w > 0) ? Total :
            settings.ManualReserve ? new QuotaAmount(settings.ReserveUnits, settings.ReserveSearches) :
            Automatic(config, ledger.History);
        // Old installations only tracked a combined daily count. Keep it charged
        // against today's total without treating it as server demand in history.
        var prior = ledger.Unattributed;
        var personal = ledger.Personal;
        Reserve = new(Math.Max(ledger.Shared.Units, Math.Min(reserve.Units, Total.Units - personal.Units - prior.Units)),
            Math.Max(ledger.Shared.Searches, Math.Min(reserve.Searches, Total.Searches - personal.Searches - prior.Searches)));
        var units = Divide(Total.Units - Reserve.Units - prior.Units, eligible, ledger.Used, a => a.Units);
        var searches = Divide(Total.Searches - Reserve.Searches - prior.Searches, eligible, ledger.Used, a => a.Searches);
        foreach (var id in eligible.Keys) Limits[id] = new(units[id], searches[id]);
    }

    private static QuotaAmount Automatic(PluginConfiguration config, List<QuotaDay> history)
    {
        var saved = !string.IsNullOrWhiteSpace(config.SavedItems);
        if (!saved && !config.ShowTrending && !config.ShowCategories && string.IsNullOrWhiteSpace(config.WatchLaterPlaylist))
            return default;

        // Start with 20% until we have observed demand. A previously unused
        // bucket must be able to start again when new shared content is enabled.
        int Peak(Func<QuotaDay, int> value, int cap)
        {
            var peak = history.Count == 0 ? 0 : history.Max(value);
            return peak == 0 ? cap / 5 : Math.Min(cap, (peak * 6 + 4) / 5);
        }
        return new(Peak(d => d.Shared.Units, Total.Units),
            YouTubeChannel.UsesSharedSearch(config) ? Peak(d => d.Shared.Searches, Total.Searches) : 0);
    }

    // Allocate whole units with largest remainders. When users join or weights
    // change, first pin anyone already above their new share to actual spend.
    private static Dictionary<Guid, int> Divide(int budget, Dictionary<Guid, int> weights,
        Dictionary<Guid, QuotaAmount> used, Func<QuotaAmount, int> amount)
    {
        var result = used.ToDictionary(p => p.Key, p => amount(p.Value));
        foreach (var id in weights.Keys) result.TryAdd(id, 0);
        var remaining = weights.Where(p => p.Value > 0).ToDictionary(p => p.Key, p => (long)p.Value);
        budget -= result.Where(p => !remaining.ContainsKey(p.Key)).Sum(p => p.Value);
        var sum = remaining.Values.Sum();
        foreach (var pair in remaining.OrderByDescending(p => (decimal)result[p.Key] / p.Value).ToArray())
        {
            if (result[pair.Key] * sum <= budget * pair.Value) break;
            remaining.Remove(pair.Key);
            budget -= result[pair.Key];
            sum -= pair.Value;
        }
        if (sum == 0 || budget <= 0) return result;
        var extra = budget;
        foreach (var pair in remaining)
        {
            result[pair.Key] = (int)(budget * pair.Value / sum);
            extra -= result[pair.Key];
        }
        foreach (var pair in remaining.OrderByDescending(p => budget * p.Value % sum).ThenBy(p => p.Key).Take(extra))
            result[pair.Key]++;
        return result;
    }
}
