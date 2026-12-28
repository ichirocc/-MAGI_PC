namespace MagiApp.WinUI;

/// <summary>
/// 左端の一覧で切り替える画面。画面は外さずに隠すだけなので、隠れている間は状態の購読を止め、戻ったときに 1 回描く。
/// </summary>
internal interface ITabView
{
    void SetShown(bool shown);
}
