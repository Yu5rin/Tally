using UglyToad.PdfPig;
using Tally.Core.DocOutput;
using Tally.Core.Documents;
using Xunit;

namespace Tally.Tests;

public sealed class PdfSideBySideTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallysbs").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private string P(string n) => Path.Combine(_dir, n);

    private static string AllText(string path)
    {
        using var d = PdfDocument.Open(path);
        return string.Concat(d.GetPages().Select(p => p.Text));
    }

    [Fact]
    public void 日本語の新旧が左右に並び_文字が取り出せる()
    {
        TestFiles.Docx(P("o.docx"), new[] { "第1条 納期は10日とする。", "第2条 支払は月末とする。", "第3条 削除される条文です。" });
        TestFiles.Docx(P("n.docx"), new[] { "第1条 納期は14日とする。", "第2条 支払は月末とする。", "第4条 追加された条文です。" });
        var c = DocumentComparison.Run(P("o.docx"), P("n.docx"));
        c.Rows[0].Reviewed = true; c.Rows[0].Memo = "確認ずみメモ";
        c.Export(ExportFormat.PdfSideBySide, P("sbs.pdf"));
        var t = AllText(P("sbs.pdf"));
        Assert.Contains("新旧対比", t);
        Assert.Contains("旧版", t);
        Assert.Contains("納期", t);
        Assert.Contains("追加された条文", t);
        Assert.Contains("削除される条文", t);
        Assert.Contains("確認ずみメモ", t);
        Assert.True(new FileInfo(P("sbs.pdf")).Length < 400_000, "使った文字だけを埋め込むので小さいはず");
    }

    [Fact]
    public void 行が多いと複数ページになり_長い段落も欠けずに折り返す()
    {
        var olds = Enumerable.Range(1, 80).Select(i => $"条項{i} 旧い内容の説明です。").ToArray();
        var news = Enumerable.Range(1, 80).Select(i => i == 5 ? "条項5 " + string.Concat(Enumerable.Repeat("非常に長い新しい説明が続きます。", 30)) : $"条項{i} 新しい内容の説明です。").ToArray();
        TestFiles.Docx(P("o.docx"), olds); TestFiles.Docx(P("n.docx"), news);
        var c = DocumentComparison.Run(P("o.docx"), P("n.docx"));
        c.Export(ExportFormat.PdfSideBySide, P("sbs.pdf"));
        using var d = PdfDocument.Open(P("sbs.pdf"));
        Assert.True(d.NumberOfPages >= 2);
        var t = string.Concat(d.GetPages().Select(p => p.Text));
        Assert.Contains("条項80", t);
        // 左右の列は行ごとに交互に描くため、文の連続ではなく、各文字が欠けず出ていることを数える
        foreach (var ch in "非常に長い新しい説明が続きます")
            Assert.True(t.Count(x => x == ch) >= 30, $"「{ch}」が足りない");
        Assert.Equal(30, t.Count(x => x == '非'));
    }

    [Fact]
    public void 差異が無くても出力でき_スライド比較でも出力できる()
    {
        TestFiles.Docx(P("o.docx"), new[] { "同じ文章です。" }); TestFiles.Docx(P("n.docx"), new[] { "同じ文章です。" });
        DocumentComparison.Run(P("o.docx"), P("n.docx")).Export(ExportFormat.PdfSideBySide, P("a.pdf"));
        Assert.Contains("差異は見つかりませんでした", AllText(P("a.pdf")));
        TestFiles.Pptx(P("o.pptx"), true, ("売上報告", "12月の売上は100万円", null), ("旧施策", "旧い説明", null));
        TestFiles.Pptx(P("n.pptx"), true, ("売上報告", "12月の売上は120万円", null), ("ロードマップ", "来期の計画", null));
        DocumentComparison.Run(P("o.pptx"), P("n.pptx")).Export(ExportFormat.PdfSideBySide, P("b.pdf"));
        Assert.Contains("ロードマップ", AllText(P("b.pdf")));
    }

    private static ReportModel Model(IEnumerable<string> warnings, params ReportRow[] rows) => new()
    {
        OldName = "旧.pdf", NewName = "新.pdf", OldModified = new DateTime(2026, 1, 1), NewModified = new DateTime(2026, 1, 2), ComparedAt = new DateTime(2026, 1, 3),
        Counts = new() { ["追加"] = rows.Length }, Rows = rows.ToList(), Warnings = warnings.ToList(),
    };

    [Fact]
    public void 警告が多くてもページの外に出さず_次のページへ続ける()
    {
        var warns = Enumerable.Range(1, 80).Select(i => $"旧版: ページ{i}は文字認識できませんでした");
        PdfSideBySide.Write(P("w.pdf"), Model(warns, new ReportRow { No = 1, Kind = "追加", Location = "本文", New = new() { new ReportRun("追加行", RunMark.Insert) } }));
        using var d = PdfDocument.Open(P("w.pdf"));
        Assert.True(d.NumberOfPages >= 2);
        foreach (var page in d.GetPages())
            foreach (var l in page.Letters)
                Assert.True(l.GlyphRectangle.Bottom >= 0 && l.GlyphRectangle.Top <= page.Height, $"ページの外に描かれた文字: {l.Value}");
        var t = string.Concat(d.GetPages().Select(p => p.Text));
        Assert.Contains("ページ80", t);
        Assert.Contains("種別・場所", t);
    }

    [Fact]
    public void フォントに無い文字は_ゲタに置き換えて_警告の印も豆腐にしない()
    {
        var m = Model(new[] { "旧版: ページ1" }, new ReportRow { No = 1, Kind = "変更", Location = "本文", Old = new() { new ReportRun("😀𠮷 abc ①", RunMark.Delete) }, New = new() { new ReportRun("𩸽を食べる", RunMark.Insert) } });
        PdfSideBySide.Write(P("g.pdf"), m);
        var t = AllText(P("g.pdf"));
        Assert.False(t.Contains((char)0), "字形が無い文字が欠けたまま出ている");
        Assert.False(t.Contains((char)0xFFFD), "化けた文字が出ている");
        Assert.Contains("【警告】", t);
        Assert.Contains("〓", t);       // 字形の無い文字の代わり
        Assert.Contains("を食べる", t);
        Assert.Contains("abc", t);
    }
}
