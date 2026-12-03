using Tally.Core.Reading;
using Xunit;

namespace Tally.Tests;

public sealed class SheetChoiceTests
{
    private static readonly string[] Names = { "計画", "実績", "別" };

    [Fact]
    public void 希望のシートがあればそれを選ぶ()
    {
        Assert.Equal(("実績", null), SheetChoice.Pick(Names, "実績", "計画"));
    }

    [Fact]
    public void 希望が無いときは_直前のシートを保ち_無ければ先頭()
    {
        Assert.Equal(("別", null), SheetChoice.Pick(Names, null, "別"));
        Assert.Equal(("計画", null), SheetChoice.Pick(Names, null, "消えた"));
        Assert.Equal(("計画", null), SheetChoice.Pick(Names, "", null));
    }

    [Fact]
    public void 希望のシートが無いときは_知らせるために_Missingに入れる()
    {
        Assert.Equal(("別", "存在しない"), SheetChoice.Pick(Names, "存在しない", "別"));
        Assert.Equal(("計画", "存在しない"), SheetChoice.Pick(Names, "存在しない", null));
    }

    [Fact]
    public void シートの無い形式は_選ばない()
    {
        Assert.Equal((null, null), SheetChoice.Pick(Array.Empty<string>(), "計画", "計画"));
        var csv = Path.Combine(Directory.CreateTempSubdirectory("tallys").FullName, "a.csv");
        File.WriteAllText(csv, "a,b\n1,2\n");
        Assert.Empty(SheetChoice.NamesOf(csv));
    }

    [Fact]
    public void プリセットには_先頭以外を選んだときだけシート名を保存する()
    {
        Assert.Null(SheetChoice.ForPreset(Names, "計画"));    // 先頭＝いつも先頭（シート名が毎月変わるジョブでも失敗しない）
        Assert.Equal("実績", SheetChoice.ForPreset(Names, "実績"));
        Assert.Null(SheetChoice.ForPreset(Names, null));
        Assert.Null(SheetChoice.ForPreset(Array.Empty<string>(), "計画"));
    }
}
