#if NETFRAMEWORK || NETSTANDARD2_0
// These targets lack a few BCL members the code uses. Compiler-level features
// (init, required, ranges, ModuleInitializer, ...) come from PolySharp instead.
namespace SeleniumTraceViewer;

internal static class Polyfills
{
    public static TValue? GetValueOrDefault<TKey, TValue>(this Dictionary<TKey, TValue> dictionary, TKey key) where TKey : notnull
        => dictionary.TryGetValue(key, out var value) ? value : default;

    public static bool Remove<TKey, TValue>(this Dictionary<TKey, TValue> dictionary, TKey key, out TValue value) where TKey : notnull
    {
        if (!dictionary.TryGetValue(key, out value!)) return false;
        dictionary.Remove(key);
        return true;
    }
}
#endif
