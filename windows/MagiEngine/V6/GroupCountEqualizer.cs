using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>
/// グループ内の回数を、採点の fair と同じ物差しでそろえる（Kotlin <c>GroupCountEqualizer</c>、Android 3.727.115・3.727.125。希望の反映と同じく利用者が押して上書きする操作）。
/// 手は同じ日の 2 人のシフトの入れ替え＝日ごとのシフト別人数は変わらない。1 組ずつの段は同じグループの 2 人だけ、焼きなましは別のグループの人とも入れ替える。
/// ずれは採点の fair と同じ値（<see cref="ScheduleUtil.FairDevOfBucket"/>）。最も減る入れ替えから当てる。希望・手動固定のマス、置けないシフト、
/// 個人の範囲から外れる手、必須違反が増える手は当てない。1 組ずつ当てて止まったら、月全体（2 人・3 人・前後 2 日）の入れ替えを焼きなましで探す
/// （<see cref="Anneal"/>、Android 3.727.118）。回数を固定してほかの違反を減らす組み直しは <see cref="ResolveKeepingCounts"/>（CP-SAT、Android 3.727.124）。
/// </summary>
public static class GroupCountEqualizer
{
    /// <summary>NoTarget＝選んだシフトにそろえる対象の (グループ,シフト) が 1 つも無かった（2 人以上で比べる組が無い＝何もしていない）。
    /// 「対象はあるがこれ以上そろえられない」（Swaps=0）と呼び出し側が見分けるための印（Android 3.727.165）。</summary>
    public sealed record Result(int[][] Schedule, int Swaps, long SpreadBefore, long SpreadAfter, bool NoTarget = false);

    private const int AnnealIters = 400_000;
    /// <summary>［ブースト］の焼きなましの手数（Android 3.727.160）。時間は既定の 40 万手の約 4 倍。</summary>
    public const int BoostAnnealIters = 2_000_000;
    private const int AnnealRuns = 3;

