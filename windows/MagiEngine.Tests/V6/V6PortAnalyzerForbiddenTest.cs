using MagiEngine.Model;
using MagiEngine.V6;
using Range = MagiEngine.Model.Range;

namespace MagiEngine.Tests.V6;

/// <summary>
/// フェーズ7 ピース4（<c>V6PortAnalyzer.Forbidden.cs</c>＝<see cref="V6PortAnalyzer.DiagnoseForbiddenRuns"/>）の
/// 移植テスト。
///
/// <c>V6PortAnalyzerTest.kt</c>（Kotlin 側、全16件）のうち、この移植で対象なのは
/// <c>diagnoseForbiddenRuns</c> を直接呼ぶ8件だけ:
///  - <c>diagnoseForbiddenRunsMarksFreelyBreakableRunAsEscapable</c>
///  - <c>diagnoseForbiddenRunsReportsWishPinnedRunAsStructurallyBlocked</c>
///  - <c>diagnoseForbiddenRunsVerifiesChainEscapeWhenDepartureCreatesCovU</c>
///  - <c>diagnoseForbiddenRunsReportsNoReceiverWallWhenChainCannotFill</c>
///  - <c>diagnoseForbiddenRunsVerifiesAdjacentDayEscape</c>
///  - <c>forbiddenRunSeqLabelMatchesRuleKeyDerivedFromCons3nRows</c>
///  - <c>wishPinnedCellIsNotAWallWhenMovingItRemovesTwoForbiddenFires</c>
///  - <c>adjacentDayFixIsNotAnEscapeWhenItOnlyTradesForbiddenRunForABrokenWish</c>
///
/// 残り8件は他ピースの対象（<c>V6PortAnalyzerCoverageTest.cs</c> の冒頭コメントに内訳あり）:
/// 9件が piece 3（<c>DiagnoseCoverage</c>、既に <c>V6PortAnalyzerCoverageTest.cs</c> で移植済み）、
/// <c>v6OverviewComputesAptAndRisk</c> が piece 9（<c>V6PortAnalyzer.Analyze</c>）、
/// <c>residualAnalysisTreatsWishBlockedCovUAsAWallEvenWhenSupplyFloorIsZero</c> が piece 17
/// （<c>V6FinalPort.CovUBlockedAmount</c>/<c>CovUStructuralWall</c> 未移植）。
/// </summary>
public class V6PortAnalyzerForbiddenTest
{
    private static readonly IReadOnlyDictionary<string, System.Text.Json.JsonElement> NoExtras =
        new Dictionary<string, System.Text.Json.JsonElement>();

