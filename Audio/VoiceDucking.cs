namespace AudioRouter.Audio;

// Controls one music-send branch only. Time is supplied by the caller so the
// envelope behaves consistently with different meter update rates.
internal sealed class VoiceDucking
{
    private const double HoldMilliseconds = 450;
    // Exponential envelopes cover 99% of the change in these durations.
    private const double AttackMilliseconds = 80, ReleaseMilliseconds = 500;
    private const double Log100 = 4.605170185988092;
    private double? _lastTime;
    private double _holdUntil = double.NegativeInfinity;
    private double _multiplier = 1;

    internal float Update(bool enabled, float micPeak, double nowMilliseconds, double thresholdDb, double remainingPercent)
    {
        if (!enabled) { Reset(); return 1; }

        double now = double.IsFinite(nowMilliseconds) ? nowMilliseconds : _lastTime ?? 0;
        double threshold = double.IsFinite(thresholdDb) ? Math.Clamp(thresholdDb, -60, -15) : -40;
        double remaining = double.IsFinite(remainingPercent) ? Math.Clamp(remainingPercent, 0, 100) / 100 : 1;
        double peak = float.IsFinite(micPeak) ? Math.Max(0, micPeak) : 0;

        if (_lastTime.HasValue && now < _lastTime.Value)
        {
            // A clock reset must not leave an old, unreachable hold deadline.
            _lastTime = now;
            _holdUntil = double.NegativeInfinity;
        }
        if (peak > Math.Pow(10, threshold / 20))
            _holdUntil = now < double.MaxValue - HoldMilliseconds ? now + HoldMilliseconds : double.MaxValue;

        double start = _lastTime ?? now;
        double elapsed = now - start;
        if (!double.IsFinite(elapsed)) elapsed = 60_000;
        elapsed = Math.Clamp(elapsed, 0, 60_000);

        // Split a sparse update at the hold deadline. A long gap must not count
        // the held interval as release time or shorten syllable protection.
        double held = Math.Clamp(_holdUntil - start, 0, elapsed);
        SmoothTowards(remaining, held);
        SmoothTowards(1, elapsed - held);
        _lastTime = now;
        return (float)Math.Clamp(_multiplier, 0, 1);
    }

    private void SmoothTowards(double target, double milliseconds)
    {
        if (milliseconds <= 0) return;
        double duration = target < _multiplier ? AttackMilliseconds : ReleaseMilliseconds;
        _multiplier = target + (_multiplier - target) * Math.Exp(-Log100 * milliseconds / duration);
    }

    internal void Reset()
    {
        _multiplier = 1;
        _lastTime = null;
        _holdUntil = double.NegativeInfinity;
    }
}
