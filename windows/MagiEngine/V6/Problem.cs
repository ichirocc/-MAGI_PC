using System.Globalization;
using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>Resolved constraint rows in index form (kigou -&gt; indices).</summary>
public sealed class C1
{
    public readonly int Day1;
    public readonly int ShiftIdx;
    public readonly int Day2;
    public C1(int day1, int shiftIdx, int day2) { Day1 = day1; ShiftIdx = shiftIdx; Day2 = day2; }
}

public sealed class C2
{
    public readonly int ShiftIdx;
    public readonly int Count;
    public C2(int shiftIdx, int count) { ShiftIdx = shiftIdx; Count = count; }
}

public sealed class C3
{
    public readonly int[] Seq;
    public C3(int[] seq) { Seq = seq; }
}

public sealed class C41
{
    public readonly int GroupIdx;
    public readonly int ShiftIdx;
    public readonly int L;
    public readonly int U;
    public C41(int groupIdx, int shiftIdx, int l, int u) { GroupIdx = groupIdx; ShiftIdx = shiftIdx; L = l; U = u; }
}

public sealed class C42
{
    public readonly int G1;
    public readonly int S1;
    public readonly int G2;
    public readonly int S2;
    public C42(int g1, int s1, int g2, int s2) { G1 = g1; S1 = s1; G2 = g2; S2 = s2; }
}

/// <summary>[3.542.0] 希望で固定した WishIdx の前日に PrevIdx を禁止（Cons3w, HARD）。</summary>
public sealed class C3w
{
    public readonly int WishIdx;
    public readonly int PrevIdx;
    public C3w(int wishIdx, int prevIdx) { WishIdx = wishIdx; PrevIdx = prevIdx; }
}

/// <summary>[3.727.109] シフトの間隔: ShiftIdx のかたまりどうしを Days 日以上空ける（ConsGap, SOFT、<see cref="GapRule"/>）。</summary>
public sealed class Gap
{
    public readonly int ShiftIdx;
    public readonly int Days;
    public Gap(int shiftIdx, int days) { ShiftIdx = shiftIdx; Days = days; }
}

/// <summary>[3.727.146] 指定シフト以外の日: グループ GroupIdx の各職員を、窓ごとに Banned 以外のシフトへ必要日数以上（ConsFreeDay, SOFT、<see cref="FreeDayRule"/>）。
/// Wins は (開始日, 終了日, 必要日数) の並び（必要日数は窓の日数で頭打ち）。</summary>
public sealed class FreeDay
{
    public readonly int GroupIdx;
    public readonly bool[] Banned;
    public readonly int[] Wins;
    public FreeDay(int groupIdx, bool[] banned, int[] wins) { GroupIdx = groupIdx; Banned = banned; Wins = wins; }
}

/// <summary>[3.727.156] 全員がそろう日: グループ GroupIdx の全員が Banned 以外に就く日を、窓ごとに必要日数以上（ConsAllHands, SOFT、<see cref="AllHandsRule"/>）。
/// Wins は <see cref="FreeDay"/> と同じ (開始日, 終了日, 必要日数) の並び。</summary>
public sealed class AllHands
{
    public readonly int GroupIdx;
    public readonly bool[] Banned;
    public readonly int[] Wins;
    public AllHands(int groupIdx, bool[] banned, int[] wins) { GroupIdx = groupIdx; Banned = banned; Wins = wins; }
}

/// <summary>
/// Immutable, index-resolved view of a <see cref="MagiState"/> ready for fast evaluation.
/// Faithfully mirrors the Kotlin/Android app's <c>Problem.kt</c> (which itself mirrors the Web
/// worker's prelude + resolveConstraints()) field-for-field and line-for-line, including its
/// diagnostic side-channels (out-of-range group staff, over-length windows/patterns, unresolved
/// constraint rows) that downstream code (phase 7's V6SanityPort port) will surface to the user.
///
/// This is a plain class (not a record), exactly mirroring Kotlin's <c>class Problem</c> (not
/// <c>data class</c>) — reference equality is intentional and correct here, matching the source.
/// </summary>
public sealed class Problem
{
    public MagiState State { get; }

    /// <summary>[backlog #12(a)・実験段階] true のとき c2/c41/c41s を二値でなく不足量/距離量で評価する
    /// （既定 false=挙動不変）。Kotlin <c>Problem.quantitativeRangeEval</c> と同じ。</summary>
    public bool QuantitativeRangeEval { get; }

    public int S { get; }
    public int T { get; }
    public int K { get; }
    public int G { get; }
    public bool Use2 { get; }

    // [3.410.0/P-06 移植元] groupIdx が群の範囲外だった職員 index。先頭群(0)へ寄せたうえで記録する
    // （黙って寄せると別の群のルールが静かに掛かるため、必ず読み取れるようにする）。
    private readonly List<int> _outOfRangeGroupStaff = new();
    public IReadOnlyList<int> OutOfRangeGroupStaff => _outOfRangeGroupStaff;

    public int[] Sgrp { get; }

    /// <summary>[backlog#24] 休シフトの index（ShiftRole.Rest解決、どのシフトにも付与が無ければnull）。
    /// 曜日平準化(weekly)で「勤務日か休か」を判定。nullのときは最適化/検査の入口(V6SanityPort)で
    /// ブロックする＝ここへ到達する時点でnullは「呼出元がブロックせずに進めた」異常系。</summary>
    public int? RestIdx { get; }

