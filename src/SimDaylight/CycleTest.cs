using System;

namespace User.SimDaylightPlugin
{
    public enum CycleTestResult { None, Completed, Cancelled, GameStarted, Failed }

    /// <summary>
    /// Simulated day for checking the settings with the real lights: 24 hours in fast motion from 16:00, without the menu.
    /// The night is cut short, as nothing changes in it.
    /// </summary>
    public sealed class CycleTest : LightTest
    {
        /// <summary>After this time in the dark, the clock jumps to the beginning of dawn or of its glow.</summary>
        public const double NightSeconds = 5;
        /// <summary>From here to darkness it takes about 35 seconds.</summary>
        public const int StartMinutes = 16 * 60;

        private readonly PluginSettings _settings;
        private DateTime? _startUtc;
        private DateTime _lastUtc;
        /// <summary>Minutes of the simulation since the start.</summary>
        private double _travelled;
        private double _darkSeconds;
        private volatile float _progress;

        public CycleTest(SimSchedule schedule, PluginSettings settings) : base(schedule)
        {
            _settings = settings;
            TimeOfDay = StartMinutes;
        }

        /// <summary>From 0 to 1.</summary>
        public double Progress { get { return _progress; } }

        public override GameSnapshot Next(DateTime utcNow)
        {
            if (!_startUtc.HasValue) { _startUtc = _lastUtc = utcNow; }
            var elapsed = (utcNow - _startUtc.Value).TotalSeconds;
            Advance((utcNow - _lastUtc).TotalSeconds);
            _lastUtc = utcNow;
            if (_travelled >= ClockTime.MinutesPerDay)
            {
                _progress = 1;
                return null;
            }

            _progress = (float)(elapsed / (elapsed + RemainingSeconds()));
            var time = Time(_travelled);
            TimeOfDay = (int)time;
            return new GameSnapshot { GameActive = true, OnTrack = true, TimeOfDay = time, Utc = utcNow };
        }

        /// <summary>The times are read on every step, as they may be changed during the test.</summary>
        private void Advance(double seconds)
        {
            _darkSeconds = IsNight(Time(_travelled)) ? _darkSeconds + seconds : 0;
            _travelled += seconds * Speed;
            if (_darkSeconds < NightSeconds) { return; }
            while (_travelled < ClockTime.MinutesPerDay && IsNight(Time(_travelled))) { _travelled++; }
        }

        /// <summary>Nothing changes: a glow may begin before the daylight and end after it.</summary>
        private bool IsNight(double time)
        {
            return IsDark(time) && !ColorCurve.HasGlow(time, Schedule, _settings);
        }

        private double RemainingSeconds()
        {
            var seconds = 0.0;
            var dark = _darkSeconds;
            for (var t = _travelled; t < ClockTime.MinutesPerDay; t++)
            {
                if (!IsNight(Time(t))) { dark = 0; }
                else if (dark >= NightSeconds) { continue; }
                else { dark += 1 / Speed; }
                seconds += 1 / Speed;
            }
            return seconds;
        }

        private static double Time(double travelled)
        {
            return (StartMinutes + travelled) % ClockTime.MinutesPerDay;
        }
    }
}
