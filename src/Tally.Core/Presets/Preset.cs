using Tally.Core.KeyProcessing;
using Tally.Core.Matching;
using Tally.Core.Models;

namespace Tally.Core.Presets;

public sealed class PresetKey
{
    public string Column { get; set; } = "";
    public List<KeyStep> Steps { get; set; } = new();
}

public sealed class PresetPair
{
    public string ColumnA { get; set; } = "";
    public string ColumnB { get; set; } = "";
    public string Name { get; set; } = "";
    public CompareMethod Method { get; set; }
    public decimal AbsTolerance { get; set; }
    public decimal RelTolerancePercent { get; set; }
    public int DayTolerance { get; set; }
    public bool SkipIfAEmpty { get; set; }
    public NormalizeOptions Normalize { get; set; } = new();
}

/// <summary>定型照合の設定一式。列はインデックスではなく見出し名で保存し、列の並びが変わっても使える。</summary>
public sealed class Preset
{
    public string Name { get; set; } = "";
    public string? SheetA { get; set; }
    public string? SheetB { get; set; }
    public int HeaderRowA { get; set; } = 1;
    public int HeaderRowB { get; set; } = 1;
    public List<PresetKey> KeyA { get; set; } = new();
    public List<PresetKey> KeyB { get; set; } = new();
    public KeyMatchMode KeyMode { get; set; }
    public NormalizeOptions KeyNormalize { get; set; } = new();
    public List<PresetPair> Pairs { get; set; } = new();
    /// <summary>出力ファイル名の既定。空なら標準の名前。</summary>
    public string OutputFileName { get; set; } = "";
    /// <summary>保存時のAの見出し（プリセット自動提案に使う）。</summary>
    public List<string> HeadersA { get; set; } = new();
    public List<string> HeadersB { get; set; } = new();

    public static Preset FromConfig(string name, Table a, Table b, MatchConfig cfg, LoadOptions optA, LoadOptions optB)
    {
        PresetKey K(Table t, int c, Dictionary<int, List<KeyStep>> steps) =>
            new() { Column = t.Headers[c], Steps = steps.GetValueOrDefault(c)?.ToList() ?? new() };
        return new Preset
        {
            Name = name, SheetA = optA.SheetName, SheetB = optB.SheetName,
            HeaderRowA = optA.HeaderRow, HeaderRowB = optB.HeaderRow,
            KeyA = cfg.KeyColsA.Select(c => K(a, c, cfg.KeyStepsA)).ToList(),
            KeyB = cfg.KeyColsB.Select(c => K(b, c, cfg.KeyStepsB)).ToList(),
            KeyMode = cfg.KeyMode, KeyNormalize = cfg.KeyNormalize.Clone(),
            Pairs = cfg.Pairs.Select(p => new PresetPair
            {
                ColumnA = a.Headers[p.ColA], ColumnB = b.Headers[p.ColB], Name = p.Name, Method = p.Method,
                AbsTolerance = p.AbsTolerance, RelTolerancePercent = p.RelTolerancePercent,
                DayTolerance = p.DayTolerance, SkipIfAEmpty = p.SkipIfAEmpty, Normalize = p.Normalize.Clone(),
            }).ToList(),
            HeadersA = a.Headers.ToList(), HeadersB = b.Headers.ToList(),
        };
    }

    public LoadOptions LoadOptionsA() => new() { SheetName = SheetA, HeaderRow = HeaderRowA };
    public LoadOptions LoadOptionsB() => new() { SheetName = SheetB, HeaderRow = HeaderRowB };

    /// <summary>見出し名から列インデックスを解決して照合設定にする。列が無ければ例外。</summary>
    public MatchConfig ToConfig(Table a, Table b)
    {
        var cfg = new MatchConfig { KeyMode = KeyMode, KeyNormalize = KeyNormalize.Clone() };
        foreach (var k in KeyA) { var i = Find(a, k.Column); cfg.KeyColsA.Add(i); cfg.KeyStepsA[i] = k.Steps; }
        foreach (var k in KeyB) { var i = Find(b, k.Column); cfg.KeyColsB.Add(i); cfg.KeyStepsB[i] = k.Steps; }
        foreach (var p in Pairs)
            cfg.Pairs.Add(new ColumnPair
            {
                ColA = Find(a, p.ColumnA), ColB = Find(b, p.ColumnB), Name = p.Name, Method = p.Method,
                AbsTolerance = p.AbsTolerance, RelTolerancePercent = p.RelTolerancePercent,
                DayTolerance = p.DayTolerance, SkipIfAEmpty = p.SkipIfAEmpty, Normalize = p.Normalize.Clone(),
            });
        return cfg;
    }

    private static int Find(Table t, string header)
    {
        var i = t.IndexOf(header);
        if (i < 0) throw new InvalidOperationException($"{t.Name} に列「{header}」がありません。");
        return i;
    }

    /// <summary>読み込んだ2表の列構成が、このプリセットの保存時と一致するか。</summary>
    public bool MatchesLayout(Table a, Table b) =>
        HeadersA.SequenceEqual(a.Headers) && HeadersB.SequenceEqual(b.Headers);
}
