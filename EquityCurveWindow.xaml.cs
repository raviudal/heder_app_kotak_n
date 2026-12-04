using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace FyersDesktopApp
{
    public partial class EquityCurveWindow : Window
    {
        public EquityCurveWindow()
        {
            InitializeComponent();
        }

        public void RenderEquityCurve(List<ClosedTradeGroup> groups)
        {
            if (groups == null || groups.Count == 0)
            {
                TbSubTitle.Text = "No closed trade groups available.";
                PlotEquityCurve.Plot.Clear();
                PlotEquityCurve.Plot.Title("No closed trades");
                PlotEquityCurve.Refresh();
                return;
            }

            try
            {
                // Calculate metrics
                double netPnL = 0;
                int totalTrades = groups.Count;
                int wins = 0;
                int losses = 0;

                foreach (var g in groups)
                {
                    netPnL += g.GroupPnL;
                    if (g.GroupPnL > 0) wins++;
                    else if (g.GroupPnL < 0) losses++;
                }

                double winRate = 0;
                if (wins + losses > 0)
                {
                    winRate = ((double)wins / (wins + losses)) * 100.0;
                }

                // Update Header
                TbNetPnL.Text = string.Format("₹ {0:N2}", netPnL);
                if (netPnL >= 0)
                {
                    BrNetPnL.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1A3325"));
                    TbNetPnL.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#00E676"));
                }
                else
                {
                    BrNetPnL.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#331A1A"));
                    TbNetPnL.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FF5252"));
                }

                TbWinRate.Text = string.Format("{0:N1}%", winRate);
                TbTotalTrades.Text = totalTrades.ToString();

                // ── Draw ScottPlot 5 Equity Curve ─────────────────────────
                PlotEquityCurve.Plot.Clear();

                // Sort ascending chronologically by exit time
                var sorted = groups
                    .OrderBy(g => {
                        DateTime dt;
                        if (DateTime.TryParseExact(g.ExitTime, "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out dt)) return dt;
                        return DateTime.MinValue;
                    })
                    .ToList();

                List<DateTime> dates = new List<DateTime>();
                List<double> eq = new List<double>();

                DateTime firstTime = DateTime.MinValue;
                if (sorted.Count > 0)
                {
                    string firstStr = sorted[0].ExitTime;
                    if (!DateTime.TryParseExact(firstStr, "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out firstTime))
                    {
                        DateTime.TryParse(firstStr, out firstTime);
                    }
                }

                if (firstTime != DateTime.MinValue)
                {
                    dates.Add(firstTime.AddMinutes(-30));
                    eq.Add(0.0);
                }

                double runningPnL = 0;
                foreach (var g in sorted)
                {
                    runningPnL += g.GroupPnL;
                    DateTime tradeTime = DateTime.MinValue;
                    if (!DateTime.TryParseExact(g.ExitTime, "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out tradeTime))
                    {
                        DateTime.TryParse(g.ExitTime, out tradeTime);
                    }

                    if (tradeTime != DateTime.MinValue)
                    {
                        dates.Add(tradeTime);
                        eq.Add(runningPnL);
                    }
                }

                if (dates.Count < 2)
                {
                    PlotEquityCurve.Plot.Title("Insufficient trade data to plot curve");
                    PlotEquityCurve.Plot.Axes.Title.Label.ForeColor = ScottPlot.Color.FromHex("#FFFFFF");
                    PlotEquityCurve.Refresh();
                    return;
                }

                double[] xs = dates.Select(d => d.ToOADate()).ToArray();
                double[] ys = eq.ToArray();

                PlotEquityCurve.Plot.FigureBackground.Color = ScottPlot.Color.FromHex("#121212");
                PlotEquityCurve.Plot.DataBackground.Color   = ScottPlot.Color.FromHex("#1e1e1e");
                PlotEquityCurve.Plot.Axes.Color(ScottPlot.Color.FromHex("#888888"));

                PlotEquityCurve.Plot.Grid.MajorLineColor = ScottPlot.Color.FromHex("#2a2a2a");
                PlotEquityCurve.Plot.Grid.MinorLineColor = ScottPlot.Color.FromHex("#1f1f1f");

                var hLine = PlotEquityCurve.Plot.Add.HorizontalLine(0);
                hLine.LineStyle.Color   = ScottPlot.Color.FromHex("#444444");
                hLine.LineStyle.Pattern = ScottPlot.LinePattern.Dotted;
                hLine.LineStyle.Width   = 1.5f;

                double[] zeros = new double[xs.Length];
                double[] profitYs = ys.Select(y => Math.Max(y, 0.0)).ToArray();
                var profitFill = PlotEquityCurve.Plot.Add.FillY(xs, zeros, profitYs);
                profitFill.FillColor = ScottPlot.Color.FromHex("#00C853").WithAlpha(30);
                profitFill.LineWidth = 0;

                double[] lossYs = ys.Select(y => Math.Min(y, 0.0)).ToArray();
                var lossFill = PlotEquityCurve.Plot.Add.FillY(xs, lossYs, zeros);
                lossFill.FillColor = ScottPlot.Color.FromHex("#D50000").WithAlpha(30);
                lossFill.LineWidth = 0;

                var scatter = PlotEquityCurve.Plot.Add.Scatter(xs, ys);
                scatter.LineStyle.Width = 2.5f;
                scatter.LineStyle.Color = ScottPlot.Color.FromHex("#40C4FF");
                scatter.MarkerStyle.Size = 4f;

                PlotEquityCurve.Plot.Axes.DateTimeTicksBottom();

                PlotEquityCurve.Plot.Title("Realized Equity Curve");
                PlotEquityCurve.Plot.Axes.Title.Label.ForeColor = ScottPlot.Color.FromHex("#FFFFFF");
                PlotEquityCurve.Plot.Axes.AutoScale();
                PlotEquityCurve.Refresh();
            }
            catch (Exception ex)
            {
                TbSubTitle.Text = "Error rendering: " + ex.Message;
                Console.WriteLine("[ERROR] EquityCurveWindow.RenderEquityCurve: " + ex.Message);
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
