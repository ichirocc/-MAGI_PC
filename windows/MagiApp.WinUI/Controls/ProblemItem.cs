using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MagiApp.WinUI.Controls;

/// <summary>問題の 1 行（Kotlin <c>ProblemItemRow</c>）: 先頭の印・太字の名前・理由・札・›。行全体を押せる。今月タブの「次にやること」と勤務表の右の欄が使う。</summary>
public static class ProblemItem
{
    public static Button Create(UIElement lead, string? title, string sub, string? tag, Brush tagColor, Action onClick, UIElement? trailing = null)
    {
        var res = Application.Current.Resources;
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
        var b = new Button
        {
            Content = grid, MinHeight = 56, Padding = new Thickness(12, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Colors.Transparent), CornerRadius = new CornerRadius(0),
            BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = (Brush)res["MagiOutlineVariantBrush"],
        };
        AutomationProperties.SetName(b, string.Join("、", new[] { title, sub, tag }.Where(x => !string.IsNullOrWhiteSpace(x))));
        b.Click += (_, _) => onClick();
        return b;
    }

    /// <summary>選んだ行＝淡い主色の面＋主色 2px の枠（Kotlin <c>ProblemItemRow(selected)</c>）。</summary>
    public static void MarkSelected(Button row)
    {
        var res = Application.Current.Resources;
        var ground = (Brush)res["MagiPrimaryContainerBrush"];
        var edge = (Brush)res["MagiPrimaryBrush"];
        row.Background = ground;
        row.BorderBrush = edge;
        row.BorderThickness = new Thickness(2);
        row.CornerRadius = (CornerRadius)res["MagiCornerXS"];
        foreach (var visual in new[] { "PointerOver", "Pressed" })
        {
            row.Resources["ButtonBackground" + visual] = ground;
            row.Resources["ButtonBorderBrush" + visual] = edge;
        }
    }
}
