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

    public static DocumentContent Read(string path, IPdfOcr? ocr = null)
    {
        using var fs = DocumentReader.OpenShared(path);
        var ms = new MemoryStream();
        fs.CopyTo(ms);
        ms.Position = 0;
        using var pdf = PdfDocument.Open(ms);
        var doc = new DocumentContent { Name = Path.GetFileName(path), Path = path, Modified = File.GetLastWriteTime(path) };
        var ocrFailed = false;
        foreach (var page in pdf.GetPages())
        {
            var words = page.GetWords()
                .Where(w => w.Text.Trim().Length > 0)
                .Select(w => new PdfWord(w.Text, new Box(w.BoundingBox.Left, w.BoundingBox.Bottom, w.BoundingBox.Width, w.BoundingBox.Height)))
                .ToList();
            var isOcr = false;
            if (words.Sum(w => w.Text.Trim().Length) < MinTextChars)
            {
                if (ocr == null && ocrFailed)
                    doc.Warnings.Add($"{page.Number}ページもOCRできませんでした。");
                else if (ocr == null)
                    doc.Warnings.Add($"{page.Number}ページに文字がありません（スキャンされた画像の可能性があります。OCRが使えないため比較できません）。");
                else
                {
                    try
                    {
                        var rec = ocr.Recognize(path, page.Number, page.Width, page.Height, page.Rotation.Value)
                            .Where(w => w.Text.Trim().Length > 0).ToList();
                        if (rec.Count > 0) { words = rec; isOcr = true; }
                        else if (words.Count == 0) doc.Warnings.Add($"{page.Number}ページから文字を認識できませんでした（白紙の可能性があります）。");
                    }
                    catch (OcrUnavailableException ex)
                    {
                        // 同じ理由を全ページに繰り返さない。最初の1回だけ理由を書き、以降のページは入れない
                        doc.Warnings.Add(ocrFailed ? $"{page.Number}ページもOCRできませんでした。" : $"{page.Number}ページはOCRできませんでした: {ex.Message}");
                        ocrFailed = true;
                        ocr = null;
                    }
                }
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
        return doc;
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
