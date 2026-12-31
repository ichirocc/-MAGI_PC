namespace MagiEngine.V6;

/// <summary>
/// CP-SAT のモデル（C++ <c>magi_cpsat::Model</c>＝<c>app/src/main/cpp/magi_cpsat.h</c> の写し。設計と証明は Android の <c>docs/cpsat_formal.md</c>）。
/// 目的は採点と同じ式: 必須の件数（<see cref="HardCount"/>）と、必須の重み込みの重み付き（<see cref="Weighted"/>、fair を除く）。
/// fair は目的（<see cref="Objective"/>）にだけ足す: 母集団が盤面で決まる群は実際と一致し、決まらない群は実際以下＝下限は常に正しい。
/// 盤面は S*T の平らな配列（空きは -1）。
/// </summary>
internal sealed class CpsatModel
{
    /// <summary>族ごとの組み立て（<see cref="Options.Families"/> のビット）。</summary>
    [Flags]
    internal enum Fam
    {
        C1 = 1, C2 = 2, C41 = 4, C42 = 8, C3 = 16, Cells = 32, Counts = 64, Weekly = 128, Coverage = 256, Fair = 512, Gap = 1024, FreeDay = 2048, AllHands = 4096,
        All = 8191,
        /// <summary>必須を持つ族だけ（必須の件数はこの 3 つだけで決まる）。</summary>
        HardOnly = C3 | Cells | Coverage,
    }

    internal sealed record Options
    {
        public double MaxSeconds { get; init; } = 10.0;
        public int Workers { get; init; } = 4;
        public long RandomSeed { get; init; } = 1;
        /// <summary>0 以上: 必須の件数をこの値以下に固定して第 2 段だけ解く。</summary>
        public long HardCap { get; init; } = -1;
        public Func<bool>? Stop { get; init; }
        /// <summary>指定したセルを指定値に固定する（-1 は自由）。</summary>
        public int[]? Force { get; init; }
        /// <summary>全セルを hint の値に固定する（モデルの採点を照合するテスト用）。</summary>
        public bool FixToHint { get; init; }
        /// <summary>各セルの選択肢に hint（入力）の値を足す（入力が置けないシフトを含んでも、エンジンと同じく残せる）。</summary>
        public bool KeepInputValues { get; init; } = true;
        public IReadOnlyList<string>? Subsolvers { get; init; }
        public Fam Families { get; init; } = Fam.All;
        /// <summary>fair の基準を hint の盤面の値に固定する（解き直し用。実際の値以下とは限らない＝下限の計算では使わない）。</summary>
        public bool FairFixedRef { get; init; }
        /// <summary>グループ内の偏り（fair）1 件を、採点の重みの代わりにこの点と見る（0 は採点の重みのまま）。<see cref="EvenShifts"/>（K 個、null は全部）のシフトだけ。</summary>
        public int EvenPoints { get; init; }
        public bool[]? EvenShifts { get; init; }
        /// <summary>目安の回数との差（apt）・個人の合計（c2）の 1 件を、採点の重みの代わりにこの点と見る（0 は採点の重みのまま）。</summary>
        public int TargetPoints { get; init; }
        /// <summary>(職員, シフト) の回数の窓（S*K、-1 は縛らない）。</summary>
        public int[]? CountMin { get; init; }
        public int[]? CountMax { get; init; }
        /// <summary>日の上限 0 のセルも選択肢に入れる（救済用。拡張希望の禁止は外したまま）。</summary>
        public bool AllowDayCap { get; init; }
        /// <summary>救済の前の盤面（S*T）。違う値で上限 0 のセルへ置いた数は <see cref="CapPlaced"/>、違う値のセルの数は <see cref="Moved"/>。</summary>
        public int[]? CapBase { get; init; }
        /// <summary>全員がそろう日の規則 AllHandsRow の窓 AllHandsWin（0 始まり）だけ、不足を AllHandsMax 日までに縛る（<see cref="CpsatSolver.AllHandsWeek"/> 用。-1 は縛らない）。</summary>
        public int AllHandsRow { get; init; } = -1;
        public int AllHandsWin { get; init; } = -1;
        public int AllHandsMax { get; init; }
        /// <summary>個人の下限割れ・上限超過の合計をこの値以下に縛る（<see cref="CpsatSolver.RangeFix"/> 用。-1 は縛らない）。</summary>
        public long RangeOutMax { get; init; } = -1;
    }

    private const int HGroupViol = 11000, HCovU = 10000, HC3n = 9000, HC3w = 9000, HPref = 8000, HExtWish = 8000;

    private readonly Problem _p;
    private readonly ObjectiveWeights.SoftSet _w = ObjectiveWeights.Soft();
    private readonly int S, T, K;
    private readonly int _rest;
    private readonly List<(int K, BVar V)>?[] _vars;
    private readonly int[] _fixed;
    private readonly Lin[] _cnt;
    private readonly Lin _fair = new();
    /// <summary>個人の下限割れ＋上限超過の合計（重みなし）。</summary>
    private readonly Lin _rangeOut = new();

    public CpBuilder Cp { get; } = new();
    public Lin HardCount { get; } = new();
    public Lin Weighted { get; } = new();
    public Lin Objective => Weighted + _fair;
    public Lin CapPlaced { get; } = new();
    public Lin Moved { get; } = new();
    /// <summary>指定シフト以外の日の不足日数（重みなし）。</summary>
    public Lin FreeDayShort { get; } = new();
    /// <summary>変数を持つマスのすべてに hint の値があったか（<see cref="CpsatSolver.CompleteHint"/> で全変数のヒントへ広げられる）。</summary>
    public bool FullyHinted { get; private set; } = true;
    public Lin CountOf(int i, int k) => _cnt[i * K + k];

