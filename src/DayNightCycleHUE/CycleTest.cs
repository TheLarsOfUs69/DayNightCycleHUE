using System;

namespace User.DayNightCycleHuePlugin
{
    public enum CycleTestResult { None, Completed, Cancelled, GameStarted, Failed }

    /// <summary>
    /// Simulated race for checking the settings with the real lights: a moment in the menu, start at 16:00,
    /// then 24 hours in fast motion. The night is cut short, as nothing changes in it.
    /// </summary>
    public sealed class CycleTest
    {
        /// <summary>One command per second is the fastest the bridge accepts for a whole room.</summary>
        public const double IntervalSeconds = 1;
        public const double MenuSeconds = 3;
        /// <summary>After this time in the dark, the clock jumps to the beginning of dawn.</summary>
        public const double NightSeconds = 5;
        /// <summary>Minutes of the simulation per second: from 16:00 to darkness it takes about 35 seconds.</summary>
        public const double Speed = 8;
        public const int StartMinutes = 16 * 60;

        private DateTime? _startUtc;
        private DateTime _lastUtc;
        /// <summary>Minutes of the simulation since the start.</summary>
        private double _travelled;
        private double _darkSeconds;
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
            if (!_startUtc.HasValue) { _startUtc = _lastUtc = utcNow; }
            var elapsed = (utcNow - _startUtc.Value).TotalSeconds;
            var driving = elapsed >= MenuSeconds;
            if (driving) { Advance(Math.Min((utcNow - _lastUtc).TotalSeconds, elapsed - MenuSeconds)); }
            _lastUtc = utcNow;
            if (_travelled >= ClockTime.MinutesPerDay)
            {
                _progress = 1;
                return null;
            }

            var remaining = RemainingSeconds() + Math.Max(0, MenuSeconds - elapsed);
            _progress = (float)(elapsed / (elapsed + remaining));
            var time = Time(_travelled);
            _timeOfDay = (int)time;
            return new GameSnapshot { GameActive = true, OnTrack = driving, TimeOfDay = time, Utc = utcNow };
        }

        /// <summary>The times are read on every step, as they may be changed during the test.</summary>
        private void Advance(double seconds)
        {
            _darkSeconds = IsDark(_travelled) ? _darkSeconds + seconds : 0;
            _travelled += seconds * Speed;
            if (_darkSeconds < NightSeconds) { return; }
            while (_travelled < ClockTime.MinutesPerDay && IsDark(_travelled)) { _travelled++; }
        }

        private double RemainingSeconds()
        {
            var seconds = 0.0;
            var dark = _darkSeconds;
            for (var t = _travelled; t < ClockTime.MinutesPerDay; t++)
            {
                if (!IsDark(t)) { dark = 0; }
                else if (dark >= NightSeconds) { continue; }
                else { dark += 1 / Speed; }
                seconds += 1 / Speed;
            }
            return seconds;
        }

        private bool IsDark(double travelled)
        {
            return DaylightCurve.Daylight(Time(travelled), Schedule.SunriseMinutes, Schedule.SunsetMinutes) <= 0;
        }

        private static double Time(double travelled)
        {
            return (StartMinutes + travelled) % ClockTime.MinutesPerDay;
        }
    }
}
