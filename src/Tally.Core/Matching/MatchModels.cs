namespace Tally.Core.Matching;

public enum Verdict { Match, Diff, AOnly, BOnly, NeedsReview }

public enum CompareMethod { Text, Number, Date }

/// <summary>キーの一致方式。完全一致以外は、短い方が長い方に含まれるかで判定する。</summary>
public enum KeyMatchMode { Exact, Prefix, Suffix, Contains, Fuzzy }

/// <summary>比較する列のペアと比較方法。</summary>
public sealed class ColumnPair
{
    public int ColA { get; set; }
    public int ColB { get; set; }
    public string Name { get; set; } = "";
    public CompareMethod Method { get; set; } = CompareMethod.Text;
    /// <summary>数値の許容誤差（絶対値）。</summary>
    public decimal AbsTolerance { get; set; }
    /// <summary>数値の許容誤差（相対値・%）。</summary>
    public decimal RelTolerancePercent { get; set; }
    /// <summary>日付の許容日数。</summary>
    public int DayTolerance { get; set; }
    /// <summary>Aが空欄なら比較しない。</summary>
    public bool SkipIfAEmpty { get; set; }
    public NormalizeOptions Normalize { get; set; } = new();
}

public sealed class ManualPair
{
    public string KeyA { get; set; } = "";
    public string KeyB { get; set; } = "";
}

/// <summary>近い候補（Bの行と類似度）。</summary>
public sealed record Candidate(int Row, double Score);

public sealed class MatchConfig
{
    /// <summary>キー列（1〜5列）。</summary>
    public List<int> KeyColsA { get; set; } = new();
    public List<int> KeyColsB { get; set; } = new();
    public NormalizeOptions KeyNormalize { get; set; } = new();
    /// <summary>キー列ごとの加工ステップ（列インデックス→ステップ）。</summary>
    public Dictionary<int, List<KeyProcessing.KeyStep>> KeyStepsA { get; set; } = new();
    public Dictionary<int, List<KeyProcessing.KeyStep>> KeyStepsB { get; set; } = new();
    public KeyMatchMode KeyMode { get; set; } = KeyMatchMode.Exact;
    /// <summary>あいまい一致の閾値（類似度%）。</summary>
    public double FuzzyThreshold { get; set; } = 80;
    /// <summary>手動の対応付け（A行のキー表示 ↔ B行のキー表示）。プリセットに蓄積し、次回から自動で一致扱いにする。</summary>
    public List<ManualPair> ManualMap { get; set; } = new();
    /// <summary>一致しなかった行に「近い候補」を付けるか。</summary>
    public bool FindCandidates { get; set; } = true;
    public List<ColumnPair> Pairs { get; set; } = new();
}

public sealed class RowResult
{
    public Verdict Verdict { get; init; }
    public string Key { get; init; } = "";
    public int? RowA { get; init; }
    public int? RowB { get; init; }
    /// <summary>相違のあった比較列（Pairsのインデックス）。</summary>
    public List<int> DiffPairs { get; init; } = new();
    /// <summary>要確認の理由。</summary>
    public string Reason { get; init; } = "";
    /// <summary>一致しなかった行の「近い候補」（最大3件、近い順）。AのみにはBの行、BのみにはAの行を示す。</summary>
    public List<Candidate> Candidates { get; init; } = new();
}

public sealed class MatchResult
{
    public List<RowResult> Rows { get; } = new();
    public int Count(Verdict v) => Rows.Count(r => r.Verdict == v);
}
