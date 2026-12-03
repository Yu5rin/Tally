using System.Globalization;
using Tally.Core.Models;

namespace Tally.Core.Matching;

/// <summary>キーで行を対応付け、5区分に判定する（Phase 1：完全一致）。</summary>
public static class TableMatcher
{
    public const int MaxKeyColumns = 5;

    public static MatchResult Match(Table a, Table b, MatchConfig cfg, CancellationToken ct = default)
    {
        Validate(cfg);
        var keysA = BuildKeys(a, cfg.KeyColsA, cfg.KeyNormalize, ct);
        var keysB = BuildKeys(b, cfg.KeyColsB, cfg.KeyNormalize, ct);

        var groupB = new Dictionary<string, List<int>>();
        for (var i = 0; i < keysB.Length; i++)
            if (keysB[i] != null) (groupB.TryGetValue(keysB[i]!, out var l) ? l : groupB[keysB[i]!] = new()).Add(i);
        var groupA = new Dictionary<string, List<int>>();
        for (var i = 0; i < keysA.Length; i++)
            if (keysA[i] != null) (groupA.TryGetValue(keysA[i]!, out var l) ? l : groupA[keysA[i]!] = new()).Add(i);

        var result = new MatchResult();
        var usedB = new HashSet<int>();

        for (var i = 0; i < a.Rows.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var key = keysA[i];
            if (key == null)
            {
                result.Rows.Add(new RowResult { Verdict = Verdict.NeedsReview, RowA = i, Key = "", Reason = "キーが空欄（A）" });
                continue;
            }
            var display = DisplayKey(a, cfg.KeyColsA, i);
            var hasB = groupB.TryGetValue(key, out var bRows);
            var aRows = groupA[key];
            if (aRows.Count > 1 || (hasB && bRows!.Count > 1))
            {
                // キー重複は自動で確定せず、すべて要確認に回す
                result.Rows.Add(new RowResult
                {
                    Verdict = Verdict.NeedsReview, Key = display, RowA = i,
                    Reason = $"キー重複（A:{aRows.Count}件、B:{(hasB ? bRows!.Count : 0)}件）",
                });
                continue;
            }
            if (!hasB)
            {
                result.Rows.Add(new RowResult { Verdict = Verdict.AOnly, Key = display, RowA = i });
                continue;
            }
            var bi = bRows![0];
            usedB.Add(bi);
            var diffs = ComparePairs(a, b, i, bi, cfg.Pairs);
            result.Rows.Add(new RowResult
            {
                Verdict = diffs.Count == 0 ? Verdict.Match : Verdict.Diff,
                Key = display, RowA = i, RowB = bi, DiffPairs = diffs,
            });
        }

        for (var j = 0; j < b.Rows.Count; j++)
        {
            ct.ThrowIfCancellationRequested();
            if (usedB.Contains(j)) continue;
            if (keysB[j] == null)
            {
                result.Rows.Add(new RowResult { Verdict = Verdict.NeedsReview, RowB = j, Reason = "キーが空欄（B）" });
                continue;
            }
            var dupB = groupB[keysB[j]!].Count;
            var dupA = groupA.TryGetValue(keysB[j]!, out var ga) ? ga.Count : 0;
            // 重複キーのB行は、Aに相手がいても全行を要確認として出す（見落とし防止）
            result.Rows.Add(dupB > 1 || dupA > 1
                ? new RowResult { Verdict = Verdict.NeedsReview, Key = DisplayKey(b, cfg.KeyColsB, j), RowB = j, Reason = $"キー重複（A:{dupA}件、B:{dupB}件）" }
                : new RowResult { Verdict = Verdict.BOnly, Key = DisplayKey(b, cfg.KeyColsB, j), RowB = j });
        }
        return result;
    }

    private static void Validate(MatchConfig cfg)
    {
        if (cfg.KeyColsA.Count is < 1 or > MaxKeyColumns || cfg.KeyColsB.Count is < 1 or > MaxKeyColumns)
            throw new ArgumentException($"キーは1〜{MaxKeyColumns}列で指定してください。");
        if (cfg.KeyColsA.Count != cfg.KeyColsB.Count)
            throw new ArgumentException("AとBのキー列数をそろえてください。");
    }

    /// <summary>複合キーを連結した比較用キー。全列が空欄ならnull。</summary>
    private static string?[] BuildKeys(Table t, List<int> cols, NormalizeOptions norm, CancellationToken ct)
    {
        var keys = new string?[t.Rows.Count];
        for (var i = 0; i < keys.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var parts = cols.Select(c => Normalizer.Normalize(t.Cell(i, c), norm)).ToArray();
            keys[i] = parts.All(p => p.Length == 0) ? null : string.Join("\u001F", parts);
        }
        return keys;
    }

    private static string DisplayKey(Table t, List<int> cols, int row) =>
        string.Join(" / ", cols.Select(c => t.Cell(row, c)));

    private static List<int> ComparePairs(Table a, Table b, int ra, int rb, List<ColumnPair> pairs)
    {
        var diffs = new List<int>();
        for (var p = 0; p < pairs.Count; p++)
            if (!AreEqual(a.Cell(ra, pairs[p].ColA), b.Cell(rb, pairs[p].ColB), pairs[p])) diffs.Add(p);
        return diffs;
    }

    public static bool AreEqual(string rawA, string rawB, ColumnPair p)
    {
        if (p.SkipIfAEmpty && string.IsNullOrWhiteSpace(rawA)) return true;
        var na = Normalizer.Normalize(rawA, p.Normalize);
        var nb = Normalizer.Normalize(rawB, p.Normalize);
        if (na == nb) return true;
        switch (p.Method)
        {
            case CompareMethod.Number:
                if (TryNum(na, out var x) && TryNum(nb, out var y))
                {
                    var d = Math.Abs(x - y);
                    if (d <= p.AbsTolerance) return true;
                    return p.RelTolerancePercent > 0 && x != 0 && d / Math.Abs(x) * 100 <= p.RelTolerancePercent;
                }
                return false;
            case CompareMethod.Date:
                if (Normalizer.TryParseDate(na, out var da) && Normalizer.TryParseDate(nb, out var db))
                    return Math.Abs((da - db).TotalDays) <= p.DayTolerance;
                return false;
            default:
                return false;
        }
    }

    private static bool TryNum(string s, out decimal v) =>
        decimal.TryParse(s.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
}
