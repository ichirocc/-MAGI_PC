using MagiEngine.V6;

namespace MagiApp.ViewModels;

/// <summary>セル編集シートの材料（Android <c>CellEditSheet</c> が画面で組むものを VM に置く＝WinUI 側を薄く保つ）。</summary>
public sealed partial class MagiViewModel
{
    private static IReadOnlyList<string> FamiliesAt(IReadOnlyDictionary<string, IReadOnlyList<string>> m, string key) =>
        m.TryGetValue(key, out var v) ? v : Array.Empty<string>();

    /// <summary>1 行の状態（このセルの族＋c1 の表示アンカー、今のシフトの人員、この職員の今のシフトの回数）。</summary>
    public CellStatus CellStatusFor(int i, int j, Func<string, string> labelOf)
    {
        var st = _state;
        var sched = _currentSchedule;
        if (st is null || sched is null || i < 0 || i >= sched.Length || j < 0 || j >= sched[i].Length) return new CellStatus(CellSeverity.None, "違反なし");
        var fams = CellProblemFamilies(i, j);
        if (Ui.Display is { } d && d.FreshFor(Ui) && d.CellMarkAt(i, j) is var m && m.Families.SequenceEqual(fams))
            return new CellStatus(m.Severity, m.OneLine, m.Cause);
        return CellSheetLogic.StatusLine(st, ScheduleUtil.CachedProblem(st), sched, i, j, fams, labelOf);
    }

    /// <summary>このセルに重なった問題の族（重い順。状態の 1 行・問題の選択が共有）。</summary>
    public IReadOnlyList<string> CellProblemFamilies(int i, int j)
    {
        var sched = _currentSchedule;
        if (sched is null || i < 0 || i >= sched.Length || j < 0 || j >= sched[i].Length) return Array.Empty<string>();
        var cur = sched[i][j];
        return CellSheetLogic.StatusFamilies(
            CellSheetLogic.SheetCellClasses(GridDisplayMarks.DisplayCellClasses(Ui, $"{i},{j}", GridDisplayMarks.C1DisplayMarks(Ui)), C1ShortageAt(i, j) is not null),
            cur >= 0 ? FamiliesAt(Ui.NeedFamilies, $"{cur},{j}") : Array.Empty<string>(),
            cur >= 0 ? FamiliesAt(Ui.CountFamilies, $"{i},{cur}") : Array.Empty<string>());
    }

    /// <summary>
    /// 先頭の直す手が解消する必須違反を「族：場所」で作り <see cref="UiState.TopFixResolved"/> へ。
    /// 盤面と手が前回と同じなら作らない。UI スレッドがある文脈では背景で検査し、読む側は <see cref="CellSheetLogic.TopFixResolvedLabels"/> で鮮度を照合する。
    /// </summary>
    private void RefreshTopFixResolved()
    {
        var ops = Ui.FixSuggestions.FirstOrDefault(f => f.DeltaHard < 0)?.Ops;
        var sch = Ui.Schedule;
        var st = _state;
        if (st is null || ops is null || sch.Count == 0) return;
        if (Ui.TopFixResolved is { } t && t.Matches(ops, sch)) return;
        var names = Ui.StaffNames; var syms = Ui.ShiftSymbols; var labelOf = FamilyLabelOf;
        IReadOnlyList<string> Labels()
        {
            try { return CellSheetLogic.ResolvedHardLabels(st, sch.Select(r => r.ToArray()).ToArray(), ops, names, syms, labelOf); }
            catch (Exception) { return Array.Empty<string>(); }
        }
        if (_uiContext is null) { Ui.TopFixResolved = new TopFixResolved(ops, sch, Labels()); return; }
        _ = Task.Run(Labels).ContinueWith(task => PostToUi(() => Ui.TopFixResolved = new TopFixResolved(ops, sch, task.Result)), TaskScheduler.Default);
    }

    /// <summary>このセルが「足りない側」の族（当日の自分の勤務の人員不足・自分の回数の不足）。セルの問題として赤で出さない。</summary>
    public IReadOnlySet<string> CellShortSideFamilies(int i, int j)
    {
        var sched = _currentSchedule;
        if (sched is null || i < 0 || i >= sched.Length || j < 0 || j >= sched[i].Length || sched[i][j] < 0) return new HashSet<string>();
        var cur = sched[i][j];
        return CellSheetLogic.ShortSideFamilies(FamiliesAt(Ui.NeedFamilies, $"{cur},{j}"), FamiliesAt(Ui.CountFamilies, $"{i},{cur}"));
    }

