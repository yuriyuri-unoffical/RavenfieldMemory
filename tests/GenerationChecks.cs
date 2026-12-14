using System;
using RavenfieldMemory;

internal static class GenerationChecks
{
    static void Check(bool ok)
    {
        if (!ok) throw new InvalidOperationException("Generation check failed");
    }

    static void Main()
    {
        var ids = new GenerationIndex(3);
        Check(!ids.Observe(1, 0));
        ids.End();
        Check(!ids.Observe(1, 1) && !ids.Observe(-2, 1));
        ids.End();
        Check(!ids.Observe(1, 2) && ids.Observe(-2, 2) && !ids.Observe(3, 2));
        Check(ids.IsPrior(-2, 2) && !ids.IsPrior(3, 2) && !ids.IsPrior(1, 2));
        bool stopped = false;
        try { ids.Observe(4, 2); } catch (InvalidOperationException) { stopped = true; }
        Check(stopped);
        ids.End();
        Check(!ids.Observe(1, 2) && !ids.Observe(3, 2));
        ids.End();
        Check(!ids.Observe(1, 3) && !ids.Observe(-2, 3) && ids.Observe(3, 3));
        var gate = new CollectionGate();
        Check(!gate.TryStart(1, true, true, false));
        Check(!gate.TryStart(2, false, true, false));
        Check(!gate.TryStart(2, true, true, false));
        Check(!gate.TryStart(3, true, false, false));
        Check(!gate.TryStart(4, true, true, true));
        Check(gate.TryStart(5, true, true, false));
        Check(!gate.TryStart(5, true, true, false));
        Check(!gate.TryStart(4, true, true, false));
        Console.WriteLine("Generation baseline, disappearing/reused IDs, capacity, once-only and unsafe collection guards passed.");
    }
}
