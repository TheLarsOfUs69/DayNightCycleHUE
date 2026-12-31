using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using User.SimDaylightPlugin;
using User.SimDaylightPlugin.Hue;

// The same sizes on every PC: Windows scales the finished picture instead of the page.
[assembly: DisableDpiAwareness]

namespace UiTest
{
    /// <summary>Opens the settings page with sample data, operates it and saves screenshots in both languages.</summary>
    internal static class Program
    {
        private static readonly List<string> BindingErrors = new List<string>();
        private static int _checks, _failures;

        private sealed class Listener : TraceListener
        {
            public override void Write(string message) { }
            public override void WriteLine(string message) { BindingErrors.Add(message); }
        }

        private static Application _app;
        private static string _folder;

        /// <summary>Every area opens the page anew, so that each can run on its own: tools\test.ps1 -Only Night,Drag.</summary>
        private static readonly Dictionary<string, Action> Areas = new Dictionary<string, Action>
        {
            { "Setup", CheckSetup },
            { "Inputs", CheckInputs },
            { "Colors", CheckColors },
            { "Night", () => { var p = Open(true, "de-DE"); CheckNight(p.Control, p.Plugin, p.Plugin.Controller, _folder); } },
            { "Drag", () => { var p = Open(); p.Settings.NightGlow = true; CheckColorDrag(p.Control, _folder); } },
            { "Edges", () => CheckEdges(Open().Control, _folder) },
            { "Look", CheckLook },
            { "Boost", () => { var p = Open(); CheckBoost(p.Plugin, p.Control, _folder); } },
            { "Marker", () => { var p = Open(); CheckMarker(p.Plugin, p.Control, _folder); } },
            { "Sims", () => { var p = Open(); CheckSimulations(p.Plugin, p.Control, _folder); } },
            { "Widths", () => { var p = Open(); AddSimulations(p.Plugin); CheckWidths(p.Plugin, p.Control, _folder); } },
            { "Narrow", () => { var p = Open(); AddSimulations(p.Plugin); CheckNarrow(p.Control, _folder); } },
            { "Cycle", () => { var p = Open(); AddSimulations(p.Plugin); CheckTest(p.Plugin, p.Control, _folder); } },
            { "Editor", () => CheckActionEditor(Open().Control, _folder) },
            { "Transfer", () => { var p = Open(); CheckTransfer(_app, p.Plugin, p.Control, _folder); } },
            { "About", CheckAbout },
            { "Update", () => { var p = Open(true, "de-DE"); CheckUpdate(_app, p.Plugin, p.Control, _folder); } },
            { "Connection", () => ConnectionTests.Run(_app, _folder) }
        };

        /// <param name="args">Folder for the pictures; then the settings for the pictures of the README, or "-" and the areas to test.</param>
        [STAThread]
        private static int Main(string[] args)
        {
            _folder = args[0];
            Directory.CreateDirectory(_folder);
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Listeners.Add(new Listener());
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;

            _app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            // As in a real window, so that everything after an await continues in this thread.
            System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(_app.Dispatcher));
            UseTheme(_app, "BaseDark", "Blue");
            Loc.Initialize(Path.Combine(_folder, "Languages"));
            // Pictures for the README, see tools\screenshots.ps1
            if (args.Length == 2 && args[1] != "-")
            {
                Loc.Activate("en");
                return Screenshots.Create(_app, args[1], _folder);
            }
            var chosen = args.Skip(2).ToList();
            foreach (var area in Areas.Where(a => chosen.Count == 0 || chosen.Contains(a.Key, StringComparer.OrdinalIgnoreCase)))
            {
                var watch = Stopwatch.StartNew();
                try { area.Value(); }
                catch (Exception ex) { Check(false, area.Key + ": " + ex); }
                foreach (var window in _app.Windows.Cast<Window>().ToList()) { window.Close(); }
                Pump();
                Console.WriteLine(watch.Elapsed.TotalSeconds.ToString("0.0").PadLeft(6) + " s  " + area.Key);
            }
            foreach (var error in BindingErrors.Distinct()) { Check(false, "binding: " + error); }
            Console.WriteLine(_checks + " checks, " + _failures + " failures");
            return _failures == 0 ? 0 : 1;
        }

        /// <summary>The page in its own window.</summary>
        private sealed class Page
        {
            public SimDaylight Plugin;
            public SettingsControl Control;
            public Window Window;
            public SimSchedule Active { get { return Plugin.ActiveSimulation; } }
            public PluginSettings Settings { get { return Plugin.Settings; } }

            public T Part<T>(string name) where T : FrameworkElement { return (T)Control.FindName(name); }
        }

        private static Page OpenNew(string language)
        {
            UseTheme(_app, "BaseDark", "Blue");
            Loc.Activate(language);
            var plugin = new SimDaylight();
            plugin.ActivateSimulation("AssettoCorsaRally");
            plugin.ActivateSimulation("LMU");
            plugin.ActivateSimulation("AssettoCorsaEVO");
            var control = new SettingsControl(plugin);
            control.SetResourceReference(Control.BackgroundProperty, "WhiteBrush");
            var window = new Window { Content = control, Width = 1000, Height = 1000, Left = 20, Top = 20, ShowActivated = false };
            window.Show();
            Pump();
            return new Page { Plugin = plugin, Control = control, Window = window };
        }

        /// <summary>With a paired bridge and a selected room, on the tab with the settings; with or without the color control.</summary>
        private static Page Open(bool useColor = true, string language = "en")
        {
            var page = OpenNew(language);
            Pair(page);
            var s = page.Settings;
            s.RoomId = "r1";
            s.WholeRoom = useColor;
            s.LightIds = new List<string> { "l1", "l5" };
            s.PlugIds = new List<string> { "l3" };
            s.Enabled = true;
            s.DayBrightness = 80;
            if (useColor)
            {
                s.ColorEnabled = s.SunriseGlow = s.SunriseBoostEnabled = true;
                s.ColorExcludedIds = new List<string> { "l2" };
                page.Active.Enabled = true;
                page.Active.RampUp = 1.5;
                page.Active.Sunrise = "06:30";
                page.Active.SunriseGlowStart = "06:00";
                page.Active.SunriseGlowEnd = "07:30";
                page.Plugin.Controller = new LightController(s, () => null, Path.Combine(_folder, "state.json"));
            }
            ShowRooms(page.Control);
            page.Part<TabControl>("MainTabs").SelectedIndex = 0;
            Tick(page.Control);
            return page;
        }

        private static void Pair(Page page)
        {
            page.Settings.BridgeIp = "192.168.1.20";
            page.Settings.BridgeName = "Hue Bridge";
            page.Settings.ProtectedKey = "x";
        }

        private static void ShowRooms(SettingsControl control)
        {
            control.ShowRooms(
                new List<HueRoom>
                {
                    new HueRoom { Id = "e1", Name = "Kino", Kind = RoomKind.Entertainment, Children = new HashSet<string> { "l1" } },
                    new HueRoom { Id = "g2", Name = "TV", Kind = RoomKind.Group, Children = new HashSet<string> { "l1" } },
                    new HueRoom { Id = "g1", Name = "Abend", Kind = RoomKind.Group, Children = new HashSet<string> { "l1" } },
                    new HueRoom { Id = "z1", Name = "Rig", Kind = RoomKind.Zone, Children = new HashSet<string> { "l1" } },
                    new HueRoom { Id = "z2", Name = "Decke", Kind = RoomKind.Zone, Children = new HashSet<string> { "l2" } },
                    new HueRoom { Id = "r2", Name = "Werkstatt", Children = new HashSet<string> { "d4" } },
                    new HueRoom { Id = "r1", Name = "Sim-Zimmer", Children = new HashSet<string> { "d1", "d2", "d3", "d5" } }
                },
                new List<HueLight>
                {
                    new HueLight { Id = "l1", DeviceId = "d1", Name = "Schreibtisch", Brightness = 50, X = 0.4, Y = 0.4, MirekMin = 153, MirekMax = 500 },
                    new HueLight { Id = "l2", DeviceId = "d2", Name = "Decke", Brightness = 50, MirekMin = 153, MirekMax = 454 },
                    new HueLight { Id = "l3", DeviceId = "d3", Name = "Steckdose" },
                    new HueLight { Id = "l5", DeviceId = "d5", Name = "TV-Band", Brightness = 50 },
                    new HueLight { Id = "l4", DeviceId = "d4", Name = "Küche", Brightness = 50 }
                });
        }

        /// <summary>Colors and lines of a bias, or only a plain gray bar while it has no effect. Compares the drawn pixels.</summary>
        private static void CheckBar(FrameworkElement bias, bool isActive, string name)
        {
            Pump();
            Check(bias.IsEnabled == isActive, name + ": bias enabled " + bias.IsEnabled);
            int width = (int)bias.ActualWidth, height = (int)bias.ActualHeight;
            var drawing = new DrawingVisual();
            using (var dc = drawing.RenderOpen()) { dc.DrawRectangle(new VisualBrush(bias) { Stretch = Stretch.None }, null, new Rect(0, 0, width, height)); }
            var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            image.Render(drawing);
            var pixels = new int[width * height];
            image.CopyPixels(pixels, width * 4, 0);
            // Without the rounded corners; the lines are higher than the bar.
            var inside = Enumerable.Range(6, width - 12).Select(x => pixels[height / 2 * width + x]).Distinct().ToList();
            var above = Enumerable.Range(6, width - 12).Count(x => pixels[(height / 2 - 9) * width + x] != 0);
            var isGray = inside.Count == 1 && inside[0] != 0 && (inside[0] & 255) == (inside[0] >> 8 & 255) && (inside[0] & 255) == (inside[0] >> 16 & 255);
            Check(isActive ? inside.Count > 10 && above > 0 : isGray && above == 0, name + ": " + inside.Count + " colors, " + above + " pixels of lines");
        }

        /// <summary>From the first start to a paired bridge with a selected room.</summary>
        private static void CheckSetup()
        {
            var page = OpenNew("de-DE");
            var plugin = page.Plugin;
            var control = page.Control;
            var window = page.Window;
            var folder = _folder;
            Check(((TabItem)Find<TabControl>(control).First().SelectedItem).Name == "BridgeTab", "opens the setup without a bridge");
            Check(control.HeadBridge == "Nicht verbunden" && control.HeadSimulation == "Assetto Corsa EVO" && control.HeadTime == "--:--" && control.HeadPercent == "--" && control.HeadColor == null, "overview before the setup");
            Check(!control.CanSwitch, "cannot be switched on before the setup");
            Save(control, folder, "1-new");

            Pair(page);
            ShowRooms(control);
            var combo = Find<ComboBox>(control).First(c => c.Name == "RoomCombo");
            Check(string.Join(",", control.Rooms.Select(r => r.Room.Id)) == "r1,r2,z2,z1,g1,g2,e1", "rooms, zones, groups, areas; each sorted by name");
            Check(control.Rooms[4].Name == "Abend (Gruppe)" && control.Rooms[6].Name == "Kino (Entertainment-Bereich)", "kind is shown");
            combo.SelectedIndex = 0;
            Pump();
            Check(plugin.Settings.RoomId == "r1" && control.Lights.Count == 3 && control.Plugs.Count == 1, "room selected, only its devices are listed");
            Check(control.CanSwitch, "can be switched on");
            var others = Find<CheckBox>(control).First(c => c.Name == "OthersCheck");
            Check(!others.IsEnabled && others.IsChecked == true, "no other lights while all are controlled; the setting is kept");
            Save(control, folder, "1-all");
            control.WholeRoom = false;
            Pump();
            Check(others.IsEnabled && plugin.Settings.SwitchOffOthers, "other lights can be switched off");
            Check(string.Join(",", plugin.Settings.LightIds.OrderBy(x => x)) == "l1,l2,l5", "starts with all dimmable lights");
            Pump();
            Find<CheckBox>(control).First(c => c.DataContext is LightItem && ((LightItem)c.DataContext).Light.Id == "l2").IsChecked = false;
            Pump();
            Check(string.Join(",", plugin.Settings.LightIds) == "l1,l5", "light deselected");
            var plug = Find<CheckBox>(control).First(c => c.DataContext is LightItem && ((LightItem)c.DataContext).Light.Id == "l3");
            Check(plug.IsChecked == false, "plugs are not selected at first");
            plug.IsChecked = true;
            Pump();
            Check(string.Join(",", plugin.Settings.PlugIds) == "l3" && string.Join(",", plugin.Settings.LightIds) == "l1,l5", "plug selected");
            Check(LightsPlace(control).X > 300 && LightsPlace(control).Y == 0, "room and lights side by side");
            window.Width = 700;
            Pump();
            Check(LightsPlace(control).X == 0 && LightsPlace(control).Y > 40, "one below the other in a narrow window");
            Save(control, folder, "1-narrow");
            window.Width = 1000;
            Pump();
            var enabled = Find<CheckBox>(control).First(c => c.Name == "EnabledCheck");
            Func<string> state = () => ((TextBlock)control.FindName("EnabledState")).Text;
            var left = enabled.TranslatePoint(new Point(), control).X;
            Check(state() == "Inaktiv", "text of the main switch: " + state());
            enabled.IsChecked = true;
            Pump();
            Check(plugin.Settings.Enabled && state() == "Aktiv", "main switch: " + state());
            Check(Math.Abs(enabled.TranslatePoint(new Point(), control).X - left) < 0.1, "the switch does not move");
            Check(control.IsBridgeOk && ((SolidColorBrush)((System.Windows.Shapes.Ellipse)control.FindName("HeadDot")).Fill).Color == Color.FromRgb(0x2E, 0xA0, 0x43), "dot is green");
            Check(control.HeadBridge == "HUE verbunden", "bridge in the overview");
            Save(control, folder, "1-paired");

            Check(((TabItem)((TabControl)new SettingsControl(plugin).FindName("MainTabs")).SelectedItem).Name == "SettingsTab", "opens the settings with a bridge");
            CheckHead(control);
            foreach (var width in new[] { 700, 1000 })
            {
                window.Width = width;
                Pump();
                CheckHead(control);
                Check(Find<TabItem>(control).All(HasWholeText), "names of the tabs are not cut off: " + width);
            }
            Check(string.Join(",", Find<TabControl>(control).First().Items.Cast<TabItem>().Select(i => i.Header)) == "Licht- & Farbeinstellungen,Verbindung & Lichter,Info", "order of the tabs");
        }

