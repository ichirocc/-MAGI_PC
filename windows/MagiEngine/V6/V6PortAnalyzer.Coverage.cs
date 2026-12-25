using System.Globalization;
using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>
/// 充足不可(infeasible)＝担当可能な職員数が必要数に届かない / 充足可能(fixable)＝枠は足りるが最適化が未到達。
/// </summary>
public enum CoverageVerdict { Infeasible, Fixable }

/// <summary>人員不足(covU)が残る 1 つの (日, シフト) 枠の診断。読み取り専用・エンジン非変更。</summary>
public sealed record CoverageShortfall(
    int DayIndex,
    string DayLabel,
    int ShiftIndex,
    string ShiftSymbol,
    int Need,
    int Got,
    int Miss,
    /// <summary>その日そのシフトに法的に配置し得る最大職員数（担当可 かつ 別シフトへ希望固定されていない）。</summary>
    int Capacity,
    CoverageVerdict Verdict,
    string Reason,
    /// <summary>
    /// [3.344.0] <b>いまの希望・盤面のままでは埋められない</b>と実証した枠。
    ///
    /// <see cref="Verdict"/> は「担当できる人数 &gt;= 必要数」という静的判定なので、希望を1件でも変えれば
    /// 直りうる枠は Fixable のまま残す（3.263.0 の意図的な区別）。だがそのせいで、サマリが「充足可能3枠」と
    /// 言いながら各枠の説明は「現在の希望のままではどう組んでも解消できません」という矛盾したメッセージに
    /// なっていた。判定は Reason と同じ根拠（空き番が居るか／findCovUChain で玉突きが実在するか）で、
    /// 文字列でなく値として持つ。
    /// </summary>
    bool BlockedNow = false,
    /// <summary>[S5b] 担当できる（MayPlace）のに、この日は別の勤務で希望固定されている職員（capacity から外した人。職員順）。</summary>
    IReadOnlyList<int>? WishPinned = null,
    /// <summary>[3.642.0] 玉突き（多人数の入替）の手順が実在する枠（<c>ChainFixOps</c> で手順を取り出せる）。</summary>
    bool ChainVerified = false,
    /// <summary>[3.642.0] 移すと禁止連続(c3n)になるため候補から外れた人数（⑤の並びへの導線の根拠）。</summary>
    int ForbidCount = 0,
    /// <summary>[3.687.0/R01] <c>BlockedNow</c> のうち、移せる候補はいるのに限定探索（<c>ChainFills</c>）で入れ替えの手順が見つからなかっただけの枠。不能の証明ではない。</summary>
    bool SearchMiss = false,
    /// <summary>[3.692.0] 枠単独では担当できる人数が足りるが、その日の日の証明（<c>ConstraintMus.DayShortProofs</c>＝設定ミス診断「必要人数と固定希望の衝突」と同じ根拠。
    /// 希望固定と個人上限0の人を置けない側に数える）で不足が避けられないと示せたので Infeasible にした枠。</summary>
    bool DayProof = false)
{
    public IReadOnlyList<int> WishPinned { get; init; } = WishPinned ?? Array.Empty<int>();
}

/// <summary>人員過剰(covO)が残る 1 つの (日, シフト) 枠の診断。読み取り専用・エンジン非変更。</summary>
public sealed record CoverageSurplus(
    int DayIndex,
    string DayLabel,
    int ShiftIndex,
    string ShiftSymbol,
    int Need,
    int Got,
    int Excess,
    /// <summary>
    /// [3.406.0] 構造的には動かせるのに、1人動かす手がどれも目的関数に負けるとき、いちばん重く悪化した族
    /// （<c>MirrorKeys</c> の生キー・負けなかった/試していないなら null）。画面は breakdownLabels 相当で
    /// 日本語にして出す（ログは C1Plateau と同じく生キーのまま）。
    /// <para>
    /// Kotlin 側は <c>blockedFamily: String? = null</c> として <c>reason</c> より前に宣言されるが（C# の
    /// positional record では既定値つきパラメータは末尾でなければならない）、production/test 双方の唯一の
    /// 呼び出し元は必ず全フィールドを明示的に渡すため、この移植では既定値を落として必須の位置引数にする
    /// （挙動は完全に同一、実際に使われない Kotlin 側の default に対する忠実さは失わない）。
    /// </para>
    /// </summary>
    string? BlockedFamily,
    /// <summary>この枠の在勤者中、他シフトへ動かせる／動かせない内訳と理由。</summary>
    string Reason,
    /// <summary>
    /// [3.492.0 移植元] この枠を本人希望で固定している在勤者（WishLocked かつ希望＝このシフト）。Reason の
    /// 「希望固定N人」の中身。画面は「誰の希望を取り消せば解消に近づくか」を名指しする（WinUI 側の表示は未配線）。
    /// </summary>
    IReadOnlyList<int>? PinnedStaff = null);

