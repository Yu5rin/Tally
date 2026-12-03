using System.Runtime.InteropServices;

namespace Tally.Core.Documents;

public interface IOfficeConverter
{
    /// <summary>source（.doc/.ppt）を、destの拡張子（.docx/.pptx）の形式で保存する。sourceは変更しない。</summary>
    void Convert(string source, string dest);
}

/// <summary>
/// インストール済みの Word／PowerPoint を使って旧形式を変換する（遅延バインドのCOM。Officeが無い環境では分かりやすい例外にする）。
/// 元ファイルは読み取り専用で開き、保存は別ファイルにだけ行う。
/// </summary>
public sealed class ComOfficeConverter : IOfficeConverter
{
    public void Convert(string source, string dest)
    {
        if (!OperatingSystem.IsWindows())
            throw new NotSupportedException("旧形式（.doc／.ppt）の読み込みは Windows の Word／PowerPoint が必要です。docx／pptx に変換してから比較してください。");
        var isWord = Path.GetExtension(source).Equals(".doc", StringComparison.OrdinalIgnoreCase);
        var progId = isWord ? "Word.Application" : "PowerPoint.Application";
        var type = Type.GetTypeFromProgID(progId)
            ?? throw new NotSupportedException($"{(isWord ? "Word" : "PowerPoint")} が見つかりません。インストールするか、docx／pptx に変換してから比較してください。");
        dynamic app = Activator.CreateInstance(type)!;
        try
        {
            if (isWord)
            {
                app.Visible = false; app.DisplayAlerts = 0;
                dynamic doc = app.Documents.Open(Path.GetFullPath(source), false, true /*ReadOnly*/, false, Type.Missing, Type.Missing, true /*Revert*/);
                try { doc.SaveAs2(Path.GetFullPath(dest), 16 /*wdFormatXMLDocument*/); }
                finally { doc.Close(false); Marshal.FinalReleaseComObject(doc); }
            }
            else
            {
                dynamic pres = app.Presentations.Open(Path.GetFullPath(source), -1 /*ReadOnly*/, 0 /*Untitled*/, 0 /*WithWindow*/);
                try { pres.SaveAs(Path.GetFullPath(dest), 24 /*ppSaveAsOpenXMLPresentation*/); }
                finally { pres.Close(); Marshal.FinalReleaseComObject(pres); }
            }
        }
        finally
        {
            try { app.Quit(); } catch { /* 既に終了している場合 */ }
            Marshal.FinalReleaseComObject(app);
        }
    }
}
