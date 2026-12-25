using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SimHub.Plugins.UI;
using User.DayNightCycleHuePlugin.Hue;

namespace User.DayNightCycleHuePlugin
{
    public sealed class RoomItem
    {
        public HueRoom Room { get; set; }
        public string Name { get; set; }
    }

    /// <summary>Light or smart plug with a check box.</summary>
    public sealed class LightItem : NotifyBase
    {
        private readonly Action _changed;
        private bool _isSelected;

        /// <param name="changed">Called after a click; null if the item cannot be changed.</param>
        public LightItem(HueLight light, bool isSelected, Action changed)
        {
            Light = light;
            _isSelected = isSelected;
            _changed = changed;
        }

        public HueLight Light { get; private set; }

        /// <summary>What the light is capable of.</summary>
        public string KindText
        {
            get
            {
                switch (Light.Kind)
                {
                    case LightKind.Color: return Loc.T("Light_Color");
                    case LightKind.White: return Loc.F("Light_White", "from", Kelvin(Light.MirekMax.Value), "to", Kelvin(Light.MirekMin.Value));
                    default: return Loc.T("Light_Dimming");
                }
            }
        }

        private static double Kelvin(int mirek)
        {
            return Math.Round(ColorMath.Mirek(mirek) / 100) * 100;
        }

        public bool CanSelect { get { return _changed != null; } }

        public bool IsSelected
        {
            get { return _isSelected; }
            set { if (CanSelect && Set(ref _isSelected, value)) { _changed(); } }
        }
    }

    /// <summary>
    /// Settings page of the plugin. Tab 1: bridge, room and lights. Tab 2: times, brightness and timing.
    /// Tab 3: version and links.
    /// Every change applies immediately and is saved automatically.
    /// </summary>
    public partial class SettingsControl : UserControl, INotifyPropertyChanged
    {
        private const string GitHubUser = "TheLarsOfUs69";
        private const string GitHubProject = "github.com/" + GitHubUser + "/DayNightCycleHUE";

        private readonly DayNightCycleHUE _plugin;
        private readonly DispatcherTimer _timer;
        private readonly HashSet<SimSchedule> _hooked = new HashSet<SimSchedule>();

        private string _address;
        private string _statusText = "";
        private string _errorText = "";
        private string _liveText = "";
        private bool _isBusy;
        private bool _roomsLoaded;
        private bool _connectionFailed;
        private bool _isChecking;
        private DateTime _nextCheckUtc;
        private List<HueLight> _allLights = new List<HueLight>();
        private RoomItem _selectedRoom;
        /// <summary>Glow being tested and color being chosen, as in the Tag of their buttons; null if there is none.</summary>
        private string _colorTest;
        private string _chosenColor;
        private Func<string> _bridgeMessage = () => "";
        private CancellationTokenSource _cancel = new CancellationTokenSource();

        public event PropertyChangedEventHandler PropertyChanged;

        public SettingsControl(DayNightCycleHUE plugin)
        {
            _plugin = plugin;
            _address = Settings.BridgeIp;
            Rooms = new ObservableCollection<RoomItem>();
            Lights = new ObservableCollection<LightItem>();
            Plugs = new ObservableCollection<LightItem>();
            ColorLights = new ObservableCollection<LightItem>();
            FoundBridges = new ObservableCollection<string>();
            InitializeComponent();
            DataContext = this;

            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
            _timer.Tick += delegate { Refresh(); CheckConnection(); };
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            AddActionEditor();
            Refresh();
        }

        // ---------- Properties for the bindings ----------

        public PluginSettings Settings { get { return _plugin.Settings; } }
        public ObservableCollection<RoomItem> Rooms { get; private set; }
        public ObservableCollection<LightItem> Lights { get; private set; }
        public ObservableCollection<LightItem> Plugs { get; private set; }
        /// <summary>The controlled lights in the section for the color control.</summary>
        public ObservableCollection<LightItem> ColorLights { get; private set; }
        public IEnumerable<int> RepeatCounts { get { return Enumerable.Range(1, PluginSettings.MaxRepeatCount); } }
        public bool HasPlugs { get { return Plugs.Count > 0; } }
        public ObservableCollection<string> FoundBridges { get; private set; }

