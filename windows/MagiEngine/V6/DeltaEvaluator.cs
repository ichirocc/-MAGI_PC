using System.Numerics;

namespace MagiEngine.V6;

/// <summary>
/// Faithful port of Kotlin's <c>DeltaEvaluator.kt</c> — incremental (delta) evaluator, the native
/// equivalent of the Web's BIT-DELTA framework.
///
/// Instead of recomputing the whole objective for every candidate (<see cref="Evaluator.FullEval"/>,
/// O(S * T * constraints)), this maintains running per-piece penalty totals plus the aggregates
/// needed to update them, and computes the score change caused by a single cell move
/// (i, j): old shift -&gt; new shift, touching only the windows/columns that can actually change.
///
/// Per-instance mutable state; NOT thread-safe (each SA worker owns one instance).
///
/// The Kotlin original's delta logic was validated against fullEval with a 20,000-move
/// randomized differential test (zero mismatches on both preview and committed score); this
/// port's parity test suite re-validates the same property against the C# <see cref="Evaluator"/>.
/// </summary>
public sealed class DeltaEvaluator
{
    private readonly Problem _p;
    private readonly ObjectiveWeights.SoftSet _w = ObjectiveWeights.Soft();
    private readonly int S, T, K;
    private readonly int[][] _a;

    // aggregates
    private readonly int[][] _cntSS;   // per-staff per-shift count
    private readonly int[][] _cntDay;  // per-shift per-day count
    // [統一weekly/3.345.0] per-staff × per-shift の曜日別カウント（休も1シフト＝特別扱いしない）。
    private readonly int[][][] _wdCnt;
    // 職員×シフトごとの勤務日ビット（bit j＝日 j がそのシフト）。窓の中の回数・並びの一致を PopCount で数える（C1At・C3Row）。T>63 は従来の走査。
    private readonly bool _useBits;
    private readonly long[][] _bits;

    // running penalty pieces
    private long _sc1, _sc2, _sc41, _sc42;
    private long _sc41s, _sc42s;   // [スキルグループ] c41s/c42s（ssk ベース、soft）
    private long _sc3, _hc3n, _sc3m, _sc3mn;
    private long _hpref, _hct;
    // [3.318.0] groupViol（担当できないシフトに就いているセル）。MirrorKeys.Hard は元から4族なのに
    // 評価器側だけ3族（c3n/pref/covU）で、同じ盤面に対しチェッカーと評価器の hard が食い違っていた。
    private long _hGrpV;
    private long _hc3w;    // [3.542.0] 希望の前日に禁止(c3w, HARD)。セル単位＝Δもこの1セルだけ
    private long _hExt;    // [3.653.0] 拡張希望の違反(extWish, HARD)。同じくセル単位
    private long _sApt;    // [統一apt] 適切回数(双方向目標)の running total（SOFT）
    private long _sFair;   // [統一fair] グループ内公平化の running total（SOFT）
    private long _sWeekly; // [統一weekly] 曜日平準化の running total（SOFT）
    // シフトの間隔(gap)の running total（SOFT）。_gapCur[r*S+i]＝規則 r の職員 i の不足日数。手は 1 行だけを動かすので、動くシフトの規則だけ行を数え直す。
    private long _sGap, _dGap;
    private int[] _gapCur = Array.Empty<int>(), _gapPendR = Array.Empty<int>(), _gapPendV = Array.Empty<int>();
    private int _gapPendN;
    // _c1Cur[e*S+i]＝規則 e の職員 i の c1 件数（行全体＝C1Cost）。変更前は表を引き、変更後だけ数える（_gapCur と同じ形）。
    private readonly long[] _c1Cur, _c1PendV;
    private readonly int[] _c1PendE;
    private int _c1PendN;
    // 指定シフト以外の日(freeDay)。_fdCur[r*S+i]＝規則 r の職員 i の不足日数（_gapCur と同じ形）。指定かどうかが変わる手だけ数え直す。
    private long _sFree, _dFree;
    private int[] _fdCur = Array.Empty<int>(), _fdPendR = Array.Empty<int>(), _fdPendV = Array.Empty<int>();
    private int _fdPendN;
    // 全員がそろう日(allHands)。_ahAbs[r*T+j]＝規則 r のグループで日 j に出勤していない人数、_ahOk[_ahWin[r]+w]＝窓 w のそろった日数。
    //   出勤かどうかが変わる手だけ、その日を含む窓の不足を数え直す。
    private long _sAll, _dAll;
    private int[] _ahAbs = Array.Empty<int>(), _ahWin = new int[1], _ahOk = Array.Empty<int>(), _ahPendR = Array.Empty<int>(), _ahPendA = Array.Empty<int>();
    private int _ahPendN;
    private long _scovO;   // [統一a] 過剰被覆(covO)の running total（SOFT）
    private long _covUTot; // [監査#4b] per-cell covU の総和（セル局所Δで維持）

    // stashed deltas from the last preview (applied by Commit())
    private int _lI = -1, _lJ = -1, _lOld = -1, _lNw = -1;
    private long _dC1, _dC2, _dC41, _dC42;
    private long _dC41s, _dC42s;
    private long _dC3, _dC3n, _dC3m, _dC3mn;
    private long _dPref, _dGrpV, _dC3w, _dExt, _dCt, _dApt, _dFair, _dWeekly, _dCovO, _nCovU;

    public DeltaEvaluator(Problem p)
    {
        _p = p;
        S = p.S; T = p.T; K = p.K;

        _cntSS = new int[S][];
        for (int i = 0; i < S; i++) _cntSS[i] = new int[K];
        _cntDay = new int[K][];
        for (int k = 0; k < K; k++) _cntDay[k] = new int[T];
        _wdCnt = new int[S][][];
        for (int i = 0; i < S; i++)
        {
            _wdCnt[i] = new int[K][];
            for (int k = 0; k < K; k++) _wdCnt[i][k] = new int[7];
        }
        _useBits = T <= 63;
        _bits = new long[S][];
        for (int i = 0; i < S; i++) _bits[i] = new long[K];

        _c3Lists = new[] { p.Cons3, p.Cons3n, p.Cons3m, p.Cons3mn };
        _c3Index = new ShiftIndex[4]; _c3Single = new bool[4][]; _c3Reach = new int[4][]; _c3Covers = new int[4][][];
        for (int f = 0; f < 4; f++)
        {
            var l = _c3Lists[f];
            _c3Single[f] = new bool[l.Count];
            _c3Reach[f] = new int[l.Count];
            _c3Covers[f] = new int[l.Count][];
            // 推奨の並び（複数シフト）の件数は、同じシフトで始まる別の並びが完成したかにもよる（C3Run.WantFires）＝その並びのシフトでも引く。
            var refs = new int[l.Count][];
            for (int e = 0; e < l.Count; e++)
            {
                var seq = l[e].Seq;
                _c3Single[f][e] = C3Run.IsSingleShiftSeq(seq);
                var covers = f is 1 or 3 || _c3Single[f][e] || seq.Length == 0 ? Array.Empty<int>() : C3Run.CoverRules(l, seq);
                _c3Covers[f][e] = covers;
                refs[e] = seq.Concat(covers.SelectMany(q => l[q].Seq)).ToArray();
                _c3Reach[f][e] = covers.Select(q => l[q].Seq.Length).Append(seq.Length).Max();
            }
            _c3Index[f] = BuildShiftIndex(l.Count, e => refs[e]);
        }
        _c1Index = BuildShiftIndex(p.Cons1.Count, e => new[] { p.Cons1[e].ShiftIdx });
        _c1Cur = new long[p.Cons1.Count * S];
        _c1PendE = new int[p.Cons1.Count]; _c1PendV = new long[p.Cons1.Count];
        _c3Cached = _useBits && _c3Lists.All(l => l.All(c => c.Seq.All(k => k >= 0 && k < K)));
        for (int f = 0; f < 4; f++)
        {
            int n = _c3Lists[f].Count;
            _c3Cur[f] = new long[_c3Cached ? S * n : 0];
            _c3PendE[f] = new int[n]; _c3PendV[f] = new long[n];
        }
        _fairCur = new long[p.G * K];
        _fairScratch = new ScheduleUtil.FairScratch[p.G];
        for (int g = 0; g < p.G; g++) _fairScratch[g] = new ScheduleUtil.FairScratch(p.GroupMembers[g].Length);

        _a = p.InitialAssignment();
        Rebuild();
    }

