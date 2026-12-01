using System.Diagnostics;
using NAudio.Wave;

namespace AudioRouter.Audio;

public sealed record FilePlaybackSnapshot(bool Playing, bool Completed, double PositionSeconds, double DurationSeconds);

internal delegate void FileSamplePublisher(ReadOnlySpan<float> samples);

// UI commands never seek or read the decoder. The pump owns the decoder and resampler;
// only a snapshot and a last-command-wins mailbox cross the thread boundary.
internal sealed class FilePlaybackState(
    AudioFileReader reader, bool loop, FileSamplePublisher publish, Action clearQueues, Action completed)
{
    private enum Command { None, Restart, Stop }
    private readonly object _gate = new();
    private readonly SemaphoreSlim _wake = new(0, 1);
    private Command _pending = Command.Restart;
    private bool _loop = loop, _disposed;
    private readonly double _duration = reader.TotalTime.TotalSeconds;
    private FilePlaybackSnapshot _snapshot = new(true, false, 0, reader.TotalTime.TotalSeconds);

    internal FilePlaybackSnapshot Snapshot => Volatile.Read(ref _snapshot);

    internal bool SetLoop(bool enabled)
    {
        lock (_gate)
        {
            if (_disposed) return false;
            _loop = enabled;
            return true;
        }
    }

    internal bool Restart() => Request(Command.Restart);
    internal bool Stop() => Request(Command.Stop);

    private bool Request(Command command)
    {
        lock (_gate)
        {
            if (_disposed) return false;
            _pending = command;
            clearQueues();
            Volatile.Write(ref _snapshot, new(command == Command.Restart, false, 0, _duration));
            if (_wake.CurrentCount == 0) _wake.Release();
            return true;
        }
    }

    internal void BeginDispose()
    {
        lock (_gate)
        {
            _disposed = true;
            clearQueues();
            Volatile.Write(ref _snapshot, new(false, false, 0, _duration));
        }
    }

    // Called only after RunAsync has stopped, so no pending wait can use this semaphore.
    internal void DisposeWake() => _wake.Dispose();

    internal async Task RunAsync(CancellationToken cancellation)
    {
        var samples = new float[960];
        var provider = AudioEngine.ToStereo48K(reader);
        var clock = Stopwatch.StartNew();
        long framesSent = 0, positionFrames = 0;
        bool playing = false;
        while (!cancellation.IsCancellationRequested)
        {
            Command command;
            lock (_gate)
            {
                if (_disposed) return;
                command = _pending;
                _pending = Command.None;
                if (command != Command.None) _wake.Wait(0);
            }
            if (command is Command.Restart or Command.Stop)
            {
                reader.Position = 0;
                provider = AudioEngine.ToStereo48K(reader);
                positionFrames = framesSent = 0;
                clock.Restart();
                playing = command == Command.Restart;
            }
            if (!playing)
            {
                await _wake.WaitAsync(cancellation).ConfigureAwait(false);
                continue;
            }

            int count = provider.Read(samples);
            if (count == 0)
            {
                bool shouldLoop;
                lock (_gate)
                {
                    if (_disposed) return;
                    if (_pending != Command.None) continue;
                    shouldLoop = _loop && reader.Length > 0;
                }
                if (shouldLoop)
                {
                    reader.Position = 0;
                    provider = AudioEngine.ToStereo48K(reader);
                    positionFrames = 0;
                    count = provider.Read(samples);
                }
                if (count == 0)
                {
                    lock (_gate)
                    {
                        if (_disposed) return;
                        if (_pending != Command.None) continue;
                        playing = false;
                        // Do not clear queues at natural EOF: renderers still own the final packets.
                        Volatile.Write(ref _snapshot, new(false, true, _duration, _duration));
                    }
                    completed();
                    continue;
                }
            }

            lock (_gate)
            {
                if (_disposed) return;
                // A stop/restart which arrived while decoding supersedes this old packet.
                if (_pending != Command.None) continue;
                publish(samples.AsSpan(0, count));
                framesSent += count / 2;
                positionFrames += count / 2;
                Volatile.Write(ref _snapshot, new(true, false, Math.Min(_duration, positionFrames / 48_000d), _duration));
            }
            var delay = framesSent * 1000d / 48_000 - clock.Elapsed.TotalMilliseconds;
            if (delay > 0)
                await _wake.WaitAsync(TimeSpan.FromMilliseconds(delay), cancellation).ConfigureAwait(false);
            if (delay < -200) { clock.Restart(); framesSent = 0; }
        }
    }
}
