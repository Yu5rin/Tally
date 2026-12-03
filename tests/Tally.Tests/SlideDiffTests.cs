using Tally.Core.Documents;
using Xunit;

namespace Tally.Tests;

public class SlideDiffTests
{
    private static SlideInfo Slide(int n, string title, string body, string notes = "", params ShapeInfo[] extra)
    {
        var s = new SlideInfo { Number = n, Title = title, Body = body, Notes = notes };
        s.Shapes.Add(new ShapeInfo { Name = "タイトル", Text = title, IsTitle = true, Box = new Box(0, 0, 700, 80) });
        s.Shapes.Add(new ShapeInfo { Name = "本文", Text = body, Box = new Box(36, 100, 648, 300) });
        s.Shapes.AddRange(extra);
        return s;
    }

    private static DocumentContent Deck(params SlideInfo[] slides)
    {
        var d = new DocumentContent { Name = "deck" };
        d.Slides.AddRange(slides);
        return d;
    }

    [Fact]
    public void 順番が入れ替わっても内容で対応付けて並び替えとして検出する()
    {
        var a = Deck(Slide(1, "売上報告", "12月の売上は100万円でした"), Slide(2, "コスト", "原価率は60%です"), Slide(3, "次月計画", "1月は120万円を目標とします"));
        var b = Deck(Slide(1, "コスト", "原価率は60%です"), Slide(2, "売上報告", "12月の売上は100万円でした"), Slide(3, "次月計画", "1月は120万円を目標とします"));
        var r = SlideDiffer.Compare(a, b);
        Assert.Equal(1, r.Count(SlideChangeKind.Reordered));
        Assert.Equal(0, r.Count(SlideChangeKind.Added) + r.Count(SlideChangeKind.Deleted) + r.Count(SlideChangeKind.Changed));
    }

    [Fact]
    public void 追加と削除されたスライド()
    {
        var a = Deck(Slide(1, "表紙", "2026年12月"), Slide(2, "旧施策", "旧い施策の説明です"));
        var b = Deck(Slide(1, "表紙", "2026年12月"), Slide(2, "ロードマップ", "来期のスケジュールと体制について"));
        var r = SlideDiffer.Compare(a, b);
        Assert.Equal(1, r.Count(SlideChangeKind.Added));
        Assert.Equal(1, r.Count(SlideChangeKind.Deleted));
        Assert.Equal("旧施策", r.Items.Single(i => i.Kind == SlideChangeKind.Deleted).Title);
    }

    [Fact]
    public void 内容が変わったスライドは図形ごとの文字差分を持つ()
    {
        var a = Deck(Slide(1, "売上報告", "12月の売上は100万円でした"));
        var b = Deck(Slide(1, "売上報告", "12月の売上は120万円でした"));
        var item = SlideDiffer.Compare(a, b).Items.Single();
        Assert.Equal(SlideChangeKind.Changed, item.Kind);
        var ch = item.Shapes.Single();
        Assert.Equal(ShapeChangeKind.TextChanged, ch.Kind);
        Assert.Equal("本文", ch.Name);
        Assert.Contains(ch.Segments, s => s.Kind == SegmentKind.Insert && s.Text.Contains("2"));
    }

    [Fact]
    public void 図形の追加削除_位置_サイズの変更を検出する()
    {
        var a = Slide(1, "構成", "本文です", "", new ShapeInfo { Name = "図A", Text = "旧図", Box = new Box(10, 10, 50, 50) }, new ShapeInfo { Name = "図削除", Text = "消える図", Box = new Box(1, 1, 5, 5) });
        var b = Slide(1, "構成", "本文です", "", new ShapeInfo { Name = "図A", Text = "旧図", Box = new Box(60, 10, 80, 50) }, new ShapeInfo { Name = "図追加", Text = "新しい図", Box = new Box(1, 1, 5, 5) });
        var kinds = SlideDiffer.Compare(Deck(a), Deck(b)).Items.Single().Shapes.Select(s => s.Kind).ToList();
        Assert.Contains(ShapeChangeKind.Moved, kinds);
        Assert.Contains(ShapeChangeKind.Resized, kinds);
        Assert.Contains(ShapeChangeKind.Added, kinds);
        Assert.Contains(ShapeChangeKind.Deleted, kinds);
    }

    [Fact]
    public void 発表者ノートの変更も検出する()
    {
        var r = SlideDiffer.Compare(Deck(Slide(1, "表紙", "本文", "口頭で説明する")), Deck(Slide(1, "表紙", "本文", "資料を配布する")));
        Assert.Equal("発表者ノート", r.Items.Single().Shapes.Single().Name);
    }

    [Fact]
    public void 変更と並び替えが同時でも両方を示す()
    {
        var a = Deck(Slide(1, "売上報告", "12月の売上は100万円でした"), Slide(2, "コスト", "原価率は60%です"), Slide(3, "次月計画", "1月の目標です"));
        var b = Deck(Slide(1, "コスト", "原価率は65%です"), Slide(2, "売上報告", "12月の売上は100万円でした"), Slide(3, "次月計画", "1月の目標です"));
        var r = SlideDiffer.Compare(a, b);
        Assert.Equal(1, r.Count(SlideChangeKind.Changed));
        Assert.Equal(1, r.Items.Count(i => i.Reordered));   // どちらか1枚が移動したスライド
        Assert.Contains(r.Items, i => i.Location.Contains('→'));
    }

    [Fact]
    public void 同じデッキは差分なし()
    {
        var a = Deck(Slide(1, "表紙", "本文"), Slide(2, "次", "本文2"));
        Assert.Empty(SlideDiffer.Compare(a, Deck(Slide(1, "表紙", "本文"), Slide(2, "次", "本文2"))).Items);
    }

    [Fact]
    public void ファイルから読んだpptx同士を比較できる()
    {
        var dir = Directory.CreateTempSubdirectory("tallys").FullName;
        try
        {
            TestFiles.Pptx(Path.Combine(dir, "a.pptx"), ("売上報告", "12月の売上は100万円", "ノート"), ("次月計画", "1月は120万円", null));
            TestFiles.Pptx(Path.Combine(dir, "b.pptx"), ("次月計画", "1月は120万円", null), ("売上報告", "12月の売上は110万円", "ノート"));
            var r = SlideDiffer.Compare(DocumentReader.Read(Path.Combine(dir, "a.pptx")), DocumentReader.Read(Path.Combine(dir, "b.pptx")));
            Assert.Equal(SlideChangeKind.Changed, r.Items.Single(i => i.Title == "売上報告").Kind);
            Assert.True(r.Items.Single(i => i.Title == "売上報告").Reordered || r.Items.Any(i => i.Kind == SlideChangeKind.Reordered));
        }
        finally { Directory.Delete(dir, true); }
    }
}
