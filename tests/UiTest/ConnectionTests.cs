using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using LogicTest;
using User.SimDaylightPlugin;
using User.SimDaylightPlugin.Govee;
using User.SimDaylightPlugin.Hue;
using Path = System.IO.Path;

namespace UiTest
{
    /// <summary>The tab with the connections and the popup of the search, with imitated Govee lights on this computer.</summary>
    internal static class ConnectionTests
    {
        private const string First = "AA:BB:CC:DD:EE:FF:11:22", Second = "AA:BB:CC:DD:EE:FF:33:44";
        private static readonly Color Good = Color.FromRgb(0x2E, 0xA0, 0x43), Partly = Color.FromRgb(0xD2, 0x99, 0x22), Bad = Color.FromRgb(0xE5, 0x53, 0x4B);

        private static void Check(bool condition, string message) { Program.Check(condition, message); }

        public static void Run(Application app, string folder)
        {
            // As in a real window, so that everything after an await continues in this thread.
            SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(app.Dispatcher));
            Program.UseTheme(app, "BaseDark", "Blue");
            Loc.Activate("de-DE");
            using (var a = new FakeGoveeDevice(21, First))
            using (var b = new FakeGoveeDevice(22, Second))
            using (FakeGoveeDevice.Listen(() => new[] { a, b }))
            {
                var plugin = new SimDaylight();
                plugin.Govee = new GoveeHub(() => plugin.Settings.GoveeLamps, () => { }, () => new GoveeClient(true, FakeGoveeDevice.ScanPort, FakeGoveeDevice.AnswerPort, FakeGoveeDevice.CommandPort));
                plugin.ActivateSimulation("AssettoCorsaEVO");
                var control = new SettingsControl(plugin);
                control.SetResourceReference(Control.BackgroundProperty, "WhiteBrush");
                var window = new Window { Content = control, Width = 1000, Height = 900, Left = 20, Top = 20 };
                window.Show();
                Program.Pump();
                Func<string, FrameworkElement> part = name => (FrameworkElement)control.FindName(name);
                Func<string> visible = () => string.Join(",", new[] { "StartCard", "ConnectionCard", "HueCard", "GoveeCard" }.Where(n => part(n).IsVisible));
                Func<Color> dot = () => ((SolidColorBrush)((Ellipse)part("HeadDot")).Fill).Color;
                Action check = () =>
                {
                    Task.Run(() => plugin.Govee.CheckAsync()).Wait();
                    for (var i = 0; i < 3; i++) { Program.Pump(); }
                };
                Check(visible() == "StartCard" && control.StatusText == "Noch nicht eingerichtet: Lichter verbinden.", "nothing connected: " + visible() + " " + control.StatusText);

                // Popup
                var found = new DeviceSearch { Lamps = Task.Run(() => plugin.Govee.SearchAsync(CancellationToken.None)).Result };
                Check(found.Lamps.Count == 2, "imitated lamps found");
                found.Bridges.Add(new BridgeInfo { Id = "B1", Ip = "192.168.1.20" });
                var dialog = new DeviceDialog(control, plugin, found, false);
                var cancelled = false;
                dialog.Pair = async (ip, token) =>
                {
                    try { await Task.Delay(20000, token); }
                    catch (OperationCanceledException) { cancelled = true; throw; }
                };
                dialog.Show();
                Program.Pump();
                Check(dialog.Items.Count == 3 && dialog.Items.All(i => i.IsSelected && i.CanSelect) && !dialog.Items[0].IsLamp && dialog.OkButton.IsEnabled, "everything new is ticked, the bridge first");
                Check(dialog.AddressArea.IsVisible && !dialog.Hint.IsVisible, "address without a hint for lamps");
                Program.Save(dialog, folder, "3-popup-found");
                foreach (var item in dialog.Items) { item.IsSelected = false; }
                Program.Pump();
                Check(!dialog.OkButton.IsEnabled, "nothing ticked");
                foreach (var item in dialog.Items) { item.IsSelected = true; }
                dialog.Identify = (ip, token) => Task.FromResult(new BridgeInfo { Id = "B2" });
                dialog.AddressBox.Text = "192.168.1";
                Check(!dialog.AddButton.IsEnabled, "address not complete");
                dialog.AddressBox.Text = "192.168.1.30";
                Program.Click(dialog.AddButton);
                Program.Pump();
                Check(dialog.Items.Count == 4 && dialog.Items[1].Bridge.Ip == "192.168.1.30" && dialog.Items[1].IsSelected && !dialog.Items[0].IsSelected, "added by its address, only one bridge is ticked");
                dialog.Identify = (ip, token) => { throw new HueException(HueError.Unreachable, "test"); };
                dialog.AddressBox.Text = "192.168.1.31";
                Program.Click(dialog.AddButton);
                Program.Pump();
                Check(dialog.Error.Text.StartsWith("Unter dieser Adresse") && dialog.Items.Count == 4, "no bridge at this address");
                Program.Click(dialog.OkButton);
                Program.Pump();
                Check(plugin.Settings.GoveeLamps.Count == 2 && dialog.PairArea.IsVisible && !dialog.ListArea.IsVisible && dialog.LampsReady.IsVisible && dialog.ProgressText.Text.EndsWith("Sekunden"), "lamps are connected while the bridge waits for its button");
                Program.Save(dialog, folder, "3-popup-pairing");
                Program.Click(dialog.CancelButton);
                Program.Pump();
                Check(cancelled && !dialog.HasPaired && !dialog.IsVisible, "pairing cancelled");

                // Only Govee
                check();
                Check(visible() == "ConnectionCard,GoveeCard" && !part("HueRow").IsVisible, "only Govee: " + visible());
                Check(control.HeadBridge == "Govee verbunden" && dot() == Good && control.GoveeText == "2 von 2 Lampen erreichbar", "Govee connected: " + control.HeadBridge + " " + control.GoveeText);
                Check(control.CanSwitch && ((TabItem)((TabControl)new SettingsControl(plugin).FindName("MainTabs")).SelectedItem).Name == "SettingsTab", "usable without a bridge");
                Check(string.Join("|", control.ColorLights.Select(l => l.Name + l.IsSelected)) == "H6008 (1122)True|H6008 (3344)True", "lamps in the color control: " + string.Join("|", control.ColorLights.Select(l => l.Name)));
                Program.Save(control, folder, "3-govee");

                // One row per lamp: name, speed and maximum
                var lamps = plugin.Settings.GoveeLamps;
                Func<int, LampRow> row = i => Program.Find<LampRow>(part("LampList")).ElementAt(i);
                Func<int, LampPart, FrameworkElement> cell = (i, p) => row(i).Children.Cast<FrameworkElement>().First(c => LampRow.GetPart(c) == p);
                Func<int, LampPart, double> left = (i, p) => cell(i, p).TranslatePoint(new Point(), control).X;
                Func<string> places = () => string.Join(",", ((LampPart[])Enum.GetValues(typeof(LampPart))).Where(p => p < LampPart.HeadName).Select(p => Math.Round(left(0, p), 1)));
                Func<TextBox> field = () => Program.Find<TextBox>(cell(0, LampPart.Name)).Single();
                Func<int, bool> isAligned = i => ((LampPart[])Enum.GetValues(typeof(LampPart))).Where(p => p < LampPart.HeadName).All(p => Math.Abs(left(i, p) - left(0, p)) < 0.1);
                Action<Key> press = key =>
                {
                    field().RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(field()), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                    Program.Pump();
                };
                Check(isAligned(1) && row(0).Lines == 1, "rows form columns");
                Check(cell(0, LampPart.HeadSpeed).IsVisible && !cell(1, LampPart.HeadSpeed).IsVisible && Math.Abs(left(0, LampPart.HeadSpeed) - left(0, LampPart.Speed)) < 0.1 && Math.Abs(left(0, LampPart.HeadUse) - left(0, LampPart.Use)) < 0.1, "headings only above the first row");
                Check(!cell(0, LampPart.InfoUse).IsVisible && !cell(0, LampPart.InfoSpeed).IsVisible, "info symbols are in the headings");
                Check((string)((FrameworkElement)cell(0, LampPart.Dot)).ToolTip == "Erreichbar" && !cell(0, LampPart.Remove).IsVisible, "state as a dot");
                var before = places();
                var height = row(0).ActualHeight;
                var edit = (Button)cell(0, LampPart.Edit);
                Program.Click(edit);
                Program.Pump();
                Check(field().IsVisible && field().IsKeyboardFocused && field().SelectedText == "H6008 (1122)" && (string)edit.Content == "\uE73E", "field with the selected name, check mark instead of the pencil");
                Check(places() == before && row(0).ActualHeight == height, "nothing moves while renaming: " + before + " / " + places());
                field().Text = "Rig links";
                Program.Pump();
                Program.Save(control, folder, "3-rename");
                press(Key.Enter);
                Check(lamps[0].Name == "Rig links" && !field().IsVisible && (string)edit.Content == "\uE70F" && control.ColorLights[0].Name == "Rig links", "Enter applies the name: " + lamps[0].Name);
                Program.Click(edit);
                field().Text = "x";
                press(Key.Escape);
                Check(lamps[0].Name == "Rig links" && !field().IsVisible, "Escape cancels");
                Program.Click(edit);
                field().Text = "x";
                part("ConnectionCard").RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseDownEvent });
                Check(lamps[0].Name == "Rig links" && !field().IsVisible, "a click elsewhere cancels");
                Program.Click(edit);
                field().Text = "x";
                edit.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseDownEvent });
                Check(field().IsVisible && !edit.Focusable, "but not one on the check mark");
                Program.Click((Button)cell(1, LampPart.Edit));
                Check(lamps[0].Name == "Rig links" && !field().IsVisible && control.Lamps[1].IsEditing, "only one name at a time");
                Program.Click(edit);
                field().Text = "Rig ganz links";
                Program.Click(edit);
                Check(lamps[0].Name == "Rig ganz links" && !control.Lamps[1].IsEditing && lamps[1].Name == "", "the check mark applies the name");
                Program.Click(edit);
                field().Text = " ";
                press(Key.Enter);
                Check(lamps[0].Name == "" && lamps[0].DisplayName == "H6008 (1122)", "empty: default name");
                Program.Click(edit);
                field().Text = "Ein wirklich sehr langer Name für Leuchte";
                press(Key.Enter);
                Check(isAligned(1) && Math.Abs(control.LampNameWidth - 220) < 0.1 && left(0, LampPart.Edit) > double.Parse(before.Split(',')[2], System.Globalization.CultureInfo.CurrentCulture), "the longest name moves all buttons, up to a limit");
                Program.Save(control, folder, "3-long-name");
                Program.Click(edit);
                field().Text = "Rig links";
                press(Key.Enter);

                ((ListBox)cell(0, LampPart.Speed)).SelectedIndex = 0;
                Program.Pump();
                Check(lamps[0].Speed == GoveeSpeed.Slow && lamps[1].Speed == GoveeSpeed.Normal, "speed saved");
                ((ListBox)cell(1, LampPart.Use)).SelectedIndex = 1;
                Program.Pump();
                Check(lamps[1].Use == GoveeUse.SwitchOff && !cell(1, LampPart.Speed).IsEnabled && cell(1, LampPart.Edit).IsEnabled && cell(1, LampPart.Flash).IsEnabled, "a lamp that is only off needs no speed");
                Check(control.ColorLights.Count == 1 && control.CalibrationLights.Count == 1 && control.GoveeText == "2 von 2 Lampen erreichbar", "it is not part of colors and calibration");
                Program.Save(control, folder, "3-switch-off");
                control.Lamps[1].Use = GoveeUse.Control;
                lamps[1].Name = "Rig rechts";
                control.ColorLights[1].IsSelected = false;
                Check(lamps[0].UseColor && !lamps[1].UseColor && plugin.Settings.ColorExcludedIds.Count == 0, "one lamp is only dimmed");
                control.ColorLights[1].IsSelected = true;

                // Both
                plugin.Settings.BridgeIp = "192.168.1.20";
                plugin.Settings.BridgeId = "B1";
                plugin.Settings.ProtectedKey = "x";
                control.ShowRooms(new List<HueRoom> { new HueRoom { Id = "r1", Name = "Sim-Zimmer", Children = new HashSet<string> { "d1", "d2", "d3" } } }, new List<HueLight>
                {
                    new HueLight { Id = "l1", DeviceId = "d1", Name = "Schreibtisch", Brightness = 50, X = 0.4, Y = 0.4, MirekMin = 153, MirekMax = 500 },
                    new HueLight { Id = "l2", DeviceId = "d2", Name = "TV-Band", Brightness = 50 },
                    new HueLight { Id = "l3", DeviceId = "d3", Name = "Steckdose" }
                });
                Program.Pump();
                Check(!plugin.Settings.IsHueConfigured && plugin.Settings.IsConfigured, "Govee works before a room is selected");
                control.SelectedRoom = control.Rooms[0];
                control.WholeRoom = false;
                plugin.SetEnabled(true);
                Program.Pump();
                Check(visible() == "ConnectionCard,HueCard,GoveeCard" && control.HeadBridge == "HUE/Govee verbunden" && dot() == Good, "both connected: " + control.HeadBridge);
                Check(control.ColorLights.Count == 3 && control.ColorLights[0].Light != null && control.ColorLights[1].Lamp != null, "Hue and Govee in the color control");
                Program.Save(control, folder, "3-both");

                // Calibration
                Func<int, Slider> maximum = i => Program.Find<Slider>(part("CalibrationList")).ElementAt(i);
                Check(string.Join("|", control.CalibrationLights.Select(l => l.Name)) == "Schreibtisch|TV-Band|Rig links|Rig rechts", "all controlled lights: " + string.Join("|", control.CalibrationLights.Select(l => l.Name)));
                Check(Enumerable.Range(1, 3).All(i => Math.Abs(maximum(i).TranslatePoint(new Point(), control).X - maximum(0).TranslatePoint(new Point(), control).X) < 0.1), "sliders below each other");
                var longName = new CalibrationItem(new LightItem(new HueLight { Name = "Ein sehr langer Name einer Lampe im Hobbyraum", Brightness = 50 }, true, null), () => 22, value => { });
                control.CalibrationLights.Add(longName);
                Program.Pump();
                var names = Program.Find<ShortText>(part("CalibrationList")).ToList();
                Check(names.Take(4).All(t => !t.IsShortened) && names[4].IsShortened && (string)names[4].ToolTip == longName.Name, "a long name is shortened and has a tooltip");
                Check(maximum(4).TranslatePoint(new Point(), control).X == maximum(0).TranslatePoint(new Point(), control).X, "it does not move the slider");
                var start = maximum(0).TranslatePoint(new Point(), control).X;
                maximum(1).Value = 60;
                maximum(2).Value = 26;
                Check(plugin.Settings.MaximumOf("l2") == 60 && plugin.Settings.LightMaximums.Count == 1 && lamps[0].MaxBrightness == 26 && lamps[1].MaxBrightness == 100, "maximum of both systems saved");
                Check(!control.HasCorrection && !part("CorrectionPart").IsVisible, "no correction without the color control");
                plugin.Settings.ColorEnabled = true;
                control.ColorLights[0].IsSelected = false;
                Program.Pump();
                Check(!control.HasCorrection, "no correction without a color light of the bridge");
                control.ColorLights[0].IsSelected = true;
                Program.Pump();
                Check(part("CorrectionPart").IsVisible, "correction with both systems");
                ((Slider)part("CorrectionSlider")).Value = 70;
                Program.Pump();
                Func<FrameworkElement, double> begin = e => e.TranslatePoint(new Point(), control).X;
                Check(Math.Abs(begin(maximum(0)) - start) < 0.1 && Math.Abs(begin(part("CorrectionSlider")) - start) < 0.1 && Math.Abs(part("CorrectionSlider").ActualWidth - maximum(0).ActualWidth) < 0.1, "correction in line with the lights, nothing moves");
                Check(plugin.Settings.GoveeCorrection == 70, "correction saved");
                Check(!control.IsCalibrating && !part("CalibrationColors").IsEnabled && !plugin.Settings.Simulations[0].Enabled, "off at first");
                control.IsCalibrating = true;
                Check(!control.IsCalibrating, "not possible without the light control");
                var shown = new LightController(plugin.Settings, () => null, Path.Combine(folder, "calibration.json"), null, (time, token) => Task.FromResult(0)) { Schedule = plugin.ActiveSimulation };
                plugin.Controller = shown;
                ((CheckBox)part("CalibrationCheck")).IsChecked = true;
                Program.Pump();
                Check(shown.Preview.IsCalibration && shown.Preview.Kelvin == 5000 && part("CalibrationColors").IsEnabled && control.CalibrationText == "Aktiv" && control.StatusText.StartsWith("Kalibrierung"), "starts with a white: " + control.StatusText);
                var kelvin = (Slider)part("CalibrationKelvinSlider");
                Check(!((ColorWheel)part("CalibrationWheel")).HasMarker && control.IsCalibrationWhite && kelvin.Value == 5000, "no marker for a white");
                var colors = Program.Find<Button>(part("CalibrationColors")).ToList();
                Check(string.Join("|", colors.Select(b1 => (string)b1.Tag)) == "#FF0000|#00FF00|#0000FF|2700|5000", "five colors");
                Program.Click(colors[1]);
                var wheel = (ColorWheel)part("CalibrationWheel");
                Check(shown.Preview.Kelvin == 0 && !shown.Preview.Color.Differs(ColorMath.FromHex("#00FF00"), 1e-6) && wheel.SelectedColor == "#00FF00" && wheel.HasMarker && !control.IsCalibrationWhite && kelvin.Value == 5000, "green, also in the wheel");
                Program.Click(colors[3]);
                Check(shown.Preview.Kelvin == 2700 && kelvin.Value == 2700 && !wheel.HasMarker, "warm white, also in the slider");
                kelvin.Value = 4300;
                Program.Pump();
                Check(shown.Preview.Kelvin == 4300 && ((TextBlock)part("CalibrationKelvinText")).Text == "4300 K", "white of the slider");
                Check(kelvin.ActualHeight > 180 && kelvin.ActualHeight > 5 * kelvin.ActualWidth, "upright: " + kelvin.ActualWidth + " x " + kelvin.ActualHeight);
                part("CalibrationCard").BringIntoView();
                Program.Pump();
                Program.Save(control, folder, "3-calibration-white");
                wheel.Pick(new Point(wheel.ActualWidth - 6, wheel.ActualHeight / 2));
                Check(shown.Preview.Kelvin == 0 && shown.Preview.IsCalibration && !shown.Preview.Color.Differs(ColorMath.FromHex(wheel.SelectedColor), 1e-6), "color of the wheel");
                Check(wheel.HasMarker && kelvin.Value == 4300, "the last white stays in the slider");
                Program.Pump();
                part("CalibrationCard").BringIntoView();
                Program.Pump();
                Program.Save(control, folder, "3-calibration-card");
                Program.SavePage(control, folder, "3-calibration");
                Program.Pump();
                plugin.StartGlowTest(true);
                control.IsCalibrating = false;
                control.IsCalibrating = true;
                Check(shown.Test == null || shown.Test.IsCancelled, "replaces a running test");
                var tabs = (TabControl)part("MainTabs");
                kelvin.Value = 4400;
                Program.Pump();
                Check(control.IsCalibrating, "goes on within the tab");
                tabs.SelectedItem = part("SettingsTab");
                Program.Pump();
                Check(shown.Preview == null && !control.IsCalibrating, "ends with the tab");
                tabs.SelectedItem = part("BridgeTab");
                Program.Pump();
                Check(shown.Preview == null && !control.IsCalibrating, "stays off after returning");
                control.IsCalibrating = true;
                Check(shown.Preview != null, "can be started again");
                window.Content = null;
                Program.Pump();
                Check(shown.Preview == null && !control.IsCalibrating, "ends with the page");
                plugin.Controller = null;
                window.Content = control;
                Program.Pump();
                Program.Pump();
                // One lamp is missing
                b.Silent = true;
                check();
                Check(control.HeadBridge == "Govee-Verbindungsproblem" && dot() == Partly && control.GoveeText == "1 von 2 Lampen erreichbar", "one lamp missing: " + control.HeadBridge + " " + control.GoveeText);
                Check(control.StatusText == "Nicht erreichbar: Rig rechts. Alle anderen Lichter werden weiter gesteuert.", "missing lamp is named: " + control.StatusText);
                Program.Save(control, folder, "3-lamp-missing");
                control.Lamps[1].Use = GoveeUse.Ignore;
                Program.Pump();
                Check(control.HeadBridge == "HUE/Govee verbunden" && control.Lamps[1].State == LinkState.Error, "a lamp that is ignored is no problem");
                control.Lamps[1].Use = GoveeUse.Control;

                // Everything is missing
                a.Silent = true;
                var bridge = new FakeBridge { Fail = HueError.Unreachable };
                var controller = new LightController(plugin.Settings, () => bridge, Path.Combine(folder, "connection.json"), null, (time, token) => Task.FromResult(0)) { Schedule = plugin.ActiveSimulation };
                plugin.ActiveSimulation.Enabled = true;
                var now = DateTime.UtcNow;
                for (var i = 0; i < 4; i++)
                {
                    now = now.AddSeconds(1);
                    controller.Game = new GameSnapshot { GameActive = true, OnTrack = true, TimeOfDay = 750, Utc = now };
                    controller.StepAsync(now, CancellationToken.None).Wait();
                }
                plugin.Controller = controller;
                check();
                Check(control.HeadBridge == "HUE/Govee-Verbindungsproblem" && dot() == Bad && control.StatusText == "Hue Bridge und Govee-Lampen sind nicht erreichbar. Prüfe dein Netzwerk.", "both missing: " + control.HeadBridge + " " + control.StatusText);
                Check(control.BridgeText == "Nicht erreichbar (192.168.1.20)" && !part("RoomCombo").IsEnabled, "bridge row: " + control.BridgeText);
                a.Silent = b.Silent = false;
                check();
                Check(control.HeadBridge == "HUE-Verbindungsproblem" && control.StatusText.EndsWith("Die Govee-Lichter werden weiter gesteuert."), "only the bridge is missing: " + control.StatusText);
                a.Silent = b.Silent = true;
                check();

                // Narrow, light theme, English
                foreach (var language in new[] { "en", "de-DE" })
                {
                    Loc.Activate(language);
                    foreach (var width in new[] { 412, 700, 1000 })
                    {
                        window.Width = width;
                        Program.Pump();
                        Program.Pump();
                        var name = language + " " + width + ": ";
                        Check(Program.HasWholeText((TextBlock)part("HeadBridgeText")), name + "state at the top is not cut off " + part("HeadBridgeText").ActualWidth);
                        foreach (var card in new[] { "ConnectionCard", "HueCard", "GoveeCard", "CalibrationCard" })
                        {
                            var right = part(card).TranslatePoint(new Point(part(card).ActualWidth - 16, 0), control).X;
                            foreach (var element in Program.Find<FrameworkElement>(part(card)).Where(e => e.IsVisible && (e is TextBlock || e is Button || e is CheckBox || e is ComboBox)))
                            {
                                Check(element.TranslatePoint(new Point(element.ActualWidth, 0), control).X < right + 1.5, name + card + " is too wide: " + element + " " + (element as TextBlock)?.Text);
                            }
                            Check(Program.Find<TextBlock>(part(card)).Where(t => t.IsVisible && t.Text.Length > 1 && t.TextWrapping == TextWrapping.NoWrap && !(t is ShortText)).All(t => Program.HasWholeText(t)), name + card + ": text cut off: "
                                + string.Join(", ", Program.Find<TextBlock>(part(card)).Where(t => t.IsVisible && t.Text.Length > 1 && t.TextWrapping == TextWrapping.NoWrap && !Program.HasWholeText(t)).Select(t => t.Text)));
                        }
                        Check(Program.Find<Slider>(part("CalibrationCard")).Where(s => s.IsVisible).All(s => s.Orientation == Orientation.Vertical || s.ActualWidth > 90) && Program.Find<ShortText>(part("CalibrationCard")).All(t => !t.IsShortened), name + "sliders are long enough, names are not cut off");
                        var circle = part("CalibrationWheel");
                        Check(circle.ActualWidth > 190 && Math.Abs(circle.ActualWidth - circle.ActualHeight) < 1, name + "size of the wheel " + circle.ActualWidth + " x " + circle.ActualHeight);
                        Program.CheckHints(control, name);
                        foreach (var info in new[] { LampPart.InfoUse, LampPart.InfoSpeed })
                        {
                            Check(cell(0, info).IsVisible == (row(0).Lines > 1) && !cell(1, info).IsVisible && (width != 412 || row(0).Lines > 1), name + "info symbols of the first lamp without headings");
                        }
                        Check(isAligned(1), name + "rows form columns");
                        Program.SavePage(control, folder, "3-missing-" + language + "-" + width);
                    }
                }
                Program.UseTheme(app, "BaseLight", "Orange");
                b.Silent = false;
                check();
                Program.Save(control, folder, "3-light");
                Program.UseTheme(app, "BaseDark", "Blue");
                a.Silent = false;
                plugin.Controller = null;

                // Popup with connected devices and without a result
                found.Bridges.Add(new BridgeInfo { Id = "B2", Ip = "192.168.1.30" });
                dialog = new DeviceDialog(control, plugin, found, false);
                dialog.Show();
                Program.Pump();
                Check(dialog.Items.All(i => !i.CanSelect) && string.Join(",", dialog.Items.Select(i => i.IsSelected)) == "True,False,True,True" && !dialog.OkButton.IsVisible && !dialog.AddressArea.IsVisible && (string)dialog.CancelButton.Content == "Schließen", "everything is connected");
                Program.Save(dialog, folder, "3-popup-connected");
                dialog.Close();
                dialog = new DeviceDialog(control, plugin, found, true);
                Check(dialog.Items[0].CanSelect && dialog.Items[0].IsSelected && dialog.Items[1].CanSelect && !dialog.Items[1].IsSelected, "a bridge that denies access can be paired again");
                dialog.Close();
                dialog = new DeviceDialog(control, new SimDaylight(), new DeviceSearch(), false);
                dialog.Show();
                Program.Pump();
                Check(dialog.Hint.Text.Contains("LAN Control") && dialog.Message.Text.StartsWith("Es wurde weder") && dialog.AddressArea.IsVisible, "nothing found: " + dialog.Hint.Text);
                Program.Save(dialog, folder, "3-popup-nothing");
                dialog.Close();
                dialog = new DeviceDialog(control, new SimDaylight(), new DeviceSearch { GoveeError = GoveeError.PortInUse }, false);
                Check(dialog.Hint.Text.Contains("4002"), "port in use");
                dialog.Close();

                // Remove
                Program.Click((Button)cell(1, LampPart.Remove));
                for (var i = 0; i < 4; i++) { Program.Pump(); }
                Check(plugin.Settings.GoveeLamps.Single() == lamps[0] && control.BridgeMessage == "Rig rechts entfernt." && control.Lamps.Count == 1 && lamps[0].IsControlled, "one lamp removed: " + control.BridgeMessage);
                Program.Click((Button)part("ForgetGovee"));
                for (var i = 0; i < 4; i++) { Program.Pump(); }
                Check(visible() == "ConnectionCard,HueCard" && plugin.Settings.GoveeLamps.Count == 0 && plugin.Settings.Enabled && control.ColorLights.Count == 1 && control.CalibrationLights.Count == 2 && control.BridgeMessage == "Govee-Lampen entfernt.", "Govee removed: " + visible() + " " + control.BridgeMessage);
                Program.Click((Button)part("ForgetBridge"));
                for (var i = 0; i < 4; i++) { Program.Pump(); }
                Check(visible() == "StartCard" && !plugin.Settings.Enabled && !plugin.Settings.IsPaired && control.HeadBridge == "Nicht verbunden", "bridge removed: " + visible() + " " + control.HeadBridge);

                CheckRoom(plugin, control, folder);
                window.Close();
                plugin.Govee.Dispose();
            }
        }

        /// <summary>Room with lights of every kind: which light is in which list.</summary>
        private static void CheckRoom(SimDaylight plugin, SettingsControl control, string folder)
        {
            TestRoom.Apply(plugin.Settings, "192.168.1.20");
            plugin.Settings.ColorEnabled = true;
            control.ShowRooms(new List<HueRoom> { TestRoom.Room() }, TestRoom.Lights());
            for (var i = 0; i < 4; i++) { Program.Pump(); }
            Func<IEnumerable<LightItem>, string> text = items => string.Join("|", items.Select(l => l.Name + ":" + l.Kind + (l.IsSelected ? "+" : "-")));
            Check(control.SelectedRoom.Room.Name == TestRoom.Name && text(control.Lights) == "Ambient Sim Left:Color+|Ambient Sim Right:Color+|Backlight Monitors:White+|Ceiling:White-|Desk Left:Dimming-|Desk Right:Dimming-", "lights of the room: " + text(control.Lights));
            Check(text(control.Plugs) == "Window Light:Switch+", "plugs of the room: " + text(control.Plugs));
            Check(text(control.ColorLights) == "Ambient Sim Left:Color+|Ambient Sim Right:Color+|Backlight Monitors:White+|Simrig Bias Light:Color+", "color control: " + text(control.ColorLights));
            Check(string.Join("|", control.CalibrationLights.Select(l => l.Name)) == "Ambient Sim Left|Ambient Sim Right|Backlight Monitors|Simrig Bias Light", "calibration: " + string.Join("|", control.CalibrationLights.Select(l => l.Name)));
            Program.CheckHints(control, "room: ");
            Program.SavePage(control, folder, "3-room");

            // A light that can only be dimmed is calibrated, but has no color.
            control.Lights.Single(l => l.Name == "Desk Left").IsSelected = true;
            for (var i = 0; i < 2; i++) { Program.Pump(); }
            Check(control.CalibrationLights.Any(l => l.Name == "Desk Left") && control.ColorLights.All(l => l.Name != "Desk Left"), "dimming only: calibration without color control");
            control.WholeRoom = true;
            for (var i = 0; i < 2; i++) { Program.Pump(); }
            Check(control.CalibrationLights.Count == 7 && control.ColorLights.Count == 5 && control.Lights.All(l => l.IsSelected && !l.CanSelect), "whole room: " + control.CalibrationLights.Count + " " + control.ColorLights.Count);
        }
    }
}
