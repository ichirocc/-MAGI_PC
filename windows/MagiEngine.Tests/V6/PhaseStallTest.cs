using MagiEngine.V6;
using Xunit;

namespace MagiEngine.Tests.V6;

public class PhaseStallTest
{
    private long _now;
    private static ViolationReport Report(int soft) => new(new Dictionary<string, string>(), new Dictionary<string, string>(), new Dictionary<string, string>(),
        Breakdown: new Dictionary<string, int>(), Total: soft, Hard: 0, Soft: soft, WeightedScore: soft);

    [Fact]
    public void StopsOnlyAfterTheBestHasNotImprovedForTheLimit()
    {
        var stall = new PhaseStall(4_000L, () => false, () => _now);
        var forwarded = 0;
        var watch = stall.Watch((_, _, _, _) => forwarded++)!;
        watch("a", Report(10), 0L, 0L);
        _now = 3_000L;
        watch("a", Report(9), 0L, 0L);
        _now = 7_000L;
        watch("a", Report(9), 0L, 0L);   // 同じ値は改善ではない
        watch("a", null, 0L, 0L);
        Assert.False(stall.Stop());
        _now = 7_001L;
        Assert.True(stall.Stop());
        Assert.Equal(4, forwarded);
    }

    [Fact]
    public void TheOuterStopStillWins() => Assert.True(new PhaseStall(4_000L, () => true, () => _now).Stop());

    [Fact]
    public void ZeroLeavesTheSearchAsItWas()
    {
        Func<bool> outer = () => false;
        Action<string, ViolationReport?, long, long> forward = (_, _, _, _) => { };
        var stall = new PhaseStall(0L, outer, () => _now);
        _now = 1_000_000L;
        Assert.Same(outer, stall.Stop);
        Assert.Same(forward, stall.Watch(forward));
    }
}