    /// <summary>シフト k を参照する規則の添字（ByK）と、規則 e が k を参照するか（Has、e*K+k）。盤面非依存。</summary>
    private sealed class ShiftIndex(int[][] byK, bool[] has)
    {
        public readonly int[][] ByK = byK;
        public readonly bool[] Has = has;
    }
    private ShiftIndex BuildShiftIndex(int n, Func<int, int[]> refs)
    {
        var has = new bool[n * K];
        var lists = new List<int>[K];
        for (int k = 0; k < K; k++) lists[k] = new List<int>();
        for (int e = 0; e < n; e++)
            foreach (int k in refs(e))
                if (k >= 0 && k < K && !has[e * K + k]) { has[e * K + k] = true; lists[k].Add(e); }
        var byK = new int[K][];
        for (int k = 0; k < K; k++) byK[k] = lists[k].ToArray();
        return new ShiftIndex(byK, has);
    }
    // PreviewMove は旧/新シフトを参照する規則だけを測る。参照しない規則は (i,j) の old→nw 書換えで値が変わらない＝差分 0。
    private readonly IReadOnlyList<C3>[] _c3Lists;
    private readonly ShiftIndex[] _c3Index;
    private readonly bool[][] _c3Single;
    private readonly int[][] _c3Reach;   // 規則ごと、同じシフトで始まる並び（自分を含む）の最長
    private readonly int[][][] _c3Covers;   // 規則ごと、同じシフトで始まる並びの添字（C3Run.CoverRules）
    // c3 族 f の規則 e の職員 i の行全体の寄与（生の件数、i*件数+e）。ビット経路でだけ持つ＝変更前を数え直さない。
    //   直前の PreviewMove が測った変更後の値を _c3PendE/_c3PendV に置き、Commit が表へ書く。
    private readonly bool _c3Cached;
    private readonly long[][] _c3Cur = new long[4][], _c3PendV = new long[4][];
    private readonly int[][] _c3PendE = new int[4][];
    private readonly int[] _c3PendN = new int[4];
    private readonly ShiftIndex _c1Index;
    // _fairCur[g*K+k]＝群 g・シフト k の公平化偏差の現在値（Rebuild が全件、Commit が動いた 2 件を更新）。
    private readonly long[] _fairCur;
    private readonly ScheduleUtil.FairScratch[] _fairScratch;
    private long _fairOldAfter, _fairNwAfter;

    /// <summary>
    /// Reset to a fresh assignment and recompute all aggregates / totals.
    ///
    /// [3.410.0/D-01] 旧: 行長・値域を検証せず配列コピーしていたため、S×T に満たない盤面や範囲外
    /// シフト値で添字が飛んだ。正規経路（<see cref="Problem.InitialAssignment"/> /
    /// <c>allowedShiftsForStaff</c> 由来）では起きないが、このメソッドは呼出側から直接届きうる。
    /// **丸めず落とす**: <see cref="Rebuild"/> は <c>_cntSS[i][k]++</c> を無検証で行うので
    /// センチネル -1 を入れても結局そこで飛ぶし、<c>RestIdx</c> へ黙って丸めるのは「静かに意味を変える」
    /// fail-open そのもの。この不変条件（盤面は必ず S×T かつ全セルが [0,K)）は
    /// <see cref="Problem.InitialAssignment"/> が入口で保証しており、破れているなら呼出側のバグ＝
    /// その場で名指しするのが正しい。
    /// </summary>
    public void Reset(int[][] init)
    {
        if (init.Length < S) throw new ArgumentException($"reset: rows {init.Length} < S={S}");
        for (int i = 0; i < S; i++)
        {
            var row = init[i];
            if (row.Length < T) throw new ArgumentException($"reset: row {i} has {row.Length} cells < T={T}");
            for (int j = 0; j < T; j++)
            {
                int k = row[j];
                if (k < 0 || k >= K) throw new ArgumentException($"reset: cell({i},{j})={k} out of [0,{K})");
            }
        }
        // 検証を書き込みの前に終える＝拒否したとき盤面と集計が食い違わない。
        for (int i = 0; i < S; i++) Array.Copy(init[i], _a[i], T);
        Rebuild();
    }

    public int[][] Snapshot()
    {
        var result = new int[S][];
        for (int i = 0; i < S; i++) result[i] = (int[])_a[i].Clone();
        return result;
    }

    /// <summary>Copy the current assignment into a caller-owned buffer (no allocation; hot-loop best capture).</summary>
    public void SnapshotInto(int[][] dst)
    {
        for (int i = 0; i < S; i++) Array.Copy(_a[i], dst[i], T);
    }

    /// <summary>Current shift assigned at (i,j).</summary>
    public int At(int i, int j) => _a[i][j];

    /// <summary>Running per-staff count of shift k (O(1) lookup; backs the findXxx targeted fixers).</summary>
    public int CountForStaff(int i, int k) => _cntSS[i][k];

    /// <summary>Running per-day count of shift k on day j (O(1) lookup; backs findCovOFix).</summary>
    public int CountOnDay(int k, int j) => _cntDay[k][j];

    /// <summary>
    /// [3.371.0/soft全族の完全差分] running per-family の生カウント（<see cref="MirrorKeys.All"/> の
    /// 各キーと一対一・checker の <c>Breakdown[key]</c> と同一単位）を検証専用に公開する。
    ///
    /// <see cref="Score"/>(soft集約) は各フィールドへ重みを乗じて合算するため、総和が一致しても族ごとの
    /// 誤差が相殺されて隠れる余地がある（例: c2 と apt、fair と weekly は同じ重みを持つため、片方+1・
    /// もう片方-1 の誤りは総和では検出できない。重みが異なる族どうしでも整数倍の組合せで
    /// 同じ穴を持つ）。このマップは checker の breakdown と1キーずつ突き合わせる per-family パリティ
    /// 検証のために存在する。low/high だけは <see cref="RangeRaw"/> を参照。
    /// </summary>
    internal IReadOnlyDictionary<string, long> FamilyRaw() => new Dictionary<string, long>(22)
    {
        ["c1"] = _sc1, ["c2"] = _sc2, ["c41"] = _sc41, ["c42"] = _sc42, ["c41s"] = _sc41s, ["c42s"] = _sc42s,
        ["c3"] = _sc3, ["c3n"] = _hc3n, ["c3m"] = _sc3m, ["c3mn"] = _sc3mn,
        ["pref"] = _hpref, ["groupViol"] = _hGrpV, ["c3w"] = _hc3w, ["apt"] = _sApt, ["fair"] = _sFair, ["weekly"] = _sWeekly,
        ["covO"] = _scovO, ["covU"] = _covUTot, ["extWish"] = _hExt, ["gap"] = _sGap, ["freeDay"] = _sFree, ["allHands"] = _sAll,
    };

    /// <summary>
    /// [3.371.0/soft全族の完全差分] <c>_hct</c> は low(重み90)/high(重み25) を**その場で重み適用済み**の
    /// 1つの running total へ合算している（<see cref="RangeViol"/> 参照）。checker の
    /// <c>Breakdown["low"]</c>/<c>Breakdown["high"]</c> は生カウント(UNweighted)なので、単体では直接
    /// 比較できない。検証は <c>Breakdown["low"]*90 + Breakdown["high"]*25 == RangeWeighted()</c> の
    /// 形で行う。
    /// </summary>
    internal long RangeWeighted() => _hct;

