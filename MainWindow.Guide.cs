using System.Windows;
using AudioRouter.Windows;
using NAudio.CoreAudioApi;

namespace AudioRouter;

public partial class MainWindow
{
    private async void QuickGuide_Click(object sender, RoutedEventArgs e)
    {
        bool hearOthers = sender is FrameworkElement { Tag: "hear" };
        await RunActionAsync(async () =>
        {
            var recordings = await Task.Run(GameMicrophoneCheck.Read);
            GuideResult.Text = BuildConnectionGuide(hearOthers, recordings);
        });
    }

    private string BuildConnectionGuide(bool hearOthers, GameMicrophoneCheck recordings)
    {
        var lines = new List<string>();
        var monitor = MonitorDevicePicker.SelectedItem as AudioDeviceInfo;
        using var enumerator = new MMDeviceEnumerator();
        if (monitor == null) lines.Add("• 先在工作台选择自己的耳机或音响。");
        else
        {
            using var device = enumerator.GetDevice(monitor.Id);
            lines.Add(device.AudioEndpointVolume.Mute || device.AudioEndpointVolume.MasterVolumeLevelScalar <= .001f
                ? "• 本地收听设备已静音或音量为零，请在 Windows 中恢复。"
                : $"• 本地收听设备可用：{monitor.Name}。");
        }
        if (hearOthers)
        {
            if (enumerator.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Communications, out var comm))
            {
                using (comm) lines.Add("• Windows 默认通话播放：" + comm!.FriendlyName + "。");
            }
            lines.Add("• 在游戏或微信中把扬声器设为实体耳机，不要选 CABLE Input / Output。");
            lines.Add("• 检查队伍语音音量、收听频道，以及对方是否正在发言。耳返只让你听见自己，不能代替队友语音。");
        }
        else
        {
            bool cableReady = _devices.Any(d => VirtualCableCheck.IsStandard(d, false)) && _devices.Any(d => VirtualCableCheck.IsStandard(d, true));
            lines.Add(cableReady ? "• VB-CABLE 播放与录音端均可用，无需重复安装。" : "• VB-CABLE 端口尚未配对就绪，请先检查上方状态。");
            lines.Add(_inputBound ? "• 游戏麦快捷分享已连接。" : "• 工作台尚未连接游戏麦。选择来源与实体麦，再点「连接游戏麦」。");
            if (_sharedMusicMuted) lines.Add("• 分享音乐被手动静音，点击「恢复分享音乐」或按 Ctrl+Alt+M。");
            if (MusicSendVolume.Value == 0) lines.Add("• 音乐发送音量为 0，请提高音量。");
            if (_sendMusicId != null && _router.Engine.GetFilePlayback(_sendMusicId) is { Playing: false }) lines.Add("• 当前音频文件已停止或播放完，点击「播放」从头重播。");
            if (_sendMicId == null) lines.Add("• 当前没有快捷接入实体麦。如需让对方听见说话，先选择实体麦再连接。");
            else lines.Add(_router.Engine.GetMeters().SourcePeaks.GetValueOrDefault(_sendMicId) > .0001f ? "• 实体麦当前有输入电平。" : "• 实体麦当前无电平，请说话后再检查，并核对麦克风音量与权限。");
            if (_cableMeter != null) lines.Add(_cableMeter.HasRecentSignal ? "• 虚拟话筒最近读到了音频信号。" : "• 虚拟话筒最近没有明显信号，请先让所选来源播放或对着实体麦说话。");
            lines.Add("• 游戏或微信的输入应选 CABLE Output；使用按键发言时，还需要按住游戏内发言键。");
            lines.Add("• 当前默认通话麦克风：" + recordings.CommunicationsInput + "。");
        }
        lines.Add("本机状态不能确认对方实际听感；调整后请在真实通话中确认。");
        return string.Join(Environment.NewLine, lines);
    }
}
