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
using User.DayNightCycleHuePlugin;
using User.DayNightCycleHuePlugin.Hue;

namespace UiTest
{
    /// <summary>Opens the settings page with sample data, operates it and saves screenshots in both languages.</summary>
    internal static class Program
    {
        private static readonly List<string> BindingErrors = new List<string>();
        private static int _failures;

        private sealed class Listener : TraceListener
        {
            public override void Write(string message) { }
            public override void WriteLine(string message) { BindingErrors.Add(message); }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            var folder = args[0];
            Directory.CreateDirectory(folder);
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Listeners.Add(new Listener());
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            AddBrushes(app.Resources);
            Loc.Initialize(Path.Combine(folder, "Languages"));
            Loc.Activate("de-DE");

            var plugin = new DayNightCycleHUE();
            plugin.ActivateSimulation("AssettoCorsaRally");
            plugin.ActivateSimulation("LMU");
            plugin.ActivateSimulation("AssettoCorsaEVO");

            var dark = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E));
            var control = new SettingsControl(plugin) { Background = dark, Foreground = Brushes.White };
            var window = new Window { Content = control, Width = 1000, Height = 1000, Background = dark, Foreground = Brushes.White, Left = 20, Top = 20 };
            window.Show();
            Pump();
            // The SimHub style has a white page without the SimHub theme.
            foreach (var border in Find<Border>(control).Where(b => b.ActualWidth > 600 && b.Background is SolidColorBrush && ((SolidColorBrush)b.Background).Color == Colors.White)) { border.Background = dark; }

            Check(!control.CanSwitch, "cannot be switched on before the setup");
            Save(control, folder, "1-new");

            plugin.Settings.BridgeIp = "192.168.1.20";
            plugin.Settings.BridgeName = "Hue Bridge";
            plugin.Settings.ProtectedKey = "x";
            control.ShowRooms(
                new List<HueRoom>
                {
                    new HueRoom { Id = "e1", Name = "Kino", Kind = RoomKind.Entertainment, Children = new HashSet<string> { "l1" } },
                    new HueRoom { Id = "g2", Name = "TV", Kind = RoomKind.Group, Children = new HashSet<string> { "l1" } },
                    new HueRoom { Id = "g1", Name = "Abend", Kind = RoomKind.Group, Children = new HashSet<string> { "l1" } },
                    new HueRoom { Id = "z1", Name = "Rig", Kind = RoomKind.Zone, Children = new HashSet<string> { "l1" } },
                    new HueRoom { Id = "z2", Name = "Decke", Kind = RoomKind.Zone, Children = new HashSet<string> { "l2" } },
                    new HueRoom { Id = "r2", Name = "Wohnzimmer", Children = new HashSet<string> { "d4" } },
                    new HueRoom { Id = "r1", Name = "Sim-Zimmer", Children = new HashSet<string> { "d1", "d2", "d3" } }
                },
                new List<HueLight>
                {
                    new HueLight { Id = "l1", DeviceId = "d1", Name = "Schreibtisch", Brightness = 50 },
                    new HueLight { Id = "l2", DeviceId = "d2", Name = "Decke", Brightness = 50 },
                    new HueLight { Id = "l3", DeviceId = "d3", Name = "Steckdose" },
                    new HueLight { Id = "l4", DeviceId = "d4", Name = "Küche", Brightness = 50 }
                });
            control.Address = "192.168.100.200";
            var combo = Find<ComboBox>(control).First(c => c.Name == "RoomCombo");
            Check(string.Join(",", control.Rooms.Select(r => r.Room.Id)) == "r1,r2,z2,z1,g1,g2,e1", "rooms, zones, groups, areas; each sorted by name");
            Check(control.Rooms[4].Name == "Abend (Gruppe)" && control.Rooms[6].Name == "Kino (Entertainment-Bereich)", "kind is shown");
            combo.SelectedIndex = 0;
            Pump();
            Check(plugin.Settings.RoomId == "r1" && control.Lights.Count == 2 && control.Plugs.Count == 1, "room selected, only its devices are listed");
            Check(control.CanSwitch, "can be switched on");
            var others = Find<CheckBox>(control).First(c => c.Name == "OthersCheck");
            Check(!others.IsEnabled && others.IsChecked == true, "no other lights while all are controlled; the setting is kept");
            Save(control, folder, "1-all");
            control.WholeRoom = false;
            Pump();
            Check(others.IsEnabled && plugin.Settings.SwitchOffOthers, "other lights can be switched off");
            Check(string.Join(",", plugin.Settings.LightIds.OrderBy(x => x)) == "l1,l2", "starts with all dimmable lights");
            Pump();
            Find<CheckBox>(control).First(c => c.DataContext is LightItem && ((LightItem)c.DataContext).Light.Id == "l2").IsChecked = false;
            Pump();
            Check(string.Join(",", plugin.Settings.LightIds) == "l1", "light deselected");
            var plug = Find<CheckBox>(control).First(c => c.DataContext is LightItem && ((LightItem)c.DataContext).Light.Id == "l3");
            Check(plug.IsChecked == false, "plugs are not selected at first");
            plug.IsChecked = true;
            Pump();
            Check(string.Join(",", plugin.Settings.PlugIds) == "l3" && string.Join(",", plugin.Settings.LightIds) == "l1", "plug selected");
            Check(Find<ColumnsPanel>(control).Count(IsSideBySide) == 2, "sections side by side");
            window.Width = 700;
            Pump();
            Check(!Find<ColumnsPanel>(control).Any(IsSideBySide), "one below the other in a narrow window");
            Save(control, folder, "1-narrow");
            window.Width = 1000;
            Pump();
            Find<CheckBox>(control).First(c => c.Name == "EnabledCheck").IsChecked = true;
            Pump();
            Check(plugin.Settings.Enabled, "main switch");
            var info = Find<TextBlock>(control).First(t => t.Name == "BridgeInfo");
            Check(control.IsBridgeOk && ((SolidColorBrush)info.Foreground).Color == Color.FromRgb(0x2E, 0xA0, 0x43), "bridge line is green");
            Save(control, folder, "1-paired");

