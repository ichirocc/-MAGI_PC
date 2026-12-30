using System.Globalization;
using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>
/// Schedule-related free functions ported from <c>MirrorCore.kt</c>. <see cref="RestShiftIndex"/>
/// and <see cref="FillShiftIndex"/> were ported ahead of the rest (phase 2), because
/// <see cref="Problem"/> itself depends on them directly; phase 3 (parity triangle) added the
/// remainder here rather than in a new file, per that earlier decision to consolidate.
/// [フェーズ7ピース1] <see cref="FormatDay"/> (Japanese weekday display formatting for CSV headers,
/// UI-facing, unrelated to evaluation correctness) added here.
/// </summary>
public static class ScheduleUtil
{
    /// <summary>
    /// [backlog#24] 記号"休"の字面一致でなく ShiftRole.Rest の付与先を返す。どのシフトにも付与が
    /// なければ null（旧: 見つからなければ index 0 へ無言で倒し、削除等で別のシフトが「休」として
    /// 誤解釈される実害があった＝実データで再現・確認済み。Kotlin MirrorCore.kt 同期）。
    /// </summary>
    public static int? RestShiftIndex(MagiState state)
    {
        for (int i = 0; i < state.Shifts.Count; i++)
            if (state.Shifts[i].Role == ShiftRole.Rest) return i;
        return null;
    }

    /// <summary>
    /// The shift index to use for an empty/out-of-range/unassigned cell: <paramref name="rest"/>
    /// if the staff can actually take it, otherwise the first shift they can take, otherwise
    /// <paramref name="rest"/> anyway (so this never throws — an invalid input just leaves a
    /// pre-existing inconsistency, rather than crashing the edit operation that surfaced it).
    /// </summary>
    public static int FillShiftIndex(int[] allowed, int? rest)
    {
        if (rest is int r && Array.IndexOf(allowed, r) >= 0) return r;
        return allowed.Length > 0 ? allowed[0] : (rest ?? -1);
    }

    /// <summary>
    /// Whether staff <paramref name="staffI"/> can be assigned shift <paramref name="shiftK"/>
    /// (i.e. their group's <see cref="Problem.Bucket"/> allows it).
    /// </summary>
    /// <summary>C1（期間の制約）を職員 <paramref name="staffI"/> のシフト <paramref name="shiftK"/> に掛けるか: 担当でき、個人の上限が 0 回でない（休は上限 0 でも掛ける）。
    /// Kotlin <c>Problem.c1Applies</c>（Android 3.727.105）。</summary>
    public static bool C1Applies(this Problem p, int staffI, int shiftK) =>
        p.CanDo(staffI, shiftK) && !(p.RangeHi[staffI][shiftK] == 0 && shiftK != p.RestIdx);

    public static bool CanDo(this Problem p, int staffI, int shiftK)
    {
        if (staffI < 0 || staffI >= p.S || shiftK < 0 || shiftK >= p.K) return false;
        if (p.CanDoHas is { } has) return has[staffI][shiftK];
        int g = p.Sgrp[staffI];
        if (g < 0 || g >= p.Bucket.Length) return false;
        return Array.IndexOf(p.Bucket[g], shiftK) >= 0;
    }

    /// <summary>[監査#11①移植元] セル(i,j)に「実現可能な希望」が入っているか（希望の意味＝pref の計数・希望の診断・S5 が読む）。
    /// 担当不可の不可能希望は含めない。</summary>
    public static bool WishFixed(this Problem p, int i, int j)
    {
        int w = p.Wish[i][j];
        return w >= 0 && p.CanDo(i, w);
    }

    /// <summary>最適化器がセル(i,j)を縛るか＝手動固定（[#41]）または実現可能な希望（WishFixed）。縛る値は LockTo。
    /// 盤面へ書く経路はすべてこれで判定する（「動かさない」「縛る値へだけ書く」）。採点は読まない。</summary>
    public static bool WishLocked(this Problem p, int i, int j) => p.Pin[i][j] >= 0 || p.WishFixed(i, j);

    /// <summary>[#41] 縛るセルの値＝手動固定の値、無ければ希望（WishLocked のセルでだけ意味を持つ）。手動固定は希望より強い。</summary>
    public static int LockTo(this Problem p, int i, int j) { int v = p.Pin[i][j]; return v >= 0 ? v : p.Wish[i][j]; }

