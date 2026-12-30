using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using User.SimDaylightPlugin;
using User.SimDaylightPlugin.Govee;
using User.SimDaylightPlugin.Hue;

namespace LogicTest
{
    internal static class GoveeTests
    {
        private static Action<bool, string> Check;
        private static string _folder;

        /// <summary>Lamp A is on, lamp B off, lamp C is connected but not ticked.</summary>
        private sealed class Rig
        {
            public readonly PluginSettings Settings = new PluginSettings
            {
                Enabled = true,
                GoveeLamps = new List<GoveeLamp> { new GoveeLamp { Id = "A" }, new GoveeLamp { Id = "B" }, new GoveeLamp { Id = "C", Use = GoveeUse.Ignore } }
            };
            public readonly FakeGovee Govee = new FakeGovee { Now = new DateTime(2026, 1, 1) };
            public readonly LightController Controller;
            public readonly string Path = System.IO.Path.Combine(_folder, Guid.NewGuid().ToString("N") + ".json");
            public FakeBridge Bridge;

            public Rig(FakeGovee govee = null, string path = null)
            {
                Path = path ?? Path;
                if (govee != null) { Govee = govee; }
                else
                {
                    Govee.Lights["A"] = new GoveeState { On = true, Brightness = 73, Kelvin = 3000 };
                    Govee.Lights["B"] = new GoveeState { On = false, Brightness = 40, Red = 10, Green = 200, Blue = 30 };
                    Govee.Lights["C"] = new GoveeState { On = true, Brightness = 55, Kelvin = 4000 };
                }
                Controller = new LightController(Settings, () => Bridge, Path + ".hue", null, (time, token) => Task.FromResult(0), Govee, Path) { Schedule = new SimSchedule { Enabled = true } };
            }

            public GoveeLamp Lamp(string id) { return Settings.GoveeLamps.Single(l => l.Id == id); }

            public string State() { return JsonConvert.SerializeObject(Govee.Lights); }

            /// <summary>Lets the given time pass in steps of 20 ms; the Hue loop runs every 250 ms.</summary>
            public void Run(double seconds, bool active, bool track, double? time)
            {
                var steps = (int)Math.Round(seconds * 50);
                for (var i = 0; i < steps; i++)
                {
                    Govee.Now = Govee.Now.AddMilliseconds(20);
                    Controller.Game = new GameSnapshot { GameActive = active, OnTrack = track, TimeOfDay = time, Utc = Govee.Now };
                    if (Bridge != null && i % 12 == 0) { Controller.StepAsync(Govee.Now, CancellationToken.None).Wait(); }
                    Controller.StepGovee(Govee.Now);
                }
            }

            public void Menu(double seconds) { Run(seconds, true, false, null); }
            public void Drive(double seconds, double time) { Run(seconds, true, true, time); }
            public void End(double seconds = 12) { Run(seconds, false, false, null); }
        }

        public static void Run(string folder, Action<bool, string> check)
        {
            _folder = folder;
            Check = check;
            TestColor();
            TestSettings();
            TestDrive();
            TestFades();
            TestNight();
            TestColorControl();
            TestSwitch();
            TestPreview();
            TestMaximum();
            TestSwitchOff();
            TestCalibration();
            TestProblems();
            TestCrash();
            TestBoth();
            TestWholeDay(false);
            TestWholeDay(true);
            TestNetwork().Wait();
        }

        private static void TestColor()
        {
            var warm = GoveeColor.For(ColorMath.Mirek(2000), 0, new Xy());
            Check(warm.Kelvin == 0 && warm.Red == 255 && Math.Abs(warm.Green - 137) <= 2 && Math.Abs(warm.Blue - 14) <= 5, "2000 K is imitated: " + warm.Red + " " + warm.Green + " " + warm.Blue);
            Check(GoveeColor.For(ColorMath.Mirek(2700), 0, new Xy()).Kelvin == 2700, "real white from 2700 K on");
            Check(GoveeColor.For(ColorMath.Mirek(5500), 0, new Xy()).Kelvin == 5500, "white of the day");
            var limit = GoveeColor.For(ColorMath.Mirek(2690), 0, new Xy());
            Check(Math.Abs(limit.Green - 167) <= 2 && Math.Abs(limit.Blue - 87) <= 3, "imitated 2690 K: " + limit.Green + " " + limit.Blue);
            var red = GoveeColor.For(ColorMath.Mirek(3000), 1, ColorMath.FromHex("#FF4A14"));
            Check(red.Kelvin == 0 && red.Red == 255 && Math.Abs(red.Green - 0x4A) <= 2 && Math.Abs(red.Blue - 0x14) <= 2, "the full glow has exactly the chosen color");
            var last = GoveeColor.For(ColorMath.Mirek(3000), 0.002, ColorMath.FromHex("#FF4A14"));
            for (var glow = 0.0; glow <= 1; glow += 0.01)
            {
                var next = GoveeColor.For(ColorMath.Mirek(3000), Math.Max(0.002, glow), ColorMath.FromHex("#FF4A14"));
                Check(!next.Differs(last, 4, 0), "glow without a jump at " + glow);
                last = next;
            }
        }

