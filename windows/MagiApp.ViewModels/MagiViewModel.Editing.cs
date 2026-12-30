using System.Collections.Generic;
using System.Linq;
using MagiEngine;
using MagiEngine.Model;
using MagiEngine.V6;

namespace MagiApp.ViewModels;

/// <summary>
/// [フェーズ9] <c>MagiViewModel.kt</c> の移植先——ピース8。
///
/// このファイルが担う範囲: 「盤面を直接編集する」「構造(<see cref="MagiState"/>)を直接編集する」
/// 系の全エディタ・クエリ、およびそれらが共有する構造編集の土台
/// （<see cref="ApplyStructure(MagiState, string)"/>/<see cref="ApplyStructureWithMessage"/>/
/// <see cref="MutateConstraints"/>/<see cref="StructuralEditBlocked"/>/<see cref="EditBlockedNow"/>/
/// <see cref="BusyEditMessage"/>）。
///
/// 含まれる編集面: 勤務表セル(setCell/setCells)・希望反映(applyWishes)・他の案の適用
/// (applyAlternative)・なおし方を見る(shortageFixCandidates)・日別必要人数(needDay)・
/// 個人別回数(staffRange)・グループ単位の回数(groupRange)・希望シフト(wishes)・シフト表示色
/// (colors)・見直し候補メモ(reviewMemo)・制約CRUD(cons1〜cons42s)・年間マスター閲覧(ws1)・
/// 目標の検算(aptBalances)・壁になっている禁止の並びを緩める(relaxForbiddenRule)・
/// 中断バナーの破棄(dismissInterrupted)・設定ミスのワンタップ修正(applySettingFix)。
///
/// 含まれない範囲（後続ピースで移植）: <c>Ws1Result</c> を介する ws1 の追加/改名/削除系
/// （<c>ws1EditShift</c>/<c>ws1AddStaff</c> 等）・
/// 改善提案(<c>findFixSuggestions</c>/<c>applyFixSuggestion</c>)・CSV入出力・
/// 最適化の実行制御(<c>runV6FullOptimize</c>/<c>runSoftPolish</c>/<c>stop</c>)・
/// バックグラウンド実行(<c>runInBackground</c>/<c>applyBgResult</c>)・初期解生成
/// (<c>generateSmartInitial</c>)。
///
/// [_ui.update{it.copy(...)} の置き換え方針] Piece5のクラスKDoc参照——このC#移植では
/// <c>Ui.X = ...;</c> という直接プロパティ代入へ置き換える。
/// </summary>
public sealed partial class MagiViewModel
{
    // ===== グリッド・希望・「他の案」・なおし方を見る =====

    public int[] AllowedShiftsFor(int i)
    {
        var st = _state;
        if (st is null) return System.Array.Empty<int>();
        return ScheduleUtil.CachedProblem(st).CanDoShiftsForStaff(i);   // [3.507.0 同期] UI は担当可否そのもの（上限 0 は最適化器だけが除外）
    }

    /// <summary>職員ごとの担当できるシフト。データ未読込なら空の一覧（Kotlin <c>ConditionsView.allowedByStaff</c>）。</summary>
    public IReadOnlyList<IReadOnlyCollection<int>> AllowedByStaff() =>
        _state is null ? System.Array.Empty<IReadOnlyCollection<int>>() : Enumerable.Range(0, Ui.StaffNames.Count).Select(k => (IReadOnlyCollection<int>)AllowedShiftsFor(k)).ToList();

    /// <summary>入力ガイド（月次/年次の入力手順）用の各項目の件数。</summary>
    public sealed record SetupCounts(
        int Days, int Staff, int Shifts, int Groups,
        int Wishes, int NeedDay, int Constraints, int Ranges, bool Use2);

    public SetupCounts GetSetupCounts()
    {
        var st = _state;
        if (st is null) return new SetupCounts(0, 0, 0, 0, 0, 0, 0, 0, false);
        var cons = st.Cons1.Count + st.Cons2.Count + st.Cons3.Count + st.Cons3n.Count +
            st.Cons3m.Count + st.Cons3mn.Count + st.Cons41.Count + st.Cons42.Count + (st.Cons3w?.Count ?? 0) + (st.ConsGap?.Count ?? 0) + (st.ConsFreeDay?.Count ?? 0) + (st.ConsAllHands?.Count ?? 0) +
            st.Cons41s.Count + st.Cons42s.Count;
        return new SetupCounts(
            st.DayCount, st.StaffCount, st.ShiftCount, st.GroupCount,
            st.Wishes.Count + (st.ExtWishes?.Count ?? 0), st.NeedDay1.Count + st.NeedDay2.Count, cons, st.StaffRange.Count, st.Use2Patterns);   // 拡張希望も登録の有無に数える
    }

    /// <summary>
    /// [phase9 #15] 「今月の作成条件」チェックリストの数値（Kotlin原本 <c>MonthlyChecklistCard</c>）。
    /// WishStaff=希望を 1 件以上持つ職員数。NeedStdOk=need1 が空でないシフトが 1 つ以上。
    /// NeedExceptions=日別必要人数の例外（D6: 明示の例外リストを持つ needDay だけを数える）。Issues=入力診断の件数。
    /// </summary>
    public sealed record MonthlyChecklistView(int StaffN, int WishStaff, bool NeedStdOk, int NeedExceptions, int Issues, WishEntryCounts Entry);

    public MonthlyChecklistView MonthlyChecklist()
    {
        var st = _state;
        if (st is null) return new MonthlyChecklistView(0, 0, false, 0, SettingIssues.FixItems(Ui.SettingIssues).Count, WishEntryCounts.Of(0, System.Array.Empty<string>(), System.Array.Empty<string>()));
        var wishStaff = st.Wishes.Keys
            .Select(key => int.TryParse(key.Split(',')[0], out var i) ? i : -1)
            .Where(i => i >= 0)
            .Distinct()
            .Count();
        var needStdOk = st.Shifts.Any(sh => !string.IsNullOrWhiteSpace(sh.Need1));
        // [3.643.0] 希望の行は登録の有無だけ（拡張希望だけの職員も入力あり）。✓/！の判定はしない。
        return new MonthlyChecklistView(st.StaffCount, wishStaff, needStdOk, NeedDayOverrides().Count, SettingIssues.FixItems(Ui.SettingIssues).Count,
            WishEntryCounts.Of(st.StaffCount, st.Wishes.Keys, Ui.ExtBanned.Keys));
    }

    /// <summary>
    /// [phase9 #16] 「この体制で回るか」（Kotlin原本 <c>StaffingRealityCard</c>）の行。Q=担当できる人数、
    /// D=月間需要人日（Σ日次 lo）、MaxNeed=1日に同時に必要な最大人数。欠勤余裕は Q−MaxNeed（表示側で判定）。
    /// 需要 0 のシフトは含めない。値は <see cref="NeedCellLimits"/>（need1＋日別例外込み）＝チェッカーと同じ実効値。
    /// </summary>
    public sealed record StaffingRealityRow(string Kigou, int Q, int D, int MaxNeed);

    public IReadOnlyList<StaffingRealityRow> StaffingReality()
    {
        var st = _state;
        if (st is null) return System.Array.Empty<StaffingRealityRow>();
        var days = _currentSchedule is { Length: > 0 } sc ? sc[0].Length : st.DayCount;
        var canDo = new int[st.Shifts.Count];
        for (var i = 0; i < st.StaffList.Count; i++)
            foreach (var k in AllowedShiftsFor(i)) if (k >= 0 && k < canDo.Length) canDo[k]++;
        var rows = new List<StaffingRealityRow>();
        for (var k = 0; k < st.Shifts.Count; k++)
        {
            var d = 0; var mx = 0;
            for (var j = 0; j < days; j++)
            {
                var lo = NeedCellLimits(k, j)?.Lo ?? 0;
                d += lo; if (lo > mx) mx = lo;
            }
            if (d == 0) continue;
            rows.Add(new StaffingRealityRow(KigouFormat.ToHankakuKigou(st.Shifts[k].Kigou), canDo[k], d, mx));
        }
        return rows;
    }

    /// <summary>担当外（そのスタッフのグループで担当不可）な希望の件数。希望で上書き時の確認に使う。</summary>
    public int WishOutOfScopeCount()
    {
        var st = _state;
        if (st is null) return 0;
        var p = new Problem(st);
        var n = 0;
        foreach (var (key, k) in st.Wishes)
        {
            var parts = key.Split(',');
            if (!int.TryParse(parts.ElementAtOrDefault(0), out var i)) continue;
            if (i >= 0 && i < p.S && k >= 0 && k < p.K && !p.CanDo(i, k)) n++;
        }
        return n;
    }

    /// <summary>
    /// 希望シフトを勤務表へ上書き反映（Web版の「希望で上書き」相当）。担当外の希望は
    /// <paramref name="includeOutOfScope"/>=true のときのみ反映。Undo・操作ログ付き。
    /// </summary>
    /// <summary>
    /// グループ内の回数をそろえる（<see cref="GroupCountEqualizer"/>、Kotlin <c>equalizeGroupCounts</c>、Android 3.727.115）。
    /// 希望の反映と同じく利用者が押して上書きする操作＝採点で採否を決めない。必須違反は増やさず、個人の下限・上限は外さない。
    /// 月全体の入れ替えを裏で計算する（Android 3.727.118）。
    /// </summary>
    /// <summary>［グループ内の回数をそろえる］の計算中（二重起動を防ぐ）。</summary>
    private bool _equalizeRunning;

    public async Task EqualizeGroupCounts(IReadOnlySet<int>? shifts = null)
    {
        var st = _state;
        if (st is null) return;
        if (OptimizeInFlight()) { Ui.Message = BusyEditMessage(); Ui.MessageIsError = true; return; }
        var sched = _currentSchedule;
        if (sched is null) return;
        // 計算中にもう一度押されたら新しく始めない（同じ盤面から計算が重なるだけ、Android 3.727.133）。黙って捨てず知らせる。
        if (_equalizeRunning) { PostOpNotice(CellSheetLogic.GroupEqualizeBusy, undoable: false); return; }
        var snap = sched.Copy2D();
        PostOpNotice(CellSheetLogic.GroupEqualizeComputing, undoable: false);
        // 焼きなましで数秒〜十数秒かかるので画面を止めない。計算中に勤務表が変わったら当てない。長い走りを足す boost は常に使う（Android の画面と同じ、3.727.165）。
        GroupCountEqualizer.Result r;
        _equalizeRunning = true;
        try { r = await Task.Run(() => GroupCountEqualizer.Apply(st, snap, shifts, boost: true)); }
        finally { _equalizeRunning = false; }
        // 計算中（1〜数秒）に作成が始まっていたら当てない＝作成中の盤面をその場で書き換えない（Android 3.727.125）
        if (OptimizeInFlight() || !ReferenceEquals(_state, st) || !ReferenceEquals(_currentSchedule, sched)
            || Enumerable.Range(0, sched.Length).Any(i => !sched[i].AsSpan().SequenceEqual(snap[i])))
        {
            PostOpNotice(CellSheetLogic.GroupEqualizeStale, undoable: false);
            return;
        }
        ApplyGroupEqualize(st, sched, shifts, r);
    }

    /// <summary>[テストのための差し替え口] 組み直しの持ち時間（秒）。</summary>
    internal double EqualizeResolveSec { get; init; } = CellSheetLogic.GroupEqualizeResolveSec;
    private const string EqualizeResolveJob = "回数をそろえて組み直し";
    /// <summary>[テスト可視性のための追加] 直近の <see cref="EqualizeAndResolve"/> が背後で走らせる Task。</summary>
    internal Task? LastEqualizeResolveTask { get; private set; }

    /// <summary>
    /// ［そろえて組み直す］そろえたあと選んだシフトの各人の回数を固定して CP-SAT で解き直す（<see cref="GroupCountEqualizer.ResolveKeepingCounts"/>、Kotlin <c>equalizeAndResolve</c>）。
    /// 停止は <see cref="Stop"/> で、止めたらそろえる前の盤面へ戻す。対象なし・変化なし・停止・失敗は元に戻すの段を残さない。
    /// </summary>
    public void EqualizeAndResolve(IReadOnlySet<int>? shifts = null)
    {
        if (_state is not { } st0 || _currentSchedule is not { } sched0) return;
        if (_equalizeRunning) { PostOpNotice(CellSheetLogic.GroupEqualizeBusy, undoable: false); return; }
        if (RunBlockedByInFlight("回数をそろえて組み直す")) return;
        if (!EnsureValidForRun(st0, sched0, "回数をそろえて組み直す")) return;
        var which = shifts is null ? "全シフト" : string.Join("・", shifts.OrderBy(k => k).Select(k => k < st0.Shifts.Count ? st0.Shifts[k].Kigou : k.ToString()));
        var ui0 = KeepUi();
        var result0 = _resultSchedule;
        PushUndo();
        Ui.MessageIsError = false;
        Ui.Equalizing = true;
        Ui.Running = true;
        Ui.ElapsedMs = 0;   // 前の作成の経過を 1 拍見せない
        Ui.Message = CellSheetLogic.GroupEqualizeResolving;
        var startMs = NowMs();
        var boardToken = BeginBoardJob(EqualizeResolveJob, engineRun: true);
        LogOp("I", $"回数をそろえて組み直す 開始（{which}・ブースト・そろえたあとの組み直しは最大{(int)CellSheetLogic.GroupEqualizeResolveSec}秒）");
        var cts = new CancellationTokenSource();
        _job = cts;
        LastEqualizeResolveTask = EqualizeAndResolveCoreAsync(st0, sched0, result0, ui0, shifts, which, boardToken, cts.Token);
        StartRunClock(LastEqualizeResolveTask, startMs);
    }

    private async Task EqualizeAndResolveCoreAsync(MagiState st0, int[][] sched0, int[][]? result0, UiBefore ui0, IReadOnlySet<int>? shifts, string which, int boardToken, CancellationToken ct)
    {
        // 当てなかった・止めた・失敗したときは押す前へ戻す（下書きづくりの停止・失敗と同じ RollbackBoardCommit）。返事は、戻した盤面を数え直してから出す（押したときに走っていた検査は BeginBoardJob が取り消している）。
        async Task GiveBack(string text, bool isError = false)
        {
            RollbackBoardCommit(st0, sched0, result0, ui0);
            try
            {
                var rep = await Task.Run(() => UnifiedViolationChecker.Check(st0, sched0));
                await PushReportAsync(st0, sched0, rep, nonCancellable: true, transform: ui => { ui.MessageIsError = isError; ui.Message = text; });
            }
            catch (Exception)
            {
                Ui.MessageIsError = isError;
                Ui.Message = text;
            }
        }

        var terminalLogged = false;
        try
        {
            var eq = await Task.Run(() => GroupCountEqualizer.Apply(st0, sched0.Copy2D(), shifts, boost: true, shouldStop: () => ct.IsCancellationRequested), ct);
            ct.ThrowIfCancellationRequested();
            if (eq.NoTarget)
            {
                await GiveBack(CellSheetLogic.GroupEqualizeUnchangedText(noTarget: true, resolved: false));
                LogOp("I", $"回数をそろえて組み直す 完了（{which}）: そろえる対象なし（組み直しなし）");
                terminalLogged = true;
                return;
            }
            var threads = Math.Clamp(Environment.ProcessorCount - 1, 1, 7);
            var res = await Task.Run(() => GroupCountEqualizer.ResolveKeepingCounts(st0, eq.Schedule, shifts, EqualizeResolveSec, threads, shouldStop: () => ct.IsCancellationRequested), ct);
            ct.ThrowIfCancellationRequested();
            var finalSched = (res?.Board ?? eq.Schedule).Copy2D();
            // 固定する回数が無くて走らせなかった（Ran=false）ときは「組み直しました」と言わない。
            var ranResolve = res?.Ran == true;
            var unfixed = ranResolve ? res!.UnfixedStaff : 0;
            var unfixedLog = unfixed > 0 ? $"・空きマスで回数を固定しない {unfixed}人" : "";
            var before0 = ScheduleUtil.NormalizeSchedule(sched0, ScheduleUtil.CachedProblem(st0));
            // 何も変わらなかったら当てない＝「組み直しました X→X」と空の元に戻す段を残さない。
            if (Enumerable.Range(0, before0.Length).All(i => finalSched[i].AsSpan().SequenceEqual(before0[i])))
            {
                await GiveBack(CellSheetLogic.GroupEqualizeUnchangedText(noTarget: false, resolved: ranResolve, unfixedStaff: unfixed));
                LogOp("I", $"回数をそろえて組み直す 完了（{which}）: 変化なし（" +
                    (res is null ? "CP-SAT が使えない" : !res.Ran ? "固定する回数が無いため組み直しなし" : $"採った部分 {res.Accepted}・{res.WallMs / 1000}秒{unfixedLog}") + "）");
                terminalLogged = true;
                return;
            }
            // 結果の文の違反の前後の「前」は押す前の勤務表（そろえた直後にすると、そろえる段で増えた分が消える）。
            var (beforeReport, finalReport) = await Task.Run(() => (UnifiedViolationChecker.Check(st0, before0), UnifiedViolationChecker.Check(st0, finalSched)), ct);
            static int EmptyCells(int[][] b) => b.Sum(r => r.Count(v => v < 0));
            _currentSchedule = finalSched;
            _resultSchedule = finalSched;
            _state = st0.WithSchedule(finalSched);
            AutoSave();
            // 組み直しを走らせなかった回は、そろえるだけと同じ＝自動作成の印を付けない。
            await PushReportAsync(_state ?? st0, finalSched, finalReport, runLabel: ranResolve ? "回数をそろえて組み直す" : null, transform: ui =>
            {
                ui.MessageIsError = false;
                ui.HasResult = true;
                ui.RelaxedBoard = false;
                ui.RanBeforeEdit = !ranResolve && (ui.EngineRan || ui.RanBeforeEdit);
                ui.EngineRan = ranResolve;
                ui.KeptPrevious = false;
                ui.Message = res is { Ran: false } ? CellSheetLogic.GroupEqualizeSkippedResolveText(eq.Swaps)
                    : CellSheetLogic.GroupEqualizeResolveText(eq.Swaps, beforeReport, finalReport, res is not null, unfixed, EmptyCells(before0) - EmptyCells(finalSched));
            }, ct: ct);
            LogOp("I", $"回数をそろえて組み直す 完了（{which}）: 入れ替え {eq.Swaps}件（グループ内の偏り {eq.SpreadBefore}→{eq.SpreadAfter}）・押す前の合計 {beforeReport.Total}・" +
                (res is null ? "CP-SAT が使えないため組み直しなし" : !res.Ran ? "固定する回数が無いため組み直しなし"
                    : $"組み直し 合計 {res.Before.Total}→{res.After.Total}・重み {(int)res.Before.WeightedScore}→{(int)res.After.WeightedScore}（採った部分 {res.Accepted}・{res.WallMs / 1000}秒）{unfixedLog}") +
                $" 必須={finalReport.Hard}");
            terminalLogged = true;
        }
        catch (OperationCanceledException)
        {
            await GiveBack(CellSheetLogic.GroupEqualizeResolveStopped);
            LogOp("I", "回数をそろえて組み直す 停止: そろえる前の勤務表へ戻した");
            terminalLogged = true;
            throw;
        }
        catch (Exception e)
        {
            LogOp("W", $"回数をそろえて組み直す 失敗: {e.GetType().Name}: {e.Message}");
            terminalLogged = true;
            await GiveBack(CellSheetLogic.GroupEqualizeResolveFailed, isError: true);
        }
        finally
        {
            if (!terminalLogged) LogOp("W", "回数をそろえて組み直す 終了: 完了・停止・失敗のいずれも記録されませんでした");
            Ui.Equalizing = false;   // 段階を閉じる前に下ろす＝次の作成が組み直しの語・枠で始まらない
            EndBoardJob(boardToken);
            if (Ui.Running) Ui.Running = false;
        }
    }