        /// <summary>Times, factors, sliders and lists of the first cards.</summary>
        private static void CheckInputs()
        {
            var page = Open(false, "de-DE");
            var plugin = page.Plugin;
            var control = page.Control;
            var active = page.Active;
            var combo = page.Part<ComboBox>("RoomCombo");
            var box = Find<TextBox>(control).First(t => ReferenceEquals(t.DataContext, active));
            var toggle = Find<CheckBox>(control).First(c => ReferenceEquals(c.DataContext, active));
            Check(toggle.IsChecked == false && !active.Enabled, "simulation is switched off at first");
            toggle.IsChecked = true;
            Check(active.Enabled && plugin.Settings.Simulations.Count(x => x.Enabled) == 1, "only this simulation is switched on");
            // Fixed format: only valid digits, the separator is skipped
            box.Select(0, 0);
            TypeText(box, "2145");
            Check(box.Text == "21:45", "time typed: " + box.Text);
            box.Select(0, 0);
            TypeText(box, "x-1 9");
            Check(box.Text == "19:45", "only digits: " + box.Text);
            box.Select(0, 0);
            TypeText(box, "27");
            Check(box.Text == "20:45", "no 27 hours: " + box.Text);
            box.Select(3, 0);
            TypeText(box, "7");
            Check(box.Text == "20:45", "no 75 minutes: " + box.Text);
            box.SelectAll();
            TypeText(box, "7:15");
            Check(box.Text == "07:15", "short input: " + box.Text);
            Press(box, Key.Back);
            Press(box, Key.Back);
            Press(box, Key.Back);
            Check(box.Text == "00:00" && box.SelectionStart == 1, "backspace sets digits to 0: " + box.Text);
            ((StepBox)box).Paste("abc");
            ((StepBox)box).Paste("23:45");
            Check(box.Text == "23:45" && active.Sunrise == "05:00", "pasted, applies when leaving");
            Press(box, Key.Up);
            Check(box.Text == "23:50" && active.Sunrise == "23:50", "arrow: 5 minutes: " + active.Sunrise);
            Press(box, Key.Up);
            Press(box, Key.Up);
            Check(box.Text == "00:00" && active.Sunrise == "00:00", "arrow up after midnight, applies immediately: " + active.Sunrise);
            Press(box, Key.Down);
            Press(box, Key.Down);
            Check(box.Text == "23:50" && active.Sunrise == "23:50", "arrow down: " + active.Sunrise);

            box.Select(0, 0);
            TypeText(box, "0815");
            Check(active.Sunrise == "23:50", "typed, not applied yet");
            LeaveWindow(box);
            Check(active.Sunrise == "08:15", "applied when changing to another window: " + active.Sunrise);

            box.Text = "6:30";
            box.GetBindingExpression(TextBox.TextProperty).UpdateSource();
            Check(active.Sunrise == "06:30" && box.Text == "06:30", "sunrise changed: " + box.Text);
            box.Text = "99";
            box.GetBindingExpression(TextBox.TextProperty).UpdateSource();
            Pump();
            Check(active.Sunrise == "06:30" && box.Text == "06:30", "invalid time is reset: " + box.Text);
            var ramp = Find<TextBox>(control).First(t => ReferenceEquals(t.DataContext, active) && t.GetBindingExpression(TextBox.TextProperty).ParentBinding.Path.Path == "RampUpText");
            Check(ramp.Text == "1,0", "German separator: " + ramp.Text);
            for (var i = 0; i < 12; i++) { Press(ramp, Key.Up); }
            Check(ramp.Text == "2,0" && active.RampUp == 2, "arrow up ends at 2: " + ramp.Text);
            for (var i = 0; i < 25; i++) { Press(ramp, Key.Down); }
            Check(ramp.Text == "0,0" && active.RampUp == 0, "arrow down ends at 0: " + ramp.Text);
            ramp.Select(0, 0);
            TypeText(ramp, "39.7");
            Check(ramp.Text == "0,7", "no 3 or 9: " + ramp.Text);
            ramp.Select(0, 0);
            TypeText(ramp, "25");
            Check(ramp.Text == "2,0", "at most 2: " + ramp.Text);
            ramp.Select(0, 0);
            TypeText(ramp, "1.5");
            ramp.GetBindingExpression(TextBox.TextProperty).UpdateSource();
            Check(ramp.Text == "1,5" && active.RampUp == 1.5 && active.RampDown == 1, "ramp-up typed: " + ramp.Text);
            Func<string, TextBox> cell = path => Find<TextBox>(control).First(t => ReferenceEquals(t.DataContext, active) && t.GetBindingExpression(TextBox.TextProperty).ParentBinding.Path.Path == path);
            var glowStart = cell("SunriseGlowStart");
            // Sunrise was at 23:50 and 08:15 in between: only the time that did not fit moved.
            Check(glowStart.Text == "23:50" && cell("SunriseGlowEnd").Text == "08:15" && !glowStart.IsEnabled && !cell("SunsetGlowEnd").IsEnabled, "glow always includes the sunrise, disabled without color control: " + glowStart.Text + "-" + cell("SunriseGlowEnd").Text);
            active.SunriseGlowStart = "06:00";
            active.SunriseGlowEnd = "07:30";
            plugin.Settings.ColorEnabled = true;
            Pump();
            Check(glowStart.IsEnabled && cell("SunsetGlowEnd").IsEnabled, "glow times with color control");
            active.UseColor = false;
            Pump();
            Check(!glowStart.IsEnabled && !cell("SunsetGlowEnd").IsEnabled, "simulation without color");
            active.UseColor = true;
            Pump();
            Press(glowStart, Key.Up);
            Check(glowStart.Text == "06:05" && active.SunriseGlowStart == "06:05", "arrow: 5 minutes: " + glowStart.Text);
            glowStart.Select(0, 0);
            TypeText(glowStart, "0900");
            glowStart.GetBindingExpression(TextBox.TextProperty).UpdateSource();
            Pump();
            Check(glowStart.Text == "06:30" && cell("SunriseGlowEnd").Text == "07:30", "start at most at sunrise: " + glowStart.Text);
            for (var i = 0; i < 3; i++) { Press(glowStart, Key.Up); }
            Check(glowStart.Text == "06:30", "arrow stops at the sunrise: " + glowStart.Text);
            for (var i = 0; i < 3; i++) { Press(cell("SunriseGlowEnd"), Key.Down); }
            Check(cell("SunriseGlowEnd").Text == "07:15" && active.SunriseGlowEnd == "07:15", "arrow at the end of the glow: " + cell("SunriseGlowEnd").Text);
            active.SunriseGlowEnd = "07:30";
            active.SunriseGlowStart = "06:00";
            plugin.Settings.ColorEnabled = false;
            Pump();
            var slider = Find<Slider>(control).First(x => x.GetBindingExpression(System.Windows.Controls.Primitives.RangeBase.ValueProperty).ParentBinding.Path.Path == "Settings.DayBrightness");
            slider.Value = 80;
            Check(plugin.Settings.DayBrightness == 80, "slider");
            Func<string, Slider> sliderOf = path => Find<Slider>(control).First(x => x.GetBindingExpression(System.Windows.Controls.Primitives.RangeBase.ValueProperty).ParentBinding.Path.Path == path);
            Slider interval = sliderOf("Settings.IntervalSeconds"), fade = sliderOf("Settings.CommandFadeSeconds"), transition = sliderOf("Settings.TransitionSeconds");
            Check(fade.Value == 5 && fade.Maximum == 5 && transition.Value == 2 && transition.Maximum == 10, "only the fade of the commands ends at the interval");
            transition.Value = 8.5;
            interval.Value = 12;
            Pump();
            Check(fade.Value == 12 && fade.Maximum == 12 && transition.Value == 8.5 && plugin.Settings.CommandFadeSeconds == 12, "longer interval");
            interval.Value = 3;
            Pump();
            Check(fade.Value == 3 && transition.Value == 8.5 && plugin.Settings.TransitionSeconds == 8.5 && plugin.Settings.CommandFadeSeconds == 3, "shorter interval");
            interval.Value = 5;
            transition.Value = 2.5;
            Pump();
            var repeat = Find<ComboBox>(control).First(c => c.Name == "RepeatCombo");
            Check(!repeat.IsEnabled && repeat.Items.Count == 10 && (int)repeat.SelectedItem == 2, "repetitions are off at first");
            Find<CheckBox>(control).First(c => c.Name == "RepeatCheck").IsChecked = true;
            Pump();
            repeat.SelectedItem = 3;
            Check(repeat.IsEnabled && plugin.Settings.RepeatSwitching && plugin.Settings.RepeatCount == 3, "repetitions selected");
            var repeatCheck = Find<CheckBox>(control).First(c => c.Name == "RepeatCheck");
            var position = repeat.TranslatePoint(new Point(0, repeat.ActualHeight / 2), repeatCheck);
            Check(Math.Abs(position.Y - repeatCheck.ActualHeight / 2) < 2 && position.X > repeatCheck.ActualWidth, "number of commands is beside the switch");
            Check((string)combo.SelectionBoxItem.GetType().Name == "RoomItem" && control.SelectedRoom.Name == "Sim-Zimmer (Raum)", "room in the list");
            Save(control, _folder, "2-de");

            Loc.Activate("en");
            Pump();
            Check(ramp.Text == "1.5", "English separator: " + ramp.Text);
            Press(ramp, Key.Up);
            Check(ramp.Text == "1.6" && active.RampUp == 1.6, "arrow in English: " + ramp.Text);
        }

