using System.Globalization;
using ClosedXML.Excel;

namespace Tally.Core.Formulas;

public enum FormulaDiffKind { FormulaChanged, FormulaToValue, ValueToFormula, ValueChanged }

/// <summary>数式比較の結果1件。セルはシート名とA1形式の番地で示す。</summary>
public sealed record FormulaDiff(string Sheet, string Address, FormulaDiffKind Kind,
    string OldFormula, string NewFormula, string OldValue, string NewValue);

/// <summary>Excel同士の数式比較。値は同じでも数式が壊れている（値で上書きされた、参照がずれた）セルを見つける。</summary>
public static class FormulaComparer
{
    public static List<FormulaDiff> Compare(string oldPath, string newPath)
    {
        using var oldWb = Open(oldPath);
        using var newWb = Open(newPath);
        var diffs = new List<FormulaDiff>();
        foreach (var newWs in newWb.Worksheets)
        {
            if (!oldWb.TryGetWorksheet(newWs.Name, out var oldWs)) continue;   // 追加・削除されたシートは対象外
            var addresses = new SortedSet<(int Row, int Col)>();
            foreach (var c in oldWs.CellsUsed()) addresses.Add((c.Address.RowNumber, c.Address.ColumnNumber));
            foreach (var c in newWs.CellsUsed()) addresses.Add((c.Address.RowNumber, c.Address.ColumnNumber));
            foreach (var (row, col) in addresses)
            {
                var o = oldWs.Cell(row, col); var n = newWs.Cell(row, col);
                var d = CompareCell(newWs.Name, n.Address.ToStringRelative(), o, n);
                if (d != null) diffs.Add(d);
            }
        }
        return diffs;
    }

    private static XLWorkbook Open(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var ms = new MemoryStream();
        fs.CopyTo(ms);
        ms.Position = 0;
        return new XLWorkbook(ms);
    }

    private static FormulaDiff? CompareCell(string sheet, string address, IXLCell o, IXLCell n)
    {
        var of = o.HasFormula; var nf = n.HasFormula;
        var ov = ValueText(o); var nv = ValueText(n);
        if (of && nf)
        {
            // 相対参照はR1C1形式に換算して比べる。コピーで番地がずれただけの数式は同一とみなす
            if (Canonical(o.FormulaR1C1) == Canonical(n.FormulaR1C1)) return null;
            return new FormulaDiff(sheet, address, FormulaDiffKind.FormulaChanged, "=" + o.FormulaA1, "=" + n.FormulaA1, ov, nv);
        }
        if (of) return new FormulaDiff(sheet, address, FormulaDiffKind.FormulaToValue, "=" + o.FormulaA1, "", ov, nv);
        if (nf) return new FormulaDiff(sheet, address, FormulaDiffKind.ValueToFormula, "", "=" + n.FormulaA1, ov, nv);
        return ov == nv ? null : new FormulaDiff(sheet, address, FormulaDiffKind.ValueChanged, "", "", ov, nv);
    }

    private static string Canonical(string f) => f.Replace(" ", "").TrimStart('=').ToUpperInvariant();

    private static string ValueText(IXLCell c)
    {
        var v = c.HasFormula ? c.CachedValue : c.Value;
        return v.IsBlank ? "" : v.IsDateTime ? v.GetDateTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
             : v.IsNumber ? v.GetNumber().ToString("R", CultureInfo.InvariantCulture) : v.ToString(CultureInfo.InvariantCulture);
    }

    public static string KindLabel(FormulaDiffKind k) => k switch
    {
        FormulaDiffKind.FormulaChanged => "数式変更", FormulaDiffKind.FormulaToValue => "数式→値（上書き）",
        FormulaDiffKind.ValueToFormula => "値→数式", _ => "値のみ変更",
    };

    /// <summary>変更セルの一覧（シート・番地・旧数式・新数式・旧値・新値）をExcelに出力する。</summary>
    public static void Export(string path, IReadOnlyList<FormulaDiff> diffs)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("数式比較");
        string[] head = { "判定", "シート", "番地", "旧数式", "新数式", "旧値", "新値" };
        for (var c = 0; c < head.Length; c++) ws.Cell(1, c + 1).Value = head[c];
        for (var i = 0; i < diffs.Count; i++)
        {
            var d = diffs[i];
            string[] vals = { KindLabel(d.Kind), d.Sheet, d.Address, d.OldFormula, d.NewFormula, d.OldValue, d.NewValue };
            // 数式は式として解釈されないよう、必ず文字列で書く
            for (var c = 0; c < vals.Length; c++) { var cell = ws.Cell(i + 2, c + 1); cell.Value = (XLCellValue)vals[c]; cell.Style.NumberFormat.Format = "@"; }
        }
        ws.Row(1).Style.Font.Bold = true;
        ws.SheetView.FreezeRows(1);
        if (diffs.Count > 0) ws.Range(1, 1, diffs.Count + 1, head.Length).SetAutoFilter();
        ws.Columns().AdjustToContents(1, Math.Min(diffs.Count + 1, 500));
        wb.SaveAs(path);
    }

    /// <summary>新版ファイルのコピーに、変更セルの色付けとコメントをする。</summary>
    public static void WriteColored(string newPath, string dest, IReadOnlyList<FormulaDiff> diffs)
    {
        if (Path.GetFullPath(newPath).Equals(Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("元ファイルは上書きできません。別名で保存してください。");
        using var wb = Open(newPath);
        foreach (var d in diffs)
        {
            if (!wb.TryGetWorksheet(d.Sheet, out var ws)) continue;
            var cell = ws.Cell(d.Address);
            cell.Style.Fill.BackgroundColor = d.Kind switch
            {
                FormulaDiffKind.FormulaToValue => XLColor.FromHtml("#F8CBAD"),   // 数式が壊れた疑い
                FormulaDiffKind.ValueChanged => XLColor.FromHtml("#FFF2A8"),
                _ => XLColor.FromHtml("#BDD7EE"),
            };
            cell.CreateComment().AddText($"{KindLabel(d.Kind)}\n旧: {(d.OldFormula.Length > 0 ? d.OldFormula : d.OldValue)}");
        }
        wb.SaveAs(dest);
    }
}
