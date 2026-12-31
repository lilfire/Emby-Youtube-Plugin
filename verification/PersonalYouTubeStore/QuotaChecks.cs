using Emby.YouTubePlugin;

internal static class QuotaChecks
{
    internal static void Run(string root, Action<string, bool> check)
    {
        var today = new DateTime(2026, 12, 29);
        var a = new Guid(1, 0, 0, new byte[8]);
        var b = new Guid(2, 0, 0, new byte[8]);
        var c = new Guid(3, 0, 0, new byte[8]);
        var own = Guid.NewGuid();
        QuotaMember[] users = {
            new(a, "A", QuotaSource.ServerApiKey), new(b, "B", QuotaSource.ServerApiKey),
            new(c, "C", QuotaSource.ServerApiKey), new(own, "D", QuotaSource.PersonalApiKey)
        };
        var config = new PluginConfiguration { PersonalYouTubeEnabled = true, SavedItems = "news" };
        var state = new QuotaLedger { Date = today };
        QuotaAllocation Plan() => new(config, state, users);
        string? Attempt(Guid? id, QuotaAmount amount)
        {
            try { state.Charge(id, amount, Plan()); return null; }
            catch (PersonalYouTubeJobFailure ex) { return ex.Code; }
        }
        var plan = Plan();
        check("Cold start and deterministic equal shares", plan.Reserve == new QuotaAmount(2000, 20)
            && plan.Limits[a] == new QuotaAmount(2667, 27) && plan.Limits[c] == new QuotaAmount(2666, 26));
        check("Personal key has no server budget", !plan.Limits.ContainsKey(own) && Attempt(own, new(1, 0)) == "PersonalUnitLimit");
        foreach (var source in new[] { QuotaSource.PersonalOAuth, QuotaSource.ServerOAuth })
        {
            var withOAuth = new QuotaAllocation(config, state, users.Append(new QuotaMember(Guid.NewGuid(), "OAuth", source)));
            check(source + " leaves server key limits unchanged", withOAuth.Limits.Count == plan.Limits.Count &&
                plan.Limits.All(limit => withOAuth.Limits[limit.Key] == limit.Value));
        }
        config.ShowTrending = config.ShowCategories = false;
        config.SavedItems = "";
        check("No shared sources need no reserve", Plan().Reserve == default);
        config.SavedItems = "@handle";
        check("Uploads need no search budget", Plan().Reserve == new QuotaAmount(2000, 0));
        config.ChannelSortBy = "viewCount";
        check("Channel sorting can require search", Plan().Reserve.Searches == 20);
        config.SavedItems = "news";
        state.History.Add(new(today.AddDays(-7), new(850, 2)));
        state.History.Add(new(today.AddDays(-4), new(101, 5)));
        config.Quota.Weighted = true;
        config.Quota.Weights = new[] { new QuotaWeight { UserId = a, Weight = 2 } };
        plan = Plan();
        check("Separate peaks and weighted distribution match worked example",
            plan.Reserve == new QuotaAmount(1020, 6) && plan.Limits[a] == new QuotaAmount(4490, 47)
            && plan.Limits[b] == new QuotaAmount(2245, 24) && plan.Limits[c] == new QuotaAmount(2245, 23));
        check("User search cap blocks attempts before debit and leaves units available",
            Attempt(a, new(0, 47)) == null && Attempt(a, new(0, 1)) == "PersonalSearchLimit" &&
            Attempt(a, new(4490, 0)) == null && Attempt(a, new(1, 0)) == "PersonalUnitLimit");
        check("Shared tasks cannot consume protected personal shares",
            Attempt(null, new(1020, 6)) == null && Attempt(null, new(1, 0)) == "YouTubeQuotaExceeded");
        config.Quota.Weighted = false;
        plan = Plan();
        check("Rebalancing protects earlier spend", plan.Limits[a] == state.Used[a]
            && plan.Limits[b].Units == 2245 && plan.Limits[c].Units == 2245);
        users[1] = users[1] with { Deferred = true };
        check("Removing a personal key defers access", Attempt(b, new(0, 1)) == "QuotaStartsTomorrow");
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "quota.json");
        state.Save(path);
        state = QuotaLedger.Load(path, today);
        check("Restart preserves limits and totals", state.Today == new QuotaAmount(5510, 53)
            && state.TotalOtherUnits == 5510 && state.TotalSearchCalls == 53);
        var store = new PersonalYouTubeStore(Path.Combine(root, "profile"));
        store.Save(b, 0, Array.Empty<string>(), "synthetic-key", false);
        store.Save(b, 1, Array.Empty<string>(), null, true);
        store.Delete(b, 2);
        store.Save(b, 3, Array.Empty<string>(), null, false);
        check("Key cooldown survives profile deletion and recreation", store.Read(b).ServerQuotaFrom == QuotaTracker.NextResetUtc());
        users[1] = users[1] with { Deferred = false };
        state.Advance(today.AddDays(1));
        check("Reset retains lifetime usage and only the last seven days",
            state.Today == default && state.TotalOtherUnits == 5510 &&
            state.History.Count == 2 && Plan().Reserve == new QuotaAmount(1224, 8));
        config.Quota.ManualReserve = true;
        config.Quota.ReserveUnits = 100;
        config.Quota.ReserveSearches = 1;
        config.Quota.Weighted = true;
        config.Quota.Weights[0].Weight = 0;
        check("Manual reserve and zero weights", Plan().Limits[a] == default && Plan().Limits[b] == new QuotaAmount(4950, 50));
        config.Quota.ReserveSearches = 101;
        try { config.Quota.Validate(); check("Reject invalid reserve", false); }
        catch (ArgumentException) { check("Reject invalid reserve", true); }
        config.Quota.ReserveSearches = 1;
        File.Delete(path);
        state = QuotaLedger.Load(path, today);
        check("New ledger starts without any recorded consumption", state.Today == default && state.History.Count == 0);
        foreach (var invalid in new[] { "{}", "{\"schema\":999}", "{\"schema\":1,\"date\":\"2026-12-29\"}" })
        {
            File.WriteAllText(path, invalid);
            try { QuotaLedger.Load(path, today); check("Invalid ledger accepted", false); }
            catch (InvalidDataException) { check("Invalid ledger is rejected without rewriting it", File.ReadAllText(path) == invalid); }
        }
        state.Save(path);
        state = QuotaLedger.Load(path, today);
        check("Global budget cannot be exceeded", Attempt(null, new(100, 1)) == null && Attempt(b, new(4950, 50)) == null
            && Attempt(c, new(4950, 49)) == null && Attempt(c, new(1, 0)) == "YouTubeQuotaExceeded" &&
            Attempt(b, new(0, 1)) == "YouTubeQuotaExceeded" && state.Today == QuotaAllocation.Total);
        state.Advance(today.AddDays(8));
        config.PersonalYouTubeEnabled = false;
        check("Full budget when personal feature is disabled", Plan().Reserve == QuotaAllocation.Total);

