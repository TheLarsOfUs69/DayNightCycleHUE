using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using GameReaderCommon;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using User.DayNightCycleHuePlugin;
using User.DayNightCycleHuePlugin.Hue;

namespace LogicTest
{
    internal sealed class FakeStatus : StatusDataBase
    {
        public override object GetRawDataObject() { return null; }
    }

    internal static class Program
    {
        private static int _checks;
        private static int _failures;
        private static string _folder;

        private static int Main(string[] args)
        {
            _folder = Path.Combine(Path.GetTempPath(), "DayNightCycleHUE-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
            try
            {
                Run("Times and curve", TestCurve);
                Run("Mode", TestMode);
                Run("Game data", TestGameData);
                Run("Settings", TestSettings);
                Run("Simulations and switch", TestPlugin);
                Run("Languages", () => TestLanguages(args[0]));
                Run("Drive, pause, end", () => TestDrive().Wait());
                Run("Selection and lights that are off", () => TestSelection().Wait());
                Run("Repeated switching commands", () => TestRepeat().Wait());
                Run("Restore", TestRestoreBodies);
                Run("Errors and crash", () => TestErrors().Wait());
                Run("Day/night test", () => TestCycle().Wait());
                Run("Background loop", TestLoop);
                Run("HTTPS client", () => TestClient().Wait());
            }
            finally { Directory.Delete(_folder, true); }
            Console.WriteLine(_checks + " checks, " + _failures + " failures");
            return _failures == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            Console.WriteLine(name);
            try { test(); }
            catch (Exception ex) { _failures++; Console.WriteLine("  EXCEPTION: " + ex.GetBaseException()); }
        }

        private static void Check(bool condition, string message)
        {
            _checks++;
            if (!condition) { _failures++; Console.WriteLine("  FAILED: " + message); }
        }

        private static void Near(double expected, double actual, string message)
        {
            Check(Math.Abs(expected - actual) < 0.01, message + ": expected " + expected + ", was " + actual);
        }

        // ---------- Logic ----------

        private static void TestCurve()
        {
            Func<double, double> day = t => DaylightCurve.Daylight(t, 300, 1200);
            Near(0, day(0), "midnight");
            Near(1, day(750), "noon");
            Near(0, DaylightCurve.Elevation(300, 300, 1200), "sun on the horizon at sunrise");
            Near(0, DaylightCurve.Elevation(1200, 300, 1200), "sun on the horizon at sunset");
            Near(60, DaylightCurve.Elevation(750, 300, 1200), "sun at noon");
            Check(day(1200) > 0.1 && day(1200) < 0.2, "not dark at sunset: " + day(1200));
            Check(day(1140) > 0.4 && day(1140) < 0.55, "one hour before sunset: " + day(1140));
            Check(day(960) > 0.8 && day(960) < 0.9, "16:00: " + day(960));
            Check(day(1225) > 0 && day(1255) == 0, "dusk ends after about 45 minutes");
            for (var t = 0; t < 450; t++)
            {
                if (Math.Abs(day(750 - t) - day(750 + t)) > 1e-9) { Check(false, "not symmetrical at " + t); }
                if (day(750 + t) < day(751 + t)) { Check(false, "not falling at " + t); }
            }
            Near(1, DaylightCurve.Daylight(1050, 600, 60), "noon with sunset after midnight");
            Near(0, DaylightCurve.Daylight(330, 600, 60), "night with sunset after midnight");
            Near(0, DaylightCurve.Daylight(300, 300, 300), "no day");
            foreach (var length in new[] { 10, 240, 720, 1200, 1380 })
            {
                var noon = DaylightCurve.Daylight(100 + length / 2, 100, 100 + length);
                var midnight = DaylightCurve.Daylight(100 + length / 2 + 720, 100, 100 + length);
                Check(noon > 0.99 && midnight == 0, "day and night with a day of " + length + " minutes");
                for (var t = 0; t < 1440; t++) { if (double.IsNaN(DaylightCurve.Daylight(t, 100, 100 + length))) { Check(false, "not a number"); } }
            }

            Func<double, int, LightTarget> target = (t, night) => DaylightCurve.Target(t, new SimSchedule(), night, 100, 5);
            Near(10, target(0, 10).Brightness, "night brightness");
            Check(!target(0, 10).IsOff && target(0, 0).IsOff, "off only with 0 %");
            var dusk = Enumerable.Range(1200, 100).Select(t => target(t, 0)).ToList();
            var last = dusk.Last(t => !t.IsOff);
            Check(last.Brightness >= 5 && last.Brightness < 5.6, "goes off as soon as the lowest brightness is reached: " + last.Brightness);
            Check(dusk.SkipWhile(t => !t.IsOff).All(t => t.IsOff), "stays off");

            // Ramps
            Func<double, double, double, double> ramped = (t, up, down) => DaylightCurve.Target(t, new SimSchedule { RampUp = up, RampDown = down }, 0, 100, 5).Brightness;
            for (var t = 0; t < 1440; t++)
            {
                double normal = target(t, 0).Brightness, quick = ramped(t, 2, 2), gentle = ramped(t, 0, 0);
                if (Math.Abs(ramped(t, 1, 1) - normal) > 1e-9) { Check(false, "1 changes nothing, at " + t); }
                if ((normal == 0) != (quick == 0) || (normal == 0) != (gentle == 0)) { Check(false, "same time for on and off, at " + t); }
                var before = t < 750;
                if (before ? quick < normal || gentle > normal : quick > normal || gentle < normal) { Check(false, "direction of the ramps, at " + t); }
                if (Math.Abs(ramped(t, 2, 1) - (before ? quick : normal)) > 1e-9) { Check(false, "ramp-up only in the morning, at " + t); }
                if (t > 0 && t < 750 && quick < ramped(t - 1, 2, 2)) { Check(false, "always rising in the morning, at " + t); }
            }
            Near(100, ramped(750, 2, 2), "noon with quick ramps");
            Near(100, ramped(750, 0, 0), "noon with gentle ramps");
            Check(ramped(330, 1.5, 1) > 46 && ramped(330, 1.5, 1) < 50, "05:30 with 1.5: " + ramped(330, 1.5, 1));
            Check(ramped(330, 2, 1) > 57 && ramped(330, 2, 1) < 61, "05:30 with 2: " + ramped(330, 2, 1));
            var late = new SimSchedule { Sunrise = "10:00", Sunset = "01:00", RampUp = 2 };
            Check(DaylightCurve.Target(660, late, 0, 100, 5).Brightness > 65 && DaylightCurve.Target(0, late, 0, 100, 5).Brightness < 55, "ramps with sunset after midnight");
        }

        private static void TestMode()
        {
            var t = new ModeTracker();
            var now = new DateTime(2026, 1, 1);
            Func<bool, bool, double?, int, ControlMode> step = (active, track, time, ms) =>
            {
                now = now.AddMilliseconds(ms);
                return t.Update(new GameSnapshot { GameActive = active, OnTrack = track, TimeOfDay = time, Utc = now }, now);
            };
            Check(step(true, true, 600, 0) == ControlMode.NoGame, "delayed start");
            Check(step(true, true, 600, 1000) == ControlMode.Driving, "driving");
            step(true, false, null, 100);
            Check(step(true, true, 600, 500) == ControlMode.Driving, "short dropout ignored");
            step(true, false, null, 100);
            Check(step(true, false, null, 1000) == ControlMode.Idle, "menu");
            step(true, true, null, 100);
            Check(step(true, true, null, 3000) == ControlMode.NoTime, "no time");
            step(false, false, null, 100);
            Check(step(false, false, null, 4000) == ControlMode.NoTime, "game end delayed");
            Check(step(false, false, null, 1000) == ControlMode.NoGame, "game end");
            // SimHub no longer delivers data
            step(true, true, 600, 0);
            step(true, true, 600, 1000);
            var last = new GameSnapshot { GameActive = true, OnTrack = true, TimeOfDay = 600, Utc = now };
            t.Update(last, now.AddSeconds(11));
            Check(t.Update(last, now.AddSeconds(17)) == ControlMode.NoGame, "outdated data");
        }

        private static void SetProperty(object target, string name, object value)
        {
            for (var type = target.GetType(); type != null; type = type.BaseType)
            {
                var p = type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (p != null) { p.GetSetMethod(true).Invoke(target, new[] { value }); return; }
            }
            throw new InvalidOperationException("Property not found: " + name);
        }

        private static void TestGameData()
        {
            Check(!DayNightCycleHUE.ReadGame(null).GameActive, "null");
            var data = new GameData();
            Check(!DayNightCycleHUE.ReadGame(data).GameActive, "no game");
            SetProperty(data, "RunningGameProcessDetected", true);
            Check(DayNightCycleHUE.ReadGame(data).GameActive && !DayNightCycleHUE.ReadGame(data).OnTrack, "main menu");
            var status = new FakeStatus();
            SetProperty(status, "TimeOfDay", (TimeSpan?)TimeSpan.FromHours(5.5));
            data.NewData = status;
            SetProperty(data, "GameRunning", true);
            var game = DayNightCycleHUE.ReadGame(data);
            Check(game.OnTrack && game.TimeOfDay == 330, "driving at 05:30");
            foreach (var name in new[] { "GamePaused", "GameInMenu", "GameReplay" })
            {
                SetProperty(data, name, true);
                Check(!DayNightCycleHUE.ReadGame(data).OnTrack, name);
                SetProperty(data, name, false);
            }
        }

        private static void TestSettings()
        {
            var s = Configured();
            s.DayBrightness = 150;
            s.IntervalSeconds = 0;
            Check(s.DayBrightness == 100 && s.IntervalSeconds == 1, "limits");
            Check(!s.RepeatSwitching && s.RepeatCount == 2, "no repetitions by default");
            s.RepeatCount = 11;
            Check(s.RepeatCount == 10, "at most 10 repetitions");
            s.RepeatCount = 0;
            Check(s.RepeatCount == 1, "at least 1 repetition");
            var sim = new SimSchedule { Simulation = "LMU", Name = "Le Mans Ultimate", Sunrise = "6:15", Sunset = "nonsense" };
            Check(sim.Sunrise == "06:15" && sim.Sunset == "20:00", "invalid time is ignored");
            Check(!sim.Enabled && !JsonConvert.DeserializeObject<SimSchedule>("{\"Simulation\":\"LMU\"}").Enabled, "switched off by default, also after an update");
            sim.Enabled = true;
            s.Simulations.Add(sim);
            var json = JsonConvert.SerializeObject(s);
            var copy = JsonConvert.DeserializeObject<PluginSettings>(json);
            copy.Normalize();
            Check(JsonConvert.SerializeObject(copy) == json, "saved and loaded");
            Check(copy.Simulations.Single().Sunrise == "06:15" && copy.Simulations.Single().Enabled && copy.IsConfigured, "content");
            Check(sim.RampUp == 1 && sim.RampDown == 1 && JsonConvert.DeserializeObject<SimSchedule>("{}").RampUp == 1, "natural course by default, also after an update");
            sim.RampUpText = "1,5";
            Check(sim.RampUp == 1.5, "comma");
            sim.RampUpText = "0.25";
            Check(sim.RampUp == 0.3, "point, one decimal place");
            foreach (var wrong in new[] { "x", "", "NaN", "1.2.3", null }) { sim.RampUpText = wrong; }
            Check(sim.RampUp == 0.3, "invalid ramp is ignored");
            sim.RampUpText = "7";
            sim.RampDownText = "-1";
            Check(sim.RampUp == 2 && sim.RampDown == 0, "limits of the ramps");
            var ramps = JsonConvert.DeserializeObject<SimSchedule>(JsonConvert.SerializeObject(sim));
            Check(ramps.RampUp == 2 && ramps.RampDown == 0, "ramps saved and loaded");
            sim.Reset();
            Check(sim.Sunrise == "05:00" && sim.RampUp == 1 && sim.RampDown == 1 && sim.Enabled, "reset keeps the switch");
            var broken = JsonConvert.DeserializeObject<PluginSettings>("{\"LightIds\":null,\"Simulations\":null}");
            broken.Normalize();
            Check(!broken.IsConfigured && broken.Simulations.Count == 0 && broken.TurnOnLights, "missing values");

            var secret = KeyProtector.Protect("top-secret");
            Check(!secret.Contains("top-secret") && KeyProtector.Unprotect(secret) == "top-secret", "key encrypted");
            Check(KeyProtector.Unprotect("garbage!") == "", "invalid key");
        }

        private static void TestPlugin()
        {
            var plugin = new DayNightCycleHUE();
            plugin.ActivateSimulation("LMU");
            plugin.ActivateSimulation("AssettoCorsaEVO");
            plugin.ActivateSimulation("lmu");
            var sims = plugin.Settings.Simulations;
            Check(string.Join("|", sims.Select(s => s.Name)) == "Assetto Corsa EVO|Le Mans Ultimate", "added once, sorted");
            Check(sims[1].Sunrise == "05:00" && sims[1].Sunset == "20:00", "default times");
            Check(sims[1].IsActive && !sims[0].IsActive && plugin.ActiveSimulation == sims[1], "active entry");
            Check(!sims[0].Enabled && !sims[1].Enabled, "new simulations are switched off");
            sims[1].Sunrise = "07:00";
            plugin.ActivateSimulation("AssettoCorsaEVO");
            plugin.ActivateSimulation("LMU");
            Check(plugin.ActiveSimulation.Sunrise == "07:00", "own times are kept");
            plugin.RemoveSimulation(plugin.ActiveSimulation);
            Check(sims.Count == 2 && plugin.ActiveSimulation.Sunrise == "05:00", "active entry is created again");
            plugin.RemoveSimulation(sims[0]);
            Check(sims.Count == 1, "other entry removed");
            plugin.SetEnabled(true);
            Check(!plugin.Settings.Enabled, "cannot be switched on without setup");
        }

        private static void TestLanguages(string source)
        {
            Func<string, Dictionary<string, string>> read = file => XDocument.Load(Path.Combine(source, "Localization", file)).Root.Elements("data")
                .ToDictionary(d => (string)d.Attribute("name"), d => (string)d.Element("value"));
            var en = read("User.DayNightCycleHUE.resx");
            var de = read("User.DayNightCycleHUE.de-DE.resx");
            Check(en.Keys.SequenceEqual(de.Keys), "same keys in both files: " + string.Join(", ", en.Keys.Except(de.Keys).Concat(de.Keys.Except(en.Keys))));
            Func<string, string> placeholders = t => string.Join(",", Regex.Matches(t, @"\{\w+\}").Cast<Match>().Select(m => m.Value).OrderBy(x => x));
            foreach (var pair in en)
            {
                string german;
                if (!de.TryGetValue(pair.Key, out german)) { continue; }
                Check(!string.IsNullOrWhiteSpace(pair.Value) && !string.IsNullOrWhiteSpace(german), "text for " + pair.Key);
                Check(placeholders(pair.Value) == placeholders(german), "placeholders of " + pair.Key);
            }

            // Every key used in the source must exist, and every entry must be used.
            var used = new HashSet<string>(Enum.GetNames(typeof(HueError)).Select(e => "Error_" + e));
            foreach (var file in Directory.GetFiles(source, "*.*", SearchOption.TopDirectoryOnly).Where(f => f.EndsWith(".cs") || f.EndsWith(".xaml")))
            {
                foreach (Match m in Regex.Matches(File.ReadAllText(file), "(?<=\\{loc:Loc )\\w+(?=\\})|(?<=\")(UI|Bridge|Room|Light|Status|Live|Error)_[A-Za-z_]+(?=\")")) { used.Add(m.Value); }
            }
            // "Error_" is only the prefix of a composed key, "Key" an example in a comment.
            used.Remove("Error_");
            used.Remove("Key");
            foreach (var key in used) { Check(en.ContainsKey(key), "missing entry " + key); }
            foreach (var key in en.Keys) { Check(used.Contains(key), "unused entry " + key); }

            // A later language file without all texts shows English instead of nothing.
            var folder = Path.Combine(_folder, "Languages");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "User.DayNightCycleHUE.fr-FR.resx"),
                "<root><data name=\"UI_Fade\"><value>Fondu</value></data><data name=\"UI_Interval\"><value></value></data></root>");
            Loc.Initialize(folder);
            Check(File.Exists(Path.Combine(folder, "User.DayNightCycleHUE.de-DE.resx")), "language files are created");
            Loc.Activate("fr-FR");
            Check(Loc.T("UI_Fade") == "Fondu", "French text");
            Check(Loc.T("UI_Interval") == en["UI_Interval"], "empty text in English");
            Check(Loc.T("UI_TurnOn") == en["UI_TurnOn"], "missing text in English");
            Loc.Activate("de-DE");
            Check(Loc.T("UI_TurnOn") == de["UI_TurnOn"], "German");
            Loc.Activate("it-IT");
            Check(Loc.T("UI_TurnOn") == en["UI_TurnOn"], "unknown language in English");
        }

