using MagiEngine.Model;
using MagiEngine.Tests.Fixtures;
using MagiEngine.Tests.TestSupport;
using MagiEngine.V6;

namespace MagiEngine.Tests.V6;

/// <summary>上限超過・下限割れを減らす試算（Kotlin <c>RangeFixTrialTest</c>）。CP-SAT は差し替えて、外れの拾い方と採る条件を確かめる。最後の 1 本だけ本物で解く（C# だけ）。</summary>
[Collection("PolishGateGlobal")]
public class RangeFixTrialTest
{
    private readonly MagiState _st = StateJsonSerializer.Parse(FixtureLoader.ReadRaw("sept2026_state.json"));
    private readonly Problem _p;
    private readonly int[][] _board;
    private readonly ViolationReport _before;

    public RangeFixTrialTest()
    {
        _p = new Problem(_st);
        _board = _st.Schedule.Select(r => r.ToArray()).ToArray();
        _before = UnifiedViolationChecker.Check(_st, _board);
    }

    private static int Out(ViolationReport r) => r.Breakdown.GetValueOrDefault("low") + r.Breakdown.GetValueOrDefault("high");

    [Fact]
    public void SpotsAddUpToTheCheckersCount()
    {
        var spots = RangeFixTrial.Spots(_p, _board);
        Assert.NotEmpty(spots);
        Assert.Equal(_before.Breakdown.GetValueOrDefault("high"), spots.Where(s => s.Over).Sum(s => s.Out));
        Assert.Equal(_before.Breakdown.GetValueOrDefault("low"), spots.Where(s => !s.Over).Sum(s => s.Out));
    }

    [Fact]
    public void TrySpotTakesOnlyBoardsThatKeepTheRulesAndReduceTheSpot()
    {
        RangeFixTrial.Row? Try(RangeFixTrial.Spot s, RangeFixTrial.Solved? r, ViolationReport? before = null) => RangeFixTrial.TrySpot(_st, _p, _board, before ?? _before, s, (_, _, _) => r);
        var spots = RangeFixTrial.Spots(_p, _board);
        Assert.Null(Try(spots[0], null));
        Assert.Null(Try(spots[0], new(null))!.Fix);
        Assert.Null(Try(spots[0], new(_board.Copy2D()))!.Fix);

        // 1 マス替えた盤面を総当たりし、採る・採らないを別に数えた条件と突き合わせる。1 マスでは必須が必ず増えるので、必須を問わない場合も見る。
        var taken = 0;
        var loose = _before with { Hard = int.MaxValue };
        foreach (var s in spots)
            for (var j = 0; j < _p.T; j++)
                for (var k = 0; k < _p.K; k++)
                {
                    if ((_board[s.Staff][j] == s.Shift) != s.Over || (k == s.Shift) == s.Over) continue;
                    var b = _board.Copy2D();
                    b[s.Staff][j] = k;
                    var after = UnifiedViolationChecker.Check(_st, b);
                    var keeps = _p.HoldsManualPins(b) && _p.KeepsWishPins(_board, b) && _p.KeepsExtBan(_board, b) && !V6SearchOperators.ExactPinRegression(_p, _board, b);
                    var good = Out(after) < Out(_before) && keeps;
                    Assert.Equal(good && after.Hard <= _before.Hard, Try(s, new(b))!.Fix is not null);
                    var f = Try(s, new(b), loose)!.Fix;
                    Assert.Equal(good, f is not null);
                    if (f is null) continue;
                    taken++;
                    Assert.Equal(1, f.Changed);
                    Assert.Equal(1, Math.Abs(f.Count - s.Count));
                }
        Assert.True(taken > 0);
    }

    [Fact]
    public void CpsatReducesAtLeastOneSpotWithoutMoreHardViolations()
    {
        using var on = new CpsatOn();
        foreach (var s in RangeFixTrial.Spots(_p, _board))
        {
            var r = RangeFixTrial.TrySpot(_st, _p, _board, _before, s, RangeFixTrial.Cpsat(() => false));
            Assert.NotNull(r);
            if (r!.Fix is not { } f) continue;
            var after = UnifiedViolationChecker.Check(_st, f.Board);
            Assert.True(after.Hard <= _before.Hard && Out(after) < Out(_before));
            Assert.Equal(s.Over, f.Count < s.Count);
            return;
        }
        Assert.Fail("どこも減らせない");
    }
}
