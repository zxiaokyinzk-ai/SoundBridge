using NAudio.Wave;
using System.IO;

namespace AudioRouter.Audio;

/// <summary>Uses generated WAV decoders and in-memory sinks; never opens an audio device.</summary>
internal static class FilePlaybackTransportSelfTest
{
    internal static async Task<IReadOnlyList<string>> RunAsync()
    {
        string directory = Path.Combine(Path.GetTempPath(), "Hushen-file-transport-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "short-mono-24k.wav");
        try
        {
            using (var writer = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(24_000, 1)))
                writer.WriteSamples(Enumerable.Repeat(.2f, 2400).ToArray(), 0, 2400);
            using var reader = new AudioFileReader(path);
            var first = new AudioRingBuffer();
            var second = new AudioRingBuffer();
            var independentMic = new AudioRingBuffer();
            independentMic.Write([.3f, .3f]);
            long samplesSent = 0;
            int completions = 0;
            var transport = new FilePlaybackState(reader, false,
                samples =>
                {
                    first.Write(samples); second.Write(samples);
                    Interlocked.Add(ref samplesSent, samples.Length);
                },
                () => { first.Clear(); second.Clear(); },
                () => Interlocked.Increment(ref completions));
            using var cancellation = new CancellationTokenSource();
            var pump = Task.Run(() => transport.RunAsync(cancellation.Token));
            try
            {
                await Until(() => transport.Snapshot.Completed && Volatile.Read(ref completions) >= 1, "Single play did not complete.");
                Assert(Volatile.Read(ref completions) == 1, "Single play completed more than once.");
                Assert(first.BufferedSamples > 9000 && first.BufferedSamples == second.BufferedSamples,
                    "Single play lost its stereo resampled tail or fan-out.");
                long endedCount = Interlocked.Read(ref samplesSent);
                await Task.Delay(60);
                Assert(Interlocked.Read(ref samplesSent) == endedCount && !pump.IsCompleted,
                    "Completed file must stay idle and restartable.");

                Assert(transport.Restart(), "Restart after EOF was rejected.");
                await Until(() => Volatile.Read(ref completions) == 2, "Restart after EOF did not replay.");
                Assert(Interlocked.Read(ref samplesSent) >= endedCount * 2 - 100,
                    "Restart did not reset the decoder and resampler.");

                transport.SetLoop(true);
                transport.Restart();
                long beforeLoop = Interlocked.Read(ref samplesSent);
                await Task.Delay(280);
                Assert(transport.Snapshot.Playing && !transport.Snapshot.Completed &&
                    Interlocked.Read(ref samplesSent) > beforeLoop + 18000 && Volatile.Read(ref completions) == 2,
                    "Loop playback did not cross natural EOF without a completion event.");
                transport.Stop();
                long stoppedCount = Interlocked.Read(ref samplesSent);
                await Task.Delay(80);
                Assert(!transport.Snapshot.Playing && !transport.Snapshot.Completed && transport.Snapshot.PositionSeconds == 0,
                    "Explicit stop was confused with natural completion.");
                Assert(first.BufferedSamples == 0 && second.BufferedSamples == 0 && Interlocked.Read(ref samplesSent) == stoppedCount,
                    "Stop left packets in a file branch or published after stop.");
                Assert(independentMic.BufferedSamples == 2, "File stop touched another source queue.");

                await Task.Delay(240);
                transport.Restart();
                await Task.Delay(45);
                long resumed = Interlocked.Read(ref samplesSent) - stoppedCount;
                Assert(resumed > 0 && resumed < 15000, "Restart after idle flooded the queues using an old clock.");
                transport.SetLoop(false);
                await Until(() => transport.Snapshot.Completed && Volatile.Read(ref completions) >= 3, "Disabling live loop did not finish the current pass.");
                Assert(Volatile.Read(ref completions) == 3, "Loop-off completion count was incorrect.");

                transport.Restart(); transport.Stop(); transport.Restart(); transport.Stop();
                stoppedCount = Interlocked.Read(ref samplesSent);
                await Task.Delay(50);
                Assert(!transport.Snapshot.Playing && Interlocked.Read(ref samplesSent) == stoppedCount,
                    "Rapid commands did not preserve the last stop request.");
                transport.BeginDispose();
                Assert(!transport.Restart() && !transport.Stop() && !transport.SetLoop(true),
                    "Disposed transport accepted new commands.");
            }
            finally
            {
                transport.BeginDispose();
                await cancellation.CancelAsync();
                try { await pump; } catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                transport.DisposeWake();
            }
            return ["PASS file single play, restart after EOF, live loop changes, isolated stop, idle timing and disposal command races"];
        }
        finally
        {
            string expectedParent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
            if (Directory.Exists(directory) && string.Equals(Directory.GetParent(Path.GetFullPath(directory))?.FullName.TrimEnd(Path.DirectorySeparatorChar), expectedParent, StringComparison.OrdinalIgnoreCase))
                Directory.Delete(directory, true);
        }
    }

    private static async Task Until(Func<bool> condition, string message)
    {
        for (int attempt = 0; attempt < 150; attempt++)
        {
            if (condition()) return;
            await Task.Delay(10);
        }
        throw new InvalidOperationException(message);
    }
    private static void Assert(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
}