        // ---------- Light control ----------

        private static PluginSettings Configured()
        {
            return new PluginSettings { BridgeIp = "1.2.3.4", BridgeId = "B1", ProtectedKey = "x", RoomId = "room", Enabled = true };
        }

        /// <summary>Room with a white lamp that is on, a colored lamp that is off, and a lamp in another room.</summary>
        private static FakeBridge Home()
        {
            var b = new FakeBridge();
            b.Lights.Add(new HueLight { Id = "desk", DeviceId = "d1", Name = "Desk", On = true, Brightness = 42, Mirek = 300 });
            b.Lights.Add(new HueLight { Id = "wall", DeviceId = "d2", Name = "Wall", On = false, Brightness = 77, X = 0.6, Y = 0.3 });
            b.Lights.Add(new HueLight { Id = "kitchen", DeviceId = "d3", Name = "Kitchen", On = true, Brightness = 88, Mirek = 200 });
            b.Rooms.Add(new HueRoom { Id = "room", Name = "Sim", GroupedLightId = "g1", Children = new HashSet<string> { "d1", "d2" } });
            b.Rooms.Add(new HueRoom { Id = "other", Name = "Kitchen", GroupedLightId = "g2", Children = new HashSet<string> { "d3" } });
            return b;
        }

        private sealed class Rig
        {
            public PluginSettings Settings = Configured();
            public FakeBridge Bridge = Home();
            public LightController Controller;
            public DateTime Now = new DateTime(2026, 1, 1);
            public string Path;

