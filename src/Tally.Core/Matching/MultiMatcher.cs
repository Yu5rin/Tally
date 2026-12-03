using Tally.Core.Models;

namespace Tally.Core.Matching;

public sealed record MultiSource(Table Table, int KeyColumn, int ValueColumn);

public sealed class MultiRow
{
    public string Key { get; init; } = "";
    /// <summary>ソースごとの値。そのソースに無ければ null。</summary>
    public string?[] Values { get; init; } = Array.Empty<string?>();
    public bool AllPresent => Values.All(v => v != null);
    /// <summary>全ソースにあり、値がすべて同じ。</summary>
    public bool AllEqual => AllPresent && Values.Distinct().Count() == 1;
}

/// <summary>3つ以上の表を、キーで突き合わせる。キーの正規化は共通設定を使い、キーが重複する行は最初の1件を使い DuplicateKeys に記録する。</summary>
public static class MultiMatcher
{
    public static (List<MultiRow> Rows, List<string> DuplicateKeys) Match(IReadOnlyList<MultiSource> sources, NormalizeOptions? keyNormalize = null)
    {
        if (sources.Count < 2) throw new ArgumentException("2つ以上の表が必要です。");
        var norm = keyNormalize ?? new NormalizeOptions();
        var maps = new List<Dictionary<string, string>>(); var dups = new SortedSet<string>(StringComparer.Ordinal);
        var display = new Dictionary<string, string>();
        foreach (var s in sources)
        {
            var m = new Dictionary<string, string>();
            foreach (var row in s.Table.Rows)
            {
                var raw = s.KeyColumn < row.Length ? row[s.KeyColumn] : "";
                var k = Normalizer.Normalize(raw, norm);
                if (k == "") continue;
                if (m.ContainsKey(k)) { dups.Add(raw); continue; }
                m[k] = s.ValueColumn < row.Length ? row[s.ValueColumn] : "";
                display.TryAdd(k, raw);
            }
            maps.Add(m);
        }
        var keys = maps.SelectMany(m => m.Keys).Distinct().OrderBy(k => k, StringComparer.Ordinal);
        var rows = keys.Select(k => new MultiRow { Key = display[k], Values = maps.Select(m => m.TryGetValue(k, out var v) ? v : null).ToArray() }).ToList();
        return (rows, dups.ToList());
    }
}

/// <summary>3表以上の照合結果をExcelに出力する。全表で同じ値の行は「一致」、全表にあるが値が違う行は「相違」、欠けている行は「欠け」。</summary>
public static class MultiExporter
{
    public static string Judge(MultiRow r) => r.AllEqual ? "一致" : r.AllPresent ? "相違" : "欠け";

    public static void Export(string path, IReadOnlyList<string> sourceNames, IReadOnlyList<MultiRow> rows, IReadOnlyList<string> duplicateKeys)
    {
        using var wb = new ClosedXML.Excel.XLWorkbook();
        var ws = wb.AddWorksheet("3表照合");
        ws.Cell(1, 1).Value = "キー"; ws.Cell(1, 2).Value = "判定";
        for (var i = 0; i < sourceNames.Count; i++) ws.Cell(1, 3 + i).Value = sourceNames[i];
        ws.Row(1).Style.Font.Bold = true;
        for (var r = 0; r < rows.Count; r++)
        {
            var row = rows[r]; var j = Judge(row);
            // 先頭が = + - @ の値が数式として解釈されないよう、必ず文字列で書く
            ws.Cell(r + 2, 1).Value = (ClosedXML.Excel.XLCellValue)row.Key; ws.Cell(r + 2, 1).Style.NumberFormat.Format = "@";
            ws.Cell(r + 2, 2).Value = j;
            for (var i = 0; i < row.Values.Length; i++)
            {
                var cell = ws.Cell(r + 2, 3 + i);
                if (row.Values[i] is { } v) { cell.Value = (ClosedXML.Excel.XLCellValue)v; cell.Style.NumberFormat.Format = "@"; }
                else { cell.Value = "（なし）"; cell.Style.Font.FontColor = ClosedXML.Excel.XLColor.Gray; }
            }
            if (j != "一致") ws.Range(r + 2, 1, r + 2, 2 + sourceNames.Count).Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml(j == "相違" ? "#FFF2A8" : "#F8CBAD");
        }
        ws.SheetView.FreezeRows(1);
        if (rows.Count > 0) ws.Range(1, 1, rows.Count + 1, 2 + sourceNames.Count).SetAutoFilter();
        ws.Columns().AdjustToContents(1, Math.Min(rows.Count + 1, 500));
        if (duplicateKeys.Count > 0)
        {
            var d = wb.AddWorksheet("重複キー");
            d.Cell(1, 1).Value = "キーが重複していた値（最初の1件を使用）"; d.Cell(1, 1).Style.Font.Bold = true;
            for (var i = 0; i < duplicateKeys.Count; i++) { d.Cell(i + 2, 1).Value = (ClosedXML.Excel.XLCellValue)duplicateKeys[i]; d.Cell(i + 2, 1).Style.NumberFormat.Format = "@"; }
            d.Columns().AdjustToContents();
        }
        wb.SaveAs(path);
    }
}
