using Tally.Core.Matching;
using Tally.Core.Output;
using Tally.Core.Presets;
using Tally.Core.Reading;

namespace Tally.Core.Automation;

/// <summary>1回分の定型照合の結果。</summary>
public sealed record JobResult(int ExitCode, string OutputPath, int Match, int Diff, int AOnly, int BOnly, int NeedsReview, string Message);

/// <summary>
/// プリセットを使って、読み込み→照合→Excel出力までを画面なしで行う。
/// コマンドライン・フォルダ監視・タスクスケジューラ実行で共通に使う。
/// </summary>
public static class JobRunner
{
    public const int ExitOk = 0, ExitDiff = 1, ExitError = 2;

    public static JobResult Run(string presetsDir, string presetName, string pathA, string pathB, string outPath, DateTime? now = null)
    {
        try
        {
            var preset = new PresetStore(presetsDir).Load(presetName);
            var (a, b) = TableLoader.LoadPair(pathA, preset.LoadOptionsA(), pathB, preset.LoadOptionsB());
            var cfg = preset.ToConfig(a, b);
            var res = TableMatcher.Match(a, b, cfg);
            var full = Path.GetFullPath(outPath);
            if (full.Equals(Path.GetFullPath(pathA), StringComparison.OrdinalIgnoreCase) || full.Equals(Path.GetFullPath(pathB), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("出力先が入力ファイルと同じです。元ファイルは上書きできません。");
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            ResultExporter.Export(full, a, b, cfg, res, now ?? DateTime.Now);
            var m = res.Count(Verdict.Match); var d = res.Count(Verdict.Diff); var ao = res.Count(Verdict.AOnly);
            var bo = res.Count(Verdict.BOnly); var nr = res.Count(Verdict.NeedsReview);
            var clean = d + ao + bo + nr == 0;
            return new JobResult(clean ? ExitOk : ExitDiff, full, m, d, ao, bo, nr,
                $"一致{m} 相違{d} Aのみ{ao} Bのみ{bo} 要確認{nr}");
        }
        catch (Exception ex)
        {
            return new JobResult(ExitError, outPath, 0, 0, 0, 0, 0, ex.Message);
        }
    }
}

/// <summary>コマンドライン: tally-cli /preset 名前 /a A.xlsx /b B.xlsx /out 結果.xlsx [/presets フォルダ]</summary>
public static class CliRunner
{
    /// <summary>プリセットの既定の場所。配布 zip では CLI は cli フォルダにあり、画面（Tally.exe）が保存するプリセットは親フォルダの presets にあるため、そちらを使う。</summary>
    public static string ResolvePresetsDir(string baseDir)
    {
        var own = Path.Combine(baseDir, "presets");
        // 旧版の PresetStore は読むだけでも空の presets を作っていたため、中身（*.json）があるときだけ採用する
        if (Directory.Exists(own) && Directory.EnumerateFiles(own, "*.json").Any()) return own;
        var parent = Directory.GetParent(baseDir.TrimEnd('/', '\\'))?.FullName;
        if (parent != null && (Directory.Exists(Path.Combine(parent, "presets")) || File.Exists(Path.Combine(parent, "Tally.exe"))))
            return Path.Combine(parent, "presets");
        return own;
    }

    public static int Run(string[] args, TextWriter output, TextWriter error, string defaultPresetsDir)
    {
        var o = Parse(args);
        if (o.ContainsKey("help") || o.ContainsKey("?") || args.Length == 0)
        {
            output.WriteLine("使い方: tally-cli /job ジョブ設定.json  または  tally-cli /preset 名前 /a Aファイル /b Bファイル /out 出力.xlsx [/presets プリセットのフォルダ]");
            output.WriteLine("終了コード: 0=全件一致, 1=差異あり, 2=エラー");
            return args.Length == 0 ? JobRunner.ExitError : JobRunner.ExitOk;
        }
        if (o.TryGetValue("job", out var jobFile) && jobFile != "")
        {
            try
            {
                var cfg = FolderJobConfig.Load(jobFile);
                // 画面で「無効」にしたジョブは、スケジュール実行でも動かさない（/force で実行できる）
                if (!cfg.Enabled && !o.ContainsKey("force")) { output.WriteLine($"ジョブ「{cfg.Name}」は無効のため、実行を見送りました。"); return JobRunner.ExitOk; }
                var presetsDir = o.GetValueOrDefault("presets") ?? defaultPresetsDir;
                var log = o.GetValueOrDefault("log") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(jobFile))!, "tally-log.tsv");
                var done = FolderJobRunner.ProcessOnce(cfg, presetsDir, log, bypassBackoff: o.ContainsKey("force"));
                foreach (var d in done) output.WriteLine($"{d.Key}: {d.Result.Message}");
                if (done.Count == 0) output.WriteLine("処理対象の組はありません。");
                return done.Count == 0 ? JobRunner.ExitOk : done.Max(d => d.Result.ExitCode);
            }
            catch (JobBusyException ex) { output.WriteLine(ex.Message); return JobRunner.ExitOk; }   // 常駐が処理中の見送りは失敗ではない
            catch (Exception ex) { error.WriteLine("エラー: " + ex.Message); return JobRunner.ExitError; }
        }
        var missing = new[] { "preset", "a", "b", "out" }.Where(k => !o.ContainsKey(k)).ToList();
        if (missing.Count > 0) { error.WriteLine("必須の指定がありません: " + string.Join(" ", missing.Select(m => "/" + m))); return JobRunner.ExitError; }

        var r = JobRunner.Run(o.GetValueOrDefault("presets") ?? defaultPresetsDir, o["preset"], o["a"], o["b"], o["out"]);
        if (r.ExitCode == JobRunner.ExitError) { error.WriteLine("エラー: " + r.Message); return r.ExitCode; }
        output.WriteLine(r.Message);
        output.WriteLine("出力: " + r.OutputPath);
        return r.ExitCode;
    }

    /// <summary>/key value または --key value 形式を辞書にする。値を取らない指定は空文字。</summary>
    internal static Dictionary<string, string> Parse(string[] args)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            var t = args[i];
            if (!IsOption(t)) continue;
            var key = t.TrimStart('/', '-');
            d[key] = i + 1 < args.Length && !IsOption(args[i + 1]) ? args[++i] : "";
        }
        return d;
    }

    private static bool IsOption(string s) => s.StartsWith("--") || (s.Length is > 1 and <= 10 && s[0] == '/' && !s.Skip(1).Any(c => c is '/' or '\\' or '.'));
}
