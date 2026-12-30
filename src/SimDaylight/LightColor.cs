using System;
using System.Globalization;

namespace User.SimDaylightPlugin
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
        /// <summary>Longest share of the glow in which it fades in, and again in which it fades out.</summary>
        private const double GlowFade = 0.25;

        /// <summary>Brightness and color for the time of day (minutes).</summary>
        public static LightTarget TargetAt(double time, SimSchedule schedule, PluginSettings settings)
        {
            var target = RawTargetAt(time, schedule, settings);
            CurveSmoothing.Apply(ref target, time, schedule, settings);
            return target;
        }

        /// <summary>Without the smoothing.</summary>
        internal static LightTarget RawTargetAt(double time, SimSchedule schedule, PluginSettings settings)
        {
            var target = DaylightCurve.Target(time, schedule, settings.NightBrightness, settings.DayBrightness, settings.MinimumBrightness);
            Apply(ref target, time, schedule, settings);
            return target;
        }

        /// <summary>Adds the color for the time of day (minutes) to the target.</summary>
        public static void Apply(ref LightTarget target, double time, SimSchedule schedule, PluginSettings settings)
        {
            var noDay = schedule.SunriseMinutes == schedule.SunsetMinutes;
            target.Mirek = noDay ? NightMirek(schedule, settings) : WhiteMirek(time, schedule, settings);
            if (noDay) { return; }
            if (!NightGlow.IsUsed(schedule, settings))
            {
                ApplyGlow(ref target, time, schedule, settings);
                return;
            }

            var night = NightGlow.At(time, schedule, settings);
            double brightness;
            if (night.IsActive)
            {
                target.Glow = night.Strength;
                target.GlowColor = night.Color;
                var lowest = Math.Min(settings.MinimumBrightness, target.Brightness);
                brightness = night.Level > 0 ? Mix(lowest, target.Brightness, night.Level) : 0;
            }
            else
            {
                ApplyGlow(ref target, time, schedule, settings);
                brightness = target.ColorBrightness;
            }
            target.Brightness = WithoutNight(target.Brightness, time, schedule, settings);
            target.BoostedBrightness = brightness;
        }

        /// <summary>Brightness of the lights that do not show the night glow: they are off at night.</summary>
        internal static double WithoutNight(double brightness, double time, SimSchedule schedule, PluginSettings settings)
        {
            return Math.Min(brightness, DaylightCurve.Target(time, schedule, 0, settings.DayBrightness, settings.MinimumBrightness).Brightness);
        }

        /// <summary>Sunrise and sunset glow.</summary>
        private static void ApplyGlow(ref LightTarget target, double time, SimSchedule schedule, PluginSettings settings)
        {
            var sunrise = Phase.Sunrise(time, schedule, settings);
            var sunset = Phase.Sunset(time, schedule, settings);
            // If both overlap, the stronger one is shown.
            var morning = sunrise.Strength > sunset.Strength;
            var glow = morning ? sunrise : sunset;
            target.Glow = glow.Strength;
            if (target.Glow <= 0) { return; }
            // The colors merge while the glow is at its full strength.
            var shape = new GlowShape(morning ? settings.SunriseGlowBias : settings.SunsetGlowBias);
            var share = Smooth(Limit((glow.Share - shape.ChangeStart) / (shape.ChangeEnd - shape.ChangeStart)));
            target.GlowColor = morning
                ? ColorMath.FromHex(settings.SunriseGlowStartColor).Towards(ColorMath.FromHex(settings.SunriseGlowColor), share)
                : ColorMath.FromHex(settings.SunsetGlowStartColor).Towards(ColorMath.FromHex(settings.SunsetGlowColor), share);

            // In the dark, only the glow is on, at the brightness with which the daylight begins.
            var brightness = target.IsOff ? Math.Min(settings.MinimumBrightness, settings.DayBrightness) : target.Brightness;
            // The bias has no influence on the boost, which always fades in and out, so that nothing jumps, and never exceeds the brightness of the day.
            var hasBoost = morning ? settings.SunriseBoostEnabled : settings.SunsetBoostEnabled;
            var factor = hasBoost ? Mix(1, morning ? settings.SunriseBoost : settings.SunsetBoost, FadeIn(glow.Share, GlowFade) * FadeOut(glow.Share, GlowFade)) : 1;
            if (hasBoost || target.IsOff) { target.BoostedBrightness = Math.Min(settings.DayBrightness, brightness * factor); }
        }

        /// <summary>The glow is switched on and takes some time.</summary>
        internal static bool Shows(bool sunset, SimSchedule schedule, PluginSettings settings)
        {
            return sunset ? settings.SunsetGlow && schedule.SunsetGlowStartOffset < schedule.SunsetGlowEndOffset
                : settings.SunriseGlow && schedule.SunriseGlowStartOffset < schedule.SunriseGlowEndOffset;
        }

        /// <summary>
        /// Minutes relative to sunrise or sunset. If the lights are off at night, a glow whose limit is still in the daylight lasts until the lights go off or
        /// begins when they go on.
        /// </summary>
        private static void Range(bool sunset, SimSchedule schedule, PluginSettings settings, out int start, out int end)
        {
            start = sunset ? schedule.SunsetGlowStartOffset : schedule.SunriseGlowStartOffset;
            end = sunset ? schedule.SunsetGlowEndOffset : schedule.SunriseGlowEndOffset;
            if (settings.IsLitAtNight) { return; }
            if (sunset) { end = Math.Max(end, DaylightCurve.TwilightMinutes(schedule, false)); }
            else { start = Math.Min(start, -DaylightCurve.TwilightMinutes(schedule, true)); }
        }

        /// <summary>Time at which the start color has changed halfway into the end color; null if the glow takes no time.</summary>
        internal static int? ChangeTime(bool sunset, SimSchedule schedule, PluginSettings settings)
        {
            var hasTime = sunset ? schedule.SunsetGlowStartOffset < schedule.SunsetGlowEndOffset : schedule.SunriseGlowStartOffset < schedule.SunriseGlowEndOffset;
            if (!hasTime || schedule.SunriseMinutes == schedule.SunsetMinutes) { return null; }
            int start, end;
            Range(sunset, schedule, settings, out start, out end);
            var bias = sunset ? settings.SunsetGlowBias : settings.SunriseGlowBias;
            return (sunset ? schedule.SunsetMinutes : schedule.SunriseMinutes) + start + (int)Math.Round((end - start) * bias / 100.0);
        }

        /// <summary>The color lights show a sunrise or sunset glow at this time, or the night glow changes.</summary>
        public static bool HasGlow(double time, SimSchedule schedule, PluginSettings settings)
        {
            return settings.ColorEnabled && schedule.UseColor && schedule.SunriseMinutes != schedule.SunsetMinutes
                && (Phase.Sunrise(time, schedule, settings).Strength > 0 || Phase.Sunset(time, schedule, settings).Strength > 0 || NightGlow.At(time, schedule, settings).Changes);
        }

        /// <summary>State of one glow at a certain time.</summary>
        private struct Phase
        {
            /// <summary>Elapsed share of the glow.</summary>
            public double Share;
            /// <summary>From 0 (only white) to 1 (only the color).</summary>
            public double Strength;

            /// <summary>
            /// If the lights are off at night, the glow begins directly with the start color: at its start or, if it is already light
            /// then, when the lights go on. A night glow changes into the start color itself. A glow of 0 minutes is not shown.
            /// </summary>
            public static Phase Sunrise(double time, SimSchedule schedule, PluginSettings settings)
            {
                if (!Shows(false, schedule, settings)) { return new Phase(); }
                int start, end;
                Range(false, schedule, settings, out start, out end);
                var shape = new GlowShape(settings.SunriseGlowBias);
                var share = Passed(time, schedule.SunriseMinutes, start, end);
                var isDirect = !settings.IsLitAtNight || NightGlow.HasNight(schedule, settings);
                return share >= 1 ? new Phase() : new Phase { Share = share, Strength = (isDirect ? 1 : FadeIn(share, shape.FadeIn)) * FadeOut(share, shape.FadeOut) };
            }

            /// <summary>Accordingly, a glow around sunset lasts until its end or, if it is still light then, until the lights go off.</summary>
            public static Phase Sunset(double time, SimSchedule schedule, PluginSettings settings)
            {
                if (!Shows(true, schedule, settings)) { return new Phase(); }
                int start, end;
                Range(true, schedule, settings, out start, out end);
                var shape = new GlowShape(settings.SunsetGlowBias);
                var share = Passed(time, schedule.SunsetMinutes, start, end);
                var isDirect = !settings.IsLitAtNight || NightGlow.HasNight(schedule, settings);
                return share >= 1 ? new Phase() : new Phase { Share = share, Strength = FadeIn(share, shape.FadeIn) * (isDirect ? 1 : FadeOut(share, shape.FadeOut)) };
            }

            /// <summary>1 or more outside of the glow.</summary>
            private static double Passed(double time, int sun, int start, int end)
            {
                var passed = ((time - sun - start) % ClockTime.MinutesPerDay + 2 * ClockTime.MinutesPerDay) % ClockTime.MinutesPerDay;
                return passed / (end - start);
            }
        }

        /// <summary>
        /// Parts of a glow as shares of its time. The bias moves the change of the color; the fade on the side with less time gets shorter, so that both
        /// colors are always fully visible.
        /// </summary>
        internal struct GlowShape
        {
            public readonly double FadeIn, ChangeStart, ChangeEnd, FadeOut;

            /// <param name="bias">Middle of the change in percent.</param>
            public GlowShape(int bias)
            {
                var middle = bias / 100.0;
                var half = Math.Min(middle, 1 - middle) / 2;
                ChangeStart = middle - half;
                ChangeEnd = middle + half;
                FadeIn = Math.Min(GlowFade, middle / 2);
                FadeOut = Math.Min(GlowFade, (1 - middle) / 2);
            }
        }

        private static double FadeIn(double share, double length)
        {
            return Smooth(Limit(share / length));
        }

        private static double FadeOut(double share, double length)
        {
            return Smooth(Limit((1 - share) / length));
        }

        /// <summary>White of the night; without effect while the lights are off or show the night glow.</summary>
        private static double NightMirek(SimSchedule schedule, PluginSettings settings)
        {
            return ColorMath.Mirek(settings.IsLitAtNight && !NightGlow.IsUsed(schedule, settings) ? settings.NightKelvin : settings.LowSunKelvin);
        }

        /// <summary>
        /// White by the height of the sun. While a glow is switched on, its side towards the day has the white of the low sun, so
        /// that it merges into a warm white; the way to noon is shortened accordingly. Its side towards the night has the white of
        /// the night: the change is hidden behind the color.
        /// </summary>
        private static double WhiteMirek(double time, SimSchedule schedule, PluginSettings settings)
        {
            const double midnight = ClockTime.MinutesPerDay / 2;
            var dayLength = (schedule.SunsetMinutes - schedule.SunriseMinutes + ClockTime.MinutesPerDay) % ClockTime.MinutesPerDay;
            // All values are distances to noon in minutes.
            var sun = dayLength / 2.0;
            var noon = schedule.SunriseMinutes + sun;
            var distance = Math.Abs(((time - noon) % ClockTime.MinutesPerDay + ClockTime.MinutesPerDay + midnight) % ClockTime.MinutesPerDay - midnight);
            double inner = sun, outer = sun;
            var glow = false;
            if (DaylightCurve.IsMorning(time, schedule))
            {
                if (settings.SunriseGlow) { glow = true; inner = sun - schedule.SunriseGlowEndOffset; outer = sun - schedule.SunriseGlowStartOffset; }
            }
            else if (settings.SunsetGlow) { glow = true; inner = sun + schedule.SunsetGlowStartOffset; outer = sun + schedule.SunsetGlowEndOffset; }
            // Some time remains for the change to the day.
            inner = Math.Min(sun, Math.Max(MinWhiteChange, inner));
            outer = Math.Max(sun, Math.Min(midnight - MinWhiteChange, outer));

            double low = ColorMath.Mirek(settings.LowSunKelvin), night = NightMirek(schedule, settings);
            if (distance < inner)
            {
                var elevation = DaylightCurve.Elevation(noon + distance * sun / inner, schedule.SunriseMinutes, schedule.SunsetMinutes);
                return Mix(low, ColorMath.Mirek(settings.DayKelvin), Limit(elevation / DayElevation));
            }
            if (glow && outer > inner)
            {
                var share = (distance - inner) / (outer - inner);
                return Mix(low, night, Smooth(Limit((share - GlowFade) / (1 - 2 * GlowFade))));
            }
            var below = DaylightCurve.Elevation(DaylightCurve.NaturalTime(time, schedule), schedule.SunriseMinutes, schedule.SunsetMinutes);
            return distance <= sun ? low : Mix(low, night, Limit(below / DaylightCurve.DarkElevation));
        }

        private static double Mix(double from, double to, double share)
        {
            return from + (to - from) * share;
        }

        internal static double Limit(double share)
        {
            return Math.Max(0, Math.Min(1, share));
        }

        /// <summary>Starts and ends gently.</summary>
        internal static double Smooth(double share)
        {
            return share * share * (3 - 2 * share);
        }
    }
}
