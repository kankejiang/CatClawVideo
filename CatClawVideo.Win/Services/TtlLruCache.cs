namespace CatClawVideo.Win.Services;

/// <summary>
/// 线程安全的定容 TTL + LRU 缓存：过期条目读取时剔除，超容量时先淘汰最久未使用的条目。
/// 取代各处「Dictionary + 满了就 Clear()」的缓存实现，避免并发读写损坏与整表抖动。
/// </summary>
public sealed class TtlLruCache<TKey, TValue> where TKey : notnull
{
    private sealed class Entry
    {
        public required TKey Key;
        public required TValue Value;
        public required long ExpiresAtMs;
        public LinkedListNode<Entry>? Node;
    }

    private readonly object _gate = new();
    private readonly Dictionary<TKey, Entry> _map;
    private readonly LinkedList<Entry> _lru = new();
    private readonly int _capacity;
    private readonly TimeSpan _ttl;

    public TtlLruCache(int capacity, TimeSpan ttl, IEqualityComparer<TKey>? comparer = null)
    {
        _capacity = Math.Max(1, capacity);
        _ttl = ttl;
        _map = new Dictionary<TKey, Entry>(comparer);
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                PurgeExpiredLocked();
                return _map.Count;
            }
        }
    }

    public bool TryGet(TKey key, out TValue value)
    {
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var entry))
            {
                if (Environment.TickCount64 <= entry.ExpiresAtMs)
                {
                    if (entry.Node is not null)
                    {
                        _lru.Remove(entry.Node);
                        _lru.AddFirst(entry.Node);
                    }
                    value = entry.Value;
                    return true;
                }
                RemoveLocked(entry);
            }
        }
        value = default!;
        return false;
    }

    public void Set(TKey key, TValue value)
    {
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                existing.Value = value;
                existing.ExpiresAtMs = Environment.TickCount64 + (long)_ttl.TotalMilliseconds;
                if (existing.Node is not null)
                {
                    _lru.Remove(existing.Node);
                    _lru.AddFirst(existing.Node);
                }
                return;
            }
            PurgeExpiredLocked();
            while (_map.Count >= _capacity && _lru.Last is { } oldest)
            {
                RemoveLocked(oldest.Value);
            }
            var entry = new Entry
            {
                Key = key,
                Value = value,
                ExpiresAtMs = Environment.TickCount64 + (long)_ttl.TotalMilliseconds,
            };
            entry.Node = _lru.AddFirst(entry);
            _map[key] = entry;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _map.Clear();
            _lru.Clear();
        }
    }

    private void PurgeExpiredLocked()
    {
        var now = Environment.TickCount64;
        var node = _lru.Last;
        while (node is not null)
        {
            var prev = node.Previous;
            if (node.Value.ExpiresAtMs < now)
            {
                RemoveLocked(node.Value);
            }
            node = prev;
        }
    }

    private void RemoveLocked(Entry entry)
    {
        if (entry.Node is not null)
        {
            _lru.Remove(entry.Node);
            entry.Node = null;
        }
        _map.Remove(entry.Key);
    }
}
