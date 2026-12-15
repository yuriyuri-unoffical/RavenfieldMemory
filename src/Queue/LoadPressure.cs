using System;

namespace RavenfieldMemory
{
    internal sealed class LoadPressure
    {
        internal const long MiB = 1048576;
        internal const long Exclusive = 100 * MiB;
        internal enum Decision { Proceed, Drain, Pause }
        readonly ulong hard, soft, free;
        bool overridePause;
        public bool Waiting { get; private set; }
        internal bool Quitting { get; private set; }
        public ulong AvailableMiB { get; private set; }
        public ulong CommitMiB { get; private set; }
        public ulong RequiredMiB { get; private set; }
        public ulong RequiredPhysicalMiB { get { return free / MiB; } }
        public int Pauses { get; private set; }
        public int Drains { get; private set; }

        internal LoadPressure(int reserveMiB, int warningMiB, int physicalMiB)
        {
            if (reserveMiB < 1 || warningMiB < reserveMiB || physicalMiB < 1)
                throw new ArgumentOutOfRangeException();
            hard = (ulong)reserveMiB * MiB;
            soft = (ulong)warningMiB * MiB;
            free = (ulong)physicalMiB * MiB;
        }

        internal LoadPressure ForQueue()
        {
            return new LoadPressure((int)(hard / MiB), (int)(soft / MiB), (int)(free / MiB));
        }

        // Keep the override local to this pressure episode. Re-arm only after
        // reaching the soft thresholds, so the next frame cannot reopen the UI.
        internal void ContinueAnyway()
        {
            if (!Waiting) return;
            Waiting = false;
            overridePause = true;
        }

        internal bool QuitSafely()
        {
            if (!Waiting) return false;
            Waiting = false;
            Quitting = true;
            return true;
        }

        // No speculative dequeue. A blocked head always stays owned by the game.
        // Account for the next decode even when all current workers are idle.
        internal Decision Check(bool available, ulong commit, ulong physical, long next, int busy, bool cold = false)
        {
            if (Quitting) return Decision.Pause;
            if (!available)
            {
                // Missing system counters cannot justify a permanent stall.
                Waiting = false;
                return busy == 0 ? Decision.Proceed : Decision.Drain;
            }
            CommitMiB = commit / MiB;
            AvailableMiB = physical / MiB;
            // A catalog hit registers metadata without decoding the full RFC.
            // Keep both hard reserves in place even on a cold registration.
            ulong cost = cold ? 0UL : (ulong)(next > 0 ? next : Exclusive);
            RequiredMiB = (hard + cost + MiB - 1) / MiB;
            if (commit >= soft + cost && physical >= free + (ulong)Exclusive)
            {
                overridePause = Waiting = false;
                return Decision.Proceed;
            }
            if (busy != 0) { Drains++; return Decision.Drain; }
            if (!overridePause && (commit < hard + cost || physical < free))
            {
                if (!Waiting) Pauses++;
                Waiting = true;
                return Decision.Pause;
            }
            Waiting = false;
            return Decision.Proceed;
        }
    }
}
