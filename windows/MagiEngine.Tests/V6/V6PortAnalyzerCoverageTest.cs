using MagiEngine.Model;
using MagiEngine.V6;
using Range = MagiEngine.Model.Range;

namespace MagiEngine.Tests.V6;

/// <summary>
/// フェーズ7 ピース3（<c>V6PortAnalyzer.Coverage.cs</c>＝<c>DiagnoseCoverage</c>）の移植テスト。
/// <see cref="ResidualAnalysisTreatsWishBlockedCovUAsAWallEvenWhenSupplyFloorIsZero"/> のみ
/// フェーズ7 ピース17（<c>V6FinalPort.Tail.cs</c>）の <c>CovUBlockedAmount</c>/<c>CovUStructuralWall</c>
/// にも依存する（本ファイルの他の全テストは piece 3 のみで完結）。
///
/// <c>V6PortAnalyzerTest.kt</c>（Kotlin 側、全16件）のうち、この移植で対象なのは
/// <c>DiagnoseCoverage</c> を直接呼び、戻り値の型（<see cref="CoverageVerdict"/>/
/// <see cref="CoverageShortfall"/>/<see cref="CoverageSurplus"/>/<see cref="CoverageDiagnosis"/>）
/// にしか依存しない10件だけ。以下は明示的にスコープ外（依存先が未移植のため）:
///  - <c>v6OverviewComputesAptAndRisk</c>（piece 9, <c>V6PortAnalyzer.Analyze</c>）
///  - <c>diagnoseForbiddenRuns*</c> の8件（piece 4, <c>ForbiddenCellEscape</c>/<c>ForbiddenRunDiagnosis</c>）
///  - <c>forbiddenRunSeqLabelMatchesRuleKeyDerivedFromCons3nRows</c>（piece 4）
///  - <c>wishPinnedCellIsNotAWallWhenMovingItRemovesTwoForbiddenFires</c>（piece 4）
///  - <c>adjacentDayFixIsNotAnEscapeWhenItOnlyTradesForbiddenRunForABrokenWish</c>（piece 4）
///
/// <c>DayLabel</c> 自体は Kotlin 側に直接のユニットテストが無いが、<see cref="V6SanityPort.SafeDayLabel"/>
/// との唯一の相違点（負のオフセットを拒否するガードが無い）が load-bearing な差なので、
/// <see cref="V6SanityPortTest"/> の <c>SafeDayLabel</c> テストと同じ規律で新規に固定する。
/// </summary>
public class V6PortAnalyzerCoverageTest
{
    private static readonly IReadOnlyDictionary<string, System.Text.Json.JsonElement> NoExtras =
        new Dictionary<string, System.Text.Json.JsonElement>();

    /// <summary>
    /// 26フィールド全指定の <see cref="MagiState"/> コンストラクタを直接叩く代わりの薄いビルダ。
    /// Kotlin 側テストが省略している（＝Kotlin のデータクラス既定値に委ねている）
    /// skillGroups/cons41s/cons42s/shiftColors/extras 等は、この9件どのテストでも変化しないため
    /// 固定で空にする。groupShiftApt は全テストとも groupShift と同じ形の空文字列のみ
    /// （適切回数の目標を1件も設定しない）なので自動で埋める。
    /// </summary>
    private static MagiState St(
        string startDate, string endDate,
        IReadOnlyList<Shift> shifts, IReadOnlyList<Group> groups, IReadOnlyList<Staff> staff,
        bool use2, IReadOnlyList<IReadOnlyList<int>> groupShift,
        IReadOnlyList<IReadOnlyList<int>> schedule,
        IReadOnlyDictionary<string, int>? wishes = null,
        IReadOnlyDictionary<string, Range>? staffRange = null) => new(
        StartDate: startDate, EndDate: endDate,
        Shifts: shifts, Groups: groups, StaffList: staff,
        Use2Patterns: use2,
        GroupShift: groupShift,
        GroupShiftApt: groupShift.Select(g => (IReadOnlyList<string>)g.Select(_ => "").ToList()).ToList(),
        Schedule: schedule,
        Wishes: wishes ?? new Dictionary<string, int>(),
        StaffRange: staffRange ?? new Dictionary<string, Range>(),
        NeedDay1: new Dictionary<string, string>(), NeedDay2: new Dictionary<string, string>(),
        Cons1: new List<C1Row>(), Cons2: new List<C2Row>(),
        Cons3: new List<C3Row>(), Cons3n: new List<C3Row>(), Cons3m: new List<C3Row>(), Cons3mn: new List<C3Row>(),
        Cons41: new List<C41Row>(), Cons42: new List<C42Row>(),
        SkillGroups: new List<Group>(), Cons41s: new List<C41Row>(), Cons42s: new List<C42Row>(),
        ShiftColors: new Dictionary<string, string>(),
        Extras: NoExtras);

