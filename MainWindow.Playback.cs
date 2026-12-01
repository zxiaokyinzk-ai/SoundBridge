using System.Windows;
using AudioRouter.Audio;

namespace AudioRouter;

public partial class MainWindow
{
    private async void PlayFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: SourceVm { IsFile: true } row }) return;
        await RunActionAsync(async () =>
        {
            if (!Selected(row).Any()) throw new InvalidOperationException("先为这个文件选择输出设备，或使用「连接游戏麦」。");
            if (!_router.Engine.RestartFile(row.Id)) await ApplyRowAsync(row);
            else _vm.StatusText = "已从头播放「" + row.Name + "」，其他声音通路保持连接。";
        });
    }

    private void StopFile_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.IsBusy || sender is not FrameworkElement { DataContext: SourceVm { IsFile: true } row }) return;
        if (_router.Engine.StopFile(row.Id))
            _vm.StatusText = "已停止「" + row.Name + "」的文件播放，人声与其他来源继续；输出设备选择已保留。";
    }

    private void UpdateFilePlayback(SourceVm row)
    {
        var state = _router.Engine.GetFilePlayback(row.Id);
        row.FilePlaying = state?.Playing == true;
        row.FileProgress = state is { DurationSeconds: > 0 } ? Math.Clamp(state.PositionSeconds / state.DurationSeconds * 100, 0, 100) : 0;
        if (state == null)
        {
            row.FilePlaybackText = "选择输出设备后开始播放 · " + (row.Loop ? "循环模式" : "单次模式");
            return;
        }
        string label = state.Playing ? (row.Loop ? "循环播放中" : "播放中") : state.Completed ? "已播放完" : "已停止";
        row.FilePlaybackText = $"{label} · {PlaybackTime(state.PositionSeconds)} / {PlaybackTime(state.DurationSeconds)}";
        row.Status = state.Playing ? $"{label} · {Selected(row).Count} 个输出" : $"{label} · 保留输出设备，可从头重播";
    }

    private static string PlaybackTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return $"{(int)time.TotalMinutes:00}:{time.Seconds:00}";
    }
}
