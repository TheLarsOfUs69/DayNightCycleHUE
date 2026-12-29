using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
        private bool? _isReachable;

        public LampItem(GoveeLamp lamp, Action changed)
        {
            Lamp = lamp;
            _changed = changed;
        }

        public GoveeLamp Lamp { get; private set; }

        public bool IsSelected
        {
            get { return Lamp.IsSelected; }
            set
            {
                if (Lamp.IsSelected == value) { return; }
                Lamp.IsSelected = value;
                Raise(nameof(IsSelected));
                _changed();
            }
        }

        public string KindText { get { return Loc.F("Govee_Kind", "model", Lamp.Model); } }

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
                Raise(nameof(Problem));
            }
        }

        public bool CanFlash { get { return _isReachable != false; } }
        public string Problem { get { return _isReachable == false ? Loc.T("Govee_Unreachable") : ""; } }
    }

    /// <summary>The part of the page for search, connections and Govee lights.</summary>
    public partial class SettingsControl
    {
        private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan CheckProblemEvery = TimeSpan.FromSeconds(10);

        private bool _isCheckingGovee;
        private DateTime _nextGoveeCheckUtc;
        private GoveeError? _goveeError;

        public ObservableCollection<LampItem> Lamps { get; private set; } = new ObservableCollection<LampItem>();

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

        /// <summary>Lights that are not ticked are no problem.</summary>
        private List<GoveeLamp> RelevantLamps
        {
            get
            {
                var lamps = Settings.GoveeLamps;
                return lamps.Any(l => l.IsSelected) ? lamps.Where(l => l.IsSelected).ToList() : lamps;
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
                Lamps.Clear();
                foreach (var lamp in Settings.GoveeLamps) { Lamps.Add(new LampItem(lamp, LampChanged)); }
                ShowColorLights();
            }
            foreach (var item in Lamps) { item.IsReachable = _plugin.Govee.IsReachable(item.Lamp.Id); }
        }

        private void LampChanged()
        {
            ShowColorLights();
            _plugin.SettingsChanged();
            Refresh();
        }

        private void EditLamp_Click(object sender, RoutedEventArgs e)
        {
            var button = (FrameworkElement)sender;
            LampPopup.DataContext = ((LampItem)button.DataContext).Lamp;
            LampPopup.PlacementTarget = button;
            LampPopup.IsOpen = true;
            LampName.Focus();
            LampName.SelectAll();
        }

        private void LampPopup_Closed(object sender, EventArgs e)
        {
            ShowColorLights();
            _plugin.SettingsChanged();
            Refresh();
        }

        private void LampName_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter || e.Key == Key.Escape)
            {
                e.Handled = true;
                LampPopup.IsOpen = false;
            }
        }

        private void FlashLamp_Click(object sender, RoutedEventArgs e)
        {
            var item = (LampItem)((FrameworkElement)sender).DataContext;
            RunAsync(token => _plugin.Govee.IdentifyAsync(item.Lamp.Id, token));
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
                await _plugin.ForgetGoveeAsync();
                _goveeError = null;
                SetMessage(() => Loc.T("Govee_Forgotten"));
            });
        }
    }
}