    /// <summary>
    /// startDate の曜日オフセット（%7）。weekday(j)=(dow0+j)%7。曜日平準化(weekly)の曜日バケットに使う。
    /// 絶対曜日ラベルは重要でなく、day j と day j+7 が同一バケットに落ちることのみが必要。
    /// .NET の <see cref="DayOfWeek"/> の数値（Sunday=0..Saturday=6）は、移植元(Kotlin)が計算する
    /// <c>java.time.DayOfWeek.value % 7</c>（Monday=1..Saturday=6,Sunday=0）と数値として完全一致する
    /// （両者とも Sunday=0）ため、変換テーブル無しでそのままキャストできる。
    /// </summary>
    public int Dow0 { get; }

    /// <summary>Allowed shift indices per group (groupShift[g][k]==1).</summary>
    public int[][] Bucket { get; }

    /// <summary>CanDoHas[i][k] = <c>CanDo(i, k)</c>（担当可）の表。正式チェッカーのセル走査が引く。</summary>
    public bool[][] CanDoHas { get; }

    /// <summary>groupMembers[g] = 群gに属する staff index。グループ内公平化(fair)で群メンバー間の回数偏差を均すのに使う。</summary>
    public int[][] GroupMembers { get; }

    /// <summary>Staff indices the optimizer may give a shift to (used by block-fill moves). [3.507.0] 置ける職員＝Placeable。</summary>
    public int[][] StaffForShift { get; }

    /// <summary>[3.507.0 同期] 最適化器が置いてよいシフト（職員別）＝担当可（Bucket）から個人上限 0・実効の目安 0（どちらも休を除く、目安は Android 3.727.92）を外したもの。評価・表示は CanDo のまま
    /// （候補生成・入口 Hf66・最終番兵の基準だけが見る。希望固定は WishLocked が優先。経緯は README「レビュー対応の記録」2026-09-06）。</summary>
    public int[][] Placeable { get; }
    public bool[][] PlaceableHas { get; }

    /// <summary>拡張希望の禁止表（割当を見ずに作る。希望シフト日は空）。採点は見ない。</summary>
    public ExtWishRules.BanTable ExtBan { get; }

    /// <summary>[Android 3.727.92] 日の上限人数が 0 の (日, シフト)（1 人でも人員過剰＝CovOCell(k, j, 1) &gt; 0）。T×K、無ければ null。
    /// 最適化器はここへ置かない（個人の上限 0 と同じ扱い。採点・表示は covO のまま）。</summary>
    public bool[]? DayCapZero => _dayCapZero.Value;
    private readonly Lazy<bool[]?> _dayCapZero;
    private readonly Lazy<bool[]> _dayCapEscape;

    /// <summary>最適化器が置かない表が 1 セルでもあるか（拡張希望の禁止か日の上限 0）。無ければ候補生成の判定は常に false。</summary>
    public bool HasExtBan => ExtBan.Flat is not null || DayCapZero is not null;

    /// <summary>拡張希望の禁止だけ（採点の extWish が読む）。</summary>
    public bool ExtWishBanned(int i, int j, int k) => ExtBan.Banned(i, j, k);

    /// <summary>日の上限 0 で置かないセルか。希望・手動固定でそのシフトになるセルと、置けるシフトがどれも上限 0 の日（逃げ先が無い）は対象外。</summary>
    public bool DayCapBanned(int i, int j, int k)
    {
        var f = DayCapZero;
        if (f is null || i < 0 || i >= S || j < 0 || j >= T || k < 0 || k >= K || !f[j * K + k]) return false;
        return Wish[i][j] != k && Pin[i][j] != k && _dayCapEscape.Value[i * T + j];
    }

    /// <summary>最適化器がセル (i,j) に k を置く候補を捨てるか（拡張希望の禁止・日の上限 0）。旧値は問わない＝禁止から禁止への手も捨てる。</summary>
    public bool ExtBanned(int i, int j, int k) => ExtBan.Banned(i, j, k) || DayCapBanned(i, j, k);

    /// <summary>置いてよいか（MayPlace に ExtBanned を足したもの）。候補生成が読む。</summary>
    public bool MayPlaceAt(int i, int j, int k) => this.MayPlace(i, k) && !ExtBanned(i, j, k);

    /// <summary>wish[i][j] = desired shift index, or -1.</summary>
    public int[][] Wish { get; }

    /// <summary>[#41] Pin[i][j] = 手動固定の値, or -1。最適化器はこのセルを書き換えない（WishLocked/LockTo が読む）。採点は見ない。</summary>
    public int[][] Pin { get; }
    public bool HasPins { get; }

    /// <summary>need1[k][j] / need2[k][j] = required count, or -1 (= no requirement).</summary>
    public int[][] Need1 { get; }
    public int[][] Need2 { get; }

    /// <summary>rangeLo/Hi[i][k] = LimMin/LimMax, or int.MinValue/MaxValue when unset.</summary>
    public int[][] RangeLo { get; }
    public int[][] RangeHi { get; }

    /// <summary>
    /// apt[i][k] = 適切回数（群単位の双方向目標 groupShiftApt[群][シフト]）, or -1 when unset.
    /// 担当可能(canDo=bucket)なシフトのみ展開し、解消不能な幻のapt偏差を作らない（c1 と同じ方針）。
    /// </summary>
    public int[][] Apt { get; }
    /// <summary>[Android 3.508.0/3.509.0] 群目標の設定値（到達範囲クランプ前。個人設定がある組は <see cref="Apt"/> と同じく -1）。
    /// 設定ミス診断が「設定した目標が構造的に届かない」ことを言い続けるために読む。評価・最適化は <see cref="Apt"/> だけを見る。</summary>
    public int[][] AptRaw { get; }