    /// <summary>
    /// 1 組ずつの入れ替えでは範囲や禁止の並びにかかって進めないとき用の焼きなまし（月全体、同じグループの 2 人の入れ替え・3 人の回し・前後 2 日をまとめた入れ替え）。
    /// 途中は個人の範囲を外れても必須が増えてもよい（罰として数える）が、採るのは「各 (職員,シフト) の範囲からの外れ量が元以下・
    /// 必須が元以下」の盤面のうち、目標からのずれがいちばん小さいものだけ。よりそろった盤面が見つかれば <paramref name="work"/> を書き換えて true。
    /// </summary>
    private static bool Anneal(Problem p, int[][] work, int[][] cnt0, int[]?[][] elig, int iters, long seed, bool fastCool, Func<bool>? shouldStop = null)
    {
        // 手は 1 手ごとに無作為に作る（全部を先に並べると 30 人・31 日で数十万件になる）: 2 人の同じ日の入れ替え・3 人の回し・
        // 同じ 2 人の前後 2 日をまとめた入れ替えを等しい割合で。1 人目はグループから、相手は半分は同じグループ・半分は誰でも
        // （同じグループの中だけでは禁止の並びや希望で動けない回数を、別のグループの人との入れ替えで動かす、Android 3.727.122）。
        // 希望・手動固定のマスに当たる手は捨てる。日ごとの人数は変わらない。
        var groups = p.GroupMembers.Where(m => m.Length >= 2).ToArray();
        if (groups.Length == 0 || p.T == 0) return false;
        var pairW = groups.Select(m => m.Length * (m.Length - 1) / 2).ToArray();
        var pairTotal = pairW.Sum();
        var cnt = cnt0.Select(r => (int[])r.Clone()).ToArray();
        int Lo(int i, int k) => p.RangeLo[i][k] == int.MinValue ? 0 : p.RangeLo[i][k];
        int Out(int i, int k, int n) => Math.Max(0, Lo(i, k) - n) + (p.RangeHi[i][k] == int.MaxValue ? 0 : Math.Max(0, n - p.RangeHi[i][k]));
        var out0 = Enumerable.Range(0, p.S).Select(i => Enumerable.Range(0, p.K).Select(k => Out(i, k, cnt[i][k])).ToArray()).ToArray();
        var groupOf = new int[p.S]; Array.Fill(groupOf, -1);
        for (var g = 0; g < p.GroupMembers.Length; g++) foreach (var i in p.GroupMembers[g]) groupOf[i] = g;
        int Excess(int i, int k, int n) => Math.Max(0, Out(i, k, n) - out0[i][k]);   // 範囲の外れ量のうち元を超えた分
        var devCur = 0.0;
        for (var g = 0; g < elig.Length; g++) for (var k = 0; k < p.K; k++) if (elig[g][k] is not null) devCur += GroupDev(p, g, k, cnt);
        int[] tg = new int[24], tk = new int[24];   // この手で変わる (グループ,シフト)
        var exCur = 0;
        var hardCur = 0;   // 元からの必須の増減
        var cur = work.Copy2D();
        var bits = C3nBitScan.Usable(p);   // 64 日以内＝禁止の並びをビットで数える（30 人・31 日が業務の上限）
        var masks = bits ? Enumerable.Range(0, p.S).Select(i => C3nBitScan.BuildRowMask(p, cur[i])).ToArray() : Array.Empty<long[]>();
        var old2 = new[] { new int[2], new int[2] }; var old3 = new[] { new int[3], new int[3] };   // 日ごとの元の値（2 人・3 人）
        var locked = new bool[p.S * p.T];   // 希望・手動固定（毎手引くと重い）
        for (var c = 0; c < locked.Length; c++) locked[c] = p.WishLocked(c / p.T, c % p.T);
        int[] who2 = new int[2], who3 = new int[3], day1 = new int[1], day2 = new int[2];
        var bestDev = devCur;
        int[][]? best = null;
        var rnd = new JavaRandom(seed);
        const double t0 = 1.0, t1 = 0.02, wEx = 2.0, wHard = 20.0;
        var cool = Math.Pow(t1 / t0, 1.0 / iters); var temp = t0;
        int[] ci2 = new int[12], ck = new int[12], cd = new int[12];   // この手での (職員,シフト) ごとの回数の増減
        for (var step = 0; step < iters; step++)
        {
            if ((step & 1023) == 0 && shouldStop?.Invoke() == true) break;   // 停止の合図を約 1,000 手ごとに見る（それまでの最良は残す）
            temp *= cool;
            var gi = rnd.NextInt(pairTotal); var g = 0;
            while (gi >= pairW[g]) { gi -= pairW[g]; g++; }
            var m = groups[g];
            var kind = rnd.NextInt(3);
            var n = kind == 1 && m.Length >= 3 ? 3 : 2;
            var who = n == 2 ? who2 : who3;
            who[0] = m[rnd.NextInt(m.Length)];
            var wide = rnd.NextBoolean();   // 相手を誰からでも選ぶ
            int Pick() => wide ? rnd.NextInt(p.S) : m[rnd.NextInt(m.Length)];
            do { who[1] = Pick(); } while (who[1] == who[0]);
            if (n == 3) do { who[2] = Pick(); } while (who[2] == who[0] || who[2] == who[1]);
            var d1 = rnd.NextInt(p.T);
            int[] days;
            if (kind == 2 && p.T >= 2)
            {
                int d2;
                do { d2 = rnd.NextInt(p.T); } while (d2 == d1);
                day2[0] = d1; day2[1] = d2; days = day2;
            }
            else { day1[0] = d1; days = day1; }
            var lockHit = false;
            foreach (var d in days) for (var t = 0; t < n; t++) if (locked[who[t] * p.T + d]) lockHit = true;
            if (lockHit) continue;
            bool ok = true, moved = false; var nc = 0;
            foreach (var d in days)
            {
                for (var t = 0; t < n; t++)
                {
                    int from = cur[who[t]][d], to = cur[who[(t + 1) % n]][d];
                    if (from < 0 || from >= p.K || to < 0 || to >= p.K) { ok = false; break; }
                    if (from == to) continue;
                    if (!p.MayPlaceAt(who[t], d, to)) { ok = false; break; }
                    for (var q = 0; q < 2; q++)
                    {
                        int i = who[t], k = q == 0 ? from : to, dd = q == 0 ? -1 : 1;
                        var e = 0;
                        while (e < nc && !(ci2[e] == i && ck[e] == k)) e++;
                        if (e == nc) { ci2[nc] = i; ck[nc] = k; cd[nc] = 0; nc++; }
                        cd[e] += dd;
                    }
                    moved = true;
                }
                if (!ok) break;
            }
            if (!ok || !moved) continue;
            var dDev = 0.0; var dEx = 0;
            for (var e = 0; e < nc; e++)
            {
                int i = ci2[e], k = ck[e], dd = cd[e];
                if (dd == 0) continue;
                dEx += Excess(i, k, cnt[i][k] + dd) - Excess(i, k, cnt[i][k]);
            }
            var nt = 0;
            for (var e = 0; e < nc; e++)
            {
                int gg = groupOf[ci2[e]], k = ck[e];
                if (cd[e] == 0 || gg < 0 || elig[gg][k] is null) continue;
                var seen = false;
                for (var q = 0; q < nt; q++) if (tg[q] == gg && tk[q] == k) seen = true;
                if (!seen) { tg[nt] = gg; tk[nt] = k; nt++; }
            }
            if (nt > 0)
            {
                for (var q = 0; q < nt; q++) dDev -= GroupDev(p, tg[q], tk[q], cnt);
                for (var e = 0; e < nc; e++) cnt[ci2[e]][ck[e]] += cd[e];
                for (var q = 0; q < nt; q++) dDev += GroupDev(p, tg[q], tk[q], cnt);
                for (var e = 0; e < nc; e++) cnt[ci2[e]][ck[e]] -= cd[e];
            }
            // その場で当てて、必須の差は変わった日だけ数える（同じ日の並べ替え＝日の人数は不変。2 日は 1 日ずつ当てて足す）
            var dHard = 0;
            for (var di = 0; di < days.Length; di++)
            {
                var d = days[di]; var o = (n == 2 ? old2 : old3)[di];
                for (var t = 0; t < n; t++) o[t] = cur[who[t]][d];
                for (var t = 0; t < n; t++)
                {
                    cur[who[t]][d] = o[(t + 1) % n];
                    if (bits) C3nBitScan.Move(p, masks[who[t]], d, o[t], o[(t + 1) % n]);
                }
                dHard += bits ? HardDelta.SameDayPermutationDeltaBits(p, cur, masks, d, who, o) : HardDelta.SameDayPermutationDelta(p, cur, d, who, o);
            }
            var df = dDev + wEx * dEx + wHard * dHard;
            if (df <= 0 || rnd.NextDouble() < Math.Exp(-df / temp))
            {
                for (var e = 0; e < nc; e++) cnt[ci2[e]][ck[e]] += cd[e];
                devCur += dDev; exCur += dEx; hardCur += dHard;
                if (exCur == 0 && hardCur <= 0 && devCur < bestDev - 1e-9)
                {
                    bestDev = devCur;
                    best ??= Enumerable.Range(0, p.S).Select(_ => new int[p.T]).ToArray();
                    for (var i = 0; i < p.S; i++) Array.Copy(cur[i], best[i], p.T);
                }
            }
            else
                for (var di = days.Length - 1; di >= 0; di--)
                {
                    var d = days[di]; var o = (n == 2 ? old2 : old3)[di];
                    for (var t = 0; t < n; t++)
                    {
                        if (bits) C3nBitScan.Move(p, masks[who[t]], d, cur[who[t]][d], o[t]);
                        cur[who[t]][d] = o[t];
                    }
                }
            if (fastCool) temp *= cool;   // 速く冷やす＝有効な手で 2 回（Android 3.727.125）
        }
        if (best is null) return false;
        for (var i = 0; i < p.S; i++) Array.Copy(best[i], work[i], p.T);
        return true;
    }

