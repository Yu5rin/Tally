namespace Tally.Core.Reading;

/// <summary>シート一覧の中から、画面で選んでおくシートを決める。</summary>
public static class SheetChoice
{
    /// <summary>
    /// 希望のシート（プリセットで指定されたもの）があればそれを、無ければ直前に選んでいたシートを、それも無ければ先頭を選ぶ。
    /// 希望が指定されたのに一覧に無いときは Missing に入れる（黙って別のシートで照合しないよう、画面で知らせる）。シートが無い形式（CSV など）は Selected が null。
    /// </summary>
    public static (string? Selected, string? Missing) Pick(IReadOnlyList<string> names, string? wanted, string? previous)
    {
        if (names.Count == 0) return (null, null);
        if (!string.IsNullOrEmpty(wanted))
        {
            if (names.Contains(wanted)) return (wanted, null);
            return (names.Contains(previous ?? "") ? previous : names[0], wanted);
        }
        return (names.Contains(previous ?? "") ? previous : names[0], null);
    }

    /// <summary>
    /// プリセットに保存するシート名。先頭のシートを選んでいるときは null（＝いつも先頭）にして、月ごとにシート名が変わるファイルでも、
    /// CLI・フォルダ監視のジョブがシートが無くて失敗しないようにする。先頭以外を選んだときだけ、名前で固定する。
    /// </summary>
    public static string? ForPreset(IReadOnlyList<string> names, string? selected) =>
        string.IsNullOrEmpty(selected) || names.Count == 0 || names[0] == selected ? null : selected;

    /// <summary>ファイルのシート名の一覧。シートを持たない形式（CSV・TSV・テキスト）や、読めないファイルは空。</summary>
    public static IReadOnlyList<string> NamesOf(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".xlsx" or ".xlsm" or ".xls")) return Array.Empty<string>();
        return TableLoader.GetSheetNames(path);
    }
}
