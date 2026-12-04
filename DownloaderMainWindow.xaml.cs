using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Newtonsoft.Json.Linq;

namespace FyersDownloaderApp
{
    public partial class DownloaderMainWindow : Window
    {
        private const string PROGRESS_FILE = "download_progress_today.json";
        private const int INITIAL_MAX_WORKERS = 4;

        private static readonly List<string> InstrumentsList = new List<string>
        {
            "NIFTY","BANKNIFTY","HDFCBANK","ICICIBANK","RELIANCE","BAJFINANCE","INFY","RBLBANK","MCX","TCS","SBIN","BHARTIARTL",
            "TITAN","INDIGO","M&M","BEL","AXISBANK","KOTAKBANK","ETERNAL","LT","MIDCPNIFTY","MARUTI","ADANIENT","TATAMOTORS",
            "HAL","ITC","DLF","DIXON","IDEA","BAJAJFINSV","INDUSINDBK","BIOCON","HINDUNILVR","NTPC","BSE","ASIANPAINT","TRENT",
            "TVSMOTOR","UPL","ADANIPORTS","TECHM","HINDALCO","TATASTEEL","NESTLEIND","TATAPOWER","JIOFIN","COFORGE","ONGC",
            "COALINDIA","SUNPHARMA","GRASIM","PNB","HDFCLIFE","GAIL",
            "RECLTD","WIPRO","JSWSTEEL","IDFCFIRSTB","SHRIRAMFIN","VEDL","TATACONSUM",
            "ULTRACEMCO","BANKBARODA","JSWENERGY","CDSL","HEROMOTOCO","PAYTM","APOLLOHOSP","ICICIGI","POWERGRID","VBL",
            "INDUSTOWER","DIVISLAB","JUBLFOOD","LUPIN","INDHOTEL","MOTHERSON","GLENMARK","ABCAPITAL","BAJAJ-AUTO",
            "POLYCAB","PFC","HINDPETRO","ADANIGREEN","EICHERMOT","SRF","CHOLAFIN","SAIL","YESBANK","CIPLA","DMART",
            "CANBK","FEDERALBNK","BANDHANBNK","LTF","HCLTECH","GMRAIRPORT","AMBUJACEM"
        };

        private string _basePath;
        private FyersDesktopApp.FyersClient _fyersClient;
        private List<StockProgressItem> _stockProgressItems = new List<StockProgressItem>();
        private HashSet<string> _completedTokens = new HashSet<string>();
        
        private int _activeWorkersCount = 0;
        private int _maxWorkers = INITIAL_MAX_WORKERS;
        private bool _isDownloading = false;
        
        private DateTime? _downloadStartTime;
        private int _totalTasksCurrentRun = 0;
        private int _completedTasksCurrentRun = 0;
        private DateTime _lastLimitHitTime = DateTime.MinValue;
        private System.Windows.Threading.DispatcherTimer _timer;

        private readonly object _progressLock = new object();
        private readonly object _workersLock = new object();
        private ConcurrentDictionary<int, string> _activeDownloads = new ConcurrentDictionary<int, string>();

        public DownloaderMainWindow()
        {
            InitializeComponent();
            _basePath = ResolveBasePath();
            SetupLocalDebuggingPaths();
            
            _fyersClient = new FyersDesktopApp.FyersClient();
            _fyersClient.LoadToken();

            _completedTokens = LoadProgress();
            
            _timer = new System.Windows.Threading.DispatcherTimer();
            _timer.Interval = TimeSpan.FromSeconds(1);
            _timer.Tick += Timer_Tick;

            Loaded += DownloaderMainWindow_Loaded;

            LoadInstruments();
        }

        private void DownloaderMainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            // Kotak Neo runs in no-login mode using ConsumerKey from settings.json
            _fyersClient.LoadToken();
        }

