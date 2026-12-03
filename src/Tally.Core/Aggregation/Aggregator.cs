using System.Globalization;
using Tally.Core.KeyProcessing;
using Tally.Core.Matching;
using Tally.Core.Models;

namespace Tally.Core.Aggregation;

public enum AggregateFunc { Sum, Count, Max, Min, Average }

public sealed class AggregateColumn
{
    public int Column { get; set; }
    public AggregateFunc Func { get; set; } = AggregateFunc.Sum;
}

public sealed class AggregateSpec
{
    /// <summary>グループ化のキー列（加工ステップ付き）。</summary>
    public List<int> KeyColumns { get; set; } = new();
    public Dictionary<int, List<KeyStep>> KeySteps { get; set; } = new();
    public NormalizeOptions KeyNormalize { get; set; } = new();
    public List<AggregateColumn> Values { get; set; } = new();
}

/// <summary>キーでグループ化し、合計・件数・最大・最小・平均を出した表を作る。明細と合計の照合に使う。</summary>
public static class Aggregator
{
    /// <summary>
    /// 集計表を返す。列は「キー列（元の見出し）＋集計列」で、キー列の値はグループ内の先頭行の元の値。
    /// 集計列の見出しは元の見出しのままにして、相手側の列と同名でペア化できるようにする。
    /// </summary>
    public static Table Aggregate(Table t, AggregateSpec spec)
    {
        var groups = new Dictionary<string, List<int>>();
        var order = new List<string>();
        for (var i = 0; i < t.Rows.Count; i++)
        {
            var parts = spec.KeyColumns.Select(c => Normalizer.Normalize(KeyProcessor.Apply(t, i, c, spec.KeySteps.GetValueOrDefault(c)), spec.KeyNormalize));
            var key = string.Join("\u001F", parts);
            if (!groups.TryGetValue(key, out var list)) { groups[key] = list = new(); order.Add(key); }
            list.Add(i);
        }

        var headers = spec.KeyColumns.Select(c => t.Headers[c]).Concat(spec.Values.Select(v => t.Headers[v.Column])).ToList();
        var rows = new List<string[]>();
        foreach (var key in order)
        {
            var idx = groups[key];
            var row = new List<string>();
            foreach (var c in spec.KeyColumns) row.Add(t.Cell(idx[0], c));
            foreach (var v in spec.Values) row.Add(Compute(t, idx, v));
            rows.Add(row.ToArray());
        }
        return new Table(t.Name, headers, rows);
    }

    private static string Compute(Table t, List<int> rows, AggregateColumn v)
    {
        if (v.Func == AggregateFunc.Count) return rows.Count.ToString(CultureInfo.InvariantCulture);
        var nums = new List<decimal>();
        foreach (var r in rows)
            if (TryNum(t.Cell(r, v.Column), out var d)) nums.Add(d);
        if (nums.Count == 0) return "";
        var result = v.Func switch
        {
            AggregateFunc.Sum => nums.Sum(),
            AggregateFunc.Max => nums.Max(),
            AggregateFunc.Min => nums.Min(),
            _ => nums.Sum() / nums.Count,
        };
        return Fmt(result);
    }

    internal static bool TryNum(string s, out decimal d) =>
        decimal.TryParse(Normalizer.Normalize(s, new NormalizeOptions()), NumberStyles.Float, CultureInfo.InvariantCulture, out d);

    private static string Fmt(decimal d) => (d / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);
}
