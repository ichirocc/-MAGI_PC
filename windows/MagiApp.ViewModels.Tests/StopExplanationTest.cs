using System.Text.RegularExpressions;
using MagiEngine.V6;

namespace MagiApp.ViewModels.Tests;

/// <summary>[3.643.0] 終わり方の一文は種別ごとに次の一手が決まり、内部名（英字）を含まない（Kotlin <c>StopExplanationTest</c> と 1 対 1）。</summary>
public class StopExplanationTest
{
    private static V6FinalPort.StopSummary S(V6FinalPort.StopKind kind, int hard, bool early = true) =>
        new(early, kind, UsedSec: 84, BudgetSec: 120, StalledSec: 45, RemainingHard: hard);

    [Fact]
    public void NothingToSayWhenTheDeadlineEndedAPerfectBoard() =>
        Assert.Null(StopExplanation.Of(S(V6FinalPort.StopKind.Deadline, 0, early: false)));

    /// <summary>[3.678.0] 必須 0 なら早く終えた理由も言わない（結果カードの見出しで足りる）。</summary>
    [Fact]
    public void EarlyStopWithNoHardLeftSaysNothing() => Assert.Null(StopExplanation.Of(S(V6FinalPort.StopKind.PlateauFloor, 0)));

    /// <summary>[3.678.0] 探索時間がすでに上限なら「延ばす」を勧めない。</summary>
    [Fact]
    public void DeadlineAtMaxBudgetDoesNotSuggestMoreTime()
    {
        var atMax = new V6FinalPort.StopSummary(false, V6FinalPort.StopKind.Deadline, UsedSec: 84, BudgetSec: V6FinalPort.MaxOptimizeSec, StalledSec: 45, RemainingHard: 2);
        Assert.Equal(StopNext.FindFix, StopExplanation.Of(atMax)!.Next);
    }

    [Fact]
    public void RemainingHardUsesUnits()
    {
        var e = StopExplanation.Of(S(V6FinalPort.StopKind.Deadline, 3, early: false), new Dictionary<string, int> { ["c3n"] = 1, ["covU"] = 2 })!;
        Assert.Contains("残る必須違反は 1件・2人です", e.Line);
        Assert.False(e.Line.Contains("主探索") || e.Line.Contains("制限時間"));
    }

    [Fact]
    public void EachKindMapsToItsNextStep()
    {
        Assert.Equal(StopNext.MoreTime, StopExplanation.Of(S(V6FinalPort.StopKind.Deadline, 2, early: false))!.Next);
        Assert.Equal(StopNext.ReviewStaffing, StopExplanation.Of(S(V6FinalPort.StopKind.PlateauFloor, 2))!.Next);
        Assert.Equal(StopNext.ReviewWishes, StopExplanation.Of(S(V6FinalPort.StopKind.WishFloor, 1))!.Next);
        Assert.Equal(StopNext.ReviewWishes, StopExplanation.Of(S(V6FinalPort.StopKind.C3nWallCertified, 1))!.Next);
        Assert.Equal(StopNext.FindFix, StopExplanation.Of(S(V6FinalPort.StopKind.C3nWallEmpirical, 1))!.Next);
        Assert.Equal(StopNext.FindFix, StopExplanation.Of(S(V6FinalPort.StopKind.NormalStall, 3))!.Next);
    }

    /// <summary>回数固定を優先して残した必須は、どの終わり方でも「もう減らせない」と言わず、だれの何を何回にできれば減るかを言う（Android 3.727.170）。</summary>
    [Fact]
    public void AHardViolationHeldByAFixedCountSaysWhichCount()
    {
        var hold = new DayCapHardRelief.PinHold(1, "A 12/30(水)=休", new[] { new DayCapHardRelief.PinNeed(0, 0, "Aさんの休", 9, 10) });
        foreach (var k in Enum.GetValues<V6FinalPort.StopKind>())
        {
            var e = StopExplanation.Of(S(k, 2, early: k != V6FinalPort.StopKind.Deadline) with { PinHold = hold })!;
            Assert.Equal((k == V6FinalPort.StopKind.Deadline ? "組む時間（120 秒）いっぱい探しました" : "84 秒で終えました") +
                "。残る必須違反 2件は、Aさんの休を 10回（固定は 9回）にできれば、上限 0 の日に置いて減らせます（合計 2→1）。回数の固定を優先したので、そのままにしています。" +
                "ゆるめるときは、分析タブの「回数の固定が最適化に与えた影響」から。", e.Line);
            Assert.Equal(StopNext.RelaxPin, e.Next);
        }
        var two = new DayCapHardRelief.PinHold(0, "A 12/30(水)=休・B 12/30(水)=日",
            new[] { new DayCapHardRelief.PinNeed(0, 0, "Aさんの休", 9, 10), new DayCapHardRelief.PinNeed(1, 0, "Bさんの休", 8, 7) });
        var line = StopExplanation.Of(S(V6FinalPort.StopKind.NormalStall, 3) with { PinHold = two }, new Dictionary<string, int> { ["covU"] = 3 })!.Line;
        Assert.Contains("残る必須違反 3人は、Aさんの休を 10回（固定は 9回）、Bさんの休を 7回（固定は 8回）にできれば、上限 0 の日に置いてなくせます。", line);
        Assert.Null(StopExplanation.Of(S(V6FinalPort.StopKind.NormalStall, 0) with { PinHold = two }));
    }

