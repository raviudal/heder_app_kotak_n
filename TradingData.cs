using System;
using System.Collections;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Linq;

namespace FyersDesktopApp
{
    public class TradingData
    {
        private readonly string _dataDir;

        public TradingData()
        {
            // Resolve database directory relatively from executable directory (bin\Release\..) to tradingview_charts\pyside6\strategy_data
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string relativePath = Path.Combine(baseDir, @"..\..\..\pyside6\strategy_data");
            string resolvedPath = Path.GetFullPath(relativePath);

            if (Directory.Exists(resolvedPath))
            {
                _dataDir = resolvedPath;
            }
            else
            {
                // Fallback search
                string foundDir = null;
                for (int i = 0; i < 4; i++)
                {
                    string testPath = Path.Combine(baseDir, "strategy_data");
                    if (Directory.Exists(testPath))
                    {
                        foundDir = testPath;
                        break;
                    }
                    var parent = Directory.GetParent(baseDir);
                    if (parent == null) break;
                    baseDir = parent.FullName;
                }
                _dataDir = foundDir ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "strategy_data");
            }

            if (!Directory.Exists(_dataDir))
            {
                Directory.CreateDirectory(_dataDir);
            }
            Console.WriteLine(string.Format("[INFO] SQLite Data directory resolved to: {0}", _dataDir));
        }

        public string GetDataDirectory()
        {
            return _dataDir;
        }

        private string GetConnectionString(string selectedIndex)
        {
            string dbPath = Path.Combine(_dataDir, string.Format("{0}.db", selectedIndex.ToLower()));
            return string.Format("Data Source={0};Version=3;Read Only=True;FailIfMissing=False;", dbPath);
        }

        private string NormalizeExpiry(string rawExpiry)
        {
            if (string.IsNullOrEmpty(rawExpiry)) return rawExpiry;
            long timestamp;
            if (long.TryParse(rawExpiry, out timestamp))
            {
                try
                {
                    DateTime utcTime = DateTimeOffset.FromUnixTimeSeconds(timestamp).UtcDateTime;
                    DateTime istTime = utcTime.AddHours(5).AddMinutes(30);
                    return istTime.ToString("yyyy-MM-dd");
                }
                catch
                {
                    return rawExpiry;
                }
            }
            return rawExpiry;
        }