    public static bool Pinned(this Problem p, int i, int j) => p.Pin[i][j] >= 0;

    /// <summary>[希望固定の徹底] 規則 A: 最適化器がセル (i,j) を <paramref name="cur"/> から <paramref name="next"/> へ変えてよいか。希望固定セルは「希望へ」か「今のまま」だけ
    /// ＝希望どおりのセルは動かさず、未反映のセル（希望と違う値）は希望へ戻すのだけ可で、希望でも今の値でもない値へは動かさない。
    /// [#41] 手動固定は「固定の値へ」か「今のまま」だけ。</summary>
    public static bool WishMoveAllowed(this Problem p, int i, int j, int cur, int next)
    {
        int pv = p.Pin[i][j];
        if (pv >= 0) return next == pv || next == cur;
        return !p.WishFixed(i, j) || next == p.Wish[i][j] || next == cur;
    }

    /// <summary>[希望固定の徹底] 盤面単位の規則 A: <paramref name="cand"/> の希望固定セルはどれも「希望どおり」か「<paramref name="baseSched"/> と同じ値」。[#41] 手動固定も同じ判定。
    /// 盤面ごと採る経路の採否に使う。</summary>
    public static bool KeepsWishPins(this Problem p, int[][] baseSched, int[][] cand)
    {
        for (var i = 0; i < p.S; i++)
            for (var j = 0; j < p.T; j++)
                if (!p.WishMoveAllowed(i, j, baseSched[i][j], cand[i][j])) return false;
        return true;
    }

    /// <summary>拡張希望: cand で baseSched から値が変わり、新しい値が禁止のセル (i,j)（最終番兵と盤面ごと採る経路の採否）。</summary>
    public static List<(int I, int J)> ExtBanNewCells(this Problem p, int[][] baseSched, int[][] cand)
    {
        var outL = new List<(int, int)>();
        if (!p.HasExtBan) return outL;
        for (var i = 0; i < Math.Min(p.S, Math.Min(baseSched.Length, cand.Length)); i++)
            for (var j = 0; j < Math.Min(p.T, Math.Min(baseSched[i].Length, cand[i].Length)); j++)
            {
                var k = cand[i][j];
                if (k != baseSched[i][j] && p.ExtBanned(i, j, k)) outL.Add((i, j));
            }
        return outL;
    }

    /// <summary>拡張希望: cand が baseSched から禁止のシフトを新しく置いていないか。</summary>
    public static bool KeepsExtBan(this Problem p, int[][] baseSched, int[][] cand) => !p.HasExtBan || p.ExtBanNewCells(baseSched, cand).Count == 0;

    /// <summary>[#41] 盤面の手動固定セルがどれも固定の値か（最終番兵）。</summary>
    /// <summary>拡張希望の禁止だけ（日の上限 0 は数えない）を baseSched から新しく置いていないか。日の上限 0 のセルを残す盤面
    /// （DayCapHardRelief・DayCapKeptBaseline）の採否に使う＝救済と同じ基準（Android 3.727.131）。</summary>
    public static bool KeepsExtWishBan(this Problem p, int[][] baseSched, int[][] cand)
    {
        if (p.ExtBan.Flat is null) return true;
        for (var i = 0; i < Math.Min(p.S, Math.Min(baseSched.Length, cand.Length)); i++)
            for (var j = 0; j < Math.Min(p.T, Math.Min(baseSched[i].Length, cand[i].Length)); j++)
            {
                var k = cand[i][j];
                if (k != baseSched[i][j] && p.ExtWishBanned(i, j, k)) return false;
            }
        return true;
    }

    public static bool HoldsManualPins(this Problem p, int[][] s)
    {
        if (!p.HasPins) return true;
        for (var i = 0; i < p.S; i++)
            for (var j = 0; j < p.T; j++)
            {
                int v = p.Pin[i][j];
                if (v >= 0 && (i >= s.Length || j >= s[i].Length || s[i][j] != v)) return false;
            }
        return true;
    }

