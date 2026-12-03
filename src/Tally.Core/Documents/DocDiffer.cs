using DiffPlex;
using DiffPlex.Model;

namespace Tally.Core.Documents;

public enum DiffType { Added, Deleted, Changed, Moved }

public enum SegmentKind { Equal, Insert, Delete }

/// <summary>段落内の文字差分の1区間。EqualとInsertは新版の文字、Deleteは旧版の文字。</summary>
public sealed record Segment(SegmentKind Kind, string Text);

public sealed class DocDiffItem
{
    public int No { get; set; }
    public DiffType Type { get; init; }
    public TextBlock? Old { get; init; }
    public TextBlock? New { get; init; }
    public List<Segment> Segments { get; init; } = new();
    /// <summary>移動の場合、移動元・移動先の位置の説明。</summary>
    public string MoveNote { get; init; } = "";
    /// <summary>確認済みチェックとメモ（結果画面で付ける）。</summary>
    public bool Reviewed { get; set; }
    public string Memo { get; set; } = "";

    /// <summary>一覧に出す箇所。新版にあれば新版の位置、なければ旧版の位置。</summary>
    public string Location => (New ?? Old)!.Location;
    public int Page => (New ?? Old)!.Page;
    public string Preview
    {
        get
        {
            var t = (New ?? Old)!.Text.Replace('\n', ' ');
            return t.Length <= 24 ? t : t[..24] + "…";
        }
    }
}

public sealed class DocDiffResult
{
    public DocumentContent OldDoc { get; init; } = null!;
    public DocumentContent NewDoc { get; init; } = null!;
    public DocCompareOptions Options { get; init; } = new();
    public List<DocDiffItem> Items { get; } = new();
    public int Count(DiffType t) => Items.Count(i => i.Type == t);

    public static string Label(DiffType t) => t switch
    {
        DiffType.Added => "追加", DiffType.Deleted => "削除", DiffType.Changed => "変更", _ => "移動",
    };
}

/// <summary>旧版と新版を段落単位で対応付け、変わった段落の中を文字単位で比較する。</summary>
public static class DocDiffer
{
    private const double PairThreshold = 0.5;   // 変更とみなす最低の類似度
    private const double MoveThreshold = 0.9;   // 移動とみなす最低の類似度
    private const int MinMoveLength = 6;        // 短い段落は偶然の一致が多いので移動検出の対象外
    private const long AlignmentBudget = 250_000;

    public static DocDiffResult Compare(DocumentContent oldDoc, DocumentContent newDoc, DocCompareOptions? options = null, CancellationToken ct = default)
    {
        options ??= new DocCompareOptions();
        var result = new DocDiffResult { OldDoc = oldDoc, NewDoc = newDoc, Options = options };
        var oldB = Prepare(oldDoc, options); var newB = Prepare(newDoc, options);

        var diff = new Differ().CreateLineDiffs(string.Join("\n", oldB.Select(x => x.Key)), string.Join("\n", newB.Select(x => x.Key)), false, false);
        var ops = new List<Op>();
        foreach (var blk in diff.DiffBlocks)
        {
            ct.ThrowIfCancellationRequested();
            ops.AddRange(Align(oldB, newB, blk.DeleteStartA, blk.DeleteCountA, blk.InsertStartB, blk.InsertCountB));
        }
        // 同じ位置（Equal）はそのまま。差分ブロック間の順序は旧版の位置で並べ替える必要はなく、新版の並びを優先する
        ops = Order(ops, oldB, newB);
        ops = DetectMoves(ops, options);

        foreach (var op in ops)
        {
            ct.ThrowIfCancellationRequested();
            result.Items.Add(op.Kind switch
            {
                OpKind.Add => new DocDiffItem { Type = DiffType.Added, New = op.New!.Block },
                OpKind.Del => new DocDiffItem { Type = DiffType.Deleted, Old = op.Old!.Block },
                OpKind.Change => new DocDiffItem { Type = DiffType.Changed, Old = op.Old!.Block, New = op.New!.Block, Segments = CharDiff(op.Old.Block.Text, op.New.Block.Text, options) },
                _ => new DocDiffItem
                {
                    Type = DiffType.Moved, Old = op.Old!.Block, New = op.New!.Block, Segments = op.Old.Key == op.New.Key ? new() : CharDiff(op.Old.Block.Text, op.New.Block.Text, options),
                    MoveNote = $"{op.Old.Block.Location} → {op.New.Block.Location}",
                },
            });
        }
        for (var i = 0; i < result.Items.Count; i++) result.Items[i].No = i + 1;
        return result;
    }

    private sealed record Prepared(TextBlock Block, string Key, int Pos);
    private enum OpKind { Add, Del, Change, Move }
    private sealed record Op(OpKind Kind, Prepared? Old, Prepared? New);

    private static List<Prepared> Prepare(DocumentContent d, DocCompareOptions o)
    {
        var list = new List<Prepared>();
        foreach (var b in d.Blocks)
        {
            if (!o.Includes(b)) continue;
            var key = o.Normalize(b.Text);
            if (key.Length == 0) continue;
            list.Add(new Prepared(b, key, list.Count));
        }
        return list;
    }

