using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace User.SimDaylightPlugin.Govee
{
    /// <summary>
    /// Controls the Govee lights. They know no fades, so every step in between is sent, and they confirm nothing, so their state is
    /// checked. Every light is handled on its own: one that does not answer never holds up the others.
    /// </summary>
    public sealed class GoveeOutput
    {
        /// <summary>Distance of the commands while a light goes on; it keeps their order.</summary>
        private static readonly TimeSpan StageDelay = TimeSpan.FromMilliseconds(100);
        private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan CheckMissingEvery = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan CheckAfterSwitch = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan CheckAfterRestore = TimeSpan.FromMilliseconds(500);
        /// <summary>A light may report its old state for a moment after a command.</summary>
        private static readonly TimeSpan Settled = TimeSpan.FromMilliseconds(1500);
        private static readonly TimeSpan SwitchedByHandAfter = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan CorrectAgainAfter = TimeSpan.FromMinutes(1);
        private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(10);
        private const int MaxCorrections = 3;
        private const int ClosingFadeMs = 500;
        /// <summary>A changed maximum brightness is visible while the slider is being moved.</summary>
        private const int MaximumFadeMs = 300;
        /// <summary>The fades of the test must not end before the next command is ready.</summary>
        private const int TestReserveMs = 100;

        /// <summary>What a light shows. Mixing two of them results in a fade.</summary>
        private struct Look
        {
            /// <summary>In percent; below 0.5 the light is off.</summary>
            public double Brightness;
            /// <summary>Otherwise, the light keeps its own color.</summary>
            public bool HasColor;
            public double Mirek;
            public double Glow;
            public Xy GlowColor;
            /// <summary>The color of the light itself, which is only restored at the end of a fade.</summary>
            public GoveeColor? Exact;
            public double Exponent;

            public bool IsOff { get { return Brightness < 0.5; } }
            public GoveeColor Color { get { return Exact ?? GoveeColor.For(Mirek, Glow, GlowColor, Exponent); } }

            public static Look Of(GoveeState state, double exponent)
            {
                return new Look
                {
                    Brightness = state.On ? Math.Max(1, state.Brightness) : 0,
                    HasColor = state.HasColor,
                    Mirek = ColorMath.Mirek(state.Kelvin > 0 ? state.Kelvin : 4000),
                    Glow = state.Kelvin > 0 ? 0 : 1,
                    GlowColor = GoveeColor.ToXy(state.Red, state.Green, state.Blue, exponent),
                    Exponent = exponent,
                    Exact = state.Color
                };
            }

            public Look Towards(Look to, double share)
            {
                if (share >= 1) { return to; }
                var next = to;
                next.Brightness = Mix(Brightness, to.Brightness, share);
                if (!HasColor || !to.HasColor) { return next; }
                next.Exact = null;
                next.Mirek = Mix(Glow >= 1 ? to.Mirek : Mirek, to.Glow >= 1 ? Mirek : to.Mirek, share);
                next.Glow = Mix(Glow, to.Glow, share);
                next.GlowColor = Glow <= 0 ? to.GlowColor : to.Glow <= 0 ? GlowColor : GlowColor.Towards(to.GlowColor, share);
                return next;
            }

            private static double Mix(double from, double to, double share)
            {
                return from + (to - from) * share;
            }
        }

        /// <summary>A light that is off goes on in this order without a flash: lowest brightness, color, "on".</summary>
        private enum Stage { None, Color, Turn }

        private sealed class Lamp
        {
            public string Id;
            /// <summary>State before the control; null as long as the light has not been taken over.</summary>
            public GoveeState Saved;
            /// <summary>What the light shows is known.</summary>
            public bool IsSynced;
            public bool NoAnswer;

            public bool IsOn;
            /// <summary>Off by hand or from the beginning, and it is not to be switched on.</summary>
            public bool StaysOff;
            /// <summary>The plugin has changed the color.</summary>
            public bool Colored;
            public Stage Stage;
            public Look From, To;
            public DateTime StartUtc, EndUtc;
            /// <summary>-1 and null: send in any case.</summary>
            public int SentBrightness = -1;
            public GoveeColor? SentColor;
            public DateTime NextUtc, CommandUtc, SwitchUtc;
            /// <summary>Number of the target the light follows; -1 if it needs the current one.</summary>
            public int Version = -1;

            public ColorPreview Preview;
            public double PreviewBrightness;
            /// <summary>Maximum brightness that applies to the current target.</summary>
            public int Maximum = 100;
            /// <summary>Correction of the colors that applies to the current target or preview.</summary>
            public double Exponent;
            public bool StayedOff;

            /// <summary>Not controlled, only off.</summary>
            public bool IsSwitchedOff;
            /// <summary>The light has reported that it is off: if it is on later, it has been switched on by hand.</summary>
            public bool IsOffConfirmed;

            public bool IsRestoring;
            /// <summary>The light that was off before has its own color again and only has to go off.</summary>
            public bool IsPrepared;

            public Task<GoveeState> Question;
            public DateTime AskUtc, AskedUtc;
            public int Corrections;
            public DateTime CorrectedUtc;

            public double Share(DateTime utcNow)
            {
                return utcNow >= EndUtc ? 1 : Math.Max(0, (utcNow - StartUtc).TotalMilliseconds / (EndUtc - StartUtc).TotalMilliseconds);
            }

            public bool IsFading(DateTime utcNow) { return Stage != Stage.None || utcNow < EndUtc || NextUtc > utcNow; }
        }

        private readonly PluginSettings _settings;
        private readonly IGoveeLink _link;
        private readonly string _snapshotPath;
        private readonly Action _failed;
        private readonly Dictionary<string, Lamp> _lamps = new Dictionary<string, Lamp>();

        private volatile bool _wake;
        private volatile bool _resend;
        private volatile bool _isControlling;
        private volatile bool _hasFailed;
        private volatile object _error;
        private volatile object _targetBrightness;
        private volatile object _highest;
        private volatile HashSet<string> _held = new HashSet<string>();

        /// <summary>The current target of all lights with its fade.</summary>
        private LightTarget? _target;
        private int _version;
        private int _fadeMs;
        private bool _useColor;
        private string _lastColorIds = "";
        private ControlMode _lastMode;
        private LightTest _lastTest;
        private int _lastPass;
        private bool _lastWasTransition;
        private DateTime _targetUtc, _fadeEndUtc, _retryUtc;
        private bool _closing;

        public GoveeOutput(PluginSettings settings, IGoveeLink link, string snapshotPath, Action failed)
        {
            _settings = settings;
            _link = link;
            _snapshotPath = snapshotPath;
            _failed = failed;
            LoadSnapshot();
        }

        // ---------- State for UI and properties ----------

        /// <summary>Lights have been taken over and still have to be restored. Lights that do not answer do not count.</summary>
        public bool IsControlling { get { return _isControlling; } }
        /// <summary>This light still has to be restored.</summary>
        public bool IsHolding(string id) { return _held.Contains(id); }
        public double? TargetBrightness { get { return (double?)_targetBrightness; } }
        public double? HighestBrightness { get { return (double?)_highest; } }
        public GoveeError? LastError { get { return (GoveeError?)_error; } }
        /// <summary>None of the lights can be controlled.</summary>
        public bool HasFailed { get { return _hasFailed; } }

        /// <summary>Short only while something changes.</summary>
        public TimeSpan LoopDelay { get; private set; } = TimeSpan.FromMilliseconds(100);

        public void Wake() { _wake = true; }

        /// <summary>The next value applies without waiting for the interval.</summary>
        public void Resend() { _resend = true; }

        // ---------- Loop ----------

        /// <summary>One pass of the loop; never waits.</summary>
        public void Step(LightFrame frame, DateTime utcNow)
        {
            if (_wake)
            {
                _wake = false;
                _retryUtc = DateTime.MinValue;
            }
            if (_resend)
            {
                _resend = false;
                _target = null;
            }
            if (utcNow < _retryUtc) { return; }

            var known = _settings.GoveeLamps;
            var active = frame.IsActive;
            var preview = frame.Preview;
            // Everything that is off during the control is also off during the calibration.
            var switchesOff = active || (preview != null && preview.IsCalibration);
            var wanted = known.Where(l => l.IsControlled ? active || (preview != null && preview.Includes(l.UseColor)) : switchesOff && l.Use == GoveeUse.SwitchOff).ToDictionary(l => l.Id);
            foreach (var id in wanted.Keys.Where(id => !_lamps.ContainsKey(id))) { _lamps[id] = new Lamp { Id = id }; }
            foreach (var lamp in _lamps.Values.Where(l => !wanted.ContainsKey(l.Id)).ToList())
            {
                // A light that has been removed and does not answer can no longer be restored.
                if (lamp.Saved != null && (!lamp.NoAnswer || known.Any(l => l.Id == lamp.Id))) { continue; }
                _lamps.Remove(lamp.Id);
                if (lamp.Saved != null) { SaveSnapshot(); }
            }

            if (!active) { _target = null; }
            if (_lamps.Count == 0)
            {
                _error = null;
                Report(wanted, utcNow);
                return;
            }
            try { _link.Open(); }
            catch (GoveeException ex)
            {
                if (LastError != ex.Error) { Log.Warn("Govee: " + ex.Message); }
                _error = ex.Error;
                _retryUtc = utcNow + RetryAfter;
                Report(wanted, utcNow);
                return;
            }
            _error = null;

            if (active) { UpdateTarget(frame, utcNow); }
            foreach (var lamp in _lamps.Values.ToList())
            {
                GoveeLamp settings;
                wanted.TryGetValue(lamp.Id, out settings);
                Ask(lamp, utcNow);
                if (lamp.Saved == null || !lamp.IsSynced) { continue; }
                if (settings != null) { Follow(lamp, settings, preview, utcNow); }
                else { Restore(lamp, utcNow); }
                var perSecond = (known.FirstOrDefault(l => l.Id == lamp.Id) ?? new GoveeLamp()).StepsPerSecond;
                if (lamp.Saved != null) { Render(lamp, TimeSpan.FromSeconds(1.0 / perSecond), utcNow); }
            }
            Report(wanted, utcNow);
        }

        private void Report(Dictionary<string, GoveeLamp> wanted, DateTime utcNow)
        {
            _held = new HashSet<string>(_lamps.Values.Where(l => l.Saved != null && !l.NoAnswer).Select(l => l.Id));
            _isControlling = _held.Count > 0;
            var steered = new HashSet<string>(wanted.Values.Where(l => l.IsControlled).Select(l => l.Id));
            var controlled = _lamps.Values.Where(l => l.Saved != null && l.IsSynced && steered.Contains(l.Id)).ToList();
            var target = _target;
            _targetBrightness = controlled.Count > 0 && target.HasValue ? (target.Value.IsOff ? 0 : target.Value.Brightness) : (double?)null;
            _highest = controlled.Count > 0 && (target.HasValue || controlled.Any(l => l.Preview != null))
                ? controlled.Select(l => l.To.IsOff ? 0 : l.To.Brightness).Max() : (double?)null;
            _hasFailed = steered.Count > 0 && (_error != null || steered.All(id => _lamps[id].NoAnswer));
            LoopDelay = TimeSpan.FromMilliseconds(_lamps.Values.Any(l => l.Question != null || (l.IsSynced && l.IsFading(utcNow))) ? 20 : 100);
            if (_hasFailed && _failed != null) { _failed(); }
        }

        /// <summary>The same rhythm as for the Hue lights, so that both systems change together.</summary>
        private void UpdateTarget(LightFrame frame, DateTime utcNow)
        {
            if (!frame.HasTarget) { return; }
            _useColor = frame.UsesColor(_settings);
            var colorIds = _useColor ? string.Join(",", _settings.GoveeLamps.Where(l => l.UseColor).Select(l => l.Id)) : "";
            var testing = frame.Test != null;
            var interval = testing ? LightTest.IntervalSeconds : _settings.IntervalSeconds;
            var followsDaylight = frame.Mode == ControlMode.Driving;
            var target = frame.Target(_settings, _useColor);

            var restarted = !ReferenceEquals(frame.Test, _lastTest) || (testing && frame.Test.Pass != _lastPass);
            var changed = !_target.HasValue || frame.Mode != _lastMode || restarted || colorIds != _lastColorIds;
            if (!changed)
            {
                // After a transition, the interval starts again at its end.
                var due = followsDaylight && _lastWasTransition ? _fadeEndUtc : _targetUtc.AddSeconds(interval);
                if (!target.Differs(_target.Value) || utcNow < due) { return; }
            }
            _fadeMs = !followsDaylight || changed ? TransitionMs : testing ? (int)(interval * 1000) + TestReserveMs : _settings.CommandFadeSeconds * 1000;
            _target = target;
            _version++;
            _targetUtc = utcNow;
            _fadeEndUtc = utcNow.AddMilliseconds(_fadeMs);
            _lastColorIds = colorIds;
            _lastMode = frame.Mode;
            _lastTest = frame.Test;
            _lastPass = testing ? frame.Test.Pass : 0;
            _lastWasTransition = changed;
        }

        private int TransitionMs { get { return _closing ? Math.Min(ClosingFadeMs, (int)(_settings.TransitionSeconds * 1000)) : (int)(_settings.TransitionSeconds * 1000); } }

        // ---------- What a light should show ----------

        private void Follow(Lamp lamp, GoveeLamp settings, ColorPreview preview, DateTime utcNow)
        {
            if (lamp.IsRestoring)
            {
                lamp.IsRestoring = false;
                lamp.Version = -1;
                lamp.StaysOff = !lamp.IsOn && !lamp.Saved.On && !_settings.TurnOnLights;
            }
            if (settings.Use == GoveeUse.SwitchOff)
            {
                if (lamp.IsSwitchedOff) { return; }
                lamp.IsSwitchedOff = true;
                lamp.StaysOff = false;
                lamp.Preview = null;
                Fade(lamp, new Look(), TransitionMs, utcNow);
                return;
            }
            if (lamp.IsSwitchedOff)
            {
                lamp.IsSwitchedOff = false;
                lamp.Version = -1;
                lamp.StaysOff = !lamp.IsOn && !lamp.Saved.On && !_settings.TurnOnLights;
            }
            var exponent = _settings.GoveeExponent;
            if (preview != null && preview.Includes(settings.UseColor))
            {
                var brightness = preview.IsDark(settings.UseColor) ? 0 : Math.Max(1, PluginSettings.Reduce(preview.Brightness(_settings), settings.MaxBrightness));
                // Another color changes nothing for a lamp that does not show it, and must not restart its fade.
                var isSame = settings.UseColor ? lamp.Exponent == exponent && lamp.Preview != null && lamp.Preview.IsSame(preview) : lamp.Preview != null;
                if (isSame && lamp.PreviewBrightness == brightness) { return; }
                var isSwitching = !settings.UseColor && (brightness <= 0 || lamp.To.IsOff);
                if (lamp.Preview == null)
                {
                    lamp.StayedOff = lamp.StaysOff;
                    lamp.StaysOff = false;
                }
                lamp.Preview = preview;
                lamp.PreviewBrightness = brightness;
                lamp.Exponent = exponent;
                var shown = preview.Target;
                Fade(lamp, new Look { Brightness = brightness, HasColor = settings.UseColor, Mirek = shown.Mirek, Glow = shown.Glow, GlowColor = shown.GlowColor, Exponent = exponent },
                    isSwitching ? ColorPreview.SwitchFadeMs : 0, utcNow);
                return;
            }
            if (lamp.Preview != null)
            {
                lamp.Preview = null;
                lamp.Version = -1;
                lamp.StaysOff = lamp.StayedOff;
                if (lamp.StaysOff) { Fade(lamp, new Look(), TransitionMs, utcNow); }
            }
            var isAdjusted = lamp.Version >= 0 && (lamp.Maximum != settings.MaxBrightness || lamp.Exponent != exponent);
            if (lamp.StaysOff || !_target.HasValue || (lamp.Version == _version && !isAdjusted)) { return; }

            var target = _target.Value;
            var withColor = _useColor && settings.UseColor;
            var look = new Look
            {
                Brightness = withColor ? (target.IsColorOff ? 0 : target.ColorBrightness) : (target.IsOff ? 0 : target.Brightness),
                HasColor = withColor, Mirek = target.Mirek, Glow = target.Glow, GlowColor = target.GlowColor, Exponent = exponent
            };
            // However low the maximum is: a light that is on does not go off because of it.
            if (!look.IsOff) { look.Brightness = Math.Max(1, PluginSettings.Reduce(look.Brightness, settings.MaxBrightness)); }
            Fade(lamp, look, isAdjusted ? MaximumFadeMs : lamp.Version < 0 ? TransitionMs : _fadeMs, utcNow);
            lamp.Maximum = settings.MaxBrightness;
            lamp.Exponent = exponent;
            lamp.Version = _version;
        }

        private void Fade(Lamp lamp, Look look, int fadeMs, DateTime utcNow)
        {
            // It goes off in its current color.
            if (look.IsOff) { look.HasColor = false; }
            else if (!look.HasColor && lamp.Colored && lamp.Saved.HasColor)
            {
                // The color control has been switched off for this light.
                var own = Look.Of(lamp.Saved, _settings.GoveeExponent);
                own.Brightness = look.Brightness;
                look = own;
            }
            var now = lamp.From.Towards(lamp.To, lamp.Share(utcNow));
            if (!now.HasColor && lamp.SentColor.HasValue)
            {
                // The last color is still visible, whatever its origin.
                var sent = lamp.SentColor.Value;
                var shown = Look.Of(new GoveeState { On = true, Red = sent.Red, Green = sent.Green, Blue = sent.Blue, Kelvin = sent.Kelvin }, _settings.GoveeExponent);
                shown.Brightness = now.Brightness;
                now = shown;
            }
            lamp.From = now;
            lamp.To = look;
            lamp.StartUtc = utcNow;
            lamp.EndUtc = utcNow.AddMilliseconds(fadeMs);
        }

        // ---------- Commands ----------

        private void Render(Lamp lamp, TimeSpan distance, DateTime utcNow)
        {
            if (utcNow < lamp.NextUtc) { return; }
            if (!lamp.IsOn)
            {
                SwitchOn(lamp, utcNow);
                return;
            }
            var share = lamp.Share(utcNow);
            var look = lamp.From.Towards(lamp.To, share);
            var brightness = Percent(look.Brightness);
            if (brightness != lamp.SentBrightness)
            {
                _link.Brightness(lamp.Id, brightness);
                lamp.SentBrightness = brightness;
                lamp.CommandUtc = utcNow;
            }
            if (look.HasColor)
            {
                var color = look.Color;
                if (!lamp.SentColor.HasValue || color.Differs(lamp.SentColor.Value, share >= 1 ? 0 : 1, share >= 1 ? 0 : 20)) { SendColor(lamp, color, utcNow); }
            }
            if (lamp.To.IsOff && share >= 1)
            {
                SwitchOff(lamp, utcNow);
                return;
            }
            // Keeps the rhythm, although the loop is always a little late.
            if (utcNow < lamp.EndUtc) { lamp.NextUtc = utcNow - lamp.NextUtc < distance ? lamp.NextUtc + distance : utcNow + distance; }
        }

        private static int Percent(double brightness)
        {
            return Math.Max(1, Math.Min(100, (int)Math.Round(brightness)));
        }

        private void SendColor(Lamp lamp, GoveeColor color, DateTime utcNow)
        {
            _link.Color(lamp.Id, color);
            lamp.SentColor = color;
            lamp.Colored = true;
            lamp.CommandUtc = utcNow;
        }

        /// <summary>
        /// Every command switches on a light that is off. The brightness has to be the first one: with the color first, the light would flash
        /// with its last brightness.
        /// </summary>
        private void SwitchOn(Lamp lamp, DateTime utcNow)
        {
            switch (lamp.Stage)
            {
                case Stage.None:
                    if (lamp.To.IsOff) { return; }
                    lamp.SentBrightness = utcNow < lamp.EndUtc ? 1 : Percent(lamp.To.Brightness);
                    _link.Brightness(lamp.Id, lamp.SentBrightness);
                    lamp.Stage = Stage.Color;
                    break;
                case Stage.Color:
                    if (lamp.To.HasColor) { SendColor(lamp, lamp.To.Color, utcNow); }
                    lamp.Stage = Stage.Turn;
                    break;
                default:
                    // For models that stay off otherwise.
                    _link.Turn(lamp.Id, true);
                    lamp.Stage = Stage.None;
                    lamp.IsOn = true;
                    lamp.SwitchUtc = utcNow;
                    Check(lamp, utcNow + CheckAfterSwitch);
                    // The fade starts now and still ends together with the other lights.
                    lamp.From = lamp.To;
                    lamp.From.Brightness = lamp.SentBrightness;
                    lamp.StartUtc = utcNow;
                    break;
            }
            lamp.CommandUtc = utcNow;
            lamp.NextUtc = utcNow + StageDelay;
        }

        private void SwitchOff(Lamp lamp, DateTime utcNow)
        {
            if (lamp.IsRestoring && !lamp.IsPrepared)
            {
                // The light only accepts its own color and brightness while it is on: the color now that it is dark ...
                lamp.IsPrepared = true;
                if (lamp.Colored && lamp.Saved.HasColor)
                {
                    SendColor(lamp, lamp.Saved.Color, utcNow);
                    lamp.NextUtc = utcNow + StageDelay;
                    return;
                }
            }
            // ... and the brightness directly before it goes off, so that there is no time for a flash.
            if (lamp.IsRestoring && lamp.Saved.Brightness > 0) { _link.Brightness(lamp.Id, lamp.Saved.Brightness); }
            _link.Turn(lamp.Id, false);
            lamp.IsOn = false;
            lamp.IsOffConfirmed = false;
            lamp.CommandUtc = lamp.SwitchUtc = utcNow;
            Check(lamp, utcNow + CheckAfterSwitch);
        }

        // ---------- Checks ----------

        private static void Check(Lamp lamp, DateTime utc)
        {
            if (utc < lamp.AskUtc) { lamp.AskUtc = utc; }
        }

        private void Ask(Lamp lamp, DateTime utcNow)
        {
            if (lamp.Question != null)
            {
                if (!lamp.Question.IsCompleted) { return; }
                var state = lamp.Question.Status == TaskStatus.RanToCompletion ? lamp.Question.Result : null;
                lamp.Question = null;
                Answered(lamp, state, utcNow);
            }
            if (utcNow < lamp.AskUtc) { return; }
            lamp.AskedUtc = utcNow;
            lamp.AskUtc = utcNow + (lamp.IsSynced ? CheckEvery : CheckMissingEvery);
            lamp.Question = _link.GetStateAsync(lamp.Id);
        }

        private void Answered(Lamp lamp, GoveeState state, DateTime utcNow)
        {
            if (state == null)
            {
                if (!lamp.NoAnswer) { Log.Warn("Govee light " + GoveeLamp.Shorten(lamp.Id) + " does not answer"); }
                lamp.NoAnswer = true;
                lamp.IsSynced = false;
                lamp.AskUtc = utcNow + CheckMissingEvery;
                return;
            }
            if (lamp.NoAnswer) { Log.Info("Govee light " + GoveeLamp.Shorten(lamp.Id) + " answers again"); }
            lamp.NoAnswer = false;
            if (lamp.Saved == null)
            {
                lamp.Saved = state;
                SaveSnapshot();
                Log.Info("Govee light " + GoveeLamp.Shorten(lamp.Id) + " taken over, state saved");
                Synchronize(lamp, state, utcNow);
            }
            else if (!lamp.IsSynced) { Synchronize(lamp, state, utcNow); }
            else if (lamp.IsRestoring) { CheckRestored(lamp, state, utcNow); }
            else { CheckControlled(lamp, state, utcNow); }
        }

        /// <summary>Continues with what the light really shows, e.g. after it had no power.</summary>
        private void Synchronize(Lamp lamp, GoveeState state, DateTime utcNow)
        {
            lamp.StaysOff = !state.On && !_settings.TurnOnLights && (lamp.IsOn || lamp.StaysOff || !lamp.Saved.On);
            lamp.IsSynced = true;
            lamp.IsSwitchedOff = false;
            lamp.IsOffConfirmed = !state.On;
            lamp.IsOn = state.On;
            lamp.Stage = Stage.None;
            lamp.From = lamp.To = Look.Of(state, _settings.GoveeExponent);
            lamp.StartUtc = lamp.EndUtc = lamp.NextUtc = utcNow;
            lamp.SentBrightness = state.Brightness;
            lamp.SentColor = state.HasColor ? state.Color : (GoveeColor?)null;
            lamp.Version = -1;
            lamp.Preview = null;
            lamp.IsRestoring = false;
        }

        private void CheckControlled(Lamp lamp, GoveeState state, DateTime utcNow)
        {
            if (lamp.Stage != Stage.None || lamp.AskedUtc - lamp.SwitchUtc < Settled) { return; }
            if (lamp.IsSwitchedOff)
            {
                if (lamp.IsOn) { return; }
                if (!state.On) { lamp.IsOffConfirmed = true; }
                else if (lamp.IsOffConfirmed)
                {
                    // Switched on by hand: it stays on, without any commands.
                    Synchronize(lamp, state, utcNow);
                    lamp.IsSwitchedOff = true;
                }
                else if (MayCorrect(lamp, utcNow)) { SwitchOff(lamp, utcNow); }
                return;
            }
            if (lamp.StaysOff)
            {
                // Switched on by hand: it follows from now on.
                if (state.On && !lamp.IsOn) { lamp.StaysOff = false; Synchronize(lamp, state, utcNow); }
                return;
            }
            if (state.On != lamp.IsOn)
            {
                if (lamp.IsOn && lamp.Preview == null && !_settings.TurnOnLights && lamp.AskedUtc - lamp.SwitchUtc > SwitchedByHandAfter)
                {
                    lamp.StaysOff = true;
                    lamp.IsOn = false;
                    lamp.To = lamp.From = new Look();
                    lamp.EndUtc = utcNow;
                    return;
                }
                if (!MayCorrect(lamp, utcNow)) { return; }
                if (lamp.IsOn)
                {
                    lamp.IsOn = false;
                    Fade(lamp, lamp.To, lamp.Preview != null ? 0 : TransitionMs, utcNow);
                }
                else
                {
                    _link.Turn(lamp.Id, false);
                    lamp.CommandUtc = lamp.SwitchUtc = utcNow;
                    Check(lamp, utcNow + CheckAfterSwitch);
                }
                return;
            }
            // While something changes, the reported values are always a little behind.
            if (!lamp.IsOn || utcNow < lamp.EndUtc || lamp.AskedUtc - lamp.CommandUtc < Settled) { return; }
            var wrongBrightness = Math.Abs(state.Brightness - lamp.SentBrightness) > 2;
            var wrongColor = lamp.To.HasColor && !lamp.To.Exact.HasValue && state.HasColor && lamp.SentColor.HasValue && state.Color.Differs(lamp.SentColor.Value, 3, 50);
            if (!wrongBrightness && !wrongColor) { lamp.Corrections = 0; }
            else if (MayCorrect(lamp, utcNow))
            {
                if (wrongBrightness) { lamp.SentBrightness = -1; }
                if (wrongColor) { lamp.SentColor = null; }
                Check(lamp, utcNow + CheckAfterSwitch);
            }
        }

        /// <summary>A light that reports something else in spite of all commands does not get them all the time.</summary>
        private static bool MayCorrect(Lamp lamp, DateTime utcNow)
        {
            if (utcNow - lamp.CorrectedUtc > CorrectAgainAfter) { lamp.Corrections = 0; }
            if (lamp.Corrections >= MaxCorrections) { return false; }
            lamp.Corrections++;
            lamp.CorrectedUtc = utcNow;
            return true;
        }

        // ---------- Restore ----------

        private void Restore(Lamp lamp, DateTime utcNow)
        {
            if (!lamp.IsRestoring)
            {
                lamp.IsRestoring = true;
                lamp.IsPrepared = false;
                lamp.Preview = null;
                lamp.StaysOff = false;
                lamp.IsSwitchedOff = false;
                lamp.Corrections = 0;
                Fade(lamp, Own(lamp), TransitionMs, utcNow);
                if (!lamp.IsOn && !lamp.Saved.On && lamp.Stage == Stage.None && HasOtherValues(lamp))
                {
                    // Already off, but it would go on with the last values of the plugin next time: it has to get its own ones while it is on, at the
                    // lowest brightness for a moment.
                    lamp.IsOn = true;
                    lamp.SentBrightness = -1;
                    lamp.EndUtc = utcNow;
                }
            }
            if (!lamp.IsFading(utcNow) && lamp.IsOn == lamp.Saved.On && lamp.AskedUtc < lamp.CommandUtc + CheckAfterRestore) { Check(lamp, Later(utcNow, lamp.CommandUtc + CheckAfterRestore)); }
        }

        private static bool HasOtherValues(Lamp lamp)
        {
            return (lamp.Saved.Brightness > 0 && lamp.SentBrightness != lamp.Saved.Brightness)
                || (lamp.Saved.HasColor && lamp.SentColor.HasValue && lamp.SentColor.Value.Differs(lamp.Saved.Color, 3, 50));
        }
        private static DateTime Later(DateTime first, DateTime second)
        {
            return first > second ? first : second;
        }

        /// <summary>The state before the control; a color that has not been changed is not sent.</summary>
        private Look Own(Lamp lamp)
        {
            var look = Look.Of(lamp.Saved, _settings.GoveeExponent);
            look.HasColor &= lamp.Colored;
            return look;
        }

        private void CheckRestored(Lamp lamp, GoveeState state, DateTime utcNow)
        {
            if (lamp.IsFading(utcNow) || lamp.IsOn != lamp.Saved.On || lamp.AskedUtc < lamp.CommandUtc + CheckAfterRestore) { return; }
            var isDone = state.On == lamp.Saved.On && (!state.On || lamp.Saved.Brightness <= 0 || Math.Abs(state.Brightness - lamp.Saved.Brightness) <= 1);
            if (!isDone && MayCorrect(lamp, utcNow))
            {
                if (!lamp.Saved.On)
                {
                    _link.Turn(lamp.Id, false);
                    lamp.CommandUtc = utcNow;
                }
                else if (!state.On)
                {
                    lamp.IsOn = false;
                    Fade(lamp, Own(lamp), 0, utcNow);
                }
                else
                {
                    lamp.SentBrightness = -1;
                    lamp.SentColor = null;
                }
                return;
            }
            if (isDone) { Log.Info("Govee light " + GoveeLamp.Shorten(lamp.Id) + " restored"); }
            else { Log.Warn("Govee light " + GoveeLamp.Shorten(lamp.Id) + " could not be restored completely"); }
            _lamps.Remove(lamp.Id);
            lamp.Saved = null;
            SaveSnapshot();
        }

        /// <summary>Restores the lights when SimHub closes; the loop must have ended.</summary>
        public async Task CloseAsync(CancellationToken token)
        {
            _closing = true;
            _wake = true;
            // A long fade is replaced by a short one.
            foreach (var lamp in _lamps.Values) { lamp.IsRestoring = false; }
            var idle = new LightFrame();
            do
            {
                Step(idle, DateTime.UtcNow);
                await Task.Delay(20, token).ConfigureAwait(false);
            }
            while (_error == null && _lamps.Values.Any(l => l.Saved != null && !l.NoAnswer));
        }

        private void SaveSnapshot()
        {
            var states = _lamps.Values.Where(l => l.Saved != null).ToDictionary(l => l.Id, l => l.Saved);
            try
            {
                if (states.Count == 0)
                {
                    File.Delete(_snapshotPath);
                    return;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(_snapshotPath));
                File.WriteAllText(_snapshotPath, JsonConvert.SerializeObject(states));
            }
            // The state is still in memory; only the recovery after a crash is missing.
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Log.Warn("Govee state could not be saved: " + ex.Message); }
        }

        /// <summary>After a crash, the lights are restored as soon as they answer.</summary>
        private void LoadSnapshot()
        {
            try
            {
                if (!File.Exists(_snapshotPath)) { return; }
                var states = JsonConvert.DeserializeObject<Dictionary<string, GoveeState>>(File.ReadAllText(_snapshotPath)) ?? new Dictionary<string, GoveeState>();
                foreach (var state in states.Where(s => s.Value != null)) { _lamps[state.Key] = new Lamp { Id = state.Key, Saved = state.Value, Colored = true }; }
                _isControlling = _lamps.Count > 0;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) { Log.Warn("Saved Govee state could not be read: " + ex.Message); }
        }
    }
}
