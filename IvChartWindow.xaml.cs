using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Newtonsoft.Json;

namespace FyersDesktopApp
{
    public partial class IvChartWindow : Window
    {
        private string _indexName;
        private double _strike;
        private string _expiry;
        private string _resolution;
        private int _days;
        private FyersClient _fyersClient;
        private List<InstrumentToken> _allOptionTokens;
        private List<string> _availableExpiries;
        private string _underlyingSymbol;
        private bool _webViewReady = false;
        private List<IvPoint> _calculatedIvPoints = new List<IvPoint>();

        public class IvPoint
        {
            public long time { get; set; }
            public string date { get; set; }
            public double? ceIv { get; set; }
            public double? peIv { get; set; }
        }

        public IvChartWindow(string indexName, double strike, string expiry, string resolution, int days,
                              FyersClient fyersClient, List<InstrumentToken> allOptionTokens, List<string> availableExpiries, string underlyingSymbol)
        {
            InitializeComponent();

            _indexName = indexName;
            _strike = strike;
            _expiry = expiry;
            _resolution = resolution;
            _days = days;
            _fyersClient = fyersClient;
            _allOptionTokens = allOptionTokens;
            _availableExpiries = availableExpiries;
            _underlyingSymbol = underlyingSymbol;

            TbTitle.Text = string.Format("Implied Volatility (IV) Chart - {0}", _indexName);
            TbSubTitle.Text = string.Format("Strike: {0} | Expiry: {1} | Resolution: {2}", _strike, _expiry, _resolution);

            Loaded += IvChartWindow_Loaded;
        }

        private async void IvChartWindow_Loaded(object sender, RoutedEventArgs e)
        {
            LoadStrikeDropdown();
            LoadExpiryDropdown();
            await InitializeWebViewAsync();
        }

        private void LoadStrikeDropdown()
        {
            try
            {
                if (_allOptionTokens != null)
                {
                    var strikes = _allOptionTokens
                        .Where(t => string.Equals(t.Name, _indexName, StringComparison.OrdinalIgnoreCase) && t.Strike > 0)
                        .Select(t => t.Strike)
                        .Distinct()
                        .OrderBy(s => s)
                        .ToList();

                    if (strikes.Count > 0)
                    {
                        strike_combo.SelectionChanged -= Strike_combo_SelectionChanged;
                        strike_combo.ItemsSource = strikes;
                        
                        // Select current active strike
                        strike_combo.SelectedItem = _strike;
                        if (strike_combo.SelectedItem == null)
                        {
                            // Fallback to closest strike if not found exactly
                            double closest = strikes.OrderBy(s => Math.Abs(s - _strike)).First();
                            strike_combo.SelectedItem = closest;
                        }
                        strike_combo.SelectionChanged += Strike_combo_SelectionChanged;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] Failed to load strikes into dropdown: " + ex.Message);
            }
        }

        private async void Strike_combo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (strike_combo.SelectedItem == null) return;
            double newStrike = (double)strike_combo.SelectedItem;
            if (newStrike == _strike && _calculatedIvPoints.Count > 0) return;

            _strike = newStrike;
            TbSubTitle.Text = string.Format("Strike: {0} | Expiry: {1} | Resolution: {2}", _strike, _expiry, _resolution);

            if (_webViewReady)
            {
                await CalculateAndRenderIvAsync();
            }
        }

        private void LoadExpiryDropdown()
        {
            if (_availableExpiries != null && _availableExpiries.Count > 0)
            {
                expiry_combo.ItemsSource = _availableExpiries;
                
                // Select active expiry
                string matching = _availableExpiries.FirstOrDefault(exp => string.Equals(exp, _expiry, StringComparison.OrdinalIgnoreCase));
                if (matching != null)
                {
                    expiry_combo.SelectedItem = matching;
                }
                else
                {
                    expiry_combo.SelectedIndex = 0;
                }
            }
        }

