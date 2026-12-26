using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MagiApp.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MagiApp.WinUI.Views;

/// <summary>
/// 希望・割当の一括操作（Kotlin <c>BulkSheet</c>）: 曜日か期間全体 × 全職員か選んだ職員へ、希望か割当をまとめて入れる（希望は消すこともできる）。
/// 条件の「希望シフト」と勤務表から同じものを開き、入口で変わるのは最初に選んでおく側だけ。
/// </summary>
internal static class BulkDialog
{
    public static async Task ShowAsync(MagiViewModel vm, XamlRoot root, bool assign, System.Action? beforeWishEdit = null)
    {
        if (vm.EditBlockedNow()) return;
        var ui = vm.Ui;
        if (!ui.Loaded || ui.StaffNames.Count == 0 || ui.ShiftSymbols.Count == 0) return;

        static TextBlock Label(string text) => new() { Text = text, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        static RadioButtons Two(string name, string a, string b, int selected)
        {
            var r = new RadioButtons { MaxColumns = 2, ItemsSource = new[] { a, b }, SelectedIndex = selected };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(r, name);
            return r;
        }

        var kind = Two("入れるもの", WishBulk.Kinds[0], WishBulk.Kinds[1], assign ? 1 : 0);
        var scope = Two("対象範囲", "選んだ曜日", "期間全体", 0);
        var weekdays = WishBulk.Weekdays.Select(w => new CheckBox { Content = w, MinWidth = 0, Padding = new Thickness(4, 6, 12, 0) }).ToList();
        weekdays[0].IsChecked = true;
        var weekdayRow = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in weekdays) weekdayRow.Children.Add(c);
        var who = Two("対象の職員", "全職員", "職員を選ぶ", 0);
        // 同じ名前の人がいても番号で取り違えないよう、一覧の位置で拾う。
        var staff = new ListView { SelectionMode = ListViewSelectionMode.Multiple, MaxHeight = 180, Visibility = Visibility.Collapsed };
        foreach (var n in ui.StaffNames) staff.Items.Add(new ListViewItem { Content = n });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(staff, "対象にする職員");
        var shift = new ComboBox { Header = "シフト", ItemsSource = ui.ShiftSymbols.ToList(), PlaceholderText = "選んでください", HorizontalAlignment = HorizontalAlignment.Stretch };
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var panel = new StackPanel { Spacing = 8 };
        foreach (var part in new UIElement[] { kind, Label("いつ"), scope, weekdayRow, Label("誰に"), who, staff, shift, note }) panel.Children.Add(part);
        var dialog = new ContentDialog
        {
            XamlRoot = root, Title = WishBulk.Title, Content = new ScrollViewer { Content = panel, MaxHeight = 520 },
            CloseButtonText = "やめる", DefaultButton = ContentDialogButton.Close,
        };

        bool Assign() => kind.SelectedIndex == 1;
        bool Whole() => scope.SelectedIndex == 1;
        IReadOnlyList<int> Days() => WishBulk.TargetDays(ui.StartDate, ui.Days, Whole() ? null : Enumerable.Range(0, 7).Where(w => weekdays[w].IsChecked == true).ToList());
        IReadOnlyList<int>? Staff() => who.SelectedIndex != 1 ? null : staff.SelectedItems.Select(x => staff.Items.IndexOf(x)).OrderBy(i => i).ToList();
        // 担当できない職員は対象から外す。希望を 1 名に入れるときだけは外さない（担当外の希望は、入れたうえで反映のときに確かめる）。
        List<int> Eligible(int k)
        {
            var target = Staff() ?? Enumerable.Range(0, ui.StaffNames.Count).ToList();
            return !Assign() && target.Count == 1 ? target.ToList() : target.Where(i => vm.AllowedShiftsFor(i).Contains(k)).ToList();
        }
        void Refresh()
        {
            weekdayRow.Visibility = Whole() ? Visibility.Collapsed : Visibility.Visible;
            staff.Visibility = who.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            var days = Days();
            var picked = Staff();
            var k = shift.SelectedIndex;
            var ready = days.Count > 0 && picked is not { Count: 0 };
            var eligible = k < 0 ? new List<int>() : Eligible(k);
            var n = ready ? eligible.Count * days.Count : 0;
            note.Text = days.Count == 0 ? "曜日を選んでください。"
                : picked is { Count: 0 } ? "職員を選んでください。"
                : k < 0 ? "シフトを選んでください。" + (Assign() ? "" : "希望を消すだけなら、選ばなくてもかまいません。")
                : eligible.Count == 0 ? "担当できる職員がいません。別のシフトを選んでください。"
                : WishBulk.TargetLine(ui.StartDate, Assign(), eligible.Count, (picked?.Count ?? ui.StaffNames.Count) - eligible.Count, days, Whole());
            dialog.PrimaryButtonText = n > 0 ? $"入れる（{n}{(Assign() ? "マス" : "件")}）" : "入れる";
            dialog.IsPrimaryButtonEnabled = n > 0;
            dialog.SecondaryButtonText = Assign() ? "" : "希望なしにする";
            dialog.IsSecondaryButtonEnabled = ready;
        }
        foreach (var r in new[] { kind, scope, who }) r.SelectionChanged += (_, _) => Refresh();
        foreach (var c in weekdays) c.Click += (_, _) => Refresh();
        staff.SelectionChanged += (_, _) => Refresh();
        shift.SelectionChanged += (_, _) => Refresh();
        Refresh();

        var result = await dialog.ShowAsync();
        var (target, targetDays) = (Staff(), Days());
        if (result == ContentDialogResult.Primary)
        {
            if (Assign())
            {
                vm.SetCells(Eligible(shift.SelectedIndex).SelectMany(i => targetDays.Select(j => (i, j))).ToList(), shift.SelectedIndex);
                return;
            }
            beforeWishEdit?.Invoke();
            vm.SetWishesForDays(target, targetDays, shift.SelectedIndex);
        }
        else if (result == ContentDialogResult.Secondary)
        {
            var count = WishBulk.ClearCount(ui.Wishes, target, targetDays, Whole());
            var name = target is null ? "全職員" : target.Count == 1 ? $"{ui.StaffNames[target[0]]}さん" : $"選んだ{target.Count}名";
            if (count > 0 && !await ConfirmDialog.ShowAsync(root, $"{count}件の希望を消しますか？",
                    new[] { WishBulk.ClearConfirmText(ui.StartDate, name, targetDays, Whole(), target is null) }, "希望を消す", "消さない"))
                return;
            beforeWishEdit?.Invoke();
            if (count > 0 && target is null && Whole()) vm.ClearAllWishes();
            else vm.ClearWishesForDays(target, targetDays);
        }
    }
}