    /// <summary>個人上限 0 で最適化器が置かないセル（担当可・MayPlace 外・縛る値でない）か。入口の除去と最終番兵が同じ基準を読む。</summary>
    public static bool IsCapZeroCell(this Problem p, int i, int j, int k) =>
        k >= 0 && k < p.K && p.CanDo(i, k) && (!p.MayPlace(i, k) || p.DayCapBanned(i, j, k)) && !(p.WishLocked(i, j) && p.LockTo(i, j) == k);

    /// <summary>盤面中の IsCapZeroCell のセル (i,j) の一覧（最終番兵）。</summary>
    public static List<(int I, int J)> CapZeroCells(this Problem p, int[][] s)
    {
        var outL = new List<(int, int)>();
        for (var i = 0; i < Math.Min(p.S, s.Length); i++)
            for (var j = 0; j < Math.Min(p.T, s[i].Length); j++)
                if (p.IsCapZeroCell(i, j, s[i][j])) outL.Add((i, j));
        return outL;
    }

    /// <summary>[#41] 手動固定セルへ固定の値を書いた写し（入口で盤面を固定に合わせる）。固定が無ければ同じ参照を返す。</summary>
    public static int[][] WithManualPins(this Problem p, int[][] s)
    {
        if (p.HoldsManualPins(s)) return s;
        var outS = s.Select(r => (int[])r.Clone()).ToArray();
        for (var i = 0; i < Math.Min(p.S, outS.Length); i++)
            for (var j = 0; j < Math.Min(p.T, outS[i].Length); j++) { int v = p.Pin[i][j]; if (v >= 0) outS[i][j] = v; }
        return outS;
    }

    /// <summary>作成の入口の盤面: 手動固定を合わせ、まだ反映されていない希望（WishFixed）を希望どおりにした写し。変えるセルが無ければ同じ参照を返す。
    /// 規則 A（<see cref="WishMoveAllowed"/>）は入力の値を残すことを許すので、入力を先に希望どおりにしておかないと、人員不足を減らすために足した希望が外れる。</summary>
    public static int[][] WithPinsAndWishes(this Problem p, int[][] s)
    {
        var b = p.WithManualPins(s);
        var outS = b;
        for (var i = 0; i < Math.Min(p.S, b.Length); i++)
            for (var j = 0; j < Math.Min(p.T, b[i].Length); j++)
            {
                if (p.Pinned(i, j) || !p.WishFixed(i, j) || b[i][j] == p.Wish[i][j]) continue;
                if (ReferenceEquals(outS, b)) outS = b.Select(r => (int[])r.Clone()).ToArray();
                outS[i][j] = p.Wish[i][j];
            }
        return outS;
    }

    /// <summary>[3.507.0] 最適化器が (i,k) を置いてよいか＝担当可かつ個人上限 0 でない（休は除外しない）。評価・表示は CanDo。</summary>
    public static bool MayPlace(this Problem p, int staffI, int shiftK)
    {
        if (staffI < 0 || staffI >= p.S || shiftK < 0 || shiftK >= p.K) return false;
        return p.PlaceableHas[staffI][shiftK];
    }

    /// <summary>最適化器の候補生成用＝置けるシフト（Placeable）。[3.507.0] 旧: 群 bucket そのもの。担当可否そのものは CanDoShiftsForStaff。</summary>
    public static int[] AllowedShiftsForStaff(this Problem p, int staffI)
    {
        if (staffI < 0 || staffI >= p.Placeable.Length) return Array.Empty<int>();
        return p.Placeable[staffI];
    }

    /// <summary>担当できるシフト（群 bucket＝CanDo と同値）。UI の選択肢と設定診断が使う。</summary>
    public static int[] CanDoShiftsForStaff(this Problem p, int staffI)
    {
        if (staffI < 0 || staffI >= p.Sgrp.Length) return Array.Empty<int>();
        int g = p.Sgrp[staffI];
        if (g < 0 || g >= p.Bucket.Length) return Array.Empty<int>();
        return p.Bucket[g];
    }

