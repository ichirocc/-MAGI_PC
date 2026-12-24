using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MagiApp.WinUI.Controls;

/// <summary>
/// 設定の 1 行: 左に題と説明、右に操作（子に置く）。幅が狭いときは操作を下の段へ落とす。
/// 題は右の操作の読み上げ名にもなる（操作の側に名前が無いとき）。
/// </summary>
public sealed class SettingRow : Grid
{
    private const double StackBelow = 520;
    private readonly TextBlock _title = new() { TextWrapping = TextWrapping.Wrap, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 16 };
    private readonly TextBlock _note = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly StackPanel _text = new() { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };

    public SettingRow()
    {
        var res = Application.Current.Resources;
        MinHeight = 64;
        Padding = new Thickness(0, 10, 0, 10);
        ColumnSpacing = 20;
        RowSpacing = 8;
        BorderThickness = new Thickness(0, 0, 0, 1);
        BorderBrush = (Brush)res["MagiOutlineVariantBrush"];
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _note.Style = (Style)res["MagiBodySmallTextStyle"];
        _note.Foreground = (Brush)res["MagiOnSurfaceVariantBrush"];
        _text.Children.Add(_title);
        _text.Children.Add(_note);
        Children.Add(_text);
        Loaded += (_, _) => Place(ActualWidth);
        SizeChanged += (_, e) => Place(e.NewSize.Width);
    }

    public string Title
    {
        get => _title.Text;
        set
        {
            foreach (var c in Children.OfType<Control>())
                if (_title.Text.Length > 0 && AutomationProperties.GetName(c) == _title.Text) AutomationProperties.SetName(c, value);   // 値で変わる題（同時に計算する数 N）
            _title.Text = value;
        }
    }

    public string Note
    {
        get => _note.Text;
        set { _note.Text = value; _note.Visibility = value.Length > 0 ? Visibility.Visible : Visibility.Collapsed; }
    }

    private void Place(double width)
    {
        var below = width < StackBelow;
        SetColumnSpan(_text, below ? 2 : 1);
        foreach (var c in Children.OfType<FrameworkElement>())
        {
            if (ReferenceEquals(c, _text)) continue;
            SetColumn(c, below ? 0 : 1);
            SetColumnSpan(c, below ? 2 : 1);
            SetRow(c, below ? 1 : 0);
            c.VerticalAlignment = VerticalAlignment.Center;
            if (c is Control && AutomationProperties.GetName(c).Length == 0 && c is not ContentControl { Content: string }) AutomationProperties.SetName(c, Title);
        }
    }
}