            public Rig(string path = null)
            {
                Path = path ?? System.IO.Path.Combine(_folder, Guid.NewGuid().ToString("N") + ".json");
                Controller = new LightController(Settings, () => Bridge, Path, null, (time, token) => Task.FromResult(0)) { Schedule = new SimSchedule { Enabled = true } };
            }

            /// <summary>Lets the given time pass in steps of 250 ms.</summary>
            public async Task Run(double seconds, bool active, bool track, double? time)
            {
                for (var end = Now.AddSeconds(seconds); Now < end;)
                {
                    Now = Now.AddMilliseconds(250);
                    Controller.Game = new GameSnapshot { GameActive = active, OnTrack = track, TimeOfDay = time, Utc = Now };
                    await Controller.StepAsync(Now, CancellationToken.None);
                }
            }

            public string State() { return JsonConvert.SerializeObject(Bridge.Lights); }
        }

        private static async Task TestDrive()
        {
            var r = new Rig();
            var before = r.State();
            await r.Run(10, false, false, null);
            Check(r.Bridge.Commands.Count == 0 && !r.Controller.IsControlling, "nothing happens without a game");

            await r.Run(3, true, false, null);
            Check(r.Bridge.Light("desk").Brightness == 60 && r.Bridge.Light("wall").On, "menu: idle brightness, light switched on");
            Check(File.Exists(r.Path), "state saved");
            Check(r.Bridge.Commands.Count == 2 && r.Bridge.Commands.All(c => c.Contains("\"duration\":2000")), "one command per light with fade");
            Check(r.Bridge.Commands.Single(c => c.Contains("\"on\":true")).StartsWith("light wall"), "only the light that is off is switched on");

            await r.Run(3, true, true, 750);
            Near(100, r.Bridge.Light("desk").Brightness.Value, "noon");
            Check(r.Bridge.Commands.Last().StartsWith("group g1") && !r.Bridge.Commands.Last().Contains("\"on\""), "one group command as soon as all are on");
            var count = r.Bridge.Commands.Count;
            await r.Run(50, true, true, 730);
            Check(r.Bridge.Commands.Count == count, "no commands without a change");
            r.Bridge.Light("wall").On = false;
            await r.Run(15, true, true, 730);
            Check(r.Bridge.Light("wall").On, "light switched off by hand follows again");

            // Time lapse: one minute of the simulation per 250 ms through dusk
            count = r.Bridge.Commands.Count;
            for (var t = 1160; t < 1260; t++) { await r.Run(0.25, true, true, t); }
            await r.Run(6, true, true, 1260);
            // Changes below 0.5 % are not visible and only sent with the next repetition.
            Check(r.Bridge.Light("desk").Brightness < 10.5, "night: " + r.Bridge.Light("desk").Brightness);
            var sent = r.Bridge.Commands.Skip(count).ToList();
            Check(sent.Count >= 4 && sent.Count <= 8, "interval of 5 s kept: " + sent.Count);
            Check(sent.All(c => c.Contains("\"duration\":5000")), "fades until the next command");

            await r.Run(3, true, false, 1260);
            Near(60, r.Bridge.Light("desk").Brightness.Value, "pause");
            Check(r.Controller.TargetBrightness == 60, "target for the display");
            await r.Run(7, false, false, null);
            Check(r.State() == before, "state restored after the game: " + r.State());
            Check(!File.Exists(r.Path) && !r.Controller.IsControlling, "saved state deleted");
            Check(r.Bridge.Commands.All(c => !c.Contains("kitchen") && !c.Contains("g2")), "other rooms untouched");

            // Switch of the simulation
            r.Controller.Schedule.Enabled = false;
            var number = r.Bridge.Commands.Count;
            await r.Run(10, true, true, 750);
            Check(r.Bridge.Commands.Count == number && !r.Controller.IsControlling, "simulation switched off: nothing happens");
            r.Controller.Schedule.Enabled = true;
            await r.Run(2, true, true, 750);
            Near(100, r.Bridge.Light("desk").Brightness.Value, "simulation switched on while driving");
            r.Controller.Schedule.Enabled = false;
            await r.Run(0.25, true, true, 750);
            Check(r.State() == before, "restored when the simulation is switched off");
            r.Controller.Schedule = null;
            await r.Run(3, true, true, 750);
            Check(!r.Controller.IsControlling, "no control without a simulation");
            r.Controller.Schedule = new SimSchedule { Enabled = true };
            await r.Run(7, false, false, null);

            // Switching off and on during the game
            await r.Run(3, true, true, 750);
            r.Settings.Enabled = false;
            r.Controller.Wake();
            await r.Run(0.25, true, true, 750);
            Check(r.State() == before, "restored when switched off");
            r.Settings.Enabled = true;
            await r.Run(2, true, true, 750);
            Near(100, r.Bridge.Light("desk").Brightness.Value, "takes over again");
        }