    /// <summary>足りない側のセルの注意の 1 行（Kotlin CellEditSheet の <c>shortCaution</c>）。足りない側でなければ null。</summary>
    public string? ShortSideCautionFor(int i, int j, string name)
    {
        var shortSide = CellShortSideFamilies(i, j);
        if (shortSide.Count == 0) return null;
        var sched = _currentSchedule!;
        var cur = sched[i][j];
        var sym = cur < Ui.ShiftSymbols.Count ? Ui.ShiftSymbols[cur] : $"{cur}";
        var nDay = sched.Count(r => j < r.Length && r[j] == cur);
        var (lo, _, apt) = StaffCellLimits(i, cur);
        var useLow = shortSide.Contains("low") && lo is not null;
        return CellSheetLogic.ShortSideCaution(name, sym, DayText.Short(Ui.StartDate, j),
            shortSide.Contains("covU") && NeedCellLimits(cur, j) is { } need ? need.Lo - (nDay - 1) : null,
            sched[i].Count(v => v == cur) - 1, useLow ? "下限" : "目標", useLow ? lo : apt);
    }

    /// <summary>セル (i, j) を k にする前の確認（Kotlin CellEditSheet の <c>cellChangeReview</c>＝正式な検査の前後）。盤面が無ければ null。</summary>
    public CellChangeReview? CellChangeReviewFor(int i, int j, int k, Func<string, string> labelOf)
    {
        var st = _state;
        var sched = _currentSchedule;
        if (st is null || sched is null || i < 0 || i >= sched.Length || j < 0 || j >= sched[i].Length) return null;
        var targets = new[] { sched[i][j], k }.Where(x => x >= 0).Distinct().SelectMany(x =>
            new[] { CellSheetLogic.NeedFixTarget(Ui.NeedFamilies, x, j, NeedCellLimits(x, j)), CellSheetLogic.CountFixTarget(Ui.CountViolations, i, x, StaffCellLimits(i, x)) })
            .OfType<FixTarget>().ToList();
        return CellSheetLogic.CellChangeReview(st, sched.Copy2D(), i, j, k, Ui.StaffNames, Ui.ShiftSymbols, StaffCellLimits, NeedCellLimits,
            Ui.ManualPins.Contains($"{i},{j}"), labelOf, targets);
    }

    /// <summary>
    /// 案がセル (i, j) の問題（<paramref name="family"/>＝選んだ族、null＝どれか）を実際に解消するかの判定（Kotlin CellEditSheet の
    /// <c>resolvesAtCell</c> を案ごとに）。今の盤面の報告は 1 回だけ数え、案ごとの結果は覚えておく。盤面が無ければ常に false。
    /// </summary>
    public Func<FixSuggestion, bool> CellResolver(int i, int j, string? family)
    {
        var st = _state;
        var sched = _currentSchedule?.Copy2D();
        if (st is null || sched is null) return _ => false;
        var before = UnifiedViolationChecker.Check(st, sched);
        var memo = new Dictionary<FixSuggestion, bool>(ReferenceEqualityComparer.Instance);
        return s => memo.TryGetValue(s, out var v) ? v : memo[s] = CellSheetLogic.ResolvesAtCell(st, sched, before, s.Ops, i, j, family);
    }

    /// <summary>違反の印が無いセル (i, j) に出す 1 行（前後の日の並びをこの日が途切れさせていればそれを言う）。</summary>
    public string QuietNoteFor(int i, int j)
    {
        var st = _state;
        var sched = _currentSchedule;
        var line = st is null || sched is null || i < 0 || i >= sched.Length || j < 0 || j >= sched[i].Length ? null
            : CellSheetLogic.WantBreakLine(st, ScheduleUtil.CachedProblem(st), sched[i], j);
        return line ?? "このセルに違反はありません";
    }

    /// <summary>同じ違反のもう一方のセルの日（板挟みで他の人の手が無いときの行き先。無ければ空）。</summary>
    public IReadOnlyList<int> ViolationPartnerDaysFor(int i, int j)
    {
        var st = _state;
        var sched = _currentSchedule;
        if (st is null || sched is null || i < 0 || i >= sched.Length || j < 0 || j >= sched[i].Length) return Array.Empty<int>();
        var fams = CellSheetLogic.StatusFamilies(FamiliesAt(Ui.ViolationCellFamilies, $"{i},{j}"), Array.Empty<string>(), Array.Empty<string>());
        return CellSheetLogic.ViolationPartnerDays(ScheduleUtil.CachedProblem(st), sched, i, j, fams, Ui.ViolationCellFamilies);
    }

    /// <summary>巡回の 1 件ずつ（必須違反単位。盤面が無ければ空）。</summary>
    public IReadOnlyList<TourItem> HardViolationItemsFor(Func<string, string> labelOf)
    {
        var st = _state;
        var sched = _currentSchedule;
        if (Ui.Display is { } d && d.FreshFor(Ui)) return d.TourItems;
        return st is null || sched is null ? Array.Empty<TourItem>()
            : CellSheetLogic.HardViolationItems(st, ScheduleUtil.CachedProblem(st), sched, Ui.ViolationCellFamilies, labelOf);
    }

