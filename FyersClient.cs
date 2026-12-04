using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FyersDesktopApp
{
    public class FyersClient
    {
        public string AppId { get; set; }
        public string AccessToken { get; private set; }
        public string KotakConsumerKey { get; set; }
        public string KotakBaseUrl { get; set; }
        private readonly HttpClient _httpClient;

        private static readonly System.Threading.SemaphoreSlim _rateLimitGate = new System.Threading.SemaphoreSlim(1, 1);
        private static readonly Queue<DateTime> _pacedRequestTimestamps = new Queue<DateTime>();
        private static readonly System.Threading.SemaphoreSlim _historyRateGate = new System.Threading.SemaphoreSlim(1, 1);
        private static DateTime _lastHistoryRequestUtc = DateTime.MinValue;
        private DateTime _dailyLimitDate = DateTime.MinValue;
        private bool _isDailyPlanLimitReached = false;

        private readonly Dictionary<string, string> _symbolToNeoMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _optionKeyToNeoMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly object _neoMapLock = new object();

        public bool IsDailyPlanLimitReached
        {
            get
            {
                if (_isDailyPlanLimitReached && _dailyLimitDate < DateTime.Today)
                {
                    _isDailyPlanLimitReached = false;
                }
                return _isDailyPlanLimitReached;
            }
        }

        private async Task PaceHistoryRequestAsync()
        {
            await _historyRateGate.WaitAsync();
            try
            {
                DateTime now = DateTime.UtcNow;
                double elapsedMs = (now - _lastHistoryRequestUtc).TotalMilliseconds;
                if (elapsedMs < 1080)
                {
                    int waitMs = (int)Math.Ceiling(1080 - elapsedMs);
                    if (waitMs > 0) await Task.Delay(waitMs);
                }
                _lastHistoryRequestUtc = DateTime.UtcNow;
            }
            finally
            {
                _historyRateGate.Release();
            }
        }

        private void AddKotakHeaders(HttpRequestMessage request)
        {
            string key = KotakConsumerKey ?? "";
            request.Headers.TryAddWithoutValidation("Authorization", key);
            request.Headers.TryAddWithoutValidation("neo-fin-key", "neotradeapi");
        }

        public string ResolveToNeoSymbol(string symbol)
        {
            if (string.IsNullOrWhiteSpace(symbol)) return symbol;
            string s = symbol.Trim();
            if (s.Contains("|")) return s;

            switch (s.ToUpperInvariant())
            {
                case "NSE:NIFTY50-INDEX":
                case "NIFTY":
                case "NIFTY 50":
                    return "nse_cm|Nifty 50";
                case "NSE:NIFTYBANK-INDEX":
                case "BANKNIFTY":
                case "NIFTY BANK":
                    return "nse_cm|Nifty Bank";
                case "NSE:FINNIFTY-INDEX":
                case "FINNIFTY":
                    return "nse_cm|Nifty Fin Service";
                case "NSE:MIDCPNIFTY-INDEX":
                case "MIDCPNIFTY":
                    return "nse_cm|NIFTY MID SELECT";
                case "NSE:INDIAVIX-INDEX":
                case "INDIAVIX":
                case "INDIA VIX":
                    return "nse_cm|India VIX";
                case "BSE:SENSEX-INDEX":
                case "SENSEX":
                    return "bse_cm|SENSEX";
                case "BSE:BANKEX-INDEX":
                case "BANKEX":
                    return "bse_cm|BANKEX";
            }

            lock (_neoMapLock)
            {
                string mapped;
                if (_symbolToNeoMap.TryGetValue(s, out mapped))
                {
                    return mapped;
                }
                if (s.StartsWith("NSE:", StringComparison.OrdinalIgnoreCase) && s.EndsWith("-EQ", StringComparison.OrdinalIgnoreCase))
                {
                    string bare = s.Substring(4, s.Length - 7);
                    if (_symbolToNeoMap.TryGetValue(bare, out mapped))
                    {
                        return mapped;
                    }
                }

                // Fallback: parse legacy Fyers weekly option symbol e.g. NSE:NIFTY26D0825600CE
                var m = System.Text.RegularExpressions.Regex.Match(
                    s.ToUpperInvariant(),
                    @"^(?:NSE|BSE):([A-Z0-9-]+?)(\d{2})([1-9OND])(\d{2})(\d+(?:\.\d+)?)(CE|PE)$");
                if (m.Success)
                {
                    string uName = m.Groups[1].Value;
                    int yy = int.Parse(m.Groups[2].Value);
                    string mCode = m.Groups[3].Value;
                    int dd = int.Parse(m.Groups[4].Value);
                    string stk = m.Groups[5].Value;
                    string opt = m.Groups[6].Value;
                    int mm = mCode == "O" ? 10 : (mCode == "N" ? 11 : (mCode == "D" ? 12 : int.Parse(mCode)));
                    string expStr = string.Format("{0:D4}-{1:D2}-{2:D2}", 2000 + yy, mm, dd);
                    string key = string.Format("{0}|{1}|{2}|{3}", uName, expStr, stk, opt);
                    if (_optionKeyToNeoMap.TryGetValue(key, out mapped))
                    {
                        return mapped;
                    }
                }
            }

            return s;
        }

        private async Task PaceRequestAsync()
        {
            await _rateLimitGate.WaitAsync();
            try
            {
                while (true)
                {
                    DateTime now = DateTime.UtcNow;
                    while (_pacedRequestTimestamps.Count > 0 && (now - _pacedRequestTimestamps.Peek()).TotalMilliseconds > 1050)
                    {
                        _pacedRequestTimestamps.Dequeue();
                    }

                    if (_pacedRequestTimestamps.Count < 4)
                    {
                        _pacedRequestTimestamps.Enqueue(now);
                        break;
                    }

                    int waitMs = (int)Math.Ceiling(1060 - (now - _pacedRequestTimestamps.Peek()).TotalMilliseconds);
                    if (waitMs < 50) waitMs = 50;
                    await Task.Delay(waitMs);
                }
            }
            finally
            {
                _rateLimitGate.Release();
            }
        }

        private async Task<Tuple<HttpResponseMessage, string>> SendTrackedAsync(
            HttpRequestMessage request,
            string endpointName,
            string targetDesc,
            string requestInfo = null)
        {
            await PaceRequestAsync();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string method = request.Method != null ? request.Method.Method : "GET";
            long reqId = ApiRequestTracker.RecordSent(method, endpointName, targetDesc, requestInfo ?? (request.RequestUri != null ? request.RequestUri.ToString() : ""));
            try
            {
                var response = await _httpClient.SendAsync(request);
                sw.Stop();
                string content = await response.Content.ReadAsStringAsync();
                int code = (int)response.StatusCode;
                bool isDailyLimit = !string.IsNullOrEmpty(content) &&
                    content.IndexOf("requests/day", StringComparison.OrdinalIgnoreCase) >= 0;
                if (isDailyLimit)
                {
                    _isDailyPlanLimitReached = true;
                    _dailyLimitDate = DateTime.Today;
                }

                bool isRateLimit = code == 429 ||
                    (!string.IsNullOrEmpty(content) &&
                     (content.IndexOf("\"code\":-360", StringComparison.OrdinalIgnoreCase) >= 0 ||
                      content.IndexOf("\"code\":-429", StringComparison.OrdinalIgnoreCase) >= 0 ||
                      content.IndexOf("rate limit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                      content.IndexOf("request limit", StringComparison.OrdinalIgnoreCase) >= 0));
                bool isError = !response.IsSuccessStatusCode ||
                    (!string.IsNullOrEmpty(content) && content.IndexOf("\"s\":\"error\"", StringComparison.OrdinalIgnoreCase) >= 0);

                string statusText = isRateLimit
                    ? (isDailyLimit ? string.Format("{0} DAILY LIMIT", code) : string.Format("{0} RATE LIMIT", code))
                    : (response.IsSuccessStatusCode ? (isError ? string.Format("{0} API ERR", code) : string.Format("{0} OK", code)) : string.Format("{0} {1}", code, response.StatusCode));

                string respSummary = content != null && content.Length > 500 ? content.Substring(0, 500) + "..." : (content ?? "");
                ApiRequestTracker.RecordResponse(reqId, code, statusText, sw.ElapsedMilliseconds, isRateLimit, isError, respSummary);

                return Tuple.Create(response, content);
            }
            catch (Exception ex)
            {
                sw.Stop();
                ApiRequestTracker.RecordResponse(reqId, 0, "EXCEPTION", sw.ElapsedMilliseconds, false, true, ex.Message);
                throw;
            }
        }
        private readonly string _baseDir;

        private List<InstrumentToken> _cachedTokens = null;
        private readonly object _tokensLock = new object();
        private bool _isPreloading = false;

        private List<string> _niftyExpiryDates = new List<string>();
        /// <summary>Sorted unique Nifty expiry dates (yyyy-MM-dd) extracted from instrument CSV at startup.</summary>
        public List<string> NiftyExpiryDates
        {
            get { return _niftyExpiryDates; }
            private set { _niftyExpiryDates = value; }
        }

        public FyersClient()
        {
            LoadKotakSettings();
            _httpClient = new HttpClient();
            _baseDir = AppDomain.CurrentDomain.BaseDirectory;

            // Preload instrument tokens in the RAM cache at startup asynchronously
            Task.Run(() => PreloadInstrumentTokens());
        }

        private void LoadKotakSettings()
        {
            try
            {
                var settings = SettingsManager.Load();
                KotakConsumerKey = settings.KotakConsumerKey ?? "";
                KotakBaseUrl = !string.IsNullOrEmpty(settings.KotakBaseUrl)
                    ? settings.KotakBaseUrl
                    : "https://e41.kotaksecurities.com/";
                if (!KotakBaseUrl.EndsWith("/")) KotakBaseUrl += "/";
                AppId = !string.IsNullOrEmpty(settings.AppId) ? settings.AppId : KotakConsumerKey;
                AccessToken = KotakConsumerKey;
            }
            catch
            {
                KotakConsumerKey = "";
                KotakBaseUrl = "https://e41.kotaksecurities.com/";
                AppId = "";
                AccessToken = "";
            }
        }

        public bool LoadToken()
        {
            LoadKotakSettings();
            if (!string.IsNullOrEmpty(KotakConsumerKey))
            {
                string displayKey = KotakConsumerKey.Substring(0, Math.Min(8, KotakConsumerKey.Length));
                Console.WriteLine(string.Format("[INFO] Kotak Neo Client initialized (no-login mode) with Consumer Key: {0}...", displayKey));
                return true;
            }
            return false;
        }

        public string GetTokenFilePath()
        {
            return Path.Combine(_baseDir, "fyers_access_token.txt");
        }

        public string GetInstrumentTokensFilePath()
        {
            return Path.Combine(_baseDir, "fyers_instrument_token_file.csv");
        }

        public bool IsKotakInstrumentFileUpToDate()
        {
            try
            {
                string csvPath = GetInstrumentTokensFilePath();
                if (!File.Exists(csvPath)) return false;
                if (File.GetLastWriteTime(csvPath).Date != DateTime.Today) return false;
                using (var reader = new StreamReader(csvPath))
                {
                    string header = reader.ReadLine();
                    return !string.IsNullOrEmpty(header) && header.IndexOf("kotak_trd_symbol", StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch
            {
                return false;
            }
        }

        public void PreloadInstrumentTokens()
        {
            lock (_tokensLock)
            {
                if (_cachedTokens != null || _isPreloading) return;
                _isPreloading = true;
            }

            var tokens = new List<InstrumentToken>();
            var niftyExpiries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string csvPath = GetInstrumentTokensFilePath();
            if (!File.Exists(csvPath))
            {
                Console.WriteLine(string.Format("[WARNING] Preload CSV instrument file not found at: {0}", csvPath));
                lock (_tokensLock) { _isPreloading = false; }
                return;
            }

            try
            {
                DateTime startTime = DateTime.Now;
                using (var reader = new StreamReader(csvPath))
                {
                    string headerLine = reader.ReadLine();
                    if (headerLine == null)
                    {
                        lock (_tokensLock) { _isPreloading = false; }
                        return;
                    }

                    string[] headers = headerLine.Split(',');
                    int idxSymbol    = Array.IndexOf(headers, "tradingsymbol");
                    int idxName      = Array.IndexOf(headers, "name");
                    int idxStrike    = Array.IndexOf(headers, "strike");
                    int idxExpiry    = Array.IndexOf(headers, "expiry");
                    int idxInstType  = Array.IndexOf(headers, "instrument_type");
                    int idxExchange  = Array.IndexOf(headers, "exchange");
                    int idxLotSize   = Array.IndexOf(headers, "lot_size");
                    int idxFileType  = Array.IndexOf(headers, "file_type");
                    int idxKotakTrd  = Array.IndexOf(headers, "kotak_trd_symbol");
                    int idxSegment   = headers.Length - 1;

                    if (idxSymbol == -1 || idxName == -1)
                    {
                        idxSymbol    = 0;
                        idxName      = 3;
                        idxStrike    = 5;
                        idxExpiry    = 6;
                        idxInstType  = 7;
                        idxExchange  = 1;
                        idxLotSize   = 2;
                        idxFileType  = 8;
                        idxSegment   = -1;
                    }

                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        string[] parts = ParseCsvLine(line);
                        if (parts.Length <= Math.Max(idxSymbol, idxName)) continue;

                        string name = parts[idxName].Trim();
                        string symbol = idxSymbol < parts.Length ? parts[idxSymbol].Trim() : "";
                        string fileType = idxFileType < parts.Length ? parts[idxFileType].Trim() : "";
                        string exchange = idxExchange < parts.Length ? parts[idxExchange].Trim() : "";
                        string segCol = (idxSegment >= 0 && idxSegment < parts.Length) ? parts[idxSegment].Trim() : "";

                        if (string.IsNullOrEmpty(fileType) && idxSegment >= 0 && idxSegment < parts.Length)
                        {
                            if (segCol.EndsWith("_FO", StringComparison.OrdinalIgnoreCase))
                                fileType = "fno";
                            else if (segCol.EndsWith("_CM", StringComparison.OrdinalIgnoreCase))
                                fileType = "cm";
                        }

                        bool isCash = string.Equals(fileType, "cm", StringComparison.OrdinalIgnoreCase) || exchange.Contains("CM");
                        if (isCash)
                        {
                            if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(symbol) && symbol.Contains("|"))
                            {
                                lock (_neoMapLock)
                                {
                                    _symbolToNeoMap[name] = symbol;
                                    _symbolToNeoMap["NSE:" + name + "-EQ"] = symbol;
                                }
                            }
                            continue; // skip cash derivatives at pre-load level for performance
                        }

                        if (idxKotakTrd >= 0 && idxKotakTrd < parts.Length)
                        {
                            string kotakTrd = parts[idxKotakTrd].Trim();
                            if (!string.IsNullOrEmpty(kotakTrd) && !string.IsNullOrEmpty(symbol) && symbol.Contains("|"))
                            {
                                lock (_neoMapLock)
                                {
                                    _symbolToNeoMap[kotakTrd] = symbol;
                                }
                            }
                        }

                        double strike = 0;
                        if (idxStrike < parts.Length)
                        {
                            double.TryParse(parts[idxStrike], NumberStyles.Any, CultureInfo.InvariantCulture, out strike);
                        }

                        string tokExpiry = idxExpiry < parts.Length ? parts[idxExpiry].Trim() : "";
                        if (!string.IsNullOrEmpty(tokExpiry))
                        {
                            long unixTs;
                            if (long.TryParse(tokExpiry, out unixTs) && unixTs > 1000000000L)
                            {
                                var dt = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                                             .AddSeconds(unixTs)
                                             .ToLocalTime();
                                tokExpiry = dt.ToString("yyyy-MM-dd");
                            }
                        }

                        string instType = idxInstType < parts.Length ? parts[idxInstType].Trim() : "";
                        int lotSize = 1;
                        if (idxLotSize < parts.Length)
                        {
                            int.TryParse(parts[idxLotSize], out lotSize);
                        }

                        if (!string.IsNullOrEmpty(symbol) && symbol.Contains("|") &&
                            !string.IsNullOrEmpty(tokExpiry) && strike > 0 &&
                            (string.Equals(instType, "CE", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(instType, "PE", StringComparison.OrdinalIgnoreCase)))
                        {
                            string optKey = string.Format("{0}|{1}|{2}|{3}",
                                name.ToUpperInvariant(),
                                tokExpiry,
                                strike.ToString("0.##", CultureInfo.InvariantCulture),
                                instType.ToUpperInvariant());
                            lock (_neoMapLock)
                            {
                                _optionKeyToNeoMap[optKey] = symbol;
                            }
                        }

                        // Collect unique Nifty expiry dates for chart markers
                        if (!string.IsNullOrEmpty(tokExpiry) &&
                            string.Equals(name, "NIFTY", StringComparison.OrdinalIgnoreCase))
                        {
                            niftyExpiries.Add(tokExpiry);
                        }

                        tokens.Add(new InstrumentToken
                        {
                            TradingSymbol = symbol,
                            Name = name,
                            Strike = strike,
                            Expiry = tokExpiry,
                            InstrumentType = instType,
                            Exchange = exchange,
                            LotSize = lotSize > 0 ? lotSize : 1,
                            FileType = fileType
                        });
                    }
                }

                lock (_tokensLock)
                {
                    _cachedTokens = tokens;
                    _isPreloading = false;
                }

                // Update and load merged nifty expiries from file
                UpdateNiftyExpiriesFile(niftyExpiries);

                double elapsedSecs = (DateTime.Now - startTime).TotalSeconds;
                Console.WriteLine(string.Format("[INFO] Successfully preloaded {0} instrument tokens into memory in {1:F2} seconds. Found {2} unique Nifty expiry dates (including historical).", tokens.Count, elapsedSecs, NiftyExpiryDates.Count));
            }
            catch (Exception ex)
            {
                lock (_tokensLock) { _isPreloading = false; }
                Console.WriteLine("[ERROR] Failed to preload instrument tokens: " + ex.Message);
            }
        }

        private void UpdateNiftyExpiriesFile(HashSet<string> currentExpiries)
        {
            try
            {
                string jsonPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "nifty_expiries.json");
                var allExpiries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                // 1. Load existing expiries from file if it exists
                if (File.Exists(jsonPath))
                {
                    string jsonContent = File.ReadAllText(jsonPath);
                    if (!string.IsNullOrEmpty(jsonContent))
                    {
                        var loaded = JsonConvert.DeserializeObject<List<string>>(jsonContent);
                        if (loaded != null)
                        {
                            foreach (var exp in loaded)
                            {
                                if (!string.IsNullOrEmpty(exp))
                                {
                                    allExpiries.Add(exp.Trim());
                                }
                            }
                        }
                    }
                }

                // 2. Add current expiries from the CSV
                foreach (var exp in currentExpiries)
                {
                    if (!string.IsNullOrEmpty(exp))
                    {
                        allExpiries.Add(exp.Trim());
                    }
                }

                // 3. Sort and save back to file
                var sortedList = new List<string>(allExpiries);
                sortedList.Sort(StringComparer.OrdinalIgnoreCase);

                string outputJson = JsonConvert.SerializeObject(sortedList, Formatting.Indented);
                File.WriteAllText(jsonPath, outputJson);

                // 4. Update the public NiftyExpiryDates list with all (past + current + future) expiries
                NiftyExpiryDates = sortedList;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] UpdateNiftyExpiriesFile failed: " + ex.Message);
            }
        }

        public List<InstrumentToken> LoadInstrumentTokens(string selectedIndex, string expiry = null, double? indexPrice = null)
        {
            List<InstrumentToken> allSource = null;
            lock (_tokensLock)
            {
                allSource = _cachedTokens;
            }

            if (allSource == null)
            {
                // Fallback to old streaming disk parser if RAM cache is not preloaded yet!
                Console.WriteLine("[INFO] RAM cache not ready yet. Parsing CSV from disk...");
                return LoadInstrumentTokensFromDisk(selectedIndex, expiry, indexPrice);
            }

            // In-Memory Filtering (LINQ - Extremely fast!)
            double topRange = double.MaxValue;
            double bottomRange = 0;
            if (indexPrice.HasValue && indexPrice.Value > 0)
            {
                topRange = indexPrice.Value * 1.30;
                bottomRange = indexPrice.Value / 1.30;
            }

            bool isSensexOrBankex = string.Equals(selectedIndex, "SENSEX", StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(selectedIndex, "BANKEX", StringComparison.OrdinalIgnoreCase);

            var query = allSource.Where(t => string.Equals(t.Name, selectedIndex, StringComparison.OrdinalIgnoreCase));

            query = query.Where(t => {
                bool isBseInstrument = t.TradingSymbol.StartsWith("BSE:", StringComparison.OrdinalIgnoreCase) ||
                                       t.Exchange.IndexOf("BSE", StringComparison.OrdinalIgnoreCase) >= 0;
                return isSensexOrBankex ? isBseInstrument : !isBseInstrument;
            });

            if (expiry != null)
            {
                query = query.Where(t => string.Equals(t.Expiry, expiry, StringComparison.OrdinalIgnoreCase));
            }

            if (indexPrice.HasValue && indexPrice.Value > 0)
            {
                query = query.Where(t => t.Strike == 0 || (t.Strike >= bottomRange && t.Strike <= topRange));
            }

            var result = query.ToList();
            Console.WriteLine(string.Format("[INFO] Loaded {0} tokens from memory cache for '{1}' in {2} strikes filter.", result.Count, selectedIndex, expiry ?? "ALL"));
            return result;
        }

        /// <summary>
        /// Highly optimized streaming parser for the 28MB+ instrument CSV file.
        /// Avoids loading the full file into memory. Caches only matching elements.
        /// </summary>
        public List<InstrumentToken> LoadInstrumentTokensFromDisk(string selectedIndex, string expiry = null, double? indexPrice = null)
        {
            var tokens = new List<InstrumentToken>();
            string csvPath = GetInstrumentTokensFilePath();
            if (!File.Exists(csvPath))
            {
                Console.WriteLine(string.Format("[WARNING] CSV instrument file not found at: {0}", csvPath));
                return tokens;
            }

            try
            {
                using (var reader = new StreamReader(csvPath))
                {
                    string headerLine = reader.ReadLine();
                    if (headerLine == null) return tokens;

                    // Parse header to map columns
                    string[] headers = headerLine.Split(',');
                    int idxSymbol    = Array.IndexOf(headers, "tradingsymbol");
                    int idxName      = Array.IndexOf(headers, "name");
                    int idxStrike    = Array.IndexOf(headers, "strike");
                    int idxExpiry    = Array.IndexOf(headers, "expiry");
                    int idxInstType  = Array.IndexOf(headers, "instrument_type");
                    int idxExchange  = Array.IndexOf(headers, "exchange");
                    int idxLotSize   = Array.IndexOf(headers, "lot_size");
                    int idxFileType  = Array.IndexOf(headers, "file_type");
                    // The last column 'exchange' (e.g. BSE_FO / NSE_FO) differs from the numeric
                    // 'Exchange' column. BSE instruments have an empty file_type but a valid
                    // segment suffix in this last column — we use it to infer file_type.
                    int idxSegment = headers.Length - 1; // last column = exchange segment

                    Console.WriteLine(string.Format(
                        "[DIAG] LoadTokens '{0}' | Columns: name={1} tradingsymbol={2} expiry={3} strike={4} instType={5} fileType={6} exchange={7} segment(last)={8} | TotalCols={9}",
                        selectedIndex, idxName, idxSymbol, idxExpiry, idxStrike, idxInstType, idxFileType, idxExchange, idxSegment, headers.Length));

                    if (idxSymbol == -1 || idxName == -1)
                    {
                        // Fallback indices if headers mismatch standard column names
                        idxSymbol    = 0;
                        idxName      = 3;
                        idxStrike    = 5;
                        idxExpiry    = 6;
                        idxInstType  = 7;
                        idxExchange  = 1;
                        idxLotSize   = 2;
                        idxFileType  = 8;
                        idxSegment   = -1;
                        Console.WriteLine("[DIAG] Header column lookup failed — using hardcoded fallback indices.");
                    }

                    double topRange = double.MaxValue;
                    double bottomRange = 0;
                    if (indexPrice.HasValue && indexPrice.Value > 0)
                    {
                        topRange = indexPrice.Value * 1.30;
                        bottomRange = indexPrice.Value / 1.30;
                    }
                    Console.WriteLine(string.Format("[DIAG] LoadTokens '{0}' | LTP={1} strikeRange=[{2:N0} - {3:N0}] expiry filter='{4}'",
                        selectedIndex, indexPrice.HasValue ? indexPrice.Value.ToString("N2") : "null",
                        bottomRange, topRange == double.MaxValue ? 0 : topRange, expiry ?? "ALL"));

                    int totalLinesScanned = 0;
                    int nameMatchCount   = 0;
                    int isCashSkipped    = 0;
                    int expirySkipped    = 0;
                    int strikeSkipped    = 0;
                    bool firstMatchLogged = false;

                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        totalLinesScanned++;
                        string[] parts = ParseCsvLine(line);
                        if (parts.Length <= Math.Max(idxSymbol, idxName)) continue;

                        string name = parts[idxName].Trim();
                        // 1. Filter by index name
                        if (!string.Equals(name, selectedIndex, StringComparison.OrdinalIgnoreCase)) continue;
                        nameMatchCount++;

                        string symbol = idxSymbol < parts.Length ? parts[idxSymbol].Trim() : "";
                        string fileType = idxFileType < parts.Length ? parts[idxFileType].Trim() : "";
                        string exchange = idxExchange < parts.Length ? parts[idxExchange].Trim() : "";
                        string segCol = (idxSegment >= 0 && idxSegment < parts.Length) ? parts[idxSegment].Trim() : "";

                        // Filter BSE / NSE segment based on selected index or stock
                        bool isSensexOrBankex = string.Equals(selectedIndex, "SENSEX", StringComparison.OrdinalIgnoreCase) ||
                                                string.Equals(selectedIndex, "BANKEX", StringComparison.OrdinalIgnoreCase);
                        bool isBseInstrument = symbol.StartsWith("BSE:", StringComparison.OrdinalIgnoreCase) ||
                                               exchange.IndexOf("BSE", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                               segCol.IndexOf("BSE", StringComparison.OrdinalIgnoreCase) >= 0;

                        if (isSensexOrBankex)
                        {
                            if (!isBseInstrument) continue;
                        }
                        else
                        {
                            if (isBseInstrument) continue;
                        }

                        // BSE F&O instruments (SENSEX, BANKEX options/futures) have an empty
                        // file_type column. Infer it from the last 'exchange' segment column
                        // which contains values like 'BSE_FO' or 'NSE_FO'.
                        string rawFileType = fileType;
                        if (string.IsNullOrEmpty(fileType) && idxSegment >= 0 && idxSegment < parts.Length)
                        {
                            if (segCol.EndsWith("_FO", StringComparison.OrdinalIgnoreCase))
                                fileType = "fno";
                            else if (segCol.EndsWith("_CM", StringComparison.OrdinalIgnoreCase))
                                fileType = "cm";
                        }

                        // Log first matching row in full detail so we can see raw values
                        if (!firstMatchLogged)
                        {
                            firstMatchLogged = true;
                            string rawExpCol = idxExpiry < parts.Length ? parts[idxExpiry].Trim() : "?";
                            Console.WriteLine(string.Format(
                                "[DIAG] FIRST MATCH ROW for '{0}': symbol='{1}' rawFileType='{2}' inferredFileType='{3}' segCol='{4}' exchange='{5}' rawExpiry='{6}' strike='{7}' instType='{8}' totalCols={9}",
                                selectedIndex,
                                idxSymbol < parts.Length ? parts[idxSymbol].Trim() : "?",
                                rawFileType, fileType, segCol, exchange, rawExpCol,
                                idxStrike < parts.Length ? parts[idxStrike].Trim() : "?",
                                idxInstType < parts.Length ? parts[idxInstType].Trim() : "?",
                                parts.Length));
                        }

                        // Filter underlying cash vs derivatives
                        bool isCash = string.Equals(fileType, "cm", StringComparison.OrdinalIgnoreCase) || exchange.Contains("CM");
                        
                        // Parse values
                        double strike = 0;
                        if (idxStrike < parts.Length)
                        {
                            double.TryParse(parts[idxStrike], NumberStyles.Any, CultureInfo.InvariantCulture, out strike);
                        }

                        string tokExpiry = idxExpiry < parts.Length ? parts[idxExpiry].Trim() : "";
                        string rawTokExpiry = tokExpiry;

                        // BSE instruments store expiry as Unix epoch (e.g. 1771495200).
                        // Normalise to yyyy-MM-dd so all downstream date comparisons work
                        // identically for both NSE (date string) and BSE (Unix timestamp).
                        if (!string.IsNullOrEmpty(tokExpiry))
                        {
                            long unixTs;
                            if (long.TryParse(tokExpiry, out unixTs) && unixTs > 1000000000L)
                            {
                                var dt = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                                             .AddSeconds(unixTs)
                                             .ToLocalTime();
                                tokExpiry = dt.ToString("yyyy-MM-dd");
                                // Log the conversion once per unique raw value
                                if (nameMatchCount <= 3)
                                    Console.WriteLine(string.Format("[DIAG] Expiry unix->date: '{0}' => '{1}'", rawTokExpiry, tokExpiry));
                            }
                        }

                        if (isCash)
                        {
                            isCashSkipped++;
                            continue; // skip cash rows
                        }

                        // Apply filters if options
                        {
                            // Filter by expiry if specified
                            if (expiry != null && !string.Equals(tokExpiry, expiry, StringComparison.OrdinalIgnoreCase))
                            {
                                expirySkipped++;
                                continue;
                            }

                            // Filter by strike range if specified
                            if (strike > 0 && (strike < bottomRange || strike > topRange))
                            {
                                strikeSkipped++;
                                continue;
                            }
                        }

                        // symbol is already populated above
                        string instType = idxInstType < parts.Length ? parts[idxInstType].Trim() : "";
                        int lotSize = 1;
                        if (idxLotSize < parts.Length)
                        {
                            int.TryParse(parts[idxLotSize], out lotSize);
                        }

                        if (!string.IsNullOrEmpty(symbol) && symbol.Contains("|") &&
                            !string.IsNullOrEmpty(tokExpiry) && strike > 0 &&
                            (string.Equals(instType, "CE", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(instType, "PE", StringComparison.OrdinalIgnoreCase)))
                        {
                            string optKey = string.Format("{0}|{1}|{2}|{3}",
                                name.ToUpperInvariant(),
                                tokExpiry,
                                strike.ToString("0.##", CultureInfo.InvariantCulture),
                                instType.ToUpperInvariant());
                            lock (_neoMapLock)
                            {
                                _optionKeyToNeoMap[optKey] = symbol;
                            }
                        }

                        tokens.Add(new InstrumentToken
                        {
                            TradingSymbol = symbol,
                            Name = name,
                            Strike = strike,
                            Expiry = tokExpiry,
                            InstrumentType = instType,
                            Exchange = exchange,
                            LotSize = lotSize,
                            FileType = fileType
                        });
                    }

                    string displayExpiry = expiry != null ? expiry : "ALL";
                    Console.WriteLine(string.Format(
                        "[DIAG] LoadTokens RESULT for '{0}' (expiry={1}): linesScanned={2} nameMatches={3} cashSkipped={4} expirySkipped={5} strikeSkipped={6} tokensAdded={7}",
                        selectedIndex, displayExpiry, totalLinesScanned, nameMatchCount, isCashSkipped, expirySkipped, strikeSkipped, tokens.Count));
                    if (tokens.Count > 0)
                    {
                        int showN = Math.Min(3, tokens.Count);
                        for (int i = 0; i < showN; i++)
                            Console.WriteLine(string.Format("[DIAG]   token[{0}]: symbol='{1}' strike={2} expiry='{3}' instType='{4}' fileType='{5}'",
                                i, tokens[i].TradingSymbol, tokens[i].Strike, tokens[i].Expiry, tokens[i].InstrumentType, tokens[i].FileType));
                    }
                } // end using
            }
            catch (Exception ex)
            {
                Console.WriteLine(string.Format("[ERROR] Failed to load instrument tokens: {0}", ex.Message));
            }

            return tokens;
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

        public static string NormalizeFyersResolution(string resolution)
        {
            if (string.IsNullOrWhiteSpace(resolution)) return "15";
            string r = resolution.Trim().ToUpper();
            if (r == "D" || r == "1D") return "D";
            if (r == "W" || r == "1W") return "W";
            if (r == "M" || r == "1M") return "M";

            // If it ends with 'm' (e.g. "15m", "1m", "5m"), strip 'm'
            if (r.EndsWith("M") && r.Length > 1 && char.IsDigit(r[0]))
            {
                r = r.Substring(0, r.Length - 1);
            }

            // If it ends with 'h' (e.g. "1h", "2h", "4h"), convert to minutes
            if (r.EndsWith("H"))
            {
                int hours;
                if (int.TryParse(r.Substring(0, r.Length - 1), out hours) && hours > 0)
                {
                    return (hours * 60).ToString();
                }
            }

            int mins;
            if (int.TryParse(r, out mins) && mins > 0)
            {
                return mins.ToString();
            }

            return "15";
        }

        private static string MapToKotakInterval(string resolution, out bool aggregateDaily)
        {
            aggregateDaily = false;
            string norm = NormalizeFyersResolution(resolution);
            switch (norm)
            {
                case "1": return "1min";
                case "3": return "3min";
                case "5": return "5min";
                case "15": return "15min";
                case "30": return "30min";
                case "60": return "60min";
                case "D":
                case "W":
                case "M":
                    aggregateDaily = true;
                    return "60min";
                default:
                    return "15min";
            }
        }

        public static bool IsIndexSymbol(string symbol)
        {
            if (string.IsNullOrWhiteSpace(symbol)) return false;
            string u = symbol.Trim().ToUpperInvariant();
            if (u == "NSE:INDIAVIX-INDEX") return false;
            return u.EndsWith("-INDEX") || u == "NSE_CM|NIFTY 50" || u == "NSE_CM|NIFTY BANK" ||
                   u == "NSE_CM|NIFTY FIN SERVICE" || u == "NSE_CM|NIFTY MID SELECT" ||
                   u == "BSE_CM|SENSEX" || u == "BSE_CM|BANKEX";
        }

        public string GetNearestIndexFutureSymbol(string indexName)
        {
            if (string.IsNullOrWhiteSpace(indexName)) return null;
            string u = ExtractUnderlyingNameFromSymbol(indexName);
            var tokens = LoadInstrumentTokens(u, null, null);
            string todayStr = DateTime.Today.ToString("yyyy-MM-dd");

            var fut = tokens
                .Where(t => (string.Equals(t.InstrumentType, "FUTIDX", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(t.InstrumentType, "IF", StringComparison.OrdinalIgnoreCase)) &&
                            !string.IsNullOrEmpty(t.Expiry) &&
                            string.Compare(t.Expiry, todayStr, StringComparison.Ordinal) >= 0)
                .OrderBy(t => t.Expiry)
                .FirstOrDefault();

            return !string.IsNullOrEmpty(fut.TradingSymbol) ? fut.TradingSymbol : null;
        }

        private static int GetKotakMaxDaysPerRequest(string kotakInterval)
        {
            switch (kotakInterval)
            {
                case "1min":
                case "3min":
                    return 14;
                case "5min":
                    return 25;
                default:
                    return 55;
            }
        }

        public async Task<List<Candle>> GetHistoryAsync(string symbol, string resolution, DateTime fromDate, DateTime toDate, bool throwOnError = false)
        {
            var allCandles = new List<Candle>();
            if (string.IsNullOrEmpty(KotakConsumerKey))
            {
                LoadKotakSettings();
            }

            string neoSymbol = ResolveToNeoSymbol(symbol);
            if (string.Equals(neoSymbol, "nse_cm|India VIX", StringComparison.OrdinalIgnoreCase))
            {
                neoSymbol = "nse_cm|INDIA VIX";
            }
            if (string.IsNullOrEmpty(neoSymbol) || !neoSymbol.Contains("|"))
            {
                Console.WriteLine(string.Format("[WARNING] GetHistoryAsync: Could not resolve '{0}' to a valid Kotak neosymbol.", symbol));
                return allCandles;
            }

            bool aggregateDaily;
            string kotakInterval = MapToKotakInterval(resolution, out aggregateDaily);
            int maxChunkDays = GetKotakMaxDaysPerRequest(kotakInterval);

            DateTime chunkStart = fromDate.Date;
            DateTime finalEnd = toDate.Date < chunkStart ? chunkStart : toDate.Date;

            while (chunkStart <= finalEnd)
            {
                DateTime chunkEnd = chunkStart.AddDays(maxChunkDays - 1);
                if (chunkEnd > finalEnd) chunkEnd = finalEnd;

                var chunkCandles = await GetHistoryChunkAsync(symbol, neoSymbol, kotakInterval, chunkStart, chunkEnd, throwOnError);
                if (chunkCandles != null && chunkCandles.Count > 0)
                {
                    allCandles.AddRange(chunkCandles);
                }

                chunkStart = chunkEnd.AddDays(1);
            }

            if (allCandles.Count > 0)
            {
                allCandles = allCandles
                    .GroupBy(c => c.Timestamp)
                    .Select(g => g.First())
                    .OrderBy(c => c.Timestamp)
                    .ToList();

                if (aggregateDaily)
                {
                    allCandles = allCandles
                        .GroupBy(x => x.Date.Date)
                        .OrderBy(g => g.Key)
                        .Select(g =>
                        {
                            var first = g.OrderBy(x => x.Date).First();
                            var last = g.OrderBy(x => x.Date).Last();
                            var dayIst = g.Key.AddHours(9).AddMinutes(15);
                            long dayEpoch = new DateTimeOffset(dayIst, TimeSpan.FromHours(5.5)).ToUnixTimeSeconds() + 19800;
                            return new Candle
                            {
                                Timestamp = dayEpoch,
                                Date = dayIst,
                                Open = first.Open,
                                High = g.Max(x => x.High),
                                Low = g.Min(x => x.Low),
                                Close = last.Close,
                                Volume = g.Sum(x => x.Volume),
                                OpenInterest = 0
                            };
                        })
                        .ToList();
                }

                // Populate index spot candles with nearest-expiry index futures volume
                if (IsIndexSymbol(symbol) && allCandles.All(c => c.Volume == 0))
                {
                    try
                    {
                        string futSymbol = GetNearestIndexFutureSymbol(symbol);
                        if (!string.IsNullOrEmpty(futSymbol))
                        {
                            var futCandles = await GetHistoryAsync(futSymbol, resolution, fromDate, toDate, false);
                            if (futCandles != null && futCandles.Count > 0)
                            {
                                var volMap = new Dictionary<long, int>();
                                foreach (var fc in futCandles)
                                {
                                    volMap[fc.Timestamp] = fc.Volume;
                                }
                                foreach (var sc in allCandles)
                                {
                                    int v;
                                    if (volMap.TryGetValue(sc.Timestamp, out v))
                                    {
                                        sc.Volume = v;
                                    }
                                }
                                Console.WriteLine(string.Format("[DIAG] Merged futures volume from '{0}' onto {1} index candles.", futSymbol, allCandles.Count));
                            }
                        }
                    }
                    catch (Exception fEx)
                    {
                        Console.WriteLine("[WARNING] Failed to merge index futures volume: " + fEx.Message);
                    }
                }
            }

            return allCandles;
        }

        private async Task<List<Candle>> GetHistoryChunkAsync(string symbol, string neoSymbol, string kotakInterval, DateTime fromDate, DateTime toDate, bool throwOnError)
        {
            var candles = new List<Candle>();
            string rangeFromStr = fromDate.ToString("yyyy-MM-dd");
            string rangeToStr = toDate.ToString("yyyy-MM-dd");
            string url = string.Format(
                "{0}market-data/1.0/historical/details?neosymbol={1}&fromdate={2}&todate={3}&interval={4}",
                KotakBaseUrl,
                Uri.EscapeDataString(neoSymbol),
                rangeFromStr,
                rangeToStr,
                kotakInterval);

            int maxRetries = 4;
            int delayMs = 1000;
            Random rand = new Random();
            bool isRateLimit = false;
            string lastErrorMessage = null;

            for (int attempt = 1; attempt <= maxRetries; attempt++)
            {
                Console.WriteLine(string.Format("[DIAG] GetHistoryAsync (Kotak): Requesting '{0}' ({1}, {2}) attempt {3}/{4} from {5} to {6}", symbol, neoSymbol, kotakInterval, attempt, maxRetries, rangeFromStr, rangeToStr));

                bool shouldRetry = false;
                int backoff = 0;

                try
                {
                    await PaceHistoryRequestAsync();
                    var request = new HttpRequestMessage(HttpMethod.Get, url);
                    AddKotakHeaders(request);

                    var tracked = await SendTrackedAsync(request, "/market-data/1.0/historical/details", neoSymbol, url);
                    var response = tracked.Item1;
                    string jsonStr = tracked.Item2;

                    if ((int)response.StatusCode == 429)
                    {
                        lastErrorMessage = "HTTP 429: " + jsonStr;
                        isRateLimit = true;
                        backoff = delayMs * (int)Math.Pow(2, attempt - 1) + rand.Next(150, 450);
                        shouldRetry = true;
                    }
                    else
                    {
                        JObject jsonObj = null;
                        try
                        {
                            using (var sr = new StringReader(jsonStr))
                            using (var jtr = new JsonTextReader(sr) { DateParseHandling = DateParseHandling.None })
                            {
                                jsonObj = JObject.Load(jtr);
                            }
                        }
                        catch { }

                        string statusStr = jsonObj != null && jsonObj["status"] != null ? jsonObj["status"].ToString() : "";
                        string faultMsg = "";
                        if (jsonObj != null)
                        {
                            if (jsonObj["fault"] != null && jsonObj["fault"]["message"] != null)
                                faultMsg = jsonObj["fault"]["message"].ToString();
                            else if (jsonObj["emsg"] != null)
                                faultMsg = jsonObj["emsg"].ToString();
                            else if (jsonObj["message"] != null)
                                faultMsg = jsonObj["message"].ToString();
                        }

                        if (!string.IsNullOrEmpty(faultMsg) &&
                            (faultMsg.IndexOf("no data", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             faultMsg.IndexOf("data not available", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             faultMsg.IndexOf("market has not yet opened", StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            Console.WriteLine(string.Format("[INFO] GetHistoryAsync (Kotak): No trade data for '{0}' from {1} to {2}", neoSymbol, rangeFromStr, rangeToStr));
                            return candles;
                        }

                        if (response.IsSuccessStatusCode && string.Equals(statusStr, "success", StringComparison.OrdinalIgnoreCase))
                        {
                            var dataTok = jsonObj["data"];
                            var candlesArray = dataTok != null ? dataTok["candles"] as JArray : null;
                            if (candlesArray != null)
                            {
                                foreach (JArray c in candlesArray)
                                {
                                    if (c.Count >= 6)
                                    {
                                        DateTimeOffset dto;
                                        if (!DateTimeOffset.TryParse(c[0].ToString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out dto))
                                            continue;

                                        var istOffset = TimeSpan.FromHours(5.5);
                                        var istDto = dto.ToOffset(istOffset);
                                        DateTime istTime = DateTime.SpecifyKind(istDto.DateTime, DateTimeKind.Unspecified);
                                        long utcEpoch = dto.ToUnixTimeSeconds();

                                        candles.Add(new Candle
                                        {
                                            Timestamp = utcEpoch + 19800, // Sync IST epoch for TradingView charts
                                            Date = istTime,
                                            Open = (double)c[1],
                                            High = (double)c[2],
                                            Low = (double)c[3],
                                            Close = (double)c[4],
                                            Volume = (int)Math.Round((double)c[5]),
                                            OpenInterest = 0
                                        });
                                    }
                                }

                                Console.WriteLine(string.Format("[DIAG] GetHistoryAsync (Kotak): Loaded {0} candles for '{1}' ({2}..{3})", candles.Count, neoSymbol, rangeFromStr, rangeToStr));
                            }
                            return candles;
                        }
                        else
                        {
                            lastErrorMessage = !string.IsNullOrEmpty(faultMsg) ? faultMsg : jsonStr;
                            Console.WriteLine(string.Format("[WARNING] Kotak History error ({0}) HTTP {1}: {2}", neoSymbol, (int)response.StatusCode, lastErrorMessage));
                            if (throwOnError)
                                throw new Exception("Kotak API error: " + lastErrorMessage);
                            return candles;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine(string.Format("[ERROR] GetHistory failed for symbol '{0}' on URL '{1}' (attempt {2}): {3}", symbol, url, attempt, ex.ToString()));
                    lastErrorMessage = ex.Message;
                    if (attempt < maxRetries)
                    {
                        backoff = delayMs * attempt + rand.Next(100, 500);
                        shouldRetry = true;
                    }
                    else if (throwOnError)
                    {
                        throw;
                    }
                }

                if (shouldRetry)
                {
                    await Task.Delay(backoff);
                }
                else
                {
                    break;
                }
            }

            if (throwOnError)
            {
                if (isRateLimit)
                {
                    throw new Exception("Kotak API rate limit reached: " + lastErrorMessage);
                }
                if (lastErrorMessage != null)
                {
                    throw new Exception("Kotak API history request failed: " + lastErrorMessage);
                }
            }

            return candles;
        }

        public class KotakRawQuote
        {
            public double LastPrice { get; set; }
            public double NetChange { get; set; }
            public double NetChangePercent { get; set; }
            public double PreviousClose { get; set; }
            public long OpenInterest { get; set; }
            public long Volume { get; set; }
        }

        public async Task<Dictionary<string, KotakRawQuote>> GetBatchKotakQuotesAsync(IEnumerable<string> symbols)
        {
            var results = new Dictionary<string, KotakRawQuote>(StringComparer.OrdinalIgnoreCase);
            if (symbols == null) return results;
            if (string.IsNullOrEmpty(KotakConsumerKey)) LoadKotakSettings();

            // Map each input symbol -> neosymbol, and keep reverse map neosymbol -> list of original symbols
            var neoToOriginals = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var uniqueNeoList = new List<string>();

            foreach (var orig in symbols)
            {
                if (string.IsNullOrWhiteSpace(orig)) continue;
                string neo = ResolveToNeoSymbol(orig);
                if (string.IsNullOrEmpty(neo) || !neo.Contains("|")) continue;

                List<string> list;
                if (!neoToOriginals.TryGetValue(neo, out list))
                {
                    list = new List<string>();
                    neoToOriginals[neo] = list;
                    uniqueNeoList.Add(neo);
                }
                if (!list.Contains(orig)) list.Add(orig);
            }

            if (uniqueNeoList.Count == 0) return results;

            const int chunkSize = 40;
            for (int i = 0; i < uniqueNeoList.Count; i += chunkSize)
            {
                var chunk = uniqueNeoList.Skip(i).Take(chunkSize).ToList();
                string queryStr = string.Join(",", chunk);
                string url = string.Format("{0}script-details/1.0/quotes/neosymbol/{1}/all", KotakBaseUrl, Uri.EscapeDataString(queryStr));

                int maxRetries = 3;
                for (int attempt = 1; attempt <= maxRetries; attempt++)
                {
                    bool shouldRetry = false;
                    int backoff = 0;
                    try
                    {
                        var request = new HttpRequestMessage(HttpMethod.Get, url);
                        AddKotakHeaders(request);

                        var tracked = await SendTrackedAsync(request, "/quotes/neosymbol/all", chunk.Count + " symbols", url);
                        var response = tracked.Item1;
                        string jsonStr = tracked.Item2;

                        if (response.IsSuccessStatusCode)
                        {
                            JArray dataList = null;
                            var trimmed = (jsonStr ?? "").TrimStart();
                            if (trimmed.StartsWith("["))
                            {
                                dataList = JArray.Parse(jsonStr);
                            }
                            else if (trimmed.StartsWith("{"))
                            {
                                var obj = JObject.Parse(jsonStr);
                                dataList = (obj["data"] as JArray) ?? (obj["result"] as JArray);
                            }

                            if (dataList != null)
                            {
                                foreach (JObject q in dataList)
                                {
                                    string exch = (q["exchange"] ?? "").ToString().Trim();
                                    string tok = (q["exchange_token"] ?? q["instrumentToken"] ?? q["token"] ?? q["tok"] ?? "").ToString().Trim();
                                    string neoKey = (!string.IsNullOrEmpty(exch) && !string.IsNullOrEmpty(tok)) ? (exch + "|" + tok) : "";

                                    var ohlc = q["ohlc"] as JObject;
                                    double ltp = SafeJTokenDouble(q["ltp"] ?? q["lastPrice"] ?? q["lp"] ?? q["close"] ?? (ohlc != null ? ohlc["close"] : null));
                                    double chg = SafeJTokenDouble(q["change"] ?? q["netChange"] ?? q["chg"]);
                                    double pctChg = SafeJTokenDouble(q["per_change"] ?? q["percentChange"] ?? q["pctChange"]);
                                    double prev = ohlc != null ? SafeJTokenDouble(ohlc["close"]) : 0;
                                    if (prev <= 0 && ltp > 0) prev = ltp - chg;

                                    long oi = (long)Math.Round(SafeJTokenDouble(q["open_int"] ?? q["openInterest"] ?? q["oi"]));
                                    long vol = (long)Math.Round(SafeJTokenDouble(q["last_volume"] ?? q["volume"] ?? q["vol"] ?? q["v"]));

                                    var rawQ = new KotakRawQuote
                                    {
                                        LastPrice = ltp,
                                        NetChange = chg,
                                        NetChangePercent = pctChg,
                                        PreviousClose = prev,
                                        OpenInterest = oi,
                                        Volume = vol
                                    };

                                    if (!string.IsNullOrEmpty(neoKey))
                                    {
                                        results[neoKey] = rawQ;
                                        List<string> origs;
                                        if (neoToOriginals.TryGetValue(neoKey, out origs))
                                        {
                                            foreach (var o in origs) results[o] = rawQ;
                                        }
                                    }
                                }
                            }
                            break;
                        }
                        else if ((int)response.StatusCode == 429 && attempt < maxRetries)
                        {
                            shouldRetry = true;
                            backoff = 600 * attempt;
                        }
                        else
                        {
                            Console.WriteLine("[ERROR] Kotak Quotes HTTP " + (int)response.StatusCode + ": " + jsonStr);
                            break;
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine(string.Format("[ERROR] GetBatchKotakQuotesAsync failed (attempt {0}): {1}", attempt, ex.Message));
                        if (attempt < maxRetries)
                        {
                            shouldRetry = true;
                            backoff = 500 * attempt;
                        }
                    }

                    if (shouldRetry && backoff > 0)
                    {
                        await Task.Delay(backoff);
                    }
                }
            }

            return results;
        }

        private static double SafeJTokenDouble(JToken tok)
        {
            if (tok == null || tok.Type == JTokenType.Null) return 0;
            double v;
            if (double.TryParse(tok.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out v)) return v;
            return 0;
        }

        public async Task<Dictionary<string, QuoteData>> GetQuotesAsync(IEnumerable<string> symbols)
        {
            var quotes = new Dictionary<string, QuoteData>(StringComparer.OrdinalIgnoreCase);
            var raw = await GetBatchKotakQuotesAsync(symbols);
            foreach (var kv in raw)
            {
                quotes[kv.Key] = new QuoteData
                {
                    LastPrice = kv.Value.LastPrice,
                    NetChange = kv.Value.NetChange,
                    NetChangePercent = kv.Value.NetChangePercent,
                    PreviousClose = kv.Value.PreviousClose
                };
            }
            return quotes;
        }

        public async Task<double> GetMultiOrderMarginAsync(List<object> orders)
        {
            if (orders == null || orders.Count == 0) return 0;

            var parsedLegs = new List<Tuple<string, int, int, double>>();
            var missingPriceSymbols = new List<string>();

            foreach (var o in orders)
            {
                if (o == null) continue;
                var jo = JObject.FromObject(o);
                string sym = (jo["symbol"] ?? "").ToString();
                int qty = jo["qty"] != null ? (int)jo["qty"] : 65;
                int side = jo["side"] != null ? (int)jo["side"] : 1;
                double limitPrice = jo["limitPrice"] != null ? (double)jo["limitPrice"] : 0;

                if (limitPrice <= 0 && !string.IsNullOrEmpty(sym))
                {
                    missingPriceSymbols.Add(sym);
                }
                parsedLegs.Add(Tuple.Create(sym, qty, side, limitPrice));
            }

            Dictionary<string, QuoteData> liveQuotes = null;
            if (missingPriceSymbols.Count > 0)
            {
                try
                {
                    liveQuotes = await GetQuotesAsync(missingPriceSymbols.Distinct());
                }
                catch { }
            }

            double buyPrem = 0;
            double sellPrem = 0;
            double sellMargin = 0;
            int sellCount = 0;
            int buyCount = 0;
            double maxLots = 1;

            foreach (var leg in parsedLegs)
            {
                string sym = leg.Item1;
                int qty = leg.Item2 > 0 ? leg.Item2 : 65;
                int side = leg.Item3;
                double price = leg.Item4;

                if (price <= 0 && liveQuotes != null)
                {
                    QuoteData q;
                    if (liveQuotes.TryGetValue(sym, out q) && q.LastPrice > 0)
                    {
                        price = q.LastPrice;
                    }
                }

                string neo = ResolveToNeoSymbol(sym);
                bool isBse = (neo != null && neo.StartsWith("bse_", StringComparison.OrdinalIgnoreCase)) ||
                             (sym != null && (sym.IndexOf("SENSEX", StringComparison.OrdinalIgnoreCase) >= 0 || sym.IndexOf("BANKEX", StringComparison.OrdinalIgnoreCase) >= 0));
                double lotDiv = isBse ? 20.0 : 65.0;
                double nakedBase = isBse ? 150000.0 : 125000.0;
                double lots = Math.Max(1.0, qty / lotDiv);
                if (lots > maxLots) maxLots = lots;

                if (side >= 0)
                {
                    buyCount++;
                    buyPrem += price * qty;
                }
                else
                {
                    sellCount++;
                    sellPrem += price * qty;
                    sellMargin += nakedBase * lots;
                }
            }

            double totalMargin;
            if (sellCount == 0)
            {
                totalMargin = buyPrem;
            }
            else if (buyCount == 0)
            {
                totalMargin = sellMargin;
            }
            else
            {
                if (buyPrem > sellPrem)
                {
                    totalMargin = buyPrem;
                }
                else
                {
                    if (sellCount <= buyCount)
                    {
                        totalMargin = (sellCount == 1 ? 28000.0 : 35000.0) * maxLots;
                    }
                    else
                    {
                        int excessShorts = sellCount - buyCount;
                        double perShortMrgn = sellCount > 0 ? (sellMargin / sellCount) : (125000.0 * maxLots);
                        totalMargin = (28000.0 * maxLots) + (perShortMrgn * excessShorts);
                    }
                }
            }

            return Math.Round(totalMargin, 2);
        }

        /// <summary>
        /// Generates the SHA256 hex string hash of appId + ":" + appSecret.
        /// </summary>
        public static string GenerateAppIdHash(string appId, string appSecret)
        {
            string raw = appId + ":" + appSecret;
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] bytes = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(raw));
                var sb = new System.Text.StringBuilder();
                foreach (byte b in bytes)
                {
                    sb.Append(b.ToString("x2"));
                }
                return sb.ToString();
            }
        }

        /// <summary>
        /// Exchanges authorization code for access token via Fyers API v3.
        /// </summary>
        public Task<string> ExchangeAuthCodeForTokenAsync(string authCode, string appId, string appSecret)
        {
            LoadKotakSettings();
            return Task.FromResult(KotakConsumerKey);
        }

        private static string ParseKotakExpiry(string refKey, string trdSymbol, string rawEpoch)
        {
            if (!string.IsNullOrEmpty(refKey))
            {
                var m = System.Text.RegularExpressions.Regex.Match(refKey, @"(\d{2}[A-Z]{3}\d{2})");
                if (m.Success)
                {
                    DateTime dt;
                    if (DateTime.TryParseExact(m.Groups[1].Value, "ddMMMyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                    {
                        return dt.ToString("yyyy-MM-dd");
                    }
                }
            }

            if (!string.IsNullOrEmpty(rawEpoch))
            {
                long unixTs;
                if (long.TryParse(rawEpoch.Trim(), out unixTs) && unixTs > 1000000000L)
                {
                    var dt = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                                 .AddSeconds(unixTs)
                                 .AddHours(5.5);
                    return dt.ToString("yyyy-MM-dd");
                }
            }

            return "";
        }

        /// <summary>
        /// Downloads daily Kotak Neo masterscrip CSVs (nse_fo, bse_fo, nse_cm) and builds the local instrument CSV.
        /// </summary>
        public async Task DownloadAndCombineInstrumentsAsync(Action<string> statusCallback)
        {
            if (string.IsNullOrEmpty(KotakConsumerKey)) LoadKotakSettings();
            string finalPath = GetInstrumentTokensFilePath();
            string tempPath = finalPath + ".tmp";

            var discoveredUrls = new List<string>();
            try
            {
                statusCallback("Discovering Kotak Neo masterscrip URLs...");
                string apiUrl = KotakBaseUrl + "script-details/1.0/masterscrip/file-paths";
                var req = new HttpRequestMessage(HttpMethod.Get, apiUrl);
                AddKotakHeaders(req);
                var resp = await _httpClient.SendAsync(req);
                if (resp.IsSuccessStatusCode)
                {
                    string json = await resp.Content.ReadAsStringAsync();
                    var jo = JObject.Parse(json);
                    var arr = jo["data"] != null ? jo["data"]["filesPaths"] as JArray : null;
                    if (arr != null)
                    {
                        foreach (var item in arr)
                        {
                            discoveredUrls.Add(item.ToString());
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[WARNING] Kotak masterscrip discovery failed, using CDN fallback: " + ex.Message);
            }

            string today = DateTime.Now.ToString("yyyy-MM-dd");
            string yesterday = DateTime.Now.AddDays(-1).ToString("yyyy-MM-dd");

            Func<string, string, List<string>> getCandidates = (segKey, v1Suffix) =>
            {
                var list = new List<string>();
                foreach (var u in discoveredUrls)
                {
                    if (u.IndexOf(segKey, StringComparison.OrdinalIgnoreCase) >= 0)
                        list.Add(u);
                }
                list.Add(string.Format("https://lapi.kotaksecurities.com/wso2-scripmaster/v1/prod/{0}/{1}.csv", today, string.IsNullOrEmpty(v1Suffix) ? "transformed/" + segKey : v1Suffix));
                list.Add(string.Format("https://lapi.kotaksecurities.com/wso2-scripmaster/v1/prod/{0}/{1}.csv", yesterday, string.IsNullOrEmpty(v1Suffix) ? "transformed/" + segKey : v1Suffix));
                return list;
            };

            var segments = new[]
            {
                new { Name = "NSE_FO", SegKey = "nse_fo", V1 = "", Exchange = "NSE_FO", FileType = "fno", IsCash = false },
                new { Name = "BSE_FO", SegKey = "bse_fo", V1 = "", Exchange = "BSE_FO", FileType = "", IsCash = false },
                new { Name = "NSE_CM", SegKey = "nse_cm", V1 = "transformed-v1/nse_cm-v1", Exchange = "NSE_CM", FileType = "cm", IsCash = true }
            };

            string headersLine = "tradingsymbol,name,strike,expiry,instrument_type,exchange,lot_size,file_type,kotak_trd_symbol";

            try
            {
                using (var writer = new StreamWriter(tempPath, false, System.Text.Encoding.UTF8))
                {
                    await writer.WriteLineAsync(headersLine);

                    foreach (var seg in segments)
                    {
                        statusCallback(string.Format("Downloading Kotak {0} scrip master...", seg.Name));
                        var urls = getCandidates(seg.SegKey, seg.V1);
                        bool downloaded = false;

                        foreach (var url in urls)
                        {
                            try
                            {
                                using (var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
                                {
                                    if (!response.IsSuccessStatusCode) continue;

                                    using (var stream = await response.Content.ReadAsStreamAsync())
                                    using (var reader = new StreamReader(stream))
                                    {
                                        string hdrLine = await reader.ReadLineAsync();
                                        if (string.IsNullOrEmpty(hdrLine)) continue;

                                        string[] hdrs = ParseCsvLine(hdrLine).Select(h => h.Trim()).ToArray();
                                        int iSym = Array.IndexOf(hdrs, "pSymbol");
                                        int iSeg = Array.IndexOf(hdrs, "pExchSeg");
                                        int iInst = Array.IndexOf(hdrs, "pInstType");
                                        int iName = Array.IndexOf(hdrs, "pSymbolName");
                                        int iTrd = Array.IndexOf(hdrs, "pTrdSymbol");
                                        int iOpt = Array.IndexOf(hdrs, "pOptionType");
                                        int iRef = Array.IndexOf(hdrs, "pScripRefKey");
                                        int iGroup = Array.IndexOf(hdrs, "pGroup");
                                        int iLot = Array.IndexOf(hdrs, "lLotSize");
                                        if (iLot < 0) iLot = Array.IndexOf(hdrs, "iLotSize");
                                        int iStrike = Array.IndexOf(hdrs, "dStrikePrice;");
                                        if (iStrike < 0) iStrike = Array.IndexOf(hdrs, "dStrikePrice");
                                        int iExpEpoch = Array.IndexOf(hdrs, "lExpiryDate");

                                        if (iSym < 0 || iName < 0) continue;

                                        string line;
                                        int rowCount = 0;
                                        while ((line = await reader.ReadLineAsync()) != null)
                                        {
                                            if (string.IsNullOrWhiteSpace(line)) continue;
                                            string[] parts = ParseCsvLine(line);
                                            if (parts.Length <= Math.Max(iSym, iName)) continue;

                                            string pSym = parts[iSym].Trim();
                                            string pName = parts[iName].Trim();
                                            string pSeg = (iSeg >= 0 && iSeg < parts.Length) ? parts[iSeg].Trim() : seg.SegKey;
                                            string pInst = (iInst >= 0 && iInst < parts.Length) ? parts[iInst].Trim() : "";
                                            string pTrd = (iTrd >= 0 && iTrd < parts.Length) ? parts[iTrd].Trim() : "";
                                            string pOpt = (iOpt >= 0 && iOpt < parts.Length) ? parts[iOpt].Trim().ToUpperInvariant() : "";
                                            string pRef = (iRef >= 0 && iRef < parts.Length) ? parts[iRef].Trim() : "";
                                            string pGrp = (iGroup >= 0 && iGroup < parts.Length) ? parts[iGroup].Trim() : "";

                                            if (string.IsNullOrEmpty(pSym) || string.IsNullOrEmpty(pName)) continue;

                                            if (seg.IsCash)
                                            {
                                                if (!string.Equals(pGrp, "EQ", StringComparison.OrdinalIgnoreCase)) continue;
                                                string neoSym = (string.IsNullOrEmpty(pSeg) ? "nse_cm" : pSeg) + "|" + pSym;
                                                string csvRow = string.Join(",", new[]
                                                {
                                                    EscapeCsvValue(neoSym),
                                                    EscapeCsvValue(pName),
                                                    "0",
                                                    "",
                                                    "EQ",
                                                    EscapeCsvValue(seg.Exchange),
                                                    "1",
                                                    "cm",
                                                    EscapeCsvValue(pTrd)
                                                });
                                                await writer.WriteLineAsync(csvRow);
                                                rowCount++;
                                                continue;
                                            }

                                            // F&O filtering
                                            if (seg.Exchange == "BSE_FO")
                                            {
                                                if (!string.Equals(pName, "SENSEX", StringComparison.OrdinalIgnoreCase) &&
                                                    !string.Equals(pName, "BANKEX", StringComparison.OrdinalIgnoreCase))
                                                    continue;
                                            }

                                            bool isOptionOrFut = pInst == "OPTIDX" || pInst == "OPTSTK" || pInst == "IO" || pInst == "FUTIDX" || pInst == "FUTSTK" || pInst == "IF";
                                            if (!isOptionOrFut) continue;

                                            double strike = 0;
                                            if (iStrike >= 0 && iStrike < parts.Length)
                                            {
                                                double.TryParse(parts[iStrike].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out strike);
                                                if (strike >= 10000) strike = Math.Round(strike / 100.0, 2);
                                            }

                                            string expEpoch = (iExpEpoch >= 0 && iExpEpoch < parts.Length) ? parts[iExpEpoch].Trim() : "";
                                            string expiry = ParseKotakExpiry(pRef, pTrd, expEpoch);
                                            if (string.IsNullOrEmpty(expiry)) continue;

                                            int lotSize = 1;
                                            if (iLot >= 0 && iLot < parts.Length)
                                            {
                                                int.TryParse(parts[iLot].Trim(), out lotSize);
                                                if (lotSize <= 0) lotSize = 1;
                                            }

                                            string instType = (pOpt == "CE" || pOpt == "PE") ? pOpt : pInst;
                                            string neoTradingSym = (string.IsNullOrEmpty(pSeg) ? seg.SegKey : pSeg) + "|" + pSym;

                                            string fnoRow = string.Join(",", new[]
                                            {
                                                EscapeCsvValue(neoTradingSym),
                                                EscapeCsvValue(pName),
                                                strike.ToString(CultureInfo.InvariantCulture),
                                                EscapeCsvValue(expiry),
                                                EscapeCsvValue(instType),
                                                EscapeCsvValue(seg.Exchange),
                                                lotSize.ToString(CultureInfo.InvariantCulture),
                                                EscapeCsvValue(seg.FileType),
                                                EscapeCsvValue(pTrd)
                                            });
                                            await writer.WriteLineAsync(fnoRow);
                                            rowCount++;
                                        }
                                        Console.WriteLine(string.Format("[INFO] Processed {0} rows for Kotak {1}", rowCount, seg.Name));
                                        downloaded = true;
                                        break;
                                    }
                                }
                            }
                            catch (Exception urlEx)
                            {
                                Console.WriteLine(string.Format("[DEBUG] Kotak scrip URL {0} failed: {1}", url, urlEx.Message));
                            }
                        }

                        if (!downloaded)
                        {
                            Console.WriteLine(string.Format("[WARNING] Could not download Kotak {0} scrip master.", seg.Name));
                        }
                    }
                }

                if (File.Exists(finalPath))
                {
                    File.Delete(finalPath);
                }
                File.Move(tempPath, finalPath);

                lock (_tokensLock)
                {
                    _cachedTokens = null;
                }
                PreloadInstrumentTokens();

                statusCallback("Kotak instrument files merged successfully.");
            }
            catch (Exception ex)
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { }
                }
                throw new Exception("Error downloading/combining Kotak instruments: " + ex.Message, ex);
            }
        }

        private string EscapeCsvValue(string field)
        {
            if (field == null) return "";
            if (field.Contains(",") || field.Contains("\"") || field.Contains("\n") || field.Contains("\r"))
            {
                return "\"" + field.Replace("\"", "\"\"") + "\"";
            }
            return field;
        }

        public Task<JObject> GetOptionChainRawAsync(string symbol, int strikeCount = 50, string timestamp = "")
        {
            return Task.FromResult<JObject>(null);
        }

        private static string ExtractUnderlyingNameFromSymbol(string symbol)
        {
            if (string.IsNullOrWhiteSpace(symbol)) return "NIFTY";
            string s = symbol.Trim().ToUpperInvariant();
            if (s.Contains("NIFTY50") || s.Contains("NIFTY 50")) return "NIFTY";
            if (s.Contains("NIFTYBANK") || s.Contains("NIFTY BANK")) return "BANKNIFTY";
            if (s.Contains("FINNIFTY") || s.Contains("NIFTY FIN")) return "FINNIFTY";
            if (s.Contains("MIDCPNIFTY") || s.Contains("NIFTY MID")) return "MIDCPNIFTY";
            if (s.Contains("SENSEX")) return "SENSEX";
            if (s.Contains("BANKEX")) return "BANKEX";
            if (s.StartsWith("NSE:") && s.EndsWith("-EQ")) return s.Substring(4, s.Length - 7);
            return s;
        }

        public async Task<List<OptionChainItem>> GetOptionChainDataAsync(string underlyingSymbol, string targetExpiry)
        {
            var result = new List<OptionChainItem>();
            try
            {
                string underlyingName = ExtractUnderlyingNameFromSymbol(underlyingSymbol);
                double? spotPrice = null;
                try
                {
                    var spotQuotes = await GetQuotesAsync(new[] { underlyingSymbol });
                    QuoteData qd;
                    if (spotQuotes.TryGetValue(underlyingSymbol, out qd) && qd.LastPrice > 0)
                    {
                        spotPrice = qd.LastPrice;
                    }
                }
                catch { }

                var tokens = LoadInstrumentTokens(underlyingName, targetExpiry, spotPrice);
                var optionTokens = tokens
                    .Where(t => string.Equals(t.InstrumentType, "CE", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(t.InstrumentType, "PE", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (optionTokens.Count == 0) return result;

                if (spotPrice.HasValue && spotPrice.Value > 0)
                {
                    var nearestStrikes = new HashSet<double>(
                        optionTokens.Select(t => t.Strike).Distinct()
                            .OrderBy(k => Math.Abs(k - spotPrice.Value))
                            .Take(40));
                    optionTokens = optionTokens.Where(t => nearestStrikes.Contains(t.Strike)).ToList();
                }

                var rawQuotes = await GetBatchKotakQuotesAsync(optionTokens.Select(t => t.TradingSymbol));
                foreach (var t in optionTokens)
                {
                    KotakRawQuote rq;
                    rawQuotes.TryGetValue(t.TradingSymbol, out rq);
                    result.Add(new OptionChainItem
                    {
                        StrikePrice = t.Strike,
                        OptionType = t.InstrumentType,
                        Oi = rq != null ? rq.OpenInterest : 0,
                        Ltp = rq != null ? rq.LastPrice : 0,
                        Symbol = t.TradingSymbol
                    });
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] GetOptionChainDataAsync (Kotak) failed: " + ex.Message);
            }

            return result;
        }
    }
}