    /// <summary>差分ブロック内の旧版・新版の段落を、類似度が高い順序を保った組み合わせで対応付ける。</summary>
    private static List<Op> Align(List<Prepared> oldB, List<Prepared> newB, int os, int oc, int ns, int nc)
    {
        var ops = new List<Op>();
        if (oc == 0) { for (var j = 0; j < nc; j++) ops.Add(new Op(OpKind.Add, null, newB[ns + j])); return ops; }
        if (nc == 0) { for (var i = 0; i < oc; i++) ops.Add(new Op(OpKind.Del, oldB[os + i], null)); return ops; }

        double[,]? sim = null;
        var exact = (long)oc * nc <= AlignmentBudget;
        if (exact)
        {
            sim = new double[oc, nc];
            for (var i = 0; i < oc; i++)
                for (var j = 0; j < nc; j++)
                    sim[i, j] = Sim(oldB[os + i].Key, newB[ns + j].Key);
        }
        // 巨大な差分ブロックは計算量を抑えるため、先頭から1対1で対応付ける
        double S(int i, int j) => exact ? sim![i, j] : (i == j ? Sim(oldB[os + i].Key, newB[ns + j].Key) : 0);

        var dp = new double[oc + 1, nc + 1];
        for (var i = 1; i <= oc; i++)
            for (var j = 1; j <= nc; j++)
            {
                var s = S(i - 1, j - 1);
                dp[i, j] = Math.Max(Math.Max(dp[i - 1, j], dp[i, j - 1]), s >= PairThreshold ? dp[i - 1, j - 1] + s : 0);
            }
        var pairs = new List<(int i, int j)>();
        for (int i = oc, j = nc; i > 0 && j > 0;)
        {
            var s = S(i - 1, j - 1);
            if (s >= PairThreshold && Math.Abs(dp[i, j] - (dp[i - 1, j - 1] + s)) < 1e-9) { pairs.Add((i - 1, j - 1)); i--; j--; }
            else if (Math.Abs(dp[i, j] - dp[i - 1, j]) < 1e-9) i--;
            else j--;
        }
        pairs.Reverse();

        int oi = 0, nj = 0;
        foreach (var (pi, pj) in pairs)
        {
            while (oi < pi) { ops.Add(new Op(OpKind.Del, oldB[os + oi], null)); oi++; }
            while (nj < pj) { ops.Add(new Op(OpKind.Add, null, newB[ns + nj])); nj++; }
            ops.Add(new Op(OpKind.Change, oldB[os + pi], newB[ns + pj]));
            oi = pi + 1; nj = pj + 1;
        }
        while (oi < oc) { ops.Add(new Op(OpKind.Del, oldB[os + oi], null)); oi++; }
        while (nj < nc) { ops.Add(new Op(OpKind.Add, null, newB[ns + nj])); nj++; }
        return ops;
    }

    private static double Sim(string a, string b)
    {
        if (a == b) return 1;
        var min = Math.Min(a.Length, b.Length); var max = Math.Max(a.Length, b.Length);
        if (min * 3 < max) return 0;   // 長さが大きく違うものは別の段落
        return Matching.Similarity.Percent(a, b) / 100.0;
    }

    /// <summary>新版の並びを基準に、削除は直前の新版位置の後ろに置いて、全体を文書順に並べる。</summary>
    private static List<Op> Order(List<Op> ops, List<Prepared> oldB, List<Prepared> newB)
    {
        // 各opに新版上の位置（なければ旧版位置から最も近い直前の対応位置）を付けて安定ソートする
        var oldToNew = new Dictionary<int, int>();
        foreach (var op in ops) if (op.Old != null && op.New != null) oldToNew[op.Old.Pos] = op.New.Pos;
        var keyed = new List<(double Key, int Seq, Op Op)>();
        var seq = 0;
        foreach (var op in ops)
        {
            double key;
            if (op.New != null) key = op.New.Pos;
            else
            {
                // 削除: 旧版でこれより前にある最後の対応済み段落の新版位置の直後
                var prev = oldToNew.Where(kv => kv.Key < op.Old!.Pos).Select(kv => (int?)kv.Value).DefaultIfEmpty(null).Max();
                key = (prev ?? -1) + 0.5;
            }
            keyed.Add((key, seq++, op));
        }
        return keyed.OrderBy(k => k.Key).ThenBy(k => k.Seq).Select(k => k.Op).ToList();
    }

