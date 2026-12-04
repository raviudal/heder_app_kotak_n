using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace FyersDesktopApp
{
    /// <summary>
    /// Live tick streamer backed by Kotak Neo batch quotes polling (no login required).
    /// Preserves the FyersWebSocket public interface for seamless integration with MainWindow.
    /// </summary>
    public class FyersWebSocket
    {
        public event EventHandler<LtpUpdateEventArgs> OnLtpUpdate;
        public event EventHandler<string> OnError;
        public event EventHandler OnConnected;
        public event EventHandler OnDisconnected;

        private CancellationTokenSource _cts;
        private readonly FyersClient _client;
        private readonly ConcurrentDictionary<string, double> _ltpCache;
        private readonly ConcurrentDictionary<string, long> _volCache;
        private readonly HashSet<string> _subscribedSymbols;
        private bool _isConnected;
        private readonly object _lock = new object();

        public FyersWebSocket(string appId, string accessToken)
            : this(new FyersClient())
        {
        }

        public FyersWebSocket(FyersClient client)
        {
            _client = client ?? new FyersClient();
            _client.LoadToken();
            _ltpCache = new ConcurrentDictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            _volCache = new ConcurrentDictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            _subscribedSymbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _isConnected = false;
        }

        public bool IsConnected { get { return _isConnected; } }

        public double GetLastPrice(string symbol)
        {
            if (string.IsNullOrEmpty(symbol)) return 0;
            double val;
            return _ltpCache.TryGetValue(symbol, out val) ? val : 0;
        }

        public async Task ConnectAsync()
        {
            lock (_lock)
            {
                if (_isConnected) return;
                if (_cts != null) _cts.Cancel();
                _cts = new CancellationTokenSource();
                _isConnected = true;
            }

            Console.WriteLine("[WS/Kotak] Live quote stream started (no-login mode).");
            if (OnConnected != null) OnConnected(this, EventArgs.Empty);

            var token = _cts.Token;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    List<string> snapshot;
                    lock (_lock)
                    {
                        snapshot = _subscribedSymbols.ToList();
                    }

                    if (snapshot.Count > 0)
                    {
                        var quotes = await _client.GetBatchKotakQuotesAsync(snapshot);
                        foreach (var sym in snapshot)
                        {
                            FyersClient.KotakRawQuote q;
                            if (quotes.TryGetValue(sym, out q) && q != null && q.LastPrice > 0)
                            {
                                double prevLtp;
                                long prevVol;
                                bool hasPrev = _ltpCache.TryGetValue(sym, out prevLtp);
                                _volCache.TryGetValue(sym, out prevVol);

                                if (!hasPrev || Math.Abs(prevLtp - q.LastPrice) > 1e-6 || prevVol != q.Volume)
                                {
                                    _ltpCache[sym] = q.LastPrice;
                                    _volCache[sym] = q.Volume;
                                    if (OnLtpUpdate != null)
                                    {
                                        OnLtpUpdate(this, new LtpUpdateEventArgs(sym, q.LastPrice, q.Volume));
                                    }
                                }
                            }
                        }
                    }
                }
                catch (TaskCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (OnError != null) OnError(this, ex.Message);
                }

                try
                {
                    await Task.Delay(1500, token);
                }
                catch (TaskCanceledException)
                {
                    break;
                }
            }
        }

        public Task DisconnectAsync()
        {
            lock (_lock)
            {
                if (_cts != null) _cts.Cancel();
                _isConnected = false;
            }
            if (OnDisconnected != null) OnDisconnected(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public async Task SubscribeAsync(IEnumerable<string> symbols)
        {
            if (symbols == null) return;
            var added = new List<string>();
            lock (_lock)
            {
                foreach (var s in symbols)
                {
                    if (!string.IsNullOrWhiteSpace(s) && _subscribedSymbols.Add(s))
                    {
                        added.Add(s);
                    }
                }
            }

            if (added.Count > 0 && _isConnected)
            {
                try
                {
                    var quotes = await _client.GetBatchKotakQuotesAsync(added);
                    foreach (var sym in added)
                    {
                        FyersClient.KotakRawQuote q;
                        if (quotes.TryGetValue(sym, out q) && q != null && q.LastPrice > 0)
                        {
                            _ltpCache[sym] = q.LastPrice;
                            _volCache[sym] = q.Volume;
                            if (OnLtpUpdate != null)
                            {
                                OnLtpUpdate(this, new LtpUpdateEventArgs(sym, q.LastPrice, q.Volume));
                            }
                        }
                    }
                }
                catch { }
            }
        }

        public Task UnsubscribeAsync(IEnumerable<string> symbols)
        {
            if (symbols == null) return Task.CompletedTask;
            lock (_lock)
            {
                foreach (var s in symbols)
                {
                    if (!string.IsNullOrWhiteSpace(s))
                    {
                        _subscribedSymbols.Remove(s);
                    }
                }
            }
            return Task.CompletedTask;
        }

        public async Task UpdateSubscriptionsAsync(IEnumerable<string> desiredSymbols)
        {
            var desired = new HashSet<string>(desiredSymbols ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var toAdd = new List<string>();

            lock (_lock)
            {
                foreach (var s in desired)
                {
                    if (!_subscribedSymbols.Contains(s)) toAdd.Add(s);
                }
                _subscribedSymbols.Clear();
                foreach (var s in desired)
                {
                    _subscribedSymbols.Add(s);
                }
            }

            if (toAdd.Count > 0 && _isConnected)
            {
                await SubscribeAsync(toAdd);
            }
        }
    }

    public class LtpUpdateEventArgs : EventArgs
    {
        public string Symbol { get; private set; }
        public double LastPrice { get; private set; }
        public long Volume { get; private set; }

        public LtpUpdateEventArgs(string symbol, double price, long volume = -1)
        {
            Symbol = symbol;
            LastPrice = price;
            Volume = volume;
        }
    }
}