    /// <summary>
    /// Kotlin 側 <c>forbiddenState(...)</c> の直訳。既定は「休/X/Y の3シフト・単一職員 s0・
    /// 単一グループ(全担当可)」の最小盤面で、日数は <paramref name="schedule"/> の1行目の長さから
    /// 逆算する（Kotlin の <c>schedule[0].size</c>）。
    /// </summary>
    private static MagiState ForbiddenState(
        IReadOnlyList<IReadOnlyList<int>> schedule,
        IReadOnlyList<C3Row> cons3n,
        IReadOnlyDictionary<string, int>? wishes = null,
        IReadOnlyList<Shift>? shifts = null,
        IReadOnlyList<Staff>? staff = null,
        IReadOnlyList<IReadOnlyList<int>>? groupShift = null,
        IReadOnlyList<C3wRow>? cons3w = null)
    {
        shifts ??= new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("X", "X", "", ""), new("Y", "Y", "", "") };
        staff ??= new List<Staff> { new("s0", 0) };
        groupShift ??= new List<IReadOnlyList<int>> { new List<int> { 1, 1, 1 } };
        var days = schedule[0].Count;
        return new MagiState(
            StartDate: "2026-01-01",
            EndDate: "2026-01-" + days.ToString().PadLeft(2, '0'),
            Shifts: shifts,
            Groups: Enumerable.Range(0, groupShift.Count).Select(idx => new Group($"G{idx}", $"G{idx}")).ToList(),
            StaffList: staff,
            Use2Patterns: false,
            GroupShift: groupShift,
            GroupShiftApt: groupShift.Select(g => (IReadOnlyList<string>)g.Select(_ => "").ToList()).ToList(),
            Schedule: schedule,
            Wishes: wishes ?? new Dictionary<string, int>(),
            StaffRange: new Dictionary<string, Range>(),
            NeedDay1: new Dictionary<string, string>(), NeedDay2: new Dictionary<string, string>(),
            Cons1: new List<C1Row>(), Cons2: new List<C2Row>(), Cons3: new List<C3Row>(),
            Cons3n: cons3n, Cons3m: new List<C3Row>(), Cons3mn: new List<C3Row>(),
            Cons41: new List<C41Row>(), Cons42: new List<C42Row>(),
            SkillGroups: new List<Group>(), Cons41s: new List<C41Row>(), Cons42s: new List<C42Row>(),
            ShiftColors: new Dictionary<string, string>(),
            Extras: NoExtras,
            Cons3w: cons3w);
    }

    // 外部レビュー R3: 前日セルの代替が全て c3w（希望の前日に禁止）を作る＝正味 HARD は減らない。
    [Fact]
    public void DiagnoseForbiddenRuns_CountsC3wCreatedByAlternative()
    {
        var st = ForbiddenState(
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1, 1 } },
            cons3n: new List<C3Row> { new(new List<string> { "X", "X" }) },
            wishes: new Dictionary<string, int> { ["0,1"] = 1 },
            cons3w: new List<C3wRow> { new("X", "休"), new("X", "Y") });

        var diag = V6PortAnalyzer.DiagnoseForbiddenRuns(st);
        var run = Assert.Single(diag.Runs);
        Assert.DoesNotContain(run.Cells, c => c.Escape == ForbiddenCellEscape.Free);
        Assert.True(diag.AllBlocked);
    }

    // 需要も希望も無い盤面の禁止連続は、どのセルも休へ変えるだけで安全に崩せる＝Free。
    // Free を含む run は「『変更案を探す』で直せる」と案内される（もし残っていたら探索未到達の本物のシグナル）。
    [Fact]
    public void DiagnoseForbiddenRuns_MarksFreelyBreakableRunAsEscapable()
    {
        var st = ForbiddenState(
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 0 } },   // X X 休 → [X,X] が1件
            cons3n: new List<C3Row> { new(new List<string> { "X", "X" }) });

        var diag = V6PortAnalyzer.DiagnoseForbiddenRuns(st);
        Assert.Equal(1, diag.TotalRuns);
        var run = Assert.Single(diag.Runs);
        Assert.True(run.Escapable, "安全な代替がある run は escapable");
        Assert.Contains(run.Cells, c => c.Escape == ForbiddenCellEscape.Free);
        Assert.Contains("『変更案を探す』で直せます", run.Hint);
    }

    // 両セルとも本人希望どおり＝希望セルは wishLocked で探索が動かさない（設計どおり）。
    // 全セル Pinned → 構造的に崩せないことを正直に案内する（実機 c3n=1 が67エポック不動だった穴の再現）。
    [Fact]
    public void DiagnoseForbiddenRuns_ReportsWishPinnedRunAsStructurallyBlocked()
    {
        var st = ForbiddenState(
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 0 } },
            cons3n: new List<C3Row> { new(new List<string> { "X", "X" }) },
            wishes: new Dictionary<string, int> { ["0,0"] = 1, ["0,1"] = 1 });   // 両セルとも X を希望固定

        var diag = V6PortAnalyzer.DiagnoseForbiddenRuns(st);
        var run = Assert.Single(diag.Runs);
        Assert.True(run.Cells.All(c => c.Escape == ForbiddenCellEscape.Pinned), "全セル希望固定");
        Assert.True(diag.AllBlocked);
        Assert.True(
            run.Hint.Contains("本人の希望") && run.Hint.Contains("残ります"),
            "希望固定の明示と対処の案内");
    }

    // 手で固定したセルは「本人希望」と言わない（直す場所は勤務表の固定）。旧: 手動固定も「本人と相談して希望を調整」と案内した。
    [Fact]
    public void ManuallyPinnedForbiddenRunIsNotCalledAWish()
    {
        var st = ForbiddenState(
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 0 } },
            cons3n: new List<C3Row> { new(new List<string> { "X", "X" }) },
            wishes: new Dictionary<string, int> { ["0,0"] = 1 }) with { ManualPins = new List<ManualPin> { new(0, 1, 1) } };
        var run = Assert.Single(V6PortAnalyzer.DiagnoseForbiddenRuns(st).Runs);
        Assert.True(run.Cells.All(c => c.Escape == ForbiddenCellEscape.Pinned));
        Assert.True(run.Cells[1].Detail.StartsWith("手で固定=X", StringComparison.Ordinal), run.Cells[1].Detail);
        Assert.True(run.Cells[0].Detail.StartsWith("本人希望=X", StringComparison.Ordinal), run.Cells[0].Detail);
        Assert.True(run.Hint.Contains("手で固定したマス: ") && run.Hint.Contains("本人の希望: "), run.Hint);
        Assert.Contains("残ります。勤務表で手の固定を外すか、本人と相談して希望を1件調整してください", run.Hint);
        Assert.Equal(new[] { false, true }, run.Cells.Select(c => c.ByHand));
        var handOnly = Assert.Single(V6PortAnalyzer.DiagnoseForbiddenRuns(st with
        {
            Wishes = new Dictionary<string, int>(), ManualPins = new List<ManualPin> { new(0, 0, 1), new(0, 1, 1) },
        }).Runs);
        Assert.True(handOnly.Certified);
        Assert.Contains("残ります。勤務表で手の固定を外してください", handOnly.Hint);
    }

    // 希望と手の固定が同じマスに重なっていたら、固定を外すだけでは崩せない＝両方を言う。固定だけのマスがあれば、それを外せば足りる。
    [Fact]
    public void ACellHeldByBothAWishAndAPinNeedsBothChanges()
    {
        var st = ForbiddenState(
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 0 } },
            cons3n: new List<C3Row> { new(new List<string> { "X", "X" }) },
            wishes: new Dictionary<string, int> { ["0,0"] = 1, ["0,1"] = 1 }) with { ManualPins = new List<ManualPin> { new(0, 0, 1), new(0, 1, 1) } };
        var run = Assert.Single(V6PortAnalyzer.DiagnoseForbiddenRuns(st).Runs);
        Assert.True(run.Cells.All(c => c.ByHand && c.AlsoWish && c.Detail.StartsWith("本人希望と手の固定=X", StringComparison.Ordinal)), run.Cells[0].Detail);
        Assert.True(run.Certified);
        Assert.Contains("残ります。勤務表で手の固定を外し、本人と相談してその日の希望も調整してください", run.Hint);
        Assert.Equal((false, false), (run.FreedByWish, run.FreedByUnpin));
        var pinOnly = Assert.Single(V6PortAnalyzer.DiagnoseForbiddenRuns(st with { Wishes = new Dictionary<string, int> { ["0,0"] = 1 } }).Runs);
        Assert.Contains("残ります。勤務表で1/2(金)の手の固定を外してください", pinOnly.Hint);
        Assert.Equal((false, true), (pinOnly.FreedByWish, pinOnly.FreedByUnpin));
    }

    // 並べた日の一部しか効かないときは、効く日を名指しする（変えても抜けた席に入る人がいない日・希望を変えても固定が残る日を選ばせない）。
    [Fact]
    public void TheHintNamesTheDayWhenOnlySomeOfTheListedDaysWork()
    {
        var st = ForbiddenState(
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1, 2 } },
            cons3n: new List<C3Row> { new(new List<string> { "X", "Y" }) },
            wishes: new Dictionary<string, int> { ["0,0"] = 1, ["0,1"] = 2 });
        static ForbiddenRunDiag Run(MagiState s) => Assert.Single(V6PortAnalyzer.DiagnoseForbiddenRuns(s).Runs);
        Assert.Contains("残ります。本人と相談して、どちらか1件の希望を調整してください", Run(st).Hint);
        var needY = Run(st with { Shifts = st.Shifts.Select(s => s.Kigou == "Y" ? s with { Need1 = "1" } : s).ToList() });
        Assert.Equal(new[] { false, true }, needY.Cells.Select(c => c.Stuck));
        Assert.Contains("残ります。本人と相談して1/1(木)の希望を調整してください", needY.Hint);
        var alsoPinned = Run(st with { ManualPins = new List<ManualPin> { new(0, 1, 2) } });
        Assert.Contains("残ります。本人と相談して1/1(木)の希望を調整してください", alsoPinned.Hint);
    }

    // 手の固定が本人の希望と違うシフトなら、固定を外すと希望のシフトへ動く。そこでも禁止の並びになるなら、固定を外すだけでは崩せない。
    [Fact]
    public void UnpinningOntoAWishThatIsAlsoForbiddenNeedsBothChanges()
    {
        var both = new List<C3Row> { new(new List<string> { "X", "Y" }), new(new List<string> { "X", "Z" }) };
        MagiState Of(List<C3Row> rules) => ForbiddenState(
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1, 2 } }, cons3n: rules,
            shifts: new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("X", "X", "", ""), new("Y", "Y", "", ""), new("Z", "Z", "", "") },
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 1, 1 } },
            wishes: new Dictionary<string, int> { ["0,1"] = 3 }) with { ManualPins = new List<ManualPin> { new(0, 0, 1), new(0, 1, 2) } };
        var run = Assert.Single(V6PortAnalyzer.DiagnoseForbiddenRuns(Of(both)).Runs);
        Assert.Equal(new[] { false, true }, run.Cells.Select(c => c.AlsoWish));
        Assert.StartsWith("手で固定=Y", run.Cells[1].Detail);
        Assert.Contains("固定を外し、希望も変えれば崩せます", run.Cells[1].Detail);
        Assert.Contains("残ります。勤務表で1/1(木)の手の固定を外してください", run.Hint);
        var fine = Assert.Single(V6PortAnalyzer.DiagnoseForbiddenRuns(Of(both.Take(1).ToList())).Runs);
        Assert.Equal(new[] { false, false }, fine.Cells.Select(c => c.AlsoWish));
        Assert.Contains("残ります。勤務表で手の固定を外してください", fine.Hint);
        // 希望は、上限 0 でふだんは置かないシフトでも反映される＝固定を外すだけで足りる。
        var capped = Of(new List<C3Row> { new(new List<string> { "Z", "Y" }) }) with
        {
            Schedule = new List<IReadOnlyList<int>> { new List<int> { 3, 2 } }, Wishes = new Dictionary<string, int> { ["0,0"] = 3, ["0,1"] = 1 },
            StaffRange = new Dictionary<string, Range> { ["0,1"] = new Range("", "0") },
            ManualPins = new List<ManualPin> { new(0, 0, 3), new(0, 1, 2) },
        };
        var p = ScheduleUtil.CachedProblem(capped);
        Assert.True(p.WishFixed(0, 1));
        Assert.DoesNotContain(1, p.AllowedShiftsForStaff(0));
        var capRun = Assert.Single(V6PortAnalyzer.DiagnoseForbiddenRuns(capped).Runs);
        Assert.Equal(new[] { true, false }, capRun.Cells.Select(c => c.AlsoWish));
        Assert.Contains("残ります。勤務表で1/2(金)の手の固定を外してください", capRun.Hint);
    }

    // 離脱すると covU 穴が空くが、玉突き連鎖（FindCovUChain=探索本体と同一関数）で埋め直せる局面は
    // Chain（実証済みの多段手）として案内される。
    // c3n −1 / pref +1 は HARD 件数が同じでも重みでは点数が良くなる＝分類は Pinned のまま、文言にだけ一文を添える。
    [Fact]
    public void WishPinnedCellShowsScoreHintWhenWeightedScoreImproves()
    {
        var st = ForbiddenState(
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 0 } },
            cons3n: new List<C3Row> { new(new List<string> { "X", "X" }) },
            wishes: new Dictionary<string, int> { ["0,0"] = 1, ["0,1"] = 1 });

        var run = Assert.Single(V6PortAnalyzer.DiagnoseForbiddenRuns(st).Runs);
        Assert.True(run.Cells.All(c => c.Escape == ForbiddenCellEscape.Pinned));
        Assert.True(run.Cells.All(c => c.Detail.EndsWith(V6PortAnalyzer.WishScoreHint, StringComparison.Ordinal)));
        Assert.EndsWith(V6PortAnalyzer.WishScoreHint, run.Hint);
    }

    // 希望を破るとその日の人員不足（covU）が空く局面では点数も良くならない＝一文を添えない。
    [Fact]
    public void WishPinnedCellOmitsScoreHintWhenDepartureOpensCovU()
    {
        var st = ForbiddenState(
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1, 1 } },
            cons3n: new List<C3Row> { new(new List<string> { "P", "P" }) },
            shifts: new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("P", "P", "1", ""), new("Q", "Q", "", "") },
            staff: new List<Staff> { new("s0", 0) },
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 1 } },
            wishes: new Dictionary<string, int> { ["0,0"] = 1, ["0,1"] = 1 });

        var run = Assert.Single(V6PortAnalyzer.DiagnoseForbiddenRuns(st).Runs);
        Assert.DoesNotContain(run.Cells, c => c.Detail.Contains(V6PortAnalyzer.WishScoreHint));
        Assert.DoesNotContain(V6PortAnalyzer.WishScoreHint, run.Hint);
    }

    [Fact]
    public void DiagnoseForbiddenRuns_VerifiesChainEscapeWhenDepartureCreatesCovU()
    {
        // P(需要1/日)を s0 が2連続（[P,P]禁止）。s0 が抜けた穴は休中の s1 が埋められる。
        var st = ForbiddenState(
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1, 1 }, new List<int> { 0, 0 } },
            cons3n: new List<C3Row> { new(new List<string> { "P", "P" }) },
            shifts: new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("P", "P", "1", ""), new("Q", "Q", "", "") },
            staff: new List<Staff> { new("s0", 0), new("s1", 0) },
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 1 } });

        var diag = V6PortAnalyzer.DiagnoseForbiddenRuns(st);
        var run = Assert.Single(diag.Runs);
        Assert.True(
            run.Cells.Any(c => c.Escape == ForbiddenCellEscape.Chain),
            "玉突き連鎖の実在を実証したうえで escapable");
        Assert.True(run.Hint.Contains("玉突き") || run.Hint.Contains("隣接日"));
    }

    // [3.643.0/根拠の精度] 壁の「証明相当（全セル希望固定）」と「探索手の全滅（経験的）」を値で区別する
    [Fact]
    public void ForbiddenRunCertificateIsOnlyTheAllWishPinnedRun()
    {
        var shifts = new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("P", "P", "1", ""), new("Q", "Q", "", "") };
        var staff = new List<Staff> { new("s0", 0), new("s1", 0) };
        var exhausted = ForbiddenState(
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1, 1 }, new List<int> { 0, 0 } },
            cons3n: new List<C3Row> { new(new List<string> { "P", "P" }) },
            wishes: new Dictionary<string, int> { ["1,0"] = 0, ["1,1"] = 0 }, shifts: shifts, staff: staff);
        var d1 = V6PortAnalyzer.DiagnoseForbiddenRuns(exhausted);
        Assert.True(d1.AllBlocked);
        Assert.False(d1.AllBlockedCertified, "受け皿なしの壁は証明相当ではない");
        var pinned = ForbiddenState(
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1, 1 } },
            cons3n: new List<C3Row> { new(new List<string> { "X", "X" }) },
            wishes: new Dictionary<string, int> { ["0,0"] = 1, ["0,1"] = 1 });
        var d2 = V6PortAnalyzer.DiagnoseForbiddenRuns(pinned);
        Assert.True(d2.AllBlocked);
        Assert.True(d2.AllBlockedCertified, "全セル希望固定の壁は証明相当");
    }

    private static MagiState WallState(Dictionary<string, int>? wishes = null) => ForbiddenState(
        schedule: new List<IReadOnlyList<int>> { new List<int> { 1, 1 }, new List<int> { 0, 0 } },
        cons3n: new List<C3Row> { new(new List<string> { "P", "P" }) }, wishes: wishes,
        shifts: new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("P", "P", "1", ""), new("Q", "Q", "", "") },
        staff: new List<Staff> { new("s0", 0), new("s1", 0) });

    // 受け皿の無い壁: 組み合わせの手まで探しても無い＝「試していない」とは書かず、塞がったままにする。
    [Fact]
    public void ConfirmForbiddenWallsKeepsAWallWithoutAMove()
    {
        var st = WallState(new Dictionary<string, int> { ["1,0"] = 0, ["1,1"] = 0 });
        var before = V6PortAnalyzer.DiagnoseForbiddenRuns(st);
        Assert.Single(before.UncheckedWalls);
        Assert.Contains("試していません", before.Runs.Single().Hint);
        var after = V6PortAnalyzer.ConfirmForbiddenWalls(st, st.Schedule.ToIntArray2D(), before);
        var run = after.Runs.Single();
        Assert.False(run.OneMove);
        Assert.False(run.Escapable);
        Assert.True(after.AllBlocked);
        Assert.Empty(after.UncheckedWalls);   // 調べ終えた壁はもう調べない
        Assert.DoesNotContain("試していません", run.Hint);
        Assert.Contains("組み合わせる手も探しましたが", run.Hint);
        Assert.Contains("周辺の希望を1件調整するか", run.Hint);   // 次の一手の案内は残る
    }

    // 並びのセルからの手が見つからなくても、組み合わせの手で必須が減るなら「崩せる」側へ移す（判定が手を見落とした形を、塞がりの記録で作る）。
    [Fact]
    public void ConfirmForbiddenWallsMovesAWallWithAMoveToTheEscapableSide()
    {
        var st = WallState();
        var real = V6PortAnalyzer.DiagnoseForbiddenRuns(st);
        var missed = real with
        {
            Runs = real.Runs.Select(r => r with { Cells = r.Cells.Select(c => c with { Escape = ForbiddenCellEscape.Blocked }).ToList() }).ToList(),
        };
        Assert.True(missed.AllBlocked);
        var after = V6PortAnalyzer.ConfirmForbiddenWalls(st, st.Schedule.ToIntArray2D(), missed);
        var run = after.Runs.Single();
        Assert.True(run.OneMove);
        Assert.True(run.Escapable);
        Assert.False(after.AllBlocked);
        Assert.Equal(V6PortAnalyzer.ForbiddenOneMoveHint, run.Hint);
    }

    // 3 人・6 マスを順に入れ替える多段の玉突きでだけ崩せる並びも「崩せる」と出す（1 セルの変更や 2 人の入れ替えだけを試すと壁に見える）。
    [Fact]
    public void ConfirmForbiddenWallsFindsAWallThatOnlyALongChainBreaks()
    {
        var st = ForbiddenState(
            schedule: new List<IReadOnlyList<int>> { new List<int> { 3, 1, 3, 3, 3, 3 }, new List<int> { 1, 3, 1, 1, 1, 1 }, new List<int> { 3, 3, 3, 1, 3, 1 } },
            cons3n: new List<C3Row> { new(new List<string> { "夜", "A4" }), new(new List<string> { "A4", "夜" }) },
            wishes: new Dictionary<string, int> { ["0,0"] = 3, ["1,0"] = 1, ["1,2"] = 1, ["2,3"] = 1, ["2,5"] = 1 },
            shifts: new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("A4", "A4", "2", ""), new("Dﾃ", "Dﾃ", "1", ""), new("夜", "夜", "3", "") },
            staff: new List<Staff> { new("s0", 0), new("職員B", 0), new("s1", 0) },
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 0, 1, 0, 1 } });
        var board = st.Schedule.ToIntArray2D();
        var wall = V6PortAnalyzer.DiagnoseForbiddenRuns(st);
        Assert.Contains(wall.UncheckedWalls, r => r.StaffIndex == 2 && r.StartDay == 2);
        var plain = FixSuggester.SuggestResult(st, board, focusStaff: 2, maxResults: int.MaxValue, deadlineMs: 3000L).Suggestions;
        Assert.DoesNotContain(plain, s => s.Kind == FixKind.Eject);
        var chain = Assert.Single(
            FixSuggester.SuggestResult(st, board, focusStaff: 2, maxResults: int.MaxValue, deadlineMs: 3000L, ejectionChain: true).Suggestions,
            s => s.Kind == FixKind.Eject);
        Assert.Equal(3, chain.Ops.Select(o => o.Staff).Distinct().Count());
        Assert.True(chain.DeltaHard < 0);
        var after = V6PortAnalyzer.ConfirmForbiddenWalls(st, board, wall);
        Assert.True(after.Runs.Single(r => r.StaffIndex == 2 && r.StartDay == 2).OneMove);
    }

    // 必須は減っても、同じ日に別の禁止の並びができるだけの手では「崩せる」と言わない。
    //   2 日目を入れ替えると s1 の W→Z は消えるが、s0 は X→Y から X→Z（これも禁止）に替わるだけ（1 日目の X は s0 の希望）。
    [Fact]
    public void ConfirmForbiddenWallsIgnoresAMoveThatOnlySwapsTheForbiddenRun()
    {
        var shifts = new List<Shift> { new("休", "休", "", "", ShiftRole.Rest) };
        shifts.AddRange(new[] { "X", "Y", "Z", "W" }.Select(s => new Shift(s, s, "", "")));
        var st = ForbiddenState(
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1, 2 }, new List<int> { 4, 3 } },
            cons3n: new List<C3Row> { new(new List<string> { "X", "Y" }), new(new List<string> { "X", "Z" }), new(new List<string> { "W", "Z" }) },
            wishes: new Dictionary<string, int> { ["0,0"] = 1 }, shifts: shifts,
            staff: new List<Staff> { new("s0", 0), new("s1", 0) },
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 1, 1, 1 } })
            with { NeedDay1 = new Dictionary<string, string> { ["1,0"] = "1", ["4,0"] = "1", ["2,1"] = "1", ["3,1"] = "1" } };
        var board = st.Schedule.ToIntArray2D();
        var swap = FixSuggester.SuggestResult(st, board, focusStaff: 0, maxResults: int.MaxValue, deadlineMs: 3000L).Suggestions;
        Assert.Contains(swap, s => s.DeltaHard < 0 && s.Ops.Any(o => o.Staff == 0 && o.Day == 1));   // 必須が減る入れ替えは在る
        var after = V6PortAnalyzer.ConfirmForbiddenWalls(st, board, V6PortAnalyzer.DiagnoseForbiddenRuns(st));
        var mine = after.Runs.Single(r => r.StaffIndex == 0);
        Assert.False(mine.OneMove);
        Assert.False(mine.Escapable);
        Assert.True(after.Runs.Single(r => r.StaffIndex == 1).Escapable);   // 相手の並びは本当に消える
    }

    // 同じ人の別の並びが崩れる手や、並びの日に足りないシフトを埋める手は、この並び（X→Y。X の次は何を置いても禁止）を崩したと数えない。
    [Fact]
    public void ConfirmForbiddenWallsCountsOnlyMovesThatFreeADayOfThisRun()
    {
        var names = new[] { "休", "X", "Y", "Z", "P", "Q" };
        var shifts = names.Select(n => new Shift(n, n, "", "", n == "休" ? ShiftRole.Rest : ShiftRole.None)).ToList();
        var afterX = names.Select(n => new C3Row(new List<string> { "X", n })).ToList();
        MagiState State(List<int> row, List<C3Row> cons, Dictionary<string, string>? need = null) => ForbiddenState(
            schedule: new List<IReadOnlyList<int>> { row }, cons3n: cons,
            wishes: new Dictionary<string, int> { ["0,0"] = 1 }, shifts: shifts,
            staff: new List<Staff> { new("s0", 0) },
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 1, 1, 1, 1 } })
            with { NeedDay1 = need ?? new Dictionary<string, string>() };
        var otherRun = State(new List<int> { 1, 2, 0, 4, 5 }, afterX.Append(new C3Row(new List<string> { "P", "Q" })).ToList());
        var shortage = State(new List<int> { 1, 2, 0 }, afterX, new Dictionary<string, string> { ["3,1"] = "1" });
        foreach (var st in new[] { otherRun, shortage })
        {
            var board = st.Schedule.ToIntArray2D();
            var moves = FixSuggester.SuggestResult(st, board, focusStaff: 0, maxResults: int.MaxValue, deadlineMs: 3000L).Suggestions;
            Assert.Contains(moves, s => s.DeltaHard < 0 && s.Ops.Any(o => o.Day == 1));   // この並びの日を変えて必須が減る手は在る
            var wall = V6PortAnalyzer.ConfirmForbiddenWalls(st, board, V6PortAnalyzer.DiagnoseForbiddenRuns(st)).Runs.Single(r => r.StartDay == 0);
            Assert.False(wall.OneMove);
            Assert.False(wall.Escapable);
        }
    }

    // 全部のマスが固定なら、代わりに入れるシフトや人が無くても「変えないかぎり崩せない」壁＝探さない。1 か所外すだけでは足りないことを言う。
    [Fact]
    public void ARunOfFixedCellsIsCertifiedEvenWithoutAReceiver()
    {
        var byWish = WallState(new Dictionary<string, int> { ["1,0"] = 0, ["1,1"] = 0, ["0,0"] = 1, ["0,1"] = 1 });
        var byHand = WallState(new Dictionary<string, int> { ["1,0"] = 0, ["1,1"] = 0 })
            with { ManualPins = new List<ManualPin> { new(0, 0, 1), new(0, 1, 1) } };
        foreach (var st in new[] { byWish, byHand })
        {
            var d = V6PortAnalyzer.DiagnoseForbiddenRuns(st);
            var run = Assert.Single(d.Runs);
            Assert.True(d.AllBlockedCertified, run.Hint);
            Assert.Empty(d.UncheckedWalls);
            Assert.All(run.Cells, c => Assert.True(c.Stuck));
            Assert.False(run.OneRelease);
            Assert.Contains("このマスだけでは崩せません: 代替2件全滅", run.Cells[0].Detail);
            Assert.Contains("残ります。" + V6PortAnalyzer.ForbiddenReleaseNotEnough, run.Hint);
        }
        Assert.True(Assert.Single(V6PortAnalyzer.DiagnoseForbiddenRuns(WallState(new Dictionary<string, int> { ["0,0"] = 1, ["0,1"] = 1 })).Runs).OneRelease);
    }

    private static MagiState ReleaseState(List<int> row, List<List<string>> rules, Dictionary<string, int> wishes, Dictionary<string, string> need) =>
        ForbiddenState(schedule: new List<IReadOnlyList<int>> { row }, cons3n: rules.Select(r => new C3Row(r)).ToList(), wishes: wishes,
            shifts: new[] { "休", "X", "Y", "Z" }.Select(s => new Shift(s, s, "", "", s == "休" ? ShiftRole.Rest : ShiftRole.None)).ToList(),
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 1, 1 } }) with { NeedDay1 = need };

    // 固定や希望を外したあとは、抜けた席が不足しても、その 1 マスの変更で必須の合計が減るなら直し方に数える。
    [Fact]
    public void AReleaseThatLowersTheTotalIsNamedEvenWhenTheSeatItLeavesStaysEmpty()
    {
        // どちらの日も、いまのシフトと Z が 1 人ずつ（Z は居ない）
        var need = new Dictionary<string, string> { ["1,0"] = "1", ["3,0"] = "1", ["2,1"] = "1", ["3,1"] = "1" };
        var first = new Dictionary<string, int> { ["0,0"] = 1 };
        var shortage = ReleaseState(new List<int> { 1, 2 }, new List<List<string>> { new() { "X", "Y" } }, new Dictionary<string, int> { ["0,0"] = 1, ["0,1"] = 2 }, need);
        Assert.EndsWith("本人と相談して、どちらか1件の希望を調整してください", Assert.Single(V6PortAnalyzer.DiagnoseForbiddenRuns(shortage).Runs).Hint);
        var board = shortage.Schedule.ToIntArray2D();
        var hard = UnifiedViolationChecker.Check(shortage, board).Hard;
        board[0][1] = 3;
        Assert.True(UnifiedViolationChecker.Check(shortage with { Wishes = first }, board).Hard < hard, "言ったとおりにすると必須が減る");
        // 言ったとおりに外した直後は、作り直せば減ると言う（「変更案を探す」は、別の所に不足を作る案を出さない）。
        var open = shortage with { Wishes = first };
        var now = open.Schedule.ToIntArray2D();
        Assert.Empty(FixSuggester.SuggestResult(open, now, maxResults: int.MaxValue, deadlineMs: 8000L).Suggestions);
        var after = V6PortAnalyzer.DiagnoseForbiddenRuns(open);
        foreach (var d in new[] { after, V6PortAnalyzer.ConfirmForbiddenWalls(open, now, after) })
        {
            Assert.Equal(V6PortAnalyzer.ForbiddenRemakeHint, Assert.Single(d.Runs).Hint);
            Assert.True(d.Runs[0].Escapable);
        }
        Assert.Single(after.UncheckedWalls);   // 不足を作らずに崩せる組み合わせがあれば、そちらを言う
        // 真ん中の日だけ、1 日で 2 本の並びが消える。
        var middle = ReleaseState(new List<int> { 1, 1, 1 }, new List<List<string>> { new() { "X", "X" } },
            Enumerable.Range(0, 3).ToDictionary(d => $"0,{d}", _ => 1), Enumerable.Range(0, 3).ToDictionary(d => $"1,{d}", _ => "1"));
        Assert.All(V6PortAnalyzer.DiagnoseForbiddenRuns(middle).Runs, r => Assert.EndsWith("本人と相談して1/2(金)の希望を調整してください", r.Hint));
        // 隣の日も変えれば崩せる（X休XX休 → X休X休X）。
        var next = ReleaseState(new List<int> { 1, 0, 1, 1, 0 }, new List<List<string>> { new() { "休", "休" }, new() { "X", "X" } },
            new Dictionary<string, int> { ["0,2"] = 1, ["0,3"] = 1 }, new Dictionary<string, string>())
            with { GroupShift = new List<IReadOnlyList<int>> { new List<int> { 1, 1, 0, 0 } } };
        Assert.EndsWith("本人と相談して1/4(日)の希望を調整してください", Assert.Single(V6PortAnalyzer.DiagnoseForbiddenRuns(next).Runs).Hint);
        // 外した直後も同じ答え。
        Assert.True(Assert.Single(V6PortAnalyzer.DiagnoseForbiddenRuns(next with { Wishes = new Dictionary<string, int> { ["0,2"] = 1 } }).Runs).Escapable);
    }

    // 「『変更案を探す』で直せます」は、本当にその案が出る手だけに言う。必須の合計は減るのに案に出ない手は、作り直しを案内する。
    [Fact]
    public void TheSuggestionPromiseHoldsExactlyWhenTheChangeIsOffered()
    {
        var xy = new List<List<string>> { new() { "X", "Y" } };
        var first = new Dictionary<string, int> { ["0,0"] = 1 };
        // 抜ける席は前から不足
        var alreadyShort = ReleaseState(new List<int> { 1, 2 }, xy, first, new Dictionary<string, string> { ["2,1"] = "2", ["3,1"] = "1" });
        // 崩すと希望の前日の禁止に当たる
        var banBefore = ReleaseState(new List<int> { 1, 1, 1 }, new List<List<string>> { new() { "X", "X" } }, new Dictionary<string, int> { ["0,0"] = 1, ["0,2"] = 1 }, new Dictionary<string, string>())
            with { Cons3w = new[] { "休", "Y", "Z" }.Select(k => new C3wRow("X", k)).ToList() };
        // Y は 1 回ちょうど
        var exactCount = ReleaseState(new List<int> { 1, 2 }, xy, first, new Dictionary<string, string>()) with { StaffRange = new Dictionary<string, Range> { ["0,2"] = new("1", "1") } };
        foreach (var (st, offered) in new[] { (alreadyShort, true), (banBefore, false), (exactCount, false) })
        {
            Assert.Equal(offered, FixSuggester.SuggestResult(st, st.Schedule.ToIntArray2D(), maxResults: int.MaxValue, deadlineMs: 8000L).Suggestions.Any(s => s.DeltaHard < 0));
            Assert.All(V6PortAnalyzer.DiagnoseForbiddenRuns(st).Runs, run =>
            {
                Assert.Equal(offered, run.Hint.Contains("『変更案を探す』で直せます"));
                Assert.Equal(!offered, run.RemakeOnly);
            });
        }
    }

    // 外したあとの設定で見る: 固定を外すと、上限 0 でふだんは置かない希望のシフトへ動く。希望を取り消すと、埋まっていた目安のシフトがまた置ける。
    [Fact]
    public void TheReleaseIsJudgedWithTheSettingsAfterIt()
    {
        var rules = new List<List<string>> { new() { "X", "Y" }, new() { "X", "休" }, new() { "X", "X" } };
        var need = new Dictionary<string, string> { ["1,0"] = "1" };
        var capped = ReleaseState(new List<int> { 1, 2 }, rules, new Dictionary<string, int> { ["0,1"] = 3 }, need)
            with { StaffRange = new Dictionary<string, Range> { ["0,3"] = new("", "0") }, ManualPins = new List<ManualPin> { new(0, 0, 1), new(0, 1, 2) } };
        Assert.EndsWith("勤務表で1/2(金)の手の固定を外してください", Assert.Single(V6PortAnalyzer.DiagnoseForbiddenRuns(capped).Runs).Hint);
        // 外した直後も同じ答え。
        Assert.True(Assert.Single(V6PortAnalyzer.DiagnoseForbiddenRuns(capped with { ManualPins = new List<ManualPin> { new(0, 0, 1) } }).Runs).Escapable);
        var target = ReleaseState(new List<int> { 1, 2 }, rules, new Dictionary<string, int> { ["0,0"] = 1, ["0,1"] = 2 }, need)
            with { GroupShiftApt = new List<IReadOnlyList<string>> { new List<string> { "", "", "", "1" } } };
        Assert.EndsWith("本人と相談して1/2(金)の希望を調整してください", Assert.Single(V6PortAnalyzer.DiagnoseForbiddenRuns(target).Runs).Hint);
        // 希望を取り消すと、同じ日の拡張希望の禁止が効き始める日は名指ししない。
        var under = ReleaseState(new List<int> { 1, 1, 1 }, new List<List<string>> { new() { "X", "X" } }, Enumerable.Range(0, 3).ToDictionary(d => $"0,{d}", _ => 1), new Dictionary<string, string>())
            with { ExtWishes = new List<ExtWish> { new(0, new List<string> { "2026-01-02" }, new List<string> { "休", "Y", "Z" }) } };
        Assert.Collection(V6PortAnalyzer.DiagnoseForbiddenRuns(under).Runs,
            r => Assert.Contains("本人と相談して1/1(木)の希望を調整してください", r.Hint), r => Assert.Contains("本人と相談して1/3(土)の希望を調整してください", r.Hint));
    }

    // 希望か手の固定だけでできた壁は証明済み＝探さない。時間が無いときは、確かめたと言わず元の判定のまま。
    [Fact]
    public void ConfirmForbiddenWallsSkipsCertifiedWallsAndLeavesUntriedOnesUnchanged()
    {
        var pinned = ForbiddenState(
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1, 1 } },
            cons3n: new List<C3Row> { new(new List<string> { "X", "X" }) },
            wishes: new Dictionary<string, int> { ["0,0"] = 1, ["0,1"] = 1 });
        var d = V6PortAnalyzer.DiagnoseForbiddenRuns(pinned);
        Assert.True(d.AllBlockedCertified);
        Assert.Empty(d.UncheckedWalls);
        Assert.Same(d, V6PortAnalyzer.ConfirmForbiddenWalls(pinned, pinned.Schedule.ToIntArray2D(), d));
        var st = WallState(new Dictionary<string, int> { ["1,0"] = 0, ["1,1"] = 0 });
        var before = V6PortAnalyzer.DiagnoseForbiddenRuns(st);
        Assert.Same(before, V6PortAnalyzer.ConfirmForbiddenWalls(st, st.Schedule.ToIntArray2D(), before, budgetMs: 0L));
    }

    // 同じ局面で唯一の受け皿 s1 が両日とも休へ希望固定されると連鎖が実在しなくなり、
    // 「covU受け皿なし」として全セル Blocked＝構造的な壁を正直に報告する（3.263.0 の教訓の c3n 版）。
    [Fact]
    public void DiagnoseForbiddenRuns_ReportsNoReceiverWallWhenChainCannotFill()
    {
        var st = ForbiddenState(
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1, 1 }, new List<int> { 0, 0 } },
            cons3n: new List<C3Row> { new(new List<string> { "P", "P" }) },
            wishes: new Dictionary<string, int> { ["1,0"] = 0, ["1,1"] = 0 },   // s1 は両日とも休へ希望固定＝連鎖の受け皿なし
            shifts: new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("P", "P", "1", ""), new("Q", "Q", "", "") },
            staff: new List<Staff> { new("s0", 0), new("s1", 0) },
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 1 } });

        var diag = V6PortAnalyzer.DiagnoseForbiddenRuns(st);
        var run = Assert.Single(diag.Runs);
        Assert.True(run.Cells.All(c => c.Escape == ForbiddenCellEscape.Blocked), "全セルが受け皿なしで塞がる");
        Assert.True(run.Cells.All(c => c.Detail.Contains("受け皿なし")));
        Assert.True(diag.AllBlocked);
        // [3.284.0] 「証明」の強さを限定: 受け皿なしの塞がりは「探索手の全滅を検証」であり
        //   全空間の数学的証明ではない＝断定を避けた文言になったことを固定。
        Assert.Contains("試していません", run.Hint);
        Assert.DoesNotContain("すべてを検証", run.Hint);
    }

    // 代替が全て新たな禁止連続を作る局面でも、隣接日調整（TryFixForbiddenRunViaAdjacentDay=
    // 探索本体と同一関数）で崩せるなら Adjacent として実証つきで案内される。
    [Fact]
    public void DiagnoseForbiddenRuns_VerifiesAdjacentDayEscape()
    {
        // s0: [Q, P, P, 休]。禁止=[P,P](run@1-2)・[Q,休]・[Q,Q]。
        //   day1 の代替は 休→[Q,休]@0 / Q→[Q,Q]@0 と全て新たな禁止連続を作るが、
        //   day0 を Q→休 に隣接日調整すれば day1=休 が安全に置ける＝Adjacent。
        //   day2 は休へ変えるだけで安全＝Free（同一 run 内で両分類が同時に検証される）。
        var st = ForbiddenState(
            schedule: new List<IReadOnlyList<int>> { new List<int> { 2, 1, 1, 0 } },
            cons3n: new List<C3Row>
            {
                new(new List<string> { "P", "P" }),
                new(new List<string> { "Q", "休" }),
                new(new List<string> { "Q", "Q" }),
            },
            shifts: new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("P", "P", "", ""), new("Q", "Q", "", "") });

        var diag = V6PortAnalyzer.DiagnoseForbiddenRuns(st);
        var run = diag.Runs.Single(r => r.SeqLabel == "P→P");
        var day1 = run.Cells.Single(c => c.DayIndex == 1);
        var day2 = run.Cells.Single(c => c.DayIndex == 2);
        Assert.Equal(ForbiddenCellEscape.Adjacent, day1.Escape);
        Assert.Equal(ForbiddenCellEscape.Free, day2.Escape);
        Assert.True(run.Escapable);
    }

    /// <summary>
    /// [3.297.0 壁の緩和導線の前提] ForbiddenDiag の <c>SeqLabel</c> が、cons3n 行から
    /// <c>Problem.ResolveC3</c> と同じ意味論（<b>最初の空白まで</b>を本体とする）で作ったキーと一致すること。
    ///
    /// MagiViewModel（Android版）の <c>relaxForbiddenRule</c> はこのキー一致だけを頼りに「壁になっている
    /// 並び」を削除するため、ここがずれると「削除ボタンを押しても何も消えない」か「別のルールが消える」。
    /// 空白を<b>除去</b>する <c>SettingFixAction.DELETE_DUP_SEQ</c> のキーとは意味が違う点も同時に押さえる
    /// （このテストは Kotlin 側の意図をそのまま固定するだけで、C# 側に <c>DELETE_DUP_SEQ</c> 相当は
    /// まだ移植していない＝UI層/piece 9+の管轄）。
    /// </summary>
    [Fact]
    public void ForbiddenRunSeqLabelMatchesRuleKeyDerivedFromCons3nRows()
    {
        var rows = new List<C3Row>
        {
            new(new List<string> { "X", "X" }),
            new(new List<string> { "X", "Y", "" }),      // 末尾空白（実データで普通に出る形）
            new(new List<string> { "Y", "", "X" }),      // 途中空白＝ResolveC3 は ["Y"] として扱う
        };
        var st = ForbiddenState(
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 2, 0 } },   // X X Y 休 → [X,X] と [X,Y] が1件ずつ
            cons3n: rows);

        static string RuleKey(C3Row row)
        {
            var patternList = row.Pattern.ToList();
            var end = patternList.FindIndex(string.IsNullOrWhiteSpace);
            var body = end >= 0 ? patternList.Take(end).ToList() : patternList;
            return string.Join("→", body);
        }
        var keys = rows.Select(RuleKey).ToList();
        Assert.Equal(new List<string> { "X→X", "X→Y", "Y" }, keys);

        var diag = V6PortAnalyzer.DiagnoseForbiddenRuns(st);
        Assert.True(diag.TotalRuns > 0, "違反 run が検出されること");
        foreach (var run in diag.Runs)
        {
            Assert.True(keys.Contains(run.SeqLabel), $"seqLabel={run.SeqLabel} が cons3n 行のキーに含まれること");
        }
        // 削除導線は同じ並びの重複行をまとめて消す＝キー一致で数えられること。
        Assert.Equal(1, keys.Count(k => k == "X→X"));
    }

    /// <summary>
    /// [3.311.0] 1セルが<b>複数の</b>禁止連続 fire に関与する局面では、希望どおりのセルでも動かす価値がある。
    /// 禁止「X→X」・行 X,X,X の中央セルは 2件の fire に関与し、休へ動かすと c3n 2→0 / pref 0→1 ＝
    /// BetterReport の第1キー hard が 2→1 と厳密に改善する（isBetter は採用する）。
    /// 旧実装は <c>wishLocked &amp;&amp; wish == cur</c> で HARD 差分を見ずに即 Pinned を返し、run 全体を
    /// 「構造壁」と誤診していた。偽の壁は 3.281.0 の短い停滞タイムアウトを早期に発火させうる。
    /// </summary>
    [Fact]
    public void WishPinnedCellIsNotAWallWhenMovingItRemovesTwoForbiddenFires()
    {
        var st = ForbiddenState(
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 1 } },   // X X X → [X,X] が2件
            cons3n: new List<C3Row> { new(new List<string> { "X", "X" }) },
            wishes: new Dictionary<string, int> { ["0,1"] = 1 });   // 中央セルだけ X を希望固定

        var diag = V6PortAnalyzer.DiagnoseForbiddenRuns(st);
        var center = diag.Runs.SelectMany(r => r.Cells).Where(c => c.DayIndex == 1).ToList();
        Assert.True(center.Count > 0, "中央セルが検出される");
        // 希望固定の徹底（規則 A）により、探索は希望どおりのセルを動かさない＝崩せる手でも「希望固定」と名乗る（2026-10-06）。
        Assert.True(center.All(c => c.Escape == ForbiddenCellEscape.Pinned && c.Detail.Contains("この希望を1件変えれば崩せます")),
            $"探索が打たない手を探索未到達に見せない: {string.Join(",", center.Select(c => c.Escape))}");
        Assert.False(diag.AllBlocked, "希望でない両端は崩せる＝この盤面を構造壁と誤診しない");
    }

    /// <summary>
    /// [3.343.0] <b>隣接日調整でも「正味の HARD が減るか」まで見る</b>。
    ///
    /// 3.311.0 で Pinned 判定へ <c>prefCost</c> を入れたとき、隣接日調整（Adjacent）の分岐には入れ忘れて
    /// いた。隣接日調整はこの職員の複数日を動かすので、本セルだけでなく行全体の希望違反が増えうる。
    ///
    /// この盤面（担当可能=休/X/Y の1名・T=3・行 X,Y,X・day1 は Y を希望固定）:
    ///  - day0 はどの代替も新たな禁止連続を作り、隣接日 day1 は希望固定で動かせない＝Blocked。
    ///  - day1 を「休」にすると「休→X」が新たに発火するが、day2 を「休」へ変えれば並びは崩せる。
    ///    ところが day1 の希望を破るので <b>c3n 1→0 に対し pref 0→1＝正味の HARD は減らない</b>
    ///    （HARD 件数は正味 0。希望セルは wishLocked で探索が動かさない）。
    /// 旧実装はこれを Adjacent＝「崩せる」と誤って主張し、①利用者へ「探索が見つけていないだけ」と
    /// 誤った期待を与え ②3.281.0 の停滞打ち切り（全 run 塞がりなら短い閾値）を発火させなくしていた。
    /// </summary>
    [Fact]
    public void AdjacentDayFixIsNotAnEscapeWhenItOnlyTradesForbiddenRunForABrokenWish()
    {
        var st = ForbiddenState(
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1, 2, 1 } },   // X Y X → [X,Y] が1件
            cons3n: new List<C3Row>
            {
                new(new List<string> { "X", "Y" }),   // 本命の違反
                new(new List<string> { "Y", "Y" }),   // day0 を Y にしても崩れない
                new(new List<string> { "休", "X" }),  // day1 を休にすると新たに発火する
                new(new List<string> { "休", "Y" }),  // day0 を休にしても崩れない
            },
            wishes: new Dictionary<string, int> { ["0,1"] = 2 });   // day1 は Y を希望固定

        var diag = V6PortAnalyzer.DiagnoseForbiddenRuns(st);
        Assert.Equal(1, diag.TotalRuns);
        var cells = diag.Runs.SelectMany(r => r.Cells).ToList();
        Assert.True(
            cells.All(c => c.Escape != ForbiddenCellEscape.Adjacent),
            "希望を破る代金のほうが高い手を『崩せる』と主張してはいけない: " +
                string.Join(",", cells.Select(c => $"{c.DayIndex}:{c.Escape}")));
        var pinned = cells.Where(c => c.DayIndex == 1).ToList();
        Assert.True(
            pinned.All(c => c.Escape == ForbiddenCellEscape.Pinned),
            "希望が効いていることを『希望固定』として説明する: " + string.Join(",", pinned.Select(c => c.Escape)));
        Assert.True(diag.AllBlocked, "全セル塞がり＝停滞打ち切りが正しく発火できる");
    }
}
