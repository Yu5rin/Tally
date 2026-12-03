using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace Tally.Tests;

/// <summary>テスト用に docx / pptx / PDF を生成する。</summary>
internal static class TestFiles
{
    public static void Docx(string path, string[] paragraphs, string[][]? table = null, string? header = null, string? footer = null, string? footnote = null, string? textBox = null)
    {
        using var wd = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = wd.AddMainDocumentPart();
        main.Document = new W.Document(new W.Body());
        var body = main.Document.Body!;
        foreach (var t in paragraphs) body.Append(Para(t));
        if (textBox != null)
        {
            var host = Para("ホスト段落");
            host.Append(new W.Run
            {
                InnerXml = "<w:pict xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:v=\"urn:schemas-microsoft-com:vml\">"
                         + "<v:shape><v:textbox><w:txbxContent><w:p><w:r><w:t>" + textBox + "</w:t></w:r></w:p></w:txbxContent></v:textbox></v:shape></w:pict>",
            });
            body.Append(host);
        }
        if (table != null)
        {
            var tbl = new W.Table(new W.TableProperties(), new W.TableGrid(table[0].Select(_ => new W.GridColumn()).ToArray()));
            foreach (var r in table) tbl.Append(new W.TableRow(r.Select(c => new W.TableCell(Para(c)))));
            body.Append(tbl);
        }
        if (header != null)
        {
            var hp = main.AddNewPart<HeaderPart>();
            hp.Header = new W.Header(Para(header));
        }
        if (footer != null)
        {
            var fp = main.AddNewPart<FooterPart>();
            fp.Footer = new W.Footer(Para(footer));
        }
        if (footnote != null)
        {
            var np = main.AddNewPart<FootnotesPart>();
            np.Footnotes = new W.Footnotes(
                new W.Footnote { Type = W.FootnoteEndnoteValues.Separator, Id = -1 },
                new W.Footnote(Para(footnote)) { Id = 1 });
        }
        main.Document.Save();
    }

    public static W.Paragraph Para(string text) => new(new W.Run(new W.Text(text) { Space = SpaceProcessingModeValues.Preserve }));

    /// <summary>スライドごとに (タイトル, 本文) と、任意で表・ノート・位置を持つpptx。</summary>
    public static void Pptx(string path, params (string Title, string Body, string? Notes)[] slides) => Pptx(path, false, slides);

    public static void Pptx(string path, bool withLayout, params (string Title, string Body, string? Notes)[] slides)
    {
        using var pd = PresentationDocument.Create(path, PresentationDocumentType.Presentation);
        var pp = pd.AddPresentationPart();
        pp.Presentation = new P.Presentation(new P.SlideIdList());
        uint id = 256;
        SlideLayoutPart? layout = null;
        if (withLayout)
        {
            var master = pp.AddNewPart<SlideMasterPart>();
            layout = master.AddNewPart<SlideLayoutPart>();
            layout.AddPart(master);
            master.SlideMaster = new P.SlideMaster(new P.CommonSlideData(new P.ShapeTree(
                new P.NonVisualGroupShapeProperties(new P.NonVisualDrawingProperties { Id = 1, Name = "" }, new P.NonVisualGroupShapeDrawingProperties(), new P.ApplicationNonVisualDrawingProperties()),
                new P.GroupShapeProperties())),
                new P.ColorMap { Background1 = A.ColorSchemeIndexValues.Light1, Text1 = A.ColorSchemeIndexValues.Dark1, Background2 = A.ColorSchemeIndexValues.Light2, Text2 = A.ColorSchemeIndexValues.Dark2, Accent1 = A.ColorSchemeIndexValues.Accent1, Accent2 = A.ColorSchemeIndexValues.Accent2, Accent3 = A.ColorSchemeIndexValues.Accent3, Accent4 = A.ColorSchemeIndexValues.Accent4, Accent5 = A.ColorSchemeIndexValues.Accent5, Accent6 = A.ColorSchemeIndexValues.Accent6, Hyperlink = A.ColorSchemeIndexValues.Hyperlink, FollowedHyperlink = A.ColorSchemeIndexValues.FollowedHyperlink });
            layout.SlideLayout = new P.SlideLayout(new P.CommonSlideData(new P.ShapeTree(
                new P.NonVisualGroupShapeProperties(new P.NonVisualDrawingProperties { Id = 1, Name = "" }, new P.NonVisualGroupShapeDrawingProperties(), new P.ApplicationNonVisualDrawingProperties()),
                new P.GroupShapeProperties())));
        }
        foreach (var (title, body, notes) in slides)
        {
            var sp = pp.AddNewPart<SlidePart>();
            if (layout != null) sp.AddPart(layout);
            var tree = new P.ShapeTree(
                new P.NonVisualGroupShapeProperties(new P.NonVisualDrawingProperties { Id = 1, Name = "" }, new P.NonVisualGroupShapeDrawingProperties(), new P.ApplicationNonVisualDrawingProperties()),
                new P.GroupShapeProperties());
            tree.Append(Shape(2, "タイトル 1", title, true, 0, 0, 720, 80));
            tree.Append(Shape(3, "本文 2", body, false, 36, 100, 648, 300));
            sp.Slide = new P.Slide(new P.CommonSlideData(tree));
            if (notes != null)
            {
                var np = sp.AddNewPart<NotesSlidePart>();
                var ntree = new P.ShapeTree(
                    new P.NonVisualGroupShapeProperties(new P.NonVisualDrawingProperties { Id = 1, Name = "" }, new P.NonVisualGroupShapeDrawingProperties(), new P.ApplicationNonVisualDrawingProperties()),
                    new P.GroupShapeProperties());
                ntree.Append(Shape(2, "ノート", notes, false, 0, 0, 100, 100));
                np.NotesSlide = new P.NotesSlide(new P.CommonSlideData(ntree));
            }
            pp.Presentation.SlideIdList!.Append(new P.SlideId { Id = id++, RelationshipId = pp.GetIdOfPart(sp) });
        }
        pp.Presentation.Save();
    }

