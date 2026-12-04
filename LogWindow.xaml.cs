using System;
using System.Windows;

namespace FyersDesktopApp
{
    public partial class LogWindow : Window
    {
        private bool _isClosing = false;

        public LogWindow()
        {
            InitializeComponent();
            
            string allLogs = AppLogger.GetLogs();
            TxtLogs.Text = allLogs;
            TxtFyersLogs.Text = FilterFyersLogs(allLogs);

            // Listen to Loaded event to ensure scrolling works once layout has completed
            Loaded += (s, e) => {
                TxtLogs.ScrollToEnd();
                TxtFyersLogs.ScrollToEnd();
            };

            // Also use Dispatcher to defer the scroll pass slightly to ensure visual measurement has occurred
            Dispatcher.BeginInvoke(new Action(() => {
                TxtLogs.ScrollToEnd();
                TxtFyersLogs.ScrollToEnd();
            }), System.Windows.Threading.DispatcherPriority.Background);

            AppLogger.OnLogAdded += AppLogger_OnLogAdded;
        }

        private void AppLogger_OnLogAdded(string logText)
        {
            if (_isClosing) return;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_isClosing) return;
                
                TxtLogs.AppendText(logText);
                if (IsFyersLog(logText))
                {
                    TxtFyersLogs.AppendText(logText);
                }
                
                TxtLogs.ScrollToEnd();
                TxtFyersLogs.ScrollToEnd();
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        private bool IsFyersLog(string logText)
        {
            if (string.IsNullOrEmpty(logText)) return false;
            string lower = logText.ToLowerInvariant();
            return lower.Contains("kotak") ||
                   lower.Contains("fyers") || 
                   lower.Contains("websocket") || 
                   lower.Contains("[ws") || 
                   lower.Contains("access_token") || 
                   lower.Contains("token") || 
                   lower.Contains("quotes") || 
                   lower.Contains("margin") || 
                   lower.Contains("broker");
        }

        private string FilterFyersLogs(string allLogs)
        {
            if (string.IsNullOrEmpty(allLogs)) return "";
            var lines = allLogs.Split(new[] { Environment.NewLine }, StringSplitOptions.None);
            var fyersLines = new System.Collections.Generic.List<string>();
            foreach (var line in lines)
            {
                if (IsFyersLog(line))
                {
                    fyersLines.Add(line);
                }
            }
            return string.Join(Environment.NewLine, fyersLines);
        }

        private void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(TxtLogs.Text);
                MessageBox.Show("Logs copied to clipboard!", "Success", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to copy logs to clipboard: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnClear_Click(object sender, RoutedEventArgs e)
        {
            AppLogger.Clear();
            TxtLogs.Text = "";
            TxtFyersLogs.Text = "";
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            _isClosing = true;
            AppLogger.OnLogAdded -= AppLogger_OnLogAdded;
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
