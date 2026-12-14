using System;
using RavenfieldMemory;

internal static class UpdateRetryChecks
{
    const int Source = -17;
    const ulong Fault = 0x100000001UL;

    static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("Update retry failed: " + name);
    }

    static UpdateRetry Failing()
    {
        var state = new UpdateRetry();
        for (int i = 1; i <= 8; i++)
        {
            float now = 1f + i / 32f;
            Check(!state.Skip(now, Source), "first eight calls pass");
            state.Record(now, Source, Fault);
            Check(state.Skip(now, Source) == (i == 8), "threshold");
        }
        return state;
    }

    static void Main()
    {
        var state = Failing();
        var other = new UpdateRetry();
        Check(!other.Skip(1.25f, Source), "independent instances");
        Check(state.Skip(1.499f, Source), "inside cooldown");
        Check(!state.Skip(1.5f, Source), "exact probe boundary");
        state.Record(1.5f, Source, Fault);
        Check(state.Skip(1.625f, Source) && !state.Skip(1.75f, Source), "repeat failure renews cooldown");
        state.Record(1.75f, Source, 0);
        Check(!state.Skip(1.75f, Source), "successful probe");
        for (int i = 0; i < 7; i++) state.Record(1.75f, Source, Fault);
        Check(!state.Skip(1.75f, Source), "success clears streak");

        state = Failing();
        state.Record(1.5f, Source, 1UL);
        for (int i = 0; i < 6; i++) state.Record(1.5f, Source, 1UL);
        Check(!state.Skip(1.5f, Source), "change in high bits resets fault");
        state.Record(1.5f, Source, 1UL);
        Check(state.Skip(1.5f, Source), "new fault starts at one");
        Check(!state.Skip(1.5f, 0) && !state.Skip(1.5f, Source), "source changes on skip");
        state = Failing();
        state.Record(1.25f, 12, Fault);
        Check(!state.Skip(1.25f, 12), "source changes on record");

        state = Failing();
        Check(state.Skip(1.4375f, Source) && !state.Skip(1.375f, Source), "clock reversed during cooldown");
        state = Failing();
        state.Record(1.125f, Source, Fault);
        Check(!state.Skip(1.125f, Source), "clock reversed on record");
        state = Failing();
        state.Record(2.25f, Source, Fault);
        Check(!state.Skip(2.25f, Source), "long pause before probe");
        for (int i = 0; i < 6; i++) state.Record(2.25f, Source, Fault);
        Check(!state.Skip(3.5f, Source), "long pause during partial streak");
        state.Record(3.5f, Source, Fault);
        Check(!state.Skip(3.5f, Source), "partial streak discarded");

        foreach (float invalid in new[] { float.NaN, float.NegativeInfinity, float.PositiveInfinity, -1f })
        {
            state = Failing();
            Check(!state.Skip(invalid, Source) && !state.Skip(1.25f, Source), "invalid time fails open");
            state = Failing();
            state.Record(invalid, Source, Fault);
            Check(!state.Skip(1.25f, Source), "invalid record discarded");
        }
        Console.WriteLine("Update retry passed. Threshold, independent instances, probes, recovery, source, fault and clock changes.");
    }
}