    private static P.Shape Shape(uint id, string name, string text, bool title, long xPt, long yPt, long wPt, long hPt)
    {
        var app = new P.ApplicationNonVisualDrawingProperties();
        if (title) app.Append(new P.PlaceholderShape { Type = P.PlaceholderValues.Title });
        return new P.Shape(
            new P.NonVisualShapeProperties(new P.NonVisualDrawingProperties { Id = id, Name = name }, new P.NonVisualShapeDrawingProperties(), app),
            new P.ShapeProperties(new A.Transform2D(new A.Offset { X = xPt * 12700, Y = yPt * 12700 }, new A.Extents { Cx = wPt * 12700, Cy = hPt * 12700 })),
            new P.TextBody(new A.BodyProperties(), new A.ListStyle(), new A.Paragraph(new A.Run(new A.Text(text)))));
    }

    /// <summary>標準フォント(Helvetica)で、(テキスト, x, y)を指定位置に書いた1ページ以上のPDF。PDF座標は左下原点。</summary>
    public static void Pdf(string path, params (string Text, int X, int Y)[][] pages) => PdfRotated(path, 0, pages);

    /// <summary>/Rotate（0/90/180/270）付きのPDF。</summary>
    public static void PdfRotated(string path, int rotate, params (string Text, int X, int Y)[][] pages)
    {
        var objs = new List<string>();
        var kids = new List<int>();
        // 1: Catalog, 2: Pages, 3: Font, 以降: ページごとに (Page, Contents)
        objs.Add("<< /Type /Catalog /Pages 2 0 R >>");
        objs.Add("");   // Pagesは後で埋める
        objs.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        foreach (var page in pages)
        {
            var content = new StringBuilder();
            foreach (var (text, x, y) in page)
                content.Append($"BT /F1 12 Tf {x} {y} Td ({text.Replace("(", "\\(").Replace(")", "\\)")}) Tj ET\n");
            var c = content.ToString();
            var pageNo = objs.Count + 1;
            kids.Add(pageNo);
            objs.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Rotate {rotate} /Resources << /Font << /F1 3 0 R >> >> /Contents {pageNo + 1} 0 R >>");
            objs.Add($"<< /Length {c.Length} >>\nstream\n{c}endstream");
        }
        objs[1] = $"<< /Type /Pages /Kids [{string.Join(" ", kids.Select(k => $"{k} 0 R"))}] /Count {kids.Count} >>";

        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objs.Count; i++)
        {
            offsets.Add(sb.Length);
            sb.Append($"{i + 1} 0 obj\n{objs[i]}\nendobj\n");
        }
        var xref = sb.Length;
        sb.Append($"xref\n0 {objs.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append($"{o:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Size {objs.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes(sb.ToString()));
    }

    /// <summary>ページ全面に1つの画像（1x1の灰色を拡大）を置き、その上に文字を重ねたPDF。スキャン画像に文字のレイヤーが少しだけ重なったページの再現用。</summary>
    public static void PdfWithFullPageImage(string path, string overlayText)
    {
        var content = $"q 595 0 0 842 0 0 cm /Im1 Do Q\nBT /F1 12 Tf 72 40 Td ({overlayText}) Tj ET\n";
        var objs = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [4 0 R] /Count 1 >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 3 0 R >> /XObject << /Im1 6 0 R >> >> /Contents 5 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}endstream",
            "<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /ASCIIHexDecode /Length 3 >>\nstream\n80>\nendstream",
        };
        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objs.Count; i++) { offsets.Add(sb.Length); sb.Append($"{i + 1} 0 obj\n{objs[i]}\nendobj\n"); }
        var xref = sb.Length;
        sb.Append($"xref\n0 {objs.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append($"{o:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Size {objs.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes(sb.ToString()));
    }
}
