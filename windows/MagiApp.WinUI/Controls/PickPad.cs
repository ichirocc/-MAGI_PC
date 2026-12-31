using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace MagiApp.WinUI.Controls;

/// <summary>入力欄を押すと候補が並び、マウスだけで入れられる（利用者「全てマウス操作だけで完結できるか」）。キーでの入力もそのまま使える。</summary>
internal static class PickPad
{
    internal enum Mode { One, Many, Period }

    /// <summary>並べる候補。<see cref="Mode.One"/>＝1 つ選んで閉じる、<see cref="Mode.Many"/>＝「・」区切りで足し引き、<see cref="Mode.Period"/>＝週と日の範囲。</summary>
    internal sealed record Choices(IReadOnlyList<string> Items, Mode Mode = Mode.One);

    internal static Choices Numbers(int from, int to) => new(Enumerable.Range(from, Math.Max(0, to - from + 1)).Select(n => n.ToString()).ToList());

    /// <param name="choices">開くたびに読む（表示中のルールの種類や登録済みのシフトで変わるため）。null なら出さない。</param>
    /// <param name="commit">選んだ直後に呼ぶ（欄を離れたときに反映する欄用）。</param>
    internal static void Attach(TextBox box, Func<Choices?> choices, Action? commit = null)
    {
        Flyout? open = null;
        box.AddHandler(UIElement.TappedEvent, new TappedEventHandler((_, _) =>
        {
            if (open is not null || box.IsReadOnly || choices() is not { Items.Count: > 0 } now) return;
            open = Show(box, now, commit);
            var stopWatching = HideOnScroll(box, open);
            open.Closed += (_, _) => { open = null; stopWatching(); };
        }), handledEventsToo: true);
        box.KeyDown += (_, _) => open?.Hide();
    }

    /// <summary>下の画面を送ると、候補だけが元の場所に残って別の欄を隠す＝送り始めたら閉じる（注目は欄に残り、もう一度押すと開く）。</summary>
    private static Action HideOnScroll(TextBox box, Flyout flyout)
    {
        // 端に隠れた欄を押すと、欄を見せるための自動の送りが開いた直後まで続く＝その間は閉じない。
        const int bringIntoViewMs = 400;
        var openedAt = Environment.TickCount64;
        void Moved(object? sender, ScrollViewerViewChangedEventArgs e)
        {
            if (Environment.TickCount64 - openedAt < bringIntoViewMs) return;
            flyout.AreOpenCloseAnimationsEnabled = false;   // 消える動きの間も、その場に残って見えるため
            flyout.Hide();
        }
        var scrollers = new List<ScrollViewer>();
        for (var at = VisualTreeHelper.GetParent(box); at is not null; at = VisualTreeHelper.GetParent(at))
            if (at is ScrollViewer s) { s.ViewChanged += Moved; scrollers.Add(s); }
        return () => { foreach (var s in scrollers) s.ViewChanged -= Moved; };
    }

    private static Flyout Show(TextBox box, Choices choices, Action? commit)
    {
        var body = new StackPanel { Spacing = 8 };
        // 注目は入力欄に残す（続けてキーでも打てる）。外側を押した 1 回目がそのまま次の部品に届くようにする。
        var flyout = new Flyout { XamlRoot = box.XamlRoot, Content = body, AllowFocusOnInteraction = false, OverlayInputPassThroughElement = box.XamlRoot.Content };
        void Fill()
        {
            body.Children.Clear();
            var symbols = choices.Items.Any(c => !int.TryParse(c, out _));
            var numbers = choices.Items.Where(c => int.TryParse(c, out _)).ToList();
            if (choices.Mode == Mode.Period) body.Children.Add(new TextBlock { Text = "週を選ぶか、始まりの日と終わりの日を続けて押す", FontSize = 14 });
            if (symbols) body.Children.Add(Rows(choices.Items.Where(c => !int.TryParse(c, out _) || choices.Mode != Mode.Period).ToList(), 6));
            if (!symbols || choices.Mode == Mode.Period) body.Children.Add(Rows(numbers, 8));
            var foot = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foot.Children.Add(Key("空にする", () => { box.Text = ""; Done(close: choices.Mode == Mode.One); }));
            if (choices.Mode != Mode.One) foot.Children.Add(Key("決定", flyout.Hide));
            body.Children.Add(foot);
        }
        void Done(bool close)
        {
            box.SelectionStart = box.Text.Length;
            commit?.Invoke();
            if (close) flyout.Hide(); else Fill();
        }
        Grid Rows(IReadOnlyList<string> items, int columns)
        {
            var grid = new Grid { ColumnSpacing = 4, RowSpacing = 4 };
            for (var c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (var i = 0; i < items.Count; i++)
            {
                if (i % columns == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var item = items[i];
                var key = Key(item, () => { box.Text = PickText.Next(box.Text, item, choices.Mode); Done(close: choices.Mode == Mode.One); });
                key.HorizontalAlignment = HorizontalAlignment.Stretch;
                if (PickText.Has(box.Text, item, choices.Mode))
                {
                    key.Style = (Style)Application.Current.Resources["MagiFilledButtonStyle"];
                    AutomationProperties.SetItemStatus(key, "選択中");
                }
                Grid.SetRow(key, i / columns);
                Grid.SetColumn(key, i % columns);
                grid.Children.Add(key);
            }
            return grid;
        }
        Fill();
        flyout.ShowAt(box, new FlyoutShowOptions { ShowMode = FlyoutShowMode.Transient, Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });
        return flyout;
    }

    private static Button Key(string text, Action press)
    {
        var key = new Button { Content = text, MinWidth = 44, MinHeight = 44, Padding = new Thickness(8, 4, 8, 4), AllowFocusOnInteraction = false };
        AutomationProperties.SetName(key, text);
        key.Click += (_, _) => press();
        return key;
    }
}

/// <summary>候補を押したあとの欄の文字。</summary>
internal static class PickText
{
    private static List<string> Parts(string text, PickPad.Mode mode) =>
        (mode == PickPad.Mode.Many ? text.Split('・') : Regex.Split(text, @"[,、，\s]+")).Select(p => p.Trim()).Where(p => p.Length > 0).ToList();

    internal static bool Has(string text, string item, PickPad.Mode mode)
    {
        if (mode == PickPad.Mode.One) return text.Trim() == item;
        var parts = Parts(text, mode);
        if (parts.Contains(item)) return true;
        return mode == PickPad.Mode.Period && int.TryParse(item, out var day) && parts.Any(p => Covers(p, day));
    }

    /// <summary>「始まり-終わり」の範囲にその日が入るか。</summary>
    private static bool Covers(string part, int day) =>
        part.Split('-') is [var a, var b] && int.TryParse(a, out var from) && int.TryParse(b, out var to) && day >= from && day <= to;

    internal static string Next(string text, string item, PickPad.Mode mode)
    {
        if (mode == PickPad.Mode.One) return item;
        var parts = Parts(text, mode);
        var day = 0;
        var isDay = mode == PickPad.Mode.Period && int.TryParse(item, out day);
        // 期間: 1 日だけ選んだ直後にあとの日を押すと「始まり-終わり」になる。範囲の中の日を押すと、その範囲を外す。
        if (isDay && parts.Count > 0 && int.TryParse(parts[^1], out var from) && day > from) parts[^1] = $"{from}-{day}";
        else if (isDay && parts.RemoveAll(p => Covers(p, day)) > 0) { }
        else if (!parts.Remove(item)) parts.Add(item);
        return string.Join(mode == PickPad.Mode.Many ? "・" : ",", parts);
    }
}
