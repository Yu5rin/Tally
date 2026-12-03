using System.Text;
using ClosedXML.Excel;
using LoadOptions = Tally.Core.Models.LoadOptions;
using Tally.Core.Matching;
using Tally.Core.Output;
using Tally.Core.Reading;
using Xunit;

namespace Tally.Tests;

public sealed class IoTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tally").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private string P(string n) => Path.Combine(_dir, n);

    static IoTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    [Fact]
    public void ShiftJisのCSVを自動判定で読める()
    {
        File.WriteAllBytes(P("a.csv"), Encoding.GetEncoding(932).GetBytes("工番,数量\nK1,10\nK2,20\n"));
        var t = TableLoader.Load(P("a.csv"));
        Assert.Equal(new[] { "工番", "数量" }, t.Headers);
        Assert.Equal(2, t.Rows.Count);
        Assert.Equal("K2", t.Cell(1, 0));
    }

    [Fact]
    public void UTF8_BOM付きとタブ区切りを読める()
    {
        File.WriteAllText(P("b.tsv"), "工番\t数量\nK1\t10\n", new UTF8Encoding(true));
        var t = TableLoader.Load(P("b.tsv"));
        Assert.Equal("K1", t.Cell(0, 0));
        Assert.Equal("10", t.Cell(0, 1));
    }

    [Fact]
    public void 見出し行の位置と最終行を指定できる()
    {
        File.WriteAllText(P("c.csv"), "表題,\n工番,数量\nK1,1\nK2,2\n合計,3\n", new UTF8Encoding(false));
        var t = TableLoader.Load(P("c.csv"), new LoadOptions { HeaderRow = 2, LastRow = 4 });
        Assert.Equal(2, t.Rows.Count);
        Assert.Equal("K2", t.Cell(1, 0));
    }

    [Fact]
    public void Excelを読み込み結合セルを展開する()
    {
        using (var wb = new XLWorkbook())
        {
            var ws = wb.AddWorksheet("計画");
            ws.Cell(1, 1).Value = "区分"; ws.Cell(1, 2).Value = "数量"; ws.Cell(1, 3).Value = "日付";
            ws.Cell(2, 1).Value = "A"; ws.Range(2, 1, 3, 1).Merge();
            ws.Cell(2, 2).Value = 10; ws.Cell(3, 2).Value = 2.5;
            ws.Cell(2, 3).Value = new DateTime(2026, 12, 3);
            wb.AddWorksheet("別").Cell(1, 1).Value = "x";
            wb.SaveAs(P("d.xlsx"));
        }
        var t = TableLoader.Load(P("d.xlsx"), new LoadOptions { SheetName = "計画" });
        Assert.Equal("A", t.Cell(1, 0));          // 結合セルの展開
        Assert.Equal("10", t.Cell(0, 1));
        Assert.Equal("2.5", t.Cell(1, 1));
        Assert.Equal("2026-12-03", t.Cell(0, 2));
        Assert.Equal(new[] { "計画", "別" }, TableLoader.GetSheetNames(P("d.xlsx")));
    }

    [Fact]
    public void Excelで開いたままでも読める()
    {
        using (var wb = new XLWorkbook()) { wb.AddWorksheet("s").Cell(1, 1).Value = "h"; wb.SaveAs(P("e.xlsx")); }
        using var held = new FileStream(P("e.xlsx"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        Assert.Equal("h", TableLoader.Load(P("e.xlsx")).Headers[0]);
    }

    [Fact]
    public void 読み込みは元ファイルを変更しない()
    {
        File.WriteAllText(P("f.csv"), "k,v\n1,2\n");
        var before = File.GetLastWriteTimeUtc(P("f.csv"));
        TableLoader.Load(P("f.csv"));
        Assert.Equal(before, File.GetLastWriteTimeUtc(P("f.csv")));
    }

    [Fact]
    public void 結果をExcelに出力できる()
    {
        File.WriteAllText(P("a.csv"), "工番,数量\nK1,10\nK2,20\nK3,30\n");
        File.WriteAllText(P("b.csv"), "工番,数量\nK1,10\nK2,25\nK4,40\n");
        var a = TableLoader.Load(P("a.csv")); var b = TableLoader.Load(P("b.csv"));
        var cfg = new MatchConfig
        {
            KeyColsA = { 0 }, KeyColsB = { 0 },
            Pairs = { new ColumnPair { ColA = 1, ColB = 1, Name = "数量", Method = CompareMethod.Number } },
        };
        var res = TableMatcher.Match(a, b, cfg);
        ResultExporter.Export(P("out.xlsx"), a, b, cfg, res, new DateTime(2026, 12, 3, 9, 0, 0));

        using var wb = new XLWorkbook(P("out.xlsx"));
        Assert.Equal(new[] { "サマリー", "全件", "相違", "Aのみ", "Bのみ", "要確認", "確認記録" }, wb.Worksheets.Select(w => w.Name).ToArray());
        var diff = wb.Worksheet("相違");
        Assert.Equal("K2", diff.Cell(2, 1).GetString());
        Assert.Equal(5m, diff.Cell(2, 4).GetValue<decimal>());   // 差分 B−A
        Assert.Equal("K3", wb.Worksheet("Aのみ").Cell(2, 1).GetString());
        Assert.Equal("K4", wb.Worksheet("Bのみ").Cell(2, 1).GetString());
        Assert.Equal("相違", wb.Worksheet("全件").Cell(3, 1).GetString());
    }

    [Fact]
    public void 既定のファイル名()
    {
        Assert.Equal("照合結果_計画_vs_実績_20261203_0900.xlsx",
            ResultExporter.DefaultFileName("計画.xlsx", "実績.csv", new DateTime(2026, 12, 3, 9, 0, 0)));
    }
}

public sealed class CsvEdgeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tally").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void 空行があっても見出し行の位置は物理行番号どおり()
    {
        var p = Path.Combine(_dir, "a.csv");
        File.WriteAllText(p, "表題\n\n工番,数量\nK1,1\nK2,2\n");
        var t = TableLoader.Load(p, new Tally.Core.Models.LoadOptions { HeaderRow = 3 });
        Assert.Equal(new[] { "工番", "数量" }, t.Headers);
        Assert.Equal(2, t.Rows.Count);
    }

    [Fact]
    public void タブ区切りで金額にカンマがあってもタブと判定する()
    {
        var p = Path.Combine(_dir, "x.txt");
        File.WriteAllText(p, "工番\t金額\nK1\t1,000,000\nK2\t2,000\n");
        var t = TableLoader.Load(p);
        Assert.Equal(new[] { "工番", "金額" }, t.Headers);
        Assert.Equal("1,000,000", t.Cell(0, 1));
    }
}