    /// <summary>
    /// Pads/truncates <paramref name="schedule"/> to exactly S×T, mapping any missing cell or any
    /// value outside [0,K) to the -1 sentinel ("out of range" / unassigned).
    /// </summary>
    public static int[][] NormalizeSchedule(int[][] schedule, Problem p)
    {
        var result = new int[p.S][];
        for (int i = 0; i < p.S; i++)
        {
            var row = new int[p.T];
            var srcRow = i < schedule.Length ? schedule[i] : null;
            for (int j = 0; j < p.T; j++)
            {
                // [Android 3.475.0 同期] 欠損セル（行が短い／行が無い）も -1。旧 `: 0` は先頭シフトの勤務として被覆・回数に数えていた。
                int k = (srcRow is not null && j < srcRow.Length) ? srcRow[j] : -1;
                row[j] = (k >= 0 && k < p.K) ? k : -1;
            }
            result[i] = row;
        }
        return result;
    }

    /// <summary>
    /// [統一weekly 移植元] 回数 c を7曜日へどう配っても消せない weekly 偏差の下限
    /// （|c − 7*round(c/7)|、曜日ごとの日数上限は考慮しないので真の下限以下）。
    /// </summary>
    public static int WeeklyFloorOfCount(int c)
    {
        if (c <= 0) return 0;
        int tgt = (int)KotlinInterop.MathRound(c / 7.0);
        return Math.Abs(c - 7 * tgt);
    }

    /// <summary>
    /// [統一weekly 移植元] 曜日バケット(size 7)の平準化偏差 = 実数平均 sum/7 からの L1 偏差和
    /// （Σ|7w-sum|/7、整数のまま計算し最後に1回だけ割ることで丸め誤差を避ける）。
    /// <see cref="ViolationChecker"/> / <see cref="Evaluator"/> / <see cref="DeltaEvaluator"/> の
    /// "weekly" 共通ソース（3面のドリフト防止）。
    /// </summary>
    public static int WeeklyDevOfBucket(int[] wd)
    {
        // [発見/このセッション] |w - round(sum/7)| の総和(旧実装)は Kotlin の式と**一致しない**。
        //   Kotlin は「各曜日を real-valued 平均 sum/7 からの距離」を丸めずに保持し、7倍して整数のまま
        //   総和してから最後に1回だけ割る： Σ|w-sum/7| = Σ|7w-sum|/7（代数的に厳密に等しい）。
        //   単一の丸めた目標値 round(sum/7) を先に作って距離を測る旧実装は、sum が7で割り切れない時に
        //   実データで±数件ずれる（golden/sample_state_v6 の3言語期待値との照合で判明）。
        int sum = 0;
        foreach (var w in wd) sum += w;
        int d = 0;
        foreach (var w in wd) d += Math.Abs(7 * w - sum);
        return d / 7;
    }

    /// <summary>[3.538.0] <see cref="FairDevOfBucket"/> の1件分の結果。PerMember は偏差&gt;0の(職員index, 偏差件数)のみ（場所表示用）。</summary>
    public sealed record FairDevResult(int Total, IReadOnlyList<(int Member, int Dev)> PerMember);

    /// <summary>
    /// [3.541.0/ユーザー指示・案E 移植元] 公平化（達成率モード v2）: 各職員を「自分の基準に対する達成率」へ写してから群内で比べる。
    /// 基準＝範囲 lo/hi（両方有限、回数は帯へクランプ＝帯の外は high/low の担当）優先、無ければ実効 apt 目標（中心 t・幅 t）。
    /// 母集団＝MayPlace または回数&gt;0。基準達成率＝幅を重みにした中央値（Σ幅×|達成率−基準| の最小点＝帯の端の1人に引きずられない）。
    /// 偏差＝round(|達成率−基準|×自分の幅)。基準が1人でも無ければ同じ母集団で生回数 round(平均) の L1 へ。
    /// <see cref="ViolationChecker"/> / <see cref="Evaluator"/> / <see cref="DeltaEvaluator"/> の "fair" 共通ソース。
    /// </summary>
    public static FairDevResult FairDevOfBucket(this Problem p, int g, int k, Func<int, int> count, bool members = true)
    {
        var all = p.GroupMembers[g];
        // 回数は 1 人 1 回だけ数える（count は呼び出し側の表引き）。members＝偏差>0 の内訳を作るか（合計だけの呼び出しは作らない）。
        var sc = new FairScratch(all.Length);
        for (int pos = 0; pos < all.Length; pos++) sc.Counts[pos] = count(all[pos]);
        return FairDevCore(p, g, k, members, sc);
    }