    /// <summary>
    /// [3.372.0/レビュー修正] low/high を**別々の生 amount** で返す（検証専用・O(S×K) のフル再計算）。
    /// <see cref="RangeWeighted"/> だけだと「90a+45b」が単射でない（low=1,high=0 と low=0,high=2 が
    /// どちらも90）ため、「low を1件見落として high を2件過剰に数える」型の取り違えを検出できない。
    ///
    /// ホットパスの <see cref="RangeViol"/> は重み適用済みの1本(<c>_hct</c>)で持つ設計（性能上の
    /// 意図的な選択）なので、ここは同じ述語を書き下したフル再計算にしてある。両者のドリフトは、
    /// テストが <c>RangeRaw().Low*90 + RangeRaw().High*45 == RangeWeighted()</c> を毎手つき合わせる
    /// ことで検出する（左辺=フル再計算・右辺=差分維持なので、この等式は同時に増分整合性の検査にもなる）。
    /// </summary>
    internal (long Low, long High) RangeRaw()
    {
        long lowAmt = 0, highAmt = 0;
        for (int i = 0; i < S; i++)
        {
            for (int k = 0; k < K; k++)
            {
                int n = _cntSS[i][k];
                int lo = _p.RangeLo[i][k], hi = _p.RangeHi[i][k];
                if (lo != int.MinValue && lo != 0 && n < lo && _p.CanDo(i, k)) lowAmt += lo - n;
                if (hi != int.MaxValue && n > hi) highAmt += n - hi;
            }
        }
        return (lowAmt, highAmt);
    }

    /// <summary>正式比較（必須件数→重み付き→総数）と同じ辞書式の鍵（Kotlin <c>reportKey</c>）。[0]＝必須件数、[1]＝重み付き（SOFT＋必須の重み）、
    /// [2]＝総数。玉突き連鎖の最良の保持に使う。</summary>
    internal long[] ReportKey()
    {
        var s = Score();
        var hard = s / Evaluator.SCORE_HARD_UNIT;
        // FamilyRaw() と同じ値を辞書を作らずに読む（手の採否ごとに呼ばれる。整数×整数の重みなので足す順で値は変わらない）。
        double hardW = _hGrpV * ObjectiveWeights.Of("groupViol") + _hc3n * ObjectiveWeights.Of("c3n") + _covUTot * ObjectiveWeights.Of("covU")
            + _hpref * ObjectiveWeights.Of("pref") + _hc3w * ObjectiveWeights.Of("c3w") + _hExt * ObjectiveWeights.Of("extWish");
        var (lo, hi) = RangeRaw();
        long rawSum = _sc1 + _sc2 + _sc41 + _sc42 + _sc41s + _sc42s + _sc3 + _hc3n + _sc3m + _sc3mn + _hpref + _hGrpV + _hc3w + _sApt + _sFair + _sWeekly
            + _scovO + _covUTot + _hExt + _sGap + _sFree + _sAll;
        return new[] { hard, (s - hard * Evaluator.SCORE_HARD_UNIT) + (long)hardW, rawSum + lo + hi };
    }

    /// <summary>[<see cref="ReportKey"/>] の辞書式比較。</summary>
    internal static int CompareReportKey(long[] a, long[] b)
    {
        for (var x = 0; x < 3; x++) { var c = a[x].CompareTo(b[x]); if (c != 0) return c; }
        return 0;
    }

    /// <summary>Fused previewMove + commit for a single cell. Returns the new total score.</summary>
    public long Apply(int i, int j, int nw)
    {
        PreviewMove(i, j, nw);
        Commit(i, j, nw);
        return Score();
    }

    public long Score() => ScoreFrom(_covUTot);

    private long ScoreFrom(long cu)
    {
        long h1 = _hc3n + cu + _hpref + _hGrpV + _hc3w + _hExt;
        // [統一a/b] range(_hct, 重み付き) と covO(_scovO) を SOFT に含める。
        // [統一c] c3/c3m/c3mn に checker 重み(15/10/90)を適用（_sc3等は #fire/run-deficit の生カウント）。
        // [統一c1] c1 にも checker 重み(50)を適用（_sc1 は #fire 生カウント、canDoガード済）。
        // [統一apt/fair/weekly] _sApt(適切回数) _sFair(群内公平化) _sWeekly(曜日平準化) を SOFT に含める。
        // [3.522.0/HF77明示数値指示・全面見直し] 重み表全面改定（経緯は Android docs/history/3.4xx.md）。
        long soft = WeightedSoft(_sc1, _sc2, _sc41, _sc42, _sc41s, _sc42s, _sc3, _sc3m, _sc3mn, _hct, _sApt, _sFair, _sWeekly, _scovO, _sGap, _sFree, _sAll);
        // `Evaluator.FullEval` と同じ契約: soft が桁を超えると HARD へ繰り上がり、必須の数を取り違える（黙って誤った値を返さない）。
        if (soft < 0 || soft >= Evaluator.SCORE_HARD_UNIT)
            throw new InvalidOperationException($"soft={soft} が辞書式パックの桁({Evaluator.SCORE_HARD_UNIT})を超えました。回数の設定か重みを見直してください");
        return h1 * Evaluator.SCORE_HARD_UNIT + soft;
    }

    /// <summary>SOFT の重み付き和。線形なので合計にも差分にも同じ式を使う（ScoreFrom と PreviewMove の単一ソース）。</summary>
    private long WeightedSoft(
        long c1, long c2, long c41, long c42, long c41s, long c42s, long c3, long c3m, long c3mn,
        long ct, long apt, long fair, long weekly, long covO, long gap, long freeDay, long allHands)
        => c1 * _w.C1 + c2 * _w.C2 + c41 * _w.C41 + c42 * _w.C42 + c41s * _w.C41s + c42s * _w.C42s + c3 * _w.C3 + c3m * _w.C3m + c3mn * _w.C3mn
           + ct + apt * _w.Apt + fair * _w.Fair + weekly * _w.Weekly + covO * _w.CovO + gap * _w.Gap + freeDay * _w.FreeDay + allHands * _w.AllHands;

