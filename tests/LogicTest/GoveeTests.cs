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
    /// <summary>Imitated Govee lights without a network. Like the real ones, brightness and color switch them on.</summary>
    internal sealed class FakeGovee : IGoveeLink
    {
        public sealed class Sent
        {
            public DateTime Time;
            public string Id;
            public string Command;
            /// <summary>Brightness that is visible afterwards; 0 if the light is off.</summary>
            public int Visible;
        }

        public readonly Dictionary<string, GoveeState> Lights = new Dictionary<string, GoveeState>();
        public readonly List<Sent> Commands = new List<Sent>();
        public readonly HashSet<string> Silent = new HashSet<string>();
        /// <summary>Number of commands that get lost from now on.</summary>
        public int Misses;
        public GoveeError? Error;
        public DateTime Now;

        public void Open()
        {
            if (Error.HasValue) { throw new GoveeException(Error.Value, "test"); }
        }

        public void Turn(string id, bool on) { Handle(id, "turn " + (on ? 1 : 0), s => s.On = on); }

        public void Brightness(string id, int percent) { Handle(id, "brightness " + percent, s => { s.On = true; s.Brightness = percent; }); }

        public void Color(string id, GoveeColor color)
        {
            Handle(id, color.Kelvin > 0 ? "white " + color.Kelvin : "color " + color.Red + " " + color.Green + " " + color.Blue, s =>
            {
                s.On = true;
                s.Red = color.Red;
                s.Green = color.Green;
                s.Blue = color.Blue;
                s.Kelvin = color.Kelvin;
            });
        }

        private void Handle(string id, string command, Action<GoveeState> change)
        {
            if (Silent.Contains(id)) { return; }
            if (Misses > 0) { Misses--; return; }
            var state = Lights[id];
            change(state);
            Commands.Add(new Sent { Time = Now, Id = id, Command = command, Visible = state.On ? state.Brightness : 0 });
        }

        public Task<GoveeState> GetStateAsync(string id)
        {
            GoveeState state;
            var answer = !Silent.Contains(id) && Lights.TryGetValue(id, out state) ? JsonConvert.DeserializeObject<GoveeState>(JsonConvert.SerializeObject(state)) : null;
            return Task.FromResult(answer);
        }

        public List<string> Of(string id) { return Commands.Where(c => c.Id == id).Select(c => c.Command).ToList(); }
    }

    /// <summary>Imitated light with an own address on this computer (127.0.0.x) for the real client.</summary>
    internal sealed class FakeGoveeDevice : IDisposable
    {
        // Other ports than the real ones, so that the tests also run while SimHub or a Govee program is open.
        public const int ScanPort = 24001, AnswerPort = 24002, CommandPort = 24003;

        private readonly Socket _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);

        public FakeGoveeDevice(int number, string id)
        {
            Id = id;
            _socket.Bind(new IPEndPoint(IPAddress.Parse("127.0.0." + number), CommandPort));
            Start(_socket, Handle);
        }

        public string Id { get; private set; }
        public GoveeState State = new GoveeState { On = true, Brightness = 73, Kelvin = 3000 };
        public volatile bool Silent;

        public void Dispose() { _socket.Dispose(); }

        private void Handle(JObject message, IPAddress sender)
        {
            if (Silent) { return; }
            var data = (JObject)message["data"];
            switch ((string)message["cmd"])
            {
                case "turn": State.On = (int)data["value"] == 1; break;
                case "brightness": State.Brightness = (int)data["value"]; break;
                case "colorwc":
                    State.Kelvin = (int)data["colorTemInKelvin"];
                    State.Red = (int)data["color"]["r"];
                    break;
                case "devStatus":
                    Answer(sender, "devStatus", new JObject
                    {
                        ["onOff"] = State.On ? 1 : 0, ["brightness"] = State.Brightness, ["colorTemInKelvin"] = State.Kelvin,
                        ["color"] = new JObject { ["r"] = State.Red, ["g"] = 0, ["b"] = 0 }
                    });
                    break;
            }
        }

        private void Answer(IPAddress receiver, string command, JObject data)
        {
            SendRaw(receiver, new JObject { ["msg"] = new JObject { ["cmd"] = command, ["data"] = data } }.ToString());
        }

        public void SendRaw(IPAddress receiver, string text) { _socket.SendTo(Encoding.UTF8.GetBytes(text), new IPEndPoint(receiver, AnswerPort)); }

        /// <summary>Receives the search as a real multicast, but only on this computer.</summary>
        public static IDisposable Listen(Func<IEnumerable<FakeGoveeDevice>> lights)
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Bind(new IPEndPoint(IPAddress.Loopback, ScanPort));
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(IPAddress.Parse("239.255.255.250"), IPAddress.Loopback));
            Start(socket, (message, sender) =>
            {
                if ((string)message["cmd"] != "scan" || (string)message["data"]["account_topic"] != "reserve") { return; }
                // A wrong address in the text: only the real sender may count.
                foreach (var light in lights().Where(l => !l.Silent)) { light.Answer(sender, "scan", new JObject { ["ip"] = "10.9.8.7", ["device"] = light.Id, ["sku"] = "H6008" }); }
            });
            return socket;
        }

        private static void Start(Socket socket, Action<JObject, IPAddress> handle)
        {
            new Thread(() =>
            {
                var buffer = new byte[65536];
                while (true)
                {
                    try
                    {
                        EndPoint sender = new IPEndPoint(IPAddress.Any, 0);
                        var length = socket.ReceiveFrom(buffer, ref sender);
                        handle((JObject)JObject.Parse(Encoding.UTF8.GetString(buffer, 0, length))["msg"], ((IPEndPoint)sender).Address);
                    }
                    catch (ObjectDisposedException) { return; }
                    catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset) { }
                    catch (SocketException) { return; }
                }
            }) { IsBackground = true }.Start();
        }
    }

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
                GoveeLamps = new List<GoveeLamp> { new GoveeLamp { Id = "A" }, new GoveeLamp { Id = "B" }, new GoveeLamp { Id = "C", IsSelected = false } }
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
            TestProblems();
            TestCrash();
            TestBoth();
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
            s.GoveeLamps = new List<GoveeLamp> { new GoveeLamp { Id = "AA:BB:CC:DD:EE:FF:12:34", Model = "H6008", Speed = GoveeSpeed.Slow, IsSelected = false }, null, new GoveeLamp { Id = "AA:BB:CC:DD:EE:FF:12:34" }, new GoveeLamp() };
            s.Normalize();
            Check(s.GoveeLamps.Count == 1 && !s.IsConfigured, "a lamp that is not ticked does not count, double ones are removed");
            s.GoveeLamps[0].IsSelected = true;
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
            r.Settings.GoveeLamps[0].IsSelected = false;
            r.Drive(5, 750);
            Check(r.Govee.Lights["A"].Brightness == 73 && r.Govee.Lights["B"].Brightness == 100, "unticked light is restored, the other one stays");
            r.Settings.GoveeLamps[0].IsSelected = true;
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
                Check(hub.IsReachable(first) == true && hub.IsReachable(second) == null, "reachability");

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
