using System.Text.Json;
using Microsoft.Data.Sqlite;
using Tally.Core.Matching;
using Tally.Core.Models;

namespace Tally.Core.History;

public sealed record RunSummary(long Id, string Preset, DateTime At, string FileA, string FileB,
    int Match, int Diff, int AOnly, int BOnly, int Review);

/// <summary>保存された結果の1行。再表示と「前回との差」に使う。</summary>
public sealed record StoredRow(int Index, string Key, Verdict Verdict, string Reason, List<StoredCell> Cells);

public sealed record StoredCell(string Name, string A, string B, bool IsDiff);

public sealed record ReviewRecord(long RunId, string Key, bool Checked, string Memo, string Reviewer, DateTime At);

/// <summary>前回結果との比較での状態。</summary>
public enum PreviousStatus { New, Continuing }

/// <summary>履歴（実行結果）、確認済み管理、既知の差異をSQLiteで保存する。</summary>
public sealed class HistoryStore : IDisposable
{
    private readonly SqliteConnection _db;

    public HistoryStore(string dbPath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(dbPath));
        if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
        // 常駐の監視と画面など、複数のプロセスが同じ履歴を開くことがあるため、書き込み中は待つ
        _db = new SqliteConnection($"Data Source={dbPath};Default Timeout=15");
        _db.Open();
        Exec("""
            CREATE TABLE IF NOT EXISTS runs(
              id INTEGER PRIMARY KEY AUTOINCREMENT, preset TEXT NOT NULL, at TEXT NOT NULL,
              file_a TEXT NOT NULL, file_b TEXT NOT NULL,
              n_match INTEGER, n_diff INTEGER, n_aonly INTEGER, n_bonly INTEGER, n_review INTEGER);
            CREATE TABLE IF NOT EXISTS rows(
              run_id INTEGER NOT NULL, idx INTEGER NOT NULL, key TEXT NOT NULL, verdict INTEGER NOT NULL,
              reason TEXT NOT NULL, detail TEXT NOT NULL, PRIMARY KEY(run_id, idx));
            CREATE INDEX IF NOT EXISTS ix_rows_key ON rows(run_id, key);
            CREATE TABLE IF NOT EXISTS reviews(
              run_id INTEGER NOT NULL, key TEXT NOT NULL, checked INTEGER NOT NULL, memo TEXT NOT NULL,
              reviewer TEXT NOT NULL, at TEXT NOT NULL, PRIMARY KEY(run_id, key));
            CREATE TABLE IF NOT EXISTS known_diffs(
              preset TEXT NOT NULL, key TEXT NOT NULL, signature TEXT NOT NULL, note TEXT NOT NULL,
              reviewer TEXT NOT NULL, at TEXT NOT NULL, PRIMARY KEY(preset, key));
            """);
    }

    public void Dispose() => _db.Dispose();

    private void Exec(string sql, params (string, object?)[] p)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in p) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private static string Iso(DateTime d) => d.ToString("yyyy-MM-ddTHH:mm:ss");

    /// <summary>確認者名。WindowsのユーザーIDを自動で記録する。</summary>
    public static string CurrentUser => Environment.UserName;

    // ---- 履歴 ----

    /// <summary>
    /// 履歴に行ごとの内容を保存するか。一致した行（理由なし）は件数だけ保存し、中身は残さない（10万行で履歴が100MB を超えるため）。
    /// 一致でも、手動対応・既知の差異のように理由のある行は、あとで見直すので保存する（あいまい一致で確定した行は要確認なので、これとは別に保存される）。前方・後方・部分一致で値が同じだった一致の行は理由が付かないため、対応の中身も保存しない。
    /// </summary>
    public static bool IsStored(RowResult r) => r.Verdict != Verdict.Match || r.Reason.Length > 0;

    public long SaveRun(string preset, DateTime at, Table a, Table b, MatchConfig cfg, MatchResult result)
    {
        using var tx = _db.BeginTransaction();
        long id;
        using (var cmd = _db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO runs(preset,at,file_a,file_b,n_match,n_diff,n_aonly,n_bonly,n_review)
                VALUES($p,$at,$a,$b,$m,$d,$ao,$bo,$r); SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$p", preset);
            cmd.Parameters.AddWithValue("$at", Iso(at));
            cmd.Parameters.AddWithValue("$a", a.Name);
            cmd.Parameters.AddWithValue("$b", b.Name);
            cmd.Parameters.AddWithValue("$m", result.Count(Verdict.Match));
            cmd.Parameters.AddWithValue("$d", result.Count(Verdict.Diff));
            cmd.Parameters.AddWithValue("$ao", result.Count(Verdict.AOnly));
            cmd.Parameters.AddWithValue("$bo", result.Count(Verdict.BOnly));
            cmd.Parameters.AddWithValue("$r", result.Count(Verdict.NeedsReview));
            id = (long)cmd.ExecuteScalar()!;
        }
        for (var i = 0; i < result.Rows.Count; i++)
        {
            var rr = result.Rows[i];
            if (!IsStored(rr)) continue;   // 番号（idx）は結果の中の元の位置のまま。欠番は読み出しに影響しない
            using var cmd = _db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO rows(run_id,idx,key,verdict,reason,detail) VALUES($r,$i,$k,$v,$why,$d)";
            cmd.Parameters.AddWithValue("$r", id);
            cmd.Parameters.AddWithValue("$i", i);
            cmd.Parameters.AddWithValue("$k", rr.Key);
            cmd.Parameters.AddWithValue("$v", (int)rr.Verdict);
            cmd.Parameters.AddWithValue("$why", rr.Reason);
            cmd.Parameters.AddWithValue("$d", JsonSerializer.Serialize(Cells(a, b, cfg, rr)));
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        return id;
    }

    private static List<StoredCell> Cells(Table a, Table b, MatchConfig cfg, RowResult rr)
    {
        var list = new List<StoredCell>();
        for (var p = 0; p < cfg.Pairs.Count; p++)
        {
            var pair = cfg.Pairs[p];
            list.Add(new StoredCell(pair.Name,
                rr.RowA is { } ia ? a.Cell(ia, pair.ColA) : "", rr.RowB is { } ib ? b.Cell(ib, pair.ColB) : "",
                rr.DiffPairs.Contains(p)));
        }
        return list;
    }

    public IReadOnlyList<RunSummary> ListRuns(string? preset = null, int limit = 100)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = $"SELECT id,preset,at,file_a,file_b,n_match,n_diff,n_aonly,n_bonly,n_review FROM runs {(preset != null ? "WHERE preset=$p" : "")} ORDER BY id DESC LIMIT $n";
        if (preset != null) cmd.Parameters.AddWithValue("$p", preset);
        cmd.Parameters.AddWithValue("$n", limit);
        var list = new List<RunSummary>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new RunSummary(r.GetInt64(0), r.GetString(1), DateTime.Parse(r.GetString(2)), r.GetString(3), r.GetString(4),
                r.GetInt32(5), r.GetInt32(6), r.GetInt32(7), r.GetInt32(8), r.GetInt32(9)));
        return list;
    }

    /// <summary>過去の結果を再表示用に読み出す。</summary>
    public IReadOnlyList<StoredRow> LoadRows(long runId)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT idx,key,verdict,reason,detail FROM rows WHERE run_id=$r ORDER BY idx";
        cmd.Parameters.AddWithValue("$r", runId);
        var list = new List<StoredRow>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new StoredRow(r.GetInt32(0), r.GetString(1), (Verdict)r.GetInt32(2), r.GetString(3),
                JsonSerializer.Deserialize<List<StoredCell>>(r.GetString(4)) ?? new()));
        return list;
    }

    /// <summary>保存期間を過ぎた履歴を削除する（確認記録も一緒に消す）。途中で失敗しても、行・確認記録・実行記録がばらばらに残らないよう、まとめて行う。</summary>
    public int PurgeOlderThan(DateTime cutoff)
    {
        using var tx = _db.BeginTransaction();
        var n = ExecIn(tx, "DELETE FROM rows WHERE run_id IN (SELECT id FROM runs WHERE at < $c)", ("$c", Iso(cutoff)));
        ExecIn(tx, "DELETE FROM reviews WHERE run_id IN (SELECT id FROM runs WHERE at < $c)", ("$c", Iso(cutoff)));
        var runs = ExecIn(tx, "DELETE FROM runs WHERE at < $c", ("$c", Iso(cutoff)));
        tx.Commit();
        return runs;
    }

    /// <summary>1件の履歴を、行・確認記録ごと削除する。</summary>
    public void DeleteRun(long runId)
    {
        using var tx = _db.BeginTransaction();
        ExecIn(tx, "DELETE FROM rows WHERE run_id=$i", ("$i", runId));
        ExecIn(tx, "DELETE FROM reviews WHERE run_id=$i", ("$i", runId));
        ExecIn(tx, "DELETE FROM runs WHERE id=$i", ("$i", runId));
        tx.Commit();
    }

    private int ExecIn(SqliteTransaction tx, string sql, params (string, object?)[] p)
    {
        using var cmd = _db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (n, v) in p) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return cmd.ExecuteNonQuery();
    }

    // ---- 確認済み管理 ----

    public void SetReview(long runId, string key, bool isChecked, string memo)
    {
        Exec("""
            INSERT INTO reviews(run_id,key,checked,memo,reviewer,at) VALUES($r,$k,$c,$m,$u,$at)
            ON CONFLICT(run_id,key) DO UPDATE SET checked=$c, memo=$m, reviewer=$u, at=$at
            """, ("$r", runId), ("$k", key), ("$c", isChecked ? 1 : 0), ("$m", memo), ("$u", CurrentUser), ("$at", Iso(DateTime.Now)));
    }

    public IReadOnlyList<ReviewRecord> GetReviews(long runId)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT key,checked,memo,reviewer,at FROM reviews WHERE run_id=$r ORDER BY key";
        cmd.Parameters.AddWithValue("$r", runId);
        var list = new List<ReviewRecord>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(new ReviewRecord(runId, r.GetString(0), r.GetInt32(1) == 1, r.GetString(2), r.GetString(3), DateTime.Parse(r.GetString(4))));
        return list;
    }

    // ---- 既知の差異 ----

    /// <summary>差異の内容（相違した列とA・Bの値）。内容が変われば既知扱いにしないための印。</summary>
    public static string Signature(IEnumerable<StoredCell> cells) =>
        string.Join("|", cells.Where(c => c.IsDiff).Select(c => $"{c.Name}:{c.A}→{c.B}"));

    public void MarkKnown(string preset, string key, string signature, string note) =>
        Exec("""
            INSERT INTO known_diffs(preset,key,signature,note,reviewer,at) VALUES($p,$k,$s,$n,$u,$at)
            ON CONFLICT(preset,key) DO UPDATE SET signature=$s, note=$n, reviewer=$u, at=$at
            """, ("$p", preset), ("$k", key), ("$s", signature), ("$n", note), ("$u", CurrentUser), ("$at", Iso(DateTime.Now)));

    public void UnmarkKnown(string preset, string key) =>
        Exec("DELETE FROM known_diffs WHERE preset=$p AND key=$k", ("$p", preset), ("$k", key));

    /// <summary>
    /// 既知の差異としてマークされ、かつ差異の内容が同じ相違行を、一致扱いに置き換える。
    /// 内容が変わっていれば相違のまま残す。置き換えた件数を返す。
    /// </summary>
    public int ApplyKnown(string preset, Table a, Table b, MatchConfig cfg, MatchResult result)
    {
        var known = new Dictionary<string, string>();
        using (var cmd = _db.CreateCommand())
        {
            cmd.CommandText = "SELECT key,signature FROM known_diffs WHERE preset=$p";
            cmd.Parameters.AddWithValue("$p", preset);
            using var r = cmd.ExecuteReader();
            while (r.Read()) known[r.GetString(0)] = r.GetString(1);
        }
        var n = 0;
        for (var i = 0; i < result.Rows.Count; i++)
        {
            var rr = result.Rows[i];
            if (rr.Verdict != Verdict.Diff || !known.TryGetValue(rr.Key, out var sig)) continue;
            if (Signature(Cells(a, b, cfg, rr)) != sig) continue;
            result.Rows[i] = new RowResult { Verdict = Verdict.Match, Key = rr.Key, RowA = rr.RowA, RowB = rr.RowB, Reason = "既知の差異" };
            n++;
        }
        return n;
    }

    // ---- 前回との差 ----

    /// <summary>
    /// 同じプリセットの前回結果と比べ、「前回も指摘された行」と「今回新たに出た指摘」を区別する。
    /// 戻り値はキー→状態（一致の行は含まない）。前回が無ければ null。
    /// </summary>
    public Dictionary<string, PreviousStatus>? CompareWithPrevious(string preset, long currentRunId)
    {
        long? prev = null;
        using (var cmd = _db.CreateCommand())
        {
            cmd.CommandText = "SELECT id FROM runs WHERE preset=$p AND id<$c ORDER BY id DESC LIMIT 1";
            cmd.Parameters.AddWithValue("$p", preset);
            cmd.Parameters.AddWithValue("$c", currentRunId);
            var o = cmd.ExecuteScalar();
            if (o != null) prev = (long)o;
        }
        if (prev == null) return null;
        var before = LoadRows(prev.Value).Where(r => r.Verdict != Verdict.Match).Select(r => (r.Key, r.Verdict)).ToHashSet();
        var map = new Dictionary<string, PreviousStatus>();
        foreach (var r in LoadRows(currentRunId).Where(r => r.Verdict != Verdict.Match))
            map[r.Key] = before.Contains((r.Key, r.Verdict)) ? PreviousStatus.Continuing : PreviousStatus.New;
        return map;
    }
}
