using Tally.Core.History;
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
    private readonly NumericUpDown _headerRowA = new() { Minimum = 1, Maximum = 1000, Value = 1, Width = 60 };
    private readonly NumericUpDown _headerRowB = new() { Minimum = 1, Maximum = 1000, Value = 1, Width = 60 };
    private readonly ComboBox _sheetA = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150, Enabled = false };
    private readonly ComboBox _sheetB = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150, Enabled = false };
    private string _sheetsForA = "", _sheetsForB = "";   // シート一覧を作ったときのファイル（パス・大きさ・更新日時。同じなら作り直さない）
    private string? _wantedSheetA, _wantedSheetB;        // プリセットで指定されたが、ファイルがまだ無い（またはシートを読めない）ため選べていないシート
    private string? _noticeA, _noticeB;                  // 指定のシートが見つからなかったときの注意（読み込み結果の表示に添える）
    private bool _updatingUi;                            // シートや見出し行を、コードから変えているあいだは読み直さない
    private readonly Button _run = new() { Text = "照合を実行", AutoSize = true, Enabled = false };
    private readonly ProgressBar _progress = new() { Width = 160, Height = 18, Visible = false, Margin = new Padding(8, 8, 0, 0) };
    private readonly Button _cancelRun = new() { Text = "キャンセル", AutoSize = true, Visible = false };
    private readonly Button _export = new() { Text = "Excelに出力", AutoSize = true, Enabled = false };
    private readonly Button _merge = new() { Text = "マージ出力…", AutoSize = true, Enabled = false };
    private readonly Button _savePreset = new() { Text = "プリセット保存", AutoSize = true };
    private readonly Button _loadPreset = new() { Text = "プリセット読込", AutoSize = true };
    private readonly Button _clearPreset = new() { Text = "プリセット解除", AutoSize = true, Enabled = false };
    private readonly ComboBox _viewFilter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
    private readonly TextBox _viewSearch = new() { Width = 240, PlaceholderText = "キー・列名・理由で検索（空白区切りで AND）" };
    private readonly Button _prevDiff = new() { Text = "◀ 前の差異(F7)", AutoSize = true };
    private readonly Button _nextDiff = new() { Text = "次の差異(F8) ▶", AutoSize = true };
    private readonly System.Windows.Forms.Timer _searchTimer = new() { Interval = 250 };   // 入力のたびに全件を探し直さない
    private int[] _view = Array.Empty<int>();   // 画面の行 → 結果（_result.Rows）の添字。絞り込み・検索のあと、表示している行だけ
    private readonly Label _summary = new() { AutoSize = true, Text = "A・Bのファイルを選んでください（ドラッグ＆ドロップ可）" };
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = false, AllowUserToAddRows = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        VirtualMode = true, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells,
    };
    private readonly DataGridView _detail = new()
    {
        Dock = DockStyle.Bottom, Height = 160, ReadOnly = true, AllowUserToAddRows = false, RowHeadersVisible = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
    };

    private Table? _a, _b;
    /// <summary>結果を出したときの表。ファイルを読み直しても、結果・詳細・出力・マージは、結果と同じ表を使う。</summary>
    private Table? _ranA, _ranB;
    private string? _ranHashA;        // 照合したときの A のファイルの中身（更新日時・大きさが同じままの書き換えも見分ける）
    private string? _hashA, _hashB;   // 読み込んだときのファイルの中身（同じ更新日時・大きさのまま書き換えられたら、照合の前に読み直す）
    private FileStamp? _ranStampA;   // 照合したときの A のファイルの更新日時と大きさ（マージ前の変更確認用）
    // 読み込み済みのファイルの記録（パス・見出し行・更新日時）。同じなら読み直さない
    private (string Path, int HeaderRow, string? Sheet, FileStamp? Stamp)? _loadedA, _loadedB;
    private FileStamp? _stampA;
    private MatchConfig? _cfg;
    private MatchResult? _result;
    private CancellationTokenSource? _cts;
    private List<PresetPair>? _presetPairs;
    private readonly PresetStore _presets = new(Path.Combine(AppContext.BaseDirectory, "presets"));

    private readonly UpdateController _update;
    private HistoryStore? _history;
    private RunReviews? _reviews;
    private string _presetName = "";
    private static string HistoryPath => Path.Combine(AppContext.BaseDirectory, "history", "history.db");

    public MainForm()
    {
        _update = new UpdateController(this);
        Text = "Tally 表突合";
        Width = 1100; Height = 760;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? Icon; } catch { /* アイコンが取れなくても動作に影響しない */ }
        FormKit.RememberPlacement(this, "メイン");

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
        Row(4, "シート(A)", SideOptions(_sheetA, _headerRowA), "シート(B)", SideOptions(_sheetB, _headerRowB));

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 0, 8, 4) };
        bar.Controls.Add(_run);
        bar.Controls.Add(_progress);
        bar.Controls.Add(_cancelRun);
        bar.Controls.Add(_export);
        bar.Controls.Add(_merge);
        bar.Controls.Add(_savePreset);
        bar.Controls.Add(_loadPreset);
        bar.Controls.Add(_clearPreset);
        bar.Controls.Add(_summary);
        _summary.Margin = new Padding(12, 6, 0, 0);

        var filterBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 0, 8, 4) };
        filterBar.Controls.Add(new Label { Text = "表示", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
        filterBar.Controls.Add(_viewFilter);
        filterBar.Controls.Add(new Label { Text = "検索", AutoSize = true, Margin = new Padding(12, 6, 4, 0) });
        filterBar.Controls.Add(_viewSearch);
        filterBar.Controls.Add(_prevDiff);
        filterBar.Controls.Add(_nextDiff);
        _viewFilter.Items.AddRange(new object[] { "すべて", "一致以外", "相違", "Aのみ", "Bのみ", "要確認", "未確認（一致以外）" });   // 並びは ResultFilterKind と同じ
        _viewFilter.SelectedIndex = 0;
        _viewFilter.SelectedIndexChanged += (_, _) => ApplyView();
        _viewSearch.TextChanged += (_, _) => { _searchTimer.Stop(); _searchTimer.Start(); };
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); ApplyView(); };
        _prevDiff.Click += (_, _) => MoveDiff(-1);
        _nextDiff.Click += (_, _) => MoveDiff(1);
        FormClosed += (_, _) => _searchTimer.Dispose();

        Controls.Add(_grid);
        Controls.Add(_detail);
        Controls.Add(filterBar);
        Controls.Add(bar);
        Controls.Add(top);
        BuildMenu();
        Shown += async (_, _) => { _update.ShowPreviousResult(); _ = PurgeHistoryAsync(); await _update.CheckOnStartupAsync(); };
        FormClosed += (_, _) => _history?.Dispose();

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
        foreach (var n in new[] { _headerRowA, _headerRowB }) n.ValueChanged += (_, _) => { if (!_updatingUi) TryLoad(); };
        foreach (var c in new[] { _sheetA, _sheetB }) c.SelectedIndexChanged += (_, _) => { if (!_updatingUi) TryLoad(); };
        _run.Click += async (_, _) => await RunAsync();
        _cancelRun.Click += (_, _) => { _cts?.Cancel(); _cancelRun.Enabled = false; _summary.Text = "キャンセルしています…"; };
        _export.Click += (_, _) => Export();
        _merge.Click += (_, _) => OpenMerge();
        _preview.Click += (_, _) => ShowPreview();
        _savePreset.Click += (_, _) => SavePreset();
        _loadPreset.Click += (_, _) => LoadPreset();
        _clearPreset.Click += (_, _) => { _presetPairs = null; _presetName = ""; _clearPreset.Enabled = false; _summary.Text = "プリセットを解除しました（同じ見出しの列を比較します）"; };
        _grid.CellValueNeeded += GridCellValueNeeded;
        _grid.CellFormatting += GridCellFormatting;
        _grid.SelectionChanged += (_, _) => ShowDetail();
        _grid.Columns.Add("v", "判定");
        _grid.Columns.Add("k", "キー");
        _grid.Columns.Add("d", "相違列／理由");
        foreach (DataGridViewColumn c in _grid.Columns) c.ReadOnly = true;
        // 確認済み・メモ（履歴に保存した結果だけ編集できる）
        _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "rv", HeaderText = "確認済み", ReadOnly = true, Width = 70 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "memo", HeaderText = "メモ", ReadOnly = true, Width = 200 });
        _grid.CellValuePushed += GridCellValuePushed;
        // 履歴に中身を残さない一致の行（件数だけ保存）には、確認済み・メモを付けられない（付けても履歴の画面で見られないため）
        _grid.CellBeginEdit += (_, e) =>
        {
            if (_result != null && Src(e.RowIndex) is var src && src >= 0 && !HistoryStore.IsStored(_result.Rows[src])) e.Cancel = true;
        };
        _grid.CurrentCellDirtyStateChanged += (_, _) => { if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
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

    /// <summary>シート（Excel のとき）と見出し行を、片側ぶん並べた部品。</summary>
    private static Control SideOptions(ComboBox sheet, NumericUpDown headerRow)
    {
        var p = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
        p.Controls.Add(sheet);
        p.Controls.Add(new Label { Text = "見出し行", AutoSize = true, Margin = new Padding(8, 6, 4, 0) });
        p.Controls.Add(headerRow);
        return p;
    }

    /// <summary>
    /// ファイルが変わっていたら（パス・大きさ・更新日時）、そのシート一覧を作り直す。直前に選んでいたシートが新しいファイルにもあれば保つ（無ければ先頭）。
    /// シートを持たない形式（CSV など）は選べなくする。読めなかったときは記憶せず、次の読み込みでもう一度試す。
    /// プリセットで指定されたシートがまだ選べていなければ（ファイルを選ぶ前にプリセットを読んだ）、ここで選ぶ。
    /// </summary>
    private void RefreshSheets(string text, ComboBox box, ref string forFile, ref string? wanted, ref string? notice)
    {
        var path = FormKit.Clean(text);
        var key = path.Length > 0 && File.Exists(path) ? path + "|" + FileStamp.Of(path) : path;
        if (key == forFile) return;
        IReadOnlyList<string> names; var readable = true;
        try { names = path.Length > 0 && File.Exists(path) ? SheetChoice.NamesOf(path) : Array.Empty<string>(); }
        catch { names = Array.Empty<string>(); readable = false; }   // コピー途中などで読めないときは、読み込み側のエラーで知らせる
        forFile = readable ? key : "";
        notice = null;
        var (selected, missing) = SheetChoice.Pick(names, wanted, box.SelectedItem as string);
        if (names.Count > 0) { wanted = null; if (missing != null) notice = $"プリセットのシート「{missing}」が見つからないため、別のシートで読み込んでいます"; }
        _updatingUi = true;
        try
        {
            box.Items.Clear();
            foreach (var n in names) box.Items.Add(n);
            box.Enabled = names.Count > 0;
            box.SelectedItem = selected;
        }
        finally { _updatingUi = false; }
    }

    /// <summary>プリセットで指定されたシートを選ぶ。一覧に無いときはそのシート名を返す（黙って別のシートで照合しないよう、呼び出し側で知らせる）。</summary>
    private string? ApplySheet(ComboBox box, string? wanted, ref string? pending)
    {
        var names = box.Items.Cast<string>().ToList();
        if (names.Count == 0) { pending = string.IsNullOrEmpty(wanted) ? null : wanted; return null; }   // ファイルを選んだときに選ぶ
        pending = null;
        // プリセットにシートの指定が無い（先頭）ときは、いま選んでいるシートに関わらず先頭に戻す
        var (selected, missing) = SheetChoice.Pick(names, string.IsNullOrEmpty(wanted) ? names[0] : wanted, box.SelectedItem as string);
        _updatingUi = true;
        try { if (selected != null) box.SelectedItem = selected; }
        finally { _updatingUi = false; }
        return missing;
    }

    private void TryLoad()
    {
        RefreshSheets(_pathA.Text, _sheetA, ref _sheetsForA, ref _wantedSheetA, ref _noticeA);
        RefreshSheets(_pathB.Text, _sheetB, ref _sheetsForB, ref _wantedSheetB, ref _noticeB);
        var rowA = (int)_headerRowA.Value; var rowB = (int)_headerRowB.Value;
        var sheetA = _sheetA.SelectedItem as string; var sheetB = _sheetB.SelectedItem as string;
        try
        {
            var previousKeyB = _keyB.SelectedItem as string;
            var changedA = LoadSide(_pathA.Text, rowA, sheetA, _keyA, ref _a, ref _loadedA, out var stampA, out var hashA);
            if (changedA) { _stampA = stampA; _hashA = hashA; }
            var changedB = LoadSide(_pathB.Text, rowB, sheetB, _keyB, ref _b, ref _loadedB, out _, out var hashB);
            if (changedB) _hashB = hashB;
            if (!changedA && !changedB) return;   // 何も変わっていなければ、選んだキーも結果も、そのままにする
            _run.Enabled = false; _export.Enabled = false; _merge.Enabled = false;
            if (_a != null && _b != null)
            {
                // B のキーは、読み直したときだけ、A のキーと同じ見出しに合わせる（選び直したキーは残す）
                if (changedB && (previousKeyB == null || _keyB.SelectedItem as string != previousKeyB) || changedA && _keyB.SelectedIndex < 0)
                {
                    var i = _b.Headers.ToList().IndexOf(_a.Headers[Math.Max(0, _keyA.SelectedIndex)]);
                    if (i >= 0) _keyB.SelectedIndex = i;
                }
                _run.Enabled = true;
                _summary.Text = $"A: {_a.Rows.Count}行 / B: {_b.Rows.Count}行を読み込みました"
                    + string.Concat(new[] { _noticeA, _noticeB }.Where(n => n != null).Select(n => "　注意: " + n));
                var suggested = _presets.Suggest(_a, _b);
                if (suggested != null)
                {
                    _summary.Text += $"　前回の設定「{suggested.Name}」があります（プリセット読込）";
                }
            }
        }
        catch (Exception ex)
        {
            _run.Enabled = false;
            _summary.Text = "読み込みに失敗: " + ex.Message;
        }
    }

    /// <summary>片側のファイルを読み込む。パス・見出し行・シート・更新日時が前回と同じなら読み直さない。読み込めなかったときは、前の表を残さない。戻り値は、状態が変わったか。</summary>
    private static bool LoadSide(string text, int headerRow, string? sheet, ComboBox key, ref Table? table, ref (string Path, int HeaderRow, string? Sheet, FileStamp? Stamp)? loaded, out FileStamp? stamp, out string? hash)
    {
        var path = FormKit.Clean(text);
        stamp = null; hash = null;
        if (path.Length == 0 || !File.Exists(path))
        {
            var had = table != null;
            table = null; loaded = null; key.Items.Clear();   // 欄と違う表で照合してしまわないよう、前の表は捨てる
            return had;
        }
        stamp = FileStamp.Of(path);
        var sig = (Path.GetFullPath(path), headerRow, sheet, stamp);
        if (table != null && loaded == sig) return false;
        hash = FileStamp.ContentHash(path);   // 読み込む前に取る（読み込み中に書き換えられても、記録は古い中身のままなので、次の照合の前に気づける）
        var previousKey = key.SelectedItem as string;
        table = null; loaded = null;   // 読み込みに失敗したときに、前の表が残らないようにする
        table = TableLoader.Load(path, new LoadOptions { HeaderRow = headerRow, SheetName = sheet });
        loaded = sig;
        key.Items.Clear();
        foreach (var h in table.Headers) key.Items.Add(h);
        // 選んでいたキー列は、同じ見出しがあれば保つ（無ければ先頭）
        var keep = previousKey != null ? key.Items.IndexOf(previousKey) : -1;
        if (key.Items.Count > 0) key.SelectedIndex = keep >= 0 ? keep : 0;
        return true;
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
            // プリセット由来の比較列（見出し名で解決）。無い列は、黙って読み飛ばさず、列名を示して止める
            var missing = new List<string>();
            foreach (var p in _presetPairs)
            {
                var ia = a.IndexOf(p.ColumnA); var ib = b.IndexOf(p.ColumnB);
                if (ia < 0) missing.Add($"A に「{p.ColumnA}」");
                if (ib < 0) missing.Add($"B に「{p.ColumnB}」");
                if (ia < 0 || ib < 0) continue;
                cfg.Pairs.Add(new ColumnPair
                {
                    ColA = ia, ColB = ib, Name = p.Name, Method = p.Method, AbsTolerance = p.AbsTolerance,
                    RelTolerancePercent = p.RelTolerancePercent, DayTolerance = p.DayTolerance,
                    SkipIfAEmpty = p.SkipIfAEmpty, Normalize = p.Normalize.Clone(),
                });
            }
            if (missing.Count > 0)
                throw new InvalidOperationException($"プリセット「{_presetName}」の比較列が、選んだファイルにありません: {string.Join("、", missing)}。ファイルの見出し行を確かめるか、「プリセット解除」を押してください。");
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
        var singles = new Dictionary<string, Form>();
        // single が true の画面は、開いていれば新しく作らず前面に出す（履歴を複数開くと、確認記録の編集が互いに反映されない）
        ToolStripMenuItem Tool(string label, Func<Form> make, bool single = false)
        {
            var m = new ToolStripMenuItem(label);
            m.Click += (_, _) =>
            {
                if (single && singles.TryGetValue(label, out var open) && !open.IsDisposed)
                {
                    if (open.WindowState == FormWindowState.Minimized) open.WindowState = FormWindowState.Normal;
                    open.Activate();
                    return;
                }
                var form = make();
                if (single) { singles[label] = form; form.FormClosed += (_, _) => singles.Remove(label); }
                form.Show(this);
            };
            return m;
        }
        var tools = new ToolStripMenuItem("ツール(&T)");
        tools.DropDownItems.AddRange(new ToolStripItem[]
        {
            Tool("文書比較(&D)…", () => new DocCompareForm()),
            Tool("フォルダ比較(&F)…", () => new FolderCompareForm()),
            Tool("数式比較(&M)…", () => new FormulaCompareForm()),
            Tool("履歴(&H)…", () => new HistoryForm(HistoryPath), single: true),
            new ToolStripSeparator(),
            Tool("単体チェック(&C)…", () => new CheckForm()),
            Tool("3表以上の照合(&3)…", () => new MultiMatchForm()),
            new ToolStripSeparator(),
            Tool("自動実行・フォルダ監視(&A)…", () => new AutomationForm(), single: true),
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
        // 更新日時も大きさも同じまま中身だけ書き換えられたファイルは、日時では変わりが分からない。中身が変わっていれば、読み込み済みの記録を捨てて読み直す
        if (_a != null && _hashA != null && FileStamp.ContentHash(FormKit.Clean(_pathA.Text)) != _hashA) _loadedA = null;
        if (_b != null && _hashB != null && FileStamp.ContentHash(FormKit.Clean(_pathB.Text)) != _hashB) _loadedB = null;
        TryLoad();   // 照合の前に、ファイルが変わっていれば読み直す（A を直したあとの「もう一度照合」で古い内容を使わない）
        if (_a == null || _b == null) return;
        _cts?.Cancel();
        var mine = _cts = new CancellationTokenSource();   // この回の取り消し用。前の回の後始末が、この回の表示を壊さないよう、この回かどうかを見分けに使う
        var a = _a; var b = _b; var stampA = _stampA; var hashA = _hashA;
        MatchConfig cfg;
        try { cfg = BuildConfig(a, b); }
        catch (Exception ex) { _summary.Text = "設定エラー: " + ex.Message; return; }
        if (cfg.Pairs.Count == 0)
        {
            // 比較する列が1つも無いと、値が違っても全件「一致」になってしまうため、実行しない
            _summary.Text = "比較する列がありません。A と B に同じ見出しの列（キー列以外）が無いため、照合しても全件一致になってしまいます。見出し行を確かめるか、比較列を持つプリセットを読み込んでください。";
            return;
        }
        _run.Enabled = false;
        _summary.Text = "照合中...";
        // 進み具合の表示とキャンセル。最初の報告が来るまでは、動いていることだけを示す
        _progress.Style = ProgressBarStyle.Marquee; _progress.Value = 0; _progress.Visible = true;
        _cancelRun.Enabled = true; _cancelRun.Visible = true;
        var shown = false;
        var progress = new Progress<int>(pct =>
        {
            if (IsDisposed) return;
            if (!shown) { _progress.Style = ProgressBarStyle.Continuous; shown = true; }
            _progress.Value = Math.Clamp(pct, 0, 100);
        });
        try
        {
            var ct = mine.Token;
            var res = await Task.Run(() => TableMatcher.Match(a, b, cfg, ct, progress), ct);
            if (IsDisposed || !ReferenceEquals(_cts, mine)) return;   // 待っている間に別の回が始まっていたら、この回の結果は使わない
            _progress.Visible = false; _cancelRun.Visible = false;   // 照合は終わった。履歴の保存は、取り消しの対象にしない
            // 入力途中のメモが、新しい結果の別のキーに書かれないよう、先に編集を取り消し、確認記録との結びつきを外す
            _grid.CancelEdit(); _reviews = null;
            _view = Array.Empty<int>();   // 新しい結果に変わる間、古い行の対応で新しい結果を引かない
            _result = res;
            _cfg = cfg; _ranA = a; _ranB = b; _ranStampA = stampA; _ranHashA = hashA;
            SetReviewColumns(false);
            ApplyView();
            _summary.Text = $"比較列 {cfg.Pairs.Count} 列 / 一致 {_result.Count(Verdict.Match)} / 相違 {_result.Count(Verdict.Diff)} / Aのみ {_result.Count(Verdict.AOnly)} / Bのみ {_result.Count(Verdict.BOnly)} / 要確認 {_result.Count(Verdict.NeedsReview)}";
            _export.Enabled = true;
            _merge.Enabled = true;
            await SaveHistoryAsync(a, b, cfg, _result);
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed && ReferenceEquals(_cts, mine)) _summary.Text = "照合をキャンセルしました。前の結果（あれば）はそのまま残っています。";
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_cts, mine)) _summary.Text = "照合に失敗: " + ex.Message;
        }
        finally
        {
            // 別の回が始まっていれば、その回の進み具合・キャンセルの表示を触らない
            if (!IsDisposed && ReferenceEquals(_cts, mine)) { _run.Enabled = true; _progress.Visible = false; _cancelRun.Visible = false; }
        }
    }

    private void SetReviewColumns(bool editable)
    {
        _grid.Columns["rv"]!.ReadOnly = !editable;
        _grid.Columns["memo"]!.ReadOnly = !editable;
    }

    /// <summary>結果を履歴に保存し、確認済み・メモを付けられるようにする。保存できなくても照合結果の表示と出力は使える。</summary>
    private async Task SaveHistoryAsync(Table a, Table b, MatchConfig cfg, MatchResult res)
    {
        if (!_update.Settings.SaveHistory) return;
        try
        {
            var at = DateTime.Now;
            var name = _presetName.Length > 0 ? _presetName : "（プリセットなし）";
            // SQLite の接続は複数のスレッドで同時に使えないため、保存用に別の接続を開く（確認記録の読み書きは画面側の接続で行う）
            var path = HistoryPath;
            var id = await Task.Run(() => { using var writer = new HistoryStore(path); return writer.SaveRun(name, at, a, b, cfg, res); });
            if (IsDisposed || !ReferenceEquals(res, _result)) return;   // 保存中に別の結果へ変わったら、確認記録を結びつけない
            _history ??= new HistoryStore(path);
            _reviews = new RunReviews(_history, id);
            SetReviewColumns(true);
            if (_viewFilter.SelectedIndex == (int)ResultFilterKind.UncheckedNotMatch) ApplyView(); else _grid.Invalidate();   // 「未確認」は確認記録を結びつけてから絞り直す
        }
        catch (Exception ex)
        {
            if (!IsDisposed) _summary.Text += $"　（履歴に保存できませんでした: {ex.Message}）";
        }
    }

    private async Task PurgeHistoryAsync()
    {
        var days = _update.Settings.HistoryRetentionDays;
        if (days <= 0 || !File.Exists(HistoryPath)) return;
        try
        {
            await Task.Run(() => { using var s = new HistoryStore(HistoryPath); s.PurgeOlderThan(DateTime.Now.AddDays(-days)); });
        }
        catch { /* 他のTallyが履歴を使用中などは、次回の起動時に整理する */ }
    }

    private void OpenMerge()
    {
        if (_ranA == null || _ranB == null || _cfg == null || _result == null) return;
        var selected = _grid.SelectedRows.Cast<DataGridViewRow>().Select(r => Src(r.Index)).Where(i => i >= 0).ToHashSet();   // 絞り込み中は、画面の行番号を結果の行番号へ直す
        using var dlg = new MergeForm(_ranA, _ranB, _cfg, _result, selected, () =>
            FileStamp.StaleReason(_ranA.SourcePath, _ranStampA, _ranHashA));
        dlg.ShowDialog(this);
    }

    /// <summary>画面の行番号を、結果（_result.Rows）の行番号へ直す。範囲外は -1。</summary>
    private int Src(int gridRow) => _result != null && gridRow >= 0 && gridRow < _view.Length && _view[gridRow] < _result.Rows.Count ? _view[gridRow] : -1;

    /// <summary>「表示」と「検索」の条件で、一覧に出す行を絞り直す。結果そのものと出力は変えない（Excel 出力は全件）。</summary>
    private void ApplyView()
    {
        _grid.CancelEdit();
        if (_result == null) { _view = Array.Empty<int>(); _grid.RowCount = 0; return; }
        var rv = _reviews;
        _view = ResultFilter.Apply(_result, _cfg, (ResultFilterKind)Math.Max(0, _viewFilter.SelectedIndex), _viewSearch.Text, rv == null ? null : rv.IsChecked);
        _grid.RowCount = 0; _grid.RowCount = _view.Length; _grid.Invalidate();
        ShowDetail();
    }

    /// <summary>前（-1）／次（1）の、一致以外の行へ移る（F7／F8）。端では動かない。</summary>
    private void MoveDiff(int dir)
    {
        if (_result == null || _view.Length == 0) return;
        var i = ResultFilter.NextDifference(_view, _result, _grid.CurrentRow?.Index ?? -1, dir);
        if (i < 0) { System.Media.SystemSounds.Beep.Play(); return; }
        _grid.ClearSelection();
        _grid.CurrentCell = _grid.Rows[i].Cells[0];
        _grid.Rows[i].Selected = true;
        if (!_grid.Rows[i].Displayed) _grid.FirstDisplayedScrollingRowIndex = Math.Max(0, i - 3);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.F7) { MoveDiff(-1); return true; }
        if (keyData == Keys.F8) { MoveDiff(1); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void GridCellValuePushed(object? sender, DataGridViewCellValueEventArgs e)
    {
        if (_reviews == null || _result == null || Src(e.RowIndex) is var src && src < 0) return;
        var key = _result.Rows[Src(e.RowIndex)].Key;
        try
        {
            if (e.ColumnIndex == 3) _reviews.SetChecked(key, e.Value is true);
            else if (e.ColumnIndex == 4) _reviews.SetMemo(key, e.Value?.ToString() ?? "");
        }
        catch (Exception ex) { _summary.Text = "確認記録を保存できませんでした: " + ex.Message; }
        _grid.Invalidate();   // 同じキーの行は確認記録を共有するので、全体を描き直す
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
            var optA = new LoadOptions { HeaderRow = (int)_headerRowA.Value, SheetName = SheetChoice.ForPreset(_sheetA.Items.Cast<string>().ToList(), _sheetA.SelectedItem as string) };
            var optB = new LoadOptions { HeaderRow = (int)_headerRowB.Value, SheetName = SheetChoice.ForPreset(_sheetB.Items.Cast<string>().ToList(), _sheetB.SelectedItem as string) };
            var preset = Preset.FromConfig(name, _a, _b, cfg, optA, optB);
            _presets.Save(preset); _presetName = name;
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
            // 見出し行とシートはプリセットのとおりに戻して、読み直してからキー列を選ぶ（A・B で別々の指定を保つ）
            _updatingUi = true;
            try { _headerRowA.Value = Math.Clamp(p.HeaderRowA, 1, 1000); _headerRowB.Value = Math.Clamp(p.HeaderRowB, 1, 1000); }
            finally { _updatingUi = false; }
            RefreshSheets(_pathA.Text, _sheetA, ref _sheetsForA, ref _wantedSheetA, ref _noticeA);
            RefreshSheets(_pathB.Text, _sheetB, ref _sheetsForB, ref _wantedSheetB, ref _noticeB);
            // ファイルをまだ選んでいないときは、選んだときにこのシートを選ぶ（黙って先頭のシートに戻さない）
            var missing = new[] { ApplySheet(_sheetA, p.SheetA, ref _wantedSheetA), ApplySheet(_sheetB, p.SheetB, ref _wantedSheetB) }.Where(m => m != null).ToList();
            _noticeA = missing.Contains(p.SheetA) ? $"プリセットのシート「{p.SheetA}」が見つからないため、別のシートで読み込んでいます" : null;
            _noticeB = missing.Contains(p.SheetB) && p.SheetB != p.SheetA ? $"プリセットのシート「{p.SheetB}」が見つからないため、別のシートで読み込んでいます" : null;
            TryLoad();
            _presetPairs = p.Pairs; _presetName = p.Name; _clearPreset.Enabled = true;
            _mode.SelectedIndex = Math.Max(0, _mode.Items.Cast<ModeItem>().ToList().FindIndex(m => m.Mode == p.KeyMode));
            if (p.KeyA.Count > 0) { SelectHeader(_keyA, p.KeyA[0].Column); _stepsA.Text = KeyStepParser.Format(p.KeyA[0].Steps); }
            if (p.KeyB.Count > 0) { SelectHeader(_keyB, p.KeyB[0].Column); _stepsB.Text = KeyStepParser.Format(p.KeyB[0].Steps); }
            _summary.Text = $"プリセット「{p.Name}」を読み込みました"
                + (missing.Count > 0 ? $"　注意: プリセットのシート「{string.Join("」「", missing)}」が見つからないため、別のシートで読み込んでいます" : "");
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

    private async void Export()
    {
        if (_ranA == null || _ranB == null || _cfg == null || _result == null) return;
        var dest = FormKit.SaveAs(this, "Excel|*.xlsx", ResultExporter.DefaultFileName(_ranA.Name, _ranB.Name, DateTime.Now), new[] { _ranA.SourcePath, _ranB.SourcePath });
        if (dest == null) return;
        var a = _ranA; var b = _ranB; var cfg = _cfg; var res = _result;
        _reviews?.Reload();   // 履歴の画面で付けた分も入れる
        var reviews = _reviews?.Records;   // 付けた確認済み・メモを、出力の「確認記録」シートに入れる（別スレッドから画面の記録を触らないよう、先に写す）
        _export.Enabled = false; _summary.Text = "出力中...";
        try
        {
            await Task.Run(() => ResultExporter.Export(dest, a, b, cfg, res, DateTime.Now, reviews));
            if (!IsDisposed) _summary.Text = "出力しました: " + dest;
        }
        catch (IOException ex)
        {
            if (!IsDisposed) { _summary.Text = "出力できませんでした"; FormKit.Warn(this, "出力先のファイルを書き込めません。同じ名前のファイルが Excel などで開かれていれば、閉じてからもう一度実行してください。\n\n" + ex.Message, "出力できませんでした"); }
        }
        catch (Exception ex)
        {
            if (!IsDisposed) { _summary.Text = "出力できませんでした"; FormKit.Warn(this, ex.Message, "出力できませんでした"); }
        }
        finally { if (!IsDisposed) _export.Enabled = true; }
    }

    /// <summary>選択行のA・B対比（比較列ごとにA値とB値を並べ、相違は赤字）。</summary>
    private void ShowDetail()
    {
        _detail.Rows.Clear();
        if (_ranA == null || _ranB == null || _cfg == null || _result == null) return;
        var ta = _ranA; var tb = _ranB;
        if (_grid.CurrentRow is not { } cur || Src(cur.Index) < 0) return;
        var r = _result.Rows[Src(cur.Index)];
        for (var p = 0; p < _cfg.Pairs.Count; p++)
        {
            var pair = _cfg.Pairs[p];
            var va = r.RowA is { } ia ? ta.Cell(ia, pair.ColA) : "";
            var vb = r.RowB is { } ib ? tb.Cell(ib, pair.ColB) : "";
            var idx = _detail.Rows.Add(pair.Name, va, vb);
            if (r.DiffPairs.Contains(p)) _detail.Rows[idx].DefaultCellStyle.ForeColor = Color.Red;
        }
    }

    private void GridCellValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
    {
        if (_result == null || _cfg == null || Src(e.RowIndex) < 0) return;
        var r = _result.Rows[Src(e.RowIndex)];
        e.Value = e.ColumnIndex switch
        {
            0 => ResultExporter.VerdictLabel(r.Verdict),
            1 => r.Key,
            2 => r.Verdict == Verdict.NeedsReview ? r.Reason : string.Join("、", r.DiffPairs.Select(p => _cfg.Pairs[p].Name)),
            3 => _reviews?.IsChecked(r.Key) ?? false,
            _ => _reviews?.Memo(r.Key) ?? "",
        };
    }

    private void GridCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (_result == null || Src(e.RowIndex) < 0) return;
        e.CellStyle!.BackColor = _result.Rows[Src(e.RowIndex)].Verdict switch
        {
            Verdict.Diff => Color.FromArgb(0xFF, 0xF2, 0xA8),
            Verdict.AOnly => Color.FromArgb(0xBD, 0xD7, 0xEE),
            Verdict.BOnly => Color.FromArgb(0xF8, 0xCB, 0xAD),
            Verdict.NeedsReview => Color.FromArgb(0xD9, 0xC3, 0xEC),
            _ => Color.White,
        };
    }
}
