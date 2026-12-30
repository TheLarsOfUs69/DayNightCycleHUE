using System;

namespace User.SimDaylightPlugin
{
    /// <summary>
    /// Colors of the night for the color lights: one for the whole night, or three that merge into each other. Each of the three can be replaced by darkness.
    /// The night lies between the end of the sunset glow and the start of the sunrise glow; without a glow, the dusk or the dawn is its limit.
    /// All other lights are off at night while it is used.
    /// </summary>
    internal struct NightGlow
    {
        /// <summary>Longest share of the night in which its color changes to or from the color of the glow beside it.</summary>
        private const double MaxFade = 0.1;

        /// <summary>The night has a color or is intentionally dark at this time.</summary>
        public bool IsActive;
        public Xy Color;
        /// <summary>From 0 (white) to 1 (only the color).</summary>
        public double Strength;
        /// <summary>From 0 (off) to 1 (brightness of the night).</summary>
        public double Level;
        /// <summary>The lights change at the moment.</summary>
        public bool Changes;

        /// <summary>It is used for this simulation. At 0 % for the night, all lights are off anyway.</summary>
        public static bool IsUsed(SimSchedule schedule, PluginSettings settings)
        {
            return settings.ColorEnabled && schedule.UseColor && settings.IsNightGlowUsable && schedule.SunriseMinutes != schedule.SunsetMinutes;
        }

        /// <summary>One of the colors; the darkness has none.</summary>
        internal struct Part
        {
            public Xy Color;
            public bool IsDark;

            public Part(string color, bool isDark = false)
            {
                Color = ColorMath.FromHex(color);
                IsDark = isDark;
            }
        }

        /// <summary>Colors at the start, in the middle and at the end.</summary>
        private static Part[] Parts(PluginSettings settings)
        {
            var middle = new Part(settings.NightGlowMiddleColor, settings.NightGlowGradient && settings.NightGlowMiddleOff);
            return settings.NightGlowGradient
                ? new[] { new Part(settings.NightGlowStartColor, settings.NightGlowStartOff), middle, new Part(settings.NightGlowEndColor, settings.NightGlowEndOff) }
                : new[] { middle, middle, middle };
        }

        /// <summary>Shares of the night: each change is centered at the value of its slider and leaves some time for the colors beside it.</summary>
        internal struct Shape
        {
            public readonly double FadeIn, FirstStart, FirstEnd, SecondStart, SecondEnd, FadeOut;

            public Shape(int first, int second)
            {
                double a = first / 100.0, b = second / 100.0;
                double firstHalf = Math.Min(a, b - a) / 4, secondHalf = Math.Min(1 - b, b - a) / 4;
                FirstStart = a - firstHalf;
                FirstEnd = a + firstHalf;
                SecondStart = b - secondHalf;
                SecondEnd = b + secondHalf;
                FadeIn = Math.Min(MaxFade, FirstStart / 2);
                FadeOut = Math.Min(MaxFade, (1 - SecondEnd) / 2);
            }
        }

        /// <summary>Beginning of the night in minutes since midnight and its length; not positive if there is no time left for it.</summary>
        public static void Range(SimSchedule schedule, PluginSettings settings, out int start, out int length)
        {
            var dayLength = (schedule.SunsetMinutes - schedule.SunriseMinutes + ClockTime.MinutesPerDay) % ClockTime.MinutesPerDay;
            var from = ColorCurve.Shows(true, schedule, settings) ? schedule.SunsetGlowEndOffset : DaylightCurve.TwilightMinutes(schedule, false);
            var to = ClockTime.MinutesPerDay - dayLength + (ColorCurve.Shows(false, schedule, settings) ? schedule.SunriseGlowStartOffset : -DaylightCurve.TwilightMinutes(schedule, true));
            start = Wrap(schedule.SunsetMinutes + from);
            length = to - from;
        }

        /// <summary>The glows beside the night change directly into its color.</summary>
        public static bool HasNight(SimSchedule schedule, PluginSettings settings)
        {
            if (!IsUsed(schedule, settings)) { return false; }
            int start, length;
            Range(schedule, settings, out start, out length);
            return length > 0;
        }