        public bool IsPluginEnabled
        {
            get { return Settings.Enabled; }
            set { _plugin.SetEnabled(value); Refresh(); }
        }

        /// <summary>Switching off is always possible.</summary>
        public bool CanSwitch { get { return Settings.Enabled || Settings.IsConfigured; } }

        public string Address
        {
            get { return _address; }
            set
            {
                if (value == null) { return; }
                _address = value.Trim();
                Raise();
                Raise(nameof(CanPair));
            }
        }

        public bool IsIdle { get { return !_isBusy; } }
        public bool CanPair { get { return !_isBusy && _address.Length > 0; } }
        public bool CanForget { get { return !_isBusy && Settings.IsPaired; } }
        public bool HasSeveralBridges { get { return FoundBridges.Count > 1; } }
        public bool HasRooms { get { return Settings.IsPaired && Rooms.Count > 0; } }
        public bool HasRoom { get { return _selectedRoom != null; } }
        public string BridgeMessage { get { return _bridgeMessage(); } }
        public string StatusText { get { return _statusText; } }
        public string ErrorText { get { return _errorText; } }
        public string LiveText { get { return _liveText; } }

        public string BridgeText
        {
            get
            {
                return Settings.IsPaired
                    ? Loc.F("Bridge_Paired", "name", Settings.BridgeName, "ip", Settings.BridgeIp)
                    : Loc.T("Bridge_NotPaired");
            }
        }

        public bool IsBridgeOk { get { return Settings.IsPaired && _roomsLoaded && !HasBridgeError; } }

        public bool HasBridgeError
        {
            get
            {
                var controller = _plugin.Controller;
                return Settings.IsPaired && (_connectionFailed || (controller != null && IsConnectionError(controller.LastError)));
            }
        }

        private CycleTest Test { get { return _plugin.Controller != null ? _plugin.Controller.Test : null; } }
        public bool IsTesting { get { return Test != null; } }
        public bool CanUseTest { get { return IsTesting || _plugin.CanStartTest; } }
        public string TestButtonText { get { return Loc.T(IsTesting ? "UI_Test_Cancel" : "UI_Test_Start"); } }

        private bool HasColorLight { get { return ColorLights.Any(l => l.IsSelected && l.Light.CanColor); } }
        public bool CanTestColor { get { return _colorTest != null || (HasColorLight && _plugin.Controller != null && Settings.IsConfigured); } }
        public string SunriseTestText { get { return ColorTestText("Sunrise"); } }
        public string SunsetTestText { get { return ColorTestText("Sunset"); } }
        public string MenuTestText { get { return ColorTestText("Menu"); } }

        private string ColorTestText(string glow)
        {
            return Loc.T(_colorTest == glow ? "UI_Test_Cancel" : "UI_Color_Test");
        }

        public double TestProgress
        {
            get { var test = Test; return test != null ? test.Progress : 0; }
        }

        public string TestText
        {
            get
            {
                var controller = _plugin.Controller;
                if (controller == null) { return ""; }
                var test = controller.Test;
                if (test != null)
                {
                    return Loc.F("Live_Test", "time", ClockTime.Format(test.TimeOfDay), "percent", Math.Round(controller.TargetBrightness ?? 0));
                }
                switch (controller.TestResult)
                {
                    case CycleTestResult.Completed: return Loc.T("UI_Test_Completed");
                    case CycleTestResult.Cancelled: return Loc.T("UI_Test_Cancelled");
                    case CycleTestResult.GameStarted: return Loc.T("UI_Test_GameStarted");
                    case CycleTestResult.Failed: return Loc.T("UI_Test_Failed");
                    default: return "";
                }
            }
        }

