using System;
using System.Diagnostics;
using RavenfieldMemory;
internal static class CounterChecks
{
    public static void Main()
    {
        MemoryCounters.Sample s;
        if (!MemoryCounters.TryRead(out s) || !Environment.Is64BitProcess) throw new Exception("No x64 counters");
        using (var process = Process.GetCurrentProcess()) {
            if (Math.Abs(process.WorkingSet64 - (long)s.Working) > 8388608 ||
                Math.Abs(process.PrivateMemorySize64 - (long)s.Commit) > 8388608 ||
                s.PrivateWorking > s.Working || s.PeakWorking < s.Working ||
                s.PeakCommit < s.Commit || s.Available == 0) throw new Exception("Counter regression");
        }
        Console.WriteLine("PASS x64 memory counters, private working set available: " + (s.PrivateWorking != 0));
    }
}
