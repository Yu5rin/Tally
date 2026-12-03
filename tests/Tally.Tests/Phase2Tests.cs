using Tally.Core.KeyProcessing;
using Tally.Core.Matching;
using Tally.Core.Models;
using Tally.Core.Presets;
using Xunit;

namespace Tally.Tests;

public class KeyStepTests
{
    private static string Run(string value, string steps, params string[] headers)
    {
        var t = new Table("t", headers.Length > 0 ? headers : new[] { "x" }, new List<string[]> { new[] { value, "001" } });
        return KeyProcessor.Apply(t, 0, 0, KeyStepParser.Parse(steps, t.Headers));
    }

    [Fact] public void LEFT_RIGHT_MID() { Assert.Equal("K2026", Run("K2026-00123", "LEFT(5)")); Assert.Equal("00123", Run("K2026-00123", "RIGHT(5)")); Assert.Equal("2026", Run("K2026-00123", "MID(2,4)")); }
    [Fact] public void 範囲外は安全() { Assert.Equal("ab", Run("ab", "LEFT(5)")); Assert.Equal("ab", Run("ab", "RIGHT(9)")); Assert.Equal("", Run("ab", "MID(9,2)")); }
    [Fact] public void 区切りで分割と前後() { Assert.Equal("00123", Run("K2026-00123", "SPLIT(-,2)")); Assert.Equal("00123", Run("00123/A", "BEFORE(/)")); Assert.Equal("A", Run("00123/A", "AFTER(/)")); }
    [Fact] public void 正規表現で抽出() => Assert.Equal("123", Run("工番:K-123号", @"REGEX(\d+)"));
    [Fact] public void 固定文字の付加() { Assert.Equal("K2026-00123", Run("00123", "PREPEND(K2026-)")); Assert.Equal("a_x", Run("a", "APPEND(_x)")); }
    [Fact] public void 置換を複数ルールで() => Assert.Equal("No1", Run("工事№1", "REPLACE(工事=>,№=>No)"));
    [Fact] public void ゼロ埋めとゼロ除去() { Assert.Equal("00123", Run("123", "PAD(5)")); Assert.Equal("123", Run("00123", "STRIP0")); Assert.Equal("0", Run("000", "STRIP0")); }
    [Fact] public void 数値化と日付化() { Assert.Equal("1000", Run("1,000", "NUM")); Assert.Equal("2026-12-03", Run("2026年12月3日", "DATE")); }
    [Fact] public void 列結合とステップの積み重ね() => Assert.Equal("K-001", Run("K", "CONCAT(b,-)", "a", "b"));
    [Fact] public void ゼロ埋め後に結合して末尾を抽出() => Assert.Equal("23-001", Run("123", "PAD(5);CONCAT(b,-);RIGHT(6)", "a", "b"));
    [Fact] public void 不正な記法は例外() { Assert.Throws<FormatException>(() => KeyStepParser.Parse("LEFT(x)", new[] { "a" })); Assert.Throws<FormatException>(() => KeyStepParser.Parse("FOO(1)", new[] { "a" })); Assert.Throws<FormatException>(() => KeyStepParser.Parse("CONCAT(無,-)", new[] { "a" })); }

    [Fact]
    public void 対応表で読み替える()
    {
        var f = Path.Combine(Path.GetTempPath(), $"map{Guid.NewGuid():N}.csv");
        File.WriteAllText(f, "旧,新\nOLD1,NEW1\n");
        try { Assert.Equal("NEW1", Run("OLD1", $"MAP({f})")); Assert.Equal("X", Run("X", $"MAP({f})")); }
        finally { File.Delete(f); }
    }

    [Fact]
    public void プレビューは先頭20行まで()
    {
        var rows = Enumerable.Range(0, 30).Select(i => new[] { $"K2026-{i:00000}" }).ToList();
        var t = new Table("t", new[] { "k" }, rows);
        var pv = KeyProcessor.Preview(t, 0, KeyStepParser.Parse("RIGHT(5)", t.Headers));
        Assert.Equal(20, pv.Count);
        Assert.Equal(("K2026-00003", "00003"), pv[3]);
    }
}

public class PartialMatchTests
{
    private static Table T(params string[] keys) => new("t", new[] { "k", "v" }, keys.Select(k => new[] { k, "1" }).ToList());
    private static MatchResult Run(Table a, Table b, KeyMatchMode mode) =>
        TableMatcher.Match(a, b, new MatchConfig { KeyColsA = { 0 }, KeyColsB = { 0 }, KeyMode = mode, Pairs = { new ColumnPair { ColA = 1, ColB = 1, Name = "v" } } });

