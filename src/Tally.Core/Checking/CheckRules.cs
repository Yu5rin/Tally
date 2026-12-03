using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Tally.Core.KeyProcessing;
using Tally.Core.Matching;
using Tally.Core.Models;

namespace Tally.Core.Checking;

public enum CheckKind { Duplicate, Empty, Length, FormatMix, Range, NotAllowed, Outlier }

/// <summary>単体チェックの指摘1件。Rowは表の行インデックス（0始まり）。</summary>
public sealed record CheckIssue(int Row, int Column, CheckKind Kind, string Message);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(DuplicateRule), "duplicate")]
[JsonDerivedType(typeof(RequiredRule), "required")]
[JsonDerivedType(typeof(LengthRule), "length")]
[JsonDerivedType(typeof(FormatMixRule), "formatMix")]
[JsonDerivedType(typeof(RangeRule), "range")]
[JsonDerivedType(typeof(AllowedListRule), "allowed")]
[JsonDerivedType(typeof(OutlierRule), "outlier")]
public abstract class CheckRule
{
    public abstract IEnumerable<CheckIssue> Check(Table t);

    protected static bool IsBlank(string s) => string.IsNullOrWhiteSpace(s);
}

/// <summary>指定列（加工キー可）の値が重複している行。</summary>
public sealed class DuplicateRule : CheckRule
{
    public List<int> Columns { get; set; } = new();
    public Dictionary<int, List<KeyStep>> Steps { get; set; } = new();
    public NormalizeOptions Normalize { get; set; } = new();

    public override IEnumerable<CheckIssue> Check(Table t)
    {
        var groups = new Dictionary<string, List<int>>();
        for (var i = 0; i < t.Rows.Count; i++)
        {
            var parts = Columns.Select(c => Normalizer.Normalize(KeyProcessor.Apply(t, i, c, Steps.GetValueOrDefault(c)), Normalize)).ToArray();
            if (parts.All(p => p.Length == 0)) continue;   // 空欄は重複扱いにしない（空欄チェックで拾う）
            var key = string.Join("\u001F", parts);
            (groups.TryGetValue(key, out var l) ? l : groups[key] = new()).Add(i);
        }
        foreach (var (_, rows) in groups.Where(g => g.Value.Count > 1))
            foreach (var r in rows)
                yield return new CheckIssue(r, Columns[0], CheckKind.Duplicate,
                    $"重複（{rows.Count}件）: {string.Join(" / ", Columns.Select(c => t.Cell(r, c)))}");
    }
}

/// <summary>必須に指定した列の空欄。</summary>
public sealed class RequiredRule : CheckRule
{
    public List<int> Columns { get; set; } = new();
    public override IEnumerable<CheckIssue> Check(Table t)
    {
        foreach (var c in Columns)
            for (var i = 0; i < t.Rows.Count; i++)
                if (IsBlank(t.Cell(i, c))) yield return new CheckIssue(i, c, CheckKind.Empty, $"空欄: {t.Headers[c]}");
    }
}

/// <summary>桁数・文字数が指定と違う値（例: 品番は8桁）。空欄は対象外。</summary>
public sealed class LengthRule : CheckRule
{
    public int Column { get; set; }
    public int Length { get; set; }
    public override IEnumerable<CheckIssue> Check(Table t)
    {
        for (var i = 0; i < t.Rows.Count; i++)
        {
            var v = Normalizer.Normalize(t.Cell(i, Column), new NormalizeOptions { IgnoreCase = false, UnifyDate = false, UnifyNumber = false });
            if (v.Length > 0 && v.Length != Length)
                yield return new CheckIssue(i, Column, CheckKind.Length, $"桁数が違います（{v.Length}桁、あるべき桁数は{Length}）: {t.Cell(i, Column)}");
        }
    }
}

/// <summary>同じ列に全角・半角、日付書式、数値と文字列が混在している箇所（少数派を指摘する）。</summary>
public sealed class FormatMixRule : CheckRule
{
    public int Column { get; set; }

    public override IEnumerable<CheckIssue> Check(Table t)
    {
        var kinds = new string[t.Rows.Count];
        var counts = new Dictionary<string, int>();
        for (var i = 0; i < kinds.Length; i++)
        {
            var v = t.Cell(i, Column).Trim();
            if (v.Length == 0) continue;
            kinds[i] = Classify(v);
            counts[kinds[i]] = counts.GetValueOrDefault(kinds[i]) + 1;
        }
        if (counts.Count < 2) yield break;
        var major = counts.OrderByDescending(c => c.Value).First().Key;
        for (var i = 0; i < kinds.Length; i++)
            if (kinds[i] != null && kinds[i] != major)
                yield return new CheckIssue(i, Column, CheckKind.FormatMix, $"書式が他と異なります（{kinds[i]}、多数派は{major}）: {t.Cell(i, Column)}");
    }

    /// <summary>値の書式の種別。</summary>
    internal static string Classify(string v)
    {
        var fullWidth = v.Any(c => c is >= '！' and <= '～');
        if (Regex.IsMatch(v, @"^\d{4}/\d{1,2}/\d{1,2}$")) return "日付(yyyy/m/d)";
        if (Regex.IsMatch(v, @"^\d{4}-\d{1,2}-\d{1,2}$")) return "日付(yyyy-m-d)";
        if (Regex.IsMatch(v, @"^\d{4}年\d{1,2}月\d{1,2}日$")) return "日付(和文)";
        if (Regex.IsMatch(v, @"^[MTSHR]\d{1,2}\.\d{1,2}\.\d{1,2}$")) return "日付(和暦)";
        if (fullWidth && Regex.IsMatch(v.Normalize(System.Text.NormalizationForm.FormKC), @"^[+-]?[\d,]+(\.\d+)?$")) return "全角数字";
        if (Regex.IsMatch(v, @"^[+-]?[\d,]+(\.\d+)?$")) return "数値";
        return fullWidth ? "全角混在の文字列" : "文字列";
    }
}

