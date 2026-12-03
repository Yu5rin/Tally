using Tally.Core.DocOutput;
using Tally.Core.Documents;

namespace Tally.App;

/// <summary>文書比較の画面：旧版・新版を選ぶ → 比較 → 左右に新旧を並べて確認（確認済み・メモ）→ 各形式で出力。</summary>
public sealed class DocCompareForm : Form
{
    private readonly TextBox _pathOld = new() { AllowDrop = true, Dock = DockStyle.Fill };
    private readonly TextBox _pathNew = new() { AllowDrop = true, Dock = DockStyle.Fill };
    private readonly CheckBox _ignoreSpace = new() { Text = "空白・改行の違いを無視", Checked = true, AutoSize = true };
    private readonly CheckBox _ignoreWidth = new() { Text = "全角・半角の違いを無視", Checked = true, AutoSize = true };
    private readonly CheckBox _ignorePunct = new() { Text = "句読点・記号の違いを無視", AutoSize = true };
    private readonly CheckBox _noHeaderFooter = new() { Text = "ヘッダー・フッターを除く", AutoSize = true };
    private readonly CheckBox _tables = new() { Text = "表を含める", Checked = true, AutoSize = true };
    private readonly Button _run = new() { Text = "比較を実行", AutoSize = true };
    private readonly Label _summary = new() { AutoSize = true, Text = "旧版と新版のファイルを選んでください（ドラッグ＆ドロップ可）" };
    private readonly Label _warn = new() { Dock = DockStyle.Top, AutoSize = true, ForeColor = Color.DarkRed, Visible = false, Padding = new Padding(4) };
    private readonly CheckBox _hideReviewed = new() { Text = "確認済みを隠す", AutoSize = true };
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        MultiSelect = false, VirtualMode = true, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells, RowHeadersVisible = false,
    };
    private readonly RichTextBox _oldBox = new() { Dock = DockStyle.Fill, ReadOnly = true, ScrollBars = RichTextBoxScrollBars.Vertical };
    private readonly RichTextBox _newBox = new() { Dock = DockStyle.Fill, ReadOnly = true, ScrollBars = RichTextBoxScrollBars.Vertical };
    private readonly CheckBox _reviewed = new() { Text = "確認済み", AutoSize = true, Enabled = false };
    private readonly TextBox _memo = new() { Dock = DockStyle.Fill, Enabled = false, PlaceholderText = "メモ（出力に反映されます）" };
    private readonly Button _prev = new() { Text = "◀ 前(F7)", AutoSize = true };
    private readonly Button _next = new() { Text = "次(F8) ▶", AutoSize = true };
    private readonly FlowLayoutPanel _exportBar = new() { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(4) };

    private DocumentComparison? _cmp;
    private List<ComparisonRow> _visible = new();
    private bool _loading;
    private static readonly MarkupStyle MarkStyle = new();

    /// <param name="oldPath">旧版（指定すると入力欄に入れ、すぐ比較する）</param>
    /// <param name="newPath">新版</param>
    public DocCompareForm(string? oldPath = null, string? newPath = null)
    {
        Text = "Tally - 文書比較";
        Width = 1200; Height = 800;
        KeyPreview = true;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { /* アイコン取得に失敗しても動作に影響しない */ }
        FormKit.RememberPlacement(this, "文書比較");

        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(4) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        void PathRow(string label, TextBox tb)
        {
            var b = new Button { Text = "参照…", AutoSize = true };
            b.Click += (_, _) => Browse(tb);
            top.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left });
            top.Controls.Add(tb);
            top.Controls.Add(b);
        }
        PathRow("旧版", _pathOld);
        PathRow("新版", _pathNew);
        var opts = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        opts.Controls.AddRange(new Control[] { _ignoreSpace, _ignoreWidth, _ignorePunct, _noHeaderFooter, _tables, _run });
        top.Controls.Add(opts); top.SetColumnSpan(opts, 3);
        top.Controls.Add(_summary); top.SetColumnSpan(_summary, 3);

        foreach (var tb in new[] { _pathOld, _pathNew })
        {
            tb.DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
            tb.DragDrop += (s, e) => { if (e.Data?.GetData(DataFormats.FileDrop) is string[] f && f.Length > 0) ((TextBox)s!).Text = f[0]; };
            tb.DoubleClick += (s, _) => Browse((TextBox)s!);
        }

        _grid.Columns.Add("no", "No");
        _grid.Columns.Add("kind", "種別");
        _grid.Columns.Add("loc", "場所");
        _grid.Columns.Add("pv", "内容");
        _grid.Columns.Add("rv", "確認");
        _grid.Columns.Add("memo", "メモ");
        _grid.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _visible.Count) return;
            var r = _visible[e.RowIndex];
            e.Value = e.ColumnIndex switch { 0 => r.No, 1 => r.Kind, 2 => r.Location, 3 => r.Preview, 4 => r.Reviewed ? "済" : "", _ => r.Memo };
        };
        _grid.SelectionChanged += (_, _) => ShowDetail();
        _hideReviewed.CheckedChanged += (_, _) => RefreshGrid();

        // 左右に新旧を並べる。片方をスクロールするともう片方も追従させる
        var sides = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2 };
        sides.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        sides.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        sides.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        sides.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        sides.Controls.Add(new Label { Text = "旧版", AutoSize = true, Font = new Font(Font, FontStyle.Bold) }, 0, 0);
        sides.Controls.Add(new Label { Text = "新版", AutoSize = true, Font = new Font(Font, FontStyle.Bold) }, 1, 0);
        sides.Controls.Add(_oldBox, 0, 1);
        sides.Controls.Add(_newBox, 1, 1);

        var review = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 5 };
        review.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        review.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        review.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        review.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        review.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        review.Controls.Add(_reviewed); review.Controls.Add(_memo); review.Controls.Add(_prev); review.Controls.Add(_next); review.Controls.Add(_hideReviewed);

        var detail = new Panel { Dock = DockStyle.Fill };
        detail.Controls.Add(sides);
        detail.Controls.Add(review);

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 220 };
        split.Panel1.Controls.Add(_grid);
        split.Panel2.Controls.Add(detail);

        Controls.Add(split);
        Controls.Add(_exportBar);
        Controls.Add(_warn);
        Controls.Add(top);

        _run.Click += async (_, _) => await RunAsync();
        if (!string.IsNullOrEmpty(oldPath) && !string.IsNullOrEmpty(newPath))
        {
            _pathOld.Text = oldPath; _pathNew.Text = newPath;
            Shown += async (_, _) => await RunAsync();
        }
        _prev.Click += (_, _) => Move(-1);
        _next.Click += (_, _) => Move(1);
        _reviewed.CheckedChanged += (_, _) =>
        {
            if (_loading || Current is not { } r) return;
            r.Reviewed = _reviewed.Checked;
            UpdateSummary();
            RefreshGrid(keep: r);
        };
        _memo.TextChanged += (_, _) =>
        {
            if (_loading || Current is not { } r) return;
            r.Memo = _memo.Text;
            _grid.InvalidateRow(_grid.CurrentRow?.Index ?? 0);
        };
        _oldBox.VScroll += (_, _) => SyncScroll(_oldBox, _newBox);
        _newBox.VScroll += (_, _) => SyncScroll(_newBox, _oldBox);
    }

    private ComparisonRow? Current => _grid.CurrentRow is { } cr && cr.Index >= 0 && cr.Index < _visible.Count ? _visible[cr.Index] : null;

    private bool _syncing;
    private void SyncScroll(RichTextBox from, RichTextBox to)
    {
        if (_syncing) return;
        _syncing = true;
        try
        {
            // 先頭に見えている行の位置に合わせる（行数が違っても大まかに追従する）
            var line = from.GetLineFromCharIndex(from.GetCharIndexFromPosition(new Point(2, 2)));
            var idx = to.GetFirstCharIndexFromLine(Math.Min(line, Math.Max(0, to.Lines.Length - 1)));
            if (idx >= 0) { to.SelectionStart = idx; to.SelectionLength = 0; to.ScrollToCaret(); }
        }
        catch { /* 表示の追従に失敗しても確認作業には影響しない */ }
        finally { _syncing = false; }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.F7) { Move(-1); return true; }
        if (keyData == Keys.F8) { Move(1); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void Move(int delta)
    {
        if (_visible.Count == 0) return;
        var i = Math.Clamp((_grid.CurrentRow?.Index ?? -1) + delta, 0, _visible.Count - 1);
        _grid.CurrentCell = _grid.Rows[i].Cells[0];
    }

    private static void Browse(TextBox target)
    {
        using var dlg = new OpenFileDialog { Filter = "文書ファイル|*.docx;*.doc;*.pptx;*.ppt;*.pdf;*.txt;*.md|すべて|*.*" };
        if (dlg.ShowDialog() == DialogResult.OK) target.Text = dlg.FileName;
    }

    private async Task RunAsync()
    {
        var o = _pathOld.Text.Trim().Trim('"'); var n = _pathNew.Text.Trim().Trim('"');
        var opt = new DocCompareOptions
        {
            IgnoreWhitespace = _ignoreSpace.Checked, IgnoreWidth = _ignoreWidth.Checked, IgnorePunctuation = _ignorePunct.Checked,
            ExcludeHeaderFooter = _noHeaderFooter.Checked, IncludeTables = _tables.Checked,
        };
        _run.Enabled = false;
        UseWaitCursor = true;
        _summary.Text = "比較中…（スキャンPDFは文字認識に時間がかかります）";
        try
        {
            var result = await Task.Run(() => DocumentComparison.Run(o, n, opt));
            if (IsDisposed) return;   // 比較中に画面が閉じられた
            _cmp = result;
            ShowResult();
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            _cmp = null; _visible = new(); _grid.RowCount = 0; BuildExportButtons();
            _summary.Text = "比較できませんでした";
            MessageBox.Show(this, ex.Message, "比較できませんでした", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { if (!IsDisposed) { UseWaitCursor = false; _run.Enabled = true; } }
    }

    private void ShowResult()
    {
        var warns = _cmp!.Warnings;
        _warn.Visible = warns.Count > 0;
        _warn.Text = string.Join("\r\n", warns.Select(w => "⚠ " + w));
        BuildExportButtons();
        RefreshGrid();
        UpdateSummary();
        if (_visible.Count > 0) _grid.CurrentCell = _grid.Rows[0].Cells[0];
        else ShowDetail();
    }

    private void UpdateSummary()
    {
        if (_cmp == null) return;
        _summary.Text = _cmp.Count == 0
            ? "差異は見つかりませんでした"
            : $"{_cmp.Count} 件の差異（未確認 {_cmp.UnreviewedCount} 件）" + (_cmp.IsSlides ? "　スライド単位で比較しました" : "");
    }

    private void RefreshGrid(ComparisonRow? keep = null)
    {
        if (_cmp == null) return;
        var cur = keep ?? Current;
        _visible = _cmp.Rows.Where(r => !_hideReviewed.Checked || !r.Reviewed || r == cur).ToList();
        _loading = true;
        try
        {
            _grid.RowCount = 0;
            _grid.RowCount = _visible.Count;
            var i = cur == null ? -1 : _visible.IndexOf(cur);
            if (i >= 0) _grid.CurrentCell = _grid.Rows[i].Cells[0];
        }
        finally { _loading = false; }
        _grid.Invalidate();
    }

    private void ShowDetail()
    {
        _loading = true;
        try
        {
            _oldBox.Clear(); _newBox.Clear();
            if (Current is not { } r)
            {
                _reviewed.Enabled = false; _memo.Enabled = false; _reviewed.Checked = false; _memo.Text = "";
                return;
            }
            Render(_oldBox, r.Old, r.Note);
            Render(_newBox, r.New, r.Note);
            _reviewed.Enabled = true; _memo.Enabled = true;
            _reviewed.Checked = r.Reviewed; _memo.Text = r.Memo;
        }
        finally { _loading = false; }
    }

    private static void Render(RichTextBox box, IReadOnlyList<ReportRun> runs, string note)
    {
        if (runs.Count == 0)
        {
            box.SelectionColor = SystemColors.GrayText;
            box.AppendText(note.Length > 0 ? note : "（なし）");
            return;
        }
        var baseFont = box.Font;
        foreach (var run in runs)
        {
            box.SelectionStart = box.TextLength; box.SelectionLength = 0;
            var style = run.Mark switch
            {
                RunMark.Insert => FontStyle.Underline,
                RunMark.Delete => FontStyle.Strikeout,
                _ => FontStyle.Regular,
            };
            box.SelectionFont = new Font(baseFont, style);
            box.SelectionColor = run.Mark == RunMark.Plain ? box.ForeColor : ColorTranslator.FromHtml("#" + MarkStyle.Color(run.Mark));
            box.AppendText(run.Text);
        }
        if (note.Length > 0)
        {
            box.SelectionFont = baseFont; box.SelectionColor = SystemColors.GrayText;
            box.AppendText("\r\n" + note);
        }
    }

    private void BuildExportButtons()
    {
        _exportBar.Controls.Clear();
        if (_cmp == null) return;
        _exportBar.Controls.Add(new Label { Text = "出力：", AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 6, 0, 0) });
        foreach (var f in _cmp.AvailableExports)
        {
            var b = new Button { Text = DocumentComparison.Label(f), AutoSize = true };
            var fmt = f;
            b.Click += (_, _) => Export(fmt);
            _exportBar.Controls.Add(b);
        }
    }

    private void Export(ExportFormat f)
    {
        if (_cmp == null) return;
        var ext = DocumentComparison.Extension(f);
        using var dlg = new SaveFileDialog
        {
            Filter = $"{DocumentComparison.Label(f)}|*{ext}", FileName = _cmp.DefaultFileName(f), DefaultExt = ext.TrimStart('.'),
            InitialDirectory = Path.GetDirectoryName(_cmp.NewPath) ?? "", OverwritePrompt = true,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            _cmp.Export(f, dlg.FileName, MarkStyle);
            if (MessageBox.Show(this, "出力しました。ファイルを開きますか？\n" + dlg.FileName, "出力完了", MessageBoxButtons.YesNo) == DialogResult.Yes)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "出力できませんでした", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
