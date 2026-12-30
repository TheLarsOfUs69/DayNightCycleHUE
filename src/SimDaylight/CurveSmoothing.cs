using System;
using System.Collections.Generic;
using System.Linq;

namespace User.SimDaylightPlugin
{
    /// <summary>
    /// Rounds the corners of the brightness curves, e.g. where a boost begins or ends. Only the surroundings of a corner change, and only upwards. The times
    /// at which the lights go on and off stay the same.
    /// </summary>
    internal static class CurveSmoothing
    {
        private const int Day = ClockTime.MinutesPerDay;
        /// <summary>Minutes on both sides of a corner that take part, by the level.</summary>
        private static readonly int[] Reach = { 0, 15, 25 };
        /// <summary>Minutes before and after a point whose slopes are compared.</summary>
        internal const int SlopeMinutes = 5;
        /// <summary>Change of the slope in percent per minute from which a corner is smoothed, and from which it is smoothed completely.</summary>
        private const double SmallCorner = 0.25, FullCorner = 0.75;
        private const int CacheSize = 4;

        private sealed class Entry
        {
            public double[] Key;
            /// <summary>Additional brightness for each minute of the day.</summary>
            public double[] Others, Colors;
        }

        /// <summary>The control and the chart may need different simulations at the same time.</summary>
        private static readonly List<Entry> Cache = new List<Entry>();

        public static void Apply(ref LightTarget target, double time, SimSchedule schedule, PluginSettings settings)
        {
            if (settings.CurveSmoothing <= 0 || schedule.SunriseMinutes == schedule.SunsetMinutes) { return; }
            var entry = Get(schedule, settings);
            var highest = Highest(settings);
            var color = target.ColorBrightness;
            if (!target.IsColorOff) { color = Raise(color, At(entry.Colors, time), highest); }
            if (!target.IsOff) { target.Brightness = Raise(target.Brightness, At(entry.Others, time), highest); }
            if (color > target.Brightness) { target.BoostedBrightness = color; }
        }

        private static double Highest(PluginSettings settings)
        {
            return Math.Max(settings.DayBrightness, settings.NightBrightness);
        }

        private static double Raise(double brightness, double more, double highest)
        {
            return Math.Max(brightness, Math.Min(highest, brightness + more));
        }

        private static double At(double[] values, double time)
        {
            var minute = Math.Floor(time);
            var share = time - minute;
            var i = Wrap((int)minute);
            return values[i] * (1 - share) + values[Wrap(i + 1)] * share;
        }

        private static Entry Get(SimSchedule schedule, PluginSettings settings)
        {
            // Everything that has an influence on the brightness
            var key = new double[]
            {
                settings.CurveSmoothing, settings.DayBrightness, settings.NightBrightness, settings.MinimumBrightness,
                settings.SunriseGlow ? 1 : 0, settings.SunsetGlow ? 1 : 0, settings.SunriseBoostEnabled ? settings.SunriseBoost : 0, settings.SunsetBoostEnabled ? settings.SunsetBoost : 0,
                schedule.SunriseMinutes, schedule.SunsetMinutes, schedule.SunriseGlowStartOffset, schedule.SunriseGlowEndOffset, schedule.SunsetGlowStartOffset, schedule.SunsetGlowEndOffset,
                schedule.RampUp, schedule.RampDown, schedule.DawnMinutes, schedule.DuskMinutes,
                !NightGlow.IsUsed(schedule, settings) ? 0 : settings.NightGlowGradient ? 1 + (settings.NightGlowStartOff ? 2 : 0) + (settings.NightGlowMiddleOff ? 4 : 0) + (settings.NightGlowEndOff ? 8 : 0) : -1,
                settings.NightGlowBiasStart, settings.NightGlowBiasEnd
            };
            lock (Cache)
            {
                var entry = Cache.FirstOrDefault(e => e.Key.SequenceEqual(key));
                if (entry != null) { return entry; }
                var day = Enumerable.Range(0, Day).Select(t => ColorCurve.RawTargetAt(t, schedule, settings)).ToList();
                var lowest = Math.Min(settings.MinimumBrightness, Highest(settings));
                entry = new Entry
                {
                    Key = key,
                    Others = Additional(day.Select(x => x.IsOff ? 0 : x.Brightness).ToArray(), lowest, settings),
                    Colors = Additional(day.Select(x => x.IsColorOff ? 0 : x.ColorBrightness).ToArray(), lowest, settings)
                };
                if (Cache.Count >= CacheSize) { Cache.RemoveAt(0); }
                Cache.Add(entry);
                return entry;
            }
        }

        private static double[] Additional(double[] curve, double lowest, PluginSettings settings)
        {
            var reach = Reach[settings.CurveSmoothing];
            var scale = Highest(settings) / 100;
            // While the lights are off, the curve continues at the lowest brightness: switching on and off is no corner.
            var filled = curve.Select(v => v > 0 ? v : lowest).ToArray();
            var corners = new double[Day];
            for (var t = 0; t < Day; t++)
            {
                double before = curve[Wrap(t - SlopeMinutes)], after = curve[Wrap(t + SlopeMinutes)];
                if (scale <= 0 || curve[t] <= 0 || before <= 0 || after <= 0) { continue; }
                var change = Math.Abs(after - 2 * curve[t] + before) / SlopeMinutes / scale;
                corners[t] = Math.Max(0, Math.Min(1, (change - SmallCorner) / (FullCorner - SmallCorner)));
            }
            // An average over the highest values within its reach is smooth and never below the curve.
            double[] smooth = Average(Widened(filled, reach), reach), share = Average(Widened(corners, reach), reach);
            return Enumerable.Range(0, Day).Select(t => Math.Max(0, share[t] * (smooth[t] - filled[t]))).ToArray();
        }

        private static double[] Widened(double[] values, int reach)
        {
            return Enumerable.Range(0, Day).Select(t => Enumerable.Range(t - reach, 2 * reach + 1).Max(i => values[Wrap(i)])).ToArray();
        }

        /// <summary>The weights decrease gently to 0 at both ends.</summary>
        private static double[] Average(double[] values, int reach)
        {
            var weights = Enumerable.Range(-reach, 2 * reach + 1).Select(i => 1 + Math.Cos(Math.PI * i / (reach + 1))).ToArray();
            var sum = weights.Sum();
            return Enumerable.Range(0, Day).Select(t => weights.Select((w, i) => w * values[Wrap(t - reach + i)]).Sum() / sum).ToArray();
        }

        private static int Wrap(int minute)
        {
            return (minute % Day + Day) % Day;
        }
    }
}