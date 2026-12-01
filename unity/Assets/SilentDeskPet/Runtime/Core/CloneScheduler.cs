using System;
using System.Collections.Generic;

namespace SilentDeskPet.Core
{
    public enum CloneCommandKind { Spawn, Retire }
    public readonly struct CloneCommand
    {
        public CloneCommandKind Kind { get; }
        public int Id { get; }
        public CloneCommand(CloneCommandKind kind, int id) { Kind = kind; Id = id; }
    }

    public sealed class CloneScheduler
    {
        private readonly AppSettings settings;
        private readonly SortedSet<int> ids = new SortedSet<int> { 0 };
        private int nextId = 1;
        private bool wasSuspended;
        private double wakeEpoch = double.NaN, lastSpawn = double.NaN;
        private double retirementStarted = double.NaN, lastRetire = double.NaN;
        private double lastNow = double.NaN, observedInput = double.NaN;

        public CloneScheduler(AppSettings settings)
        { this.settings = SettingsValidation.Normalize(settings ?? throw new ArgumentNullException(nameof(settings))); }

        public int Count => ids.Count;
        public bool IsIdleMode { get; private set; }
        public bool IsRetiring { get; private set; }
        // The host also checks its visible actor count while a final actor fades out.
        public bool SuppressReactions => IsIdleMode || IsRetiring || Count > 1;

        public IReadOnlyList<CloneCommand> Tick(double nowSeconds, double idleSeconds, bool suspended, ISet<int> busyIds)
        {
            var commands = new List<CloneCommand>();
            if (!Finite(nowSeconds)) return commands;
            settings.CloneLimit = Math.Max(1, Math.Min(6, settings.CloneLimit));
            if (Finite(lastNow) && nowSeconds < lastNow) ResetTiming(nowSeconds);
            lastNow = nowSeconds;
            if (suspended) { wasSuspended = true; IsIdleMode = false; return commands; }
            if (wasSuspended) { ResetTiming(nowSeconds); wasSuspended = false; }

            double idle = Finite(idleSeconds) ? Math.Max(0, idleSeconds) : 0;
            if (Finite(wakeEpoch)) idle = Math.Min(idle, Math.Max(0, nowSeconds - wakeEpoch));
            double input = nowSeconds - idle;
            // Windows' input clock is quantized more coarsely than the render stopwatch.
            // Normal activity also resets idle below 300s; this catches input during long stalls.
            bool newInput = Finite(observedInput) && input > observedInput + .1;
            observedInput = Math.Max(Finite(observedInput) ? observedInput : input, input);

            if ((IsIdleMode && (newInput || idle < SettingsValidation.IdleDelaySeconds)) || Count > settings.CloneLimit)
                BeginRetirement(nowSeconds);
            if (settings.CloneLimit == 1) IsIdleMode = false;

            if (IsRetiring)
            {
                if (Count <= 1) { IsRetiring = false; retirementStarted = lastRetire = double.NaN; }
                else
                {
                    double due = Finite(lastRetire) ? lastRetire + SettingsValidation.RetireIntervalSeconds
                        : retirementStarted + SettingsValidation.RetireDelaySeconds;
                    if (nowSeconds + .0000001 >= due)
                    {
                        int id = RetirableId(busyIds);
                        ids.Remove(id); commands.Add(new CloneCommand(CloneCommandKind.Retire, id));
                        lastRetire = nowSeconds;
                        if (Count == 1) { IsRetiring = false; retirementStarted = lastRetire = double.NaN; }
                    }
                    // Never refill clones during a retirement cycle, even after a long frame.
                    return commands;
                }
            }

            if (settings.CloneLimit <= 1 || idle < SettingsValidation.IdleDelaySeconds)
            { IsIdleMode = false; lastSpawn = double.NaN; return commands; }

            IsIdleMode = true;
            double enteredAt = nowSeconds - (idle - SettingsValidation.IdleDelaySeconds);
            double spawnAt = Finite(lastSpawn) ? lastSpawn + SettingsValidation.CloneIntervalSeconds
                : enteredAt + SettingsValidation.CloneIntervalSeconds;
            if (Count < settings.CloneLimit && nowSeconds + .0000001 >= spawnAt)
            {
                int id = nextId++;
                ids.Add(id); commands.Add(new CloneCommand(CloneCommandKind.Spawn, id));
                lastSpawn = nowSeconds;
            }
            return commands;
        }

        public IReadOnlyList<CloneCommand> RecallAll()
        {
            var commands = new List<CloneCommand>();
            foreach (int id in ids) if (id != 0) commands.Add(new CloneCommand(CloneCommandKind.Retire, id));
            ids.Clear(); ids.Add(0);
            ResetTiming(Finite(lastNow) ? lastNow : 0);
            return commands;
        }

        public bool Remove(int id) { return id != 0 && ids.Remove(id); }

        private void BeginRetirement(double now)
        {
            IsIdleMode = false; lastSpawn = double.NaN;
            if (!IsRetiring && Count > 1)
            { IsRetiring = true; retirementStarted = now; lastRetire = double.NaN; }
        }

        private int RetirableId(ISet<int> busyIds)
        {
            int available = 0, any = 0;
            foreach (int id in ids)
                if (id != 0) { any = id; if (busyIds == null || !busyIds.Contains(id)) available = id; }
            // Busy actors are preferred last, but the host must cancel their gesture safely.
            return available != 0 ? available : any;
        }

        private void ResetTiming(double now)
        {
            wakeEpoch = now; observedInput = now;
            lastSpawn = retirementStarted = lastRetire = double.NaN;
            IsIdleMode = false; IsRetiring = Count > 1;
            if (IsRetiring) retirementStarted = now;
        }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
