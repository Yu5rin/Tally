using Tally.Core.Matching;
using Tally.Core.Models;
using Xunit;

namespace Tally.Tests;

public class MatcherTests
{
    private static Table T(string name, string[] h, params string[][] rows) => new(name, h, rows);

    private static MatchConfig Cfg(params int[] keys) => new()
    {
        KeyColsA = keys.ToList(), KeyColsB = keys.ToList(),
        Pairs = { new ColumnPair { ColA = 1, ColB = 1, Name = "数量", Method = CompareMethod.Number } },
    };

    [Fact]
    public void 五区分に判定できる()
    {
        var a = T("a", new[] { "工番", "数量" }, new[] { "K1", "10" }, new[] { "K2", "20" }, new[] { "K3", "30" });
        var b = T("b", new[] { "工番", "数量" }, new[] { "K1", "10" }, new[] { "K2", "25" }, new[] { "K4", "40" });
        var r = TableMatcher.Match(a, b, Cfg(0));
        Assert.Equal(1, r.Count(Verdict.Match));
        Assert.Equal(1, r.Count(Verdict.Diff));
        Assert.Equal(1, r.Count(Verdict.AOnly));
        Assert.Equal(1, r.Count(Verdict.BOnly));
        Assert.Equal(0, r.Count(Verdict.NeedsReview));
        Assert.Equal(new[] { 0 }, r.Rows.Single(x => x.Verdict == Verdict.Diff).DiffPairs);
    }

    [Fact]
    public void 表記揺れがあってもキーが一致する()
    {
        var a = T("a", new[] { "k", "数量" }, new[] { " Ｋ１ ", "1,000" });
        var b = T("b", new[] { "k", "数量" }, new[] { "k1", "1000" });
        Assert.Equal(1, TableMatcher.Match(a, b, Cfg(0)).Count(Verdict.Match));
    }

    [Fact]
    public void 複合キーで照合する()
    {
        var a = T("a", new[] { "工番", "日付", "数量" }, new[] { "K1", "2026/12/1", "5" }, new[] { "K1", "2026/12/2", "6" });
        var b = T("b", new[] { "工番", "日付", "数量" }, new[] { "K1", "2026-12-01", "5" }, new[] { "K1", "2026-12-02", "7" });
        var cfg = new MatchConfig
        {
            KeyColsA = { 0, 1 }, KeyColsB = { 0, 1 },
            Pairs = { new ColumnPair { ColA = 2, ColB = 2, Name = "数量" } },
        };
        var r = TableMatcher.Match(a, b, cfg);
        Assert.Equal(1, r.Count(Verdict.Match));
        Assert.Equal(1, r.Count(Verdict.Diff));
    }

    [Fact]
    public void キー重複は要確認になる()
    {
        var a = T("a", new[] { "k", "数量" }, new[] { "K1", "1" }, new[] { "K1", "2" });
        var b = T("b", new[] { "k", "数量" }, new[] { "K1", "1" });
        var r = TableMatcher.Match(a, b, Cfg(0));
        Assert.Equal(3, r.Count(Verdict.NeedsReview));   // A2行＋B1行（すべて表示）
        Assert.Equal(0, r.Count(Verdict.BOnly));
    }

    [Fact]
    public void B側のキー重複でAに無い場合も要確認()
    {
        var a = T("a", new[] { "k", "数量" });
        var b = T("b", new[] { "k", "数量" }, new[] { "K9", "1" }, new[] { "K9", "2" });
        Assert.Equal(2, TableMatcher.Match(a, b, Cfg(0)).Count(Verdict.NeedsReview));
    }

    [Fact]
    public void キー空欄は要確認()
    {
        var a = T("a", new[] { "k", "数量" }, new[] { "", "1" });
        var b = T("b", new[] { "k", "数量" });
        Assert.Equal(1, TableMatcher.Match(a, b, Cfg(0)).Count(Verdict.NeedsReview));
    }

    [Fact]
    public void 数値の許容誤差と日付の許容幅()
    {
        var num = new ColumnPair { Method = CompareMethod.Number, AbsTolerance = 0.5m };
        Assert.True(TableMatcher.AreEqual("10", "10.4", num));
        Assert.False(TableMatcher.AreEqual("10", "10.6", num));
        var rel = new ColumnPair { Method = CompareMethod.Number, RelTolerancePercent = 1 };
        Assert.True(TableMatcher.AreEqual("1000", "1009", rel));
        Assert.False(TableMatcher.AreEqual("1000", "1011", rel));
        var date = new ColumnPair { Method = CompareMethod.Date, DayTolerance = 1 };
        Assert.True(TableMatcher.AreEqual("2026/12/1", "2026-12-02", date));
        Assert.False(TableMatcher.AreEqual("2026/12/1", "2026-12-04", date));
    }

    [Fact]
    public void Aが空欄ならスキップできる()
    {
        var p = new ColumnPair { SkipIfAEmpty = true };
        Assert.True(TableMatcher.AreEqual("", "x", p));
        Assert.False(TableMatcher.AreEqual("", "x", new ColumnPair()));
    }

    [Fact]
    public void キーが6列以上や列数不一致は拒否する()
    {
        var t = T("t", new[] { "a" });
        Assert.Throws<ArgumentException>(() => TableMatcher.Match(t, t, new MatchConfig { KeyColsA = { 0, 0, 0, 0, 0, 0 }, KeyColsB = { 0, 0, 0, 0, 0, 0 } }));
        Assert.Throws<ArgumentException>(() => TableMatcher.Match(t, t, new MatchConfig { KeyColsA = { 0 }, KeyColsB = { 0, 0 } }));
    }
}

public class RegressionTests
{
    private static Table T(string[] h, params string[][] rows) => new("t", h, rows);

    [Fact]
    public void B側の重複行がすべて結果に出る()
    {
        var a = T(new[] { "k", "v" }, new[] { "K1", "1" });
        var b = T(new[] { "k", "v" }, new[] { "K1", "1" }, new[] { "K1", "2" });
        var r = TableMatcher.Match(a, b, new MatchConfig { KeyColsA = { 0 }, KeyColsB = { 0 } });
        Assert.Equal(3, r.Rows.Count(x => x.Verdict == Verdict.NeedsReview));
        Assert.Equal(2, r.Rows.Count(x => x.RowB != null));
    }

    [Fact] public void 法人格除去後の空白も取り除く() =>
        Assert.Equal("山田製作所", Normalizer.Normalize("株式会社 山田製作所", new NormalizeOptions { IgnoreCorporateForm = true }));

    [Fact] public void 時刻付き日付を日付として統一する() =>
        Assert.Equal("2026-12-03", Normalizer.Normalize("2026/12/03 0:00:00", new NormalizeOptions()));
}