        private string ResolveBasePath()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < 5; i++)
            {
                if (File.Exists(Path.Combine(baseDir, "fyers_instrument_token_file.csv")))
                {
                    return baseDir;
                }
                var parent = Directory.GetParent(baseDir);
                if (parent == null) break;
                baseDir = parent.FullName;
            }
            return AppDomain.CurrentDomain.BaseDirectory;
        }

        private void SetupLocalDebuggingPaths()
        {
            string targetDir = AppDomain.CurrentDomain.BaseDirectory;
            if (_basePath != targetDir)
            {
                try
                {
                    if (File.Exists(Path.Combine(_basePath, "fyers_access_token.txt")))
                    {
                        File.Copy(Path.Combine(_basePath, "fyers_access_token.txt"), Path.Combine(targetDir, "fyers_access_token.txt"), true);
                    }
                    if (File.Exists(Path.Combine(_basePath, "settings.json")))
                    {
                        File.Copy(Path.Combine(_basePath, "settings.json"), Path.Combine(targetDir, "settings.json"), true);
                    }
                    if (!File.Exists(Path.Combine(targetDir, "fyers_instrument_token_file.csv")))
                    {
                        File.Copy(Path.Combine(_basePath, "fyers_instrument_token_file.csv"), Path.Combine(targetDir, "fyers_instrument_token_file.csv"), true);
                    }
                }
                catch {}
            }
        }

        private async void LoadInstruments()
        {
            string csvPath = Path.Combine(_basePath, "fyers_instrument_token_file.csv");
            if (!File.Exists(csvPath))
            {
                MessageBox.Show("Kotak Neo instrument token CSV file not found: " + csvPath, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            LblStatus.Text = "Loading instrument tokens...";
            BtnStart.IsEnabled = false;

            var allTokens = new List<FyersDesktopApp.InstrumentToken>();
            var uniqueNames = new HashSet<string>();

            try
            {
                await Task.Run(() =>
                {
                    using (var reader = new StreamReader(csvPath))
                    {
                        string headerLine = reader.ReadLine();
                        if (headerLine != null)
                        {
                            string[] headers = headerLine.Split(',');
                            int idxSymbol = Array.IndexOf(headers, "tradingsymbol");
                            int idxName = Array.IndexOf(headers, "name");
                            int idxStrike = Array.IndexOf(headers, "strike");
                            int idxExpiry = Array.IndexOf(headers, "expiry");
                            int idxInstType = Array.IndexOf(headers, "instrument_type");
                            int idxExchange = Array.IndexOf(headers, "exchange");
                            int idxLotSize = Array.IndexOf(headers, "lot_size");

                            string line;
                            while ((line = reader.ReadLine()) != null)
                            {
                                if (string.IsNullOrWhiteSpace(line)) continue;
                                string[] parts = ParseCsvLine(line);
                                if (parts.Length <= Math.Max(idxSymbol, idxExchange)) continue;

                                string exchange = parts[idxExchange].Trim();
                                if (exchange != "NSE_FO" && exchange != "BSE_FO") continue;

                                string name = parts[idxName].Trim();
                                string symbol = parts[idxSymbol].Trim();
                                string expiry = idxExpiry < parts.Length ? parts[idxExpiry].Trim() : "";
                                double strike = 0;
                                if (idxStrike < parts.Length) double.TryParse(parts[idxStrike], NumberStyles.Any, CultureInfo.InvariantCulture, out strike);
                                string instType = idxInstType < parts.Length ? parts[idxInstType].Trim() : "";
                                int lotSize = 1;
                                if (idxLotSize < parts.Length) int.TryParse(parts[idxLotSize], out lotSize);

                                if (!string.IsNullOrEmpty(expiry))
                                {
                                    long unixTs;
                                    if (long.TryParse(expiry, out unixTs) && unixTs > 1000000000L)
                                    {
                                        var dt = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                                                     .AddSeconds(unixTs)
                                                     .ToLocalTime();
                                        expiry = dt.ToString("yyyy-MM-dd");
                                    }
                                }

                                allTokens.Add(new FyersDesktopApp.InstrumentToken
                                {
                                    TradingSymbol = symbol,
                                    Name = name,
                                    Expiry = expiry,
                                    Strike = strike,
                                    LotSize = lotSize,
                                    InstrumentType = instType,
                                    Exchange = exchange
                                });
                                uniqueNames.Add(name);
                            }
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show("Error reading CSV: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                LblStatus.Text = "Failed to load CSV";
                return;
            }

            // Asynchronously fetch active list and Market Cap dictionary without blocking UI thread
            var activeTask = GetMostActiveUnderlyingNseAsync();
            var marketCapTask = GetMarketCapSortedStocksNseAsync();

            await Task.WhenAll(activeTask, marketCapTask);

            var activeList = activeTask.Result;
            var marketCapDict = marketCapTask.Result;

            // Group allTokens by Name and Expiry
            var groupedTokens = await Task.Run(() =>
            {
                return allTokens.GroupBy(t => new { t.Name, t.Expiry })
                                .Select(g => new { g.Key.Name, g.Key.Expiry, Tokens = g.ToList() })
                                .ToList();
            });

            var stocksFound = new List<string>();

            // 1. Put SENSEX, NIFTY, and BANKNIFTY at the very top in exact priority order
            var priorityList = new List<string> { "SENSEX", "NIFTY", "BANKNIFTY" };
            foreach (var priority in priorityList)
            {
                if (uniqueNames.Contains(priority) && !stocksFound.Contains(priority))
                {
                    stocksFound.Add(priority);
                }
            }

            // 2. Sort all remaining stocks by Market Cap in descending order (highest market cap first)
            var remaining = uniqueNames.Where(name => !stocksFound.Contains(name)).ToList();
            remaining = remaining.OrderByDescending(s => marketCapDict.ContainsKey(s) ? marketCapDict[s] : 0)
                                 .ThenBy(s => s)
                                 .ToList();
            stocksFound.AddRange(remaining);

            // 3. Populate the checklist items, grouped by stock and expiry (sorted chronologically per stock)
            var list = new List<StockProgressItem>();
            foreach (var stock in stocksFound)
            {
                var stockGroups = groupedTokens.Where(g => g.Name == stock)
                                               .OrderBy(g => g.Expiry)
                                               .ToList();
                foreach (var group in stockGroups)
                {
                    var progressItem = new StockProgressItem();
                    progressItem.StockName = group.Name;
                    progressItem.Expiry = group.Expiry;
                    progressItem.TotalTokens = group.Tokens.Count;
                    progressItem.TokensList = group.Tokens;
                    
                    int completedCount = 0;
                    foreach (var token in group.Tokens)
                    {
                        if (_completedTokens.Contains(token.TradingSymbol))
                        {
                            completedCount++;
                        }
                    }
                    progressItem.CompletedTokens = completedCount;
                    progressItem.IsSelected = true;
                    list.Add(progressItem);
                }
            }

            // Rearrange checklist according to priority sequence:
            // 1. SENSEX current week expiry (1st)
            // 2. NIFTY current week expiry (1st)
            // 3. BANKNIFTY latest expiry (nearest 1st)
            // 4. SENSEX next week expiry (2nd)
            // 5. NIFTY next week expiry (2nd)
            // 6. SENSEX remaining expiries
            // 7. NIFTY remaining expiries
            // 8. BANKNIFTY remaining expiries
            // 9. Other stocks (sorted by Market Cap descending)
            var sensexItems = list.Where(i => i.StockName == "SENSEX").ToList();
            var niftyItems = list.Where(i => i.StockName == "NIFTY").ToList();
            var bankniftyItems = list.Where(i => i.StockName == "BANKNIFTY").ToList();
            var otherItems = list.Where(i => i.StockName != "SENSEX" && i.StockName != "NIFTY" && i.StockName != "BANKNIFTY").ToList();

            var sortedList = new List<StockProgressItem>();
            sortedList.AddRange(sensexItems.Take(1));          // SENSEX current week
            sortedList.AddRange(niftyItems.Take(1));           // NIFTY current week
            sortedList.AddRange(bankniftyItems.Take(1));       // BANKNIFTY latest
            sortedList.AddRange(sensexItems.Skip(1).Take(1));  // SENSEX next week
            sortedList.AddRange(niftyItems.Skip(1).Take(1));   // NIFTY next week

            sortedList.AddRange(sensexItems.Skip(2));
            sortedList.AddRange(niftyItems.Skip(2));
            sortedList.AddRange(bankniftyItems.Skip(1));
            sortedList.AddRange(otherItems); // Maintaining Market Cap descending order

            for (int i = 0; i < sortedList.Count; i++)
            {
                sortedList[i].IsSelected = (i < 5);
            }

            _stockProgressItems = sortedList;
            GridStocks.ItemsSource = _stockProgressItems;
            BtnStart.IsEnabled = true;
            LblStatus.Text = "Ready";

            // Check for --autostart flag passed from main app
            string[] args = Environment.GetCommandLineArgs();
            if (args.Any(a => string.Equals(a, "--autostart", StringComparison.OrdinalIgnoreCase) || 
                              string.Equals(a, "-autostart", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(a, "/autostart", StringComparison.OrdinalIgnoreCase)))
            {
                StartDownload();
            }
        }

        private async Task<List<string>> GetMostActiveUnderlyingNseAsync()
        {
            var activeList = new List<string>();
            try
            {
                var handler = new HttpClientHandler { UseCookies = true };
                using (var client = new HttpClient(handler))
                {
                    client.Timeout = TimeSpan.FromSeconds(5);
                    client.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
                    client.DefaultRequestHeaders.Add("Referer", "https://www.nseindia.com");
                    
                    await client.GetAsync("https://www.nseindia.com");
                    
                    var response = await client.GetAsync("https://www.nseindia.com/api/live-analysis-most-active-underlying?csv=true");
                    if (response.IsSuccessStatusCode)
                    {
                        string csvText = await response.Content.ReadAsStringAsync();
                        using (var reader = new StringReader(csvText))
                        {
                            string headerLine = reader.ReadLine();
                            if (headerLine != null)
                            {
                                string[] headers = headerLine.Split(',');
                                int symbolIdx = -1;
                                for (int i = 0; i < headers.Length; i++)
                                {
                                    if (headers[i].IndexOf("Symbol", StringComparison.OrdinalIgnoreCase) >= 0)
                                    {
                                        symbolIdx = i;
                                        break;
                                    }
                                }
                                
                                string line;
                                while ((line = reader.ReadLine()) != null)
                                {
                                    string[] parts = line.Split(',');
                                    if (symbolIdx >= 0 && symbolIdx < parts.Length)
                                    {
                                        string symbol = parts[symbolIdx].Trim().Replace("\"", "");
                                        if (!string.IsNullOrEmpty(symbol) && !activeList.Contains(symbol))
                                        {
                                            activeList.Add(symbol);
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                FyersDesktopApp.AppLogger.Log("[Downloader][WARNING] Failed to fetch active symbols from NSE API: " + ex.Message);
            }
            return activeList;
        }

        private async Task<Dictionary<string, double>> GetMarketCapSortedStocksNseAsync()
        {
            var marketCapDict = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var handler = new HttpClientHandler { UseCookies = true };
                using (var client = new HttpClient(handler))
                {
                    client.Timeout = TimeSpan.FromSeconds(5);
                    client.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
                    client.DefaultRequestHeaders.Add("Accept", "*/*");
                    client.DefaultRequestHeaders.Add("Referer", "https://www.nseindia.com/market-data/live-equity-market");

                    await client.GetAsync("https://www.nseindia.com");
                    await client.GetAsync("https://www.nseindia.com/market-data/live-equity-market");

                    var response = await client.GetAsync("https://www.nseindia.com/api/NextApi/apiClient/marketWatchApi?functionName=getIndicesData&symbol=SECURITIES%20IN%20F%26O");
                    if (!response.IsSuccessStatusCode)
                    {
                        response = await client.GetAsync("https://www.nseindia.com/api/NextApi/apiClient/marketWatchApi?functionName=getIndicesData&symbol=NIFTY%20500");
                    }

                    if (response.IsSuccessStatusCode)
                    {
                        string jsonText = await response.Content.ReadAsStringAsync();
                        var root = JObject.Parse(jsonText);
                        var dataObj = root["data"];
                        var dataArr = dataObj != null ? dataObj["data"] as JArray : null;
                        if (dataArr != null)
                        {
                            foreach (var item in dataArr)
                            {
                                string symbol = item["symbol"] != null ? item["symbol"].ToString().Trim() : null;
                                double ffmc = 0;
                                if (item["ffmc"] != null)
                                {
                                    double.TryParse(item["ffmc"].ToString(), out ffmc);
                                }

                                if (!string.IsNullOrEmpty(symbol) && ffmc > 0)
                                {
                                    marketCapDict[symbol] = ffmc;
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                FyersDesktopApp.AppLogger.Log("[Downloader][WARNING] Failed to fetch Market Cap data from NSE API: " + ex.Message);
            }
            return marketCapDict;
        }

        private string[] ParseCsvLine(string line)
        {
            var parts = new List<string>();
            bool inQuotes = false;
            int start = 0;
            for (int i = 0; i < line.Length; i++)
            {
                if (line[i] == '"')
                {
                    inQuotes = !inQuotes;
                }
                else if (line[i] == ',' && !inQuotes)
                {
                    parts.Add(CleanValue(line.Substring(start, i - start)));
                    start = i + 1;
                }
            }
            parts.Add(CleanValue(line.Substring(start)));
            return parts.ToArray();
        }

        private string CleanValue(string val)
        {
            val = val.Trim();
            if (val.StartsWith("\"") && val.EndsWith("\""))
            {
                val = val.Substring(1, val.Length - 2).Trim();
            }
            return val;
        }

        private void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            if (_isDownloading)
            {
                StopDownload();
                return;
            }

            StartDownload();
        }

        private void StartDownload()
        {
            _isDownloading = true;
            BtnStart.Content = "Stop Download";
            
            // Reload progress. If date has changed, this returns an empty set, resetting progress.
            _completedTokens = LoadProgress();

            _downloadStartTime = null;
            _totalTasksCurrentRun = 0;
            _completedTasksCurrentRun = 0;

            int queuedCount = 0;
            foreach (var item in _stockProgressItems)
            {
                // Reset completed count for the current run based on today's progress
                item.CompletedTokens = 0;
                item.ActiveTokens = 0;
                foreach (var token in item.TokensList)
                {
                    if (_completedTokens.Contains(token.TradingSymbol))
                    {
                        item.CompletedTokens++;
                    }
                    else if (item.IsSelected)
                    {
                        queuedCount++;
                    }
                }
            }

            SaveProgress();

            if (queuedCount > 0)
            {
                _downloadStartTime = DateTime.Now;
                _totalTasksCurrentRun = queuedCount;
                _completedTasksCurrentRun = 0;
                
                LblStatus.Text = "Downloading...";
                _timer.Start();

                Task.Run(() => ProcessQueueAsync());
            }
            else
            {
                LblStatus.Text = "All selected instruments up to date.";
                StopDownload();
            }
        }

        private void StopDownload()
        {
            _isDownloading = false;
            _timer.Stop();
            BtnStart.Content = "Start Download";
            BtnStart.IsEnabled = true;
            SaveProgress();

            if (BorderActiveDownloads != null)
            {
                BorderActiveDownloads.Visibility = Visibility.Collapsed;
            }
            if (TxtActiveDownloads != null)
            {
                TxtActiveDownloads.Text = "";
            }
        }

        private async Task ProcessQueueAsync()
        {
            foreach (var item in _stockProgressItems)
            {
                if (!_isDownloading) break;
                if (!item.IsSelected) continue;

                // Enqueue all tokens of this expiry that are not completed
                var expiryQueue = new ConcurrentQueue<DownloadTaskItem>();
                int queuedCount = 0;
                
                foreach (var token in item.TokensList)
                {
                    if (!_completedTokens.Contains(token.TradingSymbol))
                    {
                        expiryQueue.Enqueue(new DownloadTaskItem
                        {
                            StockName = item.StockName,
                            Token = token,
                            ProgressItem = item
                        });
                        queuedCount++;
                    }
                }

                if (queuedCount == 0) continue;

                var tracker = new ExpiryProgressTracker { PendingTasks = queuedCount };

                // Process this expiry's queue in parallel
                while (_isDownloading && tracker.PendingTasks > 0)
                {
                    int currentMax;
                    lock (_workersLock)
                    {
                        currentMax = _maxWorkers;
                    }

                    if (_activeWorkersCount < currentMax && expiryQueue.Count > 0)
                    {
                        DownloadTaskItem taskItem;
                        if (expiryQueue.TryDequeue(out taskItem))
                        {
                            Interlocked.Increment(ref _activeWorkersCount);
                            Dispatcher.Invoke((Action)(() =>
                            {
                                taskItem.ProgressItem.ActiveTokens++;
                            }));
#pragma warning disable 4014
                            Task.Run(() => DownloadTokenAsync(taskItem, expiryQueue, tracker));
#pragma warning restore 4014
                        }
                    }
                    else
                    {
                        await Task.Delay(30);
                    }
                }

                // Wait for all active workers for this expiry to finish before moving to the next
                while (_activeWorkersCount > 0)
                {
                    await Task.Delay(50);
                }
            }

            Dispatcher.Invoke((Action)(() =>
            {
                if (_isDownloading)
                {
                    LblStatus.Text = "Download Complete!";
                    StopDownload();
                }
            }));
        }

        private async Task DownloadTokenAsync(DownloadTaskItem taskItem, ConcurrentQueue<DownloadTaskItem> queue, ExpiryProgressTracker tracker)
        {
            int threadId = Thread.CurrentThread.ManagedThreadId;
            string symbolToShow = taskItem.Token.TradingSymbol;
            int colonIdx = symbolToShow.IndexOf(':');
            if (colonIdx >= 0) symbolToShow = symbolToShow.Substring(colonIdx + 1);
            _activeDownloads[threadId] = symbolToShow;

            bool success = false;
            bool needsRetry = false;
            int retryDelay = 0;
            bool isRateLimit = false;

            try
            {
                success = await ProcessTokenTask(taskItem);
            }
            catch (Exception ex)
            {
                string errMsg = ex.Message.ToLower();
                FyersDesktopApp.AppLogger.Log(string.Format("[Downloader][ERROR] Failed task {0}: {1}", taskItem.Token.TradingSymbol, ex.Message));

                if (errMsg.Contains("request limit reached") || errMsg.Contains("limit") || errMsg.Contains("429"))
                {
                    isRateLimit = true;
                    needsRetry = true;
                    retryDelay = 2000;
                }
                else if (errMsg.Contains("database is locked"))
                {
                    needsRetry = true;
                    retryDelay = 1000;
                }
                else
                {
                    // For any other exception (network timeout, API error, etc.), retry up to 3 times
                    // unless it is a known permanent error (like "not found")
                    bool isPermanentError = errMsg.Contains("not found") || errMsg.Contains("invalid") || errMsg.Contains("no data");
                    if (!isPermanentError && taskItem.RetryCount < 3)
                    {
                        taskItem.RetryCount++;
                        needsRetry = true;
                        retryDelay = 1000;
                        FyersDesktopApp.AppLogger.Log(string.Format("[Downloader][INFO] Retrying task {0} (attempt {1}/3) after error: {2}", taskItem.Token.TradingSymbol, taskItem.RetryCount, ex.Message));
                    }
                }
            }
            finally
            {
                string tempVal;
                _activeDownloads.TryRemove(threadId, out tempVal);
                Interlocked.Decrement(ref _activeWorkersCount);
                Dispatcher.Invoke((Action)(() =>
                {
                    taskItem.ProgressItem.ActiveTokens--;
                }));
            }

            if (needsRetry)
            {
                if (isRateLimit)
                {
                    ThrottleWorkers();
                }
                await Task.Delay(retryDelay);
                queue.Enqueue(taskItem); // Re-queue
            }

            if (success)
            {
                lock (_progressLock)
                {
                    _completedTokens.Add(taskItem.Token.TradingSymbol);
                }

                Dispatcher.Invoke((Action)(() =>
                {
                    taskItem.ProgressItem.CompletedTokens++;
                    _completedTasksCurrentRun++;
                }));

                Interlocked.Decrement(ref tracker.PendingTasks);
            }
            else if (!needsRetry)
            {
                // Permanent failure (or exceeded max retries), decrement pending tasks to avoid hang
                Interlocked.Decrement(ref tracker.PendingTasks);
            }
        }

        private void ThrottleWorkers()
        {
            lock (_workersLock)
            {
                _lastLimitHitTime = DateTime.Now;
                if (_maxWorkers > 1)
                {
                    _maxWorkers--;
                    Dispatcher.Invoke((Action)(() =>
                    {
                        LblWorkers.Text = string.Format("Workers: {0}", _maxWorkers);
                        LblStatus.Text = string.Format("Limit hit! Workers throttled to {0}", _maxWorkers);
                    }));
                }
            }
        }

        private async Task<bool> ProcessTokenTask(DownloadTaskItem taskItem)
        {
            string dbPath = Path.Combine(_basePath, "strategy_data", string.Format("{0}.db", taskItem.StockName.ToLower()));
            string tableName = "exp_" + taskItem.Token.Expiry.Replace("-", "_");
            InitializeDatabase(dbPath, taskItem.Token.Expiry);

            string connStr = string.Format("Data Source={0};Version=3;FailIfMissing=False;", dbPath);
            string lastDateStr = null;

            using (var conn = new SQLiteConnection(connStr))
            {
                conn.Open();
                string query = string.Format("SELECT MAX(date) FROM [{0}] WHERE tradingsymbol = @token", tableName);
                using (var cmd = new SQLiteCommand(query, conn))
                {
                    cmd.Parameters.AddWithValue("@token", taskItem.Token.TradingSymbol);
                    var res = cmd.ExecuteScalar();
                    if (res != DBNull.Value && res != null)
                    {
                        lastDateStr = res.ToString();
                    }
                }
            }

            DateTime endTime = DateTime.Today.Date.AddHours(15).AddMinutes(30);
            DateTime startTime = endTime.AddDays(-45);

            DateTime lastDate = DateTime.MinValue;
            if (!string.IsNullOrEmpty(lastDateStr) && DateTime.TryParseExact(lastDateStr, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out lastDate))
            {
                startTime = lastDate;
            }

            if (startTime >= endTime)
            {
                return true; // Already updated
            }

            var candles = await _fyersClient.GetHistoryAsync(taskItem.Token.TradingSymbol, "5", startTime, endTime, throwOnError: true);
            if (candles == null || candles.Count == 0) return true;

            // Skip the last incomplete candle if it matches current live minute
            if (candles.Count > 0 && candles[candles.Count - 1].Date >= DateTime.Now.AddMinutes(-5))
            {
                candles.RemoveAt(candles.Count - 1);
            }

            var insertCandles = new List<FyersDesktopApp.Candle>();
            foreach (var c in candles)
            {
                if (string.IsNullOrEmpty(lastDateStr) || c.Date > lastDate)
                {
                    insertCandles.Add(c);
                }
            }

            if (insertCandles.Count == 0) return true;

            using (var conn = new SQLiteConnection(connStr))
            {
                conn.Open();
                using (var trans = conn.BeginTransaction())
                {
                    string insertQuery = string.Format(@"
                        INSERT OR IGNORE INTO [{0}] (
                            time, date, open, high, low, close, volume, oi, 
                            tradingsymbol, name, expiry, strike, lot_size, instrument_type
                        ) VALUES (
                            @time, @date, @open, @high, @low, @close, @volume, @oi, 
                            @tradingsymbol, @name, @expiry, @strike, @lot_size, @instrument_type
                        );", tableName);

                    using (var cmd = new SQLiteCommand(insertQuery, conn, trans))
                    {
                        foreach (var c in insertCandles)
                        {
                            cmd.Parameters.Clear();
                            cmd.Parameters.AddWithValue("@time", c.Timestamp);
                            cmd.Parameters.AddWithValue("@date", c.Date.ToString("yyyy-MM-dd HH:mm:ss"));
                            cmd.Parameters.AddWithValue("@open", c.Open);
                            cmd.Parameters.AddWithValue("@high", c.High);
                            cmd.Parameters.AddWithValue("@low", c.Low);
                            cmd.Parameters.AddWithValue("@close", c.Close);
                            cmd.Parameters.AddWithValue("@volume", c.Volume);
                            cmd.Parameters.AddWithValue("@oi", c.OpenInterest);
                            cmd.Parameters.AddWithValue("@tradingsymbol", taskItem.Token.TradingSymbol);
                            cmd.Parameters.AddWithValue("@name", taskItem.Token.Name);
                            cmd.Parameters.AddWithValue("@expiry", taskItem.Token.Expiry);
                            cmd.Parameters.AddWithValue("@strike", taskItem.Token.Strike);
                            cmd.Parameters.AddWithValue("@lot_size", taskItem.Token.LotSize);
                            cmd.Parameters.AddWithValue("@instrument_type", taskItem.Token.InstrumentType);

                            cmd.ExecuteNonQuery();
                        }
                    }
                    trans.Commit();
                }
            }

            return true;
        }

        private void InitializeDatabase(string dbPath, string expiry = null)
        {
            string dir = Path.GetDirectoryName(dbPath);
            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string connStr = string.Format("Data Source={0};Version=3;FailIfMissing=False;", dbPath);
            using (var conn = new SQLiteConnection(connStr))
            {
                conn.Open();
                using (var cmd = new SQLiteCommand("PRAGMA journal_mode=WAL;", conn))
                {
                    cmd.ExecuteNonQuery();
                }

                if (!string.IsNullOrEmpty(expiry))
                {
                    string tableName = "exp_" + expiry.Replace("-", "_");
                    string createTableQuery = string.Format(@"
                        CREATE TABLE IF NOT EXISTS [{0}] (
                            time INTEGER,
                            date TEXT,
                            open REAL,
                            high REAL,
                            low REAL,
                            close REAL,
                            volume REAL,
                            oi REAL,
                            tradingsymbol TEXT,
                            name TEXT,
                            expiry TEXT,
                            strike REAL,
                            lot_size INTEGER,
                            instrument_type TEXT,
                            PRIMARY KEY (date, name, expiry, strike, instrument_type)
                        );", tableName);

                    using (var cmd = new SQLiteCommand(createTableQuery, conn))
                    {
                        cmd.ExecuteNonQuery();
                    }

                    string[] createIndexQueries = new string[]
                    {
                        string.Format("CREATE INDEX IF NOT EXISTS idx_{0}_date ON [{0}](date);", tableName),
                        string.Format("CREATE INDEX IF NOT EXISTS idx_{0}_tradingsymbol_date ON [{0}](date, tradingsymbol);", tableName),
                        string.Format("CREATE INDEX IF NOT EXISTS idx_{0}_tradingsymbol_dated ON [{0}](date, instrument_type);", tableName),
                        string.Format("CREATE INDEX IF NOT EXISTS idx_{0}_taingsymbol_dsd ON [{0}](date, expiry);", tableName),
                        string.Format("CREATE INDEX IF NOT EXISTS idx_{0}_trdingsymbol_dsd ON [{0}](expiry);", tableName),
                        string.Format("CREATE INDEX IF NOT EXISTS idx_{0}_trangsymbol_dsd ON [{0}](date, name, expiry);", tableName)
                    };

                    foreach (var indexQuery in createIndexQueries)
                    {
                        using (var cmd = new SQLiteCommand(indexQuery, conn))
                        {
                            cmd.ExecuteNonQuery();
                        }
                    }
                }
            }
        }

        private void SaveProgress()
        {
            try
            {
                string path = Path.Combine(_basePath, PROGRESS_FILE);
                lock (_progressLock)
                {
                    var obj = new JObject();
                    obj["date"] = DateTime.Today.ToString("yyyy-MM-dd");
                    obj["tokens"] = new JArray(_completedTokens.ToList());
                    File.WriteAllText(path, obj.ToString());
                }
            }
            catch (Exception ex)
            {
                FyersDesktopApp.AppLogger.Log("[Downloader][ERROR] Failed to save progress: " + ex.Message);
            }
        }

        private HashSet<string> LoadProgress()
        {
            var set = new HashSet<string>();
            try
            {
                string path = Path.Combine(_basePath, PROGRESS_FILE);
                if (File.Exists(path))
                {
                    string jsonStr = File.ReadAllText(path);
                    var obj = JObject.Parse(jsonStr);
                    string dateStr = obj["date"] != null ? obj["date"].ToString() : null;
                    if (dateStr == DateTime.Today.ToString("yyyy-MM-dd"))
                    {
                        var tokensArray = obj["tokens"] as JArray;
                        if (tokensArray != null)
                        {
                            foreach (var tok in tokensArray)
                            {
                                set.Add(tok.ToString());
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                FyersDesktopApp.AppLogger.Log("[Downloader][ERROR] Failed to load progress: " + ex.Message);
            }
            return set;
        }

        private void Timer_Tick(object sender, EventArgs e)
        {
            // Restore workers count after 5 minutes of no limits
            lock (_workersLock)
            {
                if (_maxWorkers < INITIAL_MAX_WORKERS && _lastLimitHitTime != DateTime.MinValue)
                {
                    if ((DateTime.Now - _lastLimitHitTime).TotalSeconds > 300)
                    {
                        _maxWorkers++;
                        _lastLimitHitTime = DateTime.Now; // reset timer for gradual increment
                        LblWorkers.Text = string.Format("Workers: {0}", _maxWorkers);
                        LblStatus.Text = string.Format("Restored 1 worker. Workers: {0}", _maxWorkers);
                    }
                }
            }

            if (_isDownloading && _activeDownloads.Count > 0)
            {
                TxtActiveDownloads.Text = string.Join(", ", _activeDownloads.Values.Distinct().OrderBy(x => x));
                BorderActiveDownloads.Visibility = Visibility.Visible;
            }
            else
            {
                TxtActiveDownloads.Text = "";
                BorderActiveDownloads.Visibility = Visibility.Collapsed;
            }

            if (!_downloadStartTime.HasValue || _totalTasksCurrentRun == 0) return;

            var elapsed = DateTime.Now - _downloadStartTime.Value;
            string elapsedStr = string.Format("{0:00}:{1:00}:{2:00}", (int)elapsed.TotalHours, elapsed.Minutes, elapsed.Seconds);

            string activeMsg = "";
            if (_activeDownloads.Count > 0)
            {
                activeMsg = " | Active: " + string.Join(", ", _activeDownloads.Values.Take(2));
                if (_activeDownloads.Count > 2) activeMsg += "...";
            }

            if (_completedTasksCurrentRun > 0)
            {
                double rate = _completedTasksCurrentRun / elapsed.TotalSeconds;
                int remaining = _totalTasksCurrentRun - _completedTasksCurrentRun;
                double estSecs = rate > 0 ? (remaining / rate) : 0;
                var remainingSpan = TimeSpan.FromSeconds(estSecs);
                string remainingStr = string.Format("{0:00}:{1:00}:{2:00}", (int)remainingSpan.TotalHours, remainingSpan.Minutes, remainingSpan.Seconds);

                LblStatus.Text = string.Format("Downloading{0} | Elapsed: {1} | Remaining: {2} | Done: {3}/{4}", activeMsg, elapsedStr, remainingStr, _completedTasksCurrentRun, _totalTasksCurrentRun);
            }
            else
            {
                LblStatus.Text = string.Format("Downloading{0} | Elapsed: {1} | Remaining: Calc... | Done: 0/{2}", activeMsg, elapsedStr, _totalTasksCurrentRun);
            }
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            _isDownloading = false;
            _timer.Stop();
            SaveProgress();
        }

        private void BtnSelectAll_Click(object sender, RoutedEventArgs e)
        {
            if (_stockProgressItems != null)
            {
                foreach (var item in _stockProgressItems)
                {
                    item.IsSelected = true;
                }
            }
        }

        private void BtnDeselectAll_Click(object sender, RoutedEventArgs e)
        {
            if (_stockProgressItems != null)
            {
                foreach (var item in _stockProgressItems)
                {
                    item.IsSelected = false;
                }
            }
        }
    }

    public class DownloadTaskItem
    {
        public string StockName { get; set; }
        public FyersDesktopApp.InstrumentToken Token { get; set; }
        public StockProgressItem ProgressItem { get; set; }
        public int RetryCount { get; set; }
    }

    public class ExpiryProgressTracker
    {
        public int PendingTasks;
    }

    public class StockProgressItem : INotifyPropertyChanged
    {
        private bool _isSelected = true;
        private int _completedTokens = 0;
        private int _totalTokens = 0;
        private int _activeTokens = 0;

        public string StockName { get; set; }
        public string Expiry { get; set; }

        public bool IsSelected
        {
            get { return _isSelected; }
            set { _isSelected = value; OnPropertyChanged("IsSelected"); }
        }

        public int CompletedTokens
        {
            get { return _completedTokens; }
            set 
            { 
                _completedTokens = value; 
                OnPropertyChanged("CompletedTokens"); 
                OnPropertyChanged("ProgressValue"); 
                OnPropertyChanged("StatusText"); 
            }
        }

        public int TotalTokens
        {
            get { return _totalTokens; }
            set 
            { 
                _totalTokens = value; 
                OnPropertyChanged("TotalTokens"); 
                OnPropertyChanged("StatusText"); 
            }
        }

        public int ActiveTokens
        {
            get { return _activeTokens; }
            set
            {
                _activeTokens = value;
                OnPropertyChanged("ActiveTokens");
                OnPropertyChanged("ProgressValue");
                OnPropertyChanged("IsDownloadingSymbol");
                OnPropertyChanged("StatusText");
            }
        }

        public int ProgressValue
        {
            get { return CompletedTokens + ActiveTokens; }
        }

        public bool IsDownloadingSymbol
        {
            get { return ActiveTokens > 0; }
        }

        public string StatusText
        {
            get
            {
                int pct = TotalTokens > 0 ? (CompletedTokens * 100 / TotalTokens) : 0;
                string baseText = string.Format("{0} / {1} ({2}%)", CompletedTokens, TotalTokens, pct);
                if (ActiveTokens > 0)
                {
                    return string.Format("{0} [Downloading: {1}]", baseText, ActiveTokens);
                }
                return baseText;
            }
        }

        public List<FyersDesktopApp.InstrumentToken> TokensList { get; set; }

        public StockProgressItem()
        {
            TokensList = new List<FyersDesktopApp.InstrumentToken>();
        }

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged(string name)
        {
            if (PropertyChanged != null)
            {
                PropertyChanged(this, new PropertyChangedEventArgs(name));
            }
        }
    }
}
