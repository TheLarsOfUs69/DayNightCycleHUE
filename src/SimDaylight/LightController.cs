using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using User.SimDaylightPlugin.Govee;
using User.SimDaylightPlugin.Hue;

namespace User.SimDaylightPlugin
{
    /// <summary>
    /// The part of the light control that is the same for all systems: state of the game, tests and color preview. Hue and Govee each have an own
    /// output with an own loop, so that a system that is not reachable never holds up the other one.
    /// </summary>
    public sealed class LightController
    {
        private readonly PluginSettings _settings;
        private readonly HueOutput _hue;
        /// <summary>Null in tests without Govee lights.</summary>
        private readonly GoveeOutput _govee;
        private readonly ModeTracker _tracker = new ModeTracker();
        /// <summary>Both loops ask for the current frame.</summary>
        private readonly object _sync = new object();

        private volatile GameSnapshot _game = GameSnapshot.None;
        private volatile SimSchedule _schedule;
        private volatile LightTest _test;
        private volatile int _testResult;
        private volatile ColorPreview _preview;

        private CancellationTokenSource _cancel;
        private Task _loops;

        /// <param name="bridge">Returns the current connection, or null if no bridge is paired.</param>
        /// <param name="rediscover">Searches the paired bridge under a new address; may be null.</param>
        /// <param name="delay">Replaced in the tests.</param>
        /// <param name="govee">Connection to the Govee lights; may be null.</param>
        public LightController(PluginSettings settings, Func<IHueBridge> bridge, string snapshotPath,
            Func<CancellationToken, Task<bool>> rediscover = null, Func<TimeSpan, CancellationToken, Task> delay = null,
            IGoveeLink govee = null, string goveeSnapshotPath = null)
        {
            _settings = settings;
            _hue = new HueOutput(settings, bridge, snapshotPath, rediscover, delay, OutputFailed);
            if (govee != null) { _govee = new GoveeOutput(settings, govee, goveeSnapshotPath, OutputFailed); }
        }

        // ---------- State for UI and properties ----------

        public GameSnapshot Game { get { return _game; } set { _game = value ?? GameSnapshot.None; } }

        /// <summary>Times of the simulation selected in SimHub.</summary>
        public SimSchedule Schedule { get { return _schedule; } set { _schedule = value; } }

        public ControlMode Mode { get { return _tracker.Mode; } }

        /// <summary>The plugin has taken over lights and still has to restore them.</summary>
        public bool IsControlling { get { return IsHueControlling || IsGoveeControlling; } }
        public bool IsHueControlling { get { return _hue.IsControlling; } }
        public bool IsGoveeControlling { get { return _govee != null && _govee.IsControlling; } }

        /// <summary>This Govee light still has to be restored.</summary>
        public bool IsHolding(GoveeLamp lamp) { return _govee != null && _govee.IsHolding(lamp.Id); }

        /// <summary>Brightness last requested; null while the lights are not controlled.</summary>
        public double? TargetBrightness { get { return Highest(_hue.TargetBrightness, _govee != null ? _govee.TargetBrightness : null); } }

        /// <summary>Highest brightness of the controlled lights, with Light Boost and preview; null while none is controlled.</summary>
        public double? HighestBrightness { get { return Highest(_hue.HighestBrightness, _govee != null ? _govee.HighestBrightness : null); } }

        private static double? Highest(double? first, double? second)
        {
            return first.HasValue && second.HasValue ? Math.Max(first.Value, second.Value) : first ?? second;
        }

        /// <summary>Error of the last access to the bridge; null if it was successful.</summary>
        public HueError? LastError { get { return _hue.LastError; } }

        /// <summary>Why no Govee light can be used at all; null if there is no such problem. Single lights are not contained.</summary>
        public GoveeError? GoveeError { get { return _govee != null ? _govee.LastError : null; } }

        /// <summary>The running test (day-night cycle or glow); null if there is none.</summary>
        public LightTest Test { get { return _test; } }

        /// <summary>How the last day-night cycle test ended; None while one is running.</summary>
        public CycleTestResult TestResult { get { return (CycleTestResult)_testResult; } }

        public bool CanStartTest
        {
            get { return !(_test is CycleTest) && _settings.IsConfigured && Mode == ControlMode.NoGame && !_game.GameActive; }
        }

        /// <summary>Starts the day/night test with the real lights; independent of the main switch.</summary>
        public bool StartTest(SimSchedule schedule)
        {
            if (schedule == null || !CanStartTest) { return false; }
            _testResult = (int)CycleTestResult.None;
            _test = new CycleTest(schedule, _settings);
            Log.Info("Day/night test started: " + schedule.Name);
            Wake();
            return true;
        }

        /// <summary>
        /// Sunrise or sunset in a loop. Like the preview, it has priority over a running game, so that the settings can be
        /// adjusted while driving; it replaces another test.
        /// </summary>
        public bool StartGlowTest(SimSchedule schedule, bool sunset)
        {
            return StartLoop(schedule, sunset ? "Sunset" : "Sunrise", s => new GlowTest(s, _settings, sunset));
        }

        /// <summary>The night with its glow in a loop, otherwise like the sunrise or sunset.</summary>
        public bool StartNightTest(SimSchedule schedule)
        {
            return StartLoop(schedule, "Night", s => new NightTest(s, _settings));
        }

