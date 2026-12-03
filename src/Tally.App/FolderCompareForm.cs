using Tally.Core.Folders;

namespace Tally.App;

/// <summary>フォルダ比較：新旧2つのフォルダをファイル単位で比べる。内容が違う文書は、ダブルクリックで文書比較を開く。</summary>
public sealed class FolderCompareForm : Form
{
    private static readonly HashSet<string> DocExt = new(StringComparer.OrdinalIgnoreCase) { ".docx", ".doc", ".pptx", ".ppt", ".pdf", ".txt", ".md" };

    private readonly TextBox _pathA = new();
    private readonly TextBox _pathB = new();
    private readonly CheckBox _recursive = new() { Text = "サブフォルダを含める", Checked = true, AutoSize = true };
    private readonly CheckBox _hideSame = new() { Text = "同一を隠す", AutoSize = true };
    private readonly Button _run = new() { Text = "比較を実行", AutoSize = true };
    private readonly Button _export = new() { Text = "Excelに出力", AutoSize = true, Enabled = false };
    private readonly Label _summary = new() { AutoSize = true, Text = "Aフォルダ（旧）とBフォルダ（新）を選んでください" };
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        MultiSelect = false, VirtualMode = true, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells,
    };

    private List<FolderEntry> _all = new();
    private List<FolderEntry> _shown = new();
    private string _folderA = "", _folderB = "";

    public FolderCompareForm()
    {
        Text = "Tally - フォルダ比較";
        Width = 1000; Height = 650;
        FormKit.SetIcon(this); FormKit.RememberPlacement(this, "フォルダ比較");
        FormKit.EnableDrop(_pathA); FormKit.EnableDrop(_pathB);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
        bar.Controls.AddRange(new Control[] { _recursive, _hideSame, _run, _export, _summary });
        _summary.Margin = new Padding(12, 6, 0, 0);

        foreach (var h in new[] { "ファイル", "判定", "Aサイズ", "Bサイズ", "A更新日時", "B更新日時" }) _grid.Columns.Add(h, h);
        _grid.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _shown.Count) return;
            var x = _shown[e.RowIndex];
            e.Value = e.ColumnIndex switch
            {
                0 => x.RelativePath, 1 => FolderComparer.Label(x.Verdict), 2 => x.SizeA?.ToString("N0") ?? "", 3 => x.SizeB?.ToString("N0") ?? "",
                4 => x.ModifiedA?.ToString("yyyy/MM/dd HH:mm") ?? "", _ => x.ModifiedB?.ToString("yyyy/MM/dd HH:mm") ?? "",
            };
        };
        _grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _shown.Count) return;
            e.CellStyle!.BackColor = _shown[e.RowIndex].Verdict switch
            {
                FolderVerdict.Changed => Color.FromArgb(0xFF, 0xF2, 0xCC), FolderVerdict.AOnly => Color.FromArgb(0xBD, 0xD7, 0xEE),
                FolderVerdict.BOnly => Color.FromArgb(0xF8, 0xCB, 0xAD), _ => Color.White,
            };
        };
        _grid.CellDoubleClick += (_, e) => OpenDetail(e.RowIndex);

        Controls.Add(_grid);
        Controls.Add(bar);
        Controls.Add(FormKit.PathPanel(("Aフォルダ（旧）", _pathA, FormKit.BrowseButton(_pathA, "", true)), ("Bフォルダ（新）", _pathB, FormKit.BrowseButton(_pathB, "", true))));

        _run.Click += async (_, _) => await RunAsync();
        _hideSame.CheckedChanged += (_, _) => Refresh_();
        _export.Click += (_, _) => Export();
    }

    private async Task RunAsync()
    {
        var a = FormKit.Clean(_pathA.Text); var b = FormKit.Clean(_pathB.Text); var rec = _recursive.Checked;
        _run.Enabled = false; UseWaitCursor = true; _summary.Text = "比較中…（内容の同一確認に時間がかかることがあります）";
        try
        {
            var list = await Task.Run(() => FolderComparer.Compare(a, b, rec));
            if (IsDisposed) return;
            _all = list; _folderA = a; _folderB = b;
            Refresh_();
            _export.Enabled = true;
            _summary.Text = $"{list.Count} ファイル: 同一 {Count(FolderVerdict.Same)} / 内容が違う {Count(FolderVerdict.Changed)} / Aのみ {Count(FolderVerdict.AOnly)} / Bのみ {Count(FolderVerdict.BOnly)}　（内容が違う文書は、ダブルクリックで文書比較）";
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            _all = new(); Refresh_(); _export.Enabled = false; _summary.Text = "比較できませんでした";
            FormKit.Warn(this, ex.Message, "比較できませんでした");
        }
        finally { if (!IsDisposed) { UseWaitCursor = false; _run.Enabled = true; } }
    }

    private int Count(FolderVerdict v) => _all.Count(x => x.Verdict == v);

    private void Refresh_()
    {
        _shown = _all.Where(x => !_hideSame.Checked || x.Verdict != FolderVerdict.Same).ToList();
        _grid.RowCount = 0; _grid.RowCount = _shown.Count; _grid.Invalidate();
    }

    private void OpenDetail(int row)
    {
        if (row < 0 || row >= _shown.Count) return;
        var x = _shown[row];
        if (x.Verdict != FolderVerdict.Changed) return;
        var pa = Path.Combine(_folderA, x.RelativePath); var pb = Path.Combine(_folderB, x.RelativePath);
        if (!DocExt.Contains(Path.GetExtension(pa)))
        {
            MessageBox.Show(this, "この形式の中身の比較は、メインの表突合画面から行ってください（表ファイルは、Aに旧版・Bに新版を指定します）。", "中身の比較", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        new DocCompareForm(pa, pb).Show(this);
    }

    private void Export()
    {
        var dest = FormKit.SaveAs(this, "Excel|*.xlsx", $"フォルダ比較_{DateTime.Now:yyyyMMdd_HHmm}.xlsx",
            _all.SelectMany(x => new[] { Path.Combine(_folderA, x.RelativePath), Path.Combine(_folderB, x.RelativePath) }));
        if (dest == null) return;
        try { FolderComparer.Export(dest, _folderA, _folderB, _all); FormKit.OfferOpen(this, dest); }
        catch (Exception ex) { FormKit.Warn(this, ex.Message, "出力できませんでした"); }
    }
}
