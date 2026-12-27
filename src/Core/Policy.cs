using System;

namespace MinecraftGuardian
{
    public sealed class Policy
    {
        public const int ReservationMs = 5000;
        public const long VerificationLifetime = 30 * 60 * 1000;
        private const long DayTicks = TimeSpan.TicksPerDay;
        private readonly IMonotonicClock clock;
        private readonly Action<Ledger> save;
        private long last;
        private long sampleAt;
        private DateTimeOffset? sample;
        private bool charging;
        private bool metered;
        private long sessionStarted;
        private int previousCount;
        public Ledger State { get; }
        public Settings Settings { get; set; }
        public bool Recovery { get; private set; }
        public bool Running => previousCount != 0;
        public long SessionMs => Running ? Math.Max(0, clock.Milliseconds - sessionStarted) : 0;
        public long PlayedMs => State.PlayedMs;
        public int Period(DateTimeOffset utc) => (int)((utc.ToOffset(Offset).DateTime
            .AddMinutes(-Settings.ResetMinute).Ticks) / DayTicks);
        public TimeSpan Offset => TimeSpan.FromMinutes(Settings.OffsetMinutes);
        public DateTimeOffset? TrustedNow
        {
            get
            {
                var age = clock.Milliseconds - sampleAt;
                return sample.HasValue && age >= 0 && age <= VerificationLifetime
                    ? sample.Value.AddMilliseconds(age) : (DateTimeOffset?)null;
            }
        }
        public DateTimeOffset? NextReset
        {
            get
            {
                var utc = TrustedNow;
                if (!utc.HasValue) return null;
                var local = utc.Value.ToOffset(Offset);
                var reset = local.Date.AddMinutes(Settings.ResetMinute);
                if (local.DateTime >= reset) reset = reset.AddDays(1);
                return new DateTimeOffset(reset, Offset);
            }
        }

        public void InvalidateSample() => sample = null;

        public Policy(IMonotonicClock clock, Settings settings, Ledger state, Action<Ledger> save)
        {
            this.clock = clock;
            this.save = save;
            Settings = settings;
            State = state ?? new Ledger();
            Recovery = state == null;
            last = clock.Milliseconds;
            if (State.ReservedMs > 0)
            {
                State.UsedMs += State.ReservedMs;
                State.PlayedMs += State.ReservedMs;
                State.ReservedMs = 0;
                Commit();
            }
        }

        public long LimitMs
        {
            get
            {
                var weekday = State.Period == 0 ? DayOfWeek.Monday :
                    new DateTime(State.Period * DayTicks).DayOfWeek;
                int baseSeconds = 0;
                if (!State.BonusOnly)
                    baseSeconds = weekday == DayOfWeek.Saturday || weekday == DayOfWeek.Sunday
                        ? Settings.WeekendSeconds : Settings.WeekdaySeconds;
                return Math.Max(0, baseSeconds + State.AdjustmentSeconds) * 1000L;
            }
        }

        public long RemainingMs => !Recovery && State.Established ? Math.Max(0, LimitMs - State.UsedMs) : 0;
        public int ActiveOverride => State.OverrideBoot == clock.Boot &&
            clock.Milliseconds < State.OverrideUntilMs ? State.Override : 0;

        public string BlockReason
        {
            get
            {
                if (Recovery) return "Playtime recovery required";
                if (!Settings.Enabled) return null;
                if (State.ManualBlock) return "Blocked by administrator";
                if (ActiveOverride < 0) return "Temporarily blocked";
                if (ActiveOverride > 0) return null;
                if (!State.Established) return "Waiting for a verified allowance";
                if (Settings.Schedule)
                {
                    var utc = TrustedNow;
                    if (!utc.HasValue) return "Playing hours require verified time";
                    var minute = utc.Value.ToOffset(Offset).TimeOfDay.TotalMinutes;
                    bool allowed = Settings.PlayStart < Settings.PlayEnd
                        ? minute >= Settings.PlayStart && minute < Settings.PlayEnd
                        : minute >= Settings.PlayStart || minute < Settings.PlayEnd;
                    if (!allowed) return "Outside permitted playing hours";
                }
                return RemainingMs == 0 && !State.Unlocked ? "Daily playtime limit reached" : null;
            }
        }

        public void Tick(int count)
        {
            long now = clock.Milliseconds;
            long elapsed = Math.Max(0, now - last);
            last = now;
            if (charging)
            {
                State.PlayedMs += elapsed;
                if (metered)
                {
                    long charged = Math.Min(elapsed, RemainingMs);
                    State.UsedMs += charged;
                    State.ReservedMs = Math.Max(0, State.ReservedMs - charged);
                    if (charged > 0 && RemainingMs == 0) Commit();
                }
            }
            if (previousCount == 0 && count > 0) sessionStarted = now;
            previousCount = count;
            RefreshCharging();
        }

