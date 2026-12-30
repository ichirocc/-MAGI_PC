using System.Globalization;
using System.Text;
using System.Threading;
using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>
/// [フェーズ7 ピース18/19] <c>V6FinalPort.kt</c> の <c>handleOptimize</c>（252-988行）の移植。
/// これで <c>handleOptimize</c> 自身を除く全メンバ（<see cref="V6FinalPort.AlgorithmPlan"/>／
/// <see cref="V6FinalPort.Watchdog"/>／<see cref="V6FinalPort.Tail"/>／本体ファイルの
/// <c>ActionResult</c>/<c>ImpossibleWishGate</c>/<c>BuildBusyDetail</c>/<c>ConfirmDespiteImpossibleWishes</c>/
/// <c>HandleSmartInitial</c>/<c>HandleCheck</c>）が揃っていた土台の上に、最後の・最大の入口を移植する。
///
/// <para><b>設計判断（HF77＝逐語移植・数値やパラメータを勝手に補正しない・が本項目)</b></para>
/// <list type="bullet">
/// <item><description><b>パラメータの並び替え</b>：C#は必須引数を省略可能引数より前に置く必要があるため、
/// Kotlinで既定値を持たない <c>secondsRaw</c> を2番目へ移動した（Kotlin原本は
/// <c>state, schedule=null, workers=null, secondsRaw, softPolish=false, ...</c> の順）。
/// それ以外の意味・既定値は完全に同一。</description></item>
/// <item><description><b><c>effWorkers</c>/<c>sched</c>/<c>progress</c></b>：Kotlin側は関数冒頭で
/// <c>schedule = schedule ?: state.schedule.toIntArray2D()</c>（既定値解決）のように仮引数を
/// re-bind するが、C#では仮引数の再代入でなく別名の局所変数（<c>sched</c>=解決済み盤面・
/// <c>effWorkers</c>=解決済みワーカー数・<c>progress</c>=解決済みコールバック）を導入し、
/// 以降 Kotlin本体中の素の <c>schedule</c>/<c>workers</c>/<c>onProgress</c> 参照は全てこれらへ対応する。</description></item>
/// <item><description><b>watchdog状態＝ローカル変数＋<c>Volatile</c>/<c>Interlocked</c></b>：Kotlinは
/// 呼出のたびに新規生成する <c>AtomicLong</c>/<c>AtomicInteger</c>/<c>AtomicBoolean</c> のローカル変数
/// （並列ワーカーから読み書きされるため atomic が要る）を多数持つ。C#では同じスコープの
/// 素の <c>long</c>/<c>int</c>/<c>bool</c> ローカル変数とし、ネストしたローカル関数
/// （<see cref="ProgressWatch"/> 相当のクロージャ等）から <c>Volatile.Read</c>/<c>Volatile.Write</c>
/// （単純代入・参照）または <c>Interlocked.Add</c>/<c>Interlocked.Increment</c>（複合更新の2箇所のみ＝
/// <c>observedIters</c> の加算と <c>bestVersion</c> の増分）で読み書きする。Kotlin側の非atomicな
/// プレーン <c>var</c>（<c>bTotal</c>/<c>bWeighted</c>/<c>lastPhase</c>/<c>itersByPhase</c>）は
/// 全て単一の <c>lock (progressLock)</c> ブロック内でしか触られないため <c>Volatile</c> は不要
/// （lock自体がメモリバリアを提供する）。</description></item>
/// <item><description><b><c>nativeLog</c> は意図的に省略</b>：Kotlin原本（776-810行付近）は
/// <c>NativeBridge.available</c>/<c>NativeGate.userEnabled</c>/<c>.parityCheckEnabled</c>/<c>.enabled</c>/
/// <c>.usable</c>/<c>.disable(...)</c>/<c>NativeEval.parityCheck(...)</c>/
/// <c>TuningTelemetry.parityChecks.incrementAndGet()</c> を参照する診断ブロックを持つが、これらの型は
/// このC#移植（<c>magi_native.cpp</c> のJNI/C++層は計画により対象外）には一切存在しない。
/// よってこのブロックは丸ごと省略し、<c>logs</c> の先頭は Kotlinの4要素
/// <c>[timingLog, budgetPlanLog, nativeLog, tuningLog]</c> でなく3要素
/// <c>[timingLog, budgetPlanLog, tuningLog]</c> となる。<see cref="TuningTelemetry.Summary"/> は
/// <c>nativeOn</c>/<c>parityOn</c> を常に <c>false</c> で呼ぶ。</description></item>
/// <item><description><b>「をNativeエンジンで実行中」等の表示文言はHF77により逐語のまま保持</b>：
/// 上記のとおりネイティブ層は存在しないが、これは実装の省略であって表示文言の意味変更ではない
/// （利用者向け文言をこの移植のためだけに書き換えるのはHF77＝逐語移植の規律に反する）。</description></item>
/// </list>
/// </summary>
public static partial class V6FinalPort
{
    /// <summary>直近の <see cref="HandleOptimize"/> が最適化器へ渡した種（テスト用）。</summary>
    internal static long lastOptimizerSeed;

    /// <summary>
    /// 最適化本体。予算(<paramref name="secondsRaw"/>秒、上限は <see cref="MaxOptimizeSec"/>)に応じて
    /// V5/ALNS/RSIThenALNS のいずれかを選択し（<see cref="GetOptimizationPlan"/>）、
    /// <see cref="V6NativeOptimizer.Optimize"/> → <see cref="EliteIntegrationPolish.Apply"/> →
    /// <see cref="V6HotfixPasses.RunPostOptimization"/> の順で駆動する。
    /// </summary>
    public static async Task<ActionResult> HandleOptimize(
        MagiState state,
        int secondsRaw,
        int[][]? schedule = null,
        int? workers = null,
        bool softPolish = false,
        V6Algorithm requestedAlgorithm = V6Algorithm.Auto,
        bool allowImpossible = false,
        Action<string, ViolationReport?, long, long>? onProgress = null,
        CancellationToken cancellationToken = default,
        // [測定中/backlog#35] ExtraRefine を、後処理後の残りHARDが構造的に解けないと証明済み（covU床のみ／
        // ForbiddenDiag確定のc3n壁）のときだけ省略する。改善可能なHARD残・HARD=0では従来どおり実行。既定OFF。
        // [regression対策] onProgress/cancellationTokenより前に挿入すると、既存の位置引数呼出し
        //   （EngineOptimizationService.cs 等）の実引数がずれてCS1503になる（1b33b5bで実際に発生・修正）。
        //   新規オプション引数は必ず末尾に足す。
        bool extraRefineRequirePostHardDrop = false,
        // ベンチ用の乱数種。null（既定）は従来どおり Seed=0＝時刻由来。0 も時刻由来。
        // 種を固定しても、ワーカー並列と壁時計の予算・後処理の時刻由来の種があるため盤面の再現は保証しない。
        long? seed = null,
        // [E0/測定中] 希望衝突の床に到達（WishFloorReached）したら頭打ち。E0A＝後処理は通常どおり、E0B＝後処理の研磨を省いて時間を返す。
        // 既定 OFF。前面の実行だけが PolishGate.WishConflictFloorMode を渡す（背景は渡さない）。
        WishFloorMode wishFloorMode = WishFloorMode.Off,
        bool quantitativeRangeEval = false)
    {
        V6NativeOptimizer.KeepBest(null);
        var seconds = Math.Clamp(secondsRaw, 1, MaxOptimizeSec);
        // 段ごとの停滞の切り替えは、空いた時間で回数を足せる MultiStart の回だけ。
        var multi = requestedAlgorithm == V6Algorithm.Auto && seconds >= MultiStart.MinSec;
        var phaseStallMs = multi ? MultiStart.PhaseStallMs : 0L;
        Task<ActionResult> Once(int sec, long? runSeed, int[][]? from, Action<string, ViolationReport?, long, long>? tell) => OptimizeOnce(state, sec, from ?? schedule, workers,
            softPolish, requestedAlgorithm, allowImpossible, tell, cancellationToken, extraRefineRequirePostHardDrop, runSeed, wishFloorMode, quantitativeRangeEval, phaseStallMs);
        if (!multi) return await Once(seconds, seed, null, onProgress).ConfigureAwait(false);
        return await MultiStart.Run(state, seconds, seed, GetAlgorithmLabel(seconds), onProgress, Once, cancellationToken, quantitativeRangeEval, phaseStallMs).ConfigureAwait(false);
    }

