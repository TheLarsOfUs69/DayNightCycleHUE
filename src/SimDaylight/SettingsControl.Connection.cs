using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using User.SimDaylightPlugin.Govee;
using User.SimDaylightPlugin.Hue;

namespace User.SimDaylightPlugin
{
    /// <summary>State of a system or of both together; the name is used by the styles of the page.</summary>
    public enum LinkState
    {
        /// <summary>Not connected.</summary>
        None,
        /// <summary>Not known yet.</summary>
        Connecting,
        Ok,
        /// <summary>Single lights are missing.</summary>
        Partly,
        /// <summary>The whole system is missing.</summary>
        Error
    }

    /// <summary>Row of a connected Govee light.</summary>
    public sealed class LampItem : NotifyBase
    {
        private readonly Action _changed;
        private readonly Action _save;
        private bool? _isReachable;
        private bool _isEditing;
        private string _newName = "";

        /// <param name="changed">The light is used in another way.</param>
        /// <param name="save">Another setting has changed.</param>
        public LampItem(GoveeLamp lamp, bool isFirst, Action changed, Action save)
        {
            Lamp = lamp;
            IsFirst = isFirst;
            _changed = changed;
            _save = save;
        }

        public GoveeLamp Lamp { get; private set; }
        /// <summary>Its row also has the headings.</summary>
        public bool IsFirst { get; private set; }

        public GoveeSpeed Speed
        {
            get { return Lamp.Speed; }
            set
            {
                Lamp.Speed = value;
                Raise(nameof(Speed));
                _save();
            }
        }

        /// <summary>The name is being changed in its row.</summary>
        public bool IsEditing { get { return _isEditing; } private set { Set(ref _isEditing, value); } }
        public string NewName { get { return _newName; } set { Set(ref _newName, value ?? ""); } }

        public void BeginRename()
        {
            NewName = Lamp.DisplayName;
            IsEditing = true;
        }

        /// <summary>An empty field results in the default name.</summary>
        public void EndRename(bool apply)
        {
            if (apply)
            {
                var name = _newName.Trim();
                Lamp.Name = name == Lamp.DefaultName ? "" : name;
                Raise(nameof(NameHint));
            }
            IsEditing = false;
        }

        /// <summary>The whole name, and the model if it is not contained.</summary>
        public string NameHint { get { return Lamp.DisplayName == Lamp.DefaultName ? Lamp.DefaultName : Lamp.DisplayName + "\n" + Lamp.DefaultName; } }

        public GoveeUse Use
        {
            get { return Lamp.Use; }
            set
            {
                if (Lamp.Use == value) { return; }
                Lamp.Use = value;
                Raise(nameof(Use));
                Raise(nameof(IsControlled));
                _changed();
            }
        }

        public bool IsControlled { get { return Lamp.IsControlled; } }

        /// <summary>Null as long as it is not known.</summary>
        public bool? IsReachable
        {
            get { return _isReachable; }
            set
            {
                if (_isReachable == value) { return; }
                _isReachable = value;
                Raise(nameof(IsReachable));
                Raise(nameof(CanFlash));
                Raise(nameof(State));
                Raise(nameof(StateText));
            }
        }

        public bool CanFlash { get { return _isReachable != false; } }
        /// <summary>For the dot.</summary>
        public LinkState State { get { return _isReachable == null ? LinkState.None : _isReachable.Value ? LinkState.Ok : LinkState.Error; } }
        public string StateText { get { return Loc.T(_isReachable == null ? "Govee_Checking" : _isReachable.Value ? "Govee_Answers" : "Govee_Unreachable"); } }
    }

    /// <summary>Row of a controlled light in the calibration.</summary>
    public sealed class CalibrationItem : NotifyBase
    {
        private readonly Func<int> _get;
        private readonly Action<int> _set;

        public CalibrationItem(LightItem light, Func<int> get, Action<int> set)
        {
            Name = light.Name;
            Kind = light.Kind;
            KindText = light.KindText;
            _get = get;
            _set = set;
        }

        public string Name { get; private set; }
        public LightKind Kind { get; private set; }
        public string KindText { get; private set; }

        public int MaxBrightness
        {
            get { return _get(); }
            set
            {
                if (value == _get()) { return; }
                _set(value);
                Raise(nameof(MaxBrightness));
            }
        }
    }

