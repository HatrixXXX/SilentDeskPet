using System;
using System.Collections.Generic;

namespace SilentDeskPet.Core
{
    public sealed class InputRateLimiter
    {
        private readonly double minimumInterval;
        private readonly double window;
        private readonly Queue<double> accepted = new Queue<double>();
        private double lastPulse = double.NegativeInfinity;
        private double lastObserved = double.NegativeInfinity;

        public InputRateLimiter(double minimumIntervalSeconds = 0.08, double windowSeconds = 1)
        {
            if (double.IsNaN(minimumIntervalSeconds) || double.IsInfinity(minimumIntervalSeconds) || minimumIntervalSeconds < 0)
                throw new ArgumentOutOfRangeException(nameof(minimumIntervalSeconds));
            if (double.IsNaN(windowSeconds) || double.IsInfinity(windowSeconds) || windowSeconds <= 0)
                throw new ArgumentOutOfRangeException(nameof(windowSeconds));
            minimumInterval = minimumIntervalSeconds;
            window = windowSeconds;
        }

        public int Count { get { return accepted.Count; } }
        public double RatePerSecond { get { return Count / window; } }

        public bool TryPulse(double now)
        {
            if (double.IsNaN(now) || double.IsInfinity(now)) return false;
            if (now < lastObserved) { accepted.Clear(); lastPulse = double.NegativeInfinity; }
            lastObserved = now;
            while (accepted.Count > 0 && accepted.Peek() <= now - window) accepted.Dequeue();
            if (now - lastPulse + 1e-9 < minimumInterval) return false;
            accepted.Enqueue(now);
            lastPulse = now;
            return true;
        }
    }
}
