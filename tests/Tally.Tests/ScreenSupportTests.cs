using Tally.Core.Checking;
using Tally.Core.Matching;
using Tally.Core.Models;
using Xunit;

namespace Tally.Tests;

public sealed class ScreenSupportTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallyss").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private string P(string n) => Path.Combine(_dir, n);
    private static readonly string[] H = { "品番", "区分", "数量", "日付" };

    [Fact]
    public void ルール指定から各ルールを作れる()
    {
        var rs = new[]
        {
            new CheckRuleSpec("duplicate", "品番、区分", ""), new CheckRuleSpec("required", "品番", ""), new CheckRuleSpec("length", "品番", "8"),
            new CheckRuleSpec("formatMix", "数量", ""), new CheckRuleSpec("range", "数量", "0~100"), new CheckRuleSpec("range", "日付", "2020/1/1~2030/12/31"),
            new CheckRuleSpec("allowed", "区分", "A、B,C"), new CheckRuleSpec("outlier", "数量", ""),
        };
        var rules = rs.Select(s => CheckRuleBuilder.Build(s, H)).ToList();
        Assert.IsType<DuplicateRule>(rules[0]); Assert.Equal(new[] { 0, 1 }, ((DuplicateRule)rules[0]).Columns);
        Assert.Equal(8, ((LengthRule)rules[2]).Length);
        Assert.Equal(100m, ((RangeRule)rules[4]).Max); Assert.Equal(new DateTime(2020, 1, 1), ((RangeRule)rules[5]).DateMin);
        Assert.Equal(new[] { "A", "B", "C" }, ((AllowedListRule)rules[6]).Allowed);
        Assert.Equal(3, ((OutlierRule)rules[7]).Sigma);
    }

    [Fact]
    public void 不正な指定は分かるメッセージで拒否する()
    {
        FormatException E(CheckRuleSpec s) => Assert.Throws<FormatException>(() => CheckRuleBuilder.Build(s, H));
        Assert.Contains("見つかりません", E(new("length", "無い列", "8")).Message);
        Assert.Contains("1つだけ", E(new("length", "品番、区分", "8")).Message);
        Assert.Contains("1以上", E(new("length", "品番", "0")).Message);
        Assert.Contains("最小が最大", E(new("range", "数量", "10~1")).Message);
        Assert.Contains("数値でも日付でも", E(new("range", "数量", "あ~い")).Message);
        Assert.Contains("許可する値", E(new("allowed", "区分", "")).Message);
        E(new("range", "数量", "5"));
        E(new("duplicate", "", ""));
        E(new("unknown", "品番", ""));
    }

    [Fact]
    public void ルールは保存して復元でき_画面の行にも戻せる()
    {
        var specs = new[] { new CheckRuleSpec("duplicate", "品番", ""), new CheckRuleSpec("length", "品番", "8"), new CheckRuleSpec("range", "数量", "0~100"),
            new CheckRuleSpec("range", "日付", "2020/1/1~2030/12/31"), new CheckRuleSpec("allowed", "区分", "A、B") };
        CheckRuleBuilder.Save(P("rules.json"), specs.Select(s => CheckRuleBuilder.Build(s, H)).ToList(), H);
        var back = CheckRuleBuilder.Load(P("rules.json"), H).Rules;
        Assert.Equal(5, back.Count);
        var again = back.Select(r => CheckRuleBuilder.Describe(r, H)).ToList();
        Assert.Equal(specs.Select(s => (s.Type, s.Columns)), again.Select(s => (s.Type, s.Columns)));
        Assert.Equal("0~100", again[2].Param); Assert.Equal("2020/1/1~2030/12/31", again[3].Param);
        Assert.Contains("品番", File.ReadAllText(P("rules.json")));   // 列は見出し名で保存される
        Assert.DoesNotContain("\"Column\"", File.ReadAllText(P("rules.json")));
    }

    [Fact]
    public void 見出しにカンマを含む列も_保存と読込の往復で変わらない()
    {
        var H = new[] { "品番", "金額,円" };
        var rule = CheckRuleBuilder.Build(new CheckRuleSpec("length", "金額,円", "3"), H);
        Assert.Equal(1, ((LengthRule)rule).Column);
        Assert.Equal("金額,円", CheckRuleBuilder.Describe(rule, H).Columns);
    }

    [Fact]
    public void 範囲は桁区切りと全角数字を受け付ける()
    {
        var H = new[] { "数量" };
        var r = (RangeRule)CheckRuleBuilder.Build(new CheckRuleSpec("range", "数量", "1,000~５,０００"), H);
        Assert.Equal(1000m, r.Min); Assert.Equal(5000m, r.Max);
    }

    [Fact]
    public void typeが先頭にないルールJSONは_日本語の案内で拒否する()
    {
        File.WriteAllText(P("bad.json"), "[{\"Column\":0,\"type\":\"length\",\"Length\":3}]");
        var ex = Assert.Throws<FormatException>(() => CheckRuleBuilder.Load(P("bad.json"), new[] { "a" }));
        Assert.Contains("type", ex.Message);
    }

    [Fact]
    public void 三表照合をExcelに出力できる_数式に見える値も文字列で書く()
    {
        Table T(params string[][] rows) => new("t", new[] { "k", "v" }, rows);
        var (rows, dups) = MultiMatcher.Match(new[] { new MultiSource(T(new[] { "K1", "=1+1" }, new[] { "K2", "20" }), 0, 1), new MultiSource(T(new[] { "K1", "=1+1" }, new[] { "K2", "21" }), 0, 1), new MultiSource(T(new[] { "K1", "=1+1" }, new[] { "K2", "20" }, new[] { "K3", "3" }), 0, 1) });
        MultiExporter.Export(P("m.xlsx"), new[] { "A", "B", "C" }, rows, dups);
        using var wb = new ClosedXML.Excel.XLWorkbook(P("m.xlsx"));
        var ws = wb.Worksheet(1);
        Assert.Equal("K1", ws.Cell(2, 1).GetString()); Assert.Equal("一致", ws.Cell(2, 2).GetString());
        Assert.Equal("=1+1", ws.Cell(2, 3).GetString());
        Assert.Equal("相違", ws.Cell(3, 2).GetString()); Assert.Equal("欠け", ws.Cell(4, 2).GetString());
        Assert.Equal("（なし）", ws.Cell(4, 4).GetString());
    }
}