        /// <summary>Color control, its wheel, bias, smoothing, boost and the tests of the glows.</summary>
        private static void CheckColors()
        {
            var page = Open(false, "de-DE");
            var plugin = page.Plugin;
            var control = page.Control;
            var active = page.Active;
            var folder = _folder;
            active.Sunrise = "06:30";
            active.SunriseGlowStart = "06:00";
            active.SunriseGlowEnd = "07:30";
            Pump();
            var simColor = Find<CheckBox>(control).First(c => ReferenceEquals(c.DataContext, active) && c.GetBindingExpression(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty).ParentBinding.Path.Path == "UseColor");
            var sunrise = Find<Button>(control).First(b => b.Name == "SunriseEndField");
            Check(!simColor.IsEnabled && simColor.IsChecked == true && !sunrise.IsEnabled, "color control is off at first");
            Check(string.Join("|", control.ColorLights.Select(l => l.Light.Id + l.IsSelected + l.CanSelect)) == "l1TrueTrue", "only the controlled lights with colors or white tones");
            Check(string.Join("|", control.CalibrationLights.Select(l => l.Name).OrderBy(n => n)) == string.Join("|", control.Lights.Where(l => l.IsSelected).Select(l => l.Name).OrderBy(n => n)) && control.CalibrationLights.Count == 2, "the calibration also has lights that can only be dimmed");
            control.WholeRoom = true;
            Pump();
            Check(string.Join("|", control.ColorLights.Select(l => l.KindText)) == "Weißtöne (2200–6500 K)|Farbe", "types: " + string.Join("|", control.ColorLights.Select(l => l.KindText)));
            Check(control.HasColorLights && control.Lights.Any(l => l.KindText == "Nur dimmbar") && control.Plugs.All(p => p.KindText == "Nur ein/aus"), "types of the other lists");
            var colorCheck = Find<CheckBox>(control).First(c => c.Name == "ColorCheck");
            colorCheck.BringIntoView();
            Pump();
            colorCheck.IsChecked = true;
            Find<CheckBox>(control).First(c => c.Name == "SunriseCheck").IsChecked = true;
            Pump();
            Check(plugin.Settings.ColorEnabled && simColor.IsEnabled && sunrise.IsEnabled && plugin.Settings.SunriseGlow && !plugin.Settings.SunsetGlow, "color control switched on");
            control.ColorLights[0].IsSelected = false;
            Check(string.Join(",", plugin.Settings.ColorExcludedIds) == "l2", "light only dimmed");
            var kelvin = Find<Slider>(control).First(x => x.GetBindingExpression(System.Windows.Controls.Primitives.RangeBase.ValueProperty).ParentBinding.Path.Path == "Settings.NightKelvin");
            var nightBrightness = plugin.Settings.NightBrightness;
            plugin.Settings.NightBrightness = 0;
            Pump();
            Check(!kelvin.IsEnabled, "no white tone for the night while the lights are off");
            Save(control, folder, "2-de-night-off");
            plugin.Settings.NightBrightness = nightBrightness;
            Pump();
            Check(kelvin.IsEnabled, "white tone for the night");
            kelvin.Value = 2700;
            Check(plugin.Settings.NightKelvin == 2700, "white tone");
            sunrise.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Pump();
            var popup = (System.Windows.Controls.Primitives.Popup)control.FindName("ColorPopup");
            var wheel = (ColorWheel)control.FindName("Wheel");
            Check(popup.IsOpen && wheel.SelectedColor == "#FF8C69", "color wheel shows the current color: " + wheel.SelectedColor);
            Save((FrameworkElement)popup.Child, folder, "2-de-wheel");
            var panel = (FrameworkElement)control.FindName("ColorPanel");
            var target = (FrameworkElement)popup.PlacementTarget;
            var scroller = Find<ScrollViewer>(Find<TabControl>(control).First()).First(v => ReferenceEquals(v.Style, control.FindResource("Page")));
            var offset = scroller.VerticalOffset;
            scroller.ScrollToEnd();
            Pump();
            // The popup only moves along when it is placed again.
            popup.HorizontalOffset -= 1;
            popup.HorizontalOffset += 1;
            Pump();
            var distance = panel.PointToScreen(new Point()) - target.PointToScreen(new Point(0, target.ActualHeight));
            Check(panel.ActualWidth == 272 && popup.Child.RenderSize.Width == 320, "color picker has room for its shadow: " + panel.ActualWidth + " " + popup.Child.RenderSize.Width);
            var scale = PresentationSource.FromVisual(control).CompositionTarget.TransformToDevice.M11;
            Check(Math.Abs(distance.X / scale) < 1 && Math.Abs(distance.Y / scale - 4) < 1, "color picker is directly below its button: " + distance + ", scale " + scale);
            scroller.ScrollToVerticalOffset(offset);
            Pump();
            wheel.Pick(new Point(1000, 125));
            Check(plugin.Settings.SunriseGlowColor == "#FF0000", "red at the right edge: " + plugin.Settings.SunriseGlowColor);
            wheel.Pick(new Point(wheel.ActualWidth / 2, wheel.ActualHeight / 2));
            Check(plugin.Settings.SunriseGlowColor == "#FFFFFF", "white in the center: " + plugin.Settings.SunriseGlowColor);
            wheel.Pick(new Point(20, 125));
            Pump();
            Check(((SolidColorBrush)sunrise.Background).Color == (Color)ColorConverter.ConvertFromString(plugin.Settings.SunriseGlowColor), "color field shows the color");
            popup.IsOpen = false;
            Pump();

            // The other color of the glow
            var sunriseStart = Find<Button>(control).First(b => b.Name == "SunriseStartField");
            var endColor = plugin.Settings.SunriseGlowColor;
            sunriseStart.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Pump();
            Check(popup.IsOpen && wheel.SelectedColor == "#6E9BFF", "color wheel shows the start color: " + wheel.SelectedColor);
            wheel.Pick(new Point(20, 125));
            Pump();
            Check(plugin.Settings.SunriseGlowStartColor != "#6E9BFF" && plugin.Settings.SunriseGlowColor == endColor, "only the start color is changed");
            Check(((SolidColorBrush)sunriseStart.Background).Color == (Color)ColorConverter.ConvertFromString(plugin.Settings.SunriseGlowStartColor), "field of the start color");
            var strip = Find<Border>(control).Select(b => b.Background).OfType<LinearGradientBrush>().Where(b => b.GradientStops.Count == 2)
                .Any(b => b.GradientStops[0].Color == ((SolidColorBrush)sunriseStart.Background).Color && b.GradientStops[1].Color == ((SolidColorBrush)sunrise.Background).Color);
            Check(strip, "transition between the fields");
            plugin.Settings.SunriseGlowStartColor = "#6E9BFF";
            popup.IsOpen = false;
            Pump();

            // Bias: the line is at its value on the bar, whose colors change with it
            var bias = (BiasSlider)control.FindName("SunriseBias");
            var line = Find<System.Windows.Controls.Primitives.Thumb>(bias).First();
            foreach (var value in new[] { 20, 80, 35 })
            {
                bias.Value = value;
                Pump();
                var x = line.TranslatePoint(new Point(line.ActualWidth / 2, 0), bias).X;
                Check(plugin.Settings.SunriseGlowBias == value && Math.Abs(x - bias.ActualWidth * value / 100) < 1, "line of the bias " + value + ": " + x + " of " + bias.ActualWidth);
                var stops = ((LinearGradientBrush)bias.BarBrush).GradientStops;
                Check(Math.Abs((stops[0].Offset + stops[1].Offset) / 2 - value / 100.0) < 1e-6 && stops[0].Color == (Color)ColorConverter.ConvertFromString("#6E9BFF"), "course of the colors in the bar");
            }
            Check(!((BiasSlider)control.FindName("SunsetBias")).IsEnabled, "no bias without glow");
            plugin.Settings.SunriseGlowBias = 50;
            Pump();
            Check(bias.Value == 50, "slider follows the setting");

            // Steps of the smoothing
            var steps = (ListBox)control.FindName("SmoothingSteps");
            Check(steps.SelectedIndex == 0 && steps.Items.Count == 3, "smoothing is off at first");
            foreach (var step in new[] { 2, 1 })
            {
                ((ListBoxItem)steps.Items[step]).IsSelected = true;
                Pump();
                Check(plugin.Settings.CurveSmoothing == step, "smoothing step " + step);
            }
            // Ctrl and click would remove the selection
            ((ListBoxItem)steps.Items[1]).IsSelected = false;
            Pump();
            Check(plugin.Settings.CurveSmoothing == 1 && steps.SelectedIndex == 1, "one step is always selected: " + steps.SelectedIndex);
            plugin.Settings.CurveSmoothing = 0;
            Pump();
            Check(steps.SelectedIndex == 0, "steps follow the setting");

            // Dawn: the natural value is only replaced by moving the slider
            var dawn = (Slider)control.FindName("DawnSlider");
            var own = control.SelectedSimulation;
            Check(own.DawnMinutes == 0 && dawn.Value == own.Dawn && dawn.IsEnabled, "natural dawn " + dawn.Value);
            dawn.Value = 90;
            Pump();
            Check(own.DawnMinutes == 90 && own.DuskMinutes == 0, "dawn of the sim");
            own.DawnMinutes = 0;
            Pump();
            Check(dawn.Value == own.Dawn && own.DawnMinutes == 0, "natural dawn again");

            // Light boost
            var boostCheck = Find<CheckBox>(control).First(c => c.Name == "SunriseBoostCheck");
            var boost = Find<TextBox>(control).First(t => t.Name == "SunriseBoostBox");
            Check(boostCheck.IsEnabled && !boost.IsEnabled && boost.Text == "2,0", "boost is off at first: " + boost.Text);
            Check(!Find<CheckBox>(control).First(c => c.Name == "SunsetBoostCheck").IsEnabled, "no boost without glow");
            boostCheck.IsChecked = true;
            Pump();
            Check(boost.IsEnabled && plugin.Settings.SunriseBoostEnabled && !plugin.Settings.SunsetBoostEnabled, "boost switched on");
            Press(boost, Key.Up);
            Check(boost.Text == "2,1" && plugin.Settings.SunriseBoost == 2.1, "arrow up: " + boost.Text);
            plugin.Settings.SunriseBoost = 1.2;
            for (var i = 0; i < 4; i++) { Press(boost, Key.Down); }
            Check(boost.Text == "1,0" && plugin.Settings.SunriseBoost == 1, "arrow down ends at 1: " + boost.Text);
            plugin.Settings.SunriseBoost = 9.8;
            for (var i = 0; i < 4; i++) { Press(boost, Key.Up); }
            Check(boost.Text == "10,0" && plugin.Settings.SunriseBoost == 10, "arrow up ends at 10: " + boost.Text);
            foreach (var input in new[] { "35|3,5", "3.5|3,5", "1,5|1,5", "15|1,5", "100|10,0", "10,5|10,0", "95|9,5", "0|2,0" })
            {
                boost.Text = "2,0";
                boost.Select(0, 0);
                TypeText(boost, input.Split('|')[0]);
                Check(boost.Text == input.Split('|')[1], "typed " + input + ": " + boost.Text);
            }
            boost.Text = "10,0";
            boost.Select(1, 0);
            TypeText(boost, "5");
            Check(boost.Text == "5,0", "one digit instead of 10: " + boost.Text);
            boost.Select(0, 0);
            Press(boost, Key.Delete);
            boost.GetBindingExpression(TextBox.TextProperty).UpdateSource();
            Pump();
            Check(boost.Text == "1,0" && plugin.Settings.SunriseBoost == 1, "less than 1 is corrected: " + boost.Text);
            Find<Button>(control).First(b => b.Name == "ResetColors").BringIntoView();
            Pump();
            Save(control, folder, "2-de-boost");

            // Color test
            var sunriseTest = Find<Button>(control).First(b => b.Name == "SunriseTest");
            var sunsetTest = Find<Button>(control).First(b => b.Name == "SunsetTest");
            var click = new Action<Button>(b => { b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(); });
            var controller = new LightController(plugin.Settings, () => null, Path.Combine(folder, "state.json"));
            plugin.Controller = controller;
            // A glow that is switched off disables its row
            Func<string, bool> isRowEnabled = glow =>
            {
                var parts = (glow == "Menu" ? new[] { "Field", "Test" } : new[] { "StartField", "EndField", "Connection", "Test", "Bias", "BiasLabel", "BiasValue", "BoostCheck" }).Select(x => ((UIElement)control.FindName(glow + x)).IsEnabled).ToList();
                Check(parts.Distinct().Count() == 1, "whole row of " + glow + ": " + string.Join(" ", parts));
                return parts[0];
            };
            var headings = ((GlowGrid)control.FindName("GlowGrid")).Children.Cast<FrameworkElement>().Where(b => Grid.GetRow(b) == 0 && Grid.GetColumn(b) > 0).ToList();
            foreach (var glow in new[] { "Sunrise", "Sunset", "Menu" })
            {
                var check = (CheckBox)control.FindName(glow + "Check");
                foreach (var isOn in new[] { false, true })
                {
                    check.IsChecked = isOn;
                    Pump();
                    Check(isRowEnabled(glow) == isOn && check.IsEnabled, "row of " + glow + " " + isOn);
                    Check(headings.Count == 3 && headings.All(b => b.IsEnabled == (plugin.Settings.SunriseGlow || plugin.Settings.SunsetGlow)), "headings with " + glow + " " + isOn);
                }
            }
            plugin.Settings.ResetColors();
            Tick(control);
            Check((string)sunriseTest.Content == "Test", "no test at first");
            var other = plugin.Settings.Simulations.First(x => x.Simulation == "LMU");
            control.SelectedSimulation = other;
            click(sunriseTest);
            var glowTest = controller.Test as GlowTest;
            Check(ReferenceEquals(control.SelectedSimulation, active) && string.CompareOrdinal(control.HeadTime, "05:00") >= 0 && string.CompareOrdinal(control.HeadTime, "05:40") < 0 && control.StatusText == "Der Sonnenaufgang-Test l\u00E4uft." && !control.IsTesting && control.TestText.StartsWith("--:--"), "sunrise of the active simulation: " + control.HeadTime + " " + control.StatusText);
            Check(glowTest != null && !glowTest.IsSunset && (string)sunriseTest.Content == "Abbrechen" && (string)sunsetTest.Content == "Test", "sunrise test started");
            click(sunrise);
            wheel.Pick(new Point(1000, 125));
            Check(controller.Preview != null && !controller.Preview.Color.Differs(ColorMath.FromHex("#FF0000"), 1e-6) && (string)sunriseTest.Content == "Abbrechen", "chosen color is steady during the test");
            popup.IsOpen = false;
            Pump();
            Check(controller.Preview == null && ReferenceEquals(controller.Test, glowTest) && !glowTest.IsCancelled, "test continues with the new color");
            click(sunsetTest);
            Check((string)sunriseTest.Content == "Test" && (string)sunsetTest.Content == "Abbrechen" && ((GlowTest)controller.Test).IsSunset, "changes to the other glow");
            Find<Button>(control).First(b => b.Name == "ResetColors").BringIntoView();
            Pump();
            Save(control, folder, "2-de-color-test");
            control.ColorLights.First(l => l.Light.Id == "l1").IsSelected = false;
            Pump();
            Check(sunsetTest.IsEnabled && !controller.Test.IsCancelled && !Find<Button>(control).First(b => b.Name == "MenuTest").IsEnabled, "no color light: only the menu glow cannot be tested");
            control.ColorLights.First(l => l.Light.Id == "l1").IsSelected = true;
            Pump();
            click(Find<Button>(control).First(b => b.Name == "MenuTest"));
            Check(control.MenuTestText == "Abbrechen" && controller.Test.IsCancelled && controller.Preview.IsMenu && !controller.Preview.Color.Differs(ColorMath.FromHex(plugin.Settings.MenuGlowColor), 1e-6), "test of the menu glow");
            click(Find<Button>(control).First(b => b.Name == "MenuField"));
            wheel.Pick(new Point(wheel.ActualWidth / 2, wheel.ActualHeight / 2));
            Check(plugin.Settings.MenuGlowColor == "#FFFFFF" && controller.Preview.IsMenu, "color of the menu glow");
            popup.IsOpen = false;
            Pump();
            click(sunsetTest);
            Check(controller.Preview == null && !controller.Test.IsCancelled && control.MenuTestText == "Test", "replaces the test of the menu glow");
            click(sunsetTest);
            Check(controller.Test.IsCancelled && (string)sunsetTest.Content == "Test", "sunset test cancelled");
            click(sunsetTest);
            click((Button)control.FindName("SunsetEndField"));
            plugin.Settings.SunriseGlow = false;
            Pump();
            Check(!controller.Test.IsCancelled && popup.IsOpen, "the other glow does not matter");
            plugin.Settings.SunsetGlow = false;
            Pump();
            Check(controller.Test.IsCancelled && !popup.IsOpen && controller.Preview == null && headings.All(b => !b.IsEnabled), "test and color wheel end with the glow");
            click((Button)control.FindName("MenuTest"));
            plugin.Settings.MenuGlow = false;
            Pump();
            Check(controller.Preview == null && control.MenuTestText == "Test" && !isRowEnabled("Menu"), "test ends with the menu glow");
            Find<Button>(control).First(b => b.Name == "ResetColors").BringIntoView();
            Pump();
            Save(control, folder, "2-de-glow-off");
            plugin.Settings.SunsetGlow = true;
            Pump();
            click(sunsetTest);
            colorCheck.IsChecked = false;
            Check(controller.Test.IsCancelled, "ends with the color control");
            colorCheck.IsChecked = true;
            Find<CheckBox>(control).First(c => c.Name == "SunriseCheck").IsChecked = true;
            plugin.Settings.SunsetGlow = false;
            Pump();
            colorCheck.BringIntoView();
            Pump();
            Save(control, folder, "2-de-color");
            Find<Button>(control).First(b => b.Name == "ResetColors").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(plugin.Settings.SunriseGlowColor == "#FF8C69" && plugin.Settings.NightKelvin == 2000 && plugin.Settings.ColorEnabled, "default colors");
        }

        /// <summary>Pictures of the whole tab in both themes and of the color control in a narrow window.</summary>
        private static void CheckLook()
        {
            var page = Open();
            foreach (var width in new[] { 1000, 700 })
            {
                page.Window.Width = width;
                Pump();
                page.Part<Button>("ResetColors").BringIntoView();
                Pump();
                Save(page.Control, _folder, width == 700 ? "2-en-color-narrow" : "2-en-color");
            }
            page.Window.Width = 1000;
            foreach (var look in new[] { "BaseLight|Blue", "BaseDark|Orange" })
            {
                UseTheme(_app, look.Split('|')[0], look.Split('|')[1]);
                Pump();
                SavePage(page.Control, _folder, "2-en-" + look.Replace('|', '-'));
            }
        }

        /// <summary>Version, links and release notes.</summary>
        private static void CheckAbout()
        {
            var page = Open();
            var control = page.Control;
            var folder = _folder;
            var tabs = page.Part<TabControl>("MainTabs");
            tabs.SelectedIndex = 1;
            Pump();
            Save(control, folder, "1-en");
            tabs.SelectedIndex = 2;
            Pump();
            Check(System.Text.RegularExpressions.Regex.IsMatch(Find<TextBlock>(control).First(t => t.Name == "VersionInfo").Text, @"^\d+\.\d+\.\d+$"), "version: " + control.AboutVersion);
            var links = Find<TextBlock>(control).SelectMany(t => t.Inlines.OfType<System.Windows.Documents.Hyperlink>()).Select(h => h.NavigateUri.ToString()).ToList();
            Check(string.Join(" ", links) == "https://github.com/TheLarsOfUs69 https://github.com/TheLarsOfUs69/SimDaylight https://github.com/TheLarsOfUs69/SimDaylight/blob/main/LICENSE.md", "links: " + string.Join(" ", links));
            Save(control, folder, "3-en");
            var notes = Find<Expander>(control).ToList();
            Check(notes.Count == control.ReleaseNotes.Count && notes.Count >= 7 && control.ReleaseNotes[0].Version == control.AboutVersion, "release notes: " + notes.Count);
            Check(notes[0].IsExpanded && notes.Skip(1).All(n => !n.IsExpanded), "only the installed version is open");
            Check(control.ReleaseNotes.All(n => n.Date.Length == 10 && n.Lines.Count > 0), "every version has a date and notes");
            Check(Find<TextBlock>(control).Count(b => b.Name == "Installed" && b.IsVisible) == 1, "installed version is marked");
            var foldHead = Find<System.Windows.Controls.Primitives.ToggleButton>(notes[2]).First();
            foldHead.IsChecked = true;
            Pump();
            Check(notes[2].IsExpanded && control.ReleaseNotes[2].IsExpanded && Find<TextBlock>(notes[2]).Any(b => b.IsVisible && b.ActualWidth > 200), "a click shows the notes of an older version");
            SavePage(control, folder, "3-en-notes");
            page.Window.Width = 700;
            UseTheme(_app, "BaseLight", "Orange");
            Pump();
            Save(control, folder, "3-en-narrow");
        }

