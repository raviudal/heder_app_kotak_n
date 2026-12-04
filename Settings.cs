using System;
using System.IO;
using Newtonsoft.Json;

namespace FyersDesktopApp
{
    public class AppSettings
    {
        public bool VixEnabled { get; set; }
        public bool AvwapEnabled { get; set; }
        public string AvwapMode { get; set; }
        public bool AnchoredEnabled { get; set; }
        public bool MultiEnabled { get; set; }
        public bool UnderlyingEnabled { get; set; }
        public bool CePeOverlay { get; set; }
        public bool OiEnabled { get; set; }
        public int HistoryDays { get; set; }
        public string Theme { get; set; }
        public bool StraddleWickEnabled { get; set; }

        // Strategy Indicator settings
        public string StrategyIndicator { get; set; }
        public int StrategyIndicatorPeriod { get; set; }
        public string StrategyIndicatorSource { get; set; }

        // Font size for the whole WPF application UI
        public int AppFontSize { get; set; }

        // Opacity settings
        public double VwapOpacity { get; set; }
        public double VixOpacity { get; set; }
        public double UnderlyingOpacity { get; set; }
        public double CePeOpacity { get; set; }
        public double OiOpacity { get; set; }
        public double AvwapOpacity { get; set; }

        // Broker Configuration Settings (Kotak Neo)
        public string KotakConsumerKey { get; set; }
        public string KotakBaseUrl { get; set; }
        public string AppId { get; set; }
        public string AppSecret { get; set; }
        public string RedirectUri { get; set; }

        // Auto Downloader Settings
        public bool AutoDownloaderOnMarketClose { get; set; }
        public string AutoDownloaderMarketCloseTime { get; set; }

        public System.Collections.Generic.List<UnderlyingDownloadSetting> UnderlyingDownloads { get; set; }
        public System.Collections.Generic.List<string> CustomTags { get; set; }

        public AppSettings()
        {
            VixEnabled = true;
            AvwapEnabled = true;
            AvwapMode = "Daily";
            AnchoredEnabled = true;
            MultiEnabled = false;
            UnderlyingEnabled = false;
            CePeOverlay = true;
            OiEnabled = false;
            HistoryDays = 30;
            Theme = "Dark";
            StraddleWickEnabled = false;
            AppFontSize = 12;

            AutoDownloaderOnMarketClose = true;
            AutoDownloaderMarketCloseTime = "15:30:05";

            // Default opacities
            VwapOpacity = 0.65;
            VixOpacity = 0.65;
            UnderlyingOpacity = 0.65;
            CePeOpacity = 0.65;
            OiOpacity = 0.65;
            AvwapOpacity = 0.55;

            // Default Broker Configurations (Kotak Neo - load from kotak_credentials.json or Settings)
            KotakConsumerKey = "";
            KotakBaseUrl = "https://e41.kotaksecurities.com/";
            AppId = "";
            AppSecret = "";
            RedirectUri = "http://127.0.0.1:8060";

            // Default Indicator Configurations
            StrategyIndicator = "none";
            StrategyIndicatorPeriod = 20;
            StrategyIndicatorSource = "ohlc";

            // Default Underlying Download configurations
            UnderlyingDownloads = new System.Collections.Generic.List<UnderlyingDownloadSetting>
            {
                new UnderlyingDownloadSetting
                {
                    Name = "NIFTY",
                    IndexSymbol = "NSE:NIFTY50-INDEX",
                    Timeframe = "15",
                    RangeFromAtm = 2000.0,
                    DownloadIntervalSeconds = 900,
                    StrikeStepFilter = 500
                }
            };

            CustomTags = new System.Collections.Generic.List<string>();
        }
    }

    public class UnderlyingDownloadSetting
    {
        public string Name { get; set; }
        public string IndexSymbol { get; set; }
        public string Timeframe { get; set; }
        public double RangeFromAtm { get; set; }
        public int DownloadIntervalSeconds { get; set; }
        public int StrikeStepFilter { get; set; }
    }

    public static class SettingsManager
    {
        private static string SettingsPath
        {
            get { return SharedDataPathResolver.GetSettingsFilePath(); }
        }

        public static AppSettings Load()
        {
            AppSettings result = null;
            try
            {
                if (File.Exists(SettingsPath))
                {
                    string json = File.ReadAllText(SettingsPath);
                    var settings = JsonConvert.DeserializeObject<AppSettings>(json);
                    if (settings != null)
                    {
                        if (settings.UnderlyingDownloads == null || settings.UnderlyingDownloads.Count == 0)
                        {
                            settings.UnderlyingDownloads = new System.Collections.Generic.List<UnderlyingDownloadSetting>
                            {
                                new UnderlyingDownloadSetting
                                {
                                    Name = "NIFTY",
                                    IndexSymbol = "NSE:NIFTY50-INDEX",
                                    Timeframe = "15",
                                    RangeFromAtm = 2000.0,
                                    DownloadIntervalSeconds = 900,
                                    StrikeStepFilter = 500
                                }
                            };
                            Save(settings);
                        }
                        result = settings;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine(string.Format("[WARNING] Settings failed to load: {0}. Loading defaults.", ex.Message));
            }

            if (result == null) result = new AppSettings();
            ApplyKotakCredentialsFile(result);
            return result;
        }

        private static void ApplyKotakCredentialsFile(AppSettings settings)
        {
            try
            {
                string credPath = Path.Combine(SharedDataPathResolver.SharedDataPath, "kotak_credentials.json");
                if (!File.Exists(credPath))
                {
                    credPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "kotak_credentials.json");
                }
                if (!File.Exists(credPath)) return;

                string credJson = File.ReadAllText(credPath);
                var creds = JsonConvert.DeserializeObject<KotakCredentialsConfig>(credJson);
                if (creds != null)
                {
                    if (!string.IsNullOrWhiteSpace(creds.KotakConsumerKey) &&
                        !creds.KotakConsumerKey.StartsWith("PASTE_YOUR_", StringComparison.OrdinalIgnoreCase))
                    {
                        settings.KotakConsumerKey = creds.KotakConsumerKey.Trim();
                    }
                    if (!string.IsNullOrWhiteSpace(creds.KotakBaseUrl))
                    {
                        settings.KotakBaseUrl = creds.KotakBaseUrl.Trim();
                        if (!settings.KotakBaseUrl.EndsWith("/")) settings.KotakBaseUrl += "/";
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[WARNING] Failed to load kotak_credentials.json: " + ex.Message);
            }
        }

        private class KotakCredentialsConfig
        {
            public string KotakConsumerKey { get; set; }
            public string KotakBaseUrl { get; set; }
        }

        public static void Save(AppSettings settings)
        {
            try
            {
                string json = JsonConvert.SerializeObject(settings, Formatting.Indented);
                File.WriteAllText(SettingsPath, json);
                Console.WriteLine("[INFO] AppSettings saved successfully.");
            }
            catch (Exception ex)
            {
                Console.WriteLine(string.Format("[ERROR] Settings failed to save: {0}", ex.Message));
            }
        }
    }
}
