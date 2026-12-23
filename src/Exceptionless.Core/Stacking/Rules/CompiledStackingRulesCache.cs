using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace Exceptionless.Core.Stacking.Rules;

/// <summary>
/// The compiled rules for each project's rules, platform and turned-off set, shared by every project. When it's full,
/// the least recently used quarter is evicted, so the rules busy projects use stay compiled.
/// </summary>
/// <remarks>
/// Projects without rules of their own all share <see cref="ProjectStackingRules.Empty"/>, so entries are keyed by the
/// turned-off set too; a cache per rules instance would keep evicting the busiest entries.
/// </remarks>
internal sealed class CompiledStackingRulesCache
{
    public const int DefaultCapacity = 2_048;

    private readonly ConcurrentDictionary<Key, Entry> _entries = new();
    private readonly Lock _evictLock = new();
    private readonly int _capacity;
    private long _clock;

    public CompiledStackingRulesCache(int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 4);
        _capacity = capacity;
    }

    public int Count => _entries.Count;

    public CompiledStackingRules GetOrAdd(ProjectStackingRules rules, ProjectStackingRules namespaceRules, string platform, string disabledKey, Func<CompiledStackingRules> create)
    {
        var key = new Key(rules, namespaceRules, platform, disabledKey);
        long now = Interlocked.Increment(ref _clock);
        if (_entries.TryGetValue(key, out var entry))
        {
            Volatile.Write(ref entry.LastUsed, now);
            return entry.Rules;
        }

        if (_entries.Count >= _capacity)
            Evict();

        return _entries.GetOrAdd(key, static (_, state) => new Entry(state.create(), state.now), (create, now)).Rules;
    }

    private void Evict()
    {
        lock (_evictLock)
        {
            if (_entries.Count < _capacity)
                return;

            // A snapshot: sorting the live dictionary throws when another thread adds to it.
            foreach (var (key, _) in _entries.ToArray().OrderBy(e => Volatile.Read(ref e.Value.LastUsed)).Take(_capacity / 4).ToList())
                _entries.TryRemove(key, out _);
        }
    }

    /// <summary>Rules compare by instance: each distinct rules text is parsed into one cached instance.</summary>
    private readonly record struct Key(ProjectStackingRules Rules, ProjectStackingRules NamespaceRules, string Platform, string DisabledKey)
    {
        public bool Equals(Key other)
            => ReferenceEquals(Rules, other.Rules) && ReferenceEquals(NamespaceRules, other.NamespaceRules)
                && String.Equals(Platform, other.Platform, StringComparison.Ordinal) && String.Equals(DisabledKey, other.DisabledKey, StringComparison.Ordinal);

        public override int GetHashCode()
            => HashCode.Combine(RuntimeHelpers.GetHashCode(Rules), RuntimeHelpers.GetHashCode(NamespaceRules), Platform, DisabledKey);
    }

    private sealed class Entry(CompiledStackingRules rules, long lastUsed)
    {
        public readonly CompiledStackingRules Rules = rules;
        public long LastUsed = lastUsed;
    }
}
