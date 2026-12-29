using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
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

                // Name and speed
                Program.Click(Program.Find<Button>(part("GoveeCard")).First(x => (string)x.ToolTip == Loc.T("UI_Govee_Edit")));
                Program.Pump();
                var box = (TextBox)part("LampName");
                var speed = (ListBox)part("LampSpeed");
                Check(speed.SelectedIndex == 1 && box.Text == "", "normal speed, no name at first");
                box.Text = "Rig links";
                speed.SelectedIndex = 0;
                Program.Pump();
                Program.Save(part("LampPanel"), folder, "3-popup-lamp");
                ((System.Windows.Controls.Primitives.Popup)control.FindName("LampPopup")).IsOpen = false;
                Program.Pump();
                var lamps = plugin.Settings.GoveeLamps;
                Check(lamps[0].Name == "Rig links" && lamps[0].Speed == GoveeSpeed.Slow && lamps[1].Speed == GoveeSpeed.Normal && control.ColorLights[0].Name == "Rig links", "name and speed saved: " + lamps[0].Speed);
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
                Check(control.ColorLights.Count == 4 && control.ColorLights[0].Light != null && control.ColorLights[2].Lamp != null, "Hue and Govee in the color control");
                Program.Save(control, folder, "3-both");

                // One lamp is missing
                b.Silent = true;
                check();
                Check(control.HeadBridge == "Govee-Verbindungsproblem" && dot() == Partly && control.GoveeText == "1 von 2 Lampen erreichbar", "one lamp missing: " + control.HeadBridge + " " + control.GoveeText);
                Check(control.StatusText == "Nicht erreichbar: Rig rechts. Alle anderen Lichter werden weiter gesteuert.", "missing lamp is named: " + control.StatusText);
                Program.Save(control, folder, "3-lamp-missing");
                control.Lamps[1].IsSelected = false;
                Program.Pump();
                Check(control.HeadBridge == "HUE/Govee verbunden" && control.Lamps[1].Problem.Length > 0, "a lamp that is not ticked is no problem");
                control.Lamps[1].IsSelected = true;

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
                        foreach (var card in new[] { "ConnectionCard", "HueCard", "GoveeCard" })
                        {
                            var right = part(card).TranslatePoint(new Point(part(card).ActualWidth - 16, 0), control).X;
                            foreach (var element in Program.Find<FrameworkElement>(part(card)).Where(e => e.IsVisible && (e is TextBlock || e is Button || e is CheckBox || e is ComboBox)))
                            {
                                Check(element.TranslatePoint(new Point(element.ActualWidth, 0), control).X < right + 1.5, name + card + " is too wide: " + element + " " + (element as TextBlock)?.Text);
                            }
                            Check(Program.Find<TextBlock>(part(card)).Where(t => t.IsVisible && t.Text.Length > 1 && t.TextWrapping == TextWrapping.NoWrap && !(t is ShortText)).All(t => Program.HasWholeText(t)), name + card + ": text cut off: "
                                + string.Join(", ", Program.Find<TextBlock>(part(card)).Where(t => t.IsVisible && t.Text.Length > 1 && t.TextWrapping == TextWrapping.NoWrap && !Program.HasWholeText(t)).Select(t => t.Text)));
                        }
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
                Program.Click((Button)part("ForgetGovee"));
                for (var i = 0; i < 4; i++) { Program.Pump(); }
                Check(visible() == "ConnectionCard,HueCard" && plugin.Settings.GoveeLamps.Count == 0 && plugin.Settings.Enabled && control.ColorLights.Count == 2 && control.BridgeMessage == "Govee-Lampen entfernt.", "Govee removed: " + visible() + " " + control.BridgeMessage);
                Program.Click((Button)part("ForgetBridge"));
                for (var i = 0; i < 4; i++) { Program.Pump(); }
                Check(visible() == "StartCard" && !plugin.Settings.Enabled && !plugin.Settings.IsPaired && control.HeadBridge == "Nicht verbunden", "bridge removed: " + visible() + " " + control.HeadBridge);
                window.Close();
                plugin.Govee.Dispose();
            }
        }
    }
}
