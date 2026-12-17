namespace MagiEngine.V6;

/// <summary>
/// [3.727.156] 全員がそろう日（族 allHands、SOFT。Kotlin <c>AllHandsRule.kt</c>）。期間（窓）ごとに、グループの全員が <see cref="AllHands.Banned"/> 以外の
/// シフトに就いている日（空きのマスは就いていない）を数え、必要日数に足りない日数を件数にする。必要日数は窓の日数で頭打ち、職員のいないグループは数えない。
/// チェッカー・評価器・差分評価が同じ式を使う。
/// </summary>
public static class AllHandsRule
{
    public static bool Present(int x, AllHands c) => x >= 0 && x < c.Banned.Length && !c.Banned[x];

    public static bool AllIn(int[][] a, int[] members, AllHands c, int j)
    {
        foreach (var i in members) if (!Present(a[i][j], c)) return false;
        return true;
    }

    public static int Deficit(int[][] a, int[] members, AllHands c)
    {
        if (members.Length == 0) return 0;
        int sum = 0;
        var w = c.Wins;
        for (int t = 0; t < w.Length; t += 3)
        {
            int ok = 0;
            for (int j = w[t]; j <= w[t + 1]; j++) if (AllIn(a, members, c, j)) ok++;
            if (ok < w[t + 2]) sum += w[t + 2] - ok;
        }
        return sum;
    }

    /// <summary>足りない窓ごとに、いちばんそろいに近い日（出勤していない人が最も少ない日、同数なら早い日）の出勤していない人のマス（直す候補）。</summary>
    public static void ViolatingCells(int[][] a, int[] members, AllHands c, Action<int, int> output)
    {
        if (members.Length == 0) return;
        var w = c.Wins;
        for (int t = 0; t < w.Length; t += 3)
        {
            int ok = 0, best = -1, bestAbsent = int.MaxValue;
            for (int j = w[t]; j <= w[t + 1]; j++)
            {
                int absent = 0;
                foreach (var i in members) if (!Present(a[i][j], c)) absent++;
                if (absent == 0) ok++;
                else if (absent < bestAbsent) { bestAbsent = absent; best = j; }
            }
            if (ok < w[t + 2] && best >= 0)
                foreach (var i in members) if (!Present(a[i][best], c)) output(i, best);
        }
    }
}
