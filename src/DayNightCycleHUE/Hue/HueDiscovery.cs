using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace User.DayNightCycleHuePlugin.Hue
{
    /// <summary>Finds Hue bridges in the local network.</summary>
    public static class HueDiscovery
    {
        private static readonly IPEndPoint MulticastEndPoint = new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353);

        /// <summary>
        /// Searches the local network (mDNS). Only if nothing is found and it is allowed, the
        /// discovery service of Philips is asked; it knows bridges by the public IP address.
        /// </summary>
        public static async Task<List<BridgeInfo>> FindAsync(bool allowCloud, CancellationToken token)
        {
            var bridges = await IdentifyAsync(await FindLocalAsync(token).ConfigureAwait(false), token).ConfigureAwait(false);
            if (bridges.Count == 0 && allowCloud)
            {
                bridges = await IdentifyAsync(await FindCloudAsync(token).ConfigureAwait(false), token).ConfigureAwait(false);
            }
            return bridges;
        }

        private static async Task<List<BridgeInfo>> IdentifyAsync(IEnumerable<string> addresses, CancellationToken token)
        {
            var result = new List<BridgeInfo>();
            foreach (var ip in addresses.Distinct())
            {
                using (var client = new HueClient(ip, null, null))
                {
                    try
                    {
                        var info = await client.GetInfoAsync(token).ConfigureAwait(false);
                        if (result.All(b => b.Id != info.Id)) { result.Add(info); }
                    }
                    catch (HueException) { }
                }
            }
            return result;
        }

        /// <summary>Addresses of all devices that answer a query for "_hue._tcp.local".</summary>
        private static async Task<List<string>> FindLocalAsync(CancellationToken token)
        {
            var queries = LocalAddresses().Select(address => QueryAsync(address, token)).ToList();
            return (await Task.WhenAll(queries).ConfigureAwait(false)).SelectMany(x => x).Distinct().ToList();
        }

        private static async Task<List<string>> QueryAsync(IPAddress localAddress, CancellationToken token)
        {
            var found = new List<string>();
            try
            {
                using (var udp = new UdpClient(new IPEndPoint(localAddress, 0)))
                {
                    var query = BuildQuery();
                    var end = DateTime.UtcNow.AddSeconds(3);
                    await udp.SendAsync(query, query.Length, MulticastEndPoint).ConfigureAwait(false);
                    await Task.Delay(250, token).ConfigureAwait(false);
                    await udp.SendAsync(query, query.Length, MulticastEndPoint).ConfigureAwait(false);
                    while (DateTime.UtcNow < end)
                    {
                        while (udp.Available > 0)
                        {
                            var answer = await udp.ReceiveAsync().ConfigureAwait(false);
                            // The bridge answers itself, so the sender is the address we are looking for.
                            if (Encoding.ASCII.GetString(answer.Buffer).IndexOf("_hue", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                found.Add(answer.RemoteEndPoint.Address.ToString());
                            }
                        }
                        await Task.Delay(100, token).ConfigureAwait(false);
                    }
                }
            }
            catch (SocketException) { }
            return found;
        }

        private static byte[] BuildQuery()
        {
            // Header with one question, then the name, type PTR (12) and class IN with "answer directly" (0x8001).
            var bytes = new List<byte> { 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
            foreach (var label in new[] { "_hue", "_tcp", "local" })
            {
                bytes.Add((byte)label.Length);
                bytes.AddRange(Encoding.ASCII.GetBytes(label));
            }
            bytes.AddRange(new byte[] { 0, 0, 12, 0x80, 1 });
            return bytes.ToArray();
        }

        private static IEnumerable<IPAddress> LocalAddresses()
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork);
        }

        private static async Task<List<string>> FindCloudAsync(CancellationToken token)
        {
            try
            {
                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
                using (var response = await http.GetAsync("https://discovery.meethue.com/", token).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode) { return new List<string>(); }
                    var json = JArray.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                    return json.Select(x => (string)x["internalipaddress"]).Where(IsIpAddress).ToList();
                }
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is JsonException || (ex is OperationCanceledException && !token.IsCancellationRequested))
            {
                Log.Warn("Philips discovery service not available: " + ex.Message);
                return new List<string>();
            }
        }

        private static bool IsIpAddress(string text)
        {
            IPAddress address;
            return IPAddress.TryParse(text ?? "", out address);
        }
    }
}
