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
using User.SimDaylightPlugin;
using User.SimDaylightPlugin.Govee;
using User.SimDaylightPlugin.Hue;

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
            _folder = Path.Combine(Path.GetTempPath(), "SimDaylight-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
            try
            {
                Run("Times and curve", TestCurve);
                Run("Colors", TestColors);
                Run("Mode", TestMode);
                Run("Game data", TestGameData);
                Run("Settings", TestSettings);
                Run("Simulations and switch", TestPlugin);
                Run("Export and import", TestTransfer);
                Run("Languages", () => TestLanguages(args[0]));
                Run("Drive, pause, end", () => TestDrive().Wait());
                Run("Selection and lights that are off", () => TestSelection().Wait());
                Run("Color control", () => TestColorControl().Wait());
                Run("Color preview", () => TestPreview().Wait());
                Run("Highest brightness", () => TestHighest().Wait());
                Run("Maximum brightness", () => TestMaximum().Wait());
                Run("Calibration", () => TestCalibration().Wait());
                Run("Sunrise and sunset test", () => TestGlow().Wait());
                Run("Repeated switching commands", () => TestRepeat().Wait());
                Run("Restore", TestRestoreBodies);
                Run("Errors and crash", () => TestErrors().Wait());
                Run("Day/night test", () => TestCycle().Wait());
                // These wait for real loops and connections, so they run at the same time.
                GoveeTests.Initialize(_folder, Check);
                RunTogether(new Dictionary<string, Action>
                {
                    { "Background loop", TestLoop },
                    { "Background loop with repetitions", TestRepeatLoop },
                    { "Govee lights", GoveeTests.Run },
                    { "Govee loop", GoveeTests.TestLoop },
                    { "Govee and Hue, selection", () => GoveeTests.TestWholeDay(false) },
                    { "Govee and Hue, whole room", () => GoveeTests.TestWholeDay(true) },
                    { "Govee client", () => GoveeTests.TestNetwork().Wait() },
                    { "HTTPS client", () => TestClient().Wait() },
                    { "Update", () => UpdateTests.Run(_folder, Check).Wait() }
                });
            }
            finally { Directory.Delete(_folder, true); }
            Console.WriteLine(_checks + " checks, " + _failures + " failures");
            return _failures == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try { test(); }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _failures);
                Console.WriteLine("  FAILED: " + name + ": " + ex.GetBaseException());
            }
            Console.WriteLine(watch.Elapsed.TotalSeconds.ToString("0.0").PadLeft(6) + " s  " + name);
        }

        private static void RunTogether(Dictionary<string, Action> tests)
        {
            Task.WaitAll(tests.Select(t => Task.Factory.StartNew(() => Run(t.Key, t.Value), TaskCreationOptions.LongRunning)).ToArray());
        }

        private static void Check(bool condition, string message)
        {
            Interlocked.Increment(ref _checks);
            if (condition) { return; }
            Interlocked.Increment(ref _failures);
            Console.WriteLine("  FAILED: " + message);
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
            TestTwilight();
            TestSmoothing();
        }

        private static void TestSmoothing()
        {
            // Largest change of the slope while the lights are on, as the smoothing calculates it
            Func<double[], double> corner = c => Enumerable.Range(0, 1440).Where(t => Enumerable.Range(t - 5, 11).All(i => c[(i + 1440) % 1440] > 0)).Max(t => Math.Abs(c[(t + 5) % 1440] - 2 * c[t] + c[(t + 1435) % 1440]) / 5);
            var evo = new SimSchedule { Sunrise = "04:45", Sunset = "19:30", SunriseGlowStart = "03:30", SunriseGlowEnd = "06:30", SunsetGlowStart = "19:00", SunsetGlowEnd = "20:45", RampUp = 1.2, DawnMinutes = 30, DuskMinutes = 30 };
            var sims = new[] { evo, new SimSchedule(), new SimSchedule { Sunrise = "10:00", Sunset = "00:15", RampUp = 2, RampDown = 2, DuskMinutes = 5 }, new SimSchedule { SunriseGlowStart = "02:00", SunriseGlowEnd = "05:00", SunsetGlowStart = "20:00", SunsetGlowEnd = "01:00" }, new SimSchedule { SunriseGlowStart = "05:00", SunriseGlowEnd = "05:00", SunsetGlowStart = "19:58", SunsetGlowEnd = "20:03" } };
            foreach (var sim in sims)
            foreach (var night in new[] { 0, 10, 100 })
            foreach (var boost in new[] { 1.0, 3, 10 })
            {
                var s = new PluginSettings { ColorEnabled = true, SunriseGlow = true, SunsetGlow = true, SunriseBoostEnabled = boost > 1, SunsetBoostEnabled = boost > 1, SunriseBoost = boost, SunsetBoost = boost, NightBrightness = night, DayBrightness = 80, MinimumBrightness = 6 };
                var levels = new List<List<LightTarget>>();
                for (var level = 0; level <= 2; level++)
                {
                    s.CurveSmoothing = level;
                    levels.Add(Enumerable.Range(0, 1440).Select(t => ColorCurve.TargetAt(t, sim, s)).ToList());
                }
                for (var level = 1; level <= 2; level++)
                {
                    var name = sim.Sunrise + " night " + night + " boost " + boost + " level " + level + ": ";
                    var pairs = levels[0].Zip(levels[level], (a, b) => new { a, b }).ToList();
                    Check(pairs.All(x => x.b.Brightness >= x.a.Brightness - 1e-9 && x.b.ColorBrightness >= x.a.ColorBrightness - 1e-9), name + "never darker");
                    Check(pairs.All(x => x.b.IsOff == x.a.IsOff && x.b.IsColorOff == x.a.IsColorOff), name + "on and off at the same times");
                    Check(pairs.All(x => x.b.ColorBrightness <= Math.Max(80, night) + 1e-9), name + "never above the highest brightness");
                    Check(pairs.All(x => x.a.Mirek == x.b.Mirek && x.a.Glow == x.b.Glow), name + "same color");
                }
            }

            // Values of a real course with sharp corners
            var p = new PluginSettings { ColorEnabled = true, SunriseGlow = true, SunsetGlow = true, SunriseBoostEnabled = true, SunsetBoostEnabled = true, SunriseBoost = 3, SunsetBoost = 3, NightBrightness = 0, MinimumBrightness = 6 };
            Func<double[]> colors = () => Enumerable.Range(0, 1440).Select(t => { var x = ColorCurve.TargetAt(t, evo, p); return x.IsColorOff ? 0 : x.ColorBrightness; }).ToArray();
            var raw = colors();
            p.CurveSmoothing = 1;
            var normal = colors();
            Check(ColorCurve.TargetAt(390, evo, p).ColorBrightness > 85 && Math.Abs(normal[270] - 68) < 2 && Math.Abs(normal[1140] - 58) < 2, "normal: " + normal[270] + " " + normal[390] + " " + normal[1140]);
            Check(Math.Abs(ColorCurve.TargetAt(270.5, evo, p).ColorBrightness - (normal[270] + normal[271]) / 2) < 0.6, "between two minutes");
            Check(corner(normal) < corner(raw) * 0.4, "corners are smaller: " + corner(raw) + " " + corner(normal));
            Check(Enumerable.Range(450, 600).All(t => Math.Abs(normal[t] - raw[t]) < 0.01), "nothing changes away from the corners");
            p.CurveSmoothing = 2;
            var strong = colors();
            Check(corner(strong) < corner(normal) && Math.Abs(strong[270] - 83) < 2, "strong: " + corner(strong) + " " + strong[270]);
            evo.RampUp = 0.5;
            Check(Math.Abs(colors()[290] - strong[290]) > 0.5, "a changed setting applies immediately");
            p.CurveSmoothing = 3;
            p.CurveSmoothing = -1;
            Check(p.CurveSmoothing == 2 && new PluginSettings().CurveSmoothing == 0, "invalid level is ignored, off by default");
        }

        private static void TestTwilight()
        {
            Func<int, SimSchedule, double> at = (t, sim) => DaylightCurve.Target((t + 1440) % 1440, sim, 0, 100, 5).Brightness;
            foreach (var times in new[] { "05:00-20:00", "04:45-19:30", "10:00-01:00", "09:00-16:00", "03:00-23:00" })
            {
                Func<int, int, SimSchedule> create = (dawn, dusk) => new SimSchedule { Sunrise = times.Substring(0, 5), Sunset = times.Substring(6), DawnMinutes = dawn, DuskMinutes = dusk };
                var normal = create(0, 0);
                int up = normal.SunriseMinutes, down = normal.SunsetMinutes, day = (down - up + 1440) % 1440;
                Check(normal.Dawn == normal.Dusk && normal.Dawn > SimSchedule.MinTwilight && normal.Dawn < SimSchedule.MaxTwilight, times + ": by the length of the day " + normal.Dawn);
                Check(at(up - normal.Dawn, normal) == 0 && at(up - normal.Dawn + 1, normal) > 0, times + ": first light");
                foreach (var minutes in new[] { 5, 30, 77, 120 })
                {
                    var sim = create(minutes, 0);
                    var name = times + " " + minutes + ": ";
                    Check(at(up - minutes, sim) == 0 && at(up - minutes + 1, sim) >= 5, name + "first light");
                    Check(Enumerable.Range(0, day + 1).All(t => at(up + t, sim) == at(up + t, normal)), name + "same day");
                    Check(Enumerable.Range(0, (1440 - day) / 2).All(t => at(down + t, sim) == at(down + t, normal)), name + "dusk does not change");
                    Check(Enumerable.Range(0, minutes).All(t => at(up - t, sim) >= at(up - t - 1, sim)), name + "always rising");
                    sim = create(0, minutes);
                    Check(at(down + minutes, sim) == 0 && at(down + minutes - 1, sim) >= 5 && at(up - 20, sim) == at(up - 20, normal), name + "dark after sunset");
                }
            }
            var night = new SimSchedule { Sunrise = "02:00", Sunset = "01:00", DawnMinutes = 120, DuskMinutes = 120 };
            Check(DaylightCurve.TwilightMinutes(night, true) == 30 && at(90, night) == 0 && at(119, night) > at(100, night) && at(100, night) > 0, "short night: half of it each");
            for (var length = 1; length < 1440; length++)
            {
                var sim = new SimSchedule { Sunrise = "00:00", Sunset = ClockTime.Format(length), DawnMinutes = 60, DuskMinutes = 60 };
                if (Enumerable.Range(0, 144).Any(t => double.IsNaN(at(t * 10, sim)))) { Check(false, "not a number with a day of " + length); }
            }
            // White of the night, also without a glow
            var s = new PluginSettings { NightKelvin = 4000 };
            var slow = new SimSchedule { DuskMinutes = 100 };
            Func<int, double> kelvin = t => ColorMath.Mirek(ColorCurve.TargetAt(t, slow, s).Mirek);
            Check(kelvin(1200 + 60) < 3900 && Math.Abs(kelvin(1200 + 100) - 4000) < 1, "the white changes until it is dark: " + kelvin(1260) + " " + kelvin(1300));

            var changed = new List<string>();
            slow.PropertyChanged += (o, e) => changed.Add(e.PropertyName);
            slow.Sunrise = "06:00";
            Check(changed.Contains("Dawn") && slow.DawnMinutes == 0 && slow.Dusk == 100, "the natural value follows the times");
            slow.Dawn = 500; slow.Dusk = 1;
            Check(slow.DawnMinutes == 120 && slow.DuskMinutes == 5, "limits of the twilight");
            Check(JsonConvert.DeserializeObject<SimSchedule>("{}").DawnMinutes == 0, "natural twilight after an update");
            slow.Reset();
            Check(slow.DawnMinutes == 0 && slow.DuskMinutes == 0 && slow.Dawn == new SimSchedule().Dawn, "twilight reset");
        }

        private static void TestBias()
        {
            var s = new PluginSettings { ColorEnabled = true, SunriseGlow = true, SunsetGlow = true, SunriseBoostEnabled = true };
            var sim = new SimSchedule { Sunrise = "04:45", Sunset = "19:30", SunriseGlowStart = "03:30", SunriseGlowEnd = "07:00", SunsetGlowStart = "18:00", SunsetGlowEnd = "20:10" };
            foreach (var night in new[] { 0, 10 })
            {
                s.NightBrightness = night;
                s.SunriseGlowBias = s.SunsetGlowBias = 50;
                var normal = Enumerable.Range(0, 1440).Select(t => ColorCurve.TargetAt(t, sim, s).ColorBrightness).ToList();
                foreach (var bias in new[] { 20, 35, 50, 65, 80 })
                {
                    s.SunriseGlowBias = s.SunsetGlowBias = bias;
                    var name = "night " + night + " bias " + bias + ": ";
                    var all = Enumerable.Range(0, 1440).Select(t => ColorCurve.TargetAt(t, sim, s)).ToList();
                    Check(all.Select(x => x.ColorBrightness).SequenceEqual(normal), name + "same brightness");
                    foreach (var part in new[] { new { From = 210, To = 420, Start = s.SunriseGlowStartColor, End = s.SunriseGlowColor }, new { From = 1080, To = 1210, Start = s.SunsetGlowStartColor, End = s.SunsetGlowColor } })
                    {
                        Xy start = ColorMath.FromHex(part.Start), end = ColorMath.FromHex(part.End);
                        var glow = all.Skip(part.From).Take(part.To - part.From).ToList();
                        Check(!glow[1].GlowColor.Differs(start, 1e-6) && !glow.Last().GlowColor.Differs(end, 1e-6), name + "begins with the start color and ends with the end color");
                        Check(glow.Any(x => x.Glow > 0.999 && !x.GlowColor.Differs(start, 1e-3)) && glow.Any(x => x.Glow > 0.999 && !x.GlowColor.Differs(end, 1e-3)), name + "both colors are fully reached");
                        var middle = glow[(int)Math.Round((part.To - part.From) * bias / 100.0)];
                        // With the lights off at night, the sunset glow lasts until they go off, two minutes longer.
                        Check(!middle.GlowColor.Differs(start.Towards(end, 0.5), 0.02), name + "middle of the change");
                    }
                    for (var t = 211; t < 1439; t++) { if (t != 1209 && !all[t].IsColorOff && !all[t + 1].IsColorOff && all[t].Color.Differs(all[t + 1].Color, 0.05)) { Check(false, name + "color jumps at " + t); } }
                }
            }
            s.SunriseGlowBias = 0; s.SunsetGlowBias = 100;
            Check(s.SunriseGlowBias == 20 && s.SunsetGlowBias == 80, "limits of the bias");
            Check(JsonConvert.DeserializeObject<PluginSettings>("{}").SunsetGlowBias == 50, "bias after an update");
            s.ResetColors();
            Check(s.SunriseGlowBias == 50 && s.SunsetGlowBias == 50, "default bias");
        }

        private static void TestNight()
        {
            var s = new PluginSettings { ColorEnabled = true, SunriseGlow = true, SunsetGlow = true, SunsetBoostEnabled = true, NightGlow = true, NightGlowMiddleColor = "#00FF00", NightGlowEndColor = "#FF0000" };
            var sim = new SimSchedule { Sunrise = "05:00", Sunset = "19:30", SunriseGlowStart = "03:30", SunriseGlowEnd = "06:15", SunsetGlowStart = "18:30", SunsetGlowEnd = "20:45" };
            Func<int, LightTarget> at = t => ColorCurve.TargetAt((t + 1440) % 1440, sim, s);
            Func<string> times = () => { var x = NightGlow.ChangeTimes(sim, s); return x == null ? "none" : ClockTime.Format(x[0]) + " " + ClockTime.Format(x[1]); };
            Func<int, string, bool> shows = (t, color) => at(t).Glow > 0.999 && !at(t).Color.Differs(ColorMath.FromHex(color), 0.002);
            Check(times() == "22:59 01:16", "times of the changes: " + times());
            Check(shows(1244, s.SunsetGlowColor) && shows(1310, s.NightGlowStartColor) && shows(7, "#00FF00") && shows(140, "#FF0000") && shows(210, s.SunriseGlowStartColor), "from the sunset glow over three colors to the sunrise glow");
            var first = ColorMath.FromHex(s.NightGlowStartColor);
            Check(!at(1379).Color.Differs(first.Towards(ColorMath.FromHex("#00FF00"), 0.5), 0.01), "halfway at the time shown");
            Check(Enumerable.Range(1245, 405).All(t => at(t).Glow == 1 && Math.Abs(at(t).ColorBrightness - 10) < 1e-6), "brightness of the night, never a white");
            Check(Enumerable.Range(1260, 360).All(t => at(t).IsOff) && !at(750).IsOff && !at(1160).IsOff && !at(320).IsOff, "the other lights are off at night only");
            Action<string> checkSteps = name =>
            {
                for (var t = 0; t < 1440; t++)
                {
                    LightTarget x = at(t), y = at(t + 1);
                    if (!x.IsColorOff && !y.IsColorOff && x.Color.Differs(y.Color, 0.05)) { Check(false, name + ": color jumps at " + t); }
                    if (Math.Abs((x.IsColorOff ? 0 : x.ColorBrightness) - (y.IsColorOff ? 0 : y.ColorBrightness)) > 8) { Check(false, name + ": brightness jumps at " + t); }
                }
            };
            checkSteps("three colors");

            // Darkness instead of a color
            s.NightGlowMiddleOff = true;
            Check(at(7).IsColorOff && !at(1310).IsColorOff && !at(140).IsColorOff && shows(1375, s.NightGlowStartColor) && shows(80, "#FF0000"), "dark in the middle: off in the last color, on in the next one");
            checkSteps("dark middle");
            s.CurveSmoothing = 2;
            Check(at(7).IsColorOff && at(1310).ColorBrightness < 14, "smoothing keeps the darkness");
            s.CurveSmoothing = 0;
            s.NightGlowMiddleOff = false;
            s.NightGlowStartOff = s.NightGlowEndOff = true;
            Check(shows(1250, s.SunsetGlowColor) && at(1310).IsColorOff && !at(7).IsColorOff && at(140).IsColorOff && shows(200, s.SunriseGlowStartColor), "only the middle is lit");
            checkSteps("dark sides");
            s.NightGlowMiddleOff = true;
            Check(Enumerable.Range(1300, 280).All(t => at(t).IsColorOff && !ColorCurve.HasGlow((t + 1440) % 1440, sim, s)), "completely dark night, nothing changes");

            // One color for the whole night, whatever is dark otherwise
            s.NightGlowGradient = false;
            Check(shows(1300, "#00FF00") && shows(7, "#00FF00") && shows(160, "#00FF00") && !ColorCurve.HasGlow(7, sim, s) && ColorCurve.HasGlow(1255, sim, s), "one color");
            checkSteps("one color");
            s.NightGlowGradient = true;
            s.NightGlowStartOff = s.NightGlowMiddleOff = s.NightGlowEndOff = false;

            // Without the glows beside it, the night begins and ends with the darkness
            s.SunriseGlow = s.SunsetGlow = false;
            int dusk = DaylightCurve.TwilightMinutes(sim, false), dawn = DaylightCurve.TwilightMinutes(sim, true);
            Check(at(1169).Glow == 0 && at(1170 + dusk / 2).Glow > 0.3 && at(1170 + dusk / 2).Glow < 0.7 && shows(1170 + dusk, s.NightGlowStartColor) && shows(300 - dawn, "#FF0000") && at(301).Glow == 0, "fades in with the dusk and out with the dawn");
            checkSteps("without the other glows");
            s.NightGlowStartOff = true;
            checkSteps("dark after the dusk");
            Check(at(1170 + dusk + 5).IsColorOff, "dark after the dusk");
            s.NightGlowStartOff = false;

            // Without an effect
            s.SunriseGlow = s.SunsetGlow = true;
            Func<List<LightTarget>> all = () => Enumerable.Range(0, 1440).Select(at).ToList();
            Action<string> checkUnused = name =>
            {
                var with = all();
                s.NightGlow = false;
                Check(with.SequenceEqual(all()), "no night glow: " + name);
                s.NightGlow = true;
            };
            s.NightBrightness = 0;
            checkUnused("lights off at night");
            s.NightBrightness = 10;
            sim.UseColor = false;
            checkUnused("sim without color");
            sim.UseColor = true;
            var night = new SimSchedule { Sunrise = "02:00", Sunset = "23:00", SunriseGlowStart = "00:30", SunriseGlowEnd = "03:00", SunsetGlowStart = "22:00", SunsetGlowEnd = "01:00" };
            Check(NightGlow.ChangeTimes(night, s) == null && Enumerable.Range(0, 1440).All(t => { var x = ColorCurve.TargetAt(t, night, s); return !double.IsNaN(x.ColorBrightness) && !x.IsColorOff; }), "no time left between the glows");

            // The times follow the ones of the sim, the setting stays
            sim.SunsetGlowEnd = "21:45";
            Check(times() == "23:39 01:36", "later end of the sunset glow: " + times());
            sim.Reset();
            s.SunriseGlow = s.SunsetGlow = false;
            var before = times();
            sim.DuskMinutes = 120;
            Check(times() != before, "with the dusk");

            // Limits: the changes keep their distance, whatever is loaded first
            s.NightGlowBiasEnd = 95; s.NightGlowBiasStart = 2;
            Check(s.NightGlowBiasStart == 10 && s.NightGlowBiasEnd == 90, "limits at the edges");
            s.NightGlowBiasStart = 70; s.NightGlowBiasEnd = 85;
            foreach (var json in new[] { JsonConvert.SerializeObject(s), "{\"NightGlowBiasEnd\":85,\"NightGlowBiasStart\":70}" })
            {
                var loaded = JsonConvert.DeserializeObject<PluginSettings>(json);
                Check(loaded.NightGlowBiasStart == 70 && loaded.NightGlowBiasEnd == 85, "changes saved and loaded");
            }
            s.NightGlowBiasEnd = 20;
            Check(s.NightGlowBiasEnd == 80, "distance between the changes");
            for (var a = 10; a <= 80; a += 5)
            for (var b = a + 10; b <= 90; b += 5)
            {
                var shape = new NightGlow.Shape(a, b);
                Check(shape.FadeIn > 0 && shape.FirstStart > shape.FadeIn && shape.SecondStart >= shape.FirstEnd && shape.SecondEnd < 1 - shape.FadeOut && shape.FadeOut > 0, "every color is reached with " + a + " and " + b);
            }
            s.NightGlowMiddleOff = true;
            s.ResetColors();
            Check(s.NightGlow && s.NightGlowGradient && !s.NightGlowMiddleOff && s.NightGlowBiasStart == 33 && s.NightGlowBiasEnd == 67 && s.NightGlowMiddleColor == "#8C28FF", "default night glow");
            var fresh = JsonConvert.DeserializeObject<PluginSettings>("{}");
            Check(!fresh.NightGlow && fresh.NightGlowGradient, "night glow is off by default, also after an update");
            Check(ColorCurve.ChangeTime(false, new SimSchedule(), s) == 315 && ColorCurve.ChangeTime(true, new SimSchedule(), s) == 1185, "times of the other changes");
            Check(!ColorCurve.ChangeTime(true, new SimSchedule { SunsetGlowStart = "20:00", SunsetGlowEnd = "20:00" }, s).HasValue, "no time for a glow of 0 minutes");
        }

        /// <summary>At night, only the color lights are on, unless the glow is dark; both tests show it.</summary>
        private static async Task TestNightLights()
        {
            var r = ColorRig();
            var before = r.State();
            var s = r.Settings;
            s.SunriseGlow = s.SunsetGlow = s.NightGlow = s.NightGlowMiddleOff = true;
            var schedule = r.Controller.Schedule;
            string colors = "color,colorwhite,gradient,off";
            Func<string> lit = () => string.Join(",", r.Bridge.Lights.Where(l => l.On).Select(l => l.Id));
            await r.Run(10, true, true, 750);
            Check(r.Bridge.Lights.All(l => l.On), "all on during the day");
            for (var t = 1140; t < 1290; t += 3) { await r.Run(5, true, true, t); }
            Check(lit() == colors && r.Controller.HighestBrightness == 10, "21:30: only the color lights: " + lit() + " " + r.Controller.HighestBrightness);
            for (var t = 1290; t < 1460; t += 3) { await r.Run(5, true, true, t % 1440); }
            Check(lit() == "", "00:20: dark: " + lit());
            var number = r.Bridge.Commands.Count;
            for (var t = 20; t < 200; t += 3) { await r.Run(5, true, true, t); }
            Check(lit() == colors, "03:20: only the color lights again: " + lit());
            Check(r.Bridge.Commands.Skip(number).Where(c => c.Contains("\"on\":true")).All(c => c.Contains("\"xy\"") && c.Contains("\"duration\":0")), "on with the color at once");
            for (var t = 200; t < 330; t += 3) { await r.Run(5, true, true, t); }
            Check(r.Bridge.Lights.All(l => l.On), "05:30: all on: " + lit());

            // Without a color light in the system, all lights are off at night, too
            s.ColorExcludedIds = r.Bridge.Lights.Select(l => l.Id).ToList();
            await r.Run(10, true, true, 1320);
            Check(lit() == "", "lights without colors only: " + lit());
            s.ColorExcludedIds = new List<string>();
            await r.Run(8, false, false, null);
            Check(r.State() == before, "restored after the night");

            Check(r.Controller.StartNightTest(schedule) && r.Controller.Test is NightTest, "test of the night");
            bool dark = false, colored = false;
            for (var i = 0; i < 300; i++)
            {
                await r.Run(0.25, false, false, null);
                dark |= lit() == "";
                colored |= lit() == colors;
            }
            Check(dark && colored && r.Controller.Test.Pass >= 2, "the night is shown again and again: " + dark + " " + colored + " " + r.Controller.Test.Pass);
            r.Controller.Test.Cancel();
            await r.Run(3, false, false, null);
            Check(r.State() == before && r.Controller.Test == null, "restored after the test of the night");

            // The day-night cycle test shows every change, but no long time without one
            var test = new CycleTest(schedule, s);
            var now = new DateTime(2026, 1, 1);
            var seen = new HashSet<int>();
            GameSnapshot game;
            var seconds = 0.0;
            for (; seconds < 300 && (game = test.Next(now)) != null; seconds += 0.25, now = now.AddSeconds(0.25)) { seen.Add((int)game.TimeOfDay.Value); }
            var changes = Enumerable.Range(0, 1440).Where(t => ColorCurve.HasGlow(t, schedule, s)).ToList();
            Check(changes.All(t => Enumerable.Range(t - 3, 7).Any(seen.Contains)) && seconds > 60 && seconds < 185, "day-night cycle test with the night glow: " + seconds + " s");
        }

        private static void TestColors()
        {
            TestNight();
            TestBias();
            var red = ColorMath.FromRgb(255, 0, 0);
            Check(!red.Differs(new Xy(0.6915, 0.3083), 0.0001) && !ColorMath.FromRgb(0, 255, 0).Differs(new Xy(0.17, 0.7), 0.0001)
                && !ColorMath.FromRgb(0, 0, 255).Differs(new Xy(0.1532, 0.0475), 0.0001), "strongest colors of the lights");
            Check(!ColorMath.FromRgb(255, 255, 255).Differs(new Xy(0.3127, 0.3290), 0.0005), "white in the center");
            foreach (var hex in new[] { "#FF8C69", "#6E9BFF", "#FFFFFF", "#FF0000", "#00FF00", "#0000FF" })
            {
                byte sr, sg, sb;
                ColorMath.ToRgb(ColorMath.FromHex(hex), out sr, out sg, out sb);
                Check(!ColorMath.FromRgb(sr, sg, sb).Differs(ColorMath.FromHex(hex), 0.003) && Math.Max(sr, Math.Max(sg, sb)) == 255, "screen color of " + hex + ": " + sr + "," + sg + "," + sb);
            }
            var white = ColorMath.FromRgb(255, 255, 255);
            Check(!white.Differs(ColorMath.FromKelvin(6500), 0.01), "white is about 6500 K");
            Check(!ColorMath.FromKelvin(2222).Differs(ColorMath.FromKelvin(2223), 0.001) && !ColorMath.FromKelvin(4000).Differs(ColorMath.FromKelvin(4001), 0.001), "no jump between the ranges");
            Check(Math.Abs(ColorMath.FromKelvin(2700).X - 0.4599) < 0.002 && Math.Abs(ColorMath.FromKelvin(2700).Y - 0.4106) < 0.002, "2700 K");
            foreach (var hex in new[] { "#FF0000", "#FF8C69", "#00FF00", "#7F00FF", "#FFFFFF" })
            {
                byte r, g, b, r2, g2, b2;
                double hue, saturation;
                Check(ColorMath.TryParseHex(hex, out r, out g, out b), "valid: " + hex);
                ColorMath.ToHue(r, g, b, out hue, out saturation);
                ColorMath.FromHue(hue, saturation, out r2, out g2, out b2);
                Check(Math.Abs(r - r2) <= 1 && Math.Abs(g - g2) <= 1 && Math.Abs(b - b2) <= 1, "hue and back: " + hex);
            }

            var s = new PluginSettings();
            var schedule = new SimSchedule();
            Func<double, LightTarget> at = t =>
            {
                var target = new LightTarget { Brightness = 50 };
                ColorCurve.Apply(ref target, t, schedule, s);
                return target;
            };
            Func<double, double> kelvin = t => ColorMath.Mirek(at(t).Mirek);
            Near(5500, kelvin(750), "noon");
            Near(2000, kelvin(0), "midnight");
            Near(2200, kelvin(300), "sunrise");
            Near(2200, kelvin(1200), "sunset");
            Check(kelvin(360) > 2800 && kelvin(360) < 3300, "one hour after sunrise: " + kelvin(360));
            for (var t = 0; t < 750; t++) { if (kelvin(t + 1) < kelvin(t) - 1e-6) { Check(false, "gets cooler all morning, at " + t); } }
            Check(Enumerable.Range(0, 1440).All(t => at(t).Glow == 0), "no glow by default");

            s.SunriseGlow = true;
            Near(1, at(300).Glow, "full at sunrise");
            Check(at(269).Glow == 0 && at(280).Glow > 0.3 && at(280).Glow < 0.6 && at(330).Glow == 1 && at(350).Glow < 0.6 && at(360).Glow == 0, "glow from 04:30 to 06:00");
            schedule.SunriseGlowEnd = "08:00";
            schedule.SunriseGlowStart = "05:00";
            Check(at(300).Glow == 0 && at(390).Glow == 1 && at(480).Glow == 0, "glow at other times");
            schedule.SunriseGlowEnd = "05:00";
            Check(Enumerable.Range(0, 1440).All(t => at(t).Glow == 0 && !ColorCurve.HasGlow(t, schedule, s)), "no glow with 0 minutes");
            s.SunriseGlow = false;
            var plain = Enumerable.Range(0, 1440).Select(m => kelvin(m)).ToList();
            s.SunriseGlow = true;
            Check(Enumerable.Range(0, 1440).All(m => Math.Abs(kelvin(m) - plain[m]) < 1e-6), "0 minutes: white as without a glow");
            schedule.Reset();
            Check(Enumerable.Range(750, 690).All(t => at(t).Glow == 0), "no sunset glow");
            Xy blue = ColorMath.FromHex(s.SunriseGlowStartColor), orange = ColorMath.FromHex(s.SunriseGlowColor);
            Check(!at(292.5).Color.Differs(blue, 1e-6) && !at(337.5).Color.Differs(orange, 1e-6), "start and end color of the sunrise");
            Check(!at(315).Color.Differs(blue.Towards(orange, 0.5), 1e-6), "both colors get half of the glow");
            Check(!at(280).GlowColor.Differs(blue, 1e-6) && !at(350).GlowColor.Differs(orange, 1e-6), "fades in with the start color and out with the end color");
            s.SunsetGlow = true;
            Check(!at(1162.5).Color.Differs(ColorMath.FromHex(s.SunsetGlowStartColor), 1e-6) && !at(1207.5).Color.Differs(ColorMath.FromHex(s.SunsetGlowColor), 1e-6), "start and end color of the sunset");
            for (var t = 0; t < 1440; t++)
            {
                if (at(t).Color.Differs(at((t + 1) % 1440).Color, 0.03)) { Check(false, "color jumps at " + t); }
            }
            // The white waits for the end of the sunrise glow and is back at the beginning of the sunset glow
            Check(Enumerable.Range(338, 23).Concat(Enumerable.Range(1140, 23)).All(t => Math.Abs(kelvin(t) - 2200) < 0.01), "warm white on the side of the day");
            Check(Enumerable.Range(240, 53).Concat(Enumerable.Range(1208, 53)).All(t => Math.Abs(kelvin(t) - 2000) < 0.01), "white of the night on the side of the night");
            foreach (var tone in new[] { 2000, 6500 })
            {
                s.NightKelvin = tone;
                Check(!at(270).Color.Differs(ColorMath.FromKelvin(tone), 1e-6) && !at(1230).Color.Differs(ColorMath.FromKelvin(tone), 1e-6), "glow merges into the white of the night: " + tone);
                // Between the white of the night and the color, there is no other white.
                Xy last = ColorMath.FromHex(s.SunsetGlowColor), toned = ColorMath.FromKelvin(tone);
                Check(Enumerable.Range(1208, 22).All(t => !at(t).Color.Differs(last.Towards(toned, 1 - at(t).Glow), 1e-6)), "directly from the color to the white of the night: " + tone);
            }
            s.NightKelvin = 2000;
            Check(kelvin(375) > 2250 && kelvin(375) < 2800 && kelvin(1125) > 2250 && kelvin(1125) < 2800, "changes only outside of the glow: " + kelvin(375) + ", " + kelvin(1125));
            Near(5500, kelvin(750), "white at noon with glow");
            Near(2000, kelvin(30), "white at night with glow");
            var ace = new SimSchedule { Sunrise = "04:45", Sunset = "19:20", SunriseGlowStart = "03:30", SunriseGlowEnd = "07:00", SunsetGlowStart = "18:20", SunsetGlowEnd = "20:30" };
            var early = new SimSchedule { SunriseGlowStart = "03:00", SunriseGlowEnd = "05:00" };
            var extreme = new SimSchedule { SunriseGlowEnd = "16:00", SunsetGlowStart = "09:00", SunsetGlowEnd = "07:00" };
            Func<SimSchedule, double, double> mirek = (sim, t) =>
            {
                var target = new LightTarget { Brightness = 50 };
                ColorCurve.Apply(ref target, t, sim, s);
                return target.Mirek;
            };
            Check(Math.Abs(mirek(ace, 420) - 1e6 / 2200) < 0.01 && Math.Abs(mirek(ace, 1100) - 1e6 / 2200) < 0.01, "long glow: warm at its end and start");
            Check(Math.Abs(mirek(ace, 510) - 1e6 / 5500) < 0.01 && mirek(ace, 480) > 1e6 / 5400, "long glow: day white after about 85 minutes");
            Check(Math.Abs(mirek(early, 300) - 1e6 / 2200) < 0.01 && mirek(early, 330) < 440, "glow until sunrise: white as usual");
            foreach (var sim in new[] { schedule, ace, early })
            {
                for (var t = 0; t < 1440; t++) { if (Math.Abs(mirek(sim, t) - mirek(sim, (t + 1) % 1440)) > 7) { Check(false, "white jumps at " + t); } }
            }
            for (var t = 0; t < 1440; t++) { if (Math.Abs(mirek(extreme, t) - mirek(extreme, (t + 1) % 1440)) > 30) { Check(false, "extreme glow: white jumps at " + t); } }
            // Lights off at night: they go on with the start color and off with the end color, whatever the times are
            s.NightBrightness = 0;
            s.SunriseBoostEnabled = s.SunsetBoostEnabled = true;
            s.SunriseBoost = s.SunsetBoost = 4;
            foreach (var sim in new[] { schedule, ace, new SimSchedule { SunriseGlowStart = "02:00", SunriseGlowEnd = "05:10", SunsetGlowStart = "19:50", SunsetGlowEnd = "23:00" }, new SimSchedule { Sunrise = "10:00", Sunset = "00:15", SunriseGlowStart = "09:30", SunriseGlowEnd = "11:00", SunsetGlowStart = "23:15", SunsetGlowEnd = "00:45" } })
            {
                var lit = Enumerable.Range(0, 1440).Select(t => (sim.SunriseMinutes + 720 - 1440 / 2 - 200 + t + 1440) % 1440).Select(t => ColorCurve.TargetAt(t, sim, s)).Where(x => !x.IsColorOff).ToList();
                LightTarget begin = lit.First(), finish = lit.Last();
                var name = sim.Sunrise + "-" + sim.Sunset + " " + sim.SunriseGlowStart + ": ";
                Check(begin.Glow == 1 && !begin.Color.Differs(blue, 0.002), name + "goes on with the start color, " + begin.Glow);
                Check(finish.Glow == 1 && !finish.Color.Differs(ColorMath.FromHex(s.SunsetGlowColor), 0.002), name + "goes off with the end color, " + finish.Glow);
                Check(begin.ColorBrightness < 8 && finish.ColorBrightness < 8, name + "boost fades: " + begin.ColorBrightness + ", " + finish.ColorBrightness);
                for (var i = 1; i < lit.Count; i++)
                {
                    if (lit[i].Color.Differs(lit[i - 1].Color, 0.04)) { Check(false, name + "color jumps after " + i + " minutes of light"); }
                }
            }
            var none = new SimSchedule { SunriseGlowStart = "05:00", SunriseGlowEnd = "05:00", SunsetGlowStart = "20:00", SunsetGlowEnd = "20:00" };
            Check(Enumerable.Range(0, 1440).All(t => { var x = ColorCurve.TargetAt(t, none, s); return x.Glow == 0 && x.IsOff == x.IsColorOff && x.BoostedBrightness == 0; }), "0 minutes: no glow, no boost and nothing goes on earlier");
            // The glow switches the color lights on and off at its times; the others only follow the daylight
            Func<SimSchedule, int, string> state = (sim, t) => { var x = ColorCurve.TargetAt(t, sim, s); return (x.IsColorOff ? "off" : "on") + "/" + (x.IsOff ? "off" : "on"); };
            Check(state(ace, 209) == "off/off" && state(ace, 210) == "on/off" && state(ace, 235) == "on/off" && state(ace, 250) == "on/on", "sunrise glow from 03:30: " + state(ace, 209) + " " + state(ace, 210) + " " + state(ace, 235) + " " + state(ace, 250));
            Check(state(ace, 1190) == "on/on" && state(ace, 1229) == "on/off" && state(ace, 1230) == "off/off", "sunset glow until 20:30: " + state(ace, 1229) + " " + state(ace, 1230));
            Near(s.MinimumBrightness, ColorCurve.TargetAt(210, ace, s).ColorBrightness, "begins with the lowest visible brightness");
            Check(state(early, 179) == "off/off" && state(early, 180) == "on/off" && state(early, 241) == "on/off" && state(early, 299) == "on/on" && ColorCurve.TargetAt(241, early, s).Glow == 1 && ColorCurve.TargetAt(300, early, s).Glow == 0, "glow from the dark until sunrise");
            for (var t = 210; t < 1229; t++) { if (Math.Abs(ColorCurve.TargetAt(t, ace, s).ColorBrightness - ColorCurve.TargetAt(t + 1, ace, s).ColorBrightness) > 8) { Check(false, "brightness jumps at " + t); } }
            s.SunriseGlow = false;
            Check(state(ace, 235) == "off/off", "dark without the glow");
            s.SunriseGlow = true;
            s.SunriseBoostEnabled = s.SunsetBoostEnabled = false;
            s.SunriseGlow = s.SunsetGlow = false;
            s.NightBrightness = 0;
            Check(!s.IsLitAtNight && Math.Abs(kelvin(280) - 2200) < 0.01 && Math.Abs(kelvin(1220) - 2200) < 0.01, "lights off at night: its white has no effect in the twilight");
            s.NightBrightness = 10;
            Check(s.IsLitAtNight && kelvin(280) < 2190, "lights on at night: its white is mixed in");
            s.SunriseGlow = s.SunsetGlow = true;
            // Boost: full at the horizon, fades with the glow, limited to the brightness of the day
            Check(Enumerable.Range(0, 1440).All(t => at(t).ColorBrightness == 50), "no boost by default");
            s.SunsetBoostEnabled = true;
            s.SunsetBoost = 1.5;
            Near(75, at(1200).ColorBrightness, "boost at sunset");
            Near(50, at(1200).Brightness, "calculated brightness is kept for the other lights");
            Near(50, at(300).ColorBrightness, "no boost at sunrise");
            Near(50, at(1140 - 10).ColorBrightness, "no boost without glow");
            s.SunsetBoost = 10;
            Near(100, at(1200).ColorBrightness, "limited");
            s.DayBrightness = 80;
            Near(80, at(1200).ColorBrightness, "limited to the brightness of the day");
            s.DayBrightness = 30;
            Near(50, at(1200).ColorBrightness, "never darker than calculated");
            s.DayBrightness = 100;
            s.SunsetBoost = 1;
            Near(50, at(1200).ColorBrightness, "1 changes nothing");
            s.SunsetBoost = 2;
            Func<double, LightTarget> real = t =>
            {
                var target = DaylightCurve.Target(t, schedule, 0, 100, 5);
                ColorCurve.Apply(ref target, t, schedule, s);
                return target;
            };
            for (var t = 0; t < 1440; t++)
            {
                if (real(t).IsOff != (real(t).ColorBrightness < 0.5)) { Check(false, "boost changes the time for on and off, at " + t); }
                if (!real(t).IsOff && !real(t + 1).IsOff && Math.Abs(real(t).ColorBrightness - real(t + 1).ColorBrightness) > 8) { Check(false, "boost jumps at " + t); }
            }
            s.SunsetGlow = false;
            Near(50, at(1200).ColorBrightness, "no boost while the glow is switched off");
            var tones = Enumerable.Range(0, 1440).Select(m => kelvin(m)).ToList();
            schedule.RampUp = 2;
            Check(Enumerable.Range(0, 1440).All(m => Math.Abs(kelvin(m) - tones[m]) < 1e-6), "ramps do not change the color");
            // Overlapping glows: the stronger one; glow over midnight
            s.SunriseGlow = s.SunsetGlow = true;
            var midnight = new SimSchedule { Sunrise = "10:00", Sunset = "00:15", SunriseGlowStart = "09:30", SunriseGlowEnd = "11:00", SunsetGlowStart = "23:15", SunsetGlowEnd = "00:45" };
            var night = new LightTarget { Brightness = 50 };
            ColorCurve.Apply(ref night, 22.5, midnight, s);
            Check(night.Glow == 1 && !night.Color.Differs(ColorMath.FromHex(s.SunsetGlowColor), 1e-6), "glow after midnight");
            midnight.SunsetGlowEnd = "11:59";
            var both = new LightTarget { Brightness = 50 };
            ColorCurve.Apply(ref both, 11 * 60 + 30, midnight, s);
            Check(both.Glow > 0 && !both.GlowColor.Differs(ColorMath.FromHex(s.SunsetGlowColor), 1e-6), "overlapping glows");
            s.SunsetGlow = false;
            schedule.Sunset = schedule.Sunrise;
            Check(Enumerable.Range(0, 1440).All(t => Math.Abs(kelvin(t) - 2000) < 0.01 && at(t).Glow == 0), "no day: always night");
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
            // A reported pause and its end apply at once
            var p = new ModeTracker();
            Func<bool, bool, ControlMode> pause = (track, paused) =>
            {
                now = now.AddMilliseconds(250);
                return p.Update(new GameSnapshot { GameActive = true, OnTrack = track, IsPaused = paused, TimeOfDay = 600, Utc = now }, now);
            };
            for (var i = 0; i < 5; i++) { pause(true, false); }
            Check(pause(false, true) == ControlMode.Idle && pause(true, false) == ControlMode.Driving, "pause without delay");
            Check(pause(false, false) == ControlMode.Driving && pause(false, true) == ControlMode.Idle, "pause after missing data");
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
            Check(!SimDaylight.ReadGame(null).GameActive, "null");
            var data = new GameData();
            Check(!SimDaylight.ReadGame(data).GameActive, "no game");
            SetProperty(data, "RunningGameProcessDetected", true);
            Check(SimDaylight.ReadGame(data).GameActive && !SimDaylight.ReadGame(data).OnTrack, "main menu");
            var status = new FakeStatus();
            SetProperty(status, "TimeOfDay", (TimeSpan?)TimeSpan.FromHours(5.5));
            data.NewData = status;
            SetProperty(data, "GameRunning", true);
            var game = SimDaylight.ReadGame(data);
            Check(game.OnTrack && game.TimeOfDay == 330, "driving at 05:30");
            foreach (var name in new[] { "GamePaused", "GameInMenu", "GameReplay" })
            {
                SetProperty(data, name, true);
                Check(!SimDaylight.ReadGame(data).OnTrack && SimDaylight.ReadGame(data).IsPaused, name);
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
            var f = new PluginSettings();
            Check(f.CommandFadeSeconds == 5 && f.TransitionSeconds == 2, "default fades");
            f.IntervalSeconds = 12;
            Check(f.CommandFadeSeconds == 12 && f.TransitionSeconds == 2, "continuous fade follows the interval");
            f.CommandFadeSeconds = 7;
            f.TransitionSeconds = 20;
            Check(f.TransitionSeconds == 10, "transition of at most 10 s");
            f.IntervalSeconds = 9;
            Check(f.CommandFadeSeconds == 7 && f.TransitionSeconds == 10, "a shorter fade stays");
            f.IntervalSeconds = 3;
            Check(f.CommandFadeSeconds == 3 && f.TransitionSeconds == 10, "only the fade of the commands is limited to the interval");
            f.TransitionSeconds = 1.3;
            Check(f.TransitionSeconds == 1.5, "steps of 0.5");
            var old = JsonConvert.DeserializeObject<PluginSettings>("{\"IntervalSeconds\":8,\"FadeSeconds\":4}");
            Check(old.CommandFadeSeconds == 8 && old.TransitionSeconds == 4, "update: the old fade becomes the transition");
            var sim = new SimSchedule { Simulation = "LMU", Name = "Le Mans Ultimate", Sunrise = "6:15", Sunset = "nonsense" };
            Check(sim.Sunrise == "06:15" && sim.Sunset == "20:00", "invalid time is ignored");
            Check(!sim.Enabled && !JsonConvert.DeserializeObject<SimSchedule>("{\"Simulation\":\"LMU\"}").Enabled, "switched off by default, also after an update");
            sim.Enabled = true;
            s.Simulations.Add(sim);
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
            Check(sim.UseColor && JsonConvert.DeserializeObject<SimSchedule>("{}").UseColor, "simulations use the color by default, also after an update");
            // Glow times: start <= sunrise or sunset <= end
            var g = new SimSchedule();
            Func<string> rise = () => g.SunriseGlowStart + "-" + g.SunriseGlowEnd, set = () => g.SunsetGlowStart + "-" + g.SunsetGlowEnd;
            Check(rise() == "04:30-06:00" && set() == "19:00-20:30", "default glow times");
            // Each step begins with the default times. Only the time that no longer fits moves along, the other one never does.
            foreach (var step in new[] { "05:30 04:30-06:00", "07:00 04:30-07:00", "04:00 04:00-06:00", "04:30 04:30-06:00", "06:00 04:30-06:00", "23:45 23:45-06:00" })
            {
                g.Reset();
                g.Sunrise = step.Substring(0, 5);
                Check(rise() == step.Substring(6) && set() == "19:00-20:30", "sunrise moved to " + step + ": " + rise() + ", " + set());
            }
            foreach (var step in new[] { "19:30 19:00-20:30", "18:00 18:00-20:30", "21:00 19:00-21:00", "00:15 19:00-00:15" })
            {
                g.Reset();
                g.Sunset = step.Substring(0, 5);
                Check(set() == step.Substring(6) && rise() == "04:30-06:00", "sunset moved to " + step + ": " + set() + ", " + rise());
            }
            g.Reset();
            g.Sunrise = "07:00";
            g.Sunrise = "05:00";
            Check(rise() == "04:30-07:00", "does not move back: " + rise());
            g.Sunrise = "nonsense";
            Check(rise() == "04:30-07:00", "invalid sunrise changes nothing");
            g.SunriseGlowStart = "05:20";
            Check(rise() == "05:00-07:00", "start not after the sunrise: " + rise());
            g.SunriseGlowEnd = "04:50";
            Check(rise() == "05:00-05:00", "end not before the sunrise, the same time is allowed: " + rise());
            g.Sunset = "23:45";
            g.SunsetGlowEnd = "00:30";
            g.SunsetGlowStart = "00:10";
            Check(set() == "23:45-00:30", "order over midnight: " + set());
            g.Sunset = "00:15";
            Check(set() == "23:45-00:30", "sunset moved over midnight: " + set());
            g.SunsetGlowEnd = "23:50";
            Check(set() == "23:45-00:15", "end not before the sunset after midnight: " + set());
            g.SunsetGlowEnd = "nonsense";
            Check(set() == "23:45-00:15", "invalid glow time is ignored");
            var copied = new SimSchedule();
            copied.CopyFrom(g);
            Check(copied.SunsetGlowStart == "23:45" && copied.SunsetGlowEnd == "00:15" && copied.SunriseGlowEnd == "05:00", "glow times copied");
            // Settings of older versions show the same times as before, whatever the order in the file is
            var former = JsonConvert.DeserializeObject<SimSchedule>("{\"SunriseGlowStartOffset\":-75,\"Sunrise\":\"07:00\",\"SunriseGlowEndOffset\":20,\"Sunset\":\"18:00\"}");
            former.Normalize();
            Check(former.SunriseGlowStart == "05:45" && former.SunriseGlowEnd == "07:20" && former.SunsetGlowStart == "17:00" && former.SunsetGlowEnd == "18:30", "older settings: " + former.SunriseGlowStart + "-" + former.SunriseGlowEnd);
            former.Sunrise = "08:00";
            Check(former.SunriseGlowStart == "05:45" && former.SunriseGlowEnd == "08:00", "the rule applies after loading");
            var wrongGlow = JsonConvert.DeserializeObject<PluginSettings>("{\"Simulations\":[{\"Simulation\":\"X\",\"SunriseGlowStartOffset\":50,\"SunriseGlowEndOffset\":90,\"SunsetGlowStartOffset\":-90,\"SunsetGlowEndOffset\":-9000}]}");
            wrongGlow.Normalize();
            var repaired = wrongGlow.Simulations[0];
            Check(repaired.SunriseGlowStart == "05:00" && repaired.SunriseGlowEnd == "06:30" && repaired.SunsetGlowStart == "18:30" && repaired.SunsetGlowEnd == "20:00", "glow completely after sunrise or before sunset is adjusted");
            g.Reset();
            Check(g.SunriseGlowStart == "04:30" && g.SunsetGlowEnd == "20:30", "glow times reset");
            sim.UseColor = false;
            sim.Reset();
            Check(sim.Sunrise == "05:00" && sim.RampUp == 1 && sim.RampDown == 1 && sim.Enabled && !sim.UseColor, "reset keeps the switches");
            Check(!JsonConvert.DeserializeObject<PluginSettings>("{}").ColorEnabled, "color control is off by default, also after an update");
            s.DayKelvin = 9000;
            s.NightKelvin = 100;
            Check(s.DayKelvin == 6500 && s.NightKelvin == 2000, "limits of the white tones");
            var glow = s.SunsetGlowColor;
            foreach (var wrong in new[] { null, "", "red", "#12345", "#GG0000", "#1234567" }) { s.SunsetGlowColor = wrong; }
            Check(s.SunsetGlowColor == glow, "invalid color is ignored");
            var startColor = s.SunriseGlowStartColor;
            s.SunriseGlowStartColor = "blue";
            Check(s.SunriseGlowStartColor == startColor, "invalid start color is ignored");
            s.SunriseGlowStartColor = "#445566";
            var single = JsonConvert.DeserializeObject<PluginSettings>("{\"SunriseGlowColor\":\"#123456\"}");
            Check(single.SunriseGlowColor == "#123456" && single.SunriseGlowStartColor == startColor, "color of 0.3 becomes the end color");
            s.SunsetGlowColor = "#112233";
            s.ColorEnabled = s.SunsetGlow = true;
            Check(!s.SunriseBoostEnabled && !s.SunsetBoostEnabled && s.SunriseBoost == 2, "boost is off by default");
            s.SunsetBoostText = "3,5";
            Check(s.SunsetBoost == 3.5, "boost with a comma");
            s.SunsetBoostText = "x";
            Check(s.SunsetBoost == 3.5, "invalid boost is ignored");
            s.SunsetBoostText = "00.4";
            Check(s.SunsetBoost == 1, "at least 1");
            s.SunsetBoost = 99;
            Check(s.SunsetBoost == 10, "at most 10");
            s.ResetColors();
            Check(s.SunsetBoost == 2, "default boost");
            Check(s.SunsetGlowColor == glow && s.SunriseGlowStartColor == startColor && s.DayKelvin == 5500 && s.NightKelvin == 2000 && s.ColorEnabled && s.SunsetGlow, "default colors, switches are kept");
            var broken = JsonConvert.DeserializeObject<PluginSettings>("{\"LightIds\":null,\"Simulations\":null}");
            broken.Normalize();
            Check(!broken.IsConfigured && broken.Simulations.Count == 0 && broken.TurnOnLights, "missing values");

            var secret = KeyProtector.Protect("top-secret");
            Check(!secret.Contains("top-secret") && KeyProtector.Unprotect(secret) == "top-secret", "key encrypted");
            Check(KeyProtector.Unprotect("garbage!") == "", "invalid key");
        }

        private static void TestPlugin()
        {
            var plugin = new SimDaylight();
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

        private static void TestTransfer()
        {
            var from = new SimDaylight();
            from.ActivateSimulation("AssettoCorsaEVO");
            var s = from.Settings;
            s.BridgeIp = "10.9.8.7"; s.BridgeId = "secret-id"; s.BridgeName = "secret-name"; s.BridgeCertificate = "secret-cert"; s.ProtectedKey = "secret-key";
            s.RoomId = "secret-room"; s.RoomName = "secret-room"; s.LightIds.Add("secret-light"); s.PlugIds.Add("secret-plug"); s.ColorExcludedIds.Add("secret-excluded"); s.SetMaximum("secret-maximum", 50); s.Enabled = true;
            s.IntervalSeconds = 20; s.CommandFadeSeconds = 7; s.TransitionSeconds = 3.5; s.TurnOnLights = false; s.RepeatSwitching = true; s.RepeatCount = 4;
            s.DayBrightness = 90; s.NightBrightness = 0; s.IdleBrightness = 33; s.MinimumBrightness = 8; s.CurveSmoothing = 2;
            s.ColorEnabled = true; s.DayKelvin = 5000; s.LowSunKelvin = 2400; s.NightKelvin = 2100; s.IdleKelvin = 3000; s.SunriseGlow = s.SunsetGlow = s.MenuGlow = true;
            s.SunriseGlowStartColor = "#010203"; s.SunriseGlowColor = "#111213"; s.SunsetGlowStartColor = "#212223"; s.SunsetGlowColor = "#313233"; s.MenuGlowColor = "#414243";
            s.SunriseBoostEnabled = s.SunsetBoostEnabled = true; s.SunriseBoost = 3; s.SunsetBoost = 4.5; s.SunriseGlowBias = 30; s.SunsetGlowBias = 70;
            s.NightGlow = s.NightGlowStartOff = s.NightGlowMiddleOff = s.NightGlowEndOff = true; s.NightGlowGradient = false; s.NightGlowStartColor = "#515253"; s.NightGlowMiddleColor = "#616263"; s.NightGlowEndColor = "#717273"; s.NightGlowBiasStart = 70; s.NightGlowBiasEnd = 85;
            var sim = from.ActiveSimulation;
            sim.Sunrise = "04:45"; sim.Sunset = "19:30"; sim.SunriseGlowStart = "03:30"; sim.SunriseGlowEnd = "07:00"; sim.SunsetGlowStart = "19:00"; sim.SunsetGlowEnd = "20:10";
            sim.RampUp = 1.5; sim.RampDown = 1.2; sim.DawnMinutes = 60; sim.DuskMinutes = 25; sim.Enabled = true; sim.UseColor = false;
            s.WholeRoom = s.SwitchOffOthers = false; s.GoveeCorrection = 20;
            s.GoveeLamps = new List<GoveeLamp> { new GoveeLamp { Id = "secret-lamp", Model = "H1", Name = "secret-name", Address = "10.9.8.7", Speed = GoveeSpeed.Slow, Use = GoveeUse.SwitchOff, UseColor = false, MaxBrightness = 40 } };
            // All of them are saved and loaded. A new setting also needs a value here that is not its default one.
            foreach (var pair in new[] { new object[] { s, new PluginSettings() }, new object[] { sim, new SimSchedule() }, new object[] { s.GoveeLamps[0], new GoveeLamp() } })
            {
                JObject own = JObject.FromObject(pair[0]), normal = JObject.FromObject(pair[1]);
                Check(own.Properties().All(p => !JToken.DeepEquals(p.Value, normal[p.Name])), "values that are not the default ones: " + string.Join(", ", own.Properties().Where(p => JToken.DeepEquals(p.Value, normal[p.Name])).Select(p => p.Name)));
            }
            var stored = JsonConvert.DeserializeObject<PluginSettings>(JsonConvert.SerializeObject(s));
            stored.Normalize();
            Check(JToken.DeepEquals(JObject.FromObject(stored), JObject.FromObject(s)), "all settings are saved and loaded");
            // Compared directly, too: a setting that is not saved at all would be missing on both sides above.
            foreach (var pair in new[] { new object[] { s, stored }, new object[] { sim, stored.Simulations.Single() }, new object[] { s.GoveeLamps[0], stored.GoveeLamps.Single() } })
            {
                var lost = pair[0].GetType().GetProperties().Where(p => (p.PropertyType.IsValueType || p.PropertyType == typeof(string)) && p.Name != "IsActive" && !Equals(p.GetValue(pair[0]), p.GetValue(pair[1])));
                Check(!lost.Any(), "not saved: " + string.Join(", ", lost.Select(p => p.Name)));
            }
            const SettingsParts all = SettingsParts.Global | SettingsParts.Simulation;
            var json = SettingsFile.Write(s, sim, all, "1.2.3");
            Check(!json.Contains("secret") && !json.Contains("10.9.8.7") && !json.Contains("\"BridgeIp\""), "nothing private is exported");

            // Every setting is either exported or excluded on purpose.
            var root = JObject.Parse(json);
            var exported = new[] { "Timing", "Brightness", "Color" }.SelectMany(n => ((JObject)root[n]).Properties().Select(p => p.Name)).ToList();
            var excluded = new[] { "Enabled", "BridgeIp", "BridgeId", "BridgeName", "BridgeCertificate", "ProtectedKey", "RoomId", "RoomName", "WholeRoom", "LightIds", "SwitchOffOthers", "PlugIds", "ColorExcludedIds", "GoveeLamps", "GoveeCorrection", "LightMaximums", "Simulations" };
            var settings = JObject.FromObject(s).Properties().Select(p => p.Name).ToList();
            Check(settings.OrderBy(n => n).SequenceEqual(exported.Concat(excluded).OrderBy(n => n)), "every setting is considered: " + string.Join(", ", settings.Except(exported).Except(excluded)));

            var to = new SimDaylight();
            to.ActivateSimulation("LMU");
            to.Settings.BridgeIp = "1.1.1.1";
            var before = JObject.FromObject(to.Settings).ToString();
            var file = SettingsFile.Read(json);
            Check(file.Parts == all && JObject.FromObject(to.Settings).ToString() == before, "reading changes nothing");
            var entry = to.Import(file, all);
            Check(JToken.DeepEquals(JObject.FromObject(entry), JObject.FromObject(sim)), "the sim is identical: " + JObject.FromObject(entry));
            Check(JToken.DeepEquals(JObject.Parse(SettingsFile.Write(to.Settings, entry, all, "1.2.3")), root), "all sections are identical");
            Check(to.Settings.BridgeIp == "1.1.1.1" && !to.Settings.Enabled && to.Settings.Simulations.Count == 2 && to.Settings.Simulations[0] == entry, "the rest stays, the sim is sorted in");
            to.ActivateSimulation("assettocorsaevo");
            Check(to.ActiveSimulation == entry, "the entry is used by the sim");

            // Only the chosen sections; an existing entry stays the same object, as the control uses it.
            entry.Sunrise = "08:00"; to.Settings.DayBrightness = 10; to.Settings.IntervalSeconds = 3;
            Check(to.Import(file, SettingsParts.Brightness) == null && to.Settings.DayBrightness == 90 && to.Settings.IntervalSeconds == 3 && entry.Sunrise == "08:00", "only the brightness");
            Check(to.Import(SettingsFile.Read(json.Replace("AssettoCorsaEVO", "ASSETTOCORSAEVO")), SettingsParts.Simulation) == entry && entry.Sunrise == "04:45" && entry.SunriseGlowStart == "03:30" && to.Settings.Simulations.Count == 2, "replaced, not added twice");
            var part = SettingsFile.Read(SettingsFile.Write(s, null, SettingsParts.Timing, "1"));
            Check(part.Parts == SettingsParts.Timing && part.Simulation == null && to.Import(part, all) == null && to.Settings.IntervalSeconds == 20 && to.Settings.CommandFadeSeconds == 7, "file with one section");

            Check((string)root["Plugin"] == "SimDaylight", "name of the plugin in the file");
            var former = SettingsFile.Read(json.Replace("\"SimDaylight\"", "\"DayNightCycleHUE\""));
            Check(former.Parts == all && JToken.DeepEquals(JObject.FromObject(former.Simulation), JObject.FromObject(sim)), "file with the name until 0.8.2");

            Action<string, SettingsFileError, string> fails = (text, error, name) =>
            {
                try { SettingsFile.Read(text); Check(false, name + ": accepted"); }
                catch (SettingsFileException ex) { Check(ex.Error == error, name + ": " + ex.Error); }
            };
            fails("", SettingsFileError.Damaged, "empty");
            fails("{ \"Plugin\": ", SettingsFileError.Damaged, "cut off");
            fails("[]", SettingsFileError.Damaged, "list");
            fails("{ \"a\": 1 }", SettingsFileError.Foreign, "other file");
            fails(json.Replace("\"SimDaylight\"", "\"Other\""), SettingsFileError.Foreign, "other plugin");
            fails(json.Replace("\"Format\": 1", "\"Format\": 2"), SettingsFileError.Newer, "newer");
            fails("{ \"Plugin\": \"SimDaylight\", \"Format\": 1 }", SettingsFileError.Damaged, "without sections");
            fails("{ \"Plugin\": \"SimDaylight\" }", SettingsFileError.Damaged, "without a format");
            fails(json.Replace("\"DayBrightness\": 90", "\"DayBrightness\": \"bright\""), SettingsFileError.Damaged, "text instead of a number");
            fails(json.Replace("\"DayBrightness\": 90", "\"DayBrightness\": null"), SettingsFileError.Damaged, "missing number");
            fails(json.Replace("\"DayBrightness\": 90", "\"DayBrightness\": 99999999999"), SettingsFileError.Damaged, "number too big");
            fails(json.Replace("#111213", "red"), SettingsFileError.Damaged, "invalid color");
            fails(json.Replace("04:45", "25:00"), SettingsFileError.Damaged, "invalid time");
            fails(json.Replace("\"AssettoCorsaEVO\"", "\" \""), SettingsFileError.Damaged, "sim without a name");
            to.Import(SettingsFile.Read(json.Replace("\"DayBrightness\": 90", "\"DayBrightness\": 900").Replace("\"SunriseGlowEndOffset\": 135", "\"SunriseGlowEndOffset\": -900")), all);
            Check(to.Settings.DayBrightness == 100 && entry.SunriseGlowEndOffset == 0, "values outside of the limits are corrected");
        }

        private static void TestLanguages(string source)
        {
            Func<string, Dictionary<string, string>> read = file => XDocument.Load(Path.Combine(source, "Localization", file)).Root.Elements("data")
                .ToDictionary(d => (string)d.Attribute("name"), d => (string)d.Element("value"));
            var en = read("User.SimDaylight.resx");
            var de = read("User.SimDaylight.de-DE.resx");
            Check(en.Keys.SequenceEqual(de.Keys), "same keys in both files: " + string.Join(", ", en.Keys.Except(de.Keys).Concat(de.Keys.Except(en.Keys))));
            Func<string, string> placeholders = t => string.Join(",", Regex.Matches(t, @"\{\w+\}").Cast<Match>().Select(m => m.Value).OrderBy(x => x));
            foreach (var pair in en)
            {
                string german;
                if (!de.TryGetValue(pair.Key, out german)) { continue; }
                Check(!string.IsNullOrWhiteSpace(pair.Value) && !string.IsNullOrWhiteSpace(german), "text for " + pair.Key);
                Check(placeholders(pair.Value) == placeholders(german), "placeholders of " + pair.Key);
                Check(!Regex.IsMatch(pair.Value + " " + german, @"\b(games?|simulation(s|en)?|spiel(e|s|en)?)\b", RegexOptions.IgnoreCase), "always \"sim\" instead of game or simulation: " + pair.Key);
            }

            // Explanations (_Hint) are only shown by a text with its info symbol, controls without a text have a short _Tooltip.
            foreach (var pair in en.Concat(de).Where(p => p.Key.EndsWith("_Hint") || p.Key.EndsWith("_Tooltip")))
            {
                Check(pair.Value.Split('\n').All(line => line.Length <= 135), "short tooltip " + pair.Key + ": " + pair.Value.Length);
                Check(!Regex.IsMatch(pair.Value, "arrow key|pfeiltaste", RegexOptions.IgnoreCase), "no hint for the arrow keys: " + pair.Key);
            }
            foreach (var file in Directory.GetFiles(source, "*.xaml"))
            {
                foreach (Match m in Regex.Matches(File.ReadAllText(file), "<(?<type>[\\w:.]+)(?<rest>[^<>]*\\{loc:Loc (?<key>\\w+_(Hint|Tooltip))\\}[^<>]*)>"))
                {
                    var rest = m.Groups["rest"].Value;
                    var asTip = Regex.IsMatch(rest, "ToolTip=\"\\{loc:Loc \\w+_Hint\\}\"");
                    var hasSymbol = m.Groups["type"].Value == "loc:HintRow";
                    Check(!asTip || hasSymbol, "explanation without an info symbol: " + m.Value);
                    Check(!Regex.IsMatch(rest, "(Hint|Info)=\"\\{loc:Loc \\w+(?<!_Hint)\\}\""), "wrong kind of text: " + m.Value);
                }
            }

            // Every key used in the source must exist, and every entry must be used.
            var used = new HashSet<string>(Enum.GetNames(typeof(HueError)).Select(e => "Error_" + e).Concat(Enum.GetNames(typeof(GoveeError)).Select(e => "Govee_" + e)));
            foreach (var file in Directory.GetFiles(source, "*.*", SearchOption.TopDirectoryOnly).Where(f => f.EndsWith(".cs") || f.EndsWith(".xaml")))
            {
                foreach (Match m in Regex.Matches(File.ReadAllText(file), "(?<=\\{loc:Loc )\\w+(?=\\})|(?<=\")(UI|Bridge|Room|Light|Status|Head|Error|Govee|Found)_[A-Za-z_]+(?=\")")) { used.Add(m.Value); }
            }
            // "Error_" is only the prefix of a composed key, "Key" an example in a comment.
            used.Remove("Error_");
            used.Remove("Key");
            foreach (var key in used) { Check(en.ContainsKey(key), "missing entry " + key); }
            foreach (var key in en.Keys) { Check(used.Contains(key), "unused entry " + key); }

            // A later language file without all texts shows English instead of nothing.
            var folder = Path.Combine(_folder, "Languages");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "User.SimDaylight.fr-FR.resx"),
                "<root><data name=\"UI_Fade\"><value>Fondu</value></data><data name=\"UI_Interval\"><value></value></data></root>");
            Loc.Initialize(folder);
            Check(File.Exists(Path.Combine(folder, "User.SimDaylight.de-DE.resx")), "language files are created");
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

        /// <summary>One light of each type: color, white tones, dimming only, gradient; and one that is off.</summary>
        private static Rig ColorRig()
        {
            var r = new Rig();
            var lights = r.Bridge.Lights;
            lights.Clear();
            var white = FakeBridge.White(300);
            lights.Add(new HueLight { Id = "color", On = true, Brightness = 40, MirekMin = 153, MirekMax = 500, X = 0.2, Y = 0.1 });
            lights.Add(new HueLight { Id = "colorwhite", On = true, Brightness = 40, Mirek = 300, MirekMin = 153, MirekMax = 500, X = white.X, Y = white.Y });
            lights.Add(new HueLight { Id = "white", On = true, Brightness = 40, Mirek = 250, MirekMin = 153, MirekMax = 454 });
            lights.Add(new HueLight { Id = "strip", On = true, Brightness = 40 });
            lights.Add(new HueLight { Id = "gradient", On = true, Brightness = 40, MirekMin = 153, MirekMax = 500, X = 0.6, Y = 0.3, Gradient = new List<Xy> { new Xy(0.6, 0.3), new Xy(0.2, 0.1) }, GradientMode = "interpolated_palette" });
            lights.Add(new HueLight { Id = "off", On = false, Brightness = 40, MirekMin = 153, MirekMax = 500, X = 0.3, Y = 0.6 });
            r.Bridge.Rooms[0].Children = new HashSet<string>(lights.Select(l => l.Id));
            r.Settings.ColorEnabled = true;
            return r;
        }

        private static bool HasColor(string command)
        {
            return command.Contains("color") || command.Contains("gradient");
        }

        private static async Task TestColorControl()
        {
            var r = ColorRig();
            Check(string.Join(",", r.Bridge.Lights.Select(l => l.Kind)) == "Color,Color,White,Dimming,Color,Color" && new HueLight().Kind == LightKind.Switch, "types");
            var before = r.State();
            r.Settings.SunsetGlow = true;
            await r.Run(3, true, false, null);
            Check(r.Bridge.Light("color").Mirek == 250 && r.Bridge.Light("white").Mirek == 250, "menu: 4000 K");
            await r.Run(3, true, true, 750);
            Check(new[] { "color", "colorwhite", "white", "gradient", "off" }.All(id => r.Bridge.Light(id).Mirek == 182 && r.Bridge.Light(id).Brightness == 100), "noon: 5500 K");
            await r.Run(6, true, true, 1200);
            var expected = new LightTarget { Brightness = 50 };
            ColorCurve.Apply(ref expected, 1200, new SimSchedule(), r.Settings);
            var glow = expected.GlowColor;
            foreach (var id in new[] { "color", "gradient", "off" })
            {
                var light = r.Bridge.Light(id);
                Check(!light.Mirek.HasValue && !new Xy(light.X.Value, light.Y.Value).Differs(glow, 0.001), "sunset glow: " + id);
            }
            Check(r.Bridge.Light("white").Mirek == 454, "no glow for white tones, limited to what the light is capable of");
            Check(r.Bridge.Commands.Where(c => c.StartsWith("light strip")).All(c => !HasColor(c)), "dimming only: never a color");
            Check(r.Bridge.Commands.All(c => c.StartsWith("light ")), "different lights get single commands");
            Check(r.Bridge.Commands.Count(c => c.Contains("\"on\":true")) == 1, "\"on\" only for the light that is off");
            await r.Run(7, false, false, null);
            Check(r.State() == before, "colors restored: " + r.State());

            // Menu glow: at once when pausing, only for color lights; fades of their own
            r.Settings.MenuGlow = true;
            r.Settings.TransitionSeconds = 3.5;
            r.Settings.CommandFadeSeconds = 2;
            var menuColor = ColorMath.FromHex(r.Settings.MenuGlowColor);
            Func<bool, double, Task> drive = async (track, time) =>
            {
                r.Now = r.Now.AddMilliseconds(250);
                r.Controller.Game = new GameSnapshot { GameActive = true, OnTrack = track, IsPaused = !track, TimeOfDay = time, Utc = r.Now };
                await r.Controller.StepAsync(r.Now, CancellationToken.None);
            };
            for (var i = 0; i < 20; i++) { await drive(true, 1100); }
            var number = r.Bridge.Commands.Count;
            for (var i = 0; i < 22; i++) { await drive(true, 1130); }
            Check(r.Bridge.Commands.Count > number && r.Bridge.Commands.Skip(number).All(c => c.Contains("\"duration\":2000")), "fade of the commands");
            // Right after a command
            number = r.Bridge.Commands.Count;
            for (var i = 0; i < 40 && r.Bridge.Commands.Count == number; i++) { await drive(true, 1160); }
            number = r.Bridge.Commands.Count;
            await drive(false, 1160);
            foreach (var id in new[] { "color", "gradient", "off" })
            {
                Check(!new Xy(r.Bridge.Light(id).X.Value, r.Bridge.Light(id).Y.Value).Differs(menuColor, 0.001) && r.Bridge.Light(id).Brightness == 60, "menu glow at once: " + id);
            }
            Check(r.Bridge.Light("white").Mirek == 250 && r.Bridge.Light("strip").Brightness == 60, "white tone in the menu");
            Check(r.Bridge.Commands.Skip(number).All(c => c.Contains("\"duration\":3500")), "transition into the menu");
            number = r.Bridge.Commands.Count;
            await drive(true, 1100);
            Check(r.Bridge.Light("strip").Brightness > 60 && r.Bridge.Commands.Skip(number).All(c => c.Contains("\"duration\":3500")), "back at once");

            // Transition longer and shorter than the interval: the interval starts again at its end
            foreach (var times in new[] { new[] { 3, 8 }, new[] { 10, 5 } })
            {
                r.Settings.IntervalSeconds = times[0];
                r.Settings.TransitionSeconds = times[1];
                for (var i = 0; i < 8; i++) { await drive(false, 1100); }
                var minute = 1100.0;
                var start = r.Now.AddMilliseconds(250);
                var sentAt = new List<double>();
                for (var i = 0; i < 4 * (times[1] + 2 * times[0] + 1); i++)
                {
                    number = r.Bridge.Commands.Count;
                    await drive(true, minute += 0.5);
                    if (r.Bridge.Commands.Count > number) { sentAt.Add((r.Now - start).TotalSeconds); }
                }
                Check(string.Join(" ", sentAt) == string.Join(" ", new[] { 0, times[1], times[1] + times[0], times[1] + 2 * times[0] }), "interval " + times[0] + " s, transition " + times[1] + " s: " + string.Join(" ", sentAt));
            }
            for (var i = 0; i < 8; i++) { await drive(false, 1100); }
            await drive(true, 1100);
            await drive(true, 1100);
            await drive(false, 1100);
            Check(r.Bridge.Light("strip").Brightness == 60, "pause in the middle of the transition");
            await drive(true, 1100);
            await r.Run(6, true, true, null);
            Check(r.Bridge.Light("color").Mirek == 250, "no menu glow on track without a time of day");
            await r.Run(7, false, false, null);
            Check(r.State() == before, "restored after the menu glow");
            r.Settings.MenuGlow = false;
            r.Settings.IntervalSeconds = 5;
            r.Settings.TransitionSeconds = 2;

            // Boost only for the lights that show the glow
            r.Settings.SunsetBoostEnabled = true;
            await r.Run(3, true, true, 750);
            await r.Run(6, true, true, 1200);
            var plain = r.Bridge.Light("strip").Brightness.Value;
            Check(plain > 20 && plain < 30 && r.Bridge.Light("white").Brightness == plain, "calculated brightness: " + plain);
            foreach (var id in new[] { "color", "gradient", "off" }) { Check(Math.Abs(r.Bridge.Light(id).Brightness.Value - 2 * plain) < 0.02, "twice as bright: " + id); }
            r.Controller.Schedule.UseColor = false;
            await r.Run(2, true, true, 1200);
            Check(r.Bridge.Lights.All(l => l.Brightness == plain), "no boost without color");
            r.Controller.Schedule.UseColor = true;
            await r.Run(7, false, false, null);
            Check(r.State() == before, "restored after the boost");
            r.Settings.SunsetBoostEnabled = false;

            // Off at night: no colors; the light gets its color back although it is off
            r.Settings.NightBrightness = 0;
            await r.Run(3, true, true, 750);
            await r.Run(6, true, true, 0);
            Check(r.Bridge.Lights.All(l => !l.On), "off at night");
            await r.Run(7, false, false, null);
            Check(r.State() == before, "restored from the night: " + r.State());

            // Switched off for the simulation, for one light and as a whole while driving
            r = ColorRig();
            before = r.State();
            await r.Run(3, true, true, 750);
            r.Settings.ColorExcludedIds = new List<string> { "white" };
            await r.Run(1.5, true, true, 750);
            Check(r.Bridge.Light("white").Mirek == 250 && r.Bridge.Light("white").Brightness == 100 && r.Bridge.Light("color").Mirek == 182, "one light has its own color back and stays dimmed");
            r.Controller.Schedule.UseColor = false;
            await r.Run(1.5, true, true, 750);
            Check(r.Bridge.Light("color").X == 0.2 && r.Bridge.Light("colorwhite").Mirek == 300 && r.Bridge.Light("gradient").Gradient.Count == 2 && r.Bridge.Lights.All(l => l.Brightness == 100), "simulation without color: own colors");
            var count = r.Bridge.Commands.Count;
            r.Bridge.Light("color").X = 0.5;
            for (var t = 1100; t < 1200; t += 10) { await r.Run(5, true, true, t); }
            Check(r.Bridge.Commands.Count > count && r.Bridge.Commands.Skip(count).All(c => !HasColor(c)) && r.Bridge.Light("color").X == 0.5, "color changed by hand is kept");
            r.Controller.Schedule.UseColor = true;
            await r.Run(1.5, true, true, 750);
            Check(r.Bridge.Light("color").Mirek == 182 && r.Bridge.Light("white").Mirek == 250, "color switched on again");
            r.Settings.ColorEnabled = false;
            await r.Run(1.5, true, true, 750);
            Check(r.Bridge.Light("color").X == 0.2, "main switch of the colors");
            await r.Run(7, false, false, null);
            Check(r.State() == before, "restored after switching");

            // Switched off while the lights are off at night
            r = ColorRig();
            before = r.State();
            r.Settings.NightBrightness = 0;
            await r.Run(3, true, true, 750);
            await r.Run(6, true, true, 0);
            r.Settings.ColorEnabled = false;
            await r.Run(6, true, true, 0);
            await r.Run(6, true, true, 750);
            Check(r.Bridge.Light("color").X == 0.2 && r.Bridge.Light("white").Mirek == 250, "own colors in the morning");
            await r.Run(7, false, false, null);
            Check(r.State() == before, "restored after a night without color");

            // Lights of the same type get one command for the room
            r = ColorRig();
            foreach (var id in new[] { "white", "strip", "off" }) { r.Bridge.Lights.Remove(r.Bridge.Light(id)); }
            await r.Run(3, true, true, 750);
            await r.Run(6, true, true, 1100);
            Check(r.Bridge.Commands.Count > 1 && r.Bridge.Commands.All(c => c.StartsWith("group") && c.Contains("mirek")), "one command for the room");

            // A light with colors, but without white tones
            var body = new JObject();
            HueOutput.AddColor(body, new HueLight { X = 0.5, Y = 0.5 }, new LightTarget { Brightness = 50, Mirek = 250 });
            Check(body["color_temperature"] == null && Math.Abs((double)body.SelectToken("color.xy.x") - 0.3805) < 0.002, "white as a color");

            // A repeated "on" contains the color; colors in the test
            r = ColorRig();
            before = r.State();
            r.Settings.RepeatSwitching = true;
            await r.Run(4, true, true, 750);
            Check(r.Bridge.Commands.Where(c => c.StartsWith("light off")).All(c => c.Contains("mirek")), "repetition with color");
            await r.Run(20, false, false, null);
            Check(r.State() == before, "restored with repetitions");
            r.Settings.SunsetGlow = true;
            r.Controller.StartTest(new SimSchedule());
            await r.Run(190, false, false, null);
            Check(r.Bridge.Commands.Any(c => c.StartsWith("light color ") && c.Contains("\"xy\"")) && r.Controller.TestResult == CycleTestResult.Completed && r.State() == before, "test with colors");

            // Neither the menu glow nor the old color of a light that was off appears at the beginning or end of the test
            r = ColorRig();
            before = r.State();
            r.Settings.MenuGlow = true;
            r.Settings.NightBrightness = 0;
            r.Controller.StartTest(new SimSchedule());
            await r.Run(0.5, false, false, null);
            var first = r.Bridge.Commands.Where(c => c.StartsWith("light off ")).Select(c => JObject.Parse(c.Substring(10))).ToList();
            Check(first.Count == 2 && (bool)first[0].SelectToken("on.on") && (double)first[0].SelectToken("dimming.brightness") == 0 && (int)first[0].SelectToken("dynamics.duration") == 0
                && (int)first[0].SelectToken("color_temperature.mirek") == 182 && first[1]["on"] == null && (double)first[1].SelectToken("dimming.brightness") > 50, "goes on in the right color: " + string.Join(" ", first));
            await r.Run(190, false, false, null);
            var menuGlow = ColorMath.FromHex(r.Settings.MenuGlowColor);
            Check(r.Controller.TestResult == CycleTestResult.Completed && r.State() == before
                && r.Bridge.Commands.Select(c => JObject.Parse(c.Substring(c.IndexOf("{", StringComparison.Ordinal)))).Where(c => c.SelectToken("color.xy") != null)
                    .All(c => new Xy((double)c.SelectToken("color.xy.x"), (double)c.SelectToken("color.xy.y")).Differs(menuGlow, 0.005)), "test without the menu glow");
            CheckNoFlash(r, "off", 2000);

            // Crash with colored lights
            await r.Run(3, true, true, 750);
            var next = new Rig(r.Path) { Bridge = r.Bridge };
            await next.Run(1, false, false, null);
            Check(next.State() == before, "colors restored after a crash");
        }

        /// <summary>The value at the top belongs to a light that is really controlled.</summary>
        private static async Task TestHighest()
        {
            foreach (var withColor in new[] { false, true })
            {
                var r = ColorRig();
                r.Settings.Enabled = true;
                r.Settings.ColorEnabled = true;
                r.Settings.SunsetGlow = true;
                r.Settings.SunsetBoostEnabled = true;
                r.Settings.SunsetBoost = 3;
                r.Settings.NightBrightness = 0;
                r.Settings.WholeRoom = false;
                r.Settings.LightIds = withColor ? new List<string> { "strip", "color" } : new List<string> { "strip" };
                await r.Run(5, true, true, 1185);
                double strip = r.Bridge.Light("strip").Brightness ?? -1, color = r.Bridge.Light("color").Brightness ?? -1, highest = r.Controller.HighestBrightness ?? -1;
                Check(Math.Abs(highest - (withColor ? color : strip)) < 0.01, "value of the brightest controlled light: " + highest + " of " + strip + " and " + color);
                Check(!withColor || color > strip + 5, "color light is boosted: " + color + " > " + strip);
                await r.Run(70, true, true, 60);
                Check(r.Controller.HighestBrightness == 0, "0 % at night: " + r.Controller.HighestBrightness);
                await r.Run(7, false, false, null);
                Check(r.Controller.HighestBrightness == null, "no value after the end");
            }
        }

        /// <summary>Single lights with a lower maximum brightness.</summary>
        private static async Task TestMaximum()
        {
            var s = new PluginSettings();
            s.SetMaximum("a", 3);
            s.SetMaximum("b", 40);
            s = Newtonsoft.Json.JsonConvert.DeserializeObject<PluginSettings>(Newtonsoft.Json.JsonConvert.SerializeObject(s));
            Check(s.MaximumOf("a") == 10 && s.MaximumOf("b") == 40 && s.MaximumOf("c") == 100, "saved within the limits");
            s.SetMaximum("b", 100);
            s.LightMaximums["a"] = 0;
            s.Normalize();
            Check(s.LightMaximums.Count == 1 && s.MaximumOf("a") == 10, "100 is not stored, invalid values are repaired");

            var r = ColorRig();
            var before = r.State();
            r.Settings.Enabled = true;
            r.Settings.ColorEnabled = false;
            r.Settings.SetMaximum("color", 25);
            await r.Run(4, true, true, 750);
            Check(r.Bridge.Light("color").Brightness == 25 && r.Bridge.Light("strip").Brightness == 100, "only this light is darker: " + r.Bridge.Light("color").Brightness);
            Check(Math.Abs((r.Controller.HighestBrightness ?? 0) - 100) < 0.01, "highest value of all lights: " + r.Controller.HighestBrightness);
            r.Settings.SetMaximum("color", 50);
            r.Settings.IntervalSeconds = 60;
            await r.Run(2, true, true, 750);
            Check(r.Bridge.Light("color").Brightness == 50, "a change applies without waiting for the interval: " + r.Bridge.Light("color").Brightness);
            var count = r.Bridge.Commands.Count;
            await r.Run(10, true, true, 750);
            Check(r.Bridge.Commands.Count == count, "no further commands");
            await r.Run(5, true, false, null);
            Check(r.Bridge.Light("color").Brightness == 30 && r.Bridge.Light("strip").Brightness == 60, "menu: " + r.Bridge.Light("color").Brightness);
            r.Controller.Preview = new ColorPreview(ColorMath.FromHex("#FF0000"));
            await r.Run(1, true, false, null);
            r.Settings.SetMaximum("color", 20);
            await r.Run(1, true, false, null);
            Check(r.Bridge.Light("color").Brightness == 12 && r.Bridge.Light("gradient").Brightness == 60, "preview: " + r.Bridge.Light("color").Brightness);
            r.Controller.Preview = null;
            await r.Run(7, false, false, null);
            Check(r.State() == before, "restored without the maximum");
        }

        /// <summary>All controlled lights show the same, whatever they are capable of.</summary>
        private static async Task TestCalibration()
        {
            var r = ColorRig();
            var before = r.State();
            r.Settings.Enabled = false;
            r.Settings.ColorExcludedIds = new List<string> { "gradient" };
            r.Settings.SetMaximum("strip", 40);
            r.Controller.Preview = ColorPreview.Calibration(ColorMath.FromHex("#FF0000"));
            await r.Run(0.5, false, false, null);
            Func<string, bool> isColor = id => id != "white" && id != "strip" && id != "gradient";
            Check(r.Bridge.Lights.All(l => l.On == isColor(l.Id)), "only lights with the color are on: " + string.Join(" ", r.Bridge.Lights.Select(l => l.Id + l.On)));
            Check(r.Bridge.Commands.Count(c => c.StartsWith("light strip")) == 1 && r.Bridge.Commands.Any(c => c.StartsWith("light strip") && c.Contains("500") && !c.Contains("dimming")), "goes off once within 500 ms");
            Check(Math.Abs(r.Bridge.Light("color").X.Value - 0.6915) < 0.001 && Math.Abs(r.Bridge.Light("off").X.Value - 0.6915) < 0.001, "color lights show the color");
            var count = r.Bridge.Commands.Count(c => c.StartsWith("light strip"));
            r.Controller.Preview = ColorPreview.Calibration(ColorMath.FromHex("#00FF00"));
            await r.Run(1, false, false, null);
            Check(r.Bridge.Commands.Count(c => c.StartsWith("light strip")) == count, "no commands for a light that is off already");
            r.Controller.Preview = ColorPreview.Calibration(5000);
            await r.Run(1, false, false, null);
            Check(r.Bridge.Light("color").Mirek == 200 && r.Bridge.Light("white").Mirek == 200, "real white: " + r.Bridge.Light("color").Mirek);
            Check(r.Bridge.Lights.All(l => l.On && l.Brightness == (l.Id == "strip" ? 40 : 100)), "all lights with their maximum: " + string.Join(" ", r.Bridge.Lights.Select(l => l.Id + l.Brightness)));
            Check(r.Bridge.Light("gradient").X == 0.6, "an excluded light keeps its color");
            r.Controller.Preview = ColorPreview.Calibration(4000);
            await r.Run(1, false, false, null);
            Check(r.Bridge.Commands.Count(c => c.StartsWith("light strip") && c.Contains("\"on\":true")) == 1, "\"on\" only once");
            r.Settings.Enabled = true;
            await r.Run(4, true, true, 750);
            Check(r.Bridge.Light("color").Mirek == 250 && r.Bridge.Light("strip").Brightness == 40, "also while driving");
            r.Controller.Preview = null;
            await r.Run(4, true, true, 750);
            Check(r.Bridge.Light("color").Mirek < 200, "then the lights follow the daylight");
            await r.Run(7, false, false, null);
            Check(r.State() == before, "restored after the calibration");

            // While driving, a light that was dark for a color follows again, even if lights that are off are to stay off.
            r = ColorRig();
            before = r.State();
            r.Settings.TurnOnLights = false;
            await r.Run(4, true, true, 750);
            r.Controller.Preview = ColorPreview.Calibration(ColorMath.FromHex("#FF0000"));
            await r.Run(2, true, true, 750);
            Check(!r.Bridge.Light("strip").On && !r.Bridge.Light("white").On, "dark while driving");
            r.Controller.Preview = null;
            await r.Run(4, true, true, 750);
            Check(r.Bridge.Light("strip").On && r.Bridge.Light("white").On && !r.Bridge.Light("off").On, "on again, the light that was off stays off");
            await r.Run(7, false, false, null);
            Check(r.State() == before, "restored after driving");

            // Everything that is off while driving is off during the calibration, too; a color that is being chosen switches nothing off.
            r = ColorRig();
            r.Bridge.Lights.Add(new HueLight { Id = "plug", On = true });
            r.Bridge.Lights.Add(new HueLight { Id = "plug2", On = true });
            foreach (var id in new[] { "plug", "plug2" }) { r.Bridge.Rooms[0].Children.Add(id); }
            r.Settings.WholeRoom = false;
            r.Settings.LightIds = new List<string> { "color", "strip" };
            r.Settings.PlugIds = new List<string> { "plug" };
            r.Settings.SwitchOffOthers = true;
            before = r.State();
            r.Controller.Preview = new ColorPreview(ColorMath.FromHex("#FF0000"));
            await r.Run(1, false, false, null);
            Check(r.Bridge.Light("plug").On && r.Bridge.Light("white").On, "choosing a color switches nothing off");
            r.Controller.Preview = ColorPreview.Calibration(5000);
            await r.Run(1, false, false, null);
            Check(!r.Bridge.Light("plug").On && r.Bridge.Light("plug2").On && !r.Bridge.Light("white").On && !r.Bridge.Light("gradient").On, "others and selected plug are off");
            Check(r.Bridge.Light("color").On && r.Bridge.Light("strip").Brightness == 100, "the controlled lights show the white");
            r.Bridge.Light("white").On = true;
            var sentOff = r.Bridge.Commands.Count(c => c.StartsWith("light plug"));
            await r.Run(4, true, true, 750);
            Check(r.Bridge.Light("white").On && r.Bridge.Commands.Count(c => c.StartsWith("light plug")) == sentOff, "a start of the sim restores and switches nothing again");
            r.Controller.Preview = null;
            await r.Run(7, false, false, null);
            Check(r.State() == before, "everything restored: " + r.State());
            r.Settings.SwitchOffOthers = false;
            r.Settings.PlugIds = new List<string>();
            r.Controller.Preview = ColorPreview.Calibration(5000);
            await r.Run(1, false, false, null);
            Check(r.Bridge.Light("plug").On && r.Bridge.Light("white").Brightness == 40, "nothing else is switched without the option");
            r.Controller.Preview = null;
            await r.Run(7, false, false, null);

            // A light that was off keeps its own brightness for the next time.
            r = ColorRig();
            r.Bridge.Light("strip").On = false;
            before = r.State();
            r.Settings.Enabled = false;
            foreach (var preview in new[] { ColorPreview.Calibration(5000), ColorPreview.Calibration(ColorMath.FromHex("#0000FF")) })
            {
                r.Controller.Preview = preview;
                await r.Run(1, false, false, null);
                Check(r.Bridge.Light("strip").On == preview.Kelvin > 0, "only on for white");
            }
            r.Controller.Preview = null;
            await r.Run(7, false, false, null);
            Check(r.State() == before, "own brightness kept: " + r.State());
        }

        private static async Task TestPreview()
        {
            var r = ColorRig();
            var before = r.State();
            r.Settings.Enabled = false;
            r.Settings.ColorEnabled = false;
            r.Settings.WholeRoom = false;
            r.Settings.LightIds = new List<string> { "color", "gradient", "white", "strip" };
            r.Settings.ColorExcludedIds = new List<string> { "gradient" };
            var red = ColorMath.FromHex("#FF0000");
            r.Controller.Preview = new ColorPreview(red);
            await r.Run(0.5, false, false, null);
            Check(Math.Abs(r.Bridge.Light("color").X.Value - 0.6915) < 0.001, "color light shows the color");
            Check(r.Controller.HighestBrightness == 60 && r.Controller.TargetBrightness == null, "brightness of the preview: " + r.Controller.HighestBrightness);
            Check(r.Bridge.Commands.All(c => c.StartsWith("light color ")) && r.Bridge.Light("colorwhite").On, "nothing else is changed");
            r.Controller.Preview = new ColorPreview(ColorMath.FromHex("#0000FF"));
            await r.Run(0.5, false, false, null);
            Check(r.Bridge.Light("color").X < 0.2, "follows quickly");

            r.Controller.Preview = null;
            await r.Run(0.25, false, false, null);
            Check(r.State() == before && !r.Controller.IsControlling, "restored after the preview");
            Check(r.Controller.HighestBrightness == null, "no brightness without control");

            // A game starts during the preview: its original state counts
            r.Controller.Preview = new ColorPreview(red);
            await r.Run(2, false, false, null);
            r.Settings.Enabled = true;
            await r.Run(4, true, true, 750);
            Check(Math.Abs(r.Bridge.Light("color").X.Value - 0.6915) < 0.001 && r.Bridge.Light("strip").Brightness == 100 && r.Bridge.Light("color").Brightness == 60, "preview has priority, the other lights follow the game");
            Check(Math.Abs((r.Controller.HighestBrightness ?? 0) - 100) < 0.01, "highest value of preview and daylight: " + r.Controller.HighestBrightness);
            r.Controller.Preview = null;
            await r.Run(1.5, true, true, 750);
            Check(r.Bridge.Light("color").Brightness == 100 && r.Bridge.Light("color").X == 0.2, "then the game takes over without color");
            await r.Run(7, false, false, null);
            Check(r.State() == before, "original state after preview and game");

            // Lights that are off are switched on for the preview and off again afterwards
            r = ColorRig();
            before = r.State();
            r.Settings.Enabled = false;
            r.Settings.TurnOnLights = false;
            r.Controller.Preview = new ColorPreview(red);
            await r.Run(1, false, false, null);
            Check(r.Bridge.Light("off").On && r.Bridge.Light("color").Brightness == 60 && r.Bridge.Light("color").X > 0.69, "steady while a color is being chosen");
            var sent = r.Bridge.Commands.Count;
            await r.Run(15, false, false, null);
            Check(r.Bridge.Commands.Count == sent && r.Bridge.Commands.All(c => !c.StartsWith("light white") && !c.StartsWith("light strip") && !c.StartsWith("group")), "one command, only for color lights");
            r.Settings.ColorExcludedIds = new List<string> { "gradient" };
            await r.Run(2, false, false, null);
            Check(r.Bridge.Light("gradient").Gradient.Count == 2 && r.Bridge.Light("gradient").Brightness == 40 && r.Bridge.Light("color").X > 0.69, "deselected light is restored");
            r.Controller.Preview = null;
            await r.Run(0.25, false, false, null);
            Check(r.State() == before, "restored after the preview: " + r.State());

            r.Controller.Preview = new ColorPreview(red);
            await r.Run(5, false, false, null);
            r.Settings.Enabled = true;
            await r.Run(4, true, true, 750);
            Check(r.Controller.Preview != null && Math.Abs(r.Bridge.Light("color").X.Value - 0.6915) < 0.001 && r.Bridge.Light("white").Mirek == 182, "preview continues during a game");
            var driving = r.Bridge.Commands.Count;
            await r.Run(25, true, true, 750);
            Check(r.Bridge.Commands.Skip(driving).All(c => !c.StartsWith("light color ") && !c.StartsWith("group")), "color light stays unchanged meanwhile");
            await r.Run(3, true, false, null);
            Check(r.Bridge.Light("white").Brightness == 60 && r.Bridge.Light("color").X > 0.69, "pause during the color test");
            r.Controller.Preview = null;
            await r.Run(1.5, true, true, 750);
            await r.Run(1.5, true, true, 750);
            Check(r.Bridge.Light("color").Mirek == 182 && r.Bridge.Light("color").Brightness == 100 && !r.Bridge.Light("off").On, "all follow the game again; lights that were off are off");
            // Choosing a color while driving, at night with the lights off
            r.Settings.TurnOnLights = true;
            r.Settings.NightBrightness = 0;
            await r.Run(8, true, true, 0);
            r.Controller.Preview = new ColorPreview(red);
            driving = r.Bridge.Commands.Count;
            await r.Run(0.25, true, true, 0);
            Check(r.Bridge.Light("color").On && r.Bridge.Light("color").X > 0.69 && !r.Bridge.Light("strip").On, "color at once, even at night");
            Check(r.Bridge.Commands.Skip(driving).All(c => c.Contains("\"duration\":0")), "without a fade");
            r.Controller.Preview = null;
            await r.Run(2, true, true, 0);
            Check(r.Bridge.Lights.All(l => !l.On), "off again");
            r.Settings.NightBrightness = 10;
            r.Settings.TurnOnLights = false;
            await r.Run(10, false, false, null);
            Check(r.State() == before, "original state after color test and game");
            r.Controller.Preview = new ColorPreview(red);
            await r.Run(5, false, false, null);
            r.Controller.StartTest(new SimSchedule());
            await r.Run(2, false, false, null);
            Check(r.Bridge.Light("color").X > 0.69 && r.Bridge.Light("white").Mirek == 182, "color test during the day/night test: " + r.Bridge.Light("white").Mirek);
            r.Controller.Preview = null;
            r.Controller.Test.Cancel();
            await r.Run(1, false, false, null);
            Check(r.State() == before, "original state after both tests");
            r.Controller.Preview = new ColorPreview(red);
            await r.Run(5, false, false, null);
            r.Bridge.Fail = HueError.Unreachable;
            await r.Run(20, false, false, null);
            r.Bridge.Fail = null;
            await r.Run(40, false, false, null);
            Check(!r.Controller.LastError.HasValue && r.Bridge.Light("color").X > 0.6, "continues after an outage");
            r.Controller.Preview = null;
            await r.Run(1, false, false, null);
            Check(r.State() == before, "restored after an outage");

            // Test of the menu glow: steady, with the brightness of the menu, also a low one
            r.Settings.IdleBrightness = 20;
            r.Controller.Preview = new ColorPreview(red, true);
            await r.Run(1, false, false, null);
            Check(r.Bridge.Light("color").Brightness == 20 && r.Bridge.Light("color").X > 0.69, "menu glow with the brightness of the menu");
            var steady = r.Bridge.Commands.Count;
            await r.Run(25, false, false, null);
            Check(r.Bridge.Commands.Count == steady, "menu glow is steady");
            r.Settings.IdleBrightness = 70;
            await r.Run(0.5, false, false, null);
            Check(r.Bridge.Light("color").Brightness == 70 && r.Bridge.Light("strip").Brightness == 40, "new brightness at once, only for color lights");
            r.Settings.Enabled = true;
            await r.Run(4, true, true, 750);
            Check(r.Bridge.Light("color").Brightness == 70 && r.Bridge.Light("white").Brightness == 100, "test of the menu glow while driving");
            r.Controller.Preview = null;
            await r.Run(10, false, false, null);
            Check(r.State() == before, "restored after the menu glow test");

            // No color light selected
            r.Settings.WholeRoom = false;
            r.Settings.LightIds = new List<string> { "white" };
            var count = r.Bridge.Commands.Count;
            r.Controller.Preview = new ColorPreview(red);
            await r.Run(2, false, false, null);
            Check(r.Bridge.Commands.Count == count && !r.Controller.LastError.HasValue && !r.Controller.IsControlling, "nothing to show");
        }

        /// <summary>Both ranges are repeated completely, with 3 seconds of night.</summary>
        private static void TestGlowClock()
        {
            foreach (var times in new[] { "05:00-20:00", "00:20-23:40", "07:00-17:00" })
            foreach (var sunset in new[] { false, true })
            foreach (var night in new[] { 0, 10 })
            {
                var name = times + (sunset ? " sunset, night " : " sunrise, night ") + night;
                var schedule = new SimSchedule { Sunrise = times.Substring(0, 5), Sunset = times.Substring(6), SunriseGlowStartOffset = -30, SunriseGlowEndOffset = 60, SunsetGlowStartOffset = -60, SunsetGlowEndOffset = 30 };
                var settings = new PluginSettings { NightBrightness = night };
                var sun = sunset ? schedule.SunsetMinutes : schedule.SunriseMinutes;
                // Range that has to be shown: the whole glow as far as it is visible, and daylight or night beyond it
                Func<double, bool> isNight = m => DaylightCurve.Daylight(((sun + m) % 1440 + 1440) % 1440, schedule.SunriseMinutes, schedule.SunsetMinutes) <= 0
                    && (night == 0 || (sunset ? m >= 30 : m <= -30));
                int first = sunset ? -90 : -150, last = sunset ? 150 : 90;
                var test = new GlowTest(schedule, settings, sunset);
                var now = new DateTime(2026, 1, 1);
                double dark = 0;
                var nights = new List<double>();
                var seen = new HashSet<int>();
                for (var i = 0; i < 600; i++, now = now.AddSeconds(0.25))
                {
                    var time = test.Next(now).TimeOfDay.Value;
                    var offset = ((time - sun + 720) % 1440 + 1440) % 1440 - 720;
                    if (offset < first - 0.01 || offset > last + 0.01) { Check(false, name + ": outside of the range: " + offset); break; }
                    if (isNight(offset)) { dark += 0.25; }
                    else
                    {
                        if (dark > 0) { nights.Add(dark); }
                        dark = 0;
                        seen.Add((int)Math.Floor(offset / 10));
                    }
                }
                var bright = Enumerable.Range(0, 720).TakeWhile(m => !isNight(sunset ? m : -m)).Select(m => sunset ? m : -m).Concat(Enumerable.Range(0, 90).Select(m => sunset ? -m : m)).Select(m => (int)Math.Floor(m / 10.0)).Distinct().Count();
                Check(seen.Count >= bright, name + ": whole range is shown: " + seen.Count + "/" + bright);
                // Both contain 2 seconds for fading out.
                Check(nights.Count >= 4 && nights.All(n => n >= 4.5 && n <= 5.75), name + ": nights of " + string.Join(", ", nights) + " s");
                Check(test.Pass >= 4, name + ": repeated: " + test.Pass);
            }
        }

        private static async Task TestGlow()
        {
            TestGlowClock();
            var r = ColorRig();
            var before = r.State();
            r.Settings.Enabled = false;
            r.Settings.SunriseGlow = r.Settings.SunsetGlow = true;
            r.Settings.NightBrightness = 0;
            var schedule = r.Controller.Schedule;
            Check(r.Controller.StartGlowTest(schedule, false), "sunrise test starts without the main switch");
            var glow = false;
            var off = false;
            // Time in which all lights are off, including the fade
            double darkness = 0, shortest = 99;
            Action measure = () =>
            {
                if (r.Bridge.Lights.Where(l => l.CanDim).All(l => !l.On)) { darkness += 0.25; }
                else
                {
                    if (darkness > 0) { shortest = Math.Min(shortest, darkness); }
                    darkness = 0;
                }
            };
            for (var i = 0; i < 200; i++)
            {
                await r.Run(0.25, false, false, null);
                measure();
                glow |= !r.Bridge.Light("color").Mirek.HasValue && r.Bridge.Light("color").On;
                off |= r.Bridge.Lights.Where(l => l.CanDim).All(l => !l.On);
            }
            Check(glow && off, "from night to day with the glow");
            var ons = r.Bridge.Commands.Where(c => c.StartsWith("light color ") && c.Contains("\"on\":true")).Select(c => JObject.Parse(c.Substring(12))).ToList();
            var startColor = ColorMath.FromHex(r.Settings.SunriseGlowStartColor);
            Check(ons.Count >= 2 && ons.All(c => (int)c.SelectToken("dynamics.duration") == 0 && (double)c.SelectToken("dimming.brightness") < 10
                && !new Xy((double)c.SelectToken("color.xy.x"), (double)c.SelectToken("color.xy.y")).Differs(startColor, 0.005)), "color light goes on with the start color at once: " + string.Join(" ", ons));
            Check(r.Bridge.Commands.Where(c => c.StartsWith("light white ") && c.Contains("\"on\":true")).All(c => !c.Contains("\"duration\":0}")), "white light still fades in");
            Check(shortest >= 4.75 && shortest <= 7, "sunrise: fade and 3 seconds of night: " + shortest);
            Check(r.Controller.Test is GlowTest && r.Controller.Test.Pass >= 2 && r.Controller.TestResult == CycleTestResult.None, "runs until it is cancelled");
            Check(r.Bridge.Commands.Count(c => (c.StartsWith("light strip ") || c.StartsWith("group ")) && c.Contains("\"duration\":2000")) >= 3, "fades back to the beginning");
            Check(r.Controller.StartGlowTest(schedule, true) && ((GlowTest)r.Controller.Test).IsSunset, "changes to sunset");
            await r.Run(10, false, false, null);
            darkness = 0;
            shortest = 99;
            for (var i = 0; i < 200; i++)
            {
                await r.Run(0.25, false, false, null);
                measure();
            }
            Check(shortest >= 4 && shortest <= 6, "sunset: fade and 3 seconds of night: " + shortest);
            r.Controller.Test.Cancel();
            await r.Run(1, false, false, null);
            Check(r.State() == before && r.Controller.Test == null && r.Controller.TestResult == CycleTestResult.None, "restored");

            // Also during a game
            r.Settings.Enabled = true;
            await r.Run(6, true, true, 750);
            Check(r.Controller.StartGlowTest(schedule, true), "starts while driving");
            await r.Run(14, true, true, 750);
            Check(r.Controller.Test != null && r.Bridge.Light("strip").Brightness < 80 && r.Bridge.Light("white").Mirek > 182, "sunset instead of the time of the game");
            r.Controller.Preview = new ColorPreview(ColorMath.FromHex("#0000FF"));
            await r.Run(1, true, true, 750);
            Check(r.Bridge.Light("color").X < 0.2, "color picker during the test");
            r.Controller.Preview = null;
            Check(!r.Controller.StartTest(schedule), "no day-night cycle test during a game");
            r.Controller.Test.Cancel();
            await r.Run(2, true, true, 750);
            Check(r.Bridge.Lights.Where(l => l.CanDim).All(l => l.Brightness == 100) && r.Bridge.Light("white").Mirek == 182, "the lights follow the game again");
            await r.Run(7, false, false, null);
            Check(r.State() == before, "original state after test and game");

            // Both tests replace each other
            Check(r.Controller.StartTest(schedule) && r.Controller.StartGlowTest(schedule, false) && r.Controller.TestResult == CycleTestResult.Cancelled, "glow test replaces the day-night cycle test");
            await r.Run(3, false, false, null);
            Check(r.Controller.StartTest(schedule) && r.Controller.Test is CycleTest, "and the other way round");
            r.Controller.Test.Cancel();
            await r.Run(1, false, false, null);
            Check(r.State() == before, "restored after both");
            await TestGlowInTheDark();
            await TestNightLights();
            await TestSmoothedLights();
        }

        private static async Task TestSmoothedLights()
        {
            foreach (var useColor in new[] { true, false })
            {
                var r = ColorRig();
                r.Settings.ColorEnabled = useColor;
                r.Settings.SunriseGlow = r.Settings.SunriseBoostEnabled = true;
                r.Settings.SunriseBoost = 3;
                r.Settings.CurveSmoothing = 2;
                var schedule = r.Controller.Schedule;
                schedule.DawnMinutes = 10;
                schedule.RampUp = 2;
                var time = Enumerable.Range(280, 100).OrderByDescending(t => ColorCurve.TargetAt(t, schedule, r.Settings).Brightness - ColorCurve.RawTargetAt(t, schedule, r.Settings).Brightness).First();
                var target = ColorCurve.TargetAt(time, schedule, r.Settings);
                Check(target.Brightness > ColorCurve.RawTargetAt(time, schedule, r.Settings).Brightness + 1, "there is something to smooth at " + time);
                await r.Run(12, true, true, time);
                Near(Math.Round(target.Brightness), Math.Round(r.Bridge.Light("white").Brightness ?? -1), "smoothed brightness of a light, color control " + useColor);
                Near(Math.Round(useColor ? target.ColorBrightness : target.Brightness), Math.Round(r.Bridge.Light("color").Brightness ?? -1), "smoothed brightness of a color light, color control " + useColor);
            }
        }

        /// <summary>The color lights follow the times of the glow, all others only the daylight.</summary>
        private static async Task TestGlowInTheDark()
        {
            var r = ColorRig();
            var before = r.State();
            var s = r.Settings;
            s.SunriseGlow = s.SunsetGlow = true;
            s.NightBrightness = 0;
            var schedule = r.Controller.Schedule;
            schedule.Sunrise = "04:45"; schedule.Sunset = "19:30";
            schedule.SunriseGlowStart = "03:30"; schedule.SunriseGlowEnd = "07:00"; schedule.SunsetGlowStart = "19:00"; schedule.SunsetGlowEnd = "21:00";
            string[] colors = { "color", "colorwhite", "gradient", "off" }, others = { "white", "strip" };
            Func<string> lit = () => string.Join(",", r.Bridge.Lights.Where(l => l.On).Select(l => l.Id));
            await r.Run(8, true, true, 200);
            Check(lit() == "", "03:20: all off: " + lit());
            var number = r.Bridge.Commands.Count;
            for (var t = 205; t < 238; t++) { await r.Run(5, true, true, t); }
            var dawn = r.Bridge.Commands.Skip(number).ToList();
            Check(lit() == string.Join(",", colors), "03:57: only the color lights: " + lit());
            Check(!r.Bridge.Light("color").Mirek.HasValue && r.Controller.HighestBrightness >= s.MinimumBrightness, "with the color of the glow");
            Check(dawn.All(c => !c.StartsWith("group")) && dawn.All(c => others.All(id => !c.StartsWith("light " + id + " "))), "the others get no commands");
            Check(dawn.Count(c => c.Contains("\"on\":true")) == colors.Length, "switched on once");
            for (var t = 238; t < 300; t += 2) { await r.Run(5, true, true, t); }
            Check(r.Bridge.Lights.All(l => l.On), "05:00: all on: " + lit());
            await r.Run(10, true, true, 750);
            for (var t = 1140; t < 1240; t += 2) { await r.Run(5, true, true, t); }
            Check(lit() == string.Join(",", colors), "20:38: only the color lights: " + lit());
            await r.Run(10, true, true, 1262);
            Check(lit() == "", "21:02: all off: " + lit());
            await r.Run(7, false, false, null);
            Check(r.State() == before, "restored after the glow in the dark");

            // Without the color control of the sim, all lights only follow the daylight
            schedule.UseColor = false;
            await r.Run(8, true, true, 225);
            Check(lit() == "", "no glow without color control: " + lit());
            await r.Run(7, false, false, null);
            schedule.UseColor = true;

            // Both tests contain the glow in the dark and then 3 or 5 seconds of night
            foreach (var test in new LightTest[] { new CycleTest(schedule, s), new GlowTest(schedule, s, false), new GlowTest(schedule, s, true) })
            {
                var now = new DateTime(2026, 1, 1);
                var seen = new HashSet<int>();
                double dark = 0, longest = 0;
                GameSnapshot game;
                for (var i = 0; i < 700 && (game = test.Next(now)) != null; i++, now = now.AddSeconds(0.25))
                {
                    var time = (int)game.TimeOfDay.Value;
                    seen.Add(time / 5);
                    dark = ColorCurve.TargetAt(time, schedule, s).IsColorOff ? dark + 0.25 : 0;
                    longest = Math.Max(longest, dark);
                }
                var name = test.GetType().Name + (test is GlowTest && ((GlowTest)test).IsSunset ? " sunset" : "") + ": ";
                var expected = Enumerable.Range(42, 10).Where(m => !(test is GlowTest) || !((GlowTest)test).IsSunset).Concat(Enumerable.Range(242, 9).Where(m => !(test is GlowTest) || ((GlowTest)test).IsSunset));
                Check(expected.All(seen.Contains), name + "shows the glow in the dark");
                Check(longest >= 4.5 && longest <= 5.75, name + "night of " + longest + " s");
            }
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
            Func<HueLight, HueLight, string> bodies = (saved, now) => HueOutput.RestoreBody(saved, now, 2000).ToString(Formatting.None);
            var white = new HueLight { On = true, Brightness = 50, Mirek = 300 };
            Check(!bodies(white, white).Contains("mirek"), "unchanged color is not sent");
            Check(bodies(white, new HueLight { On = true, Brightness = 50, X = 0.6, Y = 0.3 }).Contains("\"mirek\":300"), "color temperature");
            var red = new HueLight { On = true, Brightness = 50, X = 0.6, Y = 0.3 };
            Check(bodies(red, white).Contains("\"x\":0.6"), "color");
            red.Gradient = new List<Xy> { new Xy(0.6, 0.3), new Xy(0.2, 0.1) };
            red.GradientMode = "interpolated_palette";
            Check(bodies(red, white).Contains("\"gradient\":{\"points\":[{\"color\":{\"xy\":{\"x\":0.6,\"y\":0.3}}},{\"color\":{\"xy\":{\"x\":0.2,\"y\":0.1}}}],\"mode\":\"interpolated_palette\"}"), "gradient");
            Check(!bodies(red, red).Contains("gradient"), "unchanged gradient is not sent");
            Check(HueOutput.RestoreBody(white, white, 2000, true).ToString().Contains("mirek"), "a color changed by the plugin is always restored");
            var off = HueOutput.RestoreBody(new HueLight { On = false, Brightness = 77, X = 0.7, Y = 0.3 }, white, 2000);
            Check((double)off.SelectToken("dimming.brightness") == 77 && (double)off.SelectToken("color.xy.x") == 0.7 && !(bool)off.SelectToken("on.on") && (int)off.SelectToken("dynamics.duration") == 0, "brightness and color together with off");
            Check(bodies(new HueLight { On = false }, new HueLight { On = true }) == "{\"on\":{\"on\":false}}", "plug: only off");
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

        /// <summary>The night is skipped after 5 seconds, whatever the times are.</summary>
        private static void TestCycleClock()
        {
            foreach (var times in new[] { "05:00-20:00", "07:00-18:00", "10:00-01:00", "06:00-14:00", "03:00-23:00" })
            {
                var schedule = new SimSchedule { Sunrise = times.Substring(0, 5), Sunset = times.Substring(6) };
                var test = new CycleTest(schedule, new PluginSettings());
                var now = new DateTime(2026, 1, 1);
                double seconds = 0, dark = 0, longest = 0, progress = 0;
                var brightMinutes = Enumerable.Range(0, 1440).Count(t => DaylightCurve.Daylight(t, schedule.SunriseMinutes, schedule.SunsetMinutes) > 0);
                var seen = new HashSet<int>();
                for (GameSnapshot game; (game = test.Next(now)) != null && seconds < 300; now = now.AddSeconds(0.25), seconds += 0.25)
                {
                    if (test.Progress < progress - 0.001) { Check(false, times + ": progress goes back"); }
                    progress = test.Progress;
                    if (!game.OnTrack) { continue; }
                    var isDark = DaylightCurve.Daylight(game.TimeOfDay.Value, schedule.SunriseMinutes, schedule.SunsetMinutes) <= 0;
                    dark = isDark ? dark + 0.25 : 0;
                    longest = Math.Max(longest, dark);
                    if (!isDark) { seen.Add((int)game.TimeOfDay.Value / 10); }
                }
                Check(longest >= 4.5 && longest <= 5.5, times + ": night of " + longest + " s");
                Check(seen.Count >= brightMinutes / 10 - 1, times + ": the whole day is shown");
                var nights = schedule.SunsetMinutes == 14 * 60 ? 2 : 1;
                Check(Math.Abs(seconds - (brightMinutes / 8.0 + 5 * nights)) < 1.5, times + ": duration " + seconds);
                Check(progress > 0.98 && test.Progress == 1, times + ": progress " + progress);
            }
        }

        private static async Task TestCycle()
        {
            TestCycleClock();
            var r = new Rig();
            var before = r.State();
            r.Settings.Enabled = false;
            r.Settings.NightBrightness = 0;
            var schedule = new SimSchedule { Name = "Test" };
            Check(r.Controller.StartTest(schedule) && !r.Controller.StartTest(schedule), "starts only once, without the main switch");
            await r.Run(0.5, false, false, null);
            var start = r.Bridge.Light("desk").Brightness.Value;
            Check(start > 75 && start < 90, "afternoon at once: " + start);
            Check(r.Controller.Test.TimeOfDay >= 960 && r.Controller.Test.TimeOfDay < 970, "starts at 16:00");
            await r.Run(5.5, false, false, null);
            await r.Run(34, false, false, null);
            Check(!r.Bridge.Light("desk").On, "off at night");
            var dusk = r.Bridge.Commands.Where(c => c.Contains("\"duration\":1250")).ToList();
            Check(dusk.Count >= 30 && dusk.Count <= 50, "one command per second at dusk: " + dusk.Count);
            await r.Run(50, false, false, null);
            Check(r.Bridge.Light("desk").Brightness > 80, "next day");
            await r.Run(45, false, false, null);
            Check(r.Controller.Test == null && r.Controller.TestResult == CycleTestResult.Completed, "completed");
            Check(r.State() == before && !r.Settings.Enabled, "state restored, switch unchanged");
            Check(r.Bridge.Commands.All(c => !c.Contains("\"brightness\":60.0") && !c.Contains("\"brightness\":60}")), "never the brightness of the menu");
            CheckNoFlash(r, "wall", 2000);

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

            var signal = SimDaylight.IdentifyBody(new HueLight { CanSignal = true });
            Check((int)signal.SelectToken("signaling.duration") == 5000, "flashes for 5 seconds");
            Check(SimDaylight.IdentifyBody(new HueLight()).SelectToken("identify.action") != null, "light without signaling");
        }

        /// <summary>A light that was off fades out and gets its own brightness and color only together with "off".</summary>
        private static void CheckNoFlash(Rig r, string id, int fadeMs)
        {
            var last = r.Bridge.Commands.Where(c => c.StartsWith("light " + id + " ")).Select(c => JObject.Parse(c.Substring(c.IndexOf("{", StringComparison.Ordinal)))).ToList();
            var fade = last.Count > 1 ? last[last.Count - 2] : new JObject();
            Check((double?)fade.SelectToken("dimming.brightness") == 0 && fade["on"] == null && fade["color"] == null && (int)fade.SelectToken("dynamics.duration") == fadeMs, id + " fades out first: " + fade.ToString(Formatting.None));
            Check((bool?)last.Last().SelectToken("on.on") == false, id + " is switched off with its own values: " + last.Last().ToString(Formatting.None));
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
            CheckNoFlash(r, "wall", 500);
        }

        private static void TestRepeatLoop()
        {
            var r = RepeatRig(true, 1);
            var before = r.State();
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
                if (request.Contains("/resource/light")) { return Tuple.Create(200, "{\"errors\":[],\"data\":[{\"id\":\"l1\",\"id_v1\":\"/lights/8\",\"type\":\"light\",\"owner\":{\"rid\":\"d1\",\"rtype\":\"device\"},\"metadata\":{\"name\":\"Büro\"},\"on\":{\"on\":true},\"dimming\":{\"brightness\":42.5},\"signaling\":{\"signal_values\":[\"no_signal\",\"on_off\"]},\"color_temperature\":{\"mirek\":null,\"mirek_schema\":{\"mirek_minimum\":153,\"mirek_maximum\":454}},\"gradient\":{\"points\":[{\"color\":{\"xy\":{\"x\":0.5,\"y\":0.4}}},{\"color\":{\"xy\":{\"x\":0.2,\"y\":0.1}}}],\"mode\":\"interpolated_palette\"},\"color\":{\"xy\":{\"x\":0.5,\"y\":0.4}}},{\"id\":\"p1\",\"type\":\"light\",\"on\":{\"on\":false}}]}"); }
                if (request.Contains("/resource/device")) { return Tuple.Create(200, "{\"errors\":[],\"data\":[{\"id\":\"d1\",\"type\":\"device\",\"metadata\":{\"name\":\"Desk Left\"}},{\"id\":\"d9\",\"type\":\"device\"}]}"); }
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
                    Check(lights[0].Kind == LightKind.Color && lights[0].MirekMax == 454 && lights[0].Gradient.Count == 2 && lights[0].Gradient[1].X == 0.2 && lights[0].GradientMode == "interpolated_palette" && lights[1].Kind == LightKind.Switch, "capabilities");
                    Check(!lights[1].CanDim && lights[0].CanSignal && !lights[1].CanSignal, "plug cannot be dimmed; signaling");
                    var names = await client.GetDeviceNamesAsync(CancellationToken.None);
                    Check(names.Count == 1 && names["d1"] == "Desk Left", "device names");
                    HueClient.ApplyDeviceNames(lights, names);
                    Check(lights[0].Name == "Desk Left" && lights[1].Name == "", "name from the Hue app; unchanged without a device");
                    var twins = new List<HueLight> { new HueLight { DeviceId = "d1", Name = "Top" }, new HueLight { DeviceId = "d1", Name = "Bottom" } };
                    HueClient.ApplyDeviceNames(twins, names);
                    Check(twins[0].Name == "Desk Left – Top" && twins[1].Name == "Desk Left – Bottom", "device with several lights");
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
