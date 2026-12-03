using System.Globalization;
using Tally.Core.KeyProcessing;
using Tally.Core.Models;

namespace Tally.Core.Matching;

/// <summary>キーで行を対応付け、5区分に判定する（Phase 1：完全一致）。</summary>
public static class TableMatcher
{
    public const int MaxKeyColumns = 5;

    /// <param name="progress">A の行を処理した割合（0〜100）。おおむね全体の9割までを、A の行ごとの判定の進み具合で知らせ、終わったら 100 を知らせる。</param>
    public static MatchResult Match(Table a, Table b, MatchConfig cfg, CancellationToken ct = default, IProgress<int>? progress = null)
    {
        Validate(cfg);
        var keysA = BuildKeys(a, cfg.KeyColsA, cfg.KeyStepsA, cfg.KeyNormalize, ct);
        var keysB = BuildKeys(b, cfg.KeyColsB, cfg.KeyStepsB, cfg.KeyNormalize, ct);

        var forcedPre = ResolveManual(a, b, cfg);
        var forcedBRows = new HashSet<int>(forcedPre.Values);
        var groupB = new Dictionary<string, List<int>>();
        for (var i = 0; i < keysB.Length; i++)
            if (keysB[i] != null && !forcedBRows.Contains(i)) (groupB.TryGetValue(keysB[i]!, out var l) ? l : groupB[keysB[i]!] = new()).Add(i);
        var groupA = new Dictionary<string, List<int>>();
        for (var i = 0; i < keysA.Length; i++)
            if (keysA[i] != null && !forcedPre.ContainsKey(i)) (groupA.TryGetValue(keysA[i]!, out var l) ? l : groupA[keysA[i]!] = new()).Add(i);

        var result = new MatchResult();
        var usedB = new HashSet<int>();
        var forced = forcedPre;
        foreach (var fj in forced.Values) usedB.Add(fj);

        var step = Math.Max(1, a.Rows.Count / 100);
        for (var i = 0; i < a.Rows.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (progress != null && i % step == 0) progress.Report((int)(90L * i / Math.Max(1, a.Rows.Count)));
            if (forced.TryGetValue(i, out var forcedB))
            {
                var fd = ComparePairs(a, b, i, forcedB, cfg.Pairs);
                result.Rows.Add(new RowResult
                {
                    Verdict = fd.Count == 0 ? Verdict.Match : Verdict.Diff, Key = DisplayKey(a, cfg.KeyColsA, i),
                    RowA = i, RowB = forcedB, DiffPairs = fd, Reason = "手動対応",
                });
                continue;
            }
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

        var reviewB = new Dictionary<int, string>();
        if (cfg.KeyMode != KeyMatchMode.Exact)
            ResolvePartial(a, b, cfg, keysA, keysB, groupA, usedB, result, reviewB, ct);

        for (var j = 0; j < b.Rows.Count; j++)
        {
            ct.ThrowIfCancellationRequested();
            if (usedB.Contains(j)) continue;
            if (reviewB.TryGetValue(j, out var why))
            {
                result.Rows.Add(new RowResult { Verdict = Verdict.NeedsReview, Key = DisplayKey(b, cfg.KeyColsB, j), RowB = j, Reason = why });
                continue;
            }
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
        if (cfg.FindCandidates) AttachCandidates(a, b, keysA, keysB, result, ct);
        progress?.Report(100);
        return result;
    }

    /// <summary>手動の対応表からA行→B行の強制対応を作る。キーは画面表示（元の値）で突き合わせる。</summary>
    private static Dictionary<int, int> ResolveManual(Table a, Table b, MatchConfig cfg)
    {
        var map = new Dictionary<int, int>();
        if (cfg.ManualMap.Count == 0) return map;
        var n = cfg.KeyNormalize;
        string N(string d) => string.Join("\u001F", d.Split(" / ").Select(p => Normalizer.Normalize(p, n)));
        var rowsA = new Dictionary<string, List<int>>();
        for (var i = 0; i < a.Rows.Count; i++) (rowsA.TryGetValue(N(DisplayKey(a, cfg.KeyColsA, i)), out var l) ? l : rowsA[N(DisplayKey(a, cfg.KeyColsA, i))] = new()).Add(i);
        var rowsB = new Dictionary<string, List<int>>();
        for (var j = 0; j < b.Rows.Count; j++) (rowsB.TryGetValue(N(DisplayKey(b, cfg.KeyColsB, j)), out var l) ? l : rowsB[N(DisplayKey(b, cfg.KeyColsB, j))] = new()).Add(j);
        var takenB = new HashSet<int>();
        foreach (var m in cfg.ManualMap)
        {
            if (!rowsA.TryGetValue(N(m.KeyA), out var la) || !rowsB.TryGetValue(N(m.KeyB), out var lb)) continue;
            foreach (var i in la)
            {
                if (map.ContainsKey(i)) continue;
                var j = lb.FirstOrDefault(x => !takenB.Contains(x), -1);
                if (j < 0) break;
                map[i] = j; takenB.Add(j);
            }
        }
        return map;
    }

    private const long CandidateBudget = 4_000_000;

    /// <summary>
    /// 一致しなかった行に近い候補を最大3件付ける（前方一致→後方一致→類似度の順に近い）。
    /// 比較回数が多すぎる場合（大量の不一致）は、性能のため付与を省く。
    /// </summary>
    private static void AttachCandidates(Table a, Table b, string?[] keysA, string?[] keysB, MatchResult result, CancellationToken ct)
    {
        var aOnly = result.Rows.Select((r, i) => (r, i)).Where(x => x.r.Verdict == Verdict.AOnly).ToList();
        var bOnly = result.Rows.Select((r, i) => (r, i)).Where(x => x.r.Verdict == Verdict.BOnly).ToList();
        if (aOnly.Count == 0 || bOnly.Count == 0 || (long)aOnly.Count * bOnly.Count > CandidateBudget) return;

        foreach (var (r, i) in aOnly)
        {
            ct.ThrowIfCancellationRequested();
            var c = Top3(keysA[r.RowA!.Value]!, bOnly.Select(x => (x.r.RowB!.Value, keysB[x.r.RowB!.Value]!)));
            if (c.Count > 0) result.Rows[i] = Clone(r, c);
        }
        foreach (var (r, i) in bOnly)
        {
            ct.ThrowIfCancellationRequested();
            var c = Top3(keysB[r.RowB!.Value]!, aOnly.Select(x => (x.r.RowA!.Value, keysA[x.r.RowA!.Value]!)));
            if (c.Count > 0) result.Rows[i] = Clone(r, c);
        }
    }

    private static RowResult Clone(RowResult r, List<Candidate> c) => new()
    {
        Verdict = r.Verdict, Key = r.Key, RowA = r.RowA, RowB = r.RowB, DiffPairs = r.DiffPairs, Reason = r.Reason, Candidates = c,
    };

    private static List<Candidate> Top3(string key, IEnumerable<(int Row, string Key)> pool)
    {
        const double minScore = 50;
        var list = new List<Candidate>();
        foreach (var (row, other) in pool)
        {
            if (other.Length == 0) continue;
            var score = IsPartialMatch(key, other, KeyMatchMode.Prefix) ? 100
                      : IsPartialMatch(key, other, KeyMatchMode.Suffix) ? 99
                      : Similarity.Percent(key, other);
            if (score >= minScore) list.Add(new Candidate(row, Math.Round(score, 1)));
        }
        return list.OrderByDescending(c => c.Score).ThenBy(c => c.Row).Take(3).ToList();
    }

    /// <summary>
    /// 前方・後方・部分・あいまい一致。完全一致で相手が見つからなかったA行について、候補のB行を探す。
    /// 候補が1件で他のA行と競合しなければ確定し、複数・競合は自動で確定せず「要確認」にする。
    /// </summary>
    private static void ResolvePartial(Table a, Table b, MatchConfig cfg, string?[] keysA, string?[] keysB,
        Dictionary<string, List<int>> groupA, HashSet<int> usedB, MatchResult result,
        Dictionary<int, string> reviewB, CancellationToken ct)
    {
        var pool = new List<int>();
        for (var j = 0; j < keysB.Length; j++)
            if (keysB[j] != null && !usedB.Contains(j) && !groupA.ContainsKey(keysB[j]!)) pool.Add(j);
        if (pool.Count == 0) return;

        var cands = new Dictionary<int, List<int>>();   // 結果行のインデックス → 候補のB行
        var claims = new Dictionary<int, int>();        // B行 → 候補にしたA行の数
        for (var ri = 0; ri < result.Rows.Count; ri++)
        {
            ct.ThrowIfCancellationRequested();
            var rr = result.Rows[ri];
            if (rr.Verdict != Verdict.AOnly) continue;
            var ka = keysA[rr.RowA!.Value]!;
            var list = pool.Where(j => IsPartialMatch(ka, keysB[j]!, cfg.KeyMode, cfg.FuzzyThreshold)).ToList();
            if (list.Count == 0) continue;
            cands[ri] = list;
            foreach (var j in list) claims[j] = claims.GetValueOrDefault(j) + 1;
        }

        foreach (var (ri, list) in cands)
        {
            var rr = result.Rows[ri];
            if (list.Count == 1 && claims[list[0]] == 1)
            {
                var j = list[0];
                usedB.Add(j);
                var diffs = ComparePairs(a, b, rr.RowA!.Value, j, cfg.Pairs);
                var fuzzy = cfg.KeyMode == KeyMatchMode.Fuzzy;
                result.Rows[ri] = new RowResult
                {
                    // あいまい一致で確定した行は、見落とし防止のため必ず要確認にする
                    Verdict = fuzzy ? Verdict.NeedsReview : diffs.Count == 0 ? Verdict.Match : Verdict.Diff,
                    Key = rr.Key, RowA = rr.RowA, RowB = j, DiffPairs = diffs,
                    Reason = fuzzy ? $"あいまい一致で確定（類似度{Similarity.Percent(keysA[rr.RowA!.Value]!, keysB[j]!):0.#}%）" : "",
                };
            }
            else
            {
                result.Rows[ri] = new RowResult
                {
                    Verdict = Verdict.NeedsReview, Key = rr.Key, RowA = rr.RowA,
                    Reason = $"候補複数（{ModeLabel(cfg.KeyMode)}一致でBの候補{list.Count}件）",
                };
                foreach (var j in list) reviewB[j] = $"候補複数（{ModeLabel(cfg.KeyMode)}一致で複数のAと競合）";
            }
        }
    }

    private static string ModeLabel(KeyMatchMode m) => m switch
    {
        KeyMatchMode.Prefix => "前方", KeyMatchMode.Suffix => "後方", KeyMatchMode.Fuzzy => "あいまい", _ => "部分",
    };

    /// <summary>短い方が長い方の先頭／末尾／内部と一致するか。</summary>
    public static bool IsPartialMatch(string x, string y, KeyMatchMode mode, double fuzzyThreshold = 80)
    {
        if (x.Length == 0 || y.Length == 0) return false;
        if (mode == KeyMatchMode.Fuzzy) return Similarity.Percent(x, y) >= fuzzyThreshold;
        var (shortS, longS) = x.Length <= y.Length ? (x, y) : (y, x);
        return mode switch
        {
            KeyMatchMode.Prefix => longS.StartsWith(shortS, StringComparison.Ordinal),
            KeyMatchMode.Suffix => longS.EndsWith(shortS, StringComparison.Ordinal),
            KeyMatchMode.Contains => longS.Contains(shortS, StringComparison.Ordinal),
            _ => x == y,
        };
    }

    private static void Validate(MatchConfig cfg)
    {
        if (cfg.KeyColsA.Count is < 1 or > MaxKeyColumns || cfg.KeyColsB.Count is < 1 or > MaxKeyColumns)
            throw new ArgumentException($"キーは1〜{MaxKeyColumns}列で指定してください。");
        if (cfg.KeyColsA.Count != cfg.KeyColsB.Count)
            throw new ArgumentException("AとBのキー列数をそろえてください。");
    }

    /// <summary>複合キーを連結した比較用キー。全列が空欄ならnull。</summary>
    private static string?[] BuildKeys(Table t, List<int> cols, Dictionary<int, List<KeyStep>> steps, NormalizeOptions norm, CancellationToken ct)
    {
        var keys = new string?[t.Rows.Count];
        for (var i = 0; i < keys.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var parts = cols.Select(c => Normalizer.Normalize(KeyProcessor.Apply(t, i, c, steps.GetValueOrDefault(c)), norm)).ToArray();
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
