using System.Drawing;
using System.Text;
using System.Text.Json;

namespace Tally.Core.Update;

/// <summary>画面を閉じたときの位置と大きさ。</summary>
public sealed record WindowPlacement(int X, int Y, int Width, int Height, bool Maximized);

/// <summary>画面ごとの位置と大きさの記憶（実行ファイルの隣の window-state.json）。設定（settings.json）とは別のファイルにして、互いに書き換えない。
/// 読めない・壊れているときは何も覚えていないものとして扱い、書けない場所では保存しない。</summary>
public sealed class WindowPlacements
{
    public Dictionary<string, WindowPlacement> Items { get; set; } = new();

    public static WindowPlacements Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<WindowPlacements>(File.ReadAllText(path, Encoding.UTF8)) ?? new() : new(); }
        catch { return new(); }
    }

    /// <summary>1つの画面の分だけ入れ替えて保存する（ほかの画面の分は、保存の直前に読み直して残す）。</summary>
    public static void Remember(string path, string key, WindowPlacement p)
    {
        try
        {
            var all = Load(path); all.Items[key] = p;
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(tmp, path, true);
        }
        catch { /* 書き込めない場所（読み取り専用の配布先など）では保存しない */ }
    }

    /// <summary>覚えていた位置が、いまのモニター構成でも使えるかを確かめ、使える範囲に収めた枠を返す。使えなければ null（既定の位置に任せる）。
    /// 外したモニターに画面が隠れたり、極端に小さい・大きい枠で開いたりしないようにする。</summary>
    public static Rectangle? Fit(WindowPlacement p, IReadOnlyList<Rectangle> workAreas, Size minimum)
    {
        if (workAreas.Count == 0 || p.Width < 100 || p.Height < 100) return null;
        var r = new Rectangle(p.X, p.Y, Math.Max(p.Width, minimum.Width), Math.Max(p.Height, minimum.Height));
        // タイトルバーの左上あたりがどこかのモニターに十分入っていなければ、別の構成で保存された位置とみなして使わない
        var grab = new Rectangle(r.X, r.Y, Math.Min(r.Width, 160), 40);
        var area = workAreas.FirstOrDefault(a => Rectangle.Intersect(a, grab) is { Width: >= 80, Height: >= 20 });
        if (area.IsEmpty) return null;
        var w = Math.Min(r.Width, area.Width); var h = Math.Min(r.Height, area.Height);
        var x = Math.Min(Math.Max(r.X, area.Left), area.Right - w);
        var y = Math.Min(Math.Max(r.Y, area.Top), area.Bottom - h);
        return new Rectangle(x, y, w, h);
    }
}
