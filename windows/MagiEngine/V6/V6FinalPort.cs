using System.Globalization;
using System.Text.RegularExpressions;
using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>
/// Final bridge for App-level handlers (ported from Kotlin's <c>V6FinalPort</c> object).
///
/// V6 Web originally kept many behaviors inside React App methods instead of standalone worker
/// functions: <c>handleSmartInitial</c>, <c>handleCheck</c>, <c>handleOptimize</c>, busy-detail
/// construction, the impossible-wish gate, algorithm labels, and post-optimization HF80/HF67/
/// HF66/HF70 chaining. The Kotlin/Android port kept this as a single object so
/// ViewModel/Compose could call the same workflow without WebView; this C# port preserves that.
///
/// [phase 4 minimal slice] Only the entry points that do not depend on the search/polish engine
/// were ported first: <see cref="BuildBusyDetail"/>, <see cref="ConfirmDespiteImpossibleWishes"/>,
/// <see cref="HandleSmartInitial"/>, <see cref="HandleCheck"/> (this file).
///
/// [phase 7 piece 6, <c>V6FinalPort.AlgorithmPlan.cs</c>] <c>MAX_OPTIMIZE_SEC</c>/<c>AlgorithmLabel</c>/
/// <c>OptimizationPlan</c>/<c>optimizationPlan</c>/<c>getAlgorithmLabel</c> are now ported (this
/// class is <c>partial</c> to accommodate that file, and future pieces of this phase).
///
/// <c>watchdogStagnationFired</c>/<c>effectiveStallMs</c>/<c>normalStallMs</c> are now ported in
/// <c>V6FinalPort.Watchdog.cs</c>. <c>covUBlockedAmount</c>/<c>covUStructuralWall</c>/<c>fmtIter</c>/
/// <c>checkResultWorse</c> are now ported in <c>V6FinalPort.Tail.cs</c> (piece 17).
///
/// [phase 7 piece 18, <c>V6FinalPort.HandleOptimize.cs</c>] <c>handleOptimize</c> itself — the
/// ~740-line core orchestration — is now ported. This was the last member of <c>V6FinalPort.kt</c>;
/// <c>MagiEngine</c> is now functionally complete end-to-end with zero WinUI3 code, matching the
/// migration plan's stated completion point for phase 7's engine-side scope (CSV I/O,
/// <c>ScheduleCsvBridge.kt</c>, remains separately tracked within this phase — see that file's own
/// doc comment for status).
///
/// [async 移植上の判断] Kotlin's <c>suspend fun ... = withContext(Dispatchers.Default) { ... }</c>
/// here is purely "run this CPU-bound work off the caller's (typically UI) thread" — it is not
/// genuine asynchronous I/O. <see cref="MagiEngine"/> has no async I/O at this phase, so
/// <see cref="HandleSmartInitial"/>/<see cref="HandleCheck"/> are plain synchronous methods; a
/// future UI layer (phase 9+) can wrap a call in <c>Task.Run(...)</c> if it needs to offload from
/// its own UI thread. This does not constrain phase 5's harder problem (translating the
/// *concurrent*, cancellable, multi-worker coroutines in <c>V6NativeOptimizer</c> to TPL), which
/// is a different concern from this "just move synchronous work off-thread" pattern.
/// </summary>
public static partial class V6FinalPort
{
    /// <summary>
    /// Faithful port of Kotlin's <c>BusyDetail</c> data class. <c>Base</c> and <c>StartedAt</c>
    /// mirror Kotlin defaults that reference another parameter / call a function
    /// (<c>val base: String = algorithm</c>, <c>val startedAt: Long = System.currentTimeMillis()</c>)
    /// — values C# cannot express as compile-time-constant default *parameters*, so they are
    /// declared as body-level <c>init</c> properties whose initializers run in the primary
    /// constructor and may reference its parameters (the same technique already used for
    /// <see cref="ViolationReport"/>'s <c>CellFamilies</c>/etc. null-coalescing defaults).
    /// </summary>
    public sealed record BusyDetail(
        string Algorithm,
        string ProblemSize,
        string ConstraintCount,
        string Subtitle = "",
        string PhaseDesc = "",
        string ExpectedSec = "",
        string EstimatedIter = "",
        bool UiFrozen = false)
    {
        public string Base { get; init; } = Algorithm;
        public long StartedAt { get; init; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }

    /// <summary>Faithful port of Kotlin's <c>ImpossibleWishGate</c> data class.</summary>
    public sealed record ImpossibleWishGate(bool Allowed, int Count, string Message, IReadOnlyList<MirrorLog> Logs);

    /// <summary>
    /// Faithful port of Kotlin's <c>ActionResult</c> data class.
    ///
    /// [フェーズ7ピース18] <see cref="Post"/> は当初（phase 4）<c>object?</c> のプレースホルダ
    /// だったが、<c>V6PostOptimizationResult</c>（phase 6 の実体）が既にポート済みのため、
    /// Kotlin原本と同じ型 <c>V6PostOptimizationResult?</c> へ確定した。型は
    /// <see cref="V6HotfixPasses"/> のネストされたレコード（Kotlin原本はトップレベルの
    /// <c>data class</c> だが、姉妹の <c>HF80Result</c>/<c>HF67Result</c>/<c>HF66Result</c>/
    /// <c>HF70Result</c> と同じ「所有クラスへのネスト」方針にC#移植では統一済み）なので、
    /// このファイル（<c>V6HotfixPasses</c> の外）から参照するには完全修飾が要る。
    /// </summary>
    /// <summary>探索がどう終わったか（画面の説明用、Kotlin <c>StopKind</c>、3.643.0）。採否・探索・早期終了には配線しない。種別の決め方は <see cref="StopKindOf"/>。</summary>
    public enum StopKind { Deadline, PlateauFloor, WishFloor, HardFloorProven, C3nWallCertified, C3nWallEmpirical, NormalStall }

    /// <summary>Kotlin <c>V6FinalPort.StopSummary</c>: 早期終了の有無・種別・使用秒・予算秒・探索終了時の無改善秒・残る必須件数。
    /// PinHold＝回数固定を優先して残した必須（固定をゆるめれば上限 0 の日に置いて減る）。ProvenHard＝早く終えた根拠にした必須の最少（<see cref="StopKind.HardFloorProven"/> のときだけ。上限 0 の日に置かない範囲の件数＝
    /// 最終段がその日に置いて減らすと RemainingHard はこれより少ない）。CapDays＝上限 0 の日がある。</summary>
    public sealed record StopSummary(bool EarlyStop, StopKind Kind, int UsedSec, int BudgetSec, int StalledSec, int RemainingHard,
        DayCapHardRelief.PinHold? PinHold = null, int? ProvenHard = null, bool CapDays = false);

    /// <summary>採用した勤務表の根拠: 必須の件数の下限（証明済みか）と、重み（WeightedScore）の下限・ギャップ。下限は必ず実際の値以下（Kotlin <c>BoundSummary</c>）。
    /// CapDays＝上限 0 の日がある（下限はその日に置かない範囲のもの）。</summary>
    public sealed record BoundSummary(long HardBound, bool HardProven, long WeightedBound, double AdoptedWeighted, double? Gap, bool StoppedByGap, bool CapDays = false);

    /// <summary>
    /// 終わり方の種別（Kotlin <c>stopKindOf</c>、Android 3.727.168）。条件と順序は Watchdog 行の「実効閾値の種別」と同じ（人員不足の床 → 希望衝突の床 → CP-SAT の証明 → c3n 壁 → 通常）。
    /// ただし <paramref name="reliefCut"/>＝上限 0 の日の救済（<see cref="DayCapHardRelief"/>）が必須を減らした回は先に分ける: 「床」「壁」は上限 0 の日に置かない前提＝残った必須の説明にならない
    /// （証明 <paramref name="floorProven"/> だけは「置かない範囲の最少」として言える＝<see cref="StopSummary.ProvenHard"/>）。
    /// 壁は最終盤面の診断で証明相当（全セル希望固定）と経験的に分ける。
    /// </summary>
    internal static StopKind StopKindOf(bool fired, bool reliefCut, bool floorProven, bool covUFloor, bool wishFloor, bool wall, Func<bool> wallCertified) =>
        !fired ? StopKind.Deadline
        : reliefCut ? (floorProven ? StopKind.HardFloorProven : StopKind.NormalStall)
        : covUFloor ? StopKind.PlateauFloor
        : wishFloor ? StopKind.WishFloor
        : floorProven ? StopKind.HardFloorProven
        : wall ? (wallCertified() ? StopKind.C3nWallCertified : StopKind.C3nWallEmpirical)
        : StopKind.NormalStall;

    public sealed record ActionResult(
        int[][] Schedule,
        ViolationReport Report,
        string Phase,
        BusyDetail BusyDetail,
        IReadOnlyList<MirrorLog> Logs,
        V6HotfixPasses.V6PostOptimizationResult? Post = null,
        IReadOnlyList<int[][]>? Alternatives = null,
        CapZeroNotice? CapZero = null,
        /// <summary>探索の終わり方（3.643.0）。背景実行の再開経路では null。</summary>
        StopSummary? Stop = null,
        /// <summary>この実行の所要時間の内訳。最適化以外の操作では null。</summary>
        TimeSummary? Time = null,
        /// <summary>回数固定だけが止めた手: 後処理の記録（その盤面を採ったときだけ＝<see cref="Post"/> と同じ）と、上限 0 の日の救済の記録。無ければ null。</summary>
        PinBlockAttribution? PinBlocks = null,
        /// <summary>CP-SAT の下限とギャップ。CP-SAT を使わなかった実行では null。</summary>
        BoundSummary? Bound = null)
    {
        public IReadOnlyList<int[][]> Alternatives { get; init; } = Alternatives ?? Array.Empty<int[][]>();
    }

    /// <summary>Kotlin <c>V6FinalPort.TimeSummary</c>: 所要時間の内訳（ms）。<c>Phases</c> は実行順、<c>PostTop</c> は後処理で時間のかかったパスの上位。</summary>
    public sealed record TimeSummary(long TotalMs, IReadOnlyList<(string Name, long Ms)> Phases, IReadOnlyList<(string Name, long Ms)> PostTop, bool OverBudget)
    {
        /// <summary>操作ログの 1 行。1 秒未満の段は省き、長い順に並べる。後処理は上位パスを括弧で添える。</summary>
        public string OpLine()
        {
            static string Sec(long ms) => ms >= 10_000L ? ((ms + 500L) / 1000L).ToString(CultureInfo.InvariantCulture) : (ms / 1000.0).ToString("0.0", CultureInfo.InvariantCulture);
            var parts = Phases.Where(p => p.Ms >= 1000L).OrderByDescending(p => p.Ms).Select(p =>
            {
                var pct = p.Ms * 100L / Math.Max(TotalMs, 1L);
                var detail = p.Name == "後処理" && PostTop.Count > 0
                    ? "（" + string.Join("・", PostTop.Select(t => $"{t.Name} {Sec(t.Ms)}秒")) + "）" : "";
                return $"{p.Name} {Sec(p.Ms)}秒（{pct}%）{detail}";
            }).ToList();
            if (parts.Count == 0) parts.Add("内訳はどれも1秒未満");
            return $"所要 {Sec(TotalMs)}秒{(OverBudget ? "（予算超過）" : "")}: " + string.Join(" ・ ", parts);
        }
    }

    /// <summary>入口で個人上限 0 のセルを外した件数と、外す前後の必須件数（生の入力→外した入力）。</summary>
    /// <summary>入口で上限 0 のセルを外した件数と、外す前後の必須件数。件数の内訳は AptZero＝実効の目安 0、DayCap＝日の上限人数 0、残り＝個人上限 0（Android 3.727.130）。</summary>
    public sealed record CapZeroNotice(int Count, int HardBefore, int HardAfter, int AptZero = 0, int DayCap = 0)
    {
        public bool RaisedHard => HardAfter > HardBefore;
        private int Personal => Count - AptZero - DayCap;
        private string What => string.Join("・", new[]
        {
            Personal > 0 ? $"個人上限0のセル{Personal}件" : null,
            AptZero > 0 ? $"目安0のセル{AptZero}件" : null,
            DayCap > 0 ? $"日の上限人数0のセル{DayCap}件" : null,
        }.Where(s => s is not null));

        public string LogLine() => RaisedHard
            ? $"入口: {What}を外しました（必須 {HardBefore}→{HardAfter}）。最適化は上限0の勤務を置かないため、入力の必須{HardBefore}件に戻らないことがあります"
            : $"入口: {What}を外しました（必須 {HardBefore}→{HardAfter}）。最適化は上限0の勤務を置きません（表示・重みは不変）";

        public string? KeptNote() => !RaisedHard ? null
            : (Personal == Count ? $"今の勤務表には個人の上限0のシフトが{Count}件入っています" : $"今の勤務表には上限0のシフトが{Count}件（{What}）入っています") +
              "（だれのどの日かは今月タブの『設定の見直し』に出ます）。" +
              $"最適化は上限0の勤務を置かないため、必須{HardBefore}件まで戻らないことがあります。" +
              string.Join("か", new[]
              {
                  Personal > 0 ? "条件タブの『職員管理』の『個人別の回数』" : null,
                  AptZero > 0 ? "条件タブの『年間マスター』の『適切回数』" : null,
                  DayCap > 0 ? "その日の必要人数の『上限人数』" : null,
              }.Where(s => s is not null)) + "で上限を見直すか、このまま使えます";
    }

    private static readonly IReadOnlyDictionary<string, string> EmptyOverrides = new Dictionary<string, string>();

    /// <summary>
    /// Faithful port of Kotlin's <c>buildBusyDetail</c>. Note the "HARD"/"SOFT" labels in
    /// <c>ConstraintCount</c> are display text, not a re-derivation of the real HARD/SOFT weight
    /// split (<see cref="MirrorKeys"/> is the single source of truth for that) — e.g. cons2/
    /// cons41/cons42 are actually SOFT-weighted families but are counted under the "HARD" label
    /// here. Ported verbatim per HF77 (don't "fix" apparent inconsistencies while translating).
    /// </summary>
    public static BusyDetail BuildBusyDetail(MagiState state, string algorithm, IReadOnlyDictionary<string, string>? overrides = null)
    {
        overrides ??= EmptyOverrides;
        int n = state.StaffCount;
        int t = state.DayCount;
        int k = state.ShiftCount;
        int totalHardCons = state.Cons1.Count + state.Cons2.Count + state.Cons3.Count
            + state.Cons3n.Count + state.Cons41.Count + state.Cons42.Count;
        int totalSoftCons = state.Cons3m.Count + state.Cons3mn.Count;
        int wishCount = state.Wishes.Count;
        return new BusyDetail(
            Algorithm: algorithm,
            ProblemSize: $"{n}名 × {t}日 × {k}シフト = {n * t * k} セル",
            ConstraintCount: $"HARD {totalHardCons}件 / SOFT {totalSoftCons}件 / 希望 {wishCount}件",
            Subtitle: overrides.GetValueOrDefault("subtitle", ""),
            PhaseDesc: overrides.GetValueOrDefault("phaseDesc", ""),
            ExpectedSec: overrides.GetValueOrDefault("expectedSec", ""),
            EstimatedIter: overrides.GetValueOrDefault("estimatedIter", ""),
            // Kotlin: overrides["uiFrozen"]?.toBooleanStrictOrNull() ?: false — strict parse
            // (only the exact literal "true" ever yields true; "false"/garbage/missing -> false).
            UiFrozen: overrides.TryGetValue("uiFrozen", out var uf) && uf == "true");
    }

    private static readonly Regex ImpossibleWishCountPattern = new(@"\d+件");

    /// <summary>
    /// Faithful port of Kotlin's <c>confirmDespiteImpossibleWishes</c>. When there is at least one
    /// impossible wish, the "…詳細はSanityCheckを確認" trailer is appended iff the total impossible
    /// count exceeds the sum of counts shown across the (at most 12) displayed staff-name groups —
    /// i.e. iff more than 12 distinct staff have impossible wishes and some had to be truncated
    /// from the summary. This is computed via a regex that re-extracts each line's "N件" figure
    /// (ported verbatim rather than "simplified" to a direct group-count sum, per HF77 — the two
    /// are mathematically equivalent for any real staff name, and diverge only if a staff name
    /// itself happened to contain digits immediately followed by "件", which no fixture exercises).
    /// </summary>
    public static ImpossibleWishGate ConfirmDespiteImpossibleWishes(MagiState state, bool allowImpossible = false)
    {
        var imp = V6SanityPort.DetectImpossibleWishes(state);
        if (imp.Count == 0) return new ImpossibleWishGate(true, 0, "不可能希望なし", Array.Empty<MirrorLog>());

        var lines = imp
            .GroupBy(w => w.StaffName)
            .Take(12)
            .Select(g => $"・{g.Key}: {g.Count()}件 (" +
                string.Join(", ", g.Take(3).Select(w => $"{w.DayIndex + 1}日={w.ShiftSymbol}")) + ")")
            .ToList();

        int shownSum = 0;
        foreach (var line in lines)
        {
            var m = ImpossibleWishCountPattern.Match(line);
            if (m.Success) shownSum += KotlinInterop.ToIntOrNull(m.Value[..^1]) ?? 0;
        }

        var msg = $"不可能希望が {imp.Count}件あります。担当範囲外シフトへの希望は永久に充足できません。\n"
            + string.Join("\n", lines)
            + (imp.Count > shownSum ? "\n…詳細はSanityCheckを確認" : "");

        string level = allowImpossible ? "W" : "E";
        var logs = new MirrorLog[] { new(tag: "ImpossibleWishGate", message: msg.Replace("\n", " / "), level: level) };
        return new ImpossibleWishGate(allowImpossible, imp.Count, msg, logs);
    }

    /// <summary>
    /// [初期解生成(賢い版)] 希望シフト→C1(窓の要件)→日別必要人数→個人下限→残り埋め の順で
    /// 初期解を組み立てる <see cref="SmartInitialScheduler"/> のポート。本最適化(SA/ALNS)へは続けず、
    /// 生成した下書きをそのまま返す（続けての本最適化は phase 5 移植後の別入口が担当）。
    /// </summary>
    /// <param name="variant">0＝いつもの下書き（ボタン）。1 以上＝自動の作り直し用に下書きを少し変える（<see cref="RerunDraft"/>）。</param>
    public static ActionResult HandleSmartInitial(MagiState state, bool allowImpossible = false, int variant = 0)
    {
        if (state.DayCount <= 0)
            throw new ArgumentException("対象期間が無効です。終了日を開始日より後の日付にしてください");
        // [3.360.3] 期間には T>0 のガードがあるのに職員数には無く、非対称だった。S=0 は編集画面からは
        //   作れない（Ws1Ops.removeStaff が最後の1名を消さない）が、JSON/CSV 取込で外部から入りうる。
        if (state.StaffList.Count == 0)
            throw new ArgumentException("職員が1人も登録されていません。職員管理で追加してください");

        var gate = ConfirmDespiteImpossibleWishes(state, allowImpossible);
        if (!gate.Allowed) throw new InvalidOperationException(gate.Message);

        var busy = BuildBusyDetail(state, "初期解を作成中", new Dictionary<string, string>
        {
            ["subtitle"] = "初期解を作成中",
            ["phaseDesc"] = "希望シフトとC1(期間の制約)を優先し、次に必要人数・個人下限を考慮しています",
            ["expectedSec"] = "< 1 秒",
            ["estimatedIter"] = "~800 回",
        });

        var res = SmartInitialScheduler.Generate(state);
        var sched = variant > 0 ? RerunDraft(state, res.Schedule, variant) : res.Schedule;
        var report = variant > 0 ? UnifiedViolationChecker.Check(state, sched) with { Logs = res.Report.Logs } : res.Report;
        var logs = gate.Logs
            .Concat(report.Logs)
            .Append(new MirrorLog(tag: "MAGI_GenerateInitial",
                message: $"初期解生成 完了 HARD={report.Hard} total={report.Total}{(variant > 0 ? $"（作り直し用の変化 {variant}）" : "")}"))
            .ToList();
        return new ActionResult(sched, report with { Logs = logs }, "smart_initial", busy, logs);
    }

    /// <summary>[Kotlin rerunDraft] 自動の作り直しの下書きを回ごとに少し変える（探索の入口の多様化と同じ手。希望・手動固定・拡張希望の禁止は崩さない）。</summary>
    internal static int[][] RerunDraft(MagiState state, int[][] draft, int variant) =>
        V6NativeOptimizer.HypothesisStartFor(state, draft, 1 + (variant - 1) % RerunDraftKinds, variant);

    /// <summary><see cref="RerunDraft"/> が回す入口の種類の数（HypothesisDiversityPolicy の 1〜6）。</summary>
    internal const int RerunDraftKinds = 6;

    /// <summary>
    /// Faithful port of Kotlin's <c>handleCheck</c>: evaluate <paramref name="schedule"/> (or the
    /// state's own schedule, if omitted) against <paramref name="state"/>'s constraints without
    /// running any search/optimization.
    /// </summary>
    public static ActionResult HandleCheck(MagiState state, int[][]? schedule = null)
    {
        schedule ??= state.Schedule.ToIntArray2D();

        var busy = BuildBusyDetail(state, "違反チェック中", new Dictionary<string, string>
        {
            ["subtitle"] = "違反チェック",
            ["phaseDesc"] = "勤務表のすべての違反を確認しています（最適化結果は変更しません）",
            ["expectedSec"] = "< 0.1 秒",
            ["estimatedIter"] = "評価のみ （反復なし）",
        });

        var report = UnifiedViolationChecker.Check(state, schedule);
        int hc = report.Hard;
        int sc = report.Soft;
        var logs = report.Logs
            .Append(new MirrorLog(tag: "UnifiedCheck",
                message: report.Total == 0 ? "違反なし ✓" : $"HARD {hc}件・品質 {sc}件"))
            .ToList();
        return new ActionResult(schedule.Copy2D(), report with { Logs = logs }, "check", busy, logs);
    }
}
