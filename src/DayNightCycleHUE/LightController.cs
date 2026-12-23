using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using User.DayNightCycleHuePlugin.Hue;

namespace User.DayNightCycleHuePlugin
{
    /// <summary>State of the lights in the room before the plugin took over.</summary>
    public sealed class LightSnapshot
    {
        public string BridgeId { get; set; } = "";
        /// <summary>Bridge, room and selection the snapshot belongs to.</summary>
        public string Selection { get; set; } = "";
        public List<HueLight> Lights { get; set; } = new List<HueLight>();
    }

    /// <summary>
    /// Controls the lights in the background: saves their state when a game starts, follows the daylight
    /// and restores the saved state when the game ends or the plugin is switched off.
    /// All commands for the control run one after the other in a single loop.
    /// </summary>
    public sealed class LightController
    {
        private static readonly TimeSpan LoopDelay = TimeSpan.FromMilliseconds(250);
        /// <summary>The bridge accepts about 10 light commands per second ...</summary>
        private static readonly TimeSpan LightDelay = TimeSpan.FromMilliseconds(110);
        /// <summary>... and one group command per second.</summary>
        private static readonly TimeSpan MinCommandDistance = TimeSpan.FromSeconds(1);
        /// <summary>Unchanged values are repeated so that lights switched by hand follow again.</summary>
        private static readonly TimeSpan RepeatAfter = TimeSpan.FromSeconds(60);
        /// <summary>Distance of the additional switching commands.</summary>
        private static readonly TimeSpan SwitchRepeatDelay = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan RediscoverEvery = TimeSpan.FromMinutes(5);
        private static readonly int[] RetrySeconds = { 2, 5, 10, 30 };

        private sealed class Plan
        {
            public List<HueLight> Lights;
            /// <summary>Set if one command for the whole room is sufficient.</summary>
            public string GroupId = "";
        }

        /// <summary>Outstanding additional switching commands of one light.</summary>
        private sealed class SwitchRepeat
        {
            public bool On;
            /// <summary>Null for a light that follows the daylight: the current brightness is used.</summary>
            public JObject Body;
            public int Left;
            public DateTime NextUtc;
        }

        private readonly PluginSettings _settings;
        private readonly Func<IHueBridge> _bridge;
        private readonly Func<CancellationToken, Task<bool>> _rediscover;
        private readonly Func<TimeSpan, CancellationToken, Task> _delay;
        private readonly string _snapshotPath;
        private readonly ModeTracker _tracker = new ModeTracker();
        private readonly HashSet<string> _switchedOff = new HashSet<string>();
        private readonly Dictionary<string, SwitchRepeat> _repeats = new Dictionary<string, SwitchRepeat>();

        private volatile GameSnapshot _game = GameSnapshot.None;
        private volatile SimSchedule _schedule;
        private volatile LightSnapshot _snapshot;
        private volatile bool _wake;
        private volatile object _target;
        private volatile object _error;
        private volatile CycleTest _test;
        private volatile int _testResult;

        private Plan _plan;
        private LightTarget? _lastSent;
        private DateTime _lastCheckUtc = DateTime.MinValue;
        private bool _lastFollowsDaylight;
        private DateTime _lastSentUtc = DateTime.MinValue;
        private DateTime _fadeEndUtc = DateTime.MinValue;
        private DateTime _retryUtc = DateTime.MinValue;
        private DateTime _rediscoverUtc = DateTime.MinValue;
        private int _failures;

        private CancellationTokenSource _cancel;
        private Task _loop;

        /// <param name="bridge">Returns the current connection, or null if no bridge is paired.</param>
        /// <param name="rediscover">Searches the paired bridge under a new address; may be null.</param>
        /// <param name="delay">Replaced in the tests.</param>
        public LightController(PluginSettings settings, Func<IHueBridge> bridge, string snapshotPath,
            Func<CancellationToken, Task<bool>> rediscover = null, Func<TimeSpan, CancellationToken, Task> delay = null)
        {
            _settings = settings;
            _bridge = bridge;
            _snapshotPath = snapshotPath;
            _rediscover = rediscover;
            _delay = delay ?? Task.Delay;
            LoadSnapshot();
        }

        // ---------- State for UI and properties ----------

        public GameSnapshot Game { get { return _game; } set { _game = value ?? GameSnapshot.None; } }

        /// <summary>Times of the simulation selected in SimHub.</summary>
        public SimSchedule Schedule { get { return _schedule; } set { _schedule = value; } }