/// <summary>covU(人員不足)の原因診断。どの枠が「数学的に充足不可」か「充足可能だが未到達」かを切り分ける。</summary>
public sealed record CoverageDiagnosis(
    int TotalShortfall,
    int InfeasibleSlots,
    int FixableSlots,
    IReadOnlyList<CoverageShortfall> Shortfalls,
    /// <summary>[IIS/緩和案] 担当追加で解ける見込みの提案（データは変えない）。</summary>
    IReadOnlyList<string> Relaxations,
    /// <summary>[人員過剰(covO)の「なぜ減らないか」診断] Shortfalls と対の存在。データは変えない。</summary>
    int TotalSurplus,
    IReadOnlyList<CoverageSurplus> Surpluses)
{
    public bool HasShortage => TotalShortfall > 0;

    /// <summary>不足が全て「充足不可」＝このデータでは HARD=0 にできない（想定内の残存）。</summary>
    public bool AllInfeasible => HasShortage && FixableSlots == 0;

    /// <summary>[3.344.0] 「いまの希望のままでは埋められない」と実証した枠の数（AllInfeasible とは別軸）。</summary>
    public int BlockedNowSlots => Shortfalls.Count(s => s.BlockedNow);
    /// <summary>[3.687.0/R01] <c>BlockedNow</c> のうち限定探索で見つからなかっただけの枠（「不能」と言わない）。</summary>
    public int SearchMissSlots => Shortfalls.Count(s => s.BlockedNow && s.SearchMiss);
    /// <summary><c>BlockedNow</c> のうち候補がいない＝いまの希望・並びのままでは入れる人がいないと示せた枠。</summary>
    public int ProvenBlockedSlots => BlockedNowSlots - SearchMissSlots;

    private string BlockedNote()
    {
        var parts = new List<string>();
        if (ProvenBlockedSlots > 0) parts.Add($"{ProvenBlockedSlots}枠は いまの希望のままでは不能");
        if (SearchMissSlots > 0) parts.Add($"{SearchMissSlots}枠は 試した入れ替えでは埋まらなかった");
        return parts.Count == 0 ? "" : "（うち" + string.Join("、", parts) + "）";
    }

    /// <summary>
    /// [3.344.0] 不足枠が全部「充足不可 or いまの希望のままでは不能」＝この希望・担当のままでは
    /// どう探索しても covU は減らない。AllInfeasible（データ上の不能）より広く、実データではこちらが真になる。
    /// </summary>
    public bool AllBlockedNow => HasShortage &&
        Shortfalls.All(s => s.Verdict == CoverageVerdict.Infeasible || s.BlockedNow);

    public bool HasSurplus => TotalSurplus > 0;

    /// <summary>[3.694.0] 枠行の末尾に添える根拠の種類。値（DayProof・Verdict・WishPinned・BlockedNow・SearchMiss）だけから決め、
    /// 理由の文字列では判定しない。該当しない枠（充足可能）は null。</summary>
    public static string? ShortfallBasis(CoverageShortfall s) =>
        s.DayProof ? "日の証明"
        : s.Verdict == CoverageVerdict.Infeasible && s.WishPinned.Count > 0 ? "希望固定を含む人数の不足"
        : s.Verdict == CoverageVerdict.Infeasible ? "担当できる人数の不足"
        : s.Verdict == CoverageVerdict.Fixable && s.BlockedNow && s.SearchMiss ? "試した入れ替えの範囲、証明ではない"
        : null;

    /// <summary>診断ログ（エクスポートされる「MAGI ログ」に載る形式の文字列）。</summary>
    public IReadOnlyList<string> LogLines()
    {
        var outLines = new List<string>();
        if (HasShortage)
        {
            outLines.Add($"[W] CoverageDiag: 人員不足 合計{TotalShortfall} — 充足不可{InfeasibleSlots}枠 / 充足可能{FixableSlots}枠" +
                BlockedNote() +
                (AllBlockedNow ? (SearchMissSlots == 0 ? " ＝この希望・担当のままでは人員不足は減りません" : " ＝試した入れ替えの範囲では人員不足は減りませんでした") : ""));
            foreach (var s in Shortfalls.Take(8))
            {
                var v = s.Verdict == CoverageVerdict.Infeasible ? "充足不可"
                    : s.BlockedNow && s.SearchMiss ? "試した入れ替えでは埋まらなかった"
                    : "充足可能";
                var basis = ShortfallBasis(s);
                outLines.Add($"[W] CoverageDiag: {s.DayLabel} {s.ShiftSymbol} 必要{s.Need}/現状{s.Got}(不足{s.Miss}) — {v}: {s.Reason}" + (basis is null ? "" : $"（根拠: {basis}）"));
            }
            if (Shortfalls.Count > 8) outLines.Add($"[W] CoverageDiag: ほか{Shortfalls.Count - 8}枠");
            foreach (var r in Relaxations.Take(4)) outLines.Add($"[W] CoverageDiag 緩和案: {r}");
        }
        if (HasSurplus)
        {
            outLines.Add($"[W] CoverageDiag: 人員過剰 合計{TotalSurplus} — {Surpluses.Count}枠（なぜ減らないか）");
            foreach (var s in Surpluses.Take(8))
            {
                var fam = s.BlockedFamily is not null ? $"（主因 {s.BlockedFamily}）" : "";
                outLines.Add($"[W] CoverageDiag: {s.DayLabel} {s.ShiftSymbol} 必要{s.Need}/現状{s.Got}(過剰{s.Excess}) — {s.Reason}{fam}");
            }
            if (Surpluses.Count > 8) outLines.Add($"[W] CoverageDiag: ほか{Surpluses.Count - 8}枠（過剰）");
        }
        return outLines;
    }
}