        public RoomItem SelectedRoom
        {
            get { return _selectedRoom; }
            set
            {
                // The drop-down list reports null while it is being filled.
                if (value == null || ReferenceEquals(value, _selectedRoom)) { return; }
                _selectedRoom = value;
                if (Settings.RoomId != value.Room.Id)
                {
                    Settings.SelectRoom(value.Room.Id, value.Room.Name);
                    _plugin.SettingsChanged();
                }
                ShowLights();
                Refresh();
            }
        }

        public bool WholeRoom
        {
            get { return Settings.WholeRoom; }
            set
            {
                if (!value && Settings.LightIds.Count == 0)
                {
                    // Start with all lights, so that single ones only have to be deselected.
                    Settings.LightIds = Lights.Select(l => l.Light.Id).ToList();
                }
                Settings.WholeRoom = value;
                ShowLights();
                _plugin.SettingsChanged();
                Refresh();
            }
        }

        public bool HasOtherLights { get { return !Settings.WholeRoom; } }

        public string AboutName { get { return DayNightCycleHUE.DisplayName; } }
        /// <summary>Version of the installed plugin; maintained in the project file.</summary>
        public string AboutVersion { get { return typeof(DayNightCycleHUE).Assembly.GetName().Version.ToString(3); } }
        public string ProfileText { get { return GitHubUser; } }
        public string ProjectText { get { return GitHubProject; } }
        public Uri ProfileUrl { get { return new Uri("https://github.com/" + GitHubUser); } }
        public Uri ProjectUrl { get { return new Uri("https://" + GitHubProject); } }