        public ControlMode Mode { get { return _tracker.Mode; } }

        /// <summary>The plugin has taken over the lights and still has to restore them.</summary>
        public bool IsControlling { get { return _snapshot != null; } }

        /// <summary>Brightness last requested; null while the lights are not controlled.</summary>
        public double? TargetBrightness { get { return (double?)_target; } }

        /// <summary>Error of the last access to the bridge; null if it was successful.</summary>
        public HueError? LastError { get { return (HueError?)_error; } }

        /// <summary>The running day/night test; null if there is none.</summary>
        public CycleTest Test { get { return _test; } }

        /// <summary>How the last test ended; None while one is running.</summary>
        public CycleTestResult TestResult { get { return (CycleTestResult)_testResult; } }

        public bool CanStartTest
        {
            get { return _test == null && _settings.IsConfigured && Mode == ControlMode.NoGame && !_game.GameActive; }
        }

        /// <summary>Starts the day/night test with the real lights; independent of the main switch.</summary>
        public bool StartTest(SimSchedule schedule)
        {
            if (schedule == null || !CanStartTest) { return false; }
            _testResult = (int)CycleTestResult.None;
            _test = new CycleTest(schedule);
            Log.Info("Day/night test started: " + schedule.Name);
            Wake();
            return true;
        }

        private void EndTest(CycleTestResult result)
        {
            _testResult = (int)result;
            _test = null;
            // If a game takes over, its value applies without waiting for the interval.
            _lastSent = null;
            Log.Info("Day/night test ended: " + result);
        }

        /// <summary>Skips a waiting time after an error, e.g. after settings have changed.</summary>
        public void Wake()
        {
            _wake = true;
        }

        // ---------- Lifecycle ----------

        public void Start()
        {
            if (_loop != null) { return; }
            _cancel = new CancellationTokenSource();
            var token = _cancel.Token;
            _loop = Task.Run(() => RunAsync(token));
        }

        /// <summary>
        /// Ends the control and restores the lights. If this does not succeed in time,
        /// it is made up for at the next start.
        /// </summary>
        public void Stop(TimeSpan timeout)
        {
            if (_loop == null) { return; }
            _cancel.Cancel();
            using (var limit = new CancellationTokenSource(timeout))
            {
                try
                {
                    Task.Run(async () =>
                    {
                        await _loop.ConfigureAwait(false);
                        if (_snapshot != null) { await RestoreAsync(DateTime.UtcNow, limit.Token).ConfigureAwait(false); }
                        await FinishRepeatsAsync(limit.Token).ConfigureAwait(false);
                    }).Wait(timeout + TimeSpan.FromSeconds(1));
                }
                catch (AggregateException ex)
                {
                    Log.Warn("Lights could not be restored, retrying at the next start: " + ex.GetBaseException().Message);
                }
            }
            _loop = null;
        }

