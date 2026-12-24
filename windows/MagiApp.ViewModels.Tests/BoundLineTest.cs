using MagiEngine.V6;

namespace MagiApp.ViewModels.Tests;

/// <summary>Kotlin <c>BoundLineTest</c> の 1 対 1 移植。</summary>
public class BoundLineTest
{
    private static V6FinalPort.BoundSummary B(long hard, bool proven, double? gap, bool capDays = false) => new(hard, proven, 100, 101.0, gap, false, capDays);

    [Fact]
    public void ProvenMinimumAndGap() =>
        Assert.Equal("根拠: 必須違反 4 件はこれ以上減らせないと証明済み・最良との差は多くても 1.8%", StopExplanation.BoundLineOf(B(4, true, 0.018), 4));

    [Fact]
    public void SmallGapSaysWithinOnePercent() =>
        Assert.Equal("根拠: 必須違反なし・最良との差は 1% 以下", StopExplanation.BoundLineOf(B(0, true, 0.004), 0));

    [Fact]
    public void UnprovenOrDifferentHardSaysOnlyGap()
    {
        Assert.Equal("根拠: 最良との差は多くても 12.5%", StopExplanation.BoundLineOf(B(4, false, 0.125), 4));
        Assert.Equal("根拠: 最良との差は多くても 12.5%", StopExplanation.BoundLineOf(B(3, true, 0.125), 4));
    }

    /// <summary>上限 0 の日があるときの証明は、その日に置かない範囲のもの。</summary>
    [Fact]
    public void CapZeroDaysNarrowTheProof()
    {
        Assert.Equal("根拠: 必須違反 4 件は、上限 0 の日に置かない範囲では最少と証明済み", StopExplanation.BoundLineOf(B(4, true, null, capDays: true), 4));
        Assert.Equal("根拠: 必須違反なし", StopExplanation.BoundLineOf(B(0, true, null, capDays: true), 0));
    }

    [Fact]
    public void NothingToSay()
    {
        Assert.Null(StopExplanation.BoundLineOf(null, 4));
        Assert.Null(StopExplanation.BoundLineOf(B(3, true, null), 4));
    }
}
