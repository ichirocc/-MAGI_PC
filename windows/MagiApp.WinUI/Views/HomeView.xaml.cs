using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using MagiApp.ViewModels;
using MagiEngine.V6;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace MagiApp.WinUI.Views;

/// <summary>[フェーズ9] 「ホーム」タブ。クラスKDoc（HomeView.xaml参照）。</summary>
public sealed partial class HomeView : UserControl
{
    private readonly MagiViewModel _vm;
    private readonly MainWindow _window;
    private readonly UiSubscription _uiSub;
    private readonly CoalescedRender _renderCoalescer;

    private bool _detailOpen;
    private bool _diagOpen;
    private bool _agentStepsOpen;
    private AgentRecord? _agentRecShown;
    private bool _consultOpen;   // [3.714.0] 作成中に相談の行の「開く」で相談の一覧を出す
    private Action _bigAction = () => { };
    private Action _helperAction = () => { };

    /// <summary>「AIの解決提案」が自動で探索した盤面（同じ盤面で二度探さないための鍵）。</summary>
    private object? _autoFixBoard;
    private long _autoFixHard = -1;

    /// <summary>「途中経過を見る」の開閉と、前回描いた途中盤面（赤枠＝今回変化、の比較元）。</summary>
    private bool _liveOpen;
    private IReadOnlyList<IReadOnlyList<int>>? _livePrev;

    public HomeView(MagiViewModel vm, MainWindow window)
    {
        _vm = vm;
        _window = window;
        InitializeComponent();
        _renderCoalescer = new CoalescedRender(DispatcherQueue, Render);
        // [レビュー指摘 2026-09-04] タブはキャッシュされ再利用されるので、Unloaded で外した購読を Loaded で戻す
        //   （旧: コンストラクタで一度だけ購読＝一度離れたタブは以後の状態変化を受け取らず、表示もボタンの活性も
        //   古いままだった）。再表示時は見えていなかった間の変化をまとめて描く（UiSubscription の KDoc 参照）。
        _uiSub = new UiSubscription(_vm.Ui, OnUiChanged);
        _uiSub.Attach();
        Loaded += (_, _) => { if (_uiSub.Attach()) Render(); };
        Unloaded += (_, _) => _uiSub.Detach();
        Render();
    }

    // [2026-09-10, カクつき/フリーズ対策] CoalescedRender のKDoc参照。
    private void OnUiChanged(object? sender, PropertyChangedEventArgs e) => _renderCoalescer.Request();

    private void Render()
    {
        var ui = _vm.Ui;
        // 未読込は空状態のカードだけ。読込中は補足を 1 文にして 3 つを押せなくする（二重に開かない。Kotlin EmptyStateCard(loading)）。
        var loading = ui.Running && !ui.Loaded;
        EmptyStateCard.Visibility = ui.Loaded ? Visibility.Collapsed : Visibility.Visible;
        EmptyTitleText.Text = CellSheetLogic.EmptyStateTitle;
        EmptySubtitleText.Text = CellSheetLogic.EmptyStateSubtitle(loading);
        EmptyOpenButton.IsEnabled = !loading;
        EmptySampleButton.IsEnabled = !loading;
        EmptyNewButton.IsEnabled = !loading;
        var editable = ui.Loaded && !ui.Running;

        RenderNextAction(ui, editable);
        RenderAgent(ui);
        RenderLive(ui);
        RenderCopilot(ui, editable);
        RenderCoverage(ui, editable);
        RenderAlternatives(ui, editable);
        // [3.696.0] 診断の束は実行中は出さない＝置き換えている前の盤面の説明が途中経過の下に長く並ぶ（Android 端末報告「縦に長すぎる」）。
        if (ui.Running) { CopilotCard.Visibility = Visibility.Collapsed; CoveragePanel.Visibility = Visibility.Collapsed; AlternativesPanel.Visibility = Visibility.Collapsed; }
        RenderAfterRun(ui);
        RenderDiagFold(ui);
        RenderConsults(ui);
    }

    /// <summary>原因の診断は 1 つに畳む（Android 3.724.0「縦に長すぎた」）。C# のホームにある診断はコパイロットと人員の 2 枚
    /// （期間の制約・禁止の並び・回数固定の診断は分析タブ）なので、数はいま中身のある 2 枚から数える。</summary>
    private void RenderDiagFold(UiState ui)
    {
        var count = (CopilotCard.Visibility == Visibility.Visible ? 1 : 0) + (CoveragePanel.Visibility == Visibility.Visible ? 1 : 0);
        DiagFoldButton.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Disclosure.Set(DiagFoldButton, $"原因の診断（{count}件）", _diagOpen);
        if (!_diagOpen) { CopilotCard.Visibility = Visibility.Collapsed; CoveragePanel.Visibility = Visibility.Collapsed; }
    }

    private void OnDiagFoldClick(object sender, RoutedEventArgs e) { _diagOpen = !_diagOpen; Render(); }

    /// <summary>作り直しの判定に使う字の色（<see cref="PanelCache"/>）。</summary>
    private static string FgSig(Brush b) => b is SolidColorBrush sb ? sb.Color.ToString() : b.GetHashCode().ToString();

    /// <summary>主カードの字の色（<see cref="RenderNextAction"/> が決める）。代行の記録も同じカードの中に出る。</summary>
    private Brush? _cardFg;

