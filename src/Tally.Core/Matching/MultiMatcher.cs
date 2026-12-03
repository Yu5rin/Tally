using Tally.Core.Models;

namespace Tally.Core.Matching;

public sealed record MultiSource(Table Table, int KeyColumn, int ValueColumn);

public sealed class MultiRow
{
    public string Key { get; init; } = "";
    /// <summary>ソースごとの値。そのソースに無ければ null。</summary>
    public string?[] Values { get; init; } = Array.Empty<string?>();
    public bool AllPresent => Values.All(v => v != null);
    /// <summary>全ソースにあり、値がすべて同じ。</summary>
    public bool AllEqual => AllPresent && Values.Distinct().Count() == 1;
}

/// <summary>3つ以上の表を、キーで突き合わせる。キーの正規化は共通設定を使い、キーが重複する行は最初の1件を使い DuplicateKeys に記録する。</summary>
public static class MultiMatcher
{
    public static (List<MultiRow> Rows, List<string> DuplicateKeys) Match(IReadOnlyList<MultiSource> sources, NormalizeOptions? keyNormalize = null)
    {
        if (sources.Count < 2) throw new ArgumentException("2つ以上の表が必要です。");
        var norm = keyNormalize ?? new NormalizeOptions();
        var maps = new List<Dictionary<string, string>>(); var dups = new SortedSet<string>(StringComparer.Ordinal);
        var display = new Dictionary<string, string>();
        foreach (var s in sources)
        {
            var m = new Dictionary<string, string>();
            foreach (var row in s.Table.Rows)
            {
                var raw = s.KeyColumn < row.Length ? row[s.KeyColumn] : "";
                var k = Normalizer.Normalize(raw, norm);
                if (k == "") continue;
                if (m.ContainsKey(k)) { dups.Add(raw); continue; }
                m[k] = s.ValueColumn < row.Length ? row[s.ValueColumn] : "";
                display.TryAdd(k, raw);
            }
            maps.Add(m);
        }
        var keys = maps.SelectMany(m => m.Keys).Distinct().OrderBy(k => k, StringComparer.Ordinal);
        var rows = keys.Select(k => new MultiRow { Key = display[k], Values = maps.Select(m => m.TryGetValue(k, out var v) ? v : null).ToArray() }).ToList();
        return (rows, dups.ToList());
    }
}
