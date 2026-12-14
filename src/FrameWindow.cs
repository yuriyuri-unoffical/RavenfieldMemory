using System;
using System.Globalization;

namespace RavenfieldMemory
{
    // Fixed storage for the whole session. Buckets report the upper bound
    // in quarter milliseconds. Overflow is identified, not silently clipped.
    internal sealed class FrameWindow
    {
        readonly int[] bins = new int[4001];
        internal int Count { get; private set; }
        internal int Slow { get; private set; }
        internal int Long { get; private set; }
        internal double Worst { get; private set; }
        internal double Total { get; private set; }

        internal void Reset()
        {
            Array.Clear(bins, 0, bins.Length);
            Count = Slow = Long = 0;
            Total = Worst = 0;
        }

        internal void Add(double ms)
        {
            if (ms <= 0 || Double.IsInfinity(ms) || Double.IsNaN(ms)) return;
            Count++;
            if (ms >= 1000.0 / 30.0) Slow++;
            if (ms >= 100) Long++;
            Total += ms;
            Worst = Math.Max(Worst, ms);
            if (ms <= 1000) bins[(int)Math.Ceiling(ms*4)]++;
        }

        internal double Quantile(int percent)
        {
            if (Count == 0 || percent < 1 || percent > 100) return -1;
            long rank = ((long)percent * Count + 99) / 100;
            for (int i=0; i<bins.Length; i++)
            {
                rank -= bins[i];
                if (rank <= 0) return i * 0.25;
            }
            return Double.PositiveInfinity;
        }

        string Bound(int percent)
        {
            double ms = Quantile(percent);
            if (ms < 0) return "na";
            if (Double.IsInfinity(ms)) return ">1000";
            return ms.ToString("F2", CultureInfo.InvariantCulture);
        }

        public override string ToString()
        {
            return " frames=" + Count + " seconds=" + (Total / 1000).ToString("F2", CultureInfo.InvariantCulture) +
                " p50Ms=" + Bound(50) + " p95Ms=" + Bound(95) + " p99Ms=" + Bound(99) +
                " slow33=" + Slow + " slow100=" + Long + " worstMs=" + Worst.ToString("F2", CultureInfo.InvariantCulture);
        }
    }
}
