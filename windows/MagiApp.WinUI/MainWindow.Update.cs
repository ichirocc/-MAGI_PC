using System.Diagnostics;
using System.Reflection;
using MagiApp.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MagiApp.WinUI;

/// <summary>アプリの更新: 新しい版の知らせ（<c>UpdateBar</c>）と、インストーラを起動して閉じるところ。調べる・落とす・照合するのは <see cref="ViewModels.AppUpdate"/>。</summary>
public sealed partial class MainWindow
{
    internal AppUpdate AppUpdate { get; } = new(
        new HttpClient { Timeout = Timeout.InfiniteTimeSpan },   // 打ち切りは AppUpdate が持つ（止まっている時間で見る）
        Path.GetDirectoryName(StartupDiagnostics.LogPath)!,
        Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0));

    private bool _updateBarClosed;

    private void RenderUpdateBar()
    {
        var show = AppUpdate.Release is not null && !_updateBarClosed;
        UpdateBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        UpdateBar.IsOpen = show;
        if (!show) return;
        var downloading = AppUpdate.Stage == UpdateStage.Downloading;
        UpdateBar.Severity = AppUpdate.Stage == UpdateStage.Failed ? InfoBarSeverity.Warning : InfoBarSeverity.Informational;
        UpdateBar.Message = downloading ? $"{AppUpdate.StatusText} {AppUpdate.Percent}%" : AppUpdate.StatusText;
        UpdateButton.IsEnabled = AppUpdate.Stage is UpdateStage.Available or UpdateStage.Failed && !Busy;
        ToolTipService.SetToolTip(UpdateButton, "アプリを閉じて新しい版に入れ替え、開き直します。勤務表は残ります");
    }

    private bool Busy => _vm.Ui.Running || _vm.Ui.FixSearching || _vm.Ui.AgentRunning;

    private void OnUpdateBarClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason != InfoBarCloseReason.CloseButton) return;
        _updateBarClosed = true;
        RenderUpdateBar();
    }

    /// <summary>設定の「新しい版を調べる」。閉じた知らせも、見つかればもう一度出す。</summary>
    internal void CheckForUpdate()
    {
        _updateBarClosed = false;
        _ = AppUpdate.CheckAsync();
    }

    private async void OnUpdateClick(object sender, RoutedEventArgs e)
    {
        if (await AppUpdate.DownloadAsync() is not { } setup) return;
        // ダウンロードの間に、作成を始めたり入力の画面を開いたりしていたら、閉じずにもう一度押してもらう。
        if (Busy || VisualTreeHelper.GetOpenPopupsForXamlRoot(ShellRoot.XamlRoot).Any(p => p.Child is not ToolTip)) return;
        _vm.SaveNow();
        if (_vm.Ui.SaveState == SaveState.Failed)
        {
            AppUpdate.Fail("今の勤務表を保存できないので、更新を止めました。設定の「データ」で保存してから、もう一度押してください");
            return;
        }
        try
        {
            // 失敗したときはインストーラ自身の画面で分かるように、/SUPPRESSMSGBOXES は付けない。
            var info = new ProcessStartInfo(setup) { UseShellExecute = false };
            foreach (var a in new[] { "/SILENT", "/NORESTART", "/NORESTARTAPPLICATIONS", "/RELAUNCH=1" }) info.ArgumentList.Add(a);
            using var started = Process.Start(info);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            StartupDiagnostics.Log("更新のインストーラ", ex);
            AppUpdate.Fail("インストーラを起動できませんでした。ウイルス対策ソフトなどに止められていないか確かめてください");
            return;
        }
        _closeConfirmed = true;
        Close();
    }
}
