using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FyersDesktopApp
{
    public partial class ApiMonitorWindow : Window
    {
        private readonly DispatcherTimer _refreshTimer;
        private bool _needsRefresh = true;
        private int _lastRenderedCount = -1;

        public ApiMonitorWindow()
        {
            InitializeComponent();
            ApiRequestTracker.OnUpdated += ApiRequestTracker_OnUpdated;

            _refreshTimer = new DispatcherTimer();
            _refreshTimer.Interval = TimeSpan.FromMilliseconds(250);
            _refreshTimer.Tick += RefreshTimer_Tick;
            _refreshTimer.Start();

            RefreshView();
        }

        private void ApiRequestTracker_OnUpdated()
        {
            _needsRefresh = true;
        }

        private void RefreshTimer_Tick(object sender, EventArgs e)
        {
            UpdateStatsOnly();
            if (_needsRefresh)
            {
                _needsRefresh = false;
                RefreshGrid();
            }
        }

        private void RefreshView()
        {
            UpdateStatsOnly();
            RefreshGrid();
        }

        private void UpdateStatsOnly()
        {
            var stats = ApiRequestTracker.GetStats();
            TbReqPerSec.Text = string.Format("{0} / {1}", stats.RequestsLastSecond, stats.LimitPerSecond);
            TbPeakPerSec.Text = string.Format("Peak: {0} / sec", stats.PeakPerSecond);

            TbReqPerMin.Text = string.Format("{0} / {1}", stats.RequestsLastMinute, stats.LimitPerMinute);
            TbPeakPerMin.Text = string.Format("Peak: {0} / min", stats.PeakPerMinute);

            TbSentRecv.Text = string.Format("{0} / {1}", stats.TotalSent, stats.TotalReceived);
            TbRateLimits.Text = string.Format("{0} / {1}", stats.TotalRateLimits, stats.TotalErrors);

            if (stats.RequestsLastSecond > stats.LimitPerSecond || stats.RequestsLastMinute > stats.LimitPerMinute)
            {
                TbReqPerSec.Foreground = new SolidColorBrush(Color.FromRgb(255, 82, 82));
                BrLimitStatus.Background = new SolidColorBrush(Color.FromRgb(183, 28, 28));
                TbLimitStatus.Text = "LIMIT EXCEEDED";
            }
            else if (stats.RequestsLastSecond >= stats.LimitPerSecond - 1 || stats.RequestsLastMinute >= (int)(stats.LimitPerMinute * 0.8))
            {
                TbReqPerSec.Foreground = new SolidColorBrush(Color.FromRgb(255, 193, 7));
                BrLimitStatus.Background = new SolidColorBrush(Color.FromRgb(230, 81, 0));
                TbLimitStatus.Text = "NEAR LIMIT";
            }
            else
            {
                TbReqPerSec.Foreground = new SolidColorBrush(Color.FromRgb(0, 230, 118));
                BrLimitStatus.Background = new SolidColorBrush(Color.FromRgb(27, 94, 32));
                TbLimitStatus.Text = "UNDER LIMIT";
            }

            if (stats.RequestsLastMinute > stats.LimitPerMinute)
                TbReqPerMin.Foreground = new SolidColorBrush(Color.FromRgb(255, 82, 82));
            else if (stats.RequestsLastMinute >= (int)(stats.LimitPerMinute * 0.8))
                TbReqPerMin.Foreground = new SolidColorBrush(Color.FromRgb(255, 193, 7));
            else
                TbReqPerMin.Foreground = new SolidColorBrush(Color.FromRgb(0, 230, 118));
        }

        private void RefreshGrid()
        {
            var records = ApiRequestTracker.GetRecordsSnapshot();
            string filter = TxtFilter.Text != null ? TxtFilter.Text.Trim() : "";
            bool rateOnly = ChkRateLimitOnly.IsChecked == true;

            IEnumerable<ApiRequestRecord> filtered = records;
            if (rateOnly)
            {
                filtered = filtered.Where(r => r.IsRateLimit);
            }
            if (!string.IsNullOrEmpty(filter))
            {
                filtered = filtered.Where(r =>
                    (!string.IsNullOrEmpty(r.Endpoint) && r.Endpoint.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (!string.IsNullOrEmpty(r.Target) && r.Target.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (!string.IsNullOrEmpty(r.Status) && r.Status.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0));
            }

            var list = filtered.ToList();
            var selectedItem = DgRequests.SelectedItem as ApiRequestRecord;
            long? selectedId = selectedItem != null ? selectedItem.Id : (long?)null;

            DgRequests.ItemsSource = list;

            if (selectedId.HasValue)
            {
                var match = list.FirstOrDefault(r => r.Id == selectedId.Value);
                if (match != null)
                {
                    DgRequests.SelectedItem = match;
                }
            }

            if (ChkAutoScroll.IsChecked == true && list.Count > 0 && list.Count != _lastRenderedCount)
            {
                DgRequests.ScrollIntoView(list[list.Count - 1]);
            }
            _lastRenderedCount = list.Count;
        }

        private void DgRequests_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var rec = DgRequests.SelectedItem as ApiRequestRecord;
            if (rec == null)
            {
                TxtReqDetail.Text = "";
                TxtRespDetail.Text = "";
                return;
            }
            TxtReqDetail.Text = string.Format("[{0}] {1} {2}\nTarget: {3}\n\n{4}",
                rec.TimeText, rec.Method, rec.Endpoint, rec.Target, rec.RequestInfo);
            TxtRespDetail.Text = string.Format("Status: {0} | Latency: {1} ms\n\n{2}",
                rec.Status, rec.LatencyMs, rec.ResponseInfo);
        }

        private void TxtFilter_TextChanged(object sender, TextChangedEventArgs e)
        {
            RefreshGrid();
        }

        private void FilterOption_Changed(object sender, RoutedEventArgs e)
        {
            RefreshGrid();
        }

        private void BtnClear_Click(object sender, RoutedEventArgs e)
        {
            ApiRequestTracker.Clear();
            TxtReqDetail.Text = "";
            TxtRespDetail.Text = "";
            RefreshGrid();
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            _refreshTimer.Stop();
            ApiRequestTracker.OnUpdated -= ApiRequestTracker_OnUpdated;
        }
    }
}
