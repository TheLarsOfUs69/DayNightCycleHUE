using System;

namespace User.SimDaylightPlugin
{
    /// <summary>Runs through the night with its glow and a little of the evening and the morning, again and again until it is cancelled.</summary>
    public sealed class NightTest : LightTest
    {
        /// <summary>Minutes shown before and after the night.</summary>
        public const int Margin = 30;
        /// <summary>A long night runs faster, so that it does not take longer than this.</summary>
        public const double MaxSeconds = 30;

        private readonly PluginSettings _settings;
        private DateTime? _lastUtc;
        /// <summary>The clock waits while the lights fade to the beginning.</summary>
        private DateTime _holdUntilUtc;
        /// <summary>Share of the range from 0 to 1.</summary>
        private double _share;

        public NightTest(SimSchedule schedule, PluginSettings settings) : base(schedule)
        {
            _settings = settings;
            TimeOfDay = (int)Time();
        }

        public override GameSnapshot Next(DateTime utcNow)
        {
            if (!_lastUtc.HasValue)
            {
                _lastUtc = utcNow;
                Restart(utcNow);
            }
            var seconds = Math.Min((utcNow - _lastUtc.Value).TotalSeconds, (utcNow - _holdUntilUtc).TotalSeconds);
            _lastUtc = utcNow;
            if (seconds > 0)
            {
                // The range is read on every step, as it may be changed during the test.
                _share += seconds / Math.Min(MaxSeconds, Length / Speed);
                if (_share >= 1)
                {
                    Pass++;
                    Restart(utcNow);
                }
            }
            var time = Time();
            TimeOfDay = (int)time;
            return new GameSnapshot { GameActive = true, OnTrack = true, TimeOfDay = time, Utc = utcNow };
        }

        private void Restart(DateTime utcNow)
        {
            _share = 0;
            _holdUntilUtc = utcNow.AddSeconds(_settings.TransitionSeconds);
        }

        private double Length
        {
            get
            {
                int start, length;
                NightGlow.Range(Schedule, _settings, out start, out length);
                return Math.Max(0, length) + 2 * Margin;
            }
        }

        private double Time()
        {
            int start, length;
            NightGlow.Range(Schedule, _settings, out start, out length);
            return (start - Margin + _share * Length + ClockTime.MinutesPerDay) % ClockTime.MinutesPerDay;
        }
    }
}
