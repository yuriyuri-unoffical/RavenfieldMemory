using System;

namespace RavenfieldMemory
{
    internal sealed class LoadPressure
    {
        internal const long MiB = 1048576;
        internal const long Exclusive = 100 * MiB;
        internal enum Decision { Proceed, Drain, Collect, Pause }
        readonly ulong hard, soft, free;
        bool attempted;
        public bool Waiting { get; private set; }
        public ulong AvailableMiB { get; private set; }
        public ulong CommitMiB { get; private set; }
        public ulong RequiredMiB { get; private set; }
        public ulong RequiredPhysicalMiB { get { return free / MiB; } }
        public int Pauses { get; private set; }
        public int Collections { get; private set; }
        public int Drains { get; private set; }

        internal LoadPressure(int reserveMiB, int warningMiB, int physicalMiB)
        {
            if (reserveMiB < 1 || warningMiB < reserveMiB || physicalMiB < 1)
                throw new ArgumentOutOfRangeException();
            hard = (ulong)reserveMiB * MiB;
            soft = (ulong)warningMiB * MiB;
            free = (ulong)physicalMiB * MiB;
        }

        // No speculative dequeue. A blocked head always stays owned by the game.
        // Account for the next decode even when all current workers are idle.
        internal Decision Check(bool available, ulong commit, ulong physical, long next, int busy)
        {
            if (!available)
            {
                // Missing system counters cannot justify a permanent stall.
                Waiting = false;
                return busy == 0 ? Decision.Proceed : Decision.Drain;
            }
            CommitMiB = commit / MiB;
            AvailableMiB = physical / MiB;
            ulong cost = (ulong)(next > 0 ? next : Exclusive);
            RequiredMiB = (hard + cost + MiB - 1) / MiB;
            if (commit >= soft + cost && physical >= free + (ulong)Exclusive)
            {
                attempted = Waiting = false;
                return Decision.Proceed;
            }
            if (busy != 0) { Drains++; return Decision.Drain; }
            if (!attempted)
            {
                attempted = true;
                Collections++;
                return Decision.Collect;
            }
            if (commit < hard + cost || physical < free)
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