    public CpsatModel(Problem p)
    {
        _p = p; S = p.S; T = p.T; K = p.K; _rest = p.RestIdx ?? -1;
        _vars = new List<(int, BVar)>?[S * T];
        _fixed = new int[S * T]; Array.Fill(_fixed, -1);
        _cnt = new Lin[S * K];
        // 必須の重みの写し漏れを、解く前に見つける（値の単一の真実は MirrorKeys）。
        foreach (var (k, w) in new[] { ("groupViol", HGroupViol), ("covU", HCovU), ("c3n", HC3n), ("c3w", HC3w), ("pref", HPref), ("extWish", HExtWish) })
            if ((int)MirrorKeys.WeightOf(k) != w) throw new InvalidOperationException($"CpsatModel の必須の重み {k}={w} が MirrorKeys と違う");
    }

    public CpsatModel Build(int[]? hint, Options opt)
    {
        MakeVars(hint, opt);
        var f = opt.Families;
        if (f.HasFlag(Fam.C1)) AddC1();
        if (f.HasFlag(Fam.C2)) AddC2(opt.TargetPoints > 0 ? opt.TargetPoints : _w.C2);
        if (f.HasFlag(Fam.C41)) { AddC41(_p.Cons41, _p.Sgrp, _w.C41); AddC41(_p.Cons41s, _p.Ssk, _w.C41s); }
        if (f.HasFlag(Fam.C42)) { AddC42(_p.Cons42, _p.Sgrp, _w.C42); AddC42(_p.Cons42s, _p.Ssk, _w.C42s); }
        if (f.HasFlag(Fam.C3))
        {
            AddC3(_p.Cons3, false, _w.C3, false);
            AddC3(_p.Cons3n, true, 0, true);
            AddC3(_p.Cons3m, false, _w.C3m, false);
            AddC3(_p.Cons3mn, true, _w.C3mn, false);
        }
        if (f.HasFlag(Fam.Cells)) AddCells();
        AddCounts(f.HasFlag(Fam.Counts), opt.TargetPoints > 0 ? opt.TargetPoints : _w.Apt);
        AddCountLimits(opt);
        if (opt.RangeOutMax >= 0) Cp.Le(_rangeOut, opt.RangeOutMax);
        if (f.HasFlag(Fam.Weekly)) AddWeekly();
        if (f.HasFlag(Fam.Coverage)) AddCoverage();
        if (f.HasFlag(Fam.Fair)) AddFair(hint, opt);
        if (f.HasFlag(Fam.Gap)) AddGap();
        if (f.HasFlag(Fam.FreeDay)) AddFreeDay();
        if (f.HasFlag(Fam.AllHands)) AddAllHands(opt);
        return this;
    }

    /// <summary>盤面 b の値に全マスを縛る（定義域と式はそのまま＝モデルの採点の検査用）。定義域に無い値のマスがあれば false（縛らない）。</summary>
    public bool PinBoard(int[] b)
    {
        for (var c = 0; c < b.Length; c++)
        {
            if (_vars[c] is not { } cell) { if (_fixed[c] != b[c]) return false; continue; }
            if (!cell.Exists(kv => kv.K == b[c])) return false;
        }
        for (var c = 0; c < b.Length; c++)
            if (_vars[c] is { } cell) foreach (var (k, v) in cell) Cp.Fix(v, k == b[c]);
        return true;
    }

    public int[] BoardFrom(Func<int, long> value)
    {
        var b = new int[S * T];
        for (var c = 0; c < b.Length; c++)
        {
            b[c] = _fixed[c];
            if (_vars[c] is { } cell) foreach (var (k, v) in cell) if (value(v.Id) != 0) { b[c] = k; break; }
        }
        return b;
    }

    // ---- 部品 ----

    /// <summary>セル (i,j) がシフト k か（定数 0/1 または変数）を式へ足す。</summary>
    private void AddX(Lin to, int i, int j, int k, long mul = 1)
    {
        var c = i * T + j;
        if (_vars[c] is not { } cell) { if (_fixed[c] == k) to.Const += mul; return; }
        foreach (var kv in cell) if (kv.K == k) { to.Terms.Add((kv.V.Id, mul)); return; }
    }
    private Lin X(int i, int j, int k) { var e = new Lin(); AddX(e, i, j, k); return e; }
    private bool MayBe(int i, int j, int k)
    {
        var c = i * T + j;
        return _vars[c] is { } cell ? cell.Exists(kv => kv.K == k) : _fixed[c] == k;
    }
    private void AddHard(Lin e, long w) { HardCount.Add(e); Weighted.Add(e, w); }
    private void AddSoft(Lin e, long w) => Weighted.Add(e, w);
    private void AddSoft(long v, long w) => Weighted.Const += v * w;
    private void AddRange(Lin e, long w) { _rangeOut.Add(e); AddSoft(e, w); }

