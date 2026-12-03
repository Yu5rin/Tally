using System.Text;
using UglyToad.PdfPig;

namespace Tally.Core.Documents;

/// <summary>PDFの単語1つ（座標はPDF座標系、原点は左下、単位はpt）。</summary>
public sealed record PdfWord(string Text, Box Box);

/// <summary>テキストPDF: ページ・座標付きでテキストを抽出する。行をまとめて段落にする。</summary>
public static class PdfExtractor
{
    /// <summary>この文字数に満たないページは、文字の無い（スキャンされた）ページとみなしてOCRにかける。</summary>
    public const int MinTextChars = 5;

    /// <summary>文字が少ないが、画像が大きいページを「画像が主」とみなす上限（文字数）。</summary>
    public const int ImageHeavyTextChars = 50;

    public static DocumentContent Read(string path, IPdfOcr? ocr = null)
    {
        using var fs = DocumentReader.OpenShared(path);
        var ms = new MemoryStream();
        fs.CopyTo(ms);
        var bytes = ms.ToArray();   // PdfPig と OCR に同じ内容を渡す（共有読み取りで1回だけ読む）
        ms.Position = 0;
        using var pdf = PdfDocument.Open(ms);
        var doc = new DocumentContent { Name = Path.GetFileName(path), Path = path, Modified = File.GetLastWriteTime(path) };
        IPdfOcrSession? session = null;
        string? ocrDisabled = null;
        foreach (var page in pdf.GetPages())
        {
            var words = page.GetWords()
                .Where(w => w.Text.Trim().Length > 0)
                .Select(w => new PdfWord(w.Text, new Box(w.BoundingBox.Left, w.BoundingBox.Bottom, w.BoundingBox.Width, w.BoundingBox.Height)))
                .ToList();
            var isOcr = false;
            var textChars = words.Sum(w => w.Text.Trim().Length);
            if (textChars < MinTextChars)
            {
                if (ocrDisabled != null)
                    doc.Warnings.Add($"{page.Number}ページもOCRできませんでした。");
                else if (ocr == null)
                    doc.Warnings.Add($"{page.Number}ページに文字がありません（スキャンされた画像の可能性があります。OCRが使えないため比較できません）。");
                else
                {
                    try
                    {
                        session ??= ocr.Open(bytes);
                        var rec = session.Recognize(page.Number, page.Width, page.Height)
                            .Where(w => w.Text.Trim().Length > 0).ToList();
                        if (rec.Count > 0) { words = rec; isOcr = true; }
                        else if (words.Count == 0) doc.Warnings.Add($"{page.Number}ページから文字を認識できませんでした（白紙の可能性があります）。");
                    }
                    catch (OcrUnavailableException ex)
                    {
                        // 同じ理由を全ページに繰り返さない。最初の1回だけ理由を書き、以降のページは短く書く
                        doc.Warnings.Add($"{page.Number}ページはOCRできませんでした: {ex.Message}");
                        ocrDisabled = ex.Message;
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        // 壊れたページなどで全体の読み込みを止めない。このページだけ警告にする
                        doc.Warnings.Add($"{page.Number}ページのOCRに失敗しました: {ex.Message}");
                    }
                }
            }
            else if (textChars < ImageHeavyTextChars && ImageCoverage(page) >= 0.5)
            {
                // 画像が主で、文字のレイヤーが少ないページ（スキャン画像に受付印やページ番号だけ文字が重なっている等）。
                // 文字のレイヤーをOCR結果で置き換えると誤認識を持ち込むので、警告だけにする
                doc.Warnings.Add($"{page.Number}ページは画像が主で、文字が少ししかありません。画像の中の文字は比較されていない可能性があります。");
            }
            var n = 0;
            foreach (var para in Paragraphs(Lines(words)))
            {
                n++;
                var box = Union(para.SelectMany(l => l.Select(w => w.Box)));
                var text = string.Join("", para.Select((l, i) => (i > 0 && NeedsSpace(para[i - 1], l) ? " " : "") + LineText(l)));
                // ページ番号などは上下の余白にある短い行。ヘッダー・フッター除外の対象にする
                var kind = BlockKind.Paragraph;
                if (text.Length <= 12 && page.Height > 0)
                {
                    if (box.Y < page.Height * 0.08) kind = BlockKind.Footer;
                    else if (box.Y + box.H > page.Height * 0.92) kind = BlockKind.Header;
                }
                doc.Blocks.Add(new TextBlock
                {
                    Index = doc.Blocks.Count, Kind = kind, Text = text, Page = page.Number, Box = box,
                    Location = $"{page.Number}ページ 段落{n}" + (isOcr ? "（OCR）" : ""), IsOcr = isOcr, Source = para.SelectMany(l => l).ToList(),
                });
            }
        }
        session?.Dispose();
        return doc;
    }

