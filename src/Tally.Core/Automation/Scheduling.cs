using System.Globalization;

namespace Tally.Core.Automation;

public enum ScheduleFrequency { Daily, Weekdays }

/// <summary>Windows のタスクスケジューラ（schtasks.exe）に渡す引数を作る。実行はせず、引数だけを返すので、どの環境でもテストできる。</summary>
public static class Scheduling
{
    /// <summary>schtasks の /TR に書けるコマンドの最大の長さ。</summary>
    public const int MaxTaskRunLength = 261;

    public static string TaskName(string jobName)
    {
        var s = string.Concat(jobName.Trim().Select(c => "\\/:*?\"<>|".Contains(c) || char.IsControl(c) ? '_' : c)).TrimEnd('.', ' ');
        if (s.Length == 0) throw new ArgumentException("ジョブ名が空です。");
        if (s.Length > 100) s = s[..100];
        return @"Tally\" + s;
    }

    /// <summary>毎日／平日の指定時刻に、tally-cli でジョブを1回処理するタスクを作る引数。現在のユーザーで、ログオン中に実行する（管理者権限は不要）。</summary>
    public static string[] CreateArgs(string jobName, string cliPath, string jobFile, string presetsDir, string time, ScheduleFrequency freq)
    {
        if (!TimeSpan.TryParseExact(time, @"hh\:mm", CultureInfo.InvariantCulture, out var t) && !TimeSpan.TryParseExact(time, @"h\:mm", CultureInfo.InvariantCulture, out t))
            throw new FormatException("時刻は 07:00 のように「時:分」で指定してください。");
        if (t < TimeSpan.Zero || t >= TimeSpan.FromHours(24)) throw new FormatException("時刻は 00:00〜23:59 で指定してください。");
        foreach (var p in new[] { cliPath, jobFile, presetsDir })
            if (p.Contains('"')) throw new ArgumentException("パスに二重引用符は使えません: " + p);
        var tr = $"{Q(cliPath)} /job {Q(jobFile)} /presets {Q(presetsDir)}";
        if (tr.Length > MaxTaskRunLength)
            throw new ArgumentException($"実行コマンドが長すぎます（{tr.Length}文字。上限{MaxTaskRunLength}文字）。Tally を浅いフォルダに置くか、ジョブ名を短くしてください。");
        var args = new List<string> { "/Create", "/F", "/TN", TaskName(jobName), "/SC" };
        if (freq == ScheduleFrequency.Daily) args.Add("DAILY");
        else { args.Add("WEEKLY"); args.Add("/D"); args.Add("MON,TUE,WED,THU,FRI"); }
        args.Add("/ST"); args.Add($"{(int)t.TotalHours:00}:{t.Minutes:00}");
        args.Add("/TR"); args.Add(tr);
        return args.ToArray();
    }

    /// <summary>引用符で囲む。末尾の「\」は、閉じる引用符をエスケープしないよう2つにする（例: D:\ → "D:\\"）。</summary>
    private static string Q(string path) => "\"" + path + new string('\\', path.Length - path.TrimEnd('\\').Length) + "\"";

    public static string[] DeleteArgs(string jobName) => new[] { "/Delete", "/F", "/TN", TaskName(jobName) };

    public static string[] QueryArgs(string jobName) => new[] { "/Query", "/TN", TaskName(jobName), "/FO", "LIST" };

    /// <summary>登録内容を XML で得る引数。XML は表示言語に左右されないので、時刻や頻度を読める。</summary>
    public static string[] QueryXmlArgs(string jobName) => new[] { "/Query", "/TN", TaskName(jobName), "/XML" };

    /// <summary>schtasks /Query /XML の出力から、実行時刻と頻度を読む。読めなければ null。</summary>
    public static string? DescribeXml(string xml)
    {
        var m = System.Text.RegularExpressions.Regex.Match(xml, @"<StartBoundary>([^<]*?T(\d{2}):(\d{2})[^<]*)</StartBoundary>");
        if (!m.Success) return null;
        var time = $"{m.Groups[2].Value}:{m.Groups[3].Value}";
        // 「タイムゾーン間で同期」の登録は、UTC（末尾の Z）で書かれる。この PC の時刻に直す
        if (m.Groups[1].Value.EndsWith('Z') && DateTimeOffset.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var utc))
            time = utc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
        var freq = xml.Contains("<ScheduleByWeek") ? (xml.Contains("<Saturday") || xml.Contains("<Sunday") ? "毎週" : "平日")
                 : xml.Contains("<ScheduleByDay") ? "毎日" : "";
        return freq.Length > 0 ? $"{freq} {time}" : time;
    }
}

/// <summary>Windows 起動時の自動起動（HKCU\Software\Microsoft\Windows\CurrentVersion\Run）に書く内容。</summary>
public static class AutoStart
{
    public const string ValueName = "Tally";
    public const string TrayArgument = "/tray";

    public static string Command(string exePath)
    {
        if (exePath.Contains('"')) throw new ArgumentException("パスに二重引用符は使えません。");
        return $"\"{exePath}\" {TrayArgument}";
    }
}
