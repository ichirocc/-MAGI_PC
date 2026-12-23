using MagiEngine.Model;
using MagiEngine.Tests.TestSupport;
using MagiEngine.V6;
// System.Range (built-in C# 8+ slice type, brought into scope by the SDK's implicit
// `global using global::System;`) collides by simple name with MagiEngine.Model.Range.
using Range = MagiEngine.Model.Range;

namespace MagiEngine.Tests.V6;

/// <summary>
/// [フェーズ7ピース8] <c>V6SwapSuggesterTest.kt</c>の唯一のテストを移植。
///
/// [重複排除の頑健化] <c>FixSuggester.Suggest</c> が実質同一の盤面変化を複数回返さないことを検証する。
/// 旧署名(kind名+ops列挙順)は①SwapXDayが起点(i1,j1)/(i2,j2)どちらから見るかでopsが逆順生成され別署名化
/// ②Phase5(SwapXDay)がj2==j1(同日)を除外していないためPhase2(Swap)と同じ盤面変化を別kindで重複生成、
/// の2種で同一の手を複数回表示していた。両方の違反(low/high)を1回のスワップで同時解消できる最小盤面を
/// 用意し、その唯一の解が重複なく1件だけ返ることを確認する。
/// </summary>
public class FixSuggesterTest
{
    private static IReadOnlyList<Shift> Shifts() =>
        new List<Shift> { new("Y", "Y", "", ""), new("X", "X", "", "") };

