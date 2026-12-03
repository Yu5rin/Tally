using Tally.Core.History;
using Tally.Core.Matching;
using Tally.Core.Models;
using Xunit;

namespace Tally.Tests;

public sealed class HistoryTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallyh").FullName;
    private readonly HistoryStore _h;
    public HistoryTests() => _h = new HistoryStore(Path.Combine(_dir, "history.db"));
    public void Dispose() { _h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(_dir, true); }

    private static (Table, Table, MatchConfig) Data(string valueK2 = "20", bool extra = false)
    {
        var a = new Table("計画", new[] { "k", "v" }, new List<string[]> { new[] { "K1", "10" }, new[] { "K2", "20" }, new[] { "K3", "30" } });
        var rowsB = new List<string[]> { new[] { "K1", "11" }, new[] { "K2", valueK2 }, new[] { "K3", "30" } };
        if (extra) rowsB.Add(new[] { "K9", "9" });
        var b = new Table("実績", new[] { "k", "v" }, rowsB);
        var cfg = new MatchConfig { KeyColsA = { 0 }, KeyColsB = { 0 }, Pairs = { new ColumnPair { ColA = 1, ColB = 1, Name = "v", Method = CompareMethod.Number } } };
        return (a, b, cfg);
    }

    [Fact]
    public void 実行を保存して一覧と再表示ができる()
    {
        var (a, b, cfg) = Data();
        var res = TableMatcher.Match(a, b, cfg);
        var id = _h.SaveRun("月次", new DateTime(2026, 12, 3, 9, 0, 0), a, b, cfg, res);
        var run = Assert.Single(_h.ListRuns());
        Assert.Equal((id, "月次", 2, 1), (run.Id, run.Preset, run.Match, run.Diff));
        var rows = _h.LoadRows(id);
        Assert.Equal(3, rows.Count);
        var diff = rows.Single(r => r.Verdict == Verdict.Diff);
        Assert.Equal("K1", diff.Key);
        Assert.Equal(new StoredCell("v", "10", "11", true), diff.Cells[0]);
    }

    [Fact]
    public void 確認済みとメモを確認者つきで記録し更新できる()
    {
        var (a, b, cfg) = Data();
        var id = _h.SaveRun("月次", DateTime.Now, a, b, cfg, TableMatcher.Match(a, b, cfg));
        _h.SetReview(id, "K1", true, "営業に確認済み");
        _h.SetReview(id, "K1", true, "メモ更新");
        var r = Assert.Single(_h.GetReviews(id));
        Assert.True(r.Checked);
        Assert.Equal("メモ更新", r.Memo);
        Assert.Equal(Environment.UserName, r.Reviewer);
    }

    [Fact]
    public void 既知の差異は次回から一致扱い_内容が変われば相違のまま()
    {
        var (a, b, cfg) = Data();
        var first = TableMatcher.Match(a, b, cfg);
        var cells = _h.LoadRows(_h.SaveRun("月次", DateTime.Now, a, b, cfg, first)).Single(r => r.Verdict == Verdict.Diff).Cells;
        _h.MarkKnown("月次", "K1", HistoryStore.Signature(cells), "仕様変更のため");

        var second = TableMatcher.Match(a, b, cfg);
        Assert.Equal(1, _h.ApplyKnown("月次", a, b, cfg, second));
        Assert.Equal(0, second.Count(Verdict.Diff));
        Assert.Equal("既知の差異", second.Rows.First(r => r.Key == "K1").Reason);

        var (a2, b2, cfg2) = Data();
        b2.Rows[0][1] = "12";   // 差異の内容が変わった
        var third = TableMatcher.Match(a2, b2, cfg2);
        Assert.Equal(0, _h.ApplyKnown("月次", a2, b2, cfg2, third));
        Assert.Equal(1, third.Count(Verdict.Diff));

        _h.UnmarkKnown("月次", "K1");
        Assert.Equal(0, _h.ApplyKnown("月次", a, b, cfg, TableMatcher.Match(a, b, cfg)));
    }

    [Fact]
    public void 前回との差を継続と新規に分ける()
    {
        var (a, b, cfg) = Data();
        var id1 = _h.SaveRun("月次", DateTime.Now.AddDays(-1), a, b, cfg, TableMatcher.Match(a, b, cfg));
        Assert.Null(_h.CompareWithPrevious("月次", id1));

        var (a2, b2, cfg2) = Data(valueK2: "25", extra: true);   // K1は継続、K2は新規の相違、K9は新規のBのみ
        var id2 = _h.SaveRun("月次", DateTime.Now, a2, b2, cfg2, TableMatcher.Match(a2, b2, cfg2));
        var diff = _h.CompareWithPrevious("月次", id2)!;
        Assert.Equal(PreviousStatus.Continuing, diff["K1"]);
        Assert.Equal(PreviousStatus.New, diff["K2"]);
        Assert.Equal(PreviousStatus.New, diff["K9"]);
        Assert.DoesNotContain("K3", diff.Keys);   // 一致の行は含まない
    }

    [Fact]
    public void 保存期間を過ぎた履歴を削除する()
    {
        var (a, b, cfg) = Data();
        var res = TableMatcher.Match(a, b, cfg);
        var old = _h.SaveRun("月次", DateTime.Now.AddDays(-400), a, b, cfg, res);
        _h.SetReview(old, "K1", true, "");
        _h.SaveRun("月次", DateTime.Now, a, b, cfg, res);
        Assert.Equal(1, _h.PurgeOlderThan(DateTime.Now.AddDays(-365)));
        Assert.Single(_h.ListRuns());
        Assert.Empty(_h.GetReviews(old));
    }
}
