using MagiEngine.Model;
using MagiEngine.V6;

namespace MagiApp.ViewModels.Tests;

/// <summary>Kotlin <c>CellSheetLogicTest</c> の 1 対 1 移植。セル編集シートの固定配置・1 行の状態・印・巡回を実データで固定する。</summary>
public class CellSheetLogicTest
{
    private static readonly MagiState St = StateJsonSerializer.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "oct2026_grid_state.json")));
    private static readonly int[][] S = St.Schedule.ToIntArray2D();
    private static readonly ViolationReport Rep = UnifiedViolationChecker.Check(St, S);
    private static readonly Problem P = ScheduleUtil.CachedProblem(St);
    private static readonly Dictionary<string, string> Labels = new() { ["c3n"] = "禁止の並び", ["c3w"] = "希望の前日の禁止", ["c42s"] = "スキルグループペア" };
    private static string Label(string f) => Labels.GetValueOrDefault(f, f);

    private static int Staff(string name) => St.StaffList.ToList().FindIndex(x => x.Name == name);
    private static IReadOnlyList<string> Of(IReadOnlyDictionary<string, IReadOnlyList<string>>? m, string k) =>
        m is not null && m.TryGetValue(k, out var v) ? v : Array.Empty<string>();

    private static CellStatus Status(int i, int j)
    {
        var cur = S[i][j];
        var fams = CellSheetLogic.StatusFamilies(Of(Rep.CellFamilies, $"{i},{j}"), Of(Rep.NeedFamilies, $"{cur},{j}"), Of(Rep.CountFamilies, $"{i},{cur}"));
        return CellSheetLogic.StatusLine(St, P, S, i, j, fams, Label);
    }

    private static List<List<int?>> Ids(IReadOnlyList<IReadOnlyList<ShiftSlot?>> slots) => slots.Select(r => r.Select(x => x?.Shift).ToList()).ToList();

    [Fact]
    public void SlotsKeepTheirPlaceWhateverTheStaffCanDo()
    {
        var shifts = Enumerable.Range(0, 10).ToList();
        var all = CellSheetLogic.Slots(shifts, shifts.ToHashSet());
        var few = CellSheetLogic.Slots(shifts, new HashSet<int> { 0, 3 });
        Assert.Equal(3, all.Count);
        Assert.Equal(Ids(all), Ids(few));
        Assert.Equal(new[] { true, false, false, true }, few[0].Select(x => x!.CanDo));
        Assert.Equal(new int?[] { 8, 9, null, null }, few[2].Select(x => x?.Shift));
    }

    [Fact]
    public void ShiftsNobodyCanDoAreHiddenAndLeftHandMirrors()
    {
        var shown = CellSheetLogic.SheetShifts(6, new[] { new[] { 0, 2 }, new[] { 2, 5 }, Array.Empty<int>() });
        Assert.Equal(new[] { 0, 2, 5 }, shown);
        Assert.Equal(new[] { 0, 1, 2 }, CellSheetLogic.SheetShifts(3, new[] { Array.Empty<int>() }));
        Assert.Equal(new int?[] { 0, 2, 5, null }, CellSheetLogic.Slots(shown, new HashSet<int> { 0 })[0].Select(x => x?.Shift));
        Assert.Equal(new int?[] { null, 5, 2, 0 }, CellSheetLogic.Slots(shown, new HashSet<int> { 0 }, leftHand: true)[0].Select(x => x?.Shift));
        var canDo = Enumerable.Range(0, St.StaffCount).Select(i => P.CanDoShiftsForStaff(i).ToHashSet()).ToList();
        var real = CellSheetLogic.SheetShifts(St.ShiftCount, canDo);
        var layout = Ids(CellSheetLogic.Slots(real, new HashSet<int>()));
        foreach (var c in canDo) Assert.Equal(layout, Ids(CellSheetLogic.Slots(real, c)));
    }

    /// <summary>担当できるシフトが 0 件の職員は空（全部を押せる扱いにしない）。全部になるのはデータ未読込のときだけ。</summary>
    [Fact]
    public void StaffWithNoDoableShiftGetsNoDoableButtons()
    {
        var by = new List<IReadOnlyCollection<int>> { new[] { 0, 2 }, Array.Empty<int>() };
        Assert.Equal(new HashSet<int> { 0, 2 }, CellSheetLogic.SheetCanDo(by, 0, 5));
        Assert.Empty(CellSheetLogic.SheetCanDo(by, 1, 5));
        Assert.Empty(CellSheetLogic.SheetCanDo(by, 7, 5));
        Assert.Equal(Enumerable.Range(0, 5).ToHashSet(), CellSheetLogic.SheetCanDo(Array.Empty<IReadOnlyCollection<int>>(), 0, 5));
    }

    /// <summary>[S6] 試算できない盤面（未割当のセル）は「組が無い」と言わず理由を出す。失敗はやり直しを出す。</summary>
    [Fact]
    public void RelaxUnavailableAndFailedAreNotNoWall()
    {
        var s2 = S.Select(r => (int[])r.Clone()).ToArray();
        s2[0][0] = -1;
        var u = Assert.IsType<RelaxTrial.Unavailable>(RelaxTrial.FirstWall(St, s2));
        Assert.Equal(RelaxHandoff.Unavailable, CellSheetLogic.RelaxHandoffOf(null, false, false, 0, 0, unavailable: u.Reason));
        Assert.Equal("設定を緩める試算はできません（未割当のセルがあります）", CellSheetLogic.RelaxUnavailableText(u.Reason));
        Assert.Equal(RelaxHandoff.Failed, CellSheetLogic.RelaxHandoffOf(null, false, false, 0, 0, failed: true));
        Assert.Equal(RelaxHandoff.Searching, CellSheetLogic.RelaxHandoffOf(null, true, false, 0, 0, failed: true));
        Assert.True(CellSheetLogic.RelaxOutcomeApplies(3L, 3L, "a", "a"));
        Assert.False(CellSheetLogic.RelaxOutcomeApplies(2L, 3L, "a", "a"));
        Assert.False(CellSheetLogic.RelaxOutcomeApplies(3L, 3L, "a", "b"));
        Assert.False(CellSheetLogic.RelaxOutcomeApplies<string>(3L, 3L, "a", null));
    }

    /// <summary>[S6] 起点の窓と手順のセルだけが今月タブの組を引き継ぐ。探索中・組なしはそれぞれの言い方、セルごとの試算はしない。</summary>
    [Fact]
    public void RelaxHandoffOnlyForCellsTheFoundSetTouches()
    {
        var r = (RelaxTrial.Result)RelaxTrial.FirstWall(St, S);
        var i = Staff("職員10");
        Assert.Equal((i, 7), (r.Staff, r.Day));
        Assert.Equal(RelaxHandoff.Offer, CellSheetLogic.RelaxHandoffOf(r, false, false, i, 7));
        Assert.Equal(RelaxHandoff.Offer, CellSheetLogic.RelaxHandoffOf(r, false, false, i, 8));
        var touched = r.Moves.First(m => m.Staff != i);
        Assert.Equal(RelaxHandoff.Offer, CellSheetLogic.RelaxHandoffOf(r, false, false, touched.Staff, touched.Day));
        Assert.Equal(RelaxHandoff.None, CellSheetLogic.RelaxHandoffOf(r, false, false, i, 20));
        Assert.Equal(RelaxHandoff.None, CellSheetLogic.RelaxHandoffOf(r, true, true, i, 20));
        Assert.Equal(RelaxHandoff.Searching, CellSheetLogic.RelaxHandoffOf(null, true, false, i, 7));
        Assert.Equal(RelaxHandoff.NoWall, CellSheetLogic.RelaxHandoffOf(null, false, true, i, 7));
        Assert.Equal(RelaxHandoff.Stopped, CellSheetLogic.RelaxHandoffOf(null, false, false, i, 7, stopped: true));
        Assert.Equal(RelaxHandoff.Searching, CellSheetLogic.RelaxHandoffOf(null, true, false, i, 7, stopped: true));
        Assert.Equal(RelaxHandoff.Offer, CellSheetLogic.RelaxHandoffOf(r, false, false, i, 7, stopped: true));
        Assert.Equal("例外として緩める候補: A", NextActionGuide.RelaxPeekLabel("A"));
        Assert.Equal(RelaxHandoff.None, CellSheetLogic.RelaxHandoffOf(null, false, false, i, 7));
        var ui = new UiState
        {
            StaffNames = St.StaffList.Select(x => x.Name).ToList(), ShiftSymbols = St.Shifts.Select(x => x.Kigou).ToList(),
            ViolationCellFamilies = Rep.CellFamilies,
        };
        Assert.Equal("設定を緩めると、この禁止の並びを解消できる見込みです（上限 1件）", CellSheetLogic.RelaxHandoffLine(r, ui, Label));
    }

    [Fact]
    public void C3wLineNamesTheNextDayWish()
    {
        var line = Status(Staff("職員03"), 0);
        Assert.Equal(CellSeverity.Hard, line.Severity);
        Assert.StartsWith("⚠ 必須：希望の前日の禁止 Dﾃ→休（10/1〜10/2）", line.Text);
    }

    /// <summary>希望と違う勤務の一覧の行は希望の勤務も言う。担当外は職員のグループを言う（氏名はシートの見出しにある）。</summary>
    [Fact]
    public void PrefHeadingNamesTheWishAndGroupViolNamesTheGroup()
    {
        static string L2(string f) => f == "pref" ? "希望と違う勤務" : Label(f);
        var i = Staff("職員10");
        var s2 = S.Select(r => r.ToArray()).ToArray();
        s2[i][8] = St.Shifts.ToList().FindIndex(k => k.Kigou == "Dﾃ");
        var pref = CellSheetLogic.HardViolationItems(St, P, s2, UnifiedViolationChecker.Check(St, s2).CellFamilies!, L2).Single(x => x.Family == "pref" && x.Staff == i);
        Assert.Equal("希望と違う勤務 Dﾃ（希望はA4） ・ 10/9(金)", pref.Heading);
        var g = Staff("職員01");
        var s3 = S.Select(r => r.ToArray()).ToArray();
        s3[g][0] = St.Shifts.ToList().FindIndex(k => k.Kigou == "Pｼ");
        Assert.Equal("⚠ 必須：Pｼはグループ「柳」の担当外", CellSheetLogic.StatusLine(St, P, s3, g, 0, new[] { "groupViol" }, Label).Text);
    }

    [Fact]
    public void C42sLineNamesThePairedStaff()
    {
        var line = Status(Staff("職員06"), 5);
        Assert.Equal("⚠ 要調整：職員11(Cｵ)とのスキルグループペア禁止", line.Text);
    }

    [Fact]
    public void C3nLineShowsThePatternAndDays()
    {
        var line = Status(Staff("職員10"), 7);
        Assert.Equal(CellSeverity.Hard, line.Severity);
        Assert.Equal("⚠ 必須：禁止の並び Dﾃ→A4（10/8〜10/9）（ほか1件）", line.Text);
    }

    [Fact]
    public void CleanCellSaysNoViolationAndGetsNoDots()
    {
        var clean = Enumerable.Range(0, St.StaffCount).SelectMany(i => Enumerable.Range(0, St.DayCount).Select(j => (i, j))).First(c =>
        {
            var cur = S[c.i][c.j];
            return Of(Rep.CellFamilies, $"{c.i},{c.j}").Count == 0 && Of(Rep.NeedFamilies, $"{cur},{c.j}").Count == 0 && Of(Rep.CountFamilies, $"{c.i},{cur}").Count == 0;
        });
        Assert.Equal(new CellStatus(CellSeverity.None, "違反なし"), Status(clean.i, clean.j));
        Assert.Empty(CellSheetLogic.EvaluateShiftMarks(St, S, clean.i, clean.j, CellSeverity.None, Enumerable.Range(0, St.ShiftCount)).Recommended);
    }

    [Fact]
    public void MarksRecommendOnlyHardReducersAndWarnOnNewHard()
    {
        var i = Staff("職員03");
        var cands = Enumerable.Range(0, St.ShiftCount).ToList();
        var m = CellSheetLogic.EvaluateShiftMarks(St, S, i, 0, CellSeverity.Hard, cands);
        var bas = UnifiedViolationChecker.Check(St, S);
        foreach (var k in cands)
        {
            if (k == S[i][0]) continue;
            var t = S.Select(r => (int[])r.Clone()).ToArray();
            t[i][0] = k;
            var r = UnifiedViolationChecker.Check(St, t);
            var newHard = MirrorKeys.Hard.Any(f => r.Breakdown.GetValueOrDefault(f) > bas.Breakdown.GetValueOrDefault(f));
            Assert.Equal(newHard, m.HardRisk.Contains(k));
            Assert.Equal(!newHard && r.Hard < bas.Hard, m.Recommended.Contains(k));
        }
        var stopped = CellSheetLogic.EvaluateShiftMarks(St, S, i, 0, CellSeverity.Hard, cands, () => false);
        Assert.Empty(stopped.Recommended);
        Assert.Empty(stopped.HardRisk);
        // 直す手＝おすすめのうち必須→重み付きの合計が最も小さい 1 つ。
        ViolationReport Trial(int k) { var t = S.Select(r => (int[])r.Clone()).ToArray(); t[i][0] = k; return UnifiedViolationChecker.Check(St, t); }
        int? best = m.Recommended.Count == 0 ? null : m.Recommended.OrderBy(k => Trial(k).Hard).ThenBy(k => Trial(k).WeightedScore).First();
        Assert.Equal(best, m.Best);
    }

    /// <summary>職員10 10/8・10/9: おすすめ 0・置ける候補が全部警告＝1 マスでは直らない注記。印の計算前や、おすすめがあるセルには出ない。</summary>
    [Fact]
    public void AllRiskCellGetsTheSingleCellNote()
    {
        var i = Staff("職員10");
        var cands = P.CanDoShiftsForStaff(i).ToHashSet();
        foreach (var j in new[] { 7, 8 })
        {
            var m = CellSheetLogic.EvaluateShiftMarks(St, S, i, j, CellSeverity.Hard, cands.OrderBy(x => x));
            Assert.True(CellSheetLogic.SingleCellHopeless(m, cands, S[i][j]), $"10/{j + 1}");
        }
        var m8 = CellSheetLogic.EvaluateShiftMarks(St, S, i, 7, CellSeverity.Hard, cands.OrderBy(x => x));
        Assert.Equal("前日が Dﾃ なので、Dﾃ 以外はどれも禁止の並びになります", CellSheetLogic.AllRiskReason(St, P, S, i, 7, m8, cands));
        var m9 = CellSheetLogic.EvaluateShiftMarks(St, S, i, 8, CellSeverity.Hard, cands.OrderBy(x => x));
        Assert.Equal("A4 は本人の希望なので、ほかへ変えると希望と違う勤務になります", CellSheetLogic.AllRiskReason(St, P, S, i, 8, m9, cands));
        Assert.Null(CellSheetLogic.AllRiskReason(St, P, S, i, 7, ShiftMarks.Empty, cands));
        Assert.Equal("関連セル: 10/9(金) A4（希望・反映済）", CellSheetLogic.RelatedCellsLine(St, S, i, new[] { 8 }));
        Assert.Equal("関連セル: 10/8(木) Dﾃ", CellSheetLogic.RelatedCellsLine(St, S, i, new[] { 7 }));
        Assert.Null(CellSheetLogic.RelatedCellsLine(St, S, i, Array.Empty<int>()));
        Assert.False(CellSheetLogic.SingleCellHopeless(ShiftMarks.Empty, cands, S[i][7]));
        Assert.False(CellSheetLogic.SingleCellHopeless(new ShiftMarks(new HashSet<int> { 0 }, cands.Where(k => k != 0).ToHashSet()), cands, S[i][7]));
        Assert.False(CellSheetLogic.SingleCellHopeless(new ShiftMarks(new HashSet<int>(), cands), new[] { S[i][7] }, S[i][7]));
    }

    [Fact]
    public void A4OnStaff10Oct8IsMarkedAsHardRisk()
    {
        var i = Staff("職員10");
        var a4 = St.Shifts.ToList().FindIndex(x => x.Kigou == "A4");
        var m = CellSheetLogic.EvaluateShiftMarks(St, S, i, 7, CellSeverity.Hard, Enumerable.Range(0, St.ShiftCount));
        Assert.Contains(a4, m.HardRisk);
    }

    [Fact]
    public void WishDilemmaOnStaff08Oct3NamesTheCause()
    {
        var i = Staff("職員08");
        var line = Status(i, 2);
        var wish = St.Wishes[$"{i},2"];
        Assert.Equal(S[i][2], wish);
        Assert.True(CellSheetLogic.IsWishDilemma(wish, S[i][2], line.Severity));
        Assert.Equal("本人の希望（休）を守っています", CellSheetLogic.WishKeptLine(St.Shifts[wish].Kigou));
        Assert.Equal("職員04(休)とのスキルグループペア禁止", line.Cause);
        Assert.False(CellSheetLogic.IsWishDilemma(wish, S[i][2], CellSeverity.None));
        Assert.False(CellSheetLogic.IsWishDilemma(null, S[i][2], line.Severity));
        Assert.False(CellSheetLogic.IsWishDilemma(wish + 1, S[i][2], line.Severity));
    }

    [Fact]
    public void TourVisitsHardCellsFirstByDayThenStaff()
    {
        var ui = new UiState
        {
            ViolationCellFamilies = new Dictionary<string, IReadOnlyList<string>>
            {
                ["3,5"] = new[] { "vio-c3n" }, ["1,5"] = new[] { "vio-pref" }, ["0,2"] = new[] { "vio-c42s" }, ["2,1"] = new[] { "vio-c3w" },
            },
        };
        Assert.Equal(new[] { (2, 1), (1, 5), (3, 5) }, CellSheetLogic.ViolationTour(ui));
        Assert.Equal(new[] { (2, 1), (1, 5), (3, 5), (0, 2) }, CellSheetLogic.ViolationTour(ui, includeSoft: true));
        var soft = new UiState { ViolationCellFamilies = new Dictionary<string, IReadOnlyList<string>> { ["0,2"] = new[] { "vio-c42s" } } };
        Assert.Equal(new[] { (0, 2) }, CellSheetLogic.ViolationTour(soft));
    }

    /// <summary>巡回は違反単位: 実データの必須 5 件（c3n 4＋c3w 1）が 5 件、日→職員の順、職員10 は 10/8〜10/9 の 1 件、人員不足は別の 1 行。</summary>
    [Fact]
    public void TourItemsAreOnePerHardViolation()
    {
        var items = CellSheetLogic.HardViolationItems(St, P, S, Rep.CellFamilies!, Label);
        Assert.Equal((int)Rep.Hard - Rep.Breakdown.GetValueOrDefault("covU"), items.Count);
        Assert.Equal(items.OrderBy(t => t.Days[0]).ThenBy(t => t.Staff).ToList(), items);
        var a = Assert.Single(items, t => t.Staff == Staff("職員10"));
        Assert.Equal(new[] { 7, 8 }, a.Days);
        Assert.Equal("禁止の並び Dﾃ→A4 ・ 10/8〜10/9", a.Heading);
        var w = Assert.Single(items, t => t.Family == "c3w");
        Assert.Equal((Staff("職員03"), 0), w.Cell);
        Assert.Equal(new[] { 0, 1 }, w.Days);
        var at = items.ToList().IndexOf(a);
        Assert.Equal($"必須違反 {at + 1} / 5 ・ 禁止の並び Dﾃ→A4 ・ 10/8〜10/9", CellSheetLogic.TourHeading(items, at));
        Assert.Null(CellSheetLogic.TourHeading(items, 9));
        Assert.Equal("ほかに人員不足 2人（日の印から開けます）", CellSheetLogic.TourCovULine(2));
        Assert.Null(CellSheetLogic.TourCovULine(0));
    }

    [Fact]
    public void HardViolationRowsPutsWishOnlyLastAndKeepsTourIndex()
    {
        var items = new[]
        {
            new TourItem("c3n", 0, new[] { 1, 2 }, "禁止の並び A→B ・ 10/2〜10/3"),
            new TourItem("pref", 1, new[] { 4 }, "希望の勤務 A ・ 10/5"),
            new TourItem("c3w", 2, new[] { 5, 6 }, "希望の前日禁止 A→B ・ 10/6〜10/7"),
        };
        var rows = CellSheetLogic.HardViolationRows(items, new[] { "佐藤", "鈴木" }, new HashSet<string> { "0,1", "0,2", "2,5" });
        Assert.Equal(new[] { 1, 2, 0 }, rows.Select(r => r.TourAt));
        Assert.Equal(new[] { false, false, true }, rows.Select(r => r.WishOnly));
        Assert.Equal(new[] { "鈴木", "職員3", "佐藤" }, rows.Select(r => r.Name));
        Assert.Equal("禁止の並び A→B ・ 10/2〜10/3", rows[^1].Heading);
    }

    [Fact]
    public void CountLineAndDayLabels()
    {
        Assert.Equal("休 11(適切10)▲ Cｵ 9(適切5)▲", CellSheetLogic.StaffCountShort(St, P, S, 0, Rep.CountFamilies!));
        Assert.Equal("", CellSheetLogic.StaffCountShort(St, P, S, 0, new Dictionary<string, IReadOnlyList<string>>()));
        Assert.Equal("10/7(水)", CellSheetLogic.AdjacentDayLabel("2026-10-01", 31, 6));
        Assert.Null(CellSheetLogic.AdjacentDayLabel("2026-10-01", 31, 31));
        Assert.Null(CellSheetLogic.AdjacentDayLabel("2026-10-01", 31, -1));
        Assert.Equal("職員01さんの 10/3(土) を A4 に変更しました", CellSheetLogic.CellChangedMessage("職員01", "2026-10-01", 2, "A4"));
        Assert.Equal("未登録", CellSheetLogic.WishTabState(null, 1));
        Assert.Equal("反映済", CellSheetLogic.WishTabState(1, 1));
        Assert.Equal("未反映", CellSheetLogic.WishTabState(2, 1));
        // [3.645.2/実機報告] 拡張希望がある日の希望タブは「未登録」と言わない（Kotlin wishTabLineShowsExtendedWishes と 1 対 1）。
        var syms = new[] { "休", "Pｼ", "Dﾃ", "Cｱ" };
        string Sym(int k) => syms[k];
        Assert.Equal("希望 —（未登録）", CellSheetLogic.WishTabLine(null, 3, null, Sym, false));
        Assert.Equal("希望 休・Pｼ・Dﾃ 以外（反映済）", CellSheetLogic.WishTabLine(null, 3, new HashSet<int> { 2, 0, 1 }, Sym, false));
        Assert.Equal("希望 休・Pｼ 以外（未反映）・手動固定", CellSheetLogic.WishTabLine(null, 0, new HashSet<int> { 0, 1 }, Sym, true));
        Assert.Equal("希望 Cｱ（反映済）・休 以外（反映済）", CellSheetLogic.WishTabLine(3, 3, new HashSet<int> { 0 }, Sym, false));
    }

    [Fact]
    public void FixesByOthersKeepThePersonAndTheDay()
    {
        FixSuggestion Mk(params FixCell[] ops) => new(FixKind.Change, ops, "", 0, 0, Array.Empty<(string, int)>());
        var a = Mk(new FixCell(1, 2, 0));
        var b = Mk(new FixCell(7, 2, 0), new FixCell(1, 2, 3));
        var c = Mk(new FixCell(1, 3, 0));
        Assert.Equal(new[] { a }, CellSheetLogic.FixesByOthers(new[] { a, b, c }, 2, 7));
        Assert.NotEqual(new FixFocus(null, null, 2, 7).Key, new FixFocus(null, null, 2).Key);
    }

    /// <summary>職員10 10/9（A4 の希望を守る板挟み）: 同じ禁止の並びのもう一方は 10/8。10/8 から見れば 10/9。c3w は印の前日と希望の翌日。</summary>
    [Fact]
    public void PartnerCellOfTheSameViolation()
    {
        var i = Staff("職員10");
        IReadOnlyList<string> Fams(int j) => CellSheetLogic.StatusFamilies(Of(Rep.CellFamilies, $"{i},{j}"), Array.Empty<string>(), Array.Empty<string>());
        Assert.Equal(new[] { 7 }, CellSheetLogic.ViolationPartnerDays(P, S, i, 8, Fams(8), Rep.CellFamilies!));
        Assert.Equal(new[] { 8 }, CellSheetLogic.ViolationPartnerDays(P, S, i, 7, Fams(7), Rep.CellFamilies!));
        Assert.Equal("同じ違反のもう一方のセル（10/8(木)）を見る", CellSheetLogic.PartnerCellLabel(St.StartDate, 7, true));
        Assert.Equal("同じ違反のほかのセル（10/8(木)）を見る", CellSheetLogic.PartnerCellLabel(St.StartDate, 7, false));
        Assert.Equal("10/8〜10/9", DayText.Range(St.StartDate, 7, 8));
        Assert.Equal("10/8(木)", DayText.Range(St.StartDate, 7, 7));
        Assert.Equal("8日", DayText.Full("", 7));
        var w = Staff("職員03");
        Assert.Equal(new[] { 1 }, CellSheetLogic.ViolationPartnerDays(P, S, w, 0, new[] { "c3w" }, Rep.CellFamilies!));
        Assert.Equal(new[] { 0 }, CellSheetLogic.ViolationPartnerDays(P, S, w, 1, Array.Empty<string>(), Rep.CellFamilies!));
    }

    [Fact]
    public void FixPanelStatesSpinOnlyWhileRunning()
    {
        Assert.Equal(FixPanelState.WaitCheck, CellSheetLogic.PanelState(running: true, fixSearching: false, doneKey: "k", failedKey: "", key: "k"));
        Assert.Equal(FixPanelState.NotStarted, CellSheetLogic.PanelState(false, false, "", "", "k"));
        Assert.Equal(FixPanelState.Running, CellSheetLogic.PanelState(false, true, "", "", "k"));
        Assert.Equal(FixPanelState.Done, CellSheetLogic.PanelState(false, false, "k", "", "k"));
        Assert.Equal(FixPanelState.Failed, CellSheetLogic.PanelState(false, false, "", "k", "k"));
        Assert.Equal(FixPanelState.NotStarted, CellSheetLogic.PanelState(false, false, "other", "", "k"));
    }

    /// <summary>希望モードで押せない日＝その職員の拡張希望の指定日（日だけで決める＝WishBlockedBy と同じ）。禁止の記号は件の和集合をシフト一覧の順で。</summary>
    [Fact]
    public void ExtWishDayListsBannedShiftsInShiftOrder()
    {
        var ext = new List<MagiViewModel.ExtWishView>
        {
            new(0, 2, "A", new[] { 3, 5 }, new[] { "Pｼ" }),
            new(1, 2, "A", new[] { 5 }, new[] { "Pｼ", "休" }),
        };
        var kigou = new[] { "休", "Aｱ", "Pｼ" };
        Assert.Equal(new[] { "休", "Pｼ" }, CellSheetLogic.ExtWishDayKigou(ext, 2, 4, kigou));
        Assert.Equal(new[] { "Pｼ" }, CellSheetLogic.ExtWishDayKigou(ext, 2, 2, kigou));
        Assert.Null(CellSheetLogic.ExtWishDayKigou(ext, 2, 3, kigou));
        Assert.Null(CellSheetLogic.ExtWishDayKigou(ext, 1, 4, kigou));
        Assert.Equal("この日は拡張希望（休・Pｼ 以外）の指定日なので、希望は入れられません", CellSheetLogic.ExtWishDayNote(new[] { "休", "Pｼ" }));
    }

    /// <summary>[3.646.0] 直し方の探索の締切: セルのシートは 3 秒、全体は 8 秒。探索中の 1 行に最長の秒数を添える。</summary>
    [Fact]
    public void FixSearchBudgetsAreNamedInTheWaitingLine()
    {
        Assert.Equal(3000L, CellSheetLogic.FixSearchQuickMs);
        Assert.Equal(8000L, CellSheetLogic.FixSearchMs);
        Assert.Equal("この場所の勤務変更案を探しています…（最長 3 秒）", CellSheetLogic.FixSearchingText(true));
        Assert.Equal("勤務変更案を探しています…（最長 8 秒）", CellSheetLogic.FixSearchingText(false));
    }

    [Fact]
    public void NoticeUndoOnlyForItsOwnOperationAndProgressDoesNotReplaceIt()
    {
        Assert.True(CellSheetLogic.NoticeUndoApplies(7L, 7L));
        Assert.False(CellSheetLogic.NoticeUndoApplies(8L, 7L));
        Assert.False(CellSheetLogic.NoticeUndoApplies(null, 7L));
        Assert.False(CellSheetLogic.MessageMayReplaceNotice(noticeShowing: true, isError: false));
        Assert.True(CellSheetLogic.MessageMayReplaceNotice(noticeShowing: true, isError: true));
        Assert.True(CellSheetLogic.MessageMayReplaceNotice(noticeShowing: false, isError: false));
    }

    [Fact]
    public void DetailListsEveryOverlappingFamily()
    {
        var (key, cls) = Rep.CellFamilies!.First(kv => kv.Value.Select(VioBuckets.FamilyOfVioClass).Distinct().Count() >= 2);
        var parts = key.Split(',');
        int i = int.Parse(parts[0]), j = int.Parse(parts[1]);
        var fams = CellSheetLogic.StatusFamilies(cls, Array.Empty<string>(), Array.Empty<string>());
        var lines = CellSheetLogic.CellDetailLines(St, P, S, i, j, fams, Label);
        Assert.Equal(fams.Count, lines.Count);
        Assert.All(lines, l => Assert.True(l.StartsWith("必須・") || l.StartsWith("要調整・"), l));
    }

    /// <summary>職員08 10/10: 上限0 の Cｱ・有 を回数の行で言い、シフトボタンに「上限0」を添える。360dp で 2 行に収まる。</summary>
    [Fact]
    public void ZeroCapIsSpelledOutInTheCountLineAndButtons()
    {
        var i = Staff("職員08");
        var line = "回数 " + CellSheetLogic.StaffCountShort(St, P, S, i, Rep.CountFamilies!);
        Assert.Equal("回数 Pｼ 18(下限19)▼ Cｱ 2回（対象外（上限0））▲ 有 1回（上限0）▲", line);
        Assert.True(CellSheetLogic.FitsTwoLines(line, CellSheetLogic.CountLineEm));
        var caps = CellSheetLogic.ZeroCapShifts(P, i).Select(k => St.Shifts[k].Kigou).ToList();
        Assert.Contains("Cｱ", caps); Assert.Contains("有", caps); Assert.DoesNotContain("休", caps); Assert.DoesNotContain("B1", caps);
        Assert.Equal("Cｱは対象外（上限0）のシフトです。希望どおり入れると要調整に数えます", CellSheetLogic.WishZeroCapLine("Cｱ"));
        for (var x = 0; x < St.StaffCount; x++)
            Assert.True(CellSheetLogic.FitsTwoLines("回数 " + CellSheetLogic.StaffCountShort(St, P, S, x, Rep.CountFamilies!), CellSheetLogic.CountLineEm), $"職員{x + 1}");
        Assert.False(CellSheetLogic.FitsTwoLines(new string('あ', 55), CellSheetLogic.CountLineEm));
    }

    [Fact]
    public void PeekPutsCurrentAndWishFirstThenShiftOrder()
    {
        Assert.Equal(new[] { 3, 5, 0, 1 }, CellSheetLogic.PeekShifts(new[] { 0, 1, 2, 3, 4, 5 }, new HashSet<int> { 0, 1, 3, 5 }, 3, 5));
        Assert.Equal(new[] { 0, 1, 2 }, CellSheetLogic.PeekShifts(new[] { 0, 1, 2 }, new HashSet<int> { 0, 1, 2 }, -1, null));
        Assert.Equal(new[] { 2, 0, 1, 3 }, CellSheetLogic.PeekShifts(new[] { 0, 1, 2, 3, 4 }, new HashSet<int> { 0, 1, 2, 3, 4 }, 2, 2));
    }

    [Fact]
    public void PeekRecommendationOnlyFromAnExistingRelaxMove()
    {
        var r = new RelaxTrial.Result(1, 4, 2, 6, Array.Empty<RelaxTrial.Relax>(), Array.Empty<RelaxTrial.Relax>(), 1, 1, 1, 0,
            new[] { new RelaxTrial.Move(1, 4, 0, 2) });
        Assert.Equal(2, CellSheetLogic.PeekRecommendation(r, 1, 4));
        Assert.Null(CellSheetLogic.PeekRecommendation(r, 1, 5));
        Assert.Null(CellSheetLogic.PeekRecommendation(null, 1, 4));
    }

    [Fact]
    public void PeekPickCountFitsFourAtPhoneWidths()
    {
        Assert.Equal(4, CellSheetLogic.PeekPickCount(360 - 32));
        Assert.Equal(4, CellSheetLogic.PeekPickCount(390 - 32));
        Assert.Equal(4, CellSheetLogic.PeekPickCount(290));
        Assert.Equal(3, CellSheetLogic.PeekPickCount(289));
        Assert.Equal(1, CellSheetLogic.PeekPickCount(40));
        Assert.Equal(4, CellSheetLogic.PeekPickCount(800));
    }

    /// <summary>[3.665.0] 重なった問題が 2 件以上なら選ばせ、選んだ族を減らす案だけを出す（仕様 §3-2・§5）。</summary>
    [Fact]
    public void ProblemChoiceFiltersFixesByFamily()
    {
        Assert.Null(CellSheetLogic.ProblemChoiceHeading(1));
        Assert.Equal("この勤務に関係する問題が 2 件あります。どの問題の直し方を確認しますか？", CellSheetLogic.ProblemChoiceHeading(2));
        var s = new FixSuggestion(FixKind.Change, Array.Empty<FixCell>(), "l", -1, -1, new (string, int)[] { ("c3n", -1), ("c1", 1) });
        Assert.True(CellSheetLogic.FixAddresses(s, null));
        Assert.True(CellSheetLogic.FixAddresses(s, "c3n"));
        Assert.False(CellSheetLogic.FixAddresses(s, "c1"));
        Assert.Equal("選んだ問題（期間の制約）を減らす案は見つかりませんでした。ほかの問題を選ぶと、その直し方を確認できます。", CellSheetLogic.NoFixForProblemLine("期間の制約"));
    }

    /// <summary>[3.678.0] 必須違反の数は単位ごと（人員不足は人）。内訳が無いときだけ件。</summary>
    [Fact]
    public void HardTextSplitsUnits()
    {
        Assert.Equal("1件・2人", AnalysisTriage.HardText(new Dictionary<string, int> { ["c3n"] = 1, ["covU"] = 2, ["c1"] = 5 }, 3));
        Assert.Equal("2人", AnalysisTriage.HardText(new Dictionary<string, int> { ["covU"] = 2 }, 2));
        Assert.Equal("4件", AnalysisTriage.HardText(new Dictionary<string, int>(), 4));
    }

    /// <summary>[3.678.0] 確認の見出しは 1 手でも入替でも同じ。件数が増えても重い違反が減った採用は理由を言う。</summary>
    [Fact]
    public void PreviewTitleAndAdoptedDespiteMore()
    {
        Assert.Equal("変更の確認", ChainFixPreview.PreviewTitle);
        Assert.Equal("件数は +3 ですが、重い違反が減ったため改善として採用しました", CompletedText.AdoptedDespiteMore(10, 13, 900.0, 500.0));
        Assert.Null(CompletedText.AdoptedDespiteMore(10, 9, 900.0, 500.0));
        Assert.Null(CompletedText.AdoptedDespiteMore(10, 13, 500.0, 500.0));
    }

    [Fact]
    public void HomeCardMakeHidesTheSameBottomButton()
    {
        Assert.True(CellSheetLogic.HomeCardShowsMake(running: false, fixSearching: false, hasResult: false, draft: false, infeasible: false));
        Assert.True(CellSheetLogic.HomeCardShowsMake(false, false, true, draft: true, infeasible: false));
        Assert.False(CellSheetLogic.HomeCardShowsMake(false, false, true, draft: true, infeasible: true));
        Assert.False(CellSheetLogic.HomeCardShowsMake(false, false, true, draft: false, infeasible: false));
        Assert.False(CellSheetLogic.HomeCardShowsMake(running: true, fixSearching: false, hasResult: false, draft: false, infeasible: false));
        Assert.False(CellSheetLogic.HomeCardShowsMake(false, fixSearching: true, hasResult: false, draft: false, infeasible: false));
    }

    [Fact]
    public void HomeDiagnosisCountsOnlyCardsWithContent()
    {
        Assert.Equal(0, CellSheetLogic.HomeDiagnosisCount(new UiState()));
        Assert.Equal(1, CellSheetLogic.HomeDiagnosisCount(new UiState { ObservedPinBlockedAttempts = 3 }));
    }

    private static int[][] WithRow0(params int[] head)
    {
        var b = S.Select(r => (int[])r.Clone()).ToArray();
        head.CopyTo(b[0], 0);
        return b;
    }

    /// <summary>同じシフトで始まる並びが 2 つあるとき、できている並びでなく、途切れている並びと途切れた日を言う。できている窓の中は言わない。</summary>
    /// <summary>表の絞り込みで隠した種類の違反だけ、表に印が無い理由を添える。</summary>
    [Fact]
    public void HiddenBucketIsExplainedInTheStatusLine()
    {
        var soft = new CellStatus(CellSeverity.Soft, "⚠ 要調整：x", "x");
        var noSeq = VioBuckets.AllKeys.Where(k => k != "seq").ToHashSet();
        Assert.Equal("x。表では「並び」の印を絞り込みで隠しています", CellSheetLogic.WithHiddenMarkNote(soft, new[] { "c3" }, noSeq).Cause);
        Assert.Equal(soft, CellSheetLogic.WithHiddenMarkNote(soft, new[] { "c3" }, VioBuckets.AllKeys));
        Assert.Equal(soft, CellSheetLogic.WithHiddenMarkNote(soft, new[] { "covO", "c3" }, noSeq));
    }

    /// <summary>人員不足・過剰の文言はチェッカー（CovUCell/CovOCell）と同じ実効の必要数を出す。</summary>
    [Fact]
    public void CoverageWordingUsesCheckersEffectiveDemand()
    {
        var k = Math.Max(S[0][0], 0);
        string Detail(string need1, string need2, string fam)
        {
            var st2 = St with
            {
                Shifts = St.Shifts.Select((x, n) => n == k ? x with { Need1 = need1, Need2 = need2 } : x).ToList(), Use2Patterns = true,
                NeedDay1 = new Dictionary<string, string>(), NeedDay2 = new Dictionary<string, string>(),
            };
            return CellSheetLogic.StatusLine(st2, ScheduleUtil.CachedProblem(st2), S, 0, 0, new[] { fam }, Label).Text;
        }
        var sym = St.Shifts[k].Kigou;
        Assert.StartsWith($"⚠ 必須：{sym}が人員不足（必要3人に", Detail("", "3", "covU"));
        Assert.Contains("必要3人", Detail("5", "3", "covU"));
        Assert.StartsWith($"⚠ 要調整：{sym}が人員過剰（適正5人に", Detail("5", "3", "covO"));
    }

    /// <summary>集計の印: ▼▲ は個人の下限割れ・上限超過だけ、目安の回数との差は ▽△（Kotlin <c>TallyCountMarkTest</c>）。</summary>
    [Fact]
    public void LowAndHighKeepFilledMarksAndAptGetsHollowMarks()
    {
        Assert.Equal(new[] { "▼", "▲", "▽", "△", "", "" },
            new[] { "vio-low", "vio-high", "vio-aptLow", "vio-aptHigh", null, "vio-c2" }.Select(CellSheetLogic.TallyCountGlyph));
    }

    [Fact]
    public void WantPatternLineNamesTheBrokenRuleNotTheFirstOne()
    {
        var rest = P.RestIdx!.Value;
        var k = Enumerable.Range(0, St.Shifts.Count).First(x => x != rest);
        string n = St.Shifts[rest].Kigou, d = St.Shifts[k].Kigou;
        var st2 = St with { Cons3m = new List<C3Row> { new(new[] { d, d, n, n }), new(new[] { d, d, d, n, n }) } };
        var p2 = ScheduleUtil.CachedProblem(st2);
        Assert.Null(CellSheetLogic.BrokenWantAt(p2, WithRow0(k, k, rest, rest, rest)[0], 0, p2.Cons3m));
        var b = WithRow0(k, k, rest, k, rest);
        Assert.Equal($"⚠ 要調整：推奨の並び {d}→{d}→{n}→{n} がこの日から続かない（{DayText.Short(st2.StartDate, 3)}は{d}）",
            CellSheetLogic.StatusLine(st2, p2, b, 0, 0, new[] { "c3m" }, _ => "推奨の並び").Text);
        Assert.Equal(3, CellSheetLogic.BrokenWantAt(p2, b[0], 0, p2.Cons3m)!.Value.End);
    }

    /// <summary>休→休 が真ん中の勤務で切れているとき、両側は「1日だけ」、真ん中は「この日で途切れています」と、同じ事実を言う。</summary>
    [Fact]
    public void BrokenRestRunReadsTheSameFromEverySide()
    {
        var rest = P.RestIdx!.Value;
        var w = Enumerable.Range(0, St.Shifts.Count).First(x => x != rest);
        var n = St.Shifts[rest].Kigou;
        var st2 = St with { Cons3 = new List<C3Row> { new(new[] { n, n }) }, Cons3m = new List<C3Row>() };
        var p2 = ScheduleUtil.CachedProblem(st2);
        var b = WithRow0(w, rest, w, rest, w, rest, rest);
        foreach (var j in new[] { 1, 3 })
        {
            Assert.Equal($"⚠ 要調整：守る {n}→{n} に足りない（{n}は1日だけ、あと1日）", CellSheetLogic.StatusLine(st2, p2, b, 0, j, new[] { "c3" }, _ => "守る").Text);
            Assert.Null(CellSheetLogic.WantBreakLine(st2, p2, b[0], j));
            Assert.Equal(new[] { j - 1, j + 1 }, CellSheetLogic.ViolationPartnerDays(p2, b, 0, j, new[] { "c3" }, new Dictionary<string, IReadOnlyList<string>>()));
        }
        Assert.Equal($"{DayText.Short(st2.StartDate, 1)}・{DayText.Short(st2.StartDate, 3)}の並び {n}→{n} は、この日で途切れています", CellSheetLogic.WantBreakLine(st2, p2, b[0], 2));
        Assert.Null(CellSheetLogic.WantBreakLine(st2, p2, b[0], 6));
    }
}
