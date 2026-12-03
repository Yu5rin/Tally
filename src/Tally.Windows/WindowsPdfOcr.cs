using Tally.Core.Documents;
using Windows.Data.Pdf;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Tally.Windows;

/// <summary>
/// Windows 標準のOCR（Windows.Media.Ocr、オフライン）でスキャンPDFのページを認識する。
/// ページは Windows.Data.Pdf で画像にしてから認識する。通信は行わない。
/// </summary>
public sealed class WindowsPdfOcr : IPdfOcr
{
    private OcrEngine? _engine;

    public IPdfOcrSession Open(byte[] pdf)
    {
        var engine = _engine ??= OcrEngine.TryCreateFromLanguage(new Language("ja"))
            ?? throw new OcrUnavailableException(
                "日本語のOCR機能が Windows に入っていません。設定 → 時刻と言語 → 言語と地域 で「日本語」を追加し、"
                + "「光学式文字認識」を有効にしてから、もう一度お試しください（インターネット接続が必要なのは機能の追加時だけです）。");
        // 画面スレッドから呼ばれても固まらないよう、別スレッドで完了まで待つ
        return Task.Run(() => Session.CreateAsync(engine, pdf)).GetAwaiter().GetResult();
    }

    private sealed class Session : IPdfOcrSession
    {
        private const double Dpi = 300;
        private readonly OcrEngine _engine;
        private readonly InMemoryRandomAccessStream _input;
        private readonly PdfDocument _doc;

        private Session(OcrEngine engine, InMemoryRandomAccessStream input, PdfDocument doc) { _engine = engine; _input = input; _doc = doc; }

        public static async Task<Session> CreateAsync(OcrEngine engine, byte[] pdf)
        {
            // PdfPig が読んだのと同じバイト列を使う（ファイルを別に開き直さない）
            var input = new InMemoryRandomAccessStream();
            try
            {
                using (var w = new DataWriter(input)) { w.WriteBytes(pdf); await w.StoreAsync().AsTask().ConfigureAwait(false); w.DetachStream(); }
                input.Seek(0);
                var doc = await PdfDocument.LoadFromStreamAsync(input).AsTask().ConfigureAwait(false);
                return new Session(engine, input, doc);
            }
            catch { input.Dispose(); throw; }
        }

        public IReadOnlyList<PdfWord> Recognize(int pageNumber, double pageW, double pageH)
            => Task.Run(() => RecognizeAsync(pageNumber, pageW, pageH)).GetAwaiter().GetResult();

        private async Task<IReadOnlyList<PdfWord>> RecognizeAsync(int pageNumber, double pageW, double pageH)
        {
            if (pageNumber < 1 || pageNumber > _doc.PageCount) return Array.Empty<PdfWord>();
            using var page = _doc.GetPage((uint)(pageNumber - 1));

            // 300dpi 相当で描画する（page.Size は 1/96 インチ単位）。OCRの上限（MaxImageDimension）を超えるときは縮める
            var scale = Dpi / 96.0;
            var wPx = page.Size.Width * scale; var hPx = page.Size.Height * scale;
            var shrink = Math.Min(1.0, (double)OcrEngine.MaxImageDimension / Math.Max(wPx, hPx));
            using var rendered = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(rendered, new PdfPageRenderOptions
            {
                DestinationWidth = (uint)Math.Max(1, wPx * shrink),
                DestinationHeight = (uint)Math.Max(1, hPx * shrink),
                BackgroundColor = global::Windows.UI.Color.FromArgb(255, 255, 255, 255),
            }).AsTask().ConfigureAwait(false);

            var decoder = await BitmapDecoder.CreateAsync(rendered).AsTask().ConfigureAwait(false);
            using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied).AsTask().ConfigureAwait(false);
            var result = await _engine.RecognizeAsync(bitmap).AsTask().ConfigureAwait(false);

            var words = new List<PdfWord>();
            foreach (var line in result.Lines)
                foreach (var word in line.Words)
                {
                    if (string.IsNullOrWhiteSpace(word.Text)) continue;
                    var r = word.BoundingRect;
                    words.Add(new PdfWord(word.Text, OcrGeometry.ToPdfBox(r.X, r.Y, r.Width, r.Height, bitmap.PixelWidth, bitmap.PixelHeight, pageW, pageH)));
                }
            return words;
        }

        public void Dispose() => _input.Dispose();
    }
}
