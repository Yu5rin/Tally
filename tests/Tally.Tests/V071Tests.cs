using Tally.Core.Checking;
using Tally.Core.Matching;
using Tally.Core.Models;
using Tally.Core.Output;
using Tally.Core.Reading;
using Xunit;

namespace Tally.Tests;

public sealed class V071Tests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tally071").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }
    private string P(string n) => Path.GetFullPath(Path.Combine(_dir, n));

    private static int[] Cols(string spec, params string[] headers) => ((DuplicateRule)CheckRuleBuilder.Build(new CheckRuleSpec("duplicate", spec, ""), headers)).Columns.ToArray();

    [Fact]
    public void 見出しに読点を含む列も_複数列の指定に混ぜて指定できる()
    {
        var h = new[] { "品番", "数量、個", "単価,円", "備考" };
        Assert.Equal(new[] { 1 }, Cols("数量、個", h));                       // 1列だけ（従来どおり）
        Assert.Equal(new[] { 0, 1 }, Cols("品番、数量、個", h));               // 品番 + 「数量、個」
        Assert.Equal(new[] { 1, 2, 3 }, Cols("数量、個、単価,円、備考", h));
        Assert.Equal(new[] { 0, 3 }, Cols("品番、備考", h));                   // 普通の見出しは、これまでどおり
        Assert.Equal(new[] { 0, 3 }, Cols(" 品番 , 備考 ", h));               // 空白は無視
    }

    [Fact]
    public void 別の見出しの前半に一致しても_途中で切らない()
    {
        // 「数量」と「数量、個」の両方がある。「数量、個」は最長の見出しとして1列に取る
        var h = new[] { "数量", "数量、個", "品番" };
        Assert.Equal(new[] { 1, 2 }, Cols("数量、個、品番", h));
        Assert.Equal(new[] { 0, 2 }, Cols("数量、品番", h));
        Assert.Equal(new[] { 1 }, Cols("数量、個", h));
    }

    [Fact]
    public void 無い列は_これまでどおり列名つきで断る()
    {
        var ex = Assert.Throws<FormatException>(() => Cols("品番、存在しない", "品番", "備考"));
        Assert.Contains("存在しない", ex.Message);
        Assert.Throws<FormatException>(() => Cols("", "品番"));
    }

    [Fact]
    public void 更新日時と大きさが同じでも_中身が変われば変更とみなす()
    {
        File.WriteAllText(P("a.xlsx"), "AAAA");
        var stamp = FileStamp.Of(P("a.xlsx"));
        var hash = FileStamp.ContentHash(P("a.xlsx"));
        Assert.NotNull(hash);
        Assert.Null(FileStamp.StaleReason(P("a.xlsx"), stamp, hash));
        // 同じ大きさで中身を替え、更新日時を元に戻す（日時を保つコピーや同期ツールの動き）
        var t = File.GetLastWriteTimeUtc(P("a.xlsx"));
        File.WriteAllText(P("a.xlsx"), "BBBB"); File.SetLastWriteTimeUtc(P("a.xlsx"), t);
        Assert.Equal(stamp, FileStamp.Of(P("a.xlsx")));   // 日時と大きさだけでは見分けられない
        Assert.Null(FileStamp.StaleReason(P("a.xlsx"), stamp));   // 従来の呼び方では、通ってしまう
        Assert.NotNull(FileStamp.StaleReason(P("a.xlsx"), stamp, hash));   // 中身の比較で止まる
        Assert.Null(FileStamp.ContentHash(P("無い.xlsx")));
    }

    private static (Table A, Table B, MatchConfig Cfg) Tables(int n)
    {
        var rowsA = Enumerable.Range(0, n).Select(i => new[] { "K" + i, "1" }).ToList();
        var rowsB = Enumerable.Range(0, n).Select(i => new[] { "K" + i, "2" }).ToList();
        var a = new Table("a", new[] { "k", "v" }, rowsA); var b = new Table("b", new[] { "k", "v" }, rowsB);
        var cfg = new MatchConfig(); cfg.KeyColsA.Add(0); cfg.KeyColsB.Add(0);
        cfg.Pairs.Add(new ColumnPair { ColA = 1, ColB = 1, Name = "v" });
        return (a, b, cfg);
    }

    private sealed class Collect : IProgress<int> { public readonly List<int> Values = new(); public void Report(int v) => Values.Add(v); }

    [Fact]
    public void 照合の進み具合は_増えていき_最後に100を知らせる()
    {
        var (a, b, cfg) = Tables(1000);
        var p = new Collect();
        var res = TableMatcher.Match(a, b, cfg, default, p);
        Assert.Equal(1000, res.Rows.Count);
        Assert.Equal(100, p.Values[^1]);
        Assert.True(p.Values.Count >= 50);                                   // 1000 行なら、10 行ごとなど細かく知らせる
        Assert.Equal(p.Values.OrderBy(x => x).ToList(), p.Values);          // 戻らない
        Assert.All(p.Values.SkipLast(1), v => Assert.InRange(v, 0, 90));
    }

    [Fact]
    public void 進み具合を渡さなくても_照合できる()
    {
        var (a, b, cfg) = Tables(5);
        Assert.Equal(5, TableMatcher.Match(a, b, cfg).Rows.Count);
    }

    [Fact]
    public void キャンセルすると_照合は途中で止まる()
    {
        var (a, b, cfg) = Tables(2000);
        using var cts = new CancellationTokenSource();
        var p = new CancelAt(cts, 20);
        Assert.ThrowsAny<OperationCanceledException>(() => TableMatcher.Match(a, b, cfg, cts.Token, p));
        Assert.True(p.Count < 100);   // 最後（100）まで進んでいない
    }

    private sealed class CancelAt : IProgress<int>
    {
        private readonly CancellationTokenSource _cts; private readonly int _at;
        public int Count;
        public CancelAt(CancellationTokenSource cts, int at) { _cts = cts; _at = at; }
        public void Report(int v) { Count++; if (Count == _at) _cts.Cancel(); }
    }
}