    /// <summary>1 回の作成（探索 → 後処理 → 最後の解き直し）。引数は <see cref="HandleOptimize"/> と同じ。</summary>
    private static async Task<ActionResult> OptimizeOnce(
        MagiState state, int secondsRaw, int[][]? schedule, int? workers, bool softPolish, V6Algorithm requestedAlgorithm, bool allowImpossible,
        Action<string, ViolationReport?, long, long>? onProgress, CancellationToken cancellationToken, bool extraRefineRequirePostHardDrop,
        long? seed, WishFloorMode wishFloorMode, bool quantitativeRangeEval, long phaseStallMs)
    {
        static long NowMs() => EngineClock.NowMs();
        static int TryOrZero(Func<int> f)
        {
            try { return f(); }
            catch (Exception) { return 0; }
        }
        static bool TryOrFalse(Func<bool> f)
        {
            try { return f(); }
            catch (Exception) { return false; }
        }
        static string SecF(long ms) => (ms / 1000.0).ToString(CultureInfo.InvariantCulture);

        var sched = schedule ?? state.Schedule.ToIntArray2D();
        var effWorkers = workers ?? Math.Clamp(Environment.ProcessorCount, 1, 8);
        var progress = onProgress ?? ((_, _, _, _) => { });

        V6NativeOptimizer.BeginTelemetry();

        if (state.DayCount <= 0)
            throw new ArgumentException("対象期間が無効です。基本情報で終了日を開始日より後にしてください");
        // [3.360.3, Kotlin原本コメント] 期間には T>0 のガードがあるのに職員数には無く、非対称だった。
        //   S=0 は編集画面からは作れない（Ws1Ops.removeStaff が最後の1名を消さない）が、
        //   JSON/CSV 取込で外部から入りうる。その場合 SaOptimizer の rng.nextInt(S) が例外を投げ、
        //   原因の読めない文言を出していた（このガードで原因と直し方が読めるメッセージへ）。
        if (state.StaffList.Count == 0)
            throw new ArgumentException("職員が1人も登録されていません。職員管理で追加してください");

        var seconds = Math.Clamp(secondsRaw, 1, MaxOptimizeSec);

        var gate = ConfirmDespiteImpossibleWishes(state, allowImpossible);
        if (!gate.Allowed)
            throw new InvalidOperationException(gate.Message);

        var startMs = NowMs();

        var baseProblem = ScheduleUtil.CachedProblem(state, quantitativeRangeEval);
        // 手動固定と希望は入口で合わせる（希望は人員不足が残っても反映する。外すかは利用者が選ぶ）。
        var rawInput = ScheduleUtil.NormalizeSchedule(sched, baseProblem);
        var normInput = baseProblem.WithPinsAndWishes(rawInput);
        var wishesPlaced = Enumerable.Range(0, baseProblem.S).Sum(i => Enumerable.Range(0, baseProblem.T).Count(j => !baseProblem.Pinned(i, j) && normInput[i][j] != rawInput[i][j]));
        // [3.507.0] 番兵の基準は「個人上限 0 のセルを外した入力」。上限 0 のセルは最適化器が置かない（MayPlace）ので、
        //   生の入力（上限超過 45 のまま）と比べると、外した代償のぶん結果が「悪化」に見えて入力へ戻ってしまう。
        var (cappedInput, cappedCount) = V6NativeOptimizer.ClearCappedCells(state, normInput, quantitativeRangeEval);
        var inputReport = UnifiedViolationChecker.Check(state, cappedInput, quantitativeRangeEval);
        CapZeroNotice? capZero = null;
        if (cappedCount > 0)
        {
            int aptZero = 0, dayCap = 0;
            for (var i = 0; i < baseProblem.S; i++)
                for (var j = 0; j < baseProblem.T; j++)
                {
                    var k = normInput[i][j];
                    if (!baseProblem.IsCapZeroCell(i, j, k)) continue;
                    if (baseProblem.MayPlace(i, k)) dayCap++; else if (baseProblem.RangeHi[i][k] != 0) aptZero++;
                }
            capZero = new CapZeroNotice(cappedCount, UnifiedViolationChecker.Check(state, normInput, quantitativeRangeEval).Hard, inputReport.Hard, aptZero, dayCap);
        }
        var cappedLog = new List<MirrorLog>();
        if (wishesPlaced > 0) cappedLog.Add(new MirrorLog(tag: "希望の反映", message: $"まだ反映されていない希望 {wishesPlaced}件 を入れてから作成（人員不足が残っても希望は外さない）"));
        if (capZero is not null) cappedLog.Add(new MirrorLog(tag: "CapZero", message: capZero.LogLine()));

        var label = RunLabel(requestedAlgorithm, seconds);
        var plan = GetOptimizationPlan(seconds);
        // [Kotlin原本] overrides のキーは BuildBusyDetail が読む固定キー（"subtitle"/"phaseDesc"/
        //   "expectedSec"/"estimatedIter"）。"をNativeエンジンで実行中" は HF77 により逐語のまま保持
        //   （このC#移植にネイティブ層は無いが、これは実装の省略であって表示文言の変更ではない）。
        var busy = BuildBusyDetail(state, label.Name, new Dictionary<string, string>
        {
            ["subtitle"] = label.Desc,
            ["phaseDesc"] = $"{label.Tech} をNativeエンジンで実行中",
            ["expectedSec"] = $"約 {seconds + PostReserveSec + ChainReserveSec} 秒",
            ["estimatedIter"] = "問題サイズに応じて自動調整",
        });

        // [review #1, Kotlin原本] 利用者が明示的にアルゴリズムを選んだ（AUTOでない）場合はその全予算を尊重する。
        // AUTOは時間予算ベースの計画に従う。[review #3] postPolish=false＝optimize() 内部では研磨しない
        // （下記の単一の後処理チェーンだけが研磨を担う。ここでの二重研磨は意図的に無い）。
        var opts = requestedAlgorithm != V6Algorithm.Auto
            ? new V6OptimizerOptions(
                Algorithm: requestedAlgorithm, TotalBudgetSec: Math.Max(seconds, 1), Workers: effWorkers,
                SoftPolish: softPolish, Restarts: 2, PostPolish: false, QuantitativeRangeEval: quantitativeRangeEval)
            : plan switch
            {
                OptimizationPlan.V5 v5 => new V6OptimizerOptions(
                    Algorithm: V6Algorithm.V5, TotalBudgetSec: v5.Seconds, Workers: effWorkers,
                    SoftPolish: softPolish, Restarts: 1, PostPolish: false, QuantitativeRangeEval: quantitativeRangeEval),
                OptimizationPlan.ALNS alns => new V6OptimizerOptions(
                    Algorithm: V6Algorithm.Alns, TotalBudgetSec: alns.Seconds, Workers: effWorkers,
                    SoftPolish: softPolish, Restarts: alns.Restarts, PostPolish: false, QuantitativeRangeEval: quantitativeRangeEval),
                OptimizationPlan.RSIThenALNS rsiThenAlns => new V6OptimizerOptions(
                    Algorithm: V6Algorithm.Rsi, TotalBudgetSec: rsiThenAlns.RsiSec, Workers: effWorkers,
                    SoftPolish: softPolish, Restarts: rsiThenAlns.AlnsRestarts, PostPolish: false, QuantitativeRangeEval: quantitativeRangeEval),
                _ => throw new InvalidOperationException($"未知の OptimizationPlan: {plan}"),
            };
        // [HF532移植] optFlags.rectSwap 既定ON。
        var optsR = opts with { RectSwap = V6LateOperators.OptFlagBool(state, "rectSwap", true), Seed = seed ?? opts.Seed, PhaseStallMs = phaseStallMs };
        Volatile.Write(ref lastOptimizerSeed, optsR.Seed);

        // ----- 予算一本化: optimize() + runPostOptimization() を一つの予算で管理する -----
        var budgetMs = (long)seconds * 1000L;
        // 制限時間は探索の時間。後処理と玉突きの取り分はその後ろに足す（全体＝制限時間＋PostReserveSec＋ChainReserveSec）。
        var postReserveFixedMs = (PostReserveSec + ChainReserveSec) * 1000L;
        var hardDeadlineMs = startMs + budgetMs + postReserveFixedMs;
        // [3.372.0/レビュー修正, Kotlin原本] 診断ログ表示専用。実際の dispatch は V6NativeOptimizer.Optimize()
        //   内の同名関数呼出が担うため、ここも同じ V6NativeOptimizer.HypothesisCount から導出し独立再計算による
        //   表示/実挙動の乖離を防ぐ。
        var plannedHypotheses = V6NativeOptimizer.HypothesisCount(effWorkers);
        var effHypotheses = opts.Algorithm is V6Algorithm.Alns or V6Algorithm.Rsi or V6Algorithm.RsiPlus
            ? V6NativeOptimizer.HypothesisSpawnPlan(effWorkers, plannedHypotheses).HSpawn
            : plannedHypotheses;

        // ----- 停滞早期脱出ウォッチドッグ -----
        // [3.314.0] 下限 8 秒は「UI 経路は 10 秒下限」を前提にした値。予算そのものでクランプして
        //   searchDeadline <= hardDeadline を構造的に保証する（10 秒以上では minRunMs が支配するため結果は不変）。
        var wdb = WatchdogBudgetOf(budgetMs, startMs, hardDeadlineMs, postReserveFixedMs: postReserveFixedMs);
        var minRunMs = wdb.MinRunMs;
        // [3.422.0/3.424.0] 後処理予約枠。探索は searchDeadlineMs で止め、後処理は hardDeadlineMs まで走らせる。
        var postReserveMs = wdb.PostReserveMs;
        var searchDeadlineMs = wdb.SearchDeadlineMs;
        var searchWindowMs = wdb.SearchWindowMs;
        // [5分強化/3.422.0 Part B・3.424.0で基準是正] 固定 9/10 を PolishGate.NormalStallFraction
        //   （既定 0.9＝旧値と同一）へ外出し。NormalStallMs（純関数）へ委譲。
        var stallMs = wdb.StallMs;
        // [5分圧縮/3.424.0] budgetMs 基準を復元（この値は budget/8 <= budget/2 <= searchWindow で常に探索区間内）。
        var stallHardMs = wdb.StallHardMs;   // 5分予算→37.5s
        // [賢い早期脱出] 証明可能に解消不能な「データ起因HARD」の下限（構造的covU）。構造(assignability/need)
        //   のみ依存で最適化中に不変＝一度だけ算出する。
        var hardFloor = TryOrZero(() => V6SanityPort.StructuralHardFloor(state));
        // [E0] 希望衝突の床。ログには常に出し、探索への配線は wishFloorMode≠Off または FloorCountsUpperZero のとき（wishOn）。
        var wishP = ScheduleUtil.CachedProblem(state);
        (int Conflict, int Days) wishPartsMp;
        try { wishPartsMp = V6SanityPort.WishConflictFloorParts(wishP, zeroCapBinding: true); } catch (Exception) { wishPartsMp = (0, 0); }
        var wishFloorMp = wishPartsMp.Conflict + wishPartsMp.Days;
        // [3.692.0] FloorCountsUpperZero＝頭打ちの床を上限0込みにする（最適化器は上限0へ置かない＝MayPlace を守る盤面では健全）。
        var floorUp0 = PolishGate.FloorCountsUpperZero;
        (int Conflict, int Days) wishParts;
        if (floorUp0) wishParts = wishPartsMp;
        else try { wishParts = V6SanityPort.WishConflictFloorParts(wishP); } catch (Exception) { wishParts = (0, 0); }
        var wishFloorLogged = wishParts.Conflict + wishParts.Days;
        var wishOn = wishFloorMode != WishFloorMode.Off || floorUp0;
        var wishC3wProven = wishOn ? V6SanityPort.WishConflictC3wCount(wishP) : 0;
        var e0Fired = false;
        bool WishReachedOn(int[][]? board, int hard) => board != null && WishFloorReached(hard, wishFloorLogged, () =>
        {
            try
            {
                var r = UnifiedViolationChecker.Check(state, board, quantitativeRangeEval);
                return r.Hard == wishFloorLogged && V6SanityPort.HardAllWishOrigin(wishP, board, r, wishParts.Days);
            }
            catch (Exception) { return false; }
        });

        // [レビュー#9/3.230.0] 「最良改善」と「フェーズ遷移」の時計を分離。フェーズ遷移は短い個別猶予
        //   (phaseGraceMs)としてのみ機能させ、「本当に改善が無い時間」は lastBestImproveMs 単独で計測する。
        var wd = new WatchdogBest(startMs);
        long lastPhaseChangeMs = startMs;
        // [停滞時間のログ出力] 発火の瞬間に「何ms無改善だったか」を記録する。
        // [3.375.0] 進捗ストリームで観測した反復数を「最終改善の瞬間」と「停滞発火の瞬間」に記録する
        //   （進捗報告ぶんの目安であり真の総量ではない。詳細は Kotlin 原本コメント参照）。
        var itersByPhase = new Dictionary<string, long>();
        long observedIters = 0L;
        // [hardFloor 精度] best の「非covU HARD」(groupViol/pref/c3n=解けるHARD)件数。
        // [3.281.0/停滞レビューA] c3n構造壁の動的床（covU の structuralHardFloor と対）。残る非covU HARD が c3n のみで、
        //   ForbiddenDiag が生存盤面の各 run の塞がりを確かめたら、その c3n を「解けないHARD」として stallHardMs へ移行する。
        //   診断は停滞が stallHardMs を超えてから遅延実行する（約 20 ms）。
        // [3.592.0] 診断の鍵は盤面の内容（BoardKeyedFlag）。世代と結果を別々に持つと、並行する診断の間で旧盤面の結果が
        //   新しい盤面に結び付いた。鍵を盤面にして、結果は必ずその盤面のものにする。
        // 壁の証明は C3nWallProof に集約する（生存盤面の対応・持ち越し・測定の基準腕）。
        var wallProof = new C3nWallProof(
            bestVersion: () => wd.BestVersion,
            bestReport: () => wd.BestReport,
            liveSnapshot: () => V6NativeOptimizer.CurrentLiveBestSnapshot,
            diagnose: b =>
            {
                try
                {
                    var arr = new int[b.Count][];
                    for (var r = 0; r < b.Count; r++)
                    {
                        arr[r] = new int[b[r].Count];
                        for (var c = 0; c < b[r].Count; c++) arr[r][c] = b[r][c];
                    }
                    return V6PortAnalyzer.DiagnoseForbiddenRuns(state, arr).AllBlocked;
                }
                catch (Exception) { return false; }
            });
        var lastPhase = "";
        var progressLock = new object();   // [競合解消] 並列ワーカーから呼ばれる best 追跡の read-modify-write を直列化

        void ProgressWatch(string phase, ViolationReport? report, long iters, long elapsed)
        {
            lock (progressLock)
            {
                // [3.375.0] フェーズごとの増分を足して総反復数にする（同期ブロック内＝競合なし）。
                var prevIt = itersByPhase.GetValueOrDefault(phase, 0L);
                Interlocked.Add(ref observedIters, iters >= prevIt ? iters - prevIt : iters);
                itersByPhase[phase] = iters;
                // 「仮説N本探索中 / 」接頭辞を除去（"/ " の直後の内側フェーズ名だけを見る）。
                var afterSlash = phase.Contains("/ ", StringComparison.Ordinal)
                    ? phase[(phase.IndexOf("/ ", StringComparison.Ordinal) + 2)..]
                    : phase;
                var basePhase = afterSlash.Trim();
                if (basePhase.Length == 0) basePhase = phase;
                if (basePhase != lastPhase) { lastPhase = basePhase; Volatile.Write(ref lastPhaseChangeMs, NowMs()); }
                if (report != null)
                {
                    wd.Observe(report, NowMs(), Volatile.Read(ref observedIters), () => UnifiedViolationChecker.BetterReport(report, inputReport), wishC3wProven);
                }
            }
            progress(phase, report, iters, elapsed);   // ユーザーコールバックはロック外で呼ぶ
        }

        // [3.230.0] 現フェーズ自身にも与える短い個別猶予。
        var phaseGraceMs = wdb.PhaseGraceMs;

        // [E0] 到達判定は best 世代ごとに一度だけ（床ちょうどのときだけ盤面を検査する）。
        Tuple<int, bool> wishReachedCache = Tuple.Create(-1, false);
        long wishStaleCheckAtMs = long.MinValue / 2;
        bool BestWishReached()
        {
            var v = wd.BestVersion;
            if (Volatile.Read(ref wishReachedCache).Item1 != v)
            {
                var now = NowMs();
                if (now - Interlocked.Read(ref wishStaleCheckAtMs) < 200L) return false;
                Interlocked.Exchange(ref wishStaleCheckAtMs, now);
                var live = V6NativeOptimizer.CurrentLiveBestSnapshot?.Board;
                int[][]? board = null;
                if (live != null)
                {
                    board = new int[live.Count][];
                    for (var r = 0; r < live.Count; r++)
                    {
                        board[r] = new int[live[r].Count];
                        for (var c = 0; c < live[r].Count; c++) board[r][c] = live[r][c];
                    }
                }
                var hb = wd.BestHard;
                var ok = WishReachedOn(board, hb);
                // liveBest は best 報告より遅れて届く経路がある。盤面が最良の報告と同じ（必須・重み・合計が一致）と
                //   確かめられたときだけ世代に保存する。必須の件数だけの一致では別の盤面を取り違え、「到達」も「未到達」も誤って保存し得た。
                bool fresh;
                try
                {
                    if (hb != wishFloorLogged) fresh = true;
                    else if (board == null) fresh = false;
                    else
                    {
                        var r = UnifiedViolationChecker.Check(state, board, quantitativeRangeEval); var b = wd.BestReport;
                        fresh = r.Hard == hb && b != null && r.WeightedScore == b.WeightedScore && r.Total == b.Total;
                    }
                }
                catch (Exception) { fresh = false; }
                if (!fresh) return false;   // 確かめられない盤面では「未到達」＝遅く止まる側
                Volatile.Write(ref wishReachedCache, Tuple.Create(v, ok));
                Interlocked.Exchange(ref wishStaleCheckAtMs, long.MinValue / 2);
            }
            return Volatile.Read(ref wishReachedCache).Item2;
        }

        // 壁の証拠の選択: 既定は生存盤面の報告が最良の報告と同じ参照のときだけ使う（[C3nWallProof.Bound]）。
        //   測定の基準腕（[PolishGate.C3nWallLegacy]）は HEAD と同じ判定（[C3nWallProof.Legacy]）。
        bool C3nWallProven() => PolishGate.C3nWallLegacy ? wallProof.Legacy() : wallProof.Bound();

        // [CP-SAT 併走] 下限・ギャップを得て、差が 1% 以下（必須は証明済みの最少と同じ件数）なら予算の途中でも止める。
        //   モデルは既定の採点（quantitativeRangeEval=false）だけを表す。
        var cpsat = PolishGate.CpsatCoRun && !quantitativeRangeEval && CpsatBridge.Available ? new CpsatCoRun(baseProblem) : null;
        var cpsatLock = new object();
        long cpsatPolledAt = 0L;
        var cpsatGapHit = false;
        // 併走の CP-SAT が必須の最少を証明し、いまの最良がその件数＝必須はもう減らない（ほかの床と同じく頭打ちとみなす）。
        var cpsatHardFloorReached = false;
        // CP-SAT が自分の前の盤面より良い勤務表を出した最後の時刻。停滞は探索と CP-SAT の両方が改善しなくなってから。
        //   良し悪しはチェッカーで採点して比べる（CP-SAT の返す重みは fair を含まない）。
        long cpsatImprovedAt = 0L;
        var cpsatClockResets = 0;
        int[][]? cpsatSeenBoard = null;
        ViolationReport? cpsatSeenReport = null;
        bool CpsatGapReached(long now)
        {
            if (cpsat is null) return false;
            lock (cpsatLock)
            {
                if (cpsatGapHit || now - cpsatPolledAt < 1_000L) return cpsatGapHit;
                cpsatPolledAt = now;
                var snap = cpsat.Poll();
                if (snap.Hard >= 0 && snap.Board is { } board && !ReferenceEquals(board, cpsatSeenBoard))
                {
                    cpsatSeenBoard = board;
                    var r = UnifiedViolationChecker.Check(state, board);
                    if (cpsatSeenReport is null || UnifiedViolationChecker.BetterReport(r, cpsatSeenReport))
                    {
                        cpsatSeenReport = r; Volatile.Write(ref cpsatImprovedAt, now); cpsatClockResets++;
                        // 途中経過（と復旧の退避）へ。探索の最良より良いときだけ置き換わる（PublishLiveBest が比べる）
                        if (!cancellationToken.IsCancellationRequested && baseProblem.HoldsManualPins(board) && baseProblem.KeepsWishPins(cappedInput, board)) V6NativeOptimizer.PublishLiveBest(r, board);
                    }
                }
                if (wd.BestReport is not { } best) return false;
                var atFloor = snap.HardProven && snap.HardBound >= 0 && best.Hard == snap.HardBound;
                Volatile.Write(ref cpsatHardFloorReached, atFloor);
                if (atFloor && CpsatCoRun.Gap(best.WeightedScore, snap.WeightedBound) is { } g && g <= CpsatGapStop) cpsatGapHit = true;
                return cpsatGapHit;
            }
        }
        bool CpsatFloor() => PolishGate.FloorShortStall && Volatile.Read(ref cpsatHardFloorReached);

        bool ShouldStop()
        {
            var now = NowMs();
            var gen = wd.BestVersion;   // 判定の世代。発火はこの世代のままだった場合だけ確定する（§5.4）
            // [賢い早期脱出] bestHard が構造的covU下限以下＝解けるHARDは出し切った状態。
            //   ただし非covU HARDが残る間は long stall で粘る。
            // [3.281.0/A] 追加: 残る非covU HARD が c3n のみで ForbiddenDiag が全 run の塞がりを証明した場合も
            //   plateau として stallHardMs へ移行。
            var nonCovU = wd.BestNonCovUHard;
            var wall = PolishGate.C3nWallShortStall && nonCovU > 0 && wd.BestNonCovUAllC3n &&
                wd.BestHard <= hardFloor + nonCovU &&
                now - wd.LastBestImproveMs > stallHardMs && C3nWallProven();
            var effStall = EffectiveStallMs(
                wd.BestHard, hardFloor, nonCovU, wd.BestNonCovUAllC3n, wall, stallHardMs, stallMs,
                (wishOn && wd.BestHard == wishFloorLogged && BestWishReached()) || CpsatFloor(),
                floorShort: PolishGate.FloorShortStall);
            if (now >= searchDeadlineMs || cancellationToken.IsCancellationRequested) return true;
            if (CpsatGapReached(now)) return true;
            if (WatchdogStagnationFired(now, startMs, minRunMs, Volatile.Read(ref lastPhaseChangeMs), phaseGraceMs,
                    Math.Max(wd.LastBestImproveMs, Volatile.Read(ref cpsatImprovedAt)), effStall))
            {
                // 判定の世代のままなら確定する。判定後に改善が届いていれば発火しない（ProgressWatch の Observe と同じロック）。
                bool fired;
                lock (progressLock)
                {
                    fired = wd.FireIfGeneration(gen, now, Volatile.Read(ref observedIters),
                        byOverride: now - Volatile.Read(ref lastPhaseChangeMs) <= phaseGraceMs, wall: wall);
                }
                if (fired) Volatile.Write(ref e0Fired, (wishOn && wd.BestHard == wishFloorLogged && BestWishReached()) || CpsatFloor());
                return fired;
            }
            return false;
        }

        // [3.346.1/方針B, Kotlin原本] shouldStop が真のとき、それが単調な停止かを返す。停滞シグナルは
        //   他のワーカーが改善を1件出せば偽に戻る（単調でない）。適応ポートフォリオはそれだけを確認窓で
        //   再確認する（一瞬のシグナルで片肺運転にしないため）。
        bool StopIsFinal() => NowMs() >= searchDeadlineMs || cancellationToken.IsCancellationRequested;
        // 後処理(runPostOptimization)用の別締切。stall では止めず予約枠 hardDeadlineMs まで使える。
        bool E0bSkip() => wishFloorMode == WishFloorMode.E0B && wd.StagnationFired && Volatile.Read(ref e0Fired);
        bool PostShouldStop() => NowMs() >= hardDeadlineMs || cancellationToken.IsCancellationRequested || E0bSkip();

        cpsat?.Start(cappedInput, Math.Max((searchDeadlineMs - NowMs()) / 1000.0, 1.0), CpsatWorkers, optsR.Seed);
        // 併走の途中で例外（停止・失敗）になっても CP-SAT を走らせたまま置いていかない。止める合図だけで待たない。
        using var cpsatGuard = new StopOnDispose(cpsat);
        var tFirst0 = NowMs();
        // 日の上限 0 のセルを外した盤面から始める（元の表のまま渡すと、上限 0 の日の勤務が必要な数より多く残る。Android 3.727.178）。
        var first = await V6NativeOptimizer.Optimize(state, cappedInput, optsR, ShouldStop, ProgressWatch, StopIsFinal, cancellationToken)
            .ConfigureAwait(false);
        var tFirst1 = NowMs();
        // [review #5, Kotlin原本] RSIThenALNS は RSI(first)→ALNS(chained) を同一予算内で直列実行する。
        //   各段は postPolish=false（optsR で統一）なので段内 polish は走らない。最終 polish は段ではなく
        //   下流の RunPostOptimization() に一度だけ集約しているため、ここでの二重 polish は意図的に無い。
        var alnsWatch = new PhaseStall(phaseStallMs, ShouldStop);
        var chained = requestedAlgorithm == V6Algorithm.Auto && plan is OptimizationPlan.RSIThenALNS rsiThenAlnsPlan && !ShouldStop()
            ? await V6NativeOptimizer.Optimize(
                    state, first.Schedule,
                    optsR with { Algorithm = V6Algorithm.Alns, TotalBudgetSec = rsiThenAlnsPlan.AlnsSec },
                    alnsWatch.Stop, alnsWatch.Watch(ProgressWatch), StopIsFinal, cancellationToken)
                .ConfigureAwait(false)
            : first;
        var tChain1 = NowMs();
        // 早く終わった分は後処理に回さず、次の作成に使う（MultiStart）。
        if (phaseStallMs > 0L) hardDeadlineMs = Math.Min(hardDeadlineMs, tChain1 + postReserveMs);
        // [3.377.0/実機ログ起因] 停滞ウォッチドッグの遠隔測定は探索フェーズの話。探索終了時点でスナップショット
        //   し、ウォッチドッグの数字は全てこの時刻基準で揃える（後処理・追加精製の影響を受けない）。
        var lastImpAtSearchEnd = wd.LastBestImproveMs;
        var lastBeatInputAtSearchEnd = wd.LastBeatInputMs;
        var lastPhaseAtSearchEnd = Volatile.Read(ref lastPhaseChangeMs);
        var itersAtSearchEnd = Volatile.Read(ref observedIters);
        var lastImpItersAtSearchEnd = wd.LastBestImproveIters;
        // CP-SAT を止めて最良を読む。良ければ統合の起点にする（手動固定・希望固定を崩した盤面は使わない＝最終番兵と同じ多重防御）。
        var cpsatSnap = cpsat?.Finish();
        var cpsatStage = cpsatSnap?.Board is { } cb && baseProblem.HoldsManualPins(cb) && baseProblem.KeepsWishPins(cappedInput, cb)
            ? new StageCandidate("CP-SAT", cb, UnifiedViolationChecker.Check(state, cb)) : null;
        var searchStage = new StageCandidate("探索", chained.Schedule, chained.Report);
        var searchRoot = PickBestStage(cpsatStage is null ? new[] { searchStage } : new[] { searchStage, cpsatStage }).Sched;

        // [3.268.0/エリート統合] 旧「エリート再結合(Path Relinking)」を置換。8役の最終1解だけでなく、
        //   非同期適応ポートフォリオが全epochから保存した品質/距離/橋渡しエリート(FusionElites)を統合する。
        //   PORTFOLIO以外のアルゴリズムでは FusionElites が空のため、旧来の Alternatives(最大3件)へ
        //   フォールバックする（挙動は変わらず、対象が無ければ即no-op）。
        var integrationBudgetMs = Math.Clamp(budgetMs / 20, 6_000L, 16_000L);
        // [監査修正を継承] integrationも hardDeadlineMs-postReserveMs/2 で止め、後処理へ予約枠の半分を必ず残す
        //   （両者 keep-best＝退化なし）。
        var integrationDeadline = Math.Max(
            Math.Min(hardDeadlineMs - postReserveMs / 2, NowMs() + integrationBudgetMs), NowMs());
        bool IntegrationStop() => NowMs() >= integrationDeadline || cancellationToken.IsCancellationRequested || E0bSkip();
        // [3.335.0/外部レビュー P1] 可変 static でなく**この実行の返り値**から読む（実行が重なっても
        //   別の実行の値を拾わない）。読む対象は従来どおり最後の段（RSIThenALNS なら ALNS 段）。
        var archivedElites = chained.FusionElites;
        var fusionElites = archivedElites.Count > 0
            ? archivedElites
            : chained.Alternatives
                .Select((sc, index) => AdaptiveElite.Create(
                    sc.Copy2D(), UnifiedViolationChecker.Check(state, sc, quantitativeRangeEval),
                    HypothesisEpochRole.EliteRelink, index, 0, false))
                .ToList();
        var integrated = EliteIntegrationPolish.Apply(
            state: state,
            rootSchedule: searchRoot,
            elites: fusionElites,
            shouldStop: IntegrationStop,
            deadlineMs: integrationDeadline,
            quantitativeRangeEval: quantitativeRangeEval);
        var tIntegration1 = NowMs();

        // [E0B] 希望衝突の床で頭打ちしたら後処理の研磨を丸ごと省き、検査・HF70 だけにする（最終番兵は下で通常どおり）。
        var post = E0bSkip()
            ? V6HotfixPasses.MinimalPost(state, integrated.Schedule, label.Tech, quantitativeRangeEval)
            : V6HotfixPasses.RunPostOptimization(
                state, integrated.Schedule, label.Tech,
                shouldStop: PostShouldStop,
                onPhase: phase => ProgressWatch(phase, null, NowMs() - startMs, budgetMs),
                deadlineMs: hardDeadlineMs,   // [残予算ガード] HF66 が後段パスを押し出さないよう全体締切を渡す
                parameters: new V6HotfixPasses.PostOptimizationParams(QuantitativeRangeEval: quantitativeRangeEval));
        var tPost1 = NowMs();

        // [高精度化/予算残の活用] 後処理予約枠(budget/12, 8〜25s)は後処理が早期にフィックスポイント到達すると
        //   大半が未使用のまま返っていた。残り5s以上かつ違反が残る場合、最終盤面を起点に keep-best の
        //   追加精製(ALNS)へ回す。runAlns は入力比番兵つき＝結果は post 以上を保証。
        //   停滞検知(stagnationFired)による早期終了時はスキップ＝「無改善なら早く返す」方針を壊さない。
        // 後処理が統合より悪い盤面を返したとき（apt/fair の 6% 許容が後処理の中で重みを悪化させた場合）は統合の盤面から続ける（Android 3.727.48）。
        var postRegressed = UnifiedViolationChecker.BetterReport(integrated.Report, post.Report)
            && !V6SearchOperators.ExactPinRegression(ScheduleUtil.CachedProblem(state), post.Schedule, integrated.Schedule);
        var refSched = postRegressed ? integrated.Schedule : post.Schedule;
        var refReport = postRegressed ? integrated.Report : post.Report;
        IReadOnlyList<MirrorLog> extraLog = Array.Empty<MirrorLog>();
        // [Android 同名、docs/seesaw.md §6.3] 後処理の結果から「他の案」へ歩く Path Relinking（既定 OFF）。良ければ本命を差し替え、
        //   本命に優越されない交換の盤面を「他の案」にする（S4）。上限 3 秒・全体の締切まで。
        IReadOnlyList<int[][]> seesawTradeoffs = Array.Empty<int[][]>();
        IReadOnlyList<MirrorLog> seesawLog = Array.Empty<MirrorLog>();
        // 歩く先＝探索の「他の案」（並列の探索が作る。V5 は作らない）＋どの予算でもある探索・統合の段の盤面（Android 3.727.43）。
        //   シーソーの価値は本命の改善より交換の候補（選べる別案）なので、停滞で早く終えたときも走らせる（上限 3 秒）。
        var seesawGuides = chained.Alternatives.Concat(new[] { chained.Schedule, integrated.Schedule })
            .Where(g => !g.ContentDeepEquals(refSched)).DistinctBy(g => new BoardKey(g)).ToList();
        if (PolishGate.SeesawRelink && seesawGuides.Count > 0 && !cancellationToken.IsCancellationRequested)
        {
            var cap = Math.Min(3_000L, Math.Max(0L, hardDeadlineMs - EngineClock.NowMs()));
            var sr = SeesawRelink.Apply(state, refSched, seesawGuides, cap, () => cancellationToken.IsCancellationRequested);
            if (UnifiedViolationChecker.BetterReport(sr.Report, refReport) && !V6SearchOperators.ExactPinRegression(ScheduleUtil.CachedProblem(state), refSched, sr.Schedule)) { refSched = sr.Schedule; refReport = sr.Report; }
            seesawTradeoffs = sr.Tradeoffs; seesawLog = sr.Logs;
        }
        var tSeesaw1 = NowMs();
        var seesawReport = refReport;   // スコア収支の行
        // 探索のあとの段（組の解き直し・上限 0 の日の救済）を待つ間は 1 秒ごとに、盤面の採点つきで直に知らせる。
        //   監視（ProgressWatch）には通さない＝探索の最良と停滞の判定を動かさない。
        long toldMs = 0L;
        void TellAfterSearch(string phase, ViolationReport r)
        {
            var now = NowMs();
            if (now - toldMs >= 1_000L) { toldMs = now; progress(phase, r, Volatile.Read(ref observedIters), now - startMs); }
        }
        bool Cancelled() => cancellationToken.IsCancellationRequested;
        // 組の解き直し: 最終盤面の一部（違反の多い職員から順に 3 人の組×全日と、職員数人×数日の窓）を、残り時間（60 秒まで）で CP-SAT に解き直させる。
        //   採るのは本命より良く固定を守る盤面だけ。上限 0 の日の救済で必須が減る盤面では飛ばして、その時間 forReliefMs を救済のあとの
        //   磨き直しへ回す（救済が盤面を大きく組み替えるので、先に磨いても残らない）。
        IReadOnlyList<MirrorLog> cohortLog = Array.Empty<MirrorLog>();
        var cohortRan = false;
        var forReliefMs = 0L;
        if (PolishGate.CpsatCohortPolish && !quantitativeRangeEval && CpsatBridge.Available && !Cancelled() && refReport.Total > 0)
        {
            long LeftMs() => Math.Min(CohortMaxMs, hardDeadlineMs - NowMs() - CohortEndMarginMs);
            // 試しは 5 秒まで（ふつうは 0.3 秒）。残りがそれと最後の段の最短（2 秒）に足りない回は、試さずに最後の段へ。
            var reliefAhead = LeftMs() >= 7_000L && DayCapHardRelief.Lowers(state, refSched, refReport, optsR.Seed, Cancelled);
            var capMs = LeftMs();
            if (capMs >= 2_000L && reliefAhead)
            {
                forReliefMs = capMs;
                cohortLog = new[] { new MirrorLog(level: "I", tag: "CP-SAT", message: $"組の解き直し: 上限 0 の日の救済のあとへ回した（{capMs / 1000}秒）") };
            }
            else if (capMs >= 2_000L)
            {
                cohortRan = true;
                var shown = refReport;
                if (CpsatResolve.Polish(state, baseProblem, cappedInput, refSched, refReport, capMs, optsR.Seed, Cancelled,
                        onWait: () => TellAfterSearch($"{CohortPhase} 最大{capMs / 1000}秒", shown)) is { } r)
                {
                    cohortLog = new[] { new MirrorLog(level: "I", tag: "CP-SAT", message: "組の解き直し: " + r.Line) };
                    refSched = r.Board; refReport = r.Report;
                }
            }
        }
        var tExtra0 = cohortRan || forReliefMs > 0L ? NowMs() : tSeesaw1;
        var cohortReport = refReport;   // 組の解き直しまでの盤面の採点（スコア収支の行）
        {
            // [監査(3e)] 上限は後処理予約枠(postReserveMs, 8〜25s)＝「未使用の予約を再利用する」設計意図に固定。
            var extraMs = Math.Min(hardDeadlineMs - tExtra0 - forReliefMs, postReserveMs);
            // [3.378.0] 予算が残っているのに走らせなかったときは理由を残す。判定は1回だけ評価して分岐と
            //   説明で共有する（isActive相当を2度読むと食い違い得るため）。
            var stopRequested = cancellationToken.IsCancellationRequested;
            var stagnated = wd.StagnationFired;
            // [測定中/backlog#35] post.Report の残りHARDが「解けないと証明済み」かどうか。HARD=0（SOFT仕上げの
            //   余地）や、証明できない残りHARD（改善可能かもしれない）は false のまま＝常にExtraRefineを許可する。
            var structuralHardResidual = extraRefineRequirePostHardDrop &&
                IsStructuralHardResidual(post.Report, hardFloor, () => TryOrFalse(() =>
                {
                    var diag = V6PortAnalyzer.DiagnoseForbiddenRuns(state, post.Schedule);
                    return diag.HasRuns && diag.AllBlocked;
                }), wishOn && WishReachedOn(post.Schedule, post.Report.Hard), wishC3wProven);
            var canExtra = !stopRequested && !stagnated && refReport.Total > 0 && !structuralHardResidual;
            if (extraMs >= 5_000 && !canExtra)
            {
                var why = stopRequested ? "停止要求"
                    : structuralHardResidual ? "残るHARDは解けない見込み（構造的covU床のみ、または試した手で崩せないc3n）"
                    : stagnated ? "停滞検知で早期終了済み（無改善なら早く返す方針）"
                    : "違反が残っていない";
                // [3.379.0/レビュー] extraMs は予約枠(postReserveMs)でクランプ済みなので「予算残」と呼ぶと
                //   未使用の予算を過小に報告する（300s 予算で 150s に停滞終了すると実際は約145s 余るのに
                //   「予算残25s」と出る）。実測の残りを主に出す。
                var leftMs = Math.Max(hardDeadlineMs - tExtra0, 0L);
                extraLog = new List<MirrorLog>
                {
                    new(level: "I", tag: "ExtraRefine",
                        message: $"締切まで残り{leftMs / 1000}s（うち探索予算{seconds}sの残り{Math.Max(0L, startMs + budgetMs - tExtra0) / 1000}s・残りは後置の予約枠。追加精製に使える上限は予約枠の{extraMs / 1000}s）だが実行せず: {why}"),
                };
            }
            if (extraMs >= 5_000 && canExtra)
            {
                var extraDeadline = tExtra0 + extraMs;
                bool ExtraStop() => NowMs() >= extraDeadline || cancellationToken.IsCancellationRequested;
                // [3.335.0] 「他の案」は chained.Alternatives（この実行の返り値）で保持済みなので、
                //   追加精製が static を上書きしても失われない＝旧来の退避/復元は不要になった。
                // [敵対的レビュー3.212.0、仮説数上限撤廃後も維持] 微小予算(5〜25s)の追加精製は本走行と異なり
                //   仮説数を workers まで増やすと悪化しうる（チェーン毎の固定費が小予算を侵食する）→
                //   ここだけ意図的に MAX_HYPOTHESES(5) までにキャップ＝旧来の5×1構成を維持。
                // 今の本命（シーソーが差し替えたならその盤面）から始めて、今の本命と比べる（Android 3.727.42）。シーソー OFF なら refSched＝post で不変。
                var extra = await V6NativeOptimizer.Optimize(
                        state, refSched,
                        optsR with
                        {
                            Algorithm = V6Algorithm.Alns,
                            TotalBudgetSec = Math.Max((int)(extraMs / 1000L), 5),
                            Workers = Math.Min(optsR.EffectiveWorkers, V6NativeOptimizer.MAX_HYPOTHESES),
                        },
                        ExtraStop,
                        // 進捗の段名に「追加精製」を前置する（旧: 後処理の後に「ALNS restart 1/2」と出て探索へ戻ったように読めた）。
                        (phase, rep, iters, elapsed) => ProgressWatch("追加精製 " + phase, rep, iters, elapsed),
                        cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                // [3.287.0 keep-best統一] hard→weighted→total（betterReport と同順）。
                var imp = UnifiedViolationChecker.BetterReport(extra.Report, refReport);
                if (!imp)
                {
                    // [3.378.0/実機ログ起因] 旧: 改善したときだけログしていたため、実行時間を使った
                    //   追加精製が1行も残らない実行があった。
                    extraLog = new List<MirrorLog>
                    {
                        new(level: "I", tag: "ExtraRefine",
                            message: $"予算残{extraMs / 1000}sで追加精製: 改善なし" +
                                $"（HARD {refReport.Hard} / total {refReport.Total} のまま後処理の結果を採用）"),
                    };
                }
                if (imp)
                {
                    var beforeExtra = refReport;
                    refSched = extra.Schedule; refReport = extra.Report;
                    extraLog = new List<MirrorLog>
                    {
                        new(level: "I", tag: "ExtraRefine",
                            message: $"予算残{extraMs / 1000}sで追加精製: HARD {beforeExtra.Hard}→{extra.Report.Hard} / total {beforeExtra.Total}→{extra.Report.Total}"),
                        // [監査(3c)/N3と同型] ログ末尾の UnifiedCheck/違反詳細は「精製前の盤面」の診断のまま
                        //   残るため、採用した勤務表の集計を明示して件数の取り違えを防ぐ。
                        new(level: "I", tag: "UnifiedCheck",
                            message: $"採用した勤務表の集計: HARD={extra.Report.Hard} 合計={extra.Report.Total}（直近のUnifiedCheck行・違反詳細は追加精製前の盤面の診断）"),
                    };
                }
            }
        }
        var tExtra1 = NowMs();
        var integrationLog = integrated.Logs;

        // [3.283.0/ログ強化] ウォッチドッグの内部状態を非発火時も1行で可視化。
        // [3.288.0/ログ強化=時間軸] 「いつ探索全体を切り上げるか」を決める予算配分を1行で開示。
        var budgetPlanLog = new MirrorLog(
            level: "I", tag: "TimeBudget",
            message: $"予算配分: 総{(hardDeadlineMs - startMs) / 1000}s = 探索{(searchDeadlineMs - startMs) / 1000}s + 後処理予約{postReserveMs / 1000}s" +
                $" / 早期終了の条件: 最短実行{minRunMs / 1000}s経過かつ無改善が" +
                $"{stallMs / 1000}s(通常)〜{stallHardMs / 1000}s(頭打ち=HARD下限到達)続いたとき" +
                $"（現フェーズの開始から{phaseGraceMs / 1000}sは待つ。無改善が閾値の{StallOverrideFactor}倍を超えたら待たない）" +
                $" / 構造的HARD下限={hardFloor} / 希望衝突の床={wishFloorLogged}(衝突{wishParts.Conflict}+日の証明{wishParts.Days}・" +
                (wishOn ? $"到達で頭打ち={(floorUp0 ? "上限0込み" : WishFloorModeName(wishFloorMode))}" : "記録のみ") + $"・上限0を拘束とみなすと{wishFloorMp}・covU の床とは別)");

        List<MirrorLog> BuildWatchdogLog()
        {
            var lastImp = lastImpAtSearchEnd;
            var endStallS = Math.Max(tChain1 - lastImp, 0L) / 1000;
            var nonCovU = wd.BestNonCovUHard;
            var wishReachedEnd = wd.BestHard == wishFloorLogged && (BestWishReached() || WishReachedOn(chained.Schedule, wd.BestHard));
            var covUPlateau = PolishGate.FloorShortStall && wd.BestHard <= hardFloor && nonCovU == 0;
            var kind = covUPlateau && wishOn && wishReachedEnd
                ? $"plateau+希望衝突の床=短{stallHardMs / 1000}s"
                : covUPlateau
                ? $"plateau=短{stallHardMs / 1000}s"
                : wishOn && wishReachedEnd
                    ? $"希望衝突の床=短{stallHardMs / 1000}s"
                : CpsatFloor()
                    ? $"CP-SAT の必須の最少=短{stallHardMs / 1000}s"
                : wd.StagnationWall && wd.BestNonCovUAllC3n
                    ? $"c3n壁=短{stallHardMs / 1000}s"
                    : $"通常=長{stallMs / 1000}s";
            // [3.375.2/実測で判明] 発火しなかったとき、どの条件が塞いだかを出す。
            // [3.408.0] フェーズ猶予は遅延に降格した（閾値の StallOverrideFactor 倍で上書き発火）ので、
            //   理由として挙げるのは「まだ上書き倍率にも達していない」ときだけ。
            // [3.383.0/ユーザー指示] 実測値(a/bの形)を併記する。
            var blockNote = "";
            if (!wd.StagnationFired)
            {
                var reasons = new List<string>();
                if (tChain1 - startMs <= minRunMs)
                    reasons.Add($"最短実行未達(実測{(tChain1 - startMs) / 1000}s/{minRunMs / 1000}s)");
                var effStallForLog = kind.StartsWith("通常", StringComparison.Ordinal) ? stallMs : stallHardMs;
                if (tChain1 - lastPhaseAtSearchEnd <= phaseGraceMs &&
                    tChain1 - lastImp <= effStallForLog * StallOverrideFactor)
                    reasons.Add($"現フェーズ猶予未達(実測{(tChain1 - lastPhaseAtSearchEnd) / 1000}s/{phaseGraceMs / 1000}s" +
                        "＝並列ワーカーがフェーズ名を共有し頻繁に更新されるため満たしにくい。停滞が" +
                        $"{effStallForLog * StallOverrideFactor / 1000}s に達すれば猶予に関わらず発火する)");
                if (tChain1 - lastImp <= effStallForLog)
                    reasons.Add($"停滞が閾値未満(実測{(tChain1 - lastImp) / 1000}s/{effStallForLog / 1000}s)");
                if (reasons.Count > 0) blockNote = $"・未発火の理由={string.Join("＋", reasons)}";
            }
            // 探索の後（後処理・追加精製）で改善したなら別項目として出す。探索フェーズの停滞と混ぜない。
            var afterNote = wd.LastBestImproveMs > tChain1
                ? $"・探索後も改善あり(経過{(wd.LastBestImproveMs - startMs) / 1000}s＝後処理/追加精製)"
                : "";
            var wallNote = wallProof.Checks > 0
                ? $"・c3n壁の確認{wallProof.Checks}回（生存盤面の更新のうち最良の報告と対応しないのは{wallProof.Mismatch}回）"
                : "";
            return new List<MirrorLog>
            {
                new(level: "I", tag: "Watchdog",
                    message: $"停滞監視: 最終改善=経過{Math.Max((lastImp - startMs) / 1000, 0)}s・" +
                        $"入力超えの最終改善={(lastBeatInputAtSearchEnd < 0 ? "なし" : $"経過{Math.Max((lastBeatInputAtSearchEnd - startMs) / 1000, 0)}s")}・" +
                        $"探索終了時の停滞{endStallS}s・実効閾値({kind})・" +
                        $"希望衝突の床{wishFloorLogged}={(wishReachedEnd ? "到達" : "未到達")}(best {wd.BestHard})・" +
                        $"covU床{hardFloor}={(covUPlateau ? "到達" : "未到達")}・" +
                        $"CP-SAT の必須の最少={(Volatile.Read(ref cpsatHardFloorReached) ? "到達" : "未到達")}・発火={(wd.StagnationFired ? "あり" : "なし")}" +
                        $"・反復(進捗報告ぶん・目安)=最終改善時{FmtIter(lastImpItersAtSearchEnd)}→" +
                        $"探索終了時{FmtIter(itersAtSearchEnd)}（無改善のまま約{FmtIter(itersAtSearchEnd - lastImpItersAtSearchEnd)}転・" +
                        $"総量はAdaptivePortfolioの合計iter参照）{blockNote}{afterNote}{wallNote}"),
            };
        }
        var watchdogLog = BuildWatchdogLog();

        IReadOnlyList<MirrorLog> stagnationLog = wd.StagnationFired
            ? new List<MirrorLog>
            {
                new(level: "I", tag: "EarlyStop",
                    message: $"停滞検知: 改善が無いため早期終了（予算{seconds}s中 主探索を{(tChain1 - startMs) / 1000}sで停止{(tChain1 >= searchDeadlineMs - 1_000L ? "＝探索の締切と同時で時間の節約なし" : "")}・後処理の終了{(tPost1 - startMs) / 1000}s・" +
                        $"発火時点の停滞{wd.StagnationDurationMs / 1000}s無改善{(cpsat is null ? "" : "(探索とCP-SATの両方)")}" +
                        (cpsatClockResets > 0 ? $"・CP-SAT が自分の前の解より良くなり停滞の時計を戻した{cpsatClockResets}回(最終 経過{(cpsatImprovedAt - startMs) / 1000}s)" : "") +
                        // [3.375.0] 何回転ぶん空回りしたか。ここは検索終了時のスナップショットでなく
                        //   ログ構築時点の**最新値**を読む（Kotlin原本 stagnationIters.get() -
                        //   lastBestImproveIters.get() と同じ、後処理/追加精製の改善まで反映する）。
                        (wd.StagnationIters >= 0
                            ? $"・発火までに無改善のまま約{FmtIter(wd.StagnationIters - wd.LastBestImproveIters)}転(進捗報告ぶん・目安)"
                            : "") +
                        $"・{(wd.StagnationByOverride ? $"段の切替直後の猶予中だが無改善が閾値の{StallOverrideFactor}倍を超えたので発火" : "無改善が閾値に達したので発火")}・解は最良を維持）" +
                        (Volatile.Read(ref e0Fired)
                            ? $"（必須の下限に到達＝{(CpsatFloor() ? "CP-SAT の証明" : "希望衝突の床")}{(wishFloorMode == WishFloorMode.E0B ? "・後処理の研磨を省略" : "")}）"
                            : "") +
                        // [3.281.0/A] c3n構造壁（証明つき）が短い閾値への移行理由だった場合はそれを明示。
                        (wd.StagnationWall
                            ? "（残る必須=禁止連続はForbiddenDiagが限定した手（1マス・玉突き・隣接日）では崩せないと判定。希望固定=証明相当/それ以外=探索で改善が見つかっていないだけ）"
                            : "")),
            }
            : Array.Empty<MirrorLog>();

        // [最終番兵/多重防御・3.575.0で強化, Kotlin原本] 「入力」と最終結果の2点比較だと、途中の段の改善が
        //   後段の悪化で丸ごと失われる（経緯: docs/history 3.575.0）。主要な段を全部候補にし
        //   PickBestStage で最良を選ぶ。
        //   [#41] 手動固定を崩した段は候補から外す（入力は入口で固定に合わせてあるので必ず残る）。
        var stages = new[]
        {
            new StageCandidate("入力", cappedInput, inputReport),
            new StageCandidate("探索", chained.Schedule, chained.Report),
            new StageCandidate("統合", integrated.Schedule, integrated.Report),
            new StageCandidate("後処理", refSched, refReport),
        }.Concat(cpsatStage is null ? Array.Empty<StageCandidate>() : new[] { cpsatStage }).ToArray();
        var pinSafeStages = stages.Where(c => baseProblem.HoldsManualPins(c.Sched)).ToList();
        var pinLog = stages.Where(c => !pinSafeStages.Contains(c)).Select(c => new MirrorLog(level: "W", tag: "Sentinel",
            message: $"{c.Label}の盤面が手動固定を崩していたため候補から外しました（多重防御）")).ToList();
        pinLog.AddRange(CapZeroLogs(state, baseProblem, pinSafeStages));
        var capSafeStages = ExcludeCapZeroStages(baseProblem, pinSafeStages)
            .Concat(ClearedCapZeroStages(state, baseProblem, pinSafeStages, quantitativeRangeEval)).ToList();
        pinLog.AddRange(ExtBanLogs(state, baseProblem, cappedInput, capSafeStages));
        var extSafeStages = ExcludeExtBanStages(baseProblem, cappedInput, capSafeStages)
            .Concat(RevertedExtBanStages(state, baseProblem, cappedInput, capSafeStages, quantitativeRangeEval)).ToList();
        // 規則 A（希望固定は「希望どおり」か「入力のまま」）を盤面で確かめる。各経路は手ごとに守る＝ここは多重防御（入力は必ず残る）。
        var safeStages = extSafeStages.Where(c => baseProblem.KeepsWishPins(cappedInput, c.Sched)).ToList();
        pinLog.AddRange(extSafeStages.Where(c => !safeStages.Contains(c)).Select(c => new MirrorLog(level: "W", tag: "Sentinel",
            message: $"{c.Label}の盤面が希望固定のセルを希望でない値へ変えていたため候補から外しました（多重防御）")));
        var bestStage = PickBestStage(safeStages);
        // [Android 3.727.95] 上限 0 の日を守るせいで残る必須違反は、その日に置いて減らす（必須が減り、回数固定が崩れないときだけ）。
        var tRelief0 = NowMs();
        var relief1 = DayCapHardRelief.Apply(state, bestStage.Sched, bestStage.Report, tRelief0 + DayCapReliefMs);
        // 1〜2 セルの手で減らない分は CP-SAT で（必須が減るときだけ。止める操作のあとは走らせない）。
        var reliefPhase = $"{DayCapReliefPhase} 最大{(long)DayCapCpsatReliefSec + forReliefMs / 1000}秒";
        var tReliefCp0 = NowMs();
        var reliefCp = DayCapHardRelief.ApplyCpsat(state, relief1.Schedule, relief1.Report, DayCapCpsatReliefSec, CpsatBridge.SolveThreads, optsR.Seed, Cancelled,
            onWait: () => TellAfterSearch(reliefPhase, relief1.Report));
        // ここまでの救済は必須の件数だけを見て置き換えた＝ほかの違反は増えている。減ったときは、残りの時間でその盤面を磨き直す
        //   （上限 0 の日に新しくは置かない）。最後の段から回した時間 forReliefMs は、必須が減らなかったときも磨き直しに使う。
        var lowered = reliefCp.Report.Hard < bestStage.Report.Hard;
        var reliefPolish = !lowered && forReliefMs == 0L ? null
            : CpsatResolve.Polish(state, baseProblem, reliefCp.Schedule, reliefCp.Schedule, reliefCp.Report,
                (lowered ? tReliefCp0 + (long)(DayCapCpsatReliefSec * 1000) - NowMs() : 0L) + forReliefMs, optsR.Seed, Cancelled,
                onWait: () => TellAfterSearch(reliefPhase, reliefCp.Report));
        // 1〜2 セルの手のあとで盤面が変わったなら、もう一度その手を見る（時間切れの取りこぼしと、残りを止めている回数固定を確かめる）。
        var reliefLast = reliefCp.Report.Hard >= relief1.Report.Hard && reliefPolish?.Took != true ? relief1
            : DayCapHardRelief.Apply(state, reliefPolish?.Board ?? reliefCp.Schedule, reliefPolish?.Report ?? reliefCp.Report, NowMs() + DayCapReliefMs, pinBase: bestStage.Sched);
        // 救済しても元の表（上限 0 の日の勤務を残した版）より必須が多いときだけ、元の表へ戻る。残すのは必須違反を防ぐ分だけ。
        var relief = reliefLast;
        var keptInput = false;
        if (V6NativeOptimizer.DayCapKeptBaseline(state, normInput, reliefLast.Report, quantitativeRangeEval) is { } ik
            && baseProblem.HoldsManualPins(ik.Schedule) && baseProblem.KeepsExtWishBan(cappedInput, ik.Schedule) && baseProblem.KeepsWishPins(cappedInput, ik.Schedule))
        {
            var (trimmed, trimmedReport) = DayCapHardRelief.Trim(state, ik.Schedule, ik.Report);
            relief = new DayCapHardRelief.Result(trimmed, trimmedReport, new());
            keptInput = true;
        }
        var tRelief1 = NowMs();
        var finalSched = relief.Schedule;
        var finalReport = relief.Report;
        // 所要時間は救済まで含める（終わり方の「使った時間」と同じ終わり）。予算超過は救済の前の枠で見る＝救済は枠の外に置いた段。
        var overBudget = tExtra1 - startMs > budgetMs + postReserveFixedMs;
        var timingLog = new MirrorLog(
            level: overBudget ? "W" : "I",
            tag: "TIME",
            message: $"総{SecF(tRelief1 - startMs)}s (予算{seconds}s＋後処理{PostReserveSec}s＋玉突き{ChainReserveSec}s{(overBudget ? " 超過" : "")}): " +
                $"探索{SecF(tFirst1 - tFirst0)}s + 連鎖{SecF(tChain1 - tFirst1)}s + 統合{SecF(tIntegration1 - tChain1)}s + " +
                $"後処理{SecF(tPost1 - tIntegration1)}s + 他の案からの仕上げ{SecF(tSeesaw1 - tPost1)}s + 組の解き直し{SecF(tExtra0 - tSeesaw1)}s + 追加精製{SecF(tExtra1 - tExtra0)}s + 上限0の日の救済{SecF(tRelief1 - tRelief0)}s " +
                $"/ workers設定{effWorkers} " +
                (opts.Algorithm == V6Algorithm.V5
                    ? $"SAチェーン{effWorkers}本"
                    : $"実効仮説{effHypotheses}{(effHypotheses < plannedHypotheses ? $"（設定{plannedHypotheses}をコア数まで縮小）" : "")}"));
        var timeSummary = new TimeSummary(tRelief1 - startMs,
            new[] { ("探索", tFirst1 - tFirst0), ("連鎖", tChain1 - tFirst1), ("統合", tIntegration1 - tChain1),
                ("後処理", tPost1 - tIntegration1), ("他の案からの仕上げ", tSeesaw1 - tPost1), ("組の解き直し", tExtra0 - tSeesaw1), ("追加精製", tExtra1 - tExtra0), ("上限0の日の救済", tRelief1 - tRelief0) },
            (post.PassMs ?? new Dictionary<string, long>()).OrderByDescending(kv => kv.Value).Take(TimePostTopN)
                .Where(kv => kv.Value >= 1000L).Select(kv => (kv.Key, kv.Value)).ToList(),
            overBudget);
        var reliefLog = new[]
        {
            DayCapHardRelief.LogLine(state, bestStage.Sched, bestStage.Report.Hard, finalSched, finalReport.Hard,
                reliefCp.LeastPlaced && relief.Placed.Count == 0 && !keptInput, reliefCp.LeastHard && !keptInput),
            relief.PinHold is { } held ? DayCapHardRelief.PinHoldLine(finalReport.Hard, held) : null,
        }.Where(m => m is not null).Select(m => new MirrorLog(level: "W", tag: "上限0の日", message: m!)).ToList();
        if (reliefPolish is not null) reliefLog.Add(new MirrorLog(level: "I", tag: "上限0の日", message: "救済のあとの磨き直し: " + reliefPolish.Line));
        // CP-SAT の下限は CP-SAT の定義域（探索と同じ置ける値＋入力の値）の盤面についての値＝外れた盤面（上限 0 の日に置いた最終段など）には
        //   当てはまらないので、根拠に使わない。
        var boundApplies = cpsatSnap is not null && CpsatCoRun.InDomain(baseProblem, cappedInput, finalSched);
        var boundSummary = cpsatSnap is { HardBound: >= 0 } bs && boundApplies
            ? new BoundSummary(bs.HardBound, bs.HardProven, bs.WeightedBound, finalReport.WeightedScore,
                finalReport.Hard == bs.HardBound ? CpsatCoRun.Gap(finalReport.WeightedScore, bs.WeightedBound) : null, cpsatGapHit, CapDays: baseProblem.DayCapZero is not null)
            : null;
        var cpsatLog = new List<MirrorLog>();
        if (cpsatSnap is not null) cpsatLog.Add(new MirrorLog(level: "I", tag: "CP-SAT", message: CpsatLogLine(cpsatSnap, boundSummary, cpsatStage, chained.Report, outOfDomain: !boundApplies)));
        if (cpsat?.Lingered == true) cpsatLog.Add(new MirrorLog(level: "W", tag: "CP-SAT", message: "併走の CP-SAT が止める合図から 10 秒で止まらなかった"));
        if (CpsatBridge.UnavailableReason is { } whyNot) cpsatLog.Add(new MirrorLog(level: "W", tag: "CP-SAT", message: $"CP-SAT を使えないため、探索だけで作成した（{whyNot}）"));
        // [レビュー修正/3.575.0, Kotlin原本] 全段が同値（無改善）のときも Aggregate は最初の候補（入力）を
        //   残す＝label が「後処理」でなくなるが、これは退化ではないので警告しない。実際に refReport
        //   （後処理の最終値）が bestStage より悪いとき（= CheckResultWorse が非null）だけ多重防御ログを出す。
        var regression = bestStage.Label != "後処理" ? CheckResultWorse(bestStage.Report, refReport) : null;
        // 採用した盤面が後処理の盤面でないのに、後処理より良くて regression が立たない場合（後処理の段が上限0・手動固定で
        //   候補から外れたとき）も、後処理系の行は採用していない盤面の観測。どの段を採ったかを名指しして目印を付ける。
        var staleWithoutRegression = regression == null && bestStage.Label != "後処理" && !finalSched.ContentDeepEquals(post.Schedule);
        IReadOnlyList<MirrorLog> adoptedLog = staleWithoutRegression
            ? new List<MirrorLog> { new(level: "I", tag: "UnifiedCheck",
                message: $"採用した勤務表={bestStage.Label}（HARD={finalReport.Hard} 合計={finalReport.Total}）。以降の後処理系の行・違反詳細は採用していない盤面の観測") }
            : Array.Empty<MirrorLog>();
        IReadOnlyList<MirrorLog> sentinelLog = regression != null
            ? new List<MirrorLog>
            {
                new(level: "W", tag: "Sentinel",
                    message: $"後処理結果が{bestStage.Label}より悪化を検知したため{bestStage.Label}を採用しました（多重防御）: {regression}"),
                // [N3] ログ末尾には棄却盤面(post)の UnifiedCheck/診断行が履歴として残るため、採用した
                //   勤務表の集計を明示して読者の取り違えを防ぐ。
                new(level: "I", tag: "UnifiedCheck",
                    message: $"採用した勤務表の集計: HARD={finalReport.Hard} 合計={finalReport.Total}（直近のUnifiedCheck行・違反詳細は棄却盤面の診断）"),
            }
            : Array.Empty<MirrorLog>();

        // [3.356.0/ユーザー指示] 詳細設定の調整トグルがその実行で実際に何をしたかを1行で開示する。
        //   このC#移植には native/parity 層が無いため nativeOn/parityOn は常に false で呼ぶ
        //   （クラス doc comment 参照）。
        // [配線注意, Kotlin原本のPostOptimizationParamsに相当するものが無い] RunPostOptimizationは
        //   QuantitativeRangeEval以外を既定のPostOptimizationParamsで呼ぶため、CountChainEnabled等と同じくPolishGate
        //   を直接読む（実際にRunPostOptimizationが使った値と一致する。LnsAdaptiveのみUIトグルが無く
        //   PostOptimizationParamsの既定値trueをそのまま反映）。
        var tuningLog = new MirrorLog(level: "I", tag: "設定の効き",
            message: TuningTelemetry.Summary(nativeOn: false, parityOn: false, softPolishOn: softPolish,
                combineExhaustPairs: PolishGate.CombineExhaustPairs, lnsAdaptive: true,
                aptFairSoftTolerance: PolishGate.EffectiveAptFairSoftTolerance, countChainPolish: PolishGate.CountChainPolish));

        // [3.288.0/ログ強化=状態軸] 「本当に改善可能な制約が残るか」を最終盤面で1行に集約。
        //   残った族を ①壁（もう直せない: 構造的covU下限・崩せないc3n。根拠は括弧の中）
        //   ②まだ狙える（追えば減る見込み）に仕分ける。
        List<MirrorLog> BuildResidualLog()
        {
            var bd = finalReport.Breakdown;
            var infeasLearned = chained.InfeasibleFamilies;
            // 禁止の並びの壁は最終盤面を診断する（約 20 ms）。「証明済み」は全セルが希望・手動固定の並びだけ。それ以外は試した手の範囲の話で、
            //   ほかの人や別の日と組み合わせる手まで探すのは結果を画面へ出した後（V6PortAnalyzer.ConfirmForbiddenWalls）。
            ForbiddenRunDiagnosis? c3nDiag = null;
            if (wd.BestNonCovUAllC3n) { try { c3nDiag = V6PortAnalyzer.DiagnoseForbiddenRuns(state, finalSched); } catch (Exception) { } }
            var c3nWall = c3nDiag is not { AllBlocked: true } ? null : c3nDiag.AllBlockedCertified ? "証明済みの壁" : "試した手では崩せない";
            var walls = new List<string>();
            var tried = false;   // 壁のうち、試した手の範囲でしか言えないものがある
            var open = new List<string>();
            // [3.375.0/実機ログ起因] 構造床は族ループより先に計算する。open 側から差し引くため。
            var weeklyNow = bd.GetValueOrDefault("weekly", 0);
            var weeklyWall = weeklyNow <= 0 ? 0 : Math.Min(weeklyNow, TryOrZero(() =>
            {
                var pw = ScheduleUtil.CachedProblem(state);
                var cw = ScheduleUtil.CountMatrix(pw, finalSched);
                var f = 0;
                for (var i = 0; i < pw.S; i++)
                    for (var k = 0; k < pw.K; k++)
                        f += ScheduleUtil.WeeklyFloorOfCount(cw[i][k]);
                return f;
            }));
            var personalFloor = TryOrZero(() => V6SanityPort.StructuralPersonalFloor(ScheduleUtil.CachedProblem(state)));
            var aptHighNow = bd.GetValueOrDefault("apt", 0) + bd.GetValueOrDefault("high", 0);
            // apt+high の床は2族の和に対して立つ（片方だけには割り振れない）ので、床が立つときは
            //   open 側もまとめて "apt+high" の1項目として残りを出す。
            var personalWall = personalFloor > 0 && aptHighNow > 0 ? Math.Min(personalFloor, aptHighNow) : 0;
            var covUNow = bd.GetValueOrDefault("covU", 0);
            var covUFloor = hardFloor > 0 && covUNow >= 1 && covUNow <= hardFloor ? covUNow : 0;
            CoverageDiagnosis? covUDiag = null;
            if (covUNow > 0) { try { covUDiag = V6PortAnalyzer.DiagnoseCoverage(state, finalSched, finalReport); } catch (Exception) { } }
            var covUBlocked = covUDiag == null ? 0 : CovUBlockedAmount(covUDiag);
            var covUSearchMiss = covUDiag?.Shortfalls.Where(s => s.Verdict == CoverageVerdict.Fixable && s.BlockedNow && s.SearchMiss).Sum(s => s.Miss) ?? 0;
            var covUWall = CovUStructuralWall(covUNow, hardFloor, covUBlocked);
            // 希望どうしの衝突（希望を1件取り消すまで c3n/c3w か pref が必ず残る）。族別に open から差し引く。
            IReadOnlyDictionary<string, int> selfConflict;
            try { selfConflict = V6SanityPort.WishConflictHard(ScheduleUtil.CachedProblem(state), finalSched); }
            catch (Exception) { selfConflict = new Dictionary<string, int>(); }
            // [3.653.0] 手動固定のセルにある拡張希望の違反は、最適化器が変えない＝もう直せない側（仕様: 自動では外さない）。
            var extPinned = TryOrZero(() =>
            {
                var pe = ScheduleUtil.CachedProblem(state);
                var c = 0;
                for (var i = 0; i < pe.S; i++)
                    for (var j = 0; j < pe.T; j++)
                        if (pe.Pin[i][j] >= 0 && pe.ExtWishBanned(i, j, finalSched[i][j])) c++;
                return c;
            });
            // 回避の並び（c3mn）が希望だけでできている窓も、希望を取り消すまで残る（要調整）。
            var avoidSelf = TryOrZero(() => V6SanityPort.WishAvoidSoft(ScheduleUtil.CachedProblem(state), finalSched));
            // 期間の制約（c1）のうち、固定のセルを変えない限り足りない窓（希望を調整するまで残る）。
            var c1Wall = Math.Min(bd.GetValueOrDefault("c1", 0), TryOrZero(() => V6SanityPort.WishC1Floor(ScheduleUtil.CachedProblem(state), finalSched)));
            // [Android 3.727.98] 人員過剰（covO）のうち、希望の人数だけで日の上限人数を超える分（希望を調整するまで残る）。
            var covOWall = Math.Min(bd.GetValueOrDefault("covO", 0), TryOrZero(() => V6SanityPort.WishCovOExcess(ScheduleUtil.CachedProblem(state)).Values.Sum(v => v.Over)));
            // [Android 3.727.86] 個人の上限（high）のうち、希望の固定だけで上限を超える回数。
            var highWall = Math.Min(bd.GetValueOrDefault("high", 0), TryOrZero(() => V6SanityPort.WishHighFloor(ScheduleUtil.CachedProblem(state), finalSched)));
            var avoidShown = 0;
            var selfConflictShown = new List<(string Key, int N)>();
            foreach (var key in MirrorKeys.All)
            {
                var n0 = bd.GetValueOrDefault(key, 0);
                if (n0 <= 0) continue;
                if (personalWall > 0 && (key == "apt" || key == "high")) continue;   // 下でまとめて出す
                var structural = key == "c3n" ? c3nWall : null;
                var self = Math.Min(n0, selfConflict.GetValueOrDefault(key, 0));
                if (self > 0) selfConflictShown.Add((key, self));
                // 希望どうしの衝突は壁より先に名指しする（直し方＝希望を1件取り消す、が分かる方を優先）。
                if (structural != null)
                {
                    if (n0 - self > 0) { walls.Add($"{key} {n0 - self}件({structural})"); tried |= !c3nDiag!.AllBlockedCertified; }
                    continue;
                }
                if (key == "c3mn") avoidShown = Math.Min(n0, avoidSelf);
                var n = key switch
                {
                    "weekly" => n0 - weeklyWall,
                    "covU" => n0 - covUWall,
                    "extWish" => n0 - Math.Min(n0, extPinned),
                    "c3mn" => n0 - avoidShown,
                    "c1" => n0 - c1Wall,
                    "high" => n0 - highWall,
                    "covO" => n0 - covOWall,
                    _ => n0,
                } - self;
                if (n > 0) open.Add($"{key} {n}件");
            }
            if (selfConflictShown.Count > 0)
                walls.Add($"希望と禁止の衝突 {selfConflictShown.Sum(it => it.N)}件(" +
                    string.Join("・", selfConflictShown.Select(it => $"{it.Key} {it.N}")) + "＝希望を1件取り消すまで解消しない)");
            if (avoidShown > 0) walls.Add($"希望どうしの回避の並び c3mn {avoidShown}件(希望を1件取り消すまで解消しない)");
            if (covUWall > 0)
            {
                // 床が全部を覆うときだけ従来どおり「構造的下限」（供給不足）と名乗る。それ以外は
                //   「担当者は居るが いまの希望では動かせない」＝データ側で希望を1件調整すれば動きうる、を明示。
                var why = covUFloor >= covUNow ? "構造的下限" : CovUWallWhy(covUWall, covUSearchMiss);
                tried |= covUFloor < covUNow && covUSearchMiss > 0;
                walls.Add($"covU {covUWall}件({why})");
            }
            // [3.354.0/実機ログ起因] apt と high は「個人の担当構成」から下限が立つ。
            // [3.355.0] weekly も同型: 回数が7の倍数でないぶんは配置では消せない。
            if (weeklyWall > 0) walls.Add($"weekly のうち{weeklyWall}件(回数が7の倍数でない＝配置では消せない)");
            if (extPinned > 0) walls.Add($"extWish のうち{extPinned}件(手動固定のセル＝自動では変えない)");
            if (covOWall > 0) walls.Add($"covO のうち{covOWall}件(希望の人数だけで日の上限人数を超える＝希望か上限を調整するまで解消しない)");
            if (highWall > 0 && personalWall <= 0) walls.Add($"high のうち{highWall}件(希望の固定だけで個人の上限を超える＝希望か上限を調整するまで解消しない)");
            if (c1Wall > 0) walls.Add($"c1 のうち{c1Wall}件(窓の中が希望・固定で埋まり足りない＝希望を調整するまで解消しない)");
            if (personalWall > 0)
            {
                walls.Add($"apt+high のうち{personalWall}件(個人の担当構成＝データ側)");
                var rest = aptHighNow - personalWall;
                if (rest > 0) open.Add($"apt+high {rest}件");
            }
            var wallTxt = walls.Count == 0 ? "なし" : string.Join(" / ", walls);
            var openTxt = open.Count > 0 ? string.Join(" / ", open) : tried ? "なし（試した手の範囲）" : "なし＝これ以上は追っても減りません";
            // 採用盤面の必須を「希望どうしのぶつかり（希望を1件取り消すまで消えない）」と「それ以外」に分ける（表示・計測用）。
            var hardWishFloor = V6SanityPort.WishConflictHardShare(selfConflict, bd, finalReport.Hard);
            // HF63 の推定は探索中の履歴（解除済みも含む）で、最終盤面がいま直せないことの根拠ではない。
            var learnedNote = infeasLearned.Count == 0 ? ""
                : $" ／ 探索中に充足困難と推定した履歴: {string.Join(",", infeasLearned.OrderBy(x => x, StringComparer.Ordinal))}";
            var pinHoldNote = relief.PinHold is { } ph ? $" ／ 回数固定をゆるめれば必須 {finalReport.Hard}→{ph.HardIf}（「上限0の日」の行）" : "";
            return new List<MirrorLog>
            {
                new(level: "I", tag: "残存分析", message: $"もう直せない: {wallTxt} ／ まだ狙える: {openTxt}" + learnedNote + pinHoldNote),
                new(level: "I", tag: "必須内訳", message: $"必須 {finalReport.Hard}件 = 希望どうしのぶつかり {hardWishFloor}件 + それ以外 {finalReport.Hard - hardWishFloor}件"),
            }.Concat(TierKeyLog()).ToList();
        }
        // [Android 3.727.36、#50 P1] 重みを使わない比べ方の鍵を並べて出すだけ（採否には使わない）。
        IEnumerable<MirrorLog> TierKeyLog()
        {
            try { return new[] { new MirrorLog(level: "I", tag: "段の鍵", message: TierObjective.LogLine(TierObjective.Key(ScheduleUtil.CachedProblem(state), finalSched, finalReport))) }; }
            catch (Exception e)
            {
                var msg = e.Message.Length > 120 ? e.Message[..120] : e.Message;
                return new[] { new MirrorLog(level: "W", tag: "段の鍵", message: $"段の鍵を出せませんでした（{e.GetType().Name}: {msg}）。採否には影響しません") };
            }
        }
        var residualLog = BuildResidualLog();

        // [3.387.0/3.388.0] 並行アクセスの実レースは実機でしか確かめられない、と記録してきた項目の
        //   唯一の実測点。publishLiveBest の CAS が再試行した回数＝別スレッドと同時に publish が
        //   起きた回数。0 のときは出さない。
        var contentionCount = V6NativeOptimizer.LiveBestContentionCount();
        IReadOnlyList<MirrorLog> contentionLog = contentionCount <= 0
            ? Array.Empty<MirrorLog>()
            : new List<MirrorLog>
            {
                new(level: "W", tag: "LiveBestContention",
                    // [3.388.0/外部レビュー] 主張を観測の範囲へ戻す。この数は CAS の再試行回数＝
                    //   「複数ワーカーが同時に途中最良を publish した回数」であって、3.385.0 が直した
                    //   特定の交錯そのものを数えてはいない。非ゼロは必要条件であって十分条件ではない。
                    message: $"途中最良の同時publish: {contentionCount}回（複数ワーカーが同時に最良を更新した回数。" +
                        "3.385.0 で直した競合が成立しうる条件が実機で揃っている＝0 なら揃っていない）"),
            };

        // [3.378.0/実機ログ起因・デバッグ用] 段をまたいだスコアの収支を1行で追えるようにする。
        //   各段の**採用値**を同じ物差しで並べる。keep-best は hard→weightedScore→total の順なので
        //   重みも出す＝「total は同じなのに採用された」が矛盾でなく weighted の改善だと読めるようにする。
        List<MirrorLog> BuildLedgerLog()
        {
            var stages = new List<(string Name, ViolationReport R)>
            {
                // [ローカル関数のキャプチャ由来のNRT警告対策] inputReport は Check() の非null戻り値で
                //   再代入されない（532/534/543行と同一の値）が、ローカル関数からのキャプチャでは
                //   フロー絞り込みが宣言時の注釈へ保守的に戻るため CS8619 が出る。null許容演算子で解消。
                ("入力", inputReport!),
                ("探索", chained.Report),
                ("統合", integrated.Report),
                ("後処理", post.Report),
                ("追加精製", refReport),
                (bestStage.Label == "後処理" ? "採用" : $"採用(=" + bestStage.Label + ")", finalReport),
            };
            if (cohortRan) stages.Insert(4, ("組の解き直し", cohortReport));
            if (seesawLog.Count > 0) stages.Insert(4, ("他の案からの仕上げ", seesawReport));
            var sb = new StringBuilder("スコア収支（各段の採用値・必須/合計/重み）: ");
            ViolationReport? prev = null;
            var idle = new List<string>();
            for (var idx = 0; idx < stages.Count; idx++)
            {
                var st = stages[idx];
                if (idx > 0) sb.Append(" → ");
                var w = st.R.WeightedScore;
                sb.Append($"{st.Name} {st.R.Hard}/{st.R.Total}/w{(long)w}");
                var p = prev;
                if (p != null)
                {
                    var dt = st.R.Total - p.Total;
                    var dw = w - p.WeightedScore;
                    if (dt == 0 && Math.Abs(dw) < 0.5)
                    {
                        sb.Append("(±0)"); idle.Add(st.Name);
                    }
                    else
                    {
                        sb.Append(dt > 0 ? $"(合計+{dt}" : $"(合計{dt}");
                        if (Math.Abs(dw) >= 0.5) sb.Append(dw > 0 ? $"・重み+{(long)dw}" : $"・重み{(long)dw}");
                        sb.Append(")");
                    }
                }
                prev = st.R;
            }
            // 「時間を使ったのに1点も動かなかった段」を名指しする（どこを削れるかの判断材料）。
            // [3.379.0/レビュー] 探索も対象に入れる。
            var ms = new Dictionary<string, long>
            {
                ["探索"] = tChain1 - tFirst0,
                ["統合"] = tIntegration1 - tChain1,
                ["後処理"] = tPost1 - tIntegration1,
                ["他の案からの仕上げ"] = tSeesaw1 - tPost1,
                ["組の解き直し"] = tExtra0 - tSeesaw1,
                ["追加精製"] = tExtra1 - tExtra0,
            };
            var wasted = idle
                .Where(n => ms.TryGetValue(n, out var v) && v >= 1_000)
                .Select(n => $"{n}{ms[n] / 1000}s")
                .ToList();
            if (wasted.Count > 0) sb.Append($" ／ 変化なしに費やした段: {string.Join("・", wasted)}");
            return new List<MirrorLog> { new(level: "I", tag: "スコア収支", message: sb.ToString()) };
        }
        var ledgerLog = BuildLedgerLog();

        // post.report.logs = [HF80/67/66/70 logs + POST timing + UnifiedViolationChecker logs]。
        // post.logs は post.report.logs の部分集合なので両方足すと重複する → post.report.logs のみ使う。
        // 終わり方の要約（画面の説明用）。種別は StopKindOf。採否・探索には使わない。ログにも同じ値を 1 行出す＝画面の説明を後から照合できる。
        var stopSummary = BuildStopSummary();
        StopSummary BuildStopSummary()
        {
            var nonCovU = wd.BestNonCovUHard;
            var wishReachedEnd = wd.BestHard == wishFloorLogged && (BestWishReached() || WishReachedOn(chained.Schedule, wd.BestHard));
            // 発火しても探索が締切まで走った（発火が締切の直前で、離脱の確認窓のあいだに締切が来た）なら時間は節約されていない＝締切どおりの終わり方（Android 3.727.129）
            // ギャップが 1% 以下になって探索を終えた回も早く終えた回。必須は証明済みの最少と同じ件数＝説明は証明の床。
            var gapEnded = cpsatGapHit && tChain1 < searchDeadlineMs - 1_000L;
            var fired = (wd.StagnationFired && tChain1 < searchDeadlineMs - 1_000L) || gapEnded;
            // 壁で止まったときだけ最終盤面を診断する（約 20 ms）。
            bool WallCertified()
            {
                try { return V6PortAnalyzer.DiagnoseForbiddenRuns(state, finalSched).AllBlockedCertified; }
                catch (Exception) { return false; }
            }
            var kind = StopKindOf(fired, reliefCut: finalReport.Hard < bestStage.Report.Hard, floorProven: gapEnded || CpsatFloor(),
                covUFloor: PolishGate.FloorShortStall && wd.BestHard <= hardFloor && nonCovU == 0,
                wishFloor: wishOn && wishReachedEnd, wall: wd.StagnationWall && wd.BestNonCovUAllC3n, WallCertified);
            return new StopSummary(fired, kind, (int)((NowMs() - startMs) / 1000), seconds,
                (int)(Math.Max(0L, tChain1 - lastImpAtSearchEnd) / 1000), finalReport.Hard, PinHold: relief.PinHold,
                ProvenHard: kind == StopKind.HardFloorProven ? (int?)cpsatSnap?.HardBound : null, CapDays: baseProblem.DayCapZero is not null);
        }
        var stopLog = new MirrorLog(level: "I", tag: "StopSummary",
            message: $"終わり方: {KotlinName(stopSummary.Kind)}（早期終了={(!stopSummary.EarlyStop ? "なし" : cpsatGapHit ? $"あり・ギャップ {(int)(CpsatGapStop * 100)}% 以下" : "あり・停滞")}）・使用{stopSummary.UsedSec}s／予算{stopSummary.BudgetSec}s" +
                $"・探索終了時の無改善{stopSummary.StalledSec}s・必須{stopSummary.RemainingHard}件{(stopSummary.ProvenHard is { } ph0 ? $"（上限 0 の日に置かない範囲の最少 {ph0}件を証明）" : "")}");
        static string KotlinName(StopKind k) => k switch
        {
            StopKind.Deadline => "DEADLINE", StopKind.PlateauFloor => "PLATEAU_FLOOR", StopKind.WishFloor => "WISH_FLOOR",
            StopKind.HardFloorProven => "HARD_FLOOR_PROVEN",
            StopKind.C3nWallCertified => "C3N_WALL_CERTIFIED", StopKind.C3nWallEmpirical => "C3N_WALL_EMPIRICAL", _ => "NORMAL_STALL",
        };
        var logs = new List<MirrorLog> { timingLog, budgetPlanLog, tuningLog };
        // [3.694.0] 容認採用の内訳（族・前後・差）。「設定の効き」の件数と同じ源（TuningTelemetry）を読む。終端を通った実行だけに出る。
        logs.AddRange(TuningTelemetry.ToleratedLines().Select(m => new MirrorLog(level: "I", tag: "容認採用", message: m)));
        logs.AddRange(cappedLog);
        logs.AddRange(pinLog);
        // [MAGI-021/022, Android 3.727.46] 採否は必須の件数で比べる＝入れ替わり（例: 人員不足 1 を解いて禁止連続 1）は件数で見えない。採否は変えずログに出す。
        logs.AddRange(IdentitySwapLog(state, inputReport, finalReport));
        logs.AddRange(reliefLog);
        logs.AddRange(cpsatLog);
        logs.AddRange(adoptedLog);
        logs.AddRange(sentinelLog);
        logs.AddRange(integrationLog);
        logs.AddRange(seesawLog);
        logs.AddRange(cohortLog);
        logs.AddRange(extraLog);
        logs.AddRange(watchdogLog);
        logs.AddRange(contentionLog);
        logs.AddRange(ledgerLog);
        logs.AddRange(residualLog);
        logs.AddRange(stagnationLog);
        logs.Add(stopLog);
        logs.AddRange(gate.Logs);
        logs.AddRange(first.PhaseLogs);
        if (!ReferenceEquals(chained, first)) logs.AddRange(chained.PhaseLogs);
        logs.AddRange(AnnotateStaleLogsIfRegressed(post.Report.Logs, regression ?? (staleWithoutRegression ? "" : null)));

        // [3.327.0/外部レビュー High1] post の診断（C1頭打ち・回数固定の却下記録）は post.schedule を
        //   観測した結果。finalSched はこのあと ExtraRefine で差し替わる（refSched）か、最終番兵で入力へ
        //   戻る（cappedInput）ことがある。盤面が一致するときだけ診断を通す。
        var postForResult = finalSched.ContentDeepEquals(post.Schedule) ? post : null;
        // 交換の候補はシーソーの時点の本命と比べて選んだ＝最終の本命（追加精製・最終番兵の後）と比べ直し、必須が違うか優越されるものは外す。
        var finalTradeoffs = seesawTradeoffs.Where(t =>
        {
            var r = UnifiedViolationChecker.Check(state, t);
            return r.Hard == finalReport.Hard && !SeesawRelink.Dominates(finalReport, r) && !SeesawRelink.SameBreakdown(r, finalReport);
        }).ToList();
        // [レビュー第7弾 2026-09-04] 停止は**必ず例外で**返す。各段は IsCancellationRequested を締切と同列の
        //   「止まる条件」にしているため、停止要求のあとも keep-best の盤面を持って正常終了まで来られる。
        //   ViewModel は OperationCanceledException で「直前の勤務表を保持」へ分岐する設計なので、ここで正常に
        //   返すと停止したのに「完了」として途中盤面が採用される。終端で必ず確認する（Android と同時）。
        cancellationToken.ThrowIfCancellationRequested();
        return new ActionResult(finalSched, finalReport with { Logs = logs }, $"optimize:{label.Tech}", busy, logs, postForResult,
            // 交換の候補を先に、空いた枠（最大 3）を探索の他の案で埋める（Android 3.727.43）。
            Alternatives: finalTradeoffs.Count == 0 ? chained.Alternatives
                : finalTradeoffs.Concat(chained.Alternatives).Where(a => !a.ContentDeepEquals(finalSched)).DistinctBy(a => new BoardKey(a)).Take(SeesawRelink.MaxTradeoffs).ToList(),
            CapZero: capZero, Stop: stopSummary, Time: timeSummary, PinBlocks: MergedPinBlocks(postForResult?.PinBlocks, relief.PinBlocks), Bound: boundSummary);
    }

    private sealed class StopOnDispose : IDisposable
    {
        private readonly CpsatCoRun? _run;
        public StopOnDispose(CpsatCoRun? run) { _run = run; }
        public void Dispose() => _run?.RequestStop();
    }

    /// <summary>CP-SAT の結果の 1 行（下限・証明・ギャップ・CP-SAT の最良と探索の最良の比較、Kotlin <c>cpsatLogLine</c>）。</summary>
    internal static string CpsatLogLine(CpsatCoRun.Snapshot s, BoundSummary? b, StageCandidate? stage, ViolationReport searchBest, bool outOfDomain = false)
    {
        var hard = $"必須の下限 {s.HardBound}{(s.HardProven ? "（最少と証明）" : "（未証明）")}";
        var weight = s.WeightedBound >= 0 ? $"重みの下限 {s.WeightedBound}（fair 込み）" : "重みの下限なし";
        var gap = outOfDomain ? "ギャップ —（採用した勤務表は下限を出した範囲の外＝上限 0 の日に置いたなど。比べない）"
            : b?.Gap is { } g ? $"採用した勤務表とのギャップ {(g * 100).ToString("0.0", CultureInfo.InvariantCulture)}%" : "ギャップ —（必須の件数が下限と違う）";
        var own = stage is null ? "CP-SAT の解なし"
            : $"CP-SAT の最良 必須{stage.Report.Hard}・重み{(long)stage.Report.WeightedScore}（探索の最良 必須{searchBest.Hard}・重み{(long)searchBest.WeightedScore}" +
              (UnifiedViolationChecker.BetterReport(stage.Report, searchBest) ? "より良い＝統合の起点に採用）" : "）");
        return $"{hard}・{weight}・{gap}・{own}" + (b?.StoppedByGap == true ? $"・ギャップ {(int)(CpsatGapStop * 100)}% 以下で探索を早く終えた" : "");
    }
}
