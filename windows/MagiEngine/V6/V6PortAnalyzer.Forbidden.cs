using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>禁止連続(c3n)違反 run の1セルの脱出可否分類。</summary>
public enum ForbiddenCellEscape
{
    /// <summary>安全な代替シフトが存在（適用すれば HARD が厳密に減る＝探索未到達の可能性）。</summary>
    Free,
    /// <summary>直接は離脱元シフトが covU 化するが、玉突き連鎖（<see cref="V6SearchOperators.FindCovUChain"/>）で埋め直せることを実証済み。</summary>
    Chain,
    /// <summary>代替は全て新たな禁止連続を作るが、隣接日調整（<see cref="V6SearchOperators.TryFixForbiddenRunViaAdjacentDay"/>）で崩せることを実証済み。</summary>
    Adjacent,
    /// <summary>1 マスの変更で必須違反の合計は減るが、抜けた席の人員不足など別の無理が出る（「変更案を探す」は出さない。作り直せば採られる）。</summary>
    Remake,
    /// <summary>本人の希望で固定（希望セルは wishLocked＝探索が動かさない。動かしても正味の HARD 件数が減らないときだけ名乗る。分類自体は下記の raw hard 件数比較で決まり重みには依存しない）。</summary>
    Pinned,
    /// <summary>全ての代替が塞がっている（新たな禁止連続・covU受け皿なし・代替シフトなし）。</summary>
    Blocked,
}

/// <summary>禁止連続(c3n)違反 run 1件ぶんのセル別診断。</summary>
public sealed record ForbiddenRunCell(
    int DayIndex,
    string DayLabel,
    string ShiftSymbol,
    ForbiddenCellEscape Escape,
    /// <summary>分類の根拠（代替の内訳件数など）。</summary>
    string Detail,
    /// <summary><see cref="ForbiddenCellEscape.Pinned"/> のうち、手で固定したマス（直すのは本人との相談でなく、勤務表で固定を外すこと）。</summary>
    bool ByHand = false,
    /// <summary><paramref name="ByHand"/> のうち、固定を外しても本人の希望で残るマス（希望が同じシフトか、希望のシフトへ動いても禁止の並びになる）。</summary>
    bool AlsoWish = false,
    /// <summary><see cref="ForbiddenCellEscape.Pinned"/> のうち、固定を外してもこのマスを変えるだけでは崩せないマス（代わりに入れるシフトか、抜けた席に入る人が要る）。</summary>
    bool Stuck = false);

/// <summary>禁止連続(c3n)違反 run 1件の診断（<see cref="CoverageShortfall"/>/<see cref="CoverageSurplus"/> と対の存在）。</summary>
public sealed record ForbiddenRunDiag(
    int StaffIndex,
    string StaffName,
    int StartDay,
    /// <summary>例: "Cｱ→Aｱ"（禁止パターンの記号列）。</summary>
    string SeqLabel,
    IReadOnlyList<ForbiddenRunCell> Cells,
    /// <summary>run 全体の判定と次の一手の案内。</summary>
    string Hint,
    /// <summary>ほかの人や別の日との組み合わせまで探した結果（<see cref="V6PortAnalyzer.ConfirmForbiddenWalls"/>）。null＝まだ探していないか時間切れ。</summary>
    bool? OneMove = null)
{
    public bool Escapable => OneMove == true || Cells.Any(c => c.Escape is not (ForbiddenCellEscape.Pinned or ForbiddenCellEscape.Blocked));

    /// <summary>見つかっているのは、別の無理が出る手だけ（<see cref="ForbiddenCellEscape.Remake"/>）。</summary>
    public bool RemakeOnly => Hint == V6PortAnalyzer.ForbiddenRemakeHint;

    /// <summary>全セルが本人の希望か手の固定＝辞書式意味論（pref &gt; c3n）の下で証明相当の壁。3.284.0 の区別を値で持つ（3.643.0）。</summary>
    public bool Certified => Cells.Count > 0 && Cells.All(c => c.Escape == ForbiddenCellEscape.Pinned);

    /// <summary><see cref="Certified"/> のうち、希望か手の固定を 1 か所変えれば崩せる run（<see cref="ForbiddenRunCell.Stuck"/> でない固定がある）。</summary>
    public bool OneRelease => Certified && Cells.Any(c => !c.Stuck);
    /// <summary>希望を 1 件変えるだけで崩せるマスがある。</summary>
    public bool FreedByWish => Cells.Any(c => !c.Stuck && !c.ByHand);
    /// <summary>手の固定を 1 つ外すだけで崩せるマスがある。</summary>
    public bool FreedByUnpin => Cells.Any(c => !c.Stuck && c.ByHand && !c.AlsoWish);
}

