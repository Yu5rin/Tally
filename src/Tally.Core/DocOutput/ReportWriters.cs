using System.Net;
using System.Text;
using ClosedXML.Excel;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace Tally.Core.DocOutput;

/// <summary>差分レポートの出力（HTML・新旧対照表のExcel／Word）。</summary>
public static class ReportWriters
{
    // ---- HTML ----

    public static string ToHtml(ReportModel m, MarkupStyle? style = null)
    {
        style ??= new MarkupStyle();
        string E(string s) => WebUtility.HtmlEncode(s).Replace("\n", "<br>");
        string Runs(IEnumerable<ReportRun> runs) => string.Concat(runs.Select(r => r.Mark switch
        {
            RunMark.Insert => $"<ins style=\"color:#{style.AddColor};text-decoration:underline\">{E(r.Text)}</ins>",
            RunMark.Delete => $"<del style=\"color:#{style.DeleteColor};text-decoration:line-through\">{E(r.Text)}</del>",
            RunMark.Move => $"<span style=\"background:#{style.MoveColor}33\">{E(r.Text)}</span>",
            _ => E(r.Text),
        }));

        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"ja\"><head><meta charset=\"utf-8\"><title>新旧比較レポート</title><style>")
          .Append("body{font-family:'Yu Gothic','Meiryo',sans-serif;margin:24px;color:#222}h1{font-size:20px}")
          .Append("table{border-collapse:collapse;width:100%;margin-top:12px}th,td{border:1px solid #bbb;padding:6px 8px;vertical-align:top;font-size:13px}")
          .Append("th{background:#e7e6e6}.cover td:first-child{background:#f3f3f3;width:140px}.rev{color:#070}.warn{margin-top:12px;padding:8px 12px;border:1px solid #c60;background:#fff4e5;font-size:13px}")
          .Append("</style></head><body><h1>新旧比較レポート</h1><table class=\"cover\">");
        sb.Append($"<tr><td>旧版</td><td>{E(m.OldName)}（更新 {m.OldModified:yyyy-MM-dd HH:mm}）</td></tr>");
        sb.Append($"<tr><td>新版</td><td>{E(m.NewName)}（更新 {m.NewModified:yyyy-MM-dd HH:mm}）</td></tr>");
        sb.Append($"<tr><td>比較日時</td><td>{m.ComparedAt:yyyy-MM-dd HH:mm:ss}</td></tr>");
        sb.Append($"<tr><td>件数</td><td>{E(string.Join(" / ", m.Counts.Select(c => $"{c.Key} {c.Value}件")))}</td></tr></table>");
        if (m.Warnings.Count > 0)
            sb.Append("<div class=\"warn\"><b>注意（比較できていない箇所があります）</b><ul>").Append(string.Concat(m.Warnings.Select(x => $"<li>{E(x)}</li>"))).Append("</ul></div>");
        sb.Append("<table><tr><th>No</th><th>種別</th><th>箇所</th><th>旧</th><th>新</th><th>備考</th></tr>");
        foreach (var r in m.Rows)
        {
            var note = r.Note + (r.Reviewed ? " 【確認済み】" : "") + (r.Memo.Length > 0 ? " メモ: " + r.Memo : "");
            sb.Append($"<tr><td>{r.No}</td><td>{E(r.Kind)}</td><td>{E(r.Location)}</td><td>{Runs(r.Old)}</td><td>{Runs(r.New)}</td><td>{E(note.Trim())}</td></tr>");
        }
        sb.Append("</table></body></html>");
        return sb.ToString();
    }

    public static void WriteHtml(string path, ReportModel m, MarkupStyle? style = null) =>
        File.WriteAllText(path, ToHtml(m, style), new UTF8Encoding(false));

    // ---- 新旧対照表（Excel） ----

    public static void WriteExcel(string path, ReportModel m, MarkupStyle? style = null)
    {
        style ??= new MarkupStyle();
        using var wb = new XLWorkbook();
        var cover = wb.AddWorksheet("表紙");
        var info = new (string, string)[]
        {
            ("旧版", $"{m.OldName}（更新 {m.OldModified:yyyy-MM-dd HH:mm}）"), ("新版", $"{m.NewName}（更新 {m.NewModified:yyyy-MM-dd HH:mm}）"),
            ("比較日時", m.ComparedAt.ToString("yyyy-MM-dd HH:mm:ss")),
        };
        var r = 1;
        foreach (var (k, v) in info) { cover.Cell(r, 1).Value = k; cover.Cell(r, 1).Style.Font.Bold = true; cover.Cell(r, 2).Value = v; r++; }
        foreach (var c in m.Counts) { cover.Cell(r, 1).Value = c.Key; cover.Cell(r, 1).Style.Font.Bold = true; cover.Cell(r, 2).Value = c.Value; r++; }
        if (m.Warnings.Count > 0)
        {
            cover.Cell(r, 1).Value = "注意"; cover.Cell(r, 1).Style.Font.Bold = true; cover.Cell(r, 1).Style.Font.FontColor = XLColor.Red;
            foreach (var wn in m.Warnings) { cover.Cell(r, 2).Value = wn; cover.Cell(r, 2).Style.Font.FontColor = XLColor.Red; r++; }
        }
        cover.Columns().AdjustToContents();

        var ws = wb.AddWorksheet("新旧対照表");
        string[] head = { "No", "種別", "箇所", "旧", "新", "備考" };
        for (var c = 0; c < head.Length; c++) ws.Cell(1, c + 1).Value = head[c];
        ws.Row(1).Style.Font.Bold = true;
        ws.Row(1).Style.Fill.BackgroundColor = XLColor.FromHtml("#E7E6E6");
        for (var i = 0; i < m.Rows.Count; i++)
        {
            var row = m.Rows[i]; var y = i + 2;
            ws.Cell(y, 1).Value = row.No;
            ws.Cell(y, 2).Value = row.Kind;
            ws.Cell(y, 3).Value = row.Location;
            Rich(ws.Cell(y, 4), row.Old, style);
            Rich(ws.Cell(y, 5), row.New, style);
            ws.Cell(y, 6).Value = (row.Note + (row.Reviewed ? " 【確認済み】" : "") + (row.Memo.Length > 0 ? " メモ: " + row.Memo : "")).Trim();
        }
        ws.Columns(1, 3).AdjustToContents(1, Math.Min(m.Rows.Count + 1, 300));
        ws.Column(4).Width = 50; ws.Column(5).Width = 50; ws.Column(6).Width = 30;
        ws.Range(1, 1, Math.Max(m.Rows.Count + 1, 2), 6).Style.Alignment.WrapText = true;
        ws.Range(1, 1, Math.Max(m.Rows.Count + 1, 2), 6).Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
        ws.SheetView.FreezeRows(1);
        wb.SaveAs(path);
    }

    private static void Rich(IXLCell cell, List<ReportRun> runs, MarkupStyle style)
    {
        if (runs.Count == 0) return;
        if (runs.All(r => r.Mark == RunMark.Plain)) { cell.Value = string.Concat(runs.Select(r => r.Text)); return; }
        var rt = cell.CreateRichText();
        foreach (var r in runs)
        {
            var t = rt.AddText(r.Text);
            if (r.Mark == RunMark.Plain) continue;
            t.SetFontColor(XLColor.FromHtml("#" + style.Color(r.Mark)));
            if (r.Mark == RunMark.Insert) t.SetUnderline();
            if (r.Mark == RunMark.Delete) t.SetStrikethrough();
        }
    }

    // ---- 新旧対照表（Word） ----

    public static void WriteWord(string path, ReportModel m, MarkupStyle? style = null)
    {
        style ??= new MarkupStyle();
        using var wd = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = wd.AddMainDocumentPart();
        main.Document = new W.Document(new W.Body());
        var body = main.Document.Body!;
        body.Append(Para("新旧対照表", bold: true, size: 32));
        body.Append(Para($"旧版: {m.OldName}（更新 {m.OldModified:yyyy-MM-dd HH:mm}）"));
        body.Append(Para($"新版: {m.NewName}（更新 {m.NewModified:yyyy-MM-dd HH:mm}）"));
        body.Append(Para($"比較日時: {m.ComparedAt:yyyy-MM-dd HH:mm:ss}"));
        body.Append(Para("件数: " + string.Join(" / ", m.Counts.Select(c => $"{c.Key} {c.Value}件"))));
        foreach (var wn in m.Warnings) body.Append(Para("注意: " + wn, bold: true));

        var table = new W.Table(new W.TableProperties(
            new W.TableBorders(
                new W.TopBorder { Val = W.BorderValues.Single, Size = 4 }, new W.LeftBorder { Val = W.BorderValues.Single, Size = 4 },
                new W.BottomBorder { Val = W.BorderValues.Single, Size = 4 }, new W.RightBorder { Val = W.BorderValues.Single, Size = 4 },
                new W.InsideHorizontalBorder { Val = W.BorderValues.Single, Size = 4 }, new W.InsideVerticalBorder { Val = W.BorderValues.Single, Size = 4 })));
        table.Append(new W.TableGrid(Enumerable.Range(0, 6).Select(_ => new W.GridColumn()).ToArray()));
        table.Append(Row(new[] { "No", "種別", "箇所", "旧", "新", "備考" }.Select(t => Cell(new List<ReportRun> { new(t, RunMark.Plain) }, style, bold: true)).ToArray()));
        foreach (var r in m.Rows)
            table.Append(Row(
                Cell(new() { new(r.No.ToString(), RunMark.Plain) }, style), Cell(new() { new(r.Kind, RunMark.Plain) }, style), Cell(new() { new(r.Location, RunMark.Plain) }, style),
                Cell(r.Old, style), Cell(r.New, style),
                Cell(new() { new((r.Note + (r.Reviewed ? " 【確認済み】" : "") + (r.Memo.Length > 0 ? " メモ: " + r.Memo : "")).Trim(), RunMark.Plain) }, style)));
        body.Append(table);
        body.Append(new W.Paragraph());   // 表で終わる文書はWordが開けないことがあるため、末尾に空段落を置く
        main.Document.Save();
    }

    private static W.Paragraph Para(string text, bool bold = false, int size = 21)
    {
        // rPrの子要素は スキーマ上の順序（b, strike, color, sz, u）で並べる。Wordは順序違いを破損として扱うことがある
        var rp = new W.RunProperties();
        if (bold) rp.Append(new W.Bold());
        rp.Append(new W.FontSize { Val = size.ToString() });
        return new W.Paragraph(new W.Run(rp, new W.Text(text) { Space = SpaceProcessingModeValues.Preserve }));
    }

    private static W.TableRow Row(params W.TableCell[] cells) => new(cells);

    private static W.TableCell Cell(List<ReportRun> runs, MarkupStyle style, bool bold = false)
    {
        var p = new W.Paragraph();
        foreach (var r in runs)
        {
            var rp = new W.RunProperties();
            if (bold) rp.Append(new W.Bold());
            if (r.Mark == RunMark.Delete) rp.Append(new W.Strike());
            if (r.Mark != RunMark.Plain) rp.Append(new W.Color { Val = style.Color(r.Mark) });
            rp.Append(new W.FontSize { Val = "18" });
            if (r.Mark == RunMark.Insert) rp.Append(new W.Underline { Val = W.UnderlineValues.Single });
            var parts = r.Text.Split('\n');
            var run = new W.Run(rp);
            for (var i = 0; i < parts.Length; i++)
            {
                if (i > 0) run.Append(new W.Break());
                run.Append(new W.Text(parts[i]) { Space = SpaceProcessingModeValues.Preserve });
            }
            p.Append(run);
        }
        return new W.TableCell(p);
    }
}