        /// <summary>Mark behind the version and the popups, from the check to the restart, with an imitated GitHub.</summary>
        private static void CheckUpdate(Application app, SimDaylight plugin, SettingsControl control, string folder)
        {
            var target = Path.Combine(folder, "SimHub");
            Directory.CreateDirectory(target);
            var dll = Path.Combine(target, LogicTest.FakeGitHub.PluginFile);
            File.WriteAllText(dll, "old");
            var mark = Find<UpdateMark>(control).First();
            Func<string> look = () => ((System.Windows.Shapes.Ellipse)mark.Template.FindName("Dot", mark)).Fill + " " + (Find<TextBlock>(mark).Any(b => b.IsVisible) ? (string)mark.Content : "-");
            Check(!mark.IsVisible, "no dot before the first check");
            using (var git = new LogicTest.FakeGitHub())
            {
                git.Zip = LogicTest.FakeGitHub.Pack(LogicTest.FakeGitHub.PluginFile, LogicTest.FakeGitHub.Dll("9.1.0.0"), "Languages/User.SimDaylight.resx", "new");
                plugin.Updates = git.Client(control.AboutVersion);
                plugin.Updates.CheckAsync().Wait();
                Tick(control);
                Check(mark.IsVisible && look() == "#FF2EA043 -", "up to date: " + look());
                Save(control, folder, "update-current");
                git.Status = 500;
                plugin.Updates = git.Client(control.AboutVersion);
                plugin.Updates.CheckAsync().Wait();
                Tick(control);
                Check(look() == "#FFD29922 Update-Pr\u00fcfung fehlgeschlagen" && ((string)mark.ToolTip).Contains("500"), "check failed: " + look() + " " + mark.ToolTip);
                Save(control, folder, "update-failed");
                git.Status = 200;
                git.Add("v9.1.0", "### Added\n\n- A new function with a **bold** word and `code`.\n\n### Changed\n\n- " + string.Join(" ", Enumerable.Repeat("A longer text that needs several lines.", 6)));
                git.Add("v9.0.0", string.Join("\n", Enumerable.Range(1, 14).Select(i => "- Change number " + i)));
                Click(mark);
                WaitFor(control, () => plugin.Updates.State == UpdateState.Available);
                Check(look() == "#FFE5534B Update verf\u00fcgbar", "a click checks again: " + look());
                Save(control, folder, "update-available");
                Loc.Activate("en");
                Tick(control);
                Save(control, folder, "update-available-en");

                var restarts = 0;
                var texts = new UpdateTexts();
                Action<Func<bool>, Action<UpdateDialog>[]> run = (restart, steps) =>
                {
                    // Every step gets the next popup once it is ready.
                    var queue = new Queue<Action<UpdateDialog>>(steps);
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
                    var ticks = 0;
                    timer.Tick += delegate
                    {
                        var dialog = app.Windows.OfType<UpdateDialog>().LastOrDefault(d => d.IsVisible);
                        if (++ticks > 1000 && dialog != null) { Check(false, "a popup stays open"); dialog.Close(); return; }
                        if (dialog != null && queue.Count > 0 && dialog.OkButton.IsEnabled) { queue.Dequeue()(dialog); }
                    };
                    timer.Start();
                    UpdateFlow.Run(control, plugin.Updates, texts, target, restart);
                    timer.Stop();
                    Check(queue.Count == 0, "all popups were shown, missing: " + queue.Count);
                };
                Func<bool> ok = () => { restarts++; return true; };
                Action<UpdateDialog> accept = d => Click(d.OkButton), cancel = d => Click(d.CancelButton);

                run(ok, new Action<UpdateDialog>[] { d =>
                {
                    Check(d.Message.Text == "Version 9.1.0 is available. Version " + control.AboutVersion + " is installed." && d.Notes.Items.Count == 2, "popup with all newer versions: " + d.Message.Text);
                    Save((FrameworkElement)d.Content, folder, "update-popup");
                    cancel(d);
                } });
                Check(restarts == 0 && File.ReadAllText(dll) == "old", "Cancel changes nothing");

                var zip = git.Zip;
                git.Zip = new byte[] { 1, 2, 3 };
                run(ok, new Action<UpdateDialog>[] { accept, d =>
                {
                    Check(d.Error.IsVisible && d.Error.Text.Contains("Nothing was changed"), "damaged download: " + d.Error.Text);
                    Save((FrameworkElement)d.Content, folder, "update-popup-error");
                    cancel(d);
                } });
                Check(restarts == 0 && File.ReadAllText(dll) == "old", "failed download changes nothing");
                git.Zip = zip;

                run(ok, new Action<UpdateDialog>[] { accept, d =>
                {
                    Check(d.Heading.Text == "Install Update" && !d.CancelButton.IsVisible && File.ReadAllText(dll) == "old", "message before the installation");
                    Save((FrameworkElement)d.Content, folder, "update-popup-ready");
                    d.Close();
                } });
                Check(restarts == 0 && File.ReadAllText(dll) == "old", "closing the message without OK changes nothing");

                using (File.Open(dll, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    run(ok, new Action<UpdateDialog>[] { accept, accept, d => { Check(d.Error.Text.Contains("previous version"), "installation failed: " + d.Error.Text); accept(d); } });
                }
                Check(restarts == 0 && File.ReadAllText(dll) == "old", "failed installation does not restart");

                run(() => { restarts++; return false; }, new Action<UpdateDialog>[] { accept, accept, d => { Check(d.Message.Text.Contains("restart it yourself"), "restart not possible: " + d.Message.Text); accept(d); } });
                Check(restarts == 1 && new FileInfo(dll).Length > 1000 && File.ReadAllText(dll + ".previous") == "old", "installed");
                run(ok, new Action<UpdateDialog>[0]);
                Check(restarts == 2, "afterwards, a click only restarts");
                UseTheme(app, "BaseLight", "Orange");
                plugin.Updates = git.Client(control.AboutVersion);
                plugin.Updates.CheckAsync().Wait();
                run(ok, new Action<UpdateDialog>[] { d => { Save((FrameworkElement)d.Content, folder, "update-popup-light"); cancel(d); } });
            }
        }

        /// <summary>Export, import and backup; the file dialogs are replaced.</summary>
        private static void CheckTransfer(Application app, SimDaylight plugin, SettingsControl control, string folder)
        {
            string target = null, source = null, proposed = null;
            Transfer.ChooseTarget = (owner, name) => { proposed = name; return target; };
            Transfer.ChooseSource = owner => source;
            Action<string, Action<TransferDialog>[]> run = (button, steps) =>
            {
                var queue = new Queue<Action<TransferDialog>>(steps);
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
                var ticks = 0;
                timer.Tick += delegate
                {
                    var dialog = app.Windows.OfType<TransferDialog>().LastOrDefault(d => d.IsVisible);
                    if (dialog == null) { return; }
                    if (++ticks > 1000 || queue.Count == 0) { Check(false, "a popup stays open: " + dialog.Message.Text + dialog.Error.Text); dialog.Close(); return; }
                    queue.Dequeue()(dialog);
                };
                timer.Start();
                Click((Button)control.FindName(button));
                timer.Stop();
                Check(queue.Count == 0, "all popups were shown, missing: " + queue.Count);
            };
            Action<TransferDialog> ok = d => Click(d.OkButton), cancel = d => Click(d.CancelButton);
            Action<CheckBox, bool> tick = (box, value) => { box.IsChecked = value; box.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); };
            Action<TransferDialog, string> save = (d, name) => { d.UpdateLayout(); Save((FrameworkElement)d.Content, folder, name); };

            var settings = plugin.Settings;
            var sim = control.SelectedSimulation;
            string sunrise = sim.Sunrise, simFile = Path.Combine(folder, "sim.json"), allFile = Path.Combine(folder, "all.json"), backup = Path.Combine(folder, "backup.json");
            int day = settings.DayBrightness, others = settings.Simulations.Count;

            run("ExportButton", new Action<TransferDialog>[] { d =>
            {
                Check(d.Chosen == SettingsParts.Simulation && d.SimulationText.Text.EndsWith(sim.Name) && !d.BackupArea.IsVisible, "only the sim is selected at first");
                save(d, "transfer-export");
                var icons = new StackPanel { Orientation = Orientation.Horizontal, Background = (Brush)app.Resources["WhiteBrush"], LayoutTransform = new ScaleTransform(10, 10) };
                foreach (var key in new[] { "ExportIcon", "ImportIcon" })
                {
                    icons.Children.Add(new System.Windows.Shapes.Path { Data = (Geometry)d.FindResource(key), Width = d.Symbol.Width, Height = d.Symbol.Height, Margin = new Thickness(5), Stroke = d.Symbol.Stroke, StrokeThickness = d.Symbol.StrokeThickness,
                        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round });
                }
                var frame = new Grid { Children = { icons } };
                frame.Measure(new Size(1000, 1000));
                frame.Arrange(new Rect(frame.DesiredSize));
                Save(frame, folder, "transfer-icons");
                tick(d.SimulationBox, false);
                Check(!d.OkButton.IsEnabled, "nothing selected");
                tick(d.SimulationBox, true);
                Click(d.OkButton);
                Check(d.IsVisible && proposed == sim.Name + ".json", "stays open if the file dialog is canceled: " + proposed);
                target = Path.Combine(folder, "missing", "x.json");
                Click(d.OkButton);
                Check(d.IsVisible && d.Error.IsVisible, "error while saving");
                target = simFile;
                ok(d);
            } });
            Check(SettingsFile.Read(File.ReadAllText(simFile)).Parts == SettingsParts.Simulation, "sim exported");
            target = allFile;
            run("ExportButton", new Action<TransferDialog>[] { d => { tick(d.TimingBox, true); tick(d.BrightnessBox, true); tick(d.ColorBox, true); ok(d); } });

            sim.Sunrise = "09:10";
            settings.DayBrightness = 55;
            source = allFile;
            target = null;
            run("ImportButton", new Action<TransferDialog>[] { d =>
            {
                Check(d.Chosen == SettingsParts.Simulation && d.WithBackup && d.Warning.Text.Contains(sim.Name), "warning for the existing sim: " + d.Warning.Text);
                save(d, "transfer-import-sim");
                tick(d.BrightnessBox, true);
                save(d, "transfer-import-all");
                Click(d.OkButton);
                Check(d.IsVisible && sim.Sunrise == "09:10" && settings.DayBrightness == 55 && proposed.StartsWith("Backup " + sim.Name), "without the backup nothing is imported: " + proposed);
                target = Path.Combine(folder, "missing", "x.json");
                Click(d.OkButton);
                Check(d.IsVisible && d.Error.IsVisible && sim.Sunrise == "09:10" && settings.DayBrightness == 55, "failed backup: " + d.Error.Text);
                save(d, "transfer-backup-error");
                target = backup;
                ok(d);
            }, d =>
            {
                Check(sim.Sunrise == sunrise && settings.DayBrightness == day && d.Message.Text.Contains(backup) && !d.CancelButton.IsVisible, "imported: " + d.Message.Text);
                save(d, "transfer-done");
                ok(d);
            } });
            var saved = SettingsFile.Read(File.ReadAllText(backup));
            Check(saved.Parts == (SettingsParts.Global | SettingsParts.Simulation) && saved.Simulation.Sunrise == "09:10", "backup with the previous values");

            source = backup;
            run("ImportButton", new Action<TransferDialog>[] { d => { d.BackupBox.IsChecked = false; ok(d); }, d => { Check(!d.Message.Text.Contains("Backup:"), "without a backup"); ok(d); } });
            Check(sim.Sunrise == "09:10" && settings.DayBrightness == day, "only the sim is restored");
            sim.Sunrise = sunrise;

            // A sim that is not in the list yet
            File.WriteAllText(simFile, File.ReadAllText(simFile).Replace("\"" + sim.Simulation + "\"", "\"FM8\""));
            source = simFile;
            run("ImportButton", new Action<TransferDialog>[] { d => { Check(!d.BackupArea.IsVisible && !d.TimingBox.IsVisible, "nothing to replace, no warning"); ok(d); }, ok });
            Check(settings.Simulations.Count == others + 1 && control.SelectedSimulation.Name == "Forza Motorsport" && control.SelectedSimulation.Sunrise == sunrise, "added and selected");
            plugin.RemoveSimulation(control.SelectedSimulation);
            control.SelectedSimulation = sim;

            run("ImportButton", new Action<TransferDialog>[] { cancel });
            Check(settings.Simulations.Count == others, "canceled");
            File.WriteAllText(simFile, "{ broken");
            run("ImportButton", new Action<TransferDialog>[] { d => { Check(d.Error.IsVisible && !d.Message.IsVisible, "damaged file: " + d.Error.Text); save(d, "transfer-error"); ok(d); } });
            source = null;
            run("ImportButton", new Action<TransferDialog>[0]);
        }

        internal static void Click(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        }

        private static byte[] Pixels(FrameworkElement element)
        {
            var bitmap = new RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(element);
            var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
            bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
            return pixels;
        }

        /// <summary>
        /// The page has an opaque background, so transparent pixels mean that Windows has delivered an empty picture.
        /// It is reported and taken again; a picture without the marker is not repeated.
        /// </summary>
        private static byte[] PagePixels(FrameworkElement control)
        {
            for (var attempt = 1; ; attempt++)
            {
                var pixels = Pixels(control);
                if (pixels[3] == 255) { return pixels; }
                Console.WriteLine("  empty picture, attempt " + attempt);
                if (attempt == 5) { throw new InvalidOperationException("Windows only delivers empty pictures"); }
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Pump();
            }
        }

