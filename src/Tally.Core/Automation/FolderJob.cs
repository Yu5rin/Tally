using System.Text;
using System.Text.Json;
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
    /// <summary>処理済みの入力ファイルの移動先。空なら移動せず、同じ組を再処理しないよう記録だけ残す。</summary>
    public string ProcessedFolder { get; set; } = "";

    public static FolderJobConfig Load(string path) =>
        JsonSerializer.Deserialize<FolderJobConfig>(File.ReadAllText(path, Encoding.UTF8)) ?? throw new InvalidDataException("ジョブ設定を読めません: " + path);

    public void Save(string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), Encoding.UTF8);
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
        foreach (var (key, a, b) in FindPairs(cfg))
        {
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
            var entry = new FolderJobEntry(key, a, b, r with { Message = message });
            done.Add(entry);
            AppendLog(logPath, cfg.Name, entry, t);
        }
        return done;
    }

    private static void AppendLog(string logPath, string job, FolderJobEntry e, DateTime t)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(logPath))!);
        var status = e.Result.ExitCode switch { 0 => "一致", 1 => "差異あり", _ => "エラー" };
        File.AppendAllText(logPath, $"{t:yyyy-MM-dd HH:mm:ss}\t{job}\t{status}\t{Path.GetFileName(e.FileA)}\t{Path.GetFileName(e.FileB)}\t{e.Result.Message}\r\n", Encoding.UTF8);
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