    private void ApplyGroupEqualize(MagiState st, int[][] sched, IReadOnlySet<int>? shifts, GroupCountEqualizer.Result r)
    {
        if (r.Swaps == 0) { PostOpNotice(r.NoTarget ? CellSheetLogic.GroupEqualizeNoTarget : CellSheetLogic.GroupEqualizeNone, undoable: false); return; }
        PushUndo();
        for (var i = 0; i < sched.Length; i++) for (var j = 0; j < sched[i].Length; j++) sched[i][j] = r.Schedule[i][j];
        _currentSchedule = sched;
        _state = st.WithSchedule(sched);
        AutoSave();
        var which = shifts is null ? "全シフト" : string.Join("・", shifts.OrderBy(k => k).Select(k => k < st.Shifts.Count ? st.Shifts[k].Kigou : k.ToString()));
        LogOp("I", $"グループ内の回数をそろえる（{which}）: 入れ替え {r.Swaps}件（グループ内の偏り {r.SpreadBefore}→{r.SpreadAfter}）");
        Ui.MessageIsError = false;
        Ui.HasResult = true;
        Ui.RanBeforeEdit = Ui.EngineRan || Ui.RanBeforeEdit;
        Ui.EngineRan = false;
        Ui.RelaxedBoard = false;
        Ui.Schedule = sched.Select(row => (IReadOnlyList<int>)row.ToList()).ToList();
        PostOpNotice(CellSheetLogic.GroupEqualizeDoneText(r.Swaps));
        RefreshCheck();
    }

    public void ApplyWishes(bool includeOutOfScope)
    {
        var st = _state;
        if (st is null) return;
        // [外部レビューH2] setCell/setCells/applyFixSuggestion と同じ理由で、ここも currentSchedule を
        //   直接書き換える＝running中は最適化ジョブの sched0 と同一参照のため良化採用時に上書き消失
        //   しうる。編集は必ず4入口(setCell/setCells/applyWishes/applyFixSuggestion)を通るガード対象。
        if (OptimizeInFlight()) { Ui.Message = BusyEditMessage(); Ui.MessageIsError = true; return; }
        var sched = _currentSchedule;
        if (sched is null) return;
        var p = new Problem(st);
        // [Android 3.592.0] SetCells と同様、実際に変更する1件目でだけ積む（変更0件で空の段と通知を出さない）。
        var first = true;
        var applied = 0;
        var oos = 0;
        foreach (var (key, k) in st.Wishes)
        {
            var parts = key.Split(',');
            if (!int.TryParse(parts.ElementAtOrDefault(0), out var i)) continue;
            if (!int.TryParse(parts.ElementAtOrDefault(1), out var j)) continue;
            if (i < 0 || i >= p.S || j < 0 || j >= p.T || k < 0 || k >= p.K) continue;
            var can = p.CanDo(i, k);
            if (!can && !includeOutOfScope) continue;
            if (p.Pinned(i, j)) continue;   // [#41] 手動固定は希望より強い（一括の反映でも書かない）
            if (i < sched.Length && j < sched[i].Length && sched[i][j] != k)
            {
                if (first) { PushUndo(); first = false; }
                sched[i][j] = k;
                applied++;
                if (!can) oos++;
            }
        }
        if (applied == 0) return;
        _currentSchedule = sched;
        _state = st.WithSchedule(sched);
        AutoSave();
        var note = oos > 0 ? $"（担当外 {oos}件含む）" : "";
        LogOp(oos > 0 ? "W" : "I", $"希望を勤務表へ反映 {applied}件{note}");
        Ui.MessageIsError = false;
        Ui.HasResult = true;
        Ui.RanBeforeEdit = Ui.EngineRan || Ui.RanBeforeEdit;
        Ui.EngineRan = false;
        Ui.RelaxedBoard = false;
        Ui.Schedule = sched.Select(row => (IReadOnlyList<int>)row.ToList()).ToList();
        PostOpNotice($"希望を反映: {applied}件{note}");
        RefreshCheck();
    }

    private IReadOnlyList<int[][]> _alternativeScheds = System.Array.Empty<int[][]>();

    /// <summary>Kotlin <c>setObjectiveMethod</c> の移植: 今の盤面・設定で作った案だけ、新しい方式で比べ直す。</summary>
    private void RecheckAlternativesForMethod()
    {
        if (_state is not { } st || _currentSchedule is not { } sc || _alternativeScheds.Count == 0) return;
        if (_altBoardKey != BoardKey(sc) || _altStateKey != StateKey(st)) return;
        _ = CaptureAlternatives(_alternativeScheds);
    }
    /// <summary>[Android 3.529.0] 案を計算した（適用後は適用した）盤面/設定の指紋。0=未計算。</summary>
    private long _altBoardKey;
    private long _altStateKey;

    /// <summary>
    /// 直近の並列最適化で得た「他の案」を取り込み、サマリをUIへ反映。
    /// [3.335.0/外部レビュー P1] 「他の案」は可変 static でなく <c>HandleOptimize</c> の返り値から
    /// 受け取る（実行が重なると static は新しい実行の値に置き換わり、別の実行の候補を掴み得た）。
    /// </summary>
    internal async System.Threading.Tasks.Task CaptureAlternatives(IReadOnlyList<int[][]> source, System.Threading.CancellationToken ct = default)
    {
        var st = _state;
        if (st is null) return;
        var source2 = source.Select(a => a.Copy2D()).ToList();
        _altBoardKey = _currentSchedule is { } cur ? BoardKey(cur) : 0L;
        _altStateKey = StateKey(st);
        // [Main負荷回避] 他案（最大3件）の違反チェックは同期CPU → Default で実行してから反映。
        var curNow = _currentSchedule?.Copy2D();
        var labelOf = FamilyLabelOf;
        var (alts, rows) = await System.Threading.Tasks.Task.Run(() =>
        {
            var curRep = curNow is null ? null : UnifiedViolationChecker.Check(st, curNow);
            // [Android 同名、docs/seesaw.md §6.4] 必須の件数が今と同じ案は「どの項目も同じか少ない」→「交換になる」→ ほかの順に並べ、交換の説明を添える。
            var reps = source2.Select(s => UnifiedViolationChecker.Check(st, s)).ToList();
            var order = Enumerable.Range(0, source2.Count).OrderBy(k =>
                curRep is null || reps[k].Hard != curRep.Hard ? 2
                : CellSheetLogic.AltTradeOf(curRep.Breakdown, reps[k].Breakdown) switch { CellSheetLogic.AltTrade.DOMINATES => 0, CellSheetLogic.AltTrade.TRADE => 1, _ => 2 }).ToList();
            var sorted = order.Select(k => source2[k]).ToList();
            var marks = curRep is null ? null : CellSheetLogic.AltEdgeMarks(curRep.Hard, curRep.Breakdown, order.Select(k => (reps[k].Hard, (IReadOnlyDictionary<string, int>)reps[k].Breakdown)).ToList(), labelOf);
            var rs = order.Select((k, idx) =>
            {
                var rep = reps[k];
                var worse = curRep is not null && UnifiedViolationChecker.BetterReport(curRep, rep);
                var trade = curRep is not null && rep.Hard == curRep.Hard ? CellSheetLogic.AltTradeLine(curRep.Breakdown, rep.Breakdown, labelOf) : null;
                return (Text: CellSheetLogic.AlternativeSummary(idx + 1, AnalysisTriage.HardText(rep.Breakdown, rep.Hard), curRep?.Hard, rep.Hard, worse, curRep is not null && UnifiedViolationChecker.BetterReport(rep, curRep), trade), Worse: worse,
                    Line: curRep is null ? null : CellSheetLogic.AltLineOf(curRep.Hard, curRep.Breakdown, rep.Hard, rep.Breakdown, labelOf) with { Mark = marks![idx] });
            }).ToList();
            return (sorted, rs);
        });
        ct.ThrowIfCancellationRequested();
        _alternativeScheds = alts;
        Ui.Alternatives = rows.Select(r => r.Text).ToList();
        Ui.AlternativesWorse = rows.Select(r => r.Worse).ToList();
        Ui.AlternativeLines = rows.All(r => r.Line is not null) ? rows.Select(r => r.Line!).ToList() : System.Array.Empty<CellSheetLogic.AltLine>();
        Ui.AlternativeApplied = -1;
    }

    /// <summary>「他の案」を勤務表へ適用（Undo・操作ログ付き）。</summary>
    public void ApplyAlternative(int i)
    {
        var st = _state;
        if (st is null) return;
        // [外部レビューH2] applyWishes と同根＝currentSchedule/state を running 中に直接差し替えると
        //   最適化ジョブの完了時上書きと衝突しうる。
        if (OptimizeInFlight()) { Ui.Message = BusyEditMessage(); Ui.MessageIsError = true; return; }
        if (i < 0 || i >= _alternativeScheds.Count) return;
        var sch = _alternativeScheds[i].Copy2D();
        // [Android 3.529.0] 案を計算した後に盤面/設定が変わっていれば拒否（職員数・期間の違いもここで弾ける）。
        var curSched = _currentSchedule;
        if (_altBoardKey != 0L && curSched is not null && (_altBoardKey != BoardKey(curSched) || _altStateKey != StateKey(st)))
        {
            _alternativeScheds = System.Array.Empty<int[][]>();
            Ui.Alternatives = System.Array.Empty<string>();
            Ui.AlternativeLines = System.Array.Empty<CellSheetLogic.AltLine>();
            Ui.MessageIsError = true;
            Ui.Message = "その後に勤務表か設定が変わったため、この案は適用できません。案をもう一度作ってください";
            LogOp("W", $"他の案 {i + 1}: 案の計算後に盤面/設定が変わったため適用せず");
            return;
        }
        // 案は盤面まるごと（差分ではない）＝適用後も残りの案へ切り替えられる。PushUndo() が外した一覧を戻し、
        //   指紋を適用後の盤面へ付け替える（この後に手編集が入れば PushUndo でまた外れる）。
        var keptAlts = _alternativeScheds;
        var keptSummaries = Ui.Alternatives;
        var keptLines = Ui.AlternativeLines;
        PushUndo();
        _boardReplaceRev++;
        _currentSchedule = sch;
        _resultSchedule = sch;
        _state = st.WithSchedule(sch);
        _alternativeScheds = keptAlts;
        _altBoardKey = BoardKey(sch);
        Ui.Alternatives = keptSummaries;
        Ui.AlternativeLines = keptLines;
        Ui.AlternativeApplied = i;
        // 表示の盤面は内部と同時に差し替える（再検査が失敗しても画面と次の操作の対象が食い違わない、UI-02）。
        Ui.Schedule = sch.Select(row => (IReadOnlyList<int>)row.ToList()).ToList();
        Ui.MessageIsError = false;
        Ui.Message = $"他の案 {i + 1} を適用（違反数を再計算中…）";
        AutoSave();
        RecheckReplaced(st, sch, $"他の案 {i + 1}");
    }

    /// <summary>盤面をまるごと差し替える（元に戻せる）。最適化中でないことは呼び出し側が確かめる。</summary>
    internal void ReplaceBoard(MagiState st, int[][] sch, string label)
    {
        if (!PushUndo()) return;
        _boardReplaceRev++;
        _currentSchedule = sch;
        _resultSchedule = sch;
        _state = st.WithSchedule(sch);
        Ui.Schedule = sch.Select(row => (IReadOnlyList<int>)row.ToList()).ToList();
        Ui.MessageIsError = false;
        Ui.Message = $"{label} を適用（違反数を再計算中…）";
        AutoSave();
        RecheckReplaced(st, sch, label);
    }

    private void RecheckReplaced(MagiState st, int[][] sch, string label)
    {
        // [Android 3.475.0] 再検査は _checkSeq と _checkCts に乗せる＝案1→案2 と続けて押したとき、先の案の報告で上書きしない（診断を待っている間も）。
        var seq = ++_checkSeq;
        _checkCts?.Cancel();
        var cts = new System.Threading.CancellationTokenSource();
        _checkCts = cts;
        LastApplyAlternativeTask = RecheckReplacedCoreAsync(label, sch, st, seq, cts.Token);
    }

    /// <summary>[テスト可視性のための追加] <see cref="ApplyAlternative"/> と <see cref="ReplaceBoard"/> が起動する背景再チェック。</summary>
    internal System.Threading.Tasks.Task? LastApplyAlternativeTask { get; private set; }

    private async System.Threading.Tasks.Task RecheckReplacedCoreAsync(string label, int[][] sch, MagiState fallbackSt, long seq, System.Threading.CancellationToken ct)
    {
        // [3.392.0] 盤面は呼出元で既に差し替わっている。ここが例外で落ちると報告だけ届かず
        //   「盤面は変わったのに違反数は前の案のまま」になるので、必ず理由を残す。
        try
        {
            var rep = await System.Threading.Tasks.Task.Run(() => UnifiedViolationChecker.Check(_state ?? fallbackSt, sch));
            if (seq != _checkSeq) return;
            await PushReportAsync(_state ?? fallbackSt, sch, rep, transform: ui =>
            {
                ui.MessageIsError = false;
                ui.HasResult = true;
                ui.EngineRan = true;
                ui.RanBeforeEdit = false;
                ui.RelaxedBoard = false;
                ui.KeptPrevious = false;
                ui.Message = $"{label} を適用しました: {AnalysisTriage.ReportCountsText(rep.Breakdown)}";
            }, ct: ct);
            LogOp("I", $"{label} を適用 必須={rep.Hard} 合計={rep.Total}");
        }
        catch (System.OperationCanceledException) { throw; }
        catch (System.Exception e)
        {
            LogOp("W", $"{label} の適用後の再チェックに失敗: {e.GetType().Name}（盤面は適用済み・違反数は古い可能性）");
            Ui.MessageIsError = true;
            Ui.Message = $"{label} を適用しました。違反数の再計算に失敗したため、表示の違反数は未確認です（{FailureWords.Of(e, FailureKind.Engine)}）。設定タブの「詳細設定」にある「問題がないか調べる」で数え直せます";
        }
    }

    /// <summary>Set a specific shift in a cell (bottom-sheet picker).</summary>
    /// <summary>
    /// 盤面に書けるシフト index か（-1＝未割当は可、それ以外は 0..Shifts.Count-1）。SetCell/SetCells の共通ガード。
    /// 旧: 上限を見ておらず、古い UI イベントや提案からの範囲外 index が自動保存まで通り、再検査で初めて失敗していた。
    /// </summary>
    private bool RejectUnknownShift(MagiState st, int shift)
    {
        if (shift >= -1 && shift < st.Shifts.Count) return false;
        Ui.MessageIsError = true;
        Ui.Message = "選んだシフトが今の設定にないため、勤務表は変えていません。もう一度開いて選び直してください";
        return true;
    }

    public void SetCell(int i, int j, int shift)
    {
        var st = _state;
        if (st is null) return;
        // [監査(未レビュー領域再監査) 実バグ修正] running中は currentSchedule が最適化ジョブの sched0 と
        //   同一の配列参照＝ここで in-place 変更すると、完了時の baseReport(旧盤面基準)と食い違うか、
        //   良化採用時に編集が無言で上書き消失する。ジョブ完了まで編集を拒否する。
        if (OptimizeInFlight()) { Ui.Message = BusyEditMessage(); Ui.MessageIsError = true; return; }
        var sched = _currentSchedule;
        if (sched is null) return;
        if (i < 0 || i >= sched.Length || j < 0 || j >= sched[i].Length) return;
        if (RejectUnknownShift(st, shift)) return;
        if (sched[i][j] == shift) return;
        var before = sched[i][j];
        PushUndo();
        sched[i][j] = shift;
        _currentSchedule = sched;
        _state = st.WithSchedule(sched).WithPinsFollowing(new[] { (i, j) }, shift);
        AutoSave();
        var staffName = i >= 0 && i < st.StaffList.Count ? st.StaffList[i].Name : i.ToString();
        var shiftKigou = shift >= 0 && shift < st.Shifts.Count ? st.Shifts[shift].Kigou : shift.ToString();
        Ui.MessageIsError = false;
        Ui.HasResult = true;
        Ui.RanBeforeEdit = Ui.EngineRan || Ui.RanBeforeEdit;
        Ui.EngineRan = false;
        Ui.RelaxedBoard = false;
        Ui.Schedule = sched.Select(row => (IReadOnlyList<int>)row.ToList()).ToList();
        Ui.OpNotice = new OpNotice(++_opNoticeSeq, CellSheetLogic.CellChangedMessage(staffName, st.StartDate, j, shiftKigou), _undoStack.Last?.Value.Serial ?? 0L);
        LogOp("I", OpLogText.CellChangeLine(OpNm(i), DayText.Short(st.StartDate, j), before < 0 ? OpLogText.EmptyCell : OpSy(before), OpSy(shift)));
        RefreshCheck();
    }