    /// <summary>削除された段落と追加された段落で同じ（または高い類似度の）ものを「移動」にまとめる。</summary>
    private static List<Op> DetectMoves(List<Op> ops, DocCompareOptions o)
    {
        var dels = ops.Where(x => x.Kind == OpKind.Del && x.Old!.Key.Length >= MinMoveLength).ToList();
        var adds = ops.Where(x => x.Kind == OpKind.Add && x.New!.Key.Length >= MinMoveLength).ToList();
        if (dels.Count == 0 || adds.Count == 0) return ops;
        var remove = new HashSet<Op>();
        var replace = new Dictionary<Op, Op>();   // Add → Move
        foreach (var d in dels)
        {
            Op? best = null; var bestSim = 0.0;
            foreach (var a in adds)
            {
                if (replace.ContainsKey(a)) continue;
                var s = Sim(d.Old!.Key, a.New!.Key);
                if (s >= MoveThreshold && s > bestSim) { best = a; bestSim = s; }
            }
            if (best == null) continue;
            remove.Add(d);
            replace[best] = new Op(OpKind.Move, d.Old, best.New);
        }
        return ops.Where(x => !remove.Contains(x)).Select(x => replace.TryGetValue(x, out var m) ? m : x).ToList();
    }

    /// <summary>
    /// 変わった段落の中の文字差分。比較用に整えた文字列で比べ、結果は新版の元の文字（空白など含む）で組み立てる。
    /// 1文字だけの一致が変更の間に挟まる場合は、読みやすさのため前後とまとめて表示する。
    /// </summary>
    public static List<Segment> CharDiff(string oldText, string newText, DocCompareOptions o)
    {
        var (on, om) = o.NormalizeWithMap(oldText);
        var (nn, nm) = o.NormalizeWithMap(newText);
        // 正規化後の文字位置での区間（旧版の範囲と新版の範囲）
        var raw = new List<(SegmentKind K, int OS, int OE, int NS, int NE)>();
        var d = new Differ().CreateCharacterDiffs(on, nn, false, false);
        int oi = 0, ni = 0;
        foreach (var blk in d.DiffBlocks)
        {
            var eq = blk.DeleteStartA - oi;
            if (eq > 0) { raw.Add((SegmentKind.Equal, oi, oi + eq, ni, ni + eq)); oi += eq; ni += eq; }
            if (blk.DeleteCountA > 0) { raw.Add((SegmentKind.Delete, oi, oi + blk.DeleteCountA, ni, ni)); oi += blk.DeleteCountA; }
            if (blk.InsertCountB > 0) { raw.Add((SegmentKind.Insert, oi, oi, ni, ni + blk.InsertCountB)); ni += blk.InsertCountB; }
        }
        if (ni < nn.Length) raw.Add((SegmentKind.Equal, oi, oi + (nn.Length - ni), ni, nn.Length));

        var segs = new List<Segment>();
        for (var i = 0; i < raw.Count; i++)
        {
            var (k, os, oe, ns, ne) = raw[i];
            // 1文字だけの一致が変更に挟まれていたら、読みやすさのため前後の変更とまとめる（削除＋追加に倒す）
            if (k == SegmentKind.Equal && oe - os <= 1 && i > 0 && i < raw.Count - 1)
            {
                segs.Add(new Segment(SegmentKind.Delete, Slice(oldText, om, os, oe)));
                segs.Add(new Segment(SegmentKind.Insert, Slice(newText, nm, ns, ne)));
            }
            else if (k == SegmentKind.Delete) segs.Add(new Segment(k, Slice(oldText, om, os, oe)));
            else segs.Add(new Segment(k, Slice(newText, nm, ns, ne)));
        }
        return Coalesce(segs);
    }

    /// <summary>
    /// 正規化後の範囲[start,end)に当たる元の文字列を返す。無視された文字（空白など）が範囲の直前にあれば含め、
    /// 先頭の範囲は文頭から、末尾の範囲は文末までを含める。これにより各区間をつなぐと元の文字列に戻る。
    /// </summary>
    private static string Slice(string original, int[] map, int start, int end)
    {
        if (end <= start || map.Length == 0) return "";
        var from = start == 0 ? 0 : map[start - 1] + 1;
        var to = end >= map.Length ? original.Length : map[end - 1] + 1;
        return original.Substring(from, Math.Max(0, to - from));
    }

    /// <summary>同じ種類の連続をまとめ、変更の並びは「削除→追加」の順にそろえる。</summary>
    private static List<Segment> Coalesce(List<Segment> segs)
    {
        var res = new List<Segment>();
        var del = new System.Text.StringBuilder(); var ins = new System.Text.StringBuilder();
        void Flush()
        {
            if (del.Length > 0) res.Add(new Segment(SegmentKind.Delete, del.ToString()));
            if (ins.Length > 0) res.Add(new Segment(SegmentKind.Insert, ins.ToString()));
            del.Clear(); ins.Clear();
        }
        foreach (var s in segs)
        {
            if (s.Text.Length == 0) continue;
            switch (s.Kind)
            {
                case SegmentKind.Delete: del.Append(s.Text); break;
                case SegmentKind.Insert: ins.Append(s.Text); break;
                default:
                    Flush();
                    if (res.Count > 0 && res[^1].Kind == SegmentKind.Equal) res[^1] = new Segment(SegmentKind.Equal, res[^1].Text + s.Text);
                    else res.Add(s);
                    break;
            }
        }
        Flush();
        return res;
    }
}