    private void MakeVars(int[]? hint, Options opt)
    {
        for (var i = 0; i < S; i++)
            for (var j = 0; j < T; j++)
            {
                var c = i * T + j;
                var h = hint?[c] ?? -1;
                var bas = opt.CapBase?[c] ?? -1;
                var inV = bas >= 0 ? bas : h;   // 入力の値（救済の②以降のヒントは途中の解＝入力は CapBase で受け取る）
                var forced = opt.Force is { } fo && fo[c] >= 0 ? fo[c] : -1;
                if (opt.FixToHint) forced = h;
                // 希望固定（手動固定でない）は「希望どおり」か「入力のまま」（規則 A＝KeepsWishPins）。
                var locked = _p.WishLocked(i, j);
                var wishOrInput = forced < 0 && locked && !_p.Pinned(i, j) && opt.KeepInputValues && inV >= 0 && inV < K && inV != _p.Wish[i][j];
                if (forced < 0 && !wishOrInput && locked) forced = _p.LockTo(i, j);
                if (forced >= 0) { _fixed[c] = forced; continue; }
                var dom = new List<int>();
                if (wishOrInput) { dom.Add(_p.Wish[i][j]); dom.Add(inV); }
                else foreach (var k in _p.Placeable[i]) if (!(opt.AllowDayCap ? _p.ExtWishBanned(i, j, k) : _p.ExtBanned(i, j, k))) dom.Add(k);
                // 入力の値はエンジンが動かさずに残せる（置かない規則は新しく置く手だけ）＝到達できる範囲に入れる。
                if (opt.KeepInputValues && h >= 0 && h < K && !dom.Contains(h)) dom.Add(h);
                if (!wishOrInput && bas >= 0 && bas < K && !dom.Contains(bas)) dom.Add(bas);
                if (dom.Count == 0) { _fixed[c] = h >= 0 ? h : _rest; continue; }
                if (dom.Count == 1) { _fixed[c] = dom[0]; continue; }
                if (h < 0) FullyHinted = false;
                var cell = new List<(int K, BVar V)>(dom.Count);
                foreach (var k in dom)
                {
                    var v = Cp.NewBool();
                    cell.Add((k, v));
                    if (h >= 0) Cp.Hint(v, h == k);
                    if (bas >= 0 && k != bas) { Moved.Add(v); if (_p.DayCapBanned(i, j, k)) CapPlaced.Add(v); }
                }
                _vars[c] = cell;
                Cp.ExactlyOne(cell.Select(kv => kv.V));
            }
    }

    // c1（C1Cost）: まとまりの 2 乗は窓ごとの増分 f_w×(2r_{w−1}+f_w) の和（r＝まとまりの途中の和、不足の無い窓で 0）。
    //   f_w を「不足が t 以上」の 0/1 b_{w,t} で表すと f² = Σ(2t−1)b、f×r = Σ y（y＝b なら r_{w−1}、でなければ 0）で掛け算が要らない。
    //   どれも等式＝途中の解でも採点が一致。
    private void AddC1()
    {
        foreach (var c in _p.Cons1)
            for (var i = 0; i < S; i++)
            {
                if (!_p.C1Applies(i, c.ShiftIdx) || c.Day1 <= 0 || c.Day1 > T) continue;
                var W = T - c.Day1 + 1;
                var rMax = (long)c.Day2 * W;
                var zs = new Lin[W];
                var fc = new long[W];
                var allConst = true;
                for (var j = 0; j < W; j++)
                {
                    var z = new Lin();
                    for (var l = 0; l < c.Day1; l++) AddX(z, i, j + l, c.ShiftIdx);
                    if (z.IsConst(out var cz)) fc[j] = Math.Max(0L, c.Day2 - cz);
                    else { fc[j] = -1; allConst = false; }
                    zs[j] = z;
                }
                if (allConst)
                {
                    var acc = new C1Cost.Acc();
                    foreach (var f in fc) acc.Add((int)f);
                    AddSoft(acc.End(), _w.C1);
                    continue;
                }
                Lin? prev = null;   // r_{w−1}（null は定数 0）
                for (var j = 0; j < W; j++)
                {
                    var f = new Lin();
                    var b1 = default(BVar);
                    if (fc[j] >= 0)
                    {
                        f.Const = fc[j];
                        if (fc[j] > 0)
                        {
                            AddSoft(fc[j] * fc[j], _w.C1);
                            if (prev is not null) AddSoft(prev, 2 * fc[j] * _w.C1);
                        }
                    }
                    else
                        for (var t = 1; t <= c.Day2; t++)
                        {
                            var b = Cp.NewBool();
                            Cp.Le(zs[j], c.Day2 - t, b.Id);
                            Cp.Ge(zs[j], c.Day2 - t + 1, b.Not);
                            f.Add(b);
                            AddSoft(b, (2 * t - 1) * _w.C1);
                            if (prev is not null)
                            {
                                var y = Cp.NewInt(0, rMax);
                                Cp.Eq(y, prev, b.Id);
                                Cp.Eq(y, 0, b.Not);
                                AddSoft(y, 2 * _w.C1);
                            }
                            if (t == 1) b1 = b;
                        }
                    if (j + 1 == W) break;
                    // r_w: 不足の窓なら r_{w−1}+f_w、でなければ 0
                    if (fc[j] == 0) { prev = null; continue; }
                    var r = Cp.NewInt(0, rMax);
                    var next = prev is null ? f : prev + f;
                    if (fc[j] > 0) Cp.Eq(r, next);
                    else { Cp.Eq(r, next, b1.Id); Cp.Eq(r, 0, b1.Not); }
                    prev = r;
                }
            }
    }