    /// <summary><see cref="DropIdleSwaps"/> がまとめて戻す入れ替えの単位の数の上限（1 つ戻すと個人の範囲を外れるとき、打ち消す単位を足していく深さ＋1）。</summary>
    private const int DropChainUnits = 4;
    /// <summary><see cref="DropIdleSwaps"/> の「まとめて戻す」試行の回数の上限（暴走の歯止め）。</summary>
    private const int DropChainTries = 20_000;

    /// <summary>
    /// そろえた盤面 <paramref name="bb"/> から、そろえる対象のずれに効いていない入れ替えを押す前の盤面 <paramref name="baseSched"/> へ戻す
    /// （bb を書き換え、戻したマスの数を返す。Kotlin <c>dropIdleSwaps</c>、Android 3.727.167）。
    /// 焼きなましは対象の回数を変えない手も必ず受理し、最良盤面は盤面全体の写し＝選んだシフトと無関係なマスも入れ替わって返る。
    /// 戻す単位は「同じ日の中で閉じた入れ替え」（2 人の交換・3 人以上の回し）＝戻しても日ごとのシフト別人数は変わらない。
    /// 戻すのは、そろえる対象のずれが増えず・各 (職員,シフト) の範囲からの外れ量が増えず・必須が増えない単位だけ。1 つでは個人の範囲を
    /// 外れる単位は、その回数を打ち消す別の単位と合わせて（<see cref="DropChainUnits"/> 個まで）、ずれ・必須で戻せない単位は同じ人を含む別の単位と
    /// 2 つで試す。順は日→職員の昇順で固定（乱数なし＝決定的）。
    /// </summary>
    internal static int DropIdleSwaps(Problem p, int[][] baseSched, int[][] bb, int[]?[][] elig, Func<bool>? shouldStop = null)
    {
        var units = new List<int[]>();   // 単位ごとのマス（職員×T＋日）
        for (var d = 0; d < p.T; d++)
        {
            var changed = Enumerable.Range(0, p.S).Where(i => baseSched[i][d] != bb[i][d]).ToArray();
            if (changed.Length == 0) continue;
            var used = new bool[p.S];
            int First(Func<int, bool> hit) { foreach (var x in changed) if (hit(x)) return x; return -1; }
            foreach (var a in changed)   // 2 人の交換を先に（いちばん小さい単位）
            {
                if (used[a]) continue;
                var b = First(x => x > a && !used[x] && baseSched[x][d] == bb[a][d] && bb[x][d] == baseSched[a][d]);
                if (b < 0) continue;
                used[a] = true; used[b] = true;
                units.Add(new[] { a * p.T + d, b * p.T + d });
            }
            foreach (var s in changed)   // 残りは回し: 行き先のシフトを元に持っていた人をたどり、閉じたところで 1 単位に切る
            {
                if (used[s]) continue;
                var path = new List<int> { s }; used[s] = true;
                while (path.Count > 0)
                {
                    var to = bb[path[^1]][d];
                    var q = path.FindIndex(x => baseSched[x][d] == to);
                    if (q >= 0)
                    {
                        units.Add(path.Skip(q).Select(x => x * p.T + d).ToArray());
                        path.RemoveRange(q, path.Count - q);
                    }
                    else
                    {
                        var nx = First(x => !used[x] && baseSched[x][d] == to);
                        if (nx < 0) break;   // 閉じない残りは戻さない
                        used[nx] = true; path.Add(nx);
                    }
                }
            }
        }
        if (units.Count == 0) return 0;
        var cnt = Counts(p, bb);
        int Out(int i, int k, int n)
        {
            var lo = p.RangeLo[i][k] == int.MinValue ? 0 : p.RangeLo[i][k]; var hi = p.RangeHi[i][k];
            return Math.Max(0, lo - n) + (hi == int.MaxValue ? 0 : Math.Max(0, n - hi));
        }
        var groupOf = new int[p.S]; Array.Fill(groupOf, -1);
        for (var g = 0; g < p.GroupMembers.Length; g++) foreach (var i in p.GroupMembers[g]) groupOf[i] = g;
        var prev = bb.Copy2D();   // 必須の差を数える相手（戻すたびに追従させる）
        var done = new bool[units.Count];
        var reverted = 0;
        int failI = 0, failK = 0; var failUp = false;   // 範囲で戻せなかった (職員,シフト) と、回数が上限を超える側か
        // cells をまとめて戻せるなら戻して 0。戻せないときは理由: 1＝個人の範囲、2＝ずれ、3＝必須。
        int TryRevert(int[] cells)
        {
            var touched = new List<(int X, int Out)>();   // 回数の変わる (職員×K＋シフト) と、戻す前の範囲からの外れ量（見つけた順）
            void Touch(int i, int k)
            {
                var x = i * p.K + k;
                foreach (var t in touched) if (t.X == x) return;
                touched.Add((x, Out(i, k, cnt[i][k])));
            }
            foreach (var c in cells) { int i = c / p.T, d = c % p.T; Touch(i, bb[i][d]); Touch(i, baseSched[i][d]); }
            void ToBase() { foreach (var c in cells) { int i = c / p.T, d = c % p.T; cnt[i][bb[i][d]]--; cnt[i][baseSched[i][d]]++; } }
            void ToCur() { foreach (var c in cells) { int i = c / p.T, d = c % p.T; cnt[i][bb[i][d]]++; cnt[i][baseSched[i][d]]--; } }
            ToBase();
            foreach (var (x, o) in touched)
            {
                int i = x / p.K, k = x % p.K;
                if (Out(i, k, cnt[i][k]) > o)
                {
                    failI = i; failK = k; failUp = p.RangeHi[i][k] != int.MaxValue && cnt[i][k] > p.RangeHi[i][k];
                    ToCur(); return 1;
                }
            }
            var buckets = new List<int>();   // ずれの変わりうる (グループ×K＋シフト)
            foreach (var (x, _) in touched)
            {
                int g = groupOf[x / p.K], k = x % p.K;
                if (g >= 0 && elig[g][k] is not null && !buckets.Contains(g * p.K + k)) buckets.Add(g * p.K + k);
            }
            if (buckets.Count > 0)
            {
                var after = 0.0; foreach (var b in buckets) after += GroupDev(p, b / p.K, b % p.K, cnt);
                ToCur();
                var before = 0.0; foreach (var b in buckets) before += GroupDev(p, b / p.K, b % p.K, cnt);
                if (after > before + 1e-9) return 2;
                ToBase();
            }
            foreach (var c in cells) bb[c / p.T][c % p.T] = baseSched[c / p.T][c % p.T];
            if (HardDelta.Delta(p, prev, bb) > 0)
            {
                foreach (var c in cells) bb[c / p.T][c % p.T] = prev[c / p.T][c % p.T];
                ToCur(); return 3;
            }
            foreach (var c in cells) prev[c / p.T][c % p.T] = bb[c / p.T][c % p.T];
            reverted += cells.Length;
            return 0;
        }
        var tries = DropChainTries;
        // 単位の組 set をまとめて戻す。戻せなければ、あと more 個まで単位を足して試す。
        bool Chain(int[] set, int more)
        {
            var why = TryRevert(set.SelectMany(u => units[u]).ToArray());
            if (why == 0) { foreach (var u in set) done[u] = true; return true; }
            if (more == 0 || --tries <= 0 || shouldStop?.Invoke() == true) return false;
            if (why == 1)   // 個人の範囲: その (職員,シフト) の回数を逆へ動かす単位を足す
            {
                int i = failI, k = failK; var up = failUp;
                for (var v = 0; v < units.Count; v++)
                {
                    if (done[v] || set.Contains(v)) continue;
                    if (!units[v].Any(c => c / p.T == i && (up ? bb[i][c % p.T] == k : baseSched[i][c % p.T] == k))) continue;
                    if (Chain(set.Append(v).ToArray(), more - 1)) return true;
                }
            }
            else if (set.Length == 1)   // ずれ・必須: 同じ人を含む単位と 2 つで
            {
                var u = set[0];
                for (var v = 0; v < units.Count; v++)
                {
                    if (done[v] || v == u) continue;
                    if (!units[u].Any(a => units[v].Any(b => a / p.T == b / p.T))) continue;
                    if (Chain(new[] { u, v }, 0)) return true;
                }
            }
            return false;
        }
        var again = true;
        while (again && shouldStop?.Invoke() != true)
        {
            again = false;
            for (var u = 0; u < units.Count; u++) if (!done[u] && TryRevert(units[u]) == 0) { done[u] = true; again = true; }   // まず 1 つずつ（安い）
            if (!again) for (var u = 0; u < units.Count; u++) if (!done[u] && Chain(new[] { u }, DropChainUnits - 1)) again = true;
        }
        return reverted;
    }