        private static async Task TestSelection()
        {
            // Lights that are off stay off
            var r = new Rig();
            r.Settings.TurnOnLights = false;
            await r.Run(3, true, true, 750);
            Check(!r.Bridge.Light("wall").On && r.Bridge.Light("desk").Brightness == 100, "light stays off");
            r.Settings.NightBrightness = 0;
            await r.Run(6, true, true, 0);
            Check(!r.Bridge.Light("desk").On, "0 % switches off");
            await r.Run(6, true, true, 750);
            Check(r.Bridge.Light("desk").On && !r.Bridge.Light("wall").On, "only lights switched off by the plugin come back");

            // Light group: lights are found by their old path and get single commands
            r = new Rig();
            r.Bridge.Light("desk").IdV1 = "/lights/1";
            r.Bridge.Light("kitchen").IdV1 = "/lights/3";
            r.Bridge.Rooms.Add(new HueRoom { Id = "/groups/5", Name = "Mix", Kind = RoomKind.Group, Children = new HashSet<string> { "/lights/1", "/lights/3" } });
            r.Settings.RoomId = "/groups/5";
            var original = r.State();
            await r.Run(3, true, true, 750);
            Check(r.Bridge.Light("desk").Brightness == 100 && r.Bridge.Light("kitchen").Brightness == 100 && !r.Bridge.Light("wall").On, "lights of the group");
            Check(r.Bridge.Commands.All(c => c.StartsWith("light ") && !c.StartsWith("light wall")), "only single commands to the group");
            await r.Run(7, false, false, null);
            Check(r.State() == original, "group restored");

            // The same for the whole room with a single command
            r = new Rig();
            r.Settings.NightBrightness = 0;
            await r.Run(3, true, true, 0);
            Check(!r.Bridge.Light("desk").On && !r.Bridge.Light("wall").On && r.Bridge.Commands.All(c => c.StartsWith("group")), "0 % switches off the whole room");
            Check(r.Bridge.Commands.Last().Contains("\"on\":false") && !r.Bridge.Commands.Last().Contains("dimming"), "off instead of the lowest brightness");
            await r.Run(6, true, true, 750);
            Check(r.Bridge.Light("desk").On && r.Bridge.Light("wall").On, "whole room comes back in the morning");

            // Single light; changing the selection restores the previous one
            r = new Rig();
            var before = r.State();
            r.Settings.WholeRoom = false;
            r.Settings.LightIds = new List<string> { "desk" };
            await r.Run(3, true, true, 750);
            Check(r.Bridge.Light("desk").Brightness == 100 && !r.Bridge.Light("wall").On, "only the selected light");
            r.Settings.LightIds = new List<string> { "wall" };
            await r.Run(3, true, true, 750);
            Check(r.Bridge.Light("desk").Brightness == 42 && !r.Bridge.Light("desk").On && r.Bridge.Light("wall").On, "selection changed, the other light is off");
            await r.Run(7, false, false, null);
            Check(r.State() == before, "all restored");

            // Other lights go off; one switched on by hand stays on, and all are restored
            r = new Rig();
            r.Bridge.Light("wall").On = true;
            before = r.State();
            r.Settings.WholeRoom = false;
            r.Settings.LightIds = new List<string> { "desk" };
            await r.Run(3, true, true, 750);
            Check(!r.Bridge.Light("wall").On, "other light is off");
            await r.Run(3, true, false, 750);
            Check(!r.Bridge.Light("wall").On, "other light stays off during a pause");
            r.Bridge.Light("wall").On = true;
            await r.Run(70, true, true, 750);
            Check(r.Bridge.Light("wall").On, "switched on by hand");
            await r.Run(7, false, false, null);
            Check(r.State() == before, "other light restored");
            r.Settings.SwitchOffOthers = false;
            await r.Run(3, true, true, 750);
            Check(r.Bridge.Light("wall").On, "option switched off");

            // "On" is only sent to lights that are off
            int count;
            r = new Rig();
            r.Bridge.Light("wall").On = true;
            r.Settings.NightBrightness = 0;
            r.Settings.WholeRoom = false;
            r.Settings.LightIds = new List<string> { "desk", "wall" };
            for (var t = 1140; t < 1260; t++) { await r.Run(5, true, true, t); }
            Check(r.Bridge.Commands.Count > 40 && r.Bridge.Commands.All(c => !c.Contains("\"on\":true")), "dimming without \"on\"");
            Check(!r.Bridge.Light("desk").On && !r.Bridge.Light("wall").On, "both off at night");
            count = r.Bridge.Commands.Count;
            for (var t = 240; t < 300; t++) { await r.Run(5, true, true, t); }
            var switchedOn = r.Bridge.Commands.Skip(count).Where(c => c.Contains("\"on\":true")).ToList();
            Check(switchedOn.Count == 2 && r.Bridge.Light("desk").On && r.Bridge.Light("wall").On, "each switched on once in the morning: " + switchedOn.Count);

            // Switched off by hand while the brightness keeps changing
            r.Bridge.Light("wall").On = false;
            for (var t = 300; t < 314; t++) { await r.Run(5, true, true, t); }
            Check(r.Bridge.Light("wall").On, "switched on again while dimming");

            // Selected plugs are off during the control
            r = new Rig();
            foreach (var plug in new[] { "lamp", "fan", "pc" })
            {
                r.Bridge.Lights.Add(new HueLight { Id = plug, DeviceId = plug, On = plug != "fan" });
                r.Bridge.Rooms[0].Children.Add(plug);
            }
            before = r.State();
            r.Settings.PlugIds = new List<string> { "lamp", "fan" };
            await r.Run(3, true, true, 750);
            Check(!r.Bridge.Light("lamp").On && !r.Bridge.Light("fan").On && r.Bridge.Light("pc").On, "only the selected plugs are off");
            await r.Run(3, true, false, 750);
            Check(!r.Bridge.Light("lamp").On, "plug stays off during a pause");
            r.Settings.PlugIds = new List<string> { "fan" };
            await r.Run(3, true, true, 750);
            Check(r.Bridge.Light("lamp").On, "deselected plug comes back immediately");
            r.Settings.PlugIds = new List<string> { "lamp" };
            await r.Run(3, true, true, 750);
            await r.Run(7, false, false, null);
            Check(r.State() == before, "plugs restored");
            Check(r.Bridge.Commands.All(c => !c.Contains("light pc")), "plug that is not selected gets no command");
            Check(r.Bridge.Commands.Where(c => c.Contains("light lamp") || c.Contains("light fan")).All(c => !c.Contains("dynamics") && !c.Contains("dimming")), "plugs are only switched");

            // A smart plug that is not selected is never switched
            r = new Rig();
            r.Bridge.Lights.Add(new HueLight { Id = "plug", DeviceId = "d4", On = false });
            r.Bridge.Rooms[0].Children.Add("d4");
            await r.Run(3, true, true, 750);
            r.Bridge.Light("plug").On = true;
            await r.Run(7, false, false, null);
            Check(r.Bridge.Light("plug").On && r.Bridge.Commands.All(c => !c.StartsWith("group") && !c.Contains("plug")), "smart plug untouched");
        }

