using System.Globalization;
using System.Linq;

namespace MagiEngine.V6;

/// <summary>
/// [フェーズ7ピース17] <c>V6FinalPort.kt</c> の残る小ヘルパー4件（995-1033行、<c>handleOptimize</c>
/// より後ろにテキスト上置かれるが本体には依存しない）: <see cref="CovUBlockedAmount"/>/
/// <see cref="CovUStructuralWall"/>/<see cref="FmtIter"/>/<see cref="CheckResultWorse"/>。
/// これで <c>handleOptimize</c> 自身（252-994行・piece 18/19）を除く <c>V6FinalPort.kt</c> の
/// 全メンバが移植済みとなる。
///
/// <see cref="CheckResultWorse"/> は本ファイル唯一の <c>public</c> メンバ（Kotlin原本も同様に
/// 唯一 <c>internal</c> でない=デフォルト可視性のメンバ）。keep-best の比較順（hard→weightedScore→
/// total）は <c>MirrorCore.betterReport</c>/<c>reportComparator</c> 相当（このC#移植では
/// <c>ViolationChecker.cs</c>、フェーズ3）と同じ順序で、3.287.0のコメントが明記するとおり
/// 「weighted改善・total悪化の正当な取引」を誤って悪化判定しないための順序（hard>=ガードは両clauseで維持）。
/// </summary>
public static partial class V6FinalPort
{
    /// <summary>
    /// [3.377.0] 残存 covU のうち「充足不可能」または「いまの希望・盤面のままでは埋められないと実証済み」の合計。
    /// </summary>
    internal static int CovUBlockedAmount(CoverageDiagnosis diag) =>
        diag.Shortfalls
            .Where(s => s.Verdict == CoverageVerdict.Infeasible || s.BlockedNow)
            .Sum(s => s.Miss);

    /// <summary>[3.692.0] 残存分析の covU 壁の理由。「実証済み」は証明つきの枠（充足不可・候補なし）だけ＝限定探索の不発（SearchMiss）は「試した入れ替えでは埋まらなかった」。</summary>
    internal static string CovUWallWhy(int wall, int searchMissAmount)
    {
        var miss = Math.Min(wall, Math.Max(0, searchMissAmount));
        var proven = wall - miss;
        if (miss == 0) return "いまの希望・担当・上限のままでは埋められないと実証済み";
        if (proven == 0) return "試した入れ替えでは埋まらなかった";
        return $"実証済み{proven}件・試した入れ替えでは埋まらなかった{miss}件";
    }

    /// <summary>
    /// [3.377.0] 残存 covU のうち「もう直せない」ぶん。
    ///
    /// 旧実装は <c>hardFloor</c>（有資格者数ベースの静的下限）しか見ておらず、実データでいちばん多い
    /// 「担当者は足りるが**いまの希望・禁止連続では埋められない**」枠を丸ごと「まだ狙える」へ入れていた。
    /// 供給不足（floor）と いま埋められない（blocked）の**どちらか大きいほう**を壁として扱う
    /// （blocked は verdict=Infeasible も含むので通常は floor を包含する。両方0なら壁なし＝従来どおり全部 open）。
    /// </summary>
    internal static int CovUStructuralWall(int covUNow, int hardFloor, int blockedMiss)
    {
        if (covUNow <= 0) return 0;
        var floorPart = hardFloor > 0 && covUNow <= hardFloor ? covUNow : 0;
        return Math.Min(covUNow, Math.Max(floorPart, Math.Max(blockedMiss, 0)));
    }

    /// <summary>[3.375.0] 反復数を読める形に（例: 54476513 → 5,447万）。停滞ログで桁を一目で掴むため。</summary>
    internal static string FmtIter(long n) => n switch
    {
        < 0 => "?",
        < 10_000 => $"{n}回",
        < 100_000_000 => $"{(n / 10_000).ToString("N0", CultureInfo.InvariantCulture)}万回",
        _ => $"{(n / 100_000_000).ToString("N0", CultureInfo.InvariantCulture)}億回",
    };