    // シフトの間隔（GapRule）: 日 e と日 s（2 ≤ s−e < n）がどちらも x で、間に x が 1 日も無ければ不足 n−(s−e)。
    private void AddGap()
    {
        foreach (var c in _p.ConsGap)
            for (var i = 0; i < S; i++)
            {
                if (!_p.C1Applies(i, c.ShiftIdx)) continue;
                for (var e = 0; e < T; e++)
                    for (var s = e + 2; s < T && s - e < c.Days; s++)
                    {
                        var r = new Lin(-1);
                        AddX(r, i, e, c.ShiftIdx); AddX(r, i, s, c.ShiftIdx);
                        for (var t = e + 1; t < s; t++) AddX(r, i, t, c.ShiftIdx, -1);
                        var w = (c.Days - (s - e)) * _w.Gap;
                        if (r.IsConst(out var cr)) { if (cr > 0) AddSoft(1, w); continue; }
                        var v = Cp.NewBool();
                        Cp.Ge(v, r);
                        AddSoft(v, w);
                    }
            }
    }

    // 指定シフト以外の日（FreeDayRule）: 不足 d ≥ 必要日数 − (窓の日数 − 指定シフトの日数)。空きセルも指定以外。
    private void AddFreeDay()
    {
        foreach (var c in _p.ConsFreeDay)
            foreach (var i in _p.GroupMembers[c.GroupIdx])
                for (var t = 0; t + 2 < c.Wins.Length; t += 3)
                {
                    int a = c.Wins[t], b = c.Wins[t + 1], req = c.Wins[t + 2], len = b - a + 1;
                    var nb = new Lin();
                    for (var j = a; j <= b; j++) for (var k = 0; k < K; k++) if (c.Banned[k]) AddX(nb, i, j, k);
                    long need = req - len;
                    if (nb.IsConst(out var cn)) { if (need + cn > 0) { AddSoft(need + cn, _w.FreeDay); FreeDayShort.Const += need + cn; } continue; }
                    if (need + len <= 0) continue;
                    var d = Cp.NewInt(0, req);
                    Cp.Ge(d - nb, need);
                    AddSoft(d, _w.FreeDay);
                    FreeDayShort.Add(d);
                }
    }

    // 全員がそろう日（AllHandsRule）: 日 j がそろう y_j は各メンバーの出勤以下、不足 d ≥ 必要日数 − Σy_j。決まっているマスは畳む。
    private void AddAllHands(Options opt)
    {
        for (var r = 0; r < _p.ConsAllHands.Count; r++)
        {
            var c = _p.ConsAllHands[r];
            var m = _p.GroupMembers[c.GroupIdx];
            if (m.Length == 0) continue;
            for (var t = 0; t + 2 < c.Wins.Length; t += 3)
            {
                int a = c.Wins[t], b = c.Wins[t + 1], req = c.Wins[t + 2];
                long fixedOk = 0;
                var ys = new Lin();
                for (var j = a; j <= b; j++)
                {
                    var pres = new List<Lin>();
                    var dead = false;
                    foreach (var i in m)
                    {
                        var e = new Lin();
                        for (var k = 0; k < K; k++) if (!c.Banned[k]) AddX(e, i, j, k);
                        if (e.IsConst(out var cv)) { if (cv <= 0) { dead = true; break; } continue; }
                        pres.Add(e);
                    }
                    if (dead) continue;
                    if (pres.Count == 0) { fixedOk++; continue; }
                    var y = Cp.NewBool();
                    foreach (var e in pres) Cp.Le(y, e);
                    ys.Add(y);
                }
                var need = req - fixedOk;
                if (need <= 0) continue;
                var bound = r == opt.AllHandsRow && t / 3 == opt.AllHandsWin;
                if (ys.Terms.Count == 0)
                {
                    AddSoft(need, _w.AllHands);
                    if (bound) Cp.Le(new Lin { Const = need }, opt.AllHandsMax);
                    continue;
                }
                var d = Cp.NewInt(0, need);
                Cp.Ge(d + ys, need);
                if (bound) Cp.Le(d, opt.AllHandsMax);
                AddSoft(d, _w.AllHands);
            }
        }
    }

    private void AddC2(long weight)
    {
        foreach (var c in _p.Cons2)
            for (var i = 0; i < S; i++)
            {
                if (!_p.CanDo(i, c.ShiftIdx)) continue;
                var z = new Lin();
                for (var j = 0; j < T; j++) AddX(z, i, j, c.ShiftIdx);
                if (z.IsConst(out var cz)) { if (cz < c.Count) AddSoft(1, weight); continue; }
                var f = Cp.NewBool();
                Cp.Ge(z.Add(f, c.Count), c.Count);
                AddSoft(f, weight);
            }
    }

    private Lin GroupDay(int[] grp, int g, int s, int j)
    {
        var z = new Lin();
        for (var i = 0; i < S; i++) if (grp[i] == g) AddX(z, i, j, s);
        return z;
    }

    private void AddC41(IReadOnlyList<C41> list, int[] grp, long w)
    {
        foreach (var c in list)
        {
            var m = grp.Count(g => g == c.GroupIdx);
            for (var j = 0; j < T; j++)
            {
                var z = GroupDay(grp, c.GroupIdx, c.ShiftIdx, j);
                if (z.IsConst(out var cz)) { if (cz < c.L || c.U < cz) AddSoft(1, w); continue; }
                var f = Cp.NewBool();
                if (c.L > 0) Cp.Ge(z + (long)c.L * f, c.L);
                if (c.U < m) Cp.Le(z - (long)(m - c.U) * f, c.U);
                AddSoft(f, w);
            }
        }
    }

