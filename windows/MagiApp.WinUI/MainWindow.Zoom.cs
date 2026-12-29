using MagiApp.ViewModels;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

namespace MagiApp.WinUI;

/// <summary>画面全体の大きさ（<see cref="UiZoom"/>）のキーとマウスの操作。ブラウザと同じ: Ctrl＋「+」「−」「0」、Ctrl＋ホイール。</summary>
public sealed partial class MainWindow
{
    internal UiZoom UiZoom { get; } = new(Path.GetDirectoryName(StartupDiagnostics.LogPath)!);

    internal void SetZoom(int percent)
    {
        if (!UiZoom.Set(percent)) _vm.Notify("設定を保存できませんでした。PCの空き容量を確かめてください", "W");
    }

    private void AddZoomKeys()
    {
        const VirtualKey oemPlus = (VirtualKey)187, oemMinus = (VirtualKey)189;
        foreach (var key in new[] { oemPlus, VirtualKey.Add }) AddZoomKey(key, () => UiZoom.Next(Zoom.Scale, up: true));
        foreach (var key in new[] { oemMinus, VirtualKey.Subtract }) AddZoomKey(key, () => UiZoom.Next(Zoom.Scale, up: false));
        foreach (var key in new[] { VirtualKey.Number0, VirtualKey.NumberPad0 }) AddZoomKey(key, () => UiZoom.Auto);
        // 表やリストのスクロールが先に受けるので、処理済みの知らせも受け取る。
        Zoom.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, e) =>
        {
            if (!InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down)) return;
            SetZoom(UiZoom.Next(Zoom.Scale, up: e.GetCurrentPoint(null).Properties.MouseWheelDelta > 0));
            e.Handled = true;
        }), true);
    }

    private void AddZoomKey(VirtualKey key, Func<int> percent)
    {
        var shortcut = new KeyboardAccelerator { Key = key, Modifiers = VirtualKeyModifiers.Control };
        shortcut.Invoked += (_, e) => { e.Handled = true; SetZoom(percent()); };
        ShellRoot.KeyboardAccelerators.Add(shortcut);
    }
}
