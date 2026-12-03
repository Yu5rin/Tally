using System.Globalization;
using ClosedXML.Excel;
using Tally.Core.Matching;
using Tally.Core.Models;

namespace Tally.Core.Output;

/// <summary>照合結果をExcel（ClosedXML、Excel本体不要）に出力する。</summary>
public static class ResultExporter
{
    public static string DefaultFileName(string nameA, string nameB, DateTime now) =>
        $"照合結果_{Path.GetFileNameWithoutExtension(nameA)}_vs_{Path.GetFileNameWithoutExtension(nameB)}_{now:yyyyMMdd_HHmm}.xlsx";

    public static string VerdictLabel(Verdict v) => v switch
    {
        Verdict.Match => "一致", Verdict.Diff => "相違", Verdict.AOnly => "Aのみ",
        Verdict.BOnly => "Bのみ", _ => "要確認",
    };

    private static XLColor RowColor(Verdict v) => v switch
    {
        Verdict.Diff => XLColor.FromHtml("#FFF2A8"),
        Verdict.AOnly => XLColor.FromHtml("#BDD7EE"),
        Verdict.BOnly => XLColor.FromHtml("#F8CBAD"),
        Verdict.NeedsReview => XLColor.FromHtml("#D9C3EC"),
        _ => XLColor.NoColor,
    };

    public static void Export(string path, Table a, Table b, MatchConfig cfg, MatchResult result, DateTime now,
        IReadOnlyList<History.ReviewRecord>? reviews = null)
    {
        using var wb = new XLWorkbook();
        WriteSummary(wb.AddWorksheet("サマリー"), a, b, cfg, result, now);
        WriteAll(wb.AddWorksheet("全件"), a, b, cfg, result);
        WriteDiff(wb.AddWorksheet("相違"), a, b, cfg, result);
        WriteOnly(wb.AddWorksheet("Aのみ"), a, result.Rows.Where(r => r.Verdict == Verdict.AOnly).Select(r => r.RowA!.Value));
        WriteOnly(wb.AddWorksheet("Bのみ"), b, result.Rows.Where(r => r.Verdict == Verdict.BOnly).Select(r => r.RowB!.Value));
        WriteReview(wb.AddWorksheet("要確認"), result, a, b);
        WriteReviewRecords(wb.AddWorksheet("確認記録"), reviews ?? Array.Empty<History.ReviewRecord>());
        wb.SaveAs(path);
    }

