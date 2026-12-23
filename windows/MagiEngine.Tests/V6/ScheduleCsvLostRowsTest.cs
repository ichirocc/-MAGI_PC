using MagiEngine.Model;
using MagiEngine.Tests.TestSupport;
using MagiEngine.V6;
using Xunit;

namespace MagiEngine.Tests.V6;

/// <summary>勤務表CSVの取り込みで捨てる行と列（今のデータにいない人・途中の空行の後ろ・期間の外）を、黙って捨てずに数える（Kotlin <c>ScheduleCsvLostRowsTest</c>、Android 3.727.171）。</summary>
public class ScheduleCsvLostRowsTest
{
    private static readonly MagiState St = MinimalState.Build(
        startDate: "2026-07-01", endDate: "2026-07-03",
        shifts: new List<Shift> { new("日勤", "日", "0", ""), new("夜勤", "夜", "0", ""), new("休み", "休", "0", "") },
        groups: new List<Group> { new("A", "A") },
        staffList: new List<Staff> { new("山田", 0), new("鈴木", 0), new("佐藤", 0) },
        groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 1 } },
        schedule: new List<IReadOnlyList<int>> { new List<int> { 0, 0, 0 }, new List<int> { 2, 2, 2 }, new List<int> { 1, 1, 1 } });

    private static int[][] Base() => new[] { new[] { 0, 0, 0 }, new[] { 2, 2, 2 }, new[] { 1, 1, 1 } };
    private static ScheduleRunResult Parse(string csv) => ScheduleCsvBridge.Parse(csv, St, Base());

    [Fact]
    public void RowOfSomeoneNotInTheDataIsNamed()
    {
        var r = Parse("山田,休,休,休\n水木 花子,日,夜,休\n鈴木,日,日,日\n佐藤,休,日,日\n");
        Assert.Equal(3, r.Matched);
        Assert.Equal(new[] { "水木 花子" }, r.UnlistedNames);
        Assert.Equal(0, r.BlankRow);
    }

    [Fact]
    public void WeekdayCountAndMemoRowsAreNotTakenForStaff()
    {
        var r = Parse("曜日,水,木,金\n山田,休,休,休\n日勤の人数,1,2,1\n※ 希望は太字,,,\n");
        Assert.Equal(1, r.Matched);
        Assert.Empty(r.UnlistedNames);
    }

    [Fact]
    public void RowsBehindABlankLineAreCountedAndTheTallyIsNot()
    {
        var r = Parse("山田,休,休,休\n,,,\n鈴木,日,日,日\n佐藤,夜,夜,夜\n\n集計,日,夜,休\n鈴木,3,0,0\n");
        Assert.Equal(1, r.Matched);
        Assert.Equal(2, r.BlankRow);
        Assert.Equal(2, r.StaffAfterBlank);
        foreach (var i in new[] { 1, 2 }) Assert.Equal(Base()[i], r.Schedule[i]);   // 空行の後ろは取り込まない
        // このアプリが書き出した CSV（空行＋集計）と、全員の行のあとに続く表は数えない
        Assert.Equal(0, Parse(ScheduleCsvBridge.Build(St, Base())).StaffAfterBlank);
        Assert.Equal(0, Parse("山田,休,休,休\n鈴木,日,日,日\n佐藤,夜,夜,夜\n\n山田,0,0,3\n").StaffAfterBlank);
    }

    [Fact]
    public void CellsBehindTheLastDayAreCounted()
    {
        var r = Parse("山田,休,休,休,日,夜\n鈴木,日,日,日,,3\n");
        Assert.Equal(2, r.CellsBeyondPeriod);
        Assert.Equal(new[] { 2, 2, 2 }, r.Schedule[0]);
    }

    /// <summary>空欄は今の値のまま。記号が空のシフトを持つデータでも、空欄をそのシフトにしない。</summary>
    [Fact]
    public void ABlankCellNeverBecomesTheShiftWithoutASymbol()
    {
        var st = St with { Shifts = St.Shifts.Append(new Shift("名無し", "", "0", "")).ToList(), GroupShift = new List<IReadOnlyList<int>> { new List<int> { 1, 1, 1, 1 } } };
        var r = ScheduleCsvBridge.Parse("山田,休,,日\n", st, Base());
        Assert.Equal(new[] { 2, 0, 0 }, r.Schedule[0]);
    }
}
