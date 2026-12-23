using MagiEngine.Model;
using MagiEngine.Tests.TestSupport;
using MagiEngine.V6;
using Range = MagiEngine.Model.Range;

namespace MagiEngine.Tests.V6;

/// <summary>Android <c>SoftPolishPinTest</c>: 「要調整を減らせるか試す」の研磨は、下限＝上限の回数固定を動かさない。採点では固定も罰の 1 つなので、守らせないと別の違反と引き換えに崩れる。</summary>
public class SoftPolishPinTest
{
    // 休は 2 回に固定。「2 日の窓に休 1 回以上」は 7 日で休が 3 回要る＝固定を 1 回越えると採点は良くなる。
    private static MagiState State(params int[] row) => MinimalState.Build(
        shifts: new List<Shift> { new("休", "休", "0", "", ShiftRole.Rest), new("A", "A", "0", "") },
        staffList: new List<Staff> { new("s0", 0) },
        schedule: new List<IReadOnlyList<int>> { row.ToList() },
        staffRange: new Dictionary<string, Range> { ["0,0"] = new Range("2", "2") },
        cons1: new List<C1Row> { new("2", "休", "1") });

    private static int Rests(int[][] b) => b[0].Count(v => v == 0);

    private static V6NativeOptimizer.PolishResult Polish(MagiState st, bool keepPins)
    {
        var left = 20_000;
        return V6NativeOptimizer.Hf80PostPolish(st, new Problem(st).InitialAssignment(), seconds: 1, seed: 7L, shouldStop: () => --left < 0, keepPins: keepPins);
    }

    [Fact]
    public async Task APinnedCountStaysWhereItIsWhileTheRestImproves()
    {
        var st = State(0, 0, 1, 1, 1, 1, 1);
        var before = UnifiedViolationChecker.Check(st, new Problem(st).InitialAssignment());
        Assert.Equal(3, Rests(Polish(st, keepPins: false).Schedule));   // 固定を守らせなければ休は 3 回になる
        var kept = Polish(st, keepPins: true);
        Assert.Equal(2, Rests(kept.Schedule));
        Assert.True(UnifiedViolationChecker.BetterReport(kept.Report, before), "固定の中でも窓の不足は減らせる");
        Assert.Equal(2, Rests(await V6NativeOptimizer.SoftPolishOnly(st, new Problem(st).InitialAssignment(), 1)));
    }

    [Fact]
    public void ACountAlreadyOffItsPinNeverMovesFurtherAway()
    {
        var st = State(0, 1, 1, 1, 1, 1, 1);
        var kept = Polish(st, keepPins: true);
        Assert.InRange(Rests(kept.Schedule), 2, 3);   // 1 回から 2 回へ近づくのはよいが、3 回を越えて離れない
    }
}