    /// <summary>
    /// [3.513.0/バグ修正・Kotlin原本と同日同期] 番兵発火時の復帰盤面は <c>inputReport</c>（比較の基準）と
    /// 揃うよう常に <paramref name="cappedInput"/>（個人上限 0 のセルを外した入力）を返す。旧実装は
    /// <c>normInput</c>（外す前の生入力）へ戻していたため、番兵発火時に finalReport（cappedInput 基準＝
    /// 上限 0 のセルを外した集計）と finalSched（外す前の盤面）が食い違い、「report は違反なしと言うのに
    /// 実際の盤面には残っている」状態を返し得た。
    /// </summary>
    internal static int[][] SentinelSchedule(string? regression, int[][] cappedInput, int[][] refSched) =>
        regression != null ? cappedInput : refSched;

    /// <summary>[3.575.0, Kotlin原本] 最終番兵が比較する「パイプラインの主要な段」の1つ（入力/探索/統合/後処理）。
    /// <paramref name="Sched"/> はその段が実際に持つ盤面（[3.513.0]の教訓＝「入力」段は正規化前の生入力ではなく
    /// cappedInput＝inputReportと同じ基準の盤面を渡すこと）。</summary>
    internal sealed record StageCandidate(string Label, int[][] Sched, ViolationReport Report);

    /// <summary>個人上限 0 のセル（IsCapZeroCell）を含む段を外す。入力（先頭＝入口で外し済み）は必ず残す。</summary>
    internal static List<StageCandidate> ExcludeCapZeroStages(Problem p, IReadOnlyList<StageCandidate> stages) =>
        stages.Where((st, idx) => idx == 0 || p.CapZeroCells(st.Sched).Count == 0).ToList();

    /// <summary>上限0のセルを含む段（入力以外）から、入口と同じ手順（ClearCappedCells）でそのセルを外した盤面を作る。
    /// 探索が上限0のセルを抱えたまま進むと全段が ExcludeCapZeroStages で外れ、入口の盤面へ戻って探索の成果を丸ごと失う。
    /// これを候補に足すだけなので選ばれる結果は悪化しない。外し切れない盤面・手動固定を崩す盤面は足さない。</summary>
    internal static List<StageCandidate> ClearedCapZeroStages(MagiEngine.Model.MagiState state, Problem p,
        IReadOnlyList<StageCandidate> stages, bool quantitativeRangeEval)
    {
        var res = new List<StageCandidate>();
        foreach (var st in stages.Skip(1))
        {
            if (p.CapZeroCells(st.Sched).Count == 0) continue;
            var cleared = V6NativeOptimizer.ClearCappedCells(state, st.Sched, quantitativeRangeEval).Schedule;
            if (p.CapZeroCells(cleared).Count > 0 || !p.HoldsManualPins(cleared)) continue;
            res.Add(new StageCandidate($"{st.Label}（上限0を外す）", cleared,
                UnifiedViolationChecker.Check(state, cleared, quantitativeRangeEval)));
        }
        return res;
    }

    /// <summary>
    /// 上限 0 のセルを含む段（入力以外）ごとに、日の上限 0 のセルだけ残した盤面（DayCapKeptBaseline）を、全部外した盤面より必須が少ないときだけ
    /// 候補に足す（Kotlin <c>dayCapKeptStages</c>、Android 3.727.131）。外した盤面を土台に DayCapHardRelief が同じセルを置き直すと、土台が探索の段に偏り
    /// 後処理の良い盤面を取りこぼしていた（sept2026）。入力は呼び出し側が扱う。手動固定・拡張希望の禁止（日の上限 0 は除く）・希望固定の検査は呼び出し側。
    /// </summary>
    internal static List<StageCandidate> DayCapKeptStages(MagiEngine.Model.MagiState state, Problem p,
        IReadOnlyList<StageCandidate> stages, bool quantitativeRangeEval)
    {
        var res = new List<StageCandidate>();
        foreach (var st in stages.Skip(1))
        {
            if (p.CapZeroCells(st.Sched).Count == 0) continue;
            var cleared = V6NativeOptimizer.ClearCappedCells(state, st.Sched, quantitativeRangeEval).Schedule;
            var kept = V6NativeOptimizer.DayCapKeptBaseline(state, st.Sched, UnifiedViolationChecker.Check(state, cleared, quantitativeRangeEval), quantitativeRangeEval);
            if (kept is { } k && p.HoldsManualPins(k.Schedule)) res.Add(new StageCandidate($"{st.Label}（上限0の日を保つ）", k.Schedule, k.Report));
        }
        return res;
    }