    // [実バグ修正の回帰] DiagnoseCoverage が need1 のみを見て miss=need1-got を計算していたため、
    // need1 未設定・need2 単独定義（Problem.CovUCell の「片方定義=その値」対応セル）の covU 違反が
    // 診断から丸ごと消えていた。need1="" / need2="2" で1人しか配置しない盤面を使い、
    // CovUCell（source of truth）どおり不足1として検出されることを固定する。
    [Fact]
    public void DiagnoseCoverage_CatchesNeed2OnlyShortfall()
    {
        var st = St(
            startDate: "2025-12-01", endDate: "2025-12-01",
            shifts: new List<Shift> { new("休み", "休", "", "", ShiftRole.Rest), new("早番", "A", "", "2") },
            groups: new List<Group> { new("G", "G") },
            staff: new List<Staff> { new("s0", 0), new("s1", 0) },
            use2: true,
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1 } },
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1 }, new List<int> { 0 } });

        var diag = V6PortAnalyzer.DiagnoseCoverage(st);
        Assert.Equal(1, diag.TotalShortfall);
        Assert.Single(diag.Shortfalls);
        var sf = diag.Shortfalls.Single();
        Assert.Equal(1, sf.ShiftIndex);
        Assert.Equal(1, sf.Got);
        Assert.Equal(1, sf.Miss);
    }

    // [3.263.0, 600秒改善ゼロの深い停滞調査で判明] 「玉突き」判定は1ホップ(直接移動が別のcovUを
    // 生むか)のみで、その先が実際に埋まる保証がなかった。実データ(FindCovUChainを200 seed総当たり)
    // で「玉突き候補はいるが下流の唯一の候補が希望固定で誰も動けない」真の壁を確認したため、
    // FindCovUChainで実在を検証してから案内を出し分けるよう修正。この2件は同一形状(X の covU、
    // Aが唯一の直接候補でYを空けるとcascade、CがYを埋める唯一の depth2 候補)で、Cの希望有無だけを
    // 変え、chainVerified の有無で案内文が変わることを固定する。
    private static MagiState CascadeChainState(bool cWished) => St(
        startDate: "2026-08-01", endDate: "2026-08-01",
        shifts: new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("X", "X", "1", ""), new("Y", "Y", "1", "") },
        groups: new List<Group> { new("GA", "GA"), new("GC", "GC") },
        staff: new List<Staff> { new("A", 0), new("C", 1) },
        use2: false,
        // GA:休/X/Y可 / GC:休/Y可(Xは不可)
        groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 1 }, new List<int> { 1, 0, 1 } },
        // A=Y, C=休
        schedule: new List<IReadOnlyList<int>> { new List<int> { 2 }, new List<int> { 0 } },
        // Cが休に希望固定
        wishes: cWished ? new Dictionary<string, int> { ["1,0"] = 0 } : null);

    // [3.642.0/UX監査 高1] 玉突きが実在する枠は ChainVerified を値として持ち、複数人の手順を取り出せる
    [Fact]
    public void ChainVerifiedShortfallYieldsAMultiPersonChainFix()
    {
        var state = CascadeChainState(cWished: false);
        var sf = V6PortAnalyzer.DiagnoseCoverage(state).Shortfalls.Single(s => s.ShiftIndex == 1);
        Assert.True(sf.ChainVerified, "玉突きが実在する枠は値として持つ");
        var sched = state.Schedule.ToIntArray2D();
        var ops = V6PortAnalyzer.ChainFixOps(ScheduleUtil.CachedProblem(state), sched, sf.ShiftIndex, sf.DayIndex);
        Assert.NotNull(ops);
        Assert.True(ops!.Count >= 2, "複数人の入替（2コマ以上）");
        var work = sched.Copy2D();
        foreach (var op in ops) work[op.Staff][op.Day] = op.ToShift;
        var before = UnifiedViolationChecker.Check(state, sched);
        var after = UnifiedViolationChecker.Check(state, work);
        Assert.True(after.Breakdown.GetValueOrDefault("covU", 0) < before.Breakdown.GetValueOrDefault("covU", 0),
            "手順を適用すると人員不足が減る");
    }

    [Fact]
    public void DiagnoseCoverage_ConfirmsCascadeWhenChainActuallyResolves()
    {
        var diag = V6PortAnalyzer.DiagnoseCoverage(CascadeChainState(cWished: false));
        var sf = diag.Shortfalls.Single(s => s.ShiftIndex == 1);
        Assert.True(sf.Reason.Contains("複数人を順に入れ替える手（玉突き）") && sf.Reason.Contains("必要"),
            "玉突き候補が本当に解消できるときは従来どおりの案内");
        Assert.False(sf.Reason.Contains("どう組んでも"), "「どう組んでも解消できません」は出さない");
    }

    [Fact]
    public void DiagnoseCoverage_WarnsWhenCascadeIsBlockedByDownstreamWish()
    {
        // Cが唯一のdepth2候補だが休へ希望固定＝FindCovUChainの候補から除外され連鎖が完成しない。
        // [3.692.0] この日は X と Y の 2 席に置ける人が A だけ＝日の証明が立つので、「試した範囲」でなく証明つきの充足不可と言う。
        var diag = V6PortAnalyzer.DiagnoseCoverage(CascadeChainState(cWished: true));
        var sf = diag.Shortfalls.Single(s => s.ShiftIndex == 1);
        Assert.True(sf.DayProof && !sf.SearchMiss);
        Assert.True(sf.Reason.StartsWith(V6PortAnalyzer.DayProofReason) && !sf.Reason.Contains("担当を追加"));
    }

    /// <summary>
    /// [3.344.0] 「充足可能N枠」というサマリと「いまの希望のままではどう組んでも解消できません」という
    /// 説明が同じ枠に同時に出ていた。<c>Verdict</c> は「担当できる人数 &gt;= 必要数」の静的判定なので
    /// Fixable のまま残すのが正しい（希望を1件変えれば直りうる）が、それだけを数えたサマリは
    /// 説明と矛盾する。実データ（real/user）でも「充足可能=3 不能=0」と出しながら3枠とも
    /// 「どう組んでも解消できません」だった。判定を文字列でなく値（<see cref="CoverageShortfall.BlockedNow"/>）
    /// として持たせる。
    /// </summary>
    [Fact]
    public void BlockedNowSeparatesStaticCapacityFromWhatCanActuallyBeFilledNow()
    {
        var blocked = V6PortAnalyzer.DiagnoseCoverage(CascadeChainState(cWished: true));
        var sfB = blocked.Shortfalls.Single(s => s.ShiftIndex == 1);
        // [3.692.0] 枠単独では足りるが日の証明が立つ＝Infeasible（DayProof）。BlockedNow とは二重に数えない。
        Assert.Equal(CoverageVerdict.Infeasible, sfB.Verdict);
        Assert.True(sfB.DayProof && !sfB.BlockedNow);
        Assert.Equal(1, blocked.InfeasibleSlots); // サマリと説明が一致する
        Assert.True(blocked.AllBlockedNow, "この盤面は探索を続けても covU が減らない");

        var fixable = V6PortAnalyzer.DiagnoseCoverage(CascadeChainState(cWished: false));
        var sfF = fixable.Shortfalls.Single(s => s.ShiftIndex == 1);
        Assert.False(sfF.BlockedNow, "玉突きが実在するなら『今は不能』とは言わない");
        Assert.Equal(0, fixable.BlockedNowSlots);
        Assert.False(fixable.AllBlockedNow, "再実行で解消し得る盤面を『減りません』と断定しない");
    }

    /// <summary>
    /// [3.377.0, フェーズ7 ピース17] 残存分析（<see cref="V6FinalPort.CovUBlockedAmount"/>/
    /// <see cref="V6FinalPort.CovUStructuralWall"/>）は旧実装だと <c>hardFloor</c>（供給下限）
    /// しか見ておらず、「担当者は足りるがいまの希望では埋められない」枠を丸ごと「まだ狙える」に
    /// 入れていた。<see cref="CascadeChainState"/>(cWished: true) は <c>BlockedNow=true</c> な
    /// 唯一の枠を作る（上の <see cref="BlockedNowSeparatesStaticCapacityFromWhatCanActuallyBeFilledNow"/>
    /// で確認済み）ので、その diag を <c>CovUBlockedAmount</c>/<c>CovUStructuralWall</c> へ渡し、
    /// <c>hardFloor=0</c> でも壁として数えることを固定する。
    /// </summary>
    [Fact]
    public void ResidualAnalysisTreatsWishBlockedCovUAsAWallEvenWhenSupplyFloorIsZero()
    {
        var blocked = V6PortAnalyzer.DiagnoseCoverage(CascadeChainState(cWished: true));
        var miss = V6FinalPort.CovUBlockedAmount(blocked);
        Assert.Equal(1, miss); // いまの希望では埋められない不足人数を拾う
        // hardFloor=0（担当者は足りるので供給下限は立たない）でも壁として数える。
        Assert.Equal(1, V6FinalPort.CovUStructuralWall(covUNow: 1, hardFloor: 0, blockedMiss: miss));

        // 玉突きが実在する盤面は従来どおり「まだ狙える」のまま＝壁と誤断定しない。
        var fixable = V6PortAnalyzer.DiagnoseCoverage(CascadeChainState(cWished: false));
        var missF = V6FinalPort.CovUBlockedAmount(fixable);
        Assert.Equal(0, missF); // 解ける枠は壁に数えない
        Assert.Equal(0, V6FinalPort.CovUStructuralWall(covUNow: 1, hardFloor: 0, blockedMiss: missF));

        // 供給下限（従来の判定）は引き続き有効で、壁は covU 件数を超えない。
        Assert.Equal(2, V6FinalPort.CovUStructuralWall(covUNow: 2, hardFloor: 2, blockedMiss: 0)); // 構造的下限だけでも壁になる（従来の挙動）
        Assert.Equal(3, V6FinalPort.CovUStructuralWall(3, 0, 99)); // 壁は残存件数を超えない
        Assert.Equal(0, V6FinalPort.CovUStructuralWall(0, 5, 5)); // covU が無ければ壁も無い
    }

    // [人員過剰(covO)の「なぜ減らないか」診断] 在勤2人のうち誰も希望固定・禁止連続に阻まれない盤面では
    // 「動かせる」人数が過剰人数と一致し、解消可能ヒントが出ることを固定する。
    [Fact]
    public void DiagnoseCoverage_MarksFreelyRelievableSurplus()
    {
        var st = St(
            startDate: "2025-12-01", endDate: "2025-12-01",
            shifts: new List<Shift> { new("休み", "休", "", "", ShiftRole.Rest), new("早番", "A", "1", "") },
            groups: new List<Group> { new("G", "G") },
            staff: new List<Staff> { new("s0", 0), new("s1", 0) },
            use2: false,
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1 } },
            // 両者ともA（必要1に対し現状2＝過剰1、休へ動かす余地あり）
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1 }, new List<int> { 1 } },
            // [2026-08-27] 休（shift0）側に個人上限0を課し「動かすと high(45) が立つ」形にする
            //   （covO(重み5)より high がずっと重いので、covO の重みが今後さらに動いても崩れにくい）。
            staffRange: new Dictionary<string, Range> { ["0,0"] = new Range("0", "0"), ["1,0"] = new Range("0", "0") });

        var diag = V6PortAnalyzer.DiagnoseCoverage(st);
        Assert.Equal(1, diag.TotalSurplus);
        Assert.Single(diag.Surpluses);
        var sp = diag.Surpluses.Single();
        Assert.Equal(1, sp.ShiftIndex);
        Assert.Equal(2, sp.Got);
        Assert.Equal(1, sp.Excess);
        Assert.Contains("動かせる2人", sp.Reason);

        // [3.406.0] 旧テストは over-promise を固定していた。まず前提（この手は本当に改善しない）を
        //   engine で確かめてから、文言を固定する。休（shift0）の個人上限0により、動かすと
        //   high(重み45) が立ち、covO(重み5)の改善では割に合わない＝BetterReport は必ず拒否する。
        var moved = UnifiedViolationChecker.Check(st, new[] { new[] { 0 }, new[] { 1 } });
        var baseRep = UnifiedViolationChecker.Check(st, new[] { new[] { 1 }, new[] { 1 } });
        Assert.False(UnifiedViolationChecker.BetterReport(moved, baseRep), "1人動かす手は目的関数を改善しない");
        Assert.Contains("最適化は採用しません", sp.Reason);
        Assert.DoesNotContain("解消できます", sp.Reason);
        Assert.Equal("high", sp.BlockedFamily);
    }

    /// <summary>
    /// [3.406.0] 断言してよいのは実際に目的関数が良くなるときだけ。上と同じ形でも、2名を
    /// 別グループにすると fair は m&lt;2 で対象外になり、covO 1→0 が純粋な改善になる
    /// （実測: before total=3 → after total=2・BetterReport=true）。このときだけ
    /// 「『変更案を探す』で解消できます」と言い、主因は付けない。
    /// </summary>
    [Fact]
    public void DiagnoseCoverage_PromisesAFixOnlyWhenTheObjectiveActuallyImproves()
    {
        var st = St(
            startDate: "2025-12-01", endDate: "2025-12-01",
            shifts: new List<Shift> { new("休み", "休", "", "", ShiftRole.Rest), new("早番", "A", "1", "") },
            groups: new List<Group> { new("G0", "G0"), new("G1", "G1") },
            staff: new List<Staff> { new("s0", 0), new("s1", 1) },
            use2: false,
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1 }, new List<int> { 1, 1 } },
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1 }, new List<int> { 1 } });

        var moved = UnifiedViolationChecker.Check(st, new[] { new[] { 0 }, new[] { 1 } });
        var baseRep = UnifiedViolationChecker.Check(st, new[] { new[] { 1 }, new[] { 1 } });
        Assert.True(UnifiedViolationChecker.BetterReport(moved, baseRep), "1人動かす手は目的関数を改善する");

        var sp = V6PortAnalyzer.DiagnoseCoverage(st).Surpluses.Single();
        Assert.Contains("解消できます", sp.Reason);
        Assert.Null(sp.BlockedFamily);
    }

    // 両者とも希望固定（希望どおりに配置済み＝pref違反ゼロ）だと、動かすと希望未充足に化けるため
    // 「動かせる」人数は0になり、希望調整が必要という理由が出ることを固定する
    // （実機ログで「回数制限のない有が増えない」問い合わせの根本原因の再現）。
    [Fact]
    public void DiagnoseCoverage_MarksWishPinnedSurplusAsUnmovable()
    {
        var st = St(
            startDate: "2025-12-01", endDate: "2025-12-01",
            shifts: new List<Shift> { new("休み", "休", "", "", ShiftRole.Rest), new("早番", "A", "1", "") },
            groups: new List<Group> { new("G", "G") },
            staff: new List<Staff> { new("s0", 0), new("s1", 0) },
            use2: false,
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1 } },
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1 }, new List<int> { 1 } },
            // 両者ともAを希望固定
            wishes: new Dictionary<string, int> { ["0,0"] = 1, ["1,0"] = 1 });

        var diag = V6PortAnalyzer.DiagnoseCoverage(st);
        Assert.Equal(1, diag.TotalSurplus);
        var sp = diag.Surpluses.Single();
        Assert.Equal(1, sp.Excess);
        Assert.Contains("本人の希望2人", sp.Reason);
        Assert.Contains("希望", sp.Reason);
    }

    /// <summary>
    /// [Android 3.515.0] 同日 1 手は s0 の A の下限（1〜1）を割るため改善しないが、別日への付け替え（day0 A→休・day1 休→A を同時に）なら
    /// A の回数を保ったまま解消できる＝<c>deepSurplus: true</c> のときだけ <see cref="FixSuggester"/> がこれを見つける。
    /// </summary>
    [Fact]
    public void DiagnoseCoverage_DeepSurplusFindsTheCrossDayRelocationThatTheSameDayMoveMissed()
    {
        var st = St(
            startDate: "2025-12-01", endDate: "2025-12-02",
            shifts: new List<Shift> { new("休み", "休", "", "", ShiftRole.Rest), new("早番", "A", "1", "1") },
            groups: new List<Group> { new("G", "G") },
            staff: new List<Staff> { new("s0", 0), new("s1", 0) },
            use2: false,
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1 } },
            // day0: s0=A,s1=A（過剰1）／ day1: 二人とも休（A が不足1）
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1, 0 }, new List<int> { 1, 0 } },
            staffRange: new Dictionary<string, Range> { ["0,1"] = new("1", "1"), ["1,1"] = new("1", "1") });

        var shallow = V6PortAnalyzer.DiagnoseCoverage(st, deepSurplus: false).Surpluses.Single();
        Assert.Contains("最適化は採用しません", shallow.Reason);
        Assert.DoesNotContain("解消できます", shallow.Reason);

        var deep = V6PortAnalyzer.DiagnoseCoverage(st, deepSurplus: true).Surpluses.Single();
        Assert.Contains("他の職員や別日と組み合わせれば", deep.Reason);
        Assert.Contains("解消できます", deep.Reason);
        Assert.Null(deep.BlockedFamily);
    }

    // [3.391.0 実バグ回帰] 実現不能な希望（担当できないシフトへの希望）を「別シフトへ固定」として
    // capacity から外していたため、verdict が Fixable→Infeasible へ倒れ「データ上、充足不可」という
    // 誤った断定を出していた。s1 は A を担当できるが、担当できない B への希望を持つ＝
    // WishLocked=false なのでこの枠へ回せる。旧実装なら capacity=1 &lt; need=2 で Infeasible。
    [Fact]
    public void InfeasibleWishDoesNotShrinkCoverageCapacity()
    {
        var st = St(
            startDate: "2025-12-01", endDate: "2025-12-01",
            shifts: new List<Shift> { new("休み", "休", "", "", ShiftRole.Rest), new("早番", "A", "2", "2"), new("遅番", "B", "", "") },
            groups: new List<Group> { new("G", "G"), new("H", "H") },
            staff: new List<Staff> { new("s0", 0), new("s1", 0) },
            use2: true,
            // 群G は 休/A のみ担当可（B は担当不可）。
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 0 }, new List<int> { 1, 1, 1 } },
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1 }, new List<int> { 0 } },
            // s1 は担当できない B を希望＝実現不能
            wishes: new Dictionary<string, int> { ["1,0"] = 2 });

        var p = new Problem(st);
        Assert.False(p.WishLocked(1, 0), "前提: s1 の B 希望は実現不能");

        var diag = V6PortAnalyzer.DiagnoseCoverage(st);
        var sf = diag.Shortfalls.Single();
        Assert.Equal(1, sf.Miss); // A の不足1件
        Assert.Equal(CoverageVerdict.Fixable, sf.Verdict); // 実現不能な希望は capacity を減らさない
        Assert.DoesNotContain("充足不可", sf.Reason); // 「充足不可」と断定しない
    }

    // [3.391.0 実バグ回帰] covO 側も同型。希望が過剰シフトそのものを指し、かつ実現不能でないと
    // 旧コードの `wish == k` を踏まないので、s0 を「A を担当できないのに A に在勤し、A を希望している」
    // 形にする（＝groupViol も立っている）。旧実装はこれを「希望固定＝動かせない」と案内していたが、
    // 実現不能な希望は凍結しない＝動かせるし、動かせば groupViol も同時に消える。
    [Fact]
    public void InfeasibleWishIsNotReportedAsPinnedInSurplus()
    {
        var st = St(
            startDate: "2025-12-01", endDate: "2025-12-01",
            shifts: new List<Shift> { new("休み", "休", "", "", ShiftRole.Rest), new("早番", "A", "0", "0") },
            groups: new List<Group> { new("G", "G"), new("H", "H") },
            staff: new List<Staff> { new("s0", 0), new("s1", 1) },
            use2: true,
            // 群G(s0) は 休 のみ担当可＝A は担当不可。群H(s1) は両方可。
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 0 }, new List<int> { 1, 1 } },
            // s0 が担当外の A に在勤＝need 0 に対し過剰1
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1 }, new List<int> { 0 } },
            // s0 は担当できない A を希望＝実現不能
            wishes: new Dictionary<string, int> { ["0,0"] = 1 });

        var p = new Problem(st);
        Assert.False(p.WishLocked(0, 0), "前提: s0 の A 希望は実現不能");
        Assert.Equal(1, UnifiedViolationChecker.Check(st, st.Schedule.ToIntArray2D()).Breakdown["groupViol"]);

        var sp = V6PortAnalyzer.DiagnoseCoverage(st).Surpluses.Single();
        Assert.Equal(1, sp.Excess); // A の過剰1件
        // reason は 0 件でも「希望固定0人」というラベルを必ず含むので、件数で見る。
        Assert.Contains("本人の希望0人", sp.Reason);
        Assert.Contains("動かせる1人", sp.Reason);
    }

    // ==== DayLabel（V6PortAnalyzer.kt 末尾のトップレベル関数、直接のKotlinテストは無いが
    //   SafeDayLabel との唯一の相違点＝負オフセットガードの不在をここで新規に固定する） ====

    [Theory]
    [InlineData("2026-06-01", 0, "6/1(月)")]
    [InlineData("2026-06-01", 1, "6/2(火)")]
    [InlineData("2026-06-06", 0, "6/6(土)")]
    [InlineData("2026-06-07", 0, "6/7(日)")]
    [InlineData("2026-06-01", 30, "7/1(水)")]
    public void DayLabel_ComputesDateAndMondayFirstWeekday_SameAsSafeDayLabel(string startDate, int offset, string expected)
    {
        Assert.Equal(expected, V6PortAnalyzer.DayLabel(startDate, offset));
        // 非負オフセットでは SafeDayLabel と完全に同一結果になることも併せて確認する。
        Assert.Equal(V6SanityPort.SafeDayLabel(startDate, offset), V6PortAnalyzer.DayLabel(startDate, offset));
    }

    /// <summary>
    /// 唯一の相違点: <see cref="V6SanityPort.SafeDayLabel"/> は <c>offset &lt; 0</c> を即座に
    /// フォールバックへ倒すが、<see cref="V6PortAnalyzer.DayLabel"/> にはそのガードが無いため、
    /// 実際に <c>AddDays(-1)</c> で前日へロールバックした本物の日付を返す。
    /// </summary>
    [Fact]
    public void DayLabel_NegativeOffsetActuallyRollsBackward_UnlikeSafeDayLabel()
    {
        Assert.Equal("5/31(日)", V6PortAnalyzer.DayLabel("2026-06-01", -1));
        Assert.Equal("0日", V6SanityPort.SafeDayLabel("2026-06-01", -1));
    }

    [Fact]
    public void DayLabel_FallsBackToOffsetPlusOneWhenUnparseable()
    {
        Assert.Equal("6日", V6PortAnalyzer.DayLabel("garbage", 5));
    }

    // ==== [3.692.0] CoverageDayProof3692Test（Kotlin）の写し。1 日・A と C に各 1 人、s1 は A も C も個人上限 0。
    private static MagiState DayProofState() => St(
        startDate: "2025-12-01", endDate: "2025-12-01",
        shifts: new List<Shift> { new("休み", "休", "", "", ShiftRole.Rest), new("早番", "A", "1", "1"), new("遅番", "C", "1", "1") },
        groups: new List<Group> { new("G", "G") },
        staff: new List<Staff> { new("s0", 0), new("s1", 0) },
        use2: true,
        groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 1 } },
        schedule: new List<IReadOnlyList<int>> { new List<int> { 1 }, new List<int> { 0 } },
        staffRange: new Dictionary<string, Range> { ["1,1"] = new("", "0"), ["1,2"] = new("", "0") });

    // ==== [3.694.0] 枠行の末尾の根拠（値から決める。既存の語「充足不可:」「試した入れ替えでは埋まらなかった:」は不変） ====

    [Fact]
    public void shortfallLineNamesTheDayProofAsItsBasis()
    {
        var diag = V6PortAnalyzer.DiagnoseCoverage(DayProofState());
        var sf = Assert.Single(diag.Shortfalls);
        Assert.Equal("日の証明", CoverageDiagnosis.ShortfallBasis(sf));
        var line = diag.LogLines()[1];
        Assert.Contains("— 充足不可: この希望と上限のままでは埋まりません", line);
        Assert.EndsWith("（根拠: 日の証明）", line);
    }

    [Fact]
    public void shortfallLineNamesWishPinnedCapacityAsItsBasis()
    {
        // 2 席の A に対し、置ける 2 人のうち 1 人が休へ希望固定＝担当できる人数 1 < 必要 2（希望固定を含む）。
        var st = St(
            startDate: "2025-12-01", endDate: "2025-12-01",
            shifts: new List<Shift> { new("休み", "休", "", "", ShiftRole.Rest), new("早番", "A", "2", "") },
            groups: new List<Group> { new("G", "G") },
            staff: new List<Staff> { new("s0", 0), new("s1", 0) },
            use2: false,
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1 } },
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1 }, new List<int> { 0 } },
            wishes: new Dictionary<string, int> { ["1,0"] = 0 });
        var diag = V6PortAnalyzer.DiagnoseCoverage(st);
        var sf = Assert.Single(diag.Shortfalls);
        Assert.Equal(CoverageVerdict.Infeasible, sf.Verdict);
        Assert.NotEmpty(sf.WishPinned);
        Assert.Equal(sf.DayProof ? "日の証明" : "希望固定を含む人数の不足", CoverageDiagnosis.ShortfallBasis(sf));
        Assert.Equal("希望固定を含む人数の不足", CoverageDiagnosis.ShortfallBasis(sf with { DayProof = false }));
        Assert.EndsWith($"（根拠: {CoverageDiagnosis.ShortfallBasis(sf)}）", diag.LogLines()[1]);
    }

    [Fact]
    public void shortfallLineNamesPlainCapacityAsItsBasis()
    {
        // 担当できる人が 1 人しかいない 2 席（希望なし）＝担当できる人数の不足。
        var st = St(
            startDate: "2025-12-01", endDate: "2025-12-01",
            shifts: new List<Shift> { new("休み", "休", "", "", ShiftRole.Rest), new("早番", "A", "2", "") },
            groups: new List<Group> { new("G", "G") },
            staff: new List<Staff> { new("s0", 0) },
            use2: false,
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1 } },
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1 } });
        var diag = V6PortAnalyzer.DiagnoseCoverage(st);
        var sf = Assert.Single(diag.Shortfalls);
        Assert.Equal(CoverageVerdict.Infeasible, sf.Verdict);
        Assert.Empty(sf.WishPinned);
        var basis = CoverageDiagnosis.ShortfallBasis(sf with { DayProof = false });
        Assert.Equal("担当できる人数の不足", basis);
        Assert.Contains("— 充足不可: ", diag.LogLines()[1]);
        Assert.EndsWith($"（根拠: {CoverageDiagnosis.ShortfallBasis(sf)}）", diag.LogLines()[1]);
    }

    [Fact]
    public void shortfallLineMarksASearchMissAsNotAProofAndLeavesFixableSlotsBare()
    {
        var baseDiag = V6PortAnalyzer.DiagnoseCoverage(CascadeChainState(cWished: false));
        var fixable = baseDiag.Shortfalls.Single(s => s.ShiftIndex == 1);
        Assert.Null(CoverageDiagnosis.ShortfallBasis(fixable));
        Assert.DoesNotContain("（根拠: ", baseDiag.LogLines()[1]);

        var miss = fixable with { Verdict = CoverageVerdict.Fixable, BlockedNow = true, SearchMiss = true, DayProof = false, Reason = V6PortAnalyzer.ChainNotFoundInTried };
        Assert.Equal("試した入れ替えの範囲、証明ではない", CoverageDiagnosis.ShortfallBasis(miss));
        var d = baseDiag with { Shortfalls = new List<CoverageShortfall> { miss } };
        var line = d.LogLines()[1];
        Assert.Contains("— 試した入れ替えでは埋まらなかった: ", line);
        Assert.EndsWith("（根拠: 試した入れ替えの範囲、証明ではない）", line);
    }

    [Fact]
    public void dayProofMakesSlotInfeasibleEvenWhenSlotCapacitySuffices()
    {
        var diag = V6PortAnalyzer.DiagnoseCoverage(DayProofState());
        var sf = Assert.Single(diag.Shortfalls);
        Assert.Equal(2, sf.ShiftIndex);
        Assert.Equal(1, sf.Capacity);
        Assert.Equal(CoverageVerdict.Infeasible, sf.Verdict);
        Assert.True(sf.DayProof);
        Assert.False(sf.SearchMiss);
        Assert.Equal(1, diag.InfeasibleSlots);
        Assert.Equal(0, diag.FixableSlots);
        Assert.StartsWith(V6PortAnalyzer.DayProofReason, sf.Reason);
        var lines = diag.LogLines();
        Assert.Contains("充足不可1枠 / 充足可能0枠", lines[0]);
        Assert.Contains("— 充足不可: この希望と上限のままでは埋まりません", lines[1]);
        Assert.Equal(1, V6FinalPort.CovUBlockedAmount(diag));
    }

    // 個人上限 0 でも、この枠に希望で固定された人は席を埋める＝担当できる人数と内訳の両方に数える。
    [Fact]
    public void breakdownAddsUpToCapacityWhenWishOverridesUpperZero()
    {
        var baseState = DayProofState();
        var st = baseState with
        {
            Shifts = baseState.Shifts.Select(s => s with { Need1 = s.Kigou == "A" ? "2" : "", Need2 = "" }).ToList(),
            Schedule = new[] { new[] { 0 }, new[] { 0 } },
            Wishes = new Dictionary<string, int> { ["1,0"] = 1 },
            StaffRange = new Dictionary<string, Range> { ["1,1"] = new("", "0") },
        };
        var sf = Assert.Single(V6PortAnalyzer.DiagnoseCoverage(st).Shortfalls);
        Assert.Equal(2, sf.Capacity);
        Assert.Contains("Aを担当できる2人（すでにAに0人）・すぐ移せる2人・入れ替えが要る0人", sf.Reason);
    }

    [Fact]
    public void trialRunAndItsContinuationKeepBothPinCounts()
    {
        var baseState = DayProofState();
        var st = baseState with { StaffRange = new Dictionary<string, Range> { ["0,1"] = new("1", "1") } };
        var p = new Problem(st);
        var before = new[] { new[] { 1 }, new[] { 0 } };
        var after = new[] { new[] { 0 }, new[] { 0 } };
        V6HotfixPasses.CyclicSwapResult Run(int blocked, int applied)
        {
            var pins = new PinBlockAttribution();
            for (var n = 0; n < blocked; n++) pins.Record(p, before, after);
            return new V6HotfixPasses.CyclicSwapResult(before, 5 - applied, 4 - applied, applied, Array.Empty<MirrorLog>(),
                ObservedPinBlockedAttempts: pins.Attempts, PinBlocks: pins);
        }
        var both = Run(2, 1).After(Run(3, 2));
        Assert.Equal(3, both.Applied);
        Assert.Equal(3, both.BeforeTotal);
        Assert.Equal(5, both.ObservedPinBlockedAttempts);
        Assert.Equal((0, 1, 5), Assert.Single(both.PinBlocks!.ByTarget()));
    }

    [Fact]
    public void dayProofCovUCountsBoardShortfallUpToDeficit()
    {
        var st = DayProofState();
        Assert.Equal(1, V6PortAnalyzer.DayProofCovU(ScheduleUtil.CachedProblem(st), st.Schedule.ToIntArray2D()));
    }

    [Fact]
    public void hf70NamesShortfallThatTheDayProofCovers()
    {
        var st = DayProofState();
        var r = V6HotfixPasses.DetectHF70Anomalies(st, st.Schedule.ToIntArray2D(), "t");
        Assert.Contains("（うち人員不足 1 件はこの希望と上限のままでは埋まらない）", r.Message);
    }

    [Fact]
    public void wallWhySaysProvenOnlyForProvenSlots()
    {
        Assert.Equal("いまの希望・担当・上限のままでは埋められないと実証済み", V6FinalPort.CovUWallWhy(3, 0));
        Assert.Equal("試した入れ替えでは埋まらなかった", V6FinalPort.CovUWallWhy(3, 3));
        Assert.Equal("実証済み1件・試した入れ替えでは埋まらなかった2件", V6FinalPort.CovUWallWhy(3, 2));
    }

    [Fact]
    public void floorCountsUpperZeroIsOn() => Assert.True(PolishGate.FloorCountsUpperZero);
}
