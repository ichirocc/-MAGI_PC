using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using MagiApp.ViewModels;
using MagiApp.WinUI.Views;
using Microsoft.UI.Windowing;
using MagiApp.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MagiApp.WinUI;

/// <summary>
/// [フェーズ9→Phase 10] アプリのルートウィンドウ。4タブ（今月/勤務表/条件/設定）の
/// ナビゲーション殻を持つ。
///
/// [起動時の初期化] <see cref="MagiViewModel.RestoreOnStartup"/>（前回の自動保存からの復元。
/// 2026-09-01 以前はプロセスkill時の中断マーカー・バックグラウンド完了結果からの復元も担っていたが、
/// ユーザー明示判断「クラッシュからの復旧はそこまで重視しない」により撤去した——詳細は
/// <c>windows/README.md</c> フェーズ10節参照）をまず待ち、それでも何も復元されなければ
/// （<c>Ui.Running</c>/<c>Ui.Loaded</c> がどちらも false のまま＝真にデータの無い初回起動）フェーズ8由来の
/// 同梱フィクスチャへフォールバックする（フェーズ9で「データを開く」導線に置き換わるまでの暫定入口
/// ——<see cref="LoadFixtureAsync"/> 参照）。両者を無条件に両方走らせると、復元が読み込む前に
/// フィクスチャが先に <c>state</c> を埋めてしまい実データを握り潰しうる（<c>RestoreOnStartup</c> 自身の
/// 復元判定は「<c>state</c> がまだ null か」を見るため）——このガードがその競合を防ぐ。
///
/// [プロセス生存戦略の決定（Phase 10 の残課題への回答）] Kotlin原本は WorkManager の前景サービスにより
/// アプリがバックグラウンドへ回っても最適化を続行できるが、Windows デスクトップに直接対応する機構
/// （タスクトレイ常駐等）は無い。フルのトレイアイコン実装（Win32相互運用または追加パッケージ・
/// このサンドボックスでは実機検証不可）を新規に持ち込むリスクを避け、**ウィンドウを閉じたら
/// プロセスも終了する**（標準的なデスクトップアプリの既定動作のまま）と明示的に決定する。
/// その代わり、閉じようとした時点でバックグラウンド計算が動いている場合は**無言で捨てない**——
/// <see cref="OnAppWindowClosing"/> が確認ダイアログを挟み、実行中と知らずに計算を失う事故を防ぐ
/// （「生かし続ける」の代わりに「知らずに失わせない」で決着）。
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly MagiViewModel _vm;
    private readonly Dictionary<string, UIElement> _tabCache = new();
    private bool _closeConfirmed;

    /// <summary>[通知バー] 直近 <see cref="GlobalMessageBar"/> に表示した <c>Ui.Message</c> の値
    /// （<see cref="OnMessageBarClosed"/> が <see cref="MagiViewModel.ClearMessage"/> へ compare-and-clear
    /// 用に渡す——別の新しい通知が表示中に上書きしていたら消さないため）。</summary>
    private string? _shownMessage;
    private OpNotice? _shownNotice;

    /// <summary>[通知バー] 自動消滅タイマー（Kotlin原本の Snackbar の自動消滅に対応。<c>DispatcherTimer</c>
    /// を使う既存規約は <c>ScheduleView.FocusCell</c> と同じ）。</summary>
    private DispatcherTimer? _messageTimer;

    public MainWindow(MagiViewModel vm)
    {
        _vm = vm;
        _vm.FamilyLabelOf = AnalysisView.LabelOf;
        InitializeComponent();
        Zoom.Attach(UiZoom);
        AddZoomKeys();
        HighContrast.Watch(this);
        HighContrast.Changed += () => { PaintNav(); RenderShell(); };
        // 作成の計算が全部のコアを使っている間も、画面の操作を先に通す。
        System.Threading.Thread.CurrentThread.Priority = System.Threading.ThreadPriority.AboveNormal;
        Title = "MAGI ShiftOptimizer";
        Nav.SelectedIndex = 0;
        // 開いたときからパソコンの画面いっぱいに使う（利用者決定 2026-12-24）。元の大きさに戻すボタンは OS のまま。
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.Maximize();
        ShellRoot.SizeChanged += (_, e) => FitTopBar(e.NewSize.Width);
        AppWindow.Closing += OnAppWindowClosing;
        AddShortcut(Windows.System.VirtualKey.Z, _vm.Undo, () => _vm.Ui.CanUndo);
        AddShortcut(Windows.System.VirtualKey.Y, _vm.Redo, () => _vm.Ui.CanRedo);
        _vm.Ui.PropertyChanged += OnUiChangedForMessageBar;
        // 状態は 1 度の更新で何項目も変わる。上の帯は、まとめて 1 回だけ描く。
        var shellRender = new CoalescedRender(DispatcherQueue, RenderShell);
        _vm.Ui.PropertyChanged += (_, _) => shellRender.Request();
        // 代行役（AX）: 作成の直後に必須違反が残っていれば、勤務の変更だけを自動で当てる（条件と未見の盤面かは VM が判定）。
        _vm.Ui.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(UiState.Running) or nameof(UiState.EngineRan) or nameof(UiState.BestHard) or nameof(UiState.CheckRev)) _vm.MaybeRunAgent();
        };
        _vm.RunFinished += new RunDoneNotifier(this).Show;
        AppUpdate.PropertyChanged += (_, _) => RenderUpdateBar();
        ShowTab("home");
        UpdateMessageBar();
        RenderShell();
        _ = InitializeAsync();
        if (AppUpdate.AutoCheck) _ = AppUpdate.PrepareAsync();
    }

    /// <summary>
    /// [通知バー] Kotlin原本の Snackbar 相当。<c>Ui.Message</c> が変わるたびに開閉する
    /// （タブは <c>ShowTab</c> がタブ内容だけを差し替えるので、この購読はウィンドウ生存期間中ずっと有効
    /// ——<see cref="MainWindow"/> 自体がアプリの生存期間と一致するため明示的な解除は行わない）。
    /// </summary>
    private void OnUiChangedForMessageBar(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UiState.PreRunCheck)) { if (_vm.Ui.PreRunCheck is { } sum) _ = ShowPreRunCheckAsync(sum); }
        else if (e.PropertyName == nameof(UiState.ChainPreview)) { if (_vm.Ui.ChainPreview is { } p) _ = ShowChainPreviewAsync(p); }
        else if (e.PropertyName == nameof(UiState.CsvImportPrompt))
        {
            if (_vm.Ui.CsvImportPrompt is { } lines) _ = ShowCsvImportPromptAsync(lines);
            else _csvImportDialog?.Hide();
        }
        else if (e.PropertyName == nameof(UiState.DraftConfirm))
        {
            if (_vm.Ui.DraftConfirm is { } msg) _ = ShowDraftConfirmAsync(msg);
            else _draftConfirmDialog?.Hide();
        }
        else if (e.PropertyName == nameof(UiState.SaveFailDialog))
        {
            if (_vm.Ui.SaveFailDialog is { } d) _ = ShowSaveFailDialogAsync(d);
            else _saveFailDialog?.Hide();
        }
        else if (e.PropertyName == nameof(UiState.OpNotice)) ShowOpNotice();
        else if (e.PropertyName is null or nameof(UiState.Message) or nameof(UiState.MessageIsError)) UpdateMessageBar();
    }

    /// <summary>操作の通知（元に戻せる操作なら「元に戻す」付き）を出す。検査の進み具合の文言とは別のイベントで、出ている間は通常の文言で置き換えない。</summary>
    private void ShowOpNotice()
    {
        var n = _vm.Ui.OpNotice;
        if (n is null || n == _shownNotice) return;
        _shownNotice = n;
        _shownMessage = null;
        GlobalMessageBar.Message = n.Text;
        GlobalMessageBar.Severity = InfoBarSeverity.Informational;
        if (n.Undoable)
        {
            var undo = new Button { Content = "元に戻す" };
            undo.Click += (_, _) => { GlobalMessageBar.IsOpen = false; _vm.UndoNotice(n); };
            GlobalMessageBar.ActionButton = undo;
        }
        else GlobalMessageBar.ActionButton = null;   // 元に戻す・やり直す自身の結果など（Android OpNotice.undoable と同じ）
        GlobalMessageBar.IsOpen = true;
        // 計算中の知らせは、続けて必ず出る結果の知らせまで閉じない（そろえる計算は 4 秒より長い）。
        if (IsComputingNotice(n)) _messageTimer?.Stop(); else StartMessageTimer(4);
    }

    private static bool IsComputingNotice(OpNotice? n) =>
        n?.Text is CellSheetLogic.GroupEqualizeComputing or CellSheetLogic.GroupEqualizeBusy;

    /// <summary>
    /// [通知バー] <c>Ui.Message</c> を <see cref="GlobalMessageBar"/> へ反映する。null なら閉じるだけ
    /// （<see cref="MagiViewModel.ClearMessage"/> は呼ばない——既に空なので比較対象が無い）。
    /// 同一メッセージが既に開いている間の再描画（他プロパティの変更に連動した <c>Render</c> 等）では
    /// タイマーを再起動しない（表示時間が伸び続けるのを防ぐ）。
    /// </summary>
    private void UpdateMessageBar()
    {
        var msg = _vm.Ui.Message;
        var noticeShowing = _shownNotice is not null && GlobalMessageBar.IsOpen;
        if (msg is not null && !CellSheetLogic.MessageMayReplaceNotice(noticeShowing && !IsComputingNotice(_shownNotice), _vm.Ui.MessageIsError)) { _vm.ClearMessage(msg); return; }
        if (msg is null && noticeShowing) return;
        if (msg is null)
        {
            _messageTimer?.Stop();
            GlobalMessageBar.IsOpen = false;
            return;
        }
        if (msg == _shownMessage && GlobalMessageBar.IsOpen) return;

        _shownMessage = msg;
        GlobalMessageBar.Message = msg;
        GlobalMessageBar.Severity = _vm.Ui.MessageIsError ? InfoBarSeverity.Error : InfoBarSeverity.Informational;
        ClearShownNotice();
        GlobalMessageBar.ActionButton = null;
        GlobalMessageBar.IsOpen = true;
        StartMessageTimer(_vm.Ui.MessageIsError ? 6 : 4);
    }

    private void ClearShownNotice()
    {
        if (_shownNotice is { } n) _vm.ClearOpNotice(n.Id);
        _shownNotice = null;
    }

    private void StartMessageTimer(int seconds)
    {
        _messageTimer?.Stop();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            GlobalMessageBar.IsOpen = false;
        };
        _messageTimer = timer;
        timer.Start();
    }

    /// <summary>
    /// [通知バー] 自動消滅／×ボタンいずれで閉じても呼ばれる。<see cref="MagiViewModel.ClearMessage"/>
    /// へ compare-and-clear させる——表示していた間に別の新しい通知が <c>Ui.Message</c> を上書きして
    /// いたら（<c>_shownMessage</c> と一致しない）、その新しい通知を誤って消さない。
    /// </summary>
    private void OnMessageBarClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _messageTimer?.Stop();
        ClearShownNotice();
        if (_shownMessage is not null) _vm.ClearMessage(_shownMessage);
    }

    /// <summary>
    /// 実行中（前景/背景いずれか）に閉じようとしたら確認する（クラスKDoc「プロセス生存戦略の決定」参照）。
    /// 確認後に自分自身が呼ぶ <see cref="Window.Close"/> で無限ループしないよう <see cref="_closeConfirmed"/> で防ぐ。
    ///
    /// [2026-09-02, 配線] 実行中でない通常の終了経路では <see cref="MagiViewModel.SaveNow"/>
    /// （デバウンス無しの即時同期保存。フェーズ9で移植・テスト済み——KDoc「autoSaveの1200msデバウンス中に
    /// プロセスが破棄されても編集が失われないための保険」参照）が一度も呼ばれておらず、直近の編集から
    /// 1200ms以内にウィンドウを閉じると自動保存に間に合わず編集が消えうる欠陥があった。閉じる直前に
    /// 必ず呼ぶ（確認ダイアログで終了する場合も同様）。
    /// </summary>
    private async void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closeConfirmed) return;
        if (!_vm.Ui.Running)
        {
            _vm.SaveNow();
            return;
        }
        args.Cancel = true;
        var dialog = new ContentDialog
        {
            XamlRoot = Nav.XamlRoot,
            Title = "計算を中断して終了しますか？",
            Content = "閉じると、実行中の計算（バックグラウンドを含む）が止まります。",
            PrimaryButtonText = "終了する",
            CloseButtonText = "終了しない",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        _closeConfirmed = true;
        _vm.Stop();
        // [レビュー指摘 2026-09-04] 旧: 確認ダイアログ経由の終了では SaveNow() を呼ばず、2回目の Closing は
        //   _closeConfirmed で即 return するため、1200ms のデバウンス待ちだった編集が消えていた
        //   （上の KDoc「確認ダイアログで終了する場合も同様」と実装が一致していなかった）。
        _vm.SaveNow();
        Close();
    }

    private async Task InitializeAsync()
    {
        await _vm.RestoreOnStartup();
        // Ui.Running=true は「復元すべきものが見つかり LoadAsync が進行中」（LoadAsync 自身が
        // 読込開始時に同期的に立てる）、Ui.Loaded=true は「既に読み込み完了済み」。どちらも false なら
        // 復元対象が本当に無かった（自動保存も途中結果も無い、真の初回起動）と判断してよい。
        if (!_vm.Ui.Running && !_vm.Ui.Loaded) await LoadFixtureAsync();
        PrepareTabs(1);
    }

    /// <summary>まだ開いていない画面を、手の空いたときに 1 つずつ作っておく（最初に開くときの待ちを減らす）。</summary>
    private void PrepareTabs(int index)
    {
        if (index >= TabTags.Length) return;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!_tabCache.ContainsKey(TabTags[index]))
            {
                var tab = GetOrCreateTab(TabTags[index]);
                tab.Visibility = Visibility.Collapsed;
                (tab as ITabView)?.SetShown(false);
            }
            PrepareTabs(index + 1);
        });
    }

    private void OnNavSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Nav.SelectedItem is null) { Nav.SelectedIndex = Math.Max(0, Array.IndexOf(TabTags, _currentTag)); return; }   // Ctrl＋クリックで選択を外せない
        PaintNav();
        if (Nav.SelectedItem is ListViewItem { Tag: string tag } && tag != _currentTag) ShowTab(tag);
    }

    /// <summary>選んだ画面の字は主色の上の色、ほかは控えめな字の色。ハイコントラストでは、選んでいない画面の字は OS に任せる（重ねた時の色が変わるため）。</summary>
    private void PaintNav()
    {
        foreach (var item in Nav.Items.OfType<ListViewItem>())
        {
            if (item.Content is not Panel panel) continue;
            // 起動の途中は item.IsSelected がまだ立たないので、一覧の側の選択で見る。
            var selected = Nav.Items.IndexOf(item) == Nav.SelectedIndex;
            var fg = (Brush)Application.Current.Resources[selected ? "MagiOnPrimaryBrush" : "MagiOnSurfaceVariantBrush"];
            var system = HighContrast.On && !selected;
            foreach (var child in panel.Children)
            {
                if (child is FontIcon icon) { if (system) icon.ClearValue(IconElement.ForegroundProperty); else icon.Foreground = fg; }
                else if (child is TextBlock text) { if (system) text.ClearValue(TextBlock.ForegroundProperty); else text.Foreground = fg; }
            }
        }
    }

    /// <summary>狭いウィンドウでは、元に戻す／やり直しを印だけにし、札の前の月を隠す（作成のボタンと札は残す）。</summary>
    private void FitTopBar(double width)
    {
        UndoLabel.Visibility = RedoLabel.Visibility = width < 900 ? Visibility.Collapsed : Visibility.Visible;
        MonthText.Visibility = width < 1000 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>各タブの内容は初回選択時に構築してキャッシュする（クラスKDoc参照）。</summary>
    private void ShowTab(string tag)
    {
        // [3.646.0 L03] 条件タブを離れたら「元の確認へ戻る」は消える（Kotlin: LaunchedEffect(tab)）。
        if (tag != "edit" && _tabCache.TryGetValue("edit", out var edit) && edit is EditView ev) ev.ClearReturn();
        _currentTag = tag;
        _vm.LogUi(new OpLogText.UiOp.Tab(Array.IndexOf(TabTags, tag)));   // [3.697.0] 画面の遷移を操作ログへ（同じタブの連続は VM が捨てる）
        // 画面を外すと、戻るたびに部品を全部並べ直す（勤務表で 1 秒ほど固まる）。外さずに隠す。
        var shown = GetOrCreateTab(tag);
        foreach (var other in _tabCache.Values)
        {
            if (ReferenceEquals(other, shown)) continue;
            other.Visibility = Visibility.Collapsed;
            (other as ITabView)?.SetShown(false);
        }
        shown.Visibility = Visibility.Visible;
        (shown as ITabView)?.SetShown(true);
        RenderShell();
    }

    /// <summary>タブの Tag を Kotlin の tab 番号（<see cref="OpLogText.TabNames"/> の添字）へ。</summary>
    private static readonly string[] TabTags = { "home", "schedule", "edit", "settings" };

    private string _currentTag = "home";

    /// <summary>[3.707.0 3a-3] 結果のあとに条件タブで月次条件を変えたか（セッションの中だけ。作成を始めたら戻す）。EditView が立てる。</summary>
    internal bool CondEdited { get; set; }

    /// <summary>
    /// [phase9 #23] シェル共通のトップバー（状態バッジ）と上の帯の操作（Kotlin原本 <c>MagiTopBar</c>／<c>BottomCommandBar</c>）。
    /// バッジ: 実行中（必須N か soft の init→best）／配布可（結果あり・必須0）／必須違反 N／未計算。読込前は出さない。
    /// 主ボタンは文脈で 1 本: 実行中・提案探索中は「やめる」（<see cref="MagiViewModel.Stop"/> が両方を戻す）、それ以外は
    /// 「勤務表をつくる」／「再作成」（どちらも本最適化）。元に戻す／やり直しは、できるときだけ出す。
    /// </summary>
    internal void RenderShell()
    {
        var ui = _vm.Ui;
        ShellRoot.Background = HostGround.Background = (Brush)Application.Current.Resources["MagiBackgroundBrush"];
        RenderUpdateBar();
        SectionTitleText.Text = Array.IndexOf(TabTags, _currentTag) is >= 0 and var tab ? MonthFlow.TabLabels[tab] : "";

        StatusBadgeButton.Visibility = ui.Loaded ? Visibility.Visible : Visibility.Collapsed;
        MonthText.Text = ui.Loaded ? DayText.Month(ui.StartDate) : "";
        var saveWord = ui.Loaded ? CellSheetLogic.TopBarSaveWord(ui.SaveState) : null;
        SaveWordButton.Visibility = saveWord is null ? Visibility.Collapsed : Visibility.Visible;
        SaveWordText.Text = saveWord ?? "";
        if (ui.Loaded)
        {
            string label, bg, fg;
            if (ui.Running) (label, bg, fg) = (AnalysisTriage.RunningBadgeLabel(ui.Breakdown, ui.BestHard, ResolveKind.Of(ui)), "MagiPrimaryContainerBrush", "MagiOnPrimaryContainerBrush");
            else if (ui.HasResult && ui.BestHard == 0) (label, bg, fg) = (CellSheetLogic.ReadyBadge, "MagiTertiaryContainerBrush", "MagiOnTertiaryContainerBrush");
            else if (ui.HasResult) (label, bg, fg) = ($"必須違反 {DisplaySnapshots.DisplayHardText(ui)}", "MagiErrorContainerBrush", "MagiOnErrorContainerBrush");
            else (label, bg, fg) = (MonthFlow.BoardBadgeLabel(ui.CheckRev > 0, ui.BestHard, ui.Breakdown), "MagiSurfaceVariantBrush", "MagiOnSurfaceVariantBrush");
            // 必須違反が残るときは「順に見る」巡回の入口、必須 0 は配布前の確認へ（要調整が残っても「配布可」と言い切らない）。
            // 巡回できるセルが無い（必須が人員不足だけ）ときは押せない「必須違反 N」のまま（screen_spec「巡回」）。
            var tourable = !ui.Running && ui.HasResult && ui.BestHard > 0 && TourItemCount(ui) > 0;
            var preDist = !ui.Running && ui.HasResult && ui.BestHard == 0;
            var clickable = tourable || preDist;
            StatusBadgeButton.IsHitTestVisible = clickable;
            StatusBadgeButton.IsTabStop = clickable;
            if (tourable) label = CellSheetLogic.TopBarTourLabel(TourItemCount(ui), ui.Breakdown.GetValueOrDefault("covU"));
            StatusBadgeText.Text = label;
            StatusBadge.Background = (Brush)Application.Current.Resources[bg];
            StatusBadgeText.Foreground = (Brush)Application.Current.Resources[fg];
        }

        // 未読込は空状態のカードが主操作＝上の帯の操作ごと出さない（3.698.0 S0-5）。
        CommandBar.Visibility = ui.Loaded || ui.Running ? Visibility.Visible : Visibility.Collapsed;
        var canUndo = ui.CanUndo && !ui.Running;
        var canRedo = ui.CanRedo && !ui.Running;
        UndoButton.Visibility = canUndo ? Visibility.Visible : Visibility.Collapsed;
        RedoButton.Visibility = canRedo ? Visibility.Visible : Visibility.Collapsed;
        var stopping = ui.Running || ui.FixSearching || ui.AgentRunning;
        if (ui.Running) CondEdited = false;
        MainActionButton.Content = stopping ? "■ " + CellSheetLogic.StopButtonLabel(ui.Running, ui.FixSearching, ui.AgentRunning) : ui.HasResult ? "▶ 再作成する" : "▶ 勤務表をつくる";
        MainActionButton.IsEnabled = stopping || ui.Loaded;
        // 今月タブの主カードが［勤務表をつくる］を出す段は、上の帯の同じボタンを隠す（1 画面に同じボタンを 2 つ置かない）。
        MainActionButton.Visibility = _currentTag == "home" && CellSheetLogic.HomeCardShowsMake(ui.Running, ui.FixSearching, ui.HasResult,
            ui.DraftStage && ui.EngineRan, ui.CoverageDiag?.AllInfeasible == true)
            || _currentTag == "settings" && !stopping ? Visibility.Collapsed : Visibility.Visible;
        // 「今月」では主カードの大ボタンが主操作＝上の帯は外枠に落とす（主操作は画面に 1 つ、統合仕様 INV-09）。
        // 作成直後の自動探索（FixSearching）を止めるのはここだけ（今月タブのカードに同じボタンを置かない）。塗りは主カードに譲る（INV-09）。
        // 設定では、計算していない間は作成のボタンを出さない（Android 3.727.181）。
        var secondary = !ui.Running && (_currentTag == "home" || _currentTag == "settings"
            // 条件タブの月次条件は見出しの主が Rerun のときだけ塗り（Android 3.707.0 Q10）。
            || (_currentTag == "edit" && _tabCache.TryGetValue("edit", out var ec) && ec is EditView ev && CellSheetLogic.EditBarSecondary(ev.HeaderPlanNow())));
        // [3.721.0] 再作成しても同じ結果になる間は、塗りの主を変更案（案が無ければ問題一覧）へ譲る。
        var footer = stopping ? (secondary ? RerunFooter.Outlined : RerunFooter.Filled) : _vm.RerunFooterNow(secondary);
        secondary = footer != RerunFooter.Filled;
        FixPrimaryButton.Visibility = _currentTag != "settings" && footer is (RerunFooter.FixSearch or RerunFooter.ProblemList) ? Visibility.Visible : Visibility.Collapsed;
        FixPrimaryButton.Content = footer == RerunFooter.FixSearch ? CellSheetLogic.PeekSearchButton : AnalysisTriage.NoFixListButton;
        _footer = footer;
        var res = Application.Current.Resources;
        MainActionButton.Style = (Style)res[secondary ? "MagiOutlinedButtonStyle" : "MagiFilledButtonStyle"];
        // やめる＝塗りのときだけ、淡い赤の面に替える（押せる見た目のまま、作成のボタンと見分ける）。
        if (stopping && !secondary)
        {
            MainActionButton.Background = (Brush)res["MagiErrorContainerBrush"];
            MainActionButton.Foreground = (Brush)res["MagiOnErrorContainerBrush"];
        }
        else
        {
            MainActionButton.ClearValue(Control.BackgroundProperty);
            MainActionButton.ClearValue(Control.ForegroundProperty);
        }
    }

    private (object? Families, object? Schedule, int Count) _tourCache = (null, null, 0);

    /// <summary>巡回の先頭があるか（シェルは UiState の変更ごとに描くので、検査結果のセル別の族と盤面が同じ間は数え直さない。
    /// <c>MakeUi</c> は CheckRev を進めてから族を書き込むので、鍵は CheckRev でなく族の参照）。</summary>
    private int TourItemCount(UiState ui)
    {
        if (!ReferenceEquals(_tourCache.Families, ui.ViolationCellFamilies) || !ReferenceEquals(_tourCache.Schedule, ui.Schedule))
            _tourCache = (ui.ViolationCellFamilies, ui.Schedule, _vm.HardViolationItemsFor(AnalysisView.LabelOf).Count);
        return _tourCache.Count;
    }

    private void OnStatusBadgeClick(object sender, RoutedEventArgs e)
    {
        var ui = _vm.Ui;
        if (ui.Running || !ui.HasResult) return;
        if (ui.BestHard > 0)
        {
            // 巡回の先頭のセルのシートを開く（Kotlin goTourItem(0)。シートの［次の違反 ▶］で順に進む）。
            if (_vm.HardViolationItemsFor(AnalysisView.LabelOf).FirstOrDefault() is { } first)
            {
                SelectTab("schedule");
                if (_tabCache["schedule"] is ScheduleView sv) sv.OpenCellSheet(first.Cell.I, first.Cell.J);
            }
            return;
        }
        ShowPreDistribution();
    }

    /// <summary>配布前の確認を開く（上の札と、流れの「配る」）。結果が無い・作成中は開かない。</summary>
    internal async void ShowPreDistribution()
    {
        if (_vm.Ui.Running || !_vm.Ui.HasResult) return;
        SelectTab("home");
        try { await MonthTab.Home.ShowPreDistributionAsync(); }
        catch (Exception) { _vm.Notify("配布前の確認を開けませんでした。開いている画面を閉じてから、もう一度押してください", "W"); }
    }

    private MonthView MonthTab => (MonthView)GetOrCreateTab("home");

    /// <summary>「残っている問題」へ（旧「分析」タブへの移動はすべてここ）。</summary>
    internal void GoProblems()
    {
        SelectTab("home");
        MonthTab.ScrollToProblems();
    }

    private RerunFooter _footer = RerunFooter.Filled;

    private void OnFixPrimaryClick(object sender, RoutedEventArgs e)
    {
        if (_footer == RerunFooter.FixSearch) _vm.FindFixSuggestions();
        else GoProblems();
    }

    /// <summary>Ctrl＋<paramref name="key"/>。入力欄では文字の取り消しに譲り、確認の画面などが開いている間は動かさない。</summary>
    private void AddShortcut(Windows.System.VirtualKey key, Action run, Func<bool> can)
    {
        var shortcut = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = key, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        shortcut.Invoked += (_, e) =>
        {
            if (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(ShellRoot.XamlRoot) is TextBox) return;
            if (_vm.Ui.Running || !can() || VisualTreeHelper.GetOpenPopupsForXamlRoot(ShellRoot.XamlRoot).Any(p => p.Child is not ToolTip)) return;
            e.Handled = true;
            run();
        };
        ShellRoot.KeyboardAccelerators.Add(shortcut);
        ShellRoot.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
    }

    private void OnUndoClick(object sender, RoutedEventArgs e) => _vm.Undo();
    private void OnRedoClick(object sender, RoutedEventArgs e) => _vm.Redo();

    private void OnMainActionClick(object sender, RoutedEventArgs e)
    {
        if (_vm.Ui.Running || _vm.Ui.FixSearching || _vm.Ui.AgentRunning) _vm.Stop();
        else _vm.RunV6FullOptimize();
    }

    private UIElement GetOrCreateTab(string tag)
    {
        if (!_tabCache.TryGetValue(tag, out var content))
        {
            content = tag switch
            {
                "home" => new MonthView(_vm, this, CreateProblems()),
                "schedule" => new ScheduleView(_vm, GoProblems, GoEditLandingFrom, ShowRelaxTrial),
                "edit" => new EditView(_vm, this),
                "settings" => new SettingsView(_vm, this),
                _ => PlaceholderTab(tag),
            };
            _tabCache[tag] = content;
            HostContent.Children.Add(content);
        }
        return content;
    }

    /// <summary>「設定へ」は種類に対応する節（回数→③・決まり→⑤）、必要人数・希望・種類なしは月次条件の先頭（3.646.0 L04）。
    /// セルの行は巡回と同じくそのセルのシートを開く（Android 3.705.0）。</summary>
    private AnalysisView CreateProblems() => new(_vm, OpenCellSheet, kind => GoEditLandingFrom(
        VioBuckets.YearSectionForIssueKind(kind) is { } sec ? new EditLanding(2, sec) : null, new EditReturn(MonthFlow.ProblemsHeading, EditReturn.Analysis)),
        (landing, title) => GoEditLandingFrom(landing, new EditReturn(title, EditReturn.Analysis)));

    /// <summary>[phase9 #2] タブ切替（左端の画面切り替えの選択表示も同期）。今月タブの処方箋カードの導線が使う。</summary>
    internal void SelectTab(string tag)
    {
        ShowTab(tag);
        var item = Nav.Items.OfType<ListViewItem>().FirstOrDefault(it => (string?)it.Tag == tag);
        if (item is not null) Nav.SelectedItem = item;
    }

    /// <summary>条件タブを入口（0=月次条件／1=職員管理／2=年間マスター）を指定して開く。needShift＝必要人数カレンダーで先に選ぶシフト、
    /// countStaff＝個人の回数の対象の職員（3.644.0、つくる前の確認の着地）。</summary>
    internal void OpenEditDoor(int door, int? wishStaff = null, string? section = null, int? needShift = null, int? countStaff = null, int? day = null)
    {
        SelectTab("edit");
        if (_tabCache.TryGetValue("edit", out var c) && c is EditView ev)
        {
            ev.OpenDoor(door);
            if (wishStaff is int staff) ev.SelectWishStaff(staff, day);
            if (needShift is int k) ev.SelectNeedShift(k, day);
            if (countStaff is int s) ev.SelectStaff(s);
            ev.ScrollToSection(section);
        }
    }

    /// <summary>原因に対応する設定へ着地する。null＝原因が分からない＝月次条件の先頭（旧: 前回の区分・縦位置のまま開くだけ。3.646.0 L04）。
    /// 入口は <see cref="GuidedFixRules.DoorFor"/>（個人の回数はこちらでは職員管理）。</summary>
    internal void GoEditLanding(EditLanding? l)
    {
        if (l is null)
        {
            OpenEditDoor(0);
            if (_tabCache.TryGetValue("edit", out var c) && c is EditView ev) ev.ScrollToTop();
            return;
        }
        OpenEditDoor(GuidedFixRules.DoorFor(l), l.WishStaff, l.Section, l.NeedShift, l.CountStaff, l.Day);
    }

    /// <summary>呼出元を覚えて着地する（条件タブの先頭に「元の確認へ戻る」を出す。3.646.0 L03）。</summary>
    internal void GoEditLandingFrom(EditLanding? l, EditReturn? r)
    {
        GoEditLanding(l);
        // [3.707.0 3a-6] 着地先が必要人数の日なら、その日の人員不足の 1 文を帯の 1 行目に。
        r = r is null ? null : r with { Problem = r.Problem ?? CellSheetLogic.EditReturnProblem(_vm.Ui.CoverageDiag?.Shortfalls ?? Array.Empty<MagiEngine.V6.CoverageShortfall>(), l?.NeedShift, l?.Day) };
        if (_tabCache.TryGetValue("edit", out var c) && c is EditView ev) ev.SetReturn(r, r is null ? null : () => ReturnTo(r));
    }

    private void ReturnTo(EditReturn r)
    {
        switch (r.Origin)
        {
            case EditReturn.PreRun: SelectTab("home"); _vm.ReopenPreRun(); break;
            case EditReturn.Guided: SelectTab("home"); _ = MonthTab.Home.ShowGuidedFixAsync(); break;
            case EditReturn.Analysis: GoProblems(); break;
            default: if (r.Cell is { } cell) JumpToCell(cell.I, cell.J); else SelectTab("schedule"); break;
        }
    }

    private ChainFixPreview? _chainPreviewShown;

    /// <summary>[3.644.0/UX-03] 複数人の入れ替えを当てる前の一覧（Kotlin <c>ChainFixPreviewDialog</c>）。変わる人・日・勤務（前 → 後）と必須の増減を見せ、
    /// 「この変更を適用する」で <see cref="MagiViewModel.ApplyChainPreview"/>（指紋照合・FixApplyGate・Undo を通る）、「今は変更しない」で閉じる。
    /// 3.646.0: 今月タブの描画からここへ＝今月タブ・セルのシートの「この手を使う」（<see cref="MagiViewModel.PreviewFixSuggestion"/>）でも、開いているタブに関係なく出る。</summary>
    private async Task ShowChainPreviewAsync(ChainFixPreview p)
    {
        if (ReferenceEquals(p, _chainPreviewShown)) return;
        _chainPreviewShown = p;
        var ui = _vm.Ui;
        // [3.713.0] 最初は「Nか所変わります」と変わるセルの行だけ（top）。目的・回数・判断材料・注記は「詳しく」の中（body）。
        var top = new StackPanel { Spacing = 6 };
        var body = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed };
        TextBlock Caption(string t) => new() { Text = t, FontSize = 14, Opacity = 0.8 };
        TextBlock Line(string t, bool bold = false, double size = 14) => new()
            { Text = t, FontSize = size, TextWrapping = TextWrapping.Wrap, FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal };
        if (p.ApplyError is { } err)
            top.Children.Add(new TextBlock { Text = err, TextWrapping = TextWrapping.Wrap, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["MagiErrorBrush"] });
        top.Children.Add(Line(ChainFixPreview.PreviewCountLine(p.Suggestion.Ops.Count), bold: true));
        foreach (var row in p.Rows) top.Children.Add(Line(ChainFixPreview.PreviewRowLine(row.Staff, row.Date, row.Before, row.After)));
        var more = new HyperlinkButton { MinHeight = 48 };
        Disclosure.Set(more, CellSheetLogic.DiagDetailsLabel, false);
        more.Click += (_, _) =>
        {
            body.Visibility = body.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            Disclosure.Set(more, CellSheetLogic.DiagDetailsLabel, body.Visibility == Visibility.Visible);
        };
        top.Children.Add(more);
        top.Children.Add(body);
        if (p.Summary is { } summary) body.Children.Add(Line(summary, bold: true));
        // 目的 → 変更する勤務（職員ごとの表）→ 対象の数の変化 → ほかの影響と確認が必要なこと（Kotlin ChainFixPreviewDialog、2026-10-14 利用者レビュー）。
        if (p.Purpose is { } purpose) { body.Children.Add(Caption("今回の目的")); body.Children.Add(Line(purpose)); }
        else body.Children.Add(Line(p.Suggestion.Label));
        body.Children.Add(Caption("変更する勤務"));
        if (p.Rows.Count == 0) foreach (var line in p.Changes) body.Children.Add(Line(line));
        foreach (var g in p.Rows.GroupBy(x => x.StaffKey))
        {
            body.Children.Add(Line($"対象：{g.First().Staff}さん", bold: true));
            var table = new Grid { ColumnSpacing = 8 };
            for (var c = 0; c < 3; c++) table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            void Cell(FrameworkElement el, int row, int col) { Grid.SetRow(el, row); Grid.SetColumn(el, col); table.Children.Add(el); }
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var heads = new[] { "日付", "変更前", "変更後" };
            for (var c = 0; c < 3; c++) Cell(Caption(heads[c]), 0, c);
            var n = 1;
            foreach (var row in g)
            {
                table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Cell(Line(row.Date), n, 0); Cell(Line(row.Before), n, 1); Cell(Line(row.After), n, 2);
                n++;
                if (row.Impact.Length > 0)
                {
                    table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var impact = Line("　人数：" + row.Impact, size: 13);
                    impact.Opacity = 0.8;
                    Grid.SetColumnSpan(impact, 3);
                    Cell(impact, n, 0);
                    n++;
                }
                if (row.Wish.Length > 0)
                {
                    table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var note = Line("　" + row.Wish, size: 13);
                    note.Opacity = 0.8;
                    Grid.SetColumnSpan(note, 3);
                    Cell(note, n, 0);
                    n++;
                }
            }
            body.Children.Add(table);
        }
        foreach (var effectLine in p.Effect) body.Children.Add(Line(effectLine));
        var (hardLine, caution) = NextActionGuide.FixImpactLines(p.Suggestion, AnalysisView.LabelOf);
        var consulted = ConsultList.IsConsulted(ui.Consults, ConsultList.Chain(p, hardLine));
        body.Children.Add(Line(hardLine));
        if (p.CountNotes.Count > 0)
        {
            body.Children.Add(Caption("この組み合わせで変わる回数"));
            foreach (var cn in p.CountNotes) body.Children.Add(Line("・" + cn, size: 13));
        }
        body.Children.Add(Caption("判断に必要な情報"));
        var newHardNames = p.NewHard?.Select(k => CellSheetLogic.ViolationKeyLabel(k, ui.StaffNames, ui.ShiftSymbols, ui.StartDate, AnalysisView.LabelOf)).ToList();
        body.Children.Add(Line("・" + CellSheetLogic.NewHardLine(newHardNames), size: 13));
        var (wishLine, consultLine) = CellSheetLogic.PreviewWishLines(p.Rows);
        body.Children.Add(Line("・" + wishLine, size: 13));
        if (caution is not null) body.Children.Add(Line("・" + caution, size: 13));
        body.Children.Add(Line("・" + consultLine, size: 13));
        body.Children.Add(new TextBlock { Text = ChainFixPreview.PreviewGateNote, FontSize = 14, Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = CellSheetLogic.ConsultNotContactNote, FontSize = 14, Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
        if (consulted) top.Children.Add(TagChip.Create(ConsultList.Done, MagiEngine.V6.MagiAccent.Orange));   // 相談済み＝札で返し、第 2 ボタンは出さない
        var schedule = _tabCache.TryGetValue("schedule", out var sv) ? sv as ScheduleView : null;
        var backToFixes = false;
        ContentDialog? shown = null;
        // ContentDialog のボタンは 3 つまで（適用・相談・今は変更しない）＝［別案を見る］は本文の末尾に置き、閉じてから案のパネルを開き直す。
        if (p.FromList && schedule?.CanReopenFixPanel(p.FocusKey, afterApply: false) == true)
        {
            var back = new HyperlinkButton { Content = CellSheetLogic.BackToFixesButton, MinHeight = 48 };
            back.Click += (_, _) => { backToFixes = true; shown?.Hide(); };
            top.Children.Add(back);
        }
        var dialog = new ContentDialog
        {
            XamlRoot = Nav.XamlRoot, Title = ChainFixPreview.PreviewTitle, Content = new ScrollViewer { Content = top, MaxHeight = 420 },
            PrimaryButtonText = CellSheetLogic.ApplyCountButton(p.Suggestion.Ops.Count), SecondaryButtonText = consulted ? null : ConsultList.Button,
            CloseButtonText = ChainFixPreview.KeepCurrentButton, DefaultButton = ContentDialogButton.Primary,
        };
        shown = dialog;
        var r = await dialog.ShowAsync();
        _chainPreviewShown = null;
        if (!ReferenceEquals(_vm.Ui.ChainPreview, p)) return;
        switch (r)
        {
            case ContentDialogResult.Primary:
                var appliedBefore = _vm.Ui.AppliedFix;
                _vm.ApplyChainPreview();
                if (_vm.Ui.ChainPreview is not null) break;   // 断られた＝理由つきの確認の画面を出し直す（PropertyChanged 経由）
                // Kotlin ではパネルが確認の画面の下に残る＝同じ依頼のパネルを開き直す。適用が通れば反映の欄、見送られたら今の勤務表で探し直した案
                //   （AppliedFix が新しく記録されたときだけ「適用が通った」＝前回の反映の欄を今回の結果と読ませない）。
                if (p.FocusKey is { } key)
                {
                    var applied = _vm.Ui.AppliedFix is { } a && !ReferenceEquals(a, appliedBefore) && a.FocusKey == key && a.IsCurrent(_vm.Ui.Schedule);
                    if (schedule?.CanReopenFixPanel(key, afterApply: applied) == true) schedule.ReopenFixPanel(Nav.XamlRoot, key, p.Purpose, reuse: false);
                }
                break;
            case ContentDialogResult.Secondary: _vm.AddConsult(ConsultList.Chain(p, hardLine)); _vm.DismissChainPreview(afterConsult: true); break;   // [3.645.0] 相談してから決める
            default:
                _vm.DismissChainPreview();
                if (backToFixes && p.FocusKey is { } k) schedule?.ReopenFixPanel(Nav.XamlRoot, k, p.Purpose, reuse: true);
                break;
        }
    }

    private ContentDialog? _saveFailDialog;

    private void OnSaveWordClick(object sender, RoutedEventArgs e) => _vm.ShowSaveFailDialog();

    /// <summary>保存が失敗に変わった瞬間に 1 回だけ（Android 3.701.0 F-2）。主はやり直し、副は閉じる。</summary>
    private async Task ShowSaveFailDialogAsync(SaveFailDialog d)
    {
        if (_saveFailDialog is not null) return;
        var dialog = new ContentDialog
        {
            XamlRoot = Nav.XamlRoot,
            Title = CellSheetLogic.SaveFailDialogTitle(d),
            Content = new TextBlock { Text = CellSheetLogic.SaveFailDialogBody, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = CellSheetLogic.SaveRetryButton,
            CloseButtonText = "閉じる",
            DefaultButton = ContentDialogButton.Primary,
        };
        _saveFailDialog = dialog;
        var result = await dialog.ShowAsync();
        _saveFailDialog = null;
        // やり直しも失敗したとき「まだ保存できていません」が同じ値でも出し直せるよう、先に閉じた状態へ戻す。
        _vm.DismissSaveFailDialog();
        if (result == ContentDialogResult.Primary) _vm.RetrySave();
    }

    private ContentDialog? _draftConfirmDialog;

    /// <summary>下書きで今の勤務表を置き換える前の確認（Android 3.679.0 の AlertDialog）。</summary>
    private async Task ShowDraftConfirmAsync(string msg)
    {
        if (_draftConfirmDialog is not null) return;
        var dialog = new ContentDialog
        {
            XamlRoot = Nav.XamlRoot,
            Title = "下書きで置き換えますか？",
            Content = new TextBlock { Text = msg, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = "置き換える",
            CloseButtonText = "置き換えない",
            DefaultButton = ContentDialogButton.Close,
        };
        _draftConfirmDialog = dialog;
        var result = await dialog.ShowAsync();
        _draftConfirmDialog = null;
        if (result == ContentDialogResult.Primary) _vm.GenerateSmartInitial(confirmed: true);
        else _vm.DismissDraftConfirm();
    }

    private ContentDialog? _csvImportDialog;

    /// <summary>[Android 3.727.1] 勤務表 CSV を反映する前の確認（取り込む人数と変わるセル・必須の前後・注意の 3 点まで）。引用符が閉じていないときは題と主ボタンが「読める部分だけ」になる。閉じるは取り込まない。</summary>
    private async Task ShowCsvImportPromptAsync(IReadOnlyList<string> lines)
    {
        var body = new StackPanel { Spacing = 6 };
        foreach (var l in lines) body.Children.Add(new TextBlock { Text = l, TextWrapping = TextWrapping.Wrap });
        var dialog = new ContentDialog
        {
            XamlRoot = Nav.XamlRoot,
            Title = _vm.Ui.CsvImportPartial ? CsvImportPreview.CsvPreviewPartialTitle : CsvImportPreview.CsvPreviewTitle,
            Content = body,
            PrimaryButtonText = _vm.Ui.CsvImportPartial ? MagiEngine.V6.CsvPartialImport.ConfirmLabel : CsvImportPreview.CsvPreviewConfirm,
            CloseButtonText = CsvImportPreview.CsvPreviewCancel,
            DefaultButton = _vm.Ui.CsvImportPartial ? ContentDialogButton.Close : ContentDialogButton.Primary,
        };
        _csvImportDialog = dialog;
        var result = await dialog.ShowAsync();
        _csvImportDialog = null;
        if (result == ContentDialogResult.Primary) _vm.ConfirmCsvImport();
        else _vm.CancelCsvImport();
    }

    /// <summary>[勤務表を作成する] Android <c>PreRunCheckSheet</c>。行を押すとセルへ、開いたボタンと同じ語の主ボタン（3.704.0 Q3）で始める。</summary>
    private async Task ShowPreRunCheckAsync(MagiEngine.V6.PreRunCheck.Summary sum)
    {
        var ui = _vm.Ui;
        var t = PreRunCheckText.Of(sum, ui);
        var panel = new StackPanel { Spacing = 8 };
        var dialog = new ContentDialog
        {
            XamlRoot = Nav.XamlRoot,
            Title = CellSheetLogic.PreRunTitle,
            Content = new ScrollViewer { Content = panel, MaxHeight = 520 },
            PrimaryButtonText = CellSheetLogic.PreRunProceedLabel(ui.HasResult),
            SecondaryButtonText = CellSheetLogic.PreRunCheckConditions,
            CloseButtonText = "閉じる",
            DefaultButton = ContentDialogButton.Primary,
        };
        // [Android 3.683.0] 期間・人数・時間の 1 行と登録条件の 1 行を先に。担当者が判断するのは、ここと作成後の問題の対応。
        panel.Children.Add(new TextBlock { Text = CellSheetLogic.PreRunPlanLine(ui.StartDate, ui.Days, ui.Staff, ui.BudgetSec,
            MagiEngine.V6.V6FinalPort.PostReserveSec + MagiEngine.V6.V6FinalPort.ChainReserveSec), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = CellSheetLogic.PreRunConditionLine(t.FloorRows.Count, t.RerunRows.Count, sum.WishOverCaps.Count, ui.ManualPins.Count), FontSize = 14, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
        if (ui.PreRunRepeatHint is { } hint) panel.Children.Add(new TextBlock { Text = hint, FontSize = 14, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
        Action? after = null;
        var toConditions = false;   // 設定へ着地する閉じ方＝「条件を確認する」として記録する（Kotlin onOpenLanding/onFixData）
        void Head(string text) => panel.Children.Add(new TextBlock { Text = "■ " + text, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        void Note(string text) => panel.Children.Add(new TextBlock { Text = text, FontSize = 14, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
        void Link(string label, Action go)
        {
            var b = new HyperlinkButton { Content = label, MinHeight = 44 };
            b.Click += (_, _) => { after = go; toConditions = true; dialog.Hide(); };
            panel.Children.Add(b);
        }
        // consult＝何度つくっても残る行だけ右端に「相談」（3.645.0/仕様 5.3。再作成で外れる行には出さない）。
        void Rows(IEnumerable<PreRunRow> rows, bool consult = false)
        {
            foreach (var r in rows)
            {
                FrameworkElement main;
                if (r.Staff is int i && r.Day is int j)
                {
                    var b = new HyperlinkButton { Content = new TextBlock { Text = r.Text, TextWrapping = TextWrapping.Wrap }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, MinHeight = 44 };
                    b.Click += (_, _) => { after = () => { if (r.Wish) OpenWishSheet(i, j); else OpenCell(i, j); }; dialog.Hide(); };
                    main = b;
                }
                else if (r.Landing is { } l)
                {
                    // [3.644.0] セルを持たない行は、その原因の入力箇所へ（押す前に行き先を 1 行で示す）。
                    var text = new StackPanel();
                    text.Children.Add(new TextBlock { Text = r.Text, TextWrapping = TextWrapping.Wrap });
                    text.Children.Add(new TextBlock { Text = "→ " + GuidedFixRules.LandingButtonLabel(l), FontSize = 14, Opacity = 0.8 });
                    var b = new HyperlinkButton { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, MinHeight = 44 };
                    b.Click += (_, _) => { after = () => GoEditLandingFrom(l, PreRunReturn()); toConditions = true; dialog.Hide(); };
                    main = b;
                }
                else main = new TextBlock { Text = r.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                if (!consult) { panel.Children.Add(main); continue; }
                var grid = new Grid { ColumnSpacing = 8 };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.Children.Add(main);
                var item = ConsultList.PreRun(r,
                    r.Staff is { } si && si >= 0 && si < ui.StaffNames.Count ? ui.StaffNames[si] : null,
                    r.Day is { } di ? ConsultList.IsoDate(ui.StartDate, di) : null);
                // このダイアログは組み直さないので、押した場で「相談」⇄「相談中＋取り消す」を置き換える（3.696.0 取り消し）。
                FrameworkElement ask = null!;
                void Swap(FrameworkElement next) { grid.Children.Remove(ask); ask = next; Grid.SetColumn(ask, 1); grid.Children.Add(ask); }
                FrameworkElement AskButton()
                {
                    var b = new HyperlinkButton { Content = "相談", MinHeight = 44 };
                    b.Click += (_, _) => { _vm.AddConsult(item); if (ConsultList.Match(_vm.Ui.Consults, item) is { } m) Swap(Consulted(m)); };
                    return b;
                }
                FrameworkElement Consulted(ConsultItem m)
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                    var chip = TagChip.Create(ConsultList.Done, MagiEngine.V6.MagiAccent.Orange);
                    chip.VerticalAlignment = VerticalAlignment.Center;
                    row.Children.Add(chip);
                    var undo = new HyperlinkButton { Content = ConsultList.UndoButton, MinHeight = 44 };
                    undo.Click += (_, _) => { _vm.CancelConsult(m); Swap(AskButton()); };
                    row.Children.Add(undo);
                    return row;
                }
                ask = ConsultList.Match(ui.Consults, item) is { } m0 ? Consulted(m0) : AskButton();
                Grid.SetColumn(ask, 1);
                grid.Children.Add(ask);
                panel.Children.Add(grid);
            }
        }
        if (t.FloorHeader is { } fh)
        {
            Head(fh); Note(PreRunCheckText.FloorNote); if (t.ZeroCapNote is { } zn) Note(zn); Rows(t.FloorRows, consult: true);
            if (t.HasWishRows && !NextActionGuide.WishTrialCandidatesOf(ui).IsEmpty) Link("ぶつかっている希望を見る", ShowWishConflicts);
        }
        if (t.RerunHeader is { } rh)
        {
            Head(rh); Note(PreRunCheckText.RerunNote); Rows(t.RerunRows);
            if (t.RerunRows.FirstOrDefault() is { } r0) Link("該当セルを見る", () => OpenCell(r0.Staff ?? 0, r0.Day ?? 0));
        }
        if (t.OverCapNote is { } on) { Head(PreRunCheckText.OverCapHead); Note(on); Rows(t.OverCapRows ?? Array.Empty<PreRunRow>(), consult: true); }
        if (t.WallLine is { } w)
        {
            Head("対象外のシフト（上限0）"); panel.Children.Add(new TextBlock { Text = w, TextWrapping = TextWrapping.Wrap });
            if (t.WallLanding is { } wl) Link(GuidedFixRules.LandingButtonLabel(wl), () => GoEditLandingFrom(wl, PreRunReturn()));
        }

        var background = false;
        var bg = new Button { Content = CellSheetLogic.PreRunBackground, MinHeight = 48, Margin = new Thickness(0, 8, 0, 0), Style = (Style)Application.Current.Resources["MagiOutlinedButtonStyle"] };
        bg.Click += (_, _) => { background = true; dialog.Hide(); };
        panel.Children.Add(bg);
        Note(CellSheetLogic.PreRunBackgroundNote);

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary) { _vm.ProceedPreRun(); return; }
        if (background) { _vm.DismissPreRun(new OpLogText.UiOp.PreRunBackground()); _vm.RunInBackground(); return; }
        _vm.DismissPreRun(result == ContentDialogResult.Secondary || toConditions ? new OpLogText.UiOp.PreRunCheckConditions() : null);
        if (result == ContentDialogResult.Secondary) GoEditLandingFrom(null, PreRunReturn());   // 「先にデータを直す」＝月次条件の先頭＋元の確認へ戻る
        after?.Invoke();
    }

    private static EditReturn PreRunReturn() => new(CellSheetLogic.PreRunTitle, EditReturn.PreRun);

    internal void ShowWishConflicts()
    {
        SelectTab("home");
        _ = MonthTab.Home.ShowWishConflictsAsync();
    }

    /// <summary>[S6] 今月タブの「設定を緩める候補」ダイアログを開く（セルシートの受け渡し。組は VM が持つので画面はどこからでも同じ）。</summary>
    internal void ShowRelaxTrial((int I, int J)? from = null)
    {
        SelectTab("home");
        _ = MonthTab.Home.ShowRelaxTrialAsync(from);
    }

    /// <summary>[phase9 #2] 勤務表CSVの書き出し。ピッカーの配線は設定タブに1つだけ置き、ここは委譲する。</summary>
    /// <summary>[phase9 #5] 「データを開く」（今月タブの空状態カード）。ピッカーは設定タブのものへ委譲。</summary>
    internal Task OpenDataAsync() =>
        GetOrCreateTab("settings") is SettingsView sv ? sv.OpenDataAsync() : Task.CompletedTask;

    internal Task<bool?> ExportScheduleCsvAsync() =>
        GetOrCreateTab("settings") is SettingsView sv ? sv.ExportCsvAsync() : Task.FromResult<bool?>(null);

    /// <summary>
    /// [違反箇所へのジャンプ] <c>AnalysisView</c>「違反の場所」から呼ばれる。勤務表タブへ切替え
    /// （左端の画面切り替えの選択表示も同期させる）てから、対象セルへスクロール＋一時ハイライト
    /// する（<see cref="ScheduleView.FocusCell"/>）。<see cref="ShowTab"/> が呼ばれた後は
    /// <c>_tabCache["schedule"]</c> に <see cref="ScheduleView"/> が必ず存在する（初回訪問でも
    /// このタイミングで構築される）。
    /// </summary>
    private void JumpToCell(int i, int j)
    {
        SelectTab("schedule");
        if (_tabCache["schedule"] is ScheduleView sv) sv.FocusCell(i, j);
    }

    /// <summary>今月タブから対象のセルへ移る（勤務表のそのセルへ送って強調するだけ。シートも開くのは <see cref="OpenCellSheet"/>・<see cref="OpenWishSheet"/>）。</summary>
    internal void OpenCell(int i, int j) => JumpToCell(i, j);

    /// <summary>巡回の先頭のように、勤務表のそのセルのシートを開く（Kotlin goTourItem(0)。ステータスの札と人員不足の手伝いの終わりの段が使う）。</summary>
    internal void OpenCellSheet(int i, int j)
    {
        SelectTab("schedule");
        if (_tabCache["schedule"] is ScheduleView sv) sv.OpenCellSheet(i, j);
    }

    /// <summary>勤務表のそのセルの希望の画面を開く（「ぶつかっている希望」と、つくる前の確認の希望の行から）。</summary>
    internal void OpenWishSheet(int i, int j)
    {
        SelectTab("schedule");
        if (_tabCache["schedule"] is ScheduleView sv) sv.OpenWishSheet(i, j);
    }

    /// <summary>勤務表タブの問題一覧を開く（今月タブの「問題をすべて見る」、Android 3.727.9）。</summary>
    internal void OpenProblemList()
    {
        SelectTab("schedule");
        if (_tabCache["schedule"] is ScheduleView sv) sv.OpenProblemList();
    }

    /// <summary>
    /// [フェーズ9] 未知のタグに対する防御（4タグはすべて実装済みのため通常は到達しない）。
    /// switch 式の網羅性を静的に証明できない以上、黙って空を出すよりは理由を画面に出す。
    /// </summary>
    private static UIElement PlaceholderTab(string label) => new TextBlock
    {
        Text = $"{label}タブは準備中です。",
        Margin = new Thickness(16),
        Style = (Style)Application.Current.Resources["MagiBodySmallTextStyle"],
        Opacity = 0.7,
    };

    /// <summary>
    /// フェーズ8の同梱フィクスチャ（Assets/sample_state_v6.json）を読み込む。フェーズ9で
    /// 「データを開く」導線（ファイルピッカー）に置き換わるまでの暫定入口。
    /// </summary>
    internal async Task LoadFixtureAsync()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "sample_state_v6.json");
        string json;
        try
        {
            json = await File.ReadAllTextAsync(path);
        }
        catch (Exception e)
        {
            HostContent.Children.Add(new TextBlock
            {
                Text = $"フィクスチャを読み込めませんでした: {e.GetType().Name}: {e.Message}（{path}）",
                Margin = new Thickness(16),
            });
            return;
        }
        _vm.LoadAsync(json);
    }
}