    /// <summary><see cref="FairDevOfBucket"/> の作業領域（群の人数ぶん）。差分評価は 1 つを使い回して呼ぶたびの確保を省く（Kotlin <c>FairScratch</c>）。</summary>
    internal sealed class FairScratch(int n)
    {
        public readonly int[] Counts = new int[n], Mem = new int[n], Cnt = new int[n], Order = new int[n];
        public readonly double[] Ach = new double[n], Scale = new double[n];
        /// <summary>達成率を分数 Num/Den で（偏差の丸めを浮動小数の誤差なしに、Kotlin <c>FairScratch</c>）。Half＝幅が Den/2（帯）か Den（目安）か。</summary>
        public readonly long[] Num = new long[n], Den = new long[n];
        public readonly bool[] Half = new bool[n];
    }

    /// <summary><see cref="FairDevOfBucket"/> の合計だけを、<paramref name="sc"/> の Counts（GroupMembers[g] の並びの回数、呼び出し側が書く）から出す。</summary>
    internal static int FairDevTotal(this Problem p, int g, int k, FairScratch sc) => FairDevCore(p, g, k, false, sc).Total;

    private static readonly FairDevResult FairZero = new(0, Array.Empty<(int, int)>());

    private static FairDevResult FairDevCore(Problem p, int g, int k, bool members, FairScratch sc)
    {
        var all = p.GroupMembers[g];
        var mem = sc.Mem; var cnt = sc.Cnt;
        int n = 0;
        for (int pos = 0; pos < all.Length; pos++) { int x = all[pos], c = sc.Counts[pos]; if (p.MayPlace(x, k) || c > 0) { mem[n] = x; cnt[n] = c; n++; } }
        if (n < 2) return FairZero;
        var ach = sc.Ach; var scale = sc.Scale; var num = sc.Num; var den = sc.Den; var half = sc.Half;
        for (int idx = 0; idx < n; idx++)
        {
            int x = mem[idx];
            int lo = p.RangeLo[x][k], hi = p.RangeHi[x][k], c = cnt[idx];
            if (lo != int.MinValue && hi != int.MaxValue)
            {
                // lo>hi（設定ミス）は幅0扱い。C++/Kotlinと同じ手動クランプ（coerceIn は lo>hi で例外）。
                int e = c < lo ? lo : (c > hi ? hi : c);
                double s = hi > lo ? (hi - lo) / 2.0 : 0.0;
                scale[idx] = s;
                ach[idx] = s > 0.0 ? (e - (lo + hi) / 2.0) / s : 0.0;
                if (hi > lo) { num[idx] = 2L * e - lo - hi; den[idx] = (long)hi - lo; } else { num[idx] = 0; den[idx] = 1; }
                half[idx] = true;
            }
            else if (p.Apt[x][k] >= 0)
            {
                int t = p.Apt[x][k];
                scale[idx] = t;
                ach[idx] = t > 0 ? (c - t) / (double)t : 0.0;
                if (t > 0) { num[idx] = (long)c - t; den[idx] = t; } else { num[idx] = 0; den[idx] = 1; }
                half[idx] = false;
            }
            else
            {
                return LegacyFairDevOfBucket(mem, cnt, n, members);
            }
        }
        double w = 0.0;
        for (int idx = 0; idx < n; idx++) w += scale[idx];
        if (w <= 0.0) return FairZero;
        // 達成率の昇順・同値は添字順（安定）。n は群の人数なので挿入整列で足りる。
        var order = sc.Order;
        for (int x = 0; x < n; x++) order[x] = x;
        for (int x = 1; x < n; x++)
        {
            int v = order[x], y = x - 1;
            while (y >= 0 && ach[order[y]].CompareTo(ach[v]) > 0) { order[y + 1] = order[y]; y--; }
            order[y + 1] = v;
        }
        double acc = 0.0;
        int tg = order[n - 1];
        for (int oi = 0; oi < n; oi++)
        {
            int idx = order[oi];
            acc += scale[idx];
            if (acc * 2 >= w) { tg = idx; break; }
        }
        int total = 0, worst = 0;
        var perMember = members ? new List<(int, int)>() : null;
        for (int idx = 0; idx < n; idx++)
        {
            // round(|達成率−基準|×幅) を分数で（Kotlin fairDevCore と同式、Android 3.727.107）。
            int dx = 0;
            if (scale[idx] > 0.0)
            {
                long a = Math.Abs(num[idx] * den[tg] - num[tg] * den[idx]);
                long b = half[idx] ? 2L * den[tg] : den[tg];
                dx = (int)((2L * a + b) / (2L * b));
            }
            total += dx;
            if (dx > worst) worst = dx;
            if (dx > 0) perMember?.Add((mem[idx], dx));
        }
        // Android 3.727.77: 偏差の和（MinDev）に最大の偏差（MinMax）を足す（Martin ら 2013 の組み合わせ）。
        return perMember == null ? new FairDevResult(total + worst, Array.Empty<(int, int)>()) : new FairDevResult(total + worst, perMember);
    }

