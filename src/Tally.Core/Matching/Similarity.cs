namespace Tally.Core.Matching;

/// <summary>あいまい一致の類似度（0〜100）。編集距離と2-gramの類似度のうち高い方を採る。</summary>
public static class Similarity
{
    public static double Percent(string a, string b)
    {
        if (a == b) return 100;
        if (a.Length == 0 || b.Length == 0) return 0;
        return Math.Max(EditSimilarity(a, b), BigramDice(a, b)) * 100;
    }

    /// <summary>1 − レーベンシュタイン距離 / 長い方の文字数。</summary>
    public static double EditSimilarity(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return 1.0 - (double)prev[b.Length] / Math.Max(a.Length, b.Length);
    }

    /// <summary>2文字ずつの集合の Dice 係数。</summary>
    public static double BigramDice(string a, string b)
    {
        if (a.Length < 2 || b.Length < 2) return a == b ? 1 : 0;
        var ga = Grams(a); var gb = Grams(b);
        var inter = 0;
        foreach (var (g, n) in ga) if (gb.TryGetValue(g, out var m)) inter += Math.Min(n, m);
        return 2.0 * inter / ((a.Length - 1) + (b.Length - 1));
    }

    private static Dictionary<string, int> Grams(string s)
    {
        var d = new Dictionary<string, int>();
        for (var i = 0; i < s.Length - 1; i++)
        {
            var g = s.Substring(i, 2);
            d[g] = d.GetValueOrDefault(g) + 1;
        }
        return d;
    }
}
