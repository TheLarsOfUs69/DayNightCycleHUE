using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace User.DayNightCycleHuePlugin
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

        private string _name = "";
        private int _sunriseMinutes = DefaultSunrise;
        private int _sunsetMinutes = DefaultSunset;
        private double _rampUp = DefaultRamp;
        private double _rampDown = DefaultRamp;
        private bool _enabled;
        private bool _isActive;

        /// <summary>SimHub's code of the simulation, e.g. "LMU".</summary>
        public string Simulation { get; set; } = "";

        public string Name { get { return _name; } set { Set(ref _name, value ?? ""); } }

        /// <summary>The lights are only controlled for simulations that are switched on.</summary>
        public bool Enabled { get { return _enabled; } set { Set(ref _enabled, value); } }

        /// <summary>Sunrise as "HH:mm"; invalid input is ignored.</summary>
        public string Sunrise
        {
            get { return ClockTime.Format(_sunriseMinutes); }
            set { int m; Set(ref _sunriseMinutes, ClockTime.TryParse(value, out m) ? m : _sunriseMinutes); }
        }

        /// <summary>Sunset as "HH:mm"; invalid input is ignored.</summary>
        public string Sunset
        {
            get { return ClockTime.Format(_sunsetMinutes); }
            set { int m; Set(ref _sunsetMinutes, ClockTime.TryParse(value, out m) ? m : _sunsetMinutes); }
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

        private static double ParseRamp(string text, double current)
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

        /// <summary>Default times and course; the switch is kept.</summary>
        public void Reset()
        {
            Sunrise = ClockTime.Format(DefaultSunrise);
            Sunset = ClockTime.Format(DefaultSunset);
            RampUp = DefaultRamp;
            RampDown = DefaultRamp;
        }
    }

    /// <summary>All settings of the plugin; stored as PluginsData\Common\DayNightCycleHUE.Settings.json.</summary>
    public sealed class PluginSettings : NotifyBase
    {
        public const int MaxRepeatCount = 10;

        private bool _enabled;
        private string _bridgeIp = "";
        private string _roomId = "";
        private bool _wholeRoom = true;
        private int _dayBrightness = 100;
        private int _nightBrightness = 10;
        private int _idleBrightness = 60;
        private int _minimumBrightness = 5;
        private int _intervalSeconds = 5;
        private int _fadeSeconds = 2;
        private bool _turnOnLights = true;
        private bool _switchOffOthers = true;
        private bool _repeatSwitching;
        private int _repeatCount = 2;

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

        public int DayBrightness { get { return _dayBrightness; } set { Set(ref _dayBrightness, Clamp(value, 0, 100)); } }
        public int NightBrightness { get { return _nightBrightness; } set { Set(ref _nightBrightness, Clamp(value, 0, 100)); } }
        public int IdleBrightness { get { return _idleBrightness; } set { Set(ref _idleBrightness, Clamp(value, 0, 100)); } }
        /// <summary>Below this value the lamps no longer get visibly darker.</summary>
        public int MinimumBrightness { get { return _minimumBrightness; } set { Set(ref _minimumBrightness, Clamp(value, 1, 20)); } }
        public int IntervalSeconds { get { return _intervalSeconds; } set { Set(ref _intervalSeconds, Clamp(value, 1, 60)); } }
        public int FadeSeconds { get { return _fadeSeconds; } set { Set(ref _fadeSeconds, Clamp(value, 0, 10)); } }
        public bool TurnOnLights { get { return _turnOnLights; } set { Set(ref _turnOnLights, value); } }

        /// <summary>Repeat commands that switch on or off, for lights that sometimes miss one.</summary>
        public bool RepeatSwitching { get { return _repeatSwitching; } set { Set(ref _repeatSwitching, value); } }
        /// <summary>Number of additional commands.</summary>
        public int RepeatCount { get { return _repeatCount; } set { Set(ref _repeatCount, Clamp(value, 1, MaxRepeatCount)); } }

        public ObservableCollection<SimSchedule> Simulations { get; set; } = new ObservableCollection<SimSchedule>();

        [JsonIgnore] public bool IsPaired { get { return BridgeIp.Length > 0 && !string.IsNullOrEmpty(ProtectedKey); } }

        /// <summary>Bridge paired, room selected and at least one light to control.</summary>
        [JsonIgnore]
        public bool IsConfigured
        {
            get { return IsPaired && RoomId.Length > 0 && (WholeRoom || (LightIds != null && LightIds.Count > 0)); }
        }

        /// <summary>Repairs missing values after loading, e.g. from a file edited by hand.</summary>
        public void Normalize()
        {
            LightIds = CleanIds(LightIds);
            PlugIds = CleanIds(PlugIds);
            var valid = (Simulations ?? new ObservableCollection<SimSchedule>())
                .Where(s => s != null && !string.IsNullOrWhiteSpace(s.Simulation))
                .GroupBy(s => s.Simulation, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First());
            Simulations = new ObservableCollection<SimSchedule>(valid);
        }

        /// <summary>Another room or bridge: the selection no longer applies.</summary>
        public void SelectRoom(string id, string name)
        {
            RoomName = name;
            WholeRoom = true;
            LightIds = new List<string>();
            PlugIds = new List<string>();
            RoomId = id;
        }

        private static List<string> CleanIds(List<string> ids)
        {
            return (ids ?? new List<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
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
            try { SimHub.Logging.Current.Info("DayNightCycleHUE: " + message); } catch { }
        }

        public static void Warn(string message)
        {
            try { SimHub.Logging.Current.Warn("DayNightCycleHUE: " + message); } catch { }
        }

        public static void Error(string message)
        {
            try { SimHub.Logging.Current.Error("DayNightCycleHUE: " + message); } catch { }
        }
    }
}
