namespace Tally.App;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Tally.Core.Documents.DocumentReader.Ocr = new Tally.Windows.WindowsPdfOcr();   // スキャンPDFの文字認識（Windows標準OCR）
        Application.Run(new MainForm());
    }
}
