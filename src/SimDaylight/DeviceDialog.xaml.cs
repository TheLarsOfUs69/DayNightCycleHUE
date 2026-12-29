using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using User.SimDaylightPlugin.Govee;
using User.SimDaylightPlugin.Hue;

namespace User.SimDaylightPlugin
{
    /// <summary>Bridge or Govee light in the popup of the search.</summary>
    public sealed class FoundItem : NotifyBase
    {
        private readonly Action<FoundItem> _changed;
        private bool _isSelected;
        private bool _canSelect;

        public FoundItem(BridgeInfo bridge, GoveeDevice lamp, bool isConnected, bool canSelect, bool isSelected, Action<FoundItem> changed)
        {
            Bridge = bridge;
            Lamp = lamp;
            IsConnected = isConnected;
            _canSelect = canSelect;
            _isSelected = isSelected;
            _changed = changed;
        }

        public BridgeInfo Bridge { get; private set; }
        public GoveeDevice Lamp { get; private set; }
        public bool IsConnected { get; private set; }
        public bool IsLamp { get { return Lamp != null; } }
        public bool CanSelect { get { return _canSelect; } private set { Set(ref _canSelect, value); } }
        public bool IsSelected { get { return _isSelected; } set { if (Set(ref _isSelected, value)) { _changed(this); } } }

        public string Name { get { return IsLamp ? Loc.F("Found_Lamp", "model", Lamp.Model) : Loc.T("Found_Bridge"); } }

        public string Detail
        {
            get
            {
                var text = IsLamp ? Loc.F("Found_LampDetail", "id", GoveeLamp.Shorten(Lamp.Id)) : Bridge.Ip;
                if (IsConnected) { return Loc.F("Found_Connected", "detail", text); }
                return CanSelect ? text : Loc.F("Found_OnlyOneBridge", "detail", text);
            }
        }

        /// <summary>It has just been connected.</summary>
        internal void SetConnected()
        {
            IsConnected = true;
            CanSelect = false;
            Raise(nameof(Detail));
        }
    }

    /// <summary>
    /// Popup after every search: selection of the devices, a bridge can also be added by its address. Govee lights are connected at once, a bridge after its
    /// button has been pressed.
    /// </summary>
    public partial class DeviceDialog : Window, INotifyPropertyChanged
    {
        private const int PairSeconds = 30;

        private readonly SimDaylight _plugin;
        private readonly bool _canPair;
        private readonly ObservableCollection<FoundItem> _items = new ObservableCollection<FoundItem>();
        private readonly CancellationTokenSource _closed = new CancellationTokenSource();
        private bool _isIdle = true;

        public event PropertyChangedEventHandler PropertyChanged;

        /// <param name="hasAccessError">The paired bridge denies access and has to be paired again.</param>
        internal DeviceDialog(FrameworkElement owner, SimDaylight plugin, DeviceSearch search, bool hasAccessError)
        {
            InitializeComponent();
            _plugin = plugin;
            Pair = plugin.PairAsync;
            // The theme may only be set in the window of SimHub.
            foreach (var key in new[] { "BlackBrush", "WhiteBrush", "AccentColorBrush" })
            {
                var brush = owner.TryFindResource(key);
                if (brush != null) { Resources[key] = brush; }
            }
            Owner = GetWindow(owner);

            var settings = plugin.Settings;
            // Only one bridge is possible.
            _canPair = !settings.IsPaired || hasAccessError;
            foreach (var bridge in search.Bridges) { AddBridge(bridge); }
            foreach (var lamp in search.Lamps)
            {
                var isConnected = settings.GoveeLamps.Any(l => l.Id == lamp.Id);
                _items.Add(new FoundItem(null, lamp, isConnected, !isConnected, true, Changed));
            }
            Found.ItemsSource = _items;
            Title = Heading.Text = Loc.T("UI_Found_Title");
            Hint.Text = search.GoveeError.HasValue ? Loc.T("Govee_" + search.GoveeError.Value) : search.Lamps.Count == 0 ? Loc.T("UI_Found_NoLamps") : "";
            AddressArea.Visibility = _canPair ? Visibility.Visible : Visibility.Collapsed;
            Refresh();
        }

        /// <summary>Replaced in the tests.</summary>
        internal Func<string, CancellationToken, Task> Pair { get; set; }
        internal Func<string, CancellationToken, Task<BridgeInfo>> Identify { get; set; } = async (ip, token) =>
        {
            using (var client = new HueClient(ip, null, null)) { return await client.GetInfoAsync(token); }
        };

        /// <summary>A bridge has been paired.</summary>
        internal bool HasPaired { get; private set; }

        public bool IsIdle { get { return _isIdle; } }

        internal ObservableCollection<FoundItem> Items { get { return _items; } }

        // ---------- List ----------

        private void AddBridge(BridgeInfo bridge)
        {
            var isPaired = _plugin.Settings.IsPaired && bridge.Id == _plugin.Settings.BridgeId;
            var isSelected = isPaired || (_canPair && _items.All(i => i.IsLamp || !i.IsSelected));
            _items.Insert(_items.Count(i => !i.IsLamp), new FoundItem(bridge, null, isPaired && !_canPair, _canPair, isSelected, Changed));
        }

