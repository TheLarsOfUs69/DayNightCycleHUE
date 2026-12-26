using System;

namespace User.DayNightCycleHuePlugin
{
    /// <summary>Simulated time for checking the settings with the real lights.</summary>
    public abstract class LightTest
    {
        /// <summary>One command per second is the fastest the bridge accepts for a whole room.</summary>
        public const double IntervalSeconds = 1;
        /// <summary>Minutes of the simulation per second.</summary>
        public const double Speed = 8;

        private volatile int _timeOfDay;
        private volatile bool _isDriving;
        private volatile bool _cancelled;

        protected LightTest(SimSchedule schedule)
        {
            Schedule = schedule;
        }

        public SimSchedule Schedule { get; private set; }

        /// <summary>Simulated time in minutes.</summary>
        public int TimeOfDay { get { return _timeOfDay; } protected set { _timeOfDay = value; } }

        /// <summary>False while the test simulates the menu.</summary>
        public bool IsDriving { get { return _isDriving; } protected set { _isDriving = value; } }

        /// <summary>Counts the restarts; the lights fade back to the beginning.</summary>
        public int Pass { get; protected set; }

        public bool IsCancelled { get { return _cancelled; } }

        public void Cancel()
        {
            _cancelled = true;
        }

        /// <summary>State of the simulated game; null at the end of the test. The first call starts the clock.</summary>
        public abstract GameSnapshot Next(DateTime utcNow);

        protected bool IsDark(double time)
        {
            return DaylightCurve.Daylight(time, Schedule.SunriseMinutes, Schedule.SunsetMinutes) <= 0;
        }
    }

    /// <summary>
    /// Runs through sunrise or sunset including the times of the glow, again and again until it is cancelled.
    /// While the lights are off, the time is cut short.
    /// </summary>
    public sealed class GlowTest : LightTest
    {
        /// <summary>Minutes shown before and after sunrise or sunset and the glow.</summary>
        public const int Margin = 30;
        /// <summary>After this time without light, the clock jumps.</summary>
        public const double DarkSeconds = 2;

        private readonly PluginSettings _settings;
        private DateTime? _lastUtc;
        /// <summary>The clock waits while the lights fade to the beginning.</summary>
        private DateTime _holdUntilUtc;
        /// <summary>Minutes of the simulation since the beginning of the range.</summary>
        private double _travelled;
        private double _darkSeconds;

        public GlowTest(SimSchedule schedule, PluginSettings settings, bool isSunset) : base(schedule)
        {
            _settings = settings;
            IsSunset = isSunset;
            IsDriving = true;
            TimeOfDay = (int)Time(0);
        }

        public bool IsSunset { get; private set; }

        private int Start { get { return Math.Min(0, IsSunset ? Schedule.SunsetGlowStartOffset : Schedule.SunriseGlowStartOffset) - Margin; } }
        private int End { get { return Math.Max(0, IsSunset ? Schedule.SunsetGlowEndOffset : Schedule.SunriseGlowEndOffset) + Margin; } }

        public override GameSnapshot Next(DateTime utcNow)
        {
            if (!_lastUtc.HasValue)
            {
                _lastUtc = utcNow;
                Restart(utcNow);
            }
            var seconds = (utcNow - _lastUtc.Value).TotalSeconds;
            _lastUtc = utcNow;
            _darkSeconds = IsOff(_travelled) ? _darkSeconds + seconds : 0;
            if (utcNow > _holdUntilUtc) { Advance(Math.Min(seconds, (utcNow - _holdUntilUtc).TotalSeconds), utcNow); }
            var time = Time(_travelled);
            TimeOfDay = (int)time;
            return new GameSnapshot { GameActive = true, OnTrack = true, TimeOfDay = time, Utc = utcNow };
        }

        /// <summary>The times are read on every step, as they may be changed during the test.</summary>
        private void Advance(double seconds, DateTime utcNow)
        {
            var length = End - Start;
            _travelled += seconds * Speed;
            if (_darkSeconds >= DarkSeconds)
            {
                while (_travelled < length && IsOff(_travelled)) { _travelled++; }
            }
            if (_travelled < length) { return; }
            Pass++;
            Restart(utcNow);
        }

        private void Restart(DateTime utcNow)
        {
            _travelled = 0;
            _darkSeconds = 0;
            _holdUntilUtc = utcNow.AddSeconds(_settings.TransitionSeconds);
        }

        private bool IsOff(double travelled)
        {
            return !_settings.IsLitAtNight && IsDark(Time(travelled));
        }

        private double Time(double travelled)
        {
            var sun = IsSunset ? Schedule.SunsetMinutes : Schedule.SunriseMinutes;
            return ((sun + Start + travelled) % ClockTime.MinutesPerDay + ClockTime.MinutesPerDay) % ClockTime.MinutesPerDay;
        }
    }
}
