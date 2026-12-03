using Tally.Core.DocOutput;
using Tally.Core.Documents;
using UglyToad.PdfPig;
using Xunit;

namespace Tally.Tests;

public sealed class PdfMarkupTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallyp").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private string P(string n) => Path.Combine(_dir, n);

    [Fact]
    public void 変更と追加にハイライト_削除はコメントで添付する()
    {
        TestFiles.Pdf(P("old.pdf"), new[] { ("Payment is due in 30 days", 72, 700), ("This clause will be removed", 72, 600), ("Definitions apply here", 72, 500) });
        TestFiles.Pdf(P("new.pdf"), new[] { ("Payment is due in 45 days", 72, 700), ("Definitions apply here", 72, 500), ("A brand new clause is added", 72, 400) });
        var diff = DocDiffer.Compare(DocumentReader.Read(P("old.pdf")), DocumentReader.Read(P("new.pdf")));
        PdfMarkup.Write(P("new.pdf"), P("marked.pdf"), diff);

        using var pdf = PdfDocument.Open(P("marked.pdf"));
        var annots = pdf.GetPage(1).ExperimentalAccess.GetAnnotations().ToList();
        var highlights = annots.Where(a => a.Type.ToString().Contains("Highlight")).ToList();
        Assert.Equal(2, highlights.Count);   // 変更 + 追加
        Assert.Contains(highlights, a => a.Content != null && a.Content.Contains("Payment is due in 30 days"));   // 旧文がコメントに入る
        var note = annots.Single(a => a.Type.ToString().Contains("Text"));
        Assert.Contains("This clause will be removed", note.Content);
        // 元のテキストは変わらず読める
        Assert.Contains("Payment is due in 45 days", pdf.GetPage(1).Text);
    }

    [Fact]
    public void 元PDFは変更せず上書きも拒否する()
    {
        TestFiles.Pdf(P("a.pdf"), new[] { ("Hello world line", 72, 700) });
        TestFiles.Pdf(P("b.pdf"), new[] { ("Hello brave world line", 72, 700) });
        var diff = DocDiffer.Compare(DocumentReader.Read(P("a.pdf")), DocumentReader.Read(P("b.pdf")));
        var before = File.ReadAllBytes(P("b.pdf"));
        PdfMarkup.Write(P("b.pdf"), P("o.pdf"), diff);
        Assert.Equal(before, File.ReadAllBytes(P("b.pdf")));
        Assert.Throws<InvalidOperationException>(() => PdfMarkup.Write(P("b.pdf"), P("b.pdf"), diff));
    }

    [Fact]
    public void 日本語のコメントも保持できる()
    {
        TestFiles.Pdf(P("a.pdf"), new[] { ("Alpha beta gamma delta", 72, 700) });
        TestFiles.Pdf(P("b.pdf"), new[] { ("Alpha beta gamma epsilon", 72, 700) });
        var diff = DocDiffer.Compare(DocumentReader.Read(P("a.pdf")), DocumentReader.Read(P("b.pdf")));
        PdfMarkup.Write(P("b.pdf"), P("o.pdf"), diff);
        using var pdf = PdfDocument.Open(P("o.pdf"));
        Assert.Contains("変更", pdf.GetPage(1).ExperimentalAccess.GetAnnotations().Single().Content);
    }
}
