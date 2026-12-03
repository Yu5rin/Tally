using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Tally.Core.Automation;

/// <summary>フォルダ監視ジョブの設定。AパターンとBパターンの「*」部分が同じファイル同士を組にする。</summary>
public sealed class FolderJobConfig
{
    public string Name { get; set; } = "";
    public string WatchFolder { get; set; } = "";
    public string PatternA { get; set; } = "A_*.xlsx";
    public string PatternB { get; set; } = "B_*.xlsx";
    public string PresetName { get; set; } = "";
    public string OutputFolder { get; set; } = "";
    /// <summary>処理済みの入力ファイルの移動先。空なら移動せず、処理した組をログ横の「.processed」ファイルに記録して再処理しない。</summary>
    public string ProcessedFolder { get; set; } = "";
    /// <summary>無効にしたジョブは、常駐の監視・スケジュール実行（tally-cli /job）で処理しない（/force を付けると実行する）。画面の「今すぐ実行」は実行する。</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>完了通知を出す条件。</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public NotifyMode Notify { get; set; } = NotifyMode.Always;
    /// <summary>相違・Aのみ・Bのみ・要確認の合計がこの件数以上なら「警告」として通知する（0 なら使わない）。</summary>
    public int WarnAtCount { get; set; }

    public static FolderJobConfig Load(string path) =>
        JsonSerializer.Deserialize<FolderJobConfig>(File.ReadAllText(path, Encoding.UTF8)) ?? throw new InvalidDataException("ジョブ設定を読めません: " + path);

    public void Save(string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), Encoding.UTF8);
}

/// <summary>完了通知を出す条件。</summary>
public enum NotifyMode
{
    /// <summary>毎回通知する。</summary>
    Always,
    /// <summary>差異・エラーがあったときだけ通知する（全件一致なら通知しない）。</summary>
    OnlyIssues,
    /// <summary>通知しない。</summary>
    Never,
}

/// <summary>別のプロセス（常駐の監視とスケジュール実行など）が同じジョブを処理中のため、今回は見送ったことを表す。</summary>
public sealed class JobBusyException : IOException
{
    public JobBusyException(string jobName) : base($"ジョブ「{jobName}」は別のプロセスが処理中のため、今回は見送りました。") { }
}

public sealed record FolderJobEntry(string Key, string FileA, string FileB, JobResult Result);

/// <summary>監視フォルダにそろった組を照合し、結果を出力、入力を移動し、実行ログに残す。</summary>
public static class FolderJobRunner
{
    public static List<(string Key, string A, string B)> FindPairs(FolderJobConfig cfg)
    {
        if (!Directory.Exists(cfg.WatchFolder)) return new();
        var ra = ToRegex(cfg.PatternA); var rb = ToRegex(cfg.PatternB);
        var bs = new Dictionary<string, string>();
        foreach (var f in Directory.GetFiles(cfg.WatchFolder))
        {
            var m = rb.Match(Path.GetFileName(f));
            if (m.Success && !IsBusy(f)) bs[m.Groups[1].Value] = f;
        }
        var list = new List<(string, string, string)>();
        foreach (var f in Directory.GetFiles(cfg.WatchFolder).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var m = ra.Match(Path.GetFileName(f));
            if (m.Success && bs.TryGetValue(m.Groups[1].Value, out var b) && !IsBusy(f)) list.Add((m.Groups[1].Value, f, b));
        }
        return list;
    }