    public IReadOnlyList<C1> Cons1 { get; }
    public IReadOnlyList<C2> Cons2 { get; }
    public IReadOnlyList<C3> Cons3 { get; }
    public IReadOnlyList<C3> Cons3n { get; }
    public IReadOnlyList<C3> Cons3m { get; }
    public IReadOnlyList<C3> Cons3mn { get; }
    public IReadOnlyList<C3w> Cons3w { get; }
    public IReadOnlyList<Gap> ConsGap { get; }
    public IReadOnlyList<FreeDay> ConsFreeDay { get; }
    public IReadOnlyList<AllHands> ConsAllHands { get; }
    /// <summary>[3.542.0] C3wBan[i][j][k] = 翌日 j+1 が希望固定（WishFixed）の X で、Cons3w に (X→k) がある＝
    /// セル (i,j) に k を置くと違反。希望は探索中に動かないので盤面非依存の静的表。Cons3w が空なら null（評価・Δの分岐を無料にする）。</summary>
    public bool[][][]? C3wBan { get; }

    // [監査#9 移植元] 期間より長い連続パターンはパース段階で除外し、(族, パターン表示) をここに記録する。
    private readonly List<(string Family, string Text)> _c3OverT = new();
    public IReadOnlyList<(string Family, string Text)> C3OverT => _c3OverT;

    // [3.309.0 移植元] 存在しないシフト記号を含む連続パターン行。(族, 未定義記号を〈〉で囲んだ行) を記録する。
    private readonly List<(string Family, string Text)> _c3UnknownShift = new();
    public IReadOnlyList<(string Family, string Text)> C3UnknownShift => _c3UnknownShift;

    // [3.412.0/P-04 移植元] 期間より長い窓の要件(cons1)。行は残す（評価の挙動は不変）が理由を記録する。
    private readonly List<string> _c1OverT = new();
    public IReadOnlyList<string> C1OverT => _c1OverT;

    // [3.320.0 移植元] cons1/cons2/cons41/cons42/cons41s/cons42s のうち記号が解決できない・数値が
    // 不正な行。(族ラベル, 行の表示) を記録する。
    private readonly List<(string Family, string Text)> _unresolvedRows = new();
    public IReadOnlyList<(string Family, string Text)> UnresolvedRows => _unresolvedRows;

    public IReadOnlyList<C41> Cons41 { get; }
    public IReadOnlyList<C42> Cons42 { get; }

    // [スキルグループ新設] スキル群の C41/C42 相当（ssk = staff のスキル群index。既存 sgrp とは独立）。
    public int SkillG { get; }
    public int[] Ssk { get; }
    public IReadOnlyList<C41> Cons41s { get; }
    public IReadOnlyList<C42> Cons42s { get; }