        /// <summary>The desk lamp follows the daylight; ceiling and plug are off during the control.</summary>
        private static Rig RepeatRig(bool repeat, int count)
        {
            var r = new Rig();
            r.Bridge.Lights.Add(new HueLight { Id = "ceiling", DeviceId = "d5", Name = "Ceiling", On = true, Brightness = 30 });
            r.Bridge.Lights.Add(new HueLight { Id = "plug", DeviceId = "d6", Name = "Plug", On = true });
            r.Bridge.Rooms[0].Children.Add("d5");
            r.Bridge.Rooms[0].Children.Add("d6");
            r.Settings.WholeRoom = false;
            r.Settings.LightIds = new List<string> { "desk", "wall" };
            r.Settings.PlugIds = new List<string> { "plug" };
            r.Settings.NightBrightness = 0;
            r.Settings.RepeatSwitching = repeat;
            r.Settings.RepeatCount = count;
            return r;
        }

        private static async Task TestRepeat()
        {
            Func<Rig, string, bool, int> sent = (rig, id, on) => rig.Bridge.Commands.Count(c => c.StartsWith("light " + id + " ") && c.Contains("\"on\":" + (on ? "true" : "false")));

            var r = RepeatRig(false, 5);
            await r.Run(20, true, true, 750);
            Check(sent(r, "wall", true) == 1 && sent(r, "ceiling", false) == 1 && sent(r, "plug", false) == 1, "option off: one command each");

            foreach (var count in new[] { 1, 3, 10 })
            {
                r = RepeatRig(true, count);
                var before = r.State();
                await r.Run(40, true, true, 750);
                Check(sent(r, "wall", true) == 1 + count && sent(r, "ceiling", false) == 1 + count && sent(r, "plug", false) == 1 + count, count + " additional commands");
                Check(sent(r, "desk", true) == 0, "light that is already on gets no \"on\"");
                await r.Run(40, false, false, null);
                Check(sent(r, "ceiling", true) == 1 + count && sent(r, "plug", true) == 1 + count && sent(r, "wall", false) == 1 + count, count + " additional commands when restoring");
                Check(sent(r, "desk", true) == 1, "light that was on all the time is restored once");
                Check(r.State() == before, "restored with repetitions");
            }

            // Lights miss the first commands
            r = RepeatRig(true, 2);
            var state = r.State();
            foreach (var id in new[] { "wall", "ceiling", "plug" }) { r.Bridge.Misses[id] = 2; }
            await r.Run(9, true, true, 750);
            Check(r.Bridge.Light("wall").On && r.Bridge.Light("wall").Brightness == 100 && !r.Bridge.Light("ceiling").On && !r.Bridge.Light("plug").On, "missed commands are made up for");
            foreach (var id in new[] { "wall", "ceiling", "plug" }) { r.Bridge.Misses[id] = 2; }
            await r.Run(15, false, false, null);
            Check(r.State() == state, "missed commands are made up for when restoring");

            // Off at night and on again; the night starts while "on" is still being repeated
            r = RepeatRig(true, 10);
            await r.Run(4, true, true, 750);
            await r.Run(6, true, true, 0);
            Check(!r.Bridge.Light("wall").On && !r.Bridge.Light("desk").On, "off at night");
            var ons = sent(r, "wall", true);
            await r.Run(40, true, true, 0);
            Check(sent(r, "wall", true) == ons && !r.Bridge.Light("wall").On, "\"off\" replaces the outstanding \"on\"");
            await r.Run(6, true, true, 750);
            var offs = sent(r, "wall", false);
            await r.Run(40, true, true, 750);
            Check(sent(r, "wall", false) == offs && r.Bridge.Light("wall").On, "\"on\" replaces the outstanding \"off\"");

            // A repeated "on" uses the current brightness
            r = RepeatRig(true, 10);
            await r.Run(3, true, true, 750);
            await r.Run(6, true, true, 1080);
            var dimmed = r.Bridge.Light("wall").Brightness;
            await r.Run(4, true, true, 1080);
            Check(dimmed < 80 && r.Bridge.Light("wall").Brightness == dimmed, "repetition does not jump back");

            // Switching by hand works after the repetitions
            r = RepeatRig(true, 1);
            await r.Run(10, true, true, 750);
            r.Bridge.Light("ceiling").On = true;
            await r.Run(70, true, true, 750);
            Check(r.Bridge.Light("ceiling").On, "switched on by hand after the repetitions");

            // The next game starts while the lights are still being restored
            r = RepeatRig(true, 10);
            state = r.State();
            await r.Run(30, true, true, 750);
            r.Bridge.Misses["ceiling"] = 3;
            await r.Run(6, false, false, null);
            Check(!r.Controller.IsControlling && !r.Bridge.Light("ceiling").On, "restore command missed");
            await r.Run(30, true, true, 750);
            Check(!r.Bridge.Light("ceiling").On && !r.Bridge.Light("plug").On, "off again in the next game");
            r.Bridge.Misses.Clear();
            await r.Run(40, false, false, null);
            Check(r.State() == state, "original state after two games");

            // Switched off during the repetitions; bridge fails during the repetitions
            r = RepeatRig(true, 10);
            await r.Run(4, true, true, 750);
            r.Settings.RepeatSwitching = false;
            var total = r.Bridge.Commands.Count;
            await r.Run(20, true, true, 750);
            Check(r.Bridge.Commands.Count == total, "option switched off: repetitions end");
            r = RepeatRig(true, 3);
            state = r.State();
            await r.Run(20, true, true, 750);
            await r.Run(6, false, false, null);
            r.Bridge.Fail = HueError.Unreachable;
            await r.Run(200, false, false, null);
            r.Bridge.Fail = null;
            total = r.Bridge.Commands.Count;
            await r.Run(60, false, false, null);
            Check(r.Bridge.Commands.Count == total && r.State() == state && !r.Controller.LastError.HasValue, "no late switching after an outage");
        }

