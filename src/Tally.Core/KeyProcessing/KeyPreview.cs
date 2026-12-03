using Tally.Core.Models;

namespace Tally.Core.KeyProcessing;

/// <summary>キー加工の適用とプレビュー（先頭20行の「元の値 → 加工後の値」）。</summary>
public static class KeyProcessor
{
    public static string Apply(Table t, int row, int col, IReadOnlyList<KeyStep>? steps)
    {
        var v = t.Cell(row, col);
        if (steps == null || steps.Count == 0) return v;
        string Cell(int c) => t.Cell(row, c);
        foreach (var s in steps) v = s.Apply(v, Cell);
        return v;
    }

    public static IReadOnlyList<(string Original, string Processed)> Preview(Table t, int col, IReadOnlyList<KeyStep>? steps, int rows = 20)
    {
        var list = new List<(string, string)>();
        for (var i = 0; i < Math.Min(rows, t.Rows.Count); i++)
        {
            string processed;
            try { processed = Apply(t, i, col, steps); }
            catch (Exception ex) { processed = "(エラー: " + ex.Message + ")"; }
            list.Add((t.Cell(i, col), processed));
        }
        return list;
    }
}
