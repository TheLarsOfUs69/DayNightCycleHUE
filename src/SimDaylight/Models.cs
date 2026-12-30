using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace User.SimDaylightPlugin
{
    public abstract class NotifyBase : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string propertyName = null)
        {
            var changed = !EqualityComparer<T>.Default.Equals(field, value);
            field = value;
            // Always report, so that a text box shows the stored value again after an invalid input.
            Raise(propertyName);
            return changed;
        }

        protected void Raise(string propertyName)
        {
            var handler = PropertyChanged;
            if (handler != null) { handler(this, new PropertyChangedEventArgs(propertyName)); }
        }
    }

    /// <summary>Conversion between "HH:mm" and minutes since midnight.</summary>
    public static class ClockTime
    {
        public const int MinutesPerDay = 24 * 60;

        public static string Format(double minutes)
        {
            var total = ((int)Math.Floor(minutes) % MinutesPerDay + MinutesPerDay) % MinutesPerDay;
            return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", total / 60, total % 60);
        }

        /// <summary>Accepts "5", "5:30" and "05:30" ("." works as separator, too).</summary>
        public static bool TryParse(string text, out int minutes)
        {
            minutes = 0;
            var parts = (text ?? "").Trim().Replace('.', ':').Split(':');
            int hour;
            var minute = 0;
            if (parts.Length > 2
                || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out hour)
                || (parts.Length == 2 && !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minute))
                || hour > 23 || minute > 59)
            {
                return false;
            }
            minutes = hour * 60 + minute;
            return true;
        }
    }

    /// <summary>Switch, times and shape of the day of one simulation.</summary>
    public sealed class SimSchedule : NotifyBase
    {
        public const int DefaultSunrise = 5 * 60;
        public const int DefaultSunset = 20 * 60;
        public const double DefaultRamp = 1;
        public const double MaxRamp = 2;
        /// <summary>Limits of dawn and dusk; the sliders have the same ones.</summary>
        public const int MinTwilight = 5, MaxTwilight = 120;
        private const int HalfDay = ClockTime.MinutesPerDay / 2;

        private string _name = "";
        private int _sunriseMinutes = DefaultSunrise;
        private int _sunsetMinutes = DefaultSunset;
        private int _sunriseGlowStart = -30;
        private int _sunriseGlowEnd = 60;
        private int _sunsetGlowStart = -60;
        private int _sunsetGlowEnd = 30;
        private int _dawnMinutes;
        private int _duskMinutes;
        private double _rampUp = DefaultRamp;
        private double _rampDown = DefaultRamp;
        private bool _enabled;
        private bool _useColor = true;
        private bool _isActive;
        private bool _isLoading;

        /// <summary>SimHub's code of the simulation, e.g. "LMU".</summary>
        public string Simulation { get; set; } = "";

        public string Name { get { return _name; } set { Set(ref _name, value ?? ""); } }

        /// <summary>The lights are only controlled for simulations that are switched on.</summary>
        public bool Enabled { get { return _enabled; } set { Set(ref _enabled, value); } }

        /// <summary>The color is controlled, too, if the color control is switched on; otherwise the lights keep their color.</summary>
        public bool UseColor { get { return _useColor; } set { Set(ref _useColor, value); } }

        /// <summary>Sunrise as "HH:mm"; invalid input is ignored.</summary>
        public string Sunrise
        {
            get { return ClockTime.Format(_sunriseMinutes); }
            set
            {
                int m;
                if (!ClockTime.TryParse(value, out m)) { m = _sunriseMinutes; }
                KeepGlow(m - _sunriseMinutes, ref _sunriseGlowStart, ref _sunriseGlowEnd);
                Set(ref _sunriseMinutes, m);
                RaiseDependent();
            }
        }

        /// <summary>Sunset as "HH:mm"; invalid input is ignored.</summary>
        public string Sunset
        {
            get { return ClockTime.Format(_sunsetMinutes); }
            set
            {
                int m;
                if (!ClockTime.TryParse(value, out m)) { m = _sunsetMinutes; }
                KeepGlow(m - _sunsetMinutes, ref _sunsetGlowStart, ref _sunsetGlowEnd);
                Set(ref _sunsetMinutes, m);
                RaiseDependent();
            }
        }

        /// <summary>
        /// The glow keeps its times when sunrise or sunset is moved. Only if it would no longer contain them, its start or its end moves
        /// along, never both.
        /// </summary>
        /// <param name="moved">Minutes by which sunrise or sunset is moved; the shorter way counts, also over midnight.</param>
        private void KeepGlow(int moved, ref int start, ref int end)
        {
            // The stored values already belong to the stored sunrise and sunset.
            if (_isLoading) { return; }
            moved = Wrap(moved);
            start -= moved;
            end -= moved;
            Order(ref start, ref end);
        }

        [OnDeserializing]
        internal void OnLoading(StreamingContext context) { _isLoading = true; }

        [OnDeserialized]
        internal void OnLoaded(StreamingContext context) { _isLoading = false; }

        /// <summary>
        /// Beginning and end of the glow in minutes relative to sunrise or sunset: the start is never positive, the end never negative.
        /// This way, times after midnight are in the right order.
        /// </summary>
        public int SunriseGlowStartOffset { get { return _sunriseGlowStart; } set { _sunriseGlowStart = value; } }
        public int SunriseGlowEndOffset { get { return _sunriseGlowEnd; } set { _sunriseGlowEnd = value; } }
        public int SunsetGlowStartOffset { get { return _sunsetGlowStart; } set { _sunsetGlowStart = value; } }
        public int SunsetGlowEndOffset { get { return _sunsetGlowEnd; } set { _sunsetGlowEnd = value; } }

        /// <summary>As "HH:mm"; invalid input is ignored, and a start after or an end before sunrise or sunset is replaced by its time.</summary>
        [JsonIgnore]
        public string SunriseGlowStart
        {
            get { return ClockTime.Format(_sunriseMinutes + _sunriseGlowStart); }
            set { Set(ref _sunriseGlowStart, Math.Min(Offset(value, _sunriseMinutes, _sunriseGlowStart), 0)); }
        }

        [JsonIgnore]
        public string SunriseGlowEnd
        {
            get { return ClockTime.Format(_sunriseMinutes + _sunriseGlowEnd); }
            set { Set(ref _sunriseGlowEnd, Math.Max(Offset(value, _sunriseMinutes, _sunriseGlowEnd), 0)); }
        }

        [JsonIgnore]
        public string SunsetGlowStart
        {
            get { return ClockTime.Format(_sunsetMinutes + _sunsetGlowStart); }
            set { Set(ref _sunsetGlowStart, Math.Min(Offset(value, _sunsetMinutes, _sunsetGlowStart), 0)); }
        }

        [JsonIgnore]
        public string SunsetGlowEnd
        {
            get { return ClockTime.Format(_sunsetMinutes + _sunsetGlowEnd); }
            set { Set(ref _sunsetGlowEnd, Math.Max(Offset(value, _sunsetMinutes, _sunsetGlowEnd), 0)); }
        }

        private static int Offset(string time, int sun, int current)
        {
            int minutes;
            return ClockTime.TryParse(time, out minutes) ? Wrap(minutes - sun) : current;
        }

        /// <summary>Difference of two times by the shorter way, from -720 to 719.</summary>
        private static int Wrap(int minutes)
        {
            return (minutes + HalfDay + ClockTime.MinutesPerDay) % ClockTime.MinutesPerDay - HalfDay;
        }

        /// <summary>Minutes from the first light to sunrise and from sunset to darkness; 0: by the path of the sun, i.e. by the length of the day.</summary>
        public int DawnMinutes { get { return _dawnMinutes; } set { Set(ref _dawnMinutes, ValidTwilight(value)); Raise(nameof(Dawn)); } }
        public int DuskMinutes { get { return _duskMinutes; } set { Set(ref _duskMinutes, ValidTwilight(value)); Raise(nameof(Dusk)); } }

        /// <summary>For the sliders: the minutes that apply at the moment.</summary>
        [JsonIgnore] public int Dawn { get { return _dawnMinutes > 0 ? _dawnMinutes : DaylightCurve.TwilightMinutes(this, true); } set { DawnMinutes = value; } }
        [JsonIgnore] public int Dusk { get { return _duskMinutes > 0 ? _duskMinutes : DaylightCurve.TwilightMinutes(this, false); } set { DuskMinutes = value; } }

        private static int ValidTwilight(int value)
        {
            return value <= 0 ? 0 : Math.Max(MinTwilight, Math.Min(MaxTwilight, value));
        }

        /// <summary>Everything that depends on sunrise and sunset.</summary>
        private void RaiseDependent()
        {
            Raise(nameof(Dawn));
            Raise(nameof(Dusk));
            Raise(nameof(SunriseGlowStart));
            Raise(nameof(SunriseGlowEnd));
            Raise(nameof(SunsetGlowStart));
            Raise(nameof(SunsetGlowEnd));
        }

        /// <summary>Repairs values from a file edited by hand, and glows of older versions completely before or after sunrise or sunset.</summary>
        internal void Normalize()
        {
            Order(ref _sunriseGlowStart, ref _sunriseGlowEnd);
            Order(ref _sunsetGlowStart, ref _sunsetGlowEnd);
        }

        private static void Order(ref int start, ref int end)
        {
            start = Math.Max(-HalfDay, Math.Min(0, start));
            end = Math.Max(0, Math.Min(HalfDay - 1, end));
        }

        /// <summary>How quickly it gets bright in the morning: 0 (gentle) to 2 (quick), 1 is the natural course.</summary>
        public double RampUp
        {
            get { return _rampUp; }
            set { Set(ref _rampUp, ValidRamp(value)); Raise(nameof(RampUpText)); }
        }

        /// <summary>How quickly it gets dark in the evening: 0 (gentle) to 2 (quick), 1 is the natural course.</summary>
        public double RampDown
        {
            get { return _rampDown; }
            set { Set(ref _rampDown, ValidRamp(value)); Raise(nameof(RampDownText)); }
        }

        /// <summary>For the text box; accepts comma and point, invalid input is ignored.</summary>
        [JsonIgnore] public string RampUpText { get { return FormatRamp(_rampUp); } set { RampUp = ParseRamp(value, _rampUp); } }
        [JsonIgnore] public string RampDownText { get { return FormatRamp(_rampDown); } set { RampDown = ParseRamp(value, _rampDown); } }

        /// <summary>The language has changed and with it the decimal separator.</summary>
        internal void RefreshTexts()
        {
            Raise(nameof(RampUpText));
            Raise(nameof(RampDownText));
        }

        private static double ValidRamp(double value)
        {
            return double.IsNaN(value) ? DefaultRamp : Math.Round(Math.Max(0, Math.Min(MaxRamp, value)), 1, MidpointRounding.AwayFromZero);
        }

        private static string FormatRamp(double value)
        {
            return value.ToString("0.0", Loc.Culture);
        }

        internal static double ParseRamp(string text, double current)
        {
            double value;
            var number = (text ?? "").Trim().Replace(",", ".");
            return double.TryParse(number, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value)
                && !double.IsNaN(value) ? value : current;
        }

        [JsonIgnore] public int SunriseMinutes { get { return _sunriseMinutes; } }
        [JsonIgnore] public int SunsetMinutes { get { return _sunsetMinutes; } }

        /// <summary>Whether this simulation is the one selected in SimHub.</summary>
        [JsonIgnore] public bool IsActive { get { return _isActive; } set { Set(ref _isActive, value); } }

        /// <summary>Takes over everything except the simulation itself.</summary>
        internal void CopyFrom(SimSchedule other)
        {
            // They change the glow, so they come first.
            Sunrise = other.Sunrise;
            Sunset = other.Sunset;
            CopyGlow(other);
            DawnMinutes = other.DawnMinutes;
            DuskMinutes = other.DuskMinutes;
            RampUp = other.RampUp;
            RampDown = other.RampDown;
            UseColor = other.UseColor;
            Enabled = other.Enabled;
        }

        /// <summary>Default times and course; the switches are kept.</summary>
        public void Reset()
        {
            Sunrise = ClockTime.Format(DefaultSunrise);
            Sunset = ClockTime.Format(DefaultSunset);
            CopyGlow(new SimSchedule());
            DawnMinutes = 0;
            DuskMinutes = 0;
            RampUp = DefaultRamp;
            RampDown = DefaultRamp;
        }

        private void CopyGlow(SimSchedule other)
        {
            _sunriseGlowStart = other._sunriseGlowStart;
            _sunriseGlowEnd = other._sunriseGlowEnd;
            _sunsetGlowStart = other._sunsetGlowStart;
            _sunsetGlowEnd = other._sunsetGlowEnd;
            RaiseDependent();
        }
    }

    /// <summary>How many steps per second a Govee light gets during a fade; some models lag behind if there are too many.</summary>
    public enum GoveeSpeed { Slow, Normal, Fast }

    /// <summary>The light follows the daylight, is off during the control or is never switched.</summary>
    public enum GoveeUse { Control, SwitchOff, Ignore }

    /// <summary>A Govee light connected with the plugin. Its ID and address are never logged.</summary>
    public sealed class GoveeLamp : NotifyBase
    {
        private string _name = "";
        private GoveeUse _use = GoveeUse.Control;
        private bool _useColor = true;
        private GoveeSpeed _speed = GoveeSpeed.Normal;
        private int _maxBrightness = 100;

        public string Id { get; set; } = "";
        public string Model { get; set; } = "";
        /// <summary>Last known address; it is searched again if it is no longer correct.</summary>
        public string Address { get; set; } = "";
        /// <summary>The interface does not know the name of the Govee app, so the user can set one.</summary>
        public string Name { get { return _name; } set { Set(ref _name, value ?? ""); Raise(nameof(DisplayName)); } }
        public GoveeUse Use { get { return _use; } set { Set(ref _use, Enum.IsDefined(typeof(GoveeUse), value) ? value : GoveeUse.Control); } }
        [JsonIgnore] public bool IsControlled { get { return _use == GoveeUse.Control; } }
        /// <summary>Otherwise, the light is only dimmed.</summary>
        public bool UseColor { get { return _useColor; } set { Set(ref _useColor, value); } }
        public GoveeSpeed Speed { get { return _speed; } set { Set(ref _speed, Enum.IsDefined(typeof(GoveeSpeed), value) ? value : GoveeSpeed.Normal); } }

        /// <summary>In percent: all brightnesses of this light are reduced accordingly, so that it matches the others.</summary>
        public int MaxBrightness { get { return _maxBrightness; } set { Set(ref _maxBrightness, PluginSettings.ValidMaximum(value)); } }

        [JsonIgnore] public int StepsPerSecond { get { return _speed == GoveeSpeed.Slow ? 5 : _speed == GoveeSpeed.Fast ? 20 : 10; } }
        [JsonIgnore] public string ShortId { get { return Shorten(Id); } }
        /// <summary>Distinguishes several lights of the same model.</summary>
        [JsonIgnore] public string DefaultName { get { return (Model + " (" + ShortId + ")").Trim(); } }
        [JsonIgnore] public string DisplayName { get { return _name.Trim().Length > 0 ? _name.Trim() : DefaultName; } }

        /// <summary>The last characters, as the whole ID is private.</summary>
        internal static string Shorten(string id)
        {
            var text = (id ?? "").Replace(":", "");
            return text.Length > 4 ? text.Substring(text.Length - 4) : text;
        }
    }

    /// <summary>All settings of the plugin; stored as PluginsData\Common\SimDaylight.Settings.json.</summary>
    public sealed class PluginSettings : NotifyBase
    {
        public const int MaxRepeatCount = 10;
        public const int MinKelvin = 2000;
        public const int MaxKelvin = 6500;
        private const int DefaultDayKelvin = 5500;
        private const int DefaultLowSunKelvin = 2200;
        private const int DefaultNightKelvin = 2000;
        private const int DefaultIdleKelvin = 4000;
        public const double MinBoost = 1;
        public const double MaxBoost = 10;
        private const double DefaultBoost = 2;
        /// <summary>Lowest value for the maximum brightness of a light in percent; the slider has the same one.</summary>
        public const int MinMaximum = 10;
        /// <summary>Limits of the glow bias in percent, so that both colors are always fully reached; the slider has the same ones.</summary>
        public const int MinBias = 20, MaxBias = 80;
        /// <summary>Smallest distance of the two changes of the night glow from its ends and from each other in percent, so that every color is visible.</summary>
        public const int MinNightBias = 10, MinNightGap = 10;
        private const int DefaultNightBiasStart = 33, DefaultNightBiasEnd = 67;
        private const int DefaultBias = 50;
        private const int DefaultCorrection = 50;
        private const string DefaultSunriseStartColor = "#6E9BFF";
        private const string DefaultSunriseColor = "#FF8C69";
        private const string DefaultSunsetStartColor = "#FFA820";
        private const string DefaultSunsetColor = "#FF4A14";
        private const string DefaultNightStartColor = "#2828FF", DefaultNightMiddleColor = "#8C28FF", DefaultNightEndColor = "#2828FF";
        private const string DefaultMenuColor = "#3C6EFF";

        private bool _enabled;
        private string _bridgeIp = "";
        private string _roomId = "";
        private bool _wholeRoom = true;
        private int _dayBrightness = 100;
        private int _nightBrightness = 10;
        private int _idleBrightness = 60;
        private int _minimumBrightness = 5;
        private int _curveSmoothing;
        private int _intervalSeconds = 5;
        private int _commandFadeSeconds = 5;
        private double _transitionSeconds = 2;
        private bool _turnOnLights = true;
        private bool _switchOffOthers = true;
        private bool _repeatSwitching;
        private int _repeatCount = 2;
        private bool _colorEnabled;
        private int _dayKelvin = DefaultDayKelvin;
        private int _lowSunKelvin = DefaultLowSunKelvin;
        private int _nightKelvin = DefaultNightKelvin;
        private int _idleKelvin = DefaultIdleKelvin;
        private bool _sunriseGlow;
        private bool _sunsetGlow;
        private string _sunriseGlowStartColor = DefaultSunriseStartColor;
        private string _sunriseGlowColor = DefaultSunriseColor;
        private string _sunsetGlowStartColor = DefaultSunsetStartColor;
        private string _sunsetGlowColor = DefaultSunsetColor;
        private int _sunriseGlowBias = DefaultBias;
        private int _sunsetGlowBias = DefaultBias;
        private int _goveeCorrection = DefaultCorrection;
        private bool _nightGlow;
        private bool _nightGlowGradient = true;
        private string _nightGlowStartColor = DefaultNightStartColor;
        private string _nightGlowMiddleColor = DefaultNightMiddleColor;
        private string _nightGlowEndColor = DefaultNightEndColor;
        private bool _nightGlowStartOff;
        private bool _nightGlowMiddleOff;
        private bool _nightGlowEndOff;
        private int _nightGlowBiasStart = DefaultNightBiasStart;
        private int _nightGlowBiasEnd = DefaultNightBiasEnd;
        private bool _menuGlow;
        private string _menuGlowColor = DefaultMenuColor;
        private bool _sunriseBoostEnabled;
        private bool _sunsetBoostEnabled;
        private double _sunriseBoost = DefaultBoost;
        private double _sunsetBoost = DefaultBoost;

        /// <summary>Main switch.</summary>
        public bool Enabled { get { return _enabled; } set { Set(ref _enabled, value); } }

        public string BridgeIp { get { return _bridgeIp; } set { Set(ref _bridgeIp, (value ?? "").Trim()); } }
        public string BridgeId { get; set; } = "";
        public string BridgeName { get; set; } = "";
        /// <summary>SHA-256 of the bridge certificate, remembered when pairing.</summary>
        public string BridgeCertificate { get; set; } = "";
        /// <summary>Application key, encrypted for the Windows user. Never log it.</summary>
        public string ProtectedKey { get; set; } = "";

        /// <summary>Room or zone with all lights of the sim room; the only lights the plugin ever touches.</summary>
        public string RoomId { get { return _roomId; } set { Set(ref _roomId, value ?? ""); } }
        public string RoomName { get; set; } = "";
        public bool WholeRoom { get { return _wholeRoom; } set { Set(ref _wholeRoom, value); } }
        /// <summary>Lights to control if not the whole room is controlled. Replaced as a whole, never modified.</summary>
        public List<string> LightIds { get; set; } = new List<string>();
        /// <summary>The other lights of the room are off during the control.</summary>
        public bool SwitchOffOthers { get { return _switchOffOthers; } set { Set(ref _switchOffOthers, value); } }
        /// <summary>Devices without dimming (smart plugs) that are off during the control; all others are never switched.</summary>
        public List<string> PlugIds { get; set; } = new List<string>();

        /// <summary>Maximum brightness of single Hue lights in percent, all others have 100. Kept with another room. Replaced as a whole, never modified.</summary>
        public Dictionary<string, int> LightMaximums { get; set; } = new Dictionary<string, int>();

        internal int MaximumOf(string lightId)
        {
            int maximum;
            return LightMaximums.TryGetValue(lightId, out maximum) ? maximum : 100;
        }

        internal void SetMaximum(string lightId, int maximum)
        {
            var next = LightMaximums.Where(m => m.Key != lightId).ToDictionary(m => m.Key, m => m.Value);
            if (ValidMaximum(maximum) < 100) { next[lightId] = ValidMaximum(maximum); }
            LightMaximums = next;
            Raise(nameof(LightMaximums));
        }

        internal static int ValidMaximum(int value)
        {
            return Clamp(value, MinMaximum, 100);
        }

        /// <summary>A brightness reduced to the maximum of a light.</summary>
        internal static double Reduce(double brightness, int maximum)
        {
            return maximum >= 100 ? brightness : brightness * maximum / 100;
        }

        /// <summary>Connected Govee lights. Replaced as a whole, never modified.</summary>
        public List<GoveeLamp> GoveeLamps { get; set; } = new List<GoveeLamp>();

        /// <summary>How strongly the colors for Govee lights are corrected in percent, so that they do not look paler than those of the Hue lights.</summary>
        public int GoveeCorrection { get { return _goveeCorrection; } set { Set(ref _goveeCorrection, Clamp(value, 0, 100)); } }
        /// <summary>1: values of the screen unchanged; 2.2: the light uses them directly as its power.</summary>
        [JsonIgnore] public double GoveeExponent { get { return 1 + _goveeCorrection * 0.012; } }

        public int DayBrightness { get { return _dayBrightness; } set { Set(ref _dayBrightness, Clamp(value, 0, 100)); } }
        public int NightBrightness { get { return _nightBrightness; } set { Set(ref _nightBrightness, Clamp(value, 0, 100)); Raise(nameof(IsLitAtNight)); RaiseNight(); } }
        /// <summary>Otherwise the lights are off at night and its white tone has no effect.</summary>
        [JsonIgnore] public bool IsLitAtNight { get { return _nightBrightness > 0; } }
        public int IdleBrightness { get { return _idleBrightness; } set { Set(ref _idleBrightness, Clamp(value, 0, 100)); } }
        /// <summary>Below this value the lamps no longer get visibly darker.</summary>
        public int MinimumBrightness { get { return _minimumBrightness; } set { Set(ref _minimumBrightness, Clamp(value, 1, 20)); } }
        /// <summary>Corners of the brightness curve are rounded: 0 (off), 1 (normal) or 2 (strong). Other values are ignored.</summary>
        public int CurveSmoothing { get { return _curveSmoothing; } set { Set(ref _curveSmoothing, value >= 0 && value <= 2 ? value : _curveSmoothing); } }
        /// <summary>
        /// Distance of the commands while driving. Their fade may not be longer, as the next command would cut it short.
        /// A fade without a pause stays that way when the interval changes.
        /// </summary>
        public int IntervalSeconds
        {
            get { return _intervalSeconds; }
            set
            {
                var continuous = _commandFadeSeconds == _intervalSeconds;
                Set(ref _intervalSeconds, Clamp(value, 1, 60));
                CommandFadeSeconds = continuous ? _intervalSeconds : _commandFadeSeconds;
            }
        }

        /// <summary>Fade of each command while driving. Stored after the interval, which limits it.</summary>
        public int CommandFadeSeconds { get { return _commandFadeSeconds; } set { Set(ref _commandFadeSeconds, Clamp(value, 0, _intervalSeconds)); } }

        /// <summary>Fade of everything else: menu, pause and replay, start and end of the control. Independent of the interval. The stored name is the one of version 0.2.</summary>
        [JsonProperty("FadeSeconds")]
        public double TransitionSeconds
        {
            get { return _transitionSeconds; }
            set
            {
                var valid = double.IsNaN(value) ? 2 : Math.Round(value * 2, MidpointRounding.AwayFromZero) / 2;
                Set(ref _transitionSeconds, Math.Max(0, Math.Min(10, valid)));
                Raise(nameof(TransitionText));
            }
        }

        [JsonIgnore] public string TransitionText { get { return _transitionSeconds.ToString("0.0", Loc.Culture) + " s"; } }
        public bool TurnOnLights { get { return _turnOnLights; } set { Set(ref _turnOnLights, value); } }

        /// <summary>Repeat commands that switch on or off, for lights that sometimes miss one.</summary>
        public bool RepeatSwitching { get { return _repeatSwitching; } set { Set(ref _repeatSwitching, value); } }
        /// <summary>Number of additional commands.</summary>
        public int RepeatCount { get { return _repeatCount; } set { Set(ref _repeatCount, Clamp(value, 1, MaxRepeatCount)); } }

        /// <summary>Color control for all simulations that use it; if switched off, the lights are only dimmed.</summary>
        public bool ColorEnabled { get { return _colorEnabled; } set { Set(ref _colorEnabled, value); } }
        /// <summary>Lights that are only dimmed although they are capable of more. Replaced as a whole, never modified.</summary>
        public List<string> ColorExcludedIds { get; set; } = new List<string>();
        public int DayKelvin { get { return _dayKelvin; } set { Set(ref _dayKelvin, Clamp(value, MinKelvin, MaxKelvin)); } }
        /// <summary>White at sunrise and sunset.</summary>
        public int LowSunKelvin { get { return _lowSunKelvin; } set { Set(ref _lowSunKelvin, Clamp(value, MinKelvin, MaxKelvin)); } }
        public int NightKelvin { get { return _nightKelvin; } set { Set(ref _nightKelvin, Clamp(value, MinKelvin, MaxKelvin)); } }
        public int IdleKelvin { get { return _idleKelvin; } set { Set(ref _idleKelvin, Clamp(value, MinKelvin, MaxKelvin)); } }
        public bool SunriseGlow { get { return _sunriseGlow; } set { Set(ref _sunriseGlow, value); } }
        public bool SunsetGlow { get { return _sunsetGlow; } set { Set(ref _sunsetGlow, value); } }
        /// <summary>
        /// The glow changes from the start color to the other one, which is the only color of version 0.3 and keeps its name.
        /// As "#RRGGBB"; invalid values are ignored.
        /// </summary>
        public string SunriseGlowStartColor { get { return _sunriseGlowStartColor; } set { Set(ref _sunriseGlowStartColor, ValidColor(value, _sunriseGlowStartColor)); } }
        public string SunsetGlowStartColor { get { return _sunsetGlowStartColor; } set { Set(ref _sunsetGlowStartColor, ValidColor(value, _sunsetGlowStartColor)); } }
        public string SunriseGlowColor { get { return _sunriseGlowColor; } set { Set(ref _sunriseGlowColor, ValidColor(value, _sunriseGlowColor)); } }
        public string SunsetGlowColor { get { return _sunsetGlowColor; } set { Set(ref _sunsetGlowColor, ValidColor(value, _sunsetGlowColor)); } }

        /// <summary>Share of the glow in percent after which the start color has changed halfway into the end color.</summary>
        public int SunriseGlowBias { get { return _sunriseGlowBias; } set { Set(ref _sunriseGlowBias, Clamp(value, MinBias, MaxBias)); } }
        public int SunsetGlowBias { get { return _sunsetGlowBias; } set { Set(ref _sunsetGlowBias, Clamp(value, MinBias, MaxBias)); } }

        /// <summary>Color of the color lights at night instead of the white tone; all other lights are off then.</summary>
        public bool NightGlow { get { return _nightGlow; } set { Set(ref _nightGlow, value); RaiseNight(); } }
        /// <summary>Three colors that merge into each other; otherwise, the middle one is shown all night.</summary>
        public bool NightGlowGradient { get { return _nightGlowGradient; } set { Set(ref _nightGlowGradient, value); RaiseNight(); } }
        public string NightGlowStartColor { get { return _nightGlowStartColor; } set { Set(ref _nightGlowStartColor, ValidColor(value, _nightGlowStartColor)); } }
        public string NightGlowMiddleColor { get { return _nightGlowMiddleColor; } set { Set(ref _nightGlowMiddleColor, ValidColor(value, _nightGlowMiddleColor)); } }
        public string NightGlowEndColor { get { return _nightGlowEndColor; } set { Set(ref _nightGlowEndColor, ValidColor(value, _nightGlowEndColor)); } }
        /// <summary>The lights are off instead of showing this color; only with three colors.</summary>
        public bool NightGlowStartOff { get { return _nightGlowStartOff; } set { Set(ref _nightGlowStartOff, value); } }
        public bool NightGlowMiddleOff { get { return _nightGlowMiddleOff; } set { Set(ref _nightGlowMiddleOff, value); } }
        public bool NightGlowEndOff { get { return _nightGlowEndOff; } set { Set(ref _nightGlowEndOff, value); } }
        /// <summary>Shares of the night in percent after which the colors have changed halfway. The second one always keeps its distance, whatever is loaded first.</summary>
        public int NightGlowBiasStart
        {
            get { return _nightGlowBiasStart; }
            set
            {
                Set(ref _nightGlowBiasStart, Clamp(value, MinNightBias, 100 - MinNightBias - MinNightGap));
                Raise(nameof(NightGlowBiasEnd));
            }
        }
        public int NightGlowBiasEnd
        {
            get { return Math.Max(_nightGlowBiasEnd, _nightGlowBiasStart + MinNightGap); }
            set { Set(ref _nightGlowBiasEnd, Clamp(value, MinNightBias + MinNightGap, 100 - MinNightBias)); }
        }

        /// <summary>For the page: its settings have an effect.</summary>
        [JsonIgnore] public bool IsNightGlowUsable { get { return _nightGlow && IsLitAtNight; } }
        [JsonIgnore] public bool IsNightBiasUsable { get { return IsNightGlowUsable && _nightGlowGradient; } }
        /// <summary>Index in the bar with the number of colors: 1 or 3.</summary>
        [JsonIgnore] public int NightGlowSteps { get { return _nightGlowGradient ? 1 : 0; } set { if (value >= 0) { NightGlowGradient = value == 1; } } }

        private void RaiseNight()
        {
            Raise(nameof(IsNightGlowUsable));
            Raise(nameof(IsNightBiasUsable));
            Raise(nameof(NightGlowSteps));
        }

        /// <summary>Color in the menu, during a pause and in a replay instead of the white tone.</summary>
        public bool MenuGlow { get { return _menuGlow; } set { Set(ref _menuGlow, value); } }
        public string MenuGlowColor { get { return _menuGlowColor; } set { Set(ref _menuGlowColor, ValidColor(value, _menuGlowColor)); } }

        /// <summary>The lights that show the glow are brighter than calculated.</summary>
        public bool SunriseBoostEnabled { get { return _sunriseBoostEnabled; } set { Set(ref _sunriseBoostEnabled, value); } }
        public bool SunsetBoostEnabled { get { return _sunsetBoostEnabled; } set { Set(ref _sunsetBoostEnabled, value); } }
        /// <summary>Multiplier of the calculated brightness while the glow is strongest: 1 (unchanged) to 10.</summary>
        public double SunriseBoost { get { return _sunriseBoost; } set { Set(ref _sunriseBoost, ValidBoost(value)); Raise(nameof(SunriseBoostText)); } }
        public double SunsetBoost { get { return _sunsetBoost; } set { Set(ref _sunsetBoost, ValidBoost(value)); Raise(nameof(SunsetBoostText)); } }

        /// <summary>For the text box; accepts comma and point, invalid input is ignored.</summary>
        [JsonIgnore] public string SunriseBoostText { get { return FormatBoost(_sunriseBoost); } set { SunriseBoost = SimSchedule.ParseRamp(value, _sunriseBoost); } }
        [JsonIgnore] public string SunsetBoostText { get { return FormatBoost(_sunsetBoost); } set { SunsetBoost = SimSchedule.ParseRamp(value, _sunsetBoost); } }

        /// <summary>The language has changed and with it the decimal separator.</summary>
        internal void RefreshTexts()
        {
            Raise(nameof(SunriseBoostText));
            Raise(nameof(SunsetBoostText));
            Raise(nameof(TransitionText));
            foreach (var s in Simulations) { s.RefreshTexts(); }
        }

        private static double ValidBoost(double value)
        {
            return double.IsNaN(value) ? DefaultBoost : Math.Round(Math.Max(MinBoost, Math.Min(MaxBoost, value)), 1, MidpointRounding.AwayFromZero);
        }

        private static string FormatBoost(double value)
        {
            return value.ToString("0.0", Loc.Culture);
        }

        /// <summary>Default white tones, colors, biases and boosts; switches and lights are kept.</summary>
        public void ResetColors()
        {
            DayKelvin = DefaultDayKelvin;
            LowSunKelvin = DefaultLowSunKelvin;
            NightKelvin = DefaultNightKelvin;
            IdleKelvin = DefaultIdleKelvin;
            SunriseGlowStartColor = DefaultSunriseStartColor;
            SunriseGlowColor = DefaultSunriseColor;
            SunsetGlowStartColor = DefaultSunsetStartColor;
            SunsetGlowColor = DefaultSunsetColor;
            SunriseGlowBias = DefaultBias;
            SunsetGlowBias = DefaultBias;
            NightGlowGradient = true;
            NightGlowStartColor = DefaultNightStartColor;
            NightGlowMiddleColor = DefaultNightMiddleColor;
            NightGlowEndColor = DefaultNightEndColor;
            NightGlowStartOff = NightGlowMiddleOff = NightGlowEndOff = false;
            NightGlowBiasStart = DefaultNightBiasStart;
            NightGlowBiasEnd = DefaultNightBiasEnd;
            MenuGlowColor = DefaultMenuColor;
            SunriseBoost = DefaultBoost;
            SunsetBoost = DefaultBoost;
        }

        public ObservableCollection<SimSchedule> Simulations { get; set; } = new ObservableCollection<SimSchedule>();

        [JsonIgnore] public bool IsPaired { get { return BridgeIp.Length > 0 && !string.IsNullOrEmpty(ProtectedKey); } }

        /// <summary>At least one system has lights to control.</summary>
        [JsonIgnore] public bool IsConfigured { get { return IsHueConfigured || IsGoveeConfigured; } }

        [JsonIgnore] public bool IsGoveeConfigured { get { return GoveeLamps.Any(l => l.IsControlled); } }

        /// <summary>Bridge paired, room selected and at least one light to control.</summary>
        [JsonIgnore]
        public bool IsHueConfigured
        {
            get { return IsPaired && RoomId.Length > 0 && (WholeRoom || (LightIds != null && LightIds.Count > 0)); }
        }

        /// <summary>Repairs missing values after loading, e.g. from a file edited by hand.</summary>
        public void Normalize()
        {
            LightIds = CleanIds(LightIds);
            PlugIds = CleanIds(PlugIds);
            ColorExcludedIds = CleanIds(ColorExcludedIds);
            LightMaximums = (LightMaximums ?? new Dictionary<string, int>()).ToDictionary(m => m.Key, m => ValidMaximum(m.Value));
            GoveeLamps = (GoveeLamps ?? new List<GoveeLamp>()).Where(l => l != null && !string.IsNullOrWhiteSpace(l.Id)).GroupBy(l => l.Id).Select(g => g.First()).ToList();
            var valid = (Simulations ?? new ObservableCollection<SimSchedule>())
                .Where(s => s != null && !string.IsNullOrWhiteSpace(s.Simulation))
                .GroupBy(s => s.Simulation, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First());
            Simulations = new ObservableCollection<SimSchedule>(valid);
            foreach (var s in Simulations) { s.Normalize(); }
        }

        /// <summary>Another room or bridge: the selection no longer applies.</summary>
        public void SelectRoom(string id, string name)
        {
            RoomName = name;
            WholeRoom = true;
            LightIds = new List<string>();
            PlugIds = new List<string>();
            ColorExcludedIds = new List<string>();
            RoomId = id;
        }

        private static List<string> CleanIds(List<string> ids)
        {
            return (ids ?? new List<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
        }

        private static string ValidColor(string value, string current)
        {
            byte r, g, b;
            return ColorMath.TryParseHex(value, out r, out g, out b) ? value : current;
        }

        private static int Clamp(int value, int min, int max)
        {
            return Math.Max(min, Math.Min(max, value));
        }
    }

    /// <summary>Encrypts the application key so that only the current Windows user can read it.</summary>
    public static class KeyProtector
    {
        public static string Protect(string key)
        {
            return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
        }

        /// <summary>The key, or an empty string if it cannot be decrypted (e.g. copied from another PC).</summary>
        public static string Unprotect(string protectedKey)
        {
            if (string.IsNullOrEmpty(protectedKey)) { return ""; }
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedKey), null, DataProtectionScope.CurrentUser)); }
            catch (Exception ex) when (ex is CryptographicException || ex is FormatException) { return ""; }
        }
    }

    internal static class Log
    {
        public static void Info(string message)
        {
            try { SimHub.Logging.Current.Info("SimDaylight: " + message); } catch { }
        }

        public static void Warn(string message)
        {
            try { SimHub.Logging.Current.Warn("SimDaylight: " + message); } catch { }
        }

        public static void Error(string message)
        {
            try { SimHub.Logging.Current.Error("SimDaylight: " + message); } catch { }
        }
    }
}
