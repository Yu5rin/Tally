using Tally.Core.Folders;
using Tally.Core.Matching;
using Tally.Core.Models;
using Xunit;

namespace Tally.Tests;

public sealed class Phase6Tests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallyp6").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private string P(string n) => Path.Combine(_dir, n);
    private void W(string rel, string text) { var f = P(rel); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, text); }

    [Fact]
    public void フォルダ比較は同一_内容違い_片側のみを判定する()
    {
        W("a/same.txt", "x"); W("b/same.txt", "x");
        W("a/sub/chg.txt", "1"); W("b/sub/chg.txt", "2");
        W("a/onlya.txt", "a"); W("b/onlyb.txt", "b");
        var r = FolderComparer.Compare(P("a"), P("b")).ToDictionary(e => e.RelativePath, e => e.Verdict);
        Assert.Equal(FolderVerdict.Same, r["same.txt"]);
        Assert.Equal(FolderVerdict.Changed, r["sub/chg.txt"]);
        Assert.Equal(FolderVerdict.AOnly, r["onlya.txt"]);
        Assert.Equal(FolderVerdict.BOnly, r["onlyb.txt"]);
        FolderComparer.Export(P("r.xlsx"), P("a"), P("b"), FolderComparer.Compare(P("a"), P("b")));
        Assert.True(File.Exists(P("r.xlsx")));
    }

    [Fact]
    public void フォルダ比較_存在しないフォルダは例外()
    {
        Directory.CreateDirectory(P("a"));
        Assert.Throws<DirectoryNotFoundException>(() => FolderComparer.Compare(P("a"), P("none")));
    }

    private static Table T(params string[][] rows) => new("t", new List<string> { "ID", "値" }, rows.ToList());

    [Fact]
    public void 三表照合は全表にあるか_値が同じかを返す()
    {
        var a = T(new[] { "K1", "10" }, new[] { "K2", "20" }, new[] { "K3", "30" });
        var b = T(new[] { "k1", "10" }, new[] { "K2", "21" });
        var c = T(new[] { "K1", "10" }, new[] { "K2", "20" }, new[] { "K4", "40" });
        var (rows, dups) = MultiMatcher.Match(new[] { new MultiSource(a, 0, 1), new MultiSource(b, 0, 1), new MultiSource(c, 0, 1) });
        Assert.Empty(dups);
        var d = rows.ToDictionary(r => r.Key);
        Assert.True(d["K1"].AllEqual);                       // 大文字小文字は正規化で同じキー
        Assert.True(d["K2"].AllPresent && !d["K2"].AllEqual);
        Assert.Equal(new string?[] { "30", null, null }, d["K3"].Values);
        Assert.False(d["K4"].AllPresent);
    }

    [Fact]
    public void 三表照合_キー重複は記録し_表が1つなら例外()
    {
        var a = T(new[] { "K1", "1" }, new[] { "K1", "2" });
        var (rows, dups) = MultiMatcher.Match(new[] { new MultiSource(a, 0, 1), new MultiSource(a, 0, 1) });
        Assert.Contains("K1", dups); Assert.Equal("1", rows[0].Values[0]);
        Assert.Throws<ArgumentException>(() => MultiMatcher.Match(new[] { new MultiSource(a, 0, 1) }));
    }
}
