using MagiEngine.V6;

namespace MagiApp.ViewModels;

public enum FlowState { Done, Check, Now, Later }

/// <summary>今月の流れの 1 段。<paramref name="Note"/> はその段のいまの状態（短い 1 語）。</summary>
public sealed record FlowStep(string Label, string Note, FlowState State);

/// <summary>画面の並びと、今月の流れ（Kotlin <c>MonthFlow.kt</c>、3.727.181）。直す（旧「分析」）は「今月」の中の「残っている問題」にある。</summary>
public static class MonthFlow
{
    public static readonly string[] TabLabels = { "今月", "勤務表", "条件", "設定" };
    public const string Cond = "条件";
    public const string Make = "つくる";
    public const string Fix = "直す";
    public const string Send = "配る";
    public const string ProblemsHeading = "残っている問題";
    public const string DetailHeading = "くわしい診断";

    /// <summary>
    /// 今月の流れ（条件 → つくる → 直す → 配る）。いまの段は 1 つだけ: 作成中か、結果が無いか下書きのままなら「つくる」、必須違反が残れば「直す」、0 件なら「配る」。
    /// 条件に見直しが残っていれば、先へ進んでいても ✓ にしない。
    /// <paramref name="made"/> は自動作成の状態（<c>BoardStatusLines</c> の 1 つ目）、<paramref name="hard"/> は必須違反の語（<c>HardText</c>）、
    /// <paramref name="csvSaved"/> は今の内容の勤務表 CSV を保存済みか。
    /// </summary>
    public static IReadOnlyList<FlowStep> Steps(bool running, bool hasResult, long hardCount, string hard, int issues, string made, bool csvSaved, bool draft = false)
    {
        var now = running || !hasResult || draft ? 1 : hardCount > 0 ? 2 : 3;
        FlowState State(int i) => i == now ? FlowState.Now : i < now ? FlowState.Done : FlowState.Later;
        return new[]
        {
            new FlowStep(Cond, issues > 0 ? $"見直し {issues}件" : "見直しなし", issues > 0 ? FlowState.Check : State(0)),
            new FlowStep(Make, running ? "作成中" : draft ? "下書きまで" : made, State(1)),
            new FlowStep(Fix, now == 1 ? "このあと" : hardCount > 0 ? $"必須 {hard}" : "必須 0件", State(2)),
            new FlowStep(Send, now == 3 ? csvSaved ? "保存済み" : "確認へ" : "このあと", State(3)),
        };
    }

    /// <summary>設定の見直しの見出し。直す件数は流れの「条件 見直し N件」と同じ数え方で、上限0の案内は分けて言う。</summary>
    public static string SettingIssuesTitle(IReadOnlyList<SettingIssue> issues)
    {
        var fix = SettingIssues.FixItems(issues).Count;
        var notes = issues.Count - fix;
        return $"設定の見直し（{fix}件{(notes > 0 ? $"・上限0の案内 {notes}件" : "")}）";
    }

    /// <summary>上の札（結果が無いとき）。要調整の件数は単位が混ざって読めないので出さず、「くわしい診断」に任せる。</summary>
    public static string BoardBadgeLabel(bool computed, long hard, IReadOnlyDictionary<string, int> breakdown) =>
        computed && hard > 0 ? $"必須違反 {AnalysisTriage.HardText(breakdown, hard)}" : "作成前";
}
