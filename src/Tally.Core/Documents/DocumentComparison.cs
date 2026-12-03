using Tally.Core.DocOutput;

namespace Tally.Core.Documents;

public enum ExportFormat { Html, Excel, WordReport, WordTrackedChanges, WordColored, PdfAnnotated, PowerPointMarked, PdfSideBySide }

/// <summary>結果一覧の1行。文書の差分もスライドの差分も同じ形で扱い、確認済み・メモは元の差分に書き戻す。</summary>
public sealed class ComparisonRow
{
    internal ComparisonRow(ReportRow r, int page) { Report = r; Page = page; Reviewed = r.Reviewed; Memo = r.Memo; }

    public ReportRow Report { get; }
    public int No => Report.No;
    public string Kind => Report.Kind;
    public string Location => Report.Location;
    public int Page { get; }
    public IReadOnlyList<ReportRun> Old => Report.Old;
    public IReadOnlyList<ReportRun> New => Report.New;
    public string Note => Report.Note;
    /// <summary>この行だけの確認済み。スライド比較は1つの差分から複数行ができるため、行ごとに持つ。</summary>
    public bool Reviewed { get; set; }
    public string Memo { get; set; } = "";
    /// <summary>一覧に出す短い抜粋（新版があれば新版、なければ旧版）。</summary>
    public string Preview
    {
        get
        {
            var runs = Report.New.Count > 0 ? Report.New : Report.Old;
            var t = string.Concat(runs.Select(x => x.Text)).Replace('\n', ' ');
            return t.Length <= 30 ? t : t[..30] + "…";
        }
    }
}

/// <summary>
/// 文書比較の1回分。2つのファイルを読み、種類に応じて文書（段落）比較かスライド比較を選び、
/// 結果一覧・警告・各形式への出力をまとめて扱う。画面はこのクラスだけを呼べばよい。
/// </summary>
public sealed class DocumentComparison
{
    public string OldPath { get; }
    public string NewPath { get; }
    public DocDiffResult? Text { get; private init; }
    public SlideDiffResult? Slides { get; private init; }
    public IReadOnlyList<ComparisonRow> Rows { get; private set; } = Array.Empty<ComparisonRow>();
    public IReadOnlyList<string> Warnings => ReportModel.CollectWarnings(OldDoc, NewDoc);
    public DocumentContent OldDoc => Text?.OldDoc ?? Slides!.OldDoc;
    public DocumentContent NewDoc => Text?.NewDoc ?? Slides!.NewDoc;
    public bool IsSlides => Slides != null;
    public DateTime ComparedAt { get; private set; }

    private DocumentComparison(string oldPath, string newPath) { OldPath = oldPath; NewPath = newPath; }

    private static bool IsPresentation(string p) => Path.GetExtension(p).ToLowerInvariant() is ".pptx" or ".ppt";

