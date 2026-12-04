import os
import csv
import json
import urllib.parse
import requests


INDEX_PRIORITY = ["NIFTY", "SENSEX", "BANKNIFTY", "FINNIFTY", "MIDCPNIFTY", "BANKEX"]


def load_kotak_settings(base_dir):
    key = ""
    base_url = "https://e41.kotaksecurities.com/"
    for fname in ("kotak_credentials.json", "settings.json"):
        fpath = os.path.join(base_dir, fname)
        if os.path.exists(fpath):
            try:
                with open(fpath, "r", encoding="utf-8-sig") as f:
                    data = json.load(f)
                    ck = (data.get("KotakConsumerKey") or "").strip()
                    if ck and not ck.startswith("PASTE_YOUR_"):
                        key = ck
                    if data.get("KotakBaseUrl"):
                        base_url = data["KotakBaseUrl"].strip()
                        if not base_url.endswith("/"):
                            base_url += "/"
            except Exception:
                pass
    return key, base_url


def rank_from_kotak_quotes(base_dir):
    """Fallback: rank all F&O underlyings by live Kotak equity traded turnover (ltp * volume)."""
    token_path = os.path.join(base_dir, "fyers_instrument_token_file.csv")
    if not os.path.exists(token_path):
        token_path = os.path.join(os.path.dirname(base_dir), "fyers_instrument_token_file.csv")
    if not os.path.exists(token_path):
        print(f"[FALLBACK ERROR] Local tokens CSV file not found at: {token_path}")
        return None

    fno_names = set()
    cm_tokens = {}
    try:
        with open(token_path, "r", encoding="utf-8-sig", errors="ignore") as f:
            reader = csv.DictReader(f)
            for row in reader:
                ftype = (row.get("file_type") or "").strip().lower()
                name = (row.get("name") or "").strip().upper()
                sym = (row.get("tradingsymbol") or "").strip()
                if not name:
                    continue
                if ftype == "fno" or ftype == "":
                    fno_names.add(name)
                elif ftype == "cm" and "|" in sym:
                    cm_tokens[name] = sym
    except Exception as e:
        print(f"[FALLBACK ERROR] Failed to parse tokens CSV: {e}")
        return None

    if not fno_names:
        return None

    key, base_url = load_kotak_settings(base_dir)
    headers = {"Authorization": key, "neo-fin-key": "neotradeapi"}

    stock_candidates = [n for n in fno_names if n not in INDEX_PRIORITY and n in cm_tokens]
    turnover_map = {}

    chunk_size = 40
    for i in range(0, len(stock_candidates), chunk_size):
        chunk_names = stock_candidates[i:i + chunk_size]
        neo_list = [cm_tokens[n] for n in chunk_names]
        neo_to_name = {cm_tokens[n]: n for n in chunk_names}
        url = f"{base_url}script-details/1.0/quotes/neosymbol/{urllib.parse.quote(','.join(neo_list))}/all"
        try:
            r = requests.get(url, headers=headers, timeout=8)
            if r.status_code == 200:
                arr = r.json()
                if isinstance(arr, list):
                    for q in arr:
                        ex = (q.get("exchange") or "").strip()
                        tok = str(q.get("exchange_token") or "").strip()
                        neo = f"{ex}|{tok}"
                        name = neo_to_name.get(neo)
                        if not name:
                            continue
                        try:
                            ltp = float(q.get("ltp") or 0)
                            vol = float(q.get("last_volume") or q.get("volume") or 0)
                            turnover_map[name] = ltp * vol
                        except Exception:
                            pass
        except Exception as e:
            print(f"[WARNING] Kotak batch quote error: {e}")

    ordered = [idx for idx in INDEX_PRIORITY if idx in fno_names or idx in ("NIFTY", "SENSEX")]
    remaining = [n for n in fno_names if n not in ordered]
    remaining.sort(key=lambda n: turnover_map.get(n, -1.0), reverse=True)
    ordered.extend(remaining)
    print(f"[SUCCESS] Ranked {len(ordered)} underlyings by live Kotak traded turnover (top: {ordered[:8]}).")
    return ordered


def scrape_active_underlyings():
    base_dir = os.path.dirname(os.path.abspath(__file__))
    url = "https://www.nseindia.com/api/live-analysis-most-active-underlying"
    headers = {
        "User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36",
        "Accept": "application/json, text/plain, */*",
        "Accept-Language": "en-US,en;q=0.9",
        "Referer": "https://www.nseindia.com/market-data/most-active-underlying",
    }

    symbols = []
    session = requests.Session()
    try:
        session.get("https://www.nseindia.com", headers=headers, timeout=8)
        response = session.get(url, headers=headers, timeout=8)
        if response.status_code == 200:
            data = response.json()
            if "data" in data:
                for row in data["data"]:
                    symbol = (row.get("symbol") or "").strip().upper()
                    if symbol and symbol not in symbols:
                        symbols.append(symbol)
                print(f"[SUCCESS] Scraped {len(symbols)} active underlyings from live NSE API.")
        else:
            print(f"[WARNING] Live NSE API returned status code {response.status_code}.")
    except Exception as e:
        print(f"[WARNING] Live NSE API scrape failed: {e}")

    if not symbols:
        symbols = rank_from_kotak_quotes(base_dir) or []
    else:
        # Ensure NIFTY and SENSEX are always on top
        top = ["NIFTY", "SENSEX"]
        rest = [s for s in symbols if s not in top]
        symbols = top + rest

    if symbols:
        output_path = os.path.join(base_dir, "most_active_underlyings.txt")
        try:
            with open(output_path, "w", encoding="utf-8") as f:
                for s in symbols:
                    f.write(f"{s}\n")
            print(f"[SUCCESS] Saved {len(symbols)} symbols to {output_path}")
        except Exception as e:
            print(f"[ERROR] Failed to save symbols to file: {e}")
    else:
        print("[ERROR] No symbols could be retrieved from live or local sources.")


if __name__ == "__main__":
    scrape_active_underlyings()
