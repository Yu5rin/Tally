using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Tally.Core.Matching;

namespace Tally.Core.Checking;

/// <summary>画面の1行分のルール指定。列は見出し名を「、」か「,」で区切り、パラメータは種類ごとの書式（下の Types を参照）。</summary>
public sealed record CheckRuleSpec(string Type, string Columns, string Param);

/// <summary>画面の入力（種類・列名・パラメータの文字列）から CheckRule を作り、保存・復元する。保存形式は CheckRule の JSON（type で種類を区別）。</summary>
public static class CheckRuleBuilder
{
    public sealed record TypeInfo(string Type, string Label, bool MultiColumn, string ParamHint);

    public static readonly IReadOnlyList<TypeInfo> Types = new[]
    {
        new TypeInfo("duplicate", "重複", true, ""),
        new TypeInfo("required", "必須（空欄）", true, ""),
        new TypeInfo("length", "桁数・文字数", false, "桁数（例: 8）"),
        new TypeInfo("formatMix", "書式の揺れ", false, ""),
        new TypeInfo("range", "値の範囲", false, "最小~最大（例: 0~100、日付は 2020/1/1~2030/12/31。片方だけも可）"),
        new TypeInfo("allowed", "許可リスト", false, "許可する値を「、」区切り（例: A、B、C）"),
        new TypeInfo("outlier", "外れ値", false, "標準偏差の何倍か（既定 3）"),
    };

    public static string Label(string type) => Types.FirstOrDefault(t => t.Type == type)?.Label ?? type;

    private static readonly char[] ColumnSeparators = { '、', ',', '，' };

