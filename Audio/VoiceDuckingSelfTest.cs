namespace AudioRouter.Audio;

internal static class VoiceDuckingSelfTest
{
    internal static IReadOnlyList<string> Run()
    {
        var duck = new VoiceDucking();
        Assert(duck.Update(true, 0, 0, -40, 35) == 1, "Silence attenuated music.");
        Assert(duck.Update(true, .001f, 250, -40, 35) == 1, "Below-threshold noise attenuated music.");

        duck.Reset();
        duck.Update(true, .1f, 0, -40, 35);
        float halfway = duck.Update(true, .1f, 40, -40, 35);
        float attacked = duck.Update(true, .1f, 80, -40, 35);
        Assert(halfway > .35f && halfway < .5f && attacked > .35f && attacked < .36f,
            "Attack envelope did not approach the selected remaining volume in 80 ms.");
        float held = duck.Update(true, 0, 400, -40, 35);
        Assert(held >= .349f && held < .36f, "Hold released between speech syllables.");
        float atDeadline = duck.Update(true, 0, 530, -40, 35);
        Assert(atDeadline < .36f, "Hold ended before 450 ms after the last voice peak.");
        float released = duck.Update(true, 0, 1030, -40, 35);
        Assert(released > .99f && released <= 1, "Release did not recover over 500 ms.");

        var sparse = new VoiceDucking();
        sparse.Update(true, .1f, 0, -40, 35);
        sparse.Update(true, .1f, 80, -40, 35);
        float sparseRelease = sparse.Update(true, 0, 1030, -40, 35);
        Assert(Near(sparseRelease, released), "Sparse updates counted held time as release time.");
        var frequent = new VoiceDucking();
        frequent.Update(true, .1f, 0, -40, 35);
        float frequentAttack = 1;
        for (int time = 10; time <= 80; time += 10) frequentAttack = frequent.Update(true, .1f, time, -40, 35);
        Assert(Near(frequentAttack, attacked), "Envelope depends on update frame count.");

        Assert(duck.Update(false, .8f, 1040, -40, 0) == 1, "Disabling ducking was not immediate.");
        Assert(duck.Update(true, 0, 1050, -40, 0) == 1, "Disabled hold leaked into the next enable.");
        duck.Update(true, .8f, 1060, -40, 0);
        duck.Reset();
        Assert(duck.Update(true, 0, 1070, -40, 0) == 1, "Reset retained an attenuation envelope.");

        var zero = new VoiceDucking();
        zero.Update(true, 1, 0, -40, 0);
        Assert(zero.Update(true, 1, 80, -40, 0) <= .011f, "Zero-percent remaining volume was ignored.");
        var full = new VoiceDucking();
        full.Update(true, 1, 0, -40, 100);
        Assert(full.Update(true, 1, 80, -40, 100) == 1, "100-percent remaining volume attenuated music.");

        var invalid = new VoiceDucking();
        foreach (var sample in new (float Peak, double Time, double Threshold, double Remaining)[] {
            (float.NaN, double.NaN, double.NaN, double.NaN),
            (float.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.PositiveInfinity),
            (-1f, -100d, 1000d, -1000d),
            (1f, 0d, -1000d, 1000d),
            (0f, double.MaxValue, -40d, 35d),
            (0f, double.MinValue, -40d, 35d)
        })
        {
            float value = invalid.Update(true, sample.Peak, sample.Time, sample.Threshold, sample.Remaining);
            Assert(float.IsFinite(value) && value is >= 0 and <= 1, "Invalid input escaped as a non-finite gain.");
        }
        return ["PASS speech threshold, elapsed-time attack/hold/release, sparse updates, immediate disable/reset and invalid input bounds"];
    }

    private static bool Near(float left, float right) => Math.Abs(left - right) < .00001f;
    private static void Assert(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
}
