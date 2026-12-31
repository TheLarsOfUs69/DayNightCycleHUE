using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace User.SimDaylightPlugin.Govee
{
    /// <summary>Another program uses the port for the answers; no network; a light does not answer.</summary>
    public enum GoveeError { PortInUse, NoNetwork, NoAnswer }

    public sealed class GoveeException : Exception
    {
        public GoveeException(GoveeError error, string message) : base(message) { Error = error; }

        public GoveeError Error { get; private set; }
    }

    /// <summary>A light that has answered the search. Its address may change, its ID does not.</summary>
    public sealed class GoveeDevice
    {
        public string Id { get; set; } = "";
        public string Model { get; set; } = "";
        public IPAddress Address { get; set; }
        internal DateTime SeenUtc { get; set; }
    }

    public sealed class GoveeState
    {
        public bool On { get; set; }
        public int Brightness { get; set; }
        public int Red { get; set; }
        public int Green { get; set; }
        public int Blue { get; set; }
        /// <summary>0 if the light shows a color.</summary>
        public int Kelvin { get; set; }

        /// <summary>Some lights report neither a color nor a white tone, e.g. during a scene.</summary>
        [JsonIgnore] public bool HasColor { get { return Kelvin > 0 || Red + Green + Blue > 0; } }
        [JsonIgnore] public GoveeColor Color { get { return Kelvin > 0 ? GoveeColor.White(Kelvin) : new GoveeColor(Red, Green, Blue, 0); } }
    }

    /// <summary>
    /// Local interface of Govee: JSON over UDP, every light is addressed directly. Commands are not confirmed.
    /// All answers arrive at one fixed port, which only one program can use.
    /// Source: https://app-h5.govee.com/user-manual/wlan-guide
    /// </summary>
    public sealed class GoveeClient : IDisposable
    {
        public const int ScanPort = 4001;
        public const int AnswerPort = 4002;
        public const int CommandPort = 4003;
        private static readonly IPAddress Multicast = IPAddress.Parse("239.255.255.250");

        private sealed class Waiter
        {
            public IPAddress Address;
            public TaskCompletionSource<GoveeState> Result;
        }

        private readonly object _lock = new object();
        private readonly Socket _socket;
        private readonly bool _localOnly;
        private readonly int _scanPort, _commandPort;
        private readonly Dictionary<string, GoveeDevice> _devices = new Dictionary<string, GoveeDevice>();
        private readonly List<Waiter> _waiters = new List<Waiter>();
        private volatile bool _disposed;

        /// <summary>Time for one answer; shorter in the tests.</summary>
        internal TimeSpan AnswerTime { get; set; } = TimeSpan.FromMilliseconds(800);

        /// <param name="localOnly">For tests: nothing leaves this computer.</param>
        public GoveeClient(bool localOnly = false, int scanPort = ScanPort, int answerPort = AnswerPort, int commandPort = CommandPort)
        {
            _localOnly = localOnly;
            _scanPort = scanPort;
            _commandPort = commandPort;
            _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ExclusiveAddressUse = true };
            try
            {
                // Otherwise, one light that is not reachable would end the reception for all of them (SIO_UDP_CONNRESET).
                _socket.IOControl(unchecked((int)0x9800000C), new byte[4], null);
                _socket.Bind(new IPEndPoint(localOnly ? IPAddress.Loopback : IPAddress.Any, answerPort));
            }
            catch (SocketException ex)
            {
                _socket.Dispose();
                throw new GoveeException(GoveeError.PortInUse, "Port " + answerPort + ": " + ex.SocketErrorCode);
            }
            new Thread(Receive) { IsBackground = true, Name = "Govee answers" }.Start();
        }

        public void Dispose()
        {
            _disposed = true;
            _socket.Dispose();
        }

        // ---------- Search ----------

        /// <summary>Searches on all network adapters, several times as single packets may get lost.</summary>
        public async Task<List<GoveeDevice>> SearchAsync(TimeSpan duration, CancellationToken token)
        {
            const int rounds = 3;
            var startUtc = DateTime.UtcNow;
            var question = Message("scan", new JObject { ["account_topic"] = "reserve" });
            for (var i = 0; i < rounds; i++)
            {
                var reached = 0;
                foreach (var address in LocalAddresses())
                {
                    try
                    {
                        lock (_socket)
                        {
                            _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, address.GetAddressBytes());
                            _socket.SendTo(question, new IPEndPoint(Multicast, _scanPort));
                        }
                        reached++;
                    }
                    catch (SocketException) { /* An adapter without a connection; the others count. */ }
                    catch (ObjectDisposedException) { throw new GoveeException(GoveeError.NoNetwork, "The connection was closed"); }
                }
                if (reached == 0) { throw new GoveeException(GoveeError.NoNetwork, "No network adapter can be used"); }
                await Task.Delay(TimeSpan.FromMilliseconds(duration.TotalMilliseconds / rounds), token).ConfigureAwait(false);
            }
            lock (_lock) { return _devices.Values.Where(d => d.SeenUtc >= startUtc).OrderBy(d => d.Model).ThenBy(d => d.Id).ToList(); }
        }

        /// <summary>The light if it has answered a search since the start; its address may have been found just now.</summary>
        public GoveeDevice Find(string id)
        {
            GoveeDevice device;
            lock (_lock) { return _devices.TryGetValue(id, out device) ? device : null; }
        }

        private IEnumerable<IPAddress> LocalAddresses()
        {
            if (_localOnly) { return new[] { IPAddress.Loopback }; }
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                .ToList();
        }

        // ---------- Commands ----------

        public void Turn(IPAddress light, bool on)
        {
            Send(light, Message("turn", new JObject { ["value"] = on ? 1 : 0 }));
        }

        /// <param name="percent">1 to 100; the interface only knows whole numbers.</param>
        public void Brightness(IPAddress light, int percent)
        {
            Send(light, Message("brightness", new JObject { ["value"] = Math.Max(1, Math.Min(100, percent)) }));
        }

        public void Color(IPAddress light, GoveeColor color)
        {
            Send(light, Message("colorwc", new JObject
            {
                ["color"] = new JObject { ["r"] = color.Red, ["g"] = color.Green, ["b"] = color.Blue },
                ["colorTemInKelvin"] = color.Kelvin
            }));
        }

        private static byte[] Message(string name, JObject data)
        {
            var message = new JObject { ["msg"] = new JObject { ["cmd"] = name, ["data"] = data } };
            return Encoding.UTF8.GetBytes(message.ToString(Formatting.None));
        }

        private void Send(IPAddress light, byte[] message)
        {
            try { lock (_socket) { _socket.SendTo(message, new IPEndPoint(light, _commandPort)); } }
            // Without the address, as the message may be logged.
            catch (SocketException ex) { throw new GoveeException(GoveeError.NoAnswer, "Sending failed: " + ex.SocketErrorCode); }
            catch (ObjectDisposedException) { throw new GoveeException(GoveeError.NoAnswer, "The connection was closed"); }
        }

        // ---------- Answers ----------

        /// <summary>State reported by the light; null if it does not answer. It may be outdated shortly after a command.</summary>
        public async Task<GoveeState> GetStateAsync(IPAddress light, CancellationToken token, int attempts = 3)
        {
            for (var i = 0; i < attempts; i++)
            {
                var waiter = new Waiter { Address = light, Result = new TaskCompletionSource<GoveeState>(TaskCreationOptions.RunContinuationsAsynchronously) };
                lock (_lock) { _waiters.Add(waiter); }
                try
                {
                    Send(light, Message("devStatus", new JObject()));
                    await Task.WhenAny(waiter.Result.Task, Task.Delay(AnswerTime, token)).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (waiter.Result.Task.IsCompleted) { return waiter.Result.Task.Result; }
                }
                finally { lock (_lock) { _waiters.Remove(waiter); } }
            }
            return null;
        }

        private void Receive()
        {
            var buffer = new byte[65536];
            while (!_disposed)
            {
                try
                {
                    EndPoint sender = new IPEndPoint(IPAddress.Any, 0);
                    var length = _socket.ReceiveFrom(buffer, ref sender);
                    Handle(Encoding.UTF8.GetString(buffer, 0, length), ((IPEndPoint)sender).Address);
                }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { if (!_disposed) { Thread.Sleep(20); } }
                // Any device in the network can send something here: ignore what is not understood.
                catch (Exception ex) when (ex is JsonException || ex is InvalidCastException || ex is FormatException
                    || ex is OverflowException || ex is ArgumentException || ex is InvalidOperationException) { }
            }
        }

        private void Handle(string text, IPAddress sender)
        {
            var message = JObject.Parse(text)["msg"] as JObject;
            var data = message != null ? message["data"] as JObject : null;
            if (data == null) { return; }
            switch ((string)message["cmd"])
            {
                case "scan":
                    var id = (string)data["device"];
                    if (string.IsNullOrWhiteSpace(id)) { return; }
                    // The real sender instead of the address in the text, which could be anything.
                    var device = new GoveeDevice { Id = id, Model = (string)data["sku"] ?? "", Address = sender, SeenUtc = DateTime.UtcNow };
                    lock (_lock) { _devices[id] = device; }
                    break;
                case "devStatus":
                    var state = new GoveeState
                    {
                        On = (int?)data["onOff"] == 1,
                        Brightness = Limit((int?)data["brightness"], 100),
                        Red = Limit((int?)data.SelectToken("color.r"), 255),
                        Green = Limit((int?)data.SelectToken("color.g"), 255),
                        Blue = Limit((int?)data.SelectToken("color.b"), 255),
                        Kelvin = Limit((int?)data["colorTemInKelvin"], 20000)
                    };
                    lock (_lock)
                    {
                        foreach (var waiter in _waiters.Where(w => w.Address.Equals(sender))) { waiter.Result.TrySetResult(state); }
                    }
                    break;
            }
        }

        private static int Limit(int? value, int max)
        {
            return Math.Max(0, Math.Min(max, value ?? 0));
        }
    }
}