        private static void TestSettings()
        {
            var s = new PluginSettings();
            Check(!s.IsConfigured && !s.IsGoveeConfigured, "nothing is connected at first");
            s.GoveeLamps = new List<GoveeLamp> { new GoveeLamp { Id = "AA:BB:CC:DD:EE:FF:12:34", Model = "H6008", Speed = GoveeSpeed.Slow, Use = GoveeUse.Ignore }, null, new GoveeLamp { Id = "AA:BB:CC:DD:EE:FF:12:34" }, new GoveeLamp() };
            s.Normalize();
            Check(s.GoveeLamps.Count == 1 && !s.IsConfigured, "a lamp that is not ticked does not count, double ones are removed");
            s.GoveeLamps[0].Use = GoveeUse.Control;
            Check(s.IsConfigured && !s.IsHueConfigured && !s.IsPaired, "Govee is sufficient");
            var lamp = JsonConvert.DeserializeObject<PluginSettings>(JsonConvert.SerializeObject(s)).GoveeLamps.Single();
            Check(lamp.Speed == GoveeSpeed.Slow && lamp.StepsPerSecond == 5 && lamp.DisplayName == "H6008 (1234)", "saved and loaded: " + lamp.DisplayName);
            lamp.Name = " Desk ";
            Check(lamp.DisplayName == "Desk", "own name");
            s.SelectRoom("x", "y");
            Check(s.GoveeLamps.Count == 1, "another room keeps the Govee lamps");
            Check(JsonConvert.DeserializeObject<PluginSettings>("{\"DayBrightness\":80}").GoveeLamps.Count == 0, "settings of older versions");
        }

        private static void TestDrive()
        {
            var r = new Rig();
            var before = r.State();
            r.End(5);
            Check(r.Govee.Commands.Count == 0 && !r.Controller.IsControlling, "nothing happens without a game");
            r.Menu(5);
            Check(r.Govee.Lights["A"].Brightness == 60 && r.Govee.Lights["B"].On && r.Govee.Lights["B"].Brightness == 60, "menu: idle brightness, light switched on");
            Check(File.Exists(r.Path) && r.Controller.IsGoveeControlling && !r.Controller.IsHueControlling, "state saved");
            Check(r.Controller.TargetBrightness == 60 && r.Controller.HighestBrightness == 60, "target for the display");
            var first = r.Govee.Commands.Where(c => c.Id == "B").Take(2).ToList();
            Check(first[0].Command == "brightness 1" && first[1].Command == "turn 1" && (first[1].Time - first[0].Time).TotalMilliseconds >= 100, "goes on dark: " + string.Join(", ", r.Govee.Of("B").Take(4)));
            Check(r.Govee.Commands.All(c => !c.Command.StartsWith("white") && !c.Command.StartsWith("color")), "no color without the color control");
            Check(!r.Govee.Of("A").Any(c => c.StartsWith("turn")), "a light that is on is not switched");

            r.Drive(5, 750);
            Check(r.Govee.Lights["A"].Brightness == 100, "noon");
            var count = r.Govee.Commands.Count;
            r.Drive(50, 750);
            Check(r.Govee.Commands.Count == count, "no commands without a change");
            for (var t = 1160; t < 1260; t++) { r.Drive(0.25, t); }
            r.Drive(11, 1260);
            Check(r.Govee.Lights["A"].Brightness == 10, "night: " + r.Govee.Lights["A"].Brightness);
            r.End();
            Check(r.State() == before, "state restored: " + r.State());
            Check(!File.Exists(r.Path) && !r.Controller.IsControlling && r.Controller.TargetBrightness == null, "saved state deleted");
            Check(r.Govee.Of("C").Count == 0, "a light that is not ticked gets no command");
            CheckNoFlash(r, "B");

            // Unticked while driving
            r = new Rig();
            before = r.State();
            r.Drive(4, 750);
            r.Settings.GoveeLamps[0].Use = GoveeUse.Ignore;
            r.Drive(5, 750);
            Check(r.Govee.Lights["A"].Brightness == 73 && r.Govee.Lights["B"].Brightness == 100, "unticked light is restored, the other one stays");
            r.Settings.GoveeLamps[0].Use = GoveeUse.Control;
            r.Drive(5, 750);
            Check(r.Govee.Lights["A"].Brightness == 100, "ticked again");
            r.Settings.Enabled = false;
            r.Drive(8, 750);
            Check(r.State() == before, "switched off: restored");

            // Lights that are off stay off
            r = new Rig();
            r.Settings.TurnOnLights = false;
            r.Drive(20, 750);
            Check(r.Govee.Of("B").Count == 0 && r.Govee.Lights["A"].Brightness == 100, "a light that is off gets no command, as it would go on");
            r.Govee.Lights["B"].On = true;
            r.Drive(15, 750);
            Check(r.Govee.Lights["B"].Brightness == 100, "switched on by hand: follows");
            r.Govee.Lights["A"].On = false;
            count = r.Govee.Of("A").Count;
            r.Drive(30, 750);
            for (var t = 1160; t < 1200; t++) { r.Drive(0.25, t); }
            Check(r.Govee.Of("A").Count == count, "switched off by hand: stays off");
        }

