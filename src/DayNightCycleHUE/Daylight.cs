using System;

namespace User.DayNightCycleHuePlugin
{
    /// <summary>
    /// What the lights should show. Only the brightness for now;
    /// a color temperature can be added here without changing the callers.
    /// </summary>
    public struct LightTarget
    {
        /// <summary>Brightness in percent; below 0.5 the lights are switched off.</summary>
        public double Brightness;

        public bool IsOff { get { return Brightness < 0.5; } }
    }

    public static class DaylightCurve
    {
        /// <summary>
        /// Amount of daylight from 0 (night) to 1 (day). Dawn and dusk are centered on sunrise and sunset.
        /// All values are minutes of the simulation; sunset may be after midnight.
        /// </summary>
        public static double Daylight(double time, double sunrise, double sunset, double transition)
        {
            var dayLength = Wrap(sunset - sunrise);
            if (dayLength <= 0) { return 0; }
            // Dawn and dusk must not overlap.
            var width = Math.Max(0, Math.Min(transition, Math.Min(dayLength, ClockTime.MinutesPerDay - dayLength)));

            var fromSunrise = SignedDistance(time, sunrise);
            if (Math.Abs(fromSunrise) < width / 2) { return Smooth(fromSunrise / width + 0.5); }
            var fromSunset = SignedDistance(time, sunset);
            if (Math.Abs(fromSunset) < width / 2) { return 1 - Smooth(fromSunset / width + 0.5); }
            return Wrap(time - sunrise) < dayLength ? 1 : 0;
        }

        public static LightTarget Target(double time, SimSchedule schedule, int nightBrightness, int dayBrightness)
        {
            var daylight = Daylight(time, schedule.SunriseMinutes, schedule.SunsetMinutes, schedule.TransitionMinutes);
            return new LightTarget { Brightness = nightBrightness + (dayBrightness - nightBrightness) * daylight };
        }

        private static double Smooth(double x)
        {
            return x * x * (3 - 2 * x);
        }

        private static double Wrap(double minutes)
        {
            var r = minutes % ClockTime.MinutesPerDay;
            return r < 0 ? r + ClockTime.MinutesPerDay : r;
        }

        /// <summary>Shortest distance on the clock, from -720 to 720 minutes.</summary>
        private static double SignedDistance(double time, double reference)
        {
            var d = Wrap(time - reference);
            return d > ClockTime.MinutesPerDay / 2 ? d - ClockTime.MinutesPerDay : d;
        }
    }

    public enum ControlMode
    {
        /// <summary>No game: the lights are not controlled.</summary>
        NoGame,
        /// <summary>Menu, pause or replay: idle brightness.</summary>
        Idle,
        /// <summary>On track, but the simulation provides no time of day: idle brightness.</summary>
        NoTime,
        /// <summary>On track: the lights follow the daylight.</summary>
        Driving
    }

    /// <summary>State of the game as reported by SimHub.</summary>
    public sealed class GameSnapshot
    {
        public static readonly GameSnapshot None = new GameSnapshot();

        /// <summary>The game process was found or the game provides data.</summary>
        public bool GameActive;
        /// <summary>On track: not in a menu, paused or in a replay.</summary>
        public bool OnTrack;
        /// <summary>Time of day in minutes; null if the simulation does not provide it.</summary>
        public double? TimeOfDay;
        public DateTime Utc;
    }

    /// <summary>Derives the mode from the game state; short interruptions (loading, data dropouts) are ignored.</summary>
    public sealed class ModeTracker
    {
        private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(10);

        private ControlMode _candidate = ControlMode.NoGame;
        private DateTime _candidateSince = DateTime.MinValue;

        public ControlMode Mode { get; private set; }

        public ControlMode Update(GameSnapshot game, DateTime utcNow)
        {
            var mode = Raw(game, utcNow);
            if (mode != _candidate)
            {
                _candidate = mode;
                _candidateSince = utcNow;
            }
            if (_candidate != Mode && utcNow - _candidateSince >= Delay(Mode, _candidate)) { Mode = _candidate; }
            return Mode;
        }

        private static ControlMode Raw(GameSnapshot game, DateTime utcNow)
        {
            if (game == null || !game.GameActive || utcNow - game.Utc > StaleAfter) { return ControlMode.NoGame; }
            if (!game.OnTrack) { return ControlMode.Idle; }
            return game.TimeOfDay.HasValue ? ControlMode.Driving : ControlMode.NoTime;
        }

        private static TimeSpan Delay(ControlMode from, ControlMode to)
        {
            if (to == ControlMode.NoGame) { return TimeSpan.FromSeconds(5); }
            if (to == ControlMode.NoTime) { return TimeSpan.FromSeconds(3); }
            return TimeSpan.FromSeconds(1);
        }
    }
}