    private static void WriteSummary(IXLWorksheet ws, Table a, Table b, MatchConfig cfg, MatchResult res, DateTime now)
    {
        var r = 1;
        void Line(string k, string v) { ws.Cell(r, 1).Value = k; ws.Cell(r, 2).Value = v; ws.Cell(r, 1).Style.Font.Bold = true; r++; }
        Line("照合日時", now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        Line("ファイルA", a.Name);
        Line("ファイルB", b.Name);
        Line("キー（A）", string.Join("＋", cfg.KeyColsA.Select(c => a.Headers[c])));
        Line("キー（B）", string.Join("＋", cfg.KeyColsB.Select(c => b.Headers[c])));
        Line("比較列", string.Join("、", cfg.Pairs.Select(p => p.Name)));
        Line("正規化（キー）", Describe(cfg.KeyNormalize));
        r++;
        foreach (var v in new[] { Verdict.Match, Verdict.Diff, Verdict.AOnly, Verdict.BOnly, Verdict.NeedsReview })
        {
            ws.Cell(r, 1).Value = VerdictLabel(v);
            ws.Cell(r, 2).Value = res.Count(v);
            ws.Cell(r, 1).Style.Fill.BackgroundColor = RowColor(v);
            r++;
        }
        ws.Columns().AdjustToContents();
    }

    private static string Describe(NormalizeOptions o)
    {
        var on = new List<string>();
        if (o.TrimEdges) on.Add("前後空白除去");
        if (o.RemoveInnerSpaces) on.Add("文字間空白除去");
        if (o.UnifyWidth) on.Add("全角半角統一");
        if (o.IgnoreCase) on.Add("大小無視");
        if (o.IgnoreHiraKata) on.Add("かな無視");
        if (o.IgnoreLeadingZeros) on.Add("先頭ゼロ無視");
        if (o.UnifyDate) on.Add("日付統一");
        if (o.UnifyNumber) on.Add("数値統一");
        if (o.UnifyHyphen) on.Add("ハイフン統一");
        if (o.UnifyBrackets) on.Add("括弧統一");
        if (o.IgnoreCorporateForm) on.Add("法人格無視");
        if (o.RemoveNewlines) on.Add("改行除去");
        if (o.EmptyAsZero) on.Add("空欄=0");
        if (o.EmptyAsDash) on.Add("空欄=-");
        return string.Join("、", on);
    }

    private static void WriteAll(IXLWorksheet ws, Table a, Table b, MatchConfig cfg, MatchResult res)
    {
        var col = 1;
        ws.Cell(1, col++).Value = "判定";
        ws.Cell(1, col++).Value = "キー";
        foreach (var p in cfg.Pairs) { ws.Cell(1, col++).Value = $"{p.Name}(A)"; ws.Cell(1, col++).Value = $"{p.Name}(B)"; }
        ws.Cell(1, col).Value = "備考";
        var last = col;

        var row = 2;
        foreach (var rr in res.Rows)
        {
            col = 1;
            ws.Cell(row, col++).Value = VerdictLabel(rr.Verdict);
            ws.Cell(row, col++).Value = rr.Key;
            for (var p = 0; p < cfg.Pairs.Count; p++)
            {
                var pair = cfg.Pairs[p];
                var va = rr.RowA is { } ia ? a.Cell(ia, pair.ColA) : "";
                var vb = rr.RowB is { } ib ? b.Cell(ib, pair.ColB) : "";
                ws.Cell(row, col).Value = va;
                ws.Cell(row, col + 1).Value = vb;
                if (rr.DiffPairs.Contains(p))
                    foreach (var c in new[] { col, col + 1 })
                    {
                        ws.Cell(row, c).Style.Font.FontColor = XLColor.Red;
                        ws.Cell(row, c).Style.Fill.BackgroundColor = XLColor.FromHtml("#FFF2A8");
                    }
                col += 2;
            }
            ws.Cell(row, col).Value = rr.Reason;
            if (rr.Verdict != Verdict.Match && rr.Verdict != Verdict.Diff)
                ws.Range(row, 1, row, last).Style.Fill.BackgroundColor = RowColor(rr.Verdict);
            row++;
        }
        Finish(ws, last, row - 1);
    }

    private static void WriteDiff(IXLWorksheet ws, Table a, Table b, MatchConfig cfg, MatchResult res)
    {
        var col = 1;
        ws.Cell(1, col++).Value = "キー";
        foreach (var p in cfg.Pairs)
        {
            ws.Cell(1, col++).Value = $"{p.Name}(A)";
            ws.Cell(1, col++).Value = $"{p.Name}(B)";
            ws.Cell(1, col++).Value = $"{p.Name}差分(B−A)";
            ws.Cell(1, col++).Value = $"{p.Name}比率(B÷A)";
        }
        var last = col - 1;
        var row = 2;
        foreach (var rr in res.Rows.Where(r => r.Verdict == Verdict.Diff))
        {
            col = 1;
            ws.Cell(row, col++).Value = rr.Key;
            for (var p = 0; p < cfg.Pairs.Count; p++)
            {
                var pair = cfg.Pairs[p];
                var va = a.Cell(rr.RowA!.Value, pair.ColA);
                var vb = b.Cell(rr.RowB!.Value, pair.ColB);
                var isDiff = rr.DiffPairs.Contains(p);
                ws.Cell(row, col).Value = va;
                ws.Cell(row, col + 1).Value = vb;
                if (isDiff)
                {
                    ws.Cell(row, col).Style.Font.FontColor = XLColor.Red;
                    ws.Cell(row, col + 1).Style.Font.FontColor = XLColor.Red;
                    if (TryDecimal(va, out var x) && TryDecimal(vb, out var y))
                    {
                        ws.Cell(row, col + 2).Value = y - x;
                        if (x != 0) ws.Cell(row, col + 3).Value = Math.Round(y / x, 4);
                    }
                }
                col += 4;
            }
            row++;
        }
        Finish(ws, last, row - 1);
    }

    private static bool TryDecimal(string s, out decimal v) =>
        decimal.TryParse(Normalizer.Normalize(s, new NormalizeOptions()), NumberStyles.Float, CultureInfo.InvariantCulture, out v);

    private static void WriteOnly(IXLWorksheet ws, Table t, IEnumerable<int> rows)
    {
        for (var c = 0; c < t.Headers.Count; c++) ws.Cell(1, c + 1).Value = t.Headers[c];
        var row = 2;
        foreach (var i in rows)
        {
            for (var c = 0; c < t.Headers.Count; c++) ws.Cell(row, c + 1).Value = t.Cell(i, c);
            row++;
        }
        Finish(ws, Math.Max(1, t.Headers.Count), row - 1);
    }

    private static void WriteReview(IXLWorksheet ws, MatchResult res, Table a, Table b)
    {
        ws.Cell(1, 1).Value = "キー";
        ws.Cell(1, 2).Value = "理由";
        ws.Cell(1, 3).Value = "A行";
        ws.Cell(1, 4).Value = "B行";
        var row = 2;
        foreach (var rr in res.Rows.Where(r => r.Verdict == Verdict.NeedsReview))
        {
            ws.Cell(row, 1).Value = rr.Key;
            ws.Cell(row, 2).Value = rr.Reason;
            // 元のファイルの行番号（見出し行や空行があっても合う）。取れないときは見出しの次の行を2とした番号
            if (rr.RowA is { } ra) ws.Cell(row, 3).Value = ra < a.SourceRowNumbers.Count ? a.SourceRowNumbers[ra] : ra + 2;
            if (rr.RowB is { } rb) ws.Cell(row, 4).Value = rb < b.SourceRowNumbers.Count ? b.SourceRowNumbers[rb] : rb + 2;
            row++;
        }
        Finish(ws, 4, row - 1);
    }

    private static void WriteReviewRecords(IXLWorksheet ws, IReadOnlyList<History.ReviewRecord> reviews)
    {
        string[] head = { "キー", "確認済み", "メモ", "確認者", "確認日時" };
        for (var c = 0; c < head.Length; c++) ws.Cell(1, c + 1).Value = head[c];
        var row = 2;
        foreach (var r in reviews)
        {
            ws.Cell(row, 1).Value = r.Key;
            ws.Cell(row, 2).Value = r.Checked ? "済" : "";
            ws.Cell(row, 3).Value = r.Memo;
            ws.Cell(row, 4).Value = r.Reviewer;
            ws.Cell(row, 5).Value = r.At.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            row++;
        }
        Finish(ws, head.Length, row - 1);
    }

    /// <summary>見出し装飾・オートフィルター・ウィンドウ枠固定・列幅調整。</summary>
    private static void Finish(IXLWorksheet ws, int lastCol, int lastRow)
    {
        var head = ws.Range(1, 1, 1, lastCol);
        head.Style.Font.Bold = true;
        head.Style.Fill.BackgroundColor = XLColor.FromHtml("#E7E6E6");
        if (lastRow >= 1) ws.Range(1, 1, Math.Max(lastRow, 1), lastCol).SetAutoFilter();
        ws.SheetView.FreezeRows(1);
        ws.Columns(1, lastCol).AdjustToContents(1, Math.Min(Math.Max(lastRow, 1), 1000));
    }
}
