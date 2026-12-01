using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using AudioRouter.Audio;

namespace AudioRouter;

public partial class MainWindow
{
    private readonly VoiceDucking _ducking = new();
    private float _duckMultiplier = 1;
    private bool _mixPreferencesReady;
    private readonly DispatcherTimer _saveMix = new() { Interval = TimeSpan.FromMilliseconds(400) };
    internal static string? MixSettingsOverride { get; set; }
    private static string MixSettingsPath => MixSettingsOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hushen工具箱", "mix-settings.json");

    private void InitializeMixPreferences()
    {
        _saveMix.Tick += (_, _) => SaveMixPreferences();
        try
        {
            if (File.Exists(MixSettingsPath) && JsonSerializer.Deserialize<MixPreferences>(File.ReadAllText(MixSettingsPath)) is { } saved)
                ApplyMixPreferences(saved);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { _vm.StatusText = "混音偏好暂时无法读取，使用默认值。"; }
        _mixPreferencesReady = true;
    }

    private MixPreferences ReadMixPreferences() => new(AutoDuck.IsChecked == true, DuckThreshold.Value, DuckRemaining.Value, MusicSendVolume.Value, MonitorVolume.Value);
    private static double ValidSetting(double value, double fallback, double min, double max) => double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
    private void ApplyMixPreferences(MixPreferences settings)
    {
        AutoDuck.IsChecked = settings.AutoDucking;
        DuckThreshold.Value = ValidSetting(settings.ThresholdDb, -35, -60, -15);
        DuckRemaining.Value = ValidSetting(settings.RemainingPercent, 30, 0, 100);
        MusicSendVolume.Value = ValidSetting(settings.MusicVolume, 25, 0, 100);
        MonitorVolume.Value = ValidSetting(settings.MonitorVolume, 35, 0, 100);
    }

    private void QueueMixSave()
    {
        if (!_mixPreferencesReady) return;
        _saveMix.Stop(); _saveMix.Start();
    }
    private void SaveMixPreferences()
    {
        _saveMix.Stop();
        if (!_mixPreferencesReady) return;
        string temp = MixSettingsPath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(MixSettingsPath)!);
            File.WriteAllText(temp, JsonSerializer.Serialize(ReadMixPreferences()));
            File.Move(temp, MixSettingsPath, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _vm.StatusText = "混音设置本次未能保存，下次启动使用上次设置。"; }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

    private void DuckSettingsChanged(object sender, RoutedEventArgs e)
    {
        if (!_layoutReady) return;
        UpdateDucking(0);
        QueueMixSave();
    }

    private void UpdateDucking(float micPeak)
    {
        bool enabled = AutoDuck.IsChecked == true && _inputBound && _sendMicId != null;
        _duckMultiplier = _ducking.Update(enabled, micPeak, Environment.TickCount64, DuckThreshold.Value, DuckRemaining.Value);
        ApplyShareMusicGain();
        DuckStatus.Text = AutoDuck.IsChecked != true ? "已关闭 · 音乐保持设定音量" : !_inputBound ? "已开启 · 连接游戏麦后生效" : _sendMicId == null ? "未接入实体麦 · 选择麦克风后再连接" :
            _sharedMusicMuted ? "分享音乐已手动静音" : _duckMultiplier < .98f ? $"正在降低音乐 · 当前发送 {MusicSendVolume.Value * _duckMultiplier:0}%" : "等待说话 · 仅影响发给对方的音乐";
    }

    private void ApplyShareMusicGain()
    {
        if (_sendMusicId != null && _sendCableId != null)
            _router.Engine.SetRouteGain(_sendMusicId, _sendCableId, _sharedMusicMuted ? 0 : (float)MusicSendVolume.Value / 100 * _duckMultiplier);
    }

    private void ShowDuckSettings_Click(object sender, RoutedEventArgs e)
    {
        NavSettings.IsChecked = true;
        DuckSettingsPanel.BringIntoView();
    }
}