    private static int[][] Counts(Problem p, int[][] s) =>
        Enumerable.Range(0, p.S).Select(i => { var c = new int[p.K]; foreach (var k in s[i]) if (k >= 0 && k < p.K) c[k]++; return c; }).ToArray();

    /// <summary>グループ×シフトごとの対象（2 人以上）。母集団は採点の fair と同じ「置ける人、またはいまそのシフトに入っている人」
    /// （Kotlin <c>eligible</c>、Android 3.727.133）。シフトを選ばない・対象が 1 人以下なら null。</summary>
    internal static int[]?[][] Eligible(Problem p, IReadOnlySet<int>? shifts, int[][] cnt) =>
        Enumerable.Range(0, p.GroupMembers.Length).Select(g =>
        {
            var m = p.GroupMembers[g];
            return Enumerable.Range(0, p.K).Select(k =>
            {
                if (m.Length < 2 || (shifts is not null && !shifts.Contains(k)) || !p.Bucket[g].Contains(k)) return null;
                var el = m.Where(i => p.MayPlace(i, k) || cnt[i][k] > 0).ToArray();
                return el.Length >= 2 ? el : null;
            }).ToArray();
        }).ToArray();

    /// <summary>グループ g・シフト k のずれ＝採点の fair と同じ値（Kotlin <c>groupDev</c>、Android 3.727.125）。</summary>
    private static double GroupDev(Problem p, int g, int k, int[][] cnt) =>
        p.FairDevOfBucket(g, k, x => cnt[x][k], members: false).Total;