    public static DocumentComparison Run(string oldPath, string newPath, DocCompareOptions? options = null, DateTime? now = null, CancellationToken ct = default)
    {
        if (!File.Exists(oldPath)) throw new FileNotFoundException("旧版のファイルが見つかりません: " + oldPath);
        if (!File.Exists(newPath)) throw new FileNotFoundException("新版のファイルが見つかりません: " + newPath);
        if (Path.GetFullPath(oldPath).Equals(Path.GetFullPath(newPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("旧版と新版に同じファイルが選ばれています。");
        options ??= new DocCompareOptions();
        var o = DocumentReader.Read(oldPath); var n = DocumentReader.Read(newPath);
        // 両方がプレゼンテーションのときだけスライド単位で比べる。それ以外は本文の段落で比べる
        var cmp = IsPresentation(oldPath) && IsPresentation(newPath)
            ? new DocumentComparison(oldPath, newPath) { Slides = SlideDiffer.Compare(o, n, options) }
            : new DocumentComparison(oldPath, newPath) { Text = DocDiffer.Compare(o, n, options, ct) };
        cmp.ComparedAt = now ?? DateTime.Now;
        cmp.BuildRows();
        return cmp;
    }

    private void BuildRows()
    {
        var report = BaseReport();
        var pages = Text != null ? Text.Items.Select(i => i.Page).ToList() : SlideRowPages(Slides!);
        Rows = report.Rows.Select((r, i) => new ComparisonRow(r, pages[i])).ToList();
    }

    /// <summary>ReportModel.From(SlideDiffResult) が1差分から作る行数と同じ規則で、行ごとのページ（スライド番号）を並べる。</summary>
    private static List<int> SlideRowPages(SlideDiffResult r)
    {
        var pages = new List<int>();
        foreach (var item in r.Items)
        {
            if (item.Kind is SlideChangeKind.Added or SlideChangeKind.Deleted or SlideChangeKind.Reordered) { pages.Add(item.Page); continue; }
            if (item.Reordered) pages.Add(item.Page);
            foreach (var _ in item.Shapes) pages.Add(item.Page);
        }
        return pages;
    }

    private ReportModel BaseReport()
    {
        var at = ComparedAt == default ? DateTime.Now : ComparedAt;
        return Text != null ? ReportModel.From(Text, at) : ReportModel.From(Slides!, at);
    }

    /// <summary>画面で付けた確認済み・メモ（行ごと）を反映した最新の出力用データ。</summary>
    public ReportModel Report()
    {
        var m = BaseReport();
        if (Rows.Count != m.Rows.Count) return m;
        var rows = m.Rows.Select((r, i) => new ReportRow
        {
            No = r.No, Kind = r.Kind, Location = r.Location, Old = r.Old, New = r.New, Note = r.Note,
            Reviewed = Rows[i].Reviewed, Memo = Rows[i].Memo,
        }).ToList();
        return new ReportModel
        {
            OldName = m.OldName, NewName = m.NewName, OldModified = m.OldModified, NewModified = m.NewModified, ComparedAt = m.ComparedAt,
            Counts = m.Counts, Rows = rows, Warnings = m.Warnings,
        };
    }

    public int Count => Rows.Count;
    public int UnreviewedCount => Rows.Count(r => !r.Reviewed);

    /// <summary>この組み合わせで出力できる形式。新版の種類によって、元ファイルのコピーに印を付ける形式が増える。</summary>
    public IReadOnlyList<ExportFormat> AvailableExports
    {
        get
        {
            var l = new List<ExportFormat> { ExportFormat.Html, ExportFormat.Excel, ExportFormat.WordReport, ExportFormat.PdfSideBySide };
            var ext = Path.GetExtension(NewPath).ToLowerInvariant();
            if (Text != null && ext == ".docx") { l.Add(ExportFormat.WordTrackedChanges); l.Add(ExportFormat.WordColored); }
            if (Text != null && ext == ".pdf") l.Add(ExportFormat.PdfAnnotated);
            if (Slides != null && ext == ".pptx") l.Add(ExportFormat.PowerPointMarked);
            return l;
        }
    }

    public static string Extension(ExportFormat f) => f switch
    {
        ExportFormat.Html => ".html", ExportFormat.Excel => ".xlsx", ExportFormat.PdfAnnotated or ExportFormat.PdfSideBySide => ".pdf", ExportFormat.PowerPointMarked => ".pptx", _ => ".docx",
    };

    public static string Label(ExportFormat f) => f switch
    {
        ExportFormat.Html => "HTMLレポート", ExportFormat.Excel => "新旧対照表（Excel）", ExportFormat.WordReport => "新旧対照表（Word）",
        ExportFormat.WordTrackedChanges => "Word（変更履歴付き）", ExportFormat.WordColored => "Word（色付け）",
        ExportFormat.PdfAnnotated => "PDF（注釈付き）", ExportFormat.PdfSideBySide => "PDF（左右対比）", _ => "PowerPoint（赤枠・コメント付き）",
    };

    public string DefaultFileName(ExportFormat f, DateTime? now = null) =>
        $"比較_{Path.GetFileNameWithoutExtension(OldPath)}_{Path.GetFileNameWithoutExtension(NewPath)}_{(now ?? DateTime.Now):yyyyMMdd_HHmm}{Extension(f)}";

    public void Export(ExportFormat format, string dest, MarkupStyle? style = null)
    {
        if (!AvailableExports.Contains(format)) throw new InvalidOperationException($"この組み合わせでは「{Label(format)}」は出力できません。");
        foreach (var src in new[] { OldPath, NewPath })
            if (Path.GetFullPath(src).Equals(Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("元ファイルは上書きできません。別名で保存してください。");
        var m = Report();   // 画面で付けた確認済み・メモを反映した最新の内容
        switch (format)
        {
            case ExportFormat.Html: ReportWriters.WriteHtml(dest, m, style); break;
            case ExportFormat.Excel: ReportWriters.WriteExcel(dest, m, style); break;
            case ExportFormat.WordReport: ReportWriters.WriteWord(dest, m, style); break;
            case ExportFormat.PdfSideBySide: PdfSideBySide.Write(dest, m, style); break;
            case ExportFormat.WordTrackedChanges: WordMarkup.Write(NewPath, dest, Text!, WordMarkupMode.TrackedChanges, style, when: ComparedAt); break;
            case ExportFormat.WordColored: WordMarkup.Write(NewPath, dest, Text!, WordMarkupMode.Colored, style, when: ComparedAt); break;
            case ExportFormat.PdfAnnotated: PdfMarkup.Write(NewPath, dest, Text!, style); break;
            case ExportFormat.PowerPointMarked: PptxMarkup.Write(NewPath, dest, Slides!, style, when: ComparedAt); break;
        }
    }
}
