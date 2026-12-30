using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GameReaderCommon;
using Newtonsoft.Json.Linq;
using SimHub.Plugins;
using User.SimDaylightPlugin.Govee;
using User.SimDaylightPlugin.Hue;

namespace User.SimDaylightPlugin
{
    /// <summary>Result of a search.</summary>
    public sealed class DeviceSearch
    {
        public List<BridgeInfo> Bridges = new List<BridgeInfo>();
        public List<GoveeDevice> Lamps = new List<GoveeDevice>();
        /// <summary>Why no Govee light can be found at all.</summary>
        public GoveeError? GoveeError;
    }

    /// <summary>
    /// SimHub plugin "SimDaylight": adjusts the brightness of Philips Hue and Govee lights to the time of day
    /// in the running simulation. The class name is the prefix of all properties, actions and settings files.
    /// </summary>
    [PluginDescription("Adjusts Philips Hue and Govee lights to the time of day in the simulation")]
    [PluginAuthor("Lars")]
    [PluginName(DisplayName)]
    public class SimDaylight : IPlugin, IDataPlugin, IWPFSettingsV2
    {
        /// <summary>Only for display; everything technical uses the class name.</summary>
        internal const string DisplayName = "SimDaylight";
        private const string StoreSettings = "Settings";
        private const string SnapshotFile = "SimDaylight.LightState.json";
        private const string GoveeSnapshotFile = "SimDaylight.GoveeState.json";
        private const int MaxBackupVersions = 10;

        private readonly object _clientSync = new object();
        private PluginSettings _settings = new PluginSettings();
        private LightController _controller;
        private HueClient _client;
        private string _clientKey = "";
        private DispatcherTimer _timer;
        private volatile bool _initialized;
        private volatile bool _saveRequested;
        private ImageSource _pictureIcon;

        public SimDaylight()
        {
            Govee = new GoveeHub(() => _settings.GoveeLamps, RequestSave);
        }

        public PluginManager PluginManager { get; set; }

        public string LeftMenuTitle { get { return DisplayName; } }

        public ImageSource PictureIcon
        {
            get
            {
                if (_pictureIcon != null) { return _pictureIcon; }
                try
                {
                    using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("icon.png"))
                    using (var bitmap = new System.Drawing.Bitmap(stream))
                    {
                        _pictureIcon = this.ToIcon(bitmap);
                    }
                }
                catch (Exception ex) { Log.Warn("Icon could not be loaded: " + ex.Message); }
                return _pictureIcon;
            }
        }

        public PluginSettings Settings { get { return _settings; } }

        /// <summary>Null until the plugin has been initialized by SimHub.</summary>
        public LightController Controller { get { return _controller; } internal set { _controller = value; } }

        /// <summary>Connection to the Govee lights; it only uses the network once there are lights or a search is running.</summary>
        internal GoveeHub Govee { get; set; }

        public SimSchedule ActiveSimulation { get; private set; }

        public UpdateService Updates { get; internal set; } = new UpdateService(new UpdateSource
        {
            Repository = "TheLarsOfUs69/SimDaylight",
            PluginFile = "User.SimDaylight.dll",
            Installed = typeof(SimDaylight).Assembly.GetName().Version,
            ShippedFile = Loc.ShippedFile,
            Log = Log.Info
        });

        // ---------- Lifecycle ----------