        /// <summary>Whenever the light was off, it goes on at the lowest brightness and becomes brighter step by step.</summary>
        private static void CheckNoFlash(Rig r, string id)
        {
            var commands = r.Govee.Commands.Where(c => c.Id == id).ToList();
            var visible = r.Govee.Commands.First(c => c.Id == id).Command == "brightness 1" ? 0 : commands[0].Visible;
            for (var i = 0; i < commands.Count; i++)
            {
                // Directly before "off", the own brightness is set.
                var ends = i + 1 < commands.Count && commands[i + 1].Command == "turn 0" && commands[i + 1].Time == commands[i].Time;
                if (visible == 0 && commands[i].Visible > 1 && !ends) { Check(false, "flash of " + id + ": " + commands[i].Command + " at " + commands[i].Time.TimeOfDay); }
                visible = commands[i].Visible;
            }
        }

        private static void TestFades()
        {
            foreach (var speed in new[] { GoveeSpeed.Slow, GoveeSpeed.Normal, GoveeSpeed.Fast })
            {
                var r = new Rig();
                r.Settings.TransitionSeconds = 4;
                r.Settings.IdleBrightness = 0;
                r.Lamp("A").Speed = speed;
                r.Menu(8);
                r.Govee.Commands.Clear();
                r.Drive(6, 750);
                var steps = r.Govee.Commands.Where(c => c.Id == "A" && c.Command.StartsWith("brightness")).ToList();
                var expected = r.Lamp("A").StepsPerSecond * 4;
                Check(steps.Count > expected * 0.85 && steps.Count <= expected + 3, speed + ": steps in 4 s: " + steps.Count);
                Check((steps.Last().Time - steps.First().Time).TotalSeconds < 4.2, speed + ": the fade ends in time");
                Check(steps.Zip(steps.Skip(1), (a, b) => b.Visible > a.Visible).All(x => x), speed + ": always brighter");
            }
        }

        private static void TestNight()
        {
            var r = new Rig();
            var before = r.State();
            r.Settings.NightBrightness = 0;
            r.Drive(4, 750);
            for (var t = 1160; t < 1300; t++) { r.Drive(0.25, t); }
            r.Drive(12, 1300);
            Check(!r.Govee.Lights["A"].On && !r.Govee.Lights["B"].On, "off at night");
            var off = r.Govee.Commands.FindIndex(c => c.Id == "A" && c.Command == "turn 0");
            Check(r.Govee.Commands[off].Time > r.Govee.Commands[0].Time && r.Govee.Commands.Take(off).Last(c => c.Id == "A").Command == "brightness 1", "dimmed before it goes off");
            Check(r.Controller.TargetBrightness == 0, "target at night");
            var count = r.Govee.Commands.Count;
            r.Drive(30, 1300);
            Check(r.Govee.Commands.Count == count, "no command in the dark, as it would switch the light on");
            for (var t = 240; t < 420; t++) { r.Drive(0.25, t); }
            Check(r.Govee.Lights["A"].Brightness > 30, "morning");
            CheckNoFlash(r, "A");
            CheckNoFlash(r, "B");
            r.Drive(8, 1300);
            r.End();
            Check(r.State() == before, "restored out of the dark: " + r.State());
        }

        private static void TestColorControl()
        {
            var r = new Rig();
            var before = r.State();
            r.Settings.ColorEnabled = r.Settings.SunsetGlow = true;
            r.Settings.NightBrightness = 0;
            r.Lamp("B").UseColor = false;
            r.Drive(4, 750);
            Check(r.Govee.Lights["A"].Kelvin == 5500, "white of the day: " + r.Govee.Lights["A"].Kelvin);
            Check(!r.Govee.Of("B").Any(c => c.StartsWith("white") || c.StartsWith("color")), "without the tick, a light keeps its color");
            var colors = new List<GoveeColor>();
            for (var t = 1080; t < 1240; t++)
            {
                r.Drive(0.25, t);
                colors.Add(r.Govee.Lights["A"].Color);
            }
            Check(colors.Any(c => c.Kelvin == 0 && c.Green < 100) && colors.Any(c => c.Kelvin == 0 && c.Green > 140), "both colors of the glow");
            Check(colors.Zip(colors.Skip(1), (a, b) => a.Kelvin == 0 && b.Kelvin == 0 && b.Differs(a, 25, 0)).All(x => !x), "no jump of the color");
            r.Drive(12, 1300);
            Check(!r.Govee.Lights["A"].On, "off after the glow");

            // The dawn begins directly with the start color
            r.Settings.SunriseGlow = true;
            r.Govee.Commands.Clear();
            for (var t = 250; t < 300; t++) { r.Drive(0.25, t); }
            var first = r.Govee.Of("A").Take(3).ToList();
            Check(first.Count == 3 && first[0] == "brightness 1" && first[1].StartsWith("color") && first[2] == "turn 1", "order when it goes on: " + string.Join(", ", first));
            CheckNoFlash(r, "A");

            // Switching off the color control
            r.Drive(8, 750);
            r.Settings.ColorEnabled = false;
            r.Drive(5, 750);
            Check(r.Govee.Lights["A"].Kelvin == 3000 && r.Govee.Lights["A"].Brightness == 100, "own color without the color control: " + r.Govee.Lights["A"].Kelvin);
            r.Settings.GoveeCorrection = 0;
            r.Settings.ColorEnabled = r.Settings.MenuGlow = true;
            r.Menu(4);
            var menu = r.Govee.Lights["A"].Color;
            Check(menu.Kelvin == 0 && Math.Abs(menu.Red - 0x3C) <= 2 && Math.Abs(menu.Blue - 0xFF) <= 2, "menu glow");
            r.Lamp("B").UseColor = true;
            r.Menu(4);
            Check(r.Govee.Lights["B"].Blue > 250, "ticked for the color during the control");
            r.End();
            Check(r.State() == before, "color restored: " + r.State());
        }

