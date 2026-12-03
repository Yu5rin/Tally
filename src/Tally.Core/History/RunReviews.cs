namespace Tally.Core.History;

/// <summary>
/// 1回分の実行結果に付けた「確認済み・メモ」。画面から何度も読み書きするため、読み出しを覚えておき、変更はその場で履歴へ保存する。
/// 確認記録は実行（runId）とキーの組で持つ。同じ結果の中でキーが重複する行は、同じ確認記録を共有する。
/// </summary>
public sealed class RunReviews
{
    private readonly HistoryStore _store;
    private Dictionary<string, ReviewRecord> _map;

    public long RunId { get; }

    /// <summary>履歴から読み直す。履歴の画面など、別の画面で付けた記録を取り込む（出力の直前に使う）。読めなかったときは、覚えている内容のままにする。</summary>
    public void Reload()
    {
        try { _map = _store.GetReviews(RunId).ToDictionary(r => r.Key, StringComparer.Ordinal); }
        catch (Exception) { }
    }

    public RunReviews(HistoryStore store, long runId)
    {
        _store = store; RunId = runId;
        _map = store.GetReviews(runId).ToDictionary(r => r.Key, StringComparer.Ordinal);
    }

    public ReviewRecord? Get(string key) => _map.TryGetValue(key, out var r) ? r : null;
    public bool IsChecked(string key) => Get(key)?.Checked ?? false;
    public string Memo(string key) => Get(key)?.Memo ?? "";
    public string Reviewer(string key) => Get(key)?.Reviewer ?? "";
    /// <summary>いまの確認記録の写し（キー順）。出力の「確認記録」シートに使う。</summary>
    public IReadOnlyList<ReviewRecord> Records => _map.Values.OrderBy(r => r.Key, StringComparer.Ordinal).ToList();

    public int CheckedCount => _map.Values.Count(r => r.Checked);

    public void Set(string key, bool isChecked, string memo)
    {
        _store.SetReview(RunId, key, isChecked, memo);   // 保存に失敗したら例外のまま、覚えている内容は変えない
        _map[key] = new ReviewRecord(RunId, key, isChecked, memo, HistoryStore.CurrentUser, DateTime.Now);
    }

    public void SetChecked(string key, bool isChecked) => Set(key, isChecked, Memo(key));
    public void SetMemo(string key, string memo) => Set(key, IsChecked(key), memo);
}
