# Fyers Hedger App - Advanced Options Trading & Analysis Suite

A high-performance WPF (.NET Framework 4.8 / C#) desktop application for real-time options trading, multi-leg option strategy building, paper/draft trading, TradingView charting, implied volatility analysis, and risk management powered by the **Fyers API v3**.

---

## 🌟 Overview & Architecture

**Fyers Hedger App** is built for options traders who require real-time market data streaming, multi-leg options strategy modeling, payoff analysis, automated stop-loss tracking, and paper trading capabilities.

```
                  ┌─────────────────────────────────────────────────────────┐
                  │                 Fyers API v3 Backend                    │
                  │        (REST API v3 + Protobuf WebSocket Ticks)         │
                  └────────────────────────────┬────────────────────────────┘
                                               │
                                               ▼
                  ┌─────────────────────────────────────────────────────────┐
                  │             FyersClient & FyersWebSocket                │
                  │    - OAuth2 Token Auth     - Live Tick Streaming       │
                  │    - Margin Query API      - Quotes & Option Chain      │
                  └────────────────────────────┬────────────────────────────┘
                                               │
                                               ▼
                  ┌─────────────────────────────────────────────────────────┐
                  │                MainWindow (WPF Core)                    │
                  │   - Strategy Engine       - Live PnL & Margin Tracker   │
                  │   - Stop-Loss Monitor     - Option Chain Controller     │
                  └──────────────┬───────────────────────────┬──────────────┘
                                 │                           │
                                 ▼                           ▼
  ┌──────────────────────────────────────────┐   ┌──────────────────────────────────────────┐
  │     TradingView Lightweight Charts       │   │        ScottPlot 5 Analytics Graph       │
  │  - Spot Index Chart (underlying.html)    │   │  - 2D Payoff Graphs (PayoffWindow)     │
  │  - CE / PE / Straddle (chart.html)       │   │  - Equity Curve (EquityCurveWindow)     │
  │  - Multi-Leg Strategy (strategy.html)    │   └──────────────────────────────────────────┘
  │  - Implied Volatility (iv_chart.html)    │
  └──────────────────────────────────────────┘
```

---

## 🚀 Detailed Features & Implementation Architecture

### 1. 📊 Interactive Multi-Chart TradingView Dashboard

The application embeds **TradingView Lightweight Charts v4** via WPF **WebView2** controls (`Microsoft.Web.WebView2.Wpf`), enabling real-time canvas-rendered charting with zero lag.

#### **A. Spot / Underlying Index Chart (`underlying.html`)**
- **Spot Candlesticks**: Renders live intraday candles for NIFTY 50, BANKNIFTY, SENSEX, FINNIFTY, MIDCPNIFTY, and equity stock options.
- **Anchored VWAP (AVWAP)**:
  - Supports multiple AVWAPs anchored to custom candle timestamps, session opens, or intraday High/Low points.
  - Interactive AVWAP placement via direct candle clicks.
- **India VIX Tick Overlay**: Overlays real-time India VIX tick values onto the spot chart for volatility tracking.
- **Bidirectional Crosshair Syncing**: Syncs crosshair timestamps dynamically across spot, option, and strategy charts via bidirectional WebView2 `postMessage` JS bridges.

#### **B. Option Candlestick & Straddle Dashboard (`chart.html`)**
- **3-Column Synchronized Layout**:
  1. **Straddle Premium Chart**: Displays real-time combined straddle price line and candlestick action (CE + PE).
  2. **Call Option (CE) Chart**: Full candlestick & volume bar chart for selected Call strike.
  3. **Put Option (PE) Chart**: Full candlestick & volume bar chart for selected Put strike.
- **Header Control Strip**:
  - Live LTP, Contract Lot Size, and Margin calculation (`Buy Margin` & `Sell Margin`).
  - **Lot Selector Input**: Allows users to specify the number of lots to trade before placing draft orders.
  - **One-Click Action Buttons**: `DRAFT BUY` and `DRAFT SELL` buttons for instant paper trade entry.

#### **C. Synthetic Option Strategy Chart (`strategy.html`)**
- **Multi-Leg Synthetic Candlesticks**: Aggregates live tick prices of individual strategy legs to build a synthetic candlestick chart for complex multi-leg combinations (e.g. Iron Condors, Calendar Spreads, Straddles).
- **Breakout Signals & Markers**: Computes real-time breakout signals and plots green `BUY` / red `SELL` markers directly on the strategy chart.
- **Live Strategy Metrics**: Displays live strategy LTP, net debit/credit, max profit, max loss, and delta.

#### **D. Implied Volatility (IV) Surface Chart (`iv_chart.html`, `IvChartWindow.xaml`)**
- **IV Skew & Curve**: Computes Black-Scholes Implied Volatility across all option strikes using real-time quotes, underlying spot price, risk-free interest rates, and days-to-expiry (DTE).
- **IV Tracking**: Plots historical IV curves to identify volatility expansion and contraction.

---

### 2. ⚡ Broker Engine & Live Socket Streaming (`FyersClient.cs`, `FyersWebSocket.cs`)

- **OAuth2 Token Handling**:
  - Manages App ID, Secret Key, and Access Tokens stored in `settings.json`.
  - Automatically handles session refresh and authentication checks.
- **Protobuf WebSocket Tick Client (`FyersWebSocket.cs`)**:
  - Subscribes to thousands of live option contracts simultaneously.
  - Parses binary WebSocket feeds into lightweight tick objects containing `LTP`, `Bid`, `Ask`, `Volume`, `OpenInterest`, and `Timestamp`.
- **Multi-Order Margin API Integration**:
  - Communicates with Fyers `GetMultiOrderMarginAsync` REST endpoint.
  - Calculates real-time portfolio margin requirements for multi-leg option strategies before order placement.

---

### 3. 🛠️ Option Strategy Builder (`StrategyBuilderWindow.xaml`, `StrategyBuilderWindow.xaml.cs`)

Allows traders to model, analyze, and deploy custom multi-leg option strategies with complete control over strikes, expiries, and leg ratios.

- **Prebuilt Strategy Templates**:
  - Long/Short Straddles & Strangles
  - Bull Call / Bear Put Vertical Spreads
  - Iron Condors & Iron Butterflies
  - Calendar Spreads & Diagonal Spreads
  - Ratio Spreads & Custom Synthetics
- **Strike Offsets**: Automatically resolves strikes relative to At-The-Money (ATM) (e.g. `ATM-200`, `ATM`, `ATM+200`).
- **Payoff & Risk Analytics**: Computes strategy Net Debit/Credit, Max Profit, Max Loss, Break-Even points, and Margin requirements in real time.

---

### 4. 📝 Paper & Draft Trading Engine (`DraftTrader.cs`, `DraftPosition`, `DraftTradeGroup`)

Enables full paper trading capabilities to test option strategies in live market conditions without risking capital.

- **Grouped Strategy Portfolio (`DraftTradeGroup`)**:
  - Combines individual legs belonging to the same strategy under a unique `Group_ID` (`STRAT_XXXXXX`).
  - Displays combined strategy entry price, live strategy LTP, total group PnL, margin used, and strategy tags.
- **Real-Time PnL Calculation**:
  - **Long Positions**: `PnL = (LTP - EntryPrice) * Qty (Lots) * LotSize`
  - **Short Positions**: `PnL = (EntryPrice - LTP) * Qty (Lots) * LotSize`
- **Dynamic Lot Multiplier Integration**:
  - Stored `Qty` strictly represents the number of **lots** specified in the UI input box.
  - Calculates Rupee PnL accurately across indices (`NIFTY` lot size 25, `BANKNIFTY` 15, `SENSEX` 20) and stock options (`INFY` 400, `MAZDOCK` 225, etc.).
- **Strategy Tagging & Notes**:
  - Add custom tags (`Spread`, `Calendar`, `Straddle`, `Hedge`) to categorize strategy groups.
  - Annotate strategies with trade notes for trade journaling.
- **CSV Data Persistence (`draft_trades.csv`)**:
  - Automatically loads and saves paper trades to `draft_trades.csv`.
  - Uses thread-safe file locking (`_lock`) to prevent file access collisions.

---

### 5. 🎯 Automated Risk Management & Stop-Loss Engine

Monitors active paper trades in real time against user-defined stop-loss criteria.

- **Stop-Loss Triggers**:
  - **Strategy PnL SL**: Triggers when combined strategy PnL falls below specified Rupee thresholds.
  - **Premium SL**: Universal formula `priceToCheck <= group.StrategyStopLoss` for debit/credit spreads and straddles.
  - **SL on Candle Close**: Evaluates stop-loss strictly on timeframe candle closes (`1m`, `3m`, `5m`, `15m`).
- **Execution Actions**:
  - Triggers audible alerts (`notification_SL.wav`).
  - Highlights affected strategy cards in red.
  - Auto-executes paper exit or prompts for manual confirmation.

---

### 6. 📈 Payoff Graphs & Equity Curve Analytics

Powered by **ScottPlot 5 WPF**, providing high-performance math rendering for strategy payoffs and performance analytics.

#### **A. Strategy Payoff Graph (`PayoffWindow.xaml.cs`)**
- Renders 2D payoff curve showing projected PnL at expiry across spot price ranges.
- Highlights Current Spot Price, ATM Strike, Upper/Lower Break-Even Points, Max Profit, and Max Loss zones.
- Interactive vertical sliders to evaluate strategy PnL at custom underlying spot prices.

#### **B. Closed Strategy Equity Curve (`EquityCurveWindow.xaml.cs`)**
- Performance dashboard for closed draft trades.
- Computes cumulative portfolio equity growth, Win Rate %, Total Closed Trades, Profit Factor, and Maximum Drawdown %.

---

### 7. 📅 Strict ISO Date & Datetime Standardization

To ensure clean database storage and uniform UI DataGrid sorting, all dates across the app follow strict ISO formatting:

- **DateTime Strings (`Time`, `ExitTime`)**: Standardized to `yyyy-MM-dd HH:mm:ss` (e.g. `2026-07-30 11:28:12`).
- **Expiry Date Strings (`expiry`)**: Standardized to `yyyy-MM-dd` (e.g. `2026-08-04`).
- **Automatic Normalization Helpers**: `DraftTrader.NormalizeDateTimeString` and `NormalizeDateString` parse multi-format inputs (`dd-MM-yyyy HH:mm`, `d-M-yyyy`, etc.) and automatically convert them upon model property assignment.

---

### 8. 📥 Historical Data Downloader & Automatic Market Close Trigger (`FyersDownloaderApp`)

A standalone WPF utility (`FyersDownloaderApp.csproj`, `DownloaderMainWindow.xaml.cs`) integrated into `FyersDesktopApp.exe` for downloading 1-minute historical candlestick data for index and equity options via Fyers Data API.

- **Automated Market Close Trigger**:
  - `MainWindow.xaml.cs` automatically detects market closure (default `15:30:05` PM, configurable in Settings) on trading days.
  - Automatically launches `FyersDownloaderApp.exe --autostart` at market close to ensure data is downloaded seamlessly for the day.
  - Includes a manual **`Downloader`** button in the main window top toolbar for one-click launching anytime.
- **Smart Sequence & Market Cap Sorting**:
  1. Priority Indices listed at the top: **SENSEX**, **NIFTY**, **BANKNIFTY**
  2. All remaining stock underlyings fetched live from NSE India API and sorted in **descending order by Market Capitalization (FFMC)** (highest market cap stocks like HDFCBANK, ICICIBANK, RELIANCE, BHARTIARTL first).
  3. Pre-selects and downloads top 5 high-liquidity contracts by default.

---

## 📁 Project Structure

```
hedger_app/
├── App.xaml / App.xaml.cs           # Application entry point
├── MainWindow.xaml / .xaml.cs       # Main UI dashboard & core logic
├── StrategyBuilderWindow.xaml / .cs # Strategy builder modal
├── PayoffWindow.xaml / .cs          # ScottPlot 2D payoff graph window
├── EquityCurveWindow.xaml / .cs     # Historical equity curve analytics window
├── IvChartWindow.xaml / .cs         # Implied Volatility chart window
├── DownloaderMainWindow.xaml / .cs  # Fyers historical data downloader UI
│
├── DraftTrader.cs                   # Paper trading manager & CSV persistence
├── DraftTradeGroup.cs               # Grouped multi-leg strategy object
├── ClosedTradeGroup.cs              # Closed strategy analytics model
├── FyersClient.cs                   # Fyers REST API v3 client
├── FyersWebSocket.cs                # Protobuf WebSocket live tick client
├── Settings.cs                      # Application settings manager
├── TradingData.cs                   # Historical candle & market data structures
├── SharedDataPathResolver.cs        # Shared system data path helper
│
├── chart.html                       # 3-Panel CE/PE/Straddle TradingView chart
├── underlying.html                  # Spot index TradingView chart with AVWAPs
├── strategy.html                    # Synthetic strategy TradingView chart
├── iv_chart.html                    # Implied volatility surface chart
├── lightweight-charts.js            # TradingView Lightweight Charts JS library
│
├── FyersDesktopApp.csproj           # Main application project file
├── FyersDownloaderApp.csproj        # Data downloader project file
├── draft_trades.csv                 # Draft trades persistent database
├── settings.json                    # Application configuration & API keys
└── nifty_expiries.json              # Expiry calendar reference
```

---

## 🛠️ Build & Compilation Instructions

### Prerequisites
- **Operating System**: Windows 10 / 11 (64-bit)
- **Framework**: .NET Framework 4.8 Runtime & Developer Pack
- **Build Tool**: MSBuild (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe`) or Visual Studio 2022

### Build Steps

1. **Clone Repository**:
   ```bash
   git clone https://github.com/raviudal/hedger_app.git
   cd hedger_app
   ```

2. **Clean & Build Main App**:
   ```powershell
   C:\Windows\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe FyersDesktopApp.csproj /t:Rebuild /p:Configuration=Debug
   ```

3. **Deploy Binaries**:
   ```powershell
   Copy-Item -Path bin\Debug\FyersDesktopApp.exe -Destination . -Force
   Copy-Item -Path bin\Debug\FyersDesktopApp.pdb -Destination . -Force
   ```

4. **Launch Application**:
   Run `FyersDesktopApp.exe` directly from the project folder.

---

## 📄 License & Disclaimer

This software is designed for trading analysis, strategy modeling, and educational/paper trading purposes. Users must ensure compliance with exchange regulations and manage risk appropriately when deploying strategies in live markets.
