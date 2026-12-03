namespace Tally.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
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
}
