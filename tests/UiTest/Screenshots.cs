using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Newtonsoft.Json;
using User.SimDaylightPlugin;
using User.SimDaylightPlugin.Govee;
using User.SimDaylightPlugin.Hue;

namespace UiTest
{
    /// <summary>
    /// Pictures for the README with the real settings of sims, colors and timing, but an invented room with invented lights. The bridge is never asked;
    /// the drive that is shown is simulated with lights in memory, so no real light is switched.
    /// </summary>
    internal static class Screenshots
    {
        private const string HiddenIp = "192.xxx.xxx.xxx";
        private const double Scale = 1.5;
        /// <summary>Time of day in the simulated drive: shortly before sunset, so that the glow is visible.</summary>
        private const int MinutesBeforeSunset = 15;

        private static readonly HueRoom Room = new HueRoom { Id = "room", Name = "Mancave" };
        private const string LampName = "Simrig Bias Light";
        private static readonly List<HueLight> Lights = new List<HueLight>
        {
            Light("Desk Left", LightKind.Dimming),
            Light("Desk Right", LightKind.Dimming),
            Light("Ceiling", LightKind.White),
            Light("Ambient Sim Left", LightKind.Color),
            Light("Ambient Sim Right", LightKind.Color),
            Light("Backlight Monitors", LightKind.White),
            Light("Window Light", LightKind.Switch)
        };

        private static HueLight Light(string name, LightKind kind)
        {
            var light = new HueLight { Id = "light " + name, DeviceId = "device " + name, Name = name };
            if (kind != LightKind.Switch) { light.Brightness = 50; }
            if (kind == LightKind.White || kind == LightKind.Color)
            {
                light.MirekMin = 153;
                light.MirekMax = kind == LightKind.Color ? 500 : 454;
            }
            if (kind == LightKind.Color) { light.X = light.Y = 0.4; }
            return light;
        }

        /// <summary>Replaces everything that belongs to the real room.</summary>
        private static void Invent(PluginSettings settings)
        {
            settings.BridgeIp = HiddenIp;
            settings.BridgeId = "bridge";
            settings.BridgeName = "Hue Bridge";
            settings.BridgeCertificate = "";
            settings.ProtectedKey = "x";
            Room.Children = new HashSet<string>(Lights.Select(l => l.DeviceId));
            settings.RoomId = Room.Id;
            settings.RoomName = Room.Name;
            settings.WholeRoom = false;
            settings.LightIds = Lights.Where(l => l.CanDim).Select(l => l.Id).ToList();
            settings.PlugIds = Lights.Where(l => !l.CanDim).Select(l => l.Id).ToList();
            settings.ColorExcludedIds = new List<string>();
            settings.LightMaximums = new Dictionary<string, int>();
            // One lamp with the real maximum
            var maximum = settings.GoveeLamps.Select(l => l.MaxBrightness).DefaultIfEmpty(100).First();
            settings.GoveeLamps = new List<GoveeLamp> { new GoveeLamp { Id = "00:00:00:00:00:00:00:01", Model = "H6008", Name = LampName, MaxBrightness = maximum } };
        }

