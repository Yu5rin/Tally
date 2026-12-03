using PdfSharp.Drawing;
using PdfSharp.Pdf;
using Tally.Core.Documents;

namespace Tally.Core.DocOutput;

/// <summary>
/// 旧版と新版を左右に並べた対比表のPDF（A4横）。印刷して会議・回覧に使う。
/// 追加は青の下線、削除は赤の取り消し線、移動は緑。文書比較・スライド比較のどちらも ReportModel から作る。
/// </summary>
public static class PdfSideBySide
{
    private const double PageW = 842, PageH = 595, Margin = 30, LineH = 13, FontSize = 9;
    private const double ColNo = 26, ColLoc = 92;

    private sealed record Seg(string Text, RunMark Mark, double Width);
    private sealed class Line { public List<Seg> Segs = new(); public double Width; }

    public static void Write(string destPath, ReportModel model, MarkupStyle? style = null)
    {
        style ??= new MarkupStyle();
        PdfFonts.Ensure();
        var doc = new PdfDocument();
        doc.Info.Title = $"新旧対比 {model.OldName} → {model.NewName}";
        doc.Info.Creator = "Tally";

        var font = new XFont(PdfFonts.Family, FontSize, XFontStyleEx.Regular, new XPdfFontOptions(PdfFontEncoding.Unicode));
        var small = new XFont(PdfFonts.Family, 8, XFontStyleEx.Regular, new XPdfFontOptions(PdfFontEncoding.Unicode));
        var big = new XFont(PdfFonts.Family, 15, XFontStyleEx.Regular, new XPdfFontOptions(PdfFontEncoding.Unicode));

        var bodyW = PageW - Margin * 2;
        var textCol = (bodyW - ColNo - ColLoc) / 2;
        var xLoc = Margin + ColNo; var xOld = xLoc + ColLoc; var xNew = xOld + textCol;

        PdfPage? page = null; XGraphics? g = null; double y = 0; int pageNo = 0;
        var widths = new Dictionary<string, double>();
        using var measure = XGraphics.CreateMeasureContext(new XSize(PageW, PageH), XGraphicsUnit.Point, XPageDirection.Downwards);
        double W(string c)
        {
            if (!widths.TryGetValue(c, out var w)) widths[c] = w = measure.MeasureString(c, font, XStringFormats.TopLeft).Width;
            return w;
        }

        var limit = PageH - Margin - 14;
        void StartPage()
        {
            g?.Dispose();
            page = doc.AddPage(); page.Width = XUnit.FromPoint(PageW); page.Height = XUnit.FromPoint(PageH);
            g = XGraphics.FromPdfPage(page); pageNo++;
            y = Margin;
        }
        void ColHeader()
        {
            if (y + LineH + 2 > limit) StartPage();
            g!.DrawRectangle(new XSolidBrush(XColor.FromArgb(0xE8, 0xE8, 0xE8)), Margin, y, bodyW, LineH + 2);
            g.DrawString("No", font, XBrushes.Black, new XPoint(Margin + 3, y + 10));
            g.DrawString("種別・場所", font, XBrushes.Black, new XPoint(xLoc + 3, y + 10));
            g.DrawString("旧版", font, XBrushes.Black, new XPoint(xOld + 3, y + 10));
            g.DrawString("新版", font, XBrushes.Black, new XPoint(xNew + 3, y + 10));
            y += LineH + 2;
        }
        void NewPage(bool first)
        {
            StartPage();
            if (first)
            {
                g!.DrawString("新旧対比", big, XBrushes.Black, new XPoint(Margin, y + 14));
                y += 24;
                g.DrawString($"旧版: {model.OldName}（更新 {model.OldModified:yyyy/MM/dd HH:mm}）", font, XBrushes.Black, new XPoint(Margin, y + 10)); y += 15;
                g.DrawString($"新版: {model.NewName}（更新 {model.NewModified:yyyy/MM/dd HH:mm}）", font, XBrushes.Black, new XPoint(Margin, y + 10)); y += 15;
                g.DrawString($"比較日時: {model.ComparedAt:yyyy/MM/dd HH:mm}　" + string.Join("　", model.Counts.Select(c => $"{c.Key} {c.Value}")), font, XBrushes.Black, new XPoint(Margin, y + 10)); y += 17;
                foreach (var w in model.Warnings)
                    foreach (var l in Wrap(new List<ReportRun> { new("【警告】" + w, RunMark.Plain) }, bodyW, W))
                    {
                        // 警告が多くてもページの外に出さない。足りなければ次のページへ続ける
                        if (y + LineH > limit) StartPage();
                        Draw(g!, l, Margin, y, font, style, XColors.DarkRed); y += LineH;
                    }
                if (model.Warnings.Count > 0) y += 4;
                if (y + 14 > limit) StartPage();
                g!.DrawString("追加＝青の下線　削除＝赤の取り消し線　移動＝緑", small, XBrushes.Gray, new XPoint(Margin, y + 8)); y += 14;
            }
            ColHeader();
        }

        NewPage(true);
        var footerY = PageH - Margin + 10;
        foreach (var r in model.Rows)
        {
            var locRuns = new List<ReportRun> { new(r.Kind + (r.Location.Length > 0 ? "\n" + r.Location : "") + (r.Reviewed ? "\n【確認済み】" : ""), RunMark.Plain) };
            var oldL = Wrap(WithNote(r.Old, r.Note, r.New.Count == 0), textCol - 6, W);
            var newL = Wrap(WithNote(r.New, r.Note, r.New.Count > 0 || r.Old.Count == 0), textCol - 6, W);
            var locL = Wrap(locRuns, ColLoc - 6, W);
            var memoL = r.Memo.Length > 0 ? Wrap(new List<ReportRun> { new("メモ: " + r.Memo, RunMark.Plain) }, textCol * 2 - 6, W) : new List<Line>();
            var n = Math.Max(Math.Max(oldL.Count, newL.Count), Math.Max(locL.Count, 1));
            var total = n + memoL.Count;
            var top = y;
            for (var i = 0; i < total; i++)
            {
                if (y + LineH + 3 > limit)
                {
                    DrawFrame(g!, top, y, xLoc, xOld, xNew, bodyW);
                    NewPage(false); top = y;
                }
                if (i == 0) g!.DrawString(r.No.ToString(), font, XBrushes.Black, new XPoint(Margin + 3, y + 10));
                if (i < n)
                {
                    if (i < locL.Count) Draw(g!, locL[i], xLoc + 3, y, font, style);
                    if (i < oldL.Count) Draw(g!, oldL[i], xOld + 3, y, font, style);
                    if (i < newL.Count) Draw(g!, newL[i], xNew + 3, y, font, style);
                }
                else Draw(g!, memoL[i - n], xOld + 3, y, font, style, XColors.DimGray);
                y += LineH;
            }
            y += 3;
            DrawFrame(g!, top, y, xLoc, xOld, xNew, bodyW);
        }
        if (model.Rows.Count == 0) g!.DrawString("差異は見つかりませんでした。", font, XBrushes.Black, new XPoint(Margin + 3, y + 12));
        g!.Dispose();

        // ページ番号は全ページ確定後に入れる
        for (var i = 0; i < doc.PageCount; i++)
        {
            using var fg = XGraphics.FromPdfPage(doc.Pages[i]);
            fg.DrawString($"{i + 1} / {doc.PageCount}", small, XBrushes.Gray, new XRect(0, footerY, PageW, 10), XStringFormats.TopCenter);
        }
        doc.Save(destPath);
    }