        private static void TestSwitch()
        {
            // Lost commands
            var r = new Rig();
            var before = r.State();
            r.Settings.NightBrightness = 0;
            r.Drive(4, 1300);
            Check(!r.Govee.Lights["A"].On, "off");
            r.Govee.Lights["A"].On = true;
            r.Drive(12, 1300);
            Check(!r.Govee.Lights["A"].On, "a light that is on by mistake is switched off again");
            r.Govee.Misses = 6;
            r.Drive(20, 750);
            Check(r.Govee.Lights["A"].On && r.Govee.Lights["A"].Brightness == 100 && r.Govee.Lights["B"].Brightness == 100, "lost commands are made up for");
            r.Govee.Lights["A"].Brightness = 20;
            r.Drive(14, 750);
            Check(r.Govee.Lights["A"].Brightness == 100, "changed by hand: follows again");
            r.Govee.Lights["A"].On = false;
            r.Drive(16, 750);
            Check(r.Govee.Lights["A"].On && r.Govee.Lights["A"].Brightness == 100, "switched off by hand: goes on again");
            r.End(2.6);
            r.Govee.Misses = 3;
            r.End(10);
            Check(r.State() == before, "restored in spite of lost commands: " + r.State());

            // A new game before everything is restored
            r = new Rig();
            before = r.State();
            r.Drive(4, 750);
            r.End(6);
            r.Drive(4, 750);
            r.End();
            Check(r.State() == before, "the original state stays");

            // A light that never reports the expected value does not get commands all the time
            r = new Rig();
            r.Drive(4, 750);
            r.Govee.Misses = int.MaxValue;
            r.Govee.Lights["A"].Brightness = 50;
            r.Drive(50, 750);
            Check(int.MaxValue - r.Govee.Misses <= 6, "limited number of corrections: " + (int.MaxValue - r.Govee.Misses));
        }

        private static void TestPreview()
        {
            var r = new Rig();
            var before = r.State();
            r.Lamp("A").UseColor = false;
            r.Controller.Preview = new ColorPreview(ColorMath.FromHex("#FF0000"));
            r.End(1);
            Check(r.Govee.Lights["B"].On && r.Govee.Lights["B"].Brightness == 60 && r.Govee.Lights["B"].Red == 255 && r.Govee.Lights["B"].Green < 5, "preview at once");
            Check(r.Govee.Of("A").Count == 0, "only color lights");
            r.Controller.Preview = new ColorPreview(ColorMath.FromHex("#0000FF"));
            r.End(0.3);
            Check(r.Govee.Lights["B"].Blue == 255, "follows the mouse");
            r.Controller.Preview = null;
            r.End(8);
            Check(r.State() == before, "restored after the preview: " + r.State());

            r.Settings.TurnOnLights = false;
            r.Drive(4, 750);
            r.Controller.Preview = new ColorPreview(ColorMath.FromHex("#0000FF"));
            r.Drive(2, 750);
            Check(r.Govee.Lights["B"].On && r.Govee.Lights["A"].Brightness == 100, "preview while driving");
            r.Controller.Preview = null;
            r.Drive(4, 750);
            Check(!r.Govee.Lights["B"].On, "off again, as it was off before");
            r.End();
            Check(r.State() == before, "restored after preview and game");
        }

