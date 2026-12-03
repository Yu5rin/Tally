namespace Tally.Core.Documents;

/// <summary>スキャンPDFのページを文字認識する部品。実体は Windows の OCR（Tally.Windows）。テストでは差し替える。</summary>
public interface IPdfOcr
{
    /// <summary>
    /// PDF全体（バイト列。PdfPigが読んだものと同じ）を渡して、ページごとの認識に使う接続を開く。
    /// 使えない場合（言語パック未導入など）は <see cref="OcrUnavailableException"/> を投げる。
    /// </summary>
    IPdfOcrSession Open(byte[] pdf);
}

public interface IPdfOcrSession : IDisposable
{
    /// <summary>
    /// 1ページを認識し、単語（または文字）ごとの位置を返す。幅・高さ・座標は PdfPig と同じ座標系
    /// （/Rotate を適用した表示どおりの向き。原点は左下、単位pt）。
    /// </summary>
    IReadOnlyList<PdfWord> Recognize(int pageNumber, double pageWidthPt, double pageHeightPt);
}

/// <summary>OCRが使えない理由（利用者にそのまま見せられる文面）を持つ例外。</summary>
public sealed class OcrUnavailableException(string message) : Exception(message);

/// <summary>画像上の位置（左上原点・ピクセル）を、PdfPig と同じPDF座標（左下原点・pt）へ直す。</summary>
public static class OcrGeometry
{
    /// <remarks>
    /// PdfPig の幅・高さ・単語の座標は /Rotate 適用後の表示どおりで、Windows.Data.Pdf の描画結果も同じ向きなので、
    /// 回転の補正は要らない（ここで回転を扱うと二重に回してしまう）。
    /// </remarks>
    public static Box ToPdfBox(double px, double py, double pw, double ph, double bitmapW, double bitmapH, double pageW, double pageH)
    {
        var sx = pageW / bitmapW; var sy = pageH / bitmapH;
        return new Box(px * sx, pageH - (py + ph) * sy, pw * sx, ph * sy);
    }
}
