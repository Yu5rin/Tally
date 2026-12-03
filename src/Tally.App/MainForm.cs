using Tally.Core.KeyProcessing;
using Tally.Core.Matching;
using Tally.Core.Models;
using Tally.Core.Output;
using Tally.Core.Presets;
using Tally.Core.Reading;

namespace Tally.App;

/// <summary>表突合の画面：ファイル選択 → キー・加工 → 実行 → 結果（A/B対比）→ Excel出力。</summary>
public sealed class MainForm : Form
{
    private readonly TextBox _pathA = new() { AllowDrop = true, Dock = DockStyle.Fill };
    private readonly TextBox _pathB = new() { AllowDrop = true, Dock = DockStyle.Fill };
    private readonly ComboBox _keyA = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly ComboBox _keyB = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly TextBox _stepsA = new() { Dock = DockStyle.Fill, PlaceholderText = "例: RIGHT(5)  /  PAD(5);CONCAT(日付,-)" };
    private readonly TextBox _stepsB = new() { Dock = DockStyle.Fill, PlaceholderText = "キー加工（; 区切り）" };
    private readonly ComboBox _mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly Button _preview = new() { Text = "加工後プレビュー", AutoSize = true };
    private readonly NumericUpDown _headerRow = new() { Minimum = 1, Maximum = 1000, Value = 1 };
    private readonly Button _run = new() { Text = "照合を実行", AutoSize = true, Enabled = false };
    private readonly Button _export = new() { Text = "Excelに出力", AutoSize = true, Enabled = false };
    private readonly Button _savePreset = new() { Text = "プリセット保存", AutoSize = true };
    private readonly Button _loadPreset = new() { Text = "プリセット読込", AutoSize = true };
    private readonly Label _summary = new() { AutoSize = true, Text = "A・Bのファイルを選んでください（ドラッグ＆ドロップ可）" };
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        VirtualMode = true, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells,
    };
    private readonly DataGridView _detail = new()
    {
        Dock = DockStyle.Bottom, Height = 160, ReadOnly = true, AllowUserToAddRows = false, RowHeadersVisible = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
    };

    private Table? _a, _b;
    private MatchConfig? _cfg;
    private MatchResult? _result;
    private CancellationTokenSource? _cts;
    private List<PresetPair>? _presetPairs;
    private readonly PresetStore _presets = new(Path.Combine(AppContext.BaseDirectory, "presets"));

    private readonly UpdateController _update;

    public MainForm()
    {
        _update = new UpdateController(this);
        Text = "Tally 表突合";
        Width = 1100; Height = 760;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? Icon; } catch { /* アイコンが取れなくても動作に影響しない */ }

        foreach (var (label, m) in new[] { ("完全一致", KeyMatchMode.Exact), ("前方一致", KeyMatchMode.Prefix), ("後方一致", KeyMatchMode.Suffix), ("部分一致", KeyMatchMode.Contains) })
            _mode.Items.Add(new ModeItem(label, m));
        _mode.SelectedIndex = 0;

        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, Padding = new Padding(8) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        void Row(int r, string l1, Control c1, string l2, Control c2)
        {
            top.Controls.Add(new Label { Text = l1, AutoSize = true, Margin = new Padding(0, 6, 0, 0) }, 0, r);
            top.Controls.Add(c1, 1, r);
            if (l2.Length > 0) top.Controls.Add(new Label { Text = l2, AutoSize = true, Margin = new Padding(0, 6, 0, 0) }, 2, r);
            top.Controls.Add(c2, 3, r);
        }
        Row(0, "ファイルA", _pathA, "キー列(A)", _keyA);
        Row(1, "ファイルB", _pathB, "キー列(B)", _keyB);
        Row(2, "加工(A)", _stepsA, "一致方式", _mode);
        Row(3, "加工(B)", _stepsB, "", _preview);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 0, 8, 4) };
        bar.Controls.Add(new Label { Text = "見出し行", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
        bar.Controls.Add(_headerRow);
        bar.Controls.Add(_run);
        bar.Controls.Add(_export);
        bar.Controls.Add(_savePreset);
        bar.Controls.Add(_loadPreset);
        bar.Controls.Add(_summary);
        _summary.Margin = new Padding(12, 6, 0, 0);

        Controls.Add(_grid);
        Controls.Add(_detail);
        Controls.Add(bar);
        Controls.Add(top);
        BuildMenu();
        Shown += async (_, _) => await _update.CheckOnStartupAsync();

        foreach (var tb in new[] { _pathA, _pathB })
        {
            tb.DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
            tb.DragDrop += (s, e) =>
            {
                if (e.Data?.GetData(DataFormats.FileDrop) is string[] f && f.Length > 0) ((TextBox)s!).Text = f[0];
            };
            tb.DoubleClick += (s, _) => Browse((TextBox)s!);
            tb.Leave += (_, _) => TryLoad();
            tb.TextChanged += (_, _) => { if (File.Exists(tb.Text)) TryLoad(); };
        }
        _headerRow.ValueChanged += (_, _) => TryLoad();
        _run.Click += async (_, _) => await RunAsync();
        _export.Click += (_, _) => Export();
        _preview.Click += (_, _) => ShowPreview();
        _savePreset.Click += (_, _) => SavePreset();
        _loadPreset.Click += (_, _) => LoadPreset();
        _grid.CellValueNeeded += GridCellValueNeeded;
        _grid.CellFormatting += GridCellFormatting;
        _grid.SelectionChanged += (_, _) => ShowDetail();
        _grid.Columns.Add("v", "判定");
        _grid.Columns.Add("k", "キー");
        _grid.Columns.Add("d", "相違列／理由");
        _detail.Columns.Add("c", "比較列");
        _detail.Columns.Add("a", "A の値");
        _detail.Columns.Add("b", "B の値");
    }

    private sealed record ModeItem(string Label, KeyMatchMode Mode)
    {
        public override string ToString() => Label;
    }

    private KeyMatchMode SelectedMode => (_mode.SelectedItem as ModeItem)?.Mode ?? KeyMatchMode.Exact;

    private static void Browse(TextBox target)
    {
        using var dlg = new OpenFileDialog { Filter = "表ファイル|*.xlsx;*.xlsm;*.xls;*.csv;*.tsv;*.txt|すべて|*.*" };
        if (dlg.ShowDialog() == DialogResult.OK) target.Text = dlg.FileName;
    }

    private void TryLoad()
    {
        _run.Enabled = false; _export.Enabled = false;
        try
        {
            var opt = new LoadOptions { HeaderRow = (int)_headerRow.Value };
            if (File.Exists(_pathA.Text)) { _a = TableLoader.Load(_pathA.Text, opt); Fill(_keyA, _a); }
            if (File.Exists(_pathB.Text)) { _b = TableLoader.Load(_pathB.Text, opt); Fill(_keyB, _b); }
            if (_a != null && _b != null)
            {
                var i = _b.Headers.ToList().IndexOf(_a.Headers[_keyA.SelectedIndex]);
                if (i >= 0) _keyB.SelectedIndex = i;
                _run.Enabled = true;
                _summary.Text = $"A: {_a.Rows.Count}行 / B: {_b.Rows.Count}行を読み込みました";
                var suggested = _presets.Suggest(_a, _b);
                if (suggested != null)
                {
                    _summary.Text += $"　前回の設定「{suggested.Name}」があります（プリセット読込）";
                }
            }
        }
        catch (Exception ex)
        {
            _summary.Text = "読み込みに失敗: " + ex.Message;
        }
    }

    private static void Fill(ComboBox box, Table t)
    {
        box.Items.Clear();
        foreach (var h in t.Headers) box.Items.Add(h);
        if (box.Items.Count > 0) box.SelectedIndex = 0;
    }

    /// <summary>画面の設定から照合設定を組み立てる。加工の記法エラーは例外で返す。</summary>
    private MatchConfig BuildConfig(Table a, Table b)
    {
        var cfg = new MatchConfig
        {
            KeyColsA = { _keyA.SelectedIndex }, KeyColsB = { _keyB.SelectedIndex }, KeyMode = SelectedMode,
        };
        var stepsA = KeyStepParser.Parse(_stepsA.Text, a.Headers);
        var stepsB = KeyStepParser.Parse(_stepsB.Text, b.Headers);
        if (stepsA.Count > 0) cfg.KeyStepsA[_keyA.SelectedIndex] = stepsA;
        if (stepsB.Count > 0) cfg.KeyStepsB[_keyB.SelectedIndex] = stepsB;

        if (_presetPairs != null)
        {
            // プリセット由来の比較列（見出し名で解決。無い列は読み飛ばす）
            foreach (var p in _presetPairs)
            {
                var ia = a.IndexOf(p.ColumnA); var ib = b.IndexOf(p.ColumnB);
                if (ia < 0 || ib < 0) continue;
                cfg.Pairs.Add(new ColumnPair
                {
                    ColA = ia, ColB = ib, Name = p.Name, Method = p.Method, AbsTolerance = p.AbsTolerance,
                    RelTolerancePercent = p.RelTolerancePercent, DayTolerance = p.DayTolerance,
                    SkipIfAEmpty = p.SkipIfAEmpty, Normalize = p.Normalize.Clone(),
                });
            }
            return cfg;
        }
        // 同名の列を比較列として自動ペア化（キー列は除く）
        for (var i = 0; i < a.Headers.Count; i++)
        {
            var j = b.Headers.ToList().IndexOf(a.Headers[i]);
            if (j >= 0 && i != _keyA.SelectedIndex)
                cfg.Pairs.Add(new ColumnPair { ColA = i, ColB = j, Name = a.Headers[i] });
        }
        return cfg;
    }

    private void BuildMenu()
    {
        var auto = new ToolStripMenuItem("起動時に更新を確認する") { CheckOnClick = true, Checked = _update.Settings.CheckUpdatesOnStartup };
        auto.CheckedChanged += (_, _) => _update.SetCheckOnStartup(auto.Checked);
        var check = new ToolStripMenuItem("更新を確認(&U)");
        check.Click += async (_, _) => await _update.CheckManuallyAsync();
        var fromZip = new ToolStripMenuItem("zipファイルから更新(&Z)…");
        fromZip.Click += (_, _) => _update.UpdateFromZip();
        var about = new ToolStripMenuItem("バージョン情報");
        about.Click += (_, _) => MessageBox.Show(this, $"Tally {UpdateController.Current}\n通信は、更新の確認とダウンロードのときだけ GitHub に対して行います。", "バージョン情報");
        var help = new ToolStripMenuItem("ヘルプ(&H)");
        help.DropDownItems.AddRange(new ToolStripItem[] { check, fromZip, auto, new ToolStripSeparator(), about });
        ToolStripMenuItem Tool(string label, Func<Form> make)
        {
            var m = new ToolStripMenuItem(label);
            m.Click += (_, _) => make().Show(this);
            return m;
        }
        var tools = new ToolStripMenuItem("ツール(&T)");
        tools.DropDownItems.AddRange(new ToolStripItem[]
        {
            Tool("文書比較(&D)…", () => new DocCompareForm()),
            Tool("フォルダ比較(&F)…", () => new FolderCompareForm()),
            Tool("数式比較(&M)…", () => new FormulaCompareForm()),
            new ToolStripSeparator(),
            Tool("単体チェック(&C)…", () => new CheckForm()),
            Tool("3表以上の照合(&3)…", () => new MultiMatchForm()),
        });
        var menu = new MenuStrip { Dock = DockStyle.Top };
        menu.Items.Add(tools);
        menu.Items.Add(help);
        MainMenuStrip = menu;
        Controls.Add(menu);
    }

    private void ShowPreview()
    {
        if (_a == null || _b == null) return;
        try
        {
            var stepsA = KeyStepParser.Parse(_stepsA.Text, _a.Headers);
            var stepsB = KeyStepParser.Parse(_stepsB.Text, _b.Headers);
            var pa = KeyProcessor.Preview(_a, _keyA.SelectedIndex, stepsA);
            var pb = KeyProcessor.Preview(_b, _keyB.SelectedIndex, stepsB);
            var sb = new System.Text.StringBuilder("【A】元の値 → 加工後\r\n");
            foreach (var (o, p) in pa) sb.AppendLine($"{o} → {p}");
            sb.AppendLine().AppendLine("【B】元の値 → 加工後");
            foreach (var (o, p) in pb) sb.AppendLine($"{o} → {p}");
            MessageBox.Show(this, sb.ToString(), "キー加工後プレビュー（先頭20行）");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "加工の指定を確認してください", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private async Task RunAsync()
    {
        if (_a == null || _b == null) return;
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var a = _a; var b = _b;
        MatchConfig cfg;
        try { cfg = BuildConfig(a, b); }
        catch (Exception ex) { _summary.Text = "設定エラー: " + ex.Message; return; }
        _run.Enabled = false;
        _summary.Text = "照合中...";
        try
        {
            var ct = _cts.Token;
            _result = await Task.Run(() => TableMatcher.Match(a, b, cfg, ct), ct);
            _cfg = cfg;
            _grid.RowCount = 0;
            _grid.RowCount = _result.Rows.Count;
            _grid.Invalidate();
            _summary.Text = $"一致 {_result.Count(Verdict.Match)} / 相違 {_result.Count(Verdict.Diff)} / Aのみ {_result.Count(Verdict.AOnly)} / Bのみ {_result.Count(Verdict.BOnly)} / 要確認 {_result.Count(Verdict.NeedsReview)}";
            _export.Enabled = true;
        }
        catch (Exception ex)
        {
            _summary.Text = "照合に失敗: " + ex.Message;
        }
        finally { _run.Enabled = true; }
    }

    private void SavePreset()
    {
        if (_a == null || _b == null) { _summary.Text = "先にA・Bのファイルを読み込んでください"; return; }
        try
        {
            var cfg = BuildConfig(_a, _b);
            using var dlg = new SaveFileDialog { Filter = "Tallyプリセット|*.json", InitialDirectory = _presets.Directory, FileName = "新しいプリセット" };
            if (dlg.ShowDialog() != DialogResult.OK) return;
            var name = Path.GetFileNameWithoutExtension(dlg.FileName);
            var opt = new LoadOptions { HeaderRow = (int)_headerRow.Value };
            var preset = Preset.FromConfig(name, _a, _b, cfg, opt, opt);
            _presets.Save(preset);
            if (!string.Equals(Path.GetDirectoryName(dlg.FileName), _presets.Directory, StringComparison.OrdinalIgnoreCase))
                _presets.Export(name, dlg.FileName);   // 共有フォルダなど別の場所を選んだ場合は、そこにも書き出す
            _summary.Text = $"プリセット「{name}」を保存しました";
        }
        catch (Exception ex)
        {
            _summary.Text = "保存に失敗: " + ex.Message;
        }
    }

    private void LoadPreset()
    {
        using var dlg = new OpenFileDialog { Filter = "Tallyプリセット|*.json", InitialDirectory = _presets.Directory };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        try
        {
            var p = _presets.Import(dlg.FileName);
            _headerRow.Value = Math.Clamp(p.HeaderRowA, 1, 1000);
            _presetPairs = p.Pairs;
            _mode.SelectedIndex = Math.Max(0, _mode.Items.Cast<ModeItem>().ToList().FindIndex(m => m.Mode == p.KeyMode));
            if (p.KeyA.Count > 0) { SelectHeader(_keyA, p.KeyA[0].Column); _stepsA.Text = KeyStepParser.Format(p.KeyA[0].Steps); }
            if (p.KeyB.Count > 0) { SelectHeader(_keyB, p.KeyB[0].Column); _stepsB.Text = KeyStepParser.Format(p.KeyB[0].Steps); }
            _summary.Text = $"プリセット「{p.Name}」を読み込みました";
        }
        catch (Exception ex)
        {
            _summary.Text = "読み込みに失敗: " + ex.Message;
        }
    }

    private static void SelectHeader(ComboBox box, string header)
    {
        var i = box.Items.IndexOf(header);
        if (i >= 0) box.SelectedIndex = i;
    }

    private void Export()
    {
        if (_a == null || _b == null || _cfg == null || _result == null) return;
        using var dlg = new SaveFileDialog
        {
            Filter = "Excel|*.xlsx",
            FileName = ResultExporter.DefaultFileName(_a.Name, _b.Name, DateTime.Now),
        };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        ResultExporter.Export(dlg.FileName, _a, _b, _cfg, _result, DateTime.Now);
        _summary.Text = "出力しました: " + dlg.FileName;
    }

    /// <summary>選択行のA・B対比（比較列ごとにA値とB値を並べ、相違は赤字）。</summary>
    private void ShowDetail()
    {
        _detail.Rows.Clear();
        if (_a == null || _b == null || _cfg == null || _result == null) return;
        if (_grid.CurrentRow is not { } cur || cur.Index < 0 || cur.Index >= _result.Rows.Count) return;
        var r = _result.Rows[cur.Index];
        for (var p = 0; p < _cfg.Pairs.Count; p++)
        {
            var pair = _cfg.Pairs[p];
            var va = r.RowA is { } ia ? _a.Cell(ia, pair.ColA) : "";
            var vb = r.RowB is { } ib ? _b.Cell(ib, pair.ColB) : "";
            var idx = _detail.Rows.Add(pair.Name, va, vb);
            if (r.DiffPairs.Contains(p)) _detail.Rows[idx].DefaultCellStyle.ForeColor = Color.Red;
        }
    }

    private void GridCellValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
    {
        if (_result == null || _cfg == null || e.RowIndex >= _result.Rows.Count) return;
        var r = _result.Rows[e.RowIndex];
        e.Value = e.ColumnIndex switch
        {
            0 => ResultExporter.VerdictLabel(r.Verdict),
            1 => r.Key,
            _ => r.Verdict == Verdict.NeedsReview ? r.Reason : string.Join("、", r.DiffPairs.Select(p => _cfg.Pairs[p].Name)),
        };
    }

    private void GridCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (_result == null || e.RowIndex < 0 || e.RowIndex >= _result.Rows.Count) return;
        e.CellStyle!.BackColor = _result.Rows[e.RowIndex].Verdict switch
        {
            Verdict.Diff => Color.FromArgb(0xFF, 0xF2, 0xA8),
            Verdict.AOnly => Color.FromArgb(0xBD, 0xD7, 0xEE),
            Verdict.BOnly => Color.FromArgb(0xF8, 0xCB, 0xAD),
            Verdict.NeedsReview => Color.FromArgb(0xD9, 0xC3, 0xEC),
            _ => Color.White,
        };
    }
}
