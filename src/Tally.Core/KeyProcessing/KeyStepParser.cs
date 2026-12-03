using Tally.Core.Models;
using Tally.Core.Reading;

namespace Tally.Core.KeyProcessing;

/// <summary>
/// 加工ステップの簡易記法を解析する。ステップは「;」区切り。
/// 例: PAD(5);CONCAT(日付,-);RIGHT(10)
/// 対応: LEFT(n) RIGHT(n) MID(開始,文字数) SPLIT(区切り,n) BEFORE(文字) AFTER(文字) REGEX(式)
///       CONCAT(列名,区切り) PREPEND(文字) APPEND(文字) REPLACE(元=>先,…) PAD(桁) STRIP0 NUM DATE MAP(対応表ファイル)
/// </summary>
public static class KeyStepParser
{
    public static List<KeyStep> Parse(string text, IReadOnlyList<string> headers)
    {
        var steps = new List<KeyStep>();
        foreach (var raw in SplitTop(text ?? "", ';'))
        {
            var s = raw.Trim();
            if (s.Length == 0) continue;
            var open = s.IndexOf('(');
            string name, arg;
            if (open < 0) { name = s; arg = ""; }
            else
            {
                if (!s.EndsWith(')')) throw new FormatException($"括弧が閉じていません: {s}");
                name = s[..open]; arg = s[(open + 1)..^1];
            }
            steps.Add(Build(name.Trim().ToUpperInvariant(), arg, headers, s));
        }
        return steps;
    }

    public static string Format(IEnumerable<KeyStep> steps) => string.Join(";", steps.Select(s => s.Describe()));

    private static KeyStep Build(string name, string arg, IReadOnlyList<string> headers, string src)
    {
        int Int(string x) => int.TryParse(x.Trim(), out var n) ? n : throw new FormatException($"数値が必要です: {src}");
        var p = arg.Split(',');
        switch (name)
        {
            case "LEFT": return new LeftStep { Count = Int(arg) };
            case "RIGHT": return new RightStep { Count = Int(arg) };
            case "MID": return new MidStep { Start = Int(p[0]), Length = p.Length > 1 ? Int(p[1]) : throw new FormatException($"MID(開始,文字数): {src}") };
            case "SPLIT": return new SplitStep { Delimiter = p[0], Index = p.Length > 1 ? Int(p[1]) : 1 };
            case "BEFORE": return new BeforeStep { Delimiter = arg };
            case "AFTER": return new AfterStep { Delimiter = arg };
            case "REGEX": return new RegexStep { Pattern = arg };
            case "CONCAT":
            {
                var label = p[0].Trim();
                var idx = IndexOf(headers, label);
                if (idx < 0) throw new FormatException($"列が見つかりません: {label}");
                return new ConcatColumnStep { Column = idx, ColumnLabel = label, Separator = p.Length > 1 ? string.Join(",", p.Skip(1)) : "-" };
            }
            case "PREPEND": return new PrependStep { Text = arg };
            case "APPEND": return new AppendStep { Text = arg };
            case "REPLACE":
            {
                var rules = new List<ReplaceRule>();
                foreach (var r in arg.Split(','))
                {
                    var i = r.IndexOf("=>", StringComparison.Ordinal);
                    if (i < 0) throw new FormatException($"置換は 元=>先 の形式です: {src}");
                    rules.Add(new ReplaceRule { From = r[..i], To = r[(i + 2)..] });
                }
                return new ReplaceStep { Rules = rules };
            }
            case "PAD": return new PadZeroStep { Width = Int(arg) };
            case "STRIP0": return new StripZeroStep();
            case "NUM": return new ToNumberStep();
            case "DATE": return new ToDateStep();
            case "MAP": return LoadMap(arg.Trim());
            default: throw new FormatException($"未知の加工です: {name}");
        }
    }

    private static int IndexOf(IReadOnlyList<string> headers, string label)
    {
        for (var i = 0; i < headers.Count; i++) if (headers[i] == label) return i;
        return -1;
    }

    /// <summary>対応表は先頭2列（変換前、変換後）の表。1行目は見出し。</summary>
    private static MapTableStep LoadMap(string path)
    {
        var t = TableLoader.Load(path, new LoadOptions());
        var map = new Dictionary<string, string>();
        foreach (var r in t.Rows) if (r.Length >= 2 && r[0].Length > 0) map[r[0]] = r[1];
        return new MapTableStep { SourcePath = path, Map = map };
    }

    /// <summary>括弧の外にある区切り文字だけで分割する。</summary>
    private static IEnumerable<string> SplitTop(string text, char sep)
    {
        var depth = 0; var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '(') depth++;
            else if (text[i] == ')') depth = Math.Max(0, depth - 1);
            else if (text[i] == sep && depth == 0) { yield return text[start..i]; start = i + 1; }
        }
        yield return text[start..];
    }
}
