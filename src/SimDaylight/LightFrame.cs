using System;

namespace User.SimDaylightPlugin
{
    /// <summary>
    /// Color shown steadily by the color lights while it is being chosen or tested. During the calibration, all controlled lights show it or a white with
    /// their maximum brightness.
    /// </summary>
    public sealed class ColorPreview
    {
        private const int MinBrightness = 30;
        /// <summary>Lights without colors go off and on in this time during the calibration.</summary>
        public const int SwitchFadeMs = 500;

        /// <param name="isMenu">Shown exactly as in the menu, with its brightness.</param>
        public ColorPreview(Xy color, bool isMenu = false)
        {
            Color = color;
            IsMenu = isMenu;
        }

        public static ColorPreview Calibration(Xy color)
        {
            return new ColorPreview(color) { IsCalibration = true };
        }

        public static ColorPreview Calibration(int kelvin)
        {
            return new ColorPreview(ColorMath.FromKelvin(kelvin)) { IsCalibration = true, Kelvin = kelvin };
        }

        public Xy Color { get; private set; }
        public bool IsMenu { get; private set; }
        public bool IsCalibration { get; private set; }
        /// <summary>0 for a color.</summary>
        public int Kelvin { get; private set; }

        /// <summary>For lights that show no colors, there is always a white.</summary>
        public LightTarget Target
        {
            get { return new LightTarget { Mirek = ColorMath.Mirek(Kelvin > 0 ? Kelvin : 4000), Glow = Kelvin > 0 ? 0 : 1, GlowColor = Color }; }
        }

        /// <param name="usesColor">The light shows the colors of the plugin.</param>
        public bool Includes(bool usesColor)
        {
            return usesColor || IsCalibration;
        }

        /// <summary>A light that cannot show the color would only disturb the comparison: it is off until a white is chosen.</summary>
        /// <param name="showsColor">The light can show the color and is allowed to.</param>
        public bool IsDark(bool showsColor)
        {
            return IsCalibration && Kelvin == 0 && !showsColor;
        }

        public bool IsSame(ColorPreview other)
        {
            return IsCalibration == other.IsCalibration && Kelvin == other.Kelvin && !Color.Differs(other.Color, 0.0005);
        }

        public double Brightness(PluginSettings settings)
        {
            return IsCalibration ? 100 : IsMenu ? settings.IdleBrightness : Math.Max(MinBrightness, settings.IdleBrightness);
        }
    }

    /// <summary>What the lights are supposed to do at one moment. It is the same for all systems (Hue, Govee), which only differ in how they do it.</summary>
    public sealed class LightFrame
    {
        public ControlMode Mode;
        /// <summary>Time of the simulation or of the running test in minutes.</summary>
        public double? Time;
        public SimSchedule Schedule;
        /// <summary>The running test; null if there is none.</summary>
        public LightTest Test;
        /// <summary>Has priority for the color lights; null if there is none.</summary>
        public ColorPreview Preview;
        /// <summary>The lights follow the simulation or a test.</summary>
        public bool IsActive;

        public bool UsesColor(PluginSettings settings)
        {
            return settings.ColorEnabled && Schedule != null && Schedule.UseColor;
        }

        /// <summary>The mode is delayed a little; the last value is kept while the time is missing for a moment.</summary>
        public bool HasTarget { get { return Mode != ControlMode.Driving || (Time.HasValue && Schedule != null); } }

        /// <param name="withColor">At least one light uses the color control.</param>
        public LightTarget Target(PluginSettings settings, bool withColor)
        {
            var followsDaylight = Mode == ControlMode.Driving;
            var target = followsDaylight
                ? DaylightCurve.Target(Time.Value, Schedule, settings.NightBrightness, settings.DayBrightness, settings.MinimumBrightness)
                : new LightTarget { Brightness = settings.IdleBrightness };
            if (withColor)
            {
                if (followsDaylight) { ColorCurve.Apply(ref target, Time.Value, Schedule, settings); }
                else { target.Mirek = ColorMath.Mirek(settings.IdleKelvin); }
                // On track without a time of day, the white tone stays.
                if (Mode == ControlMode.Idle && settings.MenuGlow)
                {
                    target.Glow = 1;
                    target.GlowColor = ColorMath.FromHex(settings.MenuGlowColor);
                }
            }
            // Lights without the color control are off at night, too, even if this system has no other ones.
            else if (followsDaylight && NightGlow.IsUsed(Schedule, settings)) { target.Brightness = ColorCurve.WithoutNight(target.Brightness, Time.Value, Schedule, settings); }
            if (followsDaylight) { CurveSmoothing.Apply(ref target, Time.Value, Schedule, settings); }
            return target;
        }
    }
}
