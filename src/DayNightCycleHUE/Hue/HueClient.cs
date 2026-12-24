using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace User.DayNightCycleHuePlugin.Hue
{
    public enum HueError { Unreachable, Unauthorized, CertificateChanged, LinkButtonNotPressed, Busy, NotFound, Rejected }

    public sealed class HueException : Exception
    {
        public HueException(HueError error, string message) : base(message) { Error = error; }

        public HueError Error { get; private set; }
    }

    /// <summary>What a light is capable of.</summary>
    public enum LightKind { Switch, Dimming, White, Color }

    public sealed class HueLight
    {
        public string Id { get; set; } = "";
        public string DeviceId { get; set; } = "";
        /// <summary>Path in the old API, e.g. "/lights/8"; light groups refer to it.</summary>
        public string IdV1 { get; set; } = "";
        public string Name { get; set; } = "";
        public bool On { get; set; }
        /// <summary>Null if the light cannot be dimmed (e.g. a smart plug); such devices never follow the daylight.</summary>
        public double? Brightness { get; set; }
        /// <summary>Current color temperature; null while a color is shown that is not white.</summary>
        public int? Mirek { get; set; }
        /// <summary>Supported color temperatures; null if the light has no white tones.</summary>
        public int? MirekMin { get; set; }
        public int? MirekMax { get; set; }
        /// <summary>Current color; null if the light cannot show colors.</summary>
        public double? X { get; set; }
        public double? Y { get; set; }
        /// <summary>Colors of a gradient light; empty if it shows a single color or is no gradient light.</summary>
        public List<Xy> Gradient { get; set; } = new List<Xy>();
        public string GradientMode { get; set; } = "";

        /// <summary>The light supports flashing for a given duration.</summary>
        public bool CanSignal { get; set; }

        [JsonIgnore] public bool CanDim { get { return Brightness.HasValue; } }
        [JsonIgnore] public bool CanWhite { get { return MirekMin.HasValue && MirekMax.HasValue; } }
        [JsonIgnore] public bool CanColor { get { return X.HasValue && Y.HasValue; } }

        [JsonIgnore]
        public LightKind Kind
        {
            get
            {
                if (!CanDim) { return LightKind.Switch; }
                if (CanColor) { return LightKind.Color; }
                return CanWhite ? LightKind.White : LightKind.Dimming;
            }
        }

        /// <summary>Takes over what the light shows, but not its capabilities.</summary>
        public void CopyState(HueLight other)
        {
            On = other.On;
            Brightness = other.Brightness;
            Mirek = other.Mirek;
            X = other.X;
            Y = other.Y;
            Gradient = other.Gradient;
            GradientMode = other.GradientMode;
        }
    }

    /// <summary>In the order of the selection list.</summary>
    public enum RoomKind { Room, Zone, Group, Entertainment }

    /// <summary>Room, zone, light group or entertainment area.</summary>
    public sealed class HueRoom
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public RoomKind Kind { get; set; }
        /// <summary>Empty if there is no common command; then every light gets its own.</summary>
        public string GroupedLightId { get; set; } = "";
        /// <summary>IDs of devices (room), lights (zone, entertainment area) or paths of the old API (group).</summary>
        public HashSet<string> Children { get; set; } = new HashSet<string>();

        public bool Contains(HueLight light)
        {
            return Children.Contains(light.Id) || Children.Contains(light.DeviceId) || Children.Contains(light.IdV1);
        }
    }

    public sealed class BridgeInfo
    {
        public string Ip = "";
        public string Id = "";
        public string Name = "";
        public string Certificate = "";
    }

    /// <summary>The bridge as seen by the light controller; replaced by a fake in the tests.</summary>
    public interface IHueBridge
    {
        Task<List<HueLight>> GetLightsAsync(CancellationToken token);
        /// <summary>Rooms, zones, light groups and entertainment areas.</summary>
        Task<List<HueRoom>> GetRoomsAsync(CancellationToken token);
        /// <summary>Names from the Hue app by device ID.</summary>
        Task<Dictionary<string, string>> GetDeviceNamesAsync(CancellationToken token);
        Task PutLightAsync(string id, JObject body, CancellationToken token);
        Task PutGroupAsync(string groupedLightId, JObject body, CancellationToken token);
    }

    /// <summary>
    /// Client for the local Hue API v2. The bridge uses its own certificate; it is remembered when
    /// pairing and compared on every later connection.
    /// </summary>
    public sealed class HueClient : IHueBridge, IDisposable
    {
        private readonly HttpClient _http;
        private readonly string _baseUrl;
        private readonly string _key;
        private readonly string _pinnedCertificate;
        private bool _groupsWarned;
        private volatile string _seenCertificate = "";

        /// <param name="host">IP address, optionally with a port.</param>
        /// <param name="pinnedCertificate">Expected certificate; empty only before pairing.</param>
        public HueClient(string host, string key, string pinnedCertificate)
        {
            _baseUrl = "https://" + host;
            _key = key ?? "";
            _pinnedCertificate = pinnedCertificate ?? "";
            var handler = new HttpClientHandler
            {
                SslProtocols = SslProtocols.Tls12,
                UseProxy = false,
                AllowAutoRedirect = false,
                ServerCertificateCustomValidationCallback = (request, certificate, chain, errors) =>
                {
                    if (certificate == null) { return false; }
                    using (var sha = SHA256.Create())
                    {
                        _seenCertificate = BitConverter.ToString(sha.ComputeHash(certificate.GetRawCertData())).Replace("-", "");
                    }
                    return _pinnedCertificate.Length == 0 || _pinnedCertificate == _seenCertificate;
                }
            };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
            _http.DefaultRequestHeaders.ExpectContinue = false;
            if (!string.IsNullOrEmpty(key)) { _http.DefaultRequestHeaders.Add("hue-application-key", key); }
        }

        public void Dispose()
        {
            _http.Dispose();
        }

        // ---------- Pairing ----------

        /// <summary>Reads the public data of the bridge; also works before pairing.</summary>
        public async Task<BridgeInfo> GetInfoAsync(CancellationToken token)
        {
            var json = await SendAsync(HttpMethod.Get, "/api/0/config", null, token).ConfigureAwait(false) as JObject;
            var id = json != null ? (string)json["bridgeid"] : null;
            if (string.IsNullOrEmpty(id)) { throw new HueException(HueError.Unreachable, "The device is not a Hue bridge"); }
            return new BridgeInfo
            {
                Ip = _baseUrl.Substring("https://".Length),
                Id = id.ToUpperInvariant(),
                Name = (string)json["name"] ?? "",
                Certificate = _seenCertificate
            };
        }

        /// <summary>Creates an application key; the link button of the bridge must have been pressed shortly before.</summary>
        public async Task<string> CreateKeyAsync(CancellationToken token)
        {
            var body = new JObject { ["devicetype"] = "DayNightCycleHUE#SimHub" };
            var json = await SendAsync(HttpMethod.Post, "/api", body, token).ConfigureAwait(false) as JArray;
            var first = json != null ? json.FirstOrDefault() as JObject : null;
            var key = first != null ? (string)first.SelectToken("success.username") : null;
            if (!string.IsNullOrEmpty(key)) { return key; }
            var type = first != null ? (int?)first.SelectToken("error.type") : null;
            if (type == 101) { throw new HueException(HueError.LinkButtonNotPressed, "Link button not pressed"); }
            throw new HueException(HueError.Rejected, "Pairing rejected (type " + type + ")");
        }

        // ---------- Resources ----------

        public async Task<List<HueLight>> GetLightsAsync(CancellationToken token)
        {
            return (await GetResourceAsync("light", token).ConfigureAwait(false)).Select(ParseLight).ToList();
        }

        public async Task<List<HueRoom>> GetRoomsAsync(CancellationToken token)
        {
            var rooms = await GetResourceAsync("room", token).ConfigureAwait(false);
            var zones = await GetResourceAsync("zone", token).ConfigureAwait(false);
            var result = rooms.Concat(zones).Select(ParseRoom).ToList();
            result.AddRange(await OptionalAsync(GetLightGroupsAsync, token).ConfigureAwait(false));
            result.AddRange(await OptionalAsync(GetEntertainmentAreasAsync, token).ConfigureAwait(false));
            return result;
        }

        /// <summary>Rooms and zones stay available if the bridge does not offer the other kinds.</summary>
        private async Task<List<HueRoom>> OptionalAsync(Func<CancellationToken, Task<List<HueRoom>>> load, CancellationToken token)
        {
            try { return await load(token).ConfigureAwait(false); }
            catch (HueException ex) when (ex.Error == HueError.NotFound || ex.Error == HueError.Rejected || ex.Error == HueError.Unauthorized)
            {
                if (!_groupsWarned) { Log.Warn("Groups or entertainment areas not available: " + ex.Message); }
                _groupsWarned = true;
                return new List<HueRoom>();
            }
        }

        /// <summary>
        /// Groups created by other apps, e.g. iConnectHue. Only the old API has their names and lights.
        /// Rooms and zones are contained there, too, as well as helper groups of apps, which are left out.
        /// </summary>
        private async Task<List<HueRoom>> GetLightGroupsAsync(CancellationToken token)
        {
            // The path contains the access key and must not appear in error messages.
            var json = await SendAsync(HttpMethod.Get, "/api/" + _key + "/groups", null, token, "light groups").ConfigureAwait(false) as JObject;
            if (json == null) { throw new HueException(HueError.Rejected, "Unexpected answer for light groups"); }
            var groups = new List<HueRoom>();
            foreach (var entry in json.Properties())
            {
                var o = entry.Value as JObject;
                if (o == null || (string)o["type"] != "LightGroup" || (bool?)o["recycle"] == true) { continue; }
                var name = (string)o["name"] ?? "";
                var lights = o["lights"] as JArray ?? new JArray();
                if (name.StartsWith("$", StringComparison.Ordinal) || lights.Count == 0) { continue; }
                groups.Add(new HueRoom
                {
                    Id = "/groups/" + entry.Name,
                    Name = name,
                    Kind = RoomKind.Group,
                    Children = new HashSet<string>(lights.Select(l => "/lights/" + (string)l))
                });
            }
            return groups;
        }

        private async Task<List<HueRoom>> GetEntertainmentAreasAsync(CancellationToken token)
        {
            var areas = new List<HueRoom>();
            Dictionary<string, string> devices = null;
            foreach (var o in await GetResourceAsync("entertainment_configuration", token).ConfigureAwait(false))
            {
                var lights = (o["light_services"] as JArray ?? new JArray()).Select(l => (string)l["rid"]).Where(x => x != null).ToList();
                if (lights.Count == 0)
                {
                    // "light_services" is outdated; the positions refer to the entertainment service of a device.
                    if (devices == null)
                    {
                        devices = (await GetResourceAsync("entertainment", token).ConfigureAwait(false))
                            .Where(e => e["id"] != null && e.SelectToken("owner.rid") != null)
                            .ToDictionary(e => (string)e["id"], e => (string)e.SelectToken("owner.rid"));
                    }
                    lights = o.SelectTokens("locations.service_locations[*].service.rid").Select(x => (string)x)
                        .Where(x => x != null && devices.ContainsKey(x)).Select(x => devices[x]).ToList();
                }
                if (lights.Count == 0) { continue; }
                areas.Add(new HueRoom
                {
                    Id = (string)o["id"] ?? "",
                    Name = (string)o.SelectToken("metadata.name") ?? (string)o["name"] ?? "",
                    Kind = RoomKind.Entertainment,
                    Children = new HashSet<string>(lights)
                });
            }
            return areas;
        }

        public async Task<Dictionary<string, string>> GetDeviceNamesAsync(CancellationToken token)
        {
            var names = new Dictionary<string, string>();
            foreach (var device in await GetResourceAsync("device", token).ConfigureAwait(false))
            {
                var id = (string)device["id"];
                var name = (string)device.SelectToken("metadata.name");
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrWhiteSpace(name)) { names[id] = name; }
            }
            return names;
        }

        /// <summary>
        /// Renaming in the Hue app changes the name of the device; the name of the light itself is outdated and may
        /// still be the one from the factory. It is only added if a device has several lights.
        /// </summary>
        internal static void ApplyDeviceNames(List<HueLight> lights, Dictionary<string, string> deviceNames)
        {
            foreach (var device in lights.GroupBy(l => l.DeviceId))
            {
                string name;
                if (!deviceNames.TryGetValue(device.Key, out name)) { continue; }
                var several = device.Count() > 1;
                foreach (var light in device)
                {
                    light.Name = several && light.Name.Length > 0 && light.Name != name ? name + " – " + light.Name : name;
                }
            }
        }

        public Task PutLightAsync(string id, JObject body, CancellationToken token)
        {
            return SendAsync(HttpMethod.Put, "/clip/v2/resource/light/" + id, body, token);
        }

        public Task PutGroupAsync(string groupedLightId, JObject body, CancellationToken token)
        {
            return SendAsync(HttpMethod.Put, "/clip/v2/resource/grouped_light/" + groupedLightId, body, token);
        }

        private async Task<IEnumerable<JObject>> GetResourceAsync(string type, CancellationToken token)
        {
            var json = await SendAsync(HttpMethod.Get, "/clip/v2/resource/" + type, null, token).ConfigureAwait(false) as JObject;
            var data = json != null ? json["data"] as JArray : null;
            if (data == null) { throw new HueException(HueError.Rejected, "Unexpected answer for " + type); }
            return data.OfType<JObject>();
        }

        private static HueLight ParseLight(JObject o)
        {
            var white = o["color_temperature"] as JObject;
            return new HueLight
            {
                Id = (string)o["id"] ?? "",
                DeviceId = (string)o.SelectToken("owner.rid") ?? "",
                IdV1 = (string)o["id_v1"] ?? "",
                Name = (string)o.SelectToken("metadata.name") ?? "",
                On = (bool?)o.SelectToken("on.on") ?? false,
                Brightness = (double?)o.SelectToken("dimming.brightness"),
                // "mirek" is null while the light shows a color that is not white.
                Mirek = (int?)o.SelectToken("color_temperature.mirek"),
                X = (double?)o.SelectToken("color.xy.x"),
                Y = (double?)o.SelectToken("color.xy.y"),
                MirekMin = white != null ? (int?)white.SelectToken("mirek_schema.mirek_minimum") ?? 153 : (int?)null,
                MirekMax = white != null ? (int?)white.SelectToken("mirek_schema.mirek_maximum") ?? 500 : (int?)null,
                Gradient = o.SelectTokens("gradient.points[*].color.xy").Select(p => new Xy((double)p["x"], (double)p["y"])).ToList(),
                GradientMode = (string)o.SelectToken("gradient.mode") ?? "",
                CanSignal = (o.SelectToken("signaling.signal_values") as JArray ?? new JArray()).Any(v => (string)v == "on_off")
            };
        }

        private static HueRoom ParseRoom(JObject o)
        {
            var services = o["services"] as JArray ?? new JArray();
            var children = o["children"] as JArray ?? new JArray();
            return new HueRoom
            {
                Id = (string)o["id"] ?? "",
                Name = (string)o.SelectToken("metadata.name") ?? "",
                Kind = (string)o["type"] == "zone" ? RoomKind.Zone : RoomKind.Room,
                GroupedLightId = services.Where(s => (string)s["rtype"] == "grouped_light").Select(s => (string)s["rid"]).FirstOrDefault() ?? "",
                Children = new HashSet<string>(children.Select(c => (string)c["rid"]).Where(x => x != null))
            };
        }

        // ---------- HTTP ----------

        /// <param name="label">Replaces the path in error messages.</param>
        private async Task<JToken> SendAsync(HttpMethod method, string path, JObject body, CancellationToken token, string label = null)
        {
            label = label ?? path;
            _seenCertificate = _seenCertificate ?? "";
            string text;
            HttpStatusCode status;
            try
            {
                using (var request = new HttpRequestMessage(method, _baseUrl + path))
                {
                    if (body != null) { request.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json"); }
                    using (var response = await _http.SendAsync(request, token).ConfigureAwait(false))
                    {
                        status = response.StatusCode;
                        text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                throw new HueException(HueError.Unreachable, "Timeout");
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is UriFormatException || ex is InvalidOperationException)
            {
                if (_pinnedCertificate.Length > 0 && _seenCertificate.Length > 0 && _seenCertificate != _pinnedCertificate)
                {
                    throw new HueException(HueError.CertificateChanged, "The certificate of the bridge has changed");
                }
                throw new HueException(HueError.Unreachable, (ex.InnerException ?? ex).Message);
            }

            var code = (int)status;
            if (code == 401 || code == 403) { throw new HueException(HueError.Unauthorized, "Access denied by the bridge"); }
            if (code == 404) { throw new HueException(HueError.NotFound, "Resource not found: " + label); }
            if (code == 429 || code >= 500) { throw new HueException(HueError.Busy, "Bridge busy (HTTP " + code.ToString(CultureInfo.InvariantCulture) + ")"); }
            // 207 = accepted with remarks, e.g. a light without power.
            if (code < 200 || code > 299) { throw new HueException(HueError.Rejected, "HTTP " + code.ToString(CultureInfo.InvariantCulture) + " for " + label); }
            try { return JToken.Parse(text); }
            catch (JsonException) { throw new HueException(HueError.Rejected, "Invalid answer for " + label); }
        }
    }
}