        // ---------- Lifecycle ----------

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_timer.IsEnabled) { return; }
            _cancel = new CancellationTokenSource();
            Loc.LanguageChanged += OnLanguageChanged;
            Settings.PropertyChanged += OnSettingChanged;
            Settings.Simulations.CollectionChanged += OnSimulationsChanged;
            HookSimulations();
            _timer.Start();
            Refresh();
            if (Settings.IsPaired && !_roomsLoaded) { RunAsync(LoadRoomsAsync); }
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _timer.Stop();
            _colorTest = null;
            ColorPopup.IsOpen = false;
            UpdatePreview();
            _cancel.Cancel();
            Loc.LanguageChanged -= OnLanguageChanged;
            Settings.PropertyChanged -= OnSettingChanged;
            Settings.Simulations.CollectionChanged -= OnSimulationsChanged;
            foreach (var s in _hooked) { s.PropertyChanged -= OnSimulationChanged; }
            _hooked.Clear();
        }

        private void OnSettingChanged(object sender, PropertyChangedEventArgs e)
        {
            // These are saved by the plugin itself.
            if (e.PropertyName != nameof(PluginSettings.Enabled)) { _plugin.RequestSave(); }
            switch (e.PropertyName)
            {
                case nameof(PluginSettings.ColorEnabled):
                    // Its button can no longer be clicked.
                    if (!Settings.ColorEnabled) { _colorTest = null; }
                    UpdatePreview();
                    break;
                case nameof(PluginSettings.SunriseGlowStartColor):
                case nameof(PluginSettings.SunsetGlowStartColor):
                case nameof(PluginSettings.SunriseGlowColor):
                case nameof(PluginSettings.SunsetGlowColor):
                case nameof(PluginSettings.MenuGlowColor):
                    UpdatePreview();
                    break;
            }
        }

        private void OnSimulationsChanged(object sender, EventArgs e)
        {
            HookSimulations();
        }

        private void HookSimulations()
        {
            foreach (var s in Settings.Simulations)
            {
                if (_hooked.Add(s)) { s.PropertyChanged += OnSimulationChanged; }
            }
        }

        private void OnSimulationChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(SimSchedule.Enabled)) { _plugin.SettingsChanged(); }
            else if (e.PropertyName != nameof(SimSchedule.IsActive)) { _plugin.RequestSave(); }
        }

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_roomsLoaded) { ShowRooms(Rooms.Select(r => r.Room).ToList(), _allLights); }
                Settings.RefreshTexts();
                AddActionEditor();
                Refresh();
            }));
        }

        /// <summary>SimHub's editor to assign a button; not available outside of SimHub.</summary>
        private void AddActionEditor()
        {
            if (_plugin.PluginManager == null) { return; }
            try { ActionEditorHost.Content = new ControlsEditor { ActionName = "DayNightCycleHUE.ToggleActive", FriendlyName = Loc.T("UI_Button_Toggle") }; }
            catch (Exception ex) { Log.Warn("Button editor not available: " + ex.Message); }
        }

        // ---------- Display ----------

        private void Refresh()
        {
            // The color test was ended by the plugin, e.g. because the bridge was removed.
            if (_plugin.Controller == null || _plugin.Controller.Preview == null) { _colorTest = null; }
            _statusText = BuildStatus();
            _errorText = BuildError();
            _liveText = BuildLive();
            RaiseAll();
        }

        private string BuildStatus()
        {
            if (!Settings.IsPaired) { return Loc.T("Status_NeedBridge"); }
            if (Settings.RoomId.Length == 0) { return Loc.T("Status_NeedRoom"); }
            if (!Settings.IsConfigured) { return Loc.T("Status_NeedLights"); }
            var controller = _plugin.Controller;
            if (IsTesting) { return Loc.T("Status_Test"); }
            if (controller != null && controller.Preview != null && controller.IsControlling && controller.Mode == ControlMode.NoGame) { return Loc.T("Status_Preview"); }
            if (!Settings.Enabled) { return Loc.T(controller != null && controller.IsControlling ? "Status_Restoring" : "Status_Off"); }
            if (controller == null) { return ""; }
            var active = _plugin.ActiveSimulation;
            if (active != null && !active.Enabled)
            {
                return controller.IsControlling ? Loc.T("Status_Restoring") : Loc.F("Status_SimulationOff", "name", active.Name);
            }
            var percent = Math.Round(controller.TargetBrightness ?? 0);
            switch (controller.Mode)
            {
                case ControlMode.Driving: return Loc.F("Status_Driving", "percent", percent);
                case ControlMode.Idle: return Loc.F("Status_Idle", "percent", percent);
                case ControlMode.NoTime: return Loc.F("Status_NoTime", "percent", percent);
                default: return Loc.T(controller.IsControlling ? "Status_Restoring" : "Status_NoGame");
            }
        }

        private string BuildError()
        {
            var controller = _plugin.Controller;
            return controller != null && controller.LastError.HasValue ? ErrorMessage(controller.LastError.Value) : "";
        }

        private static string ErrorMessage(HueError error)
        {
            return Loc.T("Error_" + error);
        }

        private string BuildLive()
        {
            var active = _plugin.ActiveSimulation;
            if (active == null) { return Loc.T("Live_NoSimulation"); }
            var controller = _plugin.Controller;
            var time = controller != null ? controller.Game.TimeOfDay : null;
            if (!time.HasValue) { return Loc.F("Live_NoTime", "name", active.Name); }
            var target = DaylightCurve.Target(time.Value, active, Settings.NightBrightness, Settings.DayBrightness, Settings.MinimumBrightness);
            return Loc.F("Live_Time", "name", active.Name, "time", ClockTime.Format(time.Value), "percent", Math.Round(target.Brightness));
        }

        private void ShowLights()
        {
            Lights.Clear();
            Plugs.Clear();
            ColorLights.Clear();
            if (_selectedRoom == null) { return; }
            foreach (var light in _allLights.Where(_selectedRoom.Room.Contains).OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                if (!light.CanDim) { Plugs.Add(new LightItem(light, Settings.PlugIds.Contains(light.Id), SaveSelection)); }
                // While the whole room is controlled, all lights are shown as selected.
                else if (Settings.WholeRoom) { Lights.Add(new LightItem(light, true, null)); }
                else { Lights.Add(new LightItem(light, Settings.LightIds.Contains(light.Id), SaveSelection)); }
            }
            ShowColorLights();
        }

        private void ShowColorLights()
        {
            ColorLights.Clear();
            foreach (var light in Lights.Where(l => l.IsSelected).Select(l => l.Light))
            {
                var capable = light.CanWhite || light.CanColor;
                ColorLights.Add(new LightItem(light, capable && !Settings.ColorExcludedIds.Contains(light.Id), capable ? SaveColorLights : (Action)null));
            }
            UpdatePreview();
        }

        private void SaveColorLights()
        {
            // Lights that are not controlled at the moment keep their setting.
            var others = Settings.ColorExcludedIds.Where(id => ColorLights.All(l => l.Light.Id != id));
            Settings.ColorExcludedIds = others.Concat(ColorLights.Where(l => l.CanSelect && !l.IsSelected).Select(l => l.Light.Id)).ToList();
            _plugin.RequestSave();
            UpdatePreview();
            Refresh();
        }

        private void SaveSelection()
        {
            if (!Settings.WholeRoom) { Settings.LightIds = Lights.Where(l => l.IsSelected).Select(l => l.Light.Id).ToList(); }
            Settings.PlugIds = Plugs.Where(p => p.IsSelected).Select(p => p.Light.Id).ToList();
            ShowColorLights();
            _plugin.SettingsChanged();
            Refresh();
        }

        private static string RoomText(RoomKind kind)
        {
            switch (kind)
            {
                case RoomKind.Zone: return "Room_Zone";
                case RoomKind.Group: return "Room_Group";
                case RoomKind.Entertainment: return "Room_Entertainment";
                default: return "Room_Room";
            }
        }

        internal void ShowRooms(List<HueRoom> rooms, List<HueLight> lights)
        {
            _allLights = lights;
            _selectedRoom = null;
            Rooms.Clear();
            foreach (var room in rooms.OrderBy(r => r.Kind).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                Rooms.Add(new RoomItem { Room = room, Name = Loc.F(RoomText(room.Kind), "name", room.Name) });
            }
            _roomsLoaded = true;
            _connectionFailed = false;
            _nextCheckUtc = DateTime.UtcNow.AddSeconds(30);
            _selectedRoom = Rooms.FirstOrDefault(r => r.Room.Id == Settings.RoomId);
            ShowLights();
            Refresh();
        }

        // ---------- Actions ----------

        /// <summary>Runs an action for the bridge; the buttons are disabled meanwhile and errors are shown.</summary>
        private async void RunAsync(Func<CancellationToken, Task> action)
        {
            if (_isBusy) { return; }
            _isBusy = true;
            RaiseAll();
            try { await action(_cancel.Token); }
            catch (OperationCanceledException) { SetMessage(() => ""); }
            catch (HueException ex)
            {
                var error = ex.Error;
                if (IsConnectionError(error)) { _connectionFailed = true; }
                Log.Warn("Bridge: " + ex.Message);
                SetMessage(() => ErrorMessage(error));
            }
            catch (Exception ex)
            {
                Log.Error("Bridge: " + ex);
                SetMessage(() => Loc.T("Error_Unexpected"));
            }
            _isBusy = false;
            Refresh();
        }

        private static bool IsConnectionError(HueError? error)
        {
            return error == HueError.Unreachable || error == HueError.Unauthorized || error == HueError.CertificateChanged;
        }

        /// <summary>Checks the connection every 30 seconds while the page is open.</summary>
        private async void CheckConnection()
        {
            if (_isBusy || _isChecking || !Settings.IsPaired || _plugin.Controller == null || DateTime.UtcNow < _nextCheckUtc) { return; }
            _isChecking = true;
            try
            {
                await _plugin.CheckBridgeAsync(_cancel.Token);
                _connectionFailed = false;
                // The first attempt to load the rooms may have failed.
                if (!_roomsLoaded) { RunAsync(LoadRoomsAsync); }
            }
            catch (OperationCanceledException) { }
            catch (HueException ex) { _connectionFailed = IsConnectionError(ex.Error); }
            catch (Exception ex) { Log.Warn("Connection check: " + ex.Message); }
            _nextCheckUtc = DateTime.UtcNow.AddSeconds(30);
            _isChecking = false;
        }

        private void SetMessage(Func<string> message)
        {
            _bridgeMessage = message;
            Raise(nameof(BridgeMessage));
        }

        private async Task LoadRoomsAsync(CancellationToken token)
        {
            var data = await _plugin.LoadRoomsAsync(token);
            ShowRooms(data.Item1, data.Item2);
            SetMessage(() => "");
        }

        private void Search_Click(object sender, RoutedEventArgs e)
        {
            RunAsync(async token =>
            {
                SetMessage(() => Loc.T("Bridge_Searching"));
                var bridges = await Task.Run(() => HueDiscovery.FindAsync(true, token), token);
                FoundBridges.Clear();
                foreach (var bridge in bridges) { FoundBridges.Add(bridge.Ip); }
                if (bridges.Count > 0) { Address = bridges[0].Ip; }
                SetMessage(() => Loc.T(bridges.Count == 0 ? "Bridge_NoneFound" : "Bridge_FoundHint"));
            });
        }

        private void Pair_Click(object sender, RoutedEventArgs e)
        {
            RunAsync(async token =>
            {
                SetMessage(() => Loc.T("Bridge_PressButton"));
                await _plugin.PairAsync(_address, token);
                await LoadRoomsAsync(token);
            });
        }

        private void Forget_Click(object sender, RoutedEventArgs e)
        {
            RunAsync(async token =>
            {
                await _plugin.ForgetBridgeAsync();
                ShowRooms(new List<HueRoom>(), new List<HueLight>());
                SetMessage(() => Loc.T("Bridge_Forgotten"));
            });
        }

        private void Reload_Click(object sender, RoutedEventArgs e)
        {
            RunAsync(LoadRoomsAsync);
        }

        private void Test_Click(object sender, RoutedEventArgs e)
        {
            var lights = Lights.Where(l => l.IsSelected).Select(l => l.Light).ToList();
            RunAsync(token => _plugin.IdentifyAsync(lights, token));
        }

        private void CycleTest_Click(object sender, RoutedEventArgs e)
        {
            if (IsTesting) { _plugin.CancelTest(); }
            else { _plugin.StartTest(); }
            Refresh();
        }

        // ---------- Colors ----------

        private void ColorField_Click(object sender, RoutedEventArgs e)
        {
            ColorPopup.PlacementTarget = (UIElement)sender;
            _chosenColor = (string)((FrameworkElement)sender).Tag;
            Wheel.SelectedColor = GlowColor(_chosenColor);
            ColorPopup.IsOpen = true;
            UpdatePreview();
        }

        private void Wheel_ColorPicked(object sender, EventArgs e)
        {
            var color = Wheel.SelectedColor;
            switch (_chosenColor)
            {
                case "SunriseStart": Settings.SunriseGlowStartColor = color; break;
                case "SunriseEnd": Settings.SunriseGlowColor = color; break;
                case "SunsetStart": Settings.SunsetGlowStartColor = color; break;
                case "SunsetEnd": Settings.SunsetGlowColor = color; break;
                case "Menu": Settings.MenuGlowColor = color; break;
            }
            UpdatePreview();
        }

        private string GlowColor(string field)
        {
            switch (field)
            {
                case "SunriseStart": return Settings.SunriseGlowStartColor;
                case "SunriseEnd": return Settings.SunriseGlowColor;
                case "SunsetStart": return Settings.SunsetGlowStartColor;
                case "SunsetEnd": return Settings.SunsetGlowColor;
                case "Menu": return Settings.MenuGlowColor;
                default: return null;
            }
        }

        private void ColorPopup_Closed(object sender, EventArgs e)
        {
            UpdatePreview();
        }

        /// <summary>Starts or ends the color test; the button of another glow changes to its test.</summary>
        private void ColorTest_Click(object sender, RoutedEventArgs e)
        {
            var glow = (string)((FrameworkElement)sender).Tag;
            _colorTest = _colorTest == glow ? null : glow;
            UpdatePreview();
            Refresh();
        }

        /// <summary>
        /// Shows the color of the open color wheel or else the running color test on the selected color lights;
        /// without both, they are restored. A test continues when the color wheel is closed.
        /// </summary>
        private void UpdatePreview()
        {
            var controller = _plugin.Controller;
            if (controller == null) { return; }
            if (!HasColorLight) { _colorTest = null; }
            controller.Preview = HasColorLight ? BuildPreview() : null;
        }

        private ColorPreview BuildPreview()
        {
            // The color being chosen is shown steadily, so that it can be judged.
            if (ColorPopup.IsOpen) { return new ColorPreview(ColorMath.FromHex(Wheel.SelectedColor), false, _chosenColor == "Menu"); }
            switch (_colorTest)
            {
                case "Sunrise": return new ColorPreview(ColorMath.FromHex(Settings.SunriseGlowStartColor), ColorMath.FromHex(Settings.SunriseGlowColor), false);
                case "Sunset": return new ColorPreview(ColorMath.FromHex(Settings.SunsetGlowStartColor), ColorMath.FromHex(Settings.SunsetGlowColor), true);
                case "Menu": return new ColorPreview(ColorMath.FromHex(Settings.MenuGlowColor), true, true);
                default: return null;
            }
        }
        private void ResetColors_Click(object sender, RoutedEventArgs e)
        {
            Settings.ResetColors();
        }

        private void ResetSimulation_Click(object sender, RoutedEventArgs e)
        {
            var entry = ((FrameworkElement)sender).DataContext as SimSchedule;
            if (entry != null) { entry.Reset(); }
        }

        private void RemoveSimulation_Click(object sender, RoutedEventArgs e)
        {
            var entry = ((FrameworkElement)sender).DataContext as SimSchedule;
            if (entry != null) { _plugin.RemoveSimulation(entry); }
        }

        private void Link_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
        {
            e.Handled = true;
            // SimHub may run with administrator rights; the Explorer opens the browser without them.
            try { using (System.Diagnostics.Process.Start("explorer.exe", "\"" + e.Uri.AbsoluteUri + "\"")) { } }
            catch (Exception ex) { Log.Warn("Link could not be opened: " + ex.Message); }
        }

        private void ApplyOnEnter(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) { return; }
            var binding = ((TextBox)sender).GetBindingExpression(TextBox.TextProperty);
            if (binding != null) { binding.UpdateSource(); }
        }

        private void Raise([CallerMemberName] string propertyName = null)
        {
            var handler = PropertyChanged;
            if (handler != null) { handler(this, new PropertyChangedEventArgs(propertyName)); }
        }

        private void RaiseAll()
        {
            foreach (var name in new[]
            {
                nameof(IsPluginEnabled), nameof(CanSwitch), nameof(IsIdle), nameof(CanPair), nameof(CanForget),
                nameof(HasSeveralBridges), nameof(HasRooms), nameof(HasRoom), nameof(BridgeMessage), nameof(BridgeText),
                nameof(StatusText), nameof(ErrorText), nameof(LiveText), nameof(SelectedRoom), nameof(WholeRoom),
                nameof(IsBridgeOk), nameof(HasBridgeError), nameof(IsTesting), nameof(CanUseTest), nameof(TestButtonText),
                nameof(TestProgress), nameof(TestText), nameof(HasPlugs), nameof(HasOtherLights), nameof(CanTestColor), nameof(SunriseTestText), nameof(SunsetTestText), nameof(MenuTestText)
            })
            {
                Raise(name);
            }
        }
    }
}
