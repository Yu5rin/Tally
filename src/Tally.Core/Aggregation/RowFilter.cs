using Tally.Core.Matching;
using Tally.Core.Models;

namespace Tally.Core.Aggregation;

public enum FilterOp { Equals, NotEquals, Contains, NotEmpty, DateFrom, DateTo }

/// <summary>照合前の行の絞り込み条件。複数指定はすべて満たす行だけを残す。</summary>
public sealed class RowFilter
{
    public int Column { get; set; }
    public FilterOp Op { get; set; }
    public string Value { get; set; } = "";

    public bool Accepts(string cell)
    {
        var n = new NormalizeOptions();
        var v = Normalizer.Normalize(cell, n);
        var x = Normalizer.Normalize(Value, n);
        switch (Op)
        {
            case FilterOp.Equals: return v == x;
            case FilterOp.NotEquals: return v != x;
            case FilterOp.Contains: return v.Contains(x, StringComparison.Ordinal);
            case FilterOp.NotEmpty: return v.Length > 0;
            case FilterOp.DateFrom:
                return Normalizer.TryParseDate(v, out var d1) && Normalizer.TryParseDate(x, out var f) && d1 >= f;
            case FilterOp.DateTo:
                return Normalizer.TryParseDate(v, out var d2) && Normalizer.TryParseDate(x, out var t) && d2 <= t;
            default: return true;
        }
    }

    public static Table Apply(Table t, IReadOnlyList<RowFilter> filters)
    {
        if (filters.Count == 0) return t;
        var rows = new List<string[]>();
        var numbers = new List<int>();
        for (var i = 0; i < t.Rows.Count; i++)
        {
            if (!filters.All(f => f.Accepts(t.Cell(i, f.Column)))) continue;
            rows.Add(t.Rows[i]);
            if (i < t.SourceRowNumbers.Count) numbers.Add(t.SourceRowNumbers[i]);
        }
        return new Table(t.Name, t.Headers, rows)
        {
            SourcePath = t.SourcePath, SheetName = t.SheetName, HeaderRowNumber = t.HeaderRowNumber,
            SourceRowNumbers = numbers.Count == rows.Count ? numbers : Array.Empty<int>(),
        };
    }
}
