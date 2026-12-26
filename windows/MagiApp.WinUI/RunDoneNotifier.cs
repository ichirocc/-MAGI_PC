using System.Runtime.InteropServices;
using MagiApp.ViewModels;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace MagiApp.WinUI;

/// <summary>
/// 作成が終わったことを、ほかの画面を見ているときだけ知らせる。タスクバーのボタンを光らせ、Windows の通知も出す。
/// 通知は PC の設定や実行の形（MSIX・管理者として実行）で出せないことがあるので、失敗しても光らせるほうは残す。
/// </summary>
internal sealed class RunDoneNotifier
{
    private readonly Window _window;
    private bool _registered;
    private bool _shown;

    public RunDoneNotifier(Window window)
    {
        _window = window;
        window.Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated) Clear();
        };
        window.Closed += (_, _) =>
        {
            Clear();
            if (_registered) Try("登録の解除", AppNotificationManager.Default.Unregister);
        };
    }

    public void Show(RunDoneNotice notice)
    {
        var front = IsFront();
        StartupDiagnostics.Log($"作成の終わり: 前面={front}", null);
        if (front) return;
        Flash();
        var ok = Try("通知", () =>
        {
            if (!AppNotificationManager.IsSupported()) throw new NotSupportedException("この PC では通知を使えません");
            if (!_registered)
            {
                AppNotificationManager.Default.NotificationInvoked += (_, _) => _window.DispatcherQueue.TryEnqueue(BringToFront);
                AppNotificationManager.Default.Register();
                _registered = true;
            }
            var b = new AppNotificationBuilder().AddText(notice.Title);
            foreach (var line in notice.Lines) b.AddText(line);
            AppNotificationManager.Default.Show(b.BuildNotification());
            _shown = true;
        });
        if (ok) StartupDiagnostics.Log("作成の知らせを出しました", null);
    }

    /// <summary>このアプリの窓（ファイル選択なども含む）が前面か。Activated は起動時に前面を取れないと届かないので、その場で OS に聞く。</summary>
    private static bool IsFront()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
        return pid == (uint)Environment.ProcessId;
    }

    private void BringToFront()
    {
        if (_window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        _window.Activate();
    }

    private void Clear()
    {
        if (!_shown) return;
        _shown = false;
        Try("通知の片づけ", () => _ = AppNotificationManager.Default.RemoveAllAsync());
    }

    private static bool Try(string what, Action act)
    {
        try { act(); return true; }
        catch (Exception e) { StartupDiagnostics.Log($"作成の知らせ: {what}に失敗", e); return false; }
    }

    private void Flash()
    {
        var info = new FlashInfo
        {
            Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = WinRT.Interop.WindowNative.GetWindowHandle(_window),
            Flags = 0x2 | 0xC,   // FLASHW_TRAY | FLASHW_TIMERNOFG: 前面に来るまでタスクバーのボタンだけ光らせる
            Count = uint.MaxValue,
        };
        FlashWindowEx(ref info);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FlashInfo info);
}