    private static long TotalDev(Problem p, int[]?[][] elig, int[][] cnt)
    {
        var d = 0.0;
        for (var g = 0; g < elig.Length; g++) for (var k = 0; k < p.K; k++) if (elig[g][k] is not null) d += GroupDev(p, g, k, cnt);
        return (long)Math.Round(d, MidpointRounding.AwayFromZero);
    }

    /// <param name="shifts">そろえるシフト（null＝全部、Android 3.727.116）。ほかのシフトの回数は入れ替えで動き得るが、個人の下限・上限は守る。</param>
    /// <param name="boost">［ブースト］既定の手数の走りに長い走り（<see cref="BoostAnnealIters"/>）を足す（Android 3.727.160・165）。</param>
    public static Result Apply(MagiState state, int[][] schedule, IReadOnlySet<int>? shifts = null, int maxSwaps = 2_000,
        int annealIters = AnnealIters, long seed = 1L, bool boost = false, Func<bool>? shouldStop = null)
    {
        // ［ブースト］は既定の手数の走りに「足す」（置き換えない）。既定の走りを先に同じ種で行い、長い走りは厳密によいときだけ採る＝既定より悪くならない。
        var boostIters = boost && annealIters > 0 ? Math.Max(annealIters, BoostAnnealIters) : 0;
        var p = new Problem(state);
        var work = ScheduleUtil.NormalizeSchedule(schedule, p);
        var input = work.Copy2D();   // 押す前の盤面（焼きなましのあと、ずれに効いていない入れ替えをここへ戻す）
        var cnt = Counts(p, work);
        var elig = Eligible(p, shifts, cnt);
        var before = TotalDev(p, elig, cnt);
        if (elig.All(row => row.All(e => e is null))) return new Result(work, 0, before, before, NoTarget: true);   // そろえる (グループ,シフト) が無い
        bool Movable(int i, int j) => !p.WishLocked(i, j);   // 希望固定と手動固定
        bool RangeOk(int i, int k, int d)
        {
            var lo = p.RangeLo[i][k] == int.MinValue ? 0 : p.RangeLo[i][k];
            var hi = p.RangeHi[i][k];
            int Out(int n) => Math.Max(0, lo - n) + (hi == int.MaxValue ? 0 : Math.Max(0, n - hi));
            var n0 = cnt[i][k];
            return Out(n0 + d) <= Out(n0);
        }
        var groupOf = new int[p.S]; Array.Fill(groupOf, -1);
        for (var g = 0; g < p.GroupMembers.Length; g++) foreach (var i in p.GroupMembers[g]) groupOf[i] = g;
        var devNow = Enumerable.Range(0, elig.Length).Select(_ => new double[p.K]).ToArray();   // 1 巡ごとのグループ×シフトのずれ（入れ替え前）
        // a・b（同じグループ）の同じ日の入れ替え x↔y で、そのグループの x・y のずれ（fair）がどれだけ変わるか（負＝そろう）
        double SwapGain(int a, int b, int x, int y)
        {
            var g = groupOf[a];
            if (g < 0) return 0.0;
            var ks = new[] { x, y }.Where(k => elig[g][k] is not null).ToArray();
            if (ks.Length == 0) return 0.0;
            var bef = 0.0; foreach (var k in ks) bef += devNow[g][k];
            cnt[a][x]--; cnt[a][y]++; cnt[b][x]++; cnt[b][y]--;
            var aft = 0.0; foreach (var k in ks) aft += GroupDev(p, g, k, cnt);
            cnt[a][x]++; cnt[a][y]--; cnt[b][x]--; cnt[b][y]++;
            return aft - bef;
        }
        var swaps = 0;
        while (swaps < maxSwaps && shouldStop?.Invoke() != true)
        {
            for (var g = 0; g < elig.Length; g++) for (var k = 0; k < p.K; k++) devNow[g][k] = elig[g][k] is not null ? GroupDev(p, g, k, cnt) : 0.0;
            var cands = new List<(double Gain, int A, int B, int D)>();
            foreach (var m in p.GroupMembers)
            {
                if (m.Length < 2) continue;
                for (var ai = 0; ai < m.Length; ai++) for (var bi = ai + 1; bi < m.Length; bi++)
                {
                    int a = m[ai], b = m[bi];
                    for (var d = 0; d < p.T; d++)
                    {
                        int x = work[a][d], y = work[b][d];
                        if (x == y || x < 0 || x >= p.K || y < 0 || y >= p.K || !Movable(a, d) || !Movable(b, d)) continue;
                        if (!p.MayPlaceAt(a, d, y) || !p.MayPlaceAt(b, d, x)) continue;
                        var gain = SwapGain(a, b, x, y);
                        if (gain > -1e-9) continue;
                        if (!RangeOk(a, x, -1) || !RangeOk(a, y, 1) || !RangeOk(b, x, 1) || !RangeOk(b, y, -1)) continue;
                        cands.Add((gain, a, b, d));
                    }
                }
            }
            if (cands.Count == 0) break;
            cands = cands.OrderBy(c => c.Gain).ThenBy(c => c.A).ThenBy(c => c.B).ThenBy(c => c.D).ToList();
            var done = false;
            foreach (var c in cands)
            {
                int x = work[c.A][c.D], y = work[c.B][c.D];
                var prev = work.Copy2D();
                work[c.A][c.D] = y; work[c.B][c.D] = x;
                if (HardDelta.Delta(p, prev, work) > 0) { work[c.A][c.D] = x; work[c.B][c.D] = y; continue; }
                cnt[c.A][x]--; cnt[c.A][y]++; cnt[c.B][x]++; cnt[c.B][y]--;
                swaps++; done = true;
                break;
            }
            if (!done) break;
        }
        // 焼きなましは乱数で行き着く先が揺れるので、種を変えて AnnealRuns 回走らせ、いちばんそろった盤面を採る。冷やし方は 2 通り
        //   （速く冷やす＝有効な手で 2 回、ゆっくり＝1 手 1 回）を両方走らせる。速いほうを先に走らせ同点は先を残す（Android 3.727.125）。
        //   ずれがすでに 0 なら探さない（採るのは厳密に小さいときだけ＝結果は変わらない）。手数の段は既定 → ブースト（既定と同じ手数なら重ねない）。
        //   既定の段は boost の有無で同じ種・同じ順＝boost なしの結果は変わらず、boost ありは既定の結果を候補に含む（Android 3.727.165）。
        int[][]? bestRun = null; var bestRunDev = TotalDev(p, elig, cnt);
        var phases = annealIters <= 0 ? Array.Empty<int>() : boostIters > annealIters ? new[] { annealIters, boostIters } : new[] { annealIters };
        var runs = from iters in phases from run in Enumerable.Range(0, AnnealRuns) from fastCool in new[] { true, false } select (iters, run, fastCool);
        foreach (var (iters, run, fastCool) in runs)
        {
            if (bestRunDev <= 0L || shouldStop?.Invoke() == true) break;
            var w = work.Copy2D();
            if (!Anneal(p, w, cnt, elig, iters, seed + run, fastCool, shouldStop)) continue;
            var dv = TotalDev(p, elig, Counts(p, w));
            if (dv < bestRunDev) { bestRunDev = dv; bestRun = w; }
        }
        if (bestRun is not null)
        {
            DropIdleSwaps(p, input, bestRun, elig, shouldStop);   // そろえる対象に効いていない入れ替えは結果に残さない
            var changed = 0;
            for (var i = 0; i < p.S; i++) for (var j = 0; j < p.T; j++) if (bestRun[i][j] != input[i][j]) changed++;
            swaps = (changed + 1) / 2;   // 押す前から変わったマスの数で数えた入れ替えの組数（3 人の回しは 2 組と数える。1 組ずつの段の分も含む）
            for (var i = 0; i < p.S; i++) Array.Copy(bestRun[i], work[i], p.T);
            cnt = Counts(p, work);
        }
        return new Result(work, swaps, before, TotalDev(p, elig, cnt));
    }

