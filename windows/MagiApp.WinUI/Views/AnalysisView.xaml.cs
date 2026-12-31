using System.ComponentModel;
using System.Collections.Generic;
using System.Linq;
using MagiApp.ViewModels;
using MagiEngine.V6;
using Microsoft.UI;
using MagiApp.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace MagiApp.WinUI.Views;

/// <summary>
/// 「今月」の下半分（残っている問題・設定の見直し・くわしい診断、クラスKDocは AnalysisView.xaml 参照）。
///
/// 描画は <see cref="Render"/> が <see cref="MagiViewModel.Ui"/> を読んで x:Name 付きの
/// <see cref="StackPanel"/> を作り直す方式（<c>ScheduleView.RenderSchedule</c> と同じ——
/// 内訳の行数も設定ミスの件数も可変で、XAML の静的テンプレートでは表現しづらい）。
/// このビューは <see cref="MagiViewModel"/> の状態を一切変更しない。
/// </summary>
public sealed partial class AnalysisView : UserControl, ITabView
{
    /// <summary>診断ログの表示上限（行）。これを超えた分は先頭からの打ち切りと明示する。</summary>
    private const int MaxLogLines = 200;

    /// <summary>設定の見直しで最初に出す件数（重要な順に整列済み、Kotlin原本 <c>SETTING_ISSUE_PREVIEW</c> と同じ 6）。残りは「すべて表示」で開く。</summary>
    private const int MaxIssueRows = 6;
    private bool _issuesOpen;
    private bool _issuesAll;

    /// <summary>
    /// 違反の族キー → 画面に出す日本語名。Kotlin原本 <c>ui/BreakdownLabels.kt</c> の
    /// <c>breakdownLabels</c> の逐語移植（20族＝<c>MirrorKeys.All</c> と過不足なく一致する）。
    ///
    /// 引けなかったキーは生の英字キーがそのまま画面に出る＝<c>docs/operator_ux.md</c> の
    /// 「英字符号を画面に出さない」に正面から反するため、族を増やしたらここへ必ず足す
    /// （例外も警告も出ないので、書き忘れは実機で誰かが気づくまで分からない）。
    ///
    /// [2026-09-02] <c>internal</c> 化＝<see cref="SettingsView"/> の族別色設定UI（族キー→ラベル表示）が
    /// 同じ対応表を必要とするため、複製せずここへ委譲する（複製は必ずドリフトする＝確立済みの規約）。
    /// </summary>
    internal static readonly Dictionary<string, string> BreakdownLabels = new()
    {
        ["groupViol"] = "担当外シフト", ["pref"] = "希望と違う勤務", ["covU"] = "人員不足", ["c3n"] = "禁止の並び", ["c3w"] = "希望の前日の禁止",
        ["extWish"] = "拡張希望の違反", ["gap"] = "シフトの間隔", ["freeDay"] = "指定シフト以外の日", ["allHands"] = "全員がそろう日",
        ["low"] = "下限割れ", ["high"] = "上限超過", ["apt"] = "目安の回数との差", ["fair"] = "グループ内の回数のばらつき",
        ["weekly"] = "曜日の偏り",
        ["c1"] = "期間の制約", ["c2"] = "個人の合計", ["c3"] = "守るとよい並び", ["c3m"] = "推奨の並び",
        ["c3mn"] = "回避の並び", ["c41"] = "グループのレンジ", ["c42"] = "グループペア",
        ["c41s"] = "スキルグループのレンジ", ["c42s"] = "スキルグループペア", ["covO"] = "人員過剰",
    };

    /// <summary>違反の場所の表示上限（件）。930件(30名×31日)まで起こり得るため
    /// <see cref="MaxIssueRows"/> と同じ理由で打ち切る。</summary>
    private const int MaxLocationRows = 40;

    private readonly MagiViewModel _vm;

    private readonly UiSubscription _uiSub;
    private readonly CoalescedRender _renderCoalescer;

    /// <summary>[違反箇所へのジャンプ] <c>MainWindow.JumpToCell</c> — 勤務表タブへ切替＋
    /// 該当セルへスクロール＋一時ハイライト（<c>ScheduleView.FocusCell</c> 参照）。</summary>
    private readonly Action<int, int> _jumpToCell;

    /// <summary>必須違反の原因の 1 件から、直す所（設定）へ。第 2 引数＝戻るときの見出し。</summary>
    private readonly Action<EditLanding, string>? _goLanding;

    /// <param name="goEdit">「設定へ」。種類（設定の見直しの IssueKind、無ければ null）を渡し、着地先は MainWindow が決める（3.646.0 L04）。</param>
    public AnalysisView(MagiViewModel vm, Action<int, int> jumpToCell, Action<IssueKind?>? goEdit = null, Action<EditLanding, string>? goLanding = null)
    {
        _vm = vm;
        _jumpToCell = jumpToCell;
        _goEdit = goEdit;
        _goLanding = goLanding;
        InitializeComponent();
        _renderCoalescer = new CoalescedRender(DispatcherQueue, Render);
        _uiSub = new UiSubscription(_vm.Ui, OnUiChanged);
        _uiSub.Attach();
        Render();
    }

    /// <inheritdoc/>
    public void SetShown(bool shown)
    {
        if (!shown) _uiSub.Detach();
        else if (_uiSub.Attach()) Render();
    }

    // [2026-09-10, カクつき/フリーズ対策] CoalescedRender のKDoc参照。
    private void OnUiChanged(object? sender, PropertyChangedEventArgs e) { if (!RunTick.Skips(e, _vm.Ui)) _renderCoalescer.Request(); }

    private bool _detailOpen;

    /// <summary>「残っている問題」を出しているか（作成前・作成中は出さない）。</summary>
    private static bool ShowsProblems(UiState ui) => ui.Loaded && !ui.Running && (ui.HasResult || ui.BestHard > 0);

    private void Render()
    {
        var ui = _vm.Ui;
        // [Android 3.727.2] 作成中（下書き・作成・仕上げ）の診断・場所は作成前の盤面のもの＝並べると今の数と食い違う。終われば調べ直す。
        BuildingNoteText.Text = AnalysisTriage.AnalysisBuildingNote(ui);
        BuildingNoteText.Visibility = ui.Loaded && _vm.BuildingNow() ? Visibility.Visible : Visibility.Collapsed;
        ProblemsHeading.Text = MonthFlow.ProblemsHeading;
        var problems = ShowsProblems(ui);
        ProblemsHeading.Visibility = problems ? Visibility.Visible : Visibility.Collapsed;
        if (problems)
        {
            RenderTriage(ui);
            RenderLocations(ui);
            RenderHardCauses(ui);
            RenderFix(ui);
            RenderRestCap(ui);
            RenderNeedTrial(ui);
            RenderWishConsult(ui);
            RenderRangeFix(ui);
            RenderFreeFloor(ui);
            RenderAllHands(ui);
        }
        else foreach (var sec in new UIElement[] { TriageSection, LocationsSection, FixSection, RestCapSection, NeedTrialSection, WishConsultSection, RangeFixSection, FreeFloorSection, AllHandsSection }) sec.Visibility = Visibility.Collapsed;

        var idle = ui.Loaded && !ui.Running;
        if (idle) RenderIssues(ui); else IssuesSection.Visibility = Visibility.Collapsed;

        DetailToggle.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
        Disclosure.Set(DetailToggle, MonthFlow.DetailHeading, _detailOpen);
        DetailPanel.Visibility = idle && _detailOpen ? Visibility.Visible : Visibility.Collapsed;
        if (!idle || !_detailOpen) return;   // 畳んでいる間は中を作らない（開いたときに描く）
        RenderSummary(ui);
        RenderCounts(ui);
        RenderC1Plateau(ui);
        RenderPinTargets(ui);
        RenderForbiddenDiag(ui);
        RenderUnfixable(ui);
        RenderRunDelta(ui);
        RenderOversight();
        RenderLogs(ui);
    }

    /// <summary>上半分（<see cref="HomeView"/>）が描く、人員の過不足の説明を「直せない理由」の中に置く。</summary>
    internal void HostDiagnosis(UIElement diagnosis) => CoverageHost.Content = diagnosis;