    public Problem(MagiState state, bool quantitativeRangeEval = false)
    {
        State = state;
        QuantitativeRangeEval = quantitativeRangeEval;
        S = state.StaffCount;
        T = state.DayCount;
        K = state.ShiftCount;
        G = state.GroupCount;
        Use2 = state.Use2Patterns;

        // ---- property-initializer section (mirrors Problem.kt's immediate `val` initializers) ----

        Sgrp = new int[S];
        for (int i = 0; i < S; i++)
        {
            int g = state.StaffList[i].GroupIdx;
            if (g >= 0 && g < G) Sgrp[i] = g;
            else { _outOfRangeGroupStaff.Add(i); Sgrp[i] = 0; }
        }

        RestIdx = ScheduleUtil.RestShiftIndex(state);

        Dow0 = DateOnly.TryParseExact(state.StartDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var startDateParsed)
            ? (int)startDateParsed.DayOfWeek
            : 0;

        Bucket = new int[G][];
        for (int g = 0; g < G; g++)
        {
            var row = g < state.GroupShift.Count ? state.GroupShift[g] : null;
            var list = new List<int>();
            for (int k = 0; k < K; k++)
            {
                if (row is not null && k < row.Count && row[k] == 1) list.Add(k);
            }
            Bucket[g] = list.ToArray();
        }

        CanDoHas = new bool[S][];
        for (int i = 0; i < S; i++)
        {
            var b = Sgrp[i] >= 0 && Sgrp[i] < Bucket.Length ? Bucket[Sgrp[i]] : null;
            CanDoHas[i] = new bool[K];
            for (int k = 0; k < K; k++) CanDoHas[i][k] = b is not null && Array.IndexOf(b, k) >= 0;
        }

        GroupMembers = new int[G][];
        for (int g = 0; g < G; g++)
        {
            var list = new List<int>();
            for (int i = 0; i < S; i++) if (Sgrp[i] == g) list.Add(i);
            GroupMembers[g] = list.ToArray();
        }

        ExtBan = ExtWishRules.BuildBanTable(state, S, T, K);
        Wish = new int[S][];
        for (int i = 0; i < S; i++)
        {
            Wish[i] = new int[T];
            for (int j = 0; j < T; j++) Wish[i][j] = -1;
        }

        SkillG = state.SkillGroupCount;
        Ssk = new int[S];
        for (int i = 0; i < S; i++) Ssk[i] = state.StaffList[i].SkillIdx;

        // ---- init-block section (mirrors Problem.kt's trailing `init { ... }` block) ----

        foreach (var (key, v) in state.Wishes)
        {
            var p = key.Split(',');
            var iOpt = p.Length > 0 ? KotlinInterop.ToIntOrNull(p[0]) : null;
            if (iOpt is not int i2) continue;
            var jOpt = p.Length > 1 ? KotlinInterop.ToIntOrNull(p[1]) : null;
            if (jOpt is not int j2) continue;
            if (i2 >= 0 && i2 < S && j2 >= 0 && j2 < T) Wish[i2][j2] = v;
        }
        Pin = new int[S][];
        for (int i = 0; i < S; i++) { Pin[i] = new int[T]; Array.Fill(Pin[i], -1); }
        var pinCount = 0;
        foreach (var m in state.ManualPins ?? Array.Empty<ManualPin>())
            if (m.Staff >= 0 && m.Staff < S && m.Day >= 0 && m.Day < T && m.Shift >= 0 && m.Shift < K) { Pin[m.Staff][m.Day] = m.Shift; pinCount++; }
        HasPins = pinCount > 0;

        Need1 = new int[K][];
        Need2 = new int[K][];
        for (int k = 0; k < K; k++)
        {
            Need1[k] = new int[T];
            Need2[k] = new int[T];
            for (int j = 0; j < T; j++)
            {
                Need1[k][j] = NeedAt(state, k, j, false);
                Need2[k][j] = NeedAt(state, k, j, true);
            }
        }

        RangeLo = new int[S][];
        RangeHi = new int[S][];
        for (int i = 0; i < S; i++)
        {
            RangeLo[i] = new int[K];
            RangeHi[i] = new int[K];
            for (int k = 0; k < K; k++) { RangeLo[i][k] = int.MinValue; RangeHi[i][k] = int.MaxValue; }
        }
        foreach (var (key, r) in state.StaffRange)
        {
            var p = key.Split(',');
            var iOpt = p.Length > 0 ? KotlinInterop.ToIntOrNull(p[0]) : null;
            if (iOpt is not int i2) continue;
            var kOpt = p.Length > 1 ? KotlinInterop.ToIntOrNull(p[1]) : null;
            if (kOpt is not int k2) continue;
            if (i2 >= 0 && i2 < S && k2 >= 0 && k2 < K)
            {
                // [Android 3.509.1] 負数は未設定扱い（D9 の「個人設定あり」にも数えない。Sanity 2h が案内する）。
                var lo = KotlinInterop.ToIntOrNull(r.Lo.Trim());
                if (lo is int loV && loV >= 0) RangeLo[i2][k2] = loV;
                var hi = KotlinInterop.ToIntOrNull(r.Hi.Trim());
                if (hi is int hiV && hiV >= 0) RangeHi[i2][k2] = hiV;
            }
        }

        PlaceableHas = new bool[S][];
        Placeable = new int[S][];
        for (int i = 0; i < S; i++)
        {
            var b = Sgrp[i] >= 0 && Sgrp[i] < Bucket.Length ? Bucket[Sgrp[i]] : Array.Empty<int>();
            PlaceableHas[i] = new bool[K];
            var list = new List<int>();
            for (int k = 0; k < K; k++)
            {
                PlaceableHas[i][k] = Array.IndexOf(b, k) >= 0 && !(RangeHi[i][k] == 0 && k != RestIdx);
                if (PlaceableHas[i][k]) list.Add(k);
            }
            Placeable[i] = list.ToArray();
        }
        StaffForShift = new int[K][];
        for (int k = 0; k < K; k++)
        {
            var list = new List<int>();
            for (int i = 0; i < S; i++) if (PlaceableHas[i][k]) list.Add(i);
            StaffForShift[k] = list.ToArray();
        }

        // 適切回数（双方向目標）: state.groupShiftApt[群][シフト] を個人別 apt[i][k] へ展開（群単位＝同群全員に同一目標）。
        // 担当ONシフトのみ（bucket=canDo）有効化し、担当不可シフトの幻のapt偏差を除外する。
        Apt = new int[S][];
        AptRaw = new int[S][];
        for (int i = 0; i < S; i++)
        {
            Apt[i] = new int[K];
            AptRaw[i] = new int[K];
            for (int k = 0; k < K; k++) { Apt[i][k] = -1; AptRaw[i][k] = -1; }
        }
        // [Android 3.508.0] 職員×シフトの希望固定数（到達範囲クランプの実効下限/上限に織り込む）。
        var wishCnt = new int[S][];
        for (int i = 0; i < S; i++)
        {
            wishCnt[i] = new int[K];
            for (int j = 0; j < T; j++) { int w = Wish[i][j]; if (w >= 0 && w < K && this.CanDo(i, w)) wishCnt[i][w]++; }
        }
        for (int i = 0; i < S; i++)
        {
            int g = Sgrp[i];
            if (g < 0 || g >= state.GroupShiftApt.Count) continue;
            var row = state.GroupShiftApt[g];
            var canK = g >= 0 && g < Bucket.Length ? Bucket[g] : null;
            for (int k = 0; k < K; k++)
            {
                if (k >= row.Count) continue;
                var parsed = KotlinInterop.ToIntOrNull(row[k].Trim());
                if (parsed is not int t) continue;
                if (t < 0 || canK is null || Array.IndexOf(canK, k) < 0) continue;
                // [Android 3.509.0/決定 D9] 個人の下限または上限が入っている組には群目標を適用しない（個人設定だけが効く）。
                if (RangeLo[i][k] != int.MinValue || RangeHi[i][k] != int.MaxValue) continue;
                AptRaw[i][k] = t;
                // [Android 3.508.0] 到達範囲へ収める（他シフトの実効上限/下限の合計から決まる、このシフトに必ず来る日数）。
                int sumHi = 0, sumLo = 0;
                for (int k2 = 0; k2 < K; k2++)
                {
                    if (k2 == k) continue;
                    int wc = wishCnt[i][k2];
                    int lo2 = RangeLo[i][k2] == int.MinValue ? 0 : RangeLo[i][k2];
                    int hi2 = PlaceableHas[i][k2] ? (RangeHi[i][k2] == int.MaxValue ? T : RangeHi[i][k2]) : 0;
                    sumLo += Math.Max(lo2, wc);
                    sumHi += Math.Max(hi2, wc);
                }
                int reachLo = Math.Max(T - sumHi, wishCnt[i][k]);
                int reachHi = T - sumLo;
                if (reachLo <= reachHi) { if (t < reachLo) t = reachLo; if (t > reachHi) t = reachHi; }
                Apt[i][k] = t;
            }
        }
        // [Android 3.727.92] 実効の目安が 0 のシフト（休を除く）も置かない（個人上限 0 と同じ扱い）。クランプは上の表で済んでいる。
        for (int i = 0; i < S; i++)
        {
            var list = new List<int>();
            for (int k = 0; k < K; k++)
            {
                if (Apt[i][k] == 0 && k != RestIdx) PlaceableHas[i][k] = false;
                if (PlaceableHas[i][k]) list.Add(k);
            }
            Placeable[i] = list.ToArray();
        }
        for (int k = 0; k < K; k++)
        {
            var list = new List<int>();
            for (int i = 0; i < S; i++) if (PlaceableHas[i][k]) list.Add(i);
            StaffForShift[k] = list.ToArray();
        }
        _dayCapZero = new Lazy<bool[]?>(() =>
        {
            bool[]? f = null;
            for (int j = 0; j < T; j++) for (int k = 0; k < K; k++)
                if (CovOCell(k, j, 1) > 0) (f ??= new bool[T * K])[j * K + k] = true;
            return f;
        });
        _dayCapEscape = new Lazy<bool[]>(() =>
        {
            var f = DayCapZero;
            var e = new bool[S * T];
            for (int i = 0; i < S; i++) for (int j = 0; j < T; j++)
                e[i * T + j] = f is null || Placeable[i].Any(k => !f[j * K + k] && !ExtBan.Banned(i, j, k));
            return e;
        });

        var cons1List = new List<C1>();
        foreach (var it in state.Cons1)
        {
            int d1 = KotlinInterop.ToIntOrNull(it.Day1.Trim()) ?? 0;
            int si = ShiftIdxOf(it.ShiftKigou);
            int d2 = KotlinInterop.ToIntOrNull(it.Day2.Trim()) ?? 0;
            if (d1 > 0 && si >= 0 && d2 > 0)
            {
                // [3.412.0/P-04] 行としては解決できるが窓が期間を超える＝チェッカーが無言で飛ばす。
                // 行は残す（評価の挙動は完全に不変）が、記録して Sanity が理由を案内する。
                if (d1 > T) _c1OverT.Add($"{it.ShiftKigou} を{d1}日で{d2}回以上");
                cons1List.Add(new C1(d1, si, d2));
            }
            else
            {
                _unresolvedRows.Add(("期間の制約", $"{Mark(it.ShiftKigou, si >= 0)} を{it.Day1}日で{it.Day2}回以上"));
            }
        }
        Cons1 = cons1List;

        var cons2List = new List<C2>();
        foreach (var it in state.Cons2)
        {
            int si = ShiftIdxOf(it.ShiftKigou);
            int c = KotlinInterop.ToIntOrNull(it.Count.Trim()) ?? 0;
            if (si >= 0 && c > 0) cons2List.Add(new C2(si, c));
            else _unresolvedRows.Add(("個人の合計", $"{Mark(it.ShiftKigou, si >= 0)} を{it.Count}回以上"));
        }
        Cons2 = cons2List;

        var cons3wList = new List<C3w>();
        foreach (var it in state.Cons3w ?? Array.Empty<C3wRow>())
        {
            int x = ShiftIdxOf(it.WishKigou);
            int y = ShiftIdxOf(it.PrevKigou);
            if (x >= 0 && y >= 0) cons3wList.Add(new C3w(x, y));
            else _unresolvedRows.Add(("希望の前日に禁止", $"{Mark(it.WishKigou, x >= 0)} の希望の前日は {Mark(it.PrevKigou, y >= 0)}"));
        }
        Cons3w = cons3wList;
        var consGapList = new List<Gap>();
        foreach (var it in state.ConsGap ?? Array.Empty<GapRow>())
        {
            int si = ShiftIdxOf(it.ShiftKigou);
            int d = KotlinInterop.ToIntOrNull(it.Days.Trim()) ?? 0;
            if (si >= 0 && d > 0) consGapList.Add(new Gap(si, d));
            else _unresolvedRows.Add(("シフトの間隔", $"{Mark(it.ShiftKigou, si >= 0)} は次まで{it.Days}日以上空ける"));
        }
        ConsGap = consGapList;
        var consFreeDayList = new List<FreeDay>();
        foreach (var r in state.ConsFreeDay ?? Array.Empty<FreeDayRow>())
        {
            int g = GroupIdxOf(r.GroupKigou);
            var xs = r.Shifts.Select(ShiftIdxOf).ToList();
            int n = KotlinInterop.ToIntOrNull(r.Min.Trim()) ?? 0;
            var wins = FreeDayRule.Windows(r.Period, state.StartDate, T);
            if (g >= 0 && xs.Count > 0 && xs.All(x => x >= 0) && n > 0 && wins is { Count: > 0 })
            {
                var banned = new bool[K];
                foreach (var x in xs) banned[x] = true;
                consFreeDayList.Add(new FreeDay(g, banned, wins.SelectMany(w => new[] { w[0], w[1], Math.Min(n, w[1] - w[0] + 1) }).ToArray()));
            }
            else _unresolvedRows.Add(("指定シフト以外の日", $"{Mark(r.GroupKigou, g >= 0)} を {r.Period} に {string.Join("・", r.Shifts.Select(x => Mark(x, ShiftIdxOf(x) >= 0)))} 以外 {r.Min}日以上"));
        }
        ConsFreeDay = consFreeDayList;
        var consAllHandsList = new List<AllHands>();
        foreach (var r in state.ConsAllHands ?? Array.Empty<AllHandsRow>())
        {
            int g = GroupIdxOf(r.GroupKigou);
            var xs = r.Shifts.Select(ShiftIdxOf).ToList();
            int n = KotlinInterop.ToIntOrNull(r.Days.Trim()) ?? 0;
            var wins = FreeDayRule.Windows(r.Period, state.StartDate, T);
            if (g >= 0 && xs.Count > 0 && xs.All(x => x >= 0) && n > 0 && wins is { Count: > 0 })
            {
                var banned = new bool[K];
                foreach (var x in xs) banned[x] = true;
                consAllHandsList.Add(new AllHands(g, banned, wins.SelectMany(w => new[] { w[0], w[1], Math.Min(n, w[1] - w[0] + 1) }).ToArray()));
            }
            else _unresolvedRows.Add(("全員がそろう日", $"{Mark(r.GroupKigou, g >= 0)} の全員が {r.Period} に {string.Join("・", r.Shifts.Select(x => Mark(x, ShiftIdxOf(x) >= 0)))} 以外の日 {r.Days}日以上"));
        }
        ConsAllHands = consAllHandsList;
        if (cons3wList.Count == 0)
        {
            C3wBan = null;
        }
        else
        {
            var ban = new bool[S][][];
            for (int i = 0; i < S; i++)
            {
                var row = new bool[T][];
                for (int j = 0; j < T; j++)
                {
                    var cell = new bool[K];
                    if (j + 1 < T)
                    {
                        int w = Wish[i][j + 1];
                        if (w >= 0 && w < K && this.CanDo(i, w))
                            foreach (var c in cons3wList) if (c.WishIdx == w) cell[c.PrevIdx] = true;
                    }
                    row[j] = cell;
                }
                ban[i] = row;
            }
            C3wBan = ban;
        }

        Cons3 = ResolveC3(state.Cons3, "c3");
        Cons3n = ResolveC3(state.Cons3n, "c3n");
        Cons3m = ResolveC3(state.Cons3m, "c3m");
        Cons3mn = ResolveC3(state.Cons3mn, "c3mn");

        var cons41List = new List<C41>();
        foreach (var it in state.Cons41)
        {
            int gi = GroupIdxOf(it.GroupKigou);
            int si = ShiftIdxOf(it.ShiftKigou);
            bool hasLo = !string.IsNullOrWhiteSpace(it.L);
            bool hasHi = !string.IsNullOrWhiteSpace(it.U);
            int lo = RangeBound(it.L) ?? 0;
            int hi = RangeBound(it.U) ?? int.MaxValue;
            if (gi >= 0 && si >= 0 && (hasLo || hasHi)) cons41List.Add(new C41(gi, si, lo, hi));
            else
            {
                _unresolvedRows.Add(("グループのレンジ",
                    $"{Mark(it.GroupKigou, gi >= 0)} の {Mark(it.ShiftKigou, si >= 0)}（{it.L}〜{it.U}）"));
            }
        }
        Cons41 = cons41List;

        var cons42List = new List<C42>();
        foreach (var it in state.Cons42)
        {
            int g1 = GroupIdxOf(it.G1Kigou);
            int g2 = GroupIdxOf(it.G2Kigou);
            int s1 = ShiftIdxOf(it.S1Kigou);
            int s2 = ShiftIdxOf(it.S2Kigou);
            if (g1 >= 0 && g2 >= 0 && s1 >= 0 && s2 >= 0) cons42List.Add(new C42(g1, s1, g2, s2));
            else
            {
                _unresolvedRows.Add(("グループペア禁止",
                    $"{Mark(it.G1Kigou, g1 >= 0)}/{Mark(it.S1Kigou, s1 >= 0)} × {Mark(it.G2Kigou, g2 >= 0)}/{Mark(it.S2Kigou, s2 >= 0)}"));
            }
        }
        Cons42 = cons42List;

        var cons41sList = new List<C41>();
        foreach (var it in state.Cons41s)
        {
            int gi = SkillGroupIdxOf(it.GroupKigou);
            int si = ShiftIdxOf(it.ShiftKigou);
            bool hasLo = !string.IsNullOrWhiteSpace(it.L);
            bool hasHi = !string.IsNullOrWhiteSpace(it.U);
            int lo = RangeBound(it.L) ?? 0;
            int hi = RangeBound(it.U) ?? int.MaxValue;
            if (gi >= 0 && si >= 0 && (hasLo || hasHi)) cons41sList.Add(new C41(gi, si, lo, hi));
            else
            {
                _unresolvedRows.Add(("スキルグループのレンジ",
                    $"{Mark(it.GroupKigou, gi >= 0)} の {Mark(it.ShiftKigou, si >= 0)}（{it.L}〜{it.U}）"));
            }
        }
        Cons41s = cons41sList;

        var cons42sList = new List<C42>();
        foreach (var it in state.Cons42s)
        {
            int g1 = SkillGroupIdxOf(it.G1Kigou);
            int g2 = SkillGroupIdxOf(it.G2Kigou);
            int s1 = ShiftIdxOf(it.S1Kigou);
            int s2 = ShiftIdxOf(it.S2Kigou);
            if (g1 >= 0 && g2 >= 0 && s1 >= 0 && s2 >= 0) cons42sList.Add(new C42(g1, s1, g2, s2));
            else
            {
                _unresolvedRows.Add(("スキルグループペア禁止",
                    $"{Mark(it.G1Kigou, g1 >= 0)}/{Mark(it.S1Kigou, s1 >= 0)} × {Mark(it.G2Kigou, g2 >= 0)}/{Mark(it.S2Kigou, s2 >= 0)}"));
            }
        }
        Cons42s = cons42sList;
    }