    /// <summary>［そろえて組み直す］の結果。Board＝組み直した盤面（改善が無ければ開始の盤面）、Accepted＝CP-SAT で採った部分の数。
    /// Ran＝組み直しを実際に走らせたか（固定する回数が 1 件も無いときだけ false＝呼び出し側が「組み直しました」と言わないための印）。UnfixedStaff＝空きマスがあるため回数を固定しなかった人の数（表示用）。</summary>
    public sealed record Resolved(int[][] Board, ViolationReport Before, ViolationReport After, long Accepted, long WallMs, bool Ran = true, int UnfixedStaff = 0);

    private static bool HasEmpty(Problem p, int[] row) => row.Any(k => k < 0 || k >= p.K);

    /// <summary><see cref="FixedCounts"/> が空きマスのために回数を固定しなかった人の数（2 人以上のグループにいて、固定の対象のシフトがあり、盤面に空きマスがある人）。</summary>
    internal static int UnfixedForEmpty(Problem p, int[][] board, IReadOnlySet<int>? shifts) =>
        Enumerable.Range(0, p.GroupMembers.Length)
            .Where(g => p.GroupMembers[g].Length >= 2 && p.Bucket[g].Any(k => shifts is null || shifts.Contains(k)))
            .SelectMany(g => p.GroupMembers[g]).Distinct().Count(i => HasEmpty(p, board[i]));

