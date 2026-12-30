using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace User.SimDaylightPlugin
{
    /// <summary>Sections of an exported file, as on the tab "Light &amp; Color Settings".</summary>
    [Flags]
    public enum SettingsParts
    {
        None = 0,
        /// <summary>One simulation with its switches, times and ramps.</summary>
        Simulation = 1,
        Timing = 2,
        Brightness = 4,
        Color = 8,
        /// <summary>These apply to all simulations.</summary>
        Global = Timing | Brightness | Color
    }

    public enum SettingsFileError { Damaged, Foreign, Newer }

    public sealed class SettingsFileException : Exception
    {
        public SettingsFileException(SettingsFileError error, Exception inner = null) : base("Settings file: " + error, inner) { Error = error; }

        public SettingsFileError Error { get; private set; }
    }

    /// <summary>
    /// Exported settings as JSON. Only the values listed here ever get into a file or are read from one: never the bridge, its key, the room,
    /// the lights or the main switch. The simulation is stored with SimHub's code, so that it works on every PC.
    /// </summary>
    public sealed class SettingsFile
    {
        /// <summary>Raise it only if older versions of the plugin would misunderstand the file.</summary>
        private const int Format = 1;
        private const string PluginId = "SimDaylight";
        /// <summary>Name of the plugin until 0.8.2; files with it can still be read.</summary>
        private const string FormerPluginId = "DayNightCycleHUE";
        private const int MaxLength = 1000000;

        private static readonly Dictionary<SettingsParts, string[]> Names = new Dictionary<SettingsParts, string[]>
        {
            // The interval limits the fade, so it comes first.
            { SettingsParts.Timing, new[] { "IntervalSeconds", "CommandFadeSeconds", "FadeSeconds", "TurnOnLights", "RepeatSwitching", "RepeatCount" } },
            { SettingsParts.Brightness, new[] { "DayBrightness", "NightBrightness", "IdleBrightness", "MinimumBrightness", "CurveSmoothing" } },
            {
                SettingsParts.Color, new[]
                {
                    "ColorEnabled", "DayKelvin", "LowSunKelvin", "NightKelvin", "IdleKelvin", "SunriseGlow", "SunsetGlow", "SunriseGlowStartColor", "SunriseGlowColor",
                    "SunsetGlowStartColor", "SunsetGlowColor", "SunriseGlowBias", "SunsetGlowBias", "NightGlow", "NightGlowGradient",
                    "NightGlowStartColor", "NightGlowMiddleColor", "NightGlowEndColor", "NightGlowStartOff", "NightGlowMiddleOff", "NightGlowEndOff", "NightGlowBiasStart", "NightGlowBiasEnd", "MenuGlow", "MenuGlowColor", "SunriseBoostEnabled", "SunsetBoostEnabled", "SunriseBoost", "SunsetBoost"
                }
            }
        };

        private readonly Dictionary<SettingsParts, JObject> _sections = new Dictionary<SettingsParts, JObject>();

        private SettingsFile() { }

        /// <summary>Sections in the file.</summary>
        public SettingsParts Parts { get; private set; }

        /// <summary>Null if the file contains no simulation.</summary>
        public SimSchedule Simulation { get; private set; }

        /// <param name="simulation">Only needed for the section of the simulation.</param>
        public static string Write(PluginSettings settings, SimSchedule simulation, SettingsParts parts, string version)
        {
            var root = new JObject { { "Plugin", PluginId }, { "Format", Format }, { "Version", version } };
            if (parts.HasFlag(SettingsParts.Simulation)) { root.Add(nameof(SettingsParts.Simulation), JObject.FromObject(simulation)); }
            var all = JObject.FromObject(settings);
            foreach (var section in Names.Where(s => parts.HasFlag(s.Key))) { root.Add(section.Key.ToString(), Pick(all, section.Value)); }
            return root.ToString(Formatting.Indented);
        }

        /// <summary>Checks the whole content, so that nothing can fail any more when it is applied.</summary>
        /// <exception cref="SettingsFileException">The file cannot be used.</exception>
        public static SettingsFile Read(string json)
        {
            try { return ReadChecked(json); }
            catch (Exception ex) when (!(ex is SettingsFileException)) { throw new SettingsFileException(SettingsFileError.Damaged, ex); }
        }

        private static SettingsFile ReadChecked(string json)
        {
            if (json == null || json.Length > MaxLength) { throw new SettingsFileException(SettingsFileError.Foreign); }
            JObject root;
            using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None, MaxDepth = 16 }) { root = JObject.Load(reader); }
            var plugin = root["Plugin"];
            if (plugin == null || plugin.Type != JTokenType.String || ((string)plugin != PluginId && (string)plugin != FormerPluginId)) { throw new SettingsFileException(SettingsFileError.Foreign); }
            if ((int)root["Format"] > Format) { throw new SettingsFileException(SettingsFileError.Newer); }

            var file = new SettingsFile();
            var simulation = root[nameof(SettingsParts.Simulation)];
            if (simulation != null)
            {
                var entry = new SimSchedule();
                Fill((JObject)simulation, entry);
                entry.Simulation = (entry.Simulation ?? "").Trim();
                foreach (var name in new[] { nameof(SimSchedule.Sunrise), nameof(SimSchedule.Sunset) })
                {
                    int minutes;
                    if (simulation[name] != null) { Require(ClockTime.TryParse((string)simulation[name], out minutes)); }
                }
                Require(entry.Simulation.Length > 0 && entry.Simulation.Length <= 100 && !entry.Simulation.Any(char.IsControl));
                entry.Name = SimulationNames.DisplayName(entry.Simulation);
                entry.Normalize();
                file.Simulation = entry;
                file.Parts |= SettingsParts.Simulation;
            }
            foreach (var section in Names)
            {
                var content = root[section.Key.ToString()];
                if (content == null) { continue; }
                var values = Pick((JObject)content, section.Value);
                if (!values.HasValues) { continue; }
                foreach (var color in values.Properties().Where(p => p.Name.EndsWith("Color", StringComparison.Ordinal)))
                {
                    byte r, g, b;
                    Require(ColorMath.TryParseHex((string)color.Value, out r, out g, out b));
                }
                Fill(values, new PluginSettings());
                file._sections.Add(section.Key, values);
                file.Parts |= section.Key;
            }
            Require(file.Parts != SettingsParts.None);
            return file;
        }

        /// <summary>Replaces the global values of these sections. Values outside of the limits are corrected by the settings themselves.</summary>
        internal void ApplyGlobal(PluginSettings settings, SettingsParts parts)
        {
            foreach (var section in _sections.Where(s => parts.HasFlag(s.Key))) { Fill(section.Value, settings); }
        }

        private static void Fill(JObject values, object target)
        {
            using (var reader = values.CreateReader()) { JsonSerializer.Create(new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None }).Populate(reader, target); }
        }

        /// <summary>In the order of the names.</summary>
        private static JObject Pick(JObject all, IEnumerable<string> names)
        {
            return new JObject(names.Where(n => all[n] != null).Select(n => new JProperty(n, all[n])));
        }

        private static void Require(bool condition)
        {
            if (!condition) { throw new SettingsFileException(SettingsFileError.Damaged); }
        }
    }
}
