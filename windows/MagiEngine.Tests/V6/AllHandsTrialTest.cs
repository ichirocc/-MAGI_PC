using MagiEngine.Model;
using MagiEngine.Tests.Fixtures;
using MagiEngine.Tests.TestSupport;
using MagiEngine.V6;

namespace MagiEngine.Tests.V6;

/// <summary>全員がそろう日を増やす試算（Kotlin <c>AllHandsTrialTest</c>）。CP-SAT は差し替えて、期間の拾い方と採る条件を確かめる。最後の 1 本だけ本物で解く（C# だけ）。</summary>
[Collection("PolishGateGlobal")]
public class AllHandsTrialTest
{
    private readonly MagiState _base = StateJsonSerializer.Parse(FixtureLoader.ReadRaw("sept2026_state.json"));
    private readonly MagiState _st;
    private readonly Problem _p;
    private readonly int[][] _board;
    private readonly ViolationReport _before;

    public AllHandsTrialTest()
    {
        _st = _base with { ConsAllHands = new[] { new AllHandsRow("G0", new[] { "休", "有" }, "毎週", "1") } };
        _p = new Problem(_st);
        _board = _st.Schedule.Select(r => r.ToArray()).ToArray();
        _before = UnifiedViolationChecker.Check(_st, _board);
    }

    [Fact]
    public void GapsAddUpToTheCheckersCount()
    {
        var gaps = AllHandsTrial.Gaps(_p, _board);
        Assert.NotEmpty(gaps);
        Assert.Equal(_before.Breakdown["allHands"], gaps.Sum(g => g.Short));
        Assert.Empty(AllHandsTrial.Gaps(new Problem(_base), _board));
    }

    /// <summary>希望の無い日へ全員を出勤させた盤面: 必須が増えるなら採らず、増えなければその期間の不足が減る。</summary>
    [Fact]
    public void TryGapTakesOnlyBoardsThatKeepTheHardRulesAndFillTheGap()
    {
        var g = AllHandsTrial.Gaps(_p, _board)[0];
        AllHandsTrial.Row? Try(ViolationReport before, AllHandsTrial.Solved? s) => AllHandsTrial.TryGap(_st, _p, _board, before, g, (_, _, _) => s);
        Assert.Null(Try(_before, new(_board.Copy2D()))!.Fix);
        Assert.Null(Try(_before, null));
        Assert.Null(Try(_before, new(null))!.Fix);

        var rule = _p.ConsAllHands[g.Rule];
        var rest = ScheduleUtil.RestShiftIndex(_st)!.Value;
        var all = _board.Copy2D();
        foreach (var i in _p.GroupMembers[g.Group]) all[i][g.From] = Enumerable.Range(0, _p.K).First(k => k != rest && !rule.Banned[k] && _p.CanDo(i, k));
        if (UnifiedViolationChecker.Check(_st, all).Hard > _before.Hard) Assert.Null(Try(_before, new(all))!.Fix);
        var f = Try(_before with { Hard = int.MaxValue }, new(all))!.Fix;
        if (_p.KeepsWishPins(_board, all) && _p.HoldsManualPins(all) && _p.KeepsExtBan(_board, all) && !V6SearchOperators.ExactPinRegression(_p, _board, all))
        {
            Assert.NotNull(f);
            Assert.Contains(g.From, f!.Days);
            Assert.Equal(_board.Select((r, i) => r.Where((x, j) => x != all[i][j]).Count()).Sum(), f.Changed);
        }
        else Assert.Null(f);
    }

    [Fact]
    public void CpsatFillsAtLeastOneGapWithoutMoreHardViolations()
    {
        using var on = new CpsatOn();
        foreach (var g in AllHandsTrial.Gaps(_p, _board))
        {
            var r = AllHandsTrial.TryGap(_st, _p, _board, _before, g, AllHandsTrial.Cpsat(() => false));
            Assert.NotNull(r);
            if (r!.Fix is not { } f) continue;
            Assert.True(f.ShortAfter < g.Short);
            Assert.True(UnifiedViolationChecker.Check(_st, f.Board).Hard <= _before.Hard);
            return;
        }
        Assert.Fail("どの期間もそろえられない");
    }
}
