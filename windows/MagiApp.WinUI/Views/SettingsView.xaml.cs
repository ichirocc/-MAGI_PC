using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using MagiApp.ViewModels;
using MagiEngine.V6;
using Microsoft.UI;
using MagiApp.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;

namespace MagiApp.WinUI.Views;

/// <summary>
/// [フェーズ9→データ入出力] 「設定」タブ。既存の <see cref="MagiViewModel"/> セッター（<c>SetWorkers</c>/
/// <c>SetBudget</c>/<c>SetV6Algorithm</c>/<c>SetSoftPolish</c>/<c>SetAgentAuto</c>/
/// <c>SetSearchStrength</c>、いずれもテスト済み）への薄い配線。
///
/// [双方向反映のガード] コントロールの初期値を <see cref="Render"/> でプログラム的に設定すると、
/// その代入自体が各コントロールの <c>ValueChanged</c>/<c>Toggled</c>/<c>SelectionChanged</c> を
/// 発火させ、セッターへ無意味な再代入ループが起きうる。<see cref="_syncingFromModel"/> を立てている
/// 間はイベントハンドラを no-op にすることで防ぐ（WinUI3の定石パターン）。
///
/// [データ入出力] 「データを開く/保存」（JSON、<see cref="MagiViewModel.LoadAsync"/>/
/// <see cref="MagiViewModel.ExportJson"/>）と「勤務表CSVの取込/書出」（<see cref="MagiViewModel.ImportCsvSmart"/>/
/// <see cref="MagiViewModel.ExportCsv"/>）を <see cref="FileOpenPicker"/>/<see cref="FileSavePicker"/> へ配線する
/// ——Kotlin原本ではこれらは Compose 側のファイル選択コード（<c>ui/MagiApp.kt</c>、Android の
/// <c>ActivityResultContracts</c>）が担っており <c>MagiViewModel.kt</c> の一部ではなかった。この移植でも
/// 同じ役割分担を保ち、UI層（このファイル）に置く。CSV取込のバイト列デコード（Shift-JIS/CP932 自動判定）
/// は <see cref="CsvEncoding.DecodeCsvBytes"/>（Kotlin原本 <c>decodeCsvBytes</c> の移植）。
///
/// [アンパッケージ実行でのピッカー] <see cref="FileOpenPicker"/>/<see cref="FileSavePicker"/> は
/// デスクトップアプリでは所有ウィンドウのハンドルが要る（<see cref="InitializeWithWindow"/>）ため、
/// <see cref="MainWindow"/> 自身を <paramref name="window"/> として受け取る。
///
/// [2026-09-02, 配線] 種類別CSV（職員/希望/各制約、<see cref="MagiViewModel.ImportStaffCsv"/> 等）・
/// 名簿CSV新規取込（<see cref="MagiViewModel.ImportRosterAs"/>、勤務表/希望のどちらとして取り込むか
/// ダイアログで選ばせる——<c>ImportCsvSmart</c> には無い選択肢）・操作ログ書き出し
/// （<see cref="MagiViewModel.ExportLogs"/>/<see cref="MagiViewModel.ExportLogsJson"/>）・新規作成
/// （<see cref="MagiViewModel.InitBlankState"/>）を追加。いずれもフェーズ9で移植・テスト済みだったが
/// この画面から一度も呼べなかった（<c>ImportCsvVariantAsync</c>/<c>ExportCsvVariantAsync</c> が
/// 共通のファイルI/Oエラーハンドリングを提供する）。
/// </summary>
public sealed partial class SettingsView : UserControl, ITabView
{
    private readonly MagiViewModel _vm;
    private readonly UiSubscription _uiSub;
    private readonly CoalescedRender _renderCoalescer;
    private readonly MainWindow _window;
    private bool _syncingFromModel;

    public SettingsView(MagiViewModel vm, MainWindow window)
    {
        _vm = vm;
        _window = window;
        InitializeComponent();
        SectionNav.SelectedIndex = 0;
        RenderWeightTable();
        _renderCoalescer = new CoalescedRender(DispatcherQueue, Render);
        _uiSub = new UiSubscription(_vm.Ui, OnUiChanged);
        _uiSub.Attach();
        Render();
        _window.AppUpdate.PropertyChanged += (_, _) => RenderUpdate();
        ZoomCombo.Items.Add("自動（おすすめ）");
        foreach (var p in UiZoom.Steps) ZoomCombo.Items.Add($"{p}%");
        _window.UiZoom.Changed += RenderZoom;
        RenderZoom();
        RenderUpdate();
    }

    private void RenderUpdate()
    {
        var update = _window.AppUpdate;
        AppVersionRow.Title = $"今の版 {update.CurrentText}";
        AppVersionRow.Note = update.Supported ? update.StatusText : "この版は更新を調べません（インストーラで入れた版だけが対象です）";
        CheckUpdateButton.IsEnabled = update.Supported && update.Stage is not (UpdateStage.Checking or UpdateStage.Downloading);
        _syncingFromModel = true;
        AutoUpdateToggle.IsOn = update.Supported && update.AutoCheck;
        AutoUpdateToggle.IsEnabled = update.Supported;
        _syncingFromModel = false;
    }

    private void OnCheckUpdateClick(object sender, RoutedEventArgs e) => _window.CheckForUpdate();

    private void OnAutoUpdateToggled(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        if (!_window.AppUpdate.SetAutoCheck(AutoUpdateToggle.IsOn)) _vm.Notify("設定を保存できませんでした。PCの空き容量を確かめてください", "W");
        RenderUpdate();
    }

    /// <inheritdoc/>
    public void SetShown(bool shown)
    {
        if (!shown) _uiSub.Detach();
        else if (_uiSub.Attach()) Render();
    }