    /// <summary>列の指定を、見出し名に分ける。見出し自体に「、」「,」を含む列も扱えるよう、すべての語が見出しと一致する分け方を、長い見出しから順に試す
    /// （行き止まったら戻って別の分け方を試す）。そういう分け方が無いときは、区切りで分けた語を返し、呼び出し側が「見つかりません」と知らせる。</summary>
    internal static List<string> SplitColumns(string columns, IReadOnlyList<string> headers)
    {
        var s = columns.Trim();
        bool IsGap(char c) => ColumnSeparators.Contains(c) || char.IsWhiteSpace(c);
        int SkipGaps(int i) { while (i < s.Length && IsGap(s[i])) i++; return i; }
        var failed = new HashSet<int>();   // ここから先は分けられないと分かった位置（同じ所を何度も試さない）

        List<string>? Try(int pos)
        {
            pos = SkipGaps(pos);
            if (pos >= s.Length) return new List<string>();
            if (failed.Contains(pos)) return null;
            foreach (var h in headers.Where(h => h.Length > 0 && pos + h.Length <= s.Length).Distinct().OrderByDescending(h => h.Length))
            {
                if (string.CompareOrdinal(s, pos, h, 0, h.Length) != 0) continue;
                var end = pos + h.Length;
                if (end < s.Length && !IsGap(s[end])) continue;   // 見出しの途中で切れた一致は取らない
                var rest = Try(end);
                if (rest != null) { rest.Insert(0, h); return rest; }
            }
            failed.Add(pos);
            return null;
        }

        var exact = Try(0);
        if (exact != null) return exact;
        // 全部が見出しとして分けられないとき（見つからない列がある）: 区切りで分けた語を返し、見つからない列名を知らせる
        return s.Split(ColumnSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    private static int[] Resolve(string columns, IReadOnlyList<string> headers, bool multi)
    {
        var names = SplitColumns(columns, headers);
        if (names.Count == 0) throw new FormatException("列を指定してください。");
        if (!multi && names.Count > 1) throw new FormatException("この種類は列を1つだけ指定してください。");
        return names.Select(n =>
        {
            var i = headers.ToList().IndexOf(n);
            if (i < 0) throw new FormatException($"列「{n}」が見つかりません。見出し: {string.Join("、", headers)}");
            return i;
        }).ToArray();
    }

    public static CheckRule Build(CheckRuleSpec s, IReadOnlyList<string> headers)
    {
        var info = Types.FirstOrDefault(t => t.Type == s.Type) ?? throw new FormatException("未対応のルール種類です: " + s.Type);
        var cols = Resolve(s.Columns, headers, info.MultiColumn);
        var p = (s.Param ?? "").Trim();
        switch (s.Type)
        {
            case "duplicate": return new DuplicateRule { Columns = cols.ToList() };
            case "required": return new RequiredRule { Columns = cols.ToList() };
            case "formatMix": return new FormatMixRule { Column = cols[0] };
            case "length":
                if (!int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out var len) || len <= 0) throw new FormatException("桁数は1以上の整数で指定してください。");
                return new LengthRule { Column = cols[0], Length = len };
            case "allowed":
                var list = p.Split(new[] { '、', ',', '，' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                if (list.Count == 0) throw new FormatException("許可する値を指定してください。");
                return new AllowedListRule { Column = cols[0], Allowed = list };
            case "outlier":
                if (p.Length == 0) return new OutlierRule { Column = cols[0] };
                if (!double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var sg) || sg <= 0) throw new FormatException("標準偏差の倍率は正の数で指定してください。");
                return new OutlierRule { Column = cols[0], Sigma = sg };
            default:
                return BuildRange(cols[0], p);
        }
    }

    private static RangeRule BuildRange(int col, string p)
    {
        var parts = p.Split('~', '〜', '～');
        if (parts.Length != 2 || (parts[0].Trim().Length == 0 && parts[1].Trim().Length == 0)) throw new FormatException("範囲は「最小~最大」の形で指定してください（片方だけも可）。");
        static string Num(string x) => x.Normalize(System.Text.NormalizationForm.FormKC).Replace(",", "").Trim();   // 全角数字・桁区切りを許す
        var lo = Num(parts[0]); var hi = Num(parts[1]);
        var r = new RangeRule { Column = col };
        decimal d;
        if ((lo.Length == 0 || decimal.TryParse(lo, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) && (hi.Length == 0 || decimal.TryParse(hi, NumberStyles.Float, CultureInfo.InvariantCulture, out d)))
        {
            if (lo.Length > 0) r.Min = decimal.Parse(lo, NumberStyles.Float, CultureInfo.InvariantCulture);
            if (hi.Length > 0) r.Max = decimal.Parse(hi, NumberStyles.Float, CultureInfo.InvariantCulture);
            if (r.Min > r.Max) throw new FormatException("最小が最大より大きくなっています。");
            return r;
        }
        DateTime? Date(string s) => s.Length == 0 ? null : Normalizer.TryParseDate(s, out var dt) ? dt : throw new FormatException($"数値でも日付でもありません: {s}");
        r.DateMin = Date(lo); r.DateMax = Date(hi);
        if (r.DateMin > r.DateMax) throw new FormatException("最小が最大より大きくなっています。");
        return r;
    }

    /// <summary>保存したルールを画面の行に戻す。</summary>
    public static CheckRuleSpec Describe(CheckRule rule, IReadOnlyList<string> headers)
    {
        string H(int c) => c >= 0 && c < headers.Count ? headers[c] : $"列{c + 1}";
        string Hs(IEnumerable<int> cs) => string.Join("、", cs.Select(H));
        return rule switch
        {
            DuplicateRule d => new("duplicate", Hs(d.Columns), ""),
            RequiredRule r => new("required", Hs(r.Columns), ""),
            LengthRule l => new("length", H(l.Column), l.Length.ToString(CultureInfo.InvariantCulture)),
            FormatMixRule f => new("formatMix", H(f.Column), ""),
            RangeRule g when g.DateMin != null || g.DateMax != null =>
                new("range", H(g.Column), string.Create(CultureInfo.InvariantCulture, $"{g.DateMin:yyyy/M/d}~{g.DateMax:yyyy/M/d}")),
            RangeRule g => new("range", H(g.Column), $"{g.Min?.ToString(CultureInfo.InvariantCulture)}~{g.Max?.ToString(CultureInfo.InvariantCulture)}"),
            AllowedListRule a => new("allowed", H(a.Column), string.Join("、", a.Allowed)),
            OutlierRule o => new("outlier", H(o.Column), o.Sigma.ToString(CultureInfo.InvariantCulture)),
            _ => throw new NotSupportedException("未対応のルールです: " + rule.GetType().Name),
        };
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // 日本語を読める形で保存
    };

    /// <summary>保存形式の版。2 以降は、列を見出し名で持つ（列の並びが変わった表でも、同じ列を検査する）。</summary>
    private sealed class RuleFile
    {
        public int Version { get; set; } = 2;
        public List<CheckRuleSpec> Rules { get; set; } = new();
    }

    private static IReadOnlyList<int>? ColumnsOf(CheckRule r) => r switch { DuplicateRule d => d.Columns, RequiredRule q => q.Columns, _ => null };

    /// <summary>ルールを、見出し名で保存する。</summary>
    public static void Save(string path, IReadOnlyList<CheckRule> rules, IReadOnlyList<string> headers)
    {
        var file = new RuleFile { Rules = rules.Select(r => Describe(r, headers)).ToList() };
        // 複数の列は「、」でつないで保存するので、見出し自体に「、」「,」を含む列があると、読み込みで別の列に分かれることがある。保存の前に、同じ列に戻るか確かめる
        for (var i = 0; i < rules.Count; i++)
        {
            if (ColumnsOf(rules[i]) is not { } cols) continue;
            var back = Resolve(file.Rules[i].Columns, headers, true);
            if (!back.SequenceEqual(cols))
                throw new FormatException($"列「{file.Rules[i].Columns}」は、見出しに「、」や「,」を含む列があるため、保存すると別の列に読み取られるおそれがあります。見出しを直してから保存してください。");
        }
        File.WriteAllText(path, JsonSerializer.Serialize(file, Json));
    }

    /// <summary>読み込んだルールと、古い形式（列番号で保存）だったか。</summary>
    public sealed record LoadResult(List<CheckRule> Rules, bool LegacyColumnNumbers);

    /// <summary>ルールを読む。見出し名の形式は、いまの表の見出しに当てはめ、無い列があればエラーにする。古い形式（列番号）も読めるが、並びが違う表では別の列になるため、呼び出し側で確認を促す。</summary>
    public static LoadResult Load(string path, IReadOnlyList<string> headers)
    {
        try
        {
            var text = File.ReadAllText(path);
            if (text.TrimStart().StartsWith("["))
                return new LoadResult(JsonSerializer.Deserialize<List<CheckRule>>(text, Json) ?? new(), true);
            var file = JsonSerializer.Deserialize<RuleFile>(text, Json) ?? new();
            return new LoadResult(file.Rules.Select(r => Build(r, headers)).ToList(), false);
        }
        catch (Exception ex) when (ex is NotSupportedException || ex is JsonException)
        {
            throw new FormatException("ルールの保存形式が正しくありません（種類を表す type が各ルールの先頭に必要です）: " + ex.Message);
        }
    }
}