        private void Changed(FoundItem item)
        {
            if (!item.IsLamp && item.IsSelected)
            {
                foreach (var other in _items.Where(i => !i.IsLamp && !ReferenceEquals(i, item) && i.IsSelected).ToList()) { other.IsSelected = false; }
            }
            Refresh();
        }

        private void Refresh()
        {
            Message.Text = Loc.T(_items.Count == 0 ? "UI_Found_Nothing" : "UI_Found_Message");
            Hint.Visibility = Hint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            FoundArea.Visibility = _items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            OkButton.IsEnabled = _isIdle && _items.Any(i => i.CanSelect && i.IsSelected);
            OkButton.Visibility = _items.Any(i => i.CanSelect) ? Visibility.Visible : Visibility.Collapsed;
            CancelButton.Content = Loc.T(_items.Any(i => i.CanSelect) ? "UI_Update_Cancel" : "UI_Found_Close");
            AddButton.IsEnabled = _isIdle && IsAddress(AddressBox.Text);
            var handler = PropertyChanged;
            if (handler != null) { handler(this, new PropertyChangedEventArgs(nameof(IsIdle))); }
        }

        private static bool IsAddress(string text)
        {
            IPAddress address;
            return text.Trim().Split('.').Length == 4 && IPAddress.TryParse(text.Trim(), out address);
        }

        private void Address_TextChanged(object sender, TextChangedEventArgs e)
        {
            Refresh();
        }

        /// <summary>Enter adds the address instead of connecting.</summary>
        private void Address_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) { return; }
            e.Handled = true;
            if (AddButton.IsEnabled) { Add_Click(sender, e); }
        }

        private void Add_Click(object sender, RoutedEventArgs e)
        {
            var ip = AddressBox.Text.Trim();
            RunAsync(async token =>
            {
                var bridge = await Identify(ip, token);
                bridge.Ip = ip;
                var known = _items.FirstOrDefault(i => !i.IsLamp && i.Bridge.Id == bridge.Id);
                if (known == null)
                {
                    foreach (var other in _items.Where(i => !i.IsLamp)) { other.IsSelected = false; }
                    AddBridge(bridge);
                }
                else if (known.CanSelect) { known.IsSelected = true; }
                AddressBox.Text = "";
            });
        }

        private void Flash_Click(object sender, RoutedEventArgs e)
        {
            var item = (FoundItem)((FrameworkElement)sender).DataContext;
            RunAsync(token => _plugin.Govee.IdentifyAsync(item.Lamp.Id, token));
        }

        private async void RunAsync(Func<CancellationToken, Task> action)
        {
            if (!_isIdle) { return; }
            _isIdle = false;
            Error.Text = "";
            Refresh();
            try { await action(_closed.Token); }
            catch (OperationCanceledException) { }
            catch (HueException ex)
            {
                Log.Warn("Bridge: " + ex.Message);
                Error.Text = Loc.T(ex.Error == HueError.Unreachable ? "UI_Found_NoAnswer" : "Error_" + ex.Error);
            }
            catch (GoveeException ex) { Error.Text = Loc.T("Govee_" + ex.Error); }
            catch (Exception ex)
            {
                Log.Error("Connect: " + ex);
                Error.Text = Loc.T("Error_Unexpected");
            }
            _isIdle = true;
            Refresh();
        }

        // ---------- Connect ----------

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            var lamps = _items.Where(i => i.IsLamp && i.CanSelect && i.IsSelected).ToList();
            var bridge = _items.FirstOrDefault(i => !i.IsLamp && i.CanSelect && i.IsSelected);
            // At once, so that they also work if the bridge is not paired in the end.
            _plugin.ConnectGovee(lamps.Select(i => i.Lamp));
            foreach (var lamp in lamps) { lamp.SetConnected(); }
            if (bridge == null)
            {
                Close();
                return;
            }
            RunAsync(async token =>
            {
                var end = DateTime.UtcNow.AddSeconds(PairSeconds);
                Action show = () =>
                {
                    var left = Math.Max(0, (end - DateTime.UtcNow).TotalSeconds);
                    Progress.Value = PairSeconds - left;
                    ProgressText.Text = Loc.F("UI_Found_Seconds", "seconds", Math.Ceiling(left));
                };
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                timer.Tick += delegate { show(); };
                show();
                ShowPairing(true);
                timer.Start();
                try
                {
                    await Pair(bridge.Bridge.Ip, token);
                    HasPaired = true;
                    Close();
                }
                finally
                {
                    timer.Stop();
                    ShowPairing(false);
                }
            });
        }

        private void ShowPairing(bool isPairing)
        {
            if (HasPaired) { return; }
            Title = Heading.Text = Loc.T(isPairing ? "UI_Found_Pairing" : "UI_Found_Title");
            PairArea.Visibility = isPairing ? Visibility.Visible : Visibility.Collapsed;
            ListArea.Visibility = isPairing ? Visibility.Collapsed : Visibility.Visible;
            OkButton.Visibility = ListArea.Visibility;
            LampsReady.Visibility = _items.Any(i => i.IsLamp && i.IsConnected) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        protected override void OnClosed(EventArgs e)
        {
            _closed.Cancel();
            base.OnClosed(e);
        }

        private void Move(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) { DragMove(); }
        }
    }
}