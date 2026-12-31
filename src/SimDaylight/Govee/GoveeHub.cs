using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace User.SimDaylightPlugin.Govee
{
    /// <summary>The Govee lights as seen by the light control; replaced by a fake in the tests. Commands never throw: nothing confirms them anyway.</summary>
    public interface IGoveeLink
    {
        /// <summary>Throws a GoveeException if no light can be used at all.</summary>
        void Open();
        void Turn(string id, bool on);
        void Brightness(string id, int percent);
        void Color(string id, GoveeColor color);
        /// <summary>Null if the light does not answer.</summary>
        Task<GoveeState> GetStateAsync(string id);
    }

    /// <summary>
    /// One connection for the control, the settings page and the search, as only one can receive the answers. It knows the lights by their ID and
    /// searches them again if they do not answer, as the router may have assigned a new address.
    /// </summary>
    public sealed class GoveeHub : IGoveeLink, IDisposable
    {
        /// <summary>Shorter in the tests.</summary>
        internal TimeSpan SearchTime { get; set; } = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan SearchEvery = TimeSpan.FromSeconds(30);
        /// <summary>A light usually answers the first search much earlier.</summary>
        private static readonly TimeSpan FirstAnswer = TimeSpan.FromSeconds(1.5);

        private readonly object _sync = new object();
        private readonly Func<IList<GoveeLamp>> _lamps;
        private readonly Action _save;
        private readonly Func<GoveeClient> _create;
        private readonly ConcurrentDictionary<string, bool> _reachable = new ConcurrentDictionary<string, bool>();
        private GoveeClient _client;
        private DateTime _searchUtc = DateTime.MinValue;
        private bool _disposed;

        /// <param name="save">Called when a light has a new address.</param>
        /// <param name="create">Replaced in the tests.</param>
        public GoveeHub(Func<IList<GoveeLamp>> lamps, Action save, Func<GoveeClient> create = null)
        {
            _lamps = lamps;
            _save = save;
            _create = create ?? (() => new GoveeClient());
        }

        /// <summary>Null as long as it is not known.</summary>
        public bool? IsReachable(string id)
        {
            bool value;
            return _reachable.TryGetValue(id, out value) ? value : (bool?)null;
        }

        public void Open()
        {
            Client();
        }

        private GoveeClient Client()
        {
            GoveeClient client;
            lock (_sync)
            {
                if (_disposed) { throw new GoveeException(GoveeError.NoNetwork, "The plugin has ended"); }
                if (_client != null) { return _client; }
                client = _client = _create();
            }
            // The saved addresses may be outdated.
            SearchAgain();
            return client;
        }

        /// <summary>Frees the port for other programs if there are no lights.</summary>
        public void CloseIfUnused()
        {
            lock (_sync)
            {
                if (_client == null || _lamps().Count > 0) { return; }
                _client.Dispose();
                _client = null;
                _reachable.Clear();
                _searchUtc = DateTime.MinValue;
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                _disposed = true;
                if (_client != null) { _client.Dispose(); }
                _client = null;
            }
        }

        // ---------- Search ----------

        public async Task<List<GoveeDevice>> SearchAsync(CancellationToken token)
        {
            var devices = await Client().SearchAsync(SearchTime, token).ConfigureAwait(false);
            foreach (var device in devices)
            {
                _reachable[device.Id] = true;
                Remember(device);
            }
            return devices;
        }

        private void SearchAgain()
        {
            lock (_sync)
            {
                if (_disposed || DateTime.UtcNow - _searchUtc < SearchEvery) { return; }
                _searchUtc = DateTime.UtcNow;
            }
            Task.Run(async () =>
            {
                try { await SearchAsync(CancellationToken.None).ConfigureAwait(false); }
                catch (GoveeException ex) { Log.Warn("Govee search: " + ex.Message); }
            });
        }

        private void Remember(GoveeDevice device)
        {
            var lamp = _lamps().FirstOrDefault(l => l.Id == device.Id);
            var address = device.Address.ToString();
            if (lamp == null || lamp.Address == address) { return; }
            Log.Info("Govee light " + lamp.ShortId + " has a new address");
            lamp.Address = address;
            _save();
        }

        private IPAddress AddressOf(string id)
        {
            GoveeClient client;
            lock (_sync) { client = _client; }
            var device = client != null ? client.Find(id) : null;
            if (device != null) { return device.Address; }
            var lamp = _lamps().FirstOrDefault(l => l.Id == id);
            IPAddress address;
            return lamp != null && IPAddress.TryParse(lamp.Address, out address) ? address : null;
        }

        // ---------- Lights ----------

        public void Turn(string id, bool on) { Send(id, (client, address) => client.Turn(address, on)); }
        public void Brightness(string id, int percent) { Send(id, (client, address) => client.Brightness(address, percent)); }
        public void Color(string id, GoveeColor color) { Send(id, (client, address) => client.Color(address, color)); }

        private void Send(string id, Action<GoveeClient, IPAddress> command)
        {
            var address = AddressOf(id);
            if (address == null) { return; }
            // If the network is missing, the next question for the state notices it.
            try { command(Client(), address); }
            catch (GoveeException) { }
        }

        public async Task<GoveeState> GetStateAsync(string id)
        {
            GoveeState state = null;
            try
            {
                var client = Client();
                // Another light could have the saved address by now, so the search has priority.
                for (var end = DateTime.UtcNow + FirstAnswer; client.Find(id) == null && DateTime.UtcNow < end && DateTime.UtcNow - _searchUtc < SearchTime;)
                {
                    await Task.Delay(50).ConfigureAwait(false);
                }
                var address = AddressOf(id);
                if (address != null) { state = await client.GetStateAsync(address, CancellationToken.None).ConfigureAwait(false); }
            }
            catch (GoveeException) { }
            _reachable[id] = state != null;
            if (state == null) { SearchAgain(); }
            return state;
        }

        /// <summary>Asks all lights whether they are reachable; for the settings page.</summary>
        public Task CheckAsync()
        {
            Open();
            return Task.WhenAll(_lamps().Select(l => GetStateAsync(l.Id)));
        }

        /// <summary>The light goes off and on again three times, or on and off if it is off.</summary>
        public async Task IdentifyAsync(string id, CancellationToken token)
        {
            Open();
            var state = await GetStateAsync(id).ConfigureAwait(false);
            if (state == null) { throw new GoveeException(GoveeError.NoAnswer, "The light does not answer"); }
            try
            {
                for (var i = 0; i < 3; i++)
                {
                    Turn(id, !state.On);
                    await Task.Delay(700, token).ConfigureAwait(false);
                    Turn(id, state.On);
                    await Task.Delay(700, token).ConfigureAwait(false);
                }
            }
            finally
            {
                // The last command may have been lost.
                Turn(id, state.On);
            }
        }
    }
}
