package android.util;

public class LruCache<K, V> {
    private final java.util.LinkedHashMap<K, V> map = new java.util.LinkedHashMap<>(16, 0.75f, true);
    private final int maxSize;

    public LruCache(int maxSize) { this.maxSize = Math.max(0, maxSize); }

    public final V get(K key) { synchronized (map) { return map.get(key); } }
    public final V put(K key, V value) { synchronized (map) { return map.put(key, value); } }
    public final V remove(K key) { synchronized (map) { return map.remove(key); } }
    public final void evictAll() { synchronized (map) { map.clear(); } }
    public final int size() { synchronized (map) { return map.size(); } }
    public final int maxSize() { return maxSize; }
    protected V create(K key) { return null; }
    protected void entryRemoved(boolean evicted, K key, V oldValue, V newValue) { }
}
