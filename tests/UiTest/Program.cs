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
            control.Address = "192.168.100.200";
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
            Func<string, TextBox> cell = path => Find<TextBox>(control).First(t => ReferenceEquals(t.DataContext, active) && t.GetBindingExpression(TextBox.TextProperty).ParentBinding.Path.Path == path);
            var glowStart = cell("SunriseGlowStart");
            Check(glowStart.Text == "06:00" && cell("SunriseGlowEnd").Text == "07:30" && !glowStart.IsEnabled && !cell("SunsetGlowEnd").IsEnabled, "glow times follow the sunrise, disabled without color control");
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
            Check(glowStart.Text == "07:25", "start before the end: " + glowStart.Text);
            for (var i = 0; i < 3; i++) { Press(glowStart, Key.Up); }
            Check(glowStart.Text == "07:25", "arrow stops before the end: " + glowStart.Text);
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
            Check(Math.Abs(repeat.TranslatePoint(new Point(0, repeat.ActualHeight / 2), repeatCheck).Y - repeatCheck.ActualHeight / 2) < 2, "number of commands is in the line of the switch");
            Save(control, folder, "2-de");
            repeat.BringIntoView();
            Pump();
            Save(control, folder, "2-de-repeat");

            // Color control
            var simColor = Find<CheckBox>(control).First(c => ReferenceEquals(c.DataContext, active) && c.GetBindingExpression(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty).ParentBinding.Path.Path == "UseColor");
            var sunrise = Find<Button>(control).First(b => b.Name == "SunriseEndField");
            Check(!simColor.IsEnabled && simColor.IsChecked == true && !sunrise.IsEnabled, "color control is off at first");
            Check(string.Join("|", control.ColorLights.Select(l => l.Light.Id + l.IsSelected + l.CanSelect)) == "l1TrueTrue|l5FalseFalse", "only the controlled lights; dimming only cannot be selected");
            control.WholeRoom = true;
            Pump();
            Check(string.Join("|", control.ColorLights.Select(l => l.KindText)) == "Weißtöne (2200–6500 K)|Farbe|Nur dimmbar", "types: " + string.Join("|", control.ColorLights.Select(l => l.KindText)));
            var colorCheck = Find<CheckBox>(control).First(c => c.Name == "ColorCheck");
            colorCheck.BringIntoView();
            Pump();
            Save(control, folder, "2-de-color-off");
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
            wheel.Pick(new Point(1000, 125));
            Check(plugin.Settings.SunriseGlowColor == "#FF0000", "red at the right edge: " + plugin.Settings.SunriseGlowColor);
            wheel.Pick(new Point(125, 125));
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
            for (var i = 0; i < 15; i++) { Press(boost, Key.Down); }
            Check(boost.Text == "1,0" && plugin.Settings.SunriseBoost == 1, "arrow down ends at 1: " + boost.Text);
            for (var i = 0; i < 95; i++) { Press(boost, Key.Up); }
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
            Find<CheckBox>(control).First(c => c.Name == "SunriseCheck").IsChecked = false;
            for (var i = 0; i < 4; i++) { Pump(); }
            Check(sunriseTest.IsEnabled && sunrise.IsEnabled && (string)sunriseTest.Content == "Test", "color test is possible without the glow");
            click(sunriseTest);
            Check(controller.Preview != null && controller.Preview.Dims && (string)sunriseTest.Content == "Abbrechen" && (string)sunsetTest.Content == "Test", "color test started");
            click(sunrise);
            wheel.Pick(new Point(1000, 125));
            Check(!controller.Preview.Dims && !controller.Preview.Color.Differs(ColorMath.FromHex("#FF0000"), 1e-6) && (string)sunriseTest.Content == "Abbrechen", "chosen color is steady during the test");
            popup.IsOpen = false;
            Pump();
            Check(controller.Preview.Dims && !controller.Preview.StartsBright && !controller.Preview.EndColor.Differs(ColorMath.FromHex("#FF0000"), 1e-6) && !controller.Preview.Color.Differs(ColorMath.FromHex("#6E9BFF"), 1e-6), "test continues with both colors");
            click(sunsetTest);
            Check((string)sunriseTest.Content == "Test" && (string)sunsetTest.Content == "Abbrechen" && controller.Preview.StartsBright && !controller.Preview.EndColor.Differs(ColorMath.FromHex(plugin.Settings.SunsetGlowColor), 1e-6), "changes to the other glow");
            Find<Button>(control).First(b => b.Name == "ResetColors").BringIntoView();
            Pump();
            Save(control, folder, "2-de-color-test");
            control.ColorLights.First(l => l.Light.Id == "l1").IsSelected = false;
            Pump();
            Check(controller.Preview == null && !sunsetTest.IsEnabled && (string)sunsetTest.Content == "Test", "no color light: test ended");
            control.ColorLights.First(l => l.Light.Id == "l1").IsSelected = true;
            Pump();
            click(Find<Button>(control).First(b => b.Name == "MenuTest"));
            Check(control.MenuTestText == "Abbrechen" && controller.Preview.IsTest && controller.Preview.IsMenu && !controller.Preview.Dims && !controller.Preview.Color.Differs(ColorMath.FromHex(plugin.Settings.MenuGlowColor), 1e-6), "test of the menu glow");
            click(Find<Button>(control).First(b => b.Name == "MenuField"));
            wheel.Pick(new Point(125, 125));
            Check(plugin.Settings.MenuGlowColor == "#FFFFFF" && controller.Preview.IsMenu, "color of the menu glow");
            popup.IsOpen = false;
            Pump();
            click(sunsetTest);
            click(sunsetTest);
            Check(controller.Preview == null && (string)sunsetTest.Content == "Test", "color test cancelled");
            click(sunsetTest);
            colorCheck.IsChecked = false;
            Check(controller.Preview == null, "ends with the color control");
            colorCheck.IsChecked = true;
            Find<CheckBox>(control).First(c => c.Name == "SunriseCheck").IsChecked = true;
            Pump();
            colorCheck.BringIntoView();
            Pump();
            Save(control, folder, "2-de-color");
            Find<Button>(control).First(b => b.Name == "ResetColors").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(plugin.Settings.SunriseGlowColor == "#FF8C69" && plugin.Settings.NightKelvin == 2000 && plugin.Settings.ColorEnabled, "default colors");

            Loc.Activate("en");
            Pump();
            Find<Button>(control).First(b => b.Name == "ResetColors").BringIntoView();
            Pump();
            Save(control, folder, "2-en-color");
            window.Width = 700;
            Pump();
            Find<Button>(control).First(b => b.Name == "ResetColors").BringIntoView();
            Pump();
            Save(control, folder, "2-en-color-narrow");
            window.Width = 1000;
            Pump();
            Find<ScrollViewer>(control).First(v => v.ScrollableHeight > 0).ScrollToTop();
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
