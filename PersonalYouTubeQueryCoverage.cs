namespace Emby.YouTubePlugin;

// A late denial is safe only if every native query already excluded that ID.
internal sealed class PersonalYouTubeQueryCoverage
{
    private readonly object _gate = new();
    private readonly HashSet<long> _initial;
    private HashSet<long>? _everyQuery;
    internal PersonalYouTubeQueryCoverage(IEnumerable<long> initial) => _initial = new(initial);
    // An immutable, version-bound set can be covered by one type
    // exclusion. An untyped source still has to prove every individual ID.
    private readonly IReadOnlySet<long>? _requiredType;
    private bool _missingType;
    internal PersonalYouTubeQueryCoverage(IEnumerable<long> initial, IReadOnlySet<long> requiredType)
        : this(initial) => _requiredType = requiredType;
    internal void Record(IEnumerable<long> exclusions) => RecordWithType(exclusions, null);
    internal void RecordWithType(IEnumerable<long> exclusions, IReadOnlySet<long>? excludedType)
    {
        var snapshot = exclusions.ToHashSet();
        lock (_gate)
        {
            if (_requiredType != null && !ReferenceEquals(_requiredType, excludedType)
                && !_requiredType.IsSubsetOf(snapshot)) _missingType = true;
            if (_everyQuery == null) _everyQuery = snapshot;
            else _everyQuery.IntersectWith(snapshot);
        }
    }
    internal bool Covers(IEnumerable<long> denied)
    {
        // An inventory is not proof that an actual result source was filtered.
        lock (_gate) return !_missingType && _everyQuery != null
            && _initial.Concat(denied).All(id => _everyQuery.Contains(id) || _requiredType?.Contains(id) == true);
    }
}