    /// <summary><see cref="FairDevOfBucket"/> のフォールバック先＝生回数の round(平均) からの L1 偏差（母集団 mem[0..n)）。</summary>
    private static FairDevResult LegacyFairDevOfBucket(int[] mem, int[] cnt, int n, bool members)
    {
        int sum = 0;
        for (int idx = 0; idx < n; idx++) sum += cnt[idx];
        int tgt = (int)KotlinInterop.MathRound(sum / (double)n);
        int total = 0, worst = 0;
        var perMember = members ? new List<(int, int)>() : null;
        for (int idx = 0; idx < n; idx++)
        {
            int dx = Math.Abs(cnt[idx] - tgt);
            total += dx;
            if (dx > worst) worst = dx;
            if (dx > 0) perMember?.Add((mem[idx], dx));
        }
        return new FairDevResult(total + worst, perMember ?? (IReadOnlyList<(int, int)>)Array.Empty<(int, int)>());
    }

    public static int[][] CountMatrix(Problem p, int[][] schedule)
    {
        var result = new int[p.S][];
        for (int i = 0; i < p.S; i++) result[i] = new int[p.K];
        for (int i = 0; i < p.S; i++)
            for (int j = 0; j < p.T; j++)
            {
                int k = schedule[i][j];
                if (k >= 0 && k < p.K) result[i][k]++;
            }
        return result;
    }

    public static int[][] Coverage(Problem p, int[][] schedule)
    {
        var result = new int[p.T][];
        for (int j = 0; j < p.T; j++) result[j] = new int[p.K];
        for (int i = 0; i < p.S; i++)
            for (int j = 0; j < p.T; j++)
            {
                int k = schedule[i][j];
                if (k >= 0 && k < p.K) result[j][k]++;
            }
        return result;
    }

    /// <summary>
    /// [移植元 ProblemCache/cachedProblem] 同一 <see cref="MagiState"/> 参照に対する
    /// <see cref="Problem"/> の単一エントリ・メモ化。<see cref="MagiState"/> は record（構造等価）
    /// だが、ここは Kotlin の <c>===</c>（参照同一性）を忠実に再現するため
    /// <see cref="object.ReferenceEquals(object?, object?)"/> で比較する（<c>==</c> は使わない —
    /// record が生成する構造等価の <c>Equals</c> を呼んでしまい、別内容の state を誤って
    /// 「同一」と判定しかねない）。
    ///
    /// スレッド安全性: key と value を1つの不変 <see cref="Entry"/> にまとめ、volatile 参照を1回
    /// だけ読む（Kotlin側コメントが警告する「key/valueを別々のVolatileに持つと、別スレッドが
    /// 新しいkeyだが古いvalueを読みうる」レースを構造的に防ぐ）。
    /// </summary>
    private static class ProblemCache
    {
        private sealed class Entry
        {
            public readonly MagiState Key;
            public readonly bool Flag;
            public readonly Problem Value;
            public Entry(MagiState key, bool flag, Problem value) { Key = key; Flag = flag; Value = value; }
        }

        private static volatile Entry? _entry;