        /// <summary>The line stands out from its background at any time, above and below the curve.</summary>
        private static void CheckMarker(SimDaylight plugin, SettingsControl control, string folder)
        {
            var marker = Find<DayMarker>(control).First();
            var width = (int)control.ActualWidth;
            // Only the first card is needed.
            Window.GetWindow(control).Height = 560;
            foreach (var theme in new[] { "BaseLight", "BaseDark" })
            foreach (var color in new[] { true, false })
            {
                UseTheme(_app, theme, "Blue");
                plugin.Settings.ColorEnabled = color;
                for (var hour = 0.5; hour < 24; hour++)
                {
                    marker.Time = hour * 60;
                    control.UpdateLayout();
                    Pump();
                    var pixels = PagePixels(control);
                    Func<int, int, double> luminance = (px, py) =>
                    {
                        var i = (py * width + px) * 4;
                        Func<byte, double> linear = b => b / 255.0 <= 0.04045 ? b / 255.0 / 12.92 : Math.Pow((b / 255.0 + 0.055) / 1.055, 2.4);
                        return 0.2126 * linear(pixels[i + 2]) + 0.7152 * linear(pixels[i + 1]) + 0.0722 * linear(pixels[i]);
                    };
                    foreach (var y in new[] { 30.0, marker.ActualHeight - 26 })
                    {
                        var p = marker.TranslatePoint(new Point(marker.Time / 1440 * marker.ActualWidth, y), control);
                        double background = luminance((int)p.X - 8, (int)p.Y), best = 0;
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            var line = luminance((int)p.X + dx, (int)p.Y);
                            best = Math.Max(best, (Math.Max(line, background) + 0.05) / (Math.Min(line, background) + 0.05));
                        }
                        Check(best >= 3, theme + ", color " + color + ", " + hour + " h, height " + y + ": contrast " + best + ", marker at " + marker.Time);
                    }
                    if (color && (hour == 0.5 || hour == 19.5)) { Save((FrameworkElement)marker.Parent, folder, "marker-" + theme + "-" + (int)hour); }
                }
            }
            plugin.Settings.ColorEnabled = true;
            marker.Time = -1;
            Pump();
        }

        /// <summary>The chart only contains the boost while the color control is used.</summary>
        private static void CheckBoost(SimDaylight plugin, SettingsControl control, string folder)
        {
            var chart = Find<DayChart>(control).First();
            Func<bool, bool, byte[]> render = (color, boost) =>
            {
                plugin.Settings.ColorEnabled = color;
                plugin.Settings.SunriseBoostEnabled = boost;
                Pump();
                return Pixels(chart);
            };
            plugin.Settings.SunsetGlow = true;
            var lowest = plugin.Settings.NightBrightness;
            foreach (var night in new[] { 0, 10 })
            {
                plugin.Settings.NightBrightness = night;
                plugin.Settings.NightKelvin = 6500;
                render(true, true);
                Save((FrameworkElement)chart.Parent, folder, "glow-night-" + night);
            }
            plugin.Settings.NightBrightness = lowest;
            plugin.Settings.NightKelvin = 2000;
            plugin.Settings.SunsetGlow = false;
            Check(!render(true, true).SequenceEqual(render(true, false)), "boost is shown with the color control");
            Check(render(false, true).SequenceEqual(render(false, false)), "no boost without the color control");
            render(true, true);

            // Reset and remove only appear while the mouse is over the entry
            var list = Find<ListBox>(control).First(l => l.Name == "SimulationList");
            var tools = Find<StackPanel>(list).Where(p => p.Name == "Tools").ToList();
            Check(tools.Count == 3 && tools.All(p => !p.IsVisible), "tools are hidden at first");
            foreach (var panel in tools) { panel.Visibility = Visibility.Visible; }
            var dots = Find<CheckBox>(list).Where(c => c.GetBindingExpression(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty).ParentBinding.Path.Path == "UseColor").ToList();
            dots[1].IsChecked = false;
            Pump();
            Check(dots.Count == 3 && !plugin.Settings.Simulations[1].UseColor, "color per simulation");
            Save(list, folder, "2-en-list");
            foreach (var panel in tools) { panel.ClearValue(UIElement.VisibilityProperty); }
            Pump();
            Check(tools.All(p => !p.IsVisible), "tools are hidden again");
        }

        private static void AddSimulations(SimDaylight plugin)
        {
            var active = plugin.ActiveSimulation.Simulation;
            foreach (var code in new[] { "AssettoCorsaCompetizione", "IRacing", "Automobilista2", "RRRE", "F12025", "GranTurismo7", "RFactor2", "BeamNgDrive", "PCars2", "EAWRC23" }) { plugin.ActivateSimulation(code); }
            plugin.ActivateSimulation(active);
            Pump();
        }

        /// <summary>List on the left and details with the chart on the right.</summary>
        private static void CheckSimulations(SimDaylight plugin, SettingsControl control, string folder)
        {
            var list = Find<ListBox>(control).First(l => l.Name == "SimulationList");
            var chart = Find<DayChart>(control).First();
            var marker = Find<DayMarker>(control).First();
            var active = plugin.ActiveSimulation;
            Check(list.Items.Count == 3 && ReferenceEquals(list.SelectedItem, active) && ReferenceEquals(chart.Schedule, active), "the active simulation is selected at first");
            AddSimulations(plugin);
            var viewer = Find<ScrollViewer>(list).First();
            FrameworkElement details = (FrameworkElement)control.FindName("Details"), buttons = (FrameworkElement)control.FindName("TransferButtons");
            Check(list.Items.Count == 13 && viewer.ScrollableHeight > 0 && Math.Abs(buttons.TranslatePoint(new Point(0, buttons.ActualHeight), details).Y - details.ActualHeight + 6) < 1 && list.ActualHeight < details.ActualHeight - 40, "list scrolls, its buttons end with the details: " + list.ActualHeight + "/" + details.ActualHeight);

            var controller = plugin.Controller;
            controller.Schedule = active;
            controller.Game = new GameSnapshot { GameActive = true, OnTrack = true, TimeOfDay = 372, Utc = DateTime.UtcNow };
            Tick(control);
            Check(marker.Time == 372 && control.HeadTime == "06:12", "marker at the time of the simulation: " + marker.Time);
            controller.Game = new GameSnapshot { GameActive = true, OnTrack = true, TimeOfDay = 380, Utc = DateTime.UtcNow };
            Tick(control);
            Wait(300);
            Check(marker.Time > 372 && marker.Time < 380, "marker moves smoothly: " + marker.Time);
            WaitFor(control, () => marker.Time == 380);
            Check(marker.Time == 380, "marker has arrived: " + marker.Time);
            var other = plugin.Settings.Simulations.First(s => s.Simulation == "LMU");
            list.SelectedItem = other;
            Pump();
            Check(ReferenceEquals(control.SelectedSimulation, other) && ReferenceEquals(chart.Schedule, other) && marker.Time < 0, "another simulation is shown without the marker");
            Tick(control);
            Check(ReferenceEquals(list.SelectedItem, other), "selection of the user stays");
            list.ScrollIntoView(other);
            Pump();
            SavePage(control, folder, "2-en-many");
            Action click = () =>
            {
                var remove = Find<Button>(list).First(b => ReferenceEquals(b.DataContext, control.SelectedSimulation) && b.ToolTip as string == "Remove entry");
                remove.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Pump();
            };
            click();
            Check(!plugin.Settings.Simulations.Contains(other) && ReferenceEquals(list.SelectedItem, active) && marker.Time == 380, "removed, the active one is selected");
            click();
            Check(plugin.Settings.Simulations.Count == 12 && !ReferenceEquals(plugin.ActiveSimulation, active) && ReferenceEquals(list.SelectedItem, plugin.ActiveSimulation) && plugin.ActiveSimulation.Sunrise == "05:00", "active entry is created again and selected");
            controller.Game = GameSnapshot.None;
            Tick(control);
            Check(marker.Time < 0 && control.HeadTime == "--:--", "no marker without a game");
        }

        /// <summary>List, chart and groups of settings in windows of different widths.</summary>
        private static void CheckWidths(SimDaylight plugin, SettingsControl control, string folder)
        {
            var window = Window.GetWindow(control);
            var list = (ListBox)control.FindName("SimulationList");
            var viewer = Find<ScrollViewer>(list).First();
            var chart = (DayChart)control.FindName("Chart");
            FrameworkElement details = (FrameworkElement)control.FindName("Details"), sunrise = (FrameworkElement)control.FindName("SunriseGroup"), sunset = (FrameworkElement)control.FindName("SunsetGroup");
            var before = window.Width;
            var selected = control.SelectedSimulation;
            control.SelectedSimulation = plugin.Settings.Simulations.Last();
            foreach (var width in new[] { 1500, 1130, 1080, 940, 930, 630, 412, 700 })
            {
                window.Width = width;
                Pump();
                var name = "width " + width + ": ";
                var place = details.TranslatePoint(new Point(), list);
                var stacked = width < 650;
                var buttons = (FrameworkElement)control.FindName("TransferButtons");
                var under = buttons.TranslatePoint(new Point(), list);
                Check(under.X == 0 && under.Y >= list.ActualHeight && (!stacked || under.Y + buttons.ActualHeight + 10 < place.Y), name + "buttons below the list " + under);
                Check(stacked ? place.X == 0 && place.Y > list.ActualHeight : place.X > list.ActualWidth && place.Y == 0, name + "place of the details " + place);
                Check(!stacked || Math.Abs(list.ActualHeight - 230) < 1 && viewer.ScrollableHeight > 0 && Math.Abs(list.ActualWidth - 8 - details.ActualWidth) < 0.1, name + "five entries, whole width " + list.ActualHeight + " " + list.ActualWidth);
                Check(chart.HourStep == (chart.ActualWidth > 430 ? 3 : 6), name + "times below the chart " + chart.HourStep + " " + chart.ActualWidth);
                var item = (FrameworkElement)list.ItemContainerGenerator.ContainerFromItem(control.SelectedSimulation);
                var top = item.TranslatePoint(new Point(), viewer).Y;
                Check(top > -1 && top + item.ActualHeight < viewer.ViewportHeight + 1, name + "selected entry is visible " + top);
                var group = sunset.TranslatePoint(new Point(), sunrise);
                Check(group.X > 0 ? group.Y == 0 : Math.Abs(group.Y - sunrise.ActualHeight - 20) < 0.1, name + "distance of the groups " + group);
                var boxes = Find<StepBox>(details).ToList();
                var left = boxes.Select(b => b.TranslatePoint(new Point(), details).X).ToList();
                Func<int, double> gap = i => left[i + 1] - left[i] - boxes[i].ActualWidth;
                Check(boxes.Count == 8 && boxes.All(b => Math.Abs(b.ActualWidth - 62) < 1), name + "the fields keep their size " + string.Join(" ", boxes.Select(b => b.ActualWidth)));
                // Smallest gaps 10 and 25 with a width of 581, largest ones 30 and 50 from 726 on; from 776 on, sunset starts in the middle.
                var space = details.ActualWidth;
                var growth = Math.Min(1, (space - 581) / 145);
                double fieldGap = space < 581 ? Math.Min(30, (space - 248) / 3) : 10 + 20 * growth, groupGap = 25 + 25 * growth;
                var start = space < 581 ? 0 : Math.Max(248 + 3 * fieldGap + groupGap, space >= 776 ? space / 2 : 0);
                Check((group.X > 0) == (space >= 581), name + "sunset beside or below sunrise " + space);
                Check(left[0] < 0.1 && Math.Abs(left[4] - start) < 1.5, name + "start of the groups " + left[4] + " instead of " + start);
                Check(left[7] + boxes[7].ActualWidth < space + 1, name + "the fields are not cut off " + left[7]);
                Action<string> checkGaps = language => Check(new[] { 0, 1, 2, 4, 5, 6 }.All(i => Math.Abs(gap(i) - fieldGap) < 1.6), name + language + " gaps " + string.Join(" ", new[] { 0, 1, 2, 4, 5, 6 }.Select(gap)) + " instead of " + fieldGap);
                checkGaps("en");
                foreach (var language in new[] { "de", "en" })
                {
                    Loc.Activate(language);
                    Pump();
                    left = boxes.Select(b => b.TranslatePoint(new Point(), details).X).ToList();
                    checkGaps(language);
                    var titles = boxes.Select(b => ((StackPanel)b.Parent).Children.OfType<TextBlock>().First()).ToList();
                    Check(titles.All(h => HasWholeText(h) && h.DesiredSize.Width < 66), name + language + " titles fit above the fields " + string.Join(" ", titles.Select(h => h.Text + " " + h.DesiredSize.Width)));
                    // Area of the chart, below the 26 for the names of the glow
                    var chartTop = chart.TranslatePoint(new Point(0, 26), list).Y;
                    Check(stacked ? Math.Abs(chart.ActualHeight - 213) < 0.6 && Math.Abs(chartTop - place.Y - 26) < 0.6 : Math.Abs(chart.ActualHeight - 239) < 0.6 && Math.Abs(chartTop) < 0.6, name + language + " top of the chart " + chartTop + " height " + chart.ActualHeight);
                    var card = Find<Card>(control).First(c => (c.Header as string) == Loc.T("UI_Section_Simulations"));
                    var heading = (HintText)card.Template.FindName("Heading", card);
                    var info = heading.Symbol;
                    Check(!heading.Caption.IsShortened && (stacked || info.TranslatePoint(new Point(info.ActualWidth, 0), chart).X < -5), name + language + " heading ends before the chart");
                    if (language == "de" && width == 940) { SavePage(control, folder, "2-width-940-de"); }
                    if (language == "de" && width == 630) { SavePage(control, folder, "2-width-630-de"); }
                }
                SavePage(control, folder, "2-width-" + width);
            }
            window.Width = 630;
            var removed = plugin.Settings.Simulations.Skip(2).ToList();
            foreach (var s in removed) { plugin.Settings.Simulations.Remove(s); }
            Pump();
            Check(Math.Abs(list.ActualHeight - 92) < 1 && viewer.ScrollableHeight == 0, "two entries need no more space: " + list.ActualHeight);
            SavePage(control, folder, "2-width-630-two");
            foreach (var s in removed) { plugin.Settings.Simulations.Add(s); }
            window.Width = before;
            control.SelectedSimulation = selected;
            Pump();
        }

        /// <summary>
        /// The background must not shine through between a color field and its connection. In SimHub, the page is not exactly on the pixels: both only cover a part of the pixel at their edge then.
        /// </summary>
        private static void CheckEdges(SettingsControl control, string folder)
        {
            var s = control.Settings;
            var window = Window.GetWindow(control);
            s.NightGlowGradient = true;
            s.NightBrightness = 10;
            // Only the colors are needed.
            window.Height = 480;
            // The page itself rounds its place, therefore the part around it is moved.
            var around = new Border { Child = null };
            var root = new Grid { Children = { around } };
            window.Content = null;
            around.Child = new Grid { Children = { control } };
            window.Content = root;
            var joints = new[] { new[] { "SunriseStart", "Sunrise", "SunriseEnd" }, new[] { "SunsetStart", "Sunset", "SunsetEnd" }, new[] { "NightStart", "Night", "NightMiddle" }, new[] { "NightMiddle", "Night2", "NightEnd" } };
            foreach (var pale in new[] { false, true })
            {
                s.SunriseGlow = s.SunsetGlow = s.NightGlow = !pale;
                foreach (var shift in new[] { 0, 0.37, 0.5 })
                {
                    around.Margin = new Thickness(shift, 0, 0, 0);
                    Pump();
                    ((FrameworkElement)control.FindName("GlowGrid")).BringIntoView();
                    Pump();
                    var left = ((FrameworkElement)control.FindName("GlowGrid")).TranslatePoint(new Point(), control).X;
                    Check(Math.Abs(left - Math.Round(left)) < 0.01, "the page itself is on whole pixels: " + left + " of " + control.ActualWidth);
                    foreach (var scale in new[] { 1, 1.25, 2 })
                    {
                        var bitmap = new RenderTargetBitmap((int)(root.ActualWidth * scale), (int)(root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                        bitmap.Render(root);
                        var worst = 0.0;
                        var where = "";
                        foreach (var j in joints)
                        {
                            var connection = (FrameworkElement)control.FindName(j[1].TrimEnd((char)50) + "Connection" + (j[1].EndsWith("2") ? "2" : ""));
                            foreach (var atStart in new[] { true, false })
                            {
                                var field = (FrameworkElement)control.FindName(j[atStart ? 0 : 2] + "Field");
                                var edge = field.TranslatePoint(new Point(atStart ? field.ActualWidth : 0, field.ActualHeight / 2), root);
                                var pixels = new byte[4 * 11];
                                bitmap.CopyPixels(new Int32Rect((int)(edge.X * scale) - 5, (int)(edge.Y * scale), 11, 1), pixels, pixels.Length, 0);
                                for (var x = 2; x < 9; x++)
                                for (var c = 0; c < 3; c++)
                                {
                                    // Compared with the colors two pixels beside it
                                    double before = pixels[4 * (x - 2) + c], after = pixels[4 * (x + 2) + c], here = pixels[4 * x + c];
                                    var off = Math.Max(Math.Min(before, after) - here, here - Math.Max(before, after));
                                    if (off > worst) { worst = off; where = j[1] + (atStart ? " start" : " end"); }
                                }
                            }
                        }
                        Check(worst < 4, "edge visible at " + scale * 100 + " %, moved by " + shift + (pale ? ", pale" : "") + ": " + worst + " " + where);
                        if (shift == 0.37 && (scale == 1 || scale == 2))
                        {
                            var encoder = new PngBitmapEncoder();
                            encoder.Frames.Add(BitmapFrame.Create(bitmap));
                            using (var file = File.Create(Path.Combine(folder, "edges-" + scale * 100 + (pale ? "-pale" : "") + ".png"))) { encoder.Save(file); }
                        }
                    }
                }
            }
        }

        /// <summary>A color is copied to another field by dragging it; "Lights off" only within the night.</summary>
        private static void CheckColorDrag(SettingsControl control, string folder)
        {
            var s = control.Settings;
            Func<string, Button> field = n => (Button)control.FindName(n + "Field");
            Func<string, Point> at = n => field(n).TranslatePoint(new Point(field(n).ActualWidth / 2, field(n).ActualHeight / 2), control);
            var names = new[] { "SunriseStart", "SunriseEnd", "SunsetStart", "SunsetEnd", "NightStart", "NightMiddle", "NightEnd", "Menu" };
            Func<ColorDrag, string> with = state => string.Join(",", names.Where(n => DarkField.GetDrag(field(n)) == state));
            Func<int> circles = () => Find<ColorCircle>(Window.GetWindow(control)).Count();
            Func<string> colors = () => string.Join(" ", s.SunriseGlowStartColor, s.SunriseGlowColor, s.SunsetGlowStartColor, s.SunsetGlowColor, s.NightGlowStartColor + s.NightGlowStartOff, s.NightGlowMiddleColor + s.NightGlowMiddleOff,
                s.NightGlowEndColor + s.NightGlowEndOff, s.MenuGlowColor);
            Action<string> checkClean = name => Check(circles() == 0 && with(ColorDrag.Source) + with(ColorDrag.Target) + with(ColorDrag.Blocked) == "" && DarkField.GetDrag((DependencyObject)control.FindName("SunsetConnection")) == ColorDrag.None
                && ((FrameworkElement)control.FindName("GlowGrid")).Cursor == null, name + ": nothing left of the dragging");
            bool sunrise = s.SunriseGlow, sunset = s.SunsetGlow, menu = s.MenuGlow;
            s.SunriseGlow = s.SunsetGlow = s.MenuGlow = true;
            s.SunriseGlowColor = "#FF8040";
            ((FrameworkElement)control.FindName("GlowGrid")).BringIntoView();
            Pump();

            // Over other fields to the target, which alone gets the color
            var before = colors();
            control.BeginColorDrag(field("SunriseEnd"));
            control.MoveColorDrag(at("SunsetEnd"));
            Pump();
            Check(circles() == 1 && with(ColorDrag.Source) == "SunriseEnd" && with(ColorDrag.Target) == "SunsetEnd" && with(ColorDrag.Blocked) == "", "color above a field: " + with(ColorDrag.Target) + " " + circles());
            Save((FrameworkElement)VisualTreeHelper.GetChild(Window.GetWindow(control), 0), folder, "2-drag-color");
            control.MoveColorDrag(at("Menu"));
            Check(with(ColorDrag.Target) == "Menu" && colors() == before, "nothing is copied on the way");
            control.DropColor(at("Menu"));
            Pump();
            Check(colors() == before.Substring(0, before.LastIndexOf(" ") + 1) + "#FF8040" && with(ColorDrag.Dropped) == "Menu", "copied to the menu glow: " + colors());
            checkClean("copied");
            Check(((UIElement)field("Menu").Template.FindName("Light", field("Menu"))).Opacity == 0, "real color after dropping");
            field("Menu").RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseLeaveEvent });
            Check(with(ColorDrag.Dropped) == "", "normal again after the mouse has left the field");

            // Beside a field, on itself, cancelled
            before = colors();
            foreach (var p in new[] { new Point(-50, -50), at("SunsetStart"), new Point(3, 3) })
            {
                control.BeginColorDrag(field("SunsetStart"));
                control.MoveColorDrag(p);
                control.DropColor(p);
                Check(colors() == before, "nothing copied at " + p);
                checkClean("dropped at " + p);
            }
            control.BeginColorDrag(field("SunsetStart"));
            control.MoveColorDrag(at("Menu"));
            control.EndColorDrag();
            control.DropColor(at("Menu"));
            Check(colors() == before, "cancelled");
            checkClean("cancelled");

            // Darkness: only for the other colors of the night
            s.NightGlowEndOff = true;
            Pump();
            before = colors();
            control.BeginColorDrag(field("NightEnd"));
            control.MoveColorDrag(at("SunsetStart"));
            Pump();
            Check(with(ColorDrag.Blocked) == "SunriseStart,SunriseEnd,SunsetStart,SunsetEnd,Menu" && with(ColorDrag.Target) == "" && ((FrameworkElement)control.FindName("GlowGrid")).Cursor == Cursors.No
                && ((UIElement)control.FindName("SunsetConnection")).Opacity == 0.25, "fields without darkness are pale: " + with(ColorDrag.Blocked));
            Save((FrameworkElement)VisualTreeHelper.GetChild(Window.GetWindow(control), 0), folder, "2-drag-dark");
            control.DropColor(at("SunsetStart"));
            Pump();
            Check(colors() == before, "darkness not copied to the sunset");
            checkClean("darkness refused");
            control.BeginColorDrag(field("NightEnd"));
            control.MoveColorDrag(at("NightMiddle"));
            Check(with(ColorDrag.Target) == "NightMiddle", "darkness above a color of the night");
            control.DropColor(at("NightMiddle"));
            Check(s.NightGlowMiddleOff && s.NightGlowEndOff && s.NightGlowMiddleColor == "#00FF00" == before.Contains("#00FF00"), "darkness copied, the color is kept");
            control.BeginColorDrag(field("SunriseEnd"));
            control.DropColor(at("NightMiddle"));
            Check(!s.NightGlowMiddleOff && s.NightGlowMiddleColor == "#FF8040" && s.NightGlowEndOff, "a color ends the darkness");

            // A glow that is switched off does not take part.
            s.MenuGlow = false;
            Pump();
            before = colors();
            control.BeginColorDrag(field("SunriseStart"));
            control.MoveColorDrag(at("Menu"));
            Check(with(ColorDrag.Target) == "", "disabled field");
            control.DropColor(at("Menu"));
            Check(colors() == before, "nothing copied to a disabled field");
            checkClean("disabled field");

            s.ResetColors();
            s.SunriseGlow = sunrise; s.SunsetGlow = sunset; s.MenuGlow = menu; s.NightGlow = true;
            Pump();
        }

        /// <summary>Row of the night: one or three colors, two lines on the bar, times, darkness and the text instead of the white tone.</summary>
        private static void CheckNight(SettingsControl control, SimDaylight plugin, LightController controller, string folder)
        {
            var s = plugin.Settings;
            Func<string, FrameworkElement> part = n => (FrameworkElement)control.FindName(n);
            Func<string, Rect> area = n => new Rect(part(n).TranslatePoint(new Point(), control), new Size(part(n).ActualWidth, part(n).ActualHeight));
            Action<Button> click = b => { Click(b); Pump(); };
            s.SunriseGlow = s.SunsetGlow = s.MenuGlow = true;
            var night = s.NightBrightness;
            var sim = control.SelectedSimulation;
            var texts = new[] { sim.Sunrise, sim.Sunset, sim.SunriseGlowStart, sim.SunriseGlowEnd, sim.SunsetGlowStart, sim.SunsetGlowEnd };
            s.NightBrightness = 0;
            s.NightGlow = true;
            Pump();
            Check(!part("NightCheck").IsEnabled && !part("NightStartField").IsEnabled && !part("NightBias").IsEnabled && !part("NightTest").IsEnabled && !part("NightSteps").IsEnabled && !part("NightActive").IsVisible, "no night glow at 0 %");
            s.NightBrightness = 10;
            Pump();
            Check(part("NightCheck").IsEnabled && part("NightTest").IsEnabled && part("NightBias").IsEnabled && part("NightActive").IsVisible && !control.HasNightWhite && !part("NightField").IsVisible, "night glow with three colors");
            sim.UseColor = false;
            Pump();
            Check(!part("NightActive").IsVisible && control.HasNightWhite, "white of the night for a sim without color");
            sim.UseColor = true;

            sim.Sunrise = "05:00"; sim.SunriseGlowStart = "03:30"; sim.SunriseGlowEnd = "06:15"; sim.Sunset = "19:30"; sim.SunsetGlowStart = "18:30"; sim.SunsetGlowEnd = "20:45";
            Pump();
            Func<string, string> text = n => ((TextBlock)part(n)).Text;
            Check(text("NightBiasValue") == "22:59 | 01:16" && text("SunriseBiasValue") == "50 % | 04:52" && text("SunsetBiasValue") == "50 % | 19:38", "times of the changes: " + text("NightBiasValue") + ", " + text("SunriseBiasValue") + ", " + text("SunsetBiasValue"));
            sim.SunsetGlowEnd = "21:45";
            Pump();
            Check(text("NightBiasValue") == "23:39 | 01:36" && text("SunsetBiasValue") == "50 % | 20:08", "times follow the sim: " + text("NightBiasValue"));
            sim.SunsetGlowEnd = "20:45";

            // A bias without an effect is plain gray and gets its colors and lines back at once
            foreach (var theme in new[] { "BaseLight", "BaseDark" })
            {
                UseTheme(_app, theme, "Blue");
                foreach (var glow in new[] { "Sunrise", "Sunset", "Night" }) { CheckBar(part(glow + "Bias"), true, theme + " " + glow); }
                s.SunriseGlow = s.SunsetGlow = s.NightGlow = false;
                foreach (var glow in new[] { "Sunrise", "Sunset", "Night" }) { CheckBar(part(glow + "Bias"), false, theme + " " + glow + " off"); }
                part("NightBias").BringIntoView();
                Pump();
                Save(control, folder, "2-bias-off-" + theme);
                s.SunriseGlow = s.SunsetGlow = s.NightGlow = true;
                s.NightGlowGradient = false;
                CheckBar(part("NightBias"), false, theme + " one color");
                s.NightGlowGradient = true;
                CheckBar(part("NightBias"), true, theme + " three colors");
                s.NightBrightness = 0;
                CheckBar(part("NightBias"), false, theme + " night at 0 %");
                s.NightBrightness = 10;
                foreach (var glow in new[] { "Sunrise", "Sunset", "Night" }) { CheckBar(part(glow + "Bias"), true, theme + " " + glow + " on again"); }
            }

            // Three equal fields: together exactly as wide as the two of the sunset, the test and the choice below those of the sunset
            Rect start = area("NightStartField"), middle = area("NightMiddleField"), end = area("NightEndField"), above = area("SunsetStartField"), above2 = area("SunsetEndField");
            Check(Math.Abs(start.Left - above.Left) < 0.6 && Math.Abs(end.Right - above2.Right) < 0.6 && start.Height == above.Height, "fields below the ones of the sunset " + start + " " + end);
            Check(start.Width == 26 && middle.Width == 26 && end.Width == 26 && Math.Abs(middle.Left - start.Right - end.Left + middle.Right) < 0.6, "equal fields " + start + " " + middle + " " + end);
            Action<string> checkRest = name =>
            {
                Rect nightTest = area("NightTest"), sunsetTest = area("SunsetTest"), steps = area("NightSteps");
                Check(Math.Abs(nightTest.Left - sunsetTest.Left) < 0.6 && Math.Abs(nightTest.Width - sunsetTest.Width) < 0.6, name + ": test below the one of the sunset " + nightTest);
                Check(Math.Abs(steps.Left - area("SunsetBoostCheck").Left) < 0.6 && Math.Abs(steps.Right - area("SunsetBoostBox").Right) < 0.6, name + ": choice as wide as the boost " + steps);
            };
            checkRest("three colors");
            // The choice looks the same with every color: one or three fields, the other side is faded
            Action<int> checkChoice = chosen =>
            {
                var steps = Find<ListBoxItem>(part("NightSteps")).ToList();
                for (var i = 0; i < 2; i++)
                {
                    var fields = Find<Control>(steps[i]).Where(c => c.GetType() == typeof(Control)).ToList();
                    var item = new Rect(new Point(), steps[i].RenderSize);
                    var colors = string.Join(" ", fields.Select(c => c.Background.ToString()));
                    Check(colors == (i == 0 ? "#FF1C2F9E" : "#FF2828FF #FFD028FF #FFFF5028") && fields.All(c => item.Contains(new Rect(c.TranslatePoint(new Point(), steps[i]), c.RenderSize))), "fields of the choice " + colors);
                    Check(((UIElement)steps[i].Template.FindName("Fields", steps[i])).Opacity == (i == chosen ? 1 : 0.5) && fields.All(c => ((UIElement)c.Template.FindName("Edge", c)).Opacity == (i == chosen ? 1 : 0.19)), "only the chosen side is bright " + i);
                }
            };
            checkChoice(1);

            // Name of the night above both parts, but only where there is enough space
            var chart = Find<DayChart>(control).First();
            Action<int, string> checkNames = (count, name) =>
            {
                Pump();
                var names = chart.Names.ToList();
                Check(chart.NightNames == count && Enumerable.Range(0, names.Count).All(i => names.Skip(i + 1).All(n => !n.IntersectsWith(names[i]))), name + ": names of the night " + chart.NightNames + " " + string.Join(" | ", names));
            };
            checkNames(2, "both sides");
            sim.Sunrise = "02:00"; sim.SunriseGlowStart = "00:30";
            checkNames(1, "short part after midnight");
            sim.Sunrise = "05:00"; sim.SunriseGlowEnd = "06:15"; sim.SunriseGlowStart = "03:30";
            checkNames(2, "both sides again");

            // Each line moves on its own and stops before the other one
            var bias = (NightBiasSlider)part("NightBias");
            Action<bool, double> drag = (second, dx) =>
            {
                var line = second ? bias.SecondLine : bias.FirstLine;
                line.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(dx, 0));
                Pump();
            };
            Action<string> checkLines = name =>
            {
                foreach (var second in new[] { false, true })
                {
                    var line = second ? bias.SecondLine : bias.FirstLine;
                    var x = line.TranslatePoint(new Point(line.ActualWidth / 2, 0), bias).X;
                    Check(Math.Abs(x - bias.ActualWidth * (second ? s.NightGlowBiasEnd : s.NightGlowBiasStart) / 100) < 1, name + ": line at its value " + x);
                }
            };
            checkLines("default");
            drag(false, -bias.ActualWidth * 0.08);
            Check(s.NightGlowBiasStart == 25 && s.NightGlowBiasEnd == 67, "only the first line: " + s.NightGlowBiasStart + " " + s.NightGlowBiasEnd);
            drag(false, bias.ActualWidth);
            Check(s.NightGlowBiasStart == 57 && s.NightGlowBiasEnd == 67, "blocked by the second line: " + s.NightGlowBiasStart + " " + s.NightGlowBiasEnd);
            checkLines("blocked");
            drag(true, -bias.ActualWidth);
            Check(s.NightGlowBiasStart == 57 && s.NightGlowBiasEnd == 67, "blocked by the first line");
            drag(true, bias.ActualWidth);
            drag(false, -bias.ActualWidth);
            Check(s.NightGlowBiasStart == 10 && s.NightGlowBiasEnd == 90, "stop at the edges");
            s.NightGlowBiasStart = 33; s.NightGlowBiasEnd = 67;
            Pump();
            checkLines("follows the setting");

            // Darkness instead of a color
            var popup = (System.Windows.Controls.Primitives.Popup)part("ColorPopup");
            var dark = (CheckBox)part("DarkCheck");
            var wheel = (ColorWheel)part("Wheel");
            Action toggle = () => { dark.IsChecked = dark.IsChecked != true; dark.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(); };
            click((Button)part("NightMiddleField"));
            Check(popup.IsOpen && dark.IsVisible && dark.IsChecked == false && wheel.HasMarker && controller.Preview != null, "color wheel with the switch for darkness");
            toggle();
            Check(s.NightGlowMiddleOff && !wheel.HasMarker && controller.Preview == null && DarkField.GetIsDark(part("NightMiddleField")) && !DarkField.GetIsDark(part("NightStartField")), "lights off in the middle");
            Save((FrameworkElement)popup.Child, folder, "2-night-dark");
            wheel.Pick(new Point(1000, 125));
            Check(!s.NightGlowMiddleOff && s.NightGlowMiddleColor == "#FF0000" && dark.IsChecked == false && wheel.HasMarker, "a chosen color ends the darkness");
            toggle();
            popup.IsOpen = false;
            click((Button)part("NightStartField"));
            Check(dark.IsChecked == false && wheel.HasMarker, "each color on its own");
            wheel.Pick(new Point(1000, 125));
            Check(s.NightGlowStartColor == "#FF0000" && s.NightGlowMiddleOff && s.NightGlowEndColor == "#2828FF", "independent colors");
            popup.IsOpen = false;
            Pump();
            SavePage(control, folder, "2-night-three");

            // One color looks like the menu glow
            ((ListBox)part("NightSteps")).SelectedIndex = 0;
            Pump();
            Rect field = area("NightField"), menu = area("MenuField"), test = area("NightTest"), menuTest = area("MenuTest");
            Check(!s.NightGlowGradient && part("NightField").IsVisible && !part("NightStartField").IsVisible && !part("NightEndField").IsVisible && !part("NightConnection").IsVisible, "one field");
            Check(Math.Abs(field.Left - menu.Left) < 0.6 && Math.Abs(field.Width - menu.Width) < 0.6 && field.Height == menu.Height && Math.Abs(test.Left - menuTest.Left) < 0.6 && Math.Abs(test.Width - menuTest.Width) < 0.6, "like the menu glow " + field + " " + test);
            checkRest("one color");
            checkChoice(0);
            Check(!part("NightBias").IsEnabled && text("NightBiasValue") == "" && part("NightSteps").IsEnabled, "bias without effect");
            click((Button)part("NightField"));
            Check(!dark.IsVisible && controller.Preview != null, "no darkness with one color");
            popup.IsOpen = false;
            Pump();
            Save(control, folder, "2-night-one");
            Check(s.NightGlowMiddleOff, "the darkness is kept for three colors");
            ((ListBox)part("NightSteps")).SelectedIndex = 1;
            Pump();

            // Test
            click((Button)part("NightTest"));
            Check(controller.Test is NightTest && control.NightTestText == Loc.T("UI_Test_Cancel") && control.StatusText == Loc.T("Status_TestNight") && !control.IsTesting, "test of the night: " + control.StatusText);
            click((Button)part("SunsetTest"));
            Check(controller.Test is GlowTest && control.NightTestText == Loc.T("UI_Color_Test"), "replaced by the sunset");
            click((Button)part("NightTest"));
            s.NightBrightness = 0;
            Pump();
            Check(controller.Test.IsCancelled, "test ends without a night");
            s.NightBrightness = night;
            s.NightGlow = false;
            s.ResetColors();
            sim.Sunrise = texts[0]; sim.Sunset = texts[1]; sim.SunriseGlowStart = texts[2]; sim.SunriseGlowEnd = texts[3]; sim.SunsetGlowStart = texts[4]; sim.SunsetGlowEnd = texts[5];
            Pump();
            Check(control.HasNightWhite && !part("NightTest").IsEnabled && !part("NightSteps").IsEnabled, "row without the night glow");
            // Disabled choices must also look disabled.
            Func<FrameworkElement, double> look = e => { var o = 1.0; for (DependencyObject d = e; d != null && !ReferenceEquals(d, control); d = VisualTreeHelper.GetParent(d)) { o *= ((UIElement)d).Opacity; } return o; };
            Check(Find<ListBox>(control).Where(b => b.IsVisible && b.Name != "SimulationList").All(b => look(b) < 0.5 == !b.IsEnabled) && look(part("NightSteps")) < 0.5, "disabled choices are pale");
            Save(control, folder, "2-night-off");
        }

        /// <summary>Status, heading and glow colors in all widths down to the smallest one used by the user: nothing covers anything else.</summary>
        private static void CheckNarrow(SettingsControl control, string folder)
        {
            const int smallest = 412;
            var window = Window.GetWindow(control);
            var before = window.Width;
            Func<string, FrameworkElement> part = n => (FrameworkElement)control.FindName(n);
            Func<FrameworkElement, Rect> area = e => new Rect(e.TranslatePoint(new Point(), control), new Size(e.ActualWidth, e.ActualHeight));
            var tabs = (TabControl)part("MainTabs");
            foreach (var language in new[] { "de", "en" })
            {
                Loc.Activate(language);
                var rows = new List<bool>();
                // 620 and 565: just before and after the second row of the status; 470: some of the glow colors are smaller
                foreach (var width in new[] { 1000, 620, 565, 470, smallest })
                {
                    window.Width = width;
                    Pump();
                    var name = language + " " + width + ": ";
                    var right = control.ActualWidth - 34;
                    // Status
                    var columns = ((Panel)part("HeadStatus")).Children.Cast<FrameworkElement>().ToList();
                    var places = columns.Select(area).ToList();
                    var twoRows = places[2].Top > places[0].Top + 5;
                    rows.Add(twoRows);
                    var texts = columns.Select(c => Find<TextBlock>(c).Max(b => area(b).Left + Math.Min(b.ActualWidth, Wide(b)))).ToList();
                    foreach (var i in twoRows ? new[] { 0, 2, 3 } : new[] { 0, 1, 2, 3 })
                    {
                        Check(places[i + 1].Left - texts[i] > 9.4, name + "distance in the status after column " + i + ": " + (places[i + 1].Left - texts[i]));
                    }
                    Check(Math.Abs(texts[4] - right) < 1.5 && texts[1] < right + 1, name + "status ends at the right edge " + texts[4] + " " + right);
                    Check(!twoRows || places[2].Left == places[0].Left && places[2].Top > places[0].Bottom + 5, name + "second row of the status " + places[2]);
                    // The longest state of the connection
                    var bridge = (TextBlock)part("HeadBridgeText");
                    bridge.SetCurrentValue(TextBlock.TextProperty, Loc.F("Head_Problem", "system", Loc.T("Head_Both")));
                    control.UpdateLayout();
                    Check(bridge.Text.Length > 15 && HasWholeText(bridge), name + "state of the bridge is not cut off: " + bridge.Text + " " + bridge.ActualWidth);
                    bridge.GetBindingExpression(TextBlock.TextProperty).UpdateTarget();
                    control.UpdateLayout();
                    // Heading of the color control
                    var check = (CheckBox)part("ColorCheck");
                    var card = Find<Card>(control).First(c => (c.Header as string) == Loc.T("UI_Section_Color"));
                    var heading = (HintText)card.Template.FindName("Heading", card);
                    var info = heading.Symbol;
                    var switchArea = area(check);
                    Check(switchArea.Left - area(info).Right > 9.4 && HasWholeText(heading.Caption), name + "distance before the switch " + (switchArea.Left - area(info).Right));
                    var states = Find<TextBlock>(check).ToList();
                    Check(states.Count == 2 && states.All(HasWholeText) && states.Single(b => b.IsVisible).Text == Loc.T(check.IsChecked == true ? "UI_Enabled" : "UI_Disabled") && (string)check.ToolTip == Loc.T("UI_Color_Enabled"), name + "text and tooltip of the switch");
                    Check(Math.Abs(switchArea.Right - area(card).Right + 18) < 1.5, name + "switch at the right edge " + switchArea.Right);
                    // Headings of all sections, their info symbols are always visible
                    foreach (var c in Find<Card>(control).Where(c => c.IsVisible))
                    {
                        var whole = (HintText)c.Template.FindName("Heading", c);
                        ShortText title = whole.Caption;
                        FrameworkElement symbol = whole.Symbol;
                        Check(title.IsShortened == !HasWholeText(title) && (string)whole.ToolTip == (!title.IsShortened ? c.Info : c.Info == null ? title.Text : title.Text + "\n" + c.Info), name + "tooltip of the heading " + title.Text);
                        Check((symbol.IsVisible ? area(symbol) : area(title)).Right < area(c).Right - 17 && title.ActualWidth > 60, name + "end of the heading " + title.Text);
                    }
                    // Lights
                    var reset = area(part("ResetColors"));
                    var names2 = Find<CheckBox>(card).Where(c => c.Content is LightItem).SelectMany(c => Find<TextBlock>(c)).Where(b => b.IsVisible && b.Text.Length > 1).ToList();
                    Check(names2.Count == control.ColorLights.Count && names2.Count > 1 && names2.All(b => HasWholeText(b) && !area(b).IntersectsWith(reset) && area(b).Right < area(card).Right - 17), name + "names of the lights are not covered " + reset);
                    // Steps of the smoothing
                    var steps = (ListBox)part("SmoothingSteps");
                    var brightness = Find<Card>(control).First(c => (c.Header as string) == Loc.T("UI_Section_Brightness"));
                    var caption2 = area(Find<TextBlock>(brightness).First(b => b.Text == Loc.T("UI_Smoothing")));
                    var sliders = Find<Slider>(brightness).Select(area).ToList();
                    var middle = area(steps).Top + area(steps).Height / 2;
                    Check(width == smallest ? area(steps).Top > caption2.Bottom : Math.Abs(area(steps).Left - sliders[0].Left) < 0.6 && Math.Abs(middle - sliders[3].Top - sliders[3].Height / 2 - 30) < 0.6, name + "steps in line with the sliders " + area(steps) + " " + sliders[3]);
                    Check(Find<TextBlock>(steps).Where(b => b.IsVisible).All(HasWholeText) && area(steps).Right < area(brightness).Right - 17 && !area(steps).IntersectsWith(caption2), name + "steps of the smoothing " + area(steps) + " " + caption2);
                    // Main switch
                    Check(HasWholeText((TextBlock)part("EnabledState")) && Math.Abs(area(part("EnabledCheck")).Right - right) < 1.5, name + "main switch " + area(part("EnabledCheck")).Right);
                    // Glow
                    foreach (var row in new[] { "Sunrise Morgen", "Sunset Abend", "Menu Menü" })
                    {
                        var names = row.Split(' ');
                        var text = Find<ShortText>(part(names[0] + "Check")).First();
                        var first = area(part(names[0] == "Menu" ? "MenuField" : names[0] + "StartField"));
                        var last = area(part(names[0] == "Menu" ? "MenuField" : names[0] + "EndField"));
                        var test = area(part(names[0] + "Test"));
                        var needed = new TextBlock { Text = (language == "de" ? names[1] : names[0]) + "\u2026", FontFamily = text.FontFamily, FontSize = text.FontSize };
                        TextOptions.SetTextFormattingMode(needed, TextFormattingMode.Display);
                        needed.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        Check(HasWholeText(text) || width < 560 && text.ActualWidth >= needed.DesiredSize.Width, name + "readable name " + needed.Text + " " + text.ActualWidth + " of " + needed.DesiredSize.Width);
                        Check(first.Left - area(text).Right > 5.4, name + "distance after the name " + names[0] + " " + (first.Left - area(text).Right));
                        Check(test.Left - last.Right > 5.4 && test.Width > 39, name + "test button " + names[0] + " " + test);
                        var caption = Find<TextOrSymbol>(part(names[0] + "Test")).First();
                        Check(!caption.ShowsSymbol, name + "caption of the test");
                        if (names[0] == "Menu") { continue; }
                        Check(first.Width >= 20 && Math.Abs(first.Width - last.Width) < 0.9 && last.Left - first.Right > 4.4, name + "color fields " + first.Width + " " + (last.Left - first.Right) + " " + last.Width);
                        var switchBoost = area(part(names[0] + "BoostCheck"));
                        TextBlock biasLabel = ((HintText)part(names[0] + "BiasLabel")).Caption, biasValue = (TextBlock)part(names[0] + "BiasValue");
                        Check((Math.Abs(area(biasLabel).Left - area(text).Left) < 0.6 || width <= 470 && area(biasLabel).Left < area(text).Left && area(biasLabel).Left > area(card).Left + 17) && HasWholeText(biasLabel) && area(part(names[0] + "Bias")).Left - area(((HintText)part(names[0] + "BiasLabel")).Symbol).Right > 5.4, name + "bias below the name " + area(biasLabel) + " " + area(text));
                        var biasBar = area(part(names[0] + "Bias"));
                        Check(Math.Abs(biasBar.Right - test.Right) < 0.9 && Math.Abs(area(biasValue).Right - area(part(names[0] + "BoostBox")).Right) < 0.9, name + "value ends with the boost " + area(biasValue));
                        var box = area(part(names[0] + "BoostBox"));
                        Check(switchBoost.Left - test.Right > 7.4 && box.Left - switchBoost.Right > 5.4 && box.Right < area(card).Right - 17, name + "boost " + switchBoost + " " + box);
                    }
                    // Night: everything beside each other up to the right edge of the boost, with one and with three colors
                    var edge = area(part("SunsetBoostBox")).Right;
                    foreach (var three in new[] { false, true })
                    {
                        ((SettingsControl)control).Settings.NightGlowGradient = three;
                        Pump();
                        var row = (three ? new[] { "NightCheck", "NightStartField", "NightMiddleField", "NightEndField", "NightTest", "NightSteps" } : new[] { "NightCheck", "NightField", "NightTest", "NightSteps" }).Select(n => area(part(n))).ToList();
                        Check(Enumerable.Range(1, row.Count - 1).All(i => row[i].Left - row[i - 1].Right > (row[i].Width < 27 ? 5.4 : 4.4)) && Math.Abs(row.Last().Right - edge) < 1, name + "row of the night " + three + " " + string.Join(" | ", row));
                        Check(row[row.Count - 2].Width > 39 && row.Last().Width > 85 && (!three || row[1].Width > 16) && !Find<TextOrSymbol>(part("NightTest")).First().ShowsSymbol, name + "test of the night " + row[row.Count - 2].Width);
                        // The connections end exactly at the fields: overlapping parts would be visible as soon as the fields are pale.
                        var joints = new List<string[]> { new[] { "SunriseStart", "SunriseConnection", "SunriseEnd" }, new[] { "SunsetStart", "SunsetConnection", "SunsetEnd" } };
                        if (three) { joints.Add(new[] { "NightStart", "NightConnection", "NightMiddle" }); joints.Add(new[] { "NightMiddle", "NightConnection2", "NightEnd" }); }
                        foreach (var j in joints)
                        {
                            Rect from = area(part(j[0] + "Field")), between = area(part(j[1])), to = area(part(j[2] + "Field"));
                            Check(Math.Abs(between.Left - from.Right) < 0.01 && Math.Abs(to.Left - between.Right) < 0.01, name + j[1] + " ends at the fields " + from + " " + between + " " + to);
                        }
                        if (three && width == smallest) { SavePage(control, folder, "narrow-night-" + language); }
                    }
                    foreach (var value in new[] { "SunriseBiasValue", "SunsetBiasValue", "NightBiasValue" })
                    {
                        var bar = area(part(value.Replace("Value", "")));
                        Check(HasWholeText((TextBlock)part(value)) && area(part(value)).Right <= edge + 0.6 && area(part(value)).Right - Wide((TextBlock)part(value)) - bar.Right > 3, name + "times beside the bar " + value + " " + area(part(value)) + " " + bar);
                    }
                    var glow = (GlowGrid)part("GlowGrid");
                    var titles = glow.Children.OfType<TextBlock>().Where(b => Grid.GetRow(b) == 0).Concat(new[] { ((HintText)part("BoostHeading")).Caption }).ToList();
                    Check(area(((HintText)part("BoostHeading")).Symbol).Right < area(card).Right - 17, name + "info symbol of the boost");
                    Check(titles.Count == 3 && titles.All(HasWholeText) && Enumerable.Range(0, 2).All(i => area(titles[i + 1]).Left - area(titles[i]).Left - Wide(titles[i]) > 4), name + "headings of the colors " + string.Join(" ", titles.Select(b => area(b).Left + "+" + Wide(b))));
                    // The longer caption while a test is running
                    var button = (Button)part("SunriseTest");
                    var normal = button.ActualHeight;
                    System.Windows.Data.BindingOperations.ClearBinding(button, ContentControl.ContentProperty);
                    button.Content = Loc.T("UI_Test_Cancel");
                    Pump();
                    var running = Find<TextOrSymbol>(button).First();
                    Check(((TextBlock)running.Children[0]).Text == Loc.T("UI_Test_Cancel") && running.ShowsSymbol == (Wide((TextBlock)running.Children[0]) > button.ActualWidth - 8) && button.ActualHeight == normal, name + "caption while the test is running " + button.ActualWidth + " " + button.ActualHeight);
                    Check(running.ShowsSymbol == (width == smallest) || width == 470, name + "symbol only in a narrow button");
                    CheckHints(control, name, width == 1000);
                    if (width < 1000) { SavePage(control, folder, "narrow-" + language + "-" + width); }
                    button.SetBinding(ContentControl.ContentProperty, new System.Windows.Data.Binding("SunriseTestText"));
                    Pump();
                    Check((string)button.Content == "Test", name + "caption after the test");
                }
                Check(rows.SequenceEqual(new[] { false, false, true, true, true }), language + ": second row of the status " + string.Join(" ", rows));
                for (var i = 0; i < tabs.Items.Count; i++)
                {
                    tabs.SelectedIndex = i;
                    Pump();
                    if (i > 0) { SavePage(control, folder, "narrow-" + language + "-tab" + (i + 1)); }
                    foreach (var link in Find<ShortText>(control).Where(b => b.IsVisible && b.Inlines.OfType<System.Windows.Documents.Hyperlink>().Any()))
                    {
                        Check(area(link).Right < control.ActualWidth - 33 && (string)link.ToolTip == (link.IsShortened ? link.FullText : null) && link.FullText.Length > 5, language + " link " + link.FullText + " " + link.IsShortened + " " + area(link));
                    }
                }
                tabs.SelectedIndex = 0;
            }
            window.Width = before;
            Pump();
        }

        /// <param name="withMouse">Once is enough: the color does not depend on the width.</param>
        /// <summary>Text and info symbol share one tooltip, are never cut off and stay within their card; no setting itself explains anything.</summary>
        internal static void CheckHints(SettingsControl control, string name, bool withMouse = true)
        {
            foreach (var hint in Find<HintText>(control).Where(h => h.IsVisible && h.Hint != null))
            {
                Check(((string)hint.ToolTip).EndsWith(hint.Hint) && !hint.Caption.IsHitTestVisible && !hint.Symbol.IsHitTestVisible && ToolTipService.GetShowOnDisabled(hint), name + "one tooltip for text and symbol: " + hint.Text);
                var middle = hint.Caption.TranslatePoint(new Point(hint.Caption.ActualWidth + 4, hint.Caption.ActualHeight / 2), hint);
                Check(hint.Symbol.IsVisible && VisualTreeHelper.HitTest(hint, middle) != null, name + "also in the gap: " + hint.Text);
                Check(hint.TextStyle == null || !hint.Caption.IsShortened, name + "text is not cut off: " + hint.Text);
                CheckSymbol(hint, hint.Symbol, hint.Text == "" ? null : hint.Caption, name + hint.Text, withMouse);
            }
            var kinds = Find<Control>(control).Where(c => c.IsVisible && ReferenceEquals(c.Style, control.FindResource("KindDot"))).ToList();
            Check(kinds.All(k => k.ActualWidth == 18 && k.ActualHeight == 18 && !string.IsNullOrEmpty(k.ToolTip as string) && ToolTipService.GetShowOnDisabled(k)), name + "symbols of the lights with a tooltip");
            Check(kinds.All(k => Find<System.Windows.Shapes.Ellipse>(k).First().Fill != null), name + "every kind has its symbol");
            var items = Find<CheckBox>(control).Where(c => c.IsVisible && c.DataContext is LightItem).ToList();
            Check(items.All(c => kinds.Count(k => ReferenceEquals(k.DataContext, c.DataContext)) == 1), name + "one symbol per light");
            foreach (var row in Find<HintRow>(control).Where(r => r.IsVisible))
            {
                Check(row.ToolTip != null && ToolTipService.GetShowOnDisabled(row), name + "tooltip of the row");
                CheckSymbol(row, (FrameworkElement)row.Children[1], Find<TextBlock>(row.Children[0]).First(), name + row.ToolTip, withMouse);
            }
            foreach (var box in Find<Slider>(control).Cast<FrameworkElement>().Concat(Find<StepBox>(control)).Concat(Find<ComboBox>(control)).Concat(Find<ListBox>(control)))
            {
                Check(box.ToolTip == null || box.Name == "CalibrationKelvinSlider", name + "tooltip on a setting: " + box.ToolTip);
            }
        }

        /// <summary>Small symbol, slightly raised at the first line of its text, in the accent color while the mouse is over text or symbol.</summary>
        private static void CheckSymbol(FrameworkElement area, FrameworkElement symbol, TextBlock text, string name, bool withMouse)
        {
            var path = (System.Windows.Shapes.Path)symbol;
            Check(symbol.ActualWidth == 9 && symbol.ActualHeight == 9, name + ": size of the symbol " + symbol.ActualWidth);
            if (text != null)
            {
                var place = symbol.TranslatePoint(new Point(), text);
                Check(Math.Abs(place.X - text.ActualWidth - 3) < 1.1 && place.Y > 1 && place.Y < 4, name + ": place of the symbol " + place + " behind " + text.ActualWidth);
            }
            if (!withMouse) { return; }
            var key = (DependencyPropertyKey)typeof(UIElement).GetField("IsMouseOverPropertyKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).GetValue(null);
            var accent = ((SolidColorBrush)area.FindResource("AccentColorBrush")).Color;
            Func<bool> isAccent = () => ((SolidColorBrush)path.Stroke).Color == accent && path.Opacity == 1;
            Check(!isAccent(), name + ": discreet symbol");
            area.SetValue(key, true);
            Check(isAccent(), name + ": accent color with the mouse");
            area.ClearValue(key);
            Check(!isAccent(), name + ": discreet again");
        }

        private static double Wide(TextBlock caption)
        {
            var full = new TextBlock { Text = caption.Text, FontFamily = caption.FontFamily, FontSize = caption.FontSize, FontWeight = caption.FontWeight };
            TextOptions.SetTextFormattingMode(full, TextFormattingMode.Display);
            full.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return full.DesiredSize.Width;
        }

        /// <summary>Overview, progress and marker while the day-night cycle test is running.</summary>
        private static void CheckTest(SimDaylight plugin, SettingsControl control, string folder)
        {
            var controller = plugin.Controller;
            var bar = Find<ProgressBar>(control).First();
            var button = Find<Button>(control).First(b => b.Name == "TestButton");
            var marker = Find<DayMarker>(control).First();
            // Bridge in memory, so that the lights are really controlled
            var bridge = new LogicTest.FakeBridge();
            bridge.Rooms.AddRange(control.Rooms.Select(r => r.Room));
            bridge.Lights.AddRange(control.Lights.Concat(control.Plugs).Select(l => l.Light));
            controller = new LightController(plugin.Settings, () => bridge, Path.Combine(folder, "test.json"), null, (time, token) => System.Threading.Tasks.Task.FromResult(0)) { Schedule = plugin.ActiveSimulation };
            plugin.Controller = controller;
            var now = DateTime.UtcNow;
            Action<GameSnapshot, int> run = (game, seconds) =>
            {
                for (var i = 0; i < seconds; i++)
                {
                    now = now.AddSeconds(1);
                    if (game != null) { controller.Game = new GameSnapshot { GameActive = game.GameActive, OnTrack = game.OnTrack, TimeOfDay = game.TimeOfDay, Utc = now }; }
                    controller.StepAsync(now, System.Threading.CancellationToken.None).Wait();
                }
                Tick(control);
            };
            plugin.ActiveSimulation.Enabled = true;
            run(new GameSnapshot { GameActive = true, OnTrack = true, TimeOfDay = 750 }, 5);
            Check(control.HeadTime == "12:30" && control.HeadPercent == "80 %" && control.HeadColor != null, "light at noon: " + control.HeadTime + " " + control.HeadPercent);
            run(new GameSnapshot { GameActive = true, OnTrack = false, TimeOfDay = 750 }, 5);
            Check(control.HeadPercent == "60 %" && control.HeadColor != null, "light in the menu: " + control.HeadPercent);
            Check(DotColor(control) == ((SolidColorBrush)control.HeadColor).Color, "circle shows the color");
            Save(control, folder, "head-color");
            plugin.ActiveSimulation.UseColor = false;
            run(new GameSnapshot { GameActive = true, OnTrack = false, TimeOfDay = 750 }, 5);
            Check(control.HeadPercent == "60 %" && DotColor(control) == null, "empty circle without color control");
            Save(control, folder, "head-empty");
            plugin.ActiveSimulation.UseColor = true;
            run(new GameSnapshot(), 60);
            Check(control.HeadPercent == "--" && control.HeadColor == null && !controller.IsControlling, "lights are not controlled: " + control.HeadPercent);
            controller.Preview = new ColorPreview(ColorMath.FromHex("#FF0000"));
            run(null, 5);
            Check(control.HeadPercent == "60 %" && DotColor(control) == DayLayer.ScreenColor(ColorMath.FromHex("#FF0000")), "circle shows the color being chosen: " + DotColor(control));
            controller.Preview = null;
            run(null, 5);
            Check(DotColor(control) == null, "empty circle after choosing");
            Check(bar.IsVisible && control.TestText == "--:--  \u00B7  -- %" && button.IsEnabled, "bar and placeholders before the start: " + control.TestText);
            control.SelectedSimulation = plugin.Settings.Simulations.Last();
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(controller.Test != null && ReferenceEquals(control.SelectedSimulation, plugin.ActiveSimulation), "test shows the tested simulation");
            Pump();
            var list = Find<ListBox>(control).First(l => l.Name == "SimulationList");
            var entry = (FrameworkElement)list.ItemContainerGenerator.ContainerFromItem(plugin.ActiveSimulation);
            var top = entry.TranslatePoint(new Point(), list).Y;
            Check(top > -1 && top + entry.ActualHeight < list.ActualHeight + 1, "list scrolls to the tested simulation: " + top);
            run(null, 24);
            Check(marker.Time > 1080 && bar.Value > 0 && control.TestText.StartsWith(ClockTime.Format(controller.Test.TimeOfDay)) && !control.TestText.Contains("--") && control.HeadColor != null && (string)button.Content == "Cancel", "test is running: " + marker.Time + " " + control.TestText);
            SavePage(control, folder, "2-en-test");
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            run(null, 5);
            Check(controller.Test == null && control.TestText.StartsWith("--:--") && control.TestResultText == "Test cancelled." && bar.Value == 0, "test cancelled: " + control.TestResultText);
            // The page adds SimHub's editor itself only within SimHub.
            ((ContentControl)control.FindName("ActionEditorHost")).Content = ActionEditor.Create("SimDaylight.ToggleActive", Loc.T("UI_Button_Toggle"));
            SavePage(control, folder, "2-en-editor");
        }

        /// <summary>The text is in one line in both languages, also in the narrowest window and with an assigned button.</summary>
        private static void CheckActionEditor(SettingsControl control, string folder)
        {
            foreach (var text in new[] { "Toggle SimDaylight on/off", "SimDaylight ein-/ausschalten" })
            {
                foreach (var width in new[] { 440.0, 332.0 })
                {
                    foreach (var isAssigned in new[] { false, true })
                    {
                        var name = "editor " + text + " " + width + (isAssigned ? " assigned" : "") + ": ";
                        var editor = ActionEditor.Create("SimDaylight.ToggleActive", text);
                        var host = new Border { Width = width, Child = editor, Resources = control.Resources, Background = (Brush)control.FindResource("WhiteBrush") };
                        var window = new Window { Content = host, SizeToContent = SizeToContent.WidthAndHeight, Left = 20, Top = 20, ShowActivated = false };
                        window.Show();
                        Pump();
                        var grid = ActionEditor.GridOf(editor);
                        Check(grid != null, name + "structure of the editor of SimHub");
                        if (isAssigned)
                        {
                            editor.Model.Triggers.Add(new SimHub.Plugins.InputMapping { Target = "SimDaylight.ToggleActive", Trigger = "JoystickPlugin.Fanatec_ClubSport_DD_Wheel_Base_B12" });
                            Pump();
                        }
                        var caption = Find<TextBlock>(editor).First(t => t.Text == text);
                        Check(caption.ActualHeight < 1.6 * caption.FontSize, name + "one line, height " + caption.ActualHeight);
                        double first = grid.ColumnDefinitions[0].ActualWidth, second = grid.ColumnDefinitions[1].ActualWidth;
                        Check(first <= grid.ActualWidth * ActionEditor.MaxTextShare + 1 && Math.Abs(first + second - grid.ActualWidth) < 1 && first < caption.ActualWidth + 40, name + "columns " + first + " + " + second);
                        if (isAssigned)
                        {
                            var buttons = grid.Children.OfType<ItemsControl>().First();
                            Func<bool> isBelow = () => buttons.TranslatePoint(new Point(), caption).Y >= caption.ActualHeight;
                            Check(isBelow() && buttons.ActualWidth > width - 20, name + "a long name is below the text");
                            editor.Model.Triggers.Clear();
                            editor.Model.Triggers.Add(new SimHub.Plugins.InputMapping { Target = "SimDaylight.ToggleActive", Trigger = "KeyboardReaderPlugin.F9" });
                            Pump();
                            Check(width < 400 || !isBelow(), name + "a short one is beside it");
                            SavePart(host, folder, "editor-" + (text.StartsWith("T") ? "en" : "de") + "-" + width + "-short");
                            editor.Model.Triggers[0] = new SimHub.Plugins.InputMapping { Target = "SimDaylight.ToggleActive", Trigger = "JoystickPlugin.Fanatec_ClubSport_DD_Wheel_Base_B12" };
                            Pump();
                        }
                        SavePart(host, folder, "editor-" + (text.StartsWith("T") ? "en" : "de") + "-" + width + (isAssigned ? "-assigned" : ""));
                        window.Close();
                    }
                }
            }
        }

        private static void SavePart(FrameworkElement part, string folder, string name)
        {
            var picture = new System.Windows.Media.Imaging.RenderTargetBitmap((int)part.ActualWidth, (int)Math.Ceiling(part.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            picture.Render(part);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(picture));
            using (var file = File.Create(Path.Combine(folder, name + ".png"))) { encoder.Save(file); }
        }

        /// <summary>Values left-aligned, circle centered below its title and at the right edge.</summary>
        private static void CheckHead(SettingsControl control)
        {
            Func<string, FrameworkElement> part = name => (FrameworkElement)control.FindName(name);
            Func<FrameworkElement, double, double> x = (element, share) => element.TranslatePoint(new Point(element.ActualWidth * share, 0), control).X;
            FrameworkElement color = part("HeadLightColor"), dot = part("HeadColorDot");
            Check(Math.Abs(x(color, 1) - (control.ActualWidth - 34)) < 2, "last column of the overview ends at the right edge: " + x(color, 1) + " of " + control.ActualWidth);
            Check(Math.Abs(x(part("HeadPercentTitle"), 0) - x(part("HeadPercentText"), 0)) < 0.1, "brightness is left-aligned");
            Check(Math.Abs(x(color, 0.5) - x(dot, 0.5)) < 1, "circle is centered");
            var button = Find<CheckBox>(control).FirstOrDefault(c => ReferenceEquals(c.Style, control.FindResource("ColorDot")));
            Check(button == null || (button.ActualWidth == dot.ActualWidth && button.ActualHeight == dot.ActualHeight), "circle is as big as the color button");
        }

        private static Color? DotColor(SettingsControl control)
        {
            var fill = ((System.Windows.Shapes.Ellipse)control.FindName("HeadColorFill")).Fill as SolidColorBrush;
            return fill != null ? fill.Color : (Color?)null;
        }

        private static bool HasWholeText(TabItem tab)
        {
            return HasWholeText((TextBlock)tab.Template.FindName("Caption", tab));
        }

        internal static bool HasWholeText(TextBlock caption)
        {
            var full = new TextBlock { Text = caption.Text, FontFamily = caption.FontFamily, FontSize = caption.FontSize, FontWeight = caption.FontWeight };
            TextOptions.SetTextFormattingMode(full, TextFormattingMode.Display);
            full.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return caption.ActualWidth >= full.DesiredSize.Width - 1;
        }

        internal static void Check(bool condition, string message)
        {
            _checks++;
            if (!condition) { _failures++; Console.WriteLine("  FAILED: " + message); }
        }

        private static void TypeText(TextBox box, string text)
        {
            foreach (var c in text)
            {
                box.RaiseEvent(new TextCompositionEventArgs(InputManager.Current.PrimaryKeyboardDevice, new TextComposition(InputManager.Current, box, c.ToString()))
                {
                    RoutedEvent = TextCompositionManager.PreviewTextInputEvent
                });
            }
        }

        private static void Press(TextBox box, Key key)
        {
            box.RaiseEvent(new KeyEventArgs(InputManager.Current.PrimaryKeyboardDevice, PresentationSource.FromVisual(box), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        }

        /// <summary>As when clicking into another window: the field loses the keyboard, but keeps its focus within the page.</summary>
        private static void LeaveWindow(TextBox box)
        {
            box.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, box, null) { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
        }

        private static Point LightsPlace(SettingsControl control)
        {
            var panel = (RoomLightsPanel)control.FindName("HueParts");
            return panel.Children[3].TranslatePoint(new Point(), panel);
        }

        private static bool IsSideBySide(ColumnsPanel panel)
        {
            var second = panel.Children[1].TranslatePoint(new Point(), panel);
            return second.X > 0 && second.Y < 1;
        }

        /// <summary>Everything that is pending, including layout and drawing. Nothing is waited for.</summary>
        internal static void Pump()
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }

        /// <summary>The page updates itself twice a second; here at once.</summary>
        internal static void Tick(SettingsControl control)
        {
            control.Tick();
            Pump();
        }

        /// <summary>For something that comes from another thread, a connection or a timer.</summary>
        internal static void WaitFor(SettingsControl control, Func<bool> isDone)
        {
            for (var watch = Stopwatch.StartNew(); !isDone() && watch.Elapsed.TotalSeconds < 10;)
            {
                Wait(15);
                control.Tick();
            }
            Pump();
        }

        /// <summary>Only for animations and timers.</summary>
        internal static void Wait(int milliseconds)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
            timer.Tick += delegate { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }

        internal static void Save(FrameworkElement control, string folder, string name)
        {
            control.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)control.ActualWidth, (int)control.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(control);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = File.Create(Path.Combine(folder, name + ".png"))) { encoder.Save(file); }
        }

        /// <summary>The whole content of the tab, also the part that would have to be scrolled to.</summary>
        internal static void SavePage(FrameworkElement control, string folder, string name)
        {
            var window = Window.GetWindow(control);
            var height = window.Height;
            // Windows are limited to the size of the screen; the page alone is not.
            window.Content = null;
            var host = new Grid { Width = control.ActualWidth, Height = control.ActualWidth < 500 ? 2300 : 1500 };
            var viewer = new ScrollViewer { Content = host };
            host.Children.Add(control);
            window.Content = viewer;
            Pump();
            Save(control, folder, name);
            viewer.Content = null;
            host.Children.Clear();
            window.Content = control;
            window.Height = height;
            Pump();
        }

        internal static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T) { yield return (T)child; }
                foreach (var nested in Find<T>(child)) { yield return nested; }
            }
        }

        /// <summary>The theme of SimHub, as it can be selected in its settings.</summary>
        internal static void UseTheme(Application app, string theme, string accent)
        {
            app.Resources.MergedDictionaries.Clear();
            foreach (var name in new[] { accent, theme })
            {
                app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/MahApps.Metro;component/Styles/Accents/" + name + ".xaml") });
            }
        }
    }
}