        private bool StartLoop(SimSchedule schedule, string name, Func<SimSchedule, LightTest> create)
        {
            if (schedule == null || !_settings.IsConfigured) { return false; }
            if (_test is CycleTest) { _testResult = (int)CycleTestResult.Cancelled; }
            _test = create(schedule);
            Log.Info(name + " test started: " + schedule.Name);
            Wake();
            return true;
        }

        private void EndTest(CycleTestResult result)
        {
            if (_test is CycleTest) { _testResult = (int)result; }
            _test = null;
            // If a game takes over, its value applies without waiting for the interval.
            _hue.Resend();
            if (_govee != null) { _govee.Resend(); }
            Log.Info("Test ended: " + result);
        }

        /// <summary>A test only fails if none of the systems in use works.</summary>
        private void OutputFailed()
        {
            lock (_sync)
            {
                if (_test == null) { return; }
                var hueWorks = _settings.IsHueConfigured && !_hue.LastError.HasValue;
                var goveeWorks = _govee != null && _settings.IsGoveeConfigured && !_govee.HasFailed;
                if (!hueWorks && !goveeWorks) { EndTest(CycleTestResult.Failed); }
            }
        }

        /// <summary>
        /// Color shown by the color lights; null ends the preview and restores the lights.
        /// It has priority over the control: during a game or the day/night test, the other lights keep following it.
        /// </summary>
        public ColorPreview Preview { get { return _preview; } set { _preview = value; } }

        /// <summary>Skips a waiting time after an error, e.g. after settings have changed.</summary>
        public void Wake()
        {
            _hue.Wake();
            if (_govee != null) { _govee.Wake(); }
        }

        // ---------- Lifecycle ----------

        public void Start()
        {
            if (_loops != null) { return; }
            _cancel = new CancellationTokenSource();
            var token = _cancel.Token;
            var hue = Task.Run(() => RunAsync(async () =>
            {
                await StepAsync(DateTime.UtcNow, token).ConfigureAwait(false);
                return HueOutput.LoopDelay;
            }, token));
            var govee = _govee == null ? Task.FromResult(0) : Task.Run(() => RunAsync(() =>
            {
                StepGovee(DateTime.UtcNow);
                return Task.FromResult(_govee.LoopDelay);
            }, token));
            _loops = Task.WhenAll(hue, govee);
        }

        /// <summary>
        /// Ends the control and restores the lights. If this does not succeed in time,
        /// it is made up for at the next start.
        /// </summary>
        public void Stop(TimeSpan timeout)
        {
            if (_loops == null) { return; }
            _cancel.Cancel();
            using (var limit = new CancellationTokenSource(timeout))
            {
                try
                {
                    Task.Run(async () =>
                    {
                        await _loops.ConfigureAwait(false);
                        await Task.WhenAll(_hue.CloseAsync(limit.Token), _govee != null ? _govee.CloseAsync(limit.Token) : Task.FromResult(0)).ConfigureAwait(false);
                    }).Wait(timeout + TimeSpan.FromSeconds(1));
                }
                catch (AggregateException ex)
                {
                    Log.Warn("Lights could not be restored, retrying at the next start: " + ex.GetBaseException().Message);
                }
            }
            _loops = null;
        }

        private static async Task RunAsync(Func<Task<TimeSpan>> step, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var delay = await step().ConfigureAwait(false);
                    await Task.Delay(delay, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Log.Error("Light control: " + ex);
                    try { await Task.Delay(5000, token).ConfigureAwait(false); } catch (OperationCanceledException) { }
                }
            }
        }

        /// <summary>One pass of the loop for the Hue lights.</summary>
        public Task StepAsync(DateTime utcNow, CancellationToken token)
        {
            return _hue.StepAsync(Frame(utcNow), utcNow, token);
        }

        /// <summary>One pass of the loop for the Govee lights.</summary>
        public void StepGovee(DateTime utcNow)
        {
            _govee.Step(Frame(utcNow), utcNow);
        }

        /// <summary>What the lights are supposed to do now; also moves the clock of a running test.</summary>
        private LightFrame Frame(DateTime utcNow)
        {
            lock (_sync)
            {
                var mode = _tracker.Update(_game, utcNow);
                var game = _game;
                var schedule = _schedule;
                var test = _test;
                if (test != null)
                {
                    var simulated = test.Next(utcNow);
                    if (mode != ControlMode.NoGame && test is CycleTest) { EndTest(CycleTestResult.GameStarted); }
                    else if (test.IsCancelled || !_settings.IsConfigured) { EndTest(CycleTestResult.Cancelled); }
                    else if (simulated == null) { EndTest(CycleTestResult.Completed); }
                    else
                    {
                        game = simulated;
                        schedule = test.Schedule;
                        mode = ControlMode.Driving;
                    }
                }
                return new LightFrame
                {
                    Mode = mode,
                    Time = game.TimeOfDay,
                    Schedule = schedule,
                    Test = _test,
                    Preview = _preview,
                    IsActive = (_test != null || (_settings.Enabled && schedule != null && schedule.Enabled)) && mode != ControlMode.NoGame
                };
            }
        }
    }
}
