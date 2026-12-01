using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using AudioRouter.Audio;
using AudioRouter.Windows;

namespace AudioRouter;

public abstract class Bindable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value; Notify(name); return true;
    }
    public void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}

public sealed class OutputPort(string id, string label, string deviceName, bool available, bool isGame) : Bindable
{
    private int _channelIndex, _delayMs;
    private bool _inGroup;
    public bool InGroup { get => _inGroup; set => Set(ref _inGroup, value); }
    public int ChannelIndex { get => _channelIndex; set => Set(ref _channelIndex, Math.Clamp(value, 0, 3)); }
    public int DelayMs { get => _delayMs; set { if (value is < 0 or > 500) throw new ArgumentOutOfRangeException(nameof(value), "请输入 0–500 毫秒"); Set(ref _delayMs, value); } }
    public static string[] ChannelNames { get; } = ["立体声", "左声道", "右声道", "合并单声道"];
    public bool IsPhysical => Available && !IsGame;
    public string Id { get; } = id;
    public string Label { get; } = label;
    public string DeviceName { get; } = deviceName;
    public string ShortName => IsGame ? (DeviceName.Contains("16ch", StringComparison.OrdinalIgnoreCase) ? "游戏麦 · 16 声道" : "游戏麦 · 标准") :
        DeviceName.Contains('(') && DeviceName.EndsWith(')') ? DeviceName[(DeviceName.IndexOf('(') + 1)..^1] : DeviceName;
    public bool Available { get; } = available;
    public bool IsGame { get; } = isGame;
    private double _gain = 100;
    public double Gain { get => _gain; set => Set(ref _gain, Math.Clamp(value, 0, 100)); }
    public OutputConfig Config() => new() { Id = Id, DeviceId = Id, Name = DeviceName, Gain = (float)(Gain / 100),
        Channel = (SpeakerChannel)ChannelIndex, DelayMs = DelayMs };
}

public sealed class RouteCell(OutputPort port) : Bindable
{
    public OutputPort Port { get; } = port;
    private bool _connected;
    public bool Connected { get => _connected; set => Set(ref _connected, value); }
}

public sealed class SourceVm : Bindable
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public SourceKind Kind { get; init; }
    public bool IsFile => Kind == SourceKind.File;
    public bool CanChooseForSharing => Kind != SourceKind.Microphone;
    public string SourceGlyph => Kind == SourceKind.Microphone ? "\uE720" : Kind == SourceKind.File ? "\uE8D6" : "\uE737";
    public string? FilePath { get; init; }
    public string? DeviceId { get; init; }
    public AudioApplicationInfo? App { get; set; }
    public DateTime LastActive { get; set; }
    public DateTime LastAudio { get; set; }
    private bool _managed, _quickBound;
    public bool Managed { get => _managed; set { if (Set(ref _managed, value)) Notify(nameof(CanRelease)); } }
    public bool QuickBound { get => _quickBound; set { if (Set(ref _quickBound, value)) Notify(nameof(CanRelease)); } }
    public bool CanRelease => Managed && !QuickBound;
    public string? NativeNotice { get; set; }
    public ObservableCollection<RouteCell> Ports { get; } = [];
    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }
    private double _meter;
    public double Meter { get => _meter; set => Set(ref _meter, value); }
    private double _gain = 100;
    public double Gain { get => _gain; set => Set(ref _gain, Math.Clamp(value, 0, 100)); }
    private bool _muted;
    public bool Muted { get => _muted; set => Set(ref _muted, value); }
    private bool _loop = true, _filePlaying;
    private string _filePlaybackText = "选择输出设备后开始播放";
    private double _fileProgress;
    public static string[] PlaybackModes { get; } = ["单次播放", "循环播放"];
    public bool Loop { get => _loop; set { if (Set(ref _loop, value)) Notify(nameof(PlaybackMode)); } }
    public int PlaybackMode { get => Loop ? 1 : 0; set => Loop = value == 1; }
    public bool FilePlaying { get => _filePlaying; set { if (Set(ref _filePlaying, value)) Notify(nameof(FilePlayLabel)); } }
    public string FilePlayLabel => FilePlaying ? "从头重播" : "播放";
    public string FilePlaybackText { get => _filePlaybackText; set => Set(ref _filePlaybackText, value); }
    public double FileProgress { get => _fileProgress; set => Set(ref _fileProgress, value); }
    public SourceConfig Config() => new() { Id = Id, Name = Name, Kind = Kind, ProcessId = (uint)(App?.ProcessId ?? 0),
        DeviceId = DeviceId, FilePath = FilePath, Gain = (float)(Gain / 100), Muted = Muted, Loop = IsFile && Loop };
}

public sealed class MainViewModel : Bindable
{
    private bool _busy, _canUndoRemove;
    public bool IsBusy { get => _busy; set { if (Set(ref _busy, value)) Notify(nameof(IsIdle)); } }
    public bool IsIdle => !IsBusy;
    public bool CanUndoRemove { get => _canUndoRemove; set => Set(ref _canUndoRemove, value); }
    public ObservableCollection<SourceVm> Sources { get; } = [];
    public ObservableCollection<OutputPort> Outputs { get; } = [];
    private string _status = "正在查找播放设备和应用…";
    public string StatusText { get => _status; set => Set(ref _status, value); }
    private string _detection = "";
    public string Detection { get => _detection; set => Set(ref _detection, value); }
    private string _cableAction = "检查设备";
    public string CableActionText { get => _cableAction; set => Set(ref _cableAction, value); }
    private string _cable = "";
    public string CableStatusText { get => _cable; set => Set(ref _cable, value); }
}

// Versions 1 and 2 share source metadata. Version 2 stores the actual endpoint IDs.
public sealed class RoutingPreset
{
    public int Version { get; set; } = 1;
    public List<PresetOutput> Outputs { get; set; } = [];
    public List<PresetSource> Sources { get; set; } = [];
    public MixPreferences? Mix { get; set; }
}
public sealed record MixPreferences(bool AutoDucking = false, double ThresholdDb = -35, double RemainingPercent = 30,
    double MusicVolume = 25, double MonitorVolume = 35);
public sealed record PresetOutput(string Id, string? DeviceId, double Gain,
    int ChannelIndex = 0, int DelayMs = 0, bool InGroup = false);
public sealed record PresetSource(string Name, SourceKind Kind, string? ProcessName, string? DeviceId, string? FilePath,
    double Gain, bool Muted, bool ToHeadphones, bool ToSpeakers, bool ToGame, List<string>? Endpoints = null, bool Loop = true,
    Dictionary<string, float>? RouteGains = null);