public static partial class V6PortAnalyzer
{
    /// <summary>
    /// [Android 3.503.0] 診断が探索本体の関数を「実際に試す」ときの回数・予算。値は従来どおり（HF77: 変えていない）。
    /// 8 seed は rng 順に依存する網羅性の揺らぎを吸収する数（実データ 200 seed 総当たりと一致した最小の実用値、3.263.0）。
    /// 過剰プローブ 240 は checker 約 72µs で数 ms に収まる上限。
    /// </summary>
    private static class Probe
    {
        public const int ChainSeeds = 8;
        public const int SurplusProbeBudget = 240;
        public const long AdjacentSeed = 7L;
        public const int MinRelaxCandidates = 2;
        /// <summary>過剰を深く調べるとき、<see cref="FixSuggester"/>（ほかの人・別の日を含む手）へ回す時間の合計。</summary>
        public const long SurplusDeepBudgetMs = 8000L;
        /// <summary>そのうち 1 回の呼び出しの上限（合計を早い者勝ちで使い切らせない）。</summary>
        public const long SurplusDeepPerCallMs = 2000L;
        /// <summary>禁止の並びの壁を確かめる探索（<see cref="ConfirmForbiddenWalls"/>）の合計と、職員 1 人あたりの上限。1 人ぶんはセルのシートの「変更案を探す」と同じ。</summary>
        public const long WallBudgetMs = 8000L;
        public const long WallPerStaffMs = 3000L;
    }

    /// <summary><c>FindCovUChain</c>（探索本体と同一関数）を <see cref="Probe.ChainSeeds"/> 通りの rng 順で試し、1 つでも成立すれば真。</summary>
    private static bool ChainFills(Problem p, int[][] board, int k, int j, int exclude = -1) =>
        Enumerable.Range(0, Probe.ChainSeeds).Any(seed => V6SearchOperators.FindCovUChain(p, board, k, j, new JavaRandom(seed), exclude: exclude) is not null);

    /// <summary>
    /// [3.642.0/UX監査 高1] 玉突き（多人数の入替）の手順。<see cref="ChainFills"/> と同じ <c>FindCovUChain</c>・同じ seed 順で、
    /// 最初に成立した手順を返す。盤面は変えない。<c>ChainVerified</c> の枠では必ず見つかる（同じ関数・同じ順序）。
    /// </summary>
    internal static List<FixCell>? ChainFixOps(Problem p, int[][] schedule, int k, int j)
    {
        var norm = ScheduleUtil.NormalizeSchedule(schedule, p);
        for (var seed = 0; seed < Probe.ChainSeeds; seed++)
        {
            var moves = V6SearchOperators.FindCovUChain(p, norm, k, j, new JavaRandom(seed));
            if (moves is null) continue;
            return moves.Select(it => new FixCell(it[0], it[1], it[2])).ToList();
        }
        return null;
    }

    /// <summary>
    /// [3.642.0] <see cref="ChainFixOps"/> の手順を改善提案（<see cref="FixSuggestion"/>）の形にする。評価は正式チェッカーの前後差分
    /// （<c>FixApplyGate</c> と同じ基準）。
    /// </summary>
    internal static FixSuggestion? ChainFixSuggestion(MagiState state, Problem p, int[][] schedule, int k, int j, string label)
    {
        var ops = ChainFixOps(p, schedule, k, j);
        if (ops is null) return null;
        var before = UnifiedViolationChecker.Check(state, schedule);
        var work = schedule.Copy2D();
        foreach (var op in ops) work[op.Staff][op.Day] = op.ToShift;
        var after = UnifiedViolationChecker.Check(state, work);
        // 見せる前に当てるときと同じ規則で弾く（別の職員・日・枠に必須違反を新たに生む入れ替えは出さない）。
        if (ViolationIdentity.IntroducesHardViolation(before, after)) return null;
        return SuggestionOf(FixKind.Chain, ops, label, before, after);
    }

    /// <summary>[3.687.0/R08] 手を正式チェッカーの前後 1 回ずつで採点した案にする（未評価の 0 を確認の画面に出さない）。</summary>
    public static FixSuggestion EvaluatedSuggestion(MagiState state, int[][] schedule, FixKind kind, IReadOnlyList<FixCell> ops, string label)
    {
        var before = UnifiedViolationChecker.Check(state, schedule);
        var work = schedule.Copy2D();
        foreach (var op in ops)
            if (op.Staff >= 0 && op.Staff < work.Length && op.Day >= 0 && op.Day < work[op.Staff].Length) work[op.Staff][op.Day] = op.ToShift;
        return SuggestionOf(kind, ops, label, before, UnifiedViolationChecker.Check(state, work));
    }

    private static FixSuggestion SuggestionOf(FixKind kind, IReadOnlyList<FixCell> ops, string label, ViolationReport before, ViolationReport after)
    {
        var diff = new List<(string Family, int Delta)>();
        foreach (var key in before.Breakdown.Keys.Union(after.Breakdown.Keys))
        {
            var d = after.Breakdown.GetValueOrDefault(key, 0) - before.Breakdown.GetValueOrDefault(key, 0);
            if (d != 0) diff.Add((key, d));
        }
        // Kotlin の sortBy（安定ソート）と同じ順。List.Sort は不安定なので LINQ の OrderBy を使う。
        return new FixSuggestion(kind, ops, label, after.Hard - before.Hard, after.Total - before.Total,
            diff.OrderBy(x => x.Delta).ToList());
    }

