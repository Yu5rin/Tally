using Tally.Core.Documents;

namespace Tally.Core.DocOutput;

public enum RunMark { Plain, Insert, Delete, Move }

/// <summary>表示用の文字の塊。追加は青字・下線、削除は赤字・取り消し線、移動は緑。</summary>
public sealed record ReportRun(string Text, RunMark Mark);

public sealed class ReportRow
{
    public int No { get; init; }
    /// <summary>追加・削除・変更・移動など。</summary>
    public string Kind { get; init; } = "";
    public string Location { get; init; } = "";
    public List<ReportRun> Old { get; init; } = new();
    public List<ReportRun> New { get; init; } = new();
    public string Note { get; init; } = "";
    public bool Reviewed { get; init; }
    public string Memo { get; init; } = "";
}

/// <summary>マークの色（RRGGBB）。社内の改訂ルールに合わせて変更できる。</summary>
public sealed class MarkupStyle
{
    public string AddColor { get; set; } = "0000FF";
    public string DeleteColor { get; set; } = "FF0000";
    public string ChangeColor { get; set; } = "FFFF00";
    public string MoveColor { get; set; } = "00B050";
    public string Color(RunMark m) => m switch { RunMark.Insert => AddColor, RunMark.Delete => DeleteColor, RunMark.Move => MoveColor, _ => "000000" };
}

/// <summary>出力の表紙と一覧。文書比較・スライド比較のどちらからも作り、各出力形式が共通で使う。</summary>
public sealed class ReportModel
{
    public string OldName { get; init; } = "";
    public string NewName { get; init; } = "";
    public DateTime OldModified { get; init; }
    public DateTime NewModified { get; init; }
    public DateTime ComparedAt { get; init; }
    public Dictionary<string, int> Counts { get; init; } = new();
    public List<ReportRow> Rows { get; init; } = new();
    /// <summary>読み込み時の警告（OCRが使えず比較できないページなど）。レポートに必ず載せる。</summary>
    public List<string> Warnings { get; init; } = new();

    internal static List<string> CollectWarnings(DocumentContent oldDoc, DocumentContent newDoc) =>
        oldDoc.Warnings.Select(w => $"旧版: {w}").Concat(newDoc.Warnings.Select(w => $"新版: {w}")).ToList();

    public static ReportModel From(DocDiffResult r, DateTime now)
    {
        var rows = r.Items.Select(i => new ReportRow
        {
            No = i.No, Kind = DocDiffResult.Label(i.Type), Location = i.Location, Note = i.Type == DiffType.Moved ? i.MoveNote : "",
            Old = Runs(i, old: true), New = Runs(i, old: false), Reviewed = i.Reviewed, Memo = i.Memo,
        }).ToList();
        return new ReportModel
        {
            OldName = r.OldDoc.Name, NewName = r.NewDoc.Name, OldModified = r.OldDoc.Modified, NewModified = r.NewDoc.Modified, ComparedAt = now,
            Counts = new() { ["追加"] = r.Count(DiffType.Added), ["削除"] = r.Count(DiffType.Deleted), ["変更"] = r.Count(DiffType.Changed), ["移動"] = r.Count(DiffType.Moved) },
            Rows = rows, Warnings = CollectWarnings(r.OldDoc, r.NewDoc),
        };
    }

    private static List<ReportRun> Runs(DocDiffItem i, bool old)
    {
        var block = old ? i.Old : i.New;
        if (block == null) return new();
        switch (i.Type)
        {
            case DiffType.Added: return new() { new ReportRun(block.Text, RunMark.Insert) };
            case DiffType.Deleted: return new() { new ReportRun(block.Text, RunMark.Delete) };
            case DiffType.Moved when i.Segments.Count == 0: return new() { new ReportRun(block.Text, RunMark.Move) };
        }
        // 変更（と内容も変わった移動）: 旧は 一致＋削除、新は 一致＋追加
        return i.Segments
            .Where(s => old ? s.Kind != SegmentKind.Insert : s.Kind != SegmentKind.Delete)
            .Select(s => new ReportRun(s.Text, s.Kind == SegmentKind.Insert ? RunMark.Insert : s.Kind == SegmentKind.Delete ? RunMark.Delete : RunMark.Plain))
            .ToList();
    }

