using MagiApp.ViewModels;
using MagiEngine.V6;
using Xunit;

namespace MagiApp.ViewModels.Tests;

public class PanelSignatureTest
{
    private static FixSuggestion Fix(int to, int delta) =>
        new(FixKind.Change, new[] { new FixCell(0, 1, to) }, "案", -1, -1, new[] { ("covU", delta) });

    [Fact]
    public void SameContentInNewObjectsGivesTheSameSignature() =>
        Assert.Equal(PanelSignature.Of(new[] { Fix(3, -1) }, true), PanelSignature.Of(new[] { Fix(3, -1) }, true));

    [Fact]
    public void ChangeInsideNestedListOrTupleChangesTheSignature()
    {
        var before = PanelSignature.Of(new[] { Fix(3, -1) }, true);
        Assert.NotEqual(before, PanelSignature.Of(new[] { Fix(4, -1) }, true));
        Assert.NotEqual(before, PanelSignature.Of(new[] { Fix(3, -2) }, true));
        Assert.NotEqual(before, PanelSignature.Of(new[] { Fix(3, -1) }, false));
    }

    [Fact]
    public void NullTupleDiffersFromValue() =>
        Assert.NotEqual(PanelSignature.Of(new (int Lo, int Hi)?[] { null }), PanelSignature.Of(new (int Lo, int Hi)?[] { (0, 0) }));

    /// <summary>画面が渡す種類の値が、例外なしで文字列になり、中の値の違いが残ること。</summary>
    [Fact]
    public void DisplayedRecordsKeepTheirValues()
    {
        var issue = new SettingIssue(IssueKind.Range, "職員A", "回数", "直す");
        Assert.NotEqual(PanelSignature.Of(issue), PanelSignature.Of(issue with { NewLo = "2" }));
        var run = new ForbiddenRunDiag(0, "職員A", 3, "夜→日", new[] { new ForbiddenRunCell(3, "4日", "夜", ForbiddenCellEscape.Pinned, "") }, "案内");
        Assert.NotEqual(PanelSignature.Of(run), PanelSignature.Of(run with { StartDay = 4 }));
        var cause = new HardCauses.Cause(HardCauses.Kind.Wish, 0, 1, 2, 0);
        HardCauseText.Block Block(HardCauses.Cause c) => new("題", new[] { new HardCauseText.Group("希望", new[] { new HardCauseText.Item("文", c) }) }, true);
        Assert.NotEqual(PanelSignature.Of(Block(cause)), PanelSignature.Of(Block(cause with { Day = 2 })));
        HardCauseText.WishStep Step(HardCauses.Cause c) => new("1件", new[] { new HardCauseText.Item("文", c) });
        Assert.NotEqual(PanelSignature.Of(Step(cause)), PanelSignature.Of(Step(cause with { Day = 2 })));
    }
}