        public void Init(PluginManager pluginManager)
        {
            try
            {
                if (pluginManager != null) { PluginManager = pluginManager; }
                Loc.Initialize(null);
                _settings = this.ReadCommonSettings(StoreSettings, () => new PluginSettings()) ?? new PluginSettings();
                _settings.Normalize();

                var folder = Path.GetDirectoryName(Path.GetFullPath(PluginManager.GetCommonStoragePath(SnapshotFile)));
                _controller = new LightController(_settings, GetBridge, Path.Combine(folder, SnapshotFile), RediscoverAsync, null, Govee, Path.Combine(folder, GoveeSnapshotFile));
                AttachProperties();
                AddActions();

                _initialized = true;
                RefreshSimulation();
                _controller.Start();

                var dispatcher = System.Windows.Application.Current != null ? System.Windows.Application.Current.Dispatcher : Dispatcher.CurrentDispatcher;
                _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, delegate { Tick(); }, dispatcher);
                _timer.Start();
                Updates.Start();
                Log.Info("initialized: enabled " + _settings.Enabled + ", configured " + _settings.IsConfigured
                    + ", " + _settings.Simulations.Count + " simulations, language " + Loc.CurrentLanguageCode);
            }
            catch (Exception ex)
            {
                Log.Error("Init failed: " + ex);
            }
        }

        public void End(PluginManager pluginManager)
        {
            try
            {
                if (_timer != null) { _timer.Stop(); }
                Updates.Dispose();
                if (_initialized) { Save(); }
                _initialized = false;
                if (_controller != null) { _controller.Stop(TimeSpan.FromSeconds(8)); }
                Govee.Dispose();
                lock (_clientSync)
                {
                    if (_client != null) { _client.Dispose(); }
                    _client = null;
                }
                Log.Info("stopped");
            }
            catch (Exception ex)
            {
                Log.Error("End: " + ex);
            }
        }

        public Control GetWPFSettingsControl(PluginManager pluginManager)
        {
            return new SettingsControl(this);
        }

        public void DataUpdate(PluginManager pluginManager, ref GameData data)
        {
            if (!_initialized) { return; }
            _controller.Game = ReadGame(data);
        }

        internal static GameSnapshot ReadGame(GameData data)
        {
            if (data == null) { return GameSnapshot.None; }
            var status = data.NewData;
            var time = status != null ? status.TimeOfDay : null;
            var paused = data.GameRunning && status != null && (data.GamePaused || data.GameInMenu || data.GameReplay);
            return new GameSnapshot
            {
                IsPaused = paused,
                GameActive = data.GameRunning || data.RunningGameProcessDetected,
                OnTrack = data.GameRunning && status != null && !paused,
                TimeOfDay = time.HasValue ? time.Value.TotalMinutes : (double?)null,
                Utc = DateTime.UtcNow
            };
        }

        private void Tick()
        {
            try
            {
                Loc.RefreshLanguage();
                RefreshSimulation();
                if (_saveRequested) { Save(); }
            }
            catch (Exception ex)
            {
                Log.Error("Tick: " + ex.Message);
            }
        }

        // ---------- Settings ----------

        /// <summary>Saves within a second.</summary>
        public void RequestSave()
        {
            _saveRequested = true;
        }

        private void Save()
        {
            _saveRequested = false;
            if (_initialized) { this.SaveCommonSettings(StoreSettings, _settings, MaxBackupVersions); }
        }

        /// <summary>Main switch; can only be switched on once there are lights to control.</summary>
        public void SetEnabled(bool enabled)
        {
            if (enabled && !_settings.IsConfigured)
            {
                Log.Warn("Cannot be switched on: no lights are set up yet");
                enabled = false;
            }
            if (_settings.Enabled != enabled) { Log.Info(enabled ? "switched on" : "switched off"); }
            _settings.Enabled = enabled;
            SettingsChanged();
        }

        /// <summary>Applies changed settings without waiting and saves them.</summary>
        public void SettingsChanged()
        {
            if (_settings.Enabled && !_settings.IsConfigured) { _settings.Enabled = false; }
            if (_controller != null) { _controller.Wake(); }
            RequestSave();
        }

        // ---------- Day/night test ----------

        public bool CanStartTest { get { return _controller != null && ActiveSimulation != null && _controller.CanStartTest; } }

        /// <summary>Test with the times of the active simulation.</summary>
        public void StartTest()
        {
            if (_controller != null) { _controller.StartTest(ActiveSimulation); }
        }

        /// <summary>Sunrise or sunset of the active simulation in a loop, also while driving.</summary>
        public void StartGlowTest(bool sunset)
        {
            if (_controller != null) { _controller.StartGlowTest(ActiveSimulation, sunset); }
        }

        /// <summary>The night of the active simulation in a loop, also while driving.</summary>
        public void StartNightTest()
        {
            if (_controller != null) { _controller.StartNightTest(ActiveSimulation); }
        }

        public void CancelTest()
        {
            var test = _controller != null ? _controller.Test : null;
            if (test == null) { return; }
            test.Cancel();
            _controller.Wake();
        }

        // ---------- Simulations ----------

        private void RefreshSimulation()
        {
            var manager = PluginManager;
            if (manager != null) { ActivateSimulation(manager.GetPropertyValue("DataCorePlugin.CurrentGame") as string); }
        }

        /// <summary>Uses the times of the simulation; a new simulation is added with the default values. UI thread only.</summary>
        public void ActivateSimulation(string code)
        {
            code = (code ?? "").Trim();
            if (code.Length == 0) { return; }
            var entry = FindSimulation(code);
            if (entry != null && ReferenceEquals(entry, ActiveSimulation)) { return; }
            if (entry == null)
            {
                entry = AddSimulation(code);
                RequestSave();
            }
            foreach (var s in _settings.Simulations) { s.IsActive = ReferenceEquals(s, entry); }
            ActiveSimulation = entry;
            if (_controller != null) { _controller.Schedule = entry; }
        }

        internal SimSchedule FindSimulation(string code)
        {
            return _settings.Simulations.FirstOrDefault(s => string.Equals(s.Simulation, code, StringComparison.OrdinalIgnoreCase));
        }

        private SimSchedule AddSimulation(string code)
        {
            var entry = new SimSchedule { Simulation = code, Name = SimulationNames.DisplayName(code) };
            var index = _settings.Simulations.Count(s => string.Compare(s.Name, entry.Name, StringComparison.CurrentCultureIgnoreCase) < 0);
            _settings.Simulations.Insert(index, entry);
            Log.Info("New simulation added: " + entry.Name);
            return entry;
        }

        /// <summary>Replaces the settings by these sections of the file; a simulation without an entry gets one. UI thread only.</summary>
        /// <returns>The entry of the simulation; null if it was not chosen.</returns>
        internal SimSchedule Import(SettingsFile file, SettingsParts parts)
        {
            parts &= file.Parts;
            SimSchedule entry = null;
            file.ApplyGlobal(_settings, parts);
            if (parts.HasFlag(SettingsParts.Simulation))
            {
                entry = FindSimulation(file.Simulation.Simulation) ?? AddSimulation(file.Simulation.Simulation);
                entry.CopyFrom(file.Simulation);
            }
            Log.Info("Settings imported: " + parts);
            SettingsChanged();
            return entry;
        }

        /// <summary>Removes the entry; the active simulation is added again with the default values.</summary>
        public void RemoveSimulation(SimSchedule entry)
        {
            _settings.Simulations.Remove(entry);
            if (ReferenceEquals(entry, ActiveSimulation)) { ActivateSimulation(entry.Simulation); }
            RequestSave();
        }

        // ---------- Search ----------

        /// <summary>Searches bridges and Govee lights at the same time.</summary>
        public async Task<DeviceSearch> SearchAsync(CancellationToken token)
        {
            var result = new DeviceSearch();
            var bridges = Task.Run(() => HueDiscovery.FindAsync(true, token), token);
            try { result.Lamps = await Task.Run(() => Govee.SearchAsync(token), token); }
            catch (GoveeException ex)
            {
                Log.Warn("Govee search: " + ex.Message);
                result.GoveeError = ex.Error;
            }
            result.Bridges = await bridges;
            Log.Info("Search: " + result.Bridges.Count + " bridges, " + result.Lamps.Count + " Govee lights");
            var known = result.Bridges.FirstOrDefault(b => _settings.IsPaired && b.Id == _settings.BridgeId && b.Ip != _settings.BridgeIp);
            if (known != null)
            {
                _settings.BridgeIp = known.Ip;
                SettingsChanged();
            }
            return result;
        }

        // ---------- Govee ----------

        /// <summary>The lights are controlled from now on.</summary>
        public void ConnectGovee(IEnumerable<GoveeDevice> devices)
        {
            var added = devices.Where(d => _settings.GoveeLamps.All(l => l.Id != d.Id)).Select(d => new GoveeLamp { Id = d.Id, Model = d.Model, Address = d.Address.ToString() }).ToList();
            if (added.Count == 0) { return; }
            _settings.GoveeLamps = _settings.GoveeLamps.Concat(added).ToList();
            Log.Info(added.Count + " Govee lights connected");
            SettingsChanged();
        }

        /// <summary>Restores these Govee lights and removes them.</summary>
        public async Task ForgetGoveeAsync(IList<GoveeLamp> lamps)
        {
            foreach (var lamp in lamps) { lamp.Use = GoveeUse.Ignore; }
            SettingsChanged();
            await WaitAsync(c => lamps.Any(c.IsHolding));
            _settings.GoveeLamps = _settings.GoveeLamps.Except(lamps).ToList();
            Govee.CloseIfUnused();
            Log.Info(lamps.Count + " Govee lights removed");
            SettingsChanged();
        }

        /// <summary>Up to 10 seconds until the control has ended.</summary>
        private async Task WaitAsync(Func<LightController, bool> isControlling)
        {
            // The loop needs a moment to notice the change.
            for (var i = 0; i < 40 && _controller != null && isControlling(_controller); i++) { await Task.Delay(250); }
        }

        // ---------- Bridge ----------

        /// <summary>Connection to the paired bridge; null if none is paired.</summary>
        private IHueBridge GetBridge()
        {
            lock (_clientSync)
            {
                if (!_settings.IsPaired) { return null; }
                var current = _settings.BridgeIp + "|" + _settings.BridgeCertificate + "|" + _settings.ProtectedKey;
                if (_client == null || current != _clientKey)
                {
                    var key = KeyProtector.Unprotect(_settings.ProtectedKey);
                    if (key.Length == 0) { return null; }
                    // The old client is not disposed: a command may still be running.
                    _client = new HueClient(_settings.BridgeIp, key, _settings.BridgeCertificate);
                    _clientKey = current;
                }
                return _client;
            }
        }

        private IHueBridge RequireBridge()
        {
            var bridge = GetBridge();
            if (bridge == null) { throw new HueException(HueError.Unauthorized, "No bridge paired"); }
            return bridge;
        }

        /// <summary>Pairs with the bridge; waits up to 30 seconds for the link button.</summary>
        public async Task PairAsync(string ip, CancellationToken token)
        {
            BridgeInfo info;
            using (var client = new HueClient(ip, null, null)) { info = await client.GetInfoAsync(token); }

            string key = null;
            // From here on, only the certificate just seen is accepted.
            using (var client = new HueClient(ip, null, info.Certificate))
            {
                for (var end = DateTime.UtcNow.AddSeconds(30); key == null;)
                {
                    try { key = await client.CreateKeyAsync(token); }
                    catch (HueException ex) when (ex.Error == HueError.LinkButtonNotPressed && DateTime.UtcNow < end) { }
                    if (key == null) { await Task.Delay(1000, token); }
                }
            }

            if (_settings.BridgeId != info.Id)
            {
                _settings.SelectRoom("", "");
            }
            _settings.BridgeId = info.Id;
            _settings.BridgeName = info.Name;
            _settings.BridgeCertificate = info.Certificate;
            _settings.ProtectedKey = KeyProtector.Protect(key);
            _settings.BridgeIp = ip;
            Log.Info("Bridge paired");
            SettingsChanged();
        }

        /// <summary>Restores the lights and removes the access data of the bridge.</summary>
        public async Task ForgetBridgeAsync()
        {
            // Without a room, the control of the Hue lights ends; Govee lights are still controlled.
            _settings.SelectRoom("", "");
            SettingsChanged();
            await WaitAsync(c => c.IsHueControlling);
            _settings.ProtectedKey = "";
            _settings.BridgeCertificate = "";
            _settings.BridgeId = "";
            _settings.BridgeName = "";
            _settings.BridgeIp = "";
            Log.Info("Bridge removed");
            SettingsChanged();
        }

        public async Task<Tuple<List<HueRoom>, List<HueLight>>> LoadRoomsAsync(CancellationToken token)
        {
            var bridge = RequireBridge();
            var rooms = await bridge.GetRoomsAsync(token);
            var lights = await bridge.GetLightsAsync(token);
            HueClient.ApplyDeviceNames(lights, await bridge.GetDeviceNamesAsync(token));
            return Tuple.Create(rooms, lights);
        }

        /// <summary>Checks connection and access key; throws an exception if something is wrong.</summary>
        public Task CheckBridgeAsync(CancellationToken token)
        {
            return RequireBridge().GetRoomsAsync(token);
        }

        /// <summary>
        /// Lets the lights flash for 5 seconds; their state is kept. Lights without this function light up once.
        /// </summary>
        public async Task IdentifyAsync(IEnumerable<HueLight> lights, CancellationToken token)
        {
            var bridge = RequireBridge();
            foreach (var light in lights)
            {
                await bridge.PutLightAsync(light.Id, IdentifyBody(light), token);
                await Task.Delay(110, token);
            }
        }

        internal static JObject IdentifyBody(HueLight light)
        {
            return light.CanSignal
                ? new JObject { ["signaling"] = new JObject { ["signal"] = "on_off", ["duration"] = 5000 } }
                : new JObject { ["identify"] = new JObject { ["action"] = "identify" } };
        }

        /// <summary>The router may have assigned a new address to the bridge; only the local network is searched.</summary>
        private async Task<bool> RediscoverAsync(CancellationToken token)
        {
            var bridges = await HueDiscovery.FindAsync(false, token).ConfigureAwait(false);
            var match = bridges.FirstOrDefault(b => b.Id == _settings.BridgeId && b.Ip != _settings.BridgeIp);
            if (match == null) { return false; }
            Log.Info("Bridge found under a new address");
            _settings.BridgeIp = match.Ip;
            RequestSave();
            return true;
        }

        // ---------- SimHub ----------

        private void AttachProperties()
        {
            this.AttachDelegate("Enabled", () => _settings.Enabled);
            this.AttachDelegate("SimulationEnabled", () => _controller.Schedule != null && _controller.Schedule.Enabled);
            this.AttachDelegate("Controlling", () => _controller.IsControlling);
            this.AttachDelegate("TestRunning", () => _controller.Test != null);
            this.AttachDelegate("Mode", () => _controller.Mode.ToString());
            this.AttachDelegate("BridgeOk", () => _settings.IsPaired && !_controller.LastError.HasValue);
            this.AttachDelegate("GoveeOk", () => _settings.IsGoveeConfigured && !_controller.GoveeError.HasValue && _settings.GoveeLamps.Any(l => l.IsControlled && Govee.IsReachable(l.Id) != false));
            this.AttachDelegate("TargetBrightness", () => Math.Round(_controller.TargetBrightness ?? 0, 1));
            this.AttachDelegate("SimTime", () => _controller.Game.TimeOfDay.HasValue ? ClockTime.Format(_controller.Game.TimeOfDay.Value) : "");
            this.AttachDelegate("Sunrise", () => _controller.Schedule != null ? _controller.Schedule.Sunrise : "");
            this.AttachDelegate("Sunset", () => _controller.Schedule != null ? _controller.Schedule.Sunset : "");
        }

        private void AddActions()
        {
            this.AddAction("ToggleActive", (manager, name) => SetEnabled(!_settings.Enabled));
            this.AddAction("Enable", (manager, name) => SetEnabled(true));
            this.AddAction("Disable", (manager, name) => SetEnabled(false));
        }
    }
}
