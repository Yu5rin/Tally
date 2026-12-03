using Tally.Core.Documents;
using Xunit;

namespace Tally.Tests;

public sealed class ExtractorTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallyd").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private string P(string n) => Path.Combine(_dir, n);

    [Fact]
    public void docxから本文_表_ヘッダー_フッター_脚注_テキストボックスを抽出する()
    {
        TestFiles.Docx(P("a.docx"), new[] { "第1条 目的", "", "第2条 定義" },
            table: new[] { new[] { "品名", "数量" }, new[] { "ネジ", "10" } },
            header: "社外秘", footer: "- 1 -", footnote: "注記です", textBox: "枠内の文字");
        var d = DocumentReader.Read(P("a.docx"));
        string Text(BlockKind k) => string.Join("|", d.Blocks.Where(b => b.Kind == k).Select(b => b.Text));
        Assert.Equal("第1条 目的|第2条 定義|ホスト段落", Text(BlockKind.Paragraph));   // 空段落は除外
        Assert.Equal("品名|数量|ネジ|10", Text(BlockKind.TableCell));
        Assert.Equal("社外秘", Text(BlockKind.Header));
        Assert.Equal("- 1 -", Text(BlockKind.Footer));
        Assert.Equal("注記です", Text(BlockKind.Footnote));
        Assert.Equal("枠内の文字", Text(BlockKind.TextBox));
        Assert.Equal("表1 行2 列1", d.Blocks.Single(b => b.Text == "ネジ").Location);
        Assert.DoesNotContain(d.Blocks.Where(b => b.Kind == BlockKind.Paragraph), b => b.Text.Contains("枠内"));   // ホスト段落に二重に入らない
    }

    [Fact]
    public void 読み込みで元ファイルを変更しない()
    {
        TestFiles.Docx(P("a.docx"), new[] { "本文" });
        var before = File.ReadAllBytes(P("a.docx"));
        DocumentReader.Read(P("a.docx"));
        Assert.Equal(before, File.ReadAllBytes(P("a.docx")));
    }

    [Fact]
    public void pptxからスライドごとのテキスト_ノート_位置を抽出する()
    {
        TestFiles.Pptx(P("a.pptx"), ("売上報告", "12月の売上は100万円", "口頭で補足する"), ("次月計画", "1月は120万円", null));
        var d = DocumentReader.Read(P("a.pptx"));
        Assert.Equal(2, d.Slides.Count);
        Assert.Equal("売上報告", d.Slides[0].Title);
        Assert.Equal("12月の売上は100万円", d.Slides[0].Body);
        Assert.Equal("口頭で補足する", d.Slides[0].Notes);
        var shape = d.Slides[0].Shapes.Single(s => s.Name == "本文 2");
        Assert.Equal(new Box(36, 100, 648, 300), shape.Box);
        Assert.Equal("スライド2 図形「本文 2」", d.Blocks.Single(b => b.Text == "1月は120万円").Location);
        Assert.Single(d.Blocks, b => b.Kind == BlockKind.SlideNote);
    }

    [Fact]
    public void テキストPDFからページと座標つきで抽出し行を段落にまとめる()
    {
        TestFiles.Pdf(P("a.pdf"),
            new[] { ("Chapter One", 72, 750), ("This is the first line", 72, 700), ("and the second line", 72, 686), ("Far away paragraph", 72, 500) },
            new[] { ("Page two text", 72, 700) });
        var d = DocumentReader.Read(P("a.pdf"));
        var texts = d.Blocks.Select(b => b.Text).ToList();
        Assert.Contains("This is the first line and the second line", texts);   // 近い行は1段落
        Assert.Contains("Chapter One", texts);
        Assert.Contains("Far away paragraph", texts);
        var p2 = d.Blocks.Single(b => b.Text == "Page two text");
        Assert.Equal(2, p2.Page);
        Assert.True(p2.Box!.Value.X is > 70 and < 74);
        Assert.Equal(700, p2.Box!.Value.Y, 0.5);   // 原点は左下
    }

    [Fact]
    public void PDFの余白の短い行はヘッダーフッター扱い()
    {
        TestFiles.Pdf(P("b.pdf"), new[] { ("Body text here", 72, 700), ("3", 300, 30) });
        var d = DocumentReader.Read(P("b.pdf"));
        Assert.Equal(BlockKind.Footer, d.Blocks.Single(b => b.Text == "3").Kind);
        Assert.Equal(BlockKind.Paragraph, d.Blocks.Single(b => b.Text == "Body text here").Kind);
    }

    [Fact]
    public void txtは行単位_Shift_JISも読める()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        File.WriteAllBytes(P("a.txt"), System.Text.Encoding.GetEncoding(932).GetBytes("一行目\r\n\r\n三行目\r\n"));
        var d = DocumentReader.Read(P("a.txt"));
        Assert.Equal(new[] { "一行目", "三行目" }, d.Blocks.Select(b => b.Text).ToArray());
        Assert.Equal("3行目", d.Blocks[1].Location);
    }

    [Fact]
    public void 旧形式と未対応形式は分かるメッセージ()
    {
        File.WriteAllText(P("a.xyz"), "x");
        Assert.Throws<NotSupportedException>(() => DocumentReader.Read(P("a.xyz")));
    }

    [Fact]
    public void ファイルから読んだ文書同士を比較できる()
    {
        TestFiles.Docx(P("old.docx"), new[] { "支払期日は納品後30日以内とする。", "第2条 定義" });
        TestFiles.Docx(P("new.docx"), new[] { "支払期日は納品後45日以内とする。", "第2条 定義", "第3条 追加条項" });
        var r = DocDiffer.Compare(DocumentReader.Read(P("old.docx")), DocumentReader.Read(P("new.docx")));
        Assert.Equal(1, r.Count(DiffType.Changed));
        Assert.Equal(1, r.Count(DiffType.Added));
    }

    [Fact]
    public void 形式が違っても抽出テキスト同士で比較できる()
    {
        TestFiles.Docx(P("a.docx"), new[] { "This is the first line" });
        TestFiles.Pdf(P("a.pdf"), new[] { ("This is the first line", 72, 700) });
        Assert.Empty(DocDiffer.Compare(DocumentReader.Read(P("a.docx")), DocumentReader.Read(P("a.pdf"))).Items);
    }

    private sealed class FakeConverter(Action<string, string> f) : IOfficeConverter
    {
        public List<string> Calls { get; } = new();
        public void Convert(string source, string dest) { Calls.Add(Path.GetFileName(source) + "→" + Path.GetFileName(dest)); f(source, dest); }
    }

    [Fact]
    public void 旧形式は変換経由で読み_元の名前とパスを保ち_一時ファイルを残さない()
    {
        File.WriteAllText(P("old.doc"), "旧形式のダミー");
        File.WriteAllText(P("old.ppt"), "旧形式のダミー");
        string? tmpDir = null;
        var fake = new FakeConverter((src, dest) =>
        {
            tmpDir = Path.GetDirectoryName(dest);
            if (dest.EndsWith(".docx")) TestFiles.Docx(dest, new[] { "第一段落です", "第二段落です" });
            else TestFiles.Pptx(dest, ("売上", "100万円です", null));
        });
        var saved = DocumentReader.Converter; DocumentReader.Converter = fake;
        try
        {
            var d = DocumentReader.Read(P("old.doc"));
            Assert.Equal("old.doc", d.Name); Assert.Equal(P("old.doc"), d.Path);
            Assert.Equal(new[] { "第一段落です", "第二段落です" }, d.Blocks.Select(b => b.Text).ToArray());
            Assert.False(Directory.Exists(tmpDir));                       // 一時フォルダは消える
            Assert.Single(DocumentReader.Read(P("old.ppt")).Slides);
            Assert.Equal(new[] { "old.doc→old.docx", "old.ppt→old.pptx" }, fake.Calls);
            Assert.Equal("旧形式のダミー", File.ReadAllText(P("old.doc")));   // 元ファイルは変更しない
        }
        finally { DocumentReader.Converter = saved; }
    }

    [Fact]
    public void 変換に失敗したら例外を伝え一時ファイルは消す()
    {
        File.WriteAllText(P("bad.doc"), "x");
        string? tmpDir = null;
        var saved = DocumentReader.Converter;
        DocumentReader.Converter = new FakeConverter((_, dest) => { tmpDir = Path.GetDirectoryName(dest); throw new NotSupportedException("Word が見つかりません"); });
        try { Assert.Contains("Word", Assert.Throws<NotSupportedException>(() => DocumentReader.Read(P("bad.doc"))).Message); Assert.False(Directory.Exists(tmpDir)); }
        finally { DocumentReader.Converter = saved; }
    }

    [Fact]
    public void Windows以外ではOffice変換不可を分かる文面で返す()
    {
        if (OperatingSystem.IsWindows()) return;
        File.WriteAllText(P("a.doc"), "x");
        Assert.Contains("Windows", Assert.Throws<NotSupportedException>(() => DocumentReader.Read(P("a.doc"))).Message);
    }
}
