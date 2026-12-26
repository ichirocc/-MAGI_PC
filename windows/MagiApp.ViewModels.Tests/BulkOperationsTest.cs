using MagiApp.ViewModels.Tests.TestSupport;
using MagiApp.ViewModels.Work;
using MagiEngine.Model;
using Range = MagiEngine.Model.Range;

namespace MagiApp.ViewModels.Tests;

/// <summary>まとめて行う操作（追加・並べ替え・希望・拡張希望・グループの上下限・シフトの色の CSV）。Android にあって Windows に無かったもの。</summary>
[Collection("OptimizationRepositoryState")]
public class BulkOperationsTest
{
    public BulkOperationsTest()
    {
        OptimizationRepository.SetRunning(false);
        OptimizationRepository.Clear();
    }

    private static MagiViewModel Vm(MagiState? st = null) => new() { _state = st ?? MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

    [Fact]
    public void AddStaffBulkAppendsEveryNonBlankNameInOneUndoStep()
    {
        var vm = Vm();
        var before = vm._state!;

        vm.Ws1AddStaffBulk(new[] { " 職員C ", "", "職員D" }, 0);

        Assert.Equal(new[] { "職員A", "職員B", "職員C", "職員D" }, vm._state!.StaffList.Select(s => s.Name));
        Assert.Equal(4, vm._currentSchedule!.Length);
        vm.Undo();
        Assert.Equal(before.StaffList, vm._state!.StaffList);
    }

    [Fact]
    public void AddShiftsBulkSkipsExistingAndRepeatedSymbolsAndSaysSo()
    {
        var vm = Vm();
        var n = vm._state!.Shifts.Count;

        vm.Ws1AddShiftsBulk(new[] { "B", "A", "B", "C" });

        Assert.Equal(new[] { "B", "C" }, vm._state!.Shifts.Skip(n).Select(s => s.Kigou));
        Assert.Equal("B", vm._state!.Shifts[n].Name);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("シフト一括追加: 2件"));
    }

    [Fact]
    public void AddShiftsBulkChangesNothingWhenEverySymbolExists()
    {
        var vm = Vm();
        var st = vm._state;
        vm.Ws1AddShiftsBulk(new[] { "A" });
        Assert.Same(st, vm._state);
        Assert.Contains("記号「A」はすでにあるため追加しませんでした", vm.Ui.Message);
    }

