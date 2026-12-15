using System;
using RavenfieldMemory;

static class MemoryPauseChecks
{
    const ulong MiB = 1048576;

    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    static void Main()
    {
        var pressure = new LoadPressure(1536, 3072, 1536);
        pressure.ContinueAnyway();
        Check(!pressure.QuitSafely(), "No button action before a pause");
        Check(pressure.Check(true, 100*MiB, 100*MiB, 1, 1) == LoadPressure.Decision.Drain &&
            !pressure.Waiting, "Drain all workers before offering a safe exit");
        Check(pressure.Check(true, 100*MiB, 100*MiB, 1, 0) == LoadPressure.Decision.Pause &&
            pressure.Waiting, "Low memory pauses dispatch");
        pressure.ContinueAnyway();
        Check(!pressure.Waiting && !pressure.Quitting, "Continue dismisses the pause");
        for (int i = 0; i < 3; ++i)
            Check(pressure.Check(true, 100*MiB, 100*MiB, 1, 0) == LoadPressure.Decision.Proceed &&
                !pressure.Waiting, "Continuing must not re-prompt for the same pressure episode");
        Check(pressure.Check(true, 100*MiB, 100*MiB, 1, 1) == LoadPressure.Decision.Drain,
            "Continue retains serialized dispatch");
        Check(pressure.ForQueue().Check(true, 100*MiB, 100*MiB, 1, 0) == LoadPressure.Decision.Pause,
            "New queues never inherit overrides");
        Check(pressure.Check(true, 4096*MiB, 4096*MiB, 1, 0) == LoadPressure.Decision.Proceed,
            "Recovery re-arms protection");
        Check(pressure.Check(true, 1536*MiB, 1536*MiB, long.MaxValue, 0, true) == LoadPressure.Decision.Proceed,
            "Saved records do not consume the theoretical decode budget");
        Check(pressure.Check(true, 1536*MiB, 1536*MiB-1, 1, 0, true) == LoadPressure.Decision.Pause,
            "Cold registration retains the physical RAM floor");
        Check(pressure.Check(true, 1536*MiB-1, 4096*MiB, 1, 0, true) == LoadPressure.Decision.Pause &&
            pressure.Pauses == 2, "Cold registration retains the commit floor");
        Check(pressure.QuitSafely() && !pressure.Waiting && pressure.Quitting && !pressure.QuitSafely(),
            "Safe quit is accepted only once");
        pressure.ContinueAnyway();
        Check(pressure.Check(true, 8192*MiB, 8192*MiB, 1, 0) == LoadPressure.Decision.Pause &&
            pressure.Check(false, 0, 0, 1, 0) == LoadPressure.Decision.Pause,
            "No dispatch between quit request and engine shutdown");
        Console.WriteLine("PASS low-memory pause, temporary continue, automatic re-arm, cold registration and safe quit");
    }
}
