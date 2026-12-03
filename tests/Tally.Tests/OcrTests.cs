using Tally.Core.DocOutput;
using Tally.Core.Documents;
using Xunit;

namespace Tally.Tests;

public sealed class OcrTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallyo").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private string P(string n) => Path.Combine(_dir, n);

    private sealed class Fake(Func<int, double, double, IReadOnlyList<PdfWord>> f, string? failOpen = null) : IPdfOcr
    {
        public List<(int Page, double W, double H)> Calls { get; } = new();
        public int Opened, Disposed; public int BytesLength;
        public IPdfOcrSession Open(byte[] pdf)
        {
            if (failOpen != null) throw new OcrUnavailableException(failOpen);
            Opened++; BytesLength = pdf.Length; return new Session(this);
        }
        private sealed class Session(Fake o) : IPdfOcrSession
        {
            public IReadOnlyList<PdfWord> Recognize(int page, double w, double h) { o.Calls.Add((page, w, h)); return o.F(page, w, h); }
            public void Dispose() => o.Disposed++;
        }
        internal Func<int, double, double, IReadOnlyList<PdfWord>> F => f;
    }

    private static Fake Words(params PdfWord[] w) => new((_, _, _) => w);

    // 1ページ目: 文字あり、2ページ目: 文字なし（スキャンされたページ）
    private string MakePdf() { TestFiles.Pdf(P("s.pdf"), new[] { ("Hello world text", 72, 700) }, Array.Empty<(string, int, int)>()); return P("s.pdf"); }

    [Fact]
    public void 画像上の位置はPdfPigと同じ座標へ直る_回転は考えない()
    {
        // ページ 600x800pt、画像は 3600x4800px。画像の左上(600,400) 幅300 高100
        var b = OcrGeometry.ToPdfBox(600, 400, 300, 100, 3600, 4800, 600, 800);
        Assert.Equal((100.0, 716.6667, 50.0, 16.6667), (Math.Round(b.X, 4), Math.Round(b.Y, 4), Math.Round(b.W, 4), Math.Round(b.H, 4)));   // 下端 = 800 − (400+100)×800/4800
        // 表示の左上隅の単語は、ページ上端（Y が大きい側）に来る
        var top = OcrGeometry.ToPdfBox(0, 0, 325, 65, 2600, 1950, 800, 600);
        Assert.Equal(new Box(0, 580, 100, 20), new Box(Math.Round(top.X, 4), Math.Round(top.Y, 4), Math.Round(top.W, 4), Math.Round(top.H, 4)));
    }

    [Theory]
    [InlineData(0, 595, 842)]
    [InlineData(90, 842, 595)]
    [InlineData(180, 595, 842)]
    [InlineData(270, 842, 595)]
    public void 回転したページでもPdfPigの幅高さ_表示の向き_をそのままOCRに渡す(int rotate, double w, double h)
    {
        TestFiles.PdfRotated(P("r.pdf"), rotate, Array.Empty<(string, int, int)>());
        var ocr = Words(new PdfWord("文字", new Box(10, 10, 20, 20)));
        PdfExtractor.Read(P("r.pdf"), ocr);
        var call = Assert.Single(ocr.Calls);
        Assert.Equal((1, w, h), (call.Page, call.W, call.H));   // PdfPig 0.1.9 の実測（Rotate 90/270 で縦横が入れ替わる）
    }

    [Fact]
    public void 文字の無いページだけOCRし_結果にOCRの印を付け_接続は1回で閉じる()
    {
        var ocr = Words(new PdfWord("スキャン", new Box(100, 500, 80, 20)), new PdfWord("文書", new Box(185, 500, 40, 20)));
        var d = PdfExtractor.Read(MakePdf(), ocr);
        Assert.Equal(new[] { 2 }, ocr.Calls.Select(c => c.Page).ToArray());   // 文字のあるページはOCRしない
        Assert.Equal((1, 1), (ocr.Opened, ocr.Disposed));
        Assert.True(ocr.BytesLength > 0);
        var t = d.Blocks.Single(b => b.Page == 1); Assert.False(t.IsOcr);
        var o = d.Blocks.Single(b => b.Page == 2);
        Assert.True(o.IsOcr); Assert.Equal("スキャン文書", o.Text); Assert.Contains("OCR", o.Location);
        Assert.Equal(new Box(100, 500, 125, 20), o.Box);
        Assert.Empty(d.Warnings);
    }

    [Fact]
    public void OCRが無い場合は黙って空にせず警告する()
    {
        var d = PdfExtractor.Read(MakePdf());
        Assert.Contains(d.Warnings, w => w.Contains("2ページ") && w.Contains("OCR"));
        Assert.DoesNotContain(d.Blocks, b => b.Page == 2);
    }

    [Fact]
    public void OCRが使えないときは理由を1回だけ書き_読み込みは続ける()
    {
        TestFiles.Pdf(P("m.pdf"), new[] { ("Hello world text", 72, 700) }, Array.Empty<(string, int, int)>(), Array.Empty<(string, int, int)>());
        var d = PdfExtractor.Read(P("m.pdf"), new Fake((_, _, _) => Array.Empty<PdfWord>(), failOpen: "日本語の言語パックがありません"));
        Assert.Single(d.Warnings, w => w.Contains("言語パック"));
        Assert.Contains(d.Warnings, w => w.Contains("3ページ"));
        Assert.Single(d.Blocks);
    }

    [Fact]
    public void ページ単位のOCR失敗は警告にして_ほかのページは読み続ける()
    {
        TestFiles.Pdf(P("m.pdf"), new[] { ("Hello world text", 72, 700) }, Array.Empty<(string, int, int)>(), Array.Empty<(string, int, int)>());
        var ocr = new Fake((p, _, _) => p == 2 ? throw new IOException("壊れたページ") : new[] { new PdfWord("三ページ目", new Box(50, 50, 100, 20)) });
        var d = PdfExtractor.Read(P("m.pdf"), ocr);
        Assert.Contains(d.Warnings, w => w.Contains("2ページ") && w.Contains("壊れたページ"));
        Assert.Contains(d.Blocks, b => b.Page == 3 && b.IsOcr);   // 3ページ目は読めている
        Assert.Contains(d.Blocks, b => b.Page == 1);              // 文字のページも落とさない
    }

    [Fact]
    public void 認識結果が空なら白紙の可能性を知らせる()
    {
        var d = PdfExtractor.Read(MakePdf(), new Fake((_, _, _) => Array.Empty<PdfWord>()));
        Assert.Contains(d.Warnings, w => w.Contains("2ページ") && w.Contains("認識できません"));
    }

    [Fact]
    public void 画像が主で文字が少しだけのページはOCRで置き換えず警告する()
    {
        TestFiles.PdfWithFullPageImage(P("img.pdf"), "Page 2 of 10");
        var ocr = Words(new PdfWord("誤認識", new Box(0, 0, 10, 10)));
        var d = PdfExtractor.Read(P("img.pdf"), ocr);
        Assert.Empty(ocr.Calls);                                       // 文字のレイヤーをOCR結果で置き換えない
        Assert.Contains(d.Warnings, w => w.Contains("1ページ") && w.Contains("画像が主"));
        Assert.Contains(d.Blocks, b => b.Text.Contains("Page 2 of 10") && !b.IsOcr);
    }

    [Fact]
    public void DocumentReaderの設定したOCRが使われる()
    {
        var saved = DocumentReader.Ocr;
        DocumentReader.Ocr = Words(new PdfWord("画像の文字", new Box(50, 50, 100, 20)));
        try { Assert.Contains(DocumentReader.Read(MakePdf()).Blocks, b => b.IsOcr && b.Text == "画像の文字"); }
        finally { DocumentReader.Ocr = saved; }
    }

    [Fact]
    public void 警告はHTML_Excel_Wordのレポートに載る()
    {
        TestFiles.Pdf(P("o.pdf"), new[] { ("Hello world text", 72, 700) }, Array.Empty<(string, int, int)>());
        TestFiles.Pdf(P("n.pdf"), new[] { ("Hello world text!", 72, 700) });
        var diff = DocDiffer.Compare(DocumentReader.Read(P("o.pdf")), DocumentReader.Read(P("n.pdf")), new DocCompareOptions());
        var m = ReportModel.From(diff, new DateTime(2026, 12, 3));
        Assert.Contains(m.Warnings, w => w.StartsWith("旧版:") && w.Contains("2ページ"));
        Assert.Contains("2ページ", ReportWriters.ToHtml(m));
        ReportWriters.WriteExcel(P("r.xlsx"), m);
        using (var wb = new ClosedXML.Excel.XLWorkbook(P("r.xlsx")))
            Assert.Contains(wb.Worksheet("表紙").CellsUsed().Select(c => c.GetString()), t => t.Contains("2ページ"));
        ReportWriters.WriteWord(P("r.docx"), m);
        using var d = DocumentFormat.OpenXml.Packaging.WordprocessingDocument.Open(P("r.docx"), false);
        Assert.Contains("2ページ", d.MainDocumentPart!.Document.InnerText);
    }
}