/// <summary>
/// [3.280.0] 禁止連続(c3n, HARD)の「なぜ崩せないか」診断。CoverageDiag（covU/covO）と対。
/// 実機で c3n=1 が HARD 専任ワーカー67エポックでも不動だった事例（2026-12 データ・アリフ Cｱ→Aｱ）で、
/// 「構造的に不能」か「探索漏れ」かをログから判別できなかった穴を埋める。読取専用・スコア不変。
/// </summary>
public sealed record ForbiddenRunDiagnosis(
    int TotalRuns,
    IReadOnlyList<ForbiddenRunDiag> Runs)
{
    public bool HasRuns => TotalRuns > 0;

    /// <summary>全 run が塞がっている（固定だけでできた run と、試した手では崩せなかった run）。</summary>
    public bool AllBlocked => HasRuns && Runs.All(r => !r.Escapable);

    /// <summary>全 run が証明相当（全セル希望固定）で塞がっている。それ以外の塞がりは「探索手の全滅」＝経験的な壁（3.643.0）。</summary>
    public bool AllBlockedCertified => HasRuns && Runs.All(r => r.Certified);

    /// <summary>塞がっているか、別の無理が出る手しか見つかっていない run のうち、証明相当でなく、組み合わせの手もまだ探していないもの。</summary>
    public IReadOnlyList<ForbiddenRunDiag> UncheckedWalls => Runs.Where(r => (!r.Escapable || r.RemakeOnly) && !r.Certified && r.OneMove is null).ToList();

    /// <summary>診断ログ（エクスポートされる「MAGI ログ」に載る形式の文字列）。</summary>
    public IReadOnlyList<string> LogLines()
    {
        if (!HasRuns) return Array.Empty<string>();
        var lines = new List<string>();
        lines.Add($"[W] ForbiddenDiag: 禁止連続(c3n) {TotalRuns}件 — なぜ崩せないか");
        foreach (var r in Runs.Take(6))
        {
            var cellsTxt = string.Join(" / ", r.Cells.Select(c =>
            {
                var tag = c.Escape switch
                {
                    ForbiddenCellEscape.Free => "崩せる",
                    ForbiddenCellEscape.Chain => "玉突きで崩せる",
                    ForbiddenCellEscape.Adjacent => "隣接日調整で崩せる",
                    ForbiddenCellEscape.Remake => "作り直せば崩せる",
                    ForbiddenCellEscape.Pinned => c.AlsoWish ? "希望と手で固定" : c.ByHand ? "手で固定" : "希望固定",
                    ForbiddenCellEscape.Blocked => "塞がり",
                    _ => c.Escape.ToString(),
                };
                return $"{c.DayLabel}={c.ShiftSymbol}:{tag}({c.Detail})";
            }));
            lines.Add($"[W] ForbiddenDiag: {r.StaffName} {r.SeqLabel} — {cellsTxt}");
            lines.Add($"[W] ForbiddenDiag: {r.StaffName} {r.SeqLabel} → {r.Hint}");
        }
        if (Runs.Count > 6) lines.Add($"[W] ForbiddenDiag: ほか{Runs.Count - 6}件");
        return lines;
    }
}

public static partial class V6PortAnalyzer
{
    /// <summary>[3.712.0] 禁止の並びを玉突きか隣の日の調整で崩せるときの説明（画面は行に出さず「詳しく」に 1 回）。</summary>
    public const string ForbiddenChainHint = "1セルを変えるだけでは崩せませんが、複数人の入れ替え（玉突き）か隣の日の調整で崩せます。もう一度つくると直る場合があります";

    /// <summary>崩すと別の無理が出るが、必須違反の合計は減るときの説明（希望や手の固定を外した直後、作り直す前にも出る）。</summary>
    public const string ForbiddenRemakeHint = "崩すと、抜けた席の人員不足など別の無理が出ますが、必須違反の合計は減ります。もう一度つくると直る場合があります";

    /// <summary>全部のマスが固定で、どれを 1 つ外しても崩せないとき（<see cref="ForbiddenRunCell.Stuck"/>）の次の一手。</summary>
    public const string ForbiddenReleaseNotEnough = "1か所だけ変えても、崩せる手は見つかりませんでした。代わりに入れるシフトか、代わりに入れる人も増やしてください";

    /// <summary>並びのセルだけでは塞がっているが、ほかの人や別の日と組み合わせると崩せるときの説明（<see cref="ConfirmForbiddenWalls"/>）。</summary>
    public const string ForbiddenOneMoveHint = "この並びのマスだけでは崩せませんが、ほかの人や別の日と組み合わせると崩せます。勤務表のこの並びのセルから『変更案を探す』で直せます（当てると必須違反が減ります）";

    /// <summary>塞がっている並びの説明のうち、試した範囲の部分。<see cref="ConfirmForbiddenWalls"/> が探し終えて無ければ <see cref="ForbiddenTriedWide"/> に替える。</summary>
    public const string ForbiddenTriedCells = "各セルで試したのは 1 セルの変更・そのセルを起点にした人員の玉突き・隣の日の調整までで、" +
        "いずれも不成立でした（複数日にまたがる 2 人の入れ替えなどは試していません）。";
    public const string ForbiddenTriedWide = "各セルの変更・人員の玉突き・隣の日の調整のほか、ほかの人や別の日と組み合わせる手も探しましたが、崩せる手は見つかりませんでした。";

