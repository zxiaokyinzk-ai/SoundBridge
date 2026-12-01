using System.Windows;
using System.Windows.Controls;
using AudioRouter.Audio;
using AudioRouter.Windows;

namespace AudioRouter;

public partial class MainWindow
{
    private sealed record MicChoice(string Name, SourceVm? Row);
    private sealed record QuickRoute(SourceVm Row, bool WasManaged, HashSet<string> Before, HashSet<string> Applied);
    private readonly List<QuickRoute> _quickRoutes = [];
    private CableSignalMonitor? _cableMeter;
    private bool _inputBound;
    private int _meterTick;
    private string _otherCableApps = "";
    private string? _sendMusicId;
    private string? _sendMicId;
    private string? _sendCableId;
    private float _previousMusicRouteGain = 1f;

    private void CheckOtherCableSources(IEnumerable<AudioApplicationInfo> apps)
    {
        _otherCableApps = "";
        if (!_inputBound) return;
        var cableIds = _devices.Where(d => !d.IsInput && d.Name.EndsWith("(VB-Audio Virtual Cable)", StringComparison.OrdinalIgnoreCase))
            .Select(d => d.Id).ToHashSet();
        var chosen = _vm.Sources.Where(r => r.Managed && Selected(r).Any(p => cableIds.Contains(p.Id)))
            .Select(r => r.App?.ProcessId).ToHashSet();
        var extra = apps.Where(a => !chosen.Contains(a.ProcessId) && a.SignalDeviceIds.Any(cableIds.Contains));
        _otherCableApps = string.Join("、", extra.Select(a => a.Name).Distinct());
    }

    private void RefreshVoiceChoices()
    {
        var sources = _vm.Sources.Where(s => s.Kind != SourceKind.Microphone).ToList();
        if (ShareSourcePicker.ItemsSource is not List<SourceVm> old || !old.SequenceEqual(sources))
        {
            var selected = ShareSourcePicker.SelectedItem as SourceVm;
            ShareSourcePicker.ItemsSource = sources;
            ShareSourcePicker.SelectedItem = selected != null && sources.Contains(selected) ? selected :
                sources.FirstOrDefault(s => s.Kind == SourceKind.File || s.App?.ProcessName.ToLowerInvariant() is
                    "cloudmusic" or "qqmusic" or "spotify" or "vlc" or "potplayer64" or "wmplayer");
        }
        if (GroupSourcePicker.ItemsSource is not List<SourceVm> groupSources || !groupSources.SequenceEqual(sources))
        {
            var previous = GroupSourcePicker.SelectedItem as SourceVm;
            GroupSourcePicker.ItemsSource = sources;
            GroupSourcePicker.SelectedItem = previous != null && sources.Contains(previous) ? previous : null;
        }
        var mics = _vm.Sources.Where(s => s.Kind == SourceKind.Microphone).ToList();
        var choices = VoiceMicPicker.ItemsSource as List<MicChoice>;
        if (choices == null || !choices.Skip(1).Select(m => m.Row).SequenceEqual(mics))
        {
            var previous = VoiceMicPicker.SelectedItem as MicChoice;
            var updated = new List<MicChoice> { new("仅发送应用声音", null) };
            updated.AddRange(mics.Select(s => new MicChoice(s.Name, s)));
            VoiceMicPicker.ItemsSource = updated;
            VoiceMicPicker.SelectedItem = previous != null && updated.Any(m => m.Row == previous.Row)
                ? updated.First(m => m.Row == previous.Row)
                : updated.FirstOrDefault(m => m.Row != null && IsHeadphone(m.Name))
                    ?? updated.FirstOrDefault(m => _devices.Any(d => d.Id == m.Row?.DeviceId && d.IsDefault)) ?? updated[0];
        }
        var monitors = _devices.Where(d => !d.IsInput && !d.IsVirtualCable).ToList();
        if (MonitorDevicePicker.ItemsSource is not List<AudioDeviceInfo> physical || !physical.SequenceEqual(monitors))
        {
            var previous = MonitorDevicePicker.SelectedItem as AudioDeviceInfo;
            MonitorDevicePicker.ItemsSource = monitors;
            MonitorDevicePicker.SelectedItem = monitors.FirstOrDefault(d => d.Id == previous?.Id)
                ?? monitors.FirstOrDefault(d => IsHeadphone(d.Name)) ?? monitors.FirstOrDefault(d => d.IsDefault) ?? monitors.FirstOrDefault();
        }
    }