        private static void TestMaximum()
        {
            var r = new Rig();
            var before = r.State();
            r.Lamp("A").MaxBrightness = 26;
            r.Drive(5, 750);
            Check(r.Govee.Lights["A"].Brightness == 26 && r.Govee.Lights["B"].Brightness == 100, "only this lamp is darker: " + r.Govee.Lights["A"].Brightness);
            r.Settings.IntervalSeconds = 60;
            r.Lamp("A").MaxBrightness = 50;
            r.Lamp("B").MaxBrightness = 5;
            r.Drive(1, 750);
            Check(r.Govee.Lights["A"].Brightness == 50 && r.Govee.Lights["B"].Brightness == 10, "a change applies at once, 10 % is the limit: " + r.Govee.Lights["B"].Brightness);
            var count = r.Govee.Commands.Count;
            r.Drive(20, 750);
            Check(r.Govee.Commands.Count == count, "no further commands");
            r.Settings.IntervalSeconds = 5;
            r.Settings.NightBrightness = 3;
            r.Settings.MinimumBrightness = 1;
            for (var t = 1160; t < 1300; t++) { r.Drive(0.25, t); }
            r.Drive(12, 1300);
            Check(r.Govee.Lights["B"].On && r.Govee.Lights["B"].Brightness == 1, "a lamp never goes off because of its maximum");
            Check(r.Controller.IsHolding(r.Lamp("A")) && !r.Controller.IsHolding(r.Lamp("C")), "lights that have to be restored");
            r.Controller.Preview = new ColorPreview(ColorMath.FromHex("#0000FF"));
            r.Drive(1, 1300);
            Check(r.Govee.Lights["A"].Brightness == 30 && r.Govee.Lights["B"].Brightness == 6, "preview: " + r.Govee.Lights["A"].Brightness);
            r.Controller.Preview = null;
            r.End();
            Check(r.State() == before, "restored without the maximum: " + r.State());
        }

        /// <summary>Lamps that are not controlled, but off during the control.</summary>
        private static void TestSwitchOff()
        {
            var r = new Rig();
            var before = r.State();
            r.Lamp("A").Use = GoveeUse.SwitchOff;
            r.Drive(15, 750);
            Check(!r.Govee.Lights["A"].On && r.Govee.Lights["B"].Brightness == 100, "off, the other one is controlled");
            Check(!r.Govee.Of("A").Any(c => c.StartsWith("color") || c.StartsWith("white")) && Math.Abs((r.Controller.HighestBrightness ?? 0) - 100) < 0.01, "without a color: " + string.Join(", ", r.Govee.Of("A").Distinct()) + " " + r.Controller.HighestBrightness);
            r.Menu(5);
            Check(!r.Govee.Lights["A"].On, "also in the menu");
            var count = r.Govee.Of("A").Count;
            r.Govee.Lights["A"].On = true;
            r.Drive(30, 750);
            Check(r.Govee.Lights["A"].On && r.Govee.Of("A").Count == count, "switched on by hand: stays on");
            r.End();
            Check(r.State() == before, "restored: " + r.State());
            CheckNoFlash(r, "B");

            // Changed while driving
            r.Drive(5, 750);
            r.Lamp("A").Use = GoveeUse.Control;
            r.Drive(5, 750);
            Check(r.Govee.Lights["A"].On && r.Govee.Lights["A"].Brightness == 100, "controlled from now on");
            r.Lamp("A").Use = GoveeUse.SwitchOff;
            r.Drive(5, 750);
            Check(!r.Govee.Lights["A"].On, "off again");
            r.Lamp("A").Use = GoveeUse.Ignore;
            r.Drive(6, 750);
            Check(r.Govee.Lights["A"].On && r.Govee.Lights["A"].Brightness == 73, "ignored: restored at once");
            r.End();
            Check(r.State() == before, "restored after the changes");

            // A command gets lost; a lamp that is off gets none
            r = new Rig();
            r.Lamp("A").Use = GoveeUse.SwitchOff;
            for (var i = 0; i < 60 && r.Govee.Lights["A"].On; i++) { r.Drive(0.1, 750); }
            Check(!r.Govee.Lights["A"].On, "off after the fade");
            r.Govee.Lights["A"].On = true;
            r.Drive(3, 750);
            Check(!r.Govee.Lights["A"].On, "the command is repeated if the lamp has missed it");
            r = new Rig();
            r.Lamp("B").Use = GoveeUse.SwitchOff;
            r.Drive(15, 750);
            r.End();
            Check(r.Govee.Of("B").Count == 0, "no command for a lamp that is off already");
            r.Lamp("A").Use = GoveeUse.SwitchOff;
            r.Govee.Commands.Clear();
            r.Drive(5, 750);
            Check(!r.Settings.IsConfigured, "only switching off is no control");
        }