        var serializer = new System.Xml.Serialization.XmlSerializer(typeof(PluginConfiguration));
        using var text = new StringWriter();
        serializer.Serialize(text, config);
        var restored = (PluginConfiguration)serializer.Deserialize(new StringReader(text.ToString()))!;
        check("Admin settings survive XML persistence", restored.Quota.Weighted && restored.Quota.ManualReserve
            && restored.Quota.Weights.Single().UserId == a && restored.Quota.Weights.Single().Weight == 0);

        QuotaTracker.Initialize(root, () => config);
        var accepted = 0;
        Parallel.For(0, 125, i =>
        {
            try { QuotaTracker.RecordCall("/search?"); Interlocked.Increment(ref accepted); }
            catch (PersonalYouTubeJobFailure ex) when (ex.Code == "YouTubeQuotaExceeded") { }
        });
        QuotaTracker.RecordCall("/videos?");
        QuotaTracker.Initialize(root, () => config);
        var stats = QuotaTracker.GetStats();
        check("Concurrent requests stop exactly at the cap and survive restart",
            accepted == 100 && stats.SearchCallsToday == 100 && stats.OtherUnitsToday == 1);
        File.WriteAllText(Path.Combine(root, "youtube-quota.json"), "invalid");
        QuotaTracker.Initialize(root, () => config);
        try { QuotaTracker.RecordCall("/videos?"); check("Unreadable state blocks sends", false); }
        catch (PersonalYouTubeJobFailure ex) { check("Unreadable state blocks sends", ex.Code == "QuotaUnavailable"); }
    }
}
