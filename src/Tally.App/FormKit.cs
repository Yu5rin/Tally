namespace Tally.App;

/// <summary>各画面で共通に使う小さな部品（ファイルのドロップ・参照ボタン・保存先の確認）。</summary>
internal static class FormKit
{
    public static string Clean(string s) => s.Trim().Trim('"');

    public static void EnableDrop(TextBox tb)
    {
        tb.AllowDrop = true;
        tb.DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
        tb.DragDrop += (s, e) => { if (e.Data?.GetData(DataFormats.FileDrop) is string[] f && f.Length > 0) ((TextBox)s!).Text = f[0]; };
    }

    public static Button BrowseButton(TextBox target, string filter, bool folder = false)
    {
        var b = new Button { Text = "参照…", AutoSize = true };
        b.Click += (_, _) =>
        {
            if (folder)
            {
                using var d = new FolderBrowserDialog { SelectedPath = Directory.Exists(Clean(target.Text)) ? Clean(target.Text) : "" };
                if (d.ShowDialog() == DialogResult.OK) target.Text = d.SelectedPath;
            }
            else
            {
                using var d = new OpenFileDialog { Filter = filter };
                if (d.ShowDialog() == DialogResult.OK) target.Text = d.FileName;
            }
        };
        return b;
    }

    /// <summary>「ラベル・入力欄・参照ボタン」の行を縦に並べたパネル。</summary>
    public static TableLayoutPanel PathPanel(params (string Label, TextBox Box, Button Browse)[] rows)
    {
        var p = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(4) };
        p.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        p.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        foreach (var (label, box, browse) in rows)
        {
            box.Dock = DockStyle.Fill;
            p.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left });
            p.Controls.Add(box);
            p.Controls.Add(browse);
        }
        return p;
    }

    public static void SetIcon(Form f)
    {
        try { f.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { /* アイコン取得に失敗しても動作に影響しない */ }
    }

    /// <summary>保存先を選ばせる。元ファイル（protect）と同じ場所は上書きになるため選ばせない。</summary>
    public static string? SaveAs(IWin32Window owner, string filter, string fileName, IEnumerable<string> protect, string? initialDir = null)
    {
        var guarded = protect.Where(x => !string.IsNullOrWhiteSpace(x)).Select(Path.GetFullPath).ToList();
        while (true)
        {
            using var dlg = new SaveFileDialog { Filter = filter, FileName = fileName, OverwritePrompt = true };
            if (!string.IsNullOrEmpty(initialDir) && Directory.Exists(initialDir)) dlg.InitialDirectory = initialDir;
            if (dlg.ShowDialog(owner) != DialogResult.OK) return null;
            var full = Path.GetFullPath(dlg.FileName);
            if (!guarded.Any(g => g.Equals(full, StringComparison.OrdinalIgnoreCase))) return dlg.FileName;
            MessageBox.Show(owner, "元のファイルは上書きできません。別の名前で保存してください。", "保存先の確認", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    public static void Warn(IWin32Window owner, string message, string title = "確認してください") =>
        MessageBox.Show(owner, message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);

    /// <summary>出力が終わったあと、ファイルを開くか尋ねる。</summary>
    public static void OfferOpen(IWin32Window owner, string path)
    {
        if (MessageBox.Show(owner, "出力しました。ファイルを開きますか？\n" + path, "出力完了", MessageBoxButtons.YesNo) == DialogResult.Yes)
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
    }
}
