namespace Tally.Core.Documents;

public enum SlideChangeKind { Added, Deleted, Reordered, Changed }

public enum ShapeChangeKind { Added, Deleted, TextChanged, Moved, Resized }

public sealed class ShapeChange
{
    public ShapeChangeKind Kind { get; init; }
    public ShapeInfo? Old { get; init; }
    public ShapeInfo? New { get; init; }
    /// <summary>文字の変更の場合の差分。</summary>
    public List<Segment> Segments { get; init; } = new();
    public string Name => (New ?? Old)?.Name ?? "";

    public string Describe() => Kind switch
    {
        ShapeChangeKind.Added => $"図形「{Name}」を追加",
        ShapeChangeKind.Deleted => $"図形「{Name}」を削除",
        ShapeChangeKind.TextChanged => $"図形「{Name}」の文字を変更",
        ShapeChangeKind.Moved => $"図形「{Name}」の位置を変更",
        _ => $"図形「{Name}」のサイズを変更",
    };
}

public sealed class SlideDiffItem
{
    public int No { get; set; }
    public SlideChangeKind Kind { get; init; }
    public SlideInfo? Old { get; init; }
    public SlideInfo? New { get; init; }
    public List<ShapeChange> Shapes { get; init; } = new();
    /// <summary>並び順が変わったか（内容も変わっていればKindはChangedで、このフラグがtrueになる）。</summary>
    public bool Reordered { get; init; }
    public bool Reviewed { get; set; }
    public string Memo { get; set; } = "";

    public int Page => (New ?? Old)!.Number;
    public string Location => Kind switch
    {
        SlideChangeKind.Added => $"スライド{New!.Number}（追加）",
        SlideChangeKind.Deleted => $"スライド{Old!.Number}（削除）",
        _ => Old!.Number == New!.Number ? $"スライド{New.Number}" : $"スライド{Old.Number}→{New.Number}",
    };
    public string Title => (New ?? Old)!.Title;
}

public sealed class SlideDiffResult
{
    public DocumentContent OldDoc { get; init; } = null!;
    public DocumentContent NewDoc { get; init; } = null!;
    public List<SlideDiffItem> Items { get; } = new();
    public int Count(SlideChangeKind k) => Items.Count(i => i.Kind == k);

    public static string Label(SlideChangeKind k) => k switch
    {
        SlideChangeKind.Added => "追加されたスライド", SlideChangeKind.Deleted => "削除されたスライド",
        SlideChangeKind.Reordered => "並び替え", _ => "内容が変わったスライド",
    };
}

/// <summary>
/// PowerPointはスライド単位で対応付ける。順番が入れ替わっていても、タイトルと本文の類似度で旧版と新版を対応付け、
/// 追加・削除・並び替え・内容の変更に分類する。変わったスライドは図形ごとの文字差分と、図形の追加・削除・位置・サイズも検出する。
/// </summary>
public static class SlideDiffer
{
    private const double MatchThreshold = 0.4;
    private const double PositionToleranceEmu = 1.0;   // pt

