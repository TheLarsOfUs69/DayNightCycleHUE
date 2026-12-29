using System;

namespace User.SimDaylightPlugin
{
    /// <summary>What the lights should show; every light uses the part it is capable of.</summary>
    public struct LightTarget
    {
        /// <summary>Brightness by the daylight in percent; below 0.5 the lights are switched off.</summary>
        public double Brightness;

        /// <summary>Color temperature of the white; 0 if the color is not controlled.</summary>
        public double Mirek;

        /// <summary>Share of the glow from 0 (only white) to 1; only for lights that can show colors.</summary>
        public double Glow;
        public Xy GlowColor;

        /// <summary>Brightness of the lights that show the glow, with the boost or in the dark; otherwise 0.</summary>
        public double BoostedBrightness;

        /// <summary>Brightness of the lights that can show colors.</summary>
        public double ColorBrightness { get { return Math.Max(Brightness, BoostedBrightness); } }

        /// <summary>The lights that only follow the daylight are off.</summary>
        public bool IsOff { get { return Brightness < 0.5; } }

        /// <summary>The lights that show the glow are off, too.</summary>
        public bool IsColorOff { get { return ColorBrightness < 0.5; } }

        /// <summary>White and glow mixed.</summary>
        public Xy Color
        {
            get { return Mirek > 0 ? ColorMath.FromKelvin(ColorMath.Mirek(Mirek)).Towards(GlowColor, Glow) : new Xy(); }
        }

        /// <summary>The difference is visible.</summary>
        public bool Differs(LightTarget other)
        {
            if (IsOff != other.IsOff || IsColorOff != other.IsColorOff) { return true; }
            if (IsColorOff) { return false; }
            return Math.Abs(Brightness - other.Brightness) >= 0.5 || Math.Abs(ColorBrightness - other.ColorBrightness) >= 0.5 || Math.Abs(Mirek - other.Mirek) >= 2 || Color.Differs(other.Color, 0.003);
        }
    }

    /// <summary>
    /// Brightness of a cloudless summer day. The position of the sun follows from sunrise and sunset,
    /// the brightness from the light on the ground as the eye perceives it. All times are minutes of the simulation.
    /// </summary>
    public static class DaylightCurve
    {
        /// <summary>Height of the sun at noon, as in summer in Central Europe.</summary>
        private const double NoonElevation = 60;
        /// <summary>End of the civil twilight; from here on it counts as night.</summary>
        internal const double DarkElevation = -6;
        /// <summary>The sun sinks at least this far at midnight, so that long days have a night, too.</summary>
        private const double MidnightElevation = -20;

        /// <summary>Approximate illuminance (lux) of a clear sky by the height of the sun (degrees).</summary>
        private static readonly double[,] ClearSky =
        {
            { -6, 3.4 }, { -3, 75 }, { 0, 500 }, { 5, 6000 }, { 10, 15000 }, { 15, 24000 }, { 20, 33000 },
            { 30, 52000 }, { 40, 71000 }, { 50, 90000 }, { 60, 105000 }
        };

        /// <summary>Perceived daylight from 0 (night) to 1 (noon). Sunset may be after midnight.</summary>
        public static double Daylight(double time, double sunrise, double sunset)
        {
            if (Wrap(sunset - sunrise) <= 0) { return 0; }
            var dark = Perceived(DarkElevation);
            return Math.Max(0, (Perceived(Elevation(time, sunrise, sunset)) - dark) / (Perceived(NoonElevation) - dark));
        }

        /// <summary>Perceived daylight with the twilight set for the simulation.</summary>
        public static double Daylight(double time, SimSchedule schedule)
        {
            return Daylight(NaturalTime(time, schedule), schedule.SunriseMinutes, schedule.SunsetMinutes);
        }

        private static readonly double[] Twilights = new double[ClockTime.MinutesPerDay];