        private async Task InitializeWebViewAsync()
        {
            try
            {
                string htmlPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "iv_chart.html");
                if (File.Exists(htmlPath))
                {
                    await WebIvChart.EnsureCoreWebView2Async(null);
                    WebIvChart.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
                    WebIvChart.CoreWebView2.Settings.IsStatusBarEnabled = false;
                    WebIvChart.CoreWebView2.Settings.AreDevToolsEnabled = true;
                    
                    WebIvChart.CoreWebView2.WebMessageReceived += WebIvChart_WebMessageReceived;
                    
                    WebIvChart.NavigationCompleted += (s, ev) =>
                    {
                        if (ev.IsSuccess)
                        {
                            _webViewReady = true;
                            // Set initial theme (dark)
                            WebIvChart.CoreWebView2.ExecuteScriptAsync("setIvTheme('dark');");
                            CalculateAndRenderIvAsync();
                        }
                    };

                    WebIvChart.Source = new Uri(htmlPath);
                }
                else
                {
                    MessageBox.Show("iv_chart.html file not found in application directory.", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("WebView2 initialization failed: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void WebIvChart_WebMessageReceived(object sender, Microsoft.Web.WebView2.Core.CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                string json = e.WebMessageAsJson;
                var message = Newtonsoft.Json.JsonConvert.DeserializeObject<dynamic>(json);
                if (message != null && message.action == "log")
                {
                    Console.WriteLine("[JS LOG - IV] " + message.message);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] WebIvChart_WebMessageReceived failed: " + ex.Message);
            }
        }

        private async void Expiry_combo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (expiry_combo.SelectedItem == null) return;
            string newExpiry = expiry_combo.SelectedItem.ToString();
            if (string.Equals(newExpiry, _expiry) && _calculatedIvPoints.Count > 0) return;

            _expiry = newExpiry;
            TbSubTitle.Text = string.Format("Strike: {0} | Expiry: {1} | Resolution: {2}", _strike, _expiry, _resolution);
            
            if (_webViewReady)
            {
                await CalculateAndRenderIvAsync();
            }
        }

        private async Task CalculateAndRenderIvAsync()
        {
            TbStatus.Text = "Loading history and calculating Implied Volatility...";
            Console.WriteLine(string.Format("[IV CALC] Starting calculation for Index: {0}, Strike: {1}, Expiry: {2}, Resolution: {3}, Days: {4}", _indexName, _strike, _expiry, _resolution, _days));
            _calculatedIvPoints.Clear();

            // Resolve option symbols for selected expiry date
            string ceSymbol = "";
            string peSymbol = "";

            try
            {
                // Retrieve all tokens for the new expiry
                var tokensForExpiry = await Task.Run(() => _fyersClient.LoadInstrumentTokens(_indexName, _expiry, null));
                if (tokensForExpiry != null)
                {
                    var ceToken = tokensForExpiry.FirstOrDefault(t => t.Strike == _strike && t.InstrumentType == "CE");
                    if (!string.IsNullOrEmpty(ceToken.TradingSymbol)) ceSymbol = ceToken.TradingSymbol;

                    var peToken = tokensForExpiry.FirstOrDefault(t => t.Strike == _strike && t.InstrumentType == "PE");
                    if (!string.IsNullOrEmpty(peToken.TradingSymbol)) peSymbol = peToken.TradingSymbol;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] Failed to load option tokens: " + ex.Message);
            }

            if (string.IsNullOrEmpty(ceSymbol) || string.IsNullOrEmpty(peSymbol))
            {
                string errMsg = string.Format("Failed: Could not resolve CE/PE option symbols for selected expiry/strike. CE={0}, PE={1}", ceSymbol, peSymbol);
                Console.WriteLine("[ERROR] " + errMsg);
                TbStatus.Text = errMsg;
                // Clear chart
                if (_webViewReady)
                {
                    var payload = new { title = string.Format("Strike {0} - Expiry {1} (No Symbols)", _strike, _expiry), points = new List<object>() };
                    await WebIvChart.CoreWebView2.ExecuteScriptAsync(string.Format("updateIvChart({0});", JsonConvert.SerializeObject(payload)));
                }
                return;
            }

            DateTime toDate = DateTime.Today;
            DateTime fromDate = DateTime.Today.AddDays(-_days);

            try
            {
                Console.WriteLine(string.Format("[IV CALC] Fetching history: Underlying={0}, CE={1}, PE={2}", _underlyingSymbol, ceSymbol, peSymbol));
                // Fetch option candles and underlying in parallel
                var underlyingTask = _fyersClient.GetHistoryAsync(_underlyingSymbol, _resolution, fromDate, toDate);
                var ceTask = _fyersClient.GetHistoryAsync(ceSymbol, _resolution, fromDate, toDate);
                var peTask = _fyersClient.GetHistoryAsync(peSymbol, _resolution, fromDate, toDate);

                await Task.WhenAll(underlyingTask, ceTask, peTask);

                var underlyingCandles = underlyingTask.Result ?? new List<Candle>();
                var ceCandles = ceTask.Result ?? new List<Candle>();
                var peCandles = peTask.Result ?? new List<Candle>();

                Console.WriteLine(string.Format("[IV CALC] Loaded candles: Underlying={0}, CE={1}, PE={2}", underlyingCandles.Count, ceCandles.Count, peCandles.Count));

                if (underlyingCandles.Count == 0 || (ceCandles.Count == 0 && peCandles.Count == 0))
                {
                    string errMsg = "Failed: No historical data returned from broker API.";
                    Console.WriteLine("[ERROR] " + errMsg);
                    TbStatus.Text = errMsg;
                    return;
                }

                // Align list of candles by timestamp (GroupBy prevents duplicate key crashes)
                var ceMap = ceCandles.GroupBy(c => c.Timestamp).ToDictionary(g => g.Key, g => g.First().Close);
                var peMap = peCandles.GroupBy(c => c.Timestamp).ToDictionary(g => g.Key, g => g.First().Close);
                var undMap = underlyingCandles.GroupBy(c => c.Timestamp).ToDictionary(g => g.Key, g => g.First().Close);

                var allTimestamps = ceMap.Keys.Concat(peMap.Keys).Intersect(undMap.Keys).Distinct().OrderBy(t => t).ToList();
                Console.WriteLine(string.Format("[IV CALC] Aligned timestamps count: {0}", allTimestamps.Count));

                DateTime expDate;
                if (!DateTime.TryParse(_expiry, out expDate))
                {
                    DateTime.TryParseExact(_expiry, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out expDate);
                }
                // Expiry time is 15:30 IST (3:30 PM)
                DateTime expDateTime = expDate.Date.AddHours(15).AddMinutes(30);

                double r = 0.10; // 10% risk-free rate
                double K = _strike;

                int solvedCount = 0;
                foreach (var t in allTimestamps)
                {
                    double undClose;
                    if (!undMap.TryGetValue(t, out undClose)) continue;

                    // Convert Unix timestamp (shifted by +19800) back to UTC epoch, then safely to IST timezone
                    long originalUtcEpoch = t - 19800;
                    DateTime utcTime = DateTimeOffset.FromUnixTimeSeconds(originalUtcEpoch).UtcDateTime;
                    DateTime localDateTime = utcTime.AddHours(5).AddMinutes(30); // exact IST time

                    double T = (expDateTime - localDateTime).TotalSeconds / (365.0 * 24.0 * 3600.0);
                    if (T <= 0) continue; // Skip expired bars

                    double? ceIv = null;
                    double? peIv = null;

                    double ceClose;
                    if (ceMap.TryGetValue(t, out ceClose))
                    {
                        double? iv = GetImpliedVol("CE", ceClose, undClose, K, T, r);
                        // Filter out values below 0.5% (0.005) or above 499% (4.99) to prevent spikes to 0 or extreme fluctuations
                        if (iv.HasValue && iv.Value > 0.005 && iv.Value < 4.99) ceIv = iv.Value * 100.0;
                    }

                    double peClose;
                    if (peMap.TryGetValue(t, out peClose))
                    {
                        double? iv = GetImpliedVol("PE", peClose, undClose, K, T, r);
                        // Filter out values below 0.5% (0.005) or above 499% (4.99) to prevent spikes to 0 or extreme fluctuations
                        if (iv.HasValue && iv.Value > 0.005 && iv.Value < 4.99) peIv = iv.Value * 100.0;
                    }

                    if (ceIv.HasValue || peIv.HasValue)
                    {
                        solvedCount++;
                        _calculatedIvPoints.Add(new IvPoint
                        {
                            time = t,
                            date = localDateTime.ToString("yyyy-MM-dd HH:mm:ss"),
                            ceIv = ceIv,
                            peIv = peIv
                        });
                    }
                }

                Console.WriteLine(string.Format("[IV CALC] Solved IV points: {0} out of {1}", solvedCount, allTimestamps.Count));

                if (_calculatedIvPoints.Count == 0)
                {
                    string status = "Calculation completed. No valid IV values could be resolved (check option premium/strike values).";
                    Console.WriteLine("[WARNING] " + status);
                    TbStatus.Text = status;
                }
                else
                {
                    string status = string.Format("Calculation completed successfully. Rendered {0} data points.", _calculatedIvPoints.Count);
                    Console.WriteLine("[INFO] " + status);
                    TbStatus.Text = status;
                }

                // Push data to WebView
                if (_webViewReady)
                {
                    var payload = new
                    {
                        title = string.Format("{0} Strike {1} - Expiry {2} Implied Volatility", _indexName, _strike, _expiry),
                        points = _calculatedIvPoints
                    };
                    string json = JsonConvert.SerializeObject(payload);
                    await WebIvChart.CoreWebView2.ExecuteScriptAsync(string.Format("updateIvChart({0});", json));
                }
            }
            catch (Exception ex)
            {
                string errMsg = "Failed to calculate IV: " + ex.Message;
                Console.WriteLine("[ERROR] " + errMsg + "\n" + ex.StackTrace);
                TbStatus.Text = errMsg;
            }
        }

        // ── IV Numerical Math Solvers ──────────────────────────────────

        private static double NormCdf(double x)
        {
            double L, K, dCDF;
            double a1 = 0.31938153;
            double a2 = -0.356563782;
            double a3 = 1.781477937;
            double a4 = -1.821255978;
            double a5 = 1.330274429;
            L = Math.Abs(x);
            K = 1.0 / (1.0 + 0.2316419 * L);
            dCDF = 1.0 - 1.0 / Math.Sqrt(2 * Math.PI) * Math.Exp(-L * L / 2.0) * 
                   (a1 * K + a2 * K * K + a3 * Math.Pow(K, 3) + a4 * Math.Pow(K, 4) + a5 * Math.Pow(K, 5));
            if (x < 0) return 1.0 - dCDF;
            return dCDF;
        }

        private static double NormPdf(double x)
        {
            return Math.Exp(-0.5 * x * x) / Math.Sqrt(2.0 * Math.PI);
        }

        private static double BsPrice(double S, double K, double T, double r, double sigma, string type)
        {
            if (T <= 0) return string.Equals(type, "CE", StringComparison.OrdinalIgnoreCase) ? Math.Max(0, S - K) : Math.Max(0, K - S);
            double d1 = (Math.Log(S / K) + (r + 0.5 * sigma * sigma) * T) / (sigma * Math.Sqrt(T));
            double d2 = d1 - sigma * Math.Sqrt(T);
            if (string.Equals(type, "CE", StringComparison.OrdinalIgnoreCase))
            {
                return S * NormCdf(d1) - K * Math.Exp(-r * T) * NormCdf(d2);
            }
            else
            {
                return K * Math.Exp(-r * T) * NormCdf(-d2) - S * NormCdf(-d1);
            }
        }

        private static double BsVega(double S, double K, double T, double r, double sigma)
        {
            if (T <= 0) return 0;
            double d1 = (Math.Log(S / K) + (r + 0.5 * sigma * sigma) * T) / (sigma * Math.Sqrt(T));
            return S * Math.Sqrt(T) * NormPdf(d1);
        }

        private static double? GetImpliedVol(string type, double price, double S, double K, double T, double r = 0.10)
        {
            if (price < 0.01 || T < 0.0001) return null;

            // 1. Try Newton-Raphson
            double sigma = 0.5;
            bool nrConverged = false;
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    double p = BsPrice(S, K, T, r, sigma, type);
                    double diff = price - p;
                    if (Math.Abs(diff) < 1e-4)
                    {
                        if (sigma >= 0.0001 && sigma <= 5.0)
                        {
                            nrConverged = true;
                            break;
                        }
                    }
                    double v = BsVega(S, K, T, r, sigma);
                    if (v < 1e-5) break; // Vega too small, Newton-Raphson might fail
                    sigma = sigma + diff / v;
                }
                catch
                {
                    break;
                }
            }