        private static void TestRestoreBodies()
        {
            Func<HueLight, HueLight, string> bodies = (saved, now) => string.Join(" ", LightController.RestoreBodies(saved, now, 2000).Select(b => b.ToString(Formatting.None)));
            var white = new HueLight { On = true, Brightness = 50, Mirek = 300 };
            Check(!bodies(white, white).Contains("mirek"), "unchanged color is not sent");
            Check(bodies(white, new HueLight { On = true, Brightness = 50, X = 0.6, Y = 0.3 }).Contains("\"mirek\":300"), "color temperature");
            var red = new HueLight { On = true, Brightness = 50, X = 0.6, Y = 0.3 };
            Check(bodies(red, white).Contains("\"x\":0.6"), "color");
            red.HasGradient = true;
            Check(!bodies(red, white).Contains("color"), "gradient is not overwritten");
            var off = LightController.RestoreBodies(new HueLight { On = false, Brightness = 77 }, white, 2000).ToList();
            Check(off.Count == 2 && (double)off[0].SelectToken("dimming.brightness") == 77 && !(bool)off[1].SelectToken("on.on"), "brightness first, then off");
        }

        private static async Task TestErrors()
        {
            var r = new Rig();
            var before = r.State();
            r.Bridge.Fail = HueError.Unreachable;
            await r.Run(5, true, true, 750);
            Check(r.Controller.LastError == HueError.Unreachable && !r.Controller.IsControlling, "bridge not reachable");
            r.Bridge.Fail = null;
            await r.Run(15, true, true, 750);
            Check(!r.Controller.LastError.HasValue && r.Bridge.Light("desk").Brightness == 100, "recovers automatically");

            // Bridge fails exactly when restoring
            r.Bridge.Fail = HueError.Busy;
            await r.Run(10, false, false, null);
            Check(r.Controller.IsControlling && File.Exists(r.Path), "state is kept");
            r.Bridge.Fail = null;
            await r.Run(31, false, false, null);
            Check(r.State() == before, "restored later");

            // Crash while driving: a new controller restores the state from the file
            await r.Run(3, true, true, 750);
            var next = new Rig(r.Path) { Bridge = r.Bridge };
            Check(next.Controller.IsControlling, "saved state loaded");
            await next.Run(1, false, false, null);
            Check(next.State() == before && !File.Exists(r.Path), "restored after a crash");

            // Crash, and the game is running again right away: the first state counts
            await next.Run(3, true, true, 750);
            var third = new Rig(r.Path) { Bridge = r.Bridge };
            third.Controller.Game = new GameSnapshot { GameActive = true, Utc = third.Now };
            third.Settings.Enabled = true;
            await third.Run(3, true, true, 750);
            await third.Run(7, false, false, null);
            Check(third.State() == before, "first state after crash and restart");

            // Room deleted in the Hue app
            r = new Rig();
            r.Bridge.Rooms.Clear();
            await r.Run(3, true, true, 750);
            Check(r.Controller.LastError == HueError.NotFound && r.Bridge.Commands.Count == 0, "room no longer exists");

            File.WriteAllText(r.Path, "{ broken");
            Check(!new Rig(r.Path).Controller.IsControlling, "damaged file is ignored");
        }