    /// <summary>拡張希望の禁止を入力から新しく置いた段を外す。入力（先頭）は必ず残す。</summary>
    internal static List<StageCandidate> ExcludeExtBanStages(Problem p, int[][] input, IReadOnlyList<StageCandidate> stages) =>
        stages.Where((st, idx) => idx == 0 || p.KeepsExtBan(input, st.Sched)).ToList();

    /// <summary>禁止を新しく置いた段（入力以外）から、そのセルを入力の値へ戻した盤面を作る。候補に足すだけなので選ばれる結果は悪化しない。</summary>
    internal static List<StageCandidate> RevertedExtBanStages(MagiEngine.Model.MagiState state, Problem p, int[][] input,
        IReadOnlyList<StageCandidate> stages, bool quantitativeRangeEval)
    {
        var res = new List<StageCandidate>();
        foreach (var st in stages.Skip(1))
        {
            var cells = p.ExtBanNewCells(input, st.Sched);
            if (cells.Count == 0) continue;
            var back = st.Sched.Copy2D();
            foreach (var (i, j) in cells) back[i][j] = input[i][j];
            if (!p.KeepsExtBan(input, back) || !p.HoldsManualPins(back) || p.CapZeroCells(back).Count > 0) continue;
            res.Add(new StageCandidate($"{st.Label}（拡張希望の禁止を戻す）", back,
                UnifiedViolationChecker.Check(state, back, quantitativeRangeEval)));
        }
        return res;
    }

    /// <summary>ExcludeExtBanStages で外した段ごとの W ログ（候補生成の漏れの目印。セルは先頭 5 件）。</summary>
    internal static List<MirrorLog> ExtBanLogs(MagiEngine.Model.MagiState state, Problem p, int[][] input, IReadOnlyList<StageCandidate> stages)
    {
        var logs = new List<MirrorLog>();
        foreach (var st in stages.Skip(1))
        {
            var cells = p.ExtBanNewCells(input, st.Sched);
            if (cells.Count == 0) continue;
            var parts = cells.Take(5).Select(c =>
            {
                var k = st.Sched[c.I][c.J];
                var name = c.I < state.StaffList.Count ? state.StaffList[c.I].Name : c.I.ToString();
                var sym = k < state.Shifts.Count ? state.Shifts[k].Kigou : k.ToString();
                return $"{name}/{c.J + 1}日目/{sym}";
            });
            logs.Add(new MirrorLog(level: "W", tag: "Sentinel",
                message: $"{st.Label}の盤面に拡張希望の禁止が{cells.Count}件新しく置かれていたため、戻した盤面を候補にしました（多重防御）: {string.Join("、", parts)}"));
        }
        return logs;
    }

    /// <summary>ExcludeCapZeroStages で外した段ごとの W ログ（違反セルは先頭 5 件）。</summary>
    internal static List<MirrorLog> CapZeroLogs(MagiEngine.Model.MagiState state, Problem p, IReadOnlyList<StageCandidate> stages)
    {
        var logs = new List<MirrorLog>();
        foreach (var st in stages.Skip(1))
        {
            var cells = p.CapZeroCells(st.Sched);
            if (cells.Count == 0) continue;
            var parts = cells.Take(5).Select(c =>
            {
                var k = st.Sched[c.I][c.J];
                var name = c.I < state.StaffList.Count ? state.StaffList[c.I].Name : c.I.ToString();
                var sym = k < state.Shifts.Count ? state.Shifts[k].Kigou : k.ToString();
                return $"{name}/{c.J + 1}日目/{sym}";
            });
            logs.Add(new MirrorLog(level: "W", tag: "Sentinel",
                message: $"{st.Label}の盤面に上限0の勤務が{cells.Count}件あったため、外した盤面を候補にしました（多重防御）: {string.Join("、", parts)}"));
        }
        return logs;
    }