        private static void TestCalibration()
        {
            var r = new Rig();
            var before = r.State();
            r.Lamp("A").UseColor = false;
            r.Lamp("B").MaxBrightness = 22;
            r.Controller.Preview = ColorPreview.Calibration(2700);
            r.End(1);
            GoveeState a = r.Govee.Lights["A"], b = r.Govee.Lights["B"];
            Check(a.Brightness == 100 && a.Kelvin == 3000 && b.On && b.Brightness == 22 && b.Kelvin == 2700, "all lamps with their maximum, real white: " + b.Kelvin);
            r.Settings.GoveeCorrection = 100;
            r.Controller.Preview = ColorPreview.Calibration(ColorMath.FromHex("#FF6830"));
            r.End(0.5);
            Check(b.Red == 255 && Math.Abs(b.Green - 35) <= 2 && Math.Abs(b.Blue - 6) <= 2, "corrected color: " + b.Green + " " + b.Blue);
            r.Settings.GoveeCorrection = 0;
            r.End(0.5);
            Check(Math.Abs(b.Green - 104) <= 2 && Math.Abs(b.Blue - 48) <= 2, "follows the slider: " + b.Green + " " + b.Blue);
            Check(!a.On && b.On, "a lamp without colors is off while a color is shown");
            var count = r.Govee.Of("A").Count;
            for (var i = 0; i < 10; i++)
            {
                r.Controller.Preview = ColorPreview.Calibration(new Xy(0.3 + i * 0.01, 0.3));
                r.End(0.1);
            }
            Check(r.Govee.Of("A").Count == count, "no commands while another color is being chosen");
            r.Controller.Preview = ColorPreview.Calibration(4000);
            r.End(1);
            Check(a.On && a.Brightness == 100 && a.Kelvin == 3000 && b.Kelvin == 4000, "on again with a white");
            for (var i = 0; i < 10; i++)
            {
                r.Controller.Preview = ColorPreview.Calibration(new Xy(0.3 + i * 0.01, 0.3));
                r.End(0.1);
            }
            Check(!a.On, "the fade also ends while the color is being changed all the time");
            CheckNoFlash(r, "A");
            Check(r.Govee.Of("C").Count == 0, "an ignored lamp stays as it is");
            r.Controller.Preview = null;
            r.End();
            Check(r.State() == before, "restored after the calibration: " + r.State());
            r = new Rig();
            before = r.State();
            r.Lamp("A").Use = GoveeUse.SwitchOff;
            r.Controller.Preview = new ColorPreview(ColorMath.FromHex("#FF0000"));
            r.End(3);
            Check(r.Govee.Lights["A"].On, "choosing a color switches nothing off");
            r.Controller.Preview = ColorPreview.Calibration(5000);
            r.End(5);
            Check(!r.Govee.Lights["A"].On && r.Govee.Lights["B"].On, "a lamp that is off while driving is off during the calibration");
            r.Controller.Preview = null;
            r.End();
            Check(r.State() == before, "both restored: " + r.State());
            foreach (var exponent in new[] { 1, 1.6, 2.2 })
            {
                var raw = GoveeColor.For(250, 1, GoveeColor.ToXy(255, 120, 60, exponent), exponent);
                Check(raw.Red == 255 && Math.Abs(raw.Green - 120) <= 2 && Math.Abs(raw.Blue - 60) <= 3, "own color of a lamp: a fade starts without a jump " + raw.Green + " " + raw.Blue);
            }
        }

        private static void TestProblems()
        {
            var r = new Rig();
            var before = r.State();
            r.Govee.Silent.Add("A");
            r.Drive(5, 750);
            Check(r.Govee.Lights["B"].Brightness == 100 && r.Controller.GoveeError == null, "a light that does not answer never holds up the others");
            r.Govee.Silent.Clear();
            r.Drive(9, 750);
            Check(r.Govee.Lights["A"].Brightness == 100, "follows as soon as it answers");
            r.Govee.Silent.Add("A");
            r.Drive(12, 750);
            r.End(8);
            Check(!r.Controller.IsControlling && File.Exists(r.Path), "a light without power does not count, its state is kept");
            r.Govee.Silent.Clear();
            r.End(12);
            Check(r.State() == before && !File.Exists(r.Path), "restored later: " + r.State());

            r = new Rig { };
            r.Govee.Error = GoveeError.PortInUse;
            r.Drive(3, 750);
            Check(r.Controller.GoveeError == GoveeError.PortInUse && !r.Controller.IsControlling && r.Govee.Commands.Count == 0, "port in use");
            r.Govee.Error = null;
            r.Drive(14, 750);
            Check(r.Controller.GoveeError == null && r.Govee.Lights["A"].Brightness == 100, "works as soon as the port is free");

            // Day-night test
            r = new Rig();
            r.Settings.Enabled = false;
            before = r.State();
            r.Controller.StartTest(new SimSchedule { Name = "Test" });
            r.End(20);
            Check(r.Controller.Test != null && r.Controller.IsControlling, "test without Hue");
            r.End(130);
            Check(r.Controller.TestResult == CycleTestResult.Completed && r.State() == before, "test completed and restored: " + r.Controller.TestResult);
            r.Controller.StartTest(new SimSchedule { Name = "Test" });
            r.End(4);
            r.Govee.Silent.UnionWith(new[] { "A", "B" });
            r.End(12);
            Check(r.Controller.TestResult == CycleTestResult.Failed, "the test fails if no light answers");
        }

        private static void TestCrash()
        {
            var r = new Rig();
            var before = r.State();
            r.Settings.ColorEnabled = true;
            r.Drive(5, 750);
            var next = new Rig(r.Govee, r.Path);
            Check(next.Controller.IsControlling, "saved state found after a crash");
            next.End();
            Check(next.State() == before && !File.Exists(r.Path), "restored after a crash: " + next.State());

            // In the real loops
            r = new Rig();
            before = r.State();
            r.Controller.Game = new GameSnapshot { GameActive = true, OnTrack = true, TimeOfDay = 750, Utc = DateTime.UtcNow };
            r.Controller.Start();
            for (var i = 0; i < 50 && r.Govee.Lights["B"].Brightness != 100; i++) { Thread.Sleep(100); }
            Check(r.Govee.Lights["B"].Brightness == 100, "loop controls the lights");
            r.Controller.Stop(TimeSpan.FromSeconds(6));
            Check(r.State() == before, "restored when SimHub closes: " + r.State());
        }