        private static async Task TestCycle()
        {
            var r = new Rig();
            var before = r.State();
            r.Settings.Enabled = false;
            r.Settings.NightBrightness = 0;
            var schedule = new SimSchedule { Name = "Test" };
            Check(r.Controller.StartTest(schedule) && !r.Controller.StartTest(schedule), "starts only once, without the main switch");
            await r.Run(2, false, false, null);
            Near(60, r.Bridge.Light("desk").Brightness.Value, "menu first");
            await r.Run(4, false, false, null);
            var start = r.Bridge.Light("desk").Brightness.Value;
            Check(start > 75 && start < 90, "race start in the afternoon: " + start);
            Check(r.Controller.Test.TimeOfDay >= 960 && r.Controller.Test.TimeOfDay < 1000, "starts at 16:00");
            await r.Run(60, false, false, null);
            Check(!r.Bridge.Light("desk").On, "off at night");
            var dusk = r.Bridge.Commands.Where(c => c.Contains("\"duration\":1250")).ToList();
            Check(dusk.Count >= 30 && dusk.Count <= 50, "one command per second at dusk: " + dusk.Count);
            await r.Run(70, false, false, null);
            Check(r.Bridge.Light("desk").Brightness > 80, "next day");
            await r.Run(50, false, false, null);
            Check(r.Controller.Test == null && r.Controller.TestResult == CycleTestResult.Completed, "completed");
            Check(r.State() == before && !r.Settings.Enabled, "state restored, switch unchanged");

            r.Controller.StartTest(schedule);
            await r.Run(20, false, false, null);
            r.Controller.Test.Cancel();
            await r.Run(0.5, false, false, null);
            Check(r.State() == before && r.Controller.TestResult == CycleTestResult.Cancelled, "cancelled and restored");

            // A game starts during the test
            r.Controller.StartTest(schedule);
            r.Settings.Enabled = true;
            await r.Run(20, false, false, null);
            await r.Run(4, true, true, 750);
            Check(r.Controller.TestResult == CycleTestResult.GameStarted && r.Bridge.Light("desk").Brightness == 100, "the game takes over");
            Check(!r.Controller.StartTest(schedule), "not possible during a game");
            await r.Run(7, false, false, null);
            Check(r.State() == before, "original state after test and game");

            r.Controller.StartTest(schedule);
            await r.Run(10, false, false, null);
            r.Bridge.Fail = HueError.Unreachable;
            await r.Run(40, false, false, null);
            Check(r.Controller.TestResult == CycleTestResult.Failed && r.Controller.IsControlling, "failed");
            r.Bridge.Fail = null;
            await r.Run(31, false, false, null);
            Check(r.State() == before && !r.Controller.LastError.HasValue, "restored after the failure");

            var signal = DayNightCycleHUE.IdentifyBody(new HueLight { CanSignal = true });
            Check((int)signal.SelectToken("signaling.duration") == 5000, "flashes for 5 seconds");
            Check(DayNightCycleHUE.IdentifyBody(new HueLight()).SelectToken("identify.action") != null, "light without signaling");
        }

        private static void TestLoop()
        {
            var r = new Rig();
            var before = r.State();
            r.Controller.Game = new GameSnapshot { GameActive = true, OnTrack = true, TimeOfDay = 750, Utc = DateTime.UtcNow };
            r.Controller.Start();
            for (var i = 0; i < 40 && r.Controller.TargetBrightness != 100; i++) { Thread.Sleep(100); }
            Check(r.Bridge.Light("desk").Brightness == 100, "loop controls the lights");
            r.Controller.Stop(TimeSpan.FromSeconds(5));
            Check(r.State() == before, "restored when SimHub closes");

            r = RepeatRig(true, 1);
            before = r.State();
            r.Controller.Game = new GameSnapshot { GameActive = true, OnTrack = true, TimeOfDay = 750, Utc = DateTime.UtcNow };
            r.Controller.Start();
            for (var i = 0; i < 40 && r.Controller.TargetBrightness != 100; i++) { Thread.Sleep(100); }
            r.Bridge.Misses["plug"] = 1;
            r.Controller.Stop(TimeSpan.FromSeconds(8));
            Check(r.State() == before, "missed command is made up for when SimHub closes");
        }

        // ---------- Client ----------

