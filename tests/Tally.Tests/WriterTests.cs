using ClosedXML.Excel;
using LoadOptions = Tally.Core.Models.LoadOptions;
using Tally.Core.Matching;
using Tally.Core.Models;
using Tally.Core.Output;
using Tally.Core.Reading;
using Xunit;

namespace Tally.Tests;

public sealed class WriterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallyw").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private string P(string n) => Path.Combine(_dir, n);

    // A: 題名1行、見出し2行目。Excelの数式（合計）と書式を含む。
    private (Table a, Table b, MatchConfig cfg, MatchResult res) Setup()
    {
        using (var wb = new XLWorkbook())
        {
            var ws = wb.AddWorksheet("台帳");
            ws.Cell(1, 1).Value = "マスタ台帳";
            ws.Cell(2, 1).Value = "品番"; ws.Cell(2, 2).Value = "数量"; ws.Cell(2, 3).Value = "備考"; ws.Cell(2, 4).Value = "金額";
            ws.Cell(3, 1).Value = "K1"; ws.Cell(3, 2).Value = 10; ws.Cell(3, 3).Value = "メモ1"; ws.Cell(3, 4).FormulaA1 = "B3*100";
            ws.Cell(4, 1).Value = "K2"; ws.Cell(4, 2).Value = 20; ws.Cell(4, 3).Value = "メモ2"; ws.Cell(4, 4).Value = 2000;
            ws.Cell(5, 1).Value = "K3"; ws.Cell(5, 2).Value = 30; ws.Cell(5, 3).Value = "メモ3"; ws.Cell(5, 4).Value = 3000;
            ws.Cell(3, 2).Style.NumberFormat.Format = "#,##0";
            wb.AddWorksheet("他シート").Cell(1, 1).Value = "保持される";
            wb.SaveAs(P("a.xlsx"));
        }
        File.WriteAllText(P("b.csv"), "品番,数量,備考,金額\nK1,15,新メモ1,1500\nK2,20,メモ2,2000\nK4,40,メモ4,4000\n");
        var a = TableLoader.Load(P("a.xlsx"), new LoadOptions { SheetName = "台帳", HeaderRow = 2 });
        var b = TableLoader.Load(P("b.csv"));
        var cfg = new MatchConfig
        {
            KeyColsA = { 0 }, KeyColsB = { 0 },
            Pairs =
            {
                new ColumnPair { ColA = 1, ColB = 1, Name = "数量", Method = CompareMethod.Number },
                new ColumnPair { ColA = 2, ColB = 2, Name = "備考" },
                new ColumnPair { ColA = 3, ColB = 3, Name = "金額", Method = CompareMethod.Number },
            },
        };
        return (a, b, cfg, TableMatcher.Match(a, b, cfg));
    }

    [Fact]
    public void 書き戻しは判定区分列と色を足し値は変えない()
    {
        var (a, _, cfg, res) = Setup();
        ResultWriteBack.Write(P("wb.xlsx"), a, true, res, cfg);
        using var wb = new XLWorkbook(P("wb.xlsx"));
        var ws = wb.Worksheet("台帳");
        Assert.Equal("判定区分", ws.Cell(2, 5).GetString());
        Assert.Equal("相違", ws.Cell(3, 5).GetString());          // K1
        Assert.Equal("一致", ws.Cell(4, 5).GetString());          // K2
        Assert.Equal("Aのみ", ws.Cell(5, 5).GetString());         // K3
        Assert.Equal(10, ws.Cell(3, 2).GetDouble());               // 値はそのまま
        Assert.Equal("B3*100", ws.Cell(3, 4).FormulaA1);           // 数式も保持
        Assert.Equal(XLColor.Red, ws.Cell(3, 2).Style.Font.FontColor);
        Assert.Equal("保持される", wb.Worksheet("他シート").Cell(1, 1).GetString());
    }

    [Fact]
    public void 元ファイルは変更されず上書きも拒否する()
    {
        var (a, _, cfg, res) = Setup();
        var before = File.ReadAllBytes(P("a.xlsx"));
        ResultWriteBack.Write(P("wb.xlsx"), a, true, res, cfg);
        Assert.Equal(before, File.ReadAllBytes(P("a.xlsx")));
        Assert.Throws<InvalidOperationException>(() => ResultWriteBack.Write(P("a.xlsx"), a, true, res, cfg));
    }

    [Fact]
    public void マージは相違セルだけBの値で更新し_旧値コメントと変更一覧を付ける()
    {
        var (a, b, cfg, res) = Setup();
        var rep = MergeWriter.Write(P("m.xlsx"), a, b, cfg, res, new MergeOptions { OverwriteColumns = { "数量" } });
        Assert.Equal(1, rep.Updated);
        using var wb = new XLWorkbook(P("m.xlsx"));
        var ws = wb.Worksheet("台帳");
        Assert.Equal(15, ws.Cell(3, 2).GetDouble());                         // 数量は更新
        Assert.Equal("メモ1", ws.Cell(3, 3).GetString());                    // 備考は指定外なので残る
        Assert.Equal("B3*100", ws.Cell(3, 4).FormulaA1);                      // 数式は保持
        Assert.Equal("#,##0", ws.Cell(3, 2).Style.NumberFormat.Format);       // 書式は保持
        Assert.Contains("旧値: 10", ws.Cell(3, 2).GetComment().Text);
        var log = wb.Worksheet("変更一覧");
        Assert.Equal("更新", log.Cell(2, 1).GetString());
        Assert.Equal("10", log.Cell(2, 4).GetString());
        Assert.Equal("15", log.Cell(2, 5).GetString());
    }

    [Fact]
    public void 数式のセルは上書きせず未反映として記録する()
    {
        var (a, b, cfg, res) = Setup();
        var rep = MergeWriter.Write(P("m.xlsx"), a, b, cfg, res, new MergeOptions());
        Assert.Equal(1, rep.SkippedFormula);   // K1の金額（数式）
        using var wb = new XLWorkbook(P("m.xlsx"));
        Assert.Equal("B3*100", wb.Worksheet("台帳").Cell(3, 4).FormulaA1);
        Assert.Contains(Enumerable.Range(2, 10).Select(r => wb.Worksheet("変更一覧").Cell(r, 1).GetString()), x => x == "未反映");
    }

    [Fact]
    public void Bのみ追加とAのみ削除予定マーク()
    {
        var (a, b, cfg, res) = Setup();
        var rep = MergeWriter.Write(P("m.xlsx"), a, b, cfg, res, new MergeOptions { OverwriteDiffs = false, AddBOnly = true, AOnly = AOnlyAction.MarkPlanned });
        Assert.Equal(1, rep.Added); Assert.Equal(1, rep.Marked);
        using var wb = new XLWorkbook(P("m.xlsx"));
        var ws = wb.Worksheet("台帳");
        Assert.Equal("K4", ws.Cell(6, 1).GetString());
        Assert.Equal(40, ws.Cell(6, 2).GetDouble());
        Assert.Equal("削除予定", ws.Cell(5, 5).GetString());
    }

    [Fact]
    public void Aのみ削除は下の行から消し_選択行だけ反映できる()
    {
        var (a, b, cfg, res) = Setup();
        var rep = MergeWriter.Write(P("m.xlsx"), a, b, cfg, res, new MergeOptions { OverwriteDiffs = false, AOnly = AOnlyAction.Delete });
        Assert.Equal(1, rep.Deleted);
        using (var wb = new XLWorkbook(P("m.xlsx"))) Assert.True(wb.Worksheet("台帳").Cell(5, 1).IsEmpty());

        var none = MergeWriter.Write(P("m2.xlsx"), a, b, cfg, res, new MergeOptions { SelectedRows = new HashSet<int>() });
        Assert.Equal(0, none.Updated);
    }

    [Fact]
    public void xlsx以外は非対応と分かる()
    {
        File.WriteAllText(P("c.csv"), "k,v\n1,2\n");
        var t = TableLoader.Load(P("c.csv"));
        Assert.Throws<NotSupportedException>(() => ResultWriteBack.Write(P("o.xlsx"), t, true, new MatchResult(), new MatchConfig()));
    }
}
