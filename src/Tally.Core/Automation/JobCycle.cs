using System.Text;

namespace Tally.Core.Automation;

/// <summary>1つのジョブを1回処理した結果。処理できなかったときは Error に理由が入る（他のジョブは続けて処理する）。</summary>
public sealed record JobCycleResult(FolderJobConfig Job, IReadOnlyList<FolderJobEntry> Entries, string? Error, bool Busy = false, int Waiting = 0);

/// <summary>通知の重さ。</summary>
public enum NotificationLevel { Info, Warning, Error }

/// <summary>画面に出す完了通知。OpenPath は、通知をクリックしたときに開く結果ファイル（なければ出力フォルダ）。</summary>
public sealed record JobNotification(string Title, string Text, NotificationLevel Level, string? OpenPath);

public static class JobCycle
{
    /// <summary>登録済みで有効なジョブを1回ずつ処理する。1つのジョブの失敗や、別のプロセスが処理中のことは、他のジョブに影響させない。</summary>
    public static List<JobCycleResult> RunOnce(JobRegistry registry, string presetsDir, DateTime? now = null, bool bypassBackoff = false)
    {
        var results = new List<JobCycleResult>();
        var (all, loadErrors) = registry.List();
        // 読めないジョブ設定は黙って外さず、エラーとして知らせる
        foreach (var msg in loadErrors)
            results.Add(new JobCycleResult(new FolderJobConfig { Name = msg.Split(':')[0] }, Array.Empty<FolderJobEntry>(), "ジョブ設定を読めません: " + msg));
        foreach (var job in all.Where(j => j.Config.Enabled))
        {
            try
            {
                var entries = FolderJobRunner.ProcessOnce(job.Config, presetsDir, registry.LogPath, now, bypassBackoff, out var waiting);
                results.Add(new JobCycleResult(job.Config, entries, null, Waiting: waiting));
            }
            catch (JobBusyException) { results.Add(new JobCycleResult(job.Config, Array.Empty<FolderJobEntry>(), null, Busy: true)); }
            catch (Exception ex) { results.Add(new JobCycleResult(job.Config, Array.Empty<FolderJobEntry>(), ex.Message)); }
        }
        return results;
    }

    /// <summary>ジョブの設定（通知の条件）に従い、通知を出すかどうかと、その内容を決める。出さないときは null。</summary>
    public static JobNotification? Decide(JobCycleResult r)
    {
        var cfg = r.Job;
        if (cfg.Notify == NotifyMode.Never || r.Busy) return null;
        if (r.Error != null) return new JobNotification($"Tally: {cfg.Name}", "処理できませんでした: " + r.Error, NotificationLevel.Error, null);
        if (r.Entries.Count == 0) return null;   // 処理した組が無いときは通知しない

        var errors = r.Entries.Count(e => e.Result.ExitCode == JobRunner.ExitError);
        int Sum(Func<JobResult, int> f) => r.Entries.Where(e => e.Result.ExitCode != JobRunner.ExitError).Sum(e => f(e.Result));
        int diff = Sum(x => x.Diff), aOnly = Sum(x => x.AOnly), bOnly = Sum(x => x.BOnly), review = Sum(x => x.NeedsReview);
        var issues = diff + aOnly + bOnly + review;
        if (errors == 0 && issues == 0 && cfg.Notify == NotifyMode.OnlyIssues) return null;

        var parts = new List<string>();
        if (diff > 0) parts.Add($"相違{diff}件");
        if (aOnly > 0) parts.Add($"Aのみ{aOnly}件");
        if (bOnly > 0) parts.Add($"Bのみ{bOnly}件");
        if (review > 0) parts.Add($"要確認{review}件");
        var text = parts.Count > 0 ? string.Join("、", parts) : (r.Entries.Count - errors > 0 ? "全件一致" : "");
        if (r.Entries.Count > 1) text = $"{r.Entries.Count}組を処理: " + text;
        if (errors > 0) text = (text.Length > 0 ? text + "、" : "") + $"エラー{errors}組";

        var level = errors > 0 ? NotificationLevel.Error
                  : cfg.WarnAtCount > 0 && issues >= cfg.WarnAtCount ? NotificationLevel.Warning : NotificationLevel.Info;
        var ok = r.Entries.Where(e => e.Result.ExitCode != JobRunner.ExitError).ToList();
        // 結果を1つだけ作ったときはそのファイルを、複数のときは出力フォルダを開く
        var open = ok.Count == 1 ? ok[0].Result.OutputPath : ok.Count > 1 ? Path.GetDirectoryName(ok[0].Result.OutputPath) : null;
        return new JobNotification($"Tally: {cfg.Name}", text, level, open);
    }
}

public sealed record RunLogEntry(DateTime At, string Job, string Status, string FileA, string FileB, string Message);

/// <summary>実行ログ（tally-log.tsv）を読む。書き込み中でも読め、壊れた行は読み飛ばす。</summary>
public static class RunLog
{
    public static List<RunLogEntry> Read(string path, int limit = 500)
    {
        var list = new List<RunLogEntry>();
        // 大きくなって「.1」へ移した古い分も、続けて読む（古い→新しいの順に並べる）
        var files = new[] { path + ".1", path }.Where(File.Exists).ToList();
        if (files.Count == 0) return list;
        var lines = new List<string>();
        foreach (var f in files)
        {
            try
            {
                using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs, Encoding.UTF8);
                lines.AddRange(sr.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries));
            }
            catch (FileNotFoundException) { }   // 読む直前に移し替えられた
        }
        foreach (var raw in Enumerable.Reverse(lines))
        {
            var f = raw.TrimEnd('\r').Split('\t');
            if (f.Length < 6 || !DateTime.TryParse(f[0], out var at)) continue;
            list.Add(new RunLogEntry(at, f[1], f[2], f[3], f[4], string.Join(" ", f.Skip(5))));
            if (list.Count >= limit) break;
        }
        return list;
    }

    /// <summary>ジョブごとの、いちばん新しい実行。ログが無い・古くて外れたジョブは含まれない。</summary>
    public static Dictionary<string, RunLogEntry> LastByJob(string path, int scan = 5000)
    {
        var map = new Dictionary<string, RunLogEntry>(StringComparer.Ordinal);
        foreach (var e in Read(path, scan))   // 新しい順
            map.TryAdd(e.Job, e);
        return map;
    }
}