        /// <summary>Minutes from sunset to darkness by the path of the sun; the same from darkness to sunrise.</summary>
        private static double NaturalTwilight(int dayLength)
        {
            // Always more than 0, so 0 means that it has not been calculated yet.
            if (Twilights[dayLength] == 0)
            {
                var minutes = 1;
                while (minutes < (ClockTime.MinutesPerDay - dayLength) / 2 && Daylight(dayLength + minutes, 0, dayLength) > 0) { minutes++; }
                double light = minutes - 1, dark = minutes;
                for (var i = 0; i < 30 && Daylight(dayLength + dark, 0, dayLength) <= 0; i++)
                {
                    var middle = (light + dark) / 2;
                    if (Daylight(dayLength + middle, 0, dayLength) > 0) { light = middle; } else { dark = middle; }
                    if (dark - light < 1e-6) { break; }
                }
                Twilights[dayLength] = dark;
            }
            return Twilights[dayLength];
        }

        /// <summary>Full minutes from darkness to sunrise or from sunset to darkness: as set or, by default, by the path of the sun.</summary>
        public static int TwilightMinutes(SimSchedule schedule, bool isMorning)
        {
            var dayLength = (int)Wrap(schedule.SunsetMinutes - schedule.SunriseMinutes);
            if (dayLength <= 0) { return 0; }
            var minutes = isMorning ? schedule.DawnMinutes : schedule.DuskMinutes;
            // Dawn and dusk never overlap in a short night.
            return minutes > 0 ? Math.Max(1, Math.Min(minutes, (ClockTime.MinutesPerDay - dayLength) / 2)) : (int)Math.Ceiling(NaturalTwilight(dayLength));
        }

        /// <summary>
        /// Time at which the sun has the same height without a twilight set by the user. Only the time between sunset and sunrise is stretched or
        /// compressed: the day stays as it is, and nothing jumps at sunrise and sunset.
        /// </summary>
        internal static double NaturalTime(double time, SimSchedule schedule)
        {
            var dayLength = Wrap(schedule.SunsetMinutes - schedule.SunriseMinutes);
            var night = ClockTime.MinutesPerDay - dayLength;
            var passed = Wrap(time - schedule.SunsetMinutes);
            if (dayLength <= 0 || passed <= 0 || passed >= night) { return time; }
            var isMorning = passed > night / 2;
            if ((isMorning ? schedule.DawnMinutes : schedule.DuskMinutes) <= 0) { return time; }
            var distance = isMorning ? night - passed : passed;
            distance = Math.Min(night / 2, distance / TwilightMinutes(schedule, isMorning) * NaturalTwilight((int)dayLength));
            return isMorning ? schedule.SunriseMinutes - distance : schedule.SunsetMinutes + distance;
        }

        /// <summary>
        /// Applies the ramps of the simulation. Darkness and noon stay as they are, so the lights go on and off
        /// at the same time as without them and nothing jumps at noon.
        /// </summary>
        private static double Ramped(double daylight, double time, SimSchedule schedule)
        {
            // Morning: quicker means brighter. Evening: quicker means darker.
            return Math.Pow(daylight, Math.Pow(2, IsMorning(time, schedule) ? 1 - schedule.RampUp : schedule.RampDown - 1));
        }

        /// <summary>Between midnight and noon by the height of the sun.</summary>
        public static bool IsMorning(double time, SimSchedule schedule)
        {
            var dayLength = Wrap(schedule.SunsetMinutes - schedule.SunriseMinutes);
            return Wrap(time - schedule.SunriseMinutes - dayLength / 2) >= ClockTime.MinutesPerDay / 2;
        }

        /// <summary>Height of the sun in degrees.</summary>
        public static double Elevation(double time, double sunrise, double sunset)
        {
            var dayLength = Wrap(sunset - sunrise);
            var horizon = Math.Cos(Angle(dayLength / 2));
            var x = Math.Cos(Angle(FromNoon(time, sunrise, dayLength))) - horizon;
            var sine = x >= 0 ? Sin(NoonElevation) * x / (1 - horizon) : NightDepth(horizon) * x / (1 + horizon);
            return Math.Asin(Math.Max(-1, Math.Min(1, sine))) * 180 / Math.PI;
        }