    /// <summary>固定する回数（S×K、-1 は固定しない）。fair が数える組（2 人以上のグループ×担当のシフト）だけ＝1 人のグループの人まで固定しても
    /// fair は変わらず組み直しの余地だけ減る。空きマスのある人は固定しない（CP-SAT はマスを必ず埋める＝固定すると解なし）。</summary>
    internal static int[] FixedCounts(Problem p, int[][] board, IReadOnlySet<int>? shifts)
    {
        var fix = new int[p.S * p.K]; Array.Fill(fix, -1);
        var cnt = Counts(p, board);
        for (var g = 0; g < p.GroupMembers.Length; g++)
        {
            if (p.GroupMembers[g].Length < 2) continue;
            foreach (var k in p.Bucket[g])
                if (shifts is null || shifts.Contains(k))
                    foreach (var i in p.GroupMembers[g]) if (!HasEmpty(p, board[i])) fix[i * p.K + k] = cnt[i][k];
        }
        return fix;
    }

    /// <summary>個人の下限・上限からの外れ量が <paramref name="start"/> より増えた (職員,シフト) の数（CP-SAT の側の同じ条件は <see cref="CpsatSolver.CountWindowKeepingRange"/>）。
    /// 空きマスのある人は、組み直しがそのマスを必ず埋めるので、上限の側は空きマスの数だけ広げて見る。</summary>
    internal static int RangeOutGrown(Problem p, int[][] start, int[][] cand)
    {
        var (mn, mx) = CpsatSolver.CountWindowKeepingRange(p, CpsatSolver.Flatten(start, p.T));
        var c = Counts(p, cand);
        var grown = 0;
        for (var i = 0; i < p.S; i++)
            for (var k = 0; k < p.K; k++)
                if ((mn[i * p.K + k] >= 0 && c[i][k] < mn[i * p.K + k]) || (mx[i * p.K + k] >= 0 && c[i][k] > mx[i * p.K + k])) grown++;
        return grown;
    }

