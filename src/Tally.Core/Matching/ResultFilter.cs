using Tally.Core.Output;

namespace Tally.Core.Matching;

/// <summary>結果一覧の表示の絞り込み。</summary>
public enum ResultFilterKind { All, NotMatch, Diff, AOnly, BOnly, NeedsReview, UncheckedNotMatch }

/// <summary>結果一覧の絞り込み・検索・前後の差異への移動。画面（表示用の行の並び）と、確かめやすさのため、結果の行の添字だけを扱う。</summary>
public static class ResultFilter
{
    /// <summary>
    /// 条件に合う行の添字（結果の行の並びのまま）を返す。
    /// text は空白で区切った語をすべて含む行だけ（大文字小文字と、全角・半角の違いは区別しない）。対象はキー・判定・相違した列名・理由。
    /// isChecked は「確認済み」の判定（確認記録が無いときは null で、すべて未確認とみなす）。
    /// </summary>
    public static int[] Apply(MatchResult result, MatchConfig? cfg, ResultFilterKind kind, string? text, Func<string, bool>? isChecked)
    {
        var words = Norm(text ?? "").Split(new[] { ' ', '　', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        var list = new List<int>(result.Rows.Count);
        for (var i = 0; i < result.Rows.Count; i++)
        {
            var r = result.Rows[i];
            var ok = kind switch
            {
                ResultFilterKind.All => true,
                ResultFilterKind.NotMatch => r.Verdict != Verdict.Match,
                ResultFilterKind.Diff => r.Verdict == Verdict.Diff,
                ResultFilterKind.AOnly => r.Verdict == Verdict.AOnly,
                ResultFilterKind.BOnly => r.Verdict == Verdict.BOnly,
                ResultFilterKind.NeedsReview => r.Verdict == Verdict.NeedsReview,
                ResultFilterKind.UncheckedNotMatch => r.Verdict != Verdict.Match && !(isChecked?.Invoke(r.Key) ?? false),
                _ => true,
            };
            if (!ok) continue;
            if (words.Length > 0)
            {
                var hay = Norm(SearchText(r, cfg));
                if (!words.All(w => hay.Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
            }
            list.Add(i);
        }
        return list.ToArray();
    }

    /// <summary>全角の英数字・記号や半角カナなどを、互換形（NFKC）にそろえる。「Ｋ２」を「K2」で探せるようにする。</summary>
    private static string Norm(string s) => s.Normalize(System.Text.NormalizationForm.FormKC);

    private static string SearchText(RowResult r, MatchConfig? cfg)
    {
        var cols = cfg == null ? "" : string.Join(" ", r.DiffPairs.Where(p => p >= 0 && p < cfg.Pairs.Count).Select(p => cfg.Pairs[p].Name));
        return $"{r.Key} {ResultExporter.VerdictLabel(r.Verdict)} {cols} {r.Reason}";
    }

    /// <summary>
    /// 表示中の行（view は結果の行の添字の並び）の中で、いまの位置から前（dir=-1）／次（dir=1）の、一致以外の行の位置を返す。
    /// 端を越えて回り込まない。見つからなければ -1。current が範囲外（未選択）のときは、先頭／末尾から探す。
    /// </summary>
    public static int NextDifference(IReadOnlyList<int> view, MatchResult result, int current, int dir)
    {
        if (view.Count == 0 || dir == 0) return -1;
        var step = dir > 0 ? 1 : -1;
        var i = current < 0 || current >= view.Count ? (step > 0 ? -1 : view.Count) : current;
        for (i += step; i >= 0 && i < view.Count; i += step)
            if (view[i] >= 0 && view[i] < result.Rows.Count && result.Rows[view[i]].Verdict != Verdict.Match) return i;
        return -1;
    }
}