        /// <param name="minimumBrightness">
        /// Lowest brightness at which the lamps visibly change. If they are to be off at night, the curve ends
        /// there, and then the lamps are switched off.
        /// </param>
        public static LightTarget Target(double time, SimSchedule schedule, int nightBrightness, int dayBrightness, int minimumBrightness)
        {
            var daylight = Ramped(Daylight(time, schedule), time, schedule);
            var off = nightBrightness == 0;
            var lowest = off ? Math.Min(minimumBrightness, dayBrightness) : nightBrightness;
            return new LightTarget { Brightness = off && daylight <= 0 ? 0 : lowest + (dayBrightness - lowest) * daylight };
        }

        /// <summary>Sine of the depth at midnight: the continuation of the path of the day, but at least the minimum.</summary>
        private static double NightDepth(double horizon)
        {
            return Math.Max(Sin(-MidnightElevation), Sin(NoonElevation) * (1 + horizon) / (1 - horizon));
        }

        /// <summary>The eye perceives brightness roughly as the cube root of the light.</summary>
        private static double Perceived(double elevation)
        {
            return Math.Pow(Illuminance(elevation), 1.0 / 3);
        }

        private static double Illuminance(double elevation)
        {
            var last = ClearSky.GetLength(0) - 1;
            if (elevation <= ClearSky[0, 0]) { return ClearSky[0, 1]; }
            if (elevation >= ClearSky[last, 0]) { return ClearSky[last, 1]; }
            var i = 1;
            while (elevation > ClearSky[i, 0]) { i++; }
            var share = (elevation - ClearSky[i - 1, 0]) / (ClearSky[i, 0] - ClearSky[i - 1, 0]);
            // Between two entries, the light changes by a constant factor per degree.
            return ClearSky[i - 1, 1] * Math.Pow(ClearSky[i, 1] / ClearSky[i - 1, 1], share);
        }

        /// <summary>Distance to noon in minutes, from 0 to 720.</summary>
        private static double FromNoon(double time, double sunrise, double dayLength)
        {
            var d = Wrap(time - sunrise - dayLength / 2);
            return Math.Min(d, ClockTime.MinutesPerDay - d);
        }

        private static double Angle(double minutes)
        {
            return minutes / ClockTime.MinutesPerDay * 2 * Math.PI;
        }

        private static double Sin(double degrees)
        {
            return Math.Sin(degrees * Math.PI / 180);
        }

        private static double Wrap(double minutes)
        {
            var r = minutes % ClockTime.MinutesPerDay;
            return r < 0 ? r + ClockTime.MinutesPerDay : r;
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
        /// <summary>The simulation explicitly reports menu, pause or replay; otherwise its data may just be missing for a moment.</summary>
        public bool IsPaused;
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
        private bool _paused;

        public ControlMode Mode { get; private set; }

        public ControlMode Update(GameSnapshot game, DateTime utcNow)
        {
            var mode = Raw(game, utcNow);
            if (mode == ControlMode.Idle) { _paused = game.IsPaused; }
            if (mode != _candidate)
            {
                _candidate = mode;
                _candidateSince = utcNow;
            }
            if (_candidate != Mode && utcNow - _candidateSince >= Delay(Mode, _candidate, _paused)) { Mode = _candidate; }
            return Mode;
        }

        private static ControlMode Raw(GameSnapshot game, DateTime utcNow)
        {
            if (game == null || !game.GameActive || utcNow - game.Utc > StaleAfter) { return ControlMode.NoGame; }
            if (!game.OnTrack) { return ControlMode.Idle; }
            return game.TimeOfDay.HasValue ? ControlMode.Driving : ControlMode.NoTime;
        }

        private static TimeSpan Delay(ControlMode from, ControlMode to, bool paused)
        {
            // A reported pause and its end apply at once.
            if (paused && ((from == ControlMode.Driving && to == ControlMode.Idle) || (from == ControlMode.Idle && to == ControlMode.Driving))) { return TimeSpan.Zero; }
            if (to == ControlMode.NoGame) { return TimeSpan.FromSeconds(5); }
            if (to == ControlMode.NoTime) { return TimeSpan.FromSeconds(3); }
            return TimeSpan.FromSeconds(1);
        }
    }
}
