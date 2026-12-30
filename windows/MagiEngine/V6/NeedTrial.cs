using System.Globalization;
using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>
/// 必要人数を 1 日・1 シフトだけ 1 人減らして短く解き直し、良くなる所を探す（人手が詰まっている日の試算、Kotlin <c>NeedTrial</c>）。計算だけ＝state・盤面・保存には書かない。
/// 解き直し・比べる元・良くなる境目は <see cref="RestCapTrial"/> と同じ。全部の日は試せないので、先に <see cref="Candidates"/> で <see cref="MaxSpots"/> か所にしぼる。
/// </summary>
public static class NeedTrial
{
    public const int MaxSpots = 8;

    public sealed record Spot(int Day, int Shift);

    /// <summary>1 か所分の結果。Before/After＝その日にそのシフトへ就く人数。</summary>
    public sealed record Row(Spot Spot, int Before, int After, int HardControl, int Hard, double Drop)
    {
        public bool Helps => Hard < HardControl || (Hard == HardControl && Drop >= RestCapTrial.ClearDrop);
        public int DropPercent => (int)Math.Floor(Drop * 100 + 0.5);
    }

    /// <summary>人数 1 だけを 1 人減らす。人数 2 は残す＝「今の人数でも 1 人少なくてもよい」になる。</summary>
    public static MagiState Lowered(MagiState state, Spot spot)
    {
        var n = new Problem(state).Need1[spot.Shift][spot.Day];
        return n < 1 ? state : state with
        {
            NeedDay1 = new Dictionary<string, string>(state.NeedDay1) { [$"{spot.Shift},{spot.Day}"] = (n - 1).ToString(CultureInfo.InvariantCulture) },
        };
    }

    /// <summary>
    /// 試す所。必要人数ちょうどのシフトから 1 人を外し、その日の中の付け替え（外す人は、別の仕事の人と替わってもよい）だけで
    /// 点がどれだけ減るかを量り、減りの大きい順に 1 日 1 か所ずつ選ぶ。未割当のある盤面では空。
    /// </summary>
    public static IReadOnlyList<Spot> Candidates(MagiState state, int[][] board, Func<bool>? shouldStop = null)
    {
        var p = new Problem(state);
        if (ScheduleUtil.RestShiftIndex(state) is not { } rest) return Array.Empty<Spot>();
        var screen = new DeltaScreen(p);
        var b = board.Copy2D();
        if (screen.Key(b) is not { } key0) return Array.Empty<Spot>();
        long hard0 = key0[0], w0 = key0[1];
        var covU = (long)ObjectiveWeights.Of("covU");
        var found = new List<(Spot Spot, long Gain)>();
        for (var j = 0; j < p.T; j++)
        {
            if (shouldStop?.Invoke() == true) return Array.Empty<Spot>();
            for (var k = 0; k < p.K; k++)
            {
                if (k == rest || !Bottleneck(p, k, j, b.Count(r => r[j] == k))) continue;
                var best = 0L;
                // 外した 1 人分の人員不足は、減らした設定では数えない。
                void TryOff(int u)
                {
                    var old = b[u][j];
                    foreach (var q in p.Placeable[u])
                    {
                        if (q == old || q == k || !p.MayPlaceAt(u, j, q)) continue;
                        b[u][j] = q;
                        if (screen.Key(b) is { } key && key[0] - 1 <= hard0) best = Math.Max(best, w0 - (key[1] - covU));
                    }
                    b[u][j] = old;
                }
                for (var i = 0; i < p.S; i++)
                {
                    if (b[i][j] != k || p.WishLocked(i, j)) continue;
                    TryOff(i);
                    for (var u = 0; u < p.S; u++)
                    {
                        var v = b[u][j];
                        if (u == i || v == k || v == rest || p.WishLocked(u, j) || !p.MayPlaceAt(i, j, v)) continue;
                        b[i][j] = v;
                        TryOff(u);
                        b[i][j] = k;
                    }
                }
                if (best > 0L) found.Add((new Spot(j, k), best));
            }
        }
        return found.OrderByDescending(f => f.Gain).DistinctBy(f => f.Spot.Day).Take(MaxSpots).Select(f => f.Spot).ToList();
    }

    /// <summary>必要人数ちょうどで、人数 1 を減らすと 1 人外せるようになる所か。</summary>
    private static bool Bottleneck(Problem p, int k, int j, int got)
    {
        var n1 = p.Need1[k][j];
        var n2 = p.Use2 ? p.Need2[k][j] : -1;
        return n1 >= 1 && got == n1 && (n2 < 0 || n2 >= n1);
    }

    public static Row? TrySpot(MagiState state, int[][] board, Spot spot, ViolationReport control, RestCapTrial.Solver solver)
    {
        var s2 = Lowered(state, spot);
        if (solver(s2, new Problem(s2), board, UnifiedViolationChecker.Check(s2, board)) is not { } r) return null;
        var drop = control.WeightedScore > 0.0 ? (control.WeightedScore - r.Report.WeightedScore) / control.WeightedScore : 0.0;
        return new Row(spot, board.Count(x => x[spot.Day] == spot.Shift), r.Board.Count(x => x[spot.Day] == spot.Shift), control.Hard, r.Report.Hard, drop);
    }
}
