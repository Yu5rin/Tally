using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using Tally.Core.DocOutput;
using Tally.Core.Documents;
using Xunit;

namespace Tally.Tests;

public sealed class ReportTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallyr").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private string P(string n) => Path.Combine(_dir, n);

    private ReportModel Model()
    {
        TestFiles.Docx(P("old.docx"), new[] { "支払期日は納品後30日以内とする。", "削除される条項です", "第2条 定義の条項です" });
        TestFiles.Docx(P("new.docx"), new[] { "支払期日は納品後45日以内とする。", "第2条 定義の条項です", "第9条 追加条項<br>&です" });
        var r = DocDiffer.Compare(DocumentReader.Read(P("old.docx")), DocumentReader.Read(P("new.docx")));
        return ReportModel.From(r, new DateTime(2026, 12, 3, 10, 0, 0));
    }

    [Fact]
    public void 報告モデルに件数と旧新の文字を持つ()
    {
        var m = Model();
        Assert.Equal((1, 1, 1, 0), (m.Counts["追加"], m.Counts["削除"], m.Counts["変更"], m.Counts["移動"]));
        var chg = m.Rows.Single(r => r.Kind == "変更");
        Assert.Contains(chg.Old, x => x.Mark == RunMark.Delete && x.Text == "30");
        Assert.Contains(chg.New, x => x.Mark == RunMark.Insert && x.Text == "45");
    }

    [Fact]
    public void HTMLは表紙と差分を含みタグをエスケープする()
    {
        var html = ReportWriters.ToHtml(Model());
        Assert.Contains("old.docx", html);
        Assert.Contains("比較日時", html);
        Assert.Contains("<del", html);
        Assert.Contains("<ins", html);
        Assert.Contains("&lt;br&gt;&amp;", html);   // 本文中の記号は文字として出る
        Assert.DoesNotContain("追加条項<br>&です", html);
    }

    [Fact]
    public void マークの色は設定で変えられる()
    {
        var html = ReportWriters.ToHtml(Model(), new MarkupStyle { AddColor = "00AA00", DeleteColor = "AA00AA" });
        Assert.Contains("#00AA00", html);
        Assert.Contains("#AA00AA", html);
    }

    [Fact]
    public void Excelの新旧対照表()
    {
        ReportWriters.WriteExcel(P("t.xlsx"), Model());
        using var wb = new XLWorkbook(P("t.xlsx"));
        Assert.Equal(new[] { "表紙", "新旧対照表" }, wb.Worksheets.Select(w => w.Name).ToArray());
        var ws = wb.Worksheet("新旧対照表");
        Assert.Equal("種別", ws.Cell(1, 2).GetString());
        Assert.Equal(4, ws.LastRowUsed()!.RowNumber());   // 見出し + 3件
        var change = Enumerable.Range(2, 3).Single(r => ws.Cell(r, 2).GetString() == "変更");
        Assert.Contains("30", ws.Cell(change, 4).GetString());
        Assert.Contains("45", ws.Cell(change, 5).GetString());
    }

    [Fact]
    public void Wordの新旧対照表は開ける()
    {
        ReportWriters.WriteWord(P("t.docx"), Model());
        var d = DocumentReader.Read(P("t.docx"));
        Assert.Contains(d.Blocks, b => b.Text == "新旧対照表");
        Assert.Contains(d.Blocks, b => b.Kind == BlockKind.TableCell && b.Text == "変更");
        using var wd = WordprocessingDocument.Open(P("t.docx"), false);
        var errors = new DocumentFormat.OpenXml.Validation.OpenXmlValidator().Validate(wd).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(e => e.Description + " @ " + e.Path?.XPath)));
    }

    [Fact]
    public void スライド比較も報告モデルにできる()
    {
        TestFiles.Pptx(P("a.pptx"), ("売上報告", "12月の売上は100万円", null), ("旧施策", "旧い施策の説明です", null));
        TestFiles.Pptx(P("b.pptx"), ("売上報告", "12月の売上は120万円", null), ("ロードマップ", "来期のスケジュールと体制", null));
        var m = ReportModel.From(SlideDiffer.Compare(DocumentReader.Read(P("a.pptx")), DocumentReader.Read(P("b.pptx"))), DateTime.Now);
        Assert.Equal(1, m.Counts["追加されたスライド"]);
        Assert.Equal(1, m.Counts["削除されたスライド"]);
        Assert.Contains(m.Rows, r => r.Kind == "内容が変わったスライド" && r.New.Any(x => x.Mark == RunMark.Insert));
    }
}
