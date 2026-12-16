using MagiApp.ViewModels.Tests.TestSupport;
using MagiEngine.Model;
using static MagiEngine.V6.OversightCheck;

namespace MagiApp.ViewModels.Tests;

/// <summary>見落としやすい点の文（<see cref="OversightText"/>、Kotlin <c>AiInput.oversightLines</c> の移植）。範囲外の職員・シフト・スキルグループの項目は出さない。</summary>
public class OversightTextTest
{
    private static MagiState St() => MinimalState.Build() with
    {
        StartDate = "2026-12-07",
        Shifts = new List<Shift> { new("休み", "休", "", "", ShiftRole.Rest), new("日勤", "D", "1", "") },
        StaffList = new List<Staff> { new("一郎", 0), new("二郎", 0) },
        SkillGroups = new List<Group> { new("ベテラン", "V") },
    };

    [Fact]
    public void FindingsBecomeOneLineEach()
    {
        var lines = OversightText.Lines(St(), new Finding[]
        {
            new LongRun(0, 7, 0, 1),
            new ShiftSpread(1, 0, 7, 1, 0),
            new ThinDay(7, 0, 1),
            new SkillGap(0, Enumerable.Range(7, 7).ToList()),
        });
        Assert.Equal(new[]
        {
            "最長の連勤: 一郎さん 7日（12/7〜12/13）。全員の中央値は 1日",
            "D の回数の差: 一郎さん 7回・二郎さん 0回（担当できる人の中で）",
            "勤務の人数が少ない日: 12/14(月) 0人（日ごとの中央値 1人）",
            "スキルグループ「ベテラン」が誰も勤務していない日: 12/14・12/15・12/16・12/17・12/18 ほか（7日）",
        }, lines);
    }

    [Fact]
    public void OutOfRangeFindingsAreDropped() =>
        Assert.Empty(OversightText.Lines(St(), new Finding[] { new FewWeekendsOff(5, 0, 2), new ShiftSpread(9, 0, 3, 1, 0), new SkillGap(3, new List<int> { 1 }) }));
}