            var tabs = Find<TabControl>(control).First();
            tabs.SelectedIndex = 1;
            Pump();
            var active = plugin.ActiveSimulation;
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
            Check(box.Text == "00:15" && active.Sunrise == "00:15", "arrow up after midnight, applies immediately: " + active.Sunrise);
            Press(box, Key.Down);
            Press(box, Key.Down);
            Check(box.Text == "23:15" && active.Sunrise == "23:15", "arrow down: " + active.Sunrise);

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
            var slider = Find<Slider>(control).First(x => x.GetBindingExpression(System.Windows.Controls.Primitives.RangeBase.ValueProperty).ParentBinding.Path.Path == "Settings.DayBrightness");
            slider.Value = 80;
            Check(plugin.Settings.DayBrightness == 80, "slider");
            var repeat = Find<ComboBox>(control).First(c => c.Name == "RepeatCombo");
            Check(!repeat.IsEnabled && repeat.Items.Count == 10 && (int)repeat.SelectedItem == 2, "repetitions are off at first");
            Find<CheckBox>(control).First(c => c.Name == "RepeatCheck").IsChecked = true;
            Pump();
            repeat.SelectedItem = 3;
            Check(repeat.IsEnabled && plugin.Settings.RepeatSwitching && plugin.Settings.RepeatCount == 3, "repetitions selected");
            var repeatCheck = Find<CheckBox>(control).First(c => c.Name == "RepeatCheck");
            Check(Math.Abs(repeat.TranslatePoint(new Point(0, repeat.ActualHeight / 2), repeatCheck).Y - repeatCheck.ActualHeight / 2) < 2, "number of commands is in the line of the switch");
            Save(control, folder, "2-de");
            repeat.BringIntoView();
            Pump();
            Save(control, folder, "2-de-repeat");
            Loc.Activate("en");
            Pump();
            Check(ramp.Text == "1.5", "English separator: " + ramp.Text);
            Press(ramp, Key.Up);
            Check(ramp.Text == "1.6" && active.RampUp == 1.6, "arrow in English: " + ramp.Text);
            Save(control, folder, "2-en");
            tabs.SelectedIndex = 0;
            Pump();
            Save(control, folder, "1-en");
            tabs.SelectedIndex = 2;
            Pump();
            Check(System.Text.RegularExpressions.Regex.IsMatch(Find<TextBlock>(control).First(t => t.Name == "VersionInfo").Text, @"^\d+\.\d+\.\d+$"), "version: " + control.AboutVersion);
            var links = Find<TextBlock>(control).SelectMany(t => t.Inlines.OfType<System.Windows.Documents.Hyperlink>()).Select(h => h.NavigateUri.ToString()).ToList();
            Check(string.Join(" ", links) == "https://github.com/TheLarsOfUs69 https://github.com/TheLarsOfUs69/DayNightCycleHUE", "links: " + string.Join(" ", links));
            Save(control, folder, "3-en");
            window.Close();

            foreach (var error in BindingErrors.Distinct()) { Check(false, "binding: " + error); }
            Console.WriteLine(_failures + " failures");
            return _failures == 0 ? 0 : 1;
        }

        private static void Check(bool condition, string message)
        {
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

        private static bool IsSideBySide(ColumnsPanel panel)
        {
            var second = panel.Children[1].TranslatePoint(new Point(), panel);
            return second.X > 0 && second.Y < 1;
        }

        private static void Pump()
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += delegate { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }

        private static void Save(FrameworkElement control, string folder, string name)
        {
            control.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)control.ActualWidth, (int)control.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(control);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = File.Create(Path.Combine(folder, name + ".png"))) { encoder.Save(file); }
        }

        private static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T) { yield return (T)child; }
                foreach (var nested in Find<T>(child)) { yield return nested; }
            }
        }

        /// <summary>Approximation of the dark SimHub theme.</summary>
        private static void AddBrushes(ResourceDictionary r)
        {
            Action<string, byte, byte, byte> add = (key, red, green, blue) => r[key] = new SolidColorBrush(Color.FromRgb(red, green, blue));
            r["WhiteBrush"] = Brushes.White;
            r["BlackBrush"] = Brushes.Black;
            foreach (var key in new[] { "AccentColorBrush", "AccentColorBrush2", "AccentColorBrush3", "AccentColorBrush4", "AccentBaseColorBrush" }) { add(key, 0xE8, 0x8A, 0x1A); }
            foreach (var key in new[] { "GrayBrush5", "GrayBrush7", "GrayBrush8", "GrayBrush10" }) { add(key, 0x88, 0x88, 0x88); }
            add("IconBrush", 0xDD, 0xDD, 0xDD);
            add("SeparatorBrush", 0x3C, 0x3C, 0x3C);
            add("ControlBackgroundBrush", 0x28, 0x28, 0x28);
            add("ControlBorderBrush", 0x44, 0x44, 0x44);
            add("TextBoxBorderBrush", 0x55, 0x55, 0x55);
            add("ButtonMouseOverBorderBrush", 0x66, 0x66, 0x66);
            add("TitleBarBackgroundBrush", 0x20, 0x20, 0x20);
            add("ControlsDisabledBrush", 0x55, 0x55, 0x55);
        }
    }
}
