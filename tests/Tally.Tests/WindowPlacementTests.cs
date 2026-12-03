using System.Drawing;
using Tally.Core.Update;
using Xunit;

namespace Tally.Tests;

public sealed class WindowPlacementTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallyw").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }
    private string F => Path.Combine(_dir, "window-state.json");

    private static readonly Rectangle Main = new(0, 0, 1920, 1040);
    private static readonly Rectangle Second = new(1920, 0, 1920, 1040);
    private static readonly Size Min = new(400, 300);

    [Fact]
    public void 画面内の位置は_そのまま使う()
    {
        Assert.Equal(new Rectangle(100, 80, 1000, 700), WindowPlacements.Fit(new(100, 80, 1000, 700, false), new[] { Main }, Min));
    }

    [Fact]
    public void 外したモニターにあった位置は_使わない()
    {
        // 2枚目のモニターに出ていた画面を、1枚だけの構成で開くと、画面外に隠れる
        Assert.Null(WindowPlacements.Fit(new(2100, 100, 1000, 700, false), new[] { Main }, Min));
        Assert.Equal(new Rectangle(2100, 100, 1000, 700), WindowPlacements.Fit(new(2100, 100, 1000, 700, false), new[] { Main, Second }, Min));
    }

    [Fact]
    public void 画面より大きい枠は_作業領域に収める()
    {
        var r = WindowPlacements.Fit(new(-50, 0, 3000, 2000, false), new[] { Main }, Min)!.Value;
        Assert.Equal(new Rectangle(0, 0, 1920, 1040), r);
    }

    [Fact]
    public void 解像度が下がって右下にはみ出す枠は_引き戻す()
    {
        var small = new Rectangle(0, 0, 1280, 680);
        var r = WindowPlacements.Fit(new(900, 500, 1000, 700, false), new[] { small }, Min)!.Value;
        Assert.Equal(new Rectangle(280, 0, 1000, 680), r);
    }

    [Theory]
    [InlineData(0, 0, 50, 50)]      // 極端に小さい
    [InlineData(100, 100, 0, 700)]
    public void 極端に小さい枠は使わない(int x, int y, int w, int h) => Assert.Null(WindowPlacements.Fit(new(x, y, w, h, false), new[] { Main }, Min));

    [Fact]
    public void モニターが無いときは使わない() => Assert.Null(WindowPlacements.Fit(new(0, 0, 800, 600, false), Array.Empty<Rectangle>(), Min));

    [Fact]
    public void 覚えた画面ごとに保存され_ほかの画面の分を消さない()
    {
        WindowPlacements.Remember(F, "履歴", new(10, 20, 800, 600, false));
        WindowPlacements.Remember(F, "メイン", new(30, 40, 1100, 760, true));
        WindowPlacements.Remember(F, "履歴", new(11, 21, 810, 610, false));   // 上書き
        var all = WindowPlacements.Load(F).Items;
        Assert.Equal(new WindowPlacement(11, 21, 810, 610, false), all["履歴"]);
        Assert.Equal(new WindowPlacement(30, 40, 1100, 760, true), all["メイン"]);
        Assert.False(File.Exists(F + ".tmp"));
    }

    [Fact]
    public void 壊れたファイルは_何も覚えていないものとして扱う()
    {
        File.WriteAllText(F, "{ これはJSONではない");
        Assert.Empty(WindowPlacements.Load(F).Items);
        WindowPlacements.Remember(F, "履歴", new(1, 2, 800, 600, false));   // 壊れていても、書き直せる
        Assert.Single(WindowPlacements.Load(F).Items);
        Assert.Empty(WindowPlacements.Load(Path.Combine(_dir, "none.json")).Items);
    }
}
