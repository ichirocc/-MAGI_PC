namespace MagiEngine.V6;

/// <summary>
/// [HF507] c3 run-mode helpers — faithful port of <c>C3Run.kt</c>. For a non-forbidden
/// single-shift c3 sequence (e.g. wanting a run of L consecutive days of shift k), the penalty
/// is the run deficit "sum over runs of max(0, L - r)" rather than the per-window count. Used by
/// the checker (<see cref="ViolationChecker"/>), <see cref="Evaluator"/>, and
/// <see cref="DeltaEvaluator"/> so all three agree on this family's dual-mode evaluation.
/// </summary>
public static class C3Run
{
    /// <summary>True iff <paramref name="seq"/> is a non-empty run of the same shift index.</summary>
    public static bool IsSingleShiftSeq(int[] seq)
    {
        if (seq.Length == 0) return false;
        for (int l = 1; l < seq.Length; l++) if (seq[l] != seq[0]) return false;
        return true;
    }

    /// <summary>
    /// Run deficit for staff <paramref name="i"/>'s row over shift <paramref name="k"/> wanting
    /// runs of length <paramref name="lLen"/>: scan consecutive assigned days; each run of length
    /// r (1 &lt;= r &lt; lLen) adds (lLen - r).
    /// </summary>
    public static long RowDeficit(int[][] a, int i, int k, int lLen)
    {
        var row = a[i];
        int t = row.Length;
        long sub = 0;
        int r = 0;
        int j = 0;
        while (j <= t)
        {
            bool on = j < t && row[j] == k;
            if (on)
            {
                r++;
            }
            else if (r > 0)
            {
                int d = lLen - r;
                if (d > 0) sub += d;
                r = 0;
            }
            j++;
        }
        return sub;
    }

    /// <summary>職員の行 <paramref name="row"/> で、日 <paramref name="js"/> から <paramref name="seq"/> がそのまま並んでいるか（Kotlin <c>C3Run.matchAt</c>）。</summary>
    public static bool MatchAt(int[] row, int js, int[] seq)
    {
        for (int l = 0; l < seq.Length; l++) if (row[js + l] != seq[l]) return false;
        return true;
    }

    /// <summary><paramref name="list"/> のうち、<paramref name="seq"/> と同じシフトで始まる複数シフトの並び（自身を含む）の添字（Kotlin <c>C3Run.coverRules</c>）。</summary>
    public static int[] CoverRules(IReadOnlyList<C3> list, int[] seq)
    {
        var res = new List<int>();
        for (int e = 0; e < list.Count; e++) if (IsCover(list[e].Seq, seq[0])) res.Add(e);
        return res.ToArray();
    }

    private static bool IsCover(int[] s, int first) => s.Length > 0 && s[0] == first && !IsSingleShiftSeq(s);

    /// <summary>日 <paramref name="js"/> が、「シフト <paramref name="first"/> で始まる複数シフトの並び」のどれかが完成した窓の中（先頭の日を含む）にあるか。</summary>
    private static bool Covered(int[] row, int js, int first, IReadOnlyList<C3> list)
    {
        for (int e = 0; e < list.Count; e++)
        {
            var s = list[e].Seq;
            if (!IsCover(s, first)) continue;
            for (int l = 0; l < s.Length; l++)
            {
                int st = js - l;
                if (st >= 0 && st + s.Length <= row.Length && MatchAt(row, st, s)) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 複数シフトの推奨の並び（c3・c3m）で、日 <paramref name="js"/> の窓を 1 件と数えるか: 先頭が一致して並び全体は一致しない窓。
    /// ただし、同じ族 <paramref name="list"/>（<paramref name="seq"/> を含む）で同じシフトから始まる並びが完成した窓の中は数えない
    /// （Kotlin <c>C3Run.wantFires</c>、自分の並び＝Android 3.727.102、別の並び＝3.727.177）。
    /// </summary>
    public static bool WantFires(int[] row, int js, int[] seq, IReadOnlyList<C3> list) =>
        row[js] == seq[0] && !Covered(row, js, seq[0], list);

    /// <summary><see cref="WantFires"/> のビット版の部品: 開始日の集合 <paramref name="full"/> で完成した長さ <paramref name="d"/> の窓に入る日の集合（先頭の日を含む）。</summary>
    public static long CoverMask(long full, int d)
    {
        long covered = 0L;
        for (int l = 0; l < d; l++) covered |= full << l;
        return covered;
    }
}
