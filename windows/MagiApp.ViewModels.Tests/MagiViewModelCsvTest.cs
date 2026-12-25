using System.Text.Json;
using MagiApp.ViewModels.Tests.TestSupport;
using MagiApp.ViewModels.Work;
using MagiEngine.Model;
using MagiEngine.V6;
// MagiEngine.Model.Range vs System.Range — same alias as MinimalState.cs, for the same reason.
using Range = MagiEngine.Model.Range;

namespace MagiApp.ViewModels.Tests;

/// <summary>
/// [フェーズ9 ピース10] <c>MagiViewModel.Csv.cs</c>（出力クラスタ・取込クラスタ・ファイルI/O通知
/// ヘルパー）の検証。Kotlin原本には専用テストが無い（他ピースと同じ経緯）。
///
/// このピースの入口は3種の非同期経路にまたがる:
///  - <see cref="MagiViewModel.LastLoadTask"/> 経由（<c>ImportCsvSmart</c>/<c>ImportRosterAs</c>
///    のロースター/フラットロースター成功時）。<c>LoadAsyncCoreAsync</c> は成功時に自前で
///    <c>LogOp("I", "読込 …")</c> を追記するため、呼出元が先に積んだ操作ログ行は完了後
///    <c>OpLog[0]</c> ではなく後方へ押し出される——このピースの経路では**全件検索**でアサートする
///    （<see cref="MagiViewModelWs1Test"/> 等の <c>RefreshCheck()</c> 経由と同じ理由・同じ回避策）。
///  - <see cref="MagiViewModel.LastImportCsvTask"/> 経由（<c>ImportCsv</c>）。
///  - <see cref="MagiViewModel.LastApplyStructureWithMessageTask"/> 経由（<c>ImportStaffCsv</c>/
///    <c>ImportWishesCsv</c>/<c>ImportConstraintsCsv</c>）。<c>ApplyStructureWithMessageCoreAsync</c>
///    はどの分岐でも <c>LogOp</c> を呼ばないため、呼出元が先に積んだ行は完了後も <c>OpLog[0]</c> の
///    ままで安全にアサートできる。
///
/// 編集ガードはすべて <see cref="MagiViewModel.OptimizeInFlight"/> 経由で
/// <see cref="OptimizationRepository.Running"/> を読むため、他ピースと同じ直列コレクションに属する。
/// ファイルI/Oは伴わない（<c>_hydrated</c> が既定 false のため <c>AutoSave()</c> は常に無害な no-op）
/// ので <c>DataDir</c> は不要。
/// </summary>
[Collection("OptimizationRepositoryState")]
public class MagiViewModelCsvTest
{
    public MagiViewModelCsvTest()
    {
        OptimizationRepository.SetRunning(false);
        OptimizationRepository.Clear();
    }

    // ===================================================================
    // フィクスチャ
    // ===================================================================

    /// <summary>
    /// <c>MagiEngine.Tests/V6/RosterCsvImportTest.Sample</c>（private のためプロジェクトを跨いで
    /// 参照できず複製）。柳(古泉/山本)・桐(上條)の2ユニット・3日・凡例4シフト(A4,Aｱ,B4,休)。
    /// asWishes=true で希望7件（"0,0"=Aｱ・"0,2"=休・"1,0"=A4・"2,0"=B4・"2,2"=Aｱ、"0,1"は希望なし）。
    /// </summary>
    private static readonly string RosterSample = string.Join("\n", new[]
    {
        "令和8年,,,7,月",
        "ユニット名：,,柳,,1,2,3",
        "№,,氏 名,,水,木,金",
        "1,リーダー,古泉 健一,予定,Aｱ,,休",
        "2,,山本 昌幸,予定,A4,休,",
        "3,,,予定,,,",
        ",,,,,,",
        "ユニット名：,,桐,,1,2,3",
        "№,,氏 名,,水,木,金",
        "1,主任,上條 洋平,予定,B4,休,Aｱ",
        ",,,,,,",
        ",記号,時刻,休憩時間,水,木,金",
        ",A4,6:00～15:00,1h,1,0,1",
        ",Aｱ,7:30～16:30,1h,2,0,1",
        ",B4,8:30～17:30,1h,1,0,0",
        ",休,定休,,1,2,1",
    });

    /// <summary>凡例ブロックを持たないロースター（「ユニット名」は含む＝Detect=true）。
    /// <c>RosterCsvImport.Parse</c> は解析に成功するが、休シフトを補うだけで凡例が無いぶん
    /// ShiftCount==1 になる（全公休化の兆候）。</summary>
    private const string RosterNoLegend = "令和8年,,,7,月\nユニット名：,,柳,,1\n№,,氏 名,,水\n1,,職員A,予定,A4\n";

    /// <summary>ユニット列形式の最小フィクスチャ。氏名列(idx3)の右から3日分（1,2,3）。
    /// 病棟A所属2名、記号=休(先頭固定)+A(本表セルから収集)。</summary>
    private const string FlatRosterSample =
        "ユニット,No,役職,氏名,1,2,3\n病棟A,1,,職員X,A,休,A\n病棟A,2,,職員Y,休,A,休\n";

    /// <summary>ユニット列形式と判定はされる（「ユニット」+「氏名」を含む）が、氏名列の右が
    /// 連番(1,2,3…)でないため <c>FlatRosterCsvImport.Parse</c> は解析不能(t=0)で null を返す。</summary>
    private const string FlatRosterUnparseable = "ユニット,No,役職,氏名,X\n病棟A,1,,職員A,休\n";

    /// <summary>
    /// <see cref="CsvUtil.CsvBody"/> の「先頭セルがヘッダ文言と一致する行はまるごと除去する」性質を
    /// 使い、①本文が0行(=Parseがnullを返す) ②生テキストに「ユニット名」を含む(=RosterCsvImport.Detect
    /// がtrueになる)、の両方を同時に満たす1行CSV。<see cref="MagiViewModel.ComponentImportMismatchHint"/>
    /// の「勤務表全体CSVの取り違え」分岐を、氏名/種別どちらのヘッダでも共通して発火させられる。
    /// </summary>
    private static string HeaderStripMismatch(string headerFirstCell) => $"{headerFirstCell},ユニット名,x\n";

    // ===================================================================
    // EnvironmentLine
    // ===================================================================

    [Fact]
    public void EnvironmentLineIncludesInjectedFieldsCoreCountAndNativeInfo()
    {
        var vm = new MagiViewModel
        {
            AppVersionInfo = "9.9.9 (1)",
            DeviceInfo = "TestBox",
            OsInfo = "TestOS 1.0",
        };
        vm.Ui.Workers = 6;

        var line = vm.EnvironmentLine();

        Assert.Contains("9.9.9 (1)", line);
        Assert.Contains("TestBox", line);
        Assert.Contains("TestOS 1.0", line);
        Assert.Contains("並列ワーカー設定=6", line);
        Assert.Contains("非使用（フルマネージドC#実装）", line);
    }