    /// <summary>Preview the score after moving (i,j) -&gt; nw, stashing deltas for <see cref="Commit"/>. No mutation of totals.</summary>
    internal long PreviewMove(int i, int j, int nw)
    {
        // [3.410.0/D-02] 旧: nw を無検証で cntDay[nw][j] 等の添字に使っており、範囲外で即座に
        // 添字例外になった。正規の探索オペレータは allowedShiftsForStaff から選ぶので到達しないが、
        // Reset は過去の a[i][j] を戻すため、盤面の不変条件（Reset の検証）と対で保っておく必要がある。
        if (nw < 0 || nw >= K) throw new ArgumentException($"previewMove: nw={nw} out of [0,{K})");
        int old = _a[i][j];
        _lI = i; _lJ = j; _lOld = old; _lNw = nw;
        if (nw == old)
        {
            _dC1 = 0; _dC2 = 0; _dC41 = 0; _dC42 = 0; _dC41s = 0; _dC42s = 0; _dC3 = 0; _dC3n = 0; _dC3m = 0; _dC3mn = 0;
            _dPref = 0; _dGrpV = 0; _dC3w = 0; _dExt = 0; _dCt = 0; _dApt = 0; _dFair = 0; _dWeekly = 0; _dCovO = 0; _nCovU = _covUTot;
            _dGap = 0; _gapPendN = 0; _c1PendN = 0; _dFree = 0; _fdPendN = 0; _dAll = 0; _ahPendN = 0;
            return Score();
        }

        // windowed families (c1, c3 family): before/after via temporary swap
        long bC1 = C1Before(i, old, nw);
        long bC3 = C3Before(i, j, 0, old, nw);
        long bC3n = C3Before(i, j, 1, old, nw);
        long bC3m = C3Before(i, j, 2, old, nw);
        long bC3mn = C3Before(i, j, 3, old, nw);
        // [外部レビュー検証/例外安全性] a[i][j] を一時的に nw へ書き換えて after 側を測るこの窓は、
        // C1After/C3After が現行の不変条件下では例外を投げない（境界は min/max で常にクランプ済み）ため
        // 実害は未確認だが、将来の変更で throw する経路が増えても「復元されないまま盤面が壊れる」という
        // 最悪の失敗モード（クラッシュではなく以降の全差分計算が静かに狂う）を構造的に防ぐため
        // try/finally で復元を保証する。
        SetCell(i, j, nw);
        long aC1 = 0, aC3 = 0, aC3n = 0, aC3m = 0, aC3mn = 0;
        _dGap = 0; _gapPendN = 0; _dFree = 0; _fdPendN = 0; _dAll = 0; _ahPendN = 0;
        try
        {
            aC1 = C1After(i, old, nw);
            aC3 = C3After(i, j, 0, old, nw);
            aC3n = C3After(i, j, 1, old, nw);
            aC3m = C3After(i, j, 2, old, nw);
            aC3mn = C3After(i, j, 3, old, nw);
            for (int r = 0; r < _p.ConsGap.Count; r++)
            {
                var c = _p.ConsGap[r];
                if ((c.ShiftIdx != old && c.ShiftIdx != nw) || !_p.C1Applies(i, c.ShiftIdx)) continue;
                int v = GapRule.Deficit(_a[i], c.ShiftIdx, c.Days);
                _dGap += v - _gapCur[r * S + i];
                _gapPendR[_gapPendN] = r; _gapPendV[_gapPendN] = v; _gapPendN++;
            }
            for (int r = 0; r < _p.ConsFreeDay.Count; r++)
            {
                var c = _p.ConsFreeDay[r];
                if (_p.Sgrp[i] != c.GroupIdx || FreeBanned(c, old) == FreeBanned(c, nw)) continue;
                int v = FreeDayRule.Deficit(_a[i], c);
                _dFree += v - _fdCur[r * S + i];
                _fdPendR[_fdPendN] = r; _fdPendV[_fdPendN] = v; _fdPendN++;
            }
            for (int r = 0; r < _p.ConsAllHands.Count; r++)
            {
                var c = _p.ConsAllHands[r];
                if (_p.Sgrp[i] != c.GroupIdx) continue;
                bool now = AllHandsRule.Present(nw, c);
                if (AllHandsRule.Present(old, c) == now) continue;
                int ab = _ahAbs[r * T + j], nb = now ? ab - 1 : ab + 1;
                if ((ab == 0) != (nb == 0)) _dAll += AllHandsWinDelta(r, j, nb == 0 ? 1 : -1);
                _ahPendR[_ahPendN] = r; _ahPendA[_ahPendN] = nb; _ahPendN++;
            }
        }
        finally
        {
            SetCell(i, j, old);
        }
        _dC1 = aC1 - bC1; _dC3 = aC3 - bC3; _dC3n = aC3n - bC3n; _dC3m = aC3m - bC3m; _dC3mn = aC3mn - bC3mn;

        // c2 (per-staff total) for shifts old / nw
        long d2 = 0;
        // [監査#5] 担当不可は対象外（全量/集計/差分の3箇所で同一条件に統一し再乖離を防ぐ）。
        // in-bucket不変量下では old/nw は常に担当可のため実質no-op（差分恒等性は保たれる）。
        foreach (var c in _p.Cons2)
        {
            if (!_p.CanDo(i, c.ShiftIdx)) continue;
            if (_p.QuantitativeRangeEval)
            {
                if (c.ShiftIdx == old)
                    d2 += Evaluator.C2Amount(_cntSS[i][old] - 1, c.Count) - Evaluator.C2Amount(_cntSS[i][old], c.Count);
                else if (c.ShiftIdx == nw)
                    d2 += Evaluator.C2Amount(_cntSS[i][nw] + 1, c.Count) - Evaluator.C2Amount(_cntSS[i][nw], c.Count);
            }
            else
            {
                if (c.ShiftIdx == old)
                    d2 += Viol01(_cntSS[i][old] - 1 < c.Count) - Viol01(_cntSS[i][old] < c.Count);
                else if (c.ShiftIdx == nw)
                    d2 += Viol01(_cntSS[i][nw] + 1 < c.Count) - Viol01(_cntSS[i][nw] < c.Count);
            }
        }
        _dC2 = d2;

        // ct (LimMin/LimMax) for shifts old / nw
        _dCt = (RangeViol(i, old, _cntSS[i][old] - 1) - RangeViol(i, old, _cntSS[i][old]))
             + (RangeViol(i, nw, _cntSS[i][nw] + 1) - RangeViol(i, nw, _cntSS[i][nw]));

        // [統一apt] 適切回数(双方向目標) for shifts old / nw — staff i の old/nw 列のみ変化（range と同形）。
        _dApt = (AptViol(i, old, _cntSS[i][old] - 1) - AptViol(i, old, _cntSS[i][old]))
              + (AptViol(i, nw, _cntSS[i][nw] + 1) - AptViol(i, nw, _cntSS[i][nw]));

        // [統一fair] グループ内公平化 — staff i の群 gI の old/nw 列のみ偏差が動く（本人 ±1 で平均も動くので群内再計算）。
        int gI = _p.Sgrp[i];
        _dFair = 0L;
        _fairOldAfter = _fairCur[gI * K + old]; _fairNwAfter = _fairCur[gI * K + nw];
        if (_p.CanDo(i, old)) { _fairOldAfter = FairDevAt(gI, old, i, -1); _dFair += _fairOldAfter - _fairCur[gI * K + old]; }
        if (_p.CanDo(i, nw)) { _fairNwAfter = FairDevAt(gI, nw, i, +1); _dFair += _fairNwAfter - _fairCur[gI * K + nw]; }

        // [統一weekly/3.345.0] 曜日平準化 — シフト別なので old と nw の2バケットだけが動く（old==nw は不変）。
        // 範囲外セントネル(-1等)はそのバケットを持たないので、範囲ガードで片側だけ動かす。
        // [3.445.0続/L-04経由で発見] ここも C1After/C3After の a[i][j] 窓と同型の一時書換え→測定→復元
        // パターンで、復元前に例外が飛ぶと _wdCnt が恒久的にずれる。WeeklyDevOfBucket は現行不変条件下で
        // 例外を投げない純関数（配列を添字なしで走査するのみ・0除算は 7.0 固定なので発生しない）ため
        // 実害は未確認だが、PreviewMove 冒頭の a[i][j] と同じ理由で try/finally を掛け、将来の変更でも
        // 構造的に安全にする。
        _dWeekly = 0L;
        int wdIdx = (_p.Dow0 + j) % 7;
        if (old != nw)
        {
            long accW = 0L;
            if (old >= 0 && old < K)
            {
                var b = _wdCnt[i][old];
                long before = ScheduleUtil.WeeklyDevOfBucket(b);
                b[wdIdx]--;
                try { accW += ScheduleUtil.WeeklyDevOfBucket(b) - before; }
                finally { b[wdIdx]++; }
            }
            if (nw >= 0 && nw < K)
            {
                var b = _wdCnt[i][nw];
                long before = ScheduleUtil.WeeklyDevOfBucket(b);
                b[wdIdx]++;
                try { accW += ScheduleUtil.WeeklyDevOfBucket(b) - before; }
                finally { b[wdIdx]--; }
            }
            _dWeekly = accW;
        }

        // pref (this cell only)
        int w = _p.Wish[i][j];
        // [監査#11②] 実現可能な希望のみ pref 計上（不可能希望は全量/集計/差分で対称除外）。
        bool wOk = w >= 0 && _p.CanDo(i, w);
        _dPref = (wOk && nw != w ? 1L : 0L) - (wOk && old != w ? 1L : 0L);

        // [3.318.0] groupViol（担当できないシフト）はセル単位なので差分もこの1セルだけ。
        // 範囲外セントネル(-1)は canDo の対象外＝0 として扱う（Evaluator/checker と同じ範囲ガード）。
        _dGrpV = ((nw >= 0 && nw < K && !_p.CanDo(i, nw)) ? 1L : 0L)
               - ((old >= 0 && old < K && !_p.CanDo(i, old)) ? 1L : 0L);

        // [3.542.0] 希望の前日に禁止(c3w)もセル単位なので差分もこの1セルだけ。
        _dC3w = (_p.C3wBanned(i, j, nw) ? 1L : 0L) - (_p.C3wBanned(i, j, old) ? 1L : 0L);
        _dExt = (_p.ExtWishBanned(i, j, nw) ? 1L : 0L) - (_p.ExtWishBanned(i, j, old) ? 1L : 0L);

        // c41 (group/day range) on day j — only constraints touching this staff's group & shifts
        int gi = _p.Sgrp[i];
        long d41 = 0;
        foreach (var c in _p.Cons41)
        {
            if (c.GroupIdx != gi || (c.ShiftIdx != old && c.ShiftIdx != nw)) continue;
            int z = 0;
            for (int ii = 0; ii < S; ii++) if (_p.Sgrp[ii] == c.GroupIdx && _a[ii][j] == c.ShiftIdx) z++;
            int za = z + (c.ShiftIdx == nw ? 1 : 0) - (c.ShiftIdx == old ? 1 : 0);
            d41 += _p.QuantitativeRangeEval
                ? Evaluator.RangeDistance(za, c.L, c.U) - Evaluator.RangeDistance(z, c.L, c.U)
                : Viol01(za < c.L || c.U < za) - Viol01(z < c.L || c.U < z);
        }
        _dC41 = d41;

        // c42 (group pair) on day j — skip constraints the move cannot change (mirrors c41's guard).
        long d42 = 0;
        foreach (var c in _p.Cons42)
        {
            bool touch1 = c.G1 == gi && (c.S1 == old || c.S1 == nw);
            bool touch2 = c.G2 == gi && (c.S2 == old || c.S2 == nw);
            if (!touch1 && !touch2) continue; // n1a==n1 && n2a==n2 -> delta 0
            int n1 = 0, n2 = 0;
            for (int ii = 0; ii < S; ii++)
            {
                if (_p.Sgrp[ii] == c.G1 && _a[ii][j] == c.S1) n1++;
                if (_p.Sgrp[ii] == c.G2 && _a[ii][j] == c.S2) n2++;
            }
            int n1a = n1 + (c.G1 == gi && c.S1 == nw ? 1 : 0) - (c.G1 == gi && c.S1 == old ? 1 : 0);
            int n2a = n2 + (c.G2 == gi && c.S2 == nw ? 1 : 0) - (c.G2 == gi && c.S2 == old ? 1 : 0);
            bool same = c.G1 == c.G2 && c.S1 == c.S2;
            d42 += Evaluator.C42PairCount(same, n1a, n2a) - Evaluator.C42PairCount(same, n1, n2);
        }
        _dC42 = d42;

        // c41s (skill group/day range) on day j — same shape as c41 but indexed by ssk
        int gis = _p.Ssk[i];
        long d41s = 0;
        foreach (var c in _p.Cons41s)
        {
            if (c.GroupIdx != gis || (c.ShiftIdx != old && c.ShiftIdx != nw)) continue;
            int z = 0;
            for (int ii = 0; ii < S; ii++) if (_p.Ssk[ii] == c.GroupIdx && _a[ii][j] == c.ShiftIdx) z++;
            int za = z + (c.ShiftIdx == nw ? 1 : 0) - (c.ShiftIdx == old ? 1 : 0);
            d41s += _p.QuantitativeRangeEval
                ? Evaluator.RangeDistance(za, c.L, c.U) - Evaluator.RangeDistance(z, c.L, c.U)
                : Viol01(za < c.L || c.U < za) - Viol01(z < c.L || c.U < z);
        }
        _dC41s = d41s;

        // c42s (skill group pair) on day j — same shape as c42 but indexed by ssk
        long d42s = 0;
        foreach (var c in _p.Cons42s)
        {
            bool touch1 = c.G1 == gis && (c.S1 == old || c.S1 == nw);
            bool touch2 = c.G2 == gis && (c.S2 == old || c.S2 == nw);
            if (!touch1 && !touch2) continue;
            int n1 = 0, n2 = 0;
            for (int ii = 0; ii < S; ii++)
            {
                if (_p.Ssk[ii] == c.G1 && _a[ii][j] == c.S1) n1++;
                if (_p.Ssk[ii] == c.G2 && _a[ii][j] == c.S2) n2++;
            }
            int n1a = n1 + (c.G1 == gis && c.S1 == nw ? 1 : 0) - (c.G1 == gis && c.S1 == old ? 1 : 0);
            int n2a = n2 + (c.G2 == gis && c.S2 == nw ? 1 : 0) - (c.G2 == gis && c.S2 == old ? 1 : 0);
            bool same = c.G1 == c.G2 && c.S1 == c.S2;
            d42s += Evaluator.C42PairCount(same, n1a, n2a) - Evaluator.C42PairCount(same, n1, n2);
        }
        _dC42s = d42s;

        // [監査#4b] covU/covO 差分はセル局所（影響は (old,j)/(nw,j) の2セルのみ）。共有ヘルパで全量と同式。
        int co = _cntDay[old][j];
        int cn = _cntDay[nw][j];
        long dCovU = (_p.CovUCell(old, j, co - 1) - _p.CovUCell(old, j, co))
                   + (_p.CovUCell(nw, j, cn + 1) - _p.CovUCell(nw, j, cn));
        _nCovU = _covUTot + dCovU;
        _dCovO = (_p.CovOCell(old, j, co - 1) - _p.CovOCell(old, j, co))
               + (_p.CovOCell(nw, j, cn + 1) - _p.CovOCell(nw, j, cn));

        // [統一b] dCt(range) は SOFT へ移動（hard から除外）。
        long dHard = _dC3n + (_nCovU - _covUTot) + _dPref + _dGrpV + _dC3w + _dExt;
        long dSoft = WeightedSoft(_dC1, _dC2, _dC41, _dC42, _dC41s, _dC42s, _dC3, _dC3m, _dC3mn, _dCt, _dApt, _dFair, _dWeekly, _dCovO, _dGap, _dFree, _dAll);
        return Score() + dHard * Evaluator.SCORE_HARD_UNIT + dSoft;
    }