    /// <summary>
    /// 塞がっていると出た並び（<see cref="ForbiddenRunDiagnosis.UncheckedWalls"/>）に、画面の「変更案を探す」と同じ探索（<see cref="FixSuggester"/>、同じ規則）を
    /// 職員ごとに 1 回かけて、崩す手が本当に無いかを確かめる。この並びを消して必須違反を減らす手（<see cref="BreaksForbiddenRun"/>）があれば
    /// <see cref="ForbiddenRunDiag.OneMove"/>＝true（崩せる側へ移す）、探し終えて無ければ false。時間切れで見つからなかった並びはそのまま（確かめたと言わない）。
    /// 多段の玉突きの段は、残り時間の半分・最長 1.5 秒まで（<see cref="FixSuggester"/> の決まり）＝無いことは不能の証明ではない。
    /// 数秒かかるので、勤務表を待たせない別の仕事から呼ぶ。
    /// </summary>
    public static ForbiddenRunDiagnosis ConfirmForbiddenWalls(
        MagiState state, int[][] schedule, ForbiddenRunDiagnosis diag, long budgetMs = Probe.WallBudgetMs)
    {
        var p = ScheduleUtil.CachedProblem(state);
        var norm = ScheduleUtil.NormalizeSchedule(schedule, p);
        var t0 = EngineClock.NowMs();
        var result = new Dictionary<(int Staff, int Day, string Seq), bool>();
        static (int, int, string) KeyOf(ForbiddenRunDiag r) => (r.StaffIndex, r.StartDay, r.SeqLabel);
        foreach (var runs in diag.UncheckedWalls.GroupBy(r => r.StaffIndex))
        {
            var staff = runs.Key;
            var left = Math.Min(Probe.WallPerStaffMs, budgetMs - (EngineClock.NowMs() - t0));
            if (left <= 0) break;
            var found = FixSuggester.SuggestResult(state, norm, focusStaff: staff, maxResults: int.MaxValue, deadlineMs: left, ejectionChain: true);
            foreach (var r in runs)
            {
                var breaks = found.Suggestions.Any(s => s.DeltaHard < 0 && BreaksForbiddenRun(p, norm[staff], r, s.Ops));
                if (breaks || !found.TimedOut) result[KeyOf(r)] = breaks;
            }
        }
        if (result.Count == 0) return diag;
        var after = diag.Runs.Select(r => !result.TryGetValue(KeyOf(r), out var breaks) ? r
            : breaks ? r with { OneMove = true, Hint = ForbiddenOneMoveHint }
            : r with { OneMove = false, Hint = r.Hint.Replace(ForbiddenTriedCells, ForbiddenTriedWide, StringComparison.Ordinal) });
        return diag with { Runs = after.OrderBy(r => r.Escapable).ToList() };
    }

    /// <summary>案 <paramref name="ops"/> を当てると、並び <paramref name="run"/> の日のどれかが、どの禁止の並びにも入らなくなるか（セルの画面が「このセルの禁止の並びが消える案」と見分けるのと同じ物差し）。
    /// 別の禁止の並びに替わるだけの案は、必須がほかで減っていても崩したと数えない。</summary>
    private static bool BreaksForbiddenRun(Problem p, int[] row, ForbiddenRunDiag run, IReadOnlyList<FixCell> ops)
    {
        var after = (int[])row.Clone();
        foreach (var op in ops) if (op.Staff == run.StaffIndex) after[op.Day] = op.ToShift;
        var inRun = new bool[p.T];
        foreach (var c in p.Cons3n)
            for (var j0 = 0; j0 <= p.T - c.Seq.Length; j0++)
                if (Enumerable.Range(0, c.Seq.Length).All(l => after[j0 + l] == c.Seq[l]))
                    for (var l = 0; l < c.Seq.Length; l++) inRun[j0 + l] = true;
        return run.Cells.Any(x => !inRun[x.DayIndex]);
    }

