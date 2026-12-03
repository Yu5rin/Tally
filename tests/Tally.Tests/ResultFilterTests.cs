using Tally.Core.Matching;
using Xunit;

namespace Tally.Tests;

public sealed class ResultFilterTests
{
    private static (MatchResult, MatchConfig) Sample()
    {
        var cfg = new MatchConfig { Pairs = { new ColumnPair { Name = "数量" }, new ColumnPair { Name = "納期" } } };
        var r = new MatchResult();
        r.Rows.Add(new RowResult { Verdict = Verdict.Match, Key = "K1" });                                     // 0
        r.Rows.Add(new RowResult { Verdict = Verdict.Diff, Key = "K2", DiffPairs = { 0 } });                   // 1
        r.Rows.Add(new RowResult { Verdict = Verdict.AOnly, Key = "K3" });                                     // 2
        r.Rows.Add(new RowResult { Verdict = Verdict.Match, Key = "K4" });                                     // 3
        r.Rows.Add(new RowResult { Verdict = Verdict.BOnly, Key = "ab-5" });                                   // 4
        r.Rows.Add(new RowResult { Verdict = Verdict.NeedsReview, Key = "K6", Reason = "キー重複（A:2件、B:1件）" }); // 5
        r.Rows.Add(new RowResult { Verdict = Verdict.Diff, Key = "K7", DiffPairs = { 0, 1 } });                // 6
        return (r, cfg);
    }

    [Fact]
    public void 判定で絞り込める()
    {
        var (r, cfg) = Sample();
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 6 }, ResultFilter.Apply(r, cfg, ResultFilterKind.All, null, null));
        Assert.Equal(new[] { 1, 2, 4, 5, 6 }, ResultFilter.Apply(r, cfg, ResultFilterKind.NotMatch, "", null));
        Assert.Equal(new[] { 1, 6 }, ResultFilter.Apply(r, cfg, ResultFilterKind.Diff, null, null));
        Assert.Equal(new[] { 2 }, ResultFilter.Apply(r, cfg, ResultFilterKind.AOnly, null, null));
        Assert.Equal(new[] { 4 }, ResultFilter.Apply(r, cfg, ResultFilterKind.BOnly, null, null));
        Assert.Equal(new[] { 5 }, ResultFilter.Apply(r, cfg, ResultFilterKind.NeedsReview, null, null));
    }

    [Fact]
    public void 未確認は_一致以外で確認済みでないものだけ()
    {
        var (r, cfg) = Sample();
        var done = new HashSet<string> { "K2", "K1" };
        Assert.Equal(new[] { 2, 4, 5, 6 }, ResultFilter.Apply(r, cfg, ResultFilterKind.UncheckedNotMatch, null, done.Contains));
        Assert.Equal(new[] { 1, 2, 4, 5, 6 }, ResultFilter.Apply(r, cfg, ResultFilterKind.UncheckedNotMatch, null, null));   // 確認記録が無ければ、すべて未確認
    }

    [Fact]
    public void 検索は_キー_判定_相違した列名_理由を対象に_語をすべて含む行だけ()
    {
        var (r, cfg) = Sample();
        Assert.Equal(new[] { 4 }, ResultFilter.Apply(r, cfg, ResultFilterKind.All, "AB-5", null));          // 大文字小文字は区別しない
        Assert.Equal(new[] { 1, 6 }, ResultFilter.Apply(r, cfg, ResultFilterKind.All, "数量", null));        // 相違した列名
        Assert.Equal(new[] { 6 }, ResultFilter.Apply(r, cfg, ResultFilterKind.All, "数量 納期", null));      // 語は全部含む
        Assert.Equal(new[] { 6 }, ResultFilter.Apply(r, cfg, ResultFilterKind.All, "数量　納期", null)); // 全角の空白でも区切る
        Assert.Equal(new[] { 5 }, ResultFilter.Apply(r, cfg, ResultFilterKind.All, "重複", null));          // 理由
        Assert.Equal(new[] { 2 }, ResultFilter.Apply(r, cfg, ResultFilterKind.All, "Aのみ", null));         // 判定の表示名
        Assert.Equal(new[] { 6 }, ResultFilter.Apply(r, cfg, ResultFilterKind.Diff, "納期", null));          // 絞り込みと併用
        Assert.Empty(ResultFilter.Apply(r, cfg, ResultFilterKind.All, "なにもない", null));
        Assert.Equal(new[] { 1 }, ResultFilter.Apply(r, cfg, ResultFilterKind.All, "Ｋ２", null));         // 全角の英数字も、半角のキーに当たる
    }

    [Fact]
    public void 前後の差異へ移動する_一致の行は飛ばし_端で回り込まない()
    {
        var (r, _) = Sample();
        var all = Enumerable.Range(0, r.Rows.Count).ToArray();
        Assert.Equal(1, ResultFilter.NextDifference(all, r, 0, 1));
        Assert.Equal(4, ResultFilter.NextDifference(all, r, 2, 1));      // 3（一致）を飛ばす
        Assert.Equal(2, ResultFilter.NextDifference(all, r, 4, -1));
        Assert.Equal(-1, ResultFilter.NextDifference(all, r, 6, 1));     // 末尾から先へは行かない
        Assert.Equal(-1, ResultFilter.NextDifference(all, r, 1, -1));    // 位置1より前に差異は無い（位置0は一致）
        Assert.Equal(1, ResultFilter.NextDifference(all, r, -1, 1));     // 未選択からは先頭側から
        Assert.Equal(6, ResultFilter.NextDifference(all, r, -1, -1));    // 未選択から前へは末尾から
        // 絞り込み後の並びでも、その並びの位置で動く
        var view = new[] { 6, 3, 1 };
        Assert.Equal(2, ResultFilter.NextDifference(view, r, 0, 1));     // 位置1（一致）を飛ばして位置2
        Assert.Equal(-1, ResultFilter.NextDifference(Array.Empty<int>(), r, 0, 1));
    }
}