    /// <summary>
    /// Apply the stashed move from the last <see cref="PreviewMove"/>(i,j,nw). Internal —
    /// external callers use <see cref="Apply"/>.
    ///
    /// [C#移植上の判断] Kotlin の <c>require(...)</c> は常に <c>IllegalArgumentException</c> を
    /// 投げるが、この2つの検査はどちらも「(i,j,nw) という引数自体」の妥当性ではなく「直前の
    /// PreviewMove 呼出との整合」というプロトコル/内部状態の不変条件を確認している。C# の慣例に
    /// 合わせ <see cref="InvalidOperationException"/> とする（条件・メッセージは Kotlin と同一。
    /// この例外は型でキャッチされることを想定しないプログラミングエラー検出用のため、型の違いに
    /// よる挙動差は無い）。
    /// </summary>
    private void Commit(int i, int j, int nw)
    {
        if (!(_lI >= 0 && i == _lI && j == _lJ && nw == _lNw))
            throw new InvalidOperationException("commit must match last preview");
        if (_a[i][j] != _lOld)
            throw new InvalidOperationException("state changed after preview");
        int old = _lOld;
        try
        {
            if (nw == old) return;
            SetCell(i, j, nw);
            _cntSS[i][old]--; _cntSS[i][nw]++;
            _cntDay[old][j]--; _cntDay[nw][j]++;
            // [統一weekly/3.345.0] シフト別バケットを更新（PreviewMove の _dWeekly と同ステップ）。
            // 範囲ガードは preview と対称（範囲外セントネルでも _wdCnt が乖離しない）。
            if (old != nw)
            {
                int wIdx = (_p.Dow0 + j) % 7;
                if (old >= 0 && old < K) _wdCnt[i][old][wIdx]--;
                if (nw >= 0 && nw < K) _wdCnt[i][nw][wIdx]++;
            }
            _fairCur[_p.Sgrp[i] * K + old] = _fairOldAfter; _fairCur[_p.Sgrp[i] * K + nw] = _fairNwAfter;
            if (_c3Cached)
                for (int f = 0; f < 4; f++)
                {
                    int n = _c3Lists[f].Count;
                    for (int t = 0; t < _c3PendN[f]; t++) _c3Cur[f][i * n + _c3PendE[f][t]] = _c3PendV[f][t];
                }
            for (int t = 0; t < _c1PendN; t++) _c1Cur[_c1PendE[t] * S + i] = _c1PendV[t];
            _sc1 += _dC1; _sc2 += _dC2; _sc41 += _dC41; _sc42 += _dC42; _sc41s += _dC41s; _sc42s += _dC42s;
            _sc3 += _dC3; _hc3n += _dC3n; _sc3m += _dC3m; _sc3mn += _dC3mn;
            _hpref += _dPref; _hGrpV += _dGrpV; _hc3w += _dC3w; _hExt += _dExt; _hct += _dCt; _sApt += _dApt; _sFair += _dFair; _sWeekly += _dWeekly; _scovO += _dCovO;
            for (int t = 0; t < _gapPendN; t++) _gapCur[_gapPendR[t] * S + i] = _gapPendV[t];
            _sGap += _dGap;
            for (int t = 0; t < _fdPendN; t++) _fdCur[_fdPendR[t] * S + i] = _fdPendV[t];
            _sFree += _dFree;
            for (int t = 0; t < _ahPendN; t++)
            {
                int r = _ahPendR[t], nb = _ahPendA[t], ab = _ahAbs[r * T + j];
                _ahAbs[r * T + j] = nb;
                if ((ab == 0) != (nb == 0)) AllHandsShift(r, j, nb == 0 ? 1 : -1);
            }
            _sAll += _dAll;
            _covUTot = _nCovU;
        }
        finally
        {
            // invalidate the stash so a stray double-commit cannot corrupt aggregates
            _lI = -1; _lJ = -1; _lOld = -1; _lNw = -1;
        }
    }

