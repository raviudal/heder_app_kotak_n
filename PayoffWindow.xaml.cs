using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace FyersDesktopApp
{
    /// <summary>
    /// A floating popup window that renders the strategy payoff-at-expiry graph
    /// using ScottPlot (a native WPF chart library — no browser required).
    /// </summary>
    public partial class PayoffWindow : Window
    {
        public PayoffWindow()
        {
            InitializeComponent();
        }

        /// <summary>
        /// Compute and render the payoff curve for the supplied strategy legs.
        /// Call this immediately after constructing the window, before Show().
        /// </summary>
        public void RenderPayoff(
            List<StrategyLeg> legs,
            double indexLtp,
            string indexName,
            int lotSize)
        {
            if (legs == null || legs.Count == 0)
            {
                TbSubTitle.Text = "No active strategy legs.";
                return;
            }

            try
            {
                var currentLtps = legs.Select(l => l.EntryPrice).ToList();
                var payoff = TradingData.CalculatePayoff(legs, indexLtp, currentLtps, lotSize);

                if (payoff == null || payoff.Spots == null || payoff.Spots.Count == 0)
                {
                    TbSubTitle.Text = "Payoff calculation returned no data.";
                    return;
                }

                // ── Update header pills ──────────────────────────────────
                TbTitle.Text = indexName + " Strategy — Payoff at Expiry";
                TbSubTitle.Text = string.Format(
                    "Spot: {0:N1}  |  Lot Size: {1}  |  Legs: {2}",
                    indexLtp, lotSize, legs.Count);

                TbMaxProfit.Text = double.IsInfinity(payoff.MaxProfit)
                    ? "Unlimited"
                    : "₹ " + Math.Round(payoff.MaxProfit).ToString("N0");

                TbMaxLoss.Text = double.IsInfinity(payoff.MaxLoss)
                    ? "Unlimited"
                    : "₹ " + Math.Round(payoff.MaxLoss).ToString("N0");

                if (payoff.Breakevens != null && payoff.Breakevens.Count > 0)
                {
                    TbBreakevens.Text = string.Join(" / ",
                        payoff.Breakevens.Select(be => be.ToString("N0")));
                }
                else
                {
                    TbBreakevens.Text = "None";
                }

                // ── Build the ScottPlot chart ────────────────────────────
                PlotPayoff.Plot.Clear();

                // Dark theme background
                PlotPayoff.Plot.FigureBackground.Color = ScottPlot.Color.FromHex("#121212");
                PlotPayoff.Plot.DataBackground.Color   = ScottPlot.Color.FromHex("#1e1e1e");
                PlotPayoff.Plot.Axes.Color(ScottPlot.Color.FromHex("#888888"));

                // Grid lines (subtle)
                PlotPayoff.Plot.Grid.MajorLineColor = ScottPlot.Color.FromHex("#2a2a2a");
                PlotPayoff.Plot.Grid.MinorLineColor = ScottPlot.Color.FromHex("#1f1f1f");

                // Zero P&L horizontal reference line
                var hLine = PlotPayoff.Plot.Add.HorizontalLine(0);
                hLine.LineStyle.Color   = ScottPlot.Color.FromHex("#444444");
                hLine.LineStyle.Pattern = ScottPlot.LinePattern.Dotted;
                hLine.LineStyle.Width   = 1.5f;

                // ── Main payoff curve data ─────────────────────────────────
                double[] xs = payoff.Spots.ToArray();
                double[] ys = payoff.Pnls.ToArray();
                double[] zeros = new double[xs.Length];

                // ── Profit fill (green) — area above zero ──────────────────
                double[] profitYs = ys.Select(y => Math.Max(y, 0.0)).ToArray();
                var profitFill = PlotPayoff.Plot.Add.FillY(xs, zeros, profitYs);
                profitFill.FillColor = ScottPlot.Color.FromHex("#00C853").WithAlpha(70);  // semi-transparent green
                profitFill.LineWidth = 0;                                                  // hide the fill's own border

                // ── Loss fill (red) — area below zero ─────────────────────
                double[] lossYs = ys.Select(y => Math.Min(y, 0.0)).ToArray();
                var lossFill = PlotPayoff.Plot.Add.FillY(xs, lossYs, zeros);
                lossFill.FillColor = ScottPlot.Color.FromHex("#D50000").WithAlpha(70);    // semi-transparent red
                lossFill.LineWidth = 0;                                                    // hide the fill's own border

                // ── Payoff curve line (rendered on top of fills) ───────────
                var scatter = PlotPayoff.Plot.Add.Scatter(xs, ys);
                scatter.LineStyle.Width = 2.5f;
                scatter.LineStyle.Color = ScottPlot.Color.FromHex("#40C4FF");             // bright cyan-blue for contrast
                scatter.MarkerStyle.Size = 0;

                // ── Current Spot vertical line (solid, dark) ───────────────
                var spotLine = PlotPayoff.Plot.Add.VerticalLine(indexLtp);
                spotLine.LineStyle.Color   = ScottPlot.Color.FromHex("#BF360C");          // dark burnt-orange
                spotLine.LineStyle.Width   = 2.5f;
                spotLine.LineStyle.Pattern = ScottPlot.LinePattern.Solid;                 // solid, not dashed
                spotLine.Label.Text            = "Spot " + indexLtp.ToString("N0");
                spotLine.Label.BackgroundColor = ScottPlot.Color.FromHex("#BF360C");
                spotLine.Label.ForeColor       = ScottPlot.Color.FromHex("#FFFFFF");

                // ── Breakeven vertical lines ───────────────────────────────
                if (payoff.Breakevens != null)
                {
                    foreach (var be in payoff.Breakevens)
                    {
                        var beLine = PlotPayoff.Plot.Add.VerticalLine(be);
                        beLine.LineStyle.Color   = ScottPlot.Color.FromHex("#FFD600");
                        beLine.LineStyle.Width   = 1.5f;
                        beLine.LineStyle.Pattern = ScottPlot.LinePattern.Dashed;
                        beLine.Label.Text             = "BE " + be.ToString("N0");
                        beLine.Label.BackgroundColor  = ScottPlot.Color.FromHex("#FFD600");
                        beLine.Label.ForeColor        = ScottPlot.Color.FromHex("#000000");
                    }
                }

                // ── Axis labels & title ────────────────────────────────────
                PlotPayoff.Plot.Title(indexName + " — Expiry Payoff Profile");
                PlotPayoff.Plot.XLabel("Spot Price at Expiry");
                PlotPayoff.Plot.YLabel("Profit / Loss  (₹)");

                PlotPayoff.Plot.Axes.AutoScale();
                PlotPayoff.Refresh();

            }
            catch (Exception ex)
            {
                TbSubTitle.Text = "Error rendering payoff: " + ex.Message;
                Console.WriteLine("[ERROR] PayoffWindow.RenderPayoff: " + ex.Message);
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
