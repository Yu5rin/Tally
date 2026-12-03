using Tally.Core.Documents;
using Xunit;

namespace Tally.Tests;

public sealed class OcrTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallyo").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private string P(string n) => Path.Combine(_dir, n);

    private sealed class Fake(Func<int, IReadOnlyList<PdfWord>> f) : IPdfOcr
    {
        public List<int> Pages { get; } = new();
        public IReadOnlyList<PdfWord> Recognize(string pdfPath, int pageNumber, double w, double h, int rot) { Pages.Add(pageNumber); return f(pageNumber); }
    }

    // 1ページ目: 文字あり、2ページ目: 文字なし（スキャンされたページ）
    private string MakePdf() { TestFiles.Pdf(P("s.pdf"), new[] { ("Hello world text", 72, 700) }, Array.Empty<(string, int, int)>()); return P("s.pdf"); }

    [Fact]
    public void 画像上の位置はPDF座標へ回転ごとに正しく直る()
    {
        // ページ 600x800pt、画像は 6x8 倍の 3600x4800px（回転なし）。画像の左上(600,400) 幅300 高100
        var b0 = OcrGeometry.ToPdfBox(600, 400, 300, 100, 3600, 4800, 600, 800, 0);
        Assert.Equal((100.0, 716.6667), (Math.Round(b0.X, 4), Math.Round(b0.Y, 4)));   // 下端 = 800 − (400+100)×800/4800
        Assert.Equal((50.0, 16.6667), (Math.Round(b0.W, 4), Math.Round(b0.H, 4)));

        // 90度: 表示は 800x600。表示の左上の点(0,0)は、元ページの左下(0,0)
        var b90 = OcrGeometry.ToPdfBox(0, 0, 80, 60, 800, 600, 600, 800, 90);
        Assert.Equal(new Box(0, 0, 60, 80), new Box(Math.Round(b90.X, 6), Math.Round(b90.Y, 6), Math.Round(b90.W, 6), Math.Round(b90.H, 6)));

        // 180度: 表示の左上は、元ページの右下（x=600側、y=0側）
        var b180 = OcrGeometry.ToPdfBox(0, 0, 60, 80, 600, 800, 600, 800, 180);
        Assert.Equal(new Box(540, 0, 60, 80), b180);

        // 270度（時計回り270度＝反時計回り90度）: 表示(800x600)の左上の点は、元ページの右上(600,800)
        var b270 = OcrGeometry.ToPdfBox(0, 0, 80, 60, 800, 600, 600, 800, 270);
        Assert.Equal(new Box(540, 720, 60, 80), new Box(Math.Round(b270.X, 6), Math.Round(b270.Y, 6), Math.Round(b270.W, 6), Math.Round(b270.H, 6)));
    }

    [Fact]
    public void 文字の無いページだけOCRし_結果にOCRの印を付ける()
    {
        var ocr = new Fake(p => new[] { new PdfWord("スキャン", new Box(100, 500, 80, 20)), new PdfWord("文書", new Box(185, 500, 40, 20)) });
        var d = PdfExtractor.Read(MakePdf(), ocr);
        Assert.Equal(new[] { 2 }, ocr.Pages);                          // 文字のあるページはOCRしない
        var t = d.Blocks.Where(b => b.Page == 1).Single(); Assert.False(t.IsOcr);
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
        var ocr = new Fake(_ => throw new OcrUnavailableException("日本語の言語パックがありません"));
        var d = PdfExtractor.Read(P("m.pdf"), ocr);
        Assert.Equal(new[] { 2 }, ocr.Pages);                           // 失敗後は以降のページでOCRを呼ばない
        Assert.Single(d.Warnings, w => w.Contains("言語パック"));
        Assert.Contains(d.Warnings, w => w.Contains("3ページ"));
        Assert.Single(d.Blocks);
    }

    [Fact]
    public void 認識結果が空なら白紙の可能性を知らせる()
    {
        var d = PdfExtractor.Read(MakePdf(), new Fake(_ => Array.Empty<PdfWord>()));
        Assert.Contains(d.Warnings, w => w.Contains("2ページ") && w.Contains("認識できません"));
    }

    [Fact]
    public void DocumentReaderの設定したOCRが使われる()
    {
        var saved = DocumentReader.Ocr;
        DocumentReader.Ocr = new Fake(_ => new[] { new PdfWord("画像の文字", new Box(50, 50, 100, 20)) });
        try { Assert.Contains(DocumentReader.Read(MakePdf()).Blocks, b => b.IsOcr && b.Text == "画像の文字"); }
        finally { DocumentReader.Ocr = saved; }
    }
}