    private UnfixableKind? _unfixableOpen;

    /// <summary>直せない理由（<see cref="CellSheetLogic.UnfixableRows"/>）。種類ごとの行を押すと、その場で中身が開く（1 つずつ）。</summary>
    private void RenderUnfixable(UiState ui)
    {
        var rows = CellSheetLogic.UnfixableRows(ui);
        UnfixableSection.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UnfixableTitleText.Text = CellSheetLogic.UnfixableTitle;
        foreach (var (kind, button, body) in new (UnfixableKind, HyperlinkButton, FrameworkElement)[]
                 {
                     (UnfixableKind.Coverage, CoverageRow, CoverageHost), (UnfixableKind.Forbidden, ForbiddenRow, ForbiddenSection),
                     (UnfixableKind.C1, C1Row, C1PlateauSection), (UnfixableKind.Pin, PinRow, PinSection),
                 })
        {
            var row = rows.FirstOrDefault(r => r.Kind == kind);
            var open = row is not null && _unfixableOpen == kind;
            button.Visibility = row is null ? Visibility.Collapsed : Visibility.Visible;
            body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            if (row is null) continue;
            Disclosure.Set(button, $"{row.Title}（{row.Sub}）", open);
            button.Foreground = BrushOf(row.Hard ? "MagiErrorBrush" : "MagiOnBackgroundBrush");
        }
    }

    private void OnUnfixableRowClick(object sender, RoutedEventArgs e)
    {
        UnfixableKind? kind = ReferenceEquals(sender, CoverageRow) ? UnfixableKind.Coverage : ReferenceEquals(sender, ForbiddenRow) ? UnfixableKind.Forbidden
            : ReferenceEquals(sender, C1Row) ? UnfixableKind.C1 : UnfixableKind.Pin;
        _unfixableOpen = _unfixableOpen == kind ? null : kind;
        Render();
    }

    /// <summary>前の勤務表との増減（Kotlin <c>RunDeltaHighlight</c>）。主カードは 1 行だけで、族ごとはここ。</summary>
    private void RenderRunDelta(UiState ui)
    {
        var families = ui.RunSummary?.FamilyLine(k => AnalysisTriage.UnitOf(k), LabelOf);
        var lines = ui.HasResult ? new[] { ui.RunDelta, families }.Where(l => !string.IsNullOrWhiteSpace(l)).ToList() : new List<string?>();
        RunDeltaSection.Visibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RunDeltaTitleText.Text = AnalysisTriage.RunDeltaTitle;
        RunDeltaText.Text = string.Join("\n", lines);
    }

    private void OnDetailToggleClick(object sender, RoutedEventArgs e) { _detailOpen = !_detailOpen; Render(); }

    /// <summary>[Android 3.727.149] 人が見落としやすい点（<see cref="OversightText"/>）。勤務表が無ければ節ごと隠す。</summary>
    private void RenderOversight()
    {
        var lines = _vm.OversightLines();
        OversightSection.Visibility = lines is null ? Visibility.Collapsed : Visibility.Visible;
        if (lines is null) return;
        OversightTitle.Text = OversightText.Heading;
        OversightNoneText.Text = OversightText.None;
        OversightNoneText.Visibility = lines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (PanelCache.Refill(OversightList, lines))
            foreach (var l in lines)
                OversightList.Children.Add(new TextBlock { Text = $"・{l}", TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["MagiBodyMediumTextStyle"] });
    }

    private void OnFixSearchClick(object sender, RoutedEventArgs e) => _vm.FindFixSuggestions();
    private void OnFixHintClick(object sender, RoutedEventArgs e) => _goEdit?.Invoke(null);
    private void OnSoftPolishClick(object sender, RoutedEventArgs e) => _vm.RunSoftPolish();

    private readonly Action<IssueKind?>? _goEdit;
    private bool _triageSummaryOpen;

    private static Brush BrushOf(string key) => (Brush)Application.Current.Resources[key];

    /// <summary>
    /// [phase9 #18] 「要確認」（Kotlin原本 <c>AnalysisTriageCard</c>、3.471.0）。分類は <see cref="AnalysisTriage.Build"/>（純関数）。
    /// 必須違反と、設定を変えないと消えない項目（診断が壁と判定した族）だけ。設定の見直しは <see cref="RenderIssues"/>、残りの内訳は
    /// <see cref="RenderCounts"/>。場所は下の「違反の場所」節が担う（Kotlin の ConfirmRow 相当）。
    /// </summary>
    private TextBlock SettingsHeading() => new()
    {
        Text = CellSheetLogic.TriageSettingsHeading, Style = (Style)Application.Current.Resources["MagiTitleSmallTextStyle"],
        Foreground = BrushOf("MagiErrorBrush"), Margin = new Thickness(0, 4, 0, 0),
    };

    private void RenderTriage(UiState ui)
    {
        var t = AnalysisTriage.Build(ui, LabelOf);
        // 要調整だけが残るときは場所と直し方が語る（中身の無い見出しを出さない）。
        TriageSection.Visibility = t.Blockers.Count > 0 || !t.HasAnything || HasHardCauses(ui) ? Visibility.Visible : Visibility.Collapsed;

        TriageAllClearText.Visibility = !t.HasAnything && ui.Loaded && !ui.Running ? Visibility.Visible : Visibility.Collapsed;

        // [Android 3.683.0] 必須違反（配る前に直す）と、設定を変えないと消えない項目を分ける。
        var hardRows = t.Blockers.Where(b => b.Family is not null && MagiEngine.V6.MirrorKeys.Hard.Contains(b.Family)).ToList();
        var otherBlockers = t.Blockers.Where(b => !hardRows.Contains(b)).ToList();
        var upper = t.Blockers.Count > 0;
        TriageBlockersTitle.Text = CellSheetLogic.TriageHardHeading;
        TriageBlockersTitle.Visibility = hardRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TriageBlockersList.Visibility = upper ? Visibility.Visible : Visibility.Collapsed;
        if (!PanelCache.Refill(TriageBlockersList, hardRows, otherBlockers)) return;
        foreach (var row in hardRows.Concat(otherBlockers))
        {
            if (row == otherBlockers.FirstOrDefault()) TriageBlockersList.Children.Add(SettingsHeading());
            var box = new StackPanel { Spacing = 2 };
            box.Children.Add(new TextBlock
            {
                Text = $"{row.Label} {row.Count}{row.Unit}",
                FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = BrushOf("MagiOnErrorContainerBrush"), TextWrapping = TextWrapping.Wrap,
            });
            if (row.Detail.Length > 0)
                box.Children.Add(new TextBlock { Text = row.Detail, FontSize = 14, Foreground = BrushOf("MagiOnErrorContainerBrush"), TextWrapping = TextWrapping.Wrap });
            TriageBlockersList.Children.Add(Notice.Create(Notice.Kind.Error, box));
        }
    }

