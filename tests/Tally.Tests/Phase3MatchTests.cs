using Tally.Core.Aggregation;
using Tally.Core.Matching;
using Tally.Core.Models;
using Xunit;

namespace Tally.Tests;

public class AggregationTests
{
    private static Table Deliveries() => new("納品", new[] { "発注番号", "数量", "日付" }, new List<string[]>
    {
        new[] { "P1", "10", "2026-12-01" }, new[] { "P1", "20", "2026-12-05" }, new[] { "P1", "5", "2027-01-05" },
        new[] { "P2", "7", "2026-12-02" }, new[] { "P3", "", "2026-12-03" },
    });

    private static Table Agg(AggregateFunc f) => Aggregator.Aggregate(Deliveries(), new AggregateSpec
    {
        KeyColumns = { 0 }, Values = { new AggregateColumn { Column = 1, Func = f } },
    });

    [Fact] public void 合計() { var t = Agg(AggregateFunc.Sum); Assert.Equal(3, t.Rows.Count); Assert.Equal("35", t.Cell(0, 1)); Assert.Equal("7", t.Cell(1, 1)); Assert.Equal("", t.Cell(2, 1)); }
    [Fact] public void 件数最大最小平均()
    {
        Assert.Equal("3", Agg(AggregateFunc.Count).Cell(0, 1));
        Assert.Equal("20", Agg(AggregateFunc.Max).Cell(0, 1));
        Assert.Equal("5", Agg(AggregateFunc.Min).Cell(0, 1));
        Assert.StartsWith("11.66666", Agg(AggregateFunc.Average).Cell(0, 1));
    }

    [Fact]
    public void 発注と納品合計を照合して過不足を判定する()
    {
        var order = new Table("発注", new[] { "発注番号", "数量" }, new List<string[]> { new[] { "P1", "35" }, new[] { "P2", "8" } });
        var cfg = new MatchConfig { KeyColsA = { 0 }, KeyColsB = { 0 }, Pairs = { new ColumnPair { ColA = 1, ColB = 1, Name = "数量", Method = CompareMethod.Number } } };
        var r = TableMatcher.Match(order, Agg(AggregateFunc.Sum), cfg);
        Assert.Equal(1, r.Count(Verdict.Match));   // P1: 35 = 10+20+5
        Assert.Equal(1, r.Count(Verdict.Diff));    // P2: 8 ≠ 7
        Assert.Equal(1, r.Count(Verdict.BOnly));   // P3
    }

    [Fact]
    public void 絞り込みで12月分だけにできる()
    {
        var t = RowFilter.Apply(Deliveries(), new[]
        {
            new RowFilter { Column = 2, Op = FilterOp.DateFrom, Value = "2026/12/1" },
            new RowFilter { Column = 2, Op = FilterOp.DateTo, Value = "2026-12-31" },
            new RowFilter { Column = 1, Op = FilterOp.NotEmpty },
        });
        Assert.Equal(3, t.Rows.Count);
    }
}

public class FuzzyAndCandidateTests
{
    private static Table T(params string[] keys) => new("t", new[] { "k", "v" }, keys.Select(k => new[] { k, "1" }).ToList());
    private static MatchConfig C(KeyMatchMode m = KeyMatchMode.Exact, double th = 80) =>
        new() { KeyColsA = { 0 }, KeyColsB = { 0 }, KeyMode = m, FuzzyThreshold = th, Pairs = { new ColumnPair { ColA = 1, ColB = 1, Name = "v" } } };

    [Fact] public void 類似度() { Assert.Equal(100, Similarity.Percent("abc", "abc")); Assert.True(Similarity.Percent("山田製作所", "山田製作所㈱") > 70); Assert.True(Similarity.Percent("abc", "xyz") < 10); }

    [Fact]
    public void あいまい一致で確定した行は要確認になる()
    {
        var r = TableMatcher.Match(T("山田製作所"), T("山田製作所株"), C(KeyMatchMode.Fuzzy, 80));
        Assert.Equal(1, r.Rows.Count);
        var row = r.Rows[0];
        Assert.Equal(Verdict.NeedsReview, row.Verdict);
        Assert.NotNull(row.RowA); Assert.NotNull(row.RowB);
        Assert.Contains("あいまい一致", row.Reason);
    }

    [Fact] public void 閾値未満はAのみBのみ() { var r = TableMatcher.Match(T("山田製作所"), T("鈴木商店"), C(KeyMatchMode.Fuzzy, 80)); Assert.Equal(1, r.Count(Verdict.AOnly)); Assert.Equal(1, r.Count(Verdict.BOnly)); }
    [Fact] public void あいまい一致で候補が複数なら保留() { var r = TableMatcher.Match(T("山田製作所"), T("山田製作所東", "山田製作所西"), C(KeyMatchMode.Fuzzy, 80)); Assert.Equal(3, r.Count(Verdict.NeedsReview)); }

    [Fact]
    public void 一致しない行に近い候補を最大3件つける()
    {
        var r = TableMatcher.Match(T("12345"), T("12345-01", "99999", "123456", "12345-02", "12345-03"), C());
        var a = r.Rows.Single(x => x.Verdict == Verdict.AOnly);
        Assert.Equal(3, a.Candidates.Count);
        Assert.All(a.Candidates, c => Assert.True(c.Score >= 99));   // 前方一致が最上位
        Assert.DoesNotContain(a.Candidates, c => c.Row == 1);         // 無関係な99999は入らない
    }

    [Fact]
    public void 手動対応で一致扱いにする()
    {
        var cfg = C();
        cfg.ManualMap.Add(new ManualPair { KeyA = "㈱山田", KeyB = "山田商事" });
        var r = TableMatcher.Match(T("㈱山田"), T("山田商事"), cfg);
        Assert.Equal(1, r.Rows.Count);
        Assert.Equal(Verdict.Match, r.Rows[0].Verdict);
        Assert.Equal("手動対応", r.Rows[0].Reason);
    }

    [Fact]
    public void 手動対応は相違も判定する()
    {
        var a = new Table("a", new[] { "k", "v" }, new List<string[]> { new[] { "X", "1" } });
        var b = new Table("b", new[] { "k", "v" }, new List<string[]> { new[] { "Y", "2" } });
        var cfg = C(); cfg.ManualMap.Add(new ManualPair { KeyA = "X", KeyB = "Y" });
        Assert.Equal(Verdict.Diff, TableMatcher.Match(a, b, cfg).Rows[0].Verdict);
    }
}
