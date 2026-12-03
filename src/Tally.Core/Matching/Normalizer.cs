using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Tally.Core.Matching;

/// <summary>比較前の表記揺れ吸収。元データは書き換えず、比較用の値だけを返す。</summary>
public static class Normalizer
{
    private static readonly Regex Hyphens = new("[‐‑‒–—―−－ー]", RegexOptions.Compiled);
    private static readonly Regex LongVowelNearAscii = new("(?<=[A-Za-z0-9])ー|ー(?=[A-Za-z0-9])", RegexOptions.Compiled);
    private static readonly Regex Corp = new("\\(株\\)|\\(有\\)|\\(合\\)|株式会社|有限会社|合同会社|合資会社|合名会社", RegexOptions.Compiled);
    private static readonly Regex DateYmd = new(@"^(\d{4})[/\-.年](\d{1,2})[/\-.月](\d{1,2})日?(?:[ T]\d{1,2}:\d{2}(?::\d{2})?)?$", RegexOptions.Compiled);
    private static readonly Regex DateJp = new(@"^([MTSHRmtshr]|明治|大正|昭和|平成|令和)\s*(\d{1,2}|元)[./\-年](\d{1,2})[./\-月](\d{1,2})日?$", RegexOptions.Compiled);
    private static readonly Regex NumberLike = new(@"^[+-]?\d+(\.\d+)?$", RegexOptions.Compiled);

    public static string Normalize(string? input, NormalizeOptions o)
    {
        var s = input ?? "";
        if (o.RemoveNewlines) s = s.Replace("\r", "").Replace("\n", "");
        if (o.UnifyWidth) s = s.Normalize(NormalizationForm.FormKC);
        if (o.TrimEdges) s = s.Trim().Trim('　');
        if (o.UnifyBrackets)
            s = s.Replace('（', '(').Replace('）', ')').Replace("㈱", "(株)").Replace("㈲", "(有)");
        if (o.UnifyHyphen) s = LongVowelNearAscii.Replace(s, "-").Replace("ー", "ー");
        if (o.UnifyHyphen) s = Hyphens.Replace(s, m => m.Value == "ー" ? m.Value : "-");
        if (o.IgnoreCorporateForm)
        {
            s = Corp.Replace(s, "");
            if (o.TrimEdges) s = s.Trim().Trim('\u3000');
        }
        if (o.RemoveInnerSpaces) s = s.Replace(" ", "").Replace("　", "");
        if (o.IgnoreCase) s = s.ToLowerInvariant();
        if (o.IgnoreHiraKata) s = ToKatakana(s);
        if (o.UnifyDate && TryParseDate(s, out var d)) s = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        else if (o.UnifyNumber) s = UnifyNumber(s);
        if (o.IgnoreLeadingZeros && s.Length > 1 && s.All(char.IsDigit)) s = s.TrimStart('0').PadLeft(1, '0');
        if (o.EmptyAsDash && s == "-") s = "";
        if (o.EmptyAsZero && s.Length == 0) s = "0";
        return s;
    }

    private static string ToKatakana(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s) sb.Append(ch is >= 'ぁ' and <= 'ゖ' ? (char)(ch + 0x60) : ch);
        return sb.ToString();
    }

    /// <summary>「1,000」「￥1,000」「1000.0」を同じ表記にそろえる。先頭ゼロの品番などは数値化しない。</summary>
    private static string UnifyNumber(string s)
    {
        var t = s.Replace(",", "").Replace("￥", "").Replace("¥", "").Replace("円", "");
        if (!NumberLike.IsMatch(t)) return s;
        var digits = t.TrimStart('+', '-');
        if (digits.Length > 1 && digits[0] == '0' && digits[1] != '.') return s;   // 00123 は文字列扱い
        if (!decimal.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return s;
        return (v / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);
    }

    public static bool TryParseDate(string s, out DateTime date)
    {
        date = default;
        var m = DateYmd.Match(s);
        if (m.Success) return TryMake(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), out date);
        m = DateJp.Match(s);
        if (m.Success)
        {
            var era = m.Groups[1].Value.ToUpperInvariant();
            var baseYear = era switch
            {
                "M" or "明治" => 1867, "T" or "大正" => 1911, "S" or "昭和" => 1925,
                "H" or "平成" => 1988, "R" or "令和" => 2018, _ => 0,
            };
            var y = m.Groups[2].Value == "元" ? 1 : int.Parse(m.Groups[2].Value);
            return TryMake(baseYear + y, int.Parse(m.Groups[3].Value), int.Parse(m.Groups[4].Value), out date);
        }
        return false;
    }

    private static bool TryMake(int y, int mo, int d, out DateTime date)
    {
        date = default;
        if (y < 1 || y > 9999 || mo < 1 || mo > 12 || d < 1 || d > DateTime.DaysInMonth(y, mo)) return false;
        date = new DateTime(y, mo, d);
        return true;
    }
}
