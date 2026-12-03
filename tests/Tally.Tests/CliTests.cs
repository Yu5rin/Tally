using ClosedXML.Excel;
using Tally.Core.Automation;
using Tally.Core.Matching;
using Tally.Core.Presets;
using Tally.Core.Reading;
using Xunit;
using LoadOptions = Tally.Core.Models.LoadOptions;

namespace Tally.Tests;

public sealed class CliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallyc").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private string P(string n) => Path.Combine(_dir, n);

    private void Book(string path, params (string Id, int Amount)[] rows)
    {
        using var wb = new XLWorkbook(); var ws = wb.AddWorksheet("S");
        ws.Cell(1, 1).Value = "ID"; ws.Cell(1, 2).Value = "金額";
        for (var i = 0; i < rows.Length; i++) { ws.Cell(i + 2, 1).Value = rows[i].Id; ws.Cell(i + 2, 2).Value = rows[i].Amount; }
        wb.SaveAs(path);
    }

    private void MakePreset()
    {
        Book(P("a0.xlsx"), ("A", 1)); Book(P("b0.xlsx"), ("A", 1));
        var a = TableLoader.Load(P("a0.xlsx"), new LoadOptions()); var b = TableLoader.Load(P("b0.xlsx"), new LoadOptions());
        var cfg = new MatchConfig(); cfg.KeyColsA.Add(0); cfg.KeyColsB.Add(0);
        cfg.Pairs.Add(new ColumnPair { ColA = 1, ColB = 1, Name = "金額", Method = CompareMethod.Number });
        new PresetStore(P("presets")).Save(Preset.FromConfig("月次", a, b, cfg, new LoadOptions(), new LoadOptions()));
    }

    private (int code, string o, string e) Cli(params string[] args)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var c = CliRunner.Run(args, o, e, P("presets"));
        return (c, o.ToString(), e.ToString());
    }

    [Fact]
    public void 全件一致なら終了コード0で結果を出力する()
    {
        MakePreset(); Book(P("a.xlsx"), ("X", 10), ("Y", 20)); Book(P("b.xlsx"), ("X", 10), ("Y", 20));
        var (c, o, _) = Cli("/preset", "月次", "/a", P("a.xlsx"), "/b", P("b.xlsx"), "/out", P("out/r.xlsx"));
        Assert.Equal(0, c); Assert.Contains("一致2", o); Assert.True(File.Exists(P("out/r.xlsx")));
    }

    [Fact]
    public void 差異があれば終了コード1()
    {
        MakePreset(); Book(P("a.xlsx"), ("X", 10), ("Y", 20)); Book(P("b.xlsx"), ("X", 10), ("Y", 21), ("Z", 1));
        var (c, o, _) = Cli("/preset", "月次", "/a", P("a.xlsx"), "/b", P("b.xlsx"), "/out", P("r.xlsx"));
        Assert.Equal(1, c); Assert.Contains("相違1", o); Assert.Contains("Bのみ1", o);
    }

    [Fact]
    public void エラーは終了コード2_不足指定_存在しないプリセット_入力への上書き()
    {
        MakePreset(); Book(P("a.xlsx"), ("X", 1)); Book(P("b.xlsx"), ("X", 1));
        Assert.Equal(2, Cli("/preset", "月次").code);
        Assert.Equal(2, Cli("/preset", "無い", "/a", P("a.xlsx"), "/b", P("b.xlsx"), "/out", P("r.xlsx")).code);
        var (c, _, e) = Cli("/preset", "月次", "/a", P("a.xlsx"), "/b", P("b.xlsx"), "/out", P("a.xlsx"));
        Assert.Equal(2, c); Assert.Contains("上書き", e);
        Assert.Equal(2, Cli().code);
    }

    [Fact]
    public void 引数はスラッシュ形式とハイフン形式の両方を読める()
    {
        MakePreset(); Book(P("a.xlsx"), ("X", 1)); Book(P("b.xlsx"), ("X", 1));
        Assert.Equal(0, Cli("--preset", "月次", "--a", P("a.xlsx"), "--b", P("b.xlsx"), "--out", P("r.xlsx")).code);
    }

    [Fact]
    public void 並列読み込みは片方のエラーを元の例外で返す()
    {
        Book(P("a.xlsx"), ("X", 1));
        Assert.Throws<FileNotFoundException>(() => TableLoader.LoadPair(P("a.xlsx"), null, P("none.xlsx"), null));
        var (a, b) = TableLoader.LoadPair(P("a.xlsx"), null, P("a.xlsx"), null);
        Assert.Single(a.Rows); Assert.Single(b.Rows);
    }
}
