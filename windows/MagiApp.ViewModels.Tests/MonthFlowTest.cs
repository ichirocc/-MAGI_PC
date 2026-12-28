using MagiEngine.V6;
using MagiApp.ViewModels;
using Xunit;

namespace MagiApp.ViewModels.Tests;

public class MonthFlowTest
{
    private static IReadOnlyList<FlowStep> Flow(bool running = false, bool hasResult = true, long hard = 0, int issues = 0, bool saved = false) =>
        MonthFlow.Steps(running, hasResult, hard, $"{hard}件", issues, hasResult ? "自動作成済み" : "自動作成前", saved);

    [Fact]
    public void ExactlyOneStepIsNow()
    {
        Assert.Equal(new[] { FlowState.Done, FlowState.Now, FlowState.Later, FlowState.Later }, Flow(hasResult: false).Select(s => s.State));
        Assert.Equal(new[] { FlowState.Done, FlowState.Now, FlowState.Later, FlowState.Later }, Flow(running: true, hard: 3).Select(s => s.State));
        Assert.Equal(new[] { FlowState.Done, FlowState.Done, FlowState.Now, FlowState.Later }, Flow(hard: 3).Select(s => s.State));
        Assert.Equal(new[] { FlowState.Done, FlowState.Done, FlowState.Done, FlowState.Now }, Flow().Select(s => s.State));
    }

    [Fact]
    public void DraftStaysOnTheMakeStep()
    {
        var f = MonthFlow.Steps(false, true, 3, "3件", 0, "自動作成済み", false, draft: true);
        Assert.Equal(new[] { FlowState.Done, FlowState.Now, FlowState.Later, FlowState.Later }, f.Select(s => s.State));
        Assert.Equal(new[] { "見直しなし", "下書きまで", "このあと", "このあと" }, f.Select(s => s.Note));
    }

    [Fact]
    public void OpenSettingIssuesAreNeverTicked()
    {
        foreach (var f in new[] { Flow(issues: 2, hasResult: false), Flow(issues: 2, hard: 1), Flow(issues: 2) })
        {
            Assert.Equal(FlowState.Check, f[0].State);
            Assert.Equal("見直し 2件", f[0].Note);
        }
        Assert.Equal("見直しなし", Flow()[0].Note);
    }

    [Fact]
    public void NotesSayOnlyWhatIsKnown()
    {
        Assert.Equal(new[] { "見直しなし", "自動作成前", "このあと", "このあと" }, Flow(hasResult: false).Select(s => s.Note));
        Assert.Equal(new[] { "見直しなし", "作成中", "このあと", "このあと" }, Flow(running: true, hard: 3).Select(s => s.Note));
        Assert.Equal("必須 3件", Flow(hard: 3)[2].Note);
        Assert.Equal("このあと", Flow(hard: 3)[3].Note);
        Assert.Equal("確認へ", Flow()[3].Note);
        Assert.Equal("保存済み", Flow(saved: true)[3].Note);
    }

    [Fact]
    public void BadgeShowsRequiredCountOnlyAfterACheck()
    {
        Assert.Equal("作成前", MonthFlow.BoardBadgeLabel(false, 3, new Dictionary<string, int>()));
        Assert.Equal("作成前", MonthFlow.BoardBadgeLabel(true, 0, new Dictionary<string, int>()));
        Assert.Equal("必須違反 1件・2人", MonthFlow.BoardBadgeLabel(true, 3, new Dictionary<string, int> { ["c3n"] = 1, ["covU"] = 2 }));
    }

    [Fact]
    public void IssuesTitleCountsLikeTheFlowAndNamesZeroCapNotesApart()
    {
        var fix = new SettingIssue(IssueKind.Wish, "a", "b", "c");
        var note = fix with { ZeroCap = true };
        Assert.Equal("設定の見直し（2件）", MonthFlow.SettingIssuesTitle(new[] { fix, fix }));
        Assert.Equal("設定の見直し（1件・上限0の案内 2件）", MonthFlow.SettingIssuesTitle(new[] { fix, note, note }));
    }
}
