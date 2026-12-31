using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using MagiApp.ViewModels;
using Windows.UI;
using MagiEngine;
using MagiEngine.V6;
using Microsoft.UI;
using MagiApp.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MagiApp.WinUI.Views;

/// <summary>
/// [フェーズ9] 「編集」タブ。Kotlin原本の入口3分割（月次条件／職員管理／年間マスター）を
/// 左の一覧の見出しとし、その下の節（<see cref="Sections"/>）を 1 つずつ開いて表す（クラスKDocは EditView.xaml 参照）。
///
/// [双方向反映のガード] <see cref="SettingsView"/> と同じ理由——<see cref="Render"/> がコントロールの値を
/// プログラム的に設定すると、その代入自体が <c>SelectionChanged</c> を発火させて逆流しうる。
/// <see cref="_syncingFromModel"/> を立てている間はイベントハンドラを no-op にする。
///
/// [開いている節はモデルではなく画面の状態] <see cref="UiState"/> に無い画面固有の状態なので <see cref="_section"/> に持つ。
/// <see cref="Render"/> はモデルが変わるたびに走るため、ここから左の一覧へ書き戻す向きに統一する。
///
/// [実行中の抑止] 構造編集の可否の唯一の根拠は ViewModel 側（<c>OptimizeInFlight()</c>——別アセンブリからは
/// 参照できない <c>internal</c>）で、そちらが実際の拒否を行う。この画面がするのは
/// <see cref="HomeView"/> と同じ<b>表示上の</b>抑止＝<c>Ui.Loaded &amp;&amp; !Ui.Running</c> でボタンを無効化し、
/// 押しても拒否されるだけのボタンを見せないことだけ。
/// </summary>
public sealed partial class EditView : UserControl, ITabView
{
    private readonly MagiViewModel _vm;
    private readonly UiSubscription _uiSub;
    private readonly CoalescedRender _renderCoalescer;
    private bool _syncingFromModel;

    /// <summary>開いているドア。0=月次条件 / 1=職員管理 / 2=年間マスター。</summary>
    private int _door;

    /// <summary>左の一覧で開いている節（<see cref="Sections"/> の Key）。編集は 1 節ずつ開き、描くのも開いている区分だけ。</summary>
    private string _section = "month";

    private static readonly (string Key, int Door)[] Sections =
    {
        ("month", 0), ("wish", 0), ("need", 0), ("staff", 1), ("staffRange", 1),
        ("master", 2), ("shift", 2), ("group", 2), ("canDo", 2), ("apt", 2), ("rule", 2),
    };

    /// <summary>職員/グループ/シフトの ComboBox の中身。差分があるときだけ作り直して選択を保つ。</summary>
    private IReadOnlyList<string> _staffItems = System.Array.Empty<string>();
    private IReadOnlyList<string> _groupItems = System.Array.Empty<string>();
    private IReadOnlyList<string> _wishStaffItems = System.Array.Empty<string>();
    private IReadOnlyList<string> _wishShiftItems = System.Array.Empty<string>();
    /// <summary>[phase9 #14] 適用パネルで選んだシフト（−1＝未選択）と「その他（担当外）」の開閉。</summary>
    private int _wishSelK = -1;
    private bool _wishShowOther;
    private IReadOnlyList<string> _needDayShiftItems = System.Array.Empty<string>();
    private IReadOnlyList<string> _masterGroupItems = System.Array.Empty<string>();
    private IReadOnlyList<string> _masterShiftItems = System.Array.Empty<string>();
    /// <summary>[3.515.6同期] シフト種別/グループのドラッグ並び替え用リスト。<see cref="ListView.ItemsSource"/>
    ///  に据え置き、内容が変わったときだけ作り直す（<see cref="SyncReorderList"/>）。ドラッグ中はWinUIが
    ///  この中身を直接並べ替えるため、確定(<c>DragItemsCompleted</c>)時に from/to を読み取って
    ///  <c>Ws1MoveShiftTo</c>/<c>Ws1MoveGroupTo</c> を呼び、その後の再描画で真の状態へ揃え直す。</summary>
    private readonly ObservableCollection<string> _shiftListItems = new();
    private readonly ObservableCollection<string> _groupListItems = new();
    private readonly ObservableCollection<string> _staffListItems = new();
    private int _staffDragFromIndex = -1;
    private int _shiftDragFromIndex = -1;
    private int _groupDragFromIndex = -1;
    private IReadOnlyList<string> _constraintRowItems = System.Array.Empty<string>();
    private IReadOnlyList<string> _masterSkillGroupItems = System.Array.Empty<string>();
    private IReadOnlyList<string> _staffSkillItems = System.Array.Empty<string>();
    private IReadOnlyList<string> _staffRangeShiftItems = System.Array.Empty<string>();
    private IReadOnlyList<string> _groupRangeGroupItems = System.Array.Empty<string>();
    private IReadOnlyList<string> _groupRangeShiftItems = System.Array.Empty<string>();

    /// <summary>制約編集(<see cref="ConstraintFamilyMetas"/>)のシフト記号欄5枠が共有する
    /// <c>_vm.ShiftKigouList()</c> のキャッシュ（5枠とも同じ中身のため1つで足りる。<see cref="SyncConstraintShiftCombos"/>）。</summary>
    private IReadOnlyList<string> _constraintShiftItems = System.Array.Empty<string>();

    /// <summary>群×シフトの担当可否・適切回数マトリクス（Ws1SetGroupShift/Ws1SetGroupApt）が
    /// 直近に組み立てた行/列の記号。群数・シフト数・記号が変わったときだけ<see cref="BuildGroupShiftMatrix"/>
    /// でグリッドを作り直す（それ以外は既存コントロールの値だけ更新——毎回作り直すと入力中の
    /// 適切回数テキストボックスからフォーカスが飛ぶため）。</summary>
    private IReadOnlyList<string> _matrixGroupKigou = System.Array.Empty<string>();
    private IReadOnlyList<string> _matrixShiftKigou = System.Array.Empty<string>();
    /// <summary>[マトリックス再設計] 担当可否セル＝セル全面がタップ標的の <see cref="Button"/>（✓/—）。
    /// 適切回数は別マトリクス（<see cref="_aptCells"/>）へ分離した。</summary>
    private readonly Dictionary<(int G, int K), Button> _matrixCells = new();
    private readonly Dictionary<(int G, int K), TextBox> _aptCells = new();
    /// <summary>行ヘッダ（群名）/列ヘッダ（シフト名）のボタン。一括操作の有効/無効を実行中に同期する。</summary>
    private readonly List<Button> _matrixHeaderButtons = new();

    /// <summary>入力欄へ最後に取り込んだ職員 index。選択が変わったときだけ名前欄を上書きする
    /// （毎回上書きすると入力途中の名前が消えるため）。</summary>
    private int _syncedStaffIndex = -1;
    /// <summary>その職員についてスキル区分コンボへ取り込んだ位置。「改名・所属変更」はコンボがここから動いたときだけ区分を書く。</summary>
    private int _syncedSkillComboIndex = -1;

    /// <summary>希望シフトの月間カレンダー（<see cref="RenderWishCalendar"/>）でタップ選択中の日
    /// （1始まり）。<see cref="WishStaffCombo"/> の選択が変わったら（別人の選択を持ち越さないよう）
    /// リセットする——直近に同期した職員は <see cref="_wishPick"/> に持つ（3.650.0: 位置でなく名前で追う）。</summary>
    private readonly HashSet<int> _wishSelectedDays = new();

    /// <summary>拡張希望の入力で選んでいる禁止シフト（index）。</summary>
    private readonly HashSet<int> _extWishSel = new();

    /// <summary>[phase9 #13] 必要人数カレンダーの選択日（1 始まり）と、選択を持ち越すシフト。</summary>
    private readonly HashSet<int> _needSelectedDays = new();
    private EditPick _needPick = EditPick.None;
    private IReadOnlyList<string> _needCalShiftItems = Array.Empty<string>();
    private EditPick _wishPick = EditPick.None;

    /// <summary>年間マスターのグループ選択も同じ理由で「選択が変わったときだけ取り込む」。</summary>
    private int _syncedMasterGroupIndex = -1;

    /// <summary>年間マスターのシフト選択も同じ理由で「選択が変わったときだけ取り込む」。</summary>
    private int _syncedMasterShiftIndex = -1;

    /// <summary>年間マスターのスキル区分選択も同じ理由で「選択が変わったときだけ取り込む」。</summary>
    private int _syncedMasterSkillGroupIndex = -1;

    /// <summary>制約の種類(<see cref="ConstraintFamilyCombo"/>)選択も同じ理由。種類が変わったときは
    /// 行選択・入力欄を必ずリセットする（前の種類の行indexを新しい種類へ誤って持ち越さないため）。</summary>
    private string? _syncedConstraintFamilyKey;

    /// <summary>制約の行選択(<see cref="ConstraintRowCombo"/>)も同じ理由で「選択が変わったときだけ取り込む」。</summary>
    private int _syncedConstraintRowIndex = -1;

    /// <summary>希望シフト/日別必要人数の表示上限（件）。超えた分は件数だけ添える
    /// （AnalysisView.MaxIssueRows と同じ理由——最大30名×31日で930件になりうる）。</summary>
    private const int MaxOverrideRows = 60;

    private readonly MainWindow? _window;

    public EditView(MagiViewModel vm, MainWindow? window = null)
    {
        _vm = vm;
        _window = window;
        InitializeComponent();
        // [3.515.6同期] ItemsSource はここで一度だけ束ねる（ObservableCollectionの変更はListViewへ自動反映
        //   されるため、以後は_shiftListItems/_groupListItemsの中身だけ更新する。RenderMasterのたびに
        //   ItemsSourceを差し替えるとドラッグ中の内部状態を壊しかねないため避ける）。
        ShiftListView.ItemsSource = _shiftListItems;
        GroupListView.ItemsSource = _groupListItems;
        StaffListView.ItemsSource = _staffListItems;
        AttachPickPads();
        // 対象を選び直したら描き直す＝［追加する］［変更する］［削除］が押せる・押せないが、選んだその場で変わる。
        foreach (var combo in new[] { StaffCombo, GroupCombo, GroupRangeGroupCombo, MasterShiftCombo, MasterGroupCombo, MasterSkillGroupCombo, ConstraintFamilyCombo, ConstraintRowCombo })
            combo.SelectionChanged += (_, _) => { if (!_syncingFromModel) _renderCoalescer.Request(); };
        _renderCoalescer = new CoalescedRender(DispatcherQueue, Render);
        _uiSub = new UiSubscription(_vm.Ui, OnUiChanged);
        _uiSub.Attach();
        Render();
    }

    /// <summary>数字の欄とルールの欄に、押して選ぶ候補を付ける。</summary>
    private void AttachPickPads()
    {
        foreach (var box in new[] { WishDayBox, NeedDayDayBox }) PickPad.Attach(box, () => PickPad.Numbers(1, _vm.Ui.Days));
        PickPad.Attach(MasterDaysBox, () => PickPad.Numbers(1, 31));
        foreach (var box in new[] { NeedApplyP1Box, NeedApplyP2Box, NeedDayP1Box, NeedDayP2Box, MasterShiftNeed1Box, MasterShiftNeed2Box })
            PickPad.Attach(box, () => PickPad.Numbers(0, _vm.Ui.Staff));
        foreach (var box in new[] { StaffRangeLoBox, StaffRangeHiBox, GroupRangeLoBox, GroupRangeHiBox }) PickPad.Attach(box, () => PickPad.Numbers(0, _vm.Ui.Days));
        var fields = ConstraintFieldBoxes();
        for (var i = 0; i < fields.Length; i++)
        {
            var at = i;
            PickPad.Attach(fields[i], () => ConstraintChoices(at));
        }
    }

    /// <summary>ルールの i 番目の欄の候補（<see cref="ConstraintFamilyMetas"/> の欄の並びに対応）。</summary>
    private PickPad.Choices? ConstraintChoices(int i) => (ConstraintFamilyKey(), i) switch
    {
        ("cons3" or "cons3n" or "cons3m" or "cons3mn", _) => new(_vm.ShiftKigouList()),
        ("cons41" or "consFreeDay" or "consAllHands", 0) or ("cons42", 0 or 2) => new(_vm.GroupKigouList()),
        ("cons41s", 0) or ("cons42s", 0 or 2) => new(_vm.SkillGroupKigouList()),
        ("consFreeDay" or "consAllHands", 1) => new(_vm.ShiftKigouList(), PickPad.Mode.Many),
        ("consFreeDay" or "consAllHands", 2) => new(PeriodChoices(), PickPad.Mode.Period),
        ("cons41" or "cons41s", 2 or 3) => PickPad.Numbers(0, _vm.Ui.Staff),
        ("cons1", 0) or ("consGap", 1) or ("consFreeDay" or "consAllHands", 3) => PickPad.Numbers(1, _vm.Ui.Days),
        ("cons1", 2) or ("cons2", 1) => PickPad.Numbers(0, _vm.Ui.Days),
        _ => null,
    };

    private List<string> PeriodChoices()
    {
        var weeks = Enumerable.Range(1, 6).Where(n => MagiEngine.V6.FreeDayRule.Windows($"第{n}週", _vm.Ui.StartDate, _vm.Ui.Days) is not null).Select(n => $"第{n}週");
        return weeks.Prepend("毎週").Concat(PickPad.Numbers(1, _vm.Ui.Days).Items).ToList();
    }

    /// <inheritdoc/>
    public void SetShown(bool shown)
    {
        if (!shown) _uiSub.Detach();
        else if (_uiSub.Attach()) Render();
    }

    // [2026-09-10, カクつき/フリーズ対策] CoalescedRender のKDoc参照。
    private void OnUiChanged(object? sender, PropertyChangedEventArgs e) { if (!RunTick.Skips(e, _vm.Ui)) _renderCoalescer.Request(); }

    private void Render()
    {
        _syncingFromModel = true;
        try
        {
            var ui = _vm.Ui;
            // 構造編集ができる状態か（表示上の抑止のみ。クラスKDoc参照）。
            var editable = ui.Loaded && !ui.Running;
            RenderSection();
            RenderNavCounts(ui);
            MaybeShowMonthMovePrompt(ui);
            switch (_section)
            {
                case "month": RenderMonthly(ui, editable); break;
                case "wish": RenderWish(ui, editable); break;
                case "need": RenderNeedDay(ui, editable); break;
                case "staff" or "staffRange": RenderStaff(ui, editable); break;
                default:
                    RenderMaster(ui, editable);
                    RenderSkillGroups(ui, editable);
                    RenderGroupShiftMatrix(ui, editable);
                    break;
            }
        }
        finally
        {
            _syncingFromModel = false;
        }
        // [3.707.0 Q10] 選択を外した・適用したあとの塗りを下部バーへ（パネルが閉じたら見出しか再作成が主に戻る）。
        _window?.RenderShell();
    }