    /// <summary>
    /// 人員不足(covU)の枠ごとの原因診断。エンジンは変更せず、現在の解だけを読み取り、
    /// 各不足枠について「担当可能な職員の最大数(capacity)」を数え、必要数に届くかで判定する。
    ///  - capacity &lt; need → Infeasible（どう割り当ててもこの枠は埋まらない＝データ上充足不可）
    ///  - capacity &gt;= need → Fixable（枠は足りる。他シフトに就いている人を移せば理論上は解消し得るが、
    ///    並び/回数などの制約に阻まれ最適化が未到達）
    /// [Android 3.503.0] 不足（<see cref="DiagnoseShortfalls"/>）・緩和案（<see cref="BuildRelaxations"/>）・過剰（<see cref="DiagnoseSurpluses"/>）に分割。出力は不変。
    /// </summary>
    /// <summary>[3.692.0] 日の証明で充足不可にした枠の説明（設定ミス診断「必要人数と固定希望の衝突」と同じ根拠）。</summary>
    public const string DayProofReason = "この希望と上限のままでは埋まりません。固定された希望と個人上限0の人を除くと、この日の必要人数を同時に満たせません";

    /// <summary>[3.692.0] 盤面の人員不足のうち日の証明（<c>ConstraintMus.DayShortProofs</c>）で避けられないと示せる件数（日ごとに不足の下限で頭打ち）。HF70 の言い分け用。</summary>
    public static int DayProofCovU(Problem p, int[][] schedule)
    {
        var norm = ScheduleUtil.NormalizeSchedule(schedule, p);
        var cov = ScheduleUtil.Coverage(p, norm);
        List<ConstraintMus.DayShortProof> proofs;
        try { proofs = ConstraintMus.DayShortProofs(p); } catch (Exception) { return 0; }
        return proofs.Sum(dp => Math.Min(dp.Deficit, dp.Shifts.Sum(k => Math.Max(0, p.CovUCell(k, dp.Day, cov[dp.Day][k])))));
    }

    public static CoverageDiagnosis DiagnoseCoverage(
        MagiState state,
        int[][]? schedule = null,
        ViolationReport? report = null,
        bool quantitativeRangeEval = false,
        bool deepSurplus = false)
    {
        var sched = schedule ?? state.Schedule.ToIntArray2D();
        var rep = report ?? UnifiedViolationChecker.Check(state, sched);
        var p = ScheduleUtil.CachedProblem(state, quantitativeRangeEval);
        var norm = ScheduleUtil.NormalizeSchedule(sched, p);
        var cov = ScheduleUtil.Coverage(p, norm);
        var (list, total, infeasible, fixable) = DiagnoseShortfalls(state, p, norm, cov);
        var relaxations = BuildRelaxations(state, p, norm, list);
        var (surplusList, totalSurplus) = DiagnoseSurpluses(state, p, norm, cov, rep, deepSurplus);
        return new CoverageDiagnosis(total, infeasible, fixable, list, relaxations, totalSurplus, surplusList);
    }