    /// <summary>[#41] セル (i,j) の手動固定を付ける（いまの値で）／外す。採点は変わらないので検査は回さない。元に戻すで付け外しと値が一緒に戻る。</summary>
    public void TogglePin(int i, int j)
    {
        var st = _state;
        if (st is null) return;
        if (OptimizeInFlight()) { Ui.Message = BusyEditMessage(); Ui.MessageIsError = true; return; }
        var sched = _currentSchedule;
        if (sched is null) return;
        if (i < 0 || i >= sched.Length || j < 0 || j >= sched[i].Length) return;
        var cur = sched[i][j];
        if (cur < 0 || cur >= st.ShiftCount) return;
        var on = st.PinAt(i, j) is null;
        PushUndo();
        var ns = st.WithSchedule(sched).TogglePin(i, j, cur);
        var pinHint = on ? CellSheetLogic.PinRegisterHint(Array.IndexOf(ScheduleUtil.CachedProblem(st).CanDoShiftsForStaff(i), cur) >= 0, FamiliesAt(Ui.ViolationCellFamilies, $"{i},{j}")) : "";
        _state = ns;
        AutoSave();
        Ui.MessageIsError = false;
        ApplyWishDisplay(ns);
        Ui.OpNotice = new OpNotice(++_opNoticeSeq, $"{OpNm(i)}さん {DayText.Short(st.StartDate, j)} を" +
            (!on ? "手動固定を外しました" : pinHint.Length == 0 ? "手動固定しました（自動では変更しません）" : $"手動固定しました。{pinHint}"),
            _undoStack.Last?.Value.Serial ?? 0L);
        LogOp("I", $"{(on ? "手動固定" : "手動固定を外す")}: {OpNm(i)} {j + 1}日 {OpSy(cur)}");
        ForbiddenDiagAfterPin(ns, sched);
    }

    /// <summary>[プロ一括編集] 複数セル(i,j)を1シフトへ一括設定。Undoは1回・再チェックも1回（keep-best互換）。</summary>
    public void SetCells(IEnumerable<(int I, int J)> cells, int shift)
    {
        var st = _state;
        if (st is null) return;
        if (OptimizeInFlight()) { Ui.Message = BusyEditMessage(); Ui.MessageIsError = true; return; }
        var sched = _currentSchedule;
        if (sched is null) return;
        if (RejectUnknownShift(st, shift)) return;
        var changed = 0;
        var first = true;
        var staffSet = new SortedSet<int>(); var daySet = new SortedSet<int>();
        foreach (var (i, j) in cells)
        {
            if (i < 0 || i >= sched.Length || j < 0 || j >= sched[i].Length) continue;
            if (sched[i][j] == shift) continue;
            if (first) { PushUndo(); first = false; }
            sched[i][j] = shift;
            changed++;
            staffSet.Add(i); daySet.Add(j);
        }
        if (changed == 0) return;
        _currentSchedule = sched;
        _state = st.WithSchedule(sched).WithPinsFollowing(cells.Select(c => (c.I, c.J)), shift);
        AutoSave();
        var shiftKigou = shift >= 0 && shift < st.Shifts.Count ? st.Shifts[shift].Kigou : shift.ToString();
        Ui.MessageIsError = false;
        Ui.HasResult = true;
        Ui.RanBeforeEdit = Ui.EngineRan || Ui.RanBeforeEdit;
        Ui.EngineRan = false;
        Ui.RelaxedBoard = false;
        Ui.Schedule = sched.Select(row => (IReadOnlyList<int>)row.ToList()).ToList();
        var who = staffSet.Count == 1 ? $"{(staffSet.Min < st.StaffList.Count ? st.StaffList[staffSet.Min].Name : $"職員{staffSet.Min + 1}")}さん"
            : staffSet.Count == st.StaffCount ? "全員"
            : $"{staffSet.Count}人";
        // 曜日を選んだ一括は飛び飛びの日＝範囲で書くと間の日まで変えたように読めるので日数で言う。
        var days = daySet.Max - daySet.Min + 1 == daySet.Count ? DayText.Range(st.StartDate, daySet.Min, daySet.Max) : $"{daySet.Count}日分";
        PostOpNotice($"{who} {days} の {changed}マスを {shiftKigou} に一括変更しました");
        LogOp("I", OpLogText.CellsChangeLine(changed, OpSy(shift)));
        RefreshCheck();
    }

    /// <summary>[operator_ux §5] 「なおし方を見る」用：ある不足枠(日×シフト)に1タップで入れられる候補職員（判定は <see cref="CellSheetLogic.ShortageCandidates"/>）。</summary>
    public IReadOnlyList<FixCandidate> ShortageFixCandidates(int dayIndex, int shiftIndex)
    {
        var st = _state;
        if (st is null) return System.Array.Empty<FixCandidate>();
        var sched = _currentSchedule;
        if (sched is null) return System.Array.Empty<FixCandidate>();
        return CellSheetLogic.ShortageCandidates(st, new Problem(st), sched, dayIndex, shiftIndex, ScheduleUtil.RestShiftIndex(st));   // [監査A5] 休は記号解決
    }

    /// <summary>不足枠の候補を 1 セルの変更案として確認の画面へ（直接は書かない＝指紋照合・FixApplyGate・INV-03 を通す）。</summary>
    public void PreviewShortageCandidate(int staff, int dayIndex, int shiftIndex, string label)
    {
        var st = _state;
        var sched = _currentSchedule;
        if (st is null || sched is null) return;
        var target = NeedCellLimits(shiftIndex, dayIndex) is { } need ? new FixTarget(null, shiftIndex, dayIndex, need.Lo, true, "必要人数") : null;
        var s = V6PortAnalyzer.EvaluatedSuggestion(st, sched, FixKind.Change, new[] { new FixCell(staff, dayIndex, shiftIndex) }, label);
        PreviewFixSuggestion(s, BoardKey(sched), StateKey(st), target);
    }

    /// <summary>[3.642.0/UX監査 高1 → 3.644.0/UX-03] 不足枠を玉突き（複数人の入替）で埋める手順を求め、当てる<b>前</b>に一覧（だれの・どの日の・何→何）を
    /// <see cref="UiState.ChainPreview"/> として見せる。手順は分析と同じ <c>findCovUChain</c>、当てるのは <see cref="ApplyChainPreview"/>＝
    /// <see cref="ApplyFixSuggestion"/>（指紋照合・FixApplyGate・Undo）を通る。玉突きの実在を確かめた枠（ChainVerified）でだけ呼ぶ。
    /// Kotlin原本 <c>prepareShortageChainFix</c> の移植。</summary>
    public void PrepareShortageChainFix(int dayIndex, int shiftIndex, string label)
    {
        var st = _state;
        if (st is null) return;
        var sched = _currentSchedule;
        if (sched is null) return;
        if (OptimizeInFlight()) { Ui.Message = BusyEditMessage(); Ui.MessageIsError = true; return; }
        var snap = sched.Copy2D();
        _fixBoardKey = BoardKey(snap);
        _fixStateKey = StateKey(st);
        var p = ScheduleUtil.CachedProblem(st);
        Ui.MessageIsError = false;
        var slot = $"{DayText.Full(st.StartDate, dayIndex)} の「{KigouFormat.ToHankakuKigou(shiftIndex >= 0 && shiftIndex < st.Shifts.Count ? st.Shifts[shiftIndex].Kigou : "")}」";
        Ui.Message = $"{slot} を複数人の入れ替えで埋める手順を探しています…";
        LastPrepareChainFixTask = PrepareShortageChainFixCoreAsync(st, p, snap, shiftIndex, dayIndex, label, slot);
    }

    /// <summary>[テスト可視性のための追加] 直近の <see cref="PrepareShortageChainFix"/> が背後で走らせる Task。</summary>
    internal Task? LastPrepareChainFixTask { get; private set; }