    /// <summary>入れた人数と例外の件数は、開く前に見えるよう左の一覧に添える（読み上げの名前は節の名のまま、件数は状態として）。</summary>
    private void RenderNavCounts(UiState ui)
    {
        var v = ui.Loaded ? _vm.MonthlyChecklist() : null;
        var (wish, need) = v is null ? ("希望シフト", "日別の必要人数") : CellSheetLogic.CondNavLabels(v.Entry, v.NeedStdOk, v.NeedExceptions);
        WishNavText.Text = wish;
        NeedNavText.Text = need;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(WishNavItem, wish);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(NeedNavItem, need);
        WishEntryText.Text = v is null || v.Entry.NoInput == 0 ? "" : $"{v.Entry.Text()}。{CellSheetLogic.CondWishUnknown}";
        WishEntryText.Visibility = WishEntryText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderSection()
    {
        var item = SectionNav.Items.OfType<ListViewItem>().FirstOrDefault(x => (string?)x.Tag == _section);
        if (item is not null && !ReferenceEquals(SectionNav.SelectedItem, item)) SectionNav.SelectedItem = item;
        void Show(FrameworkElement pane, bool on) => pane.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Show(MonthPane, _section == "month");
        Show(WishPane, _section == "wish");
        Show(NeedPane, _section == "need");
        Show(StaffHeadPane, _door == 1);
        Show(StaffPane, _section == "staff");
        Show(StaffRangePane, _section == "staffRange");
        Show(MasterPane, _section == "master");
        Show(ShiftPane, _section == "shift");
        Show(GroupPane, _section == "group");
        Show(CanDoPane, _section == "canDo");
        Show(AptPane, _section == "apt");
        Show(RulePane, _section == "rule");
    }

    /// <summary>節を開いて先頭から見せる（着地・見出しカードのボタン・左の一覧の共通の入口）。</summary>
    private void ShowSection(string key)
    {
        var at = System.Array.FindIndex(Sections, x => x.Key == key);
        if (at < 0) return;
        _section = key;
        _door = Sections[at].Door;
        Render();
        ScrollToTop();
    }

    // ===== 月次条件 =====

    private void RenderMonthly(UiState ui, bool editable)
    {
        PeriodText.Text = ui.Loaded
            ? $"対象期間: {FormatPeriod(ui.StartDate, ui.Days)}"
            : "対象期間: （データ読込中）";
        PrevMonthButton.IsEnabled = editable;
        NextStepMonthButton.IsEnabled = editable;
        NextMonthButton.IsEnabled = editable;
        var next = DateTime.Today.AddMonths(1);
        NextMonthButton.Visibility = ui.Loaded && DayText.Month(ui.StartDate) == $"{next.Year}年{next.Month}月" ? Visibility.Collapsed : Visibility.Visible;

        RenderChecklist(ui);
    }

    /// <summary>
    /// [phase9 #15] 「今月の作成条件」（Kotlin原本 <c>MonthlyChecklistCard</c>、3.483.0 E-3 の形）。read-only。
    /// 希望と必要人数の件数は左の一覧（<see cref="RenderNavCounts"/>）。入力診断の行は押すとその場に上位 6 件を開く（今月タブへ往復させない）。
    /// 原本の「▶ 勤務表をつくる」は 3.482.0 で撤去済み（フッターに一本化）なので置かない。
    /// </summary>
    private void RenderChecklist(UiState ui)
    {
        ChecklistPanel.Visibility = ui.Loaded ? Visibility.Visible : Visibility.Collapsed;
        if (!ui.Loaded) return;
        var plan = HeaderPlanNow(0);
        EditHeaderTitle.Text = plan.Title;
        RenderHeaderButtons(plan);
        static (string Label, string Value) Split(string point) => (point[..point.IndexOf(' ')], point[(point.IndexOf(' ') + 1)..]);
        var (issueLabel, issueValue) = Split(plan.Points[0]);
        var issues = SettingIssues.FixItems(ui.SettingIssues);
        var issueText = issueValue + (issues.Count == 0 ? "" : _checklistIssuesOpen ? " ▾" : " ▸");
        if (PanelCache.Refill(ChecklistHost, issueLabel, issueText, issues.Count)) ChecklistHost.Children.Add(ChecklistRow(issueLabel, issueText, ok: issues.Count == 0,
            onClick: issues.Count > 0 ? () => { _checklistIssuesOpen = !_checklistIssuesOpen; Render(); } : null));

        var open = _checklistIssuesOpen && issues.Count > 0;
        ChecklistIssuesHost.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (!open) return;
        var shown = _checklistIssuesAll ? issues.Count : Math.Min(issues.Count, ChecklistIssueRows);
        if (!PanelCache.Refill(ChecklistIssuesHost, issues, shown)) return;
        foreach (var iss in issues.Take(shown))
        {
            ChecklistIssuesHost.Children.Add(new TextBlock
            {
                Text = $"・{iss.Where}：{iss.Problem}", FontSize = 14, Opacity = 0.8, TextWrapping = TextWrapping.Wrap,
            });
        }
        if (shown < issues.Count)
        {
            ChecklistIssuesHost.Children.Add(AnalysisView.ShowAllIssuesButton(issues.Count - shown, () => { _checklistIssuesAll = true; Render(); }));
        }
    }

    private const int ChecklistIssueRows = 6;

    internal int Door => _door;

    /// <summary>[3.707.0 E-2] 見出しカードの中身（Kotlin <c>editHeaderPlan</c> の呼出側）。下部バーの塗り（Q10）も MainWindow がここから引く。</summary>
    internal EditHeaderPlan HeaderPlanNow(int? scope = null)
    {
        var ui = _vm.Ui;
        var counts = HeaderCountsNow();
        // 隠れている節の選択では下部の塗りを譲らない（適用ボタンが見えていないため）。
        var panelOpen = (_section == "wish" && WishStaffCombo.SelectedIndex >= 0 && _wishSelectedDays.Count > 0) || (_section == "need" && NeedCalShiftCombo.SelectedIndex >= 0 && _needSelectedDays.Count > 0);
        return CellSheetLogic.EditHeaderPlanOf(scope ?? _door, counts, panelOpen, ui.HasResult && (ui.RanBeforeEdit || (_window?.CondEdited ?? false)), ui.Running);
    }

    /// <summary>見出しカードに要る数（3 区分で共通）。</summary>
    private EditHeaderCounts HeaderCountsNow()
    {
        var ui = _vm.Ui;
        var month = DayText.Month(ui.StartDate);
        var sc = _vm.GetSetupCounts();
        var shortShifts = ui.Loaded ? _vm.StaffingReality().Count(r => r.Q < r.MaxNeed) : 0;
        return new EditHeaderCounts(month, ui.StaffNames.Count, ui.ShiftSymbols.Count,
            SettingIssues.FixItems(ui.SettingIssues).Count, !NextActionGuide.WishTrialCandidatesOf(ui).IsEmpty, sc.Constraints, sc.Ranges, shortShifts);
    }

    private void RenderHeaderButtons(EditHeaderPlan plan)
    {
        EditHeaderConflictsLink.Content = CellSheetLogic.WishConflictsButton;
        EditHeaderConflictsLink.Visibility = plan.Secondary == EditHeaderSecondary.WishConflicts ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>選択の出し入れ（カレンダーのタップ）のあと、見出しの塗りと下部バーを合わせる。</summary>
    private void RefreshHeaderAndBar()
    {
        if (_vm.Ui.Loaded) RenderHeaderButtons(HeaderPlanNow(0));
        _window?.RenderShell();
    }

    private void OnEditCountRowClick(object sender, RoutedEventArgs e) => _window?.GoEditLanding(new EditLanding(2, "yr_count"));

    private void OnEditHeaderConflictsClick(object sender, RoutedEventArgs e) => _window?.ShowWishConflicts();

    /// <summary>[3.707.0 3a-3] 結果のあとに月次条件を変えた印（作成を始めたら MainWindow が戻す）。VM を呼ぶ前に立てる＝その変更通知で下部バーが塗りになる。</summary>
    private void MarkConditionEdited()
    {
        if (_window is not null) _window.CondEdited = true;
    }

    private bool _checklistIssuesOpen;
    private bool _checklistIssuesAll;

    /// <summary>✓/！＋ラベル＋値の 1 行。onClick があるときは行全体がボタン（値の末尾に「›」）。</summary>
    private static FrameworkElement ChecklistRow(string label, string value, bool? ok, Action? onClick = null)
    {
        // ok=null＝判定しない行（数だけ見せる）
        var mark = new TextBlock
        {
            Text = ok switch { null => "—", true => "✓", false => "！" }, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Width = 16,
            Foreground = ok is null ? BrushOf("MagiOnSurfaceVariantBrush") : (Brush)Application.Current.Resources[ok == true ? "MagiTertiaryBrush" : "MagiErrorBrush"],
        };
        var lbl = new TextBlock { Text = label, Style = (Style)Application.Current.Resources["MagiBodyMediumTextStyle"] };
        var val = new TextBlock
        {
            Text = value + (onClick is null ? "" : " ›"),
            Style = (Style)Application.Current.Resources["MagiBodyMediumTextStyle"],
            Foreground = onClick is null ? BrushOf("MagiOnSurfaceVariantBrush") : (Brush)Application.Current.Resources["MagiPrimaryBrush"],
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(mark, 0); Grid.SetColumn(lbl, 1); Grid.SetColumn(val, 2);
        grid.Children.Add(mark); grid.Children.Add(lbl); grid.Children.Add(val);
        if (onClick is null) return grid;
        var btn = new Button
        {
            Content = grid, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(0, 4, 0, 4),
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    /// <summary>「2026-07-01」＋31日 → 「2026年7月1日 から 31日間」。読めない開始日はそのまま出す。</summary>
    private static string FormatPeriod(string startDate, int days)
    {
        if (System.DateOnly.TryParseExact(
                startDate, "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None,
                out var d))
        {
            return $"{d.Year}年{d.Month}月{d.Day}日 から {days}日間";
        }
        return startDate.Length == 0 ? $"{days}日間" : $"{startDate} から {days}日間";
    }

    private void OnNextMonthClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        _vm.SetNextMonth();
        // 期間が変わると職員の並びは変わらないが、入力欄は取り込み直す（下記 OnAdd/Edit と同じ理由）。
        _syncedStaffIndex = -1;
    }

    /// <summary>
    /// [2026-09-02, 配線] ShiftMonth（フェーズ9で移植・テスト済み）はこれまで呼び出し口が無かった。
    /// 「来月にする」(SetNextMonth) は常に翌月へ一足飛びだが、Kotlin原本の MonthPickerCard は
    /// それに加えて「前の月」「次の月」の1か月ずつの移動も併設する。同じ理由で職員入力欄を取り込み直す。
    /// </summary>
    private void OnPrevMonthClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        _vm.ShiftMonth(-1);
        _syncedStaffIndex = -1;
    }

    private void OnNextStepMonthClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        _vm.ShiftMonth(1);
        _syncedStaffIndex = -1;
    }

    // ===== 希望シフト（月次条件） =====

    /// <summary>選択肢を差分更新（新規作成しない）。中身が変わらなければ選択位置を保つ。</summary>
    private static void SyncItems(ComboBox combo, IReadOnlyList<string> items, ref IReadOnlyList<string> cache)
    {
        if (cache.SequenceEqual(items)) return;
        cache = items;
        var keep = combo.SelectedIndex;
        combo.ItemsSource = items.ToList();
        combo.SelectedIndex = keep >= 0 && keep < items.Count ? keep : (items.Count > 0 ? 0 : -1);
    }

    /// <summary>[3.650.0/外部レビュー] 希望の職員・必要人数のシフトの選択を位置でなく名前（記号）で追う（<see cref="EditPick.Resolve"/>）。
    /// 並び替え・削除のあとに別の人・別のシフトへ選択日 <paramref name="days"/> を持ち越さず、期間が変われば選択日を捨てる（<see cref="SyncItems"/> は位置を保つ）。
    /// 一覧が同じままコンボの位置が動いた＝利用者が選び直した（別の対象の日は持ち越さない）。</summary>
    private static EditPick SyncPick(Microsoft.UI.Xaml.Controls.Primitives.Selector combo, IReadOnlyList<string> items, ref IReadOnlyList<string> cache, EditPick pick, string period, HashSet<int> days)
    {
        if (!cache.SequenceEqual(items))
        {
            cache = items;
            combo.ItemsSource = items.ToList();
        }
        else if (combo.SelectedIndex >= 0 && combo.SelectedIndex != pick.Index)
        {
            days.Clear();
            return EditPick.PickAt(pick, items, period, combo.SelectedIndex) with { Days = EditPick.NoDays };
        }
        var next = EditPick.Resolve(pick with { Days = days.ToHashSet() }, items, period);
        if (next.Days.Count == 0) days.Clear();
        combo.SelectedIndex = items.Count > 0 ? next.Index : -1;
        return next with { Days = EditPick.NoDays };
    }

    /// <summary>[3.515.6同期] <see cref="_shiftListItems"/>/<see cref="_groupListItems"/>を
    ///  真の状態(<paramref name="items"/>)へ揃える。ドラッグ完了直後の再描画では、WinUIが自前で
    ///  並べ替えた見た目を、ここで<c>Ws1MoveShiftTo</c>/<c>Ws1MoveGroupTo</c>確定後の実際の順序で
    ///  上書きする（framework側の見た目が真の状態とずれても、次の描画で必ず正される）。</summary>
    private static void SyncReorderList(ObservableCollection<string> collection, IReadOnlyList<string> items)
    {
        if (collection.SequenceEqual(items)) return;
        collection.Clear();
        foreach (var item in items) collection.Add(item);
    }

    private void OnShiftListDragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        var item = e.Items.Count > 0 ? e.Items[0] as string : null;
        _shiftDragFromIndex = item is null ? -1 : _shiftListItems.IndexOf(item);
    }

    private void OnShiftListDragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        var from = _shiftDragFromIndex;
        _shiftDragFromIndex = -1;
        if (from < 0) return;
        var item = args.Items.Count > 0 ? args.Items[0] as string : null;
        var to = item is null ? -1 : _shiftListItems.IndexOf(item);
        if (to < 0 || to == from) return;
        _vm.Ws1MoveShiftTo(from, to);
    }

