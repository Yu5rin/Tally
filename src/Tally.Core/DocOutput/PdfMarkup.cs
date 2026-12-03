using System.Globalization;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Annotations;
using PdfSharp.Pdf.IO;
using Tally.Core.Documents;

namespace Tally.Core.DocOutput;

/// <summary>新版PDFの変更箇所にハイライト注釈を付け、旧版の文をコメントとして添付する。元PDFは変更せず別名で保存する。</summary>
public static class PdfMarkup
{
    public static void Write(string newPath, string destPath, DocDiffResult diff, MarkupStyle? style = null)
    {
        foreach (var srcPath in new[] { newPath, diff.OldDoc.Path })
            if (!string.IsNullOrEmpty(srcPath) && Path.GetFullPath(srcPath).Equals(Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("元ファイルは上書きできません。別名で保存してください。");
        style ??= new MarkupStyle();

        byte[] bytes;
        using (var fs = DocumentReader.OpenShared(newPath)) { using var ms = new MemoryStream(); fs.CopyTo(ms); bytes = ms.ToArray(); }
        using var src = new MemoryStream(bytes);
        using var doc = PdfReader.Open(src, PdfDocumentOpenMode.Modify);

        foreach (var item in diff.Items)
        {
            switch (item.Type)
            {
                case DiffType.Added:
                    Mark(doc, item.New, style.AddColor, $"追加（No.{item.No}）");
                    break;
                case DiffType.Changed:
                    Mark(doc, item.New, style.ChangeColor, $"変更（No.{item.No}）\n旧: {item.Old!.Text}");
                    break;
                case DiffType.Moved:
                    Mark(doc, item.New, style.MoveColor, $"移動（No.{item.No}）\n{item.MoveNote}");
                    break;
                case DiffType.Deleted:
                    // 新版には存在しないため、直前の対応位置の近くにコメントとして残す
                    CommentDeleted(doc, item, diff, style);
                    break;
            }
        }
        doc.Save(destPath);
    }

    private static void Mark(PdfDocument doc, TextBlock? b, string color, string comment)
    {
        if (b?.Box is not { } box || b.Page < 1 || b.Page > doc.PageCount) return;
        var page = doc.Pages[b.Page - 1];
        // 段落内の単語ごとに矩形を取り、段落全体をハイライトする
        var words = b.Source as List<PdfWord>;
        var rects = words?.Select(w => w.Box).ToList() ?? new List<Box> { box };
        page.Annotations.Add(new HighlightAnnotation(doc, rects, color, comment));
    }

    private static void CommentDeleted(PdfDocument doc, DocDiffItem item, DocDiffResult diff, MarkupStyle style)
    {
        TextBlock? anchor = null;
        for (var i = diff.Items.IndexOf(item) - 1; i >= 0 && anchor == null; i--)
            if (diff.Items[i].New?.Box != null) anchor = diff.Items[i].New;
        anchor ??= diff.Items.Select(i => i.New).FirstOrDefault(b => b?.Box != null);
        if (anchor?.Box is not { } box || anchor.Page < 1 || anchor.Page > doc.PageCount) return;
        var page = doc.Pages[anchor.Page - 1];
        // アンカーの段落の直下（PDF座標は下向きが小さい）に付箋を置く
        var note = new Box(box.X, Math.Max(0, box.Y - 14), 14, 14);
        page.Annotations.Add(new NoteAnnotation(doc, note, style.DeleteColor, $"削除（No.{item.No}）\n{item.Old!.Text}"));
    }

    private static PdfArray Color(PdfDocument doc, string hex)
    {
        var r = int.Parse(hex[..2], NumberStyles.HexNumber) / 255.0;
        var g = int.Parse(hex[2..4], NumberStyles.HexNumber) / 255.0;
        var b = int.Parse(hex[4..6], NumberStyles.HexNumber) / 255.0;
        return new PdfArray(doc, new PdfReal(r), new PdfReal(g), new PdfReal(b));
    }

    private static PdfArray Rect(PdfDocument doc, Box b) =>
        new(doc, new PdfReal(b.X), new PdfReal(b.Y), new PdfReal(b.X + b.W), new PdfReal(b.Y + b.H));

    /// <summary>ハイライト注釈（/Highlight）。範囲は単語ごとの矩形（QuadPoints）。</summary>
    private sealed class HighlightAnnotation : PdfAnnotation
    {
        public HighlightAnnotation(PdfDocument doc, List<Box> rects, string color, string contents) : base(doc)
        {
            Elements.SetName("/Subtype", "/Highlight");
            var x1 = rects.Min(r => r.X); var y1 = rects.Min(r => r.Y);
            var x2 = rects.Max(r => r.X + r.W); var y2 = rects.Max(r => r.Y + r.H);
            Elements["/Rect"] = Rect(doc, new Box(x1, y1, x2 - x1, y2 - y1));
            var quads = new PdfArray(doc);
            foreach (var r in rects)
            {
                // 左上, 右上, 左下, 右下 の順
                double[] q = { r.X, r.Y + r.H, r.X + r.W, r.Y + r.H, r.X, r.Y, r.X + r.W, r.Y };
                foreach (var v in q) quads.Elements.Add(new PdfReal(v));
            }
            Elements["/QuadPoints"] = quads;
            Elements["/C"] = Color(doc, color);
            Elements["/Contents"] = new PdfString(contents, PdfStringEncoding.Unicode);
            Elements["/T"] = new PdfString("Tally", PdfStringEncoding.Unicode);
            Elements.SetInteger("/F", 4);   // 印刷する
        }
    }

    /// <summary>付箋（/Text）。削除された文などをコメントとして持つ。</summary>
    private sealed class NoteAnnotation : PdfAnnotation
    {
        public NoteAnnotation(PdfDocument doc, Box rect, string color, string contents) : base(doc)
        {
            Elements.SetName("/Subtype", "/Text");
            Elements["/Rect"] = Rect(doc, rect);
            Elements["/C"] = Color(doc, color);
            Elements["/Contents"] = new PdfString(contents, PdfStringEncoding.Unicode);
            Elements["/T"] = new PdfString("Tally", PdfStringEncoding.Unicode);
            Elements.SetName("/Name", "/Comment");
            Elements.SetInteger("/F", 4);
        }
    }
}
