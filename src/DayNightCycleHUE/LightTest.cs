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
    /// Runs through sunrise or sunset including the times of the glow and a moment of night, again and again until it is cancelled.
    /// </summary>
    public sealed class GlowTest : LightTest
    {
        /// <summary>Minutes of daylight shown beyond sunrise or sunset and the glow.</summary>
        public const int Margin = 30;
        /// <summary>The lights stay dark for this time.</summary>
        public const double NightSeconds = 3;
        /// <summary>At sunset, the last command may come a second late and then still has to fade.</summary>
        public const double FadeOutSeconds = 2;

        private readonly PluginSettings _settings;
        private DateTime? _lastUtc;
        /// <summary>The clock waits while the lights fade to the beginning.</summary>
        private DateTime _holdUntilUtc;
        /// <summary>Minutes of the simulation since the beginning of the range.</summary>
        private double _travelled;

        public GlowTest(SimSchedule schedule, PluginSettings settings, bool isSunset) : base(schedule)
        {
            _settings = settings;
            IsSunset = isSunset;
            IsDriving = true;
            TimeOfDay = (int)Time(0);
        }

        public bool IsSunset { get; private set; }

        /// <summary>Minutes relative to sunrise or sunset. At sunrise, the range begins with the night before the first light.</summary>
        private double Start
        {
            get { return IsSunset ? Math.Min(0, Schedule.SunsetGlowStartOffset) - Margin : NightOffset() - NightSeconds * Speed; }
        }

        /// <summary>At sunset, the range ends with the night after the last light.</summary>
        private double End
        {
            get { return IsSunset ? NightOffset() + (FadeOutSeconds + NightSeconds) * Speed : Math.Max(0, Schedule.SunriseGlowEndOffset) + Margin; }
        }

        /// <summary>Last minute of the night before sunrise or first one after sunset.</summary>
        private int NightOffset()
        {
            var step = IsSunset ? 1 : -1;
            var offset = 0;
            while (Math.Abs(offset) < ClockTime.MinutesPerDay / 2 && !IsNight(offset)) { offset += step; }
            return offset;
        }

        /// <summary>Nothing changes any more. If the lights are on at night, a glow is also visible in the dark.</summary>
        private bool IsNight(int offset)
        {
            if (!IsDark(ToTime(offset))) { return false; }
            return !_settings.IsLitAtNight || (IsSunset ? offset >= Schedule.SunsetGlowEndOffset : offset <= Schedule.SunriseGlowStartOffset);
        }

        public override GameSnapshot Next(DateTime utcNow)
        {
            if (!_lastUtc.HasValue)
            {
                _lastUtc = utcNow;
                Restart(utcNow);
            }
            var seconds = (utcNow - _lastUtc.Value).TotalSeconds;
            _lastUtc = utcNow;
            if (utcNow > _holdUntilUtc) { Advance(Math.Min(seconds, (utcNow - _holdUntilUtc).TotalSeconds), utcNow); }
            var time = Time(_travelled);
            TimeOfDay = (int)time;
            return new GameSnapshot { GameActive = true, OnTrack = true, TimeOfDay = time, Utc = utcNow };
        }

        /// <summary>The times are read on every step, as they may be changed during the test.</summary>
        private void Advance(double seconds, DateTime utcNow)
        {
            _travelled += seconds * Speed;
            if (_travelled < End - Start) { return; }
            Pass++;
            Restart(utcNow);
        }

        private void Restart(DateTime utcNow)
        {
            _travelled = 0;
            _holdUntilUtc = utcNow.AddSeconds(_settings.TransitionSeconds);
        }

        private double Time(double travelled)
        {
            var offset = Start + travelled;
            // A night may be shorter than the time shown: the clock waits instead of running into the other day.
            var night = NightOffset();
            if ((IsSunset ? offset > night : offset < night) && !IsNight((int)Math.Floor(offset))) { offset = night; }
            return ToTime(offset);
        }

        private double ToTime(double offset)
        {
            var sun = IsSunset ? Schedule.SunsetMinutes : Schedule.SunriseMinutes;
            return ((sun + offset) % ClockTime.MinutesPerDay + ClockTime.MinutesPerDay) % ClockTime.MinutesPerDay;
        }
    }
}