    /// <summary>
    /// [3.280.0] 禁止連続(c3n)の「なぜ崩せないか」診断。<see cref="DiagnoseCoverage"/> と同じ設計思想:
    /// エンジンは変更せず現在の解だけを読み取り、違反 run の各セルについて「単一セル変更で崩せるか」を
    /// HARD 意味論（c3n 正味減・pref・covU 離脱穴）で厳密に分類する。
    ///  - Free: 安全な代替あり＝適用すれば HARD が厳密に減り、「変更案を探す」もその案を出す＝探索未到達の可能性。
    ///  - Chain: 離脱元が covU 化するが FindCovUChain（探索本体と同一関数・8 seed）で埋め直せることを実証。
    ///  - Adjacent: 代替は全て新たな禁止連続を作るが、隣接日調整（TryFixForbiddenRunViaAdjacentDay=
    ///    探索本体と同一関数）で崩せることを実証。
    ///  - Remake: 代替へ動かすと必須の合計は減るが、別の無理が出るので「変更案を探す」は出さない＝作り直せば採られる。
    ///  - Pinned: 本人希望どおりのセルで、かつどの代替も<b>正味の HARD を減らせない</b>＝isBetter が正しく却下。
    ///    （3.311.0 で厳密化。旧実装は希望が一致した時点で無条件に固定扱いしており、1セルが複数の
    ///    禁止連続 fire に関与する局面で偽の壁を作っていた。）
    ///  - Blocked: 全代替が「新たな禁止連続」か「covU 受け皿なし」＝この希望・担当のままでは崩せない。
    /// 3.263.0 の教訓（「玉突きが必要」と楽観的に言うだけでは壁を誤解させる）に従い、Chain/Adjacent は
    /// 実際に探索本体の関数で成立を確認してからそう名乗る。読取専用・スコアリング不変。
    /// </summary>
    public static ForbiddenRunDiagnosis DiagnoseForbiddenRuns(
        MagiState state,
        int[][]? schedule = null)
    {
        var sched = schedule ?? state.Schedule.ToIntArray2D();
        var p = ScheduleUtil.CachedProblem(state);
        var norm = ScheduleUtil.NormalizeSchedule(sched, p);
        var cov = ScheduleUtil.Coverage(p, norm);
        var before = new Lazy<ViolationReport>(() => UnifiedViolationChecker.Check(state, norm));
        var runs = new List<ForbiddenRunDiag>();
        var seen = new HashSet<string>();   // 重複ルール（DuplicateSeq）由来の同一 run を1件に集約
        foreach (var c in p.Cons3n)
        {
            var seq = c.Seq;
            var d = seq.Length;
            if (d == 0 || d > p.T) continue;
            var seqLabel = string.Join("→", seq.Select(k => ShiftSym(state, k)));
            for (var i = 0; i < p.S; i++)
            {
                var j0 = 0;
                while (j0 <= p.T - d)
                {
                    var z = 0;
                    for (var l = 0; l < d; l++) if (norm[i][j0 + l] == seq[l]) z++;
                    if (z != d) { j0++; continue; }   // checker の forbidden 窓完全一致と同一意味論
                    var key = $"{i},{j0},{seqLabel}";
                    if (!seen.Add(key)) { j0++; continue; }
                    var cells = new List<ForbiddenRunCell>();
                    for (var l = 0; l < d; l++)
                    {
                        var j = j0 + l;
                        var cur = norm[i][j];
                        cells.Add(DiagnoseForbiddenCell(state, p, norm, cov, i, j, cur, before));
                    }
                    var pinnedCells = cells.Where(x => x.Escape == ForbiddenCellEscape.Pinned).ToList();
                    var byHand = pinnedCells.Where(x => x.ByHand).ToList();
                    var pinnedDays = string.Join("・", pinnedCells.Where(x => !x.ByHand || x.AlsoWish).Select(x => x.DayLabel));
                    var handDays = string.Join("・", byHand.Select(x => x.DayLabel));
                    string hint;
                    if (cells.Any(x => x.Escape == ForbiddenCellEscape.Free))
                    {
                        hint = "安全に崩せる手があります。勤務表のこの並びのセルから『変更案を探す』で直せます（当てると必須違反が減ります）";
                    }
                    else if (cells.Any(x => x.Escape == ForbiddenCellEscape.Chain || x.Escape == ForbiddenCellEscape.Adjacent))
                    {
                        hint = ForbiddenChainHint;
                    }
                    else if (cells.Any(x => x.Escape == ForbiddenCellEscape.Remake))
                    {
                        hint = ForbiddenRemakeHint;
                    }
                    // [3.284.0/外部レビュー] 「証明」の強さを分ける: 全セル希望固定は「本人希望どおりの並びが
                    //   禁止パターンを構成」＝raw hard 件数の下で証明相当（分類は重みに依存しない）。それ以外の塞がり
                    //   (受け皿なし等)は「現在の探索手(単独変更・玉突き連鎖・隣接日調整)を検証して全て不成立」
                    //   という強い証拠であり、全勤務表空間の数学的な非充足証明ではない＝断定を避けた表現にする。
                    else if (cells.All(x => x.Escape == ForbiddenCellEscape.Pinned) && byHand.Count > 0)
                    {
                        hint = "固定どおりに入れると禁止の並びになります（" +
                            string.Join(" / ", new[] { pinnedDays.Length > 0 ? $"本人の希望: {pinnedDays}" : null, $"手で固定したマス: {handDays}" }.Where(x => x != null)) + "）。" +
                            "固定を変えない限り、どう組んでもこの禁止の並びは残ります。" +
                            ForbiddenReleaseText(cells) + ScoreHintOf(cells);
                    }
                    else if (cells.All(x => x.Escape == ForbiddenCellEscape.Pinned))
                    {
                        hint = $"本人の希望どおりに入れると禁止の並びになります（本人の希望: {pinnedDays}）。" +
                            "希望を変えない限り、どう組んでもこの禁止の並びは残ります。" +
                            ForbiddenReleaseText(cells) + ScoreHintOf(cells);
                    }
                    else
                    {
                        hint = "全セルが塞がっています" +
                            (pinnedDays.Length > 0 ? $"（本人の希望: {pinnedDays}）" : "") +
                            (handDays.Length > 0 ? $"（手で固定したマス: {handDays}）" : "") +
                            "。" + ForbiddenTriedCells +
                            "周辺の希望を1件調整するか、担当を追加してください" + ScoreHintOf(cells);
                    }
                    var staffName = i >= 0 && i < state.StaffList.Count ? state.StaffList[i].Name : $"#{i}";
                    runs.Add(new ForbiddenRunDiag(i, staffName, j0, seqLabel, cells, hint));
                    j0++;
                }
            }
        }
        // 構造的に塞がっている run（＝業務担当者の対処が必要）を先頭へ。Kotlin の sortWith は安定ソート、
        // C# の OrderBy も安定ソートなので直接対応する（false=escapable でない、が true より前に来る）。
        runs = runs.OrderBy(r => r.Escapable).ToList();
        return new ForbiddenRunDiagnosis(runs.Count, runs);
    }