    private void AddC42(IReadOnlyList<C42> list, int[] grp, long w)
    {
        foreach (var c in list)
        {
            int m1 = grp.Count(g => g == c.G1), m2 = grp.Count(g => g == c.G2);
            for (var j = 0; j < T; j++)
            {
                var z1 = GroupDay(grp, c.G1, c.S1, j);
                var const1 = z1.IsConst(out var c1);
                if (c.G1 == c.G2 && c.S1 == c.S2)
                {
                    if (const1) { AddSoft(c1 * (c1 - 1) / 2, w); continue; }
                    var pr = Cp.NewInt(0, (long)m1 * (m1 - 1) / 2);
                    // n(n-1)/2 は凸＝整数点の接線の上側で表せる（最小化で等号になる）。
                    for (var t = 1; t < m1; t++) Cp.Ge(pr, t * z1 - (long)t * (t + 1) / 2);
                    AddSoft(pr, w);
                    continue;
                }
                var z2 = GroupDay(grp, c.G2, c.S2, j);
                var const2 = z2.IsConst(out var c2);
                if (const1 && const2) { AddSoft(c1 * c2, w); continue; }
                if (const1) { AddSoft(z2, c1 * w); continue; }
                if (const2) { AddSoft(z1, c2 * w); continue; }
                var n1 = Cp.NewInt(0, m1); Cp.Eq(n1, z1);
                var n2 = Cp.NewInt(0, m2); Cp.Eq(n2, z2);
                var prod = Cp.NewInt(0, (long)m1 * m2);
                Cp.MulEq(prod, n1, n2);
                AddSoft(prod, w);
            }
        }
    }

    // c3 族。forbidden（c3n/c3mn）は窓マッチの #fire、非 forbidden の複数シフト連は C3Run.WantFires の #fire、単一シフト連は run の不足。
    private void AddC3(IReadOnlyList<C3> list, bool forbidden, long w, bool hard)
    {
        void Add(Lin e) { if (hard) AddHard(e, HC3n); else AddSoft(e, w); }
        // 推奨の並び（複数シフト）の、規則ごと・職員ごとの「完成した窓」。覆いは同じシフトで始まる規則どうしで共有する。
        var full = new Lin[list.Count][][];
        if (!forbidden)
            for (var e = 0; e < list.Count; e++)
                if (list[e].Seq is { Length: > 0 } s && !C3Run.IsSingleShiftSeq(s)) full[e] = Enumerable.Range(0, S).Select(i => FullMatches(i, s)).ToArray();
        for (var self = 0; self < list.Count; self++)
        {
            var c = list[self];
            var seq = c.Seq;
            var D = seq.Length;
            if (D == 0) continue;
            var covers = forbidden ? Array.Empty<int>() : C3Run.CoverRules(list, seq);
            if (!forbidden && C3Run.IsSingleShiftSeq(seq)) { AddRunDeficit(seq[0], D, Add); continue; }
            for (var i = 0; i < S; i++)
            {
                for (var j = 0; j + D <= T; j++)
                {
                    if (!MayBe(i, j, seq[0])) continue;
                    var restMay = true;
                    for (var l = 1; l < D && restMay; l++) restMay = MayBe(i, j + l, seq[l]);
                    if (forbidden)
                    {
                        if (!restMay) continue;
                        var m = new Lin();
                        for (var l = 0; l < D; l++) AddX(m, i, j + l, seq[l]);
                        if (m.IsConst(out var cm)) { if (cm == D) Add(new Lin(1)); continue; }
                        var fb = Cp.NewBool();
                        Cp.Ge(fb, m - (D - 1));
                        Add(fb);
                        continue;
                    }
                    // fire＝先頭が一致し、残りのどれかが一致しない（同じシフトで始まる並びが完成した窓の中なら数えない、C3Run.WantFires）。
                    var x0 = X(i, j, seq[0]);
                    var rest = Enumerable.Range(1, D - 1).Select(l => X(i, j + l, seq[l])).ToList();
                    var cover = new Lin();
                    foreach (var q in covers)
                        for (var l = q == self ? 1 : 0; l < list[q].Seq.Length && j - l >= 0; l++) cover.Add(full[q][i][j - l]);
                    var coverConst = cover.IsConst(out var cv);
                    if (coverConst && cv >= 1) continue;
                    if (!coverConst)
                    {
                        var fc = Cp.NewBool();
                        if (!restMay) Cp.Ge(fc + cover, x0);
                        else foreach (var r in rest) Cp.Ge((fc + cover).Add(r), x0);
                        Add(fc);
                        continue;
                    }
                    if (!restMay) { Add(x0); continue; }   // 残りが一致し得ない＝先頭が一致すれば必ず fire
                    if (rest.All(r => r.Terms.Count == 0))
                    {
                        if (rest.Any(r => r.Const == 0)) Add(x0);
                        continue;
                    }
                    // f >= x0 − r_l（各 l）。補助変数を置かない＝線形緩和が強い。
                    var f = Cp.NewBool();
                    foreach (var r in rest) Cp.Ge(f + r, x0);
                    Add(f);
                }
            }
        }
    }