/// <summary>数値が範囲外、日付が下限〜上限の外。</summary>
public sealed class RangeRule : CheckRule
{
    public int Column { get; set; }
    public decimal? Min { get; set; }
    public decimal? Max { get; set; }
    public DateTime? DateMin { get; set; }
    public DateTime? DateMax { get; set; }

    public override IEnumerable<CheckIssue> Check(Table t)
    {
        for (var i = 0; i < t.Rows.Count; i++)
        {
            var raw = t.Cell(i, Column);
            if (IsBlank(raw)) continue;
            var v = Normalizer.Normalize(raw, new NormalizeOptions());
            if (Min != null || Max != null)
            {
                if (!decimal.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                    yield return new CheckIssue(i, Column, CheckKind.Range, $"数値ではありません: {raw}");
                else if ((Min != null && d < Min) || (Max != null && d > Max))
                    yield return new CheckIssue(i, Column, CheckKind.Range, $"範囲外（{Min}〜{Max}）: {raw}");
            }
            if (DateMin != null || DateMax != null)
            {
                if (!Normalizer.TryParseDate(v, out var dt))
                    yield return new CheckIssue(i, Column, CheckKind.Range, $"日付ではありません: {raw}");
                else if ((DateMin != null && dt < DateMin) || (DateMax != null && dt > DateMax))
                    yield return new CheckIssue(i, Column, CheckKind.Range, $"日付が範囲外（{DateMin:yyyy-MM-dd}〜{DateMax:yyyy-MM-dd}）: {raw}");
            }
        }
    }
}

/// <summary>決められた値以外が入っている（例: 区分は「A・B・C」のみ）。空欄は対象外。</summary>
public sealed class AllowedListRule : CheckRule
{
    public int Column { get; set; }
    public List<string> Allowed { get; set; } = new();
    public override IEnumerable<CheckIssue> Check(Table t)
    {
        var n = new NormalizeOptions();
        var set = Allowed.Select(a => Normalizer.Normalize(a, n)).ToHashSet();
        for (var i = 0; i < t.Rows.Count; i++)
        {
            var raw = t.Cell(i, Column);
            if (IsBlank(raw)) continue;
            if (!set.Contains(Normalizer.Normalize(raw, n)))
                yield return new CheckIssue(i, Column, CheckKind.NotAllowed, $"許可されていない値（許可: {string.Join("・", Allowed)}）: {raw}");
        }
    }
}

/// <summary>列の平均から標準偏差の何倍も外れた数値（既定3倍）。</summary>
public sealed class OutlierRule : CheckRule
{
    public int Column { get; set; }
    public double Sigma { get; set; } = 3;
    public override IEnumerable<CheckIssue> Check(Table t)
    {
        var values = new List<(int Row, double V)>();
        for (var i = 0; i < t.Rows.Count; i++)
            if (double.TryParse(Normalizer.Normalize(t.Cell(i, Column), new NormalizeOptions()), NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                values.Add((i, d));
        if (values.Count < 3) yield break;
        var mean = values.Average(x => x.V);
        var sd = Math.Sqrt(values.Sum(x => (x.V - mean) * (x.V - mean)) / values.Count);
        if (sd == 0) yield break;
        foreach (var (row, v) in values)
            if (Math.Abs(v - mean) > Sigma * sd)
                yield return new CheckIssue(row, Column, CheckKind.Outlier, $"外れ値（平均{mean:0.##}、標準偏差{sd:0.##}）: {t.Cell(row, Column)}");
    }
}

/// <summary>複数のルールをまとめて実行する。</summary>
public static class TableChecker
{
    public static List<CheckIssue> Run(Table t, IEnumerable<CheckRule> rules) =>
        rules.SelectMany(r => r.Check(t)).OrderBy(i => i.Row).ThenBy(i => i.Column).ToList();

    public static string KindLabel(CheckKind k) => k switch
    {
        CheckKind.Duplicate => "重複", CheckKind.Empty => "空欄", CheckKind.Length => "桁数",
        CheckKind.FormatMix => "書式の揺れ", CheckKind.Range => "値の範囲", CheckKind.NotAllowed => "許可リスト", _ => "外れ値",
    };

    /// <summary>指摘一覧をExcelに出力する（行番号は元ファイルの行番号があればそれを使う）。</summary>
    public static void Export(string path, Table t, IReadOnlyList<CheckIssue> issues)
    {
        using var wb = new ClosedXML.Excel.XLWorkbook();
        var ws = wb.AddWorksheet("単体チェック");
        string[] head = { "行", "列", "種別", "内容" };
        for (var c = 0; c < head.Length; c++) ws.Cell(1, c + 1).Value = head[c];
        var r = 2;
        foreach (var i in issues)
        {
            ws.Cell(r, 1).Value = i.Row < t.SourceRowNumbers.Count ? t.SourceRowNumbers[i.Row] : i.Row + 2;
            ws.Cell(r, 2).Value = t.Headers[i.Column];
            ws.Cell(r, 3).Value = KindLabel(i.Kind);
            ws.Cell(r, 4).Value = i.Message;
            r++;
        }
        ws.Row(1).Style.Font.Bold = true;
        ws.SheetView.FreezeRows(1);
        if (r > 2) ws.Range(1, 1, r - 1, 4).SetAutoFilter();
        ws.Columns().AdjustToContents(1, Math.Min(r, 500));
        wb.SaveAs(path);
    }
}
