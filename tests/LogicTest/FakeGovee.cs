using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using User.SimDaylightPlugin;
using User.SimDaylightPlugin.Govee;
using User.SimDaylightPlugin.Hue;

namespace LogicTest
{
    /// <summary>Imitated Govee lights without a network. Like the real ones, brightness and color switch them on.</summary>
    internal sealed class FakeGovee : IGoveeLink
    {
        public sealed class Sent
        {
            public DateTime Time;
            public string Id;
            public string Command;
            /// <summary>Brightness that is visible afterwards; 0 if the light is off.</summary>
            public int Visible;
        }

        public readonly Dictionary<string, GoveeState> Lights = new Dictionary<string, GoveeState>();
        public readonly List<Sent> Commands = new List<Sent>();
        public readonly HashSet<string> Silent = new HashSet<string>();
        /// <summary>Number of commands that get lost from now on.</summary>
        public int Misses;
        public GoveeError? Error;
        public DateTime Now;

        public void Open()
        {
            if (Error.HasValue) { throw new GoveeException(Error.Value, "test"); }
        }

        public void Turn(string id, bool on) { Handle(id, "turn " + (on ? 1 : 0), s => s.On = on); }

        public void Brightness(string id, int percent) { Handle(id, "brightness " + percent, s => { s.On = true; s.Brightness = percent; }); }

        public void Color(string id, GoveeColor color)
        {
            Handle(id, color.Kelvin > 0 ? "white " + color.Kelvin : "color " + color.Red + " " + color.Green + " " + color.Blue, s =>
            {
                s.On = true;
                s.Red = color.Red;
                s.Green = color.Green;
                s.Blue = color.Blue;
                s.Kelvin = color.Kelvin;
            });
        }

        private void Handle(string id, string command, Action<GoveeState> change)
        {
            if (Silent.Contains(id)) { return; }
            if (Misses > 0) { Misses--; return; }
            var state = Lights[id];
            change(state);
            Commands.Add(new Sent { Time = Now, Id = id, Command = command, Visible = state.On ? state.Brightness : 0 });
        }

        public Task<GoveeState> GetStateAsync(string id)
        {
            GoveeState state;
            var answer = !Silent.Contains(id) && Lights.TryGetValue(id, out state) ? JsonConvert.DeserializeObject<GoveeState>(JsonConvert.SerializeObject(state)) : null;
            return Task.FromResult(answer);
        }

        public List<string> Of(string id) { return Commands.Where(c => c.Id == id).Select(c => c.Command).ToList(); }
    }

    /// <summary>Imitated light with an own address on this computer (127.0.0.x) for the real client.</summary>
    internal sealed class FakeGoveeDevice : IDisposable
    {
        // Other ports than the real ones, so that the tests also run while SimHub or a Govee program is open, and separate ones for both test programs, as they run at the same time.
        private static readonly int Ports = System.Reflection.Assembly.GetEntryAssembly().GetName().Name == "UiTest" ? 24010 : 24000;
        public static readonly int ScanPort = Ports + 1, AnswerPort = Ports + 2, CommandPort = Ports + 3;

        /// <summary>These lights answer at once, so the tests need not wait as long as for real ones.</summary>
        public static readonly TimeSpan SearchTime = TimeSpan.FromMilliseconds(450);

        /// <summary>The real client, but only on this computer.</summary>
        public static GoveeClient Client()
        {
            return new GoveeClient(true, ScanPort, AnswerPort, CommandPort) { AnswerTime = TimeSpan.FromMilliseconds(150) };
        }

        private readonly Socket _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);

        public FakeGoveeDevice(int number, string id)
        {
            Id = id;
            _socket.Bind(new IPEndPoint(IPAddress.Parse("127.0.0." + number), CommandPort));
            Start(_socket, Handle);
        }

        public string Id { get; private set; }
        public GoveeState State = new GoveeState { On = true, Brightness = 73, Kelvin = 3000 };
        public volatile bool Silent;

        public void Dispose() { _socket.Dispose(); }

        private void Handle(JObject message, IPAddress sender)
        {
            if (Silent) { return; }
            var data = (JObject)message["data"];
            switch ((string)message["cmd"])
            {
                case "turn": State.On = (int)data["value"] == 1; break;
                case "brightness": State.Brightness = (int)data["value"]; break;
                case "colorwc":
                    State.Kelvin = (int)data["colorTemInKelvin"];
                    State.Red = (int)data["color"]["r"];
                    break;
                case "devStatus":
                    Answer(sender, "devStatus", new JObject
                    {
                        ["onOff"] = State.On ? 1 : 0, ["brightness"] = State.Brightness, ["colorTemInKelvin"] = State.Kelvin,
                        ["color"] = new JObject { ["r"] = State.Red, ["g"] = 0, ["b"] = 0 }
                    });
                    break;
            }
        }

        private void Answer(IPAddress receiver, string command, JObject data)
        {
            SendRaw(receiver, new JObject { ["msg"] = new JObject { ["cmd"] = command, ["data"] = data } }.ToString());
        }

        public void SendRaw(IPAddress receiver, string text) { _socket.SendTo(Encoding.UTF8.GetBytes(text), new IPEndPoint(receiver, AnswerPort)); }

        /// <summary>Receives the search as a real multicast, but only on this computer.</summary>
        public static IDisposable Listen(Func<IEnumerable<FakeGoveeDevice>> lights)
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Bind(new IPEndPoint(IPAddress.Loopback, ScanPort));
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(IPAddress.Parse("239.255.255.250"), IPAddress.Loopback));
            Start(socket, (message, sender) =>
            {
                if ((string)message["cmd"] != "scan" || (string)message["data"]["account_topic"] != "reserve") { return; }
                // A wrong address in the text: only the real sender may count.
                foreach (var light in lights().Where(l => !l.Silent)) { light.Answer(sender, "scan", new JObject { ["ip"] = "10.9.8.7", ["device"] = light.Id, ["sku"] = "H6008" }); }
            });
            return socket;
        }

        private static void Start(Socket socket, Action<JObject, IPAddress> handle)
        {
            new Thread(() =>
            {
                var buffer = new byte[65536];
                while (true)
                {
                    try
                    {
                        EndPoint sender = new IPEndPoint(IPAddress.Any, 0);
                        var length = socket.ReceiveFrom(buffer, ref sender);
                        handle((JObject)JObject.Parse(Encoding.UTF8.GetString(buffer, 0, length))["msg"], ((IPEndPoint)sender).Address);
                    }
                    catch (ObjectDisposedException) { return; }
                    catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset) { }
                    catch (SocketException) { return; }
                }
            }) { IsBackground = true }.Start();
        }
    }
}
