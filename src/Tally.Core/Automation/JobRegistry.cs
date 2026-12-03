using System.Text;
using System.Text.RegularExpressions;

namespace Tally.Core.Automation;

public sealed record JobEntry(string FilePath, FolderJobConfig Config);

/// <summary>登録したジョブの置き場（1ジョブ=1つのJSON）。画面・常駐の監視・コマンドラインが同じ形式を読み書きする。</summary>
public sealed class JobRegistry
{
    public string Directory { get; }

    public JobRegistry(string directory) { Directory = directory; }

    /// <summary>実行ログの既定の置き場。コマンドライン（/job）も、ジョブのJSONと同じフォルダのこのファイルを使う。</summary>
    public string LogPath => Path.Combine(Directory, "tally-log.tsv");

    private static string SafeName(string name) =>
        Regex.Replace(name.Trim(), @"[\\/:*?""<>|\x00-\x1F]+", "_").TrimEnd('.', ' ');

    public string FilePathFor(string name) => Path.Combine(Directory, SafeName(name) + ".json");

    /// <summary>登録済みのジョブ。読めないファイルは、理由つきで errors に返し、他のジョブには影響させない。</summary>
    public (List<JobEntry> Jobs, List<string> Errors) List()
    {
        var jobs = new List<JobEntry>(); var errors = new List<string>();
        if (!System.IO.Directory.Exists(Directory)) return (jobs, errors);
        foreach (var f in System.IO.Directory.GetFiles(Directory, "*.json").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var c = FolderJobConfig.Load(f);
                if (string.IsNullOrWhiteSpace(c.Name)) c.Name = Path.GetFileNameWithoutExtension(f);
                jobs.Add(new JobEntry(f, c));
            }
            catch (Exception ex) { errors.Add($"{Path.GetFileName(f)}: {ex.Message}"); }
        }
        return (jobs, errors);
    }

    /// <summary>設定の不備。空なら保存・実行できる。</summary>
    public static List<string> Validate(FolderJobConfig c)
    {
        var e = new List<string>();
        if (string.IsNullOrWhiteSpace(c.Name) || SafeName(c.Name).Length == 0) e.Add("ジョブ名を入力してください。");
        else if (c.Name.Trim().Length > 60) e.Add("ジョブ名は60文字以内にしてください。");
        if (string.IsNullOrWhiteSpace(c.WatchFolder)) e.Add("監視フォルダを指定してください。");
        if (string.IsNullOrWhiteSpace(c.PresetName)) e.Add("プリセットを指定してください。");
        if (string.IsNullOrWhiteSpace(c.PatternA) || string.IsNullOrWhiteSpace(c.PatternB)) e.Add("AとBのファイル名パターンを指定してください。");
        else if (!c.PatternA.Contains('*') || !c.PatternB.Contains('*')) e.Add("ファイル名パターンには「*」を含めてください（例: 実績_*.xlsx）。*の部分が同じファイル同士を組にします。");
        if (c.WarnAtCount < 0) e.Add("警告にする件数は0以上にしてください。");
        if (e.Count > 0) return e;
        if (!string.IsNullOrEmpty(c.ProcessedFolder) && SameDir(c.ProcessedFolder, c.WatchFolder)) e.Add("処理済みフォルダが監視フォルダと同じです。別のフォルダを指定してください。");
        // 出力先が監視フォルダのままだと、結果のファイルが入力と見なされて再処理され続けるおそれがある
        var outDir = string.IsNullOrEmpty(c.OutputFolder) ? c.WatchFolder : c.OutputFolder;
        if (SameDir(outDir, c.WatchFolder))
        {
            const string sample = "照合結果_result_20000101_000000.xlsx";
            foreach (var p in new[] { c.PatternA, c.PatternB })
                if (new Regex("^" + Regex.Escape(p).Replace("\\*", "(.*)") + "$", RegexOptions.IgnoreCase).IsMatch(sample))
                    e.Add("出力先が監視フォルダのままで、出力ファイル名（照合結果_…）が入力のパターンに当てはまります。出力フォルダを別にするか、パターンを絞ってください。");
        }
        return e.Distinct().ToList();
    }

    private static bool SameDir(string x, string y) =>
        Path.GetFullPath(x).TrimEnd('/', '\\').Equals(Path.GetFullPath(y).TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>保存する。previousName は編集中の既存ジョブの名前（新規なら null で、同名があれば拒否する）。同じファイル名（記号を置き換えると同じになる別名を含む）の別ジョブがあれば拒否する。途中で止まっても壊れたJSONを残さないよう、書き終えてから置き換える。</summary>
    public string Save(FolderJobConfig cfg, string? previousName = null)
    {
        var errors = Validate(cfg);
        if (errors.Count > 0) throw new InvalidOperationException(string.Join("\n", errors));
        cfg.Name = cfg.Name.Trim();
        var path = FilePathFor(cfg.Name);
        var (jobs, _) = List();
        var clash = jobs.FirstOrDefault(j => j.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (clash != null && (previousName == null || !string.Equals(clash.Config.Name, previousName, StringComparison.Ordinal)))
            throw new InvalidOperationException($"同じ名前（または記号を置き換えると同じになる名前）のジョブ「{clash.Config.Name}」があります。");
        System.IO.Directory.CreateDirectory(Directory);
        WriteAtomic(cfg, path);
        // 名前を変えて保存した場合は、古い名前のファイルを消す
        if (!string.IsNullOrEmpty(previousName) && !string.Equals(previousName, cfg.Name, StringComparison.Ordinal))
        {
            var old = FilePathFor(previousName);
            if (!old.Equals(path, StringComparison.OrdinalIgnoreCase) && File.Exists(old)) File.Delete(old);
        }
        return path;
    }

    private static void WriteAtomic(FolderJobConfig cfg, string path)
    {
        var tmp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try { cfg.Save(tmp); File.Move(tmp, path, overwrite: true); }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    public void Delete(string name)
    {
        var p = FilePathFor(name);
        if (File.Exists(p)) File.Delete(p);
    }

    public void SetEnabled(string name, bool enabled)
    {
        var p = FilePathFor(name);
        var c = FolderJobConfig.Load(p);
        c.Enabled = enabled;
        WriteAtomic(c, p);   // 有効・無効の切り替えだけなので、他の設定の検証はしない
    }
}