    /// <summary>代行役（AX）の記録（Kotlin <c>AgentCard</c>、主カードの先頭）。実行中の 1 行、終われば当てた手の数と前後・判断待ち・手の一覧（畳む）・元に戻す。
    /// 1 手も当てなかった輪は出さない（次の判断は主カードが言う）。</summary>
    private void RenderAgent(UiState ui)
    {
        AgentHost.Children.Clear();
        var fg = _cardFg ?? BrushOf("MagiOnBackgroundBrush");
        var rec = ui.AgentRecord;
        var head = rec is null ? null : AgentText.Headline(rec);
        if (!ReferenceEquals(rec, _agentRecShown)) { _agentStepsOpen = false; _agentRecShown = rec; }
        AgentHost.Visibility = ui.AgentRunning || head is not null ? Visibility.Visible : Visibility.Collapsed;
        if (ui.AgentRunning)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            row.Children.Add(new ProgressRing { Width = 22, Height = 22, IsActive = true, Foreground = fg });
            var line = new TextBlock { Text = AgentText.RunningLine, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Foreground = fg };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(line, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
            row.Children.Add(line);
            AgentHost.Children.Add(row);
            return;
        }
        if (rec is null || head is null) return;
        var agentHead = new TextBlock { Text = head, TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["MagiTitleMediumTextStyle"] };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHeadingLevel(agentHead, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        AgentHost.Children.Add(agentHead);
        // 判断待ちは数だけ（承認のボタンはそれぞれのカードに 1 つ＝同じボタンを 2 か所に置かない）。
        if (AgentText.PendingLineFor(ui, _vm.RelaxTrialFor() is not null) is { } pending)
        {
            AgentHost.Children.Add(new TextBlock { Text = pending, TextWrapping = TextWrapping.Wrap, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            AgentHost.Children.Add(new TextBlock { Text = AgentText.ResumeNote, TextWrapping = TextWrapping.Wrap, FontSize = 12 });
        }
        if (_agentStepsOpen)
            AgentHost.Children.Add(new TextBlock { Text = AgentText.SoftDetail(rec), TextWrapping = TextWrapping.Wrap, FontSize = 12 });
        if (_agentStepsOpen)
            for (var k = 0; k < rec.Steps.Count; k++) AgentHost.Children.Add(new TextBlock { Text = $"{k + 1}. {rec.Steps[k]}", TextWrapping = TextWrapping.Wrap, FontSize = 12 });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var steps = SurfaceText.On(new HyperlinkButton { MinHeight = 48 }, fg);
        Disclosure.Set(steps, "当てた手", _agentStepsOpen);
        steps.Click += (_, _) => { _agentStepsOpen = !_agentStepsOpen; Render(); };
        actions.Children.Add(steps);
        var undo = SurfaceText.On(new HyperlinkButton { Content = "代行の分を元に戻す", MinHeight = 48, IsEnabled = !ui.Running }, fg);
        undo.Click += (_, _) => _vm.UndoAgent();
        actions.Children.Add(undo);
        AgentHost.Children.Add(actions);
        foreach (var t in AgentHost.Children.OfType<TextBlock>()) t.Foreground = fg;
    }


    private Border AfterRunCard(UIElement content) => new()
    {
        Background = (Brush)Application.Current.Resources["MagiSurfaceVariantBrush"],
        CornerRadius = (CornerRadius)Application.Current.Resources["MagiCornerSM"],
        Padding = new Thickness(12),
        Child = content,
    };

    private static TextBlock Heading(string text)
    {
        var t = new TextBlock { Text = text, Style = (Style)Application.Current.Resources["MagiTitleSmallTextStyle"] };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHeadingLevel(t, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        return t;
    }

    /// <summary>
    /// [Android 3.727.1/3.727.3] 作成のあとのカード（Kotlin <c>PreDraftNoticeCard</c>・<c>RunDeltaHighlight</c>・<c>HomeDayStrip</c>）。
    /// 日ごとのようすは問題のある日だけを折り返して並べ（横スクロールを必須にしない）、問題の無い日は数で言う。押すとその日の勤務表へ。
    /// </summary>
    private void RenderAfterRun(UiState ui)
    {
        AfterRunHost.Children.Clear();
        if (ui.Running || !ui.Loaded) return;
        if (ui.PreDraftNotice is { } pre)
        {
            var col = new StackPanel { Spacing = 4 };
            col.Children.Add(new TextBlock { Text = pre, TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["MagiBodyMediumTextStyle"] });
            var restore = new HyperlinkButton { Content = AnalysisTriage.PreDraftRestoreButton, MinHeight = 48 };
            restore.Click += (_, _) => _vm.RestorePreDraft();
            col.Children.Add(restore);
            AfterRunHost.Children.Add(AfterRunCard(col));
        }
        if (!ui.HasResult) return;
        if (ui.RunDelta is { } delta)
        {
            var col = new StackPanel { Spacing = 2 };
            col.Children.Add(Heading(AnalysisTriage.RunDeltaTitle));
            col.Children.Add(new TextBlock { Text = delta, TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["MagiBodyMediumTextStyle"] });
            AfterRunHost.Children.Add(AfterRunCard(col));
        }
        var marks = CellSheetLogic.DayStripMarks(ui);
        if (marks.Count == 0) return;
        var strip = new StackPanel { Spacing = 2 };
        strip.Children.Add(Heading(CellSheetLogic.DayStripTitle));
        strip.Children.Add(new TextBlock { Text = CellSheetLogic.DayStripSummary(marks), TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["MagiBodySmallTextStyle"], Opacity = 0.8 });
        var flow = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 48, ItemHeight = 64, Margin = new Thickness(0, 8, 0, 0) };
        var error = (Brush)Application.Current.Resources["MagiErrorBrush"];
        foreach (var m in marks.Where(m => !m.Ok))
        {
            var cell = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            cell.Children.Add(new TextBlock { Text = m.Dow, FontSize = 11, Opacity = 0.8, HorizontalAlignment = HorizontalAlignment.Center });
            cell.Children.Add(new TextBlock { Text = m.Dom, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            cell.Children.Add(m.Short
                ? new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 14, Height = 14, Fill = error, Margin = new Thickness(0, 4, 0, 0) }
                : new TextBlock { Text = $"{m.HardCells}", Foreground = error, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) });
            var b = new Button { Content = cell, Padding = new Thickness(2), MinWidth = 44, MinHeight = 48, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, CellSheetLogic.DayMarkSpoken(m));
            var day = m.Day;
            b.Click += (_, _) => _window.OpenCell(0, day);
            flow.Children.Add(b);
        }
        strip.Children.Add(flow);
        AfterRunHost.Children.Add(AfterRunCard(strip));
    }

    /// <summary>[3.645.0/仕様 5.3] 相談してから決める判断の一覧（Kotlin <c>ConsultCard</c>）。対象と検討内容を後から再確認できる。「開く」でセル、
    /// 入れ替えの相談は「案を見る」で今の勤務表の案（<see cref="MagiViewModel.ResumeConsultChain"/>）、「済」で外す。
    /// 複数人の入れ替えの一覧（<c>ChainPreview</c>）のダイアログは MainWindow が出す（3.646.0: タブに関係なく出るため）。</summary>
    private void OnRunningConsultOpenClick(object sender, RoutedEventArgs e) { _consultOpen = true; RenderConsults(_vm.Ui); }

    private void RenderConsults(UiState ui)
    {
        // [3.712.0] 実行中は主カードの相談の 1 行だけ（一覧は終わってから）。作成が終わったら畳む（次の作成中はまた 1 行から）。
        if (!ui.Running) _consultOpen = false;
        var hidden = ui.Consults.Count == 0 || (ui.Running && !_consultOpen);
        ConsultCard.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        ConsultListHost.Children.Clear();
        if (hidden) return;
        var heldN = ui.Consults.Count(c => c.Held);
        ConsultTitle.Text = $"相談中（{ui.Consults.Count - heldN}件）" + (heldN > 0 ? $"・保留（{heldN}件）" : "");
        foreach (var c in ui.Consults)
        {
            // 対象は職員 ID（無ければ氏名）と実日付で今のデータに引き直す（月を移した・職員を消した・並べ替えたあとに別のセルを開かない。3.646.0 B01/B02）。
            var cell = c.Chain is null ? ConsultList.ConsultCell(c, ui.StartDate, ui.StaffNames, ui.Days, ui.StaffIds) : null;
            var chainOk = c.Chain is { } t && ConsultList.ConsultChainResumable(t, ui.StartDate, ui.ShiftSymbols, ui.Days);
            var note = ConsultList.ConsultTargetNote(c, ui.StartDate, ui.StaffNames, ui.ShiftSymbols, ui.Days, ui.StaffIds);
            // [3.696.0] 操作は文の下の 1 行に（右に 3 つ並べると文が潰れて縦に伸びた＝Android 端末報告「縦に長すぎる」）。
            var row = new StackPanel();
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = (c.Held ? $"【{ConsultList.HeldLabel}】" : "") + c.Subject, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            text.Children.Add(new TextBlock { Text = c.Note, FontSize = 13, Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
            if (note is not null) text.Children.Add(new TextBlock { Text = note, FontSize = 13, Foreground = BrushOf("MagiErrorBrush"), TextWrapping = TextWrapping.Wrap });
            // 回答は記録だけ（了承でも違反は減らさない）。押すたびに 回答待ち→了承→不可（Kotlin ConsultCard）。
            var answer = new HyperlinkButton { Content = ConsultList.AnswerLine(c, _vm.ConsultAnswerOf(c)), MinHeight = 44, Padding = new Thickness(0) };
            answer.Click += (_, _) => _vm.CycleConsultAnswer(c);
            text.Children.Add(answer);
            row.Children.Add(text);
            if (cell is { } cc)
            {
                var open = new HyperlinkButton { Content = ConsultList.Open, MinHeight = 44 };
                open.Click += (_, _) => _window.OpenCell(cc.I, cc.J);
                actions.Children.Add(open);
            }
            else if (chainOk)
            {
                var resume = new HyperlinkButton { Content = ConsultList.Resume, MinHeight = 44, IsEnabled = !ui.Running };
                resume.Click += (_, _) => _vm.ResumeConsultChain(c);
                actions.Children.Add(resume);
            }
            var hold = new HyperlinkButton { Content = c.Held ? "相談に戻す" : ConsultList.HoldButton, MinHeight = 44 };
            hold.Click += (_, _) => _vm.ToggleConsultHold(c);
            actions.Children.Add(hold);
            var done = new Button { Content = "済", MinHeight = 44 };
            done.Click += (_, _) => _vm.RemoveConsult(c);
            actions.Children.Add(done);
            row.Children.Add(actions);
            ConsultListHost.Children.Add(row);
        }
    }

    /// <summary>
    /// [phase9 #2] 処方箋カード。Kotlin原本 <c>OperatorNextActionCard</c> の状態分岐をそのまま写す。
    private IReadOnlyList<HomeNextItem> NextItemsOf(UiState ui)
    {
        var items = _vm.HardViolationItemsFor(AnalysisView.LabelOf);
        var selfKeys = ui.WishSelfConflicts.SelectMany(g => g.WishKeys).ToHashSet();
        return CellSheetLogic.HomeNextItems(CellSheetLogic.HardViolationRows(items, ui.StaffNames, selfKeys, AnalysisView.LabelOf), items, CellSheetLogic.FixableHardKeys(ui));
    }

    private void RenderNextItems(IReadOnlyList<HomeNextItem> items, Brush fg)
    {
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var title = new TextBlock { Text = CellSheetLogic.HomeNextHeading, Style = StyleOf("MagiTitleMediumTextStyle"), FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = fg };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        head.Children.Add(title);
        head.Children.Add(new TextBlock { Text = $"{items.Count}件", Style = StyleOf("MagiBodyMediumTextStyle"), Foreground = fg, VerticalAlignment = VerticalAlignment.Bottom });
        NextItemsHost.Children.Add(head);
        var list = new StackPanel();
        foreach (var it in items)
        {
            var tagColor = it.Tag == CellSheetLogic.NextTagFixable ? BrushOf("MagiPrimaryBrush") : it.Tag == NextActionGuide.WishOnlyTag
                ? BrushOf("MagiOnWarnContainerBrush") : BrushOf("MagiOnSurfaceVariantBrush");
            var rank = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Background = BrushOf("MagiPrimaryContainerBrush"),
                Child = new TextBlock { Text = $"{it.Rank}", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = BrushOf("MagiOnPrimaryContainerBrush") } };
            list.Children.Add(ProblemItemRow(rank, it.Name, it.Reason, it.Tag, tagColor, () => _window.OpenCellSheet(it.Cell.I, it.Cell.J)));
        }
        var all = new Button { Content = CellSheetLogic.HomeNextAll + " ›", MinHeight = 52, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0), Foreground = BrushOf("MagiPrimaryBrush") };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(all, CellSheetLogic.HomeNextAll);
        all.Click += (_, _) => _window.OpenProblemList();
        list.Children.Add(all);
        NextItemsHost.Children.Add(new Border { Background = BrushOf("MagiBackgroundBrush"), CornerRadius = (CornerRadius)Application.Current.Resources["MagiCornerXS"], Child = list });
    }

    /// <summary>問題の 1 行（Kotlin <c>ProblemItemRow</c>）: 先頭の印・太字の名前・理由・札・›。行全体を押せる。</summary>
    internal static Button ProblemItemRow(UIElement lead, string? title, string sub, string? tag, Brush tagColor, Action onClick, UIElement? trailing = null)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        lead.SetValue(Grid.ColumnProperty, 0);
        grid.Children.Add(lead);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (title is not null) text.Children.Add(new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis });
        if (!string.IsNullOrWhiteSpace(sub)) text.Children.Add(new TextBlock { Text = sub, TextWrapping = TextWrapping.Wrap, Opacity = title is null ? 1 : 0.8 });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        if (tag is not null)
        {
            var t = new TextBlock { Text = tag, Foreground = tagColor, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(t, 2);
            grid.Children.Add(t);
        }
        var end = trailing ?? new TextBlock { Text = "›", Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
        end.SetValue(Grid.ColumnProperty, 3);
        grid.Children.Add(end);
        var b = new Button { Content = grid, MinHeight = 56, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = (Brush)Application.Current.Resources["MagiOutlineBrush"] };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, string.Join("、", new[] { title, sub, tag }.Where(x => !string.IsNullOrWhiteSpace(x))));
        b.Click += (_, _) => onClick();
        return b;
    }

    /// [Android 3.698.0] 並びは純関数 <see cref="CellSheetLogic.HomeCardSectionsOf"/> が決める＝XAML はその正順で区画を置き、ここは区画ごとの表示と中身だけを決める。
    /// 自動の案探し（<c>FindFixSuggestions(auto: true)</c>）は手の編集・元に戻すのあとも走る（auto＝ためらいの回数に入れない）。
    /// 段の対象は <see cref="CellSheetLogic.CreationNextTarget"/> の 1 か所で決め、主ボタンの括弧と「次に確認する問題」の両方に使う（INV-01）。
    /// </summary>
    private void RenderNextAction(UiState ui, bool editable)
    {
        if (!ui.Loaded)
        {
            NextActionCard.Visibility = Visibility.Collapsed;
            return;
        }
        NextActionCard.Visibility = Visibility.Visible;
        // [3.643.0] 旧 SmartActionCard の自動探索をここへ（必須違反が残り未探索なら 1 回）。副作用は候補リストの計算だけ。
        if (!ui.Running && !ui.AgentRunning && ui.HasResult && ui.BestHard > 0)
        {
            var boardChanged = !ReferenceEquals(_autoFixBoard, ui.Schedule) || _autoFixHard != ui.BestHard;
            if (ui.FixFocusName.Length > 0 || (boardChanged && !ui.FixSearching && ui.FixSuggestions.Count == 0 && !ui.FixSearched))
            {
                _autoFixBoard = ui.Schedule;
                _autoFixHard = ui.BestHard;
                _vm.FindFixSuggestions(auto: true);
            }
        }
        var diag = ui.CoverageDiag;
        var infeasible = diag?.AllInfeasible == true;
        var shortfalls = diag?.Shortfalls ?? System.Array.Empty<CoverageShortfall>();
        var shortDays = shortfalls.Select(x => x.DayIndex).Distinct().Count();
        var worstDay = shortfalls.Count > 0 ? shortfalls[0].DayLabel : null;
        // [UX監査 高2] 「なおし方を見る」の日は開くダイアログと同じ枠から取る（ホームとダイアログの日を一致させる）。
        var guidedFix = GuidedFixRules.GuidedFixTarget(shortfalls);
        // [S5 §2.1] 関わる希望（S5a の行か S5b の行）があるか。WISH・FLOOR の分岐がこれを見る。
        var cands = NextActionGuide.WishTrialCandidatesOf(ui);
        string StaffName(int i) => i < ui.StaffNames.Count ? ui.StaffNames[i] : $"職員{i + 1}";
        var firstWish = cands.Direct.FirstOrDefault() ?? cands.Shortfall.FirstOrDefault()?.Rows.FirstOrDefault();
        var firstMove = ui.FixSuggestions.FirstOrDefault(fs => fs.DeltaHard < 0)?.Ops.FirstOrDefault();
        // 必須違反の巡回の先頭（残りの一覧・探索中の段の対象）。
        var tour = !ui.Running && ui.HasResult && ui.BestHard > 0 ? _vm.HardViolationItemsFor(AnalysisView.LabelOf).FirstOrDefault() : null;
        var tourNext = tour is null ? null : CellSheetLogic.CreationNextProblem(tour.Cell.I < ui.StaffNames.Count ? ui.StaffNames[tour.Cell.I] : null, tour.Heading);

        string bg, fg, sentence, bigLabel;
        string? helperLabel;
        string? body = null, note = null;   // 主ボタンの下の本文と注記
        bool bigEnabled;
        var hardFix0 = ui.FixSuggestions.Any(s => s.DeltaHard < 0);
        var relax0 = !ui.Running && ui.HasResult && ui.BestHard > 0 ? _vm.RelaxTrialFor() : null;
        var hp = CellSheetLogic.HomePlanOf(ui.Running, ui.HasResult, ui.BestHard == 0L, infeasible, shortfalls.Any(s => s.WishPinned.Count > 0), guidedFix is not null,
            hardFix0, ui.FixFocusName.Length == 0, ui.FixSearching, ui.FixSearched, relax0 is not null, ui.StalledHardFamilies.Count > 0, !cands.IsEmpty,
            ui.SaveState == SaveState.Failed, ui.Consults.Count, draft: ui.DraftStage && ui.EngineRan);
        var kind = hp.Kind;
        var shortage = guidedFix is null ? null : CellSheetLogic.ShortageHeadlineOf(guidedFix);
        var nextTarget = CellSheetLogic.CreationNextTarget(kind,
            shortage: guidedFix is null ? null : $"{guidedFix.DayLabel} {guidedFix.ShiftSymbol}",
            move: firstMove is null ? null : $"{StaffName(firstMove.Staff)} {DayText.Short(ui.StartDate, firstMove.Day)}",
            wish: firstWish is null ? null : $"{StaffName(firstWish.Staff)} {DayText.Short(ui.StartDate, firstWish.Day)}",
            relax: relax0 is null ? null : NextActionGuide.RelaxTargetOf(relax0.Result, ui, AnalysisView.LabelOf) is { } rt ? $"{rt.Name} {rt.Span}" : null,
            tour: tourNext);
        var wishLabel = AnalysisTriage.HomeTargetLabel(AnalysisTriage.HomeWishButton, nextTarget, null);
        var hardNow = AnalysisTriage.HardText(ui.Breakdown, ui.BestHard);
        if (kind == HomePlanKind.Running)
        {
            bg = "MagiPrimaryContainerBrush"; fg = "MagiOnPrimaryContainerBrush";
            sentence = ""; bigLabel = ""; bigEnabled = false; helperLabel = null;
            _bigAction = () => { }; _helperAction = () => { };
        }
        else if (kind == HomePlanKind.Make)
        {
            bg = "MagiPrimaryContainerBrush"; fg = "MagiOnPrimaryContainerBrush";
            sentence = "";
            bigLabel = "勤務表をつくる"; bigEnabled = true;
            helperLabel = "希望と期間の制約で下書きをつくる";
            _bigAction = _vm.RunV6FullOptimize; _helperAction = () => _vm.GenerateSmartInitial();
        }
        else if (kind == HomePlanKind.Draft)
        {
            bg = "MagiPrimaryContainerBrush"; fg = "MagiOnPrimaryContainerBrush";
            sentence = CellSheetLogic.HomeDraftStatus(hardNow, ui.BestHard);
            bigLabel = "勤務表をつくる"; bigEnabled = true; helperLabel = CellSheetLogic.HomeScheduleHelper;
            _bigAction = _vm.RunV6FullOptimize; _helperAction = () => _window.SelectTab("schedule");
        }
        else if (kind == HomePlanKind.PreDist)
        {
            bg = "MagiTertiaryContainerBrush"; fg = "MagiOnTertiaryContainerBrush";
            sentence = "";
            // [Android 3.509.4/3.510.3 同期] 前後比較（変更人数・セル数・希望充足・個人回数・族別の増減）の行は主ボタンの下。
            body = ui.RunSummary is { } rs ? rs.Line() + "\n" + rs.FamilyLine(k => AnalysisTriage.UnitOf(k), AnalysisView.LabelOf) : null;
            note = ui.ImpossibleWishCount > 0 ? $"担当外の希望が {ui.ImpossibleWishCount} 件あります。" : null;
            bigLabel = CellSheetLogic.HomePreDistButton; bigEnabled = true; helperLabel = CellSheetLogic.HomeScheduleHelper;
            _bigAction = () => _ = ShowPreDistributionAsync(); _helperAction = () => _window.SelectTab("schedule");
        }
        else if (kind == HomePlanKind.WishInfeasible)
        {
            // 重複除去の前で決める（S5a の行に吸収された S5b の人も数える）。例の日も希望で固定された人がいる日から。
            var pinnedDay = shortfalls.FirstOrDefault(s => s.WishPinned.Count > 0)?.DayLabel;
            var pinnedLanding = shortfalls.FirstOrDefault(s => s.WishPinned.Count > 0) is { } pinned ? GuidedFixRules.LandingFor(pinned) : null;
            bg = "MagiErrorContainerBrush"; fg = "MagiOnErrorContainerBrush";
            sentence = "いまの希望のままでは、ここは埋められません。" + (pinnedDay is null ? "" : $"（例：{pinnedDay}）");
            bigLabel = wishLabel; bigEnabled = true; helperLabel = "データを見直す";
            _bigAction = () => _ = ShowWishConflictsAsync(); _helperAction = () => GoEditLandingFrom(pinnedLanding, new EditReturn("直し方", EditReturn.Guided));
        }
        else if (kind == HomePlanKind.DataInfeasible)
        {
            bg = "MagiErrorContainerBrush"; fg = "MagiOnErrorContainerBrush";
            sentence = "このデータでは、ここは埋められません。" + (worstDay is null ? "" : $"（例：{worstDay}）");
            bigLabel = "データを見直す"; bigEnabled = true; helperLabel = "未充足のまま書き出す";
            var infeasibleLanding = shortfalls.FirstOrDefault(s => s.Verdict == CoverageVerdict.Infeasible) is { } inf ? GuidedFixRules.LandingFor(inf) : null;
            _bigAction = () => GoEditLandingFrom(infeasibleLanding, new EditReturn("直し方", EditReturn.Guided)); _helperAction = () => _ = ShowPreDistributionAsync();
        }
        else
        {
            // [Android 3.612.0 思考誘導S0/S4] 未完成は「足りる？→必須を減らす1手ある？→下限の見込み？→希望が関わる？」の順に主ボタンを1つだけ出す。
            bg = "MagiWarnContainerBrush"; fg = "MagiOnWarnContainerBrush";
            helperLabel = null; _helperAction = () => { };
            if (kind == HomePlanKind.GuidedFix && shortage is not null)
            {
                sentence = shortage.Headline;
                bigLabel = AnalysisTriage.HomeTargetLabel("直し方を見る", nextTarget, null); bigEnabled = true;
                _bigAction = () => _ = ShowGuidedFixAsync();
            }
            else if (kind == HomePlanKind.ApplyMove)
            {
                // [3.643.0] 旧「AIの解決提案」をここへ統合: 手の内容（本文）・効果（注記）。補助は確認の画面を開くだけ。
                var top = ui.FixSuggestions.First(fs => fs.DeltaHard < 0);
                var (hardLine, caution) = NextActionGuide.FixImpactLines(top, AnalysisView.LabelOf);
                // 必須の変化（族ごと）と増える要調整だけ（件・回・人・pt を 1 つの合計に足さない＝統合仕様 INV-07）。
                sentence = CellSheetLogic.HomeFixHeadline(hardNow, CellSheetLogic.TopFixResolvedLabels(ui));
                body = FixOutcomeText.FixDisplayLabel(top.Label);
                note = (CellSheetLogic.HardChangeLine(top.Diff, AnalysisView.LabelOf) ?? hardLine) + (caution is null ? "" : "\n" + caution);
                bigLabel = AnalysisTriage.HomeTargetLabel("直す1手を見る", nextTarget, null); bigEnabled = true;
                _bigAction = () => _window.SelectTab("analysis");
                helperLabel = CellSheetLogic.ReviewChangeButton; _helperAction = () => _vm.PreviewFixSuggestion(top, globalPolish: true);   // 2 セル以上は当てる前に一覧（3.646.0）
            }
            else if (kind == HomePlanKind.Searching)
            {
                sentence = "直し方を探しています…";
                bigLabel = ""; bigEnabled = false;
                _bigAction = () => { };
            }
            else if (kind == HomePlanKind.Relax && relax0 is { } relax)
            {
                // [S6 §2.1] 必須違反の一部が利用者自身の設定（上限 0）で塞がれているときだけ、希望の段より先に出す。
                var t = NextActionGuide.RelaxCardTextOf(relax.Result, ui, AnalysisView.LabelOf);
                sentence = t.Headline; body = t.Body; note = t.Note;
                bigLabel = "緩める候補を見る"; bigEnabled = true;
                _bigAction = () => _ = ShowRelaxTrialAsync();
                if (!cands.IsEmpty) { helperLabel = "ぶつかっている希望を見る"; _helperAction = () => _ = ShowWishConflictsAsync(); }
            }
            else if (kind == HomePlanKind.WishFloor)
            {
                // S6 の判定が済むまでは「下限」と言わない（設定を緩めれば減るかもしれない）。
                sentence = ui.RelaxSearching ? "" : "これ以上は減らせない見込みです";
                bigLabel = wishLabel; bigEnabled = true;
                _bigAction = () => _ = ShowWishConflictsAsync();
                helperLabel = "このまま書き出す"; _helperAction = () => _ = ShowPreDistributionAsync();
            }
            else if (kind == HomePlanKind.Wishes)
            {
                sentence = "希望とルールがぶつかっています";
                bigLabel = wishLabel; bigEnabled = true;
                _bigAction = () => _ = ShowWishConflictsAsync();
            }
            else
            {
                sentence = nextTarget ?? "";
                bigEnabled = true;
                // [UI-S1] 次にやることの先頭があれば主は「1を開く（名前の種類）」＝そのセルのシート（Android 3.727.10）。
                if (NextItemsOf(ui).FirstOrDefault() is { } first)
                {
                    bigLabel = CellSheetLogic.HomeOpenFirstLabel(first, labelOf: AnalysisView.LabelOf);
                    _bigAction = () => _window.OpenCellSheet(first.Cell.I, first.Cell.J);
                }
                else
                {
                    bigLabel = CellSheetLogic.HomeListButton;
                    _bigAction = () => _window.SelectTab("analysis");
                }
            }
        }

        NextActionCard.Background = BrushOf(bg);
        var fgBrush = _cardFg = BrushOf(fg);
        var sections = CellSheetLogic.HomeCardSectionsOf(hp, ui);
        bool Has(HomeSection sec) => sections.Contains(sec);
        static Visibility Vis(bool v) => v ? Visibility.Visible : Visibility.Collapsed;
        var savedLine = ui.Running ? null : _vm.CsvSavedLine();
        // [3.645.0/仕様 5.3] 相談中の件数（未確認事項）。完成の見出しは変えず、書き出しも止めない。
        // [3.712.0] 実行中も相談の 1 行は出す（一覧のカードは終わってから。Android と同じ）。
        var consultLine = ConsultList.Line(ui.Consults);
        var saveFailed = ui.SaveState == SaveState.Failed;
        var statusLines = CellSheetLogic.HomeStatusLines(kind, sentence, consultLine, savedLine, saveFailed);

        // CREATION: 作成の完了（見出しと同じ対象なら完了の 1 行だけ）。保存の失敗は状態の行へ（SF-1）。
        CreationHost.Visibility = Vis(Has(HomeSection.Creation));
        var creationLines = Has(HomeSection.Creation) ? CellSheetLogic.CreationTopLines(nextTarget, ui.KeptPrevious, headlineTarget: nextTarget) : Array.Empty<string>();
        if (!PanelCache.Same(CreationHost, $"{FgSig(fgBrush)}|{string.Join("\n", creationLines)}"))
        {
            CreationHost.Children.Clear();
            foreach (var l in creationLines)
                CreationHost.Children.Add(new TextBlock { Text = l, TextWrapping = TextWrapping.Wrap, Foreground = fgBrush, Style = StyleOf("MagiBodyMediumTextStyle") });
        }

        HeadlineText.Visibility = Vis(Has(HomeSection.Headline));
        HeadlineText.Text = CellSheetLogic.HomeHeadline(kind);
        HeadlineText.Foreground = fgBrush;

        // BADGES: 札は見出しと同じ語で検査の結果だけを言う（「完成」とは言わない＝人の確認と分ける）。件と人は足さない（INV-07）。
        BadgeHost.Visibility = Vis(Has(HomeSection.Badges));
        if (Has(HomeSection.Badges) && !PanelCache.Same(BadgeHost, CellSheetLogic.HomeHardPill(ui.BestHard, hardNow)))
        {
            BadgeHost.Children.Clear();
            var badgeColor = ColorHex.Parse(MagiAccent.Orange, Colors.Gray);
            foreach (var b in new[] { CellSheetLogic.HomeHardPill(ui.BestHard, hardNow) })
            {
                BadgeHost.Children.Add(new Border
                {
                    Background = new SolidColorBrush(badgeColor), CornerRadius = (CornerRadius)Application.Current.Resources["MagiCornerLG"], Padding = new Thickness(10, 3, 10, 3),
                    Child = new TextBlock { Text = b, Style = StyleOf("MagiLabelMediumTextStyle"), FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = new SolidColorBrush(ReadableOn(badgeColor)) },
                });
            }
        }

        // STATUS: 2 行まで。先頭は必須ありの段だけ大きく。作成直後の自動探索はカードの中の文字ボタンで止める（下部バーは外枠のまま。3.402.0 の止められる性質は保つ）。
        StatusHost.Visibility = Vis(Has(HomeSection.Status) && (statusLines.Count > 0 || kind == HomePlanKind.Searching));
        if (!Has(HomeSection.Status)) { StatusHost.Children.Clear(); PanelCache.Forget(StatusHost); }
        else if (!PanelCache.Same(StatusHost, $"{FgSig(fgBrush)}|{kind}|{ui.Running}|{saveFailed}|{string.Join("\n", statusLines)}"))
        {
            StatusHost.Children.Clear();
            // 段の 1 文は大きく、保存の失敗の行（段に関係なく先頭）は本文の太字。
            var lead = -1;
            for (var i = 0; i < statusLines.Count; i++) if (statusLines[i] != CellSheetLogic.HomeSaveFailedLine) { lead = i; break; }
            for (var i = 0; i < statusLines.Count; i++)
            {
                var line = new TextBlock { Text = statusLines[i], TextWrapping = TextWrapping.Wrap, Foreground = fgBrush, Style = StyleOf(i == lead && kind != HomePlanKind.PreDist ? "MagiTitleMediumTextStyle" : "MagiBodyMediumTextStyle") };
                if (statusLines[i] == CellSheetLogic.HomeSaveFailedLine) line.FontWeight = Microsoft.UI.Text.FontWeights.Bold;
                // 探索中の状態の行は読み上げる（Android 3.719.0）。
                if (ui.Running) Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(line, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
                StatusHost.Children.Add(line);
            }
            if (saveFailed)
            {
                var retry = new Button { Content = CellSheetLogic.SaveRetryButton, MinHeight = 48, Foreground = fgBrush, BorderBrush = fgBrush, BorderThickness = new Thickness(1), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
                retry.Click += (_, _) => _vm.RetrySave();
                StatusHost.Children.Add(retry);
            }
            // 探索を止めるのは下部バーの［やめる］だけ（カードに同じボタンを重ねない）。
        }

        // NEXT_ITEMS: 必須違反の上位 3 件（Android 3.727.9、画面案）。押すとそのセルのシート、最後の行は問題一覧。
        var nextItems = Has(HomeSection.NextItems) ? NextItemsOf(ui) : Array.Empty<HomeNextItem>();
        NextItemsHost.Visibility = Vis(nextItems.Count > 0);
        if (!PanelCache.Same(NextItemsHost, $"{FgSig(fgBrush)}|{string.Join("\n", nextItems)}"))
        {
            NextItemsHost.Children.Clear();
            if (nextItems.Count > 0) RenderNextItems(nextItems, fgBrush);
        }

        // PROGRESS: 何をしているかの語を先頭に。ProgressSummary（改善率/残り時間/探索数）はそのまま。
        ProgressRow.Visibility = Vis(Has(HomeSection.Progress));
        ProgressSpinner.IsActive = ui.Running;
        // [Android 3.727.1・iOS の時計] 回り続ける印でなく、予算＋後処理の枠に対する経過の輪（「残り M:SS」と同じ枠）。
        ProgressSpinner.IsIndeterminate = false;
        ProgressSpinner.Value = 100.0 * CellSheetLogic.RunProgressFraction(ui.BudgetSec, ui.ElapsedMs);
        ProgressSpinner.Foreground = fgBrush;
        ProgressText.Text = ui.Running ? $"勤務表を組んでいます ・ {CellSheetLogic.ProgressSummary(ui)}" : "";
        ProgressText.Foreground = fgBrush;
        RunningConsultRow.Visibility = Vis(Has(HomeSection.Progress) && consultLine is not null);
        RunningConsultText.Text = consultLine ?? "";
        RunningConsultText.Foreground = fgBrush;
        SurfaceText.Set(RunningConsultOpen, ConsultList.ListOpen, fgBrush);

        BigButton.Visibility = Vis(Has(HomeSection.Primary) && bigEnabled);
        if (BigButton.Content is not TextBlock { } bigText || bigText.Text != bigLabel)
            BigButton.Content = new TextBlock { Text = bigLabel, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
        var sameNotice = Has(HomeSection.Primary) ? _vm.SameResultNoticeNow() : null;
        SameResultText.Text = sameNotice ?? "";
        SameResultText.Foreground = fgBrush;
        SameResultText.Visibility = Vis(sameNotice is not null);
        BigButton.IsEnabled = editable;
        // HELPER: 段に補助が無ければ「表で全体を見る」。
        HelperButton.Visibility = Vis(Has(HomeSection.Helper));
        SurfaceText.Set(HelperButton, helperLabel ?? CellSheetLogic.HomeScheduleHelper, fgBrush);
        if (helperLabel is null) _helperAction = () => _window.SelectTab("schedule");
        HelperButton.IsEnabled = editable;
        OthersButton.Visibility = Vis(Has(HomeSection.Others));
        SurfaceText.Set(OthersButton, CellSheetLogic.HomeOthersButton, fgBrush);

        BodyText.Visibility = Vis(body is not null);
        BodyText.Text = body ?? "";
        BodyText.Foreground = fgBrush;
        NoteText.Visibility = Vis(note is not null);
        NoteText.Text = note ?? "";
        NoteText.Foreground = fgBrush;
        // [S5 §9] 直近の「希望を外して再作成」の結果（VM が鮮度を照合済み）。
        var outcomeLine = ui.Running ? null : _vm.FixOutcomeLine(AnalysisView.LabelOf) ?? _vm.WishCancelOutcomeLine() ?? _vm.RelaxDoneLine();
        OutcomeText.Visibility = Vis(outcomeLine is not null);
        OutcomeText.Text = outcomeLine ?? "";
        OutcomeText.Foreground = fgBrush;
        // 勤務表 CSV の保存状態は直した結果の行とは別に出す（3.646.0 B03）。状態の行に出したときは繰り返さない。
        var showSaved = savedLine is not null && !statusLines.Contains(savedLine);
        SavedText.Visibility = Vis(showSaved);
        SavedText.Text = savedLine ?? "";
        SavedText.Foreground = fgBrush;
        // [3.643.0] 探索がどう終わったか（停滞で早く終えた理由・残る必須の性質）。内部名は出さない（StopExplanation）。次の一手は主ボタンが言う。
        var stopLine = ui.HasResult && !ui.Running && ui.StopSummary is { } stopSum && StopExplanation.Of(stopSum, ui.Breakdown) is { } se ? se.Line : null;
        StopText.Visibility = Vis(stopLine is not null);
        StopText.Text = stopLine ?? "";
        StopText.Foreground = fgBrush;
        var relaxFailed = !ui.RelaxSearching && ui.BestHard > 0 && _vm.RelaxFailed();
        var relaxStopped = relaxFailed || (!ui.RelaxSearching && ui.BestHard > 0 && _vm.RelaxStopped());
        RelaxSearchRow.Visibility = Vis(!ui.Running && (ui.RelaxSearching || relaxStopped));
        RelaxSearchText.Text = relaxFailed ? NextActionGuide.RelaxFailedText : relaxStopped ? NextActionGuide.RelaxStoppedText : NextActionGuide.RelaxSearchingText;
        SurfaceText.Set(RelaxStopButton, relaxStopped ? NextActionGuide.RelaxRetryLabel : "やめる", fgBrush);
        RelaxSearchText.Foreground = fgBrush;
        DetailHost.Visibility = Vis(Has(HomeSection.Detail) && (body is not null || note is not null || outcomeLine is not null || showSaved || stopLine is not null || RelaxSearchRow.Visibility == Visibility.Visible));

        // SATISFACTION: [3.480.0] 文言（正直さ）は変えず「でき具合：N%（残りM件）」＋バー。[3.483.0 H-2] 必須0のときは残りの単位を調整件数へ。
        SatisfactionHost.Visibility = Vis(Has(HomeSection.Satisfaction));
        // [Android 3.727.162] 同じ 1 文を「語・大きい数字・単位」に分けて描く（文言と数は同じ。読み上げは 1 文のまま）。残りの括弧は次の行。
        var remainingLabel = AnalysisTriage.HomeRemainingLabel(ui.BestHard, shortDays, ui.Breakdown, ui.HardWishConflict);
        ResolveText.Inlines.Clear();
        ResolveText.Inlines.Add(new Run { Text = "でき具合：" });
        var satNumber = new Run { Text = $"{ui.Satisfaction}", FontSize = 40 };
        Typography.SetNumeralAlignment(satNumber, FontNumeralAlignment.Tabular);
        ResolveText.Inlines.Add(satNumber);
        ResolveText.Inlines.Add(new Run { Text = "%", FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        ResolveText.Inlines.Add(new LineBreak());
        ResolveText.Inlines.Add(new Run { Text = $"（{remainingLabel}）" });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ResolveText, $"でき具合：{ui.Satisfaction}%（{remainingLabel}）");
        ResolveText.Foreground = fgBrush;
        ResolveBar.Value = System.Math.Clamp(ui.Satisfaction, 0, 100);
        ResolveBar.Foreground = fgBrush;
        SoftNoteText.Visibility = Vis(ui.BestHard > 0L);
        SoftNoteText.Text = CellSheetLogic.HomeSoftNote;
        SoftNoteText.Foreground = fgBrush;

        // INFO: [UI-S1] まれな操作（でき具合の意味・下書きから作り直す）は「…」の中。説明の文は 1 文字も変えない。
        InfoHost.Visibility = Vis(Has(HomeSection.Info));
        MoreButton.Foreground = fgBrush;
        RedraftItem.IsEnabled = editable;
        DetailText.Visibility = Vis(_detailOpen);
        DetailText.Foreground = fgBrush;
    }

    /// <summary>
    /// [phase9 #3] 途中経過（Kotlin原本 <c>LiveScheduleCard</c>）。実行中に <see cref="UiState.LiveSchedule"/> が
    /// 届くたびに色タイルの盤面を描き、前回から変わったセルを赤枠で示す。開いているときだけ描く。
    /// </summary>
    private void RenderLive(UiState ui)
    {
        var cur = ui.LiveSchedule;
        if (!ui.Running || cur.Count == 0)
        {
            LiveCard.Visibility = Visibility.Collapsed;
            LiveGridHost.Children.Clear();
            _livePrev = null;
            return;
        }
        LiveCard.Visibility = Visibility.Visible;
        LiveToggle.Content = _liveOpen ? "途中経過を隠す" : "途中経過を見る";
        LivePanel.Visibility = _liveOpen ? Visibility.Visible : Visibility.Collapsed;
        if (!_liveOpen) return;
        if (ReferenceEquals(_livePrev, cur) && LiveGridHost.Children.Count > 0) return;

        var changed = new HashSet<(int, int)>();
        var prev = _livePrev;
        if (prev is not null && prev.Count == cur.Count)
        {
            for (var i = 0; i < cur.Count; i++)
            {
                if (prev[i].Count != cur[i].Count) continue;
                for (var j = 0; j < cur[i].Count; j++) if (prev[i][j] != cur[i][j]) changed.Add((i, j));
            }
        }
        _livePrev = cur;
        LiveCaption.Text = $"状態遷移  赤枠＝今回変化 ({changed.Count})";
        var rest = BrushOf("MagiSurfaceVariantBrush");
        var err = BrushOf("MagiErrorBrush");
        // 形が同じなら既存のタイルの色と枠だけ書き換える（毎回 930 個を作り直すと途中経過がちらついていた）。
        var reuse = LiveGridHost.Children.Count == cur.Count;
        for (var i = 0; reuse && i < cur.Count; i++)
            reuse = LiveGridHost.Children[i] is StackPanel r0 && r0.Children.Count == cur[i].Count;
        if (!reuse) LiveGridHost.Children.Clear();
        for (var i = 0; i < cur.Count; i++)
        {
            var row = reuse ? (StackPanel)LiveGridHost.Children[i] : new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1 };
            for (var j = 0; j < cur[i].Count; j++)
            {
                var k = cur[i][j];
                var hex = k >= 0 && k < ui.ShiftColorHex.Count ? ui.ShiftColorHex[k] : null;
                var tile = reuse ? (Border)row.Children[j] : new Border { Width = 11, Height = 11, CornerRadius = new CornerRadius(2) };
                tile.Background = k < 0 ? rest : SolidBrushes.Of(ColorHex.Parse(hex, Colors.Transparent));
                var mark = changed.Contains((i, j));
                tile.BorderBrush = mark ? err : null;
                tile.BorderThickness = new Thickness(mark ? 2 : 0);
                if (!reuse) row.Children.Add(tile);
            }
            if (!reuse) LiveGridHost.Children.Add(row);
        }
    }

    private void OnLiveToggleClick(object sender, RoutedEventArgs e)
    {
        _liveOpen = !_liveOpen;
        _livePrev = null;
        Render();
    }

    /// <summary>白文字のコントラストが 4.5:1 に届かない地色では黒文字にする（Kotlin原本 <c>ensureReadable</c>）。</summary>
    private static Windows.UI.Color ReadableOn(Windows.UI.Color bg)
    {
        static double Lin(byte c) { var v = c / 255.0; return v <= 0.03928 ? v / 12.92 : System.Math.Pow((v + 0.055) / 1.055, 2.4); }
        var lum = 0.2126 * Lin(bg.R) + 0.7152 * Lin(bg.G) + 0.0722 * Lin(bg.B);
        return (1.05 / (lum + 0.05)) >= 4.5 ? Colors.White : Colors.Black;
    }

    private void OnDetailToggleClick(object sender, RoutedEventArgs e)
    {
        _detailOpen = !_detailOpen;
        Render();
    }

    private void OnBigClick(object sender, RoutedEventArgs e) => _bigAction();

    private void OnOthersClick(object sender, RoutedEventArgs e) => _window.SelectTab("analysis");

    private void OnStopRelaxClick(object sender, RoutedEventArgs e)
    {
        if (_vm.Ui.RelaxSearching) _vm.CancelRelaxTrial();
        else _vm.RetryRelaxTrial();
    }

    /// <summary>[S6] 設定を緩める候補の承認フロー R1〜R5（Kotlin <c>RelaxTrialDialog</c>、<c>docs/s6_relax_trial.md</c> §5・§15）。盤面は見せず手順を言葉で出し、承認して押したときだけ当てる。
    /// 確定の前に全部の変更（設定・手順の全セル）を読める＝窓の外の手も畳むだけで隠さない。</summary>
    internal async Task ShowRelaxTrialAsync((int I, int J)? from = null)
    {
        _vm.OpenRelaxFlow();
        var panel = new StackPanel { Spacing = 4, MinWidth = 360 };
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Content = new ScrollViewer { Content = panel, MaxHeight = 420 } };
        var reasonBox = new TextBox { Header = "承認の理由（必須）", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
        TextBlock Line(string text, double size = 14, bool dim = false, bool bold = false) => new()
        {
            Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Opacity = dim ? 0.8 : 1.0,
            FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
        };
        TextBlock Live(TextBlock x)
        {
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(x, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
            return x;
        }
        void Fold(string label, IEnumerable<UIElement> items)
        {
            var body = new StackPanel { Spacing = 4, Visibility = Visibility.Collapsed };
            foreach (var x in items) body.Children.Add(x);
            var b = new HyperlinkButton { Content = label, MinHeight = 44, Padding = new Thickness(0) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(b, "閉じています");
            b.Click += (_, _) =>
            {
                var open = body.Visibility != Visibility.Visible;
                body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(b, open ? "開いています" : "閉じています");
            };
            panel.Children.Add(b);
            panel.Children.Add(body);
        }
        void Render()
        {
            panel.Children.Clear();
            var f = _vm.Ui.RelaxFlow;
            var token = _vm.RelaxTrialFor();
            var t = token is null ? null : NextActionGuide.RelaxTrialTextOf(token.Result, _vm.Ui, AnalysisView.LabelOf);
            var step = f is null ? RelaxApproval.Step.R4 : f.Step;
            if (t is null && step is RelaxApproval.Step.R1 or RelaxApproval.Step.R2 or RelaxApproval.Step.R3) step = RelaxApproval.Step.R4;
            IEnumerable<UIElement> Values() => t is null ? Array.Empty<UIElement>() : t.PrerequisiteRows.Concat(t.Rows).Select(r => (UIElement)Line("・" + r));
            IEnumerable<UIElement> Moves() => t is null ? Array.Empty<UIElement>() : t.MoveLines.Concat(t.OtherMoveLines).Select(m => (UIElement)Line(m));
            dialog.Title = step switch
            {
                RelaxApproval.Step.R1 => t?.DialogTitle ?? "試算結果の確認",
                RelaxApproval.Step.R2 => "変更内容の確認",
                RelaxApproval.Step.R3 => "承認",
                RelaxApproval.Step.R4 => "終了",
                _ => "反映しました",
            };
            // [Android 3.704.0 G-3] 主ボタンはスクロールの外（PrimaryButtonText）に置き、塗りは状態ごとに 1 つ（INV-09）。
            dialog.PrimaryButtonText = "";
            dialog.CloseButtonText = RelaxApproval.Close;
            dialog.DefaultButton = ContentDialogButton.Close;
            switch (step)
            {
                case RelaxApproval.Step.R1:
                    panel.Children.Add(Line(RelaxApproval.ReadOnlyHead, bold: true));
                    panel.Children.Add(Line(t!.HardLine, bold: true));
                    panel.Children.Add(Line(NextActionGuide.RelaxSetHead, bold: true));
                    foreach (var x in Values()) panel.Children.Add(x);
                    panel.Children.Add(Line($"試算 {f!.TrialId}・データ {f.Fingerprint}", dim: true));
                    var cond = new List<UIElement> { Line(NextActionGuide.RelaxWishLine), Line(t.ScaleLine, dim: true) };
                    if (t.PrerequisiteRows.Count > 0) cond.Add(Line(NextActionGuide.RelaxPrereqWhy, dim: true));
                    cond.Add(Line(t.Lead));
                    cond.Add(Line(t.SolveNote, dim: true));
                    if (t.KeepNote is { } keep) cond.Add(Line(keep, dim: true));
                    Fold("試算の条件", cond);
                    Fold("手順（勤務表への当て方）", Moves());
                    panel.Children.Add(Line(RelaxApproval.NotApprovalNote, dim: true));
                    dialog.PrimaryButtonText = RelaxApproval.ToReview;
                    break;
                case RelaxApproval.Step.R2:
                    panel.Children.Add(Line(NextActionGuide.RelaxSetHead + "（変更前→変更後）", bold: true));
                    foreach (var x in Values()) panel.Children.Add(x);
                    var scale = t!.ScaleLine;
                    panel.Children.Add(Line($"勤務表に当てる手順（{(scale.Contains('、') ? scale[(scale.IndexOf('、') + 1)..] : scale)}）", bold: true));
                    foreach (var x in Moves()) panel.Children.Add(x);
                    panel.Children.Add(Line(t!.HardLine, bold: true));
                    panel.Children.Add(Line(t.SolveNote));
                    if (t.KeepNote is { } keep2) panel.Children.Add(Line(keep2, dim: true));
                    panel.Children.Add(Line("値はここでは変えられません。変えるときはもう一度試算してください。", dim: true));
                    panel.Children.Add(Line("元に戻すで設定と勤務表をまとめて戻せます。", dim: true));
                    dialog.PrimaryButtonText = RelaxApproval.ToApproval;
                    dialog.CloseButtonText = RelaxApproval.Decline;
                    break;
                case RelaxApproval.Step.R3:
                    panel.Children.Add(reasonBox);
                    panel.Children.Add(Line(RelaxApproval.ApproverLine, dim: true));
                    panel.Children.Add(Line("理由と変更は操作ログに残ります。", dim: true));
                    dialog.PrimaryButtonText = RelaxApproval.Approve;
                    dialog.CloseButtonText = RelaxApproval.Decline;
                    break;
                case RelaxApproval.Step.R4:
                    panel.Children.Add(Live(Line(RelaxApproval.TextOf(f?.End ?? RelaxApproval.EndReason.Stale), bold: true)));
                    if (f?.Detail is { } d) panel.Children.Add(Line(d));
                    panel.Children.Add(Line(RelaxApproval.UnchangedLine, dim: true));
                    break;
                default:
                    foreach (var a in f!.Applied ?? Array.Empty<string>()) panel.Children.Add(Line("・" + a));
                    panel.Children.Add(Live(Line($"反映後の確認: 必須違反 {f.PostHard}件", bold: true)));
                    panel.Children.Add(Line($"決定 {f.DecisionId ?? "-"}・{RelaxApproval.ApproverLine}", dim: true));
                    panel.Children.Add(Line(RelaxApproval.RebuildNote, dim: true));
                    panel.Children.Add(Line("元に戻すで設定と勤務表をまとめて戻せます。", dim: true));
                    break;
            }
            if (dialog.PrimaryButtonText.Length > 0) dialog.DefaultButton = ContentDialogButton.Primary;
            dialog.IsPrimaryButtonEnabled = !_vm.Ui.Running && (step != RelaxApproval.Step.R3
                || (f!.PressedId is null && RelaxApproval.CanApprove(reasonBox.Text, token?.Result, token is not null)));
        }
        reasonBox.TextChanged += (_, _) =>
        {
            var token = _vm.RelaxTrialFor();
            dialog.IsPrimaryButtonEnabled = !_vm.Ui.Running && _vm.Ui.RelaxFlow is { Step: RelaxApproval.Step.R3, PressedId: null }
                && RelaxApproval.CanApprove(reasonBox.Text, token?.Result, token is not null);
        };
        dialog.PrimaryButtonClick += (_, a) =>
        {
            a.Cancel = true;
            if (_vm.Ui.RelaxFlow?.Step == RelaxApproval.Step.R3)
            {
                dialog.IsPrimaryButtonEnabled = false;
                _vm.ApproveRelax(reasonBox.Text);
            }
            else _vm.RelaxFlowNext();
            Render();
        };
        dialog.CloseButtonClick += (_, a) =>
        {
            if (_vm.Ui.RelaxFlow?.Step is RelaxApproval.Step.R2 or RelaxApproval.Step.R3)
            {
                a.Cancel = true;
                _vm.RelaxFlowDecline();
                Render();
            }
        };
        Render();
        await dialog.ShowAsync();
        var applied = _vm.Ui.RelaxFlow?.Step == RelaxApproval.Step.R5;
        _vm.CloseRelaxFlow();
        if (applied && from is { } c) _window.OpenCell(c.I, c.J);
    }

    /// <summary>[思考誘導S3→S5] 必須違反に関わる希望と、人員不足の日に別の勤務の希望がある人を並べる（Kotlin <c>WishConflictDialog</c>）。行を押すとセル、「希望を外したら？」で試算・確定（§5）。
    /// 試算の結果は VM が ctx つきで持ち、ここは組み直すたびに問い合わせる（古ければ隠す＝§8）。</summary>
    internal async Task ShowWishConflictsAsync()
    {
        var panel = new StackPanel { Spacing = 4, MinWidth = 360 };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = "ぶつかっている希望",
            Content = new ScrollViewer { Content = panel, MaxHeight = 420 },
            CloseButtonText = "閉じる", DefaultButton = ContentDialogButton.Close,
        };
        var expanded = new HashSet<(int Day, int Shift)>();
        TextBlock Small(string text, bool dim = true) =>
            new() { Text = text, FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 0, 0), Opacity = dim ? 0.8 : 1.0 };
        Button TrialButton(WishTrialRow row, bool enabled)
        {
            var b = new Button { Content = "希望を外したら？", MinHeight = 44, Margin = new Thickness(4, 0, 0, 0), IsEnabled = enabled };
            b.Click += (_, _) => _vm.StartWishTrial(row.Staff, row.Day);
            return b;
        }
        void AddRow(WishTrialRow row, UiState ui, bool keepPrimary = false)
        {
            var c3w = row.C3wLine is not null;
            // [3.712.0] 1 行目は名前と日、2 行目に短い理由（Android と同じ）。
            var label = new TextBlock { Text = CellSheetLogic.WishRowHead(row.Name, DayText.Short(ui.StartDate, row.Day)), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            // [3.696.0] 札を右に並べると名前の先頭が欠けた（Android 端末報告）＝文は全幅、札はその下。
            var content = new StackPanel { Spacing = 4 };
            content.Children.Add(label);
            content.Children.Add(new TextBlock { Text = row.C3wLine ?? row.Reason, FontSize = 14, Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
            if (row.WishOnly && !keepPrimary) content.Children.Add(AnalysisView.TagChip(NextActionGuide.WishOnlyTag, MagiAccent.Orange));
            var open = new Button { Content = content, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 44 };
            open.Click += (_, _) => { dialog.Hide(); _window.OpenCell(row.Staff, row.Day); };
            panel.Children.Add(open);
            // [3.714.0] 希望の前日の最初の行だけ主「希望のまま」（閉じる＝何も変えない、塗りは 1 つ）。
            if (keepPrimary)
            {
                var keep = new Button { Content = NextActionGuide.WishKeepButton, MinHeight = 44, Margin = new Thickness(4, 0, 0, 0), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
                keep.Click += (_, _) => dialog.Hide();
                panel.Children.Add(keep);
            }
            // [3.645.0/仕様 5.3] 本人や上長に確認してから決める＝対象と検討内容を相談中の一覧へ（取消も勤務の変更もしない）。
            var consultItem = ConsultList.Wish(row.Name, DayText.Short(ui.StartDate, row.Day),
                ui.Wishes.TryGetValue($"{row.Staff},{row.Day}", out var wk) && wk >= 0 && wk < ui.ShiftSymbols.Count ? ui.ShiftSymbols[wk] : null, row.Reason, row.Staff, row.Day,
                ConsultList.IsoDate(ui.StartDate, row.Day));
            panel.Children.Add(c3w ? ConsultButton(ui, consultItem, label: NextActionGuide.WishConsultShort, holdLabel: NextActionGuide.WishHoldShort) : ConsultButton(ui, consultItem));
            if (!row.Locked || !ui.Wishes.TryGetValue($"{row.Staff},{row.Day}", out var k))
            {
                panel.Children.Add(Small(row.Pinned ? NextActionGuide.WishTrialPinned : NextActionGuide.WishTrialNotLocked));
                return;
            }
            var canTrial = ui.WishTrialBusy is null && !ui.Running;
            switch (_vm.WishTrialFor(row.Staff, row.Day, k))
            {
                case WishTrialView.BusyView:
                    panel.Children.Add(Small("試算しています…"));
                    break;
                case WishTrialView.StaleView:
                    panel.Children.Add(Small("勤務表が変わりました。もう一度試算してください。"));
                    panel.Children.Add(TrialButton(row, canTrial));
                    break;
                case WishTrialView.Ready ready:
                    if (NextActionGuide.WishTrialText(ready.Outcome) is { } text) panel.Children.Add(Small(text, dim: false));
                    if (_vm.RelaxTrialFor() is not null && NextActionGuide.WishTrialNoGain(ready.Outcome))
                    {
                        var toRelax = new HyperlinkButton { Content = NextActionGuide.WishToRelaxLabel, MinHeight = 44, Margin = new Thickness(4, 0, 0, 0) };
                        toRelax.Click += (_, _) => { dialog.Hide(); _ = ShowRelaxTrialAsync(); };
                        panel.Children.Add(toRelax);
                    }
                    if (ready.Token.Result is not null)
                    {
                        var confirm = new Button
                        {
                            Content = "希望を外して再作成する", MinHeight = 44, Margin = new Thickness(4, 0, 0, 0),
                            Foreground = BrushOf("MagiErrorBrush"), IsEnabled = !ui.Running,
                        };
                        var token = ready.Token;
                        confirm.Click += (_, _) => { dialog.Hide(); _vm.CancelWishAndRebuild(token); };
                        panel.Children.Add(confirm);
                    }
                    break;
                default:
                    panel.Children.Add(TrialButton(row, canTrial));
                    break;
            }
        }
        void Rebuild()
        {
            panel.Children.Clear();
            var ui = _vm.Ui;
            var cands = NextActionGuide.WishTrialCandidatesOf(ui);
            if (cands.IsEmpty)
            {
                panel.Children.Add(new TextBlock { Text = "いま必須違反に関わる希望はありません。", TextWrapping = TextWrapping.Wrap });
                return;
            }
            if (_vm.WishTrialControlFor() is { } control && NextActionGuide.WishTrialKeepOnlyText(control) is { } keepOnly)
            {
                panel.Children.Add(new TextBlock { Text = keepOnly, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                var rebuild = new Button { Content = "再作成", HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 44, IsEnabled = !ui.Running };
                rebuild.Click += (_, _) => { dialog.Hide(); _vm.RunV6FullOptimize(); };
                panel.Children.Add(rebuild);
            }
            if (cands.Direct.Count > 0)
            {
                var firstC3w = cands.Direct.FirstOrDefault(r => r.C3wLine is not null);
                foreach (var row in cands.Direct) AddRow(row, ui, keepPrimary: ReferenceEquals(row, firstC3w));
            }
            if (cands.Shortfall.Count > 0)
            {
                panel.Children.Add(new TextBlock { Text = "人員不足の日に、別の勤務の希望がある人", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
                foreach (var g in cands.Shortfall)
                {
                    panel.Children.Add(new TextBlock { Text = g.Header, FontSize = 14, Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
                    var slot = (g.Day, g.Shift);
                    var rows = expanded.Contains(slot) ? g.Rows : g.Rows.Take(NextActionGuide.WishTrialGroupLimit).ToList();
                    foreach (var row in rows) AddRow(row, ui);
                    if (rows.Count < g.Rows.Count)
                    {
                        var more = new Button { Content = $"ほか {g.Rows.Count - rows.Count}人", MinHeight = 44 };
                        more.Click += (_, _) => { expanded.Add(slot); Rebuild(); };
                        panel.Children.Add(more);
                    }
                }
            }
            panel.Children.Add(new TextBlock { Text = NextActionGuide.WishKeepFooter, FontSize = 14, Opacity = 0.8, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        }
        void OnChanged(object? s, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is null or nameof(UiState.WishTrialRev) or nameof(UiState.WishTrialBusy) or nameof(UiState.Wishes)
                or nameof(UiState.Running)) Rebuild();
        }
        Rebuild();
        _vm.Ui.PropertyChanged += OnChanged;
        try { await dialog.ShowAsync(); }
        finally
        {
            // 閉じる・行を押してセルへ移る・確定、どの閉じ方でもここ 1 か所で試算を止める（§8）。
            _vm.CancelWishTrial();
            _vm.Ui.PropertyChanged -= OnChanged;
        }
    }

    /// <summary>
    /// [phase9 #24] 「なおし方を見る」（Kotlin原本 <c>GuidedFixDialog</c>、3.401.0/3.475.0）。判断は <see cref="GuidedFixPlan"/>、
    /// 候補の有効/無効は <see cref="GuidedFixFlow"/>（どちらも UI 非依存でテスト済み）。押したら押下後の再検査（<see cref="UiState.CheckRev"/>）が
    /// 反映されるまで全候補を無効にし「再検査中…」を出す。Schedule の変更だけでは再有効化しない（古い診断と新しい盤面の混在を防ぐ）。
    /// ボタンは常に「閉じる」だけ（「再作成」は下部バーに一本化）。
    /// </summary>
    internal async System.Threading.Tasks.Task ShowGuidedFixAsync()
    {
        var panel = new StackPanel { Spacing = 8, MinWidth = 360 };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Content = new ScrollViewer { Content = panel, MaxHeight = 420 },
            CloseButtonText = "閉じる", DefaultButton = ContentDialogButton.Close,
        };
        var flow = new GuidedFixFlow();
        // 9人目以降を出している枠（日, シフト）。別の枠へ移ると閉じる（Kotlin の remember(day, shift) と同じ）。
        var showAllFor = (-1, -1);
        var loggedFor = (-1, -1);   // [3.697.0] 「開く」の行を出した枠（Kotlin LaunchedEffect(day, shift)）
        var wentOn = false;   // 候補か着地を押して閉じた＝「閉じる（適用なし）」ではない
        // 原因に対応する設定へ行く。押したらダイアログを閉じてから着地する（null＝月次条件の先頭）。編集タブの先頭に「元の確認へ戻る」を出す（3.646.0 L03）。
        Button LandingButton(EditLanding? landing)
        {
            // 設定へ行くのがこの段の主操作＝塗り（H-5）。
            var b = new Button { Content = GuidedFixRules.LandingButtonLabel(landing), HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 48,
                Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            b.Click += (_, _) => { wentOn = true; dialog.Hide(); GoEditLandingFrom(landing, new EditReturn("なおし方（人員不足）", EditReturn.Guided)); };
            return b;
        }
        void Rebuild()
        {
            panel.Children.Clear();
            var ui = _vm.Ui;
            var plan = GuidedFixPlan.Build(ui.CoverageDiag);
            var target = plan.Target;
            IReadOnlyList<FixCandidate> cands = target is null ? Array.Empty<FixCandidate>() : _vm.ShortageFixCandidates(target.DayIndex, target.ShiftIndex);
            dialog.Title = plan.TitleFor(cands.Count);

            if (target is not null)
            {
                foreach (var point in FixOutcomeText.GuidedStatusPoints(target.Need, target.Got, cands.Count))
                    panel.Children.Add(new TextBlock { Text = "・" + point, FontSize = 14, TextWrapping = TextWrapping.Wrap });
                // [3.714.0] 副操作は文字ボタン（その日の希望・担当の設定へ）。
                var subRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                foreach (var (subLabel, subLanding) in new[] { (GuidedFixRules.ShortageWishButton, GuidedFixRules.ShortageWishLanding(target)), (GuidedFixRules.ShortageSkillButton, GuidedFixRules.ShortageSkillLanding()) })
                {
                    var sb = new HyperlinkButton { Content = subLabel, MinHeight = 44 };
                    sb.Click += (_, _) => { wentOn = true; dialog.Hide(); GoEditLandingFrom(subLanding, new EditReturn("なおし方（人員不足）", EditReturn.Guided)); };
                    subRow.Children.Add(sb);
                }
                panel.Children.Add(subRow);
                if (loggedFor != (target.DayIndex, target.ShiftIndex)) { loggedFor = (target.DayIndex, target.ShiftIndex); _vm.LogUi(new OpLogText.UiOp.GuidedOpen(target.DayLabel, target.ShiftSymbol, cands.Count)); }
                if (cands.Count > 0)
                {
                    // [UX監査 中5] 件数を出し、既定の8人を超えたら「すべて表示」で9人目以降も選べる。
                    var showAll = showAllFor == (target.DayIndex, target.ShiftIndex);
                    var shown = showAll ? cands.ToList() : cands.Take(GuidedFixRules.GuidedFixPreview).ToList();
                    foreach (var c in shown)
                    {
                        var fromK = c.StaffIndex < ui.Schedule.Count && target.DayIndex < ui.Schedule[c.StaffIndex].Count && ui.Schedule[c.StaffIndex][target.DayIndex] >= 0
                            ? ui.Schedule[c.StaffIndex][target.DayIndex] : (int?)null;
                        var fromSym = fromK is { } fk && fk < ui.ShiftSymbols.Count ? ui.ShiftSymbols[fk] : null;
                        var b = new Button
                        {
                            Content = new TextBlock { Text = FixOutcomeText.GuidedCandidateLabel(c.Name, target.ShiftSymbol), TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, TextAlignment = TextAlignment.Center },
                            HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 48,
                            IsEnabled = !ui.Running,
                        };
                        var i = c.StaffIndex; var day = target.DayIndex; var shift = target.ShiftIndex; var label = $"{c.Name}さんを{target.DayLabel}の「{target.ShiftSymbol}」に入れる";
                        // 押すと確認の画面へ（直接は書かない）。当てるときは指紋照合・FixApplyGate・INV-03 を通る。
                        b.Click += (_, _) =>
                        {
                            if (_vm.EditBlockedNow()) return;
                            wentOn = true;
                            dialog.Hide();
                            _vm.NoteGuidedFix(day, shift, target.DayLabel, target.ShiftSymbol);
                            _vm.PreviewShortageCandidate(i, day, shift, label);
                        };
                        panel.Children.Add(b);
                        var impact = FixOutcomeText.GuidedCandidateImpact(fromSym,
                            fromK is { } gk2 ? ui.Schedule[c.StaffIndex].Count(v => v == gk2) : 0, fromK is { } gk3 ? _vm.StaffCellLimits(c.StaffIndex, gk3).Lo : null);
                        if (impact is not null) panel.Children.Add(new TextBlock { Text = impact, FontSize = 13, Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
                    }
                    if (cands.Count > GuidedFixRules.GuidedFixPreview)
                    {
                        var toggle = new Button
                        {
                            Content = showAll ? "一部だけ表示" : $"すべて表示（ほか{cands.Count - GuidedFixRules.GuidedFixPreview}人）",
                            HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 44,
                        };
                        toggle.Click += (_, _) => { showAllFor = showAll ? (-1, -1) : (target.DayIndex, target.ShiftIndex); Rebuild(); };
                        panel.Children.Add(toggle);
                    }
                    panel.Children.Add(new TextBlock
                    {
                        Text = "押すと、当てる前に変更と影響を確認できます。入れたあとも「元に戻す」で取り消せます。",
                        FontSize = 14, Opacity = 0.8, TextWrapping = TextWrapping.Wrap,
                    });
                    // [3.645.0/仕様 5.3] だれを入れるかを相談してから決める＝対象と候補を相談中の一覧へ。
                    var consultItem = ConsultList.Shortage(target.DayLabel, target.ShiftSymbol, cands.Select(c => c.Name).ToList());
                    panel.Children.Add(ConsultButton(ui, consultItem, stretch: true));
                }
                else if (target.ChainVerified)
                {
                    // [UX監査 高1] 1人を動かすだけでは埋まらないが、複数人の入れ替えで埋まると分析が確かめた枠。
                    //   [3.644.0/UX-03] 当てる前に一覧（だれの・どの日の・何→何と必須の増減）を見せる＝MainWindow.ShowChainPreviewAsync。
                    panel.Children.Add(new TextBlock { Text = "1人を動かすだけでは埋まりません。複数人の入れ替えで埋められます。", FontSize = 14, Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
                    var chain = new Button { Content = "入れ替えの一覧と影響を見る", HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 44 };
                    chain.Click += (_, _) =>
                    {
                        dialog.Hide();
                        _vm.PrepareShortageChainFix(target.DayIndex, target.ShiftIndex, $"（玉突き）{target.DayLabel} の「{target.ShiftSymbol}」を複数人の入れ替えで埋める");
                    };
                    panel.Children.Add(chain);
                }
                else
                {
                    panel.Children.Add(new TextBlock { Text = target.Reason, Foreground = BrushOf("MagiErrorBrush"), FontSize = 14, TextWrapping = TextWrapping.Wrap });
                    panel.Children.Add(LandingButton(GuidedFixRules.LandingFor(target)));
                }
            }
            else if (plan.Infeasible.Count > 0)
            {
                panel.Children.Add(new TextBlock { Text = $"{plan.Infeasible.Select(sf => sf.DayIndex).Distinct().Count()}日 は、これ以上は自動で埋められません。", TextWrapping = TextWrapping.Wrap, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                foreach (var sf in plan.Infeasible.Take(4))
                    panel.Children.Add(new TextBlock { Text = $"・{CellSheetLogic.ShortageRowLine(sf.DayLabel, sf.ShiftSymbol, sf.Miss)}　{CellSheetLogic.ShortageRowTag(sf.Verdict == CoverageVerdict.Infeasible, sf.BlockedNow)}", FontSize = 14, Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
                panel.Children.Add(new TextBlock { Text = "担当できる職員（担当できるシフト）や希望を見直すと直せます。", FontSize = 14, Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
                panel.Children.Add(LandingButton(GuidedFixRules.LandingFor(plan.Infeasible[0])));
            }
            else if (plan.Blocked.Count > 0)
            {
                panel.Children.Add(new TextBlock { Text = $"いまの希望・担当のままでは埋められない日が {plan.Blocked.Select(sf => sf.DayIndex).Distinct().Count()}日 残っています。", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                foreach (var sf in plan.Blocked.Take(4))
                    panel.Children.Add(new TextBlock { Text = $"・{CellSheetLogic.ShortageRowLine(sf.DayLabel, sf.ShiftSymbol, sf.Miss)}　{CellSheetLogic.ShortageRowTag(sf.Verdict == CoverageVerdict.Infeasible, sf.BlockedNow)}", FontSize = 14, Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
                panel.Children.Add(new TextBlock { Text = "再作成しても同じ結果です。希望を1件調整するか（月次条件）、担当を増やしてください（年間マスター①）。", FontSize = 14, Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
                panel.Children.Add(LandingButton(plan.Blocked.Select(sf => GuidedFixRules.LandingFor(sf)).FirstOrDefault(l => l is not null)));
            }
            else
            {
                panel.Children.Add(new TextBlock { Text = "人員不足の日はなくなりました。", TextWrapping = TextWrapping.Wrap });
                if (FixOutcomeText.OtherHardAfterShortage(ui.Breakdown) is { } otherHard)
                {
                    panel.Children.Add(new TextBlock { Text = otherHard, TextWrapping = TextWrapping.Wrap });
                    // ほかの必須が残るなら巡回の先頭を開く（H-5、Kotlin onTour＝goTourItem(0)）。
                    var tour = _vm.HardViolationItemsFor(AnalysisView.LabelOf);
                    if (tour.Count > 0)
                    {
                        var tourButton = new Button
                        {
                            Content = FixOutcomeText.GuidedTourButton(tour.Count), HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 48,
                            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
                        };
                        var first = tour[0].Cell;
                        tourButton.Click += (_, _) => { wentOn = true; dialog.Hide(); _window.OpenCellSheet(first.I, first.J); };
                        panel.Children.Add(tourButton);
                    }
                }
            }
        }
        void OnChanged(object? s, PropertyChangedEventArgs e)
        {
            var rebuild = e.PropertyName switch
            {
                nameof(UiState.CheckRev) => flow.OnCheckReflected(_vm.Ui.CheckRev),
                nameof(UiState.Schedule) or nameof(UiState.CoverageDiag) => flow.OnScheduleChanged(),
                null => flow.OnCheckReflected(_vm.Ui.CheckRev),
                _ => false,
            };
            if (rebuild) Rebuild();
        }
        Rebuild();
        _vm.Ui.PropertyChanged += OnChanged;
        try { await dialog.ShowAsync(); }
        finally { flow.Close(); _vm.Ui.PropertyChanged -= OnChanged; if (!wentOn) _vm.LogUi(new OpLogText.UiOp.GuidedClose()); }
    }

    private void OnHelperClick(object sender, RoutedEventArgs e) => _helperAction();

    /// <summary>[phase9 #4] コパイロット（Kotlin原本 <c>CopilotCard</c>）。3 つの助言はどれも「あるときだけ」出す。</summary>
    private void RenderCopilot(UiState ui, bool editable)
    {
        var wish = ui.ImpossibleWishCount > 0;
        var hint = !string.IsNullOrWhiteSpace(ui.CopilotHint);
        var polish = ui.PolishExhausted && !ui.Running;
        CopilotCard.Visibility = wish || hint || polish ? Visibility.Visible : Visibility.Collapsed;
        ImpossibleWishPanel.Visibility = wish ? Visibility.Visible : Visibility.Collapsed;
        ImpossibleWishText.Text = wish ? $"⚠ 実現できない希望が {ui.ImpossibleWishCount} 件（担当外シフトなど）。配布前に見直しを。" : "";
        CopilotHintPanel.Visibility = hint ? Visibility.Visible : Visibility.Collapsed;
        CopilotHintText.Text = hint ? $"💡 {ui.CopilotHint}" : "";
        PolishPanel.Visibility = polish ? Visibility.Visible : Visibility.Collapsed;
        SoftPolishButton.IsEnabled = editable;
        SoftPolishLinkText.Text = CellSheetLogic.SoftPolishLink;
        SoftPolishNoteText.Text = CellSheetLogic.SoftPolishNote;
    }

    private void OnGoEditClick(object sender, RoutedEventArgs e) => _window.GoEditLanding(null);

    /// <summary>[UX監査 中4] 「データを見直す」の着地。原因が分かるときは対応する入口を開き（0=月次条件／2=年間マスター）、分からない（null）ときは月次条件の先頭。
    /// 呼出元 <paramref name="r"/> を渡すと編集タブの先頭に「元の確認へ戻る」が出る（3.646.0 L03）。</summary>
    private void GoEditLandingFrom(EditLanding? landing, EditReturn? r) => _window.GoEditLandingFrom(landing, r);

    /// <summary>「相談してから決める」。積んだあとは「相談中」の札＝結果を形で返す（Kotlin <c>ConsultButton</c>。ダイアログは Ui の変化で組み直るので状態が追従する。
    /// 無効ボタンの文字は状態色の基準 3:1 を割るので札にする＝ux_test_checklist A1、3.645.2）。
    /// 隣の［保留する］は相談に回さず未解決のまま積む（札は「保留中」）。</summary>
    private FrameworkElement ConsultButton(UiState ui, ConsultItem item, bool stretch = false, string? label = null, string? holdLabel = null)
    {
        if (ConsultList.Match(ui.Consults, item) is { } m) return ConsultedChip(m);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 0, 0) };
        if (stretch) row.HorizontalAlignment = HorizontalAlignment.Stretch;
        var b = new HyperlinkButton { Content = label ?? ConsultList.Button, MinHeight = 44 };
        b.Click += (_, _) => _vm.AddConsult(item);
        var h = new HyperlinkButton { Content = holdLabel ?? ConsultList.HoldButton, MinHeight = 44 };
        h.Click += (_, _) => _vm.AddConsult(item with { Held = true });
        row.Children.Add(b);
        row.Children.Add(h);
        return row;
    }

    /// <summary>[3.696.0] 「相談中／保留中」の札と、その隣の「取り消す」（積んだ直後の押し間違いを戻せる。Kotlin <c>ConsultButton(onUndo)</c>）。</summary>
    internal FrameworkElement ConsultedChip(ConsultItem m)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var chip = AnalysisView.TagChip(m.Held ? ConsultList.HeldLabel : ConsultList.Done, MagiAccent.Orange);
        chip.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(chip);
        var undo = new HyperlinkButton { Content = ConsultList.UndoButton, MinHeight = 44 };
        undo.Click += (_, _) => _vm.CancelConsult(m);
        row.Children.Add(undo);
        return row;
    }

    // 希望の編集は月次条件＝編集タブの今の入口に任せない。
    private void OnEditWishesClick(object sender, RoutedEventArgs e) => _window.OpenEditDoor(0);

    private async void OnEmptyOpenClick(object sender, RoutedEventArgs e) => await _window.OpenDataAsync();

    private async void OnEmptySampleClick(object sender, RoutedEventArgs e) => await _window.LoadFixtureAsync();

    /// <summary>空から作る。未読込なので確認ダイアログは出さず（失うものが無い）、年間マスターを整える編集タブへ送る。</summary>
    private void OnEmptyNewClick(object sender, RoutedEventArgs e)
    {
        _vm.InitBlankState();
        _window.SelectTab("edit");
    }

    /// <summary>不足・過剰の各節に出す枠数の上限（Kotlin原本 CoverageDiagnosisCard の take(6) と同じ）。</summary>
    private const int MaxCoverageSlots = 6;

    /// <summary>担当追加の案の表示上限（Kotlin原本の take(4) と同じ）。</summary>
    private const int MaxRelaxations = 4;

    /// <summary>
    /// [phase9 #1] Kotlin原本 <c>CoverageDiagnosisCard</c> の逐語移植（見出しの場合分け=3.344.0、主因=3.406.0）。
    /// 過剰枠の「希望固定N人」は <see cref="CoverageSurplus.PinnedStaff"/> を名指しし、ボタン 1 つで
    /// <see cref="MagiViewModel.RemoveWish"/>（その職員のその日の希望を消す＝データ修正の導線、3.492.0）。
    /// </summary>
    private void RenderCoverage(UiState ui, bool editable)
    {
        var diag = ui.CoverageDiag;
        if (diag is null || (!diag.HasShortage && !diag.HasSurplus))
        {
            CoveragePanel.Visibility = Visibility.Collapsed;
            ShortageListHost.Children.Clear();
            RelaxationListHost.Children.Clear();
            SurplusListHost.Children.Clear();
            return;
        }
        CoveragePanel.Visibility = Visibility.Visible;
        RenderShortage(diag);
        RenderSurplus(ui, diag, editable);
        Disclosure.Set(CoverageDetailsToggle, CellSheetLogic.DiagDetailsLabel, _coverageDetails);
    }

    /// <summary>[3.712.0] 行は事実と札だけ。見出しの長い説明と行ごとの理由・内訳は「詳しく」の中（Kotlin <c>CoverageDiagnosisCard</c>）。</summary>
    private bool _coverageDetails;

    private void OnCoverageDetailsClick(object sender, RoutedEventArgs e)
    {
        _coverageDetails = !_coverageDetails;
        Render();
    }

    private void RenderShortage(CoverageDiagnosis diag)
    {
        ShortageListHost.Children.Clear();
        RelaxationListHost.Children.Clear();
        if (!diag.HasShortage)
        {
            ShortagePanel.Visibility = Visibility.Collapsed;
            return;
        }
        ShortagePanel.Visibility = Visibility.Visible;
        ShortageLine.Text = CellSheetLogic.ShortageCardLine(diag.Shortfalls.Select(x => x.DayIndex).Distinct().Count(),
            diag.Shortfalls.Any(x => x.Verdict != CoverageVerdict.Infeasible && !x.BlockedNow));
        ShortageHeadline.Visibility = _coverageDetails ? Visibility.Visible : Visibility.Collapsed;
        ShortageHeadline.Text = diag.AllInfeasible
            ? $"不足 {diag.TotalShortfall} 人はすべて、担当できる人が足りません。今のデータでは満たせません。" +
                "担当できる職員を確認すると直せます（編集タブ＞年間マスター①）。"
            : diag.AllBlockedNow && diag.SearchMissSlots == 0
                ? $"不足 {diag.TotalShortfall} 人は、いまの希望・担当のままでは埋められません。" +
                    "希望を1件調整する（編集タブ＞月次条件）か、担当を追加してください（編集タブ＞年間マスター①）。"
            : diag.AllBlockedNow
                ? $"不足 {diag.TotalShortfall} 人は、試した入れ替えでは埋まりませんでした（埋められないと決まったわけではありません）。" +
                    "再作成するか、希望を1件調整するか（月次条件）、担当を増やすと埋まりやすくなります（年間マスター①）。"
                : diag.ProvenBlockedSlots > 0
                    ? $"不足 {diag.TotalShortfall} 人。うち {diag.ProvenBlockedSlots} 枠は" +
                        "いまの希望のままでは埋まりません。希望を1件調整するか（月次条件）、担当を増やしてください（年間マスター①）。" +
                        "残りは再作成すると解消する場合があります。"
                : diag.SearchMissSlots > 0
                    ? $"不足 {diag.TotalShortfall} 人。うち {diag.SearchMissSlots} 枠は試した入れ替えでは埋まりませんでした。" +
                        "再作成すると解消する場合があります。"
                    : diag.InfeasibleSlots == 0
                        ? $"不足 {diag.TotalShortfall} 人。{CellSheetLogic.ShortageEnoughText}"
                        : $"不足 {diag.TotalShortfall} 人。{CellSheetLogic.ShortageLabelInfeasible} {diag.InfeasibleSlots} 枠、{CellSheetLogic.ShortageLabelFixable} {diag.FixableSlots} 枠。" +
                            "動かせば埋まる枠は再作成で解消する場合があります。担当できる人が足りない枠は、担当を見直してください（年間マスター①）。";
        foreach (var s in diag.Shortfalls.Take(MaxCoverageSlots))
        {
            var infeasible = s.Verdict == CoverageVerdict.Infeasible;
            var body = new StackPanel { Spacing = 4 };
            var head = new Grid { ColumnSpacing = 8 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var title = new TextBlock
            {
                Text = CellSheetLogic.ShortageRowLine(s.DayLabel, s.ShiftSymbol, s.Miss),
                Style = StyleOf("MagiTitleSmallTextStyle"), TextWrapping = TextWrapping.Wrap,
            };
            head.Children.Add(title);
            var chip = new TextBlock
            {
                Text = CellSheetLogic.ShortageRowTag(infeasible, s.BlockedNow),
                Style = StyleOf("MagiLabelMediumTextStyle"), VerticalAlignment = VerticalAlignment.Center,
                // [3.716.0] Android と同じ 3 色: 担当が足りない＝赤、今の希望では埋まらない＝橙、動かせば埋まる＝青。
                Foreground = infeasible ? BrushOf("MagiErrorBrush") : s.BlockedNow ? new SolidColorBrush(ColorHex.Parse(MagiAccent.Orange, Colors.Gray)) : BrushOf("MagiPrimaryBrush"),
            };
            Grid.SetColumn(chip, 1);
            head.Children.Add(chip);
            body.Children.Add(head);
            if (CellSheetLogic.ShortageRowNote(infeasible, s.BlockedNow) is { } rowNote)
                body.Children.Add(new TextBlock { Text = rowNote, Style = StyleOf("MagiBodySmallTextStyle"), TextWrapping = TextWrapping.Wrap });
            if (_coverageDetails)
                body.Children.Add(new TextBlock
                {
                    Text = s.Reason, Style = StyleOf("MagiBodySmallTextStyle"), TextWrapping = TextWrapping.Wrap,
                });
            ShortageListHost.Children.Add(SlotCard(body, infeasible ? "MagiErrorContainerBrush" : "MagiSecondaryContainerBrush"));
        }
        var moreShort = diag.Shortfalls.Count - MaxCoverageSlots;
        ShortageMoreText.Visibility = moreShort > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShortageMoreText.Text = moreShort > 0 ? $"ほか {moreShort} 枠（詳細はログ出力を参照）" : "";
        RelaxationPanel.Visibility = diag.Relaxations.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var r in diag.Relaxations.Take(MaxRelaxations))
        {
            RelaxationListHost.Children.Add(new TextBlock
            {
                Text = "・" + r, Style = StyleOf("MagiBodySmallTextStyle"), TextWrapping = TextWrapping.Wrap,
            });
        }
    }

    private void RenderSurplus(UiState ui, CoverageDiagnosis diag, bool editable)
    {
        SurplusListHost.Children.Clear();
        if (!diag.HasSurplus)
        {
            SurplusPanel.Visibility = Visibility.Collapsed;
            return;
        }
        SurplusPanel.Visibility = Visibility.Visible;
        SurplusHeadline.Text = $"過剰 {diag.TotalSurplus} 人";
        foreach (var s in diag.Surpluses.Take(MaxCoverageSlots))
        {
            var body = new StackPanel { Spacing = 4 };
            body.Children.Add(new TextBlock
            {
                Text = $"{s.DayLabel}  {s.ShiftSymbol}  必要{s.Need}/現状{s.Got}（過剰{s.Excess}）",
                Style = StyleOf("MagiTitleSmallTextStyle"), TextWrapping = TextWrapping.Wrap,
            });
            var famJp = s.BlockedFamily is null ? null
                : AnalysisView.BreakdownLabels.TryGetValue(s.BlockedFamily, out var jp) ? jp : s.BlockedFamily;
            body.Children.Add(new TextBlock
            {
                Text = (_coverageDetails ? s.Reason : CellSheetLogic.SurplusShortReason(s.Reason)) + (famJp is null ? "" : $"（主因: {famJp}）"),
                Style = StyleOf("MagiBodySmallTextStyle"), TextWrapping = TextWrapping.Wrap,
            });
            foreach (var i in s.PinnedStaff ?? System.Array.Empty<int>())
            {
                var name = i >= 0 && i < ui.StaffNames.Count ? ui.StaffNames[i] : $"#{i}";
                var cancel = new Button
                {
                    Content = new TextBlock { Text = $"{name}さんの希望（{s.ShiftSymbol}）を外す", MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis },
                    HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 48,
                    Foreground = BrushOf("MagiErrorBrush"), IsEnabled = editable,
                };
                var staff = i;
                var day = s.DayIndex;
                cancel.Click += (_, _) => _vm.RemoveWish(staff, day);
                body.Children.Add(cancel);
            }
            SurplusListHost.Children.Add(SlotCard(body, "MagiSecondaryContainerBrush"));
        }
        var moreSurplus = diag.Surpluses.Count - MaxCoverageSlots;
        SurplusMoreText.Visibility = moreSurplus > 0 ? Visibility.Visible : Visibility.Collapsed;
        SurplusMoreText.Text = moreSurplus > 0 ? $"ほか {moreSurplus} 枠（詳細はログ出力を参照）" : "";
    }

    private static Border SlotCard(UIElement child, string brushKey) => new()
    {
        Child = child, Background = BrushOf(brushKey),
        CornerRadius = (CornerRadius)Application.Current.Resources["MagiCornerSM"],
        Padding = new Thickness((double)Application.Current.Resources["MagiSpacingMD"]),
    };

    private static Style StyleOf(string key) => (Style)Application.Current.Resources[key];

    private static Brush BrushOf(string key) => (Brush)Application.Current.Resources[key];

    private void OnSmartInitialClick(object sender, RoutedEventArgs e) => _vm.GenerateSmartInitial();

    private void OnSoftPolishClick(object sender, RoutedEventArgs e) => _vm.RunSoftPolish();

    /// <summary>「他の案」の一覧＋適用ボタン。Portfolio実行後だけ <see cref="UiState.Alternatives"/> が
    /// 埋まる（それ以外のアルゴリズムでは常に空）ため、0件のときは節ごと隠す。</summary>
    private void RenderAlternatives(UiState ui, bool editable)
    {
        if (ui.Alternatives.Count == 0)
        {
            AlternativesPanel.Visibility = Visibility.Collapsed;
            AlternativesListHost.Children.Clear();
            return;
        }
        AlternativesPanel.Visibility = Visibility.Visible;
        AlternativesListHost.Children.Clear();
        var allWorse = CellSheetLogic.AlternativesAllWorse(ui.AlternativesWorse, ui.Alternatives.Count);
        AlternativesWorseText.Text = allWorse ? CellSheetLogic.AlternativesAllWorseText : "";
        AlternativesWorseText.Visibility = allWorse ? Visibility.Visible : Visibility.Collapsed;
        // [2026-09-10, 可読性] このファイルのFontSizeはMagiThemeタイポスケールの本文最小(14)まで
        //   引き上げ済み（一覧行用に10〜13へ据え置いていたのを解消。Button.FontSizeはStyle
        //   (TargetType=TextBlock)を型的に受け付けられずトークン化の対象外なのは変わらず）。
        // 適用中の案は太字＋「適用中」（VM が持つ＝元に戻すで一覧ごと戻る）。残りの案へはそのまま切り替えられる。
        // [Android 3.727.27/3.727.34] 行のデータが揃えば「案N　札」→「減る：…」→「増える：…」。揃わないときは従来の 1 文。
        var lines = ui.AlternativeLines.Count == ui.Alternatives.Count ? ui.AlternativeLines : null;
        var anyApplied = ui.AlternativeApplied >= 0;
        if (lines is not null && anyApplied)
            AlternativesListHost.Children.Add(new TextBlock { Text = CellSheetLogic.AltBaselineNote, FontSize = 14, Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
        for (var i = 0; i < ui.Alternatives.Count; i++)
        {
            var applied = i == ui.AlternativeApplied;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var weight = applied ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            if (lines is null)
            {
                row.Children.Add(new TextBlock { Text = ui.Alternatives[i], FontSize = 14, VerticalAlignment = VerticalAlignment.Center, FontWeight = weight });
            }
            else
            {
                var l = lines[i];
                var col = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                col.Children.Add(new TextBlock { Text = $"案{i + 1}　" + (applied ? CellSheetLogic.AltAppliedTag : CellSheetLogic.AltTagAfterApply(l.Tag, anyApplied)) + (l.Mark is null ? "" : "・" + l.Mark), FontSize = 14, FontWeight = weight });
                if (l.Down is not null) col.Children.Add(new TextBlock { Text = l.Down, FontSize = 14, Opacity = applied ? 1.0 : 0.8, TextWrapping = TextWrapping.Wrap });
                if (l.Up is not null) col.Children.Add(new TextBlock { Text = l.Up, FontSize = 14, Opacity = applied ? 1.0 : 0.8, TextWrapping = TextWrapping.Wrap });
                row.Children.Add(col);
            }
            var apply = new Button { Content = applied ? "適用中" : "適用", FontSize = 14, IsEnabled = editable && !applied };
            var idx = i;
            apply.Click += async (_, _) =>
            {
                // [Android 3.683.0] 案は反映する前に確かめる（今より悪い案はそう添える）。
                var worse = idx < _vm.Ui.AlternativesWorse.Count && _vm.Ui.AlternativesWorse[idx];
                var text = (idx < _vm.Ui.Alternatives.Count ? _vm.Ui.Alternatives[idx] : "") + (worse ? "\n" + CellSheetLogic.AlternativesAllWorseText + "（元に戻すで取り消せます）" : "");
                var dialog = new ContentDialog
                {
                    XamlRoot = XamlRoot, Title = $"案{idx + 1}を反映しますか？", Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
                    PrimaryButtonText = "反映する", CloseButtonText = "反映しない", DefaultButton = ContentDialogButton.Close,
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary) _vm.ApplyAlternative(idx);
            };
            row.Children.Add(apply);
            AlternativesListHost.Children.Add(row);
        }
    }

    /// <summary>配布前の確認（仕様 §10、Kotlin <c>PreDistributionDialog</c>）。配るかどうかは利用者が決める。</summary>
    internal async System.Threading.Tasks.Task ShowPreDistributionAsync()
    {
        var rows = PreDistributionCheck.Rows(_vm.Ui, _vm.CsvSavedLine(), k => AnalysisView.BreakdownLabels.TryGetValue(k, out var jp) ? jp : k);
        var panel = new StackPanel { Spacing = 8 };
        // [Android 3.727.1・iOS のリマインダーの丸い印] 済み＝塗った丸に ✓、要対応＝赤い輪、未評価＝灰の輪（色だけに頼らず読み上げの語を付ける）。
        FrameworkElement RowView(PreDistRow r)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var tint = r.Ok == true ? BrushOf("MagiPrimaryBrush") : r.Ok == false ? BrushOf("MagiErrorBrush") : BrushOf("MagiOnSurfaceVariantBrush");
            var mark = new Grid { Width = 22, Height = 22, VerticalAlignment = VerticalAlignment.Top };
            mark.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 20, Height = 20, Stroke = tint, StrokeThickness = 2, Fill = r.Ok == true ? tint : null });
            if (r.Ok == true) mark.Children.Add(new TextBlock { Text = "✓", FontSize = 12, Foreground = new SolidColorBrush(Colors.White), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(mark, r.Ok == true ? "済み" : r.Ok == false ? "要対応" : "未確認");
            row.Children.Add(mark);
            var col = new StackPanel();
            col.Children.Add(new TextBlock { Text = r.Label, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            var value = new TextBlock { Text = r.Value, TextWrapping = TextWrapping.Wrap, Opacity = r.Ok == false ? 1.0 : 0.8 };
            if (r.Ok == false) value.Foreground = BrushOf("MagiErrorBrush");
            col.Children.Add(value);
            Grid.SetColumn(col, 1);
            row.Children.Add(col);
            return row;
        }
        // [Android 3.704.0 P-1] 上は必須違反・相談・保存（未評価なら評価も）、要調整と注記は「詳しく」に畳む。要対応を上・済みを下（3.727.1）。
        foreach (var r in CellSheetLogic.PreDistributionOrder(PreDistributionCheck.Top(rows))) panel.Children.Add(RowView(r));
        panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13, Opacity = 0.75, Text = PreDistributionCheck.EdgeFoot });
        var details = new StackPanel { Spacing = 8 };
        foreach (var r in CellSheetLogic.PreDistributionOrder(PreDistributionCheck.Details(rows))) details.Children.Add(RowView(r));
        details.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13, Opacity = 0.75, Text = PreDistributionCheck.MonthEdgeNote });
        details.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13, Opacity = 0.75, Text = PreDistributionCheck.Note });
        panel.Children.Add(new Expander { Header = "詳しく", Content = details, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        var title = new StackPanel();
        title.Children.Add(new TextBlock { Text = CellSheetLogic.PreDistTitle });
        title.Children.Add(new TextBlock { Text = PreDistributionCheck.PeriodLine(_vm.Ui), FontSize = 13, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = title, Content = new ScrollViewer { Content = panel },
            PrimaryButtonText = "配ると決めて書き出す", CloseButtonText = "戻る", DefaultButton = ContentDialogButton.Primary,
        };
        _vm.LogUi(new OpLogText.UiOp.PreDistOpen());
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            _vm.LogUi(new OpLogText.UiOp.PreDistExport());
            if (await _window.ExportScheduleCsvAsync() is { } ok && CellSheetLogic.CsvExportReopensPreDist(ok)) await ShowPreDistributionAsync();
        }
        else _vm.LogUi(new OpLogText.UiOp.PreDistBack());
    }
}