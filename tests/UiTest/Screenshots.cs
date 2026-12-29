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

namespace UiTest
{
    /// <summary>
    /// Pictures for the README with the real settings. The bridge is only read once for the names of rooms and lights;
    /// the drive that is shown is simulated with lights in memory, so no real light is switched.
    /// </summary>
    internal static class Screenshots
    {
        private const string HiddenIp = "192.168.x.x";
        private const double Scale = 1.5;
        /// <summary>Time of day in the simulated drive: shortly before sunset, so that the glow is visible.</summary>
        private const int MinutesBeforeSunset = 15;

        public static int Create(Application app, string settingsFile, string folder)
        {
            var plugin = new SimDaylight();
            JsonConvert.PopulateObject(File.ReadAllText(settingsFile), plugin.Settings);
            var settings = plugin.Settings;
            settings.Normalize();
            if (!settings.IsHueConfigured) { return Fail("The plugin is not set up on this PC."); }
            var secrets = settings.GoveeLamps.SelectMany(l => new[] { l.Id, l.Address }).Concat(new[] { settings.BridgeIp, settings.BridgeId, settings.BridgeCertificate, settings.ProtectedKey }).Where(s => !string.IsNullOrEmpty(s)).ToList();

            Tuple<List<User.SimDaylightPlugin.Hue.HueRoom>, List<User.SimDaylightPlugin.Hue.HueLight>> data;
            try { data = Task.Run(() => plugin.LoadRoomsAsync(new CancellationTokenSource(15000).Token)).Result; }
            catch (AggregateException ex) { return Fail("The bridge could not be read: " + ex.GetBaseException().GetType().Name); }

            // Replaced before anything is drawn.
            settings.BridgeIp = HiddenIp;
            if (Regex.IsMatch(settings.BridgeName, "[0-9A-Fa-f]{6}")) { settings.BridgeName = "Hue Bridge"; }
            settings.Enabled = true;

            var bridge = new LogicTest.FakeBridge();
            bridge.Rooms.AddRange(data.Item1);
            bridge.Lights.AddRange(data.Item2);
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
            ((ContentControl)control.FindName("ActionEditorHost")).Content = new SimHub.Plugins.UI.ControlsEditor { ActionName = "SimDaylight.ToggleActive", FriendlyName = Loc.T("UI_Button_Toggle") };
            control.ShowRooms(data.Item1, data.Item2);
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
                if (texts.Any(t => secrets.Any(t.Contains) || Regex.IsMatch(t, @"\b\d{1,3}(\.\d{1,3}){3}\b"))) { return Fail("An address or ID is visible on the page: " + parts[0]); }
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
