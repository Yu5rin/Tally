using System.Text.Json;
using Tally.Core.History;
using Tally.Core.Matching;
using Tally.Core.Models;
using Tally.Core.Update;
using Xunit;

namespace Tally.Tests;

public sealed class HistoryScreenTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallyhs").FullName;
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(_dir, true); }
    private string P(string n) => Path.Combine(_dir, n);

    private static (Table A, Table B, MatchConfig Cfg, MatchResult Res) Sample(int n = 3, string suffix = "")
    {
        Table T(string name, int v) => new(name, new[] { "品番", "数量" }, Enumerable.Range(1, n).Select(i => new[] { $"K{i}", (i == 2 ? v : 10).ToString() }).ToArray());
        var a = T("A.xlsx", 10); var b = T("B.xlsx", 99);
        var cfg = new MatchConfig { KeyColsA = { 0 }, KeyColsB = { 0 }, Pairs = { new ColumnPair { Name = "数量", ColA = 1, ColB = 1, Method = CompareMethod.Number } } };
        return (a, b, cfg, TableMatcher.Match(a, b, cfg));
    }

    [Fact]
    public void 確認済みとメモは覚えていて_開き直しても残る_確認者は利用者名()
    {
        long id;
        using (var s = new HistoryStore(P("h.db")))
        {
            var (a, b, cfg, res) = Sample();
            id = s.SaveRun("月次", new DateTime(2026, 12, 1), a, b, cfg, res);
            var rv = new RunReviews(s, id);
            Assert.False(rv.IsChecked("K2"));
            rv.SetChecked("K2", true); rv.SetMemo("K2", "数量違いは了承");
            Assert.True(rv.IsChecked("K2")); Assert.Equal("数量違いは了承", rv.Memo("K2"));
            Assert.Equal(HistoryStore.CurrentUser, rv.Reviewer("K2"));
            Assert.Equal(1, rv.CheckedCount);
        }
        using var s2 = new HistoryStore(P("h.db"));
        var again = new RunReviews(s2, id);
        Assert.True(again.IsChecked("K2")); Assert.Equal("数量違いは了承", again.Memo("K2"));
        Assert.False(again.IsChecked("K1")); Assert.Equal("", again.Memo("K1"));
    }

    [Fact]
    public void 付けた確認記録は_Excel出力の確認記録シートに入る()
    {
        using var s = new HistoryStore(P("h.db"));
        var (a, b, cfg, res) = Sample();
        var id = s.SaveRun("月次", DateTime.Now, a, b, cfg, res);
        var rv = new RunReviews(s, id);
        rv.SetChecked("K3", false); rv.SetMemo("K3", "後で確認"); rv.SetChecked("K2", true); rv.SetMemo("K2", "数量違いは了承");
        Assert.Equal(new[] { "K2", "K3" }, rv.Records.Select(r => r.Key).ToArray());   // キー順
        Tally.Core.Output.ResultExporter.Export(P("out.xlsx"), a, b, cfg, res, DateTime.Now, rv.Records);
        using var wb = new ClosedXML.Excel.XLWorkbook(P("out.xlsx"));
        var ws = wb.Worksheet("確認記録");
        Assert.Equal(("K2", "済", "数量違いは了承", HistoryStore.CurrentUser), (ws.Cell(2, 1).GetString(), ws.Cell(2, 2).GetString(), ws.Cell(2, 3).GetString(), ws.Cell(2, 4).GetString()));
        Assert.Equal(("K3", "", "後で確認"), (ws.Cell(3, 1).GetString(), ws.Cell(3, 2).GetString(), ws.Cell(3, 3).GetString()));
    }

    [Fact]
    public void 別の接続で付けた確認記録は_読み直すと取り込まれる()
    {
        using var s = new HistoryStore(P("h.db"));
        using var s2 = new HistoryStore(P("h.db"));
        var (a, b, cfg, res) = Sample();
        var id = s.SaveRun("月次", DateTime.Now, a, b, cfg, res);
        var main = new RunReviews(s, id);
        main.SetMemo("K2", "old");
        var hist = new RunReviews(s2, id);
        hist.SetChecked("K2", true); hist.SetMemo("K2", "fixed"); hist.SetMemo("K3", "added");
        Assert.Equal("old", main.Memo("K2"));
        main.Reload();
        Assert.True(main.IsChecked("K2")); Assert.Equal("fixed", main.Memo("K2")); Assert.Equal("added", main.Memo("K3"));
    }

    [Fact]
    public void 確認記録は実行ごとに分かれ_別の実行へ移らない()
    {
        using var s = new HistoryStore(P("h.db"));
        var (a, b, cfg, res) = Sample();
        var r1 = s.SaveRun("月次", DateTime.Now, a, b, cfg, res); var r2 = s.SaveRun("月次", DateTime.Now, a, b, cfg, res);
        new RunReviews(s, r1).SetChecked("K2", true);
        Assert.True(new RunReviews(s, r1).IsChecked("K2"));
        Assert.False(new RunReviews(s, r2).IsChecked("K2"));
    }

    [Fact]
    public void 保存期間を過ぎた履歴は_行と確認記録ごとまとめて消える()
    {
        using var s = new HistoryStore(P("h.db"));
        var (a, b, cfg, res) = Sample();
        var old = s.SaveRun("月次", new DateTime(2026, 1, 1), a, b, cfg, res); var now = s.SaveRun("月次", new DateTime(2026, 12, 1), a, b, cfg, res);
        new RunReviews(s, old).SetChecked("K2", true); new RunReviews(s, now).SetChecked("K2", true);
        Assert.Equal(1, s.PurgeOlderThan(new DateTime(2026, 6, 1)));
        Assert.Equal(new[] { now }, s.ListRuns().Select(r => r.Id).ToArray());
        Assert.Empty(s.LoadRows(old)); Assert.Empty(s.GetReviews(old));
        Assert.NotEmpty(s.LoadRows(now)); Assert.Single(s.GetReviews(now));
        s.DeleteRun(now);
        Assert.Empty(s.ListRuns()); Assert.Empty(s.LoadRows(now)); Assert.Empty(s.GetReviews(now));
    }

    [Fact]
    public void 同じ履歴を2つの接続で開いて書き込み_読み出しても待って成功する()
    {
        using var w = new HistoryStore(P("h.db"));
        using var r = new HistoryStore(P("h.db"));
        var (a, b, cfg, res) = Sample(200);
        var id = w.SaveRun("月次", DateTime.Now, a, b, cfg, res);
        Assert.Equal(res.Rows.Count(HistoryStore.IsStored), r.LoadRows(id).Count);   // 理由のない一致は件数だけ保存する
        Assert.NotEmpty(r.LoadRows(id));
        new RunReviews(r, id).SetChecked("K2", true);
        Assert.True(new RunReviews(w, id).IsChecked("K2"));
    }

    [Fact]
    public void 履歴の設定は_項目が無い古い設定ファイルでも既定値で読める()
    {
        File.WriteAllText(P("settings.json"), "{\"CheckUpdatesOnStartup\": false}");
        var s = AppSettings.Load(P("settings.json"));
        Assert.False(s.CheckUpdatesOnStartup); Assert.True(s.SaveHistory); Assert.Equal(90, s.HistoryRetentionDays);
        s.HistoryRetentionDays = 30; s.SaveHistory = false; s.Save(P("settings.json"));
        var back = AppSettings.Load(P("settings.json"));
        Assert.Equal(30, back.HistoryRetentionDays); Assert.False(back.SaveHistory);
        Assert.Contains("SaveHistory", File.ReadAllText(P("settings.json")));
    }
}