        // [backlog #12(a)・実験段階] quantitativeRangeEval は Problem の内容を変えるので、
        // state と一緒にキャッシュキーへ含める（Kotlin MirrorCore.kt の ProblemCache と同じ）。
        public static Problem Get(MagiState state, bool quantitativeRangeEval)
        {
            var e = _entry;
            if (e is not null && ReferenceEquals(e.Key, state) && e.Flag == quantitativeRangeEval) return e.Value;
            var np = new Problem(state, quantitativeRangeEval);
            _entry = new Entry(state, quantitativeRangeEval, np); // 単一参照の公開はアトミック。race時の重複生成は等価で無害。
            return np;
        }
    }

    public static Problem CachedProblem(MagiState state, bool quantitativeRangeEval = false) =>
        ProblemCache.Get(state, quantitativeRangeEval);

    /// <summary>Converts <see cref="MagiState.Schedule"/>'s jagged read-only lists to a mutable jagged array.</summary>
    public static int[][] ToIntArray2D(this IReadOnlyList<IReadOnlyList<int>> rows)
    {
        var result = new int[rows.Count][];
        for (int i = 0; i < rows.Count; i++) result[i] = rows[i].ToArray();
        return result;
    }

    /// <summary>Deep-copies a jagged int array (each row cloned independently).</summary>
    public static int[][] Copy2D(this int[][] a)
    {
        var result = new int[a.Length][];
        for (int i = 0; i < a.Length; i++) result[i] = (int[])a[i].Clone();
        return result;
    }

