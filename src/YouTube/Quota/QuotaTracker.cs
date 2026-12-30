using System.Diagnostics;

namespace Emby.YouTubePlugin
{
    public sealed class PersonalQuotaView
    {
        public int UsedUnits { get; set; }
        public int UnitLimit { get; set; }
        public int UsedSearches { get; set; }
        public int SearchLimit { get; set; }
        public bool Deferred { get; set; }
        public long ResetSeconds { get; set; }
    }

    internal static class QuotaTracker
    {
        internal const int SearchDailyLimit = 100;
        internal const int OtherDailyLimit = 10_000;
        private const string StateFile = "youtube-quota.json";
        private static readonly object StateLock = new();
        private static QuotaLedger? _state;
        private static PersonalYouTubeJobs? _jobs;
        private static Dictionary<Guid, QuotaMember>? _members;

        internal readonly record struct QuotaStats(
            long SearchCallsToday,
            long SearchCallLimit,
            long OtherUnitsToday,
            long OtherUnitLimit,
            long TotalSearchCalls,
            long TotalOtherUnits,
            DateTime QuotaDate,
            TimeSpan UntilReset);

        // YouTube resets quota at midnight Pacific Time.
        private static readonly (TimeZoneInfo Zone, bool Fallback) PacificTimeInfo = ResolvePacific();
        private static readonly TimeZoneInfo PacificTime = PacificTimeInfo.Zone;
        private static readonly bool PacificFallback = PacificTimeInfo.Fallback;

        private static string? _directory;
        private static Func<PluginConfiguration>? _options;
        private static string FilePath() => Path.Combine(_directory ?? throw new IOException(), StateFile);

        internal static void Initialize(string directory, Func<PluginConfiguration> options)
        {
            lock (StateLock)
            {
                _directory = directory;
                _options = options;
                _state = null;
                _jobs = null;
                _members = null;
            }
        }

        private static QuotaLedger State()
        {
            var day = CurrentQuotaDay();
            if (_state == null)
            {
                var path = FilePath();
                var legacy = Path.Combine(_directory!, "youtube-cache", StateFile);
                if (!File.Exists(path) && File.Exists(legacy)) File.Move(legacy, path);
                _state = QuotaLedger.Load(path, day);
                _members = null;
            }
            if (_state.Date != day)
            {
                _state.Advance(day);
                _members = null;
            }
            return _state;
        }

        private static void Persist(QuotaLedger state)
        {
            try { state.Save(FilePath()); }
            catch { _state = null; throw; }
        }

        internal static void RefreshMembers()
        {
            lock (StateLock) _members = null;
        }

        private static Dictionary<Guid, QuotaMember> Members(QuotaLedger state)
        {
            var jobs = PersonalYouTubeJobs.Current;
            if (_members == null || jobs != _jobs)
            {
                _members = jobs?.QuotaMembers(state.Used.Keys) ?? new();
                _jobs = jobs;
            }
            return _members;
        }

        internal static QuotaAmount Classify(string url) =>
            string.IsNullOrEmpty(url) ? default :
            url.Contains("/search?", StringComparison.Ordinal) ? new(0, 1) :
                new(url.Contains("/captions?", StringComparison.Ordinal) ? 50 : 1, 0);

        public static void RecordCall(string url, Guid? owner = null)
        {
            var cost = Classify(url);
            lock (StateLock)
            {
                try
                {
                    var config = _options?.Invoke() ?? throw new IOException();
                    var state = State();
                    var members = Members(state);
                    QuotaMember? first = null;
                    if (owner is Guid id)
                    {
                        if (!config.PersonalYouTubeAlphaEnabled || _jobs?.QuotaUser(id) is not { } name)
                            throw new PersonalYouTubeJobFailure("QuotaUnavailable");
                        if (!members.ContainsKey(id)) first = new(id, name, false);
                    }
                    var allocation = new QuotaAllocation(config, state,
                        first == null ? members.Values : members.Values.Append(first));
                    state.Charge(owner, cost, allocation);
                    Persist(state);
                    if (first != null) members[first.Id] = first;
                }
                catch (PersonalYouTubeJobFailure) { throw; }
                catch (Exception)
                {
                    // Never send an unmetered request if admission or persistence failed.
                    throw new PersonalYouTubeJobFailure("QuotaUnavailable");
                }
            }
        }

        private static PersonalQuotaView View(QuotaLedger state, QuotaAllocation allocation, Guid id)
        {
            var used = state.Used.GetValueOrDefault(id);
            var limit = allocation.Limits.GetValueOrDefault(id);
            return new() {
                UsedUnits = used.Units, UnitLimit = limit.Units,
                UsedSearches = used.Searches, SearchLimit = limit.Searches,
                Deferred = allocation.Deferred.Contains(id),
                ResetSeconds = (long)(NextResetUtc() - DateTimeOffset.UtcNow).TotalSeconds
            };
        }