    [Fact]
    public void SuggestDoesNotDuplicateSameBoardChangeAcrossKinds()
    {
        var groups = new List<Group> { new("G0", "G0") };
        var staff = new List<Staff> { new("s0", 0), new("s1", 0) };
        var schedule = new List<IReadOnlyList<int>>
        {
            new List<int> { 0, 0 },   // s0: Y,Y（Xのlo=1を満たさない＝low違反）
            new List<int> { 1, 0 },   // s1: X,Y（Xのhi=0を超える＝high違反）
        };
        var st = new MagiState(
            StartDate: "2026-01-01",
            EndDate: "2026-01-02",
            Shifts: Shifts(),
            Groups: groups,
            StaffList: staff,
            Use2Patterns: false,
            GroupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1 } },
            GroupShiftApt: new List<IReadOnlyList<string>> { new List<string> { "", "" } },
            Schedule: schedule,
            Wishes: new Dictionary<string, int>(),
            StaffRange: new Dictionary<string, Range>
            {
                ["0,1"] = new Range(Lo: "1", Hi: ""),
                ["1,1"] = new Range(Lo: "", Hi: "0"),
            },
            NeedDay1: new Dictionary<string, string>(),
            NeedDay2: new Dictionary<string, string>(),
            Cons1: new List<C1Row>(),
            Cons2: new List<C2Row>(),
            Cons3: new List<C3Row>(),
            Cons3n: new List<C3Row>(),
            Cons3m: new List<C3Row>(),
            Cons3mn: new List<C3Row>(),
            Cons41: new List<C41Row>(),
            Cons42: new List<C42Row>(),
            SkillGroups: new List<Group>(),
            Cons41s: new List<C41Row>(),
            Cons42s: new List<C42Row>(),
            ShiftColors: new Dictionary<string, string>(),
            Extras: new Dictionary<string, System.Text.Json.JsonElement>());

        var sched = st.Schedule.ToIntArray2D();
        var before = UnifiedViolationChecker.Check(st, sched);
        Assert.Equal(0, before.Hard);
        Assert.True((before.Breakdown.GetValueOrDefault("low", 0) + before.Breakdown.GetValueOrDefault("high", 0)) > 0,
            "初期 low+high 違反あり");

        var results = FixSuggester.Suggest(st, sched, maxResults: 20, deadlineMs: 8000L);

        // day を含めた正規化署名（本体のsigとは独立に、テスト側で盤面変化の実体を数える）。
        string NormSig(FixSuggestion sug)
        {
            var real = sug.Ops.Where(op => op.ToShift != sched[op.Staff][op.Day]).ToList();
            return string.Join("|",
                real.OrderBy(op => op.Staff).ThenBy(op => op.Day).Select(op => $"{op.Staff}.{op.Day}.{op.ToShift}"));
        }
        var sigs = results.Select(NormSig).ToList();
        Assert.Equal(sigs.Count, sigs.ToHashSet().Count);

        // 低/高を同時に解消する「同日スワップ」に相当する提案が、kind(Swap/SwapXDay)やops順に依らず
        // 重複なくちょうど1件だけ含まれること。
        var fullFix = results.Where(sug =>
        {
            var real = sug.Ops.Where(op => op.ToShift != sched[op.Staff][op.Day]).ToList();
            return real.Count == 2
                && real.Any(op => op.Staff == 0 && op.Day == 0 && op.ToShift == 1)
                && real.Any(op => op.Staff == 1 && op.Day == 0 && op.ToShift == 0);
        }).ToList();
        Assert.Single(fullFix);
    }

    /// <summary>置けるシフトが 1 つも無い人がいても、ほかの人の案を探し終える（旧: 1 日の総当たりが空の候補で落ち、案が 1 件も出なかった）。</summary>
    [Fact]
    public void APersonWithNoPlaceableShiftDoesNotStopTheSearch()
    {
        var st = MinimalState.Build(
            startDate: "2026-01-01", endDate: "2026-01-01",
            shifts: new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("D", "D", "1", "") },
            groups: new List<Group> { new("G0", "G0"), new("G1", "G1") }, staffList: new List<Staff> { new("A", 0), new("B", 0), new("C", 1) }, use2Patterns: false,
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1 }, new List<int> { 0, 0 } },
            groupShiftApt: new List<IReadOnlyList<string>> { new List<string> { "", "" }, new List<string> { "", "" } },
            schedule: new List<IReadOnlyList<int>> { new List<int> { 0 }, new List<int> { 0 }, new List<int> { 0 } });
        var found = FixSuggester.Suggest(st, st.Schedule.ToIntArray2D(), deadlineMs: 8000L);
        Assert.Contains(found, r => r.Ops.SequenceEqual(new[] { new FixCell(0, 0, 1) }) && r.DeltaHard < 0);
    }

    /// <summary>[Android 3.507.4 同期] 下限割れ（lo=2）でも上限 0 のシフトは連鎖でも置かない＝最適化器（MayPlace）と同じ。</summary>
    [Fact]
    public void ChainDoesNotPlaceShiftsWithZeroCap()
    {
        var st = MinimalState.Build(
            startDate: "2026-08-01", endDate: "2026-08-03",
            shifts: new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("A", "A", "", "") },
            groups: new List<Group> { new("G", "G") }, staffList: new List<Staff> { new("X", 0), new("Y", 0) }, use2Patterns: false,
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1 } }, groupShiftApt: new List<IReadOnlyList<string>> { new List<string> { "", "" } },
            schedule: new List<IReadOnlyList<int>> { new List<int> { 0, 0, 0 }, new List<int> { 1, 1, 0 } }, wishes: new Dictionary<string, int>(),
            staffRange: new Dictionary<string, Range> { ["0,1"] = new("2", "0") },
            needDay1: new Dictionary<string, string>(), needDay2: new Dictionary<string, string>(),
            cons1: new List<C1Row>(), cons2: new List<C2Row>(), cons3: new List<C3Row>(), cons3n: new List<C3Row>(), cons3m: new List<C3Row>(), cons3mn: new List<C3Row>(),
            cons41: new List<C41Row>(), cons42: new List<C42Row>());
        var sched = st.Schedule.Select(r => r.ToArray()).ToArray();
        Assert.True(UnifiedViolationChecker.Check(st, sched).CountViolations.ContainsKey("0,1"));
        var results = FixSuggester.Suggest(st, sched, maxResults: 20, deadlineMs: 4000L);
        Assert.DoesNotContain(results, r => r.Ops.Any(op => op.Staff == 0 && op.ToShift == 1));
    }

    /// <summary>[Android 同日同期] 連鎖の途中のコマも TryOps と同じ規則で選ぶ。D 必要 1・禁止連 D-D・A の D 下限 3、不足は隣り合う日1・日2。
    /// 旧: 2 コマ目に日2（不足−1 と引き換えに禁止連＋1＝HARD 同数で weighted が小さい）を選び、最後に連鎖ごと棄却されて
    /// Chain 0 件。新: 日1→日3→日5 の 3 コマ（2 コマの手と重ならない）が出る。</summary>
    [Fact]
    public void ChainRoundDoesNotPickCellThatTradesIntoAnotherHardFamily()
    {
        var st = MinimalState.Build(
            startDate: "2026-08-03", endDate: "2026-08-08",
            shifts: new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("D", "D", "1", ""), new("N", "N", "", "") },
            groups: new List<Group> { new("G0", "G0") }, staffList: new List<Staff> { new("A", 0), new("B", 0), new("C", 0) }, use2Patterns: false,
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 1 } }, groupShiftApt: new List<IReadOnlyList<string>> { new List<string> { "", "", "" } },
            schedule: new List<IReadOnlyList<int>>
            {
                new List<int> { 0, 0, 0, 0, 0, 0 },   // A: 休休休休休休
                new List<int> { 1, 0, 0, 1, 0, 1 },   // B: D休休D休D
                new List<int> { 0, 0, 0, 0, 1, 0 },   // C: 休休休休D休
            },
            staffRange: new Dictionary<string, Range> { ["0,1"] = new("3", "") },
            cons3n: new[] { new C3Row(new[] { "D", "D" }) });
        var sched = st.Schedule.Select(r => r.ToArray()).ToArray();
        var baseRep = UnifiedViolationChecker.Check(st, sched);
        Assert.Equal(2, baseRep.Breakdown.GetValueOrDefault("covU", 0));
        Assert.Equal(0, baseRep.Breakdown.GetValueOrDefault("c3n", 0));
        var chains = FixSuggester.Suggest(st, sched, maxResults: 200, deadlineMs: 20000L).Where(r => r.Kind == FixKind.Chain).ToList();
        var want = new HashSet<FixCell> { new(0, 1, 1), new(0, 3, 1), new(0, 5, 1) };
        Assert.True(chains.Any(c => c.Ops.ToHashSet().SetEquals(want) && c.DeltaHard == -1),
            string.Join(" / ", chains.Select(c => string.Join(",", c.Ops.Select(op => $"{op.Staff}.{op.Day}.{op.ToShift}")))));
    }

    /// <summary>手で崩した希望セル（pref 違反）を希望へ戻す単一変更を候補に出す。</summary>
    [Fact]
    public void RestoreWishLockedProposesWishValue()
    {
        var st = MinimalState.Build(
            startDate: "2026-08-03", endDate: "2026-08-05",
            shifts: new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("D", "D", "", "") },
            groups: new List<Group> { new("G0", "G0") }, staffList: new List<Staff> { new("A", 0), new("B", 0) }, use2Patterns: false,
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1 } }, groupShiftApt: new List<IReadOnlyList<string>> { new List<string> { "", "" } },
            schedule: new List<IReadOnlyList<int>> { new List<int> { 1, 0, 0 }, new List<int> { 0, 0, 0 } },
            wishes: new Dictionary<string, int> { ["0,0"] = 0 });
        var sched = st.Schedule.Select(r => r.ToArray()).ToArray();
        Assert.True(UnifiedViolationChecker.Check(st, sched).Breakdown.GetValueOrDefault("pref", 0) > 0);
        var restore = new FixCell(0, 0, 0);
        var on = FixSuggester.Suggest(st, sched, maxResults: 50);
        Assert.True(on.Any(r => r.Kind == FixKind.Change && r.Ops.SequenceEqual(new[] { restore }) && r.DeltaHard < 0), string.Join(" / ", on.Select(r => r.Label)));
    }

    /// <summary>打ち切りの有無は呼出ごとの戻り値に載る（V61-04: 旧は静的変数で、後の探索が前の探索の値を上書きした）。</summary>
    [Fact]
    public void TimedOutBelongsToEachCall()
    {
        var st = MinimalState.Build(
            startDate: "2026-01-01", endDate: "2026-01-02",
            shifts: Shifts(), groups: new List<Group> { new("G0", "G0") }, staffList: new List<Staff> { new("s0", 0), new("s1", 0) }, use2Patterns: false,
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1 } },
            groupShiftApt: new List<IReadOnlyList<string>> { new List<string> { "", "" } },
            schedule: new List<IReadOnlyList<int>> { new List<int> { 0, 0 }, new List<int> { 1, 0 } },
            staffRange: new Dictionary<string, Range> { ["0,1"] = new(Lo: "1", Hi: ""), ["1,1"] = new(Lo: "", Hi: "0") });
        var sched = st.Schedule.ToIntArray2D();
        var cut = FixSuggester.SuggestResult(st, sched, deadlineMs: -1L);
        var full = FixSuggester.SuggestResult(st, sched, deadlineMs: 60_000L);
        Assert.True(cut.TimedOut, "締切 -1 は打ち切り");
        Assert.True(cut.TimedOut && !full.TimedOut, "後の探索が前の結果を書き換えない");
    }
}