    // ---- aggregate / total rebuild --------------------------------------------

    private void SetCell(int i, int j, int k)
    {
        int old = _a[i][j];
        _a[i][j] = k;
        if (!_useBits) return;
        _bits[i][old] &= ~(1L << j);
        _bits[i][k] |= 1L << j;
    }

    private void Rebuild()
    {
        if (_useBits)
            for (int i = 0; i < S; i++)
            {
                Array.Clear(_bits[i]);
                for (int j = 0; j < T; j++) _bits[i][_a[i][j]] |= 1L << j;
            }
        for (int i = 0; i < S; i++) Array.Clear(_cntSS[i]);
        for (int k = 0; k < K; k++) Array.Clear(_cntDay[k]);
        for (int i = 0; i < S; i++) for (int k = 0; k < K; k++) Array.Clear(_wdCnt[i][k]);
        for (int i = 0; i < S; i++)
        {
            for (int j = 0; j < T; j++)
            {
                int k = _a[i][j];
                _cntSS[i][k]++; _cntDay[k][j]++;
                if (k >= 0 && k < K) _wdCnt[i][k][(_p.Dow0 + j) % 7]++;
            }
        }

        _sc1 = C1All(); _sc2 = C2All(); _sc41 = C41All(); _sc42 = C42All(); _sc41s = C41sAll(); _sc42s = C42sAll();
        if (_c3Cached)
            for (int f = 0; f < 4; f++)
            {
                int n = _c3Lists[f].Count;
                for (int i = 0; i < S; i++) for (int e = 0; e < n; e++) _c3Cur[f][i * n + e] = C3Row(i, f, e);
            }
        _sc3 = C3All(_p.Cons3, false); _hc3n = C3All(_p.Cons3n, true);
        _sc3m = C3All(_p.Cons3m, false); _sc3mn = C3All(_p.Cons3mn, true);
        _hpref = PrefAll(); _hGrpV = GroupViolAll(); _hc3w = C3wAll(); _hExt = ExtWishAll(); _hct = CtAll(); _sApt = AptAll(); _sFair = FairAll(); _sWeekly = WeeklyAll(); _scovO = CovOAll();
        _covUTot = CovUAll();
        int nGap = _p.ConsGap.Count;
        if (_gapCur.Length != nGap * S) { _gapCur = new int[nGap * S]; _gapPendR = new int[nGap]; _gapPendV = new int[nGap]; }
        _sGap = 0;
        for (int r = 0; r < nGap; r++)
        {
            var c = _p.ConsGap[r];
            for (int i = 0; i < S; i++)
            {
                int v = _p.C1Applies(i, c.ShiftIdx) ? GapRule.Deficit(_a[i], c.ShiftIdx, c.Days) : 0;
                _gapCur[r * S + i] = v; _sGap += v;
            }
        }
        int nFd = _p.ConsFreeDay.Count;
        if (_fdCur.Length != nFd * S) { _fdCur = new int[nFd * S]; _fdPendR = new int[nFd]; _fdPendV = new int[nFd]; }
        _sFree = 0;
        for (int r = 0; r < nFd; r++)
        {
            var c = _p.ConsFreeDay[r];
            for (int i = 0; i < S; i++)
            {
                int v = _p.Sgrp[i] == c.GroupIdx ? FreeDayRule.Deficit(_a[i], c) : 0;
                _fdCur[r * S + i] = v; _sFree += v;
            }
        }
        int nAh = _p.ConsAllHands.Count;
        if (_ahWin.Length != nAh + 1)
        {
            _ahWin = new int[nAh + 1];
            for (int r = 0; r < nAh; r++) _ahWin[r + 1] = _ahWin[r] + _p.ConsAllHands[r].Wins.Length / 3;
            _ahAbs = new int[nAh * T]; _ahOk = new int[_ahWin[nAh]]; _ahPendR = new int[nAh]; _ahPendA = new int[nAh];
        }
        _sAll = 0;
        for (int r = 0; r < nAh; r++)
        {
            var c = _p.ConsAllHands[r];
            var m = _p.GroupMembers[c.GroupIdx];
            for (int j = 0; j < T; j++)
            {
                int n = 0;
                foreach (var i in m) if (!AllHandsRule.Present(_a[i][j], c)) n++;
                _ahAbs[r * T + j] = n;
            }
            var w = c.Wins;
            for (int t = 0, wi = _ahWin[r]; t < w.Length; t += 3, wi++)
            {
                int ok = 0;
                for (int j = w[t]; j <= w[t + 1]; j++) if (_ahAbs[r * T + j] == 0) ok++;
                _ahOk[wi] = ok;
                if (ok < w[t + 2]) _sAll += w[t + 2] - ok;
            }
        }
    }

    private static bool FreeBanned(FreeDay c, int x) => x >= 0 && x < c.Banned.Length && c.Banned[x];

    /// <summary>規則 r の日 j がそろった／崩れた（s＝+1／-1）ときの不足日数の変化（読むだけ）。</summary>
    private long AllHandsWinDelta(int r, int j, int s)
    {
        var w = _p.ConsAllHands[r].Wins;
        long d = 0;
        for (int t = 0, wi = _ahWin[r]; t < w.Length; t += 3, wi++)
        {
            if (j < w[t] || j > w[t + 1]) continue;
            int need = w[t + 2], ok = _ahOk[wi];
            d += Math.Max(0, need - (ok + s)) - Math.Max(0, need - ok);
        }
        return d;
    }

    private void AllHandsShift(int r, int j, int s)
    {
        var w = _p.ConsAllHands[r].Wins;
        for (int t = 0, wi = _ahWin[r]; t < w.Length; t += 3, wi++) if (j >= w[t] && j <= w[t + 1]) _ahOk[wi] += s;
    }

    // ---- helpers ---------------------------------------------------------------

    private static long Viol01(bool b) => b ? 1L : 0L;

    private long RangeViol(int i, int k, int n)
    {
        // [統一b] UnifiedViolationChecker と同分類(SOFT)・同重み: low(lo!=0, canDo必須)=amount×120 / high=amount×25。[3.522.0] low 90→120。
        int lo = _p.RangeLo[i][k], hi = _p.RangeHi[i][k];
        long v = 0L;
        if (lo != int.MinValue && lo != 0 && n < lo && _p.CanDo(i, k)) v += (long)(lo - n) * _w.Low;
        if (hi != int.MaxValue && n > hi) v += (long)(n - hi) * _w.High;
        return v;
    }

    /// <summary>[統一a] 1セル(shift k, 日 j)の過剰被覆量。上限 hi=(use2&amp;&amp;need2>=0?need2:need1)。checker covO と同一。</summary>
    private long CovOAll()
    {
        long s = 0L;
        for (int k = 0; k < K; k++) for (int j = 0; j < T; j++) s += _p.CovOCell(k, j, _cntDay[k][j]);
        return s;
    }

