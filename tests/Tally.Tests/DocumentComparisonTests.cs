using Tally.Core.Documents;
using Xunit;

namespace Tally.Tests;

public sealed class DocumentComparisonTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallydc").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private string P(string n) => Path.Combine(_dir, n);

    private void Docx()
    {
        TestFiles.Docx(P("old.docx"), new[] { "第1条 納期は10日とする。", "第2条 支払は月末とする。", "第3条 削除される条文です。" });
        TestFiles.Docx(P("new.docx"), new[] { "第1条 納期は14日とする。", "第2条 支払は月末とする。", "第4条 追加された条文です。" });
    }

    private void Pptx()
    {
        TestFiles.Pptx(P("old.pptx"), true, ("売上報告", "12月の売上は100万円", null), ("旧施策", "旧い説明", null));
        TestFiles.Pptx(P("new.pptx"), true, ("売上報告", "12月の売上は120万円", null), ("ロードマップ", "来期の計画", null));
    }

    [Fact]
    public void Wordどうしは文書比較になり_一覧と出力形式が揃う()
    {
        Docx();
        var c = DocumentComparison.Run(P("old.docx"), P("new.docx"), now: new DateTime(2026, 12, 3));
        Assert.False(c.IsSlides);
        Assert.True(c.Count >= 2);
        Assert.Equal(c.Count, c.Report().Rows.Count);
        Assert.Contains(ExportFormat.WordTrackedChanges, c.AvailableExports);
        Assert.DoesNotContain(ExportFormat.PowerPointMarked, c.AvailableExports);
        Assert.All(c.Rows, r => Assert.False(string.IsNullOrEmpty(r.Preview)));
    }

    [Fact]
    public void 確認済みとメモは出力に反映される()
    {
        Docx();
        var c = DocumentComparison.Run(P("old.docx"), P("new.docx"));
        c.Rows[0].Reviewed = true; c.Rows[0].Memo = "確認OK";
        Assert.Equal(c.Count - 1, c.UnreviewedCount);
        Assert.True(c.Report().Rows[0].Reviewed);
        Assert.Equal("確認OK", c.Report().Rows[0].Memo);
        foreach (var f in c.AvailableExports)
        {
            var dest = P("out" + (int)f + DocumentComparison.Extension(f));
            c.Export(f, dest);
            Assert.True(new FileInfo(dest).Length > 0, f.ToString());
        }
    }

    [Fact]
    public void スライドはスライド比較になり_行ごとの確認済みが元の差分へ書き戻る()
    {
        Pptx();
        var c = DocumentComparison.Run(P("old.pptx"), P("new.pptx"));
        Assert.True(c.IsSlides);
        Assert.Equal(c.Report().Rows.Count, c.Count);
        Assert.Contains(ExportFormat.PowerPointMarked, c.AvailableExports);
        var last = c.Rows[^1];
        last.Reviewed = true; last.Memo = "メモ";
        Assert.True(c.Report().Rows[^1].Reviewed);
        Assert.Equal("メモ", c.Report().Rows[^1].Memo);
        Assert.Equal(c.Count - c.Rows.Count(r => r.Reviewed), c.UnreviewedCount);
        c.Export(ExportFormat.PowerPointMarked, P("marked.pptx"));
        Assert.True(File.Exists(P("marked.pptx")));
    }

    [Fact]
    public void 元ファイルへの出力と同一ファイルの比較と未対応形式は拒否する()
    {
        Docx();
        var c = DocumentComparison.Run(P("old.docx"), P("new.docx"));
        Assert.Throws<InvalidOperationException>(() => c.Export(ExportFormat.Html, P("new.docx")));
        Assert.Throws<InvalidOperationException>(() => c.Export(ExportFormat.PdfAnnotated, P("x.pdf")));
        Assert.Throws<InvalidOperationException>(() => DocumentComparison.Run(P("old.docx"), P("old.docx")));
        Assert.Throws<FileNotFoundException>(() => DocumentComparison.Run(P("none.docx"), P("new.docx")));
    }

    [Fact]
    public void スライドの1行だけ確認済みにしても_同じスライドの他の行へ波及しない()
    {
        TestFiles.Pptx(P("o.pptx"), true, ("売上報告", "12月の売上は100万円", null), ("B", "b", null));
        TestFiles.Pptx(P("n.pptx"), true, ("B", "b", null), ("売上速報", "12月の売上は120万円", null));
        var c = DocumentComparison.Run(P("o.pptx"), P("n.pptx"));
        Assert.True(c.Count >= 3);
        c.Rows[0].Reviewed = true; c.Rows[0].Memo = "row0only";
        Assert.Equal(c.Count - 1, c.UnreviewedCount);
        var rep = c.Report().Rows;
        Assert.True(rep[0].Reviewed);
        Assert.Equal("row0only", rep[0].Memo);
        Assert.All(rep.Skip(1), r => { Assert.False(r.Reviewed); Assert.Equal("", r.Memo); });
    }
}