        private async Task RunAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await StepAsync(DateTime.UtcNow, token).ConfigureAwait(false);
                    await Task.Delay(LoopDelay, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Log.Error("Light control: " + ex);
                    try { await Task.Delay(5000, token).ConfigureAwait(false); } catch (OperationCanceledException) { }
                }
            }
        }

        /// <summary>One pass of the loop.</summary>
        public async Task StepAsync(DateTime utcNow, CancellationToken token)
        {
            var mode = _tracker.Update(_game, utcNow);
            if (_wake)
            {
                _wake = false;
                _retryUtc = DateTime.MinValue;
            }
            if (utcNow < _retryUtc) { return; }

            var game = _game;
            var schedule = _schedule;
            var test = _test;
            if (test != null)
            {
                var simulated = test.Next(utcNow);
                if (mode != ControlMode.NoGame) { EndTest(CycleTestResult.GameStarted); }
                else if (test.IsCancelled || !_settings.IsConfigured) { EndTest(CycleTestResult.Cancelled); }
                else if (simulated == null) { EndTest(CycleTestResult.Completed); }
                else
                {
                    game = simulated;
                    schedule = test.Schedule;
                    mode = simulated.OnTrack ? ControlMode.Driving : ControlMode.Idle;
                }
            }

            var testing = _test != null;
            var control = _settings.IsConfigured && (testing || (_settings.Enabled && schedule != null && schedule.Enabled)) && mode != ControlMode.NoGame;
            try
            {
                if (_snapshot != null && (!control || _snapshot.Selection != Selection()))
                {
                    await RestoreAsync(utcNow, token).ConfigureAwait(false);
                    Succeeded();
                }
                if (!control)
                {
                    _target = null;
                    _error = null;
                    await RepeatAsync(utcNow, token).ConfigureAwait(false);
                    return;
                }
                if (_plan == null) { await TakeOverAsync(utcNow, token).ConfigureAwait(false); }
                await ApplyAsync(mode, game.TimeOfDay, schedule, testing, utcNow, token).ConfigureAwait(false);
                await RepeatAsync(utcNow, token).ConfigureAwait(false);
            }
            catch (HueException ex)
            {
                if (testing) { EndTest(CycleTestResult.Failed); }
                await FailedAsync(ex, utcNow, token).ConfigureAwait(false);
            }
        }

        // ---------- Take over ----------

        private string Selection()
        {
            var lights = _settings.WholeRoom ? "*" : string.Join(",", _settings.LightIds.OrderBy(x => x, StringComparer.Ordinal));
            var plugs = string.Join(",", _settings.PlugIds.OrderBy(x => x, StringComparer.Ordinal));
            return string.Join("|", _settings.BridgeId, _settings.RoomId, lights, _settings.SwitchOffOthers, plugs);
        }

        private IHueBridge Bridge()
        {
            var bridge = _bridge();
            if (bridge == null) { throw new HueException(HueError.Unauthorized, "No bridge paired"); }
            return bridge;
        }

        private async Task TakeOverAsync(DateTime utcNow, CancellationToken token)
        {
            var bridge = Bridge();
            var selection = Selection();
            var room = (await bridge.GetRoomsAsync(token).ConfigureAwait(false)).FirstOrDefault(r => r.Id == _settings.RoomId);
            if (room == null) { throw new HueException(HueError.NotFound, "The selected room no longer exists"); }

            var inRoom = (await bridge.GetLightsAsync(token).ConfigureAwait(false)).Where(room.Contains).ToList();
            // If the lights are still being restored, the state they are supposed to get counts.
            foreach (var light in inRoom)
            {
                SwitchRepeat repeat;
                if (_repeats.TryGetValue(light.Id, out repeat)) { light.On = repeat.On; }
            }
            var dimmable = inRoom.Where(l => l.CanDim).OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var ids = _settings.LightIds;
            var lights = _settings.WholeRoom ? dimmable : dimmable.Where(l => ids.Contains(l.Id)).ToList();
            // Smart plugs count as lights, too. Only those selected explicitly are switched: the sim itself could be connected to one.
            var plugIds = _settings.PlugIds;
            var plugs = inRoom.Where(l => !l.CanDim && plugIds.Contains(l.Id)).ToList();
            if (lights.Count == 0) { throw new HueException(HueError.NotFound, "None of the selected lights can be controlled"); }

            // After a crash, the snapshot from before the crash stays valid.
            if (_snapshot == null)
            {
                var saved = dimmable.Concat(plugs).ToList();
                var snapshot = new LightSnapshot { BridgeId = _settings.BridgeId, Selection = selection, Lights = saved };
                SaveSnapshot(snapshot);
                _snapshot = snapshot;
                Log.Info("Control started: " + lights.Count + " lights, state of " + saved.Count + " devices saved");
            }

            // Everything else that would disturb the effect. Lights switched on by hand later stay on.
            var others = (_settings.SwitchOffOthers ? dimmable.Except(lights) : Enumerable.Empty<HueLight>()).Concat(plugs);
            foreach (var other in others.Where(l => l.On))
            {
                var body = other.CanDim ? Fade(_settings.FadeSeconds * 1000) : new JObject();
                body["on"] = OnState(false);
                await PutLightAsync(bridge, other.Id, body, token).ConfigureAwait(false);
                QueueRepeat(other.Id, false, SwitchOffBody(), other.CanDim ? _settings.FadeSeconds * 1000 : 0, utcNow);
            }

            _switchedOff.Clear();
            _lastSent = null;
            _plan = new Plan
            {
                Lights = lights,
                GroupId = _settings.WholeRoom && dimmable.Count == inRoom.Count ? room.GroupedLightId : ""
            };
        }

        // ---------- Follow the daylight ----------

        private async Task ApplyAsync(ControlMode mode, double? time, SimSchedule schedule, bool testing, DateTime utcNow, CancellationToken token)
        {
            var interval = testing ? TestInterval() : _settings.IntervalSeconds;
            // The mode is delayed a little; keep the last value while the time is missing for a moment.
            if (mode == ControlMode.Driving && (!time.HasValue || schedule == null)) { return; }

            var followsDaylight = mode == ControlMode.Driving;
            var target = followsDaylight
                ? DaylightCurve.Target(time.Value, schedule, _settings.NightBrightness, _settings.DayBrightness, _settings.MinimumBrightness)
                : new LightTarget { Brightness = _settings.IdleBrightness };

            var elapsed = utcNow - _lastSentUtc;
            var modeChanged = !_lastSent.HasValue || followsDaylight != _lastFollowsDaylight;
            if (elapsed < MinCommandDistance) { return; }
            if (!modeChanged && elapsed < RepeatAfter)
            {
                var changed = Math.Abs(target.Brightness - _lastSent.Value.Brightness) >= 0.5 || target.IsOff != _lastSent.Value.IsOff;
                if (!changed || elapsed < TimeSpan.FromSeconds(interval)) { return; }
            }

            // While driving, the bridge fades until the next command, so that no steps are visible.
            var fadeMs = followsDaylight && !modeChanged ? (int)(interval * 1000) : _settings.FadeSeconds * 1000;
            // At the fast pace of the test, the delay of the loop would be visible as a short stop.
            if (testing && followsDaylight && !modeChanged) { fadeMs += (int)LoopDelay.TotalMilliseconds; }
            await SendAsync(target, fadeMs, utcNow, token).ConfigureAwait(false);
            _lastSent = target;
            _lastSentUtc = utcNow;
            _fadeEndUtc = utcNow.AddMilliseconds(fadeMs);
            _lastFollowsDaylight = followsDaylight;
            _target = target.IsOff ? 0 : target.Brightness;
            Succeeded();
        }

        /// <summary>Many single lights need more than a second for one pass (command plus delay per light).</summary>
        private double TestInterval()
        {
            var single = !_settings.TurnOnLights || _plan.GroupId.Length == 0;
            return single ? Math.Max(CycleTest.IntervalSeconds, _plan.Lights.Count * 0.15) : CycleTest.IntervalSeconds;
        }

        private async Task SendAsync(LightTarget target, int fadeMs, DateTime utcNow, CancellationToken token)
        {
            var bridge = Bridge();
            var ids = _plan.Lights.Select(l => l.Id).ToList();
            var off = new HashSet<string>(_switchedOff);

            // Read the real state from time to time: lights may have been switched by hand.
            if (!_settings.TurnOnLights || !_lastSent.HasValue || utcNow - _lastCheckUtc >= RepeatAfter)
            {
                off = new HashSet<string>((await bridge.GetLightsAsync(token).ConfigureAwait(false)).Where(l => !l.On).Select(l => l.Id));
                _lastCheckUtc = utcNow;
                // Lights that are off stay off, except those switched off by the plugin itself (0 %).
                if (!_settings.TurnOnLights) { ids = ids.Where(id => !off.Contains(id) || _switchedOff.Contains(id)).ToList(); }
            }

            // "On" is only sent to lights that are off: some devices of other manufacturers change their
            // brightness for a moment with every "on", which looks like pumping while dimming.
            var offCount = ids.Count(off.Contains);
            var same = target.IsOff || offCount == 0 || offCount == ids.Count;
            if (_settings.TurnOnLights && _plan.GroupId.Length > 0 && same)
            {
                try { await bridge.PutGroupAsync(_plan.GroupId, TargetBody(target, offCount > 0, fadeMs), token).ConfigureAwait(false); }
                catch (HueException ex) when (ex.Error == HueError.NotFound)
                {
                    _plan = null;
                    throw;
                }
            }
            else
            {
                foreach (var id in ids)
                {
                    await PutLightAsync(bridge, id, TargetBody(target, off.Contains(id), fadeMs), token).ConfigureAwait(false);
                }
            }

            foreach (var id in ids)
            {
                SwitchRepeat repeat;
                if (target.IsOff)
                {
                    if (!_switchedOff.Contains(id)) { QueueRepeat(id, false, SwitchOffBody(), fadeMs, utcNow); }
                }
                else if (off.Contains(id)) { QueueRepeat(id, true, null, 0, utcNow); }
                else if (_repeats.TryGetValue(id, out repeat) && !repeat.On) { _repeats.Remove(id); }
            }

            if (target.IsOff) { _switchedOff.UnionWith(ids); }
            else { _switchedOff.Clear(); }
        }

        private static JObject TargetBody(LightTarget target, bool switchOn, int fadeMs)
        {
            var body = Fade(fadeMs);
            if (target.IsOff) { body["on"] = OnState(false); }
            else
            {
                if (switchOn) { body["on"] = OnState(true); }
                body["dimming"] = Dimming(target.Brightness);
            }
            return body;
        }

        private static JObject Fade(int fadeMs)
        {
            return new JObject { ["dynamics"] = new JObject { ["duration"] = fadeMs } };
        }

        private static JObject OnState(bool on)
        {
            return new JObject { ["on"] = on };
        }

        private static JObject Dimming(double brightness)
        {
            return new JObject { ["brightness"] = Math.Round(brightness, 2) };
        }

        /// <summary>Command for one light. A single light that is gone or rejects the command does not stop the others.</summary>
        private async Task PutLightAsync(IHueBridge bridge, string id, JObject body, CancellationToken token)
        {
            try { await bridge.PutLightAsync(id, body, token).ConfigureAwait(false); }
            catch (HueException ex) when (ex.Error == HueError.NotFound || ex.Error == HueError.Rejected)
            {
                Log.Warn("Light " + id + " skipped: " + ex.Message);
            }
            await _delay(LightDelay, token).ConfigureAwait(false);
        }

        // ---------- Additional switching commands ----------

        /// <summary>A new command replaces the outstanding repetitions of the same light.</summary>
        private void QueueRepeat(string id, bool on, JObject body, int fadeMs, DateTime utcNow)
        {
            _repeats.Remove(id);
            if (!_settings.RepeatSwitching) { return; }
            // Repeating "off" earlier would cut the fade short.
            var delay = TimeSpan.FromMilliseconds(Math.Max(SwitchRepeatDelay.TotalMilliseconds, fadeMs));
            _repeats[id] = new SwitchRepeat { On = on, Body = body, Left = _settings.RepeatCount, NextUtc = utcNow + delay };
        }

        /// <summary>
        /// Repeats switching commands without asking the bridge first: it may already report the
        /// new state although the light has missed the command.
        /// </summary>
        private async Task RepeatAsync(DateTime utcNow, CancellationToken token)
        {
            if (!_settings.RepeatSwitching || !_settings.IsPaired) { _repeats.Clear(); }
            foreach (var id in _repeats.Where(r => r.Value.NextUtc <= utcNow).Select(r => r.Key).ToList())
            {
                var repeat = _repeats[id];
                var body = repeat.Body;
                if (body == null)
                {
                    // After an error, the current value has to be sent first.
                    if (!_lastSent.HasValue || _lastSent.Value.IsOff) { continue; }
                    // Continue a running fade instead of jumping to its end.
                    body = TargetBody(_lastSent.Value, true, (int)Math.Max(400, (_fadeEndUtc - utcNow).TotalMilliseconds));
                }
                // Count before sending, so that nothing is switched much later if the bridge is not reachable.
                repeat.Left--;
                repeat.NextUtc = utcNow + SwitchRepeatDelay;
                if (repeat.Left <= 0) { _repeats.Remove(id); }
                await PutLightAsync(Bridge(), id, body, token).ConfigureAwait(false);
            }
        }

        /// <summary>SimHub closes: as many repetitions as possible within the time limit.</summary>
        private async Task FinishRepeatsAsync(CancellationToken token)
        {
            try
            {
                while (_repeats.Count > 0)
                {
                    await RepeatAsync(DateTime.UtcNow, token).ConfigureAwait(false);
                    if (_repeats.Count > 0) { await Task.Delay(LoopDelay, token).ConfigureAwait(false); }
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException || ex is HueException) { }
            _repeats.Clear();
        }

        private static JObject SwitchOffBody()
        {
            return new JObject { ["on"] = OnState(false) };
        }

        // ---------- Restore ----------

        private async Task RestoreAsync(DateTime utcNow, CancellationToken token)
        {
            var snapshot = _snapshot;
            if (snapshot == null) { return; }
            if (!_settings.IsPaired || snapshot.BridgeId != _settings.BridgeId)
            {
                Log.Warn("Saved light state discarded: it belongs to a bridge that is no longer paired");
                ClearSnapshot();
                return;
            }

            var bridge = Bridge();
            var current = (await bridge.GetLightsAsync(token).ConfigureAwait(false)).ToDictionary(l => l.Id);
            foreach (var saved in snapshot.Lights)
            {
                HueLight now;
                if (!current.TryGetValue(saved.Id, out now)) { continue; }
                var switched = saved.On != now.On || _repeats.ContainsKey(saved.Id);
                JObject last = null;
                foreach (var body in RestoreBodies(saved, now, _settings.FadeSeconds * 1000))
                {
                    await PutLightAsync(bridge, saved.Id, body, token).ConfigureAwait(false);
                    last = body;
                }
                if (switched) { QueueRepeat(saved.Id, saved.On, last, saved.On && saved.CanDim ? _settings.FadeSeconds * 1000 : 0, utcNow); }
            }
            ClearSnapshot();
            Log.Info("Control ended, state of " + snapshot.Lights.Count + " devices restored");
        }

        /// <summary>
        /// Commands that restore a light. On/off and brightness are always sent, as the bridge may still report
        /// old values shortly after a command; the color only if it differs, so that effects are not interrupted.
        /// </summary>
        internal static IEnumerable<JObject> RestoreBodies(HueLight saved, HueLight now, int fadeMs)
        {
            if (!saved.On)
            {
                // Set the old brightness first so that it applies when the light is switched on the next time.
                // If the light is already off, this depends on the lamp; switching it on for this would be a visible flash.
                if (saved.Brightness.HasValue && saved.Brightness.Value > 0
                    && (now.On || Math.Abs(saved.Brightness.Value - (now.Brightness ?? 0)) >= 0.5))
                {
                    var dim = Fade(0);
                    dim["dimming"] = Dimming(saved.Brightness.Value);
                    yield return dim;
                }
                yield return new JObject { ["on"] = OnState(false) };
                yield break;
            }

            var body = saved.CanDim ? Fade(fadeMs) : new JObject();
            body["on"] = OnState(true);
            if (saved.Brightness.HasValue) { body["dimming"] = Dimming(saved.Brightness.Value); }
            if (!saved.HasGradient)
            {
                if (saved.Mirek.HasValue)
                {
                    if (now.Mirek != saved.Mirek) { body["color_temperature"] = new JObject { ["mirek"] = saved.Mirek.Value }; }
                }
                else if (saved.X.HasValue && saved.Y.HasValue
                    && (now.Mirek.HasValue || Differs(now.X, saved.X.Value) || Differs(now.Y, saved.Y.Value)))
                {
                    body["color"] = new JObject { ["xy"] = new JObject { ["x"] = saved.X.Value, ["y"] = saved.Y.Value } };
                }
            }
            yield return body;
        }

        private static bool Differs(double? a, double b)
        {
            return !a.HasValue || Math.Abs(a.Value - b) > 0.002;
        }

        private void ClearSnapshot()
        {
            _snapshot = null;
            _plan = null;
            _lastSent = null;
            _target = null;
            _switchedOff.Clear();
            try { File.Delete(_snapshotPath); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Log.Warn("Saved light state could not be deleted: " + ex.Message); }
        }

        private void SaveSnapshot(LightSnapshot snapshot)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_snapshotPath));
                File.WriteAllText(_snapshotPath, JsonConvert.SerializeObject(snapshot));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // The state is still in memory; only the recovery after a crash is missing.
                Log.Warn("Light state could not be saved: " + ex.Message);
            }
        }

        private void LoadSnapshot()
        {
            try
            {
                if (!File.Exists(_snapshotPath)) { return; }
                var snapshot = JsonConvert.DeserializeObject<LightSnapshot>(File.ReadAllText(_snapshotPath));
                if (snapshot != null && snapshot.Lights != null) { _snapshot = snapshot; }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
            {
                Log.Warn("Saved light state could not be read: " + ex.Message);
            }
        }

        // ---------- Errors ----------

        private void Succeeded()
        {
            if (_error != null) { Log.Info("Bridge available again"); }
            _error = null;
            _failures = 0;
        }

        private async Task FailedAsync(HueException ex, DateTime utcNow, CancellationToken token)
        {
            if (LastError != ex.Error) { Log.Warn("Bridge: " + ex.Message); }
            _error = ex.Error;
            // Send the current value as soon as the bridge is available again.
            _lastSent = null;
            _retryUtc = utcNow.AddSeconds(RetrySeconds[Math.Min(_failures, RetrySeconds.Length - 1)]);
            _failures++;
            if (ex.Error == HueError.Unreachable && _failures >= 3 && _rediscover != null && utcNow - _rediscoverUtc > RediscoverEvery)
            {
                _rediscoverUtc = utcNow;
                if (await _rediscover(token).ConfigureAwait(false)) { _retryUtc = DateTime.MinValue; }
            }
        }
    }
}
