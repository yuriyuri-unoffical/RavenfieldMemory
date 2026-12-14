using System;
using System.Runtime.InteropServices;

namespace RavenfieldMemory
{
    // Windows x64. EX2 appends two counters to EX. Older systems can ignore
    // the trailing fields even if GetProcessMemoryInfo succeeds.
    internal static class MemoryCounters
    {
        [StructLayout(LayoutKind.Sequential)]
        struct ProcessInfo
        {
            internal uint length, faults;
            internal ulong peakWorking, working, peakPaged, paged, peakNonPaged, nonPaged,
                pagefile, peakPagefile, commit, privateWorking, sharedCommit;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Status
        {
            internal uint length, load;
            internal ulong physical, availablePhysical, pagefile, availablePagefile, address, availableAddress, extended;
        }

        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("psapi.dll")] static extern bool GetProcessMemoryInfo(IntPtr process, ref ProcessInfo info, uint length);
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref Status status);

        internal struct Sample
        {
            public ulong Working, PrivateWorking, Commit, Available, CommitHeadroom;
            public ulong PeakWorking, PeakCommit;
        }

        internal static bool TryHeadroom(out ulong commit, out ulong physical)
        {
            var status = new Status { length = 64 };
            bool ok = GlobalMemoryStatusEx(ref status);
            commit = status.availablePagefile;
            physical = status.availablePhysical;
            return ok;
        }

        internal static bool TryRead(out Sample result)
        {
            result = new Sample();
            if (IntPtr.Size != 8 || Environment.OSVersion.Platform != PlatformID.Win32NT) return false;
            var proc = new ProcessInfo();
            proc.length = 96;
            if (!GetProcessMemoryInfo(GetCurrentProcess(), ref proc, proc.length))
            {
                proc = new ProcessInfo();
                proc.length = 80;
                if (!GetProcessMemoryInfo(GetCurrentProcess(), ref proc, proc.length)) return false;
            }
            result.Working = proc.working;
            result.PrivateWorking = proc.privateWorking <= proc.working ? proc.privateWorking : 0;
            result.Commit = proc.commit;
            result.PeakWorking = proc.peakWorking;
            result.PeakCommit = proc.peakPagefile;
            var system = new Status { length = 64 };
            if (GlobalMemoryStatusEx(ref system))
            {
                result.Available = system.availablePhysical;
                result.CommitHeadroom = system.availablePagefile;
            }
            return result.Working != 0 && result.Commit != 0;
        }
    }
}
