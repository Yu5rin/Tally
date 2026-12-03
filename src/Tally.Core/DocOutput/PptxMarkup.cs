using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;
using Tally.Core.Documents;

namespace Tally.Core.DocOutput;

/// <summary>
/// 新版pptxのコピーに、変更された図形の赤枠とコメントを付け、先頭に変更スライド一覧のスライドを足す。
/// 元ファイルは変更せず別名で保存する。
/// </summary>
public static class PptxMarkup
{
    public static void Write(string newPath, string destPath, SlideDiffResult diff, MarkupStyle? style = null, string author = "Tally", DateTime? when = null)
    {
        foreach (var srcPath in new[] { newPath, diff.OldDoc.Path })
            if (!string.IsNullOrEmpty(srcPath) && Path.GetFullPath(srcPath).Equals(Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("元ファイルは上書きできません。別名で保存してください。");
        style ??= new MarkupStyle();
        var date = when ?? DateTime.Now;
        using (var fs = DocumentReader.OpenShared(newPath)) { using var o = File.Create(destPath); fs.CopyTo(o); }

        using var pd = PresentationDocument.Open(destPath, true);
        var fresh = new DocumentContent();
        PptxExtractor.Extract(pd, fresh, keepSource: true);
        var pres = pd.PresentationPart!;
        var authors = EnsureAuthor(pres, author, out var authorId);
        var nextIndex = authors.Elements<P.CommentAuthor>().First(a => a.Id!.Value == authorId).LastIndex?.Value ?? 0u;

        void Comment(SlidePart sp, string text, long x = 100, long y = 100)
        {
            var part = sp.SlideCommentsPart ?? sp.AddNewPart<SlideCommentsPart>();
            part.CommentList ??= new P.CommentList();
            nextIndex++;
            part.CommentList.Append(new P.Comment(new P.Position { X = (int)x, Y = (int)y }, new P.Text(text))
            { AuthorId = authorId, DateTime = date, Index = nextIndex });
            part.CommentList.Save();
        }

        var summary = new List<string>();
        foreach (var item in diff.Items)
        {
            var label = SlideDiffResult.Label(item.Kind);
            if (item.Kind == SlideChangeKind.Deleted) { summary.Add($"旧スライド{item.Old!.Number}「{item.Old.Title}」: 削除されました"); continue; }
            var slide = fresh.Slides.FirstOrDefault(s => s.Number == item.New!.Number);
            if (slide?.Source is not SlidePart sp) continue;

            var parts = new List<string>();
            if (item.Kind == SlideChangeKind.Added) { Comment(sp, "このスライドは追加されました"); parts.Add("追加"); }
            if (item.Reordered) { Comment(sp, $"スライド{item.Old!.Number}から{item.New!.Number}へ移動しました"); parts.Add("並び替え"); }
            foreach (var s in item.Shapes)
            {
                var text = s.Describe() + (s.Kind == ShapeChangeKind.TextChanged && s.Old != null ? $"\n旧: {s.Old.Text}" : "");
                var shape = slide.Shapes.FirstOrDefault(x => x.Name == s.Name && x.Source != null);
                if (s.Kind != ShapeChangeKind.Deleted && shape?.Source is P.Shape ps) Frame(ps, style.DeleteColor);
                Comment(sp, text, shape?.Box is { } b ? (long)(b.X / 10) + 5 : 100, shape?.Box is { } b2 ? (long)(b2.Y / 10) + 5 : 100);
                parts.Add(s.Describe());
            }
            if (parts.Count > 0) summary.Add($"スライド{item.New!.Number}「{item.New.Title}」: {label}（{string.Join("、", parts)}）");
        }
        authors.Elements<P.CommentAuthor>().First(a => a.Id!.Value == authorId).LastIndex = nextIndex;
        pres.CommentAuthorsPart!.CommentAuthorList.Save();

        AddSummarySlide(pres, summary, diff);
        pres.Presentation.Save();
    }

    private static P.CommentAuthorList EnsureAuthor(PresentationPart pres, string name, out uint id)
    {
        var part = pres.CommentAuthorsPart ?? pres.AddNewPart<CommentAuthorsPart>();
        part.CommentAuthorList ??= new P.CommentAuthorList();
        var existing = part.CommentAuthorList.Elements<P.CommentAuthor>().FirstOrDefault(a => a.Name?.Value == name);
        if (existing == null)
        {
            id = part.CommentAuthorList.Elements<P.CommentAuthor>().Select(a => a.Id?.Value ?? 0u).DefaultIfEmpty(0u).Max() + 1;
            part.CommentAuthorList.Append(new P.CommentAuthor { Id = id, Name = name, Initials = "T", LastIndex = 0u, ColorIndex = 0u });
        }
        else id = existing.Id!.Value;
        return part.CommentAuthorList;
    }

    /// <summary>図形を赤枠で囲む。</summary>
    private static void Frame(P.Shape shape, string colorHex)
    {
        var sp = shape.ShapeProperties ??= new P.ShapeProperties();
        sp.RemoveAllChildren<A.Outline>();
        var line = new A.Outline(new A.SolidFill(new A.RgbColorModelHex { Val = colorHex })) { Width = 38100 };
        // spPrの子要素の順序: xfrm, 図形の形, 塗り, 線 ...。線は塗りの後ろに置く
        var before = sp.ChildElements.LastOrDefault(c => c is A.Transform2D or A.CustomGeometry or A.PresetGeometry or A.NoFill or A.SolidFill or A.GradientFill or A.BlipFill or A.PatternFill or A.GroupFill);
        if (before != null) before.InsertAfterSelf(line); else sp.PrependChild(line);
    }

    /// <summary>先頭に「変更スライド一覧」を足す。レイアウトが見つからない場合は足さない。</summary>
    private static void AddSummarySlide(PresentationPart pres, List<string> lines, SlideDiffResult diff)
    {
        var ids = pres.Presentation.SlideIdList;
        var firstId = ids?.Elements<P.SlideId>().FirstOrDefault();
        if (ids == null || firstId == null) return;
        var firstSlide = (SlidePart)pres.GetPartById(firstId.RelationshipId!);
        var layout = firstSlide.SlideLayoutPart;
        if (layout == null) return;

        var sp = pres.AddNewPart<SlidePart>();
        sp.AddPart(layout);
        var tree = new P.ShapeTree(
            new P.NonVisualGroupShapeProperties(new P.NonVisualDrawingProperties { Id = 1, Name = "" }, new P.NonVisualGroupShapeDrawingProperties(), new P.ApplicationNonVisualDrawingProperties()),
            new P.GroupShapeProperties());
        tree.Append(TextShape(2, "変更スライド一覧", new[] { $"変更スライド一覧（{diff.OldDoc.Name} → {diff.NewDoc.Name}）" }, 36, 20, 648, 50, 2800, bold: true));
        tree.Append(TextShape(3, "一覧", lines.Count == 0 ? new[] { "変更はありません" } : lines.ToArray(), 36, 80, 648, 400, 1600, bold: false));
        sp.Slide = new P.Slide(new P.CommonSlideData(tree));
        sp.Slide.Save();

        var newId = ids.Elements<P.SlideId>().Select(s => s.Id?.Value ?? 255u).Max() + 1;
        ids.InsertAt(new P.SlideId { Id = newId, RelationshipId = pres.GetIdOfPart(sp) }, 0);
    }

    private static P.Shape TextShape(uint id, string name, string[] lines, long xPt, long yPt, long wPt, long hPt, int size, bool bold)
    {
        var body = new P.TextBody(new A.BodyProperties { Wrap = A.TextWrappingValues.Square }, new A.ListStyle());
        foreach (var l in lines)
            body.Append(new A.Paragraph(new A.Run(new A.RunProperties { FontSize = size, Bold = bold, Language = "ja-JP" }, new A.Text(l))));
        return new P.Shape(
            new P.NonVisualShapeProperties(new P.NonVisualDrawingProperties { Id = id, Name = name }, new P.NonVisualShapeDrawingProperties(new A.ShapeLocks { NoGrouping = true }), new P.ApplicationNonVisualDrawingProperties()),
            new P.ShapeProperties(new A.Transform2D(new A.Offset { X = xPt * 12700, Y = yPt * 12700 }, new A.Extents { Cx = wPt * 12700, Cy = hPt * 12700 }), new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle }),
            body);
    }
}