    /// <summary>The part of the page for search, connections, Govee lights and calibration.</summary>
    public partial class SettingsControl
    {
        private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan CheckProblemEvery = TimeSpan.FromSeconds(10);

        private bool _isCheckingGovee;
        private DateTime _nextGoveeCheckUtc;
        private GoveeError? _goveeError;
        /// <summary>The light being renamed; null if there is none.</summary>
        private LampItem _renamed;
        /// <summary>Notices clicks beside the field, wherever they are.</summary>
        private UIElement _renameArea;

        public ObservableCollection<LampItem> Lamps { get; private set; } = new ObservableCollection<LampItem>();

        /// <summary>The longest name decides on the position of everything behind it in all rows.</summary>
        public double LampNameWidth { get; private set; }

        public bool HasHue { get { return Settings.IsPaired; } }
        public bool HasGovee { get { return Settings.GoveeLamps.Count > 0; } }
        public bool HasConnection { get { return HasHue || HasGovee; } }
        public bool HasNoConnection { get { return !HasConnection; } }
        /// <summary>Room and lights cannot be changed while the bridge is not reachable.</summary>
        public bool CanUseBridge { get { return HasRooms && !HasBridgeError; } }

        // ---------- States ----------

        public LinkState HueState
        {
            get { return !HasHue ? LinkState.None : HasBridgeError ? LinkState.Error : IsBridgeOk ? LinkState.Ok : LinkState.Connecting; }
        }

        /// <summary>Lights that are ignored are no problem.</summary>
        private List<GoveeLamp> RelevantLamps
        {
            get
            {
                var lamps = Settings.GoveeLamps;
                return lamps.Any(l => l.Use != GoveeUse.Ignore) ? lamps.Where(l => l.Use != GoveeUse.Ignore).ToList() : lamps;
            }
        }

        private GoveeError? CurrentGoveeError
        {
            get { return HasGovee ? (_plugin.Controller != null ? _plugin.Controller.GoveeError : null) ?? _goveeError : null; }
        }

        public LinkState GoveeState
        {
            get
            {
                if (!HasGovee) { return LinkState.None; }
                if (CurrentGoveeError.HasValue) { return LinkState.Error; }
                var states = RelevantLamps.Select(l => _plugin.Govee.IsReachable(l.Id)).ToList();
                if (states.All(s => s == false)) { return LinkState.Error; }
                return states.Any(s => s == false) ? LinkState.Partly : states.Any(s => s == null) ? LinkState.Connecting : LinkState.Ok;
            }
        }

        /// <summary>For the dot at the top.</summary>
        public LinkState HeadState
        {
            get
            {
                var states = new[] { HueState, GoveeState };
                foreach (var state in new[] { LinkState.Error, LinkState.Partly, LinkState.Connecting, LinkState.Ok })
                {
                    if (states.Contains(state)) { return state; }
                }
                return LinkState.None;
            }
        }

        public string HeadBridge
        {
            get
            {
                var state = HeadState;
                if (state == LinkState.None) { return Loc.T("Head_NotConnected"); }
                if (state == LinkState.Connecting) { return Loc.T("Head_Connecting"); }
                // A problem only names the system that has it.
                var isProblem = state != LinkState.Ok;
                var hue = isProblem ? HueState == LinkState.Error : HasHue;
                var govee = isProblem ? IsProblem(GoveeState) : HasGovee;
                return Loc.F(isProblem ? "Head_Problem" : "Head_Connected", "system", Loc.T(hue && govee ? "Head_Both" : hue ? "Head_Hue" : "Head_Govee"));
            }
        }

        private static bool IsProblem(LinkState state)
        {
            return state == LinkState.Partly || state == LinkState.Error;
        }

        public string BridgeText
        {
            get
            {
                var key = !HasBridgeError ? "Bridge_Paired" : HasAccessError ? "Bridge_AccessDenied" : "Bridge_Unreachable";
                return Loc.F(key, "ip", Settings.BridgeIp);
            }
        }

        public string GoveeText
        {
            get
            {
                if (CurrentGoveeError.HasValue) { return Loc.T("Govee_Unavailable"); }
                if (GoveeState == LinkState.Connecting) { return Loc.T("Head_Connecting"); }
                var lamps = RelevantLamps;
                return Loc.F("Govee_Reachable", "count", lamps.Count(l => _plugin.Govee.IsReachable(l.Id) != false), "all", lamps.Count);
            }
        }

