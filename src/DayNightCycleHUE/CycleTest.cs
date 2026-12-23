using System;

namespace User.DayNightCycleHuePlugin
{
    public enum CycleTestResult { None, Completed, Cancelled, GameStarted, Failed }

    /// <summary>
    /// Simulated race for checking the settings with the real lights: a moment in the menu, start at 16:00,
    /// then 24 hours in fast motion.
    /// </summary>
    public sealed class CycleTest
    {
        /// <summary>One command per second is the fastest the bridge accepts for a whole room.</summary>
        public const double IntervalSeconds = 1;
        public const double MenuSeconds = 3;
        /// <summary>8 minutes of the simulation per second: from 16:00 to darkness it takes about 40 seconds.</summary>
        public const double DriveSeconds = 180;
        public const int StartMinutes = 16 * 60;

        private DateTime? _startUtc;
        private volatile float _progress;
        private volatile int _timeOfDay = StartMinutes;
        private volatile bool _cancelled;

        public CycleTest(SimSchedule schedule)
        {
            Schedule = schedule;
        }

        public SimSchedule Schedule { get; private set; }

        /// <summary>From 0 to 1.</summary>
        public double Progress { get { return _progress; } }

        /// <summary>Simulated time in minutes.</summary>
        public int TimeOfDay { get { return _timeOfDay; } }

        public bool IsCancelled { get { return _cancelled; } }

        public void Cancel()
        {
            _cancelled = true;
        }

        /// <summary>State of the simulated game; null at the end of the test. The first call starts the clock.</summary>
        public GameSnapshot Next(DateTime utcNow)
        {
            if (!_startUtc.HasValue) { _startUtc = utcNow; }
            var elapsed = (utcNow - _startUtc.Value).TotalSeconds;
            var drive = Math.Max(0, elapsed - MenuSeconds) / DriveSeconds;
            _progress = (float)Math.Min(1, elapsed / (MenuSeconds + DriveSeconds));
            if (drive >= 1) { return null; }
            var time = (StartMinutes + drive * ClockTime.MinutesPerDay) % ClockTime.MinutesPerDay;
            _timeOfDay = (int)time;
            return new GameSnapshot { GameActive = true, OnTrack = elapsed >= MenuSeconds, TimeOfDay = time, Utc = utcNow };
        }
    }
}