    private static List<ReportRun> WithNote(IReadOnlyList<ReportRun> runs, string note, bool showNote)
    {
        var l = runs.ToList();
        if (showNote && note.Length > 0) l.Add(new ReportRun((l.Count > 0 ? "\n" : "") + note, RunMark.Plain));
        return l;
    }

    private static void DrawFrame(XGraphics g, double top, double bottom, double xLoc, double xOld, double xNew, double bodyW)
    {
        var pen = new XPen(XColors.LightGray, 0.5);
        g.DrawLine(pen, Margin, bottom, Margin + bodyW, bottom);
        foreach (var x in new[] { Margin, xLoc, xOld, xNew, Margin + bodyW }) g.DrawLine(pen, x, top, x, bottom);
    }

    private static void Draw(XGraphics g, Line l, double x, double y, XFont font, MarkupStyle style, XColor? plain = null)
    {
        foreach (var s in l.Segs)
        {
            var color = s.Mark == RunMark.Plain ? (plain ?? XColors.Black) : Parse(style.Color(s.Mark));
            g.DrawString(s.Text, font, new XSolidBrush(color), new XPoint(x, y + 10));
            if (s.Mark == RunMark.Insert || s.Mark == RunMark.Move) g.DrawLine(new XPen(color, 0.6), x, y + 11.5, x + s.Width, y + 11.5);
            if (s.Mark == RunMark.Delete) g.DrawLine(new XPen(color, 0.6), x, y + 6.5, x + s.Width, y + 6.5);
            x += s.Width;
        }
    }

    private static XColor Parse(string hex) =>
        XColor.FromArgb(Convert.ToInt32(hex[..2], 16), Convert.ToInt32(hex.Substring(2, 2), 16), Convert.ToInt32(hex.Substring(4, 2), 16));

    /// <summary>文字の塊を、指定の幅で折り返した行に分ける。日本語は任意の文字の間で折り返す。</summary>
    private static List<Line> Wrap(IReadOnlyList<ReportRun> runs, double width, Func<string, double> w)
    {
        var lines = new List<Line>(); var cur = new Line();
        void Break() { lines.Add(cur); cur = new Line(); }
        foreach (var run in runs)
        {
            var sb = new System.Text.StringBuilder(); double sw = 0;
            void Flush()
            {
                if (sb.Length == 0) return;
                cur.Segs.Add(new Seg(sb.ToString(), run.Mark, sw)); cur.Width += sw; sb.Clear(); sw = 0;
            }
            foreach (var rune in run.Text.Replace("\r\n", "\n").EnumerateRunes())
            {
                if (rune.Value == '\n') { Flush(); Break(); continue; }
                if (rune.Value < ' ') continue;
                // 埋め込みフォントに無い文字は、欠けたり化けたりしないよう「〓」に置き換える（原本で確認してもらう）
                var c = PdfFonts.HasGlyph(rune.Value) ? rune.ToString() : PdfFonts.Missing;
                var cw = w(c);
                if (cur.Width + sw + cw > width && (cur.Width + sw) > 0) { Flush(); Break(); }
                sb.Append(c); sw += cw;
            }
            Flush();
        }
        if (cur.Segs.Count > 0 || lines.Count == 0) lines.Add(cur);
        return lines;
    }
}