            if (nrConverged && sigma >= 0.0001 && sigma <= 5.0) return sigma;

            // 2. Fallback to Bisection Method
            double low = 0.0001;
            double high = 5.0;

            // Check boundaries
            double priceLow = BsPrice(S, K, T, r, low, type);
            double priceHigh = BsPrice(S, K, T, r, high, type);
            if (price <= priceLow) return low;
            if (price >= priceHigh) return high;

            for (int i = 0; i < 30; i++)
            {
                double mid = (low + high) / 2.0;
                double p = BsPrice(S, K, T, r, mid, type);
                if (Math.Abs(p - price) < 1e-4) return mid;

                if (p < price)
                    low = mid;
                else
                    high = mid;
            }

            double finalVal = (low + high) / 2.0;
            if (finalVal >= 0.0001 && finalVal <= 5.0) return finalVal;

            return null;
        }

        // ── Event Handlers ─────────────────────────────────────────────

        private void BtnDownloadCsv_Click(object sender, RoutedEventArgs e)
        {
            if (_calculatedIvPoints == null || _calculatedIvPoints.Count == 0)
            {
                MessageBox.Show("No IV data available to download.", "No Data", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var sfd = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "CSV Files (*.csv)|*.csv",
                FileName = string.Format("{0}_{1}_strike_{2}_iv_data.csv", _indexName, _expiry, _strike)
            };

            if (sfd.ShowDialog() == true)
            {
                try
                {
                    using (var writer = new StreamWriter(sfd.FileName, false, Encoding.UTF8))
                    {
                        writer.WriteLine("DateTime,Timestamp,CE_IV,PE_IV");
                        foreach (var pt in _calculatedIvPoints)
                        {
                            string ceStr = pt.ceIv.HasValue ? pt.ceIv.Value.ToString("F4") : "";
                            string peStr = pt.peIv.HasValue ? pt.peIv.Value.ToString("F4") : "";
                            writer.WriteLine(string.Format("{0},{1},{2},{3}", pt.date, pt.time, ceStr, peStr));
                        }
                    }
                    MessageBox.Show("CSV file saved successfully.", "Success", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Failed to save CSV: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