    private async void ConnectGameMic_Click(object sender, RoutedEventArgs e) => await RunActionAsync(async () =>
    {
        if (!_inputBound && _quickRoutes.Count == 0 && !GameInputBinding.HasRestorePoint &&
            (!_devices.Any(d => VirtualCableCheck.IsStandard(d, false)) || !_devices.Any(d => VirtualCableCheck.IsStandard(d, true))))
        { ShowConnectionCheck(); return; }
        if (_inputBound || _quickRoutes.Count > 0 || GameInputBinding.HasRestorePoint)
        {
            await StopGameMixAsync();
            return;
        }
        if (ShareSourcePicker.SelectedItem is not SourceVm source)
            throw new InvalidOperationException("先播放音乐或添加音频文件，再选择要发给队友的声音来源。");
        if (source.Kind == SourceKind.Process && source.App?.IsActive != true)
            throw new InvalidOperationException("选中的应用已暂停，请让它开始播放。");
        if (MonitorDevicePicker.SelectedItem is not AudioDeviceInfo monitor)
            throw new InvalidOperationException("请选择耳机或音响作为本地播放设备。");
        var cable = _devices.FirstOrDefault(d => VirtualCableCheck.IsStandard(d, false));
        var input = _devices.FirstOrDefault(d => VirtualCableCheck.IsStandard(d, true));
        if (cable == null || input == null) throw new InvalidOperationException("标准 VB-CABLE 播放/录音端口尚未全部可用，请在「设备与诊断」检查状态，已安装时无需重复下载。");
        if (VoiceMicPicker.SelectedItem is not MicChoice chosenMic)
            throw new InvalidOperationException("请选择实体麦克风，或明确选择「仅发送应用声音」。");
        var mic = chosenMic.Row;
        if (source.App != null && GameMicrophoneCheck.IsDeltaForce(source.App.ProcessName))
            throw new InvalidOperationException("请选择音乐播放器作为分享来源。三角洲包含队友语音，应输出到耳机。");
        using (var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator())
        {
            using var output = enumerator.GetDevice(monitor.Id);
            if (output.AudioEndpointVolume.Mute || output.AudioEndpointVolume.MasterVolumeLevelScalar < .001f)
                throw new InvalidOperationException("监听设备在 Windows 中已静音或音量为零，请先恢复耳机音量。");
            if (mic != null)
            {
                using var physicalMic = enumerator.GetDevice(mic.DeviceId!);
                if (mic.Muted || mic.Gain == 0 || physicalMic.AudioEndpointVolume.Mute ||
                    physicalMic.AudioEndpointVolume.MasterVolumeLevelScalar < .001f)
                    throw new InvalidOperationException("实体麦克风已静音或音量为零，请先恢复麦克风音量。");
            }
        }
        if (source.Muted || source.Gain == 0 || _vm.Outputs.First(p => p.Id == cable.Id).Gain == 0)
            throw new InvalidOperationException("声音来源或游戏麦转发音量为零，请在路由表取消静音或提高音量。");

        try
        {
            var targets = Selected(source).Where(p => !_devices.Any(d => d.Id == p.Id && d.IsMultichannelCable))
                .Select(p => p.Id).Append(monitor.Id).Append(cable.Id).ToArray();
            _sendMusicId = source.Id;
            _sendMicId = mic?.Id;
            _sendCableId = cable.Id;
            _previousMusicRouteGain = _router.Engine.GetRouteGain(source.Id, cable.Id);
            if (mic != null)
            {
                await AddGameRouteAsync(mic, Selected(mic).Select(p => p.Id).Append(cable.Id));
                for (int attempt = 0; attempt < 20 && !_router.Engine.ReceivedFrames(mic.Id); attempt++)
                    await Task.Delay(50);
                if (!_router.Engine.ReceivedFrames(mic.Id))
                    throw new InvalidOperationException("实体麦克风尚未返回音频，请检查设备和麦克风权限。");
            }
            await AddGameRouteAsync(source, targets);
            _cableMeter = await Task.Run(() => CableSignalMonitor.OpenAsync(input.Id));
            await Task.Run(() => GameInputBinding.Enable(input.Id, monitor.Id, cable.Id));
            _inputBound = true;
            _vm.StatusText = mic == null ? $"仅发送 {source.Name}，选择实体麦可一起发送人声。" :
                $"音乐与 {mic.Name} 已混合。游戏输入选 CABLE Output，游戏扬声器选 {monitor.Name}。";
        }
        catch
        {
            await StopGameMixAsync();
            throw;
        }
        finally { UpdateVoiceButtons(); }
    });

    private async Task AddGameRouteAsync(SourceVm row, IEnumerable<string> targets)
    {
        var before = Selected(row).Select(p => p.Id).ToHashSet();
        var after = targets.ToHashSet();
        _quickRoutes.Add(new(row, row.Managed, before, after));
        row.QuickBound = true;
        SetChecks(row, after);
        await ApplyRowAsync(row);
        if (!row.Managed || !Selected(row).Select(p => p.Id).ToHashSet().SetEquals(after))
            throw new InvalidOperationException($"{row.Name} 接入失败 · {row.Status}");
    }