    /// <summary>ページ面積に対する画像の占有率（0〜1）。</summary>
    private static double ImageCoverage(UglyToad.PdfPig.Content.Page page)
    {
        var area = page.Width * page.Height;
        if (area <= 0) return 0;
        var covered = 0.0;
        try { foreach (var img in page.GetImages()) covered += Math.Max(0, img.Bounds.Width) * Math.Max(0, img.Bounds.Height); }
        catch { return 0; }   // 画像の取得に失敗しても読み込み全体は止めない
        return Math.Min(1.0, covered / area);
    }

    /// <summary>ベースラインが近い単語を同じ行にまとめる。上の行から順に返す。</summary>
    internal static List<List<PdfWord>> Lines(List<PdfWord> words)
    {
        var lines = new List<List<PdfWord>>();
        foreach (var w in words.OrderByDescending(w => w.Box.Y + w.Box.H / 2).ThenBy(w => w.Box.X))
        {
            var line = lines.FirstOrDefault(l =>
            {
                var cy = l.Average(x => x.Box.Y + x.Box.H / 2);
                var h = Math.Max(l.Average(x => x.Box.H), w.Box.H);
                return Math.Abs(cy - (w.Box.Y + w.Box.H / 2)) < h * 0.5;
            });
            if (line == null) lines.Add(new List<PdfWord> { w }); else line.Add(w);
        }
        foreach (var l in lines) l.Sort((a, b) => a.Box.X.CompareTo(b.Box.X));
        return lines.OrderByDescending(l => l.Average(x => x.Box.Y + x.Box.H / 2)).ToList();
    }

    /// <summary>行間が行の高さの1.6倍未満なら同じ段落とみなす。</summary>
    internal static List<List<List<PdfWord>>> Paragraphs(List<List<PdfWord>> lines)
    {
        var paras = new List<List<List<PdfWord>>>();
        List<PdfWord>? prev = null;
        foreach (var l in lines)
        {
            if (prev != null)
            {
                var h = Math.Max(prev.Average(x => x.Box.H), l.Average(x => x.Box.H));
                var gap = prev.Min(x => x.Box.Y) - l.Max(x => x.Box.Y + x.Box.H);   // 前の行の下端と次の行の上端の距離
                if (gap < h * 0.6) { paras[^1].Add(l); prev = l; continue; }
            }
            paras.Add(new List<List<PdfWord>> { l });
            prev = l;
        }
        return paras;
    }

    private static string LineText(List<PdfWord> line)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < line.Count; i++)
        {
            if (i > 0 && !IsCjk(line[i - 1].Text[^1]) && !IsCjk(line[i].Text[0])) sb.Append(' ');
            sb.Append(line[i].Text);
        }
        return sb.ToString();
    }

    private static bool NeedsSpace(List<PdfWord> prev, List<PdfWord> next) => !IsCjk(prev[^1].Text[^1]) && !IsCjk(next[0].Text[0]);

    private static bool IsCjk(char c) => c is >= '　' and <= '鿿' or >= '＀' and <= '￯';

    private static Box Union(IEnumerable<Box> boxes)
    {
        var l = boxes.ToList();
        var x1 = l.Min(b => b.X); var y1 = l.Min(b => b.Y);
        var x2 = l.Max(b => b.X + b.W); var y2 = l.Max(b => b.Y + b.H);
        return new Box(x1, y1, x2 - x1, y2 - y1);
    }
}