        private static async Task TestClient()
        {
            var pressed = false;
            var status = 200;
            var lastPut = "";
            var groupsStatus = 200;
            var outdated = true;
            Func<string, string, string, Tuple<int, string>> handler = (request, key, body) =>
            {
                if (request.StartsWith("GET /api/0/config")) { return Tuple.Create(200, "{\"bridgeid\":\"001788fffe000001\",\"name\":\"Hue Bridge\"}"); }
                if (request.StartsWith("POST /api"))
                {
                    if (!pressed) { return Tuple.Create(200, "[{\"error\":{\"type\":101,\"description\":\"link button not pressed\"}}]"); }
                    return Tuple.Create(200, "[{\"success\":{\"username\":\"the-key\"}}]");
                }
                if (key != "the-key") { return Tuple.Create(403, "{}"); }
                if (status != 200) { return Tuple.Create(status, "busy"); }
                if (request.StartsWith("PUT"))
                {
                    lastPut = request + body;
                    return Tuple.Create(200, "{\"errors\":[],\"data\":[]}");
                }
                if (request.StartsWith("GET /api/the-key/groups"))
                {
                    return Tuple.Create(groupsStatus, "{\"1\":{\"name\":\"Sim\",\"lights\":[\"8\"],\"type\":\"Room\"},\"5\":{\"name\":\"TV\",\"lights\":[\"8\",\"9\"],\"type\":\"LightGroup\",\"recycle\":false},"
                        + "\"6\":{\"name\":\"$roomTR\",\"lights\":[\"8\"],\"type\":\"LightGroup\"},\"7\":{\"name\":\"Helper\",\"lights\":[\"8\"],\"type\":\"LightGroup\",\"recycle\":true},\"8\":{\"name\":\"Empty\",\"lights\":[],\"type\":\"LightGroup\"}}");
                }
                if (request.Contains("/resource/entertainment_configuration"))
                {
                    return Tuple.Create(200, "{\"errors\":[],\"data\":[{\"id\":\"e1\",\"type\":\"entertainment_configuration\",\"metadata\":{\"name\":\"Cinema\"},"
                        + (outdated ? "\"light_services\":[{\"rid\":\"l1\",\"rtype\":\"light\"}]," : "")
                        + "\"locations\":{\"service_locations\":[{\"service\":{\"rid\":\"s1\",\"rtype\":\"entertainment\"}}]}}]}");
                }
                if (request.Contains("/resource/entertainment")) { return Tuple.Create(200, "{\"errors\":[],\"data\":[{\"id\":\"s1\",\"type\":\"entertainment\",\"owner\":{\"rid\":\"d1\",\"rtype\":\"device\"}}]}"); }
                if (request.Contains("/resource/light")) { return Tuple.Create(200, "{\"errors\":[],\"data\":[{\"id\":\"l1\",\"id_v1\":\"/lights/8\",\"type\":\"light\",\"owner\":{\"rid\":\"d1\",\"rtype\":\"device\"},\"metadata\":{\"name\":\"Büro\"},\"on\":{\"on\":true},\"dimming\":{\"brightness\":42.5},\"signaling\":{\"signal_values\":[\"no_signal\",\"on_off\"]},\"color_temperature\":{\"mirek\":null},\"color\":{\"xy\":{\"x\":0.5,\"y\":0.4}}},{\"id\":\"p1\",\"type\":\"light\",\"on\":{\"on\":false}}]}"); }
                if (request.Contains("/resource/device")) { return Tuple.Create(200, "{\"errors\":[],\"data\":[{\"id\":\"d1\",\"type\":\"device\",\"metadata\":{\"name\":\"Essen links\"}},{\"id\":\"d9\",\"type\":\"device\"}]}"); }
                if (request.Contains("/resource/room")) { return Tuple.Create(200, "{\"errors\":[],\"data\":[{\"id\":\"r1\",\"type\":\"room\",\"metadata\":{\"name\":\"Sim\"},\"children\":[{\"rid\":\"d1\",\"rtype\":\"device\"}],\"services\":[{\"rid\":\"g1\",\"rtype\":\"grouped_light\"}]}]}"); }
                return Tuple.Create(200, "{\"errors\":[],\"data\":[{\"id\":\"z1\",\"type\":\"zone\",\"metadata\":{\"name\":\"Desk\"},\"children\":[{\"rid\":\"l1\",\"rtype\":\"light\"}],\"services\":[]}]}");
            };

            using (var server = new HttpsServer(handler))
            using (var other = new HttpsServer(handler))
            {
                BridgeInfo info;
                using (var client = new HueClient(server.Host, null, null))
                {
                    info = await client.GetInfoAsync(CancellationToken.None);
                    Check(info.Id == "001788FFFE000001" && info.Certificate.Length == 64, "bridge data and certificate");
                    Check(await ErrorOf(() => client.CreateKeyAsync(CancellationToken.None)) == HueError.LinkButtonNotPressed, "button not pressed");
                    pressed = true;
                    Check(await client.CreateKeyAsync(CancellationToken.None) == "the-key", "key created");
                    Check(await ErrorOf(() => client.GetLightsAsync(CancellationToken.None)) == HueError.Unauthorized, "without key");
                }
                using (var client = new HueClient(server.Host, "the-key", info.Certificate))
                {
                    var lights = await client.GetLightsAsync(CancellationToken.None);
                    Check(lights.Count == 2 && lights[0].Name == "Büro" && lights[0].Brightness == 42.5 && !lights[0].Mirek.HasValue && lights[0].X == 0.5, "light");
                    Check(!lights[1].CanDim && lights[0].CanSignal && !lights[1].CanSignal, "plug cannot be dimmed; signaling");
                    var names = await client.GetDeviceNamesAsync(CancellationToken.None);
                    Check(names.Count == 1 && names["d1"] == "Essen links", "device names");
                    HueClient.ApplyDeviceNames(lights, names);
                    Check(lights[0].Name == "Essen links" && lights[1].Name == "", "name from the Hue app; unchanged without a device");
                    var twins = new List<HueLight> { new HueLight { DeviceId = "d1", Name = "Top" }, new HueLight { DeviceId = "d1", Name = "Bottom" } };
                    HueClient.ApplyDeviceNames(twins, names);
                    Check(twins[0].Name == "Essen links – Top" && twins[1].Name == "Essen links – Bottom", "device with several lights");
                    var rooms = await client.GetRoomsAsync(CancellationToken.None);
                    Check(string.Join(",", rooms.Select(x => x.Kind + ":" + x.Name)) == "Room:Sim,Zone:Desk,Group:TV,Entertainment:Cinema", "room, zone, group and entertainment area; no helper groups");
                    Check(rooms[0].GroupedLightId == "g1" && rooms.All(x => x.Contains(lights[0]) && !x.Contains(lights[1])), "lights of all kinds");
                    outdated = false;
                    rooms = await client.GetRoomsAsync(CancellationToken.None);
                    Check(rooms.Count == 4 && rooms[3].Contains(lights[0]), "entertainment area by its positions");
                    groupsStatus = 404;
                    rooms = await client.GetRoomsAsync(CancellationToken.None);
                    Check(rooms.Count == 3 && rooms.All(x => x.Kind != RoomKind.Group), "without the old API");
                    groupsStatus = 200;
                    await client.PutGroupAsync("g1", new JObject { ["on"] = new JObject { ["on"] = true } }, CancellationToken.None);
                    Check(lastPut.StartsWith("PUT /clip/v2/resource/grouped_light/g1 ") && lastPut.EndsWith("{\"on\":{\"on\":true}}"), "group command: " + lastPut);
                    status = 429;
                    Check(await ErrorOf(() => client.GetLightsAsync(CancellationToken.None)) == HueError.Busy, "busy");
                    status = 200;
                }
                using (var client = new HueClient(other.Host, "the-key", info.Certificate))
                {
                    Check(await ErrorOf(() => client.GetLightsAsync(CancellationToken.None)) == HueError.CertificateChanged, "foreign certificate is rejected");
                }
            }
            using (var client = new HueClient("127.0.0.1:1", "the-key", "x"))
            {
                Check(await ErrorOf(() => client.GetLightsAsync(CancellationToken.None)) == HueError.Unreachable, "not reachable");
            }
        }

        private static async Task<HueError?> ErrorOf(Func<Task> action)
        {
            try { await action(); }
            catch (HueException ex) { return ex.Error; }
            return null;
        }
    }
}