    /// <summary>[3.687.0/R05] グループ/スキルグループのレンジの片側。空欄・数値でない・負は未設定（null＝制限なし）＝設定の見直しの「制限なし」と同じ読み。</summary>
    private static int? RangeBound(string v) => KotlinInterop.ToIntOrNull(v.Trim()) is int n && n >= 0 ? n : null;

    /// <summary>記号が解決できたかを `〈〉` で示す表示（cons3 系の記録と同じ書式）。</summary>
    private static string Mark(string kigou, bool resolved) => resolved ? kigou : $"〈{kigou}〉";

    /// <summary>getNeed(k,j,p2): per-day override, falling back to shift default; -1 == none.</summary>
    private static int NeedAt(MagiState state, int k, int j, bool p2)
    {
        var map = p2 ? state.NeedDay2 : state.NeedDay1;
        if (map.TryGetValue($"{k},{j}", out var v) && !string.IsNullOrWhiteSpace(v))
        {
            var parsed = KotlinInterop.ToIntOrNull(v.Trim());
            if (parsed is int pv) return pv;
        }
        var def = p2 ? state.Shifts[k].Need2 : state.Shifts[k].Need1;
        if (string.IsNullOrWhiteSpace(def)) return -1;
        return KotlinInterop.ToIntOrNull(def.Trim()) ?? -1;
    }

