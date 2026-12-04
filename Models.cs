using System;

namespace FyersDesktopApp
{
    public struct InstrumentToken
    {
        public string TradingSymbol;
        public string Name;
        public double Strike;
        public string Expiry;
        public string InstrumentType;
        public string Exchange;
        public int LotSize;
        public string FileType;
    }

    public class StrategyLeg
    {
        public double Strike { get; set; }
        public string InstrumentType { get; set; } // "CE" or "PE"
        public int Quantity { get; set; }         // Lots
        public int Side { get; set; }             // 1 = BUY, -1 = SELL
        public string Expiry { get; set; }         // yyyy-MM-dd
        public string TradingSymbol { get; set; }  // Fyers Trading Symbol
        public double EntryPrice { get; set; }    // Entry premium per unit
    }

    public class StrategyConfig
    {
        public string Side1 { get; set; }
        public int Qty1 { get; set; }
        public string Expiry1 { get; set; }

        public bool Active2 { get; set; }
        public string Side2 { get; set; }
        public int Qty2 { get; set; }
        public double Diff2 { get; set; }
        public string Expiry2 { get; set; }

        public bool Active3 { get; set; }
        public string Side3 { get; set; }
        public int Qty3 { get; set; }
        public double Diff3 { get; set; }
        public string Expiry3 { get; set; }

        public bool Active4 { get; set; }
        public string Side4 { get; set; }
        public int Qty4 { get; set; }
        public double Diff4 { get; set; }
        public string Expiry4 { get; set; }
    }

    public class Candle
    {
        public long Timestamp { get; set; }
        public DateTime Date { get; set; }
        public double Open { get; set; }
        public double High { get; set; }
        public double Low { get; set; }
        public double Close { get; set; }
        public int Volume { get; set; }
        public int OpenInterest { get; set; }
    }

    public class QuoteData
    {
        public double LastPrice { get; set; }
        public double NetChange { get; set; }
        public double NetChangePercent { get; set; }
        public double PreviousClose { get; set; }
    }

    public static class AppLogger
    {
        private static readonly System.Text.StringBuilder _logBuffer = new System.Text.StringBuilder();
        private static readonly object _lock = new object();
        public static event Action<string> OnLogAdded;

        public static void Log(string message)
        {
            if (message == null) return;
            string formatted = string.Format("[{0:yyyy-MM-dd HH:mm:ss}] {1}", DateTime.Now, message);
            lock (_lock)
            {
                _logBuffer.AppendLine(formatted);
            }
            var handler = OnLogAdded;
            if (handler != null)
            {
                handler(formatted + Environment.NewLine);
            }

            try
            {
                System.IO.File.AppendAllText(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "run_log.txt"), formatted + Environment.NewLine);
            }
            catch { }
        }

        public static string GetLogs()
        {
            lock (_lock)
            {
                return _logBuffer.ToString();
            }
        }

        public static void Clear()
        {
            lock (_lock)
            {
                _logBuffer.Clear();
            }
        }
    }

    public class ConsoleWriter : System.IO.TextWriter
    {
        private readonly Action<string> _logAction;
        private readonly System.Text.StringBuilder _currentLine = new System.Text.StringBuilder();

        public ConsoleWriter(Action<string> logAction)
        {
            _logAction = logAction;
        }

        public override System.Text.Encoding Encoding
        {
            get { return System.Text.Encoding.UTF8; }
        }

        public override void Write(char value)
        {
            if (value == '\n')
            {
                _logAction(_currentLine.ToString().TrimEnd('\r'));
                _currentLine.Clear();
            }
            else
            {
                _currentLine.Append(value);
            }
        }

        public override void Write(string value)
        {
            if (value != null)
            {
                _logAction(value.TrimEnd('\r', '\n'));
            }
        }

        public override void WriteLine(string value)
        {
            if (value != null)
            {
                _logAction(value);
            }
        }
    }

    public class OptionChainItem
    {
        public double StrikePrice { get; set; }
        public string OptionType { get; set; }
        public long Oi { get; set; }
        public double Ltp { get; set; }
        public string Symbol { get; set; }
    }
}
