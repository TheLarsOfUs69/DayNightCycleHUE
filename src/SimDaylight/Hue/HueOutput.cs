using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace User.SimDaylightPlugin.Hue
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
    /// Controls the Hue lights: saves their state when a game starts, follows the daylight and restores the saved state when the game
    /// ends or the plugin is switched off. All commands for the control run one after the other in a single loop.
    /// </summary>
    public sealed class HueOutput
    {
        internal static readonly TimeSpan LoopDelay = TimeSpan.FromMilliseconds(250);
        /// <summary>The bridge accepts about 10 light commands per second ...</summary>
        private static readonly TimeSpan LightDelay = TimeSpan.FromMilliseconds(110);
        /// <summary>... and one group command per second.</summary>
        private static readonly TimeSpan MinCommandDistance = TimeSpan.FromSeconds(1);
        /// <summary>The preview only concerns a few lights and should follow the mouse.</summary>
        private static readonly TimeSpan PreviewDistance = TimeSpan.FromMilliseconds(400);
        /// <summary>Lights that were off fade out in this time when SimHub closes.</summary>
        private const int ClosingFadeMs = 500;
        /// <summary>A changed maximum brightness is visible while the slider is being moved.</summary>
        private const int MaximumFadeMs = 400;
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

        /// <summary>What the color lights show during a preview.</summary>
        private sealed class Shown
        {
            public HashSet<string> Ids;
            /// <summary>Lights that are off at the moment.</summary>
            public HashSet<string> Off;
            /// <summary>Lights that were off and are to stay off according to the settings.</summary>
            public List<string> WereOff;
            public ColorPreview Preview;
            public double Brightness;
            public Dictionary<string, int> Maximums;
            public DateTime SentUtc;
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
        private readonly Action _failed;
        private readonly HashSet<string> _switchedOff = new HashSet<string>();
        /// <summary>Lights that show a color of the plugin and have to get their own one back.</summary>
        private readonly HashSet<string> _colored = new HashSet<string>();
        private readonly Dictionary<string, SwitchRepeat> _repeats = new Dictionary<string, SwitchRepeat>();

        private volatile LightSnapshot _snapshot;
        private volatile bool _wake;
        private volatile bool _resend;
        private volatile object _target;
        private volatile object _highest;
        private volatile object _error;

        /// <summary>Brightness last sent to each light that follows the daylight; lights that stay off are missing.</summary>
        private readonly Dictionary<string, double> _sent = new Dictionary<string, double>();
        private Plan _plan;
        private Shown _shown;
        private LightTarget? _lastSent;
        private HashSet<string> _lastColorIds = new HashSet<string>();
        private Dictionary<string, int> _lastMaximums;
        private LightSnapshot _restored;
        private DateTime _restoredUtc = DateTime.MinValue;
        private DateTime _lastCheckUtc = DateTime.MinValue;
        private ControlMode _lastMode;
        private bool _lastWasTransition;
        private LightTest _lastTest;
        private int _lastPass;
        private DateTime _lastSentUtc = DateTime.MinValue;
        private DateTime _fadeEndUtc = DateTime.MinValue;
        private DateTime _retryUtc = DateTime.MinValue;
        private DateTime _rediscoverUtc = DateTime.MinValue;
        private int _failures;

        /// <param name="bridge">Returns the current connection, or null if no bridge is paired.</param>
        /// <param name="rediscover">Searches the paired bridge under a new address; may be null.</param>
        /// <param name="delay">Replaced in the tests.</param>
        /// <param name="failed">Called when the bridge cannot be used.</param>
        public HueOutput(PluginSettings settings, Func<IHueBridge> bridge, string snapshotPath,
            Func<CancellationToken, Task<bool>> rediscover, Func<TimeSpan, CancellationToken, Task> delay, Action failed)
        {
            _settings = settings;
            _bridge = bridge;
            _snapshotPath = snapshotPath;
            _rediscover = rediscover;
            _delay = delay ?? Task.Delay;
            _failed = failed;
            LoadSnapshot();
        }

        // ---------- State for UI and properties ----------

        /// <summary>The plugin has taken over the lights and still has to restore them.</summary>
        public bool IsControlling { get { return _snapshot != null; } }

        /// <summary>Brightness last requested; null while the lights are not controlled.</summary>
        public double? TargetBrightness { get { return (double?)_target; } }

        /// <summary>Highest brightness of the controlled lights, with Light Boost and preview; null while none is controlled.</summary>
        public double? HighestBrightness { get { return (double?)_highest; } }

        /// <summary>Error of the last access to the bridge; null if it was successful.</summary>
        public HueError? LastError { get { return (HueError?)_error; } }

        /// <summary>Skips a waiting time after an error, e.g. after settings have changed.</summary>
        public void Wake()
        {
            _wake = true;
        }

        /// <summary>The next value applies without waiting for the interval.</summary>
        public void Resend()
        {
            _resend = true;
        }

        // ---------- Lifecycle ----------

        /// <summary>Restores the lights when SimHub closes; the loop must have ended.</summary>
        public async Task CloseAsync(CancellationToken token)
        {
            if (_snapshot != null) { await RestoreAsync(DateTime.UtcNow, token, true).ConfigureAwait(false); }
            await FinishRepeatsAsync(token).ConfigureAwait(false);
        }

        /// <summary>One pass of the loop.</summary>
        public async Task StepAsync(LightFrame frame, DateTime utcNow, CancellationToken token)
        {
            if (_wake)
            {
                _wake = false;
                _retryUtc = DateTime.MinValue;
            }
            if (_resend)
            {
                _resend = false;
                _lastSent = null;
            }
            if (utcNow < _retryUtc) { return; }

            var active = _settings.IsHueConfigured && frame.IsActive;
            var preview = _settings.IsHueConfigured ? frame.Preview : null;
            // Without a game, only the lights of the preview are taken over.
            var onlyPreview = preview != null && !active;
            var control = active || onlyPreview;
            // The calibration takes over the same devices as the control, so that everything that is off while driving is off here, too.
            var limited = onlyPreview && !preview.IsCalibration ? preview : null;
            try
            {
                if (_snapshot != null && (!control || _snapshot.Selection != Selection(limited)))
                {
                    await RestoreAsync(utcNow, token).ConfigureAwait(false);
                    Succeeded();
                }
                if (!control)
                {
                    _target = null;
                    _highest = null;
                    _error = null;
                    await RepeatAsync(utcNow, token).ConfigureAwait(false);
                    return;
                }
                if (_plan == null) { await TakeOverAsync(limited, utcNow, token).ConfigureAwait(false); }
                if (_plan == null) { return; }
                var shown = preview != null ? _plan.Lights.Where(l => preview.Includes(l.CanColor && UsesColor(l))).ToList() : new List<HueLight>();
                if (_shown != null && !_shown.Ids.SetEquals(shown.Select(l => l.Id))) { await EndPreviewAsync(token).ConfigureAwait(false); }
                if (shown.Count > 0) { await PreviewAsync(preview, shown, utcNow, token).ConfigureAwait(false); }
                if (active) { await ApplyAsync(frame, utcNow, token).ConfigureAwait(false); }
                UpdateHighest();
                await RepeatAsync(utcNow, token).ConfigureAwait(false);
            }
            catch (HueException ex)
            {
                await FailedAsync(ex, utcNow, token).ConfigureAwait(false);
                if (_failed != null) { _failed(); }
            }
        }

        private void UpdateHighest()
        {
            var values = _sent.Where(s => _shown == null || !_shown.Ids.Contains(s.Key)).Select(s => s.Value).ToList();
            if (_shown != null) { values.AddRange(_shown.Ids.Select(id => _shown.Off.Contains(id) ? 0 : PluginSettings.Reduce(_shown.Brightness, _settings.MaximumOf(id)))); }
            // Before the first command, nothing is known yet.
            if (values.Count > 0 || _lastSent.HasValue) { _highest = values.DefaultIfEmpty(0).Max(); }
        }

        // ---------- Take over ----------

        /// <param name="preview">Null for the control and the calibration.</param>
        private string Selection(ColorPreview preview)
        {
            var lights = _settings.WholeRoom ? "*" : string.Join(",", _settings.LightIds.OrderBy(x => x, StringComparer.Ordinal));
            var plugs = string.Join(",", _settings.PlugIds.OrderBy(x => x, StringComparer.Ordinal));
            var selection = string.Join("|", _settings.BridgeId, _settings.RoomId, lights, _settings.SwitchOffOthers, plugs);
            return preview != null ? "preview|" + string.Join(",", _settings.ColorExcludedIds) + "|" + selection : selection;
        }

        private bool UsesColor(HueLight light)
        {
            return (light.CanWhite || light.CanColor) && !_settings.ColorExcludedIds.Contains(light.Id);
        }

        private IHueBridge Bridge()
        {
            var bridge = _bridge();
            if (bridge == null) { throw new HueException(HueError.Unauthorized, "No bridge paired"); }
            return bridge;
        }

        /// <param name="preview">Only its lights are concerned; nothing else is switched. Null for the control and the calibration.</param>
        private async Task TakeOverAsync(ColorPreview preview, DateTime utcNow, CancellationToken token)
        {
            var bridge = Bridge();
            var selection = Selection(preview);
            var room = (await bridge.GetRoomsAsync(token).ConfigureAwait(false)).FirstOrDefault(r => r.Id == _settings.RoomId);
            if (room == null) { throw new HueException(HueError.NotFound, "The selected room no longer exists"); }

            var inRoom = (await bridge.GetLightsAsync(token).ConfigureAwait(false)).Where(room.Contains).ToList();
            // If the lights are still being restored, the state they are supposed to get counts.
            var restoring = _restored != null && utcNow - _restoredUtc < TimeSpan.FromSeconds(_settings.TransitionSeconds + 3) ? _restored : new LightSnapshot();
            foreach (var light in inRoom)
            {
                var saved = restoring.Lights.FirstOrDefault(l => l.Id == light.Id);
                if (saved != null) { light.CopyState(saved); }
                SwitchRepeat repeat;
                if (_repeats.TryGetValue(light.Id, out repeat)) { light.On = repeat.On; }
            }
            var dimmable = inRoom.Where(l => l.CanDim).OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var ids = _settings.LightIds;
            var lights = _settings.WholeRoom ? dimmable : dimmable.Where(l => ids.Contains(l.Id)).ToList();
            // Smart plugs count as lights, too. Only those selected explicitly are switched: the sim itself could be connected to one.
            var plugIds = _settings.PlugIds;
            var plugs = inRoom.Where(l => !l.CanDim && plugIds.Contains(l.Id)).ToList();
            if (preview != null)
            {
                lights = lights.Where(l => l.CanColor && UsesColor(l)).ToList();
                if (lights.Count == 0) { return; }
                dimmable = lights;
                plugs.Clear();
            }
            if (lights.Count == 0) { throw new HueException(HueError.NotFound, "None of the selected lights can be controlled"); }

            // After a crash, the snapshot from before the crash stays valid.
            if (_snapshot == null)
            {
                var devices = dimmable.Concat(plugs).ToList();
                var snapshot = new LightSnapshot { BridgeId = _settings.BridgeId, Selection = selection, Lights = devices };
                SaveSnapshot(snapshot);
                _snapshot = snapshot;
                Log.Info((preview != null ? "Color preview started: " : "Control started: ") + lights.Count + " lights, state of " + devices.Count + " devices saved");
            }

            // Everything else that would disturb the effect. Lights switched on by hand later stay on.
            var others = (_settings.SwitchOffOthers ? dimmable.Except(lights) : Enumerable.Empty<HueLight>()).Concat(plugs);
            foreach (var other in others.Where(l => l.On))
            {
                var body = other.CanDim ? Fade(TransitionMs) : new JObject();
                body["on"] = OnState(false);
                await PutLightAsync(bridge, other.Id, body, token).ConfigureAwait(false);
                QueueRepeat(other.Id, false, SwitchOffBody(), other.CanDim ? TransitionMs : 0, utcNow);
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

        /// <summary>Fade for everything except the commands while driving.</summary>
        private int TransitionMs { get { return (int)(_settings.TransitionSeconds * 1000); } }

        private async Task ApplyAsync(LightFrame frame, DateTime utcNow, CancellationToken token)
        {
            var mode = frame.Mode;
            var testing = frame.Test != null;
            var useColor = frame.UsesColor(_settings);
            var colorIds = new HashSet<string>(_plan.Lights.Where(l => useColor && UsesColor(l)).Select(l => l.Id));
            var interval = testing ? TestInterval(colorIds.Count > 0) : _settings.IntervalSeconds;
            if (!frame.HasTarget) { return; }

            var followsDaylight = mode == ControlMode.Driving;
            var target = frame.Target(_settings, colorIds.Count > 0);

            var elapsed = utcNow - _lastSentUtc;
            // Switching the color control and a new pass of the glow test also apply immediately.
            var restarted = !ReferenceEquals(frame.Test, _lastTest) || (testing && frame.Test.Pass != _lastPass);
            var maximums = _settings.LightMaximums;
            var isSame = _lastSent.HasValue && mode == _lastMode && !restarted && colorIds.SetEquals(_lastColorIds);
            // The dictionary is always replaced as a whole.
            var isAdjusted = isSame && !ReferenceEquals(maximums, _lastMaximums);
            var modeChanged = !isSame || isAdjusted;
            // Menu and back apply at once, replacing a running fade; only commands for the whole room need the distance.
            var single = IsSingle || (colorIds.Count > 0 && colorIds.Count < _plan.Lights.Count);
            var switched = _lastSent.HasValue && mode != _lastMode && single;
            if (!switched && elapsed < MinCommandDistance) { return; }
            if (!modeChanged && elapsed < RepeatAfter)
            {
                // After a transition, the interval starts again at its end: nothing is cut short and the light does not stand still.
                var due = followsDaylight && _lastWasTransition ? _fadeEndUtc : _lastSentUtc.AddSeconds(interval);
                if (!target.Differs(_lastSent.Value) || utcNow < due) { return; }
            }

            // The test always fades until the next command, as its big steps would be visible otherwise.
            var fadeMs = followsDaylight && !modeChanged ? (int)((testing ? interval : _settings.CommandFadeSeconds) * 1000) : isAdjusted ? MaximumFadeMs : TransitionMs;
            // At the fast pace of the test, the delay of the loop would be visible as a short stop.
            if (testing && followsDaylight && !modeChanged) { fadeMs += (int)LoopDelay.TotalMilliseconds; }

            await SendAsync(target, colorIds, fadeMs, utcNow, token).ConfigureAwait(false);
            _lastSent = target;
            _lastColorIds = colorIds;
            _lastMaximums = maximums;
            _lastSentUtc = utcNow;
            _fadeEndUtc = utcNow.AddMilliseconds(fadeMs);
            _lastMode = mode;
            _lastTest = frame.Test;
            _lastPass = testing ? frame.Test.Pass : 0;
            _lastWasTransition = modeChanged;
            _target = target.IsOff ? 0 : target.Brightness;
            Succeeded();
        }

        /// <summary>Shows the color without a fade. Only lights that cannot show it go off and on again with a short one.</summary>
        private async Task PreviewAsync(ColorPreview preview, List<HueLight> lights, DateTime utcNow, CancellationToken token)
        {
            var bridge = Bridge();
            var brightness = preview.Brightness(_settings);
            var maximums = _settings.LightMaximums;
            if (_shown == null)
            {
                var off = new HashSet<string>((await bridge.GetLightsAsync(token).ConfigureAwait(false)).Where(l => !l.On).Select(l => l.Id));
                _shown = new Shown
                {
                    Ids = new HashSet<string>(lights.Select(l => l.Id)),
                    Off = off,
                    WereOff = lights.Select(l => l.Id).Where(id => !_settings.TurnOnLights && off.Contains(id) && !_switchedOff.Contains(id)).ToList()
                };
                _colored.UnionWith(lights.Where(UsesColor).Select(l => l.Id));
                // A repeated switching command would replace the preview.
                foreach (var light in lights) { _repeats.Remove(light.Id); }
            }
            else if (preview.IsSame(_shown.Preview) && brightness == _shown.Brightness && ReferenceEquals(maximums, _shown.Maximums)) { return; }
            else if (utcNow - _shown.SentUtc < PreviewDistance) { return; }

            var dark = lights.Where(l => preview.IsDark(l.CanColor && UsesColor(l))).ToList();
            await DarkenAsync(bridge, dark.Where(l => !_shown.Off.Contains(l.Id)).ToList(), token).ConfigureAwait(false);
            foreach (var light in lights.Except(dark))
            {
                var body = PreviewBody(preview, light, PluginSettings.Reduce(brightness, _settings.MaximumOf(light.Id)), _shown.Off.Contains(light.Id));
                await PutLightAsync(bridge, light.Id, body, token).ConfigureAwait(false);
                _shown.Off.Remove(light.Id);
            }
            _shown.Preview = preview;
            _shown.Brightness = brightness;
            _shown.Maximums = maximums;
            _shown.SentUtc = utcNow;
            Succeeded();
        }

        /// <summary>Switches off lights that cannot show the color of the calibration.</summary>
        private async Task DarkenAsync(IHueBridge bridge, List<HueLight> lights, CancellationToken token)
        {
            // Lights that were off before the control get their own brightness and color back together with "off", as they ignore them afterwards.
            var own = lights.Select(l => _snapshot.Lights.FirstOrDefault(s => s.Id == l.Id && !s.On)).Where(s => s != null).ToList();
            foreach (var light in lights)
            {
                var body = FadeOutBody(ColorPreview.SwitchFadeMs);
                if (own.All(s => s.Id != light.Id))
                {
                    body = Fade(ColorPreview.SwitchFadeMs);
                    body["on"] = OnState(false);
                }
                await PutLightAsync(bridge, light.Id, body, token).ConfigureAwait(false);
                _shown.Off.Add(light.Id);
                // Afterwards, it is not mistaken for a light switched off by hand.
                if (!_shown.WereOff.Contains(light.Id)) { _switchedOff.Add(light.Id); }
            }
            if (own.Count == 0) { return; }
            await _delay(TimeSpan.FromMilliseconds(ColorPreview.SwitchFadeMs), token).ConfigureAwait(false);
            foreach (var saved in own) { await PutLightAsync(bridge, saved.Id, RestoreBody(saved, new HueLight { On = true }, 0, _colored.Contains(saved.Id)), token).ConfigureAwait(false); }
        }

        /// <summary>The bridge replaces 0 % by the lowest brightness of the light; it stays on.</summary>
        private JObject PreviewBody(ColorPreview preview, HueLight light, double brightness, bool switchOn)
        {
            var body = Fade(switchOn && preview.IsCalibration && !(light.CanColor && UsesColor(light)) ? ColorPreview.SwitchFadeMs : 0);
            if (switchOn) { body["on"] = OnState(true); }
            body["dimming"] = Dimming(brightness);
            if (UsesColor(light)) { AddColor(body, light, preview.Target); }
            return body;
        }

        /// <summary>The lights follow the control again.</summary>
        private async Task EndPreviewAsync(CancellationToken token)
        {
            foreach (var id in _shown.WereOff) { await PutLightAsync(Bridge(), id, SwitchOffBody(), token).ConfigureAwait(false); }
            _shown = null;
            _lastSent = null;
        }

        /// <summary>The lights cannot be controlled with one command for the whole room.</summary>
        private bool IsSingle
        {
            get { return !_settings.TurnOnLights || _plan.GroupId.Length == 0 || _plan.Lights.Select(l => _settings.MaximumOf(l.Id)).Distinct().Count() > 1; }
        }

        /// <summary>Many single lights need more than a second for one pass (command plus delay per light).</summary>
        private double TestInterval(bool withColor)
        {
            // With color, lights with different capabilities need different commands.
            var single = withColor || IsSingle;
            return single ? Math.Max(LightTest.IntervalSeconds, _plan.Lights.Count * 0.15) : LightTest.IntervalSeconds;
        }

        private async Task SendAsync(LightTarget target, HashSet<string> colorIds, int fadeMs, DateTime utcNow, CancellationToken token)
        {
            var bridge = Bridge();
            // Lights of a running preview are left out.
            var lights = _plan.Lights.Where(l => _shown == null || !_shown.Ids.Contains(l.Id)).ToList();
            var off = new HashSet<string>(_switchedOff);

            // Read the real state from time to time: lights may have been switched by hand.
            if (!_settings.TurnOnLights || !_lastSent.HasValue || utcNow - _lastCheckUtc >= RepeatAfter)
            {
                off = new HashSet<string>((await bridge.GetLightsAsync(token).ConfigureAwait(false)).Where(l => !l.On).Select(l => l.Id));
                _lastCheckUtc = utcNow;
                // Lights that are off stay off, except those switched off by the plugin itself (0 %).
                if (!_settings.TurnOnLights) { lights = lights.Where(l => !off.Contains(l.Id) || _switchedOff.Contains(l.Id)).ToList(); }
            }

            // In the dark, only the color lights show the glow; the others are off already and need no command.
            Func<HueLight, bool> isOff = l => BrightnessFor(target, l, colorIds) <= 0;
            var controlled = lights;
            var isMixed = lights.Any(isOff) && !lights.All(isOff);
            if (isMixed) { lights = lights.Where(l => !isOff(l) || !off.Contains(l.Id)).ToList(); }

            // "On" is only sent to lights that are off: some devices of other manufacturers change their
            // brightness for a moment with every "on", which looks like pumping while dimming.
            // Before sending: after an error in between, some of them already show the new color.
            _colored.UnionWith(lights.Where(l => !isOff(l)).Select(l => l.Id).Where(colorIds.Contains));
            // Color lights that are off would go on in their last color, e.g. the menu glow, and fade from there.
            var started = new HashSet<string>();
            foreach (var light in lights.Where(l => !isOff(l) && fadeMs > 0 && off.Contains(l.Id) && l.CanColor && colorIds.Contains(l.Id) && !BeginsWithGlow(target, l, colorIds)))
            {
                await PutLightAsync(bridge, light.Id, StartBody(target, light), token).ConfigureAwait(false);
                started.Add(light.Id);
            }
            var bodies = lights.Select(l => TargetBody(target, l, colorIds, off.Contains(l.Id) && !started.Contains(l.Id), BeginsWithGlow(target, l, colorIds) ? 0 : fadeMs)).ToList();
            if (_settings.TurnOnLights && _plan.GroupId.Length > 0 && _shown == null && !isMixed && bodies.All(b => JToken.DeepEquals(b, bodies[0])))
            {
                try { await bridge.PutGroupAsync(_plan.GroupId, bodies[0], token).ConfigureAwait(false); }
                catch (HueException ex) when (ex.Error == HueError.NotFound)
                {
                    _plan = null;
                    throw;
                }
            }
            else
            {
                for (var i = 0; i < lights.Count; i++)
                {
                    await PutLightAsync(bridge, lights[i].Id, bodies[i], token).ConfigureAwait(false);
                }
            }
            _sent.Clear();
            foreach (var light in controlled)
            {
                var id = light.Id;
                _sent[id] = BrightnessFor(target, light, colorIds);
                if (isOff(light))
                {
                    if (_switchedOff.Add(id)) { QueueRepeat(id, false, SwitchOffBody(), fadeMs, utcNow); }
                    continue;
                }
                _switchedOff.Remove(id);
                // It has its own color back.
                if (!colorIds.Contains(id)) { _colored.Remove(id); }
                SwitchRepeat repeat;
                if (off.Contains(id)) { QueueRepeat(id, true, null, 0, utcNow); }
                else if (_repeats.TryGetValue(id, out repeat) && !repeat.On) { _repeats.Remove(id); }
            }
        }

        /// <summary>
        /// A color light goes on in the glow of the dawn. It would fade from its last color, e.g. a white; at the lowest brightness,
        /// it can start with the right one at once.
        /// </summary>
        private bool BeginsWithGlow(LightTarget target, HueLight light, HashSet<string> colorIds)
        {
            return _switchedOff.Contains(light.Id) && light.CanColor && colorIds.Contains(light.Id)
                && target.Glow > 0 && !target.IsColorOff && target.ColorBrightness <= _settings.MinimumBrightness + 10;
        }

        /// <summary>Switches a light on with the right color at the lowest brightness, from where it fades.</summary>
        private static JObject StartBody(LightTarget target, HueLight light)
        {
            var body = Fade(0);
            body["on"] = OnState(true);
            body["dimming"] = Dimming(0);
            AddColor(body, light, target);
            return body;
        }

        /// <summary>Only lights that can show the glow are boosted and on in the dark; 0 if the light is off.</summary>
        private double BrightnessFor(LightTarget target, HueLight light, HashSet<string> colorIds)
        {
            var brightness = light.CanColor && colorIds.Contains(light.Id)
                ? (target.IsColorOff ? 0 : target.ColorBrightness)
                : (target.IsOff ? 0 : target.Brightness);
            return PluginSettings.Reduce(brightness, _settings.MaximumOf(light.Id));
        }

        private JObject TargetBody(LightTarget target, HueLight light, HashSet<string> colorIds, bool switchOn, int fadeMs)
        {
            var body = Fade(fadeMs);
            var brightness = BrightnessFor(target, light, colorIds);
            if (brightness <= 0) { body["on"] = OnState(false); }
            else
            {
                if (switchOn) { body["on"] = OnState(true); }
                body["dimming"] = Dimming(brightness);
                if (colorIds.Contains(light.Id)) { AddColor(body, light, target); }
                else if (_colored.Contains(light.Id) && _snapshot != null)
                {
                    // The color control has just been switched off for this light.
                    var saved = _snapshot.Lights.FirstOrDefault(l => l.Id == light.Id);
                    if (saved != null) { AddSavedColor(body, saved); }
                }
            }
            return body;
        }

        /// <summary>Glow for lights with colors, otherwise the nearest white the light is capable of.</summary>
        internal static void AddColor(JObject body, HueLight light, LightTarget target)
        {
            if (light.CanWhite && (target.Glow < 0.01 || !light.CanColor))
            {
                body["color_temperature"] = Temperature((int)Math.Round(Math.Max(light.MirekMin.Value, Math.Min(light.MirekMax.Value, target.Mirek))));
            }
            else if (light.CanColor) { body["color"] = Color(target.Color); }
        }

        private static void AddSavedColor(JObject body, HueLight saved)
        {
            if (saved.Gradient.Count > 1)
            {
                var gradient = new JObject { ["points"] = new JArray(saved.Gradient.Select(p => new JObject { ["color"] = Color(p) })) };
                if (saved.GradientMode.Length > 0) { gradient["mode"] = saved.GradientMode; }
                body["gradient"] = gradient;
            }
            else if (saved.Mirek.HasValue) { body["color_temperature"] = Temperature(saved.Mirek.Value); }
            else if (saved.CanColor) { body["color"] = Color(new Xy(saved.X.Value, saved.Y.Value)); }
        }

        private static JObject Temperature(int mirek)
        {
            return new JObject { ["mirek"] = mirek };
        }

        private static JObject Color(Xy color)
        {
            return new JObject { ["xy"] = new JObject { ["x"] = Math.Round(color.X, 4), ["y"] = Math.Round(color.Y, 4) } };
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
                    var light = _plan != null ? _plan.Lights.FirstOrDefault(l => l.Id == id) : null;
                    if (light == null || !_lastSent.HasValue || BrightnessFor(_lastSent.Value, light, _lastColorIds) <= 0) { continue; }
                    // Continue a running fade instead of jumping to its end.
                    body = TargetBody(_lastSent.Value, light, _lastColorIds, true, (int)Math.Max(400, (_fadeEndUtc - utcNow).TotalMilliseconds));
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

        /// <summary>
        /// Lights that were off fade out in their current color first. Their own brightness and color are only accepted together with "off"
        /// or while they are on, which would be visible as a flash at full brightness.
        /// </summary>
        /// <param name="closing">SimHub closes: there is only time for a short fade.</param>
        private async Task RestoreAsync(DateTime utcNow, CancellationToken token, bool closing = false)
        {
            var snapshot = _snapshot;
            if (snapshot == null) { return; }
            if (!_settings.IsPaired || snapshot.BridgeId != _settings.BridgeId)
            {
                Log.Warn("Saved light state discarded: it belongs to a bridge that is no longer paired");
                ClearSnapshot();
                return;
            }

            // Nothing is controlled any more, the overview shows no values.
            _target = null;
            _highest = null;
            var bridge = Bridge();
            var current = (await bridge.GetLightsAsync(token).ConfigureAwait(false)).ToDictionary(l => l.Id);
            var lights = snapshot.Lights.Where(l => current.ContainsKey(l.Id)).ToList();
            var fading = lights.Where(l => !l.On && l.CanDim && current[l.Id].On).ToList();
            var fadeOutMs = closing ? Math.Min(ClosingFadeMs, TransitionMs) : TransitionMs;
            foreach (var saved in lights)
            {
                if (fading.Contains(saved)) { await PutLightAsync(bridge, saved.Id, FadeOutBody(fadeOutMs), token).ConfigureAwait(false); }
                else { await RestoreLightAsync(bridge, saved, current[saved.Id], utcNow, token).ConfigureAwait(false); }
            }
            if (fading.Count > 0) { await _delay(TimeSpan.FromMilliseconds(fadeOutMs), token).ConfigureAwait(false); }
            foreach (var saved in fading) { await RestoreLightAsync(bridge, saved, current[saved.Id], utcNow, token).ConfigureAwait(false); }
            ClearSnapshot();
            _restored = snapshot;
            _restoredUtc = utcNow;
            Log.Info("Control ended, state of " + snapshot.Lights.Count + " devices restored");
        }

        private async Task RestoreLightAsync(IHueBridge bridge, HueLight saved, HueLight now, DateTime utcNow, CancellationToken token)
        {
            var body = RestoreBody(saved, now, TransitionMs, _colored.Contains(saved.Id));
            await PutLightAsync(bridge, saved.Id, body, token).ConfigureAwait(false);
            if (saved.On != now.On || _repeats.ContainsKey(saved.Id)) { QueueRepeat(saved.Id, saved.On, body, saved.On && saved.CanDim ? TransitionMs : 0, utcNow); }
        }

        /// <summary>The bridge replaces 0 % by the lowest brightness of the light. It stays on, as it accepts no color afterwards otherwise.</summary>
        private static JObject FadeOutBody(int fadeMs)
        {
            var body = Fade(fadeMs);
            body["dimming"] = Dimming(0);
            return body;
        }

        /// <summary>
        /// Command that restores a light. On/off and brightness are always sent, as the bridge may still report
        /// old values shortly after a command; the color only if it differs, so that effects are not interrupted.
        /// </summary>
        /// <param name="colored">The plugin has changed the color: it is always sent.</param>
        internal static JObject RestoreBody(HueLight saved, HueLight now, int fadeMs, bool colored = false)
        {
            var restoreColor = colored || ColorDiffers(saved, now);
            if (!saved.On)
            {
                // In one command with "off", the light keeps the old brightness and color for the next time it is switched on.
                // If it is already off, it ignores them; switching it on for this would be a visible flash.
                var off = Fade(0);
                if (saved.Brightness.HasValue && saved.Brightness.Value > 0
                    && (now.On || Math.Abs(saved.Brightness.Value - (now.Brightness ?? 0)) >= 0.5))
                {
                    off["dimming"] = Dimming(saved.Brightness.Value);
                }
                if (restoreColor) { AddSavedColor(off, saved); }
                if (off.Count == 1) { return SwitchOffBody(); }
                off["on"] = OnState(false);
                return off;
            }

            var body = saved.CanDim ? Fade(fadeMs) : new JObject();
            body["on"] = OnState(true);
            if (saved.Brightness.HasValue) { body["dimming"] = Dimming(saved.Brightness.Value); }
            if (restoreColor) { AddSavedColor(body, saved); }
            return body;
        }

        private static bool ColorDiffers(HueLight saved, HueLight now)
        {
            const double tolerance = 0.002;
            if (saved.Gradient.Count > 1)
            {
                return saved.Gradient.Count != now.Gradient.Count || saved.Gradient.Where((p, i) => p.Differs(now.Gradient[i], tolerance)).Any();
            }
            if (saved.Mirek.HasValue) { return now.Mirek != saved.Mirek; }
            return saved.CanColor
                && (now.Mirek.HasValue || !now.CanColor || new Xy(saved.X.Value, saved.Y.Value).Differs(new Xy(now.X.Value, now.Y.Value), tolerance));
        }

        private void ClearSnapshot()
        {
            _snapshot = null;
            _plan = null;
            _shown = null;
            _lastSent = null;
            _target = null;
            _highest = null;
            _sent.Clear();
            _switchedOff.Clear();
            _colored.Clear();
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
            _shown = null;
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
