using System.ComponentModel;
using MagiApp.ViewModels;
using MagiApp.WinUI.Controls;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MagiApp.WinUI.Views;

/// <summary>「今月」の画面（Android 3.727.181 の今月タブ）。流れの帯と 1 本のスクロールを持ち、中身は <see cref="HomeView"/> と <see cref="AnalysisView"/>。</summary>
public sealed partial class MonthView : UserControl, ITabView
{
    private readonly MagiViewModel _vm;
    private readonly MainWindow _window;
    private readonly UiSubscription _uiSub;
    private readonly CoalescedRender _renderCoalescer;
    private readonly AnalysisView _problems;

    internal HomeView Home { get; }

    internal MonthView(MagiViewModel vm, MainWindow window, AnalysisView problems)
    {
        _vm = vm;
        _window = window;
        _problems = problems;
        Home = new HomeView(vm, window);
        InitializeComponent();
        TopHost.Content = Home;
        ProblemsHost.Content = problems;
        problems.HostDiagnosis(Home.DetachDiagnosis());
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
        Home.SetShown(shown);
        _problems.SetShown(shown);
    }

    private void OnUiChanged(object? sender, PropertyChangedEventArgs e) { if (!RunTick.Skips(e, _vm.Ui)) _renderCoalescer.Request(); }

    private static Brush BrushOf(string key) => (Brush)Application.Current.Resources[key];

    private void Render()
    {
        var ui = _vm.Ui;
        FlowGrid.Visibility = ui.Loaded ? Visibility.Visible : Visibility.Collapsed;
        if (!ui.Loaded) return;
        var steps = _vm.MonthFlowNow();
        if (PanelCache.Same(FlowGrid, string.Join("|", steps))) return;
        FlowGrid.Children.Clear();
        for (var i = 0; i < steps.Count; i++)
        {
            var step = StepButton(steps[i], i);
            Grid.SetColumn(step, i);
            FlowGrid.Children.Add(step);
        }
    }

    /// <summary>流れの 1 段。済み＝✓、見直しあり＝!、いま＝主色の番号と太い枠（色だけに頼らない）。</summary>
    private Button StepButton(FlowStep s, int i)
    {
        var (mark, bg, fg) = s.State switch
        {
            FlowState.Now => ($"{i + 1}", "MagiPrimaryBrush", "MagiOnPrimaryBrush"),
            FlowState.Done => ("✓", "MagiPrimaryContainerBrush", "MagiOnPrimaryContainerBrush"),
            FlowState.Check => ("!", "MagiWarnContainerBrush", "MagiOnWarnContainerBrush"),
            _ => ($"{i + 1}", "MagiSurfaceVariantBrush", "MagiOnSurfaceVariantBrush"),
        };
        var now = s.State == FlowState.Now;
        var badge = new Border
        {
            Width = 32, Height = 32, CornerRadius = (CornerRadius)Application.Current.Resources["MagiCornerCapsule"], Background = BrushOf(bg), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = mark, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = BrushOf(fg), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = s.Label, Style = (Style)Application.Current.Resources["MagiTitleMediumTextStyle"], Foreground = BrushOf(now ? "MagiPrimaryBrush" : "MagiOnBackgroundBrush") });
        words.Children.Add(new TextBlock { Text = s.Note, FontSize = 14, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = BrushOf(now ? "MagiPrimaryBrush" : "MagiOnSurfaceVariantBrush") });
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(words, 1);
        row.Children.Add(badge);
        row.Children.Add(words);
        var b = new Button
        {
            Content = row, Padding = new Thickness(16, 8, 16, 8), MinHeight = 64, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = (CornerRadius)Application.Current.Resources["MagiCornerMD"], BorderThickness = new Thickness(now ? 2 : 1), BorderBrush = BrushOf(now ? "MagiPrimaryBrush" : "MagiOutlineVariantBrush"),
        };
        AutomationProperties.SetName(b, $"{i + 1}、{s.Label}、{s.Note}" + (now ? "、いまここ" : ""));
        b.Click += (_, _) => OnStep(i);
        return b;
    }

    /// <summary>段を押すとその場所へ移る（移るだけで、勤務表は変えない）。</summary>
    private void OnStep(int i)
    {
        switch (i)
        {
            case 0: _window.GoEditLanding(null); break;
            case 1: Root.ChangeView(null, 0, null); break;
            case 2: ScrollToProblems(); break;
            default: _window.ShowPreDistribution(); break;
        }
    }

    /// <summary>「残っている問題」まで送る。タブを開いた直後でも効くよう、並べ終わってから動かす。</summary>
    internal void ScrollToProblems() => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
    {
        Root.UpdateLayout();
        _problems.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
    });
}