    /// <summary>推奨の並び: 日 st から始まる窓が全体一致なら 1 になり得る式（各セル以下＝一致していなければ 0）。</summary>
    private Lin[] FullMatches(int i, int[] seq)
    {
        var D = seq.Length;
        var full = new Lin[T];
        for (var st = 0; st < T; st++) full[st] = new Lin();
        for (var st = 0; st + D <= T; st++)
        {
            bool possible = true, allOne = true;
            for (var l = 0; l < D && possible; l++)
            {
                if (!MayBe(i, st + l, seq[l])) possible = false;
                else if (!(X(i, st + l, seq[l]).IsConst(out var v) && v == 1)) allOne = false;
            }
            if (!possible) continue;
            if (allOne) { full[st] = new Lin(1); continue; }
            var m = Cp.NewBool();
            for (var l = 0; l < D; l++) Cp.Le(m, X(i, st + l, seq[l]));
            full[st] = m;
        }
        return full;
    }

    // run の不足（C3Run.RowDeficit）: 連の始まり s ごとに Σ_{t=1}^{L-1} y_t、y_t＝[始まり ∧ 連が s+t まで届かない]。
    //   y_t >= y_{t−1}・y_t >= start − x_{s+t}。月末を越える日・置けない日は x=0。
    private void AddRunDeficit(int k, int L, Action<Lin> add)
    {
        if (L <= 1) return;
        for (var i = 0; i < S; i++)
            for (var s = 0; s < T; s++)
            {
                if (!MayBe(i, s, k)) continue;
                var start = X(i, s, k);
                if (s > 0) AddX(start, i, s - 1, k, -1);
                if (start.IsConst(out var sv) && sv <= 0) continue;
                BVar? prev = null;
                for (var t = 1; t < L; t++)
                {
                    var y = Cp.NewBool();
                    var e = Lin.Var(y.Id);
                    if (s + t < T) AddX(e, i, s + t, k);
                    Cp.Ge(e, start);
                    if (prev is { } q) Cp.Ge(y, q);
                    add(y);
                    prev = y;
                }
            }
    }

    // セル単位の必須: pref（実現可能な希望）・groupViol・c3w・extWish。
    private void AddCells()
    {
        for (var i = 0; i < S; i++)
            for (var j = 0; j < T; j++)
            {
                if (_p.WishFixed(i, j)) AddHard(new Lin(1) - X(i, j, _p.Wish[i][j]), HPref);
                for (var k = 0; k < K; k++)
                {
                    if (!MayBe(i, j, k)) continue;
                    if (!_p.CanDo(i, k)) AddHard(X(i, j, k), HGroupViol);
                    if (_p.C3wBanned(i, j, k)) AddHard(X(i, j, k), HC3w);
                    if (_p.ExtWishBanned(i, j, k)) AddHard(X(i, j, k), HExtWish);
                }
            }
    }

    private void AddCounts(bool penalties, long aptWeight)
    {
        for (var i = 0; i < S; i++)
            for (var k = 0; k < K; k++)
            {
                var n = new Lin();
                for (var j = 0; j < T; j++) AddX(n, i, j, k);
                _cnt[i * K + k] = n;
                if (!penalties) continue;
                int lo = _p.RangeLo[i][k], hi = _p.RangeHi[i][k], t = _p.Apt[i][k];
                var cst = n.IsConst(out var cn);
                if (lo != int.MinValue && lo != 0 && _p.CanDo(i, k))
                {
                    if (cst) AddRange(new Lin(Math.Max(0L, lo - cn)), _w.Low);
                    else { var d = Cp.NewInt(0, lo); Cp.Ge(d + n, lo); AddRange(d, _w.Low); }
                }
                if (hi != int.MaxValue)
                {
                    if (cst) AddRange(new Lin(Math.Max(0L, cn - hi)), _w.High);
                    else if (hi < T) { var d = Cp.NewInt(0, T); Cp.Ge(d - n, -(long)hi); AddRange(d, _w.High); }
                }
                if (t >= 0)
                {
                    if (cst) AddSoft(Math.Abs(cn - t), aptWeight);
                    else { var d = Cp.NewInt(0, Math.Max(T, t)); Cp.Ge(d - n, -(long)t); Cp.Ge(d + n, t); AddSoft(d, aptWeight); }
                }
            }
    }

    private void AddCountLimits(Options opt)
    {
        for (var c = 0; c < _cnt.Length; c++)
        {
            if (opt.CountMin is { } mn && mn[c] >= 0) Cp.Ge(_cnt[c], mn[c]);
            if (opt.CountMax is { } mx && mx[c] >= 0) Cp.Le(_cnt[c], mx[c]);
        }
    }

    // weekly: Σ_d |7 w_d − c| を 7 で割った切り捨て。7q >= Σe − 6 の最小 q。
    private void AddWeekly()
    {
        if (_w.Weekly == 0) return;
        for (var i = 0; i < S; i++)
            for (var k = 0; k < K; k++)
            {
                var n = _cnt[i * K + k];
                var wd = new Lin[7];
                for (var d = 0; d < 7; d++) wd[d] = new Lin();
                for (var j = 0; j < T; j++) AddX(wd[(_p.Dow0 + j) % 7], i, j, k);
                if (n.Terms.Count == 0)
                {
                    AddSoft(ScheduleUtil.WeeklyDevOfBucket(wd.Select(x => (int)x.Const).ToArray()), _w.Weekly);
                    continue;
                }
                var sum = new Lin();
                for (var d = 0; d < 7; d++)
                {
                    var e = Cp.NewInt(0, 7L * T);
                    Cp.Ge(e - 7 * wd[d] + n, 0);
                    Cp.Ge(e + 7 * wd[d] - n, 0);
                    sum.Add(e);
                }
                var q = Cp.NewInt(0, 2L * T);
                Cp.Ge(7 * q - sum, -6);
                AddSoft(q, _w.Weekly);
            }
    }