        /// <summary>What the user can do about lights that are missing.</summary>
        public string GoveeHint
        {
            get
            {
                if (CurrentGoveeError.HasValue) { return Loc.T("Govee_" + CurrentGoveeError.Value); }
                return Settings.GoveeLamps.Any(l => _plugin.Govee.IsReachable(l.Id) == false) ? Loc.T("Govee_NoAnswer") : "";
            }
        }

        /// <summary>The bridge has to be paired again.</summary>
        private bool HasAccessError
        {
            get
            {
                var error = _connectionError ?? (_plugin.Controller != null ? _plugin.Controller.LastError : null);
                return HasHue && (error == HueError.Unauthorized || error == HueError.CertificateChanged);
            }
        }

        /// <summary>Line below the overview if something is not reachable; empty otherwise.</summary>
        private string BuildProblem()
        {
            var hue = HueState == LinkState.Error;
            var govee = GoveeState;
            if (hue && govee == LinkState.Error && !CurrentGoveeError.HasValue && !HasAccessError) { return Loc.T("Status_NothingReachable"); }
            var parts = new List<string>();
            if (hue)
            {
                var error = _connectionError ?? _plugin.Controller.LastError.Value;
                parts.Add(ErrorMessage(error));
                if (Settings.IsGoveeConfigured && !IsProblem(govee)) { parts.Add(Loc.T("Status_GoveeContinues")); }
            }
            if (govee == LinkState.Error)
            {
                parts.Add(Loc.T(CurrentGoveeError.HasValue ? "Govee_" + CurrentGoveeError.Value : "Status_NoLamp"));
                if (Settings.IsHueConfigured && !hue) { parts.Add(Loc.T("Status_HueContinues")); }
            }
            else if (govee == LinkState.Partly)
            {
                var names = RelevantLamps.Where(l => _plugin.Govee.IsReachable(l.Id) == false).Select(l => l.DisplayName);
                parts.Add(Loc.F("Status_LampsMissing", "names", string.Join(", ", names)));
            }
            return string.Join(" ", parts);
        }

        // ---------- Checks ----------

        /// <summary>Asks the Govee lights regularly while the page is open.</summary>
        private async void CheckGovee()
        {
            if (_isBusy || _isCheckingGovee || !HasGovee || _plugin.Controller == null || DateTime.UtcNow < _nextGoveeCheckUtc) { return; }
            _isCheckingGovee = true;
            try
            {
                await _plugin.Govee.CheckAsync();
                _goveeError = null;
            }
            catch (GoveeException ex)
            {
                if (_goveeError != ex.Error) { Log.Warn("Govee: " + ex.Message); }
                _goveeError = ex.Error;
            }
            catch (Exception ex) { Log.Warn("Govee check: " + ex.Message); }
            _nextGoveeCheckUtc = DateTime.UtcNow + (GoveeState == LinkState.Ok ? CheckEvery : CheckProblemEvery);
            _isCheckingGovee = false;
            Refresh();
        }

        // ---------- Govee lights ----------

        /// <summary>Adapts the rows to the connected lights.</summary>
        private void UpdateLamps()
        {
            if (!Lamps.Select(l => l.Lamp).SequenceEqual(Settings.GoveeLamps))
            {
                EndRename(false);
                Lamps.Clear();
                foreach (var lamp in Settings.GoveeLamps) { Lamps.Add(new LampItem(lamp, Lamps.Count == 0, LampChanged, _plugin.RequestSave)); }
                ShowColorLights();
                UpdateNameWidth();
            }
            foreach (var item in Lamps) { item.IsReachable = _plugin.Govee.IsReachable(item.Lamp.Id); }
        }

        private void LampChanged()
        {
            ShowColorLights();
            _plugin.SettingsChanged();
            Refresh();
        }

        // ---------- Names ----------

        /// <summary>Longer names end with "...".</summary>
        private const double MaxNameWidth = 220;
        /// <summary>Space for typing.</summary>
        private const double MinLampNameWidth = 160;

