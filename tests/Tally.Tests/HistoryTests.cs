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
        Assert.Equal(1, rows.Count);   // 一致の2行は件数（Match=2）だけ保存し、行の中身は残さない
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

    [Fact]
    public void 一致の行は件数だけ保存し_理由のある一致と元の行番号は残る()
    {
        var (a, b, cfg) = Data();
        var res = TableMatcher.Match(a, b, cfg);
        // 理由のある一致（手動対応・あいまい一致・既知の差異など）は、あとで見直すので保存する
        var i2 = res.Rows.FindIndex(r => r.Key == "K2");
        res.Rows[i2] = new RowResult { Verdict = Verdict.Match, Key = "K2", RowA = res.Rows[i2].RowA, RowB = res.Rows[i2].RowB, Reason = "既知の差異" };
        var id = _h.SaveRun("月次", DateTime.Now, a, b, cfg, res);
        var rows = _h.LoadRows(id);
        Assert.Equal(new[] { "K1", "K2" }, rows.Select(r => r.Key).OrderBy(k => k).ToArray());   // 理由なしの一致 K3 は残さない
        Assert.Equal(i2, rows.Single(r => r.Key == "K2").Index);   // 番号は結果の中の元の位置
        var run = Assert.Single(_h.ListRuns());
        Assert.Equal(2, run.Match);   // 件数は一致の全行（K2 と K3）
    }

    [Fact]
    public void 一致の行を残さなくても_前回との差と確認記録は変わらない()
    {
        var (a, b, cfg) = Data();
        var id1 = _h.SaveRun("月次", DateTime.Now.AddDays(-1), a, b, cfg, TableMatcher.Match(a, b, cfg));
        var (a2, b2, cfg2) = Data(valueK2: "21", extra: true);
        var id2 = _h.SaveRun("月次", DateTime.Now, a2, b2, cfg2, TableMatcher.Match(a2, b2, cfg2));
        var map = _h.CompareWithPrevious("月次", id2)!;
        Assert.Equal(PreviousStatus.Continuing, map["K1"]);
        Assert.Equal(PreviousStatus.New, map["K2"]);
        Assert.False(map.ContainsKey("K3"));
        _h.SetReview(id1, "K3", true, "一致の行のメモ");   // 行が無くても、確認記録は実行とキーで持つ
        Assert.Equal("一致の行のメモ", Assert.Single(_h.GetReviews(id1)).Memo);
    }

    [Fact]
    public void 一致が大半の結果でも_履歴の大きさは差異の行の数に比例する()
    {
        var rowsA = Enumerable.Range(0, 20000).Select(i => new[] { "K" + i, "10" }).ToList();
        var rowsB = Enumerable.Range(0, 20000).Select(i => new[] { "K" + i, i == 5 ? "11" : "10" }).ToList();
        var a = new Table("A", new[] { "k", "v" }, rowsA); var b = new Table("B", new[] { "k", "v" }, rowsB);
        var cfg = new MatchConfig { KeyColsA = { 0 }, KeyColsB = { 0 }, Pairs = { new ColumnPair { ColA = 1, ColB = 1, Name = "v", Method = CompareMethod.Number } } };
        var id = _h.SaveRun("大量", DateTime.Now, a, b, cfg, TableMatcher.Match(a, b, cfg));
        Assert.Single(_h.LoadRows(id));
        Assert.Equal(19999, Assert.Single(_h.ListRuns()).Match);
    }
}