    public static List<FolderJobEntry> ProcessOnce(FolderJobConfig cfg, string presetsDir, string logPath, DateTime? now = null)
    {
        var t = now ?? DateTime.Now;
        var done = new List<FolderJobEntry>();
        // 常駐の監視とスケジュール実行が重なっても、同じ組を二重に処理しない
        using var gate = JobLock.TryAcquire(cfg) ?? throw new JobBusyException(cfg.Name);
        if (!string.IsNullOrEmpty(cfg.ProcessedFolder) && SameDir(cfg.ProcessedFolder, cfg.WatchFolder))
            throw new InvalidOperationException("処理済みフォルダが監視フォルダと同じです。別のフォルダを指定してください。");
        // 移動しない設定でも二重処理しないよう、処理した組の署名（名前・サイズ・更新日時）を記録する
        var statePath = logPath + ".processed";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(logPath))!);
        var seen = File.Exists(statePath) ? SharedFile.ReadAllLines(statePath).ToHashSet() : new HashSet<string>();
        foreach (var (key, a, b) in FindPairs(cfg))
        {
            var sig = Signature(a, b);
            if (seen.Contains(sig)) continue;
            var outName = $"照合結果_{(string.IsNullOrEmpty(key) ? "result" : Sanitize(key))}_{t:yyyyMMdd_HHmmss}.xlsx";
            var outPath = Path.Combine(string.IsNullOrEmpty(cfg.OutputFolder) ? cfg.WatchFolder : cfg.OutputFolder, outName);
            var r = JobRunner.Run(presetsDir, cfg.PresetName, a, b, outPath, t);
            var message = r.Message;
            // エラー時は入力を動かさない（直して再実行できるように）。成功・差異ありは移動する。
            if (r.ExitCode != JobRunner.ExitError && !string.IsNullOrEmpty(cfg.ProcessedFolder))
            {
                try { Directory.CreateDirectory(cfg.ProcessedFolder); Move(a, cfg.ProcessedFolder); Move(b, cfg.ProcessedFolder); }
                catch (Exception ex) { message += $"（入力の移動に失敗: {ex.Message}）"; }
            }
            if (r.ExitCode != JobRunner.ExitError) SharedFile.AppendLine(statePath, sig);
            var entry = new FolderJobEntry(key, a, b, r with { Message = message });
            done.Add(entry);
            AppendLog(logPath, cfg.Name, entry, t);
        }
        return done;
    }

    private static string Signature(string a, string b)
    {
        string One(string f) { var i = new FileInfo(f); return $"{i.FullName}|{i.Length}|{i.LastWriteTimeUtc.Ticks}"; }
        return One(a) + "||" + One(b);
    }

    private static bool SameDir(string x, string y) =>
        Path.GetFullPath(x).TrimEnd('/', '\\').Equals(Path.GetFullPath(y).TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase);

    private static void AppendLog(string logPath, string job, FolderJobEntry e, DateTime t)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(logPath))!);
        var status = e.Result.ExitCode switch { 0 => "一致", 1 => "差異あり", _ => "エラー" };
        // 項目の区切り（タブ）や行の区切りがメッセージに入っても、1件1行の形が崩れないようにする
        static string F(string x) => Regex.Replace(x ?? "", @"[\t\r\n]+", " ");
        SharedFile.AppendLine(logPath, $"{t:yyyy-MM-dd HH:mm:ss}\t{F(job)}\t{status}\t{F(Path.GetFileName(e.FileA))}\t{F(Path.GetFileName(e.FileB))}\t{F(e.Result.Message)}");
    }

    private static void Move(string file, string folder)
    {
        var dest = Path.Combine(folder, Path.GetFileName(file));
        for (var i = 1; File.Exists(dest); i++)
            dest = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(file)}_{i}{Path.GetExtension(file)}");
        File.Move(file, dest);
    }

    /// <summary>コピー途中や他アプリが書き込み中のファイルは対象にしない。</summary>
    private static bool IsBusy(string f)
    {
        try { using var _ = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read); return false; }
        catch (IOException) { return true; }
    }

    private static Regex ToRegex(string pattern) =>
        new("^" + Regex.Escape(pattern).Replace("\\*", "(.*)") + "$", RegexOptions.IgnoreCase);

    private static string Sanitize(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
}

/// <summary>全ジョブで共有する実行ログと処理済み記録の読み書き。別のプロセス（常駐・スケジュール実行）が同時に追記しても失敗しないよう、共有して開き、一時的な共有違反は少し待って繰り返す。</summary>
public static class SharedFile
{
    public static string[] ReadAllLines(string path)
    {
        for (var i = 0; ; i++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs, Encoding.UTF8);
                return sr.ReadToEnd().Split('\n').Select(x => x.TrimEnd('\r')).Where(x => x.Length > 0).ToArray();
            }
            catch (IOException) when (i < 5) { Thread.Sleep(100); }
        }
    }

    public static void AppendLine(string path, string line)
    {
        for (var i = 0; ; i++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                var bytes = new UTF8Encoding(fs.Length == 0).GetPreamble().Concat(Encoding.UTF8.GetBytes(line + "\r\n")).ToArray();
                fs.Write(bytes, 0, bytes.Length);   // 1回の書き込みにして、行の途中で他のプロセスの行が混ざらないようにする
                return;
            }
            catch (IOException) when (i < 5) { Thread.Sleep(100); }
        }
    }
}
