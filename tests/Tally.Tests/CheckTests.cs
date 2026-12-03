using Tally.Core.Checking;
using Tally.Core.Models;
using Xunit;

namespace Tally.Tests;

public class CheckTests
{
    private static Table T(string[] h, params string[][] rows) => new("t", h, rows.ToList());

    [Fact]
    public void 重複を検出し空欄キーは重複にしない()
    {
        var t = T(new[] { "k" }, new[] { "A" }, new[] { "ａ" }, new[] { "B" }, new[] { "" }, new[] { "" });
        var issues = new DuplicateRule { Columns = { 0 } }.Check(t).ToList();
        Assert.Equal(new[] { 0, 1 }, issues.Select(i => i.Row).ToArray());
    }

    [Fact] public void 空欄() => Assert.Equal(new[] { 1 }, new RequiredRule { Columns = { 0 } }.Check(T(new[] { "a" }, new[] { "x" }, new[] { " " })).Select(i => i.Row).ToArray());
    [Fact] public void 桁数() => Assert.Equal(new[] { 1 }, new LengthRule { Column = 0, Length = 8 }.Check(T(new[] { "品番" }, new[] { "12345678" }, new[] { "1234567" }, new[] { "" })).Select(i => i.Row).ToArray());

    [Fact]
    public void 書式の揺れは少数派を指摘する()
    {
        var t = T(new[] { "日付" }, new[] { "2026/12/1" }, new[] { "2026/12/2" }, new[] { "2026-12-03" }, new[] { "2026/12/4" });
        var issues = new FormatMixRule { Column = 0 }.Check(t).ToList();
        Assert.Single(issues);
        Assert.Equal(2, issues[0].Row);
    }

    [Fact] public void 数値と文字列の混在() => Assert.Equal(new[] { 2 }, new FormatMixRule { Column = 0 }.Check(T(new[] { "数量" }, new[] { "1" }, new[] { "2" }, new[] { "abc" }, new[] { "4" })).Select(i => i.Row).ToArray());
    [Fact] public void 全角数字の混在() => Assert.Equal(new[] { 2 }, new FormatMixRule { Column = 0 }.Check(T(new[] { "数量" }, new[] { "1" }, new[] { "2" }, new[] { "３" }, new[] { "4" })).Select(i => i.Row).ToArray());

    [Fact]
    public void 値の範囲_数値と日付()
    {
        var nums = new RangeRule { Column = 0, Min = 0, Max = 100 }.Check(T(new[] { "n" }, new[] { "5" }, new[] { "101" }, new[] { "-1" }, new[] { "x" })).Select(i => i.Row).ToArray();
        Assert.Equal(new[] { 1, 2, 3 }, nums);
        var dates = new RangeRule { Column = 0, DateMin = new DateTime(2020, 1, 1), DateMax = new DateTime(2030, 12, 31) }
            .Check(T(new[] { "d" }, new[] { "2026/12/3" }, new[] { "2099/1/1" }, new[] { "1999-01-01" })).Select(i => i.Row).ToArray();
        Assert.Equal(new[] { 1, 2 }, dates);
    }

    [Fact] public void 許可リスト() => Assert.Equal(new[] { 2 }, new AllowedListRule { Column = 0, Allowed = { "A", "B", "C" } }.Check(T(new[] { "区分" }, new[] { "a" }, new[] { "B" }, new[] { "D" }, new[] { "" })).Select(i => i.Row).ToArray());

    [Fact]
    public void 外れ値()
    {
        var rows = Enumerable.Range(0, 20).Select(i => new[] { (100 + i % 3).ToString() }).Append(new[] { "100000" }).ToArray();
        Assert.Equal(new[] { 20 }, new OutlierRule { Column = 0 }.Check(T(new[] { "v" }, rows)).Select(i => i.Row).ToArray());
    }

    [Fact]
    public void まとめて実行しExcelに出力できる()
    {
        var t = T(new[] { "k", "区分" }, new[] { "A", "A" }, new[] { "A", "Z" }, new[] { "", "B" });
        var issues = TableChecker.Run(t, new CheckRule[] { new DuplicateRule { Columns = { 0 } }, new RequiredRule { Columns = { 0 } }, new AllowedListRule { Column = 1, Allowed = { "A", "B" } } });
        Assert.Equal(4, issues.Count);
        var f = Path.Combine(Path.GetTempPath(), $"chk{Guid.NewGuid():N}.xlsx");
        try { TableChecker.Export(f, t, issues); using var wb = new ClosedXML.Excel.XLWorkbook(f); Assert.Equal("重複", wb.Worksheet(1).Cell(2, 3).GetString()); }
        finally { File.Delete(f); }
    }

    [Fact]
    public void ルールはJSONで保存して復元できる()
    {
        var rules = new List<CheckRule> { new LengthRule { Column = 1, Length = 8 }, new AllowedListRule { Column = 2, Allowed = { "A" } } };
        var json = System.Text.Json.JsonSerializer.Serialize(rules);
        var back = System.Text.Json.JsonSerializer.Deserialize<List<CheckRule>>(json)!;
        Assert.IsType<LengthRule>(back[0]);
        Assert.Equal(8, ((LengthRule)back[0]).Length);
    }
}