    public static SlideDiffResult Compare(DocumentContent oldDoc, DocumentContent newDoc, DocCompareOptions? options = null)
    {
        options ??= new DocCompareOptions();
        var result = new SlideDiffResult { OldDoc = oldDoc, NewDoc = newDoc };
        var (pairs, oldLeft, newLeft) = MatchSlides(oldDoc.Slides, newDoc.Slides, options);

        // 並び替え: 対応付けた組を新版の順に並べたとき、旧版の番号が増えていく最長の列に入らないものが「移動したスライド」
        var inOrder = pairs.OrderBy(p => p.New.Number).ToList();
        var stay = LongestIncreasing(inOrder.Select(p => p.Old.Number).ToList());

        var items = new List<(double Key, SlideDiffItem Item)>();
        for (var i = 0; i < inOrder.Count; i++)
        {
            var (o, n) = inOrder[i];
            var moved = !stay.Contains(i);
            var shapes = CompareShapes(o, n, options);
            if (shapes.Count > 0)
                items.Add((n.Number, new SlideDiffItem { Kind = SlideChangeKind.Changed, Old = o, New = n, Shapes = shapes, Reordered = moved }));
            else if (moved)
                items.Add((n.Number, new SlideDiffItem { Kind = SlideChangeKind.Reordered, Old = o, New = n, Reordered = true }));
        }
        foreach (var n in newLeft) items.Add((n.Number, new SlideDiffItem { Kind = SlideChangeKind.Added, New = n }));
        foreach (var o in oldLeft)
        {
            // 削除は、旧版でその直前にあったスライドの新版での位置の直後に置く
            var prev = pairs.Where(p => p.Old.Number < o.Number).Select(p => (int?)p.New.Number).DefaultIfEmpty(null).Max();
            items.Add(((prev ?? 0) + 0.5, new SlideDiffItem { Kind = SlideChangeKind.Deleted, Old = o }));
        }
        foreach (var (_, item) in items.OrderBy(x => x.Key)) result.Items.Add(item);
        for (var i = 0; i < result.Items.Count; i++) result.Items[i].No = i + 1;
        return result;
    }

    private static (List<(SlideInfo Old, SlideInfo New)> Pairs, List<SlideInfo> OldLeft, List<SlideInfo> NewLeft)
        MatchSlides(List<SlideInfo> olds, List<SlideInfo> news, DocCompareOptions o)
    {
        var cand = new List<(double Sim, SlideInfo Old, SlideInfo New)>();
        foreach (var a in olds)
            foreach (var b in news)
            {
                var s = SlideSimilarity(a, b, o);
                if (s >= MatchThreshold) cand.Add((s, a, b));
            }
        // 類似度の高い組から確定する。同点なら番号の近いものを優先
        var pairs = new List<(SlideInfo, SlideInfo)>();
        var usedO = new HashSet<SlideInfo>(); var usedN = new HashSet<SlideInfo>();
        foreach (var c in cand.OrderByDescending(c => c.Sim).ThenBy(c => Math.Abs(c.Old.Number - c.New.Number)))
        {
            if (usedO.Contains(c.Old) || usedN.Contains(c.New)) continue;
            usedO.Add(c.Old); usedN.Add(c.New);
            pairs.Add((c.Old, c.New));
        }
        return (pairs, olds.Where(x => !usedO.Contains(x)).ToList(), news.Where(x => !usedN.Contains(x)).ToList());
    }

    /// <summary>タイトルと本文の類似度。両方とも空の場合は、同じ番号なら同一視する。</summary>
    private static double SlideSimilarity(SlideInfo a, SlideInfo b, DocCompareOptions o)
    {
        var ta = o.Normalize(a.Title); var tb = o.Normalize(b.Title);
        var ba = o.Normalize(a.Body); var bb = o.Normalize(b.Body);
        if (ta.Length + ba.Length == 0 && tb.Length + bb.Length == 0) return a.Number == b.Number ? 1 : 0;
        double S(string x, string y) => x == y ? 1 : (x.Length == 0 || y.Length == 0) ? 0 : Matching.Similarity.Percent(x, y) / 100.0;
        var title = S(ta, tb); var body = S(ba, bb);
        if (ta.Length == 0 && tb.Length == 0) return body;
        if (ba.Length == 0 && bb.Length == 0) return title;
        return title * 0.5 + body * 0.5;
    }

    private static HashSet<int> LongestIncreasing(List<int> seq)
    {
        var n = seq.Count;
        var len = new int[n]; var prev = new int[n];
        var best = -1;
        for (var i = 0; i < n; i++)
        {
            len[i] = 1; prev[i] = -1;
            for (var j = 0; j < i; j++)
                if (seq[j] < seq[i] && len[j] + 1 > len[i]) { len[i] = len[j] + 1; prev[i] = j; }
            if (best < 0 || len[i] > len[best]) best = i;
        }
        var set = new HashSet<int>();
        for (var i = best; i >= 0; i = prev[i]) set.Add(i);
        return set;
    }