    public static ReportModel From(SlideDiffResult r, DateTime now)
    {
        var rows = new List<ReportRow>();
        void Add(string kind, string loc, List<ReportRun> o, List<ReportRun> n, string note, SlideDiffItem item) =>
            rows.Add(new ReportRow { No = rows.Count + 1, Kind = kind, Location = loc, Old = o, New = n, Note = note, Reviewed = item.Reviewed, Memo = item.Memo });
        List<ReportRun> Whole(string t, RunMark m) => t.Length == 0 ? new() : new() { new ReportRun(t, m) };

        foreach (var item in r.Items)
        {
            switch (item.Kind)
            {
                case SlideChangeKind.Added:
                    Add("追加されたスライド", item.Location, new(), Whole(Join(item.New!), RunMark.Insert), "", item); break;
                case SlideChangeKind.Deleted:
                    Add("削除されたスライド", item.Location, Whole(Join(item.Old!), RunMark.Delete), new(), "", item); break;
                case SlideChangeKind.Reordered:
                    Add("並び替え", item.Location, new(), new(), $"スライド{item.Old!.Number}から{item.New!.Number}へ移動", item); break;
                default:
                    if (item.Reordered) Add("並び替え", item.Location, new(), new(), $"スライド{item.Old!.Number}から{item.New!.Number}へ移動", item);
                    foreach (var s in item.Shapes)
                    {
                        var loc = $"スライド{item.New!.Number} 「{s.Name}」";
                        switch (s.Kind)
                        {
                            case ShapeChangeKind.TextChanged:
                                Add("内容が変わったスライド", loc,
                                    s.Segments.Where(x => x.Kind != SegmentKind.Insert).Select(x => new ReportRun(x.Text, x.Kind == SegmentKind.Delete ? RunMark.Delete : RunMark.Plain)).ToList(),
                                    s.Segments.Where(x => x.Kind != SegmentKind.Delete).Select(x => new ReportRun(x.Text, x.Kind == SegmentKind.Insert ? RunMark.Insert : RunMark.Plain)).ToList(), "", item);
                                break;
                            case ShapeChangeKind.Added: Add("図形の追加", loc, new(), Whole(s.New!.Text, RunMark.Insert), s.Describe(), item); break;
                            case ShapeChangeKind.Deleted: Add("図形の削除", loc, Whole(s.Old!.Text, RunMark.Delete), new(), s.Describe(), item); break;
                            case ShapeChangeKind.Moved: Add("図形の移動", loc, new(), new(), $"{s.Describe()}（{Fmt(s.Old!.Box)} → {Fmt(s.New!.Box)}）", item); break;
                            default: Add("図形のサイズ変更", loc, new(), new(), $"{s.Describe()}（{Fmt(s.Old!.Box, size: true)} → {Fmt(s.New!.Box, size: true)}）", item); break;
                        }
                    }
                    break;
            }
        }
        return new ReportModel
        {
            OldName = r.OldDoc.Name, NewName = r.NewDoc.Name, OldModified = r.OldDoc.Modified, NewModified = r.NewDoc.Modified, ComparedAt = now,
            Counts = new()
            {
                ["追加されたスライド"] = r.Count(SlideChangeKind.Added), ["削除されたスライド"] = r.Count(SlideChangeKind.Deleted),
                ["並び替え"] = r.Items.Count(i => i.Reordered), ["内容が変わったスライド"] = r.Count(SlideChangeKind.Changed),
            },
            Rows = rows, Warnings = CollectWarnings(r.OldDoc, r.NewDoc),
        };
    }

    private static string Join(SlideInfo s) => string.Join("\n", new[] { s.Title, s.Body }.Where(x => x.Length > 0));

    private static string Fmt(Box? b, bool size = false) =>
        b is not { } x ? "不明" : size ? $"{x.W:0.#}×{x.H:0.#}pt" : $"({x.X:0.#}, {x.Y:0.#})pt";
}
