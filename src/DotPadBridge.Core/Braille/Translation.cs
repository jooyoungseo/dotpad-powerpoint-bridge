using System.Text.RegularExpressions;

namespace DotPadBridge.Core.Braille;

/// <summary>
/// Text-to-braille translation. Implementations return STANDARD-order cells and must be
/// safe to call from the engine thread (the Windows implementation marshals to the native
/// worker thread, where liblouis and the SDK are serialized).
/// </summary>
public interface IBrailleTranslator
{
    /// <summary>Identifies the engine/table configuration so caches never mix results.</summary>
    string ConfigurationKey(BrailleTableId table, KoreanEngine koreanEngine);

    byte[] Translate(BrailleTableId table, KoreanEngine koreanEngine, string normalizedText);
}

/// <summary>Whitespace normalization identical to jy-a11y transport.js (\s+ → one space, trim).</summary>
public static partial class TextNormalization
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    public static string Normalize(string text) => Whitespace().Replace(text, " ").Trim();

    /// <summary>True if the text contains Hangul (syllables, jamo or compatibility jamo).</summary>
    public static bool ContainsHangul(string text)
    {
        foreach (char c in text)
        {
            int u = c;
            bool hangul = (u >= 0xAC00 && u <= 0xD7A3)   // syllables
                       || (u >= 0x1100 && u <= 0x11FF)   // jamo
                       || (u >= 0x3130 && u <= 0x318F)   // compatibility jamo
                       || (u >= 0xA960 && u <= 0xA97F)   // jamo extended-A
                       || (u >= 0xD7B0 && u <= 0xD7FF);  // jamo extended-B
            if (hangul)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Bounded LRU cache in front of a translator. Keys include the translator's configuration
/// key, so a table or engine change can never return an older table's cells.
/// </summary>
public sealed class CachingTranslator : IBrailleTranslator
{
    private readonly IBrailleTranslator _inner;
    private readonly int _capacity;
    private readonly Dictionary<string, LinkedListNode<(string Key, byte[] Cells)>> _map = [];
    private readonly LinkedList<(string Key, byte[] Cells)> _order = new();
    private readonly object _lock = new();

    public CachingTranslator(IBrailleTranslator inner, int capacity = 1024)
    {
        _inner = inner;
        _capacity = capacity;
    }

    public int Hits { get; private set; }

    public int Misses { get; private set; }

    public string ConfigurationKey(BrailleTableId table, KoreanEngine koreanEngine) => _inner.ConfigurationKey(table, koreanEngine);

    public byte[] Translate(BrailleTableId table, KoreanEngine koreanEngine, string normalizedText)
    {
        if (normalizedText.Length == 0)
        {
            return [];
        }

        string key = _inner.ConfigurationKey(table, koreanEngine) + "\u0000" + normalizedText;
        lock (_lock)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _order.Remove(node);
                _order.AddFirst(node);
                Hits++;
                return node.Value.Cells;
            }
        }

        byte[] cells = _inner.Translate(table, koreanEngine, normalizedText);
        lock (_lock)
        {
            Misses++;
            if (!_map.ContainsKey(key))
            {
                var node = _order.AddFirst((key, cells));
                _map[key] = node;
                while (_map.Count > _capacity)
                {
                    var last = _order.Last!;
                    _order.RemoveLast();
                    _map.Remove(last.Value.Key);
                }
            }
        }

        return cells;
    }
}