    private static List<ShapeChange> CompareShapes(SlideInfo o, SlideInfo n, DocCompareOptions opt)
    {
        var changes = new List<ShapeChange>();
        var oldShapes = o.Shapes.Where(s => s.Text.Trim().Length > 0 || s.Box != null).ToList();
        var newShapes = n.Shapes.Where(s => s.Text.Trim().Length > 0 || s.Box != null).ToList();
        var usedO = new HashSet<ShapeInfo>();
        var pairs = new List<(ShapeInfo Old, ShapeInfo New)>();

        // 図形の対応付け: 同名で、同名が複数なら順に。残りは文字の類似度で
        foreach (var s in newShapes)
        {
            var m = oldShapes.FirstOrDefault(x => !usedO.Contains(x) && x.Name == s.Name);
            if (m != null) { usedO.Add(m); pairs.Add((m, s)); }
        }
        var pairedN = pairs.Select(p => p.New).ToHashSet();
        foreach (var s in newShapes.Where(x => !pairedN.Contains(x) && x.Text.Trim().Length > 0))
        {
            var key = opt.Normalize(s.Text);
            var m = oldShapes.Where(x => !usedO.Contains(x) && x.Text.Trim().Length > 0)
                .Select(x => (Shape: x, Sim: opt.Normalize(x.Text) == key ? 1 : Matching.Similarity.Percent(opt.Normalize(x.Text), key) / 100.0))
                .Where(x => x.Sim >= 0.6).OrderByDescending(x => x.Sim).FirstOrDefault();
            if (m.Shape != null) { usedO.Add(m.Shape); pairs.Add((m.Shape, s)); }
        }
        pairedN = pairs.Select(p => p.New).ToHashSet();

        foreach (var (os, ns) in pairs.OrderBy(p => newShapes.IndexOf(p.New)))
        {
            if (opt.Normalize(os.Text) != opt.Normalize(ns.Text))
                changes.Add(new ShapeChange { Kind = ShapeChangeKind.TextChanged, Old = os, New = ns, Segments = DocDiffer.CharDiff(os.Text, ns.Text, opt) });
            if (os.Box is { } ob && ns.Box is { } nb)
            {
                if (Math.Abs(ob.X - nb.X) > PositionToleranceEmu || Math.Abs(ob.Y - nb.Y) > PositionToleranceEmu)
                    changes.Add(new ShapeChange { Kind = ShapeChangeKind.Moved, Old = os, New = ns });
                if (Math.Abs(ob.W - nb.W) > PositionToleranceEmu || Math.Abs(ob.H - nb.H) > PositionToleranceEmu)
                    changes.Add(new ShapeChange { Kind = ShapeChangeKind.Resized, Old = os, New = ns });
            }
        }
        foreach (var s in newShapes.Where(x => !pairedN.Contains(x))) changes.Add(new ShapeChange { Kind = ShapeChangeKind.Added, New = s });
        foreach (var s in oldShapes.Where(x => !usedO.Contains(x))) changes.Add(new ShapeChange { Kind = ShapeChangeKind.Deleted, Old = s });

        // 発表者ノートは文字だけを比べる
        if (opt.Normalize(o.Notes) != opt.Normalize(n.Notes))
        {
            var oldN = new ShapeInfo { Name = "発表者ノート", Text = o.Notes };
            var newN = new ShapeInfo { Name = "発表者ノート", Text = n.Notes };
            changes.Add(new ShapeChange { Kind = ShapeChangeKind.TextChanged, Old = oldN, New = newN, Segments = DocDiffer.CharDiff(o.Notes, n.Notes, opt) });
        }
        return changes;
    }
}
