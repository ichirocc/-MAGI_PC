namespace MagiApp.ViewModels.Tests;

/// <summary>視覚弱点者対応 第2便（C# 側のみ）: セルの読み上げ文・矢印キーの移動・ハイコントラストの枠。</summary>
public class A11yGridTest
{
    [Fact]
    public void CellDescription_plainCell()
    {
        Assert.Equal("山田 10/1(水) 日、Enterで変更", A11y.CellDescription("山田", "10/1(水)", "日", 0, false, 0, "", false, null, false));
        Assert.Equal("山田 10/1(水) なし、Enterで変更", A11y.CellDescription("山田", "10/1(水)", " ", 0, false, 0, "", false, null, false));
    }

    [Fact]
    public void CellDescription_allMarksInKotlinOrder()
    {
        Assert.Equal("佐藤 10/2(木) 夜・必須・期間の制約の窓・希望未反映（希望=休）・手動固定・拡張希望の違反、Enterで変更",
            A11y.CellDescription("佐藤", "10/2(木)", "夜", 1, true, 2, "休", true, new[] { "夜" }, true));
        Assert.Equal("佐藤 10/2(木) 日・要調整・希望・拡張希望（夜・準以外）、Enterで変更",
            A11y.CellDescription("佐藤", "10/2(木)", "日", 3, false, 1, "", false, new[] { "夜", "準" }, false));
        Assert.Contains("希望未反映（希望=?）", A11y.CellDescription("a", "d", "日", 0, false, 2, "", false, null, false));
    }

    /// <summary>テーマの全ブラシで、字（On…）と、その下に敷く地が、OS の決めた読める組になる。</summary>
    [Fact]
    public void HighContrastRoleOf_everyThemeBrush_textAndGroundArePaired()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "MagiApp.WinUI"))) dir = dir.Parent;
        var xaml = File.ReadAllText(Path.Combine(dir!.FullName, "MagiApp.WinUI", "Styles", "MagiTheme.xaml"));
        var keys = System.Text.RegularExpressions.Regex.Matches(xaml, "<SolidColorBrush x:Key=\"(Magi\\w+)Brush\" Color=\"\\{StaticResource (\\w+)\\}\"").ToList();
        Assert.True(keys.Count >= 25);
        foreach (var m in keys)
        {
            var name = m.Groups[1].Value;
            Assert.Equal(name + "Color", m.Groups[2].Value);   // 切ったときに戻す元の色は、この名前で引く
            if (!name.StartsWith("MagiOn", StringComparison.Ordinal)) continue;
            var ground = "Magi" + name["MagiOn".Length..] + "Brush";
            var want = A11y.HighContrastRoleOf(ground) == A11y.HighContrastRole.Highlight ? A11y.HighContrastRole.HighlightText : A11y.HighContrastRole.WindowText;
            Assert.Equal(want, A11y.HighContrastRoleOf(name + "Brush"));
            Assert.Contains(A11y.HighContrastRoleOf(ground), new[] { A11y.HighContrastRole.Window, A11y.HighContrastRole.Highlight });
        }
        foreach (var ink in new[] { "MagiErrorBrush", "MagiSecondaryBrush", "MagiTertiaryBrush", "MagiOutlineBrush", "MagiOutlineVariantBrush", "MagiWishPendingBrush", "MagiWishDoneBrush" })
            Assert.Equal(A11y.HighContrastRole.WindowText, A11y.HighContrastRoleOf(ink));
    }

    [Fact]
    public void MoveCell_clampsAtEdges_andStartsAtOrigin()
    {
        Assert.Equal((0, 0), A11y.MoveCell(null, 0, 1, 3, 5));
        Assert.Equal((1, 2), A11y.MoveCell((1, 1), 0, 1, 3, 5));
        Assert.Equal((0, 0), A11y.MoveCell((0, 0), -1, -1, 3, 5));
        Assert.Equal((2, 4), A11y.MoveCell((2, 4), 1, 1, 3, 5));
    }

    [Fact]
    public void CellBorderOf_priority_andHighContrastAlwaysOutlines()
    {
        Assert.Equal(A11y.CellBorder.Focus, A11y.CellBorderOf(true, true, true));
        Assert.Equal(A11y.CellBorder.Violation, A11y.CellBorderOf(false, true, true));
        Assert.Equal(A11y.CellBorder.Outline, A11y.CellBorderOf(false, false, true));
        Assert.Equal(A11y.CellBorder.None, A11y.CellBorderOf(false, false, false));
    }

    [Fact]
    public void Disclosure_markIsVisualOnlyAndStateIsSpoken()
    {
        // Android 3.725.0: 見た目は「名前 ▸／▾」、読み上げは名前と状態（三角は読ませない）。行き先（null）は ▸ で状態なし。
        Assert.Equal("ほかの操作 ▸", A11y.DisclosureText(CellSheetLogic.MoreOpsLabel, false));
        Assert.Equal("ほかの操作 ▾", A11y.DisclosureText(CellSheetLogic.MoreOpsLabel, true));
        Assert.Equal("凡例 ▸", A11y.DisclosureText("凡例", null));
        Assert.Equal("開いています", A11y.DisclosureState(true));
        Assert.Equal("閉じています", A11y.DisclosureState(false));
        Assert.Equal("この職員のほかの変更案", CellSheetLogic.StaffOtherFixesLabel);
    }
}
