using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Tally.Core.Documents;

namespace Tally.Core.DocOutput;

public enum WordMarkupMode
{
    /// <summary>Word標準の「変更履歴」として埋め込む。Word上で変更を承認・却下できる。</summary>
    TrackedChanges,
    /// <summary>追加を青字下線、削除を赤字取り消し線の通常の文字として挿入する。変更履歴を使わない人への配布用。</summary>
    Colored,
}

/// <summary>新版docxに、旧版との差分をマークして別名で保存する。元ファイルは変更しない。</summary>
public static class WordMarkup
{
    public static void Write(string newPath, string destPath, DocDiffResult diff, WordMarkupMode mode,
        MarkupStyle? style = null, string author = "Tally", DateTime? when = null)
    {
        foreach (var srcPath in new[] { newPath, diff.OldDoc.Path })
            if (!string.IsNullOrEmpty(srcPath) && Path.GetFullPath(srcPath).Equals(Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("元ファイルは上書きできません。別名で保存してください。");
        style ??= new MarkupStyle();
        var date = when ?? DateTime.Now;
        File.WriteAllBytes(destPath, ReadAll(newPath));

        using var wd = WordprocessingDocument.Open(destPath, true);
        var fresh = new DocumentContent();
        DocxExtractor.Extract(wd, fresh, keepSource: true);
        var ctx = new Ctx(mode, style, author, date, wd.MainDocumentPart!.Document!.Body!);

        // 新版を読んだときと同じ順序で抽出しているので、ブロック番号で段落を特定できる
        Paragraph? Para(TextBlock? b) =>
            b != null && b.Index < fresh.Blocks.Count && fresh.Blocks[b.Index].Text == b.Text ? fresh.Blocks[b.Index].Source as Paragraph : null;

        foreach (var item in diff.Items)
        {
            switch (item.Type)
            {
                case DiffType.Added:
                    if (Para(item.New) is { } pa) MarkWhole(pa, ctx, inserted: true);
                    break;
                case DiffType.Changed:
                    if (Para(item.New) is { } pc) MarkChanged(pc, item, ctx);
                    break;
                case DiffType.Moved:
                    if (Para(item.New) is { } pm)
                    {
                        if (item.Segments.Count > 0) MarkChanged(pm, item, ctx);
                        Highlight(pm, HighlightColorValues.Green);
                    }
                    break;
                case DiffType.Deleted:
                    InsertDeleted(item, diff, Para, ctx);
                    break;
            }
        }
        wd.MainDocumentPart.Document.Save();
    }

    private sealed record Ctx(WordMarkupMode Mode, MarkupStyle Style, string Author, DateTime Date, Body Body)
    {
        private int _id = 9000;
        public string NextId() => (++_id).ToString();
    }

    private static byte[] ReadAll(string path)
    {
        using var fs = DocumentReader.OpenShared(path);
        using var ms = new MemoryStream();
        fs.CopyTo(ms);
        return ms.ToArray();
    }

    // ---- 変更された段落: 文字単位に組み立て直す ----

    private static void MarkChanged(Paragraph p, DocDiffItem item, Ctx ctx)
    {
        if (!IsSimple(p))
        {
            // 画像・フィールド・ハイパーリンクなどを含む段落は組み立て直すと壊れるため、旧版の文を削除として前に足し、新版の段落全体を追加扱いにする
            if (item.Old != null) InsertDeletedParagraph(p.Parent!, p, before: true, item.Old.Text, ctx);
            MarkWhole(p, ctx, inserted: true);
            return;
        }
        var baseProps = p.Descendants<Run>().FirstOrDefault()?.RunProperties?.CloneNode(true) as RunProperties;
        foreach (var r in p.Elements<Run>().ToList()) r.Remove();
        foreach (var seg in item.Segments)
        {
            if (seg.Text.Length == 0) continue;
            switch (seg.Kind)
            {
                case SegmentKind.Equal: p.Append(MakeRun(seg.Text, baseProps, RunMark.Plain, ctx, deleted: false)); break;
                case SegmentKind.Insert: p.Append(Wrap(MakeRun(seg.Text, baseProps, RunMark.Insert, ctx, deleted: false), inserted: true, ctx)); break;
                default: p.Append(Wrap(MakeRun(seg.Text, baseProps, RunMark.Delete, ctx, deleted: true), inserted: false, ctx)); break;
            }
        }
    }

    /// <summary>段落の中身が、書式つきの文字（Run）と段落書式だけか。</summary>
    private static bool IsSimple(Paragraph p) =>
        p.ChildElements.All(c => c is ParagraphProperties or Run or ProofError or BookmarkStart or BookmarkEnd)
        && p.Elements<Run>().All(r => r.ChildElements.All(c => c is RunProperties or Text or TabChar or Break or LastRenderedPageBreak));

    private static Run MakeRun(string text, RunProperties? baseProps, RunMark mark, Ctx ctx, bool deleted)
    {
        var rp = baseProps?.CloneNode(true) as RunProperties ?? new RunProperties();
        // 変更履歴ありの追加・削除は、色や線は付けずWordの機能に任せる。色付けモードのときだけ直接書式を付ける
        if (ctx.Mode == WordMarkupMode.Colored && mark != RunMark.Plain) ApplyFormat(rp, mark, ctx.Style);
        var run = new Run(rp);
        var parts = text.Split('\n');
        for (var i = 0; i < parts.Length; i++)
        {
            if (i > 0) run.Append(new Break());
            // 変更履歴の削除は w:delText、色付けの削除は通常の文字
            if (deleted && ctx.Mode == WordMarkupMode.TrackedChanges) run.Append(new DeletedText(parts[i]) { Space = SpaceProcessingModeValues.Preserve });
            else run.Append(new Text(parts[i]) { Space = SpaceProcessingModeValues.Preserve });
        }
        return run;
    }

    private static OpenXmlElement Wrap(Run run, bool inserted, Ctx ctx)
    {
        if (ctx.Mode == WordMarkupMode.Colored) return run;
        return inserted
            ? new InsertedRun(run) { Id = ctx.NextId(), Author = ctx.Author, Date = ctx.Date }
            : new DeletedRun(run) { Id = ctx.NextId(), Author = ctx.Author, Date = ctx.Date };
    }

    /// <summary>rPrの子要素はスキーマの順序（strike, color, u）を守って足す。</summary>
    private static void ApplyFormat(RunProperties rp, RunMark mark, MarkupStyle style)
    {
        rp.RemoveAllChildren<Strike>(); rp.RemoveAllChildren<Color>(); rp.RemoveAllChildren<Underline>();
        var strike = mark == RunMark.Delete ? new Strike() : null;
        var color = new Color { Val = style.Color(mark) };
        var underline = mark == RunMark.Insert ? new Underline { Val = UnderlineValues.Single } : null;
        // 既存の子要素を順序規則に沿って並べ直す
        var rest = rp.ChildElements.ToList();
        rp.RemoveAllChildren();
        foreach (var e in Order(rest, strike, color, underline)) rp.Append(e);
    }

    private static readonly string[] RprOrder =
    {
        "rStyle", "rFonts", "b", "bCs", "i", "iCs", "caps", "smallCaps", "strike", "dstrike", "outline", "shadow", "emboss", "imprint",
        "noProof", "snapToGrid", "vanish", "webHidden", "color", "spacing", "w", "kern", "position", "sz", "szCs", "highlight", "u",
        "effect", "bdr", "shd", "fitText", "vertAlign", "rtl", "cs", "em", "lang", "eastAsianLayout", "specVanish", "oMath",
    };

    private static IEnumerable<OpenXmlElement> Order(List<OpenXmlElement> existing, params OpenXmlElement?[] added)
    {
        var all = existing.Concat(added.Where(a => a != null)!).ToList();
        return all.OrderBy(e => { var i = Array.IndexOf(RprOrder, e.LocalName); return i < 0 ? 999 : i; });
    }

    // ---- 追加された段落 / 移動の強調 ----

    private static void MarkWhole(Paragraph p, Ctx ctx, bool inserted)
    {
        if (ctx.Mode == WordMarkupMode.TrackedChanges)
        {
            foreach (var r in p.Elements<Run>().ToList())
            {
                var w = new InsertedRun { Id = ctx.NextId(), Author = ctx.Author, Date = ctx.Date };
                r.InsertBeforeSelf(w);
                r.Remove();
                w.Append(r);
            }
            var pPr = p.ParagraphProperties ?? p.PrependChild(new ParagraphProperties());
            var mark = pPr.ParagraphMarkRunProperties ?? pPr.AppendChild(new ParagraphMarkRunProperties());
            mark.PrependChild(new Inserted { Id = ctx.NextId(), Author = ctx.Author, Date = ctx.Date });
        }
        else
        {
            foreach (var r in p.Descendants<Run>())
                ApplyFormat(r.RunProperties ??= new RunProperties(), RunMark.Insert, ctx.Style);
        }
    }

    private static void Highlight(Paragraph p, HighlightColorValues color)
    {
        foreach (var r in p.Descendants<Run>())
        {
            var rp = r.RunProperties ??= new RunProperties();
            rp.RemoveAllChildren<Highlight>();
            var rest = rp.ChildElements.ToList();
            rp.RemoveAllChildren();
            foreach (var e in Order(rest, new Highlight { Val = color })) rp.Append(e);
        }
    }

    // ---- 削除された段落: 新版のそれらしい位置に、削除として足す ----

    private static void InsertDeleted(DocDiffItem item, DocDiffResult diff, Func<TextBlock?, Paragraph?> para, Ctx ctx)
    {
        if (item.Old == null) return;
        Paragraph? anchor = null;
        for (var i = diff.Items.IndexOf(item) - 1; i >= 0 && anchor == null; i--)
            if (diff.Items[i].New is { Kind: BlockKind.Paragraph } b && para(b) is { } pp) anchor = pp;
        // 直前の変更が見つからなければ、新版の最初の本文段落の前に置く
        if (anchor == null)
        {
            var first = ctx.Body.Elements<Paragraph>().FirstOrDefault();
            if (first != null) InsertDeletedParagraph(first.Parent!, first, before: true, item.Old.Text, ctx);
            else ctx.Body.PrependChild(MakeDeletedParagraph(item.Old.Text, ctx));
            return;
        }
        InsertDeletedParagraph(anchor.Parent!, anchor, before: false, item.Old.Text, ctx);
    }

    private static void InsertDeletedParagraph(OpenXmlElement parent, Paragraph around, bool before, string text, Ctx ctx)
    {
        // 表のセルの中の段落を基準にした場合は、表の外（表の直後）に置く
        OpenXmlElement target = around;
        if (!before && around.Ancestors<TableCell>().Any()) target = around.Ancestors<Table>().Last();
        var p = MakeDeletedParagraph(text, ctx);
        if (before) target.InsertBeforeSelf(p); else target.InsertAfterSelf(p);
    }

    private static Paragraph MakeDeletedParagraph(string text, Ctx ctx)
    {
        var run = MakeRun(text, null, RunMark.Delete, ctx, deleted: true);
        var p = new Paragraph();
        if (ctx.Mode == WordMarkupMode.TrackedChanges)
            p.Append(new ParagraphProperties(new ParagraphMarkRunProperties(new Deleted { Id = ctx.NextId(), Author = ctx.Author, Date = ctx.Date })));
        p.Append(Wrap(run, inserted: false, ctx));
        return p;
    }
}