        /// <summary>Times at which the colors have changed halfway; null without a night.</summary>
        public static int[] ChangeTimes(SimSchedule schedule, PluginSettings settings)
        {
            int start, length;
            Range(schedule, settings, out start, out length);
            if (length <= 0 || schedule.SunriseMinutes == schedule.SunsetMinutes) { return null; }
            Func<int, int> at = percent => Wrap(start + (int)Math.Round(length * percent / 100.0));
            return new[] { at(settings.NightGlowBiasStart), at(settings.NightGlowBiasEnd) };
        }

        public static NightGlow At(double time, SimSchedule schedule, PluginSettings settings)
        {
            if (!IsUsed(schedule, settings)) { return new NightGlow(); }
            int start, length;
            Range(schedule, settings, out start, out length);
            if (length <= 0) { return new NightGlow(); }
            var parts = Parts(settings);
            bool hasSunset = ColorCurve.Shows(true, schedule, settings), hasSunrise = ColorCurve.Shows(false, schedule, settings);

            var passed = Wrap(time - start);
            if (passed >= length)
            {
                // Without a glow, the white changes into the color during the dusk and back during the dawn.
                double dusk = DaylightCurve.TwilightMinutes(schedule, false), dawn = DaylightCurve.TwilightMinutes(schedule, true);
                if (!hasSunset && passed > ClockTime.MinutesPerDay - dusk) { return Twilight(parts[0], (passed - ClockTime.MinutesPerDay + dusk) / dusk); }
                if (!hasSunrise && passed - length < dawn) { return Twilight(parts[2], 1 - (passed - length) / dawn); }
                return new NightGlow();
            }

            var share = passed / length;
            var shape = new Shape(settings.NightGlowBiasStart, settings.NightGlowBiasEnd);
            if (share < shape.FadeIn) { return Between(hasSunset ? new Part(settings.SunsetGlowColor) : parts[0], parts[0], share / shape.FadeIn); }
            if (share > 1 - shape.FadeOut) { return Between(parts[2], hasSunrise ? new Part(settings.SunriseGlowStartColor) : parts[2], (share - 1 + shape.FadeOut) / shape.FadeOut); }
            return share < shape.FirstEnd
                ? Between(parts[0], parts[1], (share - shape.FirstStart) / (shape.FirstEnd - shape.FirstStart))
                : Between(parts[1], parts[2], (share - shape.SecondStart) / (shape.SecondEnd - shape.SecondStart));
        }

        /// <summary>The lights that begin or end the night in the dark follow the daylight like all others.</summary>
        private static NightGlow Twilight(Part part, double share)
        {
            return new NightGlow { IsActive = true, Color = part.Color, Strength = part.IsDark ? 0 : ColorCurve.Smooth(ColorCurve.Limit(share)), Level = part.IsDark ? 0 : 1, Changes = true };
        }

        /// <summary>A light goes off in its last color and on in its next one.</summary>
        private static NightGlow Between(Part from, Part to, double share)
        {
            share = ColorCurve.Smooth(ColorCurve.Limit(share));
            var night = new NightGlow { IsActive = true, Strength = 1 };
            night.Color = from.IsDark ? to.Color : to.IsDark ? from.Color : from.Color.Towards(to.Color, share);
            night.Level = from.IsDark ? (to.IsDark ? 0 : share) : to.IsDark ? 1 - share : 1;
            night.Changes = share > 0 && share < 1 && (from.IsDark != to.IsDark || !from.IsDark && from.Color.Differs(to.Color, 1e-6));
            return night;
        }

        private static double Wrap(double minutes)
        {
            return (minutes % ClockTime.MinutesPerDay + ClockTime.MinutesPerDay) % ClockTime.MinutesPerDay;
        }

        private static int Wrap(int minutes)
        {
            return (minutes % ClockTime.MinutesPerDay + ClockTime.MinutesPerDay) % ClockTime.MinutesPerDay;
        }
    }
}
