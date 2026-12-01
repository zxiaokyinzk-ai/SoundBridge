using System.IO;
using System.Text.Json;

namespace AudioRouter.Windows;

internal sealed record AudioScene(RoutingPreset Preset, string? SourceFilePath = null, string? SourceProcessName = null,
    string? MicrophoneDeviceId = null, bool MusicOnly = false, string? MonitorDeviceId = null,
    bool WasQuickSharing = false, int Version = 1);

internal sealed class SceneStore
{
    private readonly string _directory;
    internal SceneStore(string? directory = null) => _directory = Path.GetFullPath(directory ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hushen工具箱", "scenes"));

    internal static string Name(string slot) => slot switch
    {
        "game" => "三角洲开黑", "call" => "微信通话", "speakers" => "音乐外放",
        _ => throw new ArgumentException("无法识别的场景位置。", nameof(slot))
    };

    private string ScenePath(string slot)
    {
        _ = Name(slot);
        return Path.Combine(_directory, slot + ".json");
    }
    internal bool Exists(string slot) => File.Exists(ScenePath(slot));

    internal void Save(string slot, AudioScene scene)
    {
        Validate(scene);
        string target = ScenePath(slot);
        Directory.CreateDirectory(_directory);
        string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(scene, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, target, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal AudioScene? Load(string slot)
    {
        string target = ScenePath(slot);
        if (!File.Exists(target)) return null;
        try
        {
            var scene = JsonSerializer.Deserialize<AudioScene>(File.ReadAllText(target));
            Validate(scene);
            return scene;
        }
        catch (JsonException ex) { throw new InvalidDataException("场景文件内容无法读取，请重新保存这个场景。", ex); }
    }

    private static void Validate(AudioScene? scene)
    {
        if (scene == null || scene.Version != 1 || scene.Preset == null || scene.Preset.Version is < 1 or > 6 ||
            scene.Preset.Outputs == null || scene.Preset.Sources == null ||
            scene.Preset.Outputs.Any(x => x == null || !double.IsFinite(x.Gain)) ||
            scene.Preset.Sources.Any(x => x == null || !double.IsFinite(x.Gain) || !Enum.IsDefined(x.Kind)))
            throw new InvalidDataException("场景文件格式无法识别，请重新保存这个场景。");
    }
}
