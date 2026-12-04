using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FyersDesktopApp
{
    public static class DraftTrader
    {
        private static readonly string[] HEADERS = new string[]
        {
            "Order_ID", "Group_ID", "Time", "Symbol", "Side", "Qty", 
            "Entry_Price", "Exit_Price", "Exit_Time", "PnL", "Status",
            "fyers_trading_symbol", "lot_size", "expiry", "strike", "instrument_type", "exchange", "name", "Net_Debit",
            "Trade_Tag", "max_profit", "max_loss", "margin_used",
            "strategy_entry_price", "strategy_close_price", "strategy_stop_loss", "sl_type", "strategy_timeframe",
            "sl_execution_type", "exit_type", "broker_name", "broker_order_id_entry", "broker_order_id_exit", "Note", "Tags"
        };

        private static List<DraftPosition> _cachedTrades = null;
        private static readonly object _lock = new object();

        public static string NormalizeDateTimeString(string inputStr)
        {
            if (string.IsNullOrWhiteSpace(inputStr)) return "";
            DateTime dt;
            string[] formats = new string[] 
            { 
                "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", 
                "dd-MM-yyyy HH:mm:ss", "dd-MM-yyyy HH:mm",
                "yyyy-MM-dd", "dd-MM-yyyy", 
                "d-M-yyyy HH:mm:ss", "d-M-yyyy HH:mm",
                "yyyy-M-d HH:mm:ss", "yyyy-M-d HH:mm",
                "d/M/yyyy HH:mm:ss", "dd/MM/yyyy HH:mm:ss"
            };
            if (DateTime.TryParseExact(inputStr.Trim(), formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out dt) ||
                DateTime.TryParse(inputStr.Trim(), out dt))
            {
                return dt.ToString("yyyy-MM-dd HH:mm:ss");
            }
            return inputStr.Trim();
        }

        public static string NormalizeDateString(string inputStr)
        {
            if (string.IsNullOrWhiteSpace(inputStr)) return "";
            DateTime dt;
            string[] formats = new string[] 
            { 
                "yyyy-MM-dd", "dd-MM-yyyy", 
                "yyyy-MM-dd HH:mm:ss", "dd-MM-yyyy HH:mm:ss", "dd-MM-yyyy HH:mm", "yyyy-MM-dd HH:mm",
                "d-M-yyyy", "yyyy-M-d", "d/M/yyyy", "dd/MM/yyyy"
            };
            if (DateTime.TryParseExact(inputStr.Trim(), formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out dt) ||
                DateTime.TryParse(inputStr.Trim(), out dt))
            {
                return dt.ToString("yyyy-MM-dd");
            }
            return inputStr.Trim();
        }

        private static HashSet<string> GetTargetPaths()
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;

            // App output directory where the application is present
            try { paths.Add(Path.GetFullPath(Path.Combine(baseDir, "draft_trades.csv"))); } catch { }

            return paths;
        }

        public static void InitFile()
        {
            var paths = GetTargetPaths();
            foreach (var path in paths)
            {
                try
                {
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    if (!File.Exists(path))
                    {
                        using (var writer = new StreamWriter(path, false, Encoding.UTF8))
                        {
                            writer.WriteLine(string.Join(",", HEADERS));
                        }
                        Console.WriteLine(string.Format("[INFO] Created draft_trades.csv at: {0}", path));
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine("Failed to init draft trades file at '" + path + "': " + ex.Message);
                }
            }
        }

        public static List<DraftPosition> GetTrades(bool force = false)
        {
            lock (_lock)
            {
                if (_cachedTrades != null && !force)
                {
                    return _cachedTrades.Select(t => ClonePosition(t)).ToList();
                }
            }

            InitFile();
            var trades = new List<DraftPosition>();

            // Find the most populated/first available file to read from
            string sourcePath = null;
            var paths = GetTargetPaths();
            foreach (var path in paths)
            {
                if (File.Exists(path))
                {
                    sourcePath = path;
                    break;
                }
            }

            if (sourcePath == null)
            {
                return trades;
            }

            int maxRetries = 5;
            for (int retry = 0; retry < maxRetries; retry++)
            {
                try
                {
                    using (var reader = new StreamReader(sourcePath, Encoding.UTF8))
                    {
                        string headerLine = reader.ReadLine();
                        if (headerLine == null) return trades;

                        string[] headers = headerLine.Split(',').Select(h => h.Trim()).ToArray();
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            if (string.IsNullOrWhiteSpace(line)) continue;
                            string[] parts = ParseCsvLine(line);
                            
                            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            for (int i = 0; i < HEADERS.Length; i++)
                            {
                                string header = HEADERS[i];
                                int headerIdx = Array.IndexOf(headers, header);
                                if (headerIdx >= 0 && headerIdx < parts.Length)
                                {
                                    dict[header] = parts[headerIdx];
                                }
                                else
                                {
                                    dict[header] = "";
                                }
                            }

                            trades.Add(MapToPosition(dict));
                        }
                    }
                    break; // Success! Exit retry loop.
                }
                catch (IOException)
                {
                    if (retry == maxRetries - 1)
                    {
                        Console.WriteLine("[ERROR] Failed to read draft_trades.csv due to persistent lock after " + maxRetries + " retries.");
                    }
                    else
                    {
                        System.Threading.Thread.Sleep(20);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[ERROR] Failed to read draft_trades.csv: " + ex.Message);
                    break;
                }
            }

            lock (_lock)
            {
                _cachedTrades = trades.Select(t => ClonePosition(t)).ToList();
            }

            return trades;
        }

        public static void SaveTrades(List<DraftPosition> trades)
        {
            lock (_lock)
            {
                _cachedTrades = trades.Select(t => ClonePosition(t)).ToList();
            }

            var paths = GetTargetPaths();
            foreach (var path in paths)
            {
                try
                {
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    int maxRetries = 5;
                    for (int retry = 0; retry < maxRetries; retry++)
                    {
                        try
                        {
                            using (var writer = new StreamWriter(path, false, Encoding.UTF8))
                            {
                                writer.WriteLine(string.Join(",", HEADERS));
                                foreach (var t in trades)
                                {
                                    var dict = MapToDict(t);
                                    var values = HEADERS.Select(h => EscapeCsvValue(dict.ContainsKey(h) ? dict[h] : "")).ToArray();
                                    writer.WriteLine(string.Join(",", values));
                                }
                            }
                            break; // Success! Exit retry loop.
                        }
                        catch (IOException)
                        {
                            if (retry == maxRetries - 1)
                            {
                                Console.WriteLine("[ERROR] Failed to save draft trades to '" + path + "' due to persistent lock.");
                            }
                            else
                            {
                                System.Threading.Thread.Sleep(20);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine("Failed to save draft trades to '" + path + "': " + ex.Message);
                }
            }
        }

        public static void DeleteGroup(string gid)
        {
            var trades = GetTrades(true);
            var updated = trades.Where(t => 
            {
                if (t.Group_ID == gid) return false;
                if (!string.IsNullOrEmpty(gid) && gid.StartsWith("MANUAL_"))
                {
                    string oid = gid.Replace("MANUAL_", "");
                    if (t.Order_ID == oid) return false;
                }
                return true;
            }).ToList();

            SaveTrades(updated);
        }

        public static Tuple<string, string> LogTrade(Dictionary<string, string> details)
        {
            InitFile();
            var trades = GetTrades(true);

            string symbol = details.ContainsKey("fyers_trading_symbol") ? details["fyers_trading_symbol"] : "";
            string incomingSide = (details.ContainsKey("Side") ? details["Side"] : "").ToUpper();
            int tQty = 1;
            if (details.ContainsKey("Qty")) int.TryParse(details["Qty"], out tQty);
            double price = 0;
            if (details.ContainsKey("Price")) double.TryParse(details["Price"], out price);
            string tradeTag = details.ContainsKey("Trade_Tag") ? details["Trade_Tag"] : "";
            string targetGroupId = details.ContainsKey("Group_ID") ? details["Group_ID"] : "";
            string targetOrderId = details.ContainsKey("Order_ID") ? details["Order_ID"] : "";

            // Find matching open opposite position to close
            DraftPosition match = null;
            if (!string.IsNullOrEmpty(targetOrderId) || !string.IsNullOrEmpty(targetGroupId))
            {
                foreach (var t in trades)
                {
                    if (t.Status == "OPEN" && string.Equals(t.fyers_trading_symbol, symbol, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.Equals(t.Side, incomingSide, StringComparison.OrdinalIgnoreCase))
                        {
                            if (!string.IsNullOrEmpty(targetOrderId))
                            {
                                if (string.Equals(t.Order_ID, targetOrderId, StringComparison.OrdinalIgnoreCase))
                                {
                                    match = t;
                                    break;
                                }
                                continue;
                            }

                            if (!string.IsNullOrEmpty(targetGroupId))
                            {
                                if (string.Equals(t.Group_ID, targetGroupId, StringComparison.OrdinalIgnoreCase))
                                {
                                    match = t;
                                    break;
                                }
                                continue;
                            }
                        }
                    }
                }
            }

            string oid = "";
            string finalStatus = "OPEN";

            if (match != null)
            {
                // Close Position
                match.Status = "CLOSED";
                match.ExitPrice = price;
                match.ExitTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

                double pnl = CalculateClosedPnL(match, price);
                match.PnL = pnl;
                if (details.ContainsKey("strategy_close_price")) match.strategy_close_price = SafeParseDouble(details["strategy_close_price"]);
                if (details.ContainsKey("exit_type")) match.exit_type = details["exit_type"];
                if (details.ContainsKey("broker_order_id_exit")) match.broker_order_id_exit = details["broker_order_id_exit"];

                SaveTrades(trades);
                oid = match.Order_ID;
                finalStatus = "CLOSED";
            }
            else
            {
                // Open New
                oid = Guid.NewGuid().ToString().Substring(0, 8);
                var newPos = new DraftPosition
                {
                    Order_ID = oid,
                    Group_ID = details.ContainsKey("group_id") ? details["group_id"] : "",
                    Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    Symbol = details.ContainsKey("Symbol_Details") ? details["Symbol_Details"] : "",
                    Side = incomingSide,
                    Quantity = tQty,
                    EntryPrice = price,
                    Ltp = price,
                    PnL = 0,
                    Status = "OPEN",
                    fyers_trading_symbol = symbol,
                    lot_size = details.ContainsKey("lot_size") ? SafeParseInt(details["lot_size"]) : 1,
                    expiry = details.ContainsKey("expiry") ? details["expiry"] : "",
                    strike = details.ContainsKey("strike") ? SafeParseDouble(details["strike"]) : 0,
                    instrument_type = details.ContainsKey("instrument_type") ? details["instrument_type"] : "",
                    exchange = details.ContainsKey("exchange") ? details["exchange"] : "",
                    name = details.ContainsKey("name") ? details["name"] : "",
                    Trade_Tag = tradeTag,
                    max_profit = details.ContainsKey("max_profit") ? SafeParseDouble(details["max_profit"]) : 0,
                    max_loss = details.ContainsKey("max_loss") ? SafeParseDouble(details["max_loss"]) : 0,
                    margin_used = details.ContainsKey("margin_used") ? SafeParseDouble(details["margin_used"]) : 0,
                    Net_Debit = details.ContainsKey("Net_Debit") ? SafeParseDouble(details["Net_Debit"]) : 0,
                    strategy_entry_price = details.ContainsKey("strategy_entry_price") ? SafeParseDouble(details["strategy_entry_price"]) : 0,
                    strategy_close_price = details.ContainsKey("strategy_close_price") ? SafeParseDouble(details["strategy_close_price"]) : 0,
                    strategy_stop_loss = details.ContainsKey("strategy_stop_loss") ? SafeParseDouble(details["strategy_stop_loss"]) : 0,
                    sl_type = details.ContainsKey("sl_type") ? details["sl_type"] : "SL on Candle Close",
                    strategy_timeframe = details.ContainsKey("strategy_timeframe") ? details["strategy_timeframe"] : "5m",
                    sl_execution_type = details.ContainsKey("sl_execution_type") ? details["sl_execution_type"] : "Manual SL Execute",
                    exit_type = details.ContainsKey("exit_type") ? details["exit_type"] : "",
                    broker_name = details.ContainsKey("broker_name") ? details["broker_name"] : "",
                    broker_order_id_entry = details.ContainsKey("broker_order_id_entry") ? details["broker_order_id_entry"] : "",
                    broker_order_id_exit = details.ContainsKey("broker_order_id_exit") ? details["broker_order_id_exit"] : ""
                };

                trades.Add(newPos);
                SaveTrades(trades);
                finalStatus = "OPEN";
            }

            return Tuple.Create(oid, finalStatus);
        }

        public static List<Tuple<string, string>> LogTrades(List<Dictionary<string, string>> detailsList)
        {
            InitFile();
            var trades = GetTrades(true);
            var results = new List<Tuple<string, string>>();

            foreach (var details in detailsList)
            {
                string symbol = details.ContainsKey("fyers_trading_symbol") ? details["fyers_trading_symbol"] : "";
                string incomingSide = (details.ContainsKey("Side") ? details["Side"] : "").ToUpper();
                int tQty = 1;
                if (details.ContainsKey("Qty")) int.TryParse(details["Qty"], out tQty);
                double price = 0;
                if (details.ContainsKey("Price")) double.TryParse(details["Price"], out price);
                string tradeTag = details.ContainsKey("Trade_Tag") ? details["Trade_Tag"] : "";
                string targetGroupId = details.ContainsKey("Group_ID") ? details["Group_ID"] : "";
                string targetOrderId = details.ContainsKey("Order_ID") ? details["Order_ID"] : "";

                // Find matching open opposite position to close
                DraftPosition match = null;
                if (!string.IsNullOrEmpty(targetOrderId) || !string.IsNullOrEmpty(targetGroupId))
                {
                    foreach (var t in trades)
                    {
                        if (t.Status == "OPEN" && string.Equals(t.fyers_trading_symbol, symbol, StringComparison.OrdinalIgnoreCase))
                        {
                            if (!string.Equals(t.Side, incomingSide, StringComparison.OrdinalIgnoreCase))
                            {
                                if (!string.IsNullOrEmpty(targetOrderId))
                                {
                                    if (string.Equals(t.Order_ID, targetOrderId, StringComparison.OrdinalIgnoreCase))
                                    {
                                        match = t;
                                        break;
                                    }
                                    continue;
                                }

                                if (!string.IsNullOrEmpty(targetGroupId))
                                {
                                    if (string.Equals(t.Group_ID, targetGroupId, StringComparison.OrdinalIgnoreCase))
                                    {
                                        match = t;
                                        break;
                                    }
                                    continue;
                                }
                            }
                        }
                    }
                }

                string oid = "";
                string finalStatus = "OPEN";

                if (match != null)
                {
                    // Close Position
                    match.Status = "CLOSED";
                    match.ExitPrice = price;
                    match.ExitTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

                    double pnl = CalculateClosedPnL(match, price);
                    match.PnL = pnl;
                    if (details.ContainsKey("strategy_close_price")) match.strategy_close_price = SafeParseDouble(details["strategy_close_price"]);
                    if (details.ContainsKey("exit_type")) match.exit_type = details["exit_type"];
                    if (details.ContainsKey("broker_order_id_exit")) match.broker_order_id_exit = details["broker_order_id_exit"];

                    oid = match.Order_ID;
                    finalStatus = "CLOSED";
                }
                else
                {
                    // Open New
                    oid = Guid.NewGuid().ToString().Substring(0, 8);
                    var newPos = new DraftPosition
                    {
                        Order_ID = oid,
                        Group_ID = details.ContainsKey("group_id") ? details["group_id"] : "",
                        Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                        Symbol = details.ContainsKey("Symbol_Details") ? details["Symbol_Details"] : "",
                        Side = incomingSide,
                        Quantity = tQty,
                        EntryPrice = price,
                        Ltp = price,
                        PnL = 0,
                        Status = "OPEN",
                        fyers_trading_symbol = symbol,
                        lot_size = details.ContainsKey("lot_size") ? SafeParseInt(details["lot_size"]) : 1,
                        expiry = details.ContainsKey("expiry") ? details["expiry"] : "",
                        strike = details.ContainsKey("strike") ? SafeParseDouble(details["strike"]) : 0,
                        instrument_type = details.ContainsKey("instrument_type") ? details["instrument_type"] : "",
                        exchange = details.ContainsKey("exchange") ? details["exchange"] : "",
                        name = details.ContainsKey("name") ? details["name"] : "",
                        Trade_Tag = tradeTag,
                        max_profit = details.ContainsKey("max_profit") ? SafeParseDouble(details["max_profit"]) : 0,
                        max_loss = details.ContainsKey("max_loss") ? SafeParseDouble(details["max_loss"]) : 0,
                        margin_used = details.ContainsKey("margin_used") ? SafeParseDouble(details["margin_used"]) : 0,
                        Net_Debit = details.ContainsKey("Net_Debit") ? SafeParseDouble(details["Net_Debit"]) : 0,
                        strategy_entry_price = details.ContainsKey("strategy_entry_price") ? SafeParseDouble(details["strategy_entry_price"]) : 0,
                        strategy_close_price = details.ContainsKey("strategy_close_price") ? SafeParseDouble(details["strategy_close_price"]) : 0,
                        strategy_stop_loss = details.ContainsKey("strategy_stop_loss") ? SafeParseDouble(details["strategy_stop_loss"]) : 0,
                        sl_type = details.ContainsKey("sl_type") ? details["sl_type"] : "SL on Candle Close",
                        strategy_timeframe = details.ContainsKey("strategy_timeframe") ? details["strategy_timeframe"] : "5m",
                        sl_execution_type = details.ContainsKey("sl_execution_type") ? details["sl_execution_type"] : "Manual SL Execute",
                        exit_type = details.ContainsKey("exit_type") ? details["exit_type"] : "",
                        broker_name = details.ContainsKey("broker_name") ? details["broker_name"] : "",
                        broker_order_id_entry = details.ContainsKey("broker_order_id_entry") ? details["broker_order_id_entry"] : "",
                        broker_order_id_exit = details.ContainsKey("broker_order_id_exit") ? details["broker_order_id_exit"] : ""
                    };

                    trades.Add(newPos);
                    finalStatus = "OPEN";
                }

                results.Add(Tuple.Create(oid, finalStatus));
            }

            SaveTrades(trades);
            return results;
        }

        private static string[] ParseCsvLine(string line)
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

        private static string CleanValue(string val)
        {
            val = val.Trim();
            if (val.StartsWith("\"") && val.EndsWith("\""))
            {
                val = val.Substring(1, val.Length - 2).Trim();
            }
            return val;
        }

        private static string EscapeCsvValue(string val)
        {
            if (string.IsNullOrEmpty(val)) return "";
            if (val.Contains(",") || val.Contains("\"") || val.Contains("\n") || val.Contains("\r"))
            {
                return "\"" + val.Replace("\"", "\"\"") + "\"";
            }
            return val;
        }

        private static DraftPosition MapToPosition(Dictionary<string, string> dict)
        {
            Func<string, double> getDouble = key => 
            {
                if (dict.ContainsKey(key)) return SafeParseDouble(dict[key]);
                return 0;
            };

            Func<string, int> getInt = key =>
            {
                if (dict.ContainsKey(key)) return SafeParseInt(dict[key]);
                return 0;
            };

            return new DraftPosition
            {
                Order_ID = dict.ContainsKey("Order_ID") ? dict["Order_ID"] : "",
                Group_ID = dict.ContainsKey("Group_ID") ? dict["Group_ID"] : "",
                Time = dict.ContainsKey("Time") ? dict["Time"] : "",
                Symbol = dict.ContainsKey("Symbol") ? dict["Symbol"] : "",
                Side = dict.ContainsKey("Side") ? dict["Side"] : "",
                Quantity = getInt("Qty"),
                EntryPrice = getDouble("Entry_Price"),
                ExitPrice = getDouble("Exit_Price"),
                ExitTime = dict.ContainsKey("Exit_Time") ? dict["Exit_Time"] : "",
                PnL = getDouble("PnL"),
                Status = dict.ContainsKey("Status") ? dict["Status"] : "",
                fyers_trading_symbol = dict.ContainsKey("fyers_trading_symbol") ? dict["fyers_trading_symbol"] : "",
                lot_size = getInt("lot_size"),
                expiry = dict.ContainsKey("expiry") ? dict["expiry"] : "",
                strike = getDouble("strike"),
                instrument_type = dict.ContainsKey("instrument_type") ? dict["instrument_type"] : "",
                exchange = dict.ContainsKey("exchange") ? dict["exchange"] : "",
                name = dict.ContainsKey("name") ? dict["name"] : "",
                Net_Debit = getDouble("Net_Debit"),
                Trade_Tag = dict.ContainsKey("Trade_Tag") ? dict["Trade_Tag"] : "",
                max_profit = getDouble("max_profit"),
                max_loss = getDouble("max_loss"),
                margin_used = getDouble("margin_used"),
                strategy_entry_price = getDouble("strategy_entry_price"),
                strategy_close_price = getDouble("strategy_close_price"),
                strategy_stop_loss = getDouble("strategy_stop_loss"),
                sl_type = dict.ContainsKey("sl_type") ? dict["sl_type"] : "",
                strategy_timeframe = dict.ContainsKey("strategy_timeframe") ? dict["strategy_timeframe"] : "",
                sl_execution_type = dict.ContainsKey("sl_execution_type") ? dict["sl_execution_type"] : "",
                exit_type = dict.ContainsKey("exit_type") ? dict["exit_type"] : "",
                broker_name = dict.ContainsKey("broker_name") ? dict["broker_name"] : "",
                broker_order_id_entry = dict.ContainsKey("broker_order_id_entry") ? dict["broker_order_id_entry"] : "",
                broker_order_id_exit = dict.ContainsKey("broker_order_id_exit") ? dict["broker_order_id_exit"] : "",
                StrategyNote = dict.ContainsKey("Note") ? dict["Note"] : "",
                StrategyTags = dict.ContainsKey("Tags") ? dict["Tags"] : "",
                Ltp = getDouble("Entry_Price") // default to entry price until tick updates
            };
        }

        private static Dictionary<string, string> MapToDict(DraftPosition t)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            dict["Order_ID"] = t.Order_ID ?? "";
            dict["Group_ID"] = t.Group_ID ?? "";
            dict["Time"] = t.Time ?? "";
            dict["Symbol"] = t.Symbol ?? "";
            dict["Side"] = t.Side ?? "";
            dict["Qty"] = t.Quantity.ToString();
            dict["Entry_Price"] = t.EntryPrice.ToString();
            dict["Exit_Price"] = t.ExitPrice.ToString();
            dict["Exit_Time"] = t.ExitTime ?? "";
            dict["PnL"] = t.PnL.ToString();
            dict["Status"] = t.Status ?? "";
            dict["fyers_trading_symbol"] = t.fyers_trading_symbol ?? "";
            dict["lot_size"] = t.lot_size.ToString();
            dict["expiry"] = t.expiry ?? "";
            dict["strike"] = t.strike.ToString();
            dict["instrument_type"] = t.instrument_type ?? "";
            dict["exchange"] = t.exchange ?? "";
            dict["name"] = t.name ?? "";
            dict["Net_Debit"] = t.Net_Debit.ToString();
            dict["Trade_Tag"] = t.Trade_Tag ?? "";
            dict["max_profit"] = t.max_profit.ToString();
            dict["max_loss"] = t.max_loss.ToString();
            dict["margin_used"] = t.margin_used.ToString();
            dict["strategy_entry_price"] = t.strategy_entry_price.ToString();
            dict["strategy_close_price"] = t.strategy_close_price.ToString();
            dict["strategy_stop_loss"] = t.strategy_stop_loss.ToString();
            dict["sl_type"] = t.sl_type ?? "";
            dict["strategy_timeframe"] = t.strategy_timeframe ?? "";
            dict["sl_execution_type"] = t.sl_execution_type ?? "";
            dict["exit_type"] = t.exit_type ?? "";
            dict["broker_name"] = t.broker_name ?? "";
            dict["broker_order_id_entry"] = t.broker_order_id_entry ?? "";
            dict["broker_order_id_exit"] = t.broker_order_id_exit ?? "";
            dict["Note"] = t.StrategyNote ?? "";
            dict["Tags"] = t.StrategyTags ?? "";
            return dict;
        }

        private static DraftPosition ClonePosition(DraftPosition t)
        {
            return new DraftPosition
            {
                Order_ID = t.Order_ID,
                Group_ID = t.Group_ID,
                Time = t.Time,
                Symbol = t.Symbol,
                Side = t.Side,
                Quantity = t.Quantity,
                EntryPrice = t.EntryPrice,
                ExitPrice = t.ExitPrice,
                ExitTime = t.ExitTime,
                PnL = t.PnL,
                Status = t.Status,
                fyers_trading_symbol = t.fyers_trading_symbol,
                lot_size = t.lot_size,
                expiry = t.expiry,
                strike = t.strike,
                instrument_type = t.instrument_type,
                exchange = t.exchange,
                name = t.name,
                Net_Debit = t.Net_Debit,
                Trade_Tag = t.Trade_Tag,
                max_profit = t.max_profit,
                max_loss = t.max_loss,
                margin_used = t.margin_used,
                strategy_entry_price = t.strategy_entry_price,
                strategy_close_price = t.strategy_close_price,
                strategy_stop_loss = t.strategy_stop_loss,
                sl_type = t.sl_type,
                strategy_timeframe = t.strategy_timeframe,
                sl_execution_type = t.sl_execution_type,
                exit_type = t.exit_type,
                broker_name = t.broker_name,
                broker_order_id_entry = t.broker_order_id_entry,
                broker_order_id_exit = t.broker_order_id_exit,
                StrategyNote = t.StrategyNote,
                StrategyTags = t.StrategyTags,
                Ltp = t.Ltp,
                strategy_ltp = t.strategy_ltp
            };
        }

        private static double CalculateClosedPnL(DraftPosition match, double exitPrice)
        {
            if (match == null) return 0;
            int lotSize = match.lot_size > 0 ? match.lot_size : 1;
            double diff = string.Equals(match.Side, "BUY", StringComparison.OrdinalIgnoreCase)
                ? (exitPrice - match.EntryPrice)
                : (match.EntryPrice - exitPrice);
            return Math.Round(diff * match.Quantity * lotSize, 2);
        }

        private static double SafeParseDouble(string val)
        {
            if (string.IsNullOrEmpty(val)) return 0;
            double d = 0;
            double.TryParse(val, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out d);
            return d;
        }

        private static int SafeParseInt(string val)
        {
            if (string.IsNullOrEmpty(val)) return 0;
            int i = 0;
            int.TryParse(val, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out i);
            return i;
        }
    }
}