        private static void TestBoth()
        {
            var r = new Rig { Bridge = new FakeBridge() };
            r.Bridge.Lights.Add(new HueLight { Id = "desk", DeviceId = "d1", Name = "Desk", On = true, Brightness = 42, Mirek = 300 });
            r.Bridge.Rooms.Add(new HueRoom { Id = "room", Name = "Sim", GroupedLightId = "g1", Children = new HashSet<string> { "d1" } });
            r.Settings.BridgeIp = "1.2.3.4";
            r.Settings.BridgeId = "B1";
            r.Settings.ProtectedKey = "x";
            r.Settings.RoomId = "room";
            var before = r.State();
            r.Drive(5, 750);
            Check(r.Bridge.Light("desk").Brightness == 100 && r.Govee.Lights["A"].Brightness == 100, "both follow");
            r.Bridge.Fail = HueError.Unreachable;
            r.Menu(8);
            Check(r.Govee.Lights["A"].Brightness == 60 && r.Controller.LastError == HueError.Unreachable && r.Controller.GoveeError == null, "Govee works without the bridge");
            r.Bridge.Fail = null;
            r.Govee.Error = GoveeError.PortInUse;
            r.Drive(40, 750);
            Check(r.Bridge.Light("desk").Brightness == 100 && r.Controller.GoveeError == GoveeError.PortInUse, "Hue works without Govee");
            r.Govee.Error = null;
            r.End(25);
            Check(r.State() == before && r.Bridge.Light("desk").Brightness == 42 && !r.Controller.IsControlling, "both restored");

            r.Bridge.Fail = HueError.Unreachable;
            r.Controller.StartTest(new SimSchedule { Name = "Test" });
            r.End(10);
            Check(r.Controller.Test != null, "the test goes on as long as one system works");
            r.Govee.Silent.UnionWith(new[] { "A", "B" });
            r.End(40);
            Check(r.Controller.TestResult == CycleTestResult.Failed, "and fails without both");
        }

        /// <summary>One day in a room with lights of every kind of both systems: each one only gets what it is capable of.</summary>
        private static void TestWholeDay(bool wholeRoom)
        {
            var name = (wholeRoom ? "whole room" : "selection") + ": ";
            var govee = new FakeGovee { Now = new DateTime(2026, 1, 1) };
            govee.Lights[TestRoom.LampId] = new GoveeState { On = true, Brightness = 73, Kelvin = 3000 };
            var r = new Rig(govee) { Bridge = new FakeBridge() };
            r.Bridge.Rooms.Add(TestRoom.Room());
            r.Bridge.Lights.AddRange(TestRoom.Lights());
            TestRoom.Apply(r.Settings, "1.2.3.4");
            r.Settings.WholeRoom = wholeRoom;
            r.Settings.ColorEnabled = r.Settings.SunriseGlow = r.Settings.SunsetGlow = true;
            r.Settings.NightBrightness = 0;
            Func<string> state = () => JsonConvert.SerializeObject(r.Bridge.Lights) + r.State();
            var before = state();
            var controlled = (wholeRoom ? TestRoom.Colors.Concat(TestRoom.Whites).Concat(TestRoom.Dimmable) : TestRoom.Selected).ToList();
            var off = r.Bridge.Lights.Select(l => l.Id).Except(controlled).ToList();
            Check(off.Count == (wholeRoom ? 1 : 4), name + "lights that are not controlled: " + off.Count);

            r.Drive(8, 0);
            Check(r.Bridge.Lights.All(l => !l.On) && !govee.Lights[TestRoom.LampId].On, name + "everything is off at night");
            var wrong = new HashSet<string>();
            var glowing = new HashSet<string>();
            for (var t = 0; t < 1440; t += 4)
            {
                r.Drive(1, t);
                wrong.UnionWith(off.Where(id => r.Bridge.Light(id).On));
                glowing.UnionWith(TestRoom.Colors.Where(id => r.Bridge.Light(id).On && r.Bridge.Light(id).Mirek == null));
                if (t == 720)
                {
                    r.Drive(12, t);
                    Check(controlled.All(id => r.Bridge.Light(id).On && r.Bridge.Light(id).Brightness > 99), name + "all are bright at noon");
                    Check(govee.Lights[TestRoom.LampId].On && govee.Lights[TestRoom.LampId].Brightness == 100 && govee.Lights[TestRoom.LampId].Kelvin == 5500, name + "Govee at noon");
                }
            }
            Check(wrong.Count == 0, name + "lights that are not controlled stay off: " + string.Join(", ", wrong));
            Check(glowing.Count == TestRoom.Colors.Length, name + "the color lights glow: " + string.Join(", ", glowing));
            r.Drive(12, 1439);
            Check(r.Bridge.Lights.All(l => !l.On) && !govee.Lights[TestRoom.LampId].On, name + "off again in the evening");

            Func<string, List<string>> commands = id => r.Bridge.Commands.Where(c => c.StartsWith("light " + id + " ")).ToList();
            Check(!TestRoom.Dimmable.Concat(new[] { TestRoom.Plug }).SelectMany(commands).Any(c => c.Contains("color")), name + "no color for lights without colors");
            Check(!TestRoom.Whites.SelectMany(commands).Any(c => c.Contains("\"color\"")), name + "no glow for lights with white tones");
            Check(commands("Backlight Monitors").Any(c => c.Contains("color_temperature")), name + "white tones");
            Check(!commands(TestRoom.Plug).Any(c => c.Contains("dimming") || c.Contains("dynamics")), name + "the plug is only switched");
            Check(commands(TestRoom.Plug).Count == 1, name + "the plug is switched once: " + commands(TestRoom.Plug).Count);
            Check(r.Bridge.Commands.All(c => c.StartsWith("light ")), name + "no command for the whole room, as it contains a plug");
            r.End(25);
            Check(state() == before && !r.Controller.IsControlling, name + "everything is restored: " + state());
        }

