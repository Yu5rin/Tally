namespace Tally.Core.Documents;

/// <summary>スキャンPDFのページを文字認識する部品。実体は Windows の OCR（Tally.Windows）。テストでは差し替える。</summary>
public interface IPdfOcr
{
    /// <summary>
    /// 1ページを認識し、単語（または文字）ごとの位置を返す。座標はPDF座標系（原点は左下、単位pt、回転前のページ基準）。
    /// 使えない場合（言語パック未導入など）は <see cref="OcrUnavailableException"/> を投げる。
    /// </summary>
    IReadOnlyList<PdfWord> Recognize(string pdfPath, int pageNumber, double pageWidthPt, double pageHeightPt, int rotationDegrees);
}

/// <summary>OCRが使えない理由（利用者にそのまま見せられる文面）を持つ例外。</summary>
public sealed class OcrUnavailableException(string message) : Exception(message);

/// <summary>画像上の位置（左上原点・ピクセル）を、PDF座標（左下原点・pt・回転前）へ直す。</summary>
public static class OcrGeometry
{
    public static Box ToPdfBox(double px, double py, double pw, double ph, double bitmapW, double bitmapH,
        double pageW, double pageH, int rotation)
    {
        var r = ((rotation % 360) + 360) % 360;
        // 表示（回転後）のサイズ。90・270度では縦横が入れ替わる
        var viewW = r is 90 or 270 ? pageH : pageW;
        var viewH = r is 90 or 270 ? pageW : pageH;
        var sx = viewW / bitmapW; var sy = viewH / bitmapH;
        (double X, double Y) Map(double ix, double iy)
        {
            var u = ix * sx; var v = iy * sy;   // 表示上の位置（pt、左上原点）
            return r switch
            {
                90 => (v, u),
                180 => (pageW - u, v),
                270 => (pageW - v, pageH - u),
                _ => (u, pageH - v),
            };
        }
        var a = Map(px, py); var b = Map(px + pw, py + ph);
        return new Box(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
    }
}