    private int ShiftIdxOf(string kigou)
    {
        for (int i = 0; i < State.Shifts.Count; i++) if (State.Shifts[i].Kigou == kigou) return i;
        return -1;
    }

    private int GroupIdxOf(string kigou)
    {
        for (int i = 0; i < State.Groups.Count; i++) if (State.Groups[i].Kigou == kigou) return i;
        return -1;
    }

    private int SkillGroupIdxOf(string kigou)
    {
        for (int i = 0; i < State.SkillGroups.Count; i++) if (State.SkillGroups[i].Kigou == kigou) return i;
        return -1;
    }

    /// <summary>
    /// resolveC3: truncate the pattern at the first blank symbol; drop the whole row if an
    /// interior symbol is unresolvable (mirrors the Web doc7#4 fix — never compact).
    /// </summary>
    private IReadOnlyList<C3> ResolveC3(IReadOnlyList<C3Row> rows, string fam)
    {
        var result = new List<C3>();
        foreach (var row in rows)
        {
            var c3 = ResolveC3Row(row.Pattern, fam);
            if (c3 is not null) result.Add(c3);
        }
        return result;
    }

    private C3? ResolveC3Row(IReadOnlyList<string> pattern, string fam)
    {
        int end = -1;
        for (int idx = 0; idx < pattern.Count; idx++)
        {
            if (string.IsNullOrWhiteSpace(pattern[idx])) { end = idx; break; }
        }
        var body = end >= 0 ? pattern.Take(end).ToList() : pattern.ToList();
        if (body.Count == 0) return null;

        var seq = new int[body.Count];
        for (int idx = 0; idx < body.Count; idx++)
        {
            int si = ShiftIdxOf(body[idx]);
            if (si < 0)
            {
                // [3.309.0] 無言で捨てず記録する（Sanity が「この行は効いていない」と案内する）。
                var marked = string.Concat(body.Select(t => ShiftIdxOf(t) < 0 ? $"〈{t}〉" : t));
                _c3UnknownShift.Add((fam, marked));
                return null;
            }
            seq[idx] = si;
        }
        if (seq.Length > T)
        {
            // [監査#9] L>期間はどの族でも判定不能/無意味 → 除外して記録（Sanityが案内）
            _c3OverT.Add((fam, string.Concat(body)));
            return null;
        }
        return new C3(seq);
    }

