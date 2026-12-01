using System.IO;
using AudioRouter.Audio;

namespace AudioRouter.Windows;

internal static class SceneStoreSelfTest
{
    internal static IReadOnlyList<string> Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "Hushen-scenes-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SceneStore(root);
            if (store.Load("game") != null) throw new Exception("Empty scene must not invent a configuration.");
            var preset = new RoutingPreset { Version = 6, Mix = new(true, -31, 24, 42, 17),
                Sources = [new("one-shot", SourceKind.File, null, null, "tone.wav", 65, false, false, false, false, ["cable"], false, new() { ["cable"] = .25f })] };
            store.Save("game", new(preset, "tone.wav", null, "mic-id", false, "monitor-id", true));
            var loaded = store.Load("game")!;
            if (loaded.Preset.Mix != preset.Mix || loaded.Preset.Sources[0].Loop || loaded.MicrophoneDeviceId != "mic-id" || !loaded.WasQuickSharing)
                throw new Exception("Scene lost playback, source or mixing settings.");
            if (loaded.Preset.Sources[0].RouteGains?.GetValueOrDefault("cable") != .25f)
                throw new Exception("Scene lost independent output branch gain.");
            store.Save("game", loaded with { MusicOnly = true });
            if (!store.Load("game")!.MusicOnly) throw new Exception("Scene overwrite did not commit.");
            bool refused = false;
            try { store.Load("../escape"); } catch (ArgumentException) { refused = true; }
            if (!refused) throw new Exception("Scene slot accepted a filesystem path.");
            File.WriteAllText(Path.Combine(root, "call.json"), "{broken");
            refused = false;
            try { store.Load("call"); } catch (InvalidDataException) { refused = true; }
            if (!refused) throw new Exception("Corrupted scene was accepted.");
            File.WriteAllText(Path.Combine(root, "speakers.json"), "null");
            refused = false;
            try { store.Load("speakers"); } catch (InvalidDataException) { refused = true; }
            if (!refused) throw new Exception("Null scene was accepted.");
            return ["PASS scene save/load/overwrite, playback and mix settings, empty/corrupt scenes and fixed-slot path validation"];
        }
        finally
        {
            string expectedParent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
            if (Directory.Exists(root) && string.Equals(Directory.GetParent(Path.GetFullPath(root))?.FullName.TrimEnd(Path.DirectorySeparatorChar), expectedParent, StringComparison.OrdinalIgnoreCase))
                Directory.Delete(root, true);
        }
    }
}