    [Fact]
    public void MoveStaffToCarriesTheRowAndTheWishes()
    {
        var st = MinimalState.Build(wishes: new Dictionary<string, int> { ["0,0"] = 1 });
        var vm = Vm(st);
        var rowA = vm._currentSchedule![0].ToArray();

        vm.Ws1MoveStaffTo(0, 1);

        Assert.Equal(new[] { "職員B", "職員A" }, vm._state!.StaffList.Select(s => s.Name));
        Assert.Equal(rowA, vm._currentSchedule![1]);
        Assert.Equal(1, vm._state!.Wishes["1,0"]);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("職員の並び替え: 職員A を1→2番目へ"));
    }

    [Theory]
    [InlineData(1, 1, 3, 3)]
    [InlineData(2, 1, 3, 1)]
    [InlineData(3, 1, 3, 2)]
    [InlineData(1, 3, 1, 2)]
    [InlineData(0, 1, 3, 0)]
    public void IndexAfterMoveFollowsTheSameItem(int index, int from, int to, int want) =>
        Assert.Equal(want, CellSheetLogic.IndexAfterMove(index, from, to));

    [Fact]
    public void BulkLinesSplitsOnEitherLineBreak() =>
        Assert.Equal(new[] { "休", "Dﾃ", "A4" }, CellSheetLogic.BulkLines("休\r Dﾃ \r\n\nA4\r"));

    [Fact]
    public void ClearGroupRangeSectionClearsEveryShiftOfThatGroupButKeepsIndividualValues()
    {
        var st = MinimalState.Build(
            groups: new List<Group> { new("G0", "G0"), new("G1", "G1") },
            staffList: new List<Staff> { new("職員1", 0), new("職員2", 0), new("職員3", 0), new("職員4", 1) },
            staffRange: new Dictionary<string, Range>
            {
                ["0,0"] = new("8", "9"), ["1,0"] = new("8", "9"), ["0,1"] = new("2", "4"), ["1,1"] = new("2", "4"),
                ["2,1"] = new("9", "9"), ["3,1"] = new("2", "4"),
            });
        var vm = new MagiViewModel { _state = st };

        vm.ClearGroupRangeSection(0);

        Assert.Equal(new[] { "2,1", "3,1" }, vm._state!.StaffRange.Keys.OrderBy(x => x));
        Assert.Contains("グループ上下限をまとめて解除しました（2件・4名ぶん", vm.Ui.OpNotice!.Text);
    }

    [Fact]
    public void RemoveExtWishDaysTakesOutOnlyThoseDaysAndDropsEmptyEntries()
    {
        var st = MinimalState.Build();
        var d = Enumerable.Range(0, 3).Select(j => DateOnly.Parse(st.StartDate).AddDays(j).ToString("yyyy-MM-dd")).ToArray();
        st = st with
        {
            ExtWishes = new List<ExtWish>
            {
                new(0, new[] { d[0], d[1] }, new[] { "A" }), new(0, new[] { d[1] }, new[] { "休" }), new(1, new[] { d[1] }, new[] { "A" }),
            },
        };
        var vm = new MagiViewModel { _state = st };

        vm.RemoveExtWishDays(0, new[] { 1 });

        Assert.Equal(2, vm._state!.ExtWishes!.Count);
        Assert.Equal(new[] { d[0] }, vm._state.ExtWishes[0].Days);
        Assert.Equal(1, vm._state.ExtWishes[1].Staff);
        var now = vm._state;
        vm.RemoveExtWishDays(0, new[] { 2 });
        Assert.Same(now, vm._state);
    }

    // ----- 希望の一括操作の対象と文 -----

    [Fact]
    public void TargetDaysPicksTheWeekdayOrTheWholePeriod()
    {
        // 2026-10-01 は木曜。月曜は 5・12・19・26 日。
        Assert.Equal(new[] { 4, 11, 18, 25 }, WishBulk.TargetDays("2026-10-01", 31, new[] { 0 }));
        Assert.Equal(new[] { 2, 4, 9, 11 }, WishBulk.TargetDays("2026-10-01", 14, new[] { 0, 5 }));
        Assert.Equal(31, WishBulk.TargetDays("2026-10-01", 31, null).Count);
    }

    [Fact]
    public void ClearCountCountsTheChosenDaysAndEverythingForAllStaffWholePeriod()
    {
        var wishes = new Dictionary<string, int> { ["0,4"] = 1, ["1,4"] = 1, ["1,5"] = 1, ["1,40"] = 1 };
        Assert.Equal(2, WishBulk.ClearCount(wishes, null, new[] { 4 }, false));
        Assert.Equal(1, WishBulk.ClearCount(wishes, new[] { 0 }, new[] { 4, 5 }, false));
        Assert.Equal(4, WishBulk.ClearCount(wishes, null, WishBulk.TargetDays("2026-10-01", 31, null), true));
    }

    [Fact]
    public void WishBulkTextsNameTheTarget()
    {
        Assert.Equal("対象 8名 × 2日 = 16件（10/5・10/12）（担当外 2名は対象外）。既存の希望は上書きします。元に戻すで取り消せます。",
            WishBulk.TargetLine("2026-10-01", false, 8, 2, new[] { 4, 11 }, false));
        Assert.Equal("対象 1名 × 2日 = 2マス（10/1〜10/2）。既存の割当は上書きします。元に戻すで取り消せます。",
            WishBulk.TargetLine("2026-10-01", true, 1, 0, new[] { 0, 1 }, true));
        Assert.StartsWith("全職員・選んだ曜日 2日（10/5・10/12）の希望を消します。", WishBulk.ClearConfirmText("2026-10-01", "全職員", new[] { 4, 11 }, false, true));
        Assert.StartsWith("登録済みの希望をすべて消します。", WishBulk.ClearConfirmText("2026-10-01", "全職員", new[] { 0, 1 }, true, true));
        Assert.StartsWith("職員Aさん・期間全体（10/1〜10/2）の希望を消します。", WishBulk.ClearConfirmText("2026-10-01", "職員Aさん", new[] { 0, 1 }, true, false));
    }

    /// <summary>2 名以上を選んだとき: 担当できる人だけに入れ、元に戻すは 1 段。消すのは選んだ人だけ。</summary>
    [Fact]
    public void WishesForSeveralStaffAreOneUndoStep()
    {
        var vm = Vm();
        vm.SetWishesForDays(new[] { 0, 1 }, new[] { 2, 3 }, 1);
        Assert.Equal(1, vm.UndoStackCount);
        var n = vm._state!.Wishes.Count(kv => kv.Value == 1 && (kv.Key.EndsWith(",2") || kv.Key.EndsWith(",3")));
        Assert.Equal(4, n);
        vm.ClearWishesForDays(new[] { 1 }, new[] { 2, 3 });
        Assert.True(vm._state.Wishes.ContainsKey("0,2"));
        Assert.False(vm._state.Wishes.ContainsKey("1,2"));
    }

    // ----- シフトの色の CSV -----

    [Fact]
    public async Task ImportShiftColorsCsvAppliesListedSymbolsAndReportsTheRest()
    {
        var vm = Vm();
        vm.ImportShiftColorsCsv("記号,色\nA,#123456\n無い,#123456\n休,red\n");
        await vm.LastApplyStructureWithMessageTask!;

        Assert.Equal("#123456", vm._state!.ShiftColors["A"]);
        Assert.False(vm._state!.ShiftColors.ContainsKey("休"));
        Assert.Contains("シフト色を取込: 1件を反映", vm.Ui.Message);
        Assert.Contains("未知の記号 「無い」1件／不正な色 「休」1件", vm.Ui.Message);
        Assert.Equal("記号,色\nA,#123456", vm.ExportShiftColorsCsv()!.Replace("\r\n", "\n").Trim());
    }

    [Fact]
    public void ImportShiftColorsCsvChangesNothingWhenNoRowIsUsable()
    {
        var vm = Vm();
        var st = vm._state;
        vm.ImportShiftColorsCsv("記号,色\n無い,#123456\n");
        Assert.Same(st, vm._state);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("反映0件", vm.Ui.Message);
    }
}