    /// <summary>変更前の c1（old か nw を数える規則）＝表の値の和。</summary>
    private long C1Before(int i, int old, int nw)
    {
        long tot = 0L;
        var ix = _c1Index;
        foreach (int e in ix.ByK[old]) tot += _c1Cur[e * S + i];
        foreach (int e in ix.ByK[nw]) if (!ix.Has[e * K + old]) tot += _c1Cur[e * S + i];
        return tot;
    }

    /// <summary>変更後の c1（盤面は一時的に書き換え済み）。規則ごとの値は Commit で表へ移す。</summary>
    private long C1After(int i, int old, int nw)
    {
        long tot = 0L;
        _c1PendN = 0;
        var ix = _c1Index;
        foreach (int e in ix.ByK[old]) tot += C1Pend(i, e);
        foreach (int e in ix.ByK[nw]) if (!ix.Has[e * K + old]) tot += C1Pend(i, e);
        return tot;
    }

    private long C1Pend(int i, int e)
    {
        long v = C1At(i, _p.Cons1[e]);
        _c1PendE[_c1PendN] = e; _c1PendV[_c1PendN] = v; _c1PendN++;
        return v;
    }

    private long C1At(int i, C1 c)
    {
        if (!_p.C1Applies(i, c.ShiftIdx)) return 0L; // [統一] 担当不可は対象外(チェッカーと一致)
        // まとまりの 2 乗は日 j の外へつながるので、行全体の値（C1Cost）。前後の差が Δ になる。
        if (c.Day1 <= 0 || c.Day1 > T) return 0L;
        if (!_useBits || c.ShiftIdx < 0 || c.ShiftIdx >= K) return C1Cost.RowCost(_a[i], c.ShiftIdx, c.Day1, c.Day2);
        ulong row = (ulong)_bits[i][c.ShiftIdx], win = (1UL << c.Day1) - 1;
        long run = 0L, tot = 0L;
        for (int js = 0; js <= T - c.Day1; js++)
        {
            int deficit = c.Day2 - BitOperations.PopCount((row >> js) & win);
            if (deficit > 0) run += deficit; else { tot += run * run; run = 0L; }
        }
        return tot + run * run;
    }

    /// <summary>変更前の c3 族 <paramref name="f"/> の寄与（old か nw を参照する規則）。表があれば行全体の値の和、無ければ窓の寄与。</summary>
    private long C3Before(int i, int j, int f, int old, int nw)
    {
        if (!_c3Cached) return C3Local(i, j, f, old, nw);
        var ix = _c3Index[f];
        var cur = _c3Cur[f];
        int at = i * _c3Lists[f].Count;
        long sub = 0L;
        foreach (int e in ix.ByK[old]) sub += cur[at + e];
        foreach (int e in ix.ByK[nw]) if (!ix.Has[e * K + old]) sub += cur[at + e];
        return sub;
    }

    /// <summary>変更後（セルを書き換えた状態）の寄与。表があれば行全体を測り、Commit 用に _c3PendE/_c3PendV へ置く。</summary>
    private long C3After(int i, int j, int f, int old, int nw)
    {
        if (!_c3Cached) return C3Local(i, j, f, old, nw);
        var ix = _c3Index[f];
        var pe = _c3PendE[f];
        var pv = _c3PendV[f];
        long sub = 0L;
        int m = 0;
        foreach (int e in ix.ByK[old]) { long v = C3Row(i, f, e); pe[m] = e; pv[m] = v; m++; sub += v; }
        foreach (int e in ix.ByK[nw]) if (!ix.Has[e * K + old]) { long v = C3Row(i, f, e); pe[m] = e; pv[m] = v; m++; sub += v; }
        _c3PendN[f] = m;
        return sub;
    }

    /// <summary>職員 i の行全体での c3 族 <paramref name="f"/> の規則 e の寄与（ビット経路・seq は [0,K)）。窓の寄与の行全体の和と等しい。</summary>
    private long C3Row(int i, int f, int e)
    {
        bool fbd = f == 1 || f == 3;
        var seq = _c3Lists[f][e].Seq;
        int d = seq.Length;
        if (d == 0) return 0L;
        if (!fbd && _c3Single[f][e]) return RowDeficitBits((ulong)_bits[i][seq[0]], d);
        if (d > T) return 0L;
        ulong range = ulong.MaxValue >> (63 - (T - d));
        return BitOperations.PopCount((ulong)(fbd ? C3FullMask(i, seq) : C3WantMask(i, f, e)) & range);
    }

    /// <summary>職員 i の行で、並び <paramref name="seq"/> がそのまま始まる日の集合（ビット経路・seq は [0,K)）。</summary>
    private long C3FullMask(int i, int[] seq)
    {
        var bits = _bits[i];
        long full = bits[seq[0]];
        for (int l = 1; l < seq.Length; l++) full &= bits[seq[l]] >> l;
        return full;
    }

    /// <summary><see cref="C3Run.WantFires"/> を満たす開始日の集合（窓の範囲で絞るのは呼び出し側）。</summary>
    private long C3WantMask(int i, int f, int e)
    {
        var l = _c3Lists[f];
        long covered = 0L;
        foreach (int q in _c3Covers[f][e]) covered |= C3Run.CoverMask(C3FullMask(i, l[q].Seq), l[q].Seq.Length);
        return _bits[i][l[e].Seq[0]] & ~covered;
    }

    /// <summary><see cref="C3Run.RowDeficit"/> のビット版: 勤務日ビット <paramref name="m"/> の連（連続する 1）ごとに長さ r&lt;len なら len−r を足す。</summary>
    private static long RowDeficitBits(ulong m, int len)
    {
        long sub = 0L;
        while (m != 0)
        {
            int start = BitOperations.TrailingZeroCount(m);
            int run = BitOperations.TrailingZeroCount(~(m >> start));
            if (run < len) sub += len - run;
            int end = start + run;
            m = end >= 64 ? 0 : m & ~((1UL << end) - 1);
        }
        return sub;
    }

    /// <summary>c3 族 <paramref name="f"/>（0=c3, 1=c3n, 2=c3m, 3=c3mn）のうち old か nw を参照する規則の、セル (i,j) を含む窓の寄与。</summary>
    private long C3Local(int i, int j, int f, int old, int nw)
    {
        var ix = _c3Index[f];
        long sub = 0L;
        foreach (int e in ix.ByK[old]) sub += C3At(i, j, f, e);
        foreach (int e in ix.ByK[nw]) if (!ix.Has[e * K + old]) sub += C3At(i, j, f, e);
        return sub;
    }

    private long C3At(int i, int j, int f, int e)
    {
        bool fbd = f == 1 || f == 3;
        var seq = _c3Lists[f][e].Seq;
        int d = seq.Length;
        if (d == 0) return 0L;
        // [HF507] single-shift run: deficit is per-staff whole-row, not windowed.
        // A move at (i,j) only affects staff i's row, so recompute row i's run deficit
        // (before/after via the caller's swap captures the delta correctly).
        if (!fbd && _c3Single[f][e]) return C3Run.RowDeficit(_a, i, seq[0], d);
        long sub = 0L;
        // 推奨の並びは完成した窓の中を数えない（C3Run.WantFires）＝セル j は、いちばん長い相手の長さ m で j±(m−1) に始まる窓まで影響する。
        int m = _c3Reach[f][e];
        int js0 = Math.Max(0, j - m + 1), js1 = Math.Min(T - d, fbd ? j : j + m - 1);
        int js = js0;
        while (js <= js1)
        {
            if (_a[i][js] == seq[0])
            {
                int z = 0;
                for (int l = 1; l < d; l++) if (_a[i][js + l] == seq[l]) z++;
                bool fire = fbd ? (z == d - 1) : C3Run.WantFires(_a[i], js, seq, _c3Lists[f]);
                if (fire) sub += 1; // [統一] #fire 計上。重みは soft 集約で適用
            }
            js++;
        }
        return sub;
    }

    private long C1All()
    {
        long tot = 0L;
        for (int e = 0; e < _p.Cons1.Count; e++)
            for (int i = 0; i < S; i++)
            {
                long v = C1At(i, _p.Cons1[e]);
                _c1Cur[e * S + i] = v; tot += v;
            }
        return tot;
    }

