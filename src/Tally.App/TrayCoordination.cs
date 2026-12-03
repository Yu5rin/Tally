namespace Tally.App;

/// <summary>常駐（Tally.exe /tray）と、更新などの別のプロセスとのやり取り。</summary>
internal static class TrayCoordination
{
    public const string MutexName = @"Local\Tally.Tray";
    public const string ExitEventName = @"Local\Tally.Tray.Exit";

    /// <summary>常駐が動いているか。</summary>
    public static bool IsTrayRunning()
    {
        try { using var m = Mutex.OpenExisting(MutexName); return true; }
        catch (WaitHandleCannotBeOpenedException) { return false; }
        catch (UnauthorizedAccessException) { return true; }   // 開けないが存在はしている
    }

    /// <summary>常駐に、終了を頼む。</summary>
    public static void RequestTrayExit()
    {
        try { using var e = EventWaitHandle.OpenExisting(ExitEventName); e.Set(); }
        catch (Exception) { /* 開けなければ、更新側が終了を待つ */ }
    }
}
