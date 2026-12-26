using System;
using System.Globalization;

namespace User.DayNightCycleHuePlugin
{
    /// <summary>Position in the CIE color space, as the Hue Bridge uses it.</summary>
    public struct Xy
    {
        public Xy(double x, double y) : this()
        {
            X = x;
            Y = y;
        }

        public double X { get; set; }
        public double Y { get; set; }

        public Xy Towards(Xy other, double share)
        {
            return new Xy(X + (other.X - X) * share, Y + (other.Y - Y) * share);
        }

        public bool Differs(Xy other, double tolerance)
        {
            return Math.Abs(X - other.X) > tolerance || Math.Abs(Y - other.Y) > tolerance;
        }
    }

    /// <summary>Conversions between color temperature, screen colors and the colors of the bridge.</summary>
    public static class ColorMath
    {
        /// <summary>The bridge uses mirek instead of Kelvin; equal steps look equally large. Works in both directions.</summary>
        public static double Mirek(double kelvin)
        {
            return 1000000 / kelvin;
        }

        /// <summary>White of a color temperature (approximation by Kim et al., 1667 to 25000 K).</summary>
        public static Xy FromKelvin(double kelvin)
        {
            var t = Math.Max(1667, Math.Min(25000, kelvin));
            var x = t <= 4000
                ? -0.2661239e9 / (t * t * t) - 0.2343589e6 / (t * t) + 0.8776956e3 / t + 0.179910
                : -3.0258469e9 / (t * t * t) + 2.1070379e6 / (t * t) + 0.2226347e3 / t + 0.240390;
            double y;
            if (t <= 2222) { y = -1.1063814 * x * x * x - 1.34811020 * x * x + 2.18555832 * x - 0.20219683; }
            else if (t <= 4000) { y = -0.9549476 * x * x * x - 1.37418593 * x * x + 2.09137015 * x - 0.16748867; }
            else { y = 3.0817580 * x * x * x - 5.87338670 * x * x + 3.75112997 * x - 0.37001483; }
            return new Xy(x, y);
        }

        /// <summary>
        /// Color of the light for a color of the wheel; its brightness is ignored. The primary colors are the strongest
        /// ones of current Hue lights (gamut C) instead of those of a screen (sRGB), which look pale in comparison.
        /// For lights that are capable of less, the bridge uses the nearest color.
        /// </summary>
        public static Xy FromRgb(byte red, byte green, byte blue)
        {
            // The weights result in white (0.3127, 0.3290) for equal parts.
            double r = 0.2864 * Linear(red), g = 0.3169 * Linear(green), b = 0.3967 * Linear(blue);
            var sum = r + g + b;
            return sum <= 0
                ? FromKelvin(6500)
                : new Xy((0.6915 * r + 0.17 * g + 0.1532 * b) / sum, (0.3083 * r + 0.7 * g + 0.0475 * b) / sum);
        }

        /// <param name="hex">"#RRGGBB"</param>
        public static Xy FromHex(string hex)
        {
            byte r, g, b;
            TryParseHex(hex, out r, out g, out b);
            return FromRgb(r, g, b);
        }

        /// <summary>Brightest screen color for a color of the light; the reverse of FromRgb.</summary>
        public static void ToRgb(Xy color, out byte red, out byte green, out byte blue)
        {
            double[] x = { 0.6915, 0.17, 0.1532 }, y = { 0.3083, 0.7, 0.0475 };
            var d = (y[1] - y[2]) * (x[0] - x[2]) + (x[2] - x[1]) * (y[0] - y[2]);
            var r = ((y[1] - y[2]) * (color.X - x[2]) + (x[2] - x[1]) * (color.Y - y[2])) / d;
            var g = ((y[2] - y[0]) * (color.X - x[2]) + (x[0] - x[2]) * (color.Y - y[2])) / d;
            double lr = Math.Max(0, r / 0.2864), lg = Math.Max(0, g / 0.3169), lb = Math.Max(0, (1 - r - g) / 0.3967);
            var max = Math.Max(lr, Math.Max(lg, lb));
            red = Gamma(lr / max);
            green = Gamma(lg / max);
            blue = Gamma(lb / max);
        }

