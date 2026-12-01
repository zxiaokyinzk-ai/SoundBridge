using System.IO;
using System.Windows;
using AudioRouter.Audio;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace AudioRouter;

public partial class MainWindow
{
    private async void TestOutput_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: OutputPort port }) return;
        await RunActionAsync(() => TestOutputAsync(port));
    }

    private async Task TestOutputAsync(OutputPort port)
    {
        if (_closing) return;
        if (!port.IsPhysical || !_vm.Outputs.Any(p => p.Id == port.Id && p.IsPhysical))
            throw new InvalidOperationException("请选择当前可用的实体耳机或音响，再测试声音。");
        if (!double.IsFinite(port.Gain) || port.Gain <= 0)
            throw new InvalidOperationException("这个设备的转发音量为零，请先提高转发音量再测试。");

        using (var enumerator = new MMDeviceEnumerator())
        using (var device = enumerator.GetDevice(port.Id))
        {
            if (device.State != DeviceState.Active || device.DataFlow != DataFlow.Render)
                throw new InvalidOperationException("这个输出设备当前不可用，请重新连接设备后刷新。");
            if (device.AudioEndpointVolume.Mute || device.AudioEndpointVolume.MasterVolumeLevelScalar <= .001f)
                throw new InvalidOperationException("这个设备在 Windows 中已静音或音量为零，请先恢复系统音量再测试。");
        }

        const int sampleRate = 48_000;
        const int frames = 21_600; // 450 ms, plus the selected output's manual delay.
        string tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string wavePath = Path.Combine(tempRoot, "hushen-speaker-test-" + Guid.NewGuid().ToString("N") + ".wav");
        string sourceId = "speaker-test:" + Guid.NewGuid().ToString("N");
        try
        {
            var samples = new float[frames * 2];
            for (int frame = 0; frame < frames; frame++)
            {
                // Short fades keep the test free of a hard start/stop click.
                float fade = Math.Min(1f, Math.Min(frame, frames - 1 - frame) / 240f);
                float sample = (float)(.006 * fade * Math.Sin(2 * Math.PI * 440 * frame / sampleRate));
                samples[frame * 2] = samples[frame * 2 + 1] = sample;
            }
            using (var writer = new WaveFileWriter(wavePath, WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 2)))
                writer.WriteSamples(samples, 0, samples.Length);

            _vm.StatusText = "正在向「" + port.ShortName + "」发送低音量测试音，请确认设备位置。";
            await _router.Engine.ConnectAsync(new SourceConfig
            {
                Id = sourceId, Name = "设备测试音", Kind = SourceKind.File, FilePath = wavePath,
                Loop = false, Gain = 1, DestinationIds = [port.Id]
            }, [port.Config()]);
            await Task.Delay(450 + port.DelayMs + 200);
        }
        finally
        {
            try { await _router.Engine.DisconnectAsync(sourceId); }
            finally
            {
                // Delete only the exact generated file directly inside the resolved temp directory.
                string resolved = Path.GetFullPath(wavePath);
                if (string.Equals(Path.GetDirectoryName(resolved), tempRoot, StringComparison.OrdinalIgnoreCase))
                {
                    try { if (File.Exists(resolved)) File.Delete(resolved); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        _vm.StatusText = "测试音已发送到「" + port.ShortName + "」。确认位置后，可给较早出声的设备增加延迟。";
    }
}
