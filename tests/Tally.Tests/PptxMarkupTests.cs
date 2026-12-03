using DocumentFormat.OpenXml.Packaging;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;
using Tally.Core.DocOutput;
using Tally.Core.Documents;
using Xunit;

namespace Tally.Tests;

public sealed class PptxMarkupTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallyx").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private string P_(string n) => Path.Combine(_dir, n);

    private SlideDiffResult Setup()
    {
        TestFiles.Pptx(P_("old.pptx"), true, ("売上報告", "12月の売上は100万円でした", "ノート"), ("旧施策", "旧い施策の説明です", null), ("次月計画", "1月の目標は120万円です", null));
        TestFiles.Pptx(P_("new.pptx"), true, ("売上報告", "12月の売上は120万円でした", "ノート"), ("次月計画", "1月の目標は120万円です", null), ("ロードマップ", "来期のスケジュールと体制について", null));
        return SlideDiffer.Compare(DocumentReader.Read(P_("old.pptx")), DocumentReader.Read(P_("new.pptx")));
    }

    [Fact]
    public void 変更図形を赤枠で囲みコメントを付け_先頭に一覧スライドを足す()
    {
        var diff = Setup();
        PptxMarkup.Write(P_("new.pptx"), P_("marked.pptx"), diff, author: "Tally", when: new DateTime(2026, 12, 3));
        using var pd = PresentationDocument.Open(P_("marked.pptx"), false);
        var pres = pd.PresentationPart!;
        var slideIds = pres.Presentation.SlideIdList!.Elements<P.SlideId>().ToList();
        Assert.Equal(4, slideIds.Count);   // 新版3枚 + 一覧1枚

        var first = (SlidePart)pres.GetPartById(slideIds[0].RelationshipId!);
        var firstText = string.Concat(first.Slide.Descendants<A.Text>().Select(t => t.Text + "\n"));
        Assert.Contains("変更スライド一覧", firstText);
        Assert.Contains("旧施策", firstText);       // 削除されたスライドも載る
        Assert.Contains("ロードマップ", firstText);  // 追加されたスライド

        // 売上報告スライド（一覧の次）: 本文が赤枠、コメントに旧文
        var sales = (SlidePart)pres.GetPartById(slideIds[1].RelationshipId!);
        var body = sales.Slide.Descendants<P.Shape>().Single(s => s.NonVisualShapeProperties!.NonVisualDrawingProperties!.Name!.Value == "本文 2");
        Assert.Equal("FF0000", body.ShapeProperties!.GetFirstChild<A.Outline>()!.GetFirstChild<A.SolidFill>()!.GetFirstChild<A.RgbColorModelHex>()!.Val!.Value);
        var title = sales.Slide.Descendants<P.Shape>().Single(s => s.NonVisualShapeProperties!.NonVisualDrawingProperties!.Name!.Value == "タイトル 1");
        Assert.Null(title.ShapeProperties!.GetFirstChild<A.Outline>());   // 変わっていない図形は囲まない
        var comments = sales.SlideCommentsPart!.CommentList.Elements<P.Comment>().Select(c => c.Text!.Text).ToList();
        Assert.Contains(comments, c => c.Contains("旧: 12月の売上は100万円でした"));

        var added = (SlidePart)pres.GetPartById(slideIds[3].RelationshipId!);
        Assert.Contains(added.SlideCommentsPart!.CommentList.Elements<P.Comment>(), c => c.Text!.Text.Contains("追加"));
        Assert.Single(pres.CommentAuthorsPart!.CommentAuthorList.Elements<P.CommentAuthor>());
    }

    [Fact]
    public void マーク後のファイルも読み直せる()
    {
        PptxMarkup.Write(P_("new.pptx"), P_("marked.pptx"), Setup());
        var d = DocumentReader.Read(P_("marked.pptx"));
        Assert.Equal(4, d.Slides.Count);
        Assert.Equal("変更スライド一覧", d.Slides[0].Shapes[0].Text.Substring(0, 8));
    }

    [Fact]
    public void 元ファイルは変更せず上書きも拒否する()
    {
        var diff = Setup();
        var before = File.ReadAllBytes(P_("new.pptx"));
        PptxMarkup.Write(P_("new.pptx"), P_("m.pptx"), diff);
        Assert.Equal(before, File.ReadAllBytes(P_("new.pptx")));
        Assert.Throws<InvalidOperationException>(() => PptxMarkup.Write(P_("new.pptx"), P_("new.pptx"), diff));
    }

    [Fact]
    public void レイアウトが無い場合は一覧スライドを足さずに続行する()
    {
        TestFiles.Pptx(P_("a.pptx"), ("売上", "100万円です", null));
        TestFiles.Pptx(P_("b.pptx"), ("売上", "120万円です", null));
        var diff = SlideDiffer.Compare(DocumentReader.Read(P_("a.pptx")), DocumentReader.Read(P_("b.pptx")));
        PptxMarkup.Write(P_("b.pptx"), P_("m.pptx"), diff);
        Assert.Single(DocumentReader.Read(P_("m.pptx")).Slides);
    }
}