    /// <summary>
    /// [3.343.0] 多段手（隣接日調整）を当てた行が、<b>正味の HARD</b> で改善しているか。
    /// c3n も pref も HARD の件数和なので同じ単位で足して比べる。TryFixForbiddenRunViaAdjacentDay と
    /// その内部の FindCovUChain は他職員の希望固定を守るため、行 [i] だけを見れば足りる。
    /// </summary>
    private static bool NetHardImproves(
        Problem p, int[][] before, int[][] after, int i, int c3nBefore)
    {
        var afterRow = new int[p.T];
        for (var t = 0; t < p.T; t++) afterRow[t] = after[i][t];
        var c3nAfter = C1DeltaPrefilter.StaffC3nFires(p, afterRow);
        return c3nAfter + PrefMissesOf(p, after, i) + C3wOf(p, after, i) + ExtWishOf(p, after, i) <
            c3nBefore + PrefMissesOf(p, before, i) + C3wOf(p, before, i) + ExtWishOf(p, before, i);
    }

    /// <summary>職員 [i] の行の c3w（希望の前日に禁止, HARD）件数。</summary>
    private static int C3wOf(Problem p, int[][] board, int i)
    {
        var n = 0;
        for (var d = 0; d < p.T; d++)
            if (p.C3wBanned(i, d, board[i][d])) n++;
        return n;
    }

    /// <summary>職員 [i] の行の extWish（拡張希望の違反, HARD）件数。</summary>
    private static int ExtWishOf(Problem p, int[][] board, int i)
    {
        var n = 0;
        for (var d = 0; d < p.T; d++)
            if (p.ExtWishBanned(i, d, board[i][d])) n++;
        return n;
    }

    /// <summary>職員 [i] の行で「実現可能な希望どおりでない」日数（＝pref の HARD 件数）。</summary>
    private static int PrefMissesOf(Problem p, int[][] board, int i)
    {
        var n = 0;
        for (var d = 0; d < p.T; d++)
            if (p.WishFixed(i, d) && p.Wish[i][d] != board[i][d]) n++;
        return n;
    }

    /// <summary>記号解決の共有ヘルパー（範囲外は index の文字列表現）。DiagnoseForbiddenRuns/Cell が共用。</summary>
    private static string ShiftSym(MagiState state, int k) =>
        k >= 0 && k < state.Shifts.Count ? state.Shifts[k].Kigou : k.ToString();

    /// <summary>1 ホップの入れ替え候補はいるが、確かめた玉突きでは埋まらなかった枠（埋まらないと断定しない）。</summary>
    public const string ChainNotFoundInTried = "試した入れ替えの範囲では埋まりませんでした（自動作成で見つかる場合があります）";

    /// <summary>希望を破ると HARD 件数は同じでも weightedScore が下がるときに添える一文（表示専用）。</summary>
    public const string WishScoreHint = "この希望を1件調整すると、全体の点数は良くなります";

    private static string ScoreHintOf(List<ForbiddenRunCell> cells) =>
        cells.Any(c => c.Escape == ForbiddenCellEscape.Pinned && c.Detail.EndsWith(WishScoreHint, StringComparison.Ordinal))
            ? $"。{WishScoreHint}" : "";

    /// <summary>全部のマスが希望か手の固定でできた禁止の並びの直し方。案内に並べた日の一部しか効かないときは、効く日を名指しする。</summary>
    private static string ForbiddenReleaseText(List<ForbiddenRunCell> cells)
    {
        var open = cells.Where(c => !c.Stuck).ToList();
        var wish = open.Where(c => !c.ByHand).ToList();
        var unpin = open.Where(c => c.ByHand && !c.AlsoWish).ToList();
        static string Days(List<ForbiddenRunCell> works) => string.Join("か", works.Select(c => c.DayLabel)) + "の";
        var wishAsk = wish.Count < cells.Count(c => !c.ByHand || c.AlsoWish) ? Days(wish) + "希望を調整" : "希望を1件調整";
        var unpinAsk = (unpin.Count < cells.Count(c => c.ByHand) ? Days(unpin) : "") + "手の固定を外";
        return open.Count == 0 ? ForbiddenReleaseNotEnough
            : wish.Count == cells.Count ? "本人と相談して、どちらか1件の希望を調整してください"
            : wish.Count > 0 && unpin.Count > 0 ? $"勤務表で{unpinAsk}すか、本人と相談して{wishAsk}してください"
            : wish.Count > 0 ? $"本人と相談して{wishAsk}してください"
            : unpin.Count > 0 ? $"勤務表で{unpinAsk}してください"
            : $"勤務表で{(open.Count < cells.Count ? Days(open) : "")}手の固定を外し、本人と相談してその日の希望も調整してください";
    }