    // [監査#4b 移植元] 被覆セル評価（per-cell OR/AND）— Evaluator/Δ/Checker の単一ソース
    // （VBA本家=Web HF574と三面統一）。
    //   U: 両定義=min(u1,u2)・片方定義=その値（P2単独定義セルも評価）。
    //   O: 両定義=両超過時のみmin(o1,o2)・片方定義=その超過。U>0とO>0は同一セルで両立しない。
    //   実データ(P1=P2)では u1=u2/o1=o2 のため旧・総量min式とビット単位で同値。
    public int CovUCell(int k, int j, int got)
    {
        int lo1 = Need1[k][j];
        int lo2 = Use2 ? Need2[k][j] : -1;
        int u1 = lo1 >= 0 ? Math.Max(lo1 - got, 0) : -1;
        int u2 = lo2 >= 0 ? Math.Max(lo2 - got, 0) : -1;
        if (u1 >= 0 && u2 >= 0) return Math.Min(u1, u2);
        if (u1 >= 0) return u1;
        if (u2 >= 0) return u2;
        return 0;
    }

    public int CovOCell(int k, int j, int got)
    {
        int lo1 = Need1[k][j];
        int lo2 = Use2 ? Need2[k][j] : -1;
        int o1 = lo1 >= 0 ? Math.Max(got - lo1, 0) : -1;
        int o2 = lo2 >= 0 ? Math.Max(got - lo2, 0) : -1;
        if (o1 >= 0 && o2 >= 0) return Math.Min(o1, o2);
        if (o1 >= 0) return o1;
        if (o2 >= 0) return o2;
        return 0;
    }

