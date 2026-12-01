using System;

namespace SilentDeskPet.Platform
{
    // GetLastInputInfo exposes only the low 32 tick bits. Keep the reconstructed
    // 64-bit instant while the input stamp is unchanged, including across wraps.
    internal sealed class IdleTimeTracker
    {
        private bool hasStamp;
        private uint lastStamp;
        private ulong inputAt;

        internal double Update(uint inputStamp, ulong now)
        {
            if (!hasStamp || inputStamp != lastStamp)
            {
                uint elapsed = unchecked((uint)now - inputStamp);
                ulong candidate = elapsed <= int.MaxValue && elapsed <= now ? now - elapsed : now;
                // Injected input can supply non-monotonic stamps. Never move our
                // observed last input backwards and manufacture additional idle.
                inputAt = hasStamp ? Math.Max(inputAt, candidate) : candidate;
                lastStamp = inputStamp;
                hasStamp = true;
            }
            return (now - Math.Min(now, inputAt)) / 1000.0;
        }
    }
}