    private long C2All()
    {
        long tot = 0L;
        // [監査#5] 担当不可の職員は対象外（チェッカーと同一条件）
        foreach (var c in _p.Cons2)
            for (int i = 0; i < S; i++)
            {
                if (!_p.CanDo(i, c.ShiftIdx)) continue;
                tot += _p.QuantitativeRangeEval ? Evaluator.C2Amount(_cntSS[i][c.ShiftIdx], c.Count)
                    : (_cntSS[i][c.ShiftIdx] < c.Count ? 1L : 0L);
            }
        return tot;
    }

    private long C41All()
    {
        long tot = 0L;
        foreach (var c in _p.Cons41)
        {
            for (int j = 0; j < T; j++)
            {
                int z = 0;
                for (int i = 0; i < S; i++) if (_p.Sgrp[i] == c.GroupIdx && _a[i][j] == c.ShiftIdx) z++;
                tot += _p.QuantitativeRangeEval ? Evaluator.RangeDistance(z, c.L, c.U) : (z < c.L || c.U < z ? 1L : 0L);
            }
        }
        return tot;
    }

    private long C42All()
    {
        long tot = 0L;
        foreach (var c in _p.Cons42)
        {
            for (int j = 0; j < T; j++)
            {
                int n1 = 0, n2 = 0;
                for (int i = 0; i < S; i++)
                {
                    if (_p.Sgrp[i] == c.G1 && _a[i][j] == c.S1) n1++;
                    if (_p.Sgrp[i] == c.G2 && _a[i][j] == c.S2) n2++;
                }
                tot += Evaluator.C42PairCount(c.G1 == c.G2 && c.S1 == c.S2, n1, n2);
            }
        }
        return tot;
    }

    private long C41sAll()
    {
        long tot = 0L;
        foreach (var c in _p.Cons41s)
        {
            for (int j = 0; j < T; j++)
            {
                int z = 0;
                for (int i = 0; i < S; i++) if (_p.Ssk[i] == c.GroupIdx && _a[i][j] == c.ShiftIdx) z++;
                tot += _p.QuantitativeRangeEval ? Evaluator.RangeDistance(z, c.L, c.U) : (z < c.L || c.U < z ? 1L : 0L);
            }
        }
        return tot;
    }

    private long C42sAll()
    {
        long tot = 0L;
        foreach (var c in _p.Cons42s)
        {
            for (int j = 0; j < T; j++)
            {
                int n1 = 0, n2 = 0;
                for (int i = 0; i < S; i++)
                {
                    if (_p.Ssk[i] == c.G1 && _a[i][j] == c.S1) n1++;
                    if (_p.Ssk[i] == c.G2 && _a[i][j] == c.S2) n2++;
                }
                tot += Evaluator.C42PairCount(c.G1 == c.G2 && c.S1 == c.S2, n1, n2);
            }
        }
        return tot;
    }

    private long C3All(IReadOnlyList<C3> list, bool fbd)
    {
        long sub = 0L;
        foreach (var c in list)
        {
            var seq = c.Seq;
            int d = seq.Length;
            if (d == 0) continue;
            // [HF507] non-forbidden single-shift run -> run deficit (per staff whole-row)
            if (!fbd && C3Run.IsSingleShiftSeq(seq))
            {
                for (int i = 0; i < S; i++) sub += C3Run.RowDeficit(_a, i, seq[0], d);
                continue;
            }
            for (int i = 0; i < S; i++)
            {
                int j = 0;
                while (j <= T - d)
                {
                    if (_a[i][j] == seq[0])
                    {
                        int z = 0;
                        for (int l = 1; l < d; l++) if (_a[i][j + l] == seq[l]) z++;
                        bool fire = fbd ? (z == d - 1) : C3Run.WantFires(_a[i], j, seq, list);
                        if (fire) sub += 1; // [統一] #fire 計上。重みは soft 集約で適用
                    }
                    j++;
                }
            }
        }
        return sub;
    }

    private long PrefAll()
    {
        long h = 0L;
        for (int i = 0; i < S; i++)
        {
            for (int j = 0; j < T; j++)
            {
                int w = _p.Wish[i][j];
                if (w >= 0 && _p.CanDo(i, w) && _a[i][j] != w) h++;
            }
        }
        return h;
    }

    /// <summary>[3.318.0] 担当できないシフトに就いているセル数（checker の "groupViol" と同一条件）。</summary>
    private long GroupViolAll()
    {
        long h = 0L;
        for (int i = 0; i < S; i++)
        {
            for (int j = 0; j < T; j++)
            {
                int k = _a[i][j];
                if (k >= 0 && k < K && !_p.CanDo(i, k)) h++;
            }
        }
        return h;
    }

    /// <summary>[3.542.0] 希望の前日に禁止（Cons3w, HARD）に当たるセル数。</summary>
    private long C3wAll()
    {
        if (_p.C3wBan == null) return 0L;
        long h = 0L;
        for (int i = 0; i < S; i++)
            for (int j = 0; j < T; j++)
                if (_p.C3wBanned(i, j, _a[i][j])) h++;
        return h;
    }

    /// <summary>[3.653.0] 拡張希望の禁止（ExtBan, HARD）に当たるセル数。</summary>
    private long ExtWishAll()
    {
        if (!_p.HasExtBan) return 0L;
        long h = 0L;
        for (int i = 0; i < S; i++)
            for (int j = 0; j < T; j++)
                if (_p.ExtWishBanned(i, j, _a[i][j])) h++;
        return h;
    }

    private long CtAll()
    {
        long h = 0L;
        for (int i = 0; i < S; i++) for (int k = 0; k < K; k++) h += RangeViol(i, k, _cntSS[i][k]);
        return h;
    }

    /// <summary>[統一apt] 1セル(staff i, shift k)の適切回数偏差。生カウント L1 |n-t|（重みは ScoreFrom で適用）。UnifiedViolationChecker の "apt" と一致。</summary>
    private long AptViol(int i, int k, int n)
    {
        int t = _p.Apt[i][k];
        return t >= 0 ? Math.Abs(n - t) : 0L;
    }

    private long AptAll()
    {
        long h = 0L;
        for (int i = 0; i < S; i++) for (int k = 0; k < K; k++) h += AptViol(i, k, _cntSS[i][k]);
        return h;
    }

    /// <summary>
    /// [統一fair/3.538.0] 群g・シフトk の公平化偏差。staff <paramref name="special"/> のカウントに
    /// <paramref name="delta"/> を加味（preview用）。<see cref="ScheduleUtil.FairDevOfBucket"/>（達成率
    /// モード、全員に基準が無ければ従来の生回数round(平均)方式）をそのまま呼ぶだけ。
    /// UnifiedViolationChecker の "fair" と一致.
    /// </summary>
    private long FairDevAt(int g, int k, int special, int delta)
    {
        var all = _p.GroupMembers[g];
        if (all.Length < 2) return 0L;
        var sc = _fairScratch[g];
        for (int pos = 0; pos < all.Length; pos++) { int x = all[pos]; sc.Counts[pos] = _cntSS[x][k] + (x == special ? delta : 0); }
        return _p.FairDevTotal(g, k, sc);
    }

    private long FairAll()
    {
        long h = 0L;
        Array.Clear(_fairCur);
        for (int g = 0; g < _p.G; g++)
            foreach (var k in _p.Bucket[g]) { long v = FairDevAt(g, k, -1, 0); _fairCur[g * K + k] = v; h += v; }
        return h;
    }

    /// <summary>[統一weekly/3.345.0] 全職員×全シフトの曜日平準化偏差の総和。_wdCnt を単一ソースとし checker/Evaluator と同一。</summary>
    private long WeeklyAll()
    {
        long h = 0L;
        for (int i = 0; i < S; i++) for (int k = 0; k < K; k++) h += ScheduleUtil.WeeklyDevOfBucket(_wdCnt[i][k]);
        return h;
    }

    private long CovUAll()
    {
        long t = 0L;
        for (int j = 0; j < T; j++) for (int k = 0; k < K; k++) t += _p.CovUCell(k, j, _cntDay[k][j]);
        return t;
    }
}
