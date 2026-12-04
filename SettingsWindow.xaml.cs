using System;
using System.Windows;
using System.Windows.Controls;

namespace FyersDesktopApp
{
    public partial class SettingsWindow : Window
    {
        private AppSettings _settings;

        public SettingsWindow()
        {
            InitializeComponent();

            // Load settings
            _settings = SettingsManager.Load();
            PopulateUi();
        }

        private void PopulateUi()
        {
            // Set theme combobox selection
            if (string.Equals(_settings.Theme, "Light", StringComparison.OrdinalIgnoreCase))
            {
                CbTheme.SelectedIndex = 1;
            }
            else
            {
                CbTheme.SelectedIndex = 0;
            }

            // Set CheckBoxes
            ChkSettingsVix.IsChecked = _settings.VixEnabled;
            ChkSettingsVwap.IsChecked = _settings.AvwapEnabled;
            ChkSettingsAnchored.IsChecked = _settings.AnchoredEnabled;
            ChkSettingsCePe.IsChecked = _settings.CePeOverlay;
            ChkSettingsOi.IsChecked = _settings.OiEnabled;
            ChkSettingsStraddleWick.IsChecked = _settings.StraddleWickEnabled;

            // Set default history depth days text
            TxtSettingsDays.Text = _settings.HistoryDays.ToString();

            // Set slider values (double fractions converted to percentages)
            SldVwapOpacity.Value = Math.Round(_settings.VwapOpacity * 100);
            SldVixOpacity.Value = Math.Round(_settings.VixOpacity * 100);
            SldUnderlyingOpacity.Value = Math.Round(_settings.UnderlyingOpacity * 100);
            SldCePeOpacity.Value = Math.Round(_settings.CePeOpacity * 100);
            SldOiOpacity.Value = Math.Round(_settings.OiOpacity * 100);
            SldAvwapOpacity.Value = Math.Round(_settings.AvwapOpacity * 100);

            // Set font size slider (clamp to slider range 10-20)
            SldFontSize.Value = Math.Max(10, Math.Min(20, _settings.AppFontSize));

            // Set Kotak Neo Configurations
            TxtSettingsAppId.Text = _settings.KotakConsumerKey ?? "";
            TxtSettingsAppSecret.Text = _settings.KotakBaseUrl ?? "https://e41.kotaksecurities.com/";
            TxtSettingsRedirectUri.Text = _settings.RedirectUri ?? "";

            // Set Auto Downloader Configurations
            ChkSettingsAutoDownloader.IsChecked = _settings.AutoDownloaderOnMarketClose;
            TxtSettingsMarketCloseTime.Text = string.IsNullOrEmpty(_settings.AutoDownloaderMarketCloseTime) ? "15:30:05" : _settings.AutoDownloaderMarketCloseTime;

            // Populate tags
            if (_settings.CustomTags == null || _settings.CustomTags.Count == 0)
            {
                _settings.CustomTags = new System.Collections.Generic.List<string> { "Bullish", "Bearish", "Rangebound", "Hedging", "Intraday", "Positional" };
            }
            TxtSettingsTags.Text = string.Join(", ", _settings.CustomTags);
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            // Parse and validate history days
            int historyDays;
            if (!int.TryParse(TxtSettingsDays.Text, out historyDays) || historyDays <= 0)
            {
                MessageBox.Show("Please enter a valid positive number for Default History Depth.", "Validation Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            // Update settings model
            _settings.Theme = (CbTheme.SelectedIndex == 1) ? "Light" : "Dark";
            _settings.VixEnabled = ChkSettingsVix.IsChecked == true;
            _settings.AvwapEnabled = ChkSettingsVwap.IsChecked == true;
            _settings.AnchoredEnabled = ChkSettingsAnchored.IsChecked == true;
            _settings.CePeOverlay = ChkSettingsCePe.IsChecked == true;
            _settings.OiEnabled = ChkSettingsOi.IsChecked == true;
            _settings.StraddleWickEnabled = ChkSettingsStraddleWick.IsChecked == true;
            _settings.HistoryDays = historyDays;

            // Save slider values as double fractions
            _settings.VwapOpacity = SldVwapOpacity.Value / 100.0;
            _settings.VixOpacity = SldVixOpacity.Value / 100.0;
            _settings.UnderlyingOpacity = SldUnderlyingOpacity.Value / 100.0;
            _settings.CePeOpacity = SldCePeOpacity.Value / 100.0;
            _settings.OiOpacity = SldOiOpacity.Value / 100.0;
            _settings.AvwapOpacity = SldAvwapOpacity.Value / 100.0;

            // Save font size
            _settings.AppFontSize = (int)SldFontSize.Value;

            // Save Kotak Neo Configurations
            _settings.KotakConsumerKey = TxtSettingsAppId.Text.Trim();
            _settings.KotakBaseUrl = TxtSettingsAppSecret.Text.Trim();
            if (!string.IsNullOrEmpty(_settings.KotakBaseUrl) && !_settings.KotakBaseUrl.EndsWith("/"))
            {
                _settings.KotakBaseUrl += "/";
            }
            _settings.RedirectUri = TxtSettingsRedirectUri.Text.Trim();

            // Save Auto Downloader Configurations
            _settings.AutoDownloaderOnMarketClose = ChkSettingsAutoDownloader.IsChecked == true;
            _settings.AutoDownloaderMarketCloseTime = TxtSettingsMarketCloseTime.Text.Trim();

            // Save tags
            string tagsText = TxtSettingsTags.Text ?? "";
            var tagsList = new System.Collections.Generic.List<string>();
            foreach (var t in tagsText.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string trimmed = t.Trim();
                if (!string.IsNullOrEmpty(trimmed) && !tagsList.Contains(trimmed))
                {
                    tagsList.Add(trimmed);
                }
            }
            _settings.CustomTags = tagsList;

            // Save to JSON config file
            SettingsManager.Save(_settings);

            DialogResult = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