        public static bool TryParseHex(string hex, out byte red, out byte green, out byte blue)
        {
            int value;
            var valid = hex != null && hex.Length == 7 && hex[0] == '#'
                && int.TryParse(hex.Substring(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
            value = valid ? int.Parse(hex.Substring(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture) : 0;
            red = (byte)(value >> 16);
            green = (byte)(value >> 8);
            blue = (byte)value;
            return valid;
        }

        /// <summary>Brightest screen color for a hue (0 to 360) and a saturation (0 to 1).</summary>
        public static void FromHue(double hue, double saturation, out byte red, out byte green, out byte blue)
        {
            red = Channel(hue, saturation, 5);
            green = Channel(hue, saturation, 3);
            blue = Channel(hue, saturation, 1);
        }

        public static void ToHue(byte red, byte green, byte blue, out double hue, out double saturation)
        {
            double max = Math.Max(red, Math.Max(green, blue)), min = Math.Min(red, Math.Min(green, blue)), range = max - min;
            saturation = max <= 0 ? 0 : range / max;
            if (range <= 0) { hue = 0; }
            else if (max == red) { hue = 60 * ((green - blue) / range); }
            else if (max == green) { hue = 60 * ((blue - red) / range + 2); }
            else { hue = 60 * ((red - green) / range + 4); }
            if (hue < 0) { hue += 360; }
        }

        private static byte Channel(double hue, double saturation, int offset)
        {
            var k = (offset + hue / 60) % 6;
            return (byte)Math.Round(255 * (1 - saturation * Math.Max(0, Math.Min(1, Math.Min(k, 4 - k)))));
        }

        private static byte Gamma(double linear)
        {
            return (byte)Math.Round(255 * (linear <= 0.0031308 ? 12.92 * linear : 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055));
        }

        private static double Linear(byte channel)
        {
            var c = channel / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
    }

    /// <summary>
    /// Color of the light by the height of the sun: warm at low sun, cooler as it rises. The glow is an
    /// additional color between the times set for the simulation. The ramps of the simulation only change the brightness.
    /// </summary>
    public static class ColorCurve
    {
        /// <summary>From this height of the sun on, the white of the day applies.</summary>
        private const double DayElevation = 20;
        /// <summary>Minutes that always remain between a glow and noon or midnight for the white tone to change.</summary>
        private const double MinWhiteChange = 60;
        /// <summary>Share of the glow in which it fades in, and again in which it fades out.</summary>
        private const double GlowFade = 0.25;

        /// <summary>Brightness and color for the time of day (minutes).</summary>
        public static LightTarget TargetAt(double time, SimSchedule schedule, PluginSettings settings)
        {
            var target = DaylightCurve.Target(time, schedule, settings.NightBrightness, settings.DayBrightness, settings.MinimumBrightness);
            Apply(ref target, time, schedule, settings);
            return target;
        }

        /// <summary>Adds the color for the time of day (minutes) to the target.</summary>
        public static void Apply(ref LightTarget target, double time, SimSchedule schedule, PluginSettings settings)
        {
            var noDay = schedule.SunriseMinutes == schedule.SunsetMinutes;
            var elevation = noDay ? DaylightCurve.DarkElevation : WhiteElevation(time, schedule, settings);
            var twilight = Limit(1 - elevation / DaylightCurve.DarkElevation);
            var low = ColorMath.Mirek(settings.LowSunKelvin);
            target.Mirek = elevation < 0
                ? Mix(settings.IsLitAtNight ? ColorMath.Mirek(settings.NightKelvin) : low, low, twilight)
                : Mix(low, ColorMath.Mirek(settings.DayKelvin), Limit(elevation / DayElevation));

            if (noDay) { return; }
            var sunrise = settings.SunriseGlow ? Glow(time, schedule.SunriseMinutes, schedule.SunriseGlowStartOffset, schedule.SunriseGlowEndOffset) : 0;
            var sunset = settings.SunsetGlow ? Glow(time, schedule.SunsetMinutes, schedule.SunsetGlowStartOffset, schedule.SunsetGlowEndOffset) : 0;
            // If both overlap, the stronger one is shown.
            var morning = sunrise > sunset;
            target.Glow = Math.Max(sunrise, sunset);
            if (target.Glow <= 0) { return; }
            target.GlowColor = morning
                ? GlowColor(settings.SunriseGlowStartColor, settings.SunriseGlowColor, Passed(time, schedule.SunriseMinutes, schedule.SunriseGlowStartOffset, schedule.SunriseGlowEndOffset))
                : GlowColor(settings.SunsetGlowStartColor, settings.SunsetGlowColor, Passed(time, schedule.SunsetMinutes, schedule.SunsetGlowStartOffset, schedule.SunsetGlowEndOffset));

            if (morning ? !settings.SunriseBoostEnabled : !settings.SunsetBoostEnabled) { return; }
            // The boost fades with the glow, so that nothing jumps, and never exceeds the brightness of the day.
            var factor = Mix(1, morning ? settings.SunriseBoost : settings.SunsetBoost, target.Glow);
            target.BoostedBrightness = Math.Min(settings.DayBrightness, target.Brightness * factor);
        }

        /// <summary>
        /// Height of the sun for the white tone. While a glow is switched on, the white stays the one of the low sun for its
        /// whole duration, so that the glow merges into a warm white; the way to noon and to midnight is shortened accordingly.
        /// </summary>
        private static double WhiteElevation(double time, SimSchedule schedule, PluginSettings settings)
        {
            const double midnight = ClockTime.MinutesPerDay / 2;
            var dayLength = (schedule.SunsetMinutes - schedule.SunriseMinutes + ClockTime.MinutesPerDay) % ClockTime.MinutesPerDay;
            // All values are distances to noon in minutes.
            var sun = dayLength / 2.0;
            var noon = schedule.SunriseMinutes + sun;
            var distance = Math.Abs(((time - noon) % ClockTime.MinutesPerDay + ClockTime.MinutesPerDay + midnight) % ClockTime.MinutesPerDay - midnight);
            double inner = sun, outer = sun;
            if (DaylightCurve.IsMorning(time, schedule))
            {
                if (settings.SunriseGlow) { inner = sun - schedule.SunriseGlowEndOffset; outer = sun - schedule.SunriseGlowStartOffset; }
            }
            else if (settings.SunsetGlow) { inner = sun + schedule.SunsetGlowStartOffset; outer = sun + schedule.SunsetGlowEndOffset; }
            // Sunrise and sunset themselves always have the white of the low sun; some time remains for the change.
            inner = Math.Min(sun, Math.Max(MinWhiteChange, inner));
            outer = Math.Max(sun, Math.Min(midnight - MinWhiteChange, outer));

            double mapped;
            if (distance < inner) { mapped = distance * sun / inner; }
            else if (distance <= outer) { return 0; }
            else { mapped = sun + (distance - outer) * (midnight - sun) / (midnight - outer); }
            return DaylightCurve.Elevation(noon + mapped, schedule.SunriseMinutes, schedule.SunsetMinutes);
        }

        /// <summary>Elapsed share of the glow; 1 or more outside of it.</summary>
        private static double Passed(double time, int sun, int start, int end)
        {
            var passed = ((time - sun - start) % ClockTime.MinutesPerDay + 2 * ClockTime.MinutesPerDay) % ClockTime.MinutesPerDay;
            return passed / (end - start);
        }

        /// <summary>Strength of the glow from 0 to 1: fades in, stays and fades out.</summary>
        private static double Glow(double time, int sun, int start, int end)
        {
            var share = Passed(time, sun, start, end);
            return share >= 1 ? 0 : Smooth(Limit(Math.Min(share, 1 - share) / GlowFade));
        }

        /// <summary>Both colors get half of the glow; they merge while it is at its full strength.</summary>
        private static Xy GlowColor(string start, string end, double share)
        {
            return ColorMath.FromHex(start).Towards(ColorMath.FromHex(end), Smooth(Limit((share - GlowFade) / (1 - 2 * GlowFade))));
        }
        private static double Mix(double from, double to, double share)
        {
            return from + (to - from) * share;
        }

        private static double Limit(double share)
        {
            return Math.Max(0, Math.Min(1, share));
        }

        /// <summary>Starts and ends gently.</summary>
        private static double Smooth(double share)
        {
            return share * share * (3 - 2 * share);
        }
    }
}
