using MagiEngine.Model;
using MagiEngine.Tests.TestSupport;
using MagiEngine.V6;
using static MagiEngine.V6.OversightCheck;
using Range = MagiEngine.Model.Range;

namespace MagiEngine.Tests.V6;

/// <summary>人が見落としやすい点（<see cref="OversightCheck"/>、Android 3.727.149）: 中央値から外れた人・日だけを返す。有給など人数の無いシフトは休みに数える。</summary>
public class OversightCheckTest
{
    private const int T = 14;
    // 0: D を 7 連勤のあと休み／1: D と休を交互／2: 2 日だけ D／3: 全部「有」（勤務に数えない）
    private static readonly int[][] Sched =
    {
        Enumerable.Range(0, T).Select(j => j < 7 ? 1 : 0).ToArray(),
        Enumerable.Range(0, T).Select(j => j % 2 == 0 ? 1 : 0).ToArray(),
        Enumerable.Range(0, T).Select(j => j == 3 || j == 10 ? 1 : 0).ToArray(),
        Enumerable.Repeat(2, T).ToArray(),
    };

    private static MagiState State(int[][] sched, bool skill) => new(
        StartDate: "2026-12-07", EndDate: "2026-12-20",   // 12/7 は月曜＝土日は 5・6・12・13 日目
        Shifts: new List<Shift> { new("休み", "休", "", "", ShiftRole.Rest), new("日勤", "D", "1", ""), new("有給", "有", "", "") },
        Groups: new List<Group> { new("G", "G") },
        StaffList: new List<Staff> { new("一郎", 0, skill ? 0 : -1), new("二郎", 0), new("三郎", 0), new("四郎", 0) },
        Use2Patterns: false,
        GroupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 1 } },
        GroupShiftApt: new List<IReadOnlyList<string>> { new List<string> { "", "", "" } },
        Schedule: sched.Select(r => (IReadOnlyList<int>)r.ToList()).ToList(),
        Wishes: new Dictionary<string, int>(), StaffRange: new Dictionary<string, Range>(),
        NeedDay1: new Dictionary<string, string>(), NeedDay2: new Dictionary<string, string>(),
        Cons1: new List<C1Row>(), Cons2: new List<C2Row>(), Cons3: new List<C3Row>(),
        Cons3n: new List<C3Row>(), Cons3m: new List<C3Row>(), Cons3mn: new List<C3Row>(),
        Cons41: new List<C41Row>(), Cons42: new List<C42Row>(),
        SkillGroups: skill ? new List<Group> { new("ベテラン", "V") } : new List<Group>(),
        Cons41s: new List<C41Row>(), Cons42s: new List<C42Row>(),
        ShiftColors: new Dictionary<string, string>(), Extras: MinimalState.NoExtras);

    [Fact]
    public void OutliersAgainstTheMedianAreReported()
    {
        Assert.Equal(new Finding[]
        {
            new LongRun(0, 7, 0, 1),
            new ShiftSpread(1, 0, 7, 3, 0),
            new ScatteredOff(1, 6, 0),
            new ThinDay(7, 0, 1),
            new SkillGap(0, Enumerable.Range(7, 7).ToList()),
        }, Find(State(Sched, true), Sched));
    }

    [Fact]
    public void EvenSchedulesReportNothing()
    {
        var even = Enumerable.Range(0, 4).Select(i => Enumerable.Range(0, T).Select(j => (i + j) % 2 == 0 ? 1 : 0).ToArray()).ToArray();
        // 交互なので連勤・回数・1 日だけの休み・人数はそろう。土日の休みも 2 日ずつ
        Assert.Empty(Find(State(even, false), even));
    }
}
