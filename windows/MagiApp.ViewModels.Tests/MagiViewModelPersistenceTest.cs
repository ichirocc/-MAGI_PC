using MagiApp.ViewModels.Tests.TestSupport;
using MagiApp.ViewModels.Work;
using MagiEngine.Model;
using MagiEngine.V6;

namespace MagiApp.ViewModels.Tests;

/// <summary>
/// [フェーズ9 ピース7] <c>MagiViewModel.kt</c> の永続化/入出力サブシステム（自動保存・元に戻す/
/// やり直すの公開入口・読込/復元・構造検証・違反チェックの再計算・実行中ガード・返事・JSON書き出し）
/// の検証。Kotlin原本には専用テストが無い（<c>UiStateTest</c>/<c>MagiViewModelTest</c>/
/// <c>MagiViewModelDiagnosticsTest</c> と同じ経緯、各クラスKDoc参照）。
///
/// <c>Undo</c>/<c>Redo</c>/<c>RunBlockedByInFlight</c>/<c>LoadAsync</c>（<c>fromRestore=false</c>）は
/// <see cref="MagiViewModel.OptimizeInFlight"/> 経由で <see cref="OptimizationRepository"/> の
/// プロセス共有 static 状態を読むため、<see cref="MagiViewModelTest"/> と同じ直列コレクションに属する。
///
/// ファイルI/Oを伴うテストは <see cref="FreshTempDir"/> でテストごとに隔離した一時ディレクトリを
/// <see cref="MagiViewModel.DataDir"/> へ注入する（既定の <c>LocalApplicationData</c> は触らない）。
/// </summary>
[Collection("OptimizationRepositoryState")]
public class MagiViewModelPersistenceTest : IDisposable
{
    private readonly List<string> _dirs = new();

    public MagiViewModelPersistenceTest()
    {
        OptimizationRepository.SetRunning(false);
        OptimizationRepository.Clear();
    }