    private static ForbiddenRunCell DiagnoseForbiddenCell(
        MagiState state, Problem p, int[][] norm, int[][] cov,
        int i, int j, int cur, Lazy<ViolationReport> before)
    {
        // 縛った値が今の値と違うマスは、勤務表づくりも「変更案を探す」も、その値へしか動かさない。
        var lockTo = p.WishLocked(i, j) ? p.LockTo(i, j) : -1;
        var cell = DiagnoseForbiddenCellMoves(state, p, norm, cov, i, j, cur, lockTo >= 0 && lockTo != cur ? lockTo : null, lockTo == cur ? null : before.Value);
        // 探索・研磨は希望どおりのセルを動かさない（規則 A）。崩せる手が見つかってもそれは固定を変える手＝利用者の操作なので
        //   「探索未到達」に見せず、手が無いセルも「試した手では」に入れず、希望か手の固定として返す。
        if (lockTo != cur) return cell;
        var byHand = p.Pinned(i, j);
        int? wish = p.WishFixed(i, j) ? p.Wish[i][j] : null;
        // 固定や希望を外した設定で、同じ判定をもう一度行う（抜けた席に入る人がいなければ、外しても崩せない）。言ったとおりに外した直後の画面も同じ答えになる。
        ForbiddenRunCell Without(MagiState s, int? only = null) => DiagnoseForbiddenCellMoves(s, new Problem(s), norm, cov, i, j, cur, only);
        var unpinned = byHand ? state with { ManualPins = state.PinsOf().Where(m => m.Staff != i || m.Day != j).ToList() } : state;
        // 固定を外すと、本人の希望があるマスは希望のシフトへ動く。
        var toWish = byHand && wish is not null && wish != cur && Without(unpinned, only: wish).Escape != ForbiddenCellEscape.Blocked;
        var free = toWish ? cell : Without(wish is null ? unpinned
            : unpinned with { Wishes = unpinned.Wishes.Where(w => w.Key != $"{i},{j}").ToDictionary(w => w.Key, w => w.Value) });
        var stuck = !toWish && free.Escape == ForbiddenCellEscape.Blocked;
        if (cell.Escape == ForbiddenCellEscape.Pinned && !stuck && !byHand) return cell;
        var alsoWish = byHand && wish is not null && !toWish && (wish == cur || !stuck);
        var held = byHand && wish == cur ? $"本人希望と手の固定={cell.ShiftSymbol}（勤務表づくりはどちらも動かしません。"
            : byHand ? $"手で固定={cell.ShiftSymbol}（勤務表づくりは固定を動かしません。"
            : $"本人希望={cell.ShiftSymbol}（勤務表づくりは希望を動かしません。";
        var then = stuck ? $"{(alsoWish ? "固定を外して希望を変えて" : byHand ? "固定を外して" : "この希望を変えて")}も、このマスだけでは崩せません: {free.Detail}）"
            : alsoWish ? "勤務表で固定を外し、希望も変えれば崩せます）"
            : byHand ? "勤務表で固定を外せば崩せます）" : "この希望を1件変えれば崩せます）";
        return cell with { Escape = ForbiddenCellEscape.Pinned, Detail = held + then, ByHand = byHand, AlsoWish = alsoWish, Stuck = stuck };
    }