    // 被覆: covU＝max(0, min(定義された必要数) − got)、covO＝max(0, got − max(定義された必要数))（per-cell OR/AND と同値）。
    private void AddCoverage()
    {
        for (var k = 0; k < K; k++)
            for (var j = 0; j < T; j++)
            {
                if (!NeedRange(_p, k, j, out var lmin, out var lmax)) continue;
                var got = new Lin();
                for (var i = 0; i < S; i++) AddX(got, i, j, k);
                if (got.IsConst(out var cg))
                {
                    AddHard(new Lin(Math.Max(0L, lmin - cg)), HCovU);
                    AddSoft(Math.Max(0L, cg - lmax), _w.CovO);
                    continue;
                }
                if (lmin > 0) { var u = Cp.NewInt(0, lmin); Cp.Ge(u + got, lmin); AddHard(u, HCovU); }
                if (lmax < S) { var o = Cp.NewInt(0, S); Cp.Ge(o - got, -(long)lmax); AddSoft(o, _w.CovO); }
            }
    }

    /// <summary>日 j・シフト k の必要人数（2 つの定義の小さい方・大きい方）。どちらも無ければ false。</summary>
    internal static bool NeedRange(Problem p, int k, int j, out int lmin, out int lmax)
    {
        int lo1 = p.Need1[k][j], lo2 = p.Use2 ? p.Need2[k][j] : -1;
        lmin = lo1 >= 0 && lo2 >= 0 ? Math.Min(lo1, lo2) : Math.Max(lo1, lo2);
        lmax = Math.Max(lo1, lo2);
        return lo1 >= 0 || lo2 >= 0;
    }

    // ---- fair ----

    // 群×担当シフトごとに実際の fair（FairDevOfBucket）以下の値を足す。母集団が盤面で決まる群は実際と一致、
    //   決まらない群（回数が変わり得る置けない人がいる）は基準を自由にした最小。FairFixedRef は基準を hint の値に固定。
    private void AddFair(int[]? hint, Options opt)
    {
        if (_w.Fair == 0 && opt.EvenPoints == 0) return;
        var refBoard = opt.FairFixedRef ? hint : null;
        for (var g = 0; g < _p.GroupMembers.Length && g < _p.Bucket.Length; g++)
            foreach (var k in _p.Bucket[g]) AddFairBucket(g, k, refBoard, opt.EvenPoints > 0 && opt.EvenShifts?[k] != false ? opt.EvenPoints : _w.Fair);
    }

    private readonly record struct FairRef(bool Valid, bool Legacy, long M, long Num, long Den);

    private static bool Band(int lo, int hi) => lo != int.MinValue && hi != int.MaxValue;

    /// <summary>盤面 b での基準（FairDevOfBucket と同じ手順を有理数で）。従来方式なら M、達成率なら Num/Den。</summary>
    private FairRef FairRefAt(int g, int k, int[] b)
    {
        var mem = new List<int>(); var cnt = new List<long>();
        foreach (var x in _p.GroupMembers[g])
        {
            long c = 0;
            for (var j = 0; j < T; j++) if (b[x * T + j] == k) c++;
            if (_p.MayPlace(x, k) || c > 0) { mem.Add(x); cnt.Add(c); }
        }
        if (mem.Count < 2) return default;
        var rs = new List<(long Num, long Den, long W2)>();   // 達成率＝Num/Den、重み＝W2/2
        for (var a = 0; a < mem.Count; a++)
        {
            int lo = _p.RangeLo[mem[a]][k], hi = _p.RangeHi[mem[a]][k], t = _p.Apt[mem[a]][k];
            if (Band(lo, hi))
            {
                var e = Math.Max(lo, Math.Min(hi, cnt[a]));
                rs.Add(hi > lo ? (2 * e - lo - hi, (long)hi - lo, (long)hi - lo) : (0, 1, 0));
            }
            else if (t < 0) return new FairRef(true, true, (long)Math.Floor((double)cnt.Sum() / mem.Count + 0.5), 0, 1);
            else rs.Add(t > 0 ? (cnt[a] - t, t, 2L * t) : (0, 1, 0));
        }
        var w2 = rs.Sum(r => r.W2);
        if (w2 <= 0) return default;
        long acc = 0;
        foreach (var r in rs.OrderBy(r => r, Comparer<(long Num, long Den, long W2)>.Create((x, y) => (x.Num * y.Den).CompareTo(y.Num * x.Den))))
        {
            acc += r.W2;
            if (2 * acc >= w2) return new FairRef(true, false, 0, r.Num, r.Den);
        }
        return default;
    }

    private static long Gcd(long a, long b) { while (b != 0) (a, b) = (b, a % b); return a; }