    /// <summary>
    /// [三連/五連など任意長への配慮] 職員 i の j 列を newK に変えたとき、cons3n（禁止連続, HARD）を
    /// 新たに作るかを判定する。任意長（三連・五連等）を表現できる cons3n ルールに対し、各ルール
    /// (長さd)について j をカバーする開始位置 s の窓を全て調べ、位置jだけ newK に差し替えて残りは
    /// 現在の schedule のまま完全一致(z==d)するかを見る。他セルは変えない=1手の影響範囲チェックとして
    /// 正しい。これは探索の枝刈り（成功率向上のヒント）用途で、最終的な正しさは常に
    /// UnifiedViolationChecker（source of truth、phase 3で移植）が担保する＝本関数の判定が仮に
    /// 見逃しても結果は不変（安全側）。
    /// </summary>
    public bool MakesForbiddenRun(int[][] schedule, int i, int j, int newK)
    {
        if (C3wBanned(i, j, newK)) return true; // [3.542.0] 希望の前日に禁止（Cons3w, HARD）も同じ枝刈りで避ける
        // 窓が日 j を含み seq[j - s] == newK の窓だけが完全一致しうる＝newK が現れる (規則, 位置) の索引だけを見る（判定は全走査と同じ）。
        var index = _c3nOccurrences ??= BuildC3nOccurrences();
        if (newK < 0 || newK >= index.Length) return false;
        var occ = index[newK];
        var row = schedule[i];
        for (int x = 0; x < occ.Length; x += 2)
        {
            var seq = Cons3n[occ[x]].Seq;
            int l0 = occ[x + 1], d = seq.Length, s = j - l0;
            if (s < 0 || s + d > T) continue;
            bool all = true;
            for (int l = 0; l < d; l++)
            {
                if (l != l0 && row[s + l] != seq[l]) { all = false; break; }
            }
            if (all) return true;
        }
        return false;
    }

    /// <summary><see cref="MakesForbiddenRun"/> の索引: シフト k → k が現れる (Cons3n の添字, 並びの位置) の組を平らに並べたもの。盤面に依らない（同時に作られても中身は同じ）。</summary>
    private volatile int[][]? _c3nOccurrences;
    private int[][] BuildC3nOccurrences()
    {
        var res = new int[K][];
        for (int k = 0; k < K; k++)
        {
            var o = new List<int>();
            for (int e = 0; e < Cons3n.Count; e++)
            {
                var seq = Cons3n[e].Seq;
                if (seq.Length < 1 || seq.Length > T) continue;
                for (int l = 0; l < seq.Length; l++) if (seq[l] == k) { o.Add(e); o.Add(l); }
            }
            res[k] = o.ToArray();
        }
        return res;
    }

    /// <summary>[3.542.0] セル (i,j) にシフト k を置くと「希望の前日に禁止」(Cons3w) に当たるか。範囲外は false。</summary>
    public bool C3wBanned(int i, int j, int k)
    {
        var ban = C3wBan;
        if (ban == null || i < 0 || i >= S || j < 0 || j >= T || k < 0 || k >= K) return false;
        return ban[i][j][k];
    }

    /// <summary>
    /// Initial assignment from state.schedule, overwriting a cell with its wish only when the
    /// wished shift is actually in the staff's allowed bucket (Web HF143 capability guard).
    /// </summary>
    public int[][] InitialAssignment()
    {
        var result = new int[S][];
        for (int i = 0; i < S; i++)
        {
            var b = Placeable[i];   // [3.507.0] 穴埋めは置けるシフトから。希望の反映は CanDo 基準（WishLocked と同じ）
            var row = new int[T];
            for (int j = 0; j < T; j++)
            {
                int k = (i < State.Schedule.Count && j < State.Schedule[i].Count) ? State.Schedule[i][j] : -1;
                if (this.WishLocked(i, j)) k = this.LockTo(i, j);
                // [3.410.0/P-01, 3.419.0 移植元] 範囲外セルの寄せ先(restIdx)をこの職員が担当できるか
                // 確認せずに直接使うと、担当不可の群で意図しない groupViol(HARD) を作る。共通規則
                // FillShiftIndex へ委譲する（Ws1Ops 相当の3経路と同じ判断）。
                if (k < 0 || k >= K) k = ScheduleUtil.FillShiftIndex(b, RestIdx);
                row[j] = k;
            }
            result[i] = row;
        }
        return result;
    }
}
