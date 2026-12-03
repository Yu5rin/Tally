namespace Tally.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        // 想定外の例外で、英語の標準ダイアログではなく、日本語で理由を示す（内容は error.log にも残す）
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => ShowFatal(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ShowFatal(e.ExceptionObject as Exception);
        Tally.Core.Documents.DocumentReader.Ocr = new Tally.Windows.WindowsPdfOcr();   // スキャンPDFの文字認識（Windows標準OCR）
        if (args.Any(a => a.Equals("/tray", StringComparison.OrdinalIgnoreCase)))
        {
            // 常駐は1ユーザーにつき1つだけ（二重に監視して同じ組を処理しない）
            using var single = new Mutex(true, TrayCoordination.MutexName, out var first);
            if (!first) return;
            Application.Run(new TrayContext());
            return;
        }
        Application.Run(new MainForm());
    }

    private static void ShowFatal(Exception? ex)
    {
        var text = ex?.ToString() ?? "不明なエラー";
        try { File.AppendAllText(Path.Combine(AppPaths.Base, "error.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\r\n{text}\r\n\r\n"); } catch { /* 書き込めない場所では、ログは残さない */ }
        MessageBox.Show("予期しないエラーが起きました。\n\n" + (ex?.Message ?? "") + "\n\n操作をやり直しても直らないときは、この内容（Tally.exe の隣の error.log にも書き出しています）を連絡してください。", "Tally", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
