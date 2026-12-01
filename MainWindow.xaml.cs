using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using AudioRouter.Audio;
using AudioRouter.Windows;
using Microsoft.Win32;

namespace AudioRouter;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();
    private readonly LiveRouter _router = new();
    private readonly SemaphoreSlim _operations = new(1);
    private readonly DispatcherTimer _scan = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly DispatcherTimer _meters = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private bool _syncing, _closing, _closed;
    private int _scanCount;
    private List<AudioDeviceInfo> _devices = [];

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        _layoutReady = true;
        InitializeMixPreferences();
        SourceInitialized += (_, _) => InitializeShortcuts();
        Closed += (_, _) => DisposeShortcuts();
        Loaded += async (_, _) =>
        {
            await ScanAsync(true);
            RefreshSceneCards();
            _scan.Start();
            _meters.Start();
        };
        _scan.Tick += async (_, _) => await ScanAsync(++_scanCount % 10 == 0);
        _meters.Tick += (_, _) => UpdateMeters();
        _router.Engine.Error += (_, error) => Dispatcher.BeginInvoke(async () =>
        {
            await RunActionAsync(async () => { await ReleaseAllAsync(); _vm.StatusText = error; });
        });
        Closing += WindowClosing;
    }

    private async Task ScanAsync(bool refreshDevices)
    {
        if (_closing || !await _operations.WaitAsync(0)) return;
        try
        {
            if (refreshDevices) await RefreshDevicesAsync();
            var apps = await Task.Run(AudioDeviceService.GetApplications);
            await UpdateAppsAsync(apps);
            if (_inputBound && _sendMicId != null && !_vm.Sources.Any(s => s.Id == _sendMicId))
            {
                await StopGameMixAsync();
                _vm.StatusText = "实体麦克风已断开，已停止快捷分享。重新连接设备后再继续。";
            }
            if (_inputBound && _sendMusicId != null && !_vm.Sources.Any(s => s.Id == _sendMusicId))
                _vm.StatusText = _sendMicId != null ? "音乐应用已关闭，人声继续送到游戏麦。" : "音乐应用已关闭，可断开游戏麦后选择其他来源。";
            RefreshVoiceChoices();
            UpdateVoiceButtons();
            UpdateGroupAction();
            CheckOtherCableSources(apps);
            if (NavSettings.IsChecked == true && GameMicPanel.IsExpanded)
            {
                try { GameMicResult.Text = (await Task.Run(GameMicrophoneCheck.Read)).Describe(); }
                catch (Exception ex) { GameMicResult.Text = "暂时无法读取录音设备 · " + ex.Message; }
            }
            var active = apps.Count(a => a.IsActive);
            _vm.Detection = active > 0 ? $"检测到 {active} 个活动应用" : "播放音乐或视频后，可在上方选择分享来源";
        }
        catch (Exception ex) { _vm.Detection = "无法读取音频会话，正在重试 · " + ex.Message; }
        finally { _operations.Release(); }
    }

    private bool _cableHasEndpoints;
    private async Task RefreshDevicesAsync()
    {
        try
        {
            var cableCheck = VirtualCableCheck.Analyze(await Task.Run(AudioDeviceService.GetAllDevices));
            _vm.CableStatusText = cableCheck.Summary;
            _cableHasEndpoints = cableCheck.HasEndpoints;
            _vm.CableActionText = cableCheck.HasEndpoints ? "检查设备" : "安装说明 ↗";
        }
        catch (Exception ex)
        {
            _cableHasEndpoints = true;
            _vm.CableActionText = "检查设备";
            _vm.CableStatusText = "暂时无法读取虚拟声卡状态，不能据此判断未安装。" + ex.Message;
        }
        var devices = await Task.Run(AudioDeviceService.GetDevices);
        if (_devices.Count > 0 && devices.SequenceEqual(_devices)) return;
        _devices = devices;
        var previousOutputs = _vm.Outputs.ToDictionary(p => p.Id);
        var selections = _vm.Sources.ToDictionary(s => s.Id, s => Selected(s).Select(p => p.Id).ToHashSet());
        var render = devices.Where(d => !d.IsInput).OrderByDescending(d => d.IsVirtualCable && !d.IsMultichannelCable)
            .ThenByDescending(d => IsHeadphone(d.Name))
            .ThenByDescending(d => d.IsDefault).ThenBy(d => d.IsVirtualCable).ThenBy(d => d.IsMultichannelCable);
        _vm.Outputs.Clear();
        foreach (var device in render)
        {
            var label = device.IsVirtualCable ? (device.IsMultichannelCable ? "游戏麦 · 16 声道" : "游戏麦克风") : IsHeadphone(device.Name) ? "耳机" : device.IsDefault ? "音响 · 默认" : "播放设备";
            var port = new OutputPort(device.Id, label, device.Name, true, device.IsVirtualCable) { Gain = previousOutputs.GetValueOrDefault(device.Id)?.Gain ?? 100, ChannelIndex = previousOutputs.GetValueOrDefault(device.Id)?.ChannelIndex ?? 0, DelayMs = previousOutputs.GetValueOrDefault(device.Id)?.DelayMs ?? 0, InGroup = previousOutputs.GetValueOrDefault(device.Id)?.InGroup ?? false };
            SubscribeOutput(port);
            _vm.Outputs.Add(port);
        }
        if (!_vm.Outputs.Any(p => p.IsGame)) _vm.Outputs.Add(new("missing-game", "游戏麦克风", "需要虚拟声卡", false, true));
        foreach (var row in _vm.Sources.ToArray())
        {
            if (row.Kind == SourceKind.Microphone && !devices.Any(d => d.Id == row.DeviceId))
            {
                await ReleaseRowAsync(row);
                _vm.Sources.Remove(row);
                continue;
            }
            BindPorts(row, selections[row.Id]);
            if (row.Managed) await ApplyRowAsync(row);
        }
        foreach (var mic in devices.Where(d => d.IsInput && !d.IsVirtualCable))
        {
            if (_vm.Sources.Any(r => r.DeviceId == mic.Id)) continue;
            AddRow(new SourceVm { Id = "mic:" + mic.Id, Name = mic.Name, Kind = SourceKind.Microphone,
                DeviceId = mic.Id, Status = "麦克风 · 勾选输出口后采集" });
        }
        if (!_inputBound) _vm.StatusText = "设备已就绪";
    }

    private static bool IsHeadphone(string name) =>
        new[] { "耳机", "HECATE", "headphone", "headset" }.Any(n => name.Contains(n, StringComparison.OrdinalIgnoreCase));

    private void SubscribeOutput(OutputPort port) => port.PropertyChanged += (_, e) =>
    {
        if (e.PropertyName == nameof(OutputPort.InGroup)) UpdateGroupAction();
        if (e.PropertyName is nameof(OutputPort.ChannelIndex) or nameof(OutputPort.DelayMs))
        {
            _router.Engine.SetSpeakerProcessing(port.Id, (SpeakerChannel)port.ChannelIndex, port.DelayMs);
            _vm.StatusText = "已更新转发声道和延迟。应用原声直出的设备请在原应用中调整。";
        }
        if (e.PropertyName == nameof(OutputPort.Gain)) _router.Engine.SetOutputGain(port.Id, (float)(port.Gain / 100));
    };

    private async Task UpdateAppsAsync(List<AudioApplicationInfo> apps)
    {
        var now = DateTime.UtcNow;
        var seen = new HashSet<string>();
        foreach (var app in apps)
        {
            var id = $"app:{app.ProcessId}:{app.StartTimeTicks}";
            seen.Add(id);
            var row = _vm.Sources.FirstOrDefault(s => s.Id == id);
            if (row == null)
            {
                if (!app.IsActive) continue;
                row = new SourceVm { Id = id, Name = app.Name, Kind = SourceKind.Process, App = app };
                AddRow(row);
            }
            var previous = row.App;
            row.App = app;
            if (app.IsActive) row.LastActive = now;
            if (app.Peak > 0.00001f) row.LastAudio = now;
            if (!row.Managed && !app.IsActive && now - row.LastActive > TimeSpan.FromSeconds(5))
            {
                _vm.Sources.Remove(row);
                continue;
            }
            if (!row.Managed) SetChecks(row, NativeOutputs(row, app));
            else if (app.IsActive && (previous == null || !previous.IsActive ||
                !previous.ActiveDeviceIds.ToHashSet().SetEquals(app.ActiveDeviceIds) ||
                !previous.PlayingDeviceIds.ToHashSet().SetEquals(app.PlayingDeviceIds) ||
                !previous.RoutingProcessIds.ToHashSet().SetEquals(app.RoutingProcessIds) ||
                (!Selected(row).Any() && app.AudibleDeviceIds.Length > 0)))
            {
                await ApplyRowAsync(row);
            }
            var state = !app.IsActive ? "已暂停" : now - row.LastAudio < TimeSpan.FromSeconds(2) ? "正在播放" : "音频流活动";
            row.Status = row.NativeNotice ?? (row.Managed && !Selected(row).Any() ? "已断开所有输出" : $"{state} · {app.DeviceName}");
        }
        foreach (var row in _vm.Sources.Where(r => r.Kind == SourceKind.Process && !seen.Contains(r.Id)).ToArray())
        {
            if (row.Managed && row.App is { } app && SameProcessStillRunning(app))
            {
                row.App = app with { IsActive = false, Peak = 0, ActiveDeviceIds = [], SignalDeviceIds = [], AudibleDeviceIds = [] };
                row.Status = "等待应用恢复播放 · 已保留连接";
                continue;
            }
            if (row.Managed) await ReleaseRowAsync(row);
            _vm.Sources.Remove(row);
        }
    }

    private static bool SameProcessStillRunning(AudioApplicationInfo app)
    {
        try
        {
            using var process = Process.GetProcessById(app.ProcessId);
            return !process.HasExited && process.ProcessName.Equals(app.ProcessName, StringComparison.OrdinalIgnoreCase) &&
                (app.StartTimeTicks == 0 || process.StartTime.ToUniversalTime().Ticks == app.StartTimeTicks);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    private void AddRow(SourceVm row)
    {
        BindPorts(row, []);
        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SourceVm.Gain)) _router.Engine.SetSourceGain(row.Id, (float)(row.Gain / 100));
            if (e.PropertyName == nameof(SourceVm.Muted)) _router.Engine.SetSourceMuted(row.Id, row.Muted);
            if (e.PropertyName == nameof(SourceVm.Loop) && row.IsFile) _router.Engine.SetFileLoop(row.Id, row.Loop);
        };
        if (row.Kind == SourceKind.Process)
            _vm.Sources.Insert(_vm.Sources.TakeWhile(s => s.Kind == SourceKind.Process).Count(), row);
        else _vm.Sources.Add(row);
    }

    private void BindPorts(SourceVm row, HashSet<string> selected)
    {
        row.Ports.Clear();
        foreach (var port in _vm.Outputs)
        {
            var cell = new RouteCell(port) { Connected = port.Available && selected.Contains(port.Id) };
            cell.PropertyChanged += async (_, _) =>
            {
                if (_syncing || _closing) return;
                // Mark ownership immediately so a pending discovery read cannot overwrite the user's click.
                row.Managed = true;
                await RunActionAsync(() => ApplyRowAsync(row));
            };
            row.Ports.Add(cell);
        }
    }

    private static List<OutputPort> Selected(SourceVm row) =>
        row.Ports.Where(c => c.Connected && c.Port.Available).Select(c => c.Port).ToList();

    private static IEnumerable<string> NativeOutputs(SourceVm row, AudioApplicationInfo app)
    {
        if (app.SignalDeviceIds.Length > 0) return app.AudibleDeviceIds.Intersect(app.SignalDeviceIds);
        if (app.AudibleDeviceIds.Length <= 1) return app.AudibleDeviceIds;
        return Selected(row).Select(p => p.Id).Intersect(app.AudibleDeviceIds);
    }

    private void SetChecks(SourceVm row, IEnumerable<string> ids)
    {
        var selected = ids.ToHashSet();
        _syncing = true;
        try { foreach (var cell in row.Ports) cell.Connected = selected.Contains(cell.Port.Id) && cell.Port.Available; }
        finally { _syncing = false; }
    }

    private async Task ApplyRowAsync(SourceVm row, Dictionary<string, float>? restoredRouteGains = null)
    {
        if (!_vm.Sources.Contains(row)) return;
        try
        {
            var config = row.Config();
            if (restoredRouteGains != null)
                config.DestinationGains = restoredRouteGains.Where(p => float.IsFinite(p.Value)).ToDictionary(p => p.Key, p => Math.Clamp(p.Value, 0, 2));
            if (row.Id == _sendMusicId && _sendCableId != null)
                config.DestinationGains[_sendCableId] = _sharedMusicMuted ? 0 : (float)MusicSendVolume.Value / 100 * _duckMultiplier;
            if (row.Kind == SourceKind.Microphone && VoiceMicPicker.SelectedItem is MicChoice choice && choice.Row == row && MonitorDevicePicker.SelectedItem is AudioDeviceInfo monitor)
                config.DestinationGains[monitor.Id] = (float)MonitorVolume.Value / 100;
            var selected = Selected(row);
            var outputs = selected.Select(p => p.Config()).ToList();
            var app = row.App;
            if (app != null)
            {
                var current = (await Task.Run(AudioDeviceService.GetApplications)).FirstOrDefault(a =>
                    a.ProcessId == app.ProcessId && a.StartTimeTicks == app.StartTimeTicks);
                if (current == null && SameProcessStillRunning(app))
                {
                    await _router.Engine.DisconnectAsync(row.Id);
                    row.Managed = true;
                    row.Status = "等待应用恢复播放 · 已保留连接";
                    _vm.StatusText = row.Name + " · " + row.Status;
                    return;
                }
                if (current == null) throw new InvalidOperationException("原应用已退出。");
                row.App = app = current;
            }
            row.NativeNotice = await Task.Run(() => _router.ConnectAsync(config, app, outputs));
            ApplyMonitorVolume(row);
            row.Managed = row.Kind == SourceKind.Process || selected.Count > 0;
            row.Status = row.NativeNotice ?? (selected.Count == 0 ? "已断开所有输出" : "已连接 · " + string.Join("、", selected.Select(p => p.DeviceName)));
            _vm.StatusText = row.Name + " · " + row.Status;
        }
        catch (Exception ex)
        {
            await ReleaseRowAsync(row);
            _vm.StatusText = $"{row.Name} 连接失败 · {ex.Message}" + (row.Managed ? " · 请点恢复系统播放重试" : "");
            row.Status = ex.Message;
        }
    }

    private async Task ReleaseRowAsync(SourceVm row)
    {
        try
        {
            await Task.Run(() => _router.ReleaseAsync(row.Id));
            row.Managed = false;
            row.NativeNotice = null;
            SetChecks(row, row.App is { } app ? NativeOutputs(row, app) : []);
            row.Status = row.Kind == SourceKind.Process ? "跟随应用播放" : "未连接";
        }
        catch (Exception ex) { _vm.StatusText = row.Name + " 恢复失败 · " + ex.Message; }
    }

    private async Task ReleaseAllAsync()
    {
        if (_inputBound || _quickRoutes.Count > 0 || GameInputBinding.HasRestorePoint) await StopGameMixAsync();
        foreach (var row in _vm.Sources.Where(s => s.Managed).ToArray()) await ReleaseRowAsync(row);
        if (!_vm.Sources.Any(s => s.Managed)) _vm.StatusText = "已停止转发，应用按系统设置播放";
    }

    private void UpdateMeters()
    {
        if (_cableMeter != null && ++_meterTick % 4 == 0)
        {
            var level = _cableMeter.ReadLevel();
            if (_sendMicId != null)
                level += _router.Engine.GetMeters().SourcePeaks.GetValueOrDefault(_sendMicId) > .0001f
                    ? " · 人声有信号" : " · 人声当前无电平，请说话检查";
            CableSignalText.Text = _otherCableApps.Length == 0 ? level :
                $"{level} · {_otherCableApps} 也在虚拟线上播放，可在该应用中把输出改为耳机";
        }
        var meters = _router.Engine.GetMeters();
        UpdateDucking(_sendMicId == null ? 0 : meters.SourcePeaks.GetValueOrDefault(_sendMicId));
        MusicInputMeter.Value = 100 * (_sendMusicId == null ? 0 : meters.SourcePeaks.GetValueOrDefault(_sendMusicId));
        VoiceInputMeter.Value = 100 * (_sendMicId == null ? 0 : meters.SourcePeaks.GetValueOrDefault(_sendMicId));
        if (_inputBound)
        {
            float music = _sendMusicId == null ? 0 : meters.SourcePeaks.GetValueOrDefault(_sendMusicId);
            float voice = _sendMicId == null ? 0 : meters.SourcePeaks.GetValueOrDefault(_sendMicId);
            SendLevelsText.Text = $"音乐输入 {music * 100:0.0}% · 人声输入 {voice * 100:0.0}%";
        }
        else SendLevelsText.Text = "连接后显示音乐与人声电平";
        foreach (var r in _vm.Sources)
        {
            r.Meter = 100 * Math.Max(r.App?.Peak ?? 0, meters.SourcePeaks.GetValueOrDefault(r.Id));
            if (r.IsFile) UpdateFilePlayback(r);
        }
    }

    private async Task RunActionAsync(Func<Task> action)
    {
        await _operations.WaitAsync();
        try { _vm.IsBusy = true; StopAllButton.IsEnabled = false; await action(); }
        catch (Exception ex) { _vm.StatusText = ex.Message; }
        finally { _vm.IsBusy = false; _operations.Release(); UpdateVoiceButtons(); UpdateGroupAction(); }
    }

    private async void ConnectSpeakerGroup_Click(object sender, RoutedEventArgs e) => await RunActionAsync(async () =>
    {
        if (GroupSourcePicker.SelectedItem is not SourceVm source)
            throw new InvalidOperationException("请先选择应用或音频文件。");
        var group = _vm.Outputs.Where(p => p.IsPhysical && p.InGroup).ToList();
        if (group.Count == 0) throw new InvalidOperationException("请先勾选分组中的音响。");
        SetChecks(source, Selected(source).Select(p => p.Id).Concat(group.Select(p => p.Id)).ToArray());
        await ApplyRowAsync(source);
        if (!source.Managed) return;
        _vm.StatusText = source.NativeNotice ?? "已加入音响分组。声道和延迟作用于转发声音；添加音频文件可校准全部所选音响。";
    });

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await ScanAsync(true);
    private async void Stop_Click(object sender, RoutedEventArgs e) => await RunActionAsync(ReleaseAllAsync);

    private async void AddFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "导入音频文件", Filter = "音频文件|*.mp3;*.wav;*.flac;*.m4a;*.aac;*.wma;*.aiff;*.aif", Multiselect = true };
        if (dialog.ShowDialog(this) == true) await ImportAudioAsync(dialog.FileNames);
    }

    private async void RemoveFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SourceVm { Kind: SourceKind.File } row })
        {
            if (row.QuickBound) { _vm.StatusText = "这个文件正在分享，请先断开游戏麦再移除。"; return; }
            await RunActionAsync(async () => {
                await ReleaseRowAsync(row);
                if (row.Managed) return;
                _vm.Sources.Remove(row); _removedFile = row; _vm.CanUndoRemove = true;
                RefreshVoiceChoices();
                _vm.StatusText = "已从列表移除「" + row.Name + "」，磁盘上的文件保留，可点击撤销。";
            });
        }
    }

    private void SavePreset_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { FileName = "我的音频方案.json", Filter = "路由方案|*.json" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var preset = BuildPreset();
            File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(preset, new JsonSerializerOptions { WriteIndented = true }));
            _vm.StatusText = "方案已保存";
        }
        catch (Exception ex) { _vm.StatusText = "保存失败 · " + ex.Message; }
    }

    private RoutingPreset BuildPreset() => new RoutingPreset { Version = 6, Mix = ReadMixPreferences(),
                Outputs = _vm.Outputs.Where(p => p.Available).Select(p => new PresetOutput(p.Id, p.Id, p.Gain, p.ChannelIndex, p.DelayMs, p.InGroup)).ToList(),
                Sources = _vm.Sources.Where(s => s.Managed || s.Kind == SourceKind.File).Select(s => new PresetSource(s.Name, s.Kind,
                    s.App?.ProcessName, s.DeviceId, s.FilePath, s.Gain, s.Muted, false, false, false, Selected(s).Select(p => p.Id).ToList(), s.Loop,
                    Selected(s).ToDictionary(p => p.Id, p => s.Id == _sendMusicId && p.Id == _sendCableId ? (float)MusicSendVolume.Value / 100 : _router.Engine.GetRouteGain(s.Id, p.Id)))).ToList() };

    private async void LoadPreset_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "载入并连接方案", Filter = "路由方案|*.json" };
        if (dialog.ShowDialog(this) != true) return;
        await RunActionAsync(() => ApplyPresetAsync(JsonSerializer.Deserialize<RoutingPreset>(File.ReadAllText(dialog.FileName))));
    }

    private async Task ApplyPresetAsync(RoutingPreset? preset)
    {
        if (preset == null || preset.Version is < 1 or > 6 || preset.Outputs == null || preset.Sources == null)
            throw new InvalidDataException("无法识别该方案。");
        await ReleaseAllAsync();
        if (_vm.Sources.Any(r => r.Managed)) return;
        foreach (var r in _vm.Sources.Where(s => s.Kind == SourceKind.File).ToArray()) _vm.Sources.Remove(r);
        foreach (var output in preset.Outputs)
        {
            var port = _vm.Outputs.FirstOrDefault(p => p.Id == output.DeviceId);
            if (port != null)
            {
                port.Gain = Math.Clamp(output.Gain, 0, 100);
                port.ChannelIndex = port.IsPhysical ? output.ChannelIndex : 0;
                port.DelayMs = port.IsPhysical ? Math.Clamp(output.DelayMs, 0, 500) : 0;
                port.InGroup = port.IsPhysical && output.InGroup;
            }
        }
        _removedFile = null; _vm.CanUndoRemove = false;
        if (preset.Mix != null) ApplyMixPreferences(preset.Mix);
        int skipped = 0;
        var warnings = new List<string>();
        foreach (var s in preset.Sources)
        {
            var row = s.Kind switch {
                SourceKind.Process => _vm.Sources.FirstOrDefault(r => r.App?.ProcessName == s.ProcessName && r.Kind == SourceKind.Process),
                SourceKind.Microphone => _vm.Sources.FirstOrDefault(r => r.DeviceId == s.DeviceId && r.Kind == SourceKind.Microphone),
                _ => null
            };
            if (s.Kind == SourceKind.File && File.Exists(s.FilePath))
            {
                row = new SourceVm { Id = Guid.NewGuid().ToString("N"), Kind = s.Kind, FilePath = s.FilePath, Name = s.Name };
                AddRow(row);
            }
            if (row == null) { skipped++; continue; }
            var ids = preset.Version >= 2 ? s.Endpoints ?? [] :
                preset.Outputs.Where(p => (p.Id == "headphones" && s.ToHeadphones) || (p.Id == "speakers" && s.ToSpeakers) || (p.Id == "game" && s.ToGame))
                    .Select(p => p.DeviceId).OfType<string>().ToList();
            if (ids.Any(id => !_vm.Outputs.Any(p => p.Id == id && p.Available))) { skipped++; continue; }
            row.Gain = s.Gain; row.Muted = s.Muted; row.Loop = s.Loop;
            SetChecks(row, ids);
            await ApplyRowAsync(row, s.RouteGains);
            if (s.RouteGains != null)
                foreach (var port in Selected(row))
                    if (s.RouteGains.TryGetValue(port.Id, out float gain) && float.IsFinite(gain))
                        _router.Engine.SetRouteGain(row.Id, port.Id, Math.Clamp(gain, 0, 2));
            if (ids.Count > 0 && !row.Managed) warnings.Add(_vm.StatusText);
        }
        RefreshVoiceChoices();
        _vm.StatusText = $"方案已载入 · 跳过 {skipped} 个不可用来源或设备" + (warnings.Count > 0 ? " · " + string.Join(" / ", warnings) : "");
    }

    private static void Open(string target) => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    private void OpenSoundSettings_Click(object sender, RoutedEventArgs e) => Open("ms-settings:apps-volume");
    private void OpenRecordingSettings_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("control.exe", "mmsys.cpl,,1") { UseShellExecute = true });
    private void CableAction_Click(object sender, RoutedEventArgs e)
    {
        if (_cableHasEndpoints) OpenRecordingSettings_Click(sender, e);
        else OpenCableSite_Click(sender, e);
    }
    private void OpenCableSite_Click(object sender, RoutedEventArgs e) => Open("https://vb-audio.com/Cable/");
    private void ShowHelp_Click(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "正在播放的应用会自动出现，初始勾选表示 Windows 当前的播放设备。\n\n在「声音路由」的应用卡片中勾选多个设备即可同时播放。取消最后一个输出口会使该应用静音，点击「恢复系统播放」可恢复原设置。\n\n要给队友听，把音乐和实体麦克风都连接到同一个游戏麦克风。使用 VB-CABLE 时，Hushen工具箱输出到 CABLE Input，游戏麦克风选择 CABLE Output。游戏音效只选自己的耳机或音响。\n\n转发音量控制Hushen工具箱生成的副本，应用原声音量在原软件中调节。浏览器按照应用显示，多个标签页可能一起被捕获。", "Hushen工具箱 · 使用指南");

    private bool _exitRequested;

    internal void RequestExit()
    {
        _exitRequested = true;
        Close();
    }

    private async void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (_closed) return;
        e.Cancel = true;
        if (_closing) return;
        if (!_exitRequested)
        {
            Hide();
            return;
        }
        _closing = true;
        _scan.Stop();
        _meters.Stop();
        SaveMixPreferences();
        // Yield past the initial WPF Closing event before closing a second time.
        await Dispatcher.Yield();
        await RunActionAsync(ReleaseAllAsync);
        if ((_vm.Sources.Any(s => s.Managed) || GameInputBinding.HasRestorePoint) && MessageBox.Show(this, _vm.StatusText + "\n仍要退出吗？", "部分设备未恢复",
            MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        { _exitRequested = false; _closing = false; _scan.Start(); _meters.Start(); return; }
        await _router.Engine.DisposeAsync();
        _closed = true;
        Close();
    }
}
