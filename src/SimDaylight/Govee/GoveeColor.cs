using System;

namespace User.SimDaylightPlugin.Govee
{
    /// <summary>A color or a white tone, as a Govee light gets it in one command.</summary>
    public struct GoveeColor
    {
        /// <summary>Below, the lights show no warmer white (measured with a H6008): it is imitated with a color.</summary>
        internal const int MinKelvin = 2700;

        public GoveeColor(int red, int green, int blue, int kelvin) : this()
        {
            Red = red;
            Green = green;
            Blue = blue;
            Kelvin = kelvin;
        }

        public int Red { get; private set; }
        public int Green { get; private set; }
        public int Blue { get; private set; }
        /// <summary>0 for a color.</summary>
        public int Kelvin { get; private set; }

        public static GoveeColor White(int kelvin)
        {
            return new GoveeColor(0, 0, 0, kelvin);
        }

        /// <summary>White and glow mixed.</summary>
        /// <param name="glow">Share of the glow from 0 (only white) to 1.</param>
        /// <param name="exponent">Correction of the glow; the imitated white looks right without it.</param>
        public static GoveeColor For(double mirek, double glow, Xy glowColor, double exponent = 1)
        {
            var kelvin = ColorMath.Mirek(mirek);
            if (glow < 0.001 && kelvin >= MinKelvin) { return White((int)Math.Round(kelvin / 10) * 10); }
            double red, green, blue;
            BlackBody(kelvin, out red, out green, out blue);
            byte r, g, b;
            ColorMath.ToRgb(glowColor, out r, out g, out b);
            r = Power(r, exponent);
            g = Power(g, exponent);
            b = Power(b, exponent);
            return glow < 0.001 ? new GoveeColor(Round(red), Round(green), Round(blue), 0) : new GoveeColor(Mix(red, r, glow), Mix(green, g, glow), Mix(blue, b, glow), 0);
        }

        /// <summary>The reverse of the correction: the color a light shows with these values.</summary>
        public static Xy ToXy(int red, int green, int blue, double exponent)
        {
            return ColorMath.FromRgb(Power(red, 1 / exponent), Power(green, 1 / exponent), Power(blue, 1 / exponent));
        }

        private static byte Power(int value, double exponent)
        {
            return (byte)Math.Round(255 * Math.Pow(value / 255.0, exponent));
        }

        /// <summary>Screen color of a black body (approximation by Tanner Helland). At 2000 K, it was preferred to the white of the light.</summary>
        private static void BlackBody(double kelvin, out double red, out double green, out double blue)
        {
            var t = Math.Max(1500, Math.Min(6500, kelvin)) / 100;
            red = 255;
            green = Limit(99.4708025861 * Math.Log(t) - 161.1195681661);
            blue = t <= 19 ? 0 : Limit(138.5177312231 * Math.Log(t - 10) - 305.0447927307);
        }

        private static double Limit(double value)
        {
            return Math.Max(0, Math.Min(255, value));
        }

        private static int Mix(double from, double to, double share)
        {
            return Round(from + (to - from) * share);
        }

        private static int Round(double value)
        {
            return (int)Math.Round(value);
        }

        /// <summary>The difference may be visible.</summary>
        public bool Differs(GoveeColor other, int channels, int kelvin)
        {
            if (Kelvin > 0 != other.Kelvin > 0) { return true; }
            return Kelvin > 0
                ? Math.Abs(Kelvin - other.Kelvin) > kelvin
                : Math.Max(Math.Abs(Red - other.Red), Math.Max(Math.Abs(Green - other.Green), Math.Abs(Blue - other.Blue))) > channels;
        }
    }
}