    private void AddFairBucket(int g, int k, int[]? refBoard, long w)
    {
        const long QMax = 50400;   // 刻みの分母の上限（これを超える最小公倍数は刻みの誤差を引く）
        var inn = new List<int>();
        bool maybeAny = false, maybeNoBasis = false, legacy = false, qOver = false;
        long Q = 1;
        foreach (var x in _p.GroupMembers[g])
        {
            int lo = _p.RangeLo[x][k], hi = _p.RangeHi[x][k], t = _p.Apt[x][k];
            var band = Band(lo, hi);
            var basis = band || t >= 0;
            var cst = _cnt[x * K + k].IsConst(out var cn);
            var member = _p.MayPlace(x, k) || (cst && cn > 0);
            if (!member && cst) continue;
            var s2 = band ? (hi > lo ? (long)hi - lo : 0) : t > 0 ? 2L * t : 0;
            if (basis && s2 > 0 && !qOver)
            {
                var l = Q / Gcd(Q, s2) * s2;
                if (l > QMax) qOver = true; else Q = l;
            }
            if (!member) { maybeAny = true; if (!basis) maybeNoBasis = true; continue; }
            inn.Add(x);
            if (!basis) legacy = true;
        }
        if (inn.Count < 2 || (!legacy && maybeNoBasis)) return;
        var rf = refBoard is null ? default : FairRefAt(g, k, refBoard);
        var mx = Cp.NewInt(0, 2L * T * T + 1);
        if (legacy)
        {
            Lin m;
            if (!maybeAny)
            {
                var tot = new Lin();
                foreach (var x in inn) tot.Add(_cnt[x * K + k]);
                long n = inn.Count;
                var mv = Cp.NewInt(0, T);
                Cp.Le(2 * n * mv, 2 * tot + n);
                Cp.Le(2 * tot + n, 2 * n * mv + (2 * n - 1));
                m = mv;
            }
            else if (rf.Valid && rf.Legacy) m = new Lin(rf.M);
            else m = Cp.NewInt(0, T);
            foreach (var x in inn)
            {
                var n = _cnt[x * K + k];
                var d = Cp.NewInt(0, T);
                Cp.Ge(d - n + m, 0);
                Cp.Ge(d + n - m, 0);
                Cp.Ge(mx, (Lin)d);
                _fair.Add(d, w);
            }
            _fair.Add(mx, w);
            return;
        }
        if (qOver) Q = QMax;
        // 偏差を持つ人（幅 > 0）。E＝回数（帯の人は帯へクランプ）、C2＝中心の 2 倍、S2＝幅の 2 倍。幅 0 の人は偏差も重みも 0。
        var ps = new List<(Lin E, long C2, long S2)>();
        foreach (var x in inn)
        {
            int lo = _p.RangeLo[x][k], hi = _p.RangeHi[x][k], t = _p.Apt[x][k];
            var c = _cnt[x * K + k];
            if (Band(lo, hi))
            {
                if (hi <= lo) continue;
                if (c.IsConst(out var cn)) { ps.Add((new Lin(Math.Max(lo, Math.Min(hi, cn))), (long)lo + hi, (long)hi - lo)); continue; }
                var upper = Cp.NewInt(Math.Min(0, lo), Math.Max(T, hi));
                Cp.MinEq(upper, c, new Lin(hi));
                var clamped = Cp.NewInt(lo, hi);
                Cp.MaxEq(clamped, upper, new Lin(lo));
                ps.Add((clamped, (long)lo + hi, (long)hi - lo));
            }
            else if (t > 0) ps.Add((c, 2L * t, 2L * t));
        }
        _fair.Add(mx, w);
        if (ps.Count == 0) return;
        // u＝Q·(2e − C2) − S2·r＝Q·S2·(達成率 − r/Q)。|u|＝2Q×（連続の偏差）。
        Lin U((Lin E, long C2, long S2) q, Lin rr) { var u = new Lin(-Q * q.C2); return u.Add(q.E, 2 * Q).Add(rr, -q.S2); }
        // 母集団が決まり刻みが基準を表せる群は、基準を実際と同じ重み付き中央値に式で決める＝fair が実際と一致。
        var exact = !maybeAny && !qOver && refBoard is null;
        var fixedR = !exact && rf.Valid && !rf.Legacy;
        Lin r;
        if (exact)
        {
            r = Cp.NewInt(-Q, Q * T);
            long w2 = 0;
            var le2 = new Lin(); var lt2 = new Lin();
            var at = new List<BVar>();
            foreach (var q in ps)
            {
                var u = U(q, r);
                BVar le = Cp.NewBool(), lt = Cp.NewBool(), z = Cp.NewBool();
                Cp.Le(u, 0, le.Id); Cp.Ge(u, 1, le.Not);
                Cp.Le(u, -1, lt.Id); Cp.Ge(u, 0, lt.Not);
                Cp.Eq(u, 0, z.Id);
                Cp.Implies(lt.Id, le.Id); Cp.Implies(z.Id, le.Id); Cp.Implies(z.Id, lt.Not);
                w2 += q.S2; le2.Add(le, q.S2); lt2.Add(lt, q.S2); at.Add(z);
            }
            Cp.BoolOr(at);
            Cp.Ge(2 * le2, w2);
            Cp.Le(2 * lt2, w2 - 1);
        }
        else if (fixedR) r = new Lin((long)Math.Round((double)Q * rf.Num / rf.Den, MidpointRounding.AwayFromZero));
        else r = Cp.NewInt(-Q, Q * T);
        foreach (var q in ps)
        {
            // D＝round(|u|/(2Q))（四捨五入）: 2Q·D + Q − 1 ≥ |u|。基準を刻みで表せないときは r が 1/(2Q) ずれる分を引く。
            var off = qOver && !fixedR ? Q + (q.S2 + 1) / 2 : Q - 1;
            var u = U(q, r);
            var D = Cp.NewInt(0, q.S2 * T + 1);
            Cp.Ge(2 * Q * D + u, -off);
            Cp.Ge(2 * Q * D - u, -off);
            Cp.Ge(mx, (Lin)D);
            _fair.Add(D, w);
        }
    }
}