    private async Task StopGameMixAsync()
    {
        Exception? restoreError = null;
        if (_inputBound || GameInputBinding.HasRestorePoint)
        {
            try { await Task.Run(() => GameInputBinding.Restore()); }
            catch (Exception ex) { restoreError = ex; }
        }
        _inputBound = false;
        _sharedMusicMuted = false;
        _ducking.Reset(); _duckMultiplier = 1;
        if (_sendMusicId != null && _sendCableId != null)
            _router.Engine.SetRouteGain(_sendMusicId, _sendCableId, _previousMusicRouteGain);
        _sendMusicId = null;
        _sendMicId = null;
        _sendCableId = null;
        if (_cableMeter != null) { await _cableMeter.DisposeAsync(); _cableMeter = null; }
        foreach (var change in _quickRoutes.ToArray())
        {
            if (_vm.Sources.Contains(change.Row) && change.Row.Managed)
            {
                var current = Selected(change.Row).Select(p => p.Id).ToHashSet();
                if (!change.WasManaged && current.SetEquals(change.Applied)) await ReleaseRowAsync(change.Row);
                else
                {
                    current.ExceptWith(change.Applied.Except(change.Before));
                    current.UnionWith(change.Before.Except(change.Applied));
                    SetChecks(change.Row, current);
                    await ApplyRowAsync(change.Row);
                }
            }
            change.Row.QuickBound = false;
            _quickRoutes.Remove(change);
        }
        UpdateVoiceButtons();
        CableSignalText.Text = "游戏麦已断开";
        _vm.StatusText = "已停止快捷发送并恢复录音设置";
        if (restoreError != null) throw new InvalidOperationException("已停止快捷发送。恢复设备时遇到问题 · " + restoreError.Message, restoreError);
    }

    private async void ToggleMonitoring_Click(object sender, RoutedEventArgs e) => await RunActionAsync(async () =>
    {
        if ((VoiceMicPicker.SelectedItem as MicChoice)?.Row is not SourceVm mic || MonitorDevicePicker.SelectedItem is not AudioDeviceInfo monitor)
            throw new InvalidOperationException("开启耳返前，请选一个实体麦克风和耳机。");
        var targets = Selected(mic).Select(p => p.Id).ToHashSet();
        if (!targets.Remove(monitor.Id)) targets.Add(monitor.Id);
        SetChecks(mic, targets);
        await ApplyRowAsync(mic);
        UpdateVoiceButtons();
    });

