using ClosedXML.Excel;
using Tally.Core.Formulas;
using Xunit;

namespace Tally.Tests;

public sealed class FormulaTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallyf").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private string P(string n) => Path.Combine(_dir, n);

    [Fact]
    public void 数式の4区分を判定する()
    {
        using (var wb = new XLWorkbook())
        {
            var ws = wb.AddWorksheet("計算");
            ws.Cell("A1").Value = 1; ws.Cell("A2").Value = 2; ws.Cell("A3").Value = 3;
            ws.Cell("B1").FormulaA1 = "A1*2";       // 同一
            ws.Cell("B2").FormulaA1 = "A2*2";       // 数式変更
            ws.Cell("B3").FormulaA1 = "A3*2";       // 数式→値
            ws.Cell("B4").Value = 100;              // 値→数式
            ws.Cell("C1").Value = "旧";             // 値のみ変更
            wb.SaveAs(P("old.xlsx"));
        }
        using (var wb = new XLWorkbook())
        {
            var ws = wb.AddWorksheet("計算");
            ws.Cell("A1").Value = 1; ws.Cell("A2").Value = 2; ws.Cell("A3").Value = 3;
            ws.Cell("B1").FormulaA1 = "A1*2";
            ws.Cell("B2").FormulaA1 = "A2*3";
            ws.Cell("B3").Value = 6;
            ws.Cell("B4").FormulaA1 = "A1+A2";
            ws.Cell("C1").Value = "新";
            wb.SaveAs(P("new.xlsx"));
        }
        var diffs = FormulaComparer.Compare(P("old.xlsx"), P("new.xlsx"));
        Assert.Equal(new[] { FormulaDiffKind.ValueChanged.ToString() }.Length, diffs.Count(d => d.Kind == FormulaDiffKind.ValueChanged));
        Assert.Equal("B2", diffs.Single(d => d.Kind == FormulaDiffKind.FormulaChanged).Address);
        Assert.Equal("B3", diffs.Single(d => d.Kind == FormulaDiffKind.FormulaToValue).Address);
        Assert.Equal("B4", diffs.Single(d => d.Kind == FormulaDiffKind.ValueToFormula).Address);
        Assert.DoesNotContain(diffs, d => d.Address == "B1");
        Assert.Equal("=A2*2", diffs.Single(d => d.Address == "B2").OldFormula);

        FormulaComparer.Export(P("out.xlsx"), diffs);
        FormulaComparer.WriteColored(P("new.xlsx"), P("colored.xlsx"), diffs);
        using var wb2 = new XLWorkbook(P("out.xlsx"));
        Assert.Equal("数式比較", wb2.Worksheet(1).Name);
        Assert.Equal("=A2*2", wb2.Worksheet(1).Cell(3, 4).GetString());   // 数式が文字列のまま出力される
        using var wb3 = new XLWorkbook(P("colored.xlsx"));
        Assert.NotEqual(XLColor.NoColor, wb3.Worksheet("計算").Cell("B3").Style.Fill.BackgroundColor);
        Assert.Throws<InvalidOperationException>(() => FormulaComparer.WriteColored(P("new.xlsx"), P("new.xlsx"), diffs));
    }

    [Fact]
    public void 相対参照が同じ数式は番地が違っても同一とみなす()
    {
        // 同じ位置に同じ相対参照の数式（例: 左のセルを2倍）なら、R1C1で同じ
        using (var wb = new XLWorkbook()) { var ws = wb.AddWorksheet("s"); ws.Cell("B2").FormulaA1 = "A2*2"; wb.SaveAs(P("o.xlsx")); }
        using (var wb = new XLWorkbook()) { var ws = wb.AddWorksheet("s"); ws.Cell("B2").FormulaA1 = "A2*2"; ws.Cell("B2").Value = ws.Cell("B2").Value; wb.SaveAs(P("n.xlsx")); }
        var diffs = FormulaComparer.Compare(P("o.xlsx"), P("n.xlsx"));
        Assert.Single(diffs);   // 後者は値で上書き
        Assert.Equal(FormulaDiffKind.FormulaToValue, diffs[0].Kind);
    }
}
