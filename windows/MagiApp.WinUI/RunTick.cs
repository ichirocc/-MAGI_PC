using System.ComponentModel;
using MagiApp.ViewModels;

namespace MagiApp.WinUI;

/// <summary>
/// 作成中に毎秒何度も変わる値（経過時間・途中の件数・知らせの文）では描き直さないための仕分け（ちらつき・ガタツキ対策）。
/// 途中の件数は作成が終われば <see cref="UiState.Running"/> の変化で必ず描き直すので、取りこぼさない。
/// </summary>
internal static class RunTick
{
    private static readonly HashSet<string> Always = new()
    {
        nameof(UiState.ElapsedMs), nameof(UiState.LiveSchedule), nameof(UiState.Message), nameof(UiState.MessageIsError), nameof(UiState.OpNotice), nameof(UiState.OpLog),
    };

    private static readonly HashSet<string> WhileRunning = new()
    {
        nameof(UiState.BestHard), nameof(UiState.BestSoft), nameof(UiState.TotalViolations), nameof(UiState.WeightedScore), nameof(UiState.Breakdown), nameof(UiState.Satisfaction),
    };

    public static bool Skips(PropertyChangedEventArgs e, UiState ui) =>
        e.PropertyName is { } name && (Always.Contains(name) || (ui.Running && WhileRunning.Contains(name)));
}
