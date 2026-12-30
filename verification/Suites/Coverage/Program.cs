using Emby.YouTubePlugin;

// Compile only the production coverage class. Independent of Emby and its SDK.
var people = Enumerable.Range(1, 63_700).Select(i => (long)i).ToHashSet();
long[] explicitIds = [100_001, 100_002];
long[] all = [.. explicitIds, .. people];
var checks = 0;
void Check(bool result, string scenario)
{
    if (!result) throw new InvalidOperationException(scenario);
    checks++;
}

var query = new PersonalYouTubeQueryCoverage(explicitIds, people);
Check(!query.Covers([]), "No recorded query");
query.RecordWithType(explicitIds, people);
Check(query.Covers(all), "Explicit IDs plus every person");
Check(!query.Covers([100_003]), "New revocation outside the excluded type");
query.Record(all);
Check(query.Covers(all), "Second query excluded the same people by ID");
query.Record(explicitIds);
Check(!query.Covers([]), "One source omitted the type filter");
query.RecordWithType(explicitIds, people);
Check(!query.Covers(all), "A later complete query cannot repair incomplete coverage");

var different = new PersonalYouTubeQueryCoverage(explicitIds, people);
different.RecordWithType(explicitIds, new HashSet<long>(people));
Check(!different.Covers([]), "Different inventory cannot attest to this source revision");
var partial = new PersonalYouTubeQueryCoverage(explicitIds, people);
partial.RecordWithType([100_001], people);
Check(!partial.Covers([]), "Type filtering cannot substitute for an unrelated ID");
var concurrent = new PersonalYouTubeQueryCoverage(explicitIds, people);
Parallel.For(0, 15, _ => concurrent.RecordWithType(explicitIds, people));
Check(concurrent.Covers(all), "Concurrent typed queries");
Parallel.For(0, 15, i => concurrent.RecordWithType(explicitIds, i == 7 ? null : people));
Check(!concurrent.Covers([]), "One incomplete concurrent query");

long Allocated(bool typed)
{
    var start = GC.GetAllocatedBytesForCurrentThread();
    for (var i = 0; i < 15; i++)
    {
        var coverage = typed ? new PersonalYouTubeQueryCoverage(explicitIds, people)
            : new PersonalYouTubeQueryCoverage(all);
        if (typed) coverage.RecordWithType(explicitIds, people);
        else coverage.Record(all);
        if (!coverage.Covers([1, 63_700, 100_001])) throw new InvalidOperationException("Coverage mismatch");
    }
    return GC.GetAllocatedBytesForCurrentThread() - start;
}

Allocated(true);
Allocated(false);
var compact = Allocated(true);
var expanded = Allocated(false);
Check(compact < expanded / 10, "Large index copied per request");
Console.WriteLine($"Passed {checks} checks. Coverage allocations for 15 queries in bytes: IDs={expanded}, type={compact}.");