    private async Task PrepareShortageChainFixCoreAsync(MagiState st, Problem p, int[][] snap, int k, int j, string label, string slot)
    {
        var s = await Task.Run(() => V6PortAnalyzer.ChainFixSuggestion(st, p, snap, k, j, label))
            .ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.ForceYielding);   // FindFixSuggestionsCoreAsync と同じ理由
        if (s is null)
        {
            Ui.MessageIsError = true;
            Ui.Message = $"{slot} を埋める入れ替えの手順が見つかりませんでした。「変更案を探す」で探し直してください";
            return;
        }
        var target = new ChainTarget(ConsultList.IsoDate(Ui.StartDate, j) ?? "", k >= 0 && k < Ui.ShiftSymbols.Count ? Ui.ShiftSymbols[k] : "", label,
            BoardKey: BoardKey(snap), StateKey: StateKey(st));
        OpenPreview(s, snap, st, target, fixTarget: NeedCellLimits(k, j) is { } need ? new FixTarget(null, k, j, need.Lo, true, "必要人数") : null);
    }

    /// <summary>確認の画面を組み立てる 1 か所（候補・玉突き・案の一覧の 3 経路、Kotlin <c>openPreview</c>）。目的・対象の数の変化・前後の 1 行は
    /// <see cref="ChainFixPreview.FillPreview"/> が埋める。</summary>
    private void OpenPreview(FixSuggestion s, int[][] snap, MagiState st, ChainTarget target, string? purpose = null, IReadOnlyList<string>? effect = null,
        bool fromList = false, string? focusKey = null, FixTarget? fixTarget = null, bool globalPolish = false)
    {
        var basePreview = ChainFixPreview.Of(s, snap, Ui.StaffNames, Ui.ShiftSymbols, Ui.StartDate, st.Shifts.Select(sh => sh.Name).ToList(), Ui.Wishes, Ui.StaffIds, Ui.StaffGroupSymbols) with
        {
            Target = target, Purpose = purpose, Effect = effect ?? Array.Empty<string>(), FromList = fromList, FocusKey = focusKey, FixTarget = fixTarget,
            GlobalPolish = globalPolish, NewHard = CellSheetLogic.NewHardKeys(st, snap, s.Ops),
        };
        Ui.ChainPreview = ChainFixPreview.FillPreview(basePreview, snap.Select(r => (IReadOnlyList<int>)r).ToList(), Ui.ShiftSymbols, Ui.StartDate, Ui.StaffNames);
        NotePreviewOpened(s.Label);
    }

    /// <summary>一覧で確認した入替を当てる（案を出したときの盤面か設定が今と違えば <see cref="ApplyFixSuggestion"/> が断る）。</summary>
    public void ApplyChainPreview()
    {
        var p = Ui.ChainPreview;
        if (p is null) return;
        // 指紋の無い案は全体の指紋へ落とさず断る（fromPreview）。断られたら確認の画面は残し、理由を先頭に出す（Kotlin 3.690.0）。
        if (ApplyFixSuggestion(p.Suggestion, p.Target?.BoardKey ?? 0L, p.Target?.StateKey ?? 0L, p.FocusKey, p.FixTarget, fromPreview: true, globalPolish: p.GlobalPolish)) Ui.ChainPreview = null;
        else Ui.ChainPreview = p with { ApplyError = Ui.Message };
    }

    /// <summary><paramref name="afterConsult"/>＝相談に残してから閉じた（「今は変更しない」とは数えない）。</summary>
    public void DismissChainPreview(bool afterConsult = false)
    {
        _pendingGuided = null;
        if (Ui.ChainPreview is { } p && !afterConsult) LogOp("I", OpLogText.PreviewDismissLine(p.Target?.Label ?? p.Suggestion.Label));
        _chainPreviewOpenedAtMs = 0L;
        Ui.ChainPreview = null;
    }

    /// <summary>[3.697.0] 変更の確認を開いた時刻（0＝開いていない）。「改善手を適用」の末尾の「案を見てから N秒」に使う。</summary>
    private long _chainPreviewOpenedAtMs;
    private void NotePreviewOpened(string label) { _chainPreviewOpenedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); LogOp("I", OpLogText.PreviewOpenLine(label)); }

    // ---- constraint editing (ws3-5) -------------------------------------------

    /// <summary>A constraint family with its rows rendered for display (key used for add/remove).
    /// [3.427.0] 旧 <c>subs</c>（行ごとの読み下し文）は撤去: ペア禁止系の行タイトル自体を読める形
    /// にしたため、行＋文の二重表示が冗長になった。</summary>
    public sealed record ConstraintFamilyView(string Key, string Title, IReadOnlyList<string> Rows);

    public IReadOnlyList<string> ShiftKigouList() => _state?.Shifts.Select(s => s.Kigou).ToList() ?? new List<string>();

    // ---- ws2: 日別の必要人数（例外） needDay1/needDay2 の疎な上書きを編集 ----
    public sealed record NeedDayView(int K, int J, string Kigou, string P1, string P2);

    public IReadOnlyList<NeedDayView> NeedDayOverrides()
    {
        var st = _state;
        if (st is null) return System.Array.Empty<NeedDayView>();
        var keys = st.NeedDay1.Keys.Union(st.NeedDay2.Keys).ToHashSet();
        var views = new List<NeedDayView>();
        foreach (var key in keys)
        {
            var parts = key.Split(',');
            if (parts.Length != 2) continue;
            if (!int.TryParse(parts[0], out var k)) continue;
            if (!int.TryParse(parts[1], out var j)) continue;
            var kigou = k >= 0 && k < st.Shifts.Count ? st.Shifts[k].Kigou : k.ToString();
            views.Add(new NeedDayView(k, j, kigou, st.NeedDay1.GetValueOrDefault(key, ""), st.NeedDay2.GetValueOrDefault(key, "")));
        }
        return views.OrderBy(v => v.J).ThenBy(v => v.K).ToList();
    }

    public void SetNeedDay(int k, int j, string p1, string p2)
    {
        var st = _state;
        if (st is null) return;
        var key = $"{k},{j}";
        var nd1 = new Dictionary<string, string>(st.NeedDay1);
        var nd2 = new Dictionary<string, string>(st.NeedDay2);
        if (string.IsNullOrWhiteSpace(p1)) nd1.Remove(key); else nd1[key] = p1.Trim();
        if (string.IsNullOrWhiteSpace(p2)) nd2.Remove(key); else nd2[key] = p2.Trim();
        LogOp("I", $"需要設定: {OpSy(k)} {j + 1}日 → P1={(string.IsNullOrEmpty(p1) ? "-" : p1)} P2={(string.IsNullOrEmpty(p2) ? "-" : p2)}");
        ApplyStructure(st with { NeedDay1 = nd1, NeedDay2 = nd2 });
    }

    /// <summary>上限人数（need2）の見出し。use2 の切替は画面に無いので但し書きは付けない（use2 は呼び出し側の互換で残す）。</summary>
    public static string NeedUpperLabel(bool use2, bool shortLabel = false) =>
        shortLabel ? "上限" : "上限人数";

    /// <summary>[一括] シフト k の複数日へ必要人数の例外を一括設定（空欄＝その側は既定に戻す）。Undo 1 回・再チェック 1 回。</summary>
    public void SetNeedDaysForDays(int k, IReadOnlyList<int> days, string p1, string p2)
    {
        var st = _state;
        if (st is null) return;
        if (days.Count == 0 || k < 0 || k >= st.Shifts.Count) return;
        var nd1 = new Dictionary<string, string>(st.NeedDay1);
        var nd2 = new Dictionary<string, string>(st.NeedDay2);
        foreach (var j in days)
        {
            if (j < 0 || j >= st.DayCount) continue;
            var key = $"{k},{j}";
            if (string.IsNullOrWhiteSpace(p1)) nd1.Remove(key); else nd1[key] = p1.Trim();
            if (string.IsNullOrWhiteSpace(p2)) nd2.Remove(key); else nd2[key] = p2.Trim();
        }
        LogOp("I", $"需要一括: {OpSy(k)} {OpDays(days)} → P1={(string.IsNullOrWhiteSpace(p1) ? "-" : p1.Trim())} P2={(string.IsNullOrWhiteSpace(p2) ? "-" : p2.Trim())}");
        ApplyStructure(st with { NeedDay1 = nd1, NeedDay2 = nd2 });
    }

    /// <summary>[一括] シフト k の複数日の例外を既定へ戻す。変化が無ければ何もしない。</summary>
    public void ClearNeedDaysForDays(int k, IReadOnlyList<int> days)
    {
        var st = _state;
        if (st is null) return;
        if (days.Count == 0) return;
        var nd1 = new Dictionary<string, string>(st.NeedDay1);
        var nd2 = new Dictionary<string, string>(st.NeedDay2);
        foreach (var j in days) { nd1.Remove($"{k},{j}"); nd2.Remove($"{k},{j}"); }
        if (nd1.Count == st.NeedDay1.Count && nd2.Count == st.NeedDay2.Count) return;
        LogOp("I", $"需要クリア: {OpSy(k)} {OpDays(days)}");
        ApplyStructure(st with { NeedDay1 = nd1, NeedDay2 = nd2 });
    }

    public void RemoveNeedDay(int k, int j)
    {
        var st = _state;
        if (st is null) return;
        var key = $"{k},{j}";
        LogOp("I", $"需要削除: {OpSy(k)} {j + 1}日");
        ApplyStructure(st with { NeedDay1 = Without(st.NeedDay1, key), NeedDay2 = Without(st.NeedDay2, key) });
    }

    // ---- ws5: 個人別の回数（LimMin/LimMax） staffRange["i,k"]=Range(lo,hi) を編集 ----

    public void SetStaffRange(int i, int k, string lo, string hi)
    {
        var st = _state;
        if (st is null) return;
        var key = $"{i},{k}";
        var m = new Dictionary<string, MagiEngine.Model.Range>(st.StaffRange);
        if (string.IsNullOrWhiteSpace(lo) && string.IsNullOrWhiteSpace(hi)) m.Remove(key);
        else m[key] = new MagiEngine.Model.Range(lo.Trim(), hi.Trim());
        var summary = string.IsNullOrWhiteSpace(lo) && string.IsNullOrWhiteSpace(hi)
            ? "削除"
            : $"{(string.IsNullOrEmpty(lo) ? "?" : lo)}〜{(string.IsNullOrEmpty(hi) ? "?" : hi)}";
        LogOp("I", $"個人レンジ: {OpNm(i)} {OpSy(k)} → {summary}");
        ApplyStructure(st with { StaffRange = m });
    }

    /// <summary>
    /// [3.326.0] 回数固定(lo==hi)の幅を1段だけ広げる。**利用者のタップでのみ動く**（HF77: 数値の変更は
    /// 業務判断）。幅の決め打ちを避けるため下限側・上限側を別々に選ばせ、押した内容は操作ログへ残す。
    /// <see cref="ApplyStructure(MagiState, string)"/> 経由なので「元に戻す」で戻せる。
    /// </summary>
    /// <param name="loDelta">下限へ足す量（負で緩める）。</param>
    /// <param name="hiDelta">上限へ足す量（正で緩める）。</param>
    public void RelaxStaffRangePin(int i, int k, int loDelta, int hiDelta)
    {
        if (OptimizeInFlight())
        {
            Ui.MessageIsError = true;
            Ui.Message = $"{OpNm(i)}さんの「{OpSy(k)}」の回数は変更できません（{BusyWhat()}の実行中）。終わるか「やめる」を押してから、もう一度お試しください。";
            return;
        }
        var st = _state;
        if (st is null) return;
        if (!st.StaffRange.TryGetValue($"{i},{k}", out var cur)) return;
        if (!int.TryParse(cur.Lo.Trim(), out var lo)) return;
        if (!int.TryParse(cur.Hi.Trim(), out var hi)) return;
        // 行の前提は「N回に固定」＝緩めた後の2回目のタップ（再検査で行が消える前）で幅を更に広げない。
        if (lo != hi) return;
        var newLo = System.Math.Max(lo + loDelta, 0);
        var newHi = System.Math.Max(hi + hiDelta, newLo);
        if (newLo == lo && newHi == hi) return;
        LogOp("I", $"回数固定を緩和: {OpNm(i)} {OpSy(k)} {lo}〜{hi} → {newLo}〜{newHi}（再作成すると効果が分かります）");
        AgentDecisionApproved();
        SetStaffRange(i, k, newLo.ToString(), newHi.ToString());
    }

    public void RemoveStaffRange(int i, int k)
    {
        var st = _state;
        if (st is null) return;
        LogOp("I", $"個人レンジ削除: {OpNm(i)} {OpSy(k)}");
        ApplyStructure(st with { StaffRange = Without(st.StaffRange, $"{i},{k}") });
    }

    // ---- グループ単位の回数（一括）: 既存 staffRange をグループ所属職員に展開する。
    //   新しい制約種別やスコア評価器の変更は不要（low/high は既に最適化対象。重みは MirrorKeys.WeightOf）＝退行リスクなし。
    //   業務担当者が値を入力しボタンで適用する operator ツール（HF77準拠）。 ----

    public IReadOnlyList<string> GroupLabels() =>
        _state?.Groups.Select(g => g.Kigou.Length > 0 && g.Kigou != g.Name ? $"{g.Name}·{g.Kigou}" : g.Name).ToList()
        ?? new List<string>();

    public int GroupMemberCount(int g) => _state?.StaffList.Count(s => s.GroupIdx == g) ?? 0;

    /// <summary>グループの全メンバーが担当できるシフトの積集合（下限を全員が満たせる範囲に限定し構造的floorを防ぐ）。</summary>
    public IReadOnlyCollection<int> AllowedShiftsForGroup(int g)
    {
        var st = _state;
        if (st is null) return System.Array.Empty<int>();
        var members = Enumerable.Range(0, st.StaffList.Count).Where(i => st.StaffList[i].GroupIdx == g).ToList();
        if (members.Count == 0) return System.Array.Empty<int>();
        return members.Select(i => new HashSet<int>(AllowedShiftsFor(i)))
            .Aggregate((a, b) => { a.IntersectWith(b); return a; });
    }

    /// <summary>グループ g 所属の全職員に、ws5 個人別[lo,hi](staffRange, low/high=強い境界) を一括設定し、
    /// さらに ws1 C のグループ別 適切回数(groupShiftApt, apt=弱い目標) も同時に書く。
    /// apt は「最低=最高」の単一値のときのみ設定（範囲指定や空欄時はクリア）＝Excelの ws1 C→ws5 展開を1操作で再現。</summary>
    public void SetGroupRange(int g, int k, string lo, string hi)
    {
        var st0 = _state;
        if (st0 is null) return;
        var members = Enumerable.Range(0, st0.StaffList.Count).Where(i => st0.StaffList[i].GroupIdx == g).ToList();
        if (members.Count == 0) return;
        var loT = lo.Trim();
        var hiT = hi.Trim();
        if (string.IsNullOrEmpty(loT) && string.IsNullOrEmpty(hiT)) return;
        // [共有ws5・スキップ方式] ws5(個人レンジ)へ直接書く。ただし既に個人値が在るメンバーは上書きせず保持する。
        var m = new Dictionary<string, MagiEngine.Model.Range>(st0.StaffRange);
        var wrote = 0;
        var skipped = 0;
        foreach (var i in members)
        {
            var key = $"{i},{k}";
            if (m.TryGetValue(key, out var ex) && (ex.Lo.Length > 0 || ex.Hi.Length > 0)) { skipped++; continue; }
            m[key] = new MagiEngine.Model.Range(loT, hiT);
            wrote++;
        }
        var gname = g < st0.Groups.Count ? st0.Groups[g].Name : $"#{g}";
        // 全員が個人設定済み＝何も書かない（適切回数の書き換えも undo もしない）。黙って変わらない形を避けて知らせる。
        if (wrote == 0)
        {
            Notify($"{gname}「{OpSy(k)}」は全員が個人設定済みのため変更はありません（変えるときは『解除』で外してから適用）", "W");
            return;
        }
        // ws1 C: グループ別 適切回数（弱い目標）。単一値(最低=最高)のときのみ設定。
        var aptVal = loT == hiT ? loT : "";
        var stNew = Ws1Ops.SetGroupApt(st0 with { StaffRange = m }, g, k, aptVal);
        LogOp("I", $"グループ一括: {gname} {OpSy(k)} → ws5={(loT.Length == 0 ? "?" : loT)}〜{(hiT.Length == 0 ? "?" : hiT)} (書込{wrote}名/スキップ{skipped}名・既存個人値は保持)");
        ApplyStructure(stNew);
    }

    /// <summary>[3.506.0 同期] 「グループ単位の回数」で両方空欄を適用＝グループ全員の (i,k) 個人上下限を値に関係なく解除し、群の適切回数も空にする
    /// （サマリの解除は同一レンジのメンバーしか消せない。経緯は README「レビュー対応の記録」2026-09-06）。</summary>
    public void ClearGroupRangeAll(int g, int k)
    {
        var st0 = _state;
        if (st0 is null) return;
        var members = Enumerable.Range(0, st0.StaffList.Count).Where(i => st0.StaffList[i].GroupIdx == g).ToList();
        if (members.Count == 0) return;
        var m = new Dictionary<string, MagiEngine.Model.Range>(st0.StaffRange);
        var cleared = 0;
        foreach (var i in members) if (m.Remove($"{i},{k}")) cleared++;
        var gname = g < st0.Groups.Count ? st0.Groups[g].Name : $"#{g}";
        if (cleared == 0) { Notify($"{gname}「{OpSy(k)}」に解除する個人上下限はありません"); return; }
        var stNew = Ws1Ops.SetGroupApt(st0 with { StaffRange = m }, g, k, "");
        var done = $"{gname}「{OpSy(k)}」の個人上下限を全員ぶん「なし」にしました（{cleared}名ぶん・「元に戻す」で戻せます）";
        LogOp("I", done);
        ApplyStructure(stNew, notice: done);
    }

    /// <summary>グループ g のメンバーのうち (i,k) に個人上下限（非空）を持つ人数。「なし」適用の可否と件数表示に使う。</summary>
    public int GroupRangeMemberCount(int g, int k)
    {
        var st = _state;
        if (st is null) return 0;
        return Enumerable.Range(0, st.StaffList.Count).Count(i => st.StaffList[i].GroupIdx == g
            && st.StaffRange.TryGetValue($"{i},{k}", out var r) && (r.Lo.Trim().Length > 0 || r.Hi.Trim().Length > 0));
    }

    /// <summary>[共有ws5・スキップ方式] グループ既定の解除: 表示中レンジ(lo,hi)と一致するメンバーのws5だけ削除する。
    /// 個人で別値にした職員(レンジが違う)は保持する。サマリの×から呼ぶ。</summary>
    public void ClearGroupRange(int g, int k, string lo, string hi)
    {
        var st0 = _state;
        if (st0 is null) return;
        var members = Enumerable.Range(0, st0.StaffList.Count).Where(i => st0.StaffList[i].GroupIdx == g).ToList();
        if (members.Count == 0) return;
        var loT = lo.Trim();
        var hiT = hi.Trim();
        var m = new Dictionary<string, MagiEngine.Model.Range>(st0.StaffRange);
        var cleared = 0;
        foreach (var i in members)
        {
            var key = $"{i},{k}";
            if (!m.TryGetValue(key, out var r)) continue;
            if (r.Lo.Trim() == loT && r.Hi.Trim() == hiT) { m.Remove(key); cleared++; }
        }
        if (cleared == 0) return;
        var stNew = Ws1Ops.SetGroupApt(st0 with { StaffRange = m }, g, k, "");
        var gname = g < st0.Groups.Count ? st0.Groups[g].Name : $"#{g}";
        // [3.409.11] チップ内の小さな✕1回で**N名ぶん**の個人設定が消えるのに、画面には
        //   チップが1つ消えるだけで、何人ぶん消えたかが出ていなかった。実際の効果を件数つきで返す。
        var done = $"{gname}「{OpSy(k)}」のグループ上下限を解除しました（{cleared}名ぶん・「元に戻す」で戻せます）";
        LogOp("I", done);
        ApplyStructure(stNew, notice: done);
    }

    /// <summary>グループの上下限をまとめて外す: <see cref="GroupRangeSummary"/> に出ている、そのグループの全シフトぶんを 1 回で
    /// （消すのは表示中の値と同じメンバーだけ＝「解除」を 1 つずつ押すのと同じ。1 回の「元に戻す」で戻る）。</summary>
    public void ClearGroupRangeSection(int g)
    {
        var st0 = _state;
        if (st0 is null) return;
        var members = Enumerable.Range(0, st0.StaffList.Count).Where(i => st0.StaffList[i].GroupIdx == g).ToList();
        var targets = GroupRangeSummary().Where(v => v.G == g).ToList();
        if (members.Count == 0 || targets.Count == 0) return;
        var m = new Dictionary<string, MagiEngine.Model.Range>(st0.StaffRange);
        var cleared = 0;
        var stNew = st0;
        foreach (var t in targets)
        {
            foreach (var i in members)
            {
                var key = $"{i},{t.K}";
                if (!m.TryGetValue(key, out var r)) continue;
                if (r.Lo.Trim() == t.Lo.Trim() && r.Hi.Trim() == t.Hi.Trim()) { m.Remove(key); cleared++; }
            }
            stNew = Ws1Ops.SetGroupApt(stNew, g, t.K, "");
        }
        if (cleared == 0) return;
        var done = $"{st0.Groups[g].Name}の{string.Concat(targets.Select(t => $"「{OpSy(t.K)}」"))}のグループ上下限をまとめて解除しました（{targets.Count}件・{cleared}名ぶん・「元に戻す」で戻せます）";
        LogOp("I", done);
        ApplyStructure(stNew with { StaffRange = m }, notice: done);
    }

    public sealed record GroupRangeView(int G, int K, string GroupName, string Kigou, string Lo, string Hi, int Members, int Shared);

    /// <summary>「グループ単位の回数」適用済み一覧。グループ全メンバーが同一の非空レンジを持つ (g,k) のみ＝
    /// 一括適用された(個別に変更されていない)グループ上下限を再構成して表示する。×で全員分をクリア。</summary>
    public IReadOnlyList<GroupRangeView> GroupRangeSummary()
    {
        var st = _state;
        if (st is null) return System.Array.Empty<GroupRangeView>();
        var outList = new List<GroupRangeView>();
        for (var g = 0; g < st.Groups.Count; g++)
        {
            var members = Enumerable.Range(0, st.StaffList.Count).Where(i => st.StaffList[i].GroupIdx == g).ToList();
            if (members.Count == 0) continue;
            for (var k = 0; k < st.Shifts.Count; k++)
            {
                // [緩和] メンバーの非空レンジを (lo,hi) で集計し、最多共有レンジを代表として出す。完全一致で
                //   なくても「2名以上が共有」なら表示し N/M名 を添える。
                var counts = new Dictionary<(string Lo, string Hi), int>();
                foreach (var i in members)
                {
                    if (!st.StaffRange.TryGetValue($"{i},{k}", out var r)) continue;
                    if (r.Lo.Length == 0 && r.Hi.Length == 0) continue;
                    var key = (r.Lo, r.Hi);
                    counts[key] = counts.GetValueOrDefault(key, 0) + 1;
                }
                if (counts.Count == 0) continue;
                var best = counts.OrderByDescending(c => c.Value).First();
                if (best.Value >= 2 || members.Count == 1)
                    outList.Add(new GroupRangeView(g, k, st.Groups[g].Name, st.Shifts[k].Kigou, best.Key.Lo, best.Key.Hi, members.Count, best.Value));
            }
        }
        return outList.OrderBy(v => v.G).ThenBy(v => v.K).ToList();
    }

    /// <summary>[直せる導線] 集計セル(職員別)の違反詳細用しきい値: 下限/上限(staffRange)・目標(apt実効)。未設定は null。</summary>
    public (int? Lo, int? Hi, int? Apt) StaffCellLimits(int i, int k)
    {
        var st = _state;
        if (st is null) return (null, null, null);
        var p = ScheduleUtil.CachedProblem(st);
        if (i < 0 || i >= p.S || k < 0 || k >= p.K) return (null, null, null);
        // [2026-09-04 実機報告「個人の下限をゼロに出来ない」] 旧: 0 も未設定扱い＝下限 0 を適用しても再表示が「なし」へ
        //   戻り、表も「〜0」で利用者には「設定できない」に見えた。エンジンは lo=0 を保持している（Kotlin 3.489.0 と同じ）。
        int? lo = p.RangeLo[i][k] is var l && l == int.MinValue ? null : l;
        int? hi = p.RangeHi[i][k] is var h && h == int.MaxValue ? null : h;
        int? apt = p.Apt[i][k] is var a && a < 0 ? null : a;
        return (lo, hi, apt);
    }

    /// <summary>[直せる導線] 集計セル(日別)の必要数レンジ lo..hi（need1/need2 の OR）。どちらも未定義なら null。
    ///
    /// [3.391.0/need1直参照の第5世代] 旧実装は「need1 が未設定なら null」で、need2 だけで需要が定義された
    /// セルを「対象外」として null を返す穴があった。しきい値は <see cref="Problem.CovUCell"/>/
    /// <see cref="Problem.CovOCell"/> の選択と厳密に一致させる: 両方定義なら lo=min・hi=max（小さい方で
    /// 不足が立ち、大きい方を超えて初めて過剰が立つ）、片方だけなら双方その値。</summary>
    public (int Lo, int Hi)? NeedCellLimits(int k, int j)
    {
        var st = _state;
        if (st is null) return null;
        var p = ScheduleUtil.CachedProblem(st);
        if (k < 0 || k >= p.K || j < 0 || j >= p.T) return null;
        var n1 = p.Need1[k][j];
        var n2 = p.Use2 ? p.Need2[k][j] : -1;
        if (n1 < 0 && n2 < 0) return null;
        var lo = n1 >= 0 && n2 >= 0 ? System.Math.Min(n1, n2) : System.Math.Max(n1, n2);
        var hi = System.Math.Max(n1, n2);
        return (lo, hi);
    }

    /// <summary>[回数センター] 個人別の回数(上下限)と適切回数(apt)を職員×シフトで統合した一覧。
    /// staffRange または apt(実効=担当可＆クランプ後)が効くセルのみ返す。AptEff=実効目標(-1=なし),
    /// AptRaw=群目標の生値(-1=なし。AptEff と異なればクランプされている)。HasRange=個人別の上下限あり。</summary>
    public sealed record CountRuleView(
        int I, int K, string StaffName, string Kigou,
        string Lo, string Hi, int AptEff, int AptRaw, bool HasRange);

    public IReadOnlyList<CountRuleView> StaffCountRules()
    {
        var st = _state;
        if (st is null) return System.Array.Empty<CountRuleView>();
        // [レビュー#1] 再描画毎に呼ばれるため cachedProblem で Problem 再構築(高コスト)を避ける。
        var p = ScheduleUtil.CachedProblem(st);
        var rows = new List<CountRuleView>();
        for (var i = 0; i < p.S; i++)
        {
            if (i >= st.StaffList.Count) continue;
            var g = st.StaffList[i].GroupIdx;
            for (var k = 0; k < p.K; k++)
            {
                st.StaffRange.TryGetValue($"{i},{k}", out var r);
                var hasRange = r is not null && (r.Lo.Length > 0 || r.Hi.Length > 0);
                var aptEff = p.Apt[i][k];
                if (!hasRange && aptEff < 0) continue;
                var aptRawStr = g < st.GroupShiftApt.Count && k < st.GroupShiftApt[g].Count ? st.GroupShiftApt[g][k].Trim() : "";
                var aptRaw = int.TryParse(aptRawStr, out var ar) ? ar : -1;
                rows.Add(new CountRuleView(
                    i, k, st.StaffList[i].Name, k < st.Shifts.Count ? st.Shifts[k].Kigou : k.ToString(),
                    r?.Lo ?? "", r?.Hi ?? "", aptEff, aptEff >= 0 ? aptRaw : -1, hasRange));
            }
        }
        return rows.OrderBy(v => v.I).ThenBy(v => v.K).ToList();
    }

    // [3.286.0 冗長性B] 旧「回数設定画面」(CountSettingsCard, 2.60〜2.63世代)の集約ビューは
    //   画面本体の撤去後も呼出0のまま残存していた孤児クラスタのため、この移植では対応しない。

    // ---- ws3 移植: 希望シフト wishes["i,j"]=シフトindex（採点=pref/hard1。割当やcons3系とは別。UIのみ・モデル/エンジン不変）----
    public sealed record WishView(int I, int J, string StaffName, int Day, string Kigou, int K);

    /// <summary>拡張希望 1 件（Index は State.ExtWishes の位置）。Days は 1 始まりの日、Kigou は禁止シフトの記号。</summary>
    public sealed record ExtWishView(int Index, int I, string StaffName, IReadOnlyList<int> Days, IReadOnlyList<string> Kigou);

    /// <summary>拡張希望の一覧（日は期間内だけ、1 始まり）。</summary>
    public IReadOnlyList<ExtWishView> ExtWishViews()
    {
        var st = _state;
        if (st is null || !DateOnly.TryParseExact(st.StartDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var start)) return Array.Empty<ExtWishView>();
        var list = st.ExtWishes ?? Array.Empty<ExtWish>();
        return list.Select((e, n) =>
        {
            var days = e.Days.Select(d => DateOnly.TryParseExact(d, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var dd) ? dd.DayNumber - start.DayNumber : -1)
                .Where(j => j >= 0 && j < st.DayCount).Select(j => j + 1).OrderBy(x => x).ToList();
            var name = e.Staff >= 0 && e.Staff < st.StaffList.Count ? st.StaffList[e.Staff].Name : e.Staff.ToString();
            return new ExtWishView(n, e.Staff, name, days, e.Shifts);
        }).ToList();
    }

    /// <summary>日（0 始まり）とシフト index から拡張希望を 1 件足す（入力画面の入口）。</summary>
    public bool AddExtWishForDays(int staff, IReadOnlyList<int> days, IReadOnlyList<int> shifts)
    {
        var st = _state;
        if (st is null || !DateOnly.TryParseExact(st.StartDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var start)) return false;
        return AddExtWish(new ExtWish(staff,
            days.OrderBy(x => x).Select(j => start.AddDays(j).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).ToList(),
            shifts.Where(k => k >= 0 && k < st.Shifts.Count).Select(k => st.Shifts[k].Kigou).ToList()));
    }

    public IReadOnlyList<WishView> WishOverrides()
    {
        var st = _state;
        if (st is null) return System.Array.Empty<WishView>();
        var views = new List<WishView>();
        foreach (var (key, k) in st.Wishes)
        {
            var parts = key.Split(',');
            if (parts.Length != 2) continue;
            if (!int.TryParse(parts[0], out var i)) continue;
            if (!int.TryParse(parts[1], out var j)) continue;
            var name = i < st.StaffList.Count ? st.StaffList[i].Name : i.ToString();
            var kigou = k >= 0 && k < st.Shifts.Count ? st.Shifts[k].Kigou : k.ToString();
            views.Add(new WishView(i, j, name, j + 1, kigou, k));
        }
        return views.OrderBy(v => v.I).ThenBy(v => v.J).ToList();
    }

    public void SetWish(int i, int j, int k)
    {
        var st = _state;
        if (st is null) return;
        var blocked = ExtWishRules.WishBlockedBy(st, i, j);
        if (blocked is not null)
        {
            LogOp("W", $"希望設定: {OpNm(i)} {j + 1}日 — {blocked}");
            Ui.MessageIsError = true;
            Ui.Message = $"{OpNm(i)}さんの {DayText.Full(st.StartDate, j)} は拡張希望の指定日なので、希望は入れられません。{ExtWishRemedy}";
            return;
        }
        var m = new Dictionary<string, int>(st.Wishes) { [$"{i},{j}"] = k };
        LogOp("I", $"希望設定: {OpNm(i)} {j + 1}日 → {OpSy(k)}");
        ApplyStructure(st with { Wishes = m });
    }

    /// <summary>拡張希望を 1 件足す（保存規則は ExtWishRules.Sanitize）。案内は操作ログへ。保存したら true。</summary>
    /// <summary>直前の拡張希望の登録が失敗した理由（成功なら null）。画面が選択を残して理由を出すために読む（UI-01）。</summary>
    public string? LastExtWishError { get; private set; }

    public bool AddExtWish(ExtWish e)
    {
        var st = _state;
        if (st is null) return false;
        var r = ExtWishRules.Sanitize(st, e);
        foreach (var n in r.Notices) LogOp("W", $"拡張希望: {OpNm(e.Staff)} — {n}");
        LastExtWishError = r.Saved is null ? (r.Notices.LastOrDefault() ?? "保存しなかった") : null;
        if (r.Saved is null) return false;
        LogOp("I", $"拡張希望設定: {OpNm(r.Saved.Staff)} {r.Saved.Days.Count}日 → {string.Join("・", r.Saved.Shifts)}以外");
        ApplyStructure(st with { ExtWishes = (st.ExtWishes ?? Array.Empty<ExtWish>()).Append(r.Saved).ToList() });
        return true;
    }

    public void RemoveExtWish(int index)
    {
        var st = _state;
        var list = st?.ExtWishes;
        if (st is null || list is null || index < 0 || index >= list.Count) return;
        LogOp("I", $"拡張希望削除: {OpNm(list[index].Staff)} {list[index].Days.Count}日");
        ApplyStructure(st with { ExtWishes = list.Where((_, n) => n != index).ToList() });
    }

    /// <summary>職員 <paramref name="staffIdx"/> の日（0 始まり）を拡張希望から外す。日が無くなった拡張希望は消す。</summary>
    public void RemoveExtWishDays(int staffIdx, IReadOnlyList<int> days)
    {
        var st = _state;
        if (st?.ExtWishes is null) return;
        if (!DateOnly.TryParseExact(st.StartDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var start)) return;
        var drop = days.Select(d => start.AddDays(d).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).ToHashSet();
        if (!st.ExtWishes.Any(e => e.Staff == staffIdx && e.Days.Any(drop.Contains))) return;
        var next = st.ExtWishes
            .Select(e => e.Staff != staffIdx ? e : e with { Days = e.Days.Where(d => !drop.Contains(d)).ToList() })
            .Where(e => e.Staff != staffIdx || e.Days.Count > 0)
            .ToList();
        LogOp("I", $"拡張希望削除: {OpNm(staffIdx)} {OpDays(days)}");
        ApplyStructure(st with { ExtWishes = next }, notice: $"{OpNm(staffIdx)}さんの {DaysText(st.StartDate, days)} の拡張希望を消しました");
    }

    public void RemoveWish(int i, int j)
    {
        var st = _state;
        if (st is null) return;
        LogOp("I", $"希望削除: {OpNm(i)} {j + 1}日");
        ApplyStructure(st with { Wishes = Without(st.Wishes, $"{i},{j}") });
    }

    /// <summary>[一括] 職員 1 名×日群に希望 k を一括設定。Undo1回・再チェック1回。</summary>
    public void SetWishesForDays(int staffIdx, IReadOnlyList<int> days, int k) =>
        SetWishesForDays(new[] { staffIdx }, days, k);

    /// <summary>選んだ職員（null＝全員）へ。2 名以上のときは k を担当できる職員だけ（担当外の希望は実現も表示もされず、その人の既存の希望を消すだけ）。</summary>
    public void SetWishesForDays(IReadOnlyList<int>? staff, IReadOnlyList<int> days, int k)
    {
        var st = _state;
        if (st is null) return;
        if (days.Count == 0 || k < 0 || k >= st.Shifts.Count) return;
        var m = new Dictionary<string, int>(st.Wishes);
        int? staffIdx = staff is { Count: 1 } ? staff[0] : null;
        var target = staff ?? Enumerable.Range(0, st.StaffList.Count).ToArray();
        var staffRange = staffIdx is not null ? target.ToArray() : target.Where(i => ScheduleUtil.CachedProblem(st).CanDo(i, k)).ToArray();
        if (staffRange.Length == 0) return;
        var blockedN = 0; var placed = 0; var changed = 0;
        var blockedStaff = new SortedSet<int>(); var blockedDays = new SortedSet<int>();
        foreach (var i in staffRange)
            foreach (var j in days)
                if (i >= 0 && i < st.StaffList.Count && j >= 0 && j < st.DayCount)
                {
                    if (ExtWishRules.WishBlockedBy(st, i, j) is not null) { blockedN++; blockedStaff.Add(i); blockedDays.Add(j); continue; }
                    placed++;
                    if (!st.Wishes.TryGetValue($"{i},{j}", out var prevK) || prevK != k) changed++;
                    m[$"{i},{j}"] = k;
                }
        if (blockedN > 0) LogOp("W", $"希望一括: {blockedN}件 — {ExtWishRules.MsgExtDay}");
        // 画面の「誰」: 担当外を除いた全員は人数で言う（§6.1）。
        var whoText = staffIdx is not null ? $"{OpNm(staffIdx.Value)}さんの" : staffRange.Length == st.StaffList.Count ? "全員の" : $"{staffRange.Length}名の";
        var sym = OpSy(k);
        if (m.Count == st.Wishes.Count && m.All(kv => st.Wishes.TryGetValue(kv.Key, out var v) && v == kv.Value))
        {
            Ui.MessageIsError = blockedN > 0;
            if (blockedN > 0)
            {
                var whoB = blockedStaff.Count == 1 ? $"{OpNm(blockedStaff.Min)}さんの" : $"{blockedStaff.Count}名の";
                Ui.Message = $"{whoB} {DaysText(st.StartDate, blockedDays.ToList())} は拡張希望の指定日なので、「{sym}」の希望は入れられません（{blockedN}件・変更なし）。{ExtWishRemedy}";
            }
            else Ui.Message = $"{whoText} {DaysText(st.StartDate, days)} には「{sym}」の希望がすでに入っています（{placed}件・変更なし）";
            return;
        }
        var excluded = target.Count - staffRange.Length;
        var who = staffIdx is not null ? OpNm(staffIdx.Value) : (staff is null ? "全員" : $"{target.Count}名") + (excluded > 0 ? $"（担当外{excluded}名を除く）" : "");
        LogOp("I", $"希望一括: {who} {OpDays(days)} → {OpSy(k)}");
        ApplyStructure(st with { Wishes = m }, notice: blockedN > 0 ? $"{whoText} {DaysText(st.StartDate, days)} に「{sym}」の希望を{changed}件入れました（拡張希望の指定日の{blockedN}件は入れていません）" : null);
    }

    /// <summary>拡張希望の指定日に希望を入れようとしたときの次の一手（希望の入力パネルの案内と同じ言い方＋場所）。</summary>
    private const string ExtWishRemedy = "拡張希望を消すと入れられます（条件タブの「月次条件」の『希望シフト』）";

    /// <summary>選んだ日（0 始まり）の書き方。続いていれば「10/9〜10/11」（1 日は「10/12(月)」）、飛び飛びは「10/5・10/12・10/19ほか2日」。</summary>
    private static string DaysText(string startDate, IReadOnlyList<int> days)
    {
        var ds = days.Distinct().OrderBy(x => x).ToList();
        if (ds.Count == 0) return "";
        if (ds[^1] - ds[0] + 1 == ds.Count) return DayText.Range(startDate, ds[0], ds[^1]);
        return string.Join("・", ds.Take(3).Select(d => DayText.Short(startDate, d))) + (ds.Count > 3 ? $"ほか{ds.Count - 3}日" : "");
    }

    /// <summary>[一括] 職員 1 名×日群の希望を一括削除。</summary>
    public void ClearWishesForDays(int staffIdx, IReadOnlyList<int> days) => ClearWishesForDays(new[] { staffIdx }, days);

    /// <summary>選んだ職員（null＝全員）×日群の希望を一括削除。</summary>
    public void ClearWishesForDays(IReadOnlyList<int>? staff, IReadOnlyList<int> days)
    {
        var st = _state;
        if (st is null) return;
        if (days.Count == 0) return;
        var m = new Dictionary<string, int>(st.Wishes);
        var staffRange = staff ?? Enumerable.Range(0, st.StaffList.Count).ToArray();
        var whose = staff is null ? "全員" : staff.Count == 1 ? $"{OpNm(staff[0])}さん" : $"{staff.Count}名";
        foreach (var i in staffRange)
            foreach (var j in days)
                m.Remove($"{i},{j}");
        var cleared = st.Wishes.Count - m.Count;
        var whoWhen = whose + "の " + DaysText(st.StartDate, days);
        if (cleared == 0) { Ui.MessageIsError = false; Ui.Message = $"{whoWhen} に消す希望はありませんでした"; return; }
        LogOp("I", $"希望クリア: {(staff is { Count: 1 } ? OpNm(staff[0]) : whose)} {OpDays(days)}");
        ApplyStructure(st with { Wishes = m }, notice: $"{whoWhen} の希望を{cleared}件消しました");
    }

    /// <summary>[一括] すべての希望を削除。</summary>
    /// <summary>
    /// [3.480.0 / phase9 #19] 「担当外の希望」を一括クリア（設定の見直しカードの一括ボタン用）。
    /// 対象はいまの設定で担当できないシフトへの希望（<c>Problem.CanDo</c>＝<see cref="WishOutOfScopeCount"/> と同じ判定）。
    /// 診断（Ui.SettingIssues）は非同期で古いことがあるので、そこに残るキーではなく現在の state から出す。
    /// 1 回の差し替え・1 回の Undo にまとめる。
    /// </summary>
    public void ClearOutOfScopeWishes()
    {
        var st = _state;
        if (st is null) return;
        var p = new Problem(st);
        var keys = st.Wishes
            .Where(kv =>
            {
                var parts = kv.Key.Split(',');
                return int.TryParse(parts.ElementAtOrDefault(0), out var i)
                    && i >= 0 && i < p.S && kv.Value >= 0 && kv.Value < p.K && !p.CanDo(i, kv.Value);
            })
            .Select(kv => kv.Key)
            .ToHashSet();
        if (keys.Count == 0) return;
        LogOp("I", $"担当外の希望を一括クリア: {keys.Count}件");
        AgentDecisionApproved();
        ApplyStructure(st with { Wishes = st.Wishes.Where(kv => !keys.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value) },
            notice: $"担当外の希望を{keys.Count}件クリアしました");
    }

    public void ClearAllWishes()
    {
        var st = _state;
        if (st is null) return;
        if (st.Wishes.Count == 0) return;
        LogOp("I", "希望全クリア");
        ApplyStructure(st with { Wishes = new Dictionary<string, int>() });
    }

    // ---- colors: シフトの表示色 shiftColors[kigou]="#rrggbb"（表示専用）----
    //   表示専用なので ApplyDisplayOnly（他の案・改善提案を残す／続けての色変更は1つの undo）を通す。
    public sealed record ShiftColorView(string Kigou, string Name, string Hex, bool Custom);

    public IReadOnlyList<ShiftColorView> ShiftColorList()
    {
        var st = _state;
        if (st is null) return System.Array.Empty<ShiftColorView>();
        return st.Shifts.Select((sh, i) =>
        {
            var ov = st.ShiftColors.GetValueOrDefault(sh.Kigou);
            return new ShiftColorView(sh.Kigou, sh.Name, ShiftAppearance.ResolveShiftColor(ov, i), !string.IsNullOrWhiteSpace(ov));
        }).ToList();
    }

    public void SetShiftColor(string kigou, string hex)
    {
        var st = _state;
        if (st is null || kigou.Length == 0) return;
        var m = new Dictionary<string, string>(st.ShiftColors) { [kigou] = hex.Trim() };
        ApplyDisplayOnly(st with { ShiftColors = m });
    }

    public void ResetShiftColor(string kigou)
    {
        var st = _state;
        if (st is null) return;
        ApplyDisplayOnly(st with { ShiftColors = Without(st.ShiftColors, kigou) });
    }

    /// <summary>[違反色] 違反セルの枠/マーカー色。予約キー "__vio__" に保存（状態スキーマ非変更）。</summary>
    public void SetViolationColor(string hex)
    {
        var st = _state;
        if (st is null || hex.Length == 0) return;
        var m = new Dictionary<string, string>(st.ShiftColors) { ["__vio__"] = hex.Trim() };
        ApplyDisplayOnly(st with { ShiftColors = m });
    }

    public void ResetViolationColor()
    {
        var st = _state;
        if (st is null) return;
        ApplyDisplayOnly(st with { ShiftColors = Without(st.ShiftColors, "__vio__") });
    }

    /// <summary>[違反色] 要調整(ソフト違反)の枠/マーカー色。予約キー "__vioSoft__"（空=既定の橙）。</summary>
    public void SetViolationSoftColor(string hex)
    {
        var st = _state;
        if (st is null || hex.Length == 0) return;
        var m = new Dictionary<string, string>(st.ShiftColors) { ["__vioSoft__"] = hex.Trim() };
        ApplyDisplayOnly(st with { ShiftColors = m });
    }

    public void ResetViolationSoftColor()
    {
        var st = _state;
        if (st is null) return;
        ApplyDisplayOnly(st with { ShiftColors = Without(st.ShiftColors, "__vioSoft__") });
    }

    /// <summary>[違反色/族別] 違反種別（族）ごとの個別色。予約キー "__vioFam_&lt;fam&gt;__"（例: __vioFam_c3n__）。
    /// 未設定の族は重大度色（__vio__/__vioSoft__）へフォールバック。</summary>
    public void SetViolationFamilyColor(string fam, string hex)
    {
        var st = _state;
        if (st is null || hex.Length == 0 || fam.Length == 0) return;
        var m = new Dictionary<string, string>(st.ShiftColors) { [$"__vioFam_{fam}__"] = hex.Trim() };
        ApplyDisplayOnly(st with { ShiftColors = m });
    }

    public void ResetViolationFamilyColor(string fam)
    {
        var st = _state;
        if (st is null) return;
        ApplyDisplayOnly(st with { ShiftColors = Without(st.ShiftColors, $"__vioFam_{fam}__") });
    }

    // ---- [見直し候補] 月次の修正から「基本ルールの見直し候補」を積む軽量メモ（セッション内のみ・state 非保存） ----
    public void AddReviewMemo(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var t = text.Trim();
        Ui.MessageIsError = false;
        if (Ui.ReviewMemos.Contains(t)) { Ui.Message = "すでに見直し候補にあります（条件タブ＞年間マスター）"; return; }
        Ui.ReviewMemos = Ui.ReviewMemos.Append(t).ToList();
        Ui.Message = $"見直し候補に追加しました（条件タブ＞年間マスター・{Ui.ReviewMemos.Count}件）";
    }

    public void RemoveReviewMemo(int index)
    {
        var l = Ui.ReviewMemos;
        if (index < 0 || index >= l.Count) return;
        Ui.ReviewMemos = l.Where((_, j) => j != index).ToList();
    }

    // ---- [3.645.0/仕様 5.3] 相談してから決める判断（セッション内のみ・state 非保存。出力も判定も止めない。Kotlin addConsult/removeConsult） ----
    public void AddConsult(ConsultItem item)
    {
        LogOp("I", OpLogText.ConsultKeepLine(item.Chain?.Label ?? item.Subject));
        Ui.MessageIsError = false;
        var withId = ConsultList.StampStaffId(item, Ui.StaffNames, Ui.StaffIds);
        var stamped = withId.StaffName is not null && withId.RosterKey == 0 ? withId with { RosterKey = ConsultList.RosterKeyOf(Ui.StaffNames) } : withId;
        var next = ConsultList.Add(Ui.Consults, stamped);
        if (next is null) { Ui.Message = ConsultList.Duplicate; return; }
        Ui.Consults = next;
        Ui.Message = ConsultList.Added;
    }

    // 相談は番号でなく項目そのもので指す（描いたあとに一覧が変わっても別の項目を操作しない＝統合仕様 DISP-5）。見つからなければ何もしない。
    /// <summary>相談の回答を 回答待ち→了承→不可 と切り替える（記録だけ＝勤務表は変えない。Kotlin <c>cycleConsultAnswer</c>）。</summary>
    public void CycleConsultAnswer(ConsultItem item)
    {
        var l = Ui.Consults;
        var k = l.ToList().IndexOf(item);
        if (k < 0) return;
        Ui.Consults = l.Select((c, j) => j == k ? c with { Answer = ConsultList.NextAnswer(ConsultAnswerOf(c)) } : c).ToList();
    }

    /// <summary>いま有効な回答（<see cref="ConsultList.AnswerOf"/>＝入れ替えの相談は案が変わると回答待ち）。</summary>
    public ConsultAnswer ConsultAnswerOf(ConsultItem c)
    {
        var sched = _currentSchedule; var st = _state;
        return sched is null || st is null ? c.Answer : ConsultList.AnswerOf(c, BoardKey(sched), StateKey(st));
    }

    /// <summary>相談中⇄保留（どちらも未解決＝違反は減らさない）。Kotlin <c>toggleConsultHold</c>。</summary>
    public void ToggleConsultHold(ConsultItem item)
    {
        var l = Ui.Consults;
        var k = l.ToList().IndexOf(item);
        if (k < 0) return;
        Ui.Consults = l.Select((c, j) => j == k ? c with { Held = !c.Held } : c).ToList();
    }

    public void RemoveConsult(ConsultItem item)
    {
        var l = Ui.Consults;
        var k = l.ToList().IndexOf(item);
        if (k < 0) return;
        Ui.Consults = l.Where((_, j) => j != k).ToList();
        LogOp("I", $"相談中を済にしました: {item.Subject}");
        PostOpNotice($"済にしました（{item.Subject}）", undoable: false);
    }

    /// <summary>[3.696.0] 「相談中」の札から取り消す（済と違い確認した記録にしない。Kotlin <c>cancelConsult</c>）。</summary>
    public void CancelConsult(ConsultItem item)
    {
        var l = Ui.Consults;
        var k = l.ToList().IndexOf(item);
        if (k < 0) return;
        Ui.Consults = l.Where((_, j) => j != k).ToList();
        LogOp("I", $"相談を取り消しました: {item.Subject}");
        PostOpNotice($"相談を取り消しました（{item.Subject}）", undoable: false);
    }

    public IReadOnlyList<string> GroupKigouList() => _state?.Groups.Select(g => g.Kigou).ToList() ?? new List<string>();

    /// <summary>[冗長除去/データ密度] 1日人数の上下限 [l〜u] を意味で圧縮して短く表す。見出しが「人数(上下限)」の
    /// 文脈を担うので、行は記号のみで足りる。l==u=ちょうどN / 下限のみ=N以上 / 上限のみ=N以下 / 両方=l〜u。</summary>
    private static string BoundLabel(string l, string u)
    {
        var lo = l.Length == 0 ? null : l;
        var hi = u.Length == 0 ? null : u;
        if (lo is not null && hi is not null && lo == hi) return $"ちょうど{lo}";
        if (lo is not null && hi is not null) return $"{lo}〜{hi}";
        if (lo is not null) return $"{lo} 以上";
        if (hi is not null) return $"{hi} 以下";
        return "制限なし";
    }

    public IReadOnlyList<ConstraintFamilyView> ConstraintFamilies()
    {
        var st = _state;
        if (st is null) return System.Array.Empty<ConstraintFamilyView>();
        static string Seq(IReadOnlyList<string> p)
        {
            var body = string.Join(" -> ", p.Where(x => x.Length > 0));
            return body.Length == 0 ? "(空)" : body;
        }
        // 1つだけの行は「X（1つだけ）」＝X→X と読めないように。禁止の並びでは全日禁止になることも添える。
        static string SeqRow(string family, IReadOnlyList<string> p)
        {
            var n = NormalizeSeq(p);
            if (n.Count != 1) return Seq(p);
            return family == "cons3n" ? $"{n[0]}（1つだけ）　{SingleForbiddenNote(n[0])}" : $"{n[0]}（1つだけ）";
        }
        return new List<ConstraintFamilyView>
        {
            // [用語統一/下流→上流] 節タイトルは違反チップ(breakdownLabels)の語彙を正として一致させる。
            new("cons1", "期間の制約（○日間で○回など）",
                st.Cons1.Select(c => $"{c.ShiftKigou}   {c.Day1}日で{c.Day2}回以上").ToList()),
            new("consGap", "シフトの間隔（次まで○日以上空ける）",
                (st.ConsGap ?? System.Array.Empty<GapRow>()).Select(c => $"{c.ShiftKigou}   次まで{c.Days}日以上空ける").ToList()),
            new("cons2", "個人の合計（回数）",
                st.Cons2.Select(c => $"{c.ShiftKigou}   合計{c.Count}回以上").ToList()),
            new("cons3", "守るとよい並び", st.Cons3.Select(c => SeqRow("cons3", c.Pattern)).ToList()),
            new("cons3n", "禁止の並び", st.Cons3n.Select(c => SeqRow("cons3n", c.Pattern)).ToList()),
            new("cons3m", "推奨の並び", st.Cons3m.Select(c => SeqRow("cons3m", c.Pattern)).ToList()),
            new("cons3mn", "回避の並び", st.Cons3mn.Select(c => SeqRow("cons3mn", c.Pattern)).ToList()),
            // [3.720.0 C-2] Kotlin ConstraintsView と同じ見出し・行の文（3.542.0）。
            new("cons3w", "希望の前日に禁止（必ず守る）",
                (st.Cons3w ?? System.Array.Empty<C3wRow>()).Select(c => $"{c.WishKigou} の希望の前日は {c.PrevKigou} 禁止").ToList()),
            new("cons41", "グループのレンジ（1日の人数の下限〜上限）",
                st.Cons41.Select(c => $"{c.GroupKigou}・{c.ShiftKigou}   {BoundLabel(c.L, c.U)}").ToList()),
            // [3.409.18] 「禁止/不可」はラベルとして実態（最軽量のソフト条件）と逆の約束をするため
            //   「できるだけ守る」を見出しへ明示。
            new("cons42", "グループペア禁止（同じ日に不可・できるだけ守る）",
                st.Cons42.Select(c => $"{c.G1Kigou}の{c.S1Kigou} ✕ {c.G2Kigou}の{c.S2Kigou}").ToList()),
            new("consFreeDay", "指定シフト以外の日（期間ごとに各職員○日以上）",
                (st.ConsFreeDay ?? System.Array.Empty<FreeDayRow>()).Select(c => $"{c.GroupKigou}：{c.Period}に {string.Join("・", c.Shifts)} 以外を{c.Min}日以上").ToList()),
            new("consAllHands", "全員がそろう日（期間ごとにグループ全員が出勤する日を○日以上）",
                (st.ConsAllHands ?? System.Array.Empty<AllHandsRow>()).Select(c => $"{c.GroupKigou}：{c.Period}に全員が {string.Join("・", c.Shifts)} 以外の日を{c.Days}日以上").ToList()),
        };
    }

    /// <summary>[スキルグループ専用ルール] C41s/C42s。スキルグループ定義の直下に co-locate して表示する。</summary>
    public IReadOnlyList<ConstraintFamilyView> SkillConstraintFamilies()
    {
        var st = _state;
        if (st is null) return System.Array.Empty<ConstraintFamilyView>();
        return new List<ConstraintFamilyView>
        {
            new("cons41s", "スキルグループのレンジ（1日の人数の下限〜上限）",
                st.Cons41s.Select(c => $"{c.GroupKigou}・{c.ShiftKigou}   {BoundLabel(c.L, c.U)}").ToList()),
            new("cons42s", "スキルグループペア禁止（同じ日に不可・できるだけ守る）",
                st.Cons42s.Select(c => $"{c.G1Kigou}の{c.S1Kigou} ✕ {c.G2Kigou}の{c.S2Kigou}").ToList()),
        };
    }

    public IReadOnlyList<string> SkillGroupKigouList() => _state?.SkillGroups.Select(g => g.Kigou).ToList() ?? new List<string>();

    // ---- 入力の入口ガード（Kotlin MagiConstraintsView.kt の純関数と同じ規則） ----

    internal const string DuplicateRowHint = "同じ条件がすでにあります";

    /// <summary>並びの正規化（先頭から最初の空白まで・最大5）。追加・変更・重複判定で同じ規則を使う。</summary>
    internal static List<string> NormalizeSeq(IReadOnlyList<string> pattern) =>
        pattern.Select(x => (x ?? "").Trim()).TakeWhile(x => x.Length > 0).Take(5).ToList();

    /// <summary>途中に空欄があるか（空欄の後ろに記号がある）。正規化で黙って切れる＝CSV 取込は同じ形を形式エラーで断る。</summary>
    internal static bool SeqHasGap(IReadOnlyList<string> pattern)
    {
        var cells = pattern.Select(x => (x ?? "").Trim()).ToList();
        var last = cells.FindLastIndex(x => x.Length > 0);
        return cells.Take(System.Math.Max(last, 0)).Any(x => x.Length == 0);
    }

    internal static string SeqFamilyJp(string family) => family switch
    {
        "cons3" => "守るとよい並び",
        "cons3n" => "禁止の並び",
        "cons3m" => "推奨の並び",
        "cons3mn" => "回避の並び",
        _ => family,
    };

    /// <summary>記号1つだけの禁止の並び＝そのシフトを置いた日がすべて違反になる（エンジンの意味論どおり）。</summary>
    internal static string SingleForbiddenNote(string kigou) => $"1つだけの禁止は、{kigou} をどの日にも置けなくします";

    /// <summary>禁止の並びへ記号1つだけを入れたときに入力欄の下へ添える注記（それ以外は null）。</summary>
    public string? SeqSingleNote(string family, IReadOnlyList<string> values)
    {
        if (family != "cons3n" || SeqHasGap(values)) return null;
        var n = NormalizeSeq(values);
        return n.Count == 1 ? SingleForbiddenNote(n[0]) : null;
    }

    /// <summary>族の全行の生値（<see cref="ConstraintRowValues"/> と同じ並び）。</summary>
    private static IReadOnlyList<IReadOnlyList<string>> RowsOf(MagiState st, string family) => family switch
    {
        "cons1" => st.Cons1.Select(c => (IReadOnlyList<string>)new[] { c.Day1, c.ShiftKigou, c.Day2 }).ToList(),
        "cons2" => st.Cons2.Select(c => (IReadOnlyList<string>)new[] { c.ShiftKigou, c.Count }).ToList(),
        "cons3" => st.Cons3.Select(c => c.Pattern).ToList(),
        "cons3n" => st.Cons3n.Select(c => c.Pattern).ToList(),
        "cons3m" => st.Cons3m.Select(c => c.Pattern).ToList(),
        "cons3mn" => st.Cons3mn.Select(c => c.Pattern).ToList(),
        "cons3w" => (st.Cons3w ?? System.Array.Empty<C3wRow>()).Select(c => (IReadOnlyList<string>)new[] { c.WishKigou, c.PrevKigou }).ToList(),
        "consGap" => (st.ConsGap ?? System.Array.Empty<GapRow>()).Select(c => (IReadOnlyList<string>)new[] { c.ShiftKigou, c.Days }).ToList(),
        "consFreeDay" => (st.ConsFreeDay ?? System.Array.Empty<FreeDayRow>()).Select(c => (IReadOnlyList<string>)new[] { c.GroupKigou, string.Join("・", c.Shifts), c.Period, c.Min }).ToList(),
        "consAllHands" => (st.ConsAllHands ?? System.Array.Empty<AllHandsRow>()).Select(c => (IReadOnlyList<string>)new[] { c.GroupKigou, string.Join("・", c.Shifts), c.Period, c.Days }).ToList(),
        "cons41" => st.Cons41.Select(c => (IReadOnlyList<string>)new[] { c.GroupKigou, c.ShiftKigou, c.L, c.U }).ToList(),
        "cons41s" => st.Cons41s.Select(c => (IReadOnlyList<string>)new[] { c.GroupKigou, c.ShiftKigou, c.L, c.U }).ToList(),
        "cons42" => st.Cons42.Select(c => (IReadOnlyList<string>)new[] { c.G1Kigou, c.S1Kigou, c.G2Kigou, c.S2Kigou }).ToList(),
        "cons42s" => st.Cons42s.Select(c => (IReadOnlyList<string>)new[] { c.G1Kigou, c.S1Kigou, c.G2Kigou, c.S2Kigou }).ToList(),
        _ => System.Array.Empty<IReadOnlyList<string>>(),
    };

    /// <summary>並び以外の族で値がすべて同じ行があるか（05 と 5 は同じ）。同じ行が2本だと違反が2倍に数えられ、
    /// 重みを変えずに優先度だけ変わる。既存の重複は消さない（入口で止めるだけ＝エンジンも dedup しない）。</summary>
    internal static bool RowDuplicate(MagiState st, string family, IReadOnlyList<string> values, int? excludeIndex = null)
    {
        static List<string> Norm(IReadOnlyList<string> v) =>
            v.Select(x => (x ?? "").Trim()).Select(x => int.TryParse(x, out var n) ? n.ToString() : x).ToList();
        var key = Norm(values);
        return RowsOf(st, family).Select((raw, idx) => (raw, idx)).Any(r => r.idx != excludeIndex && Norm(r.raw).SequenceEqual(key));
    }

    /// <summary>同じ並びが既にあれば、その族の日本語名（族をまたいで見る＝HARD の禁止と SOFT の回避へ同じ並びを
    /// 二重掛けしても評価は禁止側が支配し回避側は無意味）。Kotlin <c>ConstraintsView.duplicateOf</c>（3.482.0）。</summary>
    internal static string? SeqDuplicateOf(MagiState st, string family, IReadOnlyList<string> pattern, int? excludeIndex = null)
    {
        var key = string.Join("→", NormalizeSeq(pattern));
        if (key.Length == 0) return null;
        foreach (var fam in new[] { "cons3", "cons3n", "cons3m", "cons3mn" })
        {
            var rows = RowsOf(st, fam);
            for (var idx = 0; idx < rows.Count; idx++)
                if (!(fam == family && idx == excludeIndex) && string.Join("→", NormalizeSeq(rows[idx])) == key) return SeqFamilyJp(fam);
        }
        return null;
    }

    /// <summary>値がすべて同じ行があれば知らせて true（画面も <see cref="ConstraintInputError"/> で確定を止める）。</summary>
    private bool RowAlreadyExists(MagiState st, string family, IReadOnlyList<string> values, int? excludeIndex = null)
    {
        if (!RowDuplicate(st, family, values, excludeIndex)) return false;
        LogOp("W", $"制約の追加/変更を無視({family}): {string.Join(" ", values)} は登録済み");
        Ui.MessageIsError = true;
        Ui.Message = $"「{FamilyTitle(family)}」に同じ条件の行がすでにあるため、" + DuplicateRemedy(excludeIndex is not null);
        return true;
    }

    /// <summary>族の画面名（一覧の見出しの括弧より前）。</summary>
    private string FamilyTitle(string family)
    {
        var title = ConstraintFamilies().Concat(SkillConstraintFamilies()).FirstOrDefault(v => v.Key == family)?.Title;
        if (title is null) return "制約";
        var q = title.IndexOf('（');
        return q >= 0 ? title[..q] : title;
    }

    /// <summary>同じ行があって止めたときの「何」と「どうする」。追加は今ある行が効く、変更は値を変えるかこの行を消す。</summary>
    private static string DuplicateRemedy(bool update) =>
        update ? "変更しませんでした。別の値にするか、この行を削除してください" : "追加しませんでした（今ある行がそのまま使われます）";

    /// <summary>同じ並びが登録済み。別の族にあるなら、そちらを消せば入れられる（族をまたぐ二重掛けを止めているため）。</summary>
    private static string SeqDuplicateMessage(string family, IReadOnlyList<string> pat, string dupFam, bool update)
    {
        var head = $"同じ並び「{string.Join("→", pat)}」が「{dupFam}」にすでにあるため、";
        var verb = update ? "変更" : "追加";
        return dupFam == SeqFamilyJp(family) ? head + DuplicateRemedy(update) : head + $"{verb}しませんでした（「{dupFam}」の行を消すと{verb}できます）";
    }

    /// <summary>途中に空欄のある並びは断る（後ろが黙って切れ、1番目だけの禁止になりうる。CSV 取込も同じ形を形式エラーにする）。</summary>
    private bool SeqGapRejected(string family, IReadOnlyList<string> pattern, bool update)
    {
        if (!SeqHasGap(pattern)) return false;
        LogOp("W", $"制約の追加/変更を無視({family}): 並びの途中に空欄 {string.Join(",", pattern)}");
        Ui.MessageIsError = true;
        Ui.Message = $"「{SeqFamilyJp(family)}」の並びの途中に空欄があるため、{(update ? "変更" : "追加")}しませんでした。上から詰めて入れてください";
        return true;
    }

    /// <summary>同じ並びが（族をまたいで）既にあれば知らせて true。</summary>
    private bool SeqAlreadyExists(MagiState st, string family, List<string> pat, int? excludeIndex = null)
    {
        if (SeqDuplicateOf(st, family, pat, excludeIndex) is not { } dupFam) return false;
        LogOp("W", $"制約の追加/変更を無視({family}): {string.Join("→", pat)} は「{dupFam}」に登録済み");
        Ui.MessageIsError = true;
        Ui.Message = SeqDuplicateMessage(family, pat, dupFam, update: excludeIndex is not null);
        return true;
    }

    public void AddCons41s(string groupKigou, string shiftKigou, string l, string u)
    {
        var st = _state;
        if (st is null) return;
        if (RowAlreadyExists(st, "cons41s", new[] { groupKigou, shiftKigou, l, u })) return;
        LogOp("I", $"制約追加(スキル群回数): {groupKigou} {shiftKigou} {l.Trim()}〜{u.Trim()}");
        MutateConstraints(st with { Cons41s = st.Cons41s.Append(new C41Row(groupKigou, shiftKigou, l.Trim(), u.Trim())).ToList() });
    }

    public void AddCons42s(string g1, string g2, string s1, string s2)
    {
        var st = _state;
        if (st is null) return;
        if (RowAlreadyExists(st, "cons42s", new[] { g1, s1, g2, s2 })) return;
        LogOp("I", $"制約追加(スキル群組合せ禁止): {g1}{s1} & {g2}{s2}");
        MutateConstraints(st with { Cons42s = st.Cons42s.Append(new C42Row(g1, g2, s1, s2)).ToList() });
    }

    /// <summary>[3.720.0 C-2] 希望の前日に禁止（Kotlin <c>addCons3w</c>）。同じ組があれば知らせて足さない。</summary>
    public void AddCons3w(string wishKigou, string prevKigou)
    {
        var st = _state;
        if (st is null) return;
        var rows = st.Cons3w ?? System.Array.Empty<C3wRow>();
        if (rows.Any(r => r.WishKigou == wishKigou && r.PrevKigou == prevKigou))
        {
            Ui.MessageIsError = true;
            Ui.Message = $"「{wishKigou} の希望の前日は {prevKigou} 禁止」はすでにあるため、" + DuplicateRemedy(false);
            return;
        }
        LogOp("I", $"制約追加(希望前日禁止): {wishKigou} の希望の前日は {prevKigou} 禁止");
        MutateConstraints(st with { Cons3w = rows.Append(new C3wRow(wishKigou, prevKigou)).ToList() });
    }

    /// <summary>シフトの間隔（Kotlin <c>addConsGap</c>、Android 3.727.109）。同じ行があれば知らせて足さない。</summary>
    public void AddConsGap(string shiftKigou, string days)
    {
        var st = _state;
        if (st is null) return;
        if (RowAlreadyExists(st, "consGap", new[] { shiftKigou, days })) return;
        LogOp("I", $"制約追加(シフトの間隔): {shiftKigou} は次まで{days.Trim()}日以上空ける");
        MutateConstraints(st with { ConsGap = (st.ConsGap ?? System.Array.Empty<GapRow>()).Append(new GapRow(shiftKigou, days.Trim())).ToList() });
    }

    /// <summary>指定シフト以外の日（Kotlin <c>addConsFreeDay</c>、Android 3.727.146）。同じ行があれば知らせて足さない。</summary>
    public void AddConsFreeDay(string groupKigou, IReadOnlyList<string> shifts, string period, string min)
    {
        var st = _state;
        if (st is null) return;
        var xs = shifts.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();
        if (xs.Count == 0 || RowAlreadyExists(st, "consFreeDay", new[] { groupKigou, string.Join("・", xs), period.Trim(), min.Trim() })) return;
        LogOp("I", $"制約追加(指定シフト以外の日): {groupKigou} は {period.Trim()} に {string.Join("・", xs)} 以外を{min.Trim()}日以上");
        MutateConstraints(st with { ConsFreeDay = (st.ConsFreeDay ?? System.Array.Empty<FreeDayRow>()).Append(new FreeDayRow(groupKigou, xs, period.Trim(), min.Trim())).ToList() });
    }

    /// <summary>全員がそろう日（Kotlin <c>addConsAllHands</c>、Android 3.727.156）。同じ行があれば知らせて足さない。</summary>
    public void AddConsAllHands(string groupKigou, IReadOnlyList<string> shifts, string period, string days)
    {
        var st = _state;
        if (st is null) return;
        var xs = shifts.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();
        if (xs.Count == 0 || RowAlreadyExists(st, "consAllHands", new[] { groupKigou, string.Join("・", xs), period.Trim(), days.Trim() })) return;
        LogOp("I", $"制約追加(全員がそろう日): {groupKigou} の全員が {period.Trim()} に {string.Join("・", xs)} 以外の日を{days.Trim()}日以上");
        MutateConstraints(st with { ConsAllHands = (st.ConsAllHands ?? System.Array.Empty<AllHandsRow>()).Append(new AllHandsRow(groupKigou, xs, period.Trim(), days.Trim())).ToList() });
    }

    public void AddCons1(string day1, string shiftKigou, string day2)
    {
        var st = _state;
        if (st is null) return;
        if (RowAlreadyExists(st, "cons1", new[] { day1, shiftKigou, day2 })) return;
        LogOp("I", $"制約追加(連勤/休): {day1.Trim()}日に{shiftKigou}{day2.Trim()}回以上");
        MutateConstraints(st with { Cons1 = st.Cons1.Append(new C1Row(day1.Trim(), shiftKigou, day2.Trim())).ToList() });
    }

    public void AddCons2(string shiftKigou, string count)
    {
        var st = _state;
        if (st is null) return;
        if (RowAlreadyExists(st, "cons2", new[] { shiftKigou, count })) return;
        LogOp("I", $"制約追加(cons2): {shiftKigou} {count.Trim()}");
        MutateConstraints(st with { Cons2 = st.Cons2.Append(new C2Row(shiftKigou, count.Trim())).ToList() });
    }

    public void AddCons41(string groupKigou, string shiftKigou, string l, string u)
    {
        var st = _state;
        if (st is null) return;
        if (RowAlreadyExists(st, "cons41", new[] { groupKigou, shiftKigou, l, u })) return;
        LogOp("I", $"制約追加(群回数): {groupKigou} {shiftKigou} {l.Trim()}〜{u.Trim()}");
        MutateConstraints(st with { Cons41 = st.Cons41.Append(new C41Row(groupKigou, shiftKigou, l.Trim(), u.Trim())).ToList() });
    }

    public void AddCons42(string g1, string g2, string s1, string s2)
    {
        var st = _state;
        if (st is null) return;
        if (RowAlreadyExists(st, "cons42", new[] { g1, s1, g2, s2 })) return;
        LogOp("I", $"制約追加(群組合せ禁止): {g1}{s1} & {g2}{s2}");
        MutateConstraints(st with { Cons42 = st.Cons42.Append(new C42Row(g1, g2, s1, s2)).ToList() });
    }

    public void AddCons3(string family, IReadOnlyList<string> pattern)
    {
        var st = _state;
        if (st is null) return;
        if (SeqGapRejected(family, pattern, update: false)) return;
        // Level Zero loads cons3 by reading day columns until the first blank (truncate at
        // first blank, max 5 days), not by removing all blanks. Match that here.
        var pat = NormalizeSeq(pattern);
        if (pat.Count == 0) return;
        if (SeqAlreadyExists(st, family, pat)) return;
        LogOp("I", $"制約追加({family}): {string.Join("→", pat)}");
        MagiState? next = family switch
        {
            "cons3" => st with { Cons3 = st.Cons3.Append(new C3Row(pat)).ToList() },
            "cons3n" => st with { Cons3n = st.Cons3n.Append(new C3Row(pat)).ToList() },
            "cons3m" => st with { Cons3m = st.Cons3m.Append(new C3Row(pat)).ToList() },
            "cons3mn" => st with { Cons3mn = st.Cons3mn.Append(new C3Row(pat)).ToList() },
            _ => null,
        };
        MutateConstraints(next);
    }

    public void RemoveConstraint(string family, int index)
    {
        var st = _state;
        if (st is null) return;
        // [3.271.0, 実機ログ起因] index を先に検証する。旧: 検証なしで先にログ→mutate のため、
        //   リスト縮小後の古い index（連続タップ等）でも幻ログ＋無駄な undo/保存/再検査が走っていた。
        int? size = family switch
        {
            "cons1" => st.Cons1.Count,
            "cons2" => st.Cons2.Count,
            "cons3" => st.Cons3.Count,
            "cons3n" => st.Cons3n.Count,
            "cons3m" => st.Cons3m.Count,
            "cons3mn" => st.Cons3mn.Count,
            "cons3w" => st.Cons3w?.Count ?? 0,
            "consGap" => st.ConsGap?.Count ?? 0,
            "consFreeDay" => st.ConsFreeDay?.Count ?? 0,
            "consAllHands" => st.ConsAllHands?.Count ?? 0,
            "cons41" => st.Cons41.Count,
            "cons42" => st.Cons42.Count,
            "cons41s" => st.Cons41s.Count,
            "cons42s" => st.Cons42s.Count,
            _ => null,
        };
        if (size is null) return;
        if (index < 0 || index >= size)
        {
            LogOp("W", $"制約削除を無視: {family}[{index}] は存在しません（削除済みの行への連続タップ等）");
            return;
        }
        LogOp("I", $"制約削除: {family}[{index}]");
        static List<T> Without<T>(IReadOnlyList<T> l, int i) => l.Where((_, idx) => idx != i).ToList();
        var view = ConstraintFamilies().Concat(SkillConstraintFamilies()).FirstOrDefault(v => v.Key == family);
        var row = view is not null && index < view.Rows.Count ? System.Text.RegularExpressions.Regex.Replace(view.Rows[index].Trim(), @"\s{2,}", " ") : null;
        var notice = $"{view?.Title.Split('（')[0] ?? "制約"}の行を削除しました" + (row is null ? "" : $"（{row}）");
        MagiState? next = family switch
        {
            "cons1" => st with { Cons1 = Without(st.Cons1, index) },
            "cons2" => st with { Cons2 = Without(st.Cons2, index) },
            "cons3" => st with { Cons3 = Without(st.Cons3, index) },
            "cons3n" => st with { Cons3n = Without(st.Cons3n, index) },
            "cons3m" => st with { Cons3m = Without(st.Cons3m, index) },
            "cons3mn" => st with { Cons3mn = Without(st.Cons3mn, index) },
            "cons3w" => st with { Cons3w = Without(st.Cons3w ?? System.Array.Empty<C3wRow>(), index) },
            "consGap" => st with { ConsGap = Without(st.ConsGap ?? System.Array.Empty<GapRow>(), index) },
            "consFreeDay" => st with { ConsFreeDay = Without(st.ConsFreeDay ?? System.Array.Empty<FreeDayRow>(), index) },
            "consAllHands" => st with { ConsAllHands = Without(st.ConsAllHands ?? System.Array.Empty<AllHandsRow>(), index) },
            "cons41" => st with { Cons41 = Without(st.Cons41, index) },
            "cons42" => st with { Cons42 = Without(st.Cons42, index) },
            "cons41s" => st with { Cons41s = Without(st.Cons41s, index) },
            "cons42s" => st with { Cons42s = Without(st.Cons42s, index) },
            _ => null,
        };
        MutateConstraints(next, notice);
    }

    /// <summary>[制約編集/実機指摘「登録した制約の変更ができない」] 行の生値（編集ダイアログのプリフィル用）。
    /// 値の並びは追加ダイアログの入力順と同じ:
    /// cons1=[日数,シフト,回数] / cons2=[シフト,回数] / cons3系=並び(最大5) /
    /// cons41(s)=[群,シフト,下限,上限] / cons42(s)=[群1,シフト1,群2,シフト2]。</summary>
    public IReadOnlyList<string>? ConstraintRowValues(string family, int index)
    {
        var st = _state;
        if (st is null || index < 0) return null;
        return family switch
        {
            "cons1" => index < st.Cons1.Count ? new List<string> { st.Cons1[index].Day1, st.Cons1[index].ShiftKigou, st.Cons1[index].Day2 } : null,
            "cons2" => index < st.Cons2.Count ? new List<string> { st.Cons2[index].ShiftKigou, st.Cons2[index].Count } : null,
            "cons3" => index < st.Cons3.Count ? st.Cons3[index].Pattern.ToList() : null,
            "cons3n" => index < st.Cons3n.Count ? st.Cons3n[index].Pattern.ToList() : null,
            "cons3m" => index < st.Cons3m.Count ? st.Cons3m[index].Pattern.ToList() : null,
            "cons3mn" => index < st.Cons3mn.Count ? st.Cons3mn[index].Pattern.ToList() : null,
            "cons3w" => st.Cons3w is { } w && index < w.Count ? new List<string> { w[index].WishKigou, w[index].PrevKigou } : null,
            "consGap" => st.ConsGap is { } g && index < g.Count ? new List<string> { g[index].ShiftKigou, g[index].Days } : null,
            "consFreeDay" => st.ConsFreeDay is { } f && index < f.Count ? new List<string> { f[index].GroupKigou, string.Join("・", f[index].Shifts), f[index].Period, f[index].Min } : null,
            "consAllHands" => st.ConsAllHands is { } h && index < h.Count ? new List<string> { h[index].GroupKigou, string.Join("・", h[index].Shifts), h[index].Period, h[index].Days } : null,
            "cons41" => index < st.Cons41.Count ? new List<string> { st.Cons41[index].GroupKigou, st.Cons41[index].ShiftKigou, st.Cons41[index].L, st.Cons41[index].U } : null,
            "cons41s" => index < st.Cons41s.Count ? new List<string> { st.Cons41s[index].GroupKigou, st.Cons41s[index].ShiftKigou, st.Cons41s[index].L, st.Cons41s[index].U } : null,
            "cons42" => index < st.Cons42.Count ? new List<string> { st.Cons42[index].G1Kigou, st.Cons42[index].S1Kigou, st.Cons42[index].G2Kigou, st.Cons42[index].S2Kigou } : null,
            "cons42s" => index < st.Cons42s.Count ? new List<string> { st.Cons42s[index].G1Kigou, st.Cons42s[index].S1Kigou, st.Cons42s[index].G2Kigou, st.Cons42s[index].S2Kigou } : null,
            _ => null,
        };
    }

    /// <summary>
    /// [制約編集] 追加・変更の入力検証（Android は選択式と数字キーボードで構造的に防ぐ。WinUI は自由入力なので入口で止める）。
    /// values の並びは <see cref="ConstraintRowValues"/>／入力欄と同じ。null＝問題なし、それ以外＝入力欄の近くに出す理由。
    /// 数値欄は非負整数、cons1 は 1 ≤ 回数 ≤ 日数 ≤ 期間日数、cons41 系は空欄可・下限 ≤ 上限、記号は現在の定義に存在。
    /// エンジンは数値変換の失敗を 0 などへ落とすため、登録できたのに効かない制約を作らない。
    /// </summary>
    /// <param name="editIndex">変更中の行（重複判定で自分自身を除く）。追加は null。</param>
    public string? ConstraintInputError(string family, IReadOnlyList<string> values, int? editIndex = null)
    {
        var err = ConstraintInputErrorCore(family, values);
        if (err is not null || _state is not { } st) return err;
        if (family is "cons3" or "cons3n" or "cons3m" or "cons3mn")
            return SeqDuplicateOf(st, family, values, editIndex) is { } dupFam ? $"この並びは「{dupFam}」に登録済みです。" : null;
        return RowDuplicate(st, family, values, editIndex) ? DuplicateRowHint + "。" : null;
    }

    private string? ConstraintInputErrorCore(string family, IReadOnlyList<string> values)
    {
        var st = _state;
        if (st is null) return "データを読み込んでください。";
        var v = values.Select(x => (x ?? "").Trim()).ToList();
        string G(int i) => i < v.Count ? v[i] : "";
        var shifts = st.Shifts.Select(x => x.Kigou).ToHashSet();
        var groups = st.Groups.Select(x => x.Kigou).ToHashSet();
        var skills = st.SkillGroups.Select(x => x.Kigou).ToHashSet();
        static bool NonNeg(string s, out int n) => int.TryParse(s, out n) && n >= 0;
        string? Shift(string s) => shifts.Contains(s) ? null : $"シフト記号「{s}」は現在の設定にありません。";
        string? Group(string s, bool skill) => (skill ? skills : groups).Contains(s) ? null : $"{(skill ? "スキルグループ" : "グループ")}記号「{s}」は現在の設定にありません。";
        switch (family)
        {
            case "cons1":
                if (G(0).Length == 0 || G(1).Length == 0 || G(2).Length == 0) return "すべての項目を入れてください。";
                if (!NonNeg(G(0), out var d1) || d1 < 1) return "「窓の日数」は 1 以上の整数で入れてください。";
                if (!NonNeg(G(2), out var d2) || d2 < 1) return "最低回数は 1 以上の整数で入れてください。";
                if (d2 > d1) return "「最低回数」は「窓の日数」以下にしてください（超えると必ず違反になります）。";
                if (st.DayCount > 0 && d1 > st.DayCount) return $"「窓の日数」は期間（{st.DayCount}日）以下にしてください。";
                return Shift(G(1));
            case "cons2":
                if (G(0).Length == 0 || G(1).Length == 0) return "すべての項目を入れてください。";
                if (!NonNeg(G(1), out var c2) || c2 < 1) return "合計回数は 1 以上の整数で入れてください。";
                if (MagiConstraintsView.Cons2InputError(G(1), st.DayCount) is { } c2Err) return c2Err + "。";
                return Shift(G(0));
            case "cons3": case "cons3n": case "cons3m": case "cons3mn":
            {
                if (v.All(x => x.Length == 0)) return "少なくとも1日目を入れてください。";
                if (SeqHasGap(v)) return "並びの途中に空欄があります。上から詰めて入れてください。";
                foreach (var x in v.Where(x => x.Length > 0)) { var e = Shift(x); if (e is not null) return e; }
                return null;
            }
            case "cons41": case "cons41s":
            {
                var skill = family == "cons41s";
                if (G(0).Length == 0 || G(1).Length == 0) return skill ? "スキルグループ記号とシフト記号を入れてください。" : "グループ記号とシフト記号を入れてください。";
                if (G(2).Length > 0 && !NonNeg(G(2), out _)) return "下限は 0 以上の整数か空欄にしてください。";
                if (G(3).Length > 0 && !NonNeg(G(3), out _)) return "上限は 0 以上の整数か空欄にしてください。";
                if (G(2).Length == 0 && G(3).Length == 0) return "下限か上限のどちらかを入れてください。";
                if (V6SanityPort.RangeOrderConflict(G(2), G(3)) is not null) return "下限は上限以下にしてください。";
                return Group(G(0), skill) ?? Shift(G(1));
            }
            case "consGap":
                if (G(0).Length == 0 || G(1).Length == 0) return "シフト記号と日数を入れてください。";
                if (!int.TryParse(G(1), out _)) return "日数は整数で入れてください。";
                if (MagiConstraintsView.ConsGapInputError(G(1), st.DayCount) is { } gapErr) return gapErr + "。";
                return Shift(G(0));
            case "consFreeDay":
            case "consAllHands":
            {
                var xs = G(1).Split('・').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                if (G(0).Length == 0 || xs.Count == 0 || G(2).Length == 0 || G(3).Length == 0) return "グループ・シフト・期間・日数を入れてください。";
                if (!int.TryParse(G(3), out _)) return "日数は整数で入れてください。";
                if (MagiConstraintsView.ConsFreeDayInputError(G(2), G(3), st.StartDate, st.DayCount) is { } fdErr) return fdErr + "。";
                return Group(G(0), false) ?? xs.Select(Shift).FirstOrDefault(e => e is not null);
            }
            case "cons3w":
                if (G(0).Length == 0 || G(1).Length == 0) return "希望のシフトと前日に禁止するシフトを入れてください。";
                return Shift(G(0)) ?? Shift(G(1));
            case "cons42": case "cons42s":
            {
                var skill = family == "cons42s";
                if (G(0).Length == 0 || G(1).Length == 0 || G(2).Length == 0 || G(3).Length == 0) return "すべての項目を入れてください。";
                return Group(G(0), skill) ?? Shift(G(1)) ?? Group(G(2), skill) ?? Shift(G(3));
            }
            default:
                return "種類を選んでください。";
        }
    }

    /// <summary>[制約編集] 行を同じ位置で置き換える。values の並びは <see cref="ConstraintRowValues"/> と同一。
    /// cons3系は追加(<see cref="AddCons3"/>)と同じ正規化（先頭から最初の空白まで・最大5）。</summary>
    public void UpdateConstraint(string family, int index, IReadOnlyList<string> values)
    {
        var st = _state;
        if (st is null) return;
        var v = values.Select(x => x.Trim()).ToList();
        string G(int i) => i < v.Count ? v[i] : "";
        static List<T> Replaced<T>(IReadOnlyList<T> l, int i, T x) => l.Select((e, idx) => idx == i ? x : e).ToList();
        // 変更でも値の重複を止める（並び4族は下の SeqAlreadyExists）。
        if ((family is "cons1" or "cons2" or "cons41" or "cons41s" or "cons42" or "cons42s" or "cons3w" or "consGap" or "consFreeDay" or "consAllHands") && RowAlreadyExists(st, family, v, index)) return;

        MagiState? next;
        switch (family)
        {
            case "cons1":
                if (index < 0 || index >= st.Cons1.Count) return;
                next = st with { Cons1 = Replaced(st.Cons1, index, new C1Row(G(0), G(1), G(2))) };
                break;
            case "cons2":
                if (index < 0 || index >= st.Cons2.Count) return;
                next = st with { Cons2 = Replaced(st.Cons2, index, new C2Row(G(0), G(1))) };
                break;
            case "cons41":
                if (index < 0 || index >= st.Cons41.Count) return;
                next = st with { Cons41 = Replaced(st.Cons41, index, new C41Row(G(0), G(1), G(2), G(3))) };
                break;
            case "cons41s":
                if (index < 0 || index >= st.Cons41s.Count) return;
                next = st with { Cons41s = Replaced(st.Cons41s, index, new C41Row(G(0), G(1), G(2), G(3))) };
                break;
            case "cons42":
                if (index < 0 || index >= st.Cons42.Count) return;
                next = st with { Cons42 = Replaced(st.Cons42, index, new C42Row(G(0), G(2), G(1), G(3))) };
                break;
            case "cons42s":
                if (index < 0 || index >= st.Cons42s.Count) return;
                next = st with { Cons42s = Replaced(st.Cons42s, index, new C42Row(G(0), G(2), G(1), G(3))) };
                break;
            case "consGap":
                if (st.ConsGap is not { } g || index < 0 || index >= g.Count) return;
                next = st with { ConsGap = Replaced(g, index, new GapRow(G(0), G(1))) };
                break;
            case "consFreeDay":
                if (st.ConsFreeDay is not { } f || index < 0 || index >= f.Count) return;
                next = st with { ConsFreeDay = Replaced(f, index, new FreeDayRow(G(0), G(1).Split('・').Select(x => x.Trim()).Where(x => x.Length > 0).ToList(), G(2), G(3))) };
                break;
            case "consAllHands":
                if (st.ConsAllHands is not { } h || index < 0 || index >= h.Count) return;
                next = st with { ConsAllHands = Replaced(h, index, new AllHandsRow(G(0), G(1).Split('・').Select(x => x.Trim()).Where(x => x.Length > 0).ToList(), G(2), G(3))) };
                break;
            case "cons3w":
                if (st.Cons3w is not { } w || index < 0 || index >= w.Count) return;
                next = st with { Cons3w = Replaced(w, index, new C3wRow(G(0), G(1))) };
                break;
            case "cons3": case "cons3n": case "cons3m": case "cons3mn":
                if (SeqGapRejected(family, v, update: true)) return;
                var pat = NormalizeSeq(v);
                if (pat.Count == 0) return;
                if (SeqAlreadyExists(st, family, pat, index)) return;
                next = family switch
                {
                    "cons3" => index < st.Cons3.Count ? st with { Cons3 = Replaced(st.Cons3, index, new C3Row(pat)) } : null,
                    "cons3n" => index < st.Cons3n.Count ? st with { Cons3n = Replaced(st.Cons3n, index, new C3Row(pat)) } : null,
                    "cons3m" => index < st.Cons3m.Count ? st with { Cons3m = Replaced(st.Cons3m, index, new C3Row(pat)) } : null,
                    _ => index < st.Cons3mn.Count ? st with { Cons3mn = Replaced(st.Cons3mn, index, new C3Row(pat)) } : null,
                };
                if (next is null) return;
                break;
            default:
                return;
        }
        LogOp("I", $"制約変更: {family}[{index}] → {string.Join(" ", v.Where(x => x.Length > 0))}");
        MutateConstraints(next);
    }

    /// <summary>
    /// [設定ミスのワンタップ修正] Kotlin原本 <c>applySettingFix(issue: SettingIssue)</c>
    /// （行1946-2015）の移植。<see cref="SettingIssue.Action"/> ごとに新しい <see cref="MagiState"/> を
    /// 組み立て、組み立てられた場合のみ操作ログ＋<see cref="ApplyStructure(MagiState, string)"/>（Undo・自動保存・
    /// 再チェック付き）を呼ぶ。各分岐のガード（Kotlinの <c>?: return</c>）は
    /// <see cref="SettingFixLogic.Apply"/> 内の早期 <c>return null</c> として保持する
    /// （どちらも「何もしない」という同一の観測可能な結果になる——Kotlin原本の <c>return</c> は
    /// <c>applySettingFix</c> 全体を抜けるが、その後に残るのは <c>if (ns != null)</c> だけなので
    /// null を返して素通りさせるのと結果は同じ）。
    /// </summary>
    public void ApplySettingFix(SettingIssue issue)
    {
        var s = _state;
        if (s is null) return;
        var ns = SettingFixLogic.Apply(s, issue);
        if (ns is not null)
        {
            LogOp("I", $"設定ミスの修正を適用: {issue.Action} @ {issue.Where}");
            AgentDecisionApproved();
            ApplyStructure(ns);
        }
        else if (SettingFixLogic.WishAlreadyRemoved(s, issue))
        {
            Ui.MessageIsError = false;
            Ui.Message = SettingFixLogic.WishAlreadyRemovedMessage;
        }
        else if (SettingFixLogic.WishChanged(s, issue))
        {
            Ui.MessageIsError = true;
            Ui.Message = SettingFixLogic.WishChangedMessage;
        }
        else if (SettingFixLogic.WishDiagnosisStale(s, issue))
        {
            Ui.MessageIsError = true;
            Ui.Message = SettingFixLogic.WishStaleMessage;
        }
        else if (issue.Action == SettingFixAction.DeleteDupSeq)
        {
            // 診断からタップまでに行が変わっていたときは黙って何も起きないより、戻すものが無いことを伝える。
            Ui.MessageIsError = true;
            Ui.Message = $"{issue.Where} の重複は見つかりませんでした（すでに変更されています）。条件タブ＞年間マスター＞ルールで確かめてください";
        }
    }

    // ===== 実行中ガード（構造編集向け）・構造編集の土台 =====

    /// <summary>
    /// [3.405.0] 盤面セルを編集できない状態なら、理由を出して true を返す。**画面がシートを開く前に
    /// 同じ判定を使う**ためのもの（<see cref="SetCell"/> 等が使う文言と1文字も違わないよう同じ定数を読む）。
    /// 旧: セルはいつでもタップでき、シートは「タップで割当を即変更。」と言い切ってから拒否していた＝
    /// 形が約束したことを守れていなかった。開かなければ約束は嘘にならない。
    /// </summary>
    public bool EditBlockedNow()
    {
        if (!OptimizeInFlight()) return false;
        Ui.Message = BusyEditMessage();
        Ui.MessageIsError = true;
        return true;
    }

    private string BusyEditMessage() => $"{BusyWhat()}の実行中は編集できません。終わってから、もう一度お試しください";

    private bool StructuralEditBlocked()
    {
        if (!OptimizeInFlight()) return false;
        LogOp("W", $"{BusyWhat()}の実行中のため設定変更を取り消しました（終わってから、または「やめる」の後にどうぞ）");
        Ui.MessageIsError = true;
        Ui.Message = $"{BusyWhat()}の実行中は設定を変更できません。終わるか「やめる」を押してから、もう一度お試しください。";
        return true;
    }

    private void MutateConstraints(MagiState? newState, string? notice = null)
    {
        if (newState is null) return;
        if (StructuralEditBlocked()) return;
        var undoable = PushUndo();
        _state = newState;
        Ui.ConstraintsEdited = true;
        if (notice is not null) PostOpNotice(notice, undoable);
        RefreshCheck();
        AutoSave();
    }

    // ---- ws1 initial setup ----------------------------------------------------

    /// <summary>Snapshot of the ws1 (初期設定) data for the editor. Recomputed per call (cheap).</summary>
    public sealed record Ws1View(
        string StartDate, string EndDate, int Days, bool Use2,
        IReadOnlyList<Shift> Shifts, IReadOnlyList<Group> Groups, IReadOnlyList<Staff> Staff,
        IReadOnlyList<IReadOnlyList<int>> GroupShift,
        IReadOnlyList<IReadOnlyList<string>> GroupShiftApt);

    public Ws1View? Ws1()
    {
        var st = _state;
        if (st is null) return null;
        var days = _currentSchedule is { Length: > 0 } sc ? sc[0].Length : st.DayCount;
        return new Ws1View(st.StartDate, st.EndDate, days, st.Use2Patterns, st.Shifts, st.Groups, st.StaffList, st.GroupShift, st.GroupShiftApt);
    }

    private void ApplyStructure(MagiState ns, string? notice = null)
    {
        if (StructuralEditBlocked()) return;
        var undoable = PushUndo();
        _state = ns;
        Ui.StructureEdited = true;
        if (notice is not null) PostOpNotice(notice, undoable);
        RefreshCheck();
        AutoSave();
    }

    /// <summary>表示だけの変更（ShiftColors はエンジンに影響しない＝<see cref="StateFingerprint"/> も読まない）。他の案・改善提案を消さず
    /// 検査も回さない。直前の undo が同じ色の対象への変更で差が表示色だけなら積み増さない（見本色の試行を1つの「元に戻す」に）。</summary>
    internal void ApplyDisplayOnly(MagiState ns)
    {
        var st = _state;
        if (st is null) return;
        if (SameColors(ns.ShiftColors, st.ShiftColors)) return;
        if (StructuralEditBlocked()) return;
        var top = _undoStack.Last?.Value;
        var sched = _currentSchedule;
        var key = DisplayOnlyUndo.ColorKey(st.ShiftColors, ns.ShiftColors);
        var continuing = top is not null && top.ColorKey == key && sched is not null &&
            DisplayOnlyUndo.DiffersOnlyInColors(top.State, top.Schedule, st, sched);
        if (continuing) { _redoStack.Clear(); Ui.CanRedo = false; }
        else PushUndo(invalidate: false, colorKey: key);
        _state = ns;
        Ui.StructureEdited = true;
        ApplyShiftColorsToUi(ns);
        AutoSave();
    }

    private static bool SameColors(IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);

    /// <summary>[テスト可視性のための追加] 直近の <see cref="ApplyStructureWithMessage(MagiState, string)"/>
    /// 呼出しが起動する背景再チェック（構造未読込・スケジュール未読込の即応パスでは null のまま）。</summary>
    internal System.Threading.Tasks.Task? LastApplyStructureWithMessageTask { get; private set; }

    /// <summary>
    /// 構造変更(ns)を適用し、再チェック後に独自の完了メッセージを表示（コンポーネント別取込・apt全リセット等で使用）。
    /// <see cref="RefreshCheck"/> と同じ <c>_checkSeq</c>/<c>_checkCts</c> を共有する——「いま生きている
    /// 自動チェックは常に1つだけ」という取消の意味論を保つため。
    /// </summary>
    private void ApplyStructureWithMessage(MagiState ns, string doneMessage)
    {
        if (StructuralEditBlocked()) return;
        PushUndo();
        _state = ns;
        AutoSave();
        var sched = _currentSchedule?.Copy2D();
        if (sched is null)
        {
            Ui.MessageIsError = false;
            Ui.StructureEdited = true;
            Ui.Message = doneMessage;
            LastApplyStructureWithMessageTask = null;
            return;
        }
        var seq = ++_checkSeq;
        _checkCts?.Cancel();
        Ui.MessageIsError = false;
        Ui.Running = true;
        Ui.StructureEdited = true;
        Ui.Message = $"{doneMessage}（問題がないか調べています…）";
        var cts = new System.Threading.CancellationTokenSource();
        _checkCts = cts;
        LastApplyStructureWithMessageTask = ApplyStructureWithMessageCoreAsync(ns, sched, doneMessage, seq, cts.Token);
    }

    private async System.Threading.Tasks.Task ApplyStructureWithMessageCoreAsync(
        MagiState ns, int[][] sched, string doneMessage, long seq, System.Threading.CancellationToken ct)
    {
        try
        {
            var r = await System.Threading.Tasks.Task.Run(() => V6FinalPort.HandleCheck(ns, sched), ct);
            if (seq != _checkSeq) return;
            await PushReportAsync(ns, r.Schedule, r.Report, transform: ui =>
            {
                ui.MessageIsError = false;
                ui.Running = OptimizeInFlight();
                ui.Message = $"{doneMessage}｜{AnalysisTriage.ReportCountsText(r.Report.Breakdown)}";
            }, ct: ct);
        }
        catch (System.OperationCanceledException)
        {
            if (seq == _checkSeq)
            {
                Ui.MessageIsError = false;
                Ui.Running = OptimizeInFlight();
                Ui.Message = $"{doneMessage}（調べるのを止めました）";
            }
            throw;
        }
        catch (System.Exception e)
        {
            if (seq == _checkSeq)
            {
                Ui.MessageIsError = true;
                Ui.Running = OptimizeInFlight();
                Ui.Message = $"{doneMessage}（問題がないか調べられませんでした: {FailureWords.Of(e, FailureKind.Engine)}。設定タブの「詳細設定」にある「問題がないか調べる」で調べ直せます）";
            }
        }
    }

    /// <summary>休シフトの index（ShiftRole.Rest解決。読み込み前・休が無い設定は -1＝番兵、[backlog#24]）。
    /// 回数マトリクスが休の目標ズレを別色にするために読む。</summary>
    public int RestShiftIndex() => _state is null ? -1 : ScheduleUtil.RestShiftIndex(_state) ?? -1;

    /// <summary>[目標の検算] シフトごとの「適切回数(apt)の合計 vs それを受け止められる上限」。
    /// <see cref="V6SanityPort.AptBalances(MagiState, Problem?)"/> をそのまま返す＝設定ミス診断（検査6-C）と
    /// 同じ単一ソース。盤面を参照しないので、勤務表を作る前（未計算）でも目標を触るたびに正しい値が出る。</summary>
    public IReadOnlyList<AptBalance> AptBalances()
    {
        var st = _state;
        if (st is null) return System.Array.Empty<AptBalance>();
        try { return V6SanityPort.AptBalances(st); } catch { return System.Array.Empty<AptBalance>(); }
    }

    /// <summary>
    /// [壁になっている禁止の並びを緩める] ForbiddenDiag が「崩せない」と判定した禁止連続(c3n)ルールを、
    /// その場で削除する。制約画面まで行って該当行を探す必要をなくすための導線。
    ///
    /// データを変えるのは**利用者の明示操作**（HF77 に抵触しない）。<see cref="ApplyStructureWithMessage"/>
    /// 経由なので Undo 可・自動再診断・自動保存される。同じ並びが重複登録されている場合は全件まとめて消す。
    ///
    /// キーは <c>Problem.ResolveC3</c> と同じ意味論（**最初の空白まで**を本体とする）で作る。
    /// </summary>
    public void RelaxForbiddenRule(string seqLabel)
    {
        if (OptimizeInFlight())
        {
            Ui.MessageIsError = true;
            Ui.Message = $"{BusyWhat()}の実行中は設定を変更できません。終わってからもう一度お試しください";
            return;
        }
        var s = _state;
        if (s is null) return;
        var remain = s.Cons3n.Where(r => V6SanityPort.C3SeqKey(r.Pattern) != seqLabel).ToList();
        var removed = s.Cons3n.Count - remain.Count;
        if (removed == 0)
        {
            Ui.MessageIsError = true;
            Ui.Message = $"禁止の並び「{seqLabel}」は見つかりませんでした（すでに変更されています）。条件タブ＞年間マスター＞ルールで確かめてください";
            return;
        }
        LogOp("I", $"禁止の並びを削除: {seqLabel}（{removed}件）");
        AgentDecisionApproved();
        ApplyStructureWithMessage(s with { Cons3n = remain }, $"禁止の並び「{seqLabel}」を削除しました（{removed}件・元に戻せます）");
    }

    // ===== 小さな辞書ユーティリティ（Kotlin の `Map<K,V> - key` に相当） =====

    private static IReadOnlyDictionary<string, string> Without(IReadOnlyDictionary<string, string> m, string key)
    {
        if (!m.ContainsKey(key)) return m;
        var d = new Dictionary<string, string>(m);
        d.Remove(key);
        return d;
    }

    private static IReadOnlyDictionary<string, int> Without(IReadOnlyDictionary<string, int> m, string key)
    {
        if (!m.ContainsKey(key)) return m;
        var d = new Dictionary<string, int>(m);
        d.Remove(key);
        return d;
    }

    private static IReadOnlyDictionary<string, MagiEngine.Model.Range> Without(IReadOnlyDictionary<string, MagiEngine.Model.Range> m, string key)
    {
        if (!m.ContainsKey(key)) return m;
        var d = new Dictionary<string, MagiEngine.Model.Range>(m);
        d.Remove(key);
        return d;
    }
}
