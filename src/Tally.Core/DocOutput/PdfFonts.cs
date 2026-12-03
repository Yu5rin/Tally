using System.Reflection;
using PdfSharp.Fonts;

namespace Tally.Core.DocOutput;

/// <summary>PDFsharp に日本語フォント（埋め込みのIPAゴシック）を渡す。OSのフォントに依存しないので、どの環境でも同じ見た目になる。</summary>
internal sealed class PdfFonts : IFontResolver
{
    public const string Family = "TallyJP";
    private static readonly object Gate = new();
    private static bool _installed;
    private static byte[]? _data;

    public static void Ensure()
    {
        lock (Gate)
        {
            if (_installed) return;
            // 既に別の解決器が設定されていると例外になるため、先に確認する
            try { GlobalFontSettings.FontResolver = new PdfFonts(); }
            catch (InvalidOperationException) when (GlobalFontSettings.FontResolver is PdfFonts) { }
            _installed = true;
        }
    }

    public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic) =>
        familyName.Equals(Family, StringComparison.OrdinalIgnoreCase) ? new FontResolverInfo(Family, bold, italic) : null;

    public byte[]? GetFont(string faceName)
    {
        if (faceName != Family) return null;
        lock (Gate)
        {
            if (_data != null) return _data;
            using var s = typeof(PdfFonts).Assembly.GetManifestResourceStream("Tally.Fonts.ipag.ttf")
                ?? throw new InvalidOperationException("PDF用の日本語フォントが見つかりません。");
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return _data = ms.ToArray();
        }
    }
}
