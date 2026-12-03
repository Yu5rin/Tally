using System.Diagnostics;
using System.Text;
using Microsoft.Win32;
using Tally.Core.Automation;

namespace Tally.Windows;

/// <summary>タスクスケジューラ（schtasks.exe）の操作。引数の組み立ては Core の <see cref="Scheduling"/>。現在のユーザーの権限で動かし、管理者権限は使わない。</summary>
public static class TaskSchedulerClient
{
    public sealed record Result(int ExitCode, string Output);

    public static Result Run(string[] args)
    {
        var psi = new ProcessStartInfo("schtasks.exe")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage),
            StandardErrorEncoding = Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage),
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("schtasks.exe を起動できませんでした。");
        var err = p.StandardError.ReadToEndAsync();
        var outp = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(30000)) { try { p.Kill(); } catch { } throw new TimeoutException("タスクスケジューラの応答がありません。"); }
        return new Result(p.ExitCode, (outp + err.GetAwaiter().GetResult()).Trim());
    }

    public static Result Create(string jobName, string cliPath, string jobFile, string presetsDir, string time, ScheduleFrequency freq) =>
        Run(Scheduling.CreateArgs(jobName, cliPath, jobFile, presetsDir, time, freq));

    public static Result Delete(string jobName) => Run(Scheduling.DeleteArgs(jobName));

    /// <summary>登録済みなら、その内容（schtasks /Query の出力）。無ければ null。</summary>
    public static string? Query(string jobName)
    {
        var r = Run(Scheduling.QueryArgs(jobName));
        return r.ExitCode == 0 ? r.Output : null;
    }
}

/// <summary>Windows にログオンしたときの自動起動（HKCU の Run）。現在のユーザーだけに効き、管理者権限は要らない。</summary>
public static class AutoStartRegistry
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool IsEnabled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue(AutoStart.ValueName) is string;
    }

    public static void Enable(string exePath)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        k.SetValue(AutoStart.ValueName, AutoStart.Command(exePath), RegistryValueKind.String);
    }

    public static void Disable()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        k?.DeleteValue(AutoStart.ValueName, throwOnMissingValue: false);
    }
}