    /// <summary><paramref name="board"/> の <paramref name="shifts"/>（null は全シフト）の各人の回数を固定して CP-SAT で解き直す。開始の盤面より悪くはならない。
    /// 固定していない (職員,シフト) も、個人の下限・上限からの外れ量は増やさない。CP-SAT が使えない環境では null。</summary>
    public static Resolved? ResolveKeepingCounts(MagiState state, int[][] board, IReadOnlySet<int>? shifts, double maxSeconds, int threads, long seed = 1L, Func<bool>? shouldStop = null)
    {
        var p = ScheduleUtil.CachedProblem(state);
        var start = ScheduleUtil.NormalizeSchedule(board, p);
        var fix = FixedCounts(p, start, shifts);
        var before = UnifiedViolationChecker.Check(state, start);
        // 固定する回数が 1 件も無いときは組み直さない: 固定なしで解くと「回数を固定して組み直す」の約束に反する全面の組み直しになる。
        if (fix.All(v => v < 0)) return new Resolved(start, before, before, 0, 0, Ran: false);
        var unfixed = UnfixedForEmpty(p, start, shifts);
        var t0 = EngineClock.NowMs();
        if (CpsatResolve.Run(p, start, maxSeconds, threads, seed, shouldStop ?? (() => false), fixCounts: fix) is not { } o) return null;
        var cand = o.Board;
        var after = UnifiedViolationChecker.Check(state, cand);
        // CP-SAT の採否はチェッカーの採点だが、回数の一致・個人の範囲・悪化なしをここでも確かめる（多重防御）。
        var c1 = Counts(p, cand);
        var keeps = Enumerable.Range(0, fix.Length).All(x => fix[x] < 0 || c1[x / p.K][x % p.K] == fix[x]);
        var took = keeps && RangeOutGrown(p, start, cand) == 0 && !UnifiedViolationChecker.BetterReport(before, after);
        var ms = EngineClock.NowMs() - t0;
        return took ? new Resolved(cand, before, after, o.Accepted, ms, UnfixedStaff: unfixed) : new Resolved(start, before, before, 0, ms, UnfixedStaff: unfixed);
    }
}