    /// <summary>不足枠ごとに capacity と「なぜ今動かせないか」の 5 分類（在勤/空き番/玉突き/希望固定/禁止連続）。Infeasible→miss 降順。</summary>
    private static (List<CoverageShortfall> List, int Total, int Infeasible, int Fixable) DiagnoseShortfalls(MagiState state, Problem p, int[][] norm, int[][] cov)
    {
        // [なぜ埋まらないか / 三連・五連など任意長対応] 職員 i を日 j にシフト newK へ動かすと
        //   禁止連続(c3n)を作るか。Problem.MakesForbiddenRun が任意長ルールを一般判定する。
        bool C3nAt(int i, int j, int newK) => p.MakesForbiddenRun(norm, i, j, newK);

        var list = new List<CoverageShortfall>();
        var infeasible = 0;
        var fixable = 0;
        var total = 0;
        for (var j = 0; j < p.T; j++)
        {
            for (var k = 0; k < p.K; k++)
            {
                // [監査/実バグ修正] need1 のみを見て miss=need1-got を計算していたため、need1 が未設定で
                //   need2 単独定義のセル（Problem.CovUCell の「片方定義=その値」対応セル）が丸ごと
                //   スキップされ、本物の covU(HARD) 違反が診断から完全に消えていた（need2<need1 の
                //   OR救済無視という既知の理論的エッジケースより広く、通常のデータでも起こり得る）。
                //   CovUCell（source of truth）を直接使い、need1/need2 双方の OR 意味論に一致させる。
                var got = cov[j][k];
                var miss = p.CovUCell(k, j, got);
                if (miss <= 0) continue;
                var need = got + miss;   // [表示用] 実際に不足を生んだ実効しきい値（CovUCellのOR選択と整合）
                total += miss;
                var capacity = 0;
                var wishPinned = new List<int>();
                for (var i = 0; i < p.S; i++)
                {
                    // この枠に固定（希望・手動）された人は上限 0 でも席を埋める（PlaceableFor と同じ数え方）。
                    if (!p.MayPlaceAt(i, j, k) && !(p.WishLocked(i, j) && p.LockTo(i, j) == k)) continue;
                    // [3.391.0] 生の `w != k` は実現不能な希望（担当できないシフトへの希望）まで
                    //   「別シフトへ固定」として capacity から外していた。実現不能な希望は凍結しない
                    //   （WishLocked の規約）ので、その職員はこの枠へ回せる。過小な capacity は
                    //   verdict を Fixable→Infeasible へ倒し「データ上、充足不可」という誤った断定を生む。
                    if (p.WishLocked(i, j) && p.LockTo(i, j) != k) { wishPinned.Add(i); continue; }   // 実現可能な希望が別シフト → この枠には回せない
                    capacity++;
                }
                var verdict = capacity < need ? CoverageVerdict.Infeasible : CoverageVerdict.Fixable;
                if (verdict == CoverageVerdict.Infeasible) infeasible++; else fixable++;
                var sym = k >= 0 && k < state.Shifts.Count ? state.Shifts[k].Kigou : k.ToString();
                // [3.344.0] reason と同じ根拠で「いまの希望のままでは埋められない」かを値として持つ。
                var blockedNow = false;
                var chainOk = false;
                var forbidN = 0;
                var missOnly = false;
                string reason;
                if (verdict == CoverageVerdict.Infeasible && wishPinned.Count > 0)
                {
                    // 希望固定の人を外して数えた結果＝「データ上」は言い過ぎ（希望を取り消せば届きうる）。
                    var who = string.Join("・", wishPinned.Take(3).Select(x => $"{(x >= 0 && x < state.StaffList.Count ? state.StaffList[x].Name : $"#{x}")}さん")) +
                        (wishPinned.Count > 3 ? $" ほか{wishPinned.Count - 3}人" : "");
                    reason = $"いまの希望のままでは{sym}を担当できる人が{capacity}人で、必要数{need}人に届きません（{who}は希望で別の勤務に固定）。" +
                        "本人と相談して希望を調整すると、担当できる人が増えます";
                }
                else if (verdict == CoverageVerdict.Infeasible)
                {
                    reason = $"担当可能な職員が{capacity}人で必要数{need}に届きません（データ上、充足不可）";
                }
                else
                {
                    // [なぜ埋まらないか] 「移せる候補」(canDo・別シフト希望でない)を、なぜ今動かせないかで
                    //   5分類する。既に在勤=capacity には入るが移動候補ではない / 空き番=休/過剰から直接移せる /
                    //   玉突き=引くと別のcovU / 希望固定=本人の希望で固定 / 禁止連続=移すと c3n。読取専用・スコア不変。
                    //   [敵対的レビュー修正] already を明示計上し free+cascade+pinned+forbid+already==capacity を
                    //   保証（旧: already を素通り=capacity と内訳合計が一致せず表示が混乱を招いた）。
                    // 「希望固定」は上の事前フィルタ（別シフトへの実現可能な希望＝capacity 対象外）で既に除外済み＝ここでは常に 0。
                    const int pinned = 0;
                    var already = 0; var free = 0; var cascade = 0; var forbid = 0;
                    for (var i = 0; i < p.S; i++)
                    {
                        if (!p.MayPlaceAt(i, j, k) && !(p.WishLocked(i, j) && p.LockTo(i, j) == k)) continue;
                        var m = norm[i][j];
                        // [3.391.0] 上の capacity と同じ事前フィルタ＝同じ条件に揃える（WishLocked）。
                        if (p.WishLocked(i, j) && p.LockTo(i, j) != k) continue;   // 実現可能な希望が別シフト=capacity 対象外
                        if (m == k) { already++; continue; }                    // 既にこのシフト=移す対象でない
                        if (C3nAt(i, j, k)) { forbid++; continue; }
                        // m から1人引くと covU が増える=玉突き（多人数入替=連鎖でしか解けない）。
                        if (m is >= 0 && m < p.K && p.CovUCell(m, j, cov[j][m] - 1) > p.CovUCell(m, j, cov[j][m]))
                            cascade++;
                        else
                            free++;
                    }
                    // [3.263.0, 深い停滞調査(600秒改善ゼロ)で判明] 「玉突き」は1ホップ判定
                    // （このセルへの直接移動は別のcovUを生む）に過ぎず、その先が実際に埋まる保証が
                    // 無かった。実データ検証(findCovUChainを200 seed総当たり)で「玉突き候補はいる
                    // のに、その先を埋める人が全員その日の希望で固定されており実際は誰一人動かせ
                    // ない」という真の壁を確認済み（希望固定(WishLocked)セルは Level Zero として探索候補から常に除外
                    // されるため、希望を破ってまでcovUを直す手は構造的に生成されない＝バグではない）。診断が
                    // 「玉突きが必要」と楽観的に言うだけでは、この壁を「もっと粘れば直る」との
                    // 誤解を招くため、findCovUChain（探索本体と同一の関数）で実在を確認してから
                    // 案内を出し分ける。複数seedを試すのは、rng順（候補の並べ替え）に依存する
                    // 網羅性の揺らぎを吸収し安定した判定にするため（実データで200 seed総当たりし
                    // 全て不成立だった局面を確認済み・8 seedは診断呼出コストとのバランス）。
                    var chainVerified = cascade > 0 && ChainFills(p, norm, k, j);
                    blockedNow = free == 0 && !(cascade > 0 && chainVerified);
                    chainOk = chainVerified;
                    missOnly = blockedNow && cascade > 0;
                    forbidN = forbid;
                    string hint;
                    if (free > 0)
                        hint = $"休みや人数に余裕のある勤務から{free}人を{sym}へ移せば埋まります（勤務表でこのセルの『変更案を探す』から直せます）";
                    else if (cascade > 0 && chainVerified)
                        hint = "すぐ移せる人がいないため、複数人を順に入れ替える手（玉突き）が必要です";
                    else if (cascade > 0)
                        hint = ChainNotFoundInTried;
                    else
                        hint = "移せる人が本人の希望か禁止の並びで動かせません。希望を1件調整するか、担当を追加すると埋まりやすくなります";
                    reason = $"{hint}。内訳: {sym}を担当できる{capacity}人（すでに{sym}に{already}人）・すぐ移せる{free}人・入れ替えが要る{cascade}人・本人の希望{pinned}人・禁止の並びになる{forbid}人";
                }
                list.Add(new CoverageShortfall(j, DayLabel(state.StartDate, j), k, sym, need, got, miss, capacity,
                    verdict, reason, blockedNow, wishPinned, chainOk, forbidN, missOnly));
            }
        }
        // [3.692.0] 日の証明で不足が避けられない枠を Infeasible へ（その日の不足の下限ぶんだけ、不足の大きい枠から）。
        //   これが無いと設定ミス診断は「同時に成立しません」と言うのに、ここは「充足可能」と言い食い違っていた。
        List<ConstraintMus.DayShortProof> proofs;
        try { proofs = ConstraintMus.DayShortProofs(p); } catch (Exception) { proofs = new(); }
        foreach (var dp in proofs)
        {
            var left = dp.Deficit;
            var idx = Enumerable.Range(0, list.Count)
                .Where(x => list[x].DayIndex == dp.Day && dp.Shifts.Contains(list[x].ShiftIndex) && list[x].Verdict == CoverageVerdict.Fixable)
                .OrderByDescending(x => list[x].Miss).ToList();
            foreach (var x in idx)
            {
                if (left <= 0) break;
                left -= list[x].Miss;
                infeasible++; fixable--;
                list[x] = list[x] with
                {
                    Verdict = CoverageVerdict.Infeasible, BlockedNow = false, SearchMiss = false, DayProof = true,
                    Reason = $"{DayProofReason}（{list[x].ShiftSymbol}を担当できる{list[x].Capacity}人のうち、この日はほかの勤務の必要人数と取り合いになります）",
                };
            }
        }
        // Kotlin の sortWith は安定ソート。C# List<T>.Sort は不安定なので LINQ の OrderBy 系（安定）で揃える。
        list = list
            .OrderByDescending(s => s.Verdict == CoverageVerdict.Infeasible)
            .ThenByDescending(s => s.Miss)
            .ToList();

        return (list, total, infeasible, fixable);
    }

    /// <summary>
    /// [緩和案/IIS] 構造的に充足不可なシフトについて、担当追加(クロストレーニング)で解ける見込みを提示する。
    /// 候補は未活用(需要のあるシフトへの稼働が少ない)職員を優先。これは担当追加の「提案」であってデータは一切変更しない（採否は業務担当者が判断）。HF77準拠。
    /// </summary>
    private static List<string> BuildRelaxations(MagiState state, Problem p, int[][] norm, List<CoverageShortfall> shortfalls)
    {
        var relaxations = new List<string>();
            // [同根修正] need1 単独判定だと need2 単独定義シフトの需要を見落とす（上の miss 計算と同じ穴）。
            var demandShifts = Enumerable.Range(0, p.K)
                .Where(kk => Enumerable.Range(0, p.T).Any(jj => p.Need1[kk][jj] > 0 || (p.Use2 && p.Need2[kk][jj] > 0)))
                .ToHashSet();
            int DemandLoad(int i) => Enumerable.Range(0, p.T).Count(jj => demandShifts.Contains(norm[i][jj]));

            var infeasByShift = shortfalls.Where(s => s.Verdict == CoverageVerdict.Infeasible)
                .GroupBy(s => s.ShiftIndex)
                .Select(g => (Shift: g.Key, PeakMiss: g.Max(s => s.Miss)))
                .OrderByDescending(x => x.PeakMiss);

            foreach (var (k, peakMiss) in infeasByShift)
            {
                var sym = k >= 0 && k < state.Shifts.Count ? state.Shifts[k].Kigou : k.ToString();
                var cands = Enumerable.Range(0, p.S)
                    .Where(i => !p.CanDo(i, k))
                    .OrderBy(DemandLoad)
                    .Take(Math.Max(peakMiss + 1, Probe.MinRelaxCandidates))
                    .Select(i => i >= 0 && i < state.StaffList.Count ? state.StaffList[i].Name : $"#{i}")
                    .ToList();
                if (cands.Count > 0)
                {
                    relaxations.Add($"「{sym}」を担当できる人が足りません（多い日で{peakMiss}人不足）。" +
                        $"{string.Join("・", cands.Select(c => $"{c}さん"))}（勤務が少なめ）に「{sym}」の担当を追加すると、埋まりやすくなります");
                }
            }
        return relaxations;
    }

    /// <summary>
    /// [人員過剰(covO)の「なぜ減らないか」診断] covU診断(空き番/玉突き/希望固定/禁止連続)の対。在勤者を他シフトへ動かせば消えるはずの過剰が、
    /// なぜ最適化で解消されないかを枠ごとに示す。covO は軽い SOFT 族（重みは MirrorKeys.WeightOf）のため、動かした先で他の族が1点でも悪化すると isBetter に負ける
    /// ＝件数自体は「動かせるか」の構造診断であり「動かせるのに動いていない」ことの説明にはならない。[3.406.0] だから同じ目的関数で実際に 1 手試してから言う。
    /// 同じ日の 1 手で良くならない在勤者は、<paramref name="deepSurplus"/> のときだけ <see cref="FixSuggester"/>（「直し方を探す」と同じ探索＝ほかの人との交換・別の日への付け替えなど）まで試す。
    /// </summary>
    private static (List<CoverageSurplus> List, int Total) DiagnoseSurpluses(
        MagiState state, Problem p, int[][] norm, int[][] cov, ViolationReport report, bool deepSurplus = false)
    {
        bool C3nAt(int i, int j, int newK) => p.MakesForbiddenRun(norm, i, j, newK);
        var surplusList = new List<CoverageSurplus>();
        var totalSurplus = 0;
        // [3.406.0] 「動かせる」を目的関数で実際に試すための作業盤面と予算。checker は約72µs(3.395.0)なので
        //   実データ規模（過剰11枠×候補数人）なら数msに収まるが、上限を切って UI の再チェックを重くしない。
        var probe = norm.Copy2D();
        var probeBudget = Probe.SurplusProbeBudget;
        var deepBudgetMs = deepSurplus ? Probe.SurplusDeepBudgetMs : 0L;
        for (var j = 0; j < p.T; j++)
        {
            for (var k = 0; k < p.K; k++)
            {
                var got = cov[j][k];
                var excess = p.CovOCell(k, j, got);
                if (excess <= 0) continue;
                var need = got - excess;
                totalSurplus += excess;
                var sym = k >= 0 && k < state.Shifts.Count ? state.Shifts[k].Kigou : k.ToString();
                var pinned = 0; var forbid = 0; var cascade = 0; var free = 0;
                var pinnedIdx = new List<int>();
                // [3.406.0] 構造的に動かせる(free)ことと、最適化が採ることは別。covO は軽い SOFT 族で、
                //   移動先で他の族が1点でも悪化すると betterReport に負ける——すぐ上のコメント自身が
                //   「動かせるのに動いていない」ことの説明にはならないと書いているのに、下の hint は
                //   「最適化が未到達＝『変更案を探す』で解消可」と断言していた（3.401.0 の GuidedFix、
                //   3.344.0 の covU 側と同じ「診断が守れない約束をする」型）。実機ログ(2026-08-19)では
                //   covO 焦点の修復が275秒走ってなお 8件が残り、断言が実測に裏切られている。
                //   そこで同じ目的関数で実際に1手試してから言う。
                var freeImproving = 0;
                var deepImproving = 0;
                var deepTried = false;
                var probedAny = false;
                var famHits = new Dictionary<string, int>();   // 「主因」＝試した手のうち最も多く最重悪化を出した族
                for (var i = 0; i < p.S; i++)
                {
                    if (norm[i][j] != k) continue;   // このシフトの在勤者だけが移動候補
                    // [3.391.0] 実現不能な希望は凍結しない＝「希望固定で動かせない」と案内するのは誤り
                    //   （むしろ動かすと担当外セル=groupViol も同時に消える）。WishLocked へ統一。
                    if (p.WishLocked(i, j) && p.LockTo(i, j) == k) { pinned++; pinnedIdx.Add(i); continue; }   // 実現可能な本人希望＝動かすとpref化
                    var alts = p.AllowedShiftsForStaff(i).Where(m => m != k && !p.ExtBanned(i, j, m)).ToArray();   // 拡張希望の禁止へは最適化も置かない
                    if (alts.Length == 0) { forbid++; continue; }      // 担当可能な代替シフトが無い
                    var hasRoom = false; var blockedByC3n = true;
                    foreach (var m in alts)
                    {
                        if (C3nAt(i, j, m)) continue;
                        blockedByC3n = false;
                        // m へ1人足しても covO が増えない＝受け皿あり。
                        if (p.CovOCell(m, j, cov[j][m] + 1) <= p.CovOCell(m, j, cov[j][m])) { hasRoom = true; break; }
                    }
                    if (hasRoom)
                    {
                        free++;
                        // 実際に1人動かして目的関数が改善するかを、最適化と同じ betterReport で確かめる。
                        var improvedHere = false;
                        foreach (var m in alts)
                        {
                            if (probeBudget <= 0) break;
                            if (C3nAt(i, j, m)) continue;
                            if (p.CovOCell(m, j, cov[j][m] + 1) > p.CovOCell(m, j, cov[j][m])) continue;
                            probeBudget--;
                            probedAny = true;
                            probe[i][j] = m;
                            var after = UnifiedViolationChecker.Check(state, probe, p.QuantitativeRangeEval);
                            probe[i][j] = k;
                            if (UnifiedViolationChecker.BetterReport(after, report)) { freeImproving++; improvedHere = true; break; }
                            var worst = V6SearchOperators.WorstWorsenedFamily(after, report);
                            if (worst is not null) famHits[worst] = famHits.GetValueOrDefault(worst) + 1;
                        }
                        // 同じ日の 1 手で負けた在勤者だけ、ほかの人・別の日を含む手まで試す。
                        if (!improvedHere && deepBudgetMs > 0)
                        {
                            deepTried = true;
                            var t0 = EngineClock.NowMs();
                            // focusShift は日を指定できない（月単位の意味）ので、返った手がこの日の枠を動かすかをここで確かめる。
                            var deep = FixSuggester.Suggest(state, norm, focusStaff: i, focusShift: k, maxResults: 8,
                                deadlineMs: Math.Min(deepBudgetMs, Probe.SurplusDeepPerCallMs));
                            deepBudgetMs -= EngineClock.NowMs() - t0;
                            if (deep.Any(sug => sug.Ops.Any(o => o.Staff == i && o.Day == j))) deepImproving++;
                        }
                    }
                    else if (!blockedByC3n)
                    {
                        cascade++;   // 代替はあるが、どこも受け皿がない＝玉突きが必要
                    }
                    else
                    {
                        forbid++;    // 代替は全て禁止連続で塞がる
                    }
                }
                string hint;
                if (freeImproving > 0)
                    hint = $"在勤{freeImproving}人は他シフトへ移すだけで全体が良くなります（勤務表でこのセルの『変更案を探す』で解消できます）";
                else if (deepImproving > 0)
                    hint = "在勤者を1人だけ動かす手はありませんが、他の職員や別日と組み合わせれば全体が良くなります" +
                        "（勤務表でこのセルの『変更案を探す』で解消できます）";
                else if (free > 0 && (probedAny || deepTried))
                {
                    // 実際に試した範囲をそのまま言う（1 手の予算が尽きても、深いほうは別の予算で試している）。
                    var tried = probedAny && deepTried ? "1人で動かす手・他の職員や別日との組合せも" : deepTried ? "他の職員や別日との組合せも" : "1人動かす手は";
                    hint = $"移せる先はありますが、{tried}どれも他の条件を悪化させるため最適化は採用しません" +
                        "（この過剰を減らすには、その条件を緩めるか、過剰を受け入れる必要があります）";
                }
                else if (free > 0)
                    hint = "移せる先はありますが、全体が良くなるかの確認は途中で打ち切りました（過剰の枠が多いため）";
                else if (cascade > 0)
                    hint = "移動先はどこも定員一杯で、過剰シフトからの多人数入替（玉突き）が必要";
                else
                    hint = $"{sym}の人は本人の希望か禁止の並びで動かせません。希望を1件調整するか、担当を減らすと過剰が減りやすくなります";

                var blockedFamily = freeImproving == 0 && deepImproving == 0 && probedAny && famHits.Count > 0
                    ? MirrorKeys.All.Where(famHits.ContainsKey).MaxBy(f => famHits[f])
                    : null;
                surplusList.Add(new CoverageSurplus(j, DayLabel(state.StartDate, j), k, sym, need, got, excess,
                    blockedFamily,
                    $"{hint}。内訳: {sym}の{got}人のうち 動かせる{free}人・玉突き必要{cascade}人・本人の希望{pinned}人・禁止の並び{forbid}人",
                    pinnedIdx));
            }
        }
        surplusList = surplusList.OrderByDescending(s => s.Excess).ToList();

        return (surplusList, totalSurplus);
    }

    /// <summary>
    /// <c>V6PortAnalyzer.kt</c> 末尾のトップレベル関数 <c>dayLabel</c> の移植。
    /// <see cref="V6SanityPort.SafeDayLabel"/> とほぼ同一（<c>java.time.LocalDate.parse</c> の厳格パース・
    /// 月曜始まりの曜日インデックス・失敗時 <c>"{offset+1}日"</c> への退避）だが、<b>負のオフセットを
    /// 拒否する <c>require(offset &gt;= 0)</c> ガードを持たない</b>という1点だけが異なる別関数。
    /// 意図的に統合しない（<c>SafeDayLabel</c> と <c>ScheduleUtil.FormatDay</c> を別関数のまま保った
    /// のと同じ規律）。この差は <c>diagnoseCoverage</c>/<c>diagnoseForbiddenCell</c>/<c>buildDayRisks</c>
    /// のいずれの呼び出しでも 0 以上のループ変数しか渡らないため実際には踏まれないが、真に負の値が
    /// 渡ればここだけ <c>AddDays</c> で本物の逆算日付を返す（ガードで即座に諦めない）。
    /// テストで直接ロックできるよう internal（Kotlin 側に直接のユニットテストは無いが、この相違点は
    /// 重要なので C# 側で新規に固定する）。
    /// </summary>
    internal static string DayLabel(string startDate, int offset)
    {
        try
        {
            if (!DateOnly.TryParseExact(startDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var parsed))
                throw new FormatException($"'{startDate}' is not a valid yyyy-MM-dd date");
            var d = parsed.AddDays(offset);
            var weekday = "月火水木金土日"[((int)d.DayOfWeek + 6) % 7];
            return $"{d.Month}/{d.Day}({weekday})";
        }
        catch (Exception)
        {
            return $"{offset + 1}日";
        }
    }
}
