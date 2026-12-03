using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using DocumentFormat.OpenXml.Wordprocessing;
using Tally.Core.DocOutput;
using Tally.Core.Documents;
using Xunit;

namespace Tally.Tests;

public sealed class WordMarkupTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallym").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private string P(string n) => Path.Combine(_dir, n);

    private DocDiffResult Setup()
    {
        TestFiles.Docx(P("old.docx"), new[] { "第1条 支払期日は納品後30日以内とする。", "削除される条項がここにあります", "第3条 定義の条項です" });
        TestFiles.Docx(P("new.docx"), new[] { "第1条 支払期日は納品後45日以内とする。", "第3条 定義の条項です", "第9条 新しく追加された条項です" });
        return DocDiffer.Compare(DocumentReader.Read(P("old.docx")), DocumentReader.Read(P("new.docx")));
    }

    private static List<string> Validate(string path)
    {
        using var wd = WordprocessingDocument.Open(path, false);
        return new OpenXmlValidator().Validate(wd).Select(e => e.Description + " @ " + e.Path?.XPath).ToList();
    }

    [Fact]
    public void 変更履歴として埋め込む()
    {
        var diff = Setup();
        WordMarkup.Write(P("new.docx"), P("tracked.docx"), diff, WordMarkupMode.TrackedChanges, author: "テスト", when: new DateTime(2026, 12, 3));
        Assert.Empty(Validate(P("tracked.docx")));

        using var wd = WordprocessingDocument.Open(P("tracked.docx"), false);
        var body = wd.MainDocumentPart!.Document!.Body!;
        var ins = body.Descendants<InsertedRun>().Select(i => string.Concat(i.Descendants<Text>().Select(t => t.Text))).ToList();
        var del = body.Descendants<DeletedRun>().Select(i => string.Concat(i.Descendants<DeletedText>().Select(t => t.Text))).ToList();
        Assert.Contains("45", ins);                                   // 変更: 30 → 45
        Assert.Contains("30", del);
        Assert.Contains(ins, t => t.Contains("第9条"));              // 追加された段落
        Assert.Contains(del, t => t.Contains("削除される条項"));     // 削除された段落
        Assert.All(body.Descendants<InsertedRun>(), i => Assert.Equal("テスト", i.Author!.Value));
        var ids = body.Descendants<InsertedRun>().Select(i => i.Id!.Value).Concat(body.Descendants<DeletedRun>().Select(d => d.Id!.Value)).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());              // 変更履歴のIDは重複しない
    }

    [Fact]
    public void 変更履歴をすべて承認すると新版と同じ本文になる()
    {
        var diff = Setup();
        WordMarkup.Write(P("new.docx"), P("tracked.docx"), diff, WordMarkupMode.TrackedChanges);
        // 抽出は削除済みの文字を含めない。挿入された文字は含むので、新版の本文と一致するはず
        var marked = DocumentReader.Read(P("tracked.docx")).Blocks.Where(b => b.Kind == BlockKind.Paragraph).Select(b => b.Text).ToList();
        var expected = DocumentReader.Read(P("new.docx")).Blocks.Where(b => b.Kind == BlockKind.Paragraph).Select(b => b.Text).ToList();
        Assert.Equal(expected, marked.Where(t => !t.Contains("削除される")).ToList());
    }

    [Fact]
    public void 色付けは追加を青字下線_削除を赤字取り消し線にする()
    {
        var diff = Setup();
        WordMarkup.Write(P("new.docx"), P("colored.docx"), diff, WordMarkupMode.Colored);
        Assert.Empty(Validate(P("colored.docx")));
        using var wd = WordprocessingDocument.Open(P("colored.docx"), false);
        var runs = wd.MainDocumentPart!.Document!.Body!.Descendants<Run>().ToList();
        var blue = runs.Where(r => r.RunProperties?.Color?.Val?.Value == "0000FF" && r.RunProperties.Underline != null).Select(r => r.InnerText).ToList();
        var red = runs.Where(r => r.RunProperties?.Color?.Val?.Value == "FF0000" && r.RunProperties.Strike != null).Select(r => r.InnerText).ToList();
        Assert.Contains("45", blue);
        Assert.Contains("30", red);
        Assert.Contains(red, t => t.Contains("削除される条項"));
        Assert.Empty(wd.MainDocumentPart.Document.Body.Descendants<InsertedRun>());   // 変更履歴は使わない
    }

    [Fact]
    public void 色は設定で変えられる()
    {
        WordMarkup.Write(P("new.docx"), P("c.docx"), Setup(), WordMarkupMode.Colored, new MarkupStyle { AddColor = "00AA00" });
        using var wd = WordprocessingDocument.Open(P("c.docx"), false);
        Assert.Contains(wd.MainDocumentPart!.Document!.Body!.Descendants<Run>(), r => r.RunProperties?.Color?.Val?.Value == "00AA00");
    }

    [Fact]
    public void 元ファイルは変更せず上書きも拒否する()
    {
        var diff = Setup();
        var before = File.ReadAllBytes(P("new.docx"));
        WordMarkup.Write(P("new.docx"), P("out.docx"), diff, WordMarkupMode.TrackedChanges);
        Assert.Equal(before, File.ReadAllBytes(P("new.docx")));
        Assert.Throws<InvalidOperationException>(() => WordMarkup.Write(P("new.docx"), P("new.docx"), diff, WordMarkupMode.TrackedChanges));
    }

    [Fact]
    public void 書式つきの段落は変更しても書式を保つ()
    {
        TestFiles.Docx(P("o.docx"), new[] { "金額は100円です" });
        TestFiles.Docx(P("n.docx"), new[] { "金額は200円です" });
        using (var wd = WordprocessingDocument.Open(P("n.docx"), true))
        {
            var run = wd.MainDocumentPart!.Document!.Body!.Descendants<Run>().First();
            run.RunProperties = new RunProperties(new Bold(), new FontSize { Val = "28" });
            wd.MainDocumentPart.Document.Save();
        }
        var diff = DocDiffer.Compare(DocumentReader.Read(P("o.docx")), DocumentReader.Read(P("n.docx")));
        WordMarkup.Write(P("n.docx"), P("m.docx"), diff, WordMarkupMode.TrackedChanges);
        Assert.Empty(Validate(P("m.docx")));
        using var w2 = WordprocessingDocument.Open(P("m.docx"), false);
        Assert.All(w2.MainDocumentPart!.Document!.Body!.Descendants<Run>(), r => Assert.NotNull(r.RunProperties?.Bold));
    }

    [Fact]
    public void 表のセルの変更も段落単位でマークする()
    {
        TestFiles.Docx(P("o.docx"), new[] { "本文" }, table: new[] { new[] { "品名", "数量" }, new[] { "ネジ", "10" } });
        TestFiles.Docx(P("n.docx"), new[] { "本文" }, table: new[] { new[] { "品名", "数量" }, new[] { "ネジ", "15" } });
        var diff = DocDiffer.Compare(DocumentReader.Read(P("o.docx")), DocumentReader.Read(P("n.docx")));
        WordMarkup.Write(P("n.docx"), P("m.docx"), diff, WordMarkupMode.TrackedChanges);
        Assert.True(Validate(P("m.docx")).Count == 0, string.Join("\n", Validate(P("m.docx"))) + "\nORIG:" + string.Join("\n", Validate(P("n.docx"))));
        using var wd = WordprocessingDocument.Open(P("m.docx"), false);
        Assert.Contains(wd.MainDocumentPart!.Document!.Body!.Descendants<DeletedRun>(), d => d.InnerText == "0");
    }
}