    /// <summary>「止めていた回数固定」の一覧: 必須違反を残している固定が先頭に来て、何回にできれば減るかを言う。ほかは多い順のまま。</summary>
    [Fact]
    public void ThePinListPutsTheOneHoldingAHardViolationFirst()
    {
        static PinTargetView T(int staff, int shift, int n) => new(staff, shift, $"職員{staff}", $"シ{shift}", 5, n);
        var all = new[] { T(3, 1, 90), T(1, 2, 40), T(0, 0, 1) };
        var stop = S(V6FinalPort.StopKind.NormalStall, 1) with { PinHold = new DayCapHardRelief.PinHold(0, "", new[] { new DayCapHardRelief.PinNeed(0, 0, "職員0さんのシ0", 5, 6) }) };
        Assert.Equal(new[] { 0, 3, 1 }, StopExplanation.OrderedPinTargets(all, stop).Select(t => t.Staff));
        Assert.Same(all, StopExplanation.OrderedPinTargets(all, null));
        Assert.Equal("職員0 シ0：5回に固定（必須違反が残っている理由です。6回にできれば減らせます）", StopExplanation.PinTargetText(all[2], stop));
        Assert.Equal("職員3 シ1：5回に固定（90回の試行を止めました）", StopExplanation.PinTargetText(all[0], stop));
    }

    /// <summary>種別の順（<see cref="V6FinalPort.StopKindOf"/>）: 発火なし → 救済が減らした回 → 人員不足の床 → 希望の床 → 壁 → 通常（Kotlin の「証明」の段は CP-SAT が要るので無い）。</summary>
    [Fact]
    public void StopKindOrder()
    {
        static V6FinalPort.StopKind Kind(bool fired = true, bool relief = false, bool covU = false, bool wish = false, bool wall = false, bool certified = false) =>
            V6FinalPort.StopKindOf(fired, relief, covU, wish, wall, () => certified);
        Assert.Equal(V6FinalPort.StopKind.Deadline, Kind(fired: false, relief: true, covU: true, wish: true, wall: true));
        // 救済が必須を減らした回は、床も壁も残りの説明にしない
        Assert.Equal(V6FinalPort.StopKind.NormalStall, Kind(relief: true, covU: true, wish: true, wall: true, certified: true));
        Assert.Equal(V6FinalPort.StopKind.PlateauFloor, Kind(covU: true, wish: true, wall: true));
        Assert.Equal(V6FinalPort.StopKind.WishFloor, Kind(wish: true, wall: true));
        Assert.Equal(V6FinalPort.StopKind.C3nWallCertified, Kind(wall: true, certified: true));
        Assert.Equal(V6FinalPort.StopKind.C3nWallEmpirical, Kind(wall: true));
        Assert.Equal(V6FinalPort.StopKind.NormalStall, Kind());
    }

    [Fact]
    public void LinesCarryTheNumbersAndNoInternalNames()
    {
        foreach (var k in Enum.GetValues<V6FinalPort.StopKind>())
        {
            var e = StopExplanation.Of(S(k, 1))!;
            Assert.False(Regex.IsMatch(e.Line, "[A-Za-z]"), $"内部名（英字）を画面に出さない: {e.Line}");
            Assert.Contains("1件", e.Line);
        }
        Assert.Contains("45 秒", StopExplanation.Of(S(V6FinalPort.StopKind.NormalStall, 3))!.Line);
        Assert.Null(StopExplanation.NextLabel(StopNext.None));
    }
}
