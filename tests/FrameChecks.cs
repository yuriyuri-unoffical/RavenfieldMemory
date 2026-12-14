using System;
using RavenfieldMemory;

internal static class FrameChecks
{
    static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Frame timing test failed");
    }
    static void Main()
    {
        var frames = new FrameWindow();
        frames.Add(0);
        frames.Add(Double.NaN);
        frames.Add(Double.PositiveInfinity);
        frames.Add(-2);
        Check(frames.Count == 0 && frames.Quantile(90) < 0);
        for (int n=0; n<95; n++) frames.Add(10.01);
        for (int n=0; n<3; n++) frames.Add(40);
        frames.Add(100);
        frames.Add(1200);
        Check(frames.Count == 100 && frames.Slow == 5 && frames.Long == 2);
        Check(frames.Quantile(95)==10.25 && frames.Quantile(99)==100);
        Check(Double.IsPositiveInfinity(frames.Quantile(100)) && frames.Worst == 1200);
        frames.Reset();
        Check(frames.Count == 0 && frames.Total == 0 && frames.Long == 0 && frames.Worst == 0);
        frames.Add(1010.5);
        Check(frames.ToString().Contains("p95Ms=>1000"));
        Console.WriteLine("Frame intervals, percentiles, missing frames, long stalls and reset passed.");
    }
}
