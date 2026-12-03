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

    /// <summary>エラーになった組を、続けて失敗するたびに空ける待ち時間。最後の値を超えたら、その間隔のまま繰り返す。</summary>
    public static readonly TimeSpan[] RetryDelays = { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2), TimeSpan.FromHours(6) };

    /// <summary>実行ログがこの大きさを超えたら、古い分を「.1」へ移して新しいログを始める（「.1」は1つだけ持つ）。</summary>
    public const long LogRotateBytes = 2 * 1024 * 1024;

    /// <param name="bypassBackoff">true のとき、エラーの組の待ち時間を無視して再試行する（画面の「今すぐ実行」など、利用者の操作）。</param>
    public static List<FolderJobEntry> ProcessOnce(FolderJobConfig cfg, string presetsDir, string logPath, DateTime? now = null, bool bypassBackoff = false) =>
        ProcessOnce(cfg, presetsDir, logPath, now, bypassBackoff, out _);

    /// <summary>いま監視フォルダにある組の見込み。何も書き換えない（画面の表示用）。</summary>
    /// <param name="Ready">次の確認で処理される組の数。</param>
    /// <param name="Done">すでに処理した組の数（移動しない設定で、フォルダに残っているもの）。</param>
    /// <param name="Waiting">エラーが続き、待ち時間のため見送る組の数。</param>
    /// <param name="NextTry">待っている組のうち、いちばん早い再試行の時刻。</param>
    /// <param name="Keys">処理される組のキー（先頭から。長いときは切る）。</param>
    public sealed record PairPreview(int Ready, int Done, int Waiting, DateTime? NextTry, IReadOnlyList<string> Keys, bool FolderMissing);

    public static PairPreview Preview(FolderJobConfig cfg, string logPath, DateTime? now = null)
    {
        var t = now ?? DateTime.Now;
        if (!Directory.Exists(cfg.WatchFolder)) return new PairPreview(0, 0, 0, null, Array.Empty<string>(), true);
        var statePath = logPath + ".processed";
        var seen = File.Exists(statePath) ? SharedFile.ReadAllLines(statePath).ToHashSet() : new HashSet<string>();
        var errors = ReadErrorState(ErrorStatePath(logPath, cfg.Name));
        int ready = 0, done = 0, waiting = 0; DateTime? next = null; var keys = new List<string>();
        foreach (var (key, a, b) in FindPairs(cfg))
        {
            string sig;
            try { sig = Signature(a, b); } catch (IOException) { continue; }
            if (seen.Contains(sig)) { done++; continue; }
            if (errors.TryGetValue(sig, out var st) && st.NextTry > t) { waiting++; if (next == null || st.NextTry < next) next = st.NextTry; continue; }
            ready++; if (keys.Count < 5) keys.Add(key);
        }
        return new PairPreview(ready, done, waiting, next, keys, false);
    }

    /// <param name="waiting">待ち時間のため今回は見送ったエラーの組の数。常駐の通知が、待っている間もエラーを覚えておくために使う。</param>
    public static List<FolderJobEntry> ProcessOnce(FolderJobConfig cfg, string presetsDir, string logPath, DateTime? now, bool bypassBackoff, out int waiting)
    {
        waiting = 0;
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
        // エラーの組は、30秒ごとに処理し直してログに積まず、失敗が続くほど間隔を空ける。ファイルが変われば署名が変わるので、すぐ再試行する
        var errPath = ErrorStatePath(logPath, cfg.Name);
        var pairs = FindPairs(cfg);
        var pairSigs = pairs.Select(p => Signature(p.A, p.B)).ToHashSet();   // 入力を移す前の署名（移したあとは、ファイルが無く求められない）
        var errors = ReadErrorState(errPath);
        foreach (var (key, a, b) in pairs)
        {
            var sig = Signature(a, b);
            if (seen.Contains(sig)) continue;
            if (!bypassBackoff && errors.TryGetValue(sig, out var st) && st.NextTry > t) { waiting++; continue; }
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
            if (r.ExitCode != JobRunner.ExitError) { SharedFile.AppendLine(statePath, sig); errors.Remove(sig); }
            else
            {
                var attempts = (errors.TryGetValue(sig, out var prev) ? prev.Attempts : 0) + 1;
                var next = t + RetryDelays[Math.Min(attempts, RetryDelays.Length) - 1];
                errors[sig] = new ErrorState(attempts, next);
                SharedFile.AppendLine(errPath, $"{sig}\t{attempts}\t{next.Ticks}");
                message += $"（直るまで再試行します。次は {next:HH:mm} 以降）";
            }
            var entry = new FolderJobEntry(key, a, b, r with { Message = message });
            done.Add(entry);
            AppendLog(logPath, cfg.Name, entry, t);
        }
        // 監視フォルダに届かない間（共有が一時的に切れた）は、待ち状態を消さない
        if (Directory.Exists(cfg.WatchFolder)) CompactErrorState(errPath, errors, pairSigs);
        return done;
    }

    private sealed record ErrorState(int Attempts, DateTime NextTry);

    /// <summary>エラー状態の保存先。ジョブごとに別のファイルにして、複数のジョブが同じファイルを書き換えないようにする（同じジョブの処理は JobLock で1つだけ）。</summary>
    public static string ErrorStatePath(string logPath, string jobName) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(logPath))!, "tally-errors-" + Sanitize(jobName) + "-" + NameHash(jobName) + ".tsv");

    /// <summary>名前の置き換えで別のジョブと同じファイル名にならないよう、元の名前から作る短い印を付ける。</summary>
    private static string NameHash(string name) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..8].ToLowerInvariant();

    private static Dictionary<string, ErrorState> ReadErrorState(string path)
    {
        var map = new Dictionary<string, ErrorState>();
        if (!File.Exists(path)) return map;
        foreach (var line in SharedFile.ReadAllLines(path))
        {
            var f = line.Split('\t');
            if (f.Length == 3 && int.TryParse(f[1], out var n) && long.TryParse(f[2], out var ticks) && ticks > 0 && ticks <= DateTime.MaxValue.Ticks)
                map[f[0]] = new ErrorState(n, new DateTime(ticks));   // 同じ署名は、あとの行が新しい
        }
        return map;
    }

    /// <summary>いま待っている組の分だけ残して、エラー状態のファイルを書き直す（失敗が直った・ファイルが無くなった組の記録を消す）。</summary>
    private static void CompactErrorState(string path, Dictionary<string, ErrorState> errors, HashSet<string> currentSigs)
    {
        if (!File.Exists(path)) return;
        try
        {
            // いまの組に含まれるもの、または入力ファイルがそのまま残っているもの（Excel で開いている・他が掴んでいて、その回の組から外れただけ）を残す
            var keep = errors.Where(e => currentSigs.Contains(e.Key) || StillOnDisk(e.Key)).ToList();
            var lines = SharedFile.ReadAllLines(path);
            if (lines.Length <= keep.Count) return;   // 重ね書きが無ければ、そのまま
            if (keep.Count == 0) { File.Delete(path); return; }
            var tmp = path + ".tmp";
            File.WriteAllLines(tmp, keep.Select(e => $"{e.Key}\t{e.Value.Attempts}\t{e.Value.NextTry.Ticks}"), new UTF8Encoding(true));
            File.Move(tmp, path, true);
        }
        catch (IOException) { /* 他が読んでいる間は、次回に整理する */ }
    }

    private static string FileSig(string f) { var i = new FileInfo(f); return $"{i.FullName}|{i.Length}|{i.LastWriteTimeUtc.Ticks}"; }

    /// <summary>署名に含まれる2つの入力ファイルが、署名のときのまま（名前・大きさ・更新日時）残っているか。</summary>
    private static bool StillOnDisk(string sig)
    {
        var parts = sig.Split("||");
        if (parts.Length != 2) return false;
        foreach (var part in parts)
        {
            var last = part.LastIndexOf('|'); var prev = last > 0 ? part.LastIndexOf('|', last - 1) : -1;
            if (prev <= 0) return false;
            var path = part[..prev];
            try { if (!File.Exists(path) || FileSig(path) != part) return false; } catch (IOException) { return false; }
        }
        return true;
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
        SharedFile.RotateIfLarge(logPath, LogRotateBytes);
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

    /// <summary>
    /// ファイルが大きくなったら「.1」へ移す（古い「.1」は捨てる）。移し替えるのは実行ログだけ。処理済みの記録（.processed）は消すと再処理になるので渡さない。
    /// 複数のプロセスが同時に移し替えて、新しいログを「.1」に重ねないよう、ロックを取れたときだけ、大きさを確かめ直してから行う。
    /// </summary>
    public static void RotateIfLarge(string path, long maxBytes)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length <= maxBytes) return;
            using var gate = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            if (new FileInfo(path).Length <= maxBytes) return;   // 先に別のプロセスが移し終えた
            File.Move(path, path + ".1", true);
        }
        catch (IOException) { /* ロックを取れない・使用中のときは、次回に回す */ }
        catch (UnauthorizedAccessException) { }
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
