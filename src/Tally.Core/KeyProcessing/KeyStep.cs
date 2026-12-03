using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Tally.Core.KeyProcessing;

/// <summary>キー加工の1ステップ。元データは書き換えず、照合用の仮想値だけを返す。</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(LeftStep), "left")]
[JsonDerivedType(typeof(RightStep), "right")]
[JsonDerivedType(typeof(MidStep), "mid")]
[JsonDerivedType(typeof(SplitStep), "split")]
[JsonDerivedType(typeof(BeforeStep), "before")]
[JsonDerivedType(typeof(AfterStep), "after")]
[JsonDerivedType(typeof(RegexStep), "regex")]
[JsonDerivedType(typeof(ConcatColumnStep), "concat")]
[JsonDerivedType(typeof(PrependStep), "prepend")]
[JsonDerivedType(typeof(AppendStep), "append")]
[JsonDerivedType(typeof(ReplaceStep), "replace")]
[JsonDerivedType(typeof(PadZeroStep), "pad")]
[JsonDerivedType(typeof(StripZeroStep), "strip0")]
[JsonDerivedType(typeof(ToNumberStep), "num")]
[JsonDerivedType(typeof(ToDateStep), "date")]
[JsonDerivedType(typeof(MapTableStep), "map")]
public abstract class KeyStep
{
    /// <param name="value">ここまでの加工結果</param>
    /// <param name="cell">同じ行の別列の元の値を返す（列結合用）</param>
    public abstract string Apply(string value, Func<int, string> cell);
    public abstract string Describe();
}

public sealed class LeftStep : KeyStep
{
    public int Count { get; set; }
    public override string Apply(string v, Func<int, string> c) => v.Length <= Count ? v : v[..Math.Max(0, Count)];
    public override string Describe() => $"LEFT({Count})";
}

public sealed class RightStep : KeyStep
{
    public int Count { get; set; }
    public override string Apply(string v, Func<int, string> c) => v.Length <= Count ? v : v[^Math.Max(0, Count)..];
    public override string Describe() => $"RIGHT({Count})";
}

public sealed class MidStep : KeyStep
{
    /// <summary>開始位置（1始まり）。</summary>
    public int Start { get; set; } = 1;
    public int Length { get; set; }
    public override string Apply(string v, Func<int, string> c)
    {
        var s = Math.Max(1, Start) - 1;
        if (s >= v.Length) return "";
        return v.Substring(s, Math.Min(Math.Max(0, Length), v.Length - s));
    }
    public override string Describe() => $"MID({Start},{Length})";
}

public sealed class SplitStep : KeyStep
{
    public string Delimiter { get; set; } = "-";
    /// <summary>n番目（1始まり）。</summary>
    public int Index { get; set; } = 1;
    public override string Apply(string v, Func<int, string> c)
    {
        if (Delimiter.Length == 0) return v;
        var parts = v.Split(Delimiter);
        return Index >= 1 && Index <= parts.Length ? parts[Index - 1] : "";
    }
    public override string Describe() => $"SPLIT({Delimiter},{Index})";
}

public sealed class BeforeStep : KeyStep
{
    public string Delimiter { get; set; } = "";
    public override string Apply(string v, Func<int, string> c)
    {
        var i = Delimiter.Length == 0 ? -1 : v.IndexOf(Delimiter, StringComparison.Ordinal);
        return i < 0 ? v : v[..i];
    }
    public override string Describe() => $"BEFORE({Delimiter})";
}

public sealed class AfterStep : KeyStep
{
    public string Delimiter { get; set; } = "";
    public override string Apply(string v, Func<int, string> c)
    {
        var i = Delimiter.Length == 0 ? -1 : v.IndexOf(Delimiter, StringComparison.Ordinal);
        return i < 0 ? v : v[(i + Delimiter.Length)..];
    }
    public override string Describe() => $"AFTER({Delimiter})";
}

public sealed class RegexStep : KeyStep
{
    public string Pattern { get; set; } = "";
    public override string Apply(string v, Func<int, string> c)
    {
        var m = Regex.Match(v, Pattern, RegexOptions.None, TimeSpan.FromSeconds(1));
        if (!m.Success) return "";
        // グループ1があればそれを、なければ一致全体を返す
        return m.Groups.Count > 1 && m.Groups[1].Success ? m.Groups[1].Value : m.Value;
    }
    public override string Describe() => $"REGEX({Pattern})";
}

public sealed class ConcatColumnStep : KeyStep
{
    public int Column { get; set; }
    public string Separator { get; set; } = "-";
    public string ColumnLabel { get; set; } = "";
    public override string Apply(string v, Func<int, string> c) => v + Separator + c(Column);
    public override string Describe() => $"CONCAT({(ColumnLabel.Length > 0 ? ColumnLabel : Column.ToString())},{Separator})";
}

public sealed class PrependStep : KeyStep
{
    public string Text { get; set; } = "";
    public override string Apply(string v, Func<int, string> c) => Text + v;
    public override string Describe() => $"PREPEND({Text})";
}

public sealed class AppendStep : KeyStep
{
    public string Text { get; set; } = "";
    public override string Apply(string v, Func<int, string> c) => v + Text;
    public override string Describe() => $"APPEND({Text})";
}

public sealed class ReplaceStep : KeyStep
{
    /// <summary>置換ルール（順に適用）。</summary>
    public List<ReplaceRule> Rules { get; set; } = new();
    public override string Apply(string v, Func<int, string> c)
    {
        foreach (var r in Rules) if (r.From.Length > 0) v = v.Replace(r.From, r.To);
        return v;
    }
    public override string Describe() => "REPLACE(" + string.Join(",", Rules.Select(r => $"{r.From}=>{r.To}")) + ")";
}

public sealed class ReplaceRule
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
}

public sealed class PadZeroStep : KeyStep
{
    public int Width { get; set; }
    public override string Apply(string v, Func<int, string> c) => v.PadLeft(Width, '0');
    public override string Describe() => $"PAD({Width})";
}

public sealed class StripZeroStep : KeyStep
{
    public override string Apply(string v, Func<int, string> c)
    {
        var t = v.TrimStart('0');
        return t.Length == 0 && v.Length > 0 ? "0" : t;
    }
    public override string Describe() => "STRIP0";
}

public sealed class ToNumberStep : KeyStep
{
    public override string Apply(string v, Func<int, string> c)
    {
        var t = v.Normalize(NormalizationForm.FormKC).Replace(",", "").Replace("￥", "").Replace("¥", "").Trim();
        return decimal.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
            ? (d / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture) : v;
    }
    public override string Describe() => "NUM";
}

public sealed class ToDateStep : KeyStep
{
    public override string Apply(string v, Func<int, string> c) =>
        Matching.Normalizer.TryParseDate(v.Normalize(NormalizationForm.FormKC).Trim(), out var d)
            ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : v;
    public override string Describe() => "DATE";
}

/// <summary>別ファイルの対応表（旧品番→新品番など）で読み替える。対応表に無い値はそのまま。</summary>
public sealed class MapTableStep : KeyStep
{
    public string SourcePath { get; set; } = "";
    public Dictionary<string, string> Map { get; set; } = new();
    public override string Apply(string v, Func<int, string> c) => Map.TryGetValue(v, out var n) ? n : v;
    public override string Describe() => $"MAP({SourcePath})";
}