    [Fact] public void 前方一致で枝番の有無を吸収() { var r = Run(T("12345"), T("12345-01"), KeyMatchMode.Prefix); Assert.Equal(1, r.Count(Verdict.Match)); Assert.Equal(1, r.Rows.Count); }
    [Fact] public void 後方一致で頭の省略を吸収() { var r = Run(T("K2026-00123"), T("00123"), KeyMatchMode.Suffix); Assert.Equal(1, r.Count(Verdict.Match)); }
    [Fact] public void 部分一致() { var r = Run(T("ネジ"), T("六角ネジM4"), KeyMatchMode.Contains); Assert.Equal(1, r.Count(Verdict.Match)); }
    [Fact] public void 完全一致モードでは確定しない() { var r = Run(T("12345"), T("12345-01"), KeyMatchMode.Exact); Assert.Equal(1, r.Count(Verdict.AOnly)); Assert.Equal(1, r.Count(Verdict.BOnly)); }
    [Fact] public void 候補が複数なら保留して要確認() { var r = Run(T("123"), T("123-01", "123-02"), KeyMatchMode.Prefix); Assert.Equal(3, r.Count(Verdict.NeedsReview)); Assert.Equal(0, r.Count(Verdict.Match)); }
    [Fact] public void 複数のAが同じBを競合したら要確認() { var r = Run(T("12", "123"), T("123-01"), KeyMatchMode.Prefix); Assert.Equal(0, r.Count(Verdict.Match)); Assert.Equal(3, r.Count(Verdict.NeedsReview)); }
    [Fact] public void 一致しないものはAのみ_Bのみ() { var r = Run(T("AAA"), T("BBB"), KeyMatchMode.Prefix); Assert.Equal(1, r.Count(Verdict.AOnly)); Assert.Equal(1, r.Count(Verdict.BOnly)); }
    [Fact] public void 完全一致が優先され部分一致に取られない() { var r = Run(T("123", "123-01"), T("123", "123-01"), KeyMatchMode.Prefix); Assert.Equal(2, r.Count(Verdict.Match)); }

    [Fact]
    public void キー加工と組み合わせて照合する()
    {
        var a = T("K2026-00123"); var b = T("00123");
        var cfg = new MatchConfig { KeyColsA = { 0 }, KeyColsB = { 0 }, Pairs = { new ColumnPair { ColA = 1, ColB = 1, Name = "v" } } };
        cfg.KeyStepsA[0] = KeyStepParser.Parse("RIGHT(5)", a.Headers);
        Assert.Equal(1, TableMatcher.Match(a, b, cfg).Count(Verdict.Match));
    }
}

public sealed class PresetTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallypreset").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static (Table, Table, MatchConfig) Sample()
    {
        var a = new Table("計画.xlsx", new[] { "工番", "数量" }, new List<string[]> { new[] { "K2026-00123", "10" } });
        var b = new Table("実績.xlsx", new[] { "工番", "数量" }, new List<string[]> { new[] { "00123", "10" } });
        var cfg = new MatchConfig
        {
            KeyColsA = { 0 }, KeyColsB = { 0 }, KeyMode = KeyMatchMode.Exact,
            Pairs = { new ColumnPair { ColA = 1, ColB = 1, Name = "数量", Method = CompareMethod.Number, AbsTolerance = 0.5m } },
        };
        cfg.KeyStepsA[0] = KeyStepParser.Parse("RIGHT(5);REPLACE(0=>0)", a.Headers);
        return (a, b, cfg);
    }

    [Fact]
    public void 保存して読み込むと同じ照合結果になる()
    {
        var (a, b, cfg) = Sample();
        var store = new PresetStore(_dir);
        store.Save(Preset.FromConfig("実績照合", a, b, cfg, new LoadOptions { HeaderRow = 1 }, new LoadOptions { HeaderRow = 1 }));
        var loaded = store.Load("実績照合");
        var cfg2 = loaded.ToConfig(a, b);
        Assert.Equal(TableMatcher.Match(a, b, cfg).Count(Verdict.Match), TableMatcher.Match(a, b, cfg2).Count(Verdict.Match));
        Assert.Equal(1, TableMatcher.Match(a, b, cfg2).Count(Verdict.Match));
        Assert.Equal(0.5m, cfg2.Pairs[0].AbsTolerance);
        Assert.Equal("RIGHT(5);REPLACE(0=>0)", KeyStepParser.Format(cfg2.KeyStepsA[0]));
    }

    [Fact]
    public void 列の並びが変わっても見出し名で解決できる()
    {
        var (a, b, cfg) = Sample();
        var p = Preset.FromConfig("p", a, b, cfg, new LoadOptions(), new LoadOptions());
        var b2 = new Table("実績2", new[] { "数量", "工番" }, new List<string[]> { new[] { "10", "00123" } });
        var cfg2 = p.ToConfig(a, b2);
        Assert.Equal(1, cfg2.KeyColsB[0]);
        Assert.Equal(1, TableMatcher.Match(a, b2, cfg2).Count(Verdict.Match));
    }

    [Fact]
    public void 列が無ければ分かるエラー()
    {
        var (a, b, cfg) = Sample();
        var p = Preset.FromConfig("p", a, b, cfg, new LoadOptions(), new LoadOptions());
        var lacking = new Table("x", new[] { "別" }, new List<string[]>());
        Assert.Contains("工番", Assert.Throws<InvalidOperationException>(() => p.ToConfig(a, lacking)).Message);
    }

    [Fact]
    public void 列構成が一致するプリセットを提案し_書き出しと取り込みができる()
    {
        var (a, b, cfg) = Sample();
        var store = new PresetStore(_dir);
        store.Save(Preset.FromConfig("定例", a, b, cfg, new LoadOptions(), new LoadOptions()));
        Assert.Equal("定例", store.Suggest(a, b)?.Name);
        Assert.Null(store.Suggest(a, new Table("z", new[] { "別" }, new List<string[]>())));

        var shared = Path.Combine(_dir, "shared.json");
        store.Export("定例", shared);
        var other = new PresetStore(Path.Combine(_dir, "other"));
        Assert.Equal("定例", other.Import(shared).Name);
        Assert.Single(other.LoadAll());
    }
}
