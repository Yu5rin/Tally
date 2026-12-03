using Tally.Core.Documents;
using Xunit;

namespace Tally.Tests;

public class DocDiffTests
{
    private static DocumentContent Doc(params string[] paras)
    {
        var d = new DocumentContent { Name = "x" };
        for (var i = 0; i < paras.Length; i++)
            d.Blocks.Add(new TextBlock { Index = i, Kind = BlockKind.Paragraph, Text = paras[i], Location = $"本文 {i + 1}段落目" });
        return d;
    }

    private static DocDiffResult Cmp(DocumentContent a, DocumentContent b, DocCompareOptions? o = null) => DocDiffer.Compare(a, b, o);

    [Fact]
    public void 同じ文書は差分なし() => Assert.Empty(Cmp(Doc("第1条 目的", "第2条 定義"), Doc("第1条 目的", "第2条 定義")).Items);

    [Fact]
    public void 追加と削除を検出する()
    {
        var r = Cmp(Doc("第1条 本契約の目的は次のとおりとする", "第2条 定義"), Doc("第1条 本契約の目的は次のとおりとする", "第2条 定義", "第3条 秘密保持について定める"));
        Assert.Equal(1, r.Count(DiffType.Added));
        Assert.Equal("第3条 秘密保持について定める", r.Items.Single().New!.Text);

        var r2 = Cmp(Doc("第1条 本契約の目的は次のとおりとする", "第2条 定義", "第3条 秘密保持について定める"), Doc("第1条 本契約の目的は次のとおりとする", "第2条 定義"));
        Assert.Equal(1, r2.Count(DiffType.Deleted));
    }

    [Fact]
    public void 変更した段落は文字単位の差分を持つ()
    {
        var r = Cmp(Doc("支払期日は納品後30日以内とする。"), Doc("支払期日は納品後45日以内とする。"));
        var item = r.Items.Single();
        Assert.Equal(DiffType.Changed, item.Type);
        Assert.Contains(item.Segments, s => s.Kind == SegmentKind.Delete && s.Text == "30");
        Assert.Contains(item.Segments, s => s.Kind == SegmentKind.Insert && s.Text == "45");
        // 新版の文字列は Equal + Insert で再現できる
        Assert.Equal("支払期日は納品後45日以内とする。", string.Concat(item.Segments.Where(s => s.Kind != SegmentKind.Delete).Select(s => s.Text)));
    }

    [Fact]
    public void 段落の移動を検出する()
    {
        var a = Doc("第1条 総則について、この規程の趣旨を定める。", "第2条 適用範囲は全従業員とする。", "第3条 改廃は取締役会の決議による。");
        var b = Doc("第2条 適用範囲は全従業員とする。", "第1条 総則について、この規程の趣旨を定める。", "第3条 改廃は取締役会の決議による。");
        var r = Cmp(a, b);
        Assert.Equal(1, r.Count(DiffType.Moved));
        Assert.Equal(0, r.Count(DiffType.Added) + r.Count(DiffType.Deleted));
        Assert.Contains("→", r.Items.Single(i => i.Type == DiffType.Moved).MoveNote);
    }

    [Fact]
    public void 短い段落は移動扱いにしない()
    {
        var r = Cmp(Doc("はい", "いいえ"), Doc("いいえ", "はい"));
        Assert.Equal(0, r.Count(DiffType.Moved));
    }

    [Fact]
    public void 空白改行の違いを無視する()
    {
        var o = new DocCompareOptions { IgnoreWhitespace = true };
        Assert.Empty(Cmp(Doc("Hello  world"), Doc("Hello world"), o).Items);
        Assert.Single(Cmp(Doc("Hello  world"), Doc("Hello world"), new DocCompareOptions { IgnoreWhitespace = false }).Items);
    }

    [Fact] public void 全角半角の違いを無視する() { Assert.Empty(Cmp(Doc("ＡＢＣ１２３"), Doc("ABC123")).Items); Assert.NotEmpty(Cmp(Doc("ＡＢＣ１２３"), Doc("ABC123"), new DocCompareOptions { IgnoreWidth = false }).Items); }
    [Fact] public void 句読点の違いを無視する() { Assert.Single(Cmp(Doc("本契約は、次のとおり。"), Doc("本契約は次のとおり")).Items); Assert.Empty(Cmp(Doc("本契約は、次のとおり。"), Doc("本契約は次のとおり"), new DocCompareOptions { IgnorePunctuation = true }).Items); }

    [Fact]
    public void ヘッダーフッターと表を除外できる()
    {
        DocumentContent With(string header, string cell)
        {
            var d = Doc("本文の段落です");
            d.Blocks.Add(new TextBlock { Index = 1, Kind = BlockKind.Header, Text = header, Location = "ヘッダー" });
            d.Blocks.Add(new TextBlock { Index = 2, Kind = BlockKind.TableCell, Text = cell, Location = "表1 行1 列1" });
            return d;
        }
        var a = With("社外秘 v1", "100"); var b = With("社外秘 v2", "200");
        Assert.Equal(2, Cmp(a, b).Items.Count);
        Assert.Single(Cmp(a, b, new DocCompareOptions { ExcludeHeaderFooter = true }).Items);
        Assert.Empty(Cmp(a, b, new DocCompareOptions { ExcludeHeaderFooter = true, IncludeTables = false }).Items);
    }

    [Fact]
    public void 変更の並びは文書順で_削除は直前の位置の後ろに置く()
    {
        var a = Doc("見出し1つ目の段落です", "削除される予定の段落がここにあります", "見出し3つ目の段落です");
        var b = Doc("見出し1つ目の段落です", "見出し3つ目の段落です", "追加された最後の段落が入ります");
        var r = Cmp(a, b);
        Assert.Equal(new[] { DiffType.Deleted, DiffType.Added }, r.Items.Select(i => i.Type).ToArray());
        Assert.Equal(new[] { 1, 2 }, r.Items.Select(i => i.No).ToArray());
    }

    [Fact]
    public void 一文字の一致は前後とまとめて表示する()
    {
        var segs = DocDiffer.CharDiff("ABCDE", "AXCYE", new DocCompareOptions());
        // C(1文字の一致)が変更に挟まれる場合は、削除＋追加にまとめられる
        Assert.DoesNotContain(segs, s => s.Kind == SegmentKind.Equal && s.Text == "C");
        Assert.Equal("AXCYE", string.Concat(segs.Where(s => s.Kind != SegmentKind.Delete).Select(s => s.Text)));
        Assert.Equal("ABCDE", string.Concat(segs.Where(s => s.Kind != SegmentKind.Insert).Select(s => s.Text)));
    }

    [Fact]
    public void 空白を無視しても新版の文字をそのまま表示する()
    {
        var segs = DocDiffer.CharDiff("Hello world foo", "Hello   brave world foo", new DocCompareOptions());
        Assert.Equal("Hello   brave world foo", string.Concat(segs.Where(s => s.Kind != SegmentKind.Delete).Select(s => s.Text)));
    }
}
