using MagiApp.ViewModels.Tests.TestSupport;

namespace MagiApp.ViewModels.Tests;

/// <summary>Kotlin <c>MagiViewStateTest</c> の表示色の段の 2 件の移植。</summary>
public class DisplayOnlyUndoTest
{
    /// <summary>色の対象ごとに別の段（違う対象の変更は 1 つの「元に戻す」にまとめない）。</summary>
    [Fact]
    public void ColourUndoKeyNamesTheChangedTargetsOnly()
    {
        var b = new Dictionary<string, string> { ["D"] = "#ff0000", ["__vio__"] = "#00ff00" };
        Dictionary<string, string> With(string k, string v) => new(b) { [k] = v };
        Assert.Equal("D", DisplayOnlyUndo.ColorKey(b, With("D", "#0000ff")));
        Assert.Equal("__vio__", DisplayOnlyUndo.ColorKey(b, new Dictionary<string, string> { ["D"] = "#ff0000" }));
        Assert.Equal("N", DisplayOnlyUndo.ColorKey(b, With("N", "#123456")));
        Assert.Equal(DisplayOnlyUndo.ColorKey(b, With("D", "#111111")), DisplayOnlyUndo.ColorKey(With("D", "#111111"), With("D", "#222222")));
        Assert.NotEqual(DisplayOnlyUndo.ColorKey(b, With("D", "#111111")), DisplayOnlyUndo.ColorKey(b, With("__vio__", "#222222")));
    }

    /// <summary>差が表示色だけの段は、戻しても結果・他の案・直し方を外さない（盤面か設定が違えば通常の元に戻す）。</summary>
    [Fact]
    public void ColourOnlyDifferenceIsDetectedAgainstBoardAndSettings()
    {
        var st = MinimalState.Build();
        var sched = MinimalState.BuildSchedule();
        var recoloured = st with { ShiftColors = new Dictionary<string, string> { ["__vio__"] = "#123456" } };
        Assert.True(DisplayOnlyUndo.DiffersOnlyInColors(st, sched, recoloured, MinimalState.BuildSchedule()));
        var edited = MinimalState.BuildSchedule();
        edited[0][0] = 1;
        Assert.False(DisplayOnlyUndo.DiffersOnlyInColors(st, sched, recoloured, edited));
        Assert.False(DisplayOnlyUndo.DiffersOnlyInColors(st, sched, recoloured with { Use2Patterns = !st.Use2Patterns }, sched));
    }
}
