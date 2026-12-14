namespace RavenfieldMemory
{
    // One instance per script. No script, exception, message or Unity references.
    internal sealed class UpdateRetry
    {
        const int Threshold = 8;
        const float Cooldown = 0.25f;
        const float MaxGap = 1f;

        int source, failures;
        ulong lastFault;
        float lastFailure, lastSeen;

        bool Observe(float now, int sourceId)
        {
            if (now < 0f || float.IsNaN(now) || float.IsInfinity(now))
            {
                failures = 0;
                return false;
            }
            // A pause or a disabled script must not inherit an old streak.
            // Checking the clock on skipped frames must not extend the cooldown.
            if (source != sourceId || now < lastSeen || now - lastFailure >= MaxGap)
                failures = 0;
            source = sourceId;
            lastSeen = now;
            return true;
        }

        internal bool Skip(float now, int sourceId)
        {
            return Observe(now, sourceId) && failures == Threshold && now - lastFailure < Cooldown;
        }

        internal void Record(float now, int sourceId, ulong fault)
        {
            if (!Observe(now, sourceId) || fault == 0)
            {
                failures = 0;
                return;
            }
            if (fault != lastFault) failures = 0;
            if (failures < Threshold) failures++;
            lastFault = fault;
            lastFailure = now;
        }
    }
}
