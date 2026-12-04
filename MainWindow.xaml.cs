using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.IO;
using Microsoft.Web.WebView2.Core;
using ScottPlot;
using ScottPlot.WPF;

namespace FyersDesktopApp
{
    public partial class MainWindow : Window, INotifyPropertyChanged
    {
        private readonly FyersClient _fyersClient;
        private FyersWebSocket _webSocket;
        private readonly TradingData _tradingData;
        private AppSettings _settings;
        private bool _isSideBySide = false;

        private List<InstrumentToken> _allOptionTokens;
        private string _selectedExpiry;
        private string _lastLoadedUnderlying;
        private StrategyConfig _pendingWatchlistConfig = null;
        private double _pendingWatchlistBaseCe = 0;
        private double _pendingWatchlistBasePe = 0;
        private string _pendingWatchlistStrategyType = "all";
        private string _activeStrategyType = "all";
        private double _cashLtp = 0;
        private double _cashPrevClose = 0;
        private double _latestStraddlePrice = 120;

        private ObservableCollection<DraftPosition> _draftPositions;
        private ObservableCollection<DraftTradeGroup> _draftTradeGroups;
        private ObservableCollection<string> _availableTags;
        private ObservableCollection<ClosedTradeGroup> _closedTrades;
        private System.Collections.Generic.List<ClosedTradeGroup> _filteredClosedGroups;
        private bool _isUpdatingUnderlyingCombo = false;
        private double _totalMarginUsed;
        private double _totalPnL;
        private double _totalPnLPercent;
        private bool _isTotalPnLPositive;

        public ObservableCollection<DraftTradeGroup> DraftTradeGroups
        {
            get { return _draftTradeGroups; }
            set { _draftTradeGroups = value; OnMainWindowPropertyChanged(); }
        }

        public ObservableCollection<string> AvailableTags
        {
            get { return _availableTags; }
            set { _availableTags = value; OnMainWindowPropertyChanged(); }
        }

        public double TotalMarginUsed
        {
            get { return _totalMarginUsed; }
            set { _totalMarginUsed = value; OnMainWindowPropertyChanged(); }
        }

        public double TotalPnL
        {
            get { return _totalPnL; }
            set 
            { 
                _totalPnL = value; 
                OnMainWindowPropertyChanged(); 
                IsTotalPnLPositive = _totalPnL >= 0;
                RecalculateTotalPercent();
            }
        }

        public double TotalPnLPercent
        {
            get { return _totalPnLPercent; }
            set { _totalPnLPercent = value; OnMainWindowPropertyChanged(); }
        }

        public bool IsTotalPnLPositive
        {
            get { return _isTotalPnLPositive; }
            set { _isTotalPnLPositive = value; OnMainWindowPropertyChanged(); }
        }

        private void RecalculateTotalPercent()
        {
            if (TotalMarginUsed > 0)
            {
                TotalPnLPercent = Math.Round((TotalPnL / TotalMarginUsed) * 100, 2);
            }
            else
            {
                TotalPnLPercent = 0;
            }
        }

        private void OnMainWindowPropertyChanged([System.Runtime.CompilerServices.CallerMemberName] string name = null)
        {
            var handler = PropertyChanged;
            if (handler != null)
            {
                handler(this, new PropertyChangedEventArgs(name));
            }
        }
        private ObservableCollection<string> _tradesLog;
        private readonly DispatcherTimer _pingTimer;
        private readonly DispatcherTimer _liveQuotesTimer;
        private readonly DispatcherTimer _underlyingTimer;  // polls index LTP every 3s
        private readonly DispatcherTimer _candleCountdownTimer;

        private string _currentCeSymbol;
        private string _currentPeSymbol;
        private double _latestCeLtp = 0;
        private double _latestPeLtp = 0;
        private List<Candle> _currentCeCandles;
        private List<Candle> _currentPeCandles;
        private List<Candle> _currentStraddleCandles;
        private List<Candle> _currentVixCandles;
        private List<Candle> _currentUnderlyingCandles;
        private readonly Dictionary<string, List<Candle>> _underlyingCandlesByTf = new Dictionary<string, List<Candle>>(StringComparer.OrdinalIgnoreCase);
        private string _loadedUnderlyingSymbol = "";
        private string _currentIndexFutureSymbol = "";
        private long _latestIndexFutureVolume = -1;
        private string _currentUnderlyingTimeframe = "15";
        private double _latestVixLtp = 0;
        private double _latestUnderlyingLtp = 0;
        private long _lastUnderlyingCumulativeVolume = 0;

        private bool _strategyWebViewReady = false;
        private List<StrategyLeg> _activeStrategyLegs = new List<StrategyLeg>();
        private StrategyConfig _strategyConfig = null;
        private bool _isStrategyUserConfigured = false;
        private long? _activeStrategyEntryTime = null;
        private string _activeStrategyEntryTimeStr = null;
        private List<Candle> _lastCombinedCandles = null;
        private List<Candle> _lastCeCombinedCandles = null;
        private List<Candle> _lastPeCombinedCandles = null;
        private double _lastStrategyApiMargin = 0;
        private Dictionary<string, double> _strategyMarginCache = new Dictionary<string, double>();
        private double _loadedCombinedMargin = 0;
        private double _loadedCeMargin = 0;
        private double _loadedPeMargin = 0;
        private bool _isMarginLoaded = false;
        private System.Threading.CancellationTokenSource _marginLoadCts = null;
        private DispatcherTimer _boundaryTimer;
        private Dictionary<string, List<Candle>> _strategyLegCandles = new Dictionary<string, List<Candle>>();
        private List<string> _subscribedStrategySymbols = new List<string>();
        private bool _chartsWebViewInitialized = false;
        private bool _strategyWebViewInitialized = false;
        private bool _underlyingWebViewInitialized = false;
        private bool _underlyingWebViewReady = false;
        private System.Windows.Threading.DispatcherTimer _undRefreshTimer;
        private System.Threading.CancellationTokenSource _strategyChartCts = null;
        private System.Threading.CancellationTokenSource _mainChartCts = null;
        private Dictionary<string, List<CustomAvwapPoint>> _customAvwaps = new Dictionary<string, List<CustomAvwapPoint>>();
        private readonly string _customAvwapsFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "custom_avwaps.json");
        private readonly Dictionary<string, long> _lastCumulativeVolume = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, long> _lastCandleStart = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, double> _lastStrategyLtp = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _autoExitingGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private DateTime? _lastAutoDownloadDate = null;
        private DateTime? _lastKotakMasterDownloadDate = null;
        private bool _isBackgroundMasterDownloading = false;

        public class CustomAvwapPoint
        {
            public long Time { get; set; }
            public string Source { get; set; }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public MainWindow()
        {
            // Redirect standard output to our custom AppLogger
            Console.SetOut(new ConsoleWriter(msg => AppLogger.Log(msg)));

            InitializeComponent();
            DataContext = this;

            _fyersClient = new FyersClient();
            _tradingData = new TradingData();
            ChartStorageDb.InitializeDatabase();
            _settings = SettingsManager.Load();
            _fyersClient.AppId = !string.IsNullOrEmpty(_settings.AppId) ? _settings.AppId : (_settings.KotakConsumerKey ?? "");

            _allOptionTokens = new List<InstrumentToken>();
            _draftPositions = new ObservableCollection<DraftPosition>();
            _draftTradeGroups = new ObservableCollection<DraftTradeGroup>();
            _availableTags = new ObservableCollection<string>();
            _closedTrades = new ObservableCollection<ClosedTradeGroup>();
            _tradesLog = new ObservableCollection<string>();

            IcDraftTradeGroups.ItemsSource = _draftTradeGroups;
            IcClosedTradeGroups.ItemsSource = _closedTrades;

            // Set default date range for draft trades filtering (past 30 days)
            DpDraftFrom.SelectedDate = DateTime.Today.AddDays(-30);
            DpDraftTo.SelectedDate = DateTime.Today;

            DpAnalyticsFrom.SelectedDate = DateTime.Today.AddDays(-30);
            DpAnalyticsTo.SelectedDate = DateTime.Today;

            // Load Token
            _fyersClient.LoadToken();

            // Setup Websocket if Token exists
            var ignoredWs = InitializeWebSocketAsync();


            // Status bar ping simulator timer
            _pingTimer = new DispatcherTimer();
            _pingTimer.Interval = TimeSpan.FromSeconds(3);
            _pingTimer.Tick += PingTimer_Tick;
            _pingTimer.Start();

            // High-frequency live Quotes polling fallback timer (polls every 10 seconds ONLY when WebSocket is offline)
            _liveQuotesTimer = new DispatcherTimer();
            _liveQuotesTimer.Interval = TimeSpan.FromSeconds(10);
            _liveQuotesTimer.Tick += LiveQuotesTimer_Tick;
            _liveQuotesTimer.Start();

            // Underlying LTP fallback timer (polls every 30s ONLY when WebSocket is offline)
            _underlyingTimer = new DispatcherTimer();
            _underlyingTimer.Interval = TimeSpan.FromSeconds(30);
            _underlyingTimer.Tick += UnderlyingTimer_Tick;
            _underlyingTimer.Start();

            // Candle countdown timer (runs every second)
            _candleCountdownTimer = new DispatcherTimer();
            _candleCountdownTimer.Interval = TimeSpan.FromSeconds(1);
            _candleCountdownTimer.Tick += CandleCountdownTimer_Tick;
            _candleCountdownTimer.Start();

            // Populate Default Settings UI
            ApplySavedSettings();

            // Initialize Boundary-Aligned refresh timer
            SetupBoundaryTimer();

            LoadCustomAvwaps();

            _undRefreshTimer = new System.Windows.Threading.DispatcherTimer();
            _undRefreshTimer.Tick += UndRefreshTimer_Tick;

            // Load indices after window is fully loaded to ensure all visual elements
            // and items containers are fully realized before selection/data loads.
            this.Loaded += MainWindow_Loaded;
            this.Closing += (s, e) =>
            {
                try
                {
                    if (_underlyingWebViewReady && WebUnderlyingChart != null && WebUnderlyingChart.CoreWebView2 != null)
                    {
                        WebUnderlyingChart.CoreWebView2.ExecuteScriptAsync("if (typeof saveCurrentChartState === 'function') saveCurrentChartState();");
                    }
                }
                catch { }
            };
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            await InitializeWebViewsAsync();
            PopulateIndices();
            LoadOpenDraftTrades();

            // Kotak Neo runs in no-login mode using ConsumerKey from kotak_credentials.json / settings.json
            _fyersClient.LoadToken();
            if (string.IsNullOrWhiteSpace(_fyersClient.KotakConsumerKey))
            {
                MessageBox.Show(
                    "Kotak Neo Consumer Key is not configured.\n\nPlease paste your KotakConsumerKey into kotak_credentials.json (or Settings -> Kotak Neo Configuration) and restart or click 'Sync Kotak'.",
                    "Kotak Neo Credentials Required",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            else if (!_fyersClient.IsKotakInstrumentFileUpToDate())
            {
                await RunKotakInstrumentSyncAsync();
            }

            if (Environment.GetCommandLineArgs().Any(a => string.Equals(a, "--open-underlying", StringComparison.OrdinalIgnoreCase)))
            {
                if (TabMainCharts != null)
                {
                    TabMainCharts.SelectedIndex = 2;
                }
            }
        }

        private void ApplySavedSettings()
        {
            if (_availableTags == null) _availableTags = new ObservableCollection<string>();
            _availableTags.Clear();
            if (_settings.CustomTags != null && _settings.CustomTags.Count > 0)
            {
                foreach (var tag in _settings.CustomTags)
                {
                    _availableTags.Add(tag);
                }
            }
            else
            {
                var defaults = new System.Collections.Generic.List<string> { "Bullish", "Bearish", "Rangebound", "Hedging", "Intraday", "Positional" };
                foreach (var tag in defaults)
                {
                    _availableTags.Add(tag);
                }
            }

            ChkShowVwap.IsChecked = _settings.AvwapEnabled;
            ChkIndiaVix.IsChecked = _settings.VixEnabled;
            ChkHlAvwap.IsChecked = _settings.AnchoredEnabled;
            ChkMulti.IsChecked = _settings.MultiEnabled;
            ChkUnderlying.IsChecked = _settings.UnderlyingEnabled;
            ChkCePeLines.IsChecked = _settings.CePeOverlay;
            ChkOi.IsChecked = _settings.OiEnabled;
            TxtHistoryDays.Text = _settings.HistoryDays.ToString();

            // Initialize strategy indicator controls from settings
            if (CbStrategyIndicator != null)
            {
                string indicatorName = string.IsNullOrEmpty(_settings.StrategyIndicator) ? "none" : _settings.StrategyIndicator.ToLower();
                foreach (ComboBoxItem item in CbStrategyIndicator.Items)
                {
                    string itemText = item.Content.ToString();
                    string tagValue = "none";
                    if (itemText == "Donchian Channel") tagValue = "donchian";
                    else if (itemText == "SMA") tagValue = "sma";

                    if (tagValue == indicatorName)
                    {
                        CbStrategyIndicator.SelectedItem = item;
                        break;
                    }
                }
            }

            if (TbStrategyIndicatorPeriod != null)
            {
                TbStrategyIndicatorPeriod.Text = _settings.StrategyIndicatorPeriod > 0 ? _settings.StrategyIndicatorPeriod.ToString() : "20";
            }

            if (CbStrategyIndicatorSource != null)
            {
                string sourceName = string.IsNullOrEmpty(_settings.StrategyIndicatorSource) ? "ohlc" : _settings.StrategyIndicatorSource.ToLower();
                foreach (ComboBoxItem item in CbStrategyIndicatorSource.Items)
                {
                    if (item.Content.ToString().ToLower() == sourceName)
                    {
                        CbStrategyIndicatorSource.SelectedItem = item;
                        break;
                    }
                }
            }

            // Restore VWAP Mode selection
            if (CbVwapMode != null)
            {
                string mode = string.IsNullOrEmpty(_settings.AvwapMode) ? "Daily" : _settings.AvwapMode;
                foreach (ComboBoxItem item in CbVwapMode.Items)
                {
                    if (string.Equals(item.Content.ToString(), mode, StringComparison.OrdinalIgnoreCase))
                    {
                        CbVwapMode.SelectedItem = item;
                        break;
                    }
                }
            }

            DpStart.SelectedDate = DateTime.Today.AddDays(-_settings.HistoryDays);
            DpEnd.SelectedDate = DateTime.Today;

            ApplyTheme(_settings.Theme);

            // Apply font size globally — WPF's inherited property cascades to all child controls
            double fontSize = Math.Max(10, Math.Min(20, _settings.AppFontSize));
            System.Windows.Documents.TextElement.SetFontSize(this, fontSize);

            // Also sync font size inside the WebView2 HTML headers (CE/PE/Straddle strips)
            if (_webViewsReady && WebChartsDashboard != null && WebChartsDashboard.CoreWebView2 != null)
            {
                try
                {
                    string fontScript = string.Format("if(typeof setFontSize === 'function') setFontSize({0});", (int)fontSize);
                    WebChartsDashboard.CoreWebView2.ExecuteScriptAsync(fontScript);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[ERROR] Failed to apply font size to WebView2: " + ex.Message);
                }
            }

            if (_strategyWebViewReady && WebStrategyDashboard != null && WebStrategyDashboard.CoreWebView2 != null)
            {
                try
                {
                    string fontScript = string.Format("if(typeof setStrategyFontSize === 'function') setStrategyFontSize({0});", (int)fontSize);
                    WebStrategyDashboard.CoreWebView2.ExecuteScriptAsync(fontScript);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[ERROR] Failed to apply font size to WebStrategyDashboard: " + ex.Message);
                }
            }
        }

        private void ApplyTheme(string themeName)
        {
            if (string.IsNullOrEmpty(themeName)) themeName = "Dark";
            bool isLight = string.Equals(themeName, "Light", StringComparison.OrdinalIgnoreCase);

            // Define colors using fully qualified names to avoid ambiguity with ScottPlot.Color
            // Light mode uses a soft, warm, low-contrast palette to reduce eye strain
            var appBg      = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(isLight ? "#EEF0F4" : "#121212");  // soft blue-gray page bg
            var textFg     = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(isLight ? "#2C3444" : "#DDDDDD");  // soft dark slate (not harsh black)
            var panelBg    = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(isLight ? "#F5F6FA" : "#1E1E1F");  // near-white panel, slightly warm
            var controlBg  = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(isLight ? "#E3E6ED" : "#252526");  // soft gray for inputs/buttons
            var controlFg  = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(isLight ? "#1C2333" : "#FFFFFF");  // readable dark, not pure black
            var border     = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(isLight ? "#CDD1DA" : "#2D2D30");  // subtle border
            var textLabelFg= (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(isLight ? "#5C6880" : "#CCCCCC");  // muted secondary text
            var headerBg   = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(isLight ? "#DFE3EC" : "#1A1A1C");  // slightly darker header/toolbar
            var accentBg   = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(isLight ? "#1976D2" : "#007ACC");  // slightly richer blue accent
            // Info chip colors (used in strategy card Margin/MaxP/MaxL/BE chips)
            var chipBg     = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(isLight ? "#D8DDE8" : "#1A2535");  // soft blue-gray chip bg
            var chipLabelFg= (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(isLight ? "#6B7A90" : "#78909C");  // muted chip label
            var chipFg     = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(isLight ? "#2D3F55" : "#CFD8DC");  // readable chip value
            var warningFg  = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(isLight ? "#D84315" : "#FFD600");  // caution/highlight text fg

            // Apply to application resources globally so all windows inherit them
            Application.Current.Resources["AppBg"] = new SolidColorBrush(appBg);
            Application.Current.Resources["TextFg"] = new SolidColorBrush(textFg);
            Application.Current.Resources["PanelBg"] = new SolidColorBrush(panelBg);
            Application.Current.Resources["ControlBg"] = new SolidColorBrush(controlBg);
            Application.Current.Resources["ControlFg"] = new SolidColorBrush(controlFg);
            Application.Current.Resources["Border"] = new SolidColorBrush(border);
            Application.Current.Resources["TextLabelFg"] = new SolidColorBrush(textLabelFg);
            Application.Current.Resources["HeaderBg"] = new SolidColorBrush(headerBg);
            Application.Current.Resources["AccentBg"] = new SolidColorBrush(accentBg);
            Application.Current.Resources["ChipBg"] = new SolidColorBrush(chipBg);
            Application.Current.Resources["ChipLabelFg"] = new SolidColorBrush(chipLabelFg);
            Application.Current.Resources["ChipFg"] = new SolidColorBrush(chipFg);
            Application.Current.Resources["WarningFg"] = new SolidColorBrush(warningFg);

            // Refresh strike UI with correct theme backgrounds/foregrounds
            if (LbIndices != null && LbIndices.SelectedItem != null && expiry_combo != null && expiry_combo.SelectedItem != null)
            {
                string indexName = LbIndices.SelectedItem.ToString();
                string expiry = expiry_combo.SelectedItem.ToString();
                LoadStrikes(indexName, expiry);
            }

            // Sync with TradingView Lightweight Charts
            if (_webViewsReady && WebChartsDashboard != null && WebChartsDashboard.CoreWebView2 != null)
            {
                try
                {
                    string script = string.Format("setTheme('{0}');", themeName);
                    WebChartsDashboard.CoreWebView2.ExecuteScriptAsync(script);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[ERROR] Failed to send theme script to WebView2: " + ex.Message);
                }
            }

            if (_strategyWebViewReady && WebStrategyDashboard != null && WebStrategyDashboard.CoreWebView2 != null)
            {
                try
                {
                    string script = string.Format("setStrategyTheme('{0}');", themeName);
                    WebStrategyDashboard.CoreWebView2.ExecuteScriptAsync(script);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[ERROR] Failed to send theme script to WebStrategyDashboard: " + ex.Message);
                }
            }

            if (_underlyingWebViewReady && WebUnderlyingChart != null && WebUnderlyingChart.CoreWebView2 != null)
            {
                try
                {
                    string script = string.Format("setUnderlyingTheme('{0}');", themeName);
                    WebUnderlyingChart.CoreWebView2.ExecuteScriptAsync(script);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[ERROR] Failed to send theme script to WebUnderlyingChart: " + ex.Message);
                }
            }
        }

        private void PopulateIndices()
        {
            // 1. Load from local cache file (or fallback presets) instantly at startup
            LoadUnderlyingsFromFile();

            // 2. Launch background process to scrape fresh active underlyings from NSE asynchronously
            Task.Run(() => {
                try {
                    string pyScript = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "scrape_most_active_underlying.py");
                    if (File.Exists(pyScript)) {
                        var startInfo = new System.Diagnostics.ProcessStartInfo {
                            FileName = "python",
                            Arguments = "\"" + pyScript + "\"",
                            CreateNoWindow = true,
                            UseShellExecute = false,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true
                        };
                        using (var process = System.Diagnostics.Process.Start(startInfo)) {
                            if (process != null) {
                                process.WaitForExit(15000); // Wait up to 15 seconds for scraping
                            }
                        }
                        
                        // Reload underlyings from file in UI thread after scraper exits
                        Dispatcher.Invoke((Action)(() => {
                            LoadUnderlyingsFromFile();
                        }));
                    }
                } catch (Exception ex) {
                    Console.WriteLine("[ERROR] Failed to run scraping script: " + ex.Message);
                }
            });
        }

        private void LoadUnderlyingsFromFile()
        {
            var list = new List<string>();
            list.Add("NIFTY");  // NIFTY always #1
            list.Add("SENSEX"); // SENSEX always #2

            string filePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "most_active_underlyings.txt");
            try
            {
                if (File.Exists(filePath))
                {
                    var lines = File.ReadAllLines(filePath);
                    foreach (var line in lines)
                    {
                        string sym = line.Trim();
                        if (!string.IsNullOrEmpty(sym) &&
                            !string.Equals(sym, "NIFTY", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(sym, "SENSEX", StringComparison.OrdinalIgnoreCase) &&
                            !list.Contains(sym, StringComparer.OrdinalIgnoreCase))
                        {
                            list.Add(sym);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] Failed to read underlyings file: " + ex.Message);
            }

            // If only SENSEX was added (file empty or not found), try parsing from local CSV file directly in C# as a last-resort fallback
            if (list.Count == 1)
            {
                string csvPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fyers_instrument_token_file.csv");
                if (File.Exists(csvPath))
                {
                    try
                    {
                        var csvSymbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        using (var reader = new StreamReader(csvPath))
                        {
                            string header = reader.ReadLine();
                            if (header != null)
                            {
                                var headers = header.Split(',').Select(h => h.Trim().ToLower()).ToList();
                                int idxName = headers.IndexOf("name");
                                int idxFileType = headers.IndexOf("file_type");

                                if (idxName >= 0 && idxFileType >= 0)
                                {
                                    string line;
                                    while ((line = reader.ReadLine()) != null)
                                    {
                                        var parts = line.Split(',');
                                        if (parts.Length > idxName && parts.Length > idxFileType)
                                        {
                                            if (string.Equals(parts[idxFileType].Trim(), "fno", StringComparison.OrdinalIgnoreCase))
                                            {
                                                string name = parts[idxName].Trim();
                                                if (!string.IsNullOrEmpty(name))
                                                {
                                                    csvSymbols.Add(name);
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                        if (csvSymbols.Count > 0)
                        {
                            var sorted = csvSymbols.OrderBy(s => s).ToList();
                            foreach (var sym in sorted)
                            {
                                if (!string.Equals(sym, "SENSEX", StringComparison.OrdinalIgnoreCase))
                                {
                                    list.Add(sym);
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("[ERROR] Failed to parse local tokens CSV in C#: " + ex.Message);
                    }
                }
            }

            // If still only SENSEX is present, fall back to default benchmark indices
            if (list.Count == 1)
            {
                list.AddRange(new[] { "NIFTY", "BANKNIFTY", "FINNIFTY", "MIDCPNIFTY", "BANKEX" });
            }

            // Bind to UI
            string previousSelection = LbIndices.SelectedItem != null ? LbIndices.SelectedItem.ToString() : null;
            
            // Unsubscribe selection event during re-population to avoid redundant triggers
            LbIndices.SelectionChanged -= LbIndices_SelectionChanged;
            
            LbIndices.ItemsSource = list;
            
            // Restore selection if possible, otherwise prefer NIFTY, then first item
            if (previousSelection != null && list.Contains(previousSelection))
            {
                LbIndices.SelectedItem = previousSelection;
            }
            else if (list.Contains("NIFTY"))
            {
                LbIndices.SelectedItem = "NIFTY";
            }
            else
            {
                LbIndices.SelectedIndex = 0;
            }

            bool selectionChanged = (previousSelection != (LbIndices.SelectedItem != null ? LbIndices.SelectedItem.ToString() : null));
            
            LbIndices.SelectionChanged += LbIndices_SelectionChanged;

            // Manually trigger the selection change to load charts, strikes and expiry for startup
            if (selectionChanged || previousSelection == null)
            {
                if (LbIndices.SelectedItem != null)
                {
                    LbIndices_SelectionChanged(LbIndices, null);
                }
            }
        }

        private async Task EnsureWebViewInitializedAsync(string name)
        {
            if (name == "charts")
            {
                if (WebChartsDashboard == null) return;
                if (!_chartsWebViewInitialized)
                {
                    _chartsWebViewInitialized = true;
                    try
                    {
                        string htmlPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "chart.html");
                        Console.WriteLine("[DIAG] EnsureWebViewInitializedAsync: Checking chart.html path=" + htmlPath);
                        if (File.Exists(htmlPath))
                        {
                            var uri = new Uri(htmlPath);
                            Console.WriteLine("[DIAG] EnsureWebViewInitializedAsync: WebChartsDashboard.EnsureCoreWebView2Async starting...");
                            await WebChartsDashboard.EnsureCoreWebView2Async(null);
                            Console.WriteLine("[DIAG] EnsureWebViewInitializedAsync: WebChartsDashboard.EnsureCoreWebView2Async completed.");
                            ConfigureWebViewSettings(WebChartsDashboard.CoreWebView2);
                            WebChartsDashboard.WebMessageReceived += WebChartsDashboard_WebMessageReceived;
                            WebChartsDashboard.NavigationCompleted += (s, e) => {
                                if (e.IsSuccess && _settings != null) {
                                    try {
                                        string script = string.Format("setTheme('{0}');", _settings.Theme);
                                        WebChartsDashboard.CoreWebView2.ExecuteScriptAsync(script);
                                    } catch {}
                                    try {
                                        string layoutScript = string.Format("if(typeof setLayout === 'function') setLayout('{0}');", _isSideBySide ? "side-by-side" : "vertical");
                                        WebChartsDashboard.CoreWebView2.ExecuteScriptAsync(layoutScript);
                                    } catch {}
                                    RefreshChartsAsync();
                                }
                            };
                            WebChartsDashboard.Source = uri;
                            _webViewsReady = true;
                        }
                    }
                    catch (Exception ex)
                    {
                        _chartsWebViewInitialized = false;
                        Console.WriteLine("[ERROR] WebChartsDashboard WebView2 initialization failed: " + ex.Message);
                    }
                }
                else
                {
                    while (!_webViewsReady && _chartsWebViewInitialized)
                    {
                        await Task.Delay(50);
                    }
                }
            }
            else if (name == "strategy")
            {
                if (WebStrategyDashboard == null) return;
                if (!_strategyWebViewInitialized)
                {
                    _strategyWebViewInitialized = true;
                    try
                    {
                        string strategyHtmlPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "strategy.html");
                        Console.WriteLine("[DIAG] EnsureWebViewInitializedAsync: Checking strategy.html path=" + strategyHtmlPath);
                        if (File.Exists(strategyHtmlPath))
                        {
                            var strategyUri = new Uri(strategyHtmlPath);
                            Console.WriteLine("[DIAG] EnsureWebViewInitializedAsync: WebStrategyDashboard.EnsureCoreWebView2Async starting...");
                            await WebStrategyDashboard.EnsureCoreWebView2Async(null);
                            Console.WriteLine("[DIAG] EnsureWebViewInitializedAsync: WebStrategyDashboard.EnsureCoreWebView2Async completed.");
                            ConfigureWebViewSettings(WebStrategyDashboard.CoreWebView2);
                            WebStrategyDashboard.WebMessageReceived += WebStrategyDashboard_WebMessageReceived;
                            WebStrategyDashboard.NavigationCompleted += (s, e) => {
                                if (e.IsSuccess && _settings != null) {
                                    try {
                                        string script = string.Format("setStrategyTheme('{0}');", _settings.Theme);
                                        WebStrategyDashboard.CoreWebView2.ExecuteScriptAsync(script);
                                    } catch {}
                                    try {
                                        string layoutScript = string.Format("if(typeof setLayout === 'function') setLayout('{0}');", _isSideBySide ? "side-by-side" : "vertical");
                                        WebStrategyDashboard.CoreWebView2.ExecuteScriptAsync(layoutScript);
                                    } catch {}
                                    try {
                                        Dispatcher.Invoke(() => {
                                            SyncStrategyIndicatorToWebView();
                                        });
                                    } catch {}
                                    RefreshStrategyChartsAsync();
                                }
                            };
                            WebStrategyDashboard.Source = strategyUri;
                            _strategyWebViewReady = true;
                        }
                    }
                    catch (Exception ex)
                    {
                        _strategyWebViewInitialized = false;
                        Console.WriteLine("[ERROR] WebStrategyDashboard WebView2 initialization failed: " + ex.Message);
                    }
                }
                else
                {
                    while (!_strategyWebViewReady && _strategyWebViewInitialized)
                    {
                        await Task.Delay(50);
                    }
                }
            }
            else if (name == "underlying")
            {
                if (WebUnderlyingChart == null) return;
                if (!_underlyingWebViewInitialized)
                {
                    _underlyingWebViewInitialized = true;
                    try
                    {
                        string underlyingHtmlPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "underlying.html");
                        Console.WriteLine("[DIAG] EnsureWebViewInitializedAsync: Checking underlying.html path=" + underlyingHtmlPath);
                        if (File.Exists(underlyingHtmlPath))
                        {
                            var underlyingUri = new Uri(underlyingHtmlPath);
                            Console.WriteLine("[DIAG] EnsureWebViewInitializedAsync: WebUnderlyingChart.EnsureCoreWebView2Async starting...");
                            await WebUnderlyingChart.EnsureCoreWebView2Async(null);
                            Console.WriteLine("[DIAG] EnsureWebViewInitializedAsync: WebUnderlyingChart.EnsureCoreWebView2Async completed.");
                            ConfigureWebViewSettings(WebUnderlyingChart.CoreWebView2);

                            // Setup Virtual Host Mapping for TradingView Advanced Charting Library
                            try
                            {
                                WebUnderlyingChart.CoreWebView2.SetVirtualHostNameToFolderMapping(
                                    "hedgerapp.local",
                                    AppDomain.CurrentDomain.BaseDirectory,
                                    CoreWebView2HostResourceAccessKind.Allow);
                                Console.WriteLine("[INFO] Mapped hedgerapp.local to: " + AppDomain.CurrentDomain.BaseDirectory);
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine("[WARNING] SetVirtualHostNameToFolderMapping failed: " + ex.Message);
                            }

                            // Preload persisted tool settings & initial chart layout state from SQLite
                            try
                            {
                                var allSettings = ChartStorageDb.GetAllChartSettings();
                                string initSym = LbIndices != null && LbIndices.SelectedItem != null ? LbIndices.SelectedItem.ToString() : "NIFTY";
                                string chartState = ChartStorageDb.GetChartState(initSym);
                                string settingsJson = Newtonsoft.Json.JsonConvert.SerializeObject(allSettings);
                                string stateJsonLiteral = string.IsNullOrEmpty(chartState) ? "null" : Newtonsoft.Json.JsonConvert.SerializeObject(chartState);

                                string preloadScript = string.Format(
                                    "window.__INITIAL_CHART_SETTINGS__ = {0};\nwindow.__INITIAL_CHART_STATE__ = {1};\nwindow.__INITIAL_SYMBOL__ = \"{2}\";",
                                    settingsJson,
                                    stateJsonLiteral,
                                    initSym
                                );
                                await WebUnderlyingChart.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(preloadScript);
                                Console.WriteLine(string.Format("[INFO] Underlying Chart: Preloaded {0} settings and state for {1}", allSettings.Count, initSym));
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine("[WARNING] Failed to preload underlying chart state: " + ex.Message);
                            }

                            WebUnderlyingChart.WebMessageReceived += WebUnderlyingChart_WebMessageReceived;
                            WebUnderlyingChart.NavigationCompleted += (s, e) => {
                                AppLogger.Log(string.Format("WebUnderlyingChart NavigationCompleted Success={0}, Status={1}", e.IsSuccess, e.WebErrorStatus));
                                if (e.IsSuccess && _settings != null) {
                                    _underlyingWebViewReady = true;
                                    try {
                                        string script = string.Format("setUnderlyingTheme('{0}');", _settings.Theme);
                                        WebUnderlyingChart.CoreWebView2.ExecuteScriptAsync(script);
                                    } catch {}
                                    RefreshUnderlyingChartAsync();
                                }
                            };

                            try
                            {
                                WebUnderlyingChart.CoreWebView2.Navigate("https://hedgerapp.local/underlying.html");
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine("[WARNING] Virtual host navigation failed: " + ex.Message + ", falling back to file:// URI.");
                                WebUnderlyingChart.CoreWebView2.Navigate(underlyingUri.ToString());
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        _underlyingWebViewInitialized = false;
                        Console.WriteLine("[ERROR] WebUnderlyingChart WebView2 initialization failed: " + ex.Message);
                    }
                }
                else
                {
                    while (!_underlyingWebViewReady && _underlyingWebViewInitialized)
                    {
                        await Task.Delay(50);
                    }
                }
            }
        }

        private bool _webViewsReady = false;
        private async Task InitializeWebViewsAsync()
        {
            await EnsureWebViewInitializedAsync("charts");
        }

        private void ConfigureWebViewSettings(CoreWebView2 core)
        {
            if (core != null)
            {
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = true;
            }
        }

        private void WebSocket_OnLtpUpdate(object sender, LtpUpdateEventArgs e)
        {
            Dispatcher.Invoke((Action)(() =>
            {
                string selectedIndex = LbIndices.SelectedItem != null ? LbIndices.SelectedItem.ToString() : null;
                if (selectedIndex == null) return;
                string underlyingFyersSymbol = GetIndexFyersSymbol(selectedIndex);

                // Update Underlying Quote Panel
                if (e.Symbol == underlyingFyersSymbol && e.LastPrice > 0)
                {
                    UpdateUnderlyingDisplay(e.LastPrice, _cashPrevClose);
                    _latestUnderlyingLtp = e.LastPrice;

                    // Push live tick updates for underlying to straddle and CE charts
                    if (ChkUnderlying.IsChecked == true)
                    {
                        UpdateIndicatorLiveTick("straddle");
                        UpdateIndicatorLiveTick("ce");
                    }
                    UpdateStrategyPayoffSpot(e.LastPrice);
                    long volToUse = FyersClient.IsIndexSymbol(underlyingFyersSymbol) ? _latestIndexFutureVolume : e.Volume;
                    UpdateUnderlyingLiveTick(e.LastPrice, volToUse, e.Symbol);
                }

                if (!string.IsNullOrEmpty(_currentIndexFutureSymbol) &&
                    string.Equals(e.Symbol, _currentIndexFutureSymbol, StringComparison.OrdinalIgnoreCase) &&
                    e.Volume > 0)
                {
                    _latestIndexFutureVolume = e.Volume;
                    if (_latestUnderlyingLtp > 0)
                    {
                        UpdateUnderlyingLiveTick(_latestUnderlyingLtp, _latestIndexFutureVolume, underlyingFyersSymbol);
                    }
                }

                if (e.Symbol == "NSE:INDIAVIX-INDEX" && e.LastPrice > 0)
                {
                    _latestVixLtp = e.LastPrice;

                    // Push live tick updates for VIX to straddle and PE charts
                    if (ChkIndiaVix.IsChecked == true)
                    {
                        UpdateIndicatorLiveTick("straddle");
                        UpdateIndicatorLiveTick("pe");
                    }
                }

                // Update open draft positions LTP and Live PnL
                bool anyUpdated = false;
                foreach (var pos in _draftPositions)
                {
                    if (pos.Status == "OPEN" && string.Equals(pos.fyers_trading_symbol, e.Symbol, StringComparison.OrdinalIgnoreCase))
                    {
                        pos.Ltp = e.LastPrice;
                        pos.PnL = CalculateLegPnL(pos);
                        anyUpdated = true;
                    }
                    else if (pos.Status == "OPEN" && pos.fyers_trading_symbol != null && pos.fyers_trading_symbol.EndsWith("_STRADDLE"))
                    {
                        // Dynamic real-time Straddle LTP and PnL updates
                        double ceLtp = _latestCeLtp;
                        double peLtp = _latestPeLtp;
                        if (ceLtp > 0 && peLtp > 0)
                        {
                            pos.Ltp = ceLtp + peLtp;
                            pos.PnL = CalculateLegPnL(pos);
                            anyUpdated = true;
                        }
                    }
                }

                if (anyUpdated)
                {
                    RecalculateStrategyLtps();
                }

                // Options real-time tick chart updating
                if (e.Symbol == _currentCeSymbol)
                {
                    _latestCeLtp = e.LastPrice;
                    UpdateLiveTickInChart("ce", _currentCeCandles, _latestCeLtp, "CE", e.Volume, e.Symbol);
                    UpdateLiveTickInChart("straddle", _currentStraddleCandles, _latestCeLtp + _latestPeLtp, "STRADDLE");
                }
                else if (e.Symbol == _currentPeSymbol)
                {
                    _latestPeLtp = e.LastPrice;
                    UpdateLiveTickInChart("pe", _currentPeCandles, _latestPeLtp, "PE", e.Volume, e.Symbol);
                    UpdateLiveTickInChart("straddle", _currentStraddleCandles, _latestCeLtp + _latestPeLtp, "STRADDLE");
                }

                // Strategy legs real-time tick chart updating
                if (_strategyLegCandles != null && _strategyLegCandles.ContainsKey(e.Symbol))
                {
                    UpdateStrategyLegLiveTick(e.Symbol, e.LastPrice, e.Volume);
                }
            }));
        }

        private async void UpdateIndicatorLiveTick(string key)
        {
            if (!_webViewsReady || WebChartsDashboard == null || WebChartsDashboard.CoreWebView2 == null) return;

            try
            {
                long tickTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 19800;

                // Resolve Resolution in minutes to align ticks to the current candle start
                long resolutionMinutes = 15;
                if (CbResolution != null)
                {
                    ComboBoxItem item = CbResolution.SelectedItem as ComboBoxItem;
                    if (item != null)
                    {
                        string resText = item.Content != null ? item.Content.ToString() : null;
                        if (resText != null)
                        {
                            if (resText.EndsWith("m")) resText = resText.Substring(0, resText.Length - 1);
                            long.TryParse(resText, out resolutionMinutes);
                        }
                    }
                }
                if (resolutionMinutes <= 0) resolutionMinutes = 15;

                long intervalSeconds = resolutionMinutes * 60;
                long candleStart = tickTimestamp - (tickTimestamp % intervalSeconds);

                object vixTick = null;
                bool showVix = ChkIndiaVix.IsChecked == true && _latestVixLtp > 0 && (key == "straddle" || key == "pe");
                if (showVix)
                {
                    vixTick = new { time = candleStart, value = _latestVixLtp };
                }

                object underlyingTick = null;
                bool showUnderlying = ChkUnderlying.IsChecked == true && _latestUnderlyingLtp > 0 && (key == "straddle" || key == "ce");
                if (showUnderlying)
                {
                    underlyingTick = new { time = candleStart, value = _latestUnderlyingLtp };
                }

                var tickPayload = new {
                    showVix = showVix,
                    vixTick = vixTick,
                    showUnderlying = showUnderlying,
                    underlyingTick = underlyingTick,
                    showCePeLines = ChkCePeLines.IsChecked == true,
                    showOi = ChkOi.IsChecked == true
                };

                string json = Newtonsoft.Json.JsonConvert.SerializeObject(tickPayload);
                string script = string.Format("updateLiveTick('{0}', {1});", key, json);
                await WebChartsDashboard.CoreWebView2.ExecuteScriptAsync(script);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] UpdateIndicatorLiveTick failed for " + key + ": " + ex.Message);
            }
        }

        private async void UpdateLiveTickInChart(string key, List<Candle> candlesList, double newLtp, string seriesType, long cumulativeVolume = -1, string symbol = null)
        {
            if (!_webViewsReady || WebChartsDashboard == null || WebChartsDashboard.CoreWebView2 == null) return;
            if (candlesList == null || candlesList.Count == 0) return;

            try
            {
                // 1. Calculate Tick Time in IST shifted format (GMT+5:30)
                long tickTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 19800;

                // 2. Resolve Resolution in minutes
                long resolutionMinutes = 15;
                if (CbResolution.SelectedItem is ComboBoxItem)
                {
                    string resText = (CbResolution.SelectedItem as ComboBoxItem).Content.ToString();
                    if (resText.EndsWith("m")) resText = resText.Substring(0, resText.Length - 1);
                    long.TryParse(resText, out resolutionMinutes);
                }
                if (resolutionMinutes <= 0) resolutionMinutes = 15;

                long intervalSeconds = resolutionMinutes * 60;
                long candleStart = tickTimestamp - (tickTimestamp % intervalSeconds);

                var lastCandle = candlesList.Last();
                bool isNewCandle = candleStart > lastCandle.Timestamp;

                if (isNewCandle)
                {
                    var newCandle = new Candle
                    {
                        Timestamp = candleStart,
                        Date = DateTime.Now,
                        Open = newLtp,
                        High = newLtp,
                        Low = newLtp,
                        Close = newLtp,
                        Volume = 0,
                        OpenInterest = 0
                    };
                    candlesList.Add(newCandle);
                }
                else
                {
                    lastCandle.Close = newLtp;
                    if (newLtp > lastCandle.High) lastCandle.High = newLtp;
                    if (newLtp < lastCandle.Low) lastCandle.Low = newLtp;
                }

                var activeCandle = candlesList.Last();

                // Update Volume
                if (string.Equals(key, "straddle", StringComparison.OrdinalIgnoreCase))
                {
                    if (_currentCeCandles != null && _currentCeCandles.Count > 0 && _currentPeCandles != null && _currentPeCandles.Count > 0)
                    {
                        activeCandle.Volume = _currentCeCandles.Last().Volume + _currentPeCandles.Last().Volume;
                    }
                }
                else if (cumulativeVolume >= 0 && !string.IsNullOrEmpty(symbol))
                {
                    long prevVol = 0;
                    if (_lastCumulativeVolume.TryGetValue(symbol, out prevVol))
                    {
                        long delta = cumulativeVolume - prevVol;
                        if (delta > 0)
                        {
                            activeCandle.Volume += (int)delta;
                            _lastCumulativeVolume[symbol] = cumulativeVolume;
                        }
                        else if (cumulativeVolume < prevVol)
                        {
                            _lastCumulativeVolume[symbol] = cumulativeVolume;
                        }
                    }
                    else
                    {
                        _lastCumulativeVolume[symbol] = cumulativeVolume;
                    }
                }

                // Recalculate Indicators for the active candle
                object vwapTick = null;
                if (ChkShowVwap.IsChecked == true)
                {
                    var vwapValues = TradingData.CalculateDailyVWAP(candlesList);
                    if (vwapValues.Count > 0)
                    {
                        vwapTick = new { time = activeCandle.Timestamp, value = vwapValues.Last() };
                    }
                }

                var dynamicTicks = new List<object>();
                if (ChkHlAvwap.IsChecked == true)
                {
                    string vwapMode = "Daily";
                    if (CbVwapMode != null && CbVwapMode.SelectedItem != null)
                    {
                        var item = CbVwapMode.SelectedItem as ComboBoxItem;
                        if (item != null)
                        {
                            vwapMode = item.Content.ToString();
                        }
                    }
                    List<TradingData.AvwapLine> avwapLines = null;
                    bool isCustomAvwapMode = string.Equals(vwapMode, "underlying_avwap", StringComparison.OrdinalIgnoreCase);
                    if (isCustomAvwapMode)
                    {
                        avwapLines = new List<TradingData.AvwapLine>();
                        if ((string.Equals(key, "ce", StringComparison.OrdinalIgnoreCase) || string.Equals(key, "pe", StringComparison.OrdinalIgnoreCase)) && LbIndices.SelectedItem != null)
                        {
                            string indexName = LbIndices.SelectedItem.ToString();
                            List<CustomAvwapPoint> pts = null;
                            if (_customAvwaps.TryGetValue(indexName, out pts) && pts != null)
                            {
                                foreach (var p in pts)
                                {
                                    int anchorIdx = -1;
                                    for (int i = 0; i < candlesList.Count; i++)
                                    {
                                        if (candlesList[i].Timestamp >= p.Time)
                                        {
                                            anchorIdx = i;
                                            break;
                                        }
                                    }

                                    if (anchorIdx != -1)
                                    {
                                        var values = new List<double>();
                                        var timestamps = new List<long>();
                                        double cumPV = 0;
                                        double cumVol = 0;
                                        for (int i = anchorIdx; i < candlesList.Count; i++)
                                        {
                                            var c = candlesList[i];
                                            double price = c.High; // Source as high
                                            cumPV += price * c.Volume;
                                            cumVol += c.Volume;
                                            double av = cumVol > 0 ? cumPV / cumVol : c.Close;
                                            values.Add(av);
                                            timestamps.Add(c.Timestamp);
                                        }

                                        avwapLines.Add(new TradingData.AvwapLine
                                        {
                                            AnchorIndex = anchorIdx,
                                            AnchorTime = candlesList[anchorIdx].Timestamp,
                                            AnchorType = "HIGH",
                                            IsBroken = false,
                                            Values = values,
                                            Timestamps = timestamps
                                        });
                                    }
                                }
                            }
                        }
                    }
                    else
                    {
                        avwapLines = TradingData.CalculateAVWAPLines(candlesList, vwapMode, string.Equals(key, "straddle", StringComparison.OrdinalIgnoreCase));
                    }
                    foreach (var line in avwapLines)
                    {
                        if (!line.IsBroken && line.Values.Count > 0)
                        {
                            dynamicTicks.Add(new {
                                anchorIndex = line.AnchorIndex,
                                time = activeCandle.Timestamp,
                                value = line.Values[line.Values.Count - 1]
                            });
                        }
                    }
                }

                object ceTick = null;
                object peTick = null;
                if (key == "straddle" && ChkCePeLines.IsChecked == true)
                {
                    if (_currentCeCandles != null && _currentCeCandles.Count > 0)
                    {
                        ceTick = new { time = activeCandle.Timestamp, value = _currentCeCandles.Last().Close };
                    }
                    if (_currentPeCandles != null && _currentPeCandles.Count > 0)
                    {
                        peTick = new { time = activeCandle.Timestamp, value = _currentPeCandles.Last().Close };
                    }
                }

                object vixTick = null;
                bool showVix = ChkIndiaVix.IsChecked == true && _latestVixLtp > 0 && (key == "straddle" || key == "pe");
                if (showVix)
                {
                    vixTick = new { time = activeCandle.Timestamp, value = _latestVixLtp };
                }

                object underlyingTick = null;
                bool showUnderlying = ChkUnderlying.IsChecked == true && _latestUnderlyingLtp > 0 && (key == "straddle" || key == "ce");
                if (showUnderlying)
                {
                    underlyingTick = new { time = activeCandle.Timestamp, value = _latestUnderlyingLtp };
                }

                // 3. Serialize live tick payload
                var tickPayload = new {
                    candle = new {
                        time = activeCandle.Timestamp,
                        open = activeCandle.Open,
                        high = activeCandle.High,
                        low = activeCandle.Low,
                        close = activeCandle.Close,
                        volume = activeCandle.Volume
                    },
                    vwap = vwapTick,
                    dynamicTicks = dynamicTicks,
                    showCePeLines = ChkCePeLines.IsChecked == true,
                    ceTick = ceTick,
                    peTick = peTick,
                    showOi = ChkOi.IsChecked == true,
                    oiTick = new { time = activeCandle.Timestamp, value = activeCandle.OpenInterest },
                    showVix = showVix,
                    vixTick = vixTick,
                    showUnderlying = showUnderlying,
                    underlyingTick = underlyingTick
                };

                string json = Newtonsoft.Json.JsonConvert.SerializeObject(tickPayload);
                string script = string.Format("updateLiveTick('{0}', {1});", key, json);
                await WebChartsDashboard.CoreWebView2.ExecuteScriptAsync(script);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] UpdateLiveTick failed for " + seriesType + ": " + ex.Message);
            }
        }

        private void PingTimer_Tick(object sender, EventArgs e)
        {
            // Simulate WebSocket ping indicator
            var rnd = new Random();
            int ms = rnd.Next(40, 65);
            string wsState = (_webSocket != null && _webSocket.IsConnected) ? "Alive" : "Offline";
            TbStatusRight.Text = string.Format("WebSocket Status: {0} | Ping: {1} ms", wsState, ms);
        }

        private bool _isPollingLiveQuotes = false;
        private async void LiveQuotesTimer_Tick(object sender, EventArgs e)
        {
            if (_isPollingLiveQuotes) return;
            if (_fyersClient.IsDailyPlanLimitReached) return;
            if (string.IsNullOrEmpty(_currentCeSymbol) && string.IsNullOrEmpty(_currentPeSymbol)) return;

            // Only poll if WebSocket is NOT connected (robust auto-fallback mode)
            if (_webSocket != null && _webSocket.IsConnected) return;

            _isPollingLiveQuotes = true;
            try
            {
                var symbols = new List<string>();
                if (!string.IsNullOrEmpty(_currentCeSymbol)) symbols.Add(_currentCeSymbol);
                if (!string.IsNullOrEmpty(_currentPeSymbol)) symbols.Add(_currentPeSymbol);

                // Also include the underlying index in fallback poll
                string selectedIndex = LbIndices.SelectedItem != null ? LbIndices.SelectedItem.ToString() : null;
                string underlyingSymbol = selectedIndex != null ? GetIndexFyersSymbol(selectedIndex) : null;
                if (!string.IsNullOrEmpty(underlyingSymbol)) symbols.Add(underlyingSymbol);

                // Include India VIX in fallback poll if checked
                if (ChkIndiaVix.IsChecked == true)
                {
                    symbols.Add("NSE:INDIAVIX-INDEX");
                }

                if (symbols.Count == 0) return;

                var quotes = await _fyersClient.GetQuotesAsync(symbols);
                if (quotes == null) return;

                double cePrice = 0;
                double pePrice = 0;
                bool updated = false;

                QuoteData ceQuote;
                if (!string.IsNullOrEmpty(_currentCeSymbol) && quotes.TryGetValue(_currentCeSymbol, out ceQuote))
                {
                    cePrice = ceQuote.LastPrice;
                    _latestCeLtp = cePrice;
                    updated = true;
                }

                QuoteData peQuote;
                if (!string.IsNullOrEmpty(_currentPeSymbol) && quotes.TryGetValue(_currentPeSymbol, out peQuote))
                {
                    pePrice = peQuote.LastPrice;
                    _latestPeLtp = pePrice;
                    updated = true;
                }

                // Update underlying price display from REST fallback
                QuoteData undQuote;
                if (!string.IsNullOrEmpty(underlyingSymbol) && quotes.TryGetValue(underlyingSymbol, out undQuote) && undQuote.LastPrice > 0)
                {
                    UpdateUnderlyingDisplay(undQuote.LastPrice, undQuote.PreviousClose);
                    _latestUnderlyingLtp = undQuote.LastPrice;
                }

                // Update VIX price display from REST fallback
                QuoteData vixQuote;
                if (quotes.TryGetValue("NSE:INDIAVIX-INDEX", out vixQuote) && vixQuote.LastPrice > 0)
                {
                    _latestVixLtp = vixQuote.LastPrice;
                }

                if (updated)
                {
                    if (!string.IsNullOrEmpty(_currentCeSymbol) && cePrice > 0)
                    {
                        UpdateLiveTickInChart("ce", _currentCeCandles, cePrice, "CE");
                    }
                    if (!string.IsNullOrEmpty(_currentPeSymbol) && pePrice > 0)
                    {
                        UpdateLiveTickInChart("pe", _currentPeCandles, pePrice, "PE");
                    }
                    if (cePrice > 0 || pePrice > 0)
                    {
                        double straddlePrice = (cePrice > 0 ? cePrice : _latestCeLtp) + (pePrice > 0 ? pePrice : _latestPeLtp);
                        UpdateLiveTickInChart("straddle", _currentStraddleCandles, straddlePrice, "STRADDLE");
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] Live quotes fallback polling failed: " + ex.Message);
            }
            finally
            {
                _isPollingLiveQuotes = false;
            }
        }

        private bool _isPollingUnderlying = false;
        private async void UnderlyingTimer_Tick(object sender, EventArgs e)
        {
            if (_isPollingUnderlying) return;
            if (_fyersClient.IsDailyPlanLimitReached) return;
            if (string.IsNullOrEmpty(_fyersClient.AccessToken)) return;

            // Primary data comes from WebSocket; only poll REST Quotes as fallback when WS is offline
            if (_webSocket != null && _webSocket.IsConnected) return;

            string selectedIndex = LbIndices.SelectedItem != null ? LbIndices.SelectedItem.ToString() : null;
            if (selectedIndex == null) return;

            string underlyingSymbol = GetIndexFyersSymbol(selectedIndex);

            _isPollingUnderlying = true;
            try
            {
                var quotes = await _fyersClient.GetQuotesAsync(new[] { underlyingSymbol });
                if (quotes == null) return;

                QuoteData undQuote;
                if (quotes.TryGetValue(underlyingSymbol, out undQuote) && undQuote.LastPrice > 0)
                {
                    UpdateUnderlyingDisplay(undQuote.LastPrice, undQuote.PreviousClose);
                    _latestUnderlyingLtp = undQuote.LastPrice;
                    UpdateUnderlyingLiveTick(undQuote.LastPrice);
                }
            }
            catch { /* silently ignore fallback error */ }
            finally
            {
                _isPollingUnderlying = false;
            }
        }

        private bool _fetchingPrevClose = false;
        private async void FetchPrevCloseFallbackAsync(string symbol)
        {
            if (_fetchingPrevClose) return;
            _fetchingPrevClose = true;
            try
            {
                var quotes = await _fyersClient.GetQuotesAsync(new[] { symbol });
                QuoteData quote;
                if (quotes != null && quotes.TryGetValue(symbol, out quote))
                {
                    double prev = quote.PreviousClose;
                    if (prev <= 0 && quote.LastPrice > 0)
                    {
                        prev = quote.LastPrice - quote.NetChange;
                    }
                    if (prev > 0)
                    {
                        _cashPrevClose = prev;
                        Dispatcher.Invoke(() => {
                            UpdateUnderlyingDisplay(_cashLtp, _cashPrevClose);
                        });
                    }
                }
            }
            catch { }
            finally
            {
                _fetchingPrevClose = false;
            }
        }

        // Central helper to update the underlying price + change display
        private void UpdateUnderlyingDisplay(double ltp, double prevClose)
        {
            _cashLtp = ltp;
            if (prevClose > 0) _cashPrevClose = prevClose;

            TbUnderlyingPrice.Text = ltp.ToString("N2");

            if (_cashPrevClose <= 0 && ltp > 0)
            {
                string selectedIndex = LbIndices.SelectedItem != null ? LbIndices.SelectedItem.ToString() : null;
                if (selectedIndex != null)
                {
                    string symbol = GetIndexFyersSymbol(selectedIndex);
                    FetchPrevCloseFallbackAsync(symbol);
                }
            }

            if (_cashPrevClose > 0 && ltp > 0)
            {
                double diff = ltp - _cashPrevClose;
                double pct  = (diff / _cashPrevClose) * 100.0;
                string sign = diff >= 0 ? "+" : "";
                TbUnderlyingChange.Text = string.Format("{0}{1:N2} ({2}{3:N2}%)", sign, diff, sign, pct);
                TbUnderlyingChange.Foreground = diff >= 0
                    ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(0, 230, 118))
                    : new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 82, 82));
            }
        }

        private string GetIndexFyersSymbol(string name)
        {
            switch (name)
            {
                case "NIFTY": return "NSE:NIFTY50-INDEX";
                case "BANKNIFTY": return "NSE:NIFTYBANK-INDEX";
                case "FINNIFTY": return "NSE:FINNIFTY-INDEX";
                case "MIDCPNIFTY": return "NSE:MIDCPNIFTY-INDEX";
                case "SENSEX": return "BSE:SENSEX-INDEX";
                case "BANKEX": return "BSE:BANKEX-INDEX";
                default: return string.Format("NSE:{0}-EQ", name);
            }
        }

        private List<long> GetNiftyExpiryTimestamps()
        {
            var timestamps = new List<long>();
            if (_fyersClient == null || _fyersClient.NiftyExpiryDates == null)
            {
                Console.WriteLine("[DIAG] GetNiftyExpiryTimestamps: _fyersClient or NiftyExpiryDates is null");
                return timestamps;
            }

            var today = DateTime.Today;
            Console.WriteLine("[DIAG] GetNiftyExpiryTimestamps: today=" + today.ToString("yyyy-MM-dd") + ", total expiries=" + _fyersClient.NiftyExpiryDates.Count);

            foreach (var dateStr in _fyersClient.NiftyExpiryDates)
            {
                DateTime dt;
                if (DateTime.TryParseExact(dateStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                {
                    if (dt < today)
                    {
                        var dtUtc = new DateTime(dt.Year, dt.Month, dt.Day, 0, 0, 0, DateTimeKind.Utc);
                        long unixSeconds = (long)(dtUtc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                        timestamps.Add(unixSeconds);
                        Console.WriteLine("[DIAG] GetNiftyExpiryTimestamps: added " + dateStr + " => " + unixSeconds);
                    }
                    else
                    {
                        Console.WriteLine("[DIAG] GetNiftyExpiryTimestamps: skipped future date " + dateStr);
                    }
                }
                else
                {
                    Console.WriteLine("[DIAG] GetNiftyExpiryTimestamps: failed to parse " + dateStr);
                }
            }

            Console.WriteLine("[DIAG] GetNiftyExpiryTimestamps: returned " + timestamps.Count + " timestamps.");
            return timestamps;
        }

        private async void LbIndices_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (LbIndices.SelectedItem == null) return;
            string indexName = LbIndices.SelectedItem.ToString();
            _lastLoadedUnderlying = null; // Mark as loading / not ready
            _cashPrevClose = 0; // Reset previous close for the new underlying

            // Reset active strategy settings for the new underlying index
            _strategyConfig = null;
            _isStrategyUserConfigured = false;
            _activeStrategyType = "all";
            _activeStrategyLegs = new List<StrategyLeg>();
            _activeStrategyEntryTime = null;
            _activeStrategyEntryTimeStr = null;
            if (_strategyWebViewReady && WebStrategyDashboard != null && WebStrategyDashboard.CoreWebView2 != null)
            {
                try
                {
                    await WebStrategyDashboard.CoreWebView2.ExecuteScriptAsync("resetStrategyCharts();");
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[ERROR] Failed to execute resetStrategyCharts in WebView: " + ex.Message);
                }
            }
            
            // Set underlying symbol info
            string indexSym = GetIndexFyersSymbol(indexName);
            _currentIndexFutureSymbol = FyersClient.IsIndexSymbol(indexSym) ? _fyersClient.GetNearestIndexFutureSymbol(indexName) : "";
            _latestIndexFutureVolume = -1;
            TbStatusLeft.Text = string.Format("Index Selected: {0} | Symbol: {1}", indexName, indexSym);

            // Auto subscribe cash symbol (and nearest index future for volume) in WebSocket
            if (_webSocket != null)
            {
                if (!string.IsNullOrEmpty(_currentIndexFutureSymbol))
                    await _webSocket.SubscribeAsync(new[] { indexSym, _currentIndexFutureSymbol });
                else
                    await _webSocket.SubscribeAsync(new[] { indexSym });
            }

            // Populate cash price from Quotes
            if (string.IsNullOrEmpty(_fyersClient.AccessToken))
            {
                _cashLtp = indexName == "NIFTY" ? 23750 : indexName == "BANKNIFTY" ? 50000 : 20000;
                TbUnderlyingPrice.Text = _cashLtp.ToString("N2");
            }
            else
            {
                var quotes = await _fyersClient.GetQuotesAsync(new[] { indexSym });
                QuoteData quote;
                if (quotes.TryGetValue(indexSym, out quote))
                {
                    _cashLtp = quote.LastPrice;
                    if (quote.PreviousClose > 0) _cashPrevClose = quote.PreviousClose;
                    else if (quote.LastPrice > 0) _cashPrevClose = quote.LastPrice - quote.NetChange;
                    TbUnderlyingPrice.Text = _cashLtp.ToString("N2");

                    if (_cashPrevClose > 0 && _cashLtp > 0)
                    {
                        double diff = _cashLtp - _cashPrevClose;
                        double pct = (diff / _cashPrevClose) * 100.0;
                        string sign = diff >= 0 ? "+" : "";
                        TbUnderlyingChange.Text = string.Format("{0}{1:N2} ({2}{3:N2}%)", sign, diff, sign, pct);
                        TbUnderlyingChange.Foreground = diff >= 0 ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(0, 230, 118)) : new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 82, 82));
                    }
                }
                else
                {
                    // Fallback to reasonable index defaults if Quotes API fails (e.g. off-market hours, weekends, or API limit)
                    _cashLtp = indexName == "NIFTY" ? 23980 : 
                               indexName == "BANKNIFTY" ? 50000 : 
                               indexName == "FINNIFTY" ? 22000 : 
                               indexName == "MIDCPNIFTY" ? 12200 : 
                               indexName == "SENSEX" ? 78800 : 
                               indexName == "BANKEX" ? 55800 : 20000;
                    TbUnderlyingPrice.Text = _cashLtp.ToString("N2") + " (Est)";
                    TbUnderlyingChange.Text = "0.00 (0.00%)";
                    TbUnderlyingChange.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(136, 136, 136));
                }
            }

            // Fetch Expiries
            List<string> expiries;
            Console.WriteLine(string.Format("[DIAG] LbIndices_SelectionChanged: indexName='{0}' cashLtp={1}",
                indexName, _cashLtp));
            
            // In Live Mode, parse CSV expiries for this index, filtering out past/expired expiries
            expiries = await Task.Run((Func<List<string>>)(() => {
                var tokens = _fyersClient.LoadInstrumentTokens(indexName);
                Console.WriteLine(string.Format("[DIAG] Expiry-load raw tokens={0} for '{1}'; fno+empty count={2}",
                    tokens.Count, indexName,
                    tokens.Count(t => t.FileType == "fno" || string.IsNullOrEmpty(t.FileType))));
                var result = tokens.Where(t => (t.FileType == "fno" || string.IsNullOrEmpty(t.FileType)) && !string.IsNullOrEmpty(t.Expiry))
                             .Select(t => t.Expiry).Distinct()
                             .Where(exp => {
                                 DateTime d;
                                 if (DateTime.TryParseExact(exp, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out d)) {
                                     return d.Date >= DateTime.Today;
                                 }
                                 Console.WriteLine(string.Format("[DIAG] Expiry '{0}' failed date parse — excluded", exp));
                                 return false;
                             })
                             .OrderBy(x => x).Take(9).ToList();
                Console.WriteLine(string.Format("[DIAG] Expiries for '{0}': [{1}]",
                    indexName, string.Join(", ", result)));
                return result;
            }));

            // Setup Expiries Combobox
            var combo = this.expiry_combo;
            if (combo != null)
            {
                combo.SelectionChanged -= Expiry_SelectionChanged;
                combo.ItemsSource = expiries;
                if (expiries.Count > 0)
                {
                    combo.SelectedIndex = 0;
                }
                combo.SelectionChanged += Expiry_SelectionChanged;
            }

            // Load strikes for the selected expiry
            if (expiries.Count > 0)
            {
                LoadStrikes(indexName, expiries[0]);
            }

            // Sync/load watchlist strategies for this underlying index
            UpdateWatchlistUI();

            _currentUnderlyingCandles = null;
            _underlyingCandlesByTf.Clear();
            _loadedUnderlyingSymbol = "";
            if (_underlyingWebViewReady && WebUnderlyingChart != null && WebUnderlyingChart.CoreWebView2 != null)
            {
                try { WebUnderlyingChart.CoreWebView2.ExecuteScriptAsync("if (window.resetUnderlyingChart) window.resetUnderlyingChart();"); } catch { }
            }
            _lastUnderlyingCumulativeVolume = 0;
            if (TabMainCharts != null && TabMainCharts.SelectedIndex == 2)
            {
                RefreshUnderlyingChartAsync();
            }
        }

        private void TriggerStrikeReload()
        {
            if (LbIndices == null || expiry_combo == null) return;
            string indexName = LbIndices.SelectedItem != null ? LbIndices.SelectedItem.ToString() : null;
            if (expiry_combo.SelectedItem == null) return;
            string expiry = expiry_combo.SelectedItem.ToString();
            if (indexName != null && expiry != null)
            {
                LoadStrikes(indexName, expiry);
            }
        }

        private void ChkFilterStrikes_Changed(object sender, RoutedEventArgs e)
        {
            TriggerStrikeReload();
        }

        private void TxtStrikeMultiple_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                TriggerStrikeReload();
            }
        }

        private void TxtStrikeMultiple_LostFocus(object sender, RoutedEventArgs e)
        {
            TriggerStrikeReload();
        }

        private void Expiry_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (expiry_combo.SelectedItem == null) return;
            string indexName = LbIndices.SelectedItem != null ? LbIndices.SelectedItem.ToString() : null;
            string expiry = expiry_combo.SelectedItem.ToString();
            LoadStrikes(indexName, expiry);
        }

        private async void LoadStrikes(string indexName, string expiry)
        {
            // Capture currently selected strikes to preserve them if only expiry is changed
            double? previousCeStrike = null;
            if (LbCeList != null && LbCeList.SelectedItem != null)
            {
                var row = LbCeList.SelectedItem as StrikeViewRow;
                if (row != null) previousCeStrike = row.Strike;
            }

            double? previousPeStrike = null;
            if (LbPeList != null && LbPeList.SelectedItem != null)
            {
                var row = LbPeList.SelectedItem as StrikeViewRow;
                if (row != null) previousPeStrike = row.Strike;
            }

            bool underlyingChanged = (indexName != _lastLoadedUnderlying);

            _selectedExpiry = expiry;
            Console.WriteLine(string.Format("[DIAG] LoadStrikes: indexName='{0}' expiry='{1}' cashLtp={2}",
                indexName, expiry, _cashLtp));
            List<double> strikes = new List<double>();
            double indexApprox = _cashLtp;

            // Load live strikes from instrument tokens CSV for index and expiry
            var tokens = await Task.Run((Func<List<InstrumentToken>>)(() => _fyersClient.LoadInstrumentTokens(indexName, expiry, _cashLtp)));
            Console.WriteLine(string.Format("[DIAG] LoadStrikes tokens (with LTP filter): count={0} for '{1}' expiry='{2}' LTP={3}",
                tokens.Count, indexName, expiry, _cashLtp));
            _allOptionTokens = tokens;
            strikes = tokens.Where(t => t.Strike > 0).Select(t => t.Strike).Distinct().OrderBy(s => s).ToList();
            Console.WriteLine(string.Format("[DIAG] LoadStrikes strikes found: {0}", strikes.Count));

            if (strikes.Count == 0)
            {
                Console.WriteLine(string.Format("[WARNING] No strikes found in range for {0} (LTP: {1}) and expiry {2}. Retrying without strike range filtering...", indexName, _cashLtp, expiry));
                var unfilteredTokens = await Task.Run((Func<List<InstrumentToken>>)(() => _fyersClient.LoadInstrumentTokens(indexName, expiry, null)));
                Console.WriteLine(string.Format("[DIAG] LoadStrikes unfiltered tokens: count={0}", unfilteredTokens.Count));
                _allOptionTokens = unfilteredTokens;
                strikes = unfilteredTokens.Where(t => t.Strike > 0).Select(t => t.Strike).Distinct().OrderBy(s => s).ToList();
                Console.WriteLine(string.Format("[DIAG] LoadStrikes unfiltered strikes: count={0}", strikes.Count));
            }

            if (ChkFilterStrikes != null && ChkFilterStrikes.IsChecked == true && TxtStrikeMultiple != null)
            {
                double multiple;
                if (double.TryParse(TxtStrikeMultiple.Text, out multiple) && multiple > 0)
                {
                    strikes = strikes.Where(s => Math.Abs((s / multiple) - Math.Round(s / multiple)) < 0.0001).ToList();
                }
            }

            // Fetch the 1-minute history of the underlying index/stock using history API and set indexApprox to its 1st 1min candle close of the latest day
            if (!string.IsNullOrEmpty(_fyersClient.AccessToken))
            {
                try
                {
                    string underlyingSymbol = GetIndexFyersSymbol(indexName);
                    // Fetch the last 7 days of 1-minute candles to guarantee we get the latest trading day (even after weekends/holidays)
                    var underlyingCandles = await _fyersClient.GetHistoryAsync(underlyingSymbol, "1", DateTime.Today.AddDays(-7), DateTime.Today);
                    if (underlyingCandles != null && underlyingCandles.Count > 0)
                    {
                        // Get the latest day present in the fetched history
                        DateTime latestDay = underlyingCandles.Last().Date.Date;
                        // Find the first candle of that latest day (should be the 09:15 AM candle or first candle of market hours)
                        var firstCandle = underlyingCandles.FirstOrDefault(c => c.Date.Date == latestDay);
                        if (firstCandle != null)
                        {
                            indexApprox = firstCandle.Close;
                            Console.WriteLine(string.Format("[ATM] Successfully fetched underlying 1st 1min candle close for {0} on {1:yyyy-MM-dd HH:mm:ss} Close: {2}", 
                                underlyingSymbol, firstCandle.Date, indexApprox));
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine(string.Format("[ERROR] Failed to fetch underlying history for ATM select: {0}", ex.Message));
                }
            }

            if (strikes.Count == 0) return;

            // Generate Strike Rows
            var ceRows = new List<StrikeViewRow>();
            var peRows = new List<StrikeViewRow>();

            bool isLight = string.Equals(_settings.Theme, "Light", StringComparison.OrdinalIgnoreCase);
            var normalColor = isLight ? System.Windows.Media.Color.FromRgb(240, 240, 240) : System.Windows.Media.Color.FromRgb(30, 30, 31);
            var normalBrush = new SolidColorBrush(normalColor);
            var normalTextBrush = isLight ? Brushes.Black : Brushes.White;
            var otmTextBrush = isLight 
                ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(21, 101, 192)) 
                : new SolidColorBrush(System.Windows.Media.Color.FromRgb(100, 181, 246));

            // Fetch live Option Chain for OI horizontal bars
            List<OptionChainItem> optionChain = null;
            try
            {
                string fyersSymbol = GetIndexFyersSymbol(indexName);
                optionChain = await _fyersClient.GetOptionChainDataAsync(fyersSymbol, expiry);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] Failed to fetch option chain for OI bars: " + ex.Message);
            }

            // Map OI by (strike, optionType)
            var oiMap = new Dictionary<string, long>();
            long maxOi = 0;
            if (optionChain != null && optionChain.Count > 0)
            {
                foreach (var item in optionChain)
                {
                    string key = string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.##}_{1}", item.StrikePrice, item.OptionType);
                    oiMap[key] = item.Oi;
                    if (item.Oi > maxOi) maxOi = item.Oi;
                }
            }

            foreach (double strike in strikes)
            {
                // ATM Threshold markers (Highlight OTM options text green)
                bool isOtmCe = strike > indexApprox;
                bool isOtmPe = strike < indexApprox;

                var ceTextBrush = isOtmCe ? otmTextBrush : normalTextBrush;
                var peTextBrush = isOtmPe ? otmTextBrush : normalTextBrush;

                // CE OI
                string ceKey = string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.##}_CE", strike);
                long ceOi = 0;
                oiMap.TryGetValue(ceKey, out ceOi);
                double ceWidth = maxOi > 0 ? (120.0 * ceOi / maxOi) : 0;
                string ceTooltip = string.Format("Strike: {0} CE\nOI: {1:N0}", strike, ceOi);

                ceRows.Add(new StrikeViewRow
                {
                    Strike = strike,
                    Label = string.Format("{0} CE", strike),
                    BackgroundBrush = normalBrush,
                    TextColor = ceTextBrush,
                    OiBarWidth = ceWidth,
                    ToolTipText = ceTooltip
                });

                // PE OI
                string peKey = string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.##}_PE", strike);
                long peOi = 0;
                oiMap.TryGetValue(peKey, out peOi);
                double peWidth = maxOi > 0 ? (120.0 * peOi / maxOi) : 0;
                string peTooltip = string.Format("Strike: {0} PE\nOI: {1:N0}", strike, peOi);

                peRows.Add(new StrikeViewRow
                {
                    Strike = strike,
                    Label = string.Format("{0} PE", strike),
                    BackgroundBrush = normalBrush,
                    TextColor = peTextBrush,
                    OiBarWidth = peWidth,
                    ToolTipText = peTooltip
                });
            }

            // Bind ListBoxes
            LbCeList.SelectionChanged -= LbStrike_SelectionChanged;
            LbPeList.SelectionChanged -= LbStrike_SelectionChanged;

            LbCeList.ItemsSource = ceRows;
            LbPeList.ItemsSource = peRows;

            // Find ATM strike (nearest to indexApprox / current LTP)
            int atmIdx = 0;
            if (strikes.Count > 0 && indexApprox > 0)
            {
                double minDiff = double.MaxValue;
                for (int i = 0; i < strikes.Count; i++)
                {
                    double d = Math.Abs(strikes[i] - indexApprox);
                    if (d < minDiff) { minDiff = d; atmIdx = i; }
                }
            }
            else
            {
                atmIdx = strikes.Count / 2;
            }

            // Determine indices to select (preserve previous selections if underlying is the same)
            int ceSelectIdx = -1;
            int peSelectIdx = -1;

            if (!underlyingChanged)
            {
                if (previousCeStrike.HasValue)
                {
                    double target = previousCeStrike.Value;
                    int idx = strikes.FindIndex(s => Math.Abs(s - target) < 0.001);
                    if (idx >= 0) ceSelectIdx = idx;
                }

                if (previousPeStrike.HasValue)
                {
                    double target = previousPeStrike.Value;
                    int idx = strikes.FindIndex(s => Math.Abs(s - target) < 0.001);
                    if (idx >= 0) peSelectIdx = idx;
                }
            }

            if (ceSelectIdx == -1) ceSelectIdx = atmIdx;
            if (peSelectIdx == -1) peSelectIdx = atmIdx;

            // Pre-select CE and PE
            LbCeList.SelectedIndex = ceSelectIdx;
            LbPeList.SelectedIndex = peSelectIdx;

            LbCeList.SelectionChanged += LbStrike_SelectionChanged;
            LbPeList.SelectionChanged += LbStrike_SelectionChanged;

            // Scroll both lists so selected strikes are centred in the viewport after layout
            if (LbCeList.Items.Count > ceSelectIdx)
                CenterListBoxItem(LbCeList, LbCeList.Items[ceSelectIdx]);
            if (LbPeList.Items.Count > peSelectIdx)
                CenterListBoxItem(LbPeList, LbPeList.Items[peSelectIdx]);

            _lastLoadedUnderlying = indexName;

            // Check if there is a pending watchlist strategy to apply
            if (_pendingWatchlistConfig != null)
            {
                ApplyPendingWatchlistStrategy();
            }
            else
            {
                // Trigger Plot Refresh
                RefreshChartsAsync();
            }
        }

        private void ApplyPendingWatchlistStrategy()
        {
            if (_pendingWatchlistConfig == null) return;
            
            try
            {
                // Detach strike selection events to prevent redundant chart updates while syncing base strikes
                LbCeList.SelectionChanged -= LbStrike_SelectionChanged;
                LbPeList.SelectionChanged -= LbStrike_SelectionChanged;

                // 1. Select the base CE strike
                if (LbCeList != null)
                {
                    var ceItem = LbCeList.Items.Cast<StrikeViewRow>().FirstOrDefault(itemRow => itemRow.Strike == _pendingWatchlistBaseCe);
                    if (ceItem != null)
                    {
                        LbCeList.SelectedItem = ceItem;
                        CenterListBoxItem(LbCeList, ceItem);
                    }
                }

                // 2. Select the base PE strike
                if (LbPeList != null)
                {
                    var peItem = LbPeList.Items.Cast<StrikeViewRow>().FirstOrDefault(itemRow => itemRow.Strike == _pendingWatchlistBasePe);
                    if (peItem != null)
                    {
                        LbPeList.SelectedItem = peItem;
                        CenterListBoxItem(LbPeList, peItem);
                    }
                }

                // 3. Select the expiry in combo
                if (expiry_combo != null)
                {
                    string targetExpiry = _pendingWatchlistConfig.Expiry1;
                    var items = expiry_combo.ItemsSource as List<string>;
                    if (items != null)
                    {
                        string matching = items.FirstOrDefault(i => string.Equals(i, targetExpiry, StringComparison.OrdinalIgnoreCase));
                        if (matching != null)
                        {
                            expiry_combo.SelectedItem = matching;
                        }
                    }
                }

                // Reattach strike selection events
                LbCeList.SelectionChanged += LbStrike_SelectionChanged;
                LbPeList.SelectionChanged += LbStrike_SelectionChanged;

                // Set Config and Active Legs
                _strategyConfig = _pendingWatchlistConfig;
                _isStrategyUserConfigured = true;
                _activeStrategyType = _pendingWatchlistStrategyType;
                _lastStrategyApiMargin = 0;
                _strategyMarginCache.Clear();
                _activeStrategyLegs = GenerateLegsFromConfig(_strategyConfig);
                var marginTask = LoadStrategyMarginDeferredAsync(_activeStrategyLegs);
                _activeStrategyEntryTime = null;
                _activeStrategyEntryTimeStr = null;
                
                // Clear pending state
                _pendingWatchlistConfig = null;
                _pendingWatchlistBaseCe = 0;
                _pendingWatchlistBasePe = 0;

                // Plot!
                RefreshStrategyChartsAsync();
                TabMainCharts.SelectedIndex = 1;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] Failed to apply pending watchlist strategy: " + ex.Message);
            }
        }

        private void LbStrike_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var lb = sender as ListBox;
            if (lb == null || lb.SelectedItem == null) return;

            var selectedRow = lb.SelectedItem as StrikeViewRow;
            if (selectedRow == null) return;

            // Sync CE & PE strike selection if checked
            if (ChkSyncStrikes != null && ChkSyncStrikes.IsChecked == true)
            {
                if (lb == LbCeList)
                {
                    var matchingPeRow = LbPeList.Items.Cast<StrikeViewRow>()
                        .FirstOrDefault(row => row.Strike == selectedRow.Strike);
                    if (matchingPeRow != null && LbPeList.SelectedItem != matchingPeRow)
                    {
                        LbPeList.SelectionChanged -= LbStrike_SelectionChanged;
                        LbPeList.SelectedItem = matchingPeRow;
                        LbPeList.SelectionChanged += LbStrike_SelectionChanged;
                        LbPeList.ScrollIntoView(matchingPeRow);
                    }
                }
                else if (lb == LbPeList)
                {
                    var matchingCeRow = LbCeList.Items.Cast<StrikeViewRow>()
                        .FirstOrDefault(row => row.Strike == selectedRow.Strike);
                    if (matchingCeRow != null && LbCeList.SelectedItem != matchingCeRow)
                    {
                        LbCeList.SelectionChanged -= LbStrike_SelectionChanged;
                        LbCeList.SelectedItem = matchingCeRow;
                        LbCeList.SelectionChanged += LbStrike_SelectionChanged;
                        LbCeList.ScrollIntoView(matchingCeRow);
                    }
                }
            }

            // Trigger asynchronous plot re-rendering
            RefreshChartsAsync();
        }

        private async void RefreshChartsAsync()
        {
            if (LbIndices == null || expiry_combo == null || LbIndices.SelectedItem == null || expiry_combo.SelectedItem == null) return;
            if (LbCeList == null || LbPeList == null || LbCeList.SelectedItem == null || LbPeList.SelectedItem == null) return;

            // Cancel any pending refresh
            if (_mainChartCts != null)
            {
                try
                {
                    _mainChartCts.Cancel();
                }
                catch { }
            }
            _mainChartCts = new System.Threading.CancellationTokenSource();
            var token = _mainChartCts.Token;

            string indexName = LbIndices.SelectedItem.ToString();
            string expiry = expiry_combo.SelectedItem.ToString();
            double ceStrike = (LbCeList.SelectedItem as StrikeViewRow).Strike;
            double peStrike = (LbPeList.SelectedItem as StrikeViewRow).Strike;

            int days = 30;
            int.TryParse(TxtHistoryDays.Text, out days);
            DateTime fromDate = DpStart.SelectedDate ?? DateTime.Today.AddDays(-days);
            DateTime toDate = DpEnd.SelectedDate ?? DateTime.Today;

            string resolution = "15m";
            if (CbResolution.SelectedItem is ComboBoxItem)
            {
                resolution = (CbResolution.SelectedItem as ComboBoxItem).Content.ToString();
            }

            TbStatusLeft.Text = string.Format("Loading data for {0} CE:{1} PE:{2} Expiry: {3}...", indexName, ceStrike, peStrike, expiry);

            try
            {
                // Load data asynchronously to keep UI fast
                List<Candle> ceCandles;
                List<Candle> peCandles;

                // Live API History
                var ceTokenRow = _allOptionTokens.FirstOrDefault(t => t.Strike == ceStrike && t.InstrumentType == "CE");
                var peTokenRow = _allOptionTokens.FirstOrDefault(t => t.Strike == peStrike && t.InstrumentType == "PE");
                string ceToken = ceTokenRow.TradingSymbol;
                string peToken = peTokenRow.TradingSymbol;

                if (string.IsNullOrEmpty(ceToken) || string.IsNullOrEmpty(peToken))
                {
                    TbStatusLeft.Text = string.Format("Trading symbols not found in live tokens list for CE:{0} / PE:{1} Expiry:{2}.", ceStrike, peStrike, expiry);
                    return;
                }
                else
                {
                    if (token.IsCancellationRequested) return;
                    ceCandles = await _fyersClient.GetHistoryAsync(ceToken, (CbResolution.SelectedItem as ComboBoxItem).Tag.ToString(), fromDate, toDate);
                    if (token.IsCancellationRequested) return;
                    peCandles = await _fyersClient.GetHistoryAsync(peToken, (CbResolution.SelectedItem as ComboBoxItem).Tag.ToString(), fromDate, toDate);
                    if (token.IsCancellationRequested) return;
                }

                List<Candle> vixCandles = null;
                if (ChkIndiaVix.IsChecked == true)
                {
                    vixCandles = await _fyersClient.GetHistoryAsync("NSE:INDIAVIX-INDEX", (CbResolution.SelectedItem as ComboBoxItem).Tag.ToString(), fromDate, toDate);
                    if (token.IsCancellationRequested) return;
                    if (vixCandles != null && vixCandles.Count > 0)
                    {
                        _latestVixLtp = vixCandles.Last().Close;
                    }
                }
                else
                {
                    _latestVixLtp = 0;
                }

                List<Candle> underlyingCandles = null;
                if (ChkUnderlying.IsChecked == true)
                {
                    string underlyingSymbol = GetIndexFyersSymbol(indexName);
                    underlyingCandles = await _fyersClient.GetHistoryAsync(underlyingSymbol, (CbResolution.SelectedItem as ComboBoxItem).Tag.ToString(), fromDate, toDate);
                    if (token.IsCancellationRequested) return;
                    if (underlyingCandles != null && underlyingCandles.Count > 0)
                    {
                        _latestUnderlyingLtp = underlyingCandles.Last().Close;
                    }
                }
                else
                {
                    _latestUnderlyingLtp = 0;
                }

                if (ceCandles.Count == 0 || peCandles.Count == 0)
                {
                    TbStatusLeft.Text = string.Format("Data empty for CE:{0} / PE:{1} (Expiry: {2}).", ceStrike, peStrike, expiry);
                    return;
                }

                // Calculate straddle merged candles
                if (token.IsCancellationRequested) return;
                var straddleCandles = await Task.Run((Func<List<Candle>>)(() => TradingData.MergeStraddle(ceCandles, peCandles)));
                if (token.IsCancellationRequested) return;

                // Generate Title details
                double latestCe = ceCandles.Last().Close;
                double latestPe = peCandles.Last().Close;
                double latestStraddle = straddleCandles.Last().Close;

                // Lot sizes mapping
                // Resolve lot size dynamically from tokens, falling back to index configurations if missing
                int lotSize = 15;
                if (_allOptionTokens != null && _allOptionTokens.Count > 0)
                {
                    var ceTokenObj = _allOptionTokens.FirstOrDefault(t => t.Strike == ceStrike && t.InstrumentType == "CE");
                    if (!string.IsNullOrEmpty(ceTokenObj.TradingSymbol) && ceTokenObj.LotSize > 0) lotSize = ceTokenObj.LotSize;
                }
                if (lotSize <= 0) lotSize = GetDefaultLotSizeForIndex(indexName);

                string resolvedCeSymbol = null;
                string resolvedPeSymbol = null;
                if (!string.IsNullOrEmpty(ceTokenRow.TradingSymbol)) resolvedCeSymbol = ceTokenRow.TradingSymbol;
                if (!string.IsNullOrEmpty(peTokenRow.TradingSymbol)) resolvedPeSymbol = peTokenRow.TradingSymbol;

                double buyVal = latestStraddle * lotSize;
                double sellMargin = buyVal * 12.0; // Straddle sell margin multiplier approximation

                double ceBuyMargin = latestCe * lotSize;
                double ceSellMargin = ceBuyMargin * 12.0;
                double peBuyMargin = latestPe * lotSize;
                double peSellMargin = peBuyMargin * 12.0;

                TbStraddleDetails.Text = string.Format("{0} Straddle (CE:{1} + PE:{2}) | LTP: {3:N2} | Lot: {4} | Buy Margin: Rs {5:N0} (Est) | Sell Margin: Rs {6:N0} (Est)", 
                    indexName, ceStrike, peStrike, latestStraddle, lotSize, buyVal, sellMargin);
                _latestStraddlePrice = latestStraddle;

                // Manage dynamic WebSocket subscriptions
                if (_webSocket != null)
                {
                    var oldSymbols = new List<string>();
                    if (!string.IsNullOrEmpty(_currentCeSymbol)) oldSymbols.Add(_currentCeSymbol);
                    if (!string.IsNullOrEmpty(_currentPeSymbol)) oldSymbols.Add(_currentPeSymbol);

                    if (oldSymbols.Count > 0)
                    {
                        await _webSocket.UnsubscribeAsync(oldSymbols);
                    }

                    var newSymbols = new List<string>();
                    if (!string.IsNullOrEmpty(resolvedCeSymbol)) newSymbols.Add(resolvedCeSymbol);
                    if (!string.IsNullOrEmpty(resolvedPeSymbol)) newSymbols.Add(resolvedPeSymbol);

                    if (newSymbols.Count > 0)
                    {
                        await _webSocket.SubscribeAsync(newSymbols);
                    }
                }

                // Update real-time memory tracking variables
                _currentCeSymbol = resolvedCeSymbol;
                _currentPeSymbol = resolvedPeSymbol;
                _latestCeLtp = latestCe;
                _latestPeLtp = latestPe;
                _currentCeCandles = ceCandles;
                _currentPeCandles = peCandles;
                _currentStraddleCandles = straddleCandles;
                _currentVixCandles = vixCandles;
                _currentUnderlyingCandles = underlyingCandles;

                // Render Plots with estimated margins (isMarginLive = false)
                await RenderPlot("straddle", straddleCandles, string.Format("{0} Straddle premium (CE:{1}+PE:{2})", indexName, ceStrike, peStrike), vixCandles, underlyingCandles,
                    latestStraddle, buyVal, sellMargin, lotSize, false);
                await RenderPlot("ce", ceCandles, string.Format("{0} {1} CE Option", indexName, ceStrike), null, underlyingCandles,
                    latestCe, ceBuyMargin, ceSellMargin, lotSize, false);
                await RenderPlot("pe", peCandles, string.Format("{0} {1} PE Option", indexName, peStrike), vixCandles, null,
                    latestPe, peBuyMargin, peSellMargin, lotSize, false);

                TbStatusLeft.Text = string.Format("Ready. Plotted {0} candles.", straddleCandles.Count);
                
                // Automatically fetch and render precise live broker margins once in the background
                FetchAndRenderBrokerMargins();

                // Symmetrical Strategy Sync & Auto-Plotting: If a custom strategy configuration exists
                // or if we want to auto-plot the default strategy config, update the legs
                // with the newly selected CE & PE anchor strikes and refresh strategy charts.
                if (!_isStrategyUserConfigured)
                {
                    double stepSize = DetectStepSize();
                    if (!string.IsNullOrEmpty(expiry))
                    {
                        _strategyConfig = new StrategyConfig
                        {
                            Side1 = "SELL",
                            Qty1 = 1,
                            Expiry1 = expiry,
                            Active2 = true,
                            Side2 = "BUY",
                            Qty2 = 1,
                            Diff2 = stepSize * 2,
                            Expiry2 = expiry,
                            Active3 = false,
                            Active4 = false
                        };
                        _activeStrategyType = "all";
                    }
                }

                if (_strategyConfig != null)
                {
                    _activeStrategyEntryTime = null;
                    _activeStrategyEntryTimeStr = null;
                    _activeStrategyLegs = GenerateLegsFromConfig(_strategyConfig);
                    var marginTask = LoadStrategyMarginDeferredAsync(_activeStrategyLegs);
                    RefreshStrategyChartsAsync();
                }

                if (TabMainCharts != null && TabMainCharts.SelectedIndex == 2)
                {
                    RefreshUnderlyingChartAsync();
                }
            }
            catch (Exception ex)
            {
                TbStatusLeft.Text = string.Format("Plot error: {0}", ex.Message);
            }
        }

        private async Task RenderPlot(string key, List<Candle> candles, string title, List<Candle> vixCandles = null, List<Candle> underlyingCandles = null,
            double optionLtp = 0, double optionBuyMargin = 0, double optionSellMargin = 0, int lotSize = 25, bool isMarginLive = false)
        {
            if (!_webViewsReady || WebChartsDashboard == null || WebChartsDashboard.CoreWebView2 == null)
            {
                return;
            }

            try
            {
                // 1. Map candles
                var candlePayload = candles.Select(c => new {
                    time = c.Timestamp, // Unix timestamp in seconds
                    open = c.Open,
                    high = c.High,
                    low = c.Low,
                    close = c.Close,
                    volume = c.Volume
                }).ToList();

                // 2. Map Daily VWAP
                List<object> vwapPayload = null;
                bool showVwap = ChkShowVwap.IsChecked == true;
                if (showVwap)
                {
                    var vwapValues = TradingData.CalculateDailyVWAP(candles);
                    vwapPayload = new List<object>();
                    for (int i = 0; i < candles.Count; i++)
                    {
                        if (i < vwapValues.Count)
                        {
                            vwapPayload.Add(new {
                                time = candles[i].Timestamp,
                                value = vwapValues[i]
                            });
                        }
                    }
                }

                // 3. Map Anchored VWAPs (advanced support/resistance multi-lines)
                var avwapLinesPayload = new List<object>();
                bool showAnchored = ChkHlAvwap.IsChecked == true;
                if (showAnchored)
                {
                    string vwapMode = "Daily";
                    if (CbVwapMode != null && CbVwapMode.SelectedItem != null)
                    {
                        var item = CbVwapMode.SelectedItem as ComboBoxItem;
                        if (item != null)
                        {
                            vwapMode = item.Content.ToString();
                        }
                    }
                    List<TradingData.AvwapLine> lines = null;
                    bool isCustomAvwapMode = string.Equals(vwapMode, "underlying_avwap", StringComparison.OrdinalIgnoreCase);
                    if (isCustomAvwapMode)
                    {
                        lines = new List<TradingData.AvwapLine>();
                        if ((string.Equals(key, "ce", StringComparison.OrdinalIgnoreCase) || string.Equals(key, "pe", StringComparison.OrdinalIgnoreCase)) && LbIndices.SelectedItem != null)
                        {
                            string indexName = LbIndices.SelectedItem.ToString();
                            List<CustomAvwapPoint> pts = null;
                            if (_customAvwaps.TryGetValue(indexName, out pts) && pts != null)
                            {
                                foreach (var p in pts)
                                {
                                    int anchorIdx = -1;
                                    for (int i = 0; i < candles.Count; i++)
                                    {
                                        if (candles[i].Timestamp >= p.Time)
                                        {
                                            anchorIdx = i;
                                            break;
                                        }
                                    }

                                    if (anchorIdx != -1)
                                    {
                                        var values = new List<double>();
                                        var timestamps = new List<long>();
                                        double cumPV = 0;
                                        double cumVol = 0;
                                        for (int i = anchorIdx; i < candles.Count; i++)
                                        {
                                            var c = candles[i];
                                            double price = c.High; // Source as high
                                            cumPV += price * c.Volume;
                                            cumVol += c.Volume;
                                            double av = cumVol > 0 ? cumPV / cumVol : c.Close;
                                            values.Add(av);
                                            timestamps.Add(c.Timestamp);
                                        }

                                        lines.Add(new TradingData.AvwapLine
                                        {
                                            AnchorIndex = anchorIdx,
                                            AnchorTime = candles[anchorIdx].Timestamp,
                                            AnchorType = "HIGH",
                                            IsBroken = false,
                                            Values = values,
                                            Timestamps = timestamps
                                        });
                                    }
                                }
                            }
                        }
                    }
                    else
                    {
                        lines = TradingData.CalculateAVWAPLines(candles, vwapMode, string.Equals(key, "straddle", StringComparison.OrdinalIgnoreCase));
                    }
                    foreach (var line in lines)
                    {
                        var points = new List<object>();
                        for (int i = 0; i < line.Values.Count; i++)
                        {
                            points.Add(new {
                                time = line.Timestamps[i],
                                value = line.Values[i]
                            });
                        }

                        avwapLinesPayload.Add(new {
                            anchorIndex = line.AnchorIndex,
                            anchorType = line.AnchorType,
                            isBroken = line.IsBroken,
                            points = points,
                            isUnderlying = isCustomAvwapMode
                        });
                    }
                }

                List<object> ceLinesPayload = null;
                List<object> peLinesPayload = null;
                bool showCePeLines = ChkCePeLines.IsChecked == true;
                if (key == "straddle" && showCePeLines)
                {
                    if (_currentCeCandles != null && _currentPeCandles != null)
                    {
                        var ceMap = new Dictionary<long, Candle>();
                        foreach (var cc in _currentCeCandles)
                        {
                            ceMap[cc.Timestamp] = cc;
                        }

                        var peMap = new Dictionary<long, Candle>();
                        foreach (var pc in _currentPeCandles)
                        {
                            peMap[pc.Timestamp] = pc;
                        }

                        ceLinesPayload = new List<object>();
                        peLinesPayload = new List<object>();

                        foreach (var c in candles)
                        {
                            Candle ceCandle;
                            if (ceMap.TryGetValue(c.Timestamp, out ceCandle))
                            {
                                ceLinesPayload.Add(new { time = c.Timestamp, value = ceCandle.Close });
                            }
                            Candle peCandle;
                            if (peMap.TryGetValue(c.Timestamp, out peCandle))
                            {
                                peLinesPayload.Add(new { time = c.Timestamp, value = peCandle.Close });
                            }
                        }
                    }
                }

                var oiPayload = candles.Select(c => new {
                    time = c.Timestamp,
                    value = c.OpenInterest
                }).ToList();

                List<object> vixPayload = null;
                bool showVix = ChkIndiaVix.IsChecked == true && vixCandles != null;
                if (showVix)
                {
                    vixPayload = vixCandles.Select(c => new {
                        time = c.Timestamp,
                        value = c.Close
                    }).ToList<object>();
                }

                List<object> underlyingPayload = null;
                bool showUnderlying = ChkUnderlying.IsChecked == true && underlyingCandles != null;
                if (showUnderlying)
                {
                    underlyingPayload = underlyingCandles.Select(c => new {
                        time = c.Timestamp,
                        value = c.Close
                    }).ToList<object>();
                }

                List<long> expiryLines = null;
                if (LbIndices != null && LbIndices.SelectedItem != null && string.Equals(LbIndices.SelectedItem.ToString(), "NIFTY", StringComparison.OrdinalIgnoreCase))
                {
                    expiryLines = GetNiftyExpiryTimestamps();
                }

                // 4. Construct overall payload
                var payload = new {
                    title = title,
                    candles = candlePayload,
                    resolution = CbResolution.SelectedItem != null ? (CbResolution.SelectedItem as ComboBoxItem).Tag.ToString() : "15",
                    showVwap = showVwap,
                    vwap = vwapPayload,
                    showAnchored = showAnchored,
                    avwapLines = avwapLinesPayload,
                    showCePeLines = showCePeLines,
                    ceLines = ceLinesPayload,
                    peLines = peLinesPayload,
                    showOi = ChkOi.IsChecked == true,
                    oi = oiPayload,
                    showVix = showVix,
                    vix = vixPayload,
                    showUnderlying = showUnderlying,
                    underlying = underlyingPayload,
                    vwapOpacity = _settings.VwapOpacity,
                    vixOpacity = _settings.VixOpacity,
                    underlyingOpacity = _settings.UnderlyingOpacity,
                    cePeOpacity = _settings.CePeOpacity,
                    oiOpacity = _settings.OiOpacity,
                    avwapOpacity = _settings.AvwapOpacity,
                    straddleWickEnabled = _settings.StraddleWickEnabled,
                    optionLtp = optionLtp,
                    optionBuyMargin = optionBuyMargin,
                    optionSellMargin = optionSellMargin,
                    lotSize = lotSize,
                    isMarginLive = isMarginLive,
                    expiryLines = expiryLines
                };

                // 5. Serialize and execute JavaScript call in WebView2
                string json = Newtonsoft.Json.JsonConvert.SerializeObject(payload);
                string script = string.Format("updateChart('{0}', {1});", key, json);
                await WebChartsDashboard.CoreWebView2.ExecuteScriptAsync(script);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] RenderPlot failed for " + title + ": " + ex.Message);
            }
        }

        private Task InitializeWebSocketAsync()
        {
            // Disconnect old socket if it exists
            if (_webSocket != null)
            {
                try
                {
                    _webSocket.OnLtpUpdate -= WebSocket_OnLtpUpdate;
                    var oldSocket = _webSocket;
                    var ignoredClose = Task.Run(async () => 
                    {
                        try { await oldSocket.DisconnectAsync(); } catch {}
                    });
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[ERROR] Failed to disconnect WebSocket: " + ex.Message);
                }
                _webSocket = null;
            }

            // Setup Websocket if Token exists
            if (!string.IsNullOrEmpty(_fyersClient.AccessToken))
            {
                _webSocket = new FyersWebSocket(_fyersClient);
                _webSocket.OnLtpUpdate += WebSocket_OnLtpUpdate;
                _webSocket.OnConnected += (s, e) => Dispatcher.Invoke((Action)(async () => 
                {
                    TbStatusRight.Text = "WebSocket Status: Connected";
                    try
                    {
                        await _webSocket.SubscribeAsync(new[] { "NSE:INDIAVIX-INDEX" });
                        string selectedIndex = LbIndices.SelectedItem != null ? LbIndices.SelectedItem.ToString() : null;
                        if (selectedIndex != null)
                        {
                            string idxSym = GetIndexFyersSymbol(selectedIndex);
                            if (!string.IsNullOrEmpty(_currentIndexFutureSymbol))
                                await _webSocket.SubscribeAsync(new[] { idxSym, _currentIndexFutureSymbol });
                            else
                                await _webSocket.SubscribeAsync(new[] { idxSym });
                        }
                        if (_subscribedStrategySymbols != null && _subscribedStrategySymbols.Count > 0)
                        {
                            await _webSocket.SubscribeAsync(_subscribedStrategySymbols);
                        }
                        if (_draftPositions != null && _draftPositions.Count > 0)
                        {
                            var openDraftSymbols = _draftPositions
                                .Select(t => t.fyers_trading_symbol)
                                .Where(sym => !string.IsNullOrEmpty(sym) && !sym.EndsWith("_STRADDLE"))
                                .Distinct()
                                .ToArray();
                            if (openDraftSymbols.Length > 0)
                            {
                                await _webSocket.SubscribeAsync(openDraftSymbols);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("[ERROR] Default WebSocket subscriptions failed: " + ex.Message);
                    }
                }));
                _webSocket.OnDisconnected += (s, e) => Dispatcher.Invoke((Action)(() => TbStatusRight.Text = "WebSocket Status: Disconnected"));
                _webSocket.OnError += (s, msg) => Console.WriteLine(string.Format("[WS ERROR] {0}", msg));

                // Start async connect task in background
                var ignoredConnect = Task.Run(async () => await _webSocket.ConnectAsync());
            }
            else
            {
                TbStatusRight.Text = "WebSocket Status: Disconnected (No Token)";
            }

            return Task.FromResult(0);
        }

        private async Task ReloadAppAsync()
        {
            TbStatusLeft.Text = "Reloading application...";

            try
            {
                // 1. Reload settings
                _settings = SettingsManager.Load();
                _fyersClient.AppId = !string.IsNullOrEmpty(_settings.AppId) ? _settings.AppId : (_settings.KotakConsumerKey ?? "");

                // 2. Reload token
                _fyersClient.LoadToken();

                // 3. Re-initialize WebSocket
                await InitializeWebSocketAsync();

                // 4. Apply Settings
                ApplySavedSettings();

                // 5. Load custom avwaps
                LoadCustomAvwaps();

                // 6. Load open draft trades
                LoadOpenDraftTrades();

                // 7. Ensure WebViews are initialized
                await InitializeWebViewsAsync();

                // 8. Reload WebView pages if they are initialized
                if (WebChartsDashboard != null && WebChartsDashboard.CoreWebView2 != null)
                {
                    try { WebChartsDashboard.CoreWebView2.Reload(); } catch (Exception ex) { Console.WriteLine("[ERROR] Reload WebChartsDashboard failed: " + ex.Message); }
                }
                if (_strategyWebViewReady && WebStrategyDashboard != null && WebStrategyDashboard.CoreWebView2 != null)
                {
                    try { WebStrategyDashboard.CoreWebView2.Reload(); } catch (Exception ex) { Console.WriteLine("[ERROR] Reload WebStrategyDashboard failed: " + ex.Message); }
                }
                if (_underlyingWebViewReady && WebUnderlyingChart != null && WebUnderlyingChart.CoreWebView2 != null)
                {
                    try { WebUnderlyingChart.CoreWebView2.Reload(); } catch (Exception ex) { Console.WriteLine("[ERROR] Reload WebUnderlyingChart failed: " + ex.Message); }
                }

                // 9. Re-populate indices
                string beforePopulate = LbIndices.SelectedItem != null ? LbIndices.SelectedItem.ToString() : null;
                PopulateIndices();
                string afterPopulate = LbIndices.SelectedItem != null ? LbIndices.SelectedItem.ToString() : null;

                // 10. If the selection did not change, we must manually trigger the reload
                if (beforePopulate == afterPopulate && afterPopulate != null)
                {
                    LbIndices_SelectionChanged(LbIndices, null);
                }

                TbStatusLeft.Text = "Application reload complete.";
            }
            catch (Exception ex)
            {
                TbStatusLeft.Text = "Reload failed: " + ex.Message;
                Console.WriteLine("[ERROR] ReloadAppAsync failed: " + ex.Message);
                throw;
            }
        }

        private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            BtnRefresh.IsEnabled = false;
            try
            {
                await ReloadAppAsync();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Error reloading application: " + ex.Message, "Reload Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                BtnRefresh.IsEnabled = true;
            }
        }

        private IEnumerable<string> GetCandidateWatchlistPaths(bool onlyExisting)
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. App output directory (e.g., bin\Debug)
            try { paths.Add(Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "strategy_watchlist.csv"))); } catch {}
            // 2. Parent directory (e.g., bin)
            try { paths.Add(Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\strategy_watchlist.csv"))); } catch {}
            // 3. Grandparent directory (e.g., hedger_app)
            try { paths.Add(Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\strategy_watchlist.csv"))); } catch {}
            // 4. Great-grandparent directory (e.g., tradingview_charts)
            try { paths.Add(Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\..\strategy_watchlist.csv"))); } catch {}

            if (onlyExisting)
            {
                var existingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in paths)
                {
                    if (File.Exists(p)) existingPaths.Add(p);
                }
                paths = existingPaths;
            }

            // 5. Python app copy (searched relatively from parent directories)
            string currentDir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < 5; i++)
            {
                try
                {
                    string candidate = Path.GetFullPath(Path.Combine(currentDir, @"strategy_viewver\fyers_desktop_app-main\strategy_watchlist.csv"));
                    if (File.Exists(candidate))
                    {
                        paths.Add(candidate);
                    }
                }
                catch {}

                try
                {
                    string parent = Path.GetDirectoryName(currentDir);
                    if (string.IsNullOrEmpty(parent) || parent == currentDir) break;
                    currentDir = parent;
                }
                catch
                {
                    break;
                }
            }

            return paths;
        }

        private void BtnToggleLayout_Click(object sender, RoutedEventArgs e)
        {
            _isSideBySide = !_isSideBySide;
            if (_isSideBySide)
            {
                BtnToggleLayout.Content = "◫ Vertical Charts";
                BtnToggleLayout.Background = new SolidColorBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString("#FF9800")); // Orange when active

                // Hide sidebar and splitter
                SidebarBorder.Visibility = Visibility.Collapsed;
                SidebarSplitter.Visibility = Visibility.Collapsed;

                // Adjust column definitions (must set MinWidth to 0 to override WPF constraints)
                GridMainWorkspace.ColumnDefinitions[0].MinWidth = 0;
                GridMainWorkspace.ColumnDefinitions[0].Width = new GridLength(0);
                GridMainWorkspace.ColumnDefinitions[1].Width = new GridLength(0);

                // Send layout message to WebView2
                if (_webViewsReady && WebChartsDashboard != null && WebChartsDashboard.CoreWebView2 != null)
                {
                    WebChartsDashboard.CoreWebView2.ExecuteScriptAsync("if(typeof setLayout === 'function') setLayout('side-by-side');");
                }
                if (_strategyWebViewReady && WebStrategyDashboard != null && WebStrategyDashboard.CoreWebView2 != null)
                {
                    WebStrategyDashboard.CoreWebView2.ExecuteScriptAsync("if(typeof setLayout === 'function') setLayout('side-by-side');");
                }
            }
            else
            {
                BtnToggleLayout.Content = "◫ Side-by-Side";
                BtnToggleLayout.Background = new SolidColorBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString("#9C27B0")); // Purple default

                // Show sidebar and splitter
                SidebarBorder.Visibility = Visibility.Visible;
                SidebarSplitter.Visibility = Visibility.Visible;

                // Restore columns and their MinWidth constraint
                GridMainWorkspace.ColumnDefinitions[0].MinWidth = 220;
                GridMainWorkspace.ColumnDefinitions[0].Width = new GridLength(280);
                GridMainWorkspace.ColumnDefinitions[1].Width = new GridLength(4);

                // Send layout message to WebView2
                if (_webViewsReady && WebChartsDashboard != null && WebChartsDashboard.CoreWebView2 != null)
                {
                    WebChartsDashboard.CoreWebView2.ExecuteScriptAsync("if(typeof setLayout === 'function') setLayout('vertical');");
                }
                if (_strategyWebViewReady && WebStrategyDashboard != null && WebStrategyDashboard.CoreWebView2 != null)
                {
                    WebStrategyDashboard.CoreWebView2.ExecuteScriptAsync("if(typeof setLayout === 'function') setLayout('vertical');");
                }
            }
        }

        private void BtnIvChart_Click(object sender, RoutedEventArgs e)
        {
            if (LbIndices == null || LbIndices.SelectedItem == null)
            {
                MessageBox.Show("Please select an underlying index first.", "No Index", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (expiry_combo == null || expiry_combo.SelectedItem == null)
            {
                MessageBox.Show("Please select an expiry date first.", "No Expiry", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (LbCeList == null || LbCeList.SelectedItem == null)
            {
                MessageBox.Show("Please select a strike price first.", "No Strike", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string indexName = LbIndices.SelectedItem.ToString();
            string expiry = expiry_combo.SelectedItem.ToString();
            double strike = (LbCeList.SelectedItem as StrikeViewRow).Strike;

            string resolution = "15";
            if (CbResolution != null && CbResolution.SelectedItem is ComboBoxItem)
            {
                var tagObj = (CbResolution.SelectedItem as ComboBoxItem).Tag;
                if (tagObj != null)
                {
                    resolution = tagObj.ToString();
                }
            }

            int days = 30;
            if (TxtHistoryDays != null)
            {
                int.TryParse(TxtHistoryDays.Text, out days);
            }

            var availableExpiries = expiry_combo.ItemsSource as List<string>;
            string underlyingSymbol = GetIndexFyersSymbol(indexName);

            var ivWin = new IvChartWindow(indexName, strike, expiry, resolution, days, _fyersClient, _allOptionTokens, availableExpiries, underlyingSymbol);
            ivWin.Owner = this;
            ivWin.Show();
        }

        private async void BtnLogin_Click(object sender, RoutedEventArgs e)
        {
            _fyersClient.LoadToken();
            if (string.IsNullOrEmpty(_fyersClient.KotakConsumerKey))
            {
                MessageBox.Show(
                    "Please configure Kotak Consumer Key in Settings first.",
                    "Configuration Required",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning
                );
                return;
            }

            BtnLogin.IsEnabled = false;
            try
            {
                await RunKotakInstrumentSyncAsync();
            }
            finally
            {
                BtnLogin.IsEnabled = true;
            }
        }

        private async Task RunKotakInstrumentSyncAsync()
        {
            BorderTopControlBar.Visibility = Visibility.Collapsed;
            GridMainWorkspace.Visibility = Visibility.Collapsed;
            BorderBottomStatusBar.Visibility = Visibility.Collapsed;
            GridLoginOverlay.Visibility = Visibility.Visible;
            TbLoginOverlayStatus.Text = "Syncing Kotak Neo masterscrip instruments...";

            await Task.Delay(100);

            try
            {
                _fyersClient.LoadToken();
                await _fyersClient.DownloadAndCombineInstrumentsAsync(msg =>
                {
                    Dispatcher.Invoke((Action)(() =>
                    {
                        TbStatusLeft.Text = msg;
                        TbLoginOverlayStatus.Text = msg;
                    }));
                });

                TbLoginOverlayStatus.Text = "Loading Kotak instrument tokens into memory...";
                await Task.Run(() => _fyersClient.PreloadInstrumentTokens());

                await ReloadAppAsync();
                TbStatusLeft.Text = "Kotak Neo instruments synced (no-login mode).";
            }
            catch (Exception ex)
            {
                TbStatusLeft.Text = "Kotak sync failed: " + ex.Message;
                MessageBox.Show("Failed to sync Kotak Neo instruments:\n" + ex.Message, "Sync Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                BorderTopControlBar.Visibility = Visibility.Visible;
                GridMainWorkspace.Visibility = Visibility.Visible;
                BorderBottomStatusBar.Visibility = Visibility.Visible;
                GridLoginOverlay.Visibility = Visibility.Collapsed;
            }
        }

        private async Task PerformLoginAndDownloadAsync(string appId, string appSecret, string redirectUri, string tokenPath)
        {
            int port = 8060;
            try
            {
                var uri = new Uri(redirectUri);
                port = uri.Port;
            }
            catch { }

            string prefix = string.Format("http://127.0.0.1:{0}/", port);
            var listener = new System.Net.HttpListener();
            listener.Prefixes.Add(prefix);

            try
            {
                listener.Start();
            }
            catch (Exception ex)
            {
                TbStatusLeft.Text = "Login error: Failed to start local listener. " + ex.Message;
                MessageBox.Show("Failed to start local login listener on prefix " + prefix + "\nError: " + ex.Message, "Listener Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            string authUrl = string.Format(
                "https://api-t1.fyers.in/api/v3/generate-authcode?client_id={0}&redirect_uri={1}&response_type=code&state=state",
                Uri.EscapeDataString(appId),
                Uri.EscapeDataString(redirectUri)
            );

            TbStatusLeft.Text = "Opening browser for Fyers login authentication...";
            Dispatcher.Invoke((Action)(() => { TbLoginOverlayStatus.Text = "Opening browser for Fyers authentication...\nPlease log in in your browser."; }));
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = authUrl,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] Failed to open browser: " + ex.Message);
                Clipboard.SetText(authUrl);
                MessageBox.Show("Failed to open browser automatically. The authentication URL has been copied to your clipboard.\n\nPlease open it in your browser manually:\n" + authUrl, "Login Help", MessageBoxButton.OK, MessageBoxImage.Information);
            }

            var contextTask = listener.GetContextAsync();
            var timeoutTask = Task.Delay(120000); // 2 minutes

            var completedTask = await Task.WhenAny(contextTask, timeoutTask);
            if (completedTask == timeoutTask)
            {
                try { listener.Stop(); } catch { }
                try { listener.Close(); } catch { }
                TbStatusLeft.Text = "Login timed out. Please try again.";
                MessageBox.Show("Login authentication timed out (2 minutes limit). Please try again.", "Timeout", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            System.Net.HttpListenerContext context = await contextTask;
            System.Net.HttpListenerRequest request = context.Request;
            System.Net.HttpListenerResponse response = context.Response;

            string authCode = request.QueryString["auth_code"];
            string responseString = "";

            if (string.IsNullOrEmpty(authCode))
            {
                responseString = "<html><body><h2>Login Failed!</h2><p>No auth_code was found in the redirect request.</p></body></html>";
                byte[] buffer = System.Text.Encoding.UTF8.GetBytes(responseString);
                response.ContentLength64 = buffer.Length;
                using (var output = response.OutputStream)
                {
                    await output.WriteAsync(buffer, 0, buffer.Length);
                }
                try { listener.Stop(); } catch { }
                try { listener.Close(); } catch { }
                TbStatusLeft.Text = "Login failed: No auth_code received.";
                MessageBox.Show("No auth_code parameter found in redirect URL. Login failed.", "Login Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            responseString = "<html><head><title>Fyers Login Success</title><style>body { font-family: sans-serif; background-color: #121212; color: #ffffff; text-align: center; padding-top: 50px; } h2 { color: #007ACC; }</style></head><body><h2>Login Successful!</h2><p>Authentication code received. The app is downloading instrument files. You can close this tab now.</p></body></html>";
            byte[] successBuffer = System.Text.Encoding.UTF8.GetBytes(responseString);
            response.ContentLength64 = successBuffer.Length;
            using (var output = response.OutputStream)
            {
                await output.WriteAsync(successBuffer, 0, successBuffer.Length);
            }
            try { listener.Stop(); } catch { }
            try { listener.Close(); } catch { }

            TbStatusLeft.Text = "Exchanging auth code for access token...";
            Dispatcher.Invoke((Action)(() => { TbLoginOverlayStatus.Text = "Exchanging auth code for access token..."; }));
            string accessToken = "";
            try
            {
                accessToken = await _fyersClient.ExchangeAuthCodeForTokenAsync(authCode, appId, appSecret);
            }
            catch (Exception ex)
            {
                TbStatusLeft.Text = "Login error: Token exchange failed.";
                MessageBox.Show("Failed to exchange auth code for access token:\n" + ex.Message, "Authentication Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            try
            {
                File.WriteAllText(tokenPath, accessToken);
                _fyersClient.LoadToken();
            }
            catch (Exception ex)
            {
                TbStatusLeft.Text = "Login error: Failed to save token file.";
                MessageBox.Show("Failed to save access token to file:\n" + ex.Message, "File Write Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            TbStatusLeft.Text = "Downloading and merging instrument files...";
            Dispatcher.Invoke((Action)(() => { TbLoginOverlayStatus.Text = "Downloading and merging instrument files..."; }));
            try
            {
                await _fyersClient.DownloadAndCombineInstrumentsAsync(msg =>
                {
                    Dispatcher.Invoke((Action)(() => {
                        TbStatusLeft.Text = msg;
                        TbLoginOverlayStatus.Text = msg;
                    }));
                });
            }
            catch (Exception ex)
            {
                TbStatusLeft.Text = "Login error: Instrument download failed.";
                MessageBox.Show("Failed to download and combine instrument files:\n" + ex.Message, "Download Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            TbStatusLeft.Text = "Loading instrument tokens into memory...";
            Dispatcher.Invoke((Action)(() => { TbLoginOverlayStatus.Text = "Loading instrument tokens into memory..."; }));
            await Task.Run(() => _fyersClient.PreloadInstrumentTokens());

            // Full reload of WebSocket, UI, theme, underlyings, strikes, and charts
            await ReloadAppAsync();

            TbStatusLeft.Text = "Login successful! Fyers token and instruments updated.";
        }

        private async Task RunAutoLoginAsync()
        {
            // Show overlay and hide other controls to avoid WebView2 airspace conflicts
            BorderTopControlBar.Visibility = Visibility.Collapsed;
            GridMainWorkspace.Visibility = Visibility.Collapsed;
            BorderBottomStatusBar.Visibility = Visibility.Collapsed;
            GridLoginOverlay.Visibility = Visibility.Visible;

            // Yield control to let WPF render the overlay immediately
            await Task.Delay(100);

            // Load settings
            _settings = SettingsManager.Load();
            string appId = _settings.AppId;
            string appSecret = _settings.AppSecret;
            string redirectUri = _settings.RedirectUri;

            if (string.IsNullOrEmpty(appId) || string.IsNullOrEmpty(appSecret) || string.IsNullOrEmpty(redirectUri))
            {
                TbLoginOverlayStatus.Text = "Configuration required. Please configure settings.";
                MessageBox.Show(
                    "Please configure Fyers App ID, App Secret, and Redirect URI in Settings first.",
                    "Configuration Required",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning
                );
                
                var settingsWin = new SettingsWindow();
                settingsWin.Owner = this;
                if (settingsWin.ShowDialog() == true)
                {
                    _settings = SettingsManager.Load();
                    appId = _settings.AppId;
                    appSecret = _settings.AppSecret;
                    redirectUri = _settings.RedirectUri;
                }
                
                if (string.IsNullOrEmpty(appId) || string.IsNullOrEmpty(appSecret) || string.IsNullOrEmpty(redirectUri))
                {
                    Application.Current.Shutdown();
                    return;
                }
            }

            string tokenPath = _fyersClient.GetTokenFilePath();
            
            try
            {
                await PerformAutoLoginAndDownloadAsync(appId, appSecret, redirectUri, tokenPath);
            }
            catch (Exception ex)
            {
                TbLoginOverlayStatus.Text = "Login failed: " + ex.Message;
                MessageBox.Show("Automatic login failed:\n" + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                Application.Current.Shutdown();
            }
            finally
            {
                // Show other controls and hide overlay
                BorderTopControlBar.Visibility = Visibility.Visible;
                GridMainWorkspace.Visibility = Visibility.Visible;
                BorderBottomStatusBar.Visibility = Visibility.Visible;
                GridLoginOverlay.Visibility = Visibility.Collapsed;
            }
        }

        private async Task PerformAutoLoginAndDownloadAsync(string appId, string appSecret, string redirectUri, string tokenPath)
        {
            int port = 8060;
            try
            {
                var uri = new Uri(redirectUri);
                port = uri.Port;
            }
            catch { }

            string prefix = string.Format("http://127.0.0.1:{0}/", port);
            var listener = new System.Net.HttpListener();
            listener.Prefixes.Add(prefix);

            try
            {
                listener.Start();
            }
            catch (Exception ex)
            {
                Dispatcher.Invoke((Action)(() => {
                    TbLoginOverlayStatus.Text = "Listener error: " + ex.Message;
                }));
                throw new Exception("Failed to start local login listener on prefix " + prefix + ". " + ex.Message);
            }

            string authUrl = string.Format(
                "https://api-t1.fyers.in/api/v3/generate-authcode?client_id={0}&redirect_uri={1}&response_type=code&state=state",
                Uri.EscapeDataString(appId),
                Uri.EscapeDataString(redirectUri)
            );

            Dispatcher.Invoke((Action)(() => {
                TbLoginOverlayStatus.Text = "Opening browser for Fyers authentication...\nPlease log in in your browser window.";
            }));

            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = authUrl,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] Failed to open browser: " + ex.Message);
                Clipboard.SetText(authUrl);
                MessageBox.Show("Failed to open browser automatically. The authentication URL has been copied to your clipboard.\n\nPlease open it in your browser manually:\n" + authUrl, "Login Help", MessageBoxButton.OK, MessageBoxImage.Information);
            }

            var contextTask = listener.GetContextAsync();
            var timeoutTask = Task.Delay(120000); // 2 minutes

            var completedTask = await Task.WhenAny(contextTask, timeoutTask);
            if (completedTask == timeoutTask)
            {
                try { listener.Stop(); } catch { }
                try { listener.Close(); } catch { }
                throw new TimeoutException("Authentication timed out (2 minutes limit).");
            }

            System.Net.HttpListenerContext context = await contextTask;
            System.Net.HttpListenerRequest request = context.Request;
            System.Net.HttpListenerResponse response = context.Response;

            string authCode = request.QueryString["auth_code"];
            string responseString = "";

            if (string.IsNullOrEmpty(authCode))
            {
                responseString = "<html><body><h2>Login Failed!</h2><p>No auth_code was found in the redirect request.</p></body></html>";
                byte[] buffer = System.Text.Encoding.UTF8.GetBytes(responseString);
                response.ContentLength64 = buffer.Length;
                using (var output = response.OutputStream)
                {
                    await output.WriteAsync(buffer, 0, buffer.Length);
                }
                try { listener.Stop(); } catch { }
                try { listener.Close(); } catch { }
                throw new Exception("No auth_code parameter found in redirect URL.");
            }

            responseString = "<html><head><title>Fyers Login Success</title><style>body { font-family: sans-serif; background-color: #121212; color: #ffffff; text-align: center; padding-top: 50px; } h2 { color: #007ACC; }</style></head><body><h2>Login Successful!</h2><p>Authentication code received. The app is downloading instrument files. You can close this tab now.</p></body></html>";
            byte[] successBuffer = System.Text.Encoding.UTF8.GetBytes(responseString);
            response.ContentLength64 = successBuffer.Length;
            using (var output = response.OutputStream)
            {
                await output.WriteAsync(successBuffer, 0, successBuffer.Length);
            }
            try { listener.Stop(); } catch { }
            try { listener.Close(); } catch { }

            Dispatcher.Invoke((Action)(() => {
                TbLoginOverlayStatus.Text = "Exchanging auth code for access token...";
            }));

            string accessToken = await _fyersClient.ExchangeAuthCodeForTokenAsync(authCode, appId, appSecret);

            File.WriteAllText(tokenPath, accessToken);
            _fyersClient.LoadToken();

            Dispatcher.Invoke((Action)(() => {
                TbLoginOverlayStatus.Text = "Downloading and merging instrument files...";
            }));

            bool downloadTimedOut = false;
            var downloadTask = _fyersClient.DownloadAndCombineInstrumentsAsync(msg =>
            {
                Dispatcher.Invoke((Action)(() => {
                    if (!downloadTimedOut)
                    {
                        TbLoginOverlayStatus.Text = msg;
                    }
                    else
                    {
                        TbStatusLeft.Text = "[Bg Download] " + msg;
                    }
                }));
            });

            var downloadTimeoutTask = Task.Delay(10000); // 10 seconds timeout
            var finishedTask = await Task.WhenAny(downloadTask, downloadTimeoutTask);

            if (finishedTask == downloadTimeoutTask)
            {
                downloadTimedOut = true;
                Dispatcher.Invoke((Action)(() => {
                    TbStatusLeft.Text = "Instrument download taking too long. Continuing in background; loading application...";
                }));

                // Preload existing instrument tokens if available
                await Task.Run((Action)(() => _fyersClient.PreloadInstrumentTokens()));

                // Full reload of WebSocket, UI, theme, underlyings, strikes, and charts
                await ReloadAppAsync();

                // Setup background completion handler
                var backgroundTask = downloadTask.ContinueWith(async t =>
                {
                    if (t.IsFaulted)
                    {
                        Dispatcher.Invoke((Action)(() => {
                            string errMsg = "Unknown error";
                            if (t.Exception != null)
                            {
                                if (t.Exception.InnerException != null)
                                {
                                    errMsg = t.Exception.InnerException.Message;
                                }
                                else
                                {
                                    errMsg = t.Exception.Message;
                                }
                            }
                            TbStatusLeft.Text = "Background instrument download failed: " + errMsg;
                        }));
                    }
                    else
                    {
                        Dispatcher.Invoke((Action)(() => {
                            TbStatusLeft.Text = "Background download completed. Loading tokens...";
                        }));
                        await Task.Run((Action)(() => _fyersClient.PreloadInstrumentTokens()));
                        Dispatcher.Invoke((Action)(() => {
                            TbStatusLeft.Text = "Background instruments loaded. Refreshing charts...";
                            RefreshChartsAsync();
                        }));
                    }
                });
            }
            else
            {
                // Await task to propagate any exceptions
                await downloadTask;

                Dispatcher.Invoke((Action)(() => {
                    TbLoginOverlayStatus.Text = "Loading instrument tokens into memory...";
                }));

                await Task.Run((Action)(() => _fyersClient.PreloadInstrumentTokens()));

                // Full reload of WebSocket, UI, theme, underlyings, strikes, and charts
                await ReloadAppAsync();

                Dispatcher.Invoke((Action)(() => {
                    TbStatusLeft.Text = "Auto login completed successfully. Welcome!";
                }));
            }
        }

        private void BtnCancelAutoLogin_Click(object sender, RoutedEventArgs e)
        {
            Application.Current.Shutdown();
        }

        private void BtnSettings_Click(object sender, RoutedEventArgs e)
        {
            var settingsWin = new SettingsWindow();
            settingsWin.Owner = this;
            if (settingsWin.ShowDialog() == true)
            {
                // Reload saved settings
                _settings = SettingsManager.Load();
                _fyersClient.AppId = !string.IsNullOrEmpty(_settings.AppId) ? _settings.AppId : (_settings.KotakConsumerKey ?? "");

                // Apply UI configurations and theme reactively
                ApplySavedSettings();

                // Re-render active option & straddle plots
                RefreshChartsAsync();
            }
        }

        private ApiMonitorWindow _apiMonitorWindow = null;

        private void BtnApiMonitor_Click(object sender, RoutedEventArgs e)
        {
            if (_apiMonitorWindow == null || !_apiMonitorWindow.IsLoaded)
            {
                _apiMonitorWindow = new ApiMonitorWindow();
                _apiMonitorWindow.Owner = this;
                _apiMonitorWindow.Closed += (s, args) => _apiMonitorWindow = null;
                _apiMonitorWindow.Show();
            }
            else
            {
                if (_apiMonitorWindow.WindowState == WindowState.Minimized)
                {
                    _apiMonitorWindow.WindowState = WindowState.Normal;
                }
                _apiMonitorWindow.Activate();
            }
        }

        private void BtnLogs_Click(object sender, RoutedEventArgs e)
        {
            var logWin = new LogWindow();
            logWin.Owner = this;
            logWin.ShowDialog();
        }

        private void WebChartsDashboard_WebMessageReceived(object sender, Microsoft.Web.WebView2.Core.CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                string json = e.WebMessageAsJson;
                var message = Newtonsoft.Json.JsonConvert.DeserializeObject<dynamic>(json);
                if (message != null)
                {
                    if (message.action == "draft_order")
                    {
                        string optionType = message.optionType;
                        string side = message.side;
                        int multiplier = 1;
                        if (message.multiplier != null)
                        {
                            int.TryParse(message.multiplier.ToString(), out multiplier);
                        }

                        if (string.Equals(optionType, "STRADDLE", StringComparison.OrdinalIgnoreCase))
                        {
                            ExecuteDraftOrder(side, multiplier);
                        }
                        else
                        {
                            ExecuteOptionDraftOrder(optionType, side, multiplier);
                        }
                    }
                    else if (message.action == "fetch_margins")
                    {
                        FetchAndRenderBrokerMargins();
                    }
                    else if (message.action == "log")
                    {
                        Console.WriteLine("[JS LOG - CHARTS] " + message.message);
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] WebMessageReceived failed: " + ex.Message);
            }
        }

        private async void ExecuteOptionDraftOrder(string optionType, string side, int multiplier = 1)
        {
            string indexName = "";
            double strike = 0;
            string optionSymbol = "";
            double ltp = 0;
            int lotSize = 15;
            string selectedExpiry = "";

            bool aborted = false;
            Dispatcher.Invoke(new Action(() =>
            {
                if (LbIndices.SelectedItem == null || LbCeList.SelectedItem == null || LbPeList.SelectedItem == null) return;
                indexName = LbIndices.SelectedItem.ToString();
                double ceStrike = (LbCeList.SelectedItem as StrikeViewRow).Strike;
                double peStrike = (LbPeList.SelectedItem as StrikeViewRow).Strike;
                strike = optionType == "CE" ? ceStrike : peStrike;

                optionSymbol = optionType == "CE" ? _currentCeSymbol : _currentPeSymbol;
                ltp = optionType == "CE" ? _latestCeLtp : _latestPeLtp;
                selectedExpiry = _selectedExpiry ?? "";

                if (!string.IsNullOrEmpty(optionSymbol))
                {
                    bool isDuplicate = _draftPositions.Any(dp => dp.Status == "OPEN" && string.Equals(dp.fyers_trading_symbol, optionSymbol, StringComparison.OrdinalIgnoreCase));
                    if (isDuplicate)
                    {
                        var confirm = MessageBox.Show(
                            string.Format("The option leg {0} is already present in an active draft strategy.\n\nDo you still want to enter this trade?", optionSymbol),
                            "Duplicate Leg Warning",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Warning);
                        if (confirm != MessageBoxResult.Yes)
                        {
                            aborted = true;
                        }
                    }
                }
            }));

            if (aborted || string.IsNullOrEmpty(optionSymbol) || ltp <= 0) return;

            // Resolve lot size dynamically
            if (_allOptionTokens != null && _allOptionTokens.Count > 0)
            {
                var token = _allOptionTokens.FirstOrDefault(t => t.Strike == strike && t.InstrumentType == optionType);
                if (!string.IsNullOrEmpty(token.TradingSymbol) && token.LotSize > 0) lotSize = token.LotSize;
            }
            if (lotSize <= 0) lotSize = GetDefaultLotSizeForIndex(indexName);

            int qtyToTrade = lotSize * multiplier;
            double marginUsed = ltp * qtyToTrade;
            int sideVal = string.Equals(side, "BUY", StringComparison.OrdinalIgnoreCase) ? 1 : -1;
            try
            {
                var marginOrders = new List<object>
                {
                    new
                    {
                        symbol = optionSymbol,
                        qty = qtyToTrade,
                        side = sideVal,
                        type = 2,
                        productType = "MARGIN",
                        limitPrice = 0,
                        stopLossPrice = 0
                    }
                };
                double apiMargin = await _fyersClient.GetMultiOrderMarginAsync(marginOrders);
                if (apiMargin > 0)
                {
                    marginUsed = apiMargin;
                }
                else
                {
                    if (sideVal == 1) marginUsed = ltp * qtyToTrade;
                    else marginUsed = ltp * qtyToTrade * 12.0;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] Failed to query draft option margin: " + ex.Message);
            }

            Dispatcher.Invoke(new Action(() =>
            {
                string selectedResolution = "5m";
                var item = CbResolution.SelectedItem as ComboBoxItem;
                if (item != null)
                {
                    selectedResolution = item.Content.ToString();
                }

                var details = new Dictionary<string, string>();
                details["fyers_trading_symbol"] = optionSymbol;
                details["Side"] = side;
                details["Qty"] = multiplier.ToString();
                details["Price"] = ltp.ToString();
                details["Trade_Tag"] = optionType; // CE or PE
                details["expiry"] = selectedExpiry;
                details["strike"] = strike.ToString();
                details["instrument_type"] = optionType;
                details["exchange"] = (optionSymbol.StartsWith("BSE:", StringComparison.OrdinalIgnoreCase) || optionSymbol.StartsWith("bse_", StringComparison.OrdinalIgnoreCase)) ? "BSE_FO" : "NSE_FO";
                details["name"] = string.Format("{0}_{1}_{2}{3}", indexName, selectedExpiry, strike, optionType);
                details["lot_size"] = lotSize.ToString();
                details["max_profit"] = "0";
                details["max_loss"] = "0";
                details["margin_used"] = Math.Round(marginUsed, 2).ToString();
                details["strategy_entry_price"] = ltp.ToString();
                details["strategy_stop_loss"] = "0";
                details["sl_type"] = "SL on Candle Close";
                details["strategy_timeframe"] = selectedResolution;
                details["sl_execution_type"] = "Manual SL Execute";
                details["broker_name"] = "Kotak Neo";

                var res = DraftTrader.LogTrade(details);
                LoadOpenDraftTrades();

                _tradesLog.Add(string.Format("[{0:HH:mm:ss}] DRAFT ORDER EXECUTED - {1} {2} {3} {4} @ Rs {5:N2} | Lot: {6} | Status: {7}", 
                    DateTime.Now, side, indexName, strike, optionType, ltp, qtyToTrade, res.Item2));

                // Navigate to Draft Trades tab automatically
                TabMainCharts.SelectedIndex = 3;
            }));
        }

        private void BtnDraftBuy_Click(object sender, RoutedEventArgs e)
        {
            ExecuteDraftOrder("BUY");
        }

        private void BtnDraftSell_Click(object sender, RoutedEventArgs e)
        {
            ExecuteDraftOrder("SELL");
        }

        private async void ExecuteDraftOrder(string side, int multiplier = 1)
        {
            string indexName = "";
            double strike = 0;
            string selectedExpiry = "";
            double latestStraddlePrice = 0;

            Dispatcher.Invoke(new Action(() =>
            {
                if (LbIndices.SelectedItem == null || LbCeList.SelectedItem == null) return;
                indexName = LbIndices.SelectedItem.ToString();
                strike = (LbCeList.SelectedItem as StrikeViewRow).Strike;
                selectedExpiry = _selectedExpiry ?? "";
                latestStraddlePrice = _latestStraddlePrice;
            }));

            if (string.IsNullOrEmpty(indexName) || strike <= 0) return;

            // Resolve lot size dynamically from active tokens
            int lotSize = 15;
            if (_allOptionTokens != null && _allOptionTokens.Count > 0)
            {
                var token = _allOptionTokens.FirstOrDefault(t => t.Strike == strike);
                if (token.LotSize > 0) lotSize = token.LotSize;
            }
            if (lotSize <= 0) lotSize = GetDefaultLotSizeForIndex(indexName);

            // Resolve actual option symbols to query Fyers API
            string resolvedCeSymbol = "";
            string resolvedPeSymbol = "";
            if (_allOptionTokens != null)
            {
                var ceToken = _allOptionTokens.FirstOrDefault(t => t.Strike == strike && t.InstrumentType == "CE");
                if (!string.IsNullOrEmpty(ceToken.TradingSymbol)) resolvedCeSymbol = ceToken.TradingSymbol;

                var peToken = _allOptionTokens.FirstOrDefault(t => t.Strike == strike && t.InstrumentType == "PE");
                if (!string.IsNullOrEmpty(peToken.TradingSymbol)) resolvedPeSymbol = peToken.TradingSymbol;
            }

            bool aborted = false;
            if (!string.IsNullOrEmpty(resolvedCeSymbol) || !string.IsNullOrEmpty(resolvedPeSymbol))
            {
                Dispatcher.Invoke(new Action(() =>
                {
                    bool ceDuplicate = !string.IsNullOrEmpty(resolvedCeSymbol) && _draftPositions.Any(dp => dp.Status == "OPEN" && string.Equals(dp.fyers_trading_symbol, resolvedCeSymbol, StringComparison.OrdinalIgnoreCase));
                    bool peDuplicate = !string.IsNullOrEmpty(resolvedPeSymbol) && _draftPositions.Any(dp => dp.Status == "OPEN" && string.Equals(dp.fyers_trading_symbol, resolvedPeSymbol, StringComparison.OrdinalIgnoreCase));
                    
                    if (ceDuplicate || peDuplicate)
                    {
                        string dupMsg = "";
                        if (ceDuplicate && peDuplicate)
                        {
                            dupMsg = string.Format("Both legs ({0} and {1}) are already present in active draft strategies.", resolvedCeSymbol, resolvedPeSymbol);
                        }
                        else if (ceDuplicate)
                        {
                            dupMsg = string.Format("The CE leg {0} is already present in an active draft strategy.", resolvedCeSymbol);
                        }
                        else
                        {
                            dupMsg = string.Format("The PE leg {0} is already present in an active draft strategy.", resolvedPeSymbol);
                        }

                        var confirm = MessageBox.Show(
                            dupMsg + "\n\nDo you still want to enter this trade?",
                            "Duplicate Leg Warning",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Warning);
                            
                        if (confirm != MessageBoxResult.Yes)
                        {
                            aborted = true;
                        }
                    }
                }));
            }
            if (aborted) return;

            // Fetch live option quotes to resolve exact premiums at entry
            double cePrice = 0;
            double pePrice = 0;
            if (!string.IsNullOrEmpty(resolvedCeSymbol) || !string.IsNullOrEmpty(resolvedPeSymbol))
            {
                var symbols = new List<string>();
                if (!string.IsNullOrEmpty(resolvedCeSymbol)) symbols.Add(resolvedCeSymbol);
                if (!string.IsNullOrEmpty(resolvedPeSymbol)) symbols.Add(resolvedPeSymbol);

                try
                {
                    var quotes = await _fyersClient.GetQuotesAsync(symbols);
                    if (quotes != null)
                    {
                        QuoteData quote;
                        if (!string.IsNullOrEmpty(resolvedCeSymbol) && quotes.TryGetValue(resolvedCeSymbol, out quote) && quote.LastPrice > 0)
                        {
                            cePrice = quote.LastPrice;
                        }
                        if (!string.IsNullOrEmpty(resolvedPeSymbol) && quotes.TryGetValue(resolvedPeSymbol, out quote) && quote.LastPrice > 0)
                        {
                            pePrice = quote.LastPrice;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[WARNING] Failed to fetch quotes in ExecuteDraftOrder: " + ex.Message);
                }
            }

            // Fallback to latest local prices or split straddle premium
            if (cePrice <= 0) cePrice = _latestCeLtp;
            if (pePrice <= 0) pePrice = _latestPeLtp;
            if (cePrice <= 0 || pePrice <= 0)
            {
                if (cePrice <= 0 && pePrice <= 0)
                {
                    cePrice = latestStraddlePrice / 2;
                    pePrice = latestStraddlePrice / 2;
                }
                else if (cePrice <= 0)
                {
                    cePrice = Math.Max(0.05, latestStraddlePrice - pePrice);
                }
                else
                {
                    pePrice = Math.Max(0.05, latestStraddlePrice - cePrice);
                }
            }

            int qtyToTrade = lotSize * multiplier;
            double marginUsed = (cePrice + pePrice) * qtyToTrade;
            int sideVal = string.Equals(side, "BUY", StringComparison.OrdinalIgnoreCase) ? 1 : -1;
            try
            {
                if (!string.IsNullOrEmpty(resolvedCeSymbol) && !string.IsNullOrEmpty(resolvedPeSymbol))
                {
                    var orders = new List<object>
                    {
                        new { symbol = resolvedCeSymbol, qty = qtyToTrade, side = sideVal, type = 2, productType = "MARGIN", limitPrice = 0, stopLossPrice = 0 },
                        new { symbol = resolvedPeSymbol, qty = qtyToTrade, side = sideVal, type = 2, productType = "MARGIN", limitPrice = 0, stopLossPrice = 0 }
                    };
                    double apiMargin = await _fyersClient.GetMultiOrderMarginAsync(orders);
                    if (apiMargin > 0)
                    {
                        marginUsed = apiMargin;
                    }
                    else
                    {
                        if (sideVal == 1) marginUsed = (cePrice + pePrice) * qtyToTrade;
                        else marginUsed = (cePrice + pePrice) * qtyToTrade * 12.0;
                    }
                }
                else
                {
                    if (sideVal == 1) marginUsed = (cePrice + pePrice) * qtyToTrade;
                    else marginUsed = (cePrice + pePrice) * qtyToTrade * 12.0;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] Failed to query draft straddle margin: " + ex.Message);
            }

            // Generate unique group ID
            string gid = "STRAT_" + Guid.NewGuid().ToString().Substring(0, 8);

            Dispatcher.Invoke(new Action(() =>
            {
                string selectedResolution = "5m";
                var item = CbResolution.SelectedItem as ComboBoxItem;
                if (item != null)
                {
                    selectedResolution = item.Content.ToString();
                }

                var detailsList = new List<Dictionary<string, string>>();

                // CE Leg details
                if (!string.IsNullOrEmpty(resolvedCeSymbol))
                {
                    var details = new Dictionary<string, string>();
                    details["group_id"] = gid;
                    details["Side"] = side;
                    details["Qty"] = multiplier.ToString();
                    details["Price"] = cePrice.ToString();
                    details["Trade_Tag"] = "STRADDLE";
                    details["expiry"] = selectedExpiry;
                    details["strike"] = strike.ToString();
                    details["instrument_type"] = "CE";
                    details["exchange"] = (resolvedCeSymbol.StartsWith("BSE:", StringComparison.OrdinalIgnoreCase) || resolvedCeSymbol.StartsWith("bse_", StringComparison.OrdinalIgnoreCase)) ? "BSE_FO" : "NSE_FO";
                    details["name"] = string.Format("{0}_{1}_{2}_STRADDLE", indexName, selectedExpiry, strike);
                    details["fyers_trading_symbol"] = resolvedCeSymbol;
                    details["lot_size"] = lotSize.ToString();
                    details["max_profit"] = "0";
                    details["max_loss"] = "0";
                    details["margin_used"] = Math.Round(marginUsed, 2).ToString();
                    details["strategy_entry_price"] = latestStraddlePrice.ToString();
                    details["strategy_stop_loss"] = "0";
                    details["sl_type"] = "SL on Candle Close";
                    details["strategy_timeframe"] = selectedResolution;
                    details["sl_execution_type"] = "Manual SL Execute";
                    details["broker_name"] = "Kotak Neo";
                    details["Symbol_Details"] = string.Format("{0} {1} {2} CE", indexName, selectedExpiry, strike);

                    detailsList.Add(details);
                }

                // PE Leg details
                if (!string.IsNullOrEmpty(resolvedPeSymbol))
                {
                    var details = new Dictionary<string, string>();
                    details["group_id"] = gid;
                    details["Side"] = side;
                    details["Qty"] = multiplier.ToString();
                    details["Price"] = pePrice.ToString();
                    details["Trade_Tag"] = "STRADDLE";
                    details["expiry"] = selectedExpiry;
                    details["strike"] = strike.ToString();
                    details["instrument_type"] = "PE";
                    details["exchange"] = (resolvedPeSymbol.StartsWith("BSE:", StringComparison.OrdinalIgnoreCase) || resolvedPeSymbol.StartsWith("bse_", StringComparison.OrdinalIgnoreCase)) ? "BSE_FO" : "NSE_FO";
                    details["name"] = string.Format("{0}_{1}_{2}_STRADDLE", indexName, selectedExpiry, strike);
                    details["fyers_trading_symbol"] = resolvedPeSymbol;
                    details["lot_size"] = lotSize.ToString();
                    details["max_profit"] = "0";
                    details["max_loss"] = "0";
                    details["margin_used"] = "0";
                    details["strategy_entry_price"] = latestStraddlePrice.ToString();
                    details["strategy_stop_loss"] = "0";
                    details["sl_type"] = "SL on Candle Close";
                    details["strategy_timeframe"] = selectedResolution;
                    details["sl_execution_type"] = "Manual SL Execute";
                    details["broker_name"] = "Kotak Neo";
                    details["Symbol_Details"] = string.Format("{0} {1} {2} PE", indexName, selectedExpiry, strike);

                    detailsList.Add(details);
                }

                if (detailsList.Count > 0)
                {
                    var results = DraftTrader.LogTrades(detailsList);
                    LoadOpenDraftTrades();

                    string statusStr = results.Count > 0 ? results[0].Item2 : "OPEN";
                    _tradesLog.Add(string.Format("[{0:HH:mm:ss}] DRAFT ORDER EXECUTED - {1} {2} {3} Straddle @ Rs {4:N2} | Lot: {5} | Status: {6}", 
                        DateTime.Now, side, indexName, strike, latestStraddlePrice, qtyToTrade, statusStr));
                }

                // Navigate to Draft Trades tab automatically
                TabMainCharts.SelectedIndex = 3;
            }));
        }

        private async void FetchAndRenderBrokerMargins()
        {
            if (!_webViewsReady || WebChartsDashboard == null || WebChartsDashboard.CoreWebView2 == null) return;
            if (LbIndices.SelectedItem == null || LbCeList.SelectedItem == null || LbPeList.SelectedItem == null) return;

            try
            {
                TbStatusLeft.Text = "Fetching live broker margin requirements...";

                string indexName = LbIndices.SelectedItem.ToString();
                var ceTokenRow = LbCeList.SelectedItem as StrikeViewRow;
                var peTokenRow = LbPeList.SelectedItem as StrikeViewRow;

                if (ceTokenRow == null || peTokenRow == null) return;

                double ceStrike = ceTokenRow.Strike;
                double peStrike = peTokenRow.Strike;

                string resolvedCeSymbol = null;
                string resolvedPeSymbol = null;

                if (_allOptionTokens != null && _allOptionTokens.Count > 0)
                {
                    var ceTokenObj = _allOptionTokens.FirstOrDefault(t => t.Strike == ceStrike && t.InstrumentType == "CE");
                    var peTokenObj = _allOptionTokens.FirstOrDefault(t => t.Strike == peStrike && t.InstrumentType == "PE");
                    if (!string.IsNullOrEmpty(ceTokenObj.TradingSymbol)) resolvedCeSymbol = ceTokenObj.TradingSymbol;
                    if (!string.IsNullOrEmpty(peTokenObj.TradingSymbol)) resolvedPeSymbol = peTokenObj.TradingSymbol;
                }

                if (string.IsNullOrEmpty(resolvedCeSymbol) || string.IsNullOrEmpty(resolvedPeSymbol)) return;

                // Load lot size dynamically
                int lotSize = 15;
                if (_allOptionTokens != null && _allOptionTokens.Count > 0)
                {
                    var ceTokenObj = _allOptionTokens.FirstOrDefault(t => t.Strike == ceStrike && t.InstrumentType == "CE");
                    if (!string.IsNullOrEmpty(ceTokenObj.TradingSymbol) && ceTokenObj.LotSize > 0) lotSize = ceTokenObj.LotSize;
                }
                if (lotSize <= 0) lotSize = GetDefaultLotSizeForIndex(indexName);

                double latestStraddle = _latestCeLtp + _latestPeLtp;
                double latestCe = _latestCeLtp;
                double latestPe = _latestPeLtp;

                double buyVal = latestStraddle * lotSize;
                double sellMargin = buyVal * 12.0;
                double ceBuyMargin = latestCe * lotSize;
                double ceSellMargin = ceBuyMargin * 12.0;
                double peBuyMargin = latestPe * lotSize;
                double peSellMargin = peBuyMargin * 12.0;

                // Query Fyers pre-flight SPAN Margin Calculator API
                var straddleBuyOrders = new List<object>
                {
                    new { symbol = resolvedCeSymbol, qty = lotSize, side = 1, type = 2, productType = "MARGIN", limitPrice = 0, stopLossPrice = 0 },
                    new { symbol = resolvedPeSymbol, qty = lotSize, side = 1, type = 2, productType = "MARGIN", limitPrice = 0, stopLossPrice = 0 }
                };
                var straddleSellOrders = new List<object>
                {
                    new { symbol = resolvedCeSymbol, qty = lotSize, side = -1, type = 2, productType = "MARGIN", limitPrice = 0, stopLossPrice = 0 },
                    new { symbol = resolvedPeSymbol, qty = lotSize, side = -1, type = 2, productType = "MARGIN", limitPrice = 0, stopLossPrice = 0 }
                };

                double apiStraddleBuy = await _fyersClient.GetMultiOrderMarginAsync(straddleBuyOrders);
                double apiStraddleSell = await _fyersClient.GetMultiOrderMarginAsync(straddleSellOrders);

                if (apiStraddleBuy > 0) buyVal = apiStraddleBuy;
                if (apiStraddleSell > 0) sellMargin = apiStraddleSell;

                var ceBuyOrders = new List<object>
                {
                    new { symbol = resolvedCeSymbol, qty = lotSize, side = 1, type = 2, productType = "MARGIN", limitPrice = 0, stopLossPrice = 0 }
                };
                var ceSellOrders = new List<object>
                {
                    new { symbol = resolvedCeSymbol, qty = lotSize, side = -1, type = 2, productType = "MARGIN", limitPrice = 0, stopLossPrice = 0 }
                };

                double apiCeBuy = await _fyersClient.GetMultiOrderMarginAsync(ceBuyOrders);
                double apiCeSell = await _fyersClient.GetMultiOrderMarginAsync(ceSellOrders);

                if (apiCeBuy > 0) ceBuyMargin = apiCeBuy;
                if (apiCeSell > 0) ceSellMargin = apiCeSell;

                var peBuyOrders = new List<object>
                {
                    new { symbol = resolvedPeSymbol, qty = lotSize, side = 1, type = 2, productType = "MARGIN", limitPrice = 0, stopLossPrice = 0 }
                };
                var peSellOrders = new List<object>
                {
                    new { symbol = resolvedPeSymbol, qty = lotSize, side = -1, type = 2, productType = "MARGIN", limitPrice = 0, stopLossPrice = 0 }
                };

                double apiPeBuy = await _fyersClient.GetMultiOrderMarginAsync(peBuyOrders);
                double apiPeSell = await _fyersClient.GetMultiOrderMarginAsync(peSellOrders);

                if (apiPeBuy > 0) peBuyMargin = apiPeBuy;
                if (apiPeSell > 0) peSellMargin = apiPeSell;

                // Push dynamic HTML element text updates for precise margins (removing "(Est)")
                var straddlePayload = new
                {
                    optionBuyMargin = buyVal,
                    optionSellMargin = sellMargin,
                    isMarginLive = true
                };
                await WebChartsDashboard.CoreWebView2.ExecuteScriptAsync(string.Format("updateMarginValues('straddle', {0});", Newtonsoft.Json.JsonConvert.SerializeObject(straddlePayload)));

                var cePayload = new
                {
                    optionBuyMargin = ceBuyMargin,
                    optionSellMargin = ceSellMargin,
                    isMarginLive = true
                };
                await WebChartsDashboard.CoreWebView2.ExecuteScriptAsync(string.Format("updateMarginValues('ce', {0});", Newtonsoft.Json.JsonConvert.SerializeObject(cePayload)));

                var pePayload = new
                {
                    optionBuyMargin = peBuyMargin,
                    optionSellMargin = peSellMargin,
                    isMarginLive = true
                };
                await WebChartsDashboard.CoreWebView2.ExecuteScriptAsync(string.Format("updateMarginValues('pe', {0});", Newtonsoft.Json.JsonConvert.SerializeObject(pePayload)));

                TbStraddleDetails.Text = string.Format("{0} Straddle (CE:{1} + PE:{2}) | LTP: {3:N2} | Lot: {4} | Buy Margin: Rs {5:N0} (Live) | Sell Margin: Rs {6:N0} (Live)", 
                    indexName, ceStrike, peStrike, latestStraddle, lotSize, buyVal, sellMargin);

                TbStatusLeft.Text = "Broker margins fetched successfully.";
            }
            catch (Exception ex)
            {
                TbStatusLeft.Text = "Fetch margins failed: " + ex.Message;
            }
        }

        private void OnDateChanged(object sender, SelectionChangedEventArgs e)
        {
            RefreshChartsAsync();
        }

        private void OnResolutionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateCandleCountdown();
            RefreshChartsAsync();
            RefreshStrategyChartsAsync();
            SetupBoundaryTimer();
        }

        private void TxtHistoryDays_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (IsLoaded)
            {
                int days;
                if (int.TryParse(TxtHistoryDays.Text, out days) && days > 0)
                {
                    DpStart.SelectedDateChanged -= OnDateChanged;
                    DpStart.SelectedDate = DateTime.Today.AddDays(-days);
                    DpStart.SelectedDateChanged += OnDateChanged;
                    RefreshChartsAsync();
                }
            }
        }

        private void OnIndicatorToggled(object sender, RoutedEventArgs e)
        {
            if (IsLoaded)
            {
                RefreshChartsAsync();
            }
        }

        private void CbVwapMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (IsLoaded)
            {
                if (CbVwapMode != null && CbVwapMode.SelectedItem != null && _settings != null)
                {
                    var item = CbVwapMode.SelectedItem as ComboBoxItem;
                    if (item != null)
                    {
                        _settings.AvwapMode = item.Content.ToString();
                        SettingsManager.Save(_settings);
                    }
                }
                RefreshChartsAsync();
            }
        }

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            string filter = TxtSearch.Text.ToUpper();
            // Show/hide the clear button
            if (BtnClearSearch != null)
                BtnClearSearch.Visibility = string.IsNullOrEmpty(filter) ? Visibility.Collapsed : Visibility.Visible;
            if (string.IsNullOrEmpty(filter))
            {
                LbIndices.Items.Filter = null;
            }
            else
            {
                LbIndices.Items.Filter = (Predicate<object>)(o => o.ToString().ToUpper().Contains(filter));
            }
        }

        private void BtnClearSearch_Click(object sender, RoutedEventArgs e)
        {
            TxtSearch.Clear();
            TxtSearch.Focus();
        }

        private string ResolveTradingSymbolForStrategy(double strike, string type, string expiry)
        {
            string indexName = LbIndices.SelectedItem != null ? LbIndices.SelectedItem.ToString() : "NIFTY";
            var tokens = _fyersClient.LoadInstrumentTokens(indexName, expiry, null);
            if (tokens != null && tokens.Count > 0)
            {
                var token = tokens.FirstOrDefault(t => 
                    t.Strike == strike && 
                    string.Equals(t.InstrumentType, type, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrEmpty(token.TradingSymbol))
                {
                    return token.TradingSymbol;
                }
            }

            return string.Format("MOCK_NSE:{0}{1}{2}{3}", type, expiry.Replace("-", ""), strike, type);
        }

        private string GetScripNameFromSymbol(string symbol)
        {
            if (string.IsNullOrEmpty(symbol)) return "";
            int colonIdx = symbol.IndexOf(':');
            string suffix = colonIdx >= 0 ? symbol.Substring(colonIdx + 1) : symbol;
            
            int firstDigitIdx = 0;
            while (firstDigitIdx < suffix.Length && !char.IsDigit(suffix[firstDigitIdx]))
            {
                firstDigitIdx++;
            }
            
            if (firstDigitIdx > 0 && firstDigitIdx < suffix.Length)
            {
                return suffix.Substring(0, firstDigitIdx).ToUpper();
            }
            return "";
        }

        private int GetDefaultLotSizeForIndex(string indexName)
        {
            if (string.Equals(indexName, "NIFTY", StringComparison.OrdinalIgnoreCase)) return 25;
            if (string.Equals(indexName, "BANKNIFTY", StringComparison.OrdinalIgnoreCase)) return 15;
            if (string.Equals(indexName, "FINNIFTY", StringComparison.OrdinalIgnoreCase)) return 40;
            if (string.Equals(indexName, "SENSEX", StringComparison.OrdinalIgnoreCase)) return 10;
            if (string.Equals(indexName, "BANKEX", StringComparison.OrdinalIgnoreCase)) return 15;
            if (string.Equals(indexName, "MIDCPNIFTY", StringComparison.OrdinalIgnoreCase)) return 75;
            return 25; // Default fallback
        }

        private int GetLotSizeForSymbol(string symbol)
        {
            if (string.IsNullOrEmpty(symbol)) return 25;
            if (_allOptionTokens != null && _allOptionTokens.Count > 0)
            {
                var token = _allOptionTokens.FirstOrDefault(t => string.Equals(t.TradingSymbol, symbol));
                if (token.LotSize > 0) return token.LotSize;
            }
            
            string scripName = GetScripNameFromSymbol(symbol);
            if (string.IsNullOrEmpty(scripName))
            {
                scripName = LbIndices.SelectedItem != null ? LbIndices.SelectedItem.ToString() : "NIFTY";
            }
            
            var allTokens = _fyersClient.LoadInstrumentTokens(scripName, null, null);
            if (allTokens != null && allTokens.Count > 0)
            {
                var token = allTokens.FirstOrDefault(t => string.Equals(t.TradingSymbol, symbol));
                if (token.LotSize > 0) return token.LotSize;

                // Fallback: use lot size of the first token of the same scrip
                var firstToken = allTokens.FirstOrDefault(t => t.LotSize > 0);
                if (firstToken.LotSize > 0) return firstToken.LotSize;
            }
            return GetDefaultLotSizeForIndex(scripName);
        }

        private List<StrategyLeg> GenerateLegsFromConfig(StrategyConfig config)
        {
            var legs = new List<StrategyLeg>();
            if (config == null) return legs;

            if (LbCeList == null || LbPeList == null || LbCeList.SelectedItem == null || LbPeList.SelectedItem == null)
                return legs;

            double ceStrike = (LbCeList.SelectedItem as StrikeViewRow).Strike;
            double peStrike = (LbPeList.SelectedItem as StrikeViewRow).Strike;

            // Helper to resolve and add a symmetrical pair of legs
            Action<double, string, int, string, string> addSymmetricalLegs = (strike, sideStr, qty, expiry, optType) =>
            {
                int side = string.Equals(sideStr, "BUY", StringComparison.OrdinalIgnoreCase) ? 1 : -1;
                string symbol = ResolveTradingSymbolForStrategy(strike, optType, expiry);
                legs.Add(new StrategyLeg
                {
                    Strike = strike,
                    InstrumentType = optType,
                    Quantity = qty,
                    Side = side,
                    Expiry = expiry,
                    TradingSymbol = symbol,
                    EntryPrice = 0
                });
            };

            bool includeCe = _activeStrategyType == "ce" || _activeStrategyType == "combined" || _activeStrategyType == "all";
            bool includePe = _activeStrategyType == "pe" || _activeStrategyType == "combined" || _activeStrategyType == "all";

            // Row 1
            if (includeCe) addSymmetricalLegs(ceStrike, config.Side1, config.Qty1, config.Expiry1, "CE");
            if (includePe) addSymmetricalLegs(peStrike, config.Side1, config.Qty1, config.Expiry1, "PE");

            // Row 2
            if (config.Active2)
            {
                if (includeCe) addSymmetricalLegs(ceStrike + config.Diff2, config.Side2, config.Qty2, config.Expiry2, "CE");
                if (includePe) addSymmetricalLegs(peStrike - config.Diff2, config.Side2, config.Qty2, config.Expiry2, "PE");
            }

            // Row 3
            if (config.Active3)
            {
                if (includeCe) addSymmetricalLegs(ceStrike + config.Diff3, config.Side3, config.Qty3, config.Expiry3, "CE");
                if (includePe) addSymmetricalLegs(peStrike - config.Diff3, config.Side3, config.Qty3, config.Expiry3, "PE");
            }

            // Row 4
            if (config.Active4)
            {
                if (includeCe) addSymmetricalLegs(ceStrike + config.Diff4, config.Side4, config.Qty4, config.Expiry4, "CE");
                if (includePe) addSymmetricalLegs(peStrike - config.Diff4, config.Side4, config.Qty4, config.Expiry4, "PE");
            }

            return legs;
        }

        private double DetectStepSize()
        {
            if (_allOptionTokens == null || _allOptionTokens.Count == 0) return 50.0;

            var ceStrikes = _allOptionTokens
                .Where(t => t.InstrumentType == "CE" && t.Strike > 0)
                .Select(t => t.Strike)
                .Distinct()
                .OrderBy(s => s)
                .ToList();

            if (ceStrikes.Count >= 2)
            {
                var deltaCounts = new Dictionary<double, int>();
                for (int i = 0; i < ceStrikes.Count - 1; i++)
                {
                    double d = ceStrikes[i + 1] - ceStrikes[i];
                    if (d > 0)
                    {
                        if (deltaCounts.ContainsKey(d))
                            deltaCounts[d]++;
                        else
                            deltaCounts[d] = 1;
                    }
                }
                if (deltaCounts.Count > 0)
                {
                    return deltaCounts.OrderByDescending(kv => kv.Value).First().Key;
                }
            }
            return 50.0;
        }

        private void ConfigureStrategy_Click(object sender, RoutedEventArgs e)
        {
            string indexName = LbIndices.SelectedItem != null ? LbIndices.SelectedItem.ToString() : "NIFTY";
            double ceStrike = 23700;
            double peStrike = 23700;

            var ceRow = LbCeList.SelectedItem as StrikeViewRow;
            if (ceRow != null)
            {
                ceStrike = ceRow.Strike;
            }
            else if (_latestUnderlyingLtp > 0)
            {
                ceStrike = _latestUnderlyingLtp;
            }

            var peRow = LbPeList.SelectedItem as StrikeViewRow;
            if (peRow != null)
            {
                peStrike = peRow.Strike;
            }
            else if (_latestUnderlyingLtp > 0)
            {
                peStrike = _latestUnderlyingLtp;
            }

            var expiries = new List<string>();
            foreach (var item in expiry_combo.Items)
            {
                expiries.Add(item.ToString());
            }

            int lotSize = 25;
            if (_allOptionTokens != null && _allOptionTokens.Count > 0)
            {
                var lotRow = _allOptionTokens.FirstOrDefault(t => t.Strike == ceStrike);
                if (lotRow.LotSize > 0) lotSize = lotRow.LotSize;
            }

            var allIndexTokens = _fyersClient.LoadInstrumentTokens(indexName, null, null);
            string mainSelectedExpiry = expiry_combo.SelectedItem != null ? expiry_combo.SelectedItem.ToString() : null;
            var builderWin = new StrategyBuilderWindow(allIndexTokens, expiries, ceStrike, peStrike, lotSize, _strategyConfig, mainSelectedExpiry);
            builderWin.Owner = this;

            if (builderWin.ShowDialog() == true)
            {
                _strategyConfig = builderWin.Config;
                _isStrategyUserConfigured = true;
                _activeStrategyType = "all";
                _lastStrategyApiMargin = 0; // Reset cached margin for the new strategy
                _strategyMarginCache.Clear();
                _activeStrategyLegs = GenerateLegsFromConfig(_strategyConfig);
                var marginTask = LoadStrategyMarginDeferredAsync(_activeStrategyLegs);
                _activeStrategyEntryTime = null;
                _activeStrategyEntryTimeStr = null;
                RefreshStrategyChartsAsync();
                TabMainCharts.SelectedIndex = 1;
            }
        }

        private void SaveStrategy_Click(object sender, RoutedEventArgs e)
        {
            SaveStrategyToWatchlist("combined");
        }

        private void SaveStrategyToWatchlist(string type)
        {
            if (_strategyConfig == null)
            {
                MessageBox.Show("No strategy has been configured yet. Please configure a strategy first.", "Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (LbCeList == null || LbPeList == null || LbCeList.SelectedItem == null || LbPeList.SelectedItem == null)
            {
                MessageBox.Show("Please select CE and PE strikes from the lists first.", "Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                double ceStrike = (LbCeList.SelectedItem as StrikeViewRow).Strike;
                double peStrike = (LbPeList.SelectedItem as StrikeViewRow).Strike;
                string indexName = LbIndices.SelectedItem != null ? LbIndices.SelectedItem.ToString() : "NIFTY";
                string exchange = "NSE_FO";

                // Formulate default strategy name
                string expStr = _strategyConfig.Expiry1;
                DateTime expDate;
                if (DateTime.TryParse(expStr, out expDate))
                {
                    expStr = expDate.ToString("yyyy-MM-dd");
                }
                string diffStr = _strategyConfig.Active2 ? _strategyConfig.Diff2.ToString("F0") : "0";
                
                string defaultStrategyName = "";
                if (type == "ce")
                {
                    defaultStrategyName = string.Format("ce_{0}_{1}CE_H_{2}", expStr, ceStrike, diffStr);
                }
                else if (type == "pe")
                {
                    defaultStrategyName = string.Format("pe_{0}_{1}PE_H_{2}", expStr, peStrike, diffStr);
                }
                else
                {
                    defaultStrategyName = string.Format("combined_{0}_{1}CE_{2}PE_H_{3}", expStr, ceStrike, peStrike, diffStr);
                }

                // Prompt user for custom strategy name matching Python QInputDialog.getText
                string strategyName = Microsoft.VisualBasic.Interaction.InputBox("Enter Strategy Name:", "Save Strategy", defaultStrategyName);
                if (string.IsNullOrEmpty(strategyName))
                {
                    return; // Cancelled or empty
                }
                strategyName = strategyName.Trim();
                if (strategyName.Length == 0) return;

                // Ensure name has the correct prefix
                string prefix = type + "_";
                if (!strategyName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    strategyName = prefix + strategyName;
                }

                // Numeric formatter helper to represent whole numbers as integers, matching Python serialization
                Func<double, object> getStrikeVal = delegate(double val) {
                    if (val == 0.0) return 0;
                    return val;
                };

                // Build legs_json
                var legsList = new List<object>();
                legsList.Add(new { qty = _strategyConfig.Qty1, strike = getStrikeVal(0.0), type = _strategyConfig.Side1, expiry = _strategyConfig.Expiry1 });
                if (_strategyConfig.Active2) legsList.Add(new { qty = _strategyConfig.Qty2, strike = getStrikeVal(_strategyConfig.Diff2), type = _strategyConfig.Side2, expiry = _strategyConfig.Expiry2 });
                if (_strategyConfig.Active3) legsList.Add(new { qty = _strategyConfig.Qty3, strike = getStrikeVal(_strategyConfig.Diff3), type = _strategyConfig.Side3, expiry = _strategyConfig.Expiry3 });
                if (_strategyConfig.Active4) legsList.Add(new { qty = _strategyConfig.Qty4, strike = getStrikeVal(_strategyConfig.Diff4), type = _strategyConfig.Side4, expiry = _strategyConfig.Expiry4 });
                string legsJson = Newtonsoft.Json.JsonConvert.SerializeObject(legsList);
                legsJson = legsJson.Replace("\":", "\": ").Replace(",\"", ", \"");

                // Build settings_json
                var settingsList = new List<object>();
                settingsList.Add(new { type = "Main", action = _strategyConfig.Side1, qty = _strategyConfig.Qty1, diff = getStrikeVal(0.0), expiry = _strategyConfig.Expiry1 });
                if (_strategyConfig.Active2) settingsList.Add(new { type = "Leg 2", action = _strategyConfig.Side2, qty = _strategyConfig.Qty2, diff = getStrikeVal(_strategyConfig.Diff2), expiry = _strategyConfig.Expiry2 });
                if (_strategyConfig.Active3) settingsList.Add(new { type = "Leg 3", action = _strategyConfig.Side3, qty = _strategyConfig.Qty3, diff = getStrikeVal(_strategyConfig.Diff3), expiry = _strategyConfig.Expiry3 });
                if (_strategyConfig.Active4) settingsList.Add(new { type = "Leg 4", action = _strategyConfig.Side4, qty = _strategyConfig.Qty4, diff = getStrikeVal(_strategyConfig.Diff4), expiry = _strategyConfig.Expiry4 });
                string settingsJson = Newtonsoft.Json.JsonConvert.SerializeObject(settingsList);
                settingsJson = settingsJson.Replace("\":", "\": ").Replace(",\"", ", \"");

                // Gather all candidate watchlist file locations to update them simultaneously
                var targetPaths = GetCandidateWatchlistPaths(false);

                // Write strategy to all targets
                foreach (string csvPath in targetPaths)
                {
                    try
                    {
                        bool writeHeader = !File.Exists(csvPath) || new FileInfo(csvPath).Length == 0;

                        using (var writer = new StreamWriter(csvPath, true))
                        {
                            if (writeHeader)
                            {
                                writer.WriteLine("strategy_name,underlying,exchange,base_ce,base_pe,legs_json,settings_json");
                            }

                            // CSV escaping for quotes inside JSON strings
                            string escapedLegsJson = legsJson.Replace("\"", "\"\"");
                            string escapedSettingsJson = settingsJson.Replace("\"", "\"\"");

                            // InvariantCulture format ensures decimal dot "." instead of comma "," regardless of system locale
                            string ceStrikeStr = ceStrike.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
                            string peStrikeStr = peStrike.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

                            // Write columns as unquoted plain strings for strategy_name, underlying, exchange, and base strikes
                            writer.WriteLine(string.Format("{0},{1},{2},{3},{4},\"{5}\",\"{6}\"",
                                strategyName, indexName, exchange, ceStrikeStr, peStrikeStr, escapedLegsJson, escapedSettingsJson));
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine("Failed to write to watchlist path '" + csvPath + "': " + ex.Message);
                    }
                }

                // Instantly update the UI watchlist copy
                UpdateWatchlistUI();

                MessageBox.Show(string.Format("Strategy '{0}' added successfully to watchlist.", strategyName), "Watchlist Updated", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to save strategy to watchlist: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void UpdateWatchlistUI()
        {
            if (LbWatchlist == null) return;
            LbWatchlist.Items.Clear();

            if (LbIndices == null || LbIndices.SelectedItem == null) return;
            string selectedIndex = LbIndices.SelectedItem.ToString();

            // Find strategy_watchlist.csv candidate paths
            var targetPaths = GetCandidateWatchlistPaths(true);

            string foundPath = null;
            foreach (var path in targetPaths)
            {
                if (File.Exists(path))
                {
                    foundPath = path;
                    break;
                }
            }

            if (foundPath == null) return;

            try
            {
                using (var reader = new StreamReader(foundPath))
                {
                    string headerLine = reader.ReadLine();
                    if (headerLine == null) return;

                    var headers = headerLine.Split(',');
                    int nameIdx = Array.IndexOf(headers, "strategy_name");
                    int underlyingIdx = Array.IndexOf(headers, "underlying");
                    int legsIdx = Array.IndexOf(headers, "legs_json");
                    int settingsIdx = Array.IndexOf(headers, "settings_json");
                    int baseCeIdx = Array.IndexOf(headers, "base_ce");
                    int basePeIdx = Array.IndexOf(headers, "base_pe");

                    if (nameIdx == -1 || underlyingIdx == -1 || legsIdx == -1 || settingsIdx == -1 || baseCeIdx == -1 || basePeIdx == -1)
                        return;

                    var entries = new List<Tuple<string, List<string>, DateTime>>();

                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (string.IsNullOrEmpty(line.Trim())) continue;
                        var parts = ParseCsvLine(line);
                        if (parts.Count <= Math.Max(legsIdx, settingsIdx)) continue;

                        string underlying = parts[underlyingIdx];
                        if (!string.Equals(underlying.Trim(), selectedIndex.Trim(), StringComparison.OrdinalIgnoreCase)) continue;

                        // Filter by Expiry: only show if ALL legs are NOT expired (>= today)
                        bool allLegsValid = true;
                        DateTime mainExpiry = DateTime.MaxValue;
                        try
                        {
                            string legsJson = parts[legsIdx];
                            var legs = Newtonsoft.Json.Linq.JArray.Parse(legsJson);
                            if (legs.Count == 0) allLegsValid = false;

                            for (int i = 0; i < legs.Count; i++)
                            {
                                var leg = legs[i];
                                string exp = leg["expiry"] != null ? leg["expiry"].ToString() : "";
                                if (string.IsNullOrEmpty(exp)) continue;

                                DateTime expDate = DateTime.MaxValue;
                                double epoch;
                                if (double.TryParse(exp, out epoch) && epoch > 100000000)
                                {
                                    expDate = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(epoch).ToLocalTime().Date;
                                }
                                else if (!DateTime.TryParse(exp, out expDate))
                                {
                                    continue;
                                }

                                if (i == 0)
                                {
                                    mainExpiry = expDate.Date;
                                }

                                if (expDate.Date < DateTime.Today)
                                {
                                    allLegsValid = false;
                                    break;
                                }
                            }
                        }
                        catch
                        {
                            allLegsValid = false;
                        }

                        if (!allLegsValid) continue; // Skip expired or invalid JSON

                        string strategyName = parts[nameIdx];
                        entries.Add(Tuple.Create(strategyName, parts, mainExpiry));
                    }

                    // Sort strategies by first leg's expiry date in ascending order
                    var sortedEntries = entries.OrderBy(t => t.Item3).ToList();
                    foreach (var entry in sortedEntries)
                    {
                        var grid = new System.Windows.Controls.Grid();
                        grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = System.Windows.GridLength.Auto });
                        grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star) });

                        var btnDelete = new System.Windows.Controls.Button();
                        btnDelete.Content = "❌";
                        btnDelete.Background = System.Windows.Media.Brushes.Transparent;
                        btnDelete.Foreground = System.Windows.Media.Brushes.Red;
                        btnDelete.BorderThickness = new System.Windows.Thickness(0);
                        btnDelete.Padding = new System.Windows.Thickness(2, 2, 6, 2);
                        btnDelete.Cursor = System.Windows.Input.Cursors.Hand;
                        btnDelete.VerticalAlignment = System.Windows.VerticalAlignment.Center;
                        btnDelete.Visibility = System.Windows.Visibility.Hidden; // Invisible but preserves layout space
                        
                        string stratName = entry.Item1;
                        var stratParts = entry.Item2;
                        btnDelete.PreviewMouseLeftButtonDown += (s, ev) =>
                        {
                            ev.Handled = true; // Prevent ListBoxItem selection & handle immediately
                            DeleteWatchlistItem(stratName, stratParts);
                        };

                        System.Windows.Controls.Grid.SetColumn(btnDelete, 0);
                        grid.Children.Add(btnDelete);

                        var txt = new System.Windows.Controls.TextBlock();
                        txt.Text = entry.Item1;
                        txt.VerticalAlignment = System.Windows.VerticalAlignment.Center;
                        txt.Margin = new System.Windows.Thickness(0, 0, 5, 0);
                        System.Windows.Controls.Grid.SetColumn(txt, 1);
                        grid.Children.Add(txt);

                        var item = new ListBoxItem();
                        item.Content = grid;
                        item.Tag = entry.Item2; // Keep parsed columns in Tag
                        item.Foreground = System.Windows.Media.Brushes.White;
                        item.Background = System.Windows.Media.Brushes.Transparent;
                        item.BorderThickness = new System.Windows.Thickness(0);
                        item.Margin = new System.Windows.Thickness(2, 1, 2, 1);
                        item.Padding = new System.Windows.Thickness(6, 4, 6, 4);
                        item.HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch; // Span full width

                        // Show delete button on hover
                        item.MouseEnter += (s, ev) => { btnDelete.Visibility = System.Windows.Visibility.Visible; };
                        item.MouseLeave += (s, ev) => { btnDelete.Visibility = System.Windows.Visibility.Hidden; };

                        LbWatchlist.Items.Add(item);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("Error reading watchlist UI: " + ex.Message);
            }
        }

        private void DeleteWatchlistItem(string strategyName, List<string> parts)
        {
            if (LbIndices == null || LbIndices.SelectedItem == null) return;
            string selectedIndex = LbIndices.SelectedItem.ToString();

            var result = MessageBox.Show(
                string.Format("Are you sure you want to delete strategy '{0}' from the watchlist?", strategyName),
                "Confirm Delete",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result != MessageBoxResult.Yes) return;

            // Find strategy_watchlist.csv candidate paths
            var targetPaths = GetCandidateWatchlistPaths(true);

            foreach (string csvPath in targetPaths)
            {
                if (!File.Exists(csvPath)) continue;

                try
                {
                    var remainingLines = new List<string>();
                    string headerLine = null;

                    using (var reader = new StreamReader(csvPath))
                    {
                        headerLine = reader.ReadLine();
                        if (headerLine != null)
                        {
                            var headers = headerLine.Split(',');
                            int nameIdx = Array.IndexOf(headers, "strategy_name");
                            int underlyingIdx = Array.IndexOf(headers, "underlying");

                            if (nameIdx != -1 && underlyingIdx != -1)
                            {
                                string line;
                                while ((line = reader.ReadLine()) != null)
                                {
                                    if (string.IsNullOrEmpty(line.Trim())) continue;
                                    var lineParts = ParseCsvLine(line);
                                    if (lineParts.Count > Math.Max(nameIdx, underlyingIdx))
                                    {
                                        string lineName = lineParts[nameIdx];
                                        string lineUnderlying = lineParts[underlyingIdx];

                                        if (string.Equals(lineName.Trim(), strategyName.Trim(), StringComparison.OrdinalIgnoreCase) &&
                                            string.Equals(lineUnderlying.Trim(), selectedIndex.Trim(), StringComparison.OrdinalIgnoreCase))
                                        {
                                            // Skip/delete this line
                                            continue;
                                        }
                                    }
                                    remainingLines.Add(line);
                                }
                            }
                            else
                            {
                                string line;
                                while ((line = reader.ReadLine()) != null)
                                {
                                    remainingLines.Add(line);
                                }
                            }
                        }
                    }

                    // Write back
                    using (var writer = new StreamWriter(csvPath, false))
                    {
                        if (headerLine != null)
                        {
                            writer.WriteLine(headerLine);
                        }
                        foreach (var line in remainingLines)
                        {
                            writer.WriteLine(line);
                        }
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine("Failed to delete from watchlist path '" + csvPath + "': " + ex.Message);
                }
            }

            // Instantly update the UI watchlist copy
            UpdateWatchlistUI();
        }

        private List<string> ParseCsvLine(string line)
        {
            var result = new List<string>();
            bool inQuotes = false;
            var currentField = new System.Text.StringBuilder();

            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"')
                {
                    // Check if escaped double quote
                    if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                    {
                        currentField.Append('"');
                        i++; // Skip the next quote
                    }
                    else
                    {
                        inQuotes = !inQuotes;
                    }
                }
                else if (c == ',' && !inQuotes)
                {
                    result.Add(currentField.ToString());
                    currentField.Length = 0;
                }
                else
                {
                    currentField.Append(c);
                }
            }
            result.Add(currentField.ToString());
            return result;
        }

        private void LbWatchlist_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (LbWatchlist == null || LbWatchlist.SelectedItem == null) return;

            var item = LbWatchlist.SelectedItem as ListBoxItem;
            if (item == null || item.Tag == null) return;

            var parts = item.Tag as List<string>;
            if (parts == null) return;

            try
            {
                // index mapping:
                // 0: name, 1: underlying, 2: exchange, 3: base_ce, 4: base_pe, 5: legs_json, 6: settings_json
                if (parts.Count < 7) return;

                string name = parts[0];
                string underlying = parts[1];
                double baseCe = double.Parse(parts[3], System.Globalization.CultureInfo.InvariantCulture);
                double basePe = double.Parse(parts[4], System.Globalization.CultureInfo.InvariantCulture);
                string settingsJson = parts[6];

                var settings = Newtonsoft.Json.JsonConvert.DeserializeObject<List<Newtonsoft.Json.Linq.JObject>>(settingsJson);

                var config = new StrategyConfig();
                
                // Configure Main Leg
                var mainLeg = settings.FirstOrDefault(l => l["type"] != null && l["type"].ToString() == "Main");
                if (mainLeg != null)
                {
                    config.Side1 = mainLeg["action"].ToString();
                    config.Qty1 = int.Parse(mainLeg["qty"].ToString());
                    config.Expiry1 = mainLeg["expiry"].ToString();
                }

                // Leg 2
                var leg2 = settings.FirstOrDefault(l => l["type"] != null && l["type"].ToString() == "Leg 2");
                if (leg2 != null)
                {
                    config.Active2 = true;
                    config.Side2 = leg2["action"].ToString();
                    config.Qty2 = int.Parse(leg2["qty"].ToString());
                    config.Diff2 = double.Parse(leg2["diff"].ToString());
                    config.Expiry2 = leg2["expiry"].ToString();
                }

                // Leg 3
                var leg3 = settings.FirstOrDefault(l => l["type"] != null && l["type"].ToString() == "Leg 3");
                if (leg3 != null)
                {
                    config.Active3 = true;
                    config.Side3 = leg3["action"].ToString();
                    config.Qty3 = int.Parse(leg3["qty"].ToString());
                    config.Diff3 = double.Parse(leg3["diff"].ToString());
                    config.Expiry3 = leg3["expiry"].ToString();
                }

                // Leg 4
                var leg4 = settings.FirstOrDefault(l => l["type"] != null && l["type"].ToString() == "Leg 4");
                if (leg4 != null)
                {
                    config.Active4 = true;
                    config.Side4 = leg4["action"].ToString();
                    config.Qty4 = int.Parse(leg4["qty"].ToString());
                    config.Diff4 = double.Parse(leg4["diff"].ToString());
                    config.Expiry4 = leg4["expiry"].ToString();
                }

                string strategyType = "all";
                if (name.StartsWith("ce_", StringComparison.OrdinalIgnoreCase))
                {
                    strategyType = "ce";
                }
                else if (name.StartsWith("pe_", StringComparison.OrdinalIgnoreCase))
                {
                    strategyType = "pe";
                }
                else if (name.StartsWith("combined_", StringComparison.OrdinalIgnoreCase))
                {
                    strategyType = "combined";
                }

                // Check if the current strikes list matches the target underlying index
                if (_lastLoadedUnderlying != underlying)
                {
                    // The correct index strikes list is still loading. Save as pending and return.
                    _pendingWatchlistConfig = config;
                    _pendingWatchlistBaseCe = baseCe;
                    _pendingWatchlistBasePe = basePe;
                    _pendingWatchlistStrategyType = strategyType;
                    TbStatusLeft.Text = "Waiting for option strikes to finish loading...";
                    return;
                }

                _activeStrategyType = strategyType;

                // Detach strike selection events to prevent redundant chart updates while syncing base strikes
                LbCeList.SelectionChanged -= LbStrike_SelectionChanged;
                LbPeList.SelectionChanged -= LbStrike_SelectionChanged;

                // 1. Select the base CE strike
                if (LbCeList != null)
                {
                    var ceItem = LbCeList.Items.Cast<StrikeViewRow>().FirstOrDefault(itemRow => itemRow.Strike == baseCe);
                    if (ceItem != null)
                    {
                        LbCeList.SelectedItem = ceItem;
                        CenterListBoxItem(LbCeList, ceItem);
                    }
                }

                // 2. Select the base PE strike
                if (LbPeList != null)
                {
                    var peItem = LbPeList.Items.Cast<StrikeViewRow>().FirstOrDefault(itemRow => itemRow.Strike == basePe);
                    if (peItem != null)
                    {
                        LbPeList.SelectedItem = peItem;
                        CenterListBoxItem(LbPeList, peItem);
                    }
                }

                // 3. Select the expiry in combo
                if (expiry_combo != null)
                {
                    string targetExpiry = config.Expiry1;
                    var items = expiry_combo.ItemsSource as List<string>;
                    if (items != null)
                    {
                        string matching = items.FirstOrDefault(i => string.Equals(i, targetExpiry, StringComparison.OrdinalIgnoreCase));
                        if (matching != null)
                        {
                            expiry_combo.SelectedItem = matching;
                        }
                    }
                }

                // Reattach strike selection events
                LbCeList.SelectionChanged += LbStrike_SelectionChanged;
                LbPeList.SelectionChanged += LbStrike_SelectionChanged;

                // Set Config and Active Legs
                _strategyConfig = config;
                _isStrategyUserConfigured = true;
                _lastStrategyApiMargin = 0;
                _strategyMarginCache.Clear();
                _activeStrategyLegs = GenerateLegsFromConfig(_strategyConfig);
                var marginTask = LoadStrategyMarginDeferredAsync(_activeStrategyLegs);
                _activeStrategyEntryTime = null;
                _activeStrategyEntryTimeStr = null;
                
                // Plot!
                RefreshStrategyChartsAsync();
                TabMainCharts.SelectedIndex = 1;
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to load watchlist item: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private string CleanStrategyName(List<StrategyLeg> legs)
        {
            if (legs == null || legs.Count == 0) return "Strategy";
            var parts = new List<string>();
            foreach (var leg in legs)
            {
                string sideChar = leg.Side == 1 ? "Long" : "Short";
                string part = string.Format("{0}_{1}_{2}_{3}", sideChar, leg.Quantity, leg.Strike, leg.InstrumentType);
                parts.Add(part);
            }
            return string.Join("_", parts);
        }

        private string EpochToDateTimeStr(long timestamp)
        {
            try
            {
                var epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                var dt = epoch.AddSeconds(timestamp).AddHours(5.5); // Add 5.5 hours for IST local trading timezone
                return dt.ToString("yyyy-MM-dd HH:mm:ss");
            }
            catch
            {
                return "";
            }
        }

        private void DownloadStrategyData_Click(object sender, RoutedEventArgs e)
        {
            if (_activeStrategyLegs == null || _activeStrategyLegs.Count == 0)
            {
                MessageBox.Show("No active strategy legs configured to download data.", "Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var saveFileDialog = new Microsoft.Win32.SaveFileDialog();
            saveFileDialog.Filter = "CSV Files (*.csv)|*.csv";
            saveFileDialog.FileName = CleanStrategyName(_activeStrategyLegs) + ".csv";
            saveFileDialog.Title = "Save Strategy Historical Data";

            if (saveFileDialog.ShowDialog() == true)
            {
                try
                {
                    // 1. Union active leg timestamps for an outer join timeline
                    HashSet<long> unionTimestamps = null;
                    foreach (var leg in _activeStrategyLegs)
                    {
                        if (_strategyLegCandles.ContainsKey(leg.TradingSymbol))
                        {
                            var legTimestamps = new HashSet<long>(_strategyLegCandles[leg.TradingSymbol].Select(c => c.Timestamp));
                            if (unionTimestamps == null)
                            {
                                unionTimestamps = legTimestamps;
                            }
                            else
                            {
                                unionTimestamps.UnionWith(legTimestamps);
                            }
                        }
                    }

                    var sortedTimestamps = (unionTimestamps ?? new HashSet<long>()).OrderBy(t => t).ToList();
                    if (sortedTimestamps.Count == 0)
                    {
                        MessageBox.Show("No historical strategy candle data loaded to download. Please plot the strategy chart first.", "No Data", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }

                    // 2. Prepare maps for matched lookup
                    var legMaps = new Dictionary<string, Dictionary<long, Candle>>();
                    foreach (var leg in _activeStrategyLegs)
                    {
                        var map = new Dictionary<long, Candle>();
                        if (_strategyLegCandles.ContainsKey(leg.TradingSymbol))
                        {
                            foreach (var c in _strategyLegCandles[leg.TradingSymbol])
                            {
                                map[c.Timestamp] = c;
                            }
                        }
                        legMaps[leg.TradingSymbol] = map;
                    }

                    var combMap = new Dictionary<long, Candle>();
                    if (_lastCombinedCandles != null)
                    {
                        foreach (var c in _lastCombinedCandles) combMap[c.Timestamp] = c;
                    }

                    var ceMap = new Dictionary<long, Candle>();
                    if (_lastCeCombinedCandles != null)
                    {
                        foreach (var c in _lastCeCombinedCandles) ceMap[c.Timestamp] = c;
                    }

                    var peMap = new Dictionary<long, Candle>();
                    if (_lastPeCombinedCandles != null)
                    {
                        foreach (var c in _lastPeCombinedCandles) peMap[c.Timestamp] = c;
                    }

                    // 3. Write CSV file
                    using (var writer = new StreamWriter(saveFileDialog.FileName, false))
                    {
                        // Header
                        var headers = new List<string>();
                        headers.Add("datetime");
                        foreach (var leg in _activeStrategyLegs)
                        {
                            string prefix = string.Format("{0}_{1}_{2}", leg.Strike, leg.InstrumentType, leg.Expiry.Replace("-", ""));
                            headers.Add(prefix + "_open");
                            headers.Add(prefix + "_high");
                            headers.Add(prefix + "_low");
                            headers.Add(prefix + "_close");
                        }
                        headers.Add("ce_strategy_close");
                        headers.Add("pe_strategy_close");
                        headers.Add("combined_strategy_close");
                        writer.WriteLine(string.Join(",", headers));

                        // Rows (Direct matched candle lookups at each union timestamp)
                        foreach (long ts in sortedTimestamps)
                        {
                            var rowValues = new List<string>();
                            rowValues.Add(EpochToDateTimeStr(ts));

                            foreach (var leg in _activeStrategyLegs)
                            {
                                if (legMaps[leg.TradingSymbol].ContainsKey(ts))
                                {
                                    var c = legMaps[leg.TradingSymbol][ts];
                                    rowValues.Add(c.Open.ToString("F2"));
                                    rowValues.Add(c.High.ToString("F2"));
                                    rowValues.Add(c.Low.ToString("F2"));
                                    rowValues.Add(c.Close.ToString("F2"));
                                }
                                else
                                {
                                    rowValues.Add("");
                                    rowValues.Add("");
                                    rowValues.Add("");
                                    rowValues.Add("");
                                }
                            }

                            Candle combCandle = combMap.ContainsKey(ts) ? combMap[ts] : null;
                            Candle ceCandle = ceMap.ContainsKey(ts) ? ceMap[ts] : null;
                            Candle peCandle = peMap.ContainsKey(ts) ? peMap[ts] : null;

                            rowValues.Add(ceCandle != null && !double.IsNaN(ceCandle.Close) ? ceCandle.Close.ToString("F2") : "");
                            rowValues.Add(peCandle != null && !double.IsNaN(peCandle.Close) ? peCandle.Close.ToString("F2") : "");
                            rowValues.Add(combCandle != null && !double.IsNaN(combCandle.Close) ? combCandle.Close.ToString("F2") : "");

                            writer.WriteLine(string.Join(",", rowValues));
                        }
                    }

                    MessageBox.Show(string.Format("Historical strategy data exported successfully to '{0}'.", Path.GetFileName(saveFileDialog.FileName)), "Export Successful", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Failed to download strategy data: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }
        private string GetUnderlyingNameFromSymbol(string symbol)
        {
            if (string.IsNullOrEmpty(symbol)) return "NIFTY";
            int colonIdx = symbol.IndexOf(':');
            string suffix = colonIdx >= 0 ? symbol.Substring(colonIdx + 1) : symbol;
            
            int firstNonAlpha = 0;
            while (firstNonAlpha < suffix.Length && char.IsLetter(suffix[firstNonAlpha]))
            {
                firstNonAlpha++;
            }
            
            if (firstNonAlpha > 0)
            {
                return suffix.Substring(0, firstNonAlpha).ToUpper();
            }
            return "NIFTY";
        }

        private async void ShowPayoffForStrategy(List<StrategyLeg> legs, string label)
        {
            if (legs == null || legs.Count == 0)
            {
                MessageBox.Show(
                    string.Format("No {0} legs configured to view the payoff graph.", label),
                    "No Legs Configured",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            try
            {
                // Resolve underlying name from legs
                string underlyingName = GetUnderlyingNameFromSymbol(legs[0].TradingSymbol);

                // Fetch live spot price for this underlying scrip
                double underlyingLtp = 0;
                string underlyingSymbol = GetIndexFyersSymbol(underlyingName);

                if (_fyersClient != null && !string.IsNullOrEmpty(_fyersClient.AccessToken))
                {
                    try
                    {
                        var quotes = await _fyersClient.GetQuotesAsync(new string[] { underlyingSymbol });
                        QuoteData quoteData;
                        if (quotes != null && quotes.TryGetValue(underlyingSymbol, out quoteData))
                        {
                            underlyingLtp = quoteData.LastPrice;
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("[WARNING] Failed to fetch live spot price for payoff: " + ex.Message);
                    }
                }

                // Fallback mechanisms if live quote is not available
                if (underlyingLtp <= 0)
                {
                    string selectedIndex = LbIndices.SelectedItem != null ? LbIndices.SelectedItem.ToString() : "";
                    if (string.Equals(selectedIndex, underlyingName, StringComparison.OrdinalIgnoreCase) && _latestUnderlyingLtp > 0)
                    {
                        underlyingLtp = _latestUnderlyingLtp;
                    }
                    else
                    {
                        double sumStrikes = 0;
                        int countStrikes = 0;
                        foreach (var leg in legs)
                        {
                            if (leg.Strike > 0)
                            {
                                sumStrikes += leg.Strike;
                                countStrikes++;
                            }
                        }
                        underlyingLtp = countStrikes > 0 ? (sumStrikes / countStrikes) : 23700;
                    }
                }

                int lotSize = GetLotSizeForSymbol(legs[0].TradingSymbol);

                // Open payoff popup window
                var payoffWin = new PayoffWindow();
                payoffWin.Owner = this;
                payoffWin.RenderPayoff(legs, underlyingLtp, string.Format("{0} ({1})", underlyingName, label), lotSize);
                payoffWin.Show();
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] ShowPayoffForStrategy failed: " + ex.Message);
                MessageBox.Show("Failed to open payoff graph: " + ex.Message, "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnPayoff_Click(object sender, RoutedEventArgs e)
        {
            ShowPayoffForStrategy(_activeStrategyLegs, "Combined");
        }

        private void WebStrategyDashboard_WebMessageReceived(object sender, Microsoft.Web.WebView2.Core.CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                string json = e.WebMessageAsJson;
                var message = Newtonsoft.Json.JsonConvert.DeserializeObject<dynamic>(json);
                if (message != null)
                {
                    string action = message.action;
                    if (action == "strategy_enter")
                    {
                        string type = (message.type ?? "combined").ToString().ToLower();
                        int multiplier = 1;
                        if (message.multiplier != null)
                        {
                            int.TryParse(message.multiplier.ToString(), out multiplier);
                        }
                        ExecuteStrategyDraftOrder(type, multiplier);
                    }
                    else if (action == "open_payoff")
                    {
                        string type = (message.type ?? "combined").ToString().ToLower();
                        if (type == "ce")
                        {
                            var ceLegs = _activeStrategyLegs != null ? _activeStrategyLegs.Where(x => x.InstrumentType == "CE").ToList() : new List<StrategyLeg>();
                            ShowPayoffForStrategy(ceLegs, "CE");
                        }
                        else if (type == "pe")
                        {
                            var peLegs = _activeStrategyLegs != null ? _activeStrategyLegs.Where(x => x.InstrumentType == "PE").ToList() : new List<StrategyLeg>();
                            ShowPayoffForStrategy(peLegs, "PE");
                        }
                        else
                        {
                            ShowPayoffForStrategy(_activeStrategyLegs, "Combined");
                        }
                    }
                    else if (action == "toggle_chart_type")
                    {
                        RefreshStrategyChartsAsync();
                    }
                    else if (action == "save_watchlist")
                    {
                        string type = (message.type ?? "combined").ToString().ToLower();
                        SaveStrategyToWatchlist(type);
                    }
                    else if (action == "log")
                    {
                        Console.WriteLine("[JS LOG] " + message.message);
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] WebStrategyDashboard message processing failed: " + ex.Message);
            }
        }

        private async void ExecuteStrategyDraftOrder(string type = "combined", int multiplier = 1)
        {
            if (_activeStrategyLegs == null || _activeStrategyLegs.Count == 0)
            {
                MessageBox.Show("Please configure a strategy first.", "No Strategy Configured", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // Filter legs based on the type requested: combined, ce, pe
            var sourceLegs = _activeStrategyLegs;
            if (type == "ce")
            {
                sourceLegs = _activeStrategyLegs.Where(l => string.Equals(l.InstrumentType, "CE", StringComparison.OrdinalIgnoreCase)).ToList();
            }
            else if (type == "pe")
            {
                sourceLegs = _activeStrategyLegs.Where(l => string.Equals(l.InstrumentType, "PE", StringComparison.OrdinalIgnoreCase)).ToList();
            }

            if (sourceLegs.Count == 0)
            {
                MessageBox.Show("No target legs found for the selected option type.", "Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // Clone target legs and multiply their quantities
            var targetLegs = sourceLegs.Select(l => new StrategyLeg
            {
                TradingSymbol = l.TradingSymbol,
                InstrumentType = l.InstrumentType,
                Side = l.Side,
                Quantity = l.Quantity * multiplier,
                Strike = l.Strike,
                Expiry = l.Expiry,
                EntryPrice = l.EntryPrice
            }).ToList();

            // Check for duplicates
            bool aborted = false;
            var duplicateSymbols = new List<string>();
            foreach (var leg in targetLegs)
            {
                if (!string.IsNullOrEmpty(leg.TradingSymbol))
                {
                    bool isDuplicate = _draftPositions.Any(dp => dp.Status == "OPEN" && string.Equals(dp.fyers_trading_symbol, leg.TradingSymbol, StringComparison.OrdinalIgnoreCase));
                    if (isDuplicate)
                    {
                        duplicateSymbols.Add(leg.TradingSymbol);
                    }
                }
            }

            if (duplicateSymbols.Count > 0)
            {
                string dupMsg = string.Format(
                    "The following option legs are already present in active draft strategies:\n\n{0}",
                    string.Join("\n", duplicateSymbols.Distinct()));
                
                var confirm = MessageBox.Show(
                    dupMsg + "\n\nDo you still want to enter this trade?",
                    "Duplicate Leg Warning",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                
                if (confirm != MessageBoxResult.Yes)
                {
                    aborted = true;
                }
            }

            if (aborted) return;

            string indexName = LbIndices.SelectedItem != null ? LbIndices.SelectedItem.ToString() : "NIFTY";

            // 1. Sort by Margin Benefit: BUY orders first (Side = 1), followed by SELL orders (Side = -1)
            var sortedLegs = targetLegs.OrderByDescending(l => l.Side).ToList();

            // 2. Generate unified Group_ID
            string gid = "STRAT_" + Guid.NewGuid().ToString().Substring(0, 8);

            // Fetch live quotes to ensure we have the correct option premiums (LTPs)
            var symbols = sortedLegs.Select(l => l.TradingSymbol).Distinct().ToList();
            if (symbols.Count > 0)
            {
                try
                {
                    var quotes = await _fyersClient.GetQuotesAsync(symbols);
                    if (quotes != null)
                    {
                        QuoteData quote;
                        foreach (var leg in sortedLegs)
                        {
                            if (quotes.TryGetValue(leg.TradingSymbol, out quote) && quote.LastPrice > 0)
                            {
                                leg.EntryPrice = quote.LastPrice;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[WARNING] Failed to fetch quotes in ExecuteStrategyDraftOrder: " + ex.Message);
                }
            }

            // 3. Resolve prices and lot sizes, calculate net debit / strategy entry price
            double netDebit = 0;
            double strategyEntryPrice = 0;
            var currentLtps = new List<double>();
            
            foreach (var leg in sortedLegs)
            {
                double ltp = leg.EntryPrice;
                if (ltp <= 0)
                {
                    if (leg.InstrumentType == "CE" && string.Equals(leg.TradingSymbol, _currentCeSymbol)) ltp = _latestCeLtp;
                    else if (leg.InstrumentType == "PE" && string.Equals(leg.TradingSymbol, _currentPeSymbol)) ltp = _latestPeLtp;
                    else ltp = leg.Strike * 0.01; // Mock premium fallback
                }
                leg.EntryPrice = ltp;
                currentLtps.Add(ltp);

                int lotSize = GetLotSizeForSymbol(leg.TradingSymbol);
                double legValue = ltp * leg.Quantity; // Quantity is in lots
                
                double cost = ltp * leg.Quantity * lotSize;
                if (leg.Side == -1) // SELL
                {
                    cost = -cost;
                    strategyEntryPrice -= legValue;
                }
                else
                {
                    strategyEntryPrice += legValue;
                }
                netDebit += cost;
            }

            // 4. Calculate payoff metrics (Max Profit/Loss)
            double maxProfit = 0;
            double maxLoss = 0;
            try
            {
                int baseLotSize = 15;
                if (sortedLegs.Count > 0)
                {
                    baseLotSize = GetLotSizeForSymbol(sortedLegs[0].TradingSymbol);
                }
                
                // Safe spot price fallback
                double spotPrice = _latestUnderlyingLtp;
                if (spotPrice <= 0)
                {
                    spotPrice = sortedLegs.Count > 0 ? sortedLegs[0].Strike : 23000;
                }
                
                var payoff = TradingData.CalculatePayoff(sortedLegs, spotPrice, currentLtps, baseLotSize);
                maxProfit = payoff.MaxProfit;
                maxLoss = payoff.MaxLoss;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] Failed to calculate payoff for strategy: " + ex.Message);
            }

            // Prepare margin orders list
            var marginOrders = new List<object>();
            foreach (var leg in sortedLegs)
            {
                int lotSize = GetLotSizeForSymbol(leg.TradingSymbol);
                marginOrders.Add(new
                {
                    symbol = leg.TradingSymbol,
                    qty = leg.Quantity * lotSize,
                    side = leg.Side,
                    type = 2,
                    productType = "MARGIN",
                    limitPrice = 0,
                    stopLossPrice = 0
                });
            }

            // 5. Fetch actual margin requirement from Fyers API
            double marginUsed = 0;
            try
            {
                if (marginOrders.Count > 0)
                {
                    marginUsed = await _fyersClient.GetMultiOrderMarginAsync(marginOrders);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] Failed to fetch strategy margin from API: " + ex.Message);
            }

            string descriptiveName = GenerateDescriptiveStrategyNameFromLegs(sortedLegs, indexName);

            Action<double> saveTradeAndShowInUI = (marginVal) =>
            {
                string selectedResolution = "5m";
                var item = CbResolution.SelectedItem as ComboBoxItem;
                if (item != null)
                {
                    selectedResolution = item.Content.ToString();
                }

                var detailsList = new List<Dictionary<string, string>>();
                // 6. Generate details for each leg
                for (int i = 0; i < sortedLegs.Count; i++)
                {
                    var leg = sortedLegs[i];
                    double ltp = currentLtps[i];
                    int lotSize = GetLotSizeForSymbol(leg.TradingSymbol);
                    
                    detailsList.Add(new Dictionary<string, string>());
                    var details = detailsList.Last();
                    
                    details["group_id"] = gid;
                    details["Side"] = leg.Side == 1 ? "BUY" : "SELL";
                    details["Qty"] = leg.Quantity.ToString();
                    details["Price"] = ltp.ToString();
                    details["fyers_trading_symbol"] = leg.TradingSymbol;
                    details["lot_size"] = lotSize.ToString();
                    details["expiry"] = leg.Expiry ?? _selectedExpiry ?? "";
                    details["strike"] = leg.Strike.ToString();
                    details["instrument_type"] = leg.InstrumentType;
                    details["exchange"] = (leg.TradingSymbol.StartsWith("BSE:", StringComparison.OrdinalIgnoreCase) || leg.TradingSymbol.StartsWith("bse_", StringComparison.OrdinalIgnoreCase)) ? "BSE_FO" : "NSE_FO";
                    details["name"] = descriptiveName;
                    
                    string readableSymbol = string.Format("{0} {1} {2} {3}", indexName, details["expiry"], leg.Strike, leg.InstrumentType);
                    details["Symbol_Details"] = readableSymbol;
                    
                    details["Trade_Tag"] = "COMBINED_STRATEGY";
                    details["max_profit"] = Math.Round(maxProfit, 2).ToString();
                    details["max_loss"] = Math.Round(maxLoss, 2).ToString();
                    details["margin_used"] = Math.Round(marginVal, 2).ToString();
                    details["Net_Debit"] = Math.Round(netDebit, 2).ToString();
                    details["strategy_entry_price"] = Math.Round(strategyEntryPrice, 2).ToString();
                    details["strategy_close_price"] = "";
                    details["strategy_stop_loss"] = "0";
                    details["sl_type"] = "SL on Candle Close";
                    details["strategy_timeframe"] = selectedResolution;
                    details["sl_execution_type"] = "Manual SL Execute";
                    details["broker_name"] = "Kotak Neo";
                }

                // Batch log all trades in a single file I/O write
                DraftTrader.LogTrades(detailsList);

                for (int i = 0; i < sortedLegs.Count; i++)
                {
                    var leg = sortedLegs[i];
                    double ltp = currentLtps[i];
                    string side = leg.Side == 1 ? "BUY" : "SELL";
                    _tradesLog.Add(string.Format("[{0:HH:mm:ss}] STRATEGY DRAFT ORDER - {1} {2} @ Rs {3:N2} | Lots: {4} | Group: {5}", 
                        DateTime.Now, side, leg.TradingSymbol, ltp, leg.Quantity, gid));
                }

                // 7. Load all open draft trades into UI
                LoadOpenDraftTrades();

                // 8. Auto navigate to Draft Trades tab
                TabMainCharts.SelectedIndex = 3;
            };

            if (marginUsed > 0)
            {
                Dispatcher.Invoke(() => saveTradeAndShowInUI(marginUsed));
            }
            else
            {
                // Rate limit or API error: Start background process and inform the user
                TbStatusLeft.Text = "Margin rate-limit hit. Retrying in background...";
                MessageBox.Show(
                    "Kotak Neo Margin API rate limit hit or API failed. Retrying in the background (after 3 seconds, then after 10 seconds). The draft trade will be saved automatically once the correct margin is retrieved.", 
                    "Rate Limit Hit - Retrying in Background", 
                    MessageBoxButton.OK, 
                    MessageBoxImage.Information
                );

                // Run retry loop in background
                var retryTask = Task.Run(async () =>
                {
                    double retryMargin = 0;
                    
                    // 1. First retry after 3 seconds
                    try
                    {
                        Console.WriteLine("[INFO] Draft margin API call failed. Retrying in 3 seconds...");
                        await Task.Delay(3000);
                        if (marginOrders.Count > 0)
                        {
                            retryMargin = await _fyersClient.GetMultiOrderMarginAsync(marginOrders);
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("[ERROR] Draft margin retry 1 (3s) failed: " + ex.Message);
                    }

                    if (retryMargin <= 0)
                    {
                        // 2. Second retry after 10 seconds
                        try
                        {
                            Console.WriteLine("[INFO] Draft margin retry 1 failed. Retrying in 10 seconds...");
                            await Task.Delay(10000);
                            if (marginOrders.Count > 0)
                            {
                                retryMargin = await _fyersClient.GetMultiOrderMarginAsync(marginOrders);
                            }
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine("[ERROR] Draft margin retry 2 (10s) failed: " + ex.Message);
                        }
                    }

                    // 3. Process outcome
                    if (retryMargin > 0)
                    {
                        Dispatcher.Invoke(() =>
                        {
                            saveTradeAndShowInUI(retryMargin);
                            TbStatusLeft.Text = "Draft trade successfully saved with retrieved margin.";
                            MessageBox.Show("Draft trade successfully saved with retrieved margin of Rs " + retryMargin.ToString("N2"), "Draft Trade Saved", MessageBoxButton.OK, MessageBoxImage.Information);
                        });
                    }
                    else
                    {
                        Dispatcher.Invoke(() =>
                        {
                            TbStatusLeft.Text = "Failed to retrieve margin after retries. Trade aborted.";
                            MessageBox.Show("Failed to retrieve margin from Kotak Neo API after retries. Draft trade placement aborted to prevent incorrect details.", "Margin Fetch Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                        });
                    }
                });
            }
        }

        private async Task LoadStrategyMarginDeferredAsync(List<StrategyLeg> legs)
        {
            // 1. Cancel previous pending margin loads
            if (_marginLoadCts != null)
            {
                try
                {
                    _marginLoadCts.Cancel();
                    _marginLoadCts.Dispose();
                }
                catch { }
            }

            _marginLoadCts = new System.Threading.CancellationTokenSource();
            var token = _marginLoadCts.Token;

            // 2. Reset margin states
            _isMarginLoaded = false;
            _loadedCombinedMargin = 0;
            _loadedCeMargin = 0;
            _loadedPeMargin = 0;

            if (legs == null || legs.Count == 0) return;

            // Run in background thread to avoid blocking the UI
            await Task.Run(async () =>
            {
                try
                {
                    // 3. Wait for 3 seconds to avoid rate limits
                    await Task.Delay(3000, token);
                    if (token.IsCancellationRequested) return;

                    // Fetch live quotes to update option premiums
                    var symbols = legs.Select(l => l.TradingSymbol).Distinct().ToList();
                    if (symbols.Count > 0)
                    {
                        try
                        {
                            var quotes = await _fyersClient.GetQuotesAsync(symbols);
                            if (quotes != null && !token.IsCancellationRequested)
                            {
                                QuoteData quote;
                                foreach (var leg in legs)
                                {
                                    if (quotes.TryGetValue(leg.TradingSymbol, out quote) && quote.LastPrice > 0)
                                    {
                                        leg.EntryPrice = quote.LastPrice;
                                    }
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine("[WARNING] Failed to fetch quotes in LoadStrategyMarginDeferredAsync: " + ex.Message);
                        }
                    }
                    if (token.IsCancellationRequested) return;

                    // 4. Fetch Combined Margin using EstimateStrategyMargin
                    double combinedMargin = await EstimateStrategyMargin(legs, true);
                    if (token.IsCancellationRequested) return;

                    // 5. Fetch CE Margin using EstimateStrategyMargin
                    var ceLegs = legs.Where(l => string.Equals(l.InstrumentType, "CE", StringComparison.OrdinalIgnoreCase)).ToList();
                    await Task.Delay(500, token);
                    if (token.IsCancellationRequested) return;

                    double ceMargin = ceLegs.Count > 0 ? await EstimateStrategyMargin(ceLegs, true) : 0;
                    if (token.IsCancellationRequested) return;

                    // 6. Fetch PE Margin using EstimateStrategyMargin
                    var peLegs = legs.Where(l => string.Equals(l.InstrumentType, "PE", StringComparison.OrdinalIgnoreCase)).ToList();
                    await Task.Delay(500, token);
                    if (token.IsCancellationRequested) return;

                    double peMargin = peLegs.Count > 0 ? await EstimateStrategyMargin(peLegs, true) : 0;
                    if (token.IsCancellationRequested) return;

                    // 7. Store loaded margin values and refresh UI
                    Dispatcher.Invoke(() =>
                    {
                        if (token.IsCancellationRequested) return;

                        _loadedCombinedMargin = combinedMargin;
                        _loadedCeMargin = ceMargin;
                        _loadedPeMargin = peMargin;
                        _isMarginLoaded = true;

                        // Trigger refresh to update UI with the actual loaded margins
                        RefreshStrategyChartsAsync();
                    });
                }
                catch (TaskCanceledException) { }
                catch (Exception ex)
                {
                    Console.WriteLine("[ERROR] Failed loading deferred strategy margin: " + ex.Message);
                }
            });
        }

        private string GetLegsHashKey(List<StrategyLeg> legs)
        {
            if (legs == null || legs.Count == 0) return "";
            var sorted = legs.OrderBy(l => l.TradingSymbol).ThenBy(l => l.Side).ThenBy(l => l.Quantity);
            var parts = sorted.Select(l => string.Format("{0}_{1}_{2}", l.TradingSymbol, l.Side, l.Quantity));
            return string.Join("|", parts);
        }

        private async Task<double> EstimateStrategyMargin(List<StrategyLeg> legs, bool useApi = false)
        {
            if (legs == null || legs.Count == 0) return 0;

            string key = GetLegsHashKey(legs);
            if (!useApi && !string.IsNullOrEmpty(key))
            {
                double cachedVal;
                if (_strategyMarginCache.TryGetValue(key, out cachedVal) && cachedVal > 0)
                {
                    return cachedVal;
                }
            }

            if (useApi)
            {
                var symbols = legs.Select(l => l.TradingSymbol).Distinct().ToList();
                if (symbols.Count > 0)
                {
                    try
                    {
                        var quotes = await _fyersClient.GetQuotesAsync(symbols);
                        if (quotes != null)
                        {
                            QuoteData quote;
                            foreach (var leg in legs)
                            {
                                if (quotes.TryGetValue(leg.TradingSymbol, out quote) && quote.LastPrice > 0)
                                {
                                    leg.EntryPrice = quote.LastPrice;
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("[WARNING] Failed to fetch quotes in EstimateStrategyMargin: " + ex.Message);
                    }
                }
            }

            var sortedLegsForMargin = legs.OrderByDescending(l => l.Side).ToList();
            var marginOrders = new List<object>();
            foreach (var leg in sortedLegsForMargin)
            {
                int lotSize = GetLotSizeForSymbol(leg.TradingSymbol);

                marginOrders.Add(new
                {
                    symbol = leg.TradingSymbol,
                    qty = leg.Quantity * lotSize,
                    side = leg.Side,
                    type = 2,
                    productType = "MARGIN",
                    limitPrice = 0,
                    stopLossPrice = 0
                });
            }

            double apiMargin = 0;
            try
            {
                apiMargin = await _fyersClient.GetMultiOrderMarginAsync(marginOrders);
                if (apiMargin > 0)
                {
                    _lastStrategyApiMargin = apiMargin;
                    if (!string.IsNullOrEmpty(key))
                    {
                        _strategyMarginCache[key] = apiMargin;
                    }
                    return apiMargin;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("API Margin fetch failed: " + ex.Message);
            }

            // Offline Fallback Margin Estimation
            double totalMargin = 0;
            foreach (var leg in legs)
            {
                double premium = leg.EntryPrice > 0 ? leg.EntryPrice : (leg.Strike * 0.01);
                int lotSize = GetLotSizeForSymbol(leg.TradingSymbol);
                int size = leg.Quantity * lotSize;

                if (leg.Side == 1) // BUY
                {
                    totalMargin += premium * size;
                }
                else // SELL
                {
                    totalMargin += premium * size * 12.0;
                }
            }

            if (!string.IsNullOrEmpty(key))
            {
                _strategyMarginCache[key] = totalMargin;
            }
            return totalMargin;
        }

        private string FormatStrategyLegsDescription(List<StrategyLeg> legs)
        {
            if (legs == null || legs.Count == 0) return "";
            var parts = new List<string>();
            foreach (var leg in legs)
            {
                string sideChar = leg.Side == 1 ? "B" : "S";
                string sideColor = leg.Side == 1 ? "#66bb6a" : "#ef5350"; // Green for BUY, red for SELL

                DateTime expDate;
                string expStr = leg.Expiry;
                if (DateTime.TryParse(leg.Expiry, out expDate))
                {
                    expStr = expDate.ToString("ddMMMyy", System.Globalization.CultureInfo.InvariantCulture).ToUpper();
                }

                // S 1x 24000.0 CE (02JUN26)
                string partHtml = string.Format(
                    "<span style='color:{0}'>{1} <b>{2}x</b> {3:F1} {4} ({5})</span>",
                    sideColor, sideChar, leg.Quantity, leg.Strike, leg.InstrumentType, expStr
                );
                parts.Add(partHtml);
            }

            return string.Join(" <span style='color:#aaa'>+</span> ", parts);
        }

        private async void RefreshStrategyChartsAsync()
        {
            if (WebStrategyDashboard == null) return;

            // Cancel any pending refresh
            if (_strategyChartCts != null)
            {
                try
                {
                    _strategyChartCts.Cancel();
                }
                catch { }
            }
            _strategyChartCts = new System.Threading.CancellationTokenSource();
            var token = _strategyChartCts.Token;

            await EnsureWebViewInitializedAsync("strategy");
            if (token.IsCancellationRequested) return;
            if (!_strategyWebViewReady || WebStrategyDashboard.CoreWebView2 == null) return;
            if (_activeStrategyLegs == null || _activeStrategyLegs.Count == 0) return;

            TbStatusLeft.Text = "Loading strategy spread data...";

            try
            {
                int days = 30;
                int.TryParse(TxtHistoryDays.Text, out days);
                DateTime fromDate = DpStart.SelectedDate ?? DateTime.Today.AddDays(-days);
                DateTime toDate = DpEnd.SelectedDate ?? DateTime.Today;

                var legsData = new List<Tuple<StrategyLeg, List<Candle>>>();
                string indexName = LbIndices.SelectedItem != null ? LbIndices.SelectedItem.ToString() : "NIFTY";

                var invalidStrikes = new List<string>();
                var missingDataStrikes = new List<string>();
                var rateLimitedStrikes = new List<string>();
                var apiErrorStrikes = new List<string>();
                string lastRateLimitDetail = null;
                foreach (var leg in _activeStrategyLegs)
                {
                    if (token.IsCancellationRequested) return;
                    bool isMock = string.IsNullOrEmpty(leg.TradingSymbol) || leg.TradingSymbol.StartsWith("MOCK_");
                    List<Candle> candles = null;
                    string strikeDesc = string.Format("{0} {1:F1} ({2})", leg.InstrumentType, leg.Strike, leg.Expiry);
                    bool hitRateLimit = false;
                    string legApiError = null;

                    if (!isMock)
                    {
                        try
                        {
                            candles = await _fyersClient.GetHistoryAsync(leg.TradingSymbol, (CbResolution.SelectedItem as ComboBoxItem).Tag.ToString(), fromDate, toDate, throwOnError: true);
                        }
                        catch (Exception apiEx)
                        {
                            string msg = apiEx.Message ?? "";
                            if (msg.IndexOf("rate limit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                msg.IndexOf("429", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                msg.IndexOf("-360", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                msg.IndexOf("limit", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                hitRateLimit = true;
                                lastRateLimitDetail = msg;
                            }
                            else
                            {
                                legApiError = msg;
                            }
                        }
                        if (token.IsCancellationRequested) return;
                    }

                    if (candles == null || candles.Count == 0)
                    {
                        candles = _tradingData.GetHistoryFromSQLite(indexName, leg.Expiry, leg.Strike, leg.InstrumentType, fromDate, toDate);
                    }

                    if (candles == null || candles.Count == 0)
                    {
                        if (isMock)
                        {
                            invalidStrikes.Add(strikeDesc);
                        }
                        else if (hitRateLimit)
                        {
                            rateLimitedStrikes.Add(strikeDesc);
                        }
                        else if (!string.IsNullOrEmpty(legApiError))
                        {
                            apiErrorStrikes.Add(strikeDesc + " — " + legApiError);
                        }
                        else
                        {
                            missingDataStrikes.Add(strikeDesc);
                        }
                    }
                    else
                    {
                        legsData.Add(Tuple.Create(leg, candles));
                    }
                }

                if (token.IsCancellationRequested) return;

                if (invalidStrikes.Count > 0 || missingDataStrikes.Count > 0 || rateLimitedStrikes.Count > 0 || apiErrorStrikes.Count > 0)
                {
                    var msgBuilder = new System.Text.StringBuilder();
                    string dialogTitle = "Option Leg Verification Failed";

                    if (rateLimitedStrikes.Count > 0)
                    {
                        dialogTitle = "Kotak Neo API Rate Limit Reached";
                        msgBuilder.AppendLine("⚠️ Kotak Neo API rate limit was exceeded while fetching historical data for these leg(s):\n");
                        foreach (var s in rateLimitedStrikes)
                        {
                            msgBuilder.AppendLine("  • " + s);
                        }
                        msgBuilder.AppendLine();
                        if (!string.IsNullOrEmpty(lastRateLimitDetail))
                        {
                            msgBuilder.AppendLine("API Response: " + lastRateLimitDetail);
                            msgBuilder.AppendLine();
                        }
                        msgBuilder.AppendLine("Wait a few seconds and click Refresh, or open the API Monitor window to inspect request rates (Kotak Neo Historical limit: ~1 req/sec).");
                    }
                    else
                    {
                        msgBuilder.AppendLine("Strategy spread chart cannot be plotted due to option leg verification issues:\n");

                        if (invalidStrikes.Count > 0)
                        {
                            msgBuilder.AppendLine("❌ INVALID STRIKE(S) (NOT FOUND ON EXCHANGE):");
                            msgBuilder.AppendLine("These strikes do not exist for this index and expiry, or are not available in the instrument token list:");
                            foreach (var s in invalidStrikes)
                            {
                                msgBuilder.AppendLine("  • " + s);
                            }
                            msgBuilder.AppendLine();
                        }

                        if (apiErrorStrikes.Count > 0)
                        {
                            msgBuilder.AppendLine("❌ KOTAK NEO API ERROR(S):");
                            foreach (var s in apiErrorStrikes)
                            {
                                msgBuilder.AppendLine("  • " + s);
                            }
                            msgBuilder.AppendLine();
                        }

                        if (missingDataStrikes.Count > 0)
                        {
                            msgBuilder.AppendLine("⚠️ VALID STRIKE(S) WITH MISSING HISTORICAL DATA:");
                            msgBuilder.AppendLine("These are valid strikes, but no historical candle/volume data could be retrieved from the Kotak Neo API or local database (often due to low trading volume on far-month expiries):");
                            foreach (var s in missingDataStrikes)
                            {
                                msgBuilder.AppendLine("  • " + s);
                            }
                            msgBuilder.AppendLine();
                        }

                        msgBuilder.AppendLine("Please check your strategy legs or strike differences, and try again.");
                    }

                    if (token.IsCancellationRequested) return;

                    MessageBox.Show(
                        msgBuilder.ToString(),
                        dialogTitle,
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning
                    );

                    TbStatusLeft.Text = rateLimitedStrikes.Count > 0
                        ? "Strategy loading aborted: Kotak Neo API rate limit reached."
                        : "Strategy loading aborted: invalid strikes or missing data found.";
                    return;
                }

                if (token.IsCancellationRequested) return;

                // Update strategy leg candles mapping for real-time live charting
                _strategyLegCandles = new Dictionary<string, List<Candle>>();
                foreach (var tuple in legsData)
                {
                    if (tuple.Item1 != null && !string.IsNullOrEmpty(tuple.Item1.TradingSymbol))
                    {
                        _strategyLegCandles[tuple.Item1.TradingSymbol] = tuple.Item2;
                    }
                }
                UpdateStrategyWebSocketSubscriptions();

                for (int i = 0; i < _activeStrategyLegs.Count; i++)
                {
                    var candles = legsData[i].Item2;
                    if (candles != null && candles.Count > 0)
                    {
                        _activeStrategyLegs[i].EntryPrice = candles.Last().Close;
                    }
                }

                if (token.IsCancellationRequested) return;

                var combinedCandles = await Task.Run(() => TradingData.AlignAndMergeStrategyLegs(legsData));
                if (token.IsCancellationRequested) return;
                if (combinedCandles == null || combinedCandles.Count == 0)
                {
                    TbStatusLeft.Text = "Strategy merged candles are empty.";
                    return;
                }

                var ceLegsData = legsData.Where(x => x.Item1.InstrumentType == "CE").ToList();
                var peLegsData = legsData.Where(x => x.Item1.InstrumentType == "PE").ToList();

                var ceCombinedCandles = await Task.Run(() => TradingData.AlignAndMergeStrategyLegs(ceLegsData));
                if (token.IsCancellationRequested) return;
                var peCombinedCandles = await Task.Run(() => TradingData.AlignAndMergeStrategyLegs(peLegsData));
                if (token.IsCancellationRequested) return;

                _lastCombinedCandles = combinedCandles;
                _lastCeCombinedCandles = ceCombinedCandles;
                _lastPeCombinedCandles = peCombinedCandles;

                double atmStrike = 23700;
                var selectedCe = LbCeList.SelectedItem as StrikeViewRow;
                if (selectedCe != null)
                {
                    atmStrike = selectedCe.Strike;
                }
                else
                {
                    var selectedPe = LbPeList.SelectedItem as StrikeViewRow;
                    if (selectedPe != null)
                    {
                        atmStrike = selectedPe.Strike;
                    }
                    else if (_latestUnderlyingLtp > 0)
                    {
                        atmStrike = _latestUnderlyingLtp;
                    }
                }

                double indexLtp = _latestUnderlyingLtp > 0 ? _latestUnderlyingLtp : atmStrike;

                int lotSize = 25;
                if (_activeStrategyLegs != null && _activeStrategyLegs.Count > 0)
                {
                    lotSize = GetLotSizeForSymbol(_activeStrategyLegs[0].TradingSymbol);
                }
                if (lotSize <= 0) lotSize = GetDefaultLotSizeForIndex(indexName);

                var currentLtps = _activeStrategyLegs.Select(l => l.EntryPrice).ToList();
                var payoff = await Task.Run(() => TradingData.CalculatePayoff(_activeStrategyLegs, indexLtp, currentLtps, lotSize));

                double combinedEntryPrice = 0;
                foreach (var leg in _activeStrategyLegs)
                {
                    combinedEntryPrice += leg.EntryPrice * leg.Quantity * leg.Side;
                }
                combinedEntryPrice = Math.Round(combinedEntryPrice, 2);

                List<long> expiryLines = null;
                if (string.Equals(indexName, "NIFTY", StringComparison.OrdinalIgnoreCase))
                {
                    expiryLines = GetNiftyExpiryTimestamps();
                }

                var combinedPayload = new
                {
                    titleLabel = FormatStrategyLegsDescription(_activeStrategyLegs),
                    details = string.Format(
                        "<span style='color:#aaa; font-size:12px;'>Margin: {0} | MaxP: {1} | MaxL: {2}</span>",
                        _isMarginLoaded ? _loadedCombinedMargin.ToString("N0") : "Loading...",
                        double.IsInfinity(payoff.MaxProfit) ? "Unlimited" : Math.Round(payoff.MaxProfit).ToString("N0"),
                        double.IsInfinity(payoff.MaxLoss) ? "Unlimited" : Math.Round(payoff.MaxLoss).ToString("N0")
                    ),
                    margin = _isMarginLoaded ? _loadedCombinedMargin.ToString("N0") : "Loading...",
                    latestMaxProfit = double.IsInfinity(payoff.MaxProfit) ? "Unlimited" : (object)Math.Round(payoff.MaxProfit),
                    latestMaxLoss = double.IsInfinity(payoff.MaxLoss) ? "Unlimited" : (object)Math.Round(payoff.MaxLoss),
                    legLabels = _activeStrategyLegs.Select(l => string.Format("{0} {1}", l.Strike, l.InstrumentType)).ToList(),
                    latestLegPrices = _activeStrategyLegs.Select(l => Math.Round(l.EntryPrice, 2)).ToList(),
                    chartMode = "line",
                    resolution = CbResolution.SelectedItem != null ? (CbResolution.SelectedItem as ComboBoxItem).Tag.ToString() : "15",
                    data = EnrichCandlesWithHistoricalPayoff(combinedCandles, _activeStrategyLegs, indexLtp, lotSize),
                    payoffData = new
                    {
                        spots = payoff.Spots,
                        pnls = payoff.Pnls,
                        breakevens = payoff.Breakevens,
                        spotPrice = payoff.SpotPrice,
                        maxProfit = double.IsInfinity(payoff.MaxProfit) ? 999999 : payoff.MaxProfit,
                        maxLoss = double.IsInfinity(payoff.MaxLoss) ? -999999 : payoff.MaxLoss,
                        title = string.Format("{0} Strategy Expiry Pay-off Profile", indexName)
                    },
                    strategyEntryTime = _activeStrategyEntryTime,
                    entryTimeStr = _activeStrategyEntryTimeStr,
                    strategyEntryPrice = combinedEntryPrice,
                    expiryLines = expiryLines
                };

                var ceLegs = _activeStrategyLegs.Where(x => x.InstrumentType == "CE").ToList();
                var cePayoff = ceLegs.Count > 0 ? await Task.Run(() => TradingData.CalculatePayoff(ceLegs, indexLtp, ceLegs.Select(l => l.EntryPrice).ToList(), lotSize)) : null;

                double ceEntryPrice = 0;
                foreach (var leg in ceLegs)
                {
                    ceEntryPrice += leg.EntryPrice * leg.Quantity * leg.Side;
                }
                ceEntryPrice = Math.Round(ceEntryPrice, 2);

                string ceDetailsText = "No CE legs configured";
                if (ceLegs.Count > 0 && cePayoff != null)
                {
                    ceDetailsText = string.Format(
                        "<span style='color:#aaa; font-size:12px;'>Margin: {0} | MaxP: {1} | MaxL: {2}</span>",
                        _isMarginLoaded ? _loadedCeMargin.ToString("N0") : "Loading...",
                        double.IsInfinity(cePayoff.MaxProfit) ? "Unlimited" : Math.Round(cePayoff.MaxProfit).ToString("N0"),
                        double.IsInfinity(cePayoff.MaxLoss) ? "Unlimited" : Math.Round(cePayoff.MaxLoss).ToString("N0")
                    );
                }

                var cePayload = new
                {
                    titleLabel = ceLegs.Count > 0 ? FormatStrategyLegsDescription(ceLegs) : "No CE legs",
                    details = ceDetailsText,
                    margin = _isMarginLoaded ? _loadedCeMargin.ToString("N0") : "Loading...",
                    latestMaxProfit = cePayoff != null ? (double.IsInfinity(cePayoff.MaxProfit) ? "Unlimited" : (object)Math.Round(cePayoff.MaxProfit)) : "N/A",
                    latestMaxLoss = cePayoff != null ? (double.IsInfinity(cePayoff.MaxLoss) ? "Unlimited" : (object)Math.Round(cePayoff.MaxLoss)) : "N/A",
                    legLabels = ceLegs.Select(l => string.Format("{0} {1}", l.Strike, l.InstrumentType)).ToList(),
                    latestLegPrices = ceLegs.Select(l => Math.Round(l.EntryPrice, 2)).ToList(),
                    chartMode = "line",
                    resolution = CbResolution.SelectedItem != null ? (CbResolution.SelectedItem as ComboBoxItem).Tag.ToString() : "15",
                    data = EnrichCandlesWithHistoricalPayoff(ceCombinedCandles, ceLegs, indexLtp, lotSize),
                    strategyEntryTime = _activeStrategyEntryTime,
                    entryTimeStr = _activeStrategyEntryTimeStr,
                    strategyEntryPrice = ceEntryPrice,
                    expiryLines = expiryLines
                };

                var peLegs = _activeStrategyLegs.Where(x => x.InstrumentType == "PE").ToList();
                var pePayoff = peLegs.Count > 0 ? await Task.Run(() => TradingData.CalculatePayoff(peLegs, indexLtp, peLegs.Select(l => l.EntryPrice).ToList(), lotSize)) : null;

                double peEntryPrice = 0;
                foreach (var leg in peLegs)
                {
                    peEntryPrice += leg.EntryPrice * leg.Quantity * leg.Side;
                }
                peEntryPrice = Math.Round(peEntryPrice, 2);

                string peDetailsText = "No PE legs configured";
                if (peLegs.Count > 0 && pePayoff != null)
                {
                    peDetailsText = string.Format(
                        "<span style='color:#aaa; font-size:12px;'>Margin: {0} | MaxP: {1} | MaxL: {2}</span>",
                        _isMarginLoaded ? _loadedPeMargin.ToString("N0") : "Loading...",
                        double.IsInfinity(pePayoff.MaxProfit) ? "Unlimited" : Math.Round(pePayoff.MaxProfit).ToString("N0"),
                        double.IsInfinity(pePayoff.MaxLoss) ? "Unlimited" : Math.Round(pePayoff.MaxLoss).ToString("N0")
                    );
                }

                var pePayload = new
                {
                    titleLabel = peLegs.Count > 0 ? FormatStrategyLegsDescription(peLegs) : "No PE legs",
                    details = peDetailsText,
                    margin = _isMarginLoaded ? _loadedPeMargin.ToString("N0") : "Loading...",
                    latestMaxProfit = pePayoff != null ? (double.IsInfinity(pePayoff.MaxProfit) ? "Unlimited" : (object)Math.Round(pePayoff.MaxProfit)) : "N/A",
                    latestMaxLoss = pePayoff != null ? (double.IsInfinity(pePayoff.MaxLoss) ? "Unlimited" : (object)Math.Round(pePayoff.MaxLoss)) : "N/A",
                    legLabels = peLegs.Select(l => string.Format("{0} {1}", l.Strike, l.InstrumentType)).ToList(),
                    latestLegPrices = peLegs.Select(l => Math.Round(l.EntryPrice, 2)).ToList(),
                    chartMode = "line",
                    resolution = CbResolution.SelectedItem != null ? (CbResolution.SelectedItem as ComboBoxItem).Tag.ToString() : "15",
                    data = EnrichCandlesWithHistoricalPayoff(peCombinedCandles, peLegs, indexLtp, lotSize),
                    strategyEntryTime = _activeStrategyEntryTime,
                    entryTimeStr = _activeStrategyEntryTimeStr,
                    strategyEntryPrice = peEntryPrice,
                    expiryLines = expiryLines
                };

                object combinedPayloadToSend = combinedPayload;
                object cePayloadToSend = cePayload;
                object pePayloadToSend = pePayload;

                if (_activeStrategyType == "ce")
                {
                    combinedPayloadToSend = new
                    {
                        titleLabel = "COMBINED",
                        details = "Inactive",
                        chartMode = "line",
                        resolution = CbResolution.SelectedItem != null ? (CbResolution.SelectedItem as ComboBoxItem).Tag.ToString() : "15",
                        data = new List<object>(),
                        emptyText = "Inactive Section",
                        emptyHint = "This section is inactive for the current watchlist item"
                    };
                    pePayloadToSend = new
                    {
                        titleLabel = "PE SPREAD",
                        details = "Inactive",
                        chartMode = "line",
                        resolution = CbResolution.SelectedItem != null ? (CbResolution.SelectedItem as ComboBoxItem).Tag.ToString() : "15",
                        data = new List<object>(),
                        emptyText = "Inactive Section",
                        emptyHint = "This section is inactive for the current watchlist item"
                    };
                }
                else if (_activeStrategyType == "pe")
                {
                    combinedPayloadToSend = new
                    {
                        titleLabel = "COMBINED",
                        details = "Inactive",
                        chartMode = "line",
                        resolution = CbResolution.SelectedItem != null ? (CbResolution.SelectedItem as ComboBoxItem).Tag.ToString() : "15",
                        data = new List<object>(),
                        emptyText = "Inactive Section",
                        emptyHint = "This section is inactive for the current watchlist item"
                    };
                    cePayloadToSend = new
                    {
                        titleLabel = "CE SPREAD",
                        details = "Inactive",
                        chartMode = "line",
                        resolution = CbResolution.SelectedItem != null ? (CbResolution.SelectedItem as ComboBoxItem).Tag.ToString() : "15",
                        data = new List<object>(),
                        emptyText = "Inactive Section",
                        emptyHint = "This section is inactive for the current watchlist item"
                    };
                }
                else if (_activeStrategyType == "combined")
                {
                    cePayloadToSend = new
                    {
                        titleLabel = "CE SPREAD",
                        details = "Inactive",
                        chartMode = "line",
                        resolution = CbResolution.SelectedItem != null ? (CbResolution.SelectedItem as ComboBoxItem).Tag.ToString() : "15",
                        data = new List<object>(),
                        emptyText = "Inactive Section",
                        emptyHint = "This section is inactive for the current watchlist item"
                    };
                    pePayloadToSend = new
                    {
                        titleLabel = "PE SPREAD",
                        details = "Inactive",
                        chartMode = "line",
                        resolution = CbResolution.SelectedItem != null ? (CbResolution.SelectedItem as ComboBoxItem).Tag.ToString() : "15",
                        data = new List<object>(),
                        emptyText = "Inactive Section",
                        emptyHint = "This section is inactive for the current watchlist item"
                    };
                }

                var jsonSettings = new Newtonsoft.Json.JsonSerializerSettings
                {
                    NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore
                };
                if (token.IsCancellationRequested) return;
                string combinedJson = Newtonsoft.Json.JsonConvert.SerializeObject(combinedPayloadToSend, jsonSettings);
                await WebStrategyDashboard.CoreWebView2.ExecuteScriptAsync(string.Format("updateStrategyChart('combined', {0});", combinedJson));

                if (token.IsCancellationRequested) return;
                string ceJson = Newtonsoft.Json.JsonConvert.SerializeObject(cePayloadToSend, jsonSettings);
                await WebStrategyDashboard.CoreWebView2.ExecuteScriptAsync(string.Format("updateStrategyChart('ce', {0});", ceJson));

                if (token.IsCancellationRequested) return;
                string peJson = Newtonsoft.Json.JsonConvert.SerializeObject(pePayloadToSend, jsonSettings);
                await WebStrategyDashboard.CoreWebView2.ExecuteScriptAsync(string.Format("updateStrategyChart('pe', {0});", peJson));

                if (token.IsCancellationRequested) return;
                TbStatusLeft.Text = "Strategy charts loaded.";
            }
            catch (Exception ex)
            {
                TbStatusLeft.Text = "Strategy chart error: " + ex.Message;
                Console.WriteLine("[ERROR] RefreshStrategyChartsAsync failed: " + ex.Message);
            }
        }

        private List<object> EnrichCandlesWithHistoricalPayoff(List<Candle> candles, List<StrategyLeg> legs, double indexLtp, int lotSize)
        {
            var enriched = new List<object>();
            if (candles == null) return enriched;

            var legCandleMaps = new List<Dictionary<long, double>>();
            foreach (var leg in legs)
            {
                var dict = new Dictionary<long, double>();
                List<Candle> cList = null;
                if (!string.IsNullOrEmpty(leg.TradingSymbol) && _strategyLegCandles.TryGetValue(leg.TradingSymbol, out cList) && cList != null)
                {
                    foreach (var candle in cList)
                    {
                        dict[candle.Timestamp] = candle.Close;
                    }
                }
                legCandleMaps.Add(dict);
            }

            foreach (var c in candles)
            {
                var legPricesAtT = new List<double>();
                for (int i = 0; i < legs.Count; i++)
                {
                    double price = 0;
                    if (legCandleMaps[i].TryGetValue(c.Timestamp, out price))
                    {
                        legPricesAtT.Add(price);
                    }
                    else
                    {
                        legPricesAtT.Add(legs[i].EntryPrice);
                    }
                }

                double maxProfit = 0;
                double maxLoss = 0;

                if (legs.Count > 0)
                {
                    var payoffAtT = TradingData.CalculatePayoff(legs, indexLtp, legPricesAtT, lotSize);
                    maxProfit = payoffAtT.MaxProfit;
                    maxLoss = payoffAtT.MaxLoss;
                }

                enriched.Add(new
                {
                    time = c.Timestamp,
                    open = double.IsNaN(c.Open) ? (double?)null : c.Open,
                    high = double.IsNaN(c.High) ? (double?)null : c.High,
                    low = double.IsNaN(c.Low) ? (double?)null : c.Low,
                    close = double.IsNaN(c.Close) ? (double?)null : c.Close,
                    value = double.IsNaN(c.Close) ? (double?)null : c.Close,
                    maxProfit = double.IsInfinity(maxProfit) || maxProfit >= 999999 ? "Unlimited" : (object)Math.Round(maxProfit),
                    maxLoss = double.IsInfinity(maxLoss) || maxLoss <= -999999 ? "Unlimited" : (object)Math.Round(maxLoss),
                    legPrices = legPricesAtT.Select(p => Math.Round(p, 2)).ToList()
                });
            }

            return enriched;
        }

        private async void UpdateStrategyWebSocketSubscriptions()
        {
            if (_webSocket == null) return;

            var oldSymbols = new List<string>(_subscribedStrategySymbols);
            var newSymbols = new List<string>();

            if (_activeStrategyLegs != null)
            {
                foreach (var leg in _activeStrategyLegs)
                {
                    if (!string.IsNullOrEmpty(leg.TradingSymbol) && !leg.TradingSymbol.StartsWith("MOCK_"))
                    {
                        newSymbols.Add(leg.TradingSymbol);
                    }
                }
            }

            // De-duplicate new symbols
            newSymbols = newSymbols.Distinct().ToList();

            try
            {
                // Unsubscribe from old strategy symbols
                if (oldSymbols.Count > 0)
                {
                    await _webSocket.UnsubscribeAsync(oldSymbols);
                }

                // Subscribe to new strategy symbols
                if (newSymbols.Count > 0)
                {
                    await _webSocket.SubscribeAsync(newSymbols);
                }

                _subscribedStrategySymbols = newSymbols;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] UpdateStrategyWebSocketSubscriptions failed: " + ex.Message);
            }
        }

        private async void UpdateStrategyLegLiveTick(string symbol, double newLtp, long cumulativeVolume = -1)
        {
            if (!_strategyWebViewReady || WebStrategyDashboard == null || WebStrategyDashboard.CoreWebView2 == null) return;
            if (_strategyLegCandles == null || !_strategyLegCandles.ContainsKey(symbol)) return;

            try
            {
                var candlesList = _strategyLegCandles[symbol];
                if (candlesList == null || candlesList.Count == 0) return;

                // 1. Calculate Tick Time in IST shifted format (GMT+5:30)
                long tickTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 19800;

                // 2. Resolve Resolution in minutes
                long resolutionMinutes = 15;
                if (CbResolution.SelectedItem is ComboBoxItem)
                {
                    string resText = (CbResolution.SelectedItem as ComboBoxItem).Content.ToString();
                    if (resText.EndsWith("m")) resText = resText.Substring(0, resText.Length - 1);
                    long.TryParse(resText, out resolutionMinutes);
                }
                if (resolutionMinutes <= 0) resolutionMinutes = 15;

                long intervalSeconds = resolutionMinutes * 60;
                long candleStart = tickTimestamp - (tickTimestamp % intervalSeconds);

                var lastCandle = candlesList.Last();
                bool isNewCandle = candleStart > lastCandle.Timestamp;

                if (isNewCandle)
                {
                    var newCandle = new Candle
                    {
                        Timestamp = candleStart,
                        Date = DateTime.Now,
                        Open = newLtp,
                        High = newLtp,
                        Low = newLtp,
                        Close = newLtp,
                        Volume = 0,
                        OpenInterest = 0
                    };
                    candlesList.Add(newCandle);
                }
                else
                {
                    lastCandle.Close = newLtp;
                    if (newLtp > lastCandle.High) lastCandle.High = newLtp;
                    if (newLtp < lastCandle.Low) lastCandle.Low = newLtp;
                }

                var activeCandle = candlesList.Last();

                // Update Volume
                if (cumulativeVolume >= 0 && !string.IsNullOrEmpty(symbol))
                {
                    long prevVol = 0;
                    if (_lastCumulativeVolume.TryGetValue(symbol, out prevVol))
                    {
                        long delta = cumulativeVolume - prevVol;
                        if (delta > 0)
                        {
                            activeCandle.Volume += (int)delta;
                            _lastCumulativeVolume[symbol] = cumulativeVolume;
                        }
                        else if (cumulativeVolume < prevVol)
                        {
                            _lastCumulativeVolume[symbol] = cumulativeVolume;
                        }
                    }
                    else
                    {
                        _lastCumulativeVolume[symbol] = cumulativeVolume;
                    }
                }

                // Update entry price/LTP in _activeStrategyLegs too
                foreach (var leg in _activeStrategyLegs)
                {
                    if (leg.TradingSymbol == symbol)
                    {
                        leg.EntryPrice = newLtp;
                    }
                }

                // 3. Re-run alignment and merge for combined, ce, and pe spreads
                var legsData = new List<Tuple<StrategyLeg, List<Candle>>>();
                foreach (var leg in _activeStrategyLegs)
                {
                    if (_strategyLegCandles.ContainsKey(leg.TradingSymbol))
                    {
                        legsData.Add(Tuple.Create(leg, _strategyLegCandles[leg.TradingSymbol]));
                    }
                }

                if (legsData.Count == 0) return;

                var combinedCandles = TradingData.AlignAndMergeStrategyLegs(legsData);
                if (combinedCandles == null || combinedCandles.Count == 0) return;

                var ceLegsData = legsData.Where(x => x.Item1.InstrumentType == "CE").ToList();
                var peLegsData = legsData.Where(x => x.Item1.InstrumentType == "PE").ToList();

                var ceCombinedCandles = TradingData.AlignAndMergeStrategyLegs(ceLegsData);
                var peCombinedCandles = TradingData.AlignAndMergeStrategyLegs(peLegsData);

                // Run payoff calculations first so we can reuse them in candle updates
                double atmStrike = 23700;
                var selectedCe = LbCeList.SelectedItem as StrikeViewRow;
                if (selectedCe != null) atmStrike = selectedCe.Strike;
                else
                {
                    var selectedPe = LbPeList.SelectedItem as StrikeViewRow;
                    if (selectedPe != null) atmStrike = selectedPe.Strike;
                    else if (_latestUnderlyingLtp > 0) atmStrike = _latestUnderlyingLtp;
                }

                string indexName = LbIndices.SelectedItem != null ? LbIndices.SelectedItem.ToString() : "NIFTY";
                int lotSize = 25;
                if (_activeStrategyLegs != null && _activeStrategyLegs.Count > 0)
                {
                    lotSize = GetLotSizeForSymbol(_activeStrategyLegs[0].TradingSymbol);
                }
                if (lotSize <= 0) lotSize = GetDefaultLotSizeForIndex(indexName);

                double indexLtp = _latestUnderlyingLtp > 0 ? _latestUnderlyingLtp : atmStrike;
                var currentLtps = _activeStrategyLegs.Select(l => l.EntryPrice).ToList();
                var payoff = TradingData.CalculatePayoff(_activeStrategyLegs, indexLtp, currentLtps, lotSize);

                var ceLegs = _activeStrategyLegs.Where(x => x.InstrumentType == "CE").ToList();
                var cePayoff = ceLegs.Count > 0 ? TradingData.CalculatePayoff(ceLegs, indexLtp, ceLegs.Select(l => l.EntryPrice).ToList(), lotSize) : null;

                var peLegs = _activeStrategyLegs.Where(x => x.InstrumentType == "PE").ToList();
                var pePayoff = peLegs.Count > 0 ? TradingData.CalculatePayoff(peLegs, indexLtp, peLegs.Select(l => l.EntryPrice).ToList(), lotSize) : null;

                // 4. Send live tick to combined
                var activeCombined = combinedCandles.Last();
                var combinedPayload = new
                {
                    candle = new
                    {
                        time = activeCombined.Timestamp,
                        open = double.IsNaN(activeCombined.Open) ? (double?)null : activeCombined.Open,
                        high = double.IsNaN(activeCombined.High) ? (double?)null : activeCombined.High,
                        low = double.IsNaN(activeCombined.Low) ? (double?)null : activeCombined.Low,
                        close = double.IsNaN(activeCombined.Close) ? (double?)null : activeCombined.Close,
                        volume = activeCombined.Volume,
                        maxProfit = double.IsInfinity(payoff.MaxProfit) ? "Unlimited" : (object)Math.Round(payoff.MaxProfit),
                        maxLoss = double.IsInfinity(payoff.MaxLoss) ? "Unlimited" : (object)Math.Round(payoff.MaxLoss),
                        legPrices = _activeStrategyLegs.Select(l => Math.Round(l.EntryPrice, 2)).ToList()
                    }
                };
                var jsonSettings = new Newtonsoft.Json.JsonSerializerSettings
                {
                    NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore
                };
                string combinedJson = Newtonsoft.Json.JsonConvert.SerializeObject(combinedPayload, jsonSettings);
                await WebStrategyDashboard.CoreWebView2.ExecuteScriptAsync(string.Format("updateLiveTick('combined', {0});", combinedJson));

                // 5. Send live tick to CE spread
                if (ceCombinedCandles != null && ceCombinedCandles.Count > 0)
                {
                    var activeCe = ceCombinedCandles.Last();
                    var cePayload = new
                    {
                        candle = new
                        {
                            time = activeCe.Timestamp,
                            open = double.IsNaN(activeCe.Open) ? (double?)null : activeCe.Open,
                            high = double.IsNaN(activeCe.High) ? (double?)null : activeCe.High,
                            low = double.IsNaN(activeCe.Low) ? (double?)null : activeCe.Low,
                            close = double.IsNaN(activeCe.Close) ? (double?)null : activeCe.Close,
                            volume = activeCe.Volume,
                            maxProfit = cePayoff != null ? (double.IsInfinity(cePayoff.MaxProfit) ? "Unlimited" : (object)Math.Round(cePayoff.MaxProfit)) : "N/A",
                            maxLoss = cePayoff != null ? (double.IsInfinity(cePayoff.MaxLoss) ? "Unlimited" : (object)Math.Round(cePayoff.MaxLoss)) : "N/A",
                            legPrices = ceLegs.Select(l => Math.Round(l.EntryPrice, 2)).ToList()
                        }
                    };
                    string ceJson = Newtonsoft.Json.JsonConvert.SerializeObject(cePayload, jsonSettings);
                    await WebStrategyDashboard.CoreWebView2.ExecuteScriptAsync(string.Format("updateLiveTick('ce', {0});", ceJson));
                }

                // 6. Send live tick to PE spread
                if (peCombinedCandles != null && peCombinedCandles.Count > 0)
                {
                    var activePe = peCombinedCandles.Last();
                    var pePayload = new
                    {
                        candle = new
                        {
                            time = activePe.Timestamp,
                            open = double.IsNaN(activePe.Open) ? (double?)null : activePe.Open,
                            high = double.IsNaN(activePe.High) ? (double?)null : activePe.High,
                            low = double.IsNaN(activePe.Low) ? (double?)null : activePe.Low,
                            close = double.IsNaN(activePe.Close) ? (double?)null : activePe.Close,
                            volume = activePe.Volume,
                            maxProfit = pePayoff != null ? (double.IsInfinity(pePayoff.MaxProfit) ? "Unlimited" : (object)Math.Round(pePayoff.MaxProfit)) : "N/A",
                            maxLoss = pePayoff != null ? (double.IsInfinity(pePayoff.MaxLoss) ? "Unlimited" : (object)Math.Round(pePayoff.MaxLoss)) : "N/A",
                            legPrices = peLegs.Select(l => Math.Round(l.EntryPrice, 2)).ToList()
                        }
                    };
                    string peJson = Newtonsoft.Json.JsonConvert.SerializeObject(pePayload, jsonSettings);
                    await WebStrategyDashboard.CoreWebView2.ExecuteScriptAsync(string.Format("updateLiveTick('pe', {0});", peJson));
                }

                // 7. Dynamic header strip details updating on tick!
                var detailsPayload = new
                {
                    titleLabel = FormatStrategyLegsDescription(_activeStrategyLegs),
                    details = string.Format(
                        "<span style='color:#aaa; font-size:12px;'>Margin: {0} | MaxP: {1} | MaxL: {2}</span>",
                        _isMarginLoaded ? _loadedCombinedMargin.ToString("N0") : "Loading...",
                        double.IsInfinity(payoff.MaxProfit) ? "Unlimited" : Math.Round(payoff.MaxProfit).ToString("N0"),
                        double.IsInfinity(payoff.MaxLoss) ? "Unlimited" : Math.Round(payoff.MaxLoss).ToString("N0")
                    ),
                    margin = _isMarginLoaded ? _loadedCombinedMargin.ToString("N0") : "Loading...",
                    latestMaxProfit = double.IsInfinity(payoff.MaxProfit) ? "Unlimited" : (object)Math.Round(payoff.MaxProfit),
                    latestMaxLoss = double.IsInfinity(payoff.MaxLoss) ? "Unlimited" : (object)Math.Round(payoff.MaxLoss),
                    legLabels = _activeStrategyLegs.Select(l => string.Format("{0} {1}", l.Strike, l.InstrumentType)).ToList(),
                    latestLegPrices = _activeStrategyLegs.Select(l => Math.Round(l.EntryPrice, 2)).ToList()
                };
                string detailsJson = Newtonsoft.Json.JsonConvert.SerializeObject(detailsPayload);
                await WebStrategyDashboard.CoreWebView2.ExecuteScriptAsync(string.Format("updateLiveTick('combined', {0});", detailsJson));

                if (ceCombinedCandles != null && ceCombinedCandles.Count > 0)
                {
                    var ceDetailsPayload = new
                    {
                        titleLabel = FormatStrategyLegsDescription(ceLegs),
                        details = string.Format(
                            "<span style='color:#aaa; font-size:12px;'>Margin: {0} | MaxP: {1} | MaxL: {2}</span>",
                            _isMarginLoaded ? _loadedCeMargin.ToString("N0") : "Loading...",
                            double.IsInfinity(cePayoff.MaxProfit) ? "Unlimited" : Math.Round(cePayoff.MaxProfit).ToString("N0"),
                            double.IsInfinity(cePayoff.MaxLoss) ? "Unlimited" : Math.Round(cePayoff.MaxLoss).ToString("N0")
                        ),
                        margin = _isMarginLoaded ? _loadedCeMargin.ToString("N0") : "Loading...",
                        latestMaxProfit = cePayoff != null ? (double.IsInfinity(cePayoff.MaxProfit) ? "Unlimited" : (object)Math.Round(cePayoff.MaxProfit)) : "N/A",
                        latestMaxLoss = cePayoff != null ? (double.IsInfinity(cePayoff.MaxLoss) ? "Unlimited" : (object)Math.Round(cePayoff.MaxLoss)) : "N/A",
                        legLabels = ceLegs.Select(l => string.Format("{0} {1}", l.Strike, l.InstrumentType)).ToList(),
                        latestLegPrices = ceLegs.Select(l => Math.Round(l.EntryPrice, 2)).ToList()
                    };
                    await WebStrategyDashboard.CoreWebView2.ExecuteScriptAsync(string.Format("updateLiveTick('ce', {0});", Newtonsoft.Json.JsonConvert.SerializeObject(ceDetailsPayload)));
                }

                if (peCombinedCandles != null && peCombinedCandles.Count > 0)
                {
                    var peDetailsPayload = new
                    {
                        titleLabel = FormatStrategyLegsDescription(peLegs),
                        details = string.Format(
                            "<span style='color:#aaa; font-size:12px;'>Margin: {0} | MaxP: {1} | MaxL: {2}</span>",
                            _isMarginLoaded ? _loadedPeMargin.ToString("N0") : "Loading...",
                            double.IsInfinity(pePayoff.MaxProfit) ? "Unlimited" : Math.Round(pePayoff.MaxProfit).ToString("N0"),
                            double.IsInfinity(pePayoff.MaxLoss) ? "Unlimited" : Math.Round(pePayoff.MaxLoss).ToString("N0")
                        ),
                        margin = _isMarginLoaded ? _loadedPeMargin.ToString("N0") : "Loading...",
                        latestMaxProfit = pePayoff != null ? (double.IsInfinity(pePayoff.MaxProfit) ? "Unlimited" : (object)Math.Round(pePayoff.MaxProfit)) : "N/A",
                        latestMaxLoss = pePayoff != null ? (double.IsInfinity(pePayoff.MaxLoss) ? "Unlimited" : (object)Math.Round(pePayoff.MaxLoss)) : "N/A",
                        legLabels = peLegs.Select(l => string.Format("{0} {1}", l.Strike, l.InstrumentType)).ToList(),
                        latestLegPrices = peLegs.Select(l => Math.Round(l.EntryPrice, 2)).ToList()
                    };
                    await WebStrategyDashboard.CoreWebView2.ExecuteScriptAsync(string.Format("updateLiveTick('pe', {0});", Newtonsoft.Json.JsonConvert.SerializeObject(peDetailsPayload)));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] UpdateStrategyLegLiveTick failed: " + ex.Message);
            }
        }

        private async void UpdateStrategyPayoffSpot(double newSpotPrice)
        {
            if (!_strategyWebViewReady || WebStrategyDashboard == null || WebStrategyDashboard.CoreWebView2 == null) return;
            try
            {
                string script = string.Format("if (typeof updatePayoffSpot === 'function') updatePayoffSpot({0});", newSpotPrice);
                await WebStrategyDashboard.CoreWebView2.ExecuteScriptAsync(script);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] UpdateStrategyPayoffSpot failed: " + ex.Message);
            }
        }

        private void SyncStrategyIndicatorToWebView()
        {
            if (!_strategyWebViewReady || WebStrategyDashboard == null || WebStrategyDashboard.CoreWebView2 == null) return;

            try
            {
                string indicatorName = "none";
                if (CbStrategyIndicator != null && CbStrategyIndicator.SelectedItem != null)
                {
                    var selectedItem = CbStrategyIndicator.SelectedItem as ComboBoxItem;
                    if (selectedItem != null)
                    {
                        string selectedText = selectedItem.Content.ToString();
                        if (selectedText == "Donchian Channel") indicatorName = "donchian";
                        else if (selectedText == "SMA") indicatorName = "sma";
                        else indicatorName = "none";
                    }
                }
                int period = 20;
                int parsedPeriod;
                if (TbStrategyIndicatorPeriod != null && int.TryParse(TbStrategyIndicatorPeriod.Text, out parsedPeriod))
                {
                    period = parsedPeriod;
                }
                string sourceName = "ohlc";
                if (CbStrategyIndicatorSource != null && CbStrategyIndicatorSource.SelectedItem != null)
                {
                    var selectedSource = CbStrategyIndicatorSource.SelectedItem as ComboBoxItem;
                    if (selectedSource != null)
                    {
                        sourceName = selectedSource.Content.ToString().ToLower();
                    }
                }

                var payload = new {
                    indicator = indicatorName,
                    period = period,
                    source = sourceName
                };
                string json = Newtonsoft.Json.JsonConvert.SerializeObject(payload);
                string indScript = string.Format("if (typeof setStrategyIndicator === 'function') setStrategyIndicator({0});", json);
                WebStrategyDashboard.CoreWebView2.ExecuteScriptAsync(indScript);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] SyncStrategyIndicatorToWebView failed: " + ex.Message);
            }
        }

        private void CbStrategyIndicator_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_settings == null) return;

            var comboBox = sender as ComboBox;
            if (comboBox == null || comboBox.SelectedItem == null) return;

            var selectedItem = comboBox.SelectedItem as ComboBoxItem;
            if (selectedItem == null) return;

            string selectedText = selectedItem.Content.ToString();
            string indicatorName = "none";
            if (selectedText == "Donchian Channel") indicatorName = "donchian";
            else if (selectedText == "SMA") indicatorName = "sma";

            _settings.StrategyIndicator = indicatorName;
            SettingsManager.Save(_settings);

            SyncStrategyIndicatorToWebView();
        }

        private void TbStrategyIndicatorPeriod_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_settings == null || TbStrategyIndicatorPeriod == null) return;

            int period;
            if (int.TryParse(TbStrategyIndicatorPeriod.Text, out period) && period > 0 && period <= 200)
            {
                _settings.StrategyIndicatorPeriod = period;
                SettingsManager.Save(_settings);
                SyncStrategyIndicatorToWebView();
            }
        }

        private void CbStrategyIndicatorSource_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_settings == null || CbStrategyIndicatorSource == null) return;

            var comboBox = sender as ComboBox;
            if (comboBox == null || comboBox.SelectedItem == null) return;

            var selectedItem = comboBox.SelectedItem as ComboBoxItem;
            if (selectedItem == null) return;

            string sourceName = selectedItem.Content.ToString().ToLower();
            _settings.StrategyIndicatorSource = sourceName;
            SettingsManager.Save(_settings);

            SyncStrategyIndicatorToWebView();
        }

        private List<Candle> GenerateMockOptionCandles(StrategyLeg leg, DateTime fromDate, DateTime toDate)
        {
            var candles = new List<Candle>();
            DateTime current = fromDate.Date.AddHours(9).AddMinutes(15);
            DateTime end = toDate.Date.AddHours(15).AddMinutes(30);

            double basePrice = leg.Strike * 0.01;
            if (leg.InstrumentType == "PE") basePrice *= 0.8;

            long epochStart = new DateTimeOffset(current).ToUnixTimeSeconds();
            Random rand = new Random((int)leg.Strike + leg.Side + (leg.InstrumentType == "CE" ? 1 : 0));

            while (current <= end)
            {
                if (current.DayOfWeek != DayOfWeek.Saturday && current.DayOfWeek != DayOfWeek.Sunday)
                {
                    if (current.TimeOfDay >= new TimeSpan(9, 15, 0) && current.TimeOfDay <= new TimeSpan(15, 30, 0))
                    {
                        double noise = (rand.NextDouble() - 0.5) * (basePrice * 0.05);
                        basePrice += noise;
                        if (basePrice < 0.5) basePrice = 0.5;

                        candles.Add(new Candle
                        {
                            Timestamp = new DateTimeOffset(current).ToUnixTimeSeconds(),
                            Date = current,
                            Open = basePrice - 0.1,
                            High = basePrice + 0.3,
                            Low = basePrice - 0.3,
                            Close = basePrice,
                            Volume = rand.Next(100, 5000),
                            OpenInterest = rand.Next(1000, 50000)
                        });
                    }
                }

                current = current.AddMinutes(15);
            }

            return candles;
        }

        private void SetupBoundaryTimer()
        {
            if (_boundaryTimer != null) _boundaryTimer.Stop();

            _boundaryTimer = new DispatcherTimer();
            _boundaryTimer.Tick += BoundaryTimer_Tick;

            ScheduleNextBoundary();
        }

        private void ScheduleNextBoundary()
        {
            int tfMins = 15;
            var item = CbResolution.SelectedItem as ComboBoxItem;
            if (item != null)
            {
                int.TryParse(item.Tag.ToString(), out tfMins);
            }
            if (tfMins <= 0) tfMins = 15;

            DateTime now = DateTime.Now;
            int minutesPastHour = now.Minute;
            int nextBoundaryMins = ((minutesPastHour / tfMins) + 1) * tfMins;

            DateTime nextBoundaryTime = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0).AddMinutes(nextBoundaryMins);
            double waitSecs = (nextBoundaryTime - now).TotalSeconds;

            if (waitSecs <= 0) waitSecs = tfMins * 60;

            _boundaryTimer.Interval = TimeSpan.FromSeconds(waitSecs);
            _boundaryTimer.Start();

            Console.WriteLine(string.Format("[INFO] Scheduled next boundary-aligned refresh in {0:N1} seconds at {1:HH:mm:ss}", waitSecs, nextBoundaryTime));
        }

        private void BoundaryTimer_Tick(object sender, EventArgs e)
        {
            _boundaryTimer.Stop();

            Console.WriteLine("[INFO] Timeframe boundary reached. Refreshing charts...");
            RefreshChartsAsync();
            if (_activeStrategyLegs != null && _activeStrategyLegs.Count > 0)
            {
                RefreshStrategyChartsAsync();
            }

            if (_underlyingWebViewReady && CbUndRefresh != null)
            {
                var undItem = CbUndRefresh.SelectedItem as ComboBoxItem;
                if (undItem != null && undItem.Tag != null && string.Equals(undItem.Tag.ToString(), "boundary", StringComparison.OrdinalIgnoreCase))
                {
                    RefreshUnderlyingChartAsync();
                }
            }

            ScheduleNextBoundary();
        }

        private string GenerateDescriptiveStrategyName(List<DraftPosition> legs, string indexName)
        {
            if (legs == null || legs.Count == 0) return "STRATEGY";

            // 1. Underlying name
            string underlying = string.IsNullOrEmpty(indexName) ? "NIFTY" : indexName.ToUpper();

            // 2. Expiry (use the first leg's expiry)
            string expiry = "EXP";
            var firstLeg = legs.FirstOrDefault();
            if (firstLeg != null && !string.IsNullOrEmpty(firstLeg.expiry))
            {
                expiry = firstLeg.expiry;
            }

            // 3. Sell Legs (Side == "SELL")
            var sellCe = legs.FirstOrDefault(l => string.Equals(l.Side, "SELL", StringComparison.OrdinalIgnoreCase) && string.Equals(l.instrument_type, "CE", StringComparison.OrdinalIgnoreCase));
            var sellPe = legs.FirstOrDefault(l => string.Equals(l.Side, "SELL", StringComparison.OrdinalIgnoreCase) && string.Equals(l.instrument_type, "PE", StringComparison.OrdinalIgnoreCase));

            string sellPart = "";
            if (sellCe != null && sellPe != null)
            {
                sellPart = string.Format("{0}CE_{1}PE", sellCe.strike, sellPe.strike);
            }
            else if (sellCe != null)
            {
                sellPart = string.Format("{0}CE", sellCe.strike);
            }
            else if (sellPe != null)
            {
                sellPart = string.Format("{0}PE", sellPe.strike);
            }
            else
            {
                // Fallback to buy legs if no sell legs
                var buyCeBase = legs.FirstOrDefault(l => string.Equals(l.Side, "BUY", StringComparison.OrdinalIgnoreCase) && string.Equals(l.instrument_type, "CE", StringComparison.OrdinalIgnoreCase));
                var buyPeBase = legs.FirstOrDefault(l => string.Equals(l.Side, "BUY", StringComparison.OrdinalIgnoreCase) && string.Equals(l.instrument_type, "PE", StringComparison.OrdinalIgnoreCase));
                if (buyCeBase != null && buyPeBase != null)
                {
                    sellPart = string.Format("{0}CE_{1}PE", buyCeBase.strike, buyPeBase.strike);
                }
                else if (buyCeBase != null)
                {
                    sellPart = string.Format("{0}CE", buyCeBase.strike);
                }
                else if (buyPeBase != null)
                {
                    sellPart = string.Format("{0}PE", buyPeBase.strike);
                }
                else
                {
                    sellPart = "STRAT";
                }
            }

            // 4. Hedge distance (Side == "BUY")
            var buyCe = legs.FirstOrDefault(l => string.Equals(l.Side, "BUY", StringComparison.OrdinalIgnoreCase) && string.Equals(l.instrument_type, "CE", StringComparison.OrdinalIgnoreCase));
            var buyPe = legs.FirstOrDefault(l => string.Equals(l.Side, "BUY", StringComparison.OrdinalIgnoreCase) && string.Equals(l.instrument_type, "PE", StringComparison.OrdinalIgnoreCase));

            double hedgeDistance = 0;
            if (sellCe != null && buyCe != null)
            {
                hedgeDistance = Math.Abs(buyCe.strike - sellCe.strike);
            }
            else if (sellPe != null && buyPe != null)
            {
                hedgeDistance = Math.Abs(sellPe.strike - buyPe.strike);
            }

            string hedgePart = "";
            if (hedgeDistance > 0)
            {
                hedgePart = string.Format("_H_{0}", hedgeDistance);
            }

            return string.Format("{0}_{1}_{2}{3}", underlying, expiry, sellPart, hedgePart);
        }

        private string GenerateDescriptiveStrategyNameFromLegs(List<StrategyLeg> legs, string indexName)
        {
            if (legs == null || legs.Count == 0) return "STRATEGY";

            // 1. Underlying name
            string underlying = string.IsNullOrEmpty(indexName) ? "NIFTY" : indexName.ToUpper();

            // 2. Expiry (use the first leg's expiry)
            string expiry = "EXP";
            var firstLeg = legs.FirstOrDefault();
            if (firstLeg != null && !string.IsNullOrEmpty(firstLeg.Expiry))
            {
                expiry = firstLeg.Expiry;
            }

            // 3. Sell/Short Legs (Side == -1)
            var sellCe = legs.FirstOrDefault(l => l.Side == -1 && string.Equals(l.InstrumentType, "CE", StringComparison.OrdinalIgnoreCase));
            var sellPe = legs.FirstOrDefault(l => l.Side == -1 && string.Equals(l.InstrumentType, "PE", StringComparison.OrdinalIgnoreCase));

            string sellPart = "";
            if (sellCe != null && sellPe != null)
            {
                sellPart = string.Format("{0}CE_{1}PE", sellCe.Strike, sellPe.Strike);
            }
            else if (sellCe != null)
            {
                sellPart = string.Format("{0}CE", sellCe.Strike);
            }
            else if (sellPe != null)
            {
                sellPart = string.Format("{0}PE", sellPe.Strike);
            }
            else
            {
                // Fallback to buy/long legs if no sell legs
                var buyCeBase = legs.FirstOrDefault(l => l.Side == 1 && string.Equals(l.InstrumentType, "CE", StringComparison.OrdinalIgnoreCase));
                var buyPeBase = legs.FirstOrDefault(l => l.Side == 1 && string.Equals(l.InstrumentType, "PE", StringComparison.OrdinalIgnoreCase));
                if (buyCeBase != null && buyPeBase != null)
                {
                    sellPart = string.Format("{0}CE_{1}PE", buyCeBase.Strike, buyPeBase.Strike);
                }
                else if (buyCeBase != null)
                {
                    sellPart = string.Format("{0}CE", buyCeBase.Strike);
                }
                else if (buyPeBase != null)
                {
                    sellPart = string.Format("{0}PE", buyPeBase.Strike);
                }
                else
                {
                    sellPart = "STRAT";
                }
            }

            // 4. Hedge distance (Side == 1)
            var buyCe = legs.FirstOrDefault(l => l.Side == 1 && string.Equals(l.InstrumentType, "CE", StringComparison.OrdinalIgnoreCase));
            var buyPe = legs.FirstOrDefault(l => l.Side == 1 && string.Equals(l.InstrumentType, "PE", StringComparison.OrdinalIgnoreCase));

            double hedgeDistance = 0;
            if (sellCe != null && buyCe != null)
            {
                hedgeDistance = Math.Abs(buyCe.Strike - sellCe.Strike);
            }
            else if (sellPe != null && buyPe != null)
            {
                hedgeDistance = Math.Abs(sellPe.Strike - buyPe.Strike);
            }

            string hedgePart = "";
            if (hedgeDistance > 0)
            {
                hedgePart = string.Format("_H_{0}", hedgeDistance);
            }

            return string.Format("{0}_{1}_{2}{3}", underlying, expiry, sellPart, hedgePart);
        }

        private void LoadOpenDraftTrades()
        {
            Action action = () =>
            {
                try
                {
                    _draftPositions.Clear();
                    _draftTradeGroups.Clear();

                    DateTime fromDate = DpDraftFrom.SelectedDate ?? DateTime.Today.AddDays(-30);
                    DateTime toDate = DpDraftTo.SelectedDate ?? DateTime.Today;

                    if (DpDraftFrom.SelectedDate == null) DpDraftFrom.SelectedDate = fromDate;
                    if (DpDraftTo.SelectedDate == null) DpDraftTo.SelectedDate = toDate;

                    var trades = DraftTrader.GetTrades(true);
                    var filteredTrades = new List<DraftPosition>();

                    foreach (var t in trades)
                    {
                        DateTime tradeDate = DateTime.MinValue;
                        if (!string.IsNullOrEmpty(t.Time))
                        {
                            if (!DateTime.TryParseExact(t.Time, "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out tradeDate))
                            {
                                DateTime.TryParse(t.Time, out tradeDate);
                            }
                        }

                        if (tradeDate != DateTime.MinValue)
                        {
                            if (tradeDate.Date >= fromDate.Date && tradeDate.Date <= toDate.Date)
                            {
                                filteredTrades.Add(t);
                            }
                        }
                        else
                        {
                            filteredTrades.Add(t);
                        }
                    }

                    var grouped = filteredTrades.GroupBy(t =>
                    {
                        if (string.IsNullOrEmpty(t.Group_ID))
                        {
                            return "MANUAL_" + t.Order_ID;
                        }
                        return t.Group_ID;
                    });

                    var sortedGroupedList = grouped
                        .Select(g => new { Key = g.Key, Legs = g.ToList() })
                        .Where(x => !x.Legs.All(l => l.Status == "CLOSED")) // Requirement 1: remove closed strategies
                        .OrderByDescending(x => // Requirement 2: sort by time in descending order
                        {
                            var first = x.Legs.FirstOrDefault();
                            if (first == null || string.IsNullOrEmpty(first.Time)) return DateTime.MinValue;
                            DateTime dt;
                            if (DateTime.TryParseExact(first.Time, "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out dt))
                                return dt;
                            if (DateTime.TryParse(first.Time, out dt))
                                return dt;
                            return DateTime.MinValue;
                        })
                        .ToList();

                    foreach (var grp in sortedGroupedList)
                    {
                        var legList = grp.Legs;
                        var firstLeg = legList.First();

                        // Requirement 3: Descriptive title format
                        string displayName = firstLeg.name;
                        if (string.IsNullOrEmpty(displayName) || 
                            string.Equals(displayName, "NIFTY", StringComparison.OrdinalIgnoreCase) || 
                            string.Equals(displayName, "BANKNIFTY", StringComparison.OrdinalIgnoreCase) || 
                            string.Equals(displayName, "FINNIFTY", StringComparison.OrdinalIgnoreCase) || 
                            string.Equals(displayName, "MIDCPNIFTY", StringComparison.OrdinalIgnoreCase) || 
                            string.Equals(displayName, "SENSEX", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(displayName, "HDFCBANK", StringComparison.OrdinalIgnoreCase))
                        {
                            displayName = GenerateDescriptiveStrategyName(legList, displayName);
                        }

                        int dteValue = 0;
                        if (!string.IsNullOrEmpty(firstLeg.expiry))
                        {
                            DateTime expDate;
                            if (DateTime.TryParse(firstLeg.expiry, out expDate))
                            {
                                dteValue = (expDate.Date - DateTime.Today).Days;
                            }
                        }

                        var groupVm = new DraftTradeGroup
                        {
                            Group_ID = grp.Key,
                            Name = displayName,
                            Trade_Tag = string.IsNullOrEmpty(firstLeg.Trade_Tag) ? "MANUAL_TRADE" : firstLeg.Trade_Tag,
                            Dte = dteValue,
                            StrategyEntryPrice = firstLeg.strategy_entry_price,
                            StrategyStopLoss = firstLeg.strategy_stop_loss,
                            SlType = string.IsNullOrEmpty(firstLeg.sl_type) ? "SL on Candle Close" : firstLeg.sl_type,
                            StrategyTimeframe = string.IsNullOrEmpty(firstLeg.strategy_timeframe) ? "5m" : firstLeg.strategy_timeframe,
                            SlExecutionType = string.IsNullOrEmpty(firstLeg.sl_execution_type) ? "Manual SL Execute" : firstLeg.sl_execution_type,
                            GroupMargin = firstLeg.margin_used,
                            GroupMaxProfit = firstLeg.max_profit,
                            GroupMaxLoss = firstLeg.max_loss,
                            StrategyNote = firstLeg.StrategyNote,
                            StrategyTags = firstLeg.StrategyTags
                        };

                        foreach (var leg in legList)
                        {
                            groupVm.Legs.Add(leg);
                            if (leg.Status == "OPEN")
                            {
                                _draftPositions.Add(leg);
                            }
                        }

                        groupVm.GroupPnL = Math.Round(legList.Sum(l => l.PnL), 2);
                        groupVm.RecalculatePercent();
                        UpdateGroupBreakevens(groupVm);

                        groupVm.PropertyChanged += DraftTradeGroup_PropertyChanged;
                        _draftTradeGroups.Add(groupVm);
                    }

                    Task.Run(async () =>
                    {
                        try
                        {
                            var openDraftSymbols = _draftPositions
                                .Select(t => t.fyers_trading_symbol)
                                .Where(s => !string.IsNullOrEmpty(s) && !s.EndsWith("_STRADDLE"))
                                .Distinct()
                                .ToArray();

                            if (openDraftSymbols.Length > 0)
                            {
                                // 1. Subscribe to WebSocket if connected
                                if (_webSocket != null && _webSocket.IsConnected)
                                {
                                    await _webSocket.SubscribeAsync(openDraftSymbols);
                                }

                                // 2. Query Quote API as fallback immediately for after market hours
                                if (_fyersClient != null)
                                {
                                    var quotes = await _fyersClient.GetQuotesAsync(openDraftSymbols);
                                    if (quotes != null && quotes.Count > 0)
                                    {
                                        Action updateAction = () =>
                                        {
                                            bool anyUpdated = false;
                                            QuoteData qData;
                                            foreach (var pos in _draftPositions)
                                            {
                                                if (pos.Status == "OPEN" && !string.IsNullOrEmpty(pos.fyers_trading_symbol) && quotes.TryGetValue(pos.fyers_trading_symbol, out qData))
                                                {
                                                    if (qData != null && qData.LastPrice > 0)
                                                    {
                                                        pos.Ltp = qData.LastPrice;
                                                        pos.PnL = CalculateLegPnL(pos);
                                                        anyUpdated = true;
                                                    }
                                                }
                                            }

                                            if (anyUpdated)
                                            {
                                                RecalculateStrategyLtps();
                                            }
                                        };

                                        if (Dispatcher.CheckAccess())
                                        {
                                            updateAction();
                                        }
                                        else
                                        {
                                            Dispatcher.Invoke(updateAction);
                                        }
                                    }
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine("[ERROR] Failed websocket subscription or quote fallback: " + ex.Message);
                        }
                    });

                    RecalculateStrategyLtps();
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[ERROR] LoadOpenDraftTrades failed: " + ex.Message);
                }
            };

            if (Dispatcher.CheckAccess())
            {
                action();
            }
            else
            {
                Dispatcher.Invoke(action);
            }
        }

        private void LoadClosedTradesAnalytics()
        {
            if (CbAnalyticsUnderlying == null) return;

            Action action = () =>
            {
                try
                {
                    _closedTrades.Clear();

                    DateTime fromDate = DpAnalyticsFrom.SelectedDate ?? DateTime.Today.AddDays(-30);
                    DateTime toDate = DpAnalyticsTo.SelectedDate ?? DateTime.Today;

                    if (DpAnalyticsFrom.SelectedDate == null) DpAnalyticsFrom.SelectedDate = fromDate;
                    if (DpAnalyticsTo.SelectedDate == null) DpAnalyticsTo.SelectedDate = toDate;

                    var trades = DraftTrader.GetTrades(true);
                    
                    // Group trades by Group_ID (with manual fallback)
                    var groupedLegs = trades.GroupBy(t => 
                    {
                        if (string.IsNullOrEmpty(t.Group_ID))
                            return "MANUAL_" + t.Order_ID;
                        return t.Group_ID;
                    });

                    var closedGroupsList = new System.Collections.Generic.List<ClosedTradeGroup>();
                    string[] formats = new string[] { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "dd-MM-yyyy HH:mm:ss", "dd-MM-yyyy HH:mm" };

                    foreach (var grp in groupedLegs)
                    {
                        var legs = grp.ToList();
                        
                        // Check if ALL legs in the group are CLOSED
                        if (!legs.All(l => l.Status == "CLOSED")) continue;

                        // Find latest exit time and earliest entry time
                        DateTime minEntry = DateTime.MaxValue;
                        DateTime maxExit = DateTime.MinValue;
                        double totalPnL = 0;
                        double totalMargin = legs.Count > 0 ? legs[0].margin_used : 0;

                        foreach (var leg in legs)
                        {
                            int lotSize = leg.lot_size > 0 ? leg.lot_size : 1;
                            double diff = string.Equals(leg.Side, "BUY", StringComparison.OrdinalIgnoreCase)
                                ? (leg.ExitPrice - leg.EntryPrice)
                                : (leg.EntryPrice - leg.ExitPrice);
                            leg.PnL = Math.Round(diff * leg.Quantity * lotSize, 2);
                            totalPnL += leg.PnL;

                            DateTime entryTime = DateTime.MinValue;
                            DateTime exitTime = DateTime.MinValue;
                            if (!string.IsNullOrEmpty(leg.Time))
                            {
                                if (!DateTime.TryParseExact(leg.Time, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out entryTime))
                                    DateTime.TryParse(leg.Time, out entryTime);
                            }
                            if (!string.IsNullOrEmpty(leg.ExitTime))
                            {
                                if (!DateTime.TryParseExact(leg.ExitTime, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out exitTime))
                                    DateTime.TryParse(leg.ExitTime, out exitTime);
                            }

                            if (entryTime != DateTime.MinValue && entryTime < minEntry)
                                minEntry = entryTime;
                            
                            if (exitTime != DateTime.MinValue && exitTime > maxExit)
                                maxExit = exitTime;
                        }

                        // Exit time check for filtering
                        if (maxExit != DateTime.MinValue)
                        {
                            if (maxExit.Date >= fromDate.Date && maxExit.Date <= toDate.Date)
                            {
                                // Create ClosedTradeGroup view model
                                var firstLeg = legs.First();
                                string displayName = firstLeg.name;
                                if (string.IsNullOrEmpty(displayName) || 
                                    string.Equals(displayName, "NIFTY", StringComparison.OrdinalIgnoreCase) || 
                                    string.Equals(displayName, "BANKNIFTY", StringComparison.OrdinalIgnoreCase) || 
                                    string.Equals(displayName, "FINNIFTY", StringComparison.OrdinalIgnoreCase) || 
                                    string.Equals(displayName, "MIDCPNIFTY", StringComparison.OrdinalIgnoreCase) || 
                                    string.Equals(displayName, "SENSEX", StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(displayName, "HDFCBANK", StringComparison.OrdinalIgnoreCase))
                                {
                                    displayName = GenerateDescriptiveStrategyName(legs, displayName);
                                }

                                string durationText = "—";
                                double durationSecs = 0;
                                if (minEntry != DateTime.MaxValue && maxExit != DateTime.MinValue)
                                {
                                    TimeSpan ts = maxExit - minEntry;
                                    if (ts.TotalSeconds >= 0)
                                    {
                                        durationSecs = ts.TotalSeconds;
                                        System.Collections.Generic.List<string> parts = new System.Collections.Generic.List<string>();
                                        if (ts.Days > 0) parts.Add(ts.Days + "d");
                                        if (ts.Hours > 0) parts.Add(ts.Hours + "h");
                                        if (ts.Minutes > 0) parts.Add(ts.Minutes + "m");
                                        if (parts.Count == 0 || (ts.Days == 0 && ts.Hours == 0 && ts.Minutes < 5))
                                            parts.Add(ts.Seconds + "s");
                                        durationText = string.Join(" ", parts);
                                    }
                                }

                                var closedGroup = new ClosedTradeGroup
                                {
                                    Group_ID = grp.Key,
                                    Name = displayName,
                                    Trade_Tag = string.IsNullOrEmpty(firstLeg.Trade_Tag) ? "MANUAL_TRADE" : firstLeg.Trade_Tag,
                                    ExitTime = maxExit.ToString("yyyy-MM-dd HH:mm:ss"),
                                    GroupPnL = Math.Round(totalPnL, 2),
                                    GroupMargin = totalMargin,
                                    DurationText = durationText,
                                    DurationSeconds = durationSecs
                                };

                                foreach (var leg in legs)
                                {
                                    closedGroup.Legs.Add(leg);
                                }

                                closedGroupsList.Add(closedGroup);
                            }
                        }
                    }

                    // Collect unique underlyings present in closed trades
                    var underlyings = new System.Collections.Generic.List<string>();
                    foreach (var g in closedGroupsList)
                    {
                        var firstLeg = g.Legs.FirstOrDefault();
                        if (firstLeg != null)
                        {
                            string rawName = firstLeg.name;
                            string u = "";
                            if (!string.IsNullOrEmpty(rawName))
                            {
                                u = rawName.Contains("_") ? rawName.Split('_')[0] : rawName;
                            }
                            else if (!string.IsNullOrEmpty(firstLeg.Symbol))
                            {
                                u = firstLeg.Symbol.Split(' ')[0];
                            }

                            if (!string.IsNullOrEmpty(u))
                            {
                                u = u.ToUpper();
                                if (!underlyings.Contains(u))
                                {
                                    underlyings.Add(u);
                                }
                            }
                        }
                    }
                    underlyings.Sort();

                    string selectedUnderlying = "ALL";
                    if (CbAnalyticsUnderlying.SelectedItem != null)
                    {
                        selectedUnderlying = CbAnalyticsUnderlying.SelectedItem.ToString().ToUpper();
                    }

                    _isUpdatingUnderlyingCombo = true;
                    CbAnalyticsUnderlying.Items.Clear();
                    CbAnalyticsUnderlying.Items.Add("ALL");
                    foreach (var und in underlyings)
                    {
                        CbAnalyticsUnderlying.Items.Add(und);
                    }

                    if (CbAnalyticsUnderlying.Items.Contains(selectedUnderlying))
                    {
                        CbAnalyticsUnderlying.SelectedItem = selectedUnderlying;
                    }
                    else
                    {
                        CbAnalyticsUnderlying.SelectedItem = "ALL";
                        selectedUnderlying = "ALL";
                    }
                    _isUpdatingUnderlyingCombo = false;

                    // Filter list by selected underlying
                    var finalFilteredList = closedGroupsList;
                    if (selectedUnderlying != "ALL")
                    {
                        finalFilteredList = closedGroupsList.Where(g => 
                        {
                            var firstLeg = g.Legs.FirstOrDefault();
                            if (firstLeg == null) return false;

                            string u = "";
                            string rawName = firstLeg.name;
                            if (!string.IsNullOrEmpty(rawName))
                            {
                                u = rawName.Contains("_") ? rawName.Split('_')[0] : rawName;
                            }
                            else if (!string.IsNullOrEmpty(firstLeg.Symbol))
                            {
                                u = firstLeg.Symbol.Split(' ')[0];
                            }

                            return string.Equals(u, selectedUnderlying, StringComparison.OrdinalIgnoreCase);
                        }).ToList();
                    }

                    // Sort closed groups by exit time descending for the history cards
                    var sortedForGrid = finalFilteredList
                        .OrderByDescending(g => {
                            DateTime dt;
                            if (DateTime.TryParseExact(g.ExitTime, "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out dt)) return dt;
                            return DateTime.MinValue;
                        })
                        .ToList();

                    foreach (var g in sortedForGrid)
                    {
                        _closedTrades.Add(g);
                    }

                    // Calculate metrics based on filtered groups
                    double netPnL = 0;
                    int totalGroups = finalFilteredList.Count;
                    int wins = 0;
                    int losses = 0;
                    double grossProfit = 0;
                    double grossLoss = 0;
                    double totalDurationSeconds = 0;
                    int durationCount = 0;

                    foreach (var g in finalFilteredList)
                    {
                        netPnL += g.GroupPnL;
                        if (g.GroupPnL > 0)
                        {
                            wins++;
                            grossProfit += g.GroupPnL;
                        }
                        else if (g.GroupPnL < 0)
                        {
                            losses++;
                            grossLoss += Math.Abs(g.GroupPnL);
                        }

                        if (g.DurationSeconds > 0)
                        {
                            totalDurationSeconds += g.DurationSeconds;
                            durationCount++;
                        }
                    }

                    double winRate = 0;
                    int activeWinsLosses = wins + losses;
                    if (activeWinsLosses > 0)
                    {
                        winRate = ((double)wins / activeWinsLosses) * 100;
                    }

                    double profitFactor = 0;
                    if (grossLoss > 0)
                    {
                        profitFactor = grossProfit / grossLoss;
                    }
                    else if (grossProfit > 0)
                    {
                        profitFactor = double.PositiveInfinity;
                    }

                    double avgDuration = 0;
                    if (durationCount > 0)
                    {
                        avgDuration = totalDurationSeconds / durationCount;
                    }

                    // Update UI Labels
                    TbAnalyticsNetPnL.Text = string.Format("₹ {0:N2}", netPnL);
                    if (netPnL > 0)
                        TbAnalyticsNetPnL.Foreground = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#00E676"));
                    else if (netPnL < 0)
                        TbAnalyticsNetPnL.Foreground = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#FF5252"));
                    else
                        TbAnalyticsNetPnL.Foreground = (SolidColorBrush)Application.Current.Resources["TextFg"];

                    TbAnalyticsWinRate.Text = string.Format("{0:N1}%", winRate);
                    TbAnalyticsWinLoss.Text = string.Format("{0}W / {1}L", wins, losses);
                    
                    if (double.IsPositiveInfinity(profitFactor))
                        TbAnalyticsProfitFactor.Text = "∞";
                    else
                        TbAnalyticsProfitFactor.Text = string.Format("{0:N2}", profitFactor);

                    TbAnalyticsAvgDuration.Text = avgDuration > 0 ? DraftPositionFormatDuration(avgDuration) : "—";

                    // Cache the filtered closed trade groups for the popup window
                    _filteredClosedGroups = finalFilteredList;
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[ERROR] LoadClosedTradesAnalytics failed: " + ex.Message);
                }
            };

            if (Dispatcher.CheckAccess())
            {
                action();
            }
            else
            {
                Dispatcher.Invoke(action);
            }
        }

        private void CbAnalyticsUnderlying_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_isUpdatingUnderlyingCombo) return;
            LoadClosedTradesAnalytics();
        }

        private static string DraftPositionFormatDuration(double totalSeconds)
        {
            if (totalSeconds <= 0) return "—";
            TimeSpan ts = TimeSpan.FromSeconds(totalSeconds);
            System.Collections.Generic.List<string> parts = new System.Collections.Generic.List<string>();
            if (ts.Days > 0) parts.Add(ts.Days + "d");
            if (ts.Hours > 0) parts.Add(ts.Hours + "h");
            if (ts.Minutes > 0) parts.Add(ts.Minutes + "m");
            if (parts.Count == 0) parts.Add(ts.Seconds + "s");
            return string.Join(" ", parts);
        }

        private void BtnShowEquityCurve_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            try
            {
                var win = new EquityCurveWindow();
                win.Owner = this;
                win.RenderEquityCurve(_filteredClosedGroups);
                win.ShowDialog();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show("Error displaying equity curve: " + ex.Message, "Error", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }
        }

        private static double GetLotsFromQuantity(int quantity, int lotSize)
        {
            if (quantity <= 0) return 1.0;
            if (lotSize > 0 && quantity >= lotSize && (quantity % lotSize == 0))
            {
                return (double)quantity / lotSize;
            }
            return (double)quantity;
        }

        private static double CalculateLegPnL(DraftPosition pos)
        {
            if (pos == null) return 0;
            int lotSize = pos.lot_size > 0 ? pos.lot_size : 1;
            double diff = string.Equals(pos.Side, "BUY", StringComparison.OrdinalIgnoreCase)
                ? (pos.Ltp - pos.EntryPrice)
                : (pos.EntryPrice - pos.Ltp);
            return Math.Round(diff * pos.Quantity * lotSize, 2);
        }

        private void RecalculateStrategyLtps()
        {
            Action action = () =>
            {
                try
                {
                    var autoExitGroupIds = new List<string>();

                    foreach (var group in _draftTradeGroups)
                    {
                        double finalLtp = 0;
                        var activeLegs = group.Legs.Where(l => l.Status == "OPEN").ToList();
                        if (activeLegs.Count > 0)
                        {
                            double totalStratLtp = 0;
                            foreach (var leg in activeLegs)
                            {
                                double lots = GetLotsFromQuantity(leg.Quantity, leg.lot_size);
                                double sign = leg.Side.Equals("BUY", StringComparison.OrdinalIgnoreCase) ? 1 : -1;
                                totalStratLtp += leg.Ltp * lots * sign;
                            }

                            if (double.IsNaN(totalStratLtp) || double.IsInfinity(totalStratLtp))
                            {
                                totalStratLtp = 0;
                            }

                            finalLtp = Math.Round(totalStratLtp, 2);
                            foreach (var leg in group.Legs)
                            {
                                leg.strategy_ltp = finalLtp;
                            }
                        }

                        // Stop Loss tracking logic
                        bool hasValidLtp = activeLegs.Count > 0 && activeLegs.All(l => l.Ltp > 0);
                        if (group.StrategyStopLoss == 0 || !hasValidLtp)
                        {
                            group.IsSlHit = false;
                        }
                        else
                        {

                            // Determine if we should evaluate SL now
                            bool shouldEvaluate = false;
                            double priceToCheck = finalLtp;

                            string slTypeStr = group.SlType ?? "SL on Candle Close";
                            if (slTypeStr.Equals("SL on Tick", StringComparison.OrdinalIgnoreCase))
                            {
                                shouldEvaluate = true;
                            }
                            else // "SL on Candle Close"
                            {
                                // Calculate candle boundary
                                int tfMins = GetTimeframeMinutes(group.StrategyTimeframe);
                                long intervalSeconds = tfMins * 60;
                                long tickTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 19800; // IST shifted
                                long currentCandleStart = tickTimestamp - (tickTimestamp % intervalSeconds);

                                string key = group.Group_ID;
                                long lastStart;
                                if (!_lastCandleStart.TryGetValue(key, out lastStart))
                                {
                                    // Initialize for this group
                                    _lastCandleStart[key] = currentCandleStart;
                                    _lastStrategyLtp[key] = finalLtp;
                                }
                                else if (currentCandleStart > lastStart)
                                {
                                    // A candle has closed!
                                    // We evaluate the SL using the close price of that closed candle (which is the last recorded LTP in that interval)
                                    shouldEvaluate = true;
                                    double closedLtp;
                                    if (_lastStrategyLtp.TryGetValue(key, out closedLtp))
                                    {
                                        priceToCheck = closedLtp;
                                    }
                                    _lastCandleStart[key] = currentCandleStart;
                                }

                                // Always update the last recorded LTP for the current interval
                                _lastStrategyLtp[key] = finalLtp;
                            }

                            if (shouldEvaluate)
                            {
                                bool isHit = (priceToCheck <= group.StrategyStopLoss);

                                if (isHit && !group.IsSlHit)
                                {
                                    group.IsSlHit = true;
                                    PlaySlAlertSound();
                                }
                                else if (!isHit && group.IsSlHit)
                                {
                                    group.IsSlHit = false;
                                }

                                if (isHit &&
                                    string.Equals(group.SlExecutionType, "Auto SL Execute", StringComparison.OrdinalIgnoreCase) &&
                                    !string.IsNullOrEmpty(group.Group_ID) &&
                                    !_autoExitingGroups.Contains(group.Group_ID))
                                {
                                    autoExitGroupIds.Add(group.Group_ID);
                                }
                            }
                        }

                        group.GroupPnL = Math.Round(group.Legs.Sum(l => l.PnL), 2);
                        group.RecalculatePercent();
                        if (string.IsNullOrEmpty(group.GroupBreakeven))
                        {
                            UpdateGroupBreakevens(group);
                        }
                    }

                    double totalMargin = 0;
                    double totalPnL = 0;

                    foreach (var group in _draftTradeGroups)
                    {
                        if (group.Legs.Any(l => l.Status == "OPEN"))
                        {
                            totalMargin += group.GroupMargin;
                        }
                        totalPnL += group.GroupPnL;
                    }

                    TotalMarginUsed = Math.Round(totalMargin, 2);
                    TotalPnL = Math.Round(totalPnL, 2);

                    if (autoExitGroupIds.Count > 0)
                    {
                        foreach (var gid in autoExitGroupIds)
                        {
                            if (_autoExitingGroups.Add(gid))
                            {
                                try
                                {
                                    Console.WriteLine(string.Format("[AUTO SL] Triggering automatic exit for group {0}", gid));
                                    ExecuteGroupExit(gid, "Auto SL", showEmptyMessage: false);
                                }
                                finally
                                {
                                    _autoExitingGroups.Remove(gid);
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[ERROR] RecalculateStrategyLtps failed: " + ex.Message);
                }
            };

            if (Dispatcher.CheckAccess())
            {
                action();
            }
            else
            {
                Dispatcher.Invoke(action);
            }
        }

        private void UpdateGroupBreakevens(DraftTradeGroup group)
        {
            if (group == null || group.Legs == null || group.Legs.Count == 0)
            {
                group.GroupBreakeven = "—";
                return;
            }

            try
            {
                var activeLegs = group.Legs.Where(l => l.Status == "OPEN").ToList();
                if (activeLegs.Count == 0)
                {
                    activeLegs = group.Legs.ToList();
                }

                var strategyLegs = new List<StrategyLeg>();
                double sumStrikes = 0;
                int countStrikes = 0;

                foreach (var leg in activeLegs)
                {
                    int lotSize = leg.lot_size > 0 ? leg.lot_size : GetLotSizeForSymbol(leg.fyers_trading_symbol);
                    if (lotSize <= 0) lotSize = 15;

                    int qtyLots = (int)GetLotsFromQuantity(leg.Quantity, lotSize);

                    int sideVal = string.Equals(leg.Side, "BUY", StringComparison.OrdinalIgnoreCase) ? 1 : -1;

                    strategyLegs.Add(new StrategyLeg
                    {
                        TradingSymbol = leg.fyers_trading_symbol,
                        Expiry = leg.expiry,
                        Strike = leg.strike,
                        InstrumentType = leg.instrument_type,
                        Quantity = qtyLots,
                        Side = sideVal,
                        EntryPrice = leg.EntryPrice
                    });

                    if (leg.strike > 0)
                    {
                        sumStrikes += leg.strike;
                        countStrikes++;
                    }
                }

                if (strategyLegs.Count == 0)
                {
                    group.GroupBreakeven = "—";
                    return;
                }

                double spotPrice = 0;
                string underlyingName = GetUnderlyingNameFromSymbol(strategyLegs[0].TradingSymbol);
                string selectedIndex = LbIndices.SelectedItem != null ? LbIndices.SelectedItem.ToString() : "";
                if (string.Equals(selectedIndex, underlyingName, StringComparison.OrdinalIgnoreCase) && _latestUnderlyingLtp > 0)
                {
                    spotPrice = _latestUnderlyingLtp;
                }
                else
                {
                    spotPrice = countStrikes > 0 ? (sumStrikes / countStrikes) : 23700;
                }

                int baseLotSize = activeLegs[0].lot_size > 0 ? activeLegs[0].lot_size : GetLotSizeForSymbol(activeLegs[0].fyers_trading_symbol);
                if (baseLotSize <= 0) baseLotSize = 15;

                var payoff = TradingData.CalculatePayoff(strategyLegs, spotPrice, null, baseLotSize);

                if (payoff.Breakevens == null || payoff.Breakevens.Count == 0)
                {
                    group.GroupBreakeven = "—";
                }
                else
                {
                    group.GroupBreakeven = string.Join(", ", payoff.Breakevens.Select(b => Math.Round(b, 1).ToString("F1")));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] UpdateGroupBreakevens failed: " + ex.Message);
                group.GroupBreakeven = "—";
            }
        }

        private void BtnStrategyChart_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var btn = sender as Button;
                if (btn == null) return;
                string gid = btn.Tag as string;
                if (string.IsNullOrEmpty(gid)) return;

                var group = _draftTradeGroups.FirstOrDefault(g => g.Group_ID == gid);
                if (group == null) return;

                var strategyLegs = new List<StrategyLeg>();
                foreach (var leg in group.Legs)
                {
                    int sideVal = leg.Side.Equals("BUY", StringComparison.OrdinalIgnoreCase) ? 1 : -1;
                    int qtyLots = (int)GetLotsFromQuantity(leg.Quantity, leg.lot_size);
                    strategyLegs.Add(new StrategyLeg
                    {
                        TradingSymbol = leg.fyers_trading_symbol,
                        Expiry = leg.expiry,
                        Strike = leg.strike,
                        InstrumentType = leg.instrument_type,
                        Quantity = qtyLots,
                        Side = sideVal,
                        EntryPrice = leg.EntryPrice
                    });
                }

                if (strategyLegs.Count == 0)
                {
                    MessageBox.Show("No legs found in this group to plot strategy chart.", "Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                _activeStrategyLegs = strategyLegs;
                var marginTask = LoadStrategyMarginDeferredAsync(_activeStrategyLegs);
                
                var firstLeg = group.Legs.FirstOrDefault();
                if (firstLeg != null && !string.IsNullOrEmpty(firstLeg.Time))
                {
                    DateTime entryDt;
                    if (DateTime.TryParseExact(firstLeg.Time, "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out entryDt) || DateTime.TryParse(firstLeg.Time, out entryDt))
                    {
                        _activeStrategyEntryTime = new DateTimeOffset(entryDt, TimeSpan.Zero).ToUnixTimeSeconds();
                        _activeStrategyEntryTimeStr = entryDt.ToString("HH:mm:ss");
                    }
                    else
                    {
                        _activeStrategyEntryTime = null;
                        _activeStrategyEntryTimeStr = null;
                    }
                }
                else
                {
                    _activeStrategyEntryTime = null;
                    _activeStrategyEntryTimeStr = null;
                }

                TabMainCharts.SelectedIndex = 1;
                RefreshStrategyChartsAsync();

                if (!string.IsNullOrEmpty(group.Name))
                {
                    for (int i = 0; i < LbIndices.Items.Count; i++)
                    {
                        if (LbIndices.Items[i].ToString().Equals(group.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            LbIndices.SelectedIndex = i;
                            break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to load strategy chart: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnDraftPayoff_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var btn = sender as Button;
                if (btn == null) return;
                string gid = btn.Tag as string;
                if (string.IsNullOrEmpty(gid)) return;

                var group = _draftTradeGroups.FirstOrDefault(g => g.Group_ID == gid);
                if (group == null) return;

                var strategyLegs = new List<StrategyLeg>();
                foreach (var leg in group.Legs)
                {
                    int sideVal = leg.Side.Equals("BUY", StringComparison.OrdinalIgnoreCase) ? 1 : -1;
                    int qtyLots = (int)GetLotsFromQuantity(leg.Quantity, leg.lot_size);
                    strategyLegs.Add(new StrategyLeg
                    {
                        TradingSymbol = leg.fyers_trading_symbol,
                        Expiry = leg.expiry,
                        Strike = leg.strike,
                        InstrumentType = leg.instrument_type,
                        Quantity = qtyLots,
                        Side = sideVal,
                        EntryPrice = leg.EntryPrice
                    });
                }

                if (strategyLegs.Count == 0)
                {
                    MessageBox.Show("No legs found in this group to calculate payoff.", "Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                ShowPayoffForStrategy(strategyLegs, group.Trade_Tag);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to open payoff graph: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnDeleteGroup_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var btn = sender as Button;
                if (btn == null) return;
                string gid = btn.Tag as string;
                if (string.IsNullOrEmpty(gid)) return;

                var result = MessageBox.Show(
                    string.Format("Are you sure you want to completely delete group {0} from History?", gid),
                    "Confirm Delete",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (result == MessageBoxResult.Yes)
                {
                    DraftTrader.DeleteGroup(gid);
                    LoadOpenDraftTrades();
                    _tradesLog.Add(string.Format("[{0:HH:mm:ss}] DELETED DRAFT GROUP - {1}", DateTime.Now, gid));
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to delete group: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnExitGroup_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var btn = sender as Button;
                if (btn == null) return;
                string gid = btn.Tag as string;
                if (string.IsNullOrEmpty(gid)) return;

                var result = MessageBox.Show(
                    string.Format("Are you sure you want to exit all open positions for group {0}?", gid),
                    "Confirm Exit",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (result == MessageBoxResult.Yes)
                {
                    ExecuteGroupExit(gid, "Manual", showEmptyMessage: true);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to exit group: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private bool ExecuteGroupExit(string gid, string exitType, bool showEmptyMessage)
        {
            var trades = DraftTrader.GetTrades(true);
            var openTrades = new List<DraftPosition>();
            foreach (var t in trades)
            {
                string tgid = t.Group_ID;
                if (string.IsNullOrEmpty(tgid))
                {
                    tgid = "MANUAL_" + t.Order_ID;
                }
                if (tgid == gid && t.Status == "OPEN")
                {
                    openTrades.Add(t);
                }
            }

            if (openTrades.Count == 0)
            {
                if (showEmptyMessage)
                {
                    MessageBox.Show("No open positions found in the selected group.", "Info", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                return false;
            }

            double stratCloseCalc = 0;
            foreach (var t in openTrades)
            {
                double ltp = 0;
                var existingPos = _draftPositions.FirstOrDefault(dp => string.Equals(dp.fyers_trading_symbol, t.fyers_trading_symbol, StringComparison.OrdinalIgnoreCase));
                if (existingPos != null && existingPos.Ltp > 0)
                {
                    ltp = existingPos.Ltp;
                }
                if (ltp <= 0)
                {
                    ltp = t.EntryPrice;
                }

                double lots = GetLotsFromQuantity(t.Quantity, t.lot_size);
                double legVal = ltp * lots;
                if (string.Equals(t.Side, "BUY", StringComparison.OrdinalIgnoreCase))
                {
                    stratCloseCalc += legVal;
                }
                else
                {
                    stratCloseCalc -= legVal;
                }
            }
            string stratCloseStr = Math.Round(stratCloseCalc, 2).ToString();

            var sortedOpenTrades = openTrades
                .OrderBy(t => string.Equals(t.Side, "SELL", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ToList();

            var detailsList = new List<Dictionary<string, string>>();
            foreach (var t in sortedOpenTrades)
            {
                double ltp = 0;
                var existingPos = _draftPositions.FirstOrDefault(dp => string.Equals(dp.fyers_trading_symbol, t.fyers_trading_symbol, StringComparison.OrdinalIgnoreCase));
                if (existingPos != null && existingPos.Ltp > 0)
                {
                    ltp = existingPos.Ltp;
                }
                if (ltp <= 0)
                {
                    ltp = t.EntryPrice;
                }

                string exitSide = string.Equals(t.Side, "BUY", StringComparison.OrdinalIgnoreCase) ? "SELL" : "BUY";

                var details = new Dictionary<string, string>();
                details["Side"] = exitSide;
                details["Qty"] = t.Quantity.ToString();
                details["Price"] = ltp.ToString();
                details["Trade_Tag"] = t.Trade_Tag;
                details["fyers_trading_symbol"] = t.fyers_trading_symbol;
                details["strategy_close_price"] = stratCloseStr;
                details["exit_type"] = exitType;
                details["Group_ID"] = t.Group_ID;
                details["Order_ID"] = t.Order_ID;

                detailsList.Add(details);
            }

            DraftTrader.LogTrades(detailsList);
            int count = detailsList.Count;

            TbStatusLeft.Text = string.Format("{0} exited {1} positions in Group {2}", exitType, count, gid);
            _tradesLog.Add(string.Format("[{0:HH:mm:ss}] {1} EXITED DRAFT GROUP - {2} | Close Price: {3}", DateTime.Now, exitType.ToUpperInvariant(), gid, stratCloseStr));

            LoadOpenDraftTrades();
            return true;
        }

        private void BtnDraftRefresh_Click(object sender, RoutedEventArgs e)
        {
            LoadOpenDraftTrades();
        }

        private void BtnAnalyticsRefresh_Click(object sender, RoutedEventArgs e)
        {
            LoadClosedTradesAnalytics();
        }

        private void MenuItemExitLeg_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var mi = sender as MenuItem;
                if (mi == null) return;
                var cm = mi.Parent as ContextMenu;
                if (cm == null) return;
                var dg = cm.PlacementTarget as DataGrid;
                if (dg == null) return;
                var selectedLeg = dg.SelectedItem as DraftPosition;
                if (selectedLeg == null) return;

                if (selectedLeg.Status != "OPEN")
                {
                    MessageBox.Show("This leg is already CLOSED.", "Info", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var result = MessageBox.Show(
                    string.Format("Are you sure you want to exit leg {0} {1} {2}?", selectedLeg.Side, selectedLeg.strike, selectedLeg.instrument_type),
                    "Confirm Leg Exit",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (result == MessageBoxResult.Yes)
                {
                    double ltp = selectedLeg.Ltp > 0 ? selectedLeg.Ltp : selectedLeg.EntryPrice;
                    string exitSide = string.Equals(selectedLeg.Side, "BUY", StringComparison.OrdinalIgnoreCase) ? "SELL" : "BUY";

                    var details = new Dictionary<string, string>();
                    details["Side"] = exitSide;
                    details["Qty"] = selectedLeg.Quantity.ToString();
                    details["Price"] = ltp.ToString();
                    details["Trade_Tag"] = selectedLeg.Trade_Tag;
                    details["fyers_trading_symbol"] = selectedLeg.fyers_trading_symbol;
                    details["strategy_close_price"] = ltp.ToString();
                    details["exit_type"] = "Manual";
                    details["Group_ID"] = selectedLeg.Group_ID;
                    details["Order_ID"] = selectedLeg.Order_ID;

                    DraftTrader.LogTrade(details);

                    TbStatusLeft.Text = string.Format("Exited leg {0} at {1}", selectedLeg.fyers_trading_symbol, ltp);
                    _tradesLog.Add(string.Format("[{0:HH:mm:ss}] EXITED DRAFT LEG - {1} | Close Price: {2}", DateTime.Now, selectedLeg.fyers_trading_symbol, ltp));

                    LoadOpenDraftTrades();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to exit leg: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void MenuItemDeleteLeg_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var mi = sender as MenuItem;
                if (mi == null) return;
                var cm = mi.Parent as ContextMenu;
                if (cm == null) return;
                var dg = cm.PlacementTarget as DataGrid;
                if (dg == null) return;
                var selectedLeg = dg.SelectedItem as DraftPosition;
                if (selectedLeg == null) return;

                var result = MessageBox.Show(
                    string.Format("Are you sure you want to completely delete leg {0} {1} {2} from History?", selectedLeg.Side, selectedLeg.strike, selectedLeg.instrument_type),
                    "Confirm Leg Delete",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (result == MessageBoxResult.Yes)
                {
                    var trades = DraftTrader.GetTrades(true);
                    var updated = trades.Where(t => t.Order_ID != selectedLeg.Order_ID).ToList();
                    DraftTrader.SaveTrades(updated);

                    TbStatusLeft.Text = string.Format("Deleted leg {0}", selectedLeg.fyers_trading_symbol);
                    _tradesLog.Add(string.Format("[{0:HH:mm:ss}] DELETED DRAFT LEG - {1}", DateTime.Now, selectedLeg.fyers_trading_symbol));

                    LoadOpenDraftTrades();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to delete leg: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void DgDraft_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            if (!e.Handled)
            {
                e.Handled = true;
                var eventArg = new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta);
                eventArg.RoutedEvent = UIElement.MouseWheelEvent;
                eventArg.Source = sender;
                var parent = ((FrameworkElement)sender).Parent as UIElement;
                while (parent != null && !(parent is ScrollViewer))
                {
                    parent = System.Windows.Media.VisualTreeHelper.GetParent(parent) as UIElement;
                }
                if (parent != null)
                {
                    parent.RaiseEvent(eventArg);
                }
            }
        }

        private void DgDraftTrades_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
        {
            try
            {
                var editedLeg = e.Row.Item as DraftPosition;
                if (editedLeg == null) return;

                var tb = e.EditingElement as TextBox;
                if (tb != null)
                {
                    string header = e.Column.Header != null ? e.Column.Header.ToString() : "";
                    if (header == "Entry")
                    {
                        double newPrice;
                        if (double.TryParse(tb.Text, out newPrice))
                        {
                            // Update model value immediately (in case binding hasn't synced yet)
                            editedLeg.EntryPrice = newPrice;

                            // Recalculate PnL of this leg immediately using its new EntryPrice and current LTP
                            editedLeg.PnL = Math.Round(editedLeg.Side.Equals("BUY", StringComparison.OrdinalIgnoreCase) ? (editedLeg.Ltp - editedLeg.EntryPrice) * editedLeg.Quantity : (editedLeg.EntryPrice - editedLeg.Ltp) * editedLeg.Quantity, 2);

                            // Find the group this leg belongs to and recalculate StrategyEntryPrice
                            var group = _draftTradeGroups.FirstOrDefault(g => g.Group_ID == editedLeg.Group_ID);
                            if (group != null)
                            {
                                double newStratEntry = 0;
                                foreach (var leg in group.Legs)
                                {
                                    double lots = GetLotsFromQuantity(leg.Quantity, leg.lot_size);
                                    double sign = leg.Side.Equals("BUY", StringComparison.OrdinalIgnoreCase) ? 1 : -1;
                                    newStratEntry += leg.EntryPrice * lots * sign;
                                }
                                group.StrategyEntryPrice = Math.Round(newStratEntry, 2);
                            }

                            // Load all trades from the CSV file
                            var allTrades = DraftTrader.GetTrades(true);

                            // Update all trades in the same group with new strategy_entry_price
                            double updatedStratEntry = group != null ? group.StrategyEntryPrice : 0;
                            foreach (var trade in allTrades)
                            {
                                if (trade.Order_ID == editedLeg.Order_ID)
                                {
                                    trade.EntryPrice = newPrice;
                                    trade.PnL = editedLeg.PnL;
                                }
                                if (!string.IsNullOrEmpty(editedLeg.Group_ID) && trade.Group_ID == editedLeg.Group_ID)
                                {
                                    trade.strategy_entry_price = updatedStratEntry;
                                }
                            }

                            // Save back to CSV synchronously
                            DraftTrader.SaveTrades(allTrades);

                            // Log to status
                            TbStatusLeft.Text = string.Format("Updated entry price of {0} to {1} and saved to CSV", editedLeg.fyers_trading_symbol, newPrice);
                            _tradesLog.Add(string.Format("[{0:HH:mm:ss}] UPDATED DRAFT ENTRY - {1} | New Entry: {2} | New Strat Entry: {3}", DateTime.Now, editedLeg.fyers_trading_symbol, newPrice, updatedStratEntry));

                            // Trigger recalculation of strategy combined prices and overall totals
                            RecalculateStrategyLtps();
                        }
                    }
                    else if (header == "Qty")
                    {
                        int newQty;
                        if (int.TryParse(tb.Text, out newQty) && newQty > 0)
                        {
                            int oldQty = editedLeg.Quantity;
                            if (oldQty <= 0) oldQty = editedLeg.lot_size <= 0 ? 1 : editedLeg.lot_size;
                            double scale = (double)newQty / oldQty;

                            // Find the group this leg belongs to
                            string targetGroupId = editedLeg.Group_ID;
                            if (string.IsNullOrEmpty(targetGroupId))
                            {
                                targetGroupId = "MANUAL_" + editedLeg.Order_ID;
                            }
                            var group = _draftTradeGroups.FirstOrDefault(g => g.Group_ID == targetGroupId);
                            
                            // 1. Update memory objects for all legs in the same group
                            if (group != null)
                            {
                                foreach (var leg in group.Legs)
                                {
                                    // Scale quantity and metrics for each leg
                                    leg.Quantity = (int)Math.Round(leg.Quantity * scale);
                                    leg.margin_used = Math.Round(leg.margin_used * scale, 2);
                                    leg.max_profit = Math.Round(leg.max_profit * scale, 2);
                                    leg.max_loss = Math.Round(leg.max_loss * scale, 2);
                                    leg.PnL = CalculateLegPnL(leg);
                                }

                                // Recalculate StrategyEntryPrice
                                double newStratEntry = 0;
                                foreach (var leg in group.Legs)
                                {
                                    double lots = GetLotsFromQuantity(leg.Quantity, leg.lot_size);
                                    double sign = leg.Side.Equals("BUY", StringComparison.OrdinalIgnoreCase) ? 1 : -1;
                                    newStratEntry += leg.EntryPrice * lots * sign;
                                }
                                group.StrategyEntryPrice = Math.Round(newStratEntry, 2);

                                // Update strategy-level group VM properties
                                var first = group.Legs.FirstOrDefault();
                                if (first != null)
                                {
                                    group.GroupMargin = first.margin_used;
                                    group.GroupMaxProfit = first.max_profit;
                                    group.GroupMaxLoss = first.max_loss;
                                }
                            }
                            else
                            {
                                // Fallback if group is not found
                                editedLeg.Quantity = newQty;
                                editedLeg.margin_used = Math.Round(editedLeg.margin_used * scale, 2);
                                editedLeg.max_profit = Math.Round(editedLeg.max_profit * scale, 2);
                                editedLeg.max_loss = Math.Round(editedLeg.max_loss * scale, 2);
                                editedLeg.PnL = CalculateLegPnL(editedLeg);
                            }

                            // 2. Load all trades from the CSV file and update them
                            var allTrades = DraftTrader.GetTrades(true);
                            double updatedStratEntry = group != null ? group.StrategyEntryPrice : 0;
                            foreach (var trade in allTrades)
                            {
                                bool isGroupMatch = false;
                                if (!string.IsNullOrEmpty(editedLeg.Group_ID))
                                {
                                    isGroupMatch = (trade.Group_ID == editedLeg.Group_ID);
                                }
                                else
                                {
                                    isGroupMatch = (trade.Order_ID == editedLeg.Order_ID);
                                }

                                if (isGroupMatch)
                                {
                                    // Find matching leg in memory group
                                    var memLeg = group != null ? group.Legs.FirstOrDefault(l => l.Order_ID == trade.Order_ID) : null;
                                    if (memLeg != null)
                                    {
                                        trade.Quantity = memLeg.Quantity;
                                        trade.margin_used = memLeg.margin_used;
                                        trade.max_profit = memLeg.max_profit;
                                        trade.max_loss = memLeg.max_loss;
                                        trade.PnL = memLeg.PnL;
                                    }
                                    else
                                    {
                                        // Fallback if not found in memory group
                                        trade.Quantity = (int)Math.Round(trade.Quantity * scale);
                                        trade.margin_used = Math.Round(trade.margin_used * scale, 2);
                                        trade.max_profit = Math.Round(trade.max_profit * scale, 2);
                                        trade.max_loss = Math.Round(trade.max_loss * scale, 2);
                                        trade.PnL = Math.Round(trade.Side.Equals("BUY", StringComparison.OrdinalIgnoreCase) ? (trade.Ltp - trade.EntryPrice) * trade.Quantity : (trade.EntryPrice - trade.Ltp) * trade.Quantity, 2);
                                    }
                                    trade.strategy_entry_price = updatedStratEntry;
                                }
                            }

                            // Save back to CSV synchronously
                            DraftTrader.SaveTrades(allTrades);

                            // Log to status
                            TbStatusLeft.Text = string.Format("Updated quantity of group {0} by scale {1:F2} and saved to CSV", targetGroupId, scale);
                            _tradesLog.Add(string.Format("[{0:HH:mm:ss}] UPDATED DRAFT QTY - Group: {1} | Scale: {2:F2} | New Strat Entry: {3}", DateTime.Now, targetGroupId, scale, updatedStratEntry));

                            // Trigger recalculation of strategy combined prices and overall totals
                            RecalculateStrategyLtps();
                        }
                    }
                    else if (header == "Status")
                    {
                        string newStatus = tb.Text.Trim();
                        // Update model value immediately
                        editedLeg.Status = newStatus;

                        // Load all trades from the CSV file
                        var allTrades = DraftTrader.GetTrades(true);

                        // Find matching trade and update its status
                        foreach (var trade in allTrades)
                        {
                            if (trade.Order_ID == editedLeg.Order_ID)
                            {
                                trade.Status = newStatus;
                            }
                        }

                        // Save back to CSV
                        DraftTrader.SaveTrades(allTrades);

                        // Log to status
                        TbStatusLeft.Text = string.Format("Updated status of {0} to {1} and saved to CSV", editedLeg.fyers_trading_symbol, newStatus);
                        _tradesLog.Add(string.Format("[{0:HH:mm:ss}] UPDATED DRAFT STATUS - {1} | New Status: {2}", DateTime.Now, editedLeg.fyers_trading_symbol, newStatus));

                        // Trigger recalculation in case layout or values changed
                        RecalculateStrategyLtps();
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to save draft changes: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void TxtStrategySL_LostFocus(object sender, RoutedEventArgs e)
        {
            try
            {
                var tb = sender as TextBox;
                if (tb == null) return;

                string groupId = tb.Tag as string;
                if (string.IsNullOrEmpty(groupId)) return;

                double newSl;
                if (!double.TryParse(tb.Text, out newSl)) return;

                // Update the group view model
                var group = _draftTradeGroups.FirstOrDefault(g => g.Group_ID == groupId);
                if (group != null)
                {
                    if (group.StrategyEntryPrice < 0 && newSl > 0)
                    {
                        newSl = -newSl;
                    }
                    group.StrategyStopLoss = newSl;
                }

                // Persist to CSV: update strategy_stop_loss for all legs in this group
                var allTrades = DraftTrader.GetTrades(true);
                bool anyChanged = false;
                foreach (var trade in allTrades)
                {
                    bool isMatch = false;
                    if (trade.Group_ID == groupId)
                    {
                        isMatch = true;
                    }
                    else if (groupId != null && groupId.StartsWith("MANUAL_") && trade.Order_ID == groupId.Substring(7))
                    {
                        isMatch = true;
                    }

                    if (isMatch)
                    {
                        trade.strategy_stop_loss = newSl;
                        anyChanged = true;
                    }
                }

                if (anyChanged)
                {
                    DraftTrader.SaveTrades(allTrades);
                    TbStatusLeft.Text = string.Format("Strategy SL updated to {0:N2} for group {1}", newSl, groupId);
                    _tradesLog.Add(string.Format("[{0:HH:mm:ss}] UPDATED STRATEGY SL - Group: {1} | New SL: {2:N2}", DateTime.Now, groupId, newSl));
                    RecalculateStrategyLtps();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] TxtStrategySL_LostFocus failed: " + ex.Message);
            }
        }

        private int GetTimeframeMinutes(string tf)
        {
            if (string.IsNullOrEmpty(tf)) return 5;
            tf = tf.ToLower();
            if (tf.EndsWith("m")) tf = tf.Substring(0, tf.Length - 1);
            if (tf.EndsWith("h"))
            {
                tf = tf.Substring(0, tf.Length - 1);
                int hours;
                if (int.TryParse(tf, out hours)) return hours * 60;
            }
            int mins;
            if (int.TryParse(tf, out mins)) return mins;
            return 5;
        }

        private void DraftTradeGroup_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            var group = sender as DraftTradeGroup;
            if (group == null) return;

            if (e.PropertyName == "StrategyStopLoss" || e.PropertyName == "SlType" || 
                e.PropertyName == "StrategyTimeframe" || e.PropertyName == "SlExecutionType")
            {
                try
                {
                    if (e.PropertyName == "StrategyStopLoss")
                    {
                        if (group.StrategyEntryPrice < 0 && group.StrategyStopLoss > 0)
                        {
                            group.StrategyStopLoss = -group.StrategyStopLoss;
                        }
                        group.IsSlHit = false;
                    }

                    var allTrades = DraftTrader.GetTrades(true);
                    bool anyChanged = false;
                    foreach (var trade in allTrades)
                    {
                        bool isMatch = false;
                        if (trade.Group_ID == group.Group_ID)
                        {
                            isMatch = true;
                        }
                        else if (group.Group_ID != null && group.Group_ID.StartsWith("MANUAL_") && trade.Order_ID == group.Group_ID.Substring(7))
                        {
                            isMatch = true;
                        }

                        if (isMatch)
                        {
                            trade.strategy_stop_loss = group.StrategyStopLoss;
                            trade.sl_type = group.SlType;
                            trade.strategy_timeframe = group.StrategyTimeframe;
                            trade.sl_execution_type = group.SlExecutionType;
                            anyChanged = true;
                        }
                    }

                    if (anyChanged)
                    {
                        DraftTrader.SaveTrades(allTrades);
                        RecalculateStrategyLtps();
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[ERROR] Failed to save draft group property change: " + ex.Message);
                }
            }
        }

        private void PlaySlAlertSound()
        {
            Task.Run(() =>
            {
                try
                {
                    System.Console.Beep(1000, 200);
                    System.Threading.Thread.Sleep(100);
                    System.Console.Beep(1000, 200);
                }
                catch { }
            });
        }

        private void BtnToggleNotesTags_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var btn = sender as Button;
                if (btn == null) return;

                string groupId = btn.Tag as string;
                if (string.IsNullOrEmpty(groupId)) return;

                var group = _draftTradeGroups.FirstOrDefault(g => g.Group_ID == groupId);
                if (group != null)
                {
                    group.IsNotesTagsVisible = !group.IsNotesTagsVisible;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] BtnToggleNotesTags_Click failed: " + ex.Message);
            }
        }

        private void TxtStrategyNote_LostFocus(object sender, RoutedEventArgs e)
        {
            try
            {
                var tb = sender as TextBox;
                if (tb == null) return;

                string groupId = tb.Tag as string;
                if (string.IsNullOrEmpty(groupId)) return;

                string newNote = tb.Text;

                // Update the group view model
                var group = _draftTradeGroups.FirstOrDefault(g => g.Group_ID == groupId);
                if (group != null)
                {
                    group.StrategyNote = newNote;
                }

                // Persist to CSV: update Note for all legs in this group
                var allTrades = DraftTrader.GetTrades(true);
                bool anyChanged = false;
                foreach (var trade in allTrades)
                {
                    bool isMatch = (trade.Group_ID == groupId) || (groupId != null && groupId.StartsWith("MANUAL_") && trade.Order_ID == groupId.Substring(7));
                    if (isMatch)
                    {
                        trade.StrategyNote = newNote;
                        anyChanged = true;
                    }
                }

                if (anyChanged)
                {
                    DraftTrader.SaveTrades(allTrades);
                    TbStatusLeft.Text = string.Format("Strategy Note updated for group {0}", groupId);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] TxtStrategyNote_LostFocus failed: " + ex.Message);
            }
        }

        private void BtnRemoveTag_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var btn = sender as Button;
                if (btn == null) return;

                TagItem tagItem = btn.Tag as TagItem;
                if (tagItem == null) return;

                string tagToRemove = tagItem.Name;
                if (string.IsNullOrEmpty(tagToRemove)) return;

                // Add confirmation dialog
                var confirmResult = MessageBox.Show(
                    string.Format("Are you sure you want to remove the tag '{0}'?", tagToRemove),
                    "Confirm Tag Removal",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (confirmResult != MessageBoxResult.Yes) return;

                // Traverse up to find the Border that contains the DraftTradeGroup DataContext
                DependencyObject parent = VisualTreeHelper.GetParent(btn);
                while (parent != null)
                {
                    Border border = parent as Border;
                    if (border != null && border.DataContext is DraftTradeGroup)
                    {
                        var group = border.DataContext as DraftTradeGroup;
                        RemoveTagFromGroup(group, tagToRemove);
                        break;
                    }
                    parent = VisualTreeHelper.GetParent(parent);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] BtnRemoveTag_Click failed: " + ex.Message);
            }
        }

        private void RemoveTagFromGroup(DraftTradeGroup group, string tag)
        {
            if (string.IsNullOrEmpty(group.StrategyTags)) return;
            var tagsList = group.StrategyTags.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                                           .Select(t => t.Trim())
                                           .Where(t => !string.IsNullOrEmpty(t))
                                           .ToList();

            if (tagsList.Contains(tag))
            {
                tagsList.Remove(tag);
                string newTags = string.Join(",", tagsList);
                group.StrategyTags = newTags;

                // Persist to CSV
                PersistGroupTags(group.Group_ID, newTags);
            }
        }

        private void CbAddTag_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            try
            {
                var cb = sender as ComboBox;
                if (cb == null || cb.SelectedItem == null) return;

                string tagToAdd = cb.SelectedItem as string;
                string groupId = cb.Tag as string;

                // Clear selection immediately
                cb.SelectedIndex = -1;

                if (string.IsNullOrEmpty(tagToAdd) || string.IsNullOrEmpty(groupId)) return;

                var group = _draftTradeGroups.FirstOrDefault(g => g.Group_ID == groupId);
                if (group != null)
                {
                    var tagsList = new System.Collections.Generic.List<string>();
                    if (!string.IsNullOrEmpty(group.StrategyTags))
                    {
                        tagsList = group.StrategyTags.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                                                   .Select(t => t.Trim())
                                                   .Where(t => !string.IsNullOrEmpty(t))
                                                   .ToList();
                    }

                    if (!tagsList.Contains(tagToAdd))
                    {
                        tagsList.Add(tagToAdd);
                        string newTags = string.Join(",", tagsList);
                        group.StrategyTags = newTags;

                        // Persist to CSV
                        PersistGroupTags(groupId, newTags);
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] CbAddTag_SelectionChanged failed: " + ex.Message);
            }
        }

        private void PersistGroupTags(string groupId, string newTags)
        {
            var allTrades = DraftTrader.GetTrades(true);
            bool anyChanged = false;
            foreach (var trade in allTrades)
            {
                bool isMatch = (trade.Group_ID == groupId) || (groupId != null && groupId.StartsWith("MANUAL_") && trade.Order_ID == groupId.Substring(7));
                if (isMatch)
                {
                    trade.StrategyTags = newTags;
                    anyChanged = true;
                }
            }

            if (anyChanged)
            {
                DraftTrader.SaveTrades(allTrades);
                TbStatusLeft.Text = string.Format("Strategy Tags updated for group {0}", groupId);
            }
        }

        private void CandleCountdownTimer_Tick(object sender, EventArgs e)
        {
            UpdateCandleCountdown();
            CheckAutoDownloaderMarketClose();
            CheckAutoKotakMasterDownload();
        }

        private void CheckAutoKotakMasterDownload()
        {
            try
            {
                if (_isBackgroundMasterDownloading) return;
                DateTime now = DateTime.Now;
                if (now.DayOfWeek == DayOfWeek.Saturday || now.DayOfWeek == DayOfWeek.Sunday) return;
                if (_lastKotakMasterDownloadDate.HasValue && _lastKotakMasterDownloadDate.Value.Date == now.Date) return;

                // Trigger background token master refresh after market hours (15:35:00)
                if (now.TimeOfDay >= new TimeSpan(15, 35, 0))
                {
                    _lastKotakMasterDownloadDate = now.Date;
                    _isBackgroundMasterDownloading = true;
                    Task.Run(async () =>
                    {
                        try
                        {
                            Console.WriteLine("[INFO] Post-market background Kotak token master download started...");
                            _fyersClient.LoadToken();
                            await _fyersClient.DownloadAndCombineInstrumentsAsync(msg =>
                            {
                                Console.WriteLine("[INFO] [Background Master] " + msg);
                            });
                            _fyersClient.PreloadInstrumentTokens();
                            Dispatcher.Invoke((Action)(() =>
                            {
                                if (TbStatusLeft != null)
                                    TbStatusLeft.Text = string.Format("[{0:HH:mm:ss}] Kotak token master updated in background.", DateTime.Now);
                            }));
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine("[ERROR] Background Kotak token master download failed: " + ex.Message);
                        }
                        finally
                        {
                            _isBackgroundMasterDownloading = false;
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] CheckAutoKotakMasterDownload failed: " + ex.Message);
            }
        }

        private void BtnDownloader_Click(object sender, RoutedEventArgs e)
        {
            LaunchAutoDownloaderApp();
        }

        private void CheckAutoDownloaderMarketClose()
        {
            try
            {
                if (_settings == null || !_settings.AutoDownloaderOnMarketClose) return;

                DateTime now = DateTime.Now;

                // Skip weekends
                if (now.DayOfWeek == DayOfWeek.Saturday || now.DayOfWeek == DayOfWeek.Sunday) return;

                // Only trigger once per day
                if (_lastAutoDownloadDate.HasValue && _lastAutoDownloadDate.Value.Date == now.Date)
                {
                    return;
                }

                // Default market close time 15:30:05
                TimeSpan closeTimeSpan = new TimeSpan(15, 30, 5);
                if (!string.IsNullOrEmpty(_settings.AutoDownloaderMarketCloseTime))
                {
                    TimeSpan parsedTs;
                    if (TimeSpan.TryParse(_settings.AutoDownloaderMarketCloseTime, out parsedTs))
                    {
                        closeTimeSpan = parsedTs;
                    }
                }

                DateTime marketCloseDateTime = now.Date.Add(closeTimeSpan);

                // Check if market close time has been reached for today
                if (now >= marketCloseDateTime)
                {
                    _lastAutoDownloadDate = now.Date;
                    LaunchAutoDownloaderApp();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] CheckAutoDownloaderMarketClose failed: " + ex.Message);
            }
        }

        private void LaunchAutoDownloaderApp()
        {
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string downloaderExePath = Path.Combine(baseDir, "FyersDownloaderApp.exe");

                if (!File.Exists(downloaderExePath))
                {
                    downloaderExePath = Path.Combine(baseDir, "bin", "Debug", "FyersDownloaderApp.exe");
                }

                if (!File.Exists(downloaderExePath))
                {
                    MessageBox.Show("FyersDownloaderApp.exe not found at: " + downloaderExePath, "Downloader Not Found", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                Console.WriteLine("[INFO] Market close detected. Automatically launching FyersDownloaderApp.exe --autostart...");
                
                var psi = new System.Diagnostics.ProcessStartInfo();
                psi.FileName = downloaderExePath;
                psi.Arguments = "--autostart";
                psi.WorkingDirectory = Path.GetDirectoryName(downloaderExePath);
                psi.UseShellExecute = true;

                System.Diagnostics.Process.Start(psi);

                if (TbStatusLeft != null)
                {
                    TbStatusLeft.Text = string.Format("[{0:HH:mm:ss}] Market closed - FyersDownloaderApp started automatically.", DateTime.Now);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] Failed to launch FyersDownloaderApp.exe: " + ex.Message);
            }
        }

        private void UpdateCandleCountdown()
        {
            try
            {
                long resolutionMinutes = 15; // default
                if (CbResolution != null)
                {
                    ComboBoxItem item = CbResolution.SelectedItem as ComboBoxItem;
                    if (item != null)
                    {
                        string resTag = item.Tag != null ? item.Tag.ToString() : null;
                        if (resTag != null)
                        {
                            long minutes;
                            if (long.TryParse(resTag, out minutes))
                            {
                                resolutionMinutes = minutes;
                            }
                        }
                    }
                }

                DateTime now = DateTime.Now;
                string dateTimeStr = now.ToString("dddd, dd-MMM-yyyy HH:mm:ss");
                string countdownStr = "Closed";

                DateTime marketOpen = DateTime.Today.AddHours(9).AddMinutes(15);
                DateTime marketClose = DateTime.Today.AddHours(15).AddMinutes(30);

                if (now >= marketOpen && now <= marketClose)
                {
                    double elapsedSeconds = (now - marketOpen).TotalSeconds;
                    double resolutionSeconds = resolutionMinutes * 60;
                    double remainingSeconds = resolutionSeconds - (elapsedSeconds % resolutionSeconds);

                    if (remainingSeconds < 0) remainingSeconds = 0;

                    TimeSpan timeToClose = TimeSpan.FromSeconds(remainingSeconds);
                    countdownStr = timeToClose.ToString(@"mm\:ss");
                }

                // Update the Window Title dynamically
                this.Title = string.Format("Kotak Neo Options & Straddle Dashboard (TradingView) - {0} | Candle Close: {1}", dateTimeStr, countdownStr);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] UpdateCandleCountdown failed: " + ex.Message);
            }
        }

        private static T FindVisualChild<T>(DependencyObject obj) where T : DependencyObject
        {
            if (obj == null) return null;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(obj); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(obj, i);
                if (child != null && child is T)
                    return (T)child;
                T childOfChild = FindVisualChild<T>(child);
                if (childOfChild != null)
                    return childOfChild;
            }
            return null;
        }

        private void CenterListBoxItem(ListBox listBox, object item)
        {
            if (listBox == null || item == null) return;

            listBox.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
            {
                listBox.ScrollIntoView(item);
                listBox.UpdateLayout();

                var scrollViewer = FindVisualChild<ScrollViewer>(listBox);
                if (scrollViewer != null)
                {
                    int index = listBox.Items.IndexOf(item);
                    if (index >= 0)
                    {
                        if (scrollViewer.CanContentScroll)
                        {
                            double offset = index - (scrollViewer.ViewportHeight / 2.0) + 0.5;
                            if (offset < 0) offset = 0;
                            scrollViewer.ScrollToVerticalOffset(offset);
                        }
                        else
                        {
                            var container = listBox.ItemContainerGenerator.ContainerFromItem(item) as UIElement;
                            if (container != null)
                            {
                                var transform = container.TransformToVisual(scrollViewer);
                                var position = transform.Transform(new Point(0, 0));
                                double containerTop = scrollViewer.VerticalOffset + position.Y;
                                double offset = containerTop - (scrollViewer.ViewportHeight / 2.0) + (container.RenderSize.Height / 2.0);
                                if (offset < 0) offset = 0;
                                scrollViewer.ScrollToVerticalOffset(offset);
                            }
                        }
                    }
                }
            }));
        }
        #region Underlying Chart & Custom AVWAP Handlers
        private void TabMainCharts_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.Source == TabMainCharts)
            {
                if (TabMainCharts.SelectedIndex != 2 && _underlyingWebViewReady && WebUnderlyingChart != null && WebUnderlyingChart.CoreWebView2 != null)
                {
                    try
                    {
                        WebUnderlyingChart.CoreWebView2.ExecuteScriptAsync("if (typeof saveCurrentChartState === 'function') saveCurrentChartState();");
                    }
                    catch { }
                }

                if (TabMainCharts.SelectedIndex == 2) // Index 2 is Underlying tab
                {
                    if (_currentUnderlyingCandles == null || _currentUnderlyingCandles.Count == 0 || !_underlyingWebViewReady)
                    {
                        RefreshUnderlyingChartAsync();
                    }
                }
                else if (TabMainCharts.SelectedIndex == 1) // Index 1 is Strategy tab
                {
                    if ((_strategyLegCandles == null || _strategyLegCandles.Count == 0) && _activeStrategyLegs != null && _activeStrategyLegs.Count > 0)
                    {
                        RefreshStrategyChartsAsync();
                    }
                }
                else if (TabMainCharts.SelectedIndex == 4) // Index 4 is Analytics tab
                {
                    LoadClosedTradesAnalytics();
                }
            }
        }

        private int GetHistoryDaysForTimeframe(string tf)
        {
            string norm = FyersClient.NormalizeFyersResolution(tf);
            if (norm == "D" || norm == "W" || norm == "M")
            {
                return 365;
            }
            return 95; // Fyers intraday API limit is 100 days per request
        }

        private void CbUndRefresh_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_undRefreshTimer == null) return;
            _undRefreshTimer.Stop();

            var item = CbUndRefresh.SelectedItem as ComboBoxItem;
            if (item != null)
            {
                int seconds;
                if (item.Tag != null && int.TryParse(item.Tag.ToString(), out seconds))
                {
                    _undRefreshTimer.Interval = TimeSpan.FromSeconds(seconds);
                    _undRefreshTimer.Start();
                }
            }
        }

        private void BtnUndRefresh_Click(object sender, RoutedEventArgs e)
        {
            RefreshUnderlyingChartAsync();
        }

        private void UndRefreshTimer_Tick(object sender, EventArgs e)
        {
            RefreshUnderlyingChartAsync();
        }

        private void LoadCustomAvwaps()
        {
            try
            {
                if (File.Exists(_customAvwapsFile))
                {
                    string json = File.ReadAllText(_customAvwapsFile);
                    _customAvwaps = Newtonsoft.Json.JsonConvert.DeserializeObject<Dictionary<string, List<CustomAvwapPoint>>>(json) 
                                    ?? new Dictionary<string, List<CustomAvwapPoint>>();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] LoadCustomAvwaps failed: " + ex.Message);
            }
        }

        private void SaveCustomAvwaps()
        {
            try
            {
                string json = Newtonsoft.Json.JsonConvert.SerializeObject(_customAvwaps, Newtonsoft.Json.Formatting.Indented);
                File.WriteAllText(_customAvwapsFile, json);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] SaveCustomAvwaps failed: " + ex.Message);
            }
        }

        private void WebUnderlyingChart_WebMessageReceived(object sender, Microsoft.Web.WebView2.Core.CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                string raw = null;
                try { raw = e.TryGetWebMessageAsString(); } catch { }
                if (string.IsNullOrEmpty(raw))
                {
                    raw = e.WebMessageAsJson;
                }
                if (string.IsNullOrEmpty(raw)) return;

                raw = raw.Trim();
                if (raw.StartsWith("\"") && raw.EndsWith("\""))
                {
                    try { raw = Newtonsoft.Json.JsonConvert.DeserializeObject<string>(raw); } catch { }
                }
                if (string.IsNullOrEmpty(raw)) return;

                var msg = Newtonsoft.Json.Linq.JObject.Parse(raw);
                string action = (string)msg["action"];
                if (string.IsNullOrEmpty(action)) return;

                if (action == "timeframe_changed" || action == "request_bars")
                {
                    string rawTf = (string)msg["resolution"] ?? (string)msg["interval"];
                    string sym = (string)msg["symbol"];
                    if (!string.IsNullOrEmpty(rawTf))
                    {
                        string norm = FyersClient.NormalizeFyersResolution(rawTf);
                        Console.WriteLine(string.Format("[INFO] Timeframe change received: action={0}, raw='{1}', norm='{2}', symbol='{3}'",
                            action, rawTf, norm, sym));

                        _currentUnderlyingTimeframe = norm;

                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            RefreshUnderlyingChartAsync(norm);
                        }));
                    }
                }
                else if (action == "save_setting")
                {
                    string key = (string)msg["key"];
                    string val = (string)msg["value"];
                    if (!string.IsNullOrEmpty(key))
                    {
                        ChartStorageDb.SaveChartSetting(key, val);
                    }
                }
                else if (action == "remove_setting")
                {
                    string key = (string)msg["key"];
                    if (!string.IsNullOrEmpty(key))
                    {
                        ChartStorageDb.RemoveChartSetting(key);
                    }
                }
                else if (action == "save_chart_state")
                {
                    string sym = (string)msg["symbol"];
                    string state = (string)msg["state"];
                    if (!string.IsNullOrEmpty(sym) && !string.IsNullOrEmpty(state))
                    {
                        ChartStorageDb.SaveChartState(sym, state);
                    }
                }
                else if (action == "chart_log" || action == "chart_status" || action == "log")
                {
                    Console.WriteLine("[TV Underlying] " + (string)msg["message"]);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] WebUnderlyingChart_WebMessageReceived failed: " + ex.Message);
            }
        }

        private async void RefreshUnderlyingChartAsync(string overrideTimeframe = null)
        {
            if (WebUnderlyingChart == null) return;
            await EnsureWebViewInitializedAsync("underlying");
            if (!_underlyingWebViewReady || WebUnderlyingChart.CoreWebView2 == null) return;
            if (LbIndices.SelectedItem == null)
            {
                TbUndStatus.Text = "No index selected.";
                return;
            }

            string indexName = LbIndices.SelectedItem.ToString();
            string underlyingSymbol = GetIndexFyersSymbol(indexName);

            string tf = !string.IsNullOrEmpty(overrideTimeframe) ? overrideTimeframe : _currentUnderlyingTimeframe;
            int pastDays = GetHistoryDaysForTimeframe(tf);

            TbUndStatus.Text = string.Format("Loading {0} ({1}, {2}d)...", indexName, tf, pastDays);

            try
            {
                DateTime toDate = DateTime.Today;
                DateTime fromDate = toDate.AddDays(-pastDays);

                List<Candle> existingForTf = null;
                _underlyingCandlesByTf.TryGetValue(tf, out existingForTf);

                var candles = await _fyersClient.GetHistoryAsync(underlyingSymbol, tf, fromDate, toDate);
                if (LbIndices.SelectedItem == null || !string.Equals(LbIndices.SelectedItem.ToString(), indexName, StringComparison.OrdinalIgnoreCase))
                {
                    return; // User switched underlying while history request was in flight
                }
                if (candles == null || candles.Count == 0)
                {
                    if (existingForTf != null && existingForTf.Count > 0)
                    {
                        candles = existingForTf;
                        Console.WriteLine(string.Format("[INFO] Retained {0} existing underlying candles for {1} ({2})", candles.Count, underlyingSymbol, tf));
                    }
                    else
                    {
                        TbUndStatus.Text = string.Format("No data returned for {0} ({1})", underlyingSymbol, tf);
                        Console.WriteLine(string.Format("[WARNING] No data returned from Kotak Neo for symbol '{0}' at resolution '{1}'", underlyingSymbol, tf));
                        await WebUnderlyingChart.CoreWebView2.ExecuteScriptAsync(
                            string.Format("if (window.onHistoryFailed) {{ window.onHistoryFailed('{0}', '{1}'); }}", indexName, tf));
                        return;
                    }
                }

                if (existingForTf != null && existingForTf.Count > 0 &&
                    candles != null && candles.Count > 0)
                {
                    long firstNewIst = candles[0].Timestamp;
                    var older = existingForTf.Where(c => c.Timestamp < firstNewIst).ToList();
                    if (older.Count > 0)
                    {
                        older.AddRange(candles);
                        candles = older.GroupBy(c => c.Timestamp).Select(g => g.First()).OrderBy(c => c.Timestamp).ToList();
                    }
                }
                _underlyingCandlesByTf[tf] = candles;
                _loadedUnderlyingSymbol = underlyingSymbol;
                if (string.Equals(tf, _currentUnderlyingTimeframe, StringComparison.OrdinalIgnoreCase) || _currentUnderlyingCandles == null)
                {
                    _currentUnderlyingCandles = candles;
                }

                // Send standard true UTC unix epoch seconds to TradingView Advanced Charting Library
                var candlesPayload = candles.Select(c => new
                {
                    time = c.Timestamp - 19800,
                    open = c.Open,
                    high = c.High,
                    low = c.Low,
                    close = c.Close,
                    volume = c.Volume
                }).ToList();

                List<long> expiryLines = null;
                if (string.Equals(indexName, "NIFTY", StringComparison.OrdinalIgnoreCase))
                {
                    expiryLines = GetNiftyExpiryTimestamps();
                }

                string savedChartState = ChartStorageDb.GetChartState(indexName);

                var payload = new
                {
                    symbol = indexName,
                    stock = indexName,
                    resolution = tf,
                    title = string.Format("{0} ({1})", indexName, tf),
                    candles = candlesPayload,
                    chartState = savedChartState,
                    expiryLines = expiryLines
                };

                string jsonStr = Newtonsoft.Json.JsonConvert.SerializeObject(payload);
                await WebUnderlyingChart.CoreWebView2.ExecuteScriptAsync(string.Format("updateUnderlyingChart({0});", jsonStr));

                TbUndStatus.Text = string.Format("{0} | {1} | {2:N0} bars ({3}d) | Updated: {4:HH:mm:ss}",
                    indexName, underlyingSymbol, candles.Count, pastDays, DateTime.Now);
            }
            catch (Exception ex)
            {
                TbUndStatus.Text = "Error: " + ex.Message;
                Console.WriteLine("[ERROR] RefreshUnderlyingChartAsync failed: " + ex.Message);
            }
        }

        private async void UpdateUnderlyingLiveTick(double newLtp, long cumulativeVolume = -1, string symbol = null)
        {
            if (WebUnderlyingChart == null) return;
            if (!_underlyingWebViewReady || WebUnderlyingChart.CoreWebView2 == null) return;
            if (LbIndices.SelectedItem == null) return;
            if (string.IsNullOrEmpty(_loadedUnderlyingSymbol)) return;

            string selectedName = LbIndices.SelectedItem.ToString();
            string expectedSym = GetIndexFyersSymbol(selectedName);
            if (!string.Equals(_loadedUnderlyingSymbol, expectedSym, StringComparison.OrdinalIgnoreCase)) return;
            if (!string.IsNullOrEmpty(symbol) && !string.Equals(symbol, _loadedUnderlyingSymbol, StringComparison.OrdinalIgnoreCase)) return;

            var targets = _underlyingCandlesByTf.Count > 0
                ? _underlyingCandlesByTf.ToList()
                : (_currentUnderlyingCandles != null && _currentUnderlyingCandles.Count > 0
                    ? new List<KeyValuePair<string, List<Candle>>> { new KeyValuePair<string, List<Candle>>(_currentUnderlyingTimeframe, _currentUnderlyingCandles) }
                    : new List<KeyValuePair<string, List<Candle>>>());

            if (targets.Count == 0) return;

            long tickTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(); // True UTC
            int volDelta = (cumulativeVolume > 0 && _lastUnderlyingCumulativeVolume > 0 && cumulativeVolume > _lastUnderlyingCumulativeVolume)
                ? (int)(cumulativeVolume - _lastUnderlyingCumulativeVolume)
                : 0;
            if (cumulativeVolume > 0)
            {
                _lastUnderlyingCumulativeVolume = cumulativeVolume;
            }

            foreach (var kv in targets)
            {
                string tf = kv.Key;
                var candleList = kv.Value;
                if (candleList == null || candleList.Count == 0) continue;

                long resolutionMinutes = 15;
                long.TryParse(tf.Replace("m", "").Replace("M", ""), out resolutionMinutes);
                if (tf.Contains("H") || tf.Contains("h")) resolutionMinutes = 60;
                if (tf.Equals("D", StringComparison.OrdinalIgnoreCase)) resolutionMinutes = 1440;
                if (resolutionMinutes <= 0) resolutionMinutes = 15;

                long intervalSeconds = resolutionMinutes * 60;
                long candleStart = tickTimestamp - (tickTimestamp % intervalSeconds);

                var lastCandle = candleList.Last();
                long lastCandleUtc = lastCandle.Timestamp - 19800;
                bool isNewCandle = candleStart > lastCandleUtc;

                if (isNewCandle)
                {
                    var newCandle = new Candle
                    {
                        Timestamp = candleStart + 19800,
                        Date = DateTime.Now,
                        Open = newLtp,
                        High = newLtp,
                        Low = newLtp,
                        Close = newLtp,
                        Volume = volDelta,
                        OpenInterest = 0
                    };
                    candleList.Add(newCandle);
                }
                else
                {
                    lastCandle.Close = newLtp;
                    if (newLtp > lastCandle.High) lastCandle.High = newLtp;
                    if (newLtp < lastCandle.Low) lastCandle.Low = newLtp;
                    if (volDelta > 0) lastCandle.Volume += volDelta;
                }

                var activeCandle = candleList.Last();
                var tickPayload = new
                {
                    symbol = selectedName,
                    resolution = tf,
                    time = candleStart, // True UTC seconds
                    candle = new
                    {
                        time = candleStart,
                        open = activeCandle.Open,
                        high = activeCandle.High,
                        low = activeCandle.Low,
                        close = activeCandle.Close,
                        volume = activeCandle.Volume
                    }
                };

                try
                {
                    string jsonStr = Newtonsoft.Json.JsonConvert.SerializeObject(tickPayload);
                    await WebUnderlyingChart.CoreWebView2.ExecuteScriptAsync(string.Format("updateUnderlyingLiveTick({0});", jsonStr));
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[ERROR] UpdateUnderlyingLiveTick failed: " + ex.Message);
                }
            }
        }
        #endregion

    }

    public class StrikeViewRow
    {
        public double Strike { get; set; }
        public string Label { get; set; }
        public Brush BackgroundBrush { get; set; }
        public Brush TextColor { get; set; }
        public double OiBarWidth { get; set; }
        public string ToolTipText { get; set; }
    }

    public class DraftPosition : INotifyPropertyChanged
    {
        private double _ltp;
        private double _pnl;
        private double _strategyLtp;
        private string _status;
        private double _exitPrice;
        private string _time;
        private string _exitTime;
        private string _expiry;
        private string _tradeTag;
        private double _strategyStopLoss;
        private string _slType;
        private string _strategyTimeframe;
        private string _slExecutionType;
        private string _exitType;
        private int _quantity;
        private string _strategyNote;
        private string _strategyTags;

        public string Order_ID { get; set; }
        public string Group_ID { get; set; }
        public string Time
        {
            get { return _time; }
            set { _time = DraftTrader.NormalizeDateTimeString(value); OnPropertyChanged("Time"); }
        }
        public string Symbol { get; set; }
        public string Side { get; set; }
        public int Quantity
        {
            get { return _quantity; }
            set { _quantity = value; OnPropertyChanged("Quantity"); }
        }
        public double EntryPrice { get; set; }

        public double ExitPrice
        {
            get { return _exitPrice; }
            set { _exitPrice = value; OnPropertyChanged("ExitPrice"); }
        }

        public string ExitTime
        {
            get { return _exitTime; }
            set { _exitTime = DraftTrader.NormalizeDateTimeString(value); OnPropertyChanged("ExitTime"); }
        }

        public double PnL
        {
            get { return _pnl; }
            set { _pnl = value; OnPropertyChanged("PnL"); OnPropertyChanged("IsPnLPositive"); }
        }

        public string Status
        {
            get { return _status; }
            set { _status = value; OnPropertyChanged("Status"); }
        }

        // Extra details
        public string fyers_trading_symbol { get; set; }
        public int lot_size { get; set; }
        public string expiry
        {
            get { return _expiry; }
            set { _expiry = DraftTrader.NormalizeDateString(value); OnPropertyChanged("expiry"); }
        }
        public double strike { get; set; }
        public string instrument_type { get; set; }
        public string exchange { get; set; }
        public string name { get; set; }
        public double Net_Debit { get; set; }

        public string StrategyNote
        {
            get { return _strategyNote; }
            set { _strategyNote = value; OnPropertyChanged("StrategyNote"); }
        }

        public string StrategyTags
        {
            get { return _strategyTags; }
            set { _strategyTags = value; OnPropertyChanged("StrategyTags"); }
        }

        // Custom tags
        public string Trade_Tag
        {
            get { return _tradeTag; }
            set { _tradeTag = value; OnPropertyChanged("Trade_Tag"); }
        }
        public double max_profit { get; set; }
        public double max_loss { get; set; }
        public double margin_used { get; set; }

        // Strategy metrics
        public double strategy_entry_price { get; set; }
        public double strategy_close_price { get; set; }
        
        public double strategy_stop_loss
        {
            get { return _strategyStopLoss; }
            set { _strategyStopLoss = value; OnPropertyChanged("strategy_stop_loss"); }
        }

        public string sl_type
        {
            get { return _slType; }
            set { _slType = value; OnPropertyChanged("sl_type"); }
        }

        public string strategy_timeframe
        {
            get { return _strategyTimeframe; }
            set { _strategyTimeframe = value; OnPropertyChanged("strategy_timeframe"); }
        }

        public string sl_execution_type
        {
            get { return _slExecutionType; }
            set { _slExecutionType = value; OnPropertyChanged("sl_execution_type"); }
        }

        public string exit_type
        {
            get { return _exitType; }
            set { _exitType = value; OnPropertyChanged("exit_type"); }
        }

        public string broker_name { get; set; }
        public string broker_order_id_entry { get; set; }
        public string broker_order_id_exit { get; set; }

        // Real-time properties
        public double Ltp
        {
            get { return _ltp; }
            set { _ltp = value; OnPropertyChanged("Ltp"); }
        }

        // Live strategy LTP (computed dynamically from sum of active legs in group)
        public double strategy_ltp
        {
            get { return _strategyLtp; }
            set { _strategyLtp = value; OnPropertyChanged("strategy_ltp"); }
        }

        public bool IsPnLPositive
        {
            get { return PnL >= 0; }
        }

        public string EntryDteText
        {
            get
            {
                if (string.IsNullOrEmpty(expiry) || string.IsNullOrEmpty(Time))
                    return "—";
                
                DateTime expDt, entryDt;
                string[] formats = new string[] { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "dd-MM-yyyy HH:mm:ss", "dd-MM-yyyy HH:mm", "yyyy-MM-dd", "dd-MM-yyyy" };
                bool okExp = DateTime.TryParseExact(expiry, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out expDt);
                if (!okExp) okExp = DateTime.TryParse(expiry, out expDt);

                bool okEntry = DateTime.TryParseExact(Time, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out entryDt);
                if (!okEntry) okEntry = DateTime.TryParse(Time, out entryDt);

                if (okExp && okEntry)
                {
                    return (expDt.Date - entryDt.Date).Days.ToString();
                }
                return "—";
            }
        }

        public string ExitDteText
        {
            get
            {
                if (string.IsNullOrEmpty(expiry) || string.IsNullOrEmpty(ExitTime))
                    return "—";
                
                DateTime expDt, exitDt;
                string[] formats = new string[] { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "dd-MM-yyyy HH:mm:ss", "dd-MM-yyyy HH:mm", "yyyy-MM-dd", "dd-MM-yyyy" };
                bool okExp = DateTime.TryParseExact(expiry, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out expDt);
                if (!okExp) okExp = DateTime.TryParse(expiry, out expDt);

                bool okExit = DateTime.TryParseExact(ExitTime, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out exitDt);
                if (!okExit) okExit = DateTime.TryParse(ExitTime, out exitDt);

                if (okExp && okExit)
                {
                    return (expDt.Date - exitDt.Date).Days.ToString();
                }
                return "—";
            }
        }

        public string DurationText
        {
            get
            {
                if (string.IsNullOrEmpty(Time) || string.IsNullOrEmpty(ExitTime))
                    return "—";
                
                DateTime entryDt, exitDt;
                string[] formats = new string[] { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "dd-MM-yyyy HH:mm:ss", "dd-MM-yyyy HH:mm" };
                bool okEntry = DateTime.TryParseExact(Time, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out entryDt);
                if (!okEntry) okEntry = DateTime.TryParse(Time, out entryDt);

                bool okExit = DateTime.TryParseExact(ExitTime, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out exitDt);
                if (!okExit) okExit = DateTime.TryParse(ExitTime, out exitDt);

                if (okEntry && okExit)
                {
                    TimeSpan ts = exitDt - entryDt;
                    if (ts.TotalSeconds < 0) return "0s";
                    
                    System.Collections.Generic.List<string> parts = new System.Collections.Generic.List<string>();
                    if (ts.Days > 0) parts.Add(ts.Days + "d");
                    if (ts.Hours > 0) parts.Add(ts.Hours + "h");
                    if (ts.Minutes > 0) parts.Add(ts.Minutes + "m");
                    if (parts.Count == 0 || (ts.Days == 0 && ts.Hours == 0 && ts.Minutes < 5))
                    {
                        parts.Add(ts.Seconds + "s");
                    }
                    return string.Join(" ", parts);
                }
                return "—";
            }
        }

        public double DurationSeconds
        {
            get
            {
                if (string.IsNullOrEmpty(Time) || string.IsNullOrEmpty(ExitTime))
                    return 0;
                
                DateTime entryDt, exitDt;
                string[] formats = new string[] { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "dd-MM-yyyy HH:mm:ss", "dd-MM-yyyy HH:mm" };
                bool okEntry = DateTime.TryParseExact(Time, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out entryDt);
                if (!okEntry) okEntry = DateTime.TryParse(Time, out entryDt);

                bool okExit = DateTime.TryParseExact(ExitTime, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out exitDt);
                if (!okExit) okExit = DateTime.TryParse(ExitTime, out exitDt);

                if (okEntry && okExit)
                {
                    TimeSpan ts = exitDt - entryDt;
                    return ts.TotalSeconds > 0 ? ts.TotalSeconds : 0;
                }
                return 0;
            }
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
