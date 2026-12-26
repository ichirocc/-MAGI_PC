namespace MagiApp.ViewModels;

/// <summary>作成が終わったときに、ほかの画面を見ている利用者へ出す知らせ（題＋行）。</summary>
public sealed record RunDoneNotice(string Title, IReadOnlyList<string> Lines);

public partial class MagiViewModel
{
    /// <summary>作成（前景・バックグラウンド）が終わった。利用者が止めたときは出さない。出し方（ほかの画面を見ているときだけ）は WinUI 側が決める。</summary>
    public event Action<RunDoneNotice>? RunFinished;

    internal Task? LastRunDoneTask { get; private set; }

    /// <summary><paramref name="failure"/>＝作成できなかった理由（利用者の言葉）、null は完了。</summary>
    private void AnnounceRunDone(string? failure = null) => LastRunDoneTask = AnnounceRunDoneLoggedAsync(failure);

    private async Task AnnounceRunDoneLoggedAsync(string? failure)
    {
        try { await AnnounceRunDoneAsync(failure); }
        catch (Exception e) { LogOp("W", $"作成の知らせに失敗: {e.GetType().Name}: {e.Message}"); }
    }

    private async Task AnnounceRunDoneAsync(string? failure)
    {
        if (failure is not null)
        {
            RunFinished?.Invoke(new RunDoneNotice(CompletedText.NotifyFailedTitle, new[] { failure }));
            return;
        }
        // 作成の直後に代行が必須違反を直すことがあるので、終わるのを待って最後の件数を言う。
        if (Ui.AgentRunning && LastAgentTask is { } agent)
        {
            try { await agent; }
            catch (Exception) { /* 代行の失敗は代行の側が記録する。作成は終わっている */ }
            // 手を当てた代行は違反チェックを始めて終わる。その「実行中」は次の作成ではないので、終わるのを待つ。
            if (LastRefreshCheckTask is { } check)
            {
                try { await check; }
                catch (Exception) { /* 同上 */ }
            }
        }
        if (OptimizeInFlight()) return;   // 待つ間に次の作成が始まった
        RunFinished?.Invoke(new RunDoneNotice(Ui.KeptPrevious ? CompletedText.NotifyKeptTitle : CompletedText.NotifyDoneTitle,
            CompletedText.NotifyDoneLines((int)Math.Min(Ui.BestHard, int.MaxValue), Ui.Breakdown)));
    }
}
