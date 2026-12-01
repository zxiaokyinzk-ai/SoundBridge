using System.IO;
using System.Windows;
using System.Windows.Controls;
using AudioRouter.Audio;
using AudioRouter.Windows;

namespace AudioRouter;

public partial class MainWindow
{
    internal static string? SceneDirectoryOverride { get; set; }
    private SceneStore Scenes => new(SceneDirectoryOverride);
    private void RefreshSceneCards()
    {
        foreach (var entry in new[] { (Slot: "game", Label: "GameSceneState", Button: "LoadGameSceneButton"),
            (Slot: "call", Label: "CallSceneState", Button: "LoadCallSceneButton"), (Slot: "speakers", Label: "SpeakerSceneState", Button: "LoadSpeakerSceneButton") })
        {
            bool exists = Scenes.Exists(entry.Slot);
            if (FindName(entry.Label) is TextBlock label) label.Text = exists ? "已有本机配置" : "尚未保存";
            if (FindName(entry.Button) is Button button)
            {
                button.IsEnabled = exists;
                button.ToolTip = exists ? "替换当前转发路由，连接这个场景中保存的来源和设备。" : "先调整设备与声音，再保存当前配置。";
            }
        }
    }

    private void ShowSceneStatus(string text)
    {
        if (FindName("SceneStatus") is TextBlock status) status.Text = text;
        _vm.StatusText = text;
    }

    private async void SaveScene_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string slot }) return;
        await RunActionAsync(() =>
        {
            var selected = (slot == "speakers" ? GroupSourcePicker : ShareSourcePicker).SelectedItem as SourceVm;
            var microphone = VoiceMicPicker.SelectedItem as MicChoice;
            var monitor = MonitorDevicePicker.SelectedItem as AudioDeviceInfo;
            Scenes.Save(slot, new(BuildPreset(), selected?.FilePath, selected?.App?.ProcessName,
                microphone?.Row?.DeviceId, microphone?.Row == null, monitor?.Id, _inputBound));
            RefreshSceneCards();
            ShowSceneStatus("已保存「" + SceneStore.Name(slot) + "」：路由、设备、播放模式和混音设置。");
            return Task.CompletedTask;
        });
    }

    private async void LoadScene_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string slot }) return;
        await RunActionAsync(async () =>
        {
            var saved = Scenes.Load(slot);
            if (saved == null)
            {
                ShowSceneStatus("「" + SceneStore.Name(slot) + "」还没有保存。先调整设备与路由，再点保存。");
                return;
            }
            await ApplyPresetAsync(saved.Preset);
            if (_inputBound || _quickRoutes.Count != 0 || GameInputBinding.HasRestorePoint)
            {
                ShowSceneStatus("原连接尚未恢复，场景未完成载入。请先检查并停止原连接。");
                return;
            }
            string routingStatus = _vm.StatusText;
            if (!routingStatus.StartsWith("方案已载入", StringComparison.Ordinal))
            {
                ShowSceneStatus("场景未完成载入：" + routingStatus);
                return;
            }
            RefreshVoiceChoices();
            var missing = new List<string>();
            (slot == "speakers" ? GroupSourcePicker : ShareSourcePicker).SelectedIndex = -1;
            if (saved.SourceFilePath != null || saved.SourceProcessName != null)
            {
                var source = _vm.Sources.FirstOrDefault(s => saved.SourceFilePath != null
                    ? s.IsFile && string.Equals(s.FilePath, saved.SourceFilePath, StringComparison.OrdinalIgnoreCase)
                    : s.Kind == SourceKind.Process && string.Equals(s.App?.ProcessName, saved.SourceProcessName, StringComparison.OrdinalIgnoreCase));
                (slot == "speakers" ? GroupSourcePicker : ShareSourcePicker).SelectedItem = source;
                if (source == null) missing.Add("分享来源暂不可用");
            }
            if (VoiceMicPicker.ItemsSource is List<MicChoice> microphones)
            {
                var mic = saved.MusicOnly ? microphones.FirstOrDefault(m => m.Row == null)
                    : microphones.FirstOrDefault(m => m.Row?.DeviceId == saved.MicrophoneDeviceId && m.Row != null);
                if (mic != null) VoiceMicPicker.SelectedItem = mic;
                else { VoiceMicPicker.SelectedIndex = -1; missing.Add("保存的实体麦未连接，请先重新选择"); }
            }
            if (saved.MonitorDeviceId != null)
            {
                var monitor = _devices.FirstOrDefault(d => d.Id == saved.MonitorDeviceId && !d.IsInput && !d.IsVirtualCable);
                if (monitor != null) MonitorDevicePicker.SelectedItem = monitor;
                else { MonitorDevicePicker.SelectedIndex = -1; missing.Add("保存的收听设备未连接，请先重新选择"); }
            }
            if (saved.Preset.Version < 6)
                foreach (var row in _vm.Sources.Where(s => s.Managed)) ApplyMonitorVolume(row);
            if (slot == "speakers") NavSpeakers.IsChecked = true;
            else NavVoice.IsChecked = true;
            UpdateVoiceButtons();
            string message = "「" + SceneStore.Name(slot) + "」场景路由已载入。" + routingStatus;
            if (missing.Count > 0) message += " · " + string.Join("；", missing);
            if (saved.WasQuickSharing) message += " · 如需切换系统话筒，请点连接游戏麦。";
            ShowSceneStatus(message);
        });
    }
}