    /// <summary>[3.575.0, Kotlin原本] ReportComparer で候補中の最良を選ぶ（同値なら早い段を残す）。</summary>
    /// <summary>Kotlin <c>identitySwapLog</c>: 入力に無かった必須違反（族・場所）と解消した必須違反の 1 行。新しく生まれたものが無ければ空。</summary>
    internal static List<MirrorLog> IdentitySwapLog(MagiEngine.Model.MagiState state, ViolationReport input, ViolationReport final)
    {
        var born = ViolationIdentity.NewHard(input, final);
        if (born.Count == 0) return new List<MirrorLog>();
        var gone = ViolationIdentity.Keys(input, hardOnly: true);
        gone.ExceptWith(ViolationIdentity.Keys(final, hardOnly: true));
        static string Fam(IEnumerable<ViolationKey> ks) => string.Join("・", ks.GroupBy(k => k.Family).Select(g => $"{FixApplyGate.FamLabel(g.Key)}{g.Count()}"));
        string Where(ViolationKey k) => k.Space switch
        {
            ViolationKey.Kind.Cell => $"{(k.A < state.StaffList.Count ? state.StaffList[k.A].Name : k.A.ToString())}/{k.B + 1}日目",
            ViolationKey.Kind.Need => $"{(k.A < state.Shifts.Count ? state.Shifts[k.A].Kigou : k.A.ToString())}/{k.B + 1}日目",
            _ => $"{(k.A < state.StaffList.Count ? state.StaffList[k.A].Name : k.A.ToString())}/{(k.B < state.Shifts.Count ? state.Shifts[k.B].Kigou : k.B.ToString())}",
        };
        var msg = $"入力に無かった必須違反 {born.Count}件（{Fam(born)}）・入力の必須で解消 {gone.Count}件" +
            (gone.Count == 0 ? "" : $"（{Fam(gone)}）") + $"。必須の件数は {input.Hard}→{final.Hard}（採否は件数で比べる）。" +
            "例: " + string.Join("、", born.Take(3).Select(k => $"{FixApplyGate.FamLabel(k.Family)} {Where(k)}"));
        return new List<MirrorLog> { new(level: "W", tag: "必須の入れ替わり", message: msg) };
    }

    internal static StageCandidate PickBestStage(IReadOnlyList<StageCandidate> candidates) =>
        candidates.Aggregate((a, b) => UnifiedViolationChecker.BetterReport(b.Report, a.Report) ? b : a);

    /// <summary>
    /// [3.287.0 keep-best統一] 判定順を hard→weightedScore→total へ（<c>betterReport</c> と同順）。
    /// 旧: total が第2キーで、weighted改善・total悪化の正当な結果（重い族を直し軽い族を差し出す取引）まで
    /// 「違反総数が悪化」として入力へ復帰させ得た。weighted を第2キーに昇格し、total は weighted 非改善時のみ判定。
    /// hard>= ガード（HARD改善結果を誤って悪化判定しない）は両clauseで維持。
    /// </summary>
    public static string? CheckResultWorse(ViolationReport? before, ViolationReport after)
    {
        if (before is null) return null;
        if (after.Hard > before.Hard) return $"HARDが悪化しました: {before.Hard} -> {after.Hard}";
        if (after.Hard >= before.Hard && after.WeightedScore > before.WeightedScore)
            return $"重み付きスコアが悪化しました: {(long)before.WeightedScore} -> {(long)after.WeightedScore}";
        if (after.Hard >= before.Hard && after.WeightedScore >= before.WeightedScore && after.Total > before.Total)
            return $"違反総数が悪化しました: {before.Total} -> {after.Total}";
        return null;
    }

    /// <summary>回数固定だけが止めた手の記録を合わせる（後処理と上限 0 の日の救済、Android 3.727.170）。どちらも無ければ null。</summary>
    internal static PinBlockAttribution? MergedPinBlocks(params PinBlockAttribution?[] of)
    {
        var all = of.Where(b => b is not null).ToList();
        if (all.Count == 0) return null;
        var merged = new PinBlockAttribution();
        foreach (var b in all) merged.Merge(b!);
        return merged;
    }
}