    public void Dispose()
    {
        foreach (var dir in _dirs)
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best-effort cleanup */ }
        }
    }

    private string FreshTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "magi-vm-persist-test-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        return dir;
    }

    private MagiViewModel NewVm() => new() { DataDir = FreshTempDir() };

    // ===================================================================
    // Validate（構造検証・static）
    // ===================================================================

    [Fact]
    public void ValidateReturnsNullForAWellFormedState()
    {
        Assert.Null(MagiViewModel.Validate(MinimalState.Build()));
    }

    [Fact]
    public void ValidateRejectsEmptyStaff()
    {
        var st = MinimalState.Build(staffList: new List<Staff>());
        Assert.Equal("staff が空です", MagiViewModel.Validate(st));
    }

    [Fact]
    public void ValidateRejectsEmptySchedule()
    {
        var st = MinimalState.Build(schedule: new List<IReadOnlyList<int>>());
        Assert.Equal("schedule が空です", MagiViewModel.Validate(st));
    }

    [Fact]
    public void ValidateRejectsEmptyShifts()
    {
        var st = MinimalState.Build(shifts: new List<Shift>());
        Assert.Equal("shifts が空です", MagiViewModel.Validate(st));
    }

    [Fact]
    public void ValidateRejectsEmptyGroups()
    {
        var st = MinimalState.Build(groups: new List<Group>());
        Assert.Equal("groups が空です", MagiViewModel.Validate(st));
    }

    [Fact]
    public void ValidateRejectsScheduleRowCountMismatch()
    {
        // Default staffList has 2 people, but only 1 schedule row is supplied.
        var st = MinimalState.Build(
            schedule: new List<IReadOnlyList<int>> { Enumerable.Repeat(0, 7).ToList() });
        Assert.Equal("schedule の行数が staff 数と一致しません", MagiViewModel.Validate(st));
    }

    [Fact]
    public void ValidateRejectsGroupShiftRowCountShortage()
    {
        var st = MinimalState.Build(groupShift: new List<IReadOnlyList<int>>());
        Assert.Equal("groupShift の行数が groups より少ないです", MagiViewModel.Validate(st));
    }

    [Fact]
    public void ValidateRejectsGroupShiftRowWithNoCanDoShift()
    {
        var st = MinimalState.Build(groupShift: new List<IReadOnlyList<int>> { new List<int> { 0, 0 } });
        Assert.Equal("groupShift[0] に担当可能シフトがありません", MagiViewModel.Validate(st));
    }

    [Fact]
    public void ValidateRejectsGroupShiftAptRowTooShort()
    {
        var st = MinimalState.Build(
            groupShiftApt: new List<IReadOnlyList<string>> { new List<string> { "" } });
        Assert.Equal("groupShiftApt[0] の列数が shifts より少ないです", MagiViewModel.Validate(st));
    }

    [Fact]
    public void ValidateRejectsStaffGroupIdxOutOfRange()
    {
        var st = MinimalState.Build(
            staffList: new List<Staff> { new("職員A", 5) },
            schedule: new List<IReadOnlyList<int>> { Enumerable.Repeat(0, 7).ToList() });
        Assert.Equal("staff[0].groupIdx が範囲外です (5)", MagiViewModel.Validate(st));
    }

    [Fact]
    public void ValidateRejectsRaggedScheduleRows()
    {
        var st = MinimalState.Build(schedule: new List<IReadOnlyList<int>>
        {
            Enumerable.Repeat(0, 7).ToList(),
            Enumerable.Repeat(0, 5).ToList(),
        });
        Assert.Equal("schedule[1] の日数が不揃いです", MagiViewModel.Validate(st));
    }

    [Fact]
    public void ValidateRejectsOutOfRangeScheduleCell()
    {
        var row0 = Enumerable.Repeat(0, 7).ToList();
        row0[3] = 99; // shiftCount is 2 (default) — 99 is out of range
        var st = MinimalState.Build(schedule: new List<IReadOnlyList<int>>
        {
            row0,
            Enumerable.Repeat(0, 7).ToList(),
        });
        Assert.Equal("schedule[0][3] のシフト番号が範囲外です (99)", MagiViewModel.Validate(st));
    }

    [Fact]
    public void ValidateAllowsTheUnassignedSentinelMinusOne()
    {
        var row0 = Enumerable.Repeat(0, 7).ToList();
        row0[3] = -1; // sentinel for "not yet assigned" — must NOT be rejected
        var st = MinimalState.Build(schedule: new List<IReadOnlyList<int>>
        {
            row0,
            Enumerable.Repeat(0, 7).ToList(),
        });
        Assert.Null(MagiViewModel.Validate(st));
    }

    // ===================================================================
    // EnsureValidForRun
    // ===================================================================

    [Fact]
    public void EnsureValidForRunReturnsTrueAndLeavesUiUntouchedForAWellFormedState()
    {
        var vm = NewVm();
        var st = MinimalState.Build();

        Assert.True(vm.EnsureValidForRun(st, MinimalState.BuildSchedule(), "勤務表の作成"));
        Assert.Null(vm.Ui.Message);
        Assert.False(vm.Ui.MessageIsError);
    }

    [Fact]
    public void EnsureValidForRunReturnsFalseAndExplainsWhyForAMalformedSchedule()
    {
        var vm = NewVm();
        var st = MinimalState.Build();
        var badSchedule = new[] { new[] { 0, 0, 0 }, new[] { 0, 0, 0, 0, 0, 0, 0 } }; // row0 too short

        var ok = vm.EnsureValidForRun(st, badSchedule, "勤務表の作成");

        Assert.False(ok);
        Assert.True(vm.Ui.MessageIsError);
        Assert.False(vm.Ui.Running);
        // 検証の文は JSON の項目名を含むので画面には出さず、操作ログへ残す。
        Assert.StartsWith("勤務表の作成を始められません（データに矛盾があります）", vm.Ui.Message);
        Assert.DoesNotContain("日数が不揃い", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("勤務表の作成を中止（データの検証）") && l.Contains("日数が不揃い"));
    }

    // ===================================================================
    // RunBlockedByInFlight
    // ===================================================================

    [Fact]
    public void RunBlockedByInFlightReturnsFalseAndTouchesNothingWhenIdle()
    {
        var vm = NewVm();

        Assert.False(vm.RunBlockedByInFlight("勤務表をつくる"));
        Assert.Null(vm.Ui.Message);
        Assert.Empty(vm.Ui.OpLog);
    }

    [Fact]
    public void RunBlockedByInFlightReturnsTrueAndExplainsWhichJobIsBusy()
    {
        var vm = NewVm();
        vm.BeginBoardJob("勤務表をつくる");

        var blocked = vm.RunBlockedByInFlight("読み込み");

        Assert.True(blocked);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("勤務表をつくる", vm.Ui.Message);
        Assert.Contains("[W]", vm.Ui.OpLog[0]);
        Assert.Contains("読み込み", vm.Ui.OpLog[0]);
    }

    // ===================================================================
    // Notify / ClearMessage
    // ===================================================================

    [Fact]
    public void NotifyDefaultsToInfoLevelAndUpdatesTheMessage()
    {
        var vm = NewVm();

        vm.Notify("hello");

        Assert.Equal("hello", vm.Ui.Message);
        Assert.False(vm.Ui.MessageIsError);
        Assert.Contains("[I]", vm.Ui.OpLog[0]);
        Assert.Contains("hello", vm.Ui.OpLog[0]);
    }

    [Fact]
    public void NotifyWithWarningLevelMarksTheMessageAsAnError()
    {
        var vm = NewVm();

        vm.Notify("bad thing happened", "W");

        Assert.Equal("bad thing happened", vm.Ui.Message);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("[W]", vm.Ui.OpLog[0]);
    }

    [Fact]
    public void ClearMessageWithNoArgumentAlwaysClears()
    {
        var vm = NewVm();
        vm.Notify("bad", "W");

        vm.ClearMessage();

        Assert.Null(vm.Ui.Message);
        Assert.False(vm.Ui.MessageIsError);
    }

    [Fact]
    public void ClearMessageOnlyClearsWhenTheShownMessageStillMatchesCompareAndClear()
    {
        var vm = NewVm();
        vm.Notify("A");

        vm.ClearMessage("B"); // stale — a different message is being shown now (hypothetically)
        Assert.Equal("A", vm.Ui.Message); // untouched

        vm.ClearMessage("A"); // matches what's currently shown
        Assert.Null(vm.Ui.Message);
    }

    // ===================================================================
    // SaveNow（hydrated ガート・通知の遷移）
    // ===================================================================

    [Fact]
    public void ValidateRejectsAnUnparsableStartDate()
    {
        // [レビュー指摘 2026-09-04] 旧: 受理して Problem.Dow0 が黙って日曜（0）へ落ちていた。
        var bad = MinimalState.Build(startDate: "invalid");
        Assert.Contains("startDate", MagiViewModel.Validate(bad)!);
        Assert.Null(MagiViewModel.Validate(MinimalState.Build()));
    }

    [Fact]
    public void StaleAutosaveGenerationNeverOverwritesANewerOne()
    {
        // [レビュー指摘 2026-09-04] 古い世代の書き込みが新しい世代の後に完了しても、ファイルは新しい方のまま。
        var vm = NewVm();
        var path = Path.Combine(vm.DataDir, "magi_autosave.json");

        Assert.True(vm.WriteAutosaveIfLatest(2, "{\"gen\":2}"));
        Assert.Null(vm.WriteAutosaveIfLatest(1, "{\"gen\":1}"));   // 古い世代は捨てる
        Assert.Equal("{\"gen\":2}", File.ReadAllText(path));

        Assert.True(vm.WriteAutosaveIfLatest(2, "{\"gen\":2b}"));  // 同じ世代の再書き込みは許す
        Assert.True(vm.WriteAutosaveIfLatest(3, "{\"gen\":3}"));
        Assert.Equal("{\"gen\":3}", File.ReadAllText(path));
    }

    [Fact]
    public void SaveNowIsANoOpBeforeHydration()
    {
        var vm = NewVm();
        vm._state = MinimalState.Build();
        vm._currentSchedule = MinimalState.BuildSchedule();
        vm.Ui.StructureEdited = true;

        vm.SaveNow();

        Assert.False(File.Exists(Path.Combine(vm.DataDir, "magi_autosave.json")));
        Assert.Empty(vm.Ui.OpLog);
    }

    [Fact]
    public void SaveNowIsANoOpWhenThereIsNothingToExport()
    {
        var vm = NewVm();
        vm._hydrated = true; // hydrated, but no state/schedule loaded yet -> ExportJson() is null

        vm.SaveNow();

        Assert.False(File.Exists(Path.Combine(vm.DataDir, "magi_autosave.json")));
    }

    [Fact]
    public void SaveNowWritesTheCurrentDraftWhenHydratedAndLoaded()
    {
        var vm = NewVm();
        vm._hydrated = true;
        vm._state = MinimalState.Build();
        vm._currentSchedule = MinimalState.BuildSchedule();
        vm.Ui.StructureEdited = true; // -> ExportJson uses the full Serialize() branch

        vm.SaveNow();

        var path = Path.Combine(vm.DataDir, "magi_autosave.json");
        Assert.True(File.Exists(path));
        var roundTripped = StateJsonSerializer.Parse(File.ReadAllText(path));
        Assert.Equal(2, roundTripped.StaffCount);
    }

    /// <summary>
    /// [ReportAutoSave の遷移] 直前と結果が同じ(ok==true, 既定)なら黙ったまま。書込が失敗し始めた瞬間
    /// だけ警告を1回、復旧した瞬間だけ情報ログを1回——遷移のみを記録する設計を、rename の親ディレクトリを
    /// 通常ファイルで塞ぐ（<see cref="Directory.CreateDirectory"/> が失敗する）ことで実際の書込失敗を
    /// 起こして固定する。
    /// </summary>
    [Fact]
    public void SaveNowLogsOnlyOnTheFailureAndRecoveryTransitionsNotOnSteadyState()
    {
        var vm = NewVm();
        // 遅い書き込みの記録（「即時保存に…ms」）はディスクの込み具合で混じる＝数えない。
        List<string> Lines() => vm.Ui.OpLog.Where(l => !l.Contains("即時保存に")).ToList();
        vm._hydrated = true;
        vm._state = MinimalState.Build();
        vm._currentSchedule = MinimalState.BuildSchedule();
        vm.Ui.StructureEdited = true;

        // A regular FILE occupying the path where AutosaveFile's parent directory would need to be
        // created -> Directory.CreateDirectory throws inside WriteFileAtomically -> SaveNow's catch
        // sets ok=false.
        var blockerFile = Path.Combine(vm.DataDir, "blocker.txt");
        File.WriteAllText(blockerFile, "not a directory");
        vm.DataDir = blockerFile;

        vm.SaveNow(); // first failure -> transition true->false -> logs a warning
        Assert.Single(Lines());
        Assert.Contains("[W]", Lines()[0]);
        Assert.Contains("自動保存できませんでした", vm.Ui.Message);
        Assert.True(vm.Ui.MessageIsError);

        vm.SaveNow(); // still failing -> ok stays false -> no additional log line (steady state)
        Assert.Single(Lines());

        // Now point DataDir at a real, writable directory -> the next SaveNow succeeds -> recovery log.
        vm.DataDir = FreshTempDir();
        vm.SaveNow();

        Assert.Equal(2, Lines().Count);
        Assert.Contains("[I]", Lines()[0]);
        Assert.Contains("自動保存が復旧", Lines()[0]);

        vm.SaveNow(); // steady state again (ok stays true) -> no additional log line
        Assert.Equal(2, Lines().Count);
    }

    /// <summary>[3.701.0 F-2] 保存が成功から失敗に変わった瞬間にダイアログを 1 回、失敗が続く自動保存では出し直さず、
    /// 利用者のやり直しも失敗したら Again。書込の失敗は上と同じく親ディレクトリを通常ファイルで塞いで起こす。</summary>
    [Fact]
    public void SaveFailDialogOpensOnceOnFailureAndAgainOnFailedRetry()
    {
        var vm = NewVm();
        vm._hydrated = true;
        vm._state = MinimalState.Build();
        vm._currentSchedule = MinimalState.BuildSchedule();
        vm.Ui.StructureEdited = true;
        var good = vm.DataDir;
        var blockerFile = Path.Combine(vm.DataDir, "blocker.txt");
        File.WriteAllText(blockerFile, "not a directory");
        vm.DataDir = blockerFile;

        vm.SaveNow();
        Assert.Equal(SaveFailDialog.First, vm.Ui.SaveFailDialog);
        vm.DismissSaveFailDialog();
        vm.SaveNow();
        Assert.Null(vm.Ui.SaveFailDialog);
        vm.ShowSaveFailDialog();
        Assert.Equal(SaveFailDialog.First, vm.Ui.SaveFailDialog);
        vm.DismissSaveFailDialog();
        vm.RetrySave();
        Assert.Equal(SaveFailDialog.Again, vm.Ui.SaveFailDialog);

        vm.DataDir = good;
        vm.RetrySave();
        Assert.Null(vm.Ui.SaveFailDialog);
        Assert.Equal(SaveState.Saved, vm.Ui.SaveState);
        vm.ShowSaveFailDialog();
        Assert.Null(vm.Ui.SaveFailDialog);
    }

    // ===================================================================
    // Undo / Redo（公開の入口: 実行中ガード + AutoSave/RefreshCheck の起動）
    // ===================================================================

    [Fact]
    public void UndoIsANoOpWhenTheStackIsEmpty()
    {
        var vm = NewVm();
        vm._state = MinimalState.Build();
        vm._currentSchedule = MinimalState.BuildSchedule();

        vm.Undo();

        Assert.Null(vm.Ui.Message);
        Assert.Null(vm.LastRefreshCheckTask);
    }

    [Fact]
    public void UndoIsANoOpWhileAnotherJobIsInFlight()
    {
        var vm = NewVm();
        vm._state = MinimalState.Build();
        vm._currentSchedule = MinimalState.BuildSchedule();
        vm.PushUndo();
        vm.BeginBoardJob("勤務表をつくる");

        vm.Undo();

        Assert.Equal(1, vm.UndoStackCount); // untouched
        Assert.Null(vm.Ui.Message);
    }

    [Fact]
    public async Task UndoRestoresThePreviousSnapshotAndPushesTheCurrentStateToRedo()
    {
        var vm = NewVm();
        var stateA = MinimalState.Build(startDate: "2025-01-01");
        vm._state = stateA;
        vm._currentSchedule = MinimalState.BuildSchedule();
        vm.PushUndo(); // snapshot A pushed to the undo stack

        var stateB = MinimalState.Build(startDate: "2025-02-01");
        vm._state = stateB; // simulate an edit that moved on to state B

        vm.Undo();

        // Undo() reports its result as a notice without 「元に戻す」 (undoing the undo is Redo's job);
        // the RefreshCheck() it triggers no longer writes a start message, so the notice is not overwritten.
        Assert.Equal("1つ前に戻しました", vm.Ui.OpNotice!.Text);
        Assert.False(vm.Ui.OpNotice.Undoable);
        Assert.Same(stateA, vm._state); // back to A
        Assert.Equal(0, vm.UndoStackCount);
        Assert.Equal(1, vm.RedoStackCount); // B was pushed to redo
        Assert.False(vm.Ui.CanUndo);
        Assert.True(vm.Ui.CanRedo);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("元に戻す"));

        // Undo() also triggers RefreshCheck() — confirm it actually ran and completed cleanly,
        // and that its completion is what Ui.Message ends up showing.
        Assert.NotNull(vm.LastRefreshCheckTask);
        await vm.LastRefreshCheckTask!;
        Assert.Contains("調べました: 必須違反 ", vm.Ui.Message);
    }

    [Fact]
    public void RedoIsANoOpWhileAnotherJobIsInFlight()
    {
        var vm = NewVm();
        vm._state = MinimalState.Build();
        vm._currentSchedule = MinimalState.BuildSchedule();
        vm.PushUndo();
        vm.Undo(); // populates the redo stack
        vm.BeginBoardJob("勤務表をつくる");

        vm.Redo();

        Assert.Equal(1, vm.RedoStackCount); // untouched
    }

    [Fact]
    public async Task RedoRestoresTheNextSnapshotAndPushesTheCurrentStateBackToUndo()
    {
        var vm = NewVm();
        var stateA = MinimalState.Build(startDate: "2025-01-01");
        vm._state = stateA;
        vm._currentSchedule = MinimalState.BuildSchedule();
        vm.PushUndo();

        var stateB = MinimalState.Build(startDate: "2025-02-01");
        vm._state = stateB;
        vm.Undo(); // -> back to A, B now on redo stack
        await vm.LastRefreshCheckTask!;

        vm.Redo();

        // Same as Undo: the result is a notice without 「元に戻す」.
        Assert.Equal("やり直しました", vm.Ui.OpNotice!.Text);
        Assert.False(vm.Ui.OpNotice.Undoable);
        Assert.Same(stateB, vm._state); // forward to B again
        Assert.Equal(1, vm.UndoStackCount);
        Assert.Equal(0, vm.RedoStackCount);
        Assert.True(vm.Ui.CanUndo);
        Assert.False(vm.Ui.CanRedo);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("やり直し"));

        await vm.LastRefreshCheckTask!;
        Assert.Contains("調べました: 必須違反 ", vm.Ui.Message);
    }

    // ===================================================================
    // Load / InitBlankState / LoadAsync
    // ===================================================================

    [Fact]
    public async Task InitBlankStateProducesAValidMinimalLoadedState()
    {
        var vm = NewVm();

        vm.InitBlankState();
        Assert.NotNull(vm.LastLoadTask);
        await vm.LastLoadTask!;

        Assert.True(vm.Ui.Loaded);
        Assert.False(vm.Ui.MessageIsError);
        Assert.Equal(1, vm.Ui.Staff);
        // [3.646.0 U03] 新しいデータの対象月は来月（旧: 2026 年 1 月固定）。
        var next = new DateOnly(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(1);
        Assert.Equal(next.ToString("yyyy-MM-dd"), vm.Ui.StartDate);
        Assert.Equal(DateTime.DaysInMonth(next.Year, next.Month), vm.Ui.Days);
        Assert.Equal(1, vm.Ui.Shifts);
        Assert.Equal(1, vm.Ui.Groups);
        Assert.False(vm.Ui.HasResult);
        Assert.Contains("読込完了:", vm.Ui.Message);
    }

    /// <summary>[3.646.0 T01] 相談は前のデータの対象を指しているので、別のデータを読み込んだら消す（CSV の保存状態と同じ場所）。</summary>
    [Fact]
    public async Task LoadingAnotherDatasetClearsTheConsults()
    {
        var vm = NewVm();
        vm.AddConsult(new ConsultItem("x", "y", 0, 1, StaffName: "甲", Date: "2026-01-02"));
        Assert.Single(vm.Ui.Consults);

        vm.InitBlankState();
        await vm.LastLoadTask!;

        Assert.Empty(vm.Ui.Consults);
    }

    [Fact]
    public async Task LoadAsyncAppendsTheGivenNoteToTheCompletionMessage()
    {
        var vm = NewVm();
        var json = StateJsonSerializer.Serialize(MinimalState.Build(), MinimalState.BuildSchedule());

        vm.LoadAsync(json, note: "（推定: 2026年1月）");
        await vm.LastLoadTask!;

        Assert.EndsWith("（推定: 2026年1月）", vm.Ui.Message);
    }

    [Fact]
    public async Task LoadAsyncPersistsTheEndDateCorrectionIntoTheExportedJson()
    {
        // [自己見直し 2026-09-04] 旧: 補正は _state にだけ効き、_originalJson は生のファイルのままだった。
        //   StructureEdited=false の ExportJson はその生 JSON に schedule を差し込むだけなので、
        //   直後の自動保存も「データを保存」も補正前の endDate を書き戻していた（警告文の
        //   「保存し直すと次回から出ません」が成り立たない）。
        var vm = NewVm();
        var st = MinimalState.Build(startDate: "2025-12-01", endDate: "2025-12-31");  // schedule は7日ぶん
        var json = StateJsonSerializer.Serialize(st, MinimalState.BuildSchedule());
        Assert.Contains("2025-12-31", json);

        vm.LoadAsync(json);
        await vm.LastLoadTask!;

        var expected = Ws1Ops.NormalizeEndDate(st).EndDate;
        Assert.NotEqual("2025-12-31", expected);
        Assert.Equal(expected, vm._state!.EndDate);
        Assert.False(vm.Ui.StructureEdited);
        var exported = vm.ExportJson()!;
        Assert.Equal(expected, StateJsonSerializer.Parse(exported).EndDate);
        Assert.DoesNotContain("2025-12-31", exported);
    }

    [Fact]
    public async Task LoadAsyncMarksTheScheduleAsAResultWhenMarkResultIsTrue()
    {
        var vm = NewVm();
        var json = StateJsonSerializer.Serialize(MinimalState.Build(), MinimalState.BuildSchedule());

        vm.LoadAsync(json, markResult: true);
        await vm.LastLoadTask!;

        Assert.True(vm.Ui.HasResult);
    }

    [Fact]
    public async Task LoadAsyncStripsALeadingBomWithoutLoggingAMojibakeWarning()
    {
        var vm = NewVm();
        var json = StateJsonSerializer.Serialize(MinimalState.Build(), MinimalState.BuildSchedule());

        vm.LoadAsync((char)0xFEFF + json); // leading BOM, represented as a numeric cast (not a literal glyph)
        await vm.LastLoadTask!;

        Assert.True(vm.Ui.Loaded);
        Assert.DoesNotContain(vm.Ui.OpLog, l => l.Contains("文字化け"));
    }

    [Fact]
    public async Task LoadAsyncRejectsStructurallyInvalidDataAndLeavesThePriorStateInPlace()
    {
        var vm = NewVm();
        var goodJson = StateJsonSerializer.Serialize(MinimalState.Build(), MinimalState.BuildSchedule());
        vm.LoadAsync(goodJson);
        await vm.LastLoadTask!;
        Assert.True(vm.Ui.Loaded);
        var stateBeforeBadLoad = vm._state;

        var badState = MinimalState.Build(staffList: new List<Staff>());
        var badJson = StateJsonSerializer.Serialize(badState, badState.Schedule.ToIntArray2D());

        vm.LoadAsync(badJson);
        await vm.LastLoadTask!;

        Assert.Same(stateBeforeBadLoad, vm._state); // untouched by the rejected load
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("読み込めませんでした（", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("読込失敗:"));
    }

    /// <summary>[Android vm-3] 差し替えた後の診断が中止・失敗したら読込前へ戻す（旧: 「中止」「失敗」と出すのに新しいデータが残った）。
    /// 元に戻すの履歴も表示の成功まで消さない。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LoadAsyncRollsBackWhenTheDiagnosisStopsOrFailsAfterCommitting(bool cancel)
    {
        var vm = NewVm();
        vm.LoadAsync(StateJsonSerializer.Serialize(MinimalState.Build(), MinimalState.BuildSchedule()));
        await vm.LastLoadTask!;
        vm.PushUndo();
        var before = vm._state;
        var beforeSched = vm._currentSchedule;
        vm.Ui.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(UiState.Message) || vm.Ui.Message is not { } m || !m.StartsWith("読込完了", StringComparison.Ordinal)) return;
            if (cancel) throw new OperationCanceledException();
            throw new InvalidOperationException("late");
        };

        var other = MinimalState.Build(startDate: "2025-12-08", endDate: "2025-12-14");
        vm.LoadAsync(StateJsonSerializer.Serialize(other, MinimalState.BuildSchedule()));
        if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vm.LastLoadTask!);
        else await vm.LastLoadTask!;

        Assert.Same(before, vm._state);
        Assert.Same(beforeSched, vm._currentSchedule);
        Assert.Equal(1, vm.UndoStackCount);
        Assert.Contains(cancel ? "中止" : "読み込めませんでした", vm.Ui.Message);
    }

    /// <summary>[Android vm-4/vm-5] 別のデータを開いたら、前のデータの完了要約・ヒント・他の案・直し方と「前回と同じ設定」の記憶を捨てる。</summary>
    [Fact]
    public async Task LoadAsyncDropsThePreviousDataSummaryHintAlternativesAndFixState()
    {
        var vm = NewVm();
        vm.LoadAsync(StateJsonSerializer.Serialize(MinimalState.Build(), MinimalState.BuildSchedule()));
        await vm.LastLoadTask!;
        var st = vm._state!;
        var changed = MinimalState.BuildSchedule();
        changed[0][0] = 1;
        vm.Ui.RunSummary = ChangeSummary.Of(st, MinimalState.BuildSchedule(), changed, UnifiedViolationChecker.Check(st, changed));
        vm.Ui.CopilotHint = "前回と同じ設定での再実行です。";
        await vm.CaptureAlternatives(new[] { changed });
        vm.Ui.FixSearched = true;
        vm.Ui.FixFocusName = "職員1";
        vm._lastSettingsSig = "sig";
        vm._lastResultHard = 3;
        vm._lastTopHardFamily = "人員不足（必要人数）";

        vm.LoadAsync(StateJsonSerializer.Serialize(MinimalState.Build(), MinimalState.BuildSchedule()));
        await vm.LastLoadTask!;

        Assert.Null(vm.Ui.RunSummary);
        Assert.Null(vm.Ui.CopilotHint);
        Assert.Empty(vm.Ui.Alternatives);
        Assert.False(vm.Ui.FixSearched);
        Assert.Equal("", vm.Ui.FixFocusName);
        Assert.Null(vm._lastSettingsSig);
        Assert.Equal(-1L, vm._lastResultHard);
        Assert.Null(vm._lastTopHardFamily);
        vm.ApplyAlternative(0);   // 捨てた案は適用できない
        Assert.Null(vm.LastApplyAlternativeTask);
    }

    [Fact]
    public async Task LoadAsyncIsBlockedWhileAnotherJobIsInFlightUnlessFromRestore()
    {
        var vm = NewVm();
        var json = StateJsonSerializer.Serialize(MinimalState.Build(), MinimalState.BuildSchedule());
        vm.BeginBoardJob("勤務表をつくる");

        vm.LoadAsync(json); // fromRestore defaults to false -> blocked
        Assert.Null(vm.LastLoadTask);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("読み込み") && l.Contains("取り消しました"));

        vm.LoadAsync(json, fromRestore: true); // bypasses the in-flight gate
        Assert.NotNull(vm.LastLoadTask);
        await vm.LastLoadTask!;
        Assert.True(vm.Ui.Loaded);
    }

    // ===================================================================
    // RestorePreviousData
    // ===================================================================

    [Fact]
    public async Task RestorePreviousDataReportsWhenNoBackupExists()
    {
        var vm = NewVm();

        vm.RestorePreviousData();
        Assert.NotNull(vm.LastRestorePreviousDataTask);
        await vm.LastRestorePreviousDataTask!;

        Assert.Equal("開く前のデータに戻せません（退避したデータが見つかりません）。元のファイルは「データを開く」で開き直せます", vm.Ui.Message);
        Assert.False(vm.Ui.MessageIsError);
    }

    /// <summary>
    /// [判断設計監査 #3の由来] 「データを開く」直前の状態は1世代だけ退避され、RestorePreviousData で
    /// 往復できる。往復自体も退避を挟む（＝スワップ）ため、もう一度押すと元へ戻る。
    /// </summary>
    [Fact]
    public async Task RestorePreviousDataRoundTripsTheRetiredStateAsASwap()
    {
        var vm = NewVm();

        var stateA = MinimalState.Build(
            staffList: new List<Staff> { new("職員A", 0) },
            schedule: new List<IReadOnlyList<int>> { Enumerable.Repeat(0, 7).ToList() });
        var jsonA = StateJsonSerializer.Serialize(stateA, stateA.Schedule.ToIntArray2D());

        var stateB = MinimalState.Build(); // default shape: 2 staff
        var jsonB = StateJsonSerializer.Serialize(stateB, stateB.Schedule.ToIntArray2D());

        vm.LoadAsync(jsonA);
        await vm.LastLoadTask!;
        Assert.Equal(1, vm.Ui.Staff);
        Assert.False(vm.Ui.PrevBackupAvailable); // nothing retired yet on the very first load

        vm.LoadAsync(jsonB); // _state (A) is non-null now -> A gets retired before switching to B
        await vm.LastLoadTask!;
        Assert.Equal(2, vm.Ui.Staff);
        Assert.True(vm.Ui.PrevBackupAvailable);

        vm.RestorePreviousData();
        await vm.LastRestorePreviousDataTask!;
        await vm.LastLoadTask!; // RestorePreviousData fires a nested LoadAsync — await that too

        Assert.Equal(1, vm.Ui.Staff); // back to A
        Assert.True(vm.Ui.PrevBackupAvailable); // B was retired in turn -> still available (swap)
    }

    [Fact]
    public void RestorePreviousDataIsBlockedWhileAnotherJobIsInFlight()
    {
        var vm = NewVm();
        vm.BeginBoardJob("勤務表をつくる");

        vm.RestorePreviousData();

        Assert.Null(vm.LastRestorePreviousDataTask);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("実行中は、開く前のデータに戻せません", vm.Ui.Message);
    }

    // ===================================================================
    // RefreshCheck
    // ===================================================================

    [Fact]
    public void RefreshCheckIsANoOpWithNoLoadedState()
    {
        var vm = NewVm();

        vm.RefreshCheck();

        Assert.Null(vm.LastRefreshCheckTask);
    }

    [Fact]
    public async Task RefreshCheckComputesAndPublishesTheReport()
    {
        var vm = NewVm();
        vm._state = MinimalState.Build();
        vm._currentSchedule = MinimalState.BuildSchedule();

        vm.RefreshCheck();
        Assert.NotNull(vm.LastRefreshCheckTask);
        await vm.LastRefreshCheckTask!;

        Assert.Contains("調べました: 必須違反 ", vm.Ui.Message);
        Assert.False(vm.Ui.MessageIsError);
        Assert.Equal(2, vm.Ui.Schedule.Count);
    }

    /// <summary>調べ始めに文言を書かない（調べている間は Running が示す）＝直前の操作の結果を同じ一歩で上書きしない。</summary>
    [Fact]
    public async Task RefreshCheckWritesNoStartMessage()
    {
        var vm = NewVm();
        vm._state = MinimalState.Build();
        vm._currentSchedule = MinimalState.BuildSchedule();
        vm.Ui.Message = "直前の操作の結果";
        var messages = new System.Collections.Concurrent.ConcurrentQueue<string?>();
        vm.Ui.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(UiState.Message)) messages.Enqueue(vm.Ui.Message); };

        vm.RefreshCheck();
        await vm.LastRefreshCheckTask!;

        var only = Assert.Single(messages);   // 完了の 1 回だけ
        Assert.StartsWith("調べました: 必須違反 ", only);
    }

    /// <summary>[3.328.0の由来] 最適化ジョブが動いている間の違反チェックは、完了しても実行中表示を
    /// 戻さない——最適化中の設定編集で全ガードが素通しになる事故の再発防止。</summary>
    [Fact]
    public async Task RefreshCheckLeavesRunningTrueWhenAnotherJobIsStillInFlight()
    {
        var vm = NewVm();
        vm._state = MinimalState.Build();
        vm._currentSchedule = MinimalState.BuildSchedule();
        vm.BeginBoardJob("勤務表をつくる"); // left open — deliberately not ended

        vm.RefreshCheck();
        await vm.LastRefreshCheckTask!;

        Assert.True(vm.Ui.Running);
        Assert.Contains("調べました:", vm.Ui.Message);
    }

    /// <summary>[review #6の由来] 後から始まったチェックが古いチェックの完了を追い越しても、古い方の
    /// 結果でUIを上書きしない（seq番号による使い捨て判定）。</summary>
    [Fact]
    public void RefreshCheckDiscardsAStaleRunWhenASecondCallSupersedesTheFirst()
    {
        var vm = NewVm();
        vm._state = MinimalState.Build();
        vm._currentSchedule = MinimalState.BuildSchedule();
        var ui = new QueuedSyncContext();
        Task? firstTask = null, secondTask = null;

        ui.Run(() =>
        {
            vm.RefreshCheck();
            firstTask = vm.LastRefreshCheckTask;
            Assert.NotNull(firstTask);
            // The first check has finished computing and waits on the UI queue, so cancelling it is too late:
            // only the seq check can keep its result off the screen.
            ui.WaitForPosted();

            vm.RefreshCheck(); // supersedes — cancels the first CTS and bumps the seq counter
            secondTask = vm.LastRefreshCheckTask;
            Assert.NotNull(secondTask);
            Assert.NotSame(firstTask, secondTask);

            ui.RunUntil(Task.WhenAll(firstTask!, secondTask!));
        });

        Assert.True(firstTask!.IsCompletedSuccessfully); // dropped without publishing
        Assert.True(secondTask!.IsCompletedSuccessfully);
        Assert.Single(vm.Ui.OpLog, l => l.Contains("違反チェック 必須="));
        Assert.Contains("調べました", vm.Ui.Message);
    }

    // ===================================================================
    // ExportJson
    // ===================================================================

    [Fact]
    public void ExportJsonReturnsNullWithNothingLoaded()
    {
        var vm = NewVm();
        Assert.Null(vm.ExportJson());
    }

    [Fact]
    public void ExportJsonUsesTheFullSerializeBranchWhenStructureWasEdited()
    {
        var vm = NewVm();
        vm._state = MinimalState.Build();
        vm._currentSchedule = MinimalState.BuildSchedule();
        vm.Ui.StructureEdited = true;

        var json = vm.ExportJson();

        Assert.NotNull(json);
        var st = StateJsonSerializer.Parse(json!);
        Assert.Equal(2, st.StaffCount);
    }

    [Fact]
    public async Task ExportJsonUsesTheScheduleOnlyOverwriteBranchRightAfterALoad()
    {
        var vm = NewVm();
        var json = StateJsonSerializer.Serialize(MinimalState.Build(), MinimalState.BuildSchedule());
        vm.LoadAsync(json);
        await vm.LastLoadTask!;
        // A freshly-completed load resets both edited flags -> ExportWithSchedule branch.
        Assert.False(vm.Ui.StructureEdited);
        Assert.False(vm.Ui.ConstraintsEdited);

        var exported = vm.ExportJson();

        Assert.NotNull(exported);
        var st = StateJsonSerializer.Parse(exported!);
        Assert.Equal(2, st.StaffCount);
    }

    [Fact]
    public async Task ExportJsonUsesTheConstraintsOnlyEditBranchWhenOnlyConstraintsWereEdited()
    {
        var vm = NewVm();
        var json = StateJsonSerializer.Serialize(MinimalState.Build(), MinimalState.BuildSchedule());
        vm.LoadAsync(json);
        await vm.LastLoadTask!;
        vm.Ui.ConstraintsEdited = true; // StructureEdited stays false

        var exported = vm.ExportJson();

        Assert.NotNull(exported);
        var st = StateJsonSerializer.Parse(exported!);
        Assert.Equal(2, st.StaffCount);
    }

    [Fact]
    public void ExportJsonReturnsNullWhenConstraintsEditedButThereIsNoOriginalJsonToPatch()
    {
        var vm = NewVm();
        vm._state = MinimalState.Build(); // set directly, bypassing Load -> _originalJson stays null
        vm._currentSchedule = MinimalState.BuildSchedule();
        vm.Ui.ConstraintsEdited = true;
        vm.Ui.StructureEdited = false;

        Assert.Null(vm.ExportJson());
    }

    // ===================================================================
    // RestoreOnStartup（<c>MagiViewModel.Restore.cs</c>）
    //
    // [2026-09-01] クラッシュ復旧機構（実行中マーカー・RunFiles ベースの背景スナップショット・
    // 起動時の「中断されました」検知）はユーザー明示判断で全撤去した（詳細は
    // MagiViewModel.Restore.cs のクラスKDoc参照）。ここでは撤去後も残る2つの通常運用UXだけを
    // 検証する: ①自動保存からの起動時復元 ②開く前データの退避有無フラグ(PrevBackupAvailable)。
    // ===================================================================

    [Fact]
    public async Task RestoreOnStartupRestoresTheAutosaveWhenNoStateIsLoadedYet()
    {
        var vm = NewVm();
        var json = StateJsonSerializer.Serialize(MinimalState.Build(), MinimalState.BuildSchedule());
        File.WriteAllText(Path.Combine(vm.DataDir, "magi_autosave.json"), json);

        _ = vm.RestoreOnStartup();
        await vm.LastRestoreOnStartupTask!;
        await vm.LastLoadTask!;

        Assert.True(vm.Ui.Loaded);
        Assert.Equal(2, vm.Ui.Staff);
        // [3.694.0] 読込行に期間・指紋・取得元（起動時の復元）。
        Assert.Matches("読込 2名/7日/2シフト ・ 期間=2025-12-01〜2025-12-07（7日） ・ 状態指紋=[0-9a-f]{16} ・ 盤面指紋=[0-9a-f]{16} ・ 取得元=起動時の復元$",
            Assert.Single(vm.Ui.OpLog, l => l.Contains("読込 ")));
    }

    [Fact]
    public async Task LoadByTheUserSaysSoInTheLoadLine()
    {
        var vm = NewVm();
        var json = StateJsonSerializer.Serialize(MinimalState.Build(), MinimalState.BuildSchedule());

        vm.LoadAsync(json);
        await vm.LastLoadTask!;

        Assert.EndsWith(" ・ 取得元=利用者の読込", Assert.Single(vm.Ui.OpLog, l => l.Contains("読込 2名/7日/2シフト ・ 期間=")));
    }

    [Fact]
    public async Task RestoreOnStartupSetsPrevBackupAvailableWhenARetiredBackupExists()
    {
        var vm = NewVm();
        File.WriteAllText(Path.Combine(vm.DataDir, "magi_prev_before_open.json"), "{}");

        _ = vm.RestoreOnStartup();
        await vm.LastRestoreOnStartupTask!;

        Assert.True(vm.Ui.PrevBackupAvailable);
    }

    [Fact]
    public async Task RestoreOnStartupDoesNothingAndHydratesWhenNothingIsPresent()
    {
        var vm = NewVm();

        _ = vm.RestoreOnStartup();
        await vm.LastRestoreOnStartupTask!;

        Assert.False(vm.Ui.Loaded);
        Assert.False(vm.Ui.PrevBackupAvailable);
        Assert.True(vm._hydrated); // 復元が終わったので自動保存を解禁してよい
    }

    [Fact]
    public async Task RestoreOnStartupDoesNotOverwriteStateAlreadyPresent()
    {
        var vm = NewVm();
        vm._state = MinimalState.Build();
        var json = StateJsonSerializer.Serialize(MinimalState.Build(startDate: "2025-12-08", endDate: "2025-12-14"), MinimalState.BuildSchedule());
        File.WriteAllText(Path.Combine(vm.DataDir, "magi_autosave.json"), json);

        _ = vm.RestoreOnStartup();
        await vm.LastRestoreOnStartupTask!;

        Assert.Null(vm.LastLoadTask); // 既に state があるので自動保存からの復元は起きない
        Assert.True(vm._hydrated);
    }

    [Fact]
    public async Task RestoreOnStartupRemovesStrayTempFilesLeftByAnInterruptedAtomicWrite()
    {
        var vm = NewVm();
        var strayA = Path.Combine(vm.DataDir, "magi_autosave.json.t1.tmp");
        var strayB = Path.Combine(vm.DataDir, "magi_prev_before_open.json.t2.tmp");
        File.WriteAllText(strayA, "半端に書きかけの中身");
        File.WriteAllText(strayB, "同上");

        _ = vm.RestoreOnStartup();
        await vm.LastRestoreOnStartupTask!;

        Assert.False(File.Exists(strayA));
        Assert.False(File.Exists(strayB));
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("迷子の一時ファイルを2件片付けました"));
    }

    [Fact]
    public async Task RestoreOnStartupIsSilentWhenNoStrayTempFileExists()
    {
        var vm = NewVm();

        _ = vm.RestoreOnStartup();
        await vm.LastRestoreOnStartupTask!;

        Assert.DoesNotContain(vm.Ui.OpLog, l => l.Contains("迷子の一時ファイル"));
    }

    // [Android 外部レビュー P1] 構造・制約を編集せずに手動固定だけ付け外ししても、保存に今の固定が載る。
    private async Task<MagiViewModel> LoadedVm(IReadOnlyList<ManualPin>? pins = null)
    {
        var vm = NewVm();
        var st = MinimalState.Build() with { ManualPins = pins };
        vm.LoadAsync(StateJsonSerializer.Serialize(st, MinimalState.BuildSchedule()));
        await vm.LastLoadTask!;
        Assert.False(vm.Ui.StructureEdited);
        Assert.False(vm.Ui.ConstraintsEdited);
        return vm;
    }

    [Fact]
    public async Task AddedPinSurvivesScheduleOnlySave()
    {
        var vm = await LoadedVm();
        vm.TogglePin(0, 2);
        var back = StateJsonSerializer.Parse(vm.ExportJson()!);
        Assert.Equal(new[] { new ManualPin(0, 2, 0) }, back.ManualPins);
    }

    [Fact]
    public async Task RemovedPinIsGoneAfterScheduleOnlySave()
    {
        var vm = await LoadedVm(new[] { new ManualPin(0, 2, 0), new ManualPin(1, 3, 0) });
        vm.TogglePin(0, 2);
        Assert.Equal(new[] { new ManualPin(1, 3, 0) }, StateJsonSerializer.Parse(vm.ExportJson()!).ManualPins);
        vm.TogglePin(1, 3);
        Assert.Empty(StateJsonSerializer.Parse(vm.ExportJson()!).ManualPins ?? Array.Empty<ManualPin>());
    }

    [Fact]
    public async Task PinnedCellEditFollowsIntoScheduleOnlySave()
    {
        var vm = await LoadedVm(new[] { new ManualPin(0, 2, 0) });
        vm.SetCell(0, 2, 1);
        var back = StateJsonSerializer.Parse(vm.ExportJson()!);
        Assert.Equal(new[] { new ManualPin(0, 2, 1) }, back.ManualPins);
        Assert.Equal(1, back.Schedule[0][2]);
    }

    [Fact]
    public async Task PinSurvivesConstraintsEditedSave()
    {
        var vm = await LoadedVm();
        vm.TogglePin(1, 0);
        vm.Ui.ConstraintsEdited = true;
        Assert.Equal(new[] { new ManualPin(1, 0, 0) }, StateJsonSerializer.Parse(vm.ExportJson()!).ManualPins);
    }
}