    /// <summary><paramref name="only"/>＝このシフトへ動かす手だけを見る（縛った値は、上限 0 でふだんは置かないシフトでも反映する）。
    /// <paramref name="before"/>＝いまの盤面の検査結果。渡すと、必須が減る手のうち「変更案を探す」が出す手（別の所に必須違反を作らず、固定した回数も崩さない＝<see cref="FixSuggester"/> と
    /// 同じ規則）だけを Free、ほかを Remake と呼ぶ。固定や希望を外した設定での見立てでは分けない。</summary>
    private static ForbiddenRunCell DiagnoseForbiddenCellMoves(
        MagiState state, Problem p, int[][] norm, int[][] cov,
        int i, int j, int cur, int? only = null, ViolationReport? before = null)
    {
        var label = DayLabel(state.StartDate, j);
        var curSym = ShiftSym(state, cur);
        // [3.311.0] 希望どおりのセルでも即 Pinned にはしない。
        //   旧実装は wishLocked && wish == cur で HARD 差分を一切見ずに早期 return しており、
        //   旧実装の根拠（「pref の増加が c3n の減少を上回る」という raw hard 件数の主張）は、そのセルが c3n fire
        //   1件にしか関与しない場合しか成り立たない。例: 禁止「A→A」・行 A,A,A の中央セルは
        //   2件の fire に関与し、B へ動かすと c3n 2→0 / pref 0→1 ＝ betterReport の第1キー hard が
        //   2→1 と厳密に改善する。つまり isBetter は採用する＝固定ではない（この判定は raw hard 件数のみで決まり、
        //   weightedScore の重み値には依存しない＝3.522.0 の重み全面見直しでも挙動不変）。
        //   偽の Pinned は run 全体を「構造壁」と誤診し、3.281.0 の短い停滞タイムアウトを早期に
        //   発火させうる。そこで pref の増加分を c3n の正味減と同じ土俵で勘定する。
        var prefCost = p.WishFixed(i, j) && p.Wish[i][j] == cur ? 1 : 0;
        // 行 fires の正味減判定（C1DeltaPrefilter.StaffC3nFires を共用）。
        var row = new int[p.T];
        for (var t = 0; t < p.T; t++) row[t] = norm[i][t];
        var firesBefore = C1DeltaPrefilter.StaffC3nFires(p, row);
        int C3nAfter(int m)
        {
            row[j] = m;
            var afterVal = C1DeltaPrefilter.StaffC3nFires(p, row);
            row[j] = cur;
            return afterVal;
        }
        // 離脱で (cur, j) に covU 穴が空くか。空くなら FindCovUChain（探索本体と同一関数）で埋まるか実証する。
        var cnt = cur >= 0 && cur < p.K ? cov[j][cur] : 0;
        var hole = cur >= 0 && cur < p.K ? p.CovUCell(cur, j, cnt - 1) - p.CovUCell(cur, j, cnt) : 0;
        var departureHole = hole > 0;
        bool ChainFills(int[][] board) => V6PortAnalyzer.ChainFills(p, board, cur, j, exclude: i);
        bool Offered(int m)
        {
            var tmp = norm.Copy2D();
            tmp[i][j] = m;
            return before is null || !ViolationIdentity.IntroducesHardViolation(before, UnifiedViolationChecker.Check(state, tmp)) &&
                !V6SearchOperators.ExactPinRegression(p, norm, tmp);
        }

        var c3nBlocked = 0;
        var noReceiver = 0;
        var prefBlocked = 0;   // c3n は減るが、希望を破る代金（pref +1）を払えない代替の数
        var c3wBlocked = 0;    // c3n は減るが、代わりに希望の前日に禁止（c3w）を作る代替の数
        // HARD 件数は同じでも、重み（MirrorKeys.WeightOf）では希望を破るほうが点数が良くなる代替があるか（表示専用）。
        var scoreImproves = false;
        var c3wCur = p.C3wBanned(i, j, cur) ? 1 : 0;
        // 今のセルが拡張希望の違反なら、代替（禁止へは置かない）へ動かすだけで必須が 1 減る（3.653.0）。
        var extGain = p.ExtWishBanned(i, j, cur) ? 1 : 0;
        int? chainOk = null;   // Chain が成立した代替シフト
        int? adjOk = null;     // Adjacent が成立した代替シフト
        int? remake = null;    // 必須の合計は減るが「変更案を探す」が出さない代替シフト
        var alts = 0;
        foreach (var m in only is { } o ? new[] { o } : p.AllowedShiftsForStaff(i))
        {
            if (m == cur || p.ExtBanned(i, j, m)) continue;   // 拡張希望の禁止へは最適化も置かない
            alts++;
            var after = C3nAfter(m);
            // 正味 HARD が減るか（希望を破る手は pref が 1 増える。hard は族横断の件数和なので同じ単位）。
            var c3wDelta = (p.C3wBanned(i, j, m) ? 1 : 0) - c3wCur;
            var otherHard = c3wDelta - extGain;
            var netOk = after + prefCost + otherHard < firesBefore;
            // 「新たな禁止連続を作る（＝そもそも c3n が減らない）」かどうかは pref 代とは別問題。
            //   両者を混ぜると、c3n は減るのに pref 代を払えないだけの代替まで隣接日調整へ流れてしまう。
            var createsNewRun = after >= firesBefore;
            // 必須の合計が減るか。抜けた席が不足しても、着いた先の不足・2 本以上の並び・担当外・希望外れが直れば減ることがある。
            var mends = p.CovUCell(m, j, cov[j][m]) - p.CovUCell(m, j, cov[j][m] + 1) + (p.CanDo(i, cur) ? 0 : 1) +
                (p.WishFixed(i, j) && p.Wish[i][j] == m ? 1 : 0);
            if (netOk && !departureHole || !createsNewRun && after + prefCost + otherHard + hole - mends < firesBefore)
            {
                if (Offered(m))
                {
                    return new ForbiddenRunCell(j, label, curSym, ForbiddenCellEscape.Free,
                        $"代替「{ShiftSym(state, m)}」へ変更可");
                }
                remake ??= m;
                if (!departureHole) continue;
            }
            if (netOk)
            {
                // 離脱穴あり → 実際に動かした盤面で連鎖が埋まるかを実証。
                if (chainOk == null)
                {
                    var tmp = norm.Copy2D();
                    tmp[i][j] = m;
                    if (ChainFills(tmp)) chainOk = m; else noReceiver++;
                }
                else noReceiver++;   // 既に Chain 成立済み＝以降の重い連鎖検証は省略（分類は不変）
            }
            else if (!createsNewRun && after + otherHard >= firesBefore)
            {
                c3wBlocked++;
            }
            else if (!createsNewRun)
            {
                // c3n 自体は減るが、希望を破る代金を払うと正味では減らない＝希望が本当に効いている。
                prefBlocked++;
                var weighted = (after - firesBefore) * ObjectiveWeights.Of("c3n") +
                    prefCost * ObjectiveWeights.Of("pref") + c3wDelta * ObjectiveWeights.Of("c3w") - extGain * ObjectiveWeights.Of("extWish");
                if (prefCost > 0 && !departureHole && after + prefCost + otherHard == firesBefore && weighted < 0) scoreImproves = true;
            }
            else
            {
                // この代替は新たな禁止連続を作る → 隣接日調整（探索本体と同一関数）で崩せるか実証。
                if (adjOk == null && chainOk == null)
                {
                    var tmp = norm.Copy2D();
                    tmp[i][j] = m;   // 隣の日の並びは、このマスを変えたあとの形で見る
                    var extra = V6SearchOperators.TryFixForbiddenRunViaAdjacentDay(p, tmp, i, j, m, new JavaRandom(Probe.AdjacentSeed));
                    if (extra != null)
                    {
                        // 隣接日の手＋本セルの変更を適用し、本セルの離脱穴が残るなら連鎖で埋まるかまで確認。
                        foreach (var mv in extra) tmp[mv[0]][mv[1]] = mv[2];
                        // [3.343.0] 多段手でも正味の HARD が減るかまで見る。3.311.0 で Pinned 判定へ
                        //   prefCost を入れたとき、この分岐（隣接日調整）には入れ忘れていた。隣接日調整は
                        //   この職員の複数日を動かすので、本セルだけでなく行全体の希望違反が増えうる。
                        //   実データで「本人希望のセルを休へ変えれば崩せる」と誤って Adjacent を出しており
                        //   （c3n −1 に対し pref +1 ＝ raw hard 件数が正味 0 で不変・isBetter の第1キーで採用され得ない）、
                        //   利用者に「探索が見つけていないだけ」という誤った期待を与えていた。さらに
                        //   3.281.0 の停滞打ち切り（全 run 塞がりなら短い閾値）が発火せず時間も余計に使う。
                        if (NetHardImproves(p, norm, tmp, i, firesBefore) &&
                            (!departureHole || ChainFills(tmp)))
                        {
                            adjOk = m;
                        }
                        else if (PrefMissesOf(p, tmp, i) > PrefMissesOf(p, norm, i))
                        {
                            // 並びは崩せるが、希望を破る代金のほうが高い＝希望が本当に効いている。
                            prefBlocked++;
                        }
                        else
                        {
                            c3nBlocked++;
                        }
                    }
                    else c3nBlocked++;
                }
                else c3nBlocked++;
            }
        }
        if (chainOk is int chainOkV)
        {
            return new ForbiddenRunCell(j, label, curSym, ForbiddenCellEscape.Chain,
                $"「{ShiftSym(state, chainOkV)}」へ変更＋玉突き連鎖で成立");
        }
        if (adjOk is int adjOkV)
        {
            return new ForbiddenRunCell(j, label, curSym, ForbiddenCellEscape.Adjacent,
                $"「{ShiftSym(state, adjOkV)}」へ変更＋隣接日調整で成立");
        }
        if (remake is int remakeV)
        {
            return new ForbiddenRunCell(j, label, curSym, ForbiddenCellEscape.Remake,
                $"「{ShiftSym(state, remakeV)}」へ変更すると必須違反の合計は減る（代わりに別の無理が出る）");
        }
        if (alts == 0)
        {
            return new ForbiddenRunCell(j, label, curSym, ForbiddenCellEscape.Blocked, "代替シフトなし");
        }
        // [3.311.0] 希望どおりのセルで、かつどの代替も正味 HARD を減らせなかったときだけ
        //   「希望固定」と名乗る（旧: 希望が一致した時点で無条件に固定扱い）。
        if (prefBlocked > 0)
        {
            return new ForbiddenRunCell(j, label, curSym, ForbiddenCellEscape.Pinned,
                $"本人希望={curSym}（動かしても正味の必須違反が減らない）" + (scoreImproves ? $"。{WishScoreHint}" : ""));
        }
        return new ForbiddenRunCell(j, label, curSym, ForbiddenCellEscape.Blocked,
            $"代替{alts}件全滅: 新たな禁止の並び{c3nBlocked}・人員不足の受け皿なし{noReceiver}" +
                (c3wBlocked > 0 ? $"・希望の前日に禁止{c3wBlocked}" : ""));
    }
}