public sealed class V071RuleTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tally071r").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }
    private string P(string n) => Path.Combine(_dir, n);

    private static int[] Cols(string spec, params string[] headers) => ((DuplicateRule)CheckRuleBuilder.Build(new CheckRuleSpec("duplicate", spec, ""), headers)).Columns.ToArray();

    [Fact]
    public void 最長一致で行き止まったら_戻って別の分け方を試す()
    {
        // 「A、B」を先に取ると「C」が残って分けられない。「A」と「B、C」なら分けられる
        var h = new[] { "A", "A、B", "B、C" };
        Assert.Equal(new[] { 0, 2 }, Cols("A、B、C", h));
        Assert.Equal(new[] { 1 }, Cols("A、B", h));
        Assert.Equal(new[] { 0, 2 }, Cols("A、B、C", h));
    }

    [Fact]
    public void 保存すると別の列に読み取られる指定は_保存を断る()
    {
        var h = new[] { "数量", "数量、個", "個" };
        var rules = new List<CheckRule> { new DuplicateRule { Columns = new List<int> { 0, 2 } } };   // 数量 + 個。「数量、個」と書くと、1列（数量、個）に読まれてしまう
        var ex = Assert.Throws<FormatException>(() => CheckRuleBuilder.Save(P("r.json"), rules, h));
        Assert.Contains("別の列", ex.Message);
        Assert.False(File.Exists(P("r.json")));
    }

    [Fact]
    public void 紛らわしくない指定は_保存して読み込むと同じ列に戻る()
    {
        var h = new[] { "品番", "数量、個", "備考" };
        var rules = new List<CheckRule> { new DuplicateRule { Columns = new List<int> { 0, 1 } }, new RequiredRule { Columns = new List<int> { 1 } } };
        CheckRuleBuilder.Save(P("r.json"), rules, h);
        var back = CheckRuleBuilder.Load(P("r.json"), h);
        Assert.Equal(new[] { 0, 1 }, ((DuplicateRule)back.Rules[0]).Columns.ToArray());
        Assert.Equal(new[] { 1 }, ((RequiredRule)back.Rules[1]).Columns.ToArray());
    }
}