    private void UpdateVoiceButtons()
    {
        StopAllButton.IsEnabled = !_vm.IsBusy && (_vm.Sources.Any(s => s.Managed) || _inputBound || GameInputBinding.HasRestorePoint);
        bool sharing = _inputBound || _quickRoutes.Count != 0;
        ConnectGameButton.Content = sharing ? "断开游戏麦" : GameInputBinding.HasRestorePoint ? "恢复系统话筒" : "连接游戏麦";
        bool readyCable = _devices.Any(d => VirtualCableCheck.IsStandard(d, false)) && _devices.Any(d => VirtualCableCheck.IsStandard(d, true));
        var source = ShareSourcePicker.SelectedItem as SourceVm;
        bool needsRestore = GameInputBinding.HasRestorePoint;
        ConnectionTitle.Text = _sendMicId != null ? "音乐 + 人声  →  游戏麦克风" : sharing ? "音乐  →  游戏麦克风" : "选择来源，准备分享";
        bool musicPresent = _sendMusicId != null && _vm.Sources.Any(s => s.Id == _sendMusicId);
        var sharedFile = _router.Engine.GetFilePlayback(_sendMusicId ?? "");
        bool fileIdle = sharedFile is { Playing: false };

        ConnectionBadge.Text = sharing ? (!musicPresent ? (_sendMicId != null ? "音乐来源已退出 · 人声继续发送" : "音乐来源已退出，可断开后选择其他来源") :
            _sharedMusicMuted ? (_sendMicId != null ? "分享音乐已静音 · 人声继续发送" : "分享音乐已静音 · 当前未发送人声") :
            _sendMicId != null ? "音乐与人声正在发送 · 本地收听独立控制" : "仅发送音乐 · 当前未发送人声") :
            needsRestore ? "检测到上次的录音设置，可以先恢复。" : !readyCable ? "虚拟声卡尚未就绪，点击右侧按钮检查。" :
            source == null ? "先选择正在播放的应用，或添加一个音频文件。" : VoiceMicPicker.SelectedItem == null ? "请选择实体麦，或仅发送应用声音。" : MonitorDevicePicker.SelectedItem == null ? "请选择自己的耳机或音响。" :
            source.App?.IsActive == false ? "该应用已暂停，开始播放后即可连接。" : "已准备好，连接后在游戏里选择 CABLE Output。";
        if (sharing && fileIdle)
            ConnectionBadge.Text = (sharedFile!.Completed ? "文件已播放完" : "文件已停止") + (_sendMicId != null ? " · 人声继续发送" : " · 可从头重播");
        if (!sharing && !needsRestore && !readyCable) ConnectGameButton.Content = "检查虚拟声卡";
        ConnectGameButton.IsEnabled = sharing || needsRestore || !readyCable || (source != null && VoiceMicPicker.SelectedItem != null && MonitorDevicePicker.SelectedItem != null && source.App?.IsActive != false);
        ConnectGameButton.Style = (Style)FindResource(sharing ? "ActiveButton" : "PrimaryButton");
        ShareMusicMuteButton.IsEnabled = _inputBound && musicPresent;
        ShareMusicMuteButton.Content = _sharedMusicMuted ? "恢复分享音乐" : "静音分享音乐";
        ShareMusicMuteButton.Style = (Style)FindResource(_sharedMusicMuted ? "ActiveButton" : typeof(Button));
        MusicSendState.Text = _inputBound && !musicPresent ? "来源已退出 · 断开后可重新选择" : _sharedMusicMuted ? "已静音 · 对方暂时听不到音乐" : _inputBound ? "音乐发送通路已连接 · Ctrl+Alt+M 静音" : "只影响对方听到的音乐";
        if (_inputBound && fileIdle) MusicSendState.Text = "文件已停止出声 · 可播放 / 从头重播";
        if (source?.IsFile == true && !_sharedMusicMuted) MusicSendState.Text = source.FilePlaybackText;
        ShareSourcePicker.IsEnabled = !sharing;
        ShareSourcePicker.ToolTip = sharing ? "分享中需先断开游戏麦，再更换来源。输出设备页可独立选择其他来源。" : "选择要分享的应用或文件";
        var mic = (VoiceMicPicker.SelectedItem as MicChoice)?.Row;
        VoiceMixState.Text = VoiceMicPicker.SelectedItem == null ? "请选择麦克风" : mic == null ? "仅分享音乐" : "人声独立混入";
        VoiceMixHint.Text = mic == null ? "选择实体麦后，可同时发送说话声" : "调低音乐不会压低你的声音";
        var monitor = MonitorDevicePicker.SelectedItem as AudioDeviceInfo;
        bool audible = mic != null && Selected(mic).Any(p => p.Id == monitor?.Id);
        VoiceMicPicker.IsEnabled = !sharing && !audible;
        MonitorDevicePicker.IsEnabled = !sharing && !audible;
        MonitorButton.Style = (Style)FindResource(audible ? "ActiveButton" : typeof(Button));
        MonitorState.Text = audible ? "耳返已开启 · 仅你能听到" : "耳返已关闭 · 不影响游戏麦";
        VoiceMicPicker.ToolTip = sharing || audible ? "先断开游戏麦并关闭耳返，再更换麦克风。" : "选择实体麦，或仅发送应用声音";
        MonitorDevicePicker.ToolTip = sharing || audible ? "先断开游戏麦并关闭耳返，再更换本地收听设备。" : "用来听音乐、队友语音和耳返";
        MonitorButton.Content = audible ? "关闭耳返" : "开启耳返";
        MonitorButton.IsEnabled = mic != null && monitor != null;
    }

    private void MonitorVolume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_layoutReady) QueueMixSave();
        if (VoiceMicPicker?.SelectedItem is MicChoice { Row: { } row } && MonitorDevicePicker?.SelectedItem is AudioDeviceInfo monitor)
            _router.Engine.SetRouteGain(row.Id, monitor.Id, (float)e.NewValue / 100);
    }

    private void ApplyMonitorVolume(SourceVm row)
    {
        if (row.Id == _sendMusicId && _sendCableId != null)
            ApplyShareMusicGain();
        if (row.Kind == SourceKind.Microphone && VoiceMicPicker.SelectedItem is MicChoice choice && choice.Row == row
            && MonitorDevicePicker.SelectedItem is AudioDeviceInfo monitor)
            _router.Engine.SetRouteGain(row.Id, monitor.Id, (float)MonitorVolume.Value / 100);
    }
    private void MusicSendVolume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_layoutReady) { ApplyShareMusicGain(); QueueMixSave(); }
    }
}
