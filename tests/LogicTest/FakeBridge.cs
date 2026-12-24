using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using User.DayNightCycleHuePlugin;
using User.DayNightCycleHuePlugin.Hue;

namespace LogicTest
{
    /// <summary>Bridge in memory: executes the commands and records them.</summary>
    internal sealed class FakeBridge : IHueBridge
    {
        public readonly List<HueLight> Lights = new List<HueLight>();
        public readonly List<HueRoom> Rooms = new List<HueRoom>();
        public readonly List<string> Commands = new List<string>();
        public HueError? Fail;
        /// <summary>Number of switching commands each light misses.</summary>
        public readonly Dictionary<string, int> Misses = new Dictionary<string, int>();

        public HueLight Light(string id) { return Lights.Single(l => l.Id == id); }

        public Task<List<HueLight>> GetLightsAsync(CancellationToken token)
        {
            ThrowIfFailing();
            // Copies, as the real client creates new objects for each answer.
            return Task.FromResult(Lights.Select(l => JObject.FromObject(l).ToObject<HueLight>()).ToList());
        }

        public Task<List<HueRoom>> GetRoomsAsync(CancellationToken token)
        {
            ThrowIfFailing();
            return Task.FromResult(Rooms.ToList());
        }

        public Task<Dictionary<string, string>> GetDeviceNamesAsync(CancellationToken token)
        {
            ThrowIfFailing();
            return Task.FromResult(new Dictionary<string, string>());
        }

        public Task PutLightAsync(string id, JObject body, CancellationToken token)
        {
            ThrowIfFailing();
            Commands.Add("light " + id + " " + body.ToString(Newtonsoft.Json.Formatting.None));
            Apply(Light(id), body);
            return Task.FromResult(0);
        }

        public Task PutGroupAsync(string groupedLightId, JObject body, CancellationToken token)
        {
            ThrowIfFailing();
            Commands.Add("group " + groupedLightId + " " + body.ToString(Newtonsoft.Json.Formatting.None));
            var room = Rooms.Single(r => r.GroupedLightId == groupedLightId);
            foreach (var light in Lights.Where(room.Contains)) { Apply(light, body); }
            return Task.FromResult(0);
        }

        private void ThrowIfFailing()
        {
            if (Fail.HasValue) { throw new HueException(Fail.Value, "simulated"); }
        }

        private void Apply(HueLight light, JObject body)
        {
            int misses;
            var on = (bool?)body.SelectToken("on.on");
            if (on.HasValue && on != light.On && Misses.TryGetValue(light.Id, out misses) && misses > 0)
            {
                Misses[light.Id] = misses - 1;
                return;
            }
            light.On = (bool?)body.SelectToken("on.on") ?? light.On;
            if (light.CanDim) { light.Brightness = (double?)body.SelectToken("dimming.brightness") ?? light.Brightness; }
            // Color temperature, color and gradient replace each other.
            var mirek = (int?)body.SelectToken("color_temperature.mirek");
            if (mirek.HasValue)
            {
                light.Mirek = mirek;
                if (light.CanColor) { SetColor(light, White(mirek.Value)); }
            }
            var x = (double?)body.SelectToken("color.xy.x");
            if (x.HasValue)
            {
                light.Mirek = null;
                SetColor(light, new Xy(x.Value, (double)body.SelectToken("color.xy.y")));
            }
            if (mirek.HasValue || x.HasValue) { light.Gradient = new List<Xy>(); }
            if (body["gradient"] != null)
            {
                light.Gradient = body.SelectTokens("gradient.points[*].color.xy").Select(p => new Xy((double)p["x"], (double)p["y"])).ToList();
                light.Mirek = null;
                SetColor(light, light.Gradient[0]);
            }
        }

        public static Xy White(int mirek)
        {
            var white = ColorMath.FromKelvin(ColorMath.Mirek(mirek));
            return new Xy(Math.Round(white.X, 4), Math.Round(white.Y, 4));
        }

        private static void SetColor(HueLight light, Xy color)
        {
            light.X = color.X;
            light.Y = color.Y;
        }
    }

    /// <summary>Minimal HTTPS server with its own certificate, like the real bridge.</summary>
    internal sealed class HttpsServer : IDisposable
    {
        private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
        private readonly X509Certificate2 _certificate;
        private readonly Func<string, string, string, Tuple<int, string>> _handler;

        /// <param name="handler">Receives request line, application key and body; returns status and answer.</param>
        public HttpsServer(Func<string, string, string, Tuple<int, string>> handler)
        {
            _handler = handler;
            using (var rsa = RSA.Create())
            {
                rsa.KeySize = 2048;
                var request = new CertificateRequest("CN=test-bridge", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                using (var temporary = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1)))
                {
                    _certificate = new X509Certificate2(temporary.Export(X509ContentType.Pfx, "test"), "test");
                }
            }
            _listener.Start();
            Task.Run(AcceptAsync);
        }

        public string Host { get { return "127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port; } }

        public void Dispose()
        {
            _listener.Stop();
            _certificate.Dispose();
        }

        private async Task AcceptAsync()
        {
            while (true)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(); }
                catch (Exception) { return; }
                var ignored = Task.Run(() => Serve(client));
            }
        }

        private void Serve(TcpClient client)
        {
            try
            {
                using (client)
                using (var ssl = new SslStream(client.GetStream()))
                {
                    ssl.AuthenticateAsServer(_certificate, false, SslProtocols.Tls12, false);
                    var reader = new StreamReader(ssl, Encoding.UTF8);
                    var requestLine = reader.ReadLine();
                    if (requestLine == null) { return; }
                    var key = "";
                    var length = 0;
                    string line;
                    while (!string.IsNullOrEmpty(line = reader.ReadLine()))
                    {
                        if (line.StartsWith("hue-application-key:", StringComparison.OrdinalIgnoreCase)) { key = line.Substring(20).Trim(); }
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) { length = int.Parse(line.Substring(15)); }
                    }
                    var buffer = new char[length];
                    var read = 0;
                    while (read < length) { read += reader.Read(buffer, read, length - read); }
                    var answer = _handler(requestLine, key, new string(buffer));
                    var bytes = Encoding.UTF8.GetBytes(answer.Item2);
                    var head = Encoding.ASCII.GetBytes("HTTP/1.1 " + answer.Item1 + " X\r\nContent-Type: application/json\r\nConnection: close\r\nContent-Length: " + bytes.Length + "\r\n\r\n");
                    ssl.Write(head);
                    ssl.Write(bytes);
                    ssl.Flush();
                }
            }
            catch (Exception ex) when (ex is IOException || ex is AuthenticationException) { }
        }
    }
}