        private double NameWidth(IEnumerable<string> names)
        {
            var longest = 0.0;
            foreach (var name in names)
            {
                var text = new TextBlock { Text = name, FontFamily = FontFamily, FontSize = FontSize };
                TextOptions.SetTextFormattingMode(text, TextOptions.GetTextFormattingMode(this));
                text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                longest = Math.Max(longest, text.DesiredSize.Width);
            }
            return Math.Min(MaxNameWidth, Math.Ceiling(longest) + 2);
        }

        private void UpdateNameWidth()
        {
            LampNameWidth = Math.Max(MinLampNameWidth, NameWidth(Lamps.Select(l => l.Lamp.DisplayName)));
            Raise(nameof(LampNameWidth));
        }

        /// <summary>The pencil opens the field, the check mark in its place applies the name.</summary>
        private void EditLamp_Click(object sender, RoutedEventArgs e)
        {
            var item = (LampItem)((FrameworkElement)sender).DataContext;
            if (item.IsEditing)
            {
                EndRename(true);
                return;
            }
            EndRename(false);
            _renamed = item;
            _renameArea = (UIElement)Window.GetWindow(this) ?? this;
            _renameArea.PreviewMouseDown += RenameArea_MouseDown;
            item.BeginRename();
        }

        private void EndRename(bool apply)
        {
            var item = _renamed;
            if (item == null) { return; }
            // Hiding the field takes its focus and would end it again.
            _renamed = null;
            _renameArea.PreviewMouseDown -= RenameArea_MouseDown;
            item.EndRename(apply);
            if (!apply) { return; }
            UpdateNameWidth();
            ShowColorLights();
            _plugin.RequestSave();
            Refresh();
        }

        private void LampName_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            var box = (TextBox)sender;
            if (!box.IsVisible) { return; }
            box.Focus();
            box.SelectAll();
        }

