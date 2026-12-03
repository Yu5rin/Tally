using System.Globalization;
using ClosedXML.Excel;
using Tally.Core.Matching;
using Tally.Core.Models;

namespace Tally.Core.Output;

/// <summary>元ファイルのコピーに結果を書き込む処理の共通部。元ファイルは書き換えず、必ず別名で保存する。</summary>
internal static class WorkbookCopy
{
    public static XLWorkbook OpenCopy(Table t, string dest, params Table[] others)
    {
        foreach (var o in others)
            if (!string.IsNullOrEmpty(o.SourcePath) && Path.GetFullPath(dest).Equals(Path.GetFullPath(o.SourcePath), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("元ファイルは上書きできません。別名で保存してください。");
        if (string.IsNullOrEmpty(t.SourcePath) || !File.Exists(t.SourcePath))
            throw new InvalidOperationException("元ファイルの場所が分かりません。ファイルから読み込んだ表のみ対応します。");
        if (!Path.GetExtension(t.SourcePath).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("元ファイルへの書き戻し・マージ出力は .xlsx のみ対応です（.xlsm のマクロ、.xls、CSV は非対応）。");
        if (Path.GetFullPath(dest).Equals(Path.GetFullPath(t.SourcePath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("元ファイルは上書きできません。別名で保存してください。");
        // Excelで開いたままでも読めるよう共有読み取りで開く
        using var fs = new FileStream(t.SourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var ms = new MemoryStream();
        fs.CopyTo(ms);
        ms.Position = 0;
        return new XLWorkbook(ms);   // メモリ上のコピーを編集する（元ファイルのハンドルは持たない）
    }

    public static IXLWorksheet Sheet(XLWorkbook wb, Table t) =>
        t.SheetName.Length > 0 && wb.TryGetWorksheet(t.SheetName, out var ws) ? ws : wb.Worksheet(1);

    public static int RowNo(Table t, int row) =>
        row < t.SourceRowNumbers.Count ? t.SourceRowNumbers[row] : throw new InvalidOperationException("元ファイルの行番号が不明です。");

    public static XLColor Color(Verdict v) => v switch
    {
        Verdict.Diff => XLColor.FromHtml("#FFF2A8"), Verdict.AOnly => XLColor.FromHtml("#BDD7EE"),
        Verdict.BOnly => XLColor.FromHtml("#F8CBAD"), Verdict.NeedsReview => XLColor.FromHtml("#D9C3EC"),
        _ => XLColor.NoColor,
    };

    /// <summary>見出し行より右の最終列+1（新しい列を足す位置）。</summary>
    public static int NextColumn(IXLWorksheet ws, Table t) => Math.Max(ws.LastColumnUsed()?.ColumnNumber() ?? 0, t.Headers.Count) + 1;
}

/// <summary>結果を元ファイル（A側またはB側）のコピーに書き戻す。判定区分列とセルの色を足すだけで、値は変えない。</summary>
public static class ResultWriteBack
{
    /// <param name="other">反対側の表。出力先が反対側の元ファイルと同じなら拒否する。</param>
    public static void Write(string dest, Table t, bool sideIsA, MatchResult result, MatchConfig cfg, Table? other = null)
    {
        using var wb = other == null ? WorkbookCopy.OpenCopy(t, dest) : WorkbookCopy.OpenCopy(t, dest, other);
        var ws = WorkbookCopy.Sheet(wb, t);
        var col = WorkbookCopy.NextColumn(ws, t);
        var head = ws.Cell(t.HeaderRowNumber, col);
        head.Value = "判定区分";
        head.Style.Font.Bold = true;

        foreach (var rr in result.Rows)
        {
            var row = sideIsA ? rr.RowA : rr.RowB;
            if (row is not { } r) continue;
            var no = WorkbookCopy.RowNo(t, r);
            ws.Cell(no, col).Value = ResultExporter.VerdictLabel(rr.Verdict) + (rr.Reason.Length > 0 ? $"（{rr.Reason}）" : "");
            if (rr.Verdict == Verdict.Match) continue;
            ws.Range(no, 1, no, col).Style.Fill.BackgroundColor = WorkbookCopy.Color(rr.Verdict);
            foreach (var p in rr.DiffPairs)
            {
                var c = (sideIsA ? cfg.Pairs[p].ColA : cfg.Pairs[p].ColB) + 1;
                ws.Cell(no, c).Style.Font.FontColor = XLColor.Red;
            }
        }
        wb.SaveAs(dest);
    }
}

public enum AOnlyAction { Keep, Delete, MarkPlanned }

public sealed class MergeOptions
{
    /// <summary>相違セルをBの値で上書きする。</summary>
    public bool OverwriteDiffs { get; set; } = true;
    /// <summary>上書きする比較列（ColumnPairの名前）。空なら全比較列。例: 数量と納期だけ更新し、備考は残す。</summary>
    public HashSet<string> OverwriteColumns { get; set; } = new();
    /// <summary>Bのみの行を末尾に追加する。</summary>
    public bool AddBOnly { get; set; }
    public AOnlyAction AOnly { get; set; } = AOnlyAction.Keep;
    /// <summary>結果行のインデックスの集合。nullなら全行、指定があればチェックを付けた行だけ反映する。</summary>
    public HashSet<int>? SelectedRows { get; set; }
}

public sealed class MergeReport
{
    public int Updated, Added, Deleted, Marked, SkippedFormula;
}

/// <summary>照合結果をもとに、A側の表をB側の値で更新したファイルを別名で作る。</summary>
public static class MergeWriter
{
    private static readonly XLColor Changed = XLColor.FromHtml("#C6E0B4");

    public static MergeReport Write(string dest, Table a, Table b, MatchConfig cfg, MatchResult result, MergeOptions opt)
    {
        var report = new MergeReport();
        using var wb = WorkbookCopy.OpenCopy(a, dest, b);
        var ws = WorkbookCopy.Sheet(wb, a);
        var log = new List<string[]>();   // 種別, 行, 列, 旧値, 新値, キー, 備考
        bool Selected(int i) => opt.SelectedRows == null || opt.SelectedRows.Contains(i);

        // 相違セルの上書き
        if (opt.OverwriteDiffs)
            for (var i = 0; i < result.Rows.Count; i++)
            {
                var rr = result.Rows[i];
                if (rr.Verdict != Verdict.Diff || !Selected(i)) continue;
                var no = WorkbookCopy.RowNo(a, rr.RowA!.Value);
                foreach (var p in rr.DiffPairs)
                {
                    var pair = cfg.Pairs[p];
                    if (opt.OverwriteColumns.Count > 0 && !opt.OverwriteColumns.Contains(pair.Name)) continue;
                    var cell = ws.Cell(no, pair.ColA + 1);
                    var oldV = a.Cell(rr.RowA.Value, pair.ColA);
                    var newV = b.Cell(rr.RowB!.Value, pair.ColB);
                    if (cell.HasFormula)
                    {
                        report.SkippedFormula++;
                        log.Add(new[] { "未反映", no.ToString(), pair.Name, oldV, newV, rr.Key, "数式のセルのため上書きしていません" });
                        continue;
                    }
                    SetTyped(cell, newV, pair.Method);
                    cell.Style.Fill.BackgroundColor = Changed;
                    cell.CreateComment().AddText("旧値: " + oldV);
                    log.Add(new[] { "更新", no.ToString(), pair.Name, oldV, newV, rr.Key, "" });
                    report.Updated++;
                }
            }

        // Aのみ: 削除または「削除予定」マーク
        var deleteRows = new List<int>();
        if (opt.AOnly != AOnlyAction.Keep)
        {
            var markCol = WorkbookCopy.NextColumn(ws, a);
            for (var i = 0; i < result.Rows.Count; i++)
            {
                var rr = result.Rows[i];
                if (rr.Verdict != Verdict.AOnly || !Selected(i)) continue;
                var no = WorkbookCopy.RowNo(a, rr.RowA!.Value);
                if (opt.AOnly == AOnlyAction.Delete) { deleteRows.Add(no); log.Add(new[] { "削除", no.ToString(), "", "", "", rr.Key, "" }); report.Deleted++; }
                else
                {
                    ws.Cell(no, markCol).Value = "削除予定";
                    ws.Range(no, 1, no, markCol).Style.Fill.BackgroundColor = WorkbookCopy.Color(Verdict.AOnly);
                    log.Add(new[] { "削除予定", no.ToString(), "", "", "", rr.Key, "" });
                    report.Marked++;
                }
            }
        }

        // Bのみ: 末尾に追加（Aと同名の列へBの値をコピー）
        if (opt.AddBOnly)
        {
            var last = a.SourceRowNumbers.Count > 0 ? a.SourceRowNumbers.Max() : a.HeaderRowNumber;
            last = Math.Max(last, ws.LastRowUsed()?.RowNumber() ?? last);
            var map = a.Headers.Select((h, ci) => (ci, bi: b.IndexOf(h))).Where(x => x.bi >= 0).ToList();
            for (var i = 0; i < result.Rows.Count; i++)
            {
                var rr = result.Rows[i];
                if (rr.Verdict != Verdict.BOnly || !Selected(i)) continue;
                last++;
                foreach (var (ci, bi) in map)
                {
                    // 数値比較の対象列だけ数値で書く。品番などは文字列のまま（1E5 を 100000 にしない）
                    var m = cfg.Pairs.Any(p => p.ColA == ci && p.Method == CompareMethod.Number) ? CompareMethod.Number : CompareMethod.Text;
                    SetTyped(ws.Cell(last, ci + 1), b.Cell(rr.RowB!.Value, bi), m);
                }
                ws.Range(last, 1, last, Math.Max(1, a.Headers.Count)).Style.Fill.BackgroundColor = Changed;
                log.Add(new[] { "追加", last.ToString(), "", "", "", rr.Key, "Bのみの行を追加" });
                report.Added++;
            }
        }

        // 行削除は最後に、下の行から行う（行番号がずれないように）
        foreach (var no in deleteRows.OrderByDescending(x => x)) ws.Row(no).Delete();

        var sheet = wb.Worksheets.Contains("変更一覧") ? wb.Worksheet("変更一覧") : wb.AddWorksheet("変更一覧");
        string[] head = { "種別", "行", "列", "旧値", "新値", "キー", "備考" };
        for (var c = 0; c < head.Length; c++) sheet.Cell(1, c + 1).Value = head[c];
        sheet.Row(1).Style.Font.Bold = true;
        for (var r = 0; r < log.Count; r++)
            for (var c = 0; c < head.Length; c++) sheet.Cell(r + 2, c + 1).Value = log[r][c];
        sheet.Columns().AdjustToContents(1, Math.Min(log.Count + 1, 500));

        wb.SaveAs(dest);
        return report;
    }

    /// <summary>数値として読める値は数値で書き込む（文字列のままにしない）。先頭ゼロの品番などは文字列のまま。</summary>
    private static void SetTyped(IXLCell cell, string v, CompareMethod method)
    {
        var t = v.Trim();
        var leadingZero = t.Length > 1 && t[0] == '0' && t[1] != '.';
        if (method == CompareMethod.Number && !leadingZero && decimal.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) cell.Value = d;
        else cell.Value = v;
    }
}
