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
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SimHub.Plugins.UI;
using User.SimDaylightPlugin.Hue;

namespace User.SimDaylightPlugin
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
        private const string GitHubProject = "github.com/" + GitHubUser + "/SimDaylight";

        private const string NoValue = "--";
        private const string NoTime = "--:--";
        /// <summary>A little longer than the distance of two steps of the test, so that the marker does not stop in between.</summary>
        private static readonly Duration MarkerDuration = new Duration(TimeSpan.FromSeconds(1.2));
        /// <summary>Minutes; the test advances 8 per second.</summary>
        private const double MaxMarkerStep = 30;

        private readonly SimDaylight _plugin;
        private readonly DispatcherTimer _timer;
        private readonly HashSet<SimSchedule> _hooked = new HashSet<SimSchedule>();

        private string _address;
        private string _statusText = "";
        private string _errorText = "";
        private bool _isBusy;
        private bool _roomsLoaded;
        private bool _connectionFailed;
        private bool _isChecking;
        private DateTime _nextCheckUtc;
        private List<HueLight> _allLights = new List<HueLight>();
        private RoomItem _selectedRoom;
        private SimSchedule _selectedSimulation;
        private SimSchedule _lastActive;
        /// <summary>Time the marker in the chart is moving to; negative if it is hidden.</summary>
        private double _markerTime = -1;
        private SimSchedule _markerSchedule;
        /// <summary>The menu glow is being tested.</summary>
        private bool _menuTest;
        /// <summary>Color being chosen, as in the Tag of its button.</summary>
        private string _chosenColor;
        private Func<string> _bridgeMessage = () => "";
        private CancellationTokenSource _cancel = new CancellationTokenSource();

        public event PropertyChangedEventHandler PropertyChanged;

        public SettingsControl(SimDaylight plugin)
        {
            _plugin = plugin;
            _address = Settings.BridgeIp;
            Rooms = new ObservableCollection<RoomItem>();
            Lights = new ObservableCollection<LightItem>();
            Plugs = new ObservableCollection<LightItem>();
            ColorLights = new ObservableCollection<LightItem>();
            FoundBridges = new ObservableCollection<string>();
            ReleaseNotes = ReleaseNote.Load(typeof(SimDaylight).Assembly, "changelog.md", AboutVersion);
            InitializeComponent();
            DataContext = this;
            // The bridge is only set up once, but without it, the settings have no effect.
            MainTabs.SelectedItem = Settings.IsPaired ? SettingsTab : BridgeTab;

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

        public string EnabledText { get { return Loc.T(Settings.Enabled ? "UI_Enabled" : "UI_Disabled"); } }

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

        // ---------- Overview at the top ----------

        public string HeadBridge
        {
            get
            {
                if (!Settings.IsPaired) { return Loc.T("Head_NotPaired"); }
                return Loc.T(HasBridgeError ? "Head_BridgeError" : IsBridgeOk ? "Head_Connected" : "Head_Connecting");
            }
        }

        public string HeadSimulation { get { return _plugin.ActiveSimulation != null ? _plugin.ActiveSimulation.Name : NoValue; } }
        public string HeadTime { get { return CurrentTime.HasValue ? ClockTime.Format(CurrentTime.Value) : NoTime; } }
        /// <summary>Highest brightness of the controlled lights.</summary>
        public string HeadPercent { get; private set; } = NoValue;
        /// <summary>Color shown by the color lights; null if the plugin does not control it.</summary>
        public Brush HeadColor { get; private set; }

        /// <summary>Time in the running test or else in the simulation.</summary>
        private double? CurrentTime
        {
            get
            {
                var test = Test;
                if (test != null) { return test.TimeOfDay; }
                return _plugin.Controller != null && _plugin.ActiveSimulation != null ? _plugin.Controller.Game.TimeOfDay : null;
            }
        }

        /// <summary>What the lights show at the moment.</summary>
        private void UpdateHead()
        {
            var controller = _plugin.Controller;
            var isControlling = controller != null && controller.IsControlling;
            var brightness = isControlling ? controller.HighestBrightness : null;
            HeadPercent = brightness.HasValue ? Math.Round(brightness.Value) + " %" : NoValue;

            // An open color picker and the test of the menu glow override the control.
            var preview = isControlling ? controller.Preview : null;
            var test = Test;
            var schedule = test != null ? test.Schedule : _plugin.ActiveSimulation;
            Xy? color = null;
            if (preview != null) { color = preview.Color; }
            else if (brightness > 0 && schedule != null && Settings.ColorEnabled && schedule.UseColor)
            {
                var time = CurrentTime;
                var isDriving = time.HasValue && (test != null || controller.Mode == ControlMode.Driving);
                color = isDriving ? ColorCurve.TargetAt(time.Value, schedule, Settings).Color
                    : Settings.MenuGlow ? ColorMath.FromHex(Settings.MenuGlowColor) : ColorMath.FromKelvin(Settings.IdleKelvin);
            }
            HeadColor = color.HasValue ? new SolidColorBrush(DayLayer.ScreenColor(color.Value)) : null;
        }

        // ---------- Simulations ----------

        /// <summary>The simulation whose times are shown; independent of the active one.</summary>
        public SimSchedule SelectedSimulation
        {
            get { return _selectedSimulation; }
            set
            {
                // The list reports null while an entry is being removed.
                if (value == null || ReferenceEquals(value, _selectedSimulation)) { return; }
                _selectedSimulation = value;
                Raise();
                Raise(nameof(HasSimulation));
                UpdateMarker();
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ShowSelection));
            }
        }

        public bool HasSimulation { get { return _selectedSimulation != null; } }

        /// <summary>Follows a change of the active simulation; otherwise, the selection of the user stays.</summary>
        private void UpdateSelection()
        {
            var active = _plugin.ActiveSimulation;
            var changed = !ReferenceEquals(active, _lastActive);
            _lastActive = active;
            if (!changed && _selectedSimulation != null && Settings.Simulations.Contains(_selectedSimulation)) { return; }
            var next = active != null && Settings.Simulations.Contains(active) ? active : Settings.Simulations.FirstOrDefault();
            if (next != null) { SelectedSimulation = next; }
            else if (_selectedSimulation != null)
            {
                _selectedSimulation = null;
                Raise(nameof(SelectedSimulation));
                Raise(nameof(HasSimulation));
            }
        }

        /// <summary>Moves the marker smoothly to the current time; it is only shown for the simulation the time belongs to.</summary>
        private void UpdateMarker()
        {
            var test = Test;
            var schedule = test != null ? test.Schedule : _plugin.ActiveSimulation;
            var time = CurrentTime;
            var next = time.HasValue && schedule != null && ReferenceEquals(schedule, _selectedSimulation) ? time.Value : -1;
            var step = next - _markerTime;
            if (Math.Abs(step) < 0.01 && ReferenceEquals(schedule, _markerSchedule)) { return; }
            // Jumps (another simulation, midnight, the night that is cut short) are shown at once.
            var smooth = next >= 0 && _markerTime >= 0 && step > 0 && step <= MaxMarkerStep && ReferenceEquals(schedule, _markerSchedule);
            _markerTime = next;
            _markerSchedule = schedule;
            if (smooth) { Marker.BeginAnimation(DayMarker.TimeProperty, new DoubleAnimation(next, MarkerDuration)); }
            else
            {
                Marker.BeginAnimation(DayMarker.TimeProperty, null);
                Marker.Time = next;
            }
        }

        /// <summary>Scrolls only the list to the selected entry; ScrollIntoView would move the whole page.</summary>
        private void ShowSelection()
        {
            var item = _selectedSimulation != null ? SimulationList.ItemContainerGenerator.ContainerFromItem(_selectedSimulation) as FrameworkElement : null;
            var viewer = ListViewer;
            if (item == null || viewer == null || !viewer.IsAncestorOf(item)) { return; }
            var top = item.TranslatePoint(new Point(), viewer).Y;
            var bottom = top + item.ActualHeight - viewer.ViewportHeight;
            if (top < 0) { viewer.ScrollToVerticalOffset(viewer.VerticalOffset + top); }
            else if (bottom > 0) { viewer.ScrollToVerticalOffset(viewer.VerticalOffset + bottom); }
        }

        /// <summary>The selected entry stays visible when the list moves above the details or back.</summary>
        private void SimulationList_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (e.WidthChanged) { Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ShowSelection)); }
        }

        private ScrollViewer ListViewer
        {
            get { return VisualTreeHelper.GetChildrenCount(SimulationList) > 0 ? VisualTreeHelper.GetChild(SimulationList, 0) as ScrollViewer : null; }
        }

        /// <summary>The list only uses the mouse wheel while it can scroll; otherwise, the page scrolls.</summary>
        private void SimulationList_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            var viewer = ListViewer;
            var canScroll = viewer != null && (e.Delta > 0 ? viewer.VerticalOffset > 0 : viewer.VerticalOffset < viewer.ScrollableHeight);
            if (canScroll) { return; }
            e.Handled = true;
            ((UIElement)SimulationList.Parent).RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
        }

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

        /// <summary>The running test; null as soon as it is cancelled.</summary>
        private LightTest Test
        {
            get
            {
                var test = _plugin.Controller != null ? _plugin.Controller.Test : null;
                return test != null && !test.IsCancelled ? test : null;
            }
        }

        /// <summary>The day-night cycle test is running.</summary>
        public bool IsTesting { get { return Test is CycleTest; } }
        public bool CanUseTest { get { return IsTesting || _plugin.CanStartTest; } }
        public string TestButtonText { get { return Loc.T(IsTesting ? "UI_Test_Cancel" : "UI_Test_Start"); } }

        private bool HasColorLight { get { return ColorLights.Any(l => l.IsSelected && l.Light.CanColor); } }
        public bool CanTestMenu { get { return Settings.MenuGlow && (_menuTest || HasColorLight && _plugin.Controller != null && Settings.IsConfigured); } }
        /// <summary>The tests belong to the glow: without it, the day-night cycle test shows the course.</summary>
        public bool CanTestSunrise { get { return Settings.SunriseGlow && CanTestGlow; } }
        public bool CanTestSunset { get { return Settings.SunsetGlow && CanTestGlow; } }
        /// <summary>For the headings above both rows.</summary>
        public bool HasSunGlow { get { return Settings.SunriseGlow || Settings.SunsetGlow; } }
        private bool CanTestGlow { get { return _plugin.Controller != null && Settings.IsConfigured && _plugin.ActiveSimulation != null; } }
        public string SunriseTestText { get { return TestCaption(IsGlowTest(false)); } }
        public string SunsetTestText { get { return TestCaption(IsGlowTest(true)); } }
        public string MenuTestText { get { return TestCaption(_menuTest); } }

        private static string TestCaption(bool isRunning)
        {
            return Loc.T(isRunning ? "UI_Test_Cancel" : "UI_Color_Test");
        }

        private bool IsGlowTest(bool sunset)
        {
            var test = Test as GlowTest;
            return test != null && test.IsSunset == sunset;
        }

        private void CancelGlowTest()
        {
            if (Test is GlowTest) { _plugin.CancelTest(); }
        }

        public double TestProgress
        {
            get { var test = Test as CycleTest; return test != null ? test.Progress : 0; }
        }

        /// <summary>Time and brightness of the test; placeholders before the start.</summary>
        public string TestText
        {
            get { return (IsTesting ? HeadTime : NoTime) + "  \u00B7  " + (IsTesting && HeadPercent != NoValue ? HeadPercent : NoValue + " %"); }
        }

        /// <summary>How the last test ended.</summary>
        public string TestResultText
        {
            get
            {
                var controller = _plugin.Controller;
                if (controller == null) { return ""; }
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

        public string AboutName { get { return SimDaylight.DisplayName; } }
        /// <summary>Version of the installed plugin; maintained in the project file.</summary>
        public string AboutVersion { get { return typeof(SimDaylight).Assembly.GetName().Version.ToString(3); } }
        public IList<ReleaseNote> ReleaseNotes { get; private set; }
        public string ProfileText { get { return GitHubUser; } }
        public string ProjectText { get { return GitHubProject; } }
        public Uri ProfileUrl { get { return new Uri("https://github.com/" + GitHubUser); } }
        public Uri ProjectUrl { get { return new Uri("https://" + GitHubProject); } }
        public Uri LicenseUrl { get { return new Uri("https://" + GitHubProject + "/blob/main/LICENSE.md"); } }

        // ---------- Update ----------

        public UpdateState UpdateState { get { return _plugin.Updates.State; } }
        public string UpdateText { get { return Loc.T(UpdateState == UpdateState.Failed ? "UI_Update_CheckFailed" : "UI_Update_Available"); } }
        public string UpdateHint
        {
            get
            {
                switch (UpdateState)
                {
                    case UpdateState.Available: return Loc.T("UI_Update_AvailableHint");
                    case UpdateState.Failed: return Loc.F("UI_Update_CheckFailedHint", "error", _plugin.Updates.Error);
                    default: return Loc.T("UI_Update_Current");
                }
            }
        }
        public bool CanUpdate { get { return !_plugin.Updates.IsChecking; } }

        private async void Update_Click(object sender, RoutedEventArgs e)
        {
            var updates = _plugin.Updates;
            if (updates.State == UpdateState.Failed)
            {
                var check = updates.CheckAsync();
                Refresh();
                await check;
                Refresh();
            }
            else if (updates.State == UpdateState.Available)
            {
                UpdateFlow.Run(this, updates, new UpdateTexts
                {
                    Title = Loc.T("UI_Update_Title"), Offer = Loc.T("UI_Update_Offer"), Downloading = Loc.T("UI_Update_Downloading"), DownloadFailed = Loc.T("UI_Update_DownloadFailed"),
                    ReadyTitle = Loc.T("UI_Update_ReadyTitle"), Ready = Loc.T("UI_Update_Ready"), InstallFailed = Loc.T("UI_Update_InstallFailed"), RestartFailed = Loc.T("UI_Update_RestartFailed"),
                    Ok = Loc.T("UI_Update_Ok"), Cancel = Loc.T("UI_Update_Cancel")
                }, AppDomain.CurrentDomain.BaseDirectory);
            }
        }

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
            _menuTest = false;
            CancelGlowTest();
            ColorPopup.IsOpen = false;
            UpdatePreview();
            _cancel.Cancel();
            Loc.LanguageChanged -= OnLanguageChanged;
            Settings.PropertyChanged -= OnSettingChanged;
            Settings.Simulations.CollectionChanged -= OnSimulationsChanged;
            foreach (var s in _hooked) { s.PropertyChanged -= OnSimulationChanged; }
            _hooked.Clear();
            // A running animation would keep on drawing.
            Marker.BeginAnimation(DayMarker.TimeProperty, null);
            _markerTime = -1;
        }

        private void OnSettingChanged(object sender, PropertyChangedEventArgs e)
        {
            // These are saved by the plugin itself.
            if (e.PropertyName != nameof(PluginSettings.Enabled)) { _plugin.RequestSave(); }
            switch (e.PropertyName)
            {
                case nameof(PluginSettings.ColorEnabled):
                    // The buttons can no longer be clicked.
                    if (!Settings.ColorEnabled)
                    {
                        _menuTest = false;
                        CancelGlowTest();
                    }
                    UpdatePreview();
                    break;
                case nameof(PluginSettings.SunriseGlow):
                    if (!Settings.SunriseGlow) { EndGlow("Sunrise", IsGlowTest(false)); }
                    Refresh();
                    break;
                case nameof(PluginSettings.SunsetGlow):
                    if (!Settings.SunsetGlow) { EndGlow("Sunset", IsGlowTest(true)); }
                    Refresh();
                    break;
                case nameof(PluginSettings.MenuGlow):
                    if (!Settings.MenuGlow)
                    {
                        _menuTest = false;
                        EndGlow("Menu", false);
                    }
                    Refresh();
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

        /// <summary>A glow has been switched off: its row can no longer be used.</summary>
        private void EndGlow(string glow, bool isTested)
        {
            if (isTested) { _plugin.CancelTest(); }
            if (ColorPopup.IsOpen && _chosenColor.StartsWith(glow, StringComparison.Ordinal)) { ColorPopup.IsOpen = false; }
            UpdatePreview();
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
                HeadStatus.MeasureAgain();
                AddActionEditor();
                Refresh();
            }));
        }

        /// <summary>SimHub's editor to assign a button; not available outside of SimHub.</summary>
        private void AddActionEditor()
        {
            if (_plugin.PluginManager == null) { return; }
            try { ActionEditorHost.Content = new ControlsEditor { ActionName = "SimDaylight.ToggleActive", FriendlyName = Loc.T("UI_Button_Toggle") }; }
            catch (Exception ex) { Log.Warn("Button editor not available: " + ex.Message); }
        }

        // ---------- Display ----------

        private void Refresh()
        {
            // The color test was ended by the plugin, e.g. because the bridge was removed.
            if (_plugin.Controller == null || _plugin.Controller.Preview == null) { _menuTest = false; }
            _statusText = BuildStatus();
            _errorText = BuildError();
            UpdateSelection();
            UpdateHead();
            UpdateMarker();
            RaiseAll();
        }

        private string BuildStatus()
        {
            if (!Settings.IsPaired) { return Loc.T("Status_NeedBridge"); }
            if (Settings.RoomId.Length == 0) { return Loc.T("Status_NeedRoom"); }
            if (!Settings.IsConfigured) { return Loc.T("Status_NeedLights"); }
            var controller = _plugin.Controller;
            if (IsTesting) { return Loc.T("Status_Test"); }
            if (IsGlowTest(false)) { return Loc.T("Status_TestSunrise"); }
            if (IsGlowTest(true)) { return Loc.T("Status_TestSunset"); }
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
                case ControlMode.Driving: return Loc.T("Status_Driving");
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

        /// <summary>An empty field shows the address of the paired bridge again, as this one still applies.</summary>
        private void Address_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (_address.Length == 0 && Settings.IsPaired && !(e.NewFocus is ContextMenu) && !(e.NewFocus is MenuItem)) { Address = Settings.BridgeIp; }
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
            else
            {
                _plugin.StartTest();
                SelectedSimulation = _plugin.ActiveSimulation;
            }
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

        /// <summary>Starts or ends the test of a glow; it replaces the one of another glow.</summary>
        private void ColorTest_Click(object sender, RoutedEventArgs e)
        {
            var glow = (string)((FrameworkElement)sender).Tag;
            if (glow == "Menu")
            {
                _menuTest = !_menuTest;
                if (_menuTest) { CancelGlowTest(); }
            }
            else
            {
                var sunset = glow == "Sunset";
                _menuTest = false;
                if (IsGlowTest(sunset)) { _plugin.CancelTest(); }
                else
                {
                    _plugin.StartGlowTest(sunset);
                    SelectedSimulation = _plugin.ActiveSimulation;
                }
            }
            UpdatePreview();
            Refresh();
        }

        /// <summary>
        /// Shows the color of the open color wheel or else the menu glow being tested on the selected color lights;
        /// without both, they are restored. A test continues when the color wheel is closed.
        /// </summary>
        private void UpdatePreview()
        {
            var controller = _plugin.Controller;
            if (controller == null) { return; }
            if (!HasColorLight) { _menuTest = false; }
            controller.Preview = HasColorLight ? BuildPreview() : null;
        }

        private ColorPreview BuildPreview()
        {
            // The color being chosen is shown steadily, so that it can be judged.
            if (ColorPopup.IsOpen) { return new ColorPreview(ColorMath.FromHex(Wheel.SelectedColor), _chosenColor == "Menu"); }
            return _menuTest ? new ColorPreview(ColorMath.FromHex(Settings.MenuGlowColor), true) : null;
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
            if (entry == null) { return; }
            _plugin.RemoveSimulation(entry);
            // The active simulation is added again as a new entry.
            UpdateSelection();
        }

        private void Export_Click(object sender, RoutedEventArgs e)
        {
            Transfer.Export(this, _plugin, _selectedSimulation, AboutVersion);
        }

        private void Import_Click(object sender, RoutedEventArgs e)
        {
            var imported = Transfer.Import(this, _plugin, AboutVersion);
            if (imported != null) { SelectedSimulation = imported; }
            Refresh();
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
                nameof(UpdateState), nameof(UpdateText), nameof(UpdateHint), nameof(CanUpdate), nameof(IsPluginEnabled), nameof(EnabledText), nameof(CanSwitch), nameof(IsIdle), nameof(CanPair), nameof(CanForget),
                nameof(HasSeveralBridges), nameof(HasRooms), nameof(HasRoom), nameof(BridgeMessage), nameof(BridgeText),
                nameof(StatusText), nameof(ErrorText), nameof(HeadBridge), nameof(HeadSimulation), nameof(HeadTime), nameof(HeadPercent), nameof(HeadColor), nameof(SelectedRoom), nameof(WholeRoom),
                nameof(IsBridgeOk), nameof(HasBridgeError), nameof(IsTesting), nameof(CanUseTest), nameof(TestButtonText),
                nameof(TestProgress), nameof(TestText), nameof(TestResultText), nameof(HasPlugs), nameof(HasOtherLights), nameof(CanTestMenu), nameof(CanTestSunrise), nameof(CanTestSunset), nameof(HasSunGlow), nameof(SunriseTestText), nameof(SunsetTestText), nameof(MenuTestText)
            })
            {
                Raise(name);
            }
        }
    }
}
