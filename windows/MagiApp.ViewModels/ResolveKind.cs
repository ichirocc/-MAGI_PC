namespace MagiApp.ViewModels;

/// <summary>勤務表の全体を CP-SAT で組み直す 2 つの操作の持ち時間と文言（Kotlin <c>ResolveKind</c>）。<paramref name="Op"/>＝ログの名前、<paramref name="Measure"/>＝ログで前後を言う量。</summary>
public sealed record ResolveKind(string Op, double Seconds, string Measure, string Resolving, string RunningWord, string NoTarget, string Unchanged, string Stopped, string Failed)
{
    public static readonly ResolveKind Even = new("回数をそろえて組み直す", CellSheetLogic.GroupEqualizeResolveSec, "グループ内の回数のばらつき", CellSheetLogic.GroupEqualizeResolving, CellSheetLogic.EqualizeRunningWord,
        CellSheetLogic.GroupEqualizeNoTarget, CellSheetLogic.GroupEqualizeResolveUnchanged, CellSheetLogic.GroupEqualizeResolveStopped, CellSheetLogic.GroupEqualizeResolveFailed);
    public static readonly ResolveKind Target = new("目安の回数に近づけて組み直す", CellSheetLogic.TargetCountSec, "目安の回数・個人の合計との差", CellSheetLogic.TargetCountResolving, CellSheetLogic.TargetCountRunningWord,
        CellSheetLogic.TargetCountNoTarget, CellSheetLogic.TargetCountUnchanged, CellSheetLogic.TargetCountStopped, CellSheetLogic.TargetCountFailed);

    /// <summary>実行中の組み直し。作成中・何も動いていないときは null（Kotlin <c>resolveKindOf</c>）。</summary>
    public static ResolveKind? Of(UiState ui) => !ui.Equalizing ? null : ui.AimingTarget ? Target : Even;
}