    // ===================================================================
    // ExportCsv / ExportStaffCsv / ExportWishesCsv / ExportConstraintsCsv
    // ===================================================================

    [Fact]
    public void ExportsReturnNullWithoutState()
    {
        var vm = new MagiViewModel();
        Assert.Null(vm.ExportCsv());
        Assert.Null(vm.ExportStaffCsv());
        Assert.Null(vm.ExportWishesCsv());
        Assert.Null(vm.ExportConstraintsCsv());
    }

    [Fact]
    public void ExportCsvReturnsNullWithoutSchedule()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        Assert.Null(vm.ExportCsv());
    }

    [Fact]
    public void ExportsProduceExpectedHeadersWithState()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        var sched = vm.ExportCsv();
        Assert.NotNull(sched);
        Assert.Contains("スタッフ", sched);
        Assert.Contains("日付", sched);
        Assert.Contains("職員A", sched);

        var staff = vm.ExportStaffCsv();
        Assert.NotNull(staff);
        Assert.Contains("氏名", staff);
        Assert.Contains("グループ", staff);
        Assert.Contains("スキル", staff);

        var wishes = vm.ExportWishesCsv();
        Assert.NotNull(wishes);
        Assert.Contains("氏名", wishes);
        Assert.Contains("希望シフト", wishes);

        var cons = vm.ExportConstraintsCsv();
        Assert.NotNull(cons);
        Assert.Contains("種別", cons);
    }

    // ===================================================================
    // ExportLogs / ExportLogsJson
    // ===================================================================

    [Fact]
    public void ExportLogsReturnsNullWhenNothingToExport()
    {
        var vm = new MagiViewModel();
        Assert.Null(vm.ExportLogs());
    }

    [Fact]
    public void ExportLogsIncludesEnvironmentAndOpLogEntry()
    {
        var vm = new MagiViewModel();
        vm.Notify("ひとつめの操作");

        var text = vm.ExportLogs();

        Assert.NotNull(text);
        Assert.Contains("MAGI ログ (Native)", text);
        Assert.Contains(vm.EnvironmentLine(), text);
        Assert.Contains("操作ログ（新しい順 1件）", text);
        Assert.Contains("ひとつめの操作", text);
        // 実行外(Run=0)の操作なので "#N " の帰属プレフィクスは付かない。
        Assert.DoesNotContain("実行#", text);
    }

    [Fact]
    public void ExportLogsMarksMultipleRunsWithSpanAndNote()
    {
        var vm = new MagiViewModel();

        var t1 = vm.BeginBoardJob("計算その1", engineRun: true);
        vm.Notify("1回目の実行中に記録");
        vm.EndBoardJob(t1);

        var t2 = vm.BeginBoardJob("計算その2", engineRun: true);
        vm.Notify("2回目の実行中に記録");
        vm.EndBoardJob(t2);

        var text = vm.ExportLogs();

        Assert.NotNull(text);
        Assert.Contains("実行#1〜#2", text);
        Assert.Contains("操作ログ（新しい順 2件・実行#1〜#2）", text);
        Assert.Contains("#1 1回目の実行中に記録", text);
        Assert.Contains("#2 2回目の実行中に記録", text);
        // 実行が2回以上あるので、診断ログがどちらの実行のものかを明示する注記が付く。
        Assert.Contains("※操作ログは複数回の実行を含みます", text);
    }

    // ===== [3.694.0] 期間・指紋の行、見出し直後の注記、捨て件数 =====

    [Fact]
    public void ExportLogsAddsThePeriodLineAndTheNoteWithoutTouchingTheHeading()
    {
        var st = MinimalState.Build();
        var vm = new MagiViewModel { _state = st, _currentSchedule = MinimalState.BuildSchedule() };
        vm.Notify("ひとつめの操作");

        var text = vm.ExportLogs()!;
        var lines = text.Split('\n');

        var stateIdx = Array.FindIndex(lines, l => l.StartsWith("状態: ", StringComparison.Ordinal));
        Assert.True(stateIdx >= 0);
        Assert.Matches("^期間=2025-12-01〜2025-12-07（7日） ・ 状態指紋=[0-9a-f]{16} ・ 盤面指紋=[0-9a-f]{16}$", lines[stateIdx + 1]);
        Assert.All(st.StaffList, s => Assert.DoesNotContain(s.Name, lines[stateIdx + 1]));
        var headIdx = Array.FindIndex(lines, l => l == "==== 操作ログ（新しい順 1件）====");
        Assert.True(headIdx >= 0);
        Assert.StartsWith("※この記録は ", lines[headIdx + 1]);
        Assert.EndsWith(" からの分です。上限1000件を超えて捨てた古い操作は 0 件です。", lines[headIdx + 1]);
        Assert.DoesNotContain("実行#", text);
    }

    [Fact]
    public void ExportLogsSaysNoPeriodWhenNothingIsLoaded()
    {
        var vm = new MagiViewModel();
        vm.Notify("ひとつめの操作");
        var lines = vm.ExportLogs()!.Split('\n');
        var stateIdx = Array.FindIndex(lines, l => l.StartsWith("状態: ", StringComparison.Ordinal));
        Assert.Equal("期間=なし", lines[stateIdx + 1]);
    }

    [Fact]
    public void OpLogRingCountsWhatItDropsAndTheExportNoteShowsIt()
    {
        var vm = new MagiViewModel();
        for (var i = 0; i < OpLogText.OpLogCap + 1; i++) vm.Notify($"操作 {i}");

        Assert.Equal(OpLogText.OpLogCap, vm.Ui.OpLog.Count);
        Assert.Equal(1, vm.OpLogDropped);
        Assert.Contains("上限1000件を超えて捨てた古い操作は 1 件です。", vm.ExportLogs()!);
        var root = JsonDocument.Parse(vm.ExportLogsJson()!).RootElement;
        Assert.Equal(1, root.GetProperty("opLogDropped").GetInt32());
        Assert.True(root.GetProperty("opLogStartedAt").GetInt64() > 0);
    }

    [Fact]
    public void ExportLogsJsonCarriesThePeriodAndFingerprints()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.Notify("JSON の期間");
        var root = JsonDocument.Parse(vm.ExportLogsJson()!).RootElement;
        Assert.Equal("2025-12-01", root.GetProperty("startDate").GetString());
        Assert.Equal("2025-12-07", root.GetProperty("endDate").GetString());
        Assert.Matches("^[0-9a-f]{16}$", root.GetProperty("stateFingerprint").GetString());
        Assert.Matches("^[0-9a-f]{16}$", root.GetProperty("boardFingerprint").GetString());
        Assert.Equal(0, root.GetProperty("opLogDropped").GetInt32());
    }

    [Fact]
    public void ExportLogsJsonReturnsNullWhenNothingToExport()
    {
        var vm = new MagiViewModel();
        Assert.Null(vm.ExportLogsJson());
    }

    [Fact]
    public void ExportLogsJsonIncludesExpectedFields()
    {
        var vm = new MagiViewModel();
        vm.Notify("JSON書き出し確認用の操作");

        var json = vm.ExportLogsJson();
        Assert.NotNull(json);
        var doc = JsonDocument.Parse(json!);
        var root = doc.RootElement;

        Assert.True(root.TryGetProperty("environment", out var env));
        Assert.Equal(vm.EnvironmentLine(), env.GetString());
        Assert.True(root.TryGetProperty("opLog", out var opLog));
        Assert.Equal(1, opLog.GetArrayLength());
        Assert.Contains("JSON書き出し確認用の操作", opLog[0].GetString());
        Assert.True(root.TryGetProperty("diagRun", out var diagRun));
        Assert.Equal(0, diagRun.GetInt32()); // 実行外
        Assert.True(root.TryGetProperty("runsInOpLog", out var runs));
        Assert.Equal(0, runs.GetArrayLength()); // Run>0の実行が無い
        Assert.True(root.TryGetProperty("satisfactionMeaning", out _));
        Assert.True(root.TryGetProperty("breakdown", out _));
        // 実行時診断（lastRunDiagLog）はエンジン実行を経ていないため付かない。
        Assert.False(root.TryGetProperty("lastRunDiagLog", out _));
    }

    // ===================================================================
    // ImportCsvSmart
    // ===================================================================

    [Fact]
    public async Task ImportCsvSmartLoadsRosterTemplate()
    {
        var vm = new MagiViewModel();

        vm.ImportCsvSmart(RosterSample);
        Assert.NotNull(vm.LastLoadTask);
        await vm.LastLoadTask!;

        Assert.NotNull(vm._state);
        Assert.Equal(3, vm._state!.StaffCount);
        Assert.Equal(3, vm._state.DayCount);
        Assert.Equal(4, vm._state.ShiftCount);
        Assert.Equal(2, vm._state.GroupCount);
        Assert.False(vm.Ui.Running);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("勤務表CSVを新規取込") && l.Contains("3名"));
        Assert.Contains("期間の開始を「2026-07-01」として", vm.Ui.Message);
        Assert.Contains("条件タブの「月次条件」で直せます", vm.Ui.Message);   // WinUI の月次条件は「対象期間」と月の移動ボタン（Android の『対象の月』は無い）
    }

    [Fact]
    public void ImportCsvSmartRejectsRosterWithoutLegend()
    {
        var vm = new MagiViewModel();

        vm.ImportCsvSmart(RosterNoLegend);

        Assert.Null(vm._state); // Load は呼ばれない
        Assert.Null(vm.LastLoadTask);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("凡例", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("凡例なし"));
    }

    [Fact]
    public async Task ImportCsvSmartLoadsFlatRoster()
    {
        var vm = new MagiViewModel();

        vm.ImportCsvSmart(FlatRosterSample);
        Assert.NotNull(vm.LastLoadTask);
        await vm.LastLoadTask!;

        Assert.NotNull(vm._state);
        Assert.Equal(2, vm._state!.StaffCount);
        Assert.Equal(3, vm._state.DayCount);
        Assert.Equal(2, vm._state.ShiftCount); // 休(先頭)+A
        Assert.Equal(1, vm._state.GroupCount);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("ユニット列形式") && l.Contains("2名"));
        Assert.Contains("推定", vm.Ui.Message + string.Join("", vm.Ui.OpLog)); // 期間は推定である旨がどこかに出る
    }

    [Fact]
    public void ImportCsvSmartRejectsUnparseableFlatRoster()
    {
        var vm = new MagiViewModel();

        vm.ImportCsvSmart(FlatRosterUnparseable);

        Assert.Null(vm._state);
        Assert.Null(vm.LastLoadTask);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("ユニット列の形式として読めません", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("解析不能"));
    }

    [Fact]
    public void ImportCsvSmartGivesGuidanceWithNoStateAndUnrecognizedFormat()
    {
        var vm = new MagiViewModel();

        vm.ImportCsvSmart("foo,bar\nbaz,qux\n");

        Assert.Null(vm._state);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("データを開く", vm.Ui.Message);
    }

    [Fact]
    public async Task ImportCsvSmartDelegatesToImportCsvWhenStateExists()
    {
        var st = MinimalState.Build();
        var sched = MinimalState.BuildSchedule();
        var vm = new MagiViewModel { _state = st, _currentSchedule = sched };
        var csvText = ScheduleCsvBridge.Build(st, sched);

        vm.ImportCsvSmart(csvText);

        Assert.NotNull(vm.LastImportCsvTask);
        await vm.LastImportCsvTask!;
        Assert.NotNull(vm.Ui.CsvImportPrompt);   // [Android 3.727.1] 反映の前に確認
        vm.ConfirmCsvImport();
        await vm.LastImportCsvTask!;
        Assert.Contains("CSV取込完了", vm.Ui.Message);
    }

    // ===================================================================
    // ImportRosterAs
    // ===================================================================

    [Fact]
    public async Task ImportRosterAsScheduleLoadsGridDirectly()
    {
        var vm = new MagiViewModel();

        vm.ImportRosterAs(RosterSample, asWishes: false);
        Assert.NotNull(vm.LastLoadTask);
        await vm.LastLoadTask!;

        Assert.NotNull(vm._state);
        Assert.Equal(3, vm._state!.StaffCount);
        Assert.Empty(vm._state.Wishes);
        var k = vm._state.Shifts.Select((sh, idx) => (sh.Kigou, idx)).ToDictionary(x => x.Kigou, x => x.idx);
        Assert.Equal(k["Aｱ"], vm._state.Schedule[0][0]);
        Assert.Equal(k["A4"], vm._state.Schedule[1][0]);
        Assert.Equal(k["B4"], vm._state.Schedule[2][0]);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("勤務表として新規取込"));
    }

    [Fact]
    public async Task ImportRosterAsWishesFillsWishesAndSeedsScheduleFromThem()
    {
        var vm = new MagiViewModel();

        vm.ImportRosterAs(RosterSample, asWishes: true);
        Assert.NotNull(vm.LastLoadTask);
        await vm.LastLoadTask!;

        Assert.NotNull(vm._state);
        var st = vm._state!;
        var k = st.Shifts.Select((sh, idx) => (sh.Kigou, idx)).ToDictionary(x => x.Kigou, x => x.idx);
        var rest = k["休"];

        // RosterCsvImport.Parse(asWishes:true) 自体は勤務表を全公休で返す（Wishes に7件を登録）が、
        // Load() → LoadAsyncCoreAsync() は Problem.InitialAssignment() を通す。これは希望が
        // 担当可能な限り勤務表へ重ねる（HF143相当、Problem.cs:536）ため、読込後の _state.Schedule は
        // 「希望のある日=その希望シフト・無い日=元の全公休のまま」になる。希望自体が「休」の日は
        // 見た目上は変化しない。
        Assert.Equal(7, st.Wishes.Count);
        Assert.Equal(k["Aｱ"], st.Wishes["0,0"]);
        Assert.False(st.Wishes.ContainsKey("0,1"));
        Assert.Equal(rest, st.Wishes["0,2"]);
        Assert.Equal(k["A4"], st.Wishes["1,0"]);
        Assert.Equal(k["B4"], st.Wishes["2,0"]);
        Assert.Equal(k["Aｱ"], st.Wishes["2,2"]);

        Assert.Equal(k["Aｱ"], st.Schedule[0][0]);
        Assert.Equal(rest, st.Schedule[0][1]);   // 希望なし→元の全公休のまま
        Assert.Equal(rest, st.Schedule[0][2]);   // 希望が「休」
        Assert.Equal(k["A4"], st.Schedule[1][0]);
        Assert.Equal(rest, st.Schedule[1][1]);   // 希望が「休」
        Assert.Equal(rest, st.Schedule[1][2]);   // 希望なし→元の全公休のまま
        Assert.Equal(k["B4"], st.Schedule[2][0]);
        Assert.Equal(rest, st.Schedule[2][1]);   // 希望が「休」
        Assert.Equal(k["Aｱ"], st.Schedule[2][2]);

        Assert.Contains(vm.Ui.OpLog, l => l.Contains("希望シフトとして新規取込") && l.Contains("希望7件"));
    }

    /// <summary>[Android 3.475.0] 凡例に無い記号は休で入るので、件数と記号を完了の文と操作ログで言う。</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SymbolsMissingFromTheLegendAreNamed(bool? asWishes)
    {
        var vm = new MagiViewModel();
        var text = RosterSample.Replace("予定,A4,休,", "予定,早,休,早");

        if (asWishes is { } w) vm.ImportRosterAs(text, w); else vm.ImportCsvSmart(text);
        await vm.LastLoadTask!;

        Assert.Contains("｜⚠ 凡例に無い記号 2セル（早(2)）は休として取り込みました", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("凡例に無い記号 2セル: 早(2)（休として取り込みました）"));
    }

    /// <summary>[Android 3.475.0] 引用符の閉じ忘れは、どの取り込みでもそれを理由として言う（合っている氏名や記号を直させない）。</summary>
    [Fact]
    public void AnUnclosedQuoteIsNamedAsTheReason()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        foreach (var import in new Action[]
        {
            () => vm.ImportStaffCsv("\"職員A,A,\n職員B,A,\n"),
            () => vm.ImportWishesCsv("\"職員A,1,休\n職員B,2,休\n"),
            () => vm.ImportConstraintsCsv("\"連勤,5,休,14\n"),
            () => vm.ImportRosterAs(RosterSample.Replace("ユニット名：,,桐", "\"ユニット名：,,桐"), asWishes: false),
        })
        {
            vm.Ui.Message = "";
            import();
            Assert.True(vm.Ui.MessageIsError);
            Assert.Contains("引用符（\"）が閉じていない行があります。", vm.Ui.Message);
        }
    }

    [Fact]
    public void ImportRosterAsFailsForUnparseableText()
    {
        var vm = new MagiViewModel();

        vm.ImportRosterAs("not,a,roster\ncsv,at,all\n", asWishes: false);

        Assert.Null(vm._state);
        Assert.Null(vm.LastLoadTask);
        Assert.True(vm.Ui.MessageIsError);
    }

    [Fact]
    public void ImportRosterAsFailsWhenNoLegend()
    {
        var vm = new MagiViewModel();

        vm.ImportRosterAs(RosterNoLegend, asWishes: false);

        Assert.Null(vm._state);
        Assert.Null(vm.LastLoadTask);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("凡例", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("凡例なし"));
    }

    // ===================================================================
    // ImportCsv（既存データへ勤務表だけ重ねる従来の取込）
    // ===================================================================

    [Fact]
    public void ImportCsvNoOpWithoutStateOrSchedule()
    {
        var vm = new MagiViewModel();
        vm.ImportCsv("スタッフ \\ 日付,1\n職員A,A\n");
        Assert.Null(vm.LastImportCsvTask);
    }

    [Fact]
    public async Task ImportCsvFullMatchUpdatesScheduleAndPushesReport()
    {
        var st = MinimalState.Build();
        var sched = MinimalState.BuildSchedule();
        var vm = new MagiViewModel { _state = st, _currentSchedule = sched };
        var csvText = ScheduleCsvBridge.Build(st, sched);

        vm.ImportCsv(csvText);
        await vm.LastImportCsvTask!;
        vm.ConfirmCsvImport();   // [Android 3.727.1] 反映の前の確認で「取り込む」
        Assert.NotNull(vm.LastImportCsvTask);
        await vm.LastImportCsvTask!;

        Assert.False(vm.Ui.Running);
        Assert.False(vm.Ui.MessageIsError);
        Assert.True(vm.Ui.HasResult);
        Assert.Contains("CSV取込完了", vm.Ui.Message);
        Assert.Contains("2名を更新", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("CSV取込 完了 2名一致"));
    }

    /// <summary>[Android 3.727.1] 勤務表 CSV は反映の前に件数と注意を確認する。取り込まない／確認のあとに盤面が変わったら当てない。</summary>
    [Fact]
    public async Task ImportCsvAsksBeforeApplyingAndStaleConfirmDoesNothing()
    {
        var st = MinimalState.Build();
        var sched = MinimalState.BuildSchedule();
        var vm = new MagiViewModel { _state = st, _currentSchedule = sched };
        var edited = MinimalState.BuildSchedule();
        edited[0][0] = 1;
        vm.ImportCsv(ScheduleCsvBridge.Build(st, edited));
        await vm.LastImportCsvTask!;
        Assert.Equal(new[] { "2/2名の勤務を取り込みます（変わるセル 1）", "必須違反：0 → 0" }, vm.Ui.CsvImportPrompt);
        Assert.Same(sched, vm._currentSchedule);
        Assert.False(vm.Ui.Running);
        vm.CancelCsvImport();
        Assert.Null(vm.Ui.CsvImportPrompt);
        Assert.Equal(0, vm._currentSchedule![0][0]);
        vm.ImportCsv(ScheduleCsvBridge.Build(st, edited));
        await vm.LastImportCsvTask!;
        vm.SetCell(1, 1, 1);   // 確認のあとの編集
        vm.ConfirmCsvImport();
        Assert.Equal(0, vm._currentSchedule![0][0]);
        Assert.Equal(CsvPartialImport.Stale, vm.Ui.Message);
    }

    /// <summary>[Android 3.592.0 の C# 移植漏れ] 取り込んで差し替えた後の診断が中止・失敗したら取込前へ戻し、PushUndo の段も外す。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ImportCsvRollsBackWhenTheDiagnosisStopsOrFailsAfterCommitting(bool cancel)
    {
        var st = MinimalState.Build();
        var sched = MinimalState.BuildSchedule();
        var vm = new MagiViewModel { _state = st, _currentSchedule = sched };
        var edited = MinimalState.BuildSchedule();
        edited[0][0] = 1;
        vm.Ui.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(UiState.Message) || vm.Ui.Message is not { } m || !m.StartsWith("CSV取込完了", StringComparison.Ordinal)) return;
            if (cancel) throw new OperationCanceledException();
            throw new InvalidOperationException("late");
        };

        vm.ImportCsv(ScheduleCsvBridge.Build(st, edited));
        await vm.LastImportCsvTask!;
        vm.ConfirmCsvImport();   // [Android 3.727.1] 反映の前の確認で「取り込む」
        if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vm.LastImportCsvTask!);
        else await vm.LastImportCsvTask!;

        Assert.Same(st, vm._state);
        Assert.Same(sched, vm._currentSchedule);
        Assert.Equal(0, vm._currentSchedule![0][0]);
        Assert.Equal(0, vm.UndoStackCount);
        Assert.Contains(cancel ? "中止" : "取り込めませんでした", vm.Ui.Message);
    }

    /// <summary>[Android 3.727.168・171] 取り込みを取り消したら、段を積んだときに消えたやり直しの段と、画面の表示（つくった勤務表の旗・要約・直し方・代行の記録・置き換え前の控えのカード）も戻す。</summary>
    [Fact]
    public async Task ImportCsvRollbackAlsoRestoresTheRedoStepsAndTheScreen()
    {
        var st = MinimalState.Build();
        var vm = new MagiViewModel { _state = st, _currentSchedule = MinimalState.BuildSchedule() };
        vm.Ui.CheckRev = 1; vm.Ui.DraftConfirm = "確認";
        vm.GenerateSmartInitial(confirmed: true);   // 置き換え前の勤務表を覚える
        await vm.LastGenerateSmartInitialTask!;
        vm.SetCell(0, 0, 1 - vm._currentSchedule![0][0]);
        vm.Undo();
        await (vm.LastRefreshCheckTask ?? Task.CompletedTask);
        Assert.True(vm.Ui.CanRedo);
        var undo = vm.UndoStackCount;
        var record = new AgentRecord(new[] { "手1" }, 2, 1, "2件", "1件", "当てられる手が尽きた");
        vm.Ui.HasResult = true; vm.Ui.EngineRan = true; vm.Ui.RunDelta = "差"; vm.Ui.FixSearched = true;
        vm.Ui.AgentRecord = record; vm.Ui.PreDraftNotice = "置き換え前のほうが良い";
        var board = vm._currentSchedule!.Copy2D();
        var edited = board.Copy2D();
        edited[1][1] = 1 - edited[1][1];
        vm.Ui.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UiState.Message) && vm.Ui.Message is { } m && m.StartsWith("CSV取込完了", StringComparison.Ordinal)) throw new InvalidOperationException("late");
        };

        vm.ImportCsv(ScheduleCsvBridge.Build(st, edited));
        await vm.LastImportCsvTask!;
        Assert.Same(record, vm.Ui.AgentRecord);   // 確認を待つ間も盤面は変わっていない
        vm.ConfirmCsvImport();
        await vm.LastImportCsvTask!;

        Assert.Equal(board, vm._currentSchedule);
        Assert.Equal(undo, vm.UndoStackCount);
        Assert.True(vm.Ui.CanRedo);
        Assert.True(vm.Ui.HasResult); Assert.True(vm.Ui.EngineRan); Assert.True(vm.Ui.FixSearched);
        Assert.Equal("差", vm.Ui.RunDelta);
        Assert.Same(record, vm.Ui.AgentRecord);
        Assert.Equal("置き換え前のほうが良い", vm.Ui.PreDraftNotice);
        vm.Redo();
        Assert.NotEqual(board[0][0], vm._currentSchedule![0][0]);   // 戻したやり直しの段が使える
    }

    /// <summary>[Android 3.727.171] 置き換え前の控えは、別の勤務表を入れ終えてから捨てる（取り込まない・一致なしでは残す）。</summary>
    [Fact]
    public async Task ThePreDraftCopyIsDroppedOnlyAfterTheImportIsApplied()
    {
        var st = MinimalState.Build();
        var original = MinimalState.BuildSchedule();
        original[0][0] = 1;
        var vm = new MagiViewModel { _state = st, _currentSchedule = original };
        vm.Ui.CheckRev = 1; vm.Ui.DraftConfirm = "確認";
        vm.GenerateSmartInitial(confirmed: true);
        await vm.LastGenerateSmartInitialTask!;
        vm.Ui.PreDraftNotice = "置き換え前のほうが良い";

        vm.ImportCsv("スタッフ \\ 日付,1日目\n誰でもない人,A\n");   // 一致なし
        await vm.LastImportCsvTask!;
        Assert.NotNull(vm.Ui.PreDraftNotice);
        var edited = vm._currentSchedule!.Copy2D();
        edited[1][1] = 1 - edited[1][1];
        vm.ImportCsv(ScheduleCsvBridge.Build(st, edited));
        await vm.LastImportCsvTask!;
        vm.CancelCsvImport();   // 取り込まない
        Assert.NotNull(vm.Ui.PreDraftNotice);

        vm.ImportCsv(ScheduleCsvBridge.Build(st, edited));
        await vm.LastImportCsvTask!;
        vm.ConfirmCsvImport();
        await vm.LastImportCsvTask!;
        Assert.Null(vm.Ui.PreDraftNotice);
        vm.RestorePreDraft();   // 控えも無い＝何も起きない
        Assert.Equal(edited, vm._currentSchedule);
    }

    /// <summary>[Android 3.727.171] CSV にいて今のデータにいない人の行は、確認でも完了の知らせでも名前で言う。</summary>
    [Fact]
    public async Task ImportCsvNamesTheRowsItLeavesOut()
    {
        var st = MinimalState.Build();
        var vm = new MagiViewModel { _state = st, _currentSchedule = MinimalState.BuildSchedule() };
        var rows = ScheduleCsvBridge.Build(st, MinimalState.BuildSchedule()).Split('\n').ToList();
        rows.Insert(3, "水木 花子,A,A,A,A,A,A,A");   // 見出し・職員 2 行のあと（空行と集計の前）

        vm.ImportCsv(string.Join("\n", rows));
        await vm.LastImportCsvTask!;
        Assert.Contains("今のデータにいない水木 花子さんの行は取り込まない", vm.Ui.CsvImportPrompt![2]);
        vm.ConfirmCsvImport();
        await vm.LastImportCsvTask!;

        Assert.Contains("CSV取込完了: 2名を更新", vm.Ui.Message);
        Assert.Contains("今のデータにいない水木 花子さんの行は取り込みませんでした", vm.Ui.Message);
        Assert.True(vm.Ui.MessageIsError);   // 入らなかった行がある＝注意の色
    }

    [Fact]
    public async Task ImportCsvZeroMatchFailsWithoutMutatingState()
    {
        var st = MinimalState.Build();
        var sched = MinimalState.BuildSchedule();
        var vm = new MagiViewModel { _state = st, _currentSchedule = sched };
        // 誰の氏名とも一致しない勤務表CSV。
        var csvText = "スタッフ \\ 日付,1日目\n誰でもない人,A\n";

        vm.ImportCsv(csvText);
        await vm.LastImportCsvTask!;
        vm.ConfirmCsvImport();   // [Android 3.727.1] 反映の前の確認で「取り込む」
        Assert.NotNull(vm.LastImportCsvTask);
        await vm.LastImportCsvTask!;

        Assert.False(vm.Ui.Running);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("一致する職員名がありません", vm.Ui.Message);
        Assert.Same(sched, vm._currentSchedule); // 適用されず元のまま
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("職員名が0件一致"));
    }

    [Fact]
    public void ImportCsvBlockedWhileOptimizationRunning()
    {
        var st = MinimalState.Build();
        var sched = MinimalState.BuildSchedule();
        var vm = new MagiViewModel { _state = st, _currentSchedule = sched };
        OptimizationRepository.SetRunning(true);

        vm.ImportCsv(ScheduleCsvBridge.Build(st, sched));

        Assert.Null(vm.LastImportCsvTask);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("バックグラウンド最適化の実行中です", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("CSV取込 を取り消しました"));
    }

    private const string UnclosedCsv = "スタッフ \\ 日付,1,2,3,4,5,6,7\n職員A,A,A,A,A,A,A,A\n職員B,A,\"A,A\n";

    private static async Task<MagiViewModel> AskedVmAsync()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.ImportCsv(UnclosedCsv);
        await vm.LastImportCsvTask!;
        return vm;
    }

    [Fact]
    public async Task ImportCsvWithUnclosedQuoteAsksBeforeApplyingAndChangesNothing()
    {
        var sched = MinimalState.BuildSchedule();
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = sched };

        vm.ImportCsv(UnclosedCsv);
        await vm.LastImportCsvTask!;

        Assert.Equal(
            "CSV の 2行目までは読めました（1 名分）。その先は引用符が閉じていないため読めません。この部分だけ取り込みますか？",
            vm.Ui.CsvPartialPrompt);
        Assert.False(vm.Ui.Running);
        Assert.False(vm.Ui.MessageIsError);
        Assert.Null(vm.Ui.Message);
        Assert.Same(sched, vm._currentSchedule);
        Assert.Equal(0, vm._currentSchedule![0][0]);
        Assert.Equal(0, vm.UndoStackCount);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("CSV取込 確認待ち"));
    }

    [Fact]
    public void ACsvImportStoppedWhileReadingDoesNotAsk()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        var ui = new QueuedSyncContext();
        ui.Run(() => vm.ImportCsv(UnclosedCsv));
        ui.WaitForPosted();   // 読み終わり、画面のスレッドへ戻る順番を待っている
        vm.Stop();
        ui.RunUntil(vm.LastImportCsvTask!);
        Assert.True(vm.LastImportCsvTask!.IsCanceled);
        Assert.Null(vm.Ui.CsvPartialPrompt);
        Assert.Equal("CSV取込を中止しました", vm.Ui.Message);
        Assert.False(vm.Ui.Running);
    }

    /// <summary>読み終わって画面へ戻る順番を待つ間に止めたら、断り（氏名の不一致）も反映の前の確認も出さない。</summary>
    [Theory]
    [InlineData("スタッフ \\ 日付,1日目\n誰でもない人,A\n", 1)]          // 行を読んだところ
    [InlineData("スタッフ \\ 日付,1,2,3,4,5,6,7\n職員A,A,A,A,A,A,A,A\n", 2)]   // 今の必須違反を数えたところ
    public void ACsvImportStoppedBeforeItsQuestionShowsNothing(string csv, int stepsDone)
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        var ui = new QueuedSyncContext();
        ui.Run(() => vm.ImportCsv(csv));
        for (var k = 0; k < stepsDone; k++) ui.Run(ui.RunNextPosted);
        ui.WaitForPosted();
        Assert.False(vm.LastImportCsvTask!.IsCompleted);
        vm.Stop();
        ui.RunUntil(vm.LastImportCsvTask!);
        Assert.True(vm.LastImportCsvTask!.IsCanceled);
        Assert.Null(vm.Ui.CsvImportPrompt);
        Assert.Equal("CSV取込を中止しました", vm.Ui.Message);
        Assert.False(vm.Ui.MessageIsError);
    }

    [Fact]
    public async Task ConfirmCsvPartialImportAppliesTheReadablePartWithOneUndoStepAndKeepsTheWarning()
    {
        var vm = await AskedVmAsync();

        vm.ConfirmCsvPartialImport();
        await vm.LastImportCsvTask!;

        Assert.Null(vm.Ui.CsvPartialPrompt);
        Assert.Equal(new[] { 1, 1, 1, 1, 1, 1, 1 }, vm._currentSchedule![0]);
        Assert.Equal(new[] { 0, 0, 0, 0, 0, 0, 0 }, vm._currentSchedule[1]);   // 引用符を開いた行は手前のセルも取り込まない
        Assert.Equal(1, vm.UndoStackCount);
        Assert.Contains("CSV取込完了", vm.Ui.Message);
        Assert.Contains("1/2名を更新", vm.Ui.Message);
        Assert.Contains(CsvPartialImport.AppliedWarning, vm.Ui.Message);
        Assert.True(vm.Ui.MessageIsError);
        Assert.False(vm.Ui.Running);
    }

    [Fact]
    public async Task CancelCsvPartialImportChangesNothingAndClearsThePending()
    {
        var vm = await AskedVmAsync();
        var applied = vm.LastImportCsvTask;

        vm.CancelCsvPartialImport();

        Assert.Null(vm.Ui.CsvPartialPrompt);
        Assert.Equal("取込をやめました", vm.Ui.Message);
        Assert.False(vm.Ui.MessageIsError);
        Assert.Equal(0, vm._currentSchedule![0][0]);
        Assert.Equal(0, vm.UndoStackCount);

        vm.ConfirmCsvPartialImport();   // 保留は消えている＝何も起きない
        Assert.Same(applied, vm.LastImportCsvTask);
        Assert.Equal(0, vm._currentSchedule[0][0]);
    }

    [Fact]
    public async Task ConfirmAfterTheBoardChangedIsDiscardedWithAMessage()
    {
        var vm = await AskedVmAsync();
        var asked = vm.LastImportCsvTask;
        vm._currentSchedule![1][0] = 1;

        vm.ConfirmCsvPartialImport();

        Assert.Same(asked, vm.LastImportCsvTask);
        Assert.Equal("勤務表か設定が変わったため、取込をやめました。もう一度取り込んでください", vm.Ui.Message);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Null(vm.Ui.CsvPartialPrompt);
        Assert.Equal(0, vm._currentSchedule[0][0]);
        Assert.Equal(0, vm.UndoStackCount);
    }

    [Fact]
    public async Task PendingIsDroppedWhenAnEditPushesUndoButNotByADisplayOnlyChange()
    {
        var vm = await AskedVmAsync();
        vm.PushUndo(invalidate: false);
        Assert.NotNull(vm.Ui.CsvPartialPrompt);

        vm.PushUndo();
        Assert.Null(vm.Ui.CsvPartialPrompt);

        var asked = vm.LastImportCsvTask;
        vm.ConfirmCsvPartialImport();
        Assert.Same(asked, vm.LastImportCsvTask);
    }

    [Fact]
    public async Task PickingANewCsvDropsThePendingOne()
    {
        var vm = await AskedVmAsync();
        Assert.NotNull(vm.Ui.CsvPartialPrompt);

        vm.ImportCsv("スタッフ \\ 日付,1\n職員A,A\n");
        await vm.LastImportCsvTask!;
        vm.ConfirmCsvImport();   // [Android 3.727.1] 反映の前の確認で「取り込む」
        await vm.LastImportCsvTask!;

        Assert.Null(vm.Ui.CsvPartialPrompt);
        Assert.Contains("CSV取込完了", vm.Ui.Message);
    }

    [Fact]
    public async Task UnclosedQuoteWithNoReadableStaffRowRefusesWithoutADialog()
    {
        var sched = MinimalState.BuildSchedule();
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = sched };

        vm.ImportCsv("\"職員A,A,A\n職員B,A,A\n");
        await vm.LastImportCsvTask!;

        Assert.Null(vm.Ui.CsvPartialPrompt);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Equal("CSVを取り込めませんでした。取り込める行がありませんでした（引用符が閉じていません）。引用符（\"）の閉じ忘れを直してから、もう一度取り込んでください", vm.Ui.Message);
        Assert.False(vm.Ui.Running);
        Assert.Same(sched, vm._currentSchedule);
        Assert.Equal(0, vm.UndoStackCount);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("読めた職員の行がない"));
    }

    [Fact]
    public async Task ConfirmCsvPartialImportIsBlockedWhileOptimizationRunning()
    {
        var vm = await AskedVmAsync();
        var asked = vm.LastImportCsvTask;
        OptimizationRepository.SetRunning(true);

        vm.ConfirmCsvPartialImport();

        Assert.Same(asked, vm.LastImportCsvTask);
        Assert.Null(vm.Ui.CsvPartialPrompt);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("バックグラウンド最適化の実行中です", vm.Ui.Message);
        Assert.Equal(0, vm.UndoStackCount);
        Assert.Equal(0, vm._currentSchedule![0][0]);
    }

    // ===================================================================
    // ImportStaffCsv
    // ===================================================================

    [Fact]
    public void ImportStaffCsvGivesGuidanceWithoutState()
    {
        var vm = new MagiViewModel();
        vm.ImportStaffCsv("氏名,グループ,スキル\n職員A,G0,\n");
        Assert.False(vm.Ui.MessageIsError);
        Assert.Contains("（開いているデータがありません）", vm.Ui.Message);
    }

    [Fact]
    public async Task ImportStaffCsvAddsUpdatesAndWarnsOnUnknownGroup()
    {
        var st = MinimalState.Build();
        var sched = MinimalState.BuildSchedule();
        var vm = new MagiViewModel { _state = st, _currentSchedule = sched };
        var csv = "氏名,グループ,スキル\n職員A,G0,\n新人C,ZZ,\n";

        vm.ImportStaffCsv(csv);
        Assert.NotNull(vm.LastApplyStructureWithMessageTask);
        await vm.LastApplyStructureWithMessageTask!;

        Assert.Equal(3, vm._state!.StaffCount);
        var added = vm._state.StaffList[2];
        Assert.Equal("新人C", added.Name);
        Assert.Equal(0, added.GroupIdx); // 未知記号「ZZ」→先頭グループへ
        Assert.NotNull(vm._currentSchedule);
        Assert.All(vm._currentSchedule![2], v => Assert.Equal(0, v)); // 休で埋まる（既定は全シフト担当可）
        Assert.Contains("1名を新規追加", vm.Ui.Message);
        Assert.Contains("1名を更新", vm.Ui.Message);
        Assert.Contains("「ZZ」1件", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("職員一覧CSV取込") && l.Contains("追加1 更新1"));
    }

    [Fact]
    public void ImportStaffCsvFailsWithMismatchHintForRosterCsv()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.ImportStaffCsv(HeaderStripMismatch("氏名"));

        Assert.Null(vm.LastApplyStructureWithMessageTask);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("職員一覧の取込を中止しました", vm.Ui.Message);   // 取込の前に断る（0件を待たない）
        Assert.Contains("名簿CSVを新規データとして取り込む", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("職員一覧CSV取込 中止"));
    }

    /// <summary>[Android vmio-work-6 同期] 希望シフトCSVを職員一覧として取り込むと、見出し「氏名,日,…」の行の後の氏名が
    /// 職員として足されていた。見出しで別形式と分かれば何も足さずに断る。</summary>
    [Fact]
    public void ImportStaffCsvRefusesOtherComponentCsvBeforeAddingStaff()
    {
        var st = MinimalState.Build();
        var vm = new MagiViewModel { _state = st, _currentSchedule = MinimalState.BuildSchedule() };

        vm.ImportStaffCsv("氏名,日,希望シフト\n新人,1,休\n");

        Assert.Null(vm.LastApplyStructureWithMessageTask);
        Assert.Same(st, vm._state);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("希望シフトのCSVのようです", vm.Ui.Message);
        Assert.Contains("『希望シフトCSVを取り込む』", vm.Ui.Message);
    }

    // ===================================================================
    // ImportWishesCsv
    // ===================================================================

    [Fact]
    public void ImportWishesCsvGivesGuidanceWithoutState()
    {
        var vm = new MagiViewModel();
        vm.ImportWishesCsv("氏名,日,希望シフト\n職員A,1,A\n");
        Assert.False(vm.Ui.MessageIsError);
        Assert.Contains("（開いているデータがありません）", vm.Ui.Message);
    }

    [Fact]
    public async Task ImportWishesCsvAppliesValidRow()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.ImportWishesCsv("氏名,日,希望シフト\n職員A,1,A\n");
        Assert.NotNull(vm.LastApplyStructureWithMessageTask);
        await vm.LastApplyStructureWithMessageTask!;

        Assert.Single(vm._state!.Wishes);
        Assert.Equal(1, vm._state.Wishes["0,0"]); // 職員A(idx0)・1日目(idx0)・シフトA(idx1)
        Assert.Contains("希望シフトを取込: 1件を反映", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("希望シフトCSV取込: 1件を反映"));
    }

    [Fact]
    public void ImportWishesCsvAbortsOnRejectedRow()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.ImportWishesCsv("氏名,日,希望シフト\n不明太郎,1,A\n");

        Assert.Null(vm.LastApplyStructureWithMessageTask);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("読めない行が1件", vm.Ui.Message);
        Assert.Empty(vm._state!.Wishes); // 全部読めたときだけ置換するので変化なし
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("希望シフトCSV取込 中止"));
    }

    [Fact]
    public void ImportWishesCsvFailsWithMismatchHint()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.ImportWishesCsv(HeaderStripMismatch("氏名"));

        Assert.Null(vm.LastApplyStructureWithMessageTask);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("取り込める行がありません", vm.Ui.Message);
        Assert.Contains("名簿CSVを新規データとして取り込む", vm.Ui.Message);
    }

    // ===================================================================
    // ImportConstraintsCsv
    // ===================================================================

    [Fact]
    public void ImportConstraintsCsvGivesGuidanceWithoutState()
    {
        var vm = new MagiViewModel();
        vm.ImportConstraintsCsv("種別,a,b,c,d,e\n回数下限,A,3\n");
        Assert.False(vm.Ui.MessageIsError);
        Assert.Contains("（開いているデータがありません）", vm.Ui.Message);
    }

    [Fact]
    public async Task ImportConstraintsCsvAppliesValidRow()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.ImportConstraintsCsv("種別,a,b,c,d,e\n回数下限,A,3\n");
        Assert.NotNull(vm.LastApplyStructureWithMessageTask);
        await vm.LastApplyStructureWithMessageTask!;

        Assert.Single(vm._state!.Cons2);
        Assert.Equal("A", vm._state.Cons2[0].ShiftKigou);
        Assert.Equal("3", vm._state.Cons2[0].Count);
        Assert.Contains("各制約を取込: 1件を反映", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("各制約CSV取込: 1件を反映"));
    }

    [Fact]
    public void ImportConstraintsCsvAbortsOnRejectedRow()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.ImportConstraintsCsv("種別,a,b,c,d,e\n個人レンジ,不明太郎,A,2,4\n");

        Assert.Null(vm.LastApplyStructureWithMessageTask);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("読めない行が1件", vm.Ui.Message);
        Assert.Contains("既存の制約・個人の回数の下限・上限を置き換える", vm.Ui.Message);
        Assert.Empty(vm._state!.StaffRange);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("各制約CSV取込 中止"));
    }

    [Fact]
    public void ImportConstraintsCsvFailsWithMismatchHint()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.ImportConstraintsCsv(HeaderStripMismatch("種別"));

        Assert.Null(vm.LastApplyStructureWithMessageTask);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("取り込める行がありません", vm.Ui.Message);
        Assert.Contains("名簿CSVを新規データとして取り込む", vm.Ui.Message);
    }

    // ===================================================================
    // NotifySave / NotifyOpenFailure / IoReason（IoOutcome経由）
    // ===================================================================

    [Fact]
    public void NotifySaveReportsSuccess()
    {
        var vm = new MagiViewModel();
        vm.NotifySave(MagiViewModel.IoOutcome.Ok(), "設定");
        Assert.False(vm.Ui.MessageIsError);
        Assert.Equal("設定を保存しました", vm.Ui.Message);
    }

    /// <summary>[3.644.0/仕様 5.4] 保存済みの印は書き出した文字列に結ぶ。同じ内容なら「保存済み」。</summary>
    [Fact]
    public void CsvSavedLineIsBoundToTheExportedContent()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        Assert.NotNull(vm.ExportCsv());
        vm.NotifySave(MagiViewModel.IoOutcome.Ok(), "勤務表CSV");
        Assert.NotNull(vm.Ui.CsvSavedAt);
        Assert.StartsWith("この内容で勤務表CSVを保存済みです（", vm.CsvSavedLine());
    }

    /// <summary>[3.644.0/仕様 §6] CSV 出力後、書込み完了前に勤務表を変更する → 変更後の勤務表を保存済みと表示しない（保存した内容と今の内容を区別する）。</summary>
    [Fact]
    public void CsvSavedLineDistinguishesTheSavedContentFromTheCurrentOne()
    {
        var vm = new MagiViewModel
        {
            _state = MinimalState.Build(shifts: new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("A", "A", "1", "") }),
            _currentSchedule = MinimalState.BuildSchedule(),
        };
        Assert.NotNull(vm.ExportCsv());
        vm.SetCell(0, 0, 1);   // 書き出しのあと、書き込みが終わる前の変更
        vm.NotifySave(MagiViewModel.IoOutcome.Ok(), "勤務表CSV");
        var line = vm.CsvSavedLine();
        Assert.NotNull(line);
        Assert.DoesNotContain("この内容で", line);
        Assert.Contains("今の内容と違います", line);
        vm.ClearCsvSaved();
        Assert.Null(vm.CsvSavedLine());
    }

    /// <summary>[Android 3.727.1 CsvSavedMarkTest.editingTheBoardInPlaceAfterExportDoesNotChangeWhatWasSaved] 書き出しの文脈は盤面の写しを持つ＝
    /// 書き出しのあとに同じ配列をその場で書き換えても、保存した内容は書き出した時のもの。</summary>
    [Fact]
    public void EditingTheBoardInPlaceAfterExportDoesNotChangeWhatWasSaved()
    {
        var b = MinimalState.BuildSchedule();
        var vm = new MagiViewModel
        {
            _state = MinimalState.Build(shifts: new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("A", "A", "1", "") }),
            _currentSchedule = b,
        };
        Assert.NotNull(vm.ExportCsv());
        b[0][0] = 1;   // 書き込みが終わる前に、同じ配列へ編集
        vm.NotifySave(MagiViewModel.IoOutcome.Ok(), "勤務表CSV");
        Assert.Contains("今の内容と違います", vm.CsvSavedLine());
        b[0][0] = 0;
        Assert.StartsWith("この内容で勤務表CSVを保存済みです（", vm.CsvSavedLine());
    }

    [Fact]
    public void NotifySaveReportsFailureWithReason()
    {
        var vm = new MagiViewModel();
        vm.NotifySave(MagiViewModel.IoOutcome.Fail(new UnauthorizedAccessException()), "設定");
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("設定を保存できませんでした", vm.Ui.Message);
        Assert.Contains("アクセスが許可されていません", vm.Ui.Message);
    }

    [Fact]
    public void NotifyOpenFailureReportsReason()
    {
        var vm = new MagiViewModel();
        vm.NotifyOpenFailure(MagiViewModel.IoOutcome.Fail(new FileNotFoundException()), "バックアップ");
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("バックアップを開けませんでした", vm.Ui.Message);
        Assert.Contains("ファイルが見つからないか", vm.Ui.Message);
    }

    [Theory]
    [InlineData(null, "書き出す内容がありませんでした")]
    [InlineData("space-error", "保存先の空き容量が足りません")]
    [InlineData("fallback", "書き込みに失敗しました")]
    public void IoReasonMapsExceptionsToUserFacingText(string? kind, string expectedSubstring)
    {
        Exception? ex = kind switch
        {
            null => null,
            "space-error" => new IOException("There is not enough space on the disk."),
            "fallback" => new InvalidOperationException("something else"),
            _ => null,
        };
        var vm = new MagiViewModel();
        vm.NotifySave(MagiViewModel.IoOutcome.Fail(ex), "何か");
        Assert.Contains(expectedSubstring, vm.Ui.Message);
        Assert.DoesNotContain("InvalidOperationException", vm.Ui.Message);   // 例外のクラス名は画面へ出さない（ログには残る）
    }
}