    /// <summary>状態の下の「関連セル: …」（同じ違反のもう一方のセル。必須のセルだけ。無ければ null）。</summary>
    public string? RelatedCellsLineFor(int i, int j, IReadOnlyList<int> partners)
    {
        var st = _state;
        var sched = _currentSchedule;
        return st is null || sched is null ? null : CellSheetLogic.RelatedCellsLine(st, sched, i, partners);
    }

    /// <summary>全部 ⚠ の理由 1 行（無ければ null）。</summary>
    public string? AllRiskReasonFor(int i, int j, ShiftMarks marks)
    {
        var st = _state;
        var sched = _currentSchedule;
        if (st is null || sched is null || i < 0 || i >= sched.Length || j < 0 || j >= sched[i].Length) return null;
        return CellSheetLogic.AllRiskReason(st, ScheduleUtil.CachedProblem(st), sched, i, j, marks, AllowedShiftsFor(i).ToList());
    }

    /// <summary>希望タブの注記＝このセルの希望が必須違反の並びに掛かっているとき（無ければ null）。</summary>
    public string? WishTabInvolvedLineFor(int i, int j)
    {
        if (!Ui.Wishes.TryGetValue($"{i},{j}", out var w) || w < 0 || w >= Ui.ShiftSymbols.Count) return null;
        var fams = CellSheetLogic.StatusFamilies(FamiliesAt(Ui.ViolationCellFamilies, $"{i},{j}"), Array.Empty<string>(), Array.Empty<string>());
        return NextActionGuide.WishTabInvolvedLine(Ui.ShiftSymbols[w], fams);
    }

    /// <summary>セル (i,j) に掛かる期間の制約の不足区間（無ければ null）。</summary>
    public C1Shortage? C1ShortageAt(int i, int j) => Ui.C1Shortages.FirstOrDefault(x => x.Staff == i && j >= x.From && j <= x.To);

    /// <summary>「詳しく」のこのセルの違反（重なった族すべて）。</summary>
    public IReadOnlyList<string> CellDetailLinesFor(int i, int j, Func<string, string> labelOf)
    {
        var st = _state;
        var sched = _currentSchedule;
        if (st is null || sched is null || i < 0 || i >= sched.Length || j < 0 || j >= sched[i].Length) return Array.Empty<string>();
        var cur = sched[i][j];
        var fams = CellSheetLogic.StatusFamilies(
            CellSheetLogic.SheetCellClasses(GridDisplayMarks.DisplayCellClasses(Ui, $"{i},{j}", GridDisplayMarks.C1DisplayMarks(Ui)), C1ShortageAt(i, j) is not null),
            cur >= 0 ? FamiliesAt(Ui.NeedFamilies, $"{cur},{j}") : Array.Empty<string>(),
            cur >= 0 ? FamiliesAt(Ui.CountFamilies, $"{i},{cur}") : Array.Empty<string>());
        return CellSheetLogic.CellDetailLines(st, ScheduleUtil.CachedProblem(st), sched, i, j, fams, labelOf);
    }

    /// <summary>ボタンに出すシフト（誰か 1 人でも担当できるもの）。</summary>
    public IReadOnlyList<int> SheetShifts() =>
        CellSheetLogic.SheetShifts(Ui.ShiftSymbols.Count, Enumerable.Range(0, Ui.StaffNames.Count).Select(AllowedShiftsFor));

    public string StaffCountShortFor(int i)
    {
        var st = _state;
        var sched = _currentSchedule;
        return st is null || sched is null ? "" : CellSheetLogic.StaffCountShort(st, ScheduleUtil.CachedProblem(st), sched, i, Ui.CountFamilies);
    }

    /// <summary>この職員の個人の上限0のシフト（ボタンの「上限0」）。</summary>
    public IReadOnlySet<int> ZeroCapShiftsFor(int i) =>
        _state is { } st ? CellSheetLogic.ZeroCapShifts(ScheduleUtil.CachedProblem(st), i) : new HashSet<int>();

    /// <summary>シフトボタンの印を背景で評価する（取り消しでも空を返す）。</summary>
    public Task<ShiftMarks> ShiftMarksForAsync(int i, int j, CellSeverity severity, CancellationToken ct)
    {
        var st = _state;
        var sched = _currentSchedule?.Copy2D();
        if (st is null || sched is null || i < 0 || i >= sched.Length) return Task.FromResult(ShiftMarks.Empty);
        var cands = AllowedShiftsFor(i);
        return Task.Run(() => CellSheetLogic.EvaluateShiftMarks(st, sched, i, j, severity, cands, () => !ct.IsCancellationRequested), ct);
    }
}