        private void LampName_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter && e.Key != Key.Escape) { return; }
            e.Handled = true;
            EndRename(e.Key == Key.Enter);
        }

        private void LampName_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            // Its own menu (copy, paste) also takes the focus, and a field that is already closed still reports it when the next one opens.
            if (e.NewFocus is ContextMenu || e.NewFocus is MenuItem || !ReferenceEquals(((TextBox)sender).DataContext, _renamed)) { return; }
            EndRename(false);
        }

        /// <summary>A click anywhere else cancels, even where nothing takes the focus.</summary>
        private void RenameArea_MouseDown(object sender, MouseButtonEventArgs e)
        {
            for (var element = e.OriginalSource as DependencyObject; element is Visual; element = VisualTreeHelper.GetParent(element))
            {
                var control = element as Control;
                if (control != null && ReferenceEquals(control.DataContext, _renamed) && (control is TextBox || (control is Button && control.Name == "Edit"))) { return; }
            }
            EndRename(false);
        }

        private void RemoveLamp_Click(object sender, RoutedEventArgs e)
        {
            var lamp = ((LampItem)((FrameworkElement)sender).DataContext).Lamp;
            RunAsync(async token =>
            {
                await _plugin.ForgetGoveeAsync(new[] { lamp });
                SetMessage(() => Loc.F("Govee_LampForgotten", "name", lamp.DisplayName));
            });
        }

        private void FlashLamp_Click(object sender, RoutedEventArgs e)
        {
            var item = (LampItem)((FrameworkElement)sender).DataContext;
            RunAsync(token => _plugin.Govee.IdentifyAsync(item.Lamp.Id, token));
        }

        // ---------- Calibration ----------

        private bool _isCalibrating;
        private ColorPreview _calibration = ColorPreview.Calibration(5000);
        private int _calibrationKelvin = 5000;

        /// <summary>All controlled lights of both systems.</summary>
        public ObservableCollection<CalibrationItem> CalibrationLights { get; private set; } = new ObservableCollection<CalibrationItem>();
        public bool HasCalibration { get { return CalibrationLights.Count > 0; } }
        /// <summary>Without a color light of the other system, there is nothing to compare; the value still applies.</summary>
        public bool HasCorrection
        {
            get { return Settings.ColorEnabled && ColorLights.Any(l => l.Lamp != null && l.IsSelected) && ColorLights.Any(l => l.Light != null && l.CanColor && l.IsSelected); }
        }

        public string CalibrationText { get { return Loc.T(_isCalibrating ? "UI_Enabled" : "UI_Disabled"); } }

        /// <summary>The lights show the chosen color; it replaces a running test.</summary>
        public bool IsCalibrating
        {
            get { return _isCalibrating; }
            set
            {
                if (_isCalibrating == value) { return; }
                _isCalibrating = value;
                if (value)
                {
                    _menuTest = false;
                    if (Test != null) { _plugin.CancelTest(); }
                }
                UpdatePreview();
                Refresh();
            }
        }

        private void ShowCalibration()
        {
            CalibrationLights.Clear();
            // Also those that can only be dimmed
            foreach (var light in Lights.Where(l => l.IsSelected))
            {
                var id = light.Light.Id;
                CalibrationLights.Add(new CalibrationItem(light, () => Settings.MaximumOf(id), value => Settings.SetMaximum(id, value)));
            }
            foreach (var lamp in Settings.GoveeLamps.Where(l => l.IsControlled))
            {
                CalibrationLights.Add(new CalibrationItem(new LightItem(lamp, null), () => lamp.MaxBrightness, value => { lamp.MaxBrightness = value; _plugin.RequestSave(); }));
            }
        }

        /// <summary>The lights show a white, not a color.</summary>
        public bool IsCalibrationWhite { get { return _calibration.Kelvin > 0; } }

        /// <summary>The last white; it stays visible while the lights show a color.</summary>
        public int CalibrationKelvin
        {
            get { return _calibrationKelvin; }
            set { if (value != _calibrationKelvin) { Calibrate(ColorPreview.Calibration(value)); } }
        }

        private void Calibrate(ColorPreview shown)
        {
            _calibration = shown;
            if (shown.Kelvin > 0) { _calibrationKelvin = shown.Kelvin; }
            CalibrationWheel.HasMarker = !IsCalibrationWhite;
            Raise(nameof(CalibrationKelvin));
            Raise(nameof(IsCalibrationWhite));
            UpdatePreview();
        }

        /// <summary>The Tag is a color or the color temperature of a white, for which the lights use their real white.</summary>
        private void CalibrationColor_Click(object sender, RoutedEventArgs e)
        {
            var tag = (string)((FrameworkElement)sender).Tag;
            int kelvin;
            if (int.TryParse(tag, out kelvin))
            {
                Calibrate(ColorPreview.Calibration(kelvin));
                return;
            }
            CalibrationWheel.SelectedColor = tag;
            Calibrate(ColorPreview.Calibration(ColorMath.FromHex(tag)));
        }

        private void CalibrationWheel_ColorPicked(object sender, EventArgs e)
        {
            Calibrate(ColorPreview.Calibration(ColorMath.FromHex(CalibrationWheel.SelectedColor)));
        }

        /// <summary>A click on the pale knob returns to its white, although the value stays the same.</summary>
        private void CalibrationKelvin_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!IsCalibrationWhite) { Calibrate(ColorPreview.Calibration(_calibrationKelvin)); }
        }

        // ---------- Search and connections ----------

        private void Search_Click(object sender, RoutedEventArgs e)
        {
            RunAsync(async token =>
            {
                SetMessage(() => Loc.T("Bridge_Searching"));
                var found = await _plugin.SearchAsync(token);
                token.ThrowIfCancellationRequested();
                SetMessage(() => "");
                if (Connect(new DeviceDialog(this, _plugin, found, HasAccessError))) { await LoadRoomsAsync(token); }
            });
        }

        /// <returns>A bridge has been paired.</returns>
        private bool Connect(DeviceDialog dialog)
        {
            dialog.ShowDialog();
            _plugin.Govee.CloseIfUnused();
            _nextGoveeCheckUtc = DateTime.MinValue;
            Refresh();
            return dialog.HasPaired;
        }

        private void ForgetBridge_Click(object sender, RoutedEventArgs e)
        {
            RunAsync(async token =>
            {
                await _plugin.ForgetBridgeAsync();
                _connectionError = null;
                ShowRooms(new List<HueRoom>(), new List<HueLight>());
                _roomsLoaded = false;
                SetMessage(() => Loc.T("Bridge_Forgotten"));
            });
        }

        private void ForgetGovee_Click(object sender, RoutedEventArgs e)
        {
            RunAsync(async token =>
            {
                await _plugin.ForgetGoveeAsync(Settings.GoveeLamps);
                _goveeError = null;
                SetMessage(() => Loc.T("Govee_Forgotten"));
            });
        }
    }
}