        public List<string> GetHistoricalExpiries(string selectedIndex, DateTime thresholdDate)
        {
            var expiriesSet = new HashSet<string>();
            string dbPath = Path.Combine(_dataDir, string.Format("{0}.db", selectedIndex.ToLower()));
            if (!File.Exists(dbPath))
            {
                Console.WriteLine(string.Format("[WARNING] Historical DB not found for index {0} at: {1}", selectedIndex, dbPath));
                return new List<string>();
            }

            try
            {
                using (var conn = new SQLiteConnection(GetConnectionString(selectedIndex)))
                {
                    conn.Open();
                    // Query distinct expiries from the exp_ tables
                    string query = "SELECT name FROM sqlite_master WHERE type='table' AND name LIKE 'exp_%'";
                    
                    using (var cmd = new SQLiteCommand(query, conn))
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            string tableName = reader["name"].ToString();
                            if (tableName.StartsWith("exp_"))
                            {
                                string normalized = tableName.Substring(4).Replace("_", "-");
                                DateTime expDate;
                                if (DateTime.TryParseExact(normalized, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out expDate))
                                {
                                    if (expDate.Date >= thresholdDate.Date)
                                    {
                                        expiriesSet.Add(normalized);
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine(string.Format("[ERROR] GetHistoricalExpiries failed: {0}", ex.Message));
            }

            var expiriesList = expiriesSet.ToList();
            expiriesList.Sort();
            return expiriesList.Take(9).ToList();
        }

        private string GetExpiryTableName(string expiry)
        {
            if (string.IsNullOrEmpty(expiry)) return "fno_data_unknown";
            return "exp_" + expiry.Replace("-", "_");
        }

        public Tuple<double, List<double>> GetHistoricalStrikes(string selectedIndex, string expiry)
        {
            var strikes = new List<double>();
            double indexApprox = 0;
            string dbPath = Path.Combine(_dataDir, string.Format("{0}.db", selectedIndex.ToLower()));
            if (!File.Exists(dbPath)) return Tuple.Create(indexApprox, strikes);

            try
            {
                using (var conn = new SQLiteConnection(GetConnectionString(selectedIndex)))
                {
                    conn.Open();
                    string tableName = GetExpiryTableName(expiry);
                    string query = string.Format("SELECT DISTINCT strike FROM [{0}] ORDER BY strike", tableName);
                    
                    using (var cmd = new SQLiteCommand(query, conn))
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            double strike;
                            if (double.TryParse(reader["strike"].ToString(), out strike))
                            {
                                strikes.Add(strike);
                            }
                        }
                    }

                    if (strikes.Count > 0)
                    {
                        int midIdx = strikes.Count / 2;
                        indexApprox = strikes[midIdx];
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine(string.Format("[ERROR] GetHistoricalStrikes failed: {0}", ex.Message));
            }
            return Tuple.Create(indexApprox, strikes);
        }

        public List<Candle> GetHistoryFromSQLite(string selectedIndex, string expiry, double strike, string instType, DateTime fromDate, DateTime toDate)
        {
            var candles = new List<Candle>();
            string dbPath = Path.Combine(_dataDir, string.Format("{0}.db", selectedIndex.ToLower()));
            if (!File.Exists(dbPath)) return candles;

            try
            {
                using (var conn = new SQLiteConnection(GetConnectionString(selectedIndex)))
                {
                    conn.Open();
                    string startStr = fromDate.ToString("yyyy-MM-dd 00:00:00");
                    string endStr = toDate.ToString("yyyy-MM-dd 23:59:59");
                    
                    string tableName = GetExpiryTableName(expiry);
                    string query = string.Format(@"
                        SELECT time, date, open, high, low, close, volume, oi 
                        FROM [{0}] 
                        WHERE strike = {1} AND instrument_type = '{2}' 
                        AND datetime(time, 'unixepoch', '+5 hours', '+30 minutes') BETWEEN '{3}' AND '{4}'
                        ORDER BY time ASC", tableName, strike, instType, startStr, endStr);

                    using (var cmd = new SQLiteCommand(query, conn))
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            long epoch = Convert.ToInt64(reader["time"]);
                            double o = Convert.ToDouble(reader["open"]);
                            double h = Convert.ToDouble(reader["high"]);
                            double l = Convert.ToDouble(reader["low"]);
                            double c = Convert.ToDouble(reader["close"]);
                            int vol = Convert.ToInt32(reader["volume"]);
                            int oi = reader["oi"] != DBNull.Value ? Convert.ToInt32(reader["oi"]) : 0;

                            // Convert unix epoch to Indian Standard Time (GMT+5:30)
                            DateTime utcTime = DateTimeOffset.FromUnixTimeSeconds(epoch).UtcDateTime;
                            DateTime istTime = utcTime.AddHours(5).AddMinutes(30);

                            candles.Add(new Candle
                            {
                                Timestamp = epoch + 19800,
                                Date = istTime,
                                Open = o,
                                High = h,
                                Low = l,
                                Close = c,
                                Volume = vol,
                                OpenInterest = oi
                            });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine(string.Format("[ERROR] GetHistoryFromSQLite failed: {0}", ex.Message));
            }
            return candles;
        }

        public static List<Candle> MergeStraddle(List<Candle> ceList, List<Candle> peList)
        {
            var merged = new List<Candle>();
            if (ceList == null || peList == null || ceList.Count == 0 || peList.Count == 0) return merged;

            // Map by timestamp for high performance join, handling duplicate timestamps gracefully
            var peMap = new Dictionary<long, Candle>();
            foreach (var c in peList)
            {
                peMap[c.Timestamp] = c;
            }

            foreach (var ce in ceList)
            {
                Candle pe;
                if (peMap.TryGetValue(ce.Timestamp, out pe))
                {
                    merged.Add(new Candle
                    {
                        Timestamp = ce.Timestamp,
                        Date = ce.Date,
                        Open = ce.Open + pe.Open,
                        High = ce.High + pe.High,
                        Low = ce.Low + pe.Low,
                        Close = ce.Close + pe.Close,
                        Volume = ce.Volume + pe.Volume,
                        OpenInterest = ce.OpenInterest + pe.OpenInterest
                    });
                }
            }
            return merged;
        }

        public static List<double> CalculateDailyVWAP(List<Candle> candles)
        {
            var vwap = new List<double>();
            if (candles == null || candles.Count == 0) return vwap;

            double cumPV = 0;
            double cumVolume = 0;
            DateTime? lastDate = null;

            foreach (var c in candles)
            {
                DateTime dateOnly = c.Date.Date;
                // Reset VWAP daily
                if (lastDate != null && dateOnly != lastDate.Value)
                {
                    cumPV = 0;
                    cumVolume = 0;
                }
                lastDate = dateOnly;

                double hlc3 = (c.High + c.Low + c.Close) / 3.0;
                cumPV += hlc3 * c.Volume;
                cumVolume += c.Volume;

                if (cumVolume > 0)
                {
                    vwap.Add(cumPV / cumVolume);
                }
                else
                {
                    vwap.Add(c.Close);
                }
            }
            return vwap;
        }

        public class AvwapLine
        {
            public int AnchorIndex { get; set; }
            public long AnchorTime { get; set; }
            public string AnchorType { get; set; } // "HIGH" or "LOW"
            public bool IsBroken { get; set; }
            public List<double> Values { get; set; }
            public List<long> Timestamps { get; set; }
        }

        public static void DetectMultiWindowPivots(List<Candle> candles, int[] windows, out List<int> pivotHighs, out List<int> pivotLows)
        {
            var phSet = new HashSet<int>();
            var plSet = new HashSet<int>();
            pivotHighs = new List<int>();
            pivotLows = new List<int>();

            if (candles == null || candles.Count == 0) return;
            int n = candles.Count;

            foreach (int w in windows)
            {
                if (n <= w * 2) continue;

                for (int i = w; i < n - w; i++)
                {
                    double currentHigh = candles[i].High;
                    double currentLow = candles[i].Low;
                    bool isHigh = true;
                    bool isLow = true;

                    for (int j = 1; j <= w; j++)
                    {
                        if (candles[i - j].High > currentHigh || candles[i + j].High > currentHigh) isHigh = false;
                        if (candles[i - j].Low < currentLow || candles[i + j].Low < currentLow) isLow = false;
                    }

                    if (isHigh) phSet.Add(i);
                    if (isLow) plSet.Add(i);
                }
            }

            pivotHighs = DeduplicatePivots(phSet.ToList());
            pivotLows = DeduplicatePivots(plSet.ToList());
        }

        private static List<int> DeduplicatePivots(List<int> pivots)
        {
            var sorted = pivots.OrderBy(x => x).ToList();
            var result = new List<int>();
            foreach (int p in sorted)
            {
                if (result.Count == 0 || p - result[result.Count - 1] > 2)
                {
                    result.Add(p);
                }
            }
            return result;
        }

        public static List<AvwapLine> CalculateAVWAPLines(List<Candle> candles, bool useCloseSource = false)
        {
            return CalculateAVWAPLines(candles, "Daily", useCloseSource);
        }

        public static List<AvwapLine> CalculateAVWAPLines(List<Candle> candles, string mode, bool useCloseSource)
        {
            var result = new List<AvwapLine>();
            if (candles == null || candles.Count == 0) return result;

            if (string.Equals(mode, "Off", StringComparison.OrdinalIgnoreCase))
            {
                return result;
            }

            if (mode != null && mode.StartsWith("Daily", StringComparison.OrdinalIgnoreCase))
            {
                // Daily anchored mode: anchor at 9:15 for every available day
                var dayStartIndices = new List<int>();
                DateTime? lastDate = null;
                for (int i = 0; i < candles.Count; i++)
                {
                    DateTime dateOnly = candles[i].Date.Date;
                    if (lastDate == null || dateOnly != lastDate.Value)
                    {
                        dayStartIndices.Add(i);
                        lastDate = dateOnly;
                    }
                }

                int n = candles.Count;
                foreach (int idx in dayStartIndices)
                {
                    var values = new List<double>();
                    var timestamps = new List<long>();
                    double cumPV = 0;
                    double cumVol = 0;

                    for (int i = idx; i < n; i++)
                    {
                        var c = candles[i];
                        double price = c.Close; // Default Daily uses Close
                        if (string.Equals(mode, "Daily_high", StringComparison.OrdinalIgnoreCase))
                        {
                            price = c.High;
                        }
                        else if (string.Equals(mode, "Daily_hlc3", StringComparison.OrdinalIgnoreCase))
                        {
                            price = (c.High + c.Low + c.Close) / 3.0;
                        }
                        else if (useCloseSource)
                        {
                            price = c.Close;
                        }

                        cumPV += price * c.Volume;
                        cumVol += c.Volume;

                        double av = cumVol > 0 ? cumPV / cumVol : c.Close;
                        values.Add(av);
                        timestamps.Add(c.Timestamp);
                    }

                    result.Add(new AvwapLine
                    {
                        AnchorIndex = idx,
                        AnchorTime = candles[idx].Timestamp,
                        AnchorType = "LOW", // Daily lines can be colored as default support
                        IsBroken = false,
                        Values = values,
                        Timestamps = timestamps
                    });
                }

                return result;
            }

            if (string.Equals(mode, "Classic", StringComparison.OrdinalIgnoreCase))
            {
                // Classic mode: wider windows, continuous lines, no break detection, no touch checks, no de-clustering
                int[] classicWindows = new int[] { 7, 15 };
                List<int> classicPh, classicPl;
                DetectMultiWindowPivots(candles, classicWindows, out classicPh, out classicPl);

                foreach (int idx in classicPh)
                {
                    var values = new List<double>();
                    var timestamps = new List<long>();
                    double cumPV = 0;
                    double cumVol = 0;
                    for (int i = idx; i < candles.Count; i++)
                    {
                        var c = candles[i];
                        double price = useCloseSource ? c.Close : c.High;
                        cumPV += price * c.Volume;
                        cumVol += c.Volume;
                        double av = cumVol > 0 ? cumPV / cumVol : c.Close;
                        values.Add(av);
                        timestamps.Add(c.Timestamp);
                    }
                    result.Add(new AvwapLine
                    {
                        AnchorIndex = idx,
                        AnchorTime = candles[idx].Timestamp,
                        AnchorType = "HIGH",
                        IsBroken = false,
                        Values = values,
                        Timestamps = timestamps
                    });
                }

                foreach (int idx in classicPl)
                {
                    var values = new List<double>();
                    var timestamps = new List<long>();
                    double cumPV = 0;
                    double cumVol = 0;
                    for (int i = idx; i < candles.Count; i++)
                    {
                        var c = candles[i];
                        double price = useCloseSource ? c.Close : c.Low;
                        cumPV += price * c.Volume;
                        cumVol += c.Volume;
                        double av = cumVol > 0 ? cumPV / cumVol : c.Close;
                        values.Add(av);
                        timestamps.Add(c.Timestamp);
                    }
                    result.Add(new AvwapLine
                    {
                        AnchorIndex = idx,
                        AnchorTime = candles[idx].Timestamp,
                        AnchorType = "LOW",
                        IsBroken = false,
                        Values = values,
                        Timestamps = timestamps
                    });
                }

                return result;
            }

            // Smart mode: Intermediate window, volume-based pivot filtering, dynamic ATR-based volatility thresholds, break detection, touch recovery, de-clustering
            int[] smartWindows = new int[] { 3, 7 };
            List<int> smartPh, smartPl;
            DetectMultiWindowPivots(candles, smartWindows, out smartPh, out smartPl);

            smartPh = FilterPivotsByVolume(candles, smartPh);
            smartPl = FilterPivotsByVolume(candles, smartPl);

            double volPct = CalculateRecentVolatility(candles);
            double breakThreshold = volPct * 1.2;  // e.g. 1.2 * volatility
            double touchThreshold = volPct * 0.8;  // e.g. 0.8 * volatility
            double clusterThreshold = volPct * 0.4; // e.g. 0.4 * volatility

            var highLines = ProcessAnchors(candles, smartPh, "HIGH", breakThreshold, touchThreshold, clusterThreshold, useCloseSource);
            var lowLines = ProcessAnchors(candles, smartPl, "LOW", breakThreshold, touchThreshold, clusterThreshold, useCloseSource);

            result.AddRange(highLines);
            result.AddRange(lowLines);

            return result;
        }

        private static List<AvwapLine> ProcessAnchors(List<Candle> candles, List<int> pivots, string anchorType, double breakThreshold, double touchThreshold, double clusterThreshold, bool useCloseSource = false)
        {
            var candidates = new List<AvwapLine>();
            int n = candles.Count;

            // Protect performance: limit to last 50 pivots
            var activePivots = pivots.Count > 50 ? pivots.Skip(pivots.Count - 50).ToList() : pivots;

            foreach (int idx in activePivots)
            {
                var values = new List<double>();
                var timestamps = new List<long>();
                double cumPV = 0;
                double cumVol = 0;

                for (int i = idx; i < n; i++)
                {
                    var c = candles[i];
                    double price = useCloseSource ? c.Close : (anchorType == "HIGH" ? c.High : c.Low);
                    cumPV += price * c.Volume;
                    cumVol += c.Volume;

                    double av = cumVol > 0 ? cumPV / cumVol : c.Close;
                    values.Add(av);
                    timestamps.Add(c.Timestamp);
                }

                candidates.Add(new AvwapLine
                {
                    AnchorIndex = idx,
                    AnchorTime = candles[idx].Timestamp,
                    AnchorType = anchorType,
                    IsBroken = false,
                    Values = values,
                    Timestamps = timestamps
                });
            }

            var intactList = new List<AvwapLine>();
            var touchedBrokenList = new List<AvwapLine>();

            foreach (var c in candidates)
            {
                bool broken = false;
                long breakTime = 0;
                int breakIdxInSub = -1;

                for (int i = 0; i < c.Values.Count; i++)
                {
                    int mainIdx = c.AnchorIndex + i;
                    double close = candles[mainIdx].Close;
                    double av = c.Values[i];

                    if (anchorType == "HIGH" && close > av * (1.0 + breakThreshold))
                    {
                        broken = true;
                        breakTime = c.Timestamps[i];
                        breakIdxInSub = i;
                        break;
                    }
                    if (anchorType == "LOW" && close < av * (1.0 - breakThreshold))
                    {
                        broken = true;
                        breakTime = c.Timestamps[i];
                        breakIdxInSub = i;
                        break;
                    }
                }

                bool isRecovered = false;
                if (broken)
                {
                    double lastClose = candles[n - 1].Close;
                    double lastAv = c.Values[c.Values.Count - 1];

                    if (anchorType == "HIGH" && lastClose <= lastAv)
                    {
                        isRecovered = true;
                    }
                    else if (anchorType == "LOW" && lastClose >= lastAv)
                    {
                        isRecovered = true;
                    }
                }

                if (!broken || isRecovered)
                {
                    intactList.Add(c);
                }
                else
                {
                    bool hadTouch = false;
                    for (int i = 0; i < breakIdxInSub; i++)
                    {
                        int mainIdx = c.AnchorIndex + i;
                        double close = candles[mainIdx].Close;
                        double av = c.Values[i];

                        if (Math.Abs(close - av) / av <= touchThreshold)
                        {
                            hadTouch = true;
                            break;
                        }
                    }

                    if (hadTouch)
                    {
                        var truncatedValues = new List<double>();
                        var truncatedTimestamps = new List<long>();

                        for (int i = 0; i <= breakIdxInSub; i++)
                        {
                            truncatedValues.Add(c.Values[i]);
                            truncatedTimestamps.Add(c.Timestamps[i]);
                        }

                        c.Values = truncatedValues;
                        c.Timestamps = truncatedTimestamps;
                        c.IsBroken = true;
                        touchedBrokenList.Add(c);
                    }
                }
            }

            var sortedIntact = intactList.OrderByDescending(x => x.AnchorIndex).ToList();
            var kept = new List<AvwapLine>();
            var keptVals = new List<double>();

            foreach (var c in sortedIntact)
            {
                double cv = c.Values[c.Values.Count - 1];
                bool isClustered = false;

                foreach (double kv in keptVals)
                {
                    if (Math.Abs(cv - kv) / kv < clusterThreshold)
                    {
                        isClustered = true;
                        break;
                    }
                }

                if (!isClustered)
                {
                    kept.Add(c);
                    keptVals.Add(cv);
                }
            }

            var finalResult = new List<AvwapLine>();
            finalResult.AddRange(kept);
            finalResult.AddRange(touchedBrokenList);
            return finalResult;
        }

        private static double CalculateRecentVolatility(List<Candle> candles)
        {
            int startIdx = Math.Max(0, candles.Count - 50);
            double sumPctRange = 0;
            int count = 0;
            for (int i = startIdx; i < candles.Count; i++)
            {
                double denom = candles[i].Close;
                if (denom > 0)
                {
                    sumPctRange += (candles[i].High - candles[i].Low) / denom;
                    count++;
                }
            }
            double avgVol = count > 0 ? (sumPctRange / count) : 0.005;
            return Math.Max(0.002, Math.Min(0.015, avgVol));
        }

        private static List<int> FilterPivotsByVolume(List<Candle> candles, List<int> pivots)
        {
            var filtered = new List<int>();
            int n = candles.Count;
            if (n == 0) return filtered;

            double sumVol = 0;
            foreach (var c in candles) sumVol += c.Volume;
            double avgVol = sumVol / n;

            foreach (int idx in pivots)
            {
                if (candles[idx].Volume >= 0.8 * avgVol)
                {
                    filtered.Add(idx);
                }
            }
            return filtered;
        }

        // Legacy compatibility signatures
        public static void DetectPivots(List<Candle> candles, int window, out List<int> pivotHighs, out List<int> pivotLows)
        {
            pivotHighs = new List<int>();
            pivotLows = new List<int>();
            if (candles == null || candles.Count <= window * 2) return;

            for (int i = window; i < candles.Count - window; i++)
            {
                double currentHigh = candles[i].High;
                double currentLow = candles[i].Low;
                bool isHigh = true;
                bool isLow = true;

                for (int j = 1; j <= window; j++)
                {
                    if (candles[i - j].High >= currentHigh || candles[i + j].High > currentHigh) isHigh = false;
                    if (candles[i - j].Low <= currentLow || candles[i + j].Low < currentLow) isLow = false;
                }

                if (isHigh) pivotHighs.Add(i);
                if (isLow) pivotLows.Add(i);
            }
        }

        public static List<double> CalculateAnchoredVWAP(List<Candle> candles, int anchorIndex)
        {
            var avwap = new List<double>();
            if (candles == null || candles.Count == 0) return avwap;

            double cumPV = 0;
            double cumVolume = 0;

            for (int i = 0; i < candles.Count; i++)
            {
                if (i < anchorIndex)
                {
                    avwap.Add(double.NaN);
                    continue;
                }

                var c = candles[i];
                double hlc3 = (c.High + c.Low + c.Close) / 3.0;
                cumPV += hlc3 * c.Volume;
                cumVolume += c.Volume;

                if (cumVolume > 0)
                {
                    avwap.Add(cumPV / cumVolume);
                }
                else
                {
                    avwap.Add(c.Close);
                }
            }
            return avwap;
        }

        #region Black-Scholes and Implied Volatility Solver
        private const double RiskFreeRate = 0.10; // Standard 10% rate for options analysis

        private static double CumulativeDistributionFunction(double x)
        {
            // Standard normal cumulative distribution function (approximation)
            double a1 = 0.254829592;
            double a2 = -0.284496736;
            double a3 = 1.421413741;
            double a4 = -1.453152027;
            double a5 = 1.061405429;
            double p = 0.3275911;

            int sign = 1;
            if (x < 0) sign = -1;
            x = Math.Abs(x) / Math.Sqrt(2.0);

            double t = 1.0 / (1.0 + p * x);
            double erf = 1.0 - (((((a5 * t + a4) * t) + a3) * t + a2) * t + a1) * t * Math.Exp(-x * x);

            return 0.5 * (1.0 + sign * erf);
        }

        private static double ProbabilityDensityFunction(double x)
        {
            return (1.0 / Math.Sqrt(2.0 * Math.PI)) * Math.Exp(-0.5 * x * x);
        }

        public static double CalculateBSPrice(double S, double K, double T, double sigma, string optType)
        {
            if (T <= 0 || sigma <= 0) return Math.Max(0, optType == "CE" ? S - K : K - S);

            double d1 = (Math.Log(S / K) + (RiskFreeRate + 0.5 * sigma * sigma) * T) / (sigma * Math.Sqrt(T));
            double d2 = d1 - sigma * Math.Sqrt(T);

            if (optType == "CE")
            {
                return S * CumulativeDistributionFunction(d1) - K * Math.Exp(-RiskFreeRate * T) * CumulativeDistributionFunction(d2);
            }
            else
            {
                return K * Math.Exp(-RiskFreeRate * T) * CumulativeDistributionFunction(-d2) - S * CumulativeDistributionFunction(-d1);
            }
        }

        public static double CalculateVega(double S, double K, double T, double sigma)
        {
            if (T <= 0 || sigma <= 0) return 0;
            double d1 = (Math.Log(S / K) + (RiskFreeRate + 0.5 * sigma * sigma) * T) / (sigma * Math.Sqrt(T));
            return S * Math.Sqrt(T) * ProbabilityDensityFunction(d1);
        }

        public static double SolveImpliedVolatility(double marketPrice, double S, double K, double T, string optType)
        {
            if (T <= 0) return 0;

            double sigma = 0.5; // Initial guess (50%)
            double epsilon = 1e-5; // Precision threshold
            int maxIterations = 100;

            for (int i = 0; i < maxIterations; i++)
            {
                double price = CalculateBSPrice(S, K, T, sigma, optType);
                double diff = price - marketPrice;
                if (Math.Abs(diff) < epsilon) return sigma;

                double vega = CalculateVega(S, K, T, sigma);
                if (vega < 1e-6)
                {
                    // Fallback search step if vega is too small
                    sigma += diff > 0 ? -0.05 : 0.05;
                }
                else
                {
                    double step = diff / vega;
                    sigma -= step;
                }

                // Bound boundaries
                if (sigma <= 0.001) sigma = 0.001;
                if (sigma > 4.0) sigma = 4.0;
            }

            return sigma;
        }

        public static List<double> CalculateImpliedVolatilityList(List<Candle> optCandles, List<Candle> undCandles, double K, DateTime expiryDate)
        {
            var ivList = new List<double>();
            if (optCandles == null || undCandles == null || optCandles.Count == 0) return ivList;

            var undMap = new Dictionary<long, Candle>();
            foreach (var c in undCandles)
            {
                undMap[c.Timestamp] = c;
            }

            foreach (var opt in optCandles)
            {
                double S = K; // Default if underlying is missing
                Candle und;
                if (undMap.TryGetValue(opt.Timestamp, out und))
                {
                    S = und.Close;
                }

                double timeToExpiryYears = (expiryDate.Date - opt.Date.Date).TotalDays / 365.0;
                if (timeToExpiryYears <= 0) timeToExpiryYears = 1.0 / 365.0; // Minimal day fraction

                string optType = opt.OpenInterest == 0 ? "CE" : "PE"; // Mock optType if missing

                double iv = SolveImpliedVolatility(opt.Close, S, K, timeToExpiryYears, optType);
                ivList.Add(iv * 100.0); // Convert to percent
            }

            return ivList;
        }
        #endregion

        #region Multi-Leg Strategy Alignment and Payoff Modeling
        public class PayoffResult
        {
            public List<double> Spots { get; set; }
            public List<double> Pnls { get; set; }
            public List<double> Breakevens { get; set; }
            public double SpotPrice { get; set; }
            public double MaxProfit { get; set; }
            public double MaxLoss { get; set; }
            public string Title { get; set; }
        }

        public static List<Candle> AlignAndMergeStrategyLegs(List<Tuple<StrategyLeg, List<Candle>>> legsData)
        {
            var merged = new List<Candle>();
            if (legsData == null || legsData.Count == 0) return merged;

            int numLegs = legsData.Count;

            // 1. Get the set of timestamps for each leg
            var legTimestampSets = new List<HashSet<long>>();
            for (int i = 0; i < numLegs; i++)
            {
                var set = new HashSet<long>(legsData[i].Item2.Select(c => c.Timestamp));
                legTimestampSets.Add(set);
            }

            // 2. Union all sets to find all unique timestamps (outer join timeline)
            HashSet<long> unionTimestamps = new HashSet<long>(legTimestampSets[0]);
            for (int i = 1; i < numLegs; i++)
            {
                unionTimestamps.UnionWith(legTimestampSets[i]);
            }

            if (unionTimestamps.Count == 0) return merged;

            // 3. Sort chronologically
            var sortedTimestamps = unionTimestamps.OrderBy(t => t).ToList();

            // 4. Map candles by timestamp for rapid O(1) lookups
            var legMaps = new List<Dictionary<long, Candle>>();
            for (int i = 0; i < numLegs; i++)
            {
                var map = new Dictionary<long, Candle>();
                foreach (var c in legsData[i].Item2)
                {
                    map[c.Timestamp] = c;
                }
                legMaps.Add(map);
            }

            // 5. Merge leg values
            for (int t = 0; t < sortedTimestamps.Count; t++)
            {
                long ts = sortedTimestamps[t];
                double combinedOpen = 0, combinedHigh = 0, combinedLow = 0, combinedClose = 0;
                int combinedVolume = 0, combinedOi = 0;
                DateTime dt = DateTimeOffset.FromUnixTimeSeconds(ts).UtcDateTime.AddHours(5).AddMinutes(30);

                bool isMissingLegData = false;
                for (int i = 0; i < numLegs; i++)
                {
                    if (!legMaps[i].ContainsKey(ts))
                    {
                        isMissingLegData = true;
                        break;
                    }
                }

                if (isMissingLegData)
                {
                    // If any leg lacks a candle at this timestamp, pad it with double.NaN for OHLC
                    merged.Add(new Candle
                    {
                        Timestamp = ts,
                        Date = dt,
                        Open = double.NaN,
                        High = double.NaN,
                        Low = double.NaN,
                        Close = double.NaN,
                        Volume = 0,
                        OpenInterest = 0
                    });
                }
                else
                {
                    for (int i = 0; i < numLegs; i++)
                    {
                        var leg = legsData[i].Item1;
                        var candle = legMaps[i][ts];

                        double factor = leg.Side * leg.Quantity;
                        combinedOpen += candle.Open * factor;
                        combinedHigh += candle.High * factor;
                        combinedLow += candle.Low * factor;
                        combinedClose += candle.Close * factor;
                        combinedVolume += candle.Volume;
                        combinedOi += candle.OpenInterest;
                        dt = candle.Date;
                    }

                    merged.Add(new Candle
                    {
                        Timestamp = ts,
                        Date = dt,
                        Open = combinedOpen,
                        High = combinedHigh,
                        Low = combinedLow,
                        Close = combinedClose,
                        Volume = combinedVolume,
                        OpenInterest = combinedOi
                    });
                }
            }

            return merged;
        }

        public static PayoffResult CalculatePayoff(List<StrategyLeg> legs, double currentSpot, List<double> currentLtps, int lotSize)
        {
            var result = new PayoffResult
            {
                Spots = new List<double>(),
                Pnls = new List<double>(),
                Breakevens = new List<double>(),
                SpotPrice = currentSpot,
                MaxProfit = double.MinValue,
                MaxLoss = double.MaxValue,
                Title = "Option Strategy Pay-off at Expiry"
            };

            if (legs == null || legs.Count == 0) return result;

            // 1. Parse expiries for all legs and find the target evaluation date (the nearest expiry)
            var expiryDates = new List<DateTime>();
            foreach (var leg in legs)
            {
                DateTime exp;
                if (DateTime.TryParse(leg.Expiry, out exp))
                {
                    expiryDates.Add(exp.Date);
                }
                else
                {
                    expiryDates.Add(DateTime.Today);
                }
            }

            DateTime minExpiry = expiryDates.Min();
            DateTime today = DateTime.Today;

            // 2. Solve implied volatility (IV) for each leg at the current spot and current LTP/premium
            var legIvs = new List<double>();
            for (int i = 0; i < legs.Count; i++)
            {
                var leg = legs[i];
                double premium = (currentLtps != null && i < currentLtps.Count) ? currentLtps[i] : leg.EntryPrice;
                if (premium <= 0) premium = leg.EntryPrice;

                DateTime expDate = expiryDates[i];
                double daysToExpiry = (expDate - today).TotalDays;
                
                // If the option is already expired, or expiring today, use a tiny fraction of a day to avoid division by zero
                double tYears = Math.Max(0.0001, daysToExpiry / 365.0);

                double iv = SolveImpliedVolatility(premium, currentSpot, leg.Strike, tYears, leg.InstrumentType);
                if (iv <= 0.001)
                {
                    // Fallback IV (e.g. 15% or 0.15) if solver failed or gave invalid/zero IV
                    iv = 0.15;
                }
                legIvs.Add(iv);
            }

            // 3. Generate grid spots
            double kMin = legs.Min(l => l.Strike);
            double kMax = legs.Max(l => l.Strike);

            double S_lo = Math.Min(kMin * 0.85, currentSpot * 0.88);
            double S_hi = Math.Max(kMax * 1.15, currentSpot * 1.12);

            int gridPoints = 600;
            double step = (S_hi - S_lo) / (gridPoints - 1);
            for (int i = 0; i < gridPoints; i++)
            {
                result.Spots.Add(S_lo + i * step);
            }

            // 4. Calculate payoff PnL at each spot price at front-month expiry
            for (int j = 0; j < gridPoints; j++)
            {
                double spot = result.Spots[j];
                double combinedPnl = 0;

                for (int i = 0; i < legs.Count; i++)
                {
                    var leg = legs[i];
                    double premium = (currentLtps != null && i < currentLtps.Count) ? currentLtps[i] : leg.EntryPrice;
                    if (premium <= 0) premium = leg.EntryPrice;

                    DateTime legExpiry = expiryDates[i];
                    double optionValueAtExpiry = 0;

                    if (legExpiry <= minExpiry)
                    {
                        // Nearest leg: It has expired at minExpiry, so value is its intrinsic value
                        if (leg.InstrumentType == "CE")
                        {
                            optionValueAtExpiry = Math.Max(0, spot - leg.Strike);
                        }
                        else
                        {
                            optionValueAtExpiry = Math.Max(0, leg.Strike - spot);
                        }
                    }
                    else
                    {
                        // Far leg (calendar): It has not expired yet. Price it using Black-Scholes model
                        // with the remaining time to maturity from minExpiry to legExpiry
                        double tRemainingYears = (legExpiry - minExpiry).TotalDays / 365.0;
                        double iv = legIvs[i];
                        optionValueAtExpiry = CalculateBSPrice(spot, leg.Strike, tRemainingYears, iv, leg.InstrumentType);
                    }

                    double pnl = (optionValueAtExpiry - premium) * leg.Side * leg.Quantity * lotSize;
                    combinedPnl += pnl;
                }

                result.Pnls.Add(combinedPnl);

                if (combinedPnl > result.MaxProfit) result.MaxProfit = combinedPnl;
                if (combinedPnl < result.MaxLoss) result.MaxLoss = combinedPnl;
            }

            // 5. Calculate breakeven points
            for (int j = 0; j < gridPoints - 1; j++)
            {
                double p1 = result.Pnls[j];
                double p2 = result.Pnls[j + 1];

                if (p1 * p2 < 0)
                {
                    double s1 = result.Spots[j];
                    double s2 = result.Spots[j + 1];

                    double sBe = s1 - p1 * ((s2 - s1) / (p2 - p1));
                    result.Breakevens.Add(sBe);
                }
                else if (p1 == 0)
                {
                    result.Breakevens.Add(result.Spots[j]);
                }
            }

            return result;
        }
        #endregion
    }
}
