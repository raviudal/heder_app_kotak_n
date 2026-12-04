using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace FyersDesktopApp
{
    public partial class StrategyBuilderWindow : Window
    {
        public List<StrategyLeg> ResultLegs { get; private set; }
        public StrategyConfig Config { get; private set; }

        private readonly List<InstrumentToken> _tokens;
        private readonly List<string> _expiries;
        private readonly double _ceStrike;
        private readonly double _peStrike;
        private readonly int _lotSize;
        private int _stepSize = 50;

        // Spinner state variables
        private int _qty1 = 1;
        private int _qty2 = 1;
        private int _qty3 = 1;
        private int _qty4 = 1;

        private double _diff2 = 50.0;
        private double _diff3 = 50.0;
        private double _diff4 = 50.0;

        public StrategyBuilderWindow(
            List<InstrumentToken> tokens,
            List<string> expiries,
            double ceStrike,
            double peStrike,
            int lotSize,
            StrategyConfig existingConfig = null,
            string defaultExpiry = null)
        {
            InitializeComponent();

            _tokens = tokens ?? new List<InstrumentToken>();
            _expiries = expiries ?? new List<string>();
            _ceStrike = ceStrike > 0 ? ceStrike : 23700;
            _peStrike = peStrike > 0 ? peStrike : 23700;
            _lotSize = lotSize > 0 ? lotSize : 25;

            DetectStepSize();

            if (existingConfig != null)
            {
                _qty1 = existingConfig.Qty1;
                _qty2 = existingConfig.Qty2;
                _qty3 = existingConfig.Qty3;
                _qty4 = existingConfig.Qty4;

                _diff2 = existingConfig.Diff2;
                _diff3 = existingConfig.Diff3;
                _diff4 = existingConfig.Diff4;
            }
            else
            {
                InitializeSpinnerDefaults();
            }

            PopulateControls(defaultExpiry);

            if (existingConfig != null)
            {
                SetComboBoxValue(CbSideType1, existingConfig.Side1);
                SetComboBoxValue(CbExpiry1, existingConfig.Expiry1);

                ChkActive2.IsChecked = existingConfig.Active2;
                SetComboBoxValue(CbSideType2, existingConfig.Side2);
                SetComboBoxValue(CbExpiry2, existingConfig.Expiry2);

                ChkActive3.IsChecked = existingConfig.Active3;
                SetComboBoxValue(CbSideType3, existingConfig.Side3);
                SetComboBoxValue(CbExpiry3, existingConfig.Expiry3);

                ChkActive4.IsChecked = existingConfig.Active4;
                SetComboBoxValue(CbSideType4, existingConfig.Side4);
                SetComboBoxValue(CbExpiry4, existingConfig.Expiry4);
            }
            else
            {
                SetComboBoxValue(CbSideType1, "SELL");
                ChkActive2.IsChecked = true;
            }
            
            ResultLegs = null;
        }

        private void SetComboBoxValue(ComboBox cb, string value)
        {
            if (cb == null || string.IsNullOrEmpty(value)) return;
            foreach (var item in cb.Items)
            {
                var cbi = item as ComboBoxItem;
                if (cbi != null)
                {
                    if (string.Equals(cbi.Content.ToString(), value, StringComparison.OrdinalIgnoreCase))
                    {
                        cb.SelectedItem = item;
                        return;
                    }
                }
                else if (string.Equals(item.ToString(), value, StringComparison.OrdinalIgnoreCase))
                {
                    cb.SelectedItem = item;
                    return;
                }
            }
        }

        private void DetectStepSize()
        {
            var ceStrikes = _tokens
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
                    double mostFrequentDelta = deltaCounts.OrderByDescending(kv => kv.Value).First().Key;
                    _stepSize = (int)mostFrequentDelta;
                }
            }
        }

        private void InitializeSpinnerDefaults()
        {
            // Initial strike differences are multiples of step size
            _diff2 = _stepSize * 2;
            _diff3 = _stepSize * 3;
            _diff4 = _stepSize * 4;
        }

        private void PopulateControls(string defaultExpiry = null)
        {
            // Populate expiries for all 4 rows
            CbExpiry1.ItemsSource = _expiries;
            CbExpiry2.ItemsSource = _expiries;
            CbExpiry3.ItemsSource = _expiries;
            CbExpiry4.ItemsSource = _expiries;

            if (_expiries.Count > 0)
            {
                CbExpiry1.SelectedIndex = 0;
                CbExpiry2.SelectedIndex = 0;
                CbExpiry3.SelectedIndex = 0;
                CbExpiry4.SelectedIndex = 0;

                if (!string.IsNullOrEmpty(defaultExpiry))
                {
                    SetComboBoxValue(CbExpiry1, defaultExpiry);
                    SetComboBoxValue(CbExpiry2, defaultExpiry);
                    SetComboBoxValue(CbExpiry3, defaultExpiry);
                    SetComboBoxValue(CbExpiry4, defaultExpiry);
                }
            }

            // Sync the text blocks with default values
            UpdateQtyText(1);
            UpdateQtyText(2);
            UpdateQtyText(3);
            UpdateQtyText(4);

            UpdateDiffText(2);
            UpdateDiffText(3);
            UpdateDiffText(4);
        }

        private string ResolveTradingSymbol(double strike, string type, string expiry)
        {
            var token = _tokens.FirstOrDefault(t => 
                t.Strike == strike && 
                string.Equals(t.InstrumentType, type, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(t.Expiry, expiry, StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrEmpty(token.TradingSymbol))
            {
                return token.TradingSymbol;
            }

            return string.Format("MOCK_NSE:{0}{1}{2}{3}", type, expiry.Replace("-", ""), strike, type);
        }

        // ─────────────────────────────────────────────────────────────
        //  QUANTITY SPINNERS CLICK HANDLERS
        // ─────────────────────────────────────────────────────────────
        private void BtnQtyUp1_Click(object sender, RoutedEventArgs e) { _qty1++; UpdateQtyText(1); }
        private void BtnQtyDown1_Click(object sender, RoutedEventArgs e) { if (_qty1 > 1) { _qty1--; UpdateQtyText(1); } }

        private void BtnQtyUp2_Click(object sender, RoutedEventArgs e) { _qty2++; UpdateQtyText(2); }
        private void BtnQtyDown2_Click(object sender, RoutedEventArgs e) { if (_qty2 > 1) { _qty2--; UpdateQtyText(2); } }

        private void BtnQtyUp3_Click(object sender, RoutedEventArgs e) { _qty3++; UpdateQtyText(3); }
        private void BtnQtyDown3_Click(object sender, RoutedEventArgs e) { if (_qty3 > 1) { _qty3--; UpdateQtyText(3); } }

        private void BtnQtyUp4_Click(object sender, RoutedEventArgs e) { _qty4++; UpdateQtyText(4); }
        private void BtnQtyDown4_Click(object sender, RoutedEventArgs e) { if (_qty4 > 1) { _qty4--; UpdateQtyText(4); } }

        private void UpdateQtyText(int row)
        {
            if (row == 1 && TbQty1 != null) TbQty1.Text = string.Format("Qty: {0}", _qty1);
            if (row == 2 && TbQty2 != null) TbQty2.Text = string.Format("Qty: {0}", _qty2);
            if (row == 3 && TbQty3 != null) TbQty3.Text = string.Format("Qty: {0}", _qty3);
            if (row == 4 && TbQty4 != null) TbQty4.Text = string.Format("Qty: {0}", _qty4);
        }

        // ─────────────────────────────────────────────────────────────
        //  DIFFERENCE SPINNERS CLICK HANDLERS
        // ─────────────────────────────────────────────────────────────
        private void BtnDiffUp2_Click(object sender, RoutedEventArgs e) { _diff2 += _stepSize; UpdateDiffText(2); }
        private void BtnDiffDown2_Click(object sender, RoutedEventArgs e) { _diff2 -= _stepSize; UpdateDiffText(2); }

        private void BtnDiffUp3_Click(object sender, RoutedEventArgs e) { _diff3 += _stepSize; UpdateDiffText(3); }
        private void BtnDiffDown3_Click(object sender, RoutedEventArgs e) { _diff3 -= _stepSize; UpdateDiffText(3); }

        private void BtnDiffUp4_Click(object sender, RoutedEventArgs e) { _diff4 += _stepSize; UpdateDiffText(4); }
        private void BtnDiffDown4_Click(object sender, RoutedEventArgs e) { _diff4 -= _stepSize; UpdateDiffText(4); }

        private void UpdateDiffText(int row)
        {
            if (row == 2 && TbDiff2 != null) TbDiff2.Text = _diff2.ToString("F2");
            if (row == 3 && TbDiff3 != null) TbDiff3.Text = _diff3.ToString("F2");
            if (row == 4 && TbDiff4 != null) TbDiff4.Text = _diff4.ToString("F2");
        }

        // ─────────────────────────────────────────────────────────────
        //  PLOT CHART TRIGGER
        // ─────────────────────────────────────────────────────────────
        private void BtnPlotChart_Click(object sender, RoutedEventArgs e)
        {
            // Helper to get side text
            Func<ComboBox, string> getSideStr = cb =>
            {
                if (cb.SelectedItem != null)
                {
                    var item = cb.SelectedItem as ComboBoxItem;
                    if (item != null) return item.Content.ToString();
                }
                return "BUY";
            };

            // Helper to get expiry text
            Func<ComboBox, string> getExpiryStr = cb =>
            {
                if (cb.SelectedItem != null) return cb.SelectedItem.ToString();
                return "";
            };

            // Parse inputs into StrategyConfig
            var config = new StrategyConfig();
            config.Side1 = getSideStr(CbSideType1);
            config.Qty1 = _qty1;
            config.Expiry1 = getExpiryStr(CbExpiry1);

            config.Active2 = ChkActive2.IsChecked == true;
            config.Side2 = getSideStr(CbSideType2);
            config.Qty2 = _qty2;
            config.Diff2 = _diff2;
            config.Expiry2 = getExpiryStr(CbExpiry2);

            config.Active3 = ChkActive3.IsChecked == true;
            config.Side3 = getSideStr(CbSideType3);
            config.Qty3 = _qty3;
            config.Diff3 = _diff3;
            config.Expiry3 = getExpiryStr(CbExpiry3);

            config.Active4 = ChkActive4.IsChecked == true;
            config.Side4 = getSideStr(CbSideType4);
            config.Qty4 = _qty4;
            config.Diff4 = _diff4;
            config.Expiry4 = getExpiryStr(CbExpiry4);

            if (config.Active2) { double d2; double.TryParse(TbDiff2.Text, out d2); config.Diff2 = d2; }
            if (config.Active3) { double d3; double.TryParse(TbDiff3.Text, out d3); config.Diff3 = d3; }
            if (config.Active4) { double d4; double.TryParse(TbDiff4.Text, out d4); config.Diff4 = d4; }

            // Store the config in a property
            Config = config;

            // Generate legs
            var legs = new List<StrategyLeg>();

            // Symmetrical leg generator helper
            Action<double, string, int, string, string> addSymmetricalLegs = (strike, sideStr, qty, expiry, optType) =>
            {
                int side = string.Equals(sideStr, "BUY", StringComparison.OrdinalIgnoreCase) ? 1 : -1;
                string symbol = ResolveTradingSymbol(strike, optType, expiry);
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

            // First Strike Row (Always Active)
            addSymmetricalLegs(_ceStrike, config.Side1, config.Qty1, config.Expiry1, "CE");
            addSymmetricalLegs(_peStrike, config.Side1, config.Qty1, config.Expiry1, "PE");

            // Second Strike Row
            if (config.Active2)
            {
                addSymmetricalLegs(_ceStrike + config.Diff2, config.Side2, config.Qty2, config.Expiry2, "CE");
                addSymmetricalLegs(_peStrike - config.Diff2, config.Side2, config.Qty2, config.Expiry2, "PE");
            }

            // Third Strike Row
            if (config.Active3)
            {
                addSymmetricalLegs(_ceStrike + config.Diff3, config.Side3, config.Qty3, config.Expiry3, "CE");
                addSymmetricalLegs(_peStrike - config.Diff3, config.Side3, config.Qty3, config.Expiry3, "PE");
            }

            // Fourth Strike Row
            if (config.Active4)
            {
                addSymmetricalLegs(_ceStrike + config.Diff4, config.Side4, config.Qty4, config.Expiry4, "CE");
                addSymmetricalLegs(_peStrike - config.Diff4, config.Side4, config.Qty4, config.Expiry4, "PE");
            }

            if (legs.Count == 0)
            {
                MessageBox.Show("Please configure at least one active leg.", "No Legs Active", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            ResultLegs = legs;
            DialogResult = true;
            Close();
        }

        private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                Close();
            }
        }
    }
}