        // ---------- Real client ----------

        private static async Task TestNetwork()
        {
            const string first = "AA:BB:CC:DD:EE:FF:11:11", second = "AA:BB:CC:DD:EE:FF:22:22";
            var a = new FakeGoveeDevice(11, first);
            var b = new FakeGoveeDevice(12, second);
            var lights = new List<FakeGoveeDevice> { a, b };
            var lamps = new List<GoveeLamp>();
            var saved = 0;
            using (FakeGoveeDevice.Listen(() => lights))
            using (var hub = new GoveeHub(() => lamps, () => saved++, () => new GoveeClient(true, FakeGoveeDevice.ScanPort, FakeGoveeDevice.AnswerPort, FakeGoveeDevice.CommandPort)))
            {
                var found = await hub.SearchAsync(CancellationToken.None);
                Check(found.Count == 2 && found[0].Id == first && found[0].Model == "H6008" && found[0].Address.ToString() == "127.0.0.11", "both found with their real addresses");
                lamps = found.Select(d => new GoveeLamp { Id = d.Id, Model = d.Model, Address = d.Address.ToString() }).ToList();

                foreach (var text in new[] { "", "x", "[]", "{\"msg\":5}", "{\"msg\":{\"cmd\":\"devStatus\",\"data\":{\"brightness\":\"x\"}}}", "{\"msg\":{\"cmd\":\"scan\",\"data\":{\"device\":{}}}}" }) { a.SendRaw(IPAddress.Loopback, text); }
                hub.Brightness(first, 40);
                hub.Color(first, new GoveeColor(255, 1, 2, 0));
                await Task.Delay(100);
                var state = await hub.GetStateAsync(first);
                Check(state != null && state.On && state.Brightness == 40 && state.Red == 255 && state.Kelvin == 0, "commands and state");
                Check(b.State.Brightness == 73, "only the addressed light");
                Check(hub.IsReachable(first) == true && hub.IsReachable(second) == true && hub.IsReachable("other") == null, "reachability");

                using (var other = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    try
                    {
                        new GoveeClient(true, FakeGoveeDevice.ScanPort, FakeGoveeDevice.AnswerPort, FakeGoveeDevice.CommandPort).Dispose();
                        Check(false, "the port can only be used once");
                    }
                    catch (GoveeException ex) { Check(ex.Error == GoveeError.PortInUse && !ex.Message.Contains("127."), "port in use: " + ex.Message); }
                }

                a.Silent = true;
                Check(await hub.GetStateAsync(first) == null && hub.IsReachable(first) == false, "no answer");
            }
            a.Dispose();

            // The router has assigned a new address; the hub finds the light itself.
            using (var moved = new FakeGoveeDevice(13, first))
            {
                lights[0] = moved;
                saved = 0;
                using (FakeGoveeDevice.Listen(() => lights))
                using (var hub = new GoveeHub(() => lamps, () => saved++, () => new GoveeClient(true, FakeGoveeDevice.ScanPort, FakeGoveeDevice.AnswerPort, FakeGoveeDevice.CommandPort)))
                {
                    var state = await hub.GetStateAsync(first);
                    Check(state != null, "found under the new address");
                    for (var i = 0; i < 50 && saved == 0; i++) { await Task.Delay(100); }
                    Check(lamps[0].Address == "127.0.0.13" && saved == 1, "new address saved");
                    await hub.IdentifyAsync(first, CancellationToken.None);
                    await Task.Delay(100);
                    Check(moved.State.On, "on again after flashing");
                    lamps = new List<GoveeLamp>();
                    hub.CloseIfUnused();
                    using (var other = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                    {
                        other.Bind(new IPEndPoint(IPAddress.Loopback, FakeGoveeDevice.AnswerPort));
                        Check(true, "port is free without lamps");
                    }
                }
            }
            b.Dispose();
        }
    }
}