        public static int Create(Application app, string settingsFile, string folder)
        {
            var plugin = new SimDaylight();
            JsonConvert.PopulateObject(File.ReadAllText(settingsFile), plugin.Settings);
            var settings = plugin.Settings;
            settings.Normalize();
            // Nothing of it may be visible, not even the names.
            var secrets = settings.GoveeLamps.SelectMany(l => new[] { l.Id, l.Address, l.Name })
                .Concat(new[] { settings.BridgeIp, settings.BridgeId, settings.BridgeCertificate, settings.ProtectedKey, settings.RoomName })
                .Where(s => !string.IsNullOrEmpty(s) && s != Room.Name && s != LampName).ToList();
            Invent(settings);
            settings.Enabled = true;

            var bridge = new LogicTest.FakeBridge();
            bridge.Rooms.Add(Room);
            bridge.Lights.AddRange(Lights);
            var sim = settings.Simulations.FirstOrDefault(s => s.Enabled && s.UseColor) ?? settings.Simulations.FirstOrDefault(s => s.Enabled);
            if (sim == null) { return Fail("No sim is switched on."); }
            plugin.ActivateSimulation(sim.Simulation);
            var state = Path.Combine(folder, "state.json");
            var controller = new LightController(settings, () => bridge, state, null, (time, token) => Task.FromResult(0)) { Schedule = plugin.ActiveSimulation };
            plugin.Controller = controller;
            var now = DateTime.UtcNow;
            for (var i = 0; i < 5; i++)
            {
                now = now.AddSeconds(1);
                controller.Game = new GameSnapshot { GameActive = true, OnTrack = true, TimeOfDay = sim.SunsetMinutes - MinutesBeforeSunset, Utc = now };
                controller.StepAsync(now, CancellationToken.None).Wait();
            }

            using (var git = new LogicTest.FakeGitHub())
            {
                plugin.Updates = git.Client(typeof(SimDaylight).Assembly.GetName().Version.ToString());
                plugin.Updates.CheckAsync().Wait();
            }

            // Govee lights are imitated on this computer, the real ones are never asked.
            var lamps = settings.GoveeLamps.Select((l, i) => new LogicTest.FakeGoveeDevice(30 + i, l.Id)).ToList();
            var listener = LogicTest.FakeGoveeDevice.Listen(() => lamps);
            foreach (var lamp in settings.GoveeLamps) { lamp.Address = ""; }
            plugin.Govee = new GoveeHub(() => settings.GoveeLamps, () => { },
                () => new GoveeClient(true, LogicTest.FakeGoveeDevice.ScanPort, LogicTest.FakeGoveeDevice.AnswerPort, LogicTest.FakeGoveeDevice.CommandPort));
            if (lamps.Count > 0) { Task.Run(() => plugin.Govee.CheckAsync()).Wait(); }

            var control = new SettingsControl(plugin);
            control.SetResourceReference(Control.BackgroundProperty, "WhiteBrush");
            // The page adds SimHub's editor itself only within SimHub.
            ((ContentControl)control.FindName("ActionEditorHost")).Content = ActionEditor.Create("SimDaylight.ToggleActive", Loc.T("UI_Button_Toggle"));
            control.ShowRooms(new List<HueRoom> { Room }, Lights);
            var window = new Window { Content = control, Width = 1000, Height = 900, Left = 20, Top = 20 };
            window.Show();
            var tabs = (TabControl)control.FindName("MainTabs");
            var pictures = new Dictionary<string, BitmapSource>();
            foreach (var picture in new[] { "settings,0,top", "color,0,end", "bridge,1,top", "calibration,1,end", "about,2,top" })
            {
                var parts = picture.Split(',');
                tabs.SelectedIndex = int.Parse(parts[1]);
                // Only the lights in memory show it; it ends with the change to the next tab.
                control.IsCalibrating = parts[0] == "calibration";
                for (var i = 0; i < 6; i++) { Program.Pump(); }
                var page = Program.Find<ScrollViewer>(tabs).First(v => ReferenceEquals(v.Style, control.FindResource("Page")));
                if (parts[2] == "end") { page.ScrollToEnd(); } else { page.ScrollToTop(); }
                for (var i = 0; i < 3; i++) { Program.Pump(); }

                var texts = Texts(control).ToList();
                if (texts.Any(t => secrets.Any(t.Contains) || Regex.IsMatch(t, @"\b\d{1,3}(\.\d{1,3}){3}\b"))) { return Fail("An address, ID or real name is visible on the page: " + parts[0]); }
                if (control.HasBridgeError || !control.IsBridgeOk || control.HeadColor == null) { return Fail("The page does not show the normal state: " + parts[0]); }
                if (control.IsCalibrating != (parts[0] == "calibration")) { return Fail("The calibration is not shown correctly: " + parts[0]); }
                pictures.Add(parts[0], Draw(control));
            }
            window.Close();
            plugin.Govee.Dispose();
            listener.Dispose();
            foreach (var lamp in lamps) { lamp.Dispose(); }
            if (File.Exists(state)) { File.Delete(state); }

            // Only complete sets are saved.
            foreach (var picture in pictures)
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(picture.Value));
                using (var file = File.Create(Path.Combine(folder, picture.Key + ".png"))) { encoder.Save(file); }
            }
            Console.WriteLine("Rooms and lights visible: " + settings.RoomName + ": " + string.Join(", ", control.Lights.Concat(control.Plugs).Select(l => l.Name)));
            return 0;
        }

        private static IEnumerable<string> Texts(DependencyObject root)
        {
            foreach (var block in Program.Find<TextBlock>(root)) { yield return new TextRange(block.ContentStart, block.ContentEnd).Text; }
            foreach (var box in Program.Find<TextBox>(root)) { yield return box.Text; }
        }

        private static BitmapSource Draw(FrameworkElement control)
        {
            control.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)(control.ActualWidth * Scale), (int)(control.ActualHeight * Scale), 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
            bitmap.Render(control);
            bitmap.Freeze();
            return bitmap;
        }

        private static int Fail(string message)
        {
            Console.WriteLine("No screenshots: " + message);
            return 1;
        }
    }
}