        internal static PersonalQuotaView? ForOwner(Guid id)
        {
            lock (StateLock)
            {
                if (_options?.Invoke() is not { PersonalYouTubeAlphaEnabled: true } config ||
                    PersonalYouTubeJobs.Current?.HasServerApiKey != true) return null;
                var state = State();
                var members = Members(state);
                if (!members.TryGetValue(id, out var member) || member.OwnKey) return null;
                return View(state, new(config, state, members.Values), id);
            }
        }

        internal static object AdminView()
        {
            lock (StateLock)
            {
                var config = _options?.Invoke() ?? throw new IOException();
                var state = State();
                var members = Members(state);
                var allocation = new QuotaAllocation(config, state, members.Values);
                var today = state.Today;
                return new {
                    Usage = new {
                        QuotaOtherUnitsToday = today.Units, QuotaOtherDailyLimit = OtherDailyLimit,
                        QuotaSearchCallsToday = today.Searches, QuotaSearchDailyLimit = SearchDailyLimit,
                        QuotaTotalOtherUnits = state.TotalOtherUnits, QuotaTotalSearchCalls = state.TotalSearchCalls,
                        QuotaResetSeconds = Math.Max(0, (long)(NextResetUtc() - DateTimeOffset.UtcNow).TotalSeconds)
                    },
                    Server = state.Shared, allocation.Reserve, state.Unattributed,
                    Days = state.History.Count, Settings = config.Quota,
                    Members = members.Values.OrderBy(m => m.Name).Select(m => new {
                        m.Id, m.Name, m.OwnKey, Usage = View(state, allocation, m.Id)
                    }).ToArray()
                };
            }
        }

        public static QuotaStats GetStats()
        {
            lock (StateLock)
            {
                var until = NextResetUtc() - DateTimeOffset.UtcNow;
                try
                {
                    var state = State();
                    var today = state.Today;
                    return new(today.Searches, SearchDailyLimit, today.Units, OtherDailyLimit,
                        state.TotalSearchCalls, state.TotalOtherUnits, state.Date, until);
                }
                catch (Exception)
                {
                    // Keep Emby's configuration page accessible even with an unreadable ledger.
                    return new(0, SearchDailyLimit, 0, OtherDailyLimit, 0, 0, CurrentQuotaDay(), until);
                }
            }
        }

        public static string FormatStatus()
        {
            var stats = GetStats();
            var searchPct = Percentage(stats.SearchCallsToday, stats.SearchCallLimit);
            var otherPct = Percentage(stats.OtherUnitsToday, stats.OtherUnitLimit);
            var resetIn = stats.UntilReset.TotalHours >= 1
                ? $"{(int)stats.UntilReset.TotalHours}h {stats.UntilReset.Minutes}m"
                : $"{stats.UntilReset.Minutes}m";
            var tzNote = PacificFallback
                ? " (tzdata missing; UTC-8 approximation)"
                : " (midnight Pacific Time)";

            return
                $"Search: {stats.SearchCallsToday:N0} / {stats.SearchCallLimit:N0} calls ({searchPct:F1}%) {BuildBar(searchPct)}\n" +
                $"Other API: {stats.OtherUnitsToday:N0} / {stats.OtherUnitLimit:N0} units ({otherPct:F1}%) {BuildBar(otherPct)}\n" +
                $"Reset in: {resetIn}{tzNote}";
        }

        private static double Percentage(long used, long limit) =>
            limit > 0 ? used * 100.0 / limit : 0;

        private static string BuildBar(double pct)
        {
            const int width = 20;
            var filled = (int)Math.Clamp(Math.Round(pct / 100.0 * width), 0, width);
            return "[" + new string('█', filled) + new string('░', width - filled) + "]";
        }

        internal static DateTimeOffset NextResetUtc() =>
            TimeZoneInfo.ConvertTimeToUtc(CurrentQuotaDay().AddDays(1), PacificTime);

        internal static DateTime CurrentQuotaDay()
        {
            var ptNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, PacificTime);
            return ptNow.Date;
        }

        private static (TimeZoneInfo Zone, bool Fallback) ResolvePacific()
        {
            var zone = TryFindTimeZone("America/Los_Angeles")
                ?? TryFindTimeZone("Pacific Standard Time");
            if (zone != null)
                return (zone, false);

            return (
                TimeZoneInfo.CreateCustomTimeZone(
                    "Pacific-Approx",
                    TimeSpan.FromHours(-8),
                    "Pacific (approx)",
                    "Pacific (approx)"),
                true);
        }

        private static TimeZoneInfo? TryFindTimeZone(string id)
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { return null; }
            catch (InvalidTimeZoneException ex)
            {
                Debug.WriteLine($"[QuotaTracker] Invalid time zone '{id}': {ex.Message}");
                return null;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[QuotaTracker] Time zone lookup failed for '{id}': {ex.Message}");
                return null;
            }
        }

    }
}