    private void OnGroupListDragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        var item = e.Items.Count > 0 ? e.Items[0] as string : null;
        _groupDragFromIndex = item is null ? -1 : _groupListItems.IndexOf(item);
    }

    private void OnGroupListDragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        var from = _groupDragFromIndex;
        _groupDragFromIndex = -1;
        if (from < 0) return;
        var item = args.Items.Count > 0 ? args.Items[0] as string : null;
        var to = item is null ? -1 : _groupListItems.IndexOf(item);
        if (to < 0 || to == from) return;
        _vm.Ws1MoveGroupTo(from, to);
    }

    private void OnStaffListDragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        var item = e.Items.Count > 0 ? e.Items[0] as string : null;
        _staffDragFromIndex = item is null ? -1 : _staffListItems.IndexOf(item);
    }

    private void OnStaffListDragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        var from = _staffDragFromIndex;
        _staffDragFromIndex = -1;
        if (from < 0) return;
        var item = args.Items.Count > 0 ? args.Items[0] as string : null;
        var to = item is null ? -1 : _staffListItems.IndexOf(item);
        if (to < 0 || to == from) return;
        _vm.Ws1MoveStaffTo(from, to);
        // 右の入力欄は、位置でなく同じ職員を指し続ける。
        StaffCombo.SelectedIndex = CellSheetLogic.IndexAfterMove(StaffCombo.SelectedIndex, from, to);
    }

    /// <summary>1 行に 1 件ずつ入れてまとめて追加するダイアログ（Kotlin <c>BulkAddDialog</c>）。<paramref name="groups"/> を渡すと入れる先のグループも選ぶ。</summary>
    private async Task<(IReadOnlyList<string> Lines, int Group)?> AskBulkAddAsync(string title, string hint, IReadOnlyList<string>? groups)
    {
        var box = new TextBox { AcceptsReturn = true, MinHeight = 160, MaxHeight = 320, Header = "1行に1件" };
        var combo = groups is null ? null : new ComboBox { Header = "既定のグループ", ItemsSource = groups, SelectedIndex = groups.Count > 0 ? 0 : -1 };
        var count = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = hint, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(box);
        if (combo is not null) panel.Children.Add(combo);
        panel.Children.Add(count);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = title, Content = panel, PrimaryButtonText = "追加する", CloseButtonText = "追加しない",
            DefaultButton = ContentDialogButton.None, IsPrimaryButtonEnabled = false,
        };
        void Refresh()
        {
            var n = CellSheetLogic.BulkLines(box.Text).Count;
            count.Text = $"追加: {n}件";
            dialog.IsPrimaryButtonEnabled = n > 0 && (combo is null || combo.SelectedIndex >= 0);
        }
        box.TextChanged += (_, _) => Refresh();
        if (combo is not null) combo.SelectionChanged += (_, _) => Refresh();
        Refresh();
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? (CellSheetLogic.BulkLines(box.Text), combo?.SelectedIndex ?? 0) : null;
    }

    private async void OnAddStaffBulkClick(object sender, RoutedEventArgs e)
    {
        if (await AskBulkAddAsync("職員をまとめて追加", "名前を改行で区切って入れます。全員を下のグループに追加します（後で1人ずつ変えられます）。", _vm.GroupLabels()) is { } r)
            _vm.Ws1AddStaffBulk(r.Lines, r.Group);
    }

    private async void OnAddShiftsBulkClick(object sender, RoutedEventArgs e)
    {
        if (await AskBulkAddAsync("シフトをまとめて追加", "記号を改行で区切って入れます（例: 休 / Dﾃ / A4）。記号がそのまま名前になります。", null) is { } r)
            _vm.Ws1AddShiftsBulk(r.Lines);
    }

    /// <summary>希望・割当の一括操作（<see cref="BulkDialog"/>）。ここからは「希望」を選んだ状態で開く。</summary>
    private async void OnWishBulkClick(object sender, RoutedEventArgs e) => await BulkDialog.ShowAsync(_vm, XamlRoot, assign: false, MarkConditionEdited);

    /// <summary>選んだ日のうち、いまの職員の拡張希望に入っている日（1 始まり）。</summary>
    private List<int> SelectedExtWishDays()
    {
        var i = WishStaffCombo.SelectedIndex;
        return _vm.ExtWishViews().Where(v => v.I == i).SelectMany(v => v.Days).Where(_wishSelectedDays.Contains).Distinct().OrderBy(d => d).ToList();
    }

    private async void OnClearExtWishDaysClick(object sender, RoutedEventArgs e)
    {
        var i = WishStaffCombo.SelectedIndex;
        var days = SelectedExtWishDays().Select(d => d - 1).ToList();
        if (i < 0 || days.Count == 0) return;
        var ui = _vm.Ui;
        if (!await ConfirmAsync("選択した日の拡張希望を消しますか？",
                $"{ui.StaffNames[i]}の{string.Join("・", days.Select(j => DayText.Short(ui.StartDate, j)))}を拡張希望から外します。元に戻すで復元できます。", "拡張希望を消す", "消さない"))
            return;
        if (WishStaffCombo.SelectedIndex != i) return;
        MarkConditionEdited();
        _vm.RemoveExtWishDays(i, days);
        _wishSelectedDays.Clear();
    }

    private void RenderWish(UiState ui, bool editable)
    {
        var wishKey = _wishPick.Key;
        _wishPick = SyncPick(WishStaffCombo, ui.StaffNames, ref _wishStaffItems, _wishPick, EditPick.PeriodOf(ui.StartDate, ui.Days), _wishSelectedDays);
        if (_wishPick.Key != wishKey) _extWishSel.Clear();
        SyncItems(WishShiftCombo, ui.ShiftSymbols, ref _wishShiftItems);
        SetWishButton.IsEnabled = editable;
        WishBulkButton.IsEnabled = editable;

        RenderWishCalendar(ui, editable);

        var rows = _vm.WishOverrides();
        RenderWishStaffSummary(ui, rows);
        ApplyWishesButton.IsEnabled = editable && rows.Count > 0;
        GroupEqualizeNoteText.Text = CellSheetLogic.GroupEqualizeNote;
        GroupEqualizeButton.Content = CellSheetLogic.GroupEqualizeButton;
        GroupEqualizeButton.IsEnabled = editable;
        TargetCountButton.Content = CellSheetLogic.TargetCountButton;
        TargetCountButton.IsEnabled = editable;
        TargetCountButton.Visibility = MagiEngine.V6.CpsatBridge.Available ? Visibility.Visible : Visibility.Collapsed;
        ClearAllWishesButton.IsEnabled = editable && rows.Count > 0;
        // [2026-09-10, 可読性] このファイルのFontSizeはMagiThemeタイポスケールの本文最小(14)まで
        //   引き上げ済み（一覧行/密グリッド用に10〜13へ据え置いていたのを解消。Button.FontSizeは
        //   Style(TargetType=TextBlock)を型的に受け付けられずトークン化の対象外なのは変わらず）。
        if (PanelCache.Refill(WishListHost, rows.Take(MaxOverrideRows), rows.Count, editable))
        {
            foreach (var v in rows.Take(MaxOverrideRows))
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                row.Children.Add(new TextBlock
                {
                    Text = $"{v.StaffName} {v.Day}日 → {v.Kigou}", FontSize = 14, VerticalAlignment = VerticalAlignment.Center,
                });
                var remove = new Button { Content = "削除", FontSize = 14, IsEnabled = editable };
                var i = v.I; var j = v.J;
                remove.Click += (_, _) => { MarkConditionEdited(); _vm.RemoveWish(i, j); };
                row.Children.Add(remove);
                WishListHost.Children.Add(row);
            }
            if (rows.Count > MaxOverrideRows)
            {
                WishListHost.Children.Add(new TextBlock { Text = $"ほか {rows.Count - MaxOverrideRows}件", FontSize = 14, Opacity = 0.8 });
            }
        }

        var extViews = _vm.ExtWishViews();
        if (!PanelCache.Refill(ExtWishListHost, extViews, editable)) return;
        foreach (var e in extViews)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new TextBlock
            {
                Text = $"{e.StaffName} {string.Join(",", e.Days)}日 {string.Join("・", e.Kigou)}以外", FontSize = 14, VerticalAlignment = VerticalAlignment.Center,
            });
            var remove = new Button { Content = "削除", FontSize = 14, IsEnabled = editable };
            var index = e.Index;
            remove.Click += (_, _) => { MarkConditionEdited(); _vm.RemoveExtWish(index); };
            row.Children.Add(remove);
            ExtWishListHost.Children.Add(row);
        }
    }

    /// <summary>[3.707.0 3b-1・3b-2] 選んだ職員の件数の行と、その職員のぶつかっている希望への文字ボタン（先頭の 1 件の日、件数は出さない）。</summary>
    private void RenderWishStaffSummary(UiState ui, IReadOnlyList<MagiViewModel.WishView> rows)
    {
        var i = WishStaffCombo.SelectedIndex;
        var has = ui.Loaded && i >= 0 && i < ui.StaffNames.Count;
        WishStaffSummaryText.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        WishConflictLink.Visibility = Visibility.Collapsed;
        if (!has) return;
        var name = ui.StaffNames[i];
        WishStaffSummaryText.Text = CellSheetLogic.WishStaffSummary(name, rows.Count(v => v.I == i), _vm.ExtWishViews().Count(e => e.I == i));
        var c = NextActionGuide.WishTrialCandidatesOf(ui);
        var conflict = c.Direct.FirstOrDefault(r => r.Staff == i) ?? c.Shortfall.SelectMany(g => g.Rows).FirstOrDefault(r => r.Staff == i);
        if (conflict is null || _window is null) return;
        WishConflictLink.Content = CellSheetLogic.WishConflictLinkText(DayText.Short(ui.StartDate, conflict.Day));
        WishConflictLink.Visibility = Visibility.Visible;
    }

    /// <summary>シフトの記号と色で決まるボタンの、中身を決める値。</summary>
    private static object ShiftButtonInputs(UiState ui, bool editable) => new object[] { ui.ShiftSymbols, ui.ShiftColorHex, ui.ShiftTextHex, editable };

    /// <summary>拡張希望の入力: 禁止するシフトの選択（複数）。<see cref="_extWishSel"/> に出し入れする。</summary>
    private void RenderExtWishShiftToggles(UiState ui, bool editable)
    {
        if (PanelCache.Refill(ExtWishShiftHost, ShiftButtonInputs(ui, editable), _extWishSel.Order()))
        {
            for (var start = 0; start < ui.ShiftSymbols.Count; start += 4)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                for (var k = start; k < Math.Min(start + 4, ui.ShiftSymbols.Count); k++)
                {
                    var sel = _extWishSel.Contains(k);
                    var (bg, fg) = ColorHex.ShiftRaw(ui, k);
                    var b = new Button
                    {
                        // 選んだ＝この日に入れないシフト: 色を薄くし記号に取り消し線（枠の色だけでは選んだかどうか見分けにくい、Android 3.727.110）
                        Content = StrikeIf(sel, new TextBlock
                        {
                            Text = (sel ? "× " : "") + ui.ShiftSymbols[k], FontWeight = sel ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal,
                            Foreground = sel ? (Brush)Application.Current.Resources["MagiOnBackgroundBrush"] : new SolidColorBrush(fg),
                        }),
                        Background = new SolidColorBrush(sel ? Windows.UI.Color.FromArgb(0x59, bg.R, bg.G, bg.B) : bg), MinWidth = 72, MinHeight = 52,
                        BorderThickness = new Thickness(sel ? 3 : 2),
                        BorderBrush = sel ? (Brush)Application.Current.Resources["MagiPrimaryBrush"] : BrushOf("MagiOutlineBrush"),
                        IsEnabled = editable,
                    };
                    var kk = k;
                    b.Click += (_, _) =>
                    {
                        if (!_extWishSel.Add(kk)) _extWishSel.Remove(kk);
                        RenderExtWishShiftToggles(_vm.Ui, editable);
                    };
                    row.Children.Add(b);
                }
                ExtWishShiftHost.Children.Add(row);
            }
        }
        var remain = CellSheetLogic.ExtWishRemainText(ui.ShiftSymbols, _extWishSel);
        ExtWishRemainTextBlock.Text = remain ?? "";
        ExtWishRemainTextBlock.Visibility = remain is null ? Visibility.Collapsed : Visibility.Visible;
        AddExtWishButton.Content = CellSheetLogic.ExtWishApplyButton(_wishSelectedDays.Count);
        AddExtWishButton.IsEnabled = editable && _extWishSel.Count > 0;
        var extDays = SelectedExtWishDays().Count;
        ClearExtWishDaysButton.Visibility = extDays > 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearExtWishDaysButton.Content = $"選択した日の拡張希望を消す（{extDays}日）";
        ClearExtWishDaysButton.IsEnabled = editable;
    }

    private void OnAddExtWishClick(object sender, RoutedEventArgs e)
    {
        var staffIdx = WishStaffCombo.SelectedIndex;
        if (staffIdx < 0 || _wishSelectedDays.Count == 0 || _extWishSel.Count == 0) return;
        // 成功したときだけ閉じる。失敗したときは選択を残して理由を出す（UI-01）。
        MarkConditionEdited();
        if (_vm.AddExtWishForDays(staffIdx, _wishSelectedDays.Select(d => d - 1).ToList(), _extWishSel.OrderBy(x => x).ToList()))
        {
            _wishSelectedDays.Clear();
            _extWishSel.Clear();
            ExtWishErrorText.Visibility = Visibility.Collapsed;
        }
        else
        {
            ExtWishErrorText.Text = CellSheetLogic.ExtWishFailedText(_vm.LastExtWishError ?? "");
            ExtWishErrorText.Visibility = Visibility.Visible;
        }
        RenderWishCalendar(_vm.Ui, true);
    }

    /// <summary>
    /// [2026-09-02, 配線] SetWishesForDays/ClearWishesForDays（フェーズ9で移植・テスト済み）はこれまで
    /// 呼び出し口が無かった——既存の希望登録は<see cref="OnSetWishClick"/>の1日ずつ(SetWish)のみで、
    /// Kotlin原本の WishMonthGrid＋WishApplyPanel（複数日をまとめて選び、まとめて反映/クリア）に
    /// 相当する導線が無かった。<see cref="WishStaffCombo"/> で選択中の職員の月間カレンダー
    /// （日曜始まり）を、中身が変わったときだけまるごと作り直し（<see cref="PanelCache.Refill"/>。
    /// フォーカスを保つ入力欄が無いセルのみのためマス単位の差分更新は不要）、押すと
    /// <see cref="_wishSelectedDays"/>（1始まりの日）へ出し入れする。1件以上選ぶと下の適用パネル
    /// （シフト選択＋「適用（N日）」/「選択した日を未設定に戻す」）を表示する。職員選択が変わったら
    /// （<see cref="_wishPick"/> で検知）選択日をリセットする（別人の選択を持ち越さない）。
    /// </summary>
    private void RenderWishCalendar(UiState ui, bool editable)
    {
        var staffIdx = WishStaffCombo.SelectedIndex;
        if (staffIdx != _wishPick.Index)
        {
            _wishPick = EditPick.PickAt(_wishPick, ui.StaffNames, EditPick.PeriodOf(ui.StartDate, ui.Days), staffIdx);
            _wishSelectedDays.Clear();
            _extWishSel.Clear();
        }

        if (!ui.Loaded || ui.Days <= 0)
        {
            PanelCache.Refill(WishCalendarHost);
            WishApplyPanel.Visibility = Visibility.Collapsed;
            return;
        }

        var dow0 = 0;
        if (DateOnly.TryParseExact(
                ui.StartDate, "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None,
                out var start))
        {
            dow0 = (int)start.DayOfWeek; // .NET の DayOfWeek は日曜=0
        }

        var days = ui.Days;
        var rowCount = (dow0 + days + 6) / 7;
        // このスタッフが既に持っている希望: 日(1始まり) -> シフト記号（未反映/反映の別はここでは問わない）。
        var marked = new Dictionary<int, string>();
        if (staffIdx >= 0)
        {
            foreach (var v in _vm.WishOverrides())
                if (v.I == staffIdx) marked[v.Day] = v.Kigou;
        }

        // このスタッフの拡張希望: 日(1始まり) -> 禁止シフトの記号（同じ職員の件は和集合）。
        var extMarked = new Dictionary<int, List<string>>();
        if (staffIdx >= 0)
        {
            foreach (var ew in _vm.ExtWishViews())
            {
                if (ew.I != staffIdx) continue;
                foreach (var dd in ew.Days)
                {
                    if (!extMarked.TryGetValue(dd, out var l)) extMarked[dd] = l = new List<string>();
                    foreach (var kg in ew.Kigou) if (!l.Contains(kg)) l.Add(kg);
                }
            }
        }

        if (PanelCache.Refill(WishCalendarHost, ui.StartDate, days, staffIdx, _wishSelectedDays.Order(), marked, extMarked, ShiftButtonInputs(ui, editable)))
        {
            for (var c = 0; c < 7; c++) WishCalendarHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var r = 0; r <= rowCount; r++) WishCalendarHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            string[] weekdayLabels = { "日", "月", "火", "水", "木", "金", "土" };
            for (var c = 0; c < 7; c++)
            {
                var color = c == 0 ? HighContrast.Ink(Colors.Firebrick) : c == 6 ? HighContrast.Ink(Colors.RoyalBlue) : ((SolidColorBrush)Application.Current.Resources["MagiOnBackgroundBrush"]).Color;
                var head = new TextBlock
                {
                    Text = weekdayLabels[c], FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(color), HorizontalAlignment = HorizontalAlignment.Center,
                    // 2px は7段階スケール(XS=4が最小)に無い意図的な微調整値のため据え置き（トークン化するとサイズが変わる）。
                    Padding = new Thickness(2),
                };
                Grid.SetRow(head, 0);
                Grid.SetColumn(head, c);
                WishCalendarHost.Children.Add(head);
            }

            for (var d = 1; d <= days; d++)
            {
                var col = (dow0 + d - 1) % 7;
                var row = 1 + (dow0 + d - 1) / 7;
                var selected = _wishSelectedDays.Contains(d);

                var content = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center };
                content.Children.Add(new TextBlock
                {
                    Text = selected ? $"{d} ✓" : d.ToString(), FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center,
                    FontWeight = selected ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal,
                });
                // 登録済みの希望はシフト色のチップで（Kotlin原本と同じ＝色＋記号の二重符号化）。
                if (marked.TryGetValue(d, out var kigou))
                {
                    // IReadOnlyList には IndexOf が無いので手で探す（LINQ 版は無い）。
                    var kk = -1;
                    for (var q = 0; q < ui.ShiftSymbols.Count; q++) if (ui.ShiftSymbols[q] == kigou) { kk = q; break; }
                    var (chipBg, chipFg) = ColorHex.ShiftRaw(ui, kk);
                    content.Children.Add(new Border
                    {
                        Background = new SolidColorBrush(chipBg), CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 1, 4, 1),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Child = new TextBlock { Text = kigou, FontSize = 14, Foreground = new SolidColorBrush(chipFg) },
                    });
                }

                if (extMarked.TryGetValue(d, out var ex))
                {
                    content.Children.Add(new TextBlock { Text = ex.Count <= 2 ? "×" + string.Join("", ex) : $"×{ex.Count}種", FontSize = 14, Opacity = 0.8, HorizontalAlignment = HorizontalAlignment.Center });
                }

                var cellButton = new Button
                {
                    Content = content,
                    Padding = new Thickness((double)Application.Current.Resources["MagiSpacingXS"]),
                    MinWidth = 0, MinHeight = 76, CornerRadius = (CornerRadius)Application.Current.Resources["MagiCornerXS"],
                    HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Top,
                    Background = BrushOf(selected ? "MagiSecondaryContainerBrush" : "MagiSurfaceLowBrush"),
                    BorderThickness = new Thickness(selected ? 2 : 1),
                    BorderBrush = BrushOf(selected ? "MagiPrimaryBrush" : "MagiOutlineVariantBrush"),
                    IsEnabled = editable && staffIdx >= 0,
                };
                var day = d;
                cellButton.Click += (_, _) =>
                {
                    if (_syncingFromModel) return;
                    if (!_wishSelectedDays.Add(day)) _wishSelectedDays.Remove(day);
                    _syncingFromModel = true;
                    try
                    {
                        RenderWishCalendar(_vm.Ui, editable);
                    }
                    finally
                    {
                        _syncingFromModel = false;
                    }
                    RefreshHeaderAndBar();
                };
                Grid.SetRow(cellButton, row);
                Grid.SetColumn(cellButton, col);
                WishCalendarHost.Children.Add(cellButton);
            }
        }

        var hasSelection = staffIdx >= 0 && _wishSelectedDays.Count > 0;
        WishApplyPanel.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
        WishApplyHint.Visibility = hasSelection ? Visibility.Collapsed : Visibility.Visible;
        if (!hasSelection) return;
        var sorted = _wishSelectedDays.OrderBy(x => x).ToList();
        var labels = sorted.Count <= 4 ? string.Join("、", sorted.Select(DayChipLabel))
            : string.Join("、", sorted.Take(3).Select(DayChipLabel)) + $"、ほか{sorted.Count - 3}日";
        WishApplySummaryText.Text = $"{sorted.Count}日選択中: {labels}";
        RenderWishShiftButtons(ui, staffIdx, editable);
        RenderExtWishShiftToggles(ui, editable);
    }

    /// <summary>[phase9 #14] 適用先シフトの大ボタン（Kotlin原本 <c>ShiftButtonGrid</c>）: 担当可能を主、担当外は「その他」の下に ⚠ つきで。</summary>
    private void RenderWishShiftButtons(UiState ui, int staffIdx, bool editable)
    {
        var allowed = new HashSet<int>(_vm.AllowedShiftsFor(staffIdx));
        var all = Enumerable.Range(0, ui.ShiftSymbols.Count).ToList();
        var primary = all.Where(allowed.Contains).ToList();
        var others = all.Where(k => !allowed.Contains(k)).ToList();
        if (_wishSelK < 0 || _wishSelK >= all.Count) _wishSelK = primary.Count > 0 ? primary[0] : 0;
        void Fill(StackPanel host, List<int> idxs, bool warn)
        {
            if (PanelCache.Refill(host, idxs, warn, _wishSelK, staffIdx, ShiftButtonInputs(ui, editable)))
            {
                for (var start = 0; start < idxs.Count; start += 4)
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                    foreach (var k in idxs.Skip(start).Take(4))
                    {
                        var sel = _wishSelK == k;
                        // 1 つ選んだら他を薄くする（枠と ✓ だけでは選んだシフトが見分けにくい、Android 3.727.110）
                        var dim = _wishSelK >= 0 && !sel;
                        var (bg, fg) = ColorHex.ShiftRaw(ui, k);
                        var b = new Button
                        {
                            Content = new TextBlock
                            {
                                Text = (sel ? "✓ " : "") + ui.ShiftSymbols[k] + (warn ? " ⚠" : ""), FontWeight = sel ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal,
                                Foreground = dim ? (Brush)Application.Current.Resources["MagiOnBackgroundBrush"] : new SolidColorBrush(fg),
                            },
                            Background = new SolidColorBrush(dim ? Windows.UI.Color.FromArgb(0x59, bg.R, bg.G, bg.B) : bg), MinWidth = 72, MinHeight = 52,
                            BorderThickness = new Thickness(sel ? 3 : 2),
                            BorderBrush = warn ? (Brush)Application.Current.Resources["MagiErrorBrush"] : sel ? (Brush)Application.Current.Resources["MagiPrimaryBrush"] : BrushOf("MagiOutlineBrush"),
                            IsEnabled = editable,
                        };
                        var kk = k;
                        b.Click += (_, _) => { _wishSelK = kk; RenderWishShiftButtons(_vm.Ui, staffIdx, editable); };
                        row.Children.Add(b);
                    }
                    host.Children.Add(row);
                }
            }
        }
        Fill(WishShiftButtonsHost, primary, warn: false);
        Fill(WishOtherButtonsHost, others, warn: true);
        WishOtherToggle.Visibility = others.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        WishOtherToggle.Content = _wishShowOther ? "その他を閉じる" : "その他（担当外シフト）";
        WishOtherButtonsHost.Visibility = _wishShowOther && others.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var outOfScope = !allowed.Contains(_wishSelK);
        WishShiftWarnText.Visibility = outOfScope ? Visibility.Visible : Visibility.Collapsed;
        if (outOfScope) WishShiftWarnText.Text = CellSheetLogic.WishOutOfScopeNote(ui.ShiftSymbols[_wishSelK], staffIdx < ui.StaffNames.Count ? ui.StaffNames[staffIdx] : "");
        ApplyWishesForDaysButton.Content = CellSheetLogic.WishApplyButton(_wishSelectedDays.Count, _wishSelK < ui.ShiftSymbols.Count ? ui.ShiftSymbols[_wishSelK] : "");
        ApplyWishesForDaysButton.IsEnabled = editable;
        ClearWishesForDaysButton.Content = $"選択した日の希望を消す（{_wishSelectedDays.Count}件）";
        ClearWishesForDaysButton.IsEnabled = editable;
    }

    private void OnWishOtherToggleClick(object sender, RoutedEventArgs e)
    {
        _wishShowOther = !_wishShowOther;
        var i = WishStaffCombo.SelectedIndex;
        if (i >= 0) RenderWishShiftButtons(_vm.Ui, i, _vm.Ui.Loaded && !_vm.Ui.Running);
    }

    private void OnCancelWishSelectionClick(object sender, RoutedEventArgs e)
    {
        _wishSelectedDays.Clear();
        var ui = _vm.Ui;
        RenderWishCalendar(ui, ui.Loaded && !ui.Running);
    }

    /// <summary>職員選択が変わったらカレンダーを作り直す（選択日リセット・「今持っている希望」チップの
    /// 更新）。<see cref="Render"/> は <c>_vm.Ui</c> の PropertyChanged でしか走らないため、ComboBoxの
    /// 選択変更そのものはここで拾う必要がある（<see cref="OnStaffSelectionChanged"/> と同じ理由）。</summary>
    private void OnWishStaffSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFromModel) return;
        _syncingFromModel = true;
        try
        {
            var ui = _vm.Ui;
            RenderWishCalendar(ui, ui.Loaded && !ui.Running);
        }
        finally
        {
            _syncingFromModel = false;
        }
    }

    private void OnApplyWishesForDaysClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var i = WishStaffCombo.SelectedIndex;
        var k = _wishSelK;
        if (i < 0) { WishHintText.Text = "対象の職員を選んでください。"; return; }
        if (k < 0 || k >= _vm.Ui.ShiftSymbols.Count) { WishHintText.Text = "シフトを選んでください。"; return; }
        if (_wishSelectedDays.Count == 0) { WishHintText.Text = "日を選んでください。"; return; }
        var days = _wishSelectedDays.Select(d => d - 1).ToList();
        MarkConditionEdited();
        _vm.SetWishesForDays(i, days, k);
        _wishSelectedDays.Clear();
        WishHintText.Text = "";
    }

    private async void OnClearWishesForDaysClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var ui = _vm.Ui;
        var i = WishStaffCombo.SelectedIndex;
        if (i < 0) { WishHintText.Text = "対象の職員を選んでください。"; return; }
        if (_wishSelectedDays.Count == 0) { WishHintText.Text = "日を選んでください。"; return; }
        var sorted = _wishSelectedDays.OrderBy(x => x).ToList();
        var days = sorted.Select(d => d - 1).ToList();
        // 消える希望が 1 件でもあれば確認してから（Kotlin の希望の一括操作と同じ問い）。無ければ VM が「消す希望はありませんでした」と言う。
        var clearCount = days.Count(j => ui.Wishes.ContainsKey($"{i},{j}"));
        if (clearCount > 0)
        {
            var who = i < ui.StaffNames.Count ? ui.StaffNames[i] : $"#{i}";
            var daysText = string.Join("・", days.Select(j => DayText.Short(ui.StartDate, j)));
            if (!await ConfirmAsync($"{clearCount}件の希望を消しますか？",
                    $"{who}・{days.Count}日（{daysText}）の希望を消します。割当には影響しません。元に戻すで復元できます。", "希望を消す", "消さない"))
                return;
            if (_syncingFromModel || WishStaffCombo.SelectedIndex != i) return;
        }
        MarkConditionEdited();
        _vm.ClearWishesForDays(i, days);
        _wishSelectedDays.Clear();
        WishHintText.Text = "";
    }

    private void OnSetWishClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var i = WishStaffCombo.SelectedIndex;
        var k = WishShiftCombo.SelectedIndex;
        if (i < 0) { WishHintText.Text = "対象の職員を選んでください。"; return; }
        if (k < 0) { WishHintText.Text = "シフトを選んでください。"; return; }
        if (!int.TryParse(WishDayBox.Text.Trim(), out var day1) || day1 < 1 || day1 > _vm.Ui.Days)
        {
            WishHintText.Text = $"日は 1〜{_vm.Ui.Days} で入れてください。";
            return;
        }
        MarkConditionEdited();
        _vm.SetWish(i, day1 - 1, k);
        WishHintText.Text = "";
    }

    /// <summary>
    /// [2026-09-02, 配線] ApplyWishes/WishOutOfScopeCount（フェーズ9で移植・テスト済み）はこれまで
    /// 呼び出し口が無かった——登録した希望を勤務表へ反映する手段が、1件ずつの手作業(SetCell)しか
    /// 存在しなかった。担当外(そのスタッフのグループで担当できない)希望が混じっている場合だけ
    /// 確認ダイアログで「含めて反映/除いて反映/キャンセル」を選ばせる（Kotlin原本の「希望で上書き」
    /// 相当・ConfirmAsync とは別の3択のため専用ダイアログ）。
    /// </summary>
    // [Android 3.727.115] グループ内の回数をそろえる（希望の反映と同じく押して上書き、元に戻せる）。
    private async void OnGroupEqualizeClick(object sender, RoutedEventArgs e)
    {
        // [Android 3.727.116] そろえるシフトを選ぶ（最初は全部）。
        var syms = _vm.Ui.ShiftSymbols;
        var boxes = syms.Select(s => new CheckBox { Content = s, IsChecked = true, MinWidth = 72 }).ToList();
        var wrap = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 96 };
        foreach (var b in boxes) wrap.Children.Add(b);
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = CellSheetLogic.GroupEqualizePickNote, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(wrap);
        // CP-SAT で、ほかの違反と一緒にそろえる。CP-SAT が使えない PC（ARM 版など）は入れ替えだけでそろえる。
        var resolves = MagiEngine.V6.CpsatBridge.Available;
        if (resolves) panel.Children.Add(new TextBlock { Text = CellSheetLogic.GroupEqualizeResolveNote, TextWrapping = TextWrapping.Wrap });
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = CellSheetLogic.GroupEqualizeButton, Content = panel,
            PrimaryButtonText = CellSheetLogic.GroupEqualizeConfirmText(syms.Count, syms.Count), CloseButtonText = "やめる", DefaultButton = ContentDialogButton.Primary,
        };
        void Refresh()
        {
            var n = boxes.Count(b => b.IsChecked == true);
            dialog.PrimaryButtonText = CellSheetLogic.GroupEqualizeConfirmText(n, syms.Count);
            dialog.IsPrimaryButtonEnabled = n > 0;
        }
        foreach (var b in boxes) { b.Checked += (_, _) => Refresh(); b.Unchecked += (_, _) => Refresh(); }
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var sel = Enumerable.Range(0, boxes.Count).Where(k => boxes[k].IsChecked == true).ToHashSet();
        IReadOnlySet<int>? picked = sel.Count < syms.Count ? sel : null;
        if (resolves) _vm.EqualizeAndResolve(picked);
        else await _vm.EqualizeGroupCounts(picked);
    }

    // [Android 3.727.203] 目安の回数に近づける（何を優先し、何を守り、何が増えうるかを確認してから押す）。
    private async void OnTargetCountClick(object sender, RoutedEventArgs e)
    {
        var panel = new StackPanel { Spacing = 8 };
        foreach (var line in new[] { CellSheetLogic.TargetCountNote, CellSheetLogic.TargetCountKeepNote, CellSheetLogic.TargetCountCostNote })
            panel.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap });
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = CellSheetLogic.TargetCountButton, Content = panel,
            PrimaryButtonText = CellSheetLogic.TargetCountConfirm, CloseButtonText = "やめる", DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) _vm.ApproachTargetCounts(f => AnalysisView.BreakdownLabels.GetValueOrDefault(f, f));
    }

    private async void OnApplyWishesClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var oos = _vm.WishOutOfScopeCount();
        if (oos > 0)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "担当外の希望を含めますか？",
                Content = new TextBlock
                {
                    Text = $"担当外の希望が {oos} 件あります。\n含めると担当外の勤務として入り、必須違反になります。「担当内だけ反映する」なら入れません。どちらも元に戻せます。",
                    TextWrapping = TextWrapping.Wrap,
                },
                PrimaryButtonText = "含めて反映する",
                SecondaryButtonText = "担当内だけ反映する",
                CloseButtonText = "反映しない",
                DefaultButton = ContentDialogButton.Secondary,
            };
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary) _vm.ApplyWishes(true);
            else if (result == ContentDialogResult.Secondary) _vm.ApplyWishes(false);
            return;
        }
        _vm.ApplyWishes(false);
    }

    private async void OnClearAllWishesClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var ok = await ConfirmAsync("希望シフトをすべて削除しますか？",
            "登録済みの希望シフトがすべて削除されます（勤務表自体は変わりません。「元に戻す」で戻せます）。");
        if (!ok) return;
        MarkConditionEdited();
        _vm.ClearAllWishes();
    }

    // ===== 日別の必要人数（例外, 月次条件） =====

    /// <summary>[phase9 #13] 必要人数カレンダー（Kotlin原本 <c>NeedMonthGrid</c>）。<see cref="RenderWishCalendar"/> と同じ作り。
    /// 各日は「必要人数の範囲」（—＝未設定／n／a–b）を出し、個別設定の日は太字＋●。複数日選択→下の適用パネル。</summary>
    private void RenderNeedCalendar(UiState ui, bool editable)
    {
        _needPick = SyncPick(NeedCalShiftCombo, ui.ShiftSymbols, ref _needCalShiftItems, _needPick, EditPick.PeriodOf(ui.StartDate, ui.Days), _needSelectedDays);
        var k = NeedCalShiftCombo.SelectedIndex;
        if (!ui.Loaded || ui.Days <= 0)
        {
            PanelCache.Refill(NeedCalendarHost);
            NeedApplyPanel.Visibility = Visibility.Collapsed;
            return;
        }
        var dow0 = 0;
        if (DateOnly.TryParseExact(ui.StartDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var start))
        {
            dow0 = (int)start.DayOfWeek;
        }
        var days = ui.Days;
        var rowCount = (dow0 + days + 6) / 7;
        var individual = new HashSet<int>();
        if (k >= 0) foreach (var v in _vm.NeedDayOverrides()) if (v.K == k) individual.Add(v.J);
        var ranges = Enumerable.Range(0, days).Select(j => k >= 0 ? _vm.NeedCellLimits(k, j) : null).ToList();
        if (PanelCache.Refill(NeedCalendarHost, ui.StartDate, days, k, editable, _needSelectedDays.Order(), individual.Order(), ranges))
        {
            for (var c = 0; c < 7; c++) NeedCalendarHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var r = 0; r <= rowCount; r++) NeedCalendarHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            string[] weekdayLabels = { "日", "月", "火", "水", "木", "金", "土" };
            for (var c = 0; c < 7; c++)
            {
                var head = new TextBlock
                {
                    Text = weekdayLabels[c], FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = c == 0 ? new SolidColorBrush(HighContrast.Ink(Colors.Firebrick)) : c == 6 ? new SolidColorBrush(HighContrast.Ink(Colors.RoyalBlue)) : BrushOf("MagiOnBackgroundBrush"),
                    HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(2),
                };
                Grid.SetRow(head, 0); Grid.SetColumn(head, c);
                NeedCalendarHost.Children.Add(head);
            }
            for (var d = 1; d <= days; d++)
            {
                var col = (dow0 + d - 1) % 7;
                var row = 1 + (dow0 + d - 1) / 7;
                var selected = _needSelectedDays.Contains(d);
                var range = ranges[d - 1];
                var isIndividual = range is not null && individual.Contains(d - 1);
                var rangeLabel = range is null ? "—" : range.Value.Lo == range.Value.Hi ? range.Value.Lo.ToString() : $"{range.Value.Lo}–{range.Value.Hi}";
                var content = new StackPanel { Spacing = 0, HorizontalAlignment = HorizontalAlignment.Center };
                content.Children.Add(new TextBlock
                {
                    Text = selected ? $"{d} ✓" : isIndividual ? $"{d} ●" : d.ToString(), FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center,
                    FontWeight = selected ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal,
                });
                content.Children.Add(new TextBlock
                {
                    Text = rangeLabel, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center,
                    Foreground = (Brush)Application.Current.Resources[range is null ? "MagiOnSurfaceVariantBrush" : "MagiOnBackgroundBrush"],   // 未設定の「—」も読める色（Android 3.727.162）
                    FontWeight = isIndividual ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal,
                });
                var cellButton = new Button
                {
                    Content = content, Padding = new Thickness((double)Application.Current.Resources["MagiSpacingXS"]),
                    MinWidth = 0, MinHeight = 64, CornerRadius = (CornerRadius)Application.Current.Resources["MagiCornerXS"],
                    HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    Background = BrushOf(selected ? "MagiSecondaryContainerBrush" : "MagiSurfaceLowBrush"),
                    BorderThickness = new Thickness(selected ? 2 : 1), BorderBrush = BrushOf(selected ? "MagiPrimaryBrush" : "MagiOutlineVariantBrush"),
                    IsEnabled = editable && k >= 0,
                };
                var day = d;
                cellButton.Click += (_, _) =>
                {
                    if (_syncingFromModel) return;
                    if (!_needSelectedDays.Add(day)) _needSelectedDays.Remove(day);
                    _syncingFromModel = true;
                    try { RenderNeedCalendar(_vm.Ui, editable); }
                    finally { _syncingFromModel = false; }
                    RefreshHeaderAndBar();
                };
                Grid.SetRow(cellButton, row); Grid.SetColumn(cellButton, col);
                NeedCalendarHost.Children.Add(cellButton);
            }
        }
        // [3.707.0 3a-7] このシフトの例外の件数。
        NeedCalStatusText.Text = $"例外 {_vm.NeedDayOverrides().Count(o => o.K == k)}件";
        var hasSelection = k >= 0 && _needSelectedDays.Count > 0;
        NeedApplyPanel.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
        NeedApplyHint.Visibility = hasSelection ? Visibility.Collapsed : Visibility.Visible;
        if (!hasSelection) return;
        var sorted = _needSelectedDays.OrderBy(x => x).ToList();
        var labels = sorted.Count <= 4 ? string.Join("、", sorted.Select(DayChipLabel))
            : string.Join("、", sorted.Take(3).Select(DayChipLabel)) + $"、ほか{sorted.Count - 3}日";
        NeedApplySummaryText.Text = $"{sorted.Count}日選択中: {labels}";
        UpdateNeedApplyButtons(editable);
    }

    /// <summary>「M/D(曜)」（Kotlin原本 <c>dayChipLabel</c>）。開始日が読めなければ「N日」。</summary>
    private string DayChipLabel(int day1)
    {
        if (!DateOnly.TryParseExact(_vm.Ui.StartDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var start)) return $"{day1}日";
        var d = start.AddDays(day1 - 1);
        string[] wk = { "日", "月", "火", "水", "木", "金", "土" };
        return $"{d.Month}/{d.Day}({wk[(int)d.DayOfWeek]})";
    }

    private void UpdateNeedApplyButtons(bool editable)
    {
        var p1 = NeedApplyP1Box.Text.Trim();
        var p2 = NeedApplyP2Box.Text.Trim();
        var invalid = V6SanityPort.RangeOrderConflict(p1, p2) is not null;
        NeedApplyHintText.Text = "上限人数は最低人数以上にしてください。";
        NeedApplyHintText.Visibility = invalid ? Visibility.Visible : Visibility.Collapsed;
        ApplyNeedForDaysButton.Content = CellSheetLogic.NeedApplyButton(_needSelectedDays.Count);
        // 2パターン目を使わない月は上限人数が効かない＝上限だけでは適用しない。
        var use2 = _vm.Ui.Use2;
        NeedApplyP2Box.Header = MagiViewModel.NeedUpperLabel(use2);
        ApplyNeedForDaysButton.IsEnabled = editable && !invalid && (p1.Length > 0 || (use2 && p2.Length > 0));
        ClearNeedForDaysButton.IsEnabled = editable;
    }

    private void OnNeedCalShiftSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFromModel) return;
        Render();
    }

    private void OnNeedApplyTextChanged(object sender, TextChangedEventArgs e)
    {
        if (NeedApplyPanel.Visibility == Visibility.Visible) UpdateNeedApplyButtons(_vm.Ui.Loaded && !_vm.Ui.Running);
    }

    private void OnApplyNeedForDaysClick(object sender, RoutedEventArgs e)
    {
        var k = NeedCalShiftCombo.SelectedIndex;
        if (k < 0 || _needSelectedDays.Count == 0) return;
        MarkConditionEdited();
        _vm.SetNeedDaysForDays(k, _needSelectedDays.Select(d => d - 1).OrderBy(x => x).ToList(), NeedApplyP1Box.Text.Trim(), NeedApplyP2Box.Text.Trim());
        _needSelectedDays.Clear();
        Render();
    }

    private void OnClearNeedForDaysClick(object sender, RoutedEventArgs e)
    {
        var k = NeedCalShiftCombo.SelectedIndex;
        if (k < 0 || _needSelectedDays.Count == 0) return;
        MarkConditionEdited();
        _vm.ClearNeedDaysForDays(k, _needSelectedDays.Select(d => d - 1).OrderBy(x => x).ToList());
        _needSelectedDays.Clear();
        Render();
    }

    private void OnCancelNeedSelectionClick(object sender, RoutedEventArgs e)
    {
        _needSelectedDays.Clear();
        Render();
    }

    private void RenderNeedDay(UiState ui, bool editable)
    {
        RenderNeedCalendar(ui, editable);
        SyncItems(NeedDayShiftCombo, ui.ShiftSymbols, ref _needDayShiftItems);
        SetNeedDayButton.IsEnabled = editable;
        NeedDayP2Box.PlaceholderText = MagiViewModel.NeedUpperLabel(ui.Use2, shortLabel: true);

        var rows = _vm.NeedDayOverrides();
        // [3.707.0 3a-8] 例外が無ければ一覧の見出しを出さない（件数は見出しカードと必要人数の欄にある）。
        NeedDayListTitle.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (!PanelCache.Refill(NeedDayListHost, rows.Take(MaxOverrideRows), rows.Count, ui.StartDate, ui.Use2, editable)) return;
        foreach (var v in rows.Take(MaxOverrideRows))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new TextBlock
            {
                Text = $"{v.Kigou} {DayText.Full(ui.StartDate, v.J)} → 最低{DashIfBlank(v.P1)}/{MagiViewModel.NeedUpperLabel(ui.Use2, shortLabel: true)}{DashIfBlank(v.P2)}",
                FontSize = 14, VerticalAlignment = VerticalAlignment.Center,
            });
            var remove = new Button { Content = "削除", FontSize = 14, IsEnabled = editable };
            var k = v.K; var j = v.J;
            remove.Click += (_, _) => { MarkConditionEdited(); _vm.RemoveNeedDay(k, j); };
            row.Children.Add(remove);
            NeedDayListHost.Children.Add(row);
        }
        if (rows.Count > MaxOverrideRows)
        {
            NeedDayListHost.Children.Add(new TextBlock { Text = $"ほか {rows.Count - MaxOverrideRows}件", FontSize = 14, Opacity = 0.8 });
        }
    }

    private static string DashIfBlank(string s) => string.IsNullOrWhiteSpace(s) ? "-" : s;

    private void OnSetNeedDayClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var k = NeedDayShiftCombo.SelectedIndex;
        if (k < 0) { NeedDayHintText.Text = "シフトを選んでください。"; return; }
        if (!int.TryParse(NeedDayDayBox.Text.Trim(), out var day1) || day1 < 1 || day1 > _vm.Ui.Days)
        {
            NeedDayHintText.Text = $"日は 1〜{_vm.Ui.Days} で入れてください。";
            return;
        }
        MarkConditionEdited();
        _vm.SetNeedDay(k, day1 - 1, NeedDayP1Box.Text.Trim(), NeedDayP2Box.Text.Trim());
        NeedDayHintText.Text = "";
    }

    // ===== 確認ダイアログ（削除の共通入口） =====

    /// <summary>削除前の確認。Kotlin原本は削除前に確認ダイアログ（影響件数つき）を出す——
    /// この移植ではこれまで押す前の警告文＋Undoで代用していたが、ここで本来の確認ダイアログへ揃える。</summary>
    private MonthMovePlan? _monthPromptShown;

    /// <summary>[3.643.0] 対象の月を移す前の確認（Kotlin <c>MonthMoveConfirmDialog</c>）。VM が <c>MonthMovePrompt</c> を立てたら 1 回だけ出す。</summary>
    private async void MaybeShowMonthMovePrompt(UiState ui)
    {
        var p = ui.MonthMovePrompt;
        if (p is null || ReferenceEquals(p, _monthPromptShown)) return;
        _monthPromptShown = p;
        var body = new StackPanel { Spacing = 8 };
        foreach (var line in p.Lines()) body.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap });
        if (p.KeepNote() is { } keep) body.Children.Add(new TextBlock { Text = keep, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Application.Current.Resources["MagiErrorBrush"] });
        body.Children.Add(new TextBlock { Text = "前の月の希望を新しい月に持ち越さないときは「希望を消して移る」を選びます。", TextWrapping = TextWrapping.Wrap, Opacity = 0.8 });
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = $"{p.Year}年 {p.Month}月 に移りますか？", Content = body,
            PrimaryButtonText = "希望を残して移る", SecondaryButtonText = "希望を消して移る", CloseButtonText = "移らない",
            DefaultButton = ContentDialogButton.Primary,
        };
        var r = await dialog.ShowAsync();
        _monthPromptShown = null;
        if (!ReferenceEquals(_vm.Ui.MonthMovePrompt, p)) return;
        switch (r)
        {
            case ContentDialogResult.Primary: _vm.ConfirmMonthMove(clearWishes: false); break;
            case ContentDialogResult.Secondary: _vm.ConfirmMonthMove(clearWishes: true); break;
            default: _vm.CancelMonthMove(); break;
        }
    }

    private Task<bool> ConfirmAsync(string title, string message, string primary = "削除する", string close = "削除しない")
        => ConfirmDialog.ShowAsync(XamlRoot, title, new[] { message }, primary, close);

    // ===== 職員管理 =====

    private void RenderStaff(UiState ui, bool editable)
    {
        var names = ui.StaffNames;
        var symbols = ui.StaffGroupSymbols;

        var staffPlan = ui.Loaded ? CellSheetLogic.EditHeaderPlanOf(1, HeaderCountsNow(), false, ui.HasResult && (ui.RanBeforeEdit || (_window?.CondEdited ?? false)), ui.Running) : null;
        StaffListTitle.Text = CellSheetLogic.StaffListHeading(names.Count);
        // [3.720.0 S-1] 主「職員を追加する」は塗り。下部の再作成が主の間は外枠（INV-09）。
        if (staffPlan?.Primary == EditHeaderPrimary.AddStaff) AddStaffButton.Style = (Style)Application.Current.Resources["MagiFilledButtonStyle"];
        else AddStaffButton.ClearValue(StyleProperty);

        var staffRows = names.Select((n, i) => i < symbols.Count && symbols[i].Length > 0 ? $"{i + 1}. {n}（{symbols[i]}）" : $"{i + 1}. {n}").ToList();
        SyncReorderList(_staffListItems, staffRows);
        StaffListView.CanDragItems = editable;
        AddStaffBulkButton.IsEnabled = editable;

        // 職員セレクタ。中身が変わったときだけ作り直して、選択中の行を保つ。
        var staffItems = names
            .Select((n, i) => (i < symbols.Count && symbols[i].Length > 0) ? $"{n}（{symbols[i]}）" : n)
            .ToList();
        if (!_staffItems.SequenceEqual(staffItems))
        {
            _staffItems = staffItems;
            var keep = StaffCombo.SelectedIndex;
            StaffCombo.ItemsSource = staffItems;
            StaffCombo.SelectedIndex = keep >= 0 && keep < staffItems.Count
                ? keep
                : (staffItems.Count > 0 ? 0 : -1);
            _syncedStaffIndex = -1; // 並びが変わった＝入力欄を取り込み直す
        }
        MarkInList(StaffListView, StaffCombo.SelectedIndex);

        var groupItems = _vm.GroupLabels();
        if (!_groupItems.SequenceEqual(groupItems))
        {
            _groupItems = groupItems;
            var keep = GroupCombo.SelectedIndex;
            GroupCombo.ItemsSource = groupItems.ToList();
            GroupCombo.SelectedIndex = keep >= 0 && keep < groupItems.Count
                ? keep
                : (groupItems.Count > 0 ? 0 : -1);
        }

        // スキル区分選択肢。先頭は「(なし)」= SkillIdx -1（年間マスターのスキル区分CRUDと共有）。
        var skillItemsBefore = _staffSkillItems;
        SyncItems(StaffSkillCombo, SkillComboItems(), ref _staffSkillItems);
        if (!ReferenceEquals(skillItemsBefore, _staffSkillItems)) _syncedStaffIndex = -1; // 区分の増減で番号がずれる＝取り込み直す

        SyncStaffFields();

        var hasStaff = StaffCombo.SelectedIndex >= 0;
        var hasGroup = GroupCombo.SelectedIndex >= 0;
        AddStaffButton.IsEnabled = editable && hasGroup;
        EditStaffButton.IsEnabled = editable && hasStaff && hasGroup;
        RemoveStaffButton.IsEnabled = editable && hasStaff;
        StaffHintText.Text = editable
            ? "削除すると、その人の勤務・希望・個人の回数も消えます（「元に戻す」で戻せます）。"
            : (ui.Loaded ? "勤務表づくりの実行中は職員を変更できません。終わるか「やめる」を押してから、もう一度お試しください。" : "");

        RenderStaffRange(editable);
        RenderStaffShiftMatrix(ui, editable);
    }

    /// <summary>
    /// [2026-09-02, 配線] SetStaffRange/RemoveStaffRange（個人別の回数=下限/上限、フェーズ9で移植・
    /// テスト済み）はこれまで呼び出し口が無かった——今月タブの「回数の固定で止まった手」は
    /// この値を読むが、そもそも値を設定する手段がここまで無かった（RelaxStaffRangePinの±1調整は
    /// 既存値の微調整のみで、新規設定はできない）。対象職員は上の「対象の職員」(StaffCombo)を共有し、
    /// 一覧は StaffCountRules（個人別レンジ+適切回数(apt)の実効目標を統合したビュー）から
    /// HasRange=true（個人別上下限が設定されている）行だけを列挙する。
    /// </summary>
    private void RenderStaffRange(bool editable)
    {
        SyncItems(StaffRangeShiftCombo, _vm.Ui.ShiftSymbols, ref _staffRangeShiftItems);
        SetStaffRangeButton.IsEnabled = editable && StaffCombo.SelectedIndex >= 0;

        var rows = _vm.StaffCountRules().Where(v => v.HasRange).ToList();
        if (!PanelCache.Refill(StaffRangeListHost, rows.Take(MaxOverrideRows), rows.Count, editable)) return;
        foreach (var v in rows.Take(MaxOverrideRows))
        {
            var target = v.AptEff >= 0 ? $"・目標{v.AptEff}" : "";
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new TextBlock
            {
                Text = $"{v.StaffName} {v.Kigou}: 下限{DashIfBlank(v.Lo)}〜上限{DashIfBlank(v.Hi)}{target}",
                FontSize = 14, VerticalAlignment = VerticalAlignment.Center,
            });
            var remove = new Button { Content = "削除", FontSize = 14, IsEnabled = editable };
            var i = v.I;
            var k = v.K;
            remove.Click += (_, _) => _vm.RemoveStaffRange(i, k);
            row.Children.Add(remove);
            StaffRangeListHost.Children.Add(row);
        }
        if (rows.Count > MaxOverrideRows)
        {
            StaffRangeListHost.Children.Add(new TextBlock { Text = $"ほか {rows.Count - MaxOverrideRows}件", FontSize = 14, Opacity = 0.8 });
        }
    }

    private void OnSetStaffRangeClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var i = StaffCombo.SelectedIndex;
        var k = StaffRangeShiftCombo.SelectedIndex;
        if (i < 0) { StaffRangeHintText.Text = "対象の職員を選んでください（上の「対象の職員」）。"; return; }
        if (k < 0) { StaffRangeHintText.Text = "シフトを選んでください。"; return; }
        _vm.SetStaffRange(i, k, StaffRangeLoBox.Text.Trim(), StaffRangeHiBox.Text.Trim());
        StaffRangeHintText.Text = "";
    }

    /// <summary>
    /// [2026-09-02, 配線] GroupRangeSummary/SetGroupRange/ClearGroupRange（フェーズ9で移植・
    /// テスト済み）はこれまで呼び出し口が無かった。個人別(<see cref="RenderStaffRange"/>)は
    /// 1人ずつしか設定できないのに対し、こちらはグループ全員へ一括で下限/上限を書く
    /// （既に個人別で設定済みの職員はスキップ・保持）＋下限=上限のときは同じシフトの適切回数(apt)も
    /// 同時に設定する——Kotlin原本コメントの言う「Excelのws1 C→ws5展開を1操作で再現」。
    /// </summary>
    private void RenderGroupRange(bool editable)
    {
        SyncItems(GroupRangeGroupCombo, _vm.GroupLabels(), ref _groupRangeGroupItems);
        SyncItems(GroupRangeShiftCombo, _vm.Ui.ShiftSymbols, ref _groupRangeShiftItems);
        SetGroupRangeButton.IsEnabled = editable && GroupRangeGroupCombo.SelectedIndex >= 0;

        var rows = _vm.GroupRangeSummary();
        if (!PanelCache.Refill(GroupRangeListHost, rows.Take(MaxOverrideRows), rows.Count, editable)) return;
        var shownGroup = -1;
        foreach (var v in rows.Take(MaxOverrideRows))
        {
            if (v.G != shownGroup)
            {
                shownGroup = v.G;
                var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
                head.Children.Add(new TextBlock { Text = $"適用中：{v.GroupName}", FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
                var all = new Button { Content = "すべて解除する", FontSize = 14, IsEnabled = editable, Foreground = BrushOf("MagiErrorBrush") };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(all, $"{v.GroupName}の上下限をすべて解除する");
                all.Click += (_, _) => _vm.ClearGroupRangeSection(v.G);
                head.Children.Add(all);
                GroupRangeListHost.Children.Add(head);
            }
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new TextBlock
            {
                Text = $"{v.Kigou}: 下限{DashIfBlank(v.Lo)}〜上限{DashIfBlank(v.Hi)}（{v.Shared}/{v.Members}名が共有）",
                FontSize = 14, VerticalAlignment = VerticalAlignment.Center,
            });
            var clear = new Button { Content = "解除", FontSize = 14, IsEnabled = editable };
            var g = v.G; var k = v.K; var lo = v.Lo; var hi = v.Hi;
            clear.Click += (_, _) => _vm.ClearGroupRange(g, k, lo, hi);
            row.Children.Add(clear);
            GroupRangeListHost.Children.Add(row);
        }
        if (rows.Count > MaxOverrideRows)
        {
            GroupRangeListHost.Children.Add(new TextBlock { Text = $"ほか {rows.Count - MaxOverrideRows}件", FontSize = 14, Opacity = 0.8 });
        }
    }

    private void OnSetGroupRangeClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var g = GroupRangeGroupCombo.SelectedIndex;
        var k = GroupRangeShiftCombo.SelectedIndex;
        if (g < 0) { GroupRangeHintText.Text = "対象のグループを選んでください。"; return; }
        if (k < 0) { GroupRangeHintText.Text = "シフトを選んでください。"; return; }
        if (GroupRangeLoBox.Text.Trim().Length == 0 && GroupRangeHiBox.Text.Trim().Length == 0)
        {
            // [3.506.0 同期] 両方空欄＝グループ全員ぶんの個人上下限を解除（解除対象が無ければ案内のみ）。
            var n = _vm.GroupRangeMemberCount(g, k);
            if (n == 0) { GroupRangeHintText.Text = "下限・上限のどちらかは入れてください（解除する個人上下限もありません）。"; return; }
            _vm.ClearGroupRangeAll(g, k);
            GroupRangeHintText.Text = "";
            return;
        }
        _vm.SetGroupRange(g, k, GroupRangeLoBox.Text.Trim(), GroupRangeHiBox.Text.Trim());
        GroupRangeHintText.Text = "";
    }

    /// <summary>
    /// [2026-09-02, 配線] AddReviewMemo/RemoveReviewMemo（フェーズ9で移植・テスト済み、セッション内のみ・
    /// state非保存の軽量メモ）はこれまで呼び出し口が無かった。追加口は2つ:
    /// ①ここの手動追加欄 ②勤務表タブのセル編集フライアウト（違反セルのみ「見直し候補にする」項目、
    /// <see cref="ScheduleView.ShowCellEditor"/> 参照）。年間マスターに置くのは Kotlin原本と同じ理由
    /// （「見直し候補」＝土台の設定を見直すべき箇所という位置づけ）。
    /// </summary>
    private bool _constraintHelpOpen;

    /// <summary>
    /// [phase9 #17] 制約10族の「ⓘ 詳しい説明」（Kotlin原本 <c>ConstraintHelpExpander</c>、3.409.14）。既定で閉じる。
    /// 本文は <see cref="ConstraintHelp"/>（族キーとの過不足はテストが固定）。
    /// </summary>
    private void RenderConstraintHelp(IReadOnlyList<MagiViewModel.ConstraintFamilyView> families)
    {
        ConstraintHelpToggle.Content = _constraintHelpOpen ? "ⓘ 詳しい説明 ▾" : "ⓘ 詳しい説明（それぞれの条件の意味） ▸";
        ConstraintHelpHost.Visibility = _constraintHelpOpen ? Visibility.Visible : Visibility.Collapsed;
        if (!_constraintHelpOpen || !PanelCache.Refill(ConstraintHelpHost, families.Select(f => (f.Key, f.Title)))) return;
        foreach (var f in families)
        {
            if (!ConstraintHelp.Bodies.TryGetValue(f.Key, out var body)) continue;
            var block = new StackPanel { Spacing = 2 };
            block.Children.Add(new TextBlock { Text = f.Title, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            block.Children.Add(new TextBlock { Text = body, FontSize = 14, Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
            ConstraintHelpHost.Children.Add(block);
        }
        ConstraintHelpHost.Children.Add(new TextBlock { Text = ConstraintHelp.Footer, FontSize = 14, Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
    }

    private void OnConstraintHelpToggleClick(object sender, RoutedEventArgs e)
    {
        _constraintHelpOpen = !_constraintHelpOpen;
        Render();
    }

    /// <summary>
    /// [phase9 #16] 「この体制で回るか」（Kotlin原本 <c>StaffingRealityCard</c>）。年間マスターの先頭、見直し候補メモの直後。
    /// 「15人いるから大丈夫」ではなくシフトごとの担当可能人数で見る。数値は VM（<see cref="MagiViewModel.StaffingReality"/>）が
    /// チェッカーと同じ実効需要から出す。read-only。
    /// </summary>
    private void RenderStaffingReality(UiState ui)
    {
        var rows = ui.Loaded ? _vm.StaffingReality() : System.Array.Empty<MagiViewModel.StaffingRealityRow>();
        StaffingRealityPanel.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!PanelCache.Refill(StaffingRealityHost, rows)) return;
        foreach (var r in rows)
        {
            var slack = r.Q - r.MaxNeed;
            var (mark, brushKey) = slack < 0 ? ("⚠", "MagiErrorBrush")
                : slack == 0 ? ("！", "MagiOnWarnContainerBrush")
                : ("✓", "MagiTertiaryBrush");
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new TextBlock
            {
                Text = mark, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Width = 16,
                Foreground = (Brush)Application.Current.Resources[brushKey],
            });
            row.Children.Add(new TextBlock { Text = r.Kigou, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Width = 44 });
            row.Children.Add(new TextBlock
            {
                Text = CellSheetLogic.StaffingRowText(r.Q, r.MaxNeed),
                FontSize = 14, Opacity = 0.8, TextWrapping = TextWrapping.Wrap,
            });
            StaffingRealityHost.Children.Add(row);
        }
    }

    /// <summary>[3.720.0 3c-1・3c-2] 年間マスターの見出しカード（Kotlin <c>ScopeHeaderCard</c>）。</summary>
    private void RenderMasterHeader(UiState ui)
    {
        MasterHeaderSubtitle.Text = CellSheetLogic.EditScopeMasterNote;
        if (!ui.Loaded) { PanelCache.Refill(MasterHeaderPoints); MasterHeaderNotice.Visibility = Visibility.Collapsed; return; }
        var plan = CellSheetLogic.EditHeaderPlanOf(2, HeaderCountsNow(), false, ui.HasResult && (ui.RanBeforeEdit || (_window?.CondEdited ?? false)), ui.Running);
        if (PanelCache.Refill(MasterHeaderPoints, plan.Points)) foreach (var p in plan.Points) MasterHeaderPoints.Children.Add(new TextBlock { Text = "・" + p, TextWrapping = TextWrapping.Wrap });
        MasterHeaderNotice.Text = plan.Notice ?? "";
        MasterHeaderNotice.Visibility = plan.Notice is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private bool _reviewMemoInputOpen;

    private void OnShowReviewMemoInputClick(object sender, RoutedEventArgs e)
    {
        _reviewMemoInputOpen = true;
        RenderReviewMemos(_vm.Ui);
    }

    private void RenderReviewMemos(UiState ui)
    {
        var memos = ui.ReviewMemos;
        var expanded = memos.Count > 0 || _reviewMemoInputOpen;
        ReviewMemoTitle.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        ReviewMemoNote.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        ReviewMemoInputRow.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        ShowReviewMemoInputButton.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        if (!PanelCache.Refill(ReviewMemoListHost, memos)) return;
        for (var idx = 0; idx < memos.Count; idx++)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new TextBlock
            {
                Text = memos[idx], FontSize = 14, TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center, MaxWidth = 380,
            });
            var remove = new Button { Content = "済みにする", FontSize = 14 };
            var i = idx;
            remove.Click += (_, _) => _vm.RemoveReviewMemo(i);
            row.Children.Add(remove);
            ReviewMemoListHost.Children.Add(row);
        }
    }

    private void OnAddReviewMemoClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var text = ReviewMemoBox.Text.Trim();
        if (text.Length == 0) return;
        _vm.AddReviewMemo(text);
        ReviewMemoBox.Text = "";
    }

    /// <summary>選択中の職員の名前・所属・スキル区分を入力欄へ取り込む（選択が変わったときだけ）。</summary>
    private void SyncStaffFields()
    {
        var i = StaffCombo.SelectedIndex;
        if (i < 0 || i == _syncedStaffIndex) return;
        _syncedStaffIndex = i;
        var ui = _vm.Ui;
        StaffNameBox.Text = i < ui.StaffNames.Count ? ui.StaffNames[i] : "";
        // 所属グループの index は UiState に無い（記号しか持たない）ので ws1 のスナップショットから引く。
        var ws1 = _vm.Ws1();
        if (ws1 is not null && i < ws1.Staff.Count)
        {
            var g = ws1.Staff[i].GroupIdx;
            if (g >= 0 && g < _groupItems.Count) GroupCombo.SelectedIndex = g;
        }
        // スキル区分は常にこの職員の値へ（-1・範囲外は「(なし)」）。前の職員の選択を残さない。
        var skillCombo = _vm.StaffSkillComboIndex(i);
        _syncedSkillComboIndex = skillCombo < _staffSkillItems.Count ? skillCombo : -1;
        StaffSkillCombo.SelectedIndex = _syncedSkillComboIndex;
    }

    /// <summary>「(なし)」＋スキル区分一覧。index=0が「(なし)」(SkillIdx=-1)、index=g+1がSkillIdx=g。
    /// 職員管理(スキル割当)・年間マスター(スキル区分CRUD)双方の元データを共有する唯一の並び。</summary>
    private IReadOnlyList<string> SkillComboItems() =>
        new[] { "(なし)" }.Concat(_vm.SkillGroups().Select(g => $"{g.Name}（{g.Kigou}）")).ToList();

    /// <summary>左の一覧の選択を、右の入力欄の対象に合わせる。</summary>
    private static void MarkInList(ListView list, int index)
    {
        if (index < list.Items.Count && list.SelectedIndex != index) list.SelectedIndex = index;
    }

    /// <summary>左の一覧で押した行を、右の入力欄の対象にする。並び替えの途中で選択が外れたとき（-1）は動かさない。</summary>
    private void PickFromList(ListView list, ComboBox target)
    {
        if (!_syncingFromModel && list.SelectedIndex >= 0 && list.SelectedIndex < target.Items.Count) target.SelectedIndex = list.SelectedIndex;
    }

    private void OnStaffListSelectionChanged(object sender, SelectionChangedEventArgs e) { if (_staffDragFromIndex < 0) PickFromList(StaffListView, StaffCombo); }
    private void OnShiftListSelectionChanged(object sender, SelectionChangedEventArgs e) { if (_shiftDragFromIndex < 0) PickFromList(ShiftListView, MasterShiftCombo); }
    private void OnGroupListSelectionChanged(object sender, SelectionChangedEventArgs e) { if (_groupDragFromIndex < 0) PickFromList(GroupListView, MasterGroupCombo); }

    private void OnStaffSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFromModel) return;
        _syncingFromModel = true;
        try
        {
            SyncStaffFields();
            MarkInList(StaffListView, StaffCombo.SelectedIndex);
        }
        finally
        {
            _syncingFromModel = false;
        }
    }

    private void OnAddStaffClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var name = StaffNameBox.Text.Trim();
        var g = GroupCombo.SelectedIndex;
        if (name.Length == 0) { StaffHintText.Text = "名前を入れてください。"; return; }
        if (g < 0) { StaffHintText.Text = "所属グループを選んでください。"; return; }
        // スキル区分は書かない（Android addStaff と同じく Staff の既定値のまま）。コンボは選択中の職員の値を映しているだけ。
        _vm.Ws1AddStaff(name, g);
        // 追加後は末尾に増えるだけで選択 index は変わらない＝入力欄の取り込みを促す。
        _syncedStaffIndex = -1;
    }

    private void OnEditStaffClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var i = StaffCombo.SelectedIndex;
        var name = StaffNameBox.Text.Trim();
        var g = GroupCombo.SelectedIndex;
        if (i < 0) { StaffHintText.Text = "対象の職員を選んでください。"; return; }
        if (name.Length == 0) { StaffHintText.Text = "名前を入れてください。"; return; }
        if (g < 0) { StaffHintText.Text = "所属グループを選んでください。"; return; }
        // Ws1EditStaff は名前と所属をまとめて書く（Kotlin原本と同じ単位）＝ボタンも「改名・所属変更」。
        // スキル区分は独立API。コンボを動かしたときだけ続けて書く。
        var skillCombo = StaffSkillCombo.SelectedIndex;
        _vm.Ws1EditStaff(i, name, g);
        _vm.SetStaffSkillFromCombo(i, _syncedSkillComboIndex, skillCombo);
        _syncedStaffIndex = -1;
    }

    private async void OnRemoveStaffClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var i = StaffCombo.SelectedIndex;
        if (i < 0) { StaffHintText.Text = "対象の職員を選んでください。"; return; }
        var name = i < _vm.Ui.StaffNames.Count ? _vm.Ui.StaffNames[i] : "";
        var wishN = _vm.Ui.Wishes.Keys.Count(key => key.StartsWith($"{i},", StringComparison.Ordinal));
        var ok = await ConfirmAsync("職員を削除しますか？",
            $"{name}さんを職員から削除します。\n{name}さんの勤務の行と希望" + (wishN > 0 ? $" {wishN}件" : "") + "・個人の回数も消えます（「元に戻す」で戻せます）。");
        if (!ok) return;
        _vm.Ws1RemoveStaff(i);
        _syncedStaffIndex = -1;
    }

    // ===== 年間マスター =====

    private void RenderMaster(UiState ui, bool editable)
    {
        RenderMasterHeader(ui);
        RenderReviewMemos(ui);
        RenderStaffingReality(ui);

        // [2026-09-02, 配線] Ws1ResizeDays（フェーズ9で移植・テスト済み）はこれまで呼び出し口が無かった。
        // 期間の日数は「対象月を選ぶ」(SetMonth/ShiftMonth/SetNextMonth＝常に暦通りの月)でしか変えられず、
        // 15日等の任意の日数（暦月と一致しない期間）を直接指定する手段が無かった。Kotlin原本(Ws1Card)の
        // PERIOD節と同じく日数入力＋「変更」ボタンを ARSENAL(シフト)節の前に置く。入力中は上書きしない
        // （群×シフトの適切回数欄と同じ理由・SyncMasterShiftFields系のフォーカスガードと同型）。
        if (MasterDaysBox.FocusState == FocusState.Unfocused)
        {
            MasterDaysBox.Text = ui.Loaded && ui.Days > 0 ? ui.Days.ToString() : "";
        }
        EditMasterDaysButton.IsEnabled = editable;
        MasterDaysHintText.Text = editable
            ? ""
            : (ui.Loaded ? "勤務表づくりの実行中は期間を変更できません。終わるか「やめる」を押してから、もう一度お試しください。" : "");

        SyncReorderList(_shiftListItems, ui.ShiftSymbols);

        Use2Toggle.IsOn = ui.Use2;
        Use2Toggle.IsEnabled = editable;
        ResetAptButton.IsEnabled = editable;

        var shifts = _vm.Ws1()?.Shifts;
        var shiftItems = shifts?.Select(s => s.Kigou.Length > 0 && s.Kigou != s.Name ? $"{s.Name}·{s.Kigou}" : s.Name).ToList()
            ?? new List<string>();
        SyncItems(MasterShiftCombo, shiftItems, ref _masterShiftItems);
        MarkInList(ShiftListView, MasterShiftCombo.SelectedIndex);
        SyncMasterShiftFields();
        var hasShift = MasterShiftCombo.SelectedIndex >= 0;
        AddMasterShiftButton.IsEnabled = editable;
        AddShiftsBulkButton.IsEnabled = editable;
        EditMasterShiftButton.IsEnabled = editable && hasShift;
        RemoveMasterShiftButton.IsEnabled = editable && hasShift;
        MasterShiftRestToggle.IsEnabled = editable;
        if (editable && hasShift)
        {
            var refs = _vm.Ws1ShiftRefCount(MasterShiftCombo.SelectedIndex);
            MasterShiftHintText.Text = refs > 0
                ? $"削除すると、該当マスは「休」（無ければ先頭シフト）へ置き換わります。このシフトを使うルールが{refs}件あります。"
                : "削除すると、該当マスは「休」（無ければ先頭シフト）へ置き換わります。";
        }
        else
        {
            MasterShiftHintText.Text = editable ? "" : (ui.Loaded ? "勤務表づくりの実行中はシフトを変更できません。終わるか「やめる」を押してから、もう一度お試しください。" : "");
        }

        var groups = _vm.GroupLabels();
        SyncReorderList(_groupListItems, groups);

        SyncItems(MasterGroupCombo, groups, ref _masterGroupItems);
        MarkInList(GroupListView, MasterGroupCombo.SelectedIndex);
        SyncMasterGroupFields();
        var hasGroup = MasterGroupCombo.SelectedIndex >= 0;
        AddMasterGroupButton.IsEnabled = editable;
        EditMasterGroupButton.IsEnabled = editable && hasGroup;
        RemoveMasterGroupButton.IsEnabled = editable && hasGroup && _vm.Ws1CanRemoveGroup(MasterGroupCombo.SelectedIndex);
        // [2026-09-02, 配線] GroupKigouList（フェーズ9で移植・テスト済み）はこれまで呼び出し口が
        // 無かった。追加/改名で記号が衝突すると SymbolTaken が事後にエラーで断るため、既存の記号を
        // 先に見せて衝突を未然に避けられるようにする。
        MasterGroupHintText.Text = editable
            ? "削除すると、所属者は先頭グループへ移動します（担当できるシフトが変わります）。" +
              $" 使用中の記号: {string.Join("・", _vm.GroupKigouList())}"
            : (ui.Loaded ? "勤務表づくりの実行中はグループを変更できません。終わるか「やめる」を押してから、もう一度お試しください。" : "");

        RenderGroupRange(editable);

        // ルールの件数は族ごとに出す（GetSetupCounts().Constraints はスキル群の2族を含まない合計のため、
        // 表示は ConstraintFamilies/SkillConstraintFamilies の実 Rows 数を正とする）。
        var families = _vm.ConstraintFamilies().Concat(_vm.SkillConstraintFamilies()).ToList();
        SyncConstraintFamilyItems(families);
        RenderConstraintHelp(families);
        RenderConstraintList(families);

        SyncConstraintFields();
        var hasConstraintFamily = ConstraintFamilyCombo.SelectedIndex >= 0;
        var hasConstraintRow = ConstraintRowCombo.SelectedIndex >= 0;
        AddConstraintButton.IsEnabled = editable && hasConstraintFamily;
        UpdateConstraintButton.IsEnabled = editable && hasConstraintFamily && hasConstraintRow;
        RemoveConstraintButton.IsEnabled = editable && hasConstraintFamily && hasConstraintRow;
        MarkConstraintRow();
        if (!editable)
            ConstraintHintText.Text = ui.Loaded ? "勤務表づくりの実行中はルールを変更できません。終わるか「やめる」を押してから、もう一度お試しください。" : "";
    }

    /// <summary>
    /// [制約(ルール)10族の追加/変更/削除] 種類ごとの入力欄構成。<c>FieldLabels</c> の並びは
    /// <see cref="MagiViewModel.ConstraintRowValues"/>/<see cref="MagiViewModel.UpdateConstraint"/> の
    /// 値順と一致させる（cons3系は最大5・可変長=空欄で打ち切り、それ以外は固定長）。
    /// <c>Add*</c> 系メソッドへの引数の並びだけ cons42/cons42s で異なる
    /// （<see cref="TryAddConstraint"/> 参照・<c>MagiViewModel.Editing.cs</c> の
    /// <see cref="MagiViewModel.ConstraintRowValues"/> のKDocに理由あり）。
    /// <paramref name="ShiftFieldIndexes"/>=この族で「シフト記号」を入れる欄の index（0始まり）。
    /// 該当欄は<see cref="SyncConstraintFields"/>が既存シフトから選べる編集可能ComboBoxへ切り替える
    /// （Kotlin原本 ConstraintEditor.kt の Picker("シフト", shifts, sk) 相当・
    /// <see cref="MagiViewModel.ShiftKigouList"/> 配線）。未指定の欄は従来どおりTextBoxのまま。
    /// </summary>
    private sealed record ConstraintFamilyMeta(string Key, string[] FieldLabels, int[]? ShiftFieldIndexes = null)
    {
        public bool IsShiftField(int i) => ShiftFieldIndexes is not null && System.Array.IndexOf(ShiftFieldIndexes, i) >= 0;
    }

    private static readonly ConstraintFamilyMeta[] ConstraintFamilyMetas =
    {
        new("cons1", new[] { "窓の日数", "シフト記号", "最低回数" }, new[] { 1 }),
        new("consGap", new[] { "シフト記号", "次まで何日以上空ける" }, new[] { 0 }),
        new("cons2", new[] { "シフト記号", "合計回数" }, new[] { 0 }),
        new("cons3", new[] { "1日目", "2日目", "3日目", "4日目", "5日目" }),
        new("cons3n", new[] { "1日目", "2日目", "3日目", "4日目", "5日目" }),
        new("cons3m", new[] { "1日目", "2日目", "3日目", "4日目", "5日目" }),
        new("cons3mn", new[] { "1日目", "2日目", "3日目", "4日目", "5日目" }),
        new("cons3w", new[] { "希望のシフト", "前日に禁止するシフト" }, new[] { 0, 1 }),
        new("cons41", new[] { "グループ記号", "シフト記号", "下限", "上限" }, new[] { 1 }),
        new("cons42", new[] { "グループ1記号", "シフト1記号", "グループ2記号", "シフト2記号" }, new[] { 1, 3 }),
        new("consFreeDay", new[] { "グループ記号", "このシフト以外（・区切り）", "期間（毎週・第3週・14-20）", "日数(以上)" }),
        new("consAllHands", new[] { "グループ記号", "出勤に数えないシフト（・区切り）", "期間（毎週・第3週・14-20）", "全員がそろう日数(以上)" }),
        new("cons41s", new[] { "スキルグループ記号", "シフト記号", "下限", "上限" }, new[] { 1 }),
        new("cons42s", new[] { "スキルグループ1記号", "シフト1記号", "スキルグループ2記号", "シフト2記号" }, new[] { 1, 3 }),
    };

    private string? ConstraintFamilyKey() => (ConstraintFamilyCombo.SelectedItem as ComboBoxItem)?.Tag as string;

    private IReadOnlyList<string> _constraintFamilyKeys = System.Array.Empty<string>();

    /// <summary>種類の選択肢は VM の見出し（Title）から作る＝一覧・違反チップと同じ語で、英字符号を出さない（3.693.0）。Tag は Key。選択は Key で保つ。</summary>
    private void SyncConstraintFamilyItems(IReadOnlyList<MagiViewModel.ConstraintFamilyView> families)
    {
        var keys = families.Select(f => f.Key).ToList();
        if (_constraintFamilyKeys.SequenceEqual(keys)) return;
        var keep = ConstraintFamilyKey();
        _constraintFamilyKeys = keys;
        ConstraintFamilyCombo.Items.Clear();
        foreach (var f in families) ConstraintFamilyCombo.Items.Add(new ComboBoxItem { Content = f.Title, Tag = f.Key });
        ConstraintFamilyCombo.SelectedIndex = keep is null ? -1 : keys.IndexOf(keep);
    }

    private IReadOnlyList<string> RowLabelsFor(string key)
    {
        var f = _vm.ConstraintFamilies().Concat(_vm.SkillConstraintFamilies()).FirstOrDefault(x => x.Key == key);
        if (f is null) return System.Array.Empty<string>();
        return f.Rows.Select((r, i) => $"{i + 1}: {r}").ToList();
    }

    private TextBox[] ConstraintFieldBoxes() =>
        new[] { ConstraintField1Box, ConstraintField2Box, ConstraintField3Box, ConstraintField4Box, ConstraintField5Box };

    private ComboBox[] ConstraintFieldShiftCombos() => new[]
    {
        ConstraintField1ShiftCombo, ConstraintField2ShiftCombo, ConstraintField3ShiftCombo,
        ConstraintField4ShiftCombo, ConstraintField5ShiftCombo,
    };

    /// <summary>シフト記号欄5枠(<see cref="ConstraintFieldShiftCombos"/>)は中身が全て同じ
    /// <c>_vm.ShiftKigouList()</c> のため、<see cref="SyncItems"/>(単一キャッシュ=単一コンボ前提)は使わず
    /// ここで一括同期する（表示中でない枠も含めて更新——種類切替の直後でも即座に正しい選択肢を持つ）。</summary>
    private void SyncConstraintShiftCombos()
    {
        var items = _vm.ShiftKigouList();
        if (_constraintShiftItems.SequenceEqual(items)) return;
        _constraintShiftItems = items;
        var list = items.ToList();
        foreach (var combo in ConstraintFieldShiftCombos()) combo.ItemsSource = list;
    }

    /// <summary>種類の選択・行一覧・入力欄の表示/ラベルを同期する。種類が変わったときだけ行選択と
    /// 入力欄を強制的に空へ戻す（<see cref="_syncedConstraintFamilyKey"/> 参照）。シフト記号欄
    /// （<see cref="ConstraintFamilyMeta.IsShiftField"/>）はTextBoxでなくComboBoxを表示する。</summary>
    private void SyncConstraintFields()
    {
        var key = ConstraintFamilyKey();
        var meta = key is null ? null : ConstraintFamilyMetas.FirstOrDefault(m => m.Key == key);
        var familyChanged = key != _syncedConstraintFamilyKey;
        _syncedConstraintFamilyKey = key;

        SyncConstraintShiftCombos();

        var boxes = ConstraintFieldBoxes();
        var combos = ConstraintFieldShiftCombos();
        var labels = new[] { ConstraintField1Label, ConstraintField2Label, ConstraintField3Label, ConstraintField4Label, ConstraintField5Label };
        for (var i = 0; i < boxes.Length; i++)
        {
            var show = meta is not null && i < meta.FieldLabels.Length;
            var isShift = show && meta!.IsShiftField(i);
            boxes[i].Visibility = show && !isShift ? Visibility.Visible : Visibility.Collapsed;
            combos[i].Visibility = isShift ? Visibility.Visible : Visibility.Collapsed;
            labels[i].Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) labels[i].Text = meta!.FieldLabels[i];
            if (familyChanged)
            {
                boxes[i].Text = "";
                combos[i].Text = "";
            }
        }

        var rows = key is null ? System.Array.Empty<string>() : RowLabelsFor(key);
        if (familyChanged)
        {
            // [SyncItemsのキャッシュ差分検知に頼らない理由] 種類切替の直前直後で行ラベルがたまたま
            //   一致すると(通常起きないが)差分無しと誤判定され、前の種類の行一覧が残ってしまう。
            //   種類が変わったときは常に明示的に作り直す。
            _syncedConstraintRowIndex = -1;
            _constraintRowItems = rows;
            ConstraintRowCombo.ItemsSource = rows.ToList();
            ConstraintRowCombo.SelectedIndex = -1;
        }
        else
        {
            SyncItems(ConstraintRowCombo, rows, ref _constraintRowItems);
        }
    }

    private readonly List<(Button Button, string Key, int Row)> _constraintRowButtons = new();

    /// <summary>登録済みのルールを種類ごとに 1 件ずつ並べる。押すと右の欄に入り、そのまま変更・削除できる。</summary>
    private void RenderConstraintList(IReadOnlyList<MagiViewModel.ConstraintFamilyView> families)
    {
        if (!PanelCache.Refill(ConstraintListHost, families.Select(f => (f.Key, f.Title, string.Join("\n", f.Rows))))) return;
        _constraintRowButtons.Clear();
        foreach (var f in families.Where(f => f.Rows.Count > 0))
        {
            ConstraintListHost.Children.Add(new TextBlock { Text = $"{f.Title}: {f.Rows.Count}件", FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 2) });
            var longest = f.Rows.Max(r => r.Length);
            var columns = longest <= 16 ? 3 : longest <= 24 ? 2 : 1;
            var grid = new Grid { ColumnSpacing = 8, RowSpacing = 6 };
            for (var c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var r = 0; r < f.Rows.Count; r++)
            {
                if (r % columns == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var (key, row) = (f.Key, r);
                var b = new Button
                {
                    Content = new TextBlock { Text = f.Rows[r], FontSize = 14, TextWrapping = TextWrapping.Wrap },
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, $"{f.Title} {r + 1}件目 {f.Rows[r]}");
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(b, $"Rule_{key}_{row}");
                b.Click += (_, _) => OpenConstraintRow(key, row);
                Grid.SetColumn(b, r % columns); Grid.SetRow(b, r / columns);
                grid.Children.Add(b);
                _constraintRowButtons.Add((b, key, row));
            }
            ConstraintListHost.Children.Add(grid);
        }
        var empty = families.Where(f => f.Rows.Count == 0).Select(f => f.Title.Split('（')[0]).ToList();
        ConstraintListHost.Children.Add(new TextBlock { Text = $"合計 {families.Sum(f => f.Rows.Count)}件", FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 0) });
        if (empty.Count > 0)
            ConstraintListHost.Children.Add(new TextBlock { Text = $"まだ入れていない種類: {string.Join("・", empty)}", FontSize = 14, TextWrapping = TextWrapping.Wrap, Opacity = 0.8 });
    }

    private void OpenConstraintRow(string key, int row)
    {
        var family = _constraintFamilyKeys.ToList().IndexOf(key);
        if (family < 0) return;
        ConstraintFamilyCombo.SelectedIndex = family;
        if (row >= ConstraintRowCombo.Items.Count) return;
        _syncedConstraintRowIndex = -1;   // 同じ行をもう一度押したら、書きかけを登録済みの内容に戻す
        if (ConstraintRowCombo.SelectedIndex == row) OnConstraintRowSelectionChanged(ConstraintRowCombo, null!);
        else ConstraintRowCombo.SelectedIndex = row;
        ConstraintHintText.Text = "";
        Render();
        ConstraintFamilyCombo.StartBringIntoView();   // 幅が狭いと入力欄は一覧の下にある
    }

    /// <summary>右の欄に入っている行を一覧で示す。</summary>
    private void MarkConstraintRow()
    {
        var key = ConstraintFamilyKey();
        foreach (var (b, k, r) in _constraintRowButtons)
        {
            var on = k == key && r == ConstraintRowCombo.SelectedIndex;
            b.BorderThickness = new Thickness(2);
            b.BorderBrush = on ? BrushOf("MagiPrimaryBrush") : new SolidColorBrush(Colors.Transparent);
        }
    }

    private void OnConstraintFamilyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFromModel) return;
        _syncingFromModel = true;
        try
        {
            SyncConstraintFields();
            ConstraintHintText.Text = "";
        }
        finally
        {
            _syncingFromModel = false;
        }
    }

    private void OnConstraintRowSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFromModel) return;
        var idx = ConstraintRowCombo.SelectedIndex;
        if (idx < 0 || idx == _syncedConstraintRowIndex) return;
        _syncedConstraintRowIndex = idx;
        var key = ConstraintFamilyKey();
        var meta = key is null ? null : ConstraintFamilyMetas.FirstOrDefault(m => m.Key == key);
        var values = key is null ? null : _vm.ConstraintRowValues(key, idx);
        if (values is null || meta is null) return;
        var boxes = ConstraintFieldBoxes();
        var combos = ConstraintFieldShiftCombos();
        for (var i = 0; i < boxes.Length; i++)
        {
            var v = i < values.Count ? values[i] : "";
            if (meta.IsShiftField(i)) combos[i].Text = v; else boxes[i].Text = v;
        }
    }

    /// <summary>シフト記号欄(<see cref="ConstraintFamilyMeta.IsShiftField"/>)はComboBox.Text から、
    /// それ以外はTextBox.Text から集める（<see cref="SyncConstraintFields"/>で表示している側が実データ）。</summary>
    private IReadOnlyList<string> CollectConstraintFieldValues(ConstraintFamilyMeta meta)
    {
        var boxes = ConstraintFieldBoxes();
        var combos = ConstraintFieldShiftCombos();
        var result = new List<string>();
        for (var i = 0; i < meta.FieldLabels.Length; i++)
            result.Add((meta.IsShiftField(i) ? combos[i].Text : boxes[i].Text).Trim());
        return result;
    }

    /// <summary>[追加専用のフィールド並び替え] <c>AddCons42</c>/<c>AddCons42s</c> の引数順(g1,g2,s1,s2)は、
    /// 編集の値順(<see cref="MagiViewModel.ConstraintRowValues"/>=g1,s1,g2,s2、群と対応シフトを並べて
    /// 見せるUI都合)と異なるため、ここでだけ明示的に並べ替える。それ以外の族は両者が一致するため
    /// 並べ替え不要（<see cref="ConstraintFamilyMetas"/> クラスKDoc参照）。</summary>
    private bool TryAddConstraint(string key, IReadOnlyList<string> v, out string error)
    {
        error = "";
        string G(int i) => i < v.Count ? v[i] : "";
        // [レビュー指摘] 数値欄の非数・下限>上限・存在しない記号は登録できたように見えて最適化に効かない。VM の検証を先に通す。
        var invalid = _vm.ConstraintInputError(key, v);
        if (invalid is not null) { error = invalid; return false; }
        switch (key)
        {
            case "cons1":
                if (G(0).Length == 0 || G(1).Length == 0 || G(2).Length == 0) { error = "すべての項目を入れてください。"; return false; }
                _vm.AddCons1(G(0), G(1), G(2));
                return true;
            case "cons2":
                if (G(0).Length == 0 || G(1).Length == 0) { error = "すべての項目を入れてください。"; return false; }
                _vm.AddCons2(G(0), G(1));
                return true;
            case "cons3": case "cons3n": case "cons3m": case "cons3mn":
                if (v.All(x => x.Length == 0)) { error = "少なくとも1日目を入れてください。"; return false; }
                _vm.AddCons3(key, v);
                return true;
            case "consGap":
                _vm.AddConsGap(G(0), G(1));
                return true;
            case "consFreeDay":
                _vm.AddConsFreeDay(G(0), G(1).Split('・'), G(2), G(3));
                return true;
            case "consAllHands":
                _vm.AddConsAllHands(G(0), G(1).Split('・'), G(2), G(3));
                return true;
            case "cons3w":
                _vm.AddCons3w(G(0), G(1));
                return true;
            case "cons41":
                if (G(0).Length == 0 || G(1).Length == 0) { error = "グループ記号とシフト記号を入れてください。"; return false; }
                _vm.AddCons41(G(0), G(1), G(2), G(3));
                return true;
            case "cons41s":
                if (G(0).Length == 0 || G(1).Length == 0) { error = "スキルグループ記号とシフト記号を入れてください。"; return false; }
                _vm.AddCons41s(G(0), G(1), G(2), G(3));
                return true;
            case "cons42":
                if (G(0).Length == 0 || G(1).Length == 0 || G(2).Length == 0 || G(3).Length == 0) { error = "すべての項目を入れてください。"; return false; }
                _vm.AddCons42(G(0), G(2), G(1), G(3)); // 入力欄=[群1,シフト1,群2,シフト2] -> AddCons42(g1,g2,s1,s2)
                return true;
            case "cons42s":
                if (G(0).Length == 0 || G(1).Length == 0 || G(2).Length == 0 || G(3).Length == 0) { error = "すべての項目を入れてください。"; return false; }
                _vm.AddCons42s(G(0), G(2), G(1), G(3));
                return true;
            default:
                error = "種類を選んでください。";
                return false;
        }
    }

    private void OnAddConstraintClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var key = ConstraintFamilyKey();
        var meta = key is null ? null : ConstraintFamilyMetas.FirstOrDefault(m => m.Key == key);
        if (key is null || meta is null) { ConstraintHintText.Text = "種類を選んでください。"; return; }
        var values = CollectConstraintFieldValues(meta);
        if (!TryAddConstraint(key, values, out var error)) { ConstraintHintText.Text = error; return; }
        ConstraintHintText.Text = _vm.SeqSingleNote(key, values) ?? "";
        _syncedConstraintRowIndex = -1;
    }

    private void OnUpdateConstraintClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var key = ConstraintFamilyKey();
        var meta = key is null ? null : ConstraintFamilyMetas.FirstOrDefault(m => m.Key == key);
        var idx = ConstraintRowCombo.SelectedIndex;
        if (key is null || meta is null) { ConstraintHintText.Text = "種類を選んでください。"; return; }
        if (idx < 0) { ConstraintHintText.Text = "変更する行を選んでください。"; return; }
        var values = CollectConstraintFieldValues(meta);
        if (values.All(x => x.Length == 0)) { ConstraintHintText.Text = "内容を入れてください。"; return; }
        if (_vm.ConstraintInputError(key, values, idx) is { } invalid) { ConstraintHintText.Text = invalid; return; }
        _vm.UpdateConstraint(key, idx, values);
        ConstraintHintText.Text = _vm.SeqSingleNote(key, values) ?? "";
        _syncedConstraintRowIndex = -1;
    }

    private void OnRemoveConstraintClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var key = ConstraintFamilyKey();
        var idx = ConstraintRowCombo.SelectedIndex;
        if (key is null) { ConstraintHintText.Text = "種類を選んでください。"; return; }
        if (idx < 0) { ConstraintHintText.Text = "削除する行を選んでください。"; return; }
        _vm.RemoveConstraint(key, idx);
        ConstraintHintText.Text = "";
        _syncedConstraintRowIndex = -1;
    }

    /// <summary>選択中のグループの名前・記号を入力欄へ取り込む（選択が変わったときだけ、職員管理と同じ理由）。</summary>
    private void SyncMasterGroupFields()
    {
        var g = MasterGroupCombo.SelectedIndex;
        if (g < 0 || g == _syncedMasterGroupIndex) return;
        _syncedMasterGroupIndex = g;
        var groups = _vm.Ws1()?.Groups;
        if (groups is not null && g < groups.Count)
        {
            MasterGroupNameBox.Text = groups[g].Name;
            MasterGroupKigouBox.Text = groups[g].Kigou;
        }
    }

    private void OnMasterGroupSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFromModel) return;
        _syncingFromModel = true;
        try
        {
            SyncMasterGroupFields();
            MarkInList(GroupListView, MasterGroupCombo.SelectedIndex);
        }
        finally
        {
            _syncingFromModel = false;
        }
    }

    private void OnAddMasterGroupClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var name = MasterGroupNameBox.Text.Trim();
        var kigou = MasterGroupKigouBox.Text.Trim();
        if (name.Length == 0 || kigou.Length == 0) { MasterGroupHintText.Text = "名前と記号を入れてください。"; return; }
        _vm.Ws1AddGroup(name, kigou);
        _syncedMasterGroupIndex = -1;
    }

    private void OnEditMasterGroupClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var g = MasterGroupCombo.SelectedIndex;
        var name = MasterGroupNameBox.Text.Trim();
        var kigou = MasterGroupKigouBox.Text.Trim();
        if (g < 0) { MasterGroupHintText.Text = "対象のグループを選んでください。"; return; }
        if (name.Length == 0 || kigou.Length == 0) { MasterGroupHintText.Text = "名前と記号を入れてください。"; return; }
        _vm.Ws1EditGroup(g, name, kigou);
        _syncedMasterGroupIndex = -1;
    }

    private async void OnRemoveMasterGroupClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var g = MasterGroupCombo.SelectedIndex;
        if (g < 0) { MasterGroupHintText.Text = "対象のグループを選んでください。"; return; }
        if (!_vm.Ws1CanRemoveGroup(g)) { MasterGroupHintText.Text = "グループは最低1つ必要なため削除できません。先に別のグループを追加すると削除できます。"; return; }
        var members = _vm.Ws1GroupMemberCount(g);
        var refs = _vm.Ws1GroupRefCount(g) + _vm.Ws1SkillGroupRefCount(g);
        var name = g < _masterGroupItems.Count ? _masterGroupItems[g] : "";
        var msg = $"「{name}」を削除します。" +
            (members > 0 ? $" 所属{members}名は先頭グループへ移動し、担当できるシフトが変わります。" : "") +
            (refs > 0 ? $" このグループを使うルールが{refs}件あります。" : "") +
            "（元に戻すで取り消せます）";
        var ok = await ConfirmAsync("グループを削除しますか？", msg);
        if (!ok) return;
        _vm.Ws1RemoveGroup(g);
        _syncedMasterGroupIndex = -1;
    }

    /// <summary>選択中のシフトの名前・記号・最低/上限人数を入力欄へ取り込む（選択が変わったときだけ）。</summary>
    private void SyncMasterShiftFields()
    {
        var k = MasterShiftCombo.SelectedIndex;
        if (k < 0 || k == _syncedMasterShiftIndex) return;
        _syncedMasterShiftIndex = k;
        var shifts = _vm.Ws1()?.Shifts;
        if (shifts is not null && k < shifts.Count)
        {
            MasterShiftNameBox.Text = shifts[k].Name;
            MasterShiftKigouBox.Text = shifts[k].Kigou;
            MasterShiftNeed1Box.Text = shifts[k].Need1;
            MasterShiftNeed2Box.Text = shifts[k].Need2;
            MasterShiftRestToggle.IsOn = shifts[k].Role == MagiEngine.Model.ShiftRole.Rest;
        }
    }

    // 別のシフトを選んだとき、未保存の入力は黙って消さない（Android の破棄確認と同じ扱い）。
    // 「入力を続ける」を選んだら、選択を元のシフトへ戻す。
    private async void OnMasterShiftSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFromModel) return;
        var k = MasterShiftCombo.SelectedIndex;
        if (k >= 0 && _syncedMasterShiftIndex >= 0 && k != _syncedMasterShiftIndex && MasterShiftFormDirty())
        {
            var discard = await ConfirmAsync("入力を破棄しますか？", "入力中の内容は保存されません。", "破棄する", "入力を続ける");
            if (!discard)
            {
                _syncingFromModel = true;
                try { MasterShiftCombo.SelectedIndex = _syncedMasterShiftIndex; MarkInList(ShiftListView, _syncedMasterShiftIndex); }
                finally { _syncingFromModel = false; }
                return;
            }
        }
        _syncingFromModel = true;
        try
        {
            SyncMasterShiftFields();
            MarkInList(ShiftListView, MasterShiftCombo.SelectedIndex);
        }
        finally
        {
            _syncingFromModel = false;
        }
    }

    /// <summary>フォームの値が、いま表示中のシフトの保存値と違うか（未保存の入力があるか）。</summary>
    private bool MasterShiftFormDirty()
    {
        var shifts = _vm.Ws1()?.Shifts;
        if (shifts is null || _syncedMasterShiftIndex < 0 || _syncedMasterShiftIndex >= shifts.Count) return false;
        var s = shifts[_syncedMasterShiftIndex];
        return MasterShiftNameBox.Text != s.Name
            || MasterShiftKigouBox.Text != s.Kigou
            || MasterShiftNeed1Box.Text != s.Need1
            || MasterShiftNeed2Box.Text != s.Need2
            || MasterShiftRestToggle.IsOn != (s.Role == MagiEngine.Model.ShiftRole.Rest);
    }

    private void OnAddMasterShiftClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var name = MasterShiftNameBox.Text.Trim();
        var kigou = MasterShiftKigouBox.Text.Trim();
        if (name.Length == 0 || kigou.Length == 0) { MasterShiftHintText.Text = "名前と記号を入れてください。"; return; }
        _vm.Ws1AddShift(name, kigou, MasterShiftNeed1Box.Text.Trim(), MasterShiftNeed2Box.Text.Trim(), MasterShiftRestToggle.IsOn);
        _syncedMasterShiftIndex = -1;
    }

    private void OnEditMasterShiftClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var k = MasterShiftCombo.SelectedIndex;
        var name = MasterShiftNameBox.Text.Trim();
        var kigou = MasterShiftKigouBox.Text.Trim();
        if (k < 0) { MasterShiftHintText.Text = "対象のシフトを選んでください。"; return; }
        if (name.Length == 0 || kigou.Length == 0) { MasterShiftHintText.Text = "名前と記号を入れてください。"; return; }
        // [backlog#24] 休の識別は記号でなく MasterShiftRestToggle（単一選択、Ws1Ops.ApplyRestRoleが担保）。
        _vm.Ws1EditShift(k, name, kigou, MasterShiftNeed1Box.Text.Trim(), MasterShiftNeed2Box.Text.Trim(), MasterShiftRestToggle.IsOn);
        _syncedMasterShiftIndex = -1;
    }

    private void OnRemoveMasterShiftClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var k = MasterShiftCombo.SelectedIndex;
        if (k < 0) { MasterShiftHintText.Text = "対象のシフトを選んでください。"; return; }
        // [Kotlin原本の挙動をそのまま保存] 削除は「休」（無ければ先頭シフト）への吸収で大量破壊的では
        //   ないため、職員/グループのような確認ダイアログは課さない（クラスKDoc参照）。
        _vm.Ws1RemoveShift(k);
        _syncedMasterShiftIndex = -1;
    }

    private async void OnEditMasterDaysClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        if (!int.TryParse(MasterDaysBox.Text.Trim(), out var n) || n < 1 || n > 31)
        {
            MasterDaysHintText.Text = "日数は 1〜31 で入れてください。";
            return;
        }
        // 縮めると後ろの日の希望・日別の必要人数が消える＝確認を挟む（Android と同じ）。
        var cur = _vm.Ui.Days;
        if (n < cur)
        {
            var cut = DayText.Range(_vm.Ui.StartDate, n, cur - 1);
            var wishN = _vm.Ui.Wishes.Keys.Count(key => { var c = key.IndexOf(','); return c > 0 && int.TryParse(key[(c + 1)..], out var d) && d >= n; });
            if (!await ConfirmAsync("期間を縮めますか？",
                    $"{cur}日 → {n}日にします。\n{cut} の勤務表の割り当て・希望" + (wishN > 0 ? $" {wishN}件" : "") + "・日別の必要人数は削除されます（元に戻すで取り消せます）。", "期間を縮める", "縮めない")) return;
        }
        _vm.Ws1ResizeDays(n);
    }

    // ===== スキル区分（年間マスター・新C41s/C42s 専用） =====

    /// <summary>
    /// [2026-09-02, 配線] SkillGroups/AddSkillGroup/EditSkillGroup/RemoveSkillGroup（フェーズ9で移植・
    /// テスト済み）が、cons41s/cons42s の追加/変更/削除UIは既にあるのに、その対象であるスキル区分
    /// 自体を作る/消す手段が無い「配線されていない箱」だった（スキル群制約を新規に使い始めることが
    /// できなかった）。グループCRUD（<see cref="RenderMaster"/> 内）と同じパターンで実装する。
    /// </summary>
    private void RenderSkillGroups(UiState ui, bool editable)
    {
        var skillGroups = _vm.SkillGroups();
        var labels = skillGroups.Select(g => $"{g.Name}（{g.Kigou}）").ToList();
        SkillGroupListText.Text = labels.Count > 0 ? string.Join(" ・ ", labels) : "（未設定）";

        SyncItems(MasterSkillGroupCombo, labels, ref _masterSkillGroupItems);
        SyncMasterSkillGroupFields();
        var hasSkillGroup = MasterSkillGroupCombo.SelectedIndex >= 0;
        AddMasterSkillGroupButton.IsEnabled = editable;
        EditMasterSkillGroupButton.IsEnabled = editable && hasSkillGroup;
        RemoveMasterSkillGroupButton.IsEnabled = editable && hasSkillGroup;
        // [2026-09-02, 配線] SkillGroupKigouList（フェーズ9で移植・テスト済み）も同じ理由で追加。
        MasterSkillGroupHintText.Text = editable
            ? "削除すると、割り当てていた職員は「(なし)」に戻ります（cons41s/cons42sの対象から外れます）。" +
              (_vm.SkillGroupKigouList().Count > 0 ? $" 使用中の記号: {string.Join("・", _vm.SkillGroupKigouList())}" : "")
            : (ui.Loaded ? "勤務表づくりの実行中はスキルグループを変更できません。終わるか「やめる」を押してから、もう一度お試しください。" : "");
    }

    /// <summary>選択中のスキル区分の名前・記号を入力欄へ取り込む（選択が変わったときだけ）。</summary>
    private void SyncMasterSkillGroupFields()
    {
        var g = MasterSkillGroupCombo.SelectedIndex;
        if (g < 0 || g == _syncedMasterSkillGroupIndex) return;
        _syncedMasterSkillGroupIndex = g;
        var groups = _vm.SkillGroups();
        if (g < groups.Count)
        {
            MasterSkillGroupNameBox.Text = groups[g].Name;
            MasterSkillGroupKigouBox.Text = groups[g].Kigou;
        }
    }

    private void OnMasterSkillGroupSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFromModel) return;
        _syncingFromModel = true;
        try
        {
            SyncMasterSkillGroupFields();
        }
        finally
        {
            _syncingFromModel = false;
        }
    }

    private void OnAddMasterSkillGroupClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var name = MasterSkillGroupNameBox.Text.Trim();
        var kigou = MasterSkillGroupKigouBox.Text.Trim();
        if (name.Length == 0 || kigou.Length == 0) { MasterSkillGroupHintText.Text = "名前と記号を入れてください。"; return; }
        _vm.AddSkillGroup(name, kigou);
        _syncedMasterSkillGroupIndex = -1;
    }

    private void OnEditMasterSkillGroupClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var g = MasterSkillGroupCombo.SelectedIndex;
        var name = MasterSkillGroupNameBox.Text.Trim();
        var kigou = MasterSkillGroupKigouBox.Text.Trim();
        if (g < 0) { MasterSkillGroupHintText.Text = "対象のスキルグループを選んでください。"; return; }
        if (name.Length == 0 || kigou.Length == 0) { MasterSkillGroupHintText.Text = "名前と記号を入れてください。"; return; }
        _vm.EditSkillGroup(g, name, kigou);
        _syncedMasterSkillGroupIndex = -1;
    }

    private async void OnRemoveMasterSkillGroupClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        var g = MasterSkillGroupCombo.SelectedIndex;
        if (g < 0) { MasterSkillGroupHintText.Text = "対象のスキルグループを選んでください。"; return; }
        var ws1 = _vm.Ws1();
        var members = ws1?.Staff.Count(s => s.SkillIdx == g) ?? 0;
        var refs = _vm.Ws1SkillGroupRefCount(g);
        var name = g < _masterSkillGroupItems.Count ? _masterSkillGroupItems[g] : "";
        var msg = $"「{name}」を削除します。" +
            (members > 0 ? $" 割り当てていた{members}名は「(なし)」に戻ります（スキルグループのルールの対象から外れます）。" : " 所属している職員はいません。") +
            " 元に戻すで取り消せます。" +
            (refs > 0 ? $" このスキルグループを使うルールが{refs}件あります。" : "");
        var ok = await ConfirmAsync("スキルグループを削除しますか？", msg);
        if (!ok) return;
        _vm.RemoveSkillGroup(g);
        _syncedMasterSkillGroupIndex = -1;
    }

    // ===== 群×シフト 担当可否・適切回数マトリクス =====

    /// <summary>
    /// [2026-09-02, 配線] Ws1SetGroupShift/Ws1SetGroupApt/Ws1ResetGroupApt/Ws1SetUse2（フェーズ9で
    /// 移植・テスト済み）が、この移植で一度も呼び出し口を持たなかった最大のギャップ。群がどのシフトを
    /// 担当できるか(canDo)を設定する手段がここにしか無く、これが無いと新規データでは全シフト担当不可の
    /// まま何も割り当てられない。既存の群/シフト数が可変な一覧は静的XAMLで組めないため
    /// <see cref="ScheduleView"/> と同じ Grid のコードビハインド組立て方式を使う。
    ///
    /// [フォーカス保持] 群/シフト数が変わらない限り毎回作り直さず、既存 <see cref="CheckBox"/>/
    /// <see cref="TextBox"/> の値だけ更新する（適切回数入力中にフォーカスが飛ぶのを防ぐ。テキストは
    /// フォーカスが無いセルだけ上書き）。
    /// </summary>
    private void RenderGroupShiftMatrix(UiState ui, bool editable)
    {
        var ws1 = _vm.Ws1();
        if (ws1 is null)
        {
            GroupShiftMatrixHost.Children.Clear();
            GroupShiftNameColumn.Children.Clear();
            GroupAptMatrixHost.Children.Clear();
            _matrixCells.Clear();
            _aptCells.Clear();
            _matrixHeaderButtons.Clear();
            _matrixGroupKigou = System.Array.Empty<string>();
            _matrixShiftKigou = System.Array.Empty<string>();
            RenderAptOverload();
            return;
        }

        var groupKigou = ws1.Groups.Select(g => g.Kigou).ToList();
        var shiftKigou = ws1.Shifts.Select(s => s.Kigou).ToList();
        if (!_matrixGroupKigou.SequenceEqual(groupKigou) || !_matrixShiftKigou.SequenceEqual(shiftKigou))
        {
            BuildGroupShiftMatrix(ws1);
            _matrixGroupKigou = groupKigou;
            _matrixShiftKigou = shiftKigou;
        }

        var onBg = (Brush)Application.Current.Resources["MagiPrimaryBrush"];
        var onFg = (Brush)Application.Current.Resources["MagiOnPrimaryBrush"];
        var offBg = (Brush)Application.Current.Resources["MagiSurfaceVariantBrush"];
        var offFg = (Brush)Application.Current.Resources["MagiOnBackgroundBrush"];
        foreach (var hb in _matrixHeaderButtons) hb.IsEnabled = editable;
        for (var g = 0; g < ws1.Groups.Count; g++)
        {
            for (var k = 0; k < ws1.Shifts.Count; k++)
            {
                var allowed = k < ws1.GroupShift[g].Count && ws1.GroupShift[g][k] != 0;
                if (_matrixCells.TryGetValue((g, k), out var cell))
                {
                    // ON=濃い主色地＋白✓ / OFF=薄い地＋「—」（色だけに依存しない手がかり）。
                    cell.Background = allowed ? onBg : offBg;
                    cell.Foreground = allowed ? onFg : offFg;
                    cell.Content = allowed ? "✓" : "—";
                    cell.IsEnabled = editable;
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cell,
                        $"{ws1.Groups[g].Name} × {ws1.Shifts[k].Kigou}: {(allowed ? "担当できる" : "担当しない")}");
                }
                if (_aptCells.TryGetValue((g, k), out var apt))
                {
                    apt.IsEnabled = editable && allowed;
                    if (apt.FocusState == FocusState.Unfocused)
                    {
                        // [レビュー指摘 2026-09-04] Validate は GroupShiftApt の行数不足（空配列・旧形式）を
                        //   許容するので、行の存在も確認する（旧: 列だけ確認＝IndexOutOfRange で画面ごと落ちた）。
                        apt.Text = g < ws1.GroupShiftApt.Count && k < ws1.GroupShiftApt[g].Count ? ws1.GroupShiftApt[g][k] : "";
                    }
                }
            }
        }

        RenderAptOverload();
    }

    /// <summary>
    /// [2026-09-02, 配線] AptBalances（フェーズ7で移植・テスト済み、Kotlin原本 Ws1Editor.kt の
    /// 「この目標は達成できません」インライン警告）はこれまで呼び出し口が無かった——同じ診断は
    /// 今月タブの設定ミス一覧(SettingIssues)にも出るが、タブを跨がず**適切回数を入力しているその場**で
    /// 即座に見えるのが Kotlin 原本の狙い。マトリクス直下に、超過しているシフトだけ列挙する。
    /// </summary>
    private void RenderAptOverload()
    {
        var overloaded = _vm.AptBalances().Where(b => b.Overloaded).ToList();
        AptOverloadPanel.Visibility = overloaded.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!PanelCache.Refill(AptOverloadList, overloaded)) return;
        foreach (var b in overloaded)
        {
            var reason = b.IsRest
                ? $"「{b.Kigou}」目標の合計 {b.AptSum}回 に対し、他シフトの上限を差し引いた最大可能日数の合計は {b.Capacity}回。{b.Shortfall}回ぶんは必ず届きません。"
                : $"「{b.Kigou}」目標の合計 {b.AptSum}回 に対し、必要人数の合計は {b.Capacity}回。{b.Shortfall}回ぶんは必ず届きません。";
            AptOverloadList.Children.Add(new TextBlock { Text = reason, FontSize = 14, TextWrapping = TextWrapping.Wrap });
        }
    }

    /// <summary>
    /// [マトリックス再設計（ユーザー提示案）] 行=群・列=シフトの2次元マトリクス。
    ///  - 左列（群名）は <c>GroupShiftNameColumn</c> に置いて横スクロールの外＝固定。右側（シフト名ヘッダ＋
    ///    セル）だけ <c>GroupShiftMatrixHost</c> で横スクロール。両側とも行高を <see cref="MatrixRowH"/> に
    ///    固定してヘッダ/セルの横ずれを防ぐ。
    ///  - セルは<b>全面がタップ標的</b>の Button（44×44、ON=主色地＋✓ / OFF=薄い地＋—）。チェックボックスと
    ///    数字欄を同じセルに重ねていた旧レイアウトは、適切回数を別マトリクス（<c>GroupAptMatrixHost</c>）へ分離。
    ///  - 行ヘッダ（群名）タップ＝その群の全シフトを一括（1つでもOFFがあれば全ON、全ONなら全OFF＝休は残る）。
    ///    列ヘッダ（シフト名）タップ＝そのシフトを全群へ一括（同じ規則。休の列はOFFにできない＝VMが案内）。
    /// </summary>
    /// <summary>[phase9 #12] 回数マトリクス（Kotlin原本 <c>StaffShiftMatrixCard</c>）。表示専用の再配置＝判定は
    /// <see cref="UiState.CountViolations"/>・<see cref="MagiViewModel.StaffCellLimits"/>（チェッカー側が正）だけを読む。
    /// 色は既存の 2 色言語（不足=赤系／超過=橙系）。目標(apt)のズレは薄く、個人上下限の逸脱は濃く。</summary>
    private void RenderStaffShiftMatrix(UiState ui, bool editable)
    {
        var ws1 = _vm.Ws1();
        if (ws1 is null || ws1.Shifts.Count == 0 || ws1.Staff.Count == 0)
        {
            PanelCache.Refill(StaffShiftMatrixHost);
            AptOverloadBanner.Visibility = Visibility.Collapsed;
            return;
        }
        var overloadedCols = _vm.AptBalances().Where(b => b.Overloaded).ToList();
        var worst = overloadedCols.OrderByDescending(b => b.Shortfall).FirstOrDefault();
        AptOverloadBanner.Visibility = worst is null ? Visibility.Collapsed : Visibility.Visible;
        if (worst is not null)
        {
            AptOverloadText.Text = $"⚠ {KigouFormat.ToHankakuKigou(worst.Kigou)}：担当できる職員の目標の合計{worst.AptSum}回 ＞ " +
                (worst.IsRest ? $"休める日数の上限{worst.Capacity}日" : $"必要人数の合計{worst.Capacity}回") + $"（{worst.Shortfall}回ぶんは必ず届きません）" +
                (overloadedCols.Count > 1 ? $"。ほかに{overloadedCols.Count - 1}列あります" : "") +
                "\nその列の目標を見直しましょう";
        }

        var K = ws1.Shifts.Count;
        var S = ws1.Staff.Count;
        var restIdx = _vm.RestShiftIndex();
        var shortC = ColorHex.Parse(ui.ViolationColorHex, ColorHex.Parse(ColorHex.DefaultHardVioHex, Colors.Crimson));
        var overC = ColorHex.Parse(ui.ViolationSoftColorHex, ColorHex.Parse(ColorHex.DefaultSoftVioHex, Colors.Orange));
        string RowName(int i) => $"{ws1.Staff[i].Name} ({(ws1.Staff[i].GroupIdx is var g && g >= 0 && g < ws1.Groups.Count ? ws1.Groups[g].Kigou : "?")})";
        var heads = ws1.Shifts.Select(s => KigouFormat.ToHankakuKigou(s.Kigou)).ToList();
        var names = Enumerable.Range(0, S).Select(RowName).ToList();
        var cells = Enumerable.Range(0, S).Select(i =>
        {
            var g = ws1.Staff[i].GroupIdx;
            var counts = new int[K];
            if (i < ui.Schedule.Count) foreach (var v in ui.Schedule[i]) if (v >= 0 && v < K) counts[v]++;
            return Enumerable.Range(0, K).Select(k =>
            {
                var allowed = g >= 0 && g < ws1.GroupShift.Count && k < ws1.GroupShift[g].Count && ws1.GroupShift[g][k] == 1;
                ui.CountViolations.TryGetValue($"{i},{k}", out var vio);
                return (Allowed: allowed, Look: MatrixCell(allowed, counts[k], _vm.StaffCellLimits(i, k), vio, k == restIdx, shortC, overC));
            }).ToList();
        }).ToList();
        if (!PanelCache.Refill(StaffShiftMatrixHost, heads, names, cells, editable)) return;
        for (var r = 0; r <= S; r++) StaffShiftMatrixHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var c = 0; c <= K; c++) StaffShiftMatrixHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        void Header(int row, int col, string text, bool left)
        {
            var b = new Border
            {
                Padding = new Thickness(6, 4, 6, 4), MinWidth = left ? 128 : 68, MinHeight = 52,
                Background = (Brush)Application.Current.Resources["MagiSurfaceVariantBrush"],
                Child = new TextBlock
                {
                    Text = text, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Center,
                },
            };
            Grid.SetRow(b, row); Grid.SetColumn(b, col);
            StaffShiftMatrixHost.Children.Add(b);
        }
        Header(0, 0, "職員 (グループ)", left: true);
        for (var k = 0; k < K; k++) Header(0, k + 1, heads[k], left: false);

        for (var i = 0; i < S; i++)
        {
            Header(i + 1, 0, names[i], left: true);
            for (var k = 0; k < K; k++)
            {
                var (allowed, (text, sub, bg, bold, bordered)) = cells[i][k];
                var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                content.Children.Add(new TextBlock { Text = text, FontSize = 14, FontWeight = bold ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Center });
                if (sub.Length > 0) content.Children.Add(new TextBlock { Text = sub, FontSize = 14, Opacity = 0.8, HorizontalAlignment = HorizontalAlignment.Center });
                var cell = new Button
                {
                    Content = content, MinWidth = 68, MinHeight = 52, Padding = new Thickness(4, 2, 4, 2), CornerRadius = new CornerRadius(4),
                    Background = bg is { } c ? new SolidColorBrush(HighContrast.Ground(c)) : new SolidColorBrush(Colors.Transparent),
                    BorderThickness = new Thickness(bordered ? 1 : 0), BorderBrush = (Brush)Application.Current.Resources["MagiOutlineBrush"], IsEnabled = editable && allowed,
                };
                var (si, sk) = (i, k);
                cell.Click += async (_, _) => await ShowStaffShiftCellDialogAsync(si, sk);
                Grid.SetRow(cell, i + 1); Grid.SetColumn(cell, k + 1);
                StaffShiftMatrixHost.Children.Add(cell);
            }
        }
    }

    /// <summary>セルの見た目（Kotlin原本 <c>matrixCell</c>）。透明地・薄色（目標のズレ）・濃色（上下限の逸脱）の 3 段。</summary>
    private static (string Text, string Sub, Color? Bg, bool Bold, bool Bordered) MatrixCell(
        bool allowed, int count, (int? Lo, int? Hi, int? Apt) limits, string? vio, bool isRest, Color shortC, Color overC)
    {
        var (lo, hi, apt) = limits;
        if (!allowed) return ("—", "", Color.FromArgb(90, 0xE3, 0xED, 0xEA), false, false);
        string Range() => (lo, hi) switch
        {
            ({ } l, { } h) when l == h => $"={l}",
            ({ } l, { } h) => $"{l}〜{h}",
            ({ } l, null) => $"{l}〜",
            (null, { } h) => $"〜{h}",
            _ => "",
        };
        static Color A(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);
        var orange = ColorHex.Parse(MagiAccent.Orange, Colors.Orange);
        return vio switch
        {
            "vio-low" => ($"▼{count}", Range(), A(shortC, 115), true, false),
            "vio-high" => ($"▲{count}", Range(), A(overC, 128), true, false),
            "vio-aptLow" => ($"▼{count}", $"目標{apt ?? count}", isRest ? A(orange, 71) : A(shortC, 56), false, false),
            "vio-aptHigh" => ($"▲{count}", $"目標{apt ?? count}", isRest ? A(orange, 71) : A(overC, 56), false, false),
            null => lo is not null || hi is not null ? ($"{count}", Range(), null, false, true)
                : apt is not null ? ($"{count}", $"目標{apt}", null, false, false)
                : ($"{count}", "", null, false, false),
            _ => ($"△{count}", "", A(overC, 46), false, false),
        };
    }

    /// <summary>セルタップの編集ダイアログ（Kotlin原本 <c>StaffShiftCellSheet</c>）: ①群の目標（同じ群の全員に影響）②個人の上下限 の 2 系統だけ。</summary>
    private async Task ShowStaffShiftCellDialogAsync(int i, int k)
    {
        var ui = _vm.Ui;
        var v = _vm.Ws1();
        if (v is null || i >= v.Staff.Count || k >= v.Shifts.Count) return;
        var name = v.Staff[i].Name;
        var g = v.Staff[i].GroupIdx;
        var groupName = g >= 0 && g < v.Groups.Count ? v.Groups[g].Name : "?";
        var kigou = KigouFormat.ToHankakuKigou(v.Shifts[k].Kigou);
        var count = i < ui.Schedule.Count ? ui.Schedule[i].Count(x => x == k) : 0;
        var (lo0, hi0, apt) = _vm.StaffCellLimits(i, k);
        ui.CountViolations.TryGetValue($"{i},{k}", out var vio);
        var hasRange = lo0 is not null || hi0 is not null;

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = $"現在 {count}回", Style = StyleOf("MagiTitleSmallTextStyle") });
        var status = vio switch
        {
            "vio-low" when lo0 is { } l => $"下限{l}回に対し現在{count}回（{Math.Max(0, l - count)}回不足）",
            "vio-high" when hi0 is { } h => $"上限{h}回に対し現在{count}回（{Math.Max(0, count - h)}回超過）",
            "vio-aptLow" when apt is { } a => $"目標{a}回に対し現在{count}回（{Math.Max(0, a - count)}回未達）",
            "vio-aptHigh" when apt is { } a => $"目標{a}回に対し現在{count}回（{Math.Max(0, count - a)}回超過）",
            _ => apt is { } a2 ? $"目標{a2}回どおりです" : "",
        };
        if (status.Length > 0) panel.Children.Add(new TextBlock { Text = status, TextWrapping = TextWrapping.Wrap });

        var raw = g >= 0 && g < v.GroupShiftApt.Count && k < v.GroupShiftApt[g].Count ? v.GroupShiftApt[g][k] : "";
        panel.Children.Add(new TextBlock { Text = $"グループの目標（{groupName} の個人設定がない職員に適用）", Style = StyleOf("MagiTitleSmallTextStyle") });
        var aptRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var aptValue = new TextBlock { Text = string.IsNullOrWhiteSpace(raw) ? "なし" : raw.Trim(), MinWidth = 40, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var minus = new Button { Content = "−", MinWidth = 44 };
        var plus = new Button { Content = "＋", MinWidth = 44 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(minus, $"{kigou} の目標を減らす");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(minus, "GroupAptMinus");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(plus, $"{kigou} の目標を増やす");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(plus, "GroupAptPlus");
        // 目標も下限・上限と同じく確定で書く（閉じて破棄すれば書かない）。
        var savedApt = raw.Trim();
        var aptEdit = savedApt;
        Action? revalidate = null;   // ダイアログを作ったあとで Validate を入れる
        void SetApt(string value) { aptEdit = value.Trim(); aptValue.Text = string.IsNullOrWhiteSpace(value) ? "なし" : value; revalidate?.Invoke(); }
        void CommitApt() { if (aptEdit != savedApt) { _vm.Ws1SetGroupApt(g, k, aptEdit); savedApt = aptEdit; } }
        minus.Click += (_, _) => { var c = int.TryParse(aptEdit, out var n) ? n : (int?)null; SetApt(c is null ? "0" : c <= 0 ? "" : (c.Value - 1).ToString()); };
        plus.Click += (_, _) => { var c = int.TryParse(aptEdit, out var n) ? n : -1; SetApt(Math.Max(0, c + 1).ToString()); };
        aptRow.Children.Add(new TextBlock { Text = kigou, MinWidth = 48, VerticalAlignment = VerticalAlignment.Center });
        aptRow.Children.Add(minus); aptRow.Children.Add(aptValue); aptRow.Children.Add(plus);
        panel.Children.Add(aptRow);
        // [Android 3.509.0/決定 D9] 個人の下限・上限がある組には群目標を適用しない。適用される組は到達範囲へ調整されうる（3.508.0）。
        if ((lo0 is not null || hi0 is not null) && int.TryParse(raw.Trim(), out _))
            panel.Children.Add(new TextBlock { Text = $"{name}さんの{kigou}は個人の下限・上限を優先するため、グループの目標は適用されません", FontSize = 14, Opacity = 0.8 });
        else if (apt is { } aEff && (!int.TryParse(raw.Trim(), out var rawN) || rawN != aEff))
            panel.Children.Add(new TextBlock { Text = $"{name}さんの希望・置けるシフトから {(string.IsNullOrWhiteSpace(raw) ? "0" : raw.Trim())}→{aEff} に調整されています", FontSize = 14, Opacity = 0.8 });

        panel.Children.Add(new TextBlock { Text = "個人の下限・上限（このシフトだけ）", Style = StyleOf("MagiTitleSmallTextStyle") });
        var loBox = new TextBox { Header = "下限", PlaceholderText = "なし", Text = lo0?.ToString() ?? "", Width = 120 };
        // [3.646.0 U01] 保存済みの値（1 タップ解決で保存した値も含む）。入力欄がこれと違う間は「入力中」＝閉じるときに確認する。
        var savedLo = lo0?.ToString() ?? ""; var savedHi = hi0?.ToString() ?? "";
        var hiBox = new TextBox { Header = "上限", PlaceholderText = "なし", Text = hi0?.ToString() ?? "", Width = 120 };
        foreach (var box in new[] { loBox, hiBox }) PickPad.Attach(box, () => PickPad.Numbers(0, _vm.Ui.Days));
        var rangeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        rangeRow.Children.Add(loBox); rangeRow.Children.Add(hiBox);
        panel.Children.Add(rangeRow);
        var conflict = new TextBlock { Text = "上限は下限以上にしてください。", FontSize = 14, Foreground = (Brush)Application.Current.Resources["MagiErrorBrush"], Visibility = Visibility.Collapsed };
        panel.Children.Add(conflict);
        if (vio == "vio-high" || vio == "vio-low")
        {
            // [3.720.0 3c-6] 外枠のまま 1 タップ（塗りは「変更を適用」だけ＝INV-09）。
            var quick = new Button { Content = vio == "vio-high" ? CellSheetLogic.RaiseCapButton(count) : CellSheetLogic.LowerFloorButton(count), HorizontalAlignment = HorizontalAlignment.Stretch };
            panel.Children.Add(quick);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(quick, (string)quick.Content);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(quick, "StaffRangeQuickFix");
            quick.Click += (_, _) =>
            {
                // [Android 3.509.1 同期] 入力欄も同じ値に揃える（旧: モデルだけ変わり、続けて「変更を適用」を押すと旧値で上書きされた）。
                CommitApt();
                if (vio == "vio-high") { hiBox.Text = count.ToString(); savedHi = count.ToString(); _vm.SetStaffRange(i, k, lo0?.ToString() ?? "", count.ToString()); }
                else { loBox.Text = count.ToString(); savedLo = count.ToString(); _vm.SetStaffRange(i, k, count.ToString(), hi0?.ToString() ?? ""); }
            };
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = $"{name} ・ {kigou}", Content = new ScrollViewer { Content = panel, MaxHeight = 520 },
            PrimaryButtonText = "変更を適用", SecondaryButtonText = hasRange ? "上下限を解除する" : null, CloseButtonText = "閉じる",
            DefaultButton = ContentDialogButton.Primary,
        };
        // 解除は赤字の外枠（破壊的だが塗りにしない）。
        var dangerStyle = new Style(typeof(Button));
        dangerStyle.Setters.Add(new Setter(Control.ForegroundProperty, Application.Current.Resources["MagiErrorBrush"]));
        dialog.SecondaryButtonStyle = dangerStyle;
        void Validate()
        {
            var bad = V6SanityPort.RangeOrderConflict(loBox.Text, hiBox.Text) is not null;
            conflict.Visibility = bad ? Visibility.Visible : Visibility.Collapsed;
            dialog.IsPrimaryButtonEnabled = !bad && Dirty();
        }
        loBox.TextChanged += (_, _) => Validate();
        hiBox.TextChanged += (_, _) => Validate();
        revalidate = Validate;
        Validate();
        // [3.646.0 U01] 下限・上限を入力した途中で閉じる（「閉じる」・Esc）ときは確認（Android の全編集ダイアログと同じ）。
        //   ContentDialog は同時に 1 つなので、確認は同じダイアログの先頭に行で出す。
        bool RangeDirty() => loBox.Text.Trim() != savedLo || hiBox.Text.Trim() != savedHi;
        bool Dirty() => RangeDirty() || aptEdit != savedApt;
        var discardRow = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed };
        discardRow.Children.Add(new TextBlock { Text = "入力を破棄しますか？", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        discardRow.Children.Add(new TextBlock { Text = "入力中の内容は保存されません。", FontSize = 14, Opacity = 0.8 });
        var discardButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var discard = new Button { Content = "破棄", MinHeight = 44 };
        var keep = new Button { Content = "入力を続ける", MinHeight = 44 };
        discardButtons.Children.Add(discard); discardButtons.Children.Add(keep);
        discardRow.Children.Add(discardButtons);
        panel.Children.Insert(0, discardRow);
        var allowClose = false;
        dialog.Closing += (_, args) =>
        {
            if (args.Result != ContentDialogResult.None || allowClose || !Dirty()) return;
            args.Cancel = true;
            discardRow.Visibility = Visibility.Visible;
        };
        discard.Click += (_, _) => { allowClose = true; dialog.Hide(); };
        keep.Click += (_, _) => discardRow.Visibility = Visibility.Collapsed;
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary) { CommitApt(); if (RangeDirty()) _vm.SetStaffRange(i, k, loBox.Text.Trim(), hiBox.Text.Trim()); }
        else if (result == ContentDialogResult.Secondary) { CommitApt(); _vm.RemoveStaffRange(i, k); }
    }

    private const double MatrixRowH = 44;
    private const double MatrixCellW = 72;

    private void BuildGroupShiftMatrix(MagiViewModel.Ws1View ws1)
    {
        GroupShiftMatrixHost.Children.Clear();
        GroupShiftMatrixHost.RowDefinitions.Clear();
        GroupShiftMatrixHost.ColumnDefinitions.Clear();
        GroupShiftNameColumn.Children.Clear();
        GroupShiftNameColumn.RowDefinitions.Clear();
        GroupAptMatrixHost.Children.Clear();
        GroupAptMatrixHost.RowDefinitions.Clear();
        GroupAptMatrixHost.ColumnDefinitions.Clear();
        _matrixCells.Clear();
        _aptCells.Clear();
        _matrixHeaderButtons.Clear();

        var groupCount = ws1.Groups.Count;
        var shiftCount = ws1.Shifts.Count;
        var xs = (double)Application.Current.Resources["MagiSpacingXS"];
        for (var r = 0; r <= groupCount; r++)
        {
            GroupShiftMatrixHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(MatrixRowH) });
            GroupShiftNameColumn.RowDefinitions.Add(new RowDefinition { Height = new GridLength(MatrixRowH) });
            GroupAptMatrixHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        for (var c = 0; c < shiftCount; c++) GroupShiftMatrixHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (var c = 0; c <= shiftCount; c++) GroupAptMatrixHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Button HeaderButton(string text, string automationName)
        {
            var b = new Button
            {
                Content = text,
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                MinHeight = MatrixRowH,
                MinWidth = MatrixCellW,
                // [Token] 密マトリクス用の意図的な値（ScheduleView のセルと同じ理由で据え置き）。
                Padding = new Thickness(xs, 0, xs, 0),
                CornerRadius = new CornerRadius(0),
                HorizontalContentAlignment = HorizontalAlignment.Center,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, automationName);
            _matrixHeaderButtons.Add(b);
            return b;
        }

        // 左上の角（固定列側）＝空。行ヘッダ＝群名（押すと行一括）。
        var corner = new TextBlock { Text = "グループ ＼ シフト", FontSize = 14, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(xs, 0, xs, 0) };
        Grid.SetRow(corner, 0);
        GroupShiftNameColumn.Children.Add(corner);
        for (var g = 0; g < groupCount; g++)
        {
            var gg = g;
            var rowBtn = HeaderButton($"{ws1.Groups[g].Kigou} {ws1.Groups[g].Name}", $"グループ {ws1.Groups[g].Name}: 押すと全シフトを一括切替");
            rowBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
            rowBtn.HorizontalContentAlignment = HorizontalAlignment.Left;
            rowBtn.Click += (_, _) =>
            {
                if (_syncingFromModel) return;
                var cur = _vm.Ws1();
                if (cur is null || gg >= cur.GroupShift.Count) return;
                var anyOff = cur.GroupShift[gg].Any(v => v == 0);
                _vm.Ws1SetGroupShiftRow(gg, anyOff);
            };
            Grid.SetRow(rowBtn, g + 1);
            GroupShiftNameColumn.Children.Add(rowBtn);
        }

        // 列ヘッダ＝シフト名（押すと列一括）。
        for (var k = 0; k < shiftCount; k++)
        {
            var kk = k;
            var colBtn = HeaderButton(ws1.Shifts[k].Kigou, $"シフト {ws1.Shifts[k].Kigou}: 押すと全グループへ一括切替");
            colBtn.Click += (_, _) =>
            {
                if (_syncingFromModel) return;
                var cur = _vm.Ws1();
                if (cur is null) return;
                var anyOff = cur.GroupShift.Any(row => kk >= row.Count || row[kk] == 0);
                _vm.Ws1SetGroupShiftColumn(kk, anyOff);
            };
            Grid.SetRow(colBtn, 0);
            Grid.SetColumn(colBtn, k);
            GroupShiftMatrixHost.Children.Add(colBtn);
        }

        // セル＝全面タップの Button（見た目は RenderGroupShiftMatrix が同期する）。
        for (var g = 0; g < groupCount; g++)
        {
            for (var k = 0; k < shiftCount; k++)
            {
                var gg = g;
                var kk = k;
                var cell = new Button
                {
                    MinWidth = MatrixCellW,
                    MinHeight = MatrixRowH,
                    Width = MatrixCellW,
                    Height = MatrixRowH,
                    Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(0),
                    BorderThickness = new Thickness(0, 0, 1, 1),
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    FontSize = 16,
                };
                cell.Click += (_, _) =>
                {
                    if (_syncingFromModel) return;
                    var cur = _vm.Ws1();
                    if (cur is null || gg >= cur.GroupShift.Count || kk >= cur.GroupShift[gg].Count) return;
                    _vm.Ws1SetGroupShift(gg, kk, cur.GroupShift[gg][kk] == 0);
                };
                Grid.SetRow(cell, g + 1);
                Grid.SetColumn(cell, k);
                GroupShiftMatrixHost.Children.Add(cell);
                _matrixCells[(g, k)] = cell;
            }
        }

        // 適切回数マトリクス（別表）。ヘッダは TextBlock、セルは数字欄。
        void AddAptHeader(int row, int col, string text)
        {
            var block = new TextBlock
            {
                Text = text, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Padding = new Thickness(xs), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetRow(block, row);
            Grid.SetColumn(block, col);
            GroupAptMatrixHost.Children.Add(block);
        }
        AddAptHeader(0, 0, "");
        for (var k = 0; k < shiftCount; k++) AddAptHeader(0, k + 1, ws1.Shifts[k].Kigou);
        for (var g = 0; g < groupCount; g++) AddAptHeader(g + 1, 0, ws1.Groups[g].Name);
        for (var g = 0; g < groupCount; g++)
        {
            for (var k = 0; k < shiftCount; k++)
            {
                var gg = g;
                var kk = k;
                var apt = new TextBox { Width = 44, MinWidth = 44, FontSize = 14, Margin = new Thickness(xs) };
                apt.LostFocus += (_, _) => { if (!_syncingFromModel) _vm.Ws1SetGroupApt(gg, kk, apt.Text); };
                PickPad.Attach(apt, () => PickPad.Numbers(0, _vm.Ui.Days), () => _vm.Ws1SetGroupApt(gg, kk, apt.Text));
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(apt, $"{ws1.Groups[g].Name} × {ws1.Shifts[k].Kigou} の適切回数");
                Grid.SetRow(apt, g + 1);
                Grid.SetColumn(apt, k + 1);
                GroupAptMatrixHost.Children.Add(apt);
                _aptCells[(g, k)] = apt;
            }
        }
    }

    private void OnUse2Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        _vm.Ws1SetUse2(Use2Toggle.IsOn);
    }

    private void OnResetAptClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        _vm.Ws1ResetGroupApt();
    }

    // ===== ドア切替 =====

    /// <summary>外から入口を指定して開く（今月タブの「希望シフトを編集」は月次条件＝前に開いていた入口に任せない）。</summary>
    internal void OpenDoor(int door)
    {
        ShowSection(System.Math.Clamp(door, 0, 2) switch { 0 => "month", 1 => "staff", _ => "master" });
    }

    /// <summary>希望の画面で職員を先に選ぶ（「希望を見直す」から来た時の着地先。3.642.0）。<paramref name="day"/>＝診断が指した日をカレンダーで選んだ状態にし、
    /// 希望の欄まで寄せる（3.646.0 L01。選択日は 1 始まりで持つ）。</summary>
    internal void SelectWishStaff(int staffIdx, int? day = null)
    {
        ShowSection("wish");
        if (staffIdx < 0 || staffIdx >= WishStaffCombo.Items.Count) return;
        WishStaffCombo.SelectedIndex = staffIdx;
        _wishPick = EditPick.PickAt(_wishPick, _vm.Ui.StaffNames, EditPick.PeriodOf(_vm.Ui.StartDate, _vm.Ui.Days), staffIdx);
        _wishSelectedDays.Clear();
        if (day is { } d && d >= 0 && d < _vm.Ui.Days) _wishSelectedDays.Add(d + 1);
        Render();
        DispatcherQueue.TryEnqueue(() => { if (WishStaffCombo.SelectedItem is { } it) WishStaffCombo.ScrollIntoView(it); });
    }

    /// <summary>必要人数カレンダーのシフトを先に選ぶ（「必要人数を見直す」から来た時の着地先。3.644.0）。<paramref name="day"/>＝その日を選んだ状態にし、カレンダーまで寄せる（3.646.0 L01）。</summary>
    internal void SelectNeedShift(int shiftIdx, int? day = null)
    {
        ShowSection("need");
        if (shiftIdx < 0 || shiftIdx >= NeedCalShiftCombo.Items.Count) return;
        NeedCalShiftCombo.SelectedIndex = shiftIdx;
        _needPick = EditPick.PickAt(_needPick, _vm.Ui.ShiftSymbols, EditPick.PeriodOf(_vm.Ui.StartDate, _vm.Ui.Days), shiftIdx);
        _needSelectedDays.Clear();
        if (day is { } d && d >= 0 && d < _vm.Ui.Days) _needSelectedDays.Add(d + 1);
        Render();
    }

    /// <summary>区分を変えずに先頭へ（原因が分からない着地＝月次条件の先頭。3.646.0 L04）。</summary>
    internal void ScrollToTop() => DispatcherQueue.TryEnqueue(() => RootScroll.ChangeView(null, 0, null, true));

    // ===== 元の確認へ戻る（3.646.0 L03） =====

    private Action? _onReturn;

    /// <summary>着地の呼出元を先頭の 1 行に出す（null＝消す）。利用者が自分でタブを替えたら MainWindow が消す。</summary>
    internal void SetReturn(EditReturn? r, Action? onReturn)
    {
        _onReturn = onReturn;
        ReturnBanner.Visibility = r is null ? Visibility.Collapsed : Visibility.Visible;
        ReturnText.Text = r is null ? "" : string.Join("\n", CellSheetLogic.EditReturnLines(r).Take(2));
        ReturnButton.Content = EditReturn.ButtonText;
    }

    internal void ClearReturn() => SetReturn(null, null);

    private void OnReturnClick(object sender, RoutedEventArgs e)
    {
        var go = _onReturn;
        ClearReturn();
        go?.Invoke();
    }

    /// <summary>職員管理の対象の職員を先に選ぶ（個人の回数のマスへの着地。3.644.0）。</summary>
    internal void SelectStaff(int staffIdx)
    {
        ShowSection("staffRange");
        if (staffIdx < 0 || staffIdx >= StaffCombo.Items.Count) return;
        StaffCombo.SelectedIndex = staffIdx;
    }

    /// <summary>節を開く（Android の yr_ws1＝①シフト・グループ、yr_cons＝⑤並び・期間の制約、yr_count＝③回数＝こちらでは職員管理の個人別の回数）。</summary>
    internal void ScrollToSection(string? section)
    {
        var key = section switch { "wish" => "wish", "yr_ws1" => "shift", "yr_cons" => "rule", "yr_count" => "staffRange", "yr_skillg" => "group", "yr_headcount" => "rule", _ => null };
        if (key is not null) ShowSection(key);
    }

    private void OnSectionNavChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncingFromModel && SectionNav.SelectedItem is null) { RenderSection(); return; }   // Ctrl＋クリックで選択を外せない
        if (_syncingFromModel || (SectionNav.SelectedItem as ListViewItem)?.Tag is not string key || key == _section) return;
        ShowSection(key);
    }

    // [HomeView.xaml.cs と同じ手筋] コードビハインドで組む TextBlock の意味階層スタイル参照。
    // private のためファイルを跨いで共有できず、同じ1行ヘルパーをこのファイルにも置く。
    private static Brush BrushOf(string key) => (Brush)Application.Current.Resources[key];

    private static Style StyleOf(string key) => (Style)Application.Current.Resources[key];

    /// <summary>取り消し線を付ける。<c>Windows.UI.Text.TextDecorations</c> は Microsoft.WinUI と Windows SDK の両方にあり型名を書くと CS0433 になるので、
    /// 型名を書かずに値（Strikethrough＝2）を足す。</summary>
    private static TextBlock StrikeIf(bool on, TextBlock tb)
    {
        if (on) tb.TextDecorations += 2;
        return tb;
    }
}