    // [2026-09-10, カクつき/フリーズ対策] CoalescedRender のKDoc参照。
    private void OnUiChanged(object? sender, PropertyChangedEventArgs e) { if (!RunTick.Skips(e, _vm.Ui)) _renderCoalescer.Request(); }

    private void OnSectionNavChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SectionNav.SelectedItem is null) SectionNav.SelectedItem = e.RemovedItems.FirstOrDefault();   // Ctrl＋クリックで選択を外せない
        if ((SectionNav.SelectedItem as ListViewItem)?.Tag is not string key) return;
        foreach (var (pane, tag) in new (FrameworkElement, string)[] { (CalcPane, "calc"), (DisplayPane, "display"), (DataPane, "data"), (AdvancedPane, "advanced"), (LogPane, "log"), (UpdatePane, "update") })
            pane.Visibility = tag == key ? Visibility.Visible : Visibility.Collapsed;
        RootScroll.ChangeView(null, 0, null, true);
    }

    private void Render()
    {
        _syncingFromModel = true;
        try
        {
            var ui = _vm.Ui;
            WorkersSlider.Value = ui.Workers;
            WorkersSlider.IsEnabled = !ui.Running;
            WorkersRow.Title = $"同時に計算する数 {ui.Workers}";
            BudgetRow.Title = CellSheetLogic.BudgetShortLine(ui.BudgetSec);
            ToolTipService.SetToolTip(BudgetRow, CellSheetLogic.BudgetStatusLine(ui.BudgetSec, MagiEngine.V6.V6FinalPort.PostReserveSec + MagiEngine.V6.V6FinalPort.ChainReserveSec));
            var saveFailed = ui.SaveState == SaveState.Failed;
            SaveFailedBanner.Visibility = saveFailed ? Visibility.Visible : Visibility.Collapsed;
            SaveFailedBannerText.Text = CellSheetLogic.HomeSaveFailedLine;
            ChangeBudgetButton.Style = (Style)Application.Current.Resources[saveFailed ? "MagiOutlinedButtonStyle" : "MagiFilledButtonStyle"];
            ChangeBudgetButton.IsEnabled = !ui.Running;
            AgentAutoToggle.IsOn = ui.AgentAuto;
            AgentAutoRow.Title = AgentText.ToggleLabel;
            AgentAutoRow.Note = AgentText.ToggleNote;
            var chainOn = MagiViewModel.EjectionChainOn;
            EjectionChainCombo.SelectedIndex = chainOn ? 1 : 0;
            EjectionChainCombo.IsEnabled = !ui.Running;
            EjectionHardLegToggle.IsOn = MagiEngine.V6.PolishGate.EjectionPipelineHardLeg;
            EjectionHardLegToggle.IsEnabled = !ui.Running && chainOn;
            EjectionScopeCombo.SelectedIndex = MagiViewModel.EjectionScopeByKind ? 1 : 0;
            EjectionScopeCombo.IsEnabled = !ui.Running && chainOn;
            EjectionSecondsCombo.SelectedIndex = System.Array.IndexOf(EjectionSeconds, (int)(MagiEngine.V6.PolishGate.EjectionChainMaxMillis / 1000L));
            EjectionSecondsCombo.IsEnabled = !ui.Running && chainOn;
            NormalStallCombo.SelectedIndex = System.Array.IndexOf(NormalStallFractions, MagiEngine.V6.PolishGate.NormalStallFraction);
            NormalStallCombo.IsEnabled = !ui.Running;
            WishFloorCombo.SelectedIndex = MagiEngine.V6.PolishGate.WishConflictFloorMode == MagiEngine.V6.WishFloorMode.E0B ? 1 : 0;
            WishFloorCombo.IsEnabled = !ui.Running;
            ObjectiveMethodCombo.SelectedIndex = MagiEngine.V6.ObjectiveWeights.Method == MagiEngine.V6.ObjectiveMethod.Priority ? 1 : 0;
            ObjectiveMethodCombo.IsEnabled = !ui.Running;
            ObjectiveMethodRow.Note = MagiViewModel.ObjectiveMethodNote;
            LeftHandToggle.IsOn = ui.LeftHand;
            var strengthTag = ui.SearchStrength.ToString();
            SearchStrengthCombo.SelectedItem = SearchStrengthCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == strengthTag);
            SearchStrengthCombo.IsEnabled = !ui.Running;
            AptFairUnguardedToggle.IsOn = ui.AptFairToleranceUnguarded;
            var aptFairAllowed = MagiEngine.V6.ObjectiveWeights.AllowsAptFairTolerance();
            AptFairUnguardedToggle.IsEnabled = !ui.Running && ui.SearchStrength == SearchStrength.Thorough && aptFairAllowed;
            AptFairUnguardedRow.Note = MagiViewModel.AptFairNote(aptFairAllowed);

            var tag = ui.V6Algorithm.ToString();
            var match = AlgorithmCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == tag);
            if (match is not null) AlgorithmCombo.SelectedItem = match;
            AlgorithmCombo.IsEnabled = !ui.Running;

            SaveStateText.Visibility = ui.SaveState is SaveState.Dirty or SaveState.Saving ? Visibility.Visible : Visibility.Collapsed;
            SaveStateText.Text = ui.SaveState switch
            {
                SaveState.Dirty => "未保存の変更があります（まもなく自動保存します）",
                SaveState.Saving => "保存中…",
                SaveState.Failed => $"自動保存できていません。PCの空き容量を確かめてから「{CellSheetLogic.SaveRetryButton}」を押してください",
                _ => "",
            };
            SaveStateText.Foreground = (Brush)Application.Current.Resources[ui.SaveState == SaveState.Failed ? "MagiErrorBrush" : "MagiOnSurfaceVariantBrush"];
            RetrySaveButton.Visibility = Visibility.Collapsed;
            OpenDataButton.IsEnabled = !ui.Running;
            ImportCsvMenu.IsEnabled = !ui.Running;
            SaveDataButton.IsEnabled = ui.Loaded && !ui.Running;
            ExportCsvMenu.IsEnabled = ui.Loaded && !ui.Running;
            // [2026-09-02, 配線] CheckProblems（Kotlin原本 refreshCheck の直接呼び出し口。
            // 通常はデータ編集の各経路が末尾で自動的にRefreshCheck()するため未配線でも実害は薄いが、
            // Kotlin原本にはCSV取込後の再確認等のため編集を伴わない明示ボタンがある）。
            CheckProblemsButton.IsEnabled = ui.Loaded && !ui.Running;
            // [2026-09-02, 配線] RestorePreviousData（フェーズ9で移植・テスト済み）はこれまで
            // 呼び出し口が無かった。Ui.PrevBackupAvailable（「データを開く」直前の1世代退避が
            // 存在するか）が false の間はボタンごと隠す＝押しても何も起きないボタンを見せない。
            RestorePreviousDataRow.Visibility = ui.PrevBackupAvailable ? Visibility.Visible : Visibility.Collapsed;
            RestorePreviousDataButton.IsEnabled = !ui.Running;
            NewBlankDataButton.IsEnabled = !ui.Running;

            // 取り込みは読み込み前でも押せる（Import*Csv 自身が「先にデータを開いてください」を返す）。書き出しは読み込み後だけ。
            ExportLogsButton.IsEnabled = ui.Loaded && !ui.Running;
            ExportLogsJsonButton.IsEnabled = ui.Loaded && !ui.Running;

            RenderShiftColors(ui);
            RenderViolationColors(ui);
        }
        finally
        {
            _syncingFromModel = false;
        }
    }

    // ===== 表示色（クラスKDoc参照。RenderのXAML静的化が難しい可変長リスト2種） =====

    /// <summary>シフト記号の表示色。行=シフト1件、既定パレット色との差＝<c>Custom</c> が「既定に戻す」の有効/無効。</summary>
    /// <summary>
    /// [phase9 #22] 重み表（Kotlin原本 <c>WeightTableCard</c>、3.396.0 の文言）。<see cref="ObjectiveWeights.Table()"/>（選んだ方式の表）を重い順に描く＝
    /// 表示と最適化器が常に一致（複製しない）。1000 以上を「絶対に守る」、未満を「できれば守る」。英字符号（HARD/SOFT）は出さない。
    /// 起動時と方式を切り替えたときに組む。
    /// </summary>
    private void RenderWeightTable()
    {
        static string Fmt(double w) => w == System.Math.Floor(w) ? ((long)w).ToString() : w.ToString(System.Globalization.CultureInfo.InvariantCulture);
        WeightTableHost.Children.Clear();
        var sorted = ObjectiveWeights.Table().OrderByDescending(kv => kv.Weight).ToList();
        void Section(string title, IEnumerable<(string Key, double Weight)> rows, bool hard)
        {
            WeightTableHost.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0) });
            foreach (var (key, w) in rows)
            {
                var line = new Grid { ColumnSpacing = 8 };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var label = new TextBlock { Text = AnalysisView.BreakdownLabels.TryGetValue(key, out var jp) ? jp : key, FontSize = 14 };
                var weight = new TextBlock
                {
                    Text = "×" + Fmt(w), FontSize = 14, FontFamily = new FontFamily("Consolas"),
                    Foreground = hard ? (Brush)Application.Current.Resources["MagiErrorBrush"] : (Brush)Application.Current.Resources["MagiOnBackgroundBrush"],
                };
                Grid.SetColumn(label, 0); Grid.SetColumn(weight, 1);
                line.Children.Add(label); line.Children.Add(weight);
                WeightTableHost.Children.Add(line);
            }
        }
        Section("絶対に守る", sorted.Where(kv => kv.Weight >= 1000.0), hard: true);
        Section("できれば守る", sorted.Where(kv => kv.Weight < 1000.0), hard: false);
    }

    private void RenderShiftColors(UiState ui)
    {
        var colors = ui.Loaded ? _vm.ShiftColorList() : System.Array.Empty<MagiViewModel.ShiftColorView>();
        if (!PanelCache.Refill(ShiftColorList, colors)) return;
        foreach (var sc in colors)
        {
            var kigou = sc.Kigou;
            ShiftColorList.Children.Add(BuildColorRow(
                $"{sc.Name}（{sc.Kigou}）", sc.Hex, sc.Custom,
                hex => _vm.SetShiftColor(kigou, hex),
                () => _vm.ResetShiftColor(kigou)));
        }
    }

    /// <summary>違反の基準色（必須/要調整の2行）＋族別の個別色（19族、未設定は基準色へフォールバック）。</summary>
    private void RenderViolationColors(UiState ui)
    {
        var refillBase = PanelCache.Refill(ViolationBaseColorList, ui.Loaded, ui.ViolationColorHex, ui.ViolationSoftColorHex);
        var refillFamily = PanelCache.Refill(ViolationFamilyColorList, ui.Loaded, ui.ViolationColorHex, ui.ViolationSoftColorHex, ui.ViolationFamilyColorHex);
        if (!ui.Loaded) return;

        var hardResolved = string.IsNullOrWhiteSpace(ui.ViolationColorHex) ? ColorHex.DefaultHardVioHex : ui.ViolationColorHex;
        var softResolved = string.IsNullOrWhiteSpace(ui.ViolationSoftColorHex) ? ColorHex.DefaultSoftVioHex : ui.ViolationSoftColorHex;

        if (refillBase)
        {
            ViolationBaseColorList.Children.Add(BuildColorRow(
                "必須違反の枠色", hardResolved, !string.IsNullOrWhiteSpace(ui.ViolationColorHex),
                hex => _vm.SetViolationColor(hex), () => _vm.ResetViolationColor()));
            ViolationBaseColorList.Children.Add(BuildColorRow(
                "要調整（ソフト違反）の枠色", softResolved, !string.IsNullOrWhiteSpace(ui.ViolationSoftColorHex),
                hex => _vm.SetViolationSoftColor(hex), () => _vm.ResetViolationSoftColor()));
        }

        if (!refillFamily) return;
        // [MirrorKeys.All=19族。ScheduleView.ResolveVioBrush と同じ優先順位（族別→基準色→既定色）で
        //  解決した色をそのままスウォッチに出す＝設定画面とグリッドの見え方が食い違わない。]
        foreach (var family in MirrorKeys.All)
        {
            var hard = MirrorKeys.Hard.Contains(family);
            var baseResolved = hard ? hardResolved : softResolved;
            ui.ViolationFamilyColorHex.TryGetValue(family, out var famHex);
            var custom = !string.IsNullOrWhiteSpace(famHex);
            var resolved = custom ? famHex! : baseResolved;
            var label = AnalysisView.BreakdownLabels.TryGetValue(family, out var jp) ? jp : family;
            ViolationFamilyColorList.Children.Add(BuildColorRow(
                label, resolved, custom,
                hex => _vm.SetViolationFamilyColor(family, hex),
                () => _vm.ResetViolationFamilyColor(family)));
        }
    }

    /// <summary>色設定1行＝スウォッチ＋ラベル＋「変更」（フライアウトの簡易カラーピッカー）＋「既定に戻す」。</summary>
    private FrameworkElement BuildColorRow(string label, string resolvedHex, bool custom, Action<string> onSet, Action onReset)
    {
        var swatch = new Border
        {
            Width = 20,
            Height = 20,
            // [トークン非適用, 意図的な微調整値] 20x20の小スウォッチの角丸=4はMagiCornerXS(10)より
            // 60%小さく7段階スケールの対象外（小スウォッチに対して10だと丸すぎて視認性が落ちる）。
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(ColorHex.Parse(resolvedHex, Colors.Gray)),
            BorderBrush = new SolidColorBrush(Colors.Gray),
            // [トークン非適用, 意図的な微調整値] 枠線幅=1はヘアライン境界線で、スペーシング/角丸
            // スケール（最小4）の対象外（枠線幅は別カテゴリのトークン）。
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
        };
        // [2026-09-10, 可読性] MagiThemeタイポスケールの本文最小(14)まで引き上げ済み（据え置きを解消）。
        var labelBlock = new TextBlock
        {
            Text = label,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 180,
            TextWrapping = TextWrapping.Wrap,
        };
        // 左右=MagiSpacingSM(8)と厳密一致。上下=2はXS(4)から50%乖離＝ボタンを縦に詰める意図的な
        // 微調整値のためトークン化せず残す（見た目を変えない範囲でのみ左右をトークン化）。
        var changeButton = new Button
        {
            Content = "変更",
            Padding = new Thickness((double)Application.Current.Resources["MagiSpacingSM"], 2, (double)Application.Current.Resources["MagiSpacingSM"], 2),
        };
        changeButton.Flyout = BuildColorPickerFlyout(resolvedHex, onSet);
        var resetButton = new Button
        {
            Content = "既定に戻す",
            Padding = new Thickness((double)Application.Current.Resources["MagiSpacingSM"], 2, (double)Application.Current.Resources["MagiSpacingSM"], 2),
            IsEnabled = custom,
        };
        resetButton.Click += (_, _) => onReset();

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(swatch);
        row.Children.Add(labelBlock);
        row.Children.Add(changeButton);
        row.Children.Add(resetButton);
        return row;
    }

    /// <summary>
    /// [2026-09-11, Windows11「設定 &gt; 個人設定 &gt; 色」風UIへ刷新, ユーザー指示]
    /// 色ピッカー（Kotlin原本 <c>ColorPickerDialog</c>、3.460.0の36色パレットを踏襲）。
    /// Windows11設定アプリの配色ページと同じ見た目——丸いプリセットを横一列（収まらない分は横スクロール）に
    /// 並べ、現在値と一致するタイルに ✓、末尾に「その他の色」円。そこをタップすると
    /// <see cref="Microsoft.UI.Xaml.Controls.ColorPicker"/>（色域＋色相スライダー＋16進/RGB入力の
    /// Windows標準カラーピッカー）がその場に展開する（同じ場所に本物を使うのが最も確実に「設定アプリと
    /// 同じ」を実現する＝手組みの色域/スライダーは作らない）。旧実装（フライアウト内の6×6グリッド＋
    /// 別立ての16進テキスト欄）はこの1メソッドへ統合し、16進入力はColorPicker自身のIsHexInputVisibleに
    /// 一本化（重複した自前パースを撤去）。
    /// </summary>
    private Flyout BuildColorPickerFlyout(string currentHex, Action<string> onSet)
    {
        var flyout = new Flyout();
        var panel = new StackPanel { Spacing = 8, Padding = new Thickness((double)Application.Current.Resources["MagiSpacingXS"]), MinWidth = 280 };

        var current = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        current.Children.Add(new Border
        {
            Width = 28, Height = 28, CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(ColorHex.Parse(currentHex, Colors.Gray)),
            BorderBrush = new SolidColorBrush(Colors.Gray), BorderThickness = new Thickness(1),
        });
        // [Android 3.515.4同期] ピッカーの見出し=labelMedium（docs/DESIGN.md §3.3）。
        var pickerLabelStyle = (Style)Application.Current.Resources["MagiLabelMediumTextStyle"];
        current.Children.Add(new TextBlock { Text = "現在の色", Style = pickerLabelStyle, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(current);
        panel.Children.Add(new TextBlock { Text = "色を選ぶ", Style = pickerLabelStyle, Opacity = 0.8 });

        // [Windows11風] プリセットは丸いタイルを横一列に（旧: 角丸4pxの正方形6×6グリッド）。
        var swatchRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var hex in ShiftColorPalette.All)
        {
            var selected = string.Equals(hex, currentHex?.Trim(), StringComparison.OrdinalIgnoreCase);
            var tile = new Button
            {
                Width = 44, Height = 44, Padding = new Thickness(0), CornerRadius = new CornerRadius(22),
                Background = new SolidColorBrush(ColorHex.Parse(hex, Colors.Gray)),
                BorderBrush = selected ? (Brush)Application.Current.Resources["MagiPrimaryBrush"] : new SolidColorBrush(Colors.Gray),
                BorderThickness = new Thickness(selected ? 3 : 1),
                Content = selected
                    ? new TextBlock { Text = "✓", FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = new SolidColorBrush(ColorHex.Parse(ShiftColorPalette.PickFg(hex), Colors.Black)) }
                    : null,
            };
            // [a11y] 色のみの選択肢に読み上げ名を付与（原本と同じ文言）。
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, "色 " + hex + (selected ? "・選択中" : ""));
            tile.Click += (_, _) => { onSet(hex); flyout.Hide(); };
            swatchRow.Children.Add(tile);
        }

        // [Windows11風] 列の末尾＝「その他の色」円。タップで下にColorPickerを展開する
        // （Windows11設定の配色ページと同じ「行の最後がカスタムカラーへの入口」という配置）。
        var picker = new ColorPicker
        {
            Color = ColorHex.Parse(currentHex, Colors.Gray),
            IsAlphaEnabled = false,
            IsHexInputVisible = true,
            Visibility = Visibility.Collapsed,
        };
        var applyCustomButton = new Button { Content = "この色を使う", HorizontalAlignment = HorizontalAlignment.Stretch, Visibility = Visibility.Collapsed };
        applyCustomButton.Click += (_, _) => { onSet(ColorHex.ToHex(picker.Color)); flyout.Hide(); };

        var customTile = new Button
        {
            Width = 44, Height = 44, Padding = new Thickness(0), CornerRadius = new CornerRadius(22),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderBrush = new SolidColorBrush(Colors.Gray), BorderThickness = new Thickness(1),
            Content = new TextBlock { Text = "+", FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(customTile, "その他の色（カスタムカラー）");
        customTile.Click += (_, _) =>
        {
            var expand = picker.Visibility != Visibility.Visible;
            picker.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            applyCustomButton.Visibility = picker.Visibility;
        };
        swatchRow.Children.Add(customTile);

        panel.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = swatchRow,
        });
        panel.Children.Add(picker);
        panel.Children.Add(applyCustomButton);

        flyout.Content = panel;
        return flyout;
    }

    // ===== データ入出力（クラスKDoc参照） =====

    private async Task<StorageFile?> PickOpenFileAsync(string extension)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(extension);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(_window));
        return await picker.PickSingleFileAsync();
    }

    private async Task<StorageFile?> PickSaveFileAsync(string friendlyName, string extension, string suggestedName)
    {
        var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = suggestedName };
        picker.FileTypeChoices.Add(friendlyName, new List<string> { extension });
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(_window));
        return await picker.PickSaveFileAsync();
    }

    /// <summary>
    /// [2026-09-02, エラーハンドリングの欠落を解消] 旧実装は<c>FileOpenPicker</c>/<c>FileIO</c>の失敗
    /// （権限拒否・ディスク容量不足・ファイルロック等）を素通りさせていた。<c>async void</c>イベント
    /// ハンドラでの未処理例外はWinUI3ではアプリごとクラッシュしうるため、<see cref="MagiViewModel.NotifyOpenFailure"/>
    /// （用意済みだが呼び出し口が無かった）で受け止める。読込成功時は <see cref="MagiViewModel.LoadAsync"/>
    /// 自身が完了メッセージを出すため、ここで重ねて通知しない（クラスKDoc「成功時は呼ばない」参照）。
    /// （この説明は <see cref="OnOpenDataClick"/> の経緯。定数の直前に残っていたので所属を明記する。）
    /// </summary>
    /// <remarks>
    /// [レビュー指摘 2026-09-04] 取込ファイルを**上限つき**で読む（Android の <c>readAtMost</c>/32MiB と同じ）。
    /// 旧: <c>FileIO.ReadBufferAsync</c> で全体を無制限に読み、IBuffer/byte[]/string が同時に存在して
    /// 大きなファイルでメモリがサイズの数倍になりアプリが落ちた。サイズ情報を先に見て拒否し、
    /// 信用できない場合に備えてストリーム側でも読み切らずに中断する。
    /// JSON／勤務表CSV／種類別CSV／名簿CSV の全入口が通る。
    /// </remarks>
    private const long MaxImportBytes = 32L * 1024 * 1024;

    private static async Task<byte[]> ReadImportBytesAsync(StorageFile file)
    {
        var tooBig = new System.IO.IOException($"ファイルが大きすぎます（{MaxImportBytes / 1024 / 1024}MB まで）");
        var props = await file.GetBasicPropertiesAsync();
        if (props.Size > (ulong)MaxImportBytes) throw tooBig;
        using var stream = await file.OpenStreamForReadAsync();
        using var ms = new System.IO.MemoryStream();
        var buf = new byte[64 * 1024];
        long total = 0;
        int n;
        while ((n = await stream.ReadAsync(buf, 0, buf.Length)) > 0)
        {
            total += n;
            if (total > MaxImportBytes) throw tooBig;
            ms.Write(buf, 0, n);
        }
        return ms.ToArray();
    }

    private async void OnOpenDataClick(object sender, RoutedEventArgs e) => await OpenDataAsync();

    /// <summary>「データを開く」。今月タブの空状態カードからも呼ばれる（phase9 #5）。</summary>
    internal async Task OpenDataAsync()
    {
        try
        {
            var file = await PickOpenFileAsync(".json");
            if (file is null) return;
            var bytes = await ReadImportBytesAsync(file);
            var text = CsvEncoding.DecodeCsvBytes(bytes);
            _vm.LoadAsync(text);
        }
        catch (Exception ex)
        {
            _vm.NotifyOpenFailure(MagiViewModel.IoOutcome.Fail(ex), "データ");
        }
    }

    /// <summary>[2026-09-02] 保存は成功時も必ず通知する（<see cref="MagiViewModel.NotifySave"/> クラスKDoc参照
    /// ——ExportJson自体はI/Oを行わないため、成功の事実を伝えるのはここの責務）。</summary>
    private async void OnSaveDataClick(object sender, RoutedEventArgs e)
    {
        var json = _vm.ExportJson();
        if (json is null) { _vm.Notify("保存するデータがありません。データを開くか新しくつくると保存できます", "W"); return; }
        try
        {
            var file = await PickSaveFileAsync("MAGI データ (JSON)", ".json", "magi_state");
            if (file is null) return;
            await FileIO.WriteTextAsync(file, json);
            _vm.NotifySave(MagiViewModel.IoOutcome.Ok(), "データ");
        }
        catch (Exception ex)
        {
            _vm.NotifySave(MagiViewModel.IoOutcome.Fail(ex), "データ");
        }
    }

    /// <summary>[2026-09-02] OnOpenDataClick と同じ理由。<see cref="MagiViewModel.ImportCsvSmart"/> 自身が
    /// 取込結果（成功/失敗いずれも）を通知するため、ここではファイルI/O自体の失敗だけを受け持つ。</summary>
    private async void OnImportCsvClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var file = await PickOpenFileAsync(".csv");
            if (file is null) return;
            var bytes = await ReadImportBytesAsync(file);
            var text = CsvEncoding.DecodeCsvBytes(bytes);
            _vm.ImportCsvSmart(text);
        }
        catch (Exception ex)
        {
            _vm.NotifyOpenFailure(MagiViewModel.IoOutcome.Fail(ex), "勤務表CSV");
        }
    }

    /// <summary>[2026-09-02] OnSaveDataClick と同じ理由。</summary>
    private async void OnExportCsvClick(object sender, RoutedEventArgs e) => await ExportCsvAsync();

    /// <summary>勤務表CSVの書き出し。今月タブの処方箋カード「印刷・書き出し」からも呼ばれる（phase9 #2）。null＝書き出さなかった（無し・取消）。</summary>
    internal async Task<bool?> ExportCsvAsync()
    {
        var csv = _vm.ExportCsv();
        if (csv is null) { _vm.Notify("書き出す勤務表がありません。データを開いて勤務表をつくると書き出せます", "W"); return null; }
        try
        {
            var file = await PickSaveFileAsync("勤務表CSV", ".csv", "magi_schedule");
            if (file is null) return null;
            await FileIO.WriteTextAsync(file, csv);
            _vm.NotifySave(MagiViewModel.IoOutcome.Ok(), "勤務表CSV");
            return true;
        }
        catch (Exception ex)
        {
            _vm.NotifySave(MagiViewModel.IoOutcome.Fail(ex), "勤務表CSV");
            return false;
        }
    }

    /// <summary>[2026-09-02, 配線] RefreshCheck（クラスKDoc参照。Kotlin原本 <c>DataActionsCard</c>の
    /// 「問題がないか調べる」ボタン相当）。編集を伴わずに違反チェックだけをやり直したい場合
    /// （CSV取込後の確認等）の直接呼び出し口。ファイルI/Oを伴わないのでピッカーは不要。</summary>
    private void OnCheckProblemsClick(object sender, RoutedEventArgs e) => _vm.RefreshCheck();

    private void OnRetrySaveClick(object sender, RoutedEventArgs e) => _vm.RetrySave();

    /// <summary>[2026-09-02, 配線] RestorePreviousData（クラスKDoc参照）。ファイルI/Oを伴わない
    /// （ディスク上の退避ファイルを読むだけ）のでピッカーは不要、ボタン1つで完結する。</summary>
    private void OnRestorePreviousDataClick(object sender, RoutedEventArgs e) => _vm.RestorePreviousData();

    /// <summary>[2026-09-02, 配線] InitBlankState（クラスKDoc参照）は「データを開く」以外に
    /// データ作成の起点が無かったギャップを埋める。呼ぶと現在のデータは Load() 経路の退避
    /// （<see cref="MagiViewModel.RestorePreviousData"/>）で復元可能なので、確認は軽めに留める。</summary>
    private async void OnNewBlankDataClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "新規作成しますか？",
            Content = new TextBlock
            {
                Text = "今のデータを離れ、最小構成（シフト1・グループ1・職員1・31日）から作り直します。" +
                       "今の内容は退避されるため、「「データを開く」前の状態に戻す」で戻せます。",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "新規作成する",
            CloseButtonText = "作成しない",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        _vm.InitBlankState();
    }

    /// <summary>種類別CSV取込の共通ハンドラ（<see cref="OnImportCsvClick"/> と同型）。
    /// 取込結果そのもののメッセージ（成功件数・失敗理由）は各 Import*Csv 自身が
    /// <c>Ui.Message</c>/<c>LogOp</c> で報告するため、ここではファイルI/O自体の失敗だけを受け持つ。</summary>
    private async Task ImportCsvVariantAsync(Action<string> importer, string what)
    {
        try
        {
            var file = await PickOpenFileAsync(".csv");
            if (file is null) return;
            var bytes = await ReadImportBytesAsync(file);
            var text = CsvEncoding.DecodeCsvBytes(bytes);
            importer(text);
        }
        catch (Exception ex)
        {
            _vm.NotifyOpenFailure(MagiViewModel.IoOutcome.Fail(ex), what);
        }
    }

    /// <summary>種類別CSV書出の共通ハンドラ（<see cref="OnExportCsvClick"/> と同型）。
    /// [2026-09-02, 配線] <paramref name="content"/> が null（未読込等）の場合、Kotlin原本
    /// （<c>ui/MagiApp.kt</c> の各 save*Launcher コールバック）は <c>vm.notify("...がありません", "W")</c>
    /// で明示的にユーザーへ通知する（従来の「静かに何もしない」は Kotlin から外れた挙動だった）。</summary>
    private async Task ExportCsvVariantAsync(string? content, string friendlyName, string extension, string suggestedName)
    {
        if (content is null)
        {
            _vm.Notify(friendlyName.Contains("ログ")
                ? "書き出すログがありません。勤務表をつくるなどの操作をするとログが残ります"
                : $"{friendlyName}に書き出す内容がありません。データを開くと書き出せます", "W");
            return;
        }
        try
        {
            var file = await PickSaveFileAsync(friendlyName, extension, suggestedName);
            if (file is null) return;
            await FileIO.WriteTextAsync(file, content);
            _vm.NotifySave(MagiViewModel.IoOutcome.Ok(), friendlyName);
        }
        catch (Exception ex)
        {
            _vm.NotifySave(MagiViewModel.IoOutcome.Fail(ex), friendlyName);
        }
    }

    private async void OnImportStaffCsvClick(object sender, RoutedEventArgs e) => await ImportCsvVariantAsync(_vm.ImportStaffCsv, "職員一覧CSV");
    private async void OnImportWishesCsvClick(object sender, RoutedEventArgs e) => await ImportCsvVariantAsync(_vm.ImportWishesCsv, "希望シフトCSV");
    private async void OnImportConstraintsCsvClick(object sender, RoutedEventArgs e) => await ImportCsvVariantAsync(_vm.ImportConstraintsCsv, "各制約CSV");

    private async void OnImportShiftColorsCsvClick(object sender, RoutedEventArgs e) => await ImportCsvVariantAsync(_vm.ImportShiftColorsCsv, "シフト色CSV");
    private async void OnExportShiftColorsCsvClick(object sender, RoutedEventArgs e) =>
        await ExportCsvVariantAsync(_vm.ExportShiftColorsCsv(), "シフト色CSV", ".csv", "magi_shift_colors");

    private async void OnExportStaffCsvClick(object sender, RoutedEventArgs e) =>
        await ExportCsvVariantAsync(_vm.ExportStaffCsv(), "職員一覧CSV", ".csv", "magi_staff");
    private async void OnExportWishesCsvClick(object sender, RoutedEventArgs e) =>
        await ExportCsvVariantAsync(_vm.ExportWishesCsv(), "希望シフトCSV", ".csv", "magi_wishes");
    private async void OnExportConstraintsCsvClick(object sender, RoutedEventArgs e) =>
        await ExportCsvVariantAsync(_vm.ExportConstraintsCsv(), "各制約CSV", ".csv", "magi_constraints");
    private async void OnExportLogsClick(object sender, RoutedEventArgs e) =>
        await ExportCsvVariantAsync(_vm.ExportLogs(), "操作ログ", ".txt", "magi_logs");
    private async void OnExportLogsJsonClick(object sender, RoutedEventArgs e) =>
        await ExportCsvVariantAsync(_vm.ExportLogsJson(), "操作ログ(JSON)", ".json", "magi_logs");

    /// <summary>
    /// [2026-09-02, 配線] ImportRosterAs（クラスKDoc参照）。<see cref="MagiViewModel.ImportCsvSmart"/>
    /// （<see cref="OnImportCsvClick"/>）が既に名簿形式CSVを自動検出して「勤務表」として新規取込む
    /// のに対し、こちらは「希望として取込む」を明示的に選べる版——ImportCsvSmartには無い選択肢。
    /// この取込はデータ全体を新規に置き換えるため、種類別CSV(職員/希望/各制約=既存へ重ねる)とは別枠。
    /// </summary>
    private async void OnImportRosterClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var file = await PickOpenFileAsync(".csv");
            if (file is null) return;
            var bytes = await ReadImportBytesAsync(file);
            var text = CsvEncoding.DecodeCsvBytes(bytes);
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "どちらとして取り込みますか？",
                Content = new TextBlock
                {
                    Text = "表の中身を「勤務表（初期割当）」として取り込むか、「希望シフト」として取り込むかを選んでください。" +
                           "この取込は今のデータを新規データへ置き換えます（「「データを開く」前の状態に戻す」で戻せます）。",
                    TextWrapping = TextWrapping.Wrap,
                },
                PrimaryButtonText = "勤務表として取り込む",
                SecondaryButtonText = "希望シフトとして取り込む",
                CloseButtonText = "取り込まない",
                DefaultButton = ContentDialogButton.Close,
            };
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary) _vm.ImportRosterAs(text, asWishes: false);
            else if (result == ContentDialogResult.Secondary) _vm.ImportRosterAs(text, asWishes: true);
        }
        catch (Exception ex)
        {
            _vm.NotifyOpenFailure(MagiViewModel.IoOutcome.Fail(ex), "名簿CSV");
        }
    }

    private void OnWorkersChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncingFromModel) return;
        _vm.SetWorkers((int)e.NewValue);
    }

    /// <summary>「組む時間を選ぶ」（Android 3.727.88 <c>BudgetPickerSheet</c>）。タイルは <see cref="CellSheetLogic.BudgetPresetSecs"/> とユーザー指定（2〜10分を 1 分ずつ）。</summary>
    private async void OnChangeBudgetClick(object sender, RoutedEventArgs e)
    {
        var chosen = _vm.Ui.BudgetSec;
        var radios = new RadioButtons();
        foreach (var sec in CellSheetLogic.BudgetPresetSecs)
            radios.Items.Add(new RadioButton { Content = CellSheetLogic.BudgetText(sec), Tag = sec, MinHeight = 48 });
        var customRadio = new RadioButton { Content = "ユーザー指定", Tag = -1, MinHeight = 48 };
        radios.Items.Add(customRadio);
        var minus = new Button { Content = "− 1分", MinHeight = 48 };
        var plus = new Button { Content = "＋ 1分", MinHeight = 48 };
        var value = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
        var stepper = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { minus, value, plus } };
        void Refresh()
        {
            var custom = ReferenceEquals(radios.SelectedItem, customRadio);
            stepper.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
            value.Text = CellSheetLogic.BudgetText(chosen);
            minus.IsEnabled = chosen > MagiViewModel.MinBudgetSec;
            plus.IsEnabled = chosen < MagiViewModel.MaxBudgetSec;
        }
        minus.Click += (_, _) => { chosen = CellSheetLogic.BudgetCustomStep(chosen, -1); Refresh(); };
        plus.Click += (_, _) => { chosen = CellSheetLogic.BudgetCustomStep(chosen, 1); Refresh(); };
        radios.SelectedItem = radios.Items.OfType<RadioButton>().FirstOrDefault(r => (int)r.Tag == chosen) ?? customRadio;
        radios.SelectionChanged += (_, _) =>
        {
            if (radios.SelectedItem is RadioButton { Tag: int t } && t > 0) chosen = t;
            else chosen = CellSheetLogic.BudgetCustomStep(chosen, 0);
            Refresh();
        };
        Refresh();
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "組む時間を選ぶ",
            Content = new StackPanel { Spacing = 12, Children = { radios, stepper } },
            PrimaryButtonText = "この時間にする",
            CloseButtonText = "閉じる",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        _vm.SetBudget(chosen);
    }


    private void RenderZoom() => ZoomCombo.SelectedIndex = _window.UiZoom.Percent == UiZoom.Auto ? 0 : UiZoom.Steps.ToList().IndexOf(_window.UiZoom.Percent) + 1;

    private void OnZoomChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ZoomCombo.SelectedIndex < 0) return;
        _window.SetZoom(ZoomCombo.SelectedIndex == 0 ? UiZoom.Auto : UiZoom.Steps[ZoomCombo.SelectedIndex - 1]);
    }

    private void OnLeftHandToggled(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => _vm.Ui.LeftHand = LeftHandToggle.IsOn;

    private static readonly double[] NormalStallFractions = { 0.5, 0.7, 0.9 };
    private static readonly int[] EjectionSeconds = { 3, 6, 10 };

    private void OnEjectionChainChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFromModel || EjectionChainCombo.SelectedIndex < 0) return;
        var on = EjectionChainCombo.SelectedIndex == 1;
        if (on == MagiViewModel.EjectionChainOn) return;
        _vm.SetEjectionChain(on);
        EjectionHardLegToggle.IsEnabled = on; EjectionScopeCombo.IsEnabled = on; EjectionSecondsCombo.IsEnabled = on;
    }

    private void OnEjectionHardLegToggled(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        MagiEngine.V6.PolishGate.EjectionPipelineHardLeg = EjectionHardLegToggle.IsOn;
    }

    private void OnEjectionScopeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFromModel || EjectionScopeCombo.SelectedIndex < 0) return;
        var byKind = EjectionScopeCombo.SelectedIndex == 1;
        if (byKind != MagiViewModel.EjectionScopeByKind) _vm.SetEjectionScope(byKind);
    }

    private void OnEjectionSecondsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFromModel || EjectionSecondsCombo.SelectedIndex < 0) return;
        MagiEngine.V6.PolishGate.EjectionChainMaxMillis = EjectionSeconds[EjectionSecondsCombo.SelectedIndex] * 1000L;
    }

    private void OnNormalStallChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFromModel || NormalStallCombo.SelectedIndex < 0) return;
        MagiEngine.V6.PolishGate.NormalStallFraction = NormalStallFractions[NormalStallCombo.SelectedIndex];
    }

    private void OnWishFloorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFromModel || WishFloorCombo.SelectedIndex < 0) return;
        MagiEngine.V6.PolishGate.WishConflictFloorMode = WishFloorCombo.SelectedIndex == 1 ? MagiEngine.V6.WishFloorMode.E0B : MagiEngine.V6.WishFloorMode.Off;
    }

    private void OnObjectiveMethodChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFromModel || ObjectiveMethodCombo.SelectedIndex < 0) return;
        var m = ObjectiveMethodCombo.SelectedIndex == 1 ? MagiEngine.V6.ObjectiveMethod.Priority : MagiEngine.V6.ObjectiveMethod.Weights;
        if (m == MagiEngine.V6.ObjectiveWeights.Method) return;
        _vm.SetObjectiveMethod(m);
        RenderWeightTable();
        Render();
    }

    private void OnAgentAutoToggled(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        _vm.SetAgentAuto(AgentAutoToggle.IsOn);
    }

    private void OnSearchStrengthChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFromModel) return;
        var tag = (SearchStrengthCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        if (tag is null || !Enum.TryParse<SearchStrength>(tag, out var strength)) return;
        _vm.SetSearchStrength(strength);
    }

    private void OnAptFairUnguardedToggled(object sender, RoutedEventArgs e)
    {
        if (_syncingFromModel) return;
        _vm.SetAptFairToleranceUnguarded(AptFairUnguardedToggle.IsOn);
    }

    private void OnAlgorithmChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFromModel) return;
        var tag = (AlgorithmCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        if (tag is null || !Enum.TryParse<V6Algorithm>(tag, out var algo)) return;
        _vm.SetV6Algorithm(algo);
    }
}