    /// <summary>
    /// [フェーズ7ピース18] Kotlin の <c>Array&lt;IntArray&gt;.contentDeepEquals(other)</c>
    /// （<c>V6FinalPort.handleOptimize</c> の <c>postForResult</c> ガードでのみ使用）に対応する、
    /// このC#移植では他に既存の同等ヘルパーが無かったため新設した拡張メソッド。行数不一致・各行の
    /// 内容不一致のどちらでも false（Kotlin の contentDeepEquals と同じ意味論。参照が同一なら
    /// 早期 true を返す点も含め、値の逐次比較として振る舞いは同一）。
    /// </summary>
    public static bool ContentDeepEquals(this int[][] a, int[][] b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            if (ReferenceEquals(a[i], b[i])) continue;
            if (!a[i].AsSpan().SequenceEqual(b[i])) return false;
        }
        return true;
    }

    /// <summary>Returns a copy of <paramref name="state"/> with its schedule replaced.</summary>
    public static MagiState WithSchedule(this MagiState state, int[][] schedule)
    {
        var rows = new List<IReadOnlyList<int>>(schedule.Length);
        foreach (var row in schedule) rows.Add(row.ToList());
        return state with { Schedule = rows };
    }

    /// <summary>
    /// [フェーズ7ピース1] Faithful port of <c>MirrorCore.kt</c>'s <c>formatDay</c> — the day header
    /// used by CSV export (<c>ScheduleCsvBridge.kt:333</c>): <paramref name="startDate"/> + offset
    /// days, formatted as <c>"M/d(曜)"</c>, falling back to <c>"(offset+1)日"</c> on any failure.
    ///
    /// Kotlin's implementation parses via <c>SimpleDateFormat("yyyy-MM-dd")</c> +
    /// <c>java.util.Calendar</c> (NOT the strict <c>java.time.LocalDate.parse</c> used by the
    /// already-ported sibling <see cref="Problem.Dow0"/> for this SAME <c>state.StartDate</c>
    /// field — a genuine, deliberate divergence in the Kotlin source between these two functions,
    /// preserved rather than "fixed" per HF77). This is meaningfully more lenient than a strict
    /// exact-format parse, confirmed empirically against a real Kotlin runtime across ~24 malformed/
    /// edge-case inputs (see phase-7 verification notes) in three independent dimensions:
    ///
    ///  1. Numeric field widths are NOT fixed — "2026-6-1" (unpadded month/day) parses the same as
    ///     "2026-06-01". (The literal '-' separators are NOT lenient, though: "2026/06/01" fails to
    ///     parse in real Kotlin and hits the fallback branch — confirmed empirically.)
    ///  2. <c>DateFormat.parse(String)</c> only requires SOME progress from position 0, not a full
    ///     match — trailing content after the day field is silently ignored ("2026-06-01T00:00:00",
    ///     "2026-06-01T12:34:56.789Z", "2026-06-01x" all parse to June 1, 2026, ignoring everything
    ///     after the day field — confirmed empirically, including the fractional-seconds+'Z' form).
    ///  3. Out-of-range numeric field values roll over via Calendar's field-carry arithmetic rather
    ///     than failing to parse — e.g. month=13 carries into January of the next year, day=0
    ///     carries into the last day of the previous month (confirmed for all four directions:
    ///     month overflow/underflow, day overflow/underflow).
    ///
    /// Rather than hand-reimplementing Calendar's own field-normalization algorithm, dimension 3
    /// is reproduced by leaning on .NET's own correct <see cref="DateOnly.AddMonths"/>/
    /// <see cref="DateOnly.AddDays"/> carry arithmetic: constructing <c>new DateOnly(year, 1, 1)
    /// .AddMonths(month - 1).AddDays(day - 1)</c> is exactly equivalent to <c>new
    /// DateOnly(year, month, day)</c> for valid in-range values, and naturally degrades to the same
    /// carry semantics as Calendar for out-of-range ones (verified to reproduce all four rollover
    /// cases exactly).
    ///
    /// [Accepted, documented gaps — deliberately NOT replicated, both confirmed empirically and
    /// both firmly outside anything this app's own date picker could ever produce]
    ///  (a) Years before Java's Gregorian-calendar cutover (1582-10-15): <c>GregorianCalendar</c>
    ///      switches to JULIAN calendar day-of-week arithmetic for these ("26-06-01" -&gt; year 26
    ///      AD -&gt; real Kotlin shows Saturday), whereas <see cref="DateOnly"/> is always proleptic
    ///      GREGORIAN regardless of how far back the date goes (this port shows Monday for the same
    ///      input) — the two calendar systems' leap-year rules diverge over the centuries.
    ///  (b) Year 0000 (or, through <see cref="TryParseLenientYmd"/>'s unsigned-digit-run reader,
    ///      any input literally spelling a zero year field): Java's <c>Calendar.YEAR</c> field is
    ///      always non-negative, with a separate BC/AD <c>ERA</c> field — year 0 input becomes
    ///      "1 BC" and a real date IS produced. <see cref="DateOnly"/>'s valid range is 1-9999
    ///      (no BC/proleptic-negative-year support), so this throws and falls to the fallback
    ///      branch instead of a rolled date.
    /// </summary>
    public static string FormatDay(string startDate, int offset)
    {
        try
        {
            if (!TryParseLenientYmd(startDate, out var y, out var m, out var d))
                return $"{offset + 1}日";

            var date = new DateOnly(y, 1, 1).AddMonths(m - 1).AddDays(d - 1).AddDays(offset);
            char weekday = "日月火水木金土"[(int)date.DayOfWeek]; // Sunday=0..Saturday=6 in both languages
            return $"{date.Month}/{date.Day}({weekday})";
        }
        catch (Exception)
        {
            return $"{offset + 1}日";
        }
    }

    /// <summary>
    /// The lenient y/m/d tokenizer backing <see cref="FormatDay"/> (see its KDoc for the exact
    /// leniency dimensions replicated). Skips leading whitespace before each numeric field (matches
    /// an empirically-observed Java <c>NumberFormat</c>-derived leniency of <c>SimpleDateFormat</c>
    /// itself, not a general string-trim), reads a run of ASCII digits of any width for each of
    /// year/month/day, requires a literal '-' between each, and does NOT require consuming the rest
    /// of the string after the day field.
    /// </summary>
    private static bool TryParseLenientYmd(string s, out int year, out int month, out int day)
    {
        year = month = day = 0;
        int idx = 0;
        int n = s.Length;

        bool TryReadDigits(out int value)
        {
            while (idx < n && char.IsWhiteSpace(s[idx])) idx++;
            int start = idx;
            while (idx < n && s[idx] >= '0' && s[idx] <= '9') idx++;
            if (idx == start) { value = 0; return false; }
            value = int.Parse(s.AsSpan(start, idx - start), CultureInfo.InvariantCulture);
            return true;
        }

        if (!TryReadDigits(out year)) return false;
        if (idx >= n || s[idx] != '-') return false;
        idx++;
        if (!TryReadDigits(out month)) return false;
        if (idx >= n || s[idx] != '-') return false;
        idx++;
        return TryReadDigits(out day);
    }
}