    /// <summary>要調整の内訳と、守れている項目の数（「くわしい診断」の中。同じ数を画面の上で繰り返さない）。</summary>
    private void RenderCounts(UiState ui)
    {
        var t = AnalysisTriage.Build(ui, LabelOf);
        var mid = t.Searching.Count > 0;
        TriageSearchTitle.Visibility = mid ? Visibility.Visible : Visibility.Collapsed;
        TriageSearchPanel.Visibility = mid ? Visibility.Visible : Visibility.Collapsed;
        TriageSearchTitle.Text = t.Computed ? "作成後に残っている項目" : "作成で減らせる見込みの項目（まだ作成していません）";
        if (PanelCache.Refill(TriageSearchList, t.Searching, t.SearchNote))
        {
            foreach (var row in t.Searching)
            {
                var line = new Grid { ColumnSpacing = 8 };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var label = new TextBlock { Text = "・" + row.Label, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis };
                var count = new TextBlock { Text = $"{row.Count}{row.Unit}", FontSize = 14, Opacity = 0.8 };
                Grid.SetColumn(label, 0); Grid.SetColumn(count, 1);
                line.Children.Add(label); line.Children.Add(count);
                TriageSearchList.Children.Add(line);
            }
            if (mid) TriageSearchList.Children.Add(new TextBlock { Text = "※" + t.SearchNote, FontSize = 14, Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
        }

        // 0件の族は畳む（全19族を並べると画面の半分を占める）。
        var all = t.OkFamilies.Count + t.BusyFamilies.Count;
        TriageSummaryToggle.Content = CellSheetLogic.ConditionStatusTitle(t.OkFamilies.Count, t.BusyFamilies.Count) + "　" +
            (_triageSummaryOpen ? "閉じる ∧" : $"全{all}項目を展開 ∨");
        TriageSummaryList.Visibility = _triageSummaryOpen ? Visibility.Visible : Visibility.Collapsed;
        if (PanelCache.Refill(TriageSummaryList, _triageSummaryOpen, t.OkFamilies, t.BusyFamilies) && _triageSummaryOpen)
        {
            if (t.OkFamilies.Count > 0)
                TriageSummaryList.Children.Add(BodyText($"✔ 守れている（{t.OkFamilies.Count}項目）: " + string.Join(" / ", t.OkFamilies), dim: true));
            if (t.BusyFamilies.Count > 0)
                TriageSummaryList.Children.Add(BodyText($"⚠ 残っている（{t.BusyFamilies.Count}項目）: " + string.Join(" / ", t.BusyFamilies), dim: true));
        }
    }

    private void OnTriageSummaryToggleClick(object sender, RoutedEventArgs e)
    {
        _triageSummaryOpen = !_triageSummaryOpen;
        Render();
    }

    /// <summary>
    /// 「直し方を探す」。<see cref="UiState.FixSuggestions"/> は空リストが既定値（未検索/0件を区別しない
    /// ——Kotlin原本も同じ）ため、ボタン/検索中インジケータは常に出し、一覧だけを件数で切り替える。
    /// </summary>
    private void RenderFix(UiState ui)
    {
        FixSection.Visibility = Visibility.Visible;
        FixSearchButton.IsEnabled = !ui.FixSearching;
        FixSearchingText.Visibility = ui.FixSearching ? Visibility.Visible : Visibility.Collapsed;

        var hint = !string.IsNullOrWhiteSpace(ui.CopilotHint);
        FixHintText.Text = hint ? $"💡 {ui.CopilotHint}" : "";
        FixHintText.Visibility = FixHintButton.Visibility = hint ? Visibility.Visible : Visibility.Collapsed;
        SoftPolishButton.Content = CellSheetLogic.SoftPolishLink;
        SoftPolishNoteText.Text = CellSheetLogic.SoftPolishNote;
        SoftPolishButton.Visibility = SoftPolishNoteText.Visibility = ui.PolishExhausted ? Visibility.Visible : Visibility.Collapsed;

        if (!PanelCache.Refill(FixList, ui.FixSuggestions, ui.Consults, ui.FixSearching, ui.FixSearched)) return;
        foreach (var s in ui.FixSuggestions)
        {
            var row = new StackPanel { Spacing = 4 };
            // 先頭は効き目（必須違反の変化、無ければ要調整の変化）、次に手の名、増える要調整を「注意」として出す。
            var (hardLine, caution) = NextActionGuide.FixImpactLines(s, LabelOf);
            row.Children.Add(BodyText(FixOutcomeText.FixBenefitLine(s, LabelOf) ?? hardLine, semiBold: true));
            row.Children.Add(BodyText(FixOutcomeText.FixDisplayLabel(s.Label)));
            if (caution is not null) row.Children.Add(BodyText(caution));
            // 押しても確認の画面が開くだけ＝見るだけの外枠ボタン（塗りの主は画面に 1 つ、INV-09）。
            var apply = new Button { Content = CellSheetLogic.ReviewChangeButton, HorizontalAlignment = HorizontalAlignment.Left, Style = (Style)Application.Current.Resources["MagiOutlinedButtonStyle"] };
            apply.Click += (_, _) => _vm.PreviewFixSuggestion(s, globalPolish: true);   // 2 セル以上は当てる前に一覧（3.646.0）
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            actions.Children.Add(apply);
            row.Children.Add(actions);
            // [3.645.0/仕様 5.3] 当てずに相談してから決める＝手と効果を相談中の一覧へ。
            var consultItem = ConsultList.Fix(s, hardLine, caution);
            if (ConsultList.IsConsulted(ui.Consults, consultItem)) actions.Children.Add(TagChip.Create(ConsultList.Done, MagiAccent.Orange));
            else
            {
                var consult = new Button { Content = ConsultList.Button };
                consult.Click += (_, _) => _vm.AddConsult(consultItem);
                actions.Children.Add(consult);
            }
            FixList.Children.Add(new Border { Background = BrushOf("MagiSurfaceLowBrush"), CornerRadius = (CornerRadius)Application.Current.Resources["MagiCornerXS"], Padding = new Thickness(14), Child = row });
        }
        if (ui.FixSuggestions.Count == 0 && !ui.FixSearching)
        {
            FixList.Children.Add(BodyText(ui.FixSearched ? FixOutcomeText.NoFixSuggestionText : FixOutcomeText.FixNotSearchedText, dim: true));
        }
        else if (!ui.FixSearching) FixList.Children.Add(BodyText(CellSheetLogic.ApplyUndoNote, dim: true));
    }

    /// <summary>「休の上限を増やすと良くなる日」（Kotlin <c>RestCapCard</c>）。試せる日が無い・CP-SAT が使えないときは節ごと隠す。</summary>
    private void RenderRestCap(UiState ui)
    {
        var days = _vm.RestCapDays();
        var rest = _vm.RestShift();
        RestCapSection.Visibility = days.Count > 0 && rest is not null ? Visibility.Visible : Visibility.Collapsed;
        if (days.Count == 0 || rest is null) return;
        var v = _vm.RestCapViewNow();
        RestCapTitle.Text = RestCapText.Title;
        RestCapFooter.Text = RestCapText.Footer;
        RestCapButton.Content = ui.RestCapBusy ? RestCapText.Stop : v is null ? RestCapText.Start : RestCapText.Retry;
        if (!PanelCache.Refill(RestCapList, v, days.Count, rest, ui.StartDate)) return;
        if (v is null) { RestCapList.Children.Add(BodyText(RestCapText.Intro(days.Count), dim: true)); return; }
        if (v.Stale) { RestCapList.Children.Add(BodyText(RestCapText.StaleText, dim: true)); return; }
        if (v.Running) RestCapList.Children.Add(BodyText(RestCapText.Progress(v), dim: true));
        if (v.Failed) RestCapList.Children.Add(BodyText(RestCapText.FailedText));
        foreach (var r in v.Rows.Where(r => r.Helps))
        {
            RestCapList.Children.Add(DayTrialRow(RestCapText.RowHead(r, ui.StartDate), RestCapText.RowPeople(r), RestCapText.Edit, new EditLanding(0, null, NeedShift: rest, Day: r.Day), RestCapText.Title));
        }
        if (RestCapText.Summary(v, ui.StartDate) is { } line) RestCapList.Children.Add(BodyText(line, dim: true));
    }

    /// <summary>「必要人数を減らすと良くなる日」（Kotlin <c>NeedTrialCard</c>）。CP-SAT が使えない・必要人数が無いときは節ごと隠す。</summary>
    private void RenderNeedTrial(UiState ui)
    {
        var ready = _vm.NeedTrialReady();
        NeedTrialSection.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        if (!ready) return;
        var v = _vm.NeedTrialViewNow();
        NeedTrialTitle.Text = NeedTrialText.Title;
        NeedTrialFooter.Text = NeedTrialText.Footer;
        NeedTrialButton.Content = ui.NeedTrialBusy ? RestCapText.Stop : v is null ? RestCapText.Start : RestCapText.Retry;
        if (!PanelCache.Refill(NeedTrialList, v, ui.StartDate, ui.ShiftSymbols)) return;
        if (v is null) { NeedTrialList.Children.Add(BodyText(NeedTrialText.Intro(), dim: true)); return; }
        if (v.Stale) { NeedTrialList.Children.Add(BodyText(RestCapText.StaleText, dim: true)); return; }
        if (v.Running) NeedTrialList.Children.Add(BodyText(NeedTrialText.Progress(v), dim: true));
        if (v.Failed) NeedTrialList.Children.Add(BodyText(RestCapText.FailedText));
        foreach (var r in v.Rows.Where(r => r.Helps))
            NeedTrialList.Children.Add(DayTrialRow(NeedTrialText.RowHead(r, ui.StartDate, ui.ShiftSymbols), NeedTrialText.RowPeople(r, ui.ShiftSymbols), NeedTrialText.Edit,
                new EditLanding(0, null, NeedShift: r.Spot.Shift, Day: r.Spot.Day), NeedTrialText.Title));
        if (NeedTrialText.Summary(v, ui.StartDate, ui.ShiftSymbols) is { } line) NeedTrialList.Children.Add(BodyText(line, dim: true));
    }

    private bool _rangeFixAll;

    /// <summary>「上限超過・下限割れを減らすと」（Kotlin <c>RangeFixCard</c>）。CP-SAT が使えない・外れている所が無いときは節ごと隠す。</summary>
    private void RenderRangeFix(UiState ui)
    {
        var spots = _vm.RangeFixSpots();
        RangeFixSection.Visibility = spots.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (spots.Count == 0) return;
        var v = _vm.RangeFixViewNow();
        RangeFixTitle.Text = RangeFixText.Title;
        RangeFixFooter.Text = RangeFixText.Footer;
        RangeFixButton.Content = ui.RangeFixBusy ? RestCapText.Stop : v is null ? RestCapText.Start : RestCapText.Retry;
        var intro = RangeFixText.Intro(spots.Count);
        if (!PanelCache.Refill(RangeFixList, v, intro, _rangeFixAll, ui.StaffNames, ui.ShiftSymbols)) return;
        if (v is null) { RangeFixList.Children.Add(BodyText(intro, dim: true)); return; }
        if (v.Stale) { RangeFixList.Children.Add(BodyText(RestCapText.StaleText, dim: true)); return; }
        if (v.Running) RangeFixList.Children.Add(BodyText(RangeFixText.Progress(v), dim: true));
        if (v.Failed) RangeFixList.Children.Add(BodyText(RestCapText.FailedText));
        IReadOnlyList<string> staff = ui.StaffNames, shifts = ui.ShiftSymbols;
        // 試している間は順位が入れ替わる＝押し間違えるので、終わってから出す。
        var found = v.Running ? Array.Empty<RangeFixTrial.Row>() : RangeFixText.Found(v);
        foreach (var r in found.Take(_rangeFixAll ? found.Count : RangeFixText.Show))
            RangeFixList.Children.Add(DayTrialRow(RangeFixText.RowHead(r, staff, shifts), RangeFixText.RowDetail(r.Fix!, LabelOf), RangeFixText.Apply, async () =>
            {
                if (await ConfirmAsync(RangeFixText.ConfirmTitle(r, staff, shifts), RangeFixText.ConfirmText(r.Fix!, LabelOf), RangeFixText.Apply, "やめる"))
                    _vm.ApplyRangeFix(r);
            }));
        if (!_rangeFixAll && found.Count > RangeFixText.Show)
        {
            var more = new HyperlinkButton { Content = RangeFixText.More(found.Count - RangeFixText.Show), MinHeight = 48 };
            more.Click += (_, _) => { _rangeFixAll = true; RenderRangeFix(_vm.Ui); };
            RangeFixList.Children.Add(more);
        }
        if (RangeFixText.Summary(v, staff, shifts) is { } line) RangeFixList.Children.Add(BodyText(line, dim: true));
    }

    private void OnRangeFixClick(object sender, RoutedEventArgs e)
    {
        if (_vm.Ui.RangeFixBusy) { _vm.CancelRangeFixTrial(); return; }
        _rangeFixAll = false;
        _vm.StartRangeFixTrial();
    }

    /// <summary>「全員がそろう日を増やすと」（Kotlin <c>AllHandsCard</c>）。CP-SAT が使えない・そろわない期間が無いときは節ごと隠す。</summary>
    private void RenderAllHands(UiState ui)
    {
        var gaps = _vm.AllHandsGaps();
        AllHandsSection.Visibility = gaps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (gaps.Count == 0) return;
        var groups = _vm.AllHandsGroupNames();
        var v = _vm.AllHandsViewNow();
        AllHandsTitle.Text = AllHandsText.Title;
        AllHandsFooter.Text = AllHandsText.Footer;
        AllHandsButton.Content = ui.AllHandsBusy ? RestCapText.Stop : v is null ? RestCapText.Start : RestCapText.Retry;
        var intro = AllHandsText.Intro(gaps, groups);
        if (!PanelCache.Refill(AllHandsList, v, ui.StartDate, intro)) return;
        if (v is null) { AllHandsList.Children.Add(BodyText(intro, dim: true)); return; }
        if (v.Stale) { AllHandsList.Children.Add(BodyText(RestCapText.StaleText, dim: true)); return; }
        if (v.Running) AllHandsList.Children.Add(BodyText(AllHandsText.Progress(v), dim: true));
        if (v.Failed) AllHandsList.Children.Add(BodyText(RestCapText.FailedText));
        var named = gaps.Select(g => g.Group).Distinct().Count() > 1;
        var start = ui.StartDate;
        foreach (var r in v.Rows.Where(r => r.Fix is not null))
            AllHandsList.Children.Add(DayTrialRow(AllHandsText.RowHead(r, start, groups, named), AllHandsText.RowDetail(r.Fix!, LabelOf), AllHandsText.Apply, async () =>
            {
                if (await ConfirmAsync(AllHandsText.ConfirmTitle(r, start), AllHandsText.ConfirmText(r, start, groups), AllHandsText.Apply, "やめる"))
                    _vm.ApplyAllHands(r);
            }));
        if (AllHandsText.Summary(v, start) is { } line) AllHandsList.Children.Add(BodyText(line, dim: true));
    }

    private void OnAllHandsClick(object sender, RoutedEventArgs e)
    {
        if (_vm.Ui.AllHandsBusy) _vm.CancelAllHandsTrial(); else _vm.StartAllHandsTrial();
    }

    private Border DayTrialRow(string head, string people, string editLabel, EditLanding to, string title) =>
        DayTrialRow(head, people, editLabel, _goLanding is { } go ? () => go(to, title) : null);

    /// <summary>日ごとの試算の 1 行（休の上限・必要人数・相談する希望・全員がそろう日・上限超過と下限割れで共通）。</summary>
    private Border DayTrialRow(string head, string people, string buttonLabel, Action? onClick)
    {
        var row = new StackPanel { Spacing = 4 };
        row.Children.Add(BodyText(head, semiBold: true));
        row.Children.Add(BodyText(people));
        if (onClick is not null)
        {
            var button = new Button { Content = buttonLabel, MinHeight = 48, HorizontalAlignment = HorizontalAlignment.Left, Style = (Style)Application.Current.Resources["MagiOutlinedButtonStyle"] };
            button.Click += (_, _) => onClick();
            row.Children.Add(button);
        }
        return new Border { Background = BrushOf("MagiSurfaceLowBrush"), CornerRadius = (CornerRadius)Application.Current.Resources["MagiCornerXS"], Padding = new Thickness(14), Child = row };
    }

    /// <summary>「相談すると良くなる希望」（Kotlin <c>WishConsultCard</c>）。必須違反が残る間は「相談する希望の例」（<see cref="RenderWishAdvice"/>）が答えるので隠す。</summary>
    private void RenderWishConsult(UiState ui)
    {
        var cells = ui.BestHard > 0L ? Array.Empty<WishConsult.Cell>() : _vm.WishConsultCells();
        WishConsultSection.Visibility = cells.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (cells.Count == 0) return;
        var v = _vm.WishConsultViewNow();
        WishConsultTitle.Text = WishConsultText.Title;
        WishConsultFooter.Text = WishConsultText.Footer;
        WishConsultButton.Content = ui.WishConsultBusy ? RestCapText.Stop : v is null ? RestCapText.Start : RestCapText.Retry;
        var days = cells.Select(c => c.Day).Distinct().Count();
        if (!PanelCache.Refill(WishConsultList, v, ui.StartDate, ui.ShiftSymbols, ui.StaffNames, cells.Count, days)) return;
        if (v is null) { WishConsultList.Children.Add(BodyText(WishConsultText.Intro(cells.Count, WishConsultText.Seconds(cells.Count, days, WishConsult.Threads)), dim: true)); return; }
        if (v.Stale) { WishConsultList.Children.Add(BodyText(RestCapText.StaleText, dim: true)); return; }
        if (v.Running) { WishConsultList.Children.Add(BodyText(WishConsultText.Progress(v), dim: true)); return; }   // 試している間は順位が入れ替わる＝終わってから出す
        if (v.Failed) WishConsultList.Children.Add(BodyText(RestCapText.FailedText));
        foreach (var g in WishConsultText.Groups(v.Rows).Take(WishConsultText.Show))
            WishConsultList.Children.Add(DayTrialRow(WishConsultText.Head(g, ui.StartDate), WishConsultText.People(g, ui.StaffNames, ui.ShiftSymbols), WishConsultText.Edit,
                new EditLanding(0, null, WishStaff: g.Best.Cell.Staff, Day: g.Day), WishConsultText.Title));
        if (WishConsultText.Summary(v) is { } line) WishConsultList.Children.Add(BodyText(line, dim: true));
    }

    private void OnWishConsultClick(object sender, RoutedEventArgs e)
    {
        if (_vm.Ui.WishConsultBusy) _vm.CancelWishConsult(); else _vm.StartWishConsult();
    }

    /// <summary>「指定シフト以外の日」が残る理由（Kotlin <c>FreeDayFloorCard</c>）。CP-SAT が使えない・不足が無いときは節ごと隠す。押せる行は、外すと減ると分かった条件だけ。</summary>
    private void RenderFreeFloor(UiState ui)
    {
        var ready = _vm.FreeFloorReady();
        FreeFloorSection.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        if (!ready) return;
        var v = _vm.FreeFloorViewNow();
        var left = ui.Breakdown.GetValueOrDefault("freeDay");
        FreeFloorTitle.Text = FreeDayFloorText.Title;
        FreeFloorFooter.Text = FreeDayFloorText.Footer;
        FreeFloorButton.Content = ui.FreeFloorBusy ? RestCapText.Stop : v is null ? FreeDayFloorText.Start : FreeDayFloorText.Retry;
        if (!PanelCache.Refill(FreeFloorList, v, left)) return;
        var to = FreeFloorList.Children;
        if (v is null) { to.Add(BodyText(FreeDayFloorText.Intro(left), dim: true)); return; }
        if (v.Stale) { to.Add(BodyText(FreeDayFloorText.StaleText, dim: true)); return; }
        if (v.Span is { } s)
        {
            to.Add(new TextBlock { Text = FreeDayFloorText.Head(v.Now, s), TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["MagiTitleLargeTextStyle"] });
            to.Add(BodyText(FreeDayFloorText.Detail(v.Now, s), dim: true));
            if (v.Rows.Count > 0) to.Add(BodyText(FreeDayFloorText.RowsHead, semiBold: true));
            foreach (var r in v.Rows) to.Add(FreeFloorRow(s, r));
        }
        if (v.Running) to.Add(BodyText(FreeDayFloorText.Progress(v), dim: true));
        if (v.Failed) to.Add(BodyText(FreeDayFloorText.FailedText));
        if (v.Stopped) to.Add(BodyText(FreeDayFloorText.StoppedText, dim: true));
    }

    private FrameworkElement FreeFloorRow(FreeDayFloor.Span bas, FreeDayFloor.Row r)
    {
        var text = $"{FreeDayFloorText.KindName(r.Kind)}：{FreeDayFloorText.RowValue(bas, r)}";
        if (!FreeDayFloorText.Helps(bas, r) || _goLanding is not { } go) return BodyText(text, dim: true);
        var link = new HyperlinkButton { Content = new TextBlock { Text = $"{text} ›", TextWrapping = TextWrapping.Wrap }, MinHeight = 44, Padding = new Thickness(0, 4, 8, 4) };
        link.Click += (_, _) => go(FreeDayFloorText.Landing(r.Kind), FreeDayFloorText.Title);
        return link;
    }

    private void OnFreeFloorClick(object sender, RoutedEventArgs e)
    {
        if (_vm.Ui.FreeFloorBusy) _vm.CancelFreeFloor(); else _vm.StartFreeFloor();
    }

    private void OnNeedTrialClick(object sender, RoutedEventArgs e)
    {
        if (_vm.Ui.NeedTrialBusy) _vm.CancelNeedTrial(); else _vm.StartNeedTrial();
    }

    private void OnRestCapClick(object sender, RoutedEventArgs e)
    {
        if (_vm.Ui.RestCapBusy) _vm.CancelRestCapTrial(); else _vm.StartRestCapTrial();
    }

    /// <summary>① サマリー。読込済みなら常に出す（0件でも「0件」に意味がある）。</summary>
    private void RenderSummary(UiState ui)
    {
        SummarySection.Visibility = Visibility.Visible;
        var summary = AnalysisTriage.AnalysisSummaryOf(ui, CellSheetLogic.AnalysisFixResolved(ui));
        // [Android 3.727.162] 件数の一文は「必須」側の数字だけ大きく描く（文言は同じ。読み上げは 1 文のまま）。
        if (Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(SummaryText) != summary.Sentence)
        {
            SummaryText.Inlines.Clear();
            var at = 0;
            foreach (var (from, to) in AnalysisTriage.AnalysisHeroDigits(summary.Sentence))
            {
                if (from > at) SummaryText.Inlines.Add(new Run { Text = summary.Sentence[at..from] });
                var num = new Run { Text = summary.Sentence[from..(to + 1)], FontSize = 40, FontWeight = Microsoft.UI.Text.FontWeights.Bold };
                Typography.SetNumeralAlignment(num, FontNumeralAlignment.Tabular);
                SummaryText.Inlines.Add(num);
                at = to + 1;
            }
            if (at < summary.Sentence.Length) SummaryText.Inlines.Add(new Run { Text = summary.Sentence[at..] });
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SummaryText, summary.Sentence);
        }
        if (PanelCache.Refill(SummaryPoints, summary.Points)) foreach (var p in summary.Points) SummaryPoints.Children.Add(BodyText("・" + p));

        // 補足（あるときだけ）: そもそも叶えられない希望の件数。
        var hints = new List<string>();
        if (ui.ImpossibleWishCount > 0) hints.Add($"どう組んでも叶えられない希望が {ui.ImpossibleWishCount}件あります。");
        HintText.Text = string.Join("\n", hints);
        HintText.Visibility = hints.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// [違反箇所へのジャンプ] <see cref="UiState.ViolationCells"/>（"i,j"→"vio-族"、セル単位の
    /// 違反のみ載る＝クラスKDoc参照）を1行1セルで列挙し、タップで <see cref="_jumpToCell"/> を呼ぶ。
    /// 職員×日の自然な読み順（i, j 昇順）で安定させる。930件(30名×31日)まで起こり得るため
    /// <see cref="MaxLocationRows"/> で打ち切る。
    /// </summary>
    private void RenderLocations(UiState ui)
    {
        var locations = ui.ViolationCells
            .Select(kv => ParseLocation(kv.Key, kv.Value))
            .Where(l => l is not null)
            .Select(l => l!.Value)
            .OrderBy(l => MagiEngine.V6.MirrorKeys.Hard.Contains(l.Family) ? 0 : 1)   // 下の職員の必須が「ほか N か所」に隠れない
            .ThenBy(l => l.I).ThenBy(l => l.J)
            .ToList();
        LocationsSection.Visibility = locations.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (locations.Count == 0) return;

        var shown = locations.Take(MaxLocationRows).Select(loc => (Loc: loc, Name: loc.I < ui.StaffNames.Count ? ui.StaffNames[loc.I] : $"#{loc.I}")).ToList();
        if (!PanelCache.Refill(LocationsList, shown, locations.Count)) return;
        foreach (var (loc, name) in shown)
        {
            var i = loc.I; var j = loc.J;
            var row = ProblemItem.Create(new Border(), $"{name}　{loc.J + 1}日", LabelOf(loc.Family), "勤務を見る", BrushOf("MagiPrimaryBrush"), () => _jumpToCell(i, j));
            LocationsList.Children.Add(row);
        }
        if (locations.Count > MaxLocationRows)
        {
            LocationsList.Children.Add(BodyText($"ほか {locations.Count - MaxLocationRows}か所", dim: true));
        }
    }

    private static (int I, int J, string Family)? ParseLocation(string key, string vioClass)
    {
        var parts = key.Split(',');
        if (parts.Length != 2) return null;
        if (!int.TryParse(parts[0], out var i) || !int.TryParse(parts[1], out var j)) return null;
        var family = vioClass.StartsWith("vio-", StringComparison.Ordinal) ? vioClass["vio-".Length..] : vioClass;
        return (i, j, family);
    }

    /// <summary>
    /// ③ 設定の見直し（Kotlin原本 <c>SettingIssuesCard</c>、3.480.0）。1件＝種類チップ＋どこが / 何が問題か / どう直すか＋ワンタップ修正。
    /// 「担当外の希望」は同型行がまとまりやすいので一括クリアを先頭に置き、一覧は既定で畳む。
    /// </summary>
    private void RenderIssues(UiState ui)
    {
        var issues = ui.SettingIssues;
        IssuesSection.Visibility = issues.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (issues.Count == 0) return;

        IssuesTitle.Text = MonthFlow.SettingIssuesTitle(issues);
        // 一括クリアが実際に消す件数（VM の担当可否判定）。行の種別で数えると希望どうしの c3w 衝突まで混ざる。
        var wishClear = _vm.WishOutOfScopeCount();
        // 一括クリアは一覧を開いて中身を見ているときだけ（見ずに消させない、3.693.0）。
        ClearOutOfScopeWishesButton.Visibility = _issuesOpen && wishClear > 1 ? Visibility.Visible : Visibility.Collapsed;
        ClearOutOfScopeWishesButton.Content = CellSheetLogic.BulkClearWishesLabel(wishClear);
        ClearOutOfScopeWishesButton.IsEnabled = !ui.Running;
        IssuesToggle.Content = _issuesOpen ? "ⓘ 一覧を閉じる" : "ⓘ 一覧を見る";
        IssuesList.Visibility = _issuesOpen ? Visibility.Visible : Visibility.Collapsed;
        IssuesGoEditButton.Visibility = _goEdit is null ? Visibility.Collapsed : Visibility.Visible;
        IssuesGoEditButton.IsEnabled = !ui.Running;
        if (!_issuesOpen) return;

        var shown = _issuesAll ? issues.Count : Math.Min(issues.Count, MaxIssueRows);
        if (!PanelCache.Refill(IssuesList, issues, shown, ui.Running)) return;
        foreach (var issue in issues.Take(shown))
        {
            var (tag, hex) = issue.Kind switch
            {
                IssueKind.Wish => ("希望", MagiAccent.Blue),
                IssueKind.Constraint => ("制約", MagiAccent.Red),
                IssueKind.Demand => ("必要人数", MagiAccent.Red),
                _ => ("回数", MagiAccent.Orange),
            };
            var fg = BrushOf("MagiOnErrorContainerBrush");
            var box = new StackPanel { Spacing = 4 };
            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            head.Children.Add(TagChip.Create(tag, hex));
            head.Children.Add(new TextBlock
            {
                Text = issue.Where, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = fg,
                TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            });
            box.Children.Add(head);
            box.Children.Add(new TextBlock { Text = issue.Problem, FontSize = 14, Foreground = fg, TextWrapping = TextWrapping.Wrap });
            box.Children.Add(new TextBlock { Text = $"→ {issue.Fix}", FontSize = 14, Foreground = fg, TextWrapping = TextWrapping.Wrap });
            // [設定ミスのワンタップ修正] Action==None のものは提案文だけ（自動修正の当てが無い）。
            if (issue.Action != SettingFixAction.None)
            {
                var apply = new Button
                {
                    Content = issue.ActionLabel.Length > 0 ? issue.ActionLabel : "この修正を適用",
                    FontSize = 14, HorizontalAlignment = HorizontalAlignment.Right, IsEnabled = !ui.Running,
                };
                apply.Click += (_, _) => _vm.ApplySettingFix(issue);
                box.Children.Add(apply);
            }
            IssuesList.Children.Add(Notice.Create(Notice.Kind.Error, box));
        }
        if (shown < issues.Count)
        {
            IssuesList.Children.Add(ShowAllIssuesButton(issues.Count - shown, () => { _issuesAll = true; Render(); }));
        }
    }

    /// <summary>Kotlin原本 <c>SettingIssuesShowAll</c>。条件タブの入力診断と共有する。</summary>
    internal static Button ShowAllIssuesButton(int hidden, Action onClick)
    {
        var b = new Button { Content = $"すべて表示（ほか {hidden}件）", FontSize = 14, MinHeight = 48 };
        b.Click += (_, _) => onClick();
        return b;
    }

    private async void OnClearOutOfScopeWishesClick(object sender, RoutedEventArgs e)
    {
        var n = _vm.WishOutOfScopeCount();
        if (n == 0) return;
        if (await ConfirmAsync("担当外の希望をまとめて消しますか？",
                $"担当外の希望 {n}件 をまとめて削除します。勤務表の割当は変わりません。元に戻すで取り消せます。", "まとめて消す", "消さない"))
            _vm.ClearOutOfScopeWishes();
    }

    private void OnIssuesToggleClick(object sender, RoutedEventArgs e)
    {
        _issuesOpen = !_issuesOpen;
        Render();
    }

    private void OnIssuesGoEditClick(object sender, RoutedEventArgs e) => _goEdit?.Invoke(_vm.Ui.SettingIssues.FirstOrDefault()?.Kind);

    private bool _c1DetailOpen;
    private bool _pinDetailOpen;
    private const int MaxC1Rows = 6;
    private const int MaxPinRows = 5;

    /// <summary>
    /// [phase9 #20] 期間の制約(c1)がなぜ直せなかったか（Kotlin原本 <c>C1PlateauCard</c>）。根拠は「研磨が実際に候補を作って却下した」
    /// 観測なので「構造的に不能」とは言わない。観測が無い（CauseUnknown）ときは理由を語らず「原因未確定」とだけ言う。
    /// 内訳の数字とエンジン内部の注記は既定で畳む（3.480.0）。
    /// </summary>
    private void RenderC1Plateau(UiState ui)
    {
        var diag = ui.C1Plateau;
        var show = diag is not null && (diag.CauseUnknown || diag.HasEntries);
        if (!show) return;

        if (diag!.CauseUnknown)
        {
            PanelCache.Refill(C1List);
            C1Title.Text = "期間の制約が残っています（原因未確定）";
            C1UnknownText.Text = $"残り {diag.RemainingC1} 件。今回の整えでは、この残りについて直し方を試した記録が残っていません。" +
                "原因は特定できていません。再作成すると記録が取れる場合があります。";
            C1UnknownText.Visibility = Visibility.Visible;
            C1NoteText.Visibility = C1MoreText.Visibility = C1DetailToggle.Visibility = C1GoEditButton.Visibility = Visibility.Collapsed;
            return;
        }

        C1Title.Text = "期間の制約がなぜ直せなかったか";
        C1UnknownText.Visibility = Visibility.Collapsed;
        C1NoteText.Visibility = _c1DetailOpen ? Visibility.Visible : Visibility.Collapsed;
        if (PanelCache.Refill(C1List, diag.Entries, _c1DetailOpen))
        {
            foreach (var e in diag.Entries.Take(MaxC1Rows))
            {
                var pin = e.Cause == C1PlateauCause.PinConstrained;
                var fg = BrushOf(pin ? "MagiOnErrorContainerBrush" : "MagiOnSecondaryContainerBrush");
                var box = new StackPanel { Spacing = 4 };
                var head = new Grid { ColumnSpacing = 8 };
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var label = new TextBlock { Text = e.Label, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = fg, TextWrapping = TextWrapping.Wrap };
                var chip = TagChip.Create(e.Cause switch
                {
                    C1PlateauCause.PinConstrained => "回数固定で却下",
                    C1PlateauCause.ScoreTradeoff => "他とのトレードオフ",
                    _ => "この直し方では候補なし",
                }, pin ? MagiAccent.Red : MagiAccent.Blue);
                Grid.SetColumn(label, 0); Grid.SetColumn(chip, 1);
                head.Children.Add(label); head.Children.Add(chip);
                box.Children.Add(head);
                if (_c1DetailOpen)
                {
                    // 根拠の内訳。「試した手が何件あって、何で落ちたか」を数で示す（推測でなく観測）。
                    var parts = new List<string>();
                    if (e.RejectedByPin > 0) parts.Add($"回数固定で却下 {e.RejectedByPin}件");
                    if (e.RejectedByScore > 0) parts.Add($"総合評価で却下 {e.RejectedByScore}件");
                    if (e.NoCandidate > 0) parts.Add($"候補なし {e.NoCandidate}件");
                    box.Children.Add(new TextBlock { Text = string.Join(" ・ ", parts), FontSize = 14, Foreground = fg, TextWrapping = TextWrapping.Wrap });
                }
                box.Children.Add(new TextBlock { Text = e.RecommendedAction(LabelOf), FontSize = 14, Foreground = fg, TextWrapping = TextWrapping.Wrap });
                C1List.Children.Add(Notice.Create(pin ? Notice.Kind.Error : Notice.Kind.Info, box));
            }
        }
        C1MoreText.Visibility = diag.Entries.Count > MaxC1Rows ? Visibility.Visible : Visibility.Collapsed;
        C1MoreText.Text = $"ほか {diag.Entries.Count - MaxC1Rows} 件（全件は「設定」の「ログ」から書き出せます）";
        C1DetailToggle.Visibility = Visibility.Visible;
        C1DetailToggle.Content = _c1DetailOpen ? "ⓘ 詳しい説明を閉じる" : "ⓘ 詳しい説明（数え方と内訳）";
        C1GoEditButton.Visibility = diag.PinConstrained > 0 && _goEdit is not null ? Visibility.Visible : Visibility.Collapsed;
        C1GoEditButton.IsEnabled = !ui.Running;
    }

    /// <summary>
    /// ④ 回数の固定が最適化に与えた影響（Kotlin原本 <c>PinFixedImpactCard</c>）。観測できた試行が1回以上あるときだけ出す
    /// （0 は「緩めても変わらない」の証明にはならない＝<see cref="PinTargetView"/> のKDoc参照）。
    /// 緩め幅は決め打ちしない（実測で ±1 と ±3 の優劣が逆転した）＝下限側・上限側を別々に1段だけ。
    /// </summary>
    private void RenderPinTargets(UiState ui)
    {
        var attempts = ui.ObservedPinBlockedAttempts;
        if (attempts <= 0) return;

        PinSummaryText.Text = $"回数を固定していることだけが理由で見送られた試行が、少なくとも {attempts} 回ありました。これらは他の条件では採用できる手でした。";
        PinDetailToggle.Content = _pinDetailOpen ? "ⓘ 詳しい説明を閉じる" : "ⓘ 詳しい説明（数の読み方）";
        PinDetailPanel.Visibility = _pinDetailOpen ? Visibility.Visible : Visibility.Collapsed;

        var targets = StopExplanation.OrderedPinTargets(ui.PinTargets, ui.StopSummary);
        var hasTargets = targets.Count > 0;
        PinTargetsTitle.Visibility = PinHintText.Visibility = hasTargets ? Visibility.Visible : Visibility.Collapsed;
        if (PanelCache.Refill(PinList, targets.Take(MaxPinRows).Select(t => (t, StopExplanation.PinTargetText(t, ui.StopSummary))), ui.Running))
        {
            foreach (var t in targets.Take(MaxPinRows))
            {
                var fg = BrushOf("MagiOnSecondaryContainerBrush");
                var box = new StackPanel { Spacing = 4 };
                box.Children.Add(new TextBlock
                {
                    Text = StopExplanation.PinTargetText(t, ui.StopSummary),
                    FontSize = 14, Foreground = fg, TextWrapping = TextWrapping.Wrap,
                });
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                var staff = t.Staff; var shift = t.Shift;
                // 0回に固定されている行では「下限を1下げる」が 0 でクランプされて無操作になるので、下げられるときだけ出す。
                if (t.PinnedCount > 0)
                {
                    var lo = new Button { Content = $"下限を1下げる（{t.PinnedCount - 1}〜{t.PinnedCount}）", FontSize = 14, IsEnabled = !ui.Running };
                    lo.Click += (_, _) => _vm.RelaxStaffRangePin(staff, shift, -1, 0);
                    buttons.Children.Add(lo);
                }
                var hi = new Button { Content = $"上限を1上げる（{t.PinnedCount}〜{t.PinnedCount + 1}）", FontSize = 14, IsEnabled = !ui.Running };
                hi.Click += (_, _) => _vm.RelaxStaffRangePin(staff, shift, 0, 1);
                buttons.Children.Add(hi);
                box.Children.Add(buttons);
                PinList.Children.Add(Notice.Create(Notice.Kind.Info, box));
            }
        }
        PinMoreText.Visibility = targets.Count > MaxPinRows ? Visibility.Visible : Visibility.Collapsed;
        PinMoreText.Text = $"ほか {targets.Count - MaxPinRows} 件（全件は「設定」の「ログ」から書き出せます）";
        PinGoEditButton.Visibility = _goEdit is null ? Visibility.Collapsed : Visibility.Visible;
        PinGoEditButton.IsEnabled = !ui.Running;
    }

    private static bool HasHardCauses(UiState ui) => ui.HasResult && ui.StopSummary is not null && ui.HardCauses.Count > 0;

    private IReadOnlyList<HardCauseText.Block>? _hardCausesShownAll;   // 「すべて表示」を押した組。別の結果になったら畳む

    /// <summary>必須違反の原因（Kotlin原本 <c>HardCauseCard</c>）。原因の 1 件を押すと直す所（<see cref="GuidedFixRules.LandingForHardCause"/>、手動固定は勤務表のそのセル）へ移る。</summary>
    private void RenderHardCauses(UiState ui)
    {
        var show = HasHardCauses(ui);
        HardCauseSection.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        HardCauseTitle.Text = HardCauseText.CardTitle;
        HardCauseLead.Text = HardCauseText.CardLead;
        var all = ReferenceEquals(_hardCausesShownAll, ui.HardCauses);
        var shown = all ? ui.HardCauses : ui.HardCauses.Take(HardCauseText.Preview).ToList();
        var fg = BrushOf("MagiOnErrorContainerBrush");
        TextBlock Line(string text, double size = 14, bool bold = false) => new()
        {
            Text = text, FontSize = size, Foreground = fg, TextWrapping = TextWrapping.Wrap,
            FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
        };
        var landings = shown.SelectMany(b => b.Groups).SelectMany(g => g.Items).Select(x => x.Cause).Distinct()
            .ToDictionary(c => c, c => GuidedFixRules.LandingForHardCause(c, GuidedFixRules.ExtWishDayOf(c.Staff, ui.Schedule, ui.ExtBanned)));
        if (PanelCache.Refill(HardCauseList, shown, landings.Values))
        {
            foreach (var b in shown)
            {
                var box = new StackPanel { Spacing = 4 };
                box.Children.Add(Line(b.Title, bold: true));
                foreach (var g in b.Groups)
                {
                    box.Children.Add(Line(g.Label, 12));
                    foreach (var x in g.Items)
                    {
                        var cause = x.Cause;
                        var landing = landings[cause];
                        var go = new HyperlinkButton { Content = new TextBlock { Text = $"{x.Text} ›", TextWrapping = TextWrapping.Wrap }, Foreground = fg, MinHeight = 44, Padding = new Thickness(8, 4, 8, 4) };
                        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(go, $"{x.Text}。{GuidedFixRules.HardCauseActionLabel(landing)}");
                        var title = b.Title;
                        go.Click += (_, _) => { if (landing is null) _jumpToCell(cause.Staff, cause.Day); else _goLanding?.Invoke(landing, title); };
                        box.Children.Add(go);
                    }
                }
                if (b.Note is { } note) box.Children.Add(Line(note, 12));
                if (!b.Minimal) box.Children.Add(Line(HardCauseText.NotMinimal, 12));
                HardCauseList.Children.Add(Notice.Create(Notice.Kind.Error, box));
            }
        }
        HardCauseMoreButton.Visibility = shown.Count < ui.HardCauses.Count ? Visibility.Visible : Visibility.Collapsed;
        HardCauseMoreButton.Content = $"すべて表示（ほか {ui.HardCauses.Count - shown.Count}件）";
        RenderWishAdvice(ui.WishAdvice);
    }

    private HardCauseText.WishAdvice? _wishAdviceShownAll;

    /// <summary>相談する希望の例。段が多いときは、いちばん少ない相談と、いちばん減る相談だけを先に出す。</summary>
    private void RenderWishAdvice(HardCauseText.WishAdvice? advice)
    {
        WishAdvicePanel.Visibility = advice is null ? Visibility.Collapsed : Visibility.Visible;
        var steps = advice is null ? Array.Empty<HardCauseText.WishStep>()
            : advice.Steps.Count <= 2 || ReferenceEquals(_wishAdviceShownAll, advice) ? advice.Steps
            : new[] { advice.Steps[0], advice.Steps[^1] };
        var hidden = (advice?.Steps.Count ?? 0) - steps.Count;
        WishAdviceMoreButton.Visibility = hidden > 0 ? Visibility.Visible : Visibility.Collapsed;
        WishAdviceMoreButton.Content = $"すべて表示（ほか {hidden}件）";
        if (advice is null || !PanelCache.Refill(WishAdvicePanel, advice.Lead, steps)) return;
        WishAdvicePanel.Children.Add(new TextBlock { Text = HardCauseText.WishAdviceTitle, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        WishAdvicePanel.Children.Add(new TextBlock { Text = advice.Lead, FontSize = 14, TextWrapping = TextWrapping.Wrap, Opacity = 0.8 });
        foreach (var s in steps)
        {
            WishAdvicePanel.Children.Add(new TextBlock { Text = s.Text, FontSize = 14, TextWrapping = TextWrapping.Wrap });
            foreach (var x in s.Items)
            {
                var landing = GuidedFixRules.LandingForHardCause(x.Cause, null);
                var go = new HyperlinkButton { Content = new TextBlock { Text = $"{x.Text} ›", TextWrapping = TextWrapping.Wrap }, MinHeight = 44, Padding = new Thickness(8, 4, 8, 4) };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(go, $"{x.Text}。{GuidedFixRules.HardCauseActionLabel(landing)}");
                go.Click += (_, _) => { if (landing is not null) _goLanding?.Invoke(landing, HardCauseText.WishAdviceTitle); };
                WishAdvicePanel.Children.Add(go);
            }
        }
    }

    private void OnWishAdviceMoreClick(object sender, RoutedEventArgs e) { _wishAdviceShownAll = _vm.Ui.WishAdvice; Render(); }

    private void OnHardCauseMoreClick(object sender, RoutedEventArgs e) { _hardCausesShownAll = _vm.Ui.HardCauses; Render(); }

    private void OnC1DetailToggleClick(object sender, RoutedEventArgs e) { _c1DetailOpen = !_c1DetailOpen; Render(); }
    private void OnPinDetailToggleClick(object sender, RoutedEventArgs e) { _pinDetailOpen = !_pinDetailOpen; Render(); }
    // 「個人の回数を見直す」（c1 頭打ち・回数固定の影響）＝回数の節へ（Kotlin: deepLinkEditSection = "yr_count"）。
    private void OnGoEditClick(object sender, RoutedEventArgs e) => _goEdit?.Invoke(IssueKind.Range);

    /// <summary>
    /// [2026-09-02, 配線] ④' 禁止の並び(c3n)診断。<see cref="UiState.ForbiddenDiag"/>
    /// （<see cref="MagiViewModel.RelaxForbiddenRule"/> と対だが、これまでこの画面が
    /// ForbiddenDiag自体を一度も読んでおらず、診断結果もその緩和手段もどちらも見えなかった）。
    /// 塞がっている(!Escapable) run だけを列挙する
    /// （崩せる見込みがある run まで並べると、緩和ボタンの意味が薄まる）。
    /// </summary>
    private void RenderForbiddenDiag(UiState ui)
    {
        var diag = ui.ForbiddenDiag;
        var blocked = diag?.Runs.Where(r => !r.Escapable).ToList() ?? new List<ForbiddenRunDiag>();
        if (diag is not { HasRuns: true }) return;
        ForbiddenNote.Text = CellSheetLogic.ForbiddenHeadline(diag);
        ForbiddenWallTitle.Visibility = ForbiddenWallText.Visibility = blocked.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var refill = PanelCache.Refill(ForbiddenList, blocked, ui.StartDate, ui.Running);
        if (blocked.Count == 0) return;
        ForbiddenWallTitle.Text = CellSheetLogic.ForbiddenWallHeading;
        ForbiddenWallText.Text = CellSheetLogic.ForbiddenWallNote(proven: blocked.All(r => r.Certified));

        if (!refill) return;
        foreach (var run in blocked)
        {
            var row = new StackPanel { Spacing = 2 };
            var span = DayText.Range(ui.StartDate, run.StartDay, run.StartDay + Math.Max(run.Cells.Count, 1) - 1);
            row.Children.Add(BodyText($"{run.StaffName} の {run.SeqLabel}（{span}）", semiBold: true));
            row.Children.Add(BodyText(run.Hint, dim: true));
            var relax = new Button { Content = "この並びの禁止を解除", FontSize = 14, HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = !ui.Running };
            var seqLabel = run.SeqLabel;
            var relaxText = CellSheetLogic.ForbiddenRelaxText(seqLabel, blocked.Count(r => r.SeqLabel == seqLabel));
            relax.Click += async (_, _) =>
            {
                if (await ConfirmAsync("禁止の並びを解除しますか？", relaxText, "解除する", "解除しない"))
                    _vm.RelaxForbiddenRule(seqLabel);
            };
            row.Children.Add(relax);
            ForbiddenList.Children.Add(row);
        }
    }

    private System.Threading.Tasks.Task<bool> ConfirmAsync(string title, string message, string primary, string close)
        => ConfirmDialog.ShowAsync(XamlRoot, title, new[] { message }, primary, close);

    /// <summary>⑤ 診断ログ。等幅・選択可（そのままコピーして共有できるように）。</summary>
    private void RenderLogs(UiState ui)
    {
        var logs = ui.Logs;
        LogSection.Visibility = logs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (logs.Count == 0)
        {
            LogText.Text = "";
            return;
        }

        var lines = logs.Take(MaxLogLines).ToList();
        if (logs.Count > MaxLogLines) lines.Add($"…（ほか {logs.Count - MaxLogLines}行）");
        LogText.Text = string.Join("\n", lines);
    }

    internal static string LabelOf(string family) =>
        BreakdownLabels.TryGetValue(family, out var jp) ? jp : family;

    /// <summary>本文1行。節の中身はすべてこの形（14px・折り返しあり）で作る。</summary>
    /// <remarks>
    /// [2026-09-10, 可読性] MagiThemeタイポスケールの本文最小(14)まで引き上げ済み（一覧行用に13へ
    /// 据え置いていたのを解消）。このファイルのButton.FontSize(14、行186/227/264/293)も同様に
    /// 引き上げ済みだが、Style(TargetType=TextBlock)を型的に受け付けられずトークン化の対象外なのは変わらず。
    /// </remarks>
    private static TextBlock BodyText(string text, bool semiBold = false, bool dim = false) => new()
    {
        Text = text,
        FontSize = 14,
        TextWrapping = TextWrapping.Wrap,
        FontWeight = semiBold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
        Opacity = dim ? 0.8 : 1.0,
    };
}