        public void Persist()
        {
            if (!Recovery) Commit();
        }

        public void FailClosed()
        {
            Recovery = true;
            charging = false;
        }

        public void Flush()
        {
            Tick(0);
            if (!Recovery) Commit();
        }

        private void RefreshCharging()
        {
            charging = Running && Settings.Enabled && BlockReason == null;
            if (Recovery) return;
            metered = charging && ActiveOverride == 0 && RemainingMs > 0;
            long wanted = metered ? Math.Min(RemainingMs, ReservationMs) : 0;
            if ((wanted == 0 && State.ReservedMs != 0) ||
                (wanted > 0 && State.ReservedMs < Math.Min(ReservationMs / 2, wanted)))
            {
                State.ReservedMs = wanted;
                Commit();
            }
        }

        private void Commit()
        {
            try { save(State); }
            catch
            {
                Recovery = true;
                charging = false;
                throw;
            }
        }

        public bool Verify(DateTimeOffset utc)
        {
            utc = utc.ToUniversalTime();
            if (utc.Year < 2024 || utc.Year > 2100) return false;
            var age = clock.Milliseconds - sampleAt;
            if (sample.HasValue && age >= 0 &&
                Math.Abs((utc - sample.Value.AddMilliseconds(age)).TotalSeconds) > 120) return false;
            if (State.LastVerifiedUtc > utc.UtcTicks + TimeSpan.TicksPerMinute) return false;
            int period = Period(utc);
            if (period < State.Period) return false;
            sample = utc;
            sampleAt = clock.Milliseconds;
            if (Recovery) return true;

            State.LastVerifiedUtc = Math.Max(State.LastVerifiedUtc, utc.UtcTicks);
            if (period > State.Period)
            {
                if (State.Period != 0 || !State.Established) State.UsedMs = 0;
                if (State.Period != 0 || !State.Established) State.PlayedMs = 0;
                State.ReservedMs = 0;
                if (State.Period != 0 || !State.Established) State.AdjustmentSeconds = 0;
                State.Established = true;
                State.Period = period;
                State.BonusOnly = false;
                State.Unlocked = false;
            }
            Commit();
            RefreshCharging();
            return true;
        }

        public void Adjust(int seconds)
        {
            RequireHealthy();
            State.AdjustmentSeconds = Math.Max(-86400, Math.Min(86400, State.AdjustmentSeconds + seconds));
            if (seconds > 0 && !State.Established)
            {
                State.Established = true;
                State.BonusOnly = true;
            }
            Commit();
            RefreshCharging();
        }

        public void SetBlock(bool blocked)
        {
            RequireHealthy();
            State.ManualBlock = blocked;
            State.Unlocked = !blocked && State.Established && RemainingMs == 0;
            if (!blocked && ActiveOverride < 0) State.Override = 0;
            Commit();
            RefreshCharging();
        }

        public void SetOverride(int kind, int minutes)
        {
            RequireHealthy();
            if (kind < -1 || kind > 1)
                throw new ArgumentOutOfRangeException(nameof(kind), "The override kind must be -1, 0, or 1.");
            if (kind == 0)
            {
                if (minutes != 0)
                    throw new ArgumentOutOfRangeException(nameof(minutes), "Clearing an override must use zero minutes.");
            }
            else if (minutes < 1 || minutes > 1440)
            {
                throw new ArgumentOutOfRangeException(nameof(minutes), "A temporary override must last 1 to 1440 minutes.");
            }
            if (kind == 0) State.Unlocked = false;
            State.Override = kind;
            State.OverrideBoot = clock.Boot;
            State.OverrideUntilMs = clock.Milliseconds + minutes * 60000L;
            Commit();
            RefreshCharging();
        }

        public void Reset(bool recover)
        {
            if (Recovery && !recover) RequireHealthy();
            if (Recovery)
            {
                State.Period = TrustedNow.HasValue ? Period(TrustedNow.Value) : 0;
                State.LastVerifiedUtc = TrustedNow?.UtcTicks ?? 0;
                State.PlayedMs = 0;
                State.ManualBlock = false;
                State.Override = 0;
            }
            State.ReservedMs = 0;
            State.Unlocked = false;
            State.UsedMs = 0;
            State.Established = true;
            State.BonusOnly = false;
            State.AdjustmentSeconds = 0;
            Commit();
            Recovery = false;
            RefreshCharging();
        }

        private void RequireHealthy()
        {
            if (Recovery) throw new InvalidOperationException("Recover the playtime ledger first.");
        }
    }